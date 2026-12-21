using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace MouseTray;

/// <summary>What is known about one device at a moment. Battery and DPI keep their last values while the device sleeps.</summary>
public sealed record DeviceStatus(string Key, string Name, int Kind, bool Online, BatteryState? Battery, int? Dpi, IReadOnlyList<int> DpiSteps, int DpiIndex)
{
    /// <summary>A line for people, such as "82%, discharging".</summary>
    public string BatteryText()
    {
        if (Battery is not { } b) return Online ? "no battery reading" : "asleep or off";
        string percent = (b.Estimated ? "about " : "") + b.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
        string state = b.Charge switch
        {
            ChargeState.Charging => "charging",
            ChargeState.Full => "fully charged",
            ChargeState.Error => "charging error",
            _ => "on battery",
        };
        return Online ? $"{percent}, {state}" : $"{percent} when last seen (asleep or off)";
    }
}

/// <summary>
/// Keeps track of the Logitech devices on this computer. One thread, which sleeps until a device reports
/// something, a device is plugged in or out, the settings file changes, or the next battery check is due.
/// </summary>
public sealed class DeviceWatcher
{
    private const int OfflineRetryMs = 60_000, EmptySlotRetryMs = 5 * 60_000;

    private readonly byte _softwareId;
    private readonly List<Tracked> _devices = new();
    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly IEventLoop _loop = Host.Current.CreateLoop();
    private Settings _settings = Settings.Load();
    private string _published = "\0";
    private long _rescanAt;
    private int _openRetries;
    private volatile bool _stop;

    private sealed class Tracked
    {
        public required DeviceRef Ref;
        public required LogiDevice Device;
        public readonly BatteryAlerts Alerts = new();
        public bool Online, ProfileStale = true;
        public BatteryState? Battery;
        public int? Dpi;
        public int[] Steps = Array.Empty<int>();
        public int DpiIndex = -1;
        public int? AnnouncedDpi;
        public int ConnectTries;
        public long NextPoll;
    }

    public DeviceWatcher(byte softwareId) => _softwareId = softwareId;

    /// <summary>Raised on the watcher's thread whenever something a user can see has changed.</summary>
    public event Action<IReadOnlyList<DeviceStatus>, Settings>? Changed;

    /// <summary>Raised on the watcher's thread when the user should be told something about a battery.</summary>
    public event Action<DeviceStatus, BatteryAlert>? Alert;

    /// <summary>Raised on the watcher's thread when a device's DPI is no longer what it was (not for the first reading).</summary>
    public event Action<DeviceStatus>? DpiChanged;

    public Settings Settings => _settings;

    /// <summary>Runs something on the watcher's thread, which is the only one allowed to talk to the devices.</summary>
    public void Post(Action action)
    {
        _posted.Enqueue(action);
        _loop.Wake();
    }

    public void Stop()
    {
        _stop = true;
        Post(static () => { });
    }

    /// <summary>Switches a mouse to one of its profile's DPI steps.</summary>
    public void SetDpiIndex(string key, int index) => Post(() =>
    {
        var t = _devices.Find(d => d.Ref.Key == key);
        if (t == null || !t.Online) return;
        try
        {
            t.Device.SetDpiIndex(index);
            t.DpiIndex = index;
            if (index < t.Steps.Length) t.Dpi = t.Steps[index];
        }
        catch (Exception ex) when (ex is HidppException or TimeoutException or IOException)
        {
            t.NextPoll = 0;
        }
    });

    /// <summary>Asks every device again, now.</summary>
    public void RefreshAll() => Post(() =>
    {
        foreach (var t in _devices)
        {
            t.ProfileStale = true;
            t.NextPoll = 0;
        }
    });

