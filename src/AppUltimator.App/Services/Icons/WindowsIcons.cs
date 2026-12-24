using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AppUltimator.Core.Models;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Microsoft.Win32;

namespace AppUltimator.App.Services.Icons;

/// <summary>
/// Looks where Windows itself keeps a program's icon: the installed-programs list, the Windows Installer
/// cache, app packages, and Start menu shortcuts.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsIcons
{
    private const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static readonly (RegistryHive Hive, RegistryView View)[] Hives =
    [
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32),
    ];

    private static Lazy<IReadOnlyList<Installed>> Programs = new(ReadPrograms);
    private static Lazy<IReadOnlyDictionary<string, string>> Packages = new(ReadPackages);
    private static Lazy<IReadOnlyDictionary<string, string>> Shortcuts = new(ReadShortcuts);

    private sealed record Installed(string Key, string Name, string? Icon);

    /// <summary>Looks again after programs were installed.</summary>
    public static void Refresh()
    {
        Programs = new(ReadPrograms);
        Packages = new(ReadPackages);
        Shortcuts = new(ReadShortcuts);
    }

    public static Bitmap? Load(AppItem item, int size)
    {
        var id = item.Id[(item.Id.LastIndexOf('\\') + 1)..];
        if (item.Id.StartsWith(@"MSIX\", StringComparison.OrdinalIgnoreCase))
        {
            return FromPackage(id, size);
        }

        var program = Programs.Value.FirstOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? Programs.Value.FirstOrDefault(p => p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        var name = Simplify(item.Name);
        return FromLocation(program?.Icon, size)
            ?? (program is null ? null : FromLocation(InstallerIcon(program.Key), size))
            ?? (Packages.Value.TryGetValue(name, out var package) ? FromPackage(package, size) : null)
            ?? (Shortcuts.Value.TryGetValue(name, out var shortcut) ? FromShortcut(shortcut) : null);
    }

    /// <summary>"Zoom Workplace (64-bit)" and "Zoom Workplace" are the same program.</summary>
    internal static string Simplify(string name) => Noise().Replace(name, string.Empty).Trim().ToUpperInvariant();

    [GeneratedRegex(@"\s*\([^)]*\)|\s+v?\d+(\.\d+)+\b.*$|\s+for Windows$", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    /// <summary>Splits <c>"C:\path\app.exe",-101</c> into the file and the icon in it.</summary>
    internal static (string Path, int Index) ParseLocation(string location)
    {
        var text = location.Trim();
        var index = 0;
        var comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text.AsSpan(comma + 1), out var parsed))
        {
            index = parsed;
            text = text[..comma];
        }

        return (Environment.ExpandEnvironmentVariables(text.Trim().Trim('"')), index);
    }

    /// <summary>Windows Installer files products under a shuffled form of their GUID.</summary>
    internal static string? PackGuid(string key)
    {
        if (!Guid.TryParseExact(key, "B", out var guid))
        {
            return null;
        }

        var hex = guid.ToString("N").ToUpperInvariant();
        var packed = new StringBuilder(32);
        var start = 0;
        foreach (var length in (int[])[8, 4, 4, 2, 2, 2, 2, 2, 2, 2, 2])
        {
            for (var i = length - 1; i >= 0; i--)
            {
                packed.Append(hex[start + i]);
            }

            start += length;
        }

        return packed.ToString();
    }

    private static List<Installed> ReadPrograms()
    {
        var programs = new List<Installed>();
        foreach (var (hive, view) in Hives)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var key in list?.GetSubKeyNames() ?? [])
            {
                using var entry = list!.OpenSubKey(key);
                if (entry?.GetValue("DisplayName") is string name)
                {
                    programs.Add(new Installed(key, name.Trim(), entry.GetValue("DisplayIcon") as string));
                }
            }
        }

        return programs;
    }

    private static string? InstallerIcon(string key)
    {
        if (PackGuid(key) is not { } packed)
        {
            return null;
        }

        using var machine = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\Installer\Products\{packed}");
        using var user = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Installer\Products\{packed}");
        return (machine?.GetValue("ProductIcon") ?? user?.GetValue("ProductIcon")) as string;
    }

    private static Dictionary<string, string> ReadPackages()
    {
        var packages = new Dictionary<string, string>();
        using var list = Registry.CurrentUser.OpenSubKey(PackagesKey);
        foreach (var fullName in list?.GetSubKeyNames() ?? [])
        {
            using var entry = list!.OpenSubKey(fullName);
            if (entry?.GetValue("DisplayName") is string raw && Resolve(raw) is { Length: > 0 } name)
            {
                packages.TryAdd(Simplify(name), fullName);
            }
        }

        return packages;
    }

    private static Dictionary<string, string> ReadShortcuts()
    {
        var shortcuts = new Dictionary<string, string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in (Environment.SpecialFolder[])[Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms])
        {
            var path = Environment.GetFolderPath(folder);
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*.lnk", options))
                {
                    shortcuts.TryAdd(Simplify(Path.GetFileNameWithoutExtension(file)), file);
                }
            }
        }

        return shortcuts;
    }

    /// <summary>Package names are often references such as <c>@{Package?ms-resource://...}</c>.</summary>
    private static string? Resolve(string text)
    {
        if (!text.StartsWith('@'))
        {
            return text;
        }

        var buffer = new char[512];
        return SHLoadIndirectString(text, buffer, buffer.Length, 0) == 0 ? new string(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0'))) : null;
    }

    private static Bitmap? FromPackage(string fullName, int size)
    {
        using var entry = Registry.CurrentUser.OpenSubKey($@"{PackagesKey}\{fullName}");
        if (entry?.GetValue("PackageRootFolder") is not string root || !File.Exists(Path.Combine(root, "AppxManifest.xml")))
        {
            return null;
        }

        var manifest = XDocument.Load(Path.Combine(root, "AppxManifest.xml"));
        var logo = manifest.Descendants().Attributes("Square44x44Logo").FirstOrDefault()?.Value
            ?? manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
        return logo is not null && FindAsset(root, logo, size) is { } file ? ProgramIcons.Decode(file, size) : null;
    }

    /// <summary>
    /// The manifest names "Logo.png" while the folder holds "Logo.targetsize-48.png" and friends.
    /// Takes the smallest one that is big enough, and never the single-colour high-contrast ones.
    /// </summary>
    internal static string? FindAsset(string root, string logo, int size)
    {
        var full = Path.GetFullPath(Path.Combine(root, logo));
        var folder = Path.GetDirectoryName(full)!;
        if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(folder))
        {
            return null;
        }

        return Directory.EnumerateFiles(folder, $"{Path.GetFileNameWithoutExtension(full)}*{Path.GetExtension(full)}")
            .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Width: AssetWidth(Path.GetFileName(f)), Plain: !f.Contains("altform", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(a => a.Width >= size)
            .ThenBy(a => a.Width >= size ? a.Width : -a.Width)
            .ThenByDescending(a => a.Plain)
            .Select(a => a.File)
            .FirstOrDefault();
    }

    private static int AssetWidth(string file) =>
        AssetSize().Match(file) is { Success: true } m
            ? m.Groups[1].Success ? int.Parse(m.Groups[1].ValueSpan) : 44 * int.Parse(m.Groups[2].ValueSpan) / 100
            : 44;

    [GeneratedRegex(@"targetsize-(\d{1,4})|scale-(\d{1,4})", RegexOptions.IgnoreCase)]
    private static partial Regex AssetSize();

    private static Bitmap? FromLocation(string? location, int size)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        // Only files on this computer: an entry that points at a server would stall, and tell it we looked.
        var (path, index) = ParseLocation(location);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            return null;
        }

        var handles = new nint[1];
        return PrivateExtractIcons(path, index, size, size, handles, null, 1, 0) is > 0 and < uint.MaxValue && handles[0] != 0
            ? Take(handles[0])
            : null;
    }

    private static Bitmap? FromShortcut(string file)
    {
        var info = default(ShFileInfo);
        const uint IconFlag = 0x100;
        return SHGetFileInfo(file, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), IconFlag) != 0 && info.Icon != 0 ? Take(info.Icon) : null;
    }

    /// <summary>Copies an icon handle into a bitmap and frees the handle.</summary>
    private static Bitmap? Take(nint icon)
    {
        var info = default(IconInfo);
        var screen = GetDC(0);
        try
        {
            if (!GetIconInfo(icon, out info) || info.Color == 0 || GetObject(info.Color, Marshal.SizeOf<GdiBitmap>(), out var shape) == 0)
            {
                return null;
            }

            var (width, height) = (shape.Width, shape.Height);
            var pixels = Read(screen, info.Color, width, height);
            if (pixels is null)
            {
                return null;
            }

            // Old icons have no alpha channel and say what is see-through in a separate mask.
            if (Enumerable.Range(0, width * height).All(i => pixels[(i * 4) + 3] == 0))
            {
                var mask = Read(screen, info.Mask, width, height);
                for (var i = 0; i < width * height; i++)
                {
                    pixels[(i * 4) + 3] = mask is not null && mask[i * 4] != 0 ? (byte)0 : (byte)255;
                }
            }

            var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, pinned.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(96, 96), width * 4);
            }
            finally
            {
                pinned.Free();
            }
        }
        finally
        {
            _ = ReleaseDC(0, screen);
            DeleteObject(info.Color);
            DeleteObject(info.Mask);
            DestroyIcon(icon);
        }
    }

    private static byte[]? Read(nint screen, nint bitmap, int width, int height)
    {
        // A negative height asks for rows from the top down.
        var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var pixels = new byte[width * height * 4];
        return GetDIBits(screen, bitmap, 0, (uint)height, pixels, ref header, 0) == height ? pixels : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public int HotspotX;
        public int HotspotY;
        public nint Mask;
        public nint Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public nint Bits;
    }

    /// <summary>BITMAPINFO: the header plus room for the colour masks GDI may write after it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
        public int Mask0;
        public int Mask1;
        public int Mask2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, [Out] nint[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] buffer, int length, nint reserved);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(nint icon, out IconInfo info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ReleaseDC(nint window, nint context);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetObject(nint handle, int size, out GdiBitmap bitmap);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetDIBits(nint context, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapHeader header, uint usage);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
