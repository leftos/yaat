using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>Holds and releases ground aircraft that give way to traffic, and completes altitude commands on the ground.</summary>
public static partial class FlightPhysics
{
    /// <summary>
    /// Per-tick idle timer for ground aircraft. Accumulates the time an aircraft has been
    /// stopped (so a held aircraft can tell how long its yield target has been stationary)
    /// and resets the moment it moves or goes airborne.
    /// </summary>
    internal static void UpdateGroundStationaryTimer(AircraftState aircraft, double deltaSeconds)
    {
        if (aircraft.IsOnGround && aircraft.GroundSpeed <= GiveWayConstants.StationarySpeedThresholdKts)
        {
            aircraft.Ground.StationarySeconds += deltaSeconds;
        }
        else
        {
            aircraft.Ground.StationarySeconds = 0;
        }
    }

    /// <summary>
    /// Accumulates the time a taxier has been bound at a stop for a tug move (<see cref="AircraftGroundOps.TowHoldElapsedSeconds"/>):
    /// runs every tick while the last ground pass bound it at a stop for a tow (<see cref="AircraftGroundOps.TowHoldStopped"/>)
    /// and it is at or under taxi roll (<see cref="GroundConflictDetector.TaxierRollingKts"/>). The pass that lifts or changes
    /// the hold resets it.
    /// </summary>
    internal static void UpdateTaxierTowHoldTimer(AircraftState aircraft, double deltaSeconds)
    {
        if (aircraft.Ground.TowHoldStopped && (aircraft.GroundSpeed <= GroundConflictDetector.TaxierRollingKts))
        {
            aircraft.Ground.TowHoldElapsedSeconds += deltaSeconds;
        }
    }

    /// <summary>
    /// Releases a direct GIVEWAY hold once the target is no longer in the way. The release is decided by where the two taxi
    /// routes meet (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>, over the whole of
    /// both routes): at a node where they meet across each other, or, for a target running head-on along ours, decided at the
    /// from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>), the hold lasts until the target's tail has cleared it
    /// (<see cref="UpdateSharedNodeGiveWay"/>).
    /// When either drives no route nothing shows the target has passed, and the hold lasts until it is gone or airborne or the
    /// controller releases it. When both routes exist but neither cross nor run head-on, the release is the bearing/heading
    /// geometry in <see cref="IsGiveWayMet"/>, with its safety nets (<see cref="JudgeGiveWay"/>). The traffic's speed never
    /// releases it. The pilot's request about stopped traffic then closes when the hold or the standstill it is about is over.
    /// </summary>
    internal static void UpdateGiveWayResume(AircraftState aircraft, Func<string, AircraftState?>? aircraftLookup, double deltaSeconds)
    {
        ReleaseGiveWayWhenMet(aircraft, aircraftLookup, deltaSeconds);
        StoppedGiveWayRequest.CloseWhenMoot(aircraft, aircraftLookup);
    }

    private static void ReleaseGiveWayWhenMet(AircraftState aircraft, Func<string, AircraftState?>? aircraftLookup, double deltaSeconds)
    {
        if ((aircraft.Ground.Hold is not { Kind: HoldKind.GiveWay, YieldTarget: { } yieldTarget }) || !aircraft.IsOnGround)
        {
            aircraft.Ground.HoldElapsedSeconds = 0;
            return;
        }

        // Still on the landing runway: the give-way is judged (and ages) only once the aircraft taxis.
        if (aircraft.HasGiveWayPendingOnLandingRunway)
        {
            return;
        }

        aircraft.Ground.HoldElapsedSeconds += deltaSeconds;

        if (aircraftLookup is null)
        {
            return;
        }

        AircraftState? target = aircraftLookup(yieldTarget);
        if ((target is null) || !target.IsOnGround)
        {
            Log.GIVEWAYReleasedForIsGoneOr(aircraft.Callsign, yieldTarget);
            ClearGiveWayHold(aircraft);
            return;
        }

        JudgeGiveWay(aircraft, yieldTarget, target, aircraftLookup);
    }

