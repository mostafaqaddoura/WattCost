using WattCost.Core.Energy;

namespace WattCost.Core.Device;

/// <summary>Starting values for parts that have no sensor. Typical figures, always labelled as estimates in the app.</summary>
public static class Estimates
{
    private const double DimmestShare = 0.25;

    public static DeviceProfile ForCategory(DeviceInfo d)
    {
        ArgumentNullException.ThrowIfNull(d);
        // Watts at idle: board, network and fans, then each drive.
        var board = d.IsLaptop
            ? 3.5 + (d.HasDiscreteGpu ? 1.5 : 0) + d.SolidStateDrives * 0.7 + d.HardDrives * 1.2
            : 25 + d.SolidStateDrives * 1.5 + d.HardDrives * 5;
        var full = d.IsLaptop ? FullBrightnessWatts(d.ScreenInches ?? 15.6) : 0;
        return new DeviceProfile
        {
            IsLaptop = d.IsLaptop,
            Board = new EstimatedPart(Math.Round(board, 1), ValueSource.Category),
            DisplayFloor = new EstimatedPart(Math.Round(full * DimmestShare, 1), ValueSource.Category),
            DisplayCurve = Linear(full * (1 - DimmestShare)),
            DisplaySource = ValueSource.Category,
            Memory = new EstimatedPart(Math.Max(1, d.MemoryModules) * (d.IsLaptop ? 1.0 : 3.0), ValueSource.Category),
            SupplyEfficiency = d.IsLaptop ? 0.88 : 0.87
        };
    }

    /// <summary>Uses the measured screen power of a certified laptop. Only the screen: its other figures are for a near-sleep state.</summary>
    public static DeviceProfile WithScreen(DeviceProfile profile, DeviceInfo d, double screenWatts)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(d);
        // The test sets the screen to about 90 of a typical 300 nits. The difference it gives also contains a little
        // processor power, so it can move the typical figure for this screen size only within limits.
        const double testLevel = 0.3;
        var typical = FullBrightnessWatts(d.ScreenInches ?? 15.6);
        var full = Math.Clamp(screenWatts / (DimmestShare + (1 - DimmestShare) * testLevel), typical * 0.7, typical * 1.5);
        return profile with
        {
            DisplayFloor = new EstimatedPart(Math.Round(full * DimmestShare, 1), ValueSource.EnergyStar),
            DisplayCurve = Linear(full * (1 - DimmestShare)),
            DisplaySource = ValueSource.EnergyStar
        };
    }

    // Backlight power grows with area. A 15.6 inch laptop screen comes to about 6 W.
    private static double FullBrightnessWatts(double inches)
    {
        var area = inches * inches * 16 * 9 / (16 * 16 + 9 * 9);
        return 1.2 + area * 0.045;
    }

    private static List<BrightnessPoint> Linear(double watts) => [new(0, 0), new(100, Math.Round(watts, 1))];
}
