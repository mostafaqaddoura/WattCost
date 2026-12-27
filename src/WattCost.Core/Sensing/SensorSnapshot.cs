namespace WattCost.Core.Sensing;

/// <summary>A graphics card with its own power sensor. Integrated graphics are part of the processor figure.</summary>
/// <param name="Watts">Null when the sensor gave no value. Zero with <paramref name="Asleep"/> when Windows has powered the card off.</param>
public sealed record GpuReading(string Name, double? Watts, bool Asleep);

/// <summary>What the battery reports. Watts are null when the battery does not give a rate.</summary>
public sealed record BatteryReading(
    bool Present,
    bool AcOnline,
    bool Charging,
    double? ChargeWatts,
    double? DischargeWatts,
    double? Percent)
{
    public static BatteryReading None { get; } = new(false, true, false, null, null, null);
}

/// <summary>One reading of every sensor. A null value means "no sensor", never zero watts.</summary>
public sealed record SensorSnapshot(
    DateTimeOffset Time,
    BatteryReading Battery,
    double? CpuPackageWatts,
    double? MemoryWatts,
    IReadOnlyList<GpuReading> Gpus,
    int? BrightnessPercent,
    bool DisplayOn);

public interface ISensorSource : IDisposable
{
    SensorSnapshot Read();
}
