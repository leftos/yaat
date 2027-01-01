using System.Globalization;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 2: each runway a taxi route crosses needs local control's approval (7110.65 §3-1-3.a), one crossing at
/// a time (§3-7-2.c). The core decides it (<see cref="RunwayCrossing"/>): when nobody works Local at the airport
/// (<see cref="CabStaffing.LocalIsStaffed"/>), or the runway is inactive, Ground clears the crossing
/// itself once it is safe; otherwise it asks Local and crosses on the approval.
/// This class reads the traffic for the core (<see cref="CrossingAskRows"/>, <see cref="CrossingRows"/>) for each crossing in the
/// position's request queue, issues the crossing it clears, puts the request on the crosser's terminal and keeps the
/// <see cref="AiAnomalyKind.CoordinationTimeout"/> episode of one still not approved two minutes after it was asked for.
/// An AI Local answers on the coordination bus (<see cref="AiCoordinationBus"/>); a human Local answers by clearing the crossing. A
/// crossing the AutoCrossRunwayMode setting pre-cleared never shows an uncleared bar, so standing approval needs no special case.
/// </summary>
public sealed class RunwayCrossingRule : IQueueServingRule
{
    /// <summary>How far before an uncleared crossing bar Ground pre-clears it instead of letting the aircraft stop.</summary>
    public const double PreClearDistanceFt = Yaat.ControllerAi.Coordination.RunwayClaims.PreClearDistanceFt;

    /// <summary>How long a request may go without an approval; then it is an anomaly, and Ground asks again.</summary>
    public const double CoordinationTimeoutSeconds = RunwayCrossing.CoordinationTimeoutSeconds;

    /// <summary>How much route distance (ft) after the near bar a same-runway hold-short still counts as the crossing's far bar.</summary>
    private const double FarBarMaxRouteFt = 1000;

    /// <summary>The aircraft whose crossing request timed out on this pass.</summary>
    private readonly HashSet<string> _timedOut = new(StringComparer.Ordinal);

    public string Name => RunwayCrossing.RuleName;

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Crossing;

    public void BeginPass(AiRuleScope scope)
    {
        _timedOut.Clear();
        var waiting = scope
            .Jurisdiction.Where(aircraft => scope.GroundQueue.Holds(aircraft, QueuedRequestKind.Crossing))
            .Select(aircraft => aircraft.Callsign)
            .ToHashSet(StringComparer.Ordinal);
        RunwayCrossing.BeginPass([.. scope.Jurisdiction.Select(aircraft => aircraft.Callsign)], waiting, scope.Desk, scope.Tick.Coordination.Ledger);
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        if (CrossingAskRows.AskOf(scope, entry.Aircraft) is not { } ask)
        {
            return;
        }

        CrossingServed served = RunwayCrossing.Serve(ask, scope.Desk, scope.Tick.Coordination.Ledger, new TickCrossingChecks(scope.Tick));
        if (served.Issued is { } issued)
        {
            scope.Send(issued);
        }

        if (served.Said is { } said)
        {
            entry.Aircraft.PendingWarnings.Add(CoordinationWords.For(scope.Position.Callsign, said));
        }

        if (served.Overdue is { } overdue)
        {
            Report(scope, overdue);
        }
    }

    /// <summary>
    /// Closes the episodes of the crossings no longer overdue. An aircraft waiting at a borrowed stretch shares the kind and has no
    /// crossing request, so its episode is left to <see cref="BorrowStretchRule"/>.
    /// </summary>
    public void EndPass(AiRuleScope scope) =>
        scope.CloseVanished(
            AiAnomalyKind.CoordinationTimeout,
            BorrowStretchRule.WaitingIn(scope).Select(aircraft => aircraft.Callsign).Concat(_timedOut).ToHashSet(StringComparer.Ordinal)
        );

    private void Report(AiRuleScope scope, Finding.CoordinationTimeout overdue)
    {
        _timedOut.Add(overdue.AircraftId);
        string detail = string.Create(
            CultureInfo.InvariantCulture,
            $"crossing of runway {overdue.RunwayEnd} requested at {overdue.AskedAtSeconds:F0}s is still not approved"
        );
        scope.Tick.Anomalies.Open(AiAnomalyKind.CoordinationTimeout, overdue.PositionId, overdue.AircraftId, scope.Now, detail);
    }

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
