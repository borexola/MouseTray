using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

#pragma warning disable CA1416 // the Windows path rules are plain string work and are checked on every system

namespace MouseTray.Tests;

/// <summary>Mice other than the one this was written on, and a computer that does not list a receiver's devices.</summary>
[Collection("host")]
public sealed class CompatibilityTests : IDisposable
{
    private readonly FakeHost _host = new();

    public CompatibilityTests() => Host.Current = _host;

    public void Dispose() => _host.CleanUp();

    private static LogiDevice Open(FakeDevice device, bool onReceiver = false)
    {
        byte slot = onReceiver ? (byte)1 : (byte)0xFF;
        var where = new DeviceRef("node", slot, "Logitech device", "", 0, onReceiver) { Unlisted = onReceiver };
        return new LogiDevice(where, 0x0B, new FakeChannel(new Dictionary<byte, FakeDevice> { [slot] = device }));
    }

    [Fact]
    public void A_mouse_with_the_plain_dpi_feature_and_exact_battery()
    {
        int dpi = 1600;
        var mouse = new FakeDevice { Name = "G502 X LIGHTSPEED" }
            .On(0x1004, 1, _ => new byte[] { 82, 0x08, 0, 0 })
            .On(0x2201, 1, _ => new byte[] { 0, 0x00, 0x64, 0xE0, 0x32, 0x64, 0x00 })     // 100 to 25600 in steps of 50
            .On(0x2201, 2, _ => new byte[] { 0, (byte)(dpi >> 8), (byte)dpi })
            .On(0x2201, 3, a => { dpi = (a[1] << 8) | a[2]; return a; });
        using var device = Open(mouse);
        Assert.True(device.Connect());
        Assert.Equal("G502 X LIGHTSPEED", device.Name);
        Assert.Equal(3, device.Kind);
        Assert.Equal(new BatteryState(82, ChargeState.Discharging, false), device.ReadBattery());
        Assert.Equal(new DpiRange(100, 25600, 50), device.DpiRange);
        Assert.Equal(1600, device.ReadDpi());
        device.SetDpi(3200);
        Assert.Equal(3200, device.ReadDpi());
        Assert.False(device.HasOnboardProfiles);
    }

    [Fact]
    public void A_mouse_with_the_extended_dpi_feature()
    {
        int x = 800, y = 800;
        byte lift = 2;
        var mouse = new FakeDevice { Name = "PRO X 2" }
            .On(0x2202, 2, _ => new byte[] { 0, 0, 0, 0x00, 0x64, 0xE0, 0x0A, 0x7D, 0x00 }) // 100 to 32000 in steps of 10
            .On(0x2202, 5, _ => new byte[] { 0, (byte)(x >> 8), (byte)x, 0x03, 0x20, (byte)(y >> 8), (byte)y, 0x03, 0x20, lift })
            .On(0x2202, 6, a => { x = (a[1] << 8) | a[2]; y = (a[3] << 8) | a[4]; lift = a[5]; return a; });
        using var device = Open(mouse);
        Assert.True(device.Connect());
        Assert.True(device.HasDpi);
        Assert.Equal(new DpiRange(100, 32000, 10), device.DpiRange);
        Assert.Equal(800, device.ReadDpi());
        device.SetDpi(1250);
        Assert.Equal((1250, 1250, (byte)2), (x, y, lift)); // both axes, lift-off distance kept
        Assert.Equal(1250, device.ReadDpi());
    }

    [Fact]
    public void Older_battery_features_are_used_when_the_newer_one_is_missing()
    {
        using var byLevel = Open(new FakeDevice().On(0x1000, 0, _ => new byte[] { 45, 40, 0 }));
        Assert.True(byLevel.Connect());
        Assert.Equal(new BatteryState(45, ChargeState.Discharging, true), byLevel.ReadBattery());

        using var byVoltage = Open(new FakeDevice().On(0x1001, 0, _ => new byte[] { 0x0F, 0x13, 0x80 })); // 3859 mV, charging
        Assert.True(byVoltage.Connect());
        Assert.Equal(new BatteryState(60, ChargeState.Charging, true), byVoltage.ReadBattery());
    }

    [Fact]
    public void A_device_with_none_of_the_features_still_connects()
    {
        using var device = Open(new FakeDevice { Name = "M185" });
        Assert.True(device.Connect());
        Assert.False(device.HasBattery || device.HasDpi || device.HasOnboardProfiles || device.HasReportRate);
        Assert.Null(device.DpiRange);
    }

