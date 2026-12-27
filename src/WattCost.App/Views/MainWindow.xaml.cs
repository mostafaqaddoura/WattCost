using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["Live"] = typeof(LivePage), ["Reports"] = typeof(ReportsPage), ["Device"] = typeof(DevicePage), ["Alerts"] = typeof(AlertsPage), ["Settings"] = typeof(SettingsPage)
    };

    public MainWindow()
    {
        InitializeComponent();
        Title = "WattCost";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WattCost.ico"));
        Root.FlowDirection = App.Current.Text.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Root.Loaded += OnLoaded;
        Nav.SelectedItem = Nav.MenuItems[0];
        // The view model outlives the window.
        Closed += (_, _) => Bindings.StopTracking();
    }

    internal AlertsViewModel Alerts => App.Current.Alerts;

    internal Visibility ShowCount(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnLoaded;
        var scale = Root.XamlRoot.RasterizationScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Resize(new((int)Math.Min(1080 * scale, area.Width), (int)Math.Min(760 * scale, area.Height)));
        if (AppWindow.Presenter is OverlappedPresenter p)
            (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = ((int)(480 * scale), (int)(420 * scale));
    }

    public void GoTo(string page) =>
        Nav.SelectedItem = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().First(i => (string)i.Tag == page);

    public void BringForward()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
    }

    // In a narrow window the menu button floats over the page, so the page starts below it.
    private void OnDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) =>
        ContentFrame.Margin = new Thickness(0, args.DisplayMode == NavigationViewDisplayMode.Minimal ? 28 : 0, 0, 0);

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag }) ContentFrame.Navigate(Pages[tag], null, args.RecommendedNavigationTransitionInfo);
    }
}
