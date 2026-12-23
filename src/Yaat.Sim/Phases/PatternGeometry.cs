using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases;

/// <summary>
/// Direction of the traffic pattern relative to the runway.
/// Left pattern: all turns are left. Right pattern: all turns are right.
/// </summary>
public enum PatternDirection
{
    Left,
    Right,
}

/// <summary>
/// Computed waypoints for a standard rectangular traffic pattern.
/// All positions are lat/lon. Pattern is computed from runway info,
/// aircraft category, and pattern direction.
/// </summary>
public sealed class PatternWaypoints
{
    /// <summary>Departure end of the runway the upwind flies out on: the upwind's lateral-offset reference point.</summary>
    public double DepartureEndLat { get; init; }
    public double DepartureEndLon { get; init; }

    /// <summary>Point where the crosswind turn begins: the upwind's end, or on a runway transition the point on the pattern
    /// runway's centerline abeam the farther departure end.</summary>
    public double CrosswindTurnLat { get; init; }
    public double CrosswindTurnLon { get; init; }

    /// <summary>Start of downwind leg (offset from crosswind turn point).</summary>
    public double DownwindStartLat { get; init; }
    public double DownwindStartLon { get; init; }

    /// <summary>Abeam the threshold on downwind.</summary>
    public double DownwindAbeamLat { get; init; }
    public double DownwindAbeamLon { get; init; }

    /// <summary>Point where base turn begins (past abeam by base extension).</summary>
    public double BaseTurnLat { get; init; }
    public double BaseTurnLon { get; init; }

    /// <summary>Runway threshold (end of final approach).</summary>
    public double ThresholdLat { get; init; }
    public double ThresholdLon { get; init; }

    /// <summary>Headings for each leg.</summary>
    public TrueHeading UpwindHeading { get; init; }
    public TrueHeading CrosswindHeading { get; init; }
    public TrueHeading DownwindHeading { get; init; }
    public TrueHeading BaseHeading { get; init; }
    public TrueHeading FinalHeading { get; init; }

    /// <summary>Pattern altitude MSL.</summary>
    public double PatternAltitude { get; init; }

    /// <summary>
    /// Resolved downwind offset (nm) for this pattern — the authored/command size after deconfliction,
    /// or the per-category default. Descent-profile math (downwind/base) must use this, not the bare
    /// category default, so a resized pattern descends on the correct geometry.
    /// </summary>
    public double PatternSizeNm { get; init; }

    /// <summary>Pattern direction (left or right turns).</summary>
    public PatternDirection Direction { get; init; }

    /// <summary>Downwind speed of a compressed circuit (kt). Null marks a normal circuit, older snapshots included.</summary>
    public double? CompressedDownwindSpeedKts { get; init; }

    /// <summary>Base speed of a compressed circuit (kt); null on a normal circuit.</summary>
    public double? CompressedBaseSpeedKts { get; init; }

    /// <summary>Turn rate of a compressed circuit (deg/s); null on a normal circuit.</summary>
    public double? CompressedTurnRateDegPerSec { get; init; }

    /// <summary>
    /// The runway this circuit crosses because the type could not be compressed clear of it; null otherwise. Read when the
    /// circuit is first built, so it is not carried in snapshots.
    /// </summary>
    public PatternRunwayCrossing? RunwayCrossing { get; init; }

    /// <summary>A copy of these waypoints with the same geometry, flown at <paramref name="patternAltitudeFt"/>.</summary>
    /// <param name="patternAltitudeFt">The copy's pattern altitude (feet MSL).</param>
    public PatternWaypoints WithPatternAltitude(double patternAltitudeFt) =>
        new()
        {
            DepartureEndLat = DepartureEndLat,
            DepartureEndLon = DepartureEndLon,
            CrosswindTurnLat = CrosswindTurnLat,
            CrosswindTurnLon = CrosswindTurnLon,
            DownwindStartLat = DownwindStartLat,
            DownwindStartLon = DownwindStartLon,
            DownwindAbeamLat = DownwindAbeamLat,
            DownwindAbeamLon = DownwindAbeamLon,
            BaseTurnLat = BaseTurnLat,
            BaseTurnLon = BaseTurnLon,
            ThresholdLat = ThresholdLat,
            ThresholdLon = ThresholdLon,
            UpwindHeading = UpwindHeading,
            CrosswindHeading = CrosswindHeading,
            DownwindHeading = DownwindHeading,
            BaseHeading = BaseHeading,
            FinalHeading = FinalHeading,
            PatternAltitude = patternAltitudeFt,
            PatternSizeNm = PatternSizeNm,
            Direction = Direction,
            CompressedDownwindSpeedKts = CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = CompressedTurnRateDegPerSec,
            RunwayCrossing = RunwayCrossing,
        };

