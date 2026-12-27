using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WattCost.Service.Sensors;

namespace WattCost.Service;

/// <summary>Reads the sensors once a second. On battery with nobody looking, only the battery itself, to save power.</summary>
internal sealed partial class SamplingWorker(SensorHub hub, PowerEngine engine, ILogger<SamplingWorker> log) : BackgroundService
{
    private const int FlushEveryReads = 15;
    private const int LogErrorEvery = 60;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var (reads, errors) = (0, 0);
        do
        {
            try
            {
                var snapshot = hub.ReadBatteryOnly();
                var full = snapshot.Battery.AcOnline || engine.IsWatched;
                engine.Add(full ? hub.Read() : snapshot, full);
                if (++reads % FlushEveryReads == 0) engine.Flush();
                errors = 0;
            }
            // One failed reading must not end the service. It is logged, and the gap is not counted.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (errors++ % LogErrorEvery == 0) LogReadFailed(log, e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the sensors failed")]
    private static partial void LogReadFailed(ILogger logger, Exception e);
}
