using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Who writes <see cref="AircraftState.LastRunwayUse"/>, when, and what clears it.</summary>
public class LastRunwayUseTests
{
    private const double Now = 500;

    /// <summary>Where on the runway the aircraft under test stands, feet from the pavement end in use.</summary>
    private const double RollStartFt = 300;

    /// <summary>Short enough that a jet at rotation speed moves less than 50 ft in one.</summary>
    private const double EngineSubTick = 0.1;

    private static readonly LastRunwayUse Earlier = new("OAK", "10L", 1, 30, 2500);

    private readonly RunwayInfo _runway;

    public LastRunwayUseTests()
    {
        TestVnasData.EnsureInitialized();
        _runway = NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("no runway OAK 28R");
    }

    [Fact]
    public void Takeoff_WritesItsRollThenItsLiftoff_AndASecondOneReplacesIt()
    {
        AircraftState aircraft = OnRunway("B738");
        aircraft.LastRunwayUse = Earlier;
        Start(aircraft, new TakeoffPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        AssertRolled(Use(Now, null), aircraft);

        double airborneAt = TickUntilAirborne(aircraft);

        AssertRolled(Use(Now, airborneAt), aircraft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TouchAndGoAndStopAndGo_HaveNoTimeUntilTheirLiftoff(bool stop)
    {
        AircraftState aircraft = OnRunway("C172");
        aircraft.IndicatedAirspeed = 55;
        aircraft.LastRunwayUse = Earlier;
        Start(aircraft, stop ? new StopAndGoPhase() : new TouchAndGoPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        AssertAlong(Use(null, null), aircraft, touchedDownFt: RollStartFt, airborneFt: null);

        if (stop)
        {
            aircraft.IndicatedAirspeed = 0;
        }

        aircraft.Position = Along(2000);
        double airborneAt = TickUntilAirborne(aircraft);
        AssertAlong(Use(null, airborneAt), aircraft, touchedDownFt: RollStartFt, airborneFt: 2000);
    }

    [Fact]
    public void TakeoffRunByTheEngine_RecordsWhereItLiftedOff()
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("SFO", "1L") ?? throw new InvalidOperationException("no runway SFO 1L");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        AircraftState aircraft = RollingOn(runway);
        engine.World.AddAircraft(aircraft);

        double liftedOffAt = TickEngineUntilAirborne(engine, aircraft);

        Assert.InRange(aircraft.LastRunwayUse?.AirborneAlongFt ?? double.NaN, liftedOffAt - 50, liftedOffAt + 50);
        Assert.InRange(liftedOffAt, 2000, runway.PavementLengthFt);
    }

    [Fact]
    public void RestoredInMidRoll_RecordsTheSameLiftoffAsTheRunWithoutARestore()
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("SFO", "1L") ?? throw new InvalidOperationException("no runway SFO 1L");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        AircraftState aircraft = RollingOn(runway);
        engine.World.AddAircraft(aircraft);
        for (int i = 0; i < 100; i++)
        {
            engine.TickPhysics(EngineSubTick);
        }

        Assert.True(aircraft.IsOnGround);
        var other = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        AircraftState restored = RoundTrip(aircraft);
        other.World.AddAircraft(restored);

        TickEngineUntilAirborne(engine, aircraft);
        TickEngineUntilAirborne(other, restored);

        Assert.NotNull(aircraft.LastRunwayUse?.AirborneAlongFt);
        Assert.Equal(aircraft.LastRunwayUse.AirborneAlongFt, restored.LastRunwayUse?.AirborneAlongFt);
    }

    [Fact]
    public void Snapshot_KeepsWhereItTouchedDownAndLiftedOff()
    {
        AircraftState aircraft = OnRunway("B738");
        aircraft.LastRunwayUse = Use(null, 100) with { AirborneAlongFt = 4200, TouchedDownAlongFt = 1500 };
        Assert.Equal(aircraft.LastRunwayUse, RoundTrip(aircraft).LastRunwayUse);
    }

    [Fact]
    public void SnapshotWithoutTheLiftoffPlace_RestoresWithNone()
    {
        AircraftState aircraft = OnRunway("B738");
        aircraft.LastRunwayUse = Use(100, 140);
        string json = JsonSerializer.Serialize(aircraft.ToSnapshot());
        Assert.DoesNotContain("AirborneAlongFt", json, StringComparison.Ordinal);
        Assert.DoesNotContain("TouchedDownAlongFt", json, StringComparison.Ordinal);
        var restored = AircraftState.FromSnapshot(JsonSerializer.Deserialize<AircraftSnapshotDto>(json)!, null);
        Assert.Equal(Use(100, 140), restored.LastRunwayUse);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TouchAndGoAndStopAndGoEndedOnTheGround_LeaveNoUse(bool stop)
    {
        AircraftState aircraft = OnRunway("C172");
        aircraft.IndicatedAirspeed = 55;
        Start(aircraft, stop ? new StopAndGoPhase() : new TouchAndGoPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        Assert.NotNull(aircraft.LastRunwayUse);
        aircraft.Phases!.Clear(Context(aircraft, Now + 1));
        Assert.Null(aircraft.LastRunwayUse);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LowApproachAndGoAround_AreWrittenAsTheyCrossTheThreshold(bool goAround)
    {
        AircraftState aircraft = OnFinal(-3000);
        aircraft.LastRunwayUse = Earlier;
        Start(aircraft, goAround ? new GoAroundPhase() : new LowApproachPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        Assert.Equal(Earlier, aircraft.LastRunwayUse);
        int operations = aircraft.RunwayOperationCount;

        aircraft.Position = Along(100);
        PhaseRunner.Tick(aircraft, Context(aircraft, Now + 12));
        Assert.Equal(Use(null, Now + 12), aircraft.LastRunwayUse);
        PhaseRunner.Tick(aircraft, Context(aircraft, Now + 13));
        Assert.Equal(Use(null, Now + 12), aircraft.LastRunwayUse);
        Assert.Equal(operations + (goAround ? 0 : 1), aircraft.RunwayOperationCount);
    }

    [Fact]
    public void GoAroundPastTheThreshold_IsWrittenAsItStarts()
    {
        AircraftState aircraft = OnFinal(1500);
        Start(aircraft, new GoAroundPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        Assert.Equal(Use(null, Now), aircraft.LastRunwayUse);
    }

    /// <summary>Ended short of the threshold: still flying at it, it is timed for when it gets there; turned away, it is not.</summary>
    [Theory]
    [InlineData(25, true)]
    [InlineData(45, false)]
    public void GoAroundEndedBeforeTheThreshold_IsWrittenOnlyWhileFlyingAtIt(double turnedDeg, bool written)
    {
        AircraftState aircraft = OnFinal(-6000);
        Start(aircraft, new GoAroundPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        aircraft.TrueTrack = new TrueHeading(_runway.TrueHeading.Degrees + turnedDeg);

        // A command ends the phase with a context that has no clock.
        aircraft.Phases!.Clear(Context(aircraft, 0));

        if (!written)
        {
            Assert.Null(aircraft.LastRunwayUse);
            return;
        }

        double secondsAway = 6000 / GeoMath.FeetPerNm / aircraft.GroundSpeed * 3600;
        Assert.Equal((_runway.Designator, null), (aircraft.LastRunwayUse!.Designator, aircraft.LastRunwayUse.RollStartedAtSeconds));
        Assert.Equal(Now + secondsAway, aircraft.LastRunwayUse.AirborneAtSeconds!.Value, 0.5);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(-6000, true)]
    public void GoAroundRestoredFromASnapshot_WritesItsCrossingOnce(double alongFt, bool writesAfterwards)
    {
        AircraftState aircraft = OnFinal(alongFt);
        Start(aircraft, new GoAroundPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        AircraftState restored = RoundTrip(aircraft);
        restored.Position = Along(200);
        PhaseRunner.Tick(restored, Context(restored, Now + 20));
        Assert.Equal(Use(null, writesAfterwards ? Now + 20 : Now), restored.LastRunwayUse);
    }

    [Theory]
    [InlineData("B738")]
    [InlineData("H60")]
    public void FullStopTouchdown_ClearsIt(string type)
    {
        AircraftState aircraft = OnRunway(type);
        aircraft.IsOnGround = false;
        aircraft.IndicatedAirspeed = 60;
        aircraft.LastRunwayUse = Earlier;
        if (AircraftCategorization.Categorize(type) == AircraftCategory.Helicopter)
        {
            Start(aircraft, new HelicopterLandingPhase());
        }
        else
        {
            var landing = new LandingPhase();
            Start(aircraft, landing);
            landing.Status = PhaseStatus.Active;
            landing.OnStart(Context(aircraft, Now));
            landing.CurrentState = LandingPhase.State.Touchdown;
        }

        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        Assert.True(aircraft.IsOnGround);
        Assert.Null(aircraft.LastRunwayUse);
    }

    [Fact]
    public void RejectedTakeoff_ClearsItOnceStopped()
    {
        AircraftState aircraft = OnRunway("B763");
        aircraft.IndicatedAirspeed = 60;
        aircraft.LastRunwayUse = Use(Now - 15, null);
        Start(aircraft, new RejectedTakeoffPhase(15));
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        Assert.Equal(Use(Now - 15, null), aircraft.LastRunwayUse);
        for (int i = 1; (i < 300) && (aircraft.IndicatedAirspeed > 0); i++)
        {
            PhaseRunner.Tick(aircraft, Context(aircraft, Now + i));
        }

        Assert.Equal(0, aircraft.IndicatedAirspeed);
        Assert.Null(aircraft.LastRunwayUse);
    }

    /// <summary>A reject at a standstill has no braking phase to end.</summary>
    [Fact]
    public void RejectedTakeoffAtAStandstill_ClearsIt()
    {
        AircraftState aircraft = OnRunway("B763");
        Start(aircraft, new TakeoffPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now, deltaSeconds: 0.01));
        AssertRolled(Use(Now, null), aircraft);
        Assert.Null(RejectedTakeoff.Install(Context(aircraft, Now), 0));
        Assert.Null(aircraft.LastRunwayUse);
    }

    [Fact]
    public void HelicopterLiftoffOffARunway_WritesBothTimes()
    {
        AircraftState aircraft = OnRunway("H60");
        Start(aircraft, new HelicopterTakeoffPhase());
        PhaseRunner.Tick(aircraft, Context(aircraft, Now));
        AssertRolled(Use(Now, Now), aircraft);
    }

    [Fact]
    public void SurvivesASnapshotRoundTrip_AndIsOmittedWhenNull()
    {
        AircraftState aircraft = OnRunway("B738");
        Assert.DoesNotContain("LastRunwayUse", JsonSerializer.Serialize(aircraft.ToSnapshot()), StringComparison.Ordinal);
        Assert.Null(RoundTrip(aircraft).LastRunwayUse);
        foreach (LastRunwayUse use in new[] { Use(100, null), Use(100, 131.5), Use(null, 131.5), Use(null, null), Earlier })
        {
            aircraft.LastRunwayUse = use;
            Assert.Equal(use, RoundTrip(aircraft).LastRunwayUse);
        }
    }

    [Fact]
    public void AssumedRollingShadow_RollsFromTheAssume_AndARollbackTakesItAway()
    {
        var sample = new LiveTrafficSample(
            0,
            Along(1800).Lat,
            Along(1800).Lon,
            _runway.ElevationFt,
            80,
            _runway.TrueHeading.Degrees,
            0,
            LiveTrafficSource.Asdex,
            4521
        );
        var plan = new AircraftFlightPlan
        {
            HasFlightPlan = true,
            Departure = "KOAK",
            Destination = "KLAX",
        };
        AircraftState aircraft = LiveTrafficKinematics.CreateShadow("UAL123", "B738", sample, plan);
        Assert.Null(aircraft.LastRunwayUse);

        LiveTrafficAssumer.Assume(aircraft, TestDispatch.Context(new Random(1), scenarioElapsedSeconds: 1), out AssumeUndo? undo);
        Assert.IsType<TakeoffPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(Use(1, null), aircraft.LastRunwayUse);

        LiveTrafficAssumer.Rollback(aircraft, undo!.Value);
        Assert.Null(aircraft.LastRunwayUse);
    }

    [Fact]
    public void UnknownRollStart_IsLeftOutOfTheSnapshot()
    {
        AircraftState aircraft = OnRunway("B738");
        aircraft.LastRunwayUse = Use(100, null);
        Assert.DoesNotContain("RollStartedAlongFt", JsonSerializer.Serialize(aircraft.ToSnapshot()), StringComparison.Ordinal);
    }

    /// <summary>
    /// The aircraft's use is <paramref name="expected"/>, its roll begun where <see cref="OnRunway"/> puts it and, once airborne, lifted off
    /// there too.
    /// </summary>
    private static void AssertRolled(LastRunwayUse expected, AircraftState aircraft)
    {
        LastRunwayUse use = Assert.IsType<LastRunwayUse>(aircraft.LastRunwayUse);
        Assert.Equal(expected, use with { RollStartedAlongFt = null, AirborneAlongFt = null });
        Assert.InRange(use.RollStartedAlongFt ?? double.NaN, RollStartFt - 1, RollStartFt + 1);
        if (expected.AirborneAtSeconds is null)
        {
            Assert.Null(use.AirborneAlongFt);
        }
        else
        {
            Assert.InRange(use.AirborneAlongFt ?? double.NaN, RollStartFt - 1, RollStartFt + 1);
        }
    }

    /// <summary>The aircraft's use is <paramref name="expected"/>, touched down and lifted off where given, to a few feet.</summary>
    private static void AssertAlong(LastRunwayUse expected, AircraftState aircraft, double touchedDownFt, double? airborneFt)
    {
        LastRunwayUse use = Assert.IsType<LastRunwayUse>(aircraft.LastRunwayUse);
        Assert.Equal(expected, use with { TouchedDownAlongFt = null, AirborneAlongFt = null });
        Assert.InRange(use.TouchedDownAlongFt ?? double.NaN, touchedDownFt - 1, touchedDownFt + 1);
        Assert.Equal(airborneFt is null, use.AirborneAlongFt is null);
        Assert.Equal(airborneFt ?? 0, use.AirborneAlongFt ?? 0, 5.0);
    }

    /// <summary>A B738 lined up 300 ft down <paramref name="runway"/>, its takeoff begun.</summary>
    private static AircraftState RollingOn(RunwayInfo runway)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N1",
            AircraftType = "B738",
            AirportId = runway.AirportId,
            Position = GeoMath.ProjectPoint(
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                runway.TrueHeading,
                RollStartFt / GeoMath.FeetPerNm
            ),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Phases.Add(new TakeoffPhase());
        aircraft.Phases.Add(new HoldingInPositionPhase());
        return aircraft;
    }

    /// <summary>Ticks the engine until the aircraft lifts off, and returns how far down its runway it was then.</summary>
    private static double TickEngineUntilAirborne(SimulationEngine engine, AircraftState aircraft)
    {
        RunwayInfo runway = aircraft.Phases!.AssignedRunway!;
        for (int i = 0; i < 3000; i++)
        {
            engine.TickPhysics(EngineSubTick);
            if (!aircraft.IsOnGround)
            {
                return GeoMath.AlongTrackDistanceNm(
                        aircraft.Position,
                        new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                        runway.TrueHeading
                    ) * GeoMath.FeetPerNm;
            }
        }

        throw new InvalidOperationException("never airborne");
    }

    private LastRunwayUse Use(double? rollStart, double? airborne) => new(_runway.AirportId, _runway.Designator, rollStart, airborne, null);

    private LatLon Along(double feet) =>
        GeoMath.ProjectPoint(
            new LatLon(_runway.ThresholdLatitude, _runway.ThresholdLongitude),
            (feet >= 0) ? _runway.TrueHeading : _runway.TrueHeading.ToReciprocal(),
            Math.Abs(feet) / GeoMath.FeetPerNm
        );

    private AircraftState OnRunway(string type) =>
        new()
        {
            Callsign = "N1",
            AircraftType = type,
            AirportId = _runway.AirportId,
            Position = Along(RollStartFt),
            TrueHeading = _runway.TrueHeading,
            TrueTrack = _runway.TrueHeading,
            Altitude = _runway.ElevationFt,
            IsOnGround = true,
        };

    private AircraftState OnFinal(double alongFt)
    {
        AircraftState aircraft = OnRunway("B738");
        aircraft.IsOnGround = false;
        aircraft.Position = Along(alongFt);
        aircraft.Altitude = _runway.ElevationFt + 300;
        aircraft.IndicatedAirspeed = 140;
        return aircraft;
    }

    private void Start(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList { AssignedRunway = _runway };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Add(new HoldingInPositionPhase());
    }

    /// <summary>Ticks once a second from the second after <see cref="Now"/> until the aircraft lifts off, and returns when it did.</summary>
    private double TickUntilAirborne(AircraftState aircraft)
    {
        for (double at = Now + 1; at < Now + 300; at++)
        {
            PhaseRunner.Tick(aircraft, Context(aircraft, at));
            if (!aircraft.IsOnGround)
            {
                return at;
            }
        }

        throw new InvalidOperationException("never airborne");
    }

    private static AircraftState RoundTrip(AircraftState aircraft)
    {
        string json = JsonSerializer.Serialize(aircraft.ToSnapshot());
        return AircraftState.FromSnapshot(JsonSerializer.Deserialize<AircraftSnapshotDto>(json)!, null);
    }

    private PhaseContext Context(AircraftState aircraft, double now, double deltaSeconds = 1) =>
        new()
        {
            Aircraft = aircraft,
            ActiveRunways = ActiveRunways.Empty,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = deltaSeconds,
            Runway = _runway,
            FieldElevation = _runway.ElevationFt,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = now,
        };
}
