using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Globalization.NumberFormatting;
using WattCost.App.Services;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        // Prices such as 0.1234 need more digits than the default two.
        PriceBox.NumberFormatter = new DecimalFormatter { IntegerDigits = 1, FractionDigits = 0, NumberRounder = new IncrementNumberRounder { Increment = 0.000001 } };
        Loaded += (_, _) => Vm.LoadCommand.Execute(null);
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    internal SettingsViewModel Vm => App.Current.Settings;
    internal UpdateViewModel Updates => App.Current.Updates;

    internal Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    internal Visibility ShowPage(Uri? page) => page is null ? Visibility.Collapsed : Visibility.Visible;

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Log.Folder);
        Process.Start(new ProcessStartInfo(Log.Folder) { UseShellExecute = true })?.Dispose();
    }

    private void OnSave(object sender, RoutedEventArgs e) => this.RunAfterInput(Vm.SavePriceCommand);
}
