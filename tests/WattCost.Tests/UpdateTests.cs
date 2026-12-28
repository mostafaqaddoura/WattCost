using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using WattCost.Core.Updates;
using WattCost.Core.ViewModels;

namespace WattCost.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string Same = "the same in both versions", Changed = "new content";
    private static readonly Version New = new(1, 4, 0);
    private readonly FileText _text = new("en-US", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
    private readonly string _root = Directory.CreateTempSubdirectory("wattcost-update-").FullName;
    private readonly GitHub _web = new();
    private readonly HttpClient _http;
    private readonly byte[] _small = RandomNumberGenerator.GetBytes(300_000), _full = RandomNumberGenerator.GetBytes(900_000);

    public UpdateTests()
    {
        _http = new HttpClient(_web);
        Directory.CreateDirectory(Path.Combine(_root, "app"));
        File.WriteAllText(Path.Combine(_root, "app", "same.dll"), Same);
        File.WriteAllText(Path.Combine(_root, "app", "WattCost.dll"), "old content");
        _web.Files["latest"] = Encoding.UTF8.GetBytes("{\"tag_name\":\"v1.4.0\"}");
        _web.Files["WattCost-1.4.0-update.exe"] = _small;
        _web.Files["WattCost-1.4.0-setup.exe"] = _full;
        Publish(Manifest());
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static string Hash(string data) => Hash(Encoding.UTF8.GetBytes(data));
    private void Publish(ReleaseManifest m) => _web.Files["WattCost-1.4.0-files.json"] = JsonSerializer.SerializeToUtf8Bytes(m);

    private ReleaseManifest Manifest() => new("1.4.0", new ReleaseFile("WattCost-1.4.0-setup.exe", _full.Length, Hash(_full)),
        new SmallUpdate("WattCost-1.4.0-update.exe", _small.Length, Hash(_small), ["app/WattCost.dll"]),
        new Dictionary<string, string> { ["app/same.dll"] = Hash(Same), ["app/WattCost.dll"] = Hash(Changed) });

    private string Downloads => Path.Combine(_root, "downloads");
    private UpdatePackage Package() => new(_http, "me/WattCost", _root, Downloads) { RetryDelay = TimeSpan.Zero, Stall = TimeSpan.FromSeconds(5) };
    private UpdateViewModel Vm(Installer installer, TimeProvider? time = null) =>
        new(new UpdateChecker(_http, "me/WattCost", new Version(1, 3, 0)), Package(), installer, _text, time ?? new FakeTimeProvider());

    [Fact]
    public async Task Small_update_only_when_every_other_file_is_the_same()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("WattCost-1.4.0-update.exe", (await Package().FindAsync(New, ct)).Name);
        File.WriteAllText(Path.Combine(_root, "app", "same.dll"), "from another version");
        Assert.Equal("WattCost-1.4.0-setup.exe", (await Package().FindAsync(New, ct)).Name);
        File.Delete(Path.Combine(_root, "app", "same.dll"));
        Assert.Equal("WattCost-1.4.0-setup.exe", (await Package().FindAsync(New, ct)).Name);
        Publish(Manifest() with { Update = null });
        Assert.Equal("WattCost-1.4.0-setup.exe", (await Package().FindAsync(New, ct)).Name);
    }

    [Fact]
    public async Task Bad_lists_are_refused()
    {
        var good = Manifest();
        ReleaseManifest[] bad = [good with { Version = "1.3.0" }, good with { Setup = good.Setup with { Name = @"..\WattCost-1.4.0-setup.exe" } },
            good with { Setup = good.Setup with { Size = 0 } }, good with { Update = good.Update! with { Sha256 = "" } }];
        foreach (var m in bad)
        {
            Publish(m);
            await Assert.ThrowsAsync<UpdateException>(() => Package().FindAsync(New, TestContext.Current.CancellationToken));
        }
        foreach (var json in new[] { "", "null", "{}", "<html>" })
        {
            _web.Files["WattCost-1.4.0-files.json"] = Encoding.UTF8.GetBytes(json);
            await Assert.ThrowsAsync<UpdateException>(() => Package().FindAsync(New, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_connection_continues_where_it_stopped(bool ranges)
    {
        (_web.BreakAfter, _web.Breaks, _web.Ranges) = (100_000, 2, ranges);
        var path = await Package().DownloadAsync(New, Manifest().Update!, null, TestContext.Current.CancellationToken);
        Assert.Equal(_small, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(ranges ? [0L, 100_000, 200_000] : [0L, 0, 0], _web.Starts);
    }

    [Fact]
    public async Task Damaged_wrong_or_missing_downloads_are_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var file = Manifest().Update!;
        _web.Files[file.Name] = [.. _small.Reverse()];
        await Assert.ThrowsAsync<UpdateException>(() => Package().DownloadAsync(New, file, null, ct));
        _web.Files[file.Name] = [.. _small, 1];
        await Assert.ThrowsAsync<UpdateException>(() => Package().DownloadAsync(New, file, null, ct));
        _web.Files.Remove(file.Name);
        await Assert.ThrowsAsync<UpdateException>(() => Package().DownloadAsync(New, file, null, ct));
    }

    [Fact]
    public async Task Checked_installer_cannot_be_replaced()
    {
        var file = Manifest().Update!;
        var path = await Package().DownloadAsync(New, file, null, TestContext.Current.CancellationToken);
        using (UpdatePackage.OpenChecked(path, file.Sha256))
        {
            Assert.Throws<IOException>(() => File.WriteAllText(path, "other"));
            Assert.Throws<IOException>(() => File.Delete(path));
        }
        File.WriteAllText(path, "other");
        Assert.Throws<UpdateException>(() => UpdatePackage.OpenChecked(path, file.Sha256));
        Package().CleanUp();
        Assert.False(Directory.Exists(Downloads));
    }

    [Fact]
    public async Task Update_is_offered_downloaded_and_installed()
    {
        var installer = new Installer();
        var vm = Vm(installer);
        Assert.False(vm.InstallCommand.CanExecute(null));
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal((UpdateStage.Available, "Version 1.4.0 is ready. Download size: 0.3 MB."), (vm.Stage, vm.Message));
        Assert.Equal("https://github.com/me/WattCost/releases/tag/v1.4.0", vm.NewsPage?.ToString());
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal((Path.Combine(Downloads, "WattCost-1.4.0-update.exe"), Hash(_small)), installer.Installed);
        // Coming back means that Windows' approval was refused, so it can be tried again.
        Assert.Equal((UpdateStage.Failed, _text["Update_NotInstalled"]), (vm.Stage, vm.Message));
        Assert.True(vm.InstallCommand.CanExecute(null));

        _web.Files.Remove("WattCost-1.4.0-update.exe");
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal((UpdateStage.Failed, _text["Update_Failed"]), (vm.Stage, vm.Message));
    }

    [Fact]
    public async Task Newest_version_offline_and_releases_without_a_list_are_explained()
    {
        var vm = Vm(new Installer());
        _web.Files.Remove("WattCost-1.4.0-files.json");
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal("Version 1.4.0 is ready. Download it from its page.", vm.Message);
        Assert.False(vm.InstallCommand.CanExecute(null));
        Assert.True(vm.HasUpdate);

        _web.Files["latest"] = Encoding.UTF8.GetBytes("{\"tag_name\":\"v1.3.0\"}");
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal((UpdateStage.Latest, _text["Update_Latest"], false), (vm.Stage, vm.Message, vm.HasUpdate));

        _web.Files.Remove("latest");
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal((UpdateStage.Failed, _text["Update_Offline"]), (vm.Stage, vm.Message));
    }

    [Fact]
    public async Task Download_can_be_cancelled_and_a_daily_check_leaves_it_alone()
    {
        var time = new FakeTimeProvider();
        var vm = Vm(new Installer(), time);
        using var closing = new CancellationTokenSource();
        var daily = vm.RunAsync(closing.Token);
        await Until(() => vm.Stage == UpdateStage.Available);
        // The next check is still waiting for its answer when the person starts the update.
        (_web.Hold, _web.HoldCheck) = (new TaskCompletionSource(), new TaskCompletionSource());
        // The timer for the next day may not be set yet.
        await Until(() => { time.Advance(TimeSpan.FromDays(1)); return _web.Checks == 2; });
        var install = vm.InstallCommand.ExecuteAsync(null);
        await Until(() => _web.Starts.Count == 1);
        _web.HoldCheck.SetResult();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(UpdateStage.Downloading, vm.Stage);
        vm.InstallCancelCommand.Execute(null);
        await install;
        Assert.Equal(UpdateStage.Available, vm.Stage);
        Assert.True(vm.InstallCommand.CanExecute(null));
        await closing.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => daily);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    public void Dispose()
    {
        _http.Dispose();
        _web.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class Installer : IUpdateInstaller
    {
        public (string Path, string Sha256) Installed { get; private set; }
        public Task InstallAsync(string path, string sha256) { Installed = (path, sha256); return Task.CompletedTask; }
    }

    /// <summary>Serves a release, and can lose the connection on the way.</summary>
    private sealed class GitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public List<long> Starts { get; } = [];
        public int Checks { get; private set; }
        public int Breaks { get; set; }
        public int BreakAfter { get; set; }
        public bool Ranges { get; set; } = true;
        public TaskCompletionSource? Hold { get; set; }
        public TaskCompletionSource? HoldCheck { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = request.RequestUri!.Segments[^1];
            if (name == "latest")
            {
                Checks++;
                if (HoldCheck is { } check) await check.Task.WaitAsync(cancellationToken);
            }
            if (!Files.TryGetValue(name, out var data)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (!name.EndsWith(".exe", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            var from = Ranges && request.Headers.Range is { } range ? range.Ranges.First().From ?? 0 : 0;
            Starts.Add(from);
            if (Hold is { } hold) await hold.Task.WaitAsync(cancellationToken);
            var rest = data[(int)from..];
            Stream body = Breaks-- > 0 ? new Broken(rest[..BreakAfter]) : new MemoryStream(rest);
            var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(body) };
            if (from > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            return response;
        }
    }

    private sealed class Broken(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            await base.ReadAsync(buffer, cancellationToken) is > 0 and var read ? read : throw new HttpIOException(HttpRequestError.ResponseEnded);
    }
}
