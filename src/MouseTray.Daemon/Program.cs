using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace MouseTray.Daemon;

internal static class Program
{
    /// <summary>Marks this program's requests to the devices; the window uses another number.</summary>
    private const byte SoftwareId = 0x0D;

    /// <summary>
    /// "--status" runs beside the tray app, so it needs a number of its own: with the same one, each would take
    /// the other's answers for its own.
    /// </summary>
    private const byte StatusSoftwareId = 0x0E;

    private const string BusName = "io.github.mousetray.Daemon";

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (OperatingSystem.IsWindows()) WinApp.UseParentConsole(); // a windowed program has no console of its own
            switch (args[0])
            {
                case "--version":
                    Console.WriteLine(typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
                    return 0;
                case "--status":
                    return PrintStatus(args);
                case "--watch":
                    return Watch(args);
                case "--autostart":
                    // "on" and "off" set starting at login; anything else only reports.
                    if (args.Length > 1 && args[1] is "on" or "off")
                        Autostart.Set(args[1] == "on", Path.Combine(AppContext.BaseDirectory, Host.Current.ProgramFile("mousetray")));
                    Console.WriteLine(Autostart.Enabled ? "starts at login" : "does not start at login");
                    return 0;
                case "--hid" when OperatingSystem.IsWindows():
                    return WinApp.PrintHidPaths();
                case "--demo" when OperatingSystem.IsWindows():
                    return WinApp.Run(SoftwareId, OpenWindow, demo: true);
                default:
                    Console.WriteLine("mousetray            run in the tray");
                    Console.WriteLine("mousetray --status   print each device's battery and DPI, then exit");
                    Console.WriteLine("mousetray --status --paths   the same, and where each device was found");
                    Console.WriteLine("mousetray --autostart [on|off]   start at login, or say whether it does");
                    Console.WriteLine("mousetray --watch [seconds]   write down everything the mouse says for a while (default 30), to find a fault");
                    if (OperatingSystem.IsWindows())
                    {
                        Console.WriteLine("mousetray --hid      list what Windows shows of every Logitech HID path (for a mouse that is not found)");
                        Console.WriteLine("mousetray --demo     run in the tray with a made-up mouse, to see the icon, menu and prompt");
                    }
                    Console.WriteLine("mousetray --version");
                    return args[0] is "--help" or "-h" ? 0 : 2;
            }
        }

