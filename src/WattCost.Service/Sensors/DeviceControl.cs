using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WattCost.Service.Sensors;

/// <summary>What calibration changes, so it can be put back even after a crash or an empty battery.</summary>
internal sealed record DeviceState(int? Brightness, Guid PowerPlan);

/// <summary>Control over the built-in screen and the power plan while calibrating.</summary>
internal interface IDeviceControl
{
    DeviceState Read();

    /// <summary>Keeps the screen on and stops Windows changing its brightness.</summary>
    void Hold();

    /// <summary>Lifts the power plan's limits on the processor and lets the fans run as they do in games.</summary>
    void UseFullPerformance();

    void SetBrightness(int percent);
    void Release(DeviceState before);
}

/// <summary>
/// Works on a temporary copy of the user's power plan. The user's own plan is never edited, so even an interrupted
/// calibration cannot leave it changed.
/// </summary>
internal sealed partial class DeviceControl : IDeviceControl, IDisposable
{
    private const int DisplayRequired = 0;
    private const string CopyName = "WattCost calibration (temporary)";
    private static readonly Guid Copy = new("5a0c7a0e-3f0b-4b52-9d0e-7c1f6f2d8b41");
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid AdaptiveBrightness = new("fbd9aa66-9553-4097-ba44-ed6e9d65eab8");
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MaximumState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid Cooling = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
    private static readonly Guid Boost = new("be337238-0d82-4146-a960-4f3749d470c7");
    private static readonly Guid SavingPreference = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid MaximumFrequency = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    private SafeFileHandle? _stayOn;

    public DeviceState Read() => new(Screen.ReadBrightness(), ActivePlan());

    public void Hold()
    {
        KeepOn();
        var plan = ActivePlan();
        if (plan == Guid.Empty || plan == Copy) return;
        _ = PowerDeleteScheme(0, in Copy);   // left over from an interrupted run
        if (!Duplicate(plan)) return;
        _ = PowerWriteFriendlyName(0, in Copy, 0, 0, CopyName, (uint)(CopyName.Length + 1) * sizeof(char));
        _ = PowerWriteDCValueIndex(0, in Copy, in Video, in AdaptiveBrightness, 0);
        _ = PowerSetActiveScheme(0, in Copy);
    }

    public void UseFullPerformance()
    {
        const uint percent = 100, fansFirst = 1, aggressive = 2, none = 0;
        if (ActivePlan() != Copy) return;
        _ = PowerWriteDCValueIndex(0, in Copy, in Processor, in MaximumState, percent);
        // The other choice slows the processor down before it speeds the fans up.
        _ = PowerWriteDCValueIndex(0, in Copy, in Processor, in Cooling, fansFirst);
        _ = PowerWriteDCValueIndex(0, in Copy, in Processor, in Boost, aggressive);
        _ = PowerWriteDCValueIndex(0, in Copy, in Processor, in SavingPreference, none);
        _ = PowerWriteDCValueIndex(0, in Copy, in Processor, in MaximumFrequency, none);
        // New values take effect when the plan is made active again.
        _ = PowerSetActiveScheme(0, in Copy);
    }

    public void SetBrightness(int percent) => Screen.SetBrightness(percent);

    public void Release(DeviceState before)
    {
        // If the user chose another plan meanwhile, that choice stays.
        if (ActivePlan() == Copy && (before.PowerPlan == Copy || PowerSetActiveScheme(0, before.PowerPlan) != 0))
            _ = PowerSetActiveScheme(0, in Balanced);
        _ = PowerDeleteScheme(0, in Copy);
        if (before.Brightness is { } level) Screen.SetBrightness(level);
        _stayOn?.Dispose();
        _stayOn = null;
    }

    private static unsafe bool Duplicate(Guid plan)
    {
        var id = Copy;
        var target = &id;
        return PowerDuplicateScheme(0, in plan, &target) == 0;
    }

    private static unsafe Guid ActivePlan()
    {
        if (PowerGetActiveScheme(0, out var pointer) != 0) return Guid.Empty;
        var plan = *(Guid*)pointer;
        LocalFree(pointer);
        return plan;
    }

    // Windows ends the request by itself if the service stops.
    private unsafe void KeepOn()
    {
        if (_stayOn is not null) return;
        fixed (char* reason = "WattCost calibration")
        {
            var context = new ReasonContext { Flags = 1, Reason = reason };
            var request = PowerCreateRequest(in context);
            if (request.IsInvalid) { request.Dispose(); return; }
            PowerSetRequest(request, DisplayRequired);
            _stayOn = request;
        }
    }

    public void Dispose() => _stayOn?.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        public char* Reason;
        private readonly nint _module, _strings;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(nint root, out nint plan);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveScheme(nint root, in Guid plan);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial uint PowerDuplicateScheme(nint root, in Guid source, Guid** target);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerDeleteScheme(nint root, in Guid plan);

    [LibraryImport("powrprof.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PowerWriteFriendlyName(nint root, in Guid plan, nint group, nint setting, string name, uint bytes);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerWriteDCValueIndex(nint root, in Guid plan, in Guid group, in Guid setting, uint value);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial SafeFileHandle PowerCreateRequest(in ReasonContext context);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerSetRequest(SafeFileHandle request, int type);
}
