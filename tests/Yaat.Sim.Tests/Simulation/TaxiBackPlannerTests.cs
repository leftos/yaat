using System.Text.Json;
using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The way off the runway and back to its beginning that is planned for a pilot who gave up his takeoff.</summary>
[Collection("NavDbMutator")]
public class TaxiBackPlannerTests
{
    private const string Pilot = "SWA200";
    private const string Crosser = "SWA300";
    private const double AtTheBeginningFt = 150;

    public TaxiBackPlannerTests() => TestVnasData.EnsureInitialized();

    /// <summary>
    /// He leaves by the first exit ahead, on either side, from which a taxi route reaches a line at the beginning of his runway, crossing
    /// <paramref name="crossed"/> on the way and never his own.
    /// </summary>
    [Theory]
    [InlineData("SFO", "B738", "28R", 1000, "N", ExitSide.Right, "")]
    [InlineData("SFO", "B738", "28R", 2700, "D", ExitSide.Right, "1L 1R")]
    [InlineData("SFO", "B738", "1L", 1000, "G", ExitSide.Left, "")]
    [InlineData("SFO", "B738", "1L", 2600, "F", ExitSide.Left, "")]
    [InlineData("SFO", "B738", "1L", 5200, "C", ExitSide.Left, "28R 28L")]
    [InlineData("OAK", "B738", "30", 1000, "W4", ExitSide.Right, "")]
    [InlineData("OAK", "B738", "30", 5100, "W5", ExitSide.Right, "")]
    [InlineData("OAK", "C172", "28R", 1000, "E", ExitSide.Right, "")]
    [InlineData("SFO", "B77W", "28R", 2650, "D", ExitSide.Right, "1L 1R")]
    public void LeavesByTheFirstExitFromWhichARouteReachesTheBeginning(
        string airport,
        string type,
        string runway,
        double stopFt,
        string taxiway,
        ExitSide side,
        string crossed
    )
    {
        if (Stopped(airport, type, runway, stopFt) is not { } room)
        {
            return;
        }

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));

        Assert.Equal((taxiway, side), (plan.Exit.Taxiway, plan.Exit.Side));
        AssertReachesTheBeginning(room, plan, runway);
        Assert.Equal(
            crossed.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            plan.Route.HoldShortPoints.Where(bar => bar.Reason == HoldShortReason.RunwayCrossing).Select(bar => End(crossed, bar.TargetName!))
        );
    }

    [Fact]
    public void AnExitWhereACrosserHolds_IsPassedBy()
    {
        if (Stopped("SFO", "B738", "28R", 1000) is not { } room)
        {
            return;
        }

        RunwayInfo runway = room.RunwayHere("28R");
        GroundNode north = room.Layout.Nodes.Values.Single(node =>
            RunwayOccupancy.IsBarOf(room.Layout, node.Id, runway)
            && node.Edges.Exists(edge => edge.TaxiwayName == "N")
            && (GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading) > 0)
        );
        room.HoldShortAt(Crosser, "28R", north);

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));

        Assert.Equal(("D", ExitSide.Right), (plan.Exit.Taxiway, plan.Exit.Side));
        AssertReachesTheBeginning(room, plan, "28R");
    }

    /// <summary>N leaves SFO 28R about 2,306 ft down it: taken from just short of there, passed by from just past it.</summary>
    [Theory]
    [InlineData(2256, "N")]
    [InlineData(2356, "D")]
    public void AnExitJustBehindHisNose_IsNotTaken(double standsAtFt, string taxiway)
    {
        if (Stopped("SFO", "B738", "28R", 1000) is not { } room)
        {
            return;
        }

        room.Aircraft(Pilot).Position = GateTraffic.PointAlong(room.RunwayHere("28R"), standsAtFt);

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));

        Assert.Equal((taxiway, ExitSide.Right), (plan.Exit.Taxiway, plan.Exit.Side));
    }

    [Fact]
    public void WithEveryBarOfTheRunwayOccupied_ThereIsNoPlan()
    {
        if (Stopped("SFO", "B738", "28R", 1000) is not { } room)
        {
            return;
        }

        HashSet<int> all = [.. room.Layout.GetRunwayHoldShortNodes("28R").Select(node => node.Id)];

        Assert.Null(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, all));
    }

    [Fact]
    public void WithoutARejectedTakeoff_ThereIsNoPlan()
    {
        if (Stopped("SFO", "B738", "28R", 1000) is not { } room)
        {
            return;
        }

        room.Aircraft(Pilot).Ground.RejectedTakeoff = null;

        Assert.Null(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));
    }

    [Fact]
    public void Planning_ChangesNothing_AndAnswersTheSameTwice()
    {
        if (Stopped("SFO", "B738", "28R", 2700) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        string before = JsonSerializer.Serialize(pilot.ToSnapshot());
        HashSet<int> occupied = Occupied(room);
        int[] barsBefore = [.. occupied];

        TaxiBackPlan first = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(pilot, room.Layout, occupied));
        TaxiBackPlan second = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(pilot, room.Layout, occupied));

        Assert.Equal(before, JsonSerializer.Serialize(pilot.ToSnapshot()));
        Assert.Equal(barsBefore, occupied);
        Assert.Equal(Describe(first), Describe(second));
    }

    private static string Describe(TaxiBackPlan plan) =>
        $"{plan.Exit.Side} {plan.Exit.Taxiway}: "
        + string.Join(' ', plan.Route.Segments.Select(segment => segment.ToNodeId))
        + " | "
        + string.Join(' ', plan.Route.HoldShortPoints.Select(bar => $"{bar.NodeId} {bar.Reason} {bar.TargetName}"));

    [Fact]
    public void AnExitTooShortForHisType_IsNeverThePlan()
    {
        if (Placed("SFO", "B77W", "1L", 500) is not { } room)
        {
            return;
        }

        int shortBar = BarOn(room, "1L", "C", ExitSide.Right);
        HashSet<int> allButTheShortOne = [.. room.Layout.GetRunwayHoldShortNodes("1L").Select(node => node.Id).Where(id => id != shortBar)];

        Assert.Null(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, allButTheShortOne));
    }

    [Fact]
    public void AnExitThatTurnsBack_IsPassedByForAForwardOne()
    {
        if (Placed("OAK", "B738", "15", 2500) is not { } room)
        {
            return;
        }

        Assert.Null(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));
    }

    [Fact]
    public void OfTheTwoSidesOfOneCrossing_TheOneWithFewerRunwayCrossingsIsTaken()
    {
        if (Placed("SFO", "B738", "1L", 4000) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        TaxiBackPlan taken = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(pilot, room.Layout, Occupied(room)));
        HashSet<int> without = [.. Occupied(room), BarOn(room, "1L", "C", ExitSide.Left)];
        TaxiBackPlan other = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(pilot, room.Layout, without));

        Assert.Equal(("C", ExitSide.Left), (taken.Exit.Taxiway, taken.Exit.Side));
        Assert.Equal(("C", ExitSide.Right), (other.Exit.Taxiway, other.Exit.Side));
        Assert.True(Crossings(taken) < Crossings(other), $"{Crossings(taken)} crossings taken, {Crossings(other)} passed by");
    }

    [Fact]
    public void FromAnIntersectionDeparture_HeStillGoesBackToTheBeginning()
    {
        if (Placed("SFO", "B738", "1L", 5000) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        GroundNode intersection = room.Bar("1L", 3000);
        pilot.Ground.RejectedTakeoff = pilot.Ground.RejectedTakeoff! with { DepartureBarNodeId = intersection.Id };

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(pilot, room.Layout, Occupied(room)));

        Assert.Equal(("C", ExitSide.Left), (plan.Exit.Taxiway, plan.Exit.Side));
        AssertReachesTheBeginning(room, plan, "1L");
    }

    [Fact]
    public void WithoutADepartureBar_TheRunwaysFirstBarMarksTheBeginning()
    {
        if (Placed("SFO", "B738", "28R", 1000) is not { } room)
        {
            return;
        }

        TaxiBackPlan plan = Assert.IsType<TaxiBackPlan>(TaxiBackPlanner.Plan(room.Aircraft(Pilot), room.Layout, Occupied(room)));

        Assert.Equal(("N", ExitSide.Right), (plan.Exit.Taxiway, plan.Exit.Side));
        AssertReachesTheBeginning(room, plan, "28R");
    }

    /// <summary>The pilot stopped <paramref name="atFt"/> down the runway with a takeoff given up, having entered by no holding position.</summary>
    private static SfoDepartureRoom? Placed(string airport, string type, string runway, double atFt)
    {
        string[] stands = airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["25", "27", "29", "31"];
        if (SfoDepartureRoom.LoadAt(airport, stands, null) is not { } room)
        {
            return null;
        }

        AircraftState pilot = room.LineUpAt(Pilot, runway, atFt);
        pilot.AircraftType = type;
        pilot.Ground.RejectedTakeoff = new RejectedTakeoffRecord
        {
            StoppedAtSeconds = room.Now,
            PeakGroundSpeedKts = 80,
            Runway = runway,
            DepartureBarNodeId = null,
            Departure = new Yaat.Sim.Commands.DefaultDeparture(),
            AssignedAltitude = null,
            ByController = true,
        };
        return room;
    }

    private static int BarOn(SfoDepartureRoom room, string runway, string taxiway, ExitSide side)
    {
        RunwayInfo own = room.RunwayHere(runway);
        return room
            .Layout.GetRunwayHoldShortNodes(runway)
            .Single(node =>
                node.Edges.Exists(edge => edge.TaxiwayName == taxiway)
                && (
                    (GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(own, 0), own.TrueHeading) > 0)
                    == (side == ExitSide.Right)
                )
            )
            .Id;
    }

    private static int Crossings(TaxiBackPlan plan) => plan.Route.HoldShortPoints.Count(bar => bar.Reason == HoldShortReason.RunwayCrossing);

    private static HashSet<int> Occupied(SfoDepartureRoom room) => [.. room.Engine.ComputeOccupiedHoldShortNodes()];

    private static string End(string crossed, string target) =>
        crossed.Split(' ').FirstOrDefault(end => RunwayIdentifier.Parse(target).Contains(end)) ?? target;

    private static void AssertReachesTheBeginning(SfoDepartureRoom room, TaxiBackPlan plan, string runway)
    {
        RunwayInfo own = room.RunwayHere(runway);
        HoldShortPoint last = plan.Route.HoldShortPoints[^1];
        Assert.Equal(HoldShortReason.DestinationRunway, last.Reason);
        Assert.InRange(GateTraffic.AlongFt(room.Layout.Nodes[last.NodeId].Position, own), 0, AtTheBeginningFt);
        Assert.Equal(last.NodeId, plan.Route.Segments[^1].ToNodeId);
        Assert.DoesNotContain(plan.Route.Segments, segment => segment.Edge.Edge.IsRunwayCenterline);
        Assert.DoesNotContain(
            plan.Route.HoldShortPoints,
            bar => (bar.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(bar.TargetName!).Overlaps(own.Id)
        );
    }

    /// <summary>The pilot taxied to the runway's beginning, rolled, and had his takeoff cancelled in time to stop near <paramref name="stopFt"/>.
    /// </summary>
    private static SfoDepartureRoom? Stopped(string airport, string type, string runway, double stopFt)
    {
        string[] stands = airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["25", "27", "29", "31"];
        if (SfoDepartureRoom.LoadAt(airport, stands, null) is not { } room)
        {
            return null;
        }

        room.Aircraft(Pilot).AircraftType = type;
        AircraftState pilot = room.TaxiTowards(Pilot, runway, "CTO", 15);
        RunwayInfo own = room.RunwayHere(runway);
        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && (StopsAtFt(pilot, own) >= stopFt), 300), "never rolled");
        room.Send(Pilot, "CTOC");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingInPositionPhase, 120), "never stopped");
        Assert.InRange(GateTraffic.AlongFt(pilot.Position, own), stopFt - 400, stopFt + 400);
        return room;
    }

    /// <summary>About where he would stop if the takeoff were cancelled now: three seconds of reaction, then the brakes.</summary>
    private static double StopsAtFt(AircraftState pilot, RunwayInfo runway)
    {
        double feetPerSecond = pilot.GroundSpeed * GateTiming.KtSecondsToFt;
        return GateTraffic.AlongFt(pilot.Position, runway) + (3 * feetPerSecond) + (feetPerSecond * feetPerSecond / 18);
    }
}
