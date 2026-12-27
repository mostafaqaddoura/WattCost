using System.Runtime.InteropServices;
using System.Text;

namespace WattCost.App.Services;

/// <summary>
/// Keeps a separate graphics card busy during the longest calibration step, so the laptop warms up as in a game.
/// Runs in the app because Windows services often can't reach the graphics card. Uses OpenCL, which every graphics driver brings.
/// </summary>
internal sealed unsafe partial class GraphicsLoad : IDisposable
{
    private const string Library = "OpenCL.dll";
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(25);   // three attempts of the step
    private CancellationTokenSource? _stop;

    public void Set(bool busy)
    {
        if (busy == _stop is not null) return;
        if (!busy) { Dispose(); return; }
        _stop = new CancellationTokenSource(Longest);
        var token = _stop.Token;
        new Thread(() => Run(token)) { IsBackground = true, Name = "Calibration graphics load" }.Start();
    }

    private static void Run(CancellationToken token)
    {
        // Without OpenCL or a separate card, the processor alone provides the load.
        try { if (FindCard() is not 0 and var card) Work(card, token); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { Log.Error(e); }
    }

    private static nint FindCard()
    {
        const ulong graphics = 4;
        const uint sharesMemory = 0x1035;   // true for graphics inside the processor
        uint count;
        if (clGetPlatformIDs(0, null, &count) != 0 || count == 0) return 0;
        var platforms = new nint[count];
        fixed (nint* p = platforms) if (clGetPlatformIDs(count, p, null) != 0) return 0;
        foreach (var platform in platforms)
        {
            nint device;
            uint shared = 1;
            if (clGetDeviceIDs(platform, graphics, 1, &device, null) == 0
                && clGetDeviceInfo(device, sharesMemory, sizeof(uint), &shared, null) == 0 && shared == 0) return device;
        }
        return 0;
    }

    private static void Work(nint device, CancellationToken token)
    {
        const nuint items = 1 << 18;
        const ulong readWrite = 1;
        var source = Encoding.ASCII.GetBytes(
            "kernel void work(global float* o) { float x = get_global_id(0), y = x * 0.5f + 1;" +
            "for (int i = 0; i < 20000; i++) { x = mad(x, 1.0001f, y); y = mad(y, 0.9999f, x * 1e-6f); } o[get_global_id(0)] = x + y; }\0");
        nint context = 0, queue = 0, program = 0, kernel = 0, buffer = 0;
        try
        {
            int e;
            context = clCreateContext(0, 1, &device, 0, 0, &e);
            if (e == 0) queue = clCreateCommandQueue(context, device, 0, &e);
            fixed (byte* text = source) if (e == 0) program = clCreateProgramWithSource(context, 1, &text, null, &e);
            if (e == 0) e = clBuildProgram(program, 0, null, null, 0, 0);
            fixed (byte* name = "work\0"u8) if (e == 0) kernel = clCreateKernel(program, name, &e);
            if (e == 0) buffer = clCreateBuffer(context, readWrite, items * sizeof(float), 0, &e);
            if (e == 0) e = clSetKernelArg(kernel, 0, (nuint)sizeof(nint), &buffer);
            // Short pieces of about 10 ms, so the screen stays smooth and stopping is quick.
            var size = items;
            while (e == 0 && !token.IsCancellationRequested)
            {
                e = clEnqueueNDRangeKernel(queue, kernel, 1, null, &size, null, 0, null, null);
                if (e == 0) e = clFinish(queue);
            }
            if (e != 0) Log.Error(new InvalidOperationException($"The graphics load stopped with OpenCL error {e}."));
        }
        finally
        {
            if (buffer != 0) _ = clReleaseMemObject(buffer);
            if (kernel != 0) _ = clReleaseKernel(kernel);
            if (program != 0) _ = clReleaseProgram(program);
            if (queue != 0) _ = clReleaseCommandQueue(queue);
            if (context != 0) _ = clReleaseContext(context);
        }
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
    }

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clGetPlatformIDs(uint count, nint* platforms, uint* found);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clGetDeviceIDs(nint platform, ulong type, uint count, nint* devices, uint* found);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clGetDeviceInfo(nint device, uint name, nuint size, void* value, nuint* needed);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint clCreateContext(nint properties, uint count, nint* devices, nint notify, nint data, int* error);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint clCreateCommandQueue(nint context, nint device, ulong properties, int* error);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint clCreateProgramWithSource(nint context, uint count, byte** texts, nuint* lengths, int* error);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clBuildProgram(nint program, uint count, nint* devices, byte* options, nint notify, nint data);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint clCreateKernel(nint program, byte* name, int* error);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint clCreateBuffer(nint context, ulong flags, nuint size, nint data, int* error);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clSetKernelArg(nint kernel, uint index, nuint size, void* value);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clEnqueueNDRangeKernel(nint queue, nint kernel, uint dimensions, nuint* offset, nuint* size, nuint* group, uint waits, nint* waitFor, nint* done);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clFinish(nint queue);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clReleaseMemObject(nint buffer);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clReleaseKernel(nint kernel);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clReleaseProgram(nint program);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clReleaseCommandQueue(nint queue);

    [LibraryImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int clReleaseContext(nint context);
}
