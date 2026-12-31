using Avalonia;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Views.Scope;

// Reads the frame clicks are hit-tested against, so a reported point and a click on it agree.
public sealed partial class ScopeCanvas
{
    /// <summary>What the current frame draws for <paramref name="ac"/>, or null when it draws no track for it.</summary>
    internal DrawnAircraft? DrawnOf(AircraftModel ac) =>
        (CurrentFrame.Tracks.FirstOrDefault(t => ReferenceEquals(t.Aircraft, ac)) is { } track)
            ? new DrawnAircraft(track.Symbol, track.Block.Bounds, track.TargetHidden, EramSymbolState.IsCoasting(ac), track.IsStale)
            : null;

    /// <summary>Whether a list drawn on the canvas is under <paramref name="pos"/>, so a press there takes the list.</summary>
    internal bool IsListAt(Point pos) => CurrentFrame.Rundown.Contains((float)pos.X, (float)pos.Y);

    /// <summary>
    /// The aircraft a plain left press at <paramref name="pos"/> selects or opens a cell or field of, or null when it reaches
    /// none: an armed tool takes the press first. A press that fills the entry selects the track under it too.
    /// </summary>
    internal AircraftModel? PickedAt(Point pos)
    {
        if (IsToolArmed || IsListAt(pos))
        {
            return null;
        }

        ScopeFrame frame = CurrentFrame;
        AircraftModel? hit = HitAt(frame, pos);
        // The entry's fill is read ahead of the indicator cells, as the press ladder reads it.
        if (FillsOnLeftClick?.Invoke(hit?.Callsign) == true)
        {
            return hit;
        }

        return frame.IndicatorPickAt((float)pos.X, (float)pos.Y)?.Aircraft ?? hit;
    }

    // The heading vector, route drawing, measuring and both ring tools (the map's and the TOOLS tray's, which suspends the block
    // gestures): each takes the next left press while armed.
    private bool IsToolArmed =>
        (_headingVector is { ButtonHeld: false })
        || (IsDrawingRoute && !IsMeasuringHere)
        || (IsMeasuring && (EntryTakesMeasurePress?.Invoke() != true))
        || IsPlacingRangeRing
        || IsBlockGestureSuspended;
}
