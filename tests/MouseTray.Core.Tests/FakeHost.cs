using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MouseTray.Tests;

/// <summary>A made-up HID++ 2.0 device: a list of features and what each function of each answers.</summary>
public sealed class FakeDevice
{
    private readonly List<ushort> _features = new() { 0x0000 };
    private readonly Dictionary<(ushort Feature, int Function), Func<byte[], byte[]>> _answers = new();

    public string Name = "Fake Mouse";
    public bool Awake = true;
    public readonly List<(ushort Feature, int Function, byte[] Args)> Requests = new();

    public FakeDevice()
    {
        Add(0x0005);
        On(0x0005, 0, _ => new[] { (byte)Name.Length });
        On(0x0005, 1, a => Encoding.ASCII.GetBytes(Name.Substring(a[0], Math.Min(16, Name.Length - a[0]))));
        On(0x0005, 2, _ => new byte[] { 3 }); // a mouse
    }

    public FakeDevice Add(ushort feature)
    {
        if (!_features.Contains(feature)) _features.Add(feature);
        return this;
    }

    public FakeDevice On(ushort feature, int function, Func<byte[], byte[]> answer)
    {
        Add(feature);
        _answers[(feature, function)] = answer;
        return this;
    }

    /// <summary>The 16 data bytes of the answer, or null for "invalid function".</summary>
    public byte[]? Answer(byte featureIndex, int function, byte[] args)
    {
        if (featureIndex >= _features.Count) return null;
        ushort feature = _features[featureIndex];
        lock (Requests) Requests.Add((feature, function, args));
        if (feature == 0x0000)
        {
            if (function == 1) return new byte[] { 4, 2, args[2] };
            int index = _features.IndexOf((ushort)((args[0] << 8) | args[1]));
            return new[] { (byte)(index < 0 ? 0 : index) };
        }
        return _answers.TryGetValue((feature, function), out var answer) ? answer(args) : null;
    }
}

/// <summary>
/// One open connection to a made-up receiver (devices in numbered slots) or to a made-up device on its own cable
/// (slot 0xFF). It answers the way the real ones were seen to.
/// </summary>
public sealed class FakeChannel : IHidChannel
{
    private readonly Dictionary<byte, FakeDevice> _slots;
    private readonly Queue<byte[]> _incoming = new();
    private readonly FakeHost? _host;

    public FakeChannel(Dictionary<byte, FakeDevice> slots, FakeHost? host = null)
    {
        _slots = slots;
        _host = host;
    }

    public bool Gone;
    public readonly List<byte[]> Written = new();
    public bool HasData
    {
        get
        {
            lock (_incoming) return _incoming.Count > 0;
        }
    }

    /// <summary>A report the device sends by itself.</summary>
    public void Push(params byte[] report)
    {
        lock (_incoming) _incoming.Enqueue(report);
        _host?.Loop.Nudge();
    }

    public void Write(ReadOnlySpan<byte> report)
    {
        if (Gone) throw new IOException("gone");
        byte[] r = report.ToArray();
        lock (Written) Written.Add(r);
        if (r[0] != 0x11) return; // register writes are taken and not answered here
        byte slot = r[1], feature = r[2], tag = r[3];
        if (!_slots.TryGetValue(slot, out var device))
        {
            // What a real receiver says for an empty slot: a short report, error 8.
            if (slot != 0xFF) Push(0x10, slot, 0x8F, feature, tag, 0x08, 0x00);
            return;
        }
        if (!device.Awake) return; // silence
        byte[]? answer = device.Answer(feature, tag >> 4, r.AsSpan(4).ToArray());
        byte[] reply = new byte[20];
        reply[0] = 0x11;
        reply[1] = slot;
        if (answer == null)
        {
            reply[2] = 0xFF;
            reply[3] = feature;
            reply[4] = tag;
            reply[5] = 0x07;
        }
        else
        {
            reply[2] = feature;
            reply[3] = tag;
            answer.AsSpan(0, Math.Min(16, answer.Length)).CopyTo(reply.AsSpan(4));
        }
        Push(reply);
    }

