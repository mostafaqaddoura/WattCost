using WattCost.Core.Energy;
using WattCost.Core.Sensing;

namespace WattCost.Core.Calibration;

public enum CalibrationState { WaitingForUnplug, Settling, Measuring, Done, Failed, Cancelled }

public enum CalibrationFailure { None, NoBatteryRate, NoCpuSensor, PluggedIn, BatteryLow, TooNoisy, TimedOut, ScreenOff }

/// <summary>What the computer is kept busy with during a step.</summary>
public enum CalibrationLoad { None, Processor, ProcessorAndGraphics }

public sealed record CalibrationStatus(CalibrationState State, CalibrationFailure Failure, double Progress, int? Brightness, CalibrationLoad Load, int SecondsLeft)
{
    public bool IsRunning => State is CalibrationState.WaitingForUnplug or CalibrationState.Settling or CalibrationState.Measuring;
}

/// <param name="BaselineWatts">Everything without a sensor at rest, with the screen at its dimmest.</param>
/// <param name="LoadShare">Extra watts for each watt the sensors report. Null when the load made too little difference to tell.</param>
public sealed record CalibrationResult(double BaselineWatts, IReadOnlyList<BrightnessPoint> Curve, double? LoadShare, IReadOnlyList<CalibrationStep> Steps);

/// <summary>Average watts of one step.</summary>
/// <param name="SensorWatts">Processor, memory and graphics.</param>
/// <param name="BatteryWatts">The whole laptop, from the battery's own sensor.</param>
/// <param name="CalculatedWatts">The whole laptop as WattCost calculates it with the new values.</param>
public sealed record CalibrationStep(int? Brightness, CalibrationLoad Load, double SensorWatts, double BatteryWatts, double CalculatedWatts);

/// <summary>The last finished calibration, for showing its averages.</summary>
public sealed record CalibrationReport(DateTimeOffset Time, IReadOnlyList<CalibrationStep> Steps);

/// <summary>
/// Measures what the parts without sensors use. On battery, the battery's own sensor gives the whole laptop. The rest is
/// what the processor, memory and graphics sensors do not explain: a fixed part, the screen, and a part that grows with
/// load (voltage converters and fans). So it measures at rest at several brightness levels, then with the processor and
/// graphics card busy.
/// Works with averages over minutes: the battery reports a moment later than the processor, which cancels out in an
/// average but not in single readings. Call <see cref="Add"/> once a second.
/// </summary>
public sealed class CalibrationRun
{
    private static readonly int[] BrightnessLevels = [0, 25, 50, 75, 100];
    private const int MaxExtraMeasureSeconds = 120;
    private const int UnplugSeconds = 180;
    private const int MaxScreenOffSeconds = 30;
    private const int MaxRetries = 2;
    private const int MinBatteryPercent = 25;
    private const double MaxDriftWatts = 2.5;
    private const double MaxDriftShare = 0.08;
    private const double MinLoadWatts = 5;
    private const double MaxLoadShare = 1.5;
    private const double MaxBaselineWatts = 80;

    // Only to compare the two halves of one step before the real share is known.
    private const double RoughLoadShare = 0.3;

    // Batteries refresh their rate only every few seconds, so one repeated value is not yet a measurement.
    // A slow battery gets more time, and then two values are enough: the second one was measured during this step.
    private const int MinDistinctRates = 3;
    private const int MinDistinctRatesSlow = 2;

    private readonly Action<int> _setBrightness;
    private readonly Action<CalibrationLoad> _setLoad;
    private readonly List<Step> _steps;
    private readonly List<(Step Step, double Total, double Sensors)> _results = [];
    private readonly List<(double Total, double Sensors)> _samples = [];
    private readonly HashSet<double> _rates = [];
    private int _index;
    private int _seconds;
    private int _retries;
    private int _screenOffSeconds;

    /// <param name="Brightness">Null when it cannot be changed.</param>
    private sealed record Step(int? Brightness, CalibrationLoad Load, int Settle, int Measure)
    {
        public int Seconds => Settle + Measure;
    }

