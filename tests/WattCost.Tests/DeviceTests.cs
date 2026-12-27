using System.Net;
using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Storage;
using WattCost.Service.Sensors;

namespace WattCost.Tests;

public class DeviceTests
{
    [Theory]
    [InlineData("Intel(R) Core(TM) i5-10500H CPU @ 2.50GHz", "Intel Core i5-10500H")]
    [InlineData("AMD Ryzen 7 5800X 8-Core Processor             ", "AMD Ryzen 7 5800X")]
    [InlineData("", "")]
    public void Processor_names_lose_their_noise(string raw, string clean) => Assert.Equal(clean, DeviceInfo.CleanProcessorName(raw));

    [Fact]
    public void Laptop_shows_its_model_and_pc_shows_its_motherboard()
    {
        Assert.Equal("MSI GF63 Thin 10SC", Samples.Laptop.DisplayName);
        var pc = Samples.Laptop with { IsLaptop = false, Manufacturer = "ASUSTeK COMPUTER INC.", Model = "System Product Name", BoardName = "PRIME B550M-A" };
        Assert.Equal("ASUS PRIME B550M-A", pc.DisplayName);
        Assert.Equal("PC", (pc with { BoardName = "Default string" }).DisplayName);
    }

    [Fact]
    public async Task Exact_board_match_wins()
    {
        var client = Client("""[{"model_name":"MS-15SK","short_idle_watts":"5.8","long_idle_watts":"1.3"},{"model_name":"MS-16R5","short_idle_watts":"6.0","long_idle_watts":"2.0"}]""");
        var result = await client.FindScreenAsync(Samples.Laptop, TestContext.Current.CancellationToken);
        Assert.Equal(new ScreenLookup(4.0, "MS-16R5", 1), result);
    }

    [Fact]
    public async Task Falls_back_to_the_middle_of_similar_laptops()
    {
        var rows = string.Join(',', Enumerable.Range(1, 5).Select(i => $$"""{"model_name":"X{{i}}","short_idle_watts":"{{i + 1}}","long_idle_watts":"1"}"""));
        var result = await Client($"[{rows}]").FindScreenAsync(Samples.Laptop, TestContext.Current.CancellationToken);
        Assert.Equal(new ScreenLookup(3, null, 5), result);
    }

    [Fact]
    public async Task Bad_answer_is_reported_as_a_connection_problem() =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Client("<html>").FindScreenAsync(Samples.Laptop, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData(0.1)]
    [InlineData(30)]
    public void Odd_online_values_stay_within_limits(double watts)
    {
        var p = Estimates.WithScreen(Estimates.ForCategory(Samples.Laptop), Samples.Laptop, watts);
        Assert.InRange(p.DisplayWatts(100, true), 3, 10);
        Assert.Equal(ValueSource.EnergyStar, p.DisplaySource);
    }

    // Recorded on an MSI GF63 on its charger, with the processor and graphics card busy.
    [Fact]
    public void A_battery_that_loses_the_minus_sign_is_corrected()
    {
        var check = new BatteryRateCheck();
        Assert.Equal(23495, check.Correct(23495, 12481, 27520, 0));
        Assert.Equal(0, check.Correct(735642, 12481, 27520, 1));
        Assert.Equal(0, check.Correct(734456, 11799, 27508, 6));
        Assert.InRange(check.Correct(743759, 11953, 27474, 17), -12000, -8000);
        Assert.Equal(6806, check.Correct(6806, 11979, 27474, 18));
        Assert.Equal(-65000, check.Correct(-65000, 11500, 27000, 19));
        Assert.Equal(0, check.Correct(735642, 12481, 27000, 20));   // starts from the beginning
        Assert.False(BatterySensor.Convert(true, true, true, 46000, 27000, -10000).Charging);
    }

    [Fact]
    public void Battery_rate_is_split_and_unknown_stays_unknown()
    {
        Assert.Equal(25, BatterySensor.Convert(true, true, true, 50000, 25000, 25000).ChargeWatts);
        Assert.Equal(18.5, BatterySensor.Convert(false, true, false, 50000, 25000, -18500).DischargeWatts);
        Assert.Null(BatterySensor.Convert(false, true, false, 50000, 25000, int.MinValue).DischargeWatts);
        Assert.False(BatterySensor.Convert(true, false, false, 0, 0, 0).Present);
    }

    [Fact]
    public void Bad_values_from_outside_are_refused()
    {
        Assert.True(Validation.IsValid(new Price(1.25m, "EGP")));
        Assert.False(Validation.IsValid(new Price(-1, "EGP")));
        Assert.False(Validation.IsValid(new Price(1, "")));
        Assert.True(Validation.IsValid(Samples.Profile));
        Assert.False(Validation.IsValid(Samples.Profile with { SupplyEfficiency = 0 }));
        Assert.False(Validation.IsValid(Samples.Profile with { OtherWatts = double.NaN }));
    }

    private static EnergyStarClient Client(string json) => new(new HttpClient(new Fake(json)));

    private sealed class Fake(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
