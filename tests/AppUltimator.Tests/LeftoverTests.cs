using AppUltimator.Core.Leftovers;
using AppUltimator.Core.Models;
using AppUltimator.Core.Infrastructure;

namespace AppUltimator.Tests;

public sealed class LeftoverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;
    private readonly List<InstalledRecord> _records = [];
    private readonly List<string> _recycled = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Make(params string[] parts)
    {
        var folder = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "file.txt"), "12345");
        return folder;
    }

    private LeftoverFinder Finder() => new(
        new LeftoverPlaces([Path.Combine(_root, "Roaming"), Path.Combine(_root, "Files")], [Path.Combine(_root, "Menu")], [Path.Combine(_root, "Desktop")], Path.Combine(_root, "home")),
        () => [.. _records],
        paths =>
        {
            _recycled.AddRange(paths);
            foreach (var path in paths)
            {
                Directory.Delete(path, recursive: true);
            }

            return Task.CompletedTask;
        }, NullAppLog.Instance);

    private static AppItem Item(string id, string name, string source = "winget") => new() { SourceId = source, SourceName = source, Id = id, Name = name, InstalledVersion = "1.0", Status = AppStatus.UpToDate };

    /// <summary>What is found after the program's own record is gone.</summary>
    private IEnumerable<string> Find(AppItem gone, params AppItem[] remaining)
    {
        var finder = Finder();
        var traces = finder.Trace([gone]);
        _records.RemoveAll(r => r.Name == gone.Name);
        return finder.Find(traces, remaining).Select(l => Path.GetRelativePath(_root, l.Path).Replace('\\', '/')).Order(StringComparer.Ordinal);
    }

    [Fact]
    public void Folders_and_shortcuts_with_the_programs_name_are_found()
    {
        _records.Add(new("vlc", "VLC media player", "VideoLAN", Path.Combine(_root, "Files", "VideoLAN", "VLC")));
        Make("Roaming", "vlc");
        Make("Files", "VideoLAN", "VLC");
        File.Delete(Path.Combine(_root, "Files", "VideoLAN", "file.txt"));
        Make("Menu");
        Make("Desktop", "VLC");
        File.WriteAllText(Path.Combine(_root, "Desktop", "VLC media player.lnk"), "x");
        Make("Roaming", "vlc-notes");
        Make("Roaming", "Other");

        // The user's own folder on the desktop and everything that only looks similar stay.
        Assert.Equal(["Desktop/VLC media player.lnk", "Files/VideoLAN", "Roaming/vlc"], Find(Item("VideoLAN.VLC", "VLC media player")));
    }

    [Fact]
    public void Nothing_of_a_program_that_stays_is_found()
    {
        _records.Add(new("a", "Python 3.14.2 (64-bit)", "Python Software Foundation", null));
        _records.Add(new("b", "Python Launcher", "Python Software Foundation", null));
        Make("Roaming", "Python");
        Assert.Empty(Find(Item("Python.Python.3.14", "Python 3.14.2 (64-bit)")));

        // Same name in another source, a folder above another program's, and a publisher others share.
        Make("Roaming", "Tool");
        Assert.Empty(Find(Item("Maker.Tool", "Tool"), Item("tool", "Tool", "chocolatey")));
        _records.Add(new("c", "Something", "Maker", Path.Combine(_root, "Roaming", "Tool", "plugins")));
        Assert.Empty(Find(Item("Maker.Tool", "Tool")));
        _records.Add(new("d", "Else", "Tool Inc.", null));
        _records.RemoveAll(r => r.Key == "c");
        Assert.Empty(Find(Item("Maker.Tool", "Tool")));
    }

    [Theory]
    [InlineData("Maker.Microsoft", "Microsoft", "Microsoft")]
    [InlineData("Maker.Temp", "Temp", "Temp")]
    [InlineData("Maker.UI", "UI", "UI")]
    [InlineData("Maker.2024", "2024", "2024")]
    [InlineData("App.Updater", "App Ultimator", "AppUltimator")]
    public void Shared_and_short_names_are_never_used(string id, string name, string folder)
    {
        Make("Roaming", folder);
        Assert.Empty(Find(Item(id, name)));
    }

    [Fact]
    public void An_install_folder_elsewhere_counts_only_when_it_has_the_programs_name()
    {
        var shared = Make("Drive", "Tools");
        _records.Add(new("a", "Editor", null, shared));
        Assert.Empty(Find(Item("Maker.Editor", "Editor")));
        _records.Add(new("a", "Editor", null, Make("Drive", "Editor")));
        Assert.Equal(["Drive/Editor"], Find(Item("Maker.Editor", "Editor")));
    }

    [Fact]
    public void Flatpak_data_is_kept_while_another_copy_is_installed()
    {
        Make("home", ".var", "app", "org.gimp.GIMP");
        var gone = Item("user/org.gimp.GIMP", "GIMP", "flatpak");
        Assert.Empty(Find(gone, Item("system/org.gimp.GIMP", "GIMP", "flatpak")));
        Assert.Equal(["home/.var/app/org.gimp.GIMP"], Find(gone));
    }

    [Fact]
    public async Task Only_what_was_passed_goes_and_what_stays_is_reported()
    {
        var folder = Make("Roaming", "Editor");
        var finder = Finder();
        var leftover = Assert.Single(finder.Find(finder.Trace([Item("Maker.Editor", "Editor")]), []));
        Assert.Equal(5, leftover.Bytes);
        Assert.Empty(await finder.RemoveAsync([leftover]));
        Assert.Equal([folder], _recycled);
    }

    [Fact]
    public void The_linux_trash_keeps_the_way_back()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var trash = Path.Combine(_root, "Trash");
        SystemLeftovers.MoveToTrash([Make("a b", "Editor"), Make("c", "Editor")], trash, NullAppLog.Instance);
        Assert.True(File.Exists(Path.Combine(trash, "files", "Editor", "file.txt")));
        Assert.True(File.Exists(Path.Combine(trash, "files", "Editor.2", "file.txt")));
        Assert.Contains("a%20b/Editor\n", File.ReadAllText(Path.Combine(trash, "info", "Editor.trashinfo")));
    }
}
