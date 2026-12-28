using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WattCost.Core.Updates;

namespace WattCost.Core.ViewModels;

public enum UpdateStage { None, Checking, Latest, Available, Downloading, Installing, Failed }

public interface IUpdateInstaller
{
    /// <summary>Windows asks for approval, then the installer closes this app, replaces it and opens it again.</summary>
    /// <returns>Only when nothing was installed.</returns>
    Task InstallAsync(string path, string sha256);
}

/// <summary>Looks for a new version once a day, and installs it when the user says so.</summary>
public sealed partial class UpdateViewModel(UpdateChecker checker, UpdatePackage package, IUpdateInstaller installer, IText text, TimeProvider time) : ObservableObject
{
    private static readonly TimeSpan Daily = TimeSpan.FromDays(1), AfterFailure = TimeSpan.FromMinutes(30);
    private ReleaseFile? _file;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(IsDownloading))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(InstallCommand))]
    public partial UpdateStage Stage { get; private set; }
    [ObservableProperty] public partial string Message { get; private set; } = "";
    /// <summary>From 0 to 100.</summary>
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(NewsPage))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial AvailableUpdate? Update { get; private set; }

    public bool HasUpdate => Update is not null;
    public bool IsDownloading => Stage == UpdateStage.Downloading;
    public Uri? NewsPage => Update?.Page;
    private bool IsIdle => Stage is not (UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Installing);

    /// <summary>Looks once a day until cancelled. Being offline is normal here, so it is not reported.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            // Here rather than only once, because right after an update the installer is still closing.
            if (IsIdle) package.CleanUp();
            var reached = !IsIdle || await FindAsync(ct);
            await Task.Delay(reached ? Daily : AfterFailure, time, ct);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CheckAsync(CancellationToken ct)
    {
        (Stage, Message) = (UpdateStage.Checking, text["Update_Checking"]);
        if (!await FindAsync(ct)) (Stage, Message) = (UpdateStage.Failed, text["Update_Offline"]);
        else if (Update is null) (Stage, Message) = (UpdateStage.Latest, text["Update_Latest"]);
    }

    private async Task<bool> FindAsync(CancellationToken ct)
    {
        try
        {
            var update = await checker.CheckAsync(ct);
            ReleaseFile? file = null;
            try { if (update is not null) file = await package.FindAsync(update.Version, ct); }
            // The release can still be downloaded from its page.
            catch (UpdateException) { }
            // The person may have started the update during a daily check.
            if (Stage is UpdateStage.Downloading or UpdateStage.Installing) return true;
            (_file, Update) = (file, update);
            if (update is null) return true;
            (Stage, Message) = (UpdateStage.Available, _file is null ? text.Format("Update_Manual", update.Version) : text.Format("Update_Text", update.Version, Megabytes(_file.Size)));
            return true;
        }
        catch (UpdateException) { return false; }
    }

    private string Megabytes(long bytes) => Math.Max(0.1, bytes / 1e6).ToString(bytes < 10_000_000 ? "N1" : "N0", text.Culture);

    private bool CanInstall => IsIdle && Update is not null && _file is not null;

    [RelayCommand(CanExecute = nameof(CanInstall), IncludeCancelCommand = true)]
    private async Task InstallAsync(CancellationToken ct)
    {
        if (Update is not { } update || _file is not { } file) return;
        try
        {
            (Progress, Stage, Message) = (0, UpdateStage.Downloading, text.Format("Update_Downloading", 0));
            var path = await package.DownloadAsync(update.Version, file, new Progress<double>(ShowProgress), ct);
            (Stage, Message) = (UpdateStage.Installing, text["Update_Installing"]);
            await installer.InstallAsync(path, file.Sha256);
            (Stage, Message) = (UpdateStage.Failed, text["Update_NotInstalled"]);
        }
        catch (UpdateException) { (Stage, Message) = (UpdateStage.Failed, text["Update_Failed"]); }
        catch (OperationCanceledException) { (Stage, Message) = (UpdateStage.Available, text.Format("Update_Text", update.Version, Megabytes(file.Size))); }
    }

    private void ShowProgress(double part)
    {
        // Whole percents only, and none that arrive after the download ended.
        var percent = Math.Floor(part * 100);
        if (Stage != UpdateStage.Downloading || percent <= Progress) return;
        (Progress, Message) = (percent, text.Format("Update_Downloading", percent));
    }
}
