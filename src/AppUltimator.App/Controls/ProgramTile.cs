using System.Globalization;
using AppUltimator.App.Branding;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AppUltimator.App.Controls;

/// <summary>
/// A program's own icon, or else its bundled logo, or else a tile with its first letter. The letter's hue comes from
/// the name, so a program keeps its colour from one scan to the next.
/// </summary>
public sealed class ProgramTile : Control
{
    private const int Hues = 6;

    public static readonly StyledProperty<string?> ProgramProperty = AvaloniaProperty.Register<ProgramTile, string?>(nameof(Program));

    public static readonly StyledProperty<ProgramIcon?> SourceProperty = AvaloniaProperty.Register<ProgramTile, ProgramIcon?>(nameof(Source));

    static ProgramTile()
    {
        AffectsRender<ProgramTile>(ProgramProperty, SourceProperty);
    }

    public ProgramTile()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public string? Program
    {
        get => GetValue(ProgramProperty);
        set => SetValue(ProgramProperty, value);
    }

    public ProgramIcon? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    internal static string Letter(string? name)
    {
        var start = (name ?? string.Empty).EnumerateRunes().FirstOrDefault(System.Text.Rune.IsLetterOrDigit);
        return start.Value == 0 ? "?" : start.ToString().ToUpper(CultureInfo.CurrentCulture);
    }

    /// <summary>Stable across runs, unlike <see cref="string.GetHashCode()"/>.</summary>
    internal static int Hue(string? name) => (int)((name ?? string.Empty).Aggregate(17u, (h, c) => unchecked((h * 31) + c)) % Hues) + 1;

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var b) && b is IBrush brush ? brush : Brushes.Gray;
        if (Source is { } icon)
        {
            if (icon.Ink != IconInk.Mixed)
            {
                context.DrawRectangle(Brush(icon.Ink == IconInk.White ? "WhiteIconPlateBrush" : "BlackIconPlateBrush"), null, new RoundedRect(box, box.Width / 4));
                box = box.Deflate(box.Width / 8);
            }

            context.DrawImage(icon.Image, box);
            return;
        }

        if (Logos.Find(Program) is { } logo)
        {
            context.DrawRectangle(logo.Tile, null, new RoundedRect(box, box.Width / 4));
            var side = box.Width * 0.58;
            using (context.PushTransform(Matrix.CreateScale(side / 24, side / 24) * Matrix.CreateTranslation((box.Width - side) / 2, (box.Height - side) / 2)))
            {
                context.DrawGeometry(logo.Ink, null, logo.Mark);
            }

            return;
        }

        var hue = Hue(Program);
        context.DrawRectangle(Brush($"Tile{hue}Brush"), null, new RoundedRect(box, box.Width / 4));

        var family = this.TryFindResource("PlexSans", out var f) && f is FontFamily plex ? plex : FontFamily.Default;
        var text = new FormattedText(Letter(Program), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyle.Normal, FontWeight.SemiBold), box.Height / 2, Brush($"Tile{hue}InkBrush"));
        context.DrawText(text, new Point((box.Width - text.Width) / 2, (box.Height - text.Height) / 2));
    }
}
