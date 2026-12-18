using System;
using Xunit;

namespace MouseTray.Tests;

public class ProfileTests
{
    // Sector 0x0001 of a G502 X LIGHTSPEED, as read from the mouse (255 bytes, the last two are the checksum).
    private const string Sector1 =
        "0101005802200340066009800cffffffff00ffffffffffffffffffff3c002c01" +
        "80010001800100028001000480010008800300cd800100109001000090020000" +
        "90050000800300e9800300ea9010000090110000ffffffffffffffffffffffff" +
        "80010001800100028001000480010008800300cd800100109001000090020000" +
        "90050000800300e9800300ea9010000090110000ffffffffffffffffffffffff" +
        "500052004f00460049004c0045005f004e0041004d0045005f00440045004600" +
        "410055004c00540000000000000000000f000000000000006400000f00000000" +
        "0000006400001000000000000000640000100000000000000064000000bf2c";

    // Sector 0 of the same mouse: the profile list.
    private const string DirectoryHead = "000101ff000201ff000300ff000400ff000500ffffffffff";

    private static byte[] Real() => Convert.FromHexString(Sector1);

    [Fact]
    public void Reads_a_real_profile()
    {
        var p = new OnboardProfile(Real());
        Assert.True(p.ChecksumValid);
        Assert.Equal(1, p.ReportRateMs);
        Assert.Equal(1, p.DefaultDpiIndex);
        Assert.Equal(0, p.ShiftDpiIndex);
        Assert.Equal(new[] { 600, 800, 1600, 2400, 3200 }, new[] { p.GetDpi(0), p.GetDpi(1), p.GetDpi(2), p.GetDpi(3), p.GetDpi(4) });
        Assert.Equal("PROFILE_NAME_DEFAULT", p.Name);
        Assert.Equal("Left click", p.GetButton(0).Describe());
        Assert.Equal("Back", p.GetButton(3).Describe());
        Assert.Equal("Play / pause", p.GetButton(4).Describe());
        Assert.Equal("Wheel tilt left", p.GetButton(6).Describe());
        Assert.Equal("DPI cycle", p.GetButton(8).Describe());
        Assert.Equal("Volume up", p.GetButton(9).Describe());
        Assert.Equal("Volume down", p.GetButton(10).Describe());
        Assert.Equal(BindingKind.Disabled, p.GetButton(13).Kind);
    }

    [Fact]
    public void An_untouched_profile_goes_back_byte_for_byte()
    {
        Assert.Equal(Real(), new OnboardProfile(Real()).ToBytes());
    }

    [Fact]
    public void A_change_touches_only_its_own_bytes_and_the_checksum()
    {
        byte[] before = Real();
        var p = new OnboardProfile(before);
        p.SetButton(4, ButtonBinding.Key(ButtonBinding.ModCtrl | ButtonBinding.ModShift, Names.KeyUsage("T")));
        p.SetDpi(2, 1200);
        byte[] after = p.ToBytes();

        Assert.Equal(before.Length, after.Length);
        for (int i = 0; i < before.Length - 2; i++)
        {
            bool mine = i is >= 48 and < 52 || i is 7 or 8;
            if (!mine) Assert.True(before[i] == after[i], $"byte {i} changed");
        }
        var again = new OnboardProfile(after);
        Assert.True(again.ChecksumValid);
        Assert.Equal("Ctrl+Shift+T", again.GetButton(4).Describe());
        Assert.Equal(1200, again.GetDpi(2));
        Assert.Equal(new byte[] { 0x80, 0x02, 0x03, 0x17 }, after[48..52]);
    }

    [Fact]
    public void Checksum_is_crc16_ccitt_false()
    {
        Assert.Equal(0x29B1, OnboardProfile.Crc("123456789"u8));
    }

    [Fact]
    public void A_damaged_profile_is_noticed()
    {
        byte[] bad = Real();
        bad[40] ^= 0x01;
        Assert.False(new OnboardProfile(bad).ChecksumValid);
    }

    [Fact]
    public void Reads_the_profile_list()
    {
        byte[] sector = new byte[255];
        Array.Fill(sector, (byte)0xFF);
        Convert.FromHexString(DirectoryHead).CopyTo(sector, 0);
        var list = ProfileDirectory.Parse(sector);
        Assert.Equal(5, list.Count);
        Assert.Equal(new ProfileEntry(1, true), list[0]);
        Assert.Equal(new ProfileEntry(2, true), list[1]);
        Assert.Equal(new ProfileEntry(3, false), list[2]);
    }

