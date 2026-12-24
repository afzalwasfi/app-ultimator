using System.Text;
using System.Text.RegularExpressions;
using AppUpdater.Core.Models;

namespace AppUpdater.Core.Sources.Windows;

/// <summary>
/// Windows Package Manager. Its catalog points at each publisher's own installer and records its SHA-256,
/// which winget checks before running it. winget runs as the current user and Windows prompts for any
/// installer that needs more: elevating the whole app could switch accounts and miss per-user programs.
/// </summary>
public sealed partial class WingetSource(IProcessRunner runner, IAppLog log, Func<string?> locate) : IUpdateSource
{
    public const string SourceId = "winget";

    private static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(60);
    private static readonly string[] Quiet = ["--accept-source-agreements", "--disable-interactivity"];

    // winget writes UTF-8 to a pipe whatever the console code page is.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public string Id => SourceId;

    public string Name => "Windows Package Manager";

    /// <summary>Always listed on Windows: when winget is missing, the scan says how to get it.</summary>
    public bool IsPresent => true;

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        var winget = locate() ?? throw new SourceException(
            "winget is not installed. Get \"App Installer\" from the Microsoft Store, then scan again.");

        // First on its own: it accepts the source agreements and refreshes the catalog for the others.
        var installed = await ListAsync(winget, ["list", .. Quiet], ct).ConfigureAwait(false);
        var upgrades = ListAsync(winget, ["upgrade", "--include-unknown", "--include-pinned", .. Quiet], ct);
        var pins = ListAsync(winget, ["pin", "list", .. Quiet], ct);
        await Task.WhenAll(upgrades, pins).ConfigureAwait(false);