    [Fact]
    public void A_slot_with_no_device_on_it_now_is_told_apart_from_one_that_does_not_answer()
    {
        var where = new DeviceRef("receiver", 3, "Logitech wireless device", "", 0xC547, true) { Unlisted = true };
        var channel = new FakeChannel(new Dictionary<byte, FakeDevice>());
        using var empty = new LogiDevice(where, 0x0B, channel);
        Assert.False(empty.Connect());
        Assert.True(empty.Absent);
        // It asked the receiver to report connections, as a short report addressed to the receiver itself.
        Assert.Contains(channel.Written, r => r.Length == 7 && r[0] == 0x10 && r[1] == 0xFF && r[2] == 0x80 && r[3] == 0x00);

        // (A real receiver gives that same error for a paired mouse in deep sleep: seen on a G502 X receiver.)
        var asleep = new FakeDevice { Awake = false };
        using var sleeping = new LogiDevice(where with { Index = 1 }, 0x0B, new FakeChannel(new Dictionary<byte, FakeDevice> { [1] = asleep }));
        // No answer at all: nothing says there is no device.
        Assert.Throws<TimeoutException>(() => sleeping.Hid.Request(0, 1, stackalloc byte[] { 0, 0, 0x5A }, timeoutMs: 60));
        Assert.False(sleeping.Absent);
    }

    [Fact]
    public void The_watcher_finds_the_one_mouse_on_a_receiver_that_lists_nothing()
    {
        int dpi = 1600;
        _host.Receiver[2] = new FakeDevice { Name = "G PRO" }
            .On(0x1004, 1, _ => new byte[] { 15, 0x02, 0, 0 })
            .On(0x2201, 1, _ => new byte[] { 0, 0x00, 0x64, 0xE0, 0x32, 0x64, 0x00 })
            .On(0x2201, 2, _ => new byte[] { 0, (byte)(dpi >> 8), (byte)dpi });

        var watcher = new DeviceWatcher(0x0D);
        IReadOnlyList<DeviceStatus>? seen = null;
        var alerts = new List<BatteryAlert>();
        var dpiChanges = new List<int?>();
        using var got = new ManualResetEventSlim();
        watcher.Changed += (devices, _) =>
        {
            seen = devices;
            if (devices.Count > 0) got.Set();
        };
        watcher.Alert += (_, alert) => alerts.Add(alert);
        watcher.DpiChanged += d =>
        {
            lock (dpiChanges) dpiChanges.Add(d.Dpi);
        };
        var thread = new Thread(watcher.Run) { IsBackground = true };
        thread.Start();
        try
        {
            Assert.True(got.Wait(5000), "no device was published");
            var only = Assert.Single(seen!); // five empty slots are not shown
            Assert.Equal("G PRO", only.Name);
            Assert.True(only.Online);
            Assert.Equal(15, only.Battery!.Value.Percent);
            Assert.Equal(1600, only.Dpi);
            Assert.Equal(AlertKind.Low, Assert.Single(alerts).Kind); // 15% is under the default mark of 20

            // The mouse has no stored profiles, so a DPI change is only seen at the next reading.
            dpi = 800;
            watcher.RefreshAll();
            Assert.True(SpinWait.SpinUntil(() => { lock (dpiChanges) return dpiChanges.Contains(800); }, 5000), "the DPI change was not announced");
        }
        finally
        {
            watcher.Stop();
            Assert.True(thread.Join(5000));
        }
    }

    [Fact]
    public void A_listed_mouse_that_is_asleep_at_the_start_is_shown_as_asleep()
    {
        // As on Linux: the system lists the receiver's one device by name; the receiver says nothing is connected.
        var host = new ListedHost();
        Host.Current = host;
        try
        {
            var watcher = new DeviceWatcher(0x0D);
            IReadOnlyList<DeviceStatus>? seen = null;
            using var got = new ManualResetEventSlim();
            watcher.Changed += (devices, _) =>
            {
                seen = devices;
                if (devices.Count > 0) got.Set();
            };
            var thread = new Thread(watcher.Run) { IsBackground = true };
            thread.Start();
            try
            {
                Assert.True(got.Wait(5000), "the sleeping mouse was not published");
                var only = Assert.Single(seen!);
                Assert.Equal("Logitech G502 X LS", only.Name);
                Assert.False(only.Online);
                Assert.Null(only.Battery);
                Assert.Equal("asleep or off", only.BatteryText());
            }
            finally
            {
                watcher.Stop();
                Assert.True(thread.Join(5000));
            }
        }
        finally
        {
            host.CleanUp();
            Host.Current = _host;
        }
    }

