using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WattCost.Core;
using WattCost.Core.Reports;

namespace WattCost.App.Views;

/// <summary>Columns of energy over time, with a tooltip on each. The table below it holds the same numbers.</summary>
public sealed partial class UsageChart : UserControl
{
    private const double AxisWidth = 48, LabelHeight = 22, TopSpace = 8, MaxBar = 24;
    private const int MaxBars = 400;
    private readonly Canvas _canvas = new();
    private UsageReport? _report;

    public UsageChart()
    {
        // Time runs left to right in every language.
        FlowDirection = FlowDirection.LeftToRight;
        Content = _canvas;
        SizeChanged += (_, _) => Draw();
        ActualThemeChanged += (_, _) => Draw();
        AutomationProperties.SetAccessibilityView(_canvas, AccessibilityView.Raw);
    }

    public UsageReport? Report
    {
        get => _report;
        set { _report = value; Draw(); }
    }

    private void Draw()
    {
        _canvas.Children.Clear();
        if (_report is not { Rows.Count: > 0 } report || ActualWidth < AxisWidth + 40 || ActualHeight < 60) return;
        var bars = ChartScale.Fill(report);
        Visibility = bars.Count is > 1 and <= MaxBars ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility == Visibility.Collapsed) return;

        var text = App.Current.Text;
        var (bar, grid, ink) = (Brush("ChartBarBrush"), Brush("ChartGridBrush"), Brush("TextFillColorSecondaryBrush"));
        var (plotWidth, plotHeight) = (ActualWidth - AxisWidth, ActualHeight - LabelHeight - TopSpace);
        var (step, top) = ChartScale.For(bars.Max(b => b.Kwh));

        for (var v = 0.0; v <= top + step / 2; v += step)
        {
            var y = TopSpace + plotHeight * (1 - v / top);
            Add(new Border { Width = plotWidth, Height = 1, Background = grid }, AxisWidth, y);
            Add(new TextBlock { Text = v.ToString("0.####", text.Culture), FontSize = 11, Foreground = ink, Width = AxisWidth - 8, TextAlignment = TextAlignment.Right }, 0, y - 8);
        }

        var slot = plotWidth / bars.Count;
        var width = Math.Min(MaxBar, Math.Max(1, slot - 2));
        var labelEvery = Math.Max(1, (int)Math.Ceiling(bars.Count / Math.Max(1, plotWidth / 70)));
        for (var i = 0; i < bars.Count; i++)
        {
            var (start, kwh) = bars[i];
            var x = AxisWidth + slot * i + (slot - width) / 2;
            var height = plotHeight * kwh / top;
            if (height > 0)
            {
                var radius = Math.Min(4, Math.Min(height, width / 2));
                Add(new Border { Width = width, Height = Math.Max(1, height), Background = bar, CornerRadius = new CornerRadius(radius, radius, 0, 0) }, x, TopSpace + plotHeight - height);
                // The whole column reacts to the pointer, so small values are easy to reach too.
                var hit = new Border { Width = slot, Height = plotHeight, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                ToolTipService.SetToolTip(hit, $"{text.RowLabel(start, report.Grouping)}\n{text.Kwh(kwh)}");
                Add(hit, AxisWidth + slot * i, TopSpace);
            }
            if (i % labelEvery != 0) continue;
            var format = report.Grouping switch { ReportGrouping.Hour => report.From == report.To ? "HH:mm" : "d MMM HH:mm", ReportGrouping.Day => "d MMM", _ => "MMM" };
            Add(new TextBlock { Text = start.ToString(format, text.Culture), FontSize = 11, Foreground = ink }, x, TopSpace + plotHeight + 4);
        }
    }

    // Looked up by theme, because the app theme can differ from the Windows theme.
    private Brush Brush(string key)
    {
        var theme = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) theme = "HighContrast";
        return Find(Application.Current.Resources, theme, key) ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    private static Brush? Find(ResourceDictionary resources, string theme, string key)
    {
        foreach (var merged in resources.MergedDictionaries.Reverse())
            if (Find(merged, theme, key) is { } found) return found;
        foreach (var name in new[] { theme, "Default" })
            if (resources.ThemeDictionaries.TryGetValue(name, out var d) && d is ResourceDictionary themed && themed.TryGetValue(key, out var value)) return value as Brush;
        return null;
    }

    private void Add(FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _canvas.Children.Add(element);
    }
}
