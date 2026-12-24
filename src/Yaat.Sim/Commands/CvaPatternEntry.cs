using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;

namespace Yaat.Sim.Commands;

/// <summary>The inputs of a CVA pattern entry: the aircraft and the standard IFR-visual circuit to the landing runway.</summary>
internal sealed record CvaPatternEntryRequest
{
    /// <summary>The aircraft cleared for the visual.</summary>
    public required AircraftState Aircraft { get; init; }

    /// <summary>The heading the join is judged from (the usable assigned heading, else the current one).</summary>
    public required TrueHeading JoinHeading { get; init; }

    /// <summary>The standard IFR-visual circuit's waypoints, on the pattern side.</summary>
    public required PatternWaypoints Waypoints { get; init; }

    /// <summary>The standard circuit, entered on the downwind; its runway is the landing runway, its category sizes the turn radius.</summary>
    public required PatternCircuitRequest Circuit { get; init; }
}

/// <summary>
/// The pattern entry of a visual clearance that does not join the final (CVA more than 90 degrees off it, or past the
/// join), by the owner-approved rule of YAAT-3799 (2026-12-14). AIM 5-5-11.a.3 only says to "proceed to the airport in a
/// normal manner": the FAA gives no join geometry, base turn point or wide-downwind rule, so every number here is a YAAT
/// judgement. No entry target (lead-in, entry point) is aimed more than 90 degrees off the aircraft's heading.
/// <para>In the landing runway's frame: d0 out from the threshold along the extended final (positive on the approach side),
/// c across it, theta the join heading off the final course and H the height above the threshold's 50 ft crossing point.
/// The base is turned d_base = max((H / 318 - |c| + d0) / 2, 300 / 318 + R + 0.25, the circuit's own base distance) out, R the turn
/// radius: the downwind, base and final then fly a 3 degree path's length. Case A (theta at least 135, 0 &lt;= d0 &lt; d_base)
/// continues the downwind at the aircraft's own offset; B (d0 at least d_base) turns base now; C (d0 &lt; 0) joins the
/// downwind ahead at its own offset with no lead-in, holding its altitude to abeam; D (theta under 135, or 90 or less past the
/// join) keeps the lead-in entry when its points are ahead, else is classified as A, B or C. A and C fly their downwind no
/// closer than 2R + 0.25 nm, so the base-to-final turn fits. An aircraft on the side opposite its pattern (between parallel
/// finals, or against a typed direction) joins as in C with |c| the standard offset, and turns base no closer than d0 plus
/// the lateral gap to that downwind plus R, so its 45 degree rejoin ends on the pattern side before base.</para>
/// </summary>
internal static class CvaPatternEntry
{
    private static readonly ILogger Log = SimLog.CreateLogger("CvaPatternEntry");

    /// <summary>Feet of descent per nm on a 3 degree path (AIM 2-1-2.b's 3 degree glide path); the YAAT budget for the base.</summary>
    private const double FeetPerNmOf3Deg = 318.0;

    /// <summary>The glide path's height over the threshold (ft) the budget aims at. A YAAT judgement.</summary>
    private const double ThresholdCrossingFt = 50.0;

    /// <summary>The shortest final (nm) beyond the turn radius a base may roll out on. A YAAT judgement.</summary>
    private const double MinFinalNm = 0.25;

    /// <summary>The stabilization gate height (ft) a final rolls out above. A YAAT judgement.</summary>
    private const double StabilizedGateFt = 300.0;

    /// <summary>The angle off the final (deg) from which the aircraft is flying the downwind direction. A YAAT judgement.</summary>
    private const double DownwindDirectionDeg = 135.0;

    /// <summary>The angle off the final (deg) up to which the clearance joins it, and the bearing off the nose (deg) past
    /// which a target lies behind. A YAAT judgement.</summary>
    private const double BehindDeg = 90.0;

    /// <summary>The heading difference (deg) within which another runway of the airport is a parallel. A YAAT judgement.</summary>
    private const double ParallelHeadingDeltaDeg = 10.0;

