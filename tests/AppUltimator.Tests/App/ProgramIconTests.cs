using System.Runtime.Versioning;
using AppUltimator.App.Controls;
using AppUltimator.App.Services.Icons;

namespace AppUltimator.Tests.App;

// Only the text and file rules are tested here, and those run on any system.
[SupportedOSPlatform("windows")]
public sealed class ProgramIconTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Touch(params string[] parts)
    {
        var file = Path.Combine([_folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Empty);
        return file;
    }

    [Theory]
    [InlineData(@"C:\a\app.exe", @"C:\a\app.exe", 0)]
    [InlineData(@"""C:\a, b\app.exe"",-101", @"C:\a, b\app.exe", -101)]
    [InlineData(@"C:\a, b\app.exe", @"C:\a, b\app.exe", 0)]
    public void Icon_locations_split_into_file_and_index(string text, string path, int index) =>
        Assert.Equal((path, index), WindowsIcons.ParseLocation(text));

    [Theory]
    [InlineData("Zoom Workplace (64-bit)", "Zoom Workplace")]
    [InlineData("Inno Setup version", "Inno Setup version 6.7.4")]
    [InlineData("Outlook", "Outlook for Windows")]
    public void Names_match_without_their_version_and_bitness(string a, string b) =>
        Assert.Equal(WindowsIcons.Simplify(a), WindowsIcons.Simplify(b));

    [Fact]
    public void Installer_guids_are_packed_the_way_windows_does()
    {
        Assert.Equal("67452301AB89CDEF0123456789ABCDEF", WindowsIcons.PackGuid("{10325476-98BA-FEDC-1032-547698BADCFE}"));
        Assert.Null(WindowsIcons.PackGuid("7-Zip"));
    }

    [Fact]
    public void Package_logos_use_the_smallest_file_that_is_big_enough()
    {
        foreach (var name in new[] { "Logo.targetsize-16.png", "Logo.targetsize-48.png", "Logo.targetsize-48_altform-unplated.png", "Logo.targetsize-256.png", "Logo.targetsize-32_contrast-white.png" })
        {
            Touch("Assets", name);
        }

        Assert.Equal("Logo.targetsize-48.png", Path.GetFileName(WindowsIcons.FindAsset(_folder, Path.Combine("Assets", "Logo.png"), 32)));
        Assert.Null(WindowsIcons.FindAsset(_folder, Path.Combine("..", "Logo.png"), 32));
    }

    [Fact]
    public void Linux_icons_come_from_the_menu_entry_then_the_id()
    {
        File.WriteAllText(Touch("usr", "share", "applications", "gimp.desktop"), "[Desktop Entry]\nName=GIMP\nIcon=gimp-3\n[Desktop Action x]\nIcon=other\n");
        var gimp = Touch("usr", "share", "icons", "hicolor", "48x48", "apps", "gimp-3.png");
        var flatpak = Touch("var", "lib", "flatpak", "exports", "share", "icons", "hicolor", "128x128", "apps", "org.x.App.png");
        var icons = new LinuxIcons(_folder);

        Assert.Equal(Path.GetFullPath(gimp), Path.GetFullPath(icons.Find(StubSource.App("gimp") with { Name = "GIMP" })!));
        Assert.Equal(Path.GetFullPath(flatpak), Path.GetFullPath(icons.Find(StubSource.App("system/org.x.App"))!));
        Assert.Null(icons.Find(StubSource.App("unknown")));
    }

    [Fact]
    public void Icons_of_one_colour_are_noticed()
    {
        byte[] clear = [0, 0, 0, 0], white = [255, 255, 255, 255], black = [10, 10, 10, 255], blue = [200, 80, 30, 255];
        Assert.Equal(IconInk.White, ProgramIcon.InkOf([.. clear, .. white]));
        Assert.Equal(IconInk.Black, ProgramIcon.InkOf([.. clear, .. black]));
        Assert.Equal(IconInk.Mixed, ProgramIcon.InkOf([.. white, .. blue]));
        Assert.Equal(IconInk.Mixed, ProgramIcon.InkOf(clear));
    }

    [Theory]
    [InlineData("7-Zip", "7")]
    [InlineData("  (éclair)", "É")]
    [InlineData("", "?")]
    public void Letter_tiles_use_the_first_letter_or_digit(string name, string letter) =>
        Assert.Equal(letter, ProgramTile.Letter(name));
}
