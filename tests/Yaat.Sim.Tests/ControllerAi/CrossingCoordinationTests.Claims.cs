using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// A crossing that would free the crosser's own takeoff clearance: a 28R departure held at its 28L crossing on OAK's B, while the
/// staged C172 at the 28R bar claims 28R.
/// </summary>
public partial class CrossingCoordinationTests
{
    public enum ClaimKind
    {
        ApprovedAndUnused,
        CrossInItsReactionDelay,
        BarCleared,
        CrossingNow,
    }

    public enum TakeoffHeld
    {
        Stored,
        InItsPhases,
        InItsReactionDelay,
    }

    [Theory]
    [InlineData(ClaimKind.ApprovedAndUnused)]
    [InlineData(ClaimKind.CrossInItsReactionDelay)]
    [InlineData(ClaimKind.BarCleared)]
    [InlineData(ClaimKind.CrossingNow)]
    public void AHolderCrossingIntoItsClaimedRunway_IsNotApproved(ClaimKind kind)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        // The claimant's route goes on past the holder's bar from the other side: that is not a place in line behind the holder.
        Assert.NotEqual(int.MaxValue, stage.Aircraft.Ground.AssignedTaxiRoute!.SegmentIndexAhead(HeldBar(holder)));

        Claim28R(stage, kind);

        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Fact]
    public void AHolderCrossingIntoItsUnclaimedRunway_IsApproved()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        Assert.Empty(stage.Claims());

        Assert.True(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Fact]
    public void AHolderWithAFurtherUnclearedCrossingOfAThirdRunway_IsApproved_ThoughItsRunwayIsClaimed()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        List<TaxiRouteSegment> staged = stage.Aircraft.Ground.AssignedTaxiRoute!.Segments;
        int atItsBar = staged.FindIndex(segment => segment.ToNodeId == HeldBar(holder));
        holder.Ground.AssignedTaxiRoute = RouteOf([.. staged.Skip(atItsBar + 1)], []);
        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);
        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));

        holder.Ground.AssignedTaxiRoute.HoldShortPoints.Add(UnclearedCrossingAtTheEnd(holder, "15/33"));
        Assert.True(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Theory]
    [InlineData(TakeoffHeld.Stored)]
    [InlineData(TakeoffHeld.InItsPhases)]
    [InlineData(TakeoffHeld.InItsReactionDelay)]
    public void ATakeoffClearanceHeldInAnyWay_KeepsItsHolderFromCrossingIntoItsClaimedRunway(TakeoffHeld held)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HoldingAt(Holder, OakBars.Bar28LOnBFarFrom28R(stage.Layout), "28L/10R");
        GiveTakeoffFrom28R(holder, held);
        Assert.True(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));

        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);
        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Fact]
    public void AnotherCrossersNewerRequest_LeavesTheHoldersEarlierUnusedApprovalStanding()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        stage.Others.Add(holder);
        double asked = stage.Engine.Scenario!.ElapsedSeconds;
        double approved = asked + AiPacing.ThinkMaxSeconds;
        stage.Bus.Request(CrossingOf(stage, Holder, HeldBar(holder), "28L", asked));
        stage.LocalAt(approved);
        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));

        stage.Bus.Request(CrossingOf(stage, AiTestFixture.Callsign, stage.Bar.NodeId, "28R", approved));
        stage.LocalAt(approved + AiPacing.ThinkMaxSeconds);

        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.Null(stage.Approval);
        Assert.True(stage.Bus.IsRequested(AiTestFixture.Callsign, stage.Bar.NodeId));
        stage.LocalAt(approved + AiPacing.ThinkMaxSeconds + 1);
        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.Null(stage.Approval);
    }

    [Fact]
    public void ADepartureWaitingOnAClaim_IsServedBeforeANewerCrossingOfItsRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LOnItsWayTo28R(stage);
        AircraftState newer = HoldingAt("N7CR", OuterBarOffTheRoute(stage, holder), "28R/10L");
        stage.Others.Add(holder);
        stage.Others.Add(newer);
        // The first of the stream has its crossing already, and claims 28R until it is across.
        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);
        double asked = stage.Engine.Scenario!.ElapsedSeconds;
        stage.Bus.Request(CrossingOf(stage, Holder, HeldBar(holder), "28L", asked));
        stage.Bus.Request(CrossingOf(stage, newer.Callsign, HeldBar(newer), "28R", asked + 1));

        stage.LocalAt(asked + 1 + AiPacing.ThinkMaxSeconds);

        Assert.Null(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.Null(stage.Bus.ApprovalFor(newer.Callsign, HeldBar(newer)));

        AiTestFixture.TickUntil(stage.Engine, AiTestFixture.Callsign, _ => stage.Claims().Count == 0, 120);
        stage.LocalAt(Math.Max(stage.Engine.Scenario.ElapsedSeconds, asked + 2 + AiPacing.ThinkMaxSeconds));

        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.Null(stage.Bus.ApprovalFor(newer.Callsign, HeldBar(newer)));
    }

    [Fact]
    public void ACrosserAheadOfAnOlderDepartureOnItsTaxiway_GoesFirst()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LOnItsWayTo28R(stage);
        AircraftState ahead = HoldingAt("N7CR", FarSideBar(stage), "28R/10L");
        stage.Others.Add(holder);
        stage.Others.Add(ahead);
        double asked = stage.Engine.Scenario!.ElapsedSeconds;
        stage.Bus.Request(CrossingOf(stage, Holder, HeldBar(holder), "28L", asked));
        stage.Bus.Request(CrossingOf(stage, ahead.Callsign, HeldBar(ahead), "28R", asked + 1));

        stage.LocalAt(asked + 1 + AiPacing.ThinkMaxSeconds);

        Assert.NotNull(stage.Bus.ApprovalFor(ahead.Callsign, HeldBar(ahead)));
    }

    /// <summary>The departure held at its 28L bar, its route going on across 28L to the 28R bar it takes off from.</summary>
    private static AircraftState HeldAt28LOnItsWayTo28R(Stage stage)
    {
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        holder.Ground.AssignedTaxiRoute = TaxiPathfinder.FindRoute(
            stage.Layout,
            HeldBar(holder),
            FarSideBar(stage).Id,
            AircraftCategory.Piston,
            WakeTurbulenceData.WakeClass.Small
        );
        Assert.NotNull(holder.Ground.AssignedTaxiRoute);
        return holder;
    }

    /// <summary>A 28R bar across the runway from the departure that its route does not come to.</summary>
    private static GroundNode OuterBarOffTheRoute(Stage stage, AircraftState holder)
    {
        HashSet<int> onTheRoute = [.. holder.Ground.AssignedTaxiRoute!.Segments.Select(segment => segment.ToNodeId)];
        LatLon from = holder.Position;
        return stage
            .Layout.Nodes.Values.Where(node => IsBarOf(node, stage.Pavement) && (node.Id != stage.Bar.NodeId) && !onTheRoute.Contains(node.Id))
            .OrderByDescending(node => GeoMath.DistanceNm(node.Position, from))
            .ThenBy(node => node.Id)
            .First();
    }

    [Fact]
    public void ATowerOfTwoAirports_AnswersTheFirstOnesRequestFirst_AndThatApprovalClosesTheSecondOnes()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        double thought = AskAtTwoAirports(stage, holder);
        RuleProbe tower = TowerOf(stage, "OAK", "SFO");

        new ApproveCrossingRule().Evaluate(tower.Scope([stage.Aircraft, holder], thought));

        Assert.Equal(["[AI-COORD] OAK_TWR approves crossing runway 28R at B for N152SP"], stage.Aircraft.PendingWarnings);
        Assert.Empty(holder.PendingWarnings);
        Assert.Null(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));

        stage.Bus.KeepRequests(stage.Ground.PositionId, new HashSet<string>([Holder], StringComparer.Ordinal));
        new ApproveCrossingRule().Evaluate(tower.Scope([stage.Aircraft, holder], thought + 1));

        Assert.Equal(["[AI-COORD] OAK_TWR approves crossing runway 28L at B for N9DP"], holder.PendingWarnings);
        Assert.Single(stage.Aircraft.PendingWarnings);
    }

    [Fact]
    public void ATowerOfTwoAirports_WithdrawsTheFirstOnesApproval_WhenTheSecondOnesClosesItInTheSamePass()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        double thought = AskAtTwoAirports(stage, holder);

        new ApproveCrossingRule().Evaluate(TowerOf(stage, "SFO", "OAK").Scope([stage.Aircraft, holder], thought));

        Assert.Equal(
            [
                "[AI-COORD] OAK_TWR approves crossing runway 28L at B for N9DP",
                "[AI-COORD] OAK_TWR withdraws the crossing of runway 28L at B for N9DP",
            ],
            holder.PendingWarnings
        );
        Assert.Equal(["[AI-COORD] OAK_TWR approves crossing runway 28R at B for N152SP"], stage.Aircraft.PendingWarnings);
        Assert.Null(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.NotNull(stage.Approval);
    }

    /// <summary>
    /// Asks for the holder's crossing of 28L first, booked at SFO, then for the staged C172's crossing of 28R at OAK, whose approval
    /// claims the runway the holder would take off from. Returns when both are thought over.
    /// </summary>
    private static double AskAtTwoAirports(Stage stage, AircraftState holder)
    {
        double asked = stage.Engine.Scenario!.ElapsedSeconds;
        stage.Bus.Request(CrossingOf(stage, Holder, HeldBar(holder), "28L", asked) with { Airport = "SFO" });
        stage.Bus.Request(CrossingOf(stage, AiTestFixture.Callsign, stage.Bar.NodeId, "28R", asked + 1));
        return asked + 1 + AiPacing.ThinkMaxSeconds;
    }

    private static RuleProbe TowerOf(Stage stage, params string[] airports) =>
        new(stage.Engine, stage.Tower with { AirportIds = airports }, stage.Ground) { Coordination = stage.Bus };

    [Fact]
    public void AClaimMadeAfterTheHoldersApproval_StopsGround_AndLocalWithdrawsTheApproval()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        var ground = new RunwayCrossingRule();
        double noticed = stage.Engine.Scenario!.ElapsedSeconds;
        double asked = noticed + AiPacing.ThinkMaxSeconds;
        ground.Evaluate(stage.GroundProbe.Scope([holder], noticed));
        ground.Evaluate(stage.GroundProbe.Scope([holder], asked));
        double approved = asked + AiPacing.ThinkMaxSeconds;
        new ApproveCrossingRule().Evaluate(stage.LocalProbe.Scope([holder], approved));
        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));

        InReaction(stage.Aircraft, "CROSS 28R");
        ground.Evaluate(stage.GroundProbe.Scope([stage.Aircraft, holder], approved + 1));
        Assert.Empty(stage.GroundProbe.Sink.Issued);
        Assert.NotNull(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));

        new ApproveCrossingRule().Evaluate(stage.LocalProbe.Scope([stage.Aircraft, holder], approved + 1));
        Assert.Null(stage.Bus.ApprovalFor(Holder, HeldBar(holder)));
        Assert.True(stage.Bus.IsRequested(Holder, HeldBar(holder)));
    }

    [Fact]
    public void AClaimantWaitingOnTheHolder_DoesNotStopIt()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);

        stage.Aircraft.Ground.Hold = HoldDirective.GiveWay("N1AB");
        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));

        stage.Aircraft.Ground.Hold = HoldDirective.GiveWay(Holder);
        Assert.True(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Fact]
    public void AClaimantStandingWithABehindForTheHolder_DoesNotStopIt_AndOneRollingStillDoes()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);
        stage.Aircraft.IndicatedAirspeed = 0;
        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));

        stage.Aircraft.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), Holder));
        Assert.True(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));

        stage.Aircraft.IndicatedAirspeed = 10;
        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Fact]
    public void AClaimantQueuedBehindTheHolderAtItsBar_DoesNotStopIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak.Replace("SIG1", "29"), _zoa, 7, [ground, tower]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        AircraftState behind = engine.FindAircraft(AiTestFixture.Callsign)!;
        var stage = new Stage(engine, behind, ground, tower);
        Assert.True(stage.Pavement.Id.Contains("28L"));
        AircraftState holder = HoldingAt(Holder, stage.Layout.Nodes[stage.Bar.NodeId], "28L/10R");
        GiveTakeoffFrom28R(holder, TakeoffHeld.InItsPhases);
        TaxiRoute route = behind.Ground.AssignedTaxiRoute!;
        CoordinatedCrossing claim = CrossingOf(stage, behind.Callsign, route.Segments[^1].ToNodeId, "28R", 0);
        stage.Bus.Request(claim);
        stage.Bus.Approve(claim, tower.PositionId, 0);
        Assert.Equal([behind.Callsign], RunwayClaims.Of(stage.LocalProbe.Scope([behind, holder], 0).Tick, "OAK", Pavement28R()));

        Assert.True(IsSafe(stage, holder, stage.Bar.NodeId, behind));

        // Past the holder's bar it is in front of the holder, and nothing the holder does keeps it from crossing.
        route.CurrentSegmentIndex = route.Segments.FindIndex(segment => segment.ToNodeId == stage.Bar.NodeId) + 1;
        Assert.False(IsSafe(stage, holder, stage.Bar.NodeId, behind));
    }

    [Theory]
    [InlineData(ClaimKind.ApprovedAndUnused)]
    [InlineData(ClaimKind.CrossInItsReactionDelay)]
    [InlineData(ClaimKind.BarCleared)]
    public void ClaimantsStuckBehindTheHolderOfTheOtherQueue_StopNeitherHolder(ClaimKind kind)
    {
        if (_zoa is null)
        {
            return;
        }

        OpposingQueues queues = StageOpposingQueues(_zoa, kind);

        Assert.True(queues.IsSafeForTheHolder());
        Assert.True(queues.IsSafeForTheOtherHolder());
    }

    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("LUAW 28R")]
    [InlineData("CTO 28R")]
    public void AClaimantBehindOneAlreadyClearedAtItsBar_StopsTheHolder(string issued)
    {
        if (_zoa is null)
        {
            return;
        }

        OpposingQueues queues = StageOpposingQueues(_zoa, ClaimKind.BarCleared);
        Assert.True(queues.IsSafeForTheHolder());

        InReaction(queues.OtherHolder, issued);
        Assert.False(queues.IsSafeForTheHolder());
    }

    [Fact]
    public void AClaimantFirstAtItsBar_StopsTheHolder_ThoughNotThereYet()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        TaxiingShortOfTheBar(stage, stage.Aircraft, 200);
        stage.Bar.IsCleared = true;

        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft));
    }

    [Theory]
    [InlineData(ClaimKind.BarCleared)]
    [InlineData(ClaimKind.CrossingNow)]
    public void AClaimantAtItsBarOrPastIt_StopsTheHolder_ThoughAnotherHoldsUnclearedOnTheFarSide(ClaimKind kind)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        AircraftState opposite = HoldingAt("N7CR", FarSideBar(stage), "28R/10L");
        Claim28R(stage, kind);

        Assert.False(IsSafe(stage, holder, HeldBar(holder), stage.Aircraft, opposite));
    }

    [Fact]
    public void AHolderCrossingItsOwnDepartureRunway_IsJudgedAsBefore_ThoughTheRunwayIsClaimed()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        GroundNode otherBar = stage.Layout.Nodes.Values.First(node => IsBarOf(node, stage.Pavement) && (node.Id != stage.Bar.NodeId));
        AircraftState holder = HoldingAt(Holder, otherBar, "28R/10L");
        GiveTakeoffFrom28R(holder, TakeoffHeld.Stored);
        Assert.True(IsSafe(stage, holder, otherBar.Id, stage.Aircraft));

        Claim28R(stage, ClaimKind.CrossInItsReactionDelay);
        Assert.True(IsSafe(stage, holder, otherBar.Id, stage.Aircraft));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroundCrossingOnItsOwn_HoldsTheHolderWhileItsRunwayIsClaimed_AndCrossesItOnceTheClaimEnds(bool localStaffed)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        // With Local staffed, 28L is Ground's own to cross because the room lists other runways as active and not it.
        stage.Engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With("OAK", [new ActiveRunway("30", ActiveRunwayUse.Both)]);
        RuleProbe probe = localStaffed ? new RuleProbe(stage.Engine, stage.Ground, stage.Tower) : new RuleProbe(stage.Engine, stage.Ground);
        var ground = new RunwayCrossingRule();
        Claim28R(stage, ClaimKind.CrossingNow);
        double now = stage.Engine.Scenario.ElapsedSeconds;
        void GroundForAMinute()
        {
            for (int i = 0; i < 60; i++, now++)
            {
                ground.Evaluate(probe.Scope([stage.Aircraft, holder], now));
            }
        }

        GroundForAMinute();
        Assert.DoesNotContain(probe.Sink.Issued, issued => issued.Callsign == Holder);

        AiTestFixture.TickUntil(stage.Engine, AiTestFixture.Callsign, _ => stage.Claims().Count == 0, 120);
        GroundForAMinute();
        AiCommandRequest cross = Assert.Single(probe.Sink.Issued, issued => issued.Callsign == Holder);
        Assert.Equal("CROSS 28L", cross.Canonical);
    }

    /// <summary>
    /// Two departures that each hold at the runway the other takes off from, each with a taxiing aircraft behind it that has been
    /// given the same crossing.
    /// </summary>
    private sealed record OpposingQueues(Stage Stage, AircraftState Holder, AircraftState BehindIt, AircraftState OtherHolder)
    {
        public bool IsSafeForTheHolder() => IsSafe(Stage, Holder, HeldBar(Holder), BehindIt, OtherHolder, Stage.Aircraft);

        public bool IsSafeForTheOtherHolder() => IsSafe(Stage, OtherHolder, HeldBar(OtherHolder), BehindIt, Holder, Stage.Aircraft);
    }

    private static OpposingQueues StageOpposingQueues(ArtccConfigRoot zoa, ClaimKind kind)
    {
        Stage stage = StageHeldShort(zoa);
        AircraftState otherHolder = HoldingAt("N8LL", stage.Layout.Nodes[stage.Bar.NodeId], "28R/10L");
        otherHolder.Phases!.AssignedRunway = RunwayOccupancy.AlignedEnd(End28R(Pavement28R()).TrueHeading.Degrees, Pavement28L());
        otherHolder.Phases.Add(new LineUpPhase());
        otherHolder.Phases.Add(new TakeoffPhase());
        TaxiingShortOfTheBar(stage, stage.Aircraft, 200);

        const string behindCallsign = "N3BH";
        SimulationEngine northbound = AiTestFixture.Load(
            AiTestFixture.ParkedAtOak.Replace("SIG1", "29").Replace(AiTestFixture.Callsign, behindCallsign),
            zoa,
            7,
            [stage.Ground, stage.Tower]
        );
        Assert.True(northbound.SendCommand(behindCallsign, "TAXIAUTO 28R").Success);
        AircraftState behind = northbound.FindAircraft(behindCallsign)!;
        TaxiRoute route = behind.Ground.AssignedTaxiRoute!;
        HoldShortPoint bar = FirstCrossing(behind);
        int atItsBar = route.Segments.FindIndex(segment => segment.ToNodeId == bar.NodeId);
        route.CurrentSegmentIndex = atItsBar;
        DirectionalEdge last = route.Segments[atItsBar].Edge;
        LatLon barAt = last.ToNode.Position;
        behind.Position = GeoMath.ProjectPoint(barAt, new TrueHeading(GeoMath.BearingTo(barAt, last.FromNode.Position)), 200 / GeoMath.FeetPerNm);
        AircraftState holder = HoldingAt(Holder, stage.Layout.Nodes[bar.NodeId], "28L/10R");
        GiveTakeoffFrom28R(holder, TakeoffHeld.InItsPhases);

        GiveCrossing(stage, stage.Aircraft, stage.Bar, "28R", kind);
        GiveCrossing(stage, behind, bar, "28L", kind);
        AiTickContext tick = stage.LocalProbe.Scope([stage.Aircraft, behind, holder, otherHolder], 0).Tick;
        Assert.Equal([stage.Aircraft.Callsign], RunwayClaims.Of(tick, "OAK", Pavement28R()));
        Assert.Equal([behindCallsign], RunwayClaims.Of(tick, "OAK", Pavement28L()));
        return new OpposingQueues(stage, holder, behind, otherHolder);
    }

    private static void GiveCrossing(Stage stage, AircraftState aircraft, HoldShortPoint bar, string runwayEnd, ClaimKind kind)
    {
        switch (kind)
        {
            case ClaimKind.ApprovedAndUnused:
                CoordinatedCrossing crossing = CrossingOf(stage, aircraft.Callsign, bar.NodeId, runwayEnd, 0);
                stage.Bus.Request(crossing);
                stage.Bus.Approve(crossing, stage.Tower.PositionId, 0);
                break;
            case ClaimKind.CrossInItsReactionDelay:
                InReaction(aircraft, $"CROSS {runwayEnd}");
                break;
            case ClaimKind.BarCleared:
                bar.IsCleared = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a claim an aircraft behind another can have");
        }
    }

    private static RunwayInfo Pavement28L() => RunwayCrossingGate.PavementFor("28L/10R", RunwayOccupancy.AirportRunways("OAK"))!;

    public enum OtherTakeoff
    {
        Stored,
        InItsPhases,
        InItsReactionDelay,
        BehindAFurtherUnclearedCrossing,
        GivingWayToTheCrosser,
        QueuedBehindTheCrosser,
        None,
        TheCrossersOwn,
    }

    [Theory]
    [InlineData(OtherTakeoff.Stored, false)]
    [InlineData(OtherTakeoff.InItsPhases, false)]
    [InlineData(OtherTakeoff.InItsReactionDelay, false)]
    [InlineData(OtherTakeoff.BehindAFurtherUnclearedCrossing, true)]
    [InlineData(OtherTakeoff.GivingWayToTheCrosser, true)]
    [InlineData(OtherTakeoff.QueuedBehindTheCrosser, true)]
    [InlineData(OtherTakeoff.None, true)]
    [InlineData(OtherTakeoff.TheCrossersOwn, true)]
    public void GroundCrossingOnItsOwn_RulesOnATakeoffClearanceForTheCrossedRunway_AsLocalDoes(OtherTakeoff takeoff, bool crossed)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState other = OtherWith(stage, takeoff);
        Assert.Equal(crossed, IsSafe(stage, other));

        Assert.Equal(crossed ? ["CROSS 28R"] : [], CrossingsByGroundAlone(stage, stage.Aircraft, other));
    }

    [Fact]
    public void GroundCrossingOnItsOwn_HoldsTheFrontOfAQueue_UntilTheDepartureOnItsWayToTheRunwayHasGone()
    {
        if (_zoa is null)
        {
            return;
        }

        OpposingQueues queues = StageOpposingQueues(_zoa, ClaimKind.BarCleared);
        AircraftState front = queues.OtherHolder;
        AircraftState cleared = queues.Stage.Aircraft;
        AircraftState departure = TaxiingAt(queues.Stage, FarSideBar(queues.Stage));
        GiveTakeoffFrom28R(departure, TakeoffHeld.Stored);

        Assert.Empty(CrossingsByGroundAlone(queues.Stage, front, cleared, departure));
        Assert.Equal(["CROSS 28R"], CrossingsByGroundAlone(queues.Stage, front, cleared));
    }

    /// <summary>What a combined Ground position issues to the crosser in a minute, with nobody moving.</summary>
    private static List<string> CrossingsByGroundAlone(Stage stage, AircraftState crosser, params AircraftState[] others)
    {
        var probe = new RuleProbe(stage.Engine, stage.Ground);
        var ground = new RunwayCrossingRule();
        double start = stage.Engine.Scenario!.ElapsedSeconds;
        for (int i = 0; i < 60; i++)
        {
            ground.Evaluate(probe.Scope([crosser, .. others], start + i));
        }

        return [.. probe.Sink.Issued.Where(issued => issued.Callsign == crosser.Callsign).Select(issued => issued.Canonical)];
    }

    private static AircraftState OtherWith(Stage stage, OtherTakeoff takeoff)
    {
        if (takeoff == OtherTakeoff.BehindAFurtherUnclearedCrossing)
        {
            return HeldAt28LWithItsTakeoffInItsPhases(stage);
        }

        AircraftState other = TaxiingAt(stage, stage.Layout.FindParkingByName("29")!);
        switch (takeoff)
        {
            case OtherTakeoff.Stored:
                GiveTakeoffFrom28R(other, TakeoffHeld.Stored);
                break;
            case OtherTakeoff.InItsPhases:
                GiveTakeoffFrom28R(other, TakeoffHeld.InItsPhases);
                break;
            case OtherTakeoff.InItsReactionDelay:
                GiveTakeoffFrom28R(other, TakeoffHeld.InItsReactionDelay);
                break;
            case OtherTakeoff.GivingWayToTheCrosser:
                GiveTakeoffFrom28R(other, TakeoffHeld.Stored);
                other.Ground.Hold = HoldDirective.GiveWay(stage.Aircraft.Callsign);
                break;
            case OtherTakeoff.QueuedBehindTheCrosser:
                GiveTakeoffFrom28R(other, TakeoffHeld.Stored);
                TaxiingShortOfTheBar(stage, other, 300);
                break;
            case OtherTakeoff.TheCrossersOwn:
                GiveTakeoffFrom28R(stage.Aircraft, TakeoffHeld.Stored);
                break;
            case OtherTakeoff.None:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(takeoff), takeoff, "no such takeoff clearance");
        }

        return other;
    }

    private static AircraftState TaxiingAt(Stage stage, GroundNode node)
    {
        AircraftState aircraft = HoldingAt(Holder, node, stage.Bar.TargetName!);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new TaxiingPhase());
        aircraft.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return aircraft;
    }

    /// <summary>The 28R bar the staged route comes off the runway at, between the parallels.</summary>
    private static GroundNode FarSideBar(Stage stage) =>
        PastTheBar(stage).Select(segment => segment.Edge.ToNode).First(node => IsBarOf(node, stage.Pavement));

    private static int HeldBar(AircraftState holder) => ((HoldingShortPhase)holder.Phases!.CurrentPhase!).HoldShort.NodeId;

    private static RunwayInfo Pavement28R() => RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;

    private static CoordinatedCrossing CrossingOf(Stage stage, string callsign, int barNodeId, string runwayEnd, double at) =>
        new()
        {
            Callsign = callsign,
            BarNodeId = barNodeId,
            Airport = "OAK",
            RunwayEnd = runwayEnd,
            PointName = "B",
            RequestedByPositionId = stage.Ground.PositionId,
            RequestedAtSeconds = at,
        };

    /// <summary>Gives the staged C172 at the 28R bar its claim on 28R.</summary>
    private static void Claim28R(Stage stage, ClaimKind kind)
    {
        switch (kind)
        {
            case ClaimKind.ApprovedAndUnused:
                stage.LocalAt(stage.GroundAsks() + AiPacing.ThinkMaxSeconds);
                break;
            case ClaimKind.CrossInItsReactionDelay:
                InReaction(stage.Aircraft, "CROSS 28R");
                break;
            case ClaimKind.BarCleared:
                Assert.True(stage.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
                break;
            case ClaimKind.CrossingNow:
                Assert.True(stage.Engine.SendCommand(AiTestFixture.Callsign, "CROSS 28R").Success);
                AiTestFixture.TickUntil(stage.Engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is CrossingRunwayPhase, 30);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such claim");
        }

        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
    }

    /// <summary>Clears the aircraft for takeoff from 28R, the clearance held in one way only.</summary>
    private static void GiveTakeoffFrom28R(AircraftState aircraft, TakeoffHeld held)
    {
        if (held == TakeoffHeld.InItsReactionDelay)
        {
            InReaction(aircraft, "CTO 28R");
            return;
        }

        PhaseList phases = aircraft.Phases!;
        phases.AssignedRunway = End28R(Pavement28R());
        if (held == TakeoffHeld.Stored)
        {
            phases.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
            return;
        }

        phases.Add(new LineUpPhase());
        phases.Add(new TakeoffPhase());
    }
}
