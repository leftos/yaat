using SkiaSharp;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// Draws the map tools on the Scope: under the tracks the range ring, gray at the RINGS brightness group, the FIX overlay's
/// crosses at the MAP B brightness (teal for the selected aircraft's programmed fixes, labelled with the hovered one), and the
/// pinned markers as CRC draws its .FF markers (<see cref="DrawMarkers"/>); and over every other layer the weather lines under the
/// clock line, STARS green mono 14 at the bottom left growing upward, and the Ctrl-hover label on a dark rounded box beside the pointer: the MVA
/// readout, a rule and one row per sector slice, the row holding the hovered aircraft's altitude filled white with black text.
/// </summary>
internal sealed class ScopeMapToolsRenderer : IDisposable
{
    /// <summary>How far the weather lines sit from the canvas's left edge, and from its bottom on a STARS profile, in pixels.</summary>
    internal const float WeatherMargin = 10f;

    /// <summary>The distance between two weather lines' baselines, in pixels.</summary>
    internal const float WeatherLineHeight = 18f;

    /// <summary>The room under the lowest weather line's baseline for its descenders, in pixels.</summary>
    internal const float WeatherDescent = 4f;

    // The closest two range-ring circles may sit, in pixels: a finer step at a long range would draw hundreds of full-screen
    // circles every frame.
    private const float MinRingStepPx = 4f;

    private const float WeatherFontSize = 14f;

    private const float LabelFontSize = 13f;
    private const float LabelLineHeight = 16f;
    private const float LabelRuleGap = 6f;
    private const float PadX = 5f;
    private const float PadY = 3f;
    private const float Gap = 14f;
    private const float CornerRadius = 3f;

    // How far outside the viewport a fix or a marker may sit and still be drawn, so a label reaching into the view shows.
    private const float CullMargin = 50f;

    private const float FixCrossSize = 4f;
    private const float ProgrammedFixCrossSize = 6f;
    private const float FixLabelOffset = 6f;
    private const float LabelRise = 2f;
    private const float FixFontSize = 14f;

    // A marker's label: its line box's top-left sits 7 device pixels right of the point and 4 above it (CRC's EramText size 0,
    // line height 8), so the 8-pixel caps' baseline is 4 below it; the glyphs sit CRC's 8 pixels apart.
    private const int MarkerLabelDx = 7;
    private const int MarkerLabelBaselineDy = 4;
    private const float MarkerLabelPitch = 8f;

    // CRC's EramGeomapSymbols cell is 13 x 15 device pixels with the point at column 6, row 7.
    private const int GlyphCenterColumn = 6;
    private const int GlyphCenterRow = 7;

    private static readonly SKColor RangeRingColor = new(100, 100, 100);

    private static readonly SKColor FixColor = new(100, 100, 100);

    private static readonly SKColor ProgrammedFixColor = new(0, 220, 200);

    // CRC STARS's list colour (StarsDisplay.ColorListText, System.Drawing LimeGreen) and CRC ERAM's green (EramColor.Green).
    private static readonly SKColor StarsMarkerColor = new(50, 205, 50);
    private static readonly SKColor EramMarkerColor = new(0, 243, 0);

    // CRC's EramGeomapSymbols size-1 glyphs as measured from its font, one string per row, '#' a lit device pixel.
    private static readonly MarkerRun[] AirportGlyph = Runs([
        ".............",
        ".............",
        ".............",
        ".............",
        ".............",
        "....#####....",
        "....#...#....",
        "....#...#....",
        "....#...#....",
        "....#####....",
    ]);

    private static readonly MarkerRun[] VorGlyph = Runs([
        ".............",
        ".............",
        "......#......",
        "....##.##....",
        "....#...#....",
        "...#....#....",
        "...#.....#...",
        "...#.....#...",
        "...#.....#...",
        "...#.....#...",
        "....#...#....",
        "....##.##....",
        "......#......",
    ]);

    private static readonly MarkerRun[] AirwayIntersectionGlyph = Runs([
        ".............",
        ".............",
        ".............",
        ".............",
        "......#......",
        ".....#.#.....",
        ".....#.#.....",
        "....#...#....",
        "....#...#....",
        "...#######...",
    ]);

    private static readonly MarkerRun[] NdbGlyph = Runs([
        "..........#..",
        "..........#..",
        "......#..#...",
        "....##.###...",
        "....#...#....",
        "...#...##....",
        "...#...#.#...",
        "...#..#..#...",
        "...#..#..#...",
        "...#.#...#...",
        "....#...#....",
        "....##.##....",
        "...#..#......",
        "...#.........",
        "..#..........",
    ]);

