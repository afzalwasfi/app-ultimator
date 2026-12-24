using System.Text.RegularExpressions;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Leftovers;

/// <summary>A file or folder that an uninstalled program left behind.</summary>
public sealed record Leftover(string Path, long Bytes, string Program);

/// <summary>What is known about a program before it goes: afterwards nobody can say where it was.</summary>
public sealed record ProgramTrace(AppItem Item, IReadOnlyList<string> Names, IReadOnlyList<string> Publishers, string? Folder);

/// <summary>A program as the system records it.</summary>
public sealed record InstalledRecord(string Key, string Name, string? Publisher, string? Folder);

/// <summary>Where programs keep things on this computer.</summary>
/// <param name="Data">Folders with one folder per program or publisher.</param>
/// <param name="Menus">Start menu folders: shortcuts and folders of shortcuts.</param>
/// <param name="Desktops">Only shortcuts are looked at here, never folders: those are the user's own.</param>
/// <param name="Home">Linux: the home folder, for Flatpak and Snap data.</param>
public sealed record LeftoverPlaces(IReadOnlyList<string> Data, IReadOnlyList<string> Menus, IReadOnlyList<string> Desktops, string? Home);

public interface ILeftovers
{
    IReadOnlyList<ProgramTrace> Trace(IReadOnlyList<AppItem> items);

    /// <summary>Only looks. <paramref name="remaining"/> is what is still installed, and nothing of theirs is listed.</summary>
    IReadOnlyList<Leftover> Find(IReadOnlyList<ProgramTrace> gone, IReadOnlyList<AppItem> remaining);

    /// <summary>Moves them to the Recycle Bin or Trash and returns the ones that are still there.</summary>
    Task<IReadOnlyList<Leftover>> RemoveAsync(IReadOnlyList<Leftover> leftovers);
}