    /// <summary>The loop. Returns after <see cref="Stop"/>.</summary>
    public void Run()
    {
        _rescanAt = 0;
        var channels = new List<IHidChannel>();
        var ready = new List<IHidChannel>();
        var gone = new List<IHidChannel>();
        while (!_stop)
        {
            long now = Environment.TickCount64;
            if (now >= _rescanAt)
            {
                _rescanAt = long.MaxValue;
                Rescan(now);
            }
            for (int i = _devices.Count - 1; i >= 0; i--)
            {
                if (now >= _devices[i].NextPoll) Refresh(_devices[i], now);
            }
            Publish();

            long due = _rescanAt;
            foreach (var t in _devices) due = Math.Min(due, t.NextPoll);
            int timeout = due == long.MaxValue ? -1 : (int)Math.Clamp(due - Environment.TickCount64, 0, int.MaxValue);

            channels.Clear();
            foreach (var t in _devices) channels.Add(t.Device.Hid.Channel);
            var events = _loop.Wait(channels, timeout, ready, gone);
            now = Environment.TickCount64;

            if ((events & LoopEvents.DevicesChanged) != 0)
            {
                _openRetries = 0;
                _rescanAt = now + 700; // the system sets a new device's permissions a moment after it appears
            }
            if ((events & LoopEvents.SettingsChanged) != 0) ReloadSettings();
            if ((events & LoopEvents.Woken) != 0)
            {
                while (_posted.TryDequeue(out var action)) action();
            }
            // The posted actions may have changed the list, so match by channel and not by position.
            foreach (var channel in gone)
            {
                if (_devices.Find(d => d.Device.Hid.Channel == channel) is { } t) Drop(t, now);
            }
            foreach (var channel in ready)
            {
                if (_devices.Find(d => d.Device.Hid.Channel == channel) is { } t) Listen(t, now);
            }
        }

        foreach (var t in _devices) t.Device.Dispose();
        _devices.Clear();
        _loop.Dispose();
    }

    private void ReloadSettings()
    {
        _settings = Settings.Load();
        _published = "\0";
        Publish(); // show the new choice at once; the devices are read again right after
        foreach (var t in _devices)
        {
            t.ProfileStale = true; // the window also saves after it has written to a mouse
            t.NextPoll = 0;
        }
    }

    private void Rescan(long now)
    {
        var found = Host.Current.Scan();
        for (int i = _devices.Count - 1; i >= 0; i--)
        {
            var t = _devices[i];
            if (found.Exists(r => r.Key == t.Ref.Key && r.SysName == t.Ref.SysName)) continue;
            t.Device.Dispose();
            _devices.RemoveAt(i);
        }
        foreach (var r in found)
        {
            if (_devices.Exists(t => t.Ref.Key == r.Key)) continue;
            try
            {
                _devices.Add(new Tracked { Ref = r, Device = new LogiDevice(r, _softwareId), NextPoll = 0 });
            }
            catch (IOException)
            {
                // Usually permissions that are not set yet. A few more tries, then wait for the next change.
                if (_openRetries++ < 5) _rescanAt = now + 2000;
            }
        }
    }

    private void Drop(Tracked t, long now)
    {
        t.Device.Dispose();
        _devices.Remove(t);
        _rescanAt = Math.Min(_rescanAt, now + 700);
    }

    private void SetOffline(Tracked t, long now)
    {
        t.Online = false;
        t.NextPoll = now + OfflineRetryMs;
    }

    private void Refresh(Tracked t, long now)
    {
        try
        {
            var dev = t.Device;
            if (!dev.Connected && !dev.Connect())
            {
                SetOffline(t, now);
                // A slot the system does not vouch for, with no device on it now: empty, or its device is asleep. A
                // device that wakes or is paired announces itself, which brings us back at once; the slow asking is
                // only for a notice that got lost. (A device the system lists keeps the normal pace.)
                if (dev.Absent && t.Ref.Unlisted) t.NextPoll = now + EmptySlotRetryMs;
                else if (dev.Absent) { }
                // A device that has not answered once yet may just have been busy with another program: ask again soon.
                else if (t.ConnectTries++ < 6) t.NextPoll = now + 5000;
                return;
            }
            // Ask the battery first: it doubles as the check that the device is awake.
            if (dev.HasBattery) t.Battery = dev.ReadBattery();
            else dev.Hid.Request(0x00, 1, stackalloc byte[] { 0, 0, 0x5A });

            if (dev.HasOnboardProfiles && (t.ProfileStale || !t.Online))
            {
                t.Steps = Array.Empty<int>();
                t.DpiIndex = -1;
                if (dev.ReadOnboardMode())
                {
                    int sector = dev.ReadCurrentProfile();
                    if (sector != 0)
                    {
                        byte[] head = dev.ReadSectorHead(sector);
                        var steps = new List<int>();
                        for (int i = 0; i < OnboardProfile.DpiSlots; i++)
                        {
                            int dpi = head[3 + 2 * i] | (head[4 + 2 * i] << 8);
                            if (dpi is 0 or 0xFFFF) break;
                            steps.Add(dpi);
                        }
                        t.Steps = steps.ToArray();
                        t.DpiIndex = dev.ReadDpiIndex();
                    }
                }
                t.ProfileStale = false;
            }
            if (dev.HasDpi) t.Dpi = dev.ReadDpi();

            t.Online = true;
            t.NextPoll = now + _settings.PollSeconds * 1000L;
            Listen(t, now);
            CheckBattery(t);
        }
        catch (Exception ex) when (ex is HidppException or TimeoutException)
        {
            SetOffline(t, now);
        }
        catch (IOException)
        {
            Drop(t, now);
        }
    }

