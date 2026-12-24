using System.Text.RegularExpressions;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Linux;

/// <summary>
/// The distribution's own repositories, through apt, dnf, zypper or pacman. Programs with a menu entry are
/// listed one by one. Everything else is offered as one "System packages" item, because libraries belong together.
/// </summary>
public sealed partial class DistroPackageSource : IUpdateSource, IAppCatalog, IAppRemover
{
    /// <summary>The item that stands for every package without a menu entry.</summary>
    public const string SystemItemId = "system-packages";

    /// <summary>How each package manager is asked and told. All scripts are constants; see <see cref="LinuxTools.RunRootScriptAsync"/>.</summary>
    private sealed record Manager(string Id, string Name, string[] Tools, string UpdateScript, string InstallScript, string RemoveScript, int[] AlsoSuccess, int[] RestartCodes);

    private static readonly Manager[] Managers =
    [
        new("apt", "APT", ["apt-get", "dpkg-query"],
            // Keeps the user's edited configuration files, and waits for another package manager to finish.
            // Naming a library here would mark it as chosen by the user and hide it from autoremove, so the marks are put back.
            """
            export DEBIAN_FRONTEND=noninteractive
            apt-get -q -o DPkg::Lock::Timeout=300 update
            auto=$(apt-mark showauto "$@")
            apt-get -q -y -o DPkg::Lock::Timeout=300 -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install --only-upgrade "$@"
            code=$?
            [ -z "$auto" ] || apt-mark auto $auto > /dev/null
            exit $code
            """,
            """
            export DEBIAN_FRONTEND=noninteractive
            apt-get -q -o DPkg::Lock::Timeout=300 update
            exec apt-get -q -y -o DPkg::Lock::Timeout=300 -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install "$@"
            """,
            // Purge also removes the packages' own configuration in /etc.
            // Refuses when something that wasn't chosen would go too, such as the desktop itself.
            """
            export DEBIAN_FRONTEND=noninteractive LC_ALL=C.UTF-8
            plan=$(apt-get -s purge "$@") || exit $?
            others=$(printf '%s\n' "$plan" | awk '/^(Remv|Purg) /{print $2}' | while read -r p; do
                case " $* " in *" $p "*) ;; *) printf '%s ' "$p" ;; esac
            done)
            if [ -n "$others" ]; then
                echo "Nothing was removed, because these need what you chose: $others" >&2
                exit 100
            fi
            exec apt-get -q -y -o DPkg::Lock::Timeout=300 purge "$@"
            """, [], []),
        new("dnf", "DNF", ["dnf", "rpm"], """exec dnf -y --refresh upgrade "$@" """, """exec dnf -y install "$@" """,
            // rpm's test fails when a package that wasn't chosen needs one of these.
            """
            rpm -e --test "$@" || exit 1
            exec dnf -y --setopt=clean_requirements_on_remove=False remove "$@"
            """, [], []),
        // zypper: 106 = a repository was skipped, 102 = restart needed, 103 = zypper itself was updated.
        new("zypper", "Zypper", ["zypper", "rpm"],
            """
            zypper --non-interactive refresh
            exec zypper --non-interactive update "$@"
            """,
            """
            zypper --non-interactive refresh
            exec zypper --non-interactive install "$@"
            """,
            """
            rpm -e --test "$@" || exit 1
            exec zypper --non-interactive remove "$@"
            """, [103, 106], [102]),
        // Arch doesn't support updating only some packages, so this ignores the names.
        new("pacman", "pacman", ["pacman"], "exec pacman -Syu --noconfirm",
            // Against the lists already here: refreshing them without a full update could break other programs.
            """exec pacman -S --needed --noconfirm "$@" """,
            // pacman itself refuses to remove what another package needs.
            """exec pacman -Rn --noconfirm "$@" """, [], []),
    ];

    private readonly LinuxTools _tools;
    private readonly IAppLog _log;
    private readonly Manager? _manager;
    private readonly Func<IReadOnlyDictionary<string, string>> _desktopEntries;
    private readonly Func<bool> _restartRequired;