    /// <summary>
    /// A copy of these waypoints whose upwind's ground track runs to <paramref name="departureEnd"/> (the leg's
    /// lateral-offset reference), that turns crosswind at <paramref name="crosswindTurn"/> and joins the downwind at
    /// <paramref name="downwindStart"/>; the arrival legs, size, speeds and turn rate are unchanged. The two upwind points
    /// differ only on a runway transition, where the upwind stays on the flown runway's centerline while the turn is
    /// anchored on the pattern runway's.
    /// </summary>
    public PatternWaypoints WithTransitionGeometry(LatLon departureEnd, LatLon crosswindTurn, LatLon downwindStart) =>
        new()
        {
            DepartureEndLat = departureEnd.Lat,
            DepartureEndLon = departureEnd.Lon,
            CrosswindTurnLat = crosswindTurn.Lat,
            CrosswindTurnLon = crosswindTurn.Lon,
            DownwindStartLat = downwindStart.Lat,
            DownwindStartLon = downwindStart.Lon,
            DownwindAbeamLat = DownwindAbeamLat,
            DownwindAbeamLon = DownwindAbeamLon,
            BaseTurnLat = BaseTurnLat,
            BaseTurnLon = BaseTurnLon,
            ThresholdLat = ThresholdLat,
            ThresholdLon = ThresholdLon,
            UpwindHeading = UpwindHeading,
            CrosswindHeading = CrosswindHeading,
            DownwindHeading = DownwindHeading,
            BaseHeading = BaseHeading,
            FinalHeading = FinalHeading,
            PatternAltitude = PatternAltitude,
            PatternSizeNm = PatternSizeNm,
            Direction = Direction,
            CompressedDownwindSpeedKts = CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = CompressedTurnRateDegPerSec,
            RunwayCrossing = RunwayCrossing,
        };

    /// <summary>A copy of these waypoints with the same geometry, flown at the speeds and turn rate of <paramref name="circuit"/>.</summary>
    public PatternWaypoints WithCompressionOf(PatternWaypoints circuit) =>
        new()
        {
            DepartureEndLat = DepartureEndLat,
            DepartureEndLon = DepartureEndLon,
            CrosswindTurnLat = CrosswindTurnLat,
            CrosswindTurnLon = CrosswindTurnLon,
            DownwindStartLat = DownwindStartLat,
            DownwindStartLon = DownwindStartLon,
            DownwindAbeamLat = DownwindAbeamLat,
            DownwindAbeamLon = DownwindAbeamLon,
            BaseTurnLat = BaseTurnLat,
            BaseTurnLon = BaseTurnLon,
            ThresholdLat = ThresholdLat,
            ThresholdLon = ThresholdLon,
            UpwindHeading = UpwindHeading,
            CrosswindHeading = CrosswindHeading,
            DownwindHeading = DownwindHeading,
            BaseHeading = BaseHeading,
            FinalHeading = FinalHeading,
            PatternAltitude = PatternAltitude,
            PatternSizeNm = PatternSizeNm,
            Direction = Direction,
            CompressedDownwindSpeedKts = circuit.CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = circuit.CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = circuit.CompressedTurnRateDegPerSec,
            RunwayCrossing = null,
        };

    public PatternWaypointsDto ToSnapshot() =>
        new()
        {
            DepartureEndLat = DepartureEndLat,
            DepartureEndLon = DepartureEndLon,
            CrosswindTurnLat = CrosswindTurnLat,
            CrosswindTurnLon = CrosswindTurnLon,
            DownwindStartLat = DownwindStartLat,
            DownwindStartLon = DownwindStartLon,
            DownwindAbeamLat = DownwindAbeamLat,
            DownwindAbeamLon = DownwindAbeamLon,
            BaseTurnLat = BaseTurnLat,
            BaseTurnLon = BaseTurnLon,
            ThresholdLat = ThresholdLat,
            ThresholdLon = ThresholdLon,
            UpwindHeadingDeg = UpwindHeading.Degrees,
            CrosswindHeadingDeg = CrosswindHeading.Degrees,
            DownwindHeadingDeg = DownwindHeading.Degrees,
            BaseHeadingDeg = BaseHeading.Degrees,
            FinalHeadingDeg = FinalHeading.Degrees,
            PatternAltitudeFt = PatternAltitude,
            PatternSizeNm = PatternSizeNm,
            Direction = (int)Direction,
            CompressedDownwindSpeedKts = CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = CompressedTurnRateDegPerSec,
        };

