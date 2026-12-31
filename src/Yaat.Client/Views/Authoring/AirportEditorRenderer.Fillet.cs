using SkiaSharp;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Airport Editor renderer's Fillet layer: each corner's arc, chord, dot and override badge, the overrides that match
/// no single corner, the selected corner's highlight, tangent handles and pin-range guides, and the Fillet legend.
/// </summary>
public sealed partial class AirportEditorRenderer
{
    // The Fillet mode's marks, as the approved mock draws them: the skipped corner's dot, the 12 px badge and its corner
    // radius, the orphan ring, the selected corner's ring, and the pin-range guide's offset from the arm and tick size.
    private const float FilletDotRadius = 3.2f;
    private const float FilletBadgeHalf = 6f;
    private const float FilletBadgeCorner = 2.5f;
    private const float FilletOrphanRadius = 7f;
    private const float FilletSelectedRingRadius = 9f;
    internal const float FilletGuideOffset = 6f;
    private const float FilletTickHalf = 5f;

    // A tangent drag's marks: the dragged handle's radius, the mirrored handle's ring, and where a read-out sits from its handle.
    private const float FilletDragHandleRadius = 6f;
    private const float FilletMirrorRingRadius = 5f;
    private const float FilletReadoutOffset = 10f;

    // The Fillet legend's rows, top to bottom; the box is sized from them.
    private static readonly string[] FilletLegendLabels =
    [
        "Built (no mark)",
        "Chord: too tight",
        "Overridden (R radius, F force, P pins)",
        "Fillet removed (S)",
        "Skipped, can force",
        "Skipped, can't force",
        "Override rejected",
        "Override with no corner",
        "Override matching several corners",
    ];

    /// <summary>An overridden corner's arc and badge: mint.</summary>
    internal static readonly SKColor FilletOverrideColour = SKColor.Parse("#4ee6a0");

    /// <summary>The dragged tangent handle: amber.</summary>
    internal static readonly SKColor FilletDragColour = SKColor.Parse("#FFC107");

    /// <summary>A skipped corner Force cannot build: grey.</summary>
    internal static readonly SKColor FilletUnforceableColour = SKColor.Parse("#8a8f98");

    // A badge's ink and a rejected badge's fill: the map's dark.
    private static readonly SKColor FilletInkColour = SKColor.Parse("#0E0E1A");

    private readonly SKPaint _filletOverridePaint = LinePaint(FilletOverrideColour, 1.6f);
    private readonly SKPaint _filletAmberPaint = LinePaint(GraphWarningColour, 1.4f);
    private readonly SKPaint _filletGreyPaint = LinePaint(FilletUnforceableColour, 1.4f);
    private readonly SKPaint _filletBadgePaint = FillPaint(FilletOverrideColour);
    private readonly SKPaint _filletInkPaint = FillPaint(FilletInkColour);
    private readonly SKPaint _filletInkEdgePaint = LinePaint(FilletInkColour, 1f);
    private readonly SKPaint _filletRejectedEdgePaint = LinePaint(GraphWarningColour, 1.4f);
    private readonly SKPaint _filletRejectedInkPaint = FillPaint(GraphWarningColour);
    private readonly SKPaint _filletOrphanRingPaint = DashedPaint(GraphErrorColour, 1.5f, 3f, 2f);
    private readonly SKPaint _filletOrphanSlashPaint = LinePaint(GraphErrorColour, 1.5f);
    private readonly SKPaint _filletAmbiguousRingPaint = DashedPaint(GraphWarningColour, 1.5f, 3f, 2f);
    private readonly SKPaint _filletGuidePaint = DashedPaint(SKColors.White.WithAlpha(217), 1.6f, 1.5f, 3.5f);
    private readonly SKPaint _filletTickPaint = LinePaint(SKColors.White, 1.4f);
    private readonly SKPaint _filletDragHandlePaint = FillPaint(FilletDragColour);
    private readonly SKPaint _filletMirrorRingPaint = LinePaint(SKColors.White, 1.6f);
    private readonly SKPaint _filletDimLinePaint = LinePaint(SKColors.White.WithAlpha(70), 1.2f);

