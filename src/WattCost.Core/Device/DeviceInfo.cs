using System.Text.RegularExpressions;

namespace WattCost.Core.Device;

/// <summary>What Windows says about the hardware.</summary>
public sealed partial record DeviceInfo(
    string Manufacturer, string Model, string BoardName, string Processor, bool IsLaptop,
    int MemoryModules, int SolidStateDrives, int HardDrives, bool HasDiscreteGpu, double? ScreenInches)
{
    private static readonly string[] Placeholders = ["", "To be filled by O.E.M.", "System Product Name", "Default string", "System manufacturer", "O.E.M."];

    /// <summary>The laptop model such as "MSI GF63 Thin 10SC", or the motherboard name for a PC.</summary>
    public string DisplayName
    {
        get
        {
            var name = IsLaptop && !IsPlaceholder(Model) ? Model : BoardName;
            if (IsPlaceholder(name)) return IsLaptop ? "Laptop" : "PC";
            var brand = Brand;
            return brand.Length == 0 || name.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? name : $"{brand} {name}";
        }
    }

    private static readonly (string Prefix, string Brand)[] Brands =
        [("Micro-Star", "MSI"), ("ASUS", "ASUS"), ("Hewlett", "HP"), ("Dell", "DELL"), ("LENOVO", "Lenovo")];

    /// <summary>The everyday brand name, as the ENERGY STAR database spells it.</summary>
    public string Brand
    {
        get
        {
            var name = Manufacturer.Trim();
            if (IsPlaceholder(name)) return "";
            foreach (var (prefix, brand) in Brands)
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return brand;
            return name.Split(' ', ',')[0];
        }
    }

    /// <summary>"Intel(R) Core(TM) i5-10500H CPU @ 2.50GHz" becomes "Intel Core i5-10500H".</summary>
    public static string CleanProcessorName(string name) => Spaces().Replace(ProcessorNoise().Replace(name, " "), " ").Trim();

    [GeneratedRegex(@"\((R|TM)\)|\bCPU\b|\b\d+-Core Processor\b|@.*$", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessorNoise();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static bool IsPlaceholder(string s) => Placeholders.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase);
}
