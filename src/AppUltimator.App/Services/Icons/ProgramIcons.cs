using System.Collections.Concurrent;
using AppUltimator.App.Controls;
using AppUltimator.Core.Models;
using Avalonia.Media.Imaging;

namespace AppUltimator.App.Services.Icons;

/// <summary>
/// Finds the icon an installed program already has on this computer. Nothing is downloaded, and a program
/// without one gets a letter tile instead. Icons are kept for the life of the window.
/// </summary>
internal sealed class ProgramIcons(IAppLog log, Func<int> pixelSize)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<ProgramIcon?>>> _icons = new(StringComparer.OrdinalIgnoreCase);
    private Lazy<LinuxIcons> _linux = new(() => new LinuxIcons("/"));

    public Task<ProgramIcon?> LoadAsync(AppItem item)
    {
        var size = pixelSize();
        return _icons.GetOrAdd($"{item.Key}|{item.InstalledVersion}|{size}", _ => new Lazy<Task<ProgramIcon?>>(() => Task.Run(() => Load(item, size)))).Value;
    }

    /// <summary>Forgets where icons are, for programs that were just installed.</summary>
    public void Refresh()
    {
        _icons.Clear();
        _linux = new(() => new LinuxIcons("/"));
        if (OperatingSystem.IsWindows())
        {
            WindowsIcons.Refresh();
        }
    }

    private ProgramIcon? Load(AppItem item, int size)
    {
        try
        {
            var image = OperatingSystem.IsWindows() ? WindowsIcons.Load(item, size)
                : item.Kind == AppKind.App && _linux.Value.Find(item) is { } file ? Decode(file, size)
                : null;
            return image is null ? null : ProgramIcon.From(image);
        }
        catch (Exception ex)
        {
            // An icon is decoration: whatever is wrong with someone's image file, the row still works.
            log.Warn($"No icon for {item.Key}: {ex.Message}");
            return null;
        }
    }

    internal static Bitmap Decode(string file, int size)
    {
        using var stream = File.OpenRead(file);
        return Bitmap.DecodeToWidth(stream, size, BitmapInterpolationMode.HighQuality);
    }
}
