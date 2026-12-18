using System;
using System.Collections.Generic;

namespace MouseTray;

/// <summary>
/// One open HID++ connection to a device or a receiver. Reports are whole HID reports, report id first:
/// 7 bytes for a short one (0x10), 20 for a long one (0x11).
/// </summary>
public interface IHidChannel : IDisposable
{
    /// <summary>Sends one report. A short report is dropped when the device has no way to take one.</summary>
    /// <exception cref="System.IO.IOException">The device is gone.</exception>
    void Write(ReadOnlySpan<byte> report);

    /// <summary>Takes one waiting report without blocking. Returns its length, 0 when nothing is waiting.</summary>
    /// <exception cref="System.IO.IOException">The device is gone.</exception>
    int Read(Span<byte> buffer);

    /// <summary>Waits until there is something to read. False after the timeout.</summary>
    /// <exception cref="System.IO.IOException">The device is gone.</exception>
    bool WaitReadable(int timeoutMs);
}

[Flags]
public enum LoopEvents
{
    None = 0,
    /// <summary>Someone called <see cref="IEventLoop.Wake"/>.</summary>
    Woken = 1,
    /// <summary>A HID device was plugged in or out.</summary>
    DevicesChanged = 2,
    /// <summary>The settings file was written.</summary>
    SettingsChanged = 4,
}

/// <summary>What the device watcher sleeps on: device traffic, plug events, the settings file, a wake-up call.</summary>
public interface IEventLoop : IDisposable
{
    /// <summary>Ends a wait from another thread.</summary>
    void Wake();

    /// <summary>
    /// Sleeps until something happens or the time is up (-1: no limit).
    /// </summary>
    /// <param name="ready">Filled with the channels that have something to read.</param>
    /// <param name="gone">Filled with the channels whose device has gone.</param>
    LoopEvents Wait(IReadOnlyList<IHidChannel> channels, int timeoutMs, List<IHidChannel> ready, List<IHidChannel> gone);
}

/// <summary>The parts that differ between Linux and Windows: finding devices, talking to them, waiting.</summary>
public abstract class Host
{
    private static Host? _current;

    public static Host Current
    {
        get => _current ??= OperatingSystem.IsWindows() ? new WindowsHost() : OperatingSystem.IsLinux() ? new LinuxHost() : throw new PlatformNotSupportedException("MouseTray runs on Linux and Windows");
        set => _current = value; // for tests
    }

    /// <summary>The Logitech HID++ devices present now. Nothing is sent to any of them.</summary>
    public abstract List<DeviceRef> Scan();

    /// <exception cref="System.IO.IOException">Cannot be opened.</exception>
    public abstract IHidChannel Open(DeviceRef where);

    public abstract IEventLoop CreateLoop();

    /// <summary>The folder for settings and backups.</summary>
    public abstract string SettingsFolder { get; }

    /// <summary>The file name of a program that is installed next to this one.</summary>
    public abstract string ProgramFile(string name);

    public abstract bool AutostartEnabled { get; }

    public abstract void SetAutostart(bool enabled, string trayProgram);

    /// <summary>
    /// Wireless receivers have product ids 0xC5xx; everything else is a device on its own cable or on Bluetooth.
    /// </summary>
    public static bool IsReceiver(int productId) => (productId & 0xFF00) == 0xC500;

    /// <summary>A receiver has room for six devices at most.</summary>
    public const int ReceiverSlots = 6;
}
