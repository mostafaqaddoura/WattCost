using System.Runtime.InteropServices;
using System.Text;
using WattCost.Core.Sensing;

namespace WattCost.Service.Sensors;

/// <summary>
/// Reads board power from the NVIDIA driver (NVML), the same source nvidia-smi uses.
/// Constant polling would keep a laptop's card awake and raise the very power being measured, so when the card is idle
/// this lets go of it for a while and asks Windows whether it went to sleep.
/// </summary>
internal sealed partial class NvidiaSensor(string? laptopDeviceId = null, string laptopCardName = "NVIDIA GPU") : IDisposable
{
    private const int IdleReadsBeforeRelease = 10;
    private const int ReleasedReads = 20;

    private bool _open;
    private int _idleReads;
    private int _releasedReads;
    private List<GpuReading> _lastReading = [];

    public bool TryOpen()
    {
        if (_open) return true;
        try { _open = nvmlInit_v2() == 0; }
        catch (DllNotFoundException) { _open = false; }
        return _open;
    }

    public IReadOnlyList<GpuReading> Read()
    {
        if (laptopDeviceId is null) return ReadCards();

        // Asked before every read, because reading a sleeping card would wake it.
        if (DevicePower.IsAsleep(laptopDeviceId))
        {
            Dispose();
            (_idleReads, _releasedReads) = (0, 0);
            return _lastReading = [new GpuReading(laptopCardName, 0, true)];
        }
        // Released but still awake: something else is using it. Keep the last idle value until the next look.
        if (!_open && _releasedReads > 0 && _releasedReads-- > 0 && _lastReading is [{ Asleep: false }, ..]) return _lastReading;

        _lastReading = ReadCards();
        if (_idleReads >= IdleReadsBeforeRelease)
        {
            Dispose();
            (_idleReads, _releasedReads) = (0, ReleasedReads);
        }
        return _lastReading;
    }

    private List<GpuReading> ReadCards()
    {
        if (!TryOpen() || nvmlDeviceGetCount_v2(out var count) != 0) return [];
        var list = new List<GpuReading>();
        for (uint i = 0; i < count; i++)
        {
            if (nvmlDeviceGetHandleByIndex_v2(i, out var device) != 0) continue;
            double? watts = nvmlDeviceGetPowerUsage(device, out var milliwatts) == 0 ? milliwatts / 1000.0 : null;
            _idleReads = nvmlDeviceGetUtilizationRates(device, out var use) == 0 && use.Gpu == 0 ? _idleReads + 1 : 0;
            list.Add(new GpuReading(GetName(device), watts, false));
        }
        return list;
    }

    private static string GetName(nint device)
    {
        var buffer = new byte[96];
        if (nvmlDeviceGetName(device, buffer, (uint)buffer.Length) != 0) return "NVIDIA GPU";
        var end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    public void Dispose()
    {
        if (_open) _ = nvmlShutdown();
        _open = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    // Loaded only from System32, so a planted nvml.dll elsewhere is never picked up by the service.
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlInit_v2();
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlShutdown();
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCount_v2(out uint count);
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetName(nint device, [Out] byte[] name, uint length);
    [LibraryImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetUtilizationRates(nint device, out Utilization use);
}
