using AppUltimator.Core.Models;
using AppUltimator.Core.Sources;
using AppUltimator.Core.Sources.Windows;

namespace AppUltimator.Tests.Sources;

public class WingetTests
{
    private static readonly string List = Fixture.Read("windows", "winget-list.txt");
    private static readonly string Upgrade = Fixture.Read("windows", "winget-upgrade.txt");

    [Fact]
    public void Reads_every_column_of_the_installed_list()
    {
        var table = Assert.Single(WingetTable.Parse(List));

        Assert.Equal(7, table.Count);
        Assert.Equal(new WingetRow("Git", "Git.Git", "2.56.1.2", null, "winget"), table[1]);
        Assert.Equal("Intel® Graphics Command Center", table[2].Name);
        Assert.Null(table[2].Source);
        Assert.Equal(new WingetRow("Zoom Workplace (64-bit)", "Zoom.Zoom", "7.2.51704", "7.3.55624", "winget"), table[6]);
    }

    [Fact]
    public void Messages_after_a_table_are_not_rows_and_the_explicit_table_is_separate()
    {
        var tables = WingetTable.Parse(Upgrade);

        Assert.Equal(2, tables.Count);
        Assert.Equal(2, tables[0].Count);
        Assert.Equal("Discord.Discord", Assert.Single(tables[1]).Id);
    }

    [Fact]
    public void Skips_agreement_text_and_spinner_redraws()
    {
        var output = "The `msstore` source requires that you view the following agreements.\r\n\r   - \r   \\ \r" + Upgrade;
        Assert.Equal(2, WingetTable.Parse(output)[0].Count);
    }

    [Fact]
    public void Columns_are_found_in_a_translated_table_with_two_word_headers()
    {
        const string output = """
            Nom     ID      Version installée Disponible Source
            ---------------------------------------------------
            Git     Git.Git 2.1               2.2        winget
            Pin Up  Pin.Up  3.0               4.0        winget
            2 mises à niveau disponibles.
            """;
        var rows = Assert.Single(WingetTable.Parse(output));
        Assert.Equal([new("Git", "Git.Git", "2.1", "2.2", "winget"), new("Pin Up", "Pin.Up", "3.0", "4.0", "winget")], rows);
    }

