using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The aircraft ahead on a crossing runway, and when each is out of the departure's way (7110.65 3-9-8.b.1 and .b.2). One that is released
/// by a turn, an exit or a hold short has no row: nothing records when that was.
/// </summary>
internal static class CrossingPrecedingRows
{
    /// <summary>
    /// What <paramref name="other"/> does ahead on the crossing runway, with a negative time however long ago it was released; null when it is
    /// not ahead there.
    /// </summary>
    /// <param name="other">The other aircraft, no arrival to the runway.</param>
    /// <param name="runway">The crossing runway.</param>
    public static CrossingPreceding? Of(AircraftState other, CrossedRunway runway)
    {
        if (RunwayClearance.IsClearedForTakeoff(other, runway.Runway))
        {
            return Crosses(RollStart.Of(other, runway.Inputs).AlongFt, other, runway) ? Departing(null) : null;
        }

        if (other.Phases?.CurrentPhase is TouchAndGoPhase { HasLiftedOff: false } or StopAndGoPhase { HasLiftedOff: false })
        {
            return IsOnEnd(GateTraffic.NamedRunway(other, runway.Inputs), runway) ? NotFlying(other, runway) : null;
        }

        return other.IsOnGround ? OnTheGround(other, runway) : Airborne(other, runway);
    }

    /// <summary>
    /// Whether an arrival on its final, where that crosses the departure's path before the threshold, is past the path: along its runway too,
    /// since one that joins the final from the side may stand beyond the path's extension and still have the path ahead.
    /// </summary>
    /// <param name="other">The arrival.</param>
    /// <param name="runway">The crossing runway.</param>
    public static bool IsPastOnItsFinal(AircraftState other, CrossedRunway runway) =>
        (FeetToClear(other, runway) <= 0) && (FeetToClearInTheAir(other, runway) <= 0);

    /// <summary>What an arrival past the path (<see cref="IsPastOnItsFinal"/>) is ahead as: it has passed as a lander does.</summary>
    /// <param name="other">The arrival.</param>
    /// <param name="runway">The crossing runway.</param>
    public static CrossingPreceding PastOnItsFinal(AircraftState other, CrossedRunway runway) =>
        Landed(SecondsToFly(other, FeetToClearInTheAir(other, runway)));

    /// <summary>
    /// Whether <paramref name="other"/> is on the crossing runway and holds nothing up there: lined up or lining up with no takeoff clearance, or
    /// with one its pilot declined, short of the departure's runway or on it, or landed and sure to stay short of it.
    /// </summary>
    /// <param name="other">The other aircraft, no arrival to the runway.</param>
    /// <param name="runway">The crossing runway.</param>
    public static bool IsThere(AircraftState other, CrossedRunway runway)
    {
        if (!other.IsOnGround || (FeetToClear(other, runway) <= 0))
        {
            return false;
        }

        return (other.Phases?.CurrentPhase is LineUpPhase or LinedUpAndWaitingPhase) || RejectedTakeoff.AwaitsAnotherClearance(other)
            ? RunwayClearance.IsLiningUp(other, runway.Runway) && !RunwayClearance.IsClearedForTakeoff(other, runway.Runway)
            : IsLanderStayingShort(other, runway);
    }

    private static bool IsLanderStayingShort(AircraftState other, CrossedRunway runway)
    {
        RunwayUser? user = RunwayUserRows.RowFor(other, runway.Runway, runway.Inputs.Layout);
        return HasLanded(other, user, runway) && !MayComeBack(other, user) && StaysShort(other, user, runway);
    }

    private static CrossingPreceding Departing(double? releasedInSeconds) => new(CrossingPrecedingKind.Departure, releasedInSeconds);

    private static CrossingPreceding Landed(double? releasedInSeconds) => new(CrossingPrecedingKind.Lander, releasedInSeconds);

    private static bool IsOnEnd(RunwayInfo? own, CrossedRunway runway) => (own is not null) && GateTraffic.IsSameEnd(own, runway.Runway);

    /// <summary>Whether a takeoff roll begun <paramref name="startFt"/> down the crossing runway still has the departure's path ahead.</summary>
    private static bool Crosses(double startFt, AircraftState other, CrossedRunway runway) => startFt < runway.ClearAlongFt(other);

