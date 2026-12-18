using System;
using Xunit;

namespace MouseTray.Tests;

public class BatteryTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static BatteryState Discharging(int percent) => new(percent, ChargeState.Discharging, false);

    [Fact]
    public void Unified_reading_from_a_real_mouse()
    {
        // Answer of a G502 X LIGHTSPEED: 82 %, level "good", discharging, no external power.
        var s = BatteryState.FromUnified(new byte[] { 0x52, 0x08, 0x00, 0x00 });
        Assert.Equal(new BatteryState(82, ChargeState.Discharging, false), s);
    }

    [Theory]
    [InlineData(1, ChargeState.Charging)]
    [InlineData(2, ChargeState.Charging)]
    [InlineData(3, ChargeState.Full)]
    [InlineData(4, ChargeState.Error)]
    public void Unified_charge_states(byte status, ChargeState expected) =>
        Assert.Equal(expected, BatteryState.FromUnified(new byte[] { 50, 0x04, status, 1 }).Charge);

    [Fact]
    public void Unified_without_a_gauge_falls_back_to_levels_and_says_so()
    {
        var s = BatteryState.FromUnified(new byte[] { 0, 0x02, 0, 0 });
        Assert.Equal(20, s.Percent);
        Assert.True(s.Estimated);
    }

    [Theory]
    [InlineData(4200, 100)]
    [InlineData(3811, 50)]
    [InlineData(3500, 0)]
    [InlineData(3000, 0)]
    public void Voltage_curve_end_points(int mv, int percent) => Assert.Equal(percent, BatteryState.PercentFromMillivolts(mv));

    [Fact]
    public void Voltage_curve_is_monotonic()
    {
        int last = 0;
        for (int mv = 3400; mv <= 4300; mv += 5)
        {
            int p = BatteryState.PercentFromMillivolts(mv);
            Assert.True(p >= last, $"{mv} mV gave {p} after {last}");
            last = p;
        }
    }

    [Fact]
    public void No_prompt_above_the_low_mark()
    {
        var alerts = new BatteryAlerts();
        Assert.Null(alerts.Evaluate(Discharging(21), new Settings(), T0));
    }

    [Fact]
    public void Prompts_once_at_low_then_again_only_after_the_interval()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings { RemindMinutes = 30 };
        Assert.Equal(new BatteryAlert(AlertKind.Low, 20), alerts.Evaluate(Discharging(20), s, T0));
        Assert.Null(alerts.Evaluate(Discharging(19), s, T0.AddMinutes(5)));
        Assert.Null(alerts.Evaluate(Discharging(19), s, T0.AddMinutes(29)));
        Assert.Equal(new BatteryAlert(AlertKind.Low, 18), alerts.Evaluate(Discharging(18), s, T0.AddMinutes(30)));
    }

    [Fact]
    public void Critical_prompts_at_once_even_right_after_a_low_prompt()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings();
        Assert.Equal(AlertKind.Low, alerts.Evaluate(Discharging(15), s, T0)!.Value.Kind);
        Assert.Equal(AlertKind.Critical, alerts.Evaluate(Discharging(10), s, T0.AddMinutes(1))!.Value.Kind);
        Assert.Null(alerts.Evaluate(Discharging(9), s, T0.AddMinutes(2)));
        Assert.Equal(AlertKind.Critical, alerts.Evaluate(Discharging(8), s, T0.AddMinutes(11))!.Value.Kind);
    }

    [Fact]
    public void A_first_reading_that_is_already_critical_prompts()
    {
        var alerts = new BatteryAlerts();
        Assert.Equal(AlertKind.Critical, alerts.Evaluate(Discharging(3), new Settings(), T0)!.Value.Kind);
    }

    [Fact]
    public void No_repeat_when_the_interval_is_zero()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings { RemindMinutes = 0 };
        Assert.NotNull(alerts.Evaluate(Discharging(20), s, T0));
        Assert.Null(alerts.Evaluate(Discharging(19), s, T0.AddHours(5)));
    }

    [Fact]
    public void A_reading_that_wobbles_around_the_mark_does_not_prompt_again()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings();
        Assert.NotNull(alerts.Evaluate(Discharging(20), s, T0));
        Assert.Null(alerts.Evaluate(Discharging(21), s, T0.AddMinutes(1)));
        Assert.Null(alerts.Evaluate(Discharging(20), s, T0.AddMinutes(2)));
    }

    [Fact]
    public void Charging_takes_the_prompt_away_and_a_later_drop_prompts_afresh()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings();
        Assert.NotNull(alerts.Evaluate(Discharging(15), s, T0));
        Assert.Equal(AlertKind.Dismiss, alerts.Evaluate(new BatteryState(15, ChargeState.Charging, false), s, T0.AddMinutes(1))!.Value.Kind);
        Assert.Null(alerts.Evaluate(new BatteryState(16, ChargeState.Charging, false), s, T0.AddMinutes(2)));
        Assert.Equal(AlertKind.Low, alerts.Evaluate(Discharging(16), s, T0.AddMinutes(3))!.Value.Kind);
    }

    [Fact]
    public void Full_is_announced_once_per_charge()
    {
        var alerts = new BatteryAlerts();
        var s = new Settings();
        var full = new BatteryState(100, ChargeState.Full, false);
        Assert.Equal(AlertKind.Full, alerts.Evaluate(full, s, T0)!.Value.Kind);
        Assert.Null(alerts.Evaluate(full, s, T0.AddMinutes(1)));
        Assert.Null(alerts.Evaluate(Discharging(99), s, T0.AddMinutes(2)));
        Assert.Equal(AlertKind.Full, alerts.Evaluate(full, s, T0.AddMinutes(3))!.Value.Kind);
    }

    [Fact]
    public void Full_is_not_announced_when_switched_off()
    {
        var alerts = new BatteryAlerts();
        Assert.Null(alerts.Evaluate(new BatteryState(100, ChargeState.Full, false), new Settings { NotifyWhenFull = false }, T0));
    }

    [Fact]
    public void Settings_are_kept_in_range_and_survive_a_round_trip()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mousetray-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new Settings { LowPercent = 30, CriticalPercent = 50, RemindMinutes = -4, PollSeconds = 1 }.Save(file);
            var s = Settings.Load(file);
            Assert.Equal(30, s.LowPercent);
            Assert.Equal(30, s.CriticalPercent);
            Assert.Equal(0, s.RemindMinutes);
            Assert.Equal(30, s.PollSeconds);
            System.IO.File.WriteAllText(file, "{ not json");
            Assert.Equal(20, Settings.Load(file).LowPercent);
        }
        finally
        {
            System.IO.File.Delete(file);
        }
    }
}