    [Theory]
    [InlineData("A", 0x04)]
    [InlineData("Z", 0x1D)]
    [InlineData("1", 0x1E)]
    [InlineData("0", 0x27)]
    [InlineData("Enter", 0x28)]
    [InlineData("Space", 0x2C)]
    [InlineData("F1", 0x3A)]
    [InlineData("F12", 0x45)]
    [InlineData("Delete", 0x4C)]
    [InlineData("Up", 0x52)]
    [InlineData("F13", 0x68)]
    public void Key_names_match_usb_usages(string name, byte usage)
    {
        Assert.Equal(usage, Names.KeyUsage(name));
        Assert.Equal(name, Names.KeyName(usage));
    }

    [Fact]
    public void Describes_bindings()
    {
        Assert.Equal("Forward", ButtonBinding.Mouse(0x10).Describe());
        Assert.Equal("Ctrl+Alt", ButtonBinding.Key(ButtonBinding.ModCtrl | ButtonBinding.ModAlt, 0).Describe());
        Assert.Equal("Mute", ButtonBinding.Media(0xE2).Describe());
        Assert.Equal("G-Shift (while held)", ButtonBinding.Function(0x0B).Describe());
        Assert.Equal("Mouse function 0x10", ButtonBinding.Function(0x10).Describe());
        Assert.Equal("Disabled", ButtonBinding.Disabled.Describe());
    }

    [Fact]
    public void Dpi_snaps_to_what_the_sensor_accepts()
    {
        var range = new DpiRange(100, 25600, 50);
        Assert.Equal(2400, range.Snap(2400));
        Assert.Equal(2450, range.Snap(2430));
        Assert.Equal(100, range.Snap(1));
        Assert.Equal(25600, range.Snap(99999));
    }
}

public class ProfileStoreTests
{
    private static OnboardProfile Real() => new(Convert.FromHexString(
        "0101005802200340066009800cffffffff00ffffffffffffffffffff3c002c01" +
        "80010001800100028001000480010008800300cd800100109001000090020000" +
        "90050000800300e9800300ea9010000090110000ffffffffffffffffffffffff" +
        "80010001800100028001000480010008800300cd800100109001000090020000" +
        "90050000800300e9800300ea9010000090110000ffffffffffffffffffffffff" +
        "500052004f00460049004c0045005f004e0041004d0045005f00440045004600" +
        "410055004c00540000000000000000000f000000000000006400000f00000000" +
        "0000006400001000000000000000640000100000000000000064000000bf2c"));

    private static readonly DpiRange Range = new(100, 25600, 50);

    [Fact]
    public void The_real_profile_is_fine() => Assert.Null(ProfileStore.Problem(Real(), 11, Range));

    [Fact]
    public void Losing_left_click_is_refused()
    {
        var p = Real();
        p.SetButton(0, ButtonBinding.Media(0xE2));
        Assert.Contains("Left click", ProfileStore.Problem(p, 11, Range));
        p.SetButton(7, ButtonBinding.Mouse(0x01));
        Assert.Null(ProfileStore.Problem(p, 11, Range));
    }

    [Fact]
    public void Dpi_steps_are_checked()
    {
        var p = Real();
        p.SetDpi(0, 50);
        Assert.Contains("between", ProfileStore.Problem(p, 11, Range));

        p = Real();
        p.SetDpi(1, 0);
        Assert.Contains("gaps", ProfileStore.Problem(p, 11, Range));

        p = Real();
        p.SetDpi(4, 0);
        p.SetDpi(3, 0);
        p.DefaultDpiIndex = 3;
        Assert.Contains("default", ProfileStore.Problem(p, 11, Range));

        p = Real();
        for (int i = 0; i < 5; i++) p.SetDpi(i, 0);
        Assert.Contains("at least one", ProfileStore.Problem(p, 11, Range));
    }

    [Fact]
    public void Backups_are_kept_side_by_side_and_listed_newest_first()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mousetray-bak-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t = new DateTime(2026, 1, 2, 3, 4, 5);
            byte[] data = Real().ToBytes();
            string a = ProfileStore.Backup("G502 X LIGHTSPEED", 1, data, t, dir);
            string b = ProfileStore.Backup("G502 X LIGHTSPEED", 1, data, t, dir);
            string c = ProfileStore.Backup("G502 X LIGHTSPEED", 1, data, t.AddDays(1), dir);
            ProfileStore.Backup("G502 X LIGHTSPEED", 2, data, t, dir);
            Assert.NotEqual(a, b);
            Assert.Equal(data, System.IO.File.ReadAllBytes(a));
            Assert.EndsWith("G502-X-LIGHTSPEED_profile1_20260102-030405.bin", a);
            var list = ProfileStore.Backups("G502 X LIGHTSPEED", 1, dir);
            Assert.Equal(3, list.Count);
            Assert.Equal(c, list[0]);
        }
        finally
        {
            System.IO.Directory.Delete(dir, recursive: true);
        }
    }
}
