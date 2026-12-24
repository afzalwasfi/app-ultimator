using System.Text.RegularExpressions;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Linux;

/// <summary>Parsers for what each package manager prints about pending updates.</summary>
internal static partial class PackageLists
{
    /// <summary>
    /// <c>apt-get -s upgrade --with-new-pkgs</c>: "Inst libc6 [2.39-0ubuntu8.3] (2.39-0ubuntu8.4 Ubuntu:24.04/noble-updates [amd64])".
    /// Lines without an old version are new dependencies, which come along with the package that needs them.
    /// The simulation already leaves out held packages and Ubuntu's phased updates.
    /// </summary>
    public static IReadOnlyList<PackageChange> ParseAptSimulation(string? output) =>
        [.. Lines(output).Select(l => AptInst().Match(l)).Where(m => m.Success)
            .Select(m => new PackageChange(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value))
            .DistinctBy(p => p.Name)];

    /// <summary>
    /// <c>dnf -q check-update</c>: "kernel.x86_64   6.11.5-300.fc41   updates". dnf 4 wraps long names onto their
    /// own line; dnf5 prints an "Upgrades" heading. Parsing stops at the obsoletes section.
    /// </summary>
    public static IReadOnlyList<PackageChange> ParseDnf(string? output)
    {
        var result = new List<PackageChange>();
        string? pending = null;
        foreach (var line in Lines(output))
        {
            if (line.StartsWith("Obsoleting", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (pending is not null)
            {
                tokens = [pending, .. tokens];
                pending = null;
            }

            if (tokens.Length == 1)
            {
                // Only a "name.arch" can wrap; a lone word such as dnf5's heading is not a package.
                pending = tokens[0].LastIndexOf('.') > 0 ? tokens[0] : null;
                continue;
            }

            if (tokens.Length == 3 && tokens[1].Any(char.IsAsciiDigit) && tokens[0].LastIndexOf('.') is > 0 and var dot)
            {
                result.Add(new PackageChange(tokens[0][..dot], null, tokens[1]));
            }
        }

        return [.. result.DistinctBy(p => p.Name)];
    }

    /// <summary><c>zypper -q list-updates</c>: a table whose columns are located by its header row.</summary>
    public static IReadOnlyList<PackageChange> ParseZypper(string? output)
    {
        var result = new List<PackageChange>();
        int name = 2, current = 3, available = 4;
        foreach (var line in Lines(output).Where(l => l.Contains('|', StringComparison.Ordinal)))
        {
            var cells = line.Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Contains("Name") && cells.Contains("Available Version"))
            {
                name = Array.IndexOf(cells, "Name");
                current = Array.IndexOf(cells, "Current Version");
                available = Array.IndexOf(cells, "Available Version");
                continue;
            }

            if (cells.Length > Math.Max(name, available) && cells[name].Length > 0)
            {
                var old = current >= 0 && current < cells.Length && cells[current].Length > 0 ? cells[current] : null;
                result.Add(new PackageChange(cells[name], old, cells[available]));
            }
        }

        return [.. result.DistinctBy(p => p.Name)];
    }

    /// <summary><c>checkupdates</c> or <c>pacman -Qu</c>: "linux 6.12.1-1 -&gt; 6.12.4-1". "[ignored]" lines are left out.</summary>
    public static IReadOnlyList<PackageChange> ParsePacman(string? output) =>
        [.. Lines(output).Select(l => PacmanLine().Match(l)).Where(m => m.Success)
            .Select(m => new PackageChange(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value))];

    /// <summary>"name version" or "name\tversion" per line, as rpm, dpkg-query and pacman -Q print it.</summary>
    public static IReadOnlyDictionary<string, string> ParseVersions(string? output)
    {
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Lines(output))
        {
            var parts = line.Split(['\t', ' '], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && IsPackageName(parts[0]))
            {
                versions.TryAdd(parts[0], parts[1]);
            }
        }

        return versions;
    }

