using WattCost.Core.Storage;

namespace WattCost.Core.Reports;

public enum ReportGrouping { Hour, Day, Month }

public sealed record Money(string Currency, decimal Amount);

/// <param name="Cost">Null while no price is set.</param>
public sealed record ReportRow(DateTime Start, double Hours, double MeasuredKwh, double EstimatedKwh, double LossKwh, double MarginKwh, Money? Cost)
{
    public double TotalKwh => MeasuredKwh + EstimatedKwh + LossKwh;
    public double AverageWatts => Hours > 0 ? TotalKwh * 1000 / Hours : 0;
    public double MarginPercent => TotalKwh > 0 ? MarginKwh / TotalKwh * 100 : 0;
}

/// <summary>A Windows user whose usage is recorded separately. Id is the Windows security identifier.</summary>
public sealed record UserAccount(string Id, string Name);

public sealed record UsageReport(string Device, UserAccount Profile, DateOnly From, DateOnly To, ReportGrouping Grouping, IReadOnlyList<ReportRow> Rows, ReportRow Total, bool HasUnpricedUsage)
{
    /// <param name="to">Last day, included.</param>
    public static UsageReport Build(string device, UserAccount profile, DateOnly from, DateOnly to, ReportGrouping grouping, IReadOnlyList<UsageSlot> slots, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var inRange = slots
            .Select(s => (Slot: s, Local: TimeZoneInfo.ConvertTime(s.Start, zone).DateTime))
            .Where(x => DateOnly.FromDateTime(x.Local) >= from && DateOnly.FromDateTime(x.Local) <= to)
            .ToList();
        var rows = inRange.GroupBy(x => Start(x.Local, grouping)).OrderBy(g => g.Key)
            .Select(g => Row(g.Key, g.Select(x => x.Slot))).ToList();
        return new UsageReport(device, profile, from, to, grouping, rows,
            Row(from.ToDateTime(TimeOnly.MinValue), inRange.Select(x => x.Slot)), inRange.Any(x => x.Slot.Price is null));
    }

    public static (DateTimeOffset From, DateTimeOffset To) UtcRange(DateOnly from, DateOnly to, TimeZoneInfo zone) =>
        (Utc(from, zone), Utc(to.AddDays(1), zone));

    private static DateTimeOffset Utc(DateOnly day, TimeZoneInfo zone)
    {
        // Midnight does not exist on the day some countries move the clock forward, so step to the first valid time.
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static DateTime Start(DateTime t, ReportGrouping grouping) => grouping switch
    {
        ReportGrouping.Hour => t.Date.AddHours(t.Hour),
        ReportGrouping.Day => t.Date,
        _ => new DateTime(t.Year, t.Month, 1)
    };

    private static ReportRow Row(DateTime start, IEnumerable<UsageSlot> slots)
    {
        var list = slots.ToList();
        // Every price has the same currency sign, so the amounts simply add up.
        var cost = list.FirstOrDefault(s => s.Price is not null)?.Price is { } price
            ? new Money(price.Currency, list.Sum(s => (decimal)s.WallWh / 1000 * (s.Price?.PerKwh ?? 0))) : null;
        return new ReportRow(start, list.Sum(s => s.Seconds) / 3600, list.Sum(s => s.MeasuredWh) / 1000,
            list.Sum(s => s.EstimatedWh) / 1000, list.Sum(s => s.LossWh) / 1000, list.Sum(s => s.MarginWh) / 1000, cost);
    }
}
