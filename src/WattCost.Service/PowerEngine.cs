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
    /// <summary>A user counts for another profile. Ends with the sign-in it was made in, because the next one has another time.</summary>
    internal sealed record Choice(string Sid, long LogonTime, string ProfileSid);

    /// <summary>Whose usage is counted while nobody is signed in, for example right after a restart.</summary>
    internal sealed record LastProfile(long Id);

    private const string ChoicesKey = "profileChoices";
    private const string LastKey = "lastProfile";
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
    private readonly IUserSessions _users;
    private readonly Lock _gate = new();
    private readonly List<(long Profile, EnergySlice Slice)> _pending = [];
    private readonly Dictionary<string, StoredProfile> _profiles = [];
    private readonly Dictionary<long, (ReportRow Today, ReportRow Month)> _totals = [];
    private readonly List<Choice> _choices;
    private long _counting;
    private bool _adopted;

    private DeviceProfile _profile;
    private SensorSnapshot? _last;
    private PowerBreakdown? _power;
    private CalibrationRun? _calibration;
    private DeviceState? _before;
    private int? _pluggedInBrightness;
    private SensorIssue? _batteryIssue;
    private long? _lastAsked;
    private int _readsWithoutCpu;

    public PowerEngine(UsageStore store, DeviceInfo device, TimeProvider time, IDeviceControl control, Action<bool> setLoad, Func<SensorIssue> findBatteryIssue, bool cpuDriverInstalled, IUserSessions users)
    {
        (_store, _device, _time, _control, _setLoad, _findBatteryIssue, CpuDriverInstalled, _users) = (store, device, time, control, setLoad, findBatteryIssue, cpuDriverInstalled, users);
        _choices = store.GetSetting<List<Choice>>(ChoicesKey) ?? [];
        _counting = store.GetSetting<LastProfile>(LastKey)?.Id ?? UsageStore.Unassigned;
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
            FollowUser();
            _last = s;
            _power = PowerModel.Calculate(s, _profile);
            if (full) _readsWithoutCpu = s.CpuPackageWatts is null ? _readsWithoutCpu + 1 : 0;
            if (_device.IsLaptop && !s.Battery.Present) _batteryIssue ??= _findBatteryIssue();
            else _batteryIssue = null;

            if (_meter.Add(s, _power) is { } slice) _pending.Add((_counting, slice));
            if (full) _averages.Add(s, _power);
            Calibrate(s);
        }
    }

    // From here on, usage belongs to whoever is at the screen now, or to the profile they chose.
    private void FollowUser()
    {
        if (_users.Active() is not { } user) return;
        var id = ProfileOf(user).Id;
        if (!_adopted)
        {
            Flush();
            _store.AdoptUnassigned(id);
            _adopted = true;
        }
        if (id == _counting) return;
        _counting = id;
        _store.SetSetting(LastKey, new LastProfile(id));
    }

    private StoredProfile ProfileOf(SignedInUser user) =>
        _choices.Find(c => c.Sid == user.Sid && c.LogonTime == user.LogonTime) is { } choice && FindProfile(choice.ProfileSid) is { } chosen
            ? chosen : FindProfile(user.Sid) ?? (_profiles[user.Sid] = _store.GetProfile(user.Sid, user.Name));

    private StoredProfile? FindProfile(string sid)
    {
        if (_profiles.TryGetValue(sid, out var known)) return known;
        foreach (var p in _store.Profiles()) _profiles[p.Sid] = p;
        return _profiles.GetValueOrDefault(sid);
    }

    public UserAccounts GetAccounts(SignedInUser user)
    {
        lock (_gate)
        {
            var chosen = ProfileOf(user).Sid;
            // Records of an account that was deleted from Windows stay reachable.
            return new UserAccounts(user.Sid, chosen, [.. _users.All().Concat(_store.Profiles().Select(p => new UserAccount(p.Sid, p.Name)))
                .DistinctBy(a => a.Id).OrderByDescending(a => a.Id == user.Sid).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)]);
        }
    }

    /// <summary>Shows another profile to this user and counts for it, until they sign out or go back to their own.</summary>
    public void ChooseAccount(SignedInUser user, string profileSid, Func<bool> isAdministrator)
    {
        lock (_gate)
        {
            var account = GetAccounts(user).All.FirstOrDefault(a => a.Id == profileSid) ?? throw new ServiceException("BadRequest");
            if (profileSid != user.Sid && !isAdministrator()) throw new ServiceException(PipeProtocol.NeedsAdministrator);
            _choices.RemoveAll(c => c.Sid == user.Sid);
            if (profileSid != user.Sid)
            {
                _profiles[account.Id] = _store.GetProfile(account.Id, account.Name);
                _choices.Add(new Choice(user.Sid, user.LogonTime, profileSid));
            }
            _store.SetSetting(ChoicesKey, _choices);
            FollowUser();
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
            foreach (var profile in _pending.GroupBy(p => p.Profile)) _store.Add(profile.Key, [.. profile.Select(p => p.Slice)]);
            _pending.Clear();
            _totals.Clear();
        }
    }

    private (ReportRow Today, ReportRow Month) SavedTotals(StoredProfile profile)
    {
        if (_totals.TryGetValue(profile.Id, out var totals)) return totals;
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        return _totals[profile.Id] = (Report(profile, new ReportRequest(today, today, ReportGrouping.Day)).Total,
            Report(profile, new ReportRequest(new DateOnly(today.Year, today.Month, 1), today, ReportGrouping.Month)).Total);
    }

    public LiveStatus GetLive(SignedInUser user)
    {
        lock (_gate)
        {
            _lastAsked = _time.GetTimestamp();
            if (_last is not { } s || _power is not { } p) throw new ServiceException("Starting");
            var profile = ProfileOf(user);
            var (today, month) = SavedTotals(profile);
            var pending = _pending.Where(x => x.Profile == profile.Id).Sum(x => x.Slice.WallWh) / 1000;
            return new LiveStatus(s, p, s.Battery.AcOnline, today.TotalKwh + pending, WithPending(today.Cost, pending),
                month.TotalKwh + pending, WithPending(month.Cost, pending), Issues(s), _calibration?.Status, _averages.Current, profile.Name);
        }
    }

    private Money? WithPending(Money? cost, double pendingKwh) => _store.CurrentPrice is { } price
        ? new Money(price.Currency, (cost?.Amount ?? 0) + (decimal)pendingKwh * price.PerKwh) : null;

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

    public UsageReport GetReport(SignedInUser user, ReportRequest request)
    {
        lock (_gate)
        {
            Flush();
            return Report(ProfileOf(user), request);
        }
    }

    private UsageReport Report(StoredProfile profile, ReportRequest r)
    {
        TimeZoneInfo.ClearCachedData();
        var (from, to) = UsageReport.UtcRange(r.From, r.To, TimeZoneInfo.Local);
        return UsageReport.Build(_device.DisplayName, new UserAccount(profile.Sid, profile.Name), r.From, r.To, r.Grouping, _store.Read(profile.Id, from, to), TimeZoneInfo.Local);
    }

    public void DeleteRecords(SignedInUser user, DeleteRequest request)
    {
        lock (_gate)
        {
            var profile = ProfileOf(user);
            if (request.ProfileId != profile.Sid) throw new ServiceException("BadRequest");
            // Usage not saved yet belongs to the records too.
            Flush();
            TimeZoneInfo.ClearCachedData();
            var (from, to) = UsageReport.UtcRange(request.From, request.To, TimeZoneInfo.Local);
            _store.Delete(profile.Id, from, to);
            _totals.Clear();
        }
    }

    public void SetPrice(Price price)
    {
        lock (_gate)
        {
            // Energy used so far belongs to the old price.
            Flush();
            _store.SetPrice(price, _time.GetUtcNow());
            _totals.Clear();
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