    /// <summary>Distance (nm) from the downwind abeam point within which no entry leg is flown.</summary>
    private const double EntryNotNeededNm = 1.0;

    /// <summary>Length (nm) of the lead-in up the reverse downwind of a standard downwind entry.</summary>
    private const double LeadInNm = 1.5;

    /// <summary>The heading difference (deg) within which an aircraft near the downwind's line is flying it. A YAAT judgement.</summary>
    private const double OnDownwindHeadingDeg = 45.0;

    /// <summary>
    /// Cross-track distance (nm) within which the aircraft is on the extended centerline, the same tolerance as on the
    /// downwind's line. A YAAT judgement.
    /// </summary>
    private const double OnCenterlineNm = 0.5;

    /// <summary>
    /// The pattern side: a typed direction; else, within 0.5 nm of the extended centerline beyond the departure end, the
    /// runway's standard side; else the aircraft's own side of the extended centerline, except that an aircraft between the
    /// landing runway's final and a parallel's (same airport, within 10 degrees) joins the outboard side. A center runway, with
    /// parallels on both sides, has no outboard side: the aircraft keeps its own.
    /// </summary>
    public static PatternDirection PatternSide(AircraftState aircraft, RunwayInfo runway, PatternDirection? typed)
    {
        if (typed is { } direction)
        {
            return direction;
        }

        // Positive right of the runway heading. The aircraft's own side keeps it clear of the centerline (and any departure
        // corridor) on its way to the downwind.
        double crossTrackNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, Threshold(runway), runway.TrueHeading);
        if (IsOnCenterlineBeyondDepartureEnd(aircraft.Position, runway, crossTrackNm))
        {
            // On the centerline neither side is the aircraft's own: the runway's standard side (AIM 4-3-3, left by default).
            return PatternGeometry.InferDefaultPatternDirection(runway) ?? PatternDirection.Left;
        }

        bool right = crossTrackNm >= 0;
        if (IsBetweenParallelFinals(crossTrackNm, runway))
        {
            right = !right;
        }

