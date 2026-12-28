using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WattCost.Core.Updates;

/// <summary>A file of a release.</summary>
public record ReleaseFile(string Name, long Size, string Sha256);

/// <summary>An installer with only the files in Changed. The others must already be there, exactly as in this version.</summary>
public sealed record SmallUpdate(string Name, long Size, string Sha256, IReadOnlyList<string> Changed) : ReleaseFile(Name, Size, Sha256);

/// <summary>Published with every release by build.ps1. Files holds the SHA-256 of each installed file, by path.</summary>
public sealed record ReleaseManifest(string Version, ReleaseFile Setup, SmallUpdate? Update, IReadOnlyDictionary<string, string> Files);

/// <summary>Finds the smallest installer that works for this copy, and downloads it.</summary>
/// <param name="installed">The folder that holds "app" and "service".</param>
/// <param name="downloads">A folder used for nothing else. It is emptied before each download.</param>
public sealed partial class UpdatePackage(HttpClient http, string repository, string installed, string downloads)
{
    private const int MaxManifestBytes = 4 * 1024 * 1024;
    private const long MaxInstallerBytes = 1024L * 1024 * 1024;
    private const int Attempts = 6;
    private static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    /// <summary>Waiting this long without any data counts as a lost connection.</summary>
    public TimeSpan Stall { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <exception cref="UpdateException">The release has no list of files, or it can't be read.</exception>
    public async Task<ReleaseFile> FindAsync(Version version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        ReleaseManifest manifest;
        try
        {
            using var response = await http.GetAsync(Link(version, $"WattCost-{version}-files.json"), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxManifestBytes, ct).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize<ReleaseManifest>(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), Json) ?? throw new JsonException();
        }
        catch (Exception e) when (IsNetwork(e, ct) || e is JsonException) { throw new UpdateException("No list of files", e); }
        if (manifest.Version != version.ToString() || !IsValid(manifest.Setup) || manifest.Update is { } u && !IsValid(u)) throw new UpdateException("The list of files is damaged");
        return manifest.Update is { } update && await Task.Run(() => HasTheRest(manifest, update), ct).ConfigureAwait(false) ? update : manifest.Setup;
    }

    private bool HasTheRest(ReleaseManifest manifest, SmallUpdate update)
    {
        var changed = update.Changed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            return manifest.Files.Where(f => !changed.Contains(f.Key)).AsParallel().All(f =>
            {
                var path = Path.Combine(installed, f.Key);
                if (!File.Exists(path)) return false;
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Matches(SHA256.HashData(file), f.Value);
            });
        }
        catch (AggregateException e) when (e.InnerExceptions.All(x => x is IOException or UnauthorizedAccessException)) { return false; }
    }

    /// <summary>Continues where it stopped when the connection is lost.</summary>
    /// <returns>The path of the installer. Its content is checked.</returns>
    /// <exception cref="UpdateException">The download failed, or isn't the published file.</exception>
    public async Task<string> DownloadAsync(Version version, ReleaseFile file, IProgress<double>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            CleanUp();
            var path = Path.Combine(Directory.CreateDirectory(downloads).FullName, file.Name);
            var output = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            await using (output.ConfigureAwait(false))
            {
                for (var attempt = 1; output.Length < file.Size; attempt++)
                {
                    var before = output.Length;
                    try { await ContinueAsync(Link(version, file.Name), output, file.Size, progress, ct).ConfigureAwait(false); }
                    catch (Exception e) when (IsNetwork(e, ct))
                    {
                        // Only attempts in a row without any progress count, so a slow, unstable connection still gets there.
                        if (output.Length > before) attempt = 0;
                        if (attempt >= Attempts) throw new UpdateException("The connection was lost", e);
                        await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
                    }
                }
                output.Position = 0;
                if (!Matches(await SHA256.HashDataAsync(output, ct).ConfigureAwait(false), file.Sha256)) throw new UpdateException("The file is damaged");
            }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UpdateException("The file can't be saved", e); }
    }

    private async Task ContinueAsync(Uri link, FileStream output, long size, IProgress<double>? progress, CancellationToken ct)
    {
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stalled.CancelAfter(Stall);
        using var request = new HttpRequestMessage(HttpMethod.Get, link);
        if (output.Length > 0) request.Headers.Range = new RangeHeaderValue(output.Length, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stalled.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        // A server that ignores the range starts again from the beginning.
        if (response.StatusCode != HttpStatusCode.PartialContent) output.SetLength(0);
        output.Position = output.Length;
        var input = await response.Content.ReadAsStreamAsync(stalled.Token).ConfigureAwait(false);
        await using (input.ConfigureAwait(false))
        {
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, stalled.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > size) throw new UpdateException("The file is too long");
                await output.WriteAsync(buffer.AsMemory(0, read), stalled.Token).ConfigureAwait(false);
                progress?.Report((double)output.Length / size);
                stalled.CancelAfter(Stall);
            }
        }
        if (output.Length < size) throw new HttpRequestException("Ended early");
    }

    /// <summary>
    /// Opens the installer so that nobody can replace it until it is closed again, and checks it once more.
    /// </summary>
    public static FileStream OpenChecked(string path, string sha256)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UpdateException("The file can't be opened", e); }
        if (Matches(SHA256.HashData(file), sha256)) return file;
        file.Dispose();
        throw new UpdateException("The file is damaged");
    }

    /// <summary>Removes earlier downloads.</summary>
    public void CleanUp()
    {
        try { if (Directory.Exists(downloads)) Directory.Delete(downloads, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still in use. The next time will do. */ }
    }

    // Links are built here rather than taken from the list, so they can only lead to this project.
    private Uri Link(Version version, string name) => new($"https://github.com/{repository}/releases/download/v{version}/{name}");

    private static bool IsNetwork(Exception e, CancellationToken ct) =>
        !ct.IsCancellationRequested && e is HttpRequestException or HttpIOException or OperationCanceledException or IOException { InnerException: System.Net.Sockets.SocketException };

    private static bool Matches(byte[] hash, string expected) => Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static bool IsValid(ReleaseFile f) => InstallerName().IsMatch(f.Name) && f.Size is > 0 and <= MaxInstallerBytes && f.Sha256.Length == 64;

    [GeneratedRegex(@"\AWattCost-[0-9.]+-(setup|update)\.exe\z")]
    private static partial Regex InstallerName();
}
