using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Ipc;
using WattCost.Core.Storage;
using WattCost.Core.Updates;

namespace WattCost.Core.ViewModels;

public sealed partial class SettingsViewModel(IPowerService service, IPreferences preferences, IAppShell shell, IText text, UpdateChecker updates) : ObservableObject
{
    private static readonly string[] Languages = ["", "en-US", "ar"];
    private static readonly string[] Themes = ["Default", "Light", "Dark"];
    private bool _loading;

    [ObservableProperty] public partial double PricePerKwh { get; set; } = double.NaN;
    [ObservableProperty] public partial string Currency { get; set; } = "";
    [ObservableProperty] public partial string PriceMessage { get; private set; } = "";
    [ObservableProperty] public partial int LanguageIndex { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial bool ShowWidget { get; set; }
    [ObservableProperty] public partial bool WidgetOnTop { get; set; }
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText))]
    public partial AvailableUpdate? Update { get; private set; }

    public string Developer => text.Format("About_Developer", ProjectInfo.Developer);
    public string VersionText => text.Format("About_Version", updates.Current.ToString(3));
    /// <summary>Null until the project has a page.</summary>
    public Uri? ProjectPage => updates.Page;

    public bool HasUpdate => Update is not null;
    public string UpdateText => Update is { } u ? text.Format("Update_Text", u.Version.ToString()) : "";

    public async Task CheckForUpdateAsync(CancellationToken ct) => Update = await updates.CheckAsync(ct);

    [RelayCommand]
    private async Task LoadAsync(CancellationToken ct)
    {
        var p = preferences.Current;
        _loading = true;
        LanguageIndex = Math.Max(0, Array.IndexOf(Languages, p.Language));
        ThemeIndex = Math.Max(0, Array.IndexOf(Themes, p.Theme));
        (ShowWidget, WidgetOnTop, StartWithWindows) = (p.ShowWidget, p.WidgetOnTop, shell.StartsWithWindows);
        _loading = false;
        try
        {
            if ((await service.GetSettingsAsync(ct)).Price is { } price) (PricePerKwh, Currency) = ((double)price.PerKwh, price.Currency);
        }
        catch (ServiceException) { PriceMessage = text["Status_NoService"]; }
    }

    [RelayCommand]
    private async Task SavePriceAsync(CancellationToken ct)
    {
        if (double.IsNaN(PricePerKwh) || PricePerKwh is < 0 or > 1e9) { PriceMessage = text["Price_Bad"]; return; }
        var price = new Price(decimal.Round((decimal)PricePerKwh, 6), Currency.Trim());
        if (!Validation.IsValid(price)) { PriceMessage = text["Price_BadCurrency"]; return; }
        try
        {
            await service.SetPriceAsync(price, ct);
            PriceMessage = text["Price_Saved"];
        }
        catch (ServiceException) { PriceMessage = text["Status_NoService"]; }
    }

    partial void OnLanguageIndexChanged(int value) => Change(p => p with { Language = Languages[Math.Clamp(value, 0, 2)] }, () => NeedsRestart = true);
    partial void OnThemeIndexChanged(int value) => Change(p => p with { Theme = Themes[Math.Clamp(value, 0, 2)] }, () => shell.ApplyTheme(preferences.Current.Theme));
    partial void OnShowWidgetChanged(bool value) => Change(p => p with { ShowWidget = value }, shell.ApplyWidget);
    partial void OnWidgetOnTopChanged(bool value) => Change(p => p with { WidgetOnTop = value }, shell.ApplyWidget);
    partial void OnStartWithWindowsChanged(bool value) => Change(p => p, () => shell.StartsWithWindows = value);

    [RelayCommand]
    private void Restart() => shell.Restart();

    private void Change(Func<AppPreferences, AppPreferences> change, Action apply)
    {
        if (_loading) return;
        preferences.Save(change(preferences.Current));
        apply();
    }
}
