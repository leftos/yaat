using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Host;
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
/// finds it — the stand has no push plan, or every target is unflyable or blocked by something that cannot clear
/// (<see cref="PushChoice"/>) — and any wait does at the first standby once it is <see cref="PushbackHeldAgeSeconds"/> old, counted from
/// when its call was heard.</para>
///
/// <para>A held push reserves what it waits for, its ramp area and its stand alley, on the same tick (<see
/// cref="AiRuleScope.Reservations"/>). Every pushback answer is decided, in queue order, before the walk serves its first
/// entry (<see cref="DecideHolds"/>), and said when the walk reaches the entry: a later push off a stand in the same ramp
/// area stands by ("behind company B737 at parking RON9 for push"), and a taxi request whose route enters the alley is held
/// wherever it stands in the queue (<see cref="ReservedTaxiHold"/>), except a request whose tail is still inside a runway
/// and an arrival on its runway exit, which no reservation holds (<see cref="ReservedHold.Judge"/>). A hopeless wait
/// reserves nothing — every target blocked by something that cannot clear: an aircraft parked waiting on this one, one
/// parked with no open pilot request, or one AI Ground has given up on — nor does an aircraft AI Ground has given up on. A
/// reservation never holds an aircraft the held push reaches through its waits as they stand at that hold, the wait graph's
/// edges and each reached aircraft's physical yield (<see cref="AircraftGroundOps.AutoYieldTarget"/>), nor one standing
/// inside the alley and not parked (its leaving frees the alley) (<see cref="GroundReservation.CanHold"/>). A push held for
/// its ramp area or alley also waits on the target blockers its last target pass found, so its reservation never holds them
/// either. A push held by a reservation reserves nothing of its own.</para>
/// </summary>
public sealed class PushOffStandRule : IQueueServingRule
{
    /// <summary>The ramp area around a stand with no lead-out lane, feet from the stand node to the other pusher.</summary>
    public const double RampAreaRadiusFt = 600.0;

    /// <summary>How far ahead along a taxier's remaining route, feet, reaching a node of the stand's alley holds the push.</summary>
    public const double InboundHorizonFt = 1000.0;

    /// <summary>How long after its call was heard, seconds, a push may be held before it opens a <see cref="AiAnomalyKind.PushbackHeld"/>.</summary>
    public const double PushbackHeldAgeSeconds = 600.0;

    private static readonly ILogger Log = SimLog.CreateLogger("PushOffStandRule");

    /// <summary>Each aircraft waiting on its pushback request, by callsign: what its last passes found.</summary>
    private readonly Dictionary<string, PushbackWait> _waits = new(StringComparer.Ordinal);

    /// <summary>The aircraft the rule still holds on this pass (asking, or with a pending AI push to re-check).</summary>
    private readonly HashSet<string> _asking = new(StringComparer.Ordinal);

    /// <summary>The answers <see cref="DecideHolds"/> decided on this pass, by callsign, each said when the walk reaches its entry.</summary>
    private readonly Dictionary<string, PushDecision> _decided = new(StringComparer.Ordinal);

    /// <summary>Whether this pass's pushback answers are decided.</summary>
    private bool _holdsDecided;

    public string Name => "push-off-stand";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Pushback;

    /// <summary>Re-checks pending AI pushes and forgets the think time of aircraft that are not pushback entries of the queue.</summary>
    public void BeginPass(AiRuleScope scope)
    {
        _asking.Clear();
        _decided.Clear();
        _holdsDecided = false;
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
        DecideHolds(scope);
        if (Visit(scope, entry.Aircraft))
        {
            _asking.Add(entry.Aircraft.Callsign);
        }
    }

