using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// The path an arrival has left to the landing threshold. The downwind and the base are measured as they will be flown, turning base
/// where <see cref="DownwindPhase"/> does and rounding the corners; an orbit or S-turns are measured as if broken off now.
/// </summary>
internal static class ArrivalPath
{
    /// <summary>How far short of its point a pattern entry ends: where <see cref="FlightPhysics"/> sequences a route's last fix.</summary>
    private const double EntrySequencedNm = 0.5;

    /// <summary>
    /// The phase that says which leg the aircraft is on: the one it flies, or, in an orbit or S-turns, the next one queued that is
    /// neither. Null when there is none.
    /// </summary>
    public static Phase? LegPhaseOf(AircraftState aircraft)
    {
        Phase? flown = aircraft.Phases?.EffectivePhase;
        return IsManoeuvre(flown)
            ? aircraft.Phases!.Phases.Skip(aircraft.Phases.EffectiveIndex + 1).FirstOrDefault(next => !IsManoeuvre(next))
            : flown;
    }

    /// <summary>Whether the aircraft flies an orbit, a 270 or S-turns off the leg it is on.</summary>
    public static bool IsManoeuvring(AircraftState aircraft) => IsManoeuvre(aircraft.Phases?.EffectivePhase);

    private static bool IsManoeuvre(Phase? phase) => phase is MakeTurnPhase or STurnPhase;

    /// <summary>Whether the aircraft on <paramref name="downwind"/> is told a short approach, before the pilot reacts to it too.</summary>
    public static bool IsOnShortApproach(AircraftState aircraft, DownwindPhase downwind) =>
        downwind.ShortApproachArmed || ReactionDelayed.Commands<MakeShortApproachCommand>(aircraft).Any();

    /// <summary>
    /// Path left to the landing threshold in nautical miles. An inbound or manoeuvring arrival whose path cannot be measured gets the
    /// straight line, which is never longer; an unmeasurable base or downwind gives null.
    /// </summary>
    /// <param name="aircraft">The arrival.</param>
    /// <param name="leg">The leg it is on.</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static double? ToThresholdNm(AircraftState aircraft, ArrivalLeg leg, GateInputs inputs)
    {
        bool manoeuvring = IsManoeuvring(aircraft);
        if ((leg == ArrivalLeg.Final) && !manoeuvring)
        {
            return Math.Max(0, RunwayOccupancy.DistanceToAssignedThresholdNm(aircraft, inputs.Runway, inputs.Layout));
        }

        double pathNm = MeasuredNm(aircraft, manoeuvring, inputs.Runway);
        if (double.IsFinite(pathNm))
        {
            return pathNm;
        }

        bool straight = (leg == ArrivalLeg.Inbound) || (manoeuvring && (leg != ArrivalLeg.Base));
        return straight ? GeoMath.DistanceNm(aircraft.Position, LandingThreshold.Resolve(inputs.Runway, inputs.Layout)) : null;
    }

    /// <summary>The path along the leg's own geometry; positive infinity when it has none.</summary>
    private static double MeasuredNm(AircraftState aircraft, bool manoeuvring, RunwayInfo runway) =>
        LegPhaseOf(aircraft) switch
        {
            DownwindPhase { Waypoints: { } waypoints } downwind => DownwindNm(aircraft, waypoints, IsOnShortApproach(aircraft, downwind)),
            BasePhase { Waypoints: { } waypoints } => BaseNm(aircraft, waypoints),
            _ when manoeuvring => double.PositiveInfinity,
            PatternEntryPhase entry when JoinsTheBase(aircraft, entry, runway) => BaseEntryNm(aircraft, entry),
            _ => AirborneFollowHelper.FollowerRemainingPathNm(aircraft, runway),
        };

