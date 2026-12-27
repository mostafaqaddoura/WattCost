using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WattCost.Core.ViewModels;

namespace WattCost.App.Views;

/// <summary>The small note on the desktop with today's cost. Drag it by its top edge; it remembers its place.</summary>
public sealed partial class WidgetWindow : Window
{
    private const int LogicalWidth = 250, LogicalHeight = 140, Edge = 24;
    private readonly DispatcherTimer _saveDelay = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _placed;

    public WidgetWindow()
    {
        InitializeComponent();
        // Bindings normally start when a window is activated, and this one is shown without that.
        Bindings.Update();
        Title = "WattCost";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WattCost.ico"));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
            p.SetBorderAndTitleBar(true, false);
        }
        Root.FlowDirection = App.Current.Text.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Root.Loaded += (_, _) => Place();
        _saveDelay.Tick += (_, _) => SavePosition();
        Closed += (_, _) => _saveDelay.Stop();
    }

    internal LiveViewModel Live => App.Current.Live;

    internal void Apply(AppPreferences preferences)
    {
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = preferences.WidgetOnTop;
        // Shown without taking the keyboard away from what the user is doing.
        AppWindow.Show(activateWindow: false);
    }

    private void Place()
    {
        if (_placed) return;
        _placed = true;
        var scale = Root.XamlRoot.RasterizationScale;
        var size = new SizeInt32((int)(LogicalWidth * scale), (int)(LogicalHeight * scale));
        var saved = App.Current.UserPreferences.Current;
        var area = saved is { WidgetX: { } x, WidgetY: { } y }
            ? DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Primary).WorkArea
            : DisplayArea.Primary.WorkArea;
        // Kept inside a screen that still exists, in case a monitor was unplugged.
        var left = Math.Clamp(saved.WidgetX ?? int.MaxValue, area.X, area.X + area.Width - size.Width - (saved.WidgetX is null ? Edge : 0));
        var top = Math.Clamp(saved.WidgetY ?? area.Y + Edge, area.Y, area.Y + area.Height - size.Height);
        AppWindow.MoveAndResize(new RectInt32(left, top, size.Width, size.Height));
        AppWindow.Changed += (_, args) => { if (args.DidPositionChange) { _saveDelay.Stop(); _saveDelay.Start(); } };
    }

    // Saved a moment after dragging ends, because Windows gives no warning when it shuts down.
    private void SavePosition()
    {
        _saveDelay.Stop();
        var preferences = App.Current.UserPreferences;
        preferences.Save(preferences.Current with { WidgetX = AppWindow.Position.X, WidgetY = AppWindow.Position.Y });
    }

    private void OnPrice(object sender, RoutedEventArgs e) => App.Current.ShowMain("Settings");

    private void OnOpen(object sender, RoutedEventArgs e) => App.Current.ShowMain("Live");

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
