using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// CRC's ERAM cursor (<c>Eram1.cur</c> to <c>Eram5.cur</c>), drawn in code: a white square outline with a short white tick out
/// of each side's middle, every white pixel edged in black, its hotspot the centre. CURSOR SIZE picks one of five sizes, the
/// images 17, 21, 25, 29 and 33 px square. CURSOR brightness does not tint it, as CRC loads its files as they are.
/// </summary>
internal static class EramCursor
{
    /// <summary>The smallest CURSOR SIZE, CRC's default.</summary>
    internal const int MinSize = 1;

    /// <summary>The largest CURSOR SIZE.</summary>
    internal const int MaxSize = 5;

    /// <summary>CRC's default CURSOR SIZE (<c>EramDisplaySettings.CursorSize</c>).</summary>
    internal const int DefaultSize = MinSize;

    // How long each side's tick runs out from the square, in pixels.
    private const int TickLength = 3;

    private static readonly Dictionary<int, Cursor> Cursors = [];

    /// <summary>The image's side in pixels at <paramref name="size"/> (1 to 5): 17 growing by 4 a step.</summary>
    internal static int SideOf(int size) => 13 + (4 * size);

    /// <summary>
    /// Which pixels of the cursor at <paramref name="size"/> are white (1), black (2) or clear (0), by row then column: the
    /// square from <c>3 + size</c> to its mirror, the ticks running out from each side's middle, and a black pixel beside
    /// every white one that touches a clear one.
    /// </summary>
    internal static byte[,] PixelsOf(int size)
    {
        int side = SideOf(size);
        int lo = 3 + size;
        int hi = side - 1 - lo;
        int mid = side / 2;
        byte[,] pixels = new byte[side, side];
        for (int i = lo; i <= hi; i++)
        {
            pixels[lo, i] = pixels[hi, i] = pixels[i, lo] = pixels[i, hi] = 1;
        }

        for (int t = 1; t <= TickLength; t++)
        {
            pixels[mid, lo - t] = pixels[mid, hi + t] = pixels[lo - t, mid] = pixels[hi + t, mid] = 1;
        }

        Edge(pixels, side);
        return pixels;
    }

    /// <summary>The Avalonia cursor at <paramref name="size"/>, clamped to 1 to 5, built once per size.</summary>
    internal static Cursor Of(int size)
    {
        int clamped = Math.Clamp(size, MinSize, MaxSize);
        if (!Cursors.TryGetValue(clamped, out Cursor? cursor))
        {
            cursor = Build(clamped);
            Cursors[clamped] = cursor;
        }

        return cursor;
    }

    private static Cursor Build(int size)
    {
        byte[,] pixels = PixelsOf(size);
        int side = SideOf(size);
        using SKBitmap bitmap = new(side, side, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                bitmap.SetPixel(x, y, ColorOf(pixels[y, x]));
            }
        }

        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using MemoryStream stream = new(png.ToArray());
        return new Cursor(new Bitmap(stream), new PixelPoint(side / 2, side / 2));
    }

    private static SKColor ColorOf(byte pixel) =>
        pixel switch
        {
            1 => SKColors.White,
            2 => SKColors.Black,
            _ => SKColors.Transparent,
        };

    // Marks black every clear pixel beside a white one, so the white reads on any background.
    private static void Edge(byte[,] pixels, int side)
    {
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                if ((pixels[y, x] == 0) && TouchesWhite(pixels, side, x, y))
                {
                    pixels[y, x] = 2;
                }
            }
        }
    }

    private static bool TouchesWhite(byte[,] pixels, int side, int x, int y)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx;
                int ny = y + dy;
                if ((nx >= 0) && (ny >= 0) && (nx < side) && (ny < side) && (pixels[ny, nx] == 1))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
