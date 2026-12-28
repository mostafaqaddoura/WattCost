using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Storage.Pickers;
using WattCost.App.Services;
using WattCost.App.Views;
using WattCost.Core;
using WattCost.Core.Calibration;
using WattCost.Core.Device;
using WattCost.Core.Ipc;
using WattCost.Core.Reports;
using WattCost.Core.Updates;
using WattCost.Core.ViewModels;

namespace WattCost.App;

/// <summary>Creates everything once and owns the windows and the tray icon. Closing the windows leaves the app beside the clock until the user exits it.</summary>
public sealed partial class App : Application, IAppShell, IUpdateInstaller, IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "WattCost";

    private readonly bool _background;
    private readonly Preferences _preferences = new();
    private readonly AppText _text;
    private readonly PipePowerService _service = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly CancellationTokenSource _closing = new();
    private readonly Notifier _notifier = new();
    private readonly GraphicsLoad _graphicsLoad = new();
    private TrayIcon? _tray;
    private DispatcherQueue? _ui;
    private MainWindow? _main;
    private WidgetWindow? _widget;

    public App(bool background)
    {
        _background = background;
        if (_preferences.Current.Language.Length > 0)
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = _preferences.Current.Language;
        InitializeComponent();
        UnhandledException += (_, e) => Log.Error(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Log.Error(x); };
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error(e.Exception);

        _text = new AppText(_preferences.Current.Language);
        Live = new LiveViewModel(_service, _text);
        Reports = new ReportsViewModel(_service, this, _text, TimeProvider.System);
        Device = new DeviceViewModel(_service, new EnergyStarClient(_http), _preferences, this, _text);
        Alerts = new AlertsViewModel(_preferences, new AlertStore(), _text, TimeProvider.System);
        var version = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);
        var checker = new UpdateChecker(_http, Repository(), new Version(version.Major, version.Minor, version.Build));
        Settings = new SettingsViewModel(_service, _preferences, this, _text, checker);
        Updates = new UpdateViewModel(checker, new UpdatePackage(_http, Repository(), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..")), UpdateFolder), this, _text, TimeProvider.System);
    }

    public static new App Current => (App)Application.Current;

    internal AppText Text => _text;
    internal LiveViewModel Live { get; }
    internal ReportsViewModel Reports { get; }
    internal DeviceViewModel Device { get; }
    internal AlertsViewModel Alerts { get; }
    internal SettingsViewModel Settings { get; }
    internal UpdateViewModel Updates { get; }

    private static string UpdateFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WattCost", "update");
    internal Preferences UserPreferences => _preferences;

    private static string Repository() => typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "GitHubRepository")?.Value ?? "";

    // Starting with Windows is on by default, but only for an installed copy and only until the user decides.
    private void SetStartupOnce()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar;
        if (_preferences.Current.StartupWasSet || Environment.ProcessPath?.StartsWith(programs, StringComparison.OrdinalIgnoreCase) != true) return;
        StartsWithWindows = true;
        _preferences.Save(_preferences.Current with { StartupWasSet = true });
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ui = DispatcherQueue.GetForCurrentThread();
        AppInstance.GetCurrent().Activated += (_, _) => _ui.TryEnqueue(() => ShowMain());
        _notifier.Clicked += (_, _) => _ui.TryEnqueue(() => ShowMain("Alerts"));
        _notifier.Start();
        Alerts.Raised += (_, alert) => _notifier.Show(alert.Title, alert.Body);
        Live.PropertyChanged += OnLiveChanged;
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WattCost.ico"), _text.IsArabic, () => ShowMain(), Quit, TrayMenu);

        SetStartupOnce();
        ApplyWidget();
        if (!_background) ShowMain();
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            // After "Exit and stop measuring", opening the app starts measuring again. Without effect when it already runs.
            _ = ServiceControl.StartAsync();
            var live = Live.RunAsync(_closing.Token);
            await Device.LookUpFirstTimeAsync(_closing.Token);
            await Updates.RunAsync(_closing.Token);
            await live;
        }
        catch (OperationCanceledException) { /* Closing. */ }
        catch (Exception e) { Log.Error(e); throw; }
    }

    private async void OnLiveChanged(object? sender, PropertyChangedEventArgs e)
    {
        try
        {
            if (e.PropertyName == nameof(LiveViewModel.Latest) && Live.Latest is { } latest) Alerts.Check(latest);
            if (e.PropertyName is nameof(LiveViewModel.Latest) or nameof(LiveViewModel.Status))
            {
                _tray?.SetTip(TrayTip());
                _graphicsLoad.Set(Live is { State: LoadState.Ready, Calibration: { IsRunning: true, Load: CalibrationLoad.ProcessorAndGraphics } });
            }
            if (e.PropertyName == nameof(LiveViewModel.Calibration)) await Device.UpdateCalibrationAsync(Live.Calibration, _closing.Token);
        }
        catch (Exception x) when (x is OperationCanceledException or System.Runtime.InteropServices.COMException) { Log.Error(x); }
    }

    private string TrayTip() => Live.State != LoadState.Ready ? $"WattCost\n{Live.Status}"
        : Live.IsCounting ? $"WattCost: {Live.Watts}\n{_text["Tray_Today"]}: {Live.TodayCost}"
        : $"WattCost: {Live.Watts}\n{Live.Status}\n{_text["Tray_Today"]}: {Live.TodayCost}";

    private TrayItem[] TrayMenu() =>
    [
        new(_text["Tray_Open"], () => ShowMain()),
        new(_text["Tray_Reports"], () => ShowMain("Reports")),
        new(_text["Tray_Alerts"], () => ShowMain("Alerts")),
        new(_text["Tray_Settings"], () => ShowMain("Settings")),
        new(null),
        new(_text["Tray_Widget"], ToggleWidget, _widget is not null),
        new(_text["Tray_Startup"], () => StartsWithWindows = !StartsWithWindows, StartsWithWindows),
        new(null),
        new(_text["Tray_Exit"], Quit),
        new(_text["Tray_ExitAll"], QuitCompletely)
    ];

    private void ToggleWidget()
    {
        _preferences.Save(_preferences.Current with { ShowWidget = _widget is null });
        ApplyWidget();
    }

    internal void ShowMain(string page = "")
    {
        if (_main is null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) => _main = null;
            ApplyTheme(_preferences.Current.Theme);
        }
        if (page.Length > 0) _main.GoTo(page);
        _main.BringForward();
    }

    public void ApplyWidget()
    {
        if (!_preferences.Current.ShowWidget) { _widget?.Close(); return; }
        if (_widget is null)
        {
            _widget = new WidgetWindow();
            _widget.Closed += (_, _) => _widget = null;
            ApplyTheme(_preferences.Current.Theme);
        }
        _widget.Apply(_preferences.Current);
    }

    private async void QuitCompletely()
    {
        try
        {
            if (await ServiceControl.StopAsync()) Quit();
            else _notifier.Show(_text["StopFailed_Title"], _text["StopFailed_Body"]);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Error(e); }
    }

    // Only the app ends. The service keeps counting.
    private void Quit()
    {
        Dispose();
        Exit();
    }

    public void ApplyTheme(string theme)
    {
        var value = Enum.TryParse<ElementTheme>(theme, out var t) ? t : ElementTheme.Default;
        foreach (var window in new Window?[] { _main, _widget })
            if (window?.Content is FrameworkElement root) root.RequestedTheme = value;
        // The minimize and close buttons are drawn by Windows and do not follow the page's theme by themselves.
        if (_main is not null)
            _main.AppWindow.TitleBar.PreferredTheme = value switch
            {
                ElementTheme.Light => TitleBarTheme.Light,
                ElementTheme.Dark => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode
            };
    }

    public bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunName, $"\"{Environment.ProcessPath}\" {Program.BackgroundArgument}");
            else key.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

    public async Task<bool> SaveReportAsync(string suggestedName, IReportExporter exporter, UsageReport report)
    {
        ArgumentNullException.ThrowIfNull(exporter);
        if (_main is null) return false;
        var picker = new FileSavePicker(_main.AppWindow.Id) { SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName), DefaultFileExtension = exporter.Extension };
        picker.FileTypeChoices.Add(exporter.Extension.TrimStart('.').ToUpperInvariant(), [exporter.Extension]);
        if (await picker.PickSaveFileAsync() is not { Path: { Length: > 0 } path }) return false;

        await Task.Run(() =>
        {
            // Finish the file in memory first, so a failure never leaves half a report over an older one.
            using var memory = new MemoryStream();
            exporter.Write(report, _text, memory);
            File.WriteAllBytes(path, memory.ToArray());
        });
        return true;
    }

    public Task<bool> ConfirmAsync(string titleKey, string bodyKey, string actionKey) =>
        AskAsync(_text[titleKey], _text[bodyKey], _text[actionKey], ContentDialogButton.Primary);

    public Task<bool> ConfirmDeleteAsync(string bodyKey, params object[] values) =>
        AskAsync(_text["Delete_Title"], _text.Format(bodyKey, values), _text["Delete_Action"], ContentDialogButton.Close);

    private async Task<bool> AskAsync(string title, string body, string action, ContentDialogButton defaultButton)
    {
        if (_main?.Content is not FrameworkElement root) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.RequestedTheme,
            FlowDirection = root.FlowDirection,
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = _text["Action_Cancel"],
            DefaultButton = defaultButton
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public Task<AdminResult> StartCalibrationAsync() => RunAsAdministratorAsync(Program.CalibrateArgument);

    public Task<AdminResult> ChooseAccountAsync(string profileId) => RunAsAdministratorAsync($"{Program.ChooseAccountArgument} {profileId}");

    private async Task<AdminResult> RunAsAdministratorAsync(string arguments)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = true, Verb = "runas" };
            using var process = Process.Start(start);
            if (process is null) return AdminResult.Failed;
            await process.WaitForExitAsync(_closing.Token);
            return process.ExitCode == 0 ? AdminResult.Done : AdminResult.Failed;
        }
        catch (Win32Exception e)
        {
            const int cancelledByUser = 1223;
            if (e.NativeErrorCode == cancelledByUser) return AdminResult.Declined;
            Log.Error(e);
            return AdminResult.Failed;
        }
    }

    public async Task InstallAsync(string path, string sha256)
    {
        try
        {
            // Held open until the installer ends, so that the file Windows asks about is the one that was checked.
            using var file = await Task.Run(() => UpdatePackage.OpenChecked(path, sha256), _closing.Token);
            // The installer itself asks for approval. That way it can open the app again as this user, not as the administrator.
            using var process = Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /FROMAPP=1") { UseShellExecute = true });
            if (process is not null) await process.WaitForExitAsync(_closing.Token);
        }
        catch (Win32Exception e) { Log.Error(e); }
    }

    public void Restart()
    {
        _tray?.Dispose();
        AppInstance.Restart("");
    }

    public void Dispose()
    {
        if (_closing.IsCancellationRequested) return;
        _closing.Cancel();
        _tray?.Dispose();
        _graphicsLoad.Dispose();
        _notifier.Dispose();
        _http.Dispose();
        _closing.Dispose();
    }
}
