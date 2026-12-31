using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// The walk past a runway's far hold-short bar that carries an aircraft's tail clear of it: where it ends when nothing is in its
/// way, and where it is cut when another runway's bar is.
/// </summary>
public class TailWalkTests(ITestOutputHelper output)
{
    /// <summary>KOAK taxiway G's 28R/10L bar north of the runway, the far bar of a northbound crossing.</summary>
    private const int OakFarBarId = 361;

    private const double EndToleranceFt = 0.1;

    /// <summary>The first and second nodes of G north of the bar, the ends of the straight the walk is cut on.</summary>
    private static readonly LatLon FirstOnFromBar = new(37.728205, -122.212845);

    private static readonly LatLon SecondOnFromBar = new(37.728373, -122.212805);

    [Fact]
    public void CrossingEndingOnFarBar_C172OnOakG_EndsHalfItsLengthAndTheMarginPastTheBar()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return;
        }

        GroundNode farBar = layout.Nodes[OakFarBarId];
        GroundNode nearBar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28R", "G").Single(node => node.Id != farBar.Id);
        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, AutoCrossRunwayMode.Off);
        AircraftState aircraft = BareTaxiFirstStepHeadingTests.SpawnAt(
            layout,
            nearBar.Position,
            new TrueHeading(GeoMath.BearingTo(nearBar.Position, farBar.Position)),
            new HoldingInPositionPhase()
        );
        aircraft.Ground.CurrentTaxiway = "G";
        engine.World.AddAircraft(aircraft);

        TaxiRoute slice = CrossingSlice(engine, aircraft, "TAXI G 28R", "CROSS 28R");

        TaxiRouteSegment last = slice.Segments[^1];
        double pastBarFt = GeoMath.DistanceNm(farBar.Position, last.Edge.ToNode.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"slice ends {pastBarFt:F2} ft from #{farBar.Id}, on a segment from #{last.FromNodeId}");
        Assert.InRange(pastBarFt, 23.6 - EndToleranceFt, 23.6 + EndToleranceFt);
        // The cut leg is the start of G's straight from the first node past the bar to the next one on.
        GroundNode from = last.Edge.FromNode;
        Assert.InRange(FeetBetween(from.Position, FirstOnFromBar), 0.0, 1.0);

        (List<TaxiRouteSegment> walked, GroundNode? cutBar) = WalkFrom(layout, farBar, nearBar, "G", "C172");
        Assert.Null(cutBar);
        Assert.InRange(FeetBetween(walked[^1].Edge.ToNode.Position, last.Edge.ToNode.Position), 0.0, EndToleranceFt);
        Assert.Contains(from.Edges, edge => edge.MatchesTaxiway("G") && (FeetBetween(edge.OtherNode(from).Position, SecondOnFromBar) <= 1.0));
    }

    [Fact]
    public void CrossingEndingOnFarBar_LongTypeOnSfoK_IsCutShortOfTheNextRunwaysBar()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode start = GroundNodeLookup.Junction(ground.Layout, "K", "B");
        GroundNode otherBar = GroundNodeLookup.HoldShortBar(ground.Layout, "28R", "K", start);
        GroundNode farBar = GroundNodeLookup.HoldShortBar(ground.Layout, "28L", "K", otherBar);
        var north = new TrueHeading(GeoMath.BearingTo(start.Position, farBar.Position));
        AircraftState aircraft = SfoGroundHarness.SpawnAt(ground, "UAL1356", "B77W", (start, north), new HoldingInPositionPhase());

        TaxiRoute slice = CrossingSlice(ground.Engine, aircraft, "TAXI K 28L", "CROSS 28L");

        GroundNode end = slice.Segments[^1].Edge.ToNode;
        double halfLengthFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        double shortOfOtherFt = GeoMath.DistanceNm(end.Position, otherBar.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"slice ends {shortOfOtherFt:F2} ft short of #{otherBar.Id}, half length {halfLengthFt:F2} ft");
        double expectedFt = halfLengthFt + GroundNavigator.SetBackStopMarginFt;
        Assert.InRange(shortOfOtherFt, expectedFt - EndToleranceFt, expectedFt + EndToleranceFt);

        (List<TaxiRouteSegment> walked, GroundNode? cutBar) = WalkFrom(ground.Layout, farBar, start, "K", "B77W");
        Assert.Equal(otherBar.Id, cutBar?.Id);
        Assert.InRange(FeetBetween(walked[^1].Edge.ToNode.Position, end.Position), 0.0, EndToleranceFt);
    }

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>
    /// The walk called on its own, from <paramref name="farBar"/> approached along <paramref name="taxiway"/> from the side of
    /// <paramref name="from"/>, for half the length and the clearance margin.
    /// </summary>
    private static (List<TaxiRouteSegment> Segments, GroundNode? CutBar) WalkFrom(
        AirportGroundLayout layout,
        GroundNode farBar,
        GroundNode from,
        string taxiway,
        string aircraftType
    )
    {
        IGroundEdge edge = farBar.Edges.Where(e => e.MatchesTaxiway(taxiway)).MinBy(e => FeetBetween(e.OtherNode(farBar).Position, from.Position))!;
        double lengthFt = AircraftLength.ResolveFt(aircraftType);
        RunwayIdentifier crossed = farBar.RunwayId!.Value;
        var input = new TailWalkInput(
            layout,
            edge.Directed(edge.OtherNode(farBar), farBar),
            ((lengthFt / 2.0) + RunwayTailClearance.MarginFt) / GeoMath.FeetPerNm,
            lengthFt,
            crossed,
            null,
            null,
            "N1259",
            NullLogger.Instance
        );
        List<TaxiRouteSegment> segments = [];
        GroundNode? cutBar = TailWalk.Append(input, segments);
        return (segments, cutBar);
    }

    /// <summary>
    /// Sends <paramref name="taxi"/>, ticks to the hold at the near bar, sends <paramref name="cross"/> and returns the slice the
    /// crossing then drives.
    /// </summary>
    private TaxiRoute CrossingSlice(SimulationEngine engine, AircraftState aircraft, string taxi, string cross)
    {
        CommandResult taxied = engine.SendCommand(aircraft.Callsign, taxi);
        output.WriteLine($"{taxi}: {taxied.Success} — {taxied.Message}");
        Assert.True(taxied.Success, taxied.Message);
        int held = SfoGroundHarness.TickUntil(engine, () => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 300, null);
        Assert.True(held > 0, $"never held short (phase {aircraft.Phases?.CurrentPhase?.Name})");

        CommandResult crossed = engine.SendCommand(aircraft.Callsign, cross);
        output.WriteLine($"{cross}: {crossed.Success} — {crossed.Message}");
        Assert.True(crossed.Success, crossed.Message);
        int built = SfoGroundHarness.TickUntil(
            engine,
            () => aircraft.Phases?.CurrentPhase is CrossingRunwayPhase { CrossingRoute: not null },
            120,
            null
        );
        Assert.True(built > 0, $"never crossing (phase {aircraft.Phases?.CurrentPhase?.Name})");
        TaxiRoute slice = Assert.IsType<CrossingRunwayPhase>(aircraft.Phases?.CurrentPhase).CrossingRoute!;
        SfoGroundHarness.DumpRoute(output, slice);
        return slice;
    }
}