    public static PatternWaypoints FromSnapshot(PatternWaypointsDto dto)
    {
        // Infer Direction from geometry when the snapshot predates the
        // Direction field: signed cross-track of the downwind abeam from the
        // threshold along the landing heading is positive for a right pattern
        // and negative for a left pattern.
        PatternDirection direction;
        if (dto.Direction is { } explicitDir)
        {
            direction = (PatternDirection)explicitDir;
        }
        else
        {
            double cross = GeoMath.SignedCrossTrackDistanceNmRaw(
                dto.DownwindAbeamLat,
                dto.DownwindAbeamLon,
                dto.ThresholdLat,
                dto.ThresholdLon,
                dto.FinalHeadingDeg
            );
            direction = cross >= 0 ? PatternDirection.Right : PatternDirection.Left;
        }

        return new PatternWaypoints
        {
            DepartureEndLat = dto.DepartureEndLat,
            DepartureEndLon = dto.DepartureEndLon,
            CrosswindTurnLat = dto.CrosswindTurnLat,
            CrosswindTurnLon = dto.CrosswindTurnLon,
            DownwindStartLat = dto.DownwindStartLat,
            DownwindStartLon = dto.DownwindStartLon,
            DownwindAbeamLat = dto.DownwindAbeamLat,
            DownwindAbeamLon = dto.DownwindAbeamLon,
            BaseTurnLat = dto.BaseTurnLat,
            BaseTurnLon = dto.BaseTurnLon,
            ThresholdLat = dto.ThresholdLat,
            ThresholdLon = dto.ThresholdLon,
            UpwindHeading = TrueHeading.FromSnapshot(dto.UpwindHeadingDeg),
            CrosswindHeading = TrueHeading.FromSnapshot(dto.CrosswindHeadingDeg),
            DownwindHeading = TrueHeading.FromSnapshot(dto.DownwindHeadingDeg),
            BaseHeading = TrueHeading.FromSnapshot(dto.BaseHeadingDeg),
            FinalHeading = TrueHeading.FromSnapshot(dto.FinalHeadingDeg),
            PatternAltitude = dto.PatternAltitudeFt ?? 0,
            // Older snapshots predate the explicit size: derive it from geometry — the perpendicular
            // offset of the downwind abeam point from the threshold along the landing heading.
            PatternSizeNm =
                dto.PatternSizeNm
                ?? Math.Abs(
                    GeoMath.SignedCrossTrackDistanceNmRaw(
                        dto.DownwindAbeamLat,
                        dto.DownwindAbeamLon,
                        dto.ThresholdLat,
                        dto.ThresholdLon,
                        dto.FinalHeadingDeg
                    )
                ),
            Direction = direction,
            CompressedDownwindSpeedKts = dto.CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = dto.CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = dto.CompressedTurnRateDegPerSec,
        };
    }
}

/// <summary>
/// The inputs of a pattern's geometry: the runway and the aircraft it is for, the wind its planning speeds carry, and the
/// controller's and the airport's instructions.
/// </summary>
/// <param name="Runway">The pattern runway.</param>
/// <param name="Category">The aircraft's category, which sizes the pattern and its climb and descent profile.</param>
/// <param name="AircraftType">
/// ICAO type designator of the aircraft the pattern is built for — sizes the flyability floor from the type's actual leg
/// speeds (falls back to category speeds when unknown).
/// </param>
/// <param name="WindSpeedKt">
/// Wind speed (kt) at the aircraft, used to inflate the floor's planning speeds; pass
/// <see cref="AircraftState.WindSpeedKts"/> (0 when no weather is loaded).
/// </param>
/// <param name="Direction">Left or right turns.</param>
public sealed record PatternGeometryRequest(
    RunwayInfo Runway,
    AircraftCategory Category,
    string AircraftType,
    double WindSpeedKt,
    PatternDirection Direction
)
{
    /// <summary>The PSIZE or authored pattern width (nm), flown down to the compressed floor; null for the category default.</summary>
    public required double? SizeOverrideNm { get; init; }

    /// <summary>A controller-assigned pattern altitude (feet MSL), which outranks the airport's and the category's.</summary>
    public required double? AltitudeOverrideFt { get; init; }

    /// <summary>The airport's runways, which the circuit is deconflicted off and compressed clear of.</summary>
    public required IReadOnlyList<RunwayInfo>? AirportRunways { get; init; }

    /// <summary>
    /// The same ground runway <see cref="PatternGeometry.ResolveAuthoredOverrides"/> takes, used here for the published
    /// threshold displacement. Null when no airport map is loaded, in which case the pattern is built to the pavement threshold.
    /// </summary>
    public required GroundRunway? AuthoredRunway { get; init; }

    /// <summary>The room's active runways; an airport that names none counts every runway.</summary>
    public required ActiveRunways ActiveRunways { get; init; }

    /// <summary>The PSIZE and controller speed that bound compression.</summary>
    public required PatternCommanded Commanded { get; init; }
}

/// <summary>
/// Computes traffic pattern waypoints from runway geometry and aircraft category.
/// </summary>
public static class PatternGeometry
{
    private static readonly ILogger Log = SimLog.CreateLogger("PatternGeometry");

    /// <summary>Minimum pattern size (NM) — below this, deconfliction is skipped.</summary>
    public const double MinPatternSizeNm = 0.4;

    /// <summary>Buffer distance (NM) from downwind track to neighboring runway centerline.</summary>
    public const double RunwayBufferNm = 0.15;