    /// <summary>Whether a corner is drawn with a line between its tangent points: an arc or chord that has both.</summary>
    /// <param name="corner">The corner.</param>
    /// <returns>True when the corner has a line.</returns>
    internal static bool HasLine(AirportEditorFilletCorner corner) =>
        (corner.Shape is AirportEditorCornerShape.Arc or AirportEditorCornerShape.Chord)
        && (corner.TangentA is not null)
        && (corner.TangentB is not null);

    // The Fillet mode's corners, then the overrides that match no single corner at their saved apexes, then the selected
    // corner on top of them.
    private void DrawFilletOverlay(SKCanvas canvas, MapViewport viewport, AirportEditorFilletOverlay? overlay)
    {
        if (overlay is null)
        {
            return;
        }

        AirportEditorFilletCorner? selected = null;
        foreach (AirportEditorFilletCorner corner in overlay.Corners)
        {
            if ((selected is null) && (corner.Key == overlay.Selected))
            {
                selected = corner;
                continue;
            }

            DrawFilletCorner(canvas, viewport, corner);
        }

        foreach (AirportEditorFilletOrphan orphan in overlay.Orphans)
        {
            DrawFilletOrphan(canvas, AirportEditorCornerPick.Screen(viewport, orphan.Apex), orphan.Ambiguous);
        }

        if (selected is null)
        {
            return;
        }

        if (overlay.Drag is { } drag)
        {
            DrawDraggedCorner(canvas, viewport, selected, drag);
        }
        else
        {
            DrawSelectedCorner(canvas, viewport, selected);
        }
    }

    // A corner's arc, chord or hollow dot, then its override's letter badge inside the corner (beyond the dot, if any).
    private void DrawFilletCorner(SKCanvas canvas, MapViewport viewport, AirportEditorFilletCorner corner)
    {
        AirportEditorCornerGeometry geometry = AirportEditorCornerPick.GeometryOf(corner, viewport);
        if (corner.Shape == AirportEditorCornerShape.SkipDot)
        {
            SKPoint dot = geometry.Along(AirportEditorCornerPick.SkipDotOffset);
            canvas.DrawCircle(dot, FilletDotRadius, corner.Forceable ? _filletAmberPaint : _filletGreyPaint);
        }
        else
        {
            DrawCornerLine(canvas, viewport, corner, geometry.Apex, CornerLinePaint(corner));
        }

        if (corner.Badge is { } letter)
        {
            bool beyondDot = corner.Shape == AirportEditorCornerShape.SkipDot;
            SKPoint at = geometry.Along(beyondDot ? AirportEditorCornerPick.DotBadgeOffset : AirportEditorCornerPick.BadgeOffset);
            DrawFilletBadge(canvas, at, letter, corner.BadgeRejected);
        }
    }

    private SKPaint CornerLinePaint(AirportEditorFilletCorner corner)
    {
        if (corner.Shape == AirportEditorCornerShape.Chord)
        {
            return _filletAmberPaint;
        }

        return corner.Overridden ? _filletOverridePaint : _graphArcPaint;
    }

    // An arc as a curve from tangent A pulled toward the apex to tangent B, or a chord straight between them; nothing for a
    // corner with no tangent points or no line.
    private static void DrawCornerLine(SKCanvas canvas, MapViewport viewport, AirportEditorFilletCorner corner, SKPoint apex, SKPaint paint)
    {
        if ((!HasLine(corner)) || (corner.TangentA is not { } a) || (corner.TangentB is not { } b))
        {
            return;
        }

        SKPoint tb = AirportEditorCornerPick.Screen(viewport, b);
        using var path = new SKPath();
        path.MoveTo(AirportEditorCornerPick.Screen(viewport, a));
        if (corner.Shape == AirportEditorCornerShape.Chord)
        {
            path.LineTo(tb);
        }
        else
        {
            path.QuadTo(apex, tb);
        }

        canvas.DrawPath(path, paint);
    }

