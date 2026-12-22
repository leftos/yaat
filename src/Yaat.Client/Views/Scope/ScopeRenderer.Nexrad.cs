using SkiaSharp;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The ERAM look's NEXRAD layer, as CRC's ViewNexrad draws it just above the background and under the video maps: level 1 draws
/// the extreme cells solid cyan, 2 adds the heavy cells as a 4 px cyan and black checker anchored to the screen, 3 adds the
/// moderate cells solid blue. The picture is placed by its box through the viewport and sampled nearest, so each cell keeps
/// its lat/lon in a rotated or zoomed view.
/// </summary>
public sealed partial class ScopeRenderer
{
    private const int NexradCheckerPx = 4;

    // CRC's NEXRAD cyan (0,188,174) and blue (0,0,188) at the NEXRAD BCG's default 50: CRC multiplies them by the BCG over 100.
    private static readonly SKColor NexradHighColor = new(0, 94, 87);
    private static readonly SKColor NexradLowColor = new(0, 0, 94);

    private static readonly SKSamplingOptions NexradSampling = new(SKFilterMode.Nearest);

    // Black on every other 4 px square, transparent between, repeating from the canvas origin.
    private static readonly SKShader NexradChecker = BuildNexradChecker();

    // The masks' paint, its colour set per draw: an Alpha8 image draws in the paint's colour where its alpha is set.
    private readonly SKPaint _nexradMaskPaint = new();

    // Paints the checker's black squares over the heavy cells already drawn on the layer, and nowhere else.
    private readonly SKPaint _nexradCheckerPaint = new() { Shader = NexradChecker, BlendMode = SKBlendMode.SrcATop };

    /// <summary>Draws the room's NEXRAD picture at the frame's NEXRAD levels, under the ERAM profile only.</summary>
    private void DrawNexrad(SKCanvas canvas, MapViewport vp, ScopeRenderSnapshot snapshot)
    {
        if ((_eram is not { } eram) || (snapshot.Nexrad is not { } picture) || (snapshot.NexradLevels <= 0))
        {
            return;
        }

        int bcg = eram[EramBcg.Nexrad];
        SKColor high = EramBrightness.Scale(NexradHighColor, EramBcg.Nexrad, bcg);
        SKMatrix matrix = NexradMatrix(vp, picture);
        DrawNexradMask(canvas, matrix, picture.Extreme, high);
        if (snapshot.NexradLevels >= 2)
        {
            DrawNexradChecker(canvas, matrix, picture.Heavy, high);
        }

        if (snapshot.NexradLevels >= 3)
        {
            DrawNexradMask(canvas, matrix, picture.Moderate, EramBrightness.Scale(NexradLowColor, EramBcg.Nexrad, bcg));
        }
    }

    // Maps the picture's pixels to the screen: its north-west, north-east and south-west corners through the viewport.
    private static SKMatrix NexradMatrix(MapViewport vp, NexradPicture picture)
    {
        NexradBounds box = picture.Bounds;
        (float nwX, float nwY) = vp.LatLonToScreen(box.North, box.West);
        (float neX, float neY) = vp.LatLonToScreen(box.North, box.East);
        (float swX, float swY) = vp.LatLonToScreen(box.South, box.West);
        float w = picture.Width;
        float h = picture.Height;
        return new SKMatrix((neX - nwX) / w, (swX - nwX) / h, nwX, (neY - nwY) / w, (swY - nwY) / h, nwY, 0, 0, 1);
    }

    private void DrawNexradMask(SKCanvas canvas, SKMatrix matrix, SKImage? mask, SKColor color)
    {
        if (mask is null)
        {
            return;
        }

        _nexradMaskPaint.Color = color;
        canvas.Save();
        canvas.Concat(in matrix);
        canvas.DrawImage(mask, 0, 0, NexradSampling, _nexradMaskPaint);
        canvas.Restore();
    }

    // The heavy cells in cyan on a layer, then the checker's black squares over them only.
    private void DrawNexradChecker(SKCanvas canvas, SKMatrix matrix, SKImage? mask, SKColor color)
    {
        if (mask is null)
        {
            return;
        }

        SKRect bounds = matrix.MapRect(SKRect.Create(mask.Width, mask.Height));
        canvas.SaveLayer(bounds, null);
        DrawNexradMask(canvas, matrix, mask, color);
        canvas.DrawRect(bounds, _nexradCheckerPaint);
        canvas.Restore();
    }

    private static SKShader BuildNexradChecker()
    {
        const int size = NexradCheckerPx * 2;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if ((((x / NexradCheckerPx) + (y / NexradCheckerPx)) % 2) == 1)
                {
                    pixels[(((y * size) + x) * 4) + 3] = 255;
                }
            }
        }

        using var tile = SKImage.FromPixelCopy(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels, size * 4);
        return tile.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
    }
}
