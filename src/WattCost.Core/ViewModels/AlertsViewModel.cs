using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Ipc;

namespace WattCost.Core.ViewModels;

/// <summary>Something the user was told about. Holds values rather than text, so it follows a change of language.</summary>
/// <param name="Issue">Set for a sensor problem. Otherwise the day's cost or the power passed its limit.</param>
/// <param name="Watts">Set when the power passed its limit. Missing in lists saved by older versions.</param>
public sealed record Alert(DateTimeOffset Time, SensorIssue? Issue, decimal Cost, decimal Limit, string Currency, double? Watts = null, double WattLimit = 0);

/// <param name="LimitDay">The last day with a cost alert, kept apart so that clearing the list does not repeat it.</param>
public sealed record AlertHistory(IReadOnlyList<Alert> Alerts, int Unread, DateOnly? LimitDay, decimal LimitReached)
{
    public static AlertHistory Empty { get; } = new([], 0, null, 0);
}

public interface IAlertStore
{
    AlertHistory Load();
    void Save(AlertHistory history);
}

public sealed record AlertRow(string Title, string Body, string Time);

/// <summary>The alert center: watches the day's cost, the power and the sensors, and keeps what it reported.</summary>
public sealed partial class AlertsViewModel : ObservableObject
{
    private const int MaxAlerts = 100;
    private readonly IPreferences _preferences;
    private readonly IAlertStore _store;
    private readonly IText _text;
    private readonly TimeProvider _time;
    private readonly HashSet<SensorIssue> _open = [];
    private readonly PowerWatch _power;
    private AlertHistory _history;
    private bool _loading;

    public AlertsViewModel(IPreferences preferences, IAlertStore store, IText text, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(store);
        (_preferences, _store, _text, _time) = (preferences, store, text, time);
        _power = new PowerWatch(time);
        _history = store.Load();
        Unread = _history.Unread;
        foreach (var alert in _history.Alerts) Rows.Add(Row(alert));
    }

    /// <summary>A new alert, to be shown as a Windows notification.</summary>
    public event EventHandler<AlertRow>? Raised;

    /// <summary>Newest first.</summary>
    public ObservableCollection<AlertRow> Rows { get; } = [];

    [ObservableProperty] public partial int Unread { get; private set; }
    [ObservableProperty] public partial bool LimitOn { get; set; }
    [ObservableProperty] public partial double DailyLimit { get; set; }
    [ObservableProperty] public partial string LimitMessage { get; private set; } = "";
    [ObservableProperty] public partial bool PowerLimitOn { get; set; }
    [ObservableProperty] public partial double PowerLimit { get; set; }
    [ObservableProperty] public partial string PowerLimitMessage { get; private set; } = "";
    /// <summary>What the device uses now, as a help in choosing the limit.</summary>
    [ObservableProperty] public partial string PowerNow { get; private set; } = "";
    [ObservableProperty] public partial string Currency { get; private set; } = "";
    [ObservableProperty] public partial bool NeedsPrice { get; private set; }

    [RelayCommand]
    private void Load()
    {
        _loading = true;
        (LimitOn, DailyLimit, LimitMessage) = (_preferences.Current.DailyLimitOn, (double)_preferences.Current.DailyLimit, "");
        (PowerLimitOn, PowerLimit, PowerLimitMessage) = (_preferences.Current.PowerLimitOn, _preferences.Current.PowerLimit, "");
        _loading = false;
        MarkRead();
    }

    public void MarkRead()
    {
        if (Unread == 0) return;
        Unread = 0;
        Save(_history with { Unread = 0 });
    }

    /// <summary>Called with every live update.</summary>
    public void Check(LiveStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        (Currency, NeedsPrice) = (status.TodayCost?.Currency ?? "", status.TodayCost is null);
        if (!NeedsPrice) UseCurrency(Currency);
        CheckIssues(status.Issues);
        CheckCost(status);
        CheckPower(status);
    }

    /// <summary>Older cost alerts take the new sign too, with the same amounts.</summary>
    private void UseCurrency(string currency)
    {
        bool IsOther(Alert a) => a is { Issue: null, Watts: null } && a.Currency != currency;
        if (!_history.Alerts.Any(IsOther)) return;
        Save(_history with { Alerts = [.. _history.Alerts.Select(a => IsOther(a) ? a with { Currency = currency } : a)] });
        for (var i = 0; i < Rows.Count; i++) Rows[i] = Row(_history.Alerts[i]);
    }

