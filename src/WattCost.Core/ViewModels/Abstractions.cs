using WattCost.Core.Reports;

namespace WattCost.Core.ViewModels;

/// <summary>The user's own preferences. Price and device values live in the service, shared by everyone on the device.</summary>
public sealed record AppPreferences
{
    /// <summary>"en-US", "ar", or empty to follow Windows.</summary>
    public string Language { get; init; } = "";
    public string Theme { get; init; } = "Default";
    public bool ShowWidget { get; init; } = true;
    public bool WidgetOnTop { get; init; } = true;
    public int? WidgetX { get; init; }
    public int? WidgetY { get; init; }
    public bool LookedUpOnline { get; init; }
    public bool StartupWasSet { get; init; }
    public bool DailyLimitOn { get; init; } = true;
    /// <summary>A plain number, shown with the currency sign of the electricity price.</summary>
    public decimal DailyLimit { get; init; } = 20;
    /// <summary>Off until the user chooses a value, because a usual power differs too much between devices.</summary>
    public bool PowerLimitOn { get; init; }
    public double PowerLimit { get; init; } = 100;
}

public interface IPreferences
{
    AppPreferences Current { get; }
    void Save(AppPreferences preferences);
}

/// <summary>The result of something that Windows asks administrator approval for.</summary>
public enum AdminResult { Done, Declined, Failed }

/// <summary>Things only the user interface can do.</summary>
public interface IAppShell
{
    /// <returns>False when the user cancelled.</returns>
    Task<bool> SaveReportAsync(string suggestedName, IReportExporter exporter, UsageReport report);
    Task<bool> ConfirmAsync(string titleKey, string bodyKey, string actionKey);
    /// <summary>Asks before something is deleted for good. Cancel is the button that Enter presses.</summary>
    Task<bool> ConfirmDeleteAsync(string bodyKey, params object[] values);
    /// <summary>Windows asks for administrator approval first, because calibration controls the screen.</summary>
    Task<AdminResult> StartCalibrationAsync();
    /// <summary>Windows asks for administrator approval first, because it shows another user's usage.</summary>
    Task<AdminResult> ChooseAccountAsync(string profileId);
    bool StartsWithWindows { get; set; }
    void ApplyTheme(string theme);
    void ApplyWidget();
    void Restart();
}
