using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Calibration;
using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;

namespace WattCost.Core.ViewModels;

/// <summary>The averages of one calibration step.</summary>
public sealed record CalibrationRow(string Name, string Sensors, string Others, string Battery, string Difference);

/// <summary>Values for the parts without sensors: typical, online, calibrated or typed by the user.</summary>
public sealed partial class DeviceViewModel(IPowerService service, EnergyStarClient energyStar, IPreferences preferences, IAppShell shell, IText text) : ObservableObject
{
    private DeviceSettings? _settings;

    [ObservableProperty] public partial LoadState State { get; private set; }
    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial string Details { get; private set; } = "";
    [ObservableProperty] public partial bool IsLaptop { get; private set; }
    [ObservableProperty] public partial double BoardWatts { get; set; }
    [ObservableProperty] public partial double LoadPercent { get; set; }
    [ObservableProperty] public partial double ScreenMinWatts { get; set; }
    [ObservableProperty] public partial double ScreenMaxWatts { get; set; }
    [ObservableProperty] public partial double MemoryWatts { get; set; }
    [ObservableProperty] public partial double OtherWatts { get; set; }
    [ObservableProperty] public partial double EfficiencyPercent { get; set; }
    [ObservableProperty] public partial bool AutomaticMargin { get; set; }
    [ObservableProperty] public partial double MarginPercent { get; set; }
    [ObservableProperty] public partial string BoardSource { get; private set; } = "";
    [ObservableProperty] public partial string ScreenSource { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalibrating), nameof(CalibrationText), nameof(CalibrationPercent))]
    public partial CalibrationStatus? Calibration { get; private set; }

    /// <summary>Why calibration did not start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CalibrationText))]
    public partial string CalibrationProblem { get; private set; } = "";

    /// <summary>The averages of the last calibration, one row for each step.</summary>
    [ObservableProperty] public partial IReadOnlyList<CalibrationRow> CalibrationRows { get; private set; } = [];
    [ObservableProperty] public partial string CalibrationSummary { get; private set; } = "";

    public bool IsCalibrating => Calibration?.IsRunning == true;
    public double CalibrationPercent => (Calibration?.Progress ?? 0) * 100;

    public string CalibrationText => Calibration switch
    {
        _ when CalibrationProblem.Length > 0 && !IsCalibrating => CalibrationProblem,
        null => "",
        { State: CalibrationState.Failed } c => text["CalibrationFailed_" + c.Failure],
        { IsRunning: true, Load: CalibrationLoad.Processor } c => text.Format("Calibration_Load", MinutesLeft(c)),
        { IsRunning: true, Load: CalibrationLoad.ProcessorAndGraphics } c => text.Format("Calibration_FullLoad", MinutesLeft(c)),
        { IsRunning: true, Brightness: { } b } c => text.Format("Calibration_Level", b, MinutesLeft(c)),
        { State: CalibrationState.Settling or CalibrationState.Measuring } c => text.Format("Calibration_Rest", MinutesLeft(c)),
        var c => text["Calibration_" + c.State]
    };

    private static int MinutesLeft(CalibrationStatus c) => (int)Math.Ceiling(c.SecondsLeft / 60.0);

    [RelayCommand]
    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            Show(await service.GetSettingsAsync(ct));
            State = LoadState.Ready;
        }
        catch (ServiceException) { State = LoadState.Error; }
    }

    /// <summary>Called with every live update while this screen or a calibration is active.</summary>
    public async Task UpdateCalibrationAsync(CalibrationStatus? status, CancellationToken ct)
    {
        var finished = IsCalibrating && status is { State: CalibrationState.Done };
        if (Calibration != status) Calibration = status;
        if (finished) await LoadAsync(ct);
    }

    private void Show(DeviceSettings s)
    {
        _settings = s;
        var (d, p) = (s.Device, s.Profile);
        Name = d.DisplayName;
        Details = string.Join(" · ", new[] { d.Processor, d.BoardName }.Where(x => x.Length > 0));
        IsLaptop = d.IsLaptop;
        BoardWatts = p.Board.Watts;
        LoadPercent = Math.Round(p.LoadShare * 100, 1);
        ScreenMinWatts = p.DisplayFloor.Watts;
        ScreenMaxWatts = Math.Round(p.DisplayWatts(100, true), 2);
        MemoryWatts = p.Memory.Watts;
        OtherWatts = p.OtherWatts;
        EfficiencyPercent = Math.Round(p.SupplyEfficiency * 100, 1);
        AutomaticMargin = p.ManualMarginPercent is null;
        MarginPercent = p.ManualMarginPercent ?? 10;
        BoardSource = text["ValueSource_" + p.Board.Source];
        ScreenSource = text["ValueSource_" + p.DisplaySource];
        ShowCalibration(s.LastCalibration);
    }

    private void ShowCalibration(CalibrationReport? report)
    {
        var steps = report?.Steps.Where(x => x.BatteryWatts > 0).ToList() ?? [];
        CalibrationRows = [.. steps.Select(x => new CalibrationRow(
            x.Load != CalibrationLoad.None ? text["CalibrationStep_" + x.Load] : x.Brightness is { } b ? text.Format("CalibrationStep_Screen", b) : text["CalibrationStep_Rest"],
            text.Watts(x.SensorWatts), text.Watts(x.BatteryWatts - x.SensorWatts), text.Watts(x.BatteryWatts), text.Percent(Difference(x))))];
        CalibrationSummary = steps.Count == 0 ? "" : text.Format("Calibration_Summary",
            report!.Time.ToLocalTime().ToString("g", text.Culture), text.Percent(steps.Average(Difference)));
    }

    private static double Difference(CalibrationStep x) => Math.Abs(x.CalculatedWatts / x.BatteryWatts - 1) * 100;

    [RelayCommand]
    private async Task SaveAsync(CancellationToken ct)
    {
        if (_settings is not { } s) return;
        var old = s.Profile;
        var boardChanged = BoardWatts != old.Board.Watts;
        var screenChanged = ScreenMinWatts != old.DisplayFloor.Watts || ScreenMaxWatts != Math.Round(old.DisplayWatts(100, true), 2);
        var profile = old with
        {
            Board = boardChanged ? new EstimatedPart(BoardWatts, ValueSource.Manual) : old.Board,
            LoadShare = LoadPercent != Math.Round(old.LoadShare * 100, 1) ? LoadPercent / 100 : old.LoadShare,
            DisplayFloor = screenChanged ? new EstimatedPart(ScreenMinWatts, ValueSource.Manual) : old.DisplayFloor,
            DisplayCurve = screenChanged ? [new BrightnessPoint(0, 0), new BrightnessPoint(100, Math.Max(0, ScreenMaxWatts - ScreenMinWatts))] : old.DisplayCurve,
            DisplaySource = screenChanged ? ValueSource.Manual : old.DisplaySource,
            Memory = MemoryWatts != old.Memory.Watts ? new EstimatedPart(MemoryWatts, ValueSource.Manual) : old.Memory,
            OtherWatts = OtherWatts,
            SupplyEfficiency = EfficiencyPercent / 100,
            ManualMarginPercent = AutomaticMargin ? null : MarginPercent
        };
        // An emptied number box gives NaN, which this refuses too.
        if (!Validation.IsValid(profile)) { Message = text["Device_BadValues"]; return; }
        await ApplyAsync(profile, "Device_Saved", ct);
    }

    [RelayCommand]
    private async Task LookUpAsync(CancellationToken ct)
    {
        if (_settings is not { } s || !s.Device.IsLaptop) return;
        // The online value is for a similar screen, so it must not silently replace one measured on this device.
        if (s.Profile.DisplaySource is ValueSource.Calibrated or ValueSource.Manual
            && !await shell.ConfirmAsync("LookupReplace_Title", "LookupReplace_Body", "LookupReplace_Action")) return;
        IsBusy = true;
        try
        {
            var found = await energyStar.FindScreenAsync(s.Device, ct);
            if (found is null) { Message = text["Lookup_Nothing"]; return; }
            if (await ApplyAsync(Estimates.WithScreen(s.Profile, s.Device, found.Watts), "Device_Saved", ct))
                Message = found.ExactModel is { } model ? text.Format("Lookup_Exact", model) : text.Format("Lookup_Similar", found.Samples);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { Message = text["Lookup_Offline"]; }
        finally { IsBusy = false; }
    }

    /// <summary>Runs once by itself on a new laptop, and never replaces a better value.</summary>
    public async Task LookUpFirstTimeAsync(CancellationToken ct)
    {
        if (preferences.Current.LookedUpOnline) return;
        await LoadAsync(ct);
        if (_settings is not { } s) return;
        if (s.Device.IsLaptop && s.Profile.DisplaySource == ValueSource.Category)
        {
            await LookUpAsync(ct);
            if (_settings.Profile.DisplaySource == ValueSource.Category) return;   // offline: try again next time
        }
        preferences.Save(preferences.Current with { LookedUpOnline = true });
    }

    [RelayCommand]
    private async Task ResetAsync(CancellationToken ct)
    {
        if (!await shell.ConfirmAsync("Reset_Title", "Reset_Body", "Reset_Action")) return;
        try
        {
            await service.ResetProfileAsync(ct);
            await LoadAsync(ct);
            Message = text["Device_Saved"];
        }
        catch (ServiceException) { Message = text["Status_NoService"]; }
    }

    [RelayCommand]
    private async Task StartCalibrationAsync()
    {
        if (!await shell.ConfirmAsync("CalibrationStart_Title", "CalibrationStart_Body", "CalibrationStart_Action")) return;
        CalibrationProblem = await shell.StartCalibrationAsync() switch
        {
            CalibrationStart.Started => "",
            CalibrationStart.Declined => text["Calibration_Declined"],
            _ => text["Calibration_NotStarted"]
        };
    }

    [RelayCommand]
    private async Task CancelCalibrationAsync(CancellationToken ct)
    {
        try { await service.CancelCalibrationAsync(ct); }
        catch (ServiceException) { Message = text["Status_NoService"]; }
    }

    private async Task<bool> ApplyAsync(DeviceProfile profile, string messageKey, CancellationToken ct)
    {
        try
        {
            await service.SetProfileAsync(profile, ct);
            await LoadAsync(ct);
            Message = text[messageKey];
            return true;
        }
        catch (ServiceException) { Message = text["Status_NoService"]; return false; }
    }
}
