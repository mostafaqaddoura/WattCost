using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using WattCost.Core.Storage;
using WattCost.Service;
using WattCost.Service.Sensors;

if (args is ["--probe", var path, var seconds] && int.TryParse(seconds, out var count))
{
    try { Probe.Run(path, Math.Clamp(count, 1, 600)); return 0; }
    catch (Exception e) { File.WriteAllText(path + ".error.txt", e.ToString()); return 1; }
}

// The installer runs this before it starts the service. Right after an update, antivirus programs can still be checking
// the new files, and then the first start fails to find the database library.
if (args is ["--check"])
{
    try { new UsageStore(":memory:").Dispose(); return 0; }
    catch (Exception e) when (e is TypeInitializationException or IOException) { return 1; }
}

// "--data <folder>" is for development; the installed service always uses ProgramData.
var folder = args is ["--data", var custom]
    ? Directory.CreateDirectory(custom).FullName
    : ProtectedFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WattCost"));

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddWindowsService(o => o.ServiceName = "WattCost");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => new UsageStore(Path.Combine(folder, "usage.db")));
builder.Services.AddSingleton(_ => DeviceScanner.Scan());
builder.Services.AddSingleton(sp =>
{
    var laptop = sp.GetRequiredService<WattCost.Core.Device.DeviceInfo>().IsLaptop;
    var nvidia = laptop && DeviceScanner.NvidiaCard() is { } card ? new NvidiaSensor(card.DeviceId, card.Name) : new NvidiaSensor();
    return new SensorHub(new CpuSensor(), nvidia,
        DeviceScanner.HasOtherDiscreteGpu() ? new OtherGpuSensor() : null, new Screen(), sp.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton<IUserSessions, UserSessions>();
builder.Services.AddSingleton<DeviceControl>();
builder.Services.AddSingleton<LoadGenerator>();
builder.Services.AddSingleton(sp => new PowerEngine(
    sp.GetRequiredService<UsageStore>(), sp.GetRequiredService<WattCost.Core.Device.DeviceInfo>(), sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<DeviceControl>(), sp.GetRequiredService<LoadGenerator>().Set, DeviceScanner.FindBatteryIssue, IsPawnIoInstalled(), sp.GetRequiredService<IUserSessions>()));
builder.Services.AddHostedService<SamplingWorker>();
builder.Services.AddHostedService<PipeServer>();
await builder.Build().RunAsync();
return 0;

static bool IsPawnIoInstalled()
{
    using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
    return key is not null;
}

// Only Windows and administrators may touch the folder: anyone may create files in ProgramData by default.
static string ProtectedFolder(string path)
{
    var security = new DirectorySecurity();
    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    var folder = new DirectoryInfo(path);
    if (folder.Exists) folder.SetAccessControl(security); else folder.Create(security);
    return folder.FullName;
}
