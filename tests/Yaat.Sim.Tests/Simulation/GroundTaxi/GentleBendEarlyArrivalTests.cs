using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-485: a taxiing aircraft declares arrival at a pass-through node up to the loose straight-arrival threshold (~91 ft)
/// short of it. At a gentle, unrounded bend that early arrival leaves it d·sin(δ) off the next segment's line, which is not a
/// pivot or a start from rest: it keeps its taxi speed through the bend and steers back onto the line at speed, as a crew does
/// (AC 150/5300-13B ch.1 def. 91-92), rather than being held to <see cref="GroundNavigator.ReacquireSpeedKts"/>.
/// </summary>
public class GentleBendEarlyArrivalTests(ITestOutputHelper output)
{
    /// <summary>The bend's turn range (deg): a real gentle bend, well clear of collinear and of the slow-turn corner class.</summary>
    private const double MinBendDeg = 10.0;

    private const double MaxBendDeg = 30.0;

    /// <summary>The bend's in-edge is at least this long (ft): 1.5 × the loose arrival threshold, so the aircraft arrives early.</summary>
    private const double MinInEdgeFt = 1.5 * GroundNavigator.NodeArrivalThresholdNm * GeoMath.FeetPerNm;

    /// <summary>The bend's out-edge is at least this long (ft).</summary>
    private const double MinOutEdgeFt = 100.0;

    /// <summary>The straight run-in to the bend is at least this long (ft), so the aircraft is at taxi speed by the bend.</summary>
    private const double MinRunInFt = 250.0;

    /// <summary>The run-in's edges are this collinear (deg) or better.</summary>
    private const double MaxCollinearDeg = 2.0;

    /// <summary>How far (ft) past the start node the aircraft starts, clear of that node.</summary>
    private const double StartStandoffFt = 30.0;

    /// <summary>How far past the bend (ft) the speed is watched: the early arrival's offset is steered out by then.</summary>
    private const double WatchPastNodeFt = 100.0;

    /// <summary>The window (ft) before the bend the speed is watched from: the loose arrival threshold and a margin.</summary>
    private const double WatchBeforeNodeFt = 150.0;

    private const int MaxTickSeconds = 120;

    [Theory]
    [InlineData("C172")]
    [InlineData("B738")]
    public void GentleBend_EarlyArrival_KeepsTaxiSpeed(string type)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (GroundNode start, GroundNode bend, GroundNode next, string taxiway) = FirstGentleBend(layout);
        var inHeading = new TrueHeading(GeoMath.BearingTo(start.Position, bend.Position));
        double outBearing = GeoMath.BearingTo(bend.Position, next.Position);
        output.WriteLine(
            $"{taxiway} {start.Id} -> {bend.Id} -> {next.Id}: bend {GeoMath.AbsBearingDifference(inHeading.Degrees, outBearing):F1} deg"
        );

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-sfo-gentle-bend",
                ScenarioName = "SFO Gentle Bend",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "SFO",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        LatLon spawn = GeoMath.ProjectPoint(start.Position, inHeading, StartStandoffFt / GeoMath.FeetPerNm);
        AircraftState aircraft = SpawnAt(layout, spawn, inHeading, type, taxiway);
        engine.World.AddAircraft(aircraft);
        GroundNode end = TaxiStartsOnOccupiedTaxiwayTests.NodesAhead(bend, outBearing, taxiway).Last();
        string command = $"TAXI {taxiway} #{end.Id}";
        output.WriteLine(command);
        CommandResult taxi = engine.SendCommand(aircraft.Callsign, command);
        Assert.True(taxi.Success, $"'{command}' was refused: {taxi.Message}");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(route.Segments, s => (s.FromNodeId == bend.Id) && (s.ToNodeId == next.Id));

        double minSpeedKts = double.MaxValue;
        double alongFt = double.NegativeInfinity;
        for (int second = 1; (second <= MaxTickSeconds) && (alongFt < WatchPastNodeFt); second++)
        {
            engine.TickOneSecond();
            double distFt = GeoMath.DistanceNm(aircraft.Position, bend.Position) * GeoMath.FeetPerNm;
            alongFt = GeoMath.AlongTrackDistanceNm(aircraft.Position, bend.Position, new TrueHeading(outBearing)) * GeoMath.FeetPerNm;
            if ((alongFt >= 0.0) || (distFt <= WatchBeforeNodeFt))
            {
                minSpeedKts = Math.Min(minSpeedKts, aircraft.GroundSpeed);
            }

            output.WriteLine($"t={second}s dist={distFt:F0} ft along={alongFt:F0} ft GS={aircraft.GroundSpeed:F2} kt");
        }

