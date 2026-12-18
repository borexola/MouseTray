using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MouseTray;

/// <summary>A release that is newer than the program that is running.</summary>
public sealed record UpdateInfo(string Version, string Url);

/// <summary>
/// Knowing about newer releases. The newest release is asked for from GitHub once a day (by the window program,
/// so the tray app carries no network code) and written to a small file that both programs read.
/// </summary>
public static class Updates
{
    public const string LatestApi = "https://api.github.com/repos/borexola/MouseTray/releases/latest";
    public const string ReleasesPage = "https://github.com/borexola/MouseTray/releases/latest";

    /// <summary>The version of the running program, such as "0.1.0".</summary>
    public static string Current
    {
        get
        {
            string text = typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            return Parse(text)?.ToString() ?? "0.0.0";
        }
    }

    /// <summary>"v0.2.0", "0.2.0+abc123" and "0.2" all give a version; anything else gives null.</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) text = text[..cut];
        if (!text.Contains('.')) text += ".0";
        return Version.TryParse(text, out var version) ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0)) : null;
    }

    public static bool IsNewer(string? candidate, string current) =>
        Parse(candidate) is { } c && Parse(current) is { } now && c > now;

    /// <summary>What GitHub's answer about the newest release says, when that release is newer than <paramref name="current"/>.</summary>
    public static UpdateInfo? FromJson(string json, string current)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return null;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
            if (Parse(tag.GetString()) is not { } version || !IsNewer(version.ToString(), current)) return null;
            // Only ever a page of this project: the address comes from the network and is opened in a browser.
            string url = root.TryGetProperty("html_url", out var page) && page.ValueKind == JsonValueKind.String ? page.GetString() ?? "" : "";
            if (!url.StartsWith("https://github.com/borexola/MouseTray/", StringComparison.Ordinal)) url = ReleasesPage;
            return new UpdateInfo(version.ToString(), url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string StateFile => Path.Combine(Settings.Folder, "update.txt");

    /// <summary>Writes down the outcome of a check: the newer release, or that there is none.</summary>
    public static void Save(UpdateInfo? info, string? file = null)
    {
        file ??= StateFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string notified = Read(file).Notified;
        File.WriteAllLines(file, new[] { info?.Version ?? "", info?.Url ?? "", notified });
    }

    /// <summary>The newer release the last check found, if it is still newer than what is running.</summary>
    public static UpdateInfo? Known(string? current = null, string? file = null)
    {
        var (version, url, _) = Read(file ?? StateFile);
        if (!IsNewer(version, current ?? Current)) return null;
        return new UpdateInfo(version, url.StartsWith("https://github.com/borexola/MouseTray/", StringComparison.Ordinal) ? url : ReleasesPage);
    }

    /// <summary>True the first time it is asked about a version: each release is announced once.</summary>
    public static bool TakeNotice(UpdateInfo info, string? file = null)
    {
        file ??= StateFile;
        var (version, url, notified) = Read(file);
        if (notified == info.Version) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllLines(file, new[] { version, url, info.Version });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    private static (string Version, string Url, string Notified) Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return ("", "", "");
            string[] lines = File.ReadAllLines(file);
            return (lines.Length > 0 ? lines[0].Trim() : "", lines.Length > 1 ? lines[1].Trim() : "", lines.Length > 2 ? lines[2].Trim() : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ("", "", "");
        }
    }

    /// <summary>Opens a web page in the user's browser.</summary>
    public static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return;
        try
        {
            if (OperatingSystem.IsWindows()) using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
            else
            {
                var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                start.ArgumentList.Add(url);
                using (Process.Start(start)) { }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine("cannot open the browser: " + ex.Message);
        }
    }
}
