using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Windows;

/// <summary>
/// The Chocolatey community repository. Its packages are moderated and carry checksums. Searching asks the
/// website; installing needs Chocolatey itself, which is fetched through winget the first time.
/// </summary>
public sealed partial class ChocolateySource(HttpClient http, IProcessRunner runner, IInstallerLauncher launcher, IAppLog log, Func<string?> locateChoco, Func<string?> locateWinget) : IUpdateSource, IAppCatalog, IAppRemover
{
    private const string Api = "https://community.chocolatey.org/api/v2/";
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Data = "http://schemas.microsoft.com/ado/2007/08/dataservices";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(3);

    public string Id => "chocolatey";

    public string Name => "Chocolatey";

    public bool IsPresent => true;

    public bool CanScan => locateChoco() is not null;

    public string? NeedsSetup => locateChoco() is null ? Name : null;

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        var choco = locateChoco()!;
        var list = await runner.RunAsync(choco, ["list", "--limit-output"], ReadTimeout, ct).ConfigureAwait(false);
        var outdated = await runner.RunAsync(choco, ["outdated", "--limit-output", "--ignore-unfound"], ReadTimeout, ct).ConfigureAwait(false);
        // 2 means "something is outdated" when enhanced exit codes are on.
        if (list.ExitCode is not (0 or 2) || outdated.ExitCode is not (0 or 2))
        {
            log.Warn($"choco: {list.StandardOutput} {outdated.StandardOutput}");
            throw new SourceException("Chocolatey could not list its programs. Check your connection, then scan again.");
        }

