using AppUltimator.Core.Leftovers;
using AppUltimator.Core.Models;
using AppUltimator.Core.Sources;

namespace AppUltimator.Core.Engine;

/// <summary>Asks every source, merges the answers, and runs updates source by source.</summary>
public sealed class UpdateEngine(IReadOnlyList<IUpdateSource> sources, IAppLog log, ILeftovers? leftovers = null)
{
    /// <summary>Finds what uninstalled programs leave behind. Null when nothing should be looked for.</summary>
    public ILeftovers? Leftovers { get; } = leftovers;

    public IReadOnlyList<IUpdateSource> Sources { get; } = [.. sources.Where(s => s.IsPresent)];

    /// <summary>The sources that know what is installed.</summary>
    public IEnumerable<IUpdateSource> ScanSources => Sources.Where(s => s.CanScan);

    /// <summary>
    /// winget also sees programs that Chocolatey installed, and most well-known apps are in several catalogs.
    /// winget keeps those it can install or update; the others only add what is missing.
    /// </summary>
    internal static IReadOnlyList<AppItem> WithoutRepeats(IEnumerable<AppItem> items)
    {
        static string Plain(string text) => new([.. text.ToUpperInvariant().Where(char.IsLetterOrDigit)]);
        static string Last(string id) => id[(id.LastIndexOfAny(['.', '/']) + 1)..];

        // An installed program's name often ends in its version, so "7-Zip 26.01 (x64)" is known as "7-Zip" too.
        static IEnumerable<string> NamesOf(AppItem item)
        {
            var words = item.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var shortest = item.Status == AppStatus.NotInstalled ? words.Length : 1;
            return Enumerable.Range(shortest, Math.Max(0, words.Length - shortest + 1)).Select(n => string.Concat(words.Take(n))).Append(Last(item.Id));
        }

        var all = items.ToList();
        // A Store listing with the same name can be somebody else's, so it never hides the real project.
        var known = all.Where(i => i.SourceId == "winget" && i.Status != AppStatus.NotChecked && (i.Status != AppStatus.NotInstalled || i.SourceName == "winget"))
            .SelectMany(NamesOf).Select(Plain).Where(n => n.Length > 0).ToHashSet();
        return [.. all.Where(i => i.SourceId is not ("chocolatey" or "github")
            || !(known.Contains(Plain(i.Name.Replace("(Install)", string.Empty, StringComparison.OrdinalIgnoreCase))) || known.Contains(Plain(i.Id[(i.Id.LastIndexOf('/') + 1)..]))))];
    }

    /// <param name="answered">Called with each source's name as it finishes.</param>
    /// <param name="ct">Stops the scan.</param>
    public async Task<ScanResult> ScanAsync(Action<string>? answered, CancellationToken ct)
    {
        // Off the caller's thread: starting programs and reading files would hold up the window.
        var scans = await Task.WhenAll(ScanSources.Select(s => Task.Run(() => ScanOneAsync(s, answered, ct), ct))).ConfigureAwait(false);
        var items = WithoutRepeats(scans.SelectMany(s => s.Items))
            .OrderBy(i => i.Status)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new ScanResult(items, [.. scans.Select(s => s.Report)], DateTimeOffset.Now);
    }

    /// <summary>One source failing never hides what the others found.</summary>
    private async Task<(IReadOnlyList<AppItem> Items, SourceReport Report)> ScanOneAsync(IUpdateSource source, Action<string>? answered, CancellationToken ct)
    {
        try
        {
            var scan = await source.ScanAsync(ct).ConfigureAwait(false);
            var updates = scan.Items.Count(i => i.Status == AppStatus.UpdateAvailable);
            log.Info($"{source.Id}: {scan.Items.Count} items, {updates} updates. {scan.Message}".TrimEnd());
            answered?.Invoke(source.Name);
            return (scan.Items, new SourceReport(source.Id, source.Name, scan.Items.Count, updates, scan.Message, null));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Error($"{source.Id} scan failed", ex);
            answered?.Invoke(source.Name);
            var message = ex is SourceException or TimeoutException ? ex.Message : $"Something went wrong: {ex.Message}";
            return ([], new SourceReport(source.Id, source.Name, 0, 0, null, message));
        }
    }

