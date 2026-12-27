using WattCost.Core.Sensing;

namespace WattCost.Service.Sensors;

/// <summary>Reads every sensor once. Used from one thread.</summary>
internal sealed class SensorHub(CpuSensor cpu, NvidiaSensor nvidia, OtherGpuSensor? otherGpus, Screen screen, TimeProvider time) : IDisposable
{
    private const int BrightnessEveryReads = 5;
    private readonly BatterySensor _battery = new();
    private int? _brightness;
    private bool _hadBrightness;
    private int _reads;

    /// <summary>On battery nothing is counted, so only the battery itself is read. That saves power too.</summary>
    public SensorSnapshot ReadBatteryOnly() => new(time.GetUtcNow(), _battery.Read(), null, null, [], _brightness, Screen.IsOn);

    public SensorSnapshot Read()
    {
        if (_reads++ % BrightnessEveryReads == 0)
        {
            _brightness = Screen.ReadBrightness();
            _hadBrightness |= _brightness is not null;
        }
        var (package, memory) = cpu.Read();
        IReadOnlyList<GpuReading> gpus = otherGpus is null ? nvidia.Read() : [.. nvidia.Read(), .. otherGpus.Read()];
        // Brightness that disappears means the built-in screen is off, as with the lid closed and a monitor connected.
        var on = Screen.IsOn && !(_hadBrightness && _brightness is null);
        return new SensorSnapshot(time.GetUtcNow(), _battery.Read(), package, memory, gpus, _brightness, on);
    }

    public void Dispose()
    {
        _battery.Dispose();
        cpu.Dispose();
        nvidia.Dispose();
        otherGpus?.Dispose();
        screen.Dispose();
    }
}
