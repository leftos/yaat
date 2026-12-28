using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 2: each runway a taxi route crosses needs local control's approval (7110.65 §3-1-3.a), one crossing at
/// a time (§3-7-2.a.3). When nobody — human or AI — holds Local at the airport, Ground works the runway as a combined
/// position and clears the crossing itself once <see cref="RunwayCrossingGate"/> says the runway is free, naming the
/// runway end the aircraft is at. When Local is staffed, Ground asks Local for each crossing of an active runway (listed,
/// or with a takeoff or landing on it still ahead) and crosses an inactive one itself through the same gate; an empty
/// active-runway list is unknown and every crossing is asked, and a crossing already asked for stays with Local. A crossing it
/// clears itself also waits while another aircraft holds a takeoff clearance for the runway that it can use
/// (<see cref="ApproveCrossingRule.AnotherMayTakeOffFromIt"/>), and while it would free the crosser's own takeoff clearance onto a
/// runway another aircraft's crossing claims (<see cref="ApproveCrossingRule.FreesATakeoffOntoAClaimedRunway"/>).
/// It asks on the terminal and on the coordination bus (<see cref="AiCoordinationBus"/>), holding the aircraft short, and crosses
/// it once an AI Local has approved and the crossing is still safe (<see cref="ApproveCrossingRule.IsSafe"/>); a human Local answers
/// by clearing the crossing. One still not approved two minutes after the request is a
/// <see cref="AiAnomalyKind.CoordinationTimeout"/>. A crossing the AutoCrossRunwayMode setting pre-cleared never shows an
/// uncleared bar, so standing approval needs no special case.
/// </summary>
public sealed class RunwayCrossingRule : IQueueServingRule
{
    /// <summary>How far before an uncleared crossing bar Ground pre-clears it instead of letting the aircraft stop.</summary>
    public const double PreClearDistanceFt = 500;

    /// <summary>How much route distance (ft) after the near bar a same-runway hold-short still counts as the crossing's far bar.</summary>
    private const double FarBarMaxRouteFt = 1000;

    public const double CoordinationTimeoutSeconds = 120;

    /// <summary>The aircraft whose crossing request timed out on this pass.</summary>
    private readonly HashSet<string> _timedOut = new(StringComparer.Ordinal);

    /// <summary>The aircraft whose crossing request or clearance still stands on this pass.</summary>
    private readonly HashSet<string> _stillAsking = new(StringComparer.Ordinal);

    public string Name => "runway-crossing";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Crossing;

    public void BeginPass(AiRuleScope scope)
    {
        _timedOut.Clear();
        _stillAsking.Clear();
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            AiAircraftMemo memo = scope.MemoFor(aircraft);
            bool coordinating = memo.Intent is GroundIntent.CrossingRequested or GroundIntent.CrossingIssued;
            if (scope.GroundQueue.Holds(aircraft, QueuedRequestKind.Crossing))
            {
                if (coordinating)
                {
                    _stillAsking.Add(aircraft.Callsign);
                }

                continue;
            }

            memo.ForgetObservation(Name);
            if (coordinating)
            {
                memo.Intent = GroundIntent.None;
                memo.PendingCrossingNodeId = null;
            }
        }

        scope.Tick.Coordination.KeepRequests(scope.Position.PositionId, _stillAsking);
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        AircraftState aircraft = entry.Aircraft;
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        AirportGroundLayout? layout = scope.Tick.LayoutFor(aircraft);
        if (!memo.CanAct(scope.Now) || (CrossingAheadOf(scope, aircraft, layout) is not { } crossing))
        {
            return;
        }

        bool localStaffed = CabStaffing.LocalIsStaffed(scope, crossing.Airport);
        if (localStaffed && StaysWithLocal(scope, aircraft, memo, crossing))
        {
            ServeThroughLocal(scope, aircraft, memo, crossing);
            return;
        }

        CrossingSite site = CrossingSiteFor(aircraft, crossing.Bar, layout);
        var asked = new ApproveCrossingRule.CrossingAsked(aircraft, crossing.Bar.NodeId, crossing.Pavement);
        if (
            !RunwayCrossingGate.IsClear(aircraft, crossing.Pavement, scope.Tick.Snapshot, site, out string? blocked)
            || ApproveCrossingRule.AnotherMayTakeOffFromIt(scope.Tick, asked)
            || ApproveCrossingRule.FreesATakeoffOntoAClaimedRunway(scope.Tick, asked)
        )
        {
            return;
        }

