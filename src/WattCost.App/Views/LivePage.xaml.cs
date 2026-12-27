using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WattCost.Core.Ipc;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class LivePage : Page
{
    public LivePage()
    {
        InitializeComponent();
        // The view model lives as long as the app, so let go of it when leaving.
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    internal LiveViewModel Vm => App.Current.Live;
    internal SettingsViewModel Settings => App.Current.Settings;

    internal bool IsLoading(LoadState s) => s == LoadState.Loading;
    internal static bool IsError(LoadState s) => s == LoadState.Error;
    internal static bool IsReady(LoadState s) => s == LoadState.Ready;
    internal Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    // Bindings cannot call one function inside another.
    internal Visibility ShowError(LoadState s) => Show(IsError(s));
    internal Visibility ShowLoading(LoadState s) => Show(IsLoading(s));
    internal Visibility ShowReady(LoadState s) => Show(IsReady(s));
    public static double Fraction(double share) => Math.Clamp(share / 100, 0, 1);
    internal string StatusGlyph(bool counting) => counting ? "\uE945" : "\uE769";

    internal List<IssueRow> IssueRows(IReadOnlyList<SensorIssue> issues) =>
        [.. issues.Select(i => new IssueRow(App.Current.Text[$"Issue_{i}_Title"], App.Current.Text[$"Issue_{i}_Body"]))];

    private void OnSetPrice(object sender, RoutedEventArgs e) => App.Current.ShowMain("Settings");
}
