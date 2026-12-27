using System.Globalization;
using WattCost.Service.Sensors;

namespace WattCost.Service;

/// <summary>Writes raw sensor values once a second as CSV, for comparing with HWiNFO.</summary>
internal static class Probe
{
    public static void Run(string path, int seconds)
    {
        using var writer = new StreamWriter(path) { AutoFlush = true };
        using var cpu = new CpuSensor();
        using var nvidia = new NvidiaSensor();
        using var battery = new BatterySensor();
        writer.WriteLine($"# cpu={cpu.Name}");
        cpu.ReadAll();
        for (var i = 0; i < seconds; i++)
        {
            Thread.Sleep(1000);
            var values = cpu.ReadAll().Select(s => $"{s.Name}={Format(s.Watts)}")
                .Concat(nvidia.Read().Select(g => $"{g.Name}={Format(g.Watts)}"));
            var b = battery.Read();
            writer.WriteLine($"{DateTime.Now:HH:mm:ss},{string.Join(',', values)},AC={b.AcOnline},Charge={Format(b.ChargeWatts)},Discharge={Format(b.DischargeWatts)},Battery={Format(b.Percent)}%");
        }
    }

    private static string Format(double? value) => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "none";
}
