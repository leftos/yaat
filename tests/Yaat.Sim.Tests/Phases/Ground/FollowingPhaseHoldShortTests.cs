using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// The two decisions <see cref="FollowingPhase"/> makes about a runway hold-short bar it is about to reach:
/// whether to stop there at all, and — when it does — whether the bar is a crossing or the aircraft's own
/// departure bar. Both run on the real SFO layout, at the bars either side of runway 1R on taxiway F1: the
/// exact geometry the 28/28 departure funnel leads a follower through.
/// </summary>
public class FollowingPhaseHoldShortTests(ITestOutputHelper output)
{
    private const string Callsign = "FOL1";
    private const string Leader = "LEAD1";
    private const string AircraftType = "B738";
    private const double FeetPerNm = 6076.12;

    /// <summary>Mirrors <c>FollowingPhase.HoldShortDetectionNm</c> (~120 ft), which is private to the phase.</summary>
    private const double DetectionNm = 0.02;

    /// <summary>Approach distance to the bar — inside the detection window, so the bar counts as immediately ahead.</summary>
    private const double ApproachFt = 60.0;

    /// <summary>
    /// The follower's speed: a crawl inside one physics sub-tick of braking (a jet brakes 1.25 kt a sub-tick), so a bar it
    /// must stop at is held on this one tick. A faster follower brakes toward the bar's stop first and holds only once
    /// stopped, which a single phase tick with no physics never reaches.
    /// </summary>
    private const double CrawlKts = 1.0;

    /// <summary>How far (ft) short of the 1R bar on F1 the stale-taxiway follower rolls: on F1, outside the detection window.</summary>
    private const double StaleTaxiwayProbeFt = 200.0;

    /// <summary>
    /// A follower being led off the runway it is standing on does not stop at that runway's far-side bar.
    /// Leaving a runway is not crossing it, and holding short of the pavement under your own wheels strands
    /// the aircraft on an active runway waiting for a clearance the controller has no reason to issue.
    /// </summary>
    [Fact]
    public void Follower_LeavingTheRunwayItIsOn_DoesNotHoldShortOfIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AirportGroundLayout layout = ground.Layout;
        if (FindBarReachableFromTheRunway(layout) is not var (onRunway, bar))
        {
            output.WriteLine("SKIP: SFO layout has no 1R hold-short bar within the detection window of a 1R centerline node");
            return;
        }

        RunwayInfo runway1R = SfoGroundHarness.Runway("1R");
        AircraftState aircraft = PlaceFollower(
            ground,
            onRunway.Position,
            GeoMath.BearingTo(onRunway.Position, bar.Position),
            "28L",
            new FollowingPhase(Leader)
        );

        Assert.True(
            RunwayOccupancy.IsOnPavement(aircraft, runway1R),
            "precondition: the aircraft must start on 1R pavement, otherwise this exercises the ordinary crossing path"
        );
        double gapFt = GeoMath.DistanceNm(onRunway.Position, bar.Position) * FeetPerNm;
        output.WriteLine($"on-runway node {onRunway.Id} is {gapFt:F0} ft from 1R bar node {bar.Id}");

        Tick(aircraft, layout);