    /// <summary>Takes in what the device sent by itself.</summary>
    private void Listen(Tracked t, long now)
    {
        try
        {
            var hid = t.Device.Hid;
            hid.Pump();
            while (hid.Events.TryDequeue(out var m))
            {
                if (m.IsConnectionNotice)
                {
                    if (m.LinkUp) t.NextPoll = Math.Min(t.NextPoll, now + 400); // it needs a moment before it answers
                    else SetOffline(t, now);
                    continue;
                }
                if (!t.Device.Connected) continue;
                if (t.Device.BatteryFromEvent(m) is { } battery)
                {
                    t.Battery = battery;
                    t.Online = true;
                    CheckBattery(t);
                    continue;
                }
                var (profile, dpiIndex) = t.Device.OnboardFromEvent(m);
                if (profile != null)
                {
                    t.ProfileStale = true;
                    t.NextPoll = Math.Min(t.NextPoll, now + 100);
                }
                else if (dpiIndex is { } index)
                {
                    t.DpiIndex = index;
                    if (index < t.Steps.Length) t.Dpi = t.Steps[index];
                    else t.NextPoll = Math.Min(t.NextPoll, now + 100);
                }
                // Anything else a mouse says by itself may be a DPI change in a form not known here (a mouse that
                // is driven by other software, or a newer feature): ask it, once things have settled.
                else if (t.Device.HasDpi) t.NextPoll = Math.Min(t.NextPoll, now + 150);
            }
        }
        catch (IOException)
        {
            Drop(t, now);
        }
    }

    private void CheckBattery(Tracked t)
    {
        if (!t.Online || t.Battery is not { } battery) return;
        if (t.Alerts.Evaluate(battery, _settings, DateTime.UtcNow) is { } alert) Alert?.Invoke(Status(t), alert);
    }

    private static DeviceStatus Status(Tracked t) =>
        new(t.Ref.Key, t.Device.Name, t.Device.Kind, t.Online, t.Battery, t.Dpi, t.Steps, t.DpiIndex);

    private void Publish()
    {
        var list = new List<DeviceStatus>(_devices.Count);
        var signature = new StringBuilder();
        foreach (var t in _devices)
        {
            // A device that has never answered is one we know nothing about: an empty receiver slot looks the same.
            // The exception is a receiver's device that the system itself lists: that one exists, and is asleep or off.
            if (!t.Device.Connected && !(t.Ref.ViaReceiver && !t.Ref.Unlisted && t.Device.Absent)) continue;
            var s = Status(t);
            if (t.Online && t.Dpi is { } dpi && dpi != t.AnnouncedDpi)
            {
                bool first = t.AnnouncedDpi == null;
                t.AnnouncedDpi = dpi;
                if (!first) DpiChanged?.Invoke(s);
            }
            list.Add(s);
            signature.Append(s.Key).Append('|').Append(s.Name).Append('|').Append(s.Online).Append('|').Append(s.Battery).Append('|')
                .Append(s.Dpi).Append('|').Append(s.DpiIndex).Append('|').AppendJoin(',', s.DpiSteps).Append('\n');
        }
        string sig = signature.ToString();
        if (sig == _published) return;
        _published = sig;
        Changed?.Invoke(list, _settings);
    }
}
