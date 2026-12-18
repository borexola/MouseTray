using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MouseTray;

/// <summary>Linux: hidraw nodes, found through sysfs, waited on with poll; file notices through inotify.</summary>
public sealed class LinuxHost : Host
{
    public override List<DeviceRef> Scan() => Discovery.Scan();

    public override IHidChannel Open(DeviceRef where) => new LinuxChannel(where.Node);

    public override IEventLoop CreateLoop() => new LinuxLoop();

    private static string ConfigRoot
    {
        get
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            return string.IsNullOrEmpty(xdg) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config") : xdg;
        }
    }

    public override string SettingsFolder => Path.Combine(ConfigRoot, "MouseTray");

    public override string ProgramFile(string name) => name;

    private static string AutostartFile => Path.Combine(ConfigRoot, "autostart", "mousetray.desktop");

    public override bool AutostartEnabled => File.Exists(AutostartFile);

    public override void SetAutostart(bool enabled, string trayProgram)
    {
        if (!enabled)
        {
            File.Delete(AutostartFile);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
        File.WriteAllText(AutostartFile,
            "[Desktop Entry]\nType=Application\nName=MouseTray\nComment=Mouse battery in the tray\n" +
            $"Exec=\"{trayProgram}\"\nIcon=mousetray\nTerminal=false\nNoDisplay=true\nX-GNOME-Autostart-enabled=true\nX-GNOME-Autostart-Delay=3\n");
    }
}

internal sealed unsafe class LinuxChannel : IHidChannel
{
    private readonly string _node;
    private int _fd;

    public LinuxChannel(string node)
    {
        _node = node;
        _fd = Libc.Open(node, Libc.O_RDWR | Libc.O_NONBLOCK | Libc.O_CLOEXEC);
        if (_fd < 0) throw new IOException($"cannot open {node} (errno {Marshal.GetLastPInvokeError()})");
    }

    public int Fd => _fd;

    public void Write(ReadOnlySpan<byte> report)
    {
        fixed (byte* p = report)
        {
            if (Libc.Write(_fd, p, (nuint)report.Length) != report.Length) throw new IOException($"write to {_node} failed (errno {Marshal.GetLastPInvokeError()})");
        }
    }

    public int Read(Span<byte> buffer)
    {
        fixed (byte* p = buffer)
        {
            while (true)
            {
                nint n = Libc.Read(_fd, p, (nuint)buffer.Length);
                if (n >= 0) return (int)n;
                int err = Marshal.GetLastPInvokeError();
                if (err == Libc.EINTR) continue;
                if (err == Libc.EAGAIN) return 0;
                throw new IOException($"read from {_node} failed (errno {err})");
            }
        }
    }

    public bool WaitReadable(int timeoutMs)
    {
        Span<Libc.PollFd> fds = stackalloc Libc.PollFd[1];
        fds[0] = new Libc.PollFd { Fd = _fd, Events = Libc.POLLIN };
        int n = Libc.Wait(fds, timeoutMs);
        if (n < 0 || (fds[0].Revents & (Libc.POLLERR | Libc.POLLHUP | Libc.POLLNVAL)) != 0) throw new IOException($"{_node} is gone");
        return n > 0;
    }

    public void Dispose()
    {
        if (_fd >= 0) Libc.Close(_fd);
        _fd = -1;
    }
}

internal sealed unsafe class LinuxLoop : IEventLoop
{
    private readonly int _wake = Libc.EventFd(0, Libc.EFD_NONBLOCK | Libc.EFD_CLOEXEC);
    private readonly int _notify = Libc.InotifyInit(Libc.IN_NONBLOCK | Libc.IN_CLOEXEC);
    private readonly int _devWatch;
    private Libc.PollFd[] _fds = new Libc.PollFd[2];

    public LinuxLoop()
    {
        _devWatch = Libc.InotifyAddWatch(_notify, "/dev", Libc.IN_CREATE | Libc.IN_DELETE | Libc.IN_ATTRIB);
        Directory.CreateDirectory(Settings.Folder);
        Libc.InotifyAddWatch(_notify, Settings.Folder, Libc.IN_CLOSE_WRITE | Libc.IN_MOVED_TO | Libc.IN_DELETE);
    }

    public void Wake()
    {
        ulong one = 1;
        Libc.Write(_wake, (byte*)&one, 8);
    }

    public LoopEvents Wait(IReadOnlyList<IHidChannel> channels, int timeoutMs, List<IHidChannel> ready, List<IHidChannel> gone)
    {
        ready.Clear();
        gone.Clear();
        if (_fds.Length != channels.Count + 2) _fds = new Libc.PollFd[channels.Count + 2];
        _fds[0] = new Libc.PollFd { Fd = _notify, Events = Libc.POLLIN };
        _fds[1] = new Libc.PollFd { Fd = _wake, Events = Libc.POLLIN };
        for (int i = 0; i < channels.Count; i++) _fds[i + 2] = new Libc.PollFd { Fd = ((LinuxChannel)channels[i]).Fd, Events = Libc.POLLIN };

        var events = LoopEvents.None;
        if (Libc.Wait(_fds, timeoutMs) <= 0) return events;
        if (_fds[0].Revents != 0) events |= ReadNotices();
        if (_fds[1].Revents != 0)
        {
            ulong count;
            Libc.Read(_wake, (byte*)&count, 8);
            events |= LoopEvents.Woken;
        }
        for (int i = 0; i < channels.Count; i++)
        {
            short got = _fds[i + 2].Revents;
            if (got == 0) continue;
            if ((got & (Libc.POLLERR | Libc.POLLHUP | Libc.POLLNVAL)) != 0) gone.Add(channels[i]);
            else ready.Add(channels[i]);
        }
        return events;
    }

    private LoopEvents ReadNotices()
    {
        byte* buf = stackalloc byte[4096];
        var events = LoopEvents.None;
        string settingsFile = Path.GetFileName(Settings.FilePath);
        while (true)
        {
            nint n = Libc.Read(_notify, buf, 4096);
            if (n <= 0) break;
            // struct inotify_event { int wd; uint mask; uint cookie; uint len; char name[len]; }
            for (int at = 0; at + 16 <= n;)
            {
                int wd = *(int*)(buf + at);
                int len = (int)*(uint*)(buf + at + 12);
                string name = len > 0 ? Marshal.PtrToStringUTF8((nint)(buf + at + 16)) ?? "" : "";
                if (wd != _devWatch)
                {
                    if (name == settingsFile) events |= LoopEvents.SettingsChanged;
                }
                else if (name.StartsWith("hidraw", StringComparison.Ordinal)) events |= LoopEvents.DevicesChanged;
                at += 16 + len;
            }
        }
        return events;
    }

    public void Dispose()
    {
        Libc.Close(_notify);
        Libc.Close(_wake);
    }
}
