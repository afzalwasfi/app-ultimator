using System.Net;
using System.Security.Cryptography;
using System.Text;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using AppUltimator.Core.Sources;
using AppUltimator.Core.Sources.Windows;

namespace AppUltimator.Tests.Sources;

public sealed class WebCatalogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeWeb(Func<Uri, (HttpStatusCode Code, string Body)> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!);
            var (code, body) = answer(request.RequestUri!);
            var response = new HttpResponseMessage(code) { Content = new StringContent(body) };
            if (code == HttpStatusCode.Forbidden)
            {
                response.Headers.Add("x-ratelimit-reset", DateTimeOffset.UtcNow.AddSeconds(1770).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return Task.FromResult(response);
        }
    }

    private sealed class FakeLauncher(int? code) : IInstallerLauncher
    {
        public List<(string File, IReadOnlyList<string> Arguments, bool Elevate, bool Existed)> Runs { get; } = [];

        public Task<int?> RunAsync(string file, IReadOnlyList<string> arguments, bool elevate, bool hidden)
        {
            Runs.Add((file, arguments, elevate, File.Exists(file)));
            return Task.FromResult(code);
        }
    }

    private static readonly string AnySha = new('a', 64);

    private static string Asset(string name, string? sha) =>
        $$"""{"name":"{{name}}","browser_download_url":"https://github.com/o/r/releases/download/v1/{{name}}","digest":{{(sha is null ? "null" : $"\"sha256:{sha}\"")}}}""";

    private static string Release(params string[] assets) => $$"""{"tag_name":"v1.2","assets":[{{string.Join(',', assets)}}]}""";

    private static AppItem Item(string source, string id) => new() { SourceId = source, SourceName = source, Id = id, Name = id, Status = AppStatus.NotInstalled };

    [Theory]
    [InlineData("App-setup-x64.exe", "App-portable-x64.exe", "App-setup-x64.exe", "App-setup-arm64.exe", "App.zip")]
    [InlineData("App-x64.msi", "App-x86.msi", "App-x64.msi", "App-setup-x64.exe")]
    [InlineData("App.msi", "App.msi", "App-linux.AppImage")]
    [InlineData(null, "App.exe", "App.zip", "App-arm64.msi")]
    public void The_installer_for_this_pc_is_picked(string? expected, params string[] names) =>
        Assert.Equal(expected, GitHubSource.PickInstaller(Release([.. names.Select(n => Asset(n, AnySha))]), arm: false)?.Name);

    [Fact]
    public void An_installer_without_a_checksum_is_never_picked() =>
        Assert.Null(GitHubSource.PickInstaller(Release(Asset("App-setup.exe", null)), arm: false));

    [Theory]
    [InlineData(true, UpdateStage.Succeeded, 1)]
    [InlineData(false, UpdateStage.Failed, 0)]
    public async Task A_download_only_runs_when_its_checksum_matches(bool honest, UpdateStage expected, int runs)
    {
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(honest ? "installer" : "other")));
        var web = new FakeWeb(u => (HttpStatusCode.OK, u.Host == "api.github.com" ? Release(Asset("App-setup.exe", sha)) : "installer"));
        var launcher = new FakeLauncher(0);
        var reports = new List<UpdateReport>();
        await new GitHubSource(new HttpClient(web), launcher, NullAppLog.Instance, _folder).InstallAsync([Item("github", "o/r")], reports.Add, CancellationToken.None);

        Assert.Equal(expected, reports[^1].Stage);
        Assert.Equal(runs, launcher.Runs.Count);
        Assert.All(launcher.Runs, r => Assert.True(r.Existed));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public async Task GitHub_lists_only_established_projects_with_an_installer_and_explains_its_limit()
    {
        var limited = false;
        var web = new FakeWeb(u => limited ? (HttpStatusCode.Forbidden, "") : u.AbsolutePath switch
        {
            "/search/repositories" => (HttpStatusCode.OK, """{"items":[{"full_name":"a/app","name":"app","stargazers_count":34567},{"full_name":"b/library","name":"library","stargazers_count":999},{"full_name":"c/none","name":"none","stargazers_count":999}]}"""),
            "/repos/a/app/releases/latest" => (HttpStatusCode.OK, Release(Asset("app-setup.exe", AnySha))),
            "/repos/b/library/releases/latest" => (HttpStatusCode.OK, Release(Asset("library.zip", AnySha))),
            _ => (HttpStatusCode.NotFound, ""),
        });
        var source = new GitHubSource(new HttpClient(web), new FakeLauncher(0), NullAppLog.Instance, _folder);
        var found = Assert.Single(await source.SearchAsync("share user:evil", CancellationToken.None));
        Assert.Equal(("a/app", "1.2", "a/app, 34.6k stars"), (found.Id, found.AvailableVersion, found.Description));
        var asked = Uri.UnescapeDataString(web.Asked[0].Query);
        Assert.Contains("stars:>=100", asked);
        Assert.DoesNotContain("user:", asked);

        limited = true;
        Assert.Contains("in 30 minutes", (await Assert.ThrowsAsync<SourceException>(() => source.SearchAsync("other", CancellationToken.None))).Message);
    }

    [Theory]
    [InlineData("7zip", "7zip", "7-Zip 26.01 (x64)", "7zip.7zip", AppStatus.UpToDate, true)]
    [InlineData("git", "git", "GitHub Desktop", "GitHub.GitHubDesktop", AppStatus.UpToDate, false)]
    [InlineData("vlc", "vlc", "VLC media player 3.0", "X86\\VLC", AppStatus.NotChecked, false)]
    [InlineData("sharex", "ShareX (Install)", "ShareX", "ShareX.ShareX", AppStatus.NotInstalled, true)]
    [InlineData("git", "Git", "Git Extensions", "GitExtensionsTeam.GitExtensions", AppStatus.NotInstalled, false)]
    public void A_package_winget_can_handle_is_listed_once(string id, string name, string wingetName, string wingetId, AppStatus status, bool repeated)
    {
        var items = UpdateEngine.WithoutRepeats([Item("winget", wingetId) with { Name = wingetName, Status = status }, Item("chocolatey", id) with { Name = name, Status = status }]);
        Assert.Equal(repeated ? 1 : 2, items.Count);
    }

    [Fact]
    public async Task A_big_catalog_leaves_room_for_the_others()
    {
        var rows = string.Concat(Enumerable.Range(100, 90).Select(n => $"Video {n}  Maker.Video{n} 1.0     winget\n"));
        var runner = new FakeRunner((_, _) => FakeRunner.Ok("Name       Id             Version Source\n--------------------------------------\n" + rows));
        var http = new HttpClient(new FakeWeb(_ => (HttpStatusCode.OK, Feed)));
        var engine = new UpdateEngine(
            [
                new WingetSource(runner, NullAppLog.Instance, () => "winget"),
                new ChocolateySource(http, runner, new FakeLauncher(0), NullAppLog.Instance, () => null, () => null),
            ], NullAppLog.Instance);
        var (items, _) = await engine.SearchAsync("video", CancellationToken.None);
        Assert.Equal(40, items.Count(i => i.SourceId == "winget"));
        Assert.Equal(2, items.Count(i => i.SourceId == "chocolatey"));
    }

    [Fact]
    public void A_store_listing_with_the_same_name_does_not_hide_the_real_project() =>
        Assert.Equal(2, UpdateEngine.WithoutRepeats([Item("winget", "9ABC") with { Name = "App", SourceName = "Microsoft Store" }, Item("github", "o/App")]).Count);

    /// <summary>Run by hand: downloads a small real file and checks it, without starting it.</summary>
    [Fact(Explicit = true)]
    public async Task A_real_download_is_checked_and_marked()
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AppUltimator");
        using var release = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(new Uri("https://api.github.com/repos/jqlang/jq/releases/latest"), TestContext.Current.CancellationToken));
        var asset = release.RootElement.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString() == "jq-windows-i386.exe");
        var source = new GitHubSource(http, new FakeLauncher(0), NullAppLog.Instance, _folder);
        var file = await source.DownloadAsync(new("jq-windows-i386.exe", new Uri(asset.GetProperty("browser_download_url").GetString()!), asset.GetProperty("digest").GetString()![7..]));
        Assert.True(new FileInfo(file).Length > 100_000);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("ZoneId=3", await File.ReadAllTextAsync($"{file}:Zone.Identifier", TestContext.Current.CancellationToken));
        }
    }

    private const string Feed = """
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:d="http://schemas.microsoft.com/ado/2007/08/dataservices" xmlns:m="http://schemas.microsoft.com/ado/2007/08/dataservices/metadata">
          <entry><title>vlc</title><m:properties><d:Version>3.0.24</d:Version><d:Title>VLC media player</d:Title><d:DownloadCount>22558095</d:DownloadCount></m:properties></entry>
          <entry><title>vlc.install</title><m:properties><d:Version>3.0.24</d:Version><d:Title>VLC (Install)</d:Title></m:properties></entry>
          <entry><title>vlc-skins</title><m:properties><d:Version>1.0</d:Version><d:Title></d:Title><d:DownloadCount>900</d:DownloadCount></m:properties></entry>
        </feed>
        """;

    [Fact]
    public async Task Apps_that_winget_has_are_not_repeated_from_other_catalogs()
    {
        var runner = new FakeRunner((_, _) => FakeRunner.Ok("Name             Id           Version Source\n-----------------------------------------\nVLC media player VideoLAN.VLC 3.0.24  winget\n"));
        var http = new HttpClient(new FakeWeb(_ => (HttpStatusCode.OK, Feed)));
        var engine = new UpdateEngine(
            [
                new WingetSource(runner, NullAppLog.Instance, () => "winget"),
                new ChocolateySource(http, runner, new FakeLauncher(0), NullAppLog.Instance, () => null, () => null),
            ], NullAppLog.Instance);
        var (items, errors) = await engine.SearchAsync("vlc", CancellationToken.None);
        Assert.Empty(errors);
        Assert.Equal(["VideoLAN.VLC", "vlc-skins"], items.Select(i => i.Id));
        Assert.Single(engine.ScanSources);
        Assert.Null(engine.SetupFor(items.Take(1)));
        Assert.Equal("Chocolatey", engine.SetupFor(items));
    }

    [Fact]
    public void Chocolatey_lists_are_read_without_helper_packages()
    {
        var items = ChocolateySource.Combine("chocolatey|2.8.0\r\nvlc|3.0.20\r\nvlc.install|3.0.20\r\ngit|2.56\r\n", "vlc|3.0.20|3.0.24|false\r\n");
        Assert.Equal([("vlc", AppStatus.UpdateAvailable), ("git", AppStatus.UpToDate)], items.Select(i => (i.Id, i.Status)));
    }

    [Theory]
    [InlineData(0, UpdateStage.Succeeded, UpdateStage.Succeeded)]
    [InlineData(null, UpdateStage.Skipped, UpdateStage.Skipped)]
    [InlineData(1, UpdateStage.Succeeded, UpdateStage.Failed)]
    public async Task Chocolatey_is_set_up_once_and_asks_for_permission_once(int? code, UpdateStage first, UpdateStage second)
    {
        string? choco = null;
        var runner = new FakeRunner((tool, a) =>
        {
            if (tool == "winget")
            {
                choco = "choco";
            }

            return FakeRunner.Ok(a[0] == "list" ? "good|1.0\n" : string.Empty);
        });
        var launcher = new FakeLauncher(code);
        var source = new ChocolateySource(new HttpClient(new FakeWeb(_ => default)), runner, launcher, NullAppLog.Instance, () => choco, () => "winget");
        var last = new Dictionary<string, UpdateStage>();
        await source.InstallAsync([Item("chocolatey", "good"), Item("chocolatey", "bad"), Item("chocolatey", "--evil")], r => last[r.Item.Id] = r.Stage, CancellationToken.None);

        var run = Assert.Single(launcher.Runs);
        Assert.True(run.Elevate);
        Assert.Equal(["install", "good", "bad", "--yes", "--no-progress"], run.Arguments);
        Assert.Single(runner.Calls, c => c.Tool == "winget");
        Assert.Equal((first, second), (last["good"], last["bad"]));
    }
}
