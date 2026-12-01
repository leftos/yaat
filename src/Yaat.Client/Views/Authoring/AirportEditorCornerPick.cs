using Avalonia;
using SkiaSharp;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;

namespace Yaat.Client.Views.Authoring;

/// <summary>Where a fillet corner sits on the screen: its apex, the way into the corner, and its tangent points.</summary>
/// <param name="Apex">The apex, in canvas pixels.</param>
/// <param name="ArmA">The unit direction of arm A from the apex, on the screen.</param>
/// <param name="ArmB">The unit direction of arm B from the apex, on the screen.</param>
/// <param name="Inward">The unit direction from the apex into the corner, between the two arms.</param>
internal readonly record struct AirportEditorCornerGeometry(SKPoint Apex, SKPoint ArmA, SKPoint ArmB, SKPoint Inward)
{
    /// <summary>The point the given pixels from the apex into the corner.</summary>
    /// <param name="pixels">How far from the apex.</param>
    /// <returns>The point.</returns>
    public SKPoint Along(float pixels) => new(Apex.X + (Inward.X * pixels), Apex.Y + (Inward.Y * pixels));
}

/// <summary>
/// Finds the fillet corner a Fillet-mode click lands on, and places each corner's marks: the arc's middle for a corner
/// with tangent points, else a point inside the corner where its dot or badge is drawn.
/// </summary>
internal static class AirportEditorCornerPick
{
    /// <summary>How far into the corner, in pixels, a skipped corner's hollow dot sits.</summary>
    internal const float SkipDotOffset = 26f;

    /// <summary>How far into the corner a badge sits when the corner has no dot.</summary>
    internal const float BadgeOffset = 15f;

    /// <summary>How far into the corner a badge sits beyond a skipped corner's dot.</summary>
    internal const float DotBadgeOffset = 46f;

    // How far along each arm the direction is sampled, feet.
    private const double ArmSampleFt = 10;

    /// <summary>
    /// The corner whose mark is drawn nearest the point, within <see cref="AirportEditorHitTest.PointRange"/> or the tap
    /// size's larger side, whichever is more, in pixels.
    /// </summary>
    /// <param name="overlay">The fillet layer, or null when none is drawn (then nothing is picked).</param>
    /// <param name="viewport">The view the point is in.</param>
    /// <param name="at">The click, in canvas pixels.</param>
    /// <param name="tap">The platform's tap size for the pointer.</param>
    /// <returns>The nearest corner's key, or null when no corner's mark is within the radius.</returns>
    internal static AirportEditorCornerKey? Nearest(AirportEditorFilletOverlay? overlay, MapViewport viewport, Point at, Size tap)
    {
        if (overlay is null)
        {
            return null;
        }

        double radius = Math.Max(AirportEditorHitTest.PointRange, Math.Max(tap.Width, tap.Height));
        double best = radius * radius;
        AirportEditorCornerKey? nearest = null;
        foreach (AirportEditorFilletCorner corner in overlay.Corners)
        {
            SKPoint mark = MarkAt(corner, viewport);
            double dx = mark.X - at.X;
            double dy = mark.Y - at.Y;
            double distance = (dx * dx) + (dy * dy);
            if ((distance < best) || ((nearest is null) && (distance <= best)))
            {
                best = distance;
                nearest = corner.Key;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Where a corner is picked: the middle of its arc or chord when it has tangent points, else its dot, or its badge for a
    /// corner drawn with no dot.
    /// </summary>
    /// <param name="corner">The corner.</param>
    /// <param name="viewport">The view.</param>
    /// <returns>The point, in canvas pixels.</returns>
    internal static SKPoint MarkAt(AirportEditorFilletCorner corner, MapViewport viewport)
    {
        AirportEditorCornerGeometry geometry = GeometryOf(corner, viewport);
        if ((corner.TangentA is { } a) && (corner.TangentB is { } b))
        {
            SKPoint ta = Screen(viewport, a);
            SKPoint tb = Screen(viewport, b);
            return corner.Shape == AirportEditorCornerShape.Chord
                ? new SKPoint((ta.X + tb.X) / 2, (ta.Y + tb.Y) / 2)
                : new SKPoint((ta.X + tb.X + (2 * geometry.Apex.X)) / 4, (ta.Y + tb.Y + (2 * geometry.Apex.Y)) / 4);
        }

        return geometry.Along(corner.Shape == AirportEditorCornerShape.SkipDot ? SkipDotOffset : BadgeOffset);
    }

    /// <summary>A corner's apex and directions on the screen, from its apex and arm bearings.</summary>
    /// <param name="corner">The corner.</param>
    /// <param name="viewport">The view.</param>
    /// <returns>The geometry.</returns>
    internal static AirportEditorCornerGeometry GeometryOf(AirportEditorFilletCorner corner, MapViewport viewport)
    {
        LatLon apex = corner.Key.Apex;
        SKPoint at = Screen(viewport, apex);
        SKPoint armA = Direction(viewport, apex, at, corner.Key.BearingA);
        SKPoint armB = Direction(viewport, apex, at, corner.Key.BearingB);
        SKPoint inward = Unit(new SKPoint(armA.X + armB.X, armA.Y + armB.Y)) ?? new SKPoint(-armA.Y, armA.X);
        return new AirportEditorCornerGeometry(at, armA, armB, inward);
    }

    /// <summary>A position on the screen.</summary>
    /// <param name="viewport">The view.</param>
    /// <param name="at">The position.</param>
    /// <returns>The point, in canvas pixels.</returns>
    internal static SKPoint Screen(MapViewport viewport, LatLon at)
    {
        (float x, float y) = viewport.LatLonToScreen(at.Lat, at.Lon);
        return new SKPoint(x, y);
    }

    /// <summary>The position the given feet from the apex along a bearing.</summary>
    /// <param name="apex">The apex.</param>
    /// <param name="bearing">The true bearing, degrees.</param>
    /// <param name="feet">How far.</param>
    /// <returns>The position.</returns>
    internal static LatLon AlongArm(LatLon apex, double bearing, double feet) =>
        GeoMath.ProjectPoint(apex, new TrueHeading(((bearing % 360.0) + 360.0) % 360.0), feet / GeoMath.FeetPerNm);

    private static SKPoint Direction(MapViewport viewport, LatLon apex, SKPoint at, double bearing)
    {
        SKPoint ahead = Screen(viewport, AlongArm(apex, bearing, ArmSampleFt));
        return Unit(new SKPoint(ahead.X - at.X, ahead.Y - at.Y)) ?? new SKPoint(1, 0);
    }

    private static SKPoint? Unit(SKPoint v)
    {
        float length = v.Length;
        return length < 1e-4f ? null : new SKPoint(v.X / length, v.Y / length);
    }
}
