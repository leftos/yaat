using Xunit;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>A taxi that waits for the one aircraft in its way, from the instruction until that aircraft has passed.</summary>
public partial class GroundRouteCheckTests
{
    private const string AgainstTheAsker = "TAXI W U TE @29";

    /// <summary>
    /// The asker at T/S1 wants U, which the other drives the other way, or is still on its way to: it waits where it is until the other has
    /// left U.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeadOnOnU_IsClearedBehind(bool isOnU)
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState departure, AircraftState arrival) = OneRolling(AgainstTheAsker);
        if (isOnU)
        {
            TickUntilOnU(stage);
        }

        Assert.Equal(isOnU ? "U" : "W", arrival.Ground.CurrentTaxiway);
        TaxiRoute wanted = RouteOf(stage, departure, "TAXI T U W 30");
        Assert.True(arrival.GroundSpeed > 1, $"{arrival.GroundSpeed:F1} kt");
        Assert.Equal([TaxiConflictKind.HeadOn], ConflictKindsWith(stage, departure, arrival, wanted));
        HashSet<(int, int)> opposed = [.. NodesOf(arrival.Ground.AssignedTaxiRoute!).Select(leg => (leg.To, leg.From)).Intersect(NodesOf(wanted))];
        HashSet<(int, int)> opposedForTheArrival = [.. opposed.Select(leg => (leg.Item2, leg.Item1))];

        GroundBrainRun run = RunUntil(
            stage,
            (departure, arrival),
            () => HoldsShortOfItsRunway(departure) && (arrival.Phases?.CurrentPhase is AtParkingPhase),
            () => Assert.False(IsOnAny(departure, opposed) && IsOnAny(arrival, opposedForTheArrival), "both on the stretch they share")
        );

        Assert.Equal("BEHIND SWA100 TAXI T U W 30", Assert.Single(run.Sink.Issued, issued => issued.Callsign == Departure).Canonical);
    }

    /// <summary>A jet rolls out of the stand beside the asker's onto TE, a ramp lane, and the asker comes along TE to that place.</summary>
    [Fact]
    public void JetRollingOntoTheSameRampLane_HoldsNobody()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = ParkedOn(stage, Departure, "25");
        AircraftState other = ParkedOn(stage, Arrival, "24");
        Taxi(stage, other, "TAXI TE U W 30");
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);
        var enteredFrom = NodesOf(other.Ground.AssignedTaxiRoute!).ToDictionary(leg => leg.To, leg => leg.From);
        TaxiRoute wanted = RoutersRoute(stage, departure, TaxiDestination.ToRunway("30"));
        TaxiRouteSegment meets = Assert.Single(
            wanted.Segments,
            segment => enteredFrom.TryGetValue(segment.ToNodeId, out int from) && (from != segment.FromNodeId)
        );
        Assert.All(meets.Edge.ToNode.Edges.OfType<GroundEdge>(), edge => Assert.Equal("TE", edge.TaxiwayName));

        Assert.Equal("TAXI TE U W 30", FirstAnswerTo(stage, departure, other));
    }

    /// <summary>Two departures in line on W, the second at speed some 1,000 ft behind the first: the asker joins W behind both or neither.</summary>
    [Fact]
    public void MergeOntoW_BeforeTwoInLine_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AircraftState lead = OnWBackFromB(stage, Arrival, 0);
        AircraftState second = OnWBackFromB(stage, SecondBlocker, 1000);
        AiTestFixture.TickUntil(stage.Engine, SecondBlocker, aircraft => aircraft.Ground.AutoYieldIsFollowing, HangGuardSeconds);
        Assert.True(second.GroundSpeed > 1, $"{second.GroundSpeed:F1} kt");

        Assert.Equal("STBY multiple aircraft on your route", FirstAnswerTo(stage, departure, lead, second));
    }

    /// <summary>The other reaches the place the asker joins W at some 50 s after it: the asker is long clear.</summary>
    [Fact]
    public void MergeOntoW_WellAheadOfTheOther_IsTaxiedPlain()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AircraftState other = OnWBackFromB(stage, Arrival, 3000);
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);

        Assert.Equal("TAXI T U W 30", FirstAnswerTo(stage, departure, other));
    }

    /// <summary>The asker at T/S1 joins W from U ahead of or behind one already on W: it moves up, and lets that one pass the junction.</summary>
    [Fact]
    public void MergeOntoW_GivesWayAtTheJunction()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState departure, AircraftState other) = OneRolling("TAXI W W1 30");
        TaxiRoute wanted = RouteOf(stage, departure, "TAXI T U W 30");
        Assert.Equal([TaxiConflictKind.Junction], ConflictKindsWith(stage, departure, other, wanted));
        List<int> othersNodes = [.. NodesOf(other.Ground.AssignedTaxiRoute!).Select(leg => leg.To)];
        int merge = NodesOf(wanted).Select(leg => leg.To).First(othersNodes.Contains);
        int mergeOfTheOther = othersNodes.IndexOf(merge);

        GroundBrainRun run = RunUntil(
            stage,
            (departure, other),
            () => departure.Ground.AssignedTaxiRoute is { } route && HasPassed(route, merge),
            () =>
                Assert.False(
                    departure.Ground.AssignedTaxiRoute is { } route
                        && HasPassed(route, merge)
                        && (other.Ground.AssignedTaxiRoute is { } othersRoute)
                        && (othersRoute.CurrentSegmentIndex <= mergeOfTheOther),
                    "the asker joined W ahead of the one it gives way to"
                )
        );

        Assert.Equal("TAXI T U W 30, GIVEWAY SWA100", Assert.Single(run.Sink.Issued, issued => issued.Callsign == Departure).Canonical);
    }

    /// <summary>
    /// What the release of a wait would do for the traffic: a head-on that has begun its stretch is waited for where the asker stands, a
    /// merge down the route. Nothing tells when one with no route has passed, and an asker in the other's path lets nobody pass.
    /// </summary>
    [Theory]
    [InlineData(AgainstTheAsker, "S1", TrafficConditionForm.Behind)]
    [InlineData("TAXI W W1 30", "S1", TrafficConditionForm.GiveWay)]
    [InlineData(null, "S1", null)]
    [InlineData(AgainstTheAsker, "U", null)]
    public void ConditionFor_IsTheFormTheReleaseKeeps(string? othersTaxi, string askerOnTAt, TrafficConditionForm? expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        bool isHeadOn = othersTaxi == AgainstTheAsker;
        AircraftState departure = At(stage, Departure, ("T", askerOnTAt), (askerOnTAt == "U") ? ("U", "W") : ("U", "T"));
        AircraftState other = At(stage, Arrival, ("W", "B"), ("U", "W"));
        if (othersTaxi is not null)
        {
            Taxi(stage, other, othersTaxi);
        }

        if (isHeadOn)
        {
            TickUntilOnU(stage);
        }

        Assert.Equal(expected, ConditionAsked(stage, departure, other, isHeadOn, legsOff: 0));
    }

    /// <summary>The release of the wait would name the place the two routes merge at, which is not where the conflict asked about is.</summary>
    [Fact]
    public void ConditionFor_APlaceTheReleaseDoesNotName_IsNone()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState departure, AircraftState other) = OneRolling("TAXI W W1 30");

        Assert.Equal(TrafficConditionForm.GiveWay, ConditionAsked(stage, departure, other, isHeadOn: false, legsOff: 0));
        Assert.Null(ConditionAsked(stage, departure, other, isHeadOn: false, legsOff: -1));
    }

    /// <summary>The traffic has left the stretch both drive, and its tail is clear: there is nothing left to wait for.</summary>
    [Fact]
    public void ConditionFor_TrafficThatHasPassed_IsNone()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState departure, AircraftState other) = OneRolling(AgainstTheAsker);
        TaxiRoute wanted = RouteOf(stage, departure, "TAXI T U W 30");
        AiTestFixture.TickUntil(
            stage.Engine,
            Arrival,
            _ => GroundConflictDetector.GiveWayRouteVerdictOf(departure, other, wanted) is { Clear: true },
            HangGuardSeconds
        );

        Assert.Null(ConditionAsked(stage, departure, other, isHeadOn: true, legsOff: 0));
    }

    /// <summary>
    /// The arrival comes down R1 to PCM3, whose stand lies some 60 ft from the place the departure from PCM1 meets its route: parked, its
    /// tail is still in the way, and nothing would ever end the wait.
    /// </summary>
    [Fact]
    public void ArrivalToAStandTooCloseToTheLane_IsNotWaitedFor()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI B R R1 @PCM3");
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);

        string answer = FirstAnswerTo(stage, ParkedOn(stage, Departure, "PCM1"), arrival);

        Assert.True(IsStandby(answer), answer);
    }

    /// <summary>
    /// Two arrivals in trail on B at SFO, for H: the leader to B14 drives over the corner of B and H, and the second, to A10, takes the
    /// curve that cuts it and comes back behind the leader.
    /// </summary>
    [Fact]
    public void LeaderThatTakesTheSquareCorner_HoldsNobodyBehindIt()
    {
        if (_zoa is null)
        {
            return;
        }

        const double wellAheadFt = 500;
        Stage stage = NewSfoStage();
        AircraftState leader = AtSfo(stage, Departure, ("F1", "B"), ("B", "H"));
        LatLon from = leader.Position;
        Taxi(stage, leader, "TAXI B H @B14");
        AiTestFixture.TickUntil(
            stage.Engine,
            Departure,
            aircraft => GeoMath.DistanceNm(from, aircraft.Position) * GeoMath.FeetPerNm > wellAheadFt,
            HangGuardSeconds
        );
        stage.Probe.World.Add(leader);
        AircraftState asker = AtSfo(stage, Arrival, ("F1", "B"), ("B", "H"));
        TaxiRoute wanted = RouteOf(stage, asker, "TAXI B H Y M1 M2 @A10");
        int corner = GroundNodeOf(stage.Layout.FindIntersectionNode("B", "H"), "B/H intersection").Id;
        Assert.Contains(NodesOf(leader.Ground.AssignedTaxiRoute!), leg => leg.To == corner);
        Assert.DoesNotContain(NodesOf(wanted), leg => leg.To == corner);
        Assert.Null(GroundConflictDetector.GiveWayJunctionOf(asker, leader, wanted));

        Assert.Equal("TAXI B H Y M1 M2 @A10", FirstAnswer(stage, asker, "A10"));
    }

    /// <summary>
    /// The departure joins B from A some 205 ft before the bar of 28L, and a B738 stopped there with its nose at the bar needs 214 ft to
    /// have its tail clear of that place. Cleared across, it drives on; not yet across 28R, it stops before it comes to B at A at all.
    /// </summary>
    [Theory]
    [InlineData("TAXI B 28L", "28R", null)]
    [InlineData("TAXI B W W1 30", "28R", null)]
    [InlineData("TAXI B W W1 30", "28R 28L", TrafficConditionForm.GiveWay)]
    [InlineData("TAXI B W W1 30", "28L", null)]
    public void TrafficThatStopsAtABar_IsWaitedForOnlyWithItsTailClear(string othersTaxi, string crosses, TrafficConditionForm? expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = At(stage, Departure, ("A", "C"), ("A", "B"));
        AircraftState other = At(stage, Arrival, ("B", "C"), ("B", "W"));
        Taxi(stage, other, othersTaxi);
        foreach (string runway in crosses.Split(' '))
        {
            Taxi(stage, other, $"CROSS {runway}");
        }

        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);

        Assert.Equal(expected, ConditionAsked(stage, departure, other, isHeadOn: false, legsOff: 0));
    }

    /// <summary>The traffic's bar, for its departure or a crossing not cleared, lies some 885 ft past the place the two routes meet.</summary>
    [Theory]
    [InlineData("TAXI D J 10L", HoldShortReason.DestinationRunway)]
    [InlineData("TAXI D J 10R", HoldShortReason.RunwayCrossing)]
    public void TrafficThatStopsAtABarWellPast_IsWaitedFor(string othersTaxi, HoldShortReason reason)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = At(stage, Departure, ("D", "K"), ("D", "C"));
        AircraftState other = At(stage, Arrival, ("D", "G"), ("D", "J"));
        Taxi(stage, other, othersTaxi);
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);
        HoldShortPoint next = other.Ground.AssignedTaxiRoute!.HoldShortPoints[0];
        Assert.Equal((reason, false), (next.Reason, next.IsCleared));

        Assert.Equal("BEHIND SWA100 TAXI D C B W 30", FirstAnswerTo(stage, departure, other));
    }

    /// <summary>
    /// The form the host gives for the departure's first choice to runway 30 and the place it meets the other at, or a place
    /// <paramref name="legsOff"/> legs from it.
    /// </summary>
    private static TrafficConditionForm? ConditionAsked(Stage stage, AircraftState departure, AircraftState other, bool isHeadOn, int legsOff)
    {
        var host = new TaxiAnswerHost(stage.Probe.Scope([departure, other], stage.Engine.Scenario!.ElapsedSeconds));
        var query = new RouteQuery(Departure, new TaxiGoal("30", null), new HashSet<(int From, int To)>(), null);
        WordedRoute worded = Assert.IsType<WordedRoute>(host.Routes.Word(Assert.IsType<RouteInMind>(host.Routes.Find(query))));
        HashSet<(int From, int To)> driven = (other.Ground.AssignedTaxiRoute is { } route) ? [.. NodesOf(route)] : [];
        bool[] meets =
        [
            .. worded.Route.Legs.Select(candidate =>
                isHeadOn ? driven.Contains((candidate.To, candidate.From)) : driven.Any(passed => passed.To == candidate.To)
            ),
        ];
        int leg = Math.Max(Array.IndexOf(meets, true), 0) + legsOff;
        int lastLeg = isHeadOn ? Array.LastIndexOf(meets, true) : leg;
        return host.ConditionFor(new ConditionQuery(Departure, worded.Ticket, Arrival, leg, lastLeg, isHeadOn));
    }

    /// <summary>An aircraft taxiing for runway 30 on W from <paramref name="backFt"/> before W/B, which comes to U after that.</summary>
    private static AircraftState OnWBackFromB(Stage stage, string callsign, double backFt)
    {
        LatLon atB = Crossing(stage, ("W", "B"));
        var back = new TrueHeading(GeoMath.BearingTo(atB, Crossing(stage, ("W", "W5"))));
        LatLon from = GeoMath.ProjectPoint(atB, back, backFt / GeoMath.FeetPerNm);
        AircraftState aircraft = HoldingOnTheTaxiway(stage.Engine, stage.Layout, callsign, from, Crossing(stage, ("U", "W")));
        Taxi(stage, aircraft, "TAXI W W1 30");
        return aircraft;
    }

    /// <summary>What the rule first says to the departure, which has asked to taxi, with the others in the world as they are now.</summary>
    private static string FirstAnswerTo(Stage stage, AircraftState departure, params AircraftState[] others)
    {
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now - 100);
        stage.Probe.World.AddRange([departure, .. others]);
        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        return stage.Probe.Sink.Issued[0].Canonical;
    }

    /// <summary>The departure at T/S1, and <see cref="Arrival"/> rolling from W/B on <paramref name="taxi"/>.</summary>
    private (Stage Stage, AircraftState Departure, AircraftState Other) OneRolling(string taxi)
    {
        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AircraftState other = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, other, taxi);
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.GroundSpeed > 1, HangGuardSeconds);
        return (stage, departure, other);
    }

    /// <summary>
    /// Until the arrival is on U with its tail clear of W: before that it has yet to clear the place it joins the shared stretch at, which
    /// is not where the asker would enter it.
    /// </summary>
    private static void TickUntilOnU(Stage stage)
    {
        const double clearOfWFt = 300;
        LatLon offW = Crossing(stage, ("U", "W"));
        AiTestFixture.TickUntil(
            stage.Engine,
            Arrival,
            aircraft => (aircraft.Ground.CurrentTaxiway == "U") && (GeoMath.DistanceNm(aircraft.Position, offW) * GeoMath.FeetPerNm > clearOfWFt),
            HangGuardSeconds
        );
    }

    private static List<TaxiConflictKind> ConflictKindsWith(Stage stage, AircraftState asker, AircraftState other, TaxiRoute route)
    {
        stage.Probe.World.AddRange([asker, other]);
        return ConflictKinds(stage, asker, route);
    }

    /// <summary>The Ground brain's full pass, the departure asking to taxi now, with <paramref name="check"/> after each second.</summary>
    private static GroundBrainRun RunUntil(Stage stage, (AircraftState Departure, AircraftState Other) pair, Func<bool> isOver, Action check)
    {
        double start = stage.Engine.Scenario!.ElapsedSeconds;
        AskedAt(pair.Departure, PilotPendingRequestKind.Taxi, start);
        AiPositionConfig ground = TestAiPositions.OakGround(stage.Engine.Scenario!.ArtccConfig!);
        var run = new GroundBrainRun(stage.Engine, ground, [pair.Departure, pair.Other], 1);
        for (int second = 1; (second <= HangGuardSeconds) && !isOver(); second++)
        {
            run.Tick(start + second);
            check();
        }

        Assert.True(isOver(), $"hung: {run.Issued}");
        return run;
    }

    private static bool HoldsShortOfItsRunway(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true };

    private static bool IsOnAny(AircraftState aircraft, HashSet<(int From, int To)> legs) =>
        (aircraft.Ground.AssignedTaxiRoute?.CurrentSegment is { } segment) && legs.Contains((segment.FromNodeId, segment.ToNodeId));

    /// <summary>Whether the node is behind an aircraft that drives the route.</summary>
    private static bool HasPassed(TaxiRoute route, int node) =>
        route.CurrentSegmentIndex > route.Segments.FindIndex(segment => segment.ToNodeId == node);
}
