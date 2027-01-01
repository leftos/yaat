using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>What Yaat.Sim tells the core of each aircraft for the route check, on the real OAK layout.</summary>
public class TrafficRowsTests
{
    private const string Subject = "SWA100";
    private const string Lead = "UAL200";
    private const string First = "AAL1";
    private const string Second = "DAL2";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TrafficRowsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Taxiing_GivesWhereItIs_ItsRouteAndItsSize()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        route.CurrentSegmentIndex = 1;
        oak.Engine.Scenario!.CommandRunDelayMaxSeconds = 7;

        TrafficPicture picture = PictureOf(oak, aircraft);
        AircraftPicture row = Assert.Single(picture.Aircraft);

        Assert.Equal(7, picture.ReactionSeconds);
        Assert.Equal(AircraftLength.ResolveFt("B738"), row.Kind.LengthFt);
        Assert.Equal(AircraftFootprint.ResolveWingspanFt("B738"), row.Kind.WingspanFt);
        Assert.Equal(CategoryPerformance.TaxiSpeed(AircraftCategory.Jet), row.Kind.TaxiSpeedKts);
        Assert.Equal(FieldFrame.Of(oak.Layout).Project(aircraft.Position), row.Position);
        Assert.Equal(Math.Sin(aircraft.TrueHeading.ToRadians()), row.Facing!.Value.East, 1e-12);
        Assert.Equal(Math.Cos(aircraft.TrueHeading.ToRadians()), row.Facing!.Value.North, 1e-12);
        Assert.Null(row.OnMovementArea);
        Assert.False(row.UsingRunway);
        Assert.Empty(row.HeldUpBy);
        Assert.Empty(row.Told);
        Assert.NotEqual(0, row.RouteNumber);
        Assert.Equal(0.0, row.Route!.StartsInSeconds);
        Assert.Equal(FeetBetween(aircraft.Position, route.Segments[1].Edge.ToNode.Position), row.Route.LegLeftFt);
    }

    [Fact]
    public void LegThatCutsACorner_GivesTheDistanceLeftToIt()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        int curved = route.Segments.FindIndex(segment => (segment.Edge.Edge is GroundArc arc) && (arc.Corner() is not null));
        int straight = route.Segments.FindIndex(segment => segment.Edge.Edge is GroundEdge);
        GroundNode corner = ((GroundArc)route.Segments[curved].Edge.Edge).Corner()!.Value.Node;

        route.CurrentSegmentIndex = curved;
        Assert.Equal(FeetBetween(aircraft.Position, corner.Position), RowOf(oak, aircraft).Route!.CornerLeftFt);
        route.CurrentSegmentIndex = straight;
        Assert.Null(RowOf(oak, aircraft).Route!.CornerLeftFt);
        route.CurrentSegmentIndex = route.Segments.Count;
        Assert.Null(RowOf(oak, aircraft).Route!.LegLeftFt);
    }

    [Theory]
    [InlineData("told to hold position")]
    [InlineData("told to give way")]
    [InlineData("yields by itself")]
    [InlineData("stopped at a bar")]
    public void Holding_NothingSaysWhenItMoves(string why)
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        Assert.Equal(0.0, RowOf(oak, aircraft).Route!.StartsInSeconds);
        switch (why)
        {
            case "told to hold position":
                aircraft.Ground.Hold = HoldDirective.HoldPosition;
                break;
            case "told to give way":
                aircraft.Ground.Hold = HoldDirective.GiveWay(First);
                break;
            case "yields by itself":
                aircraft.Ground.AutoYieldTarget = First;
                break;
            case "stopped at a bar":
                var bar = new HoldShortPoint
                {
                    NodeId = aircraft.Ground.AssignedTaxiRoute!.Segments[^1].ToNodeId,
                    Reason = HoldShortReason.ExplicitHoldShort,
                };
                InPhase(aircraft, new HoldingShortPhase(bar, HoldShortArrival.HeldShort));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test");
        }

        Assert.Null(RowOf(oak, aircraft).Route!.StartsInSeconds);
    }

    [Fact]
    public void Holding_NamesWhomItWaitsFor_InOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        aircraft.Ground.AutoYieldTarget = Second;
        aircraft.Ground.Hold = HoldDirective.GiveWay(First);
        Assert.Equal([new HeldUp(First, HoldCause.ToldToGiveWay), new HeldUp(Second, HoldCause.Yields)], RowOf(oak, aircraft).HeldUpBy);

        aircraft.Ground.Hold = HoldDirective.GiveWay(Second);
        Assert.Equal([new HeldUp(Second, HoldCause.Yields), new HeldUp(Second, HoldCause.ToldToGiveWay)], RowOf(oak, aircraft).HeldUpBy);

        aircraft.Ground.AutoYieldTarget = "";
        aircraft.Ground.Hold = HoldDirective.HoldPosition;
        Assert.Empty(RowOf(oak, aircraft).HeldUpBy);
    }

    [Fact]
    public void Following_GivesTheRouteItDrives_AndTheNumberOfTheOneItIsAssigned()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState lead = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Lead, oak.At("T", "S"), oak.At("U", "T"));
        AircraftState follower = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Subject, oak.At("T", "S1"), oak.At("U", "T"));
        Send(oak, lead, "TAXI T U W W1 30");
        Send(oak, follower, "TAXI T U W W3 30");
        TaxiRoute assigned = follower.Ground.AssignedTaxiRoute!;
        int number = RowOf(oak, follower).RouteNumber;
        Send(oak, follower, $"FOLLOWG {Lead}");
        AiTestFixture.TickUntil(oak.Engine, Subject, ac => ac.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null }, 120);
        TaxiRoute driven = FollowingPhase.DrivenRouteOf(follower)!;
        Assert.NotEqual(assigned.Segments.Select(segment => segment.ToNodeId), driven.Segments.Select(segment => segment.ToNodeId));

        AircraftPicture row = RowOf(oak, follower);

        Assert.Equal(PlaceKind.Following, row.Place.Kind);
        Assert.Equal(driven.Segments.Select(segment => segment.ToNodeId), row.Route!.Legs.Select(leg => leg.To));
        Assert.Equal(driven.CurrentSegmentIndex, row.Route.LegsDriven);
        Assert.Same(assigned, follower.Ground.AssignedTaxiRoute);
        Assert.Equal(number, row.RouteNumber);
    }

    [Fact]
    public void RouteNumber_IsTheAssignedRoutes_NotItsLengthOrProgress()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        int number = RowOf(oak, aircraft).RouteNumber;

        route.CurrentSegmentIndex++;
        route.Segments.Add(route.Segments[^1]);
        Assert.Equal(number, RowOf(oak, aircraft).RouteNumber);

        aircraft.Ground.AssignedTaxiRoute = new TaxiRoute { Segments = [.. route.Segments], HoldShortPoints = [] };
        Assert.NotEqual(number, RowOf(oak, aircraft).RouteNumber);
        aircraft.Ground.AssignedTaxiRoute = null;
        Assert.Equal(0, RowOf(oak, aircraft).RouteNumber);
        aircraft.Ground.AssignedTaxiRoute = route;
        Assert.Equal(number, RowOf(oak, aircraft).RouteNumber);
    }

    [Fact]
    public void Deferrals_AreToldInOrder_WithWhoGaveThemAndWhomTheyWaitFor()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Subject, oak.At("W", "B"), oak.At("U", "W"));
        aircraft.DeferredDispatches.Add(new DeferredDispatch(5.0, Parsed("HOLD")) { IsReactionDelay = true });
        aircraft.DeferredDispatches.Add(new DeferredDispatch(5.0, Parsed("TAXI W W1 30")) { IsControllerAi = true, GiveWayTarget = First });
        aircraft.DeferredDispatches.Add(new DeferredDispatch(5.0, Parsed("TAXIAUTO 30")));

        Assert.Equal(
            [
                new PendingOrder(OrderKind.Other, null, FromAi: false),
                new PendingOrder(OrderKind.Taxi, First, FromAi: true),
                new PendingOrder(OrderKind.Taxi, null, FromAi: false),
            ],
            RowOf(oak, aircraft).Told
        );
    }

    [Fact]
    public void Airborne_HasNoPlaceOnTheField()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        LatLon over = oak.At("W", "B");

        AircraftPicture row = RowOf(oak, AiTestFixture.Airborne(Subject, over.Lat, over.Lon, 3000));

        Assert.Null(row.Position);
        Assert.Null(row.Facing);
        Assert.Null(row.Route);
        Assert.Null(row.OnMovementArea);
        Assert.False(row.UsingRunway);
        Assert.Equal(0, row.RouteNumber);
    }

    [Fact]
    public void Parked_IsOffTheMovementArea_WithNothingToDo()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState parked = oak.Engine.FindAircraft(AiTestFixture.Callsign)!;

        AircraftPicture row = RowOf(oak, parked);

        Assert.Equal(PlaceKind.Stand, row.Place.Kind);
        Assert.Equal(FieldFrame.Of(oak.Layout).Project(parked.Position), row.Position);
        Assert.NotNull(row.Facing);
        Assert.False(row.OnMovementArea);
        Assert.Null(row.Route);
        Assert.Empty(row.Told);
        Assert.Empty(row.HeldUpBy);
    }

    [Fact]
    public void MovedOffTheRamp_IsOnTheMovementAreaFromThen()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = oak.Engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.False(RowOf(oak, aircraft).OnMovementArea);

        aircraft.Position = oak.At("W", "B");

        Assert.True(RowOf(oak, aircraft).OnMovementArea);
    }

    /// <summary>One that taxies on may be told to wait for another before its next order, and is then judged where it is.</summary>
    [Fact]
    public void OnMovementArea_IsSaidOfAnAircraftThatMayBeInTheWayWhereItIs()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = Taxiing(oak);
        Assert.Null(RowOf(oak, aircraft).OnMovementArea);

        aircraft.Ground.AutoYieldTarget = First;
        Assert.True(RowOf(oak, aircraft).OnMovementArea);
        aircraft.Ground.AutoYieldTarget = null;
        aircraft.DeferredDispatches.Add(new DeferredDispatch(5.0, Parsed("HOLD")) { GiveWayTarget = First });
        Assert.True(RowOf(oak, aircraft).OnMovementArea);
        aircraft.DeferredDispatches.Clear();
        aircraft.DeferredDispatches.Add(new DeferredDispatch(5.0, Parsed("TAXI W U TE @29 GIVEWAY AAL1")) { IsReactionDelay = true });
        Assert.True(RowOf(oak, aircraft).OnMovementArea);
        aircraft.DeferredDispatches.Clear();
        aircraft.Ground.AssignedTaxiRoute!.CurrentSegmentIndex = aircraft.Ground.AssignedTaxiRoute.Segments.Count;
        Assert.True(RowOf(oak, aircraft).OnMovementArea);
        InPhase(aircraft, new TakeoffPhase());
        Assert.Null(RowOf(oak, aircraft).OnMovementArea);
    }

    [Fact]
    public void RollingTaxier_IsOnTheMovementArea()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Subject, oak.At("W", "B"), oak.At("U", "W"));
        Send(oak, aircraft, "TAXI W U TE @29");
        AiTestFixture.TickUntil(oak.Engine, Subject, ac => ac.GroundSpeed > 1, 120);

        AircraftPicture row = RowOf(oak, aircraft);

        Assert.NotNull(row.Route!.StartsInSeconds);
        Assert.True(row.OnMovementArea);
        Assert.True(row.Rolling);
    }

    [Fact]
    public void RollingOnTheRamp_IsOffTheMovementArea()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = oak.Engine.FindAircraft(AiTestFixture.Callsign)!;
        Send(oak, aircraft, "TAXIAUTO 30");
        AiTestFixture.TickUntil(oak.Engine, aircraft.Callsign, ac => ac.GroundSpeed > 1, 120);

        AircraftPicture row = RowOf(oak, aircraft);

        Assert.NotNull(row.Route!.StartsInSeconds);
        Assert.False(row.OnMovementArea);
        Assert.True(row.Rolling);
    }

    [Fact]
    public void MovementArea_IsWorkedOutWhenRead_ForWhereTheAircraftStoodThen()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState parked = oak.Engine.FindAircraft(AiTestFixture.Callsign)!;
        AircraftPicture row = RowOf(oak, parked);
        Assert.False(row.OnMovementAreaAnswer.IsValueCreated);

        parked.Position = oak.At("W", "B");

        Assert.False(row.OnMovementArea);
    }

    [Fact]
    public void StandingOnItsRoute_IsNotRolling()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();

        AircraftPicture row = RowOf(oak, Taxiing(oak));

        Assert.NotNull(row.Route!.StartsInSeconds);
        Assert.False(row.Rolling);
    }

    [Fact]
    public void UsingRunway_IsForTheRunwaysUsers_NotForOneStoppedOnItsExit()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Subject, oak.At("W", "B"), oak.At("U", "W"));
        Phase[] onTheRunway =
        [
            new LandingPhase(),
            new HelicopterLandingPhase(),
            new TouchAndGoPhase(),
            new StopAndGoPhase(),
            new LowApproachPhase(),
            new LineUpPhase(),
            new LinedUpAndWaitingPhase(),
            new TakeoffPhase(),
            new RejectedTakeoffPhase(10),
            new RunwayExitPhase(),
        ];
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30")!;
        Phase[] offIt =
        [
            ExitPhaseFixture.ExitOffTheCentreline(runway),
            new HoldingAfterExitPhase(),
            new CrossingRunwayPhase(1, 2, null),
            new TaxiingPhase(),
        ];

        Assert.All(onTheRunway, phase => Assert.True(UsesRunwayIn(phase)));
        Assert.All(offIt, phase => Assert.False(UsesRunwayIn(phase)));

        bool UsesRunwayIn(Phase phase)
        {
            InPhase(aircraft, phase);
            return RowOf(oak, aircraft).UsingRunway;
        }
    }

    /// <summary>An aircraft that says only where it departs from still stands on the layout the engine resolves for it.</summary>
    [Fact]
    public void FieldId_IsTheFieldOfTheLayoutTheAircraftIsOn()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        var aircraft = new AircraftState
        {
            Callsign = Subject,
            AircraftType = "B738",
            Position = oak.At("W", "B"),
            IsOnGround = true,
        };
        aircraft.FlightPlan.Departure = "KOAK";
        Assert.Same(oak.Layout, oak.Engine.ResolveGroundLayout(aircraft));

        Assert.Equal("OAK", RowOf(oak, aircraft).FieldId);
    }

    private sealed record Oak(SimulationEngine Engine, AirportGroundLayout Layout, AiPositionConfig Ground)
    {
        public LatLon At(string a, string b) => GroundNodeOf(Layout.FindIntersectionNode(a, b), $"{a}/{b} intersection").Position;
    }

    private Oak NewOak()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, []);
        AircraftState parked = engine.FindAircraft(AiTestFixture.Callsign)!;
        return new Oak(engine, engine.ResolveGroundLayout(parked)!, TestAiPositions.OakGround(_zoa!));
    }

    private static AircraftState Taxiing(Oak oak)
    {
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Subject, oak.At("W", "B"), oak.At("U", "W"));
        Send(oak, aircraft, "TAXI W U TE @29");
        InPhase(aircraft, new TaxiingPhase());
        return aircraft;
    }

    private static void Send(Oak oak, AircraftState aircraft, string command)
    {
        CommandResult result = oak.Engine.SendCommand(aircraft.Callsign, command);
        Assert.True(result.Success, $"{aircraft.Callsign} {command}: {result.Message}");
    }

    private static void InPhase(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        phase.Status = PhaseStatus.Active;
    }

    private static CompoundCommand Parsed(string command) => CommandParser.ParseCompound(command).Value!;

    private static double FeetBetween(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    private static AircraftPicture RowOf(Oak oak, AircraftState aircraft) => Assert.Single(PictureOf(oak, aircraft).Aircraft);

    private static TrafficPicture PictureOf(Oak oak, AircraftState aircraft) =>
        PictureBuilder.Build(new RuleProbe(oak.Engine, oak.Ground).Scope([aircraft], 1000), new DeparturePosition());
}
