using System;

namespace MouseTray;

/// <summary>
/// Draws the tray icon: a mouse seen from above that is filled from the bottom up to the battery level.
/// Plain arithmetic on a pixel buffer, so the tray app needs no graphics library.
/// </summary>
public static class TrayArt
{
    public static readonly uint Good = 0xFF3FB950, Warn = 0xFFE3A008, Bad = 0xFFE5484D, Ink = 0xFFF2F2F2, DarkInk = 0xFF1F1F1F;

    /// <summary>Green, amber at the low mark, red at the critical one. Always green on charge.</summary>
    public static uint LevelColor(BatteryState battery, Settings settings) =>
        battery.OnPower ? Good : battery.Percent <= Math.Min(settings.CriticalPercent, settings.LowPercent) ? Bad : battery.Percent <= settings.LowPercent ? Warn : Good;

    // The body is a rounded box in a 1 by 1 square; everything else is placed relative to it.
    private const double CentreX = 0.5, CentreY = 0.5, HalfWidth = 0.31, HalfHeight = 0.46, Corner = 0.31, Stroke = 0.085;

    // A lightning bolt, shown while charging.
    private static readonly (double X, double Y)[] Bolt = { (0.58, 0.24), (0.36, 0.55), (0.48, 0.55), (0.42, 0.80), (0.64, 0.47), (0.52, 0.47) };

    /// <summary>
    /// One square picture, <paramref name="size"/> pixels a side, four bytes a pixel in the order alpha, red, green, blue
    /// (what the tray protocol asks for).
    /// </summary>
    /// <param name="fill">Colour of the filled part, 0xAARRGGBB.</param>
    /// <param name="ink">Colour of the outline; white unless the panel is a light one.</param>
    public static byte[] Mouse(int size, int percent, uint fill, bool charging, uint ink = 0)
    {
        if (ink == 0) ink = Ink;
        const int Samples = 4; // per pixel, each way: smooths the edges
        var pixels = new byte[size * size * 4];
        double innerTop = CentreY - HalfHeight + Stroke, innerBottom = CentreY + HalfHeight - Stroke;
        double level = innerBottom - (innerBottom - innerTop) * Math.Clamp(percent, 0, 100) / 100.0;

        for (int py = 0; py < size; py++)
        {
            for (int px = 0; px < size; px++)
            {
                double a = 0, r = 0, g = 0, b = 0;
                for (int sy = 0; sy < Samples; sy++)
                {
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        double x = (px + (sx + 0.5) / Samples) / size, y = (py + (sy + 0.5) / Samples) / size;
                        uint colour = Sample(x, y, level, fill, charging, ink);
                        if (colour == 0) continue;
                        a += 1;
                        r += (colour >> 16) & 0xFF;
                        g += (colour >> 8) & 0xFF;
                        b += colour & 0xFF;
                    }
                }
                if (a == 0) continue;
                int at = (py * size + px) * 4;
                pixels[at] = (byte)Math.Round(255 * a / (Samples * Samples));
                pixels[at + 1] = (byte)Math.Round(r / a);
                pixels[at + 2] = (byte)Math.Round(g / a);
                pixels[at + 3] = (byte)Math.Round(b / a);
            }
        }
        return pixels;
    }

    /// <summary>A filled circle in the same pixel layout, for a line of a menu.</summary>
    public static byte[] Dot(int size, uint colour)
    {
        const int Samples = 4;
        var pixels = new byte[size * size * 4];
        for (int py = 0; py < size; py++)
        {
            for (int px = 0; px < size; px++)
            {
                int hits = 0;
                for (int sy = 0; sy < Samples; sy++)
                {
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        double x = (px + (sx + 0.5) / Samples) / size - 0.5, y = (py + (sy + 0.5) / Samples) / size - 0.5;
                        if (x * x + y * y <= 0.30 * 0.30) hits++;
                    }
                }
                if (hits == 0) continue;
                int at = (py * size + px) * 4;
                pixels[at] = (byte)(255 * hits / (Samples * Samples));
                pixels[at + 1] = (byte)(colour >> 16);
                pixels[at + 2] = (byte)(colour >> 8);
                pixels[at + 3] = (byte)colour;
            }
        }
        return pixels;
    }

    /// <summary>A grey that shows on a dark menu and on a light one.</summary>
    public const uint MenuInk = 0xFF9AA0A6;

    /// <summary>Ten blocks, as many filled as the level has tens: "▰▰▰▰▰▰▰▰▱▱" for 82%.</summary>
    public static string Bar(int percent)
    {
        int filled = Math.Clamp((int)Math.Round(percent / 10.0), percent > 0 ? 1 : 0, 10);
        return new string('▰', filled) + new string('▱', 10 - filled);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>The same picture as a PNG file, which is what a menu takes.</summary>
    public static byte[] Png(byte[] argb, int size)
    {
        using var file = new System.IO.MemoryStream();
        file.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        void Chunk(string type, byte[] data)
        {
            Span<byte> head = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
            file.Write(head);
            byte[] body = new byte[4 + data.Length];
            System.Text.Encoding.ASCII.GetBytes(type, body);
            data.CopyTo(body, 4);
            file.Write(body);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(head, Crc32(body));
            file.Write(head);
        }

        byte[] header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, size);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        header[8] = 8;  // bits a channel
        header[9] = 6;  // red, green, blue, alpha
        Chunk("IHDR", header);

        using var packed = new System.IO.MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            Span<byte> row = stackalloc byte[1 + size * 4];
            for (int y = 0; y < size; y++)
            {
                row[0] = 0; // no filter
                for (int x = 0; x < size; x++)
                {
                    int from = (y * size + x) * 4;
                    row[1 + x * 4] = argb[from + 1];
                    row[2 + x * 4] = argb[from + 2];
                    row[3 + x * 4] = argb[from + 3];
                    row[4 + x * 4] = argb[from];
                }
                zlib.Write(row);
            }
        }
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return file.ToArray();
    }

    /// <summary>The colour at one point of the unit square; 0 for nothing.</summary>
    private static uint Sample(double x, double y, double level, uint fill, bool charging, uint ink)
    {
        // Distance to the edge of the rounded box: negative inside.
        double qx = Math.Abs(x - CentreX) - (HalfWidth - Corner), qy = Math.Abs(y - CentreY) - (HalfHeight - Corner);
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        double d = outside + Math.Min(Math.Max(qx, qy), 0) - Corner;
        if (d > 0) return 0;
        if (d > -Stroke) return ink;                 // the outline

        if (charging)
        {
            if (Inside(Bolt, x, y)) return ink;
        }
        else if (Math.Abs(x - CentreX) < Stroke / 2 && y > 0.17 && y < 0.36)
        {
            return ink;                              // the wheel
        }
        return y >= level ? fill : 0;
    }

    private static bool Inside((double X, double Y)[] polygon, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            var (xi, yi) = polygon[i];
            var (xj, yj) = polygon[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }
}
