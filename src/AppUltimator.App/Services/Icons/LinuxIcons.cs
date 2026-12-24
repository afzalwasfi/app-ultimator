using AppUltimator.Core.Models;

namespace AppUltimator.App.Services.Icons;

/// <summary>PNG icons from the hicolor theme, pixmaps, Flatpak exports and snaps.</summary>
internal sealed class LinuxIcons
{
    // Nearest useful size first; anything larger is scaled down.
    private static readonly string[] Sizes = ["64x64", "48x48", "96x96", "128x128", "256x256", "512x512", "32x32"];

    private readonly string _root;
    private readonly string[] _themes;
    private readonly Dictionary<string, string> _iconByName = new(StringComparer.Ordinal);

    public LinuxIcons(string root)
    {
        _root = root;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _themes =
        [
            Path.Combine(root, "usr/share/icons/hicolor"),
            Path.Combine(root, "var/lib/flatpak/exports/share/icons/hicolor"),
            Path.Combine(home, ".local/share/flatpak/exports/share/icons/hicolor"),
        ];

        var menu = Path.Combine(root, "usr/share/applications");
        if (Directory.Exists(menu))
        {
            foreach (var file in Directory.EnumerateFiles(menu, "*.desktop"))
            {
                try
                {
                    if (ParseEntry(File.ReadLines(file)) is ({ } name, { } icon))
                    {
                        _iconByName.TryAdd(name, icon);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A broken link: that program gets a letter tile.
                }
            }
        }
    }

    /// <summary>The first Name and Icon of the main section.</summary>
    internal static (string? Name, string? Icon) ParseEntry(IEnumerable<string> lines)
    {
        string? name = null, icon = null;
        foreach (var line in lines.SkipWhile(l => l.Trim() != "[Desktop Entry]").Skip(1).TakeWhile(l => !l.StartsWith('[')))
        {
            if (line.Split('=', 2, StringSplitOptions.TrimEntries) is [var key, { Length: > 0 } value])
            {
                name ??= key == "Name" ? value : null;
                icon ??= key == "Icon" ? value : null;
            }
        }

        return (name, icon);
    }

    public string? Find(AppItem item)
    {
        // A Flatpak id is "installation/app id"; the app id is also its icon name.
        var id = item.Id[(item.Id.LastIndexOf('/') + 1)..];
        string?[] names = [_iconByName.GetValueOrDefault(item.Name), id];
        foreach (var name in names.OfType<string>())
        {
            if (Path.IsPathRooted(name))
            {
                if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(name))
                {
                    return name;
                }

                continue;
            }

            var file = _themes.SelectMany(t => Sizes.Select(s => Path.Combine(t, s, "apps", name + ".png")))
                .Append(Path.Combine(_root, "usr/share/pixmaps", name + ".png"))
                .Append(Path.Combine(_root, "snap", name, "current/meta/gui/icon.png"))
                .FirstOrDefault(File.Exists);
            if (file is not null)
            {
                return file;
            }
        }

        return null;
    }
}