    public bool CanInstall => Sources.OfType<IAppCatalog>().Any();

    /// <summary>Well-known apps under their headings. An app that several sources have is listed once, from the first of them.</summary>
    public async Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct)
    {
        var (items, _) = await AskCatalogsAsync(c => c.PopularAsync(ct), ct).ConfigureAwait(false);
        var order = PopularApps.All.Select((a, i) => (a.Name, i)).ToDictionary(a => a.Name, a => a.i);
        return [.. items.DistinctBy(i => i.Name).OrderBy(i => order.GetValueOrDefault(i.Name, int.MaxValue))];
    }

    /// <summary>Asks the catalogs. One failing doesn't hide what the others found; its reason is in Errors.</summary>
    public async Task<(IReadOnlyList<AppItem> Items, IReadOnlyList<string> Errors)> SearchAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        var (items, errors) = await AskCatalogsAsync(c => SearchOneAsync(c, text, ct), ct).ConfigureAwait(false);
        return (Rank(items, text), errors);
    }

    public bool CanSearchMore => Sources.OfType<IAppCatalog>().Any(c => c.OnRequest);

    /// <summary>Adds the catalogs that are only asked on request to what a search <paramref name="found"/>.</summary>
    public async Task<(IReadOnlyList<AppItem> Items, IReadOnlyList<string> Errors)> SearchMoreAsync(string text, IReadOnlyList<AppItem> found, CancellationToken ct)
    {
        text = text.Trim();
        var (items, errors) = await AskCatalogsAsync(c => c.SearchAsync(text, ct), ct, onRequest: true).ConfigureAwait(false);
        return (Rank([.. found, .. items], text), errors);
    }

    private static IReadOnlyList<AppItem> Rank(IEnumerable<AppItem> items, string text) =>
        SearchRank.Best(WithoutRepeats(items).Select(i => PopularApps.Match(i) is { } known ? i with { Name = known.Name, Description = known.Description } : i), text);

    /// <summary>Catalogs look for the exact phrase, so "vlc player" would miss "VLC media player".</summary>
    private static async Task<IReadOnlyList<AppItem>> SearchOneAsync(IAppCatalog catalog, string text, CancellationToken ct)
    {
        var found = await catalog.SearchAsync(text, ct).ConfigureAwait(false);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (found.Count > 0 || words.Length < 2)
        {
            return found;
        }

        found = await catalog.SearchAsync(words[0], ct).ConfigureAwait(false);
        return [.. found.Where(i => words.All(w => $"{i.Name} {i.Id} {i.Description}".Contains(w, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The tool that installing these would set up first, or null.</summary>
    public string? SetupFor(IEnumerable<AppItem> items) =>
        items.Select(i => i.SourceId).Distinct().Select(id => (Sources.FirstOrDefault(s => s.Id == id) as IAppCatalog)?.NeedsSetup).FirstOrDefault(n => n is not null);

    private async Task<(IReadOnlyList<AppItem> Items, IReadOnlyList<string> Errors)> AskCatalogsAsync(Func<IAppCatalog, Task<IReadOnlyList<AppItem>>> ask, CancellationToken ct, bool onRequest = false)
    {
        var errors = new List<string>();
        var answers = await Task.WhenAll(Sources.Where(s => s is IAppCatalog c && c.OnRequest == onRequest).Select(s => Task.Run(async () =>
        {
            try
            {
                return await ask((IAppCatalog)s).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.Error($"{s.Id} catalog", ex);
                lock (errors)
                {
                    errors.Add($"{s.Name}: {ex.Message}");
                }

                return [];
            }
        }, ct))).ConfigureAwait(false);
        return ([.. answers.SelectMany(a => a)], errors);
    }

    public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunAsync(items, (source, batch, track) => source.UpdateAsync(batch, track, stop), "update", report);

    public Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunAsync(items, (source, batch, track) => ((IAppCatalog)source).InstallAsync(batch, track, stop), "install", report);

    public bool CanUninstall => Sources.OfType<IAppRemover>().Any();

    private IAppRemover? RemoverOf(AppItem item) => Sources.FirstOrDefault(s => s.Id == item.SourceId) as IAppRemover;

    public bool CanRemove(AppItem item) => RemoverOf(item)?.CanRemove(item) == true;

    public string? RemovalWarning(AppItem item) => RemoverOf(item)?.RemovalWarning(item);

    public Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        // Checked here too, so no caller can get past it.
        foreach (var item in items.Where(i => !CanRemove(i)))
        {
            report(new UpdateReport(item, UpdateStage.Failed, "This can't be uninstalled from here."));
        }

        return RunAsync([.. items.Where(CanRemove)], (source, batch, track) => ((IAppRemover)source).UninstallAsync(batch, track, stop), "uninstall", report);
    }

    /// <summary>One source after another, so two installers never run at once.</summary>
    private async Task RunAsync(IReadOnlyList<AppItem> items, Func<IUpdateSource, IReadOnlyList<AppItem>, Action<UpdateReport>, Task> work, string verb, Action<UpdateReport> report)
    {
        foreach (var group in items.GroupBy(i => i.SourceId))
        {
            var batch = group.ToList();
            var finished = new HashSet<string>();
            void Track(UpdateReport r)
            {
                if (r.Stage is not (UpdateStage.Waiting or UpdateStage.Running))
                {
                    finished.Add(r.Item.Key + r.Item.InstalledVersion);
                    log.Info($"{r.Item.Key}: {r.Stage}. {r.Message}".TrimEnd());
                }

                report(r);
            }

            try
            {
                var source = Sources.First(s => s.Id == group.Key);
                await Task.Run(() => work(source, batch, Track), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.Error($"{group.Key} {verb} failed", ex);
                foreach (var item in batch.Where(i => !finished.Contains(i.Key + i.InstalledVersion)))
                {
                    report(new UpdateReport(item, UpdateStage.Failed, ex.Message));
                }
            }
        }
    }

    public async Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct)
    {
        try
        {
            var source = Sources.FirstOrDefault(s => s.Id == item.SourceId);
            return source is null ? null : await Task.Run(() => source.GetDetailsAsync(item, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Warn($"Details for {item.Key}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The sources for this computer, or sample data that never touches it.</summary>
    public static UpdateEngine Create(IAppLog log, bool demo)
    {
        if (demo)
        {
            return new UpdateEngine([new DemoSource()], log, new DemoLeftovers());
        }

        var runner = new Infrastructure.ProcessRunner();
        if (OperatingSystem.IsWindows())
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AppUltimator");
            var launcher = new Infrastructure.InstallerLauncher();
            return new UpdateEngine(
                [
                    new Core.Sources.Windows.WingetSource(runner, log, Core.Sources.Windows.WingetSource.Locate)
                    {
                        Machine = new Core.Sources.Windows.MachineInstallers(launcher, () => OperatingSystem.IsWindows() ? Core.Sources.Windows.MachineInstallers.Read() : [], log),
                        TidyPath = () =>
                        {
                            if (OperatingSystem.IsWindows())
                            {
                                Core.Sources.Windows.WingetSource.TidyUserPath(log);
                            }
                        },
                    },
                    new Core.Sources.Windows.ChocolateySource(http, runner, launcher, log, Core.Sources.Windows.ChocolateySource.Locate, Core.Sources.Windows.WingetSource.Locate),
                    new Core.Sources.Windows.GitHubSource(http, launcher, log, Infrastructure.AppPaths.DownloadDirectory),
                ], log, SystemLeftovers.Create(log));
        }

        var tools = new Core.Sources.Linux.LinuxTools(runner, log, Core.Sources.Linux.LinuxTools.Locate);
        return new UpdateEngine(
            [
                new Core.Sources.Linux.DistroPackageSource(tools, log),
                new Core.Sources.Linux.FlatpakSource(tools, log),
                new Core.Sources.Linux.SnapSource(tools, log),
            ], log, SystemLeftovers.Create(log));
    }
}
