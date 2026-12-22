using SkiaSharp;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Map;

/// <summary>
/// Renders parsed video map line features onto a SkiaSharp canvas.
/// Pre-computes screen coordinates on viewport change.
/// </summary>
public sealed class VideoMapRenderer : IDisposable
{
    private static readonly SKColor BaseMapColor = new(160, 160, 160);

    // The white CRC draws ERAM GeoMap lines in, before their BCG's brightness scales it.
    private static readonly SKColor BcgBaseColor = new(243, 243, 243);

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

    private readonly SKPaint _bcgPaint = new()
    {
        Color = BcgBaseColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    // The drawable lines of each BCG this frame, index 0 holding BCG 1; refilled every frame.
    private readonly List<VideoMapLine>[] _bcgBuckets = [.. Enumerable.Range(0, ScopeViewModel.MaxEramBcg).Select(_ => new List<VideoMapLine>())];

    // Each BCG's brightness this frame, index 0 holding BCG 1.
    private readonly int[] _bcgValues = new int[ScopeViewModel.MaxEramBcg];

    // The BCG indices this frame in draw order: by brightness ascending, ties by BCG number.
    private readonly int[] _bcgOrder = new int[ScopeViewModel.MaxEramBcg];

    // Rendered CRC-style (no AA, device-pixel width) by MapLineStyle.Apply each frame; the tuple
    // carries each paint's base width in DIPs.
    private readonly (SKPaint Paint, float BaseWidth)[] _strokePaints;

    public VideoMapRenderer()
    {
        _strokePaints = [(_mapPaintA, 1f), (_mapPaintB, 1f), (_bcgPaint, 1f)];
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
    ) => Render(canvas, vp, maps, brightnessLookup, new VideoMapDrawState(drawFilters, null));

    /// <summary>
    /// Draws <paramref name="maps"/>' lines that <paramref name="state"/>'s ERAM filters show (every line with none). With no
    /// BCG brightness each map draws in its brightness category's paint (MAP A or MAP B, by
    /// <paramref name="brightnessLookup"/>); with it every line draws in white scaled by its BCG's value, none at 0, BCG
    /// group by group from the dimmest to the brightest so brighter lines lie on top.
    /// </summary>
    /// <param name="canvas">The canvas to draw on.</param>
    /// <param name="vp">The viewport that places the lines.</param>
    /// <param name="maps">The maps to draw, in order.</param>
    /// <param name="brightnessLookup">The brightness category ("A" or "B") by map id; a map it lacks is "A".</param>
    /// <param name="state">The ERAM filters and BCG brightness the lines draw by.</param>
    public void Render(
        SKCanvas canvas,
        MapViewport vp,
        IReadOnlyList<VideoMapData> maps,
        IReadOnlyDictionary<string, string> brightnessLookup,
        VideoMapDrawState state
    )
    {
        MapLineStyle.Apply(_strokePaints, MapLineStyle.GetScale(canvas));
        ulong? drawFilters = state.Filters;
        if (state.BcgBrightness is { } bcgBrightness)
        {
            RenderByBcg(canvas, vp, maps, drawFilters, bcgBrightness);
            return;
        }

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

    // Draws every drawable line of the maps in its BCG's grey, the groups ordered by (brightness, BCG) so brighter lie on top.
    private void RenderByBcg(SKCanvas canvas, MapViewport vp, IReadOnlyList<VideoMapData> maps, ulong? drawFilters, IReadOnlyList<int> bcgBrightness)
    {
        FillBcgBuckets(maps, drawFilters);
        OrderBcgs(bcgBrightness);

        foreach (int index in _bcgOrder)
        {
            List<VideoMapLine> bucket = _bcgBuckets[index];
            int value = _bcgValues[index];
            if ((value > 0) && (bucket.Count > 0))
            {
                _bcgPaint.Color = ScopeBrightness.Apply(BcgBaseColor, value);
                foreach (VideoMapLine line in bucket)
                {
                    DrawLine(canvas, vp, line, _bcgPaint);
                }
            }

            bucket.Clear();
        }
    }

    // Puts every drawable line of the maps into its BCG's bucket, a BCG outside 1 to 40 clamped into it.
    private void FillBcgBuckets(IReadOnlyList<VideoMapData> maps, ulong? drawFilters)
    {
        foreach (List<VideoMapLine> bucket in _bcgBuckets)
        {
            bucket.Clear();
        }

        foreach (VideoMapData map in maps)
        {
            foreach (VideoMapLine line in map.Lines)
            {
                if (Draws(line, drawFilters))
                {
                    _bcgBuckets[Math.Clamp(line.Bcg, 1, ScopeViewModel.MaxEramBcg) - 1].Add(line);
                }
            }
        }
    }

    // Reads each BCG's brightness (the default where the list does not reach it) and insertion-sorts the BCG indices by
    // brightness ascending; inserting in BCG order keeps ties by BCG number.
    private void OrderBcgs(IReadOnlyList<int> bcgBrightness)
    {
        for (int i = 0; i < ScopeViewModel.MaxEramBcg; i++)
        {
            int value = (i < bcgBrightness.Count) ? bcgBrightness[i] : ScopeViewModel.DefaultEramBcgBrightness;
            _bcgValues[i] = value;
            int j = i;
            while ((j > 0) && (_bcgValues[_bcgOrder[j - 1]] > value))
            {
                _bcgOrder[j] = _bcgOrder[j - 1];
                j--;
            }

            _bcgOrder[j] = i;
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
        _bcgPaint.Dispose();
    }
}

/// <summary>What a <see cref="VideoMapRenderer"/> draws the video maps' lines by, beside their maps' brightness categories.</summary>
/// <param name="Filters">The ERAM GeoMap filters the lines are tested against; null draws every line.</param>
/// <param name="BcgBrightness">
/// The ERAM BCG brightness, index 0 holding BCG 1, that colours each line by its BCG; null draws by MAP A and MAP B.
/// </param>
public readonly record struct VideoMapDrawState(ulong? Filters, IReadOnlyList<int>? BcgBrightness);
