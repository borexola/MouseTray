using System;
using System.IO;
using Xunit;

namespace MouseTray.Core.Tests;

public class DiscoveryScanTests
{
    /// <summary>
    /// A receiver's folder also holds "driver", whose uevent file nobody may read. Some kernels list it before
    /// the mouse; the mouse must be found all the same.
    /// </summary>
    [Fact]
    public void A_folder_that_cannot_be_read_does_not_hide_the_mouse()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        string root = Path.Combine(Path.GetTempPath(), "mousetray-scan-" + Guid.NewGuid().ToString("N"));
        try
        {
            string receiver = Path.Combine(root, "devices", "0003:046D:C547.000B");
            string mouse = Path.Combine(receiver, "0003:046D:409F.000D");
            string driver = Path.Combine(receiver, "driver");
            Directory.CreateDirectory(Path.Combine(receiver, "hidraw", "hidraw7"));
            Directory.CreateDirectory(mouse);
            Directory.CreateDirectory(driver);
            Directory.CreateDirectory(Path.Combine(root, "class"));
            File.WriteAllText(Path.Combine(receiver, "uevent"), "DRIVER=logitech-djreceiver\nHID_ID=0003:0000046D:0000C547\nHID_NAME=Logitech USB Receiver\nHID_PHYS=usb-1/input2\n");
            File.WriteAllBytes(Path.Combine(receiver, "report_descriptor"), new byte[] { 0x06, 0x00, 0xFF, 0x09, 0x02, 0xA1, 0x01, 0x85, 0x11, 0xC0 });
            File.WriteAllText(Path.Combine(mouse, "uevent"), "DRIVER=logitech-hidpp-device\nHID_ID=0003:0000046D:0000409F\nHID_NAME=Test Mouse\nHID_PHYS=usb-1/input2:1\n");
            string locked = Path.Combine(driver, "uevent");
            File.WriteAllText(locked, "");
            File.SetUnixFileMode(locked, UnixFileMode.UserWrite);
            Directory.CreateSymbolicLink(Path.Combine(root, "class", "hidraw7"), Path.Combine(receiver, "hidraw", "hidraw7"));

            var found = Discovery.Scan(Path.Combine(root, "class"), "/dev");

            var only = Assert.Single(found);
            Assert.Equal("Test Mouse", only.SysName);
            Assert.Equal(1, only.Index);
            Assert.Equal("/dev/hidraw7", only.Node);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
