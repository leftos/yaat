using SkiaSharp;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;

namespace Yaat.Client.Views.Ground;

// The planned tug moves: a push route's legs, and the tow of a pointed menu row with the aircraft where it ends.
public sealed partial class GroundRenderer
{
    private readonly SKPaint _towEndFillPaint = new()
    {
        Color = PushLegColor.WithAlpha(50),
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _towEndOutlinePaint = new()
    {
        Color = PushLegColor,
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeJoin = SKStrokeJoin.Round,
    };

    /// <summary>
    /// Draws the tow of a pointed menu row as a push route is drawn (<see cref="DrawPushLegs"/>), and the towed aircraft where it
    /// ends: its silhouette at the size it is drawn at, as an outline with a light fill, so it reads as a place to come and not as
    /// an aircraft.
    /// </summary>
    private void DrawTowPreview(SKCanvas canvas, MapViewport vp, TowPreview? tow)
    {
        if (tow is null)
        {
            return;
        }

        DrawPushLegs(canvas, vp, tow.Plan, _pushLegPaint, _pullLegPaint, _reversalDotPaint);

        PushbackPose end = tow.Plan.End;
        (float x, float y) = vp.LatLonToScreen(end.Position.Lat, end.Position.Lon);
        float headingDeg = (float)(end.NoseTrueDeg - vp.RotationDeg);
        float pxPerFt = (float)(vp.Zoom * 5000.0 / FeetPerDegLat);
        (float halfLengthPx, float halfWidthPx) = ComputeAircraftPixelSize(FaaAircraftDatabase.Get(tow.AircraftType), pxPerFt);
        DrawFixedWingSilhouette(canvas, x, y, headingDeg, halfLengthPx, halfWidthPx, _towEndFillPaint);
        DrawFixedWingSilhouette(canvas, x, y, headingDeg, halfLengthPx, halfWidthPx, _towEndOutlinePaint);
    }

    /// <summary>
    /// Draws a planned tug move: each move's flown path, as the planner sampled it, with an arrowhead where the
    /// move ends and a filled dot where the tug stops and reverses. These are free-space paths
    /// (docs/ground/pushback.md), so they never touch the ground graph the taxi overlays walk. The colour says
    /// whether the tug reverses the aircraft tail-first (push) or tows it nose-first (pull).
    /// </summary>
    private static void DrawPushLegs(SKCanvas canvas, MapViewport vp, TugPlan? plan, SKPaint pushPaint, SKPaint pullPaint, SKPaint dotPaint)
    {
        const float reversalDotRadiusPx = 5f;

        if (plan is null)
        {
            return;
        }

        foreach (TugMoveTrace trace in plan.Moves)
        {
            if (trace.Samples.Count == 0)
            {
                continue;
            }

            var screen = new List<(float X, float Y)>(trace.Samples.Count);
            foreach (PushbackPose sample in trace.Samples)
            {
                screen.Add(vp.LatLonToScreen(sample.Position.Lat, sample.Position.Lon));
            }

            SKPaint paint = trace.Move.Kind == PushbackLegKind.Push ? pushPaint : pullPaint;
            using var path = new SKPath();
            path.MoveTo(screen[0].X, screen[0].Y);
            for (int i = 1; i < screen.Count; i++)
            {
                path.LineTo(screen[i].X, screen[i].Y);
            }

            canvas.DrawPath(path, paint);
            DrawLegArrowHead(canvas, ArrowAnchor(screen), screen[^1], paint);

            // A dwell before the move is a stop-and-reverse: the tug changes direction here.
            if (trace.Move.DwellBefore)
            {
                dotPaint.Color = paint.Color;
                canvas.DrawCircle(screen[0].X, screen[0].Y, reversalDotRadiusPx, dotPaint);
            }
        }
    }

    /// <summary>
    /// The point the arrowhead at the end of a sampled path takes its direction from: the last sample far enough
    /// back for the head to have a direction at all. The samples are about 5 ft apart, so the neighbouring one is
    /// a pixel or two away at most ground-view zooms and would leave the arrowhead pointing at noise.
    /// </summary>
    private static (float X, float Y) ArrowAnchor(List<(float X, float Y)> screen)
    {
        const float minAnchorPx = 12f;

        (float X, float Y) end = screen[^1];
        for (int i = screen.Count - 2; i >= 0; i--)
        {
            float dx = end.X - screen[i].X;
            float dy = end.Y - screen[i].Y;
            if (((dx * dx) + (dy * dy)) >= (minAnchorPx * minAnchorPx))
            {
                return screen[i];
            }
        }

        return screen[0];
    }
}
