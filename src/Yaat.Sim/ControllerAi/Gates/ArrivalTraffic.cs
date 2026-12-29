using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>Where an arrival is on its way to the runway.</summary>
internal enum ArrivalLeg
{
    /// <summary>On the final, or over the runway and not down yet; also a go-around or low approach short of the landing threshold.</summary>
    Final,

    /// <summary>On the base, or on a pattern entry that joins it.</summary>
    Base,

    /// <summary>On the downwind.</summary>
    Downwind,

    /// <summary>On a straight-in or an instrument approach and not yet on final, or cleared to land and on its way to the pattern.</summary>
    Inbound,
}

/// <summary>One arrival to the runway in use. A null time or distance could not be measured, and says nothing of how far out it is.</summary>
/// <param name="Callsign">The arrival.</param>
/// <param name="Leg">Where it is.</param>
/// <param name="SecondsAtPresentSpeed">
/// Seconds to the landing threshold at its present ground speed. An arrival slows down, so this is early: for the one that arrives behind.
/// </param>
/// <param name="LatestSeconds">
/// The later of that and the time at its landing ground speed: for the one that must be gone first.
/// </param>
/// <param name="DistanceNm">Path left to the landing threshold; zero past it.</param>
internal sealed record ArrivalEstimate(string Callsign, ArrivalLeg Leg, double? SecondsAtPresentSpeed, double? LatestSeconds, double? DistanceNm);

/// <summary>
/// The airborne arrivals to the end of the runway in use, and when each reaches its landing threshold (7110.65 3-10-3 protects it from
/// any arrival, aligned with the final or not). A landing or option clearance counts from the moment it is issued, before the pilot
/// reacts to it; a go-around or a cancelled clearance releases nothing until the aircraft complies.
/// </summary>
internal static class ArrivalTraffic
{
    /// <summary>How far out on final an aircraft with no assigned runway counts.</summary>
    private const double UnassignedFinalNm = 10;

    /// <summary>Height above the runway under which an aircraft with no assigned runway, on its final, is taken for an arrival.</summary>
    private const double UnassignedFinalMaxAglFt = 4000;