    // A 12 px rounded square with the letter: mint with dark ink, or for an override that did not apply a dark square with
    // an amber edge and letter.
    private void DrawFilletBadge(SKCanvas canvas, SKPoint at, char letter, bool rejected)
    {
        var box = SKRect.Create(at.X - FilletBadgeHalf, at.Y - FilletBadgeHalf, 2 * FilletBadgeHalf, 2 * FilletBadgeHalf);
        canvas.DrawRoundRect(box, FilletBadgeCorner, FilletBadgeCorner, rejected ? _filletInkPaint : _filletBadgePaint);
        canvas.DrawRoundRect(box, FilletBadgeCorner, FilletBadgeCorner, rejected ? _filletRejectedEdgePaint : _filletInkEdgePaint);
        SKPaint ink = rejected ? _filletRejectedInkPaint : _filletInkPaint;
        canvas.DrawText(letter.ToString(), at.X, at.Y + 3.6f, SKTextAlign.Center, _legendFont, ink);
    }

    // A dashed ring with a slash: red for an override that matches no corner, amber for one that matches several.
    private void DrawFilletOrphan(SKCanvas canvas, SKPoint at, bool ambiguous)
    {
        canvas.DrawCircle(at, FilletOrphanRadius, ambiguous ? _filletAmbiguousRingPaint : _filletOrphanRingPaint);
        const float reach = FilletOrphanRadius * 0.7f;
        canvas.DrawLine(at.X - reach, at.Y + reach, at.X + reach, at.Y - reach, ambiguous ? _filletAmberPaint : _filletOrphanSlashPaint);
    }

    // The selected corner: its arc or chord over an amber stroke 3 px wider with white handles at its tangent points, or an
    // amber ring at the apex of a corner with no line; and over each arm a dotted guide with end ticks across its pin range.
    private void DrawSelectedCorner(SKCanvas canvas, MapViewport viewport, AirportEditorFilletCorner corner)
    {
        AirportEditorCornerGeometry geometry = AirportEditorCornerPick.GeometryOf(corner, viewport);
        if (HasLine(corner))
        {
            _selectedLinePaint.StrokeWidth = CornerLinePaint(corner).StrokeWidth + SelectedLineExtraWidth;
            DrawCornerLine(canvas, viewport, corner, geometry.Apex, _selectedLinePaint);
        }
        else
        {
            canvas.DrawCircle(geometry.Apex, FilletSelectedRingRadius, _selectedRingPaint);
        }

        DrawFilletCorner(canvas, viewport, corner);
        DrawPinGuide(canvas, viewport, corner, geometry, armA: true);
        DrawPinGuide(canvas, viewport, corner, geometry, armA: false);
        DrawTangentHandles(canvas, viewport, corner);
    }

    // The selected corner while a tangent handle is dragged: its old arc dimmed until the release, the pin-range guides, the
    // dragged handle amber and larger with its read-out, and the other arm's handle as a hollow ring with its read-out while
    // it mirrors the drag, else white where its pin holds it.
    private void DrawDraggedCorner(SKCanvas canvas, MapViewport viewport, AirportEditorFilletCorner corner, AirportEditorTangentDrag drag)
    {
        AirportEditorCornerGeometry geometry = AirportEditorCornerPick.GeometryOf(corner, viewport);
        DrawCornerLine(canvas, viewport, corner, geometry.Apex, _filletDimLinePaint);
        DrawPinGuide(canvas, viewport, corner, geometry, armA: true);
        DrawPinGuide(canvas, viewport, corner, geometry, armA: false);
        AirportEditorCornerKey key = corner.Key;
        (string taxiway, FilletPinRange? range) = drag.ArmA ? (key.TaxiwayA, corner.PinRangeA) : (key.TaxiwayB, corner.PinRangeB);
        SKPoint dragged = AirportEditorCornerPick.Screen(viewport, corner.PointAlong(drag.ArmA, drag.DistanceFt));
        canvas.DrawCircle(dragged, FilletDragHandleRadius, _filletDragHandlePaint);
        canvas.DrawCircle(dragged, FilletDragHandleRadius, _handleOutlinePaint);
        if (range is not null)
        {
            DrawReadout(canvas, dragged, AirportEditorCornerText.DragReadout(taxiway, drag.DistanceFt, range));
        }

        (string otherTaxiway, LatLon? otherTangent) = drag.ArmA ? (key.TaxiwayB, corner.TangentB) : (key.TaxiwayA, corner.TangentA);
        if (drag.MirrorFt is { } mirror)
        {
            SKPoint ring = AirportEditorCornerPick.Screen(viewport, corner.PointAlong(!drag.ArmA, mirror));
            canvas.DrawCircle(ring, FilletMirrorRingRadius, _filletMirrorRingPaint);
            DrawReadout(canvas, ring, AirportEditorCornerText.MirrorReadout(otherTaxiway, mirror));
        }
        else if (otherTangent is { } held)
        {
            SKPoint handle = AirportEditorCornerPick.Screen(viewport, held);
            canvas.DrawCircle(handle, HandleRadius, _handlePaint);
            canvas.DrawCircle(handle, HandleRadius, _handleOutlinePaint);
        }
    }

