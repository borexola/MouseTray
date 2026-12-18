using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace MouseTray.Daemon;

/// <summary>
/// The tray app on Windows: a notification-area icon on a hidden window, straight on the Win32 calls, so that like
/// the Linux one it needs no window toolkit. Hovering shows the battery and DPI, a left click opens the window,
/// a right click the menu, a middle click the DPI pill. Prompts are the icon's own notifications.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WinApp
{
    private const uint WmApp = 0x8000, WmTray = WmApp + 1, WmRefresh = WmApp + 2, WmNotify = WmApp + 3;
    private const uint WmDestroy = 0x0002, WmClose = 0x0010, WmNull = 0, WmPower = 0x0218;
    private const uint WmLeftUp = 0x0202, WmLeftDouble = 0x0203, WmRightUp = 0x0205, WmMiddleUp = 0x0208, WmContextMenu = 0x007B;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10;
    private const uint MfString = 0, MfGrayed = 1, MfChecked = 8, MfPopup = 0x10, MfSeparator = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, MenuName, ClassName, SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [LibraryImport("user32", EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static partial ushort RegisterClass(WindowClass* windowClass);

    [LibraryImport("user32", EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static partial nint CreateWindow(uint exStyle, nint className, nint title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(Message* message, nint window, uint min, uint max);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(Message* message);

    [LibraryImport("user32", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(Message* message);

    [LibraryImport("user32", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessDPIAware();

    [LibraryImport("user32")]
    private static partial nint CreateIconFromResourceEx(byte* bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenu(nint menu, uint flags, nuint id, string? text);

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        public uint Size, Mask, Type, State, Id;
        public nint SubMenu, Checked, Unchecked;
        public nuint Data;
        public nint Text;
        public uint TextLength;
        public nint Bitmap;
    }

    [LibraryImport("user32", EntryPoint = "SetMenuItemInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuItemInfo(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition, MenuItemInfo* info);

    [LibraryImport("user32")]
    private static partial int GetMenuItemCount(nint menu);

    [LibraryImport("gdi32")]
    private static partial nint CreateDIBSection(nint dc, byte* header, uint usage, byte** bits, nint section, uint offset);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    /// <summary>
    /// A bitmap a menu can show next to an item, from a tray picture (alpha, red, green, blue). Menus want blue,
    /// green, red, alpha with the colours already multiplied by the alpha.
    /// </summary>
    private static nint MenuBitmap(byte[] pixels, int size)
    {
        byte* header = stackalloc byte[40];
        new Span<byte>(header, 40).Clear();
        *(int*)header = 40;
        *(int*)(header + 4) = size;
        *(int*)(header + 8) = -size; // top row first
        *(short*)(header + 12) = 1;
        *(short*)(header + 14) = 32;
        byte* bits;
        nint bitmap = CreateDIBSection(0, header, 0, &bits, 0, 0);
        if (bitmap == 0) return 0;
        for (int i = 0; i < size * size; i++)
        {
            int a = pixels[i * 4];
            bits[i * 4] = (byte)(pixels[i * 4 + 3] * a / 255);
            bits[i * 4 + 1] = (byte)(pixels[i * 4 + 2] * a / 255);
            bits[i * 4 + 2] = (byte)(pixels[i * 4 + 1] * a / 255);
            bits[i * 4 + 3] = (byte)a;
        }
        return bitmap;
    }

    /// <summary>Puts a picture on the item added last.</summary>
    private static void SetPicture(nint menu, byte[] pixels, int size, List<nint> bitmaps)
    {
        nint bitmap = MenuBitmap(pixels, size);
        if (bitmap == 0) return;
        bitmaps.Add(bitmap);
        var info = new MenuItemInfo { Size = (uint)sizeof(MenuItemInfo), Mask = 0x80, Bitmap = bitmap }; // MIIM_BITMAP
        SetMenuItemInfo(menu, (uint)(GetMenuItemCount(menu) - 1), true, &info);
    }

    [LibraryImport("user32")]
    private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(Point* point);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("shell32", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIcon(uint message, NotifyIconData* data);

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandle(nint name);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint process);

    private static readonly object Lock = new();
    private static nint _window, _icon;
    private static uint _taskbarCreated;
    private static bool _added;
    private static Action _openWindow = static () => { };
    private static DeviceWatcher? _watcher;
    private static Toaster? _toaster;

    // Written by the device thread, read by the window's thread, under Lock.
    private static IReadOnlyList<DeviceStatus> _devices = Array.Empty<DeviceStatus>();
    private static Settings _settings = new();
    private static readonly Queue<(string Title, string Text, uint Flags)> Notices = new();
    private static UpdateInfo? _update;
    private static bool _updateNoticeUp; // a click on the notification that is up opens the download page

    /// <summary>Our own mark on a queued notice, taken off before Windows sees the flags.</summary>
    private const uint UpdateNotice = 0x8000_0000;
    private const uint BalloonClicked = 0x0405, BalloonGone = 0x0404;

    /// <summary>Lets "--status" and "--help" print to the console the program was started from.</summary>
    public static void UseParentConsole() => AttachConsole(0xFFFFFFFF);

    /// <summary>Every HID path and what Windows says about it, with the ones this app would use marked.</summary>
    public static int PrintHidPaths()
    {
        var paths = WinHid.InterfacePaths();
        Console.WriteLine($"{paths.Count} HID paths");
        foreach (string path in paths)
        {
            if (WinHid.Describe(path) is not { } info)
            {
                Console.WriteLine($"  (cannot be looked at) {path}");
                continue;
            }
            string use = info.Vendor == 0x046D ? WindowsHost.Classify(info.UsagePage, info.Usage, info.InputLength, info.OutputLength).ToString() : "";
            Console.WriteLine($"  {info.Vendor:X4}:{info.Product:X4} page {info.UsagePage:X4} usage {info.Usage:X4} in {info.InputLength} out {info.OutputLength} {(use is "Short" or "Long" ? "HID++ " + use.ToLowerInvariant() : "")} {info.Name}");
            if (info.Vendor == 0x046D) Console.WriteLine($"      {path}");
        }
        return 0;
    }

    /// <summary>A made-up mouse for <c>--demo</c>: low on charge, five DPI steps.</summary>
    private static readonly DeviceStatus DemoMouse = new("demo", "G502 X LIGHTSPEED (demo)", 3, true, new BatteryState(15, ChargeState.Discharging, false), 1600, new[] { 600, 800, 1600, 2400, 3200 }, 2);

    [LibraryImport("user32")]
    private static partial int AllowSetForegroundWindow(int processId);

    /// <summary>
    /// Passes on the right to come to the front, which Windows gives this program when its icon is clicked,
    /// so that the window can raise itself when it is open already.
    /// </summary>
    public static void LetWindowComeToFront() => AllowSetForegroundWindow(-1);

    public static int Run(byte softwareId, Action openWindow, bool demo = false)
    {
        if (demo) return RunDemo(openWindow);
        using var onlyOne = new Mutex(false, @"Local\MouseTray.Daemon", out bool first);
        if (!first) return 0; // already running

        _openWindow = openWindow;
        SetProcessDPIAware(); // so that the icon is asked for at the size the screen really uses
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        nint className = Marshal.StringToHGlobalUni("MouseTrayWindow");
        var windowClass = new WindowClass
        {
            Size = (uint)sizeof(WindowClass), Procedure = &WindowProcedure, Instance = GetModuleHandle(0), ClassName = className,
        };
        if (RegisterClass(&windowClass) == 0) return 1;
        // An ordinary window that is never shown: Windows tells such windows when the taskbar restarts and when the
        // computer wakes, which it does not tell message-only ones.
        _window = CreateWindow(0, className, className, 0, 0, 0, 0, 0, 0, 0, windowClass.Instance, 0);
        if (_window == 0) return 1;

        _watcher = new DeviceWatcher(softwareId);
        _toaster = new Toaster();
        _watcher.Changed += (devices, settings) =>
        {
            lock (Lock)
            {
                _devices = devices;
                _settings = settings;
            }
            PostMessage(_window, WmRefresh, 0, 0);
        };
        _watcher.DpiChanged += device =>
        {
            if (_watcher.Settings.ShowDpiPopup) _toaster.Show(device);
        };
        _watcher.Alert += OnAlert;
        ShowIcon();

        using var updates = new UpdateWatch(() => _watcher.Settings);
        updates.Available += (update, announce) =>
        {
            lock (Lock)
            {
                _update = update;
                if (announce) Notices.Enqueue(("MouseTray " + update.Version + " is out", "You have " + Updates.Current + ". Click here to open the download page.", 1u | UpdateNotice));
            }
            if (announce) PostMessage(_window, WmNotify, 0, 0);
        };
        updates.Start();

        var thread = new Thread(_watcher.Run) { IsBackground = true, Name = "devices" };
        thread.Start();

        Message message;
        while (GetMessage(&message, 0, 0, 0) > 0)
        {
            TranslateMessage(&message);
            DispatchMessage(&message);
        }

        _watcher.Stop();
        thread.Join(3000);
        return 0;
    }

    private static int RunDemo(Action openWindow)
    {
        _openWindow = openWindow;
        SetProcessDPIAware();
        nint className = Marshal.StringToHGlobalUni("MouseTrayDemoWindow");
        var windowClass = new WindowClass { Size = (uint)sizeof(WindowClass), Procedure = &WindowProcedure, Instance = GetModuleHandle(0), ClassName = className };
        if (RegisterClass(&windowClass) == 0) return 1;
        _window = CreateWindow(0, className, className, 0, 0, 0, 0, 0, 0, 0, windowClass.Instance, 0);
        if (_window == 0) return 1;
        _toaster = new Toaster();
        _devices = new[] { DemoMouse };
        ShowIcon();
        // The prompt after two seconds, the DPI pill (two changes in a row) after five. The menu is there to be clicked.
        var timer = new Thread(() =>
        {
            Thread.Sleep(2000);
            OnAlert(DemoMouse, new BatteryAlert(AlertKind.Low, 15));
            Thread.Sleep(3000);
            _toaster.Show(DemoMouse);
            Thread.Sleep(600);
            _toaster.Show(DemoMouse with { Dpi = 2400, DpiIndex = 3 });
        }) { IsBackground = true };
        timer.Start();
        Message message;
        while (GetMessage(&message, 0, 0, 0) > 0)
        {
            TranslateMessage(&message);
            DispatchMessage(&message);
        }
        return 0;
    }

    private static void OnAlert(DeviceStatus device, BatteryAlert alert)
    {
        string noun = device.Kind switch { 3 or 5 => "Mouse", 0 => "Keyboard", 8 => "Headset", _ => "Device" };
        var notice = alert.Kind switch
        {
            AlertKind.Critical => ($"{noun} battery critical: {alert.Percent}%", $"Plug in your {device.Name} now.", 3u),   // error mark
            AlertKind.Low => ($"{noun} battery low: {alert.Percent}%", $"Charge your {device.Name} soon.", 2u),              // warning mark
            AlertKind.Full => ($"{noun} fully charged", $"{device.Name} is at {alert.Percent}%. You can unplug it.", 1u),
            _ => ("", "", 0u), // on charge: take the prompt away
        };
        lock (Lock) Notices.Enqueue(notice);
        PostMessage(_window, WmNotify, 0, 0);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        try
        {
            switch (message)
            {
                case WmTray:
                    switch ((uint)lParam & 0xFFFF)
                    {
                        case WmLeftUp or WmLeftDouble: _openWindow(); break;
                        case WmMiddleUp: ShowPill(); break;
                        case BalloonClicked:
                            if (_updateNoticeUp && _update is { } clicked) Updates.Open(clicked.Url);
                            _updateNoticeUp = false;
                            break;
                        case BalloonGone: _updateNoticeUp = false; break;
                        case WmRightUp or WmContextMenu: ShowMenu(); break;
                    }
                    return 0;
                case WmRefresh:
                    ShowIcon();
                    return 0;
                case WmNotify:
                    ShowNotices();
                    return 0;
                case WmPower:
                    if (wParam is 0x7 or 0x12) _watcher?.RefreshAll(); // woke from sleep
                    break;
                case WmClose:
                    DestroyWindow(window);
                    return 0;
                case WmDestroy:
                    RemoveIcon();
                    PostQuitMessage(0);
                    return 0;
                default:
                    if (message == _taskbarCreated && _taskbarCreated != 0)
                    {
                        _added = false; // Explorer restarted and has forgotten every icon
                        ShowIcon();
                        return 0;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            // Nothing may escape into Windows' own code.
            Console.Error.WriteLine(ex);
        }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private static NotifyIconData NewData() => new() { Size = (uint)sizeof(NotifyIconData), Window = _window, Id = 1 };

    private static void Copy(string text, char* to, int capacity)
    {
        var target = new Span<char>(to, capacity);
        target.Clear();
        text.AsSpan(0, Math.Min(text.Length, capacity - 1)).CopyTo(target);
    }

    private static void ShowIcon()
    {
        IReadOnlyList<DeviceStatus> devices;
        Settings settings;
        lock (Lock)
        {
            devices = _devices;
            settings = _settings;
        }
        var view = TrayView.From(devices);

        // The picture: the mouse filled to the charge level, or a plain outline when that is chosen or nothing is known.
        int size = Math.Clamp(GetSystemMetrics(49), 16, 64); // the small-icon width
        uint ink = LightTaskbar() ? TrayArt.DarkInk : TrayArt.Ink;
        byte[] pixels = view.Main?.Battery is { } battery && settings.TrayIcon != "outline"
            ? TrayArt.Mouse(size, battery.Percent, TrayArt.LevelColor(battery, settings), battery.OnPower, ink)
            : TrayArt.Mouse(size, 0, 0, false, ink);
        nint icon = CreateIcon(pixels, size);

        var data = NewData();
        data.Flags = NifMessage | NifIcon | NifTip;
        data.CallbackMessage = WmTray;
        data.Icon = icon;
        Copy(view.Title + "\n" + view.Body, data.Tip, 128);
        if (!_added) _added = ShellNotifyIcon(NimAdd, &data);
        else if (!ShellNotifyIcon(NimModify, &data)) _added = ShellNotifyIcon(NimAdd, &data);

        if (_icon != 0) DestroyIcon(_icon);
        _icon = icon;
    }

    private static void RemoveIcon()
    {
        var data = NewData();
        ShellNotifyIcon(NimDelete, &data);
        _added = false;
        if (_icon != 0) DestroyIcon(_icon);
        _icon = 0;
    }

    private static void ShowNotices()
    {
        while (true)
        {
            (string Title, string Text, uint Flags) notice;
            lock (Lock)
            {
                if (!Notices.TryDequeue(out notice)) return;
            }
            var data = NewData();
            data.Flags = NifInfo;
            Copy(notice.Title, data.InfoTitle, 64);
            Copy(notice.Text, data.Info, 256); // an empty text takes the last one off the screen
            data.InfoFlags = notice.Flags & ~UpdateNotice;
            _updateNoticeUp = (notice.Flags & UpdateNotice) != 0;
            ShellNotifyIcon(NimModify, &data);
        }
    }

    private static void ShowPill()
    {
        IReadOnlyList<DeviceStatus> devices;
        lock (Lock) devices = _devices;
        DeviceStatus? pick = null;
        foreach (var d in devices)
        {
            if (d.Dpi != null && (pick == null || (d.Online && !pick.Online))) pick = d;
        }
        if (pick != null) _toaster?.Show(pick);
    }

    private static void ShowMenu()
    {
        IReadOnlyList<DeviceStatus> devices;
        Settings settings;
        lock (Lock)
        {
            devices = _devices;
            settings = _settings;
        }
        var view = TrayView.From(devices);
        var actions = new List<Action>();
        var owned = new List<nint>();
        var bitmaps = new List<nint>();
        int icon = Math.Clamp(GetSystemMetrics(49), 16, 64);
        nint menu = CreatePopupMenu();

        nuint Id(Action action)
        {
            actions.Add(action);
            return (nuint)actions.Count; // 0 means "nothing chosen"
        }

        var inv = CultureInfo.InvariantCulture;
        if (view.Visible.Count == 0) AppendMenu(menu, MfString | MfGrayed, 0, "No Logitech device found");
        foreach (var d in view.Visible)
        {
            // The device with the mouse picture in its battery colour, then the level with a dot of the same colour.
            AppendMenu(menu, MfString, Id(_openWindow), d.Name);
            if (d.Battery is { } battery)
            {
                uint colour = d.Online ? TrayArt.LevelColor(battery, settings) : TrayArt.MenuInk;
                SetPicture(menu, TrayArt.Mouse(icon, battery.Percent, colour, battery.OnPower && d.Online, TrayArt.MenuInk), icon, bitmaps);
                AppendMenu(menu, MfString, Id(_openWindow), TrayView.BatteryLine(d));
                SetPicture(menu, TrayArt.Dot(icon, colour), icon, bitmaps);
            }
            else
            {
                SetPicture(menu, TrayArt.Mouse(icon, 0, 0, false, TrayArt.MenuInk), icon, bitmaps);
                AppendMenu(menu, MfString | MfGrayed, 0, d.BatteryText());
            }
            if (d.Dpi is not { } dpi) continue;
            string label = "DPI: " + dpi.ToString(inv);
            if (d.DpiSteps.Count < 2 || !d.Online)
            {
                AppendMenu(menu, MfString | MfGrayed, 0, label);
                continue;
            }
            nint steps = CreatePopupMenu();
            owned.Add(steps);
            for (int i = 0; i < d.DpiSteps.Count; i++)
            {
                int index = i;
                string key = d.Key;
                AppendMenu(steps, MfString | (i == d.DpiIndex ? MfChecked : 0), Id(() => _watcher?.SetDpiIndex(key, index)), d.DpiSteps[i].ToString(inv));
            }
            AppendMenu(menu, MfString | MfPopup, (nuint)steps, label);
        }
        AppendMenu(menu, MfSeparator, 0, null);
        UpdateInfo? update;
        lock (Lock) update = _update;
        if (update != null) AppendMenu(menu, MfString, Id(() => Updates.Open(update.Url)), "Get version " + update.Version + "…");
        AppendMenu(menu, MfString, Id(_openWindow), "Open MouseTray…");
        AppendMenu(menu, MfString, Id(() => PostMessage(_window, WmClose, 0, 0)), "Quit");

        Point at;
        GetCursorPos(&at);
        SetForegroundWindow(_window); // or the menu would stay up when the user clicks elsewhere
        int chosen = TrackPopupMenu(menu, 0x0100 | 0x0002, at.X, at.Y, 0, _window, 0); // return the choice; right button works too
        PostMessage(_window, WmNull, 0, 0);
        DestroyMenu(menu); // takes the submenus with it
        foreach (nint bitmap in bitmaps) DeleteObject(bitmap);
        if (chosen > 0 && chosen <= actions.Count) actions[chosen - 1]();
    }

    /// <summary>True when the taskbar is light, where a white outline would not show.</summary>
    private static bool LightTaskbar()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes an icon from the tray picture (alpha, red, green, blue per pixel, top row first). An icon's data is a
    /// bitmap header with twice the height, the pixels bottom row first as blue, green, red, alpha, and then a
    /// one-bit mask that the alpha makes unnecessary.
    /// </summary>
    private static nint CreateIcon(byte[] pixels, int size)
    {
        int maskRow = (size + 31) / 32 * 4;
        byte[] data = new byte[40 + size * size * 4 + maskRow * size];
        BitConverter.TryWriteBytes(data.AsSpan(0), 40);
        BitConverter.TryWriteBytes(data.AsSpan(4), size);
        BitConverter.TryWriteBytes(data.AsSpan(8), size * 2);
        BitConverter.TryWriteBytes(data.AsSpan(12), (short)1);
        BitConverter.TryWriteBytes(data.AsSpan(14), (short)32);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int from = (y * size + x) * 4, to = 40 + ((size - 1 - y) * size + x) * 4;
                data[to] = pixels[from + 3];
                data[to + 1] = pixels[from + 2];
                data[to + 2] = pixels[from + 1];
                data[to + 3] = pixels[from];
            }
        }
        fixed (byte* p = data) return CreateIconFromResourceEx(p, (uint)data.Length, true, 0x00030000, size, size, 0);
    }
}
