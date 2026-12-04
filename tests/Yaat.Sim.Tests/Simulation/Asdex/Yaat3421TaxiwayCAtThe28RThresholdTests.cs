using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Asdex;

/// <summary>
/// YAAT-3421: an arrival on short final for SFO 28R raised TAXIWAY LANDING on C for one tick as it crossed the runway end.
/// Taxiway C crosses the 10L end of 28R/10L at right angles, its centerline about 53 ft inside the seeded 28R footprint, so
/// the 0.015 NM (91 ft) taxiway reach pokes about 38 ft out past the footprint's end, under every 28R arrival. A tick that
/// falls in that band (UAL880 at t=97 of S2-SFO-3, 14 ft before the footprint, 47 ft above the field, tracking 297.9 true,
/// 67 ft from C) is read as a landing on C, though the arrival is aligned with 28R and crossing C at 90 degrees. A lander
/// tracking along C's parallel section north of 28R (the ACA759 geometry) must still alert.
/// </summary>
public sealed class Yaat3421TaxiwayCAtThe28RThresholdTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/yaat3421-sfo-28r-taxiway-c-recording.yaat-bug-report-bundle.zip";
    private const string Sfo = "SFO";
    private const string Lander = "UAL880";
    private const double TaxiwayReachNm = 0.015;

    /// <summary>
    /// The recorded arrival, replayed from t=90 through its touchdown on 28R, raises no taxiway-landing alert on any second,
    /// and in particular not at t=97, where it is airborne, below 300 ft, aligned with 28R and within reach of C.
    /// </summary>
    [Fact]
    public void RecordedArrivalCrossingTaxiwayCAtThe28REnd_RaisesNoTaxiwayLanding()
    {
        TestVnasData.EnsureInitialized();
        if (RecordingLoader.OpenArchive(RecordingPath) is not { } archive)
        {
            output.WriteLine($"Skipped: {RecordingPath} is not present");
            return;
        }

        using (archive)
        {
            TimedSnapshot snapshot = archive.ReadSnapshotAt(90) ?? throw new InvalidOperationException("no snapshot at or before t=90");
            var groundData = RecordingGroundData.VersionPinned(
                RecordingPath,
                "the threshold geometry of taxiway C at the SFO 28R end is replayed as the archive bundles it"
            );
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            engine.RestoreFromSnapshot(snapshot.State);
            engine.ArmReplay(recording.Actions);

            double fieldElevationFt = NavigationDatabase.Instance.GetAirportElevation(Sfo) ?? 0;
            var raisedAt = new List<string>();
            bool sawTheThresholdTick = false;
            for (int t = (int)snapshot.ElapsedSeconds + 1; t <= 102; t++)
            {
                engine.ReplayOneSecond();
                AircraftState ac = engine.FindAircraft(Lander) ?? throw new InvalidOperationException($"{Lander} is not in the world at t={t}");
                double agl = ac.Altitude - fieldElevationFt;
                double toC = NearestTaxiwayNm(engine.World.GroundLayout!, ac.Position, "C");
                output.WriteLine(
                    $"t={t} {Lander} {ac.Position.Lat:F6},{ac.Position.Lon:F6} "
                        + $"agl={agl:F0} trk={ac.TrueTrack.Degrees:F1} "
                        + $"onGround={ac.IsOnGround} toC={toC * GeoMath.FeetPerNm:F0} ft"
                );
                if (!ac.IsOnGround && (agl <= AsdexSafetyLogicDetector.ArrivalAglCeilingFt) && (toC <= TaxiwayReachNm))
                {
                    sawTheThresholdTick = true;
                }

                foreach (AsdexSafetyAlert alert in engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts).Values)
                {
                    if ((alert.Kind == AsdexAlertKind.TaxiwayLanding) && alert.Callsigns.Contains(Lander))
                    {
                        raisedAt.Add($"t={t}: {string.Join(" / ", alert.MessageLines)}");
                    }
                }
            }

            Assert.True(
                sawTheThresholdTick,
                $"{Lander} never ticked airborne below 300 ft within reach of C; the replay no longer reproduces the report"
            );
            Assert.Empty(raisedAt);
        }
    }

    /// <summary>
    /// The detector alone, on SFO's seeded runways and its committed layout: an arrival 14 ft before the 28R end on the
    /// extended centreline, 47 ft above the field and tracking 28R, is landing on 28R, not on the C that crosses its end.
    /// </summary>
    [Fact]
    public void ArrivalAlignedWith28R_JustBeforeItsEnd_IsNotATaxiwayLandingOnC()
    {
        (AsdexSafetyLogicRunways runways, IReadOnlyList<AsdexTaxiwaySegment> taxiways, RunwayInfo r28R, double fieldElevationFt) = Sfo28R();
        AircraftState lander = Arrival(On(r28R, alongFt: -14, rightFt: 0), r28R.TrueHeading.Degrees, fieldElevationFt + 47);

        Assert.DoesNotContain(runways.Footprints, footprint => GeoMath.PointInRing(lander.Position, footprint));
        Assert.True(
            NearestTaxiwayNm(taxiways, lander.Position, "C") <= TaxiwayReachNm,
            "the point is out of C's reach; the layout no longer has C across the 28R end"
        );

        Assert.DoesNotContain(Detect(runways, taxiways, lander, fieldElevationFt), alert => alert.Kind == AsdexAlertKind.TaxiwayLanding);
    }

    /// <summary>
    /// The guard on the fix: a lander lined up on C's parallel section, about 500 ft north of 28R and tracking along it (the
    /// ACA759 geometry), is landing on the taxiway and still alerts.
    /// </summary>
    [Fact]
    public void ArrivalLinedUpOnCParallelTo28R_StillAlertsTaxiwayLanding()
    {
        (AsdexSafetyLogicRunways runways, IReadOnlyList<AsdexTaxiwaySegment> taxiways, RunwayInfo r28R, double fieldElevationFt) = Sfo28R();
        AsdexTaxiwaySegment parallel = taxiways.First(segment =>
            (segment.Name == "C")
            && (AxisOffsetDeg(GeoMath.BearingTo(segment.Start, segment.End), r28R.TrueHeading.Degrees) < 3)
            && (GeoMath.DistanceNm(segment.Start, segment.End) * GeoMath.FeetPerNm > 150)
            && !runways.Footprints.Any(footprint => GeoMath.PointInRing(Midpoint(segment), footprint))
        );
        AircraftState lander = Arrival(Midpoint(parallel), r28R.TrueHeading.Degrees, fieldElevationFt + 60);

        AsdexSafetyAlert alert = Assert.Single(Detect(runways, taxiways, lander, fieldElevationFt), a => a.Kind == AsdexAlertKind.TaxiwayLanding);
        Assert.Equal(["C", Lander, "TAXIWAY LANDING"], alert.MessageLines);
    }

    private static IReadOnlyList<AsdexSafetyAlert> Detect(
        AsdexSafetyLogicRunways runways,
        IReadOnlyList<AsdexTaxiwaySegment> taxiways,
        AircraftState lander,
        double fieldElevationFt
    ) =>
        AsdexSafetyLogicDetector
            .Detect(runways, taxiways, [lander], fieldElevationFt, new AsdexDetectionInputs(false, AsdexDetection.NoOppDirPairs))
            .Alerts;

    /// <summary>
    /// SFO's seeded safety-logic runways, the committed layout's taxiway segments as the engine builds them, 28R and the
    /// field elevation.
    /// </summary>
    private static (AsdexSafetyLogicRunways Runways, IReadOnlyList<AsdexTaxiwaySegment> Taxiways, RunwayInfo R28R, double FieldElevationFt) Sfo28R()
    {
        TestVnasData.EnsureInitialized();
        IReadOnlyList<AsdexHoldBarRunway> configured = AsdexHoldBarBuilderTests.SfoRunways();
        var runways = new AsdexSafetyLogicRunways(
            [.. configured.Select(runway => new AsdexRunwaySurface(runway, new AsdexRunwayAxis(runway.Runway), false))],
            [.. configured.Select(runway => runway.Area)]
        );
        RunwayInfo r28R = AsdexHoldBarBuilderTests.RunwayWithEnd(configured, "28R").Runway.ForApproach("28R");
        double fieldElevationFt = NavigationDatabase.Instance.GetAirportElevation(Sfo) ?? throw new InvalidOperationException("SFO has no elevation");
        return (runways, TaxiwaySegments(AsdexHoldBarBuilderTests.SfoLayout()), r28R, fieldElevationFt);
    }

    /// <summary>The layout's taxiway segments as <c>SimulationEngine.BuildAsdexTaxiwaySegments</c> builds them: first node to last.</summary>
    private static List<AsdexTaxiwaySegment> TaxiwaySegments(AirportGroundLayout layout) =>
        [
            .. layout
                .Edges.Where(edge => !edge.IsRunwayCenterline && !edge.IsRunwayCrossingLink && !edge.IsRamp && (edge.Nodes.Length >= 2))
                .Select(edge => new AsdexTaxiwaySegment(edge.TaxiwayName, edge.Nodes[0].Position, edge.Nodes[^1].Position)),
        ];

    private static double NearestTaxiwayNm(AirportGroundLayout layout, LatLon point, string name) =>
        NearestTaxiwayNm(TaxiwaySegments(layout), point, name);

    private static double NearestTaxiwayNm(IReadOnlyList<AsdexTaxiwaySegment> taxiways, LatLon point, string name) =>
        taxiways
            .Where(segment => segment.Name == name)
            .Min(segment => GeoMath.DistanceToSegmentFt(point.Lat, point.Lon, segment.Start.Lat, segment.Start.Lon, segment.End.Lat, segment.End.Lon))
        / GeoMath.FeetPerNm;

    private static AircraftState Arrival(LatLon position, double trackDeg, double altitudeFt) =>
        new()
        {
            Callsign = Lander,
            AircraftType = "B739",
            Position = position,
            TrueHeading = new TrueHeading(trackDeg),
            TrueTrack = new TrueHeading(trackDeg),
            IsOnGround = false,
            Altitude = altitudeFt,
            IndicatedAirspeed = 140,
        };

    /// <summary>
    /// The point <paramref name="alongFt"/> past the 28R threshold (negative before it), <paramref name="rightFt"/> right of
    /// the centreline.
    /// </summary>
    private static LatLon On(RunwayInfo runway, double alongFt, double rightFt)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        LatLon centre =
            alongFt >= 0
                ? GeoMath.ProjectPoint(threshold, runway.TrueHeading, alongFt / GeoMath.FeetPerNm)
                : GeoMath.ProjectPoint(threshold, new TrueHeading(runway.TrueHeading.Degrees + 180), -alongFt / GeoMath.FeetPerNm);
        return rightFt == 0 ? centre : GeoMath.ProjectPoint(centre, new TrueHeading(runway.TrueHeading.Degrees + 90), rightFt / GeoMath.FeetPerNm);
    }

    private static LatLon Midpoint(AsdexTaxiwaySegment segment) =>
        new((segment.Start.Lat + segment.End.Lat) / 2, (segment.Start.Lon + segment.End.Lon) / 2);

    /// <summary>The angle between two bearings taken as undirected lines, 0 to 90 degrees.</summary>
    private static double AxisOffsetDeg(double a, double b)
    {
        double d = GeoMath.AbsBearingDifference(a, b);
        return Math.Min(d, 180 - d);
    }
}
