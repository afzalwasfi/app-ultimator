using AppUpdater.Core.Models;
using AppUpdater.Core.Sources;

namespace AppUpdater.Core.Engine;

/// <summary>Asks every source, merges the answers, and runs updates source by source.</summary>
public sealed class UpdateEngine(IReadOnlyList<IUpdateSource> sources, IAppLog log)
{
    public IReadOnlyList<IUpdateSource> Sources { get; } = [.. sources.Where(s => s.IsPresent)];

    /// <param name="answered">Called with each source's name as it finishes.</param>
    /// <param name="ct">Stops the scan.</param>
    public async Task<ScanResult> ScanAsync(Action<string>? answered, CancellationToken ct)
    {
        // Off the caller's thread: starting programs and reading files would hold up the window.
        var scans = await Task.WhenAll(Sources.Select(s => Task.Run(() => ScanOneAsync(s, answered, ct), ct))).ConfigureAwait(false);
        var items = scans.SelectMany(s => s.Items)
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

    /// <summary>Updates one source after another, so two installers never run at once.</summary>
    public async Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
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
                await Task.Run(() => source.UpdateAsync(batch, Track, stop), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.Error($"{group.Key} update failed", ex);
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
            return new UpdateEngine([new DemoSource()], log);
        }

        var runner = new Infrastructure.ProcessRunner();
        if (OperatingSystem.IsWindows())
        {
            return new UpdateEngine([new Core.Sources.Windows.WingetSource(runner, log, Core.Sources.Windows.WingetSource.Locate)], log);
        }

        var tools = new Core.Sources.Linux.LinuxTools(runner, log, Core.Sources.Linux.LinuxTools.Locate);
        return new UpdateEngine(
            [
                new Core.Sources.Linux.DistroPackageSource(tools, log),
                new Core.Sources.Linux.FlatpakSource(tools, log),
                new Core.Sources.Linux.SnapSource(tools, log),
            ], log);
    }
}
