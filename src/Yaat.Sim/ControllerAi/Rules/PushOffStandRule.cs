using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 0: a jet or turboprop on a push-back stand asks for a push (<see cref="PilotPendingRequestKind.Pushback"/>),
/// and Ground answers it with the recorded <c>PUSH</c> to the stand's first planned target the live check grades clear
/// (<see cref="PushTargetLiveCheck"/>). The request re-armed the after-push call, so the crew then reports "pushed back
/// from gate" and <see cref="AnswerTaxiOutRule"/> taxis it.
///
/// <para>One push at a time per ramp area: while another aircraft at the same airport pushes in the same area (in its
/// <see cref="PushbackPhase"/> at any speed, a tow from a non-stand origin included, or issued a push it has not started;
/// <see cref="HoldingAfterPushbackPhase"/> does not count), and while every target of the stand is blocked, Ground
/// answers "standby" — once, and again whenever the crew asks again — and pushes as soon as the way is free. A standby
/// says its reason when a pusher or an inbound taxier holds the push (the traffic by operator and type with its stand,
/// or the traffic taxiing in the alley); a blocked target leaves it bare. The area is the lane family of the stand's
/// lead-out lane; a stand with no lead-out lane, or a pusher with no lane, is compared by distance instead
/// (<see cref="RampAreaRadiusFt"/>). Among the clear targets, one whose lane no other tug is pushing onto is preferred.
/// It never pushes to a blocked target (<c>PUSHF</c>) and never taxis the aircraft off a push-back stand. An aircraft an
/// RPO already pushed is left alone.</para>
///
/// <para>A tow stopped for the asking aircraft itself (the ground conflict detector holds it for that aircraft,
/// <see cref="AircraftGroundOps.AutoYieldTarget"/>) waits on it, so it does not hold the push for the ramp area; it still
/// counts as traffic when the targets are graded.</para>
///
/// <para>Ground also holds the push while another ground aircraft at the same airport has a remaining route (active, or
/// stored for the end of a rollout, <see cref="AircraftState.ActiveOrStoredTaxiRoute"/>) that reaches a node of the stand's
/// alley (<see cref="AlleyNodes"/>) within <see cref="InboundHorizonFt"/> feet along the route from its current position; a
/// stand with no lead-out lane compares remaining route nodes with <see cref="RampAreaRadiusFt"/> instead. The alley is the
/// RAMP pavement the stand's lead-out walks, without the named-taxiway mouth junctions, plus the nodes of the stand's
/// ramp-taxilane family when the lead-out lane is a ramp taxilane. Ground answers "standby" naming the traffic in the
/// alley behind it. A stopped taxier still counts; one under a hold, one yielding to the asking aircraft
/// (<see cref="AircraftGroundOps.AutoYieldTarget"/>), and one bound for the asking aircraft's own stand do not.</para>
///
/// <para>A wait that cannot end on its own opens a <see cref="AiAnomalyKind.PushbackHeld"/> anomaly with the standby that
/// finds it — the stand has no push plan, or every target is unflyable or blocked by aircraft parked and waiting on this
/// one — and any wait does at the <see cref="StandbysBeforeAnomaly"/>th standby for the same request.</para>
/// </summary>
public sealed class PushOffStandRule : IQueueServingRule
{
    /// <summary>The ramp area around a stand with no lead-out lane, feet from the stand node to the other pusher.</summary>
    public const double RampAreaRadiusFt = 600.0;

    /// <summary>How far ahead along a taxier's remaining route, feet, reaching a node of the stand's alley holds the push.</summary>
    public const double InboundHorizonFt = 1000.0;

    /// <summary>The standby for one request at which a push still held opens a <see cref="AiAnomalyKind.PushbackHeld"/> anomaly.</summary>
    public const int StandbysBeforeAnomaly = 3;

    private static readonly ILogger Log = SimLog.CreateLogger("PushOffStandRule");

    /// <summary>Each aircraft waiting on its pushback request, by callsign: what its last passes found.</summary>
    private readonly Dictionary<string, PushbackWait> _waits = new(StringComparer.Ordinal);

    /// <summary>The aircraft the rule still holds on this pass (asking, or with a pending AI push to re-check).</summary>
    private readonly HashSet<string> _asking = new(StringComparer.Ordinal);

    public string Name => "push-off-stand";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Pushback;

