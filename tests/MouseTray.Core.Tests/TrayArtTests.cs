using System.Linq;
using Xunit;

namespace MouseTray.Tests;

public class TrayArtTests
{
    private static int Coloured(byte[] p, uint colour) =>
        Enumerable.Range(0, p.Length / 4).Count(i => p[i * 4] > 200 && p[i * 4 + 1] == ((colour >> 16) & 0xFF) && p[i * 4 + 2] == ((colour >> 8) & 0xFF) && p[i * 4 + 3] == (colour & 0xFF));

    [Fact]
    public void Picture_has_the_right_size_and_clear_corners()
    {
        byte[] p = TrayArt.Mouse(48, 50, TrayArt.Good, false);
        Assert.Equal(48 * 48 * 4, p.Length);
        Assert.Equal(0, p[0]);
        Assert.Equal(0, p[(47 * 48 + 47) * 4]);
        Assert.Equal(255, p[(24 * 48 + 10) * 4]); // the left wall of the body, half way down
    }

    [Fact]
    public void Fill_grows_with_the_level()
    {
        int last = -1;
        foreach (int percent in new[] { 0, 10, 35, 60, 85, 100 })
        {
            int filled = Coloured(TrayArt.Mouse(48, percent, TrayArt.Good, false), TrayArt.Good);
            Assert.True(filled > last, $"{percent}% filled {filled} after {last}");
            last = filled;
        }
        Assert.Equal(0, Coloured(TrayArt.Mouse(48, 0, TrayArt.Good, false), TrayArt.Good));
    }

    [Fact]
    public void Colour_follows_the_marks()
    {
        var s = new Settings { LowPercent = 20, CriticalPercent = 10 };
        Assert.Equal(TrayArt.Good, TrayArt.LevelColor(new BatteryState(21, ChargeState.Discharging, false), s));
        Assert.Equal(TrayArt.Warn, TrayArt.LevelColor(new BatteryState(20, ChargeState.Discharging, false), s));
        Assert.Equal(TrayArt.Bad, TrayArt.LevelColor(new BatteryState(10, ChargeState.Discharging, false), s));
        Assert.Equal(TrayArt.Good, TrayArt.LevelColor(new BatteryState(5, ChargeState.Charging, false), s));
    }

    [Fact]
    public void Charging_draws_a_bolt_in_place_of_the_wheel()
    {
        byte[] plain = TrayArt.Mouse(48, 100, TrayArt.Good, false), charging = TrayArt.Mouse(48, 100, TrayArt.Good, true);
        Assert.False(plain.SequenceEqual(charging));
        int centre = (30 * 48 + 24) * 4; // middle of the body: fill normally, bolt when charging
        Assert.Equal(0x3F, plain[centre + 1]);
        Assert.Equal(0xF2, charging[centre + 1]);
    }

    [Theory]
    [InlineData(0, "▱▱▱▱▱▱▱▱▱▱")]
    [InlineData(3, "▰▱▱▱▱▱▱▱▱▱")] // never empty while there is charge
    [InlineData(82, "▰▰▰▰▰▰▰▰▱▱")]
    [InlineData(100, "▰▰▰▰▰▰▰▰▰▰")]
    public void Bar_has_ten_blocks(int percent, string bar) => Assert.Equal(bar, TrayArt.Bar(percent));

    [Fact]
    public void Menu_picture_is_a_png_that_unpacks_to_the_same_pixels()
    {
        byte[] argb = TrayArt.Mouse(32, 60, TrayArt.Warn, false, TrayArt.MenuInk);
        byte[] png = TrayArt.Png(argb, 32);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        int at = 8 + 25; // after the header block
        int length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
        Assert.Equal("IDAT", System.Text.Encoding.ASCII.GetString(png, at + 4, 4));
        using var unpacked = new System.IO.MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(new System.IO.MemoryStream(png, at + 8, length), System.IO.Compression.CompressionMode.Decompress))
            zlib.CopyTo(unpacked);
        byte[] rows = unpacked.ToArray();
        Assert.Equal(32 * (1 + 32 * 4), rows.Length);
        int pixel = 16 * 32 + 16, inRow = 16 * (1 + 32 * 4) + 1 + 16 * 4;
        Assert.Equal(new[] { argb[pixel * 4 + 1], argb[pixel * 4 + 2], argb[pixel * 4 + 3], argb[pixel * 4] }, rows[inRow..(inRow + 4)]);
        Assert.Contains(TrayArt.Dot(32, TrayArt.Bad), b => b == 255);
    }
}