    /// <summary>
    /// Infers the VFR pattern direction from a runway's L/R suffix when a parallel sibling exists.
    /// 28R with 28L present → Right; 28L with 28R present → Left. Returns null for single runways,
    /// center parallels (28C), or when no parallel sibling exists, leaving the caller to fall back to
    /// left traffic (AIM 4-3-3.3).
    ///
    /// This is a convention, not a rule: right patterns aren't charted at towered fields (AIM 4-3-3
    /// note 3), so the tower assigns the side and there is nothing to look up. Parallels are lettered
    /// left-to-right as seen from the approach (AIM 4-3-6 note 1), so sending each runway's pattern
    /// outboard is the guess that keeps the two circuits from overlapping. Only reached when neither
    /// the controller's stated intent nor the aircraft's own flown legs name a side.
    /// </summary>
    public static PatternDirection? InferDefaultPatternDirection(RunwayInfo? runway)
    {
        if (runway is null)
        {
            return null;
        }

        (string? number, char? suffix) = SplitDesignator(runway.Designator);
        if ((suffix is not ('L' or 'R')) || (number is null))
        {
            return null;
        }

        // GetRunways returns one entry per physical runway; the active Designator
        // can be either End1 or End2 (whichever was loaded as the default). Check
        // both ends to find the sibling.
        IReadOnlyList<RunwayInfo> siblings = NavigationDatabase.Instance.GetRunways(runway.AirportId);
        char siblingSuffix = suffix == 'L' ? 'R' : 'L';
        bool hasSibling = false;
        foreach (RunwayInfo rwy in siblings)
        {
            (string? end1Num, char? end1Sfx) = SplitDesignator(rwy.Id.End1);
            (string? end2Num, char? end2Sfx) = SplitDesignator(rwy.Id.End2);
            if (((end1Num == number) && (end1Sfx == siblingSuffix)) || ((end2Num == number) && (end2Sfx == siblingSuffix)))
            {
                hasSibling = true;
                break;
            }
        }

        if (!hasSibling)
        {
            return null;
        }

        return suffix == 'R' ? PatternDirection.Right : PatternDirection.Left;
    }

    private static (string? Number, char? Suffix) SplitDesignator(string designator)
    {
        if (string.IsNullOrEmpty(designator))
        {
            return (null, null);
        }

        char last = designator[^1];
        if (last is 'L' or 'R' or 'C')
        {
            return (designator[..^1], last);
        }

        return (designator, null);
    }

    /// <summary>
    /// Compose pattern size and altitude overrides from a command-issued override (e.g. TPA/PSIZE)
    /// and the airport-authored runway data. Command override wins; data fills in when no command
    /// override is set; otherwise the caller passes nulls and PatternGeometry.Compute falls back
    /// to the per-category default.
    ///
    /// Authored <see cref="GroundRunway.PatternAltitudeAglFt"/> is the airport's *established*
    /// pattern altitude (feet AGL above field elevation) — the value the AIM 4-3-3.a category
    /// rule is applied to, not a verbatim replacement: turbine aircraft fly 500 ft above it
    /// (AIM 4-3-3.a.2 — of the clause's two figures, "established + 500" is read as the
    /// general rule and "1,500 AGL" as its value at a standard 1,000 ft field; where a field
    /// authors a low pattern the +500 keeps the turbine spread over the light traffic rather
    /// than pushed into the airspace the low pattern exists to avoid), helicopters stay at or
    /// below their absolute 500 AGL (AIM 4-3-3.a.3 — when a field authors below 500 the
    /// helicopter ends up co-altitude with the aeroplane pattern, the accepted degenerate
    /// case; a fixed 500 would put it above them, which is worse), and props fly it as
    /// published. A command override is a controller instruction and wins verbatim for every
    /// category — unlike the pattern-size flyability floor, every altitude is flyable, so
    /// there is no clamp here.
    /// </summary>
    public static (double? SizeNm, double? AltitudeMslFt) ResolveAuthoredOverrides(
        RunwayInfo runway,
        GroundRunway? authoredRunway,
        AircraftCategory category,
        double? commandSizeNm,
        double? commandAltitudeMslFt
    )
    {
        double? size = commandSizeNm ?? authoredRunway?.PatternSizeNm;
        double? alt = commandAltitudeMslFt;
        if ((alt is null) && (authoredRunway?.PatternAltitudeAglFt is double agl))
        {
            double effectiveAgl = category switch
            {
                AircraftCategory.Jet or AircraftCategory.Turboprop => agl + 500,
                AircraftCategory.Helicopter => Math.Min(CategoryPerformance.PatternAltitudeAgl(AircraftCategory.Helicopter), agl),
                AircraftCategory.Piston => agl,
                // Any future category defaults turbine-side, matching CategoryPerformance.PatternAltitudeAgl's default.
                _ => agl + 500,
            };
            alt = runway.AirportElevationFt + effectiveAgl;
        }
        return (size, alt);
    }

