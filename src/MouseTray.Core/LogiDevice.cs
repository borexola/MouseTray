using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MouseTray;

/// <summary>What the mouse says about its onboard memory.</summary>
public sealed record OnboardInfo(int ProfileFormat, int ProfileCount, int RomProfileCount, int ButtonCount, int SectorCount, int SectorSize);

/// <summary>The DPI values a sensor accepts.</summary>
public sealed record DpiRange(int Min, int Max, int Step)
{
    /// <summary>The nearest value the sensor accepts.</summary>
    public int Snap(int dpi)
    {
        dpi = Math.Clamp(dpi, Min, Max);
        return Step <= 1 ? dpi : Min + (int)Math.Round((double)(dpi - Min) / Step) * Step;
    }
}

/// <summary>
/// One Logitech device and the HID++ features this app uses. Call <see cref="Connect"/> first; it fails while
/// the device is asleep or switched off, and can be tried again later.
/// </summary>
public sealed class LogiDevice : IDisposable
{
    private const ushort FName = 0x0005, FUnifiedBattery = 0x1004, FBatteryLevel = 0x1000, FBatteryVoltage = 0x1001,
        FDpi = 0x2201, FDpiExtended = 0x2202, FOnboard = 0x8100, FReportRate = 0x8060;

    private readonly HidppDevice _hid;
    private byte _battery, _dpi, _onboard, _rate;
    private ushort _batteryFeature;
    private bool _dpiExtended;

    public LogiDevice(DeviceRef where, byte softwareId) : this(where, softwareId, Host.Current.Open(where))
    {
    }

    public LogiDevice(DeviceRef where, byte softwareId, IHidChannel channel)
    {
        Ref = where;
        _hid = new HidppDevice(channel, where.Node, where.Index, softwareId);
        Name = where.SysName;
        if (where.Unlisted)
        {
            try
            {
                _hid.EnableReceiverNotices();
            }
            catch (IOException) { } // the first real request will say so
        }
    }

    public DeviceRef Ref { get; }
    public HidppDevice Hid => _hid;
    public bool Connected { get; private set; }

    /// <summary>
    /// After a failed <see cref="Connect"/>: true when the receiver said that no device is on this slot right now.
    /// It says the same for a slot nothing is paired to and for a paired device that is asleep or switched off.
    /// </summary>
    public bool Absent { get; private set; }
    public string Name { get; private set; }

    /// <summary>3 is a mouse, 0 a keyboard, 5 a trackball; -1 when the device does not say.</summary>
    public int Kind { get; private set; } = -1;

    public bool HasBattery => _battery != 0;
    public bool HasDpi => _dpi != 0;
    public bool HasOnboardProfiles => _onboard != 0;
    public bool HasReportRate => _rate != 0;
    public OnboardInfo? Onboard { get; private set; }
    public DpiRange? DpiRange { get; private set; }

    /// <summary>
    /// Checks that the device answers HID++ 2.0 and looks up its features.
    /// </summary>
    /// <returns>False when it does not answer (asleep, off) or only speaks the older protocol.</returns>
    /// <exception cref="IOException">The node is gone.</exception>
    public bool Connect()
    {
        Connected = false;
        Absent = false;
        try
        {
            byte[] ping = _hid.Request(0x00, 1, stackalloc byte[] { 0, 0, 0x5A });
            if (ping[0] < 2) return false;

            _batteryFeature = 0;
            _battery = 0;
            foreach (ushort f in stackalloc ushort[] { FUnifiedBattery, FBatteryLevel, FBatteryVoltage })
            {
                byte index = Lookup(f);
                if (index == 0) continue;
                _battery = index;
                _batteryFeature = f;
                break;
            }
            _dpi = Lookup(FDpi);
            _dpiExtended = false;
            if (_dpi == 0)
            {
                // Newer sensors (separate X and Y, lift-off distance) answer on this one instead.
                _dpi = Lookup(FDpiExtended);
                _dpiExtended = _dpi != 0;
            }
            _onboard = Lookup(FOnboard);
            _rate = Lookup(FReportRate);

            byte nameIndex = Lookup(FName);
            if (nameIndex != 0)
            {
                int length = _hid.Request(nameIndex, 0)[0];
                var name = new StringBuilder();
                Span<byte> offset = stackalloc byte[1];
                while (name.Length < length)
                {
                    offset[0] = (byte)name.Length;
                    byte[] part = _hid.Request(nameIndex, 1, offset);
                    int take = Math.Min(16, length - name.Length);
                    name.Append(Encoding.ASCII.GetString(part, 0, take));
                }
                if (name.Length > 0) Name = name.ToString().TrimEnd('\0', ' ');
                Kind = _hid.Request(nameIndex, 2)[0];
            }

            if (_onboard != 0)
            {
                byte[] d = _hid.Request(_onboard, 0);
                Onboard = new OnboardInfo(d[1], d[3], d[4], d[5], d[6], (d[7] << 8) | d[8]);
            }
            if (_dpi != 0) DpiRange = ReadDpiRange();
            Connected = true;
            return true;
        }
        catch (HidppException ex)
        {
            Absent = ex.FromReceiver && ex.Code == 0x08; // "unknown device": not connected now
            return false;
        }
        catch (TimeoutException) { return false; }
    }

