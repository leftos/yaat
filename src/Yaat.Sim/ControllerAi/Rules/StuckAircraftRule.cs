using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Watchdog: an aircraft in a movement phase that makes no net progress for <see cref="StuckAfterSeconds"/> is stuck —
/// a pathfinder loop, a give-way deadlock, a phase that never completes. Stops the controller ordered (HOLD / GIVEWAY) are
/// sequencing, not stalls (7110.65 §3-8-1), and never count — except a GIVEWAY still pending on the landing runway
/// (<see cref="AircraftState.HasGiveWayPendingOnLandingRunway"/>), which never stops the aircraft there and would hide a real
/// stall: an arrival that stops on its exit under one is stuck like any other. A hold for release never exempts a movement-phase
/// aircraft: holding short is not a movement phase, so a held aircraft at the runway is never judged, while one held during
/// pushback or taxi is. A stop the ground-conflict detector imposed (the aircraft is yielding to traffic ahead) is routine in a
/// departure queue and only counts after <see cref="YieldingStuckAfterSeconds"/> — and a stall that yielded at any point keeps
/// that longer threshold, since the detector releases its limit a moment before the aircraft actually rolls. Phases that
/// legitimately wait for a command (parking, hold-short, LUAW, the ground holds) and airborne holds are never stuck.
///
/// <para>An aircraft that waits in a departure queue (<see cref="GroundWaitChain.IsQueuedForDeparture"/>) is not stuck either: the
/// queue, of one runway end at one airport, is reported as one, <see cref="AiAnomalyKind.DepartureQueueStalled"/> on the runway end,
/// once the aircraft at its front has stood at the departure bar for the same thresholds with another behind it. The front's stand
/// counts from the later of reaching the bar and being released. The episode lasts until that front moves on, whatever the links
/// behind it do. There is none while a person works the runway's tower
/// (<see cref="CabStaffing.PersonWorksTower"/>), who paces the queue, nor for a front held for release (AIM 5-2-7).</para>
/// </summary>
public sealed class StuckAircraftRule : IDecisionRule
{
    public const double StuckAfterSeconds = 180.0;
    public const double YieldingStuckAfterSeconds = 600.0;
    public const double MovedFt = 50.0;
    private const double FeetPerNm = 6076.12;

    public string Name => "stuck-aircraft";

    public void Evaluate(AiRuleScope scope)
    {
        var byCallsign = scope.Tick.Snapshot.ToDictionary(aircraft => aircraft.Callsign, StringComparer.OrdinalIgnoreCase);
        WatchForStalls(scope, byCallsign);
        WatchDepartureQueues(scope, byCallsign);
    }

    private static void WatchForStalls(AiRuleScope scope, Dictionary<string, AircraftState> byCallsign)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            seen.Add(aircraft.Callsign);
            AiAircraftMemo memo = scope.MemoFor(aircraft);
            Phase? phase = aircraft.Phases?.CurrentPhase;
            AircraftGroundOps ground = aircraft.Ground;
            if (!IsMovementPhase(phase) || IsOrderedStop(aircraft) || GroundWaitChain.IsQueuedForDeparture(aircraft, byCallsign))
            {
                ForgetStall(memo);
                scope.Tick.Anomalies.Close(AiAnomalyKind.StuckAircraft, scope.Position.PositionId, aircraft.Callsign, scope.Now);
                continue;
            }

            if (memo.MovementAnchor is not { } anchor || ((GeoMath.DistanceNm(anchor, aircraft.Position) * FeetPerNm) >= MovedFt))
            {
                memo.MovementAnchor = aircraft.Position;
                memo.MovementAnchorAtSeconds = scope.Now;
                memo.YieldedDuringStall = ground.SpeedLimit is not null;
                scope.Tick.Anomalies.Close(AiAnomalyKind.StuckAircraft, scope.Position.PositionId, aircraft.Callsign, scope.Now);
                continue;
            }

