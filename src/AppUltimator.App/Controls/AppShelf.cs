using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace AppUltimator.App.Controls;

/// <summary>
/// One small tile per program, standing on a shelf. A program with an update sticks up out of the row,
/// and drops into line when it has been updated. While scanning, a light travels along blank tiles.
/// </summary>
public sealed class AppShelf : Control
{
    private const double TileSize = 14;
    private const double Pitch = 18;
    private const double Lift = 7;
    private const double Radius = 4;
    private const int BlankTiles = 24;
    private static readonly TimeSpan MoveTime = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan SweepTime = TimeSpan.FromSeconds(1.6);

    public static readonly StyledProperty<IReadOnlyList<StatusTone>?> TilesProperty =
        AvaloniaProperty.Register<AppShelf, IReadOnlyList<StatusTone>?>(nameof(Tiles));

    public static readonly StyledProperty<bool> IsSweepingProperty = AvaloniaProperty.Register<AppShelf, bool>(nameof(IsSweeping));

    public static readonly StyledProperty<bool> ReduceMotionProperty = AvaloniaProperty.Register<AppShelf, bool>(nameof(ReduceMotion));

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private double[] _from = [];

    static AppShelf()
    {
        AffectsRender<AppShelf>(TilesProperty, IsSweepingProperty, ReduceMotionProperty);
        AffectsMeasure<AppShelf>(TilesProperty);
    }

    public AppShelf()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Stop();
    }

    public IReadOnlyList<StatusTone>? Tiles
    {
        get => GetValue(TilesProperty);
        set => SetValue(TilesProperty, value);
    }

    public bool IsSweeping
    {
        get => GetValue(IsSweepingProperty);
        set => SetValue(IsSweepingProperty, value);
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    /// <summary>
    /// At most <paramref name="room"/> tiles, keeping the proportions and at least one of every status, so
    /// one outdated program among hundreds still shows.
    /// </summary>
    internal static IReadOnlyList<StatusTone> Fold(IReadOnlyList<StatusTone> tiles, int room)
    {
        if (tiles.Count <= room || room <= 0)
        {
            return tiles;
        }

        var groups = tiles.GroupBy(t => t).Select(g => (Tone: g.Key, Count: Math.Max(1, (int)Math.Floor(g.Count() * (double)room / tiles.Count)))).ToList();
        return [.. groups.SelectMany(g => Enumerable.Repeat(g.Tone, g.Count))];
    }

    private static double LiftOf(StatusTone tone) => tone is StatusTone.Update or StatusTone.Working or StatusTone.Failed ? Lift : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Tiles?.Count ?? BlankTiles;
        var width = Math.Min((count * Pitch) - (Pitch - TileSize), double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width);
        return new Size(Math.Max(TileSize, width), Lift + TileSize + 5);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TilesProperty)
        {
            _from = [.. (change.OldValue as IReadOnlyList<StatusTone> ?? []).Select(LiftOf)];
            Restart();
        }
        else if (change.Property == IsSweepingProperty || change.Property == ReduceMotionProperty)
        {
            Restart();
        }
        else if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            InvalidateVisual();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    private void Restart()
    {
        _clock.Restart();
        if (ReduceMotion)
        {
            _timer.Stop();
        }
        else
        {
            _timer.Start();
        }

        InvalidateVisual();
    }

    private void Tick()
    {
        if (!IsSweeping && _clock.Elapsed > MoveTime)
        {
            _timer.Stop();
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var b) && b is IBrush brush ? brush : Brushes.Gray;
        var room = (int)Math.Floor((Bounds.Width + Pitch - TileSize + 0.5) / Pitch);
        var floor = Lift + TileSize;
        var blank = Brush("BlankTileBrush");

        if (Tiles is not { } all)
        {
            var count = Math.Min(BlankTiles, room);
            var head = _clock.Elapsed / SweepTime % 1 * (count + 6);
            for (var i = 0; i < count; i++)
            {
                var box = new RoundedRect(new Rect(i * Pitch, Lift, TileSize, TileSize), Radius);
                context.DrawRectangle(blank, null, box);
                var glow = IsSweeping && !ReduceMotion ? Math.Clamp(1 - (Math.Abs(head - 3 - i) / 3), 0, 1) : 0;
                if (glow > 0)
                {
                    using (context.PushOpacity(glow))
                    {
                        context.DrawRectangle(Brush("AccentBrush"), null, box);
                    }
                }
            }
        }
        else
        {
            var tiles = Fold(all, room);
            var t = ReduceMotion ? 1 : Math.Clamp(_clock.Elapsed / MoveTime, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 4);
            for (var i = 0; i < tiles.Count; i++)
            {
                var target = LiftOf(tiles[i]);
                var start = tiles.Count == all.Count && i < _from.Length ? _from[i] : 0;
                var lift = start + ((target - start) * eased);
                var box = new Rect(i * Pitch, Lift - lift, TileSize, TileSize);
                var brush = tiles[i] switch
                {
                    StatusTone.UpToDate or StatusTone.Updated => Brush("AccentBrush"),
                    StatusTone.Update or StatusTone.Working or StatusTone.Restart => Brush("UpdateFillBrush"),
                    StatusTone.Failed => Brush("FailedBrush"),
                    _ => blank,
                };
                context.DrawRectangle(brush, null, new RoundedRect(box, Radius));
            }
        }

        context.FillRectangle(Brush("LineBrush"), new Rect(0, floor + 3, Bounds.Width, 1));
    }
}
