using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;
using WattCost.Core.Sensing;
using WattCost.Service;

namespace WattCost.Tests;

internal static class Samples
{
    public static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public static SignedInUser User { get; } = new("S-1-5-21-1-1003", "mosta", 100);
    public static SignedInUser Other { get; } = new("S-1-5-21-1-1001", "MSI", 200);
    public static UserAccount Account { get; } = new(User.Sid, User.Name);

    // Most tests are about one user only.
    public static LiveStatus GetLive(this PowerEngine engine) => engine.GetLive(User);

    public static DeviceInfo Laptop { get; } = new("Micro-Star International Co., Ltd.", "GF63 Thin 10SC", "MS-16R5", "i5-10500H", true, 1, 1, 1, true, 15.3);

    public static DeviceProfile Profile { get; } = new()
    {
        IsLaptop = true,
        Board = new EstimatedPart(6, ValueSource.Category),
        DisplayFloor = new EstimatedPart(1, ValueSource.Category),
        DisplayCurve = [new(0, 0), new(100, 4)],
        DisplaySource = ValueSource.Category,
        Memory = new EstimatedPart(1, ValueSource.Category),
        LoadShare = 0,
        SupplyEfficiency = 0.8
    };

    public static SensorSnapshot Plugged(double cpu = 10, double gpu = 5, double charge = 0, int brightness = 50, DateTimeOffset? at = null) =>
        new(at ?? Noon, new BatteryReading(true, true, charge > 0, charge, 0, 90), cpu, 2, [new GpuReading("GTX 1650", gpu, false)], brightness, true);

    public static SensorSnapshot OnBattery(double discharge, double cpu = 10, double gpu = 5) =>
        new(Noon, new BatteryReading(true, false, false, 0, discharge, 90), cpu, 2, [new GpuReading("GTX 1650", gpu, false)], 50, true);
}