        if (OperatingSystem.IsWindows()) return WinApp.Run(SoftwareId, OpenWindow);
        return await RunOnLinuxAsync();
    }

    private static async Task<int> RunOnLinuxAsync()
    {
        string? address = Address.Session;
        if (address == null)
        {
            Console.Error.WriteLine("no desktop session bus: the tray needs one");
            return 1;
        }
        using var bus = new Connection(address);
        await bus.ConnectAsync();
        if (!await OwnNameAsync(bus))
        {
            Console.Error.WriteLine("mousetray is already running");
            return 0;
        }

        var quit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new DeviceWatcher(SoftwareId);
        var notifier = new Notifier(bus);
        var toaster = new Toaster();
        DeviceStatus? shown = null; // the device the pill is about when asked for by hand
        var tray = new Tray(bus, OpenWindow, () => quit.TrySetResult(), watcher.SetDpiIndex, () =>
        {
            if (shown is { } device) toaster.Show(device);
        });

        watcher.Changed += tray.Update;
        watcher.Changed += (devices, _) =>
        {
            DeviceStatus? pick = null;
            foreach (var d in devices)
            {
                if (d.Dpi != null && (pick == null || (d.Online && !pick.Online))) pick = d;
            }
            shown = pick;
        };
        watcher.DpiChanged += device =>
        {
            if (watcher.Settings.ShowDpiPopup) toaster.Show(device);
        };
        watcher.Alert += (device, alert) => _ = notifier.ShowAsync(device, alert);
        await tray.StartAsync();

        using var updates = new UpdateWatch(() => watcher.Settings);
        updates.Available += (update, announce) =>
        {
            tray.SetUpdate(update);
            if (announce) _ = notifier.ShowUpdateAsync(update);
        };
        updates.Start();

        var thread = new Thread(watcher.Run) { IsBackground = true, Name = "devices" };
        thread.Start();

        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => quit.TrySetResult());
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            quit.TrySetResult();
        });
        await Task.WhenAny(quit.Task, bus.DisconnectedAsync()); // the bus goes when the session ends

        watcher.Stop();
        thread.Join(3000);
        return 0;
    }

    /// <summary>Only one tray icon per session: the first to hold the name wins.</summary>
    private static async Task<bool> OwnNameAsync(Connection bus)
    {
        var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su");
        writer.WriteString(BusName);
        writer.WriteUInt32(4); // do not queue
        uint result = await bus.CallMethodAsync(writer.CreateMessage(), static (Message m, object? _) => m.GetBodyReader().ReadUInt32());
        return result is 1 or 4;
    }

    /// <summary>Starts the window, which is a program of its own so that it costs nothing while closed.</summary>
    private static void OpenWindow()
    {
        string gui = Path.Combine(AppContext.BaseDirectory, Host.Current.ProgramFile("mousetray-gui"));
        try
        {
            if (!File.Exists(gui))
            {
                Console.Error.WriteLine("the window is not installed: " + gui);
                return;
            }
            if (OperatingSystem.IsWindows()) WinApp.LetWindowComeToFront();
            var start = new ProcessStartInfo(gui) { UseShellExecute = false };
            if (Tray.ActivationToken is { Length: > 0 } token)
            {
                start.Environment["XDG_ACTIVATION_TOKEN"] = token;
                start.Environment["DESKTOP_STARTUP_ID"] = token;
                Tray.ActivationToken = null;
            }
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine("cannot open the window: " + ex.Message);
        }
    }

    /// <summary>
    /// Follows the devices the way the tray app does and writes down every report they send and what is made
    /// of it, into a text file. For finding out why something does not show on one computer.
    /// </summary>
    private static int Watch(string[] args)
    {
        int seconds = args.Length > 1 && int.TryParse(args[1], out int given) ? Math.Clamp(given, 5, 600) : 30;
        string file = Path.Combine(Path.GetTempPath(), "mousetray-watch.txt");
        using var output = new StreamWriter(file, false);
        var clock = Stopwatch.StartNew();
        var gate = new object();
        void Say(string line)
        {
            lock (gate)
            {
                string stamped = $"{clock.ElapsedMilliseconds,6} {line}";
                output.WriteLine(stamped);
                output.Flush();
                Console.WriteLine(stamped);
            }
        }

        Say("MouseTray " + (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown") + " on " + RuntimeInformation.OSDescription);
        foreach (var where in Host.Current.Scan())
            Say($"found: slot {where.Index}  product {where.ProductId:X4}  {where.SysName}  {where.Node}" + (where.ShortNode != null ? "  + short reports" : "") + (where.Unlisted ? "  (slot not listed by the system)" : ""));

        string last = "";
        long lastAt = -1000;
        HidppDevice.Trace = (reader, raw) =>
        {
            string hex = Convert.ToHexString(raw);
            lock (gate)
            {
                // Each slot of a receiver reads the same reports: once is enough.
                if (hex == last && clock.ElapsedMilliseconds - lastAt < 60) return;
                last = hex;
                lastAt = clock.ElapsedMilliseconds;
            }
            Say("report " + hex);
        };
        var watcher = new DeviceWatcher(StatusSoftwareId);
        watcher.Changed += (devices, _) =>
        {
            if (devices.Count == 0) Say("state: no device");
            foreach (var d in devices)
                Say($"state: {d.Name}  online {d.Online}  battery {(d.Battery is { } b ? b.Percent + "% " + b.Charge : "unknown")}  dpi {d.Dpi?.ToString() ?? "unknown"}  step {d.DpiIndex} of [{string.Join(',', d.DpiSteps)}]");
        };
        watcher.DpiChanged += d => Say($"DPI CHANGED to {d.Dpi}: the tray app shows the pill here");
        var thread = new Thread(watcher.Run) { IsBackground = true, Name = "devices" };
        thread.Start();
        Say($"watching for {seconds} seconds: press the DPI button on the mouse a few times now");
        Thread.Sleep(seconds * 1000);
        watcher.Stop();
        thread.Join(3000);
        HidppDevice.Trace = null;
        Say("done");
        Console.WriteLine("Saved in " + file);
        return 0;
    }

    private static int PrintStatus(string[] args)
    {
        var found = Host.Current.Scan();
        if (args.Length > 1 && args[1] == "--paths")
        {
            foreach (var where in found) Console.WriteLine($"{where.Key}  product {where.ProductId:X4}  {where.SysName}" + (where.ShortNode != null ? "  + short reports" : ""));
        }
        if (found.Count == 0)
        {
            Console.WriteLine("No Logitech HID++ device found.");
            return 1;
        }
        foreach (var where in found)
        {
            try
            {
                using var device = new LogiDevice(where, StatusSoftwareId);
                if (!device.Connect())
                {
                    // A slot nobody vouches for that is silent is most likely empty: say nothing about it.
                    if (!(device.Absent && where.Unlisted)) Console.WriteLine($"{where.SysName} ({where.Node}, slot {where.Index}): asleep, off, or not an HID++ 2.0 device");
                    continue;
                }
                Console.WriteLine($"{device.Name} ({where.Node}, slot {where.Index})");
                Console.WriteLine($"  speaks: battery {(device.HasBattery ? "yes" : "no")}, DPI {(device.HasDpi ? "yes" : "no")}, onboard profiles {(device.HasOnboardProfiles ? "yes" : "no")}");
                if (device.HasBattery)
                {
                    var b = device.ReadBattery();
                    Console.WriteLine($"  battery: {(b.Estimated ? "about " : "")}{b.Percent}%, {b.Charge}");
                }
                if (device.HasDpi)
                {
                    Console.WriteLine($"  dpi: {device.ReadDpi()}" + (device.DpiRange is { } r ? $" (accepts {r.Min} to {r.Max} in steps of {r.Step})" : ""));
                }
                if (device.HasOnboardProfiles && device.Onboard is { } o)
                {
                    bool onboard = device.ReadOnboardMode();
                    Console.WriteLine($"  profiles: {o.ProfileCount} slots, {o.ButtonCount} buttons, " +
                                      (onboard ? $"profile {device.ReadCurrentProfile()} active, DPI step {device.ReadDpiIndex() + 1}" : "driven by software"));
                }
            }
            catch (Exception ex) when (ex is IOException or HidppException or TimeoutException)
            {
                Console.WriteLine($"{where.SysName} ({where.Node}): {ex.Message}");
            }
        }
        return 0;
    }
}