    private byte Lookup(ushort feature) => _hid.Request(0x00, 0, stackalloc byte[] { (byte)(feature >> 8), (byte)feature })[0];

    // ---- battery ----

    public BatteryState ReadBattery()
    {
        if (_battery == 0) throw new InvalidOperationException("no battery feature");
        return _batteryFeature switch
        {
            FUnifiedBattery => BatteryState.FromUnified(_hid.Request(_battery, 1)),
            FBatteryLevel => BatteryState.FromLevelStatus(_hid.Request(_battery, 0)),
            _ => BatteryState.FromVoltage(_hid.Request(_battery, 0)),
        };
    }

    /// <summary>The battery state carried by an event, when the event is a battery one.</summary>
    public BatteryState? BatteryFromEvent(HidppMessage m)
    {
        if (_battery == 0 || m.IsConnectionNotice || m.Feature != _battery || m.Function != 0) return null;
        return _batteryFeature switch
        {
            FUnifiedBattery => BatteryState.FromUnified(m.Data),
            FBatteryLevel => BatteryState.FromLevelStatus(m.Data),
            _ => BatteryState.FromVoltage(m.Data),
        };
    }

    // ---- DPI ----

    /// <summary>The DPI the sensor is running at right now.</summary>
    public int ReadDpi()
    {
        // Extended: [sensor, x, default x, y, default y, lift-off]. Plain: [sensor, dpi, default dpi].
        byte[] d = _dpiExtended ? _hid.Request(_dpi, 5, stackalloc byte[] { 0 }) : _hid.Request(_dpi, 2, stackalloc byte[] { 0 });
        return (d[1] << 8) | d[2];
    }

    /// <summary>
    /// Sets the sensor's DPI. A mouse running from an onboard profile keeps it until it next loads a profile or DPI
    /// step (for a lasting change, edit the profile); a mouse without profiles remembers it.
    /// </summary>
    public void SetDpi(int dpi)
    {
        if (!_dpiExtended)
        {
            _hid.Request(_dpi, 3, stackalloc byte[] { 0, (byte)(dpi >> 8), (byte)dpi });
            return;
        }
        // Both axes get the value; the lift-off distance is sent back as it was.
        byte lift = _hid.Request(_dpi, 5, stackalloc byte[] { 0 })[9];
        _hid.Request(_dpi, 6, stackalloc byte[] { 0, (byte)(dpi >> 8), (byte)dpi, (byte)(dpi >> 8), (byte)dpi, lift });
    }

    private DpiRange? ReadDpiRange()
    {
        // A list of values; one of 0xE000 + n between two values means "every n between them".
        byte[] d = _dpiExtended ? _hid.Request(_dpi, 2, stackalloc byte[] { 0, 0, 0 }) : _hid.Request(_dpi, 1, stackalloc byte[] { 0 });
        var values = new List<int>();
        int step = 0;
        for (int i = _dpiExtended ? 3 : 1; i + 1 < d.Length; i += 2)
        {
            int v = (d[i] << 8) | d[i + 1];
            if (v == 0) break;
            if (v >= 0xE000) step = v - 0xE000;
            else values.Add(v);
        }
        if (values.Count == 0) return null;
        return new DpiRange(values[0], values[^1], step == 0 ? 1 : step);
    }

    // ---- report rate ----

