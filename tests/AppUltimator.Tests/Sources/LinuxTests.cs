using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using AppUltimator.Core.Sources.Linux;

namespace AppUltimator.Tests.Sources;

public class LinuxTests
{
    private static LinuxTools Tools(FakeRunner runner, params string[] present) =>
        new(runner, NullAppLog.Instance, t => present.Contains(t) ? t : null);

    private static DistroPackageSource Distro(FakeRunner runner, IReadOnlyDictionary<string, string>? menu, params string[] present) =>
        new(Tools(runner, present), NullAppLog.Instance, () => menu ?? new Dictionary<string, string>(), () => false);

    [Fact]
    public void Apt_simulation_lists_upgrades_and_leaves_out_new_and_held_packages()
    {
        var p = PackageLists.ParseAptSimulation(Fixture.Read("linux", "apt-simulate.txt"));
        Assert.Equal(["gimp", "linux-image-generic", "libssl3t64"], p.Select(x => x.Name));
        Assert.Equal(new PackageChange("gimp", "2.10.36-3", "2.10.36-3ubuntu0.24.04.1"), p[0]);
    }

    [Fact]
    public void Dnf_lists_stop_at_obsoletes_and_join_wrapped_names()
    {
        var old = PackageLists.ParseDnf(Fixture.Read("linux", "dnf-check-update.txt"));
        Assert.Equal(8, old.Count);
        Assert.Equal("3:565.77-1.fc41", old[^1].NewVersion);
        Assert.Equal(5, PackageLists.ParseDnf(Fixture.Read("linux", "dnf5-check-upgrade.txt")).Count);
    }

    [Fact]
    public void Zypper_and_pacman_lists_are_read()
    {
        var z = PackageLists.ParseZypper(Fixture.Read("linux", "zypper-list-updates.txt"));
        Assert.Equal(["kernel-default", "kernel-firmware-intel", "vim"], z.Select(p => p.Name));
        var p = PackageLists.ParsePacman(Fixture.Read("linux", "pacman-checkupdates.txt") + "\nheld 1-1 -> 2-1 [ignored]\n");
        Assert.Equal(5, p.Count);
        Assert.Equal(new PackageChange("firefox", "133.0-1", "133.0.3-1"), p[0]);
    }

    [Fact]
    public void Snap_lists_skip_headings_and_messages()
    {
        var s = PackageLists.ParseSnap("Name     Version  Rev    Tracking       Publisher   Notes\ncore22   20241119 1722   latest/stable  canonical**  base\nfirefox  133.0-1  5437   latest/stable  mozilla**   -\n");
        Assert.Equal([("core22", "20241119", "base"), ("firefox", "133.0-1", "-")], s);
        Assert.Empty(PackageLists.ParseSnap("All snaps up to date.\n"));
    }

    [Theory]
    [InlineData("libstdc++6", true)]
    [InlineData("gcc-12:i386", true)]
    [InlineData("-o", false)]
    [InlineData("--allow-downgrades", false)]
    [InlineData("a;reboot", false)]
    [InlineData("a b", false)]
    [InlineData("$(id)", false)]
    [InlineData("a\n", false)]
    [InlineData("", false)]
    public void Only_real_package_names_reach_a_root_command(string name, bool ok) => Assert.Equal(ok, PackageLists.IsPackageName(name));

    [Fact]
    public void Desktop_entries_give_the_name_people_know()
    {
        Assert.Equal("GIMP", DesktopEntries.ParseName(["[Desktop Entry]", "Type=Application", "Name=GIMP", "Name[de]=GIMP DE", "[Desktop Action New]", "Name=New window"]));
        Assert.Null(DesktopEntries.ParseName(["[Desktop Entry]", "Name=Helper", "NoDisplay=true"]));
    }

