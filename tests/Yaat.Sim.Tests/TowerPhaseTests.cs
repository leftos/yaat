using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

public class TowerPhaseTests
{
    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static RunwayInfo DefaultRunway(double elevationFt = 100) =>
        TestRunwayFactory.Make(designator: "28", heading: 280, elevationFt: elevationFt);

    private static AircraftState MakeAircraft(
        double lat = 37.0,
        double lon = -122.0,
        double heading = 280,
        double altitude = 100,
        double ias = 0,
        bool onGround = true,
        string type = "B738"
    )
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = type,
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = ias,
            IsOnGround = onGround,
            FlightPlan = new AircraftFlightPlan { Departure = "TEST" },
            Phases = new PhaseList(),
        };
        return ac;
    }

    private static PhaseContext Ctx(
        AircraftState ac,
        RunwayInfo? rwy = null,
        double dt = 1.0,
        bool soloTrainingMode = false,
        string? studentPositionType = null
    )
    {
        rwy ??= DefaultRunway(ac.Altitude);
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = dt,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
            SoloTrainingMode = soloTrainingMode,
            StudentPositionType = studentPositionType,
        };
    }

    private static ApproachClearance PublishedApproachClearance(
        RunwayInfo rwy,
        int? mapAltitudeFt,
        string approachId = "I28",
        CifpApproachProcedure? procedure = null
    ) =>
        new()
        {
            TransitionName = null,
            ApproachId = approachId,
            AirportCode = "KTEST",
            RunwayId = rwy.Designator,
            FinalApproachCourse = rwy.TrueHeading,
            MapAltitudeFt = mapAltitudeFt,
            MapDistanceNm = 0.5,
            Procedure = procedure,
        };

    private static FinalApproachPhase AddApproachFinal(AircraftState ac, RunwayInfo rwy, ApproachClearance clearance)
    {
        var phase = new FinalApproachPhase();
        ac.Phases = new PhaseList { AssignedRunway = rwy, ActiveApproach = clearance };
        ac.Phases.Add(phase);
        return phase;
    }

    private static FinalApproachPhase AddPublishedApproachFinal(AircraftState ac, RunwayInfo rwy, int? mapAltitudeFt) =>
        AddApproachFinal(ac, rwy, PublishedApproachClearance(rwy, mapAltitudeFt));

    private static FinalApproachPhase AddVisualApproachFinal(AircraftState ac, RunwayInfo rwy) =>
        AddApproachFinal(ac, rwy, PublishedApproachClearance(rwy, mapAltitudeFt: null, approachId: "VIS28"));

    private static bool IsMinimumsWarning(PilotTransmission tx) => tx.Text.Contains("approaching minimums", StringComparison.OrdinalIgnoreCase);

    /// <summary>The pilot transmissions one FinalApproach tick queues, the spawn-on-final check-in already cleared.</summary>
    private static List<PilotTransmission> TransmissionsAfterOneTick(RunwayInfo rwy, ApproachClearance clearance, int altitudeFt)
    {
        AircraftState ac = MakeAircraft(altitude: altitudeFt, onGround: false, ias: 140);
        FinalApproachPhase phase = AddApproachFinal(ac, rwy, clearance);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();

        phase.OnTick(ctx);

        return [.. ac.PendingPilotTransmissions];
    }

    // -------------------------------------------------------------------------
    // LinedUpAndWaitingPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void LinedUpAndWaiting_OnStart_SetsSpeedZeroAndRunwayHeading()
    {
        AircraftState ac = MakeAircraft(heading: 100);
        RunwayInfo rwy = DefaultRunway();
        var phase = new LinedUpAndWaitingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        Assert.Equal(0, ac.Targets.TargetSpeed);
        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees);
        Assert.True(ac.IsOnGround);
    }

    [Fact]
    public void LinedUpAndWaiting_HoldsUntilClearedForTakeoff()
    {
        AircraftState ac = MakeAircraft();
        var phase = new LinedUpAndWaitingPhase();
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        // Not cleared yet — should not advance
        Assert.False(phase.OnTick(ctx));
        Assert.Equal(0, ac.Targets.TargetSpeed);

        // Satisfy clearance
        phase.SatisfyClearance(ClearanceType.ClearedForTakeoff);
        Assert.True(phase.OnTick(ctx));
    }

    [Fact]
    public void LinedUpAndWaiting_AcceptsCTO_RejectsOthers()
    {
        var phase = new LinedUpAndWaitingPhase();

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClearedForTakeoff));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.CancelTakeoffClearance));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.Delete));
        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.FlyHeading).IsRejected);
        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.Speed).IsRejected);
    }

    // -------------------------------------------------------------------------
    // GoAroundPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void GoAround_OnStart_SetsClimbAndRunwayHeading()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false);
        var phase = new GoAroundPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        Assert.False(ac.IsOnGround);
        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees);
        // Target altitude = field elevation + 2000ft AGL
        Assert.Equal(2100, ac.Targets.TargetAltitude);
        Assert.True(ac.Targets.DesiredVerticalRate > 0);
    }

    /// <summary>
    /// A go-around clears the speed ceiling AutoCancelSpeedAtFinal leaves at the 5nm gate,
    /// so the missed-approach climb accelerates to climb speed instead of being capped at
    /// the (slower) approach speed.
    /// </summary>
    [Fact]
    public void GoAround_OnStart_ClearsStaleApproachSpeedCeiling()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 600, onGround: false, ias: 130);
        ac.Targets.SpeedCeiling = 130; // left by the 5nm-final gate
        var phase = new GoAroundPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        Assert.Null(ac.Targets.SpeedCeiling);
        Assert.Null(ac.Targets.SpeedFloor);
        Assert.True(ac.Targets.TargetSpeed > 130, "Go-around climb speed must exceed the cleared approach ceiling");
    }

    /// <summary>
    /// A touch-and-go likewise drops the stale 5nm-final gate ceiling on start so the
    /// re-acceleration off the runway is not capped at the (slower) approach speed.
    /// (StopAndGoPhase and LowApproachPhase clear it the same way.)
    /// </summary>
    [Fact]
    public void TouchAndGo_OnStart_ClearsStaleApproachSpeedCeiling()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true, ias: 70);
        ac.Targets.SpeedFloor = 90;
        ac.Targets.SpeedCeiling = 90; // left by the 5nm-final gate before touchdown
        var phase = new TouchAndGoPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        Assert.Null(ac.Targets.SpeedCeiling);
        Assert.Null(ac.Targets.SpeedFloor);
    }

    [Fact]
    public void GoAround_CompletesAt2000AGL()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false);
        var phase = new GoAroundPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        // Below target — not done
        ac.Altitude = 1500;
        Assert.False(phase.OnTick(ctx));

        // At 2100 (2000 AGL) — done
        ac.Altitude = 2100;
        Assert.True(phase.OnTick(ctx));
    }

    [Fact]
    public void GoAround_WithAssignedHeading_TurnsAfter400AGL()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false);
        var phase = new GoAroundPhase { AssignedMagneticHeading = new MagneticHeading(360) };
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees); // runway heading initially

        // Below 400 AGL — still runway heading
        ac.Altitude = 400;
        phase.OnTick(ctx);
        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees);

        // Above 400 AGL — turns to assigned heading
        ac.Altitude = 550;
        phase.OnTick(ctx);
        Assert.True(ac.Targets.TargetTrueHeading?.IsCloseTo(new TrueHeading(360), 0.1));
    }

    [Fact]
    public void GoAround_WithTargetAltitude_CompletesAtThatAltitude()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false);
        var phase = new GoAroundPhase { TargetAltitude = 3000 };
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        Assert.Equal(3000, ac.Targets.TargetAltitude);

        ac.Altitude = 2100; // would be complete at 2000 AGL without override
        Assert.False(phase.OnTick(ctx));

        ac.Altitude = 3000;
        Assert.True(phase.OnTick(ctx));
    }

    [Fact]
    public void GoAround_HeadingNavCommands_ClearPhase()
    {
        var phase = new GoAroundPhase();

        // Heading/nav commands take the aircraft off the GA climb — clear the phase.
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.FlyHeading));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.DirectTo));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.Delete));

        // Altitude/speed adjustments are additive — controllers routinely amend
        // the missed-approach altitude after issuing GA.
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Speed));
    }

    // -------------------------------------------------------------------------
    // TouchAndGoPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void TouchAndGo_OnStart_OnGroundAndDecelerating()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        var phase = new TouchAndGoPhase();
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        Assert.True(ac.IsOnGround);
        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees);
        Assert.NotNull(ac.Targets.TargetSpeed);
    }

    [Fact]
    public void TouchAndGo_Rollout_ThenReaccelerate_ThenAirborne()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false, ias: 130);
        var phase = new TouchAndGoPhase();
        PhaseContext ctx = Ctx(ac, rwy, dt: 1.0);

        phase.OnStart(ctx);

        // Tick through rollout (Jet = 4s)
        for (int i = 0; i < 5; i++)
        {
            Assert.False(phase.OnTick(ctx));
        }

        // After rollout completes, it reaccelerates. Tick until GS builds.
        // Simulate many ticks — eventually should go airborne.
        bool wentAirborne = false;
        for (int i = 0; i < 200; i++)
        {
            if (phase.OnTick(ctx))
            {
                wentAirborne = true;
                break;
            }
            // Simulate altitude gain once airborne
            if (!ac.IsOnGround)
            {
                ac.Altitude += 20; // approximate climb per tick
            }
        }

        // Verify it eventually completed (went airborne and reached 400ft AGL)
        Assert.True(wentAirborne || !ac.IsOnGround, "Should have gone airborne during reacceleration");
    }

    [Fact]
    public void TouchAndGo_AcceptsGoAround_RejectsOthers()
    {
        var phase = new TouchAndGoPhase();

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.GoAround));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.Delete));
        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.FlyHeading).IsRejected);
    }

    // -------------------------------------------------------------------------
    // StopAndGoPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void StopAndGo_OnStart_DecelerateToZero()
    {
        AircraftState ac = MakeAircraft(onGround: false);
        var phase = new StopAndGoPhase();
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        Assert.True(ac.IsOnGround);
        Assert.Equal(0, ac.Targets.TargetSpeed);
    }

    [Fact]
    public void StopAndGo_FullStop_ThenPause_ThenReaccelerate()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true, ias: 2);
        var phase = new StopAndGoPhase();
        PhaseContext ctx = Ctx(ac, rwy, dt: 1.0);

        phase.OnStart(ctx);

        // GS < 3 → should detect full stop on next tick
        Assert.False(phase.OnTick(ctx));
        Assert.Equal(0.0, ac.GroundSpeed); // full stop detected

        // Tick through pause (Jet = 5s)
        for (int i = 0; i < 6; i++)
        {
            Assert.False(phase.OnTick(ctx));
        }

        // Now reaccelerating — tick until airborne
        bool wentAirborne = false;
        for (int i = 0; i < 200; i++)
        {
            if (phase.OnTick(ctx))
            {
                wentAirborne = true;
                break;
            }
            if (!ac.IsOnGround)
            {
                ac.Altitude += 20;
            }
        }

        Assert.True(wentAirborne || !ac.IsOnGround, "Should have gone airborne after stop-and-go");
    }

    [Fact]
    public void StopAndGo_AcceptsGoAround_RejectsOthers()
    {
        var phase = new StopAndGoPhase();

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.GoAround));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.Delete));
        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.Speed).IsRejected);
    }

    [Fact]
    public void StopAndGo_AcceptsGo()
    {
        var phase = new StopAndGoPhase();

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Go));
    }

    [Fact]
    public void StopAndGo_TriggerGo_BypassesPauseTimer()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true, ias: 2);
        var phase = new StopAndGoPhase();
        PhaseContext ctx = Ctx(ac, rwy, dt: 1.0);

        phase.OnStart(ctx);

        // GS < 3 → detect full stop on the next tick
        phase.OnTick(ctx);
        Assert.Equal(0.0, ac.GroundSpeed);

        // Trigger GO before the pause timer expires
        phase.TriggerGo();

        // First tick after TriggerGo: sets _reaccelerating = true and returns (pause block exits)
        phase.OnTick(ctx);
        // Second tick: enters the reacceleration block and increases IAS
        phase.OnTick(ctx);

        // IAS should be increasing and TargetSpeed cleared (managed manually in reacceleration)
        Assert.True(ac.IndicatedAirspeed > 0, "Expected IAS to increase once reacceleration begins after TriggerGo");
    }

    // -------------------------------------------------------------------------
    // LowApproachPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void LowApproach_OnStart_SetsRunwayHeadingAndApproachSpeed()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 500, onGround: false, ias: 140);
        var phase = new LowApproachPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        Assert.Equal(280, ac.Targets.TargetTrueHeading?.Degrees);
        Assert.NotNull(ac.Targets.TargetSpeed);
    }

    [Fact]
    public void LowApproach_HoldsLevelAtTheFloorThenClimbsAndCompletesAt1500AGL()
    {
        // Jet level-off floor: 150 ft AGL over a 100 ft runway = 250 ft MSL.
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 250, onGround: false, ias: 140);
        var phase = new LowApproachPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);

        // Inside the hold: level at the floor, not climbing.
        phase.ElapsedSeconds = 5;
        Assert.False(phase.OnTick(ctx));
        Assert.Equal(250, ac.Targets.TargetAltitude);
        Assert.Null(ac.Targets.DesiredVerticalRate);

        // Hold over: climbs out to 1500 ft AGL (1600 MSL).
        phase.ElapsedSeconds = 10;
        Assert.False(phase.OnTick(ctx));
        Assert.Equal(1600, ac.Targets.TargetAltitude);
        Assert.True(ac.Targets.DesiredVerticalRate > 0, $"climb rate {ac.Targets.DesiredVerticalRate}");

        ac.Altitude = 1500;
        Assert.False(phase.OnTick(ctx));

        ac.Altitude = 1600;
        Assert.True(phase.OnTick(ctx));
    }

    [Fact]
    public void LowApproach_BelowTheFloor_HoldsItsAltitudeUntilTheHoldEnds()
    {
        // Jet at 80 ft AGL, below its 150 ft AGL floor (250 MSL): it holds 180, never climbing up to the floor.
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 180, onGround: false, ias: 140);
        var phase = new LowApproachPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        phase.ElapsedSeconds = 5;

        Assert.False(phase.OnTick(ctx));
        Assert.Equal(180, ac.Targets.TargetAltitude);
    }

    [Fact]
    public void LowApproach_AboveTheFloor_SettlesToTheFloor()
    {
        // Jet at 400 MSL over a 100 ft runway: settles to the 250 MSL floor at 500 fpm.
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 400, onGround: false, ias: 140);
        var phase = new LowApproachPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        phase.ElapsedSeconds = 1;

        Assert.False(phase.OnTick(ctx));
        Assert.Equal(250, ac.Targets.TargetAltitude);
        Assert.Equal(-500, ac.Targets.DesiredVerticalRate);
    }

    [Fact]
    public void LowApproach_AnyCommand_ClearsPhase()
    {
        var phase = new LowApproachPhase();
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.FlyHeading));
    }

    // -------------------------------------------------------------------------
    // FinalApproachPhase minimums-aware no-clearance contingency
    // -------------------------------------------------------------------------

    [Fact]
    public void FinalApproach_PublishedMinimums_NoLandingClearance_WarnsAtMinimumsPlus1000()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        FinalApproachPhase phase = AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();

        phase.OnTick(ctx);

        PilotTransmission tx = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(PilotTransmissionKind.Proactive, tx.Kind);
        Assert.Contains("approaching minimums", tx.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no landing clearance", tx.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Same(phase, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void FinalApproach_PublishedMinimums_NoLandingClearanceWarning_RoundTripsSnapshot()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        FinalApproachPhase phase = AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();
        phase.OnTick(ctx);

        FinalApproachPhaseDto dto = Assert.IsType<FinalApproachPhaseDto>(phase.ToSnapshot());
        Assert.True(dto.NoClearanceWarningIssued);

        var restored = FinalApproachPhase.FromSnapshot(dto);
        FinalApproachPhaseDto restoredDto = Assert.IsType<FinalApproachPhaseDto>(restored.ToSnapshot());
        Assert.True(restoredDto.NoClearanceWarningIssued);
    }

    [Fact]
    public void FinalApproach_PublishedMinimums_LandingClearanceAfterWarning_PreventsGoAroundAtMinimums()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        FinalApproachPhase phase = AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();
        phase.OnTick(ctx);
        ac.PendingPilotTransmissions.Clear();

        ac.Phases.LandingClearance = ClearanceType.ClearedToLand;
        ac.Altitude = 595;
        phase.OnTick(ctx);

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Same(phase, ac.Phases.CurrentPhase);
    }

    [Fact]
    public void FinalApproach_PublishedMinimums_NoLandingClearance_GoesAroundAtMinimums()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 595, onGround: false, ias: 140);
        AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();
        FinalApproachPhase phase = Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase);

        phase.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
        Assert.Contains(ac.PendingPilotTransmissions, tx => tx.Text.Contains("going around", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ac.PendingPilotTransmissions, tx => tx.Text.Contains("no landing clearance at minimums", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FinalApproach_VisualApproach_KeepsCurrentNoClearanceFallback()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 301, onGround: false, ias: 140);
        FinalApproachPhase phase = AddVisualApproachFinal(ac, rwy);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        // The spawn-on-final check-in queues its own call; the uncleared reminder is what this pins.
        ac.PendingPilotTransmissions.Clear();

        phase.OnTick(ctx);

        Assert.Same(phase, ac.Phases.CurrentPhase);
        PilotTransmission reminder = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Contains("short final", reminder.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ac.PendingWarnings);

        ac.Altitude = 300;
        phase.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
    }

    [Fact]
    public void FinalApproach_InstrumentApproachNoPublishedMinimums_WarnsInsideThresholdPlus200Band()
    {
        RunwayInfo rwy = DefaultRunway(100);

        Assert.DoesNotContain(
            TransmissionsAfterOneTick(rwy, PublishedApproachClearance(rwy, mapAltitudeFt: null), altitudeFt: 1301),
            IsMinimumsWarning
        );
        Assert.Contains(TransmissionsAfterOneTick(rwy, PublishedApproachClearance(rwy, mapAltitudeFt: null), altitudeFt: 1300), IsMinimumsWarning);
    }

    [Fact]
    public void FinalApproach_InstrumentApproachNoPublishedMinimums_TooHighAtMapUsesThresholdPlus200()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(lat: 37.0, lon: -121.99, altitude: 900, onGround: false, ias: 140);
        AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: null);
        ac.Phases!.LandingClearance = ClearanceType.ClearedToLand;
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases.Start(ctx);
        FinalApproachPhase phase = Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase);

        phase.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
    }

    /// <summary>
    /// <see cref="ApproachClearance.Procedure"/> is re-resolved from nav data on a restore rather than snapshotted; this
    /// KTEST approach is in no database, so the restored clearance still carries none. The instrument minimums must not
    /// depend on it: an ILS with a runway-fix MAP (KSFO I28L extracts no minimums) keeps taking threshold + 200 ft after the
    /// round trip instead of falling back to the visual path.
    /// </summary>
    [Fact]
    public void FinalApproach_InstrumentApproachNoPublishedMinimums_MinimumsSurviveClearanceSnapshot()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = CifpParser
            .ParseApproaches(TestVnasData.GetCifpPath()!, "KSFO")
            .Single(p => p.ApproachId.Equals("I28L", StringComparison.Ordinal));
        RunwayInfo rwy = DefaultRunway(100);
        ApproachClearance live = PublishedApproachClearance(rwy, mapAltitudeFt: null, approachId: "I28L", procedure: procedure);
        var restored = ApproachClearance.FromSnapshot(live.ToSnapshot());
        Assert.Null(restored.Procedure);

        Assert.Contains(TransmissionsAfterOneTick(rwy, live, altitudeFt: 1300), IsMinimumsWarning);
        Assert.Contains(TransmissionsAfterOneTick(rwy, restored, altitudeFt: 1300), IsMinimumsWarning);
    }

    [Fact]
    public void FinalApproach_VisualApproachNoPublishedMinimums_KeepsVisualWarningPath()
    {
        RunwayInfo rwy = DefaultRunway(100);
        List<PilotTransmission> transmissions = TransmissionsAfterOneTick(
            rwy,
            PublishedApproachClearance(rwy, mapAltitudeFt: null, approachId: "VIS28"),
            altitudeFt: 1300
        );

        Assert.DoesNotContain(transmissions, IsMinimumsWarning);
        Assert.Contains(transmissions, tx => tx.Text.Contains("short final", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // NoLandingClearanceWarningActive — datablock flash state on AircraftState
    // -------------------------------------------------------------------------

    [Fact]
    public void FinalApproach_PublishedMinimums_NoLandingClearance_SetsWarningActive()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        FinalApproachPhase phase = AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);

        Assert.False(ac.NoLandingClearanceWarningActive);

        phase.OnTick(ctx);

        Assert.True(ac.NoLandingClearanceWarningActive);
    }

    [Fact]
    public void FinalApproach_VisualApproach_NoLandingClearance_SetsWarningActiveAt1Nm()
    {
        RunwayInfo rwy = DefaultRunway(100);
        // Position aircraft ~0.5 nm from threshold along the runway centerline (heading 280).
        // 0.5 nm at 60 nm/deg ≈ 0.0083° latitude.
        AircraftState ac = MakeAircraft(lat: 37.0, lon: -121.99, altitude: 400, onGround: false, ias: 110);
        FinalApproachPhase phase = AddVisualApproachFinal(ac, rwy);
        // Override the anchor lat/lon so the runway is at (37, -122) and the aircraft is east of it.
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);

        Assert.False(ac.NoLandingClearanceWarningActive);

        phase.OnTick(ctx);

        Assert.True(ac.NoLandingClearanceWarningActive);
    }

    [Fact]
    public void FinalApproach_VisualApproach_FlashActivatesAt2Nm_BeforePilotShortFinalCallout()
    {
        RunwayInfo rwy = DefaultRunway(100);
        // ~1.5 nm east of the threshold (37, -122): inside the 2 nm datablock-flash gate but
        // still outside the 1 nm pilot short-final callout gate.
        AircraftState ac = MakeAircraft(lat: 37.0, lon: -121.9687, altitude: 700, onGround: false, ias: 130);
        FinalApproachPhase phase = AddVisualApproachFinal(ac, rwy);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);
        ac.PendingPilotTransmissions.Clear();

        phase.OnTick(ctx);

        // RPO-facing flash is on at 2 nm ...
        Assert.True(ac.NoLandingClearanceWarningActive);
        FinalApproachPhaseDto dto = Assert.IsType<FinalApproachPhaseDto>(phase.ToSnapshot());
        Assert.True(dto.NoClearanceFlashIssued);
        // ... but the AI pilot's short-final reminder still waits for 1 nm (decoupled).
        Assert.False(dto.NoClearanceWarningIssued);
    }

    [Fact]
    public void FinalApproach_VisualApproach_NoFlashOutside2Nm()
    {
        RunwayInfo rwy = DefaultRunway(100);
        // ~2.5 nm east of the threshold (37, -122): outside the 2 nm datablock-flash gate.
        AircraftState ac = MakeAircraft(lat: 37.0, lon: -121.9478, altitude: 900, onGround: false, ias: 130);
        FinalApproachPhase phase = AddVisualApproachFinal(ac, rwy);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);

        phase.OnTick(ctx);

        Assert.False(ac.NoLandingClearanceWarningActive);
        FinalApproachPhaseDto dto = Assert.IsType<FinalApproachPhaseDto>(phase.ToSnapshot());
        Assert.False(dto.NoClearanceFlashIssued);
    }

    [Fact]
    public void FinalApproach_FlashIssued_RoundTripsSnapshot()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(lat: 37.0, lon: -121.9687, altitude: 700, onGround: false, ias: 130);
        FinalApproachPhase phase = AddVisualApproachFinal(ac, rwy);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);
        phase.OnTick(ctx);

        FinalApproachPhaseDto dto = Assert.IsType<FinalApproachPhaseDto>(phase.ToSnapshot());
        Assert.True(dto.NoClearanceFlashIssued);

        var restored = FinalApproachPhase.FromSnapshot(dto);
        FinalApproachPhaseDto restoredDto = Assert.IsType<FinalApproachPhaseDto>(restored.ToSnapshot());
        Assert.True(restoredDto.NoClearanceFlashIssued);
    }

    [Fact]
    public void FinalApproach_LandingClearanceAfterWarning_ClearsWarningActive()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        FinalApproachPhase phase = AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "APP");
        ac.Phases!.Start(ctx);
        phase.OnTick(ctx);
        Assert.True(ac.NoLandingClearanceWarningActive);

        ac.Phases!.LandingClearance = ClearanceType.ClearedToLand;
        ac.Altitude = 800;
        phase.OnTick(ctx);

        Assert.False(ac.NoLandingClearanceWarningActive);
    }

    [Fact]
    public void FinalApproach_GoAroundAtMinimums_ClearsWarningActive()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 595, onGround: false, ias: 140);
        AddPublishedApproachFinal(ac, rwy, mapAltitudeFt: 600);
        PhaseContext ctx = Ctx(ac, rwy, soloTrainingMode: true, studentPositionType: "TWR");
        ac.Phases!.Start(ctx);
        FinalApproachPhase phase = Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase);

        phase.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
        Assert.False(ac.NoLandingClearanceWarningActive);
    }

    [Fact]
    public void AircraftState_NoLandingClearanceWarningActive_RoundTripsSnapshot()
    {
        AircraftState ac = MakeAircraft(altitude: 1595, onGround: false, ias: 140);
        ac.NoLandingClearanceWarningActive = true;

        AircraftSnapshotDto dto = ac.ToSnapshot();
        Assert.True(dto.NoLandingClearanceWarningActive);

        var restored = AircraftState.FromSnapshot(dto, groundLayout: null);
        Assert.True(restored.NoLandingClearanceWarningActive);
    }

    // -------------------------------------------------------------------------
    // LandingPhase
    // -------------------------------------------------------------------------

    [Fact]
    public void Landing_TouchdownSetsOnGround()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 110, onGround: false, ias: 140);
        var phase = new LandingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        Assert.Equal(100.0, ac.Targets.TargetAltitude);

        // Still above field — no touchdown yet
        ac.Altitude = 105;
        phase.OnTick(ctx);
        Assert.False(ac.IsOnGround);

        // At or below field elevation → touchdown (AGL <= 0)
        ac.Altitude = 100;
        phase.OnTick(ctx);

        Assert.True(ac.IsOnGround);
        Assert.Equal(100, ac.Altitude); // clamped to field elevation
        Assert.Equal(0.0, ac.VerticalSpeed);
    }

    [Fact]
    public void Landing_Rollout_CompletesAt20Kts()
    {
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: false, ias: 140);
        var phase = new LandingPhase();
        PhaseContext ctx = Ctx(ac, rwy, dt: 1.0);

        phase.OnStart(ctx);

        // Force touchdown
        ac.Altitude = 99;
        FlightPhysics.Update(ac, ctx.DeltaSeconds);
        phase.OnTick(ctx);
        Assert.True(ac.IsOnGround);

        // Rollout: decelerate until at coast speed
        bool completed = false;
        for (int i = 0; i < 100; i++)
        {
            FlightPhysics.Update(ac, ctx.DeltaSeconds);
            if (phase.OnTick(ctx))
            {
                completed = true;
                break;
            }
        }

        Assert.True(completed, "Landing should complete after rollout");
        // Without a ground layout, completes at coast speed (40 kts for jets)
        Assert.True(ac.GroundSpeed <= 41.0);
    }

    [Fact]
    public void Landing_BeforeTouchdown_AcceptsGoAroundAndExits()
    {
        var phase = new LandingPhase();

        // Before touchdown (flare)
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.GoAround));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ExitLeft));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ExitRight));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ExitTaxiway));
        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.FlyHeading).IsRejected);
    }

    // -------------------------------------------------------------------------
    // VfrHoldPhase — hold at fix
    // -------------------------------------------------------------------------

    [Fact]
    public void VfrHold_AtFix_OnStart_NavigatesToFix()
    {
        AircraftState ac = MakeAircraft(altitude: 5000, onGround: false, ias: 200);
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = TurnDirection.Right,
        };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        Assert.Single(ac.Targets.NavigationRoute);
        Assert.Equal("EDDYY", ac.Targets.NavigationRoute[0].Name);
    }

    [Fact]
    public void VfrHold_AtFix_ArrivesAtFix_ClearsRouteAndOrbits()
    {
        AircraftState ac = MakeAircraft(lat: 37.5, lon: -122.5, altitude: 5000, onGround: false, ias: 200, heading: 90);
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = TurnDirection.Right,
        };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);
        phase.OnTick(ctx); // dist < 0.5nm → arrives

        Assert.Empty(ac.Targets.NavigationRoute);
        Assert.Equal(TurnDirection.Right, ac.Targets.PreferredTurnDirection);
        // Target should be 180° ahead of current heading
        Assert.Equal(270, ac.Targets.TargetTrueHeading?.Degrees);
    }

    [Fact]
    public void VfrHold_AtFix_OrbitTargetStaysAhead_AcrossTicks()
    {
        AircraftState ac = MakeAircraft(lat: 37.5, lon: -122.5, altitude: 5000, onGround: false, ias: 200, heading: 90);
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = TurnDirection.Left,
        };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);
        phase.OnTick(ctx); // arrive at fix

        // Now simulate heading changes while orbiting
        double[] headings = [90, 80, 45, 350, 270, 180, 100, 90];
        foreach (double hdg in headings)
        {
            ac.TrueHeading = new TrueHeading(hdg);
            phase.OnTick(ctx);

            Assert.Equal(TurnDirection.Left, ac.Targets.PreferredTurnDirection);
            double expected = (hdg + 360 - 180) % 360;
            Assert.Equal(expected, ac.Targets.TargetTrueHeading?.Degrees);
        }
    }

    [Fact]
    public void VfrHold_AtFix_NeverSelfCompletes()
    {
        AircraftState ac = MakeAircraft(lat: 37.5, lon: -122.5, altitude: 5000, onGround: false, ias: 200);
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = TurnDirection.Right,
        };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        for (int i = 0; i < 500; i++)
        {
            Assert.False(phase.OnTick(ctx));
        }
    }

    [Fact]
    public void VfrHold_AtFix_HelicopterHover_ZeroSpeed()
    {
        AircraftState ac = MakeAircraft(lat: 37.5, lon: -122.5, altitude: 5000, onGround: false, ias: 80);
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = null, // helicopter hover
        };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);
        phase.OnTick(ctx); // arrive

        Assert.Equal(0, ac.Targets.TargetSpeed);
        Assert.Null(ac.Targets.PreferredTurnDirection);
    }

    [Theory]
    [InlineData(CanonicalCommandType.ClimbMaintain)]
    [InlineData(CanonicalCommandType.DescendMaintain)]
    [InlineData(CanonicalCommandType.Speed)]
    [InlineData(CanonicalCommandType.Mach)]
    public void VfrHold_AtFix_AllowsAltitudeAndSpeedCommands(CanonicalCommandType cmd)
    {
        var phase = new VfrHoldPhase
        {
            FixName = "X",
            FixLat = 0,
            FixLon = 0,
            OrbitDirection = TurnDirection.Left,
        };
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    [InlineData(CanonicalCommandType.ClearedToLand)]
    public void VfrHold_AtFix_OtherCommands_ClearPhase(CanonicalCommandType cmd)
    {
        var phase = new VfrHoldPhase
        {
            FixName = "X",
            FixLat = 0,
            FixLon = 0,
            OrbitDirection = TurnDirection.Left,
        };
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(cmd));
    }

    [Fact]
    public void VfrHold_AtFix_Name_ReflectsState()
    {
        var phase = new VfrHoldPhase
        {
            FixName = "EDDYY",
            FixLat = 37.5,
            FixLon = -122.5,
            OrbitDirection = TurnDirection.Right,
        };

        Assert.Equal("ProceedToFix", phase.Name);

        // After arriving, name changes
        AircraftState ac = MakeAircraft(lat: 37.5, lon: -122.5, altitude: 5000, onGround: false, ias: 200);
        PhaseContext ctx = Ctx(ac);
        phase.OnStart(ctx);
        phase.OnTick(ctx); // arrive

        Assert.Equal("HoldingAtFix", phase.Name);
    }

    // -------------------------------------------------------------------------
    // VfrHoldPhase — hold present position
    // -------------------------------------------------------------------------

    [Fact]
    public void VfrHold_PresentPosition_Orbit_SetsPreferredTurn()
    {
        AircraftState ac = MakeAircraft(altitude: 5000, onGround: false, ias: 200, heading: 90);
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Left };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        Assert.Equal(TurnDirection.Left, ac.Targets.PreferredTurnDirection);
        Assert.Empty(ac.Targets.NavigationRoute);
        // Target should be ~180° from current heading in the turn direction (270 for left from 90)
        Assert.Equal(270, ac.Targets.TargetTrueHeading?.Degrees);
    }

    [Fact]
    public void VfrHold_PresentPosition_OrbitTargetStaysAhead_AcrossTicks()
    {
        AircraftState ac = MakeAircraft(altitude: 5000, onGround: false, ias: 200, heading: 90);
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Right };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        // Simulate heading changes across ticks — physics turns the aircraft
        double[] headings = [90, 95, 110, 150, 200, 270, 350, 30, 80, 90];
        foreach (double hdg in headings)
        {
            ac.TrueHeading = new TrueHeading(hdg);
            phase.OnTick(ctx);

            // PreferredTurnDirection must never be cleared
            Assert.Equal(TurnDirection.Right, ac.Targets.PreferredTurnDirection);
            // Target should always be 180° ahead in the turn direction
            double expected = (hdg + 180) % 360;
            Assert.Equal(expected, ac.Targets.TargetTrueHeading?.Degrees);
        }
    }

    [Fact]
    public void VfrHold_PresentPosition_CumulativeTurnTracking()
    {
        AircraftState ac = MakeAircraft(altitude: 5000, onGround: false, ias: 200, heading: 0);
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Right };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        // Simulate a full 360° of right turns in 10° increments
        for (int i = 1; i <= 36; i++)
        {
            ac.TrueHeading = new TrueHeading((i * 10) % 360);
            Assert.False(phase.OnTick(ctx));
        }

        // Phase should never self-complete regardless of how many orbits
        Assert.False(phase.OnTick(ctx));
    }

    [Fact]
    public void VfrHold_PresentPosition_HelicopterHover_ZeroSpeed()
    {
        AircraftState ac = MakeAircraft(altitude: 500, onGround: false, ias: 80, heading: 180);
        var phase = new VfrHoldPhase { OrbitDirection = null };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        Assert.Equal(0, ac.Targets.TargetSpeed);
        Assert.Null(ac.Targets.PreferredTurnDirection);
    }

    [Fact]
    public void VfrHold_PresentPosition_NeverSelfCompletes()
    {
        AircraftState ac = MakeAircraft(altitude: 5000, onGround: false, ias: 200);
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Right };
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);

        for (int i = 0; i < 500; i++)
        {
            Assert.False(phase.OnTick(ctx));
        }
    }

    [Theory]
    [InlineData(CanonicalCommandType.ClimbMaintain)]
    [InlineData(CanonicalCommandType.DescendMaintain)]
    [InlineData(CanonicalCommandType.Speed)]
    [InlineData(CanonicalCommandType.Mach)]
    public void VfrHold_PresentPosition_AllowsAltitudeAndSpeedCommands(CanonicalCommandType cmd)
    {
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Right };
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void VfrHold_PresentPosition_OtherCommands_ClearPhase(CanonicalCommandType cmd)
    {
        var phase = new VfrHoldPhase { OrbitDirection = TurnDirection.Right };
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(cmd));
    }

    [Fact]
    public void VfrHold_PresentPosition_Name_ReflectsDirection()
    {
        Assert.Equal("HPP-L", new VfrHoldPhase { OrbitDirection = TurnDirection.Left }.Name);
        Assert.Equal("HPP-R", new VfrHoldPhase { OrbitDirection = TurnDirection.Right }.Name);
        Assert.Equal("HPP", new VfrHoldPhase { OrbitDirection = null }.Name);
    }

    // -------------------------------------------------------------------------
    // LandingPhase rollout-state GoAround energy gate
    // (regression guard for review §7 "Closed" — _canGoAround keyed to RejectedLandingMinSpeed)
    // -------------------------------------------------------------------------

    [Fact]
    public void Landing_PostTouchdown_AboveMinSpeed_AcceptsGoAround()
    {
        // Locks in: in Rollout state, GA is Allowed when IAS >= RejectedLandingMinSpeed
        // (60 kts for jets per AircraftCategory.cs:417). _canGoAround is set in TickRollout.
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true, ias: 80, type: "B738");
        var phase = new LandingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        Assert.Equal(LandingPhase.State.Rollout, phase.CurrentState);

        // First rollout tick populates _canGoAround
        phase.OnTick(ctx);

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.GoAround));
    }

    [Fact]
    public void Landing_PostTouchdown_BelowMinSpeed_RejectsGoAround()
    {
        // Locks in: in Rollout state, GA is Rejected when IAS < RejectedLandingMinSpeed.
        // Below the energy threshold the aircraft cannot safely re-accelerate to Vlof.
        RunwayInfo rwy = DefaultRunway(100);
        AircraftState ac = MakeAircraft(altitude: 100, onGround: true, ias: 30, type: "B738");
        var phase = new LandingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        Assert.Equal(LandingPhase.State.Rollout, phase.CurrentState);

        phase.OnTick(ctx);

        Assert.True(phase.CanAcceptCommand(CanonicalCommandType.GoAround).IsRejected);
    }
}
