using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The crossing gate against an aircraft taxiing along the runway it would cross (7110.65 §3-1-3.a.4, a back-taxi), crossers and
/// a lander turning off: over the real SFO layout, mostly with the L crossing of 28R as the crossing point and an E75L at rest on
/// the 28R centreline just past it.
/// </summary>
public class RunwayCrossingGateBackTaxiTests(ITestOutputHelper output)
{
    /// <summary>Where the taxiing aircraft rests on 28R, ft from its landing threshold: past L, short of E.</summary>
    private const double RestAlongFt = 4947;

    private const string Taxier = "TST001";

    /// <summary>Taxiways with a 28R bar on each side, candidates for a crossing beyond K.</summary>
    private static readonly string[] CrossingTaxiways = ["L", "E", "D", "C", "R", "N", "P", "S1"];

    /// <summary>
    /// <c>TAXI 28R L</c>: the aircraft turns about on 28R and back-taxis toward the L crossing. The gate holds on every tick it is on
    /// the pavement until it reaches L, the turn about included.
    /// </summary>
    [Fact]
    public void BackTaxiTowardTheCrossing_HoldsOnEveryTickIncludingTheTurn()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        AircraftState taxier = staged.Taxier;
        Send(staged, "TAXI 28R L CROSS 1R");
        bool sawTheTurn = false;
        bool onL = false;
        for (int t = 0; (t <= 300) && !onL; t++)
        {
            if (t > 0)
            {
                staged.Ground.Engine.TickOneSecond();
            }

            onL = string.Equals(taxier.Ground.CurrentTaxiway, "L", StringComparison.OrdinalIgnoreCase);
            if (onL || !RunwayOccupancy.IsOnPavement(taxier, staged.Pavement))
            {
                continue;
            }

            double offAxisDeg = GeoMath.AbsBearingDifference(taxier.TrueHeading.Degrees, staged.Runway.TrueHeading.Degrees);
            sawTheTurn = sawTheTurn || (offAxisDeg is > 45.0 and < 135.0);
            bool clear = IsClear(staged, taxier, out string reason);
            if (t % 10 == 0)
            {
                output.WriteLine(
                    $"t+{t}s: phase={taxier.Phases!.CurrentPhase?.Name} gs={taxier.GroundSpeed:F1} hdg={taxier.TrueHeading.Degrees:F0} {reason}"
                );
            }

            Assert.False(clear, $"t+{t}s: the gate opened, {Taxier} at gs {taxier.GroundSpeed:F1} heading {taxier.TrueHeading.Degrees:F0}");
        }

