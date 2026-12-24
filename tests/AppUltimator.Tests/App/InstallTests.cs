using AppUltimator.App.Settings;
using AppUltimator.App.ViewModels;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using AppUltimator.Core.Sources;
using AppUltimator.Core.Sources.Linux;
using AppUltimator.Core.Sources.Windows;

namespace AppUltimator.Tests.App;

public sealed class InstallTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private MainViewModel Create(IUpdateSource source) =>
        new(new UpdateEngine([source], NullAppLog.Instance), NullAppLog.Instance, new SettingsStore(Path.Combine(_folder, "settings.json"), NullAppLog.Instance), isDemo: true);

    private static CatalogAppViewModel App(MainViewModel vm, string name) => vm.Install.Groups.SelectMany(g => g.Apps).Single(a => a.Name == name);

    [Fact]
    public async Task The_catalog_opens_first_and_a_scan_marks_what_is_installed()
    {
        var vm = Create(new DemoSource());
        await vm.Install.Loaded;
        Assert.True(vm.IsInstallPage);
        await vm.ScanAsync();
        Assert.True(vm.IsInstallPage);
        Assert.False(App(vm, "7-Zip").CanSelect);
        Assert.True(App(vm, "Spotify").CanSelect);

        vm.Sections[(int)Section.Updates].IsSelected = true;
        Assert.False(vm.IsInstallPage);
        Assert.False(vm.InstallNav.IsSelected);
    }

    [Fact]
    public async Task Ticked_apps_are_counted_and_survive_a_search()
    {
        var vm = Create(new DemoSource());
        await vm.Install.Loaded;
        Assert.False(vm.Install.PrimaryCommand.CanExecute(null));
        App(vm, "Spotify").IsSelected = true;
        App(vm, "Steam").IsSelected = true;
        Assert.Equal(("Install 2 apps", "2 selected: Spotify, Steam"), (vm.Install.PrimaryText, vm.Install.SelectionText));

        await vm.Install.SearchAsync("signal");
        Assert.Equal("Signal", Assert.Single(vm.Install.Groups.SelectMany(g => g.Apps)).Name);
        Assert.Equal("Install 2 apps", vm.Install.PrimaryText);
        await vm.Install.SearchAsync("");
        Assert.True(App(vm, "Steam").IsSelected);

        vm.Install.ClearCommand.Execute(null);
        Assert.False(App(vm, "Steam").IsSelected);
        Assert.False(vm.Install.ShowSelection);
    }

    [Fact]
    public async Task Updating_waits_while_apps_are_installed()
    {
        var vm = Create(new DemoSource());
        await vm.Install.Loaded;
        await vm.ScanAsync();
        App(vm, "Spotify").IsSelected = true;
        _ = vm.Install.InstallAsync();
        Assert.True(vm.Install.IsInstalling);
        Assert.False(vm.PrimaryCommand.CanExecute(null));
        await vm.UpdateAsync();
        Assert.Equal(AppPhase.Results, vm.Phase);
    }

    [Fact]
    public void Popular_apps_have_a_source_and_appear_once()
    {
        Assert.All(PopularApps.All, a => Assert.True(a.Winget is not null || a.Flathub is not null || a.Package is not null));
        Assert.Equal(PopularApps.All.Count, PopularApps.All.Select(a => a.Name).Distinct().Count());
        Assert.All(PopularApps.All.Where(a => a.Package is not null), a => Assert.True(PackageLists.IsPackageName(a.Package!)));
    }

    [Fact]
    public async Task Winget_search_puts_the_known_app_first_and_reads_no_version_from_the_match_column()
    {
        const string Table = """
            Name                       Id                         Version    Match        Source
            -------------------------------------------------------------------------------------
            VLC                        XPDM1ZW6815MQM             Unknown                 msstore
            VLC media player           VideoLAN.VLC               3.0.24     Moniker: vlc winget
            pympress                   Cimbali.pympress           1.8.6      Tag: vlc     winget
            """;
        var runner = new FakeRunner((_, _) => FakeRunner.Ok(Table));
        var engine = new UpdateEngine([new WingetSource(runner, NullAppLog.Instance, () => "winget")], NullAppLog.Instance);
        var (items, errors) = await engine.SearchAsync(" vlc ", CancellationToken.None);

        Assert.Empty(errors);
        Assert.Equal(["VideoLAN.VLC", "XPDM1ZW6815MQM", "Cimbali.pympress"], items.Select(i => i.Id));
        Assert.Equal(["3.0.24", null, "1.8.6"], items.Select(i => i.AvailableVersion));
        Assert.All(items, i => Assert.Equal(AppStatus.NotInstalled, i.Status));
        Assert.Contains("--query=vlc", runner.Calls[0].Args);
        Assert.Contains("msstore", WingetSource.InstallArguments(items[1]));
    }

    [Fact]
    public async Task A_phrase_the_catalog_does_not_know_is_looked_up_word_by_word()
    {
        var engine = new UpdateEngine([new DemoSource()], NullAppLog.Instance);
        Assert.Equal("VLC media player", Assert.Single((await engine.SearchAsync("vlc player", CancellationToken.None)).Items).Name);
    }

    [Theory]
    [InlineData("apt", "vlc - multimedia player and streamer\nvlc-bin - binaries - from VLC\n", "vlc", "multimedia player and streamer", 2)]
    [InlineData("dnf", "vlc\tThe player\n\nvlc\tThe player\nvlc-core\tCore\n", "vlc", "The player", 2)]
    [InlineData("zypper", "S | Name     | Summary    | Type\n--+----------+------------+--------\n  | vlc      | Player     | package\ni | vlc-lang | Languages  | package\n", "vlc", "Player", 2)]
    [InlineData("pacman", "extra/vlc 3.0.21-1 [installed]\n    Free player\nextra/phonon-vlc 0.12-1 (kde)\n    Backend\n", "vlc", "Free player", 2)]
    public void Package_searches_are_read(string manager, string output, string name, string summary, int count)
    {
        var found = PackageLists.ParseSearch(manager, output);
        Assert.Equal((name, summary), found[0]);
        Assert.Equal(count, found.Count);
    }

    [Fact]
    public void Snap_searches_are_read()
    {
        var found = PackageLists.ParseSnapFind("Name    Version   Publisher     Notes    Summary\nvlc     3.0.20    videolan**    -        The ultimate media player\ncode    1.95      vscode**      classic  Code editing. Redefined.\n");
        Assert.Equal(("vlc", "3.0.20", "-", "The ultimate media player"), found[0]);
        Assert.Equal("classic", found[1].Notes);
    }

    [Fact]
    public async Task Several_packages_install_in_one_transaction_with_names_as_arguments()
    {
        var runner = new FakeRunner((_, _) => FakeRunner.Ok());
        var tools = new LinuxTools(runner, NullAppLog.Instance, t => t);
        var source = new DistroPackageSource(tools, NullAppLog.Instance, () => new Dictionary<string, string>(), () => false);
        AppItem[] items = [StubSource.App("vlc", source: "apt"), StubSource.App("gimp", source: "apt"), StubSource.App("--bad", source: "apt")];
        await source.InstallAsync(items, _ => { }, CancellationToken.None);

        var call = Assert.Single(runner.Calls);
        Assert.Equal(["app-ultimator", "vlc", "gimp"], call.Args.TakeLast(3));
        Assert.Contains(call.Args, a => a.Contains("install \"$@\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Flatpak_only_offers_remotes_the_user_has()
    {
        var remotes = string.Empty;
        var runner = new FakeRunner((_, a) => FakeRunner.Ok(a[0] == "remotes" ? remotes : string.Empty));
        var source = new FlatpakSource(new LinuxTools(runner, NullAppLog.Instance, t => t), NullAppLog.Instance);
        Assert.Empty(await source.PopularAsync(CancellationToken.None));

        remotes = "flathub\tsystem\nflathub\tuser\n";
        var firefox = (await source.PopularAsync(CancellationToken.None)).Single(i => i.Name == "Mozilla Firefox");
        await source.InstallAsync([firefox], _ => { }, CancellationToken.None);
        Assert.Equal(["install", "-y", "--noninteractive", "--app", "--user", "flathub", "org.mozilla.firefox"], runner.Calls[^1].Args);
    }
}
