using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WattCost.Core.Device;

/// <param name="ExactModel">Null when the figure is the average of similar laptops.</param>
public sealed record ScreenLookup(double Watts, string? ExactModel, int Samples);

/// <summary>
/// Looks up measured screen power in the public ENERGY STAR database. Only the brand or a screen size range is sent;
/// the exact model is matched on this device.
/// </summary>
public sealed class EnergyStarClient(HttpClient http)
{
    private const string Endpoint = "https://data.energystar.gov/resource/rxdj-2c88.json";

    /// <returns>Null when nothing suitable was found.</returns>
    /// <exception cref="HttpRequestException">Offline, or the service failed.</exception>
    public async Task<ScreenLookup?> FindScreenAsync(DeviceInfo device, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!device.IsLaptop) return null;

        if (device.Brand.Length > 0)
        {
            var brand = device.Brand.Replace("'", "''", StringComparison.Ordinal);
            var rows = await QueryAsync($"type='Notebook' and brand_name='{brand}'", ct).ConfigureAwait(false);
            var match = rows.FirstOrDefault(r => Matches(r, device.Model) || Matches(r, device.BoardName));
            if (match is not null && ScreenWatts(match) is { } exact) return new ScreenLookup(exact, match.ModelName, 1);
        }

        var inches = device.ScreenInches ?? 15.6;
        var similar = await QueryAsync(string.Create(CultureInfo.InvariantCulture,
            $"type='Notebook' and integrated_display_diagonal_screen_size_in between {inches - 0.4:0.0} and {inches + 0.4:0.0}"), ct).ConfigureAwait(false);
        var watts = similar.Select(ScreenWatts).OfType<double>().Order().ToList();
        return watts.Count >= 5 ? new ScreenLookup(watts[watts.Count / 2], null, watts.Count) : null;
    }

    private async Task<List<Row>> QueryAsync(string where, CancellationToken ct)
    {
        const string columns = "model_name,model_number,short_idle_watts,long_idle_watts";
        var uri = $"{Endpoint}?$select={columns}&$limit=1000&$where={Uri.EscapeDataString(where)}";
        try { return await http.GetFromJsonAsync<List<Row>>(uri, ct).ConfigureAwait(false) ?? []; }
        catch (JsonException e) { throw new HttpRequestException("Unexpected answer from ENERGY STAR.", e); }
    }

    // With the screen on (short idle) minus the same laptop with it off (long idle).
    private static double? ScreenWatts(Row r) =>
        Number(r.ShortIdle) is { } on && Number(r.LongIdle) is { } off && on - off is > 0.5 and < 40 ? on - off : null;

    private static double? Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static bool Matches(Row r, string name)
    {
        var wanted = Normalize(name);
        return wanted.Length >= 4 && (Normalize(r.ModelName) == wanted || Normalize(r.ModelNumber) == wanted);
    }

    private static string Normalize(string? s) => string.Concat((s ?? "").Where(char.IsLetterOrDigit)).ToUpperInvariant();

    internal sealed record Row(
        [property: JsonPropertyName("model_name")] string? ModelName,
        [property: JsonPropertyName("model_number")] string? ModelNumber,
        [property: JsonPropertyName("short_idle_watts")] string? ShortIdle,
        [property: JsonPropertyName("long_idle_watts")] string? LongIdle);
}
