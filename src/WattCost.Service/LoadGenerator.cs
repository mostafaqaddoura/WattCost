namespace WattCost.Service;

/// <summary>Keeps the processor busy during calibration, below the priority of the user's own programs.</summary>
internal sealed class LoadGenerator : IDisposable
{
    private CancellationTokenSource? _stop;

    public void Set(bool busy)
    {
        Dispose();
        if (!busy) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        for (var i = 0; i < Environment.ProcessorCount; i++)
            new Thread(() => Work(token)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Calibration load" }.Start();
    }

    private static void Work(CancellationToken token)
    {
        var x = 1.0;
        while (!token.IsCancellationRequested)
            for (var i = 0; i < 100_000; i++) x = Math.Sqrt(x + i);
        GC.KeepAlive(x);
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
    }
}
