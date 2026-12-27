using System.Management;
using System.Runtime.InteropServices;

namespace WattCost.Service.Sensors;

/// <summary>Small WMI helper. A missing class or device is normal, so it gives an empty list.</summary>
internal static class Wmi
{
    public static List<Dictionary<string, object?>> Query(string scope, string wql)
    {
        var rows = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10) });
            using var results = searcher.Get();
            foreach (var item in results)
                using (item)
                    rows.Add(item.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { return []; }
        return rows;
    }

    public static string Text(this Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name)?.ToString()?.Trim() ?? "";

    public static int Number(this Dictionary<string, object?> row, string name) =>
        row.GetValueOrDefault(name) is IConvertible c && int.TryParse(c.ToString(null), out var n) ? n : 0;
}