    private void DrawReadout(SKCanvas canvas, SKPoint handle, string text) =>
        canvas.DrawText(text, handle.X + FilletReadoutOffset, handle.Y - FilletReadoutOffset, SKTextAlign.Left, _legendFont, _hudPaint);

    // White handles at the tangent points of a corner drawn with a line whose arms both take a pin: the handles a drag moves.
    private void DrawTangentHandles(SKCanvas canvas, MapViewport viewport, AirportEditorFilletCorner corner)
    {
        if (
            (!HasLine(corner))
            || (corner.TangentA is not { } a)
            || (corner.TangentB is not { } b)
            || (corner.PinRangeA is null)
            || (corner.PinRangeB is null)
        )
        {
            return;
        }

        foreach (LatLon at in (LatLon[])[a, b])
        {
            SKPoint handle = AirportEditorCornerPick.Screen(viewport, at);
            canvas.DrawCircle(handle, HandleRadius, _handlePaint);
            canvas.DrawCircle(handle, HandleRadius, _handleOutlinePaint);
        }
    }

    // A dotted white line beside the arm, on the corner's side, from the nearest to the farthest pin the arm takes, following
    // the arm's path through each bend between them, with a tick across each end.
    private void DrawPinGuide(
        SKCanvas canvas,
        MapViewport viewport,
        AirportEditorFilletCorner corner,
        AirportEditorCornerGeometry geometry,
        bool armA
    )
    {
        FilletPinRange? range = armA ? corner.PinRangeA : corner.PinRangeB;
        if (range is null)
        {
            return;
        }

        SKPoint[] onPath = [.. GuideFeet(armA ? corner.ArmPathA : corner.ArmPathB, range).Select(ft => GuidePoint(viewport, corner, armA, ft))];
        (SKPoint[] guide, SKPoint startNormal, SKPoint endNormal) = AirportEditorPinGuide.Offset(
            onPath,
            GuideSide(geometry, armA),
            GuideHandedness(geometry, armA),
            FilletGuideOffset
        );
        using var line = new SKPath();
        line.AddPoly(guide, close: false);
        canvas.DrawPath(line, _filletGuidePaint);

        DrawGuideTick(canvas, guide[0], startNormal);
        DrawGuideTick(canvas, guide[^1], endNormal);
    }

    private void DrawGuideTick(SKCanvas canvas, SKPoint end, SKPoint normal) =>
        canvas.DrawLine(
            end.X - (normal.X * FilletTickHalf),
            end.Y - (normal.Y * FilletTickHalf),
            end.X + (normal.X * FilletTickHalf),
            end.Y + (normal.Y * FilletTickHalf),
            _filletTickPaint
        );

    // The pin range's ends and every node of the arm's path between them, feet from the apex; only the ends without a path.
    internal static IEnumerable<double> GuideFeet(IReadOnlyList<FilletArmPoint>? path, FilletPinRange range) =>
        [range.MinFt, .. (path ?? []).Select(p => p.DistanceFt).Where(ft => (ft > range.MinFt) && (ft < range.MaxFt)), range.MaxFt];

