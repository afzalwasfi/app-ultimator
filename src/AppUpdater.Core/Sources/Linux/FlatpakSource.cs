using AppUpdater.Core.Models;

namespace AppUpdater.Core.Sources.Linux;

/// <summary>Flatpak apps from Flathub or any other remote the user added. flatpak checks each remote's signature.</summary>
public sealed class FlatpakSource(LinuxTools tools, IAppLog log) : IUpdateSource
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
        SourceName = row[3].Equals("flathub", StringComparison.OrdinalIgnoreCase) ? "Flathub" : $"Flatpak ({row[3]})",
        Id = $"{row[4]}/{row[0]}",
        Name = row[1].Length > 0 ? row[1] : row[0],
        InstalledVersion = row[2],
        // Some apps publish no version, or a new build of the same one.
        AvailableVersion = newVersion is null ? null : newVersion.Length == 0 || newVersion == row[2] ? "New build" : newVersion,
        Status = newVersion is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
    };

    private static string? Scope(string installation) => installation switch
    {
        "user" => "--user",
        "system" => "--system",
        _ when PackageLists.IsPackageName(installation) => $"--installation={installation}",
        _ => null,
    };

    public async Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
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
                var scope = Scope(parts[0]) ?? throw new SourceException("This Flatpak installation can't be updated from here.");
                // flatpak asks polkit itself when a system-wide app needs it.
                var r = await tools.RunAsync("flatpak", ["update", "-y", "--noninteractive", "--app", scope, parts[1]]).ConfigureAwait(false);
                var (stage, message) = LinuxTools.Explain("flatpak", r);
                report(new UpdateReport(item, stage, message));
            }
            catch (Exception ex) when (ex is SourceException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                log.Error($"flatpak update {item.Id}", ex);
                report(new UpdateReport(item, UpdateStage.Failed, ex.Message));
            }
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) =>
        Task.FromResult(item.SourceName == "Flathub"
            ? new AppDetails { Homepage = new Uri($"https://flathub.org/apps/{Uri.EscapeDataString(item.Id.Split('/', 2)[1])}") }
            : null);
}
