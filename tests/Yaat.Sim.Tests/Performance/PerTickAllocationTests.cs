using System.Runtime;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Performance;

/// <summary>
/// Per-call allocation at three per-tick lookups, each paired with a test pinning its result to the code it replaced:
/// <see cref="CommandSchemeParser.ToCanonical"/> against <see cref="CommandScheme.Default"/>, the SFO Class B path
/// prediction, and <see cref="AirportGroundLayout.FindNearestTaxiEdge"/> against a verbatim full-edge scan.
/// </summary>
public sealed class PerTickAllocationTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    /// <summary>How far outside the SFO Class B a predicted path needs no entry: a margin wide enough to scan every ring.</summary>
    private const double BravoMarginNm = 0.5;

    private const string Sfo = "SFO";

    [Fact]
    public void ToCanonical_NoArgument_AllocatesNothing()
    {
        AssertNoAllocation(
            "ToCanonical",
            warmup: 100,
            calls: 1000,
            () => _ = CommandSchemeParser.ToCanonical(CanonicalCommandType.ClimbMaintain, null)
        );
    }

    [Fact]
    public void ToCanonical_MatchesTheDefaultSchemeForEveryType()
    {
        var scheme = CommandScheme.Default();
        foreach (CanonicalCommandType type in Enum.GetValues<CanonicalCommandType>())
        {
            string primary = scheme.Patterns.TryGetValue(type, out CommandPattern? pattern) ? pattern.PrimaryVerb : "";
            Assert.Equal(primary, CommandSchemeParser.ToCanonical(type, null));

            // The empty argument is one ParseTaxiToParking refuses, so the TTP route expansion never runs here.
            string argument = (type == CanonicalCommandType.TaxiToParking) ? "" : "X1";
            Assert.Equal((primary.Length == 0) ? "" : $"{primary} {argument}", CommandSchemeParser.ToCanonical(type, argument));
        }
    }

    [Theory]
    [InlineData(BravoMarginNm, Sfo)]
    [InlineData(0.0, null)]
    public void BravoFirstEntry_PathWithNoEntry_AllocatesNothing(double marginNm, string? onlyArea)
    {
        PredictedPath path = PathJustWestOfTheBravo();
        Assert.Null(BravoPathPredictor.FirstEntry(path, AirspaceDatabase.Default, marginNm, onlyArea));

        AssertNoAllocation(
            "FirstEntry",
            warmup: 20,
            calls: 200,
            () => _ = BravoPathPredictor.FirstEntry(path, AirspaceDatabase.Default, marginNm, onlyArea)
        );
    }

    /// <summary>A solo VFR aircraft over northern Nevada, out of reach of every Class B and C: no path is built.</summary>
    [Fact]
    public void BoundaryRespect_FarFromAnyClassBOrC_AllocatesNothing()
    {
        var ac = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            Position = new LatLon(41.0, -117.0),
            TrueHeading = new TrueHeading(90),
            TrueTrack = new TrueHeading(90),
            Altitude = 7500,
            IndicatedAirspeed = 110,
            HasMadeInitialContact = true,
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", HasFlightPlan = true },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(180);
        var scenario = new SimScenarioState
        {
            ScenarioId = "test-boundary-respect-allocation",
            ScenarioName = "Boundary Respect Allocation",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = true,
        };

        AssertNoAllocation(
            "TickAirspaceBoundaryRespect",
            warmup: 20,
            calls: 200,
            () => PilotProactive.TickAirspaceBoundaryRespect(ac, scenario, AirspaceDatabase.Default, _ => null, MinimalPhaseContext.For)
        );
    }

    [Fact]
    public void ContainsLateral_InsideTheBounds_AllocatesNothing()
    {
        AirspaceVolume volume = AirspaceDatabase.Default.ClassBArea(Sfo)[0];
        IReadOnlyList<LatLon> ring = volume.Rings[0];
        var inside = new LatLon(ring.Average(vertex => vertex.Lat), ring.Average(vertex => vertex.Lon));

        AssertNoAllocation("ContainsLateral", warmup: 20, calls: 1000, () => _ = volume.ContainsLateral(inside));
    }

    [Fact]
    public void BuildCorridors_SecondCall_AllocatesNothing()
    {
        IReadOnlyList<string> airports = ["OAK", "SFO"];
        NavigationDatabase navDb = NavigationDatabase.Instance;
        Assert.NotEmpty(ConflictAlertDetector.BuildCorridors(airports, navDb));

        AssertNoAllocation("BuildCorridors", warmup: 1, calls: 100, () => _ = ConflictAlertDetector.BuildCorridors(airports, navDb));
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void BuildCorridors_MatchesForApproachAtEveryRunwayEnd(string airport)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        IReadOnlyList<RunwayInfo> runways = navDb.GetRunways("K" + airport);
        Assert.NotEmpty(runways);

        IReadOnlyList<RunwayCorridor> corridors = ConflictAlertDetector.BuildCorridors(["K" + airport], navDb);
        Assert.Equal(runways.Count * 2, corridors.Count);
        for (int i = 0; i < runways.Count; i++)
        {
            AssertCorridorMatches(runways[i].ForApproach(runways[i].Id.End1), corridors[2 * i]);
            AssertCorridorMatches(runways[i].ForApproach(runways[i].Id.End2), corridors[(2 * i) + 1]);
        }
    }

    [Theory]
    [InlineData("1R")]
    [InlineData("1L")]
    [InlineData("19R")]
    [InlineData("28L")]
    public void EndFor_MatchesForApproach_ForADesignatorNormalizationChanges(string designator)
    {
        string normalized = RunwayIdentifier.NormalizeDesignator(designator);
        RunwayInfo runway = Assert.Single(
            NavigationDatabase.Instance.GetRunways("KSFO"),
            rw => (rw.Id.End1 == normalized) || (rw.Id.End2 == normalized)
        );

        OrientedRunwayEnd end = runway.EndFor(designator);
        RunwayInfo oriented = runway.ForApproach(designator);
        Assert.Equal(oriented.ThresholdLatitude, end.ThresholdLatitude);
        Assert.Equal(oriented.ThresholdLongitude, end.ThresholdLongitude);
        Assert.Equal(oriented.TrueHeading.Degrees, end.TrueHeading.Degrees);
        Assert.Equal(oriented.ElevationFt, end.ElevationFt);
    }

    [Fact]
    public void NearestTaxiEdge_AllocatesNothingAfterTheFirstCall()
    {
        if (new TestAirportGroundData().GetLayout("KSFO") is not { } layout)
        {
            Assert.Skip("KSFO layout not available");
            return;
        }

        LatLon[] positions = [.. layout.Nodes.Values.Where((_, index) => index % 7 == 0).Select(node => node.Position)];
        Assert.NotEmpty(positions);

        int next = 0;
        AssertNoAllocation(
            "FindNearestTaxiEdge",
            warmup: 10,
            calls: 1000,
            () =>
            {
                LatLon at = positions[next];
                next = (next + 1) % positions.Length;
                _ = layout.FindNearestTaxiEdge(at.Lat, at.Lon);
            }
        );
    }

    [Theory]
    [InlineData("KSFO")]
    [InlineData("KOAK")]
    public void NearestTaxiEdge_MatchesTheFullScanAtEveryNodeAndEdgeMidpoint(string airport)
    {
        if (new TestAirportGroundData().GetLayout(airport) is not { } layout)
        {
            Assert.Skip($"{airport} layout not available");
            return;
        }

        int queries = 0;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            AssertSameNearestEdge(layout, node.Position.Lat, node.Position.Lon);
            queries++;
        }

        foreach (GroundEdge edge in layout.Edges)
        {
            (double midLat, double midLon) = Midpoint(edge);
            AssertSameNearestEdge(layout, midLat, midLon);
            queries++;
        }

        _output.WriteLine($"{airport}: {queries} query points match the full scan");
    }

    [Fact]
    public void AssertNoAllocation_MeasuresWithBackgroundGcOff()
    {
        GCLatencyMode outside = GCSettings.LatencyMode;
        GCLatencyMode during = outside;
        AssertNoAllocation("LatencyMode", warmup: 1, calls: 1, () => during = GCSettings.LatencyMode);
        Assert.Equal(GCLatencyMode.Batch, during);
        Assert.Equal(outside, GCSettings.LatencyMode);
    }

    /// <summary>
    /// Runs <paramref name="body"/> <paramref name="warmup"/> times to settle the JIT and then asserts that
    /// <paramref name="calls"/> more allocate nothing on the calling thread, reporting the measured bytes per call either way.
    /// The measured window runs in batch latency mode, which overrides <c>gcConcurrent</c> so no background GC runs while
    /// the thread is measured (a concurrent GC charges the thread up to one allocation quantum it never allocated), and the
    /// blocking collect finishes any background GC already under way before the window opens.
    /// </summary>
    private void AssertNoAllocation(string site, int warmup, int calls, Action body)
    {
        for (int i = 0; i < warmup; i++)
        {
            body();
        }

        GCLatencyMode saved = GCSettings.LatencyMode;
        long bytes = 0;
        try
        {
            GCSettings.LatencyMode = GCLatencyMode.Batch;
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < calls; i++)
            {
                body();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        finally
        {
            GCSettings.LatencyMode = saved;
        }

        double perCall = (double)bytes / calls;
        _output.WriteLine($"{site}: {bytes} bytes over {calls} calls = {perCall:F2} bytes per call");
        Assert.True(bytes == 0, $"{site} allocated {perCall:F2} bytes per call over {calls} calls ({bytes} bytes)");
    }

    /// <summary>
    /// An 8 s westward path at 7500 ft starting just outside every SFO Class B volume, the altitude band and the margin both
    /// live so every candidate volume scans its rings.
    /// </summary>
    private static PredictedPath PathJustWestOfTheBravo()
    {
        IReadOnlyList<AirspaceVolume> sfo = AirspaceDatabase.Default.ClassBArea(Sfo);
        LatLon start = OutsideTheSfoVolumes(sfo);
        const double stepNm = 130.0 / 3600.0;
        var points = new List<PathPoint>(9);
        for (int second = 0; second <= 8; second++)
        {
            LatLon at = GeoMath.ProjectPoint(start, new TrueHeading(270), second * stepNm);
            points.Add(new PathPoint(at, 7500, second * stepNm, second));
        }

        return new PredictedPath(points);
    }

    private static LatLon OutsideTheSfoVolumes(IReadOnlyList<AirspaceVolume> sfo)
    {
        var nearWestRing = new LatLon(37.62, -122.885);
        for (double nm = 0; nm <= 40; nm += 0.25)
        {
            LatLon point = GeoMath.ProjectPoint(nearWestRing, new TrueHeading(270), nm);
            if (!sfo.Any(volume => volume.Contains(point, 7500)))
            {
                return point;
            }
        }

        throw new InvalidOperationException("no point west of the SFO Class B at 7500 ft");
    }

    private static void AssertCorridorMatches(RunwayInfo oriented, RunwayCorridor corridor)
    {
        Assert.Equal(oriented.ThresholdLatitude, corridor.Threshold.Lat);
        Assert.Equal(oriented.ThresholdLongitude, corridor.Threshold.Lon);
        Assert.Equal((oriented.TrueHeading.Degrees + 180.0) % 360.0, corridor.OutboundCourse.Degrees);
        Assert.Equal(oriented.ElevationFt, corridor.FieldElevationFt);
    }

    private static (double Lat, double Lon) Midpoint(GroundEdge edge)
    {
        GroundNode a = edge.Nodes[0];
        GroundNode b = edge.Nodes[1];
        return ((a.Position.Lat + b.Position.Lat) / 2.0, (a.Position.Lon + b.Position.Lon) / 2.0);
    }

    private static void AssertSameNearestEdge(AirportGroundLayout layout, double lat, double lon)
    {
        AirportGroundLayout.NearestTaxiEdge? expected = FullScanNearestTaxiEdge(layout, lat, lon);
        AirportGroundLayout.NearestTaxiEdge? actual = layout.FindNearestTaxiEdge(lat, lon);
        Assert.Equal(expected.HasValue, actual.HasValue);
        if ((expected is not { } want) || (actual is not { } got))
        {
            return;
        }

        Assert.Same(want.Edge, got.Edge);
        Assert.Equal(want.DistNm, got.DistNm);
        Assert.Equal(want.FootLat, got.FootLat);
        Assert.Equal(want.FootLon, got.FootLon);
        Assert.Equal(want.AlongNm, got.AlongNm);
        Assert.Equal(want.Clamped, got.Clamped);
    }

    /// <summary>
    /// Today's <see cref="AirportGroundLayout.FindNearestTaxiEdge"/> scan, copied verbatim: every node's edges, first-seen
    /// dedup through a per-call set, straight non-runway-centerline non-ramp edges only, strict minimum.
    /// </summary>
    private static AirportGroundLayout.NearestTaxiEdge? FullScanNearestTaxiEdge(AirportGroundLayout layout, double lat, double lon)
    {
        GroundEdge? bestEdge = null;
        double bestDistNm = double.MaxValue;
        double bestFootLat = 0;
        double bestFootLon = 0;
        double bestAlongNm = 0;
        bool bestClamped = false;

        var seen = new HashSet<IGroundEdge>();
        foreach (GroundNode node in layout.Nodes.Values)
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (!seen.Add(edge))
                {
                    continue;
                }

                if (edge is not GroundEdge straight)
                {
                    continue;
                }

                if (edge.IsRunwayCenterline || edge.IsRamp)
                {
                    continue;
                }

                (double footLat, double footLon, double alongNm, bool clamped) = GeoMath.FootOfPerpendicular(
                    lat,
                    lon,
                    straight.Nodes[0].Position.Lat,
                    straight.Nodes[0].Position.Lon,
                    straight.Nodes[1].Position.Lat,
                    straight.Nodes[1].Position.Lon
                );
                double distNm = GeoMath.DistanceNm(lat, lon, footLat, footLon);
                if (distNm < bestDistNm)
                {
                    bestDistNm = distNm;
                    bestEdge = straight;
                    bestFootLat = footLat;
                    bestFootLon = footLon;
                    bestAlongNm = alongNm;
                    bestClamped = clamped;
                }
            }
        }

        return bestEdge is null
            ? null
            : new AirportGroundLayout.NearestTaxiEdge
            {
                Edge = bestEdge,
                DistNm = bestDistNm,
                FootLat = bestFootLat,
                FootLon = bestFootLon,
                AlongNm = bestAlongNm,
                Clamped = bestClamped,
            };
    }
}
