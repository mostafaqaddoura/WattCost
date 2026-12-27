using WattCost.Core.Calibration;
using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;
using WattCost.Core.Sensing;
using WattCost.Core.Storage;
using WattCost.Service.Sensors;

namespace WattCost.Service;

/// <summary>Holds the current state: turns each reading into power and energy, and answers the app's requests. Thread-safe.</summary>
internal sealed class PowerEngine : IDisposable
{
    private const string ProfileKey = "profile";
    private const string ReportKey = "lastCalibration";
    private const string BeforeKey = "screenBeforeCalibration";
    private const int CpuGraceReads = 10;
    private static readonly TimeSpan WatchedFor = TimeSpan.FromSeconds(5);

    private readonly UsageStore _store;
    private readonly DeviceInfo _device;
    private readonly TimeProvider _time;
    private readonly EnergyMeter _meter;
    private readonly AverageTracker _averages;
    private readonly IDeviceControl _control;
    private readonly Action<bool> _setLoad;
    private readonly Func<SensorIssue> _findBatteryIssue;
    private readonly Lock _gate = new();
    private readonly List<EnergySlice> _pending = [];

    private DeviceProfile _profile;
    private SensorSnapshot? _last;
    private PowerBreakdown? _power;
    private CalibrationRun? _calibration;
    private DeviceState? _before;
    private int? _pluggedInBrightness;
    private SensorIssue? _batteryIssue;
    private long? _lastAsked;
    private int _readsWithoutCpu;
    private ReportRow? _today, _month;

    public PowerEngine(UsageStore store, DeviceInfo device, TimeProvider time, IDeviceControl control, Action<bool> setLoad, Func<SensorIssue> findBatteryIssue, bool cpuDriverInstalled)
    {
        (_store, _device, _time, _control, _setLoad, _findBatteryIssue, CpuDriverInstalled) = (store, device, time, control, setLoad, findBatteryIssue, cpuDriverInstalled);
        _meter = new EnergyMeter(time);
        _averages = new AverageTracker(time.GetUtcNow());
        _profile = store.GetSetting<DeviceProfile>(ProfileKey) is { } saved && Validation.IsValid(saved) ? saved : Estimates.ForCategory(device);
        // The computer went off in the middle of a calibration.
        _before = store.GetSetting<DeviceState>(BeforeKey);
        ReleaseDevice();
    }

    private bool CpuDriverInstalled { get; }

    /// <summary>The app is showing live values, or a calibration needs them.</summary>
    public bool IsWatched { get { lock (_gate) return _calibration?.Status.IsRunning == true || (_lastAsked is { } asked && _time.GetElapsedTime(asked) < WatchedFor); } }

    public void Add(SensorSnapshot s, bool full)
    {
        lock (_gate)
        {
            _last = s;
            _power = PowerModel.Calculate(s, _profile);
            if (full) _readsWithoutCpu = s.CpuPackageWatts is null ? _readsWithoutCpu + 1 : 0;
            if (_device.IsLaptop && !s.Battery.Present) _batteryIssue ??= _findBatteryIssue();
            else _batteryIssue = null;

            if (_meter.Add(s, _power) is { } slice) _pending.Add(slice);
            if (full) _averages.Add(s, _power);
            Calibrate(s);
        }
    }

    private void Calibrate(SensorSnapshot s)
    {
        if (_calibration is not { Status.IsRunning: true } run) return;
        run.Add(s);
        if (run.Status.IsRunning)
        {
            if (run.State != CalibrationState.WaitingForUnplug) HoldDevice();
            return;
        }
        if (run.Result is { } result)
        {
            SaveProfile(CalibrationRun.Apply(_profile, result));
            _store.SetSetting(ReportKey, new CalibrationReport(_time.GetUtcNow(), result.Steps));
        }
        ReleaseDevice();
    }

    public void Flush()
    {
        lock (_gate)
        {
            _store.Add(_pending);
            _pending.Clear();
            var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
            _today = Report(new ReportRequest(today, today, ReportGrouping.Day)).Total;
            _month = Report(new ReportRequest(new DateOnly(today.Year, today.Month, 1), today, ReportGrouping.Month)).Total;
        }
    }

    public LiveStatus GetLive()
    {
        lock (_gate)
        {
            _lastAsked = _time.GetTimestamp();
            if (_last is not { } s || _power is not { } p) throw new ServiceException("Starting");
            if (_today is null) Flush();
            return new LiveStatus(s, p, s.Battery.AcOnline, _today!.TotalKwh + PendingKwh, WithPending(_today.Cost),
                _month!.TotalKwh + PendingKwh, WithPending(_month.Cost), Issues(s), _calibration?.Status, _averages.Current);
        }
    }