    /// <summary>
    /// Minimum flyable pattern width (nm) for the given aircraft: the downwind→base and
    /// base→final turns each consume one turn radius of lateral room, so a pattern narrower
    /// than r(downwind speed) + r(base speed) cannot roll out on the final approach course —
    /// the aircraft is geometrically forced through it (and onto a close parallel's final;
    /// AIM FIG 4-3-3 key 7 prohibits exactly that track). Speeds are the per-type leg speeds
    /// inflated by the local wind — a partial allowance (not a worst-case bound) for the
    /// ground-speed-anticipated turns (see <see cref="BasePhase.TurnRadiusNm"/>) widening on
    /// the tailwind-quartering side.
    ///
    /// The calm-wind floor exceeds <see cref="CategoryPerformance.PatternSizeNm"/> for Jet
    /// (~1.96 vs 1.5) and Turboprop (~1.11 vs 1.0) at category speeds, so those defaults are
    /// effectively sizeRatio anchors for the base-extension scaling — the floor is the width
    /// actually flown.
    /// </summary>
    public static double MinFlyablePatternSizeNm(string aircraftType, AircraftCategory category, double windSpeedKt)
    {
        double downwindKt = AircraftPerformance.DownwindSpeed(aircraftType, category) + windSpeedKt;
        double baseKt = AircraftPerformance.BaseSpeed(aircraftType, category) + windSpeedKt;
        return BasePhase.TurnRadiusNm(downwindKt, category) + BasePhase.TurnRadiusNm(baseKt, category);
    }

    /// <summary>The waypoints of <paramref name="request"/>'s circuit.</summary>
    public static PatternWaypoints Compute(PatternGeometryRequest request) =>
        // Departure end of runway. Deliberately the pavement end, not a displaced-threshold-derived
        // point: the crosswind turn is a *departure* geometry anchor (AIM 4-3-2, "beyond the departure
        // end"), and pre-threshold pavement is available for takeoff in either direction
        // (AIM 2-3-3.h.2). Only the arrival side of the pattern moves with the displacement.
        ComputeCore(request, new LatLon(request.Runway.EndLatitude, request.Runway.EndLongitude));

    /// <summary>
    /// The point a climb-out on <paramref name="flownRunway"/> turns crosswind at on its way into <paramref name="patternRunway"/>'s
    /// circuit: whichever departure end lies farther along the pattern runway's heading (the runway's own end when they are one),
    /// so the turn waits until both ends are behind (AIM 4-3-2) — except for a parallel pair whose farther end is the flown
    /// runway's, where it is that end's abeam point on the pattern runway's extended centerline. A parallel transition anchors on
    /// the pattern centerline because the flown runway's own end is displaced by the spacing, which would fly the downwind back
    /// over the pattern runway's departure path (AIM 4-3-3 FIG 4-3-3 key 8); the pattern runway's own end already sits on that
    /// centerline, and a crossing pair's climb-out flies the flown runway's heading past its own end.
    /// </summary>
    public static LatLon TransitionDepartureEnd(RunwayInfo flownRunway, RunwayInfo patternRunway)
    {
        var patternThreshold = new LatLon(patternRunway.ThresholdLatitude, patternRunway.ThresholdLongitude);
        var flownEnd = new LatLon(flownRunway.EndLatitude, flownRunway.EndLongitude);
        var patternEnd = new LatLon(patternRunway.EndLatitude, patternRunway.EndLongitude);
        double flownAlong = GeoMath.AlongTrackDistanceNm(flownEnd, patternThreshold, patternRunway.TrueHeading);
        double patternAlong = GeoMath.AlongTrackDistanceNm(patternEnd, patternThreshold, patternRunway.TrueHeading);
        bool flownFarther = flownAlong > patternAlong;
        if (!flownFarther || !RunwayGeometry.AreParallelRunways(flownRunway, patternRunway))
        {
            return flownFarther ? flownEnd : patternEnd;
        }

        (double Lat, double Lon) abeam = GeoMath.ProjectPoint(patternThreshold.Lat, patternThreshold.Lon, patternRunway.TrueHeading, flownAlong);
        return new LatLon(abeam.Lat, abeam.Lon);
    }