    [Fact]
    public void Wide_characters_take_two_columns()
    {
        const string output = "Name     Id        Version Available Source\n-------------------------------------------\n微信     A.WeChat  3.9     4.0       winget\nGit      Git.Git   2.1     2.2       winget\n";
        var rows = Assert.Single(WingetTable.Parse(output));
        Assert.Equal(new WingetRow("微信", "A.WeChat", "3.9", "4.0", "winget"), rows[0]);
        Assert.Equal("Git.Git", rows[1].Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("No installed package found matching input criteria.")]
    [InlineData("Name Id Version\n---------------")]
    public void No_table_means_no_rows(string? output) => Assert.Empty(WingetTable.Parse(output));

    [Fact]
    public async Task A_scan_sorts_programs_into_updates_current_and_not_covered()
    {
        var runner = new FakeRunner((_, a) => a[0] switch
        {
            "list" => FakeRunner.Ok(List),
            "upgrade" => FakeRunner.Ok(Upgrade),
            _ => FakeRunner.Ok("There are no pins configured."),
        });
        var items = (await new WingetSource(runner, Core.Infrastructure.NullAppLog.Instance, () => "winget").ScanAsync(CancellationToken.None)).Items;

        var zoom = Assert.Single(items, i => i.Id == "Zoom.Zoom");
        Assert.Equal((AppStatus.UpdateAvailable, UpdateCaution.None, "7.3.55624"), (zoom.Status, zoom.Caution, zoom.AvailableVersion));
        Assert.Equal(UpdateCaution.ExplicitOnly, Assert.Single(items, i => i.Id == "Discord.Discord").Caution);
        Assert.Equal(AppStatus.UpToDate, Assert.Single(items, i => i.Id == "Git.Git").Status);
        Assert.Single(items, i => i.Id == "Microsoft.WindowsAppRuntime.1.8");
        Assert.Contains("Microsoft Store", Assert.Single(items, i => i.Name == "3D Viewer").Note);
        Assert.Equal(3, items.Count(i => i.Status == AppStatus.NotChecked));
    }

    [Fact]
    public void Unknown_versions_and_pins_are_offered_with_caution()
    {
        WingetRow[] upgrades = [new("A", "A.A", "Unknown", "2.0", "winget"), new("B", "B.B", "1.0", "2.0", "winget")];
        // C is held by a blocking pin, so only the full list mentions its update.
        var items = WingetSource.Merge([new("C", "C.C", "1.0", "2.0", "winget")], [upgrades], ["B.B", "C.C"]);

        Assert.Equal([UpdateCaution.UnknownVersion, UpdateCaution.Pinned, UpdateCaution.Pinned], items.Select(i => i.Caution));
        Assert.Contains("--include-unknown", WingetSource.UpgradeArguments(items[0]));
        Assert.DoesNotContain("--include-pinned", WingetSource.UpgradeArguments(items[0]));
        Assert.Contains("--include-pinned", WingetSource.UpgradeArguments(items[1]));
    }

    [Fact]
    public async Task Failure_and_missing_winget_are_reported_not_shown_as_up_to_date()
    {
        var log = Core.Infrastructure.NullAppLog.Instance;
        var broken = new WingetSource(new FakeRunner((_, _) => new ProcessResult(unchecked((int)0x8A150001), "", "")), log, () => "winget");
        await Assert.ThrowsAsync<SourceException>(() => broken.ScanAsync(CancellationToken.None));
        await Assert.ThrowsAsync<SourceException>(() => new WingetSource(new FakeRunner((_, _) => FakeRunner.Ok()), log, () => null).ScanAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Stop_finishes_the_running_update_and_starts_no_more()
    {
        using var stop = new CancellationTokenSource();
        var runner = new FakeRunner((_, _) =>
        {
            stop.Cancel();
            return FakeRunner.Ok();
        });
        var items = WingetSource.Merge([], [[new("A", "A.A", "1", "2", "winget"), new("B", "B.B", "1", "2", "winget")]], []);
        var reports = new List<UpdateReport>();
        await new WingetSource(runner, Core.Infrastructure.NullAppLog.Instance, () => "winget").UpdateAsync(items, reports.Add, stop.Token);

        Assert.Single(runner.Calls);
        Assert.Equal([UpdateStage.Running, UpdateStage.Succeeded, UpdateStage.Skipped], reports.Select(r => r.Stage));
    }

    [Theory]
    [InlineData(0u, UpdateStage.Succeeded)]
    [InlineData(0x8A150109u, UpdateStage.SucceededNeedsRestart)]
    [InlineData(0x8A15010Cu, UpdateStage.Skipped)]
    [InlineData(0x8A150011u, UpdateStage.Failed)]
    [InlineData(1603u, UpdateStage.Failed)]
    public void Exit_codes_become_plain_results(uint code, UpdateStage expected)
    {
        var (stage, message) = WingetExitCodes.Explain(unchecked((int)code));
        Assert.Equal(expected, stage);
        Assert.Equal(expected != UpdateStage.Succeeded, !string.IsNullOrEmpty(message));
    }

    [Fact]
    public void Details_show_where_the_download_comes_from()
    {
        var d = WingetSource.ParseDetails(Fixture.Read("windows", "winget-show.txt"));
        Assert.Equal("Zoom", d.Publisher);
        Assert.Equal("zoom.us", d.DownloadUrl!.Host);
        Assert.EndsWith("archType=x64", d.DownloadUrl.AbsoluteUri);
        Assert.StartsWith("04b389e4", d.Sha256);
        Assert.Equal("2026-12-22", d.ReleaseDate);
        Assert.Null(d.ReleaseNotes);
    }

    [Fact]
    public void Only_web_links_are_kept() =>
        Assert.Null(WingetSource.ParseDetails("Homepage: file:///C:/Windows/System32/calc.exe").Homepage);
}