    /// <summary>Feet down the crossing runway until its tail is past the departure's; negative past it. For an aircraft that keeps to it.</summary>
    private static double FeetToClear(AircraftState other, CrossedRunway runway) =>
        runway.ClearAlongFt(other) - GateTraffic.AlongFt(other.Position, runway.Runway);

    /// <summary>
    /// Feet on the crossing runway's heading until an aircraft in the air has its tail past the departure's runway, by the side of that
    /// runway's line it is on and not by how far down its own runway it is; negative past it.
    /// </summary>
    private static double FeetToClearInTheAir(AircraftState other, CrossedRunway runway)
    {
        RunwayInfo own = runway.Departure.Inputs.Runway;
        double acrossNm = GeoMath.SignedCrossTrackDistanceNm(other.Position, GateTraffic.PointAlong(own, 0), own.TrueHeading);
        double sine = Math.Sin(own.TrueHeading.SignedAngleTo(runway.Runway.TrueHeading) * Math.PI / 180);
        return runway.TailPastFt(other) - (acrossNm * GeoMath.FeetPerNm / sine);
    }

    /// <summary>Seconds it needs for <paramref name="feet"/> at its present ground speed; null when it has none.</summary>
    private static double? SecondsToFly(AircraftState other, double feet) =>
        other.GroundSpeed > 0 ? feet / (other.GroundSpeed * GateTiming.KtSecondsToFt) : null;

    /// <summary>
    /// When an aircraft on the ground already past was so, at its present speed: negative, and long ago for one that has stopped there.
    /// </summary>
    private static double SecondsSincePast(AircraftState other, double feetToClear) =>
        feetToClear / (Math.Max(1, other.GroundSpeed) * GateTiming.KtSecondsToFt);

    /// <summary>
    /// An option before its liftoff, or a rejected takeoff: nothing says when, or whether, it flies. Where the path lies before the runway,
    /// it crossed that in the air on its final.
    /// </summary>
    private static CrossingPreceding NotFlying(AircraftState other, CrossedRunway runway)
    {
        double feetToClear = FeetToClear(other, runway);
        return Departing((!runway.Crossing.DepartingCrosses && (feetToClear <= 0)) ? SecondsSincePast(other, feetToClear) : null);
    }

    private static CrossingPreceding? OnTheGround(AircraftState other, CrossedRunway runway)
    {
        if (other.Phases?.CurrentPhase is RejectedTakeoffPhase)
        {
            bool shortOfIt = IsOnEnd(GateTraffic.NamedRunway(other, runway.Inputs), runway) && (FeetToClear(other, runway) > 0);
            return shortOfIt ? NotFlying(other, runway) : null;
        }

        if (RunwayOccupancy.Classify(other, runway.Runway, runway.Inputs.Layout)?.Kind == RunwayUseKind.Departing)
        {
            return IsOnEnd(GateTraffic.EndInUse(other, runway.Runway, runway.Inputs), runway) ? Rolling(other, runway) : null;
        }

        return Lander(other, runway);
    }

    /// <summary>
    /// A takeoff roll: past once it flies and its tail is past, by the projection <see cref="DepartureSpacing"/> uses. Null past the horizon.
    /// </summary>
    private static CrossingPreceding? Rolling(AircraftState other, CrossedRunway runway)
    {
        if (!Crosses(other.LastRunwayUse?.RollStartedAlongFt ?? 0, other, runway))
        {
            return null;
        }

        double feetToClear = FeetToClear(other, runway);
        for (int seconds = 0; seconds <= CrossingTrafficRows.HorizonSeconds; seconds++)
        {
            if ((PrecedingDepartureBlock.ProjectedGroundRunFt(other, seconds) >= feetToClear) && SameRunwaySeparation.WillBeFlying(other, seconds))
            {
                return Departing(seconds);
            }
        }

        return Departing(null);
    }