    /// <summary>
    /// <c>snap list</c> and <c>snap refresh --list</c>: Name, Version, Rev, then columns that differ, and Notes last.
    /// Anything without a numeric revision is a heading or a message.
    /// </summary>
    public static IReadOnlyList<(string Name, string Version, string Notes)> ParseSnap(string? output) =>
        [.. Lines(output).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(t => t.Length >= 5 && IsPackageName(t[0]) && SnapRevision().IsMatch(t[2]))
            .Select(t => (t[0], t[1], t[^1]))];

    /// <summary>
    /// Tab-separated rows, as flatpak prints with --columns to a pipe. Values missing at the end of a row,
    /// such as a version the remote doesn't publish, come back empty.
    /// </summary>
    public static IReadOnlyList<string[]> ParseFlatpak(string? output, int columns) =>
        [.. (output ?? string.Empty).Split('\n').Select(l => l.TrimEnd('\r').Split('\t').Select(c => c.Trim()).ToArray())
            .Where(c => c.Length <= columns && FlatpakId().IsMatch(c[0]))
            .Select(c => (string[])[.. c, .. Enumerable.Repeat(string.Empty, columns - c.Length)])];

    /// <summary>
    /// Package names and summaries from a search. apt-cache: "vlc - multimedia player". dnf: name, tab, summary.
    /// zypper: a table. pacman: "extra/vlc 3.0.21-1 [installed]" with the summary indented on the next line.
    /// </summary>
    public static IReadOnlyList<(string Name, string Summary)> ParseSearch(string manager, string? output)
    {
        var found = new List<(string Name, string Summary)>();
        var column = (Name: 1, Summary: 2);
        foreach (var line in Lines(output))
        {
            switch (manager)
            {
                case "apt" when line.Split(" - ", 2) is [var name, var summary]:
                    found.Add((name, summary));
                    break;
                case "dnf" when line.Split('\t', 2) is [var name, var summary]:
                    found.Add((name, summary));
                    break;
                case "zypper" when line.Split('|').Select(c => c.Trim()).ToArray() is { Length: >= 3 } cells:
                    if (cells.Contains("Name") && cells.Contains("Summary"))
                    {
                        column = (Array.IndexOf(cells, "Name"), Array.IndexOf(cells, "Summary"));
                    }
                    else
                    {
                        found.Add((cells[column.Name], cells[column.Summary]));
                    }

                    break;
                case "pacman" when char.IsWhiteSpace(line[0]):
                    if (found.Count > 0 && found[^1].Summary.Length == 0)
                    {
                        found[^1] = (found[^1].Name, line.Trim());
                    }

                    break;
                case "pacman" when line.Split(' ')[0].Split('/', 2) is [_, var name]:
                    found.Add((name, string.Empty));
                    break;
            }
        }

        return [.. found.Where(f => IsPackageName(f.Name)).DistinctBy(f => f.Name)];
    }

    /// <summary>
    /// <c>snap find</c>: Name, Version, Publisher, Notes and Summary, lined up in columns at least two spaces apart.
    /// </summary>
    public static IReadOnlyList<(string Name, string Version, string Notes, string Summary)> ParseSnapFind(string? output) =>
        [.. Lines(output).Skip(1).Select(l => ColumnGap().Split(l, 5))
            .Where(c => c.Length == 5 && IsPackageName(c[0]))
            .Select(c => (c[0], c[1], c[3], c[4]))];

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex ColumnGap();

    /// <summary>Every name is checked before it goes on a root command line.</summary>
    public static bool IsPackageName(string name) => PackageName().IsMatch(name);

    public static IEnumerable<string> Lines(string? output) =>
        (output ?? string.Empty).Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0);

    [GeneratedRegex(@"^Inst (\S+) \[([^\]]+)\] \((\S+)")]
    private static partial Regex AptInst();

    [GeneratedRegex(@"^(\S+)\s+(\S+)\s+->\s+([^\s\[\]]+)\s*$")]
    private static partial Regex PacmanLine();

    [GeneratedRegex(@"^x?[0-9]+$")]
    private static partial Regex SnapRevision();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_\-]*(\.[A-Za-z0-9_\-]+)+\z")]
    private static partial Regex FlatpakId();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.+:@~\-]*\z")]
    private static partial Regex PackageName();
}
