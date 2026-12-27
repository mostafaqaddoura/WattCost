using WattCost.Core.Energy;
using WattCost.Core.Reports;
using WattCost.Core.Storage;

namespace WattCost.Tests;

public sealed class StoreAndReportTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wattcost-{Guid.NewGuid():N}.db");

    private static EnergySlice Kwh(DateTimeOffset at, double kwh) => new(at, 3600, kwh * 1000, 0, 0, kwh * 100);

    [Fact]
    public void Old_usage_keeps_its_old_price()
    {
        using var store = new UsageStore(_path);
        store.SetPrice(new Price(2m, "EGP"), Samples.Noon);
        store.Add([Kwh(Samples.Noon, 1)]);
        store.SetPrice(new Price(3m, "EGP"), Samples.Noon);
        store.Add([Kwh(Samples.Noon, 1)]);

        var report = Report(store, ReportGrouping.Day);
        Assert.Equal(new Money("EGP", 5m), Assert.Single(report.Total.Costs));
        Assert.Equal(2, report.Total.TotalKwh, 9);
        Assert.Equal(10, report.Total.MarginPercent, 6);
    }

    [Fact]
    public void Usage_before_the_first_price_takes_that_price()
    {
        using var store = new UsageStore(_path);
        store.Add([Kwh(Samples.Noon, 2)]);
        Assert.True(Report(store, ReportGrouping.Day).HasUnpricedUsage);
        store.SetPrice(new Price(1.5m, "$"), Samples.Noon);
        Assert.Equal(3m, Report(store, ReportGrouping.Day).Total.Costs[0].Amount);
    }

    [Fact]
    public void Everything_survives_a_restart()
    {
        using (var store = new UsageStore(_path))
        {
            store.SetPrice(new Price(0.123456m, "€"), Samples.Noon);
            store.Add([Kwh(Samples.Noon, 1)]);
            store.SetSetting("profile", Samples.Profile);
        }
        using var again = new UsageStore(_path);
        Assert.Equal(new Price(0.123456m, "€"), again.CurrentPrice);
        Assert.Equal(1, Report(again, ReportGrouping.Day).Total.TotalKwh, 9);
        Assert.Equal(4, again.GetSetting<DeviceProfile>("profile")!.DisplayCurve[1].Watts);
    }

    [Fact]
    public void Two_currencies_are_never_added_together()
    {
        using var store = new UsageStore(_path);
        store.SetPrice(new Price(1m, "$"), Samples.Noon);
        store.Add([Kwh(Samples.Noon, 1)]);
        store.SetPrice(new Price(1m, "€"), Samples.Noon);
        store.Add([Kwh(Samples.Noon, 1)]);
        Assert.Equal(2, Report(store, ReportGrouping.Day).Total.Costs.Count);
    }

    [Theory]
    [InlineData("India Standard Time")]     // +5:30
    [InlineData("Egypt Standard Time")]
    [InlineData("Hawaiian Standard Time")]
    public void Hours_and_days_follow_local_time(string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var local = new DateTime(2026, 12, 26, 0, 30, 0);
        using var store = new UsageStore(_path);
        store.Add([Kwh(new DateTimeOffset(local, zone.GetUtcOffset(local)), 1), Kwh(new DateTimeOffset(local.AddHours(-1), zone.GetUtcOffset(local)), 1)]);

        var day = new DateOnly(2026, 12, 26);
        var (from, to) = UsageReport.UtcRange(day, day, zone);
        var row = Assert.Single(UsageReport.Build("PC", day, day, ReportGrouping.Hour, store.Read(from, to), zone).Rows);
        Assert.Equal(local.Date, row.Start);
        Assert.Equal(1, row.TotalKwh, 9);
    }

    private static UsageReport Report(UsageStore store, ReportGrouping grouping)
    {
        var day = new DateOnly(2026, 12, 26);
        var (from, to) = UsageReport.UtcRange(day, day, TimeZoneInfo.Utc);
        return UsageReport.Build("PC", day, day, grouping, store.Read(from, to), TimeZoneInfo.Utc);
    }

    public void Dispose()
    {
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" }) File.Delete(f);
    }
}
