using AppUltimator.App.Settings;
using AppUltimator.App.ViewModels;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using AppUltimator.Core.Sources;
using AppUltimator.Core.Sources.Linux;
using AppUltimator.Core.Sources.Windows;

namespace AppUltimator.Tests.App;

public sealed class UninstallTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private MainViewModel Create(IUpdateSource source) =>
        new(new UpdateEngine([source], NullAppLog.Instance), NullAppLog.Instance, new SettingsStore(Path.Combine(_folder, "settings.json"), NullAppLog.Instance), isDemo: true);

    private static InstalledAppViewModel App(MainViewModel vm, string name) => vm.Uninstall.Groups.SelectMany(g => g.Apps).Single(a => a.Name == name);

    private static AppItem Item(string id, string name = "x", string source = "winget") => new() { SourceId = source, SourceName = source, Id = id, Name = name, InstalledVersion = "1.0", Status = AppStatus.UpToDate };

    /// <summary>Records what it is asked to remove. What is in <see cref="Stubborn"/> says it went but stays.</summary>
    private sealed class Computer(params string[] names) : IUpdateSource, IAppRemover
    {
        private readonly List<string> _names = [.. names];

        public HashSet<string> Stubborn { get; } = [];

        public List<string> Asked { get; } = [];

        public string Id => "winget";

        public string Name => "Test";

        public bool IsPresent => true;

        public Task<SourceScan> ScanAsync(CancellationToken ct) => Task.FromResult(new SourceScan([.. _names.Select(n => Item(n, n))]));

        public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) => Task.CompletedTask;

        public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) => Task.FromResult<AppDetails?>(null);

        public bool CanRemove(AppItem item) => item.Name != "System";

        public Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
        {
            foreach (var item in items)
            {
                Asked.Add(item.Name);
                if (!Stubborn.Contains(item.Name))
                {
                    _names.Remove(item.Name);
                }

                report(new UpdateReport(item, UpdateStage.Succeeded));
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Nothing_is_removed_before_the_second_click()
    {
        var computer = new Computer("A", "B", "C", "System");
        var vm = Create(computer);
        vm.UninstallNav.IsSelected = true;
        await vm.ScanAsync();
        Assert.True(vm.IsUninstallPage);
        Assert.False(vm.IsUpdatePage);
        Assert.Equal(["A", "B", "C"], vm.Uninstall.Groups.SelectMany(g => g.Apps).Select(a => a.Name));
        Assert.False(vm.Uninstall.PrimaryCommand.CanExecute(null));

        App(vm, "A").IsSelected = true;
        App(vm, "C").IsSelected = true;
        await vm.Uninstall.UninstallAsync();
        vm.Uninstall.PrimaryCommand.Execute(null);
        Assert.True(vm.Uninstall.IsConfirming);
        Assert.Equal(["A", "C"], vm.Uninstall.Run.Select(r => r.Name));
        Assert.Empty(computer.Asked);

        vm.CloseOverlayCommand.Execute(null);
        Assert.True(vm.Uninstall.IsBrowsing);
        Assert.True(App(vm, "A").IsSelected);
        Assert.Empty(computer.Asked);
    }

    [Fact]
    public async Task Several_go_in_one_run_and_one_that_is_still_there_is_not_called_uninstalled()
    {
        var computer = new Computer("A", "B", "C");
        computer.Stubborn.Add("B");
        var vm = Create(computer);
        await vm.ScanAsync();
        App(vm, "A").IsSelected = true;
        App(vm, "B").IsSelected = true;
        vm.Uninstall.OnUi = action =>
        {
            action();
            return Task.CompletedTask;
        };
        vm.Uninstall.AskFirst();
        var scanned = new TaskCompletionSource();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Phase) && vm.Phase == AppPhase.Results)
            {
                scanned.TrySetResult();
            }
        };
        await vm.Uninstall.UninstallAsync();
        await scanned.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(["A", "B"], computer.Asked);
        Assert.Equal("1 app uninstalled", vm.Uninstall.Headline);
        Assert.Equal(["Uninstalled", "Not uninstalled"], vm.Uninstall.Run.Select(r => r.StatusText));
        vm.Uninstall.PrimaryCommand.Execute(null);
        Assert.True(App(vm, "B").IsSelected);
    }

    [Fact]
    public async Task The_engine_refuses_what_is_protected()
    {
        var computer = new Computer("System", "A");
        var engine = new UpdateEngine([computer], NullAppLog.Instance);
        var reports = new List<UpdateReport>();
        await engine.UninstallAsync([Item("System", "System"), Item("A", "A")], reports.Add, CancellationToken.None);
        Assert.Equal(["A"], computer.Asked);
        Assert.Contains(reports, r => r.Item.Name == "System" && r.Stage == UpdateStage.Failed);
    }

    [Theory]
    [InlineData("Microsoft.AppInstaller", "App Installer", false, false)]
    [InlineData("MSIX\\Microsoft.WindowsStore_22611.1401.10.0_x64__8wekyb3d8bbwe", "Microsoft Store", false, false)]
    [InlineData("MSIX\\Microsoft.UI.Xaml.2.3_2.32002.13001.0_x64__8wekyb3d8bbwe", "Microsoft.UI.Xaml.2.3", false, false)]
    [InlineData("MSIX\\Microsoft.Winget.Source_2026.1224_neutral__8wekyb3d8bbwe", "Source", false, false)]
    [InlineData("ARP\\User\\X64\\{6C3841F7-919E-4C85-8D3F-4FE0D915D3E1}_is1", "App Ultimator", false, false)]
    [InlineData("ARP\\Machine\\X64\\{B8D9}", "Update for x64-based Windows Systems (KB5001716)", false, false)]
    [InlineData("Microsoft.Edge", "Microsoft Edge", false, false)]
    [InlineData("Microsoft.Ed…", "Truncated", false, false)]
    [InlineData("MSIX\\Microsoft.Windows.Photos_2026_x64__8wekyb3d8bbwe", "Microsoft Photos", true, false)]
    [InlineData("MSIX\\Microsoft.WindowsCalculator_11_x64__8wekyb3d8bbwe", "Windows Calculator", true, false)]
    [InlineData("ARP\\User\\X64\\{295D4BC3}_is1", "Driver Ultimator", true, false)]
    [InlineData("VideoLAN.VLC", "VLC media player", true, false)]
    [InlineData("Microsoft.VCRedist.2015+.x64", "Microsoft Visual C++ v14 Redistributable (x64)", true, true)]
    [InlineData("Microsoft.DotNet.DesktopRuntime.10", "Microsoft Windows Desktop Runtime", true, true)]
    [InlineData("ARP\\Machine\\X86\\{8e17}", "Intel(R) Chipset Device Software", true, true)]
    public void Parts_of_windows_are_kept_and_shared_parts_are_marked(string id, string name, bool removable, bool warned)
    {
        var source = new WingetSource(new FakeRunner((_, _) => FakeRunner.Ok()), NullAppLog.Instance, () => "winget");
        Assert.Equal((removable, warned), (source.CanRemove(Item(id, name)), removable && source.RemovalWarning(Item(id, name)) is not null));
    }

    [Fact]
    public void Only_dead_winget_folders_leave_the_path() => Assert.Equal(
        @"%USERPROFILE%\bin;;C:\Gone;C:\W\Packages\kept",
        WingetSource.WithoutDeadPackages(@"%USERPROFILE%\bin;;C:\Gone;C:\W\Packages\dead\x;C:\W\Packages\kept", @"C:\W\Packages", p => p.EndsWith("kept", StringComparison.Ordinal)));

    private sealed class Launcher(int? exit, Action run) : IInstallerLauncher
    {
        public List<IReadOnlyList<string>> Runs { get; } = [];

        public Task<int?> RunAsync(string file, IReadOnlyList<string> arguments, bool elevate, bool hidden)
        {
            Assert.True(elevate);
            Assert.True(!OperatingSystem.IsWindows() || Path.IsPathRooted(file)); // Linux has no system folder to put in front.
            Runs.Add(arguments);
            run();
            return Task.FromResult(exit);
        }
    }

    [Theory]
    [InlineData(false, UpdateStage.Succeeded, UpdateStage.Failed)]
    [InlineData(true, UpdateStage.Skipped, UpdateStage.Skipped)]
    public async Task Programs_installed_for_everyone_go_behind_one_prompt(bool declined, UpdateStage first, UpdateStage second)
    {
        const string A = "{7BF0D356-B652-424E-AE6E-B9C62F5CE614}", B = "{8BF0D356-B652-424E-AE6E-B9C62F5CE614}";
        List<MachineProduct> products = [new(A, "fzf", "1.0"), new(B, "Stubborn", "1.0"), new("{x} & calc", "Evil", "1.0"), new("{y}", "Twice", "1.0"), new("{z}", "Twice", "1.0"),
            new("{9BF0D356-B652-424E-AE6E-B9C62F5CE614}", "Bundle", "1.0", Hidden: true)];
        var launcher = new Launcher(declined ? null : 0, () => products.RemoveAll(p => p.Code == A && !declined));
        var runner = new FakeRunner((_, _) => FakeRunner.Ok());
        var source = new WingetSource(runner, NullAppLog.Instance, () => "winget") { Machine = new MachineInstallers(launcher, () => [.. products], NullAppLog.Instance) };
        var last = new Dictionary<string, UpdateStage>();
        await source.UninstallAsync([Item("junegunn.fzf", "fzf"), Item($@"ARP\Machine\X64\{B}", "Stubborn"), Item("a.Evil", "Evil"), Item("a.Twice", "Twice"), Item("a.Bundle", "Bundle"), Item("a.User", "User")],
            r => last[r.Item.Name] = r.Stage, CancellationToken.None);

        var command = Assert.Single(launcher.Runs)[^1];
        Assert.Contains($"/x {A} /qn", command);
        Assert.Contains($"/x {B} /qn", command);
        Assert.DoesNotContain("calc", command);
        Assert.Equal((first, second), (last["fzf"], last["Stubborn"]));
        Assert.Equal(["a.Evil", "a.Twice", "a.Bundle", "a.User"], runner.Calls.Select(c => c.Args[2]));
    }

    [Theory]
    [InlineData(0, UpdateStage.Succeeded)]
    [InlineData(3010, UpdateStage.SucceededNeedsRestart)]
    public async Task One_program_goes_straight_to_Windows_Installer(int exit, UpdateStage expected)
    {
        const string A = "{7BF0D356-B652-424E-AE6E-B9C62F5CE614}";
        List<MachineProduct> products = [new(A, "fzf", "1.0")];
        var launcher = new Launcher(exit, products.Clear);
        var source = new WingetSource(new FakeRunner((_, _) => FakeRunner.Ok()), NullAppLog.Instance, () => "winget") { Machine = new MachineInstallers(launcher, () => [.. products], NullAppLog.Instance) };
        var last = UpdateStage.Waiting;
        await source.UninstallAsync([Item("junegunn.fzf", "fzf")], r => last = r.Stage, CancellationToken.None);
        Assert.Equal(["/x", A, "/qn", "/norestart"], Assert.Single(launcher.Runs));
        Assert.Equal(expected, last);
    }

    [Fact]
    public async Task Winget_names_the_version_only_when_several_are_installed()
    {
        var runner = new FakeRunner((_, a) => new(a.Contains("--version") ? 0 : unchecked((int)0x8A150016), "", ""));
        var reports = new List<UpdateReport>();
        await new WingetSource(runner, NullAppLog.Instance, () => "winget").UninstallAsync([Item("A.B")], reports.Add, CancellationToken.None);
        Assert.Equal(["uninstall", "--id", "A.B", "--exact", "--silent"], runner.Calls[0].Args.Take(5));
        Assert.Equal(["--version", "1.0"], runner.Calls[1].Args.TakeLast(2));
        Assert.Equal(UpdateStage.Succeeded, reports[^1].Stage);
    }

    [Fact]
    public async Task Linux_sources_remove_by_name_and_keep_what_others_are_built_on()
    {
        var runner = new FakeRunner((_, _) => FakeRunner.Ok());
        var tools = new LinuxTools(runner, NullAppLog.Instance, t => t);
        var distro = new DistroPackageSource(tools, NullAppLog.Instance);
        await distro.UninstallAsync([Item("vlc"), Item("gimp")], _ => { }, CancellationToken.None);
        Assert.Equal(["app-ultimator", "vlc", "gimp"], runner.Calls[^1].Args.TakeLast(3));
        Assert.False(distro.CanRemove(Item("app-ultimator")));
        Assert.False(distro.CanRemove(Item(DistroPackageSource.SystemItemId)));

        await new FlatpakSource(tools, NullAppLog.Instance).UninstallAsync([Item("user/org.gimp.GIMP")], _ => { }, CancellationToken.None);
        Assert.Equal(["uninstall", "-y", "--noninteractive", "--app", "--user", "org.gimp.GIMP"], runner.Calls[^1].Args);

        var snap = new SnapSource(tools, NullAppLog.Instance);
        Assert.Equal([false, false, false, true], new[] { "snapd", "core24", "gnome-46-2404", "firefox" }.Select(n => snap.CanRemove(Item(n))));
    }
}
