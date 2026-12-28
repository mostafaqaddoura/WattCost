using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using WattCost.Core.Energy;
using WattCost.Core.Reports;
using WattCost.Core.Storage;

namespace WattCost.Core.Ipc;

/// <summary>Talks to the background service over a local named pipe. One short connection per request.</summary>
public sealed class PipePowerService : IPowerService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public Task<LiveStatus> GetLiveAsync(CancellationToken ct) => SendAsync<LiveStatus>(PipeCommand.Live, null, ct);
    public Task<DeviceSettings> GetSettingsAsync(CancellationToken ct) => SendAsync<DeviceSettings>(PipeCommand.Settings, null, ct);
    public Task<UsageReport> GetReportAsync(ReportRequest request, CancellationToken ct) => SendAsync<UsageReport>(PipeCommand.Report, request, ct);
    public Task<UserAccounts> GetAccountsAsync(CancellationToken ct) => SendAsync<UserAccounts>(PipeCommand.Accounts, null, ct);
    public Task ChooseAccountAsync(string profileId, CancellationToken ct) => SendAsync<object>(PipeCommand.ChooseAccount, new ChooseRequest(profileId), ct);
    public Task DeleteRecordsAsync(DeleteRequest request, CancellationToken ct) => SendAsync<object>(PipeCommand.DeleteRecords, request, ct);
    public Task SetPriceAsync(Price price, CancellationToken ct) => SendAsync<object>(PipeCommand.SetPrice, price, ct);
    public Task SetProfileAsync(DeviceProfile profile, CancellationToken ct) => SendAsync<object>(PipeCommand.SetProfile, profile, ct);
    public Task ResetProfileAsync(CancellationToken ct) => SendAsync<object>(PipeCommand.ResetProfile, null, ct);
    public Task StartCalibrationAsync(CancellationToken ct) => SendAsync<object>(PipeCommand.StartCalibration, null, ct);
    public Task CancelCalibrationAsync(CancellationToken ct) => SendAsync<object>(PipeCommand.CancelCalibration, null, ct);
    public Task ResetAveragesAsync(CancellationToken ct) => SendAsync<object>(PipeCommand.ResetAverages, null, ct);

    private static async Task<T> SendAsync<T>(PipeCommand command, object? body, CancellationToken ct) where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            var pipe = new NamedPipeClientStream(".", PipeProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await using (pipe.ConfigureAwait(false))
            {
                await pipe.ConnectAsync(2000, limit.Token).ConfigureAwait(false);
                var element = body is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(body, body.GetType(), PipeProtocol.Json);
                var line = JsonSerializer.Serialize(new PipeRequest(command, element), PipeProtocol.Json) + "\n";
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(line), limit.Token).ConfigureAwait(false);

                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var answer = await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) ?? throw new ServiceException("Disconnected");
                var response = JsonSerializer.Deserialize<PipeResponse>(answer, PipeProtocol.Json);
                if (response is not { Ok: true }) throw new ServiceException(response?.Error ?? "Unknown");
                return response.Body is { } b ? b.Deserialize<T>(PipeProtocol.Json)! : null!;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ServiceException("Timeout"); }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or JsonException) { throw new ServiceException("Unavailable", e); }
    }
}