            bool yielding = ground.SpeedLimit is not null;
            memo.YieldedDuringStall |= yielding;
            double stalled = scope.Now - memo.MovementAnchorAtSeconds;
            if (stalled >= (memo.YieldedDuringStall ? YieldingStuckAfterSeconds : StuckAfterSeconds))
            {
                string cause = yielding
                    ? $" while yielding to {ground.AutoYieldTarget ?? "ground traffic"}"
                    : (memo.YieldedDuringStall ? " after yielding to ground traffic" : "");
                scope.Tick.Anomalies.Open(
                    AiAnomalyKind.StuckAircraft,
                    scope.Position.PositionId,
                    aircraft.Callsign,
                    scope.Now,
                    $"{phase!.Name}: no net movement for {stalled:F0}s{cause}"
                );
            }
        }

        scope.CloseVanished(AiAnomalyKind.StuckAircraft, seen);
    }

    private static void ForgetStall(AiAircraftMemo memo)
    {
        if (memo.MovementAnchor is not null)
        {
            memo.MovementAnchor = null;
            memo.YieldedDuringStall = false;
        }
    }

    /// <summary>An aircraft holding at its departure bar: how long it has, and whether it yielded to traffic in that time.</summary>
    private sealed record BarStand(AircraftState Aircraft, string Airport, string RunwayEnd, double StoodSeconds, bool Yielded)
    {
        public bool IsStalled => StoodSeconds >= (Yielded ? YieldingStuckAfterSeconds : StuckAfterSeconds);
    }

    /// <summary>
    /// One queue per airport and runway end, whatever bars it stands at; its front is the aircraft that has stood longest at one.
    /// </summary>
    private static void WatchDepartureQueues(AiRuleScope scope, Dictionary<string, AircraftState> byCallsign)
    {
        var stalled = new HashSet<string>(StringComparer.Ordinal);
        List<BarStand> stands = [.. scope.Tick.Snapshot.Where(aircraft => IsWatchedFront(scope, aircraft)).Select(a => StandOf(scope, a))];
        foreach (IGrouping<string, BarStand> queue in stands.GroupBy(stand => QueueSubject(scope, stand), StringComparer.Ordinal))
        {
            BarStand front = queue.OrderByDescending(stand => stand.StoodSeconds).First();
            List<BarStand> members = [.. queue];
            int behind = members.Count - 1 + scope.Tick.Snapshot.Count(a => QueuesFor(a, members, byCallsign));
            bool open = scope.Tick.Anomalies.IsOpen(AiAnomalyKind.DepartureQueueStalled, scope.Position.PositionId, queue.Key);
            if (!front.IsStalled || ((behind == 0) && !open))
            {
                continue;
            }

            stalled.Add(queue.Key);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.DepartureQueueStalled,
                scope.Position.PositionId,
                queue.Key,
                scope.Now,
                $"runway {front.RunwayEnd}, front {front.Aircraft.Callsign}, {behind} behind, not moving for {front.StoodSeconds:F0}s"
            );
        }

        scope.CloseVanished(AiAnomalyKind.DepartureQueueStalled, stalled);
    }

    /// <summary>An aircraft at its departure bar, free to go, in a queue this position watches and no person's tower paces.</summary>
    private static bool IsWatchedFront(AiRuleScope scope, AircraftState aircraft)
    {
        if (aircraft.IsShadow || aircraft.Ground.HeldForRelease || (BarRunwayOf(aircraft) is null))
        {
            return false;
        }

        string? airport = AirportOf(aircraft);
        return CabStaffing.WatchesDepartureQueues(scope, airport) && !CabStaffing.PersonWorksTower(scope, airport);
    }

    private static string? AirportOf(AircraftState aircraft) =>
        RunwaySpawnCall.RunwayOf(aircraft)?.AirportId ?? PilotContactRoster.SurfaceAirportOf(aircraft);

    /// <summary>
    /// The queue's anomaly subject: its runway end, followed by the airport when that is not the position's first.
    /// </summary>
    private static string QueueSubject(AiRuleScope scope, BarStand stand)
    {
        IReadOnlyList<string> worked = scope.Position.AirportIds;
        string airport = worked.First(id => NavigationDatabase.AirportIdsMatch(id, stand.Airport));
        return NavigationDatabase.AirportIdsMatch(airport, worked[0]) ? stand.RunwayEnd : $"{stand.RunwayEnd} at {airport}";
    }

    /// <summary>
    /// The aircraft's stand at the bar, timed by its hold-short phase, which a snapshot keeps, and no longer than since its last release
    /// (<see cref="AircraftGroundOps.ReleasedAtSeconds"/>, 0 for one never released); the memo keeps only that it yielded.
    /// </summary>
    private static BarStand StandOf(AiRuleScope scope, AircraftState aircraft)
    {
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        ForgetStall(memo);
        memo.YieldedDuringStall |= aircraft.Ground.SpeedLimit is not null;
        string? own = GroundWaitChain.IsAtOwnDepartureBar(aircraft) ? RunwaySpawnCall.RunwayOf(aircraft)?.Designator : null;
        string end = RunwayIdentifier.ToDisplayDesignator(own ?? BarRunwayOf(aircraft)!);
        double stood = Math.Min(aircraft.Phases!.CurrentPhase!.ElapsedSeconds, scope.Now - aircraft.Ground.ReleasedAtSeconds);
        return new BarStand(aircraft, AirportOf(aircraft)!, end, stood, memo.YieldedDuringStall);
    }

    /// <summary>
    /// The runway of the departure bar the aircraft holds at, also when it has since been given another runway: it still stands in
    /// front of those queued there. Null for one at no departure bar.
    /// </summary>
    private static string? BarRunwayOf(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } bar } }
            ? bar
            : null;

    /// <summary>
    /// Whether the aircraft queues in this queue: its chain of waits ends at one of the queue's stands, or it departs the queue's
    /// airport and runway end. One behind an aircraft held for release does not.
    /// </summary>
    private static bool QueuesFor(AircraftState aircraft, List<BarStand> queue, Dictionary<string, AircraftState> byCallsign)
    {
        if (!GroundWaitChain.IsQueuedForDeparture(aircraft, byCallsign))
        {
            return false;
        }

        AircraftState? head = GroundWaitChain.HeadOf(aircraft, byCallsign);
        return head is not { Ground.HeldForRelease: true } && (queue.Exists(stand => stand.Aircraft == head) || DepartsAs(aircraft, queue[0]));
    }

    private static bool DepartsAs(AircraftState aircraft, BarStand stand) =>
        ((RunwaySpawnCall.RunwayOf(aircraft)?.Designator ?? LeadRunwayEnd(aircraft)) is { } own)
        && string.Equals(RunwayIdentifier.ToDisplayDesignator(own), stand.RunwayEnd, StringComparison.OrdinalIgnoreCase)
        && NavigationDatabase.AirportIdsMatch(AirportOf(aircraft), stand.Airport);

    private static string? LeadRunwayEnd(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase as FollowingPhase)?.LeadDeparture?.RunwayEnd;

    /// <summary>
    /// A stop the controller ordered (HOLD / GIVEWAY), which is sequencing rather than a stall — except a GIVEWAY still pending
    /// on the landing runway (<see cref="AircraftState.HasGiveWayPendingOnLandingRunway"/>). A hold for release never exempts a
    /// movement-phase aircraft: holding short is not a movement phase, so a held aircraft at the runway is never judged, while
    /// one held during pushback or taxi is.
    /// </summary>
    public static bool IsOrderedStop(AircraftState aircraft) => (aircraft.Ground.Hold is not null) && !aircraft.HasGiveWayPendingOnLandingRunway;

    /// <summary>Phases whose whole point is to move the aircraft; anything else is allowed to sit still.</summary>
    public static bool IsMovementPhase(Phases.Phase? phase) =>
        phase
            is TaxiingPhase
                or PushbackPhase
                or TugReleasePhase
                or CrossingRunwayPhase
                or ClearRunwayPhase
                or RunwayExitPhase
                or FollowingPhase
                or AirTaxiPhase
                or HelicopterApproachPhase
                or LineUpPhase
                or TakeoffPhase;
}