    [Fact]
    public async Task Apt_programs_are_listed_singly_and_libraries_together()
    {
        var runner = new FakeRunner((_, a) =>
            a.Contains("--simulate") ? FakeRunner.Ok(Fixture.Read("linux", "apt-simulate.txt"))
            : a[0] == "-S" ? FakeRunner.Ok("gimp: /m/gimp.desktop\nvlc-bin, vlc: /m/vlc.desktop\n")
            : a[0] == "-W" ? FakeRunner.Ok("gimp\t2.10.36-3\nvlc-bin\t3.0.20\n")
            : FakeRunner.Ok());
        var menu = new Dictionary<string, string> { ["/m/gimp.desktop"] = "GIMP", ["/m/vlc.desktop"] = "VLC media player" };
        var items = (await Distro(runner, menu, "apt-get", "dpkg-query").ScanAsync(CancellationToken.None)).Items;

        Assert.Equal(("GIMP", "2.10.36-3", AppStatus.UpdateAvailable), (items[0].Name, items[0].InstalledVersion, items[0].Status));
        Assert.Equal((DistroPackageSource.SystemItemId, AppKind.System, 2), (items[1].Id, items[1].Kind, items[1].Packages.Count));
        Assert.Equal(("VLC media player", AppStatus.UpToDate), (items[2].Name, items[2].Status));
        Assert.DoesNotContain(runner.Calls, c => c.Tool == "pkexec");
    }

    [Fact]
    public async Task Selected_packages_go_into_one_root_command_as_arguments()
    {
        var runner = new FakeRunner((_, _) => FakeRunner.Ok());
        var source = Distro(runner, null, "apt-get", "dpkg-query", "pkexec", "sh");
        var items = source.Combine([new("gimp", "1", "2"), new("libx", "1", "2"), new("--bad", "1", "2")], new Dictionary<string, string> { ["gimp"] = "GIMP" }, new Dictionary<string, string>());
        var reports = new List<UpdateReport>();
        await source.UpdateAsync(items, reports.Add, CancellationToken.None);

        var call = Assert.Single(runner.Calls);
        Assert.Equal(["app-ultimator", "gimp", "libx"], call.Args.SkipWhile(a => a != "app-ultimator"));
        Assert.Equal(2, reports.Count(r => r.Stage == UpdateStage.Succeeded));
    }

    [Fact]
    public async Task A_dismissed_password_prompt_is_not_a_failure()
    {
        var source = Distro(new FakeRunner((_, _) => new ProcessResult(126, "", "Error executing command as another user: Request dismissed")), null, "dnf", "rpm", "pkexec", "sh");
        var items = source.Combine([new("libx", "1", "2")], new Dictionary<string, string>(), new Dictionary<string, string>());
        var reports = new List<UpdateReport>();
        await source.UpdateAsync(items, reports.Add, CancellationToken.None);
        Assert.Equal(UpdateStage.Skipped, reports[^1].Stage);
    }

    [Fact]
    public void Arch_only_offers_the_full_update()
    {
        var item = Assert.Single(Distro(new FakeRunner((_, _) => FakeRunner.Ok()), null, "pacman")
            .Combine([new("firefox", "1", "2"), new("linux", "1", "2")], new Dictionary<string, string> { ["firefox"] = "Firefox" }, new Dictionary<string, string>()));
        Assert.Equal(("Full system update", 2), (item.Name, item.Packages.Count));
    }

    [Theory]
    [InlineData("org.gimp.GIMP\t3.0.6\n", "3.0.6")]
    [InlineData("org.gimp.GIMP\t\n", "")]
    [InlineData("org.gimp.GIMP\n", "")]
    public void Flatpak_rows_without_a_version_still_count(string output, string version) =>
        Assert.Equal(["org.gimp.GIMP", version], Assert.Single(PackageLists.ParseFlatpak(output, 2)));

    [Fact]
    public async Task Flatpak_keeps_user_and_system_copies_apart()
    {
        var runner = new FakeRunner((_, a) => FakeRunner.Ok(
            a[0] == "list" ? "org.gimp.GIMP\tGIMP\t3.0.2\tflathub\tsystem\norg.gimp.GIMP\tGIMP\t3.0.6\tflathub\tuser\n"
            : a.Contains("--system") ? "org.gimp.GIMP\t3.0.6\n" : ""));
        var source = new FlatpakSource(Tools(runner, "flatpak"), NullAppLog.Instance);
        var items = (await source.ScanAsync(CancellationToken.None)).Items;
        Assert.Equal([AppStatus.UpdateAvailable, AppStatus.UpToDate], items.Select(i => i.Status));

        await source.UpdateAsync([items[0]], _ => { }, CancellationToken.None);
        Assert.Equal(["update", "-y", "--noninteractive", "--app", "--system", "org.gimp.GIMP"], runner.Calls[^1].Args);
    }
}