    /// <summary>
    /// Pattern geometry for an aircraft transitioning from <paramref name="flownRunway"/>'s upwind
    /// onto <paramref name="patternRunway"/>'s pattern: identical to
    /// <see cref="Compute"/>
    /// for the pattern runway, except that the crosswind turn is anchored at
    /// <see cref="TransitionDepartureEnd"/> — on the pattern runway's centerline, past both runways' departure ends.
    ///
    /// AIM 4-3-2 commences the crosswind turn beyond the departure end of the runway; for a runway
    /// switch the aircraft has to clear <em>both</em> departure ends before turning, or the turn
    /// carries it back over the runway it is leaving (or over the one it is joining). Everything
    /// downstream of the turn point — the downwind start, and therefore the crosswind leg's target —
    /// follows from it, which is why the anchor sits on the pattern runway's centerline: the downwind
    /// then starts one pattern width from that centerline at any runway spacing.
    /// </summary>
    /// <param name="flownRunway">The runway the aircraft climbs out on.</param>
    /// <param name="patternRunway">The runway whose circuit it joins.</param>
    /// <param name="patternWaypoints">
    /// That circuit, already resolved: the transition flies its size, speeds and turn rate, so compression is decided once.
    /// </param>
    public static PatternWaypoints ComputeTransition(RunwayInfo flownRunway, RunwayInfo patternRunway, PatternWaypoints patternWaypoints)
    {
        LatLon crosswindTurn = TransitionDepartureEnd(flownRunway, patternRunway);
        (double Lat, double Lon) downwindStart = GeoMath.ProjectPoint(
            crosswindTurn.Lat,
            crosswindTurn.Lon,
            patternWaypoints.CrosswindHeading,
            patternWaypoints.PatternSizeNm
        );
        // The upwind's own ground track is the flown runway's: its lateral-offset (OFL/OFR) reference and its entry
        // point stay on the centerline the aircraft is climbing out on, not the pattern runway's.
        var flownDepartureEnd = new LatLon(flownRunway.EndLatitude, flownRunway.EndLongitude);
        return patternWaypoints.WithTransitionGeometry(flownDepartureEnd, crosswindTurn, new LatLon(downwindStart.Lat, downwindStart.Lon));
    }

    /// <summary>
    /// Along-track distance (nm) of the downwind leg's midfield point, measured from the landing
    /// threshold along the downwind heading — the axis <see cref="Pattern.DownwindPhase"/> measures
    /// every trigger on. Midfield is the midpoint between the downwind start (abeam the departure
    /// end) and the abeam-the-threshold point, which is exactly the point
    /// <see cref="Pattern.MidfieldCrossingPhase"/> steers to. Note the abeam point itself sits at
    /// along-track ≈ 0 — it is projected perpendicular from the threshold — so half its along-track
    /// is the threshold, not midfield.
    /// </summary>
    public static double MidfieldAlongTrackNm(PatternWaypoints waypoints) =>
        GeoMath.AlongTrackDistanceNm(
            new LatLon(
                (waypoints.DownwindStartLat + waypoints.DownwindAbeamLat) / 2.0,
                (waypoints.DownwindStartLon + waypoints.DownwindAbeamLon) / 2.0
            ),
            new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
            waypoints.DownwindHeading
        );

