using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

public class ApproachScoreTests
{
    private static RunwayInfo MakeRunway(string designator = "28R", string airportId = "OAK", double heading = 280, double elevationFt = 9)
    {
        return TestRunwayFactory.Make(
            designator: designator,
            airportId: airportId,
            thresholdLat: 37.72,
            thresholdLon: -122.22,
            endLat: 37.73,
            endLon: -122.27,
            heading: heading,
            elevationFt: elevationFt
        );
    }

    private static AircraftState MakeEstablishedAircraft(
        double heading = 280,
        double altitude = 3000,
        double distFromThresholdNm = 8.0,
        double ias = 160,
        string type = "B738"
    )
    {
        RunwayInfo runway = MakeRunway();

        // Position the aircraft on the runway extended centerline at the specified distance
        TrueHeading reciprocal = runway.TrueHeading.ToReciprocal();
        (double lat, double lon) = GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, reciprocal, distFromThresholdNm);

        return new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = type,
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = ias,
            Position = new LatLon(lat, lon),
            FlightPlan = new AircraftFlightPlan { Destination = "OAK" },
        };
    }

    private static PhaseContext MakeContext(
        AircraftState aircraft,
        RunwayInfo? runway = null,
        double scenarioElapsedSeconds = 120.0,
        double delta = 1.0,
        AircraftCategory category = AircraftCategory.Jet
    )
    {
        runway ??= MakeRunway();
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = category,
            DeltaSeconds = delta,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = scenarioElapsedSeconds,
        };
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_HasCorrectIdentity()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.Single(aircraft.PendingApproachScores);
        ApproachScore score = aircraft.PendingApproachScores[0];

        Assert.Equal("UAL123", score.Callsign);
        Assert.Equal("B738", score.AircraftType);
        Assert.Equal("I28R", score.ApproachId);
        Assert.Equal("28R", score.RunwayId);
        Assert.Equal("OAK", score.AirportCode);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_CapturesInterceptMetrics()
    {
        AircraftState aircraft = MakeEstablishedAircraft(altitude: 3000, distFromThresholdNm: 8.0, ias: 160);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft, scenarioElapsedSeconds: 300.0);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];

        // Intercept distance should be approximately 8nm
        Assert.InRange(score.InterceptDistanceNm, 7.5, 8.5);

        // Intercept angle should be near 0 (heading matches runway)
        Assert.InRange(score.InterceptAngleDeg, 0, 5);

        // Speed at intercept uses IAS when available
        Assert.Equal(160, score.SpeedAtInterceptKts);

        // Establishment timestamp
        Assert.Equal(300.0, score.EstablishedAtSeconds);

        // Not yet landed
        Assert.Null(score.LandedAtSeconds);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_SetsActiveApproachScore()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.NotNull(aircraft.ActiveApproachScore);
        Assert.Same(aircraft.PendingApproachScores[0], aircraft.ActiveApproachScore);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_GsDeviationComputed()
    {
        RunwayInfo runway = MakeRunway(elevationFt: 9);
        double distNm = 8.0;
        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(distNm, 9, AircraftCategory.Jet);

        // Aircraft above glideslope by 500 ft
        AircraftState aircraft = MakeEstablishedAircraft(altitude: gsAltitude + 500, distFromThresholdNm: distNm);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft, runway);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        // Should be approximately +500ft above glideslope
        Assert.InRange(score.GlideSlopeDeviationFt, 400, 600);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_BelowGlideslope_NegativeDeviation()
    {
        RunwayInfo runway = MakeRunway(elevationFt: 9);
        double distNm = 8.0;
        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(distNm, 9, AircraftCategory.Jet);

        // Aircraft below glideslope by 300 ft
        AircraftState aircraft = MakeEstablishedAircraft(altitude: gsAltitude - 300, distFromThresholdNm: distNm);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft, runway);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.InRange(score.GlideSlopeDeviationFt, -400, -200);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_ForcedFlag()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                Force = true,
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.True(score.WasForced);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_PatternTrafficFlagged()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            TrafficDirection = PatternDirection.Left,
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.True(score.IsPatternTraffic);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_NonPatternTraffic_FlagFalse()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.False(score.IsPatternTraffic);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_Tbl591_CloseToGate_MaxAngle20()
    {
        // Aircraft close to gate (< 2nm above minimum intercept distance)
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 6.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        // At 6nm, default minIntercept=7nm, approachGate=5nm, distToGate=1nm < 2nm → 20°
        Assert.Equal(20, score.MaxAllowedAngleDeg);
    }

    /// <summary>
    /// TBL 5-9-1's "2 miles or more" row reads "30 degrees (45 degrees for helicopters)", so a
    /// helicopter that captured at a 40° cut is legal where a jet at the same cut is not.
    /// </summary>
    [Fact]
    public void ScoreCreatedAtEstablishment_Tbl591_Helicopter_FarFromGate_MaxAngle45()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 8.0, type: "EC45");
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                InterceptCaptureDistanceNm = 8.0,
                InterceptCaptureAngleDeg = 40.0,
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft, category: AircraftCategory.Helicopter);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal(45, score.MaxAllowedAngleDeg);
        Assert.True(score.IsInterceptAngleLegal);
    }

    /// <summary>
    /// Regression guard for the jet side of the same geometry: 40° is still illegal at 30°.
    /// </summary>
    [Fact]
    public void ScoreCreatedAtEstablishment_Tbl591_Jet_FarFromGate_MaxAngle30()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 8.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                InterceptCaptureDistanceNm = 8.0,
                InterceptCaptureAngleDeg = 40.0,
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal(30, score.MaxAllowedAngleDeg);
        Assert.False(score.IsInterceptAngleLegal);
    }

    /// <summary>
    /// The 45° allowance is scoped to the "2 miles or more" row — inside 2 miles of the gate the
    /// limit is 20° for every category, helicopters included.
    /// </summary>
    [Fact]
    public void ScoreCreatedAtEstablishment_Tbl591_Helicopter_CloseToGate_MaxAngle20()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 6.0, type: "EC45");
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft, category: AircraftCategory.Helicopter);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal(20, score.MaxAllowedAngleDeg);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_LegalAngle()
    {
        // Aircraft heading matches runway — angle near 0, always legal
        AircraftState aircraft = MakeEstablishedAircraft(heading: 280);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.True(score.IsInterceptAngleLegal);
    }

    [Fact]
    public void ScoreCreatedAtEstablishment_DistanceLegality()
    {
        // 8nm from threshold is well above minimum intercept distance for most airports
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 8.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.True(score.IsInterceptDistanceLegal);
        Assert.True(score.MinInterceptDistanceNm > 0);
    }

    [Fact]
    public void SkipInterceptCheck_NoScoreCreated()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase { SkipInterceptCheck = true };
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.Empty(aircraft.PendingApproachScores);
        Assert.Null(aircraft.ActiveApproachScore);
    }

    [Fact]
    public void LandingTimestamp_StampedByPhaseRunner()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList();

        // Simulate an active approach score (as if FinalApproachPhase set it)
        var score = new ApproachScore
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            ApproachId = "I28R",
            RunwayId = "28R",
            AirportCode = "OAK",
            EstablishedAtSeconds = 100.0,
        };
        aircraft.ActiveApproachScore = score;

        // Set up a landing phase that completes immediately
        aircraft.Altitude = 9; // At field elevation // Below taxi speed threshold
        aircraft.IndicatedAirspeed = 15;

        RunwayInfo runway = MakeRunway();
        // Put aircraft on the runway threshold
        aircraft.Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        aircraft.TrueHeading = runway.TrueHeading;

        var landingPhase = new LandingPhase();
        aircraft.Phases.Phases.Add(landingPhase);
        aircraft.Phases.AssignedRunway = runway;

        PhaseContext ctx = MakeContext(aircraft, runway, scenarioElapsedSeconds: 250.0);

        // Start the phase
        landingPhase.Status = PhaseStatus.Active;
        landingPhase.OnStart(ctx);

        // Tick until landing phase completes (should be immediate at 15kts)
        for (int i = 0; i < 100; i++)
        {
            bool done = landingPhase.OnTick(ctx);
            if (done)
            {
                // Simulate what PhaseRunner does at landing
                PhaseRunner.Tick(aircraft, ctx);
                break;
            }
        }

        // The score should have been stamped with landing time
        Assert.Equal(250.0, score.LandedAtSeconds);
        Assert.Null(aircraft.ActiveApproachScore);
    }

    [Fact]
    public void LandingTimestamp_NotStamped_WhenNoActiveScore()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList();
        // No ActiveApproachScore set

        RunwayInfo runway = MakeRunway();
        aircraft.Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.Altitude = 9;
        aircraft.IndicatedAirspeed = 15;

        var landingPhase = new LandingPhase();
        aircraft.Phases.Phases.Add(landingPhase);
        aircraft.Phases.AssignedRunway = runway;

        PhaseContext ctx = MakeContext(aircraft, runway, scenarioElapsedSeconds: 250.0);

        landingPhase.Status = PhaseStatus.Active;
        landingPhase.OnStart(ctx);

        // Tick until done
        for (int i = 0; i < 100; i++)
        {
            if (landingPhase.OnTick(ctx))
            {
                PhaseRunner.Tick(aircraft, ctx);
                break;
            }
        }

        // No score to stamp — no crash
        Assert.Empty(aircraft.PendingApproachScores);
    }

    [Fact]
    public void DrainAllApproachScores_ClearsAndReturns()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());

        var ac1 = new AircraftState
        {
            Callsign = "AAL100",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(280),
            Altitude = 3000,
            Position = new LatLon(37.75, -122.35),
        };
        var ac2 = new AircraftState
        {
            Callsign = "UAL200",
            AircraftType = "A320",
            TrueHeading = new TrueHeading(280),
            Altitude = 3000,
            Position = new LatLon(37.76, -122.36),
        };

        var score1 = new ApproachScore
        {
            Callsign = "AAL100",
            AircraftType = "B738",
            ApproachId = "I28R",
            RunwayId = "28R",
            AirportCode = "OAK",
        };
        var score2 = new ApproachScore
        {
            Callsign = "UAL200",
            AircraftType = "A320",
            ApproachId = "I28R",
            RunwayId = "28R",
            AirportCode = "OAK",
        };

        ac1.PendingApproachScores.Add(score1);
        ac2.PendingApproachScores.Add(score2);

        world.AddAircraft(ac1);
        world.AddAircraft(ac2);

        List<ApproachScore> drained = world.DrainAllApproachScores();

        Assert.Equal(2, drained.Count);
        Assert.Empty(ac1.PendingApproachScores);
        Assert.Empty(ac2.PendingApproachScores);
    }

    [Fact]
    public void DrainAllApproachScores_EmptyWhenNoPendingScores()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());

        var ac = new AircraftState
        {
            Callsign = "AAL100",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(280),
            Altitude = 3000,
            Position = new LatLon(37.75, -122.35),
        };

        world.AddAircraft(ac);

        List<ApproachScore> drained = world.DrainAllApproachScores();
        Assert.Empty(drained);
    }

    [Fact]
    public void ScoreEstablishmentPosition_CapturedCorrectly()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 8.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal(aircraft.Position.Lat, score.EstablishedLat);
        Assert.Equal(aircraft.Position.Lon, score.EstablishedLon);
    }

    [Fact]
    public void NoApproachClearance_ScoreStillCreated_WithEmptyApproachId()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.Phases = new PhaseList();
        // No ActiveApproach set

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal("", score.ApproachId);
        Assert.Equal("OAK", score.AirportCode); // Falls back to runway airport
    }

    /// <summary>
    /// A final flown with no approach clearance — an <c>EF</c> straight-in, which an IFR arrival on a
    /// visual can now be given directly (issue #317) — is not a vector to a final approach course, so
    /// 7110.65 §5-9-1/TBL 5-9-1 do not apply. The score is still recorded, but its legality verdicts
    /// must come back clean rather than failing the controller for a maneuver §7-4-3 authorizes.
    /// The aircraft is deliberately placed inside the minimum intercept distance and at a cut angle
    /// that would fail TBL 5-9-1 had it been vectored to an instrument final.
    /// </summary>
    [Fact]
    public void NoApproachClearance_NotGradedAgainstInstrumentInterceptRules()
    {
        AircraftState aircraft = MakeEstablishedAircraft(heading: 292, distFromThresholdNm: 2.0);
        aircraft.Phases = new PhaseList();
        // No ActiveApproach set — an EF straight-in tears the clearance down.

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.True(score.InterceptDistanceNm < score.MinInterceptDistanceNm, "Fixture invariant: inside the minimum intercept distance.");
        Assert.True(score.IsInterceptDistanceLegal, "A final with no approach clearance is not subject to the §5-9-1 distance rule.");
        Assert.True(score.IsInterceptAngleLegal, "A final with no approach clearance is not subject to the TBL 5-9-1 angle limits.");
    }

    [Fact]
    public void VfrAircraft_NoScoreCreated()
    {
        AircraftState aircraft = MakeEstablishedAircraft();
        aircraft.FlightPlan.FlightRules = "VFR";
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "VIS28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.Empty(aircraft.PendingApproachScores);
        Assert.Null(aircraft.ActiveApproachScore);
    }

    [Fact]
    public void VisualApproach_InterceptAlwaysLegal()
    {
        // Place aircraft close to threshold (inside minimum intercept distance)
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 2.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "VIS28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        // Score should be created (IFR aircraft on visual approach)
        Assert.Single(aircraft.PendingApproachScores);
        ApproachScore score = aircraft.PendingApproachScores[0];

        // Intercept should be marked legal even though distance is below minimum
        Assert.True(score.IsInterceptDistanceLegal);
        Assert.True(score.IsInterceptAngleLegal);

        // No illegal intercept warning
        Assert.Empty(aircraft.PendingWarnings);
    }

    [Fact]
    public void InterceptDistance_UsesCaptureDistance()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 4.2);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                InterceptCaptureDistanceNm = 5.7,
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        Assert.Equal(5.7, score.InterceptDistanceNm, precision: 1);
    }

    [Fact]
    public void InterceptDistance_FallsBackWhenNoCapture()
    {
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 4.2);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                // No InterceptCaptureDistanceNm set
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        // Should use establishment distance (~4.2nm)
        Assert.InRange(score.InterceptDistanceNm, 3.8, 4.6);
    }

    [Fact]
    public void InterceptDistanceLegal_UsesCaptureDistance()
    {
        // Capture at 6nm (legal), establish at 4nm (would be illegal with default 7nm min)
        AircraftState aircraft = MakeEstablishedAircraft(distFromThresholdNm: 4.0);
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                InterceptCaptureDistanceNm = 8.0,
            },
        };

        var phase = new FinalApproachPhase();
        PhaseContext ctx = MakeContext(aircraft);

        phase.OnStart(ctx);
        phase.OnTick(ctx);

        ApproachScore score = aircraft.PendingApproachScores[0];
        // Capture at 8nm is well above 7nm min → legal
        Assert.True(score.IsInterceptDistanceLegal, "Intercept should be legal using capture distance of 8nm");
    }

    [Fact]
    public void GlideSlopeGeometry_AltitudeAtDistance_CorrectValues()
    {
        // Standard 3° glideslope: ~318 ft/nm
        double alt = GlideSlopeGeometry.AltitudeAtDistance(10.0, 0, 0, GlideSlopeGeometry.StandardAngleDeg);

        // At 10nm from threshold at sea level, should be ~3180ft
        Assert.InRange(alt, 3100, 3300);
    }

    [Fact]
    public void GlideSlopeGeometry_AltitudeAtDistance_WithElevation()
    {
        double alt = GlideSlopeGeometry.AltitudeAtDistance(5.0, 1000, 0, GlideSlopeGeometry.StandardAngleDeg);

        // At 5nm, ~1590ft above threshold + 1000ft elevation = ~2590ft
        Assert.InRange(alt, 2500, 2700);
    }

    [Fact]
    public void GlideSlopeGeometry_AltitudeAtDistance_ZeroDistance()
    {
        // At the threshold the path is the crossing height above it, not on it.
        double alt = GlideSlopeGeometry.AltitudeAtDistance(0, 500, 30, GlideSlopeGeometry.StandardAngleDeg);
        Assert.Equal(530, alt);
    }
}
