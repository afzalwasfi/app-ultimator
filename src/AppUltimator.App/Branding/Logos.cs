using Avalonia.Media;
using Avalonia.Platform;

namespace AppUltimator.App.Branding;

/// <summary>A well-known app's mark in one colour, and the brand colour it sits on.</summary>
public sealed record Logo(Geometry Mark, IBrush Ink, IBrush Tile);

/// <summary>Logos that ship with App Ultimator, so apps that aren't installed yet can be recognised without downloading anything.</summary>
internal static class Logos
{
    private static readonly Lazy<IReadOnlyDictionary<string, string[]>> Rows = new(Read);
    private static readonly Dictionary<string, Logo> Made = [];

    /// <summary>Call on the UI thread.</summary>
    public static Logo? Find(string? name)
    {
        if (name is null || !Rows.Value.TryGetValue(name, out var row))
        {
            return null;
        }

        if (!Made.TryGetValue(name, out var logo))
        {
            var tile = Color.Parse($"#{row[1]}");
            var luminance = ((0.299 * tile.R) + (0.587 * tile.G) + (0.114 * tile.B)) / 255;
            logo = new Logo(StreamGeometry.Parse(row[2]), new SolidColorBrush(luminance > 0.72 ? Color.Parse("#171B26") : Colors.White), new SolidColorBrush(tile));
            Made[name] = logo;
        }

        return logo;
    }

    private static Dictionary<string, string[]> Read()
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://AppUltimator/Assets/logos.tsv")));
        return reader.ReadToEnd().Split('\n').Where(l => l.Length > 0 && l[0] != '#').Select(l => l.TrimEnd('\r').Split('\t')).ToDictionary(c => c[0]);
    }
}