        var items = Merge(installed.SelectMany(t => t), await upgrades.ConfigureAwait(false), (await pins.ConfigureAwait(false)).SelectMany(t => t).Select(r => r.Id));
        return new SourceScan(items);
    }

    private async Task<IReadOnlyList<IReadOnlyList<WingetRow>>> ListAsync(string winget, string[] arguments, CancellationToken ct)
    {
        var result = await runner.RunAsync(winget, arguments, ListTimeout, ct, null, Utf8).ConfigureAwait(false);
        var code = unchecked((uint)result.ExitCode);
        if (code is not (0 or WingetExitCodes.NoPackagesFound or WingetExitCodes.NoApplicableUpdate))
        {
            log.Warn($"winget {arguments[0]} failed with 0x{code:X8}: {result.StandardOutput.Trim()} {result.StandardError.Trim()}");
            throw new SourceException($"winget could not list programs (code 0x{code:X8}). Check your connection, then scan again.");
        }

        return WingetTable.Parse(result.StandardOutput);
    }

    internal static IReadOnlyList<AppItem> Merge(IEnumerable<WingetRow> installed, IReadOnlyList<IReadOnlyList<WingetRow>> upgrades, IEnumerable<string> pinnedIds)
    {
        var pinned = pinnedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = new List<AppItem>();
        var seen = new HashSet<(string, string)>();

        void AddUpdate(WingetRow row, UpdateCaution caution)
        {
            if (row.Available is null || WingetTable.IsTruncated(row.Id) || !seen.Add((row.Id, row.Version)))
            {
                return;
            }

            items.Add(new AppItem
            {
                SourceId = SourceId,
                SourceName = SourceLabel(row.Source),
                Id = row.Id,
                Name = row.Name,
                InstalledVersion = WingetTable.IsUnknownVersion(row.Version) ? string.Empty : row.Version,
                AvailableVersion = row.Available,
                Status = AppStatus.UpdateAvailable,
                Caution = caution,
            });
        }

        for (var t = 0; t < upgrades.Count; t++)
        {
            foreach (var row in upgrades[t])
            {
                AddUpdate(row, pinned.Contains(row.Id) ? UpdateCaution.Pinned
                    : t > 0 ? UpdateCaution.ExplicitOnly
                    : WingetTable.IsUnknownVersion(row.Version) ? UpdateCaution.UnknownVersion
                    : UpdateCaution.None);
            }
        }

        foreach (var row in installed)
        {
            // "winget upgrade" leaves some updates out, such as blocked pins; the full list still shows them.
            AddUpdate(row, pinned.Contains(row.Id) ? UpdateCaution.Pinned : UpdateCaution.ExplicitOnly);
            if (!seen.Add((row.Id, row.Version)))
            {
                continue;
            }

            var known = row.Source is not null && !WingetTable.IsTruncated(row.Id);
            items.Add(new AppItem
            {
                SourceId = SourceId,
                SourceName = known ? SourceLabel(row.Source) : "No catalog",
                Id = row.Id,
                Name = row.Name,
                InstalledVersion = row.Version,
                Status = known ? AppStatus.UpToDate : AppStatus.NotChecked,
                Note = known ? null
                    : row.Id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase)
                        ? "Not in the winget catalog. Windows or the Microsoft Store normally keeps it up to date."
                        : "Not in the winget catalog. Use the program's own updater or its publisher's website.",
            });
        }

        return items;
    }

    private static string SourceLabel(string? source) => source switch
    {
        "msstore" => "Microsoft Store",
        null or "winget" => "winget",
        _ => source,
    };

    public async Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        var winget = locate();
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested)
            {
                report(new UpdateReport(item, UpdateStage.Skipped, "Not started."));
                continue;
            }

            if (winget is null)
            {
                report(new UpdateReport(item, UpdateStage.Failed, "winget is not installed."));
                continue;
            }

            report(new UpdateReport(item, UpdateStage.Running));
            try
            {
                // Not cancellable: stopping an installer halfway can leave a program broken.
                var result = await runner.RunAsync(winget, UpgradeArguments(item), InstallTimeout, CancellationToken.None, null, Utf8).ConfigureAwait(false);
                var (stage, message) = WingetExitCodes.Explain(result.ExitCode);
                log.Info($"winget upgrade {item.Id}: exit 0x{unchecked((uint)result.ExitCode):X8}");
                if (stage == UpdateStage.Failed)
                {
                    log.Warn(result.StandardOutput.Trim());
                }

                report(new UpdateReport(item, stage, message));
            }
            catch (Exception ex) when (ex is TimeoutException or System.ComponentModel.Win32Exception or IOException)
            {
                log.Error($"winget upgrade {item.Id}", ex);
                report(new UpdateReport(item, UpdateStage.Failed, ex.Message));
            }
        }
    }

    internal static IReadOnlyList<string> UpgradeArguments(AppItem item)
    {
        List<string> args =
        [
            "upgrade", "--id", item.Id, "--exact",
            "--source", item.SourceName == "Microsoft Store" ? "msstore" : item.SourceName,
            "--silent", "--accept-package-agreements", .. Quiet,
        ];
        if (item.InstalledVersion.Length == 0)
        {
            args.Add("--include-unknown");
        }

        if (item.Caution == UpdateCaution.Pinned)
        {
            args.Add("--include-pinned");
        }

        return args;
    }

    public async Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct)
    {
        if (item.Status == AppStatus.NotChecked || locate() is not { } winget)
        {
            return null;
        }

        var result = await runner.RunAsync(winget, ["show", "--id", item.Id, "--exact", .. Quiet], ListTimeout, ct, null, Utf8).ConfigureAwait(false);
        return result.ExitCode == 0 ? ParseDetails(result.StandardOutput) : null;
    }

    internal static AppDetails ParseDetails(string output)
    {
        // Labels are translated, so the checksum and the address above it are found by their shape.
        // The rest is read by its English label and left out in other languages.
        var sha = Sha256Regex().Match(output);
        string? url = null;
        if (sha.Success)
        {
            url = UrlRegex().Matches(output[..sha.Index]).LastOrDefault()?.Value;
        }

        string? Label(string name) =>
            Regex.Match(output, $@"^\s*{Regex.Escape(name)}:[ \t]*(\S.*?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;

        return new AppDetails
        {
            Publisher = Label("Publisher"),
            DownloadUrl = WebAddress(url),
            Sha256 = sha.Success ? sha.Value.ToLowerInvariant() : null,
            ReleaseDate = Label("Release Date"),
            Homepage = WebAddress(Label("Homepage") ?? Label("Publisher Url")),
            ReleaseNotes = WebAddress(Label("Release Notes Url")),
        };
    }

    /// <summary>Only web addresses are ever opened; a catalog entry must not start another program.</summary>
    private static Uri? WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex UrlRegex();

    /// <summary>winget is an app execution alias in the user's WindowsApps folder, which may be missing from PATH.</summary>
    public static string? Locate()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"));
        return folders.Where(Path.IsPathFullyQualified).Select(f => Path.Combine(f, "winget.exe")).FirstOrDefault(File.Exists);
    }
}
