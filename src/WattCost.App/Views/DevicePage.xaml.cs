using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class DevicePage : Page
{
    public DevicePage()
    {
        InitializeComponent();
        Loaded += (_, _) => Vm.LoadCommand.Execute(null);
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    internal DeviceViewModel Vm => App.Current.Device;

    internal bool IsError(LoadState s) => s == LoadState.Error;
    internal Visibility HasText(string value) => Show(value.Length > 0);
    internal bool Not(bool value) => !value;
    internal Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private void OnSave(object sender, RoutedEventArgs e) => this.RunAfterInput(Vm.SaveCommand);
}
