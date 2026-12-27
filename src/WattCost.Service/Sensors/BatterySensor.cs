using System.Runtime.InteropServices;
using WattCost.Core.Sensing;

namespace WattCost.Service.Sensors;

/// <summary>Charger and level come from Windows, power from the battery itself. Works without a signed-in user.</summary>
internal sealed partial class BatterySensor : IDisposable
{
    private readonly BatteryDevice _device = new();

    private const int SystemBatteryState = 5;

    // Windows reports this when the battery does not know its rate.
    private const int UnknownRate = unchecked((int)0x80000000);

    public BatteryReading Read()
    {
        var status = CallNtPowerInformation(SystemBatteryState, 0, 0, out var s, (uint)Marshal.SizeOf<BatteryState>());
        if (status != 0) return BatteryReading.None;
        var rate = s.BatteryPresent != 0 ? _device.ReadRate() ?? s.Rate : 0;
        return Convert(s.AcOnLine != 0, s.BatteryPresent != 0, s.Charging != 0, s.MaxCapacity, s.RemainingCapacity, rate);
    }

    public void Dispose() => _device.Dispose();

    internal static BatteryReading Convert(bool ac, bool present, bool charging, uint max, uint remaining, int rate)
    {
        if (!present) return new BatteryReading(false, ac, false, null, null, null);

        double? watts = rate == UnknownRate ? null : rate / 1000.0;
        double? percent = max > 0 ? Math.Clamp(remaining * 100.0 / max, 0, 100) : null;
        return new BatteryReading(
            true, ac, charging && !(watts < 0),
            watts is { } c ? Math.Max(0, c) : null,
            watts is { } d ? Math.Max(0, -d) : null,
            percent);
    }

    [LibraryImport("powrprof.dll")]
    private static partial int CallNtPowerInformation(int level, nint input, uint inputLength, out BatteryState output, uint outputLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryState
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare1, Spare2, Spare3;
        public byte Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }
}