        Assert.DoesNotContain(aircraft.Phases!.Phases, p => p is HoldingShortPhase);
    }

    /// <summary>
    /// A bar protecting the runway the follower's own clearance ends at is its departure bar, so it holds
    /// there as <see cref="HoldShortReason.DestinationRunway"/> — which is what stops <c>RES</c> releasing it
    /// onto the runway without a takeoff clearance, and what ranks it at the front of the departure line.
    /// </summary>
    [Fact]
    public void Follower_AtTheBarOfItsOwnDestinationRunway_HoldsAsDestinationRunway() =>
        AssertHoldReasonApproachingThe1RBar(destinationRunway: "1R", new FollowingPhase(Leader), expected: HoldShortReason.DestinationRunway);

    /// <summary>
    /// A bar protecting any other runway is a crossing, whatever the follower is ultimately departing from.
    /// </summary>
    [Fact]
    public void Follower_AtTheBarOfAnotherRunway_HoldsAsRunwayCrossing() =>
        AssertHoldReasonApproachingThe1RBar(destinationRunway: "28L", new FollowingPhase(Leader), expected: HoldShortReason.RunwayCrossing);

    private void AssertHoldReasonApproachingThe1RBar(string destinationRunway, FollowingPhase phase, HoldShortReason? expected)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AirportGroundLayout layout = ground.Layout;
        List<GroundNode> bars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "1R", "F1");
        if (bars.Count == 0)
        {
            output.WriteLine("SKIP: SFO layout has no runway 1R hold-short on taxiway F1");
            return;
        }

        // Short of the bar on the taxiway, nose toward the runway: off the pavement, so the "already on it"
        // skip cannot fire and the bar is genuinely one this aircraft would be crossing.
        GroundNode bar = bars[0];
        TrueHeading awayFromRunway = TaxiCoverageRunner.TaxiwayDepartureHeading(ground.Layout, bar);
        LatLon position = GeoMath.ProjectPoint(bar.Position, awayFromRunway, ApproachFt / FeetPerNm);
        AircraftState aircraft = PlaceFollower(ground, position, GeoMath.BearingTo(position, bar.Position), destinationRunway, phase);

        if (RunwayOccupancy.IsOnPavement(aircraft, SfoGroundHarness.Runway("1R")))
        {
            output.WriteLine($"SKIP: the approach position {ApproachFt:F0} ft short of 1R bar node {bar.Id} is still on 1R pavement");
            return;
        }

        Tick(aircraft, layout);

        if (expected is null)
        {
            Assert.DoesNotContain(aircraft.Phases!.Phases, p => p is HoldingShortPhase);
            return;
        }

        HoldingShortPhase hold = Assert.Single(aircraft.Phases!.Phases.OfType<HoldingShortPhase>());
        output.WriteLine($"held at node {hold.HoldShort.NodeId} target={hold.HoldShort.TargetName} reason={hold.HoldShort.Reason}");
        Assert.Equal(expected, hold.HoldShort.Reason);
    }

    /// <summary>
    /// A crossing clearance that names the follower's own departure runway does not carry it through its departure
    /// bar: that runway is left by LUAW or CTO, so the follow still holds there as the destination.
    /// </summary>
    [Fact]
    public void CrossingClearanceNamingItsOwnDestinationRunway_StillHoldsAtTheDepartureBar() =>
        AssertHoldReasonApproachingThe1RBar(
            destinationRunway: "1R",
            new FollowingPhase(Leader) { CrossingClearedRunways = [RunwayIdentifier.Parse("1R")] },
            expected: HoldShortReason.DestinationRunway
        );

    /// <summary>A live crossing clearance for 1R carries the follower through a 1R bar without stopping.</summary>
    [Fact]
    public void UnspentCrossingClearance_PassesTheClearedRunwaysBar() =>
        AssertHoldReasonApproachingThe1RBar(destinationRunway: "28L", ClearedForOneRight(hasBeenOnIt: false), expected: null);

    /// <summary>
    /// The clearance is used once. A follower that has been on 1R under it and is now clear of 1R has spent it, so
    /// a 1R bar met later in the follow stops it again. SFO has no follow geometry that meets a second bar of the
    /// same runway after crossing it, so the "has been on it" flag is set through the snapshot the phase restores from.
    /// </summary>
    [Fact]
    public void SpentCrossingClearance_HoldsAtALaterBarOfThatRunway() =>
        AssertHoldReasonApproachingThe1RBar(
            destinationRunway: "28L",
            ClearedForOneRight(hasBeenOnIt: true),
            expected: HoldShortReason.RunwayCrossing
        );

    /// <summary>
    /// A follow has no route to name the taxiway it is on, so a name left over from before — the taxiway a previous hold
    /// was on — would be read out in the next hold-short report. A moving follower takes its taxiway from the edge it is
    /// rolling on instead.
    /// </summary>
    [Fact]
    public void MovingFollower_TakesItsTaxiwayFromTheEdgeItIsOn()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AirportGroundLayout layout = ground.Layout;
        List<GroundNode> bars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "1R", "F1");
        if (bars.Count == 0)
        {
            output.WriteLine("SKIP: SFO layout has no runway 1R hold-short on taxiway F1");
            return;
        }

        // On F1, beyond the bar-detection window, rolling toward the bar, still carrying the name of a taxiway it left.
        GroundNode bar = bars[0];
        TrueHeading awayFromRunway = TaxiCoverageRunner.TaxiwayDepartureHeading(ground.Layout, bar);
        LatLon position = GeoMath.ProjectPoint(bar.Position, awayFromRunway, StaleTaxiwayProbeFt / FeetPerNm);
        AircraftState aircraft = PlaceFollower(ground, position, GeoMath.BearingTo(position, bar.Position), "28L", new FollowingPhase(Leader));
        aircraft.Ground.CurrentTaxiway = "A";

        Tick(aircraft, layout);

        output.WriteLine($"{StaleTaxiwayProbeFt:F0} ft short of 1R bar node {bar.Id}: CurrentTaxiway={aircraft.Ground.CurrentTaxiway ?? "null"}");
        Assert.DoesNotContain(aircraft.Phases!.Phases, p => p is HoldingShortPhase);
        Assert.Equal("F1", aircraft.Ground.CurrentTaxiway);
    }

    private static FollowingPhase ClearedForOneRight(bool hasBeenOnIt) =>
        FollowingPhase.FromSnapshot(
            new FollowingPhaseDto
            {
                Status = (int)PhaseStatus.Pending,
                ElapsedSeconds = 0,
                Requirements = [],
                TargetCallsign = Leader,
                TimeSinceLastLog = 0,
                CrossingClearedRunways = ["1R"],
                BeenOnClearedRunways = hasBeenOnIt ? ["1R"] : [],
            },
            null
        );

    private SfoGround? Build()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);
        if (built is null)
        {
            output.WriteLine("SKIP: SFO layout or navdata unavailable");
        }

        return built;
    }

    /// <summary>
    /// A follower rolling toward a bar, carrying a taxi route that ends at <paramref name="destinationRunway"/>.
    /// Not added to the world: these tests drive the phase directly, so nothing else may move it.
    /// </summary>
    private static AircraftState PlaceFollower(
        SfoGround ground,
        LatLon position,
        double headingDegrees,
        string destinationRunway,
        FollowingPhase phase
    )
    {
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = AircraftType,
            Position = position,
            TrueHeading = new TrueHeading(headingDegrees),
            Altitude = 0,
            IndicatedAirspeed = CrawlKts,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "SFO", Destination = "KLAX" },
        };
        aircraft.Ground.Layout = ground.Layout;
        aircraft.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = 0,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = destinationRunway,
                },
            ],
        };
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        return aircraft;
    }

    /// <summary>
    /// One phase tick. The context carries no aircraft lookup, so once the bar check has had its say the
    /// phase finds no leader and idles — harmless here, because what is under test is the phase list the bar
    /// check leaves behind.
    /// </summary>
    private static void Tick(AircraftState aircraft, AirportGroundLayout layout)
    {
        FollowingPhase phase = Assert.IsType<FollowingPhase>(aircraft.Phases!.CurrentPhase);
        Assert.True(aircraft.GroundSpeed > 0, "precondition: the bar check only runs on a moving aircraft");
        phase.OnTick(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
    }

    /// <summary>
    /// A node on the 1R centerline that sits within the bar-detection window of a 1R hold-short bar — the
    /// runway-side approach to an intersection such as F1, where an aircraft rolling off the runway meets the
    /// far-side bar while still on the pavement.
    /// </summary>
    private static (GroundNode OnRunway, GroundNode Bar)? FindBarReachableFromTheRunway(AirportGroundLayout layout)
    {
        var bars = layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId?.Contains("1R") ?? false)).ToList();
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (!node.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway("1R")))
            {
                continue;
            }

            foreach (GroundNode? bar in bars)
            {
                if (GeoMath.DistanceNm(node.Position, bar.Position) <= DetectionNm)
                {
                    return (node, bar);
                }
            }
        }

        return null;
    }

    // ---- HS while following (YAAT-3711): a limit on the follow, never a cancel ----

    private const string LeadCs = "N1LED";
    private const string FollowerCs = "N2FOL";

    /// <summary>How long (s) a follow is played toward a hold before the test gives up.</summary>
    private const int HoldBudgetSeconds = 180;

    /// <summary>How long (s) a follow is played to a hold far along the lead's route (B to W1 at KOAK) before the test gives up.</summary>
    private const int LongHoldBudgetSeconds = 600;

    /// <summary>How long (s) a restored run is compared with the run it was snapshotted from.</summary>
    private const int RestoreCompareSeconds = 60;

    /// <summary>How many nodes the straight KOAK taxiway run the taxiway cases stage on holds.</summary>
    private const int RunNodes = 10;

    /// <summary>
    /// A straight run of one KOAK taxiway with no runway on it: the follower starts at <c>Chain[0]</c>, and
    /// <c>Chain[JunctionIndex]</c> is the first node of the run another taxiway, <paramref name="Crossing"/>, meets.
    /// </summary>
    private sealed record StraightRun(List<GroundNode> Chain, int JunctionIndex, string Crossing);

    /// <summary>A follower at <c>Chain[0]</c> told <c>FOLLOWG</c> a lead taxiing on along the run beyond the junction.</summary>
    private sealed record TaxiwayRun(SimulationEngine Engine, AirportGroundLayout Layout, StraightRun Run, AircraftState Lead, AircraftState Follower)
    {
        public GroundNode Junction => Run.Chain[Run.JunctionIndex];
    }

    /// <summary>
    /// A taxiway HS ahead on the follow route stops the follower at the point's stop, as a hold short of that taxiway with the
    /// follow armed behind it; RES releases it and the armed follow drives on past the taxiway, with no new FOLLOWG.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShortAhead_StopsAtItsStopAndResResumesTheFollow()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        Assert.True(hs.Success, hs.Message);
        Assert.StartsWith("Hold short of", hs.Message);
        HoldShortPoint point = Assert.Single(follow.FollowRoute!.HoldShortPoints);
        Assert.Equal(run.Junction.Id, point.NodeId);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, point.Reason);
        var stop = new LatLon(Assert.IsType<double>(point.Latitude), Assert.IsType<double>(point.Longitude));
        Assert.Equal([run.Run.Crossing], Canonical(follow.ControllerHoldShorts));

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Junction.Id, hold.HoldShort.NodeId);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, hold.HoldShort.Reason);
        Assert.Equal(run.Run.Crossing, hold.HoldShort.TargetName);
        double fromStopFt = GeoMath.DistanceNm(run.Follower.Position, stop) * FeetPerNm;
        output.WriteLine($"held {fromStopFt:F1} ft from the stop of HS {run.Run.Crossing} at node {run.Junction.Id}");
        Assert.True(fromStopFt <= 15.0, $"the follower held {fromStopFt:F1} ft from the hold-short stop");

        List<Phase> upcoming = [.. run.Follower.Phases!.Phases.Skip(run.Follower.Phases.CurrentIndex)];
        Assert.Collection(upcoming, p => Assert.IsType<HoldingShortPhase>(p), p => Assert.IsType<FollowingPhase>(p));
        var armed = (FollowingPhase)upcoming[1];
        Assert.Empty(armed.ControllerHoldShorts);

        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES");
        Assert.True(res.Success, res.Message);
        double junctionFt = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Junction.Position) * FeetPerNm;
        bool past = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !past; second++)
        {
            run.Engine.TickOneSecond();
            past = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Follower.Position) * FeetPerNm > junctionFt + 20.0;
        }

        Assert.True(past, $"the follower never drove past {run.Run.Crossing} after RES; phase {run.Follower.Phases.CurrentPhase?.Name}");
        Assert.Same(armed, run.Follower.Phases.CurrentPhase);
    }

    /// <summary>
    /// A taxiway HS inside the follower's braking distance is answered unable — "Unable to hold short of X, stopping" — the
    /// point is flagged unable, and the follower still stops and holds there.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShortInsideTheBrakingDistance_AnswersUnableAndStops()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        double toJunctionFt = double.MaxValue;
        for (int second = 1; (second <= HoldBudgetSeconds) && !((toJunctionFt <= 100.0) && (run.Follower.GroundSpeed > 5.0)); second++)
        {
            run.Engine.TickOneSecond();
            toJunctionFt = GeoMath.DistanceNm(run.Follower.Position, run.Junction.Position) * FeetPerNm;
        }

        output.WriteLine($"HS issued {toJunctionFt:F0} ft from node {run.Junction.Id} at {run.Follower.GroundSpeed:F1} kt");
        Assert.True(toJunctionFt <= 100.0, "the follower never came within 100 ft of the junction rolling");
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        Assert.True(hs.Success, hs.Message);
        Assert.StartsWith("Unable to hold short of", hs.Message);
        HoldShortPoint point = Assert.Single(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints);
        Assert.True(point.Unable, "the point was not flagged unable");

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Junction.Id, hold.HoldShort.NodeId);
    }

    /// <summary>
    /// A taxiway HS of a point only the assigned route reaches is accepted: armed on the assigned route, never on the follow
    /// route, and kept for a later plan.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShortOnlyOnTheAssignedRoute_ArmsItThere()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        (TaxiRoute assigned, string offRoute) = AssignedRouteOffTheFollow(run.Layout, Assert.IsType<TaxiRoute>(follow.FollowRoute));
        run.Follower.Ground.AssignedTaxiRoute = assigned;
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {offRoute}");
        output.WriteLine($"HS {offRoute} on assigned route {assigned.ToSummary()}: {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        Assert.StartsWith("Hold short of", hs.Message);
        HoldShortPoint point = Assert.Single(assigned.HoldShortPoints);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, point.Reason);
        Assert.Empty(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints);
        Assert.Equal([offRoute], Canonical(follow.ControllerHoldShorts));
    }

    /// <summary>
    /// A taxiway HS neither the follow route nor the assigned route reaches is refused with operator guidance naming both,
    /// and changes nothing.
    /// </summary>
    [Fact]
    public void Following_HoldShortOnNeitherRoute_IsRefusedNamingBoth()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        TaxiRoute route = Assert.IsType<TaxiRoute>(follow.FollowRoute);
        string offRoute = TaxiwayOffRoute(run.Layout, route);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {offRoute}");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal($"No match for HS {offRoute} in follow route or taxi route", hs.Message);
        Assert.Empty(route.HoldShortPoints);
    }

    /// <summary>A follower holding at a taxiway point whose lead is deleted keeps holding where it stands.</summary>
    [Fact]
    public void Following_LeadDeletedWhileHoldingAtATaxiwayPoint_KeepsHolding()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        TickUntilHolding(run.Engine, run.Follower);
        LatLon heldAt = run.Follower.Position;
        run.Engine.DeleteAircraft(LeadCs, "DEL");
        for (int second = 1; second <= 10; second++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.IsType<HoldingShortPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.True(GeoMath.DistanceNm(heldAt, run.Follower.Position) * FeetPerNm < 1.0, "the follower moved off its hold");
    }

    /// <summary>
    /// A taxiway HS issued before the follow has planned a route, on a point its assigned route reaches, is armed on the
    /// assigned route and kept: the first follow route planned carries it.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShortBeforeTheFirstPlan_IsArmedOnTheFirstFollowRoute()
    {
        if (StartTaxiwayRun(sendFollow: false) is not { } run)
        {
            return;
        }

        run.Follower.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [.. Edges(run.Run.Chain).Select(edge => new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.TaxiwayName })],
            HoldShortPoints = [],
        };
        CommandResult follow = run.Engine.SendCommand(FollowerCs, $"FOLLOWG {LeadCs}");
        Assert.True(follow.Success, follow.Message);
        FollowingPhase phase = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.Null(phase.FollowRoute);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        Assert.True(hs.Success, hs.Message);

        run.Engine.TickOneSecond();
        HoldShortPoint point = Assert.Single(Assert.IsType<TaxiRoute>(phase.FollowRoute).HoldShortPoints);
        Assert.Equal(run.Junction.Id, point.NodeId);
        Assert.False(point.IsCleared);
    }

    /// <summary>The same taxiway HS issued twice re-arms the one point; the follow route never carries two.</summary>
    [Fact]
    public void Following_SameTaxiwayHoldShortTwice_ArmsOnePoint()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        CommandResult again = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        Assert.True(again.Success, again.Message);
        Assert.Single(follow.ControllerHoldShorts);
        HoldShortPoint point = Assert.Single(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints);
        Assert.False(point.IsCleared);
    }

    /// <summary>
    /// A taxiway HS survives a re-plan: the lead re-routed, the follow plans a new route, and the new route carries the point
    /// armed again.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShort_SurvivesAReplan()
    {
        if (StartTaxiwayRun(leadEdges: 2) is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        TaxiRoute planned = Assert.IsType<TaxiRoute>(follow.FollowRoute);
        TaxiRoute leadRoute = Assert.IsType<TaxiRoute>(run.Lead.Ground.AssignedTaxiRoute);
        run.Lead.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments =
            [
                .. Edges(run.Run.Chain[(run.Run.JunctionIndex + 2)..]).Select(e => new TaxiRouteSegment { Edge = e, TaxiwayName = e.TaxiwayName }),
            ],
            HoldShortPoints = [],
            CurrentSegmentIndex = leadRoute.CurrentSegmentIndex,
        };

        for (
            int second = 1;
            (second <= 30) && ReferenceEquals(planned, follow.FollowRoute) && (run.Follower.Phases?.CurrentPhase == follow);
            second++
        )
        {
            run.Engine.TickOneSecond();
        }

        TaxiRoute replanned = Assert.IsType<TaxiRoute>(follow.FollowRoute);
        output.WriteLine($"plans {follow.PlanCount}, route {replanned.ToSummary()}");
        Assert.NotSame(planned, replanned);
        HoldShortPoint point = Assert.Single(replanned.HoldShortPoints);
        Assert.Equal(run.Junction.Id, point.NodeId);
        Assert.False(point.IsCleared);
        Assert.NotNull(point.Latitude);
    }

    /// <summary>A bare RES while following, short of an armed taxiway point, releases nothing: the point stays armed.</summary>
    [Fact]
    public void Following_BareResShortOfAnArmedTaxiwayPoint_LeavesItArmed()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES");
        Assert.False(res.Success, res.Message);
        Assert.Equal($"Hold short of {run.Run.Crossing} stays until the aircraft holds there; RES then releases it", res.Message);
        Assert.False(Assert.Single(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints).IsCleared);
        Assert.False(GroundCommandHandler.BareResMayPreClearAhead(run.Follower), "the client would be offered a RES that releases nothing");
    }

    /// <summary>
    /// A bare RES may pre-clear the next taxiway hold short ahead on a taxi route the aircraft drives itself, and no longer once
    /// that point is cleared.
    /// </summary>
    [Fact]
    public void BareResMayPreClearAhead_TaxiwayPointAheadOnTheAssignedRoute()
    {
        if (StartTaxiwayRun(sendFollow: false) is not { } run)
        {
            return;
        }

        var point = new HoldShortPoint
        {
            NodeId = run.Junction.Id,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = run.Run.Crossing,
        };
        run.Follower.Ground.AssignedTaxiRoute = ChainRoute(run.Run.Chain, point);
        Assert.True(GroundCommandHandler.BareResMayPreClearAhead(run.Follower));
        point.IsCleared = true;
        Assert.False(GroundCommandHandler.BareResMayPreClearAhead(run.Follower));
    }

    /// <summary>
    /// The located form (<c>HS X@T</c>, X on taxiway T) is kept as written and armed at the junction on T where X meets it.
    /// </summary>
    [Fact]
    public void Following_LocatedTaxiwayHoldShort_IsKeptAsWrittenAndArmedAtThatJunction()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        string located = $"{run.Run.Crossing}@{RunTaxiway(run)}";
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {located}");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal([located], Canonical(follow.ControllerHoldShorts));
        Assert.Equal(run.Junction.Id, Assert.Single(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints).NodeId);
    }

    /// <summary>
    /// With both the bare (<c>HS X</c>) and the located (<c>HS X@T</c>) form kept for the same junction, the hold there releases
    /// the located one: the follow it hands over to keeps the bare form.
    /// </summary>
    [Fact]
    public void Following_BareAndLocatedFormsOfOneJunction_HoldDropsOnlyTheLocatedOne()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        string located = $"{run.Run.Crossing}@{RunTaxiway(run)}";
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {located}").Success);
        Assert.Equal([run.Run.Crossing, located], Canonical(follow.ControllerHoldShorts));

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        FollowingPhase armed = ArmedFollow(run.Follower);
        Assert.Empty(armed.ControllerHoldShorts);

        // Both forms named this junction, so the release lets the follower drive past it rather than stop there again.
        Assert.True(run.Engine.SendCommand(FollowerCs, "RES").Success);
        double junctionFt = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Junction.Position) * FeetPerNm;
        bool past = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !past; second++)
        {
            run.Engine.TickOneSecond();
            Assert.False(
                (run.Follower.Phases?.CurrentPhase is HoldingShortPhase again) && (again != hold),
                "the follower held at the junction again after its release"
            );
            past = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Follower.Position) * FeetPerNm > junctionFt + 20.0;
        }

        Assert.True(past, "the follower never drove past the junction after RES");
    }

    /// <summary>
    /// RES HS 28R to a rolling follower whose stale assigned route does not reach 28R is answered from its follow route, which
    /// crosses 28R: accepted, and 28R leaves its crossing clearance.
    /// </summary>
    [Fact]
    public void Following_ResWithARunwayHoldShortOffAStaleAssignedRoute_UsesTheFollowRoute()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        (TaxiRoute stale, _) = AssignedRouteOffTheFollow(Assert.IsType<AirportGroundLayout>(run.Follower.Ground.Layout), follow.FollowRoute!);
        run.Follower.Ground.AssignedTaxiRoute = stale;
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES HS 28R");
        Assert.True(res.Success, res.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary><c>CROSS 28L HS 28R</c> to a follower arms 28R on its assigned route too, as a plain HS does.</summary>
    [Fact]
    public void Following_CrossWithARunwayHoldShort_ArmsItOnTheAssignedRoute()
    {
        if (StartRunwayRunWithAssignedRoute() is not { } run)
        {
            return;
        }

        TaxiRoute assigned = Assert.IsType<TaxiRoute>(run.Follower.Ground.AssignedTaxiRoute);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28L HS 28R");
        Assert.True(cross.Success, cross.Message);
        Assert.Contains(assigned.HoldShortPoints, p => (p.TargetName?.Contains("28R") == true) && !p.IsCleared);
    }

    /// <summary>
    /// A spot HS (<c>HS $NAME</c>) a follower's assigned route reaches is accepted and kept in its <c>$</c> form, armed on the
    /// assigned route as a spot hold short.
    /// </summary>
    [Fact]
    public void Following_SpotHoldShortOnTheAssignedRoute_IsKeptInItsDollarForm()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        (TaxiRoute assigned, string spot) = RouteIntoASpot(run.Layout, Assert.IsType<TaxiRoute>(follow.FollowRoute));
        run.Follower.Ground.AssignedTaxiRoute = assigned;
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS ${spot}");
        output.WriteLine($"HS ${spot} on {assigned.ToSummary()}: {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal([$"${spot}"], Canonical(follow.ControllerHoldShorts));
        Assert.Equal($"${spot}", Assert.Single(assigned.HoldShortPoints).TargetName);
    }

    /// <summary>
    /// A taxiway HS given while the follower holds at a runway bar with its follow armed behind the hold is kept by the armed
    /// follow, and honoured once CROSS releases the hold: the follower crosses, follows on, and holds at that taxiway.
    /// </summary>
    [Theory]
    [InlineData("W")]
    [InlineData("W1")]
    public void HoldingWithAnArmedFollow_TaxiwayHoldShort_IsKeptAndHonouredAfterTheRelease(string taxiway)
    {
        if (StartRunwayRunWithAssignedRoute() is not { } run)
        {
            return;
        }

        HoldingShortPhase atBar = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, atBar.HoldShort.NodeId);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {taxiway}");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal([taxiway], Canonical(ArmedFollow(run.Follower).ControllerHoldShorts));

        HoldingShortPhase atW = CrossRunwaysUntilHoldingAt(run, taxiway);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, atW.HoldShort.Reason);
    }

    /// <summary>
    /// A follower held at a runway bar with a taxiway HS kept by its armed follow, its lead then deleted, released by CROSS:
    /// with no lead to follow it resumes its assigned route and holds at that taxiway.
    /// </summary>
    [Fact]
    public void Following_LeadLostWhileHolding_ResumesTheAssignedRouteAndHonoursTheRest()
    {
        if (StartRunwayRunWithAssignedRoute() is not { } run)
        {
            return;
        }

        TickUntilHolding(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "HS W1").Success);
        run.Engine.DeleteAircraft(LeadCs, "DEL");
        HoldingShortPhase atW = CrossRunwaysUntilHoldingAt(run, "W1");
        output.WriteLine($"phases {string.Join(" > ", run.Follower.Phases!.Phases.Select(p => p.Name))}");
        Assert.Equal(HoldShortReason.ExplicitHoldShort, atW.HoldShort.Reason);
    }

    /// <summary>
    /// <see cref="StartRunwayRun"/> with the follower's assigned route the lead's: from its own node onto the lead's route, B
    /// across 28R and on to W, carrying no hold short.
    /// </summary>
    private RunwayRun? StartRunwayRunWithAssignedRoute()
    {
        if (StartRunwayRun() is not { } run)
        {
            return null;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        AircraftState lead = Assert.IsType<AircraftState>(run.Engine.FindAircraft(LeadCs));
        TaxiRoute leadRoute = Assert.IsType<TaxiRoute>(lead.Ground.AssignedTaxiRoute);
        TaxiRoute assigned = ChainRoute([run.Chain[3], run.Chain[2]]);
        assigned.Segments.AddRange(leadRoute.Segments.Skip(leadRoute.Segments.FindIndex(s => s.FromNodeId == run.Chain[2].Id)));
        run.Follower.Ground.AssignedTaxiRoute = assigned;
        return run;
    }

    /// <summary>
    /// Plays <paramref name="run"/>'s follower on, clearing it across each runway bar it holds at, until it holds short of
    /// <paramref name="target"/>.
    /// </summary>
    private HoldingShortPhase CrossRunwaysUntilHoldingAt(RunwayRun run, string target)
    {
        for (int hold = 0; hold < 4; hold++)
        {
            HoldingShortPhase held =
                run.Follower.Phases?.CurrentPhase as HoldingShortPhase ?? TickUntilHolding(run.Engine, run.Follower, LongHoldBudgetSeconds);
            if (held.HoldShort.TargetName == target)
            {
                return held;
            }

            CommandResult cross = run.Engine.SendCommand(FollowerCs, $"CROSS {held.HoldShort.TargetName}");
            Assert.True(cross.Success, cross.Message);
            run.Engine.TickOneSecond();
        }

        Assert.Fail($"the follower never held short of {target}");
        return null!;
    }

    /// <summary>
    /// <c>CROSS 28L HS 28R</c> to a follower cleared across 28R clears it across 28L and takes 28R back out of its clearance.
    /// </summary>
    [Fact]
    public void Following_CrossWithARunwayHoldShort_ClearsOneAndRevokesTheOther()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28L HS 28R");
        Assert.True(cross.Success, cross.Message);
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28L")));
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary><c>RES HS 28R</c> to a follower cleared across 28R takes 28R back out of its clearance.</summary>
    [Fact]
    public void Following_ResWithARunwayHoldShort_RevokesTheCrossing()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES HS 28R");
        Assert.True(res.Success, res.Message);
        Assert.Equal("Hold short of runway 28R", res.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary>
    /// <c>RES HS 28R W</c> to a rolling follower cleared across 28R is a plain HS of both: the later HS of 28R removes its crossing
    /// clearance, and the follow keeps W.
    /// </summary>
    [Fact]
    public void Following_ResWithARunwayAndATaxiwayHoldShort_RevokesTheCrossingAndKeepsW()
    {
        if (StartRunwayRunWithAssignedRoute() is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES HS 28R W");
        output.WriteLine($"RES HS 28R W: {res.Success} {res.Message}");
        Assert.True(res.Success, res.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
        Assert.Contains("W", Canonical(follow.ControllerHoldShorts));
    }

    /// <summary>
    /// <c>CROSS 28L HS 28R</c> to a follower past 28R's hold line is refused as already entered, as a plain HS is, and changes
    /// nothing: 28L is not cleared, 28R stays cleared.
    /// </summary>
    [Fact]
    public void Following_CrossWithARunwayHoldShortPastItsHoldLine_IsRefusedAndChangesNothing()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        Assert.True(TickUntilInside28RHoldLine(run), "the follower was never inside 28R's hold line short of its pavement at a whole second");
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28L HS 28R");
        Assert.False(cross.Success, cross.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", cross.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28L")));
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary>
    /// A taxiway HS given while a follower with no assigned route (FOLLOWG and no TAXI) holds at a runway bar is kept by its armed
    /// follow and honoured once CROSS releases the hold.
    /// </summary>
    [Fact]
    public void HoldingWithAnArmedFollowAndNoRoute_TaxiwayHoldShort_IsKeptAndHonoured()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.Null(run.Follower.Ground.AssignedTaxiRoute);
        HoldingShortPhase atBar = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, atBar.HoldShort.NodeId);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS W");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal(["W"], Canonical(ArmedFollow(run.Follower).ControllerHoldShorts));

        HoldingShortPhase atW = CrossRunwaysUntilHoldingAt(run, "W");
        Assert.Equal(HoldShortReason.ExplicitHoldShort, atW.HoldShort.Reason);
    }

    /// <summary>
    /// Plays <paramref name="run"/>'s follower, cleared across 28R, until it is inside 28R's hold line short of its pavement at a
    /// whole second; false when it never is.
    /// </summary>
    private static bool TickUntilInside28RHoldLine(RunwayRun run)
    {
        RunwayInfo runway = Runway28R();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(run.Follower.Ground.Layout);
        for (int second = 1; second <= HoldBudgetSeconds; second++)
        {
            run.Engine.TickOneSecond();
            if (
                (FollowingPhase.RunwayInsideHoldLine(run.Follower, layout) is { } inside)
                && inside.Id.Overlaps(runway.Id)
                && !RunwayOccupancy.IsOnPavement(run.Follower, runway)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A runway HS to a follower past that runway's hold line, short of its pavement, is refused as already entered, and leaves its
    /// crossing clearance alone.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortPastItsHoldLine_IsRefusedAndKeepsTheClearance()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        RunwayInfo runway = Runway28R();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(run.Follower.Ground.Layout);
        bool insideLine = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !insideLine; second++)
        {
            run.Engine.TickOneSecond();
            insideLine =
                (FollowingPhase.RunwayInsideHoldLine(run.Follower, layout) is { } inside)
                && inside.Id.Overlaps(runway.Id)
                && !RunwayOccupancy.IsOnPavement(run.Follower, runway);
        }

        Assert.True(insideLine, "the follower was never inside 28R's hold line short of its pavement at a whole second");
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", hs.Message);
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(runway.Id));
    }

    /// <summary>
    /// A runway HS inside the follower's braking distance of that runway's bar, which it is cleared across, is answered unable: it
    /// keeps the clearance and continues across.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortInsideTheBrakingDistance_AnswersUnable()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        // A first run finds the last whole second the follower rolls short of 28R's hold line; the sim is deterministic, so a
        // second run brought to that second stands exactly there.
        int lastShort = LastSecondRollingShortOf28R(run);
        Assert.True(lastShort > 0, "the follower never rolled up to 28R's hold line");
        if (StartRunwayRun() is not { } again)
        {
            return;
        }

        TickUntilFollowRoute(again.Engine, again.Follower);
        Assert.True(again.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        for (int second = 1; second <= lastShort; second++)
        {
            again.Engine.TickOneSecond();
        }

        double toBarFt = GeoMath.DistanceNm(again.Follower.Position, again.Chain[0].Position) * FeetPerNm;
        output.WriteLine($"HS 28R issued at t={lastShort}, {toBarFt:F0} ft from the bar at {again.Follower.GroundSpeed:F1} kt");
        CommandResult hs = again.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal("Unable to hold short of runway 28R, continuing across", hs.Message);
        AssertPassesThe28RBar(again);
    }

    /// <summary>
    /// A follower latched on the 28R bar it is braking for keeps that stop when a taxiway HS beyond the bar arrives, and holds at
    /// the bar.
    /// </summary>
    [Fact]
    public void Following_LatchedOnARunwayBar_KeepsItWhenAHoldShortBeyondArrives()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        bool latched = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !latched && (run.Follower.Phases?.CurrentPhase == follow); second++)
        {
            run.Engine.TickOneSecond();
            latched = ((FollowingPhaseDto)follow.ToSnapshot()).LatchedBarNodeId == run.Chain[0].Id;
        }

        Assert.True(latched, "the follower never latched on the 28R bar");
        string beyond = TaxiwayBeyond(Assert.IsType<TaxiRoute>(follow.FollowRoute), run.Chain[0].Id);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {beyond}");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal(run.Chain[0].Id, ((FollowingPhaseDto)follow.ToSnapshot()).LatchedBarNodeId);

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, hold.HoldShort.NodeId);
        Assert.Equal(HoldShortReason.RunwayCrossing, hold.HoldShort.Reason);
    }

    /// <summary>
    /// A follower held at a runway bar after an HS of that runway is released by CROSS: it crosses and follows on, with no new
    /// FOLLOWG; a taxiway HS kept by the armed follow carries into the follow the crossing hands over to.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortThenCross_CrossesAndCarriesTheKeptTaxiwayHoldShort()
    {
        if (StartRunwayRunWithAssignedRoute() is not { } run)
        {
            return;
        }

        Assert.True(run.Engine.SendCommand(FollowerCs, "HS 28R").Success);
        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, hold.HoldShort.NodeId);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS W1");
        Assert.True(hs.Success, hs.Message);

        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28R");
        Assert.True(cross.Success, cross.Message);
        FollowingPhase after = Assert.Single(run.Follower.Phases!.Phases.Skip(run.Follower.Phases.CurrentIndex + 1).OfType<FollowingPhase>());
        Assert.Equal(["W1"], Canonical(after.ControllerHoldShorts));
        bool following = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !following; second++)
        {
            run.Engine.TickOneSecond();
            following = run.Follower.Phases.CurrentPhase == after;
        }

        Assert.True(following, $"the follow never resumed after the crossing; phase {run.Follower.Phases.CurrentPhase?.Name}");
    }

    /// <summary>
    /// Plays <paramref name="run"/>, cleared across 28R, to its hold line: the last whole second (after the follow route) the
    /// follower is rolling short of 28R's hold line before it is first inside it; 0 with none.
    /// </summary>
    private static int LastSecondRollingShortOf28R(RunwayRun run)
    {
        TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(run.Follower.Ground.Layout);
        int last = 0;
        for (int second = 1; second <= HoldBudgetSeconds; second++)
        {
            run.Engine.TickOneSecond();
            if (FollowingPhase.RunwayInsideHoldLine(run.Follower, layout) is not null)
            {
                return last;
            }

            last = run.Follower.GroundSpeed > 3.0 ? second : last;
        }

        return 0;
    }

    /// <summary>The command-text form of each kept hold short, as written in an <c>HS</c>.</summary>
    private static List<string> Canonical(IReadOnlyList<HoldShortTarget> targets) => [.. targets.Select(static t => t.ToCanonical())];

    private static RunwayInfo Runway28R() =>
        RunwayOccupancy.AirportRunways(FollowCornerGeometry.AirportId).First(r => r.Id.Overlaps(RunwayIdentifier.Parse("28R")));

    private static FollowingPhase ArmedFollow(AircraftState follower) =>
        Assert.IsType<FollowingPhase>(follower.Phases!.Phases[follower.Phases.CurrentIndex + 1]);

    private static string RunTaxiway(TaxiwayRun run) => FollowCornerGeometry.EdgeBetween(run.Run.Chain[0], run.Run.Chain[1]).TaxiwayName;

    /// <summary>A taxi route along <paramref name="nodes"/> carrying <paramref name="points"/>.</summary>
    private static TaxiRoute ChainRoute(List<GroundNode> nodes, params HoldShortPoint[] points) =>
        new()
        {
            Segments = [.. Edges(nodes).Select(edge => new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.TaxiwayName })],
            HoldShortPoints = [.. points],
        };

    /// <summary>The first taxiway designator meeting a node of <paramref name="route"/> past node <paramref name="barNodeId"/>.</summary>
    private static string TaxiwayBeyond(TaxiRoute route, int barNodeId)
    {
        int from = route.Segments.FindIndex(s => s.ToNodeId == barNodeId);
        HashSet<string> before = [.. route.Segments.Take(from + 1).SelectMany(s => s.Edge.FromNode.Edges.Select(e => e.TaxiwayName))];
        return route
            .Segments.Skip(from + 1)
            .SelectMany(s => s.Edge.ToNode.Edges.Select(e => e.TaxiwayName))
            .First(name => IsTaxiwayDesignator(name) && !before.Contains(name));
    }

    /// <summary>
    /// A one-edge route into a spot node off <paramref name="followRoute"/>, by spot node id, and the spot's name.
    /// </summary>
    private static (TaxiRoute Route, string Spot) RouteIntoASpot(AirportGroundLayout layout, TaxiRoute followRoute)
    {
        HashSet<int> onFollow = [.. followRoute.Segments.SelectMany(s => new[] { s.FromNodeId, s.ToNodeId })];
        foreach (
            GroundNode spot in layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Spot) && !string.IsNullOrEmpty(n.Name)).OrderBy(n => n.Id)
        )
        {
            if (onFollow.Contains(spot.Id) || (spot.Edges.OfType<GroundEdge>().FirstOrDefault() is not { } edge))
            {
                continue;
            }

            GroundNode from = edge.OtherNode(spot);
            var route = new TaxiRoute
            {
                Segments =
                [
                    new TaxiRouteSegment
                    {
                        Edge = new DirectionalEdge
                        {
                            Edge = edge,
                            FromNode = from,
                            ToNode = spot,
                        },
                        TaxiwayName = edge.TaxiwayName,
                    },
                ],
                HoldShortPoints = [],
            };
            return (route, spot.Name!);
        }

        throw new InvalidOperationException("KOAK has no named spot node with a straight edge into it");
    }

    /// <summary>
    /// A snapshot taken while the follower brakes toward an armed taxiway point, restored through JSON, runs on identically.
    /// </summary>
    [Fact]
    public void Following_RestoredWhileBrakingForATaxiwayPoint_TicksIdentically()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        bool braking = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !braking; second++)
        {
            run.Engine.TickOneSecond();
            braking =
                (run.Follower.Phases?.CurrentPhase == follow)
                && (run.Follower.GroundSpeed > 2.0)
                && (((FollowingPhaseDto)follow.ToSnapshot()).LatchedBarNodeId == run.Junction.Id);
        }

        Assert.True(braking, "the follower never braked toward the taxiway point");
        Assert.Equal([run.Run.Crossing], ((FollowingPhaseDto)follow.ToSnapshot()).ControllerHoldShorts);
        AssertRestoredRunMatches(run);
    }

    /// <summary>A snapshot taken while the follower holds at a taxiway point, restored through JSON, runs on identically.</summary>
    [Fact]
    public void Following_RestoredWhileHoldingAtATaxiwayPoint_TicksIdentically()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        TickUntilHolding(run.Engine, run.Follower);
        run.Engine.TickOneSecond();
        AssertRestoredRunMatches(run);
    }

    /// <summary>
    /// A runway HS of the next bar on the follow route, the follower not cleared across it, is read back and changes nothing
    /// on the follow route: the follower already holds at every runway bar it is not cleared across, and does.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortNotCleared_ReadsBackAndHoldsAtTheBar()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.True(hs.Success, hs.Message);
        Assert.StartsWith("Hold short of", hs.Message);
        Assert.Contains("28R", hs.Message);
        Assert.Empty(Assert.IsType<TaxiRoute>(follow.FollowRoute).HoldShortPoints);
        Assert.Empty(follow.ControllerHoldShorts);

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, hold.HoldShort.NodeId);
    }

    /// <summary>
    /// A runway HS of a runway the follower was cleared to cross while following takes the crossing clearance back: the follower
    /// holds at that runway's bar again.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortOfAClearedRunway_RevokesTheCrossing()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28R");
        Assert.True(cross.Success, cross.Message);
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));

        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.True(hs.Success, hs.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower);
        Assert.Equal(run.Chain[0].Id, hold.HoldShort.NodeId);
    }

    /// <summary>A runway HS of the runway the follower is already crossing is refused: it has entered it.</summary>
    [Fact]
    public void Following_RunwayHoldShortOfTheRunwayItIsOn_IsRefusedAsAlreadyEntered()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        RunwayInfo runway = RunwayOccupancy.AirportRunways(FollowCornerGeometry.AirportId).First(r => r.Id.Overlaps(RunwayIdentifier.Parse("28R")));
        bool onIt = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !onIt; second++)
        {
            run.Engine.TickOneSecond();
            onIt = RunwayOccupancy.IsOnPavement(run.Follower, runway);
        }

        Assert.True(onIt, "the follower never got onto 28R");
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", hs.Message);
    }

    /// <summary>
    /// A runway HS issued while the follower holds at another bar with its follow armed behind the hold takes that runway out of
    /// the armed follow's crossing clearance.
    /// </summary>
    [Fact]
    public void HoldingWithAnArmedFollow_RunwayHoldShortOfAPreClearedRunway_RevokesItOnTheArmedFollow()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        TickUntilHolding(run.Engine, run.Follower);
        FollowingPhase armed = Assert.IsType<FollowingPhase>(run.Follower.Phases!.Phases[run.Follower.Phases.CurrentIndex + 1]);
        armed.ClearToCross(RunwayIdentifier.Parse("28L"));

        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28L");
        Assert.True(hs.Success, hs.Message);
        Assert.DoesNotContain(armed.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28L")));
    }

    // ---- Round 5 (YAAT-3711): hold shorts carried in CROSS and RES, the crossing state, braking distance, the taxiway point ----

    /// <summary>
    /// A taxiway HS carried in a CROSS is kept by the follow, as a plain HS is: the follower crosses and holds at that taxiway.
    /// States: A rolling, B latched on the 28R bar, C cleared across 28R inside its braking distance, E held at the 28R bar with
    /// its follow armed, G the same with no assigned route, H stopped by a GIVEWAY while following.
    /// </summary>
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData("C")]
    [InlineData("E")]
    [InlineData("G")]
    [InlineData("H")]
    public void Following_CrossWithATaxiwayHoldShort_IsKeptByTheFollowAndHeldAt(string state)
    {
        if (StageRunwayState(state) is not { } run)
        {
            return;
        }

        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28R HS W");
        output.WriteLine($"{state}: CROSS 28R HS W: {cross.Success} {cross.Message}");
        Assert.True(cross.Success, cross.Message);
        AssertHoldsAtWOnceFree(run);
    }

    /// <summary>
    /// A RES with a taxiway HS to a follower rolling on its follow (A, B, C) is that HS alone, as a plain HS is: the follow keeps it
    /// and the follower holds at that taxiway.
    /// </summary>
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData("C")]
    public void RollingFollower_ResWithATaxiwayHoldShort_IsKeptByTheFollowAndHeldAt(string state)
    {
        if (StageRunwayState(state) is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES HS W");
        output.WriteLine($"{state}: RES HS W: {res.Success} {res.Message}");
        Assert.True(res.Success, res.Message);
        Assert.Contains("W", Canonical(follow.ControllerHoldShorts));
        AssertHoldsAtWOnceFree(run);
    }

    /// <summary>
    /// A RES with a taxiway HS to a follower held at the 28R bar with its follow armed (E, G: <c>RES CROSS 28R HS W</c>) or stopped
    /// by a GIVEWAY while following (H: <c>RES HS W</c>) is kept by the follow: the follower holds at that taxiway.
    /// </summary>
    [Theory]
    [InlineData("E", "RES CROSS 28R HS W")]
    [InlineData("G", "RES CROSS 28R HS W")]
    [InlineData("H", "RES HS W")]
    public void HeldOrStoppedFollower_ResWithATaxiwayHoldShort_IsKeptByTheFollowAndHeldAt(string state, string command)
    {
        if (StageRunwayState(state) is not { } run)
        {
            return;
        }

        CommandResult res = run.Engine.SendCommand(FollowerCs, command);
        output.WriteLine($"{state}: {command}: {res.Success} {res.Message}");
        Assert.True(res.Success, res.Message);
        AssertHoldsAtWOnceFree(run);
    }

    /// <summary>
    /// CROSS of a runway ahead, with a taxiway HS, to a follower held at a controller taxiway point with its follow queued is the
    /// queued follow's — never a new TAXI, never the stale assigned route, and with no assigned route alike: the follower stays held,
    /// and once RES releases it, it crosses that runway without stopping and holds at the taxiway.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldAtATaxiwayPoint_CrossOfARunwayAheadWithATaxiwayHoldShort_IsTheQueuedFollows(bool assignedRoute)
    {
        if (StartHeldAtATaxiwayPoint(assignedRoute) is not { } run)
        {
            return;
        }

        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28L HS W");
        output.WriteLine($"CROSS 28L HS W: {cross.Success} {cross.Message}");
        Assert.True(cross.Success, cross.Message);
        Assert.IsType<HoldingShortPhase>(run.Follower.Phases?.CurrentPhase);
        FollowingPhase queued = ArmedFollow(run.Follower);
        Assert.Contains(queued.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28L")));
        Assert.Contains("W", Canonical(queued.ControllerHoldShorts));

        Assert.True(run.Engine.SendCommand(FollowerCs, "RES").Success);
        run.Engine.TickOneSecond();
        HoldingShortPhase next = TickUntilHolding(run.Engine, run.Follower, LongHoldBudgetSeconds);
        Assert.Equal("W", next.HoldShort.TargetName);
    }

    /// <summary>
    /// <c>RES CROSS 28L HS W</c> to a follower held at a controller taxiway point with its follow queued releases the hold onto that
    /// follow, which carries the crossing and the hold short: it crosses 28L without stopping and holds at W.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldAtATaxiwayPoint_ResCrossOfARunwayAheadWithATaxiwayHoldShort_IsTheQueuedFollows(bool assignedRoute)
    {
        if (StartHeldAtATaxiwayPoint(assignedRoute) is not { } run)
        {
            return;
        }

        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES CROSS 28L HS W");
        output.WriteLine($"RES CROSS 28L HS W: {res.Success} {res.Message}");
        Assert.True(res.Success, res.Message);
        run.Engine.TickOneSecond();
        HoldingShortPhase next = TickUntilHolding(run.Engine, run.Follower, LongHoldBudgetSeconds);
        Assert.Equal("W", next.HoldShort.TargetName);
    }

    /// <summary>
    /// A RES to a follower held at a controller taxiway point with its follow queued reads back only what was said — the RES and
    /// any crossing or hold short it carries — with no route, as a CROSS there does: the follow drives, so the assigned route is
    /// never read back, stale or not.
    /// </summary>
    [Theory]
    [InlineData(true, "RES CROSS 28L HS W", "resume taxi, cross runway 28L, hold short of W")]
    [InlineData(false, "RES CROSS 28L HS W", "resume taxi, cross runway 28L, hold short of W")]
    [InlineData(true, "RES", "resume taxi")]
    [InlineData(true, "RES HS W", "resume taxi, hold short of W")]
    public void HeldAtATaxiwayPoint_Res_ReadsBackNoRoute(bool assignedRoute, string command, string expected)
    {
        if (StartHeldAtATaxiwayPoint(assignedRoute) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = true;
        run.Follower.PendingPilotTransmissions.Clear();
        CommandResult res = run.Engine.SendCommand(FollowerCs, command);
        output.WriteLine($"{command}: {res.Success} {res.Message}");
        Assert.True(res.Success, res.Message);
        PilotTransmission readback = Assert.Single(run.Follower.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        output.WriteLine($"readback: {readback.Text}");
        Assert.Equal(expected, readback.Text);
        Assert.DoesNotContain("via", readback.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>RES CROSS</c> with a runway HS to a follower held at the 28R bar with its follow armed is judged on its follow route, as the
    /// same CROSS is: a runway named that the route does not cross refuses it.
    /// </summary>
    [Fact]
    public void HoldingWithAnArmedFollow_ResCrossWithARunwayHoldShortAndAnOffRouteRunway_IsRefused()
    {
        if (StageRunwayState("E") is not { } run)
        {
            return;
        }

        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES CROSS 28R 15 HS 28L");
        Assert.False(res.Success, res.Message);
        Assert.Equal($"unable, runway 15 is not on the route following {LeadCs}", res.Message);
        Assert.IsType<HoldingShortPhase>(run.Follower.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A runway HS to a follower held at a runway bar, of a runway its armed follow is cleared across and it has entered, is refused
    /// as already entered, as a RES or CROSS carrying it is, and the armed follow keeps the clearance.
    /// </summary>
    [Fact]
    public void HoldingWithAnArmedFollow_RunwayHoldShortOfAnEnteredPreClearedRunway_IsRefused()
    {
        if (StageRunwayState("G") is not { } run)
        {
            return;
        }

        FollowingPhase armed = ArmedFollow(run.Follower);
        armed.ClearToCross(RunwayIdentifier.Parse("28R"));
        PutOn28R(run);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", hs.Message);
        Assert.Contains(armed.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary>
    /// A runway HS to a follower held at a controller taxiway point, of a runway its queued follow is cleared across and it has
    /// entered, is refused as already entered, and the queued follow keeps the clearance.
    /// </summary>
    [Fact]
    public void HeldAtATaxiwayPoint_RunwayHoldShortOfAnEnteredPreClearedRunway_IsRefused()
    {
        if (StartHeldAtATaxiwayPoint(assignedRoute: true) is not { } run)
        {
            return;
        }

        FollowingPhase queued = ArmedFollow(run.Follower);
        queued.ClearToCross(RunwayIdentifier.Parse("28R"));
        PutOn28R(run);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", hs.Message);
        Assert.Contains(queued.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary>
    /// <c>CROSS 28R 28L</c> at the 28R bar, then <c>HS 28L</c> while the follower crosses 28R: 28L leaves the clearance of the follow
    /// queued behind the crossing, and the follower holds at the 28L bar.
    /// </summary>
    [Fact]
    public void CrossingWithAFollowQueued_RunwayHoldShortOfTheNextRunway_HoldsAtItsBar()
    {
        if (StartCrossing28RWithTheFollowQueued() is not { } run)
        {
            return;
        }

        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28L");
        output.WriteLine($"HS 28L while crossing 28R: {hs.Success} {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        FollowingPhase queued = QueuedFollowOf(run.Follower);
        Assert.DoesNotContain(queued.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28L")));

        HoldingShortPhase hold = TickUntilHolding(run.Engine, run.Follower, LongHoldBudgetSeconds);
        Assert.Equal(HoldShortReason.RunwayCrossing, hold.HoldShort.Reason);
        Assert.True(RunwayIdentifier.Parse(hold.HoldShort.TargetName!).Overlaps(RunwayIdentifier.Parse("28L")), hold.HoldShort.TargetName);
    }

    /// <summary>An HS of the runway the follower is crossing, its follow queued behind the crossing, is refused: it has entered it.</summary>
    [Fact]
    public void CrossingWithAFollowQueued_RunwayHoldShortOfTheRunwayBeingCrossed_IsRefusedAsAlreadyEntered()
    {
        if (StartCrossing28RWithTheFollowQueued() is not { } run)
        {
            return;
        }

        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        Assert.False(hs.Success, hs.Message);
        Assert.Equal("Already entered RWY 28R; use HOLD or issue a new TAXI", hs.Message);
    }

    /// <summary>A taxiway HS while the follower crosses 28R is kept by the follow queued behind the crossing, and honoured.</summary>
    [Fact]
    public void CrossingWithAFollowQueued_TaxiwayHoldShort_IsKeptAndHeldAt()
    {
        if (StartCrossing28RWithTheFollowQueued() is not { } run)
        {
            return;
        }

        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS W");
        output.WriteLine($"HS W while crossing 28R: {hs.Success} {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        Assert.Contains("W", Canonical(QueuedFollowOf(run.Follower).ControllerHoldShorts));
        AssertHoldsAtWOnceFree(run);
    }

    /// <summary>
    /// <c>CROSS 28L HS 28R</c> to a follower cleared across 28R, inside its braking distance of the 28R bar: the hold short cannot be
    /// made, so it keeps the 28R clearance, says so, and continues across.
    /// </summary>
    [Fact]
    public void Following_CrossWithARunwayHoldShortInsideTheBrakingDistance_ContinuesAcross()
    {
        if (StartAtTheLastSecondShortOf28R() is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28L HS 28R");
        output.WriteLine($"CROSS 28L HS 28R: {cross.Message}");
        Assert.True(cross.Success, cross.Message);
        Assert.EndsWith("; Unable to hold short of runway 28R, continuing across", cross.Message);
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
        AssertPassesThe28RBar(run);
    }

    /// <summary>
    /// <c>RES HS 28R</c> to a follower cleared across 28R, inside its braking distance of the 28R bar: it keeps the clearance, says so,
    /// and continues across.
    /// </summary>
    [Fact]
    public void Following_ResWithARunwayHoldShortInsideTheBrakingDistance_ContinuesAcross()
    {
        if (StartAtTheLastSecondShortOf28R() is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES HS 28R");
        Assert.True(res.Success, res.Message);
        Assert.Equal("Unable to hold short of runway 28R, continuing across", res.Message);
        Assert.Contains(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
        AssertPassesThe28RBar(run);
    }

    /// <summary>
    /// A follower on the KOAK runway run (<see cref="StartRunwayRun"/>) brought to one state of the round 5 inventory: A rolling on
    /// its follow, B latched on the 28R bar, C cleared across 28R at the last second rolling short of its hold line, E held at the
    /// 28R bar with its follow armed, G the same with no assigned route, H stopped by a GIVEWAY while following. All but C and G
    /// carry the lead's route as their assigned route (<see cref="StartRunwayRunWithAssignedRoute"/>).
    /// </summary>
    private RunwayRun? StageRunwayState(string state)
    {
        RunwayRun? started = state switch
        {
            "C" => StartAtTheLastSecondShortOf28R(),
            "G" => StartRunwayRun(),
            _ => StartRunwayRunWithAssignedRoute(),
        };
        if (started is not { } run)
        {
            return null;
        }

        switch (state)
        {
            case "B":
                TickUntilLatchedOnThe28RBar(run);
                break;
            case "E":
                TickUntilHolding(run.Engine, run.Follower);
                break;
            case "G":
                TickUntilFollowRoute(run.Engine, run.Follower);
                TickUntilHolding(run.Engine, run.Follower);
                break;
            case "H":
                run.Follower.Ground.Hold = HoldDirective.GiveWay(LeadCs);
                break;
        }

        output.WriteLine(
            $"state {state}: phases {string.Join(" > ", run.Follower.Phases!.Phases.Skip(run.Follower.Phases.CurrentIndex).Select(p => p.Name))}"
        );
        return run;
    }

    private static void TickUntilLatchedOnThe28RBar(RunwayRun run)
    {
        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        for (int second = 1; (second <= HoldBudgetSeconds) && (run.Follower.Phases?.CurrentPhase == follow); second++)
        {
            run.Engine.TickOneSecond();
            if (((FollowingPhaseDto)follow.ToSnapshot()).LatchedBarNodeId == run.Chain[0].Id)
            {
                return;
            }
        }

        Assert.Fail("the follower never latched on the 28R bar");
    }

    /// <summary>
    /// A second <see cref="StartRunwayRun"/> cleared across 28R and played to the last whole second it rolls short of 28R's hold line
    /// (<see cref="LastSecondRollingShortOf28R"/>, found on a first run: the sim is deterministic).
    /// </summary>
    private RunwayRun? StartAtTheLastSecondShortOf28R()
    {
        if (StartRunwayRun() is not { } first)
        {
            return null;
        }

        int lastShort = LastSecondRollingShortOf28R(first);
        Assert.True(lastShort > 0, "the follower never rolled up to 28R's hold line");
        if (StartRunwayRun() is not { } run)
        {
            return null;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        for (int second = 1; second <= lastShort; second++)
        {
            run.Engine.TickOneSecond();
        }

        return run;
    }

    /// <summary>
    /// <see cref="StartRunwayRunWithAssignedRoute"/> (or <see cref="StartRunwayRun"/>) cleared across 28R while following, given an
    /// HS of the first taxiway past the 28R bar (<see cref="TaxiwayBeyond"/>), and played until it holds there with its follow queued.
    /// </summary>
    private RunwayRun? StartHeldAtATaxiwayPoint(bool assignedRoute)
    {
        RunwayRun? started = assignedRoute ? StartRunwayRunWithAssignedRoute() : StartRunwayRun();
        if (started is not { } run)
        {
            return null;
        }

        FollowingPhase follow = TickUntilFollowRoute(run.Engine, run.Follower);
        Assert.True(run.Engine.SendCommand(FollowerCs, "CROSS 28R").Success);
        string point = TaxiwayBeyond(Assert.IsType<TaxiRoute>(follow.FollowRoute), run.Chain[0].Id);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {point}");
        Assert.True(hs.Success, hs.Message);
        HoldingShortPhase held = CrossRunwaysUntilHoldingAt(run, point);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, held.HoldShort.Reason);
        output.WriteLine($"held short of {point} at node {held.HoldShort.NodeId}; follow route {follow.FollowRoute!.ToSummary()}");
        ArmedFollow(run.Follower);
        return run;
    }

    /// <summary>
    /// <see cref="StartRunwayRunWithAssignedRoute"/> held at the 28R bar, cleared <c>CROSS 28R 28L</c>, and played until it is on 28R
    /// in its crossing with the follow queued behind it.
    /// </summary>
    private RunwayRun? StartCrossing28RWithTheFollowQueued()
    {
        if (StageRunwayState("E") is not { } run)
        {
            return null;
        }

        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28R 28L");
        Assert.True(cross.Success, cross.Message);
        RunwayInfo runway = Runway28R();
        for (int second = 1; second <= HoldBudgetSeconds; second++)
        {
            run.Engine.TickOneSecond();
            if ((run.Follower.Phases?.CurrentPhase is CrossingRunwayPhase) && RunwayOccupancy.IsOnPavement(run.Follower, runway))
            {
                QueuedFollowOf(run.Follower);
                return run;
            }
        }

        Assert.Fail($"the follower was never on 28R crossing it; phase {run.Follower.Phases?.CurrentPhase?.Name}");
        return null;
    }

    private static FollowingPhase QueuedFollowOf(AircraftState follower) =>
        follower.Phases!.Phases.Skip(follower.Phases.CurrentIndex + 1).OfType<FollowingPhase>().First();

    /// <summary>
    /// Moves the held follower onto the 28R centerline node nearest the 28R bar, so it has entered 28R.
    /// </summary>
    private static void PutOn28R(RunwayRun run)
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(run.Follower.Ground.Layout);
        GroundNode onRunway = layout
            .Nodes.Values.Where(n => n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway("28R")))
            .OrderBy(n => GeoMath.DistanceNm(n.Position, run.Chain[0].Position))
            .First();
        run.Follower.Position = onRunway.Position;
        Assert.True(RunwayOccupancy.IsOnPavement(run.Follower, Runway28R()), "precondition: the follower must be on 28R");
    }

    /// <summary>Plays the follower on until it is on 28R pavement, failing if it holds at the 28R bar first.</summary>
    private static void AssertPassesThe28RBar(RunwayRun run)
    {
        RunwayInfo runway = Runway28R();
        for (int second = 1; second <= HoldBudgetSeconds; second++)
        {
            run.Engine.TickOneSecond();
            Assert.False(
                (run.Follower.Phases?.CurrentPhase is HoldingShortPhase held) && (held.HoldShort.NodeId == run.Chain[0].Id),
                "the follower held at the 28R bar"
            );
            if (RunwayOccupancy.IsOnPavement(run.Follower, runway))
            {
                return;
            }
        }

        Assert.Fail("the follower never got onto 28R");
    }

    /// <summary>Frees a GIVEWAY-stopped follower, then plays on, clearing it across each runway bar, until it holds short of W.</summary>
    private void AssertHoldsAtWOnceFree(RunwayRun run)
    {
        run.Follower.Ground.Hold = null;
        run.Engine.TickOneSecond();
        HoldingShortPhase atW = CrossRunwaysUntilHoldingAt(run, "W");
        Assert.Equal(HoldShortReason.ExplicitHoldShort, atW.HoldShort.Reason);
    }

    // ---- Round 5B (YAAT-3711): the chained HOLD, no route, the held point, a partial failure, RES at a taxiway point ----

    /// <summary>
    /// <c>CROSS 28R HS 28L; HOLD</c> to a rolling follower: a CROSS carrying a hold short is applied on the follow as one without is,
    /// so the chained HOLD waits on the crossing it cleared and applies once the follower is across 28R — never stranded, never
    /// early.
    /// </summary>
    [Fact]
    public void Following_CrossWithARunwayHoldShortThenHold_HoldsOnceAcrossTheClearedRunway()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run.Engine, run.Follower);
        CommandResult cross = run.Engine.SendCommand(FollowerCs, "CROSS 28R HS 28L; HOLD");
        Assert.True(cross.Success, cross.Message);
        RunwayInfo runway = Runway28R();
        bool wasOn28R = false;
        int clearOf28RAt = -1;
        int heldAt = -1;
        for (
            int second = 1;
            (second <= LongHoldBudgetSeconds) && (heldAt < 0) && (run.Follower.Phases?.CurrentPhase is not HoldingShortPhase);
            second++
        )
        {
            run.Engine.TickOneSecond();
            bool on28R = RunwayOccupancy.IsOnPavement(run.Follower, runway);
            wasOn28R |= on28R;
            if (wasOn28R && !on28R && (clearOf28RAt < 0))
            {
                clearOf28RAt = second;
            }

            if (run.Follower.Ground.Hold is not null)
            {
                heldAt = second;
            }
        }

        output.WriteLine(
            $"on 28R: {wasOn28R}, clear of 28R at +{clearOf28RAt}s, HOLD applied at +{heldAt}s; phase {run.Follower.Phases?.CurrentPhase?.Name}"
        );
        Assert.True(heldAt > 0, "the HOLD chained behind CROSS 28R HS 28L never applied: stranded");
        Assert.True(wasOn28R && (clearOf28RAt > 0) && (heldAt >= clearOf28RAt), "the HOLD applied before the follower crossed 28R");
    }

    /// <summary>
    /// A taxiway HS to a follower whose follow has planned no route yet, with no assigned route, is kept by the follow as one carried
    /// in CROSS or RES is: read back, and armed on the first follow route planned.
    /// </summary>
    [Fact]
    public void Following_TaxiwayHoldShortWithNoPlanAndNoAssignedRoute_IsKeptByTheFollow()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase phase = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.Null(phase.FollowRoute);
        Assert.Null(run.Follower.Ground.AssignedTaxiRoute);
        CommandResult hs = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        output.WriteLine($"HS {run.Run.Crossing}: {hs.Success} {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        Assert.StartsWith("Hold short of", hs.Message);
        Assert.Equal([run.Run.Crossing], Canonical(phase.ControllerHoldShorts));

        run.Engine.TickOneSecond();
        HoldShortPoint point = Assert.Single(Assert.IsType<TaxiRoute>(phase.FollowRoute).HoldShortPoints);
        Assert.Equal(run.Junction.Id, point.NodeId);
    }

    /// <summary>
    /// A runway HS to a follower whose follow has planned no route yet, with no assigned route, takes that runway out of the
    /// follow's crossing clearance and reads back: it is not refused.
    /// </summary>
    [Fact]
    public void Following_RunwayHoldShortWithNoPlanAndNoAssignedRoute_RevokesTheCrossing()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.Null(follow.FollowRoute);
        Assert.Null(run.Follower.Ground.AssignedTaxiRoute);
        follow.ClearToCross(RunwayIdentifier.Parse("28R"));
        CommandResult hs = run.Engine.SendCommand(FollowerCs, "HS 28R");
        output.WriteLine($"HS 28R: {hs.Success} {hs.Message}");
        Assert.True(hs.Success, hs.Message);
        Assert.Equal("Hold short of runway 28R", hs.Message);
        Assert.DoesNotContain(follow.CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("28R")));
    }

    /// <summary>
    /// <c>HS B</c> to a follower already holding at its controller hold short of B, its follow queued, reads back and changes
    /// nothing: B is not kept again, so one RES releases the follower past B.
    /// </summary>
    [Fact]
    public void HeldAtATaxiwayPoint_HoldShortOfThatPoint_ReadsBackAndOneResReleases()
    {
        if (StartTaxiwayRun() is not { } run)
        {
            return;
        }

        TickUntilFollowRoute(run);
        Assert.True(run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}").Success);
        TickUntilHolding(run.Engine, run.Follower);
        FollowingPhase armed = ArmedFollow(run.Follower);
        Assert.Empty(armed.ControllerHoldShorts);

        CommandResult again = run.Engine.SendCommand(FollowerCs, $"HS {run.Run.Crossing}");
        output.WriteLine($"HS {run.Run.Crossing} while held there: {again.Success} {again.Message}");
        Assert.True(again.Success, again.Message);
        Assert.StartsWith("Hold short of", again.Message);
        Assert.Empty(armed.ControllerHoldShorts);

        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES");
        Assert.True(res.Success, res.Message);
        double junctionFt = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Junction.Position) * FeetPerNm;
        bool past = false;
        for (int second = 1; (second <= HoldBudgetSeconds) && !past; second++)
        {
            run.Engine.TickOneSecond();
            past = GeoMath.DistanceNm(run.Run.Chain[0].Position, run.Follower.Position) * FeetPerNm > junctionFt + 20.0;
        }

        Assert.True(past, $"the follower never drove past {run.Run.Crossing} after one RES; phase {run.Follower.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>
    /// <c>RES HS 28R 15</c> to a rolling follower whose follow has planned no route, cleared across both, with an assigned route that
    /// reaches 28R and not 15: 15 is a runway of the airport, so both are taken. With a runway the airport has not in its place, every
    /// hold short is judged before any is applied, so that one's refusal is the answer and nothing is revoked.
    /// </summary>
    [Fact]
    public void Following_ResWithTwoRunwayHoldShorts_TakesBothOrRevokesNothing()
    {
        if (StartRunwayRun() is not { } run)
        {
            return;
        }

        FollowingPhase follow = Assert.IsType<FollowingPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.Null(follow.FollowRoute);
        AircraftState lead = Assert.IsType<AircraftState>(run.Engine.FindAircraft(LeadCs));
        TaxiRoute leadRoute = Assert.IsType<TaxiRoute>(lead.Ground.AssignedTaxiRoute);
        TaxiRoute assigned = ChainRoute([run.Chain[3], run.Chain[2]]);
        assigned.Segments.AddRange(leadRoute.Segments.Skip(leadRoute.Segments.FindIndex(s => s.FromNodeId == run.Chain[2].Id)));
        run.Follower.Ground.AssignedTaxiRoute = assigned;
        follow.ClearToCross(RunwayIdentifier.Parse("28R"));
        follow.ClearToCross(RunwayIdentifier.Parse("15"));
        CommandResult refused = run.Engine.SendCommand(FollowerCs, "RES HS 28R 9");
        Assert.False(refused.Success, refused.Message);
        Assert.Equal("No match for HS 9 in follow route or taxi route", refused.Message);
        Assert.Equal(["28R", "15"], follow.CrossingClearedRunways.Select(static r => r.End1));
        CommandResult taken = run.Engine.SendCommand(FollowerCs, "RES HS 28R 15");
        Assert.True(taken.Success, taken.Message);
        Assert.Empty(follow.CrossingClearedRunways);
    }

    /// <summary>
    /// <c>RES CROSS 15</c> to a follower held at a controller taxiway point with its follow queued is judged on the follow's route,
    /// as the same CROSS is there: 15 is not on it, so it is refused, the follower stays held and the queued follow is not cleared.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldAtATaxiwayPoint_ResCrossOfAnOffRouteRunway_IsRefused(bool assignedRoute)
    {
        if (StartHeldAtATaxiwayPoint(assignedRoute) is not { } run)
        {
            return;
        }

        CommandResult res = run.Engine.SendCommand(FollowerCs, "RES CROSS 15");
        output.WriteLine($"RES CROSS 15: {res.Success} {res.Message}");
        Assert.False(res.Success, res.Message);
        Assert.Equal($"unable, runway 15 is not on the route following {LeadCs}", res.Message);
        Assert.IsType<HoldingShortPhase>(run.Follower.Phases?.CurrentPhase);
        Assert.DoesNotContain(ArmedFollow(run.Follower).CrossingClearedRunways, r => r.Overlaps(RunwayIdentifier.Parse("15")));
    }

    private sealed record RunwayRun(SimulationEngine Engine, List<GroundNode> Chain, AircraftState Follower);

    /// <summary>
    /// A C172 at KOAK B <c>Chain[3]</c>, facing the 28R bar, told <c>FOLLOWG</c> a C560 taxiing <c>TAXI B W 30</c> across 28R
    /// (<see cref="FollowCornerGeometry.StartTaxiingLead"/>).
    /// </summary>
    private RunwayRun? StartRunwayRun()
    {
        if (FollowCornerGeometry.StartTaxiingLead(output) is not { } lead)
        {
            return null;
        }

        AircraftState follower = FollowCornerGeometry.Spawn(
            FollowCornerGeometry.AirportId,
            FollowerCs,
            "C172",
            lead.Chain[3].Position,
            FollowCornerGeometry.Facing(lead.Chain[3], lead.Chain[2])
        );
        follower.Ground.Layout = lead.Layout;
        lead.Engine.World.AddAircraft(follower);
        CommandResult result = lead.Engine.SendCommand(FollowerCs, $"FOLLOWG {lead.Lead.Callsign}");
        Assert.True(result.Success, result.Message);
        return new RunwayRun(lead.Engine, lead.Chain, follower);
    }

    /// <summary>
    /// The straight KOAK run (<see cref="FindStraightRun"/>), its lead C172 taxiing on along it from two nodes past the junction
    /// (<paramref name="leadEdges"/> edges of it, else to its end), and a C172 follower at <c>Chain[0]</c> facing along it, told
    /// <c>FOLLOWG</c> the lead unless <paramref name="sendFollow"/> is false.
    /// </summary>
    private TaxiwayRun? StartTaxiwayRun(bool sendFollow = true, int? leadEdges = null)
    {
        if (FollowCornerGeometry.NewEngine(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } setup)
        {
            return null;
        }

        StraightRun? found = FindStraightRun(setup.Layout);
        Assert.True(found is not null, "KOAK has no straight taxiway run with another taxiway meeting it partway");
        StraightRun straight = found!;
        int leadAt = straight.JunctionIndex + 2;
        List<GroundNode> leadNodes = leadEdges is { } count ? straight.Chain[leadAt..(leadAt + count + 1)] : straight.Chain[leadAt..];
        AircraftState lead = FollowCornerGeometry.Spawn(
            setup.Layout.AirportId,
            LeadCs,
            "C172",
            leadNodes[0].Position,
            FollowCornerGeometry.Facing(leadNodes[0], leadNodes[1])
        );
        lead.Ground.Layout = setup.Layout;
        lead.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [.. Edges(leadNodes).Select(edge => new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.TaxiwayName })],
            HoldShortPoints = [],
        };
        lead.Phases = new PhaseList();
        lead.Phases.Add(new TaxiingPhase());
        setup.Engine.World.AddAircraft(lead);
        lead.Phases.Start(CommandDispatcher.BuildMinimalContext(lead, ActiveRunways.Empty, setup.Layout));

        AircraftState follower = FollowCornerGeometry.Spawn(
            setup.Layout.AirportId,
            FollowerCs,
            "C172",
            straight.Chain[0].Position,
            FollowCornerGeometry.Facing(straight.Chain[0], straight.Chain[1])
        );
        follower.Ground.Layout = setup.Layout;
        setup.Engine.World.AddAircraft(follower);
        output.WriteLine(
            $"run {string.Join(" ", straight.Chain.Select(n => $"#{n.Id}"))}, "
                + $"{straight.Crossing} meets it at #{straight.Chain[straight.JunctionIndex].Id}"
        );
        if (sendFollow)
        {
            CommandResult result = setup.Engine.SendCommand(FollowerCs, $"FOLLOWG {LeadCs}");
            Assert.True(result.Success, result.Message);
        }

        return new TaxiwayRun(setup.Engine, setup.Layout, straight, lead, follower);
    }

    /// <summary>
    /// The first straight run of <see cref="RunNodes"/> nodes along one KOAK taxiway, by start node id, with no runway hold-short
    /// node or runway edge on it, that another taxiway meets at a node between 350 and 900 ft along it — the junction — and at no
    /// node before, with at least 350 ft of the run beyond the junction; null with none.
    /// </summary>
    private static StraightRun? FindStraightRun(AirportGroundLayout layout)
    {
        foreach (GroundNode start in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            foreach (GroundEdge first in start.Edges.OfType<GroundEdge>().Where(IsPlainTaxiway).OrderBy(e => e.OtherNode(start).Id))
            {
                List<GroundNode> chain = StraightAlong(start, first, RunNodes);
                if ((chain.Count == RunNodes) && (JunctionOf(chain, first.TaxiwayName) is { } junction))
                {
                    return new StraightRun(chain, junction.Index, junction.Crossing);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a plain taxiway designator an HS can name (<c>B</c>, <c>W1</c>): a letter, then letters or
    /// digits.
    /// </summary>
    private static bool IsTaxiwayDesignator(string? name) =>
        (name is { Length: > 0 }) && char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    private static bool IsPlainTaxiway(GroundEdge edge) => !edge.IsRunwayCenterline && !edge.IsRamp && IsTaxiwayDesignator(edge.TaxiwayName);

    /// <summary>
    /// Up to <paramref name="nodes"/> nodes from <paramref name="start"/> along <paramref name="first"/>'s taxiway, each turn under
    /// 20°; empty when the run touches a runway.
    /// </summary>
    private static List<GroundNode> StraightAlong(GroundNode start, GroundEdge first, int nodes)
    {
        List<GroundNode> chain = [start, first.OtherNode(start)];
        while (chain.Count < nodes)
        {
            GroundNode here = chain[^1];
            double inDeg = GeoMath.BearingTo(chain[^2].Position, here.Position);
            GroundNode? next = here
                .Edges.OfType<GroundEdge>()
                .Where(e => IsPlainTaxiway(e) && (e.TaxiwayName == first.TaxiwayName))
                .Select(e => e.OtherNode(here))
                .Where(n => chain.All(held => held.Id != n.Id))
                .FirstOrDefault(n => Math.Abs(GeoMath.SignedBearingDifference(inDeg, GeoMath.BearingTo(here.Position, n.Position))) < 20.0);
            if (next is null)
            {
                break;
            }

            chain.Add(next);
        }

        bool touchesRunway = chain.Any(n =>
            (n.Type == GroundNodeType.RunwayHoldShort) || n.Edges.Any(e => e is GroundEdge { IsRunwayCenterline: true })
        );
        return touchesRunway ? [] : chain;
    }

    private static (int Index, string Crossing)? JunctionOf(List<GroundNode> chain, string taxiway)
    {
        double[] alongFt = new double[chain.Count];
        for (int i = 1; i < chain.Count; i++)
        {
            alongFt[i] = alongFt[i - 1] + (GeoMath.DistanceNm(chain[i - 1].Position, chain[i].Position) * FeetPerNm);
        }

        for (int j = 2; j <= chain.Count - 4; j++)
        {
            if ((alongFt[j] < 350.0) || (alongFt[j] > 900.0) || (alongFt[^1] - alongFt[j] < 350.0))
            {
                continue;
            }

            string? crossing = chain[j]
                .Edges.Select(e => e.TaxiwayName)
                .Where(name => IsTaxiwayDesignator(name) && (name != taxiway))
                .OrderBy(name => name, StringComparer.Ordinal)
                .FirstOrDefault(name => chain.Take(j).All(n => !n.Edges.Any(e => e.MatchesTaxiway(name))));
            if (crossing is not null)
            {
                return (j, crossing);
            }
        }

        return null;
    }

    private static List<DirectionalEdge> Edges(List<GroundNode> nodes) =>
        [
            .. nodes
                .Zip(nodes.Skip(1))
                .Select(pair => new DirectionalEdge
                {
                    Edge = FollowCornerGeometry.EdgeBetween(pair.First, pair.Second),
                    FromNode = pair.First,
                    ToNode = pair.Second,
                }),
        ];

    /// <summary>Taxiway names meeting any node of <paramref name="route"/>.</summary>
    private static HashSet<string> TaxiwaysOn(TaxiRoute route) =>
        [
            .. route
                .Segments.SelectMany(s => new[] { s.Edge.FromNode, s.Edge.ToNode })
                .SelectMany(n => n.Edges.Select(e => e.TaxiwayName))
                .Where(name => !string.IsNullOrEmpty(name)),
        ];

    /// <summary>The first taxiway, by name, that meets no node of <paramref name="route"/>.</summary>
    private static string TaxiwayOffRoute(AirportGroundLayout layout, TaxiRoute route)
    {
        HashSet<string> on = TaxiwaysOn(route);
        return layout
            .Nodes.Values.SelectMany(n => n.Edges.OfType<GroundEdge>())
            .Where(IsPlainTaxiway)
            .Select(e => e.TaxiwayName)
            .Where(name => !on.Contains(name))
            .Order(StringComparer.Ordinal)
            .First();
    }

    /// <summary>
    /// A one-edge assigned route off <paramref name="followRoute"/> whose end node another taxiway meets that no node of the
    /// follow route does, and that taxiway.
    /// </summary>
    private static (TaxiRoute Route, string Taxiway) AssignedRouteOffTheFollow(AirportGroundLayout layout, TaxiRoute followRoute)
    {
        HashSet<string> on = TaxiwaysOn(followRoute);
        foreach (GroundNode from in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            foreach (GroundEdge edge in from.Edges.OfType<GroundEdge>().Where(e => IsPlainTaxiway(e) && !on.Contains(e.TaxiwayName)))
            {
                GroundNode to = edge.OtherNode(from);
                string? taxiway = to
                    .Edges.OfType<GroundEdge>()
                    .Where(e => IsPlainTaxiway(e) && (e.TaxiwayName != edge.TaxiwayName) && !on.Contains(e.TaxiwayName))
                    .Select(e => e.TaxiwayName)
                    .Order(StringComparer.Ordinal)
                    .FirstOrDefault();
                if ((taxiway is not null) && (to.Type != GroundNodeType.RunwayHoldShort))
                {
                    var route = new TaxiRoute
                    {
                        Segments =
                        [
                            new TaxiRouteSegment
                            {
                                Edge = new DirectionalEdge
                                {
                                    Edge = edge,
                                    FromNode = from,
                                    ToNode = to,
                                },
                                TaxiwayName = edge.TaxiwayName,
                            },
                        ],
                        HoldShortPoints = [],
                    };
                    return (route, taxiway);
                }
            }
        }

        throw new InvalidOperationException("KOAK has no taxiway edge off the follow route ending where another off-route taxiway meets it");
    }

    private static FollowingPhase TickUntilFollowRoute(TaxiwayRun run) => TickUntilFollowRoute(run.Engine, run.Follower);

    private static FollowingPhase TickUntilFollowRoute(SimulationEngine engine, AircraftState follower)
    {
        for (int second = 1; second <= 10; second++)
        {
            engine.TickOneSecond();
            if (follower.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null } follow)
            {
                return follow;
            }
        }

        Assert.Fail($"the follow planned no route in 10 s; phase {follower.Phases?.CurrentPhase?.Name}");
        return null!;
    }

    private HoldingShortPhase TickUntilHolding(SimulationEngine engine, AircraftState follower, int budgetSeconds = HoldBudgetSeconds)
    {
        for (int second = 1; second <= budgetSeconds; second++)
        {
            engine.TickOneSecond();
            if (follower.Phases?.CurrentPhase is HoldingShortPhase hold)
            {
                output.WriteLine($"t={second} holding short at node {hold.HoldShort.NodeId} ({hold.HoldShort.TargetName}, {hold.HoldShort.Reason})");
                return hold;
            }
        }

        Assert.Fail($"the follower never held short in {budgetSeconds}s; phase {follower.Phases?.CurrentPhase?.Name}");
        return null!;
    }

    /// <summary>
    /// Snapshots <paramref name="run"/>'s engine through the recording JSON, restores it into a second engine, and plays both
    /// <see cref="RestoreCompareSeconds"/> on: the follower's position, heading, ground speed and phase match every second.
    /// </summary>
    private void AssertRestoredRunMatches(TaxiwayRun run)
    {
        string json = JsonSerializer.Serialize(run.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine restored = FollowCornerGeometry.NewEngine(output, autoCrossMode: AutoCrossRunwayMode.Off)!.Value.Engine;
        restored.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState twin = Assert.IsType<AircraftState>(restored.FindAircraft(FollowerCs));
        for (int second = 1; second <= RestoreCompareSeconds; second++)
        {
            run.Engine.TickOneSecond();
            restored.TickOneSecond();
            AircraftState live = run.Follower;
            string at = $"t=+{second}";
            Assert.True(live.Position == twin.Position, $"{at}: restored at {twin.Position}, live at {live.Position}");
            Assert.True(
                live.TrueHeading.Degrees == twin.TrueHeading.Degrees,
                $"{at}: heading {twin.TrueHeading.Degrees} vs {live.TrueHeading.Degrees}"
            );
            Assert.True(live.GroundSpeed == twin.GroundSpeed, $"{at}: ground speed {twin.GroundSpeed} vs {live.GroundSpeed}");
            Assert.Equal(live.Phases?.CurrentPhase?.Name, twin.Phases?.CurrentPhase?.Name);
        }
    }
}
