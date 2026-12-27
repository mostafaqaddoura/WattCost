namespace WattCost.Core.Energy;

/// <summary>Where a number came from, so the app can always tell the user.</summary>
public enum ValueSource { Category, EnergyStar, Calibrated, Manual }

/// <summary>Extra watts the screen uses at a brightness level, compared with its dimmest setting.</summary>
public sealed record BrightnessPoint(int Percent, double Watts);

/// <summary>A part without a power sensor.</summary>
public sealed record EstimatedPart(double Watts, ValueSource Source);

/// <summary>Everything about the device that its sensors can't tell.</summary>
public sealed record DeviceProfile
{
    public required bool IsLaptop { get; init; }

    /// <summary>Motherboard, fans, drives and network. After calibration this is a measured idle baseline.</summary>
    public required EstimatedPart Board { get; init; }

    /// <summary>
    /// Extra watts for each watt the processor, memory and graphics sensors report: the voltage converters that feed
    /// them, and the fans that cool them. The usual value covers the converters alone, which are about 87% efficient.
    /// Calibration measures the real one: an MSI GF63 gave about 0.4, which is 18 W when the sensors report 45 W.
    /// </summary>
    public double LoadShare { get; init; } = 0.15;

    /// <summary>The screen at its dimmest. Zero when the screen has its own plug and isn't counted.</summary>
    public required EstimatedPart DisplayFloor { get; init; }

    public required IReadOnlyList<BrightnessPoint> DisplayCurve { get; init; }

    public required ValueSource DisplaySource { get; init; }

    /// <summary>Used only when the processor has no memory power counter.</summary>
    public required EstimatedPart Memory { get; init; }

    /// <summary>Anything the user adds, such as a USB lamp.</summary>
    public double OtherWatts { get; init; }

    /// <summary>Share of wall power that reaches the device: the rest is lost as heat in the charger or power supply.</summary>
    public required double SupplyEfficiency { get; init; }

    /// <summary>Set by the user. Null means the app works the margin out from how much was measured.</summary>
    public double? ManualMarginPercent { get; init; }

    public double DisplayWatts(int? brightness, bool on)
    {
        if (!on) return 0;
        return DisplayFloor.Watts + Interpolate(DisplayCurve, brightness ?? 50);
    }

    private static double Interpolate(IReadOnlyList<BrightnessPoint> curve, int percent)
    {
        if (curve.Count == 0) return 0;
        var points = curve.OrderBy(p => p.Percent).ToList();
        if (percent <= points[0].Percent) return points[0].Watts;
        for (var i = 1; i < points.Count; i++)
        {
            if (percent > points[i].Percent) continue;
            var (a, b) = (points[i - 1], points[i]);
            return a.Watts + (b.Watts - a.Watts) * (percent - a.Percent) / (b.Percent - a.Percent);
        }
        return points[^1].Watts;
    }
}
