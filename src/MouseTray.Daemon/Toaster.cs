using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace MouseTray.Daemon;

/// <summary>
/// Shows the DPI pill on the desktop. The pill is drawn by the window program in a mode of its own, started
/// when needed and gone two seconds later, so nothing of it stays in memory. Quick presses in a row go to the
/// pill that is already up.
/// </summary>
public sealed class Toaster
{
    private readonly object _lock = new();
    private Process? _pill;
    private long _lastSent;

    public void Show(DeviceStatus device)
    {
        if (device.Dpi is not { } dpi) return;
        var inv = CultureInfo.InvariantCulture;
        string reading = string.Join('|',
            dpi.ToString(inv),
            device.DpiIndex.ToString(inv),
            string.Join(',', device.DpiSteps),
            (device.Battery?.Percent ?? -1).ToString(inv),
            device.Battery is { OnPower: true } ? "1" : "0");

        lock (_lock)
        {
            long now = Environment.TickCount64;
            try
            {
                // A pill that has been up for a while is about to leave: only a fresh one is worth writing to.
                if (_pill is { HasExited: false } && now - _lastSent < 1200)
                {
                    _pill.StandardInput.WriteLine(reading);
                    _pill.StandardInput.Flush();
                    _lastSent = now;
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }

            string gui = Path.Combine(AppContext.BaseDirectory, Host.Current.ProgramFile("mousetray-gui"));
            try
            {
                _pill?.Dispose();
                _pill = null;
                if (!File.Exists(gui)) return;
                var start = new ProcessStartInfo(gui) { UseShellExecute = false, RedirectStandardInput = true };
                start.ArgumentList.Add("--toast");
                start.ArgumentList.Add(reading);
                _pill = Process.Start(start);
                _lastSent = now;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                Console.Error.WriteLine("cannot show the DPI pill: " + ex.Message);
            }
        }
    }
}