        return right ? PatternDirection.Right : PatternDirection.Left;
    }

    /// <summary>Whether the aircraft is within 0.5 nm of the extended centerline, beyond the runway's departure end.</summary>
    private static bool IsOnCenterlineBeyondDepartureEnd(LatLon position, RunwayInfo runway, double crossTrackNm)
    {
        LatLon threshold = Threshold(runway);
        double alongNm = GeoMath.AlongTrackDistanceNm(position, threshold, runway.TrueHeading);
        double lengthNm = GeoMath.AlongTrackDistanceNm(new LatLon(runway.EndLatitude, runway.EndLongitude), threshold, runway.TrueHeading);
        return (Math.Abs(crossTrackNm) < OnCenterlineNm) && (alongNm > lengthNm);
    }

    /// <summary>The phases of the entry and the circuit after it, through the landing.</summary>
    public static List<Phase> BuildPhases(CvaPatternEntryRequest request)
    {
        List<Phase> circuit = PatternBuilder.BuildCircuit(request.Circuit);
        double thetaDeg = request.JoinHeading.AbsAngleTo(request.Circuit.Runway.TrueHeading);
        PatternEntryPhase? entry = LeadInEntry(request);
        // Under 135 degrees off the final (past the join at 90 or less included) the lead-in entry is kept only when both
        // its points lie ahead; otherwise the aircraft is classified as case D is.
        if (request.Aircraft.IsOnGround || ((thetaDeg < DownwindDirectionDeg) && ((entry is null) || IsAhead(request, entry))))
        {
            LogCase(request, "D", 0.0);
            return Prepend(entry, circuit);
        }

        if (IsCenterlineLeadIn(request, entry))
        {
            // Inbound on the reciprocal the pattern side is undefined: the standard downwind entry on the runway's own
            // pattern side is kept, its lead-in and entry point both ahead.
            LogCase(request, "centerline", 0.0);
            return Prepend(entry, circuit);
        }

        return Classify(request, circuit);
    }

    /// <summary>
    /// Whether the aircraft is within 0.5 nm of the extended centerline, beyond the runway's departure end, with the lead-in
    /// entry's points both ahead.
    /// </summary>
    private static bool IsCenterlineLeadIn(CvaPatternEntryRequest request, PatternEntryPhase? entry)
    {
        if ((entry is null) || !IsAhead(request, entry))
        {
            return false;
        }

        PatternWaypoints wp = request.Waypoints;
        var threshold = new LatLon(wp.ThresholdLat, wp.ThresholdLon);
        LatLon position = request.Aircraft.Position;
        TrueHeading outbound = wp.FinalHeading.ToReciprocal();
        double d0 = GeoMath.AlongTrackDistanceNm(position, threshold, outbound);
        double departureEndNm = GeoMath.AlongTrackDistanceNm(new LatLon(wp.DepartureEndLat, wp.DepartureEndLon), threshold, outbound);
        double c = GeoMath.SignedCrossTrackDistanceNm(position, threshold, wp.FinalHeading);
        return (Math.Abs(c) < OnCenterlineNm) && (d0 < departureEndNm);
    }

    /// <summary>Cases A, B and C (and D re-classified) from where the aircraft is in the runway's frame.</summary>
    private static List<Phase> Classify(CvaPatternEntryRequest request, List<Phase> circuit)
    {
        PatternWaypoints wp = request.Waypoints;
        var threshold = new LatLon(wp.ThresholdLat, wp.ThresholdLon);
        LatLon position = request.Aircraft.Position;
        double d0 = GeoMath.AlongTrackDistanceNm(position, threshold, wp.FinalHeading.ToReciprocal());
        double c = GeoMath.SignedCrossTrackDistanceNm(position, threshold, wp.FinalHeading);
        double turnRadiusNm = BasePhase.TurnRadiusNm(request.Aircraft.GroundSpeed, request.Circuit.Category);
        if ((wp.Direction == PatternDirection.Right) != (c >= 0))
        {
            return WrongSideRejoin(request, circuit, d0, c, turnRadiusNm);
        }

        // The base-to-final turn needs 2R across, plus the shortest final: a closer downwind widens to it, by the downwind's
        // rejoin of its line (an outward turn of at most 45 degrees).
        double offsetNm = Math.Max(Math.Abs(c), (2.0 * turnRadiusNm) + MinFinalNm);
        double baseNm = BaseDistanceNm(request, offsetNm, d0, turnRadiusNm);
        if (d0 < baseNm)
        {
            // A past abeam, C short of it: both keep the aircraft's own offset, so the downwind ahead is joined with no
            // S-turn to the standard offset. C holds its altitude to abeam, never climbing back to pattern altitude.
            LogCase(request, d0 < 0 ? "C" : "A", baseNm);
            TrueHeading outward = wp.FinalHeading + (wp.Direction == PatternDirection.Right ? 90.0 : -90.0);
            LatLon abeam = GeoMath.ProjectPoint(threshold, outward, offsetNm);
            double? holdAltitudeFt = d0 < 0 ? PatternAltitudeFloor.Clamp(request.Aircraft.Phases, request.Aircraft.Altitude) : null;
            return OnDownwind(circuit, Moved(wp, new MovedDownwind(abeam, offsetNm, baseNm)), holdAltitudeFt);
        }

        LogCase(request, "B", baseNm);
        return PatternBuilder.BuildCircuit(
            request.Circuit with
            {
                EntryLeg = PatternEntryLeg.Base,
                FinalDistanceNm = Math.Max(d0, MinFinalNm + turnRadiusNm),
            }
        );
    }

    /// <summary>
    /// An aircraft on the side opposite its pattern: the standard downwind, joined by its 45 degree rejoin, which closes the
    /// lateral gap to it over as much downwind again; the base is turned no closer than d0 + that gap + R, so the rejoin ends
    /// on the pattern side before base (a base already behind moves out ahead). The altitude is held to abeam.
    /// </summary>
    private static List<Phase> WrongSideRejoin(CvaPatternEntryRequest request, List<Phase> circuit, double d0, double c, double turnRadiusNm)
    {
        PatternWaypoints wp = request.Waypoints;
        double standardNm = wp.Direction == PatternDirection.Right ? wp.PatternSizeNm : -wp.PatternSizeNm;
        double rejoinBaseNm = d0 + Math.Abs(standardNm - c) + turnRadiusNm;
        double baseNm = Math.Max(BaseDistanceNm(request, wp.PatternSizeNm, d0, turnRadiusNm), rejoinBaseNm);
        LogCase(request, "C (wrong side)", baseNm);
        var standardAbeam = new LatLon(wp.DownwindAbeamLat, wp.DownwindAbeamLon);
        double holdAltitudeFt = PatternAltitudeFloor.Clamp(request.Aircraft.Phases, request.Aircraft.Altitude);
        return OnDownwind(circuit, Moved(wp, new MovedDownwind(standardAbeam, wp.PatternSizeNm, baseNm)), holdAltitudeFt);
    }

    /// <summary>d_base: the base distance out that gives the remaining downwind, base and final a 3 degree path's length.</summary>
    private static double BaseDistanceNm(CvaPatternEntryRequest request, double offsetNm, double d0, double turnRadiusNm)
    {
        PatternWaypoints wp = request.Waypoints;
        double heightFt = request.Aircraft.Altitude - (request.Circuit.Runway.ElevationFt + ThresholdCrossingFt);
        double budgetNm = ((heightFt / FeetPerNmOf3Deg) - offsetNm + d0) / 2.0;
        double circuitBaseNm = GeoMath.AlongTrackDistanceNm(
            new LatLon(wp.BaseTurnLat, wp.BaseTurnLon),
            new LatLon(wp.ThresholdLat, wp.ThresholdLon),
            wp.FinalHeading.ToReciprocal()
        );
        // No closer than where the turn to final rolls out above the stabilization gate on a 3 degree path.
        double floorNm = (StabilizedGateFt / FeetPerNmOf3Deg) + turnRadiusNm + MinFinalNm;
        double baseNm = Math.Max(Math.Max(budgetNm, floorNm), circuitBaseNm);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            double c = GeoMath.SignedCrossTrackDistanceNm(request.Aircraft.Position, new LatLon(wp.ThresholdLat, wp.ThresholdLon), wp.FinalHeading);
            Log.CVAD0NmCNmOffset(request.Aircraft.Callsign, d0, c, offsetNm, budgetNm, floorNm, circuitBaseNm, baseNm);
        }

        return baseNm;
    }

    /// <summary>
    /// The circuit's downwind and base flown on <paramref name="moved"/>, the downwind re-intercepting its line and holding
    /// <paramref name="holdAltitudeFt"/> until abeam when given (pattern altitude otherwise).
    /// </summary>
    private static List<Phase> OnDownwind(List<Phase> circuit, PatternWaypoints moved, double? holdAltitudeFt)
    {
        foreach (Phase phase in circuit)
        {
            if (phase is DownwindPhase downwind)
            {
                downwind.Waypoints = moved;
                downwind.RejoinTrack = true;
                downwind.HoldAltitudeUntilAbeamFt = holdAltitudeFt;
            }
            else if (phase is BasePhase basePhase)
            {
                basePhase.Waypoints = moved;
            }
        }

        return circuit;
    }

    /// <summary>
    /// Where a CVA-built downwind runs: through <paramref name="Abeam"/>, <paramref name="OffsetNm"/> from the final, turning
    /// base <paramref name="BaseNm"/> out.
    /// </summary>
    private readonly record struct MovedDownwind(LatLon Abeam, double OffsetNm, double BaseNm);

    /// <summary>
    /// A copy of <paramref name="wp"/> whose downwind runs and turns base as <paramref name="moved"/> says; its other legs,
    /// pattern altitude, speeds and turn rate unchanged.
    /// </summary>
    private static PatternWaypoints Moved(PatternWaypoints wp, MovedDownwind moved)
    {
        LatLon abeam = moved.Abeam;
        var oldAbeam = new LatLon(wp.DownwindAbeamLat, wp.DownwindAbeamLon);
        double startNm = GeoMath.AlongTrackDistanceNm(new LatLon(wp.DownwindStartLat, wp.DownwindStartLon), oldAbeam, wp.FinalHeading);
        LatLon start = GeoMath.ProjectPoint(abeam, wp.FinalHeading, startNm);
        LatLon baseTurn = GeoMath.ProjectPoint(abeam, wp.DownwindHeading, moved.BaseNm);
        return new PatternWaypoints
        {
            DepartureEndLat = wp.DepartureEndLat,
            DepartureEndLon = wp.DepartureEndLon,
            CrosswindTurnLat = wp.CrosswindTurnLat,
            CrosswindTurnLon = wp.CrosswindTurnLon,
            DownwindStartLat = start.Lat,
            DownwindStartLon = start.Lon,
            DownwindAbeamLat = abeam.Lat,
            DownwindAbeamLon = abeam.Lon,
            BaseTurnLat = baseTurn.Lat,
            BaseTurnLon = baseTurn.Lon,
            ThresholdLat = wp.ThresholdLat,
            ThresholdLon = wp.ThresholdLon,
            UpwindHeading = wp.UpwindHeading,
            CrosswindHeading = wp.CrosswindHeading,
            DownwindHeading = wp.DownwindHeading,
            BaseHeading = wp.BaseHeading,
            FinalHeading = wp.FinalHeading,
            PatternAltitude = wp.PatternAltitude,
            PatternSizeNm = moved.OffsetNm,
            Direction = wp.Direction,
            CompressedDownwindSpeedKts = wp.CompressedDownwindSpeedKts,
            CompressedBaseSpeedKts = wp.CompressedBaseSpeedKts,
            CompressedTurnRateDegPerSec = wp.CompressedTurnRateDegPerSec,
            RunwayCrossing = wp.RunwayCrossing,
        };
    }

    /// <summary>
    /// The standard downwind entry: none when on the ground, already on the downwind (within 0.5 nm of its line and 45
    /// degrees of its heading, judged from the join heading) or within 1 nm of its abeam point; else an entry to the abeam
    /// point by a lead-in 1.5 nm up the reverse downwind.
    /// </summary>
    private static PatternEntryPhase? LeadInEntry(CvaPatternEntryRequest request)
    {
        PatternWaypoints wp = request.Waypoints;
        AircraftState aircraft = request.Aircraft;
        var abeam = new LatLon(wp.DownwindAbeamLat, wp.DownwindAbeamLon);
        double crossTrack = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, abeam, wp.DownwindHeading);
        bool isOnDownwind = (Math.Abs(crossTrack) < OnCenterlineNm) && (request.JoinHeading.AbsAngleTo(wp.DownwindHeading) < OnDownwindHeadingDeg);
        if (aircraft.IsOnGround || isOnDownwind || (GeoMath.DistanceNm(aircraft.Position, abeam) <= EntryNotNeededNm))
        {
            return null;
        }

        LatLon leadIn = GeoMath.ProjectPoint(abeam, wp.DownwindHeading.ToReciprocal(), LeadInNm);
        RunwayInfo runway = request.Circuit.Runway;
        return new PatternEntryPhase
        {
            EntryLat = abeam.Lat,
            EntryLon = abeam.Lon,
            PatternAltitude = wp.PatternAltitude,
            Kind = PatternEntryPhase.ClassifyDownwindEntry(
                aircraft.Position,
                aircraft.TrueTrack,
                Threshold(runway),
                runway.TrueHeading,
                wp.DownwindHeading,
                wp.Direction
            ),
            LeadInLat = leadIn.Lat,
            LeadInLon = leadIn.Lon,
        };
    }

    /// <summary>Whether the entry's lead-in and entry point both lie within 90 degrees of the join heading.</summary>
    private static bool IsAhead(CvaPatternEntryRequest request, PatternEntryPhase entry)
    {
        LatLon position = request.Aircraft.Position;
        TrueHeading heading = request.JoinHeading;
        bool entryAhead = IsAhead(position, heading, new LatLon(entry.EntryLat, entry.EntryLon));
        return entryAhead
            && ((entry.LeadInLat is not { } lat) || (entry.LeadInLon is not { } lon) || IsAhead(position, heading, new LatLon(lat, lon)));
    }

    private static bool IsAhead(LatLon position, TrueHeading heading, LatLon point) =>
        GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, point), heading.Degrees) <= BehindDeg;

    private static List<Phase> Prepend(PatternEntryPhase? entry, List<Phase> circuit)
    {
        if (entry is not null)
        {
            circuit.Insert(0, entry);
        }

        return circuit;
    }

    /// <summary>
    /// Whether the aircraft lies between the landing runway's extended centerline and a parallel's: another runway of the
    /// airport within 10 degrees of its heading whose centerline is on the aircraft's side, farther out than the aircraft,
    /// with no parallel on the other side (a center runway has no outboard side).
    /// </summary>
    private static bool IsBetweenParallelFinals(double crossTrackNm, RunwayInfo runway)
    {
        bool outboardParallel = false;
        bool otherSideParallel = false;
        foreach (double offsetNm in ParallelOffsetsNm(runway))
        {
            if (Math.Sign(offsetNm) != Math.Sign(crossTrackNm))
            {
                otherSideParallel = true;
            }
            else if (Math.Abs(crossTrackNm) < Math.Abs(offsetNm))
            {
                outboardParallel = true;
            }
        }

        return outboardParallel && !otherSideParallel;
    }

    /// <summary>The signed offsets (nm, positive right of the landing direction) of the landing runway's parallels.</summary>
    private static IEnumerable<double> ParallelOffsetsNm(RunwayInfo runway)
    {
        foreach (RunwayInfo other in NavigationDatabase.Instance.GetRunways(runway.AirportId))
        {
            // A runway record carries both ends: either end aligned with the landing direction makes it a parallel.
            if (other.Id.Equals(runway.Id))
            {
                // The landing runway's own record: its centerline is the reference, never a parallel.
                continue;
            }

            double deltaDeg = Math.Min(other.TrueHeading1.AbsAngleTo(runway.TrueHeading), other.TrueHeading2.AbsAngleTo(runway.TrueHeading));
            if (deltaDeg > ParallelHeadingDeltaDeg)
            {
                continue;
            }

            yield return GeoMath.SignedCrossTrackDistanceNm(new LatLon(other.Lat1, other.Lon1), Threshold(runway), runway.TrueHeading);
        }
    }

    private static LatLon Threshold(RunwayInfo runway) => new(runway.ThresholdLatitude, runway.ThresholdLongitude);

    private static void LogCase(CvaPatternEntryRequest request, string pattern, double baseNm)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.CVAPatternEntryCaseTrafficRunway(
                request.Aircraft.Callsign,
                pattern,
                request.Waypoints.Direction,
                request.Circuit.Runway.Designator,
                baseNm
            );
        }
    }
}

internal static partial class CvaPatternEntryLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[CVA] {Callsign}: d0 {D0:F2} nm, c {C:F2} nm, offset {Offset:F2} nm, budget {Budget:F2} nm, "
            + "gate floor {Floor:F2} nm, circuit base {Circuit:F2} nm, base {Base:F2} nm"
    )]
    internal static partial void CVAD0NmCNmOffset(
        this ILogger logger,
        string callsign,
        double d0,
        double c,
        double offset,
        double budget,
        double floor,
        double circuit,
        double @base
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[CVA] {Callsign}: pattern entry case {Case}, {Side} traffic runway {Runway}, base {Base:F2} nm out"
    )]
    internal static partial void CVAPatternEntryCaseTrafficRunway(
        this ILogger logger,
        string callsign,
        string @case,
        PatternDirection side,
        string runway,
        double @base
    );
}
