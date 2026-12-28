using System.Text.Json;
using System.Text.Json.Serialization;
using WattCost.Core.Calibration;
using WattCost.Core.Device;
using WattCost.Core.Energy;
using WattCost.Core.Reports;
using WattCost.Core.Sensing;
using WattCost.Core.Storage;

namespace WattCost.Core.Ipc;

public enum SensorIssue { BatteryNotFound, BatteryDisabled, BatteryDriverError, BatteryNoRate, CpuDriverMissing, CpuNoReading }

public sealed record LiveStatus(
    SensorSnapshot Sensors, PowerBreakdown Power, bool Counting,
    double TodayKwh, Money? TodayCost, double MonthKwh, Money? MonthCost,
    IReadOnlyList<SensorIssue> Issues, CalibrationStatus? Calibration,
    PowerAverages Averages, string Profile)
{
    /// <summary>What the device uses now: from the wall, or on battery what the battery's own sensor gives.</summary>
    [JsonIgnore] public double? TotalWatts => Counting ? Power.WallWatts : Sensors.Battery.DischargeWatts;
}

public sealed record DeviceSettings(DeviceInfo Device, DeviceProfile Profile, Price? Price, CalibrationReport? LastCalibration);

public sealed record ReportRequest(DateOnly From, DateOnly To, ReportGrouping Grouping);

/// <summary>Whose usage the signed-in user sees and adds to: their own, or another profile until they sign out.</summary>
public sealed record UserAccounts(string SignedIn, string Chosen, IReadOnlyList<UserAccount> All);

public sealed record ChooseRequest(string ProfileId);

/// <summary>
/// The days to delete, both included. Always explicit, so that a damaged request can never mean everything, and
/// with the profile the user was looking at, so that a switch in between never deletes another one's records.
/// </summary>
public sealed record DeleteRequest(string ProfileId, DateOnly From, DateOnly To)
{
    public static DateOnly First { get; } = new(2000, 1, 1);
    public static DateOnly Last { get; } = new(9000, 12, 31);
    public static DeleteRequest Everything(string profileId) => new(profileId, First, Last);
}

/// <summary>Thrown when the background service can't be reached or refuses a request.</summary>
public sealed class ServiceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What the app can ask the background service.</summary>
public interface IPowerService
{
    Task<LiveStatus> GetLiveAsync(CancellationToken ct);
    Task<DeviceSettings> GetSettingsAsync(CancellationToken ct);
    Task<UsageReport> GetReportAsync(ReportRequest request, CancellationToken ct);
    Task<UserAccounts> GetAccountsAsync(CancellationToken ct);
    /// <summary>Another user's profile needs administrator approval, the own one doesn't.</summary>
    Task ChooseAccountAsync(string profileId, CancellationToken ct);
    Task DeleteRecordsAsync(DeleteRequest request, CancellationToken ct);
    Task SetPriceAsync(Price price, CancellationToken ct);
    Task SetProfileAsync(DeviceProfile profile, CancellationToken ct);
    Task ResetProfileAsync(CancellationToken ct);
    Task StartCalibrationAsync(CancellationToken ct);
    Task CancelCalibrationAsync(CancellationToken ct);
    Task ResetAveragesAsync(CancellationToken ct);
}

public enum PipeCommand { Live, Settings, Report, SetPrice, SetProfile, ResetProfile, StartCalibration, CancelCalibration, ResetAverages, DeleteRecords, Accounts, ChooseAccount }

public sealed record PipeRequest(PipeCommand Command, JsonElement? Body);

public sealed record PipeResponse(bool Ok, string? Error, JsonElement? Body);

public static class PipeProtocol
{
    public const string PipeName = "WattCost.Service.v1";
    public const string NeedsAdministrator = "NeedsAdministrator";
    public const int MaxRequestChars = 64 * 1024;

    public static JsonSerializerOptions Json { get; } = new()
    {
        Converters = { new JsonStringEnumConverter() },
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };
}

/// <summary>Checks values that arrive from outside before they are stored.</summary>
public static class Validation
{
    public const int MaxReportDays = 3700;
    public const int MaxHourlyDays = 366;

    public static bool IsValid(Price p) =>
        p is { PerKwh: >= 0 and <= 1_000_000_000, Currency.Length: >= 1 and <= 12 } && !p.Currency.Any(char.IsControl);

    public static bool IsValid(DeviceProfile p) =>
        p is { Board: not null, DisplayFloor: not null, Memory: not null, DisplayCurve: { Count: <= 101 } }
        && Watts(p.Board.Watts) && Watts(p.DisplayFloor.Watts) && Watts(p.Memory.Watts) && Watts(p.OtherWatts)
        && p.DisplayCurve.All(c => c is { Percent: >= 0 and <= 100 } && Watts(c.Watts))
        && p.LoadShare is >= 0 and <= 2
        && p.SupplyEfficiency is >= 0.5 and <= 1
        && p.ManualMarginPercent is null or >= 0 and <= 100;

    public static bool IsValid(ReportRequest r) =>
        r.To >= r.From && r.To.DayNumber - r.From.DayNumber <= (r.Grouping == ReportGrouping.Hour ? MaxHourlyDays : MaxReportDays)
        && r.From.Year >= 2000 && r.To.Year <= 9000;

    public static bool IsValid(DeleteRequest r) => r.To >= r.From && r.From >= DeleteRequest.First && r.To <= DeleteRequest.Last;

    private static bool Watts(double w) => w is >= 0 and <= 2000;
}
