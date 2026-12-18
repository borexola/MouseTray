using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MouseTray;

public enum BindingKind
{
    MouseButton,
    Key,
    Media,
    Function,
    Macro,
    Disabled,
    Unknown,
}

/// <summary>What one button does, as the four bytes the mouse stores for it.</summary>
public readonly record struct ButtonBinding(byte B0, byte B1, byte B2, byte B3)
{
    public const byte ModCtrl = 0x01, ModShift = 0x02, ModAlt = 0x04, ModSuper = 0x08;

    public static readonly ButtonBinding Disabled = new(0xFF, 0xFF, 0xFF, 0xFF);

    /// <param name="mask">Bit per mouse button: 1 left, 2 right, 4 middle, 8 back, 16 forward.</param>
    public static ButtonBinding Mouse(int mask) => new(0x80, 0x01, (byte)(mask >> 8), (byte)mask);

    /// <param name="modifiers">ModCtrl, ModShift, ModAlt, ModSuper, combined.</param>
    /// <param name="usage">USB keyboard usage, 0 for the modifiers alone.</param>
    public static ButtonBinding Key(byte modifiers, byte usage) => new(0x80, 0x02, modifiers, usage);

    /// <param name="usage">USB consumer-control usage, such as 0xE9 for volume up.</param>
    public static ButtonBinding Media(int usage) => new(0x80, 0x03, (byte)(usage >> 8), (byte)usage);

    public static ButtonBinding Function(byte code) => new(0x90, code, 0, 0);

    public BindingKind Kind => B0 switch
    {
        0x80 when B1 == 0x01 => BindingKind.MouseButton,
        0x80 when B1 == 0x02 => BindingKind.Key,
        0x80 when B1 == 0x03 => BindingKind.Media,
        0x90 => BindingKind.Function,
        0x00 => BindingKind.Macro,
        0xFF => BindingKind.Disabled,
        _ => BindingKind.Unknown,
    };

    public int MouseMask => (B2 << 8) | B3;
    public byte Modifiers => B2;
    public byte KeyUsage => B3;
    public int MediaUsage => (B2 << 8) | B3;
    public byte FunctionCode => B1;

    /// <summary>A short description for people, such as "Ctrl+Shift+T" or "Volume up".</summary>
    public string Describe()
    {
        switch (Kind)
        {
            case BindingKind.MouseButton:
                return Names.MouseButtons.TryGetValue(MouseMask, out string? mb) ? mb : $"Mouse buttons 0x{MouseMask:X}";
            case BindingKind.Key:
                var sb = new StringBuilder();
                if ((Modifiers & (ModCtrl | 0x10)) != 0) sb.Append("Ctrl+");
                if ((Modifiers & (ModShift | 0x20)) != 0) sb.Append("Shift+");
                if ((Modifiers & (ModAlt | 0x40)) != 0) sb.Append("Alt+");
                if ((Modifiers & (ModSuper | 0x80)) != 0) sb.Append("Super+");
                if (KeyUsage != 0) sb.Append(Names.KeyName(KeyUsage));
                else if (sb.Length > 0) sb.Length--;
                return sb.Length == 0 ? "No key" : sb.ToString();
            case BindingKind.Media:
                return Names.Media.TryGetValue(MediaUsage, out string? media) ? media : $"Media key 0x{MediaUsage:X}";
            case BindingKind.Function:
                return Names.Functions.TryGetValue(FunctionCode, out string? fn) ? fn : $"Mouse function 0x{FunctionCode:X2}";
            case BindingKind.Macro:
                return "Macro";
            case BindingKind.Disabled:
                return "Disabled";
            default:
                return string.Create(CultureInfo.InvariantCulture, $"Unknown ({B0:X2} {B1:X2} {B2:X2} {B3:X2})");
        }
    }
}