    public DistroPackageSource(LinuxTools tools, IAppLog log)
        : this(tools, log, () => DesktopEntries.Read(), () => File.Exists("/run/reboot-required"))
    {
    }

    internal DistroPackageSource(LinuxTools tools, IAppLog log, Func<IReadOnlyDictionary<string, string>> desktopEntries, Func<bool> restartRequired)
    {
        _tools = tools;
        _log = log;
        _desktopEntries = desktopEntries;
        _restartRequired = restartRequired;
        _manager = Managers.FirstOrDefault(m => m.Tools.All(tools.Has));
    }

    public string Id => _manager?.Id ?? "packages";

    public string Name => _manager is null ? "Distribution packages" : $"Distribution packages ({_manager.Name})";

    public bool IsPresent => _manager is not null;

    public async Task<SourceScan> ScanAsync(CancellationToken ct)
    {
        var entries = _desktopEntries();
        var ownersTask = OwnersAsync(entries, ct);
        var (changes, warning) = await PendingAsync(ct).ConfigureAwait(false);
        var owners = await ownersTask.ConfigureAwait(false);

        // One query for the version of every menu program and every changed package.
        var versions = await InstalledVersionsAsync([.. owners.Keys.Union(changes.Select(c => c.Name))], ct).ConfigureAwait(false);
        return new SourceScan(Combine(changes, owners, versions), warning);
    }

    internal IReadOnlyList<AppItem> Combine(IReadOnlyList<PackageChange> changes, IReadOnlyDictionary<string, string> owners, IReadOnlyDictionary<string, string> versions)
    {
        changes = [.. changes.Where(c => PackageLists.IsPackageName(c.Name))
            .Select(c => c.OldVersion is null && versions.TryGetValue(c.Name, out var v) ? c with { OldVersion = v } : c)];
        var items = new List<AppItem>();

        if (_manager!.Id == "pacman")
        {
            if (changes.Count > 0)
            {
                items.Add(SystemItem("Full system update", changes,
                    "Arch Linux doesn't support updating only some packages, so everything is updated together with pacman -Syu."));
            }
        }
        else
        {
            items.AddRange(changes.Where(c => owners.ContainsKey(c.Name)).Select(c => Item(c.Name, owners[c.Name]) with
            {
                InstalledVersion = c.OldVersion ?? string.Empty,
                AvailableVersion = c.NewVersion,
                Status = AppStatus.UpdateAvailable,
            }));
            var system = changes.Where(c => !owners.ContainsKey(c.Name)).ToList();
            if (system.Count > 0)
            {
                items.Add(SystemItem("System packages", system, "Libraries and system components from your distribution, updated together."));
            }
        }

        var changed = changes.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        items.AddRange(owners.Where(o => !changed.Contains(o.Key) && versions.ContainsKey(o.Key)).Select(o => Item(o.Key, o.Value) with
        {
            InstalledVersion = versions[o.Key],
            Status = AppStatus.UpToDate,
        }));
        return items;
    }

    private AppItem Item(string id, string name) => new() { SourceId = Id, SourceName = _manager!.Name, Id = id, Name = name };

    private AppItem SystemItem(string name, IReadOnlyList<PackageChange> changes, string note) => Item(SystemItemId, name) with
    {
        Kind = AppKind.System,
        Status = AppStatus.UpdateAvailable,
        AvailableVersion = changes.Count == 1 ? "1 update" : $"{changes.Count} updates",
        Packages = changes,
        Note = note,
    };