/// <summary>
/// Looks only in known places, and only for a folder with exactly the program's name, directly or inside a folder
/// with its publisher's name. A folder that could belong to a program that is still installed is left out:
/// missing something is a nuisance, deleting the wrong thing is a disaster.
/// </summary>
public sealed partial class LeftoverFinder(LeftoverPlaces places, Func<IReadOnlyList<InstalledRecord>> readInstalled, Func<IReadOnlyList<string>, Task> recycle, IAppLog log) : ILeftovers
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Folder names that belong to the system or to many programs.</summary>
    private static readonly HashSet<string> Shared =
    [
        "MICROSOFT", "WINDOWS", "WINDOWSAPPS", "WINDOWSNT", "TEMP", "PACKAGES", "PACKAGECACHE", "PROGRAMS", "COMMONFILES", "APPLICATIONDATA", "APPDATA",
        "GOOGLE", "MOZILLA", "ADOBE", "APPLE", "INTEL", "AMD", "NVIDIA", "ORACLE", "JAVA", "HP", "DELL", "LENOVO", "CACHE", "DATA", "DEFAULT", "DESKTOP", "DOCUMENTS",
        "HISTORY", "PUBLISHERS", "VIRTUALSTORE", "STARTMENU", "STARTUP", "TEMPLATES", "ACCESSORIES", "ADMINISTRATIVETOOLS", "SETUP", "INSTALLER", "UPDATE", "UPDATER", "RUNTIME", "TOOLS", "USERDATA",
        "NUGET", "NPM", "PIP", "SSH", "APPLICATIONS", "ICONS", "THEMES", "FONTS", "TRASH", "SYSTEMD", "AUTOSTART", "DCONF", "PULSE", "MIME", "SOUNDS", "KEYRINGS", "FLATPAK", "SNAP",
        "APPULTIMATOR", "APPUPDATER",
    ];

    public IReadOnlyList<ProgramTrace> Trace(IReadOnlyList<AppItem> items)
    {
        var installed = readInstalled();
        return [.. items.Where(i => !i.Id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase)).Select(item =>
        {
            var key = item.Id[(item.Id.LastIndexOf('\\') + 1)..];
            var record = installed.FirstOrDefault(r => r.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? installed.FirstOrDefault(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));

            // "VideoLAN.VLC" names the publisher and the program; other sources' ids name only the program.
            var parts = item.SourceId == "winget" && !item.Id.Contains('\\') ? item.Id.Split('.') : [];
            var id = parts.Length > 1 ? parts[^1] : item.SourceId == "winget" ? string.Empty : item.Id[(item.Id.LastIndexOf('/') + 1)..];
            return new ProgramTrace(
                item,
                [.. new[] { CleanName(item.Name), CleanName(record?.Name ?? string.Empty), id }.Where(IsUsable).Distinct(StringComparer.OrdinalIgnoreCase)],
                [.. new[] { CleanPublisher(record?.Publisher ?? string.Empty), parts.Length > 1 ? parts[0] : string.Empty }
                    .Where(p => Plain(p).Length >= 2 && Plain(p) != "MICROSOFT").Distinct(StringComparer.OrdinalIgnoreCase)],
                string.IsNullOrWhiteSpace(record?.Folder) ? null : record.Folder.Trim().Trim('"'));
        })];
    }

    private static string Plain(string text) => new([.. text.ToUpperInvariant().Where(char.IsLetterOrDigit)]);

    private static bool IsUsable(string name) => Plain(name) is { Length: >= 3 } plain && plain.Any(char.IsLetter) && !Shared.Contains(plain);

    /// <summary>"Inno Setup version 6.7.4" and "Zoom Workplace (64-bit)" without what isn't the name.</summary>
    internal static string CleanName(string name) => Noise().Replace(name, string.Empty).Trim();

    private static string CleanPublisher(string name) => Company().Replace(name, string.Empty).Trim().TrimEnd(',', '.');

    [GeneratedRegex(@"\s*\([^)]*\)|\s+(version\s+)?v?\d+(\.\d+)+\b.*$|\s+for Windows$", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"(,?\s+(inc|llc|ltd|gmbh|corp|corporation|limited|company|foundation|project|team|s\.?r\.?o|b\.?v|a\.?g|s\.?a)\b\.?)+$", RegexOptions.IgnoreCase)]
    private static partial Regex Company();

    public IReadOnlyList<Leftover> Find(IReadOnlyList<ProgramTrace> gone, IReadOnlyList<AppItem> remaining)
    {
        var records = readInstalled();
        var names = remaining.Select(r => r.Name).Concat(records.Select(r => r.Name)).Select(CleanName).Where(n => n.Length > 0).ToList();
        var publishers = records.Select(r => Plain(CleanPublisher(r.Publisher ?? string.Empty))).ToHashSet();
        var folders = records.Select(r => r.Folder?.Trim().Trim('"')).Where(f => !string.IsNullOrWhiteSpace(f) && Path.IsPathFullyQualified(f!)).Select(f => Normal(f!)).ToList();

        // "Python" also covers "Python Launcher": when in doubt it belongs to the program that stays.
        bool Stays(string name) => publishers.Contains(Plain(name)) || names.Any(n => Plain(n) == Plain(name) || n.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase));

        var found = new List<Leftover>();
        foreach (var trace in gone)
        {
            foreach (var path in Candidates(trace, Stays, remaining))
            {
                if (IsPlainEntry(path) && !folders.Any(f => Contains(path, f) || Contains(f, path)) && !found.Any(f => Contains(f.Path, path)))
                {
                    found.RemoveAll(f => Contains(path, f.Path));
                    found.Add(new Leftover(path, SizeOf(path), trace.Item.Name));
                }
            }
        }

        foreach (var item in found)
        {
            log.Info($"Left behind by {item.Program}: {item.Path} ({item.Bytes} bytes)");
        }

        return found;
    }

    private IEnumerable<string> Candidates(ProgramTrace trace, Func<string, bool> stays, IReadOnlyList<AppItem> remaining)
    {
        if (places.Home is not null && trace.Item.SourceId is "flatpak" or "snap")
        {
            // These two give every app a data folder named after its id.
            var id = trace.Item.Id[(trace.Item.Id.LastIndexOf('/') + 1)..];
            if (places.Home is not null && id is not ("" or "." or "..") && !remaining.Any(r => r.SourceId == trace.Item.SourceId && r.Id[(r.Id.LastIndexOf('/') + 1)..] == id))
            {
                yield return trace.Item.SourceId == "flatpak" ? Path.Combine(places.Home, ".var", "app", id) : Path.Combine(places.Home, "snap", id);
            }

            yield break;
        }

        var wanted = trace.Names.Where(n => !stays(n)).Select(Plain).ToHashSet();
        if (wanted.Count == 0)
        {
            yield break;
        }

        var publishers = trace.Publishers.Select(Plain).ToHashSet();
        foreach (var root in places.Data)
        {
            foreach (var folder in Folders(root))
            {
                var name = Plain(Path.GetFileName(folder));
                if (wanted.Contains(name))
                {
                    yield return Normal(folder);
                }
                else if (publishers.Contains(name))
                {
                    foreach (var inner in Folders(folder).Where(f => wanted.Contains(Plain(Path.GetFileName(f)))))
                    {
                        // A publisher's folder that holds nothing else would only stay behind empty.
                        yield return Normal(!Shared.Contains(name) && Directory.EnumerateFileSystemEntries(folder).Count() == 1 ? folder : inner);
                    }
                }
            }
        }

        foreach (var menu in places.Menus)
        {
            foreach (var folder in Folders(menu).Where(f => wanted.Contains(Plain(Path.GetFileName(f)))))
            {
                yield return Normal(folder);
            }
        }

        foreach (var place in places.Menus.Concat(places.Desktops).Where(Directory.Exists))
        {
            foreach (var link in Directory.EnumerateFiles(place, "*.lnk").Where(f => wanted.Contains(Plain(CleanName(Path.GetFileNameWithoutExtension(f))))))
            {
                yield return Normal(link);
            }
        }

        // Where it was installed, when that is a folder of its own.
        if (trace.Folder is { } home && Path.IsPathFullyQualified(home) && !home.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(home))
        {
            var folder = Normal(home);
            if (wanted.Contains(Plain(CleanName(Path.GetFileName(folder)))) && Path.GetDirectoryName(folder) is not null && !places.Data.Any(d => Contains(folder, Normal(d))))
            {
                yield return folder;
            }
        }
    }

    private static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Whether <paramref name="outer"/> is <paramref name="inner"/> or a folder above it.</summary>
    private static bool Contains(string outer, string inner) =>
        inner.Equals(outer, PathComparison) || inner.StartsWith(outer + Path.DirectorySeparatorChar, PathComparison);

    /// <summary>A link points at something else, which isn't a leftover.</summary>
    private static bool IsPlainEntry(string path) =>
        (File.Exists(path) || Directory.Exists(path)) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private IEnumerable<string> Folders(string root)
    {
        try
        {
            return Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"{root}: {ex.Message}");
            return [];
        }
    }

    private static long SizeOf(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : new DirectoryInfo(path)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public async Task<IReadOnlyList<Leftover>> RemoveAsync(IReadOnlyList<Leftover> leftovers)
    {
        var paths = leftovers.Select(l => l.Path).Where(IsPlainEntry).ToList();
        if (paths.Count > 0)
        {
            log.Info($"Moving to the bin: {string.Join(", ", paths)}");
            await recycle(paths).ConfigureAwait(false);
        }

        return [.. leftovers.Where(l => File.Exists(l.Path) || Directory.Exists(l.Path))];
    }
}