    /// <summary>Every arrival to the end of <see cref="GateInputs.Runway"/>, in ordinal callsign order.</summary>
    /// <param name="inputs">The runway, the world and the wind.</param>
    public static IReadOnlyList<ArrivalEstimate> To(GateInputs inputs) =>
        [
            .. inputs
                .Aircraft.Where(aircraft => !aircraft.IsOnGround)
                .OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal)
                .Select(aircraft => (LegOf(aircraft, inputs) is { } leg) ? Estimate(aircraft, leg, inputs) : null)
                .OfType<ArrivalEstimate>(),
        ];

    private static ArrivalEstimate Estimate(AircraftState aircraft, ArrivalLeg leg, GateInputs inputs)
    {
        double? distanceNm = ArrivalPath.ToThresholdNm(aircraft, leg, inputs);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double landingKts = AircraftPerformance.ApproachSpeed(aircraft.AircraftType, category) - GateTraffic.HeadwindKts(aircraft, inputs);
        double? present = SecondsAt(distanceNm, aircraft.GroundSpeed);
        double? landing = SecondsAt(distanceNm, landingKts);
        double? latest = ((present is { } early) && (landing is { } late)) ? Math.Max(early, late) : null;
        return new ArrivalEstimate(aircraft.Callsign, leg, present, latest, distanceNm);
    }

    private static double? SecondsAt(double? distanceNm, double speedKts) => (speedKts > 0) ? distanceNm / speedKts * 3600.0 : null;

    private static ArrivalLeg? LegOf(AircraftState aircraft, GateInputs inputs)
    {
        if (IsKeptElsewhere(aircraft, inputs) || IsRecordedDeparture(aircraft, inputs))
        {
            return null;
        }

        if ((GateTraffic.NamedRunway(aircraft, inputs) is null) && IsOnFinalUnassigned(aircraft, inputs))
        {
            return ArrivalLeg.Final;
        }

        bool cleared = IsClearedToLand(aircraft, inputs.Runway);
        return (cleared || IsAssigned(aircraft, inputs)) ? LegToOwnRunway(aircraft, cleared, inputs) : null;
    }

    private static bool IsKeptElsewhere(AircraftState aircraft, GateInputs inputs) =>
        (GateTraffic.KeptRunway(aircraft, inputs) is { } kept) && !GateTraffic.IsSameEnd(kept, inputs.Runway);

    /// <summary>Lifted off this runway and still over it, whatever its phase says: the departure rules judge it.</summary>
    private static bool IsRecordedDeparture(AircraftState aircraft, GateInputs inputs) =>
        (aircraft.LastRunwayUse is { IsBrokenOff: false }) && GateTraffic.IsDepartingOver(aircraft, inputs.Runway, inputs);

    private static bool IsAssigned(AircraftState aircraft, GateInputs inputs) =>
        ((GateTraffic.KeptRunway(aircraft, inputs) ?? aircraft.Phases?.AssignedRunway) is { } own) && GateTraffic.IsSameEnd(own, inputs.Runway);

    private static bool IsOnFinalUnassigned(AircraftState aircraft, GateInputs inputs) =>
        (aircraft.Altitude - inputs.Runway.ElevationFt <= UnassignedFinalMaxAglFt)
        && (RunwayOccupancy.ClosestFinal(aircraft, inputs.AirportRunways, inputs.Layout, UnassignedFinalNm) is { } final)
        && GateTraffic.IsSameEnd(final, inputs.Runway);

    private static ArrivalLeg? LegToOwnRunway(AircraftState aircraft, bool cleared, GateInputs inputs)
    {
        Phase? phase = ArrivalPath.LegPhaseOf(aircraft);
        if (IsClimbingAway(phase))
        {
            return IsShortOfTheThreshold(aircraft, inputs) ? ArrivalLeg.Final : null;
        }

        if (phase is DownwindPhase downwind)
        {
            return (cleared || IsTurningIn(aircraft, downwind)) ? ArrivalLeg.Downwind : null;
        }

        return CommittedLeg(aircraft, phase, inputs.Runway) ?? ((cleared && !IsOutbound(phase)) ? ArrivalLeg.Inbound : null);
    }

    /// <summary>The next thing on the downwind is the base, with or without a clearance.</summary>
    private static bool IsTurningIn(AircraftState aircraft, DownwindPhase downwind) =>
        IsPastAbeam(aircraft, downwind) || ArrivalPath.IsOnShortApproach(aircraft, downwind);

    /// <summary>A go-around or a low approach, and what follows a go-around: the upwind, or the published missed approach.</summary>
    private static bool IsClimbingAway(Phase? phase) =>
        phase is GoAroundPhase or LowApproachPhase or UpwindPhase || AirborneFollowHelper.IsOnMissedApproach(phase);

    /// <summary>Flying away from the runway, or lifted off from it: no arrival, whatever clearance it holds for its next circuit.</summary>
    private static bool IsOutbound(Phase? phase) =>
        phase
            is TakeoffPhase
                or InitialClimbPhase
                or CrosswindPhase
                or TouchAndGoPhase { HasLiftedOff: true }
                or StopAndGoPhase { HasLiftedOff: true };

    /// <summary>Not over the runway yet and not turned off its heading: past the threshold it is a departure (7110.65 3-8-2).</summary>
    private static bool IsShortOfTheThreshold(AircraftState aircraft, GateInputs inputs) =>
        !GateTraffic.HasTurnedAway(aircraft, inputs.Runway)
        && (RunwayOccupancy.DistanceToAssignedThresholdNm(aircraft, inputs.Runway, inputs.Layout) > 0);

    /// <summary>
    /// Past abeam now, or on the downwind an orbit was begun from: the orbit may carry the aircraft back before the numbers, but not the
    /// leg it goes on with.
    /// </summary>
    private static bool IsPastAbeam(AircraftState aircraft, DownwindPhase downwind)
    {
        if (downwind.IsPastAbeam || ((downwind.Waypoints is { } waypoints) && ArrivalPath.IsPastAbeam(aircraft, waypoints)))
        {
            return true;
        }

        return ArrivalPath.IsManoeuvring(aircraft)
            && (aircraft.Phases is { } phases)
            && (
                phases.Phases.Take(phases.EffectiveIndex).LastOrDefault(earlier => earlier is not (MakeTurnPhase or STurnPhase)) is DownwindPhase left
            )
            && left.IsPastAbeam;
    }

    /// <summary>The leg of a phase that ends in a landing whether the aircraft is cleared or not; null for any other phase.</summary>
    private static ArrivalLeg? CommittedLeg(AircraftState aircraft, Phase? phase, RunwayInfo runway) =>
        phase switch
        {
            BasePhase => ArrivalLeg.Base,
            FinalApproachPhase or LandingPhase or HelicopterLandingPhase => ArrivalLeg.Final,
            TouchAndGoPhase { HasLiftedOff: false } or StopAndGoPhase { HasLiftedOff: false } => ArrivalLeg.Final,
            PatternEntryPhase entry => EntryLeg(aircraft, entry),
            ProcedureTurnPhase or HoldingPatternPhase { IsHoldInLieu: true } => ArrivalLeg.Inbound,
            _ when AirborneFollowHelper.IsOnFinalByGeometry(aircraft, runway) => ArrivalLeg.Final,
            InterceptCoursePhase or ApproachNavigationPhase => ArrivalLeg.Inbound,
            _ => null,
        };

    /// <summary>An entry that joins the base or the final; null for one that joins an earlier leg.</summary>
    private static ArrivalLeg? EntryLeg(AircraftState aircraft, PatternEntryPhase entry) =>
        AirborneFollowHelper.LegAfterEntry(aircraft, entry) switch
        {
            AirborneFollowHelper.BaseLegIndex => ArrivalLeg.Base,
            AirborneFollowHelper.FinalLegIndex => ArrivalLeg.Inbound,
            _ => null,
        };

    /// <summary>
    /// Whether the aircraft holds a landing or option clearance for <paramref name="runway"/>'s end: in force, given before its pattern
    /// entry has fired, or inside the pilot's reaction delay.
    /// </summary>
    private static bool IsClearedToLand(AircraftState aircraft, RunwayInfo runway) =>
        HoldsClearance(aircraft, runway)
        || ((aircraft.Pattern.PendingLandingClearance is { } armed) && Names(armed.RunwayId, aircraft, runway))
        || HasPendingClearance(aircraft, runway);

    private static bool HoldsClearance(AircraftState aircraft, RunwayInfo runway) =>
        (aircraft.Phases is { LandingClearance: { } clearance } phases)
        && IsLandingFamily(clearance)
        && (
            (phases.AssignedRunway is { } assigned)
                ? GateTraffic.IsSameEnd(assigned, runway)
                : (phases.ClearedRunwayId is { } named) && Names(named, aircraft, runway)
        );

    private static bool HasPendingClearance(AircraftState aircraft, RunwayInfo runway) =>
        ReactionDelayed
            .Commands<ParsedCommand>(aircraft)
            .Where(IsLandingFamily)
            .Any(command =>
                (NamedRunwayOf(command) is { } named)
                    ? Names(named, aircraft, runway)
                    : (aircraft.Phases?.AssignedRunway is { } assigned) && GateTraffic.IsSameEnd(assigned, runway)
            );

    private static bool IsLandingFamily(ClearanceType clearance) =>
        clearance
            is ClearanceType.ClearedToLand
                or ClearanceType.ClearedForOption
                or ClearanceType.ClearedTouchAndGo
                or ClearanceType.ClearedStopAndGo
                or ClearanceType.ClearedLowApproach;

    private static bool IsLandingFamily(ParsedCommand command) =>
        command
            is ClearedToLandCommand
                or LandAndHoldShortCommand
                or ForceLandingCommand
                or ClearedForOptionCommand
                or TouchAndGoCommand
                or StopAndGoCommand
                or LowApproachCommand;

    private static string? NamedRunwayOf(ParsedCommand command) =>
        command switch
        {
            ClearedToLandCommand land => land.RunwayId,
            TouchAndGoCommand touchAndGo => touchAndGo.RunwayId,
            _ => null,
        };

    /// <summary>Whether a designator given to the aircraft names <paramref name="runway"/>'s end. Designators repeat across airports.</summary>
    private static bool Names(string designator, AircraftState aircraft, RunwayInfo runway)
    {
        string airport = aircraft.Phases?.AssignedRunway?.AirportId ?? aircraft.Ground.LayoutAirportId ?? aircraft.AirportId;
        return runway.IsActiveEnd(designator)
            && (string.IsNullOrWhiteSpace(airport) || NavigationDatabase.AirportIdsMatch(airport, runway.AirportId));
    }
}