    public int Read(Span<byte> buffer)
    {
        if (Gone) throw new IOException("gone");
        lock (_incoming)
        {
            if (!_incoming.TryDequeue(out byte[]? report)) return 0;
            report.CopyTo(buffer);
            return report.Length;
        }
    }

    public bool WaitReadable(int timeoutMs)
    {
        if (Gone) throw new IOException("gone");
        if (HasData) return true;
        Thread.Sleep(Math.Min(timeoutMs, 5));
        return HasData;
    }

    public void Dispose()
    {
    }
}

public sealed class FakeLoop : IEventLoop
{
    private readonly SemaphoreSlim _signal = new(0);
    private int _woken, _devices, _settings;

    public void Wake()
    {
        Interlocked.Exchange(ref _woken, 1);
        _signal.Release();
    }

    public void Nudge() => _signal.Release();

    public void DevicesChanged()
    {
        Interlocked.Exchange(ref _devices, 1);
        _signal.Release();
    }

    public void SettingsChanged()
    {
        Interlocked.Exchange(ref _settings, 1);
        _signal.Release();
    }

    public LoopEvents Wait(IReadOnlyList<IHidChannel> channels, int timeoutMs, List<IHidChannel> ready, List<IHidChannel> gone)
    {
        ready.Clear();
        gone.Clear();
        if (!channels.Cast<FakeChannel>().Any(c => c.HasData || c.Gone)) _signal.Wait(timeoutMs < 0 ? 200 : Math.Min(timeoutMs, 200));
        var events = LoopEvents.None;
        if (Interlocked.Exchange(ref _woken, 0) == 1) events |= LoopEvents.Woken;
        if (Interlocked.Exchange(ref _devices, 0) == 1) events |= LoopEvents.DevicesChanged;
        if (Interlocked.Exchange(ref _settings, 0) == 1) events |= LoopEvents.SettingsChanged;
        foreach (FakeChannel c in channels)
        {
            if (c.Gone) gone.Add(c);
            else if (c.HasData) ready.Add(c);
        }
        return events;
    }

    public void Dispose()
    {
    }
}

/// <summary>A made-up computer: one receiver the system does not list the devices of (as on Windows), and cabled devices.</summary>
public sealed class FakeHost : Host
{
    public readonly Dictionary<byte, FakeDevice> Receiver = new();
    public readonly List<FakeDevice> Cabled = new();
    public readonly List<FakeChannel> Opened = new();
    public readonly FakeLoop Loop = new();
    public bool HasReceiver = true;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mousetray-test-" + Guid.NewGuid().ToString("N"));

    public override List<DeviceRef> Scan()
    {
        var found = new List<DeviceRef>();
        if (HasReceiver)
        {
            for (byte slot = 1; slot <= ReceiverSlots; slot++)
                found.Add(new DeviceRef("receiver", slot, "Logitech wireless device", "", 0xC547, true) { ShortNode = "receiver-short", Unlisted = true });
        }
        for (int i = 0; i < Cabled.Count; i++) found.Add(new DeviceRef("cable" + i, 0xFF, Cabled[i].Name, "", 0xC099, false));
        return found;
    }

    public override IHidChannel Open(DeviceRef where)
    {
        var channel = where.ViaReceiver
            ? new FakeChannel(Receiver, this)
            : new FakeChannel(new Dictionary<byte, FakeDevice> { [0xFF] = Cabled[int.Parse(where.Node.AsSpan(5))] }, this);
        lock (Opened) Opened.Add(channel);
        return channel;
    }

    public override IEventLoop CreateLoop() => Loop;

    public override string SettingsFolder => _folder;

    public override string ProgramFile(string name) => name;

    public override bool AutostartEnabled => false;

    public override void SetAutostart(bool enabled, string trayProgram)
    {
    }

    public void CleanUp()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
