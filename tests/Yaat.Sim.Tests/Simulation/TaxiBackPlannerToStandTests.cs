using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The way off the runway to the nearest free stand that is planned for a pilot who gave up his takeoff.</summary>
[Collection("NavDbMutator")]
public class TaxiBackPlannerToStandTests(ITestOutputHelper output)
{
    private const string Pilot = "SWA200";

    [Fact]
    public void ARejectAtSfo28R_PlansToAFreeStandWithoutTouchingHisRunway()
    {
        if (Rejected() is not { } room)
        {
            return;
        }

        List<AircraftState> others = Others(room);

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(Plan(room, Occupied(room), others));

        string stand = Assert.IsType<string>(plan.Route.DestinationParking);
        Assert.DoesNotContain(stand, ArrivalParkingPicker.TakenSpots(others, Pilot));
        Assert.Equal(room.Layout.FindParkingByName(stand)!.Id, plan.Route.Segments[^1].ToNodeId);
        Assert.Equal(plan.ExitPath[^1].Id, plan.Route.Segments[0].FromNodeId);
        AssertClearOfHisRunway(room, plan.Route);
        output.WriteLine($"exit {plan.Exit.Side} {plan.Exit.Taxiway}, stand {stand}, {plan.Route.TotalDistanceNm:F3} nm");
    }

    [Fact]
    public void WithThatExitsBarOccupied_TheNextExitIsTaken()
    {
        if (Rejected() is not { } room)
        {
            return;
        }

        List<AircraftState> others = Others(room);
        TaxiBackPlan first = Assert.IsType<TaxiBackPlan>(Plan(room, Occupied(room), others));

        TaxiBackPlan next = Assert.IsType<TaxiBackPlan>(Plan(room, [.. Occupied(room), first.ExitPath[^1].Id], others));

        Assert.Equal((ExitSide.Left, "T"), (first.Exit.Side, first.Exit.Taxiway));
        Assert.Equal((ExitSide.Left, "E"), (next.Exit.Side, next.Exit.Taxiway));
        AssertClearOfHisRunway(room, next.Route);
    }

    /// <summary>
    /// From a bar to the right of 28R the nearest free airline stand may lie across it, as it does from taxiway D's: that exit is
    /// passed by for one whose route stays clear.
    /// </summary>
    [Fact]
    public void WithOnlyRightSideExitsLeft_NoRouteAcrossHisRunwayIsPlanned()
    {
        if (Rejected() is not { } room)
        {
            return;
        }

        RunwayInfo own = room.RunwayHere("28R");
        IEnumerable<int> leftBars = room.Layout.GetRunwayHoldShortNodes("28R").Select(node => node.Id).Where(id => Side(room, own, id) < 0);

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(Plan(room, [.. Occupied(room), .. leftBars], Others(room)));

        AssertClearOfHisRunway(room, plan.Route);
        Assert.Equal((ExitSide.Right, "C3"), (plan.Exit.Side, plan.Exit.Taxiway));
    }

    [Fact]
    public void WithNoFreeStand_ThereIsNoPlan()
    {
        if (Rejected() is not { } room)
        {
            return;
        }

        List<AircraftState> others =
        [
            .. room
                .Layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is { Length: > 0 }))
                .Select((n, i) => ParkedOn($"UAL{i}", n.Name!.Trim())),
        ];

        Assert.Null(Plan(room, Occupied(room), others));
    }

    [Fact]
    public void TheSameState_GivesTheSamePlan()
    {
        if (Rejected() is not { } room)
        {
            return;
        }

        List<AircraftState> others = Others(room);

        TaxiBackPlan first = Assert.IsType<TaxiBackPlan>(Plan(room, Occupied(room), others));
        TaxiBackPlan second = Assert.IsType<TaxiBackPlan>(Plan(room, Occupied(room), others));

        Assert.Equal(Describe(first), Describe(second));
    }

    private static TaxiBackPlan? Plan(SfoDepartureRoom room, HashSet<int> occupied, IReadOnlyList<AircraftState> others) =>
        TaxiBackPlanner.PlanToStand(room.Aircraft(Pilot), room.Layout, occupied, others, NavigationDatabase.Instance.AirportSidecars);

    private static string Describe(TaxiBackPlan plan) =>
        $"{plan.Exit.Side} {plan.Exit.Taxiway} {plan.Route.DestinationParking}: "
        + string.Join(' ', plan.Route.Segments.Select(segment => segment.ToNodeId));

    private static HashSet<int> Occupied(SfoDepartureRoom room) => [.. room.Engine.ComputeOccupiedHoldShortNodes()];

    private static List<AircraftState> Others(SfoDepartureRoom room) => [.. room.Engine.World.GetSnapshot()];

    private static AircraftState ParkedOn(string callsign, string stand)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Ground = new AircraftGroundOps { ParkingSpot = stand },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        return aircraft;
    }

    /// <summary>No segment runs along 28R or passes from one side of it to the other, and no hold short of the route is to cross it.</summary>
    private static void AssertClearOfHisRunway(SfoDepartureRoom room, TaxiRoute route)
    {
        RunwayInfo own = room.RunwayHere("28R");
        double lengthFt = own.PavementLengthFt;
        Assert.DoesNotContain(route.Segments, segment => segment.Edge.Edge.IsRunwayCenterline && segment.Edge.Edge.MatchesRunway("28R"));
        Assert.DoesNotContain(
            route.Segments,
            segment =>
                (GateTraffic.AlongFt(room.Layout.Nodes[segment.FromNodeId].Position, own) is var along)
                && (along >= 0)
                && (along <= lengthFt)
                && (Side(room, own, segment.FromNodeId) * Side(room, own, segment.ToNodeId) < 0)
        );
        Assert.DoesNotContain(
            route.HoldShortPoints,
            bar => (bar.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(bar.TargetName!).Overlaps(own.Id)
        );
    }

    private static int Side(SfoDepartureRoom room, RunwayInfo runway, int nodeId) =>
        Math.Sign(GeoMath.SignedCrossTrackDistanceNm(room.Layout.Nodes[nodeId].Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading));

    /// <summary>The pilot taxied to 28R, rolled, and had his takeoff cancelled in time to stop near 4,500 ft down it.</summary>
    private static SfoDepartureRoom? Rejected()
    {
        TestVnasData.EnsureInitialized();
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return null;
        }

        room.Aircraft(Pilot).AircraftType = "B738";
        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", 15);
        RunwayInfo own = room.RunwayHere("28R");
        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && (StopsAtFt(pilot, own) >= 4500), 300), "never rolled");
        room.Send(Pilot, "CTOC");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingInPositionPhase, 120), "never stopped");
        Assert.InRange(GateTraffic.AlongFt(pilot.Position, own), 4100, 4900);
        return room;
    }

    /// <summary>About where he would stop if the takeoff were cancelled now: three seconds of reaction, then the brakes.</summary>
    private static double StopsAtFt(AircraftState pilot, RunwayInfo runway)
    {
        double feetPerSecond = pilot.GroundSpeed * GateTiming.KtSecondsToFt;
        return GateTraffic.AlongFt(pilot.Position, runway) + (3 * feetPerSecond) + (feetPerSecond * feetPerSecond / 18);
    }
}