        return new SourceScan(Combine(list.StandardOutput, outdated.StandardOutput));
    }

    /// <summary>"id|version" for what is installed, "id|installed|available|pinned" for what is outdated.</summary>
    internal static IReadOnlyList<AppItem> Combine(string list, string outdated)
    {
        static IEnumerable<string[]> Rows(string text) => text.Split('\n').Select(l => l.Trim().Split('|')).Where(c => c.Length >= 2 && IsId(c[0]));
        var updates = Rows(outdated).Where(c => c.Length >= 4 && c[1] != c[2]).DistinctBy(c => c[0]).ToDictionary(c => c[0], StringComparer.OrdinalIgnoreCase);
        return [.. Rows(list).Where(c => !IsHelper(c[0])).Select(c =>
        {
            var update = updates.GetValueOrDefault(c[0]);
            return Item(c[0], c[0]) with
            {
                InstalledVersion = c[1],
                AvailableVersion = update?[2],
                Status = update is null ? AppStatus.UpToDate : AppStatus.UpdateAvailable,
                Caution = update?[3].Equals("true", StringComparison.OrdinalIgnoreCase) == true ? UpdateCaution.Pinned : UpdateCaution.None,
            };
        })];
    }

    /// <summary>Parts that come along with another package, and Chocolatey itself.</summary>
    private static bool IsHelper(string id) =>
        id.StartsWith("chocolatey", StringComparison.OrdinalIgnoreCase) || id.StartsWith("KB", StringComparison.Ordinal)
        || id.EndsWith(".install", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".portable", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".extension", StringComparison.OrdinalIgnoreCase);

    private static AppItem Item(string id, string name) => new() { SourceId = "chocolatey", SourceName = "Chocolatey", Id = id, Name = name };

    /// <summary>The start page is winget's; Chocolatey adds to searches.</summary>
    public Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppItem>>([]);

    public async Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct)
    {
        var term = Uri.EscapeDataString(text.Replace("'", "''", StringComparison.Ordinal));
        var url = $"{Api}Search()?$filter=IsLatestVersion&searchTerm='{term}'&targetFramework=''&includePrerelease=false&$top=30&$orderby=DownloadCount%20desc";
        using var response = await http.AskAsync(url, Name, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SourceException($"The website answered with an error ({(int)response.StatusCode}).");
        }

        return ParseFeed(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    internal static IReadOnlyList<AppItem> ParseFeed(string xml) =>
        [.. XDocument.Parse(xml).Descendants(Atom + "entry").Select(e =>
        {
            string? Property(string name) => e.Descendants(Data + name).FirstOrDefault()?.Value.Trim();
            var id = e.Element(Atom + "title")?.Value.Trim() ?? string.Empty;
            var downloads = long.TryParse(Property("DownloadCount"), CultureInfo.InvariantCulture, out var n) ? $"{Short(n)} downloads" : null;
            return Item(id, Property("Title") is { Length: > 0 } title ? title : id) with
            {
                AvailableVersion = Property("Version"),
                Description = downloads is null ? id : $"{id}, {downloads}",
                Status = AppStatus.NotInstalled,
            };
        }).Where(i => IsId(i.Id) && !IsHelper(i.Id))];

    internal static string Short(long n) => n switch
    {
        >= 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"{n / 1_000_000.0:0.#}M"),
        >= 1_000 => string.Create(CultureInfo.InvariantCulture, $"{n / 1_000.0:0.#}k"),
        _ => n.ToString(CultureInfo.InvariantCulture),
    };

    public Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) => RunAsync("install", items, report, stop);

    public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) => RunAsync("upgrade", items, report, stop);

    public bool CanRemove(AppItem item) => IsId(item.Id) && !IsHelper(item.Id);

    public Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) => RunAsync("uninstall", items, report, stop);

    /// <summary>All packages in one elevated run, so Windows asks once.</summary>
    private async Task RunAsync(string verb, IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        void ReportAll(UpdateStage stage, string? message = null)
        {
            foreach (var item in items)
            {
                report(new UpdateReport(item, stage, message));
            }
        }

        var ids = items.Select(i => i.Id).Where(IsId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (stop.IsCancellationRequested || ids.Length == 0)
        {
            ReportAll(UpdateStage.Skipped, "Not started.");
            return;
        }

        ReportAll(UpdateStage.Running);
        var choco = locateChoco() ?? await GetChocolateyAsync().ConfigureAwait(false);
        if (choco is null)
        {
            ReportAll(UpdateStage.Failed, "Chocolatey itself could not be set up. It needs administrator rights.");
            return;
        }

        var code = await launcher.RunAsync(choco, [verb, .. ids, "--yes", "--no-progress", .. verb == "uninstall" ? ["--remove-dependencies"] : (string[])[]], elevate: true, hidden: true).ConfigureAwait(false);
        log.Info($"choco {verb} {string.Join(' ', ids)}: exit {code?.ToString(CultureInfo.InvariantCulture) ?? "declined"}");
        switch (code)
        {
            case null:
                ReportAll(UpdateStage.Skipped, "Administrator permission was declined, so nothing was changed.");
                return;
            case 0:
                ReportAll(UpdateStage.Succeeded);
                return;
            case 1641 or 3010:
                ReportAll(UpdateStage.SucceededNeedsRestart, "Restart your PC to finish.");
                return;
        }

        // One package failing fails the whole run, so ask which ones made it.
        var list = await runner.RunAsync(choco, ["list", "--limit-output"], ReadTimeout, CancellationToken.None).ConfigureAwait(false);
        var listed = list.ExitCode is 0 or 2;
        var after = Combine(
            list.StandardOutput,
            (await runner.RunAsync(choco, ["outdated", "--limit-output", "--ignore-unfound"], ReadTimeout, CancellationToken.None).ConfigureAwait(false)).StandardOutput);
        foreach (var item in items)
        {
            var now = after.FirstOrDefault(a => a.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
            var done = verb == "uninstall" ? now is null && listed : now?.Status == AppStatus.UpToDate;
            report(new UpdateReport(item, done ? UpdateStage.Succeeded : UpdateStage.Failed,
                done ? null : $"Chocolatey reported a problem (code {code}). Its log is in C:\\ProgramData\\chocolatey\\logs."));
        }
    }

    private async Task<string?> GetChocolateyAsync()
    {
        if (locateWinget() is not { } winget)
        {
            return null;
        }

        var result = await runner.RunAsync(winget,
            ["install", "--id", "Chocolatey.Chocolatey", "--exact", "--source", "winget", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
            TimeSpan.FromMinutes(15), CancellationToken.None).ConfigureAwait(false);
        log.Info($"winget install Chocolatey.Chocolatey: exit 0x{unchecked((uint)result.ExitCode):X8}");
        return locateChoco();
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) =>
        Task.FromResult<AppDetails?>(new AppDetails { Homepage = new Uri($"https://community.chocolatey.org/packages/{Uri.EscapeDataString(item.Id)}") });

    /// <summary>Only the protected machine-wide folder is used, because this file is run as administrator.</summary>
    public static string? Locate()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", "choco.exe");
        return File.Exists(file) ? file : null;
    }

    internal static bool IsId(string id) => PackageId().IsMatch(id);

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*\z")]
    private static partial Regex PackageId();
}
