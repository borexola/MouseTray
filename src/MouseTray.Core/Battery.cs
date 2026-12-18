using System;

namespace MouseTray;

public enum ChargeState
{
    Discharging,
    Charging,
    Full,
    Error,
}

/// <summary>What the device says about its battery.</summary>
/// <param name="Percent">0 to 100.</param>
/// <param name="Estimated">True when the percentage is worked out from the voltage or from coarse levels, not reported exactly.</param>
public readonly record struct BatteryState(int Percent, ChargeState Charge, bool Estimated)
{
    public bool OnPower => Charge is ChargeState.Charging or ChargeState.Full;

    /// <summary>Feature 0x1004 (unified battery): [percent, level bits, charge status, external power].</summary>
    public static BatteryState FromUnified(ReadOnlySpan<byte> d)
    {
        int percent = d[0];
        bool estimated = false;
        if (percent == 0 && d[1] != 0)
        {
            // Devices without a state-of-charge gauge report only a level: full, good, low, critical.
            percent = (d[1] & 0x08) != 0 ? 90 : (d[1] & 0x04) != 0 ? 50 : (d[1] & 0x02) != 0 ? 20 : 5;
            estimated = true;
        }
        var charge = d[2] switch
        {
            0 => ChargeState.Discharging,
            1 or 2 => ChargeState.Charging,
            3 => ChargeState.Full,
            _ => ChargeState.Error,
        };
        return new BatteryState(Math.Clamp(percent, 0, 100), charge, estimated);
    }

    /// <summary>Feature 0x1000 (battery level status): [percent, next level, status].</summary>
    public static BatteryState FromLevelStatus(ReadOnlySpan<byte> d)
    {
        var charge = d[2] switch
        {
            0 => ChargeState.Discharging,
            1 or 2 or 4 => ChargeState.Charging,
            3 => ChargeState.Full,
            _ => ChargeState.Error,
        };
        return new BatteryState(Math.Clamp((int)d[0], 0, 100), charge, Estimated: true);
    }

    /// <summary>Feature 0x1001 (battery voltage): [millivolts high, low, flags].</summary>
    public static BatteryState FromVoltage(ReadOnlySpan<byte> d)
    {
        int mv = (d[0] << 8) | d[1];
        var charge = ChargeState.Discharging;
        if ((d[2] & 0x80) != 0)
        {
            charge = (d[2] & 0x07) switch
            {
                0 or 2 => ChargeState.Charging,
                1 => ChargeState.Full,
                _ => ChargeState.Error,
            };
        }
        return new BatteryState(PercentFromMillivolts(mv), charge, Estimated: true);
    }

    // A single lithium cell at rest. Good to a few percent, which is why such readings are marked as estimates.
    private static readonly (int Mv, int Percent)[] Curve =
    {
        (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40),
        (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3579, 2), (3500, 0),
    };

    public static int PercentFromMillivolts(int mv)
    {
        if (mv >= Curve[0].Mv) return 100;
        for (int i = 1; i < Curve.Length; i++)
        {
            if (mv >= Curve[i].Mv)
            {
                var (hiMv, hiPct) = Curve[i - 1];
                var (loMv, loPct) = Curve[i];
                return loPct + (int)Math.Round((double)(mv - loMv) * (hiPct - loPct) / (hiMv - loMv));
            }
        }
        return 0;
    }
}

public enum AlertKind
{
    /// <summary>Battery is low: ask the user to charge.</summary>
    Low,
    /// <summary>Battery is nearly empty: ask urgently.</summary>
    Critical,
    /// <summary>Charging finished.</summary>
    Full,
    /// <summary>The charger was connected: take the prompt away.</summary>
    Dismiss,
}

public readonly record struct BatteryAlert(AlertKind Kind, int Percent);

/// <summary>
/// Decides when to prompt for one device. Fed with every battery reading; answers with at most one prompt.
/// It prompts when the level first drops to the low mark, again at the critical mark, and then at the chosen
/// interval for as long as the device keeps running down. Putting it on charge ends that.
/// </summary>
public sealed class BatteryAlerts
{
    private AlertKind? _stage;
    private DateTime _lastPrompt;
    private bool _fullShown;
    private bool _prompted;

    public BatteryAlert? Evaluate(BatteryState battery, Settings settings, DateTime now)
    {
        if (battery.OnPower)
        {
            bool hadPrompt = _prompted;
            _stage = null;
            _prompted = false;
            if (battery.Charge == ChargeState.Full && settings.NotifyWhenFull && !_fullShown)
            {
                _fullShown = true;
                return new BatteryAlert(AlertKind.Full, battery.Percent);
            }
            return hadPrompt ? new BatteryAlert(AlertKind.Dismiss, battery.Percent) : null;
        }

        _fullShown = false;
        if (battery.Charge == ChargeState.Error) return null;

        int critical = Math.Min(settings.CriticalPercent, settings.LowPercent);
        AlertKind? stage = battery.Percent <= critical ? AlertKind.Critical : battery.Percent <= settings.LowPercent ? AlertKind.Low : null;
        if (stage == null)
        {
            // A reading that wobbles around the mark must not prompt each time it dips: clear only once well above it.
            if (battery.Percent > settings.LowPercent + 2) _stage = null;
            return null;
        }

        bool worse = _stage == null || (stage == AlertKind.Critical && _stage == AlertKind.Low);
        int minutes = stage == AlertKind.Critical ? settings.CriticalRemindMinutes : settings.RemindMinutes;
        bool due = minutes > 0 && now - _lastPrompt >= TimeSpan.FromMinutes(minutes);
        if (!worse && !due) return null;

        _stage = stage;
        _lastPrompt = now;
        _prompted = true;
        return new BatteryAlert(stage.Value, battery.Percent);
    }
}