    /// <summary>
    /// The judgement of <paramref name="aircraft"/>'s GIVEWAY to <paramref name="target"/>, both on the ground. Routes that meet
    /// across each other at a node the target has still to clear, or whose target runs head-on along ours (decided at the
    /// from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>)), are decided there
    /// (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>, <see cref="UpdateSharedNodeGiveWay"/>),
    /// and nothing else releases the hold before it. With a route missing on either side, the hold is kept
    /// (<see cref="KeepGiveWayForRoutelessTraffic"/>). Otherwise, the routes not meeting, in order
    /// (<see cref="JudgeGiveWayWhereRoutesDoNotMeet"/>): a hold past its safety timeout (<see cref="UpdateGiveWaySafetyTimeout"/>);
    /// the pass geometry of <see cref="IsGiveWayMet"/>, kept while head-on routes still share an upcoming node; and the stalemate
    /// bypass of a stationary target (<see cref="UpdateStationaryTargetBypass"/>).
    /// The safety timeout and the bypass are for direct holds only: a deferred GIVEWAY
    /// and a queued GiveWay block (<see cref="IsQueuedGiveWayMet"/>) take the same shared-node judgement, wait while the target runs
    /// head-on along the route, and otherwise keep the pure geometry.
    /// </summary>
    private static void JudgeGiveWay(AircraftState aircraft, string yieldTarget, AircraftState target, Func<string, AircraftState?> aircraftLookup)
    {
        if (GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target) is { } verdict)
        {
            UpdateSharedNodeGiveWay(aircraft, target, verdict.Junction, verdict.Clear);
            return;
        }

        if (!HasGiveWayRoutes(aircraft, target))
        {
            KeepGiveWayForRoutelessTraffic(aircraft, yieldTarget, target);
            return;
        }

        JudgeGiveWayWhereRoutesDoNotMeet(aircraft, yieldTarget, target, aircraftLookup);
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/> drives a route and <paramref name="target"/> one with a segment
    /// (<see cref="Phases.Ground.FollowingPhase.DrivenRouteOf"/>), the routes
    /// <see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/> judges.
    /// With both, a null verdict means the routes do not meet; without them it means nothing.
    /// </summary>
    internal static bool HasGiveWayRoutes(AircraftState aircraft, AircraftState target) =>
        (Phases.Ground.FollowingPhase.DrivenRouteOf(aircraft) is not null) && DrivesGiveWayTrafficRoute(target);

    /// <summary>
    /// Whether <paramref name="traffic"/> drives a route with a segment (<see cref="Phases.Ground.FollowingPhase.DrivenRouteOf"/>),
    /// the traffic's half of what <see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>
    /// judges. Without one nothing can show the traffic has passed.
    /// </summary>
    internal static bool DrivesGiveWayTrafficRoute(AircraftState traffic) =>
        Phases.Ground.FollowingPhase.DrivenRouteOf(traffic) is { Segments.Count: > 0 };

    /// <summary>
    /// The GIVEWAY of <paramref name="aircraft"/> to <paramref name="target"/> when one of them drives no route: nothing can show the
    /// target has passed, so neither the pass geometry of <see cref="IsGiveWayMet"/>, the safety timeout nor the stationary bypass
    /// releases it, whatever the target's heading, speed or stopped time. It lasts until the target is gone or airborne, the
    /// controller releases it, or both routes exist and decide it. A mutual give-way still breaks its stalemate by the bypass's
    /// lower-callsign tie-break (<see cref="UpdateStationaryTargetBypass"/>).
    /// </summary>
    private static void KeepGiveWayForRoutelessTraffic(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        if (IsMutualGiveWay(aircraft, target))
        {
            UpdateStationaryTargetBypass(aircraft, yieldTarget, target);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptNoRoute, nodeId: null) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.GIVEWAYKeptForARouteIs(aircraft.Callsign, yieldTarget);
        }
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/>'s GIVEWAY to <paramref name="target"/> is held for traffic that has stood still for at
    /// least <see cref="GiveWayConstants.TargetStationaryThresholdSeconds"/>, a hold only the traffic moving on, leaving, or the
    /// controller will end: their routes meet at a node the traffic has still to clear, or one of them drives no route (not the
    /// lower callsign of a mutual give-way with room to pass, which the bypass releases). Where both routes exist and do not meet,
    /// the stationary bypass and the safety timeout decide instead, so it is false.
    /// </summary>
    internal static bool IsHeldForStoppedTraffic(AircraftState aircraft, AircraftState target)
    {
        if (!HasWatchedTrafficStandStill(aircraft, target))
        {
            return false;
        }

        if (GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target) is { } verdict)
        {
            return !verdict.Clear && !IsMutualSharedNodeRelease(aircraft, target);
        }

        if (HasGiveWayRoutes(aircraft, target))
        {
            return false;
        }