    internal static SKPoint GuidePoint(MapViewport viewport, AirportEditorFilletCorner corner, bool armA, double feet) =>
        AirportEditorCornerPick.Screen(viewport, corner.PointAlong(armA, feet));

    // Which of a leg's two normals points to the corner's side, 1 or -1: the side the two arms' turn puts the corner on.
    internal static int GuideHandedness(AirportEditorCornerGeometry geometry, bool armA) =>
        Math.Sign(Cross(armA ? geometry.ArmA : geometry.ArmB, armA ? geometry.ArmB : geometry.ArmA));

    // The side a pin guide is drawn on: the arm's left normal, turned to the corner's side.
    internal static SKPoint GuideSide(AirportEditorCornerGeometry geometry, bool armA)
    {
        SKPoint along = armA ? geometry.ArmA : geometry.ArmB;
        float sign = GuideHandedness(geometry, armA);
        return new SKPoint(-along.Y * sign, along.X * sign);
    }

    private static float Cross(SKPoint a, SKPoint b) => (a.X * b.Y) - (a.Y * b.X);

    // The Fillet mode's legend: one row per look a corner or an override takes.
    private void DrawFilletLegend(SKCanvas canvas, float left, float top)
    {
        var box = SKRect.Create(left, top, LegendWidth, (FilletLegendLabels.Length * LegendRowStep) + AreaLegendPad);
        canvas.DrawRoundRect(box, 3f, 3f, _legendFillPaint);
        canvas.DrawRoundRect(box, 3f, 3f, _legendEdgePaint);
        float x = left + LegendSwatchLeft;
        float Row(int row) => top + ((row + 1) * LegendRowStep);
        DrawLegendArc(canvas, x, Row(0), _graphArcPaint);
        canvas.DrawLine(x - 7f, Row(1) + 5f, x + 6f, Row(1) - 5f, _filletAmberPaint);
        DrawLegendArc(canvas, x - 6f, Row(2), _filletOverridePaint);
        DrawFilletBadge(canvas, new SKPoint(x + 9f, Row(2)), 'R', rejected: false);
        DrawFilletBadge(canvas, new SKPoint(x, Row(3)), 'S', rejected: false);
        canvas.DrawCircle(x, Row(4), FilletDotRadius, _filletAmberPaint);
        canvas.DrawCircle(x, Row(5), FilletDotRadius, _filletGreyPaint);
        DrawFilletBadge(canvas, new SKPoint(x, Row(6)), 'F', rejected: true);
        DrawFilletOrphan(canvas, new SKPoint(x, Row(7)), ambiguous: false);
        DrawFilletOrphan(canvas, new SKPoint(x, Row(8)), ambiguous: true);
        for (int i = 0; i < FilletLegendLabels.Length; i++)
        {
            canvas.DrawText(FilletLegendLabels[i], left + LegendTextLeft, Row(i) + 3.5f, SKTextAlign.Left, _legendFont, _hudPaint);
        }
    }

    private void DisposeFillet()
    {
        _filletOverridePaint.Dispose();
        _filletAmberPaint.Dispose();
        _filletGreyPaint.Dispose();
        _filletBadgePaint.Dispose();
        _filletInkPaint.Dispose();
        _filletInkEdgePaint.Dispose();
        _filletRejectedEdgePaint.Dispose();
        _filletRejectedInkPaint.Dispose();
        _filletOrphanRingPaint.PathEffect?.Dispose();
        _filletOrphanRingPaint.Dispose();
        _filletOrphanSlashPaint.Dispose();
        _filletAmbiguousRingPaint.PathEffect?.Dispose();
        _filletAmbiguousRingPaint.Dispose();
        _filletGuidePaint.PathEffect?.Dispose();
        _filletGuidePaint.Dispose();
        _filletTickPaint.Dispose();
        _filletDragHandlePaint.Dispose();
        _filletMirrorRingPaint.Dispose();
        _filletDimLinePaint.Dispose();
    }
}
