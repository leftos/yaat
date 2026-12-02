using Avalonia;
using Avalonia.Input;
using SkiaSharp;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Airport Editor canvas's Fillet mode: the fillet layer it draws, the corner a left click picks, and the drag of the
/// selected corner's tangent handles along their arms, released as one pin edit.
/// </summary>
public sealed partial class AirportEditorCanvas
{
    // How far along an arm its direction is sampled when a pointer is projected onto it, feet.
    private const double ArmProbeFt = 100;

    private AirportEditorFilletOverlay? _filletOverlay;
    private TangentDrag? _tangentDrag;

    /// <summary>
    /// Raised on the UI thread by a left click in Fillet mode: the corner whose mark is nearest the click, or null for a click
    /// away from every corner, for the window to select it or clear the selection.
    /// </summary>
    public event Action<AirportEditorCornerKey?>? CornerPicked;

    /// <summary>
    /// Raised on the UI thread when a tangent handle drag of the selected corner is released after it moved: the pins on arm
    /// A and arm B, whole feet from the apex, for the window to set as one edit.
    /// </summary>
    public event Action<double, double>? TangentPinsRequested;

    /// <summary>Gets or sets the fillet layer drawn over the map, or null outside Fillet mode; set on the UI thread.</summary>
    internal AirportEditorFilletOverlay? FilletOverlay
    {
        get => _filletOverlay;
        set
        {
            if (!ReferenceEquals(_filletOverlay, value))
            {
                _filletOverlay = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Drops a tangent handle drag in progress with no edit, as Esc does.</summary>
    /// <returns>True when a drag was dropped; false when there was none.</returns>
    public bool CancelTangentDrag()
    {
        if (_tangentDrag is null)
        {
            return false;
        }

        _tangentDrag = null;
        MarkDirty();
        return true;
    }

    // The fillet layer a frame draws: with the drag's handles while a tangent handle is being dragged.
    private AirportEditorFilletOverlay? FilletOverlayForFrame() =>
        ((_tangentDrag is { Moving: true } drag) && (_filletOverlay is { } overlay)) ? overlay with { Drag = drag.View() } : _filletOverlay;

    // A Fillet-mode left press on a tangent handle of the selected corner starts its drag; any other picks a corner.
    private void FilletPressAt(PointerPressedEventArgs e, Point at)
    {
        if (TangentHandleAt(at, TapSize(e.Pointer.Type)) is { } drag)
        {
            _tangentDrag = drag;
            e.Pointer.Capture(this);
            return;
        }

        PickCornerAt(e, at);
    }

    // A Fillet-mode left press picks the corner whose mark is nearest, or nothing.
    private void PickCornerAt(PointerPressedEventArgs e, Point at) =>
        CornerPicked?.Invoke(AirportEditorCornerPick.Nearest(_filletOverlay, Viewport, at, TapSize(e.Pointer.Type)));

    // The handle of the selected corner under the press, as a drag not yet moving; null where the corner has no tangent
    // points or an arm takes no pin.
    private TangentDrag? TangentHandleAt(Point at, Size tap)
    {
        if (
            (_filletOverlay is not { Selected: { } key } overlay)
            || (overlay.Corners.FirstOrDefault(c => c.Key == key) is not { } corner)
            || (corner is not { TangentA: { } a, TangentB: { } b, PinRangeA: not null, PinRangeB: not null })
        )
        {
            return null;
        }

        double reach = Math.Max(AirportEditorHitTest.PointRange, Math.Max(tap.Width, tap.Height));
        foreach ((bool armA, LatLon handle) in (ReadOnlySpan<(bool, LatLon)>)[(true, a), (false, b)])
        {
            SKPoint point = AirportEditorCornerPick.Screen(Viewport, handle);
            if ((Math.Abs(point.X - at.X) <= reach) && (Math.Abs(point.Y - at.Y) <= reach))
            {
                double? otherPin = armA ? overlay.SelectedPinB : overlay.SelectedPinA;
                return new TangentDrag(corner, armA, otherPin, at, tap);
            }
        }

        return null;
    }

    // Past the tap size the handle follows the pointer along its arm's path, held to the arm's pin range.
    private void UpdateTangentDrag(TangentDrag drag, Point at)
    {
        Vector travel = at - drag.PressedAt;
        bool past = (Math.Abs(travel.X) > drag.TapSize.Width / 2) || (Math.Abs(travel.Y) > drag.TapSize.Height / 2);
        if ((!drag.Moving) && (!past))
        {
            return;
        }

        drag.Moving = true;
        drag.DistanceFt = Math.Clamp(FeetAlongArm(Viewport, drag.Corner, drag.ArmA, at), drag.Range.MinFt, drag.Range.MaxFt);
        MarkDirty();
    }

    // The release ends the drag: one pin edit of both arms where it moved, nothing where it stayed within the tap size.
    private bool EndTangentDrag(PointerReleasedEventArgs e)
    {
        if (_tangentDrag is not { } drag)
        {
            return false;
        }

        UpdateTangentDrag(drag, e.GetPosition(this));
        _tangentDrag = null;
        e.Pointer.Capture(null);
        MarkDirty();
        e.Handled = true;
        if (drag.Moving)
        {
            (double a, double b) = drag.Pins();
            TangentPinsRequested?.Invoke(a, b);
        }

        return true;
    }

    /// <summary>
    /// How far along one of a corner's arms from the apex a point lies, feet: the point projected onto the arm's path where
    /// the corner has one, else onto the straight line along the arm's bearing.
    /// </summary>
    /// <param name="viewport">The view the point is in.</param>
    /// <param name="corner">The corner.</param>
    /// <param name="armA">Whether the arm is arm A; else arm B.</param>
    /// <param name="at">The point, in canvas pixels.</param>
    /// <returns>The distance, feet: held to the path where there is one, else negative behind the apex.</returns>
    internal static double FeetAlongArm(MapViewport viewport, AirportEditorFilletCorner corner, bool armA, Point at)
    {
        if ((armA ? corner.ArmPathA : corner.ArmPathB) is not { } path)
        {
            return FeetAlongArm(viewport, corner.Key.Apex, armA ? corner.Key.BearingA : corner.Key.BearingB, at);
        }

        (double lat, double lon) = viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        return FilletArmPath.ProjectFeet(path, new LatLon(lat, lon));
    }

    /// <summary>How far along an arm from the apex a point lies, feet: the point projected onto the arm's centreline.</summary>
    /// <param name="viewport">The view the point is in.</param>
    /// <param name="apex">The corner's apex.</param>
    /// <param name="bearing">The arm's true bearing from the apex, degrees.</param>
    /// <param name="at">The point, in canvas pixels.</param>
    /// <returns>The distance, feet; negative behind the apex.</returns>
    private static double FeetAlongArm(MapViewport viewport, LatLon apex, double bearing, Point at)
    {
        SKPoint origin = AirportEditorCornerPick.Screen(viewport, apex);
        SKPoint ahead = AirportEditorCornerPick.Screen(viewport, AirportEditorCornerPick.AlongArm(apex, bearing, ArmProbeFt));
        double dx = ahead.X - origin.X;
        double dy = ahead.Y - origin.Y;
        double lengthSquared = (dx * dx) + (dy * dy);
        return lengthSquared < 1e-9 ? 0 : ((((at.X - origin.X) * dx) + ((at.Y - origin.Y) * dy)) / lengthSquared) * ArmProbeFt;
    }

    // A whole-foot pin inside the range, or the distance itself for a range narrower than a foot.
    private static double WholeFeetIn(double feet, FilletPinRange range)
    {
        double low = Math.Ceiling(range.MinFt);
        double high = Math.Floor(range.MaxFt);
        return low <= high ? Math.Clamp(Math.Round(feet), low, high) : feet;
    }

    // A press on a tangent handle of the selected corner, on the UI thread: the corner, which arm's handle, the other arm's
    // pin (null when it has none, so its handle mirrors this one), and once it moves, where the handle is along its arm.
    private sealed class TangentDrag(AirportEditorFilletCorner corner, bool armA, double? otherPin, Point pressedAt, Size tapSize)
    {
        public AirportEditorFilletCorner Corner { get; } = corner;

        public bool ArmA { get; } = armA;

        public Point PressedAt { get; } = pressedAt;

        public Size TapSize { get; } = tapSize;

        public bool Moving { get; set; }

        public double DistanceFt { get; set; }

        public FilletPinRange Range => (ArmA ? Corner.PinRangeA : Corner.PinRangeB)!;

        private FilletPinRange OtherRange => (ArmA ? Corner.PinRangeB : Corner.PinRangeA)!;

        // The other arm's handle: its pin, else this distance held to its own range.
        private double? MirrorFt => otherPin is null ? Math.Clamp(DistanceFt, OtherRange.MinFt, OtherRange.MaxFt) : null;

        public AirportEditorTangentDrag View() => new(ArmA, DistanceFt, MirrorFt);

        // Both arms' pins in whole feet, arm A first: the dragged one, and the other's pin or its mirrored distance.
        public (double A, double B) Pins()
        {
            double dragged = WholeFeetIn(DistanceFt, Range);
            double other = otherPin ?? WholeFeetIn(MirrorFt!.Value, OtherRange);
            return ArmA ? (dragged, other) : (other, dragged);
        }
    }
}