/// <summary>Names for what a button can be set to. The lists are also what the window offers to choose from.</summary>
public static class Names
{
    public static readonly IReadOnlyDictionary<int, string> MouseButtons = new Dictionary<int, string>
    {
        [0x01] = "Left click", [0x02] = "Right click", [0x04] = "Middle click", [0x08] = "Back", [0x10] = "Forward",
    };

    public static readonly IReadOnlyDictionary<int, string> Media = new Dictionary<int, string>
    {
        [0xCD] = "Play / pause", [0xB5] = "Next track", [0xB6] = "Previous track", [0xB7] = "Stop",
        [0xE2] = "Mute", [0xE9] = "Volume up", [0xEA] = "Volume down",
        [0x192] = "Calculator", [0x194] = "File manager", [0x18A] = "Email", [0x223] = "Browser home",
        [0x224] = "Browser back", [0x225] = "Browser forward", [0x227] = "Browser refresh", [0x221] = "Search",
    };

    public static readonly IReadOnlyDictionary<int, string> Functions = new Dictionary<int, string>
    {
        [0x01] = "Wheel tilt left", [0x02] = "Wheel tilt right", [0x03] = "DPI up", [0x04] = "DPI down",
        [0x05] = "DPI cycle", [0x06] = "Default DPI", [0x07] = "DPI shift (while held)", [0x08] = "Next profile",
        [0x09] = "Previous profile", [0x0A] = "Cycle profiles", [0x0B] = "G-Shift (while held)", [0x0C] = "Show battery level",
    };

    // USB keyboard usages. Order within the groups is the order of the usage numbers.
    private static readonly string[] Punctuation = { "Enter", "Esc", "Backspace", "Tab", "Space", "-", "=", "[", "]", "\\", "#", ";", "'", "`", ",", ".", "/", "Caps Lock" };
    private static readonly string[] Navigation = { "Print Screen", "Scroll Lock", "Pause", "Insert", "Home", "Page Up", "Delete", "End", "Page Down", "Right", "Left", "Down", "Up", "Num Lock" };
    private static readonly string[] Keypad = { "Num /", "Num *", "Num -", "Num +", "Num Enter", "Num 1", "Num 2", "Num 3", "Num 4", "Num 5", "Num 6", "Num 7", "Num 8", "Num 9", "Num 0", "Num ." };

    public static string KeyName(byte usage)
    {
        if (usage is >= 0x04 and <= 0x1D) return ((char)('A' + usage - 0x04)).ToString();
        if (usage is >= 0x1E and <= 0x26) return ((char)('1' + usage - 0x1E)).ToString();
        if (usage == 0x27) return "0";
        if (usage is >= 0x28 and <= 0x39) return Punctuation[usage - 0x28];
        if (usage is >= 0x3A and <= 0x45) return "F" + (usage - 0x3A + 1).ToString(CultureInfo.InvariantCulture);
        if (usage is >= 0x46 and <= 0x53) return Navigation[usage - 0x46];
        if (usage is >= 0x54 and <= 0x63) return Keypad[usage - 0x54];
        if (usage == 0x65) return "Menu";
        if (usage is >= 0x68 and <= 0x73) return "F" + (usage - 0x68 + 13).ToString(CultureInfo.InvariantCulture);
        return $"Key 0x{usage:X2}";
    }

    /// <summary>The usage number for a key name as <see cref="KeyName"/> gives it, or 0 when there is none.</summary>
    public static byte KeyUsage(string name)
    {
        for (int u = 0x04; u <= 0x73; u++)
        {
            if (string.Equals(KeyName((byte)u), name, StringComparison.OrdinalIgnoreCase)) return (byte)u;
        }
        return 0;
    }
}

/// <summary>
/// One profile as stored in the mouse (profile format 1 to 3 without per-axis DPI). The bytes are kept as read,
/// and only the fields that are changed are touched, so everything this class does not understand (lighting,
/// macros, timeouts) goes back exactly as it came.
/// </summary>
public sealed class OnboardProfile
{
    public const int DpiSlots = 5;
    private const int ButtonsAt = 32, ShiftButtonsAt = 96, NameAt = 160, NameBytes = 48, MaxButtons = 16;

