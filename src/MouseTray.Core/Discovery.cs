using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MouseTray;

/// <summary>Where a Logitech HID++ device can be reached.</summary>
/// <param name="Node">The hidraw file to open.</param>
/// <param name="Index">Slot on a receiver (1 to 6), or 0xFF for a device on its own cable or Bluetooth.</param>
/// <param name="SysName">The name the kernel reports, such as "Logitech G502 X LS".</param>
/// <param name="Uniq">Serial-like id from the kernel, may be empty.</param>
public sealed record DeviceRef(string Node, byte Index, string SysName, string Uniq, int ProductId, bool ViaReceiver)
{
    /// <summary>Windows only: the path that takes short reports, when the device has a separate one.</summary>
    public string? ShortNode { get; init; }

    /// <summary>
    /// True for a receiver slot that was not looked up: the system does not list the receiver's devices (Windows,
    /// or Linux without the Logitech receiver driver), so every slot is offered and the empty ones never answer.
    /// </summary>
    public bool Unlisted { get; init; }

    public string Key => Node + ":" + Index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Finds Logitech HID++ devices from sysfs alone: nothing is opened and nothing is sent.
///
/// A wireless device is reached through its receiver's control node, which carries only HID++ traffic. The
/// device's own node is avoided on purpose: it also delivers every mouse movement, a thousand reports a second.
/// </summary>
public static class Discovery
{
    private const string LogitechVendor = "0000046D";

    public static List<DeviceRef> Scan(string sysHidraw = "/sys/class/hidraw", string dev = "/dev")
    {
        var found = new List<DeviceRef>();
        if (!Directory.Exists(sysHidraw)) return found;
        foreach (string entry in Directory.GetDirectories(sysHidraw, "hidraw*"))
        {
            try
            {
                Inspect(entry, dev, found);
            }
            catch (IOException) { }                // unplugged while we looked
            catch (UnauthorizedAccessException) { }
        }
        found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return found;
    }

    private static void Inspect(string entry, string dev, List<DeviceRef> found)
    {
        string node = Path.Combine(dev, Path.GetFileName(entry));
        // /sys/class/hidraw/hidrawN links to .../<hid device>/hidraw/hidrawN: the HID device is two levels up.
        string? hidDir = Path.GetDirectoryName(Path.GetDirectoryName(RealPath(entry)));
        if (hidDir == null || !File.Exists(Path.Combine(hidDir, "uevent"))) return;
        var info = ReadUevent(Path.Combine(hidDir, "uevent"));
        if (!TryId(info, out string vendor, out int product) || vendor != LogitechVendor) return;
        if (!HasHidppReport(ReadSmallFile(Path.Combine(hidDir, "report_descriptor")))) return;

        info.TryGetValue("DRIVER", out string? driver);
        if (driver == "logitech-djreceiver")
        {
            foreach (string child in Directory.GetDirectories(hidDir))
            {
                string childUevent = Path.Combine(child, "uevent");
                if (!File.Exists(childUevent)) continue;
                Dictionary<string, string> c;
                try
                {
                    c = ReadUevent(childUevent);
                }
                // Not every folder here is a device: "driver" has a uevent file that nobody may read, and which
                // folder comes first depends on the kernel. One that cannot be read must not hide the others.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (!TryId(c, out string cv, out int cp) || cv != LogitechVendor) continue;
                if (!c.TryGetValue("HID_PHYS", out string? phys)) continue;
                int colon = phys.LastIndexOf(':');
                if (colon < 0 || !byte.TryParse(phys.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out byte slot)) continue;
                if (slot is < 1 or > 6) continue;
                found.Add(new DeviceRef(node, slot, c.GetValueOrDefault("HID_NAME", "Logitech device"), c.GetValueOrDefault("HID_UNIQ", ""), cp, true));
            }
            return;
        }

        // A receiver's child has its own node too; the receiver entry above already covers it.
        string? parent = Path.GetDirectoryName(hidDir);
        if (parent != null && File.Exists(Path.Combine(parent, "uevent")) &&
            ReadUevent(Path.Combine(parent, "uevent")).GetValueOrDefault("DRIVER") == "logitech-djreceiver") return;

        if (Host.IsReceiver(product))
        {
            // A receiver the system's Logitech driver has not taken (an older kernel and a newer receiver, say):
            // its devices are not listed, so offer each slot and let the empty ones stay silent.
            for (byte slot = 1; slot <= Host.ReceiverSlots; slot++)
                found.Add(new DeviceRef(node, slot, "Logitech wireless device", "", product, true) { Unlisted = true });
            return;
        }

        found.Add(new DeviceRef(node, 0xFF, info.GetValueOrDefault("HID_NAME", "Logitech device"), info.GetValueOrDefault("HID_UNIQ", ""), product, false));
    }

    /// <summary>sysfs files claim to be a page long and then deliver less, which File.ReadAllBytes takes for an error.</summary>
    private static byte[] ReadSmallFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, false);
        var buffer = new byte[4096];
        int total = 0, n;
        while (total < buffer.Length && (n = stream.Read(buffer, total, buffer.Length - total)) > 0) total += n;
        return buffer.AsSpan(0, total).ToArray();
    }

    private static string RealPath(string path)
    {
        var target = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
        return target?.FullName ?? Path.GetFullPath(path);
    }

    private static Dictionary<string, string> ReadUevent(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(path))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) map[line[..eq]] = line[(eq + 1)..];
        }
        return map;
    }

    /// <summary>HID_ID is "bus:vendor:product", each in hex.</summary>
    private static bool TryId(Dictionary<string, string> uevent, out string vendor, out int product)
    {
        vendor = "";
        product = 0;
        if (!uevent.TryGetValue("HID_ID", out string? id)) return false;
        string[] parts = id.Split(':');
        if (parts.Length != 3) return false;
        vendor = parts[1].ToUpperInvariant();
        return int.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out product);
    }

    /// <summary>True when the descriptor declares the long HID++ report (id 0x11) in a vendor-defined page.</summary>
    internal static bool HasHidppReport(ReadOnlySpan<byte> descriptor)
    {
        bool vendorPage = false, longReport = false;
        for (int i = 0; i + 1 < descriptor.Length; i++)
        {
            if (descriptor[i] == 0x85 && descriptor[i + 1] == 0x11) longReport = true;
            if (descriptor[i] == 0x06 && i + 2 < descriptor.Length && descriptor[i + 2] == 0xFF) vendorPage = true;
        }
        return vendorPage && longReport;
    }
}
