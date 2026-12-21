using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MouseTray.Gui;

/// <summary>
/// Brings the window that is already open to the front when the program is started a second time,
/// for example by a double click on the tray icon while the window is minimised or behind others.
/// The second copy says so over a pipe only this user can open, then leaves.
/// </summary>
internal static class Front
{
    /// <summary>
    /// What the desktop gave the click that started this copy; it ends in the time of the click. Linux only.
    /// </summary>
    private static readonly string Token = TakeToken();

    private static string TakeToken()
    {
        string token = Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN") ?? Environment.GetEnvironmentVariable("DESKTOP_STARTUP_ID") ?? "";
        // Not for programs started from here, such as the browser.
        Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", null);
        Environment.SetEnvironmentVariable("DESKTOP_STARTUP_ID", null);
        return token.Length <= 200 ? token : "";
    }

    private static string PipeName => "mousetray-gui-" + Environment.UserName;

    /// <summary>Called by the second copy. False when nobody is listening.</summary>
    public static bool Ask()
    {
        try
        {
            // Windows lets a program come to the front only when the one the user just used allows it.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            pipe.WriteByte(1);
            pipe.Write(Encoding.UTF8.GetBytes(Token));
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Called by the copy that owns the window. Costs one sleeping thread.</summary>
    public static void Listen(Window window)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    if (pipe.ReadByte() != 1) continue;
                    var bytes = new byte[256];
                    int length = 0, read;
                    while (length < bytes.Length && (read = pipe.Read(bytes, length, bytes.Length - length)) > 0) length += read;
                    string token = Encoding.UTF8.GetString(bytes, 0, length);
                    Dispatcher.UIThread.Post(() => Show(window, token));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    Thread.Sleep(2000);
                }
            }
        }) { IsBackground = true, Name = "front" };
        thread.Start();
        // A window that the tray app opens is new, but the desktop still wants the click's time to put it in front.
        if (OperatingSystem.IsLinux() && Token.Length > 0) window.Opened += (_, _) => Show(window, Token);
    }

    private static void Show(Window window, string token)
    {
        window.Show(); // it is hidden after being minimised
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        if (OperatingSystem.IsLinux() && window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle)
        {
            X11Activate(handle.Handle, token);
            // Once more a moment later: a window that was minimised is still being put back when the first one arrives.
            DispatcherTimer.RunOnce(() => X11Activate(handle.Handle, token), TimeSpan.FromMilliseconds(300));
        }
    }

    /// <summary>
    /// Asks the window manager to switch to the window, the way a task bar does. Avalonia's own request carries
    /// the time of the last key or click in this window, which is old by now, so the desktop would refuse it
    /// and only show "MouseTray is ready". The request must carry the time of the click that asked for the
    /// window, which is the number after "_TIME" in the token. Without one, time 0 means "now" to most desktops.
    /// </summary>
    private static void X11Activate(nint window, string token)
    {
        nint time = 0;
        int at = token.LastIndexOf("_TIME", StringComparison.Ordinal);
        if (at >= 0 && uint.TryParse(token.AsSpan(at + 5), out uint clicked)) time = (nint)clicked;
        try
        {
            nint display = XOpenDisplay(0);
            if (display == 0) return;
            nint message = Marshal.AllocHGlobal(192); // the size of XEvent
            try
            {
                for (int i = 0; i < 192; i += 8) Marshal.WriteInt64(message, i, 0);
                Marshal.WriteInt32(message, 0, 33);                                  // ClientMessage
                Marshal.WriteInt32(message, 16, 1);                                  // send_event
                Marshal.WriteIntPtr(message, 24, display);
                Marshal.WriteIntPtr(message, 32, window);
                Marshal.WriteIntPtr(message, 40, XInternAtom(display, "_NET_ACTIVE_WINDOW", 0));
                Marshal.WriteInt32(message, 48, 32);                                 // format
                Marshal.WriteIntPtr(message, 56, 2);                                 // from a pager
                Marshal.WriteIntPtr(message, 64, time);
                const nint redirectAndNotify = (1 << 20) | (1 << 19);
                XSendEvent(display, XDefaultRootWindow(display), 0, redirectAndNotify, message);
                XFlush(display);
            }
            finally
            {
                Marshal.FreeHGlobal(message);
                XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // No X11 library: Activate() above is all that can be done.
        }
    }

    [DllImport("user32")] private static extern int AllowSetForegroundWindow(int processId);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] private static extern nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPStr)] string name, int onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, nint message);
    [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
}
