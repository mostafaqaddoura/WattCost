using WattCost.Core.Energy;
using WattCost.Core.Reports;
using WattCost.Core.Storage;

namespace WattCost.Tests;

public sealed class StoreAndReportTests : IDisposable
{
    private const long Me = 1;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wattcost-{Guid.NewGuid():N}.db");

    private static EnergySlice Kwh(DateTimeOffset at, double kwh) => new(at, 3600, kwh * 1000, 0, 0, kwh * 100);

    [Fact]
    public void Old_usage_keeps_its_old_price()
    {
        using var store = new UsageStore(_path);
        store.SetPrice(new Price(2m, "EGP"), Samples.Noon);
        store.Add(Me, [Kwh(Samples.Noon, 1)]);
        store.SetPrice(new Price(3m, "EGP"), Samples.Noon);
        store.Add(Me, [Kwh(Samples.Noon, 1)]);

        var report = Report(store, ReportGrouping.Day);
        Assert.Equal(new Money("EGP", 5m), report.Total.Cost);
        Assert.Equal(2, report.Total.TotalKwh, 9);
        Assert.Equal(10, report.Total.MarginPercent, 6);
    }

    [Fact]
    public void Usage_before_the_first_price_takes_that_price()
    {
        using var store = new UsageStore(_path);
        store.Add(Me, [Kwh(Samples.Noon, 2)]);
        Assert.True(Report(store, ReportGrouping.Day).HasUnpricedUsage);
        store.SetPrice(new Price(1.5m, "$"), Samples.Noon);
        Assert.Equal(3m, Report(store, ReportGrouping.Day).Total.Cost!.Amount);
    }

    [Fact]
    public void Everything_survives_a_restart()
    {
        using (var store = new UsageStore(_path))
        {
            store.SetPrice(new Price(0.123456m, "€"), Samples.Noon);
            store.Add(Me, [Kwh(Samples.Noon, 1)]);
            store.SetSetting("profile", Samples.Profile);
        }
        using var again = new UsageStore(_path);
        Assert.Equal(new Price(0.123456m, "€"), again.CurrentPrice);
        Assert.Equal(1, Report(again, ReportGrouping.Day).Total.TotalKwh, 9);
        Assert.Equal(4, again.GetSetting<DeviceProfile>("profile")!.DisplayCurve[1].Watts);
    }

    [Fact]
    public void Changing_the_currency_only_changes_the_sign()
    {
        using var store = new UsageStore(_path);
        store.SetPrice(new Price(2m, "$"), Samples.Noon);
        store.Add(Me, [Kwh(Samples.Noon, 1)]);
        store.SetPrice(new Price(2m, "₪"), Samples.Noon);
        Assert.Equal(new Money("₪", 2m), Report(store, ReportGrouping.Day).Total.Cost);
        store.Add(Me, [Kwh(Samples.Noon, 1)]);
        store.SetPrice(new Price(5m, "EGP"), Samples.Noon);
        store.Add(Me, [Kwh(Samples.Noon, 1)]);
        Assert.Equal(new Money("EGP", 9m), Report(store, ReportGrouping.Day).Total.Cost);
        Assert.Equal(new Price(5m, "EGP"), store.CurrentPrice);
    }

