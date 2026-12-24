using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>Holds each aircraft that waits on its stand until the aircraft parked in its way has left.</summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far apart (degrees of sweep) the turn off the stand is judged against the parked aircraft.</summary>
    private const double StandTurnSampleDeg = 5.0;

    /// <summary>What a pass makes of an aircraft waiting on its stand.</summary>
    private enum StandWaitOutcome
    {
        /// <summary>The wait ends: the aircraft taxis under the ordinary rules from this pass on.</summary>
        Ends,

        /// <summary>The aircraft stays on its stand with nothing to name: its turn is not judged yet, or a hold keeps it there.</summary>
        Keeps,

        /// <summary>An aircraft blocks the turn: the waiting one is held at 0 and names it.</summary>
        Blocked,
    }

    /// <summary>A waiting aircraft as one pass judged it, applied once every waiting aircraft has been judged.</summary>
    private readonly record struct StandWaitVerdict(AircraftState Aircraft, TaxiingPhase Taxi, StandWaitOutcome Outcome, StandTurnBlock? Block);

    /// <summary>The aircraft that blocks a turn off a stand, and the callsign the wait is for (<see cref="TaxiingPhase.StandWaitFor"/>).</summary>
    internal readonly record struct StandTurnBlock(AircraftState Blocker, string WaitFor);

    /// <summary>
    /// The aircraft waiting on their stand, judged ahead of every pair so the rest of the pass sees each as parked or as taxiing:
    /// a taxi whose first turn a parked aircraft blocks (<see cref="TaxiingPhase.WaitsOnStand"/>). One still blocked is held at 0
    /// with the blocker as its yield target; one no longer blocked ends its wait, unless a HOLD or GIVEWAY keeps it on its stand until
    /// it is released. One told to break ends its wait now; a HOLD or GIVEWAY spends the BREAK, and the wait goes on after the release.
    /// A wait once begun outlasts the blocker's push (<see cref="KeepsStandWait"/>). Every one is judged against the state the pass
    /// began with, and the verdicts applied after (<see cref="HoldAircraftWaitingOnStands"/>), so the order of the list changes nothing.
    /// </summary>
    private static List<StandWaitVerdict> JudgeStandWaits(List<AircraftState> aircraft)
    {
        List<StandWaitVerdict> verdicts = [];
        foreach (AircraftState ac in aircraft)
        {
            if (ac.Phases?.CurrentPhase is TaxiingPhase { WaitsOnStand: true } taxi)
            {
                verdicts.Add(JudgeStandWait(ac, taxi, aircraft));
            }
        }

        return verdicts;
    }

    private static StandWaitVerdict JudgeStandWait(AircraftState ac, TaxiingPhase taxi, List<AircraftState> aircraft)
    {
        if ((ac.Ground.ConflictBreakRemainingSeconds > 0) && (ac.Ground.Hold is null))
        {
            // A BREAK makes the aircraft go now. Under a HOLD or GIVEWAY it is judged as held: the hold spends a break when given.
            return new StandWaitVerdict(ac, taxi, StandWaitOutcome.Ends, null);
        }

        if (!taxi.Navigator.HasPrimitive)
        {
            // Restored without the turn it waits for: it keeps waiting until its phase has built it again.
            return new StandWaitVerdict(ac, taxi, StandWaitOutcome.Keeps, null);
        }

        if (StandWaitBlock(ac, taxi.StandWaitFor, aircraft) is { } block)
        {
            return new StandWaitVerdict(ac, taxi, StandWaitOutcome.Blocked, block);
        }

        // Held, the aircraft has not moved: it stays on its stand, and can be pushed from it, until the hold is released.
        return new StandWaitVerdict(ac, taxi, (ac.Ground.Hold is null) ? StandWaitOutcome.Ends : StandWaitOutcome.Keeps, null);
    }

    private static void ApplyStandWait(StandWaitVerdict verdict)
    {
        (AircraftState ac, TaxiingPhase taxi, StandWaitOutcome outcome, StandTurnBlock? block) = verdict;
        if (outcome == StandWaitOutcome.Ends)
        {
            taxi.EndStandWait(ac);
            return;
        }

        if (block is not { } blocked)
        {
            ac.Ground.SpeedLimit = 0;
            return;
        }

        AircraftState blocker = blocked.Blocker;
        taxi.WaitOnStandFor(blocked.WaitFor);
        double distFt = GeoMath.DistanceNm(ac.Position, blocker.Position) * FtPerNm;
        ApplyMinLimit(ac, 0, new LimitCause("waits on the stand", blocker, distFt, RoomFt: null, StopClosure.None), EdgeKind.Hard);
        ac.Ground.AutoYieldTarget = blocker.Callsign;
        ac.Ground.AutoYieldIsFollowing = false;
    }

    /// <summary>
    /// What keeps <paramref name="aircraft"/> waiting on its stand: the one of <paramref name="others"/> that can keep a wait on
    /// (<see cref="KeepsStandWait"/>) met first in the turn it waits to start (<see cref="FirstInStandTurn"/>), with the aircraft the
    /// wait is for: <paramref name="waitedFor"/> while that one is still in the turn, though another may be met first and be named,
    /// else the blocker. Null when none would stop the turn.
    /// </summary>
    private static StandTurnBlock? StandWaitBlock(AircraftState aircraft, string? waitedFor, IReadOnlyList<AircraftState> others)
    {
        List<AircraftState> keeping = [.. others.Where(other => KeepsStandWait(other, waitedFor))];
        if (FirstInStandTurn(aircraft, keeping) is not { } blocker)
        {
            return null;
        }

        bool waitedForInTurn = FirstInStandTurn(aircraft, [.. keeping.Where(other => IsStandWaitFor(other, waitedFor))]) is not null;
        return new StandTurnBlock(blocker, (waitedForInTurn && (waitedFor is not null)) ? waitedFor : blocker.Callsign);
    }

    /// <summary>
    /// Whether <paramref name="other"/> can keep an aircraft waiting on its stand: the aircraft it waits for
    /// (<paramref name="waitedFor"/>), whatever that one is doing, and any other that is on its stand, parked or held, under a hold or
    /// under a tug. One taxiing past is not waited for.
    /// </summary>
    private static bool KeepsStandWait(AircraftState other, string? waitedFor) =>
        IsStandWaitFor(other, waitedFor)
        || StandPresence.IsStillOnStand(other)
        || Rests(other)
        || other.Ground.IsImmobile
        || (other.Phases?.CurrentPhase is HoldingAfterPushbackPhase or PushbackPhase or TugReleasePhase);

    private static bool IsStandWaitFor(AircraftState other, string? waitedFor) =>
        string.Equals(other.Callsign, waitedFor, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What blocks the turn <paramref name="aircraft"/>'s taxi starts with (<see cref="FirstInStandTurn"/>), so that the taxi waits
    /// on its stand; null when nothing does. A taxi given at the stand starts a wait for an aircraft at its stand, a push off its
    /// stand that has not moved included (<see cref="StandPresence.IsParkedOnStandForOthers"/>); one given while the aircraft
    /// already waits there for <paramref name="waitedFor"/> keeps it under the test each pass keeps it by
    /// (<see cref="StandWaitBlock"/>), so a blocker already under a tug still counts.
    /// </summary>
    internal static StandTurnBlock? FindStandTurnBlocker(AircraftState aircraft, IReadOnlyList<AircraftState> others, string? waitedFor)
    {
        if (waitedFor is not null)
        {
            return StandWaitBlock(aircraft, waitedFor, others);
        }

        List<AircraftState> onStand = [.. others.Where(o => StandPresence.IsParkedOnStandForOthers(o) || StandPresence.IsStillOnStand(o))];
        return FirstInStandTurn(aircraft, onStand) is { } blocker ? new StandTurnBlock(blocker, blocker.Callsign) : null;
    }

    /// <summary>
    /// The one of <paramref name="others"/> that would stop <paramref name="aircraft"/> (<see cref="WouldStopForParked"/>), judged where
    /// it is now, somewhere on the turn its taxi starts with: the one met first along the turn, the first callsign when two are met
    /// at once. Null when none would, or when the taxi starts with no slow turn.
    /// </summary>
    private static AircraftState? FirstInStandTurn(AircraftState aircraft, IReadOnlyList<AircraftState> others)
    {
        if (aircraft.Phases?.CurrentPhase is not TaxiingPhase { Navigator.CurrentSlowTurn: { } turn })
        {
            return null;
        }

        List<AircraftState> near = [.. others.Where(other => IsWithinReach(aircraft, turn, other))];
        near.Sort(static (a, b) => string.CompareOrdinal(a.Callsign, b.Callsign));
        int steps = (near.Count == 0) ? -1 : (int)Math.Ceiling(turn.SweepDeg / StandTurnSampleDeg);
        for (int step = 0; step <= steps; step++)
        {
            double sweptDeg = Math.Min(step * StandTurnSampleDeg, turn.SweepDeg);
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, sweptDeg);
            if (near.Find(other => WouldStopForParked(aircraft, position, headingDeg, other)) is { } blocker)
            {
                return blocker;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="other"/> is an aircraft on the ground other than <paramref name="aircraft"/>, near enough for its
    /// stop ring to reach some point of <paramref name="turn"/>. Told apart by callsign: a dry-run dispatch taxis a clone.
    /// </summary>
    private static bool IsWithinReach(AircraftState aircraft, PathPrimitiveSlowTurn turn, AircraftState other)
    {
        if (!other.IsOnGround || string.Equals(other.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        double stopFt = StopDistanceFt(AircraftLength.ResolveFt(other.AircraftType), AircraftLength.ResolveFt(aircraft.AircraftType));
        double fromCenterFt = GeoMath.DistanceNm(new LatLon(turn.CenterLat, turn.CenterLon), other.Position) * FtPerNm;
        return fromCenterFt <= turn.RadiusFt + stopFt;
    }
}