        return !IsMutualLowerWithRoomToPass(aircraft, target);
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/>, itself stopped (<see cref="GiveWayConstants.StationarySpeedThresholdKts"/>), has watched
    /// <paramref name="target"/> on the ground stand still for <see cref="GiveWayConstants.TargetStationaryThresholdSeconds"/>: the
    /// shorter of the traffic's own stopped time and the age of the hold, so traffic parked long before the GIVEWAY counts only
    /// from the hold's start.
    /// </summary>
    private static bool HasWatchedTrafficStandStill(AircraftState aircraft, AircraftState target) =>
        target.IsOnGround
        && (aircraft.GroundSpeed <= GiveWayConstants.StationarySpeedThresholdKts)
        && (Math.Min(target.Ground.StationarySeconds, aircraft.Ground.HoldElapsedSeconds) >= GiveWayConstants.TargetStationaryThresholdSeconds);

    /// <summary>
    /// Whether <paramref name="aircraft"/> is the lower callsign of a mutual give-way with <paramref name="target"/>, the one the
    /// tie-breaks let go first.
    /// </summary>
    private static bool IsLowerCallsignOfMutualGiveWay(AircraftState aircraft, AircraftState target) =>
        IsMutualGiveWay(aircraft, target) && (string.CompareOrdinal(aircraft.Callsign, target.Callsign) < 0);

    /// <summary>
    /// The mutual release of <see cref="UpdateSharedNodeGiveWay"/>: <paramref name="aircraft"/> is the lower callsign and
    /// <paramref name="target"/>'s own routes still hold it for this one.
    /// </summary>
    private static bool IsMutualSharedNodeRelease(AircraftState aircraft, AircraftState target) =>
        IsLowerCallsignOfMutualGiveWay(aircraft, target) && (GroundConflictDetector.GiveWayRouteVerdictOf(target, aircraft) is { Clear: false });

    /// <summary>
    /// The mutual release of <see cref="UpdateStationaryTargetBypass"/>: <paramref name="aircraft"/> is the lower callsign and has
    /// lateral room to pass <paramref name="target"/>.
    /// </summary>
    private static bool IsMutualLowerWithRoomToPass(AircraftState aircraft, AircraftState target) =>
        IsLowerCallsignOfMutualGiveWay(aircraft, target) && GroundConflictDetector.HasWingspanLateralClearance(aircraft, target);

    /// <summary>
    /// The judgement of a GIVEWAY whose two routes both exist and neither cross nor run head-on: the safety timeout
    /// (<see cref="UpdateGiveWaySafetyTimeout"/>), then the pass geometry of <see cref="IsGiveWayMet"/>, kept while head-on routes
    /// still share an upcoming node, then the stalemate bypass of a stationary target (<see cref="UpdateStationaryTargetBypass"/>).
    /// </summary>
    private static void JudgeGiveWayWhereRoutesDoNotMeet(
        AircraftState aircraft,
        string yieldTarget,
        AircraftState target,
        Func<string, AircraftState?> aircraftLookup
    )
    {
        if (aircraft.Ground.HoldElapsedSeconds >= GiveWayConstants.SafetyTimeoutSeconds)
        {
            UpdateGiveWaySafetyTimeout(aircraft, yieldTarget, target);
            return;
        }

        var trigger = new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = yieldTarget };
        if (IsGiveWayMet(aircraft, trigger, aircraftLookup))
        {
            // Geometry says the target is past, but head-on traffic whose route still meets ours at an upcoming node is still in
            // our way at that intersection — keep holding.
            if (GroundConflictDetector.ShareUpcomingNode(aircraft, target))
            {
                if (LatchGiveWayKept(aircraft, KeptPastButRoutesMeetAhead, nodeId: null))
                {
                    Log.GIVEWAYKeptForIsPastBut(aircraft.Callsign, yieldTarget);
                }

                return;
            }

            Log.GIVEWAYReleasedForNoSharedNode(aircraft.Callsign, yieldTarget);
            ClearGiveWayHold(aircraft);
            return;
        }