    /// <summary>
    /// From the downwind: on to where the base turn starts, <see cref="DownwindPhase.AlongTrackToleranceNm"/> short of the planned one, a
    /// quarter circle onto the base, the base between the two turns, a quarter circle onto the final, and the final. Both circles have the
    /// radius the pattern's turns are flown with, which carries the aircraft as far out in the first as it brings it back in the second.
    /// The roll-in lead of <see cref="TurnModel.Ramp"/> starts a turn earlier and leaves the track where it is, so it is not counted.
    /// </summary>
    private static double DownwindNm(AircraftState aircraft, PatternWaypoints waypoints, bool shortApproach)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        (double alongNm, double offsetNm) = OffThreshold(aircraft.Position, waypoints);
        double radiusNm = TurnRadiusNm(aircraft, waypoints);
        double turnStartNm = Math.Max(alongNm, BaseTurnNm(alongNm, category, waypoints, shortApproach) - DownwindPhase.AlongTrackToleranceNm);
        double baseTurnNm = Math.PI / 2 * radiusNm;
        double fromBaseNm = OntoFinalNm(turnStartNm + radiusNm, Math.Max(radiusNm, offsetNm - radiusNm), radiusNm);
        return turnStartNm - alongNm + baseTurnNm + fromBaseNm;
    }

    /// <summary>The radius the pattern's turns are flown with: at the base's planned speed, or at the present one when slower.</summary>
    private static double TurnRadiusNm(AircraftState aircraft, PatternWaypoints waypoints)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double speedKts = Math.Min(aircraft.GroundSpeed, BasePhase.PlannedSpeedKt(aircraft, category, waypoints));
        return BasePhase.TurnRadiusNm(speedKts, category, waypoints);
    }

    /// <summary>
    /// From a point on the base, <paramref name="alongNm"/> out and <paramref name="offsetNm"/> off the final: straight on until one
    /// radius from the final, the quarter circle onto it, and the final. Inside one radius the turn has begun, so only the arc that is
    /// left counts, never less than the straight line to the threshold. A turn that would roll out past the threshold ends abeam it.
    /// </summary>
    private static double OntoFinalNm(double alongNm, double offsetNm, double radiusNm)
    {
        double turnLeftRad = Math.Acos(Math.Max(0, 1 - (offsetNm / radiusNm)));
        double rolloutNm = alongNm - (radiusNm * Math.Sin(turnLeftRad));
        double pastThresholdRad = Math.Asin(Math.Clamp(-rolloutNm / radiusNm, 0, 1));
        double arcNm = radiusNm * Math.Max(0, turnLeftRad - pastThresholdRad);
        double pathNm = Math.Max(0, offsetNm - radiusNm) + arcNm + Math.Max(0, rolloutNm);
        return (offsetNm >= radiusNm) ? pathNm : Math.Max(pathNm, Math.Sqrt((alongNm * alongNm) + (offsetNm * offsetNm)));
    }

    /// <summary>How far past the threshold the base turn is planned; a short approach plans it just past abeam, or here once past that.</summary>
    private static double BaseTurnNm(double alongNm, AircraftCategory category, PatternWaypoints waypoints, bool shortApproach)
    {
        double plannedNm = OffThreshold(new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon), waypoints).AlongNm;
        if (!shortApproach)
        {
            return plannedNm;
        }

        double abeamNm = OffThreshold(new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon), waypoints).AlongNm;
        return Math.Min(plannedNm, Math.Max(alongNm, abeamNm + CategoryPerformance.ShortApproachBaseExtensionNm(category)));
    }

    private static double BaseNm(AircraftState aircraft, PatternWaypoints waypoints)
    {
        (double alongNm, double offsetNm) = OffThreshold(aircraft.Position, waypoints);
        return OntoFinalNm(alongNm, offsetNm, TurnRadiusNm(aircraft, waypoints));
    }

    private static bool JoinsTheBase(AircraftState aircraft, PatternEntryPhase entry, RunwayInfo runway) =>
        (AirborneFollowHelper.LegAfterEntry(aircraft, entry) == AirborneFollowHelper.BaseLegIndex)
        && !AirborneFollowHelper.IsOnFinalByGeometry(aircraft, runway);

    /// <summary>
    /// From a base entry, which flies straight to its entry point: on to where the point is sequenced,
    /// <see cref="EntrySequencedNm"/> short of it, or from here once nearer; the turn from that course onto the base; and the base from
    /// where the turn rolls out. Positive infinity without a circuit.
    /// </summary>
    private static double BaseEntryNm(AircraftState aircraft, PatternEntryPhase entry)
    {
        if (AirborneFollowHelper.FirstPatternWaypoints(aircraft.Phases) is not { } waypoints)
        {
            return double.PositiveInfinity;
        }

        var join = new LatLon(entry.EntryLat, entry.EntryLon);
        var course = new TrueHeading(GeoMath.BearingTo(aircraft.Position, join));
        double routeNm = Math.Max(0, GeoMath.DistanceNm(aircraft.Position, join) - EntrySequencedNm);
        LatLon turnStart = GeoMath.ProjectPoint(aircraft.Position, course, routeNm);

        double radiusNm = TurnRadiusNm(aircraft, waypoints);
        double turnDeg = course.SignedAngleTo(waypoints.BaseHeading);
        double turnRad = Math.Abs(turnDeg) * Math.PI / 180;
        double chordNm = 2 * radiusNm * Math.Sin(turnRad / 2);
        LatLon rollout = GeoMath.ProjectPoint(turnStart, course + (turnDeg / 2), chordNm);
        (double alongNm, double offsetNm) = OffThreshold(rollout, waypoints);
        return routeNm + (radiusNm * turnRad) + OntoFinalNm(alongNm, offsetNm, radiusNm);
    }

    /// <summary>Whether a downwind position is abeam the landing threshold or past it.</summary>
    public static bool IsPastAbeam(AircraftState aircraft, PatternWaypoints waypoints) =>
        OffThreshold(aircraft.Position, waypoints).AlongNm
        >= OffThreshold(new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon), waypoints).AlongNm;

    /// <summary>How far <paramref name="position"/> is from the landing threshold along the downwind, and to the side of the final.</summary>
    private static (double AlongNm, double OffsetNm) OffThreshold(LatLon position, PatternWaypoints waypoints)
    {
        var threshold = new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon);
        return (
            GeoMath.AlongTrackDistanceNm(position, threshold, waypoints.DownwindHeading),
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, threshold, waypoints.DownwindHeading))
        );
    }
}
