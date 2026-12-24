using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace AppUltimator.App.Branding;

/// <summary>
/// The App Ultimator mark: on a cobalt tile, a white app tile rises out from behind the outline of its old
/// version, with an upward arrow cut into it. Drawn from a few shapes on a 256 grid; every edge is
/// snapped to whole pixels below 128 px so small sizes stay crisp.
/// </summary>
public static class IconArt
{
    private static readonly Color TileTop = Color.Parse("#2F66DB");
    private static readonly Color TileBottom = Color.Parse("#17409C");
    private static readonly Color Paper = Color.Parse("#F7F8FB");
    private static readonly Color Ink = Color.Parse("#1F4FB8");
    private const double OldTileOpacity = 0.42;

    private static readonly Rect Tile = new(8, 8, 240, 240);
    private const double TileRadius = 56;
    private static readonly Rect OldApp = new(48, 92, 116, 116);
    private static readonly Rect NewApp = new(80, 48, 128, 128);
    private const double AppRadius = 28;

    // The arrow inside the new tile: a stem and a head.
    private static readonly Point ArrowTop = new(144, 78);
    private const double ArrowBottom = 146;
    private const double ArrowReach = 28;
    private const double ArrowStroke = 18;

    /// <summary>Draws the icon filling a size x size square at the origin.</summary>
    public static void Draw(DrawingContext context, int size)
    {
        var k = size / 256.0;
        var snap = size < 128;
        double S(double v) => snap ? Math.Round(v * k, MidpointRounding.AwayFromZero) : v * k;
        Rect Fit(Rect r) => new(new Point(S(r.Left), S(r.Top)), new Point(S(r.Right), S(r.Bottom)));

        var tile = size < 32 ? new Rect(0, 0, size, size) : Fit(Tile);
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(TileTop, 0), new GradientStop(TileBottom, 1) },
        };
        context.DrawRectangle(fill, null, tile, TileRadius * k, TileRadius * k);

        var newApp = Fit(NewApp);
        var gap = Math.Max(1, S(10));
        // The old version shows only outside a gap around the new one.
        var old = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(Fit(OldApp), AppRadius * k, AppRadius * k),
            new RectangleGeometry(newApp.Inflate(gap), (AppRadius * k) + gap, (AppRadius * k) + gap));
        context.DrawGeometry(new SolidColorBrush(Paper, OldTileOpacity), null, old);
        context.DrawRectangle(new SolidColorBrush(Paper), null, newApp, AppRadius * k, AppRadius * k);

        // Half-pixel centring keeps an odd stroke on the grid at small sizes.
        var stroke = snap ? Math.Max(size < 24 ? 1.6 : 2, Math.Round(ArrowStroke * k)) : ArrowStroke * k;
        var x = newApp.Center.X;
        var top = ArrowTop.Y * k;
        var reach = ArrowReach * k;
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(new Point(x, ArrowBottom * k), false);
            g.LineTo(new Point(x, top));
            g.EndFigure(false);
            g.BeginFigure(new Point(x - reach, top + reach), false);
            g.LineTo(new Point(x, top));
            g.LineTo(new Point(x + reach, top + reach));
            g.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(new SolidColorBrush(Ink), stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), arrow);
    }

    /// <summary>The same shapes as SVG.</summary>
    public static string ToSvg()
    {
        static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        static string Box(Rect r, double radius) =>
            $"x=\"{N(r.X)}\" y=\"{N(r.Y)}\" width=\"{N(r.Width)}\" height=\"{N(r.Height)}\" rx=\"{N(radius)}\"";
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
              <title>App Ultimator</title>
              <defs>
                <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0" stop-color="{Hex(TileTop)}"/>
                  <stop offset="1" stop-color="{Hex(TileBottom)}"/>
                </linearGradient>
                <mask id="gap">
                  <rect width="256" height="256" fill="#fff"/>
                  <rect {Box(NewApp.Inflate(10), AppRadius + 10)} fill="#000"/>
                </mask>
              </defs>
              <rect {Box(Tile, TileRadius)} fill="url(#tile)"/>
              <rect {Box(OldApp, AppRadius)} fill="{Hex(Paper)}" fill-opacity="{N(OldTileOpacity)}" mask="url(#gap)"/>
              <rect {Box(NewApp, AppRadius)} fill="{Hex(Paper)}"/>
              <path d="M{N(ArrowTop.X)},{N(ArrowBottom)} V{N(ArrowTop.Y)} M{N(ArrowTop.X - ArrowReach)},{N(ArrowTop.Y + ArrowReach)} L{N(ArrowTop.X)},{N(ArrowTop.Y)} L{N(ArrowTop.X + ArrowReach)},{N(ArrowTop.Y + ArrowReach)}" fill="none" stroke="{Hex(Ink)}" stroke-width="{N(ArrowStroke)}" stroke-linecap="round" stroke-linejoin="round"/>
            </svg>

            """;
    }
}
