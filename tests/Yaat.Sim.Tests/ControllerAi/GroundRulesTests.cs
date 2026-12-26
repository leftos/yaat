using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The Ground brain's decision rules, each driven by hand over a real engine: the rule sees the world through a
/// recording sink, the test dispatches what the rule issued itself.
/// </summary>
public class GroundRulesTests
{
    /// <summary>Explicit distance (nm) past a crossing point, clear of every test aircraft's own length (about 300 ft).</summary>
    private const double PastPointNm = 0.05;

    /// <summary>Explicit distance (nm) short of a crossing point the rule is still waiting on.</summary>
    private const double ShortOfPointNm = 0.1;

    private const string TwoAircraftOnFinalTemplate = """
        {
          "id": "ai-crossing",
          "name": "AI crossing at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            },
            {
              "id": "a2",
              "aircraftId": "N2FL",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": DISTANCE },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public GroundRulesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AnswerTaxiOut_IssuesTaxiAutoToTheRunwayInUse_Once()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            15
        );
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiOutRule();
        double now = engine.Scenario!.ElapsedSeconds;

        // The think time runs from the first evaluation; nothing before it.
        rule.Evaluate(probe.Scope([aircraft], now));
        Assert.Empty(probe.Sink.Issued);
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest request = Assert.Single(probe.Sink.Issued);
        // OAK's knowledge: 12 kt from 300 is the west configuration and a C172 from the north field gets a 28.
        Assert.Equal("TAXIAUTO 28R", request.Canonical);
        Assert.Equal("answer-taxi-out", request.Intent.Rule);
        Assert.Contains("SFOW", request.Intent.Rationale);
        AiAircraftMemo memo = probe.Memos[AiTestFixture.Callsign];
        Assert.Equal(GroundIntent.TaxiIssued, memo.Intent);
        Assert.Same(request, memo.InFlight);

        // In flight: no second issue. Dispatched and answered: the request closes and the rule stays quiet.
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds + 10));
        Assert.Single(probe.Sink.Issued);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, request.Canonical).Success);
        memo.Complete(success: true, now + AiPacing.ThinkMaxSeconds + 11);
        Assert.False(aircraft.PendingPilotRequest!.IsOpen);
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds + 20));
        Assert.Single(probe.Sink.Issued);
    }

    /// <summary>
    /// The Ground brain answers a ready-to-taxi call from an either stand (KOAK MTN1) with a taxi-out, never a push: the
    /// stand's departure does not steer it.
    /// </summary>
    [Fact]
    public void GroundBrain_ParkedEitherStand_AnswersWithTaxiAuto()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(
            AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"MTN1\""),
            _zoa,
            7,
            [ground]
        );
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            15
        );
        Assert.Equal(StandDeparture.Either, ParkedStandDeparture.Of(aircraft, aircraft.Ground.Layout));
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiOutRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));

        AiCommandRequest request = Assert.Single(probe.Sink.Issued);
        Assert.StartsWith("TAXIAUTO ", request.Canonical, StringComparison.Ordinal);
        Assert.Equal("answer-taxi-out", request.Intent.Rule);
    }

    /// <summary>
    /// The defect (YAAT-532): a jet parked on a push-back stand asks Ground for a push, and Ground answers with the
    /// stand's first clear planned target as a recorded <c>PUSH</c>, which satisfies the request. The crew then reports
    /// "pushed back from gate" after its setup time, and the ready-to-taxi answer follows as for any pushed aircraft.
    /// </summary>
    [Fact]
    public void GroundBrain_PushbackRequest_AnsweredWithPush_ThenTaxiAuto()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        // The stand the rule is about: a stand-data change that made S7 anything else must fail here, not silently.
        Assert.Equal(StandDeparture.PushBack, ParkedStandDeparture.Of(aircraft, engine.ResolveGroundLayout(aircraft)));

        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        // The think time runs from the first evaluation; nothing before it.
        rule.Evaluate(probe.Scope([aircraft], now));
        Assert.Empty(probe.Sink.Issued);
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest push = Assert.Single(probe.Sink.Issued);
        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        Assert.Equal("push-off-stand", push.Intent.Rule);
        Assert.StartsWith("pushback requested; PUSH ", push.Intent.Rationale, StringComparison.Ordinal);
        Assert.Equal(GroundIntent.PushIssued, probe.Memos[AiTestFixture.Callsign].Intent);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, push.Canonical).Success, push.Canonical);
        probe.Memos[AiTestFixture.Callsign].Complete(success: true, engine.Scenario!.ElapsedSeconds);
        Assert.Equal(PilotPendingRequestResponseState.Satisfied, aircraft.PendingPilotRequest!.ResponseState);

        int budget = 400 + (int)InitialCallupCall.PostPushSetupDelaySeconds(AircraftCategory.Jet);
        AircraftState pushed = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            budget
        );
        Assert.Contains("pushed back from gate", pushed.PendingPilotRequest!.LastPilotLine, StringComparison.OrdinalIgnoreCase);

        // The push rule has nothing more to do; the pushed aircraft is taxied out as any other is.
        double after = engine.Scenario!.ElapsedSeconds;
        rule.Evaluate(probe.Scope([pushed], after));
        Assert.Single(probe.Sink.Issued);
        var answer = new AnswerTaxiOutRule();
        answer.Evaluate(probe.Scope([pushed], after));
        answer.Evaluate(probe.Scope([pushed], after + AiPacing.ThinkMaxSeconds));
        AiCommandRequest taxi = probe.Sink.Issued[^1];
        Assert.StartsWith("TAXIAUTO ", taxi.Canonical, StringComparison.Ordinal);
        Assert.Equal("answer-taxi-out", taxi.Intent.Rule);
    }

    /// <summary>
    /// A stand planned before the tick (<see cref="PushPlanStore.PlanParked"/>, the server's prepare step): the rule's
    /// first answer is a PUSH read from the store, with no read that misses and so no plan made on the tick.
    /// </summary>
    [Fact]
    public void PushOffStand_StandPlannedBeforeTheTick_PushesWithoutPlanningOnTheTick()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        PushPlanStore store = engine.World.PushPlans;
        Assert.Equal(1, store.PlanParked(engine.World.GetSnapshot(), engine.ResolveGroundLayout, 2));
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);

        AiCommandRequest push = FirstAnswer(engine, ground, [aircraft]);

        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        Assert.Equal(0, store.Misses);
        Assert.True(store.Hits >= 1, $"the rule read {store.Hits} plans from the store");
    }

    /// <summary>
    /// A stand never planned before the tick: the rule's read misses, so it plans the stand on the tick and stores it,
    /// and the next read of that stand is a hit.
    /// </summary>
    [Fact]
    public void PushOffStand_StandNeverPlanned_PlansOnTheTickAndStoresIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        PushPlanStore store = engine.World.PushPlans;
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);

        AiCommandRequest push = FirstAnswer(engine, ground, [aircraft]);

        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        Assert.Equal(1, store.Misses);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        int hits = store.Hits;
        Assert.True(store.TryGet(layout, "S7", AirplaneDesignGroups.GroupForType("B738"), out PushTargetEntry? stored));
        Assert.NotNull(stored);
        Assert.Equal(hits + 1, store.Hits);
        Assert.Equal(1, store.Misses);
    }

    /// <summary>
    /// A pending AI push whose target a new neighbour blocks is re-issued to a clear target of the same stand; the old
    /// target's tow never happens.
    /// </summary>
    [Fact]
    public void PendingPush_TargetBlockedByANewNeighbour_ReissuedToAClearTarget()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        SetReactionDelay(engine, 6);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest first = Assert.Single(probe.Sink.Issued);
        Assert.Equal("PUSH B", first.Canonical);
        DispatchAi(engine, ground, probe, first);
        Assert.Single(aircraft.DeferredDispatches);

        AircraftState blocker = HeldAtTargetEnd(engine, aircraft, first.Canonical);
        rule.Evaluate(probe.Scope([aircraft, blocker], now + (2 * AiPacing.ThinkMaxSeconds)));

        Assert.Equal(2, probe.Sink.Issued.Count);
        AiCommandRequest reissued = probe.Sink.Issued[^1];
        Assert.StartsWith("PUSH ", reissued.Canonical, StringComparison.Ordinal);
        Assert.NotEqual(first.Canonical, reissued.Canonical);
        DispatchAi(engine, ground, probe, reissued);
        Assert.Equal(reissued.Canonical, Assert.Single(aircraft.DeferredDispatches).SourceText);

        AiTestFixture.Tick(engine, 8);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        PrecomputedPushTarget reissuedTarget = PushTargetOf(engine, aircraft, reissued.Canonical);
        Assert.Equal(reissuedTarget.Moves.Count, aircraft.Phases!.Phases.OfType<PushbackPhase>().Count());
    }

    /// <summary>A pending AI push whose target stays clear is left alone: the rule re-checks it and issues nothing new.</summary>
    [Fact]
    public void PendingPush_TargetStaysClear_NoReissue()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        SetReactionDelay(engine, 6);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest first = Assert.Single(probe.Sink.Issued);
        DispatchAi(engine, ground, probe, first);
        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.Equal(first.Canonical, pending.SourceText);

        rule.Evaluate(probe.Scope([aircraft], now + (2 * AiPacing.ThinkMaxSeconds)));
        rule.Evaluate(probe.Scope([aircraft], now + (3 * AiPacing.ThinkMaxSeconds)));

        Assert.Single(probe.Sink.Issued);
        Assert.Same(pending, Assert.Single(aircraft.DeferredDispatches));
    }

    /// <summary>
    /// A pending AI push whose every target is blocked is withdrawn with HOLD POSITION; the aircraft stays parked, and the
    /// rule pushes it once a target is clear again.
    /// </summary>
    [Fact]
    public void PendingPush_TargetBlocked_NoOtherClear_HoldPositionWithdrawsIt_ThenPushesOnceClear()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        SetReactionDelay(engine, 6);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        LatLon start = aircraft.Position;
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest first = Assert.Single(probe.Sink.Issued);
        DispatchAi(engine, ground, probe, first);
        Assert.Single(aircraft.DeferredDispatches);

        AircraftState blocker = ParkedOnTopOf(aircraft);
        rule.Evaluate(probe.Scope([aircraft, blocker], now + (2 * AiPacing.ThinkMaxSeconds)));

        Assert.Equal(2, probe.Sink.Issued.Count);
        AiCommandRequest hold = probe.Sink.Issued[^1];
        Assert.Equal("HP", hold.Canonical);
        Assert.Contains("no push target clear", hold.Intent.Rationale, StringComparison.Ordinal);
        DispatchAi(engine, ground, probe, hold);
        Assert.DoesNotContain(aircraft.DeferredDispatches, ActionArms.IsPendingAiPush);
        Assert.Equal(PilotPendingRequestResponseState.Standby, aircraft.PendingPilotRequest!.ResponseState);

        rule.Evaluate(probe.Scope([aircraft, blocker], now + (3 * AiPacing.ThinkMaxSeconds)));
        Assert.Equal(2, probe.Sink.Issued.Count);

        rule.Evaluate(probe.Scope([aircraft], now + (4 * AiPacing.ThinkMaxSeconds)));
        Assert.Equal(3, probe.Sink.Issued.Count);
        AiCommandRequest reissued = probe.Sink.Issued[^1];
        Assert.StartsWith("PUSH ", reissued.Canonical, StringComparison.Ordinal);
        DispatchAi(engine, ground, probe, reissued);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => GeoMath.DistanceNm(start, ac.Position) * GeoMath.FeetPerNm > 1.0, 120);
    }

    /// <summary>
    /// A withdrawn push's aircraft is no longer a pusher: a neighbour asking in the same ramp area later is not held for it as
    /// pushing traffic. Its request is open again and held (no target clear), so it reserves its ramp area: the neighbour stands
    /// by for it as traffic waiting to push.
    /// </summary>
    [Fact]
    public void PendingPush_Withdrawn_NeighbourAskingInTheSameRampArea_IsHeldForItsWaitNotAsAPusher()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        engine.Scenario!.SoloParkingInitialCallupRatePercent = 200;
        SetReactionDelay(engine, 6);
        AircraftState first = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([first], now));
        rule.Evaluate(probe.Scope([first], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest firstPush = Assert.Single(probe.Sink.Issued);
        Assert.StartsWith("PUSH ", firstPush.Canonical, StringComparison.Ordinal);
        DispatchAi(engine, ground, probe, firstPush);
        Assert.Contains(first.DeferredDispatches, ActionArms.IsPendingAiPush);

        AircraftState blocker = HoldingOnTopOf(engine, first);
        rule.Evaluate(probe.Scope([first, blocker], now + (2 * AiPacing.ThinkMaxSeconds)));
        AiCommandRequest hold = probe.Sink.Issued[^1];
        Assert.Equal("HP", hold.Canonical);
        Assert.Equal(GroundIntent.None, probe.Memos[AiTestFixture.Callsign].Intent);
        DispatchAi(engine, ground, probe, hold);
        Assert.DoesNotContain(first.DeferredDispatches, ActionArms.IsPendingAiPush);

        AircraftState second = PushbackRequested(engine, SecondCallsign, 15);
        Assert.Equal(StandDeparture.PushBack, ParkedStandDeparture.Of(second, engine.ResolveGroundLayout(second)));
        double after = now + (2 * AiPacing.ThinkMaxSeconds);
        rule.Evaluate(probe.Scope([first, second, blocker], after));
        rule.Evaluate(probe.Scope([first, second, blocker], after + AiPacing.ThinkMaxSeconds));

        AiCommandRequest secondAnswer = probe.Sink.Issued[^1];
        Assert.Equal(SecondCallsign, secondAnswer.Callsign);
        Assert.Equal("STBY behind B738 at parking RON9 for push", secondAnswer.Canonical);
        Assert.DoesNotContain(
            probe.Sink.Issued,
            issued => IsStandby(issued.Canonical) && issued.Intent.Rationale.Contains("pushing in the same ramp area", StringComparison.Ordinal)
        );
    }

    /// <summary>A pending AI push is not re-checked while the aircraft's open request is not a pushback request.</summary>
    [Fact]
    public void PendingPush_NonPushbackRequest_NoRecheck()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        SetReactionDelay(engine, 6);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest first = Assert.Single(probe.Sink.Issued);
        DispatchAi(engine, ground, probe, first);
        Assert.Single(aircraft.DeferredDispatches);

        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Taxi,
            engine.Scenario.ElapsedSeconds,
            new PilotSpeechText("Oakland Ground, N152SP, ready to taxi.", "Oakland Ground, N-one-five-two-S-P, ready to taxi."),
            PilotRequestContext.Facility("Oakland Ground")
        );
        Assert.Equal(PilotPendingRequestKind.Taxi, aircraft.PendingPilotRequest!.Kind);

        AircraftState blocker = ParkedOnTopOf(aircraft);
        rule.Evaluate(probe.Scope([aircraft, blocker], now + (2 * AiPacing.ThinkMaxSeconds)));

        Assert.Single(probe.Sink.Issued);
        Assert.Single(aircraft.DeferredDispatches);
    }

    /// <summary>
    /// An RPO's typed HP leaves an open pushback request as before this change (IsStandby answers only STBY): a pushback
    /// request's ResolveResponse has no arm for HP, so the request stays None with its follow-up time unchanged.
    /// </summary>
    [Fact]
    public void RpoHoldPosition_OpenPushbackRequest_LeftAsBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        PilotPendingRequest request = aircraft.PendingPilotRequest!;
        Assert.Equal(PilotPendingRequestResponseState.None, request.ResponseState);
        double followUpDue = request.NextFollowUpDueSeconds;

        CommandResult hold = engine.SendCommand(AiTestFixture.Callsign, "HP");

        Assert.True(hold.Success, hold.Message);
        Assert.Equal(PilotPendingRequestResponseState.None, request.ResponseState);
        Assert.Equal(followUpDue, request.NextFollowUpDueSeconds);
    }

    /// <summary>An RPO-issued push inside its reaction delay is not the rule's to re-check: it leaves it alone.</summary>
    [Fact]
    public void PendingRpoPush_BrainDoesNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        SetReactionDelay(engine, 6);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "PUSH B").Success);
        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(pending.IsReactionDelay);
        Assert.False(pending.IsScenarioScripted);

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + (2 * AiPacing.ThinkMaxSeconds)));

        Assert.Empty(probe.Sink.Issued);
        Assert.Same(pending, Assert.Single(aircraft.DeferredDispatches));
    }

    /// <summary>A piston is out of the rule's scope: a C172 on the same push-back stand asks to taxi and is never pushed.</summary>
    [Fact]
    public void GroundBrain_ParkedPushBackStand_PistonIsNotPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(ParkedAt("S7", "C172", "100"), _zoa, 7, [ground]);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.PendingPilotRequest is { IsOpen: true }, 15);
        Assert.Equal(StandDeparture.PushBack, ParkedStandDeparture.Of(aircraft, engine.ResolveGroundLayout(aircraft)));
        Assert.Equal(PilotPendingRequestKind.Taxi, aircraft.PendingPilotRequest!.Kind);
        AssertRuleIssuesNothing(engine, ground, aircraft);
    }

    /// <summary>A taxi-out stand keeps today's direct taxi-out: the crew asks to taxi and Ground never pushes it.</summary>
    [Fact]
    public void GroundBrain_ParkedTaxiOutStand_JetIsNotPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("SIG4"), _zoa, 7, [ground]);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.PendingPilotRequest is { IsOpen: true }, 15);
        Assert.Equal(StandDeparture.TaxiOut, ParkedStandDeparture.Of(aircraft, engine.ResolveGroundLayout(aircraft)));
        Assert.Equal(PilotPendingRequestKind.Taxi, aircraft.PendingPilotRequest!.Kind);
        AssertRuleIssuesNothing(engine, ground, aircraft);
    }

    /// <summary>
    /// Every target of the stand blocked by a parked neighbour the aircraft already touches: Ground answers standby once,
    /// pushes nothing and taxis nothing; the aircraft waits at the stand until the neighbour leaves, when the same rule
    /// pushes it.
    /// </summary>
    [Fact]
    public void GroundBrain_PushbackRequest_EveryTargetBlocked_StandbyThenPushes()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("S7"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState blocker = ParkedOnTopOf(aircraft);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        for (double t = 0; t <= 60; t += 5)
        {
            rule.Evaluate(probe.Scope([aircraft, blocker], now + AiPacing.ThinkMaxSeconds + t));
            DispatchStandby(engine, probe);
        }

        AiCommandRequest standby = Assert.Single(probe.Sink.Issued);
        Assert.Equal("STBY", standby.Canonical);
        Assert.Equal("push-off-stand", standby.Intent.Rule);
        Assert.Contains("blocked", standby.Intent.Rationale, StringComparison.Ordinal);
        Assert.Equal(PilotPendingRequestResponseState.Standby, aircraft.PendingPilotRequest!.ResponseState);

        // The neighbour leaves: the first clear target of the same stand is pushed on the next evaluation.
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds + 65));

        Assert.Equal(2, probe.Sink.Issued.Count);
        AiCommandRequest push = probe.Sink.Issued[^1];
        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        Assert.Equal("push-off-stand", push.Intent.Rule);
        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("TAXI", StringComparison.Ordinal));
    }

    /// <summary>
    /// An A333 on OAK 7 asking for a push, the A320 on 9 leaving it no way out onto S: the rule plans each blocked target
    /// past the A320 once for as long as nothing moves, and once more when the A320 has.
    /// </summary>
    [Fact]
    public void PushOffStand_UnchangedWait_PlansPastTheParkedAircraftOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(ParkedAt("7", "A333", "430"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState blocker = ParkedOnTopOf(aircraft);
        GroundNode stand9 = engine.ResolveGroundLayout(aircraft)!.FindParkingByName("9")!;
        blocker.AircraftType = "A320";
        blocker.Position = stand9.Position;
        blocker.TrueHeading = stand9.TrueHeading!.Value;
        blocker.Ground.ParkingSpot = "9";
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft, blocker], now));
        rule.Evaluate(probe.Scope([aircraft, blocker], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest standby = Assert.Single(probe.Sink.Issued);
        Assert.Equal("STBY", standby.Canonical);
        Assert.Contains("PUSH S blocked by N9BLK", standby.Intent.Rationale, StringComparison.Ordinal);
        int blockedTargets = standby.Intent.Rationale.Split("blocked by N9BLK").Length - 1;
        Assert.Equal(blockedTargets, rule.ReplansMadeFor(AiTestFixture.Callsign));
        DispatchStandby(engine, probe);

        for (double t = 1; t <= 10; t += 1)
        {
            rule.Evaluate(probe.Scope([aircraft, blocker], now + AiPacing.ThinkMaxSeconds + t));
            DispatchStandby(engine, probe);
            Assert.Equal(blockedTargets, rule.ReplansMadeFor(AiTestFixture.Callsign));
        }

        blocker.Position = GeoMath.ProjectPoint(blocker.Position, blocker.TrueHeading, 1.0 / GeoMath.FeetPerNm);
        rule.Evaluate(probe.Scope([aircraft, blocker], now + AiPacing.ThinkMaxSeconds + 11));

        Assert.Equal(2 * blockedTargets, rule.ReplansMadeFor(AiTestFixture.Callsign));
    }

    /// <summary>
    /// Two jets asking for a push off neighbouring stands of one ramp: the first is pushed, the second is told to stand by
    /// and is pushed only once the first's tow has ended.
    /// </summary>
    [Fact]
    public void GroundBrain_SecondPushbackRequestInTheSameRamp_StandbyUntilTheFirstPushEnds()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState first = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState second = PushbackRequested(engine, SecondCallsign, 180);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([first, second], now));
        rule.Evaluate(probe.Scope([first, second], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest push = Assert.Single(probe.Sink.Issued);
        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);

        // Issued but not yet started: the second already waits for it.
        rule.Evaluate(probe.Scope([first, second], now + AiPacing.ThinkMaxSeconds + 1));
        rule.Evaluate(probe.Scope([first, second], now + (2 * AiPacing.ThinkMaxSeconds) + 1));
        AiCommandRequest standby = probe.Sink.Issued[^1];
        Assert.Equal(SecondCallsign, standby.Callsign);
        Assert.Equal("STBY B738 pushing off parking RON9", standby.Canonical);
        Assert.Contains(AiTestFixture.Callsign, standby.Intent.Rationale, StringComparison.Ordinal);
        DispatchStandby(engine, probe);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, push.Canonical).Success, push.Canonical);
        probe.Memos[AiTestFixture.Callsign].Complete(success: true, engine.Scenario!.ElapsedSeconds);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is PushbackPhase, 30);

        // Every pass while the first is under tow: no push for the second, only a standby again if its crew asks again.
        int issuedBefore = probe.Sink.Issued.Count;
        for (int elapsed = 0; (first.Phases?.CurrentPhase is PushbackPhase) && (elapsed < 600); elapsed++)
        {
            rule.Evaluate(probe.Scope([first, second], engine.Scenario!.ElapsedSeconds + (2 * AiPacing.ThinkMaxSeconds)));
            Assert.All(probe.Sink.Issued.Skip(issuedBefore), issued => Assert.Equal("STBY B738 pushing off parking RON9", issued.Canonical));
            DispatchStandby(engine, probe);
            AiTestFixture.Tick(engine, 1);
        }

        Assert.False(
            first.Phases!.CurrentPhase is PushbackPhase,
            $"{first.Callsign} still under tow: yielding to {first.Ground.AutoYieldTarget ?? "nobody"}, "
                + $"limit {first.Ground.SpeedLimit}, gs {first.GroundSpeed:F1}"
        );
        double end = engine.Scenario!.ElapsedSeconds + (2 * AiPacing.ThinkMaxSeconds);
        rule.Evaluate(probe.Scope([first, second], end));
        AiCommandRequest secondPush = probe.Sink.Issued[^1];
        Assert.Equal(SecondCallsign, secondPush.Callsign);
        Assert.StartsWith("PUSH ", secondPush.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two jets each parked across the other, each asking for a push: every target of each is blocked by the other, which
    /// is itself parked and waiting on it, so the wait can never end. The standby that finds it opens a
    /// <see cref="AiAnomalyKind.PushbackHeld"/> anomaly naming the stand and the outcomes, at the first standby.
    /// </summary>
    [Fact]
    public void PushOffStand_BlockersParkedAndWaitingOnIt_FlagsTheFirstStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("25", "26"), _zoa, 7, [ground]);
        AircraftState first = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState second = PushbackRequested(engine, SecondCallsign, 180);
        second.Position = first.Position;
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;

        int standbys = 0;
        for (double t = 0; (t <= 60) && (standbys == 0); t += 1)
        {
            rule.Evaluate(probe.Scope([first, second], now + t));
            standbys = probe.Sink.Issued.Count(issued => (issued.Callsign == AiTestFixture.Callsign) && IsStandby(issued.Canonical));
            if (standbys == 0)
            {
                Assert.False(Flagged(engine, ground, AiTestFixture.Callsign), "flagged before any standby");
            }

            DispatchStandby(engine, probe);
        }

        Assert.Equal(1, standbys);
        Assert.True(Flagged(engine, ground, AiTestFixture.Callsign), "the first standby did not flag the wait");
        AiAnomalyEvent opened = engine
            .Scenario.AiAnomalies.Drain()
            .First(e => (e.Kind == AiAnomalyKind.PushbackHeld) && (e.SubjectKey == AiTestFixture.Callsign));
        Assert.Contains("stand 25", opened.Detail, StringComparison.Ordinal);
        Assert.Contains($"blocked by {SecondCallsign}", opened.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("PUSH", StringComparison.Ordinal));
    }

    /// <summary>
    /// A jet held by a real pusher in its ramp area — a tug that never finishes here — is told to stand by at every asking;
    /// the wait is flagged at the first standby once it is <see cref="PushOffStandRule.PushbackHeldAgeSeconds"/> old, and not before.
    /// </summary>
    [Fact]
    public void PushOffStand_HeldByARealPusher_FlagsOnceTheWaitPassesItsAge()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("25"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState pusher = Pusher(layout, "OAK", StandPosition(layout, "26"), pushedBackFrom: "26");
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double firstAsk = aircraft.PendingPilotRequest!.FirstRequestedAtSeconds;

        int standbys = 0;
        bool flagged = false;
        for (int second = 0; (second < 900) && !flagged; second++)
        {
            rule.Evaluate(probe.Scope([aircraft, pusher], engine.Scenario!.ElapsedSeconds));
            int now = probe.Sink.Issued.Count(issued => IsStandby(issued.Canonical));
            if (now > standbys)
            {
                standbys = now;
                double age = engine.Scenario!.ElapsedSeconds - firstAsk;
                flagged = Flagged(engine, ground, AiTestFixture.Callsign);
                Assert.True(flagged == (age >= PushOffStandRule.PushbackHeldAgeSeconds), $"standby {standbys} at age {age:F0} s: flagged={flagged}");
            }

            DispatchStandby(engine, probe);
            AiTestFixture.Tick(engine, 1);
        }

        Assert.True(flagged, $"not flagged within 900 s, after {standbys} standbys");
        int before = (int)(PushOffStandRule.PushbackHeldAgeSeconds / PilotRequestTracker.StandbyFollowUpDelaySeconds);
        Assert.True(standbys > before, $"flagged at standby {standbys}, expected at least {before} standbys before the flag");
        Assert.All(probe.Sink.Issued, issued => Assert.Equal("STBY B738 pushing off gate 26", issued.Canonical));
        Assert.Contains("same ramp area", probe.Sink.Issued[^1].Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two pushers in the asking jet's ramp area hold the push with the standby that names both stands with "and"; that
    /// exact canonical text dispatches and the request goes to standby.
    /// </summary>
    [Fact]
    public void PushOffStand_TwoPushersInTheSameRamp_IssuesReasonWithAndThatDispatchesToStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(AskingStand), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState first = Pusher(layout, "OAK", StandPosition(layout, "RON9"), pushedBackFrom: "RON9");
        AircraftState second = Pusher(layout, "OAK", StandPosition(layout, "RON10"), pushedBackFrom: "RON10");
        second.Callsign = "N9PSH";

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, first, second]);

        Assert.Equal("STBY traffic pushing off parking RON9 and RON10", issued.Canonical);
        CommandResult result = engine.SendCommand(aircraft.Callsign, issued.Canonical);
        Assert.True(result.Success, result.Message);
        Assert.Equal(PilotPendingRequestResponseState.Standby, aircraft.PendingPilotRequest!.ResponseState);
    }

    /// <summary>
    /// A jet on stand 25 whose push targets all run into a B738 holding after its push behind the stand: a push the simulation
    /// would make wait on the stand for it is graded blocked by it, so AI Ground stands by at every asking and issues no PUSH,
    /// flagging the wait once it is <see cref="PushOffStandRule.PushbackHeldAgeSeconds"/> old.
    /// </summary>
    [Fact]
    public void PushOffStand_BlockerHoldingAfterItsPush_StaysOnStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("25"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState held = HeldBehind(layout, "25", HeldBehindFt);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double firstAsk = aircraft.PendingPilotRequest!.FirstRequestedAtSeconds;

        double? ageAtFlag = null;
        double ageAtLastUnflagged = 0;
        int standbys = 0;
        for (int second = 0; (second < 900) && (ageAtFlag is null); second++)
        {
            rule.Evaluate(probe.Scope([aircraft, held], engine.Scenario!.ElapsedSeconds));
            int issuedStandbys = probe.Sink.Issued.Count(issued => IsStandby(issued.Canonical));
            double age = engine.Scenario!.ElapsedSeconds - firstAsk;
            if (Flagged(engine, ground, AiTestFixture.Callsign))
            {
                ageAtFlag = age;
            }
            else if (issuedStandbys > standbys)
            {
                ageAtLastUnflagged = age;
            }

            standbys = issuedStandbys;

            DispatchStandby(engine, probe);
            AiTestFixture.Tick(engine, 1);
        }

        Assert.All(probe.Sink.Issued, issued => Assert.Equal("STBY", issued.Canonical));
        Assert.True(ageAtFlag is not null, "the wait was not flagged within 900 s");
        Assert.True(ageAtFlag >= PushOffStandRule.PushbackHeldAgeSeconds, $"flagged at age {ageAtFlag:F0} s");
        Assert.True(
            ageAtLastUnflagged < PushOffStandRule.PushbackHeldAgeSeconds,
            $"the standby at age {ageAtLastUnflagged:F0} s did not flag the wait"
        );
        string rationale = probe.Sink.Issued[^1].Intent.Rationale;
        string details = string.Join(
            " | ",
            engine.Scenario!.AiAnomalies.Drain().Where(e => e.Kind == AiAnomalyKind.PushbackHeld).Select(e => e.Detail)
        );
        Assert.True(
            rationale.Contains(held.Callsign, StringComparison.Ordinal) || details.Contains(held.Callsign, StringComparison.Ordinal),
            $"neither the last standby ({rationale}) nor the flagged wait ({details}) names {held.Callsign}"
        );
    }

    /// <summary>
    /// A tug pushing at another airport, off a stand that has the name of one in this stand's ramp area, does not hold the
    /// push: only pushers on this aircraft's ground layout count.
    /// </summary>
    [Fact]
    public void PushOffStand_PusherAtAnotherAirport_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("25"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState elsewhere = Pusher(layout, "SFO", new LatLon(37.6189, -122.3750), pushedBackFrom: "26");
        Assert.NotSame(layout, engine.ResolveGroundLayout(elsewhere));

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, elsewhere]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// A snapshot restore resets the brain while the request stands by: the restored aircraft gets no second standby (the
    /// crew has not asked again) and no anomaly, though the push is still held.
    /// </summary>
    [Fact]
    public void PushOffStand_RestoredWithTheBrainResetDuringStandby_NoSecondStandbyAndNoAnomaly()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("25"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState pusher = Pusher(layout, "OAK", StandPosition(layout, "26"), pushedBackFrom: "26");
        var probe = new RuleProbe(engine, ground);
        Assert.Equal("STBY B738 pushing off gate 26", FirstAnswer(probe, new PushOffStandRule(), engine, [aircraft, pusher]).Canonical);
        DispatchStandby(engine, probe);
        Assert.Equal(PilotPendingRequestResponseState.Standby, aircraft.PendingPilotRequest!.ResponseState);

        var restored = AircraftState.FromSnapshot(aircraft.ToSnapshot(), layout);
        var reset = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;
        for (double t = 0; t <= 60; t += 5)
        {
            rule.Evaluate(reset.Scope([restored, pusher], now + AiPacing.ThinkMaxSeconds + t));
        }

        Assert.Empty(reset.Sink.Issued);
        Assert.False(Flagged(engine, ground, AiTestFixture.Callsign));
    }

    /// <summary>
    /// YAAT-1536: the tow off RON9 is stopped for the jet parked on RON10, which asks for a push. The tow waits on the jet,
    /// so the jet is not held for it: it is pushed to a clear target instead of told to stand by for the same ramp area.
    /// </summary>
    [Fact]
    public void PushOffStand_PusherStoppedForTheAskingJet_DoesNotHoldItAndPushes()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("RON10"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState pusher = TowOffRon9(engine, aircraft, yieldingTo: AiTestFixture.Callsign);

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
        Assert.DoesNotContain("same ramp area", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// The tow off RON9 stopped for the asking jet, and every target of the jet blocked: the jet stands by for the blocked
    /// targets, not for the same ramp area.
    /// </summary>
    [Fact]
    public void PushOffStand_PusherStoppedForTheAskingJetAndNoTargetClear_StandsByForTheTargets()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("RON10"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState pusher = TowOffRon9(engine, aircraft, yieldingTo: AiTestFixture.Callsign);

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher, ParkedOnTopOf(aircraft)]);

        Assert.Equal("STBY", issued.Canonical);
        Assert.Contains("no push target clear", issued.Intent.Rationale, StringComparison.Ordinal);
        Assert.DoesNotContain("same ramp area", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>A tow off RON9 still moving holds the RON10 jet's push: standby for the same ramp area.</summary>
    [Fact]
    public void PushOffStand_PusherMovingInTheSameRamp_StandsByForTheRampArea()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("RON10"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState pusher = TowOffRon9(engine, aircraft, yieldingTo: null);

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.Equal("STBY B738 pushing off parking RON9", issued.Canonical);
        Assert.Contains("same ramp area", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// A taxier on U whose remaining route enters RON10's lead-out lane within the horizon holds the push (STBY naming it),
    /// and is no longer held as inbound traffic once parked on RON9.
    /// </summary>
    [Fact]
    public void PushOffStand_TaxierInboundToTheAlleyWithinTheHorizon_StandsByThenParkedOnRon9_NoLongerHeldAsInbound()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );
        Assert.NotNull(taxier.ActiveOrStoredTaxiRoute);

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
        Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
        // Lift the asker from the world for the taxi-in: the taxier would otherwise yield to the parked RON10 jet,
        // which the rule excludes by design.
        engine.World.RemoveAircraft(AiTestFixture.Callsign);
        AiTestFixture.TickUntil(engine, SecondCallsign, ac => ac.ActiveOrStoredTaxiRoute is null or { IsComplete: true }, 240);
        engine.World.AddAircraft(aircraft);
        AiCommandRequest parked = FirstAnswer(engine, ground, [aircraft, taxier]);
        Assert.Equal("STBY", parked.Canonical);
        Assert.Contains("no push target clear", parked.Intent.Rationale, StringComparison.Ordinal);
        Assert.Contains(SecondCallsign, parked.Intent.Rationale, StringComparison.Ordinal);
        Assert.DoesNotContain("taxiing into the same alley", parked.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>A taxier whose remaining route enters U only beyond the horizon does not hold the RON10 jet's push.</summary>
    [Fact]
    public void PushOffStand_TaxierEnteringTheAlleyBeyondTheHorizon_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground;
        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindIntersectionNode("W", "B"), "W/B intersection");
        (SimulationEngine engine, ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier whose route stays on another taxiway, never entering U, does not hold the RON10 jet's push.</summary>
    [Fact]
    public void PushOffStand_TaxierTaxiingToAnotherAlley_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindIntersectionNode("W", "B"), "W/B intersection");
        GroundNode spot = GroundNodeOf(layout.FindSpotNodeByName("4"), "spot 4");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            spot.Position,
            "TAXIAUTO $4"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier bound for the asking jet's own stand (RON10) does not hold its push.</summary>
    [Fact]
    public void PushOffStand_TaxierBoundForTheAskingStand_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON10"),
            "TAXIAUTO @RON10"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier under a hold does not hold the RON10 jet's push.</summary>
    [Fact]
    public void PushOffStand_TaxierUnderAHold_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );
        taxier.Ground.Hold = HoldDirective.HoldPosition;

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier stopped on its route with no hold still holds the RON10 jet's push.</summary>
    [Fact]
    public void PushOffStand_StoppedTaxierWithARouteAndNoHold_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );
        taxier.IndicatedAirspeed = 0;
        taxier.Ground.SpeedLimit = 0;

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
        Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>A taxier stopped for the asking jet (auto-yield target) does not hold its push.</summary>
    [Fact]
    public void PushOffStand_TaxierYieldingToTheAskingJet_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );
        taxier.Ground.AutoYieldTarget = AiTestFixture.Callsign;

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier already on the RAMP lead-in toward RON9 holds the RON10 jet's push.</summary>
    [Fact]
    public void PushOffStand_TaxierAlreadyOnTheRampLeadIn_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        (GroundNode junction, GroundNode mouth) = RonRampMouth(layout);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            Midpoint(mouth, junction),
            junction.Position,
            "TAXIAUTO @RON9"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
        Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>Through-traffic on main taxiway U bound for a runway, never entering the RON ramp, does not hold the push.</summary>
    [Fact]
    public void PushOffStand_ThroughTrafficOnUBoundForARunway_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (GroundNode junction, GroundNode _) = RonRampMouth(layout);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            junction.Position,
            "TAXIAUTO 30"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A main taxiway passing the alley mouth within 1,000 ft does not hold the push.</summary>
    [Fact]
    public void PushOffStand_MainTaxiwayPassingTheAlleyMouth_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        (GroundNode near, GroundNode _) = LongWEdge(layout);
        GroundNode wJunction = GroundNodeOf(layout.FindIntersectionNode("U", "W"), "U/W junction");
        GroundNode tangent = wJunction
            .Edges.OfType<GroundEdge>()
            .Where(edge => edge.MatchesTaxiway("W"))
            .Select(edge => edge.OtherNode(wJunction))
            .First(node => node.Id != near.Id);
        GroundEdge southW = tangent
            .Edges.OfType<GroundEdge>()
            .Where(edge => edge.MatchesTaxiway("W"))
            .OrderByDescending(edge => edge.DistanceNm)
            .First();
        GroundNode south = southW.OtherNode(tangent);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            AlongEdge(tangent, south, 150.0),
            tangent.Position,
            "TAXIAUTO $4"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// A route reaching the alley just inside the horizon holds the push; one reaching it just past the horizon does not.
    /// </summary>
    [Theory]
    [InlineData(120.0, true)]
    [InlineData(250.0, false)]
    public void PushOffStand_TaxierApproachingTheAlleyNearTheHorizon_AnswersAccordingly(double alongWEdgeFt, bool standsBy)
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        (GroundNode near, GroundNode far) = LongWEdge(layout);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            AlongEdge(near, far, alongWEdgeFt),
            near.Position,
            "TAXIAUTO @RON9"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        if (standsBy)
        {
            Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
            Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
        }
        else
        {
            Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
        }
    }

    /// <summary>A taxier from the adjacent stand taxiing out past the alley does not hold the push.</summary>
    [Fact]
    public void PushOffStand_AdjacentStandTaxiingOut_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        (GroundNode junction, GroundNode mouth) = RonRampMouth(layout);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            Midpoint(junction, mouth),
            mouth.Position,
            "TAXIAUTO 30"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A moving taxier inbound to the alley holds the push.</summary>
    [Fact]
    public void PushOffStand_MovingTaxierInbound_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            AskingStand,
            spawn.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO @RON9"
        );
        AircraftState moving = AiTestFixture.TickUntil(engine, SecondCallsign, ac => ac.GroundSpeed > 1.0, 30);
        Assert.Null(moving.Ground.AutoYieldTarget);

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, moving]);

        Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
        Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>A taxier on a sibling ramp taxilane holds the push of a stand whose lead-out lane is a ramp taxilane.</summary>
    [Fact]
    public void PushOffStand_SiblingRampTaxilaneTaxier_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        Assert.True(RampLaneReposition.IsRampTaxilane(layout, "TE"));
        Assert.True(RampLaneReposition.IsRampTaxilane(layout, "TC"));
        Assert.True(RampLaneReposition.AreSiblingLanes("TC", "TE"));
        GroundNode tcStand = ParkingOnLeadOut(layout, "TC");
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            TeStandName(layout),
            tcStand.Position,
            StandPosition(layout, "RON9"),
            "TAXIAUTO 30"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.Equal("STBY B738 taxiing into the alley behind you", issued.Canonical);
        Assert.Contains($"{SecondCallsign} taxiing into the same alley", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>A taxier going north on U from spot 1 past 136, never entering the ramp, does not hold a TE stand's push.</summary>
    [Fact]
    public void PushOffStand_ThroughTrafficOnUPast136_DoesNotHoldTheRampTaxilanePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode spawn = GroundNodeOf(layout.FindSpotNodeByName("1"), "spot 1");
        (GroundNode rampJunction, GroundNode _) = RonRampMouth(layout);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            TeStandName(layout),
            spawn.Position,
            rampJunction.Position,
            "TAXI U HS T"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>A taxier along T past 726, never entering the ramp, does not hold a TE stand's push.</summary>
    [Fact]
    public void PushOffStand_TrafficOnTPast726_DoesNotHoldTheRampTaxilanePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        GroundNode junction = TUJunction(layout);
        GroundNode tangent = junction.Edges.OfType<GroundEdge>().First(edge => edge.MatchesTaxiway("T")).OtherNode(junction);
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft, AircraftState taxier) = TaxierTaxiing(
            _zoa,
            TeStandName(layout),
            AlongEdge(junction, tangent, 10.0),
            tangent.Position,
            "TAXIAUTO 30"
        );

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, taxier]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// With no lead-out lane, a remaining route node within 600 ft of the stand holds only when reached within 1,000 ft along
    /// the route.
    /// </summary>
    [Theory]
    [InlineData(760.0, true)]
    [InlineData(900.0, false)]
    public void PushOffStand_NoLeadOutLaneFallback_ChecksRampAreaWithinTheRouteHorizon(double alongWEdgeFt, bool holds)
    {
        if (_zoa is null)
        {
            return;
        }

        AirportGroundLayout layout = OakLayout();
        (GroundNode near, GroundNode far) = LongWEdge(layout);
        GroundNode standNode = GroundNodeOf(layout.FindParkingByName(AskingStand), AskingStand);
        (_, _, _, AircraftState taxier) = TaxierTaxiing(_zoa, AskingStand, AlongEdge(near, far, alongWEdgeFt), near.Position, "TAXIAUTO @RON9");
        TaxiRoute route = taxier.ActiveOrStoredTaxiRoute ?? throw new InvalidOperationException("taxier has no route");

        Assert.Equal(holds, PushOffStandRule.RouteReachesAlley(standNode, route, taxier, alley: null));
    }

    private const string AskingStand = "RON10";

    /// <summary>
    /// The soak's defect (YAAT-4204): two jets on one OAK ramp both wait for a push behind a third aircraft's tow, and the
    /// earlier asker has the later callsign. Once the tow is gone Ground pushes the earlier asker first: first come, first
    /// served, not callsign order.
    /// </summary>
    [Fact]
    public void PushOffStand_TwoWaitingBehindAPusher_TheEarlierAskerWithTheLaterCallsignIsPushedFirst()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON10", "RON9"), _zoa, 7, [ground]);
        AircraftState later = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState earlier = PushbackRequested(engine, SecondCallsign, 180);
        Assert.True(string.CompareOrdinal(earlier.Callsign, later.Callsign) > 0, "the earlier asker must sort after the later one");
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 200);
        AskedAt(later, PilotPendingRequestKind.Pushback, now);
        AirportGroundLayout layout = engine.ResolveGroundLayout(later)!;
        LatLon between = Midpoint(layout.FindParkingByName("RON9")!, layout.FindParkingByName("RON10")!);
        AircraftState pusher = Pusher(layout, "OAK", between, pushedBackFrom: null);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();

        for (int t = 1; t <= 30; t++)
        {
            rule.Evaluate(probe.Scope([later, earlier, pusher], now + t));
            DispatchStandby(engine, probe);
        }

        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("PUSH", StringComparison.Ordinal));
        AiCommandRequest? firstPush = null;
        for (int t = 31; (t <= 60) && (firstPush is null); t++)
        {
            rule.Evaluate(probe.Scope([later, earlier], now + t));
            firstPush = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        Assert.NotNull(firstPush);
        Assert.Equal(earlier.Callsign, firstPush.Callsign);
    }

    /// <summary>
    /// Two jets on one OAK ramp ask for a push a second apart, the earlier with the longer think time. The later asker is not
    /// pushed while the earlier is still thinking: the earlier is pushed first.
    /// </summary>
    [Fact]
    public void PushOffStand_TwoAskersOnOneRampASecondApart_TheEarlierIsPushedFirstThoughItThinksLonger()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var rule = new PushOffStandRule();
        // A second callsign whose think time differs from the first's by more than the second between the asks.
        string otherCallsign = OtherAskerCallsigns.First(callsign =>
            Math.Abs(AiPacing.ThinkTimeSeconds(callsign, rule.Name) - AiPacing.ThinkTimeSeconds(AiTestFixture.Callsign, rule.Name)) > 1.5
        );
        string scenario = TwoJetsAt("RON9", "RON10").Replace(SecondCallsign, otherCallsign, StringComparison.Ordinal);
        SimulationEngine engine = AiTestFixture.Load(scenario, _zoa, 7, [ground]);
        AircraftState first = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState second = PushbackRequested(engine, otherCallsign, 180);
        double firstThink = AiPacing.ThinkTimeSeconds(first.Callsign, rule.Name);
        double secondThink = AiPacing.ThinkTimeSeconds(second.Callsign, rule.Name);
        (AircraftState slow, AircraftState quick) = firstThink > secondThink ? (first, second) : (second, first);
        Assert.True(Math.Abs(firstThink - secondThink) > 1, $"think times {firstThink:F1} s and {secondThink:F1} s are too close to tell");
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(slow, PilotPendingRequestKind.Pushback, now);
        AskedAt(quick, PilotPendingRequestKind.Pushback, now + 1);
        var probe = new RuleProbe(engine, ground);

        AiCommandRequest? firstPush = null;
        for (int t = 1; (t <= 20) && (firstPush is null); t++)
        {
            rule.Evaluate(probe.Scope([first, second], now + t));
            firstPush = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        Assert.NotNull(firstPush);
        Assert.Equal(slow.Callsign, firstPush.Callsign);
    }

    /// <summary>
    /// A jet holding after its push asks to taxi after a parked jet on another stand asked for its push: Ground answers the
    /// aircraft stopped on the movement area first.
    /// </summary>
    [Fact]
    public void GroundBrain_ReadyToTaxiAfterItsPush_IsServedBeforeAnEarlierPushbackRequestFromAParkedJet()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("S7", "25"), _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState pushed = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState parked = PushbackRequested(engine, SecondCallsign, 180);
        AiCommandRequest push = FirstAnswer(new RuleProbe(engine, ground), new PushOffStandRule(), engine, [pushed]);
        Assert.StartsWith("PUSH ", push.Canonical, StringComparison.Ordinal);
        Assert.True(engine.SendCommand(pushed.Callsign, push.Canonical).Success, push.Canonical);
        int budget = 400 + (int)InitialCallupCall.PostPushSetupDelaySeconds(AircraftCategory.Jet);
        AiTestFixture.TickUntil(
            engine,
            pushed.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            budget
        );
        Assert.IsType<HoldingAfterPushbackPhase>(pushed.Phases!.CurrentPhase);
        PilotPendingRequest pushRequest = Assert.IsType<PilotPendingRequest>(parked.PendingPilotRequest);
        Assert.True(
            pushRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Pushback },
            $"{parked.Callsign}: {pushRequest.Kind} {pushRequest.ResponseState}"
        );
        Assert.True(pushRequest.FirstRequestedAtSeconds < pushed.PendingPilotRequest!.FirstRequestedAtSeconds);

        var brain = new GroundBrain(ground);
        var sink = new RecordingAiCommandSink();
        double now = engine.Scenario!.ElapsedSeconds + AiPacing.ThinkMaxSeconds;
        brain.Tick(AiTestFixture.Context(engine, [pushed, parked], [ground], now, [], sink));
        brain.Tick(AiTestFixture.Context(engine, [pushed, parked], [ground], now + AiPacing.ThinkMaxSeconds, [], sink));

        AiCommandRequest first = Assert.IsType<AiCommandRequest>(sink.Issued.FirstOrDefault());
        Assert.Equal(pushed.Callsign, first.Callsign);
        Assert.StartsWith("TAXIAUTO ", first.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// An aircraft taxiing toward a runway crossing bar, still moving, and a parked aircraft that asked to taxi before the
    /// crossing came up: Ground clears the moving aircraft's crossing first.
    /// </summary>
    [Fact]
    public void GroundBrain_CrossingForAnAircraftMovingToItsBar_IsServedBeforeAnEarlierTaxiRequestFromAParkedAircraft()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        string scenario = AddSecondJet(
            AiTestFixture.ParkedAtOak,
            entry =>
                entry
                    .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
                    .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
                    .Replace("\"parking\": \"SIG1\"", "\"parking\": \"MTN1\"", StringComparison.Ordinal)
        );
        SimulationEngine engine = AiTestFixture.Load(scenario, _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        AircraftState parked = engine.FindAircraft(SecondCallsign)!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser)!;
        AiTestFixture.TickUntil(
            engine,
            crosser.Callsign,
            ac =>
                (TaxiRouteProgress.NextUnclearedCrossing(ac, layout) is { DistanceFt: <= RunwayCrossingRule.PreClearDistanceFt })
                && (ac.GroundSpeed > 1),
            900
        );
        Assert.IsType<AtParkingPhase>(parked.Phases!.CurrentPhase);

        var brain = new GroundBrain(ground);
        var sink = new RecordingAiCommandSink();
        double now = engine.Scenario!.ElapsedSeconds;
        // The parked aircraft asked before the crossing came up, timed so its think time ends between the two ticks below.
        AskedAt(parked, PilotPendingRequestKind.Taxi, now - AiPacing.ThinkTimeSeconds(parked.Callsign, "answer-taxi-out") + 0.5);
        brain.Tick(AiTestFixture.Context(engine, [crosser, parked], [ground], now, [], sink));
        Assert.Empty(sink.Issued);
        brain.Tick(AiTestFixture.Context(engine, [crosser, parked], [ground], now + AiPacing.ThinkMaxSeconds, [], sink));

        AiCommandRequest first = Assert.IsType<AiCommandRequest>(sink.Issued.FirstOrDefault());
        Assert.Equal(crosser.Callsign, first.Callsign);
        Assert.StartsWith("CROSS ", first.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// A departure within the hand-off distance of its runway bar, and a parked aircraft that asked to taxi earlier: Ground
    /// says the transfer to Tower first, then answers the taxi request.
    /// </summary>
    [Fact]
    public void GroundBrain_TransferDue_IsSaidBeforeAnEarlierTaxiRequestFromAParkedAircraft()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferStaging staged = DepartureDueForTransfer(_zoa, "MTN1", "C172", "100");
        AskedAt(staged.Other, PilotPendingRequestKind.Taxi, staged.Now - 100);

        List<AiCommandRequest> said = TickThreeTimes(staged, staged.Other);

        AssertTransferThen(said, staged.Other, "TAXIAUTO ");
    }

    /// <summary>The same as the taxi case, with a parked jet asking for its push.</summary>
    [Fact]
    public void GroundBrain_TransferDue_IsSaidBeforeAnEarlierPushbackRequest()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferStaging staged = DepartureDueForTransfer(_zoa, "25", "B738", "430");
        AskedAt(staged.Other, PilotPendingRequestKind.Pushback, staged.Now - 100);

        List<AiCommandRequest> said = TickThreeTimes(staged, staged.Other);

        AssertTransferThen(said, staged.Other, "PUSH ");
    }

    /// <summary>An arrival held after its runway exit asking to taxi in is answered before a due transfer.</summary>
    [Fact]
    public void GroundBrain_RunwayExitTaxiIn_IsServedBeforeATransfer()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferStaging staged = DepartureDueForTransfer(_zoa, "MTN1", "C172", "100");
        AirportGroundLayout layout = staged.Engine.ResolveGroundLayout(staged.Departure)!;
        (GroundNode near, GroundNode far) = LongWEdge(layout);
        var arrival = new AircraftState
        {
            Callsign = "N9CL",
            AircraftType = "C172",
            Position = Midpoint(near, far),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        arrival.Phases.Add(new HoldingAfterExitPhase());
        arrival.Phases.Start(CommandDispatcher.BuildMinimalContext(arrival, ActiveRunways.Empty, layout));
        TaxiInRequested(arrival, "SIG1", staged.Now - 100);

        List<AiCommandRequest> said = TickThreeTimes(staged, arrival);

        Assert.Equal(arrival.Callsign, said[0].Callsign);
        Assert.Equal("TAXIAUTO @SIG1", said[0].Canonical);
        Assert.Contains(said, c => (c.Callsign == staged.Departure.Callsign) && (c.Canonical == "CT OAK_TWR"));
    }

    /// <summary>
    /// A parked aircraft's taxi request that Ground noticed on earlier passes, its think time ending just as the departure comes
    /// within the hand-off distance: the transfer is still said first.
    /// </summary>
    [Fact]
    public void GroundBrain_TransferDue_IsSaidBeforeATaxiRequestGroundHadAlreadyNoticed()
    {
        if (_zoa is null)
        {
            return;
        }

        double dueAt = DepartureDueForTransfer(_zoa, "MTN1", "C172", "100").Now;
        TransferStaging staged = DepartureTaxiingForTransfer(_zoa, "MTN1", "C172", "100");
        AirportGroundLayout layout = staged.Engine.ResolveGroundLayout(staged.Departure)!;
        double askedAt = dueAt - AiPacing.ThinkTimeSeconds(staged.Other.Callsign, "answer-taxi-out") - 0.5;
        var brain = new GroundBrain(staged.Ground);
        var sink = new RecordingAiCommandSink();
        bool asked = false;
        double now = staged.Now;
        while ((sink.Issued.Count == 0) && (now < dueAt + AiPacing.ThinkMaxSeconds))
        {
            staged.Engine.TickOneSecond();
            now = staged.Engine.Scenario!.ElapsedSeconds;
            if (!asked && (now >= askedAt))
            {
                AskedAt(staged.Other, PilotPendingRequestKind.Taxi, askedAt);
                asked = true;
            }
            else if (!asked)
            {
                staged.Other.PendingPilotRequest = null;
            }

            brain.Tick(AiTestFixture.Context(staged.Engine, [staged.Departure, staged.Other], [staged.Ground, staged.Tower], now, [], sink));
        }

        AiCommandRequest first = Assert.IsType<AiCommandRequest>(sink.Issued.FirstOrDefault());
        Assert.Equal(staged.Departure.Callsign, first.Callsign);
        Assert.Equal("CT OAK_TWR", first.Canonical);
        Assert.True(TaxiRouteProgress.DistanceToDestinationBarFt(staged.Departure, layout) <= HandToLocalRule.HandoffDistanceFt);
    }

    /// <summary>
    /// Local signs on with the departure already inside the hand-off distance and a taxi request ready to answer: the transfer
    /// is still said first, its think time not starting over.
    /// </summary>
    [Fact]
    public void GroundBrain_TransferDueWhenLocalSignsOn_IsSaidBeforeAReadyTaxiAnswer()
    {
        if (_zoa is null)
        {
            return;
        }

        TransferStaging staged = DepartureTaxiingForTransfer(_zoa, "MTN1", "C172", "100");
        AirportGroundLayout layout = staged.Engine.ResolveGroundLayout(staged.Departure)!;
        var brain = new GroundBrain(staged.Ground);
        var sink = new RecordingAiCommandSink();
        double now = staged.Now;
        while (!(TaxiRouteProgress.DistanceToDestinationBarFt(staged.Departure, layout) <= 1000) && (now < staged.Now + 400))
        {
            staged.Engine.TickOneSecond();
            now = staged.Engine.Scenario!.ElapsedSeconds;
            staged.Other.PendingPilotRequest = null;
            brain.Tick(AiTestFixture.Context(staged.Engine, [staged.Departure, staged.Other], [staged.Ground], now, [], sink));
        }

        Assert.True(TaxiRouteProgress.DistanceToDestinationBarFt(staged.Departure, layout) <= 1000);
        Assert.Empty(sink.Issued);

        // The last tick before Local signs on: Ground notices the taxi request, so its answer is ready on the sign-on tick.
        staged.Engine.TickOneSecond();
        now = staged.Engine.Scenario!.ElapsedSeconds;
        double askedAt = now - 100;
        AskedAt(staged.Other, PilotPendingRequestKind.Taxi, askedAt);
        brain.Tick(AiTestFixture.Context(staged.Engine, [staged.Departure, staged.Other], [staged.Ground], now, [], sink));
        Assert.Empty(sink.Issued);

        staged.Engine.TickOneSecond();
        now = staged.Engine.Scenario!.ElapsedSeconds;
        AskedAt(staged.Other, PilotPendingRequestKind.Taxi, askedAt);
        brain.Tick(AiTestFixture.Context(staged.Engine, [staged.Departure, staged.Other], [staged.Ground, staged.Tower], now, [], sink));

        AiCommandRequest said = Assert.Single(sink.Issued);
        Assert.Equal(staged.Departure.Callsign, said.Callsign);
        Assert.Equal("CT OAK_TWR", said.Canonical);
    }

    private sealed record TransferStaging(
        SimulationEngine Engine,
        AiPositionConfig Ground,
        AiPositionConfig Tower,
        AircraftState Departure,
        AircraftState Other,
        double Now
    );

    /// <summary>
    /// Ground and Tower staffed: the C172 on parking 29 just given its taxi to runway 30 (no crossing on the way), and a second
    /// aircraft of <paramref name="type"/> still parked on <paramref name="stand"/>.
    /// </summary>
    private static TransferStaging DepartureTaxiingForTransfer(ArtccConfigRoot zoa, string stand, string type, string cruiseSpeed)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(zoa);
        string scenario = AddSecondJet(
            AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\""),
            entry =>
                entry
                    .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
                    .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
                    .Replace("\"C172\"", $"\"{type}\"", StringComparison.Ordinal)
                    .Replace("\"cruiseSpeed\": 100", $"\"cruiseSpeed\": {cruiseSpeed}", StringComparison.Ordinal)
                    .Replace("\"parking\": \"29\"", $"\"parking\": \"{stand}\"", StringComparison.Ordinal)
        );
        SimulationEngine engine = AiTestFixture.Load(scenario, zoa, 7, [ground, tower]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState departure = engine.FindAircraft(AiTestFixture.Callsign)!;
        AircraftState other = engine.FindAircraft(SecondCallsign)!;
        return new TransferStaging(engine, ground, tower, departure, other, engine.Scenario!.ElapsedSeconds);
    }

    /// <summary><see cref="DepartureTaxiingForTransfer"/> run on until the departure is within the hand-off distance.</summary>
    private static TransferStaging DepartureDueForTransfer(ArtccConfigRoot zoa, string stand, string type, string cruiseSpeed)
    {
        TransferStaging staged = DepartureTaxiingForTransfer(zoa, stand, type, cruiseSpeed);
        AirportGroundLayout layout = staged.Engine.ResolveGroundLayout(staged.Departure)!;
        AiTestFixture.TickUntil(
            staged.Engine,
            staged.Departure.Callsign,
            ac => TaxiRouteProgress.DistanceToDestinationBarFt(ac, layout) <= HandToLocalRule.HandoffDistanceFt,
            400
        );
        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(staged.Departure, layout));
        return staged with { Now = staged.Engine.Scenario!.ElapsedSeconds };
    }

    /// <summary>
    /// Three passes of a Ground brain over the departure and <paramref name="other"/>, a think time apart, the world not
    /// moving; returns what was said, in order.
    /// </summary>
    private static List<AiCommandRequest> TickThreeTimes(TransferStaging staged, AircraftState other)
    {
        var brain = new GroundBrain(staged.Ground);
        var sink = new RecordingAiCommandSink();
        for (int pass = 0; pass < 3; pass++)
        {
            double now = staged.Now + (pass * AiPacing.ThinkMaxSeconds);
            brain.Tick(AiTestFixture.Context(staged.Engine, [staged.Departure, other], [staged.Ground, staged.Tower], now, [], sink));
        }

        return [.. sink.Issued];
    }

    private static void AssertTransferThen(List<AiCommandRequest> said, AircraftState other, string answer)
    {
        Assert.True(said.Count >= 2, string.Join("; ", said.Select(c => $"{c.Callsign} {c.Canonical}")));
        Assert.Equal(AiTestFixture.Callsign, said[0].Callsign);
        Assert.Equal("CT OAK_TWR", said[0].Canonical);
        Assert.Equal(other.Callsign, said[1].Callsign);
        Assert.StartsWith(answer, said[1].Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two jets on one OAK ramp: the earlier asker is held (an aircraft sits on its stand, so no target is clear) and the later
    /// asker's way is clear. The earlier asker reserves its ramp area, so the later one is not pushed: it stands by, told
    /// who it waits for.
    /// </summary>
    [Fact]
    public void PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState blocker = HoldingOnTopOf(engine, earlier);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();

        for (int t = 1; t <= 30; t++)
        {
            rule.Evaluate(probe.Scope([earlier, later, blocker], now + t));
            DispatchStandby(engine, probe);
        }

        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("PUSH", StringComparison.Ordinal));
        AiCommandRequest held = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == later.Callsign);
        Assert.Equal("STBY behind B738 at parking RON9 for push", held.Canonical);
        Assert.Contains(earlier.Callsign, held.Intent.Rationale, StringComparison.Ordinal);
        Assert.Equal("STBY", Assert.Single(probe.Sink.Issued, issued => issued.Callsign == earlier.Callsign).Canonical);
    }

    /// <summary>
    /// The earlier asker of <see cref="PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt"/> after AI
    /// Ground gave up on it (its commands were rejected past the retry budget): it reserves nothing, and the later asker is pushed.
    /// </summary>
    [Fact]
    public void PushOffStand_EarlierAskerGivenUp_ReservesNothing_TheLaterAskerIsPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState blocker = HoldingOnTopOf(engine, earlier);
        var probe = new RuleProbe(engine, ground);
        var givenUp = new AiAircraftMemo();
        GiveUp(givenUp, ground, earlier.Callsign, now);
        probe.Memos[earlier.Callsign] = givenUp;
        var rule = new PushOffStandRule();

        AiCommandRequest? push = null;
        for (int t = 1; (t <= 30) && (push is null); t++)
        {
            rule.Evaluate(probe.Scope([earlier, later, blocker], now + t));
            push = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        Assert.NotNull(push);
        Assert.Equal(later.Callsign, push.Callsign);
    }

    /// <summary>
    /// The earlier asker of <see cref="PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt"/>, every
    /// target of it blocked only by a jet parked on its stand that asks to taxi in and that AI Ground has given up on: nothing
    /// will move that jet, so the wait is hopeless and reserves nothing, and the later asker is pushed.
    /// </summary>
    [Fact]
    public void PushOffStand_BlockedOnlyByAnAircraftGivenUp_ReservesNothing_TheLaterAskerIsPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState blocker = TaxiInAskerOnTopOf(engine, earlier, "N9TX1", "26", now - 20);
        var probe = new RuleProbe(engine, ground);
        var givenUp = new AiAircraftMemo();
        GiveUp(givenUp, ground, blocker.Callsign, now);
        probe.Memos[blocker.Callsign] = givenUp;
        var rule = new PushOffStandRule();

        AiCommandRequest? push = null;
        for (int t = 1; (t <= 30) && (push is null); t++)
        {
            rule.Evaluate(probe.Scope([earlier, later, blocker], now + t));
            push = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        string all = string.Join(" | ", probe.Sink.Issued.Select(issued => $"{issued.Callsign} {issued.Canonical}"));
        Assert.True(push?.Callsign == later.Callsign, all);
        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("STBY behind", StringComparison.Ordinal));
    }

    /// <summary>
    /// The earlier asker of <see cref="PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt"/> stands
    /// by and reserves its ramp area. While that standby is in flight its memo cannot act, and the reservation its last pass made
    /// still stands: the later asker, which gets its answer out only then, stands by behind it rather than being pushed. Driven
    /// through the Ground brain's full pass.
    /// </summary>
    [Fact]
    public void PushOffStand_HeldPushsStandbyInFlight_ItsReservationStillHoldsTheLaterAsker()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        // A standby settles 20 s after it is said, inside the effect deadline (reaction delay plus grace).
        const double standbySettles = 20;
        SetReactionDelay(engine, 10);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        var run = new GroundBrainRun(engine, ground, [earlier, later, HoldingOnTopOf(engine, earlier)], standbySettles);
        for (int t = 1; t <= standbySettles; t++)
        {
            run.Tick(now + t);
        }

        string all = run.Issued;
        double earlierStoodBy = FirstAt(run, said => (said.Callsign == earlier.Callsign) && IsStandby(said.Canonical));
        double laterStoodBy = FirstAt(run, said => (said.Callsign == later.Callsign) && IsStandby(said.Canonical));
        Assert.True((laterStoodBy > earlierStoodBy) && (laterStoodBy < earlierStoodBy + standbySettles), all);
        AiCommandRequest held = Assert.Single(run.Sink.Issued, issued => issued.Callsign == later.Callsign);
        Assert.Equal("STBY behind B738 at parking RON9 for push", held.Canonical);
    }

    /// <summary>
    /// The earlier asker of <see cref="PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt"/> stands
    /// by and reserves its ramp area, then AI Ground gives up on it (its commands rejected past the retry budget): the reservation
    /// its last pass made is not carried, and the later asker is pushed. Driven through the Ground brain's full pass.
    /// </summary>
    [Fact]
    public void PushOffStand_HeldPushGivenUpAfterItReserved_CarriesNoReservation_TheLaterAskerIsPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        var run = new GroundBrainRun(engine, ground, [earlier, later, HoldingOnTopOf(engine, earlier)], standbySettlesAfterSeconds: 1);
        run.Tick(now + 1);
        run.Tick(now + 2);
        AiCommandRequest stoodBy = Assert.Single(run.Sink.Issued);
        Assert.Equal((earlier.Callsign, "STBY"), (stoodBy.Callsign, stoodBy.Canonical));
        GiveUp(run.Memos[earlier.Callsign], ground, earlier.Callsign, now + 2);
        for (int t = 3; (t <= 30) && (run.Moved.Count == 0); t++)
        {
            run.Tick(now + t);
        }

        string all = run.Issued;
        Assert.True(run.Moved.SequenceEqual([later.Callsign]), all);
        Assert.DoesNotContain(run.Sink.Issued, issued => issued.Canonical.StartsWith("STBY behind", StringComparison.Ordinal));
    }

    /// <summary>
    /// A jet on RON10 asked for its push long ago (so it ranks with the taxi requests) and is held; a jet parked on stand 25
    /// then asks to taxi in to RON9, in RON10's alley. The held push reserves its alley: the taxi request gets a STAND BY
    /// naming the jet it waits for, and the taxi once the push is issued.
    /// </summary>
    [Fact]
    public void GroundQueue_AlleyReservedByAHeldPush_LaterTaxiInToTheAlleyStandsByWithAReason_ThenTaxisOnceThePushIsIssued()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt(AskingStand, "25"), _zoa, 7, [ground]);
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState taxier = engine.FindAircraft(SecondCallsign)!;
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(asker, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 100);
        var line = new PilotSpeechText("Oakland Ground, at 25, request taxi to parking RON9.", "…");
        PilotRequestTracker.RecordRequest(taxier, PilotPendingRequestKind.Taxi, now - 10, line, PilotRequestContext.TaxiIn("Oakland Ground", "RON9"));
        Assert.True(AnswerTaxiInRule.Applies(taxier));
        AircraftState blocker = HoldingOnTopOf(engine, asker);
        var probe = new RuleProbe(engine, ground);
        var push = new PushOffStandRule();
        var taxiIn = new AnswerTaxiInRule();

        for (int t = 1; t <= 30; t++)
        {
            AiRuleScope scope = probe.Scope([asker, taxier, blocker], now + t);
            Assert.Equal([asker.Callsign, taxier.Callsign], scope.GroundQueue.Entries.Select(entry => entry.Aircraft.Callsign));
            push.Evaluate(scope);
            taxiIn.Evaluate(scope);
            DispatchStandby(engine, probe);
        }

        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("TAXIAUTO", StringComparison.Ordinal));
        AiCommandRequest held = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.Equal("STBY B738 pushing off parking RON10 ahead of you", held.Canonical);
        Assert.Contains(asker.Callsign, held.Intent.Rationale, StringComparison.Ordinal);
        Assert.Equal(PilotPendingRequestResponseState.Standby, taxier.PendingPilotRequest!.ResponseState);

        int before = probe.Sink.Issued.Count;
        for (int t = 31; t <= 90; t++)
        {
            AiRuleScope scope = probe.Scope([asker, taxier], now + t);
            push.Evaluate(scope);
            taxiIn.Evaluate(scope);
            DispatchStandby(engine, probe);
        }

        List<AiCommandRequest> after = [.. probe.Sink.Issued.Skip(before)];
        Assert.True(after.Count >= 2, string.Join(" | ", after.Select(issued => $"{issued.Callsign} {issued.Canonical}")));
        Assert.Equal(asker.Callsign, after[0].Callsign);
        Assert.StartsWith("PUSH ", after[0].Canonical, StringComparison.Ordinal);
        Assert.Equal((taxier.Callsign, "TAXIAUTO @RON9"), (after[1].Callsign, after[1].Canonical));
    }

    /// <summary>
    /// The held push of <see cref="PushOffStand_EarlierAskerBlockedOnTheRamp_ReservesIt_TheLaterAskerStandsByForIt"/> blocked
    /// instead by an aircraft parked on its stand with no open pilot request, which nothing will move: the wait is hopeless and
    /// reserves nothing, so the later asker in its ramp area is pushed.
    /// </summary>
    [Fact]
    public void PushOffStand_EarlierAskerBlockedByAParkedAircraftWithNoRequest_ReservesNothing_TheLaterAskerIsPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState parked = ParkedOnTopOf(earlier);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();

        AiCommandRequest? push = null;
        for (int t = 1; (t <= 30) && (push is null); t++)
        {
            rule.Evaluate(probe.Scope([earlier, later, parked], now + t));
            push = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        Assert.NotNull(push);
        Assert.Equal(later.Callsign, push.Callsign);
        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("STBY behind", StringComparison.Ordinal));
    }

    /// <summary>
    /// An A333 on OAK 7 asks for its push first and is held by the A320 on 9, which asks after it: the A333's push waits on
    /// the A320, so its reservation never holds the A320, which is pushed and so frees the A333's way.
    /// </summary>
    [Fact]
    public void PushOffStand_LaterAskerTheHeldPushWaitsOn_IsPushedNotHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        string scenario = AddSecondJet(
            ParkedAt("7", "A333", "430"),
            entry =>
                entry
                    .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
                    .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
                    .Replace("\"parking\": \"7\"", "\"parking\": \"9\"", StringComparison.Ordinal)
                    .Replace("\"A333\"", "\"A320\"", StringComparison.Ordinal)
        );
        SimulationEngine engine = AiTestFixture.Load(scenario, _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();

        AiCommandRequest? push = null;
        for (int t = 1; (t <= 30) && (push is null); t++)
        {
            rule.Evaluate(probe.Scope([earlier, later], now + t));
            push = probe.Sink.Issued.FirstOrDefault(issued => issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal));
            DispatchStandby(engine, probe);
        }

        AiCommandRequest earlierStandby = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == earlier.Callsign);
        Assert.Contains($"blocked by {later.Callsign}", earlierStandby.Intent.Rationale, StringComparison.Ordinal);
        Assert.NotNull(push);
        Assert.Equal(later.Callsign, push.Callsign);
    }

    /// <summary>
    /// A jet parked on RON9 asks to taxi out after the held, long-waiting RON10 push: its route to the runway leaves through
    /// RON10's alley, so it is held with a STAND BY naming the push ahead of it.
    /// </summary>
    [Fact]
    public void GroundQueue_AlleyReservedByAHeldPush_LaterTaxiOutThroughTheAlleyStandsByWithAReason()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt(AskingStand, "RON9"), _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState taxier = engine.FindAircraft(SecondCallsign)!;
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(asker, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 100);
        var line = new PilotSpeechText("Oakland Ground, at RON9, ready to taxi.", "…");
        PilotRequestTracker.RecordRequest(taxier, PilotPendingRequestKind.Taxi, now - 10, line, PilotRequestContext.Facility("Oakland Ground"));
        Assert.True(AnswerTaxiOutRule.Applies(taxier));
        AircraftState blocker = HoldingOnTopOf(engine, asker);
        var probe = new RuleProbe(engine, ground);
        var push = new PushOffStandRule();
        var taxiOut = new AnswerTaxiOutRule();

        for (int t = 1; t <= 30; t++)
        {
            AiRuleScope scope = probe.Scope([asker, taxier, blocker], now + t);
            push.Evaluate(scope);
            taxiOut.Evaluate(scope);
            DispatchStandby(engine, probe);
        }

        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Canonical.StartsWith("TAXIAUTO", StringComparison.Ordinal));
        AiCommandRequest held = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.Equal("STBY B738 pushing off parking RON10 ahead of you", held.Canonical);
        Assert.Contains(asker.Callsign, held.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// A jet stopped inside RON10's alley (holding in position at RON9, not parked) asks to taxi after the held, long-waiting
    /// RON10 push: its leaving frees the alley, so the reservation does not hold it and it is taxied.
    /// </summary>
    [Fact]
    public void GroundQueue_AircraftStoppedInsideTheReservedAlley_AskingToTaxi_IsTaxiedNotHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt(AskingStand, "25"), _zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState taxier = engine.FindAircraft(SecondCallsign)!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(asker)!;
        GroundNode ron9 = layout.FindParkingByName("RON9")!;
        taxier.Position = ron9.Position;
        taxier.TrueHeading = ron9.TrueHeading!.Value;
        taxier.Ground.ParkingSpot = null;
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new HoldingInPositionPhase());
        taxier.Phases.Start(CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, layout));
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(asker, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 100);
        var line = new PilotSpeechText("Oakland Ground, ready to taxi.", "…");
        PilotRequestTracker.RecordRequest(taxier, PilotPendingRequestKind.Taxi, now - 10, line, PilotRequestContext.Facility("Oakland Ground"));
        Assert.True(AnswerTaxiOutRule.Applies(taxier));
        AircraftState blocker = HoldingOnTopOf(engine, asker);
        var probe = new RuleProbe(engine, ground);
        var push = new PushOffStandRule();
        var taxiOut = new AnswerTaxiOutRule();

        for (int t = 1; t <= 30; t++)
        {
            AiRuleScope scope = probe.Scope([asker, taxier, blocker], now + t);
            Assert.Equal([asker.Callsign, taxier.Callsign], scope.GroundQueue.Entries.Select(entry => entry.Aircraft.Callsign));
            push.Evaluate(scope);
            taxiOut.Evaluate(scope);
            DispatchStandby(engine, probe);
        }

        AiCommandRequest answered = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.StartsWith("TAXIAUTO ", answered.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two jets ask to taxi a second apart; the first is answered, and the second, its think time run, is passed over for that
    /// transmission. When it is next reached it cannot be answered (no runway in use for its field): a plain STAND BY, once,
    /// and the taxi once it can be answered.
    /// </summary>
    [Fact]
    public void AnswerTaxiOut_PassedOverAndThenUnanswerable_PlainStandbyOnce_ThenTheTaxi()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, RuleProbe probe, AnswerTaxiOutRule rule, AircraftState second, double now) = PassedOverTaxiRequest(_zoa);
        // No field to resolve a runway in use for; the OAK runway assignment keeps the jet in OAK Ground's jurisdiction.
        RunwayInfo oakRunway = probe.Scope(probe.World, now + 2).Tick.RunwaysFor("OAK")[0];
        (AirportGroundLayout? layout, string? layoutField, string field) = (second.Ground.Layout, second.Ground.LayoutAirportId, second.AirportId);
        second.Phases!.AssignedRunway = oakRunway;
        (second.Ground.Layout, second.Ground.LayoutAirportId, second.AirportId) = (null, null, "");
        for (int t = 3; t <= 20; t++)
        {
            AiRuleScope scope = probe.Scope(probe.World, now + t);
            Assert.True(scope.GroundQueue.Holds(second, QueuedRequestKind.TaxiOut), $"{second.Callsign} left the queue");
            rule.Evaluate(scope);
            DispatchStandby(engine, probe);
        }

        (second.Ground.Layout, second.Ground.LayoutAirportId, second.AirportId) = (layout, layoutField, field);
        second.Phases.AssignedRunway = null;
        for (int t = 21; t <= 40; t++)
        {
            rule.Evaluate(probe.Scope(probe.World, now + t));
            DispatchStandby(engine, probe);
        }

        List<AiCommandRequest> toSecond = [.. probe.Sink.Issued.Where(issued => issued.Callsign == second.Callsign)];
        Assert.True(toSecond.Count == 2, string.Join(" | ", toSecond.Select(issued => issued.Canonical)));
        Assert.Equal("STBY", toSecond[0].Canonical);
        Assert.Contains("passed over", toSecond[0].Intent.Rationale, StringComparison.Ordinal);
        Assert.StartsWith("TAXIAUTO ", toSecond[1].Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// The second jet of <see cref="AnswerTaxiOut_PassedOverAndThenUnanswerable_PlainStandbyOnce_ThenTheTaxi"/>, answerable when
    /// next reached: the taxi, with no STAND BY.
    /// </summary>
    [Fact]
    public void AnswerTaxiOut_PassedOverAndThenAnswerable_TaxiWithNoStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, RuleProbe probe, AnswerTaxiOutRule rule, AircraftState second, double now) = PassedOverTaxiRequest(_zoa);
        for (int t = 3; t <= 20; t++)
        {
            rule.Evaluate(probe.Scope(probe.World, now + t));
            DispatchStandby(engine, probe);
        }

        AiCommandRequest answered = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == second.Callsign);
        Assert.StartsWith("TAXIAUTO ", answered.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// The second jet of <see cref="AnswerTaxiOut_PassedOverAndThenUnanswerable_PlainStandbyOnce_ThenTheTaxi"/>, passed over,
    /// leaves Ground's jurisdiction before it is answered (handed to Local, or gone from the world): the next pass forgets its
    /// deferral.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnswerTaxiOut_PassedOverThenGoneFromGroundsJurisdiction_TheNextPassForgetsTheDeferral(bool handedToLocal)
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine _, RuleProbe probe, AnswerTaxiOutRule rule, AircraftState second, double now) = PassedOverTaxiRequest(_zoa);
        Assert.True(rule.KeepsDeferralFor(second.Callsign), $"{second.Callsign} was not passed over");
        AiRuleScope scope = probe.Scope(LeaveGround(probe.World, second, handedToLocal), now + 3);
        Assert.DoesNotContain(second, scope.Jurisdiction);

        rule.Evaluate(scope);

        Assert.False(rule.KeepsDeferralFor(second.Callsign));
    }

    /// <summary>
    /// Two jets parked on S7 and 25 ask to taxi in, a second apart and long past their think times: the first is answered and
    /// the second passed over. The second then leaves Ground's jurisdiction before it is answered (handed to Local, or gone
    /// from the world): the next pass forgets its deferral.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnswerTaxiIn_PassedOverThenGoneFromGroundsJurisdiction_TheNextPassForgetsTheDeferral(bool handedToLocal)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("S7", "25"), _zoa, 7, [ground]);
        AircraftState first = engine.FindAircraft(AiTestFixture.Callsign)!;
        AircraftState second = engine.FindAircraft(SecondCallsign)!;
        double now = engine.Scenario!.ElapsedSeconds;
        TaxiInRequested(first, "RON9", now - 20);
        TaxiInRequested(second, "RON8", now - 19);
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiInRule();
        rule.Evaluate(probe.Scope([first, second], now + 1));
        rule.Evaluate(probe.Scope([first, second], now + 2));
        Assert.Equal(first.Callsign, Assert.Single(probe.Sink.Issued).Callsign);
        Assert.True(rule.KeepsDeferralFor(second.Callsign), $"{second.Callsign} was not passed over");
        AiRuleScope scope = probe.Scope(LeaveGround([first, second], second, handedToLocal), now + 3);
        Assert.DoesNotContain(second, scope.Jurisdiction);

        rule.Evaluate(scope);

        Assert.False(rule.KeepsDeferralFor(second.Callsign));
    }

    /// <summary>
    /// Two jets parked on S7 and 25 asking to taxi, a second apart and long past their think times; two evaluations of the
    /// taxi-out rule answer the first and pass the second over. The first's taxi is left in flight.
    /// </summary>
    private static (SimulationEngine Engine, RuleProbe Probe, AnswerTaxiOutRule Rule, AircraftState Second, double Now) PassedOverTaxiRequest(
        ArtccConfigRoot zoa
    )
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("S7", "25"), zoa, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AircraftState first = engine.FindAircraft(AiTestFixture.Callsign)!;
        AircraftState second = engine.FindAircraft(SecondCallsign)!;
        double now = engine.Scenario!.ElapsedSeconds;
        var line = new PilotSpeechText("Oakland Ground, ready to taxi.", "…");
        PilotRequestTracker.RecordRequest(first, PilotPendingRequestKind.Taxi, now - 20, line, PilotRequestContext.Facility("Oakland Ground"));
        PilotRequestTracker.RecordRequest(second, PilotPendingRequestKind.Taxi, now - 19, line, PilotRequestContext.Facility("Oakland Ground"));
        var probe = new RuleProbe(engine, ground) { World = [first, second] };
        var rule = new AnswerTaxiOutRule();
        rule.Evaluate(probe.Scope(probe.World, now + 1));
        rule.Evaluate(probe.Scope(probe.World, now + 2));
        AiCommandRequest answered = Assert.Single(probe.Sink.Issued);
        Assert.Equal((first.Callsign, true), (answered.Callsign, answered.Canonical.StartsWith("TAXIAUTO ", StringComparison.Ordinal)));
        return (engine, probe, rule, second, now);
    }

    /// <summary>
    /// <paramref name="world"/> once <paramref name="leaving"/> has left Ground's jurisdiction: handed to Local (lined up and
    /// waiting, the local controller's), or gone from the world.
    /// </summary>
    private static List<AircraftState> LeaveGround(List<AircraftState> world, AircraftState leaving, bool handedToLocal)
    {
        if (!handedToLocal)
        {
            return [.. world.Where(aircraft => !ReferenceEquals(aircraft, leaving))];
        }

        leaving.Phases = new PhaseList();
        leaving.Phases.Add(new LinedUpAndWaitingPhase());
        return world;
    }

    /// <summary>
    /// A B738 holding after its push where <paramref name="subject"/> stands, so every target of it grades blocked by an aircraft
    /// that can move.
    /// </summary>
    private static AircraftState HoldingOnTopOf(SimulationEngine engine, AircraftState subject)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(subject)!;
        var blocker = new AircraftState
        {
            Callsign = "N9BLK",
            AircraftType = "B738",
            Position = subject.Position,
            TrueHeading = subject.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        blocker.Phases.Add(new HoldingAfterPushbackPhase());
        blocker.Phases.Start(CommandDispatcher.BuildMinimalContext(blocker, ActiveRunways.Empty, layout));
        return blocker;
    }

    /// <summary>
    /// Three jets on one OAK ramp ask for a push in turn: an A333 on 7, held by the A333 on 9 (asking after it), which is held
    /// by the A320 on 9A (asking last). The push on 7 waits on 9A through 9, so its reservation never holds 9A: 9A is pushed
    /// first, then 9, then 7. Driven through the Ground brain's full pass (every rule's begin, each entry served, every rule's
    /// end), so no rule's pass hides another's wait edges.
    /// </summary>
    [Fact]
    public void PushOffStand_ChainOfWaits_TheReservationNeverHoldsTheAircraftAtItsEnd_PushesRunFromTheEnd()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        const string thirdCallsign = "N154SP";
        string single = ParkedAt("7", "A333", "430");
        string scenario = AddSecondJet(
            single,
            entry => ChainEntry(entry, "a2", SecondCallsign, "9", "A333") + ",\n" + ChainEntry(entry, "a3", thirdCallsign, "9A", "A320")
        );
        SimulationEngine engine = AiTestFixture.Load(scenario, _zoa, 7, [ground]);
        AircraftState first = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState middle = PushbackRequested(engine, SecondCallsign, 180);
        AircraftState last = PushbackRequested(engine, thirdCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(first, PilotPendingRequestKind.Pushback, now - 90);
        AskedAt(middle, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(last, PilotPendingRequestKind.Pushback, now - 30);
        var run = new GroundBrainRun(engine, ground, [first, middle, last], standbySettlesAfterSeconds: 1);
        for (int t = 1; (t <= BrainRunSeconds) && (run.Moved.Count < 3); t++)
        {
            run.Tick(now + t);
        }

        Assert.True(run.Moved.SequenceEqual([thirdCallsign, SecondCallsign, AiTestFixture.Callsign]), run.Issued);
        Assert.DoesNotContain(run.Sink.Issued, issued => issued.Canonical.StartsWith("STBY behind", StringComparison.Ordinal));
    }

    /// <summary>The first aircraft entry of a scenario rewritten as another jet: its id, callsign, stand and type.</summary>
    private static string ChainEntry(string entry, string id, string callsign, string stand, string type) =>
        entry
            .Replace("\"id\": \"a1\"", $"\"id\": \"{id}\"", StringComparison.Ordinal)
            .Replace(AiTestFixture.Callsign, callsign, StringComparison.Ordinal)
            .Replace("\"parking\": \"7\"", $"\"parking\": \"{stand}\"", StringComparison.Ordinal)
            .Replace("\"A333\"", $"\"{type}\"", StringComparison.Ordinal);

    /// <summary>
    /// Two long-waiting pushes on two OAK ramps (RON10, 25), each held only by a B738 holding on the taxilane behind its stand,
    /// outside the other push's alley, that asks to taxi in to a stand in that alley (26, RON9). Each push waits on its own
    /// taxier, which waits on the other push, so neither reservation holds the other's taxier: both taxiers are taxied (their
    /// routes never meet head-on), then both pushes go, each after the taxier that blocked it. Driven through the Ground
    /// brain's full pass, as the chain of waits is.
    /// </summary>
    [Fact]
    public void GroundQueue_TwoHeldPushesEachBlockedByATaxierBoundForTheOthersAlley_NoDeadlock_AllFourMove()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt(AskingStand, "25"), _zoa, 7, [ground]);
        AircraftState firstPush = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState secondPush = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(firstPush, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 200);
        AskedAt(secondPush, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 150);
        AirportGroundLayout layout = engine.ResolveGroundLayout(firstPush)!;
        AircraftState firstTaxier = HoldingBehindFacingAway(engine, layout, "N9TX1", AskingStand);
        TaxiInRequested(firstTaxier, "26", now - 20);
        AircraftState secondTaxier = HoldingBehindFacingAway(engine, layout, "N9TX2", "25");
        TaxiInRequested(secondTaxier, "RON9", now - 10);
        var run = new GroundBrainRun(engine, ground, [firstPush, secondPush, firstTaxier, secondTaxier], standbySettlesAfterSeconds: 1);
        double end = now;
        for (int t = 1; (t <= BrainRunSeconds) && (run.Moved.Count < 4); t++)
        {
            end = now + t;
            run.Tick(end);
        }

        string all = run.Issued;
        string queue = string.Join(
            ", ",
            new RuleProbe(engine, ground)
                .Scope(run.World, end + 1)
                .GroundQueue.Entries.Select(entry => $"{entry.Aircraft.Callsign} {entry.Kind} t{entry.EffectiveTier}")
        );
        List<string> moved = run.Moved;
        Assert.True(moved.Count == 4, $"issued {run.Sink.Issued.Count}: {all}; queue {queue}; moved {string.Join(",", moved)}");
        Assert.True(moved.IndexOf(firstTaxier.Callsign) < moved.IndexOf(firstPush.Callsign), all);
        Assert.True(moved.IndexOf(secondTaxier.Callsign) < moved.IndexOf(secondPush.Callsign), all);
    }

    /// <summary>
    /// The A333 on 7 is held by the A333 on 9 and reserves its ramp area and alley. On the tick 7 says its standby, an A320
    /// parked on 9A asking to taxi in to 5 comes into the world: it blocks 9's way, so 9 waits on it from later in that
    /// walk, and its route leaves through 7's alley. Every hold decision reads the wait graph as it stands, so 7 reaches the
    /// taxier through 9 and its reservation never holds it — not on that tick, nor while 7's standby is in flight: the
    /// taxier is taxied, then 9 and 7 push.
    /// </summary>
    [Fact]
    public void GroundQueue_HeldPushsBlockerFindsANewBlockerLaterInTheTick_TheNewBlockerIsNotHeld_ThatTickOrWhileTheStandbyIsInFlight()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        const string taxierCallsign = "N154SP";
        string scenario = AddSecondJet(
            ParkedAt("7", "A333", "430"),
            entry => ChainEntry(entry, "a2", SecondCallsign, "9", "A333") + ",\n" + ChainEntry(entry, "a3", taxierCallsign, "9A", "A320")
        );
        SimulationEngine engine = AiTestFixture.Load(scenario, _zoa, 7, [ground]);
        // A standby settles 20 s after it is said, inside the effect deadline (reaction delay plus grace).
        const double standbySettles = 20;
        SetReactionDelay(engine, 10);
        AircraftState reserving = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState blocked = PushbackRequested(engine, SecondCallsign, 180);
        AircraftState taxier = engine.FindAircraft(taxierCallsign)!;
        double now = engine.Scenario!.ElapsedSeconds;
        // Both pushes have waited past the age promotion, so they rank with the parked taxi-in asker, ahead of it by first ask.
        AskedAt(reserving, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 100);
        AskedAt(blocked, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 50);
        TaxiInRequested(taxier, "5", now - 20);
        var run = new GroundBrainRun(engine, ground, [reserving, blocked], standbySettles);
        run.Tick(now + 1);
        run.World.Add(taxier);
        for (int t = 2; (t <= BrainRunSeconds) && (run.Moved.Count < 3); t++)
        {
            run.Tick(now + t);
        }

        string all = run.Issued;
        double standbyAt = FirstAt(run, said => (said.Callsign == reserving.Callsign) && IsStandby(said.Canonical));
        double taxiedAt = FirstAt(run, said => (said.Callsign == taxierCallsign) && IsMove(said));
        Assert.True(standbyAt == now + 2, all);
        Assert.True(taxiedAt < standbyAt + standbySettles, all);
        Assert.DoesNotContain(run.Sink.Issued, issued => issued.Canonical.Contains("ahead of you", StringComparison.Ordinal));
        Assert.True(run.Moved.SequenceEqual([taxierCallsign, SecondCallsign, AiTestFixture.Callsign]), all);
    }

    /// <summary>
    /// The jet on RON9 asked for its push first and is held by a tow pushing off its ramp, so it reserves its ramp area; the jet
    /// on RON10 asks later. The tow is stopped for the RON10 jet (the ground conflict detector's yield,
    /// <see cref="AircraftGroundOps.AutoYieldTarget"/>), so the RON9 push waits on the RON10 jet through the tow: its reservation
    /// never holds that jet, which is pushed while the RON9 jet still waits. Driven through the Ground brain's full pass.
    /// </summary>
    [Fact]
    public void PushOffStand_HeldPushsTowYieldsToALaterAsker_TheReservationNeverHoldsIt_TheLaterAskerIsPushed()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsAt("RON9", "RON10"), _zoa, 7, [ground]);
        AircraftState earlier = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState later = PushbackRequested(engine, SecondCallsign, 180);
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(earlier, PilotPendingRequestKind.Pushback, now - 60);
        AskedAt(later, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState tow = TowOffRon9(engine, earlier, yieldingTo: later.Callsign);
        var run = new GroundBrainRun(engine, ground, [earlier, later, tow], standbySettlesAfterSeconds: 1);
        for (int t = 1; (t <= 60) && (run.Moved.Count == 0); t++)
        {
            run.Tick(now + t);
        }

        string all = run.Issued;
        Assert.True(run.Moved.SequenceEqual([later.Callsign]), all);
        Assert.Contains(
            run.Sink.Issued,
            issued => (issued.Callsign == earlier.Callsign) && (issued.Canonical == "STBY B738 pushing off parking RON9")
        );
        Assert.DoesNotContain(run.Sink.Issued, issued => issued.Canonical.StartsWith("STBY behind", StringComparison.Ordinal));
    }

    /// <summary>
    /// The jet on RON10 asked for its push long ago and finds every target blocked by a B738 holding on the taxilane behind it,
    /// outside its alley, so it reserves its ramp area and alley; then a tow starts pushing off RON9, the push is held for its
    /// ramp area, and the B738 asks to taxi in to RON9, a route into the alley. Once the ramp is free the push waits on the
    /// B738 again, so its reservation waits on that last target blocker and never holds it: the B738 is taxied while the push
    /// waits on the tow. Driven through the Ground brain's full pass.
    /// </summary>
    [Fact]
    public void GroundQueue_PushHeldForItsRampArea_ItsLastTargetBlockerIsNotHeld_TaxiedWhileThePushWaits()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(AskingStand), _zoa, 7, [ground]);
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        double now = engine.Scenario!.ElapsedSeconds;
        // The push has waited past the age promotion, so it ranks with the taxi request, ahead of it by first ask.
        AskedAt(asker, PilotPendingRequestKind.Pushback, now - GroundRequestQueue.AgePromotionSeconds - 100);
        AircraftState taxier = HoldingBehindFacingAway(engine, engine.ResolveGroundLayout(asker)!, "N9TX1", AskingStand);
        var run = new GroundBrainRun(engine, ground, [asker, taxier], standbySettlesAfterSeconds: 1);

        run.Tick(now + 1);
        run.Tick(now + 2);
        AiCommandRequest blocked = Assert.Single(run.Sink.Issued);
        Assert.Equal((asker.Callsign, "STBY"), (blocked.Callsign, blocked.Canonical));
        Assert.Contains($"blocked by {taxier.Callsign}", blocked.Intent.Rationale, StringComparison.Ordinal);
        run.World.Add(TowOffRon9(engine, asker, yieldingTo: null));
        TaxiInRequested(taxier, "RON9", now + 2);
        for (int t = 3; (t <= 60) && (run.Moved.Count == 0); t++)
        {
            run.Tick(now + t);
        }

        string all = run.Issued;
        Assert.True(run.Moved.SequenceEqual([taxier.Callsign]), all);
        Assert.Contains(run.Sink.Issued, issued => (issued.Callsign == taxier.Callsign) && (issued.Canonical == "TAXIAUTO @RON9"));
        Assert.DoesNotContain(run.Sink.Issued, issued => issued.Canonical.Contains("ahead of you", StringComparison.Ordinal));
    }

    /// <summary>
    /// The jet on RON10 finds every target blocked and reserves its ramp area and alley; on the same tick a B738 stopped on
    /// taxiway W at B (tier 4, so ahead of the push in the queue) asks to taxi in to RON9, a route into that alley. The push's
    /// reservation is decided before the tier-4 request is served, so the taxier hears the reasoned standby, never a taxi.
    /// Driven through the Ground brain's full pass.
    /// </summary>
    [Fact]
    public void GroundQueue_StoppedTaxiwayTaxierAheadOfAHeldPush_RouteIntoItsAlley_IsHeldWithTheReasonedStandby()
    {
        if (_zoa is null)
        {
            return;
        }

        (GroundBrainRun run, AircraftState asker, AircraftState taxier, List<QueuedRequest> queue, double now) = HeldPushAndTaxierAtWB(
            taxierAskedAgo: 20,
            new HoldingInPositionPhase()
        );
        Assert.Equal([(taxier.Callsign, 4), (asker.Callsign, 6)], queue.Select(entry => (entry.Aircraft.Callsign, entry.EffectiveTier)));

        run.Tick(now + 1);
        run.Tick(now + 2);

        AssertHeldForThePush(run, asker, taxier);
    }

    /// <summary>
    /// The same held RON10 push and taxier on W at B, but the taxier first asked longer ago than the age promotion, so it ranks
    /// in tier 3. Whether a reservation can hold it is judged on its base tier (4, stopped on a taxiway), so it is still held
    /// with the reasoned standby.
    /// </summary>
    [Fact]
    public void GroundQueue_AgePromotedTaxiwayTaxierAheadOfAHeldPush_RouteIntoItsAlley_IsStillHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        (GroundBrainRun run, AircraftState asker, AircraftState taxier, List<QueuedRequest> queue, double now) = HeldPushAndTaxierAtWB(
            taxierAskedAgo: GroundRequestQueue.AgePromotionSeconds + 20,
            new HoldingInPositionPhase()
        );
        Assert.Equal([(taxier.Callsign, 3), (asker.Callsign, 6)], queue.Select(entry => (entry.Aircraft.Callsign, entry.EffectiveTier)));

        run.Tick(now + 1);
        run.Tick(now + 2);

        AssertHeldForThePush(run, asker, taxier);
    }

    /// <summary>
    /// The same held RON10 push, and an arrival stopped on its runway exit (holding after the exit) on W at B asks to taxi in to
    /// RON9, a route into the reserved alley. A reservation never holds an arrival on its runway exit: it is taxied.
    /// </summary>
    [Fact]
    public void GroundQueue_ArrivalHoldingAfterItsExit_RouteIntoAHeldPushsAlley_IsTaxiedNotHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        (GroundBrainRun run, AircraftState asker, AircraftState taxier, List<QueuedRequest> queue, double now) = HeldPushAndTaxierAtWB(
            taxierAskedAgo: 20,
            new HoldingAfterExitPhase()
        );
        Assert.Equal([taxier.Callsign, asker.Callsign], queue.Select(entry => entry.Aircraft.Callsign));

        run.Tick(now + 1);
        run.Tick(now + 2);

        string all = run.Issued;
        AiCommandRequest answered = Assert.Single(run.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.True(answered.Canonical == "TAXIAUTO @RON9", all);
        Assert.Equal([taxier.Callsign], run.Moved);
    }

    /// <summary>
    /// The same held RON10 push, and an aircraft on W at B holding in position with its tail still inside runway 28L asks to
    /// taxi in to RON9, a route into the reserved alley. Its base tier is the most urgent (a tail still in a runway), and no
    /// reservation holds such a request: it is taxied.
    /// </summary>
    [Fact]
    public void GroundQueue_TaxierWithItsTailStillInARunway_RouteIntoAHeldPushsAlley_IsTaxiedNotHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        (GroundBrainRun run, AircraftState asker, AircraftState taxier, List<QueuedRequest> queue, double now) = HeldPushAndTaxierAtWB(
            taxierAskedAgo: 20,
            new HoldingInPositionPhase("28L", "30")
        );
        Assert.Equal([(taxier.Callsign, 1), (asker.Callsign, 6)], queue.Select(entry => (entry.Aircraft.Callsign, entry.EffectiveTier)));

        run.Tick(now + 1);
        run.Tick(now + 2);

        AssertTaxiedToRon9(run, taxier);
    }

    /// <summary>
    /// The same held RON10 push, and an arrival in its plain runway-clearing hold (a <c>CLRWY</c> flown, then holding in
    /// position) on W at B asks to taxi in to RON9, a route into the reserved alley. An arrival on its runway exit is never held
    /// by a reservation: it is taxied.
    /// </summary>
    [Fact]
    public void GroundQueue_ArrivalInItsClearRunwayHold_RouteIntoAHeldPushsAlley_IsTaxiedNotHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        (GroundBrainRun run, AircraftState asker, AircraftState taxier, List<QueuedRequest> queue, double now) = HeldPushAndTaxierAtWB(
            taxierAskedAgo: 20,
            new ClearRunwayPhase(runwayNodeId: 0, approachNodeId: 0),
            new HoldingInPositionPhase()
        );
        Assert.Equal([(taxier.Callsign, 2), (asker.Callsign, 6)], queue.Select(entry => (entry.Aircraft.Callsign, entry.EffectiveTier)));

        run.Tick(now + 1);
        run.Tick(now + 2);

        AssertTaxiedToRon9(run, taxier);
    }

    /// <summary>The taxier's only answer was its taxi to RON9, and it was the one aircraft moved.</summary>
    private static void AssertTaxiedToRon9(GroundBrainRun run, AircraftState taxier)
    {
        string all = run.Issued;
        AiCommandRequest answered = Assert.Single(run.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.True(answered.Canonical == "TAXIAUTO @RON9", all);
        Assert.Equal([taxier.Callsign], run.Moved);
    }

    /// <summary>
    /// The jet on RON10 asking for its push 30 s ago, every target blocked by a B738 holding on top of it (so it reserves its
    /// ramp area and alley), and a B738 on W at B asking <paramref name="taxierAskedAgo"/>
    /// seconds ago to taxi in to RON9, a route into that alley; with a brain-order run over them and the queue one second on. The
    /// taxier is in the last of <paramref name="taxierPhases"/>, the earlier ones flown.
    /// </summary>
    private (GroundBrainRun Run, AircraftState Asker, AircraftState Taxier, List<QueuedRequest> Queue, double Now) HeldPushAndTaxierAtWB(
        double taxierAskedAgo,
        params Phase[] taxierPhases
    )
    {
        ArtccConfigRoot zoa = _zoa!;
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt(AskingStand), zoa, 7, [ground]);
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(asker)!;
        GroundNode wb = GroundNodeOf(layout.FindIntersectionNode("W", "B"), "W/B intersection");
        double now = engine.Scenario!.ElapsedSeconds;
        AskedAt(asker, PilotPendingRequestKind.Pushback, now - 30);
        AircraftState taxier = HoldingOnTheTaxiway(engine, layout, "N9TX1", wb.Position, StandPosition(layout, "RON9"));
        taxier.Phases = new PhaseList();
        foreach (Phase phase in taxierPhases)
        {
            taxier.Phases.Add(phase);
        }

        PhaseContext context = CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, layout);
        if (taxierPhases.Length == 1)
        {
            taxier.Phases.Start(context);
        }
        else
        {
            taxier.Phases.SkipAheadTo(taxierPhases.Length - 1, context);
        }
        TaxiInRequested(taxier, "RON9", now - taxierAskedAgo);
        AircraftState blocker = HoldingOnTopOf(engine, asker);
        var run = new GroundBrainRun(engine, ground, [asker, taxier, blocker], standbySettlesAfterSeconds: 1);
        List<QueuedRequest> queue = [.. new RuleProbe(engine, ground).Scope(run.World, now + 1).GroundQueue.Entries];
        return (run, asker, taxier, queue, now);
    }

    /// <summary>The taxier's only answer was the reasoned standby for the RON10 push, and nothing moved.</summary>
    private static void AssertHeldForThePush(GroundBrainRun run, AircraftState asker, AircraftState taxier)
    {
        string all = run.Issued;
        AiCommandRequest held = Assert.Single(run.Sink.Issued, issued => issued.Callsign == taxier.Callsign);
        Assert.True(held.Canonical == "STBY B738 pushing off parking RON10 ahead of you", all);
        Assert.Contains(asker.Callsign, held.Intent.Rationale, StringComparison.Ordinal);
        Assert.Empty(run.Moved);
    }

    /// <summary>
    /// A B738 in the engine holding in position at <paramref name="at"/> on OAK's ground (not parked), facing
    /// <paramref name="toward"/>.
    /// </summary>
    private static AircraftState HoldingOnTheTaxiway(SimulationEngine engine, AirportGroundLayout layout, string callsign, LatLon at, LatLon toward)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = at,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(at, toward)),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>How far behind a stand a restaged taxier holds, feet: off the stand, inside every push off it.</summary>
    private const double TaxierBehindFt = 250.0;

    /// <summary>
    /// A B738 in the engine holding in position on the taxilane <see cref="TaxierBehindFt"/> straight behind
    /// <paramref name="stand"/> (not parked, so it blocks every push off the stand), its nose turned away from the stand.
    /// </summary>
    private static AircraftState HoldingBehindFacingAway(SimulationEngine engine, AirportGroundLayout layout, string callsign, string stand)
    {
        GroundNode parking = layout.FindParkingByName(stand)!;
        var away = new TrueHeading(parking.TrueHeading!.Value.Degrees + 180.0);
        LatLon at = GeoMath.ProjectPoint(parking.Position, away, TaxierBehindFt / GeoMath.FeetPerNm);
        LatLon ahead = GeoMath.ProjectPoint(at, away, TaxierBehindFt / GeoMath.FeetPerNm);
        return HoldingOnTheTaxiway(engine, layout, callsign, at, ahead);
    }

    /// <summary>The longest a brain-order run lets its world move, seconds: room for pushes and taxis one after another off a ramp.</summary>
    private const int BrainRunSeconds = 1200;

    /// <summary>When the run first issued a command matching <paramref name="match"/>; infinity when it never did.</summary>
    private static double FirstAt(GroundBrainRun run, Func<AiCommandRequest, bool> match) =>
        run.Timeline.Where(said => match(said.Command)).Select(said => said.At).DefaultIfEmpty(double.PositiveInfinity).First();

    /// <summary>
    /// Gives <paramref name="aircraft"/>, parked, an open request to taxi in to <paramref name="parking"/>, first made at
    /// <paramref name="askedAt"/>.
    /// </summary>
    private static void TaxiInRequested(AircraftState aircraft, string parking, double askedAt)
    {
        var line = new PilotSpeechText($"Oakland Ground, request taxi to parking {parking}.", "…");
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Taxi,
            askedAt,
            line,
            PilotRequestContext.TaxiIn("Oakland Ground", parking)
        );
        Assert.True(AnswerTaxiInRule.Applies(aircraft), $"{aircraft.Callsign} is not a taxi-in asker");
    }

    private static bool IsMove(AiCommandRequest issued) =>
        issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal) || issued.Canonical.StartsWith("TAXIAUTO ", StringComparison.Ordinal);

    /// <summary>
    /// A B738 parked where <paramref name="subject"/> stands (so every target of it grades blocked by this jet, which can move),
    /// asking at <paramref name="askedAt"/> to taxi in to <paramref name="parking"/>.
    /// </summary>
    private static AircraftState TaxiInAskerOnTopOf(SimulationEngine engine, AircraftState subject, string callsign, string parking, double askedAt)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(subject)!;
        var taxier = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = subject.Position,
            TrueHeading = subject.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        taxier.Phases.Add(new AtParkingPhase());
        taxier.Phases.Start(CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, layout));
        taxier.Ground.ParkingSpot = subject.Ground.ParkingSpot;
        var line = new PilotSpeechText($"Oakland Ground, request taxi to parking {parking}.", "…");
        PilotRequestTracker.RecordRequest(taxier, PilotPendingRequestKind.Taxi, askedAt, line, PilotRequestContext.TaxiIn("Oakland Ground", parking));
        Assert.True(AnswerTaxiInRule.Applies(taxier), $"{callsign} is not a taxi-in asker");
        engine.World.AddAircraft(taxier);
        return taxier;
    }

    private static readonly string[] OtherAskerCallsigns = ["N154SP", "N155SP", "N156SP", "N157SP", "N158SP", "N159SP"];

    /// <summary>Gives the aircraft an open request of <paramref name="kind"/> first made (and last made) at <paramref name="atSeconds"/>.</summary>
    private static void AskedAt(AircraftState aircraft, PilotPendingRequestKind kind, double atSeconds)
    {
        PilotPendingRequest? old = aircraft.PendingPilotRequest;
        aircraft.PendingPilotRequest = new PilotPendingRequest
        {
            Kind = kind,
            FirstRequestedAtSeconds = atSeconds,
            LastRequestedAtSeconds = atSeconds,
            NextFollowUpDueSeconds = atSeconds + 600,
            LastPilotLine = old?.LastPilotLine ?? $"{kind} request",
            LastPilotLineTts = old?.LastPilotLineTts ?? $"{kind} request",
            FacilityCallName = old?.FacilityCallName,
        };
    }

    private static AirportGroundLayout OakLayout() =>
        new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("OAK layout missing");

    private static GroundNode GroundNodeOf(GroundNode? node, string what) => node ?? throw new InvalidOperationException($"OAK has no {what}");

    /// <summary>
    /// Loads the jet on <paramref name="askerStand"/> with a second B738 at a ground-coordinate spawn, asks for the push,
    /// and gives the taxier <paramref name="taxi"/>.
    /// </summary>
    private static (SimulationEngine Engine, AiPositionConfig Ground, AircraftState Asker, AircraftState Taxier) TaxierTaxiing(
        ArtccConfigRoot zoa,
        string askerStand,
        LatLon spawn,
        LatLon toward,
        string taxi
    )
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        double headingTrue = GeoMath.BearingTo(spawn, toward);
        SimulationEngine engine = AiTestFixture.Load(TwoJetsWithTaxierAt(askerStand, spawn, headingTrue), zoa, 7, [ground]);
        AircraftState asker = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState taxier = engine.FindAircraft(SecondCallsign) ?? throw new InvalidOperationException($"{SecondCallsign} did not load");
        Assert.True(engine.SendCommand(SecondCallsign, taxi).Success, $"{taxi} was rejected");
        return (engine, ground, asker, taxier);
    }

    /// <summary>The jet on <paramref name="askerStand"/> plus a second B738 at a ground-coordinate spawn.</summary>
    private static string TwoJetsWithTaxierAt(string askerStand, LatLon spawn, double headingTrueDeg) =>
        AddSecondJet(JetAt(askerStand), entry => TaxierEntry(entry, askerStand, spawn, headingTrueDeg));

    private static string TaxierEntry(string entry, string askerStand, LatLon spawn, double headingTrueDeg)
    {
        string parkingStart = $$"""{ "type": "Parking", "parking": "{{askerStand}}" }""";
        double headingMag = MagneticDeclination.TrueToMagnetic(headingTrueDeg, spawn, MagneticDeclination.EvaluationDateUtc);
        string startingConditions = $$"""
            {
              "type": "Coordinates",
              "coordinates": { "lat": {{spawn.Lat:R}}, "lon": {{spawn.Lon:R}} },
              "heading": {{headingMag:R}}
            }
            """;
        Assert.Contains(parkingStart, entry, StringComparison.Ordinal);
        string second = entry
            .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
            .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
            .Replace(parkingStart, startingConditions, StringComparison.Ordinal);
        Assert.Contains(startingConditions, second, StringComparison.Ordinal);
        Assert.DoesNotContain(parkingStart, second, StringComparison.Ordinal);
        return second;
    }

    private static string AddSecondJet(string scenario, Func<string, string> rewriteEntry)
    {
        int start = scenario.IndexOf("    {", scenario.IndexOf("\"aircraft\"", StringComparison.Ordinal), StringComparison.Ordinal);
        int end = scenario.IndexOf("\n  ]", start, StringComparison.Ordinal);
        string entry = scenario[start..end].TrimEnd();
        return scenario.Insert(end, ",\n" + rewriteEntry(entry));
    }

    private static (GroundNode RampJunction, GroundNode Mouth) RonRampMouth(AirportGroundLayout layout)
    {
        GroundNode ron9 = GroundNodeOf(layout.FindParkingByName("RON9"), "RON9");
        GroundNode junction = ron9.Edges[0].OtherNode(ron9);
        GroundEdge ramp = junction
            .Edges.OfType<GroundEdge>()
            .First(edge => edge.MatchesTaxiway("RAMP") && !ReferenceEquals(edge.OtherNode(junction), ron9));
        return (junction, ramp.OtherNode(junction));
    }

    private static LatLon Midpoint(GroundNode a, GroundNode b) =>
        GeoMath.ProjectPoint(
            a.Position,
            new TrueHeading(GeoMath.BearingTo(a.Position, b.Position)),
            GeoMath.DistanceNm(a.Position, b.Position) / 2.0
        );

    private static LatLon AlongEdge(GroundNode from, GroundNode to, double feet) =>
        GeoMath.ProjectPoint(from.Position, new TrueHeading(GeoMath.BearingTo(from.Position, to.Position)), feet / GeoMath.FeetPerNm);

    private static GroundNode ParkingOnLeadOut(AirportGroundLayout layout, string lane) =>
        layout.Nodes.Values.FirstOrDefault(node =>
            (node.Type == GroundNodeType.Parking) && string.Equals(RampLaneReposition.LeadOutLane(node), lane, StringComparison.OrdinalIgnoreCase)
        ) ?? throw new InvalidOperationException($"OAK has no stand with lead-out lane {lane}");

    private static string TeStandName(AirportGroundLayout layout) =>
        ParkingOnLeadOut(layout, "TE").Name ?? throw new InvalidOperationException("TE stand has no name");

    private static GroundNode TUJunction(AirportGroundLayout layout) =>
        GroundNodeOf(
            layout
                .GetNodesOnTaxiway("T")
                .FirstOrDefault(node =>
                    (node.Edges.OfType<GroundEdge>().Any(edge => edge.MatchesTaxiway("U")))
                    && (node.Edges.OfType<GroundEdge>().Any(edge => edge.MatchesTaxiway("T")))
                ),
            "T/U junction"
        );

    private static (GroundNode Near, GroundNode Far) LongWEdge(AirportGroundLayout layout)
    {
        GroundEdge edge = layout
            .Edges.OfType<GroundEdge>()
            .Where(edge => edge.MatchesTaxiway("W"))
            .OrderByDescending(edge => edge.DistanceNm)
            .First();
        LatLon stand = StandPosition(layout, AskingStand);
        GroundNode a = edge.Nodes[0];
        GroundNode b = edge.Nodes[1];
        return GeoMath.DistanceNm(a.Position, stand) <= GeoMath.DistanceNm(b.Position, stand) ? (a, b) : (b, a);
    }

    /// <summary>A tow off RON9 stopped for a third aircraft still holds the RON10 jet's push: standby for the same ramp area.</summary>
    [Fact]
    public void PushOffStand_PusherStoppedForAThirdAircraft_StandsByForTheRampArea()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("RON10"), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AircraftState pusher = TowOffRon9(engine, aircraft, yieldingTo: "N9BLK");

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.Equal("STBY B738 pushing off parking RON9", issued.Canonical);
        Assert.Contains("same ramp area", issued.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// A tow pushing off RON9 (<see cref="Pusher"/>), stopped for <paramref name="yieldingTo"/> when given, as the ground
    /// conflict detector shows it (<see cref="AircraftGroundOps.AutoYieldTarget"/>).
    /// </summary>
    private static AircraftState TowOffRon9(SimulationEngine engine, AircraftState aircraft, string? yieldingTo)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        AircraftState pusher = Pusher(layout, "OAK", StandPosition(layout, "RON9"), pushedBackFrom: "RON9");
        if (yieldingTo is not null)
        {
            pusher.IndicatedAirspeed = 0;
            pusher.Ground.SpeedLimit = 0;
            pusher.Ground.AutoYieldTarget = yieldingTo;
        }

        return pusher;
    }

    private const string SecondCallsign = "N153SP";

    /// <summary>
    /// Whether a <see cref="AiAnomalyKind.PushbackHeld"/> anomaly is open on <paramref name="callsign"/> for
    /// <paramref name="ground"/>.
    /// </summary>
    private static bool Flagged(SimulationEngine engine, AiPositionConfig ground, string callsign) =>
        engine.Scenario!.AiAnomalies.IsOpen(AiAnomalyKind.PushbackHeld, ground.PositionId, callsign);

    private static LatLon StandPosition(AirportGroundLayout layout, string stand) => layout.FindParkingByName(stand)!.Position;

    /// <summary>How far behind stand 25 the held B738 stands, feet: clear of the jet on the stand, inside every push off it.</summary>
    private const double HeldBehindFt = 250.0;

    /// <summary>
    /// A B738 holding after its push, not in the engine, <paramref name="feet"/> straight behind <paramref name="stand"/> on OAK's
    /// ground and facing the way the stand faces.
    /// </summary>
    private static AircraftState HeldBehind(AirportGroundLayout layout, string stand, double feet)
    {
        GroundNode parking = layout.FindParkingByName(stand)!;
        TrueHeading nose = parking.TrueHeading!.Value;
        var held = new AircraftState
        {
            Callsign = "N9HLD",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(parking.Position, new TrueHeading(nose.Degrees + 180.0), feet / GeoMath.FeetPerNm),
            TrueHeading = nose,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        held.Phases.Add(new HoldingAfterPushbackPhase());
        held.Phases.Start(CommandDispatcher.BuildMinimalContext(held, ActiveRunways.Empty, layout));
        return held;
    }

    /// <summary>The first thing a fresh push rule issues over <paramref name="world"/> once the think time has run.</summary>
    private static AiCommandRequest FirstAnswer(SimulationEngine engine, AiPositionConfig ground, List<AircraftState> world) =>
        FirstAnswer(new RuleProbe(engine, ground), new PushOffStandRule(), engine, world);

    private static AiCommandRequest FirstAnswer(RuleProbe probe, PushOffStandRule rule, SimulationEngine engine, List<AircraftState> world)
    {
        double now = engine.Scenario!.ElapsedSeconds;
        rule.Evaluate(probe.Scope(world, now));
        rule.Evaluate(probe.Scope(world, now + AiPacing.ThinkMaxSeconds));
        return Assert.Single(probe.Sink.Issued);
    }

    /// <summary>
    /// A B738 under a tug push, not in the engine, at <paramref name="at"/> on <paramref name="airportId"/>'s ground: pushed
    /// off <paramref name="pushedBackFrom"/> (null for a tow from a non-stand origin), its push leg running 300 ft south.
    /// </summary>
    private static AircraftState Pusher(AirportGroundLayout layout, string airportId, LatLon at, string? pushedBackFrom)
    {
        LatLon legEnd = GeoMath.ProjectPoint(at, new TrueHeading(180), 300.0 / GeoMath.FeetPerNm);
        var pusher = new AircraftState
        {
            Callsign = "N8PSH",
            AircraftType = "B738",
            Position = at,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            AirportId = airportId,
            IndicatedAirspeed = 3,
            Phases = new PhaseList(),
        };
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.ToPoint(PushbackLegKind.Push, legEnd),
                PlannedEnd = legEnd,
                StartsAtStand = pushedBackFrom is not null,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty, layout));
        pusher.Ground.PushedBackFrom = pushedBackFrom;
        pusher.Ground.PushbackTrueHeading = new TrueHeading(180);
        return pusher;
    }

    /// <summary>Ticks the stand call, the aircraft's open pushback request: 5 s after spawn, later when another call holds the pacing slot.</summary>
    private static AircraftState PushbackRequested(SimulationEngine engine, string callsign, int budgetSeconds) =>
        AiTestFixture.TickUntil(
            engine,
            callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Pushback },
            budgetSeconds
        );

    /// <summary>The push rule over a minute of evaluations past the think time issues nothing for <paramref name="aircraft"/>.</summary>
    private static void AssertRuleIssuesNothing(SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft)
    {
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();
        double now = engine.Scenario!.ElapsedSeconds;
        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds + 60));
        Assert.Empty(probe.Sink.Issued);
    }

    /// <summary>Whether <paramref name="canonical"/> is a bare standby or one carrying AI Ground's reason text.</summary>
    private static bool IsStandby(string canonical) => (canonical == "STBY") || canonical.StartsWith("STBY ", StringComparison.Ordinal);

    /// <summary>Dispatches every standby still in flight, as the host would, and closes it on its memo.</summary>
    private static void DispatchStandby(SimulationEngine engine, RuleProbe probe)
    {
        foreach ((string callsign, AiAircraftMemo memo) in probe.Memos)
        {
            if ((memo.InFlight is { } issued) && IsStandby(issued.Canonical))
            {
                Assert.True(engine.SendCommand(callsign, issued.Canonical).Success);
                memo.Complete(success: true, engine.Scenario!.ElapsedSeconds);
            }
        }
    }

    /// <summary>Sets the fixed command-run delay used by tests that model a pending AI push.</summary>
    private static void SetReactionDelay(SimulationEngine engine, int seconds)
    {
        engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        engine.Scenario.CommandRunDelayMaxSeconds = seconds;
    }

    /// <summary>Spends the retry budget of <paramref name="memo"/>, the memo of <paramref name="callsign"/>, so AI Ground gives up on it.</summary>
    private static void GiveUp(AiAircraftMemo memo, AiPositionConfig ground, string callsign, double now)
    {
        for (int attempt = 0; attempt <= AiAircraftMemo.MaxRetries; attempt++)
        {
            memo.MarkIssued(new AiCommandRequest(ground, callsign, "STBY", new AiIntent("test", "rejected")), now, 1);
            memo.Complete(success: false, now);
        }

        Assert.True(memo.GaveUp);
    }

    /// <summary>Dispatches a rule-issued command as the AI position dispatches it, closing it on its memo.</summary>
    private static void DispatchAi(SimulationEngine engine, AiPositionConfig ground, RuleProbe probe, AiCommandRequest request)
    {
        CommandResult result = engine.DispatchAiCommand(ground, request.Callsign, request.Canonical);
        Assert.True(result.Success, $"{request.Canonical} was refused: {result.Message}");
        probe.Memos[request.Callsign].Complete(success: true, engine.Scenario!.ElapsedSeconds);
    }

    /// <summary>A B738 holding after its push where <paramref name="command"/> ends, blocking that target alone.</summary>
    private static AircraftState HeldAtTargetEnd(SimulationEngine engine, AircraftState aircraft, string command)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        PrecomputedPushTarget target = PushTargetOf(engine, aircraft, command);
        PushMoveEntry last = target.Moves[^1];
        var blocker = new AircraftState
        {
            Callsign = "N9BLK",
            AircraftType = "B738",
            Position = new LatLon(last.PlannedEndLatitude, last.PlannedEndLongitude),
            TrueHeading = aircraft.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        blocker.Phases.Add(new HoldingAfterPushbackPhase());
        blocker.Phases.Start(CommandDispatcher.BuildMinimalContext(blocker, ActiveRunways.Empty, layout));
        return blocker;
    }

    private static PrecomputedPushTarget PushTargetOf(SimulationEngine engine, AircraftState aircraft, string command)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        string stand = aircraft.Ground.ParkingSpot!;
        AirplaneDesignGroup group = AirplaneDesignGroups.GroupForType(aircraft.AircraftType);
        if (!engine.World.PushPlans.TryGet(layout, stand, group, out PushTargetEntry? entry))
        {
            entry = engine.World.PushPlans.PlanStand(layout, stand, group);
        }

        return Assert.Single(entry!.Targets, t => string.Equals(t.Command, command, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <see cref="AiTestFixture.ParkedAtOak"/>'s aircraft as <paramref name="type"/> parked on <paramref name="stand"/>:
    /// the rule's scope is jets and turboprops on a push-back stand.
    /// </summary>
    private static string JetAt(string stand) => ParkedAt(stand, "B738", "430");

    private static string ParkedAt(string stand, string type, string cruiseSpeed) =>
        AiTestFixture
            .ParkedAtOak.Replace("\"C172\"", $"\"{type}\"", StringComparison.Ordinal)
            .Replace("\"cruiseSpeed\": 100", $"\"cruiseSpeed\": {cruiseSpeed}", StringComparison.Ordinal)
            .Replace("\"parking\": \"SIG1\"", $"\"parking\": \"{stand}\"", StringComparison.Ordinal);

    /// <summary>
    /// Two B738s, <see cref="AiTestFixture.Callsign"/> on <paramref name="firstStand"/> and <see cref="SecondCallsign"/> on
    /// <paramref name="secondStand"/>.
    /// </summary>
    private static string TwoJetsAt(string firstStand, string secondStand) =>
        AddSecondJet(
            JetAt(firstStand),
            entry =>
                entry
                    .Replace("\"id\": \"a1\"", "\"id\": \"a2\"", StringComparison.Ordinal)
                    .Replace(AiTestFixture.Callsign, SecondCallsign, StringComparison.Ordinal)
                    .Replace($"\"parking\": \"{firstStand}\"", $"\"parking\": \"{secondStand}\"", StringComparison.Ordinal)
        );

    /// <summary>A parked neighbour sitting where <paramref name="subject"/> stands, so every one of its push targets grades blocked.</summary>
    private static AircraftState ParkedOnTopOf(AircraftState subject)
    {
        var blocker = new AircraftState
        {
            Callsign = "N9BLK",
            AircraftType = "B738",
            Position = subject.Position,
            TrueHeading = subject.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        blocker.Phases.Add(new AtParkingPhase());
        return blocker;
    }

    [Fact]
    public void AnswerTaxiOut_RetriesTwice_ThenGivesUp()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            15
        );
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiOutRule();
        double now = engine.Scenario!.ElapsedSeconds + AiPacing.ThinkMaxSeconds;
        rule.Evaluate(probe.Scope([aircraft], now - AiPacing.ThinkMaxSeconds));

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            rule.Evaluate(probe.Scope([aircraft], now));
            Assert.Equal(attempt, probe.Sink.Issued.Count);
            AiAircraftMemo memo = probe.Memos[AiTestFixture.Callsign];
            memo.Complete(success: false, now + 1);
            Assert.Equal(attempt, memo.Rejections);
            // Backed off: an evaluation inside the backoff issues nothing.
            rule.Evaluate(probe.Scope([aircraft], now + 2));
            Assert.Equal(attempt, probe.Sink.Issued.Count);
            now += 1 + (AiAircraftMemo.RetryBackoffSeconds * attempt);
        }

        Assert.True(probe.Memos[AiTestFixture.Callsign].GaveUp);
        rule.Evaluate(probe.Scope([aircraft], now + 1000));
        Assert.Equal(3, probe.Sink.Issued.Count);
    }

    [Fact]
    public void RunwayCrossing_CombinedPosition_ClearsEachCrossingInTurn_NamingTheNearEnd_ThenReachesTheDepartureRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        var crossings = route.HoldShortPoints.Where(h => h.Reason == HoldShortReason.RunwayCrossing).ToList();
        Assert.Equal(2, crossings.Count);
        var probe = new RuleProbe(engine, ground);
        var rule = new RunwayCrossingRule();
        var issuedAt = new List<(string Canonical, int? PendingNode, bool FirstBarCleared)>();

        for (
            int t = 0;
            t < 900 && aircraft.Phases?.CurrentPhase is not HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };
            t++
        )
        {
            engine.TickOneSecond();
            AirportGroundLayout? layout = engine.ResolveGroundLayout(aircraft);
            rule.Evaluate(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds));
            foreach (AiCommandRequest? request in probe.Sink.Issued.Skip(issuedAt.Count).ToList())
            {
                PendingHoldShort? pending = TaxiRouteProgress.NextUnclearedCrossing(aircraft, layout);
                Assert.NotNull(pending);
                Assert.True(
                    pending.DistanceFt <= RunwayCrossingRule.PreClearDistanceFt,
                    $"issued {request.Canonical} {pending.DistanceFt:F0} ft early"
                );
                Assert.Equal(
                    $"CROSS {TaxiRouteProgress.CrossingEnd(aircraft, pending.Point.TargetName!, layout, engine.Scenario.ActiveRunways)}",
                    request.Canonical
                );
                issuedAt.Add((request.Canonical, pending.Point.NodeId, crossings[0].IsCleared));
                Assert.True(engine.SendCommand(AiTestFixture.Callsign, request.Canonical).Success, request.Canonical);
                probe.Memos[AiTestFixture.Callsign].Complete(success: true, engine.Scenario.ElapsedSeconds);
            }
        }

        Assert.Equal(2, issuedAt.Count);
        Assert.Equal(crossings[0].NodeId, issuedAt[0].PendingNode);
        Assert.Equal(crossings[1].NodeId, issuedAt[1].PendingNode);
        Assert.False(issuedAt[0].FirstBarCleared);
        // One crossing at a time (7110.65 §3-7-2.a.3): the second is cleared only after the first bar was.
        Assert.True(issuedAt[1].FirstBarCleared);
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(GroundIntent.None, probe.Memos[AiTestFixture.Callsign].Intent);
    }

    /// <summary>
    /// The room lists only the far end of the first runway crossed (the end away from its bar) as active: the Ground brain's
    /// CROSS names that active end, not the end nearest the aircraft.
    /// </summary>
    [Fact]
    public void RunwayCrossing_ActiveEndListed_CrossNamesTheActiveEnd()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        HoldShortPoint first = aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.First(h => h.Reason == HoldShortReason.RunwayCrossing);
        string nearBar = RunwayCrossingEnd.SpokenFrom(layout.Nodes[first.NodeId].Position, first.TargetName!, layout, ActiveRunways.Empty);
        string farEnd = RunwayIdentifier.ToDisplayDesignator(new RunwayIdentifier(nearBar).End2);
        engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With(layout.AirportId, [new ActiveRunway(farEnd, ActiveRunwayUse.Both)]);
        var probe = new RuleProbe(engine, ground);
        var rule = new RunwayCrossingRule();

        for (int t = 0; (t < 900) && (probe.Sink.Issued.Count == 0); t++)
        {
            engine.TickOneSecond();
            rule.Evaluate(probe.Scope([aircraft], engine.Scenario.ElapsedSeconds));
        }

        AiCommandRequest request = Assert.Single(probe.Sink.Issued);
        Assert.Equal($"CROSS {farEnd}", request.Canonical);
    }

    [Fact]
    public void RunwayCrossing_NeverNamesTheDepartureRunwayBar()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 300);
        Assert.Equal(HoldShortReason.DestinationRunway, ((HoldingShortPhase)aircraft.Phases!.CurrentPhase!).HoldShort.Reason);
        var probe = new RuleProbe(engine, ground);

        // The departure bar is Local's; the crossing rule has nothing to clear. (The engine would accept a CROSS here and
        // taxi the aircraft across its own departure runway — the trap the rule must never fall into.)
        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(aircraft, engine.ResolveGroundLayout(aircraft)));
        new RunwayCrossingRule().Evaluate(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds + 100));
        Assert.Empty(probe.Sink.Issued);
    }

    [Fact]
    public void RunwayCrossingGate_ArrivalInsideTheFinalGateBlocks_BeyondItDoesNot()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        foreach ((double distanceNm, bool expectClear) in new[] { (1.5, false), (6.0, true) })
        {
            SimulationEngine engine = AiTestFixture.Load(
                TwoAircraftOnFinalTemplate.Replace("DISTANCE", distanceNm.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                _zoa,
                7,
                [ground]
            );
            AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
            AircraftState arrival = engine.FindAircraft("N2FL")!;
            AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
            RunwayInfo? pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"));
            Assert.NotNull(pavement);

            bool clear = RunwayCrossingGate.IsClear(crosser, pavement, [crosser, arrival], new CrossingSite(layout, null, null), out string? reason);

            Assert.Equal(expectClear, clear);
            if (!expectClear)
            {
                Assert.Contains("N2FL", reason);
            }

            // The same geometry two miles up is an overflight, not an arrival: a departed jet climbing out over the
            // field must not close the runway to crossings.
            AircraftState overflight = AiTestFixture.Airborne(
                "SWA919",
                arrival.Position.Lat,
                arrival.Position.Lon,
                pavement.AirportElevationFt + 10_000
            );
            overflight.TrueHeading = arrival.TrueHeading;
            Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, overflight], new CrossingSite(layout, null, null), out _));
        }
    }

    [Fact]
    public void RunwayCrossingGate_FoulerPastTheBar_DoesNotCloseTheCrossing()
    {
        // The crossing gate is physical: an aircraft held with its nose over a 28R hold line is off the pavement, and the
        // ground-conflict detector, not the gate, keeps the crosser clear of it.
        if ((_zoa is null) || (RunwayBarFixture.RunwayBar("KOAK", "28R") is not { } oak))
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        AircraftState fouler = RunwayOccupancyTests.SquareToTheMarking(oak.Runway, oak.Bar, "B738", facingRunway: true, 30.0, alongFt: 0);
        fouler.Phases = new PhaseList();
        fouler.Phases.Add(new TaxiingPhase());
        fouler.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        fouler.Ground.Hold = HoldDirective.HoldPosition;
        RunwayInfo end = RunwayOccupancy.AlignedEnd(fouler.TrueTrack.Degrees, pavement);
        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(fouler, end, layout)?.Kind);

        Assert.True(
            RunwayCrossingGate.IsClear(crosser, pavement, [crosser, fouler], new CrossingSite(layout, null, null), out string? reason),
            reason
        );
    }

    [Fact]
    public void RunwayCrossingGate_LandingAndRolloutBlock_AHoldOnTheCrosserBlocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CLAND").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);

        AircraftState arrival = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.IsOnGround, 200);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, arrival], new CrossingSite(layout, null, null), out string? rollout));
        Assert.Contains("N2FL", rollout);

        arrival = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 300);
        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, arrival], new CrossingSite(layout, null, null), out _));

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "HOLD").Success);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, arrival], new CrossingSite(layout, null, null), out string? held));
        Assert.Contains("hold", held);
    }

    [Fact]
    public void RunwayCrossing_WithLocalStaffed_AsksOnceOnTheTerminal_ThenTimesOut()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground, tower]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing },
            400
        );
        aircraft.PendingWarnings.Clear();
        var probe = new RuleProbe(engine, ground, tower);
        var rule = new RunwayCrossingRule();
        double now = engine.Scenario!.ElapsedSeconds;
        // No list is named: unknown, so Local is asked.
        Assert.Empty(engine.Scenario.ActiveRunways.For("OAK"));

        // The request is a transmission: it waits for the think time like any other.
        rule.Evaluate(probe.Scope([aircraft], now));
        Assert.Empty(aircraft.PendingWarnings);
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        Assert.Empty(probe.Sink.Issued);
        string line = Assert.Single(aircraft.PendingWarnings);
        Assert.StartsWith("[AI-COORD] OAK_GND requests cross runway ", line);
        Assert.Contains(" at B for ", line);
        Assert.EndsWith($" for {AiTestFixture.Callsign}", line);
        Assert.Equal(GroundIntent.CrossingRequested, probe.Memos[AiTestFixture.Callsign].Intent);
        Assert.Empty(engine.Scenario.AiAnomalies.Drain());

        // Past the timeout: the anomaly opens and Ground asks again rather than going silent.
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds + RunwayCrossingRule.CoordinationTimeoutSeconds));
        AiAnomalyEvent opened = Assert.Single(engine.Scenario.AiAnomalies.Drain());
        Assert.Equal(AiAnomalyKind.CoordinationTimeout, opened.Kind);
        Assert.Equal(AiTestFixture.Callsign, opened.SubjectKey);
        Assert.Equal(2, aircraft.PendingWarnings.Count);

        // The human clears it: the request is satisfied and the episode closes.
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is not HoldingShortPhase, 30);
        rule.Evaluate(probe.Scope([aircraft], engine.Scenario.ElapsedSeconds));
        IReadOnlyList<AiAnomalyEvent> closed = engine.Scenario.AiAnomalies.Drain();
        Assert.Contains(closed, e => e.Kind == AiAnomalyKind.CoordinationTimeout && e.Event == AiAnomalyEventKind.Closed);
    }

    [Fact]
    public void RunwayCrossing_InactiveRunway_LocalStaffed_CrossesWithoutAsking()
    {
        if (_zoa is null)
        {
            return;
        }

        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, []);
        EvaluateThinking(stage);

        AiCommandRequest request = Assert.Single(stage.Probe.Sink.Issued);
        Assert.Equal("CROSS 28R", request.Canonical);
        Assert.Equal("runway 28R inactive, Local not asked; clear (no traffic); cross at B", request.Intent.Rationale);
        Assert.Empty(stage.Aircraft.PendingWarnings);
        stage.Rule.Evaluate(
            stage.Probe.Scope([stage.Aircraft], stage.Now + AiPacing.ThinkMaxSeconds + RunwayCrossingRule.CoordinationTimeoutSeconds)
        );
        Assert.Empty(stage.Aircraft.PendingWarnings);
        Assert.DoesNotContain(stage.Engine.Scenario!.AiAnomalies.Drain(), e => e.Kind == AiAnomalyKind.CoordinationTimeout);
    }

    [Fact]
    public void RunwayCrossing_ListedRunway_LocalStaffed_StillAsks()
    {
        if (_zoa is null)
        {
            return;
        }

        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, []);
        ListActiveRunways(stage.Engine, stage.Layout, "30", CrossedEnd(stage));
        EvaluateThinking(stage);

        AssertAskedLocal(stage);
    }

    [Fact]
    public void RunwayCrossing_UnlistedRunwayInUseForDeparture_LocalStaffed_StillAsks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        AircraftState departure = other.FindAircraft("N2FL")!;
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [departure]);
        EvaluateThinking(stage);

        AssertAskedLocal(stage);
    }

    [Fact]
    public void RunwayCrossing_UnlistedRunwayInUseForLanding_LocalStaffed_StillAsks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "6.0"), _zoa, 7, [ground]);
        AircraftState arrival = other.FindAircraft("N2FL")!;
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [arrival]);
        EvaluateThinking(stage);

        AssertAskedLocal(stage);
    }

    [Fact]
    public void RunwayCrossing_InactiveRunwayButOccupied_HoldsWithoutAsking()
    {
        if (_zoa is null)
        {
            return;
        }

        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, []);
        AircraftState occupant = OccupantOnCenterline(stage);
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        Assert.False(
            RunwayCrossingGate.IsClear(stage.Aircraft, pavement, [stage.Aircraft, occupant], new CrossingSite(stage.Layout, null, null), out _)
        );
        stage.Others.Add(occupant);
        EvaluateThinking(stage);

        Assert.Empty(stage.Probe.Sink.Issued);
        Assert.Empty(stage.Aircraft.PendingWarnings);
    }

    [Fact]
    public void RunwayCrossing_UnlistedRunwayUsedByADepartureNowClimbingAway_CrossesWithoutAsking()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        Assert.True(other.SendCommand("N2FL", "CTO").Success);
        AircraftState departure = AiTestFixture.TickUntil(other, "N2FL", ac => ac.Phases?.CurrentPhase is InitialClimbPhase, 200);
        Assert.False(departure.IsOnGround);
        Assert.True(departure.Phases!.AssignedRunway!.Id.Contains("28R"));
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [departure]);
        EvaluateThinking(stage);

        AiCommandRequest request = Assert.Single(stage.Probe.Sink.Issued);
        Assert.Equal("CROSS 28R", request.Canonical);
        Assert.Empty(stage.Aircraft.PendingWarnings);
    }

    [Fact]
    public void RunwayCrossing_UnlistedRunwayWithALandedArrivalHoldingAfterExit_CrossesWithoutAsking()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(other.SendCommand("N2FL", "CLAND").Success);
        AircraftState arrival = AiTestFixture.TickUntil(other, "N2FL", ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 500);
        Assert.True(arrival.Phases!.AssignedRunway!.Id.Contains("28R"));
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [arrival]);
        EvaluateThinking(stage);

        AiCommandRequest request = Assert.Single(stage.Probe.Sink.Issued);
        Assert.Equal("CROSS 28R", request.Canonical);
        Assert.Empty(stage.Aircraft.PendingWarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RunwayCrossing_UnlistedRunwayNamedOnlyByAnArrivalsClearance_StillAsks(bool approachOnly)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "6.0"), _zoa, 7, [ground]);
        AircraftState arrival = other.FindAircraft("N2FL")!;
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [arrival]);
        TrueHeading course = arrival.Phases!.AssignedRunway!.TrueHeading;
        arrival.Phases.AssignedRunway = null;
        arrival.Phases.DepartureRunway = null;
        arrival.Phases.ClearedRunwayId = approachOnly ? null : CrossedEnd(stage);
        arrival.Phases.ActiveApproach = approachOnly
            ? new ApproachClearance
            {
                ApproachId = "R28R",
                AirportCode = "OAK",
                RunwayId = CrossedEnd(stage),
                FinalApproachCourse = course,
                TransitionName = null,
            }
            : null;
        EvaluateThinking(stage);

        AssertAskedLocal(stage);
    }

    [Fact]
    public void RunwayCrossing_RequestedCrossing_StaysWithLocalWhenTheRunwayTurnsInactive()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine other = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "6.0"), _zoa, 7, [ground]);
        InactiveCrossingStage stage = StageInactiveCrossing(_zoa, [other.FindAircraft("N2FL")!]);
        EvaluateThinking(stage);
        AssertAskedLocal(stage);

        stage.Others.Clear();
        double asked = stage.Now + AiPacing.ThinkMaxSeconds;
        stage.Rule.Evaluate(stage.Probe.Scope([stage.Aircraft], asked + 30));
        stage.Rule.Evaluate(stage.Probe.Scope([stage.Aircraft], asked + 30 + AiPacing.ThinkMaxSeconds));
        Assert.Empty(stage.Probe.Sink.Issued);
        Assert.Single(stage.Aircraft.PendingWarnings);

        stage.Rule.Evaluate(stage.Probe.Scope([stage.Aircraft], asked + RunwayCrossingRule.CoordinationTimeoutSeconds));
        Assert.Empty(stage.Probe.Sink.Issued);
        Assert.Equal(2, stage.Aircraft.PendingWarnings.Count);
        Assert.Contains(stage.Engine.Scenario!.AiAnomalies.Drain(), e => e.Kind == AiAnomalyKind.CoordinationTimeout);
    }

    /// <summary>
    /// A C172 held short of the first runway on its way to 30, with Ground and Local staffed and runway 30 the only active
    /// runway listed.
    /// </summary>
    private sealed record InactiveCrossingStage(
        SimulationEngine Engine,
        AircraftState Aircraft,
        AirportGroundLayout Layout,
        HoldShortPoint Bar,
        RuleProbe Probe,
        List<AircraftState> Others
    )
    {
        public RunwayCrossingRule Rule { get; } = new();

        public double Now { get; } = Engine.Scenario!.ElapsedSeconds;
    }

    /// <summary>The first crossed runway's end nearest the aircraft's bar.</summary>
    private static string CrossedEnd(InactiveCrossingStage stage) =>
        RunwayCrossingEnd.SpokenFrom(stage.Layout.Nodes[stage.Bar.NodeId].Position, stage.Bar.TargetName!, stage.Layout, ActiveRunways.Empty);

    private static void EvaluateThinking(InactiveCrossingStage stage)
    {
        stage.Rule.Evaluate(stage.Probe.Scope([stage.Aircraft, .. stage.Others], stage.Now));
        stage.Rule.Evaluate(stage.Probe.Scope([stage.Aircraft, .. stage.Others], stage.Now + AiPacing.ThinkMaxSeconds));
    }

    private static InactiveCrossingStage StageInactiveCrossing(ArtccConfigRoot zoa, List<AircraftState> others)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [ground, tower]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing },
            400
        );
        aircraft.PendingWarnings.Clear();
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        HoldShortPoint bar = aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.First(h => h.Reason == HoldShortReason.RunwayCrossing);
        ListActiveRunways(engine, layout, "30");
        return new InactiveCrossingStage(engine, aircraft, layout, bar, new RuleProbe(engine, ground, tower), others);
    }

    private static void ListActiveRunways(SimulationEngine engine, AirportGroundLayout layout, params string[] ends) =>
        engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With(
            layout.AirportId,
            [.. ends.Select(end => new ActiveRunway(end, ActiveRunwayUse.Both))]
        );

    private static void AssertAskedLocal(InactiveCrossingStage stage)
    {
        Assert.Empty(stage.Probe.Sink.Issued);
        string line = Assert.Single(stage.Aircraft.PendingWarnings);
        Assert.StartsWith("[AI-COORD] OAK_GND requests cross runway ", line);
        Assert.EndsWith($" for {AiTestFixture.Callsign}", line);
    }

    /// <summary>A held C172 standing on the crossed runway's centreline abeam the bar, with no runway of its own.</summary>
    private static AircraftState OccupantOnCenterline(InactiveCrossingStage stage)
    {
        RunwayInfo runway = FollowTestHelpers.Oak(CrossedEnd(stage));
        LatLon bar = stage.Layout.Nodes[stage.Bar.NodeId].Position;
        var occupant = new AircraftState
        {
            Callsign = "N9OC",
            AircraftType = "C172",
            Position = GeoMath.FootOfPerpendicular(bar, new LatLon(runway.Lat1, runway.Lon1), new LatLon(runway.Lat2, runway.Lon2)).Foot,
            TrueHeading = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        occupant.Ground.Layout = stage.Layout;
        occupant.Ground.Hold = HoldDirective.HoldPosition;
        occupant.Phases.Add(new TaxiingPhase());
        occupant.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return occupant;
    }

    [Fact]
    public void HandToLocal_TransfersShortOfTheDepartureRunway_WithNoCrossingAhead()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.Load(
            AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\""),
            _zoa,
            7,
            [ground, tower]
        );
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.DoesNotContain(aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints, h => h.Reason == HoldShortReason.RunwayCrossing);
        var probe = new RuleProbe(engine, ground, tower);
        var rule = new HandToLocalRule();
        double? distanceAtIssue = null;
        bool wasTaxiing = false;

        for (int t = 0; t < 400 && probe.Sink.Issued.Count == 0; t++)
        {
            engine.TickOneSecond();
            AirportGroundLayout? layout = engine.ResolveGroundLayout(aircraft);
            double? before = TaxiRouteProgress.DistanceToDestinationBarFt(aircraft, layout);
            rule.Evaluate(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds));
            if (probe.Sink.Issued.Count > 0)
            {
                distanceAtIssue = before;
                wasTaxiing = aircraft.Phases?.CurrentPhase is TaxiingPhase;
            }
        }

        AiCommandRequest request = Assert.Single(probe.Sink.Issued);
        Assert.Equal("CT OAK_TWR", request.Canonical);
        Assert.True(wasTaxiing);
        Assert.NotNull(distanceAtIssue);
        Assert.InRange(distanceAtIssue.Value, 0, HandToLocalRule.HandoffDistanceFt);
        Assert.Equal(GroundIntent.HandedToLocal, probe.Memos[AiTestFixture.Callsign].Intent);

        // Once handed off, never again for this aircraft.
        probe.Memos[AiTestFixture.Callsign].Complete(success: true, engine.Scenario!.ElapsedSeconds);
        rule.Evaluate(probe.Scope([aircraft], engine.Scenario.ElapsedSeconds + 30));
        Assert.Single(probe.Sink.Issued);
    }

    [Fact]
    public void HandToLocal_WaitsWhileACrossingIsStillAhead()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground, tower]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        var probe = new RuleProbe(engine, ground, tower);
        var rule = new HandToLocalRule();

        // Nobody clears the crossings: the aircraft stops at the first bar and Ground never transfers it.
        for (int t = 0; t < 300; t++)
        {
            engine.TickOneSecond();
            rule.Evaluate(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds));
        }

        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Empty(probe.Sink.Issued);
    }

    [Fact]
    public void HandToLocal_TransfersNothingInACombinedCab()
    {
        if (_zoa is null)
        {
            return;
        }

        // Nobody holds Local: Ground works the runway itself and there is no tower to send the pilot to (7110.65 §2-1-17.a).
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(
            AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\""),
            _zoa,
            7,
            [ground]
        );
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        var probe = new RuleProbe(engine, ground);
        var rule = new HandToLocalRule();

        for (int t = 0; t < 400 && aircraft.Phases?.CurrentPhase is not HoldingShortPhase; t++)
        {
            engine.TickOneSecond();
            rule.Evaluate(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds));
        }

        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Empty(probe.Sink.Issued);
    }

    [Fact]
    public void RunwayCrossingGate_AGoAroundOverTheRunwayBlocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "GA").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);

        // Climbing down the runway: invisible to the on-final test, a runway user all the same (7110.65 §3-7-2.a.7.1).
        AircraftState goingAround = AiTestFixture.TickUntil(engine, "N2FL", ac => RunwayOccupancy.IsWithinPavement(ac.Position, pavement), 240);
        Assert.False(goingAround.IsOnGround);
        Assert.InRange(goingAround.Altitude - pavement.AirportElevationFt, 0, RunwayCrossingGate.OverRunwayMaxAglFt);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, goingAround], new CrossingSite(layout, null, null), out string? reason));
        Assert.Contains("over runway", reason);
    }

    [Fact]
    public void RunwayCrossingGate_GoAroundPastTheCrossingPoint_ReleasesTheGate()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        // Runway heading and an altitude high enough to keep the go-around phase through the mid-field crossing.
        Assert.True(engine.SendCommand("N2FL", "GA RH 30").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState goingAround = AiTestFixture.TickUntil(
            engine,
            "N2FL",
            ac =>
            {
                TrueHeading heading = ac.Phases!.AssignedRunway!.TrueHeading;
                return (ac.Phases.CurrentPhase is GoAroundPhase) && (GeoMath.AlongTrackDistanceNm(ac.Position, point, heading) >= PastPointNm);
            },
            300
        );
        // Still tracking the runway: the release is the past-the-point one, not the turn-away one.
        Assert.InRange(
            GeoMath.AbsBearingDifference(goingAround.TrueTrack.Degrees, goingAround.Phases!.AssignedRunway!.TrueHeading.Degrees),
            0.0,
            RunwayOccupancy.OnFinalTrackToleranceDeg
        );

        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, goingAround], site, out string? reason), reason);
    }

    [Fact]
    public void RunwayCrossingGate_TakeoffRollPastTheCrossingPoint_ReleasesTheGate()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState rolling = AiTestFixture.TickUntil(
            engine,
            "N2FL",
            ac =>
            {
                TrueHeading heading = ac.Phases!.AssignedRunway!.TrueHeading;
                return (ac.Phases.CurrentPhase is TakeoffPhase)
                    && ac.IsOnGround
                    && (GeoMath.AlongTrackDistanceNm(ac.Position, point, heading) >= PastPointNm);
            },
            120
        );
        Assert.IsType<TakeoffPhase>(rolling.Phases?.CurrentPhase);

        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? reason), reason);
    }

    [Fact]
    public void RunwayCrossingGate_DepartureTurnedAwayBeforeThePoint_ReleasesTheGate()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("C172", "28R"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState climbing = AiTestFixture.TickUntil(
            engine,
            "N2FL",
            ac =>
            {
                TrueHeading heading = ac.Phases!.AssignedRunway!.TrueHeading;
                return (ac.Phases.CurrentPhase is TakeoffPhase)
                    && !ac.IsOnGround
                    && (GeoMath.AlongTrackDistanceNm(ac.Position, point, heading) < 0.0);
            },
            120
        );
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, climbing], site, out string? alignedReason));
        Assert.Contains("N2FL", alignedReason);

        // Seen turning away: an airborne departure more than 30° off its runway track, still short of the crossing point.
        TrueHeading runwayHeading = climbing.Phases!.AssignedRunway!.TrueHeading;
        LatLon threshold = LandingThreshold.Resolve(climbing.Phases.AssignedRunway, layout);
        double crossTrackNm = GeoMath.SignedCrossTrackDistanceNm(climbing.Position, threshold, runwayHeading);
        double turnDeg = (crossTrackNm < 0.0) ? -45.0 : 45.0;
        climbing.TrueHeading = new TrueHeading(runwayHeading.Degrees + turnDeg);
        climbing.TrueTrack = climbing.TrueHeading;
        Assert.True(GeoMath.AbsBearingDifference(climbing.TrueTrack.Degrees, runwayHeading.Degrees) > RunwayOccupancy.OnFinalTrackToleranceDeg);
        Assert.True(GeoMath.AlongTrackDistanceNm(climbing.Position, threshold, runwayHeading) > 0.0);

        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, climbing], site, out string? reason), reason);
    }

    [Fact]
    public void RunwayCrossingGate_GoAroundShortOfTheCrossingPoint_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "GA").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState goingAround = AiTestFixture.TickUntil(engine, "N2FL", ac => RunwayOccupancy.IsWithinPavement(ac.Position, pavement), 240);
        Assert.False(goingAround.IsOnGround);
        Assert.True(GeoMath.AlongTrackDistanceNm(goingAround.Position, point, goingAround.Phases!.AssignedRunway!.TrueHeading) < 0.0);

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, goingAround], site, out string? reason));
        Assert.Contains("over runway", reason);
    }

    [Fact]
    public void RunwayCrossingGate_AirborneLanderPastTheCrossingPoint_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CLAND").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState lander = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is LandingPhase, 240);
        Assert.IsType<LandingPhase>(lander.Phases?.CurrentPhase);
        // A landing aircraft airborne past the crossing point: it has not completed its landing roll and may still go around.
        TrueHeading heading = lander.Phases!.AssignedRunway!.TrueHeading;
        lander.Position = GeoMath.ProjectPoint(point, heading, PastPointNm);
        lander.Altitude = pavement.AirportElevationFt + 100;
        lander.IsOnGround = false;

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, lander], site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void RunwayCrossingGate_GoAroundBegunOnBaseBeforeTheThreshold_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);
        RunwayInfo runway28R = FollowTestHelpers.Oak("28R");
        LatLon threshold = LandingThreshold.Resolve(runway28R, layout);
        LatLon finalPoint = GeoMath.ProjectPoint(threshold, runway28R.TrueHeading.ToReciprocal(), 1.5);
        LatLon basePoint = GeoMath.ProjectPoint(finalPoint, new TrueHeading(runway28R.TrueHeading.Degrees + 90.0), 1.0);
        AircraftState onBase = FollowTestHelpers.MakeVfr(
            "N2FL",
            basePoint,
            new TrueHeading(runway28R.TrueHeading.Degrees - 90.0),
            runway28R.ElevationFt + 1000
        );
        onBase.AirportId = "OAK";
        onBase.Ground.Layout = layout;
        FollowTestHelpers.PutOnCircuit(onBase, runway28R, PatternEntryLeg.Base);
        Assert.IsType<BasePhase>(onBase.Phases?.CurrentPhase);
        engine.World.AddAircraft(onBase);

        Assert.True(engine.SendCommand("N2FL", "GA").Success);
        AircraftState goingAround = engine.FindAircraft("N2FL")!;
        Assert.IsType<GoAroundPhase>(goingAround.Phases?.CurrentPhase);
        Assert.True(GeoMath.AlongTrackDistanceNm(goingAround.Position, threshold, runway28R.TrueHeading) < 0.0);
        Assert.True(GeoMath.AlongTrackDistanceNm(goingAround.Position, point, runway28R.TrueHeading) < 0.0);

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, goingAround], site, out string? reason));
        Assert.Contains("over runway", reason);
    }

    [Fact]
    public void RunwayCrossingGate_GoAroundTurningBackOntoTheRunway_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "GA RH 30").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);
        RunwayInfo runway28R = FollowTestHelpers.Oak("28R");
        TrueHeading heading = runway28R.TrueHeading;
        LatLon threshold = LandingThreshold.Resolve(runway28R, layout);

        AircraftState goingAround = AiTestFixture.TickUntil(
            engine,
            "N2FL",
            ac => (ac.Phases?.CurrentPhase is GoAroundPhase) && (GeoMath.AlongTrackDistanceNm(ac.Position, threshold, heading) > PastPointNm),
            240
        );
        // Downrange of the threshold but short of the point, off the right of the axis and turning back toward it.
        Assert.True(GeoMath.AlongTrackDistanceNm(goingAround.Position, point, heading) < 0.0);
        goingAround.Position = GeoMath.ProjectPoint(goingAround.Position, new TrueHeading(heading.Degrees + 90.0), PastPointNm);
        goingAround.TrueHeading = new TrueHeading(heading.Degrees - 45.0);
        goingAround.TrueTrack = goingAround.TrueHeading;
        Assert.True(GeoMath.SignedCrossTrackDistanceNm(goingAround.Position, threshold, heading) > 0.0);

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, goingAround], site, out string? reason));
        Assert.Contains("over runway", reason);
    }

    [Fact]
    public void RunwayCrossingGate_RetargetedLowApproachPastThePoint_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "LA").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState lowApproachAircraft = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is LowApproachPhase, 240);
        LowApproachPhase lowApproach = Assert.IsType<LowApproachPhase>(lowApproachAircraft.Phases?.CurrentPhase);
        Assert.False(lowApproach.RetargetsToDifferentRunway);
        RunwayInfo otherRunway = FollowTestHelpers.Oak("28L");
        lowApproach.EnableRetargetToDifferentRunway(otherRunway.ThresholdLatitude, otherRunway.ThresholdLongitude, otherRunway.TrueHeading, 0.5);
        Assert.True(lowApproach.RetargetsToDifferentRunway);

        // Past the crossing point over the runway: a plain low approach would release the gate here, but this one is a
        // lead-in to a landing on another runway.
        TrueHeading heading = lowApproachAircraft.Phases!.AssignedRunway!.TrueHeading;
        lowApproachAircraft.Position = GeoMath.ProjectPoint(point, heading, PastPointNm);
        lowApproachAircraft.Altitude = pavement.AirportElevationFt + 100;
        lowApproachAircraft.IsOnGround = false;
        Assert.True(GeoMath.AlongTrackDistanceNm(lowApproachAircraft.Position, point, heading) > 0.0);

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, lowApproachAircraft], site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void RunwayCrossingGate_TakeoffRollHalfALengthPastThePoint_Blocks()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(crosser);
        (CrossingSite site, LatLon point) = MidField28RCrossing(layout);

        AircraftState rolling = AiTestFixture.TickUntil(engine, "N2FL", ac => (ac.Phases?.CurrentPhase is TakeoffPhase) && ac.IsOnGround, 120);
        TrueHeading heading = rolling.Phases!.AssignedRunway!.TrueHeading;
        double halfLengthNm = (AircraftLength.ResolveFt(rolling.AircraftType) / 2.0) / GeoMath.FeetPerNm;
        rolling.Position = GeoMath.ProjectPoint(point, heading, halfLengthNm);

        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void RunwayCrossingGate_NearAndFarBars_FartherDownrangeBarDecides()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser) ?? throw new InvalidOperationException("KOAK layout missing");
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        GroundNode farBar = OakJCrossing.FarBarOnJ(layout);
        CrossingSite site = new(layout, entryBar.Position, farBar.Position);
        AircraftState rolling = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is TakeoffPhase, 120);
        RunwayInfo operatingEnd = rolling.Phases!.AssignedRunway!;
        TrueHeading heading = operatingEnd.TrueHeading;
        LatLon threshold = LandingThreshold.Resolve(operatingEnd, layout);
        double entryAlong = GeoMath.AlongTrackDistanceNm(entryBar.Position, threshold, heading);
        double farAlong = GeoMath.AlongTrackDistanceNm(farBar.Position, threshold, heading);
        double nearerAlong = Math.Min(entryAlong, farAlong);
        double fartherAlong = Math.Max(entryAlong, farAlong);
        double gapNm = fartherAlong - nearerAlong;
        Assert.True(gapNm > 0.0);
        double lengthNm = AircraftLength.ResolveFt(rolling.AircraftType) / GeoMath.FeetPerNm;
        double deltaNm = Math.Min(gapNm, lengthNm) / 2.0;

        // Farther-downrange bar's projection plus its own length minus a delta smaller than the bars' gap: blocks, though
        // it is well past the nearer-downrange bar's own release point.
        double blockAlongNm = fartherAlong + lengthNm - deltaNm;
        rolling.Position = GeoMath.ProjectPoint(threshold, heading, blockAlongNm);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? blocked));
        Assert.Contains("N2FL", blocked);

        // Swapping Near and Far changes nothing: the projection along the operating heading decides, not parameter order.
        CrossingSite swapped = new(layout, farBar.Position, entryBar.Position);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], swapped, out string? swappedBlocked));
        Assert.Contains("N2FL", swappedBlocked);

        // Past the farther-downrange bar by its own length (and a margin).
        double clearAlongNm = fartherAlong + lengthNm + (100.0 / GeoMath.FeetPerNm);
        rolling.Position = GeoMath.ProjectPoint(threshold, heading, clearAlongNm);
        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? reason), reason);
    }

    [Fact]
    public void RunwayCrossingGate_NearAndFarBars_ReciprocalHeadingPicksTheOtherBar()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "10L"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser) ?? throw new InvalidOperationException("KOAK layout missing");
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        GroundNode farBar = OakJCrossing.FarBarOnJ(layout);
        CrossingSite site = new(layout, entryBar.Position, farBar.Position);
        AircraftState rolling = AiTestFixture.TickUntil(engine, "N2FL", ac => (ac.Phases?.CurrentPhase is TakeoffPhase) && ac.IsOnGround, 120);
        RunwayInfo operatingEnd = rolling.Phases!.AssignedRunway!;
        Assert.Equal("10L", operatingEnd.Designator);
        TrueHeading heading = operatingEnd.TrueHeading;
        LatLon threshold = LandingThreshold.Resolve(operatingEnd, layout);
        double entryAlong = GeoMath.AlongTrackDistanceNm(entryBar.Position, threshold, heading);
        double farAlong = GeoMath.AlongTrackDistanceNm(farBar.Position, threshold, heading);
        RunwayInfo end28R = FollowTestHelpers.Oak("28R");
        LatLon threshold28R = LandingThreshold.Resolve(end28R, layout);
        bool entryFartherOn28R =
            GeoMath.AlongTrackDistanceNm(entryBar.Position, threshold28R, end28R.TrueHeading)
            > GeoMath.AlongTrackDistanceNm(farBar.Position, threshold28R, end28R.TrueHeading);
        Assert.NotEqual(entryFartherOn28R, entryAlong > farAlong);

        double nearerAlong = Math.Min(entryAlong, farAlong);
        double fartherAlong = Math.Max(entryAlong, farAlong);
        double gapNm = fartherAlong - nearerAlong;
        Assert.True(gapNm > 0.0);
        double lengthNm = AircraftLength.ResolveFt(rolling.AircraftType) / GeoMath.FeetPerNm;
        double deltaNm = Math.Min(gapNm, lengthNm) / 2.0;

        // Same construction on the reciprocal heading, where the other bar is the farther downrange one.
        rolling.Position = GeoMath.ProjectPoint(threshold, heading, fartherAlong + lengthNm - deltaNm);
        Assert.False(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? blocked));
        Assert.Contains("N2FL", blocked);

        rolling.Position = GeoMath.ProjectPoint(threshold, heading, fartherAlong + lengthNm + (100.0 / GeoMath.FeetPerNm));
        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, rolling], site, out string? reason), reason);
    }

    [Fact]
    public void RunwayCrossingRule_CrossingSite_RealJCrossingRouteCarriesTheFarBar()
    {
        if (_zoa is null)
        {
            return;
        }

        (AircraftState crosser, AirportGroundLayout layout, TaxiRoute _, HoldShortPoint bar) = RealJCrossingRouteAtOak(_zoa);
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        GroundNode farBar = OakJCrossing.FarBarOnJ(layout);
        Assert.Equal(entryBar.Id, bar.NodeId);

        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, bar, layout);

        Assert.Equal(entryBar.Position, site.Near!.Value);
        Assert.Equal(farBar.Position, site.Far!.Value);
    }

    [Fact]
    public void RunwayCrossingRule_CrossingSite_PendingBarNotAheadHasNoFarBar()
    {
        if (_zoa is null)
        {
            return;
        }

        (AircraftState crosser, AirportGroundLayout layout, TaxiRoute route, HoldShortPoint bar) = RealJCrossingRouteAtOak(_zoa);
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        int barIndex = route.SegmentIndexAhead(bar.NodeId);
        Assert.NotEqual(int.MaxValue, barIndex);

        route.CurrentSegmentIndex = barIndex + 1;
        Assert.Equal(int.MaxValue, route.SegmentIndexAhead(bar.NodeId));
        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, bar, layout);

        Assert.Equal(entryBar.Position, site.Near!.Value);
        Assert.Null(site.Far);
    }

    [Fact]
    public void RunwayCrossingRule_CrossingSite_FarBarBeyondTheReachHasNoFarBar()
    {
        if (_zoa is null)
        {
            return;
        }

        (AircraftState crosser, AirportGroundLayout layout, TaxiRoute _, HoldShortPoint bar) = RealJCrossingRouteAtOak(_zoa);
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        GroundNode farBar = OakJCrossing.FarBarOnJ(layout);
        GroundEdge nearEdge = entryBar.Edges.OfType<GroundEdge>().First(e => !e.IsRunwayCenterline);
        GroundEdge farEdge = farBar.Edges.OfType<GroundEdge>().First(e => !e.IsRunwayCenterline);
        (GroundNode towardH, GroundNode behind) = KoakTaxiwayC.LongEdgeWestOfH(layout);
        GroundEdge longEdge = towardH.Edges.OfType<GroundEdge>().First(e => e.MatchesTaxiway("C") && (e.OtherNode(towardH).Id == behind.Id));
        Assert.True(longEdge.DistanceNm * GeoMath.FeetPerNm > 1000.0);
        var stretched = new TaxiRoute
        {
            Segments =
            [
                new TaxiRouteSegment { TaxiwayName = nearEdge.TaxiwayName, Edge = nearEdge.Directed(nearEdge.OtherNode(entryBar), entryBar) },
                new TaxiRouteSegment { TaxiwayName = longEdge.TaxiwayName, Edge = longEdge.Directed(towardH, behind) },
                new TaxiRouteSegment { TaxiwayName = farEdge.TaxiwayName, Edge = farEdge.Directed(farEdge.OtherNode(farBar), farBar) },
            ],
            HoldShortPoints = [bar],
            CurrentSegmentIndex = 0,
        };
        crosser.Ground.AssignedTaxiRoute = stretched;

        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, bar, layout);

        Assert.Equal(entryBar.Position, site.Near!.Value);
        Assert.Null(site.Far);
    }

    [Fact]
    public void RunwayCrossing_CombinedPosition_WaitsForTheTakeoffRollPastTheGCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CTO").Success);
        AircraftState departure = engine.FindAircraft("N2FL")!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(departure) ?? throw new InvalidOperationException("KOAK layout missing");
        (AirportGroundLayout _, RunwayInfo _, GroundNode gBar) = Assert.NotNull(RunwayBarFixture.RunwayBar("KOAK", "28R", "G"));
        RunwayInfo runway28R = FollowTestHelpers.Oak("28R");
        AircraftState crosser = HoldingShortCrosser(gBar, runway28R, layout);
        var probe = new RuleProbe(engine, ground);
        var rule = new RunwayCrossingRule();
        TrueHeading heading = departure.Phases!.AssignedRunway!.TrueHeading;
        LatLon point = gBar.Position;

        // While the departure is still an explicit 0.1 nm short of the G crossing, Ground issues no CROSS.
        for (int t = 0; t < 120 && (GeoMath.AlongTrackDistanceNm(departure.Position, point, heading) < -ShortOfPointNm); t++)
        {
            engine.TickOneSecond();
            rule.Evaluate(probe.Scope([crosser, departure], engine.Scenario!.ElapsedSeconds));
        }

        Assert.Empty(probe.Sink.Issued);

        AiCommandRequest? issued = null;
        double issuedAlongNm = double.NaN;
        for (int t = 0; t < 120 && issued is null; t++)
        {
            engine.TickOneSecond();
            rule.Evaluate(probe.Scope([crosser, departure], engine.Scenario!.ElapsedSeconds));
            if (probe.Sink.Issued.Count > 0)
            {
                issued = Assert.Single(probe.Sink.Issued);
                issuedAlongNm = GeoMath.AlongTrackDistanceNm(departure.Position, point, heading);
            }
        }

        Assert.NotNull(issued);
        Assert.True(issuedAlongNm > 0.0, $"CROSS issued {issuedAlongNm:F3} nm before the G crossing");
        string expected = $"CROSS {TaxiRouteProgress.CrossingEnd(crosser, gBar.RunwayId!.Value.ToString(), layout, engine.Scenario!.ActiveRunways)}";
        Assert.Equal(expected, issued!.Canonical);
    }

    /// <summary>The mid-field 28R crossing at KOAK taxiway G: the bar's position from the real layout, for the gate's site.</summary>
    private static (CrossingSite Site, LatLon Point) MidField28RCrossing(AirportGroundLayout? layout)
    {
        (AirportGroundLayout _, RunwayInfo _, GroundNode bar) = Assert.NotNull(RunwayBarFixture.RunwayBar("KOAK", "28R", "G"));
        return (new CrossingSite(layout, bar.Position, null), bar.Position);
    }

    /// <summary>A crosser holding short at the runway crossing bar <paramref name="bar"/>, for the crossing rule.</summary>
    private static AircraftState HoldingShortCrosser(GroundNode bar, RunwayInfo runway, AirportGroundLayout layout)
    {
        var hold = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = bar.RunwayId!.Value.ToString(),
        };
        var crosser = new AircraftState
        {
            Callsign = "N9HS",
            AircraftType = "C172",
            Position = bar.Position,
            TrueHeading = runway.TrueHeading,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList { AssignedRunway = runway },
        };
        crosser.Ground.Layout = layout;
        var holdPhase = new HoldingShortPhase(hold, HoldShortArrival.HeldShort);
        crosser.Phases.Add(holdPhase);
        crosser.Phases.Start(CommandDispatcher.BuildMinimalContext(crosser, ActiveRunways.Empty, layout));
        return crosser;
    }

    /// <summary>
    /// A real KOAK taxi route across 28R on taxiway J: the parked C172 moved to J's approach node, issued
    /// <c>TAXI J CROSS 28R</c>, and the route's uncleared 28R crossing hold-short returned with the route.
    /// </summary>
    private static (AircraftState Crosser, AirportGroundLayout Layout, TaxiRoute Route, HoldShortPoint Bar) RealJCrossingRouteAtOak(
        ArtccConfigRoot zoa
    )
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(OnRunwayDepartureScenario("B738", "28R"), zoa, 7, [ground]);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser) ?? throw new InvalidOperationException("KOAK layout missing");
        RunwayInfo runway28R = FollowTestHelpers.Oak("28R");
        GroundNode start = OakJCrossing.ApproachNode(layout);
        GroundNode entryBar = OakJCrossing.EntryBarOnJ(layout);
        crosser.Position = start.Position;
        crosser.TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, entryBar.Position));
        crosser.Altitude = runway28R.ElevationFt;
        crosser.IndicatedAirspeed = 0;
        crosser.IsOnGround = true;
        crosser.Ground.Layout = layout;
        crosser.Phases = new PhaseList { AssignedRunway = runway28R };
        crosser.Phases.Add(new HoldingInPositionPhase());
        crosser.Phases.Start(CommandDispatcher.BuildMinimalContext(crosser, ActiveRunways.Empty, layout));
        CommandResult taxi = engine.SendCommand(crosser.Callsign, "TAXI J CROSS 28R");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = crosser.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException("TAXI J produced no route");
        HoldShortPoint bar = route.HoldShortPoints.First(h =>
            (h.Reason == HoldShortReason.RunwayCrossing) && (h.TargetName is { } target) && RunwayIdentifier.Parse(target).Contains("28R")
        );
        return (crosser, layout, route, bar);
    }

    private static string OnRunwayDepartureScenario(string departureType, string runway) =>
        $$"""
            {
              "id": "ai-crossing-departure",
              "name": "AI crossing at OAK with a departure on the runway",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "a1",
                  "aircraftId": "N152SP",
                  "aircraftType": "C172",
                  "transponderMode": "C",
                  "startingConditions": { "type": "Parking", "parking": "SIG1" },
                  "flightplan": {
                    "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                    "route": "", "remarks": "", "aircraftType": "C172"
                  }
                },
                {
                  "id": "a2",
                  "aircraftId": "N2FL",
                  "aircraftType": "{{departureType}}",
                  "transponderMode": "C",
                  "startingConditions": { "type": "OnRunway", "runway": "{{runway}}" },
                  "flightplan": {
                    "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                    "route": "", "remarks": "", "aircraftType": "{{departureType}}"
                  }
                }
              ]
            }
            """;

    [Fact]
    public void AnswerTaxiIn_TaxiesTheArrivalToTheParkingItAskedFor_OrRepicksATakenOne()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, ParkingName: not null },
            500
        );
        string requested = aircraft.PendingPilotRequest!.ParkingName!;
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiInRule();
        double now = engine.Scenario!.ElapsedSeconds;

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        AiCommandRequest request = Assert.Single(probe.Sink.Issued);
        Assert.Equal($"TAXIAUTO @{requested}", request.Canonical);
        Assert.Equal(GroundIntent.TaxiInIssued, probe.Memos[AiTestFixture.Callsign].Intent);

        // The same request with the spot now claimed by someone else: the pilot's next choice instead.
        var claimant = new AircraftState
        {
            Callsign = "N9CL",
            AircraftType = "C172",
            IsOnGround = true,
            Position = aircraft.Position,
            AirportId = "OAK",
            PendingPilotRequest = new PilotPendingRequest
            {
                Kind = PilotPendingRequestKind.Taxi,
                FirstRequestedAtSeconds = now,
                LastPilotLine = "",
                LastPilotLineTts = "",
                ParkingName = requested,
            },
        };
        var fresh = new RuleProbe(engine, ground);
        rule.Evaluate(fresh.Scope([aircraft, claimant], now + 100));
        rule.Evaluate(fresh.Scope([aircraft, claimant], now + 100 + AiPacing.ThinkMaxSeconds));
        AiCommandRequest repicked = Assert.Single(fresh.Sink.Issued);
        Assert.StartsWith("TAXIAUTO @", repicked.Canonical);
        Assert.NotEqual(request.Canonical, repicked.Canonical);
        Assert.Contains("is taken", repicked.Intent.Rationale);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, repicked.Canonical).Success);
    }

    /// <summary>
    /// A taxi-in request that names no parking (a GA arrival whose pool is empty) is left for the instructor: the taxi-in
    /// rule has no spot to send it to, and the taxi-out rule must not read the missing name as a departure's ready-to-taxi
    /// call, even from holding in position, where both kinds of call are made.
    /// </summary>
    [Fact]
    public void AnUnnamedTaxiInRequest_IsAnsweredByNeitherTaxiRule()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, engine.ResolveGroundLayout(aircraft)));
        double now = engine.Scenario!.ElapsedSeconds;
        var line = new PilotSpeechText("Oakland Ground, clear of runway 28R at W, taxi to parking.", "…");

        // The same aircraft with a departure's ready-to-taxi request is the taxi-out rule's, so the setup qualifies.
        PilotRequestTracker.RecordRequest(aircraft, PilotPendingRequestKind.Taxi, now, line, PilotRequestContext.Facility("Oakland Ground"));
        Assert.True(AnswerTaxiOutRule.Applies(aircraft));

        PilotRequestTracker.RecordRequest(aircraft, PilotPendingRequestKind.Taxi, now, line, PilotRequestContext.TaxiIn("Oakland Ground", null));
        Assert.False(AnswerTaxiOutRule.Applies(aircraft));
        Assert.False(AnswerTaxiInRule.Applies(aircraft));

        var probe = new RuleProbe(engine, ground);
        IDecisionRule[] rules = [new AnswerTaxiInRule(), new AnswerTaxiOutRule()];
        foreach (IDecisionRule rule in rules)
        {
            rule.Evaluate(probe.Scope([aircraft], now));
            rule.Evaluate(probe.Scope([aircraft], now + AiPacing.ThinkMaxSeconds));
        }

        Assert.Empty(probe.Sink.Issued);
        Assert.True(aircraft.PendingPilotRequest!.IsOpen);
    }

    /// <summary>Everything one rule needs to run alone: a recording sink, one pacing, one memo table, and scopes at chosen times.</summary>
    private sealed class RuleProbe(SimulationEngine engine, params AiPositionConfig[] staffed)
    {
        public RecordingAiCommandSink Sink { get; } = new();

        public Dictionary<string, AiAircraftMemo> Memos { get; } = new(StringComparer.Ordinal);

        /// <summary>The one wait graph every scope of the probe shares, as the brain's does.</summary>
        public GroundWaitGraph Waits { get; } = new();

        /// <summary>The aircraft a test evaluates over, when it keeps one list for every evaluation.</summary>
        public List<AircraftState> World { get; init; } = [];

        private readonly AiPacing _pacing = new();

        public AiRuleScope Scope(IReadOnlyList<AircraftState> aircraft, double now)
        {
            _pacing.BeginTick();
            AiTickContext context = AiTestFixture.Context(engine, aircraft, staffed, now, [], Sink);
            return new AiRuleScope
            {
                Tick = context,
                Position = staffed[0],
                Jurisdiction = context.View.Jurisdiction(staffed[0]),
                Memos = Memos,
                Pacing = _pacing,
                Waits = Waits,
            };
        }
    }

    /// <summary>
    /// The Ground brain's full pass over a test's world, tick after tick (every rule's begin, each queue entry served by its
    /// rule, every rule's end), the engine run up to each pass's time first so the aircraft in it move. A standby is dispatched
    /// to the engine as the host would, and settles on its memo <paramref name="standbySettlesAfterSeconds"/> after it was said;
    /// every other command is dispatched as the AI position dispatches it (a push or a taxi starts after the pilot's reaction
    /// delay) and settles at once. An aircraft pushed or taxied stays in the world and moves: it holds the others as a pusher or
    /// an inbound taxier, its pending push is re-checked, and the ground conflict detector's yields show on it. An engine
    /// aircraft the engine deletes leaves the world; one the test built outside the engine stays where it was put.
    /// </summary>
    private sealed class GroundBrainRun(
        SimulationEngine engine,
        AiPositionConfig ground,
        List<AircraftState> world,
        double standbySettlesAfterSeconds
    )
    {
        private readonly GroundBrain _brain = new(ground);

        private readonly List<(string Callsign, double DueAt)> _standbys = [];

        public RecordingAiCommandSink Sink { get; } = new();

        /// <summary>The aircraft the next tick evaluates over.</summary>
        public List<AircraftState> World => world;

        /// <summary>Each command the brain issued, with the time of the tick that issued it.</summary>
        public List<(double At, AiCommandRequest Command)> Timeline { get; } = [];

        /// <summary>The aircraft pushed or taxied, each once, in the order their first push or taxi was issued.</summary>
        public List<string> Moved { get; } = [];

        /// <summary>The brain's per-aircraft memos.</summary>
        public IReadOnlyDictionary<string, AiAircraftMemo> Memos => _brain.Memos;

        /// <summary>Every command issued so far, with its rationale, for a failure message.</summary>
        public string Issued =>
            string.Join(
                " | ",
                Timeline.Select(said => $"t{said.At:F0} {said.Command.Callsign} {said.Command.Canonical} ({said.Command.Intent.Rationale})")
            );

        public void Tick(double now)
        {
            RunEngineTo(now);
            SettleStandbys(now);
            int before = Sink.Issued.Count;
            _brain.Tick(AiTestFixture.Context(engine, world, [ground], now, [], Sink));
            foreach (AiCommandRequest issued in Sink.Issued.Skip(before).ToList())
            {
                Timeline.Add((now, issued));
                Dispatch(issued, now);
            }
        }

        /// <summary>Runs the engine's seconds up to <paramref name="now"/>; an engine aircraft it deletes on the way leaves the world.</summary>
        private void RunEngineTo(double now)
        {
            List<AircraftState> inEngine = [.. world.Where(aircraft => ReferenceEquals(engine.FindAircraft(aircraft.Callsign), aircraft))];
            while (engine.Scenario!.ElapsedSeconds < now)
            {
                AiTestFixture.Tick(engine, 1);
            }

            world.RemoveAll(aircraft => inEngine.Contains(aircraft) && (engine.FindAircraft(aircraft.Callsign) is null));
        }

        /// <summary>
        /// Sends <paramref name="issued"/> to the engine as the host would: a standby at once, settling later; any other command as
        /// the AI position dispatches it, settling now on its result.
        /// </summary>
        private void Dispatch(AiCommandRequest issued, double now)
        {
            if (IsStandby(issued.Canonical))
            {
                Assert.True(engine.SendCommand(issued.Callsign, issued.Canonical).Success);
                _standbys.Add((issued.Callsign, now + standbySettlesAfterSeconds));
                return;
            }

            CommandResult result = engine.DispatchAiCommand(ground, issued.Callsign, issued.Canonical);
            if (IsMove(issued))
            {
                Assert.True(result.Success, $"{issued.Callsign} {issued.Canonical} was refused: {result.Message}");
                if (!Moved.Contains(issued.Callsign))
                {
                    Moved.Add(issued.Callsign);
                }
            }

            _brain.Memos[issued.Callsign].Complete(result.Success, now);
        }

        private void SettleStandbys(double now)
        {
            foreach ((string callsign, double dueAt) in _standbys.Where(standby => standby.DueAt <= now).ToList())
            {
                _standbys.Remove((callsign, dueAt));
                if (_brain.Memos.TryGetValue(callsign, out AiAircraftMemo? memo) && (memo.InFlight is { } inFlight) && IsStandby(inFlight.Canonical))
                {
                    memo.Complete(success: true, now);
                }
            }
        }
    }
}
