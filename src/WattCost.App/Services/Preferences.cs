using WattCost.Core.ViewModels;

namespace WattCost.App.Services;

internal sealed class Preferences : IPreferences
{
    private const string FileName = "preferences.json";

    public AppPreferences Current { get; private set; } = JsonFile.Load<AppPreferences>(FileName) ?? new();

    public void Save(AppPreferences preferences)
    {
        Current = preferences;
        JsonFile.Save(FileName, preferences);
    }
}

internal sealed class AlertStore : IAlertStore
{
    private const string FileName = "alerts.json";

    // Incomplete content can leave the list empty of a value, which counts as damaged.
    public AlertHistory Load() => JsonFile.Load<AlertHistory>(FileName) is { Alerts: not null } history ? history : AlertHistory.Empty;

    public void Save(AlertHistory history) => JsonFile.Save(FileName, history);
}
