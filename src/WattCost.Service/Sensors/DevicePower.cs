using System.Runtime.InteropServices;

namespace WattCost.Service.Sensors;

/// <summary>Asks Windows for a device's power state. Unlike reading a sensor, this never wakes the device.</summary>
internal static partial class DevicePower
{
    private const int D3 = 4;

    public static bool IsAsleep(string deviceId)
    {
        var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 32 };
        var data = new byte[64];
        var size = (uint)data.Length;
        return CM_Locate_DevNodeW(out var node, deviceId, 0) == 0
            && CM_Get_DevNode_PropertyW(node, in key, out _, data, ref size, 0) == 0
            && size >= 8 && BitConverter.ToInt32(data, 4) == D3;
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Locate_DevNodeW(out uint node, string id, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }
}
