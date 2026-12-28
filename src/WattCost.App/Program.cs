using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using WattCost.Core.Ipc;

namespace WattCost.App;

public static class Program
{
    public const string BackgroundArgument = "--background";

    /// <summary>Starts a calibration and ends. Run as administrator, which the service requires for it.</summary>
    public const string CalibrateArgument = "--calibrate";

    /// <summary>Followed by the identifier of the user whose usage to show. Run as administrator, like the one above.</summary>
    public const string ChooseAccountArgument = "--choose-profile";

    [STAThread]
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is [CalibrateArgument]) return Ask(s => s.StartCalibrationAsync(CancellationToken.None));
        if (args is [ChooseAccountArgument, var profile]) return Ask(s => s.ChooseAccountAsync(profile, CancellationToken.None));
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // A second start only brings the first one forward.
        var main = AppInstance.FindOrRegisterForKey("main");
        if (!main.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // The main thread has no message loop yet, so hand over from another thread and wait for it.
            Task.Run(async () => await main.RedirectActivationToAsync(activation)).Wait(TimeSpan.FromSeconds(5));
            return 0;
        }

        Application.Start(startup =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(background: args.Contains(BackgroundArgument));
        });
        return 0;
    }

    private static int Ask(Func<PipePowerService, Task> request)
    {
        // Nothing else runs in this process, so waiting here blocks nobody.
        try { request(new PipePowerService()).GetAwaiter().GetResult(); return 0; }
        catch (ServiceException) { return 1; }
    }
}
