using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// When the holder of a takeoff clearance for the crossed runway stops the crossing: a C172 at a 28R bar on OAK's B, and a holder of
/// a 28R clearance staged where each rule tells it apart.
/// </summary>
public partial class CrossingCoordinationTests
{
    private const string Holder = "N9DP";

    [Theory]
    [InlineData(450, 150, false)]
    [InlineData(300, 300, false)]
    [InlineData(400, 600, true)]
    public void AHolderOnTheCrossersTaxiway_StopsIt_UnlessItHasFurtherToGoToTheBar(double crosserFt, double holderFt, bool approved)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        TaxiingShortOfTheBar(stage, stage.Aircraft, crosserFt);
        Assert.True(IsSafe(stage), "the crossing is not safe with nobody else there");
        AircraftState holder = ClearedForTakeoffWhileTaxiing(stage);
        TaxiingShortOfTheBar(stage, holder, holderFt);

        Assert.Equal(approved, IsSafe(stage, holder));
    }

    [Fact]
    public void AHolderBehindTheCrosserThatHoldsAtTheBar_LetsItAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = ClearedForTakeoffWhileTaxiing(stage);
        TaxiingShortOfTheBar(stage, holder, 300);

        Assert.True(IsSafe(stage, holder));
    }

    [Fact]
    public void AHolderAtAnUnclearedCrossingOfAnotherRunway_LetsTheCrosserAcross_ThoughItsTakeoffIsInItsPhases()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        Assert.True(IsSafe(stage, HeldAt28LWithItsTakeoffInItsPhases(stage)));
    }

    [Theory]
    [InlineData("CROSS 28L", false)]
    [InlineData("CROSS", false)]
    [InlineData("TAXI B 28R CROSS 28L", false)]
    [InlineData("RTAXI B CROSS 28L", false)]
    [InlineData("RES CROSS 28L", false)]
    [InlineData("CROSS 28R", true)]
    [InlineData("TAXI B 28R", true)]
    [InlineData("WAIT 30 CROSS 28L", true)]
    [InlineData("BEHIND N1AB CROSS 28L", true)]
    public void AHoldersOwnCrossing_CountsAsPassed_FromTheMomentItIsIssued(string issued, bool approved)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        InReaction(holder, issued);

        Assert.Equal(approved, IsSafe(stage, holder));
    }

    [Fact]
    public void AHoldersOwnCrossing_CountsAsPassed_OnceTheHoldIsReleasedAndTheBarNotYetCleared()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = HeldAt28LWithItsTakeoffInItsPhases(stage);
        var hold = (HoldingShortPhase)holder.Phases!.CurrentPhase!;
        hold.SatisfyClearance(ClearanceType.RunwayCrossing);

        Assert.False(hold.HoldShort.IsCleared);
        Assert.False(IsSafe(stage, holder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIntersectionDepartureClearedAtTheRunwaysBar_StopsTheCrossing_WhateverItsOldRouteHoldsLater(bool atTheFarSideBar)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = stage.Aircraft;
        Assert.Contains(
            holder.Ground.AssignedTaxiRoute!.HoldShortPoints,
            bar => (bar.Reason == HoldShortReason.RunwayCrossing) && !bar.IsCleared && RunwayIdentifier.Parse(bar.TargetName!).Contains("28L")
        );
        List<GroundNode> passed =
        [
            .. PastTheBar(stage).Select(segment => segment.Edge.ToNode).Where(node => IsBarOf(node, stage.Pavement) && (node.Id != stage.Bar.NodeId)),
        ];
        GroundNode crossersBar = atTheFarSideBar
            ? passed[0]
            : stage.Layout.Nodes.Values.First(node =>
                IsBarOf(node, stage.Pavement) && (node.Id != stage.Bar.NodeId) && !passed.Exists(other => other.Id == node.Id)
            );
        AircraftState crosser = HoldingAt("N7CR", crossersBar, "28R/10L");
        Assert.True(IsSafe(stage, crosser, crossersBar.Id, holder), "the crossing is not safe before the clearance");

        SetReactionDelay(stage.Engine, 10);
        CommandResult cleared = stage.Engine.SendCommand(holder.Callsign, "CTO 28R");
        Assert.True(cleared.Success, cleared.Message);
        Assert.Single(holder.DeferredDispatches);
        Assert.IsType<HoldingShortPhase>(holder.Phases?.CurrentPhase);
        Assert.False(IsSafe(stage, crosser, crossersBar.Id, holder));

        // The reaction is over: it lines up with the old route, its uncleared crossing included, still on it.
        AiTestFixture.TickUntil(stage.Engine, holder.Callsign, ac => ac.Phases?.CurrentPhase is LineUpPhase, 30);
        Assert.False(IsSafe(stage, crosser, crossersBar.Id, holder));
    }

    [Fact]
    public void AHolderGivingWayToTheCrosser_LetsItAcross()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = ClearedForTakeoffWhileTaxiing(stage);
        Assert.False(IsSafe(stage, holder));

        holder.Ground.Hold = HoldDirective.GiveWay(stage.Aircraft.Callsign);
        Assert.True(IsSafe(stage, holder));

        holder.Ground.Hold = HoldDirective.GiveWay("N1AB");
        Assert.False(IsSafe(stage, holder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHolderStoppedBehindOneQueuedBehindTheCrosser_LetsItAcross(bool givingWay)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState holder = ClearedForTakeoffWhileTaxiing(stage);
        AircraftState between = HoldingAt("N8QU", stage.Layout.Nodes[stage.Bar.NodeId], "28R/10L");
        between.Phases = new PhaseList();
        holder.Ground.WaitBlockersLastPass = ["N0XX", between.Callsign];
        Assert.False(IsSafe(stage, holder, between));

        if (givingWay)
        {
            between.Ground.Hold = HoldDirective.GiveWay(stage.Aircraft.Callsign);
        }
        else
        {
            between.Ground.AutoYieldTarget = stage.Aircraft.Callsign;
        }

        Assert.True(IsSafe(stage, holder, between));

        // A chain that comes back on itself and never reaches the crosser is no reason to let it across.
        between.Ground.Hold = null;
        between.Ground.AutoYieldTarget = holder.Callsign;
        Assert.False(IsSafe(stage, holder, between));

        // Trailing the crosser at taxi speed is no wait; standing behind it is.
        holder.Ground.AutoYieldTarget = stage.Aircraft.Callsign;
        holder.IndicatedAirspeed = 15;
        Assert.False(IsSafe(stage, holder, between));
        holder.IndicatedAirspeed = 0;
        Assert.True(IsSafe(stage, holder, between));
    }

    [Fact]
    public void ADepartureRollingOnTheRunway_StopsTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState rolling = ClearedForTakeoffWhileTaxiing(stage);
        RunwayInfo end10L = RunwayOccupancy.AlignedEnd(End28R(stage.Pavement).TrueHeading.ToReciprocal().Degrees, stage.Pavement);
        rolling.Position = GeoMath.ProjectPoint(FollowTestHelpers.Threshold(end10L), end10L.TrueHeading, 0.1);
        rolling.TrueHeading = end10L.TrueHeading;
        rolling.TrueTrack = end10L.TrueHeading;
        rolling.IndicatedAirspeed = 60;
        rolling.Phases = new PhaseList { AssignedRunway = end10L };
        rolling.Phases.Add(new TakeoffPhase());
        rolling.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        Assert.False(IsSafe(stage, rolling));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Claims_AFollowerWhoseDistanceToTheBarCannotBeMeasured_Claims(bool inTheReactionDelay)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        AircraftState follower = HoldingAt("N2FW", stage.Layout.Nodes[stage.Bar.NodeId], "28R/10L");
        follower.Phases = new PhaseList();
        follower.Phases.Add(
            new FollowingPhase(AiTestFixture.Callsign) { CrossingClearedRunways = inTheReactionDelay ? [] : [RunwayIdentifier.Parse("28R")] }
        );
        follower.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        Assert.Null(FollowingPhase.DrivenRouteOf(follower));
        if (inTheReactionDelay)
        {
            InReaction(follower, "CROSS 28R");
        }

        stage.Others.Add(follower);
        Assert.Equal([follower.Callsign], stage.Claims());
    }

    [Theory]
    [InlineData("TAXI B W 30 CROSS 28R")]
    [InlineData("RES CROSS 28R")]
    public void Claims_ACrossingInsideATaxiOrAResume_ClaimsAtTheBarFromTheMomentItIsIssued(string issued)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        SetReactionDelay(stage.Engine, 10);
        Assert.Empty(stage.Claims());
        CommandResult sent = stage.Engine.SendCommand(AiTestFixture.Callsign, issued);
        Assert.True(sent.Success, sent.Message);

        Assert.Single(stage.Aircraft.DeferredDispatches);
        Assert.False(stage.Bar.IsCleared);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
    }

    [Theory]
    [InlineData("TAXI B W 30 CROSS 28R")]
    [InlineData("RES CROSS 28R")]
    public void Claims_ACrossingInsideATaxiOrAResume_ForABarFarAhead_ClaimsOnlyOnceNear(string issued)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = StageHeldShort(_zoa);
        TaxiingShortOfTheBar(stage, stage.Aircraft, 2000);
        InReaction(stage.Aircraft, issued);
        Assert.Empty(stage.Claims());

        TaxiingShortOfTheBar(stage, stage.Aircraft, RunwayCrossingRule.PreClearDistanceFt - 20);
        Assert.Equal([AiTestFixture.Callsign], stage.Claims());
    }

    /// <summary>The one judgement Local's approval, its withdrawal and Ground's last check share, on the staged crosser.</summary>
    private static bool IsSafe(Stage stage, params AircraftState[] others) => IsSafe(stage, stage.Aircraft, stage.Bar.NodeId, others);

    private static bool IsSafe(Stage stage, AircraftState crosser, int barNodeId, params AircraftState[] others) =>
        ApproveCrossingRule.IsSafe(stage.LocalProbe.Scope([crosser, .. others], stage.Engine.Scenario!.ElapsedSeconds).Tick, crosser, barNodeId);

    private static bool IsBarOf(GroundNode node, RunwayInfo pavement) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } runway) && runway.Overlaps(pavement.Id);

    /// <summary>Puts the command into the pilot's reaction delay, parsed as typed.</summary>
    private static void InReaction(AircraftState aircraft, string issued)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(issued);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        SimulationEngine.DeferForReaction(aircraft, parsed.Value!, 10, DispatchOrigin.Human, null);
    }

    /// <summary>Taxis the aircraft on the staged crosser's route, <paramref name="shortFt"/> before its 28R bar, with its clearances kept.</summary>
    private static void TaxiingShortOfTheBar(Stage stage, AircraftState aircraft, double shortFt)
    {
        TaxiRoute staged = stage.Aircraft.Ground.AssignedTaxiRoute!;
        TaxiRoute route = RouteOf([.. staged.Segments], ReferenceEquals(aircraft, stage.Aircraft) ? staged.HoldShortPoints : []);
        int at = route.Segments.FindIndex(segment => segment.ToNodeId == stage.Bar.NodeId);
        double leftFt = shortFt;
        while (leftFt > (route.Segments[at].Edge.DistanceNm * GeoMath.FeetPerNm))
        {
            leftFt -= route.Segments[at].Edge.DistanceNm * GeoMath.FeetPerNm;
            at--;
        }

        LatLon end = route.Segments[at].Edge.ToNode.Position;
        double back = GeoMath.BearingTo(end, route.Segments[at].Edge.FromNode.Position);
        aircraft.Position = GeoMath.ProjectPoint(end, new TrueHeading(back), leftFt / GeoMath.FeetPerNm);
        route.CurrentSegmentIndex = at;
        aircraft.Ground.AssignedTaxiRoute = route;
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = aircraft.Phases?.AssignedRunway,
            DepartureClearance = aircraft.Phases?.DepartureClearance,
        };
        aircraft.Phases.Add(new TaxiingPhase());
        aircraft.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        int bar = route.Segments.FindIndex(segment => segment.ToNodeId == stage.Bar.NodeId);
        Assert.Equal(shortFt, route.RemainingDistanceFt(aircraft.Position, bar + 1), 2.0);
    }

    private static AircraftState HoldingAt(string callsign, GroundNode bar, string runway)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = bar.Position,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        var point = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = runway,
        };
        aircraft.Phases.Add(new HoldingShortPhase(point, HoldShortArrival.HeldShort));
        aircraft.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return aircraft;
    }

    /// <summary>
    /// A 28R departure holding at an uncleared 28L crossing its route ends beyond, so its line-up and takeoff already follow the hold.
    /// </summary>
    private static AircraftState HeldAt28LWithItsTakeoffInItsPhases(Stage stage)
    {
        AircraftState holder = HoldingAt(Holder, OakBars.Bar28LOnBFarFrom28R(stage.Layout), "28L/10R");
        PhaseList phases = holder.Phases!;
        phases.AssignedRunway = End28R(stage.Pavement);
        phases.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        phases.Add(new LineUpPhase());
        phases.Add(new TakeoffPhase());
        return holder;
    }
}
