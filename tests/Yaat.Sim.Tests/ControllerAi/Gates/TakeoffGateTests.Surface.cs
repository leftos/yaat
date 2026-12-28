using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Crossings left on the departure's own route, and other aircraft across or partly over the runway.</summary>
public partial class TakeoffGateTests
{
    private static readonly GateBlock Unmade = new(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null);

    /// <summary>The crossing counts behind an explicit hold too, and until the route has passed it.</summary>
    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, false)]
    public void CrossingAheadOnTheRoute_ClosesWhateverHoldComesFirst(bool cleared, int segmentIndex, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AirportGroundLayout layout = Layout("OAK");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new TaxiingPhase());
        GroundNode bar = BarOf(layout, Runway("OAK", "28L"));
        IGroundEdge edge = bar.Edges[0];
        GroundNode before = edge.OtherNode(bar);
        departure.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments =
            [
                new TaxiRouteSegment { Edge = edge.Directed(bar, before), TaxiwayName = edge.TaxiwayName },
                new TaxiRouteSegment { Edge = edge.Directed(before, bar), TaxiwayName = edge.TaxiwayName },
            ],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = before.Id,
                    Reason = HoldShortReason.ExplicitHoldShort,
                    TargetName = "B",
                },
                new HoldShortPoint
                {
                    NodeId = bar.Id,
                    Reason = HoldShortReason.RunwayCrossing,
                    TargetName = "28L/10R",
                    IsCleared = cleared,
                },
            ],
            CurrentSegmentIndex = segmentIndex,
        };
        AssertClosesOnly(closes, Evaluate(departure, runway, 100), Unmade);
    }

    [Fact]
    public void DepartureStillCrossingAnotherRunway_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new CrossingRunwayPhase(0, 1, "28L/10R"));
        AssertOnly(Evaluate(departure, runway, 100), Unmade);
    }

    /// <summary>
    /// The crossing lasts as long as its phase, which ends with the tail past the far hold line: 100 ft off the pavement, moving,
    /// is over the line, and wherever it is the phase still has the runway to clear. A crossing of another runway is none.
    /// </summary>
    [Theory]
    [InlineData("28R/10L", "OAK", 100, true)]
    [InlineData("28R/10L", "OAK", 600, true)]
    [InlineData("28L/10R", "OAK", 600, false)]
    [InlineData("28R/10L", "SFO", 600, false)]
    public void AircraftCrossingOverTheHoldLine_Closes(string crossed, string airport, double offPavementFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        double rightFt = -((runway.WidthFt / 2) + offPavementFt);
        AircraftState crosser = Aircraft("SWA2", "B738", runway, Abeam(runway, 3000, rightFt));
        crosser.AirportId = airport;
        crosser.TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90);
        crosser.IndicatedAirspeed = 10;
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(new CrossingRunwayPhase(0, 1, crossed) { Status = PhaseStatus.Active });
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, crosser);
        AssertClosesOnly(closes, result, new GateBlock(GateBlockKind.CrossingInProgress, "SWA2", "3-1-3", null));
    }

    [Theory]
    [InlineData(-10, true)]
    [InlineData(600, false)]
    public void LanderMovingOffWithItsTailOverThePavement_Closes(double tailPastEdgeFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        double gearFt = (runway.WidthFt / 2) + (AircraftBody.Of("B738").LengthFt / 2) + tailPastEdgeFt;
        AircraftState lander = Aircraft("SWA2", "B738", runway, Abeam(runway, 3700, gearFt));
        lander.TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90);
        lander.IndicatedAirspeed = 12;
        lander.Phases = new PhaseList();
        lander.Phases.Add(new TaxiingPhase { Status = PhaseStatus.Active });
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, lander);
        AssertClosesOnly(closes, result, new GateBlock(GateBlockKind.RunwayOccupied, "SWA2", "3-9-6.b", null));
    }

    /// <summary>A bar the controller told the departure to hold short of protects a crossing like any other runway bar.</summary>
    [Fact]
    public void ExplicitHoldShortOfARunwayAhead_IsACrossingLeft()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new TaxiingPhase());
        departure.Ground.AssignedTaxiRoute = RouteTo(Runway("OAK", "28L"), HoldShortReason.ExplicitHoldShort, "28L", endsAtBar: true);
        AssertOnly(Evaluate(departure, runway, 100), Unmade);
    }

    /// <summary>A route that ends at the departure runway's own bar crosses nothing there; one that goes on crosses it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ExplicitHoldShortOfTheDepartureRunwayAhead_IsACrossingOnlyWhenTheRouteGoesOn(bool endsAtBar, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new TaxiingPhase());
        departure.Ground.AssignedTaxiRoute = RouteTo(runway, HoldShortReason.ExplicitHoldShort, "28R", endsAtBar);
        AssertClosesOnly(closes, Evaluate(departure, runway, 100), Unmade);
    }

    /// <summary>Lined up on the runway in use, whatever the taxi route still holds is behind the departure.</summary>
    [Fact]
    public void LinedUpWithACrossingLeftOnTheOldRoute_IsOpen()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        foreach (Phase phase in new Phase[] { new LinedUpAndWaitingPhase(), new LineUpPhase() })
        {
            AircraftState departure = InPosition(runway, "C172");
            departure.Phases = WithPhase(runway, phase);
            departure.Ground.AssignedTaxiRoute = RouteTo(Runway("OAK", "28L"), HoldShortReason.RunwayCrossing, "28L/10R", endsAtBar: true);
            Assert.Empty(Evaluate(departure, runway, 100).Blocks);
        }
    }

    /// <summary>Held at the runway's near bar with its far bar still to come, the departure has the runway itself to cross.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldAtTheRunwaysOwnBar_IsACrossingOnlyWithALaterBarForIt(bool laterBar)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        TaxiRoute route = RouteTo(runway, HoldShortReason.RunwayCrossing, "28R/10L", endsAtBar: false);
        HoldShortPoint held = route.HoldShortPoints[0];
        if (laterBar)
        {
            AirportGroundLayout layout = Layout("OAK");
            GroundNode near = layout.Nodes[held.NodeId];
            GroundNode far =
                RunwayHoldBars.NearestSameSideBar(layout, runway, Abeam(runway, 3000, -300)) ?? throw new InvalidOperationException("no far bar");
            Assert.NotEqual(near.Id, far.Id);
            IGroundEdge edge = far.Edges[0];
            route.Segments.Add(new TaxiRouteSegment { Edge = edge.Directed(edge.OtherNode(far), far), TaxiwayName = edge.TaxiwayName });
            route.HoldShortPoints.Add(
                new HoldShortPoint
                {
                    NodeId = far.Id,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                }
            );
        }

        route.CurrentSegmentIndex = 1;
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new HoldingShortPhase(held, HoldShortArrival.HeldShort));
        departure.Ground.AssignedTaxiRoute = route;
        AssertClosesOnly(laterBar, Evaluate(departure, runway, 100), Unmade);
    }

    /// <summary>A route to a bar of <paramref name="barRunway"/> held for <paramref name="reason"/>, and back off it unless it ends there.</summary>
    private static TaxiRoute RouteTo(RunwayInfo barRunway, HoldShortReason reason, string target, bool endsAtBar)
    {
        GroundNode bar = BarOf(Layout(barRunway.AirportId), barRunway);
        IGroundEdge edge = bar.Edges[0];
        GroundNode before = edge.OtherNode(bar);
        List<TaxiRouteSegment> segments = [new TaxiRouteSegment { Edge = edge.Directed(before, bar), TaxiwayName = edge.TaxiwayName }];
        if (!endsAtBar)
        {
            segments.Add(new TaxiRouteSegment { Edge = edge.Directed(bar, before), TaxiwayName = edge.TaxiwayName });
        }

        return new TaxiRoute
        {
            Segments = segments,
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = bar.Id,
                    Reason = reason,
                    TargetName = target,
                },
            ],
        };
    }

    private static GroundNode BarOf(AirportGroundLayout layout, RunwayInfo runway) =>
        RunwayHoldBars.NearestSameSideBar(layout, runway, Abeam(runway, 3000, 300)) ?? throw new InvalidOperationException("no bar on the runway");
}