    /// <summary>
    /// An aircraft that climbs out from the crossing runway. While its track, straight on, meets the departure's path it is in the way. Off
    /// that, it is out of the way once it is past the path, or turned away short of it. Where the path lies before the runway and the aircraft
    /// is past it along that runway, it was crossed on the final, and nothing the aircraft does later closes the gate again.
    /// </summary>
    private static CrossingPreceding? Airborne(AircraftState other, CrossedRunway runway)
    {
        if (!IsClimbingOutFrom(other, runway) || (!runway.Crossing.DepartingCrosses && (FeetToClear(other, runway) <= 0)))
        {
            return null;
        }

        bool turned = GateTraffic.HasTurnedAway(other, runway.Runway);
        if (FeetToTheDeparturesPath(other, runway) is { } pathFt)
        {
            return Departing(turned ? null : SecondsToFly(other, pathFt + runway.TailPastFt(other)));
        }

        if (turned)
        {
            return null;
        }

        double feetToClear = FeetToClearInTheAir(other, runway);
        return feetToClear > runway.TailPastFt(other) ? Departing(null) : PastAndFlying(other, feetToClear, runway);
    }

    /// <summary>
    /// Released when its tail was past or when it lifted off, whichever came later; not at all when its roll began past the path, since it
    /// never crossed it. The second of a use broken off is a prediction that never came true, and no liftoff.
    /// </summary>
    private static CrossingPreceding? PastAndFlying(AircraftState other, double feetToClear, CrossedRunway runway)
    {
        if ((other.LastRunwayUse?.RollStartedAlongFt is { } startFt) && !Crosses(startFt, other, runway))
        {
            return null;
        }

        double? pastIn = SecondsToFly(other, feetToClear);
        return Departing(
            (pastIn is { } seconds) && (other.LastRunwayUse is { IsBrokenOff: false, AirborneAtSeconds: { } liftoff })
                ? Math.Max(seconds, liftoff - runway.Inputs.NowSeconds)
                : pastIn
        );
    }

    /// <summary>
    /// Whether an aircraft in the air took off from the crossing runway, or passes over it, and does not come back to land yet. A go-around or
    /// low approach is on the runway it flies over (<see cref="GateTraffic.KeptRunway"/>), and a recorded use counts beyond the runway's end too. One
    /// broken off counts as well, since it says from which runway's final the aircraft flies out, but it was never a use: the aircraft is also
    /// looked for as one with no record is.
    /// </summary>
    private static bool IsClimbingOutFrom(AircraftState other, CrossedRunway runway)
    {
        if (GateTraffic.KeptRunway(other, runway.Inputs) is { } kept)
        {
            return IsOnEnd(kept, runway);
        }

        Phase? phase = other.Phases?.CurrentPhase;
        if (other.LastRunwayUse is { } use)
        {
            bool climbsOutByUse = IsClimbingOutByUse(use, phase, runway);
            if (climbsOutByUse || !use.IsBrokenOff)
            {
                return climbsOutByUse;
            }
        }

        return (IsClimbOut(phase) && IsOnEnd(GateTraffic.NamedRunway(other, runway.Inputs), runway))
            || GateTraffic.IsDepartingOver(other, runway.Runway, runway.Inputs);
    }

    private static bool IsClimbingOutByUse(LastRunwayUse use, Phase? phase, CrossedRunway runway) =>
        (runway.Inputs.NowSeconds - use.AirborneAtSeconds <= CrossingTrafficRows.HorizonSeconds)
        && !IsComingBack(phase)
        && IsOnEnd(GateTraffic.RecordedRunway(use, runway.Inputs), runway);

    private static bool IsClimbOut(Phase? phase) =>
        phase
            is TakeoffPhase
                or InitialClimbPhase
                or GoAroundPhase
                or LowApproachPhase
                or TouchAndGoPhase { HasLiftedOff: true }
                or StopAndGoPhase { HasLiftedOff: true };

    private static bool IsComingBack(Phase? phase) =>
        phase is DownwindPhase or BasePhase or PatternEntryPhase or FinalApproachPhase or LandingPhase or HelicopterLandingPhase;

