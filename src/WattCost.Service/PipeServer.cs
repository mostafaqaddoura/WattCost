using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WattCost.Core.Energy;
using WattCost.Core.Ipc;
using WattCost.Core.Storage;

namespace WattCost.Service;

/// <summary>Answers the app over a named pipe. Only people signed in at this computer may connect, never the network.</summary>
internal sealed partial class PipeServer(PowerEngine engine, IUserSessions sessions, ILogger<PipeServer> log) : BackgroundService
{
    private const int Instances = 4;
    private static readonly TimeSpan ConnectionLimit = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) =>
        await Task.WhenAll(Enumerable.Range(0, Instances).Select(_ => ServeAsync(stoppingToken))).ConfigureAwait(false);

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipe = NamedPipeServerStreamAcl.Create(PipeProtocol.PipeName, PipeDirection.InOut, Instances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Security());
                await using (pipe.ConfigureAwait(false))
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(ConnectionLimit);
                    await AnswerAsync(pipe, limit.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { /* Stopping, or a client that was too slow. */ }
            catch (IOException) { /* The client went away. */ }
            catch (UnauthorizedAccessException e)
            {
                LogPipeBlocked(log, e);
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var line = await ReadLineAsync(pipe, ct).ConfigureAwait(false);
        PipeResponse response;
        try
        {
            var request = line is null ? null : JsonSerializer.Deserialize<PipeRequest>(line, PipeProtocol.Json);
            response = request is null ? new PipeResponse(false, "BadRequest", null) : Handle(request, () => User(pipe), () => IsAdministrator(pipe));
        }
        catch (JsonException) { response = new PipeResponse(false, "BadRequest", null); }
        catch (ServiceException e) { response = new PipeResponse(false, e.Message, null); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogRequestFailed(log, e);
            response = new PipeResponse(false, "Internal", null);
        }
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, PipeProtocol.Json) + "\n"), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
        // Closing at once would throw away what the client has not read yet. It closes its end when done.
        _ = await pipe.ReadAsync(new byte[1], ct).ConfigureAwait(false);
    }

    private PipeResponse Handle(PipeRequest request, Func<SignedInUser> user, Func<bool> isAdministrator)
    {
        switch (request.Command)
        {
            case PipeCommand.Live: return Ok(engine.GetLive(user()));
            case PipeCommand.Settings: return Ok(engine.GetSettings());
            case PipeCommand.Report: return Ok(engine.GetReport(user(), Body<ReportRequest>(request, Validation.IsValid)));
            case PipeCommand.Accounts: return Ok(engine.GetAccounts(user()));
            // Another user's usage is private, so Windows must have asked for approval first.
            case PipeCommand.ChooseAccount: engine.ChooseAccount(user(), Body<ChooseRequest>(request, r => r.ProfileId.Length > 0).ProfileId, isAdministrator); break;
            case PipeCommand.DeleteRecords: engine.DeleteRecords(user(), Body<DeleteRequest>(request, Validation.IsValid)); break;
            case PipeCommand.SetPrice: engine.SetPrice(Body<Price>(request, Validation.IsValid)); break;
            case PipeCommand.SetProfile: engine.SetProfile(Body<DeviceProfile>(request, Validation.IsValid)); break;
            case PipeCommand.ResetProfile: engine.ResetProfile(); break;
            case PipeCommand.StartCalibration:
                // Calibration takes over the screen and its power settings, so Windows must have asked for approval first.
                if (!isAdministrator()) throw new ServiceException(PipeProtocol.NeedsAdministrator);
                engine.StartCalibration();
                break;
            case PipeCommand.ResetAverages: engine.ResetAverages(); break;
            case PipeCommand.CancelCalibration: engine.CancelCalibration(); break;
            default: throw new ServiceException("BadRequest");
        }
        return new PipeResponse(true, null, null);
    }

    // The person signed in where the request comes from, also when an administrator approved it with their own account.
    private SignedInUser User(NamedPipeServerStream pipe) =>
        GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var session) && sessions.InSession(session) is { } user ? user : throw new ServiceException("NoUser");

    private static bool IsAdministrator(NamedPipeServerStream pipe)
    {
        nint token = 0;
        void TakeToken() => OpenThreadToken(GetCurrentThread(), TokenQueryAndDuplicate, openAsSelf: true, out token);
        // While acting as the client this thread may not open files, so .NET cannot load anything then. The first call,
        // which finds no token, gets everything loaded. The second only takes the client's token, checked afterwards.
        TakeToken();
        pipe.RunAsClient(TakeToken);
        if (token == 0) return false;
        try
        {
            using var client = new WindowsIdentity(token);
            return new WindowsPrincipal(client).IsInRole(WindowsBuiltInRole.Administrator);
        }
        finally { CloseHandle(token); }
    }

    private const uint TokenQueryAndDuplicate = 0x8 | 0x2;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint session);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenThreadToken(nint thread, uint access, [MarshalAs(UnmanagedType.Bool)] bool openAsSelf, out nint token);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    private static PipeResponse Ok<T>(T value) => new(true, null, JsonSerializer.SerializeToElement(value, PipeProtocol.Json));

    private static T Body<T>(PipeRequest request, Func<T, bool> isValid) where T : class =>
        request.Body?.Deserialize<T>(PipeProtocol.Json) is { } body && isValid(body) ? body : throw new ServiceException("BadRequest");

    private static async Task<string?> ReadLineAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var buffer = new byte[PipeProtocol.MaxRequestChars];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await pipe.ReadAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) return null;
            var end = Array.IndexOf(buffer, (byte)'\n', length, read);
            length += read;
            if (end >= 0) return Encoding.UTF8.GetString(buffer, 0, end);
        }
        return null;
    }

    private static PipeSecurity Security()
    {
        var security = new PipeSecurity();
        void Rule(WellKnownSidType sid, PipeAccessRights rights, AccessControlType type) =>
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid, null), rights, type));
        Rule(WellKnownSidType.NetworkSid, PipeAccessRights.FullControl, AccessControlType.Deny);
        Rule(WellKnownSidType.InteractiveSid, PipeAccessRights.ReadWrite, AccessControlType.Allow);
        Rule(WellKnownSidType.BuiltinAdministratorsSid, PipeAccessRights.FullControl, AccessControlType.Allow);
        Rule(WellKnownSidType.LocalSystemSid, PipeAccessRights.FullControl, AccessControlType.Allow);
        return security;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A request failed")]
    private static partial void LogRequestFailed(ILogger logger, Exception e);

    [LoggerMessage(Level = LogLevel.Error, Message = "The pipe name is in use by another program")]
    private static partial void LogPipeBlocked(ILogger logger, Exception e);
}