        Assert.True(onL, "never reached L");
        Assert.True(sawTheTurn, "never saw the turn about on the pavement");
    }

    /// <summary>
    /// <c>TAXI E</c>: the aircraft taxis down 28R away from the L crossing, past it by the lander margin, on a route that leaves 28R
    /// ahead at E without reversing: the gate releases.
    /// </summary>
    [Fact]
    public void TaxiAwayPastTheCrossing_LeavingTheRunwayAhead_Releases()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        AircraftState taxier = TaxiE(staged);
        AssertPastTheCrossing(staged, taxier);

        Assert.True(IsClear(staged, taxier, out string reason), reason);
    }

    /// <summary>
    /// <c>TAXI E</c>, with the route's next leg, along 28R, doubled back on itself ahead of the aircraft: moving away from the
    /// L crossing and past it, but its route reverses on the runway, so the gate holds.
    /// </summary>
    [Fact]
    public void TaxiAwayPastTheCrossing_RouteReversingOnTheRunway_Holds()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        AircraftState taxier = TaxiE(staged);
        AssertPastTheCrossing(staged, taxier);
        TaxiRoute route = Assert.IsType<TaxiRoute>(taxier.Ground.AssignedTaxiRoute);
        int index = route.CurrentSegmentIndex;
        TaxiRouteSegment leg = route.Segments[index];
        Assert.True(
            RunwayOccupancy.IsWithinPavement(leg.Edge.ToNode.Position, staged.Pavement),
            $"the route's next leg ends off 28R: {route.ToSummary()}"
        );
        var back = new TaxiRouteSegment { Edge = leg.Edge.Edge.Directed(leg.Edge.ToNode, leg.Edge.FromNode), TaxiwayName = leg.TaxiwayName };
        route.Segments.Insert(index + 1, back);
        route.Segments.Insert(index + 2, leg);

        Assert.False(IsClear(staged, taxier, out _), $"the gate opened for a route reversing on 28R: {route.ToSummary()}");
    }

    /// <summary>
    /// An aircraft crossing 28R on L, on the pavement, does not close the crossing: on its taxi route across (<c>TAXI L CROSS 28R</c>),
    /// and in a runway crossing phase for 28R.
    /// </summary>
    [Fact]
    public void CrosserInItsRunwayCrossingOnThePavement_DoesNotBlock()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        GroundNode bar = staged.LBars[0];
        GroundNode farBar = staged.LBars[1];
        AircraftState crossing = SfoGroundHarness.SpawnAt(
            staged.Ground,
            "TST003",
            "C172",
            (bar, new TrueHeading(GeoMath.BearingTo(bar.Position, farBar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = staged.Ground.Engine.SendCommand(crossing.Callsign, "TAXI L CROSS 28R");
        Assert.True(taxi.Success, $"TAXI L CROSS 28R refused: {taxi.Message}");
        output.WriteLine($"route: {crossing.Ground.AssignedTaxiRoute?.ToSummary() ?? "(none)"}");
        int seconds = SfoGroundHarness.TickUntil(staged.Ground.Engine, () => RunwayOccupancy.IsOnPavement(crossing, staged.Pavement), 120, null);
        output.WriteLine($"on 28R in {crossing.Phases?.CurrentPhase?.Name} after {seconds} s");
        Assert.True(RunwayOccupancy.IsOnPavement(crossing, staged.Pavement), "the crosser never reached 28R's pavement");
        Assert.True(IsClear(staged, crossing, out string onRoute), $"crossing on its taxi route: {onRoute}");

        crossing.Phases = new PhaseList();
        crossing.Phases.Add(new CrossingRunwayPhase(bar.Id, farBar.Id, "28R"));
        Assert.IsType<CrossingRunwayPhase>(crossing.Phases.CurrentPhase);

        Assert.True(IsClear(staged, crossing, out string inPhase), $"crossing in its runway crossing phase: {inPhase}");
    }

    /// <summary>
    /// An aircraft crossing 28R on L by its taxi route (<c>TAXI L CROSS 28R</c>), past the centreline node and still on the
    /// pavement, given a heading along 28R's axis to stand in for a taxiway meeting the runway at a shallow angle (no shallow
    /// crossing was looked for in the layouts; L is staged on the real SFO layout): it stays a crosser and does not close the
    /// crossing.
    /// </summary>
    [Fact]
    public void CrosserPastTheCentrelineHeadingAlongTheAxis_DoesNotBlock()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        GroundNode bar = staged.LBars[0];
        GroundNode farBar = staged.LBars[1];
        AircraftState crossing = SfoGroundHarness.SpawnAt(
            staged.Ground,
            "TST003",
            "C172",
            (bar, new TrueHeading(GeoMath.BearingTo(bar.Position, farBar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = staged.Ground.Engine.SendCommand(crossing.Callsign, "TAXI L CROSS 28R");
        Assert.True(taxi.Success, $"TAXI L CROSS 28R refused: {taxi.Message}");
        bool PastTheCentreline() =>
            (crossing.Ground.AssignedTaxiRoute?.CurrentSegment is { } segment)
            && segment.Edge.FromNode.Edges.Exists(edge => edge.IsRunwayCenterline && edge.MatchesRunway("28R"))
            && RunwayOccupancy.IsOnPavement(crossing, staged.Pavement);
        int seconds = SfoGroundHarness.TickUntil(staged.Ground.Engine, PastTheCentreline, 120, null);
        output.WriteLine($"past the 28R centreline node after {seconds} s, phase {crossing.Phases?.CurrentPhase?.Name}");
        Assert.True(PastTheCentreline(), "the crosser never left the 28R centreline node on the pavement");
        crossing.TrueHeading = staged.Runway.TrueHeading;
        crossing.TrueTrack = staged.Runway.TrueHeading;
        crossing.IndicatedAirspeed = 10;

        Assert.True(IsClear(staged, crossing, out string reason), reason);
    }

    /// <summary>
    /// An aircraft stopped on the 28R centreline along its axis with no route and no runway assignment, in a phase that says
    /// nothing about the runway: it is using the runway, so it closes the crossing.
    /// </summary>
    [Fact]
    public void StoppedAlongTheRunwayWithNoRoute_Holds()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        LatLon threshold = LandingThreshold.Resolve(staged.Runway, staged.Ground.Layout);
        LatLon rest = GeoMath.ProjectPoint(threshold, staged.Runway.TrueHeading, 7000.0 / GeoMath.FeetPerNm);
        AircraftState stopped = SfoGroundHarness.SpawnAt(
            staged.Ground,
            "TST004",
            "E75L",
            (VirtualNode.Create(rest.Lat, rest.Lon), staged.Runway.TrueHeading),
            new TaxiingPhase()
        );
        Assert.Null(stopped.Ground.AssignedTaxiRoute);
        Assert.Null(stopped.Phases!.AssignedRunway);
        Assert.IsType<TaxiingPhase>(stopped.Phases.CurrentPhase);

        Assert.False(IsClear(staged, stopped, out string reason), $"the gate opened: {reason}");
    }

    /// <summary>
    /// A B772 landed on 28R turning off onto K (<c>EL K</c>), whose stop leaves its tail inside 28R's line, with the crossing
    /// beyond K: its exit lies wholly before the point, so it releases the crossing although it will not clear the runway.
    /// </summary>
    [Fact]
    public void TurnOntoAnExitWhollyBeforeThePoint_TailStoppingInsideTheLine_Releases()
    {
        SimulationEngine engine = SfoExitCapacityTests.CreateEngine(output);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));
        AircraftState arrival = SfoExitCapacityTests.AddArrival(engine, layout, "UAL1", "B772", "28R");
        CommandResult exitK = engine.SendCommand("UAL1", "EL K");
        Assert.True(exitK.Success, $"EL K failed: {exitK.Message}");
        RunwayInfo pavement = Assert.IsType<RunwayInfo>(RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("SFO")));
        int seconds = SfoGroundHarness.TickUntil(
            engine,
            () =>
                (arrival.Phases?.CurrentPhase is RunwayExitPhase { StopsTailInsideRunwayLine: true, IsOnCenterline: false, IsOnApproachLeg: false })
                && RunwayOccupancy.IsOnPavement(arrival, pavement),
            400,
            null
        );
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        output.WriteLine($"in the turn onto {exit.ExitTaxiway} after {seconds} s, tail inside: {exit.StopsTailInsideRunwayLine}");
        Assert.True(exit.StopsTailInsideRunwayLine && !exit.IsOnApproachLeg, "never in the turn onto K with its tail stopping inside 28R");
        GroundNode holdShort = Assert.IsType<GroundNode>(exit.TargetHoldShortNode);
        TrueHeading heading = arrival.Phases!.AssignedRunway!.TrueHeading;
        double AlongFt(GroundNode node) => GeoMath.AlongTrackDistanceNm(node.Position, holdShort.Position, heading) * GeoMath.FeetPerNm;
        List<GroundNode> beyond = CrossingTaxiways
            .Select(taxiway => TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28R", taxiway))
            .Where(bars => (bars.Count == 2) && bars.All(node => AlongFt(node) > 500.0))
            .MinBy(bars => bars.Min(AlongFt))!;
        Assert.NotNull(beyond);
        output.WriteLine($"crossing beyond K at bars #{beyond[0].Id}/#{beyond[1].Id}, {beyond.Min(AlongFt):F0} ft past K's bar");
        AircraftState crosser = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            "TST002",
            "C172",
            (beyond[0], heading),
            new HoldingInPositionPhase()
        );
        var site = new CrossingSite(layout, beyond[0].Position, beyond[1].Position);

        Assert.True(RunwayCrossingGate.IsClear(crosser, pavement, [crosser, arrival], site, out string reason), reason);
    }

    /// <summary>
    /// An aircraft crossing 28R on L whose route jogs along the centreline for 60 ft at the centreline node (offset taxiway halves;
    /// no offset crossing was looked for in the layouts, so the jog is a route edit on the real SFO L crossing), standing at the
    /// start of the jog: it is a crosser and does not close the crossing.
    /// </summary>
    [Fact]
    public void CrosserWithAShortCentrelineJog_DoesNotBlock()
    {
        if (Stage() is not { } staged)
        {
            return;
        }

        GroundNode bar = staged.LBars[0];
        GroundNode farBar = staged.LBars[1];
        AircraftState crossing = SfoGroundHarness.SpawnAt(
            staged.Ground,
            "TST003",
            "C172",
            (bar, new TrueHeading(GeoMath.BearingTo(bar.Position, farBar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = staged.Ground.Engine.SendCommand(crossing.Callsign, "TAXI L CROSS 28R");
        Assert.True(taxi.Success, $"TAXI L CROSS 28R refused: {taxi.Message}");
        TaxiRoute route = Assert.IsType<TaxiRoute>(crossing.Ground.AssignedTaxiRoute);
        int onCentreline = route.Segments.FindIndex(s => s.Edge.ToNode.Edges.Exists(e => e.IsRunwayCenterline && e.MatchesRunway("28R")));
        Assert.True(onCentreline >= 0, $"the crossing route never reaches the 28R centreline: {route.ToSummary()}");
        GroundNode centreNode = route.Segments[onCentreline].Edge.ToNode;
        GroundNode beyond = route.Segments[onCentreline + 1].Edge.ToNode;
        LatLon jogEnd = GeoMath.ProjectPoint(centreNode.Position, staged.Runway.TrueHeading, 60.0 / GeoMath.FeetPerNm);
        GroundNode jogNode = VirtualNode.Create(jogEnd.Lat, jogEnd.Lon);
        route.Segments[onCentreline + 1] = VirtualNode.CreateSegment(centreNode, jogNode, "RWY10L/28R");
        route.Segments.Insert(onCentreline + 2, VirtualNode.CreateSegment(jogNode, beyond, "L"));
        route.CurrentSegmentIndex = onCentreline + 1;
        crossing.Position = centreNode.Position;
        crossing.TrueHeading = staged.Runway.TrueHeading;
        crossing.TrueTrack = staged.Runway.TrueHeading;
        crossing.IndicatedAirspeed = 5;
        output.WriteLine($"jogged route: {route.ToSummary()}");

        Assert.True(IsClear(staged, crossing, out string reason), reason);
    }

    private sealed record Staged(
        SfoGround Ground,
        AircraftState Taxier,
        AircraftState Crosser,
        RunwayInfo Runway,
        RunwayInfo Pavement,
        IReadOnlyList<GroundNode> LBars,
        CrossingSite Site
    );

    /// <summary>
    /// The E75L at rest on the 28R centreline <see cref="RestAlongFt"/> from the landing threshold, nose down 28R, holding in
    /// position; a C172 asking to cross, holding at a 28R bar on D; and the L crossing's two 28R bars as the site. Null when the
    /// layout or nav data is absent.
    /// </summary>
    private Staged? Stage()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway);
        LatLon threshold = LandingThreshold.Resolve(runway, ground.Layout);
        LatLon rest = GeoMath.ProjectPoint(threshold, runway.TrueHeading, RestAlongFt / GeoMath.FeetPerNm);
        AircraftState taxier = SfoGroundHarness.SpawnAt(
            ground,
            Taxier,
            "E75L",
            (VirtualNode.Create(rest.Lat, rest.Lon), runway.TrueHeading),
            new HoldingInPositionPhase()
        );
        taxier.Phases!.AssignedRunway = runway;
        List<GroundNode> lBars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, "28R", "L");
        Assert.Equal(2, lBars.Count);
        GroundNode dBar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, "28R", "D")[0];
        AircraftState crosser = SfoGroundHarness.SpawnAt(ground, "TST002", "C172", (dBar, runway.TrueHeading), new HoldingInPositionPhase());
        RunwayInfo pavement = Assert.IsType<RunwayInfo>(RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("SFO")));
        foreach (GroundNode bar in lBars)
        {
            double alongFt = GeoMath.AlongTrackDistanceNm(bar.Position, rest, runway.TrueHeading) * GeoMath.FeetPerNm;
            double crossFt = GeoMath.SignedCrossTrackDistanceNm(bar.Position, rest, runway.TrueHeading) * GeoMath.FeetPerNm;
            output.WriteLine($"28R bar on L #{bar.Id}: {alongFt:F0} ft along from the aircraft, {crossFt:F0} ft across");
        }

        var site = new CrossingSite(ground.Layout, lBars[0].Position, lBars[1].Position);
        return new Staged(ground, taxier, crosser, runway, pavement, lBars, site);
    }

    private void Send(Staged staged, string command)
    {
        CommandResult result = staged.Ground.Engine.SendCommand(Taxier, command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    /// <summary>Sends <c>TAXI E</c> and ticks until the aircraft taxis, at most 30 s.</summary>
    private AircraftState TaxiE(Staged staged)
    {
        Send(staged, "TAXI E CROSS 1L");
        AircraftState taxier = staged.Taxier;
        SfoGroundHarness.TickUntil(staged.Ground.Engine, () => taxier.Phases?.CurrentPhase is TaxiingPhase, 30, null);
        Assert.IsType<TaxiingPhase>(taxier.Phases?.CurrentPhase);
        Assert.True(RunwayOccupancy.IsOnPavement(taxier, staged.Pavement), "the taxiing aircraft is off 28R's pavement");
        return taxier;
    }

    /// <summary>The aircraft is past the L crossing's downrange bar along 28R by the lander margin.</summary>
    private static void AssertPastTheCrossing(Staged staged, AircraftState taxier)
    {
        TrueHeading heading = staged.Runway.TrueHeading;
        LatLon a = staged.Site.Near!.Value;
        LatLon b = staged.Site.Far!.Value;
        LatLon farther = (GeoMath.AlongTrackDistanceNm(b, a, heading) >= 0.0) ? b : a;
        double lengthFt = AircraftLength.ResolveFt(taxier.AircraftType);
        double marginFt = Math.Max(lengthFt, (lengthFt / 2.0) + (AircraftFootprint.ResolveWingspanFt(staged.Crosser.AircraftType) / 2.0));
        double pastFt = GeoMath.AlongTrackDistanceNm(taxier.Position, farther, heading) * GeoMath.FeetPerNm;
        Assert.True(pastFt >= marginFt, $"only {pastFt:F0} ft past the L crossing, margin {marginFt:F0} ft");
    }

    private static bool IsClear(Staged staged, AircraftState taxier, out string reason) =>
        RunwayCrossingGate.IsClear(staged.Crosser, staged.Pavement, [staged.Crosser, taxier], staged.Site, out reason);
}
