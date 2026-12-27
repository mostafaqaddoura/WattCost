using System.Management;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WattCost.Service.Sensors;

/// <summary>Built-in screen brightness, and whether Windows has switched the screen off.</summary>
internal sealed unsafe partial class Screen : IDisposable
{
    private const string Scope = @"\\.\root\wmi";
    private static volatile bool s_on = true;
    private nint _registration;

    public Screen()
    {
        var parameters = new CallbackParameters { Callback = &OnPowerSetting };
        var consoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        const uint callback = 2;
        if (PowerSettingRegisterNotification(in consoleDisplayState, callback, in parameters, out _registration) != 0) _registration = 0;
    }

    public static bool IsOn => s_on;

    /// <summary>Null when there is no built-in screen or it is not in use, such as with the lid closed.</summary>
    public static int? ReadBrightness()
    {
        var row = Wmi.Query(Scope, "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE").FirstOrDefault();
        return row?.Number("CurrentBrightness");
    }

    public static void SetBrightness(int percent)
    {
        using var searcher = new ManagementObjectSearcher(Scope, "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
        using var results = searcher.Get();
        foreach (ManagementObject item in results)
            using (item)
                item.InvokeMethod("WmiSetBrightness", [0u, (byte)Math.Clamp(percent, 0, 100)]);
    }

    public void Dispose()
    {
        if (_registration != 0) _ = PowerSettingUnregisterNotification(_registration);
        _registration = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnPowerSetting(nint context, uint type, PowerBroadcastSetting* setting)
    {
        // 0 is off, 1 is on, 2 is dimmed.
        if (setting != null && setting->DataLength >= 1) s_on = setting->Data != 0;
        return 0;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingRegisterNotification(in Guid setting, uint flags, in CallbackParameters recipient, out nint handle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingUnregisterNotification(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackParameters
    {
        public delegate* unmanaged[Stdcall]<nint, uint, PowerBroadcastSetting*, uint> Callback;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid Setting;
        public uint DataLength;
        public byte Data;
    }
}
