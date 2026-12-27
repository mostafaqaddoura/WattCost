using Microsoft.Extensions.Time.Testing;
using WattCost.Core.Energy;

namespace WattCost.Tests;

public class EnergyTests
{
    [Fact]
    public void Wall_power_adds_measured_estimated_and_charger_loss()
    {
        var p = PowerModel.Calculate(Samples.Plugged(charge: 20), Samples.Profile);

        Assert.Equal(37, p.MeasuredWatts, 6);          // 10 cpu + 5 gpu + 20 charging + 2 memory
        Assert.Equal(9, p.EstimatedWatts, 6);          // 6 board + 1 + half of 4 for the screen
        Assert.Equal(46 / 0.8, p.WallWatts, 6);
    }

    [Theory]
    [InlineData(33)]
    [InlineData(18)]   // less than the parts without a sensor are expected to use
    public void On_battery_the_parts_add_up_to_the_battery_sensor(double total)
    {
        var s = Samples.OnBattery(total);
        var p = PowerModel.Calculate(s, Samples.Profile);
        Assert.Equal(total, p.WallWatts, 6);
        Assert.Equal((10.0, 5.0), (p.CpuWatts!.Value, p.GpuWatts));
        Assert.Equal(total, PowerParts.List(s, p).Sum(x => x.Watts ?? 0), 6);
    }

    [Fact]
    public void A_battery_that_helps_the_charger_is_not_drawn_from_the_wall()
    {
        var alone = PowerModel.Calculate(Samples.Plugged(cpu: 70, gpu: 30), Samples.Profile);
        var s = Samples.Plugged(cpu: 70, gpu: 30);
        s = s with { Battery = s.Battery with { DischargeWatts = 10 } };
        var helped = PowerModel.Calculate(s, Samples.Profile);
        Assert.Equal(alone.WallWatts - 10 / 0.8, helped.WallWatts, 6);
        Assert.Contains(PowerParts.List(s, helped), x => x is { Key: PowerParts.Battery, Watts: -10, Source: PartSource.Helping });
    }

    [Fact]
    public void Screen_that_is_off_uses_nothing()
    {
        var p = PowerModel.Calculate(Samples.Plugged() with { DisplayOn = false }, Samples.Profile);
        Assert.Equal(0, p.DisplayWatts);
    }

    [Fact]
    public void Memory_is_estimated_only_without_a_sensor()
    {
        var p = PowerModel.Calculate(Samples.Plugged() with { MemoryWatts = null }, Samples.Profile);
        Assert.False(p.MemoryMeasured);
        Assert.Equal(15, p.MeasuredWatts, 6);
        Assert.Equal(10, p.EstimatedWatts, 6);
    }

    [Fact]
    public void Calibration_narrows_the_margin_and_manual_margin_wins()
    {
        var before = PowerModel.Calculate(Samples.Plugged(), Samples.Profile).MarginPercent;
        var calibrated = Samples.Profile with { Board = new EstimatedPart(6, ValueSource.Calibrated), DisplaySource = ValueSource.Calibrated };
        Assert.True(PowerModel.Calculate(Samples.Plugged(), calibrated).MarginPercent < before);
        Assert.Equal(7, PowerModel.Calculate(Samples.Plugged(), Samples.Profile with { ManualMarginPercent = 7 }).MarginPercent);
    }

    [Fact]
    public void One_hour_of_seconds_adds_up_to_the_power()
    {
        var (time, total) = (new FakeTimeProvider(), 0.0);
        var meter = new EnergyMeter(time);
        var (s, p) = (Samples.Plugged(), PowerModel.Calculate(Samples.Plugged(), Samples.Profile));
        for (var i = 0; i <= 3600; i++)
        {
            total += meter.Add(s, p)?.WallWh ?? 0;
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(p.WallWatts, total, 6);
    }

    [Fact]
    public void Nothing_is_counted_on_battery_or_across_sleep()
    {
        var time = new FakeTimeProvider();
        var meter = new EnergyMeter(time);
        var plugged = Samples.Plugged();
        var power = PowerModel.Calculate(plugged, Samples.Profile);

        Assert.Null(meter.Add(plugged, power));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(meter.Add(Samples.OnBattery(30), power));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(meter.Add(plugged, power));       // just plugged in again
        time.Advance(TimeSpan.FromHours(8));
        Assert.Null(meter.Add(plugged, power));       // asleep all night
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(meter.Add(plugged, power));
    }
}