    private async Task<(IReadOnlyList<PackageChange> Changes, string? Warning)> PendingAsync(CancellationToken ct)
    {
        switch (_manager!.Id)
        {
            case "apt":
                return await PendingAptAsync(ct).ConfigureAwait(false);

            case "dnf":
            {
                // A normal user gets a private metadata cache, so --refresh works without root. 100 = updates available.
                var r = await _tools.ReadAsync("dnf", ["-q", "--refresh", "check-update"], ct).ConfigureAwait(false);
                return r.ExitCode switch
                {
                    0 => ([], null),
                    100 => (PackageLists.ParseDnf(r.StandardOutput), null),
                    _ => throw Failed("dnf", r),
                };
            }

            case "zypper":
            {
                var r = await _tools.ReadAsync("zypper", ["-q", "list-updates"], ct).ConfigureAwait(false);
                return r.ExitCode is 0 or 106
                    ? (PackageLists.ParseZypper(r.StandardOutput), "zypper only refreshes its package lists as root, so this uses the lists already on this computer. Updating refreshes them first.")
                    : throw Failed("zypper", r);
            }

            default:
            {
                if (_tools.Has("checkupdates"))
                {
                    // checkupdates downloads the lists to a private copy. 2 = no updates.
                    var r = await _tools.ReadAsync("checkupdates", ["--nocolor"], ct).ConfigureAwait(false);
                    return r.ExitCode is 0 or 2 ? (PackageLists.ParsePacman(r.StandardOutput), null) : throw Failed("checkupdates", r);
                }

                // Exits with 1 when there is nothing to update.
                var q = await _tools.ReadAsync("pacman", ["-Qu"], ct).ConfigureAwait(false);
                return (PackageLists.ParsePacman(q.StandardOutput), "Install pacman-contrib to check with fresh package lists. This uses the lists from your last pacman -Sy.");
            }
        }
    }

