using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources;

/// <summary>An app many people want, with its id in each catalog that has it.</summary>
/// <param name="Category">The heading it goes under.</param>
/// <param name="Name">The name people know.</param>
/// <param name="Description">What it is, in a few words.</param>
/// <param name="Winget">Id in the winget catalog.</param>
/// <param name="Flathub">Id on Flathub.</param>
/// <param name="Package">Usual package name in Linux distributions. Checked against the real one before it is offered.</param>
public sealed record PopularApp(string Category, string Name, string Description, string? Winget, string? Flathub, string? Package)
{
    internal AppItem ToItem(string sourceId, string sourceName, string id) => new()
    {
        SourceId = sourceId,
        SourceName = sourceName,
        Id = id,
        Name = Name,
        Description = Description,
        Category = Category,
        Status = AppStatus.NotInstalled,
    };
}

/// <summary>
/// The starting page of the catalog. Only names and ids are kept here: versions, addresses and checksums
/// always come from the package manager when something is installed.
/// </summary>
public static class PopularApps
{
    /// <summary>The well-known app behind a search result, if it is one.</summary>
    internal static PopularApp? Match(AppItem item)
    {
        var id = item.Id[(item.Id.LastIndexOf('/') + 1)..];
        return All.FirstOrDefault(a => item.SourceId switch
        {
            "winget" => id.Equals(a.Winget, StringComparison.OrdinalIgnoreCase),
            "flatpak" => id.Equals(a.Flathub, StringComparison.OrdinalIgnoreCase),
            "snap" => false,
            _ => id == a.Package,
        });
    }

