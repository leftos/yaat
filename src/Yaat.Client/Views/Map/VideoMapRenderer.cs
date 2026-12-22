using SkiaSharp;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Map;

/// <summary>
/// Renders parsed video map line features onto a SkiaSharp canvas.
/// Pre-computes screen coordinates on viewport change.
/// </summary>
public sealed class VideoMapRenderer : IDisposable
{
    private static readonly SKColor BaseMapColor = new(160, 160, 160);

    private readonly SKPaint _mapPaintA = new()
    {
        Color = BaseMapColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _mapPaintB = new()
    {
        Color = BaseMapColor.WithAlpha(128),
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    // Rendered CRC-style (no AA, device-pixel width) by MapLineStyle.Apply each frame; the tuple
    // carries each paint's base width in DIPs.
    private readonly (SKPaint Paint, float BaseWidth)[] _strokePaints;

    public VideoMapRenderer()
    {
        _strokePaints = [(_mapPaintA, 1f), (_mapPaintB, 1f)];
    }

    public float BrightnessA { get; set; } = 1.0f;
    public float BrightnessB { get; set; } = 0.6f;

    /// <summary>
    /// Draws <paramref name="maps"/>' lines, each map in its brightness category's paint. With <paramref name="drawFilters"/>
    /// null every line draws; otherwise only the lines <see cref="VideoMapLine.IsShownBy"/> those ERAM filters.
    /// </summary>
    public void Render(
        SKCanvas canvas,
        MapViewport vp,
        IReadOnlyList<VideoMapData> maps,
        IReadOnlyDictionary<string, string> brightnessLookup,
        ulong? drawFilters
    )
    {
        MapLineStyle.Apply(_strokePaints, MapLineStyle.GetScale(canvas));

        foreach (VideoMapData map in maps)
        {
            string category = brightnessLookup.GetValueOrDefault(map.MapId, "A");
            SKPaint paint = category == "B" ? _mapPaintB : _mapPaintA;

            float brightness = category == "B" ? BrightnessB : BrightnessA;
            paint.Color = BaseMapColor.WithAlpha((byte)(brightness * 255));

            foreach (VideoMapLine line in map.Lines)
            {
                if (Draws(line, drawFilters))
                {
                    DrawLine(canvas, vp, line, paint);
                }
            }
        }
    }

    // Whether the line has a segment to draw and, with ERAM filters given, is shown by them.
    private static bool Draws(VideoMapLine line, ulong? drawFilters) =>
        (line.Points.Count >= 2) && ((drawFilters is not { } active) || line.IsShownBy(active));

    private static void DrawLine(SKCanvas canvas, MapViewport vp, VideoMapLine line, SKPaint paint)
    {
        using var path = new SKPath();
        (float sx, float sy) = vp.LatLonToScreen(line.Points[0].Lat, line.Points[0].Lon);
        path.MoveTo(sx, sy);

        for (int i = 1; i < line.Points.Count; i++)
        {
            (sx, sy) = vp.LatLonToScreen(line.Points[i].Lat, line.Points[i].Lon);
            path.LineTo(sx, sy);
        }

        canvas.DrawPath(path, paint);
    }

    public void Dispose()
    {
        _mapPaintA.Dispose();
        _mapPaintB.Dispose();
    }
}
