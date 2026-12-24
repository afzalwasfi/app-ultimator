using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources;

/// <summary>Sample programs for screenshots and for trying the app. Never reads or changes the computer.</summary>
public sealed class DemoSource : IUpdateSource, IAppCatalog, IAppRemover
{
    private static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(2.4);
    private static readonly TimeSpan UpdateTime = TimeSpan.FromSeconds(1.4);

    private readonly HashSet<string> _updated = [];
    private readonly List<AppItem> _installed = [];
    private readonly HashSet<string> _removed = [];

    public string Id => "winget";

    public string Name => "Sample catalog";

    public bool IsPresent => true;

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        await Task.Delay(ScanTime, ct).ConfigureAwait(false);
        return new SourceScan([.. All().Where(i => !_removed.Contains(i.Id)).Select(i => _updated.Contains(i.Id)
            ? i with { InstalledVersion = i.AvailableVersion!, AvailableVersion = null, Status = AppStatus.UpToDate, Caution = UpdateCaution.None }
            : i), .. _installed]);
    }

    public async Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct)
    {
        await Task.Yield();
        return [.. PopularApps.All.Where(a => a.Winget is not null).Select(a => a.ToItem("winget", "winget", a.Winget!))];
    }

    public async Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(0.5), ct).ConfigureAwait(false);
        return SearchRank.Best((await PopularAsync(ct).ConfigureAwait(false))
            .Where(i => $"{i.Name} {i.Id} {i.Description}".Contains(text, StringComparison.OrdinalIgnoreCase)), text);
    }

    public async Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested)
            {
                report(new UpdateReport(item, UpdateStage.Skipped, "Not started."));
                continue;
            }

            report(new UpdateReport(item, UpdateStage.Running));
            await Task.Delay(UpdateTime, CancellationToken.None).ConfigureAwait(false);
            _installed.Add(item with { InstalledVersion = "1.0", Status = AppStatus.UpToDate });
            report(new UpdateReport(item, UpdateStage.Succeeded));
        }
    }

    public bool CanRemove(AppItem item) => true;

    public async Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested)
            {
                report(new UpdateReport(item, UpdateStage.Skipped, "Not started."));
                continue;
            }

            report(new UpdateReport(item, UpdateStage.Running));
            await Task.Delay(UpdateTime, CancellationToken.None).ConfigureAwait(false);
            _removed.Add(item.Id);
            _installed.RemoveAll(i => i.Id == item.Id);
            report(new UpdateReport(item, UpdateStage.Succeeded));
        }
    }

    private static IEnumerable<AppItem> All()
    {
        static AppItem App(string id, string name, string installed, string? available = null, UpdateCaution caution = UpdateCaution.None) => new()
        {
            SourceId = "winget",
            SourceName = "winget",
            Id = id,
            Name = name,
            InstalledVersion = installed,
            AvailableVersion = available,
            Status = available is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
            Caution = caution,
        };
        static AppItem Unknown(string id, string name, string installed) => App(id, name, installed) with
        {
            SourceName = "No catalog",
            Status = AppStatus.NotChecked,
            Note = "Not in the winget catalog. Use the program's own updater or its publisher's website.",
        };

        yield return App("7zip.7zip", "7-Zip", "24.08", "26.06");
        yield return App("Audacity.Audacity", "Audacity", "3.6.4", "3.7.5");
        yield return App("GIMP.GIMP.3", "GIMP", "3.0.2", "3.0.6");
        yield return App("Mozilla.Firefox", "Mozilla Firefox", "143.0.1", "146.0");
        yield return App("Notepad++.Notepad++", "Notepad++", "8.7.1", "8.8.8");
        yield return App("OBSProject.OBSStudio", "OBS Studio", "31.0.3", "32.0.2");
        yield return App("Discord.Discord", "Discord", string.Empty, "1.0.9219", UpdateCaution.UnknownVersion);
        foreach (var (id, name, version) in new[]
        {
            ("Bitwarden.Bitwarden", "Bitwarden", "2025.11.2"), ("BlenderFoundation.Blender", "Blender", "5.0.0"),
            ("Git.Git", "Git", "2.52.0"), ("HandBrake.HandBrake", "HandBrake", "1.10.2"), ("Inkscape.Inkscape", "Inkscape", "1.4.2"),
            ("KeePassXCTeam.KeePassXC", "KeePassXC", "2.7.11"), ("TheDocumentFoundation.LibreOffice", "LibreOffice", "25.8.3"),
            ("Microsoft.PowerToys", "PowerToys", "0.96.1"), ("Python.Python.3.14", "Python 3.14", "3.14.2"),
            ("Mozilla.Thunderbird", "Mozilla Thunderbird", "146.0"), ("VideoLAN.VLC", "VLC media player", "3.0.21"),
        })
        {
            yield return App(id, name, version);
        }

        yield return Unknown("ARP\\Machine\\X64\\ScannerTool", "Office Scanner Utility", "4.2.0");
        yield return Unknown("ARP\\Machine\\X86\\LabelMaker", "Label Maker", "2.11");
    }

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
            await Task.Delay(UpdateTime, CancellationToken.None).ConfigureAwait(false);
            if (item.Id == "OBSProject.OBSStudio")
            {
                report(new UpdateReport(item, UpdateStage.Failed, "The program is running. Close it, then try again."));
                continue;
            }

            _updated.Add(item.Id);
            report(new UpdateReport(item, UpdateStage.Succeeded));
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) => Task.FromResult(item.Id == "7zip.7zip"
        ? new AppDetails
        {
            Publisher = "Igor Pavlov",
            DownloadUrl = new Uri("https://www.7-zip.org/a/7z2606-x64.exe"),
            Homepage = new Uri("https://www.7-zip.org/"),
        }
        : null);
}
