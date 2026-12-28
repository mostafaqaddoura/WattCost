using Microsoft.Extensions.Time.Testing;
using WattCost.Core.Calibration;
using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;
using WattCost.Core.Sensing;
using WattCost.Core.Storage;
using WattCost.Core.Updates;
using WattCost.Core.ViewModels;
using WattCost.Service;
using WattCost.Service.Sensors;

namespace WattCost.Tests;

public sealed class EngineAndViewModelTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wattcost-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(Samples.Noon);
    private readonly FileText _text = new("en-US", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
    private readonly UsageStore _store;
    private readonly PowerEngine _engine;
    private bool _busy;
    private readonly Users _users = new();
    private readonly FakeScreen _screen = new() { Brightness = 40 };

    public EngineAndViewModelTests()
    {
        _store = new UsageStore(_path);
        _engine = NewEngine(Samples.Laptop, true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PowerEngine NewEngine(DeviceInfo device, bool driver) =>
        new(_store, device, _time, _screen, x => _busy = x, () => SensorIssue.BatteryDisabled, driver, _users);

    private void Feed(int seconds, Func<SensorSnapshot> snapshot)
    {
        for (var i = 0; i < seconds; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            _engine.Add(snapshot() with { Time = _time.GetUtcNow() }, true);
        }
    }

    [Fact]
    public void Live_total_is_the_same_before_and_after_saving()
    {
        _engine.SetPrice(new Price(2, "EGP"));
        Feed(100, () => Samples.Plugged());
        var before = _engine.GetLive();
        _engine.Flush();
        var after = _engine.GetLive();
        Assert.True(before.Counting);
        Assert.Equal(after.TodayKwh, before.TodayKwh, 12);
        Assert.Equal(after.TodayKwh * 2, (double)after.TodayCost!.Amount, 9);
        Assert.Equal((double)after.TodayCost!.Amount, (double)before.TodayCost!.Amount, 9);
    }

    [Fact]
    public void A_new_price_applies_only_from_now_on()
    {
        _engine.SetPrice(new Price(1, "EGP"));
        Feed(101, () => Samples.Plugged());
        var first = _engine.GetLive().TodayCost!.Amount;
        _engine.SetPrice(new Price(10, "EGP"));
        Assert.Equal((double)first, (double)_engine.GetLive().TodayCost!.Amount, 9);
    }

    [Fact]
    public void On_battery_nothing_is_added()
    {
        Feed(10, () => Samples.Plugged());
        var before = _engine.GetLive().TodayKwh;
        Feed(100, () => Samples.OnBattery(30));
        var live = _engine.GetLive();
        Assert.False(live.Counting);
        Assert.Equal(before, live.TodayKwh);
    }

    [Fact]
    public void Missing_sensors_are_reported_with_their_cause()
    {
        using var engine = NewEngine(Samples.Laptop, false);
        engine.Add(Samples.Plugged() with { Battery = BatteryReading.None }, true);
        Assert.Equal([SensorIssue.BatteryDisabled, SensorIssue.CpuDriverMissing], engine.GetLive().Issues);

        using var pc = NewEngine(Samples.Laptop with { IsLaptop = false }, true);
        pc.Add(Samples.Plugged() with { Battery = BatteryReading.None }, true);
        Assert.Empty(pc.GetLive().Issues);
    }

    [Fact]
    public async Task Calibration_is_saved_with_its_averages_and_the_device_is_put_back()
    {
        Feed(1, () => Samples.Plugged(brightness: 40));
        _engine.StartCalibration();
        var i = 0;
        SensorSnapshot Laptop()
        {
            var cpu = _busy ? 50 : 10;
            return Samples.OnBattery((cpu + 5 + 2) * 1.4 + 7 + _screen.Brightness * 0.04 + Math.Sin(i++ / 5.0) * 0.1, cpu);
        }
        Feed(300, Laptop);
        Assert.True(!_busy && _screen.FullPerformance);
        Feed(400, Laptop);
        Assert.True(_busy && _screen.FullPerformance);
        Assert.Equal(CalibrationLoad.ProcessorAndGraphics, _engine.GetLive().Calibration!.Load);
        Feed(330, Laptop);

        Assert.Equal(CalibrationState.Done, _engine.GetLive().Calibration!.State);
        Assert.Equal(40, _screen.Brightness);
        Assert.False(_screen.Held);
        Assert.False(_busy || _screen.FullPerformance);
        Assert.Equal(ValueSource.Calibrated, _engine.GetSettings().Profile.Board.Source);
        Assert.Equal(0.4, _engine.GetSettings().Profile.LoadShare, 0.02);
        using var restarted = NewEngine(Samples.Laptop, true);
        Assert.Equal(ValueSource.Calibrated, restarted.GetSettings().Profile.Board.Source);

        var vm = new DeviceViewModel(new Direct(restarted), new EnergyStarClient(new HttpClient()), new Prefs(), new Shell(), _text);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(["Screen at 0%", "Screen at 25%", "Screen at 50%", "Screen at 75%", "Screen at 100%", "Processor and graphics card busy", "Processor busy"], vm.CalibrationRows.Select(r => r.Name));
        Assert.Equal(("17.0 W", "13.8 W", "30.8 W"), (vm.CalibrationRows[0].Sensors, vm.CalibrationRows[0].Others, vm.CalibrationRows[0].Battery));
        Assert.NotEmpty(vm.CalibrationSummary);
        await vm.ResetCommand.ExecuteAsync(null);
        Assert.Empty(vm.CalibrationRows);
    }

    [Fact]
    public void Cancelled_calibration_changes_nothing_but_restores_brightness()
    {
        Feed(1, () => Samples.Plugged(brightness: 40));
        _engine.StartCalibration();
        Feed(5, () => Samples.OnBattery(30));
        Assert.Equal(0, _screen.Brightness);
        Assert.True(_screen.Held);
        _engine.CancelCalibration();
        Assert.Equal(40, _screen.Brightness);
        Assert.False(_screen.Held);
        Assert.Equal(ValueSource.Category, _engine.GetSettings().Profile.Board.Source);
    }

    [Fact]
    public void Plugging_in_early_brings_back_the_brightness_for_the_charger()
    {
        Feed(1, () => Samples.Plugged(brightness: 80));
        _engine.StartCalibration();
        Feed(5, () => Samples.OnBattery(30));
        Feed(1, () => Samples.Plugged(brightness: 80));
        Assert.Equal(CalibrationFailure.PluggedIn, _engine.GetLive().Calibration!.Failure);
        Assert.Equal(80, _screen.Brightness);
    }

    [Fact]
    public void Brightness_returns_even_after_the_computer_went_off_while_calibrating()
    {
        _store.SetSetting("screenBeforeCalibration", new DeviceState(65, Guid.Empty));
        using (NewEngine(Samples.Laptop, true)) Assert.Equal(65, _screen.Brightness);
        _screen.Brightness = 10;
        using (NewEngine(Samples.Laptop, true)) Assert.Equal(10, _screen.Brightness);
    }

    [Fact]
    public async Task Declined_approval_is_explained()
    {
        var vm = new DeviceViewModel(new Direct(_engine), new EnergyStarClient(new HttpClient()), new Prefs(), new Shell { Start = AdminResult.Declined }, _text);
        await vm.StartCalibrationCommand.ExecuteAsync(null);
        Assert.Equal(_text["Calibration_Declined"], vm.CalibrationText);
    }

    [Fact]
    public async Task Averages_cover_every_part_and_can_be_reset()
    {
        Feed(10, () => Samples.Plugged(cpu: 10));
        Feed(10, () => Samples.Plugged(cpu: 20));
        Feed(10, () => Samples.OnBattery(30, cpu: 90));
        var averages = _engine.GetLive().Averages;
        Assert.Equal(40, averages.Parts[PowerParts.Cpu], 9);
        Assert.Equal(5, averages.Parts["GTX 1650"], 9);
        Assert.Equal(30, averages.OnBatteryWatts!.Value, 9);
        Assert.InRange(averages.WallWatts!.Value, 30, 60);   // without the 90 W readings on battery

        Feed(1, () => Samples.Plugged(cpu: 40));
        var vm = new LiveViewModel(new Direct(_engine), _text);
        await vm.ResetAveragesCommand.ExecuteAsync(null);
        Assert.Equal(_text["Value_None"], vm.AverageWatts);
        Feed(2, () => Samples.Plugged(cpu: 40));
        await vm.RefreshAsync(Ct);
        Assert.Equal("40.0 W", vm.Parts[0].Average);
    }

    [Fact]
    public async Task On_battery_the_parts_stay_live_and_the_total_is_the_battery_sensor()
    {
        Feed(3, () => Samples.Plugged(charge: 20));
        Feed(3, () => Samples.OnBattery(33, cpu: 12));
        var vm = new LiveViewModel(new Direct(_engine), _text);
        await vm.RefreshAsync(Ct);
        Assert.False(vm.IsCounting);
        Assert.Equal("33.0 W", vm.Watts);
        Assert.Equal("33.0 W", vm.AverageWatts);
        Assert.Equal("12.0 W", vm.Parts[0].Watts);
        Assert.DoesNotContain(vm.Parts, p => p.Name == _text["Part_Loss"] || p.Name == _text["Part_Battery"]);
    }

    [Fact]
    public void All_sensors_are_read_on_battery_while_the_app_is_open()
    {
        Feed(1, () => Samples.OnBattery(30));
        Assert.False(_engine.IsWatched);
        _engine.GetLive();
        Assert.True(_engine.IsWatched);
        _time.Advance(TimeSpan.FromSeconds(6));
        Assert.False(_engine.IsWatched);
    }

    [Fact]
    public void Profiles_from_older_versions_get_the_usual_load_share()
    {
        var old = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Samples.Profile with { LoadShare = 1 }))!.AsObject();
        old.Remove("LoadShare");
        _store.SetSetting("profile", old);
        using var engine = NewEngine(Samples.Laptop, true);
        Assert.Equal(0.15, engine.GetSettings().Profile.LoadShare);
        Assert.Equal(6, engine.GetSettings().Profile.Board.Watts);
    }

    [Fact]
    public async Task Measured_screen_values_are_only_replaced_after_asking()
    {
        _engine.SetProfile(Samples.Profile with { DisplaySource = ValueSource.Calibrated });
        var shell = new Shell { Answer = false };
        var vm = new DeviceViewModel(new Direct(_engine), new EnergyStarClient(new HttpClient()), new Prefs(), shell, _text);
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.LookUpCommand.ExecuteAsync(null);
        Assert.Equal("LookupReplace_Title", shell.Asked);
        Assert.Equal(ValueSource.Calibrated, _engine.GetSettings().Profile.DisplaySource);
    }

    private AlertsViewModel NewAlerts(Prefs prefs, Alarms store, List<AlertRow> raised)
    {
        var vm = new AlertsViewModel(prefs, store, _text, _time);
        vm.Raised += (_, a) => raised.Add(a);
        return vm;
    }

    [Fact]
    public void Daily_cost_alert_comes_once_a_day_and_after_raising_the_limit()
    {
        var (prefs, store, raised) = (new Prefs(), new Alarms(), new List<AlertRow>());
        var alerts = NewAlerts(prefs, store, raised);
        Assert.Equal(20, prefs.Current.DailyLimit);
        Feed(2, () => Samples.Plugged());
        var live = _engine.GetLive();
        LiveStatus Costing(decimal amount) => live with { TodayCost = new("$", amount) };

        alerts.Check(live);
        Assert.True(alerts.NeedsPrice);
        alerts.Check(Costing(19.99m));
        Assert.Empty(raised);
        alerts.Check(Costing(20));
        alerts.Check(Costing(21));
        Assert.Contains("20.00 $", Assert.Single(raised).Body, StringComparison.Ordinal);
        Assert.Equal(1, alerts.Unread);

        alerts.ClearCommand.Execute(null);
        NewAlerts(prefs, store, raised).Check(Costing(22));   // the app was restarted
        Assert.Single(raised);

        alerts.DailyLimit = 30;
        alerts.LimitOn = true;
        alerts.SaveLimitCommand.Execute(null);
        alerts.Check(Costing(25));
        Assert.Single(raised);
        alerts.Check(Costing(30));
        Assert.Equal(2, raised.Count);

        _time.Advance(TimeSpan.FromDays(1));
        alerts.Check(Costing(31));
        Assert.Equal(3, raised.Count);

        alerts.Check(live with { TodayCost = new("₪", 31) });   // the user changed the sign
        Assert.Equal(3, raised.Count);
        Assert.Contains("31.00 ₪", alerts.Rows[0].Body, StringComparison.Ordinal);
        Assert.All(store.Saved.Alerts, a => Assert.Equal("₪", a.Currency));

        alerts.LimitOn = false;
        _time.Advance(TimeSpan.FromDays(1));
        alerts.Check(Costing(99));
        Assert.Equal(3, raised.Count);
    }

    [Fact]
    public void Bad_limits_are_refused()
    {
        var prefs = new Prefs();
        var alerts = NewAlerts(prefs, new Alarms(), []);
        foreach (var bad in new[] { double.NaN, 0, -1, double.PositiveInfinity })
        {
            alerts.DailyLimit = bad;
            alerts.SaveLimitCommand.Execute(null);
            Assert.Equal(_text["Limit_Bad"], alerts.LimitMessage);
        }
        Assert.Equal(20, prefs.Current.DailyLimit);
    }

    [Fact]
    public void Power_alert_comes_once_per_crossing_and_ignores_short_peaks()
    {
        var (prefs, store, raised) = (new Prefs(), new Alarms(), new List<AlertRow>());
        var alerts = NewAlerts(prefs, store, raised);
        Feed(2, () => Samples.Plugged());
        var live = _engine.GetLive() with { Counting = false };   // the battery sensor is the total
        void Use(double watts, int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                alerts.Check(live with { Sensors = Samples.OnBattery(watts) });
            }
        }

        Use(500, 30);
        Assert.Empty(raised);   // off until the user turns it on
        Assert.Equal("Now: 500.0 W", alerts.PowerNow);

        alerts.LoadCommand.Execute(null);
        (alerts.PowerLimitOn, alerts.PowerLimit) = (true, 80);
        alerts.SavePowerLimitCommand.Execute(null);
        Use(40, 20);
        Use(150, 2);
        Use(40, 20);
        Assert.Empty(raised);

        Use(90, 60);
        Assert.Equal(_text["Alert_Power_Title"], Assert.Single(raised).Title);
        Assert.Contains("80.0 W", raised[0].Body, StringComparison.Ordinal);
        Use(40, 30);
        Use(90, 30);
        Assert.Single(raised);   // not below the limit for a full minute

        Use(40, 80);
        Use(90, 30);
        Assert.Equal(2, raised.Count);

        alerts.PowerLimit = 85;
        alerts.SavePowerLimitCommand.Execute(null);
        Use(90, 30);
        Assert.Equal(3, raised.Count);   // a new limit starts again

        Assert.Equal(raised.AsEnumerable().Reverse(), NewAlerts(prefs, store, []).Rows);   // kept after a restart
        alerts.PowerLimitOn = false;
        Use(500, 30);
        Assert.Equal(3, raised.Count);
    }

    [Fact]
    public void Power_alert_uses_the_battery_sensor_and_waits_for_calibration()
    {
        var prefs = new Prefs();
        prefs.Save(prefs.Current with { PowerLimitOn = true, PowerLimit = 30 });
        var raised = new List<AlertRow>();
        var alerts = NewAlerts(prefs, new Alarms(), raised);
        Feed(2, () => Samples.OnBattery(33));
        var live = _engine.GetLive();
        void Check(LiveStatus status, int seconds)
        {
            for (var i = 0; i < seconds; i++) { _time.Advance(TimeSpan.FromSeconds(1)); alerts.Check(status); }
        }

        Check(live with { Calibration = new(CalibrationState.Measuring, default, 0.5, 100, default, 60) }, 30);
        Assert.Empty(raised);
        Check(live, 5);
        _time.Advance(TimeSpan.FromHours(1));   // asleep
        Check(live, 9);
        Assert.Empty(raised);
        Check(live, 10);
        Assert.Contains("33.0 W", Assert.Single(raised).Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_power_limits_are_refused()
    {
        var prefs = new Prefs();
        var alerts = NewAlerts(prefs, new Alarms(), []);
        foreach (var bad in new[] { double.NaN, 0, 0.9, -5, 10_001, double.PositiveInfinity })
        {
            alerts.PowerLimit = bad;
            alerts.SavePowerLimitCommand.Execute(null);
            Assert.Equal(_text["PowerLimit_Bad"], alerts.PowerLimitMessage);
        }
        Assert.Equal(100, prefs.Current.PowerLimit);
    }

    [Fact]
    public void Alerts_saved_by_older_versions_are_still_read()
    {
        const string old = """{"Alerts":[{"Time":"2026-12-20T12:00:00+02:00","Issue":null,"Cost":21,"Limit":20,"Currency":"$"}],"Unread":1,"LimitDay":"2026-12-20","LimitReached":20}""";
        var store = new Alarms();
        store.Save(System.Text.Json.JsonSerializer.Deserialize<AlertHistory>(old)!);
        Assert.Equal(_text["Alert_Limit_Title"], Assert.Single(NewAlerts(new Prefs(), store, []).Rows).Title);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<AppPreferences>("""{"DailyLimit":25}""")!.PowerLimitOn);
    }

    [Fact]
    public void Sensor_problems_reach_the_alert_center_once_a_day()
    {
        var (store, raised) = (new Alarms(), new List<AlertRow>());
        Feed(2, () => Samples.Plugged());
        var broken = _engine.GetLive() with { Issues = [SensorIssue.BatteryDisabled] };
        var alerts = NewAlerts(new Prefs(), store, raised);
        alerts.Check(broken);
        alerts.Check(broken);
        NewAlerts(new Prefs(), store, raised).Check(broken);
        Assert.Equal(_text["Issue_BatteryDisabled_Title"], Assert.Single(raised).Title);
        alerts.LoadCommand.Execute(null);
        Assert.Equal(0, store.Saved.Unread);
    }

    [Fact]
    public async Task Live_screen_shows_cost_power_and_missing_price()
    {
        Feed(3, () => Samples.Plugged());
        var vm = new LiveViewModel(new Direct(_engine), _text);
        await vm.RefreshAsync(Ct);
        Assert.Equal(LoadState.Ready, vm.State);
        Assert.True(vm.NeedsPrice);
        _engine.SetPrice(new Price(2, "EGP"));
        await vm.RefreshAsync(Ct);
        Assert.False(vm.NeedsPrice);
        Assert.EndsWith("EGP", vm.TodayCost, StringComparison.Ordinal);
        Assert.Contains(vm.Parts, p => p.Name == "GTX 1650" && p.Source == "Sensor");
        Assert.Equal(100, vm.Parts.Sum(p => p.Share), 6);
    }

    [Fact]
    public async Task Screens_say_when_the_service_is_not_running()
    {
        var down = new Direct(null);
        var live = new LiveViewModel(down, _text);
        await live.RefreshAsync(Ct);
        Assert.Equal(LoadState.Error, live.State);

        var reports = new ReportsViewModel(down, new Shell(), _text, _time);
        await reports.LoadCommand.ExecuteAsync(null);
        Assert.Equal(LoadState.Error, reports.State);
        Assert.False(reports.ExportPdfCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reports_load_and_export()
    {
        Feed(100, () => Samples.Plugged());
        var shell = new Shell();
        var vm = new ReportsViewModel(new Direct(_engine), shell, _text, _time);
        await vm.SelectRangeCommand.ExecuteAsync("Month");
        Assert.Single(vm.Lines);
        await vm.ExportExcelCommand.ExecuteAsync(null);
        Assert.EndsWith(".xlsx", shell.Saved, StringComparison.Ordinal);

        vm.To = vm.From.AddDays(-1);
        Assert.Equal(_text["Report_BadRange"], vm.Message);
        Assert.False(vm.CanExport);
    }

    [Fact]
    public async Task Records_are_deleted_only_after_a_yes()
    {
        _engine.SetPrice(new Price(2, "₪"));
        Feed(100, () => Samples.Plugged());
        _engine.Flush();
        _time.Advance(TimeSpan.FromDays(1));
        Feed(100, () => Samples.Plugged());
        var month = _engine.GetLive().MonthKwh;

        var no = new ReportsViewModel(new Direct(_engine), new Shell { Answer = false }, _text, _time);
        await no.DeleteAllCommand.ExecuteAsync(null);
        Assert.Equal(month, _engine.GetLive().MonthKwh, 12);

        // Only today, together with what is not saved yet. Yesterday and the price stay.
        var shell = new Shell();
        var vm = new ReportsViewModel(new Direct(_engine), shell, _text, _time);
        Assert.False(vm.DeleteShownCommand.CanExecute(null));
        await vm.SelectRangeCommand.ExecuteAsync("Today");
        await vm.DeleteShownCommand.ExecuteAsync(null);
        Assert.Equal("Delete_ShownBody", shell.Asked);
        Assert.True(vm.IsEmpty);
        Assert.Equal(_text["Delete_Done"], vm.Message);
        var live = _engine.GetLive();
        Assert.Equal(0, live.TodayKwh);
        Assert.Equal(new Money("₪", 0), live.TodayCost);
        Assert.InRange(live.MonthKwh, month * 0.4, month * 0.6);

        await vm.DeleteAllCommand.ExecuteAsync(null);
        Assert.Equal(0, _engine.GetLive().MonthKwh);
        Assert.Equal(new Price(2, "₪"), _store.CurrentPrice);
        Feed(10, () => Samples.Plugged());
        Assert.True(_engine.GetLive().TodayKwh > 0);
    }

    [Fact]
    public void Usage_counts_for_the_user_at_the_screen()
    {
        _engine.SetPrice(new Price(2, "₪"));
        Feed(100, () => Samples.Plugged());
        var mine = _engine.GetLive().TodayKwh;
        _users.Current = Samples.Other;
        Feed(50, () => Samples.Plugged());
        Assert.Equal(mine, _engine.GetLive().TodayKwh, 12);
        Assert.InRange(_engine.GetLive(Samples.Other).TodayKwh, mine * 0.4, mine * 0.6);
        Assert.Equal("MSI", _engine.GetLive(Samples.Other).Profile);

        // At the sign-in screen, and after a restart there, the last user goes on.
        _users.Current = null;
        Feed(50, () => Samples.Plugged());
        _engine.Flush();
        using var restarted = NewEngine(Samples.Laptop, true);
        for (var i = 0; i < 3; i++) { _time.Advance(TimeSpan.FromSeconds(1)); restarted.Add(Samples.Plugged() with { Time = _time.GetUtcNow() }, true); }
        Assert.Equal(mine, restarted.GetLive().TodayKwh, 12);
        Assert.InRange(restarted.GetLive(Samples.Other).TodayKwh, mine * 0.9, mine * 1.1);
    }

    [Fact]
    public void Old_records_go_to_the_user_at_the_screen_not_to_one_in_the_background()
    {
        _store.Add(UsageStore.Unassigned, [new EnergySlice(Samples.Noon, 900, 1000, 0, 0, 0)]);
        Assert.Throws<ServiceException>(() => _engine.GetLive(Samples.Other));
        Assert.Equal(0, _engine.GetReport(Samples.Other, new ReportRequest(new DateOnly(2026, 12, 25), new DateOnly(2026, 12, 27), ReportGrouping.Day)).Total.TotalKwh);
        Feed(1, () => Samples.Plugged());
        Assert.Equal(1, _engine.GetLive().TodayKwh, 9);
        Assert.Equal(0, _engine.GetLive(Samples.Other).TodayKwh);
    }

    [Fact]
    public void Another_profile_needs_approval_and_lasts_until_signing_out()
    {
        Feed(100, () => Samples.Plugged());
        var mine = _engine.GetLive().TodayKwh;
        _users.Current = Samples.Other;
        Assert.Equal(PipeProtocol.NeedsAdministrator, Assert.Throws<ServiceException>(() => _engine.ChooseAccount(Samples.Other, Samples.User.Sid, () => false)).Message);
        Assert.Throws<ServiceException>(() => _engine.ChooseAccount(Samples.Other, "S-1-5-21-9", () => true));
        Assert.Equal(0, _engine.GetLive(Samples.Other).TodayKwh);

        _engine.ChooseAccount(Samples.Other, Samples.User.Sid, () => true);
        Feed(100, () => Samples.Plugged());
        Assert.Equal("mosta", _engine.GetLive(Samples.Other).Profile);
        Assert.InRange(_engine.GetLive(Samples.Other).TodayKwh, mine * 1.9, mine * 2.1);
        Assert.Equal(_engine.GetLive().TodayKwh, _engine.GetLive(Samples.Other).TodayKwh, 12);
        var accounts = _engine.GetAccounts(Samples.Other);
        Assert.Equal((Samples.Other.Sid, Samples.User.Sid), (accounts.SignedIn, accounts.Chosen));
        Assert.Equal(["MSI", "mosta"], accounts.All.Select(a => a.Name));

        // An update restarts the service, but the user is still signed in.
        _engine.Flush();
        using (var restarted = NewEngine(Samples.Laptop, true))
        {
            restarted.Add(Samples.Plugged(), true);
            Assert.Equal("mosta", restarted.GetLive(Samples.Other).Profile);
        }

        var next = Samples.Other with { LogonTime = 300 };
        Assert.Equal("MSI", _engine.GetLive(next).Profile);
        Assert.Equal(0, _engine.GetLive(next).TodayKwh);
        _engine.ChooseAccount(Samples.Other, Samples.Other.Sid, () => false);
        Assert.Equal("MSI", _engine.GetLive(Samples.Other).Profile);
    }

    [Fact]
    public void Deleting_leaves_other_profiles_alone()
    {
        Feed(10, () => Samples.Plugged());
        _users.Current = Samples.Other;
        Feed(10, () => Samples.Plugged());
        var mine = _engine.GetLive().TodayKwh;
        Assert.Throws<ServiceException>(() => _engine.DeleteRecords(Samples.Other, DeleteRequest.Everything(Samples.User.Sid)));
        _engine.DeleteRecords(Samples.Other, DeleteRequest.Everything(Samples.Other.Sid));
        Assert.Equal(0, _engine.GetLive(Samples.Other).TodayKwh);
        Assert.Equal(mine, _engine.GetLive().TodayKwh, 12);
    }

    [Fact]
    public async Task Profile_is_chosen_in_settings()
    {
        SettingsViewModel New(Shell shell) => new(new Direct(_engine), new Prefs(), shell, _text, new UpdateChecker(new HttpClient(), "", new Version(1, 0, 0)));
        Feed(1, () => Samples.Plugged());
        var shell = new Shell { Start = AdminResult.Declined };
        var vm = New(shell);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(["mosta (signed in)", "MSI"], vm.Accounts);
        Assert.Equal((0, "Usage is counted for mosta."), (vm.AccountIndex, vm.AccountMessage));
        await vm.ChooseAccountCommand.ExecuteAsync(null);
        Assert.Equal("", shell.Chosen);   // already theirs

        vm.AccountIndex = 1;
        await vm.ChooseAccountCommand.ExecuteAsync(null);
        Assert.Equal(Samples.Other.Sid, shell.Chosen);
        Assert.Equal((0, _text["Account_Declined"]), (vm.AccountIndex, vm.AccountMessage));

        _engine.ChooseAccount(Samples.User, Samples.Other.Sid, () => true);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal((1, "Usage is counted for MSI until you sign out of Windows."), (vm.AccountIndex, vm.AccountMessage));
        vm.AccountIndex = 0;   // back to their own, without approval
        await vm.ChooseAccountCommand.ExecuteAsync(null);
        Assert.Equal("mosta", _engine.GetLive().Profile);
    }

    [Fact]
    public void This_computers_users_are_found()
    {
        var sessions = new UserSessions();
        Assert.All(sessions.All(), a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        // Build servers may run without anyone signed in.
        if (sessions.Active() is not { } user) return;
        Assert.StartsWith("S-1-", user.Sid, StringComparison.Ordinal);
        Assert.True(user.LogonTime > 0);
        Assert.Contains(sessions.All(), a => a.Id == user.Sid && string.Equals(a.Name, user.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Bad_delete_requests_are_refused()
    {
        Assert.True(Validation.IsValid(DeleteRequest.Everything("S")));
        Assert.False(Validation.IsValid(new DeleteRequest("S", default, default)));
        Assert.False(Validation.IsValid(new DeleteRequest("S", new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 1))));
    }

    [Fact]
    public async Task Edited_values_are_marked_as_manual_and_bad_ones_refused()
    {
        var vm = new DeviceViewModel(new Direct(_engine), new EnergyStarClient(new HttpClient()), new Prefs(), new Shell(), _text);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("MSI GF63 Thin 10SC", vm.Name);
        vm.BoardWatts = 12;
        await vm.SaveCommand.ExecuteAsync(null);
        var profile = _engine.GetSettings().Profile;
        Assert.Equal(new EstimatedPart(12, ValueSource.Manual), profile.Board);
        Assert.Equal(ValueSource.Category, profile.DisplaySource);

        vm.BoardWatts = double.NaN;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(_text["Device_BadValues"], vm.Message);
        Assert.Equal(12, _engine.GetSettings().Profile.Board.Watts);
    }

    [Fact]
    public async Task Price_is_checked_and_saved()
    {
        var vm = new SettingsViewModel(new Direct(_engine), new Prefs(), new Shell(), _text, new UpdateChecker(new HttpClient(), "", new Version(1, 0, 0)));
        Assert.Contains("Mostafa Qaddora", vm.Developer, StringComparison.Ordinal);
        Assert.Null(vm.ProjectPage);
        await vm.SavePriceCommand.ExecuteAsync(null);
        Assert.Equal(_text["Price_Bad"], vm.PriceMessage);
        (vm.PricePerKwh, vm.Currency) = (2.35, " EGP ");
        await vm.SavePriceCommand.ExecuteAsync(null);
        Assert.Equal(new Price(2.35m, "EGP"), _store.CurrentPrice);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _store.Dispose();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" }) File.Delete(f);
    }

    private sealed class Direct(PowerEngine? engine) : IPowerService
    {
        private Task<T> Get<T>(Func<PowerEngine, T> f) => engine is null ? Task.FromException<T>(new ServiceException("Unavailable")) : Task.FromResult(f(engine));
        private Task<bool> Do(Action<PowerEngine> f) => Get(e => { f(e); return true; });
        public Task<LiveStatus> GetLiveAsync(CancellationToken ct) => Get(e => e.GetLive());
        public Task<DeviceSettings> GetSettingsAsync(CancellationToken ct) => Get(e => e.GetSettings());
        public Task<UsageReport> GetReportAsync(ReportRequest request, CancellationToken ct) => Get(e => e.GetReport(Samples.User, request));
        public Task DeleteRecordsAsync(DeleteRequest request, CancellationToken ct) => Do(e => e.DeleteRecords(Samples.User, request));
        public Task<UserAccounts> GetAccountsAsync(CancellationToken ct) => Get(e => e.GetAccounts(Samples.User));
        public Task ChooseAccountAsync(string profileId, CancellationToken ct) => Do(e => e.ChooseAccount(Samples.User, profileId, () => false));
        public Task SetPriceAsync(Price price, CancellationToken ct) => Do(e => e.SetPrice(price));
        public Task SetProfileAsync(DeviceProfile profile, CancellationToken ct) => Do(e => e.SetProfile(profile));
        public Task ResetProfileAsync(CancellationToken ct) => Do(e => e.ResetProfile());
        public Task StartCalibrationAsync(CancellationToken ct) => Do(e => e.StartCalibration());
        public Task CancelCalibrationAsync(CancellationToken ct) => Do(e => e.CancelCalibration());
        public Task ResetAveragesAsync(CancellationToken ct) => Do(e => e.ResetAverages());
    }

    private sealed class Users : IUserSessions
    {
        public SignedInUser? Current { get; set; } = Samples.User;
        public SignedInUser? Active() => Current;
        public SignedInUser? InSession(uint session) => Current;
        public IReadOnlyList<UserAccount> All() => [Samples.Account, new(Samples.Other.Sid, Samples.Other.Name)];
    }

    private sealed class FakeScreen : IDeviceControl
    {
        public int Brightness { get; set; }
        public bool Held { get; private set; }
        public bool FullPerformance { get; private set; }
        public DeviceState Read() => new(Brightness, Guid.Empty);
        public void Hold() => Held = true;
        public void UseFullPerformance() => (FullPerformance, Brightness) = (true, 100);   // as Windows does with the one saved in the plan
        public void SetBrightness(int percent) => Brightness = percent;
        public void Release(DeviceState before) { Held = FullPerformance = false; Brightness = before.Brightness ?? Brightness; }
    }

    private sealed class Alarms : IAlertStore
    {
        public AlertHistory Saved { get; private set; } = AlertHistory.Empty;
        public AlertHistory Load() => Saved;
        public void Save(AlertHistory history) => Saved = history;
    }

    private sealed class Prefs : IPreferences
    {
        public AppPreferences Current { get; private set; } = new();
        public void Save(AppPreferences preferences) => Current = preferences;
    }

    private sealed class Shell : IAppShell
    {
        public string Saved { get; private set; } = "";
        public bool StartsWithWindows { get; set; }
        public Task<bool> SaveReportAsync(string suggestedName, IReportExporter exporter, UsageReport report) { Saved = suggestedName; return Task.FromResult(true); }
        public AdminResult Start { get; init; }
        public string Chosen { get; private set; } = "";
        public Task<AdminResult> ChooseAccountAsync(string profileId) { Chosen = profileId; return Task.FromResult(Start); }
        public Task<AdminResult> StartCalibrationAsync() => Task.FromResult(Start);
        public Task<bool> ConfirmAsync(string titleKey, string bodyKey, string actionKey) { Asked = titleKey; return Task.FromResult(Answer); }
        public Task<bool> ConfirmDeleteAsync(string bodyKey, params object[] values) => ConfirmAsync(bodyKey, "", "");
        public bool Answer { get; init; } = true;
        public string Asked { get; private set; } = "";
        public void ApplyTheme(string theme) { }
        public void ApplyWidget() { }
        public void Restart() { }
    }
}
