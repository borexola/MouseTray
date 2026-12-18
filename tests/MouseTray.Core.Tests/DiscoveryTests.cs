using System;
using System.IO;
using Xunit;

namespace MouseTray.Tests;

/// <summary>Discovery against a made-up sysfs tree laid out like the real one.</summary>
public sealed class DiscoveryTests : IDisposable
{
    // Receiver control interface: short and long HID++ reports only.
    private static readonly byte[] HidppOnly = Convert.FromHexString("0600ff0901a101851095067508150026ff000901810009019100c00600ff0902a101851195137508150026ff000902810009029100c0");
    private static readonly byte[] PlainMouse = Convert.FromHexString("05010902a1010901a100951075011500250105091901291081029502751016018026ff7f0501093009318106c0c0");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mousetray-sys-" + Guid.NewGuid().ToString("N"));
    private string Class => Path.Combine(_root, "class", "hidraw");

    public DiscoveryTests() => Directory.CreateDirectory(Class);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Adds a HID device with one hidraw node. Returns the device's folder.</summary>
    private string Add(string parentDir, string hidName, int hidraw, string driver, string id, string name, string phys, byte[] descriptor, string uniq = "")
    {
        string dir = Path.Combine(parentDir, hidName);
        Directory.CreateDirectory(Path.Combine(dir, "hidraw", "hidraw" + hidraw));
        File.WriteAllText(Path.Combine(dir, "uevent"), $"DRIVER={driver}\nHID_ID={id}\nHID_NAME={name}\nHID_PHYS={phys}\nHID_UNIQ={uniq}\n");
        File.WriteAllBytes(Path.Combine(dir, "report_descriptor"), descriptor);
        Directory.CreateSymbolicLink(Path.Combine(Class, "hidraw" + hidraw), Path.Combine(dir, "hidraw", "hidraw" + hidraw));
        return dir;
    }

    private string Usb => Path.Combine(_root, "devices", "usb1");

    [Fact]
    public void A_mouse_on_a_receiver_is_reached_through_the_receivers_control_node()
    {
        if (!OperatingSystem.IsLinux()) return; // the tree is a Linux one
        Add(Usb, "0003:046D:C547.0009", 7, "logitech-djreceiver", "0003:0000046D:0000C547", "Logitech USB Receiver", "usb-1/input0", PlainMouse);
        string receiver = Add(Usb, "0003:046D:C547.000B", 9, "logitech-djreceiver", "0003:0000046D:0000C547", "Logitech USB Receiver", "usb-1/input2", HidppOnly);
        Add(receiver, "0003:046D:409F.000C", 10, "logitech-hidpp-device", "0003:0000046D:0000409F", "Logitech G502 X LS", "usb-1/input2:1", HidppOnly, "aa-bb");

        var found = Discovery.Scan(Class, "/dev");

        var only = Assert.Single(found);
        Assert.Equal("/dev/hidraw9", only.Node);
        Assert.Equal(1, only.Index);
        Assert.Equal("Logitech G502 X LS", only.SysName);
        Assert.Equal("aa-bb", only.Uniq);
        Assert.Equal(0x409F, only.ProductId);
        Assert.True(only.ViaReceiver);
    }

    [Fact]
    public void A_mouse_on_its_cable_is_reached_directly()
    {
        if (!OperatingSystem.IsLinux()) return; // the tree is a Linux one
        Add(Usb, "0003:046D:C099.0010", 3, "hid-generic", "0003:0000046D:0000C099", "Logitech G502 X", "usb-2/input0", PlainMouse);
        Add(Usb, "0003:046D:C099.0011", 4, "logitech-hidpp-device", "0003:0000046D:0000C099", "Logitech G502 X", "usb-2/input1", HidppOnly);

        var only = Assert.Single(Discovery.Scan(Class, "/dev"));
        Assert.Equal("/dev/hidraw4", only.Node);
        Assert.Equal(0xFF, only.Index);
        Assert.False(only.ViaReceiver);
    }

    [Fact]
    public void Other_makers_and_an_empty_receiver_give_nothing()
    {
        if (!OperatingSystem.IsLinux()) return; // the tree is a Linux one
        Add(Usb, "0003:1B1C:0C1A.0002", 2, "hid-generic", "0003:00001B1C:00000C1A", "Other device", "usb-3/input0", HidppOnly);
        Add(Usb, "0003:046D:C547.000B", 9, "logitech-djreceiver", "0003:0000046D:0000C547", "Logitech USB Receiver", "usb-1/input2", HidppOnly);

        Assert.Empty(Discovery.Scan(Class, "/dev"));
    }

    [Fact]
    public void A_missing_sysfs_gives_nothing()
    {
        if (!OperatingSystem.IsLinux()) return; // the tree is a Linux one
        Assert.Empty(Discovery.Scan(Path.Combine(_root, "nope"), "/dev"));
    }
}