        TryCross(scope, aircraft, memo, crossing, CombinedClearWhy(aircraft, crossing.End, blocked, localStaffed));
    }

    /// <summary>Issues the crossing clearance once the think time and the pacing allow; false when it must wait.</summary>
    private bool TryCross(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, CrossingAhead crossing, string why)
    {
        if (!scope.TryIssue(aircraft, memo, $"CROSS {crossing.End}", new AiIntent(Name, why)))
        {
            return false;
        }

        memo.Intent = GroundIntent.CrossingIssued;
        memo.PendingCrossingNodeId = crossing.Bar.NodeId;
        return true;
    }

    /// <summary>
    /// A crossing that is Local's to approve: with an approval and the crossing still safe, Ground clears it and the approval is used
    /// up; with an approval and the crossing no longer safe it waits; with none it asks. A clearance on its approval is given until
    /// its effect deadline to show on the bar before anything is asked again.
    /// </summary>
    private void ServeThroughLocal(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, CrossingAhead crossing)
    {
        bool issued = (memo.Intent == GroundIntent.CrossingIssued) && (memo.PendingCrossingNodeId == crossing.Bar.NodeId);
        if (issued && (scope.Now <= memo.EffectDeadlineSeconds))
        {
            return;
        }

        if (scope.Tick.Coordination.ApprovalFor(aircraft.Callsign, crossing.Bar.NodeId) is not { } approval)
        {
            AskLocal(scope, aircraft, memo, crossing);
            return;
        }

        string why = $"Local approved, runway {crossing.End} clear (no traffic); cross at {aircraft.Ground.CurrentTaxiway ?? "the bar"}";
        if (ApproveCrossingRule.IsSafe(scope.Tick, aircraft, crossing.Bar.NodeId) && TryCross(scope, aircraft, memo, crossing, why))
        {
            scope.Tick.Coordination.Use(approval);
        }
    }

    /// <summary>
    /// True when the crossing is Local's to approve: already asked for (the request stands on Local's terminal, whatever the
    /// runway reads now), or its runway is not inactive.
    /// </summary>
    private static bool StaysWithLocal(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, CrossingAhead crossing)
    {
        bool requested = (memo.Intent == GroundIntent.CrossingRequested) && (memo.PendingCrossingNodeId == crossing.Bar.NodeId);
        return requested || !IsInactive(scope, aircraft, crossing);
    }

    /// <summary>
    /// True when the room's active-runway list for the crossing's airport is known (not empty), lists neither end of the
    /// pavement, and no aircraft but the crosser has a takeoff or landing on the pavement still ahead.
    /// </summary>
    private static bool IsInactive(AiRuleScope scope, AircraftState crosser, CrossingAhead crossing)
    {
        if (crossing.Airport is not { } airport)
        {
            return false;
        }

        ActiveRunways active = scope.Tick.Scenario.ActiveRunways;
        return (active.For(airport).Count > 0)
            && !RunwayCrossingEnd.HasActiveEnd(crossing.Pavement.Id, airport, active)
            && !scope.Tick.Snapshot.Any(other => (other.Callsign != crosser.Callsign) && UsesPavement(other, crossing.Pavement, airport));
    }

    /// <summary>
    /// True when the aircraft has a takeoff or landing on the pavement at the airport still ahead: on the ground, a takeoff
    /// from its departure or assigned runway; airborne, a landing it is cleared for, approaching or flying. A finished phase
    /// list names none.
    /// </summary>
    private static bool UsesPavement(AircraftState other, RunwayInfo pavement, string airport)
    {
        if (other.Phases is not { IsComplete: false } phases)
        {
            return false;
        }

        return other.IsOnGround ? HasTakeoffAhead(phases, pavement, airport) : HasLandingAhead(other, phases, pavement, airport);
    }

    /// <summary>
    /// A landed arrival leaving the runway still carries it as its assigned runway but has no takeoff to make; a tail still
    /// over the pavement is the gate's to see.
    /// </summary>
    private static bool HasTakeoffAhead(PhaseList phases, RunwayInfo pavement, string airport) =>
        (phases.CurrentPhase is not (RunwayExitPhase or HoldingAfterExitPhase or ClearRunwayPhase))
        && (IsOnPavement(phases.DepartureRunway, pavement, airport) || IsOnPavement(phases.AssignedRunway, pavement, airport));

    private static bool HasLandingAhead(AircraftState other, PhaseList phases, RunwayInfo pavement, string airport)
    {
        string? clearedAt = phases.AssignedRunway?.AirportId ?? PilotContactRoster.SurfaceAirportOf(other);
        return FliesPavementNow(phases, pavement, airport)
            || NamesPavementEnd(phases.ClearedRunwayId, clearedAt, pavement, airport)
            || NamesPavementEnd(phases.ActiveApproach?.RunwayId, phases.ActiveApproach?.AirportCode, pavement, airport);
    }

    /// <summary>
    /// True when the current phase (pattern, final, landing, the takeoff itself) runs on the pavement. A departure's climb
    /// still carries its assigned runway but has left it.
    /// </summary>
    private static bool FliesPavementNow(PhaseList phases, RunwayInfo pavement, string airport) =>
        (phases.CurrentPhase is not (InitialClimbPhase or DepartureProcedurePhase)) && IsOnPavement(phases.CurrentPhaseRunway, pavement, airport);

    private static bool IsOnPavement(RunwayInfo? own, RunwayInfo pavement, string airport) =>
        (own is not null) && NavigationDatabase.AirportIdsMatch(own.AirportId, airport) && own.Id.Overlaps(pavement.Id);

    private static bool NamesPavementEnd(string? end, string? endAirport, RunwayInfo pavement, string airport) =>
        (end is not null) && NavigationDatabase.AirportIdsMatch(endAirport, airport) && pavement.Id.Contains(end);

    /// <summary>
    /// The crossing a clearance names: the next uncleared bar, its runway's pavement, the end spoken and the
    /// airport.
    /// </summary>
    private sealed record CrossingAhead(HoldShortPoint Bar, RunwayInfo Pavement, string End, string? Airport);

    /// <summary>
    /// The aircraft's next uncleared crossing with its runway's pavement and the end to name; null when there is none or the
    /// runway is unknown.
    /// </summary>
    private static CrossingAhead? CrossingAheadOf(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout? layout)
    {
        if (TaxiRouteProgress.NextUnclearedCrossing(aircraft, layout) is not { } pending)
        {
            return null;
        }

        string target = pending.Point.TargetName ?? "";
        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (RunwayCrossingGate.PavementFor(target, scope.Tick.RunwaysFor(airport)) is not { } pavement)
        {
            return null;
        }

        string end = TaxiRouteProgress.CrossingEnd(aircraft, target, layout, scope.Tick.Scenario.ActiveRunways);
        return new CrossingAhead(pending.Point, pavement, end, airport);
    }

    private static string CombinedClearWhy(AircraftState aircraft, string end, string blocked, bool localStaffed)
    {
        string traffic = blocked.Length == 0 ? "no traffic" : blocked;
        string reason = localStaffed ? $"runway {end} inactive, Local not asked; clear" : $"combined position, runway {end} clear";
        return $"{reason} ({traffic}); cross at {aircraft.Ground.CurrentTaxiway ?? "the bar"}";
    }

    public void EndPass(AiRuleScope scope) => scope.CloseVanished(AiAnomalyKind.CoordinationTimeout, _timedOut);

    /// <summary>
    /// One paced terminal request per bar (the think time and the position's gap apply as to any transmission); after the
    /// timeout the anomaly opens and Ground asks again, once per timeout, rather than going silent. The request is posted to the
    /// coordination bus with the line; one the bus no longer holds is asked for afresh.
    /// </summary>
    private void AskLocal(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, CrossingAhead crossing)
    {
        if (!IsFresh(scope, aircraft, memo, crossing.Bar) && !ReportOverdue(scope, aircraft, memo, crossing.End))
        {
            return;
        }

        memo.Observe(Name, scope.Now);
        if ((scope.Now < memo.ObservedAtSeconds + AiPacing.ThinkTimeSeconds(aircraft.Callsign, Name)) || !scope.Pacing.CanTransmit(scope.Now))
        {
            return;
        }

        string taxiway = TaxiwayAt(aircraft, crossing.Bar) ?? aircraft.Ground.CurrentTaxiway ?? "the hold-short";
        aircraft.PendingWarnings.Add(
            $"[AI-COORD] {scope.Position.Callsign} requests cross runway {crossing.End} at {taxiway} for {aircraft.Callsign}"
        );
        Post(scope, aircraft, crossing, taxiway);
        scope.Pacing.MarkTransmitted(scope.Now, scope.Tick.AiRng);
        memo.Intent = GroundIntent.CrossingRequested;
        memo.PendingCrossingNodeId = crossing.Bar.NodeId;
        memo.CoordinationRequestedAtSeconds = scope.Now;
    }

    /// <summary>The bar has not been asked for, or the request no longer stands on the coordination bus.</summary>
    private static bool IsFresh(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, HoldShortPoint bar) =>
        (memo.Intent != GroundIntent.CrossingRequested)
        || (memo.PendingCrossingNodeId != bar.NodeId)
        || !scope.Tick.Coordination.IsRequested(aircraft.Callsign, bar.NodeId);

    /// <summary>Whether the standing request is past the timeout; opens its anomaly when it is.</summary>
    private bool ReportOverdue(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, string end)
    {
        if (scope.Now - memo.CoordinationRequestedAtSeconds < CoordinationTimeoutSeconds)
        {
            return false;
        }

        _timedOut.Add(aircraft.Callsign);
        scope.Tick.Anomalies.Open(
            AiAnomalyKind.CoordinationTimeout,
            scope.Position.PositionId,
            aircraft.Callsign,
            scope.Now,
            $"crossing of runway {end} requested at {memo.CoordinationRequestedAtSeconds:F0}s is still not approved"
        );
        return true;
    }

    private static void Post(AiRuleScope scope, AircraftState aircraft, CrossingAhead crossing, string taxiway)
    {
        if (crossing.Airport is not { } airport)
        {
            throw new InvalidOperationException($"{aircraft.Callsign} asks Local for a crossing at no known airport");
        }

        scope.Tick.Coordination.Request(
            new CoordinatedCrossing
            {
                Callsign = aircraft.Callsign,
                BarNodeId = crossing.Bar.NodeId,
                Airport = airport,
                RunwayEnd = crossing.End,
                PointName = taxiway,
                RequestedByPositionId = scope.Position.PositionId,
                RequestedAtSeconds = scope.Now,
            }
        );
    }

    /// <summary>The taxiway the route reaches the bar on — the point §3-1-3.a wants named.</summary>
    private static string? TaxiwayAt(AircraftState aircraft, HoldShortPoint bar) =>
        aircraft.Ground.AssignedTaxiRoute?.Segments.FirstOrDefault(segment => segment.ToNodeId == bar.NodeId)?.TaxiwayName;

    /// <summary>
    /// Where the crossing is on the runway: the pending bar's node and the crossing route's far bar when the route gives one,
    /// with the ground layout. Null points when the layout or the bar node is unknown.
    /// </summary>
    internal static CrossingSite CrossingSiteFor(AircraftState aircraft, HoldShortPoint bar, AirportGroundLayout? layout)
    {
        if ((layout is null) || !layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? near))
        {
            return new CrossingSite(layout, null, null);
        }

        return new CrossingSite(layout, near.Position, FarBarAfter(aircraft, bar, layout)?.Position);
    }

    /// <summary>
    /// The crossing route's far bar for the runway <paramref name="bar"/> protects: the next runway hold-short of that runway
    /// on the route after the pending bar and within <see cref="FarBarMaxRouteFt"/> ft of route distance, else null.
    /// </summary>
    private static GroundNode? FarBarAfter(AircraftState aircraft, HoldShortPoint bar, AirportGroundLayout layout)
    {
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        if ((route is null) || (bar.TargetName is null))
        {
            return null;
        }

        int nearIndex = route.SegmentIndexAhead(bar.NodeId);
        if (nearIndex == int.MaxValue)
        {
            return null;
        }

        var runwayId = RunwayIdentifier.Parse(bar.TargetName);
        double nearEndFt = route.PrefixDistanceFt(nearIndex + 1);
        for (int i = nearIndex + 1; i < route.Segments.Count; i++)
        {
            if ((route.PrefixDistanceFt(i + 1) - nearEndFt) > FarBarMaxRouteFt)
            {
                return null;
            }

            if (FarBarNode(layout, route.Segments[i].ToNodeId, bar.NodeId, runwayId) is { } far)
            {
                return far;
            }
        }

        return null;
    }

    /// <summary>
    /// The node when it is a runway hold-short bar of <paramref name="runwayId"/> other than <paramref name="barNodeId"/>, else
    /// null.
    /// </summary>
    private static GroundNode? FarBarNode(AirportGroundLayout layout, int nodeId, int barNodeId, RunwayIdentifier runwayId)
    {
        if ((nodeId == barNodeId) || !layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return null;
        }

        return ((node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } nodeRunway) && nodeRunway.Overlaps(runwayId)) ? node : null;
    }
}
