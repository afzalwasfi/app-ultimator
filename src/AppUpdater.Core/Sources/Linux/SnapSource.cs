using AppUpdater.Core.Models;

namespace AppUpdater.Core.Sources.Linux;

/// <summary>Snaps from the Snap Store. snapd checks the store's signed assertions.</summary>
public sealed class SnapSource(LinuxTools tools, IAppLog log) : IUpdateSource
{
    public string Id => "snap";

    public string Name => "Snap Store";

    /// <summary>The snap command can be there without the service, for example in a container.</summary>
    public bool IsPresent => tools.Has("snap") && (File.Exists("/run/snapd.socket") || !OperatingSystem.IsLinux());

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        var list = await tools.ReadAsync("snap", ["list", "--unicode=never", "--color=never"], ct).ConfigureAwait(false);
        if (list.ExitCode != 0)
        {
            throw new SourceException($"snap could not list apps. {list.StandardError.Trim()}".TrimEnd());
        }

        var installed = PackageLists.ParseSnap(list.StandardOutput);
        if (installed.Count == 0)
        {
            return new SourceScan([]);
        }

        var refresh = await tools.ReadAsync("snap", ["refresh", "--list", "--unicode=never", "--color=never"], ct).ConfigureAwait(false);
        if (refresh.ExitCode != 0)
        {
            throw new SourceException($"The Snap Store could not be asked for updates. {refresh.StandardError.Trim()}".TrimEnd());
        }

        var updates = PackageLists.ParseSnap(refresh.StandardOutput).ToDictionary(u => u.Name, u => u.Version, StringComparer.Ordinal);
        return new SourceScan([.. installed.Select(s =>
        {
            var newVersion = updates.GetValueOrDefault(s.Name);
            return new AppItem
            {
                SourceId = Id,
                SourceName = Name,
                Id = s.Name,
                Name = s.Name,
                InstalledVersion = s.Version,
                AvailableVersion = newVersion == s.Version ? "New build" : newVersion,
                Status = newVersion is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
            };
        })]);
    }

    public async Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        var names = items.Select(i => i.Id).Where(PackageLists.IsPackageName).ToArray();
        UpdateStage stage;
        string? message;
        if (stop.IsCancellationRequested || names.Length == 0)
        {
            (stage, message) = (UpdateStage.Skipped, "Not started.");
        }
        else
        {
            foreach (var item in items)
            {
                report(new UpdateReport(item, UpdateStage.Running));
            }

            try
            {
                (stage, message) = LinuxTools.Explain("snap", await tools.RunRootScriptAsync("exec snap refresh \"$@\"", names).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is SourceException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                log.Error("snap refresh", ex);
                (stage, message) = (UpdateStage.Failed, ex.Message);
            }
        }

        foreach (var item in items)
        {
            report(new UpdateReport(item, stage, message));
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) =>
        Task.FromResult<AppDetails?>(new AppDetails { Homepage = new Uri($"https://snapcraft.io/{Uri.EscapeDataString(item.Id)}") });
}
