using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 2: each runway a taxi route crosses needs local control's approval (7110.65 §3-1-3.a), one crossing at
/// a time (§3-7-2.a.3). When nobody — human or AI — holds Local at the airport, Ground works the runway as a combined
/// position and clears the crossing itself once <see cref="RunwayCrossingGate"/> says the runway is free, naming the
/// runway end the aircraft is at. When Local is staffed, Ground holds the aircraft short and asks once on the terminal
/// (the coordination bus that lets an AI Local answer is later work); a crossing still uncleared two minutes after the
/// request is a <see cref="AiAnomalyKind.CoordinationTimeout"/>. A crossing the AutoCrossRunwayMode setting pre-cleared
/// never shows an uncleared bar, so standing approval needs no special case.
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

    public string Name => "runway-crossing";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Crossing;

    public void BeginPass(AiRuleScope scope)
    {
        _timedOut.Clear();
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (scope.GroundQueue.Holds(aircraft, QueuedRequestKind.Crossing))
            {
                continue;
            }

            AiAircraftMemo memo = scope.MemoFor(aircraft);
            memo.ForgetObservation(Name);
            if (memo.Intent is GroundIntent.CrossingRequested or GroundIntent.CrossingIssued)
            {
                memo.Intent = GroundIntent.None;
                memo.PendingCrossingNodeId = null;
            }
        }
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

        if (CabStaffing.LocalIsStaffed(scope, crossing.Airport))
        {
            AskLocal(scope, aircraft, memo, crossing.Bar, crossing.End);
            return;
        }

        CrossingSite site = CrossingSiteFor(aircraft, crossing.Bar, layout);
        if (!RunwayCrossingGate.IsClear(aircraft, crossing.Pavement, scope.Tick.Snapshot, site, out string? blocked))
        {
            return;
        }

        var intent = new AiIntent(Name, CombinedClearWhy(aircraft, crossing.End, blocked));
        if (scope.TryIssue(aircraft, memo, $"CROSS {crossing.End}", intent))
        {
            memo.Intent = GroundIntent.CrossingIssued;
            memo.PendingCrossingNodeId = crossing.Bar.NodeId;
        }
    }

    /// <summary>
    /// The crossing a combined-position clearance names: the next uncleared bar, its runway's pavement, the end spoken and the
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

    private static string CombinedClearWhy(AircraftState aircraft, string end, string blocked)
    {
        string traffic = blocked.Length == 0 ? "no traffic" : blocked;
        return $"combined position, runway {end} clear ({traffic}); cross at {aircraft.Ground.CurrentTaxiway ?? "the bar"}";
    }

    public void EndPass(AiRuleScope scope) => scope.CloseVanished(AiAnomalyKind.CoordinationTimeout, _timedOut);

    /// <summary>
    /// One paced terminal request per bar (the think time and the position's gap apply as to any transmission); after the
    /// timeout the anomaly opens and Ground asks again, once per timeout, rather than going silent.
    /// </summary>
    private void AskLocal(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, HoldShortPoint bar, string end)
    {
        bool fresh = (memo.Intent != GroundIntent.CrossingRequested) || (memo.PendingCrossingNodeId != bar.NodeId);
        bool overdue = !fresh && (scope.Now - memo.CoordinationRequestedAtSeconds >= CoordinationTimeoutSeconds);
        if (overdue)
        {
            _timedOut.Add(aircraft.Callsign);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.CoordinationTimeout,
                scope.Position.PositionId,
                aircraft.Callsign,
                scope.Now,
                $"crossing of runway {end} requested at {memo.CoordinationRequestedAtSeconds:F0}s is still not approved"
            );
        }

        if (!fresh && !overdue)
        {
            return;
        }

        memo.Observe(Name, scope.Now);
        if ((scope.Now < memo.ObservedAtSeconds + AiPacing.ThinkTimeSeconds(aircraft.Callsign, Name)) || !scope.Pacing.CanTransmit(scope.Now))
        {
            return;
        }

        string taxiway = TaxiwayAt(aircraft, bar) ?? aircraft.Ground.CurrentTaxiway ?? "the hold-short";
        aircraft.PendingWarnings.Add($"[AI-COORD] {scope.Position.Callsign} requests cross runway {end} at {taxiway} for {aircraft.Callsign}");
        scope.Pacing.MarkTransmitted(scope.Now, scope.Tick.AiRng);
        memo.Intent = GroundIntent.CrossingRequested;
        memo.PendingCrossingNodeId = bar.NodeId;
        memo.CoordinationRequestedAtSeconds = scope.Now;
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
