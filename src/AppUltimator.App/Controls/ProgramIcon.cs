using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;

namespace AppUltimator.App.Controls;

/// <summary>Whether an icon would vanish on one of the two themes.</summary>
public enum IconInk
{
    Mixed,

    /// <summary>Only near-white shapes, meant to sit on a coloured tile.</summary>
    White,

    /// <summary>Only near-black shapes.</summary>
    Black,
}

/// <summary>A program's own icon and what it needs behind it to be seen.</summary>
public sealed record ProgramIcon(Bitmap Image, IconInk Ink)
{
    public static ProgramIcon From(Bitmap image)
    {
        var (width, height) = (image.PixelSize.Width, image.PixelSize.Height);
        var pixels = new byte[width * height * 4];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            image.CopyPixels(new PixelRect(image.PixelSize), pinned.AddrOfPinnedObject(), pixels.Length, width * 4);
        }
        finally
        {
            pinned.Free();
        }

        return new ProgramIcon(image, InkOf(pixels));
    }

    /// <summary>Looks at the solid pixels of 32-bit data whose fourth byte is alpha.</summary>
    internal static IconInk InkOf(ReadOnlySpan<byte> pixels)
    {
        var (solid, white, black) = (0, 0, 0);
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 200)
            {
                continue;
            }

            solid++;
            var low = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            var high = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            white += low > 215 ? 1 : 0;
            black += high < 50 ? 1 : 0;
        }

        // A few stray edge pixels don't change what the eye sees.
        return solid == 0 ? IconInk.Mixed
            : white >= solid * 0.95 ? IconInk.White
            : black >= solid * 0.95 ? IconInk.Black
            : IconInk.Mixed;
    }
}
