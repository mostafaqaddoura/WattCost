using System.Globalization;
using WattCost.Core.Reports;

namespace WattCost.Core;

/// <summary>The app's visible text in the chosen language.</summary>
public interface IText
{
    string this[string key] { get; }
    CultureInfo Culture { get; }
}

public static class TextFormat
{
    /// <summary>
    /// Arabic with the Gregorian calendar (Egypt's; Saudi Arabia's default is Hijri, which would not match a bill),
    /// and with 1.5 rather than 1٫5, because the digits shown are 0-9.
    /// </summary>
    public static CultureInfo Arabic { get; } = CreateArabic();

    private static CultureInfo CreateArabic()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("ar-EG").Clone();
        culture.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        return CultureInfo.ReadOnly(culture);
    }

    public static string Money(this IText text, Money cost) =>
        $"{cost.Amount.ToString(cost.Amount is > 0 and < 0.01m ? "N4" : "N2", text.Culture)} {cost.Currency}";

    public static string Kwh(this IText text, double kwh) => $"{kwh.ToString(kwh < 10 ? "N3" : "N1", text.Culture)} {text["Unit_Kwh"]}";

    public static string Watts(this IText text, double? watts) => watts is { } w ? $"{w.ToString("N1", text.Culture)} {text["Unit_Watt"]}" : text["Value_None"];

    public static string Percent(this IText text, double percent) => percent.ToString("N1", text.Culture) + "%";

    public static string Format(this IText text, string key, params object[] values) => string.Format(text.Culture, text[key], values);

    /// <summary>What a saved report is about: the device, and whose usage it is.</summary>
    public static string ReportSubject(this IText text, UsageReport report) => $"{report.Device} | {text.Format("Profile_Name", report.Profile.Name)}";

    public static string RowLabel(this IText text, DateTime start, ReportGrouping grouping) => start.ToString(grouping switch
    {
        ReportGrouping.Hour => text.Culture.TextInfo.IsRightToLeft ? "ddd d MMM yyyy، HH:mm" : "ddd d MMM yyyy, HH:mm",
        ReportGrouping.Day => "ddd d MMM yyyy",
        _ => "MMMM yyyy"
    }, text.Culture);
}
