using AppUpdater.App.Cli;
using AppUpdater.App.Controls;
using AppUpdater.App.Settings;
using AppUpdater.App.ViewModels;
using AppUpdater.Core.Engine;
using AppUpdater.Core.Infrastructure;
using AppUpdater.Core.Models;
using AppUpdater.Core.Sources;

namespace AppUpdater.Tests.App;

internal sealed class StubSource(string id, params AppItem[] items) : IUpdateSource
{
    public string Id => id;

    public string Name => id;

    public bool IsPresent => true;

    public string? Error { get; init; }

    public List<string> Updated { get; } = [];

    public Task<SourceScan> ScanAsync(CancellationToken ct) =>
        Error is null ? Task.FromResult(new SourceScan(items)) : throw new SourceException(Error);

    public Task UpdateAsync(IReadOnlyList<AppItem> chosen, Action<UpdateReport> report, CancellationToken stop)
    {
        foreach (var item in chosen)
        {
            Updated.Add(item.Id);
            report(new UpdateReport(item, item.Id == "Crash" ? throw new InvalidOperationException("boom") : UpdateStage.Succeeded));
        }

        return Task.CompletedTask;
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) => Task.FromResult<AppDetails?>(null);

    public static AppItem App(string id, string? available = null, UpdateCaution caution = UpdateCaution.None, string source = "s") => new()
    {
        SourceId = source,
        SourceName = source,
        Id = id,
        Name = id,
        InstalledVersion = "1",
        AvailableVersion = available,
        Status = available is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
        Caution = caution,
    };
}

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("app-updater-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private SettingsStore Store() => new(Path.Combine(_folder, "settings.json"), NullAppLog.Instance);

    private MainViewModel Create(params IUpdateSource[] sources) =>
        new(new UpdateEngine(sources, NullAppLog.Instance), NullAppLog.Instance, Store(), isDemo: false);

    [Fact]
    public async Task A_scan_selects_updates_except_those_with_a_caution()
    {
        var vm = Create(new StubSource("s", StubSource.App("A", "2"), StubSource.App("B", "2", UpdateCaution.UnknownVersion), StubSource.App("C")));
        await vm.ScanAsync();

        Assert.Equal(("2 updates are available", "Update 1 program"), (vm.Headline, vm.PrimaryText));
        Assert.Equal([StatusTone.Update, StatusTone.Update, StatusTone.UpToDate], vm.ShelfTiles);
    }

    [Fact]
    public async Task Skipping_a_program_is_remembered_and_keeps_other_choices()
    {
        var source = new StubSource("s", StubSource.App("A", "2"), StubSource.App("B", "2"), StubSource.App("C", "2"));
        var vm = Create(source);
        await vm.ScanAsync();
        vm.Items.OfType<AppRowViewModel>().Single(r => r.Name == "B").IsSelected = false;
        vm.Items.OfType<AppRowViewModel>().Single(r => r.Name == "A").ToggleSkipCommand.Execute(null);

        Assert.Equal(("2 updates are available", "Update 1 program"), (vm.Headline, vm.PrimaryText));

        var again = Create(source);
        await again.ScanAsync();
        Assert.Equal("Update 2 programs", again.PrimaryText);
    }

    [Fact]
    public async Task A_failed_source_is_never_reported_as_up_to_date()
    {
        var vm = Create(new StubSource("s", StubSource.App("A")), new StubSource("t") { Error = "No connection." });
        await vm.ScanAsync();

        Assert.Equal("Some programs could not be checked", vm.Headline);
        Assert.Equal("No connection.", vm.ErrorMessage);
    }

    [Fact]
    public async Task The_filter_opens_groups_and_says_when_nothing_matches()
    {
        var vm = Create(new StubSource("s", StubSource.App("Alpha", "2"), StubSource.App("Beta")));
        await vm.ScanAsync();
        Assert.Single(vm.Items.OfType<AppRowViewModel>());

        vm.Filter = "bet";
        Assert.Equal("Beta", Assert.Single(vm.Items.OfType<AppRowViewModel>()).Name);
        vm.Filter = "zzz";
        Assert.IsType<EmptyFilterViewModel>(Assert.Single(vm.Items));
    }

    [Fact]
    public void Without_a_package_manager_scanning_is_off()
    {
        var vm = Create();
        Assert.Equal(AppPhase.Unavailable, vm.Phase);
        Assert.False(vm.PrimaryCommand.CanExecute(null));
    }

    [Fact]
    public void A_long_list_folds_but_every_status_stays_visible()
    {
        StatusTone[] tiles = [StatusTone.Update, .. Enumerable.Repeat(StatusTone.UpToDate, 300)];
        var folded = AppShelf.Fold(tiles, 28);
        Assert.InRange(folded.Count, 20, 29);
        Assert.Equal(StatusTone.Update, folded[0]);
    }
}

public class EngineAndCliTests
{
    private static async Task<(int Code, string Out, string Err)> Run(IUpdateSource source, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await CliApp.RunAsync(args, _ => new UpdateEngine([source], NullAppLog.Instance), output, error, CancellationToken.None);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task One_crashing_source_still_reports_every_item()
    {
        var a = StubSource.App("Crash", "2", source: "bad");
        var b = StubSource.App("B", "2", source: "good");
        var reports = new List<UpdateReport>();
        await new UpdateEngine([new StubSource("bad"), new StubSource("good")], NullAppLog.Instance).UpdateAsync([a, b], reports.Add, CancellationToken.None);
        Assert.Equal([UpdateStage.Failed, UpdateStage.Succeeded], reports.Select(r => r.Stage));
    }

    [Fact]
    public async Task Scan_json_is_valid_and_complete()
    {
        var (code, output, _) = await Run(new StubSource("s", StubSource.App("A", "2"), StubSource.App("B")), "scan", "--json");
        using var json = System.Text.Json.JsonDocument.Parse(output);
        Assert.Equal(0, code);
        Assert.Equal("updateAvailable", json.RootElement.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Update_all_leaves_out_cautioned_programs_and_ids_choose_exactly()
    {
        var source = new StubSource("s", StubSource.App("A", "2"), StubSource.App("B", "2", UpdateCaution.Pinned));
        Assert.Equal(0, (await Run(source, "update", "--all")).Code);
        Assert.Equal(["A"], source.Updated);
        await Run(source, "update", "b");
        Assert.Equal(["A", "B"], source.Updated);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("update", "A", "--all")]
    [InlineData("scan", "A")]
    [InlineData("scan", "--nope")]
    public async Task Wrong_usage_does_nothing(params string[] args)
    {
        var source = new StubSource("s", StubSource.App("A", "2"));
        Assert.Equal(2, (await Run(source, args)).Code);
        Assert.Empty(source.Updated);
    }

    [Fact]
    public async Task A_failed_source_gives_a_failing_exit_code()
    {
        var (code, _, error) = await Run(new StubSource("s") { Error = "No connection." }, "scan");
        Assert.Equal(1, code);
        Assert.Contains("No connection.", error);
    }
}
