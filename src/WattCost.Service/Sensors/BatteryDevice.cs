using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WattCost.Service.Sensors;

/// <summary>
/// Asks the batteries themselves for their power, as HWiNFO does. The combined state from Windows can keep one old
/// value for minutes, which made charging power wrong and calibration impossible. Used from one thread.
/// </summary>
internal sealed partial class BatteryDevice : IDisposable
{
    private const uint QueryTag = 0x294040, QueryInformation = 0x294044, QueryStatus = 0x29404C;
    private const uint RelativeCapacity = 0x40000000;
    private const int UnknownRate = unchecked((int)0x80000000);
    private const int LookAgainReads = 30;
    private static readonly Guid BatteryInterface = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    private readonly List<(SafeFileHandle Handle, BatteryRateCheck Check)> _batteries = [];
    private int _wait;

    /// <summary>Milliwatts, negative while discharging. Null when no battery gives a rate in watts.</summary>
    public int? ReadRate()
    {
        if (_batteries.Count == 0 && _wait-- <= 0)
        {
            Open();
            _wait = LookAgainReads;
        }
        int? total = null;
        foreach (var battery in _batteries)
        {
            switch (Rate(battery.Handle, battery.Check))
            {
                // Removed, disabled or replaced: find the batteries again.
                case (false, _): Close(); return null;
                case (true, { } rate): total = (total ?? 0) + rate; break;
            }
        }
        return total;
    }

    private static unsafe (bool Works, int? Rate) Rate(SafeFileHandle battery, BatteryRateCheck check)
    {
        uint noWait = 0, tag = 0;
        if (!DeviceIoControl(battery, QueryTag, &noWait, 4, &tag, 4, out _, 0) || tag == 0) return (false, null);

        var question = stackalloc uint[3] { tag, 0, 0 };
        var information = stackalloc uint[9];
        if (!DeviceIoControl(battery, QueryInformation, question, 12, information, 36, out _, 0)) return (false, null);
        // Some batteries count in percent instead of watts, so their rate means nothing here.
        if ((information[0] & RelativeCapacity) != 0) return (true, null);

        var wait = stackalloc uint[5] { tag, 0, 0, 0, 0 };
        var status = stackalloc uint[4];
        if (!DeviceIoControl(battery, QueryStatus, wait, 20, status, 16, out _, 0)) return (false, null);
        var rate = (int)status[3];
        return (true, rate == UnknownRate ? null : check.Correct(rate, (int)status[2], (int)status[1], Environment.TickCount64 / 1000.0));
    }

    private unsafe void Open()
    {
        const uint presentInterfaces = 0x12;
        const uint readWrite = 0xC0000000, shareReadWrite = 3, openExisting = 3;
        var set = SetupDiGetClassDevsW(in BatteryInterface, 0, 0, presentInterfaces);
        if (set == -1) return;
        try
        {
            var item = new InterfaceData { Size = (uint)sizeof(InterfaceData) };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, 0, in BatteryInterface, i, ref item); i++)
            {
                _ = SetupDiGetDeviceInterfaceDetailW(set, in item, null, 0, out var bytes, 0);
                if (bytes == 0) continue;
                var buffer = new byte[bytes];
                fixed (byte* detail = buffer)
                {
                    *(uint*)detail = 8;   // the size Windows expects from 64-bit programs
                    if (!SetupDiGetDeviceInterfaceDetailW(set, in item, detail, bytes, out _, 0)) continue;
                    var handle = CreateFileW(new string((char*)(detail + 4)), readWrite, shareReadWrite, 0, openExisting, 0, 0);
                    if (handle.IsInvalid) handle.Dispose(); else _batteries.Add((handle, new BatteryRateCheck()));
                }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private void Close()
    {
        _batteries.ForEach(b => b.Handle.Dispose());
        _batteries.Clear();
        _wait = 0;
    }

    public void Dispose() => Close();

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceData
    {
        public uint Size;
        public Guid Class;
        public uint Flags;
        public nint Reserved;
    }

    [LibraryImport("setupapi.dll")]
    private static partial nint SetupDiGetClassDevsW(in Guid type, nint enumerator, nint window, uint flags);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInterfaces(nint set, nint device, in Guid type, uint index, ref InterfaceData item);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetupDiGetDeviceInterfaceDetailW(nint set, in InterfaceData item, byte* detail, uint size, out uint needed, nint device);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(nint set);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);
}
