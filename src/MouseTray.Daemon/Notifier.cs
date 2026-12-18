using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace MouseTray.Daemon;

/// <summary>Desktop notifications through org.freedesktop.Notifications. One per device: a new one replaces the last.</summary>
public sealed class Notifier
{
    private const string Service = "org.freedesktop.Notifications", Path = "/org/freedesktop/Notifications";

    private readonly Connection _bus;
    private readonly Dictionary<string, uint> _shown = new();

    public Notifier(Connection bus) => _bus = bus;

    public async Task ShowAsync(DeviceStatus device, BatteryAlert alert)
    {
        try
        {
            _shown.TryGetValue(device.Key, out uint previous);
            if (alert.Kind == AlertKind.Dismiss)
            {
                if (previous != 0) await CloseAsync(previous);
                _shown.Remove(device.Key);
                return;
            }

            string noun = device.Kind switch { 3 or 5 => "Mouse", 0 => "Keyboard", 8 => "Headset", _ => "Device" };
            var (summary, body, icon, urgency) = alert.Kind switch
            {
                AlertKind.Critical => ($"{noun} battery critical: {alert.Percent}%", $"Plug in your {device.Name} now.", "battery-caution", (byte)2),
                AlertKind.Low => ($"{noun} battery low: {alert.Percent}%", $"Charge your {device.Name} soon.", "battery-low", (byte)1),
                _ => ($"{noun} fully charged", $"{device.Name} is at {alert.Percent}%. You can unplug it.", "battery-full-charged", (byte)0),
            };
            _shown[device.Key] = await NotifyAsync(previous, icon, summary, body, urgency);
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException or ObjectDisposedException)
        {
            Console.Error.WriteLine("notification failed: " + ex.Message);
        }
    }

    private uint _updateNotice;
    private string _updateUrl = "";

    /// <summary>Says that a newer release is out. A click on it, or on its button, opens the download page.</summary>
    public async Task ShowUpdateAsync(UpdateInfo update)
    {
        try
        {
            if (_updateNotice == 0)
            {
                await _bus.AddMatchAsync(
                    new MatchRule { Type = MessageType.Signal, Interface = Service, Member = "ActionInvoked", Path = Path },
                    static (Message m, object? _) =>
                    {
                        var r = m.GetBodyReader();
                        return (r.ReadUInt32(), r.ReadString());
                    },
                    (Exception? ex, (uint Id, string Key) invoked, object? _, object? _) =>
                    {
                        if (ex == null && invoked.Id == _updateNotice && _updateUrl.Length > 0) Updates.Open(_updateUrl);
                    },
                    ObserverFlags.None);
            }
            _updateUrl = update.Url;
            _updateNotice = await NotifyAsync(_updateNotice, "software-update-available", "MouseTray " + update.Version + " is out",
                "You have " + Updates.Current + ". Click to open the download page.", 1, "default", "Open", "get", "Get it");
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException or ObjectDisposedException)
        {
            Console.Error.WriteLine("notification failed: " + ex.Message);
        }
    }

    /// <param name="actions">Pairs of a key and the text of its button; the key "default" is a click on the notification itself.</param>
    public async Task<uint> NotifyAsync(uint replaces, string icon, string summary, string body, byte urgency, params string[] actions)
    {
        var writer = _bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, Service, "Notify", "susssasa{sv}i");
        writer.WriteString("MouseTray");
        writer.WriteUInt32(replaces);
        writer.WriteString(icon);
        writer.WriteString(summary);
        writer.WriteString(body);
        var buttons = writer.WriteArrayStart(DBusType.String);
        foreach (string action in actions) writer.WriteString(action);
        writer.WriteArrayEnd(buttons);
        writer.WriteDictionary(new Dictionary<string, VariantValue>
        {
            ["urgency"] = VariantValue.Byte(urgency),      // 2 keeps it on screen until dismissed
            ["desktop-entry"] = VariantValue.String("mousetray"),
            ["category"] = VariantValue.String("device"),
        });
        writer.WriteInt32(urgency == 2 ? 0 : -1);
        return await _bus.CallMethodAsync(writer.CreateMessage(), static (Message m, object? _) => m.GetBodyReader().ReadUInt32());
    }

    private async Task CloseAsync(uint id)
    {
        var writer = _bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, Service, "CloseNotification", "u");
        writer.WriteUInt32(id);
        await _bus.CallMethodAsync(writer.CreateMessage());
    }
}