        UpdateStationaryTargetBypass(aircraft, yieldTarget, target);
    }

    /// <summary>
    /// A hold past <see cref="GiveWayConstants.SafetyTimeoutSeconds"/> that no shared node decides (e.g. a typo'd-but-real
    /// distant target that will never satisfy the geometry) auto-releases — but only when releasing won't drive straight into
    /// the target. A target still close and dead ahead keeps the hold (the conflict detector continues to manage proximity); a
    /// distant or laterally-clear target releases as intended.
    /// </summary>
    private static void UpdateGiveWaySafetyTimeout(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        bool clearToProceed =
            GroundConflictDetector.HasWingspanLateralClearance(aircraft, target)
            || (GeoMath.DistanceNm(aircraft.Position, target.Position) > GiveWayConstants.SafetyTimeoutClearDistanceNm);
        if (clearToProceed)
        {
            Log.GIVEWAYSafetyTimeoutFiredForAfter(aircraft.Callsign, aircraft.Ground.HoldElapsedSeconds, yieldTarget);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptPastSafetyTimeout, nodeId: null))
        {
            Log.GIVEWAYKeptForPastItsSafety(aircraft.Callsign, yieldTarget);
        }
    }

    /// <summary>
    /// Geometry says the target is still in the way. Break a stalemate: when the target has been stationary long enough and
    /// there is lateral room to bypass it, proceed. In a mutual yield (target is giving way to us) a deterministic callsign
    /// tie-break ensures only the lower-callsign aircraft releases first, so both never proceed on the same tick.
    /// </summary>
    private static void UpdateStationaryTargetBypass(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        if (target.Ground.StationarySeconds < GiveWayConstants.TargetStationaryThresholdSeconds)
        {
            if (LatchGiveWayKept(aircraft, KeptStillInTheWay, nodeId: null))
            {
                LogGiveWayKeptStillInTheWay(aircraft, yieldTarget);
            }

            return;
        }

        bool mutual = IsMutualGiveWay(aircraft, target);
        if (mutual && !IsLowerCallsignOfMutualGiveWay(aircraft, target))
        {
            if (LatchGiveWayKept(aircraft, KeptLowerCallsignFirst, nodeId: null))
            {
                LogGiveWayKeptLowerCallsignFirst(aircraft, yieldTarget);
            }

            return;
        }

        if (mutual ? IsMutualLowerWithRoomToPass(aircraft, target) : GroundConflictDetector.HasWingspanLateralClearance(aircraft, target))
        {
            LogStationaryBypassFired(aircraft, yieldTarget, target);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptNoRoomToPass, nodeId: null))
        {
            LogGiveWayKeptNoRoomToPass(aircraft, yieldTarget);
        }
    }

    /// <summary>
    /// The GIVEWAY of <paramref name="aircraft"/> to <paramref name="target"/> while their routes meet across each other, or head-on,
    /// at <paramref name="junction"/>'s node (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>):
    /// it is met once the target's tail has cleared the node (7110.65 3-7-2.a). A merge, where both routes leave the node the same
    /// way, is no exception: the in-trail spacing of the shared taxiway takes over only once the tail has cleared it. Before that
    /// only a mutual give-way releases the hold, which the callsign sorting first ordinally leaves first while the other's own
    /// routes still hold it for this one (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>
    /// from its side says not clear, across or head-on), so the pair never deadlocks. Once the other is in the junction, its
    /// routes no longer holding it, it goes first and this one keeps holding.
    /// </summary>
    private static void UpdateSharedNodeGiveWay(
        AircraftState aircraft,
        AircraftState target,
        GroundConflictDetector.GiveWayJunction junction,
        bool clear
    )
    {
        if (clear)
        {
            LogSharedNodeReleased(aircraft, target, junction);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (IsMutualSharedNodeRelease(aircraft, target))
        {
            LogMutualGiveWayReleased(aircraft, target, junction);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptShortOfSharedNode, junction.NodeId))
        {
            LogKeptShortOfSharedNode(aircraft, target, junction);
        }
    }

    private static void LogGiveWayKeptStillInTheWay(AircraftState aircraft, string yieldTarget) =>
        Log.GIVEWAYKeptForNoSharedNode(aircraft.Callsign, yieldTarget);

    private static void LogGiveWayKeptLowerCallsignFirst(AircraftState aircraft, string yieldTarget) =>
        Log.GIVEWAYKeptForGivesWayTo(aircraft.Callsign, yieldTarget);

    private static void LogGiveWayKeptNoRoomToPass(AircraftState aircraft, string yieldTarget) =>
        Log.GIVEWAYKeptForIsStationaryBut(aircraft.Callsign, yieldTarget);

    private static void LogStationaryBypassFired(AircraftState aircraft, string yieldTarget, AircraftState target) =>
        Log.GIVEWAYTargetStationaryFallbackFiredFor(aircraft.Callsign, yieldTarget, target.Ground.StationarySeconds);

    private static void LogSharedNodeReleased(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction) =>
        Log.GIVEWAYReleasedForSTailIs(aircraft.Callsign, target.Callsign, junction.TailPastFt, junction.NodeId, junction.RequiredPastFt);

    private static void LogMutualGiveWayReleased(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction) =>
        Log.GIVEWAYReleasedForGivesWayTo(aircraft.Callsign, target.Callsign, junction.NodeId);

    private static void LogKeptShortOfSharedNode(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction) =>
        Log.GIVEWAYKeptForSTailIs(aircraft.Callsign, target.Callsign, junction.TailPastFt, junction.NodeId, junction.RequiredPastFt);

    internal const string KeptPastButRoutesMeetAhead = "GIVEWAY kept for {Callsign}: {Target} is past, but their routes still meet ahead";

    internal const string KeptPastSafetyTimeout = "GIVEWAY kept for {Callsign} past its safety timeout: {Target} is close and dead ahead";

    internal const string KeptStillInTheWay = "GIVEWAY kept for {Callsign}: no shared node with {Target}, and it is still in the way";

    internal const string KeptNoRoute = "GIVEWAY kept for {Callsign}: a route is missing, so nothing shows {Target} has passed";

    internal const string KeptLowerCallsignFirst = "GIVEWAY kept for {Callsign}: {Target} gives way to it too, and the lower callsign goes first";

    internal const string KeptNoRoomToPass = "GIVEWAY kept for {Callsign}: {Target} is stationary, but there is no room to pass it";

    private const string KeptShortOfSharedNode =
        "GIVEWAY kept for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node}, short of the {Required:F0} ft it needs";

    /// <summary>
    /// The "kept" line last logged for each GIVEWAY hold: its message and the shared node it named. The judgement runs every
    /// tick, so a kept line is logged only when its reason changes (<see cref="LatchGiveWayKept"/>); keyed by the hold itself,
    /// so a new GIVEWAY starts unlatched.
    /// </summary>
    private static readonly ConditionalWeakTable<HoldDirective, KeptGiveWayLog> LoggedGiveWayKept = [];

    /// <summary>A "kept" line logged for a GIVEWAY hold: its message template and the shared node it named, if any.</summary>
    private sealed record KeptGiveWayLog(string Message, int? NodeId);

    /// <summary>
    /// The judgement last logged for each deferred GIVEWAY or queued GiveWay trigger, keyed by that object: both are judged every
    /// tick, so a judgement is logged only when it changes (<see cref="LatchGiveWayJudgement(DeferredDispatch, bool?, int?)"/>). The
    /// latch is for the log only, never read by a judgement; a restored deferral or trigger starts unlatched.
    /// </summary>
    private static readonly ConditionalWeakTable<object, GiveWayJudgementLog> LoggedGiveWayJudgements = [];

    /// <summary>A judgement logged for a deferred GIVEWAY or a queued GiveWay trigger: its verdict and the shared node it named, if any.</summary>
    private sealed record GiveWayJudgementLog(bool? Verdict, int? NodeId);

    /// <summary>Whether this judgement of <paramref name="deferral"/> differs from the last one logged for it, latching it when it does.</summary>
    internal static bool LatchGiveWayJudgement(DeferredDispatch deferral, bool? verdict, int? nodeId) =>
        LatchGiveWayJudgementOf(deferral, verdict, nodeId);

    /// <summary>Whether this judgement of <paramref name="trigger"/> differs from the last one logged for it, latching it when it does.</summary>
    internal static bool LatchGiveWayJudgement(BlockTrigger trigger, bool? verdict, int? nodeId) => LatchGiveWayJudgementOf(trigger, verdict, nodeId);

    private static bool LatchGiveWayJudgementOf(object owner, bool? verdict, int? nodeId)
    {
        var judgement = new GiveWayJudgementLog(verdict, nodeId);
        if (LoggedGiveWayJudgements.TryGetValue(owner, out GiveWayJudgementLog? last) && (last == judgement))
        {
            return false;
        }

        LoggedGiveWayJudgements.AddOrUpdate(owner, judgement);
        return true;
    }

    /// <summary>
    /// Whether the "kept" line <paramref name="message"/> at <paramref name="nodeId"/> differs from the last one logged for
    /// <paramref name="aircraft"/>'s hold, latching it when it does.
    /// </summary>
    private static bool LatchGiveWayKept(AircraftState aircraft, string message, int? nodeId)
    {
        if (aircraft.Ground.Hold is not { } hold)
        {
            return false;
        }

        if (LoggedGiveWayKept.TryGetValue(hold, out KeptGiveWayLog? last) && (last.Message == message) && (last.NodeId == nodeId))
        {
            return false;
        }

        LoggedGiveWayKept.AddOrUpdate(hold, new KeptGiveWayLog(message, nodeId));
        return true;
    }

    /// <summary>Whether <paramref name="target"/> is itself giving way to <paramref name="aircraft"/>.</summary>
    private static bool IsMutualGiveWay(AircraftState aircraft, AircraftState target) =>
        (target.Ground.Hold is { Kind: HoldKind.GiveWay, YieldTarget: { } targetYield })
        && string.Equals(targetYield, aircraft.Callsign, StringComparison.OrdinalIgnoreCase);

    private static void ClearGiveWayHold(AircraftState aircraft)
    {
        aircraft.Ground.Hold = null;
        aircraft.Ground.HoldElapsedSeconds = 0;
    }

    /// <summary>
    /// While a phase owns a grounded aircraft (lined up, taking off, taxiing), completion tracking does not run, so
    /// the on-ground Altitude escape in <see cref="UpdateBlockCompletion"/> never reaches a climb issued there.
    /// Marks every applied block's pending Altitude command complete on the ground, giving the same answer that
    /// escape gives, so the chain's frontier passes the climb once the phases end. The altitude target stays armed for
    /// departure, and no other command type is touched: the phase owns heading and navigation, and a WAIT
    /// countdown runs elsewhere.
    /// </summary>
    private static void CompleteGroundedAltitudeCommands(AircraftState aircraft)
    {
        if (!aircraft.IsOnGround)
        {
            return;
        }

        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (!block.IsApplied)
            {
                continue;
            }

            foreach (TrackedCommand cmd in block.Commands)
            {
                if (cmd.Type == TrackedCommandType.Altitude)
                {
                    cmd.IsComplete = true;
                }
            }
        }
    }
}

