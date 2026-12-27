using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WattCost.Core.Updates;

public sealed record AvailableUpdate(Version Version, Uri Page);

/// <summary>Asks GitHub for the newest release. It only informs: the user downloads and installs it.</summary>
/// <param name="repository">"owner/name", or empty before the project is published, which turns the check off.</param>
public sealed class UpdateChecker(HttpClient http, string repository, Version current)
{
    public Version Current => current;
    public Uri? Page => repository.Length == 0 ? null : new Uri($"https://github.com/{repository}");

    public async Task<AvailableUpdate?> CheckAsync(CancellationToken ct)
    {
        if (repository.Length == 0) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("WattCost", current.ToString(3)));
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var release = await response.Content.ReadFromJsonAsync<Release>(ct).ConfigureAwait(false);
            // The link is built here rather than taken from the answer, so it can only lead to this project.
            return Version.TryParse(release?.Tag?.TrimStart('v'), out var latest) && latest > current
                ? new AvailableUpdate(latest, new Uri($"https://github.com/{repository}/releases/latest")) : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return null; }
    }

    private sealed record Release([property: JsonPropertyName("tag_name")] string? Tag);
}
