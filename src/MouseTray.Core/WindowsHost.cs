using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace MouseTray;

/// <summary>
/// Windows: HID device paths from the configuration manager, overlapped reads and writes, and waiting on handles.
///
/// Windows shows a HID++ device as two or three separate paths, one for each kind of report: short reports
/// (7 bytes) on one, long ones (20 bytes) on another. A request goes out on the path that matches its length and
/// the answer may come back on either, so both are kept open. Windows does not list a receiver's devices, so each
/// of a receiver's six slots is offered and the empty ones are found out by asking.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsHost : Host
{
    public override List<DeviceRef> Scan()
    {
        var found = new List<DeviceRef>();
        var groups = new Dictionary<string, (string? Short, string? Long, int Product, string Name, string Serial)>(StringComparer.Ordinal);
        foreach (string path in WinHid.InterfacePaths())
        {
            if (!path.Contains("046d", StringComparison.OrdinalIgnoreCase)) continue; // Logitech's vendor id, in every spelling Windows uses
            if (WinHid.Describe(path) is not { } info || info.Vendor != 0x046D) continue;
            var kind = Classify(info.UsagePage, info.Usage, info.InputLength, info.OutputLength);
            if (kind == ReportKind.None) continue;
            string key = GroupKey(path);
            groups.TryGetValue(key, out var g);
            g.Product = info.Product;
            if (kind == ReportKind.Short) g.Short = path;
            else
            {
                g.Long = path;
                g.Name = info.Name;
                g.Serial = info.Serial;
            }
            groups[key] = g;
        }
        foreach (var g in groups.Values)
        {
            if (g.Long == null) continue; // HID++ 2.0 needs long reports
            if (IsReceiver(g.Product))
            {
                for (byte slot = 1; slot <= ReceiverSlots; slot++)
                    found.Add(new DeviceRef(g.Long, slot, "Logitech wireless device", "", g.Product, true) { ShortNode = g.Short, Unlisted = true });
            }
            else
            {
                found.Add(new DeviceRef(g.Long, 0xFF, string.IsNullOrWhiteSpace(g.Name) ? "Logitech device" : g.Name, g.Serial ?? "", g.Product, false) { ShortNode = g.Short });
            }
        }
        found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return found;
    }

    internal enum ReportKind
    {
        None,
        Short,
        Long,
    }

    /// <summary>
    /// The HID++ paths are in a vendor usage page: 0xFF00 with usage 1 (short) and 2 (long) on USB and receivers,
    /// 0xFF43 with usage 0x0202 (long) on Bluetooth. The report lengths settle it.
    /// </summary>
    internal static ReportKind Classify(int usagePage, int usage, int inputLength, int outputLength)
    {
        if (usagePage < 0xFF00) return ReportKind.None;
        if ((usage & 0xFF) == 0x01 && inputLength == 7 && outputLength == 7) return ReportKind.Short;
        if ((usage & 0xFF) == 0x02 && inputLength == 20 && outputLength == 20) return ReportKind.Long;
        return ReportKind.None;
    }

    /// <summary>
    /// What the paths of one device's report kinds have in common. They look like
    /// "\\?\hid#vid_046d&amp;pid_c547&amp;mi_02&amp;col01#8&amp;2f1c3a&amp;0&amp;0000#{...}" and differ in the "col" number and the last
    /// number of the middle part.
    /// </summary>
    internal static string GroupKey(string path)
    {
        string[] parts = path.ToLowerInvariant().Split('#');
        if (parts.Length < 3) return path.ToLowerInvariant();
        string device = parts[1], instance = parts[2];
        int col = device.LastIndexOf("&col", StringComparison.Ordinal);
        if (col < 0) return device + "#" + instance; // a path of its own: nothing to group
        int last = instance.LastIndexOf('&');
        return device[..col] + "#" + (last > 0 ? instance[..last] : instance);
    }

    public override IHidChannel Open(DeviceRef where) => new WinChannel(where.Node, where.ShortNode);

    public override IEventLoop CreateLoop() => new WinLoop();

    public override string SettingsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseTray");

    public override string ProgramFile(string name) => name + ".exe";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "MouseTray";

    public override bool AutostartEnabled
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
    }

    public override void SetAutostart(bool enabled, string trayProgram)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunName, "\"" + trayProgram + "\"");
        else key.DeleteValue(RunName, throwOnMissingValue: false);
    }
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class WinHid
{
    public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareReadWrite = 0x3, OpenExisting = 3, Overlapped = 0x40000000;
    public const int ErrorIoPending = 997, ErrorIoIncomplete = 996;
    public const uint WaitTimeout = 258, WaitFailed = 0xFFFFFFFF, Infinite = 0xFFFFFFFF;
    public static readonly nint Invalid = -1;

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(nint handle, byte* buffer, uint count, uint* read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteFile(nint handle, byte* buffer, uint count, uint* written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetOverlappedResult(nint handle, NativeOverlapped* overlapped, uint* transferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CancelIoEx(nint handle, NativeOverlapped* overlapped);

    [LibraryImport("kernel32", EntryPoint = "CreateEventW", SetLastError = true)]
    public static partial nint CreateEvent(nint security, [MarshalAs(UnmanagedType.Bool)] bool manualReset, [MarshalAs(UnmanagedType.Bool)] bool initial, nint name);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetEvent(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForMultipleObjects(uint count, nint* handles, [MarshalAs(UnmanagedType.Bool)] bool all, uint milliseconds);

    [LibraryImport("kernel32", EntryPoint = "FindFirstChangeNotificationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindFirstChangeNotification(string path, [MarshalAs(UnmanagedType.Bool)] bool subtree, uint filter);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextChangeNotification(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindCloseChangeNotification(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    public struct Attributes
    {
        public uint Size;
        public ushort Vendor, Product, Version;
    }

    /// <summary>HIDP_CAPS: usage, usage page, then the input, output and feature report lengths, and counts we do not use.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Caps
    {
        public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        public fixed ushort Rest[27];
    }

    [LibraryImport("hid")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetAttributes(nint handle, Attributes* attributes);

    [LibraryImport("hid")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetPreparsedData(nint handle, nint* data);

    [LibraryImport("hid")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_FreePreparsedData(nint data);

    [LibraryImport("hid")]
    public static partial int HidP_GetCaps(nint data, Caps* caps);

    [LibraryImport("hid")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetProductString(nint handle, char* buffer, uint bytes);

    [LibraryImport("hid")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetSerialNumberString(nint handle, char* buffer, uint bytes);

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    public static partial uint InterfaceListSize(uint* length, Guid* interfaceClass, nint deviceId, uint flags);

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Get_Device_Interface_ListW")]
    public static partial uint InterfaceList(Guid* interfaceClass, nint deviceId, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Register_Notification")]
    public static partial uint RegisterNotification(byte* filter, nint context, delegate* unmanaged[Stdcall]<nint, nint, int, nint, uint, uint> callback, nint* notification);

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Unregister_Notification")]
    public static partial uint UnregisterNotification(nint notification);

    /// <summary>The class every HID device's path is listed under.</summary>
    public static readonly Guid HidClass = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    /// <summary>The paths of all HID devices that are present.</summary>
    public static List<string> InterfacePaths()
    {
        var list = new List<string>();
        Guid hid = HidClass;
        for (int attempt = 0; attempt < 3; attempt++) // the list can grow between the two calls
        {
            uint length = 0;
            if (InterfaceListSize(&length, &hid, 0, 0) != 0 || length <= 1) return list;
            char[] buffer = new char[length];
            uint result;
            fixed (char* p = buffer) result = InterfaceList(&hid, 0, p, length, 0);
            if (result == 0x1A) continue; // CR_BUFFER_SMALL
            if (result != 0) return list;
            // Strings one after the other, each ended by a zero, the list by one more.
            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] != '\0') continue;
                if (i > start) list.Add(new string(buffer, start, i - start));
                start = i + 1;
            }
            return list;
        }
        return list;
    }

    public readonly record struct Info(int Vendor, int Product, int UsagePage, int Usage, int InputLength, int OutputLength, string Name, string Serial);

    /// <summary>What Windows knows about a HID path. Opened without read or write access: nothing is sent.</summary>
    public static Info? Describe(string path)
    {
        nint handle = CreateFile(path, 0, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle == Invalid) return null;
        try
        {
            var attributes = new Attributes { Size = (uint)sizeof(Attributes) };
            if (!HidD_GetAttributes(handle, &attributes)) return null;
            nint parsed;
            if (!HidD_GetPreparsedData(handle, &parsed)) return null;
            Caps caps;
            int status = HidP_GetCaps(parsed, &caps);
            HidD_FreePreparsedData(parsed);
            if (status != 0x00110000) return null; // HIDP_STATUS_SUCCESS

            string name = "", serial = "";
            if (attributes.Vendor == 0x046D && caps.UsagePage >= 0xFF00)
            {
                char* text = stackalloc char[128];
                new Span<char>(text, 128).Clear();
                if (HidD_GetProductString(handle, text, 127 * sizeof(char))) name = new string(text).Trim();
                new Span<char>(text, 128).Clear();
                if (HidD_GetSerialNumberString(handle, text, 127 * sizeof(char))) serial = new string(text).Trim();
            }
            return new Info(attributes.Vendor, attributes.Product, caps.UsagePage, caps.Usage, caps.InputLength, caps.OutputLength, name, serial);
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

/// <summary>One HID path with a read that is always under way.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WinPipe : IDisposable
{
    private const int Size = 64;

    private readonly string _path;
    private nint _handle;
    private readonly int _reportLength;
    private readonly NativeOverlapped* _read, _write;
    private readonly byte* _in, _out;
    private bool _reading;

    public WinPipe(string path, int reportLength)
    {
        _path = path;
        _reportLength = reportLength;
        _handle = WinHid.CreateFile(path, WinHid.GenericRead | WinHid.GenericWrite, WinHid.ShareReadWrite, 0, WinHid.OpenExisting, WinHid.Overlapped, 0);
        if (_handle == WinHid.Invalid) throw new IOException($"cannot open the device (error {Marshal.GetLastPInvokeError()}): {path}");
        _read = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        _write = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        _in = (byte*)NativeMemory.AllocZeroed(Size);
        _out = (byte*)NativeMemory.AllocZeroed(Size);
        _read->EventHandle = WinHid.CreateEvent(0, true, false, 0);
        _write->EventHandle = WinHid.CreateEvent(0, true, false, 0);
        try
        {
            Begin();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Signalled while a report is waiting to be taken.</summary>
    public nint ReadEvent => _read->EventHandle;

    private void Begin()
    {
        if (WinHid.ReadFile(_handle, _in, (uint)_reportLength, null, _read) || Marshal.GetLastPInvokeError() == WinHid.ErrorIoPending)
        {
            _reading = true;
            return;
        }
        throw new IOException($"read failed (error {Marshal.GetLastPInvokeError()}): {_path}");
    }

    public int Read(Span<byte> buffer)
    {
        if (_handle == WinHid.Invalid) throw new IOException("closed: " + _path);
        if (!_reading) Begin();
        if (WinHid.WaitForSingleObject(_read->EventHandle, 0) != 0) return 0;
        uint got;
        if (!WinHid.GetOverlappedResult(_handle, _read, &got, false))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == WinHid.ErrorIoIncomplete) return 0;
            _reading = false;
            throw new IOException($"read failed (error {error}): {_path}");
        }
        _reading = false;
        int n = Math.Min((int)got, buffer.Length);
        new ReadOnlySpan<byte>(_in, n).CopyTo(buffer);
        Begin();
        return n;
    }

    public void Write(ReadOnlySpan<byte> report)
    {
        if (_handle == WinHid.Invalid) throw new IOException("closed: " + _path);
        // Windows wants exactly the report's full length.
        new Span<byte>(_out, Size).Clear();
        report[..Math.Min(report.Length, _reportLength)].CopyTo(new Span<byte>(_out, Size));
        if (!WinHid.WriteFile(_handle, _out, (uint)_reportLength, null, _write))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != WinHid.ErrorIoPending) throw new IOException($"write failed (error {error}): {_path}");
            if (WinHid.WaitForSingleObject(_write->EventHandle, 1000) != 0)
            {
                WinHid.CancelIoEx(_handle, _write);
                uint ignored;
                WinHid.GetOverlappedResult(_handle, _write, &ignored, true);
                throw new IOException("write timed out: " + _path);
            }
        }
        uint written;
        if (!WinHid.GetOverlappedResult(_handle, _write, &written, false)) throw new IOException($"write failed (error {Marshal.GetLastPInvokeError()}): {_path}");
    }

    public void Dispose()
    {
        if (_handle == WinHid.Invalid) return;
        if (_reading)
        {
            // The system writes into our buffer until the read has really ended: wait for that before freeing it.
            WinHid.CancelIoEx(_handle, null);
            uint ignored;
            WinHid.GetOverlappedResult(_handle, _read, &ignored, true);
            _reading = false;
        }
        WinHid.CloseHandle(_handle);
        _handle = WinHid.Invalid;
        WinHid.CloseHandle(_read->EventHandle);
        WinHid.CloseHandle(_write->EventHandle);
        NativeMemory.Free(_read);
        NativeMemory.Free(_write);
        NativeMemory.Free(_in);
        NativeMemory.Free(_out);
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe class WinChannel : IHidChannel
{
    private readonly WinPipe _long;
    private readonly WinPipe? _short;

    public WinChannel(string longPath, string? shortPath)
    {
        _long = new WinPipe(longPath, 20);
        if (shortPath == null) return;
        try
        {
            _short = new WinPipe(shortPath, 7);
        }
        catch (IOException)
        {
            // Without it the receiver's short notices are missed; requests and their answers still work.
        }
    }

    public int HandleCount => _short == null ? 1 : 2;

    public void AddHandles(List<nint> handles)
    {
        handles.Add(_long.ReadEvent);
        if (_short != null) handles.Add(_short.ReadEvent);
    }

    public void Write(ReadOnlySpan<byte> report)
    {
        if (report.Length > 0 && report[0] == 0x10) _short?.Write(report);
        else _long.Write(report);
    }

    public int Read(Span<byte> buffer)
    {
        int n = _long.Read(buffer);
        if (n == 0 && _short != null) n = _short.Read(buffer);
        return n;
    }

    public bool WaitReadable(int timeoutMs)
    {
        nint* handles = stackalloc nint[2];
        handles[0] = _long.ReadEvent;
        uint count = 1;
        if (_short != null) handles[count++] = _short.ReadEvent;
        uint result = WinHid.WaitForMultipleObjects(count, handles, false, timeoutMs < 0 ? WinHid.Infinite : (uint)timeoutMs);
        if (result == WinHid.WaitFailed) throw new IOException("the device is gone");
        return result != WinHid.WaitTimeout;
    }

    public void Dispose()
    {
        _long.Dispose();
        _short?.Dispose();
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe class WinLoop : IEventLoop
{
    private const int MaxHandles = 64; // what Windows can wait on at once
    private const int FixedHandles = 3;

    private readonly nint _wake = WinHid.CreateEvent(0, false, false, 0);
    private readonly nint _plug = WinHid.CreateEvent(0, false, false, 0);
    private readonly nint _never = WinHid.CreateEvent(0, true, false, 0); // stands in when the folder cannot be watched
    private readonly nint _folder;
    private readonly nint _registration;
    private readonly List<nint> _handles = new();
    private readonly List<IHidChannel> _owners = new();
    private DateTime _settingsStamp = Stamp();

    public WinLoop()
    {
        Directory.CreateDirectory(Settings.Folder);
        // File names and last-write times in the settings folder.
        _folder = WinHid.FindFirstChangeNotification(Settings.Folder, false, 0x1 | 0x10);

        // A notice whenever a HID device's path appears or goes. CM_NOTIFY_FILTER: size, flags, type (0: device
        // interface), reserved, then the class id; 416 bytes in all.
        byte* filter = stackalloc byte[416];
        new Span<byte>(filter, 416).Clear();
        *(uint*)filter = 416;
        *(Guid*)(filter + 16) = WinHid.HidClass;
        nint registration;
        _registration = WinHid.RegisterNotification(filter, _plug, &OnPlug, &registration) == 0 ? registration : 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint OnPlug(nint notification, nint context, int action, nint data, uint size)
    {
        WinHid.SetEvent(context);
        return 0;
    }

    private static DateTime Stamp()
    {
        try
        {
            return File.GetLastWriteTimeUtc(Settings.FilePath);
        }
        catch (IOException) { return default; }
        catch (UnauthorizedAccessException) { return default; }
    }

    public void Wake() => WinHid.SetEvent(_wake);

    public LoopEvents Wait(IReadOnlyList<IHidChannel> channels, int timeoutMs, List<IHidChannel> ready, List<IHidChannel> gone)
    {
        ready.Clear();
        gone.Clear();
        _handles.Clear();
        _owners.Clear();
        _handles.Add(_wake);
        _handles.Add(_plug);
        _handles.Add(_folder != WinHid.Invalid ? _folder : _never);
        foreach (var channel in channels)
        {
            var win = (WinChannel)channel;
            if (_handles.Count + win.HandleCount > MaxHandles) break; // the rest are still read at each battery check
            int before = _handles.Count;
            win.AddHandles(_handles);
            for (int i = before; i < _handles.Count; i++) _owners.Add(channel);
        }

        // Without plug notices, look for new devices now and then.
        uint limit = timeoutMs < 0 ? WinHid.Infinite : (uint)timeoutMs;
        bool polling = _registration == 0 && (timeoutMs < 0 || timeoutMs > 15000);
        if (polling) limit = 15000;

        uint result;
        fixed (nint* p = CollectionsMarshal.AsSpan(_handles)) result = WinHid.WaitForMultipleObjects((uint)_handles.Count, p, false, limit);
        if (result == WinHid.WaitTimeout) return polling ? LoopEvents.DevicesChanged : LoopEvents.None;
        if (result == WinHid.WaitFailed || result >= _handles.Count)
        {
            Thread.Sleep(50); // a handle went bad under us; the caller sorts its devices out and comes back
            return LoopEvents.None;
        }
        switch (result)
        {
            case 0: return LoopEvents.Woken;
            case 1: return LoopEvents.DevicesChanged;
            case 2:
                WinHid.FindNextChangeNotification(_folder);
                // The folder reports every file in it, and a save is several steps: go by the settings file's own time.
                var stamp = Stamp();
                if (stamp == _settingsStamp) return LoopEvents.None;
                _settingsStamp = stamp;
                return LoopEvents.SettingsChanged;
            default:
                // A finished read is either a report or the news that the device has gone; reading tells which.
                ready.Add(_owners[(int)result - FixedHandles]);
                return LoopEvents.None;
        }
    }

    public void Dispose()
    {
        if (_registration != 0) WinHid.UnregisterNotification(_registration);
        if (_folder != WinHid.Invalid) WinHid.FindCloseChangeNotification(_folder);
        WinHid.CloseHandle(_wake);
        WinHid.CloseHandle(_plug);
        WinHid.CloseHandle(_never);
    }
}
