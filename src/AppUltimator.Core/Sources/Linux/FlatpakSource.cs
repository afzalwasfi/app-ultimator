using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Linux;

/// <summary>Flatpak apps from Flathub or any other remote the user added. flatpak checks each remote's signature.</summary>
public sealed class FlatpakSource(LinuxTools tools, IAppLog log) : IUpdateSource, IAppCatalog, IAppRemover
{
    public string Id => "flatpak";

    public string Name => "Flatpak";

    public bool IsPresent => tools.Has("flatpak");

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        var list = await tools.ReadAsync("flatpak", ["list", "--app", "--columns=application,name,version,origin,installation"], ct).ConfigureAwait(false);
        if (list.ExitCode != 0)
        {
            throw new SourceException($"flatpak could not list apps. {list.StandardError.Trim()}".TrimEnd());
        }

        var installed = PackageLists.ParseFlatpak(list.StandardOutput, 5);
        if (installed.Count == 0)
        {
            return new SourceScan([]);
        }

        // Asked per installation, because the same app can be installed for the user and for everyone.
        var updates = new Dictionary<(string, string), string>();
        string? warning = null;
        foreach (var installation in installed.Select(i => i[4]).Distinct().ToArray())
        {
            if (Scope(installation) is not { } scope)
            {
                continue;
            }

            var remote = await tools.ReadAsync("flatpak", ["remote-ls", "--updates", "--app", scope, "--columns=application,version"], ct).ConfigureAwait(false);
            if (remote.ExitCode != 0)
            {
                log.Warn($"flatpak remote-ls {scope}: {remote.StandardError.Trim()}");
                warning = "A Flatpak remote could not be reached, so an update may be missing.";
            }

            foreach (var row in PackageLists.ParseFlatpak(remote.StandardOutput, 2))
            {
                updates[(row[0], installation)] = row[1];
            }
        }

        return new SourceScan([.. installed.Select(i => ToItem(i, updates.GetValueOrDefault((i[0], i[4]))))], warning);
    }

    private AppItem ToItem(string[] row, string? newVersion) => new()
    {
        SourceId = Id,
        SourceName = Label(row[3]),
        Id = $"{row[4]}/{row[0]}",
        Name = row[1].Length > 0 ? row[1] : row[0],
        InstalledVersion = row[2],
        // Some apps publish no version, or a new build of the same one.
        AvailableVersion = newVersion is null ? null : newVersion.Length == 0 || newVersion == row[2] ? "New build" : newVersion,
        Status = newVersion is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
    };

    private static string Label(string remote) => remote.Equals("flathub", StringComparison.OrdinalIgnoreCase) ? "Flathub" : $"Flatpak ({remote})";

    /// <summary>The remotes the user has, each with the installation it belongs to. App Ultimator never adds one.</summary>
    private async Task<IReadOnlyDictionary<string, string>> RemotesAsync(CancellationToken ct)
    {
        var r = await tools.ReadAsync("flatpak", ["remotes", "--columns=name,options"], ct).ConfigureAwait(false);
        return PackageLists.Lines(r.StandardOutput).Select(l => l.Split('\t')).Where(c => PackageLists.IsPackageName(c[0].Trim()))
            // The same remote can be set up for the user and for everyone. The user's own needs no password.
            .GroupBy(c => c[0].Trim())
            .ToDictionary(g => g.Key, g => g.Any(c => c.Length > 1 && c[1].Split(',').Contains("user")) ? "user" : "system");
    }

    public async Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct) =>
        (await RemotesAsync(ct).ConfigureAwait(false)).TryGetValue("flathub", out var installation)
            ? [.. PopularApps.All.Where(a => a.Flathub is not null).Select(a => a.ToItem(Id, "Flathub", $"{installation}/{a.Flathub}") with { Remote = "flathub" })]
            : [];

    public async Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct)
    {
        var remotes = await RemotesAsync(ct).ConfigureAwait(false);
        if (remotes.Count == 0)
        {
            return [];
        }

        var r = await tools.ReadAsync("flatpak", ["search", "--columns=application,name,version,description,remotes", "--", text], ct).ConfigureAwait(false);
        return SearchRank.Best(PackageLists.ParseFlatpak(r.StandardOutput, 5)
            .Select(c => (Cells: c, Remote: c[4].Split(',')[0].Trim()))
            .Where(c => remotes.ContainsKey(c.Remote))
            .Select(c => new AppItem
            {
                SourceId = Id,
                SourceName = Label(c.Remote),
                Id = $"{remotes[c.Remote]}/{c.Cells[0]}",
                Name = c.Cells[1].Length > 0 ? c.Cells[1] : c.Cells[0],
                AvailableVersion = c.Cells[2].Length > 0 ? c.Cells[2] : null,
                Description = c.Cells[3],
                Remote = c.Remote,
                Status = AppStatus.NotInstalled,
            }), text);
    }

    public Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunEachAsync(items, (item, scope, id) => ["install", "-y", "--noninteractive", "--app", scope, item.Remote ?? throw new SourceException("This app has no Flatpak remote."), id], report, stop);

    private static string? Scope(string installation) => installation switch
    {
        "user" => "--user",
        "system" => "--system",
        _ when PackageLists.IsPackageName(installation) => $"--installation={installation}",
        _ => null,
    };

    public bool CanRemove(AppItem item) => Scope(item.Id.Split('/', 2)[0]) is not null;

    public Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunEachAsync(items, (_, scope, id) => ["uninstall", "-y", "--noninteractive", "--app", scope, id], report, stop);

    public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunEachAsync(items, (_, scope, id) => ["update", "-y", "--noninteractive", "--app", scope, id], report, stop);

    private async Task RunEachAsync(IReadOnlyList<AppItem> items, Func<AppItem, string, string, string[]> arguments, Action<UpdateReport> report, CancellationToken stop)
    {
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested)
            {
                report(new UpdateReport(item, UpdateStage.Skipped, "Not started."));
                continue;
            }

            report(new UpdateReport(item, UpdateStage.Running));
            try
            {
                var parts = item.Id.Split('/', 2);
                var scope = Scope(parts[0]) ?? throw new SourceException("This Flatpak installation can't be changed from here.");
                // flatpak asks polkit itself when a system-wide app needs it.
                var r = await tools.RunAsync("flatpak", arguments(item, scope, parts[1])).ConfigureAwait(false);
                var (stage, message) = LinuxTools.Explain("flatpak", r);
                report(new UpdateReport(item, stage, message));
            }
            catch (Exception ex) when (ex is SourceException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                log.Error($"flatpak {item.Id}", ex);
                report(new UpdateReport(item, UpdateStage.Failed, ex.Message));
            }
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) =>
        Task.FromResult(item.SourceName == "Flathub"
            ? new AppDetails { Homepage = new Uri($"https://flathub.org/apps/{Uri.EscapeDataString(item.Id.Split('/', 2)[1])}") }
            : null);
}
