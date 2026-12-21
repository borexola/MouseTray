using System;
using System.Collections.Generic;
using System.IO;

namespace MouseTray;

/// <summary>The device answered a request with an error code.</summary>
public sealed class HidppException : Exception
{
    public HidppException(byte code, bool fromReceiver)
        : base(fromReceiver ? $"receiver error 0x{code:X2}" : $"device error 0x{code:X2}")
    {
        Code = code;
        FromReceiver = fromReceiver;
    }

    public byte Code { get; }

    /// <summary>True when the receiver answered for the device, which is what happens while the device is asleep or off.</summary>
    public bool FromReceiver { get; }
}

/// <summary>One HID++ report: [report id, device index, feature index, function and software id, data...].</summary>
public readonly struct HidppMessage
{
    public HidppMessage(byte[] raw) => Raw = raw;

    public byte[] Raw { get; }
    public byte DeviceIndex => Raw[1];
    public byte Feature => Raw[2];
    public int Function => Raw[3] >> 4;
    public int SoftwareId => Raw[3] & 0x0F;
    public ReadOnlySpan<byte> Data => Raw.AsSpan(4);

    /// <summary>The receiver's own notice that a paired device connected or dropped off (HID++ 1.0, sub id 0x41).</summary>
    public bool IsConnectionNotice => Raw[2] == 0x41;

    /// <summary>For a connection notice: false when the radio link is down.</summary>
    public bool LinkUp => (Raw[4] & 0x40) == 0;

    /// <summary>Something the device sent by itself, not an answer to anyone's request.</summary>
    public bool IsEvent => IsConnectionNotice || (SoftwareId == 0 && Feature != 0xFF && Feature != 0x8F);
}

/// <summary>
/// Talks HID++ 2.0 to one Logitech device: either the device itself (index 0xFF) or a receiver with the device's
/// slot number. Not thread-safe; one thread owns it.
/// </summary>
public sealed class HidppDevice : IDisposable
{
    private readonly IHidChannel _channel;
    private readonly byte _softwareId;

    /// <param name="softwareId">1 to 15. Marks our requests so answers to other programs (the kernel, a second app) are ignored.</param>
    public HidppDevice(IHidChannel channel, string node, byte index, byte softwareId)
    {
        _channel = channel;
        Node = node;
        Index = index;
        _softwareId = (byte)(softwareId & 0x0F);
    }

    public string Node { get; }
    public byte Index { get; }
    public IHidChannel Channel => _channel;

    /// <summary>
    /// When set, gets every HID++ report read from any device, with the slot of the reader. For "--watch" only.
    /// </summary>
    public static Action<byte, byte[]>? Trace { get; set; }

    /// <summary>Events that arrived while reading. The owner takes them out.</summary>
    public Queue<HidppMessage> Events { get; } = new();

    /// <summary>Sends a request and waits for its answer: the 16 data bytes.</summary>
    /// <exception cref="HidppException">The device or receiver refused.</exception>
    /// <exception cref="TimeoutException">No answer.</exception>
    /// <exception cref="IOException">The device is gone.</exception>
    public byte[] Request(byte feature, int function, ReadOnlySpan<byte> args = default, int timeoutMs = 1500)
    {
        if (args.Length > 16) throw new ArgumentException("at most 16 bytes", nameof(args));
        byte tag = (byte)((function << 4) | _softwareId);
        Span<byte> msg = stackalloc byte[20];
        msg.Clear();
        msg[0] = 0x11;
        msg[1] = Index;
        msg[2] = feature;
        msg[3] = tag;
        args.CopyTo(msg[4..]);

        Pump();
        _channel.Write(msg);

        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            long left = deadline - Environment.TickCount64;
            if (left <= 0) throw new TimeoutException($"no answer from {Node}");
            if (!_channel.WaitReadable((int)left)) continue;
            while (TryRead(out var m))
            {
                byte[] r = m.Raw;
                if (r[2] == 0xFF && r[3] == feature && r[4] == tag) throw new HidppException(r[5], fromReceiver: false);
                if (r[2] == 0x8F && r[3] == feature && r[4] == tag) throw new HidppException(r[5], fromReceiver: true);
                if (r[2] == feature && r[3] == tag) return r.AsSpan(4, 16).ToArray();
                if (m.IsEvent) Events.Enqueue(m);
            }
        }
    }

    /// <summary>
    /// Asks a receiver to report when its devices connect and drop off. On Linux the system has done this already;
    /// elsewhere nobody has unless Logitech's own software is running. The answer is not waited for.
    /// </summary>
    public void EnableReceiverNotices()
    {
        // Register 0x00: wireless notices (0x0100) and "software present" (0x0800), what the Linux driver sets too.
        _channel.Write(stackalloc byte[] { 0x10, 0xFF, 0x80, 0x00, 0x00, 0x09, 0x00 });
    }

    /// <summary>Reads whatever is waiting, without blocking, and queues the events.</summary>
    public void Pump()
    {
        while (TryRead(out var m))
        {
            if (m.IsEvent) Events.Enqueue(m);
        }
    }

    /// <summary>One report meant for this device, padded to 20 bytes. False when nothing is waiting.</summary>
    private bool TryRead(out HidppMessage message)
    {
        Span<byte> buf = stackalloc byte[64];
        while (true)
        {
            int n = _channel.Read(buf);
            if (n == 0) break;
            if (n < 7 || (buf[0] != 0x10 && buf[0] != 0x11)) continue; // mouse movement, keys and the like
            Trace?.Invoke(Index, buf[..Math.Min(n, 20)].ToArray());
            if (Index != 0xFF && buf[1] != Index) continue;           // another device on the same receiver
            var raw = new byte[20];
            buf[..Math.Min(n, 20)].CopyTo(raw);
            message = new HidppMessage(raw);
            return true;
        }
        message = default;
        return false;
    }

    public void Dispose() => _channel.Dispose();
}