    private double PendingKwh => _pending.Sum(x => x.WallWh) / 1000;

    private Money? WithPending(Money? cost) => _store.CurrentPrice is { } price
        ? new Money(price.Currency, (cost?.Amount ?? 0) + (decimal)PendingKwh * price.PerKwh) : null;

    private List<SensorIssue> Issues(SensorSnapshot s)
    {
        var issues = new List<SensorIssue>();
        if (_batteryIssue is { } b) issues.Add(b);
        // Only matters while charging or discharging: an idle battery correctly reports a rate of zero.
        else if (s.Battery is { Present: true, ChargeWatts: null, DischargeWatts: null }) issues.Add(SensorIssue.BatteryNoRate);
        if (!CpuDriverInstalled) issues.Add(SensorIssue.CpuDriverMissing);
        else if (_readsWithoutCpu > CpuGraceReads) issues.Add(SensorIssue.CpuNoReading);
        return issues;
    }

    public DeviceSettings GetSettings() { lock (_gate) return new DeviceSettings(_device, _profile, _store.CurrentPrice, _store.GetSetting<CalibrationReport>(ReportKey)); }

    public UsageReport GetReport(ReportRequest request)
    {
        lock (_gate)
        {
            _store.Add(_pending);
            _pending.Clear();
            _today = null;
            return Report(request);
        }
    }

    private UsageReport Report(ReportRequest r)
    {
        TimeZoneInfo.ClearCachedData();
        var (from, to) = UsageReport.UtcRange(r.From, r.To, TimeZoneInfo.Local);
        return UsageReport.Build(_device.DisplayName, r.From, r.To, r.Grouping, _store.Read(from, to), TimeZoneInfo.Local);
    }

    public void DeleteRecords(DeleteRequest request)
    {
        lock (_gate)
        {
            // Usage not saved yet belongs to the records too.
            Flush();
            TimeZoneInfo.ClearCachedData();
            var (from, to) = UsageReport.UtcRange(request.From, request.To, TimeZoneInfo.Local);
            _store.Delete(from, to);
            Flush();
        }
    }

    public void SetPrice(Price price)
    {
        lock (_gate)
        {
            // Energy used so far belongs to the old price.
            Flush();
            _store.SetPrice(price, _time.GetUtcNow());
            Flush();
        }
    }

    public void ResetAverages() { lock (_gate) _averages.Reset(_time.GetUtcNow()); }

    public void SetProfile(DeviceProfile profile) { lock (_gate) SaveProfile(profile with { IsLaptop = _device.IsLaptop }); }

    public void ResetProfile()
    {
        lock (_gate)
        {
            SaveProfile(Estimates.ForCategory(_device));
            _store.RemoveSetting(ReportKey);
        }
    }

    public void StartCalibration()
    {
        lock (_gate)
        {
            if (!_device.IsLaptop) throw new ServiceException("NotLaptop");
            if (_calibration?.Status.IsRunning == true) return;
            _pluggedInBrightness = _last is { Battery.AcOnline: true } ? _last.BrightnessPercent : null;
            _calibration = new CalibrationRun(SetBrightness, _last?.BrightnessPercent is not null, SetLoad);
        }
    }

    public void CancelCalibration()
    {
        lock (_gate)
        {
            if (_calibration?.Status.IsRunning != true) return;
            _calibration.Cancel();
            ReleaseDevice();
        }
    }

    // The app adds the graphics load, because a service often can't reach the graphics card.
    private void SetLoad(CalibrationLoad load)
    {
        // At full performance from the first step, so every average is taken under the same conditions.
        if (_calibration?.Status.IsRunning == true) { HoldDevice(); _control.UseFullPerformance(); }
        _setLoad(load != CalibrationLoad.None);
    }

    private void SetBrightness(int percent)
    {
        HoldDevice();
        _control.SetBrightness(percent);
    }

    private void HoldDevice()
    {
        if (_before is not null) return;
        // Saved first, so it can be put back whatever happens next.
        _before = _control.Read();
        _store.SetSetting(BeforeKey, _before);
        _control.Hold();
    }

    private void ReleaseDevice()
    {
        if (_before is not { } before) return;
        // Windows keeps a separate brightness for the charger, so plugging in early must not bring back the one for battery.
        _control.Release(_last is { Battery.AcOnline: true } && _pluggedInBrightness is { } level ? before with { Brightness = level } : before);
        _before = null;
        _store.RemoveSetting(BeforeKey);
    }

    private void SaveProfile(DeviceProfile profile)
    {
        _profile = profile;
        _store.SetSetting(ProfileKey, profile);
    }

    public void Dispose()
    {
        CancelCalibration();
        Flush();
    }
}
