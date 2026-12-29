using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// AI Ground asks AI Local for a runway crossing (7110.65 §3-1-3) and Local answers, rule by rule, on a C172 held short of 28R at
/// B on its way to OAK's runway 30; and which crossings claim a runway.
/// </summary>
public partial class CrossingCoordinationTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public CrossingCoordinationTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Local_ApprovesAClearRequest_OnlyAfterItsThinkTime()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double asked = stage.GroundAsks();
        double think = AiPacing.ThinkTimeSeconds(AiTestFixture.Callsign, new ApproveCrossingRule().Name);

        stage.LocalAt(asked + think - 0.5);
        Assert.Null(stage.Approval);

        stage.LocalAt(asked + think);
        Assert.Equal(stage.Tower.PositionId, stage.Approval?.ApprovedByPositionId);
        Assert.Equal("[AI-COORD] OAK_TWR approves crossing runway 28R at B for N152SP", stage.Aircraft.PendingWarnings[^1]);
        Assert.Empty(stage.LocalProbe.Sink.Issued);

        stage.LocalAt(asked + think + 1);
        Assert.Equal(2, stage.Aircraft.PendingWarnings.Count);
    }

    [Fact]
    public void Local_WithholdsWhileAnArrivalIsInsideTheFinalGate_AndApprovesOnceItHasPassed()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState arrival = OnTheRunwayAxis(stage.Pavement, -2.0, 700);
        stage.Others.Add(arrival);
        double asked = stage.GroundAsks();

        stage.LocalAt(asked + 20);
        Assert.Null(stage.Approval);
        Assert.Single(stage.Aircraft.PendingWarnings);

        arrival.Position = AlongTheAxis(stage.Pavement, 4.0);
        stage.LocalAt(asked + 80);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void Local_WithholdsWhileAnotherAircraftHoldsATakeoffClearanceItHasNotStartedToRollOn()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState cleared = ClearedForTakeoffWhileTaxiing(stage);
        stage.Others.Add(cleared);
        double asked = stage.GroundAsks();

        stage.LocalAt(asked + 20);
        Assert.Null(stage.Approval);

        cleared.Phases!.DepartureClearance = null;
        stage.LocalAt(asked + 21);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void Ground_DoesNotCrossOnAnApprovalWhenATakeoffClearanceWasIssuedSince()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        Assert.NotNull(stage.Approval);

        stage.Others.Add(ClearedForTakeoffWhileTaxiing(stage));
        stage.GroundAt(approved + 1);
        Assert.Empty(stage.GroundProbe.Sink.Issued);
    }

    [Fact]
    public void Ground_CrossesOnTheApproval_AndUsesItOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        Assert.Empty(stage.GroundProbe.Sink.Issued);

        stage.GroundAt(approved + 1);
        AiCommandRequest cross = Assert.Single(stage.GroundProbe.Sink.Issued);
        Assert.Equal("CROSS 28R", cross.Canonical);
        Assert.Null(stage.Approval);

        // The host took the command but the pilot has not reacted yet: nothing is asked or said again.
        stage.GroundProbe.Memos[AiTestFixture.Callsign].Complete(success: true, approved + 2);
        int lines = stage.Aircraft.PendingWarnings.Count;
        stage.GroundAt(approved + 10);
        stage.LocalAt(approved + 10);
        Assert.Single(stage.GroundProbe.Sink.Issued);
        Assert.Equal(lines, stage.Aircraft.PendingWarnings.Count);
    }

    [Fact]
    public void ARefusedCross_IsAskedForAgain()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        stage.GroundAt(approved + 1);
        Assert.Single(stage.GroundProbe.Sink.Issued);

        AiAircraftMemo memo = stage.GroundProbe.Memos[AiTestFixture.Callsign];
        memo.Complete(success: false, approved + 2);
        stage.GroundAt(approved + 3);
        Assert.False(stage.Bus.IsRequested(AiTestFixture.Callsign, stage.Bar.NodeId));

        stage.GroundAt(memo.NextAttemptAtSeconds);
        Assert.Single(stage.Bus.OpenRequests("OAK"));
    }

    [Fact]
    public void AGateClosedAfterTheApproval_StopsGround_AndLocalWithdrawsUntilItOpens()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        Assert.NotNull(stage.Approval);

        stage.Others.Add(OnTheRunwayAxis(stage.Pavement, -2.0, 700));
        stage.GroundAt(approved + 1);
        Assert.Empty(stage.GroundProbe.Sink.Issued);
        stage.LocalAt(approved + 1);
        Assert.Null(stage.Approval);
        Assert.Equal("[AI-COORD] OAK_TWR withdraws the crossing of runway 28R at B for N152SP", stage.Aircraft.PendingWarnings[^1]);

        stage.Others.Clear();
        stage.GroundAt(approved + 2);
        Assert.Empty(stage.GroundProbe.Sink.Issued);
        stage.LocalAt(approved + 2);
        stage.GroundAt(approved + 3);
        Assert.Equal("CROSS 28R", Assert.Single(stage.GroundProbe.Sink.Issued).Canonical);
    }

    [Fact]
    public void WithNoApproval_GroundNeverCrosses_AsksAgainAndTimesOut()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double asked = stage.GroundAsks();
        stage.GroundAt(asked + RunwayCrossingRule.CoordinationTimeoutSeconds - 1);
        Assert.Single(stage.Aircraft.PendingWarnings);
        Assert.Empty(stage.Engine.Scenario!.AiAnomalies.Drain());

        stage.GroundAt(asked + RunwayCrossingRule.CoordinationTimeoutSeconds);
        Assert.Equal(AiAnomalyKind.CoordinationTimeout, Assert.Single(stage.Engine.Scenario.AiAnomalies.Drain()).Kind);
        Assert.Equal(2, stage.Aircraft.PendingWarnings.Count);
        Assert.Empty(stage.GroundProbe.Sink.Issued);
        Assert.Equal(asked, Assert.Single(stage.Bus.OpenRequests("OAK")).RequestedAtSeconds);
    }

    [Fact]
    public void ACrossOnLocalsApproval_SaysSoInItsRationale()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        stage.GroundAt(approved + 1);

        AiCommandRequest cross = Assert.Single(stage.GroundProbe.Sink.Issued);
        Assert.Equal(new AiIntent("runway-crossing", "Local approved, runway 28R clear (no traffic); cross at B"), cross.Intent);
    }

    [Fact]
    public void ACrossOfACombinedPosition_SaysSoInItsRationale()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        var alone = new RuleProbe(stage.Engine, stage.Ground);
        var rule = new RunwayCrossingRule();
        double now = stage.Engine.Scenario!.ElapsedSeconds;
        rule.Evaluate(alone.Scope([stage.Aircraft], now));
        rule.Evaluate(alone.Scope([stage.Aircraft], now + AiPacing.ThinkMaxSeconds));

        AiCommandRequest cross = Assert.Single(alone.Sink.Issued);
        Assert.Equal("CROSS 28R", cross.Canonical);
        Assert.Equal(new AiIntent("runway-crossing", "combined position, runway 28R clear (no traffic); cross at B"), cross.Intent);
        Assert.Empty(stage.Aircraft.PendingWarnings);
    }

    [Fact]
    public void ARequestPastItsTimeout_OpensAnAnomalyThatNamesTheRunwayAndTheTimeAsked()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double asked = stage.GroundAsks();
        stage.GroundAt(asked + RunwayCrossingRule.CoordinationTimeoutSeconds);

        string seconds = asked.ToString("F0", CultureInfo.InvariantCulture);
        AiAnomalyEvent opened = Assert.Single(stage.Engine.Scenario!.AiAnomalies.Drain());
        Assert.Equal((stage.Ground.PositionId, AiTestFixture.Callsign), (opened.PositionId, opened.SubjectKey));
        Assert.Equal($"crossing of runway 28R requested at {seconds}s is still not approved", opened.Detail);
    }

    [Fact]
    public void WhenAHumanTakesLocal_TheApprovalIsGone_TheRequestStands_AndTheHumansCrossClosesIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            _zoa,
            7,
            [ground, tower],
            "30",
            p => p.Role == ControlRole.Ground ? new GroundBrain(p) : new ObserverBrain(p)
        );
        AiCoordinationBus bus = engine.ControllerAi!.Coordination;
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, _ => bus.OpenRequests("OAK").Count > 0, 600);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing },
            100
        );
        SimScenarioState scenario = engine.Scenario!;
        CoordinatedCrossing request = Assert.Single(bus.OpenRequests("OAK"));
        bus.Approve(request, tower.PositionId, scenario.ElapsedSeconds);

        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = tower.Identity;
        scenario.StudentPositionType = "TWR";
        AiTestFixture.Tick(engine, 10);

        Assert.Null(bus.ApprovalFor(request.Callsign, request.BarNodeId));
        Assert.True(bus.IsRequested(request.Callsign, request.BarNodeId));
        Assert.DoesNotContain(scenario.ActionLog.OfType<RecordedCommand>(), action => action.Command.StartsWith("CROSS ", StringComparison.Ordinal));
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        AiTestFixture.Tick(engine, 2);
        Assert.False(bus.IsRequested(request.Callsign, request.BarNodeId));
    }

    [Fact]
    public void Prune_DropsTheCrossingOfAnAircraftThatIsGoneOrWhoseAskerIsInactive_AndAResetDropsAll()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        stage.GroundAsks();
        stage.Bus.Prune([stage.Aircraft], [stage.Ground, stage.Tower]);
        Assert.Single(stage.Bus.OpenRequests("OAK"));
        CoordinatedCrossing request = stage.Bus.OpenRequests("OAK")[0];

        stage.Bus.Prune([], [stage.Ground, stage.Tower]);
        Assert.Empty(stage.Bus.OpenRequests("OAK"));

        stage.Bus.Request(request);
        stage.Bus.Prune([stage.Aircraft], [stage.Tower]);
        Assert.Empty(stage.Bus.OpenRequests("OAK"));

        AiControllerService service = stage.Engine.ControllerAi!;
        service.Coordination.Request(request);
        service.Reset();
        Assert.Empty(service.Coordination.OpenRequests("OAK"));
    }

    [Fact]
    public void OpenRequests_AreInTimeThenOrdinalCallsignOrder_AtTheAirportOnly()
    {
        var bus = new AiCoordinationBus();
        bus.Request(Asked("N3", "OAK", 10));
        bus.Request(Asked("N2", "KOAK", 10));
        bus.Request(Asked("N1", "OAK", 20));
        bus.Request(Asked("N0", "SFO", 1));

        Assert.Equal(["N2", "N3", "N1"], bus.OpenRequests("OAK").Select(crossing => crossing.Callsign));
    }

    [Theory]
    [InlineData("8r", true)]
    [InlineData("08R", true)]
    [InlineData("8R", true)]
    [InlineData("26l", true)]
    [InlineData("8L", false)]
    public void Claims_AnApprovalClaimsItsRunway_HoweverItsEndIsWritten(string end, bool claims)
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("08R/26L", RunwayOccupancy.AirportRunways("ATL"))!;
        var probe = new RuleProbe(engine, TestAiPositions.OakTower(_zoa));
        CoordinatedCrossing crossing = Asked(aircraft.Callsign, "ATL", 10) with { RunwayEnd = end };
        probe.Coordination.Request(crossing);
        probe.Coordination.Approve(crossing, "LC", 20);

        Assert.Equal(claims ? [aircraft.Callsign] : [], RunwayClaims.Of(probe.Scope([aircraft], 30).Tick, "KATL", pavement));
        Assert.Equal(end, Assert.Single(probe.Coordination.Approvals("ATL")).RunwayEnd);
    }

    [Fact]
    public void Claims_AnApprovalClaims_ThenTheAircraftCrossing_AndNothingOnceAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        Assert.Empty(stage.Claims());
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        Assert.Empty(stage.Claims());
        stage.LocalAt(approved);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
        stage.GroundAt(approved + 1);
        Assert.Single(stage.GroundProbe.Sink.Issued);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());

        // From the aircraft's own state alone: cleared at the bar, then crossing.
        stage.Bus.Clear();
        Assert.Empty(stage.Claims());
        Assert.True(stage.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        Assert.IsType<HoldingShortPhase>(stage.Aircraft.Phases?.CurrentPhase);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
        AiTestFixture.TickUntil(stage.Engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is CrossingRunwayPhase, 30);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
        AiTestFixture.TickUntil(stage.Engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is not CrossingRunwayPhase, 120);
        Assert.Empty(stage.Claims());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Claims_ABarClearedFarAhead_ClaimsOnlyOnceNear(bool autoCross)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        HoldShortPoint bar = FirstCrossing(aircraft);
        if (autoCross)
        {
            bar.IsCleared = true;
            bar.ClearedByAutoCross = true;
        }
        else
        {
            Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        }

        Assert.True(bar.IsCleared);
        LatLon barAt = engine.ResolveGroundLayout(aircraft)!.Nodes[bar.NodeId].Position;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor(bar.TargetName!, RunwayOccupancy.AirportRunways("OAK"))!;
        var probe = new RuleProbe(engine, ground);
        IReadOnlyList<string> Claims() => RunwayClaims.Of(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds).Tick, "OAK", pavement);

        double startFt = GeoMath.DistanceNm(aircraft.Position, barAt) * GeoMath.FeetPerNm;
        Assert.True(startFt > RunwayCrossingRule.PreClearDistanceFt, $"starts {startFt:F0} ft from the bar");
        Assert.Empty(Claims());

        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, _ => Claims().Count > 0, 400);
        double claimedFt = GeoMath.DistanceNm(aircraft.Position, barAt) * GeoMath.FeetPerNm;
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.InRange(claimedFt, 1, RunwayCrossingRule.PreClearDistanceFt);
        Assert.Equal([AiTestFixture.Callsign], Claims());
    }

    [Fact]
    public void AStoredTakeoffClearance_OfOneQueuedBehindTheCrosserAtItsBar_LetsTheCrosserAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState behind = ClearedForTakeoffWhileTaxiing(stage);
        behind.Ground.AssignedTaxiRoute = RouteOf([.. stage.Aircraft.Ground.AssignedTaxiRoute!.Segments], []);
        Assert.NotEqual(int.MaxValue, behind.Ground.AssignedTaxiRoute.SegmentIndexAhead(stage.Bar.NodeId));
        stage.Others.Add(behind);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;

        stage.LocalAt(approved);
        Assert.NotNull(stage.Approval);
        stage.GroundAt(approved + 1);
        Assert.Equal("CROSS 28R", Assert.Single(stage.GroundProbe.Sink.Issued).Canonical);
    }

    [Fact]
    public void AStoredTakeoffClearance_WithTheHoldersWayClearOfTheCrossersBar_IsStillWithheld()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState elsewhere = ClearedForTakeoffWhileTaxiing(stage);
        elsewhere.Ground.AssignedTaxiRoute = RouteOf(PastTheBar(stage), []);
        stage.Others.Add(elsewhere);
        double asked = stage.GroundAsks();

        stage.LocalAt(asked + 20);
        Assert.Null(stage.Approval);

        // An uncleared crossing ahead of the holder: it cannot use the clearance until it is across.
        elsewhere.Ground.AssignedTaxiRoute.HoldShortPoints.Add(UnclearedCrossingAtTheEnd(elsewhere, "28L/10R"));
        stage.LocalAt(asked + 21);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void AHolderHeldForRelease_DoesNotBlock_UntilItsTakeoffIsInItsPhases()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState held = ClearedForTakeoffWhileTaxiing(stage);
        held.Ground.HeldForRelease = true;
        stage.Others.Add(held);
        double asked = stage.GroundAsks();

        stage.LocalAt(asked + 20);
        Assert.NotNull(stage.Approval);

        held.Phases!.Add(new TakeoffPhase());
        stage.LocalAt(asked + 21);
        Assert.Null(stage.Approval);
    }

    [Fact]
    public void ATakeoffClearanceInItsReactionDelay_StopsGround_AndLocalWithdrawsAndWithholds()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        double approved = stage.GroundAsks() + AiPacing.ThinkMaxSeconds;
        stage.LocalAt(approved);
        Assert.NotNull(stage.Approval);

        AircraftState departure = DepartureClearedWithATenSecondDelay(_zoa);
        stage.Others.Add(departure);
        Assert.Equal(int.MaxValue, departure.Ground.AssignedTaxiRoute!.SegmentIndexAhead(stage.Bar.NodeId));
        stage.GroundAt(approved + 1);
        Assert.Empty(stage.GroundProbe.Sink.Issued);
        stage.LocalAt(approved + 1);
        Assert.Null(stage.Approval);
        stage.LocalAt(approved + 2);
        Assert.Null(stage.Approval);

        // The clearance will clear the holder's own crossings of its departure runway, so one of those is no reason to wait.
        departure.Ground.AssignedTaxiRoute.HoldShortPoints.Add(UnclearedCrossingAtTheEnd(departure, "28R/10L"));
        stage.LocalAt(approved + 3);
        Assert.Null(stage.Approval);

        departure.Ground.HeldForRelease = true;
        stage.LocalAt(approved + 4);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void AnArrivalClearedToLandOutsideTheFinalGate_DoesNotBlock()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState arrival = OnTheRunwayAxis(stage.Pavement, -8.0, 2400);
        arrival.Phases = new PhaseList
        {
            AssignedRunway = End28R(stage.Pavement),
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = "28R",
        };
        arrival.Phases.Add(new FinalApproachPhase());
        arrival.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        stage.Others.Add(arrival);

        stage.LocalAt(stage.GroundAsks() + 20);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void AStoredLineUpAndWait_DoesNotBlock()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState waiting = ClearedForTakeoffWhileTaxiing(stage);
        waiting.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.LineUpAndWait, Departure = new DefaultDeparture() };
        stage.Others.Add(waiting);

        stage.LocalAt(stage.GroundAsks() + 20);
        Assert.NotNull(stage.Approval);
    }

    [Fact]
    public void Claims_ACrossInItsReactionDelay_ClaimsFromTheMomentItIsIssued()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        SetReactionDelay(stage.Engine, 10);
        Assert.Empty(stage.Claims());
        Assert.True(stage.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);

        Assert.Single(stage.Aircraft.DeferredDispatches);
        Assert.False(stage.Bar.IsCleared);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
        RunwayInfo other = RunwayCrossingGate.PavementFor("28L/10R", RunwayOccupancy.AirportRunways("OAK"))!;
        Assert.Empty(RunwayClaims.Of(stage.LocalProbe.Scope([stage.Aircraft], 0).Tick, "OAK", other));
    }

    [Fact]
    public void Claims_ACrossInItsReactionDelayForABarFarAhead_DoesNotClaim()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        SetReactionDelay(engine, 10);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Single(aircraft.DeferredDispatches);
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        Assert.Empty(RunwayClaims.Of(new RuleProbe(engine, ground).Scope([aircraft], 0).Tick, "OAK", pavement));
    }

    [Fact]
    public void Claims_AFollowersClearedCrossing_ClaimsOnlyOnceNearAlongItsFollowRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        const string follower = "N2FW";
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(WithAFollowerAtSig2(follower), _zoa, 7, [ground]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
        CommandResult followed = engine.SendCommand(follower, $"FOLLOWG {AiTestFixture.Callsign}");
        Assert.True(followed.Success, followed.Message);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            follower,
            ac => ac.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null },
            400
        );
        CommandResult cross = engine.SendCommand(follower, "CROSS 28R");
        Assert.True(cross.Success, cross.Message);
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        Assert.Contains(((FollowingPhase)aircraft.Phases!.CurrentPhase!).CrossingClearedRunways, cleared => cleared.Overlaps(pavement.Id));
        var probe = new RuleProbe(engine, ground);
        bool Claims() => RunwayClaims.Of(probe.Scope([aircraft], engine.Scenario!.ElapsedSeconds).Tick, "OAK", pavement).Count > 0;

        Assert.False(Claims());
        AiTestFixture.TickUntil(engine, follower, _ => Claims(), 400);
        Assert.IsType<FollowingPhase>(aircraft.Phases.CurrentPhase);
        Assert.False(RunwayOccupancy.IsOnPavement(aircraft, pavement));
    }

    private static string WithAFollowerAtSig2(string callsign)
    {
        JsonNode root = JsonNode.Parse(AiTestFixture.ParkedAtOak)!;
        JsonArray aircraft = root["aircraft"]!.AsArray();
        JsonNode second = aircraft[0]!.DeepClone();
        second["id"] = "a2";
        second["aircraftId"] = callsign;
        second["startingConditions"]!["parking"] = "SIG2";
        aircraft.Add(second);
        return root.ToJsonString();
    }

    private static void SetReactionDelay(SimulationEngine engine, int seconds)
    {
        engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        engine.Scenario.CommandRunDelayMaxSeconds = seconds;
    }

    /// <summary>A C172 taxiing from SIG1 to 10L, cleared across what is on its way, its takeoff clearance still in the pilot's reaction.</summary>
    private static AircraftState DepartureClearedWithATenSecondDelay(ArtccConfigRoot zoa)
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak.Replace(AiTestFixture.Callsign, "N9DP"), zoa, 7, []);
        Assert.True(engine.SendCommand("N9DP", "TAXIAUTO 10L").Success);
        AiTestFixture.Tick(engine, 5);
        engine
            .FindAircraft("N9DP")!
            .Ground.AssignedTaxiRoute!.HoldShortPoints.FindAll(bar => bar.Reason == HoldShortReason.RunwayCrossing)
            .ForEach(bar => bar.IsCleared = true);
        SetReactionDelay(engine, 10);
        CommandResult cleared = engine.SendCommand("N9DP", "CTO");
        Assert.True(cleared.Success, cleared.Message);
        AircraftState departure = engine.FindAircraft("N9DP")!;
        Assert.True(Assert.Single(departure.DeferredDispatches).IsReactionDelay);
        Assert.Null(departure.Phases?.DepartureClearance);
        return departure;
    }

    private static TaxiRoute RouteOf(List<TaxiRouteSegment> segments, List<HoldShortPoint> bars) =>
        new() { Segments = segments, HoldShortPoints = bars };

    /// <summary>The held aircraft's route from the segment after its bar on.</summary>
    private static List<TaxiRouteSegment> PastTheBar(Stage stage)
    {
        List<TaxiRouteSegment> segments = stage.Aircraft.Ground.AssignedTaxiRoute!.Segments;
        return [.. segments.Skip(segments.FindIndex(segment => segment.ToNodeId == stage.Bar.NodeId) + 1)];
    }

    private static HoldShortPoint UnclearedCrossingAtTheEnd(AircraftState aircraft, string runway) =>
        new()
        {
            NodeId = aircraft.Ground.AssignedTaxiRoute!.Segments[^1].ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = runway,
        };

    private static CoordinatedCrossing Asked(string callsign, string airport, double at) =>
        new()
        {
            Callsign = callsign,
            BarNodeId = 1,
            Airport = airport,
            RunwayEnd = "28R",
            PointName = "B",
            RequestedByPositionId = "GC",
            RequestedAtSeconds = at,
        };

    private static HoldShortPoint FirstCrossing(AircraftState aircraft) =>
        aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.First(point => point.Reason == HoldShortReason.RunwayCrossing);

    /// <summary>A point on the 28R axis: miles past its threshold (negative: on final).</summary>
    private static LatLon AlongTheAxis(RunwayInfo pavement, double pastThresholdNm)
    {
        RunwayInfo end = End28R(pavement);
        return GeoMath.ProjectPoint(new LatLon(end.ThresholdLatitude, end.ThresholdLongitude), end.TrueHeading, pastThresholdNm);
    }

    private static RunwayInfo End28R(RunwayInfo pavement) => RunwayOccupancy.AlignedEnd(FollowTestHelpers.Oak("28R").TrueHeading.Degrees, pavement);

    private static AircraftState OnTheRunwayAxis(RunwayInfo pavement, double pastThresholdNm, double altitude)
    {
        LatLon at = AlongTheAxis(pavement, pastThresholdNm);
        AircraftState arrival = AiTestFixture.Airborne("N9AR", at.Lat, at.Lon, altitude);
        arrival.TrueHeading = End28R(pavement).TrueHeading;
        arrival.TrueTrack = End28R(pavement).TrueHeading;
        arrival.IndicatedAirspeed = 130;
        return arrival;
    }

    /// <summary>A departure standing at a parking position, taxi not begun, with a stored takeoff clearance for 28R.</summary>
    private static AircraftState ClearedForTakeoffWhileTaxiing(Stage stage)
    {
        var departure = new AircraftState
        {
            Callsign = "N9DP",
            AircraftType = "B738",
            Position = stage.Layout.FindParkingByName("29")!.Position,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList
            {
                AssignedRunway = End28R(stage.Pavement),
                DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() },
            },
        };
        departure.Phases.Add(new TaxiingPhase());
        departure.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return departure;
    }

    private static Stage StageHeldShort(ArtccConfigRoot zoa)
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
        engine.Scenario!.AiAnomalies.Drain();
        return new Stage(engine, aircraft, ground, tower);
    }

    /// <summary>The held C172 with one Ground rule and one Local rule over the same coordination bus.</summary>
    private sealed class Stage(SimulationEngine engine, AircraftState aircraft, AiPositionConfig ground, AiPositionConfig tower)
    {
        private readonly RunwayCrossingRule _asking = new();
        private readonly ApproveCrossingRule _answering = new();

        public SimulationEngine Engine => engine;

        public AircraftState Aircraft => aircraft;

        public AiPositionConfig Ground => ground;

        public AiPositionConfig Tower => tower;

        public AirportGroundLayout Layout { get; } = engine.ResolveGroundLayout(aircraft)!;

        public HoldShortPoint Bar { get; } = FirstCrossing(aircraft);

        public RunwayInfo Pavement { get; } =
            RunwayCrossingGate.PavementFor(FirstCrossing(aircraft).TargetName!, RunwayOccupancy.AirportRunways("OAK"))!;

        public List<AircraftState> Others { get; } = [];

        public AiCoordinationBus Bus => GroundProbe.Coordination;

        public RuleProbe GroundProbe { get; } = new(engine, ground, tower);

        public RuleProbe LocalProbe => field ??= new RuleProbe(engine, tower, ground) { Coordination = Bus };

        public CoordinatedCrossing? Approval => Bus.ApprovalFor(Aircraft.Callsign, Bar.NodeId);

        public void GroundAt(double now) => _asking.Evaluate(GroundProbe.Scope([Aircraft, .. Others], now));

        public void LocalAt(double now) => _answering.Evaluate(LocalProbe.Scope([Aircraft, .. Others], now));

        public IReadOnlyList<string> Claims() =>
            RunwayClaims.Of(LocalProbe.Scope([Aircraft, .. Others], Engine.Scenario!.ElapsedSeconds).Tick, "OAK", Pavement);

        /// <summary>Ground notices the crossing, thinks, and asks; returns when it asked.</summary>
        public double GroundAsks()
        {
            double now = Engine.Scenario!.ElapsedSeconds;
            GroundAt(now);
            GroundAt(now + AiPacing.ThinkMaxSeconds);
            Assert.StartsWith("[AI-COORD] OAK_GND requests cross runway 28R at B for ", Assert.Single(Aircraft.PendingWarnings));
            Assert.Single(Bus.OpenRequests("OAK"));
            return now + AiPacing.ThinkMaxSeconds;
        }
    }
}