    /// <summary>
    /// Feet to where the track of <paramref name="other"/> meets the departure's path, straight out from the start of its roll to a mile past
    /// its runway or to the crossing, whichever is farther; null when it does not.
    /// </summary>
    private static double? FeetToTheDeparturesPath(AircraftState other, CrossedRunway runway)
    {
        RunwayInfo own = runway.Departure.Inputs.Runway;
        double startFt = runway.Departure.Start.AlongFt;
        LatLon start = GateTraffic.PointAlong(own, startFt);
        double endFt = Math.Max(own.PavementLengthFt + CrossingPavements.LimitFt, runway.Crossing.AlongOwnFt + runway.Crossing.OtherHalfWidthFt);

        // No point of the path is farther from the aircraft than this.
        double reachNm = GeoMath.DistanceNm(other.Position, start) + ((endFt - startFt) / GeoMath.FeetPerNm);
        LatLon reach = GeoMath.ProjectPoint(other.Position, other.TrueTrack, reachNm);
        return GeoMath.SegmentsIntersect(other.Position, reach, start, GateTraffic.PointAlong(own, endFt)) is { } meeting
            ? GeoMath.DistanceNm(other.Position, meeting.Point) * GeoMath.FeetPerNm
            : null;
    }

    /// <summary>The row of an aircraft that landed on the crossing runway and is not clear of it; null for any other.</summary>
    private static CrossingPreceding? Lander(AircraftState other, CrossedRunway runway)
    {
        RunwayUser? user = RunwayUserRows.RowFor(other, runway.Runway, runway.Inputs.Layout);
        if (!HasLanded(other, user, runway))
        {
            return null;
        }

        if (MayComeBack(other, user))
        {
            return Landed(null);
        }

        double feetToClear = FeetToClear(other, runway);
        if (feetToClear <= 0)
        {
            return Landed(SecondsSincePast(other, feetToClear));
        }

        return StaysShort(other, user, runway) ? null : Landed(LanderClear.SecondsToClear(other, runway.Inputs));
    }

    /// <summary>Whether it landed on the crossing runway's end and is not clear of the runway.</summary>
    private static bool HasLanded(AircraftState other, RunwayUser? user, CrossedRunway runway) =>
        ((user is { Kind: RunwayUserKind.RollingOut or RunwayUserKind.TurningOff }) && IsOnEnd(other.Phases?.AssignedRunway, runway))
        || IsLiveTrafficLanded(other, runway);

    private static bool MayComeBack(AircraftState other, RunwayUser? user) =>
        (user is { MayTurnBack: true })
        || (other.Phases?.CurrentPhase is RunwayExitPhase { IsBacktracking: true } or RunwayExitPhase { BacktrackCommitted: true });

    /// <summary>Live traffic has no phases: the feed's own mark tells a rollout from a takeoff roll or a line-up.</summary>
    private static bool IsLiveTrafficLanded(AircraftState other, CrossedRunway runway) =>
        (other is { Phases: null, LiveTraffic.LandedOnRunway: true })
        && (RunwayOccupancy.Classify(other, runway.Runway, runway.Inputs.Layout)?.Kind == RunwayUseKind.OnSurface)
        && IsOnEnd(RunwayOccupancy.AlignedEnd(other.TrueHeading.Degrees, runway.Runway), runway);

    /// <summary>
    /// Whether a lander whose roll is complete is sure not to reach the departure's runway: it turns off before it, or holds short of it as
    /// told. The hold short is on the aircraft only once the pilot has taken it.
    /// </summary>
    private static bool StaysShort(AircraftState other, RunwayUser? user, CrossedRunway runway)
    {
        double limitFt = runway.Crossing.AlongOtherFt - runway.Crossing.OwnHalfWidthFt - (AircraftLength.ResolveFt(other.AircraftType) / 2);
        if (user is { Kind: RunwayUserKind.TurningOff })
        {
            return (user.ExitAlongFt <= limitFt) && RunwayUserRows.CompletedLandingRoll(other, other.Phases?.CurrentPhase);
        }

        return (user is { RollComplete: true })
            && (other.Phases?.LahsoHoldShort is { } holdShort)
            && RunwayIdentifier.Parse(holdShort.CrossingRunwayId).Overlaps(runway.Departure.Inputs.Runway.Id)
            && (user.AlongFt <= limitFt);
    }
}
