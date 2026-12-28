using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WattCost.Core.Updates;

public sealed record AvailableUpdate(Version Version, Uri Page);

/// <summary>The update could not be found, downloaded or trusted.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Asks GitHub for the newest release.</summary>
/// <param name="repository">"owner/name", or empty before the project is published, which turns the check off.</param>
public sealed class UpdateChecker(HttpClient http, string repository, Version current)
{
    public Version Current => current;
    public Uri? Page => repository.Length == 0 ? null : new Uri($"https://github.com/{repository}");

    /// <returns>Null when this is the newest version.</returns>
    /// <exception cref="UpdateException">GitHub can't be reached.</exception>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken ct)
    {
        if (repository.Length == 0) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("WattCost", current.ToString(3)));
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var release = await response.Content.ReadFromJsonAsync<Release>(ct).ConfigureAwait(false);
            // The link is built here rather than taken from the answer, so it can only lead to this project.
            return Version.TryParse(release?.Tag?.TrimStart('v'), out var latest) && latest > current
                ? new AvailableUpdate(latest, new Uri($"https://github.com/{repository}/releases/tag/v{latest}")) : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { throw new UpdateException("Unreachable", e); }
    }

    private sealed record Release([property: JsonPropertyName("tag_name")] string? Tag);
}
