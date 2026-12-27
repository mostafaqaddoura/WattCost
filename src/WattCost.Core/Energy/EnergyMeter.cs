using WattCost.Core.Sensing;

namespace WattCost.Core.Energy;

/// <summary>Energy used in one interval while connected to the wall.</summary>
public sealed record EnergySlice(DateTimeOffset Time, double Seconds, double MeasuredWh, double EstimatedWh, double LossWh, double MarginWh)
{
    public double WallWh => MeasuredWh + EstimatedWh + LossWh;
}

/// <summary>Adds power up over time. Counts only while the device is connected to the wall.</summary>
public sealed class EnergyMeter(TimeProvider time)
{
    // A longer gap means the computer slept or the service was paused: the power in between is unknown, so it isn't invented.
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(10);

    private long? _last;

    public EnergySlice? Add(SensorSnapshot snapshot, PowerBreakdown power)
    {
        var now = time.GetTimestamp();
        var previous = _last;
        _last = now;

        if (!snapshot.Battery.AcOnline) { _last = null; return null; }
        if (previous is not { } start) return null;

        var elapsed = time.GetElapsedTime(start, now);
        if (elapsed <= TimeSpan.Zero || elapsed > MaxGap) return null;

        var hours = elapsed.TotalHours;
        return new EnergySlice(snapshot.Time, elapsed.TotalSeconds,
            power.MeasuredWatts * hours, power.EstimatedWatts * hours, power.LossWatts * hours,
            power.WallWatts * hours * power.MarginPercent / 100);
    }
}
