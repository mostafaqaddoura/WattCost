using WattCost.Core.Sensing;

namespace WattCost.Core.Energy;

/// <summary>One line of the total, in the order it is shown.</summary>
/// <param name="Key">Identifies the part. For a graphics card this is its own name.</param>
public sealed record PowerPart(string Key, double? Watts, PartSource Source);

public enum PartSource { Sensor, Missing, Asleep, Estimate, Manual, Helping, Remainder }

/// <summary>Average watts since the last reset. The two totals each cover only their own kind of time.</summary>
public sealed record PowerAverages(DateTimeOffset Since, double? WallWatts, double? OnBatteryWatts, IReadOnlyDictionary<string, double> Parts);

public static class PowerParts
{
    public const string Cpu = "Part_Cpu", Battery = "Part_Battery", Memory = "Part_Memory", Display = "Part_Display",
        Board = "Part_Board", Other = "Part_Other", Loss = "Part_Loss";

    public static IEnumerable<PowerPart> List(SensorSnapshot s, PowerBreakdown p)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(p);
        yield return Sensor(Cpu, p.CpuWatts);
        foreach (var gpu in s.Gpus) yield return gpu.Asleep ? new PowerPart(gpu.Name, gpu.Watts, PartSource.Asleep) : Sensor(gpu.Name, gpu.Watts);
        if (s.Battery is { Present: true, AcOnline: true }) yield return p.BatteryChargeWatts < 0 ? new PowerPart(Battery, p.BatteryChargeWatts, PartSource.Helping) : Sensor(Battery, p.BatteryChargeWatts);
        if (p.MemoryWatts > 0) yield return new PowerPart(Memory, p.MemoryWatts, p.MemoryMeasured ? PartSource.Sensor : PartSource.Estimate);
        if (p.DisplayWatts > 0) yield return new PowerPart(Display, p.DisplayWatts, PartSource.Estimate);
        yield return new PowerPart(Board, p.BoardWatts, s.Battery is { AcOnline: false, DischargeWatts: > 0 } ? PartSource.Remainder : PartSource.Estimate);
        if (p.OtherWatts > 0) yield return new PowerPart(Other, p.OtherWatts, PartSource.Manual);
        if (s.Battery.AcOnline) yield return new PowerPart(Loss, p.LossWatts, PartSource.Estimate);
    }

    private static PowerPart Sensor(string key, double? watts) => new(key, watts, watts is null ? PartSource.Missing : PartSource.Sensor);
}

/// <summary>Averages every reading with equal weight, like HWiNFO, so both can be reset together and compared.</summary>
public sealed class AverageTracker
{
    private const string Wall = "Total_Wall", OnBattery = "Total_Battery";
    private readonly Dictionary<string, (double Sum, long Count)> _sums = [];
    private DateTimeOffset _since;

    public AverageTracker(DateTimeOffset now) => _since = now;

    public void Reset(DateTimeOffset now)
    {
        _sums.Clear();
        _since = now;
    }

    public void Add(SensorSnapshot s, PowerBreakdown p)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(p);
        foreach (var part in PowerParts.List(s, p))
            if (part.Watts is { } watts) Count(part.Key, watts);
        if (s.Battery.AcOnline) Count(Wall, p.WallWatts);
        else if (s.Battery.DischargeWatts is > 0 and var total) Count(OnBattery, total);
    }

    private void Count(string key, double watts)
    {
        var (sum, count) = _sums.GetValueOrDefault(key);
        _sums[key] = (sum + watts, count + 1);
    }

    private double? Average(string key) => _sums.TryGetValue(key, out var x) ? x.Sum / x.Count : null;

    public PowerAverages Current => new(_since, Average(Wall), Average(OnBattery),
        _sums.Where(x => x.Key is not (Wall or OnBattery)).ToDictionary(x => x.Key, x => x.Value.Sum / x.Value.Count));
}
