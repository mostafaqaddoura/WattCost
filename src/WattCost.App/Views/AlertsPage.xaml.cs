using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class AlertsPage : Page
{
    public AlertsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Vm.LoadCommand.Execute(null);
        Unloaded += (_, _) =>
        {
            // Includes the ones that arrived while this page was open.
            Vm.MarkRead();
            Bindings.StopTracking();
        };
    }

    internal AlertsViewModel Vm => App.Current.Alerts;

    internal Visibility HasText(string value) => value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility ShowEmpty(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility ShowAny(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnSetPrice(object sender, RoutedEventArgs e) => App.Current.ShowMain("Settings");

    private void OnSave(object sender, RoutedEventArgs e) => this.RunAfterInput(Vm.SaveLimitCommand);

    private void OnSavePower(object sender, RoutedEventArgs e) => this.RunAfterInput(Vm.SavePowerLimitCommand);
}
