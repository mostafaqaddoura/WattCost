using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using WattCost.Core;
using WattCost.Core.Calibration;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;

namespace WattCost.Tests;

internal sealed class FileText(string folder, CultureInfo culture) : IText
{
    public Dictionary<string, string> All { get; } = XDocument.Load(Path.Combine(Root(), "src", "WattCost.App", "Strings", folder, "Resources.resw"))
        .Descendants("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);

    public string this[string key] => All[key];
    public CultureInfo Culture { get; } = culture;

    public static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}

public partial class TextAndExportTests
{
    private static readonly FileText English = new("en-US", CultureInfo.GetCultureInfo("en-US")), Arabic = new("ar", TextFormat.Arabic);

    [Fact]
    public void Both_languages_have_the_same_keys_and_placeholders()
    {
        Assert.Equal(English.All.Keys.Order(), Arabic.All.Keys.Order());
        foreach (var (key, value) in English.All)
            Assert.Equal(Placeholders().Matches(value).Select(m => m.Value).Order(), Placeholders().Matches(Arabic[key]).Select(m => m.Value).Order());
    }

    [Fact]
    public void Every_state_the_app_can_show_has_text()
    {
        foreach (var i in Enum.GetNames<SensorIssue>()) Assert.True(English.All.ContainsKey($"Issue_{i}_Title") && English.All.ContainsKey($"Issue_{i}_Body"), i);
        foreach (var f in Enum.GetNames<CalibrationFailure>().Where(f => f != "None")) Assert.Contains("CalibrationFailed_" + f, English.All);
        foreach (var s in Enum.GetNames<CalibrationState>().Where(s => s != "Failed")) Assert.Contains("Calibration_" + s, English.All);
        foreach (var v in Enum.GetNames<ValueSource>()) Assert.Contains("ValueSource_" + v, English.All);
    }

    [Fact]
    public void Every_uid_in_the_views_has_text()
    {
        var uids = Directory.GetFiles(Path.Combine(FileText.Root(), "src", "WattCost.App", "Views"), "*.xaml")
            .SelectMany(f => Uids().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).Distinct();
        var known = English.All.Keys.Select(k => k.Split('.')[0]).ToHashSet();
        Assert.DoesNotContain(uids, u => !known.Contains(u));
    }

    [Theory]
    [InlineData(ReportGrouping.Hour, 1)]
    [InlineData(ReportGrouping.Day, 31)]
    [InlineData(ReportGrouping.Hour, 14)]
    public void Reports_are_written_in_both_languages(ReportGrouping grouping, int days)
    {
        var folder = Directory.CreateDirectory(Path.Combine(FileText.Root(), "artifacts", "sample-reports")).FullName;
        var report = Sample(grouping, days);
        foreach (var text in new[] { English, Arabic })
            foreach (var exporter in new IReportExporter[] { new PdfReport(), new ExcelReport() })
            {
                using var memory = new MemoryStream();
                exporter.Write(report, text, memory);
                Assert.True(memory.Length > 1000);
                File.WriteAllBytes(Path.Combine(folder, $"{text.Culture.Name}-{grouping}-{days}{exporter.Extension}"), memory.ToArray());
            }
    }

    [Fact]
    public void Excel_holds_real_numbers_and_totals_that_add_up()
    {
        var report = Sample(ReportGrouping.Day, 7);
        using var memory = new MemoryStream();
        new ExcelReport().Write(report, English, memory);
        using var book = new XLWorkbook(memory);
        var sheet = book.Worksheets.First();
        book.RecalculateAllFormulas();
        Assert.Equal(XLDataType.DateTime, sheet.Cell(7, 1).DataType);
        Assert.Equal(report.Total.TotalKwh, sheet.Cell(7 + report.Rows.Count, 6).GetDouble(), 6);
        Assert.Equal((double)report.Total.Cost!.Amount, sheet.Cell(7 + report.Rows.Count, 8).GetDouble(), 6);
    }

    [Fact]
    public void Arabic_uses_the_gregorian_year_and_a_plain_decimal_point()
    {
        Assert.Equal("1.80 EGP", Arabic.Money(new Money("EGP", 1.8m)));
        Assert.Contains("2026", Arabic.RowLabel(new DateTime(2026, 12, 26), ReportGrouping.Day), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.0431, 0.02, 0.06)]
    [InlineData(7, 2, 8)]
    [InlineData(100, 25, 100)]
    [InlineData(0, 0.25, 1)]
    public void Axis_uses_clean_numbers(double max, double step, double top)
    {
        var scale = ChartScale.For(max);
        Assert.Equal(step, scale.Step, 9);
        Assert.Equal(top, scale.Top, 9);
    }

    private static UsageReport Sample(ReportGrouping grouping, int days)
    {
        var from = new DateOnly(2026, 12, 1);
        var slots = Enumerable.Range(0, days * 24).Where(h => h % 24 is > 7 and < 23)
            .Select(h => new Core.Storage.UsageSlot(new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue).AddHours(h), TimeSpan.Zero), 3600,
                20 + h % 7 * 6, 9, 5, 4, new Core.Storage.Price(2.35m, "EGP"))).ToList();
        return UsageReport.Build("MSI GF63 Thin 10SC", Samples.Account, from, from.AddDays(days - 1), grouping, slots, TimeZoneInfo.Utc);
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholders();

    [GeneratedRegex("x:Uid=\"([^\"]+)\"")]
    private static partial Regex Uids();
}