    private void CheckPower(LiveStatus status)
    {
        PowerNow = _text.Format("PowerLimit_Now", _text.Watts(status.TotalWatts));
        var p = _preferences.Current;
        // Calibration loads the device on purpose, so that says nothing the user doesn't know.
        if (!p.PowerLimitOn || status.Calibration is { IsRunning: true }) { _power.Reset(); return; }
        if (_power.Add(status.TotalWatts, p.PowerLimit) is { } watts)
            Add(new Alert(_time.GetLocalNow(), null, 0, 0, "", watts, p.PowerLimit), _history.LimitDay, _history.LimitReached);
    }

    private void CheckCost(LiveStatus status)
    {
        var p = _preferences.Current;
        if (!p.DailyLimitOn || status.TodayCost is not { } cost || cost.Amount < p.DailyLimit) return;
        var now = _time.GetLocalNow();
        var today = DateOnly.FromDateTime(now.DateTime);
        // Once a day, and once more only if the user raises the limit and passes that too.
        if (_history.LimitDay == today && _history.LimitReached >= p.DailyLimit) return;
        Add(new Alert(now, null, cost.Amount, p.DailyLimit, cost.Currency), today, p.DailyLimit);
    }

    private void CheckIssues(IReadOnlyList<SensorIssue> issues)
    {
        _open.RemoveWhere(i => !issues.Contains(i));
        var now = _time.GetLocalNow();
        foreach (var issue in issues.Where(_open.Add))
            // A problem that stays is not repeated each time the app starts, only once a day.
            if (!_history.Alerts.Any(a => a.Issue == issue && a.Time.ToLocalTime().Date == now.Date))
                Add(new Alert(now, issue, 0, 0, ""), _history.LimitDay, _history.LimitReached);
    }

    private void Add(Alert alert, DateOnly? limitDay, decimal limitReached)
    {
        var row = Row(alert);
        Rows.Insert(0, row);
        while (Rows.Count > MaxAlerts) Rows.RemoveAt(MaxAlerts);
        Unread++;
        Save(new AlertHistory([.. _history.Alerts.Prepend(alert).Take(MaxAlerts)], Unread, limitDay, limitReached));
        Raised?.Invoke(this, row);
    }

    private AlertRow Row(Alert a)
    {
        var time = a.Time.ToLocalTime().ToString("g", _text.Culture);
        if (a.Issue is { } issue) return new AlertRow(_text[$"Issue_{issue}_Title"], _text[$"Issue_{issue}_Body"], time);
        return a.Watts is { } watts
            ? new AlertRow(_text["Alert_Power_Title"], _text.Format("Alert_Power_Body", _text.Watts(watts), _text.Watts(a.WattLimit)), time)
            : new AlertRow(_text["Alert_Limit_Title"], _text.Format("Alert_Limit_Body", _text.Money(new(a.Currency, a.Cost)), _text.Money(new(a.Currency, a.Limit))), time);
    }

    partial void OnLimitOnChanged(bool value)
    {
        if (!_loading) _preferences.Save(_preferences.Current with { DailyLimitOn = value });
    }

    [RelayCommand]
    private void SaveLimit()
    {
        // An emptied number box gives NaN, which this refuses too.
        if (DailyLimit is not (> 0 and <= 1e9)) { LimitMessage = _text["Limit_Bad"]; return; }
        _preferences.Save(_preferences.Current with { DailyLimit = decimal.Round((decimal)DailyLimit, 2) });
        LimitMessage = _text["Limit_Saved"];
    }

    partial void OnPowerLimitOnChanged(bool value)
    {
        if (!_loading) _preferences.Save(_preferences.Current with { PowerLimitOn = value });
    }

    [RelayCommand]
    private void SavePowerLimit()
    {
        // Rounded first, so that what is checked is also what is saved and shown.
        var limit = Math.Round(PowerLimit, 1);
        if (limit is not (>= 1 and <= 10_000)) { PowerLimitMessage = _text["PowerLimit_Bad"]; return; }
        _preferences.Save(_preferences.Current with { PowerLimit = limit });
        PowerLimit = limit;
        _power.Reset();
        PowerLimitMessage = _text["Limit_Saved"];
    }

    [RelayCommand]
    private void Clear()
    {
        Rows.Clear();
        Unread = 0;
        Save(_history with { Alerts = [], Unread = 0 });
    }

    private void Save(AlertHistory history)
    {
        _history = history;
        _store.Save(history);
    }
}