    [Fact]
    public void Records_with_two_signs_from_an_older_version_get_the_newest()
    {
        using (var store = new UsageStore(_path))
        {
            store.SetPrice(new Price(2m, "$"), Samples.Noon);
            store.Add(Me, [Kwh(Samples.Noon, 1)]);
            store.SetPrice(new Price(3m, "₪"), Samples.Noon);
            store.Add(Me, [Kwh(Samples.Noon, 1)]);
        }
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            db.Open();
            using var old = db.CreateCommand();
            old.CommandText = "UPDATE prices SET currency='$' WHERE id=1";
            Assert.Equal(1, old.ExecuteNonQuery());
        }
        using var again = new UsageStore(_path);
        Assert.Equal(new Money("₪", 5m), Report(again, ReportGrouping.Day).Total.Cost);
        Assert.Equal(new Price(3m, "₪"), again.CurrentPrice);
    }

    [Fact]
    public void Records_from_before_profiles_are_kept_and_go_to_the_first_user()
    {
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            db.Open();
            using var old = db.CreateCommand();
            old.CommandText = """
                CREATE TABLE prices(id INTEGER PRIMARY KEY, micros INTEGER NOT NULL, currency TEXT NOT NULL, since INTEGER NOT NULL);
                CREATE TABLE usage(slot INTEGER NOT NULL, price_id INTEGER NOT NULL, seconds REAL NOT NULL, measured_wh REAL NOT NULL,
                    estimated_wh REAL NOT NULL, loss_wh REAL NOT NULL, margin_wh REAL NOT NULL, PRIMARY KEY(slot, price_id)) WITHOUT ROWID;
                INSERT INTO prices VALUES(1, 2000000, '$', 0);
                INSERT INTO usage VALUES($slot, 1, 900, 700, 200, 100, 50);
                PRAGMA user_version=1;
                """;
            old.Parameters.AddWithValue("$slot", Samples.Noon.ToUnixTimeSeconds() / 900);
            old.ExecuteNonQuery();
        }
        using (var store = new UsageStore(_path)) Assert.Single(store.Read(UsageStore.Unassigned, Samples.Noon, Samples.Noon.AddHours(1)));
        using var again = new UsageStore(_path);
        var id = again.GetProfile(Samples.User.Sid, "mosta").Id;
        again.AdoptUnassigned(id);
        Assert.Empty(again.Read(UsageStore.Unassigned, Samples.Noon, Samples.Noon.AddHours(1)));
        var slot = Assert.Single(again.Read(id, Samples.Noon, Samples.Noon.AddHours(1)));
        Assert.Equal((900, 700, 200, 100, 50, new Price(2, "$")), (slot.Seconds, slot.MeasuredWh, slot.EstimatedWh, slot.LossWh, slot.MarginWh, slot.Price));
    }

    [Fact]
    public void Deleting_removes_only_the_chosen_days()
    {
        using var store = new UsageStore(_path);
        store.SetPrice(new Price(1m, "$"), Samples.Noon);
        var day = new DateOnly(2026, 12, 26);
        var (from, to) = UsageReport.UtcRange(day, day, TimeZoneInfo.Utc);
        store.Add(Me, [Kwh(from.AddSeconds(-1), 1), Kwh(from, 2), Kwh(to.AddSeconds(-1), 3), Kwh(to, 4)]);
        store.Delete(Me, from, to);
        Assert.Equal([1000, 4000], store.Read(Me, from.AddDays(-1), to.AddDays(1)).Select(s => s.WallWh));
        Assert.Equal(new Price(1m, "$"), store.CurrentPrice);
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
        store.Add(Me, [Kwh(new DateTimeOffset(local, zone.GetUtcOffset(local)), 1), Kwh(new DateTimeOffset(local.AddHours(-1), zone.GetUtcOffset(local)), 1)]);

        var day = new DateOnly(2026, 12, 26);
        var (from, to) = UsageReport.UtcRange(day, day, zone);
        var row = Assert.Single(UsageReport.Build("PC", Samples.Account, day, day, ReportGrouping.Hour, store.Read(Me, from, to), zone).Rows);
        Assert.Equal(local.Date, row.Start);
        Assert.Equal(1, row.TotalKwh, 9);
    }

    private static UsageReport Report(UsageStore store, ReportGrouping grouping)
    {
        var day = new DateOnly(2026, 12, 26);
        var (from, to) = UsageReport.UtcRange(day, day, TimeZoneInfo.Utc);
        return UsageReport.Build("PC", Samples.Account, day, day, grouping, store.Read(Me, from, to), TimeZoneInfo.Utc);
    }

    public void Dispose()
    {
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" }) File.Delete(f);
    }
}
