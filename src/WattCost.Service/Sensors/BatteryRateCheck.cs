namespace WattCost.Service.Sensors;

/// <summary>
/// Corrects batteries that report nonsense while they help the charger. A game can need more power than the charger gives,
/// so the battery adds the rest. Some laptops store that small negative current as a 16-bit number and pass it on without
/// its sign, so -1 A becomes 64 A, or "charging with 740 W" as seen on an MSI GF63. The true value can't be worked out
/// from it exactly, so meanwhile the power comes from how the stored energy changes. One instance for each battery.
/// </summary>
internal sealed class BatteryRateCheck
{
    private const long MaxMilliamps = short.MaxValue;
    private const int Unknown = -1;
    private const double MinSeconds = 15;   // the stored energy moves in steps of about 11 mWh
    private const double WindowSeconds = 40;

    private readonly Queue<(double Seconds, int Energy)> _energy = [];

    /// <param name="rate">Milliwatts, negative while discharging.</param>
    /// <param name="millivolts">-1 when unknown.</param>
    /// <param name="energy">Stored energy in mWh, -1 when unknown.</param>
    /// <returns>Milliwatts, or zero while it is too early to tell.</returns>
    public int Correct(int rate, int millivolts, int energy, double seconds)
    {
        if (millivolts <= 0 || Math.Abs((long)rate) * 1000 <= MaxMilliamps * millivolts)
        {
            _energy.Clear();
            return rate;
        }
        if (energy == Unknown) return 0;
        _energy.Enqueue((seconds, energy));
        while (seconds - _energy.Peek().Seconds > WindowSeconds) _energy.Dequeue();
        var first = _energy.Peek();
        var elapsed = seconds - first.Seconds;
        return elapsed < MinSeconds ? 0 : (int)((energy - first.Energy) * 3600 / elapsed);
    }
}
