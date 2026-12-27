using LibreHardwareMonitor.Hardware;
using WattCost.Core.Sensing;

namespace WattCost.Service.Sensors;

/// <summary>AMD Radeon and Intel Arc cards. Best effort: the sensors offered differ by driver and card.</summary>
internal sealed class OtherGpuSensor : IDisposable
{
    private static readonly string[] DiscreteNames =
        ["Radeon RX", "Radeon Pro", "Radeon VII", "Arc(TM) A", "Arc(TM) B", "Arc A", "Arc B", "Arc Pro"];

    private readonly Computer _computer = new() { IsGpuEnabled = true };

    public OtherGpuSensor() => _computer.Open();

    public IReadOnlyList<GpuReading> Read()
    {
        var list = new List<GpuReading>();
        foreach (var hardware in _computer.Hardware)
        {
            if (!IsDiscrete(hardware.Name)) continue;
            hardware.Update();
            // The largest figure is the whole card; smaller ones are its chip or memory alone.
            var watts = hardware.Sensors.Where(s => s.SensorType == SensorType.Power && s.Value is > 0 and < 1500).Max(s => (double?)s.Value);
            list.Add(new GpuReading(hardware.Name, watts, false));
        }
        return list;
    }

    /// <summary>Graphics built into the processor are already in the processor's own figure.</summary>
    public static bool IsDiscrete(string name) =>
        DiscreteNames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

    public void Dispose() => _computer.Close();
}
