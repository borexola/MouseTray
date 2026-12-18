using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MouseTray.Daemon;

/// <summary>
/// Looks for a newer release shortly after the start and then once a day, when the setting allows it. The
/// asking is done by the window program in a mode of its own, so no network code lives in the tray app.
/// </summary>
public sealed class UpdateWatch : IDisposable
{
    private readonly Func<Settings> _settings;
    private readonly Timer _timer;

    /// <param name="settings">The settings as they are now.</param>
    public UpdateWatch(Func<Settings> settings)
    {
        _settings = settings;
        _timer = new Timer(_ => Check(), null, TimeSpan.FromSeconds(45), TimeSpan.FromHours(24));
    }

    /// <summary>
    /// Raised when a newer release is known. The flag is true the first time for each version: the moment to
    /// tell the user, and not only show it in the menu.
    /// </summary>
    public event Action<UpdateInfo, bool>? Available;

    /// <summary>What an earlier check found, so the menu can show it at once.</summary>
    public void Start()
    {
        if (_settings().CheckForUpdates && Updates.Known() is { } known) Available?.Invoke(known, false);
    }

    private void Check()
    {
        try
        {
            if (!_settings().CheckForUpdates) return;
            string gui = Path.Combine(AppContext.BaseDirectory, Host.Current.ProgramFile("mousetray-gui"));
            if (!File.Exists(gui)) return;
            var start = new ProcessStartInfo(gui) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--check-update");
            using (var process = Process.Start(start))
            {
                if (process == null) return;
                if (!process.WaitForExit(40_000))
                {
                    process.Kill();
                    return;
                }
            }
            if (Updates.Known() is { } info) Available?.Invoke(info, Updates.TakeNotice(info));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("update check failed: " + ex.Message);
        }
    }

    public void Dispose() => _timer.Dispose();
}
