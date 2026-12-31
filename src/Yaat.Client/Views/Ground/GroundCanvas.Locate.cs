using Avalonia;
using SkiaSharp;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Views.Ground;

// Reads the same visible set, block rectangle and hit tests the render and the pointer use, so a reported point and a click on
// it agree.
public sealed partial class GroundCanvas
{
    /// <summary>
    /// What the view draws for <paramref name="ac"/>, or null when it draws no aircraft for it: none without a layout, and none
    /// outside the view's visible set.
    /// </summary>
    internal DrawnAircraft? DrawnOf(AircraftModel ac)
    {
        if (Layout is null)
        {
            return null;
        }

        List<AircraftModel> visible = VisibleAircraft();
        if (!visible.Contains(ac))
        {
            return null;
        }

        (float x, float y) = Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
        bool hidden = HiddenDataBlocks(State, visible).Contains(ac.Callsign) && !ReferenceEquals(ac, SelectedAircraft);
        SKRect block = hidden ? SKRect.Empty : DataBlockRect(ac);
        return new DrawnAircraft(new SKPoint(x, y), block, AltitudeFiltered: false, Coasting: false, ac.LiveTrafficStale);
    }

    /// <summary>
    /// The aircraft a plain left press at <paramref name="pos"/> selects, or null when it reaches none. Read in the press
    /// handler's order: measuring and a push route's marker take the press first, then a data block, and route drawing keeps it
    /// from the symbols.
    /// </summary>
    internal AircraftModel? PickedAt(Point pos)
    {
        if (IsMeasuring || IsPushMarkerAt(pos))
        {
            return null;
        }

        return FindDataBlockAtPoint(pos) ?? (IsDrawingRoute ? null : FindAircraftAtPoint(pos));
    }

    // The target markers TryBeginPushMarkerDrag starts a drag on: every one but the start.
    private bool IsPushMarkerAt(Point pos) =>
        IsDrawingPushRoute && HasGroundGraph && (PushWaypointMarks is { } marks) && PushMarkersAt(marks, pos).Any(index => index >= 1);
}
