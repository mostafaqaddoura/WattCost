using WattCost.Core.Device;
using WattCost.Core.Ipc;

namespace WattCost.Service.Sensors;

/// <summary>Finds out what hardware this is, and why a battery sensor may be missing.</summary>
internal static class DeviceScanner
{
    private const string Cim = @"\\.\root\cimv2";
    private const string WmiRoot = @"\\.\root\wmi";
    private const string Storage = @"\\.\root\microsoft\windows\storage";
    private static readonly int[] PortableChassis = [8, 9, 10, 11, 14, 30, 31, 32];

    public static DeviceInfo Scan()
    {
        var system = Wmi.Query(Cim, "SELECT Manufacturer, Model, PCSystemType FROM Win32_ComputerSystem").FirstOrDefault() ?? [];
        var board = Wmi.Query(Cim, "SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault() ?? [];
        var chassis = Wmi.Query(Cim, "SELECT ChassisTypes FROM Win32_SystemEnclosure")
            .SelectMany(r => r.GetValueOrDefault("ChassisTypes") as ushort[] ?? []);
        var laptop = system.Number("PCSystemType") == 2 || chassis.Any(c => PortableChassis.Contains(c));

        // Media type 4 is a solid state drive, 3 a hard drive. USB drives (bus 7) come and go.
        var drives = Wmi.Query(Storage, "SELECT MediaType, BusType FROM MSFT_PhysicalDisk").Where(d => d.Number("BusType") != 7).ToList();

        return new DeviceInfo(
            (laptop ? system : board).Text("Manufacturer"), system.Text("Model"), board.Text("Product"),
            DeviceInfo.CleanProcessorName(Wmi.Query(Cim, "SELECT Name FROM Win32_Processor").FirstOrDefault()?.Text("Name") ?? ""),
            laptop,
            Wmi.Query(Cim, "SELECT Capacity FROM Win32_PhysicalMemory").Count,
            drives.Count(d => d.Number("MediaType") == 4), drives.Count(d => d.Number("MediaType") == 3),
            NvidiaCard() is not null || HasOtherDiscreteGpu(),
            laptop ? ScreenInches() : null);
    }

    public static (string DeviceId, string Name)? NvidiaCard() =>
        Cards().FirstOrDefault(c => c.Text("PNPDeviceID").StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase)) is { } card
            ? (card.Text("PNPDeviceID"), card.Text("Name")) : null;

    public static bool HasOtherDiscreteGpu() => Cards().Any(c => OtherGpuSensor.IsDiscrete(c.Text("Name")));

    public static SensorIssue FindBatteryIssue()
    {
        var battery = Wmi.Query(Cim, @"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'ACPI\\PNP0C0A%'").FirstOrDefault();
        const int disabled = 22;
        return battery?.Number("ConfigManagerErrorCode") switch
        {
            null or 0 => SensorIssue.BatteryNotFound,
            disabled => SensorIssue.BatteryDisabled,
            _ => SensorIssue.BatteryDriverError
        };
    }

    private static List<Dictionary<string, object?>> Cards() => Wmi.Query(Cim, "SELECT Name, PNPDeviceID FROM Win32_VideoController");

    private static double? ScreenInches()
    {
        const uint builtIn = 0x80000000;
        var internalNames = Wmi.Query(WmiRoot, "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams")
            .Where(r => r.GetValueOrDefault("VideoOutputTechnology") is uint t && (t == builtIn || t is 6 or 11 or 13))
            .Select(r => r.Text("InstanceName")).ToHashSet();
        var size = Wmi.Query(WmiRoot, "SELECT InstanceName, MaxHorizontalImageSize, MaxVerticalImageSize FROM WmiMonitorBasicDisplayParams")
            .FirstOrDefault(r => internalNames.Contains(r.Text("InstanceName")));
        if (size is null) return null;
        var (w, h) = (size.Number("MaxHorizontalImageSize"), size.Number("MaxVerticalImageSize"));
        return w > 0 && h > 0 ? Math.Round(Math.Sqrt(w * w + h * h) / 2.54, 1) : null;
    }
}