    /// <param name="setLoad">Keeps the computer busy. Called with none whenever the run ends.</param>
    public CalibrationRun(Action<int> setBrightness, bool canSetBrightness, Action<CalibrationLoad> setLoad)
    {
        (_setBrightness, _setLoad) = (setBrightness, setLoad);
        // Seventeen minutes in total. The load comes last, because the laptop stays warm afterwards.
        // Fans follow the temperature, so everything runs at once for four minutes before anything is measured.
        _steps = canSetBrightness
            ? [.. BrightnessLevels.Select(b => new Step(b, CalibrationLoad.None, 15, 75))]
            : [new Step(null, CalibrationLoad.None, 15, 435)];
        var dimmest = _steps[0].Brightness;
        _steps.AddRange([new Step(dimmest, CalibrationLoad.ProcessorAndGraphics, 240, 240), new Step(dimmest, CalibrationLoad.Processor, 15, 75)]);
    }

    public CalibrationState State { get; private set; } = CalibrationState.WaitingForUnplug;
    public CalibrationFailure Failure { get; private set; }
    public CalibrationResult? Result { get; private set; }

    public CalibrationStatus Status
    {
        get
        {
            var active = State is CalibrationState.Settling or CalibrationState.Measuring;
            var total = _steps.Sum(s => s.Seconds);
            var done = _steps.Take(_index).Sum(s => s.Seconds)
                + (active ? Math.Min(_steps[_index].Seconds, _seconds + (State == CalibrationState.Measuring ? _steps[_index].Settle : 0)) : 0);
            return new(State, Failure, State == CalibrationState.Done ? 1 : (double)done / total,
                active ? _steps[_index].Brightness : null, active ? _steps[_index].Load : CalibrationLoad.None, State == CalibrationState.Done ? 0 : total - done);
        }
    }

    public void Cancel()
    {
        if (Status.IsRunning) End(CalibrationState.Cancelled);
    }

    public void Add(SensorSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!Status.IsRunning) return;
        _seconds++;

        if (State == CalibrationState.WaitingForUnplug)
        {
            if (s.Battery.AcOnline) { if (_seconds > UnplugSeconds) Fail(CalibrationFailure.TimedOut); return; }
            StartStep();
            return;
        }

        if (s.Battery.AcOnline) { Fail(CalibrationFailure.PluggedIn); return; }
        if (s.Battery.Percent < MinBatteryPercent) { Fail(CalibrationFailure.BatteryLow); return; }

        if (!s.DisplayOn)
        {
            // A dark screen uses nothing, so this step starts again when it is back.
            if (++_screenOffSeconds > MaxScreenOffSeconds) Fail(CalibrationFailure.ScreenOff); else StartStep();
            return;
        }