    private readonly SKPaint _fixPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1,
        IsAntialias = true,
    };

    private readonly SKPaint _programmedFixPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2,
        IsAntialias = true,
    };

    // The markers' glyph pixels: hard device-pixel squares, no smoothing.
    private readonly SKPaint _markerPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };

    private readonly SKPaint _fixLabelPaint = new() { IsAntialias = true };
    private readonly SKPaint _programmedFixLabelPaint = new() { IsAntialias = true };
    private readonly SKPaint _markerLabelPaint = new() { IsAntialias = false };
    private readonly SKFont _fixFont = PlatformHelper.MonospaceFont(FixFontSize);

    // The Terminus 12 px strike, YAAT's nearest to CRC's EramText size 0 (caps 8).
    private readonly SKFont _markerFont = ScopeTextFonts.MakeFont(ScopeTextFonts.EramStrikePx[0]);

    private readonly SKPaint _textPaint = new() { Color = SKColors.White, IsAntialias = true };
    private readonly SKPaint _highlightTextPaint = new() { Color = SKColors.Black, IsAntialias = true };
    private readonly SKPaint _backgroundPaint = new() { Color = new SKColor(0, 0, 0, 200), IsAntialias = true };
    private readonly SKPaint _rulePaint = new()
    {
        Color = new SKColor(255, 255, 255, 140),
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };
    private readonly SKFont _font = PlatformHelper.MonospaceFont(LabelFontSize);

    private readonly SKPaint _ringPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1,
        IsAntialias = true,
    };

    private readonly SKPaint _weatherPaint = new() { Color = new SKColor(0x00, 0xC8, 0x00), IsAntialias = true };
    private readonly SKFont _weatherFont = PlatformHelper.MonospaceFont(WeatherFontSize);

    // The stroke paints put in the Scope's line style each frame; each carries its base width in DIPs.
    private readonly (SKPaint Paint, float BaseWidth)[] _strokePaints;

    /// <summary>The ERAM display brightness an ERAM Scope's pinned markers draw their symbols at (PR TGT); CRC's defaults to start.</summary>
    public EramBrightness EramBrightness { get; set; } = EramBrightness.Default;

    public ScopeMapToolsRenderer() => _strokePaints = [(_ringPaint, 1f), (_fixPaint, 1f), (_programmedFixPaint, 2f)];

    /// <summary>
    /// The radii of the range ring's circles <paramref name="stepPx"/> apart around <paramref name="center"/> that cross a
    /// <paramref name="width"/> by <paramref name="height"/> viewport: from the first that reaches it to the last inside its
    /// farthest corner. None when a step is under four pixels.
    /// </summary>
    internal static IEnumerable<float> RingRadii(SKPoint center, float stepPx, float width, float height)
    {
        if ((stepPx < MinRingStepPx) || (width < 1) || (height < 1))
        {
            yield break;
        }

        float nearX = Math.Clamp(center.X, 0, width) - center.X;
        float nearY = Math.Clamp(center.Y, 0, height) - center.Y;
        float farX = MathF.Max(MathF.Abs(center.X), MathF.Abs(width - center.X));
        float farY = MathF.Max(MathF.Abs(center.Y), MathF.Abs(height - center.Y));
        int first = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt((nearX * nearX) + (nearY * nearY)) / stepPx));
        int last = (int)MathF.Floor(MathF.Sqrt((farX * farX) + (farY * farY)) / stepPx);
        for (int k = first; k <= last; k++)
        {
            yield return k * stepPx;
        }
    }

    /// <summary>
    /// The baselines of <paramref name="count"/> weather lines on a canvas <paramref name="height"/> tall, top to bottom,
    /// <see cref="WeatherLineHeight"/> apart: the last line ends <paramref name="bottomInset"/> above the bottom edge, and each
    /// line before it sits one line higher.
    /// </summary>
    internal static float[] WeatherBaselines(int count, float height, float bottomInset)
    {
        float[] baselines = new float[count];
        float lowest = height - bottomInset - WeatherDescent;
        for (int i = 0; i < count; i++)
        {
            baselines[i] = lowest - ((count - 1 - i) * WeatherLineHeight);
        }

        return baselines;
    }

    /// <summary>
    /// Draws the map tools under the tracks, in the Scope's line style like every other map stroke: the range ring of
    /// <paramref name="overlays"/> at the RINGS brightness of <paramref name="brightness"/>, then its fixes at the MAP B
    /// brightness, then its pinned markers in CRC's look for the profile: the pinned markers' symbols and labels on any Scope
    /// but an ERAM one in LimeGreen at LST, an ERAM Scope's (<paramref name="eramLook"/>) in ERAM green, the symbol at PR TGT
    /// (<see cref="EramBrightness"/>) and the label at TEXT.
    /// </summary>
    public void DrawUnder(SKCanvas canvas, ScopeOverlays overlays, MapViewport vp, ScopeBrightness brightness, bool eramLook)
    {
        MapLineStyle.Apply(_strokePaints, MapLineStyle.GetScale(canvas));
        if (overlays.RangeRing is { } ring)
        {
            DrawRangeRing(canvas, ring, vp, brightness.Rings);
        }

        if (overlays.Fixes is { } fixes)
        {
            DrawFixes(canvas, fixes, vp, brightness.MapB);
        }

        if (overlays.Markers is { } markers)
        {
            DrawMarkers(canvas, markers, vp, MarkerColorsOf(brightness, eramLook, EramBrightness));
        }
    }

    /// <summary>
    /// Whether a point drawn at (<paramref name="x"/>, <paramref name="y"/>) lies within <see cref="CullMargin"/> of a
    /// <paramref name="width"/> by <paramref name="height"/> viewport, so its symbol or label may show.
    /// </summary>
    internal static bool IsNearView(float x, float y, float width, float height) =>
        (x >= -CullMargin) && (x <= width + CullMargin) && (y >= -CullMargin) && (y <= height + CullMargin);

    /// <summary>Draws the map tools' overlays of <paramref name="overlays"/>, over every other layer.</summary>
    public void DrawOverlay(SKCanvas canvas, ScopeOverlays overlays, MapViewport vp)
    {
        if (overlays.Weather is { } weather)
        {
            DrawWeather(canvas, weather, vp.PixelHeight);
        }

        if (overlays.MvaHover is { } hover)
        {
            DrawMvaHover(canvas, hover, vp.PixelWidth, vp.PixelHeight);
        }
    }

    public void Dispose()
    {
        _textPaint.Dispose();
        _highlightTextPaint.Dispose();
        _backgroundPaint.Dispose();
        _rulePaint.Dispose();
        _font.Dispose();
        _ringPaint.Dispose();
        _weatherPaint.Dispose();
        _weatherFont.Dispose();
        _fixPaint.Dispose();
        _programmedFixPaint.Dispose();
        _markerPaint.Dispose();
        _fixLabelPaint.Dispose();
        _programmedFixLabelPaint.Dispose();
        _markerLabelPaint.Dispose();
        _fixFont.Dispose();
        _markerFont.Dispose();
    }

    private void DrawRangeRing(SKCanvas canvas, ScopeRangeRing ring, MapViewport vp, int percent)
    {
        (float cx, float cy) = vp.LatLonToScreen(ring.Center.Lat, ring.Center.Lon);
        (_, float edgeY) = vp.LatLonToScreen(ring.Center.Lat + (ring.SizeNm / 60.0), ring.Center.Lon);
        _ringPaint.Color = ScopeBrightness.Apply(RangeRingColor, percent);
        foreach (float radius in RingRadii(new SKPoint(cx, cy), MathF.Abs(cy - edgeY), vp.PixelWidth, vp.PixelHeight))
        {
            canvas.DrawCircle(cx, cy, radius, _ringPaint);
        }
    }

    private void DrawFixes(SKCanvas canvas, ScopeFixLayer layer, MapViewport vp, int percent)
    {
        _fixPaint.Color = ScopeBrightness.Apply(FixColor, percent);
        _fixLabelPaint.Color = ScopeBrightness.Apply(SKColors.White, percent);
        _programmedFixPaint.Color = ScopeBrightness.Apply(ProgrammedFixColor, percent);
        _programmedFixLabelPaint.Color = _programmedFixPaint.Color;
        foreach ((string name, double lat, double lon) in layer.Fixes)
        {
            (float x, float y) = vp.LatLonToScreen(lat, lon);
            if (IsNearView(x, y, vp.PixelWidth, vp.PixelHeight))
            {
                DrawFix(canvas, name, new SKPoint(x, y), layer);
            }
        }
    }

    // A cross per fix, larger and teal for a programmed one; a programmed or the hovered fix is labelled.
    private void DrawFix(SKCanvas canvas, string name, SKPoint at, ScopeFixLayer layer)
    {
        bool programmed = layer.Programmed.Contains(name);
        SKPaint paint = programmed ? _programmedFixPaint : _fixPaint;
        float size = programmed ? ProgrammedFixCrossSize : FixCrossSize;
        canvas.DrawLine(at.X - size, at.Y, at.X + size, at.Y, paint);
        canvas.DrawLine(at.X, at.Y - size, at.X, at.Y + size, paint);
        if (programmed || (name == layer.Hovered))
        {
            SKPaint labelPaint = programmed ? _programmedFixLabelPaint : _fixLabelPaint;
            canvas.DrawText(name, at.X + FixLabelOffset, at.Y - LabelRise, SKTextAlign.Left, _fixFont, labelPaint);
        }
    }

    /// <summary>The symbol and label colours of the pinned markers on a STARS Scope, or an ERAM one by <paramref name="eramLook"/>.</summary>
    private static (SKColor Symbol, SKColor Label) MarkerColorsOf(ScopeBrightness brightness, bool eramLook, EramBrightness eram) =>
        eramLook
            ? (
                EramBrightness.Scale(EramMarkerColor, EramBcg.PairedTarget, eram[EramBcg.PairedTarget]),
                ScopeBrightness.Apply(EramMarkerColor, brightness.Text)
            )
            : (ScopeBrightness.Apply(StarsMarkerColor, brightness.Lst), ScopeBrightness.Apply(StarsMarkerColor, brightness.Lst));

    /// <summary>
    /// Draws each pinned marker as CRC's <c>ScopeMarkerWaypoint.Render</c> does, in device pixels whatever the display scaling:
    /// its symbol's glyph centred on the point, then its name with the line box's top-left at (x + 7, y - 4), no halo.
    /// </summary>
    private void DrawMarkers(SKCanvas canvas, IReadOnlyList<ScopeMarker> markers, MapViewport vp, (SKColor Symbol, SKColor Label) colors)
    {
        _markerPaint.Color = colors.Symbol;
        _markerLabelPaint.Color = colors.Label;
        float scale = MapLineStyle.GetScale(canvas);
        canvas.Save();
        canvas.Scale(1f / scale);
        foreach (ScopeMarker marker in markers)
        {
            (float x, float y) = vp.LatLonToScreen(marker.Position.Lat, marker.Position.Lon);
            if (!IsNearView(x, y, vp.PixelWidth, vp.PixelHeight))
            {
                continue;
            }

            int px = (int)MathF.Round(x * scale);
            int py = (int)MathF.Round(y * scale);
            foreach (MarkerRun run in GlyphOf(marker.Symbol))
            {
                canvas.DrawRect(SKRect.Create(px + run.Dx, py + run.Dy, run.Length, 1), _markerPaint);
            }

            DrawMarkerLabel(canvas, marker.Name, new SKPoint(px + MarkerLabelDx, py + MarkerLabelBaselineDy));
        }

        canvas.Restore();
    }

    private static MarkerRun[] GlyphOf(ScopeMarkerSymbol symbol) =>
        symbol switch
        {
            ScopeMarkerSymbol.Airport => AirportGlyph,
            ScopeMarkerSymbol.AirwayIntersection => AirwayIntersectionGlyph,
            ScopeMarkerSymbol.Ndb => NdbGlyph,
            _ => VorGlyph,
        };

    // The label glyph by glyph at CRC's pitch, its baseline at the point given, as ScopeRenderer.DrawTextAt places realistic text.
    private void DrawMarkerLabel(SKCanvas canvas, string text, SKPoint baseline)
    {
        ushort[] glyphs = _markerFont.GetGlyphs(text);
        if (glyphs.Length == 0)
        {
            return;
        }

        var positions = new SKPoint[glyphs.Length];
        for (int i = 0; i < glyphs.Length; i++)
        {
            positions[i] = new SKPoint(baseline.X + (i * MarkerLabelPitch), baseline.Y);
        }

        using var builder = new SKTextBlobBuilder();
        SKPositionedRunBuffer run = builder.AllocatePositionedRun(_markerFont, glyphs.Length);
        run.SetGlyphs(glyphs);
        run.SetPositions(positions);
        using SKTextBlob? blob = builder.Build();
        if (blob is not null)
        {
            canvas.DrawText(blob, 0f, 0f, _markerLabelPaint);
        }
    }

    /// <summary>The horizontal runs of lit pixels in a glyph's rows, as offsets from the point at the cell's centre.</summary>
    private static MarkerRun[] Runs(string[] rows)
    {
        var runs = new List<MarkerRun>();
        for (int row = 0; row < rows.Length; row++)
        {
            string line = rows[row];
            for (int col = 0; col < line.Length; col++)
            {
                if (line[col] != '#')
                {
                    continue;
                }

                int start = col;
                while ((col + 1 < line.Length) && (line[col + 1] == '#'))
                {
                    col++;
                }

                runs.Add(new MarkerRun(start - GlyphCenterColumn, row - GlyphCenterRow, col - start + 1));
            }
        }

        return [.. runs];
    }

    /// <summary>One horizontal run of a marker glyph's lit pixels: its left end's offset from the point and its length.</summary>
    private readonly record struct MarkerRun(int Dx, int Dy, int Length);

    // The clock line sits on top of the stack, so the weather lines keep their places above the bottom inset.
    private void DrawWeather(SKCanvas canvas, ScopeWeatherText weather, float height)
    {
        IReadOnlyList<string> lines = weather.DrawnLines;
        float[] baselines = WeatherBaselines(lines.Count, height, weather.BottomInset);
        for (int i = 0; i < baselines.Length; i++)
        {
            canvas.DrawText(lines[i], WeatherMargin, baselines[i], SKTextAlign.Left, _weatherFont, _weatherPaint);
        }
    }

    /// <summary>
    /// The label box's top-left corner: below and right of <paramref name="at"/>, flipped to the left of it when the box
    /// would run past the view's right edge (<paramref name="viewWidth"/>) and above it past the bottom, as the ground
    /// view's node label flips. <paramref name="width"/> and <paramref name="height"/> are the box's size, padding included.
    /// </summary>
    internal static SKPoint MvaLabelOrigin(float width, float height, SKPoint at, float viewWidth, float viewHeight)
    {
        float left = at.X + Gap - PadX;
        if (left + width > viewWidth)
        {
            left = at.X - Gap + PadX - width;
        }

        float top = at.Y + Gap - PadY;
        if (top + height > viewHeight)
        {
            top = at.Y - Gap + PadY - height;
        }

        return new SKPoint(left, top);
    }

    // The Ctrl-hover label: the MVA readout, a rule, then one row per sector slice on a dark box, the row holding the
    // hovered aircraft's altitude filled white with black text.
    private void DrawMvaHover(SKCanvas canvas, ScopeMvaHover hover, float viewWidth, float viewHeight)
    {
        float textWidth = 0f;
        float lastBaseline = 0f;
        float offset = 0f;
        Span<float> lineYs = stackalloc float[hover.Lines.Count];
        for (int i = 0; i < hover.Lines.Count; i++)
        {
            ScopeMvaLine line = hover.Lines[i];
            if (line.IsRule)
            {
                lineYs[i] = offset - _font.Size + (LabelRuleGap / 2f) - 1f;
                offset += LabelRuleGap;
                continue;
            }

            lineYs[i] = offset;
            lastBaseline = offset;
            textWidth = MathF.Max(textWidth, _font.MeasureText(line.Text));
            offset += LabelLineHeight;
        }

        float width = textWidth + (2 * PadX);
        float height = lastBaseline + _font.Size + (2 * PadY);
        SKPoint box = MvaLabelOrigin(width, height, hover.At, viewWidth, viewHeight);
        float textLeft = box.X + PadX;
        float firstBaseline = box.Y + PadY + _font.Size;
        canvas.DrawRoundRect(new SKRect(box.X, box.Y, box.X + width, box.Y + height), CornerRadius, CornerRadius, _backgroundPaint);
        for (int i = 0; i < hover.Lines.Count; i++)
        {
            ScopeMvaLine line = hover.Lines[i];
            float baseline = firstBaseline + lineYs[i];
            if (line.IsRule)
            {
                canvas.DrawLine(textLeft - 1, baseline, textLeft + textWidth + 1, baseline, _rulePaint);
                continue;
            }

            DrawMvaRow(canvas, line, (textLeft, baseline), textWidth, i == hover.HighlightIndex);
        }
    }

    private void DrawMvaRow(SKCanvas canvas, ScopeMvaLine line, (float X, float Baseline) at, float width, bool highlighted)
    {
        if (highlighted)
        {
            var bar = new SKRect(at.X - 3, at.Baseline - _font.Size + 1, at.X + width + 3, at.Baseline - _font.Size + LabelLineHeight);
            canvas.DrawRect(bar, _textPaint);
        }

        canvas.DrawText(line.Text, at.X, at.Baseline, SKTextAlign.Left, _font, highlighted ? _highlightTextPaint : _textPaint);
    }
}