internal static partial class FlightPhysicsGroundGiveWayLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "GIVEWAY released for {Callsign}: {Target} is gone or airborne")]
    internal static partial void GIVEWAYReleasedForIsGoneOr(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptNoRoute)]
    internal static partial void GIVEWAYKeptForARouteIs(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptPastButRoutesMeetAhead)]
    internal static partial void GIVEWAYKeptForIsPastBut(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GIVEWAY released for {Callsign}: no shared node with {Target}, and it is past")]
    internal static partial void GIVEWAYReleasedForNoSharedNode(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GIVEWAY safety timeout fired for {Callsign} after {Seconds:F0}s waiting on {Target}")]
    internal static partial void GIVEWAYSafetyTimeoutFiredForAfter(this ILogger logger, string callsign, double seconds, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptPastSafetyTimeout)]
    internal static partial void GIVEWAYKeptForPastItsSafety(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptStillInTheWay)]
    internal static partial void GIVEWAYKeptForNoSharedNode(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptLowerCallsignFirst)]
    internal static partial void GIVEWAYKeptForGivesWayTo(this ILogger logger, string callsign, string target);

    [LoggerMessage(Level = LogLevel.Debug, Message = FlightPhysics.KeptNoRoomToPass)]
    internal static partial void GIVEWAYKeptForIsStationaryBut(this ILogger logger, string callsign, string target);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "GIVEWAY target-stationary fallback fired for {Callsign} bypassing {Target} (stationary {Seconds:F0}s)"
    )]
    internal static partial void GIVEWAYTargetStationaryFallbackFiredFor(this ILogger logger, string callsign, string target, double seconds);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "GIVEWAY released for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node} (needs {Required:F0} ft)"
    )]
    internal static partial void GIVEWAYReleasedForSTailIs(
        this ILogger logger,
        string callsign,
        string target,
        double tailPast,
        int node,
        double required
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "GIVEWAY released for {Callsign}: {Target} gives way to it too at shared node {Node}, and the lower callsign goes first"
    )]
    internal static partial void GIVEWAYReleasedForGivesWayTo(this ILogger logger, string callsign, string target, int node);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "GIVEWAY kept for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node}, short of the {Required:F0} ft it needs"
    )]
    internal static partial void GIVEWAYKeptForSTailIs(
        this ILogger logger,
        string callsign,
        string target,
        double tailPast,
        int node,
        double required
    );
}
