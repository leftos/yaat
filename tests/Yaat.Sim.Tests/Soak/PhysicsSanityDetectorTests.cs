using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// <see cref="PhysicsSanityDetector"/>: per aircraft non-finite state, altitude and speed bounds, and instant teleport
/// findings, with commanded WARP repositions, shadows, first sight and respawns skipped.
/// </summary>
public class PhysicsSanityDetectorTests
{
    private const double OriginLat = 37.70;
    private const double OriginLon = -122.20;
    private const double CruiseAltitude = 8000;
    private const double CruiseIas = 250;

    public PhysicsSanityDetectorTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static SoakTickContext Context(double elapsed, IReadOnlyList<AircraftState> snapshot) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = snapshot,
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
        };

    private static AircraftState Aircraft(double altitude = CruiseAltitude, double ias = CruiseIas, bool onGround = false) =>
        new()
        {
            Callsign = "AAL1",
            AircraftType = "B738",
            Position = new LatLon(OriginLat, OriginLon),
            TrueHeading = new TrueHeading(90),
            TrueTrack = new TrueHeading(90),
            Altitude = altitude,
            IndicatedAirspeed = ias,
            IsOnGround = onGround,
        };

    private static IReadOnlyList<SoakFinding> Run(
        IReadOnlyList<AircraftState> snapshot,
        int until,
        Action<int>? beforeTick = null,
        double? finishAt = null
    )
    {
        var aggregator = new FindingAggregator();
        var detector = new PhysicsSanityDetector(aggregator);
        for (int t = 1; t <= until; t++)
        {
            beforeTick?.Invoke(t);
            detector.Observe(Context(t, snapshot));
        }

        double closeAt = finishAt ?? until + 1;
        detector.Finish(Context(closeAt, snapshot));
        return aggregator.Finish(closeAt);
    }

    private static void AssertFinitePeak(SoakFinding finding)
    {
        Assert.True(finding.PeakValue is null || double.IsFinite(finding.PeakValue.Value), $"PeakValue {finding.PeakValue} must be finite or null");
        Assert.NotEmpty(finding.ToJsonLine());
    }

    [Fact]
    public void NanAltitude_OpensNonFinite_AndClosesWhenFinite()
    {
        AircraftState aircraft = Aircraft();
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            3,
            t =>
            {
                if (t == 1)
                {
                    aircraft.Altitude = double.NaN;
                }

                if (t == 2)
                {
                    aircraft.Altitude = CruiseAltitude;
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal(PhysicsSanityDetector.DetectorId, finding.DetectorId);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
        Assert.Equal("Critical", finding.Severity);
        Assert.Equal("nonfinite|AAL1", finding.SubjectKey);
        Assert.Equal(["AAL1"], finding.Aircraft);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Contains("altitude NaN", finding.Message, StringComparison.Ordinal);
        AssertFinitePeak(finding);
    }

    [Fact]
    public void Altitude75000_Opens_AndClosesWhenInBand()
    {
        AircraftState aircraft = Aircraft(altitude: 75000, ias: 150);
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.Altitude = CruiseAltitude;
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("altitude|AAL1", finding.SubjectKey);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Equal(5000.0, finding.PeakValue);
        Assert.Equal("ft", finding.PeakUnit);
        Assert.Equal("altitude 75000 ft", finding.Message);
        AssertFinitePeak(finding);
    }

    [Fact]
    public void GroundSpeed750Kt_OpensSpeedCondition()
    {
        AircraftState aircraft = Aircraft(altitude: 0, ias: 750, onGround: true);
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.IndicatedAirspeed = 250;
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("speed|AAL1", finding.SubjectKey);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Equal(750.0, finding.PeakValue);
        Assert.Equal("kt", finding.PeakUnit);
        Assert.Equal("ground speed 750 kt", finding.Message);
        AssertFinitePeak(finding);
    }

    [Fact]
    public void FiveNmJumpInOneSecond_OpensOneInstantTeleportFinding()
    {
        AircraftState aircraft = Aircraft(altitude: 0, ias: 250, onGround: true);
        LatLon start = aircraft.Position;
        double displacement = 0;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.Position = GeoMath.ProjectPoint(start, new TrueHeading(90), 5.0);
                    displacement = GeoMath.DistanceNm(start, aircraft.Position);
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("teleport|AAL1", finding.SubjectKey);
        Assert.Equal(2, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Equal(0, finding.DurationSeconds);
        Assert.Equal(displacement, finding.PeakValue);
        Assert.Equal("NM", finding.PeakUnit);
        string expected = string.Create(CultureInfo.InvariantCulture, $"moved {displacement:F2} NM in 1 s at 250 kt");
        Assert.Equal(expected, finding.Message);
        AssertFinitePeak(finding);
    }

    [Fact]
    public void JumpAfterRepositionCountIncrease_MakesNoTeleportFinding()
    {
        AircraftState aircraft = Aircraft(altitude: 0, ias: 250, onGround: true);
        LatLon start = aircraft.Position;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.Position = GeoMath.ProjectPoint(start, new TrueHeading(90), 5.0);
                    aircraft.RepositionCount++;
                }
            }
        );

        Assert.Empty(findings);
    }

    [Fact]
    public void JumpThroughWarpCommand_MakesNoTeleportFinding()
    {
        AircraftState aircraft = Aircraft();
        LatLon target = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(90), 5.0);
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    var cmd = new WarpCommand("X", target.Lat, target.Lon, MagneticHeading: null, Altitude: 8000, Speed: 250);
                    FlightCommandHandler.ApplyWarp(cmd, aircraft);
                }
            }
        );

        Assert.Equal(1, aircraft.RepositionCount);
        Assert.Empty(findings);
    }

    [Fact]
    public void FirstSight_MakesNoTeleportFinding()
    {
        AircraftState aircraft = Aircraft();

        Assert.Empty(Run([aircraft], 1));
    }

    [Fact]
    public void RespawnedReferenceUnderSameCallsign_MakesNoTeleportFinding()
    {
        AircraftState first = Aircraft();
        AircraftState respawned = Aircraft();
        respawned.Position = GeoMath.ProjectPoint(first.Position, new TrueHeading(90), 5.0);
        var aggregator = new FindingAggregator();
        var detector = new PhysicsSanityDetector(aggregator);

        detector.Observe(Context(1, [first]));
        detector.Observe(Context(2, [respawned]));
        detector.Finish(Context(3, [respawned]));

        Assert.Empty(aggregator.Finish(3));
    }

    [Fact]
    public void ShadowAircraftJump_MakesNoTeleportFinding()
    {
        AircraftState aircraft = Aircraft();
        aircraft.LiveTraffic = new AircraftLiveTraffic();
        LatLon start = aircraft.Position;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.Position = GeoMath.ProjectPoint(start, new TrueHeading(90), 5.0);
                }
            }
        );

        Assert.True(aircraft.IsShadow);
        Assert.Empty(findings);
    }

    [Fact]
    public void AssumedShadowJump_MakesNoTeleportFinding()
    {
        AircraftState aircraft = Aircraft(altitude: 0, ias: 250, onGround: true);
        aircraft.LiveTraffic = new AircraftLiveTraffic();
        LatLon start = aircraft.Position;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            2,
            t =>
            {
                if (t == 2)
                {
                    aircraft.LiveTraffic = null;
                    aircraft.Position = GeoMath.ProjectPoint(start, new TrueHeading(90), 5.0);
                }
            }
        );

        Assert.False(aircraft.IsShadow);
        Assert.Empty(findings);
    }

    [Fact]
    public void VanishedAircraft_ClosesOpenSubjectAtTheSecondItLeaves()
    {
        AircraftState aircraft = Aircraft(altitude: 75000, ias: 150);
        var aggregator = new FindingAggregator();
        var detector = new PhysicsSanityDetector(aggregator);

        detector.Observe(Context(1, [aircraft]));
        detector.Observe(Context(2, [aircraft]));
        detector.Observe(Context(3, []));
        detector.Finish(Context(6, []));

        SoakFinding finding = Assert.Single(aggregator.Finish(6));
        Assert.Equal("altitude|AAL1", finding.SubjectKey);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(3, finding.SimTimeLast);
        Assert.Equal(2, finding.DurationSeconds);
    }

    [Fact]
    public void NonFinitePosition_SkipsTeleportCheck()
    {
        AircraftState aircraft = Aircraft();
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            3,
            t =>
            {
                if (t == 2)
                {
                    aircraft.Position = new LatLon(double.NaN, OriginLon);
                }

                if (t == 3)
                {
                    aircraft.Position = GeoMath.ProjectPoint(new LatLon(OriginLat, OriginLon), new TrueHeading(90), 5.0);
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("nonfinite|AAL1", finding.SubjectKey);
        AssertFinitePeak(finding);
    }

    [Fact]
    public void Finish_ClosesAnOpenSubjectAtTheFinishTime()
    {
        AircraftState aircraft = Aircraft(altitude: 75000, ias: 150);
        IReadOnlyList<SoakFinding> findings = Run([aircraft], 2, finishAt: 5);

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("altitude|AAL1", finding.SubjectKey);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(5, finding.SimTimeLast);
        Assert.Equal(4, finding.DurationSeconds);
        AssertFinitePeak(finding);
    }
}