        Assert.True(alongFt >= WatchPastNodeFt, $"the {type} got only {alongFt:F0} ft past node {bend.Id} in {MaxTickSeconds}s");
        double floorKts = GroundNavigator.ReacquireSpeedKts + 5.0;
        Assert.True(
            minSpeedKts > floorKts,
            $"the {type} slowed to {minSpeedKts:F2} kt through the gentle bend at node {bend.Id}, not above {floorKts:F1} kt"
        );
    }

    /// <summary>
    /// The SFO gentle bend with the longest straight run-in: a node joining two straight edges of one taxiway (neither a ramp
    /// nor a runway centreline) at a bend of <see cref="MinBendDeg"/>-<see cref="MaxBendDeg"/>, its in-edge long enough for the
    /// loose arrival threshold (<see cref="MinInEdgeFt"/>), reached along collinear edges of the same taxiway at least
    /// <see cref="MinRunInFt"/> long. Returns the run-in's first node, the bend and the node after it.
    /// </summary>
    private static (GroundNode Start, GroundNode Bend, GroundNode Next, string Taxiway) FirstGentleBend(AirportGroundLayout layout)
    {
        (GroundNode? Start, GroundNode? Bend, GroundNode? Next, string? Taxiway, double RunInFt) best = default;
        foreach (GroundNode node in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            List<GroundEdge> edges = [.. StraightEdges(node)];
            foreach (
                (GroundEdge into, GroundEdge outOf) in edges.SelectMany(i =>
                    edges.Where(o => (o != i) && (o.TaxiwayName == i.TaxiwayName)).Select(o => (i, o))
                )
            )
            {
                GroundNode before = into.OtherNode(node);
                GroundNode next = outOf.OtherNode(node);
                if (!IsGentleBend(before, node, next))
                {
                    continue;
                }

                (GroundNode start, double runInFt) = RunIn(before, node, into.TaxiwayName);
                if (runInFt > best.RunInFt)
                {
                    best = (start, node, next, into.TaxiwayName, runInFt);
                }
            }
        }

        Assert.True(best.RunInFt >= MinRunInFt, $"SFO's longest run-in to a gentle bend is only {best.RunInFt:F0} ft");
        return (best.Start!, best.Bend!, best.Next!, best.Taxiway!);
    }

    private static IEnumerable<GroundEdge> StraightEdges(GroundNode node) =>
        node.Edges.OfType<GroundEdge>().Where(e => !e.IsRamp && !e.IsRunwayCenterline);

    private static bool IsGentleBend(GroundNode before, GroundNode node, GroundNode next)
    {
        double inFt = GeoMath.DistanceNm(before.Position, node.Position) * GeoMath.FeetPerNm;
        double outFt = GeoMath.DistanceNm(node.Position, next.Position) * GeoMath.FeetPerNm;
        double bendDeg = GeoMath.AbsBearingDifference(
            GeoMath.BearingTo(before.Position, node.Position),
            GeoMath.BearingTo(node.Position, next.Position)
        );
        return (bendDeg >= MinBendDeg) && (bendDeg <= MaxBendDeg) && (inFt >= MinInEdgeFt) && (outFt >= MinOutEdgeFt);
    }

    /// <summary>
    /// The first node of the collinear straight run of <paramref name="taxiway"/> ending at <paramref name="node"/> through
    /// <paramref name="before"/>, and its length (ft).
    /// </summary>
    private static (GroundNode Start, double RunInFt) RunIn(GroundNode before, GroundNode node, string taxiway)
    {
        double bearing = GeoMath.BearingTo(before.Position, node.Position);
        double runFt = GeoMath.DistanceNm(before.Position, node.Position) * GeoMath.FeetPerNm;
        GroundNode current = before;
        HashSet<int> seen = [node.Id, before.Id];
        while (
            StraightEdges(current)
                .Where(e => e.TaxiwayName == taxiway)
                .Select(e => e.OtherNode(current))
                .FirstOrDefault(n =>
                    !seen.Contains(n.Id)
                    && (GeoMath.AbsBearingDifference(GeoMath.BearingTo(n.Position, current.Position), bearing) <= MaxCollinearDeg)
                )
                is { } previous
        )
        {
            runFt += GeoMath.DistanceNm(previous.Position, current.Position) * GeoMath.FeetPerNm;
            seen.Add(previous.Id);
            current = previous;
        }

        return (current, runFt);
    }

    private static AircraftState SpawnAt(AirportGroundLayout layout, LatLon position, TrueHeading heading, string type, string taxiway)
    {
        var aircraft = new AircraftState
        {
            Callsign = $"N{type}",
            AircraftType = type,
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "SFO", Destination = "LAX" },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = taxiway;
        return aircraft;
    }
}