    /// <summary>Re-checks pending AI pushes and forgets the think time of aircraft that are not pushback entries of the queue.</summary>
    public void BeginPass(AiRuleScope scope)
    {
        _asking.Clear();
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (!scope.GroundQueue.Holds(aircraft, QueuedRequestKind.Pushback) && Visit(scope, aircraft))
            {
                _asking.Add(aircraft.Callsign);
            }
        }
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        if (Visit(scope, entry.Aircraft))
        {
            _asking.Add(entry.Aircraft.Callsign);
        }
    }

    public void EndPass(AiRuleScope scope)
    {
        foreach (string gone in _waits.Keys.Where(callsign => !_asking.Contains(callsign)).ToList())
        {
            _waits.Remove(gone);
        }

        scope.CloseVanished(AiAnomalyKind.PushbackHeld, _waits.Where(kv => kv.Value.Flagged).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Answers <paramref name="aircraft"/>'s request or re-checks its pending AI push; true while the rule still holds it.</summary>
    private bool Visit(AiRuleScope scope, AircraftState aircraft)
    {
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (scope.Tick.LayoutFor(aircraft) is not { } layout)
        {
            memo.ForgetObservation(Name);
            return false;
        }

        if (PendingPushToRecheck(aircraft, layout))
        {
            Recheck(scope, aircraft, memo, layout);
            return true;
        }

        if (!Applies(aircraft, layout) || (aircraft.PendingPilotRequest is not { } request))
        {
            memo.ForgetObservation(Name);
            return false;
        }

        PushbackWait wait = WaitFor(aircraft.Callsign, request);
        if (memo.CanAct(scope.Now))
        {
            Answer(
                new Ask
                {
                    Scope = scope,
                    Aircraft = aircraft,
                    Memo = memo,
                    Layout = layout,
                    Wait = wait,
                    Request = request,
                }
            );
        }

        return true;
    }

    /// <summary>
    /// Whether the rule re-checks a push already issued and still inside its reaction delay: at its push-back stand, holding a
    /// pending AI push and a pushback request, with no other pending push (an RPO push or a WAIT's, which the re-check must
    /// not override).
    /// </summary>
    private static bool PendingPushToRecheck(AircraftState aircraft, AirportGroundLayout layout) =>
        aircraft.IsOnGround
        && (aircraft.Phases?.CurrentPhase is AtParkingPhase)
        && (ParkedStandDeparture.Of(aircraft, layout) == StandDeparture.PushBack)
        && (aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Pushback })
        && aircraft.DeferredDispatches.Exists(ActionArms.IsPendingAiPush)
        && !aircraft.DeferredDispatches.Exists(IsOtherPendingPush);

    private static bool IsOtherPendingPush(DeferredDispatch deferred) =>
        !ActionArms.IsPendingAiPush(deferred) && ActionArms.HoldsPush(deferred.Payload);

    /// <summary>
    /// Re-grades a pending AI push's target (the check that issued it): a blocked target with another clear is pushed to again,
    /// and one with no clear target withdrawn with hold position.
    /// </summary>
    private void Recheck(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, AirportGroundLayout layout)
    {
        if (aircraft.PendingPilotRequest is not { } request)
        {
            return;
        }

        PushbackWait wait = WaitFor(aircraft.Callsign, request);
        if (!memo.CanAct(scope.Now) || (aircraft.Ground.ParkingSpot is not { } spot))
        {
            return;
        }

        if (layout.FindParkingByName(spot) is not { Name: { } stand } standNode)
        {
            return;
        }

        DeferredDispatch? pending = aircraft.DeferredDispatches.Find(ActionArms.IsPendingAiPush);
        if (pending is null)
        {
            return;
        }

        var ask = new Ask
        {
            Scope = scope,
            Aircraft = aircraft,
            Memo = memo,
            Layout = layout,
            Wait = wait,
            Request = request,
        };
        RecheckPending(ask, stand, standNode, pending);
    }

    private void RecheckPending(Ask ask, string stand, GroundNode standNode, DeferredDispatch pending)
    {
        List<AircraftState> pushers = [.. ask.Scope.Tick.Snapshot.Where(other => IsPusherHere(ask, other))];
        if (HoldForRampOrAlley(ask, stand, standNode, pushers, withdrawing: true))
        {
            return;
        }

        if (PendingTargetStaysClear(ask, stand, pending))
        {
            return;
        }

        TargetPass pass = ClearTargetFor(ask, stand, pushers);
        if (pass.Target is not { } target)
        {
            WithdrawPendingPush(ask, $"no push target clear ({pass.Outcomes})");
            return;
        }

        IssuePush(ask, target);
    }

    private static bool PendingTargetStaysClear(Ask ask, string stand, DeferredDispatch pending)
    {
        if (PlanFor(ask, stand) is not { } entry)
        {
            return false;
        }

        PrecomputedPushTarget? target = entry.Targets.FirstOrDefault(t =>
            string.Equals(t.Command, pending.SourceText, StringComparison.OrdinalIgnoreCase)
        );
        if (target is null)
        {
            return false;
        }

        return Grade(target, LiveCheckRequest(ask), ask.Wait).Outcome == PushTargetLiveOutcome.Clear;
    }

    /// <summary>
    /// Answers standby for a same-ramp pusher or an inbound alley taxier holding the push; true when it answered. With
    /// <paramref name="withdrawing"/> a pending AI push is withdrawn with hold position instead of answered standby.
    /// </summary>
    private bool HoldForRampOrAlley(Ask ask, string stand, GroundNode standNode, List<AircraftState> pushers, bool withdrawing)
    {
        List<AircraftState> sameArea = SameAreaHolders(ask, standNode, pushers);
        if (sameArea.Count > 0)
        {
            string logged = $"{string.Join(", ", sameArea.Select(holder => holder.Callsign))} pushing in the same ramp area";
            Hold(ask, stand, new HoldReason(logged, PushersSaid(ask.Aircraft, sameArea)), hopeless: false, withdrawing);
            return true;
        }

        List<AircraftState> inbound = InboundHolders(ask, standNode, stand, AlleyNodes(ask.Layout, standNode));
        if (inbound.Count > 0)
        {
            string logged = $"{string.Join(", ", inbound.Select(holder => holder.Callsign))} taxiing into the same alley";
            Hold(ask, stand, new HoldReason(logged, InboundSaid(ask.Aircraft, inbound)), hopeless: false, withdrawing);
            return true;
        }

        return false;
    }

    private void Hold(Ask ask, string stand, HoldReason reason, bool hopeless, bool withdrawing)
    {
        if (withdrawing)
        {
            WithdrawPendingPush(ask, reason.Logged);
            return;
        }

        Standby(ask, stand, reason, hopeless);
    }

    private void IssuePush(Ask ask, PrecomputedPushTarget target)
    {
        var intent = new AiIntent(Name, $"pushback requested; {target.Command}");
        if (ask.Scope.TryAnswer(ask.Aircraft, ask.Memo, target.Command, intent, ask.Request))
        {
            ask.Memo.Intent = GroundIntent.PushIssued;
        }
    }

    /// <summary>
    /// Withdraws a pending AI push with hold position (not standby: a bare standby does not cancel an approval the crew has
    /// read back) and clears the memo's push intent so the aircraft is not counted as a pusher.
    /// </summary>
    private void WithdrawPendingPush(Ask ask, string reason)
    {
        var intent = new AiIntent(Name, $"pushback requested; hold position: {reason}");
        if (ask.Scope.TryAnswer(ask.Aircraft, ask.Memo, "HP", intent, ask.Request))
        {
            ask.Memo.Intent = GroundIntent.None;
        }
    }

    /// <summary>
    /// Forgets every wait: a snapshot restore resets the brain. The stand plans are the world's
    /// (<see cref="SimulationWorld.PushPlans"/>).
    /// </summary>
    public void Reset() => _waits.Clear();

    /// <summary>
    /// How many times the live check has planned a target again for <paramref name="callsign"/>'s wait; zero when it is not
    /// waiting.
    /// </summary>
    /// <param name="callsign">The asking aircraft's callsign.</param>
    /// <returns>The count.</returns>
    internal int ReplansMadeFor(string callsign) => _waits.TryGetValue(callsign, out PushbackWait? wait) ? wait.Replans.ReplansMade : 0;

    /// <summary>
    /// The aircraft the rule acts on: on the ground, still parked on a push-back stand, its pushback request open, and no
    /// push already under way.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is on, or null when its airport has none.</param>
    /// <returns>Whether the rule answers its pushback request.</returns>
    public static bool Applies(AircraftState aircraft, AirportGroundLayout? layout) =>
        aircraft.IsOnGround
        && (aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Pushback })
        && (aircraft.Phases?.CurrentPhase is AtParkingPhase)
        && (ParkedStandDeparture.Of(aircraft, layout) == StandDeparture.PushBack)
        && !PushUnderWay(aircraft);

    /// <summary>A push an RPO already started: the aircraft's phases hold a pushback or after-push phase.</summary>
    private static bool PushUnderWay(AircraftState aircraft) =>
        aircraft.Phases?.Phases.Any(phase => phase is PushbackPhase or HoldingAfterPushbackPhase) == true;

    /// <summary>The wait for <paramref name="request"/>: the one already kept for it, else a fresh one (a new request starts over).</summary>
    private PushbackWait WaitFor(string callsign, PilotPendingRequest request)
    {
        if (!_waits.TryGetValue(callsign, out PushbackWait? wait) || (wait.RequestedAtSeconds != request.FirstRequestedAtSeconds))
        {
            wait = new PushbackWait(request.FirstRequestedAtSeconds);
            _waits[callsign] = wait;
        }

        return wait;
    }

    /// <summary>Pushes the aircraft when its ramp area is free and a target is clear; answers standby otherwise.</summary>
    private void Answer(Ask ask)
    {
        if ((ask.Aircraft.Ground.ParkingSpot is not { } spot) || (ask.Layout.FindParkingByName(spot) is not { Name: { } stand } standNode))
        {
            return;
        }

        List<AircraftState> pushers = [.. ask.Scope.Tick.Snapshot.Where(other => IsPusherHere(ask, other))];
        if (HoldForRampOrAlley(ask, stand, standNode, pushers, withdrawing: false) || BehindAThinkingAsker(ask, standNode))
        {
            return;
        }

        TargetPass pass = ClearTargetFor(ask, stand, pushers);
        if (pass.Target is not { } target)
        {
            Standby(ask, stand, new HoldReason($"no push target clear ({pass.Outcomes})", Said: null), pass.Hopeless);
            return;
        }

        IssuePush(ask, target);
    }

    /// <summary>
    /// Whether a pushback entry ahead of this one in the queue, on a stand in the same ramp area, is still inside its think
    /// time (which runs from its first ask): the push then waits silently for it, so a later asker with a shorter think time
    /// never jumps it.
    /// </summary>
    private bool BehindAThinkingAsker(Ask ask, GroundNode standNode)
    {
        foreach (QueuedRequest entry in ask.Scope.GroundQueue.Entries)
        {
            if (ReferenceEquals(entry.Aircraft, ask.Aircraft))
            {
                return false;
            }

            if ((entry.Kind == QueuedRequestKind.Pushback) && StillThinking(ask.Scope, entry) && StandInRampArea(ask, standNode, entry.Aircraft))
            {
                return true;
            }
        }

        return false;
    }

    private bool StillThinking(AiRuleScope scope, QueuedRequest entry) =>
        (entry.FirstAskSeconds is { } asked) && (scope.Now < asked + AiPacing.ThinkTimeSeconds(entry.Aircraft.Callsign, Name));

    /// <summary>
    /// Whether <paramref name="other"/> is parked on a stand of the same ramp area as <paramref name="standNode"/>: the same
    /// ground layout, and the stands' lead-out lanes in one lane family, or — when either stand has no lead-out lane —
    /// within <see cref="RampAreaRadiusFt"/> of each other (the test <see cref="InRampArea"/> makes for a pusher).
    /// </summary>
    private static bool StandInRampArea(Ask ask, GroundNode standNode, AircraftState other)
    {
        if (
            !ReferenceEquals(ask.Scope.Tick.LayoutFor(other), ask.Layout)
            || (other.Ground.ParkingSpot is not { } spot)
            || (ask.Layout.FindParkingByName(spot) is not { } otherStand)
        )
        {
            return false;
        }

        string? standLane = RampLaneReposition.LeadOutLane(standNode);
        string? otherLane = RampLaneReposition.LeadOutLane(otherStand);
        if ((standLane is null) || (otherLane is null))
        {
            return GeoMath.DistanceNm(standNode.Position, otherStand.Position) * GeoMath.FeetPerNm <= RampAreaRadiusFt;
        }

        return InLaneFamily(ask.Layout, standLane, otherLane);
    }

    /// <summary>
    /// The pushers in the ramp area of <paramref name="standNode"/> that hold the asking aircraft: every one but a tow
    /// stopped for the asking aircraft itself (<see cref="TowStoppedFor"/>), which waits on it.
    /// </summary>
    private static List<AircraftState> SameAreaHolders(Ask ask, GroundNode standNode, List<AircraftState> pushers)
    {
        List<AircraftState> holders = [];
        foreach (AircraftState pusher in pushers.Where(pusher => InRampArea(ask.Layout, standNode, pusher)))
        {
            if (TowStoppedFor(pusher, ask.Aircraft))
            {
                Log.STowIsStoppedForIt(ask.Aircraft.Callsign, pusher.Callsign);

                continue;
            }

            holders.Add(pusher);
        }

        return holders;
    }

    /// <summary>
    /// The ground taxiers at this airport whose remaining route reaches a node of the stand's alley within
    /// <see cref="InboundHorizonFt"/> feet along the route (with no lead-out lane, a remaining route node within
    /// <see cref="RampAreaRadiusFt"/> of the stand), excluding one under a hold, one yielding to the asking aircraft, and one
    /// bound for the asking aircraft's own stand.
    /// </summary>
    private static List<AircraftState> InboundHolders(Ask ask, GroundNode standNode, string stand, HashSet<int>? alley)
    {
        List<AircraftState> holders = [];
        foreach (AircraftState other in ask.Scope.Tick.Snapshot)
        {
            if (IsInboundHolder(ask, standNode, stand, other, alley))
            {
                holders.Add(other);
            }
        }

        return holders;
    }

    private static bool IsInboundHolder(Ask ask, GroundNode standNode, string stand, AircraftState other, HashSet<int>? alley)
    {
        if (!IsTaxierHere(ask, other) || (other.ActiveOrStoredTaxiRoute is not { } route))
        {
            return false;
        }

        return (route.CurrentSegmentIndex < route.Segments.Count)
            && (other.Ground.Hold is null)
            && !YieldsToAsker(ask, other)
            && !BoundForStand(route, stand)
            && RouteReachesAlley(standNode, route, other, alley);
    }

    private static bool IsTaxierHere(Ask ask, AircraftState other) =>
        !ReferenceEquals(other, ask.Aircraft) && other.IsOnGround && ReferenceEquals(ask.Scope.Tick.LayoutFor(other), ask.Layout);

    private static bool YieldsToAsker(Ask ask, AircraftState other) =>
        string.Equals(other.Ground.AutoYieldTarget, ask.Aircraft.Callsign, StringComparison.OrdinalIgnoreCase);

    private static bool BoundForStand(TaxiRoute route, string stand) =>
        (route.DestinationParking is { Length: > 0 } destination) && string.Equals(destination, stand, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The stand's alley node set, or null when the stand has no lead-out lane: the RAMP pavement reachable from the stand
    /// across edges that carry no named taxiway, without the mouth junctions that also join a named taxiway, plus — when the
    /// lead-out lane is a ramp taxilane — every node of an edge whose names are in the stand's ramp-taxilane family.
    /// </summary>
    private static HashSet<int>? AlleyNodes(AirportGroundLayout layout, GroundNode standNode)
    {
        string? lane = RampLaneReposition.LeadOutLane(standNode);
        if (lane is null)
        {
            return null;
        }

        HashSet<int> nodes = RampPavementNodes(standNode);
        if (!RampLaneReposition.IsRampTaxilane(layout, lane))
        {
            return nodes;
        }

        foreach (IGroundEdge edge in layout.AllEdges)
        {
            if (EdgeInLaneFamily(layout, lane, edge))
            {
                foreach (GroundNode node in edge.Nodes)
                {
                    if (!IsFamilyMouth(layout, lane, node))
                    {
                        nodes.Add(node.Id);
                    }
                }
            }
        }

        return nodes;
    }

    private static bool EdgeInLaneFamily(AirportGroundLayout layout, string lane, IGroundEdge edge)
    {
        foreach (string name in RampLaneReposition.EdgeNames(edge))
        {
            if (InLaneFamily(layout, lane, name))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<int> RampPavementNodes(GroundNode standNode)
    {
        var walked = new Dictionary<int, GroundNode> { [standNode.Id] = standNode };
        var queue = new Queue<GroundNode>();
        queue.Enqueue(standNode);
        while (queue.Count > 0)
        {
            GroundNode node = queue.Dequeue();
            foreach (IGroundEdge edge in node.Edges)
            {
                if (RampLaneReposition.FirstNamedTaxiway(edge) is not null)
                {
                    continue;
                }

                GroundNode next = edge.OtherNode(node);
                if (walked.TryAdd(next.Id, next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        var nodes = new HashSet<int>();
        foreach (GroundNode node in walked.Values)
        {
            if (!IsAlleyMouth(node))
            {
                nodes.Add(node.Id);
            }
        }

        return nodes;
    }

    private static bool IsAlleyMouth(GroundNode node)
    {
        if (node.Type is not (GroundNodeType.TaxiwayIntersection or GroundNodeType.RunwayHoldShort))
        {
            return false;
        }

        foreach (IGroundEdge edge in node.Edges)
        {
            if (IsPureNamedTaxiway(edge))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPureNamedTaxiway(IGroundEdge edge)
    {
        bool namedOther = false;
        foreach (string name in RampLaneReposition.EdgeNames(edge))
        {
            if (string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            namedOther |= !string.IsNullOrWhiteSpace(name);
        }

        return namedOther;
    }

    private static bool IsFamilyMouth(AirportGroundLayout layout, string lane, GroundNode node)
    {
        if (node.Type is not (GroundNodeType.TaxiwayIntersection or GroundNodeType.RunwayHoldShort))
        {
            return false;
        }

        foreach (IGroundEdge edge in node.Edges)
        {
            if ((edge is not GroundArc) && IsOutsideFamily(layout, lane, edge.TaxiwayName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOutsideFamily(AirportGroundLayout layout, string lane, string name) =>
        !string.IsNullOrWhiteSpace(name) && !string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase) && !InLaneFamily(layout, lane, name);

    internal static bool RouteReachesAlley(GroundNode standNode, TaxiRoute route, AircraftState other, HashSet<int>? alley)
    {
        int start = Math.Max(0, route.CurrentSegmentIndex);
        double distanceNm = 0;
        for (int i = start; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            distanceNm += (i == start) ? GeoMath.DistanceNm(other.Position, segment.Edge.ToNode.Position) : segment.Edge.DistanceNm;
            if (distanceNm * GeoMath.FeetPerNm > InboundHorizonFt)
            {
                return false;
            }

            if (ReachesAlleyNode(standNode, segment.Edge.ToNode, alley))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReachesAlleyNode(GroundNode standNode, GroundNode node, HashSet<int>? alley) =>
        (alley is null) ? (GeoMath.DistanceNm(standNode.Position, node.Position) * GeoMath.FeetPerNm <= RampAreaRadiusFt) : alley.Contains(node.Id);

    /// <summary>
    /// Whether <paramref name="pusher"/> is under tow and the ground conflict detector holds it for
    /// <paramref name="aircraft"/> (<see cref="AircraftGroundOps.AutoYieldTarget"/>).
    /// </summary>
    private static bool TowStoppedFor(AircraftState pusher, AircraftState aircraft) =>
        (pusher.Phases?.CurrentPhase is PushbackPhase)
        && string.Equals(pusher.Ground.AutoYieldTarget, aircraft.Callsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="other"/> is another aircraft pushing at this aircraft's airport: the same ground layout, and in
    /// its <see cref="PushbackPhase"/> or issued a push it has not started yet (it is still parked; the pilot's reaction delay
    /// has not run out, whether the push is a pending AI deferral or one this brain issued inside its effect window — the
    /// scenario's <c>CommandRunDelayMaxSeconds</c> plus <see cref="AiRuleScope.EffectGraceSeconds"/>).
    /// </summary>
    private static bool IsPusherHere(Ask ask, AircraftState other) =>
        !ReferenceEquals(other, ask.Aircraft) && IsPushing(ask.Scope, other) && ReferenceEquals(ask.Scope.Tick.LayoutFor(other), ask.Layout);

    private static bool IsPushing(AiRuleScope scope, AircraftState other) =>
        other.DeferredDispatches.Exists(ActionArms.IsPendingAiPush) || IsPushingByPhase(scope, other);

    private static bool IsPushingByPhase(AiRuleScope scope, AircraftState other) =>
        other.Phases?.CurrentPhase switch
        {
            PushbackPhase or TugReleasePhase => true,
            AtParkingPhase => (other.Ground.PushedBackFrom is null)
                && scope.Memos.TryGetValue(other.Callsign, out AiAircraftMemo? memo)
                && (memo.Intent == GroundIntent.PushIssued)
                && (scope.Now <= memo.IssuedAtSeconds + scope.Tick.Scenario.CommandRunDelayMaxSeconds + AiRuleScope.EffectGraceSeconds),
            _ => false,
        };

    /// <summary>
    /// "Standby" (<c>STBY</c>) while the push must wait, once per asking: the request goes to standby and the crew asks
    /// again later (<see cref="PilotRequestTracker.StandbyFollowUpDelaySeconds"/>), when it is answered again. The standby
    /// carries <paramref name="reason"/>'s said text after <c>STBY</c> when it has one. The standby that finds the wait
    /// <paramref name="hopeless"/>, and the <see cref="StandbysBeforeAnomaly"/>th for the request, opens a
    /// <see cref="AiAnomalyKind.PushbackHeld"/> anomaly naming the stand and why it waits.
    /// </summary>
    private void Standby(Ask ask, string stand, HoldReason reason, bool hopeless)
    {
        AircraftState aircraft = ask.Aircraft;
        if (aircraft.PendingPilotRequest is not { ResponseState: PilotPendingRequestResponseState.None })
        {
            return;
        }

        Log.PushbackHeld(aircraft.Callsign, reason.Logged);
        string canonical = reason.Said is { } said ? $"STBY {said}" : "STBY";
        if (!ask.Scope.TryAnswer(aircraft, ask.Memo, canonical, new AiIntent(Name, $"pushback requested; standby: {reason.Logged}"), ask.Request))
        {
            return;
        }

        PushbackWait wait = ask.Wait;
        wait.Standbys++;
        if (!hopeless && (wait.Standbys < StandbysBeforeAnomaly))
        {
            return;
        }

        wait.Flagged = true;
        string why = hopeless ? "nothing it waits for can clear" : $"still held at standby {wait.Standbys}";
        ask.Scope.Tick.Anomalies.Open(
            AiAnomalyKind.PushbackHeld,
            ask.Scope.Position.PositionId,
            aircraft.Callsign,
            ask.Scope.Now,
            $"pushback from stand {stand} held, {why}: {reason.Logged}"
        );
    }

    /// <summary>
    /// The text said after <c>STBY</c> for <paramref name="holders"/> pushing in the same ramp area: one names the traffic
    /// and its stand, two name both stands, three or more speak of multiple aircraft; null when there are none.
    /// </summary>
    internal static string? PushersSaid(AircraftState asker, IReadOnlyList<AircraftState> holders)
    {
        if (holders.Count == 0)
        {
            return null;
        }

        if (holders.Count >= 3)
        {
            return "multiple aircraft pushing in your area";
        }

        if (holders.Count == 2)
        {
            return TwoPushersSaid(holders[0], holders[1]);
        }

        AircraftState pusher = holders[0];
        string traffic = Traffic(asker, pusher);
        return StandOf(pusher) is { } stand ? $"{traffic} pushing off {NamedStand(stand)}" : $"{traffic} pushing in your area";
    }

    private static string TwoPushersSaid(AircraftState first, AircraftState second)
    {
        if ((StandOf(first) is not { } firstStand) || (StandOf(second) is not { } secondStand))
        {
            return "traffic pushing in your area";
        }

        return $"traffic pushing off {TwoStandsSaid(firstStand, secondStand)}";
    }

    /// <summary>
    /// Two stands as the standby names them, each with the noun of its kind (<see cref="PilotResponder.StandNoun"/>): one
    /// noun for two gates ("gates S5 and S6") or two parking stands ("parking RON9 and RON10"), otherwise each stand with
    /// its own noun ("gate S5 and parking RON9", "gate S5 and CARGO1").
    /// </summary>
    private static string TwoStandsSaid(string first, string second)
    {
        string firstNoun = PilotResponder.StandNoun(first);
        string secondNoun = PilotResponder.StandNoun(second);
        if ((firstNoun.Length > 0) && string.Equals(firstNoun, secondNoun, StringComparison.Ordinal))
        {
            string shared = string.Equals(firstNoun, "gate", StringComparison.Ordinal) ? "gates" : firstNoun;
            return $"{shared} {first} and {second}";
        }

        return $"{NamedStand(first, firstNoun)} and {NamedStand(second, secondNoun)}";
    }

    private static string NamedStand(string stand) => NamedStand(stand, PilotResponder.StandNoun(stand));

    private static string NamedStand(string stand, string noun) => (noun.Length > 0) ? $"{noun} {stand}" : stand;

    /// <summary>
    /// The text said after <c>STBY</c> for <paramref name="holders"/> taxiing into the alley behind the asking aircraft:
    /// one names the traffic, two or more say traffic; null when there are none.
    /// </summary>
    internal static string? InboundSaid(AircraftState asker, IReadOnlyList<AircraftState> holders) =>
        holders.Count switch
        {
            0 => null,
            1 => $"{Traffic(asker, holders[0])} taxiing into the alley behind you",
            _ => "traffic taxiing into the alley behind you",
        };

    /// <summary>
    /// The traffic called by <paramref name="other"/> for <paramref name="asker"/>: the operator then the type, where the
    /// operator is "company" for the asking aircraft's own airline, else the other aircraft's airline code, and is left out
    /// for a non-airline callsign; "traffic" alone when the type is blank.
    /// </summary>
    internal static string Traffic(AircraftState asker, AircraftState other)
    {
        string type = ScenarioFleetRealism.BaseType(other.AircraftType);
        if (type.Length == 0)
        {
            return "traffic";
        }

        string? askerAirline = ScenarioFleetRealism.AirlineOf(asker.Callsign);
        string? otherAirline = ScenarioFleetRealism.AirlineOf(other.Callsign);
        if ((askerAirline is not null) && string.Equals(askerAirline, otherAirline, StringComparison.Ordinal))
        {
            return $"company {type}";
        }

        return otherAirline is not null ? $"{otherAirline} {type}" : type;
    }

    /// <summary>
    /// The stand a pusher names: the spot it is parked on while it is in <see cref="AtParkingPhase"/> (a push issued but
    /// not started), else the stand it pushed back from.
    /// </summary>
    private static string? StandOf(AircraftState pusher) =>
        (pusher.Phases?.CurrentPhase is AtParkingPhase) ? pusher.Ground.ParkingSpot : pusher.Ground.PushedBackFrom;

    /// <summary>
    /// Whether <paramref name="pusher"/> is pushing in the ramp area of <paramref name="standNode"/>: its lane (the lead-out
    /// lane of the stand it pushed from, else the taxi edge it is on) is in the lane family of the stand's lead-out lane,
    /// or — when either has no lane — it is within <see cref="RampAreaRadiusFt"/> of the stand node.
    /// </summary>
    private static bool InRampArea(AirportGroundLayout layout, GroundNode standNode, AircraftState pusher)
    {
        string? standLane = RampLaneReposition.LeadOutLane(standNode);
        string? pusherLane = PusherLane(layout, pusher);
        if ((standLane is null) || (pusherLane is null))
        {
            return GeoMath.DistanceNm(standNode.Position, pusher.Position) * GeoMath.FeetPerNm <= RampAreaRadiusFt;
        }

        return InLaneFamily(layout, standLane, pusherLane);
    }

    /// <summary>
    /// Whether <paramref name="otherLane"/> is the stand's lead-out lane <paramref name="standLane"/>, or a sibling ramp
    /// taxilane of it when both are ramp taxilanes.
    /// </summary>
    private static bool InLaneFamily(AirportGroundLayout layout, string standLane, string? otherLane) =>
        (otherLane is not null)
        && (
            string.Equals(standLane, otherLane, StringComparison.OrdinalIgnoreCase)
            || (
                RampLaneReposition.AreSiblingLanes(standLane, otherLane)
                && RampLaneReposition.IsRampTaxilane(layout, standLane)
                && RampLaneReposition.IsRampTaxilane(layout, otherLane)
            )
        );

    /// <summary>
    /// The lane a pusher is in: the lead-out lane of the stand it pushed from (or is still parked on, its push issued but
    /// not started), else the nearest taxi edge's name, else null.
    /// </summary>
    private static string? PusherLane(AirportGroundLayout layout, AircraftState pusher)
    {
        string? origin = StandOf(pusher);
        if ((origin is { Length: > 0 }) && (layout.FindParkingByName(origin) is { } originNode))
        {
            return RampLaneReposition.LeadOutLane(originNode);
        }

        return layout.FindNearestTaxiEdge(pusher.Position)?.Edge.TaxiwayName;
    }

    /// <summary>
    /// The stand's planned target the live check grades clear against every aircraft about, preferring one whose lane no
    /// other tug is pushing onto, with each target's outcome listed (<c>PUSH TC unflyable, PUSH TE blocked by SWA2436</c>);
    /// a null target when the stand has no plan or no target of it is clear, hopeless when no target is merely blocked by
    /// something that can move.
    /// </summary>
    private TargetPass ClearTargetFor(Ask ask, string stand, List<AircraftState> pushers)
    {
        if (PlanFor(ask, stand) is not { } entry)
        {
            return new TargetPass(null, "the stand has no push plan", Hopeless: true);
        }

        PushTargetLiveCheckRequest request = LiveCheckRequest(ask);
        List<TargetVerdict> verdicts = [.. entry.Targets.Select(target => Grade(target, request, ask.Wait))];
        string outcomes = string.Join(", ", verdicts.Select(v => $"{v.Target.Command} {v.Text}"));
        ask.Wait.Blockers = [.. verdicts.Select(v => v.Blocker).OfType<string>()];
        List<PrecomputedPushTarget> clear = [.. verdicts.Where(v => v.Outcome == PushTargetLiveOutcome.Clear).Select(v => v.Target)];
        ask.Wait.AnyClear = clear.Count > 0;
        if (clear.Count == 0)
        {
            Log.NoPushTargetOfStandAt(ask.Aircraft.Callsign, stand, ask.Layout.AirportId, outcomes);
            bool hopeless = !verdicts.Any(v => (v.Blocker is { } blocker) && !WaitsOn(blocker, ask.Aircraft.Callsign));
            return new TargetPass(null, outcomes, hopeless);
        }

        HashSet<string> busyLanes = BusyLanes(pushers);
        return new TargetPass(clear.FirstOrDefault(target => !busyLanes.Contains(target.Name)) ?? clear[0], outcomes, Hopeless: false);
    }

    private static PushTargetLiveCheckRequest LiveCheckRequest(Ask ask) =>
        new()
        {
            Subject = NeighbourCandidate.From(ask.Aircraft),
            Actual = AircraftFootprint.FromType(ask.Aircraft.AircraftType),
            Layout = ask.Layout,
            Others = NeighbourCandidate.OnGround(ask.Scope.Tick.Snapshot),
            Replans = ask.Wait.Replans,
        };

    /// <summary>
    /// One target's outcome for the asking aircraft; a target whose push would wait on the stand for an aircraft is graded blocked
    /// by it, so AI Ground stands by rather than pushing into the wait. An unflyable outcome is kept for the rest of the wait — the parked pose
    /// and the type it is flown with do not change — and not checked again.
    /// </summary>
    private static TargetVerdict Grade(PrecomputedPushTarget target, PushTargetLiveCheckRequest request, PushbackWait wait)
    {
        if (wait.Unflyable.Contains(target.Command))
        {
            return new TargetVerdict(target, PushTargetLiveOutcome.Unflyable, Blocker: null, "unflyable");
        }

        PushTargetLiveVerdict verdict = PushTargetLiveCheck.Check(target, request);
        switch (verdict.Outcome)
        {
            case PushTargetLiveOutcome.Unflyable:
                wait.Unflyable.Add(target.Command);
                return new TargetVerdict(target, PushTargetLiveOutcome.Unflyable, Blocker: null, "unflyable");
            case PushTargetLiveOutcome.Blocked:
                return new TargetVerdict(target, PushTargetLiveOutcome.Blocked, verdict.BlockerCallsign, $"blocked by {verdict.BlockerCallsign}");
            case PushTargetLiveOutcome.WaitsFor:
                return new TargetVerdict(target, PushTargetLiveOutcome.Blocked, verdict.WaitsForCallsign, $"blocked by {verdict.WaitsForCallsign}");
            case PushTargetLiveOutcome.Clear:
                return new TargetVerdict(target, PushTargetLiveOutcome.Clear, Blocker: null, "clear");
            default:
                throw new ArgumentOutOfRangeException(nameof(request), verdict.Outcome, "Unknown push target outcome");
        }
    }

    /// <summary>
    /// Whether <paramref name="blocker"/> is itself parked waiting on <paramref name="callsign"/>: it is asking for a push
    /// this rule answers, no target of its stand was clear on its last pass, and <paramref name="callsign"/> blocked one.
    /// </summary>
    private bool WaitsOn(string blocker, string callsign) =>
        _waits.TryGetValue(blocker, out PushbackWait? wait) && !wait.AnyClear && wait.Blockers.Contains(callsign);

    /// <summary>The taxiways other tugs' moves end on (<see cref="PushbackPhase.EndTaxiway"/>).</summary>
    private static HashSet<string> BusyLanes(List<AircraftState> pushers)
    {
        var lanes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AircraftState pusher in pushers)
        {
            if (pusher.Phases is not { } phases)
            {
                continue;
            }

            foreach (PushbackPhase move in phases.Phases.OfType<PushbackPhase>())
            {
                if (move.EndTaxiway is { Length: > 0 } lane)
                {
                    lanes.Add(lane);
                }
            }
        }

        return lanes;
    }

    /// <summary>
    /// The stand's push plan for the aircraft's design group, read from the world's store (<see cref="PushPlanStore"/>),
    /// where the scenario load or the aircraft's spawn put it. A plan missing there is a bug: it is logged and the stand
    /// is planned now, on the tick, and stored. <paramref name="stand"/> is the layout node's own name, as the seed and
    /// the planner match it exactly.
    /// </summary>
    private static PushTargetEntry? PlanFor(Ask ask, string stand)
    {
        PushPlanStore store = ask.Scope.Tick.World.PushPlans;
        AirplaneDesignGroup group = AirplaneDesignGroups.GroupForType(ask.Aircraft.AircraftType);
        if (store.TryGet(ask.Layout, stand, group, out PushTargetEntry? stored))
        {
            return stored;
        }

        Log.ThePushPlanOfStandAt(ask.Aircraft.Callsign, stand, ask.Layout.AirportId);
        return store.PlanStand(ask.Layout, stand, group);
    }

    /// <summary>
    /// A standby's internal reason for the log, intent rationale and anomaly, and the text said after <c>STBY</c> (null for a
    /// bare standby).
    /// </summary>
    private readonly record struct HoldReason(string Logged, string? Said);

    /// <summary>One answer's inputs: the evaluation, the asking aircraft, its memo, its layout, its wait and its pushback request.</summary>
    private readonly record struct Ask
    {
        public required AiRuleScope Scope { get; init; }

        public required AircraftState Aircraft { get; init; }

        public required AiAircraftMemo Memo { get; init; }

        public required AirportGroundLayout Layout { get; init; }

        public required PushbackWait Wait { get; init; }

        public required PilotPendingRequest Request { get; init; }
    }

    /// <summary>A target pass: the target to push to (null when none is clear), every outcome as listed, and whether the wait is hopeless.</summary>
    private sealed record TargetPass(PrecomputedPushTarget? Target, string Outcomes, bool Hopeless);

    /// <summary>One target's outcome: the blocker's callsign when blocked or held, and the outcome as the rationale lists it.</summary>
    private sealed record TargetVerdict(PrecomputedPushTarget Target, PushTargetLiveOutcome Outcome, string? Blocker, string Text);

    /// <summary>
    /// What the rule keeps about one aircraft's wait for a push, for the request first made at
    /// <see cref="RequestedAtSeconds"/>: the standbys answered, the targets found unflyable, the targets planned again past a
    /// parked aircraft, what blocked it last pass, and whether it was flagged.
    /// </summary>
    private sealed class PushbackWait(double requestedAtSeconds)
    {
        public double RequestedAtSeconds { get; } = requestedAtSeconds;

        public int Standbys { get; set; }

        public HashSet<string> Unflyable { get; } = new(StringComparer.Ordinal);

        public PushReplanMemo Replans { get; } = new();

        public HashSet<string> Blockers { get; set; } = new(StringComparer.Ordinal);

        public bool AnyClear { get; set; }

        public bool Flagged { get; set; }
    }
}

internal static partial class PushOffStandRuleLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: {Pusher}'s tow is stopped for it; not held for the same ramp area")]
    internal static partial void STowIsStoppedForIt(this ILogger logger, string callsign, string pusher);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: pushback held, {Reason}")]
    internal static partial void PushbackHeld(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: no push target of stand {Stand} at {Airport} is clear: {Outcomes}")]
    internal static partial void NoPushTargetOfStandAt(this ILogger logger, string callsign, string stand, string airport, string outcomes);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: the push plan of stand {Stand} at {Airport} was not made before the tick; planning it on the tick"
    )]
    internal static partial void ThePushPlanOfStandAt(this ILogger logger, string callsign, string stand, string airport);
}