        if (State == CalibrationState.Settling)
        {
            if (_seconds < _steps[_index].Settle) return;
            (State, _seconds) = (CalibrationState.Measuring, 0);
            return;
        }
        Measure(s);
    }

    private void Measure(SensorSnapshot s)
    {
        if (s.CpuPackageWatts is not { } cpu) { if (_seconds > 10 && _samples.Count == 0) Fail(CalibrationFailure.NoCpuSensor); return; }
        if (s.Battery.DischargeWatts is > 0 and var rate)
        {
            _rates.Add(rate);
            _samples.Add((rate, cpu + (s.MemoryWatts ?? 0) + s.Gpus.Sum(g => g.Watts ?? 0)));
        }
        var step = _steps[_index];
        if (_seconds < step.Measure) return;
        if (_rates.Count < MinDistinctRates)
        {
            if (_seconds < step.Measure + MaxExtraMeasureSeconds) return;
            if (_rates.Count < MinDistinctRatesSlow) { Fail(CalibrationFailure.NoBatteryRate); return; }
        }

        // Fans that start in the middle add a few watts, which is little compared with the power under load.
        if (Drift() > Math.Max(MaxDriftWatts, MaxDriftShare * _samples.Average(x => x.Total)))
        {
            if (++_retries > MaxRetries) { Fail(CalibrationFailure.TooNoisy); return; }
            StartStep();
            return;
        }

        _results.Add((step, _samples.Average(x => x.Total), _samples.Average(x => x.Sensors)));
        if (_index + 1 == _steps.Count) { Finish(); return; }
        _index++;
        _retries = 0;
        StartStep();
    }

    // Something without a sensor that changes in the middle, such as a drive copying files, makes the two halves differ.
    private double Drift()
    {
        double Rest(IEnumerable<(double Total, double Sensors)> part) => part.Average(x => x.Total - x.Sensors * (1 + RoughLoadShare));
        var half = _samples.Count / 2;
        return half == 0 ? 0 : Math.Abs(Rest(_samples.Take(half)) - Rest(_samples.Skip(half)));
    }

    private void StartStep()
    {
        (State, _seconds) = (CalibrationState.Settling, 0);
        _samples.Clear();
        _rates.Clear();
        var step = _steps[_index];
        _setLoad(step.Load);
        // Last, because Windows applies the brightness saved in a power plan whenever the plan changes.
        if (step.Brightness is { } brightness) _setBrightness(brightness);
    }

    private void Finish()
    {
        // The steps at the same brightness differ only in load. Their slope is the total for each watt the sensors report.
        var line = _results.Where(r => r.Step.Brightness == _steps[0].Brightness).ToList();
        var (x, y) = (line.Average(r => r.Sensors), line.Average(r => r.Total));
        double? share = line.Max(r => r.Sensors) - line.Min(r => r.Sensors) < MinLoadWatts ? null
            : Math.Max(0, line.Sum(r => (r.Sensors - x) * (r.Total - y)) / line.Sum(r => (r.Sensors - x) * (r.Sensors - x)) - 1);

        var rest = _results.Where(r => r.Step.Load == CalibrationLoad.None).Select(r => (r.Step.Brightness, Watts: r.Total - r.Sensors * (1 + (share ?? 0)))).ToList();
        if (share > MaxLoadShare || rest[0].Watts is <= 0 or > MaxBaselineWatts) { Fail(CalibrationFailure.TooNoisy); return; }

        // A brighter screen never uses less, so a small dip is measurement noise.
        var curve = new List<BrightnessPoint>();
        var highest = 0.0;
        foreach (var (brightness, watts) in rest)
        {
            highest = Math.Max(highest, watts - rest[0].Watts);
            curve.Add(new BrightnessPoint(brightness ?? 0, Math.Round(highest, 2)));
        }
        var steps = _results.Select(r => new CalibrationStep(r.Step.Brightness, r.Step.Load, r.Sensors, r.Total,
            rest[0].Watts + (curve.Find(c => c.Percent == r.Step.Brightness)?.Watts ?? 0) + r.Sensors * (1 + (share ?? 0)))).ToList();
        Result = new CalibrationResult(Math.Round(rest[0].Watts, 2), curve, share is { } value ? Math.Round(value, 3) : null, steps);
        End(CalibrationState.Done);
    }

    private void Fail(CalibrationFailure failure)
    {
        Failure = failure;
        End(CalibrationState.Failed);
    }

    private void End(CalibrationState state)
    {
        State = state;
        _setLoad(CalibrationLoad.None);
    }

    /// <summary>Puts a result into the profile. The screen's own minimum can't be separated, so its typical value is kept.</summary>
    public static DeviceProfile Apply(DeviceProfile profile, CalibrationResult result)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(result);
        var floor = Math.Round(Math.Min(profile.DisplayFloor.Watts, result.BaselineWatts / 2), 2);
        var hasCurve = result.Curve.Count > 1;
        return profile with
        {
            Board = new EstimatedPart(Math.Round(result.BaselineWatts - floor, 2), ValueSource.Calibrated),
            LoadShare = result.LoadShare ?? profile.LoadShare,
            DisplayFloor = new EstimatedPart(floor, hasCurve ? ValueSource.Calibrated : profile.DisplayFloor.Source),
            DisplayCurve = hasCurve ? result.Curve : profile.DisplayCurve,
            DisplaySource = hasCurve ? ValueSource.Calibrated : profile.DisplaySource,
            // Without a memory sensor, memory is already inside the baseline.
            Memory = profile.Memory with { Watts = 0, Source = ValueSource.Calibrated }
        };
    }
}
