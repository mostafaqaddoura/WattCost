using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Calibration;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;

namespace WattCost.Core.ViewModels;

public enum LoadState { Loading, Ready, Error }

/// <summary>One part of the total, and whether it is measured or estimated.</summary>
public sealed partial class PartRow(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] public partial string Watts { get; set; } = "";
    [ObservableProperty] public partial string Average { get; set; } = "";
    [ObservableProperty] public partial string Source { get; set; } = "";
    [ObservableProperty] public partial double Share { get; set; }
}

/// <summary>A sensor problem as shown on the Live page.</summary>
public sealed record IssueRow(string Title, string Body);

/// <summary>The current power and cost. One instance feeds both the dashboard and the widget.</summary>
public sealed partial class LiveViewModel(IPowerService service, IText text) : ObservableObject
{
    [ObservableProperty] public partial LoadState State { get; private set; }
    [ObservableProperty] public partial string Watts { get; private set; } = "";
    [ObservableProperty] public partial string NowLabel { get; private set; } = "";
    [ObservableProperty] public partial string TotalLabel { get; private set; } = "";
    [ObservableProperty] public partial string AverageWatts { get; private set; } = "";
    [ObservableProperty] public partial string AveragesSince { get; private set; } = "";
    /// <summary>The last answer from the service, for what isn't shown here.</summary>
    [ObservableProperty] public partial LiveStatus? Latest { get; private set; }
    [ObservableProperty] public partial string Profile { get; private set; } = "";
    [ObservableProperty] public partial string TodayCost { get; private set; } = "";
    [ObservableProperty] public partial string TodayEnergy { get; private set; } = "";
    [ObservableProperty] public partial string MonthCost { get; private set; } = "";
    [ObservableProperty] public partial string MonthEnergy { get; private set; } = "";
    [ObservableProperty] public partial string Margin { get; private set; } = "";
    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial bool IsCounting { get; private set; }
    [ObservableProperty] public partial bool NeedsPrice { get; private set; }
    /// <summary>Rows are updated in place: rebuilding them every second would cost more power than showing them is worth.</summary>
    public ObservableCollection<PartRow> Parts { get; } = [];
    [ObservableProperty] public partial IReadOnlyList<SensorIssue> Issues { get; private set; } = [];
    [ObservableProperty] public partial CalibrationStatus? Calibration { get; private set; }

    /// <summary>Refreshes every second until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do await RefreshAsync(ct);
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* The app is closing. */ }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        try
        {
            Show(await service.GetLiveAsync(ct));
            State = LoadState.Ready;
        }
        catch (ServiceException e)
        {
            State = e.Message == "Starting" ? LoadState.Loading : LoadState.Error;
            IsCounting = false;
            Status = text[State == LoadState.Loading ? "Status_Starting" : "Status_NoService"];
        }
    }

    private void Show(LiveStatus s)
    {
        IsCounting = s.Counting;
        NeedsPrice = s.TodayCost is null;
        var total = s.TotalWatts;
        Watts = text.Watts(total);
        NowLabel = text[s.Counting ? "Live_NowWall" : "Live_NowBattery"];
        TotalLabel = text[s.Counting ? "Live_TotalWall" : "Live_TotalBattery"];
        TodayCost = s.TodayCost is { } today ? text.Money(today) : text["Price_NotSet"];
        TodayEnergy = text.Kwh(s.TodayKwh);
        MonthCost = s.MonthCost is { } month ? text.Money(month) : text["Price_NotSet"];
        MonthEnergy = text.Kwh(s.MonthKwh);
        Margin = s.Counting ? "±" + text.Percent(s.Power.MarginPercent) : "";
        Status = text[!s.Counting ? "Status_OnBattery" : s.Sensors.Battery.Charging ? "Status_Charging" : "Status_PluggedIn"];
        UpdateParts(s, total);
        if (!Issues.SequenceEqual(s.Issues)) Issues = s.Issues;
        Calibration = s.Calibration;
        AverageWatts = text.Watts(s.Counting ? s.Averages.WallWatts : s.Averages.OnBatteryWatts);
        AveragesSince = text.Format("Averages_Since", SinceText(s.Averages.Since.ToLocalTime()));
        Profile = text.Format("Profile_Name", s.Profile);
        Latest = s;
    }

    private string SinceText(DateTimeOffset since) => since.ToString(since.Date == DateTime.Today ? "t" : "g", text.Culture);

    private void UpdateParts(LiveStatus s, double? total)
    {
        var index = 0;
        foreach (var part in PowerParts.List(s.Sensors, s.Power))
        {
            // A graphics card is listed under its own name, every other part under a translated one.
            var name = part.Key.StartsWith("Part_", StringComparison.Ordinal) ? text[part.Key] : part.Key;
            if (index == Parts.Count) Parts.Add(new PartRow(name));
            else if (Parts[index].Name != name) Parts[index] = new PartRow(name);
            var row = Parts[index++];
            row.Watts = text.Watts(part.Watts);
            row.Average = text.Watts(s.Averages.Parts.TryGetValue(part.Key, out var average) ? average : null);
            row.Source = text["Source_" + part.Source];
            row.Share = total > 0 ? Math.Clamp((part.Watts ?? 0) / total.Value * 100, 0, 100) : 0;
        }
        while (Parts.Count > index) Parts.RemoveAt(Parts.Count - 1);
    }

    /// <summary>Starts the averages again, for example at the same moment as in HWiNFO.</summary>
    [RelayCommand]
    private async Task ResetAveragesAsync(CancellationToken ct)
    {
        try
        {
            await service.ResetAveragesAsync(ct);
            await RefreshAsync(ct);
        }
        catch (ServiceException) { Status = text["Status_NoService"]; }
    }
}
