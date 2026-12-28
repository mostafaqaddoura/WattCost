using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace WattCost.Core.Reports;

public interface IReportExporter
{
    string Extension { get; }
    void Write(UsageReport report, IText text, Stream output);
}

public sealed class PdfReport : IReportExporter
{
    private const string Ink = "#191919", Muted = "#666666", Line = "#E3E3E0", Bar = "#257DE0", Band = "#F6F7F9";
    private static readonly string[] Columns = ["Col_Time", "Col_Hours", "Col_Measured", "Col_Estimated", "Col_Loss", "Col_Total", "Col_Cost"];
    private const int MaxBars = 62;
    private const float PlotHeight = 130;

    public string Extension => ".pdf";

    public void Write(UsageReport report, IText text, Stream output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(text);
        // Free for open-source projects and small companies.
        QuestPDF.Settings.License = LicenseType.Community;
        // Segoe UI comes with every Windows version this app supports and covers Arabic.
        QuestPDF.Settings.UseSystemFonts = true;

        Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontFamily("Segoe UI").FontSize(9).FontColor(Ink));
            if (text.Culture.TextInfo.IsRightToLeft) page.ContentFromRightToLeft();
            page.Content().Column(c =>
            {
                c.Spacing(16);
                c.Item().Element(x => Heading(x, report, text));
                c.Item().Element(x => Figures(x, report, text));
                var bars = ChartScale.Fill(report);
                if (bars.Count is > 1 and <= MaxBars) c.Item().Element(x => Chart(x, bars, report, text));
                c.Item().Element(x => Table(x, report, text));
                c.Item().Text(text["Report_Method"]).FontSize(8).FontColor(Muted);
            });
            page.Footer().PaddingTop(8).AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        })).GeneratePdf(output);
    }

    private static void Heading(IContainer x, UsageReport r, IText text) => x.Column(c =>
    {
        c.Item().Text(text["Report_Title"]).FontSize(20).SemiBold();
        c.Item().Text(text.ReportSubject(r)).FontSize(11);
        c.Item().Text(text.Format("Report_Period", Day(r.From, text), Day(r.To, text))).FontColor(Muted);
    });

    private static void Figures(IContainer x, UsageReport r, IText text) => x.Row(row =>
    {
        row.Spacing(12);
        void Figure(string label, string value) => row.RelativeItem().Column(c =>
        {
            c.Item().Text(label).FontSize(8).FontColor(Muted);
            c.Item().Text(value).FontSize(14).SemiBold();
        });
        Figure(text["Report_Cost"], r.Total.Cost is { } cost ? text.Money(cost) : text["Price_NotSet"]);
        Figure(text["Report_Energy"], text.Kwh(r.Total.TotalKwh));
        Figure(text["Report_Average"], text.Watts(r.Total.AverageWatts));
        Figure(text["Report_Margin"], "±" + text.Percent(r.Total.MarginPercent));
    });

    // Time runs left to right in both languages, like the clock and calendar axes people already read.
    private static void Chart(IContainer x, IReadOnlyList<(DateTime Start, double Kwh)> bars, UsageReport r, IText text) => x.ShowEntire().Column(c =>
    {
        var (step, top) = ChartScale.For(bars.Max(b => b.Kwh));
        c.Item().PaddingBottom(6).Text(text[r.Grouping switch { ReportGrouping.Hour => "Chart_ByHour", ReportGrouping.Day => "Chart_ByDay", _ => "Chart_ByMonth" }]).SemiBold();
        c.Item().ContentFromLeftToRight().Row(row =>
        {
            row.ConstantItem(34).Height(PlotHeight).Layers(layers =>
            {
                layers.PrimaryLayer();
                for (var v = 0.0; v <= top + step / 2; v += step)
                    layers.Layer().OffsetY((float)(PlotHeight * (1 - v / top)) - 6).AlignRight().PaddingRight(6).Text(v.ToString("0.####", text.Culture)).FontSize(7).FontColor(Muted);
            });
            row.RelativeItem().Height(PlotHeight).Layers(layers =>
            {
                for (var v = 0.0; v <= top + step / 2; v += step)
                    layers.Layer().OffsetY((float)(PlotHeight * (1 - v / top))).LineHorizontal(0.5f).LineColor(Line);
                layers.PrimaryLayer().Row(plot =>
                {
                    foreach (var (_, kwh) in bars)
                    {
                        var height = (float)(PlotHeight * kwh / top);
                        var slot = plot.RelativeItem().AlignBottom().PaddingHorizontal(1).AlignCenter().MaxWidth(24).ExtendHorizontal();
                        if (height > 0.1f) slot.Height(height).CornerRadiusTopLeft(Math.Min(2, height)).CornerRadiusTopRight(Math.Min(2, height)).Background(Bar);
                    }
                });
            });
        });
        var every = Math.Max(1, (int)Math.Ceiling(bars.Count / 8.0));
        c.Item().ContentFromLeftToRight().PaddingLeft(34).PaddingTop(3).Row(row =>
        {
            for (var i = 0; i < bars.Count; i += every)
                row.RelativeItem(Math.Min(every, bars.Count - i)).Text(Tick(bars[i].Start, r.Grouping, text)).FontSize(7).FontColor(Muted);
        });
    });

    private static void Table(IContainer x, UsageReport r, IText text) => x.Table(t =>
    {
        t.ColumnsDefinition(c =>
        {
            c.RelativeColumn(2.6f);
            for (var i = 0; i < 6; i++) c.RelativeColumn(1.2f);
        });
        t.Header(h =>
        {
            for (var i = 0; i < Columns.Length; i++)
                Align(h.Cell().BorderBottom(1).BorderColor(Muted).PaddingVertical(4).PaddingHorizontal(3), i).Text(text[Columns[i]]).FontSize(8).SemiBold();
        });
        var odd = false;
        foreach (var row in r.Rows) Row(text.RowLabel(row.Start, r.Grouping), row, (odd = !odd) ? "#FFFFFF" : Band, false);
        Row(text["Row_Total"], r.Total, "#FFFFFF", true);

        void Row(string label, ReportRow row, string background, bool bold)
        {
            string N(double v, string f) => v.ToString(f, text.Culture);
            string[] values = [label, N(row.Hours, "N1"), N(row.MeasuredKwh, "N3"), N(row.EstimatedKwh, "N3"), N(row.LossKwh, "N3"), N(row.TotalKwh, "N3"), row.Cost is { } cost ? text.Money(cost) : "-"];
            for (var i = 0; i < values.Length; i++)
            {
                var cell = Align(t.Cell().BorderTop(bold ? 1 : 0).BorderColor(Muted).Background(background).PaddingVertical(3).PaddingHorizontal(3), i).Text(values[i]);
                if (bold) cell.SemiBold();
            }
        }
    });

    // Numbers line up on the right in both languages, so digits of the same size sit under each other.
    private static IContainer Align(IContainer cell, int column) => column == 0 ? cell : cell.AlignRight();

    private static string Tick(DateTime t, ReportGrouping g, IText text) =>
        t.ToString(g switch { ReportGrouping.Hour => "HH:mm", ReportGrouping.Day => "d MMM", _ => "MMM yy" }, text.Culture);

    private static string Day(DateOnly d, IText text) => d.ToString("d MMMM yyyy", text.Culture);
}
