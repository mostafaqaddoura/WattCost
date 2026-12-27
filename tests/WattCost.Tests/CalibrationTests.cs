using WattCost.Core.Calibration;
using WattCost.Core.Energy;

namespace WattCost.Tests;

public class CalibrationTests
{
    // A pretend laptop: 7 W without sensors, 4 W more at full brightness, and 0.4 W for each watt the sensors report.
    private int _brightness = 50;
    private CalibrationLoad _load;

    private double Busy => _load == CalibrationLoad.None ? 0 : 40;

    private CalibrationRun Run(Func<int, double> noise, double cpu = 10, int maxSeconds = 4000, bool canDim = true)
    {
        var run = new CalibrationRun(b => _brightness = b, canDim, x => _load = x);
        run.Add(Samples.Plugged());
        for (var i = 0; i < maxSeconds && run.Status.IsRunning; i++)
        {
            var busy = cpu + Busy;
            run.Add(Samples.OnBattery((busy + 5 + 2) * 1.4 + 7 + _brightness * 0.04 + noise(i), busy));
        }
        return run;
    }

    [Fact]
    public void Finds_the_baseline_and_the_screen_curve()
    {
        var run = Run(i => Math.Sin(i / 5.0) * 0.4);

        Assert.Equal(CalibrationState.Done, run.State);
        Assert.Equal(7, run.Result!.BaselineWatts, 0.3);
        Assert.Equal(5, run.Result.Curve.Count);
        Assert.Equal(4, run.Result.Curve[^1].Watts, 0.4);
        Assert.Equal(0.4, run.Result.LoadShare!.Value, 0.03);
        Assert.Equal(7, run.Result.Steps.Count);
        Assert.All(run.Result.Steps, s => Assert.InRange(s.CalculatedWatts / s.BatteryWatts, 0.98, 1.02));
        Assert.Equal((1, 0), (run.Status.Progress, run.Status.SecondsLeft));
        Assert.Equal(CalibrationLoad.None, _load);
    }

    [Fact]
    public void Rejects_noisy_runs() =>
        Assert.Equal(CalibrationFailure.TooNoisy, Run(i => i * 0.08).Failure);

    [Fact]
    public void Works_with_a_battery_that_updates_every_40_seconds() =>
        Assert.Equal(CalibrationState.Done, Run(i => i / 40 % 2 * 0.1).State);

    // As recorded on an MSI GF63: a new value every two seconds, with short bursts of work in between.
    [Fact]
    public void Short_bursts_do_not_disturb_the_result()
    {
        var run = Run(i => i / 2 % 5 * 0.1 + (i % 25 < 4 ? 3 : 0));
        Assert.Equal(CalibrationState.Done, run.State);
        Assert.Equal(7.7, run.Result!.BaselineWatts, 0.4);   // they are really used, so their average belongs to it
    }

    [Fact]
    public void Takes_seventeen_minutes()
    {
        Assert.NotEqual(CalibrationState.Done, Run(i => i % 5 * 0.1, maxSeconds: 1010).State);
        Assert.Equal(CalibrationState.Done, Run(i => i % 5 * 0.1, maxSeconds: 1030).State);
    }

    [Fact]
    public void Works_without_brightness_control()
    {
        var run = Run(i => i % 5 * 0.1, maxSeconds: 1030, canDim: false);
        Assert.Equal(CalibrationState.Done, run.State);
        Assert.Single(run.Result!.Curve);
        Assert.Equal(9.2, run.Result.BaselineWatts, 0.3);
    }

    // The fans start in the middle of the long step and stay on.
    [Fact]
    public void Fans_that_start_under_load_do_not_stop_the_test() =>
        Assert.Equal(CalibrationState.Done, Run(i => i % 5 * 0.1 + (i > 800 ? 4 : 0)).State);

    // The battery reports two seconds after the processor, which spoils single readings but not averages.
    [Fact]
    public void A_late_battery_does_not_disturb_the_result()
    {
        var run = new CalibrationRun(b => _brightness = b, true, x => _load = x);
        var past = new Queue<double>([24, 24]);
        for (var i = 0; run.Status.IsRunning && i < 4000; i++)
        {
            var cpu = 5 + i * 7 % 11 + Busy;
            past.Enqueue((cpu + 5 + 2) * 1.4 + 7 + _brightness * 0.04);
            run.Add(Samples.OnBattery(past.Dequeue(), cpu));
        }
        Assert.Equal(7, run.Result!.BaselineWatts, 0.4);
        Assert.Equal(0.4, run.Result.LoadShare!.Value, 0.03);
    }

    [Fact]
    public void Stops_when_the_screen_stays_off()
    {
        var run = new CalibrationRun(_ => { }, true, _ => { });
        for (var i = 0; i < 60; i++) run.Add(Samples.OnBattery(30) with { DisplayOn = false });
        Assert.Equal(CalibrationFailure.ScreenOff, run.Failure);
    }

    [Fact]
    public void Rejects_a_battery_that_never_updates_its_rate() =>
        Assert.Equal(CalibrationFailure.NoBatteryRate, Run(_ => 0).Failure);

    [Fact]
    public void Stops_when_plugged_in_again()
    {
        var run = Run(i => i * 0.001, maxSeconds: 30);
        run.Add(Samples.Plugged());
        Assert.Equal(CalibrationFailure.PluggedIn, run.Failure);
        Assert.Equal(CalibrationLoad.None, _load);
    }

    [Fact]
    public void Gives_up_when_never_unplugged()
    {
        var run = new CalibrationRun(_ => { }, true, _ => { });
        for (var i = 0; i < 200; i++) run.Add(Samples.Plugged());
        Assert.Equal(CalibrationFailure.TimedOut, run.Failure);
    }

    [Fact]
    public void Applied_result_reproduces_the_measured_power()
    {
        var profile = CalibrationRun.Apply(Samples.Profile, Run(i => Math.Sin(i / 5.0) * 0.1).Result!);
        var p = PowerModel.Calculate(Samples.Plugged(brightness: 100), profile);
        Assert.Equal(11 + 17 * 0.4, p.EstimatedWatts, 0.4);
        Assert.Equal(ValueSource.Calibrated, profile.Board.Source);
    }
}