    /// <summary>Milliseconds between reports the mouse can do, such as 1, 2, 4, 8.</summary>
    public List<int> ReadReportRates()
    {
        var list = new List<int>();
        if (_rate == 0) return list;
        byte mask = _hid.Request(_rate, 0)[0];
        for (int bit = 0; bit < 8; bit++)
        {
            if ((mask & (1 << bit)) != 0) list.Add(bit + 1);
        }
        return list;
    }

    // ---- onboard profiles ----

    /// <summary>True when the mouse runs from its stored profiles; false when software is expected to drive it.</summary>
    public bool ReadOnboardMode() => _hid.Request(_onboard, 2)[0] == 1;

    /// <summary>Hands the mouse back to its stored profiles (true), or to software control (false).</summary>
    public void SetOnboardMode(bool onboard) => _hid.Request(_onboard, 1, stackalloc byte[] { (byte)(onboard ? 1 : 2) });

    /// <summary>Sector of the active profile; 0 when none is.</summary>
    public int ReadCurrentProfile()
    {
        byte[] d = _hid.Request(_onboard, 4);
        return (d[0] << 8) | d[1];
    }

    /// <summary>Makes a profile the active one. Also how a profile that was just rewritten is loaded.</summary>
    public void SetCurrentProfile(int sector) => _hid.Request(_onboard, 3, stackalloc byte[] { (byte)(sector >> 8), (byte)sector });

    public int ReadDpiIndex() => _hid.Request(_onboard, 0x0B)[0];

    public void SetDpiIndex(int index) => _hid.Request(_onboard, 0x0C, stackalloc byte[] { (byte)index });

    /// <summary>For an onboard-profile event: the new active profile's sector, or the new DPI step.</summary>
    public (int? Profile, int? DpiIndex) OnboardFromEvent(HidppMessage m)
    {
        if (_onboard == 0 || m.IsConnectionNotice || m.Feature != _onboard) return (null, null);
        return m.Function switch
        {
            0 => ((m.Data[0] << 8) | m.Data[1], null),
            1 => (null, m.Data[0]),
            _ => (null, null),
        };
    }

    /// <summary>Reads the start of a sector only: enough for the report rate and the DPI steps.</summary>
    public byte[] ReadSectorHead(int sector) =>
        _hid.Request(_onboard, 5, stackalloc byte[] { (byte)(sector >> 8), (byte)sector, 0, 0 });

    public byte[] ReadSector(int sector)
    {
        int size = Onboard?.SectorSize ?? throw new InvalidOperationException("no onboard profiles");
        var data = new byte[size];
        int done = 0;
        Span<byte> args = stackalloc byte[4];
        args[0] = (byte)(sector >> 8);
        args[1] = (byte)sector;
        while (done < size)
        {
            int at = Math.Min(done, size - 16); // the last read is moved back so it ends on the sector's end
            args[2] = (byte)(at >> 8);
            args[3] = (byte)at;
            byte[] part = _hid.Request(_onboard, 5, args);
            part.AsSpan(done - at).CopyTo(data.AsSpan(done));
            done = at + 16;
        }
        return data;
    }

    /// <summary>
    /// Writes a whole sector to the mouse's memory and reads it back.
    /// </summary>
    /// <returns>True when the mouse now holds exactly these bytes.</returns>
    public bool WriteSector(int sector, byte[] data)
    {
        int size = Onboard?.SectorSize ?? throw new InvalidOperationException("no onboard profiles");
        if (data.Length != size) throw new ArgumentException($"a sector is {size} bytes", nameof(data));
        if (sector >= 0x0100) throw new ArgumentException("factory profiles cannot be written", nameof(sector));
        _hid.Request(_onboard, 6, stackalloc byte[] { (byte)(sector >> 8), (byte)sector, 0, 0, (byte)(size >> 8), (byte)size });
        Span<byte> chunk = stackalloc byte[16];
        for (int at = 0; at < size; at += 16)
        {
            chunk.Clear();
            data.AsSpan(at, Math.Min(16, size - at)).CopyTo(chunk);
            _hid.Request(_onboard, 7, chunk);
        }
        _hid.Request(_onboard, 8, default, timeoutMs: 4000);
        return ReadSector(sector).AsSpan().SequenceEqual(data);
    }

    public void Dispose() => _hid.Dispose();
}
