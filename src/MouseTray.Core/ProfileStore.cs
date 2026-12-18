using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MouseTray;

/// <summary>Checks a profile before it goes to the mouse, and keeps a copy of what it replaces.</summary>
public static class ProfileStore
{
    public static string BackupFolder => Path.Combine(Settings.Folder, "backups");

    /// <summary>Why this profile should not be written, or null when it is fine.</summary>
    public static string? Problem(OnboardProfile profile, int buttonCount, DpiRange? range)
    {
        bool leftClick = false;
        for (int i = 0; i < buttonCount; i++)
        {
            var b = profile.GetButton(i);
            if (b.Kind == BindingKind.MouseButton && (b.MouseMask & 0x01) != 0) leftClick = true;
        }
        if (!leftClick) return "No button is set to Left click. Keep one, or the mouse cannot click.";

        int steps = 0;
        while (steps < OnboardProfile.DpiSlots && profile.GetDpi(steps) is not (0 or 0xFFFF)) steps++;
        if (steps == 0) return "Set at least one DPI step.";
        for (int i = steps; i < OnboardProfile.DpiSlots; i++)
        {
            if (profile.GetDpi(i) is not (0 or 0xFFFF)) return "DPI steps must be filled from the first one on, without gaps.";
        }
        if (range != null)
        {
            for (int i = 0; i < steps; i++)
            {
                int dpi = profile.GetDpi(i);
                if (dpi < range.Min || dpi > range.Max) return $"DPI step {i + 1} must be between {range.Min} and {range.Max}.";
            }
        }
        if (profile.DefaultDpiIndex >= steps) return "The default DPI step is not one of the filled steps.";
        if (profile.ShiftDpiIndex >= steps) return "The DPI shift step is not one of the filled steps.";
        if (profile.ReportRateMs is < 1 or > 8) return "The report rate is out of range.";
        return null;
    }

    /// <summary>Saves a sector as read from the mouse. Returns the file.</summary>
    public static string Backup(string deviceName, int sector, byte[] data, DateTime now, string? folder = null)
    {
        string dir = folder ?? BackupFolder;
        Directory.CreateDirectory(dir);
        string safe = new(deviceName.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        string file = Path.Combine(dir, string.Create(CultureInfo.InvariantCulture, $"{safe}_profile{sector}_{now:yyyyMMdd-HHmmss}.bin"));
        for (int n = 2; File.Exists(file); n++) file = Path.Combine(dir, string.Create(CultureInfo.InvariantCulture, $"{safe}_profile{sector}_{now:yyyyMMdd-HHmmss}_{n}.bin"));
        File.WriteAllBytes(file, data);
        return file;
    }

    /// <summary>Backups for one profile, newest first.</summary>
    public static List<string> Backups(string deviceName, int sector, string? folder = null)
    {
        string dir = folder ?? BackupFolder;
        if (!Directory.Exists(dir)) return new List<string>();
        string safe = new(deviceName.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        return Directory.GetFiles(dir, string.Create(CultureInfo.InvariantCulture, $"{safe}_profile{sector}_*.bin")).OrderByDescending(f => f, StringComparer.Ordinal).ToList();
    }
}

/// <summary>Starting the tray app at login.</summary>
public static class Autostart
{
    public static bool Enabled => Host.Current.AutostartEnabled;

    public static void Set(bool enabled, string trayProgram) => Host.Current.SetAutostart(enabled, trayProgram);
}
