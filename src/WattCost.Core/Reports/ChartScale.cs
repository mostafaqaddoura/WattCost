namespace WattCost.Core.Reports;

/// <summary>Rounds a chart's axis to clean numbers.</summary>
public static class ChartScale
{
    /// <returns>The distance between grid lines and the top of the axis.</returns>
    public static (double Step, double Top) For(double max, int lines = 4)
    {
        if (!double.IsFinite(max) || max <= 0) return (0.25, 1);
        var raw = max / lines;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.First(m => m * magnitude >= raw * 0.999999) * magnitude;
        return (step, step * Math.Ceiling(max / step - 1e-9));
    }

    /// <summary>Adds empty hours, days or months, so a quiet period shows as a gap instead of disappearing.</summary>
    public static IReadOnlyList<(DateTime Start, double Kwh)> Fill(UsageReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var known = report.Rows.ToDictionary(r => r.Start, r => r.TotalKwh);
        var end = report.To.ToDateTime(TimeOnly.MaxValue);
        var list = new List<(DateTime, double)>();
        var t = report.From.ToDateTime(TimeOnly.MinValue);
        if (report.Grouping == ReportGrouping.Month) t = new DateTime(t.Year, t.Month, 1);
        while (t <= end)
        {
            list.Add((t, known.GetValueOrDefault(t)));
            t = report.Grouping switch { ReportGrouping.Hour => t.AddHours(1), ReportGrouping.Day => t.AddDays(1), _ => t.AddMonths(1) };
        }
        return list;
    }
}
