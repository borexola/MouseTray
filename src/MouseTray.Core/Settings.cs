using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MouseTray;

/// <summary>User settings, kept in settings.json (~/.config/MouseTray on Linux, %APPDATA%\\MouseTray on Windows). The tray app reloads them when the file changes.</summary>
public sealed class Settings
{
    /// <summary>Prompt to charge at or below this percentage.</summary>
    public int LowPercent { get; set; } = 20;

    /// <summary>Prompt urgently at or below this percentage.</summary>
    public int CriticalPercent { get; set; } = 10;

    /// <summary>Repeat the low prompt this often while still running down. 0 = once only.</summary>
    public int RemindMinutes { get; set; } = 30;

    /// <summary>Repeat the critical prompt this often. 0 = once only.</summary>
    public int CriticalRemindMinutes { get; set; } = 10;

    public bool NotifyWhenFull { get; set; } = true;

    /// <summary>Show the percentage as text next to the tray icon.</summary>
    public bool ShowPercent { get; set; }

    /// <summary>Show the current DPI as text next to the tray icon.</summary>
    public bool ShowDpi { get; set; }

    /// <summary>Show a pill on the desktop for a moment when the DPI changes.</summary>
    public bool ShowDpiPopup { get; set; } = true;

    /// <summary>Ask GitHub once a day whether there is a newer release, and say so when there is.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// "mouse" for a mouse that fills with the charge level, "outline" for a plain mouse in the panel's own style,
    /// "battery" for the desktop's battery icon.
    /// </summary>
    public string TrayIcon { get; set; } = "mouse";

    /// <summary>How often to ask the device for its battery level, on top of the changes it reports by itself.</summary>
    public int PollSeconds { get; set; } = 300;

    public static string Folder => Host.Current.SettingsFolder;

    public static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>The saved settings, or the defaults when there are none or the file cannot be read.</summary>
    public static Settings Load(string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(file), SettingsJson.Default.Settings);
                if (loaded != null) return loaded.Normalized();
            }
        }
        catch (JsonException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new Settings();
    }

    public void Save(string? path = null)
    {
        string file = path ?? FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Normalized(), SettingsJson.Default.Settings));
        File.Move(temp, file, overwrite: true); // whole file or nothing; the tray app sees one change
    }

    /// <summary>Keeps every value inside a range that makes sense, whatever the file said.</summary>
    public Settings Normalized()
    {
        LowPercent = Math.Clamp(LowPercent, 1, 95);
        CriticalPercent = Math.Clamp(CriticalPercent, 0, LowPercent);
        RemindMinutes = Math.Clamp(RemindMinutes, 0, 24 * 60);
        CriticalRemindMinutes = Math.Clamp(CriticalRemindMinutes, 0, 24 * 60);
        PollSeconds = Math.Clamp(PollSeconds, 30, 3600);
        if (TrayIcon is not ("battery" or "outline")) TrayIcon = "mouse";
        return this;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext
{
}