    public void EndPass(AiRuleScope scope)
    {
        _decided.Clear();
        foreach (string gone in _waits.Keys.Where(callsign => !_asking.Contains(callsign)).ToList())
        {
            _waits.Remove(gone);
        }

        scope.Waits.KeepOwned(Name, _asking);

        scope.CloseVanished(AiAnomalyKind.PushbackHeld, _waits.Where(kv => kv.Value.Flagged).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Decides every pushback entry's answer, in queue order, before the queue walk serves a taxi request a reservation can hold
    /// (<see cref="Brains.GroundBrain"/> calls it before serving the first entry; <see cref="Serve"/> at the latest), so each
    /// held push's reservation is made, and its wait edge written, before those requests are decided, whatever their places in
    /// the queue. Each answer is still said when the walk reaches its entry, so the queue order keeps deciding who transmits.
    /// Once per pass; a later call decides nothing.
    /// </summary>
    public void DecideHolds(AiRuleScope scope)
    {
        if (_holdsDecided)
        {
            return;
        }

        _holdsDecided = true;
        foreach (QueuedRequest entry in scope.GroundQueue.Entries.Where(entry => entry.Kind == QueuedRequestKind.Pushback))
        {
            if (DecideAhead(scope, entry.Aircraft) is { } decision)
            {
                _decided[entry.Aircraft.Callsign] = decision;
            }
        }
    }

    /// <summary>
    /// The answer decided ahead of the walk for a pushback entry the rule acts on; null for one it re-checks or lets go, which
    /// <see cref="Visit"/> handles when the walk reaches it.
    /// </summary>
    private PushDecision? DecideAhead(AiRuleScope scope, AircraftState aircraft)
    {
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if ((scope.Tick.LayoutFor(aircraft) is not { } layout) || PendingPushToRecheck(aircraft, layout))
        {
            return null;
        }

        return AskOf(scope, aircraft, memo, layout) is { } ask ? DecideFor(ask) : null;
    }

    /// <summary>
    /// Answers <paramref name="aircraft"/>'s request (as decided ahead of the walk, or now) or re-checks its pending AI push;
    /// true while the rule still holds it.
    /// </summary>
    private bool Visit(AiRuleScope scope, AircraftState aircraft)
    {
        if (_decided.Remove(aircraft.Callsign, out PushDecision? decided))
        {
            Act(decided);
            return true;
        }

        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (scope.Tick.LayoutFor(aircraft) is not { } layout)
        {
            return LetGo(scope, memo, aircraft);
        }

        if (PendingPushToRecheck(aircraft, layout))
        {
            Recheck(scope, aircraft, memo, layout);
            return true;
        }

        if (AskOf(scope, aircraft, memo, layout) is not { } ask)
        {
            return LetGo(scope, memo, aircraft);
        }

        Act(DecideFor(ask));
        return true;
    }

    /// <summary>The ask of an aircraft the rule acts on (<see cref="Applies"/>, its request open); null for any other.</summary>
    private Ask? AskOf(AiRuleScope scope, AircraftState aircraft, AiAircraftMemo memo, AirportGroundLayout layout)
    {
        if (!Applies(aircraft, layout, scope.Now) || (aircraft.PendingPilotRequest is not { } request))
        {
            return null;
        }

        return new Ask
        {
            Scope = scope,
            Aircraft = aircraft,
            Memo = memo,
            Layout = layout,
            Wait = WaitFor(aircraft.Callsign, request),
            Request = request,
        };
    }

    /// <summary>The answer for <paramref name="ask"/>: decided afresh when its memo can act, else silent with its last reservation kept.</summary>
    private PushDecision DecideFor(Ask ask)
    {
        if (ask.Memo.CanAct(ask.Scope.Now))
        {
            return Decide(ask);
        }

        KeepReservation(ask.Scope, ask.Memo, ask.Wait);
        return new PushDecision(ask, Standby: null, Target: null);
    }

    /// <summary>The rule no longer holds the aircraft: forgets its think time and clears the wait edge the rule wrote for it.</summary>
    private bool LetGo(AiRuleScope scope, AiAircraftMemo memo, AircraftState aircraft)
    {
        memo.ForgetObservation(Name);
        scope.Waits.Clear(Name, aircraft.Callsign);
        return false;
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
        if (RampOrAlleyHold(ask, stand, standNode, pushers) is { } held)
        {
            WithdrawPendingPush(ask, held.Logged);
            return;
        }

        if (PendingTargetStaysClear(ask, pending))
        {
            return;
        }

        PushChoice choice = ChooseTarget(ask, stand, pushers);
        if (choice.Key is not { } target)
        {
            WithdrawPendingPush(ask, $"no push target clear ({choice.Outcomes})");
            return;
        }

        IssuePush(ask, target);
    }

    private static bool PendingTargetStaysClear(Ask ask, DeferredDispatch pending)
    {
        PushWait wait = ask.Wait.Push;
        if ((pending.SourceText is not { } command) || (PushCheckFor(ask).CheckOne(ask.Aircraft.Callsign, command, wait.Unflyable) is not { } option))
        {
            return false;
        }

        wait.Remember(option);
        return option.Verdict == PushVerdict.Clear;
    }

    private static PushService PushCheckFor(Ask ask) => new(ask.Scope.Tick, ask.Wait.Replans);

    /// <summary>The hold a same-ramp pusher or an inbound alley taxier puts on the push, naming them; null when neither holds it.</summary>
    private static HoldReason? RampOrAlleyHold(Ask ask, string stand, GroundNode standNode, List<AircraftState> pushers)
    {
        List<AircraftState> sameArea = SameAreaHolders(ask, standNode, pushers);
        if (sameArea.Count > 0)
        {
            string logged = $"{string.Join(", ", sameArea.Select(holder => holder.Callsign))} pushing in the same ramp area";
            return new HoldReason(logged, PushersSaid(ask.Aircraft, sameArea), CallsignsOf(sameArea));
        }

        List<AircraftState> inbound = InboundHolders(ask, standNode, stand, AlleyNodes(ask.Layout, standNode));
        if (inbound.Count > 0)
        {
            string logged = $"{string.Join(", ", inbound.Select(holder => holder.Callsign))} taxiing into the same alley";
            return new HoldReason(logged, InboundSaid(ask.Aircraft, inbound), CallsignsOf(inbound));
        }

        return null;
    }

    private static HashSet<string> CallsignsOf(IEnumerable<AircraftState> aircraft) =>
        aircraft.Select(other => other.Callsign).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Reserves the asking aircraft's ramp area and stand alley for the rest of the tick's queue walk, and keeps the reservation
    /// on its wait for the passes on which the memo cannot act. The reservation keeps only a copy of the push's direct waits
    /// (<paramref name="waitsOn"/>); each hold it decides reads what they reach from the wait graph and the snapshot as they stand
    /// then (<see cref="GroundReservation.CanHold"/>).
    /// </summary>
    private static void Reserve(Ask ask, string stand, GroundNode standNode, IEnumerable<string> waitsOn)
    {
        var reservation = new GroundReservation
        {
            Holder = ask.Aircraft,
            Stand = stand,
            StandNode = standNode,
            Layout = ask.Layout,
            Alley = AlleyNodes(ask.Layout, standNode),
            WaitsOn = new HashSet<string>(waitsOn, StringComparer.Ordinal),
        };
        ask.Wait.Reserved = reservation;
        ask.Scope.Reservations.Reserve(reservation);
    }

    /// <summary>
    /// What a push held for its ramp area or alley waits on directly: the holders, and the target blockers its last target pass
    /// found, which it waits on again once the ramp is free.
    /// </summary>
    private static IEnumerable<string> RampHoldWaits(Ask ask, HoldReason held) => held.WaitsOn.Concat(ask.Wait.Push.Blockers);

    /// <summary>
    /// On a pass the memo cannot act on (a standby in flight, a backoff), the reservation of the last pass stands, its holds
    /// still decided on the waits as they stand at each (the wait graph and the snapshot's yields); an aircraft AI Ground has
    /// given up on reserves nothing.
    /// </summary>
    private static void KeepReservation(AiRuleScope scope, AiAircraftMemo memo, PushbackWait wait)
    {
        if (!memo.GaveUp && (wait.Reserved is { } kept))
        {
            scope.Reservations.Reserve(kept);
        }
    }

    /// <summary>
    /// The reservation of a pushback entry decided earlier this tick whose stand is in this stand's ramp area and which can hold
    /// the asking aircraft; null when none does.
    /// </summary>
    private static GroundReservation? RampReservedBy(Ask ask, GroundNode standNode)
    {
        foreach (GroundReservation held in ask.Scope.Reservations.Held)
        {
            if (
                ReferenceEquals(held.Layout, ask.Layout)
                && held.CanHold(ask.Aircraft, ask.Scope.Waits, ask.Scope.Tick.Snapshot)
                && StandsInOneRampArea(ask.Layout, standNode, held.StandNode)
            )
            {
                return held;
            }
        }

        return null;
    }

    private void IssuePush(Ask ask, string command)
    {
        var intent = new AiIntent(Name, $"pushback requested; {command}");
        if (ask.Scope.TryAnswer(ask.Aircraft, ask.Memo, command, intent, ask.Request))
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
    /// The aircraft the rule acts on: on the ground, still parked on a push-back stand, its open pushback request heard by
    /// <paramref name="nowSeconds"/>, and no push already under way.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is on, or null when its airport has none.</param>
    /// <param name="nowSeconds">The tick's time.</param>
    /// <returns>Whether the rule answers its pushback request.</returns>
    public static bool Applies(AircraftState aircraft, AirportGroundLayout? layout, double nowSeconds) =>
        aircraft.IsOnGround
        && (aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Pushback } request)
        && request.IsHeardBy(nowSeconds)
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

    /// <summary>
    /// Decides to push the aircraft when its ramp area is free and a target is clear, and to answer standby otherwise; a held
    /// push's wait edge and reservation are made here, and nothing is said until <see cref="Act"/>.
    /// </summary>
    private PushDecision Decide(Ask ask)
    {
        ask.Wait.Reserved = null;
        ask.Scope.Waits.Clear(Name, ask.Aircraft.Callsign);
        if (AskedStand(ask) is not { Name: { } stand } standNode)
        {
            return new PushDecision(ask, Standby: null, Target: null);
        }

        List<AircraftState> pushers = [.. ask.Scope.Tick.Snapshot.Where(other => IsPusherHere(ask, other))];
        if (RampOrAlleyHold(ask, stand, standNode, pushers) is { } held)
        {
            Reserve(ask, stand, standNode, RampHoldWaits(ask, held));
            return HoldOn(ask, new HeldStandby(stand, held, Hopeless: false));
        }

        if (RampReservedBy(ask, standNode) is { } reserved)
        {
            return HoldOn(ask, new HeldStandby(stand, ReservedReason(ask.Aircraft, reserved), Hopeless: false));
        }

        if (BehindAThinkingAsker(ask, standNode))
        {
            return new PushDecision(ask, Standby: null, Target: null);
        }

        PushChoice choice = ChooseTarget(ask, stand, pushers);
        if (choice.Key is { } target)
        {
            return new PushDecision(ask, Standby: null, target);
        }

        if (!choice.Hopeless)
        {
            Reserve(ask, stand, standNode, ask.Wait.Push.Blockers);
        }

        var noTarget = new HoldReason($"no push target clear ({choice.Outcomes})", Said: null, ask.Wait.Push.Blockers);
        return HoldOn(ask, new HeldStandby(stand, noTarget, choice.Hopeless));
    }

    /// <summary>The asking aircraft's stand node, or null when it has no parking spot or the layout has no such stand.</summary>
    private static GroundNode? AskedStand(Ask ask) => (ask.Aircraft.Ground.ParkingSpot is { } spot) ? ask.Layout.FindParkingByName(spot) : null;

    /// <summary>Records the held push's wait on what holds it, as the rule's edge, and decides its standby.</summary>
    private PushDecision HoldOn(Ask ask, HeldStandby standby)
    {
        ask.Scope.Waits.Set(Name, ask.Aircraft.Callsign, standby.Reason.WaitsOn);
        return new PushDecision(ask, standby, Target: null);
    }

    /// <summary>Says what <paramref name="decision"/> decided: its standby, or its push; nothing for a silent wait.</summary>
    private void Act(PushDecision decision)
    {
        if (decision.Standby is { } standby)
        {
            Standby(decision.Ask, standby.Stand, standby.Reason, standby.Hopeless);
        }
        else if (decision.Target is { } target)
        {
            IssuePush(decision.Ask, target);
        }
    }

    private static HoldReason ReservedReason(AircraftState asker, GroundReservation reserved) =>
        new(
            $"behind {reserved.Holder.Callsign} at {reserved.Stand} for push (it holds the ramp area)",
            BehindForPushSaid(asker, reserved.Holder, reserved.Stand),
            CallsignsOf([reserved.Holder])
        );

    /// <summary>
    /// What is said after <c>STBY</c> to a push held for <paramref name="holder"/>, which waits to push off
    /// <paramref name="stand"/> ahead of it and reserves its ramp area: "behind company B737 at parking RON9 for push".
    /// </summary>
    internal static SaidReason BehindForPushSaid(AircraftState asker, AircraftState holder, string stand)
    {
        TrafficSaid traffic = Traffic(asker, holder);
        return SaidReason.Of(
            $"behind {traffic.Coded} at {CodedStand(stand)} for push",
            new BehindForPush(traffic.Named, PilotResponder.StandNamed(stand))
        );
    }

    /// <summary>
    /// What is said after <c>STBY</c> to a taxi request held for <paramref name="holder"/>, which waits to push off
    /// <paramref name="stand"/> ahead of it and reserves its alley: "company B737 pushing off parking RON9 ahead of you".
    /// </summary>
    internal static SaidReason PushingAheadSaid(AircraftState asker, AircraftState holder, string stand)
    {
        TrafficSaid traffic = Traffic(asker, holder);
        return SaidReason.Of(
            $"{traffic.Coded} pushing off {CodedStand(stand)} ahead of you",
            new PushingAhead(traffic.Named, PilotResponder.StandNamed(stand))
        );
    }

    /// <summary>
    /// Whether the push waits silently behind an earlier asker on its ramp still inside its think time
    /// (<see cref="ThinkingAskerAhead"/>); the wait is recorded as an edge to that asker, like every other hold's.
    /// </summary>
    private bool BehindAThinkingAsker(Ask ask, GroundNode standNode)
    {
        if (ThinkingAskerAhead(ask, standNode) is not { } ahead)
        {
            return false;
        }

        ask.Scope.Waits.Set(Name, ask.Aircraft.Callsign, ahead.Callsign);
        return true;
    }

    /// <summary>
    /// The first pushback entry ahead of this one in the queue, on a stand in the same ramp area, still inside its think time
    /// (which runs from when it was heard): the push then waits silently for it, so a later asker with a shorter think time never
    /// jumps it. Null when there is none.
    /// </summary>
    private AircraftState? ThinkingAskerAhead(Ask ask, GroundNode standNode)
    {
        foreach (QueuedRequest entry in ask.Scope.GroundQueue.Entries)
        {
            if (ReferenceEquals(entry.Aircraft, ask.Aircraft))
            {
                return null;
            }

            if ((entry.Kind == QueuedRequestKind.Pushback) && StillThinking(ask.Scope, entry) && StandInRampArea(ask, standNode, entry.Aircraft))
            {
                return entry.Aircraft;
            }
        }

        return null;
    }

    private bool StillThinking(AiRuleScope scope, QueuedRequest entry) =>
        (entry.HeardAtSeconds is { } heard) && (scope.Now < heard + AiPacing.ThinkTimeSeconds(entry.Aircraft.Callsign, Name));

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

        return StandsInOneRampArea(ask.Layout, standNode, otherStand);
    }

    /// <summary>
    /// Whether two stands of <paramref name="layout"/> are in one ramp area: their lead-out lanes in one lane family, or — when
    /// either has no lead-out lane — within <see cref="RampAreaRadiusFt"/> of each other.
    /// </summary>
    private static bool StandsInOneRampArea(AirportGroundLayout layout, GroundNode standNode, GroundNode otherStand)
    {
        string? standLane = RampLaneReposition.LeadOutLane(standNode);
        string? otherLane = RampLaneReposition.LeadOutLane(otherStand);
        if ((standLane is null) || (otherLane is null))
        {
            return GeoMath.DistanceNm(standNode.Position, otherStand.Position) * GeoMath.FeetPerNm <= RampAreaRadiusFt;
        }

        return InLaneFamily(layout, standLane, otherLane);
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
    /// <paramref name="hopeless"/>, or comes once the request is <see cref="PushbackHeldAgeSeconds"/> old since it was heard, opens a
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
        var intent = new AiIntent(Name, $"pushback requested; standby: {reason.Logged}");
        if (!ask.Scope.TryStandBy(aircraft, ask.Memo, reason.Said, intent, ask.Request))
        {
            return;
        }

        double age = ask.Scope.Now - ask.Request.ControllerHeardAtSeconds;
        if (!hopeless && (age < PushbackHeldAgeSeconds))
        {
            return;
        }

        ask.Wait.Flagged = true;
        string why = hopeless ? "nothing it waits for can clear" : $"still held {age:F0} s after its call was heard";
        ask.Scope.Tick.Anomalies.Open(
            AiAnomalyKind.PushbackHeld,
            ask.Scope.Position.PositionId,
            aircraft.Callsign,
            ask.Scope.Now,
            $"pushback from stand {stand} held, {why}: {reason.Logged}"
        );
    }

    /// <summary>
    /// What is said after <c>STBY</c> for <paramref name="holders"/> pushing in the same ramp area: one names the traffic
    /// and its stand, two name both stands, three or more speak of multiple aircraft; null when there are none.
    /// </summary>
    internal static SaidReason? PushersSaid(AircraftState asker, IReadOnlyList<AircraftState> holders)
    {
        if (holders.Count == 0)
        {
            return null;
        }

        if (holders.Count >= 3)
        {
            return SaidReason.Of("multiple aircraft pushing in your area", new MultiplePushing());
        }

        if (holders.Count == 2)
        {
            return TwoPushers(holders[0], holders[1]);
        }

        AircraftState pusher = holders[0];
        TrafficSaid traffic = Traffic(asker, pusher);
        return StandOf(pusher) is { } stand
            ? SaidReason.Of($"{traffic.Coded} pushing off {CodedStand(stand)}", new TrafficPushing(traffic.Named, PilotResponder.StandNamed(stand)))
            : SaidReason.Of($"{traffic.Coded} pushing in your area", new TrafficPushing(traffic.Named, null));
    }

    private static SaidReason TwoPushers(AircraftState first, AircraftState second)
    {
        if ((StandOf(first) is not { } firstStand) || (StandOf(second) is not { } secondStand))
        {
            return SaidReason.Of("traffic pushing in your area", new TrafficPushing(OperatedTraffic.Unnamed, null));
        }

        return SaidReason.Of(
            $"traffic pushing off {CodedStands(firstStand, secondStand)}",
            new TwoPushing(PilotResponder.StandNamed(firstStand), PilotResponder.StandNamed(secondStand))
        );
    }

    /// <summary>
    /// Two stands as the command's text names them, each with the noun of its kind (<see cref="PilotResponder.StandNoun"/>): one
    /// noun for two gates ("gates S5 and S6") or two parking stands ("parking RON9 and RON10"), otherwise each stand with
    /// its own noun ("gate S5 and parking RON9", "gate S5 and CARGO1").
    /// </summary>
    private static string CodedStands(string first, string second)
    {
        string firstNoun = PilotResponder.StandNoun(first);
        string secondNoun = PilotResponder.StandNoun(second);
        if ((firstNoun.Length > 0) && string.Equals(firstNoun, secondNoun, StringComparison.Ordinal))
        {
            string shared = string.Equals(firstNoun, "gate", StringComparison.Ordinal) ? "gates" : firstNoun;
            return $"{shared} {first} and {second}";
        }

        return $"{CodedStand(first)} and {CodedStand(second)}";
    }

    /// <summary>A stand as the command's text names it: "gate S5", or its name alone when it takes no noun.</summary>
    private static string CodedStand(string stand)
    {
        string noun = PilotResponder.StandNoun(stand);
        return (noun.Length > 0) ? $"{noun} {stand}" : stand;
    }

    /// <summary>
    /// What is said after <c>STBY</c> for <paramref name="holders"/> taxiing into the alley behind the asking aircraft:
    /// one names the traffic, two or more say traffic; null when there are none.
    /// </summary>
    internal static SaidReason? InboundSaid(AircraftState asker, IReadOnlyList<AircraftState> holders)
    {
        if (holders.Count == 0)
        {
            return null;
        }

        TrafficSaid traffic = (holders.Count == 1) ? Traffic(asker, holders[0]) : TrafficSaid.Unnamed;
        return SaidReason.Of($"{traffic.Coded} taxiing into the alley behind you", new TaxiingIntoAlley(traffic.Named));
    }

    /// <summary>Other traffic as the command's text codes it, and as the words name it.</summary>
    private readonly record struct TrafficSaid(string Coded, OperatedTraffic Named)
    {
        public static TrafficSaid Unnamed { get; } = new("traffic", OperatedTraffic.Unnamed);
    }

    /// <summary>
    /// The traffic called by <paramref name="other"/> for <paramref name="asker"/>: the operator then the type, where the
    /// operator is "company" for the asking aircraft's own airline, else the other aircraft's airline code, and is left out
    /// for a non-airline callsign; "traffic" alone when the type is blank. In words the airline is its telephony, left out when it
    /// has none, and the type its model or manufacturer (<see cref="AirlinerModelNames.TypeWords"/>) with "heavy" or "super" by its wake
    /// class, else "traffic".
    /// </summary>
    private static TrafficSaid Traffic(AircraftState asker, AircraftState other)
    {
        string type = ScenarioFleetRealism.BaseType(other.AircraftType);
        if (type.Length == 0)
        {
            return TrafficSaid.Unnamed;
        }

        var model = new Traffic(TrafficName.NameFrom(AirlinerModelNames.TypeWords(type)), TrafficName.WakeOf(other.AircraftType));
        string? askerAirline = ScenarioFleetRealism.AirlineOf(asker.Callsign);
        string? otherAirline = ScenarioFleetRealism.AirlineOf(other.Callsign);
        if ((askerAirline is not null) && string.Equals(askerAirline, otherAirline, StringComparison.Ordinal))
        {
            return new TrafficSaid($"company {type}", new OperatedTraffic(new OwnCompany(), model));
        }

        if (otherAirline is null)
        {
            return new TrafficSaid(type, new OperatedTraffic(null, model));
        }

        TrafficOperator? airline =
            (TrafficName.NameFrom(TrafficName.AirlineWords(otherAirline)) is { } telephony) ? new OtherAirline(telephony) : null;
        return new TrafficSaid($"{otherAirline} {type}", new OperatedTraffic(airline, model));
    }

    /// <summary>
    /// The stand a pusher names: the spot it is parked on while it is in <see cref="AtParkingPhase"/> (a push issued but
    /// not started), else the stand its tow started at; null for a tow that started on a taxiway.
    /// </summary>
    private static string? StandOf(AircraftState pusher) =>
        (pusher.Phases?.CurrentPhase is AtParkingPhase) ? pusher.Ground.ParkingSpot
        : (pusher.Ground.TowedFromStand is null) ? null
        : pusher.Ground.PushedBackFrom;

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
    /// The lane a pusher is in: the lead-out lane of the stand its tow started at (or it is still parked on, its push issued but
    /// not started), else the nearest taxi edge's name, else null. <see cref="AircraftGroundOps.PushedBackFrom"/> outlives the
    /// taxi after that push, so it counts only while the tow itself started at a stand.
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
    /// The core's choice (<see cref="PushChoice"/>) among the stand's targets as the live check grades them now
    /// (<see cref="PushService"/>), a lane another tug is pushing onto counting as busy.
    /// </summary>
    private PushChoice ChooseTarget(Ask ask, string stand, List<AircraftState> pushers)
    {
        PushWait wait = ask.Wait.Push;
        IReadOnlyList<PushOption>? options = PushCheckFor(ask).Check(ask.Aircraft.Callsign, wait.Unflyable);
        var choice = PushChoice.Of(
            new PushQuestion
            {
                AircraftId = ask.Aircraft.Callsign,
                Options = options,
                Wait = wait,
                BusyLanes = BusyLanes(pushers),
                NeverMoves = blocker => ParkedWithNoRequest(ask.Scope, blocker) || GivenUp(ask.Scope, blocker),
                WaitOf = PushWaitOf,
            }
        );
        if ((options is not null) && (choice.Key is null))
        {
            Log.NoPushTargetOfStandAt(ask.Aircraft.Callsign, stand, ask.Layout.AirportId, choice.Outcomes);
        }

        return choice;
    }

    private PushWait? PushWaitOf(string callsign) => _waits.TryGetValue(callsign, out PushbackWait? wait) ? wait.Push : null;

    private static bool GivenUp(AiRuleScope scope, string callsign) => scope.Memos.TryGetValue(callsign, out AiAircraftMemo? memo) && memo.GaveUp;

    private static bool ParkedWithNoRequest(AiRuleScope scope, string callsign) =>
        (scope.Tick.Snapshot.FirstOrDefault(other => string.Equals(other.Callsign, callsign, StringComparison.Ordinal)) is { } parked)
        && (parked.Phases?.CurrentPhase is AtParkingPhase)
        && (parked.PendingPilotRequest is not { IsOpen: true });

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
    /// A standby's internal reason for the log, intent rationale and anomaly, the text said after <c>STBY</c> (null for a bare
    /// standby), and the callsigns of the aircraft the push waits on.
    /// </summary>
    private readonly record struct HoldReason(string Logged, SaidReason? Said, IReadOnlySet<string> WaitsOn);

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

    /// <summary>
    /// A pushback entry's answer as decided on this pass: the standby to say (with its stand, reason and whether the wait is
    /// hopeless), or the target to push to; neither for a silent wait or a memo that cannot act.
    /// </summary>
    private sealed record PushDecision(Ask Ask, HeldStandby? Standby, string? Target);

    /// <summary>A decided standby: the stand the push waits to leave, why it waits, and whether nothing it waits for can clear.</summary>
    private sealed record HeldStandby(string Stand, HoldReason Reason, bool Hopeless);

    /// <summary>
    /// What the rule keeps about one aircraft's wait for a push, for the request first made at
    /// <see cref="RequestedAtSeconds"/>: what the core keeps between passes (<see cref="PushWait"/>), the targets planned again
    /// past a parked aircraft, and whether it was flagged.
    /// </summary>
    private sealed class PushbackWait(double requestedAtSeconds)
    {
        public double RequestedAtSeconds { get; } = requestedAtSeconds;

        public PushWait Push { get; } = new();

        public PushReplanMemo Replans { get; } = new();

        public bool Flagged { get; set; }

        /// <summary>What the last pass that could act reserved for the wait, or null when it reserved nothing.</summary>
        public GroundReservation? Reserved { get; set; }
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
}
