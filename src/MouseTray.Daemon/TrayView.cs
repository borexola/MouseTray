using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MouseTray.Daemon;

/// <summary>What the tray shows for a set of devices, worked out the same way on every desktop.</summary>
/// <param name="Visible">The devices to list in the menu.</param>
/// <param name="Main">The device the icon is about: the one with the least charge.</param>
/// <param name="Title">First line of the hover text.</param>
/// <param name="Body">Second line: battery and DPI.</param>
public sealed record TrayView(IReadOnlyList<DeviceStatus> Visible, DeviceStatus? Main, string Title, string Body)
{
    /// <summary>The battery line of the menu: "82%  ▰▰▰▰▰▰▰▰▱▱  on battery".</summary>
    public static string BatteryLine(DeviceStatus device)
    {
        if (device.Battery is not { } b) return device.BatteryText();
        string percent = (b.Estimated ? "about " : "") + b.Percent.ToString(CultureInfo.InvariantCulture) + "%";
        string state = !device.Online ? "when last seen (asleep or off)" : b.Charge switch
        {
            ChargeState.Charging => "charging",
            ChargeState.Full => "fully charged",
            ChargeState.Error => "charging error",
            _ => "on battery",
        };
        return percent + "   " + TrayArt.Bar(b.Percent) + "   " + state;
    }

    public static TrayView From(IReadOnlyList<DeviceStatus> devices)
    {
        // The same mouse shows up twice while it is on its cable: once there, once asleep on its receiver.
        var visible = devices.Where(d => d.Online || !devices.Any(o => o.Online && o.Name == d.Name)).ToList();
        var main = visible.Where(d => d.Online && d.Battery != null).OrderBy(d => d.Battery!.Value.Percent).FirstOrDefault()
                   ?? visible.FirstOrDefault(d => d.Battery != null)
                   ?? visible.FirstOrDefault();
        if (main == null) return new TrayView(visible, null, "MouseTray", "No Logitech device found");
        string body = main.BatteryText();
        if (main.Dpi is { } dpi) body += ", " + dpi.ToString(CultureInfo.InvariantCulture) + " DPI";
        return new TrayView(visible, main, main.Name, body);
    }
}