    private readonly byte[] _raw;

    public OnboardProfile(byte[] sector)
    {
        if (sector.Length < 210) throw new ArgumentException("a profile sector is at least 210 bytes", nameof(sector));
        _raw = (byte[])sector.Clone();
    }

    /// <summary>The whole sector, checksum included.</summary>
    public byte[] ToBytes()
    {
        var copy = (byte[])_raw.Clone();
        ushort crc = Crc(copy.AsSpan(0, copy.Length - 2));
        copy[^2] = (byte)(crc >> 8);
        copy[^1] = (byte)crc;
        return copy;
    }

    /// <summary>True when the stored checksum fits the data. Factory (ROM) profiles carry none.</summary>
    public bool ChecksumValid => Crc(_raw.AsSpan(0, _raw.Length - 2)) == ((_raw[^2] << 8) | _raw[^1]);

    /// <summary>Milliseconds between reports: 1 = 1000 Hz, 2 = 500 Hz, 4 = 250 Hz, 8 = 125 Hz.</summary>
    public int ReportRateMs
    {
        get => _raw[0];
        set => _raw[0] = (byte)value;
    }

    /// <summary>Which DPI step is active when the profile loads.</summary>
    public int DefaultDpiIndex
    {
        get => _raw[1];
        set => _raw[1] = (byte)value;
    }

    /// <summary>Which DPI step the "DPI shift" button switches to while held.</summary>
    public int ShiftDpiIndex
    {
        get => _raw[2];
        set => _raw[2] = (byte)value;
    }

    /// <summary>DPI of a step, 0 when the step is unused.</summary>
    public int GetDpi(int slot) => _raw[3 + 2 * slot] | (_raw[4 + 2 * slot] << 8);

    public void SetDpi(int slot, int dpi)
    {
        _raw[3 + 2 * slot] = (byte)dpi;
        _raw[4 + 2 * slot] = (byte)(dpi >> 8);
    }

    public ButtonBinding GetButton(int index, bool shifted = false)
    {
        int at = Offset(index, shifted);
        return new ButtonBinding(_raw[at], _raw[at + 1], _raw[at + 2], _raw[at + 3]);
    }

    public void SetButton(int index, ButtonBinding binding, bool shifted = false)
    {
        int at = Offset(index, shifted);
        _raw[at] = binding.B0;
        _raw[at + 1] = binding.B1;
        _raw[at + 2] = binding.B2;
        _raw[at + 3] = binding.B3;
    }

    private static int Offset(int index, bool shifted)
    {
        if (index is < 0 or >= MaxButtons) throw new ArgumentOutOfRangeException(nameof(index));
        return (shifted ? ShiftButtonsAt : ButtonsAt) + 4 * index;
    }

    /// <summary>The profile's name, empty when none is stored.</summary>
    public string Name
    {
        get
        {
            var span = _raw.AsSpan(NameAt, NameBytes);
            if (span[0] == 0xFF && span[1] == 0xFF) return "";
            string s = Encoding.Unicode.GetString(span);
            int end = s.IndexOf('\0');
            return end >= 0 ? s[..end] : s;
        }
    }

    /// <summary>CRC-16/CCITT-FALSE, which the mouse checks before it accepts a sector.</summary>
    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }
}

/// <summary>One line of the mouse's profile list (sector 0).</summary>
public readonly record struct ProfileEntry(int Sector, bool Enabled);

public static class ProfileDirectory
{
    public static List<ProfileEntry> Parse(ReadOnlySpan<byte> sector)
    {
        var list = new List<ProfileEntry>();
        for (int i = 0; i + 3 < sector.Length - 2; i += 4)
        {
            int number = (sector[i] << 8) | sector[i + 1];
            if (number == 0xFFFF) break;
            list.Add(new ProfileEntry(number, sector[i + 2] != 0));
        }
        return list;
    }
}
