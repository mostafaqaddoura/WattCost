using System.ComponentModel;
using System.Diagnostics;

namespace WattCost.App.Services;

/// <summary>Starts and stops the measuring service. The installer lets signed-in people do that without administrator approval.</summary>
internal static class ServiceControl
{
    private const string Name = "WattCost";
    private const int AlreadyRunning = 1056, NotStarted = 1062;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public static async Task<bool> StartAsync() => await RunAsync("start") is 0 or AlreadyRunning;

    public static async Task<bool> StopAsync() => await RunAsync("stop") is 0 or NotStarted;

    private static async Task<int> RunAsync(string command)
    {
        const int failed = -1;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), (string[])[command, Name]) { UseShellExecute = false, CreateNoWindow = true });
            if (process is null) return failed;
            using var timeout = new CancellationTokenSource(Limit);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or OperationCanceledException) { Log.Error(e); return failed; }
    }
}
