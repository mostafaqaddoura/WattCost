namespace WattCost.Core.ViewModels;

/// <summary>
/// Tells when the power passes a limit: once per crossing, judged by the average of ten seconds.
/// A single second says little, and a power that swings around the limit would otherwise alert every time.
/// </summary>
public sealed class PowerWatch(TimeProvider time)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    /// <summary>How long the power stays below the limit before passing it counts as new.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromMinutes(1);
    /// <summary>A longer pause between two readings means sleep or a stopped service, so the earlier ones no longer count.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(5);

    private readonly Queue<(long At, double Watts)> _readings = new();
    private long _first;
    private long _last;
    private long? _belowSince;
    private bool _reported;

    /// <summary>Starts again, for example with a new limit.</summary>
    public void Reset()
    {
        Forget();
        _reported = false;
    }

    /// <returns>The average power when it has just passed the limit, otherwise null.</returns>
    public double? Add(double? watts, double limit)
    {
        if (watts is not { } value) { Forget(); return null; }
        var now = time.GetTimestamp();
        if (_readings.Count > 0 && time.GetElapsedTime(_last, now) > Gap) Forget();
        if (_readings.Count == 0) _first = now;
        _last = now;
        _readings.Enqueue((now, value));
        while (time.GetElapsedTime(_readings.Peek().At, now) >= Window) _readings.Dequeue();
        if (time.GetElapsedTime(_first, now) < Window) return null;

        var average = _readings.Average(r => r.Watts);
        if (average < limit)
        {
            _belowSince ??= now;
            if (time.GetElapsedTime(_belowSince.Value, now) >= Rest) _reported = false;
            return null;
        }
        _belowSince = null;
        if (_reported) return null;
        _reported = true;
        return average;
    }

    private void Forget()
    {
        _readings.Clear();
        _belowSince = null;
    }
}