    /// <summary>
    /// apt refreshes the system's lists only as root, so a scan downloads them to App Ultimator's own cache folder
    /// instead, with the same repositories, keys and signature checks. If that fails, the system's lists are used.
    /// </summary>
    private async Task<(IReadOnlyList<PackageChange> Changes, string? Warning)> PendingAptAsync(CancellationToken ct)
    {
        string? warning = null;
        string[] options = [];
        var lists = Path.Combine(AppPaths.CacheDirectory, "apt-lists");
        try
        {
            Directory.CreateDirectory(Path.Combine(lists, "partial"));
            string[] own = ["-o", $"Dir::State::Lists={lists}", "-o", "Dir::Cache::pkgcache=", "-o", "Dir::Cache::srcpkgcache="];
            var refresh = await _tools.ReadAsync("apt-get", ["-q", .. own, "update"], ct).ConfigureAwait(false);

            // The hooks apt runs after an update expect root and can make it report failure although the
            // lists arrived, so what counts is whether there are lists.
            if (Directory.EnumerateFiles(lists, "*Packages*").Any())
            {
                options = own;
            }

            if (options.Length == 0 || refresh.StandardError.Contains("Failed to fetch", StringComparison.Ordinal))
            {
                warning = "Some package lists could not be refreshed, so an update may be missing. Check your connection.";
                _log.Warn($"apt-get update: exit {refresh.ExitCode}. {refresh.StandardError.Trim()}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            _log.Warn($"Private apt lists are not usable: {ex.Message}");
            warning = "Fresh package lists could not be downloaded, so this uses the lists already on this computer.";
        }

        var r = await _tools.ReadAsync("apt-get", ["-q", .. options, "--simulate", "--with-new-pkgs", "upgrade"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? (PackageLists.ParseAptSimulation(r.StandardOutput), warning) : throw Failed("apt-get", r);
    }

    /// <summary>Which package owns each menu entry: package name to the program's display name.</summary>
    private async Task<IReadOnlyDictionary<string, string>> OwnersAsync(IReadOnlyDictionary<string, string> entries, CancellationToken ct)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entries.Count == 0)
        {
            return owners;
        }

        void Add(string package, string path)
        {
            // A package with several entries keeps the one named like the package, or else the first.
            if (PackageLists.IsPackageName(package) && entries.TryGetValue(path, out var name)
                && (!owners.ContainsKey(package) || Path.GetFileNameWithoutExtension(path) == package))
            {
                owners[package] = name;
            }
        }

        // Files that no package owns make these exit with 1 but the rest is still listed.
        var files = entries.Keys.ToArray();
        switch (_manager!.Id)
        {
            case "apt":
                foreach (var line in PackageLists.Lines((await _tools.ReadAsync("dpkg-query", ["-S", .. files], ct).ConfigureAwait(false)).StandardOutput))
                {
                    if (DpkgOwner().Match(line) is { Success: true } m)
                    {
                        Add(m.Groups[1].Value, m.Groups[2].Value);
                    }
                }

                break;
            case "pacman":
                foreach (var line in PackageLists.Lines((await _tools.ReadAsync("pacman", ["-Qo", .. files], ct).ConfigureAwait(false)).StandardOutput))
                {
                    if (PacmanOwner().Match(line) is { Success: true } m)
                    {
                        Add(m.Groups[2].Value, m.Groups[1].Value);
                    }
                }

                break;
            default:
                // rpm prints one line per file, in order; "not owned" lines contain spaces and are dropped by Add.
                var lines = PackageLists.Lines((await _tools.ReadAsync("rpm", ["-qf", "--qf", "%{NAME}\\n", .. files], ct).ConfigureAwait(false)).StandardOutput).ToArray();
                if (lines.Length == files.Length)
                {
                    for (var i = 0; i < files.Length; i++)
                    {
                        Add(lines[i], files[i]);
                    }
                }

                break;
        }

        return owners;
    }

    private async Task<IReadOnlyDictionary<string, string>> InstalledVersionsAsync(string[] packages, CancellationToken ct)
    {
        packages = [.. packages.Where(PackageLists.IsPackageName)];
        if (packages.Length == 0)
        {
            return new Dictionary<string, string>();
        }

        var r = _manager!.Id switch
        {
            "apt" => await _tools.ReadAsync("dpkg-query", ["-W", "-f", "${Package}\\t${Version}\\n", .. packages], ct).ConfigureAwait(false),
            "pacman" => await _tools.ReadAsync("pacman", ["-Q", .. packages], ct).ConfigureAwait(false),
            _ => await _tools.ReadAsync("rpm", ["-q", "--qf", "%{NAME}\\t%{VERSION}-%{RELEASE}\\n", .. packages], ct).ConfigureAwait(false),
        };
        return PackageLists.ParseVersions(r.StandardOutput);
    }

    public async Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct)
    {
        // Distributions name and split packages differently, so only names this one really has are offered.
        var apps = PopularApps.All.Where(a => a.Package is not null).ToDictionary(a => a.Package!);
        var found = await FindAsync(null, [.. apps.Keys], ct).ConfigureAwait(false);
        return [.. found.Where(f => apps.ContainsKey(f.Name)).Select(f => apps[f.Name].ToItem(Id, _manager!.Name, f.Name))];
    }

    public async Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct)
    {
        // Package names have no spaces, and what is left can't be an option or a pattern.
        var word = new string([.. text.ToLowerInvariant().Replace(' ', '-').Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+' or '_')]).Trim('-');
        return word.Length < 2 ? [] : SearchRank.Best((await FindAsync(word, [], ct).ConfigureAwait(false)).Select(f => Item(f.Name, f.Name) with
        {
            Description = f.Summary,
            Status = AppStatus.NotInstalled,
        }), word);
    }

    /// <summary>Packages whose name contains <paramref name="word"/>, or the ones named exactly <paramref name="names"/>.</summary>
    private async Task<IReadOnlyList<(string Name, string Summary)>> FindAsync(string? word, string[] names, CancellationToken ct)
    {
        static string Pattern(string s) => s.Replace(".", "[.]", StringComparison.Ordinal).Replace("+", "[+]", StringComparison.Ordinal);
        var regex = word is null ? $"^({string.Join('|', names.Select(Pattern))})$" : Pattern(word);
        var (tool, args) = _manager!.Id switch
        {
            "apt" => ("apt-cache", (string[])["search", "--names-only", regex]),
            "dnf" => ("dnf", ["-q", "repoquery", "--qf", "%{name}\t%{summary}\n", .. word is null ? names : [$"*{word}*"]]),
            "zypper" => ("zypper", ["-q", "--non-interactive", "search", "-t", "package", .. word is null ? ["--match-exact", .. names] : (string[])[word]]),
            _ => ("pacman", ["-Ss", regex]),
        };
        var r = await _tools.ReadAsync(tool, args, ct).ConfigureAwait(false);
        if (r.ExitCode != 0 && r.StandardError.Trim().Length > 0 && r.StandardOutput.Length == 0 && !(_manager.Id == "zypper" && r.ExitCode == 104))
        {
            _log.Warn($"{tool} search: exit {r.ExitCode}. {r.StandardError.Trim()}");
        }

        return PackageLists.ParseSearch(_manager.Id, r.StandardOutput);
    }

    public Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunAsync(_manager!.InstallScript, items, report, stop);

    public bool CanRemove(AppItem item) => item.Kind == AppKind.App && PackageLists.IsPackageName(item.Id) && item.Id is not (SystemItemId or "app-ultimator" or "app-updater");

    public Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunAsync(_manager!.RemoveScript, items, report, stop);

    public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) =>
        RunAsync(_manager!.UpdateScript, items, report, stop);

    /// <summary>Everything selected goes into one transaction with one password prompt.</summary>
    private async Task RunAsync(string script, IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        void ReportAll(UpdateStage stage, string? message)
        {
            foreach (var item in items)
            {
                report(new UpdateReport(item, stage, message));
            }
        }

        if (stop.IsCancellationRequested)
        {
            ReportAll(UpdateStage.Skipped, "Not started.");
            return;
        }

        var packages = items.SelectMany(i => i.Id == SystemItemId ? i.Packages.Select(p => p.Name) : [i.Id])
            .Where(PackageLists.IsPackageName).Distinct(StringComparer.Ordinal).ToArray();
        if (packages.Length == 0)
        {
            // Never run a package manager without names: "dnf upgrade" alone updates everything.
            ReportAll(UpdateStage.Failed, "There was nothing to do.");
            return;
        }

        ReportAll(UpdateStage.Running, null);
        try
        {
            var restartBefore = _restartRequired();
            var r = await _tools.RunRootScriptAsync(script, packages).ConfigureAwait(false);
            var (stage, message) = LinuxTools.Explain(_manager!.Name, r, [.. _manager.AlsoSuccess, .. _manager.RestartCodes]);
            if (stage == UpdateStage.Succeeded && (_manager.RestartCodes.Contains(r.ExitCode) || (!restartBefore && _restartRequired())))
            {
                (stage, message) = (UpdateStage.SucceededNeedsRestart, "Restart your computer to finish.");
            }

            ReportAll(stage, message);
        }
        catch (Exception ex) when (ex is SourceException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            _log.Error("Package manager", ex);
            ReportAll(UpdateStage.Failed, ex.Message);
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) => Task.FromResult<AppDetails?>(null);

    private SourceException Failed(string tool, ProcessResult r)
    {
        _log.Warn($"{tool} exit {r.ExitCode}: {r.StandardError.Trim()}");
        var reason = PackageLists.Lines(r.StandardError).LastOrDefault();
        return new SourceException($"{tool} could not list updates (exit code {r.ExitCode}). {reason}".TrimEnd());
    }

    /// <summary>"firefox:amd64, other: /usr/share/applications/firefox.desktop"</summary>
    [GeneratedRegex(@"^([^:,\s]+)[^/]*: (/.+)$")]
    private static partial Regex DpkgOwner();

    /// <summary>"/usr/share/applications/firefox.desktop is owned by firefox 133.0-1"</summary>
    [GeneratedRegex(@"^(/.+) is owned by (\S+) \S+$")]
    private static partial Regex PacmanOwner();
}