    public static IReadOnlyList<PopularApp> All { get; } =
    [
        new("Browsers", "Google Chrome", "Google's web browser", "Google.Chrome", "com.google.Chrome", null),
        new("Browsers", "Mozilla Firefox", "Private, independent web browser", "Mozilla.Firefox", "org.mozilla.firefox", "firefox"),
        new("Browsers", "Brave", "Blocks ads and trackers", "Brave.Brave", "com.brave.Browser", null),
        new("Browsers", "Vivaldi", "Browser with deep customization", "Vivaldi.Vivaldi", "com.vivaldi.Vivaldi", null),
        new("Browsers", "Opera", "Browser with a built-in sidebar", "Opera.Opera", "com.opera.Opera", null),
        new("Chat and email", "Discord", "Voice, video and text chat", "Discord.Discord", "com.discordapp.Discord", null),
        new("Chat and email", "Slack", "Team messaging", "SlackTechnologies.Slack", "com.slack.Slack", null),
        new("Chat and email", "Zoom Workplace", "Video meetings", "Zoom.Zoom", "us.zoom.Zoom", null),
        new("Chat and email", "Telegram Desktop", "Messaging across devices", "Telegram.TelegramDesktop", "org.telegram.desktop", "telegram-desktop"),
        new("Chat and email", "Signal", "End-to-end encrypted messaging", "OpenWhisperSystems.Signal", "org.signal.Signal", null),
        new("Chat and email", "Mozilla Thunderbird", "Email and calendar", "Mozilla.Thunderbird", "org.mozilla.Thunderbird", "thunderbird"),
        new("Music and video", "VLC media player", "Plays almost any video or audio file", "VideoLAN.VLC", "org.videolan.VLC", "vlc"),
        new("Music and video", "Spotify", "Music and podcast streaming", "Spotify.Spotify", "com.spotify.Client", null),
        new("Music and video", "OBS Studio", "Screen recording and live streaming", "OBSProject.OBSStudio", "com.obsproject.Studio", "obs-studio"),
        new("Music and video", "Audacity", "Audio recorder and editor", "Audacity.Audacity", "org.audacityteam.Audacity", "audacity"),
        new("Music and video", "HandBrake", "Converts video to other formats", "HandBrake.HandBrake", "fr.handbrake.ghb", "handbrake"),
        new("Music and video", "Kdenlive", "Video editor", "KDE.Kdenlive", "org.kde.kdenlive", "kdenlive"),
        new("Photos and design", "GIMP", "Image editor", "GIMP.GIMP.3", "org.gimp.GIMP", "gimp"),
        new("Photos and design", "Inkscape", "Vector drawing", "Inkscape.Inkscape", "org.inkscape.Inkscape", "inkscape"),
        new("Photos and design", "Krita", "Digital painting", "KDE.Krita", "org.kde.krita", "krita"),
        new("Photos and design", "Blender", "3D modelling and animation", "BlenderFoundation.Blender", "org.blender.Blender", "blender"),
        new("Photos and design", "paint.net", "Simple photo editor", "dotPDN.PaintDotNet", null, null),
        new("Documents and notes", "LibreOffice", "Free office suite", "TheDocumentFoundation.LibreOffice", "org.libreoffice.LibreOffice", "libreoffice"),
        new("Documents and notes", "ONLYOFFICE", "Opens Microsoft Office files", "ONLYOFFICE.DesktopEditors", "org.onlyoffice.desktopeditors", null),
        new("Documents and notes", "Adobe Acrobat Reader", "PDF reader", "Adobe.Acrobat.Reader.64-bit", null, null),
        new("Documents and notes", "Okular", "Document and PDF reader", null, "org.kde.okular", "okular"),
        new("Documents and notes", "SumatraPDF", "Small, fast PDF and e-book reader", "SumatraPDF.SumatraPDF", null, null),
        new("Documents and notes", "Notion", "Notes, documents and projects", "Notion.Notion", null, null),
        new("Documents and notes", "Obsidian", "Linked notes in plain files", "Obsidian.Obsidian", "md.obsidian.Obsidian", null),
        new("Files and tools", "7-Zip", "Opens and makes archives", "7zip.7zip", null, null),
        new("Files and tools", "Everything", "Finds files by name instantly", "voidtools.Everything", null, null),
        new("Files and tools", "Microsoft PowerToys", "Extra tools for Windows", "Microsoft.PowerToys", null, null),
        new("Files and tools", "ShareX", "Screenshots and screen recording", "ShareX.ShareX", null, null),
        new("Files and tools", "Flameshot", "Screenshots you can draw on", null, "org.flameshot.Flameshot", "flameshot"),
        new("Files and tools", "WizTree", "Shows what is filling your disk", "AntibodySoftware.WizTree", null, null),
        new("Files and tools", "Revo Uninstaller", "Removes programs and their leftovers", "RevoUninstaller.RevoUninstaller", null, null),
        new("Files and tools", "Rufus", "Makes bootable USB drives", "Rufus.Rufus", null, null),
        new("Files and tools", "qBittorrent", "BitTorrent client", "qBittorrent.qBittorrent", "org.qbittorrent.qBittorrent", "qbittorrent"),
        new("Cloud and remote access", "Google Drive", "Syncs files with Google Drive", "Google.GoogleDrive", null, null),
        new("Cloud and remote access", "Dropbox", "Syncs files with Dropbox", "Dropbox.Dropbox", "com.dropbox.Client", null),
        new("Cloud and remote access", "TeamViewer", "Remote control and support", "TeamViewer.TeamViewer", null, null),
        new("Cloud and remote access", "AnyDesk", "Remote desktop", "AnyDesk.AnyDesk", "com.anydesk.Anydesk", null),
        new("Security", "Bitwarden", "Password manager that syncs", "Bitwarden.Bitwarden", "com.bitwarden.desktop", null),
        new("Security", "KeePassXC", "Password manager that stays offline", "KeePassXCTeam.KeePassXC", "org.keepassxc.KeePassXC", "keepassxc"),
        new("Security", "Malwarebytes", "Finds and removes malware", "Malwarebytes.Malwarebytes", null, null),
        new("Games", "Steam", "Game store and library", "Valve.Steam", "com.valvesoftware.Steam", null),
        new("Games", "Epic Games Launcher", "Game store and library", "EpicGames.EpicGamesLauncher", null, null),
        new("Games", "Heroic Games Launcher", "Plays Epic, GOG and Amazon games", "HeroicGamesLauncher.HeroicGamesLauncher", "com.heroicgameslauncher.hgl", null),
        new("Games", "Lutris", "Game manager for Linux", null, "net.lutris.Lutris", "lutris"),
        new("Development", "Visual Studio Code", "Code editor", "Microsoft.VisualStudioCode", "com.visualstudio.code", null),
        new("Development", "Git", "Version control", "Git.Git", null, "git"),
        new("Development", "Notepad++", "Text and code editor", "Notepad++.Notepad++", null, null),
        new("Development", "Python 3.14", "Programming language", "Python.Python.3.14", null, null),
        new("Development", "Node.js LTS", "JavaScript runtime", "OpenJS.NodeJS.LTS", null, "nodejs"),
        new("Development", "Docker Desktop", "Runs containers", "Docker.DockerDesktop", null, null),
    ];
}

/// <summary>Puts search results in the order people expect.</summary>
internal static class SearchRank
{
    /// <summary>Per source, so a big catalog never crowds out a small one.</summary>
    public const int Limit = 40;

    public static IReadOnlyList<AppItem> Best(IEnumerable<AppItem> items, string text)
    {
        // Well-known apps lead, so a lookalike with the same name never comes before the real one.
        int Rank(AppItem i) =>
            PopularApps.Match(i) is { } known && $"{known.Name} {i.Name} {i.Id}".Contains(text, StringComparison.OrdinalIgnoreCase) ? -1
            : i.Id.Equals(text, StringComparison.OrdinalIgnoreCase) || i.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
            : i.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
            : i.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ? 2
            : i.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ? 3
            : 4;

        // A stable sort, so each catalog's own order decides between equals.
        var taken = new Dictionary<string, int>();
        return [.. items.DistinctBy(i => i.Key).OrderBy(Rank).Where(i => (taken[i.SourceName] = taken.GetValueOrDefault(i.SourceName) + 1) <= Limit)];
    }
}
