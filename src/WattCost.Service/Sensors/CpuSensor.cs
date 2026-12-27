using LibreHardwareMonitor.Hardware;

namespace WattCost.Service.Sensors;

/// <summary>
/// Reads the processor's energy counters. Each value is the average power since the previous read,
/// so multiplying by the elapsed time gives the energy actually used. Needs administrator rights and PawnIO.
/// </summary>
internal sealed class CpuSensor : IDisposable
{
    private readonly Computer _computer = new() { IsCpuEnabled = true };

    public CpuSensor() => _computer.Open();

    public string? Name => _computer.Hardware.FirstOrDefault()?.Name;

    public IReadOnlyList<(string Name, double? Watts)> ReadAll()
    {
        var all = new List<(string, double?)>();
        foreach (var hardware in _computer.Hardware)
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
                if (sensor.SensorType == SensorType.Power) all.Add((sensor.Name, sensor.Value));
        }
        return all;
    }

    // "CPU Platform" is left out on purpose: many makers never set it up. On an MSI GF63 it reads less than the processor alone.
    public (double? Package, double? Memory) Read()
    {
        var all = ReadAll();
        return (Sum(all, "CPU Package", "Package"), Sum(all, "CPU Memory"));
    }

    // Sums over processors for the rare board with two of them. A value of zero means the counter is not working.
    private static double? Sum(IReadOnlyList<(string Name, double? Watts)> all, params string[] names)
    {
        var values = all.Where(s => names.Contains(s.Name) && s.Watts is > 0 and < 2000).Select(s => s.Watts!.Value).ToList();
        return values.Count > 0 ? values.Sum() : null;
    }

    public void Dispose() => _computer.Close();
}
