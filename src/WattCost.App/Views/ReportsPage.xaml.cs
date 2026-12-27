using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class ReportsPage : Page
{
    public ReportsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Vm.LoadCommand.Execute(null);
        Unloaded += (_, _) => { Vm.LoadCommand.Cancel(); Bindings.StopTracking(); };
    }

    internal ReportsViewModel Vm => App.Current.Reports;

    // Below this width the seven columns would run into each other, so the table scrolls sideways instead.
    internal double TableMinWidth(bool empty) => empty ? 0 : 640;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Body.Height = Math.Max(620, e.NewSize.Height);

    internal Visibility HasText(string s) => s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility HasRows(LoadState s, bool empty) => s != LoadState.Error && !empty ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility IsEmptyReport(LoadState s, bool empty) => s == LoadState.Ready && empty ? Visibility.Visible : Visibility.Collapsed;

    // A cleared date gives null, which keeps the previous choice.
    private void OnFromChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (args.NewDate is { } date && date.Date != Vm.From.Date) Vm.From = date;
    }

    private void OnToChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (args.NewDate is { } date && date.Date != Vm.To.Date) Vm.To = date;
    }
}