    private static PatternWaypoints ComputeCore(PatternGeometryRequest request, LatLon departureEnd)
    {
        RunwayInfo runway = request.Runway;
        TrueHeading rwyHdg = runway.TrueHeading;

        // Turn offset: +90 for left pattern, -90 for right pattern
        double turnOffset = request.Direction == PatternDirection.Left ? -90.0 : 90.0;

        TrueHeading upwindHdg = rwyHdg;
        var crosswindHdg = new TrueHeading(rwyHdg.Degrees + turnOffset);
        TrueHeading downwindHdg = rwyHdg.ToReciprocal();
        var baseHdg = new TrueHeading(downwindHdg.Degrees + turnOffset);
        TrueHeading finalHdg = rwyHdg;

        // The landing threshold anchors everything the arrival flies to — downwind abeam, the base turn,
        // and the final's aim point. A displaced threshold moves all three downfield with it.
        LatLon threshold = LandingThreshold.Resolve(runway, request.AuthoredRunway);

        PatternCompressionResult resolved = ResolveSize(
            new PatternCompressionRequest(runway, departureEnd, threshold, request.Direction)
            {
                Category = request.Category,
                AircraftType = request.AircraftType,
                WindSpeedKt = request.WindSpeedKt,
                Legs = PatternCompression.Legs(request.AircraftType, request.Category, request.WindSpeedKt),
                Commanded = request.Commanded,
                AirportRunways = request.AirportRunways,
                ActiveRunways = request.ActiveRunways,
            },
            request.SizeOverrideNm
        );
        double patternSize = resolved.SizeNm;
        CompressedLegs? legs = resolved.Legs;
        double defaultSize = CategoryPerformance.PatternSizeNm(request.Category);

        // The base extension scales proportionally with pattern size (a smaller pattern has a tighter
        // base leg). The crosswind turn, by contrast, is anchored at the runway's departure end (DER):
        // the upwind length is governed by runway geometry, not pattern size. AIM 4-3-2 commences the
        // crosswind turn beyond the departure end of the runway within 300 ft of pattern altitude —
        // UpwindPhase enforces that gate, so a smaller pattern keeps the same at-the-DER upwind.
        double baseExt = legs is null
            ? CategoryPerformance.BaseExtensionNm(request.Category) * (patternSize / defaultSize)
            : CompressedBaseExtensionNm(request.Category, patternSize);
        double patternAltAgl = CategoryPerformance.PatternAltitudeAgl(request.Category);
        double patternAlt = request.AltitudeOverrideFt ?? (runway.AirportElevationFt + patternAltAgl);

        // Crosswind turn point: at the departure end anchor the caller supplied.
        (double Lat, double Lon) crosswindTurn = (departureEnd.Lat, departureEnd.Lon);

        // Downwind start: crosswind turn + offset perpendicular to runway
        (double Lat, double Lon) downwindStart = GeoMath.ProjectPoint(crosswindTurn.Lat, crosswindTurn.Lon, crosswindHdg, patternSize);

        // Downwind abeam: threshold offset perpendicular
        (double Lat, double Lon) downwindAbeam = GeoMath.ProjectPoint(threshold.Lat, threshold.Lon, crosswindHdg, patternSize);

        // Base turn point: downwind abeam + extension along downwind heading
        (double Lat, double Lon) baseTurn = GeoMath.ProjectPoint(downwindAbeam.Lat, downwindAbeam.Lon, downwindHdg, baseExt);

        return new PatternWaypoints
        {
            DepartureEndLat = departureEnd.Lat,
            DepartureEndLon = departureEnd.Lon,
            CrosswindTurnLat = crosswindTurn.Lat,
            CrosswindTurnLon = crosswindTurn.Lon,
            DownwindStartLat = downwindStart.Lat,
            DownwindStartLon = downwindStart.Lon,
            DownwindAbeamLat = downwindAbeam.Lat,
            DownwindAbeamLon = downwindAbeam.Lon,
            BaseTurnLat = baseTurn.Lat,
            BaseTurnLon = baseTurn.Lon,
            ThresholdLat = threshold.Lat,
            ThresholdLon = threshold.Lon,
            UpwindHeading = upwindHdg,
            CrosswindHeading = crosswindHdg,
            DownwindHeading = downwindHdg,
            BaseHeading = baseHdg,
            FinalHeading = finalHdg,
            PatternAltitude = patternAlt,
            PatternSizeNm = patternSize,
            Direction = request.Direction,
            CompressedDownwindSpeedKts = legs?.DownwindKts,
            CompressedBaseSpeedKts = legs?.BaseKts,
            CompressedTurnRateDegPerSec = legs?.TurnRateDegPerSec,
            RunwayCrossing = resolved.Crossing,
        };
    }

    /// <summary>
    /// The width a circuit flies and the compression it flies at: the requested size (PSIZE or authored, else the category
    /// default), shrunk off a neighbouring runway's midpoint, held at the flyability floor, then compressed where the floor
    /// still crosses another active runway.
    /// </summary>
    private static PatternCompressionResult ResolveSize(PatternCompressionRequest request, double? sizeOverrideNm)
    {
        AircraftCategory category = request.Category;
        double patternSize = sizeOverrideNm ?? CategoryPerformance.PatternSizeNm(category);

        // A PSIZE is flown as told, over a neighbouring runway included, down to the compressed floor. A caller that builds the
        // circuit at its own size (a follower joining a lead's circuit) passes no override, and then the standing PSIZE does not
        // apply.
        bool explicitSize = request.Commanded.SizeIsExplicit && (sizeOverrideNm is not null);
        if (!explicitSize)
        {
            patternSize = ApplyRunwayDeconfliction(request.Runway, request.Direction, patternSize, request.AirportRunways);
        }

        // Flyability floor at the normal speeds — wins over the category default, authored sizes and the deconfliction shrink:
        // an unflyable width overshoots the final onto whatever lies beyond it (issue #412: a PAY3 forced through OAK 28L's
        // authored 0.5 nm pattern onto the parallel 28R final). Only compression, at its slower speeds and steeper turn, flies
        // under it. AIM 4-3-3.b: pattern size varies with aircraft performance.
        double floorNm = MinFlyablePatternSizeNm(request.AircraftType, category, request.WindSpeedKt);
        double requestedSize = patternSize;
        if (!explicitSize && (patternSize < floorNm))
        {
            patternSize = floorNm;
        }

        PatternCompressionResult resolved =
            request.Commanded.NeverCompresses ? new PatternCompressionResult(Math.Max(patternSize, floorNm), null, null)
            : explicitSize ? PatternCompression.ResolveExplicit(patternSize, floorNm, request.Legs, request.Commanded)
            : PatternCompression.Resolve(request, patternSize);

        if (resolved.SizeNm > requestedSize)
        {
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.PatternForWidenedFromNmTo(request.Runway.Designator, requestedSize, request.AircraftType, resolved.SizeNm, request.WindSpeedKt);
            }
        }

