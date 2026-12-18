using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace MouseTray.Gui;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // "--check-update [version]" asks for the newest release and leaves, without a window (see UpdateFetch).
        if (args.Length >= 1 && args[0] == "--check-update") return UpdateFetch.Run(args.Length > 1 ? args[1] : null);

        // "--screenshots <folder>" opens the window, saves a picture of each tab and leaves: used to check the layout.
        string? shots = args.Length == 2 && args[0] == "--screenshots" ? args[1] : null;
        // "--write-icons <folder>" saves the app icon as picture files and leaves: run once when the drawing changes.
        App.IconFolder = args.Length == 2 && args[0] == "--write-icons" ? args[1] : null;

        // "--toast <reading>" shows the DPI pill and nothing else (see ToastWindow).
        App.Toast = args.Length == 2 && args[0] == "--toast" ? args[1] : null;

        FileStream? onlyOne = null;
        if (shots == null && App.IconFolder == null && App.Toast == null)
        {
            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            string lockFile = Path.Combine(string.IsNullOrEmpty(runtime) ? Path.GetTempPath() : runtime, "mousetray-gui.lock");
            try
            {
                onlyOne = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Front.Ask(); // the window is open already: bring it to the front
                return 0;
            }
        }

        App.ScreenshotFolder = shots;
        int code = AppBuilder.Configure<App>().UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = "mousetray" }) // lets the desktop match the window to its app entry and icon
            .StartWithClassicDesktopLifetime(args);
        onlyOne?.Dispose();
        return code;
    }
}

internal sealed class App : Application
{
    public static string? ScreenshotFolder { get; set; }
    public static string? IconFolder { get; set; }
    public static string? Toast { get; set; }

    public override void Initialize()
    {
        Name = "MouseTray";
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (IconFolder != null)
            {
                AppIcon.WriteFiles(IconFolder);
                desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown());
            }
            else if (Toast != null) desktop.MainWindow = new ToastWindow(Toast);
            else
            {
                desktop.MainWindow = new MainWindow(ScreenshotFolder);
                if (ScreenshotFolder == null) Front.Listen(desktop.MainWindow);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
