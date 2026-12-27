using ClosedXML.Excel;

namespace WattCost.Core.Reports;

public sealed class ExcelReport : IReportExporter
{
    public string Extension => ".xlsx";

    public void Write(UsageReport report, IText text, Stream output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(text);
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet(text["Report_Sheet"]);
        var rightToLeft = text.Culture.TextInfo.IsRightToLeft;
        var start = rightToLeft ? XLAlignmentHorizontalValues.Right : XLAlignmentHorizontalValues.Left;
        sheet.RightToLeft = rightToLeft;

        sheet.Cell(1, 1).SetValue(text["Report_Title"]).Style.Font.SetBold().Font.SetFontSize(16);
        sheet.Cell(2, 1).SetValue(report.Device);
        sheet.Cell(3, 1).SetValue(text.Format("Report_Period", report.From.ToString("d MMMM yyyy", text.Culture), report.To.ToString("d MMMM yyyy", text.Culture)));
        sheet.Cell(4, 1).SetValue(text["Report_Method"]).Style.Font.SetFontColor(XLColor.FromHtml("#666666"));

        // One cost column per currency, because amounts in different currencies can't be added.
        const int header = 6;
        var currencies = report.Total.Costs.Select(c => c.Currency).ToList();
        string[] headings = [text["Col_Time"], text["Col_Hours"], text["Col_Measured"], text["Col_Estimated"], text["Col_Loss"], text["Col_Total"], text["Col_Margin"],
            .. currencies.Select(c => $"{text["Col_Cost"]} ({c})")];
        for (var i = 0; i < headings.Length; i++) sheet.Cell(header, i + 1).SetValue(headings[i]);
        sheet.Range(header, 1, header, headings.Length).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#257DE0")).Font.SetFontColor(XLColor.White);

        // Merged across the table, because long Arabic text would otherwise run off the edge of the sheet.
        for (var i = 1; i < header - 1; i++) sheet.Range(i, 1, i, headings.Length).Merge();
        sheet.Cell(4, 1).Style.Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Top);
        sheet.Row(4).Height = 32;

        var line = header;
        foreach (var row in report.Rows)
        {
            line++;
            sheet.Cell(line, 1).SetValue(row.Start);
            sheet.Cell(line, 2).SetValue(row.Hours);
            sheet.Cell(line, 3).SetValue(row.MeasuredKwh);
            sheet.Cell(line, 4).SetValue(row.EstimatedKwh);
            sheet.Cell(line, 5).SetValue(row.LossKwh);
            sheet.Cell(line, 6).SetValue(row.TotalKwh);
            sheet.Cell(line, 7).SetValue(row.MarginPercent / 100);
            foreach (var cost in row.Costs) sheet.Cell(line, 8 + currencies.IndexOf(cost.Currency)).SetValue(cost.Amount);
        }

        if (line > header)
        {
            var total = line + 1;
            sheet.Cell(total, 1).SetValue(text["Row_Total"]);
            for (var column = 2; column <= headings.Length; column++)
            {
                if (column == 7) { sheet.Cell(total, column).SetValue(report.Total.MarginPercent / 100); continue; }
                var letter = sheet.Column(column).ColumnLetter();
                sheet.Cell(total, column).FormulaA1 = $"SUM({letter}{header + 1}:{letter}{line})";
            }
            sheet.Range(total, 1, total, headings.Length).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
            sheet.Range(header, 1, line, headings.Length).SetAutoFilter();
        }

        sheet.Column(1).Style.DateFormat.Format = report.Grouping switch { ReportGrouping.Hour => "yyyy-mm-dd hh:mm", ReportGrouping.Day => "yyyy-mm-dd", _ => "yyyy-mm" };
        sheet.Column(1).Style.Alignment.SetHorizontal(start).Alignment.SetReadingOrder(rightToLeft ? XLAlignmentReadingOrderValues.RightToLeft : XLAlignmentReadingOrderValues.LeftToRight);
        sheet.Range(header, 2, header, headings.Length).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Column(2).Style.NumberFormat.Format = "0.0";
        sheet.Columns(3, 6).Style.NumberFormat.Format = "0.000";
        sheet.Column(7).Style.NumberFormat.Format = "0.0%";
        if (currencies.Count > 0) sheet.Columns(8, 7 + currencies.Count).Style.NumberFormat.Format = "#,##0.00";
        sheet.Column(1).Width = 22;
        sheet.Columns(2, headings.Length).Width = 16;
        sheet.SheetView.FreezeRows(header);
        sheet.PageSetup.FitToPages(1, 0);
        book.SaveAs(output);
    }
}