        return resolved;
    }

    /// <summary>Base extension of a compressed pattern: scaled with its size, never under the type's shortest final.</summary>
    internal static double CompressedBaseExtensionNm(AircraftCategory category, double patternSizeNm)
    {
        double scaled = CategoryPerformance.BaseExtensionNm(category) * (patternSizeNm / CategoryPerformance.PatternSizeNm(category));
        return Math.Max(scaled, CategoryPerformance.MinShortApproachFinalNm(category));
    }

    /// <summary>
    /// Shrink pattern size if the downwind leg would encroach on another runway.
    /// Returns the (possibly reduced) pattern size. Skips deconfliction when:
    /// same physical runway, runways that physically cross (centerlines intersect
    /// within their surfaces), other runway on wrong side, or too close to adjust
    /// (below minimum floor).
    /// </summary>
    private static double ApplyRunwayDeconfliction(
        RunwayInfo runway,
        PatternDirection direction,
        double patternSize,
        IReadOnlyList<RunwayInfo>? airportRunways
    )
    {
        if (airportRunways is null || airportRunways.Count <= 1)
        {
            return patternSize;
        }

        double result = patternSize;

        foreach (RunwayInfo other in airportRunways)
        {
            // Skip the same physical runway
            if (other.Id == runway.Id)
            {
                continue;
            }

            // Skip runways that physically cross — their centerlines intersect
            // within the actual runway surfaces, making avoidance impossible
            if (RunwaysCross(runway, other))
            {
                continue;
            }

            // Compute perpendicular distance from the pattern runway centerline to
            // the other runway's midpoint. SignedCrossTrackDistanceNm along the runway
            // heading gives the signed offset: positive = right of centerline, negative = left.
            double otherMidLat = (other.Lat1 + other.Lat2) / 2.0;
            double otherMidLon = (other.Lon1 + other.Lon2) / 2.0;

            double signedPerp = GeoMath.SignedCrossTrackDistanceNm(
                otherMidLat,
                otherMidLon,
                runway.ThresholdLatitude,
                runway.ThresholdLongitude,
                runway.TrueHeading
            );

            // For left pattern, the pattern side is LEFT (negative cross-track).
            // For right pattern, the pattern side is RIGHT (positive cross-track).
            // Flip sign so positive always means "on the pattern side".
            double crossTrackDist = direction == PatternDirection.Left ? -signedPerp : signedPerp;

            // Positive = on the pattern side, negative = opposite side — no conflict
            if (crossTrackDist <= 0)
            {
                continue;
            }

            // Check if the downwind track would encroach on this runway
            if (crossTrackDist < result + RunwayBufferNm)
            {
                double newSize = crossTrackDist - RunwayBufferNm;

                // If we can't fit a viable pattern, skip deconfliction entirely
                if (newSize < MinPatternSizeNm)
                {
                    continue;
                }

                result = Math.Min(result, newSize);
            }
        }

        return result;
    }

    /// <summary>
    /// Returns true if two runways physically cross — their centerline segments
    /// intersect within both runway surfaces. Converging runways that meet beyond
    /// their endpoints do NOT count as crossing.
    /// </summary>
    public static bool RunwaysCross(RunwayInfo a, RunwayInfo b) =>
        // Use line segment intersection test on the two centerlines.
        // Each runway is a segment from (Lat1,Lon1) to (Lat2,Lon2).
        SegmentsIntersect(a.Lat1, a.Lon1, a.Lat2, a.Lon2, b.Lat1, b.Lon1, b.Lat2, b.Lon2);

    /// <summary>
    /// Tests whether two line segments (p1→p2 and p3→p4) intersect.
    /// Uses the cross-product orientation method.
    /// </summary>
    internal static bool SegmentsIntersect(double p1x, double p1y, double p2x, double p2y, double p3x, double p3y, double p4x, double p4y)
    {
        double d1 = CrossProduct(p3x, p3y, p4x, p4y, p1x, p1y);
        double d2 = CrossProduct(p3x, p3y, p4x, p4y, p2x, p2y);
        double d3 = CrossProduct(p1x, p1y, p2x, p2y, p3x, p3y);
        double d4 = CrossProduct(p1x, p1y, p2x, p2y, p4x, p4y);

        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
        {
            return true;
        }

        // Collinear overlap cases — treat as non-crossing for pattern purposes
        return false;
    }

    /// <summary>
    /// 2D cross product of vectors (b-a) and (c-a).
    /// Positive = c is left of a→b, negative = right, zero = collinear.
    /// </summary>
    private static double CrossProduct(double ax, double ay, double bx, double by, double cx, double cy) =>
        ((bx - ax) * (cy - ay)) - ((by - ay) * (cx - ax));
}

internal static partial class PatternGeometryLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Pattern for {Runway} widened from {Requested:F2} nm to the {Type} flyability floor {Floor:F2} nm (wind {Wind:F0} kt)"
    )]
    internal static partial void PatternForWidenedFromNmTo(
        this ILogger logger,
        string runway,
        double requested,
        string type,
        double floor,
        double wind
    );
}
