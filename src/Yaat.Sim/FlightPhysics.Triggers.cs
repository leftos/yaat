using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;

namespace Yaat.Sim;

/// <summary>Judges command completion and the triggers that release queued blocks, and cancels assigned speeds at the final-approach gate.</summary>
public static partial class FlightPhysics
{
    private static void UpdateBlockCompletion(AircraftState aircraft, CommandBlock block, double deltaSeconds, TerminalSpeedCylinders cylinders)
    {
        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.IsComplete)
            {
                continue;
            }

            cmd.IsComplete = cmd.Type switch
            {
                TrackedCommandType.Heading => IsHeadingReached(aircraft),
                // On the ground the altitude loop never runs (UpdateAltitude early-returns), so the
                // target can't be reached and nulled; treat a grounded altitude assignment as
                // accepted-and-pending — the chain advances while TargetAltitude stays armed for departure.
                TrackedCommandType.Altitude => (aircraft.Targets.TargetAltitude is null) || aircraft.IsOnGround,
                // A speed the 91.117 clamp holds the aircraft short of keeps its target standing (ArriveAtGoal), so the
                // assignment being flown out no longer shows as a null target; the aircraft is at the fastest speed it
                // may fly here and the instruction is as done as it can be, which is what the chain advances on.
                TrackedCommandType.Speed => (aircraft.Targets.TargetSpeed is null) || IsSpeedAssignmentHeldAtSpeedLimit(aircraft, cylinders),
                TrackedCommandType.Navigation => IsNavigationFinished(aircraft, cmd),
                TrackedCommandType.Established => IsEstablishedOnRoute(aircraft),
                TrackedCommandType.Immediate => true,
                TrackedCommandType.Wait => CheckWaitComplete(block, aircraft, deltaSeconds),
                _ => true,
            };
        }
    }

    /// <summary>
    /// Whether a navigation command is finished: a direct or CFIX once its last typed fix was sequenced, at the fly-by turn
    /// (<see cref="TrackedCommand.HasReachedFix"/>), and any of them once no route is left to fly.
    /// </summary>
    private static bool IsNavigationFinished(AircraftState aircraft, TrackedCommand cmd) => !aircraft.Targets.HasRouteToFly || cmd.HasReachedFix;

    private static bool IsHeadingReached(AircraftState aircraft)
    {
        if (aircraft.Targets.HasRouteToFly)
        {
            return false;
        }

        if (aircraft.Targets.TargetTrueHeading is not { } target)
        {
            return true;
        }

        double diff = NormalizeAngle(aircraft.TrueHeading.Degrees - target.Degrees);
        return Math.Abs(diff) < HeadingSnapDeg;
    }

    /// <summary>
    /// Whether a JRADI or JAWY follow-on is established: its intercept has applied (the block is only checked once applied)
    /// and the ground track is within the radial-intercept tolerance of the course to the active fix, the inbound course or the
    /// airway leg. Track, not heading: in a crosswind the aircraft holds a wind-corrected heading off the course it flies. A
    /// route already flown out counts as established, so the chain never waits past the fix.
    /// </summary>
    private static bool IsEstablishedOnRoute(AircraftState aircraft)
    {
        NavigationTarget? active = aircraft.Targets.NavigationRoute.Find(t => !t.IsClearanceLimitDirect);
        if (active is null)
        {
            return true;
        }

        double course = GeoMath.BearingTo(aircraft.Position, active.Position);
        return Math.Abs(NormalizeAngle(aircraft.TrueTrack.Degrees - course)) < RadialInterceptDeg;
    }

    private static bool CheckWaitComplete(CommandBlock block, AircraftState aircraft, double deltaSeconds)
    {
        if (block.WaitRemainingSeconds > 0)
        {
            block.WaitRemainingSeconds -= deltaSeconds;
            block.IsWaitCounting = block.WaitRemainingSeconds > 0;
            return !block.IsWaitCounting;
        }

        if (block.WaitRemainingDistanceNm > 0)
        {
            double distanceTraveled = (aircraft.GroundSpeed / 3600.0) * deltaSeconds;
            block.WaitRemainingDistanceNm -= distanceTraveled;
            block.IsWaitCounting = block.WaitRemainingDistanceNm > 0;
            return !block.IsWaitCounting;
        }

        return true;
    }

    private static bool IsTriggerMet(AircraftState aircraft, CommandBlock block, double deltaSeconds, Func<string, AircraftState?>? aircraftLookup)
    {
        BlockTrigger trigger = block.Trigger!;
        return trigger.Type switch
        {
            BlockTriggerType.ReachAltitude => trigger.Altitude.HasValue
                && Math.Abs(aircraft.Altitude - trigger.Altitude.Value) < ReachAltitudeToleranceFt(aircraft, deltaSeconds),
            BlockTriggerType.ReachFix => trigger.FixLat.HasValue
                && trigger.FixLon.HasValue
                && GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.FixLat.Value, trigger.FixLon.Value)) < NavArrivalNm,
            BlockTriggerType.InterceptRadial => trigger.FixLat.HasValue
                && trigger.FixLon.HasValue
                && trigger.TrueRadial.HasValue
                && IsRadialIntercepted(aircraft, trigger),
            BlockTriggerType.ReachFrdPoint => trigger.TargetLat.HasValue
                && trigger.TargetLon.HasValue
                && GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.TargetLat.Value, trigger.TargetLon.Value)) < FrdArrivalNm,
            BlockTriggerType.GiveWay => IsQueuedGiveWayMet(aircraft, trigger, aircraftLookup),
            BlockTriggerType.DistanceFinal => IsDistanceFinalMet(aircraft, trigger),
            BlockTriggerType.OnHandoff => aircraft.Track.HandoffAccepted,
            BlockTriggerType.AtGroundEntity => IsGroundEntityReached(aircraft, trigger),
            BlockTriggerType.EnteringHoldingAfterExit => aircraft.Phases?.CurrentPhase is Yaat.Sim.Phases.Ground.HoldingAfterExitPhase,
            BlockTriggerType.AfterRunwayCrossing => IsAfterRunwayCrossingMet(aircraft, block),
            BlockTriggerType.AfterCycleTerminator => IsAfterCycleTerminatorMet(aircraft, block),
            BlockTriggerType.AfterDepartureTurnGate => IsAfterDepartureTurnGateMet(aircraft, block),
            _ => true,
        };
    }

    /// <summary>
    /// Capture band for a <see cref="BlockTriggerType.ReachAltitude"/> trigger. The altitude is
    /// only sampled once per tick, so a fixed band narrower than one tick of travel can be
    /// stepped clean over — an expedited dive covers well over 20 ft per sub-tick, and the
    /// trigger would then never fire. Widening the band to one tick of travel guarantees at
    /// least one sample lands inside it.
    /// </summary>
    private static double ReachAltitudeToleranceFt(AircraftState aircraft, double deltaSeconds) =>
        Math.Max(AltitudeSnapFt, Math.Abs(aircraft.VerticalSpeed) / 60.0 * deltaSeconds);

    /// <summary>
    /// Whether <paramref name="follow"/> is done crossing <paramref name="runway"/>: its crossing clearance spent (off the pavement)
    /// and the follower's tail and wingtips past its bars (no longer among <see cref="Yaat.Sim.Phases.Ground.FollowingPhase.ExitingRunways"/>).
    /// </summary>
    private static bool IsDoneCrossing(Yaat.Sim.Phases.Ground.FollowingPhase follow, RunwayIdentifier runway) =>
        !follow.CrossingClearedRunways.Any(r => r.Overlaps(runway)) && !follow.ExitingRunways.Any(r => r.Overlaps(runway));

    /// <summary>
    /// Latches <see cref="CommandBlock.TriggerMet"/> on every other unapplied block of <paramref name="aircraft"/>'s queue waiting on
    /// the same follow crossing as <paramref name="met"/>, so the blocks chained behind it are not stranded once it changes the phase.
    /// </summary>
    private static void LatchSiblingFollowCrossingTriggers(AircraftState aircraft, CommandBlock met, IReadOnlyList<RunwayIdentifier> runways)
    {
        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (
                !ReferenceEquals(block, met)
                && !block.IsApplied
                && (block.Trigger is { Type: BlockTriggerType.AfterRunwayCrossing, FollowCrossingRunways: { } other })
                && other.SequenceEqual(runways)
            )
            {
                block.TriggerMet = true;
            }
        }
    }

    /// <summary>
    /// Latches when the aircraft enters <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/>,
    /// fires once it has exited that phase — regardless of what phase comes
    /// next. The latch is the load-bearing piece: it distinguishes the
    /// pre-crossing armed state (where the aircraft is still in
    /// <see cref="Yaat.Sim.Phases.Ground.HoldingShortPhase"/> or
    /// <see cref="Yaat.Sim.Phases.Ground.TaxiingPhase"/> heading toward the
    /// crossing) from the post-crossing fired state (where the aircraft may
    /// land directly in HoldingShortPhase of the next parallel runway with no
    /// taxiing gap, as at OAK 28R→28L on taxiway B).
    /// </summary>
    private static bool IsAfterRunwayCrossingMet(AircraftState aircraft, CommandBlock block)
    {
        Phase? phase = aircraft.Phases?.CurrentPhase;

        // A FOLLOWG follower crosses inside its follow, never in a CrossingRunwayPhase: the trigger fires once the follow is done with
        // every runway the CROSS named. The blocks chained with this one share its trigger and fire behind it by the `;` rules, even
        // once the block that fired has changed the phase.
        if (block.Trigger!.FollowCrossingRunways is { } followRunways)
        {
            if ((phase is not Yaat.Sim.Phases.Ground.FollowingPhase follow) || !followRunways.All(r => IsDoneCrossing(follow, r)))
            {
                return false;
            }

            LatchSiblingFollowCrossingTriggers(aircraft, block, followRunways);
            return true;
        }

        if (phase is Yaat.Sim.Phases.Ground.CrossingRunwayPhase)
        {
            block.TriggerCrossingObserved = true;
            return false;
        }

        return block.TriggerCrossingObserved;
    }

    /// <summary>
    /// Latches when the aircraft enters a cycle-terminator phase — touch-and-go, stop-and-go,
    /// low approach or go-around — and fires once it has left that phase and is airborne again.
    /// The latch is what makes the trigger mean "after the next one": an aircraft issued
    /// <c>OTG</c> while already climbing out has no terminator behind it, so the block simply
    /// waits for the next circuit rather than firing immediately. The airborne check keeps a
    /// stop-and-go from firing during its stop on the runway, where the phase has ended for the
    /// roll but the aircraft has not gone anywhere yet.
    /// </summary>
    internal static bool IsAfterCycleTerminatorMet(AircraftState aircraft, CommandBlock block)
    {
        // A terminator held behind a boundary hold is still the terminator: the climb-out after it has not begun.
        Phase? phase = aircraft.Phases?.EffectivePhase;
        if (
            phase
            is Yaat.Sim.Phases.Tower.TouchAndGoPhase
                or Yaat.Sim.Phases.Tower.StopAndGoPhase
                or Yaat.Sim.Phases.Tower.LowApproachPhase
                or Yaat.Sim.Phases.Tower.GoAroundPhase
        )
        {
            block.TriggerTerminatorObserved = true;
            return false;
        }

        if (HasLandedFullStop(aircraft, phase))
        {
            MarkTriggerMissed(block);
            return false;
        }

        return block.TriggerTerminatorObserved && !aircraft.IsOnGround;
    }

    /// <summary>
    /// <see cref="BlockTriggerType.AfterDepartureTurnGate"/>: the direct queued beside a takeoff clearance fires once the
    /// initial climb's turn gate passes (<see cref="Yaat.Sim.Phases.Tower.InitialClimbPhase.TurnGateReached"/>), or, behind a
    /// pattern-exit departure, which flies no initial climb, once its <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>
    /// completed (<see cref="PatternExitVerdict"/>). While the initial climb runs the block latches that it was seen
    /// (<see cref="CommandBlock.TriggerClimbObserved"/>) and, VFR, the runway's departure end; while the aircraft is airborne
    /// ahead of a pattern exit it latches that (<see cref="CommandBlock.TriggerPatternExitObserved"/>). Once the initial climb
    /// is over (a climb that ended under the gate, a SID handed off to its coded legs) the airborne aircraft flies it at once,
    /// VFR only past the departure end (AIM 4-3-3, FIG 4-3-2 Key). It waits while a takeoff or the initial climb is still ahead
    /// under a standing clearance. Otherwise (CTOC on the runway, a rejected takeoff, a helicopter cancelled into a hover, a
    /// pattern exit replaced before it completed) there is no departure to fly it on: the block is marked missed and
    /// <see cref="DiscardMissedTriggerBlocks"/> drops it with the rest of its transmission (P/CG UNABLE).
    /// </summary>
    internal static bool IsAfterDepartureTurnGateMet(AircraftState aircraft, CommandBlock block)
    {
        if ((DepartureTurnGateWhileDeparting(aircraft, block) ?? PatternExitVerdict(aircraft, block)) is { } verdict)
        {
            return verdict;
        }

        if (aircraft.IsOnGround || !block.TriggerClimbObserved)
        {
            MarkTriggerMissed(block);
            return false;
        }

        return block.TriggerDepartureEnd?.IsPassedBy(aircraft.Position) ?? true;
    }

    /// <summary>
    /// The <see cref="IsAfterDepartureTurnGateMet"/> verdict while the departure is still flown: in the initial climb, its turn
    /// gate (latching the climb and, VFR, its departure end on <paramref name="block"/>); false while the aircraft holds its
    /// takeoff clearance; false while it is airborne ahead of a pattern exit that has not completed (latching that). Null once
    /// none of these holds.
    /// </summary>
    private static bool? DepartureTurnGateWhileDeparting(AircraftState aircraft, CommandBlock block)
    {
        if (aircraft.Phases?.EffectivePhase is Yaat.Sim.Phases.Tower.InitialClimbPhase climb)
        {
            block.TriggerClimbObserved = true;
            block.TriggerDepartureEnd = climb.VfrDepartureEnd;
            return climb.TurnGateReached(aircraft);
        }

        if (HoldsTakeoffClearance(aircraft.Phases))
        {
            return false;
        }

        if (aircraft.IsOnGround || (aircraft.Phases?.Phases.Exists(IsPatternExitAhead) != true))
        {
            return null;
        }

        block.TriggerPatternExitObserved = true;
        return false;
    }

    /// <summary>
    /// The <see cref="IsAfterDepartureTurnGateMet"/> verdict behind a pattern exit the block saw ahead
    /// (<see cref="CommandBlock.TriggerPatternExitObserved"/>), once that exit is no longer pending or running: true when its
    /// <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/> completed; otherwise closed traffic, a pattern entry or a vector
    /// took its place, and the block is marked missed. Null for a block that never saw a pattern exit.
    /// </summary>
    private static bool? PatternExitVerdict(AircraftState aircraft, CommandBlock block)
    {
        if (!block.TriggerPatternExitObserved)
        {
            return null;
        }

        if (aircraft.Phases?.Phases.Exists(IsCompletedPatternExit) == true)
        {
            return true;
        }

        MarkTriggerMissed(block);
        return false;
    }

    /// <summary>A pattern exit's terminal leg (<see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>) that completed on its heading.</summary>
    private static bool IsCompletedPatternExit(Phase phase) => phase is Yaat.Sim.Phases.Pattern.PatternExitPhase { Status: PhaseStatus.Completed };

    /// <summary>A pattern exit's terminal leg (<see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>) that is pending or running.</summary>
    private static bool IsPatternExitAhead(Phase phase) =>
        (phase is Yaat.Sim.Phases.Pattern.PatternExitPhase) && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>
    /// The aircraft still holds a takeoff clearance it has not finished flying: one stored for the taxi to the runway, or a
    /// takeoff or initial climb still ahead or running with no line-up-and-wait on the way whose clearance was cancelled.
    /// </summary>
    private static bool HoldsTakeoffClearance(PhaseList? phases)
    {
        if (phases is null)
        {
            return false;
        }

        return (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
            || (phases.Phases.Exists(IsDepartureAhead) && !phases.Phases.Exists(IsUnclearedLineUpAndWait));
    }

    /// <summary>A takeoff (fixed-wing or helicopter) or an initial climb that is pending or running.</summary>
    private static bool IsDepartureAhead(Phase phase) =>
        (phase is Yaat.Sim.Phases.Tower.TakeoffPhase or Yaat.Sim.Phases.Tower.HelicopterTakeoffPhase or Yaat.Sim.Phases.Tower.InitialClimbPhase)
        && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>A pending or running line-up-and-wait whose takeoff clearance was cancelled.</summary>
    private static bool IsUnclearedLineUpAndWait(Phase phase) =>
        (phase is Yaat.Sim.Phases.Tower.LinedUpAndWaitingPhase { HasTakeoffClearance: false })
        && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>
    /// The aircraft has ended the cycle on the runway instead of climbing out of it: rolling out from a
    /// full-stop landing, or already off the runway. Detected the same way the terminator latch is —
    /// from the phase the aircraft is in — so a block armed on the approach and a block that latched
    /// during the terminator are both caught.
    /// </summary>
    private static bool HasLandedFullStop(AircraftState aircraft, Yaat.Sim.Phases.Phase? phase) =>
        (phase is Yaat.Sim.Phases.Ground.RunwayExitPhase or Yaat.Sim.Phases.Ground.HoldingAfterExitPhase)
        || ((phase is Yaat.Sim.Phases.Tower.LandingPhase or Yaat.Sim.Phases.Tower.HelicopterLandingPhase) && aircraft.IsOnGround);

    /// <summary>
    /// A latched condition can no longer be met: for <c>OTG</c> the aircraft landed full stop, so there is no climb-out for
    /// the block to fire on; for the departure turn gate there is no departure left. Only the flag is set here; the removal and the warning belong
    /// to <see cref="DiscardMissedTriggerBlocks"/>, which runs where the block list may be
    /// mutated. An aircraft cleared for the option becomes a departure only once it touches down and
    /// continues (7110.65 §3-8-2); a full stop ends the cycle instead, and the pilot simply could not
    /// comply with the queued instruction — P/CG UNABLE.
    /// </summary>
    private static void MarkTriggerMissed(CommandBlock block) => block.TriggerMissed = true;

    /// <summary>
    /// Drops the blocks whose <see cref="BlockTriggerType.AfterCycleTerminator"/> or
    /// <see cref="BlockTriggerType.AfterDepartureTurnGate"/> condition was marked missed
    /// (<see cref="MarkTriggerMissed"/>), and tells the RPO. Done here rather than at
    /// detection time because the detection runs inside the queue scans, which must not mutate the block
    /// list under themselves; one pass at the top of the queue update owns the removal.
    ///
    /// <para>The rest of the missed block's own transmission goes with it
    /// (<see cref="CommandQueue.DiscardChainRemainder"/>, the same abort a fire-time failure runs): the
    /// follow-on instructions were premised on the one that can no longer happen. The warning quotes the
    /// source text verbatim — never through a runway de-padder, which would turn the <c>015</c> of
    /// <c>OTG MLT 28R 015</c> into a <c>15</c> that reads as a runway.</para>
    /// </summary>
    private static void DiscardMissedTriggerBlocks(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        for (int i = queue.Blocks.Count - 1; i >= 0; i--)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || !block.TriggerMissed || !IsDroppedWhenMissed(block.Trigger))
            {
                continue;
            }

            List<string> discarded = queue.DiscardChainRemainder(block);
            int index = queue.Blocks.IndexOf(block);
            if (index >= 0)
            {
                queue.Blocks.RemoveAt(index);
            }

            string src = !string.IsNullOrEmpty(block.SourceCommandText)
                ? block.SourceCommandText
                : (!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
            string warning = $"{aircraft.Callsign} {src}: unable — {MissedReason(block)}";
            if (discarded.Count > 0)
            {
                warning += $" — rest of transmission discarded: {string.Join("; ", discarded)}";
            }
            aircraft.PendingWarnings.Add(warning);
        }
    }

    /// <summary>A trigger whose missed block is dropped by <see cref="DiscardMissedTriggerBlocks"/>.</summary>
    private static bool IsDroppedWhenMissed(BlockTrigger? trigger) =>
        trigger?.Type is BlockTriggerType.AfterCycleTerminator or BlockTriggerType.AfterDepartureTurnGate;

    /// <summary>
    /// Why a missed block's condition can no longer be met, as its warning words it: behind a takeoff clearance, a pattern exit
    /// replaced before it completed or a clearance that no longer stands; for <c>OTG</c>, a full-stop landing.
    /// </summary>
    private static string MissedReason(CommandBlock block) =>
        block.Trigger?.Type is not BlockTriggerType.AfterDepartureTurnGate ? "landed full stop"
        : block.TriggerPatternExitObserved ? "the pattern exit was cancelled"
        : "no longer cleared for takeoff";

    private static bool IsGroundEntityReached(AircraftState aircraft, BlockTrigger trigger)
    {
        // Taxiway-only triggers fire from TaxiingPhase via NotifyGroundEntityReached;
        // there's no per-tick "am I on taxiway X" check here. The route cursor is the
        // source of truth and only the phase callback knows when it transitions.
        if (trigger.GroundKind == GroundEntityKind.Taxiway)
        {
            return false;
        }

        if (!trigger.FixLat.HasValue || !trigger.FixLon.HasValue)
        {
            return false;
        }

        return GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.FixLat.Value, trigger.FixLon.Value)) < GroundArrivalNm;
    }

    internal static bool IsGiveWayMet(AircraftState aircraft, BlockTrigger trigger, Func<string, AircraftState?>? aircraftLookup)
    {
        if (trigger.TargetCallsign is null || aircraftLookup is null)
        {
            return true;
        }

        AircraftState? target = aircraftLookup(trigger.TargetCallsign);
        if (target is null || !target.IsOnGround)
        {
            // Target is gone or airborne — no conflict
            return true;
        }

        // The held aircraft proceeds only when the target is no longer in the way:
        // either behind us (opposite-direction case) or ahead and moving away
        // (same-direction case). Distance alone is not a release condition — for
        // ground BEHIND, the target is virtually always >0.1 nm away when the
        // command is issued (that's the point of issuing it).
        double headingDiff = Math.Abs(aircraft.TrueHeading.Degrees - target.TrueHeading.Degrees);
        if (headingDiff > 180)
        {
            headingDiff = 360 - headingDiff;
        }

        double bearingToTarget = GeoMath.BearingTo(aircraft.Position, target.Position);
        double diffToTarget = Math.Abs(aircraft.TrueHeading.Degrees - bearingToTarget);
        if (diffToTarget > 180)
        {
            diffToTarget = 360 - diffToTarget;
        }

        // Opposite direction: conflict resolved when no longer head-on
        if (headingDiff > 120)
        {
            return diffToTarget > 90;
        }

        // Same direction: conflict resolved when target is ahead of us
        if (headingDiff < 60)
        {
            return diffToTarget < 90;
        }

        // Neither same nor opposite — no conflict
        return true;
    }

    /// <summary>
    /// The trigger of a GiveWay block queued behind other blocks. The route the aircraft is driving decides first, as in
    /// <see cref="JudgeGiveWay"/>: what the routes say is final, either way
    /// (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>: a crossing, or
    /// decided at the from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>)). With no node to decide, the geometry of
    /// <see cref="IsGiveWayMet"/> stands when the target drives a route, and the block waits when it drives none. With no route of
    /// its own to judge, the geometry stands.
    /// </summary>
    private static bool IsQueuedGiveWayMet(AircraftState aircraft, BlockTrigger trigger, Func<string, AircraftState?>? aircraftLookup)
    {
        if (
            (trigger.TargetCallsign is not { } targetCallsign)
            || (aircraftLookup?.Invoke(targetCallsign) is not { IsOnGround: true } target)
            || (Phases.Ground.FollowingPhase.DrivenRouteOf(aircraft) is not { } route)
        )
        {
            return IsGiveWayMet(aircraft, trigger, aircraftLookup);
        }

        GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target, route);
        // Traffic driving no route is not met by the geometry: nothing shows it has passed.
        bool met = verdict?.Clear ?? (DrivesGiveWayTrafficRoute(target) && IsGiveWayMet(aircraft, trigger, aircraftLookup));
        if (LatchGiveWayJudgement(trigger, met, verdict?.Junction.NodeId))
        {
            Log.QueuedGIVEWAYForBehindMetDeciding(aircraft.Callsign, targetCallsign, met, verdict?.Junction.NodeId, verdict?.Junction.TailPastFt);
        }

        return met;
    }

    private static bool IsDistanceFinalMet(AircraftState aircraft, BlockTrigger trigger)
    {
        if (trigger.DistanceFinalNm is not { } distNm)
        {
            return false;
        }

        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        if (runway is null)
        {
            return false;
        }

        double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
        return dist <= distNm;
    }

    /// <summary>
    /// Releases ATC speed restrictions at the final gate, the published FAF or 5 nm final, whichever is closer to the runway
    /// (7110.65 §5-7-1.b.4): the controller can no longer adjust the
    /// speed, so the explicit assignment is dropped, and with it the controller crossing speeds still on the route, and
    /// the pilot owns the approach speed — but the aircraft must never accelerate with the runway in sight, so the
    /// last-assigned speed is retained as a ceiling (<see cref="ReleaseSpeedAssignmentAtGate"/>). A phase that owns
    /// speed (an active instrument approach, final) clears the ceiling instead of holding it. An aircraft inbound to land
    /// with neither an explicit speed nor a route, and a departure or a go-around, are untouched, and a forced assignment
    /// (SPEEDF / SPEEDN) is exempt so the controller's override persists. Called from Update() after UpdateSpeed(); the
    /// stale ceiling is cleared on go-around (GoAroundPhase.OnStart) so the missed-approach climb is not capped.
    /// </summary>
    private static void AutoCancelSpeedAtFinal(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;

        // Nothing to release without an explicit speed and with no route a crossing speed could sit on, and a forced
        // assignment is exempt from the gate altogether.
        if (targets.SpeedOverridesFinalGate || (!targets.HasExplicitSpeedCommand && !targets.HasRouteToFly))
        {
            return;
        }

        if (Commands.FlightCommandHandler.InsideFinalGate(aircraft) is not { } gate)
        {
            return;
        }

        // A controller crossing speed on a fix still ahead inside the gate ends here: the pilot flies the approach speed
        // from the gate, and nothing rides on a crossing the controller may no longer adjust.
        bool crossingEnded = CancelControllerCrossingSpeedsInsideFinalGate(aircraft, gate);
        if (!crossingEnded && !targets.HasExplicitSpeedCommand)
        {
            return;
        }

        if (crossingEnded)
        {
            targets.AssignedSpeed = null;
        }

        ReleaseSpeedAssignmentAtGate(aircraft);
    }

    /// <summary>
    /// Drops the ATC speed assignment at the gate so the pilot owns the approach speed, and leaves the aircraft unable to
    /// accelerate: the target goes, and either the phase that owns speed keeps the ceiling cleared or the last-assigned
    /// speed stays as a ceiling at the lower of the existing ceiling, the speed the controller last commanded and the
    /// present IAS.
    /// </summary>
    private static void ReleaseSpeedAssignmentAtGate(AircraftState aircraft)
    {
        // The speed the controller last commanded, read before the assignment is released.
        double reference = aircraft.Targets.TargetSpeed ?? aircraft.Targets.SpeedCeiling ?? aircraft.IndicatedAirspeed;

        aircraft.Targets.TargetSpeed = null;
        aircraft.Targets.HasExplicitSpeedCommand = false;
        aircraft.Targets.SpeedCommandIsControllerIssued = false;
        aircraft.Targets.SpeedMaxHeld = false;
        aircraft.Targets.AssignedSpeedTransmissionId = null;
        aircraft.Targets.SpeedFloor = null;

        // A phase that owns speed (pattern legs, an active instrument approach, final) keeps the aircraft from
        // accelerating on its own — clear the ceiling outright. Otherwise the auto speed schedule would re-accelerate a
        // hand-vectored inbound toward the descent default, so retain the last-assigned speed as a ceiling: the aircraft
        // holds it or eases down to its approach speed but can never speed back up.
        if ((aircraft.Phases?.ActiveApproach is not null) || (aircraft.Phases?.CurrentPhase?.ManagesSpeed == true))
        {
            aircraft.Targets.SpeedCeiling = null;
            return;
        }

        double ceiling = aircraft.Targets.SpeedCeiling is { } existing ? Math.Min(existing, aircraft.IndicatedAirspeed) : aircraft.IndicatedAirspeed;
        aircraft.Targets.SpeedCeiling = Math.Min(reference, ceiling);
    }

    /// <summary>
    /// Ends the controller speeds on the fixes still ahead inside the final gate (the published FAF or five miles, whichever
    /// is closer to the runway): a fix whose crossing speed a controller set loses the restriction and its stamp, and every
    /// controller-marked fix inside the gate loses its speed reverts, so nothing crosses at a speed the controller may no
    /// longer assign and nothing is restored past the gate. A speed the procedure publishes stays. Returns whether a
    /// crossing speed was ended.
    /// </summary>
    private static bool CancelControllerCrossingSpeedsInsideFinalGate(AircraftState aircraft, Commands.FlightCommandHandler.FinalGate gate)
    {
        LatLon threshold = LandingThreshold.Resolve(gate.Runway, aircraft.Ground.Layout);
        double limitNm = gate.LimitNm;
        bool crossingEnded = false;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            if (!IsControllerSetSpeed(fix) || (GeoMath.DistanceNm(fix.Position, threshold) > limitNm))
            {
                continue;
            }

            if (fix.SpeedTransmissionId is not null)
            {
                fix.SpeedRestriction = null;
                fix.SpeedTransmissionId = null;
                crossingEnded = true;
            }

            Commands.NavigationCommandHandler.ClearSpeedReverts(fix);
        }

        return crossingEnded;
    }

    private static bool IsRadialIntercepted(AircraftState aircraft, BlockTrigger trigger)
    {
        double bearing = GeoMath.BearingTo(new LatLon(trigger.FixLat!.Value, trigger.FixLon!.Value), aircraft.Position);
        double diff = Math.Abs(NormalizeAngle(bearing - trigger.TrueRadial!.Value));
        return diff < RadialInterceptDeg;
    }

    private static void TrackFrdMiss(AircraftState aircraft, CommandBlock block)
    {
        if (
            block.TriggerMissed
            || block.Trigger?.Type is not BlockTriggerType.ReachFrdPoint
            || !block.Trigger.TargetLat.HasValue
            || !block.Trigger.TargetLon.HasValue
        )
        {
            return;
        }

        double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(block.Trigger.TargetLat.Value, block.Trigger.TargetLon.Value));

        if (dist < block.TriggerClosestApproach)
        {
            block.TriggerClosestApproach = dist;
        }
        else if (block.TriggerClosestApproach < FrdMissThresholdNm && dist > block.TriggerClosestApproach + FrdMissDepartureNm)
        {
            block.TriggerMissed = true;
            string fixName = block.Trigger.FixName ?? "?";
            string radial = block.Trigger.IssuedRadial?.ToString("D3", CultureInfo.InvariantCulture) ?? "???";
            string distNm = block.Trigger.DistanceNm?.ToString("D3", CultureInfo.InvariantCulture) ?? "???";
            aircraft.PendingWarnings.Add($"Missed condition at {fixName} R{radial} D{distNm} " + $"(closest: {block.TriggerClosestApproach:F1} NM)");
        }
    }
}

internal static partial class FlightPhysicsTriggersLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Queued GIVEWAY for {Callsign} behind {Target}: met={Met}, deciding node {Node}, tail past {TailPast:F0} ft"
    )]
    internal static partial void QueuedGIVEWAYForBehindMetDeciding(
        this ILogger logger,
        string callsign,
        string target,
        bool met,
        int? node,
        double? tailPast
    );
}
