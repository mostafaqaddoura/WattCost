using WattCost.Core.Sensing;

namespace WattCost.Core.Energy;

/// <summary>Power at the wall, split by how it is known. On battery there is no charger loss, so the total is the device alone.</summary>
/// <param name="BatteryChargeWatts">Negative when the battery helps the charger, as it can in a demanding game.</param>
/// <param name="CpuWatts">Null when the processor sensor is missing: its power is then not included and the app warns the user.</param>
public sealed record PowerBreakdown(
    double? CpuWatts,
    double GpuWatts,
    double? BatteryChargeWatts,
    double MemoryWatts,
    bool MemoryMeasured,
    double DisplayWatts,
    double BoardWatts,
    double OtherWatts,
    double LossWatts,
    double MarginPercent)
{
    public double MeasuredWatts => (CpuWatts ?? 0) + GpuWatts + (BatteryChargeWatts ?? 0) + (MemoryMeasured ? MemoryWatts : 0);
    public double EstimatedWatts => DisplayWatts + BoardWatts + OtherWatts + (MemoryMeasured ? 0 : MemoryWatts);
    public double WallWatts => MeasuredWatts + EstimatedWatts + LossWatts;
}

/// <summary>Turns sensor readings and the device profile into power at the wall.</summary>
public static class PowerModel
{
    public static PowerBreakdown Calculate(SensorSnapshot s, DeviceProfile p)
    {
        var gpu = s.Gpus.Sum(g => g.Watts ?? 0);
        var memory = s.MemoryWatts ?? p.Memory.Watts;
        var display = p.DisplayWatts(s.BrightnessPercent, s.DisplayOn);
        if (s.Battery is { AcOnline: false, DischargeWatts: > 0 and var total }) return FromBattery(s, p, total, gpu, memory, display);

        // What the battery adds now did not come from the wall now. It was, or will be, counted while charging.
        double? battery = s.Battery is { ChargeWatts: null, DischargeWatts: null } ? null : (s.Battery.ChargeWatts ?? 0) - (s.Battery.DischargeWatts ?? 0);
        var measured = (s.CpuPackageWatts ?? 0) + gpu + (battery ?? 0) + (s.MemoryWatts ?? 0);
        // Grows with the parts it feeds and cools, on top of what it uses at rest.
        var board = p.Board.Watts + p.LoadShare * ((s.CpuPackageWatts ?? 0) + gpu + (s.MemoryWatts ?? 0));
        var estimated = display + board + p.OtherWatts + (s.MemoryWatts is null ? p.Memory.Watts : 0);

        var efficiency = Math.Clamp(p.SupplyEfficiency, 0.5, 1);
        var loss = s.Battery.AcOnline ? (measured + estimated) * (1 / efficiency - 1) : 0;
        var margin = p.ManualMarginPercent ?? Margin(measured, display, board, loss, s.MemoryWatts is null, p);

        return new PowerBreakdown(s.CpuPackageWatts, gpu, battery, memory, s.MemoryWatts is not null,
            display, board, p.OtherWatts, loss, margin);
    }

    // On battery its own sensor already covers the whole laptop. The other sensors only say how that total is split,
    // and whatever they don't explain belongs to the parts without a sensor, so nothing is counted twice.
    private static PowerBreakdown FromBattery(SensorSnapshot s, DeviceProfile p, double total, double gpu, double memory, double display)
    {
        const double sensorError = 5;
        var rest = Math.Max(0, total - (s.CpuPackageWatts ?? 0) - gpu - (s.MemoryWatts ?? 0));
        double Take(double watts)
        {
            var part = Math.Min(watts, rest);
            rest -= part;
            return part;
        }
        var memoryPart = s.MemoryWatts is null ? Take(memory) : memory;
        var (screen, other) = (Take(display), Take(p.OtherWatts));
        return new PowerBreakdown(s.CpuPackageWatts, gpu, null, memoryPart, s.MemoryWatts is not null, screen, rest, other, 0, sensorError);
    }

    // Assumed uncertainty of each group. Added in full rather than averaged out, so the margin is not flattering.
    private static double Margin(double measured, double display, double board, double loss, bool memoryEstimated, DeviceProfile p)
    {
        var memory = memoryEstimated ? p.Memory.Watts : 0;
        var total = measured + display + board + p.OtherWatts + memory + loss;
        if (total <= 0) return 0;
        var error = measured * 0.05
            + display * Uncertainty(p.DisplaySource)
            + board * Uncertainty(p.Board.Source)
            + memory * Uncertainty(p.Memory.Source)
            + p.OtherWatts * Uncertainty(ValueSource.Manual)
            + loss * 0.3;
        return Math.Round(error / total * 100, 1);
    }

    private static double Uncertainty(ValueSource source) => source switch
    {
        ValueSource.Calibrated => 0.15,
        ValueSource.Manual => 0.25,
        ValueSource.EnergyStar => 0.35,
        _ => 0.5
    };
}
