using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;

namespace WattCost.Core.ViewModels;

public sealed record ReportLine(string Time, string Hours, string Measured, string Estimated, string Loss, string Total, string Cost);

public sealed partial class ReportsViewModel(IPowerService service, IAppShell shell, IText text, TimeProvider time) : ObservableObject
{
    private UsageReport? _report;
    private bool _changingRange;

    [ObservableProperty] public partial DateTimeOffset From { get; set; } = time.GetLocalNow().Date;
    [ObservableProperty] public partial DateTimeOffset To { get; set; } = time.GetLocalNow().Date;
    [ObservableProperty] public partial int GroupingIndex { get; set; }
    [ObservableProperty] public partial LoadState State { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial string TotalCost { get; private set; } = "";
    [ObservableProperty] public partial string TotalEnergy { get; private set; } = "";
    [ObservableProperty] public partial string Average { get; private set; } = "";
    [ObservableProperty] public partial string Margin { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ReportLine> Lines { get; private set; } = [];
    [ObservableProperty] public partial string Profile { get; private set; } = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteAllCommand))]
    public partial UsageReport? Report { get; private set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportPdfCommand), nameof(ExportExcelCommand), nameof(DeleteShownCommand))]
    public partial bool CanExport { get; private set; }

    partial void OnFromChanged(DateTimeOffset value) => RangeChanged();
    partial void OnToChanged(DateTimeOffset value) => RangeChanged();
    partial void OnGroupingIndexChanged(int value) => RangeChanged();

    private void RangeChanged()
    {
        if (!_changingRange) LoadCommand.Execute(null);
    }

    /// <param name="range">Today, Week, Month or Year.</param>
    [RelayCommand]
    private Task SelectRangeAsync(string range)
    {
        var today = time.GetLocalNow().Date;
        _changingRange = true;
        (From, GroupingIndex) = range switch
        {
            "Week" => (today.AddDays(-6), (int)ReportGrouping.Day),
            "Month" => (new DateTime(today.Year, today.Month, 1), (int)ReportGrouping.Day),
            "Year" => (new DateTime(today.Year, 1, 1), (int)ReportGrouping.Month),
            _ => (today, (int)ReportGrouping.Hour)
        };
        To = today;
        _changingRange = false;
        return LoadCommand.ExecuteAsync(null);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadAsync(CancellationToken ct)
    {
        var request = new ReportRequest(DateOnly.FromDateTime(From.Date), DateOnly.FromDateTime(To.Date), (ReportGrouping)Math.Clamp(GroupingIndex, 0, 2));
        if (!Validation.IsValid(request)) { Fail(text[request.To < request.From ? "Report_BadRange" : "Report_TooLong"]); return; }
        State = LoadState.Loading;
        try
        {
            var report = await service.GetReportAsync(request, ct);
            // A newer choice was made while this one was loading.
            if (request.From != DateOnly.FromDateTime(From.Date) || request.To != DateOnly.FromDateTime(To.Date) || (int)request.Grouping != GroupingIndex) return;
            Show(report);
        }
        catch (ServiceException) { Fail(text["Status_NoService"]); }
    }

    private void Fail(string message) => (_report, Report, CanExport, Message, State) = (null, null, false, message, LoadState.Error);

    private void Show(UsageReport r)
    {
        string N(double v, string format) => v.ToString(format, text.Culture);
        _report = r;
        Lines = [.. r.Rows.Select(x => new ReportLine(text.RowLabel(x.Start, r.Grouping), N(x.Hours, "N1"), N(x.MeasuredKwh, "N3"), N(x.EstimatedKwh, "N3"),
            N(x.LossKwh, "N3"), N(x.TotalKwh, "N3"), x.Cost is { } cost ? text.Money(cost) : "-"))];
        TotalCost = r.Total.Cost is { } total ? text.Money(total) : text["Price_NotSet"];
        TotalEnergy = text.Kwh(r.Total.TotalKwh);
        Average = text.Watts(r.Total.AverageWatts);
        Margin = "±" + text.Percent(r.Total.MarginPercent);
        IsEmpty = r.Rows.Count == 0;
        CanExport = !IsEmpty;
        Message = "";
        Profile = text.Format("Profile_Name", r.Profile.Name);
        Report = r;
        State = LoadState.Ready;
    }

    /// <summary>Deletes the period on screen, which can differ from dates picked but not loaded yet.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task DeleteShownAsync()
    {
        string Day(DateOnly d) => d.ToString("d MMMM yyyy", text.Culture);
        return _report is { } r ? DeleteAsync(new DeleteRequest(r.Profile.Id, r.From, r.To), "Delete_ShownBody", Day(r.From), Day(r.To), r.Profile.Name) : Task.CompletedTask;
    }

    private bool CanDeleteAll => Report is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteAll))]
    private Task DeleteAllAsync() => _report is { Profile: var p } ? DeleteAsync(DeleteRequest.Everything(p.Id), "Delete_AllBody", p.Name) : Task.CompletedTask;

    private async Task DeleteAsync(DeleteRequest request, string bodyKey, params object[] values)
    {
        if (!await shell.ConfirmDeleteAsync(bodyKey, values)) return;
        try { await service.DeleteRecordsAsync(request, CancellationToken.None); }
        catch (ServiceException) { Message = text["Delete_Failed"]; return; }
        await LoadCommand.ExecuteAsync(null);
        if (State == LoadState.Ready) Message = text["Delete_Done"];
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportPdfAsync() => ExportAsync(new PdfReport());

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportExcelAsync() => ExportAsync(new ExcelReport());

    private async Task ExportAsync(IReportExporter exporter)
    {
        if (_report is not { } report) return;
        try
        {
            var name = $"WattCost {report.From:yyyy-MM-dd} {report.To:yyyy-MM-dd}{exporter.Extension}";
            if (await shell.SaveReportAsync(name, exporter, report)) Message = text["Report_Saved"];
        }
        // Usually the old file is still open in Excel.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = text["Report_SaveFailed"]; }
    }
}