    /// <summary>A receiver whose one device the system lists, with nothing connected.</summary>
    private sealed class ListedHost : Host
    {
        private readonly FakeHost _inner = new();

        public override List<DeviceRef> Scan() => new() { new DeviceRef("receiver", 1, "Logitech G502 X LS", "", 0x409F, true) };
        public override IHidChannel Open(DeviceRef where) => new FakeChannel(new Dictionary<byte, FakeDevice>());
        public override IEventLoop CreateLoop() => _inner.Loop;
        public override string SettingsFolder => _inner.SettingsFolder;
        public override string ProgramFile(string name) => name;
        public override bool AutostartEnabled => false;
        public override void SetAutostart(bool enabled, string trayProgram) { }
        public void CleanUp() => _inner.CleanUp();
    }

    [Fact]
    public void A_cabled_mouse_that_is_unplugged_goes_away()
    {
        _host.HasReceiver = false;
        _host.Cabled.Add(new FakeDevice { Name = "G203" }.On(0x1000, 0, _ => new byte[] { 70, 60, 0 }));
        var watcher = new DeviceWatcher(0x0D);
        int count = -1;
        watcher.Changed += (devices, _) => Volatile.Write(ref count, devices.Count);
        var thread = new Thread(watcher.Run) { IsBackground = true };
        thread.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref count) == 1, 5000), "the mouse was not found");
            _host.Cabled.Clear();
            lock (_host.Opened) _host.Opened.ForEach(c => c.Gone = true);
            _host.Loop.DevicesChanged();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref count) == 0, 5000), "the mouse was not dropped");
        }
        finally
        {
            watcher.Stop();
            Assert.True(thread.Join(5000));
        }
    }

    [Theory]
    [InlineData(0xFF00, 0x0001, 7, 7, "Short")]
    [InlineData(0xFF00, 0x0002, 20, 20, "Long")]
    [InlineData(0xFF43, 0x0202, 20, 20, "Long")]   // Bluetooth
    [InlineData(0xFF00, 0x0004, 32, 32, "None")]   // the receiver's own pairing channel
    [InlineData(0x0001, 0x0002, 8, 0, "None")]     // the mouse itself
    [InlineData(0x000C, 0x0001, 5, 0, "None")]     // media keys
    public void Windows_report_paths_are_sorted_by_kind(int page, int usage, int input, int output, string kind)
    {
        Assert.Equal(kind, WindowsHost.Classify(page, usage, input, output).ToString());
    }

    [Fact]
    public void Windows_paths_of_one_device_are_grouped_and_two_receivers_are_not()
    {
        const string End = "#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        string shortA = @"\\?\HID#VID_046D&PID_C547&MI_02&Col01#8&2f1c3a&0&0000" + End;
        string longA = @"\\?\hid#vid_046d&pid_c547&mi_02&col02#8&2f1c3a&0&0001" + End;
        string longB = @"\\?\hid#vid_046d&pid_c547&mi_02&col02#8&77aa10&0&0001" + End;
        string mouseA = @"\\?\hid#vid_046d&pid_c547&mi_00#8&1b2c3d&0&0000" + End;
        string bluetooth = @"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&02046d_pid&b025_rev&0014_d1a2b3c4d5e6&col02#9&1a2b3c&0&0001" + End;
        Assert.Equal(WindowsHost.GroupKey(shortA), WindowsHost.GroupKey(longA));
        Assert.NotEqual(WindowsHost.GroupKey(longA), WindowsHost.GroupKey(longB));
        Assert.NotEqual(WindowsHost.GroupKey(longA), WindowsHost.GroupKey(mouseA));
        Assert.NotEqual(WindowsHost.GroupKey(longA), WindowsHost.GroupKey(bluetooth));
    }

    [Theory]
    [InlineData(0xC547, true)]  // Lightspeed
    [InlineData(0xC52B, true)]  // Unifying
    [InlineData(0xC548, true)]  // Bolt
    [InlineData(0xC099, false)] // a mouse on its cable
    [InlineData(0xB025, false)] // Bluetooth
    public void Receivers_are_told_from_devices_by_product_id(int product, bool receiver)
    {
        Assert.Equal(receiver, Host.IsReceiver(product));
    }
}
