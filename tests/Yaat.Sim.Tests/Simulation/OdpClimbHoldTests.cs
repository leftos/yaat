using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Phases;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// <see cref="DepartureProcedurePhase"/> flies an obstacle departure's HA leg as a climb in the holding pattern,
/// on the committed Hayward (KHAF) runway 12 procedure: "Continue climb in OSI holding pattern (hold southeast, left turns, 321°
/// inbound) to cross OSI VOR/DME at or above 5100 on V25-87 before proceeding on course". The phase holds until a crossing of OSI
/// at or above 5100 and then flies on to the route (SAPID); a heading ends the procedure and puts the speed ceiling back; a "maintain"
/// below the altitude keeps the pilot holding; a snapshot taken in the hold restores it. Through the hold the route end it flies
/// to each lap posts no "end of its route" direct, a lateral instruction leaves the fix behind the aircraft, and every way out
/// of the hold puts back the speed ceiling it found.
/// </summary>
public sealed class OdpClimbHoldTests
{
    private const string Fix = "OSI";
    private const string Next = "SAPID";
    private const double ExitFt = 5_100;
    private const double FixCrossingNm = 1.0;
    private const int MaxSeconds = 1_800;
    private const double FeetPerNm = 6_076.12;

    /// <summary>Where the altitude and in-hold limits the crossing judgement rows put on a leg end, feet.</summary>
    private const int LimitEndFt = 4_700;

    private readonly ITestOutputHelper _output;

    public OdpClimbHoldTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void BelowTheAltitude_HoldsUntilACrossingAtOrAboveIt_ThenFliesOnToTheRoute()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH01",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );

        FlyUntilInTheHold(engine, ac, phase);
        FlyToCompletion(engine, ac, phase);

        AssertLeftAtTheFixAtOrAbove(ac);
    }

    [Fact]
    public void HeadingInTheHold_EndsTheProcedure_AndPutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH02",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        double? before = ac.Targets.SpeedCeiling;

        FlyUntilInTheHold(engine, ac, phase);
        Assert.NotEqual(before, ac.Targets.SpeedCeiling);
        Assert.True(engine.SendCommand(ac.Callsign, $"FH {RelativeToHoldInbound(62).Degrees:000}").Success);
        engine.TickOneSecond();

        Assert.NotEqual(PhaseStatus.Active, phase.Status);
        Assert.False(ac.Phases?.CurrentPhase is DepartureProcedurePhase, "the obstacle departure still flies after the heading");
        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void MaintainBelowTheAltitude_KeepsHolding()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH03",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );

        FlyUntilInTheHold(engine, ac, phase);
        Assert.True(engine.SendCommand(ac.Callsign, "CM 047").Success);
        for (int second = 0; second < 120; second++)
        {
            engine.TickOneSecond();
            Assert.True(phase.Status == PhaseStatus.Active, $"the hold ended {second} s after the maintain at {ac.Altitude:F0} ft");
        }

        Assert.NotNull(ClimbHold(phase));
        Assert.Equal(4_700, ac.Targets.AssignedAltitude);
        _output.WriteLine($"120 s after the maintain: alt={ac.Altitude:F3}");
        Assert.True(Math.Abs(ac.Altitude - 4_700) < 10, $"at {ac.Altitude:F0} ft 120 s after a maintain of 4700");
    }

    [Fact]
    public void ThroughTheHold_NoRouteEndDirect_AndTheDepartureStateStays()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH05",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        ac.ClearToFiledDestination();
        ac.Procedure.DepartureRunway = "12";
        string? sidBefore = ac.Procedure.ActiveSidId;

        FlyUntilInTheHold(engine, ac, phase);
        // Held below the exit altitude for a full lap, then cleared above it to leave on the next crossing.
        Assert.True(engine.SendCommand(ac.Callsign, "CM 047").Success);
        for (int second = 0; (ClimbHold(phase) is not { CircuitsCompleted: >= 1 }); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the hold never flew a full lap");
            Assert.True(phase.Status == PhaseStatus.Active, $"setup: the hold ended at {ac.Altitude:F0} ft before a full lap");
            engine.TickOneSecond();
        }

        Assert.True(engine.SendCommand(ac.Callsign, "CM 067").Success);
        FlyToCompletion(engine, ac, phase);

        Assert.DoesNotContain(warnings, w => w.Contains("reached the end of its route", StringComparison.Ordinal));
        Assert.Equal("12", ac.Procedure.DepartureRunway);
        Assert.Equal(sidBefore, ac.Procedure.ActiveSidId);
    }

    [Fact]
    public void HoldThenALeg_FliesTheLegAfterTheHold_ThenHandsOver()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        OdpPath hold = ProcedureLegResolverTests.OsiHoldPath();
        var direct = new OdpLegEntry
        {
            Type = "DF",
            Fix = new OdpFixEntry { Ident = Next },
        };
        var path = OdpPath.Of([.. hold.Legs, direct], hold.OnCourse, hold.OnCourseTurn);
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH30", holdLegOnly: false, holdLimit: null, altitude: 2_900, path);
        int directIndex = phase.Legs.FindIndex(l => (l.Type == ProcedureLegType.DirectToFix) && (l.FixName == Next));
        Assert.True(directIndex > 0, "setup: the DF SAPID leg is not in the procedure");
        LatLon next = HoldingInboundCourseTests.FixPosition(Next);

        FlyUntilInTheHold(engine, ac, phase);
        bool leftTheHold = false;
        double closest = double.MaxValue;
        for (int second = 0; phase.Status == PhaseStatus.Active; second++)
        {
            Assert.True(second < MaxSeconds, $"hung: the procedure never ended (leg {phase.ActiveLegIndex}, alt={ac.Altitude:F0})");
            engine.TickOneSecond();
            if (!leftTheHold && (ClimbHold(phase) is null) && (phase.Status == PhaseStatus.Active))
            {
                leftTheHold = true;
                _output.WriteLine($"left the hold at t={second}: alt={ac.Altitude:F0} leg={phase.ActiveLegIndex}");
                Assert.True(ac.Altitude >= ExitFt, $"left the hold at {ac.Altitude:F0} ft");
                Assert.Equal(directIndex, phase.ActiveLegIndex);
            }

            closest = Math.Min(closest, GeoMath.DistanceNm(ac.Position, next));
        }

        _output.WriteLine($"procedure ended: closest to {Next} {closest:F2} NM, leg {phase.ActiveLegIndex}");
        Assert.True(leftTheHold, "the procedure ended in the hold, never flying the leg after it");
        Assert.True(closest < 0.5, $"closest to {Next} before the hand-over {closest:F2} NM");
        Assert.DoesNotContain(warnings, w => w.Contains("reached the end of its route", StringComparison.Ordinal));
    }

    [Fact]
    public void HeadingInTheHold_LeavesTheFixBehind_ACrossingThereIsRefusedAsPassed()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH06",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );

        FlyUntilInTheHold(engine, ac, phase);
        Assert.True(engine.SendCommand(ac.Callsign, $"FH {RelativeToHoldInbound(62).Degrees:000}").Success);
        engine.TickOneSecond();
        CommandResult cfix = engine.SendCommand(ac.Callsign, $"CFIX {Fix} A067");

        Assert.False(cfix.Success, "a crossing at the hold fix the aircraft turned away from was accepted");
        Assert.Contains(NavigationCommandHandler.FixNotAheadUnable(Fix, NavigationCommandHandler.FixNotAhead.Passed), cfix.Message);
    }

    [Fact]
    public void HoldLeftAtTheAltitude_PutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH07",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        double? before = ac.Targets.SpeedCeiling;

        FlyUntilInTheHold(engine, ac, phase);
        Assert.NotEqual(before, ac.Targets.SpeedCeiling);
        FlyToCompletion(engine, ac, phase);

        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void DirectInTheHold_PutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH08",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        double? before = ac.Targets.SpeedCeiling;

        FlyUntilInTheHold(engine, ac, phase);
        Assert.NotEqual(before, ac.Targets.SpeedCeiling);
        Assert.True(engine.SendCommand(ac.Callsign, $"DCT {Next}").Success);

        Assert.Equal(before, ac.Targets.SpeedCeiling);
        engine.TickOneSecond();
        Assert.False(ac.Phases?.CurrentPhase is DepartureProcedurePhase, "the obstacle departure still flies after the direct");
        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void PhaseClearingCommandInTheHold_PutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH09",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        double? before = ac.Targets.SpeedCeiling;

        FlyUntilInTheHold(engine, ac, phase);
        Assert.NotEqual(before, ac.Targets.SpeedCeiling);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Next} 180 1M R").Success);

        Assert.NotEqual(PhaseStatus.Active, phase.Status);
        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsTheHoldCourseAndMinutes()
    {
        var hold = new ProcedureLeg
        {
            Type = ProcedureLegType.HoldToAltitude,
            FixName = Fix,
            CourseMagnetic = 191,
            TargetAltitudeFt = ExitFt,
            Turn = TurnDirection.Left,
            HoldInboundTrueDeg = 205,
            HoldLegMinutes = 1.5,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.HoldToAltitude,
            FixName = Fix,
            CourseMagnetic = 321,
            TargetAltitudeFt = ExitFt,
        };

        string holdJson = JsonSerializer.Serialize(hold.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(holdJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("HoldInboundTrueDeg", holdJson, StringComparison.Ordinal);
        Assert.Contains("HoldLegMinutes", holdJson, StringComparison.Ordinal);
        Assert.Equal(205, restored.HoldInboundTrueDeg);
        Assert.Equal(1.5, restored.HoldLegMinutes);
        Assert.DoesNotContain("HoldInboundTrueDeg", plainJson, StringComparison.Ordinal);
        Assert.DoesNotContain("HoldLegMinutes", plainJson, StringComparison.Ordinal);
        Assert.Null(plainRestored.HoldInboundTrueDeg);
        Assert.Null(plainRestored.HoldLegMinutes);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsTheSpeedLimit()
    {
        var limited = new ProcedureLeg
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 210,
            TargetAltitudeFt = 1700,
            SpeedLimit = new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Altitude, 1700),
        };
        var plain = new ProcedureLeg { Type = ProcedureLegType.HeadingToAltitude, CourseMagnetic = 210 };

        string limitedJson = JsonSerializer.Serialize(limited.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(limitedJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("SpeedLimit", limitedJson, StringComparison.Ordinal);
        Assert.Equal(new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Altitude, 1700), restored.SpeedLimit);
        Assert.DoesNotContain("SpeedLimit", plainJson, StringComparison.Ordinal);
        Assert.Null(plainRestored.SpeedLimit);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsTheCrossingFloor()
    {
        var floored = new ProcedureLeg
        {
            Type = ProcedureLegType.CourseToFix,
            FixName = "GLL",
            CourseMagnetic = 41,
            CrossingAtOrAboveFt = 17000,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.CourseToFix,
            FixName = "GLL",
            CourseMagnetic = 41,
        };

        string flooredJson = JsonSerializer.Serialize(floored.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(flooredJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("CrossingAtOrAboveFt", flooredJson, StringComparison.Ordinal);
        Assert.Equal(17000, restored.CrossingAtOrAboveFt);
        Assert.DoesNotContain("CrossingAtOrAboveFt", plainJson, StringComparison.Ordinal);
        Assert.Null(plainRestored.CrossingAtOrAboveFt);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsTheUnplannedCrossingHold()
    {
        var unplanned = new ProcedureLeg
        {
            Type = ProcedureLegType.HoldToAltitude,
            FixName = "GLL",
            HoldInboundTrueDeg = 49,
            Turn = TurnDirection.Right,
            TargetAltitudeFt = 7000,
            UnplannedCrossingHold = true,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.HoldToAltitude,
            FixName = "GLL",
            HoldInboundTrueDeg = 49,
            Turn = TurnDirection.Right,
            TargetAltitudeFt = 7000,
        };

        string unplannedJson = JsonSerializer.Serialize(unplanned.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(unplannedJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("UnplannedCrossingHold", unplannedJson, StringComparison.Ordinal);
        Assert.True(restored.UnplannedCrossingHold);
        Assert.DoesNotContain("UnplannedCrossingHold", plainJson, StringComparison.Ordinal);
        Assert.False(plainRestored.UnplannedCrossingHold);
    }

    /// <summary>
    /// YAAT-4008: a SID's joined direct-to-fix leg (<see cref="ProcedureLeg.EndsAfterTurn"/>) keeps the mark through a snapshot and
    /// a copy; a leg without it writes nothing, and a snapshot without it reads false.
    /// </summary>
    [Fact]
    public void ProcedureLegDto_RoundTripsEndsAfterTurn_AndTheCopyKeepsIt()
    {
        var joined = new ProcedureLeg
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = "FESKO",
            Turn = TurnDirection.Left,
            EndsAfterTurn = true,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = "FESKO",
            Turn = TurnDirection.Left,
        };

        string joinedJson = JsonSerializer.Serialize(joined.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(joinedJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("EndsAfterTurn", joinedJson, StringComparison.Ordinal);
        Assert.True(restored.EndsAfterTurn);
        Assert.DoesNotContain("EndsAfterTurn", plainJson, StringComparison.Ordinal);
        Assert.False(plainRestored.EndsAfterTurn);
        Assert.True(new ProcedureLeg(joined).EndsAfterTurn);
        Assert.False(new ProcedureLeg(plain).EndsAfterTurn);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsRemainWithinNm()
    {
        var limited = new ProcedureLeg
        {
            Type = ProcedureLegType.ClimbOverAirport,
            TargetAltitudeFt = 1800,
            OrbitRadiusNm = 0.65,
            RemainWithinNm = 1.3035,
            AirportId = "12N",
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.ClimbOverAirport,
            TargetAltitudeFt = 1800,
            OrbitRadiusNm = 0.65,
            AirportId = "12N",
        };

        string limitedJson = JsonSerializer.Serialize(limited.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(limitedJson, RecordingJsonOptions.Default)!);
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);

        Assert.Contains("RemainWithinNm", limitedJson, StringComparison.Ordinal);
        Assert.Equal(1.3035, restored.RemainWithinNm);
        Assert.DoesNotContain("RemainWithinNm", plainJson, StringComparison.Ordinal);
        Assert.Null(plainRestored.RemainWithinNm);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsAVcoaCrossingLeg()
    {
        var crossing = new ProcedureLeg
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = "BLD",
            FixPosition = new LatLon(35.9956, -114.8636),
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 4100),
            CrossingCourseMagnetic = 150,
        };

        string json = JsonSerializer.Serialize(crossing.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(json, RecordingJsonOptions.Default)!);

        Assert.Equal(ProcedureLegType.DirectToFix, restored.Type);
        Assert.Equal("BLD", restored.FixName);
        Assert.Equal(150, restored.CrossingCourseMagnetic);
        Assert.True(VcoaClimbSteering.IsVcoaCrossing(restored));
        Assert.Equal(json, JsonSerializer.Serialize(restored.ToSnapshot(), RecordingJsonOptions.Default));
    }

    [Fact]
    public void ProcedureLeg_CopyConstructor_KeepsEveryField()
    {
        var leg = new ProcedureLeg
        {
            Type = ProcedureLegType.CourseToRadial,
            FixName = Fix,
            FixPosition = new LatLon(37.5, -122.25),
            CourseMagnetic = 321,
            TargetAltitudeFt = ExitFt,
            TerminatesOnNextLegIntercept = true,
            Turn = TurnDirection.Left,
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 6000),
            TerminationReferencePosition = new LatLon(37.75, -122.5),
            TerminationDistanceNm = 12.5,
            TerminationRadialMagnetic = 307,
            RadialDeclinationDeg = 14.5,
            SpeedRestriction = new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrBelow),
            IsFlyOver = true,
            OnCourseTurn = TurnDirection.Right,
            JoinsRouteAhead = true,
            HoldInboundTrueDeg = 205,
            HoldLegMinutes = 1.5,
            OrbitRadiusNm = 1.25,
            RemainWithinNm = 2.6,
            CrossingCourseMagnetic = 90,
            AirportId = "KIZA",
            SpeedLimit = new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Established, null),
            CrossingAtOrAboveFt = 17000,
            UnplannedCrossingHold = true,
        };

        var copy = new ProcedureLeg(leg);

        Assert.Equal(17000, copy.CrossingAtOrAboveFt);
        Assert.True(copy.UnplannedCrossingHold);
        Assert.Equal(2.6, copy.RemainWithinNm);
        Assert.Contains("RemainWithinNm", JsonSerializer.Serialize(leg.ToSnapshot(), RecordingJsonOptions.Default), StringComparison.Ordinal);
        Assert.Equal(
            JsonSerializer.Serialize(leg.ToSnapshot(), RecordingJsonOptions.Default),
            JsonSerializer.Serialize(copy.ToSnapshot(), RecordingJsonOptions.Default)
        );
    }

    [Fact]
    public void SnapshotInTheHold_RestoresAndCompletesAsATwinThatWasNotRestored()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH04",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        SimulationEngine twinEngine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState twin, DepartureProcedurePhase twinPhase) = Install(
            twinEngine,
            "OCH04",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        engine.TickOneSecond();
        twinEngine.TickOneSecond();
        string beforeHold = JsonSerializer.Serialize(Dto(phase), RecordingJsonOptions.Default);
        Assert.DoesNotContain("ClimbHold", beforeHold, StringComparison.Ordinal);

        int toHold = FlyUntilInTheHold(engine, ac, phase);
        for (int second = 0; second < toHold; second++)
        {
            twinEngine.TickOneSecond();
        }

        string json = JsonSerializer.Serialize(Dto(phase), RecordingJsonOptions.Default);
        DepartureProcedurePhaseDto dto = Assert.IsType<DepartureProcedurePhaseDto>(
            JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
        );
        Assert.NotNull(dto.ClimbHold);
        var restored = DepartureProcedurePhase.FromSnapshot(dto);
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        phases.Phases[phases.Phases.IndexOf(phase)] = restored;
        Assert.NotNull(ClimbHold(restored));

        int restoredDone = FlyToCompletion(engine, ac, restored);
        int twinDone = FlyToCompletion(twinEngine, twin, twinPhase);

        AssertLeftAtTheFixAtOrAbove(ac);
        Assert.Equal(twinDone, restoredDone);
        double apartFt = GeoMath.DistanceNm(ac.Position, twin.Position) * FeetPerNm;
        Assert.True(apartFt <= 1, $"the restored run ended {apartFt:F2} ft from its twin");
        Assert.True(Math.Abs(ac.Altitude - twin.Altitude) <= 1, $"the restored run ended at {ac.Altitude:F1} ft, its twin at {twin.Altitude:F1} ft");
    }

    [Fact]
    public void ArrivingAtTheFixBelowTheAltitudeOffItsBearing_StartsTheHold_AndDoesNotLeaveBelowIt()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH10",
            holdLegOnly: true,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        ac.Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), RelativeToHoldInbound(-28), 0.4);
        ac.TrueHeading = RelativeToHoldInbound(-118);
        ac.TrueTrack = ac.TrueHeading;

        engine.TickOneSecond();

        Assert.True(phase.Status == PhaseStatus.Active, $"the hold leg ended on arrival at {ac.Altitude:F0} ft");
        Assert.True(phase.InClimbHold, "the climb hold did not start on arrival at the fix below its altitude");
        FlyToCompletion(engine, ac, phase);
        AssertLeftAtTheFixAtOrAbove(ac);
    }

    [Fact]
    public void InHoldLimit_CloserThanThreeMinutes_SlowsAtOnce_AndHoldsItInTheHold()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH11",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.InHold, null),
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        // The piston would slow to its climb speed on its own; a controller speed holds it at 100 knots, so any slowing is the limit's.
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 100").Success);
        double? before = ac.Targets.SpeedCeiling;
        double? heldAfterTheFirstTick = null;
        double? iasAtTheHoldsFirstTick = null;
        double maxInTheHold = 0;

        for (int second = 0; (second == 0) || (phase.Status == PhaseStatus.Active); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the climb hold never ended");
            engine.TickOneSecond();
            if (second == 0)
            {
                heldAfterTheFirstTick = phase.SpeedLimitKts;
            }

            if ((phase.Status == PhaseStatus.Active) && (ClimbHold(phase) is not null) && (ac.Altitude < ExitFt))
            {
                iasAtTheHoldsFirstTick ??= ac.IndicatedAirspeed;
                maxInTheHold = Math.Max(maxInTheHold, ac.IndicatedAirspeed);
            }
        }

        _output.WriteLine(
            $"held after the first tick {heldAfterTheFirstTick}, at the hold's first tick {iasAtTheHoldsFirstTick:F1}, max {maxInTheHold:F1}"
        );
        Assert.Equal(90, heldAfterTheFirstTick);
        Assert.True(iasAtTheHoldsFirstTick <= 90.5, $"entered the hold at {iasAtTheHoldsFirstTick:F1} KIAS");
        Assert.True(maxInTheHold <= 90.5, $"flew {maxInTheHold:F1} KIAS in the hold under its 90 KIAS limit");
        AssertLeftAtTheFixAtOrAbove(ac);
        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void InHoldLimit_SlowsThreeMinutesFromTheHoldFix()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH16",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.InHold, null),
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        ac.Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), RelativeToHoldInbound(-28), 8);
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 100").Success);
        double? secondsOutAtSlowing = null;

        for (int second = 0; (secondsOutAtSlowing is null) && ((second == 0) || (phase.Status == PhaseStatus.Active)); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the limit was never held");
            // The estimate the phase reads on this tick, before the tick moves the aircraft.
            double secondsOut = (second == 0) ? double.NaN : DistanceToFix(ac) / Math.Max(ac.GroundSpeed, 1) * 3_600;
            engine.TickOneSecond();
            if (phase.SpeedLimitKts == 90)
            {
                secondsOutAtSlowing = secondsOut;
            }
        }

        _output.WriteLine($"slowing began {secondsOutAtSlowing:F1} s from {Fix}");
        Assert.True((secondsOutAtSlowing is { } s) && (Math.Abs(s - 180) <= 2), $"slowing began {secondsOutAtSlowing:F1} s from {Fix}, not 180 s");
    }

    [Fact]
    public void CrossingSpeedAboveTheLimit_AtARouteFixPastTheProcedure_IsAccepted_UnderTheHeldCeiling()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH17",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        ac.Position = GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 8);
        // A limited first leg to a point five miles out from OSI on the approach bearing; the crossing is at SAPID, on the route after the procedure.
        phase.Legs.Insert(
            0,
            new ProcedureLeg(phase.Legs[0])
            {
                FixName = "SOUTH",
                FixPosition = GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 5),
                SpeedLimit = new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.LegEnd, null),
            }
        );
        engine.TickOneSecond();
        Assert.Equal(90, phase.SpeedLimitKts);
        Assert.True(engine.SendCommand(ac.Callsign, $"CFIX {Next} 051 110").Success, "the crossing on the route past the procedure was refused");
        var overTheLimit = new List<string>();
        int? releasedAt = null;

        for (int second = 1; (phase.Status == PhaseStatus.Active) && ((releasedAt is null) || ((second - releasedAt) < 90)); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the procedure never ended");
            engine.TickOneSecond();
            if (phase.SpeedLimitKts == 90)
            {
                if ((ac.Targets.SpeedCeiling != 90) || ((second > 30) && (ac.IndicatedAirspeed > 90.5)))
                {
                    overTheLimit.Add($"t={second}: ias {ac.IndicatedAirspeed:F1} ceiling {ac.Targets.SpeedCeiling}");
                }
            }
            else
            {
                releasedAt ??= second;
            }
        }

        _output.WriteLine($"released at t={releasedAt}, ceiling then {ac.Targets.SpeedCeiling}");
        Assert.True(releasedAt is not null, "setup: the first leg's limit never released");
        Assert.Empty(overTheLimit);
        Assert.Null(ac.Targets.SpeedCeiling);
        Assert.Equal(110, ac.Targets.AssignedSpeed);
        Assert.Equal(110, phase.PostRoute.Find(f => f.Name == Next)?.SpeedRestriction?.SpeedKts);
    }

    [Theory]
    [InlineData(110, 120, "SFO", 115, 110)]
    [InlineData(110, 120, "SFO", 105, null)]
    [InlineData(110, 120, "SJC", 115, 110)]
    [InlineData(130, 120, "SJC", 125, 120)]
    public void CrossingSpeed_OnTheFirstLeg_IsJudgedAgainstTheLowestLimitUpToItsFix(
        int firstLimit,
        int thirdLimit,
        string fix,
        int speed,
        int? bindingLimit
    )
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = InstallThreeLegs(engine, "OCH18", firstLimit, thirdLimit);
        engine.TickOneSecond();
        Assert.Equal(0, phase.ActiveLegIndex);

        CommandResult result = engine.SendCommand(ac.Callsign, $"CFIX {fix} 051 {speed}");

        _output.WriteLine($"CFIX {fix} at {speed}: {result.Success} {result.Message}");
        if (bindingLimit is { } limit)
        {
            Assert.False(result.Success, $"a crossing at {fix} at {speed} above the {limit} KIAS limit was accepted");
            Assert.Equal($"Unable, departure procedure speed limit {limit} knots", result.Message);
        }
        else
        {
            Assert.True(result.Success, result.Message);
        }
    }

    [Fact]
    public void CrossingSpeed_PastTheFirstLegsLimit_IsJudgedFromTheActiveLeg()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = InstallThreeLegs(engine, "OCH19", 110, 120);
        for (int second = 0; (second == 0) || (phase.ActiveLegIndex == 0); second++)
        {
            Assert.True((second < MaxSeconds) && ((second == 0) || (phase.Status == PhaseStatus.Active)), "setup: the first leg never sequenced");
            engine.TickOneSecond();
        }

        Assert.Equal(1, phase.ActiveLegIndex);
        CommandResult result = engine.SendCommand(ac.Callsign, "CFIX SJC 051 115");

        Assert.True(result.Success, result.Message);
    }

    [Theory]
    [InlineData("H270, CFIX SFO 051 115")]
    [InlineData("H270, SPD 115")]
    public void SpeedAboveTheLimit_AfterAHeadingInAFiredBlock_IsApplied_TheHeadingReleasedTheLimit(string block)
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        (AircraftState ac, DepartureProcedurePhase phase) = InstallThreeLegs(engine, "OCH20", 110, 120);
        engine.TickOneSecond();
        Assert.Equal(110, phase.SpeedLimitKts);
        Assert.True(engine.SendCommand(ac.Callsign, $"LV 030 {block}").Success);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied);

        for (int second = 0; ac.Queue.Blocks.Exists(b => !b.IsApplied); second++)
        {
            Assert.True(second < 60, "setup: the queued block never fired");
            engine.TickOneSecond();
        }

        _output.WriteLine($"{block}: fired at {ac.Altitude:F0} ft, warnings [{string.Join(" | ", warnings)}]");
        Assert.DoesNotContain(warnings, w => w.Contains("speed limit", StringComparison.Ordinal));
        Assert.Null(phase.PendingRoute);
    }

    [Theory]
    [InlineData("H270, CFIX SFO 051 115")]
    [InlineData("H270, SPD 115")]
    public void SpeedAboveTheLimit_AfterAHeadingInATypedBlock_IsAccepted_TheHeadingReleasedTheLimit(string block)
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        (AircraftState ac, DepartureProcedurePhase phase) = InstallThreeLegs(engine, "OCH22", 110, 120);
        engine.TickOneSecond();
        Assert.Equal(110, phase.SpeedLimitKts);

        CommandResult result = engine.SendCommand(ac.Callsign, block);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(warnings, w => w.Contains("speed limit", StringComparison.Ordinal));
    }

    [Fact]
    public void TypedBlockRefusedAfterTheHeading_LeavesTheRealProcedureAndItsLimit()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        (AircraftState ac, DepartureProcedurePhase phase) = InstallThreeLegs(engine, "OCH24", 110, 120);
        engine.TickOneSecond();
        Assert.Equal(110, phase.SpeedLimitKts);
        bool hadPendingRoute = phase.PendingRoute is not null;

        CommandResult result = engine.SendCommand(ac.Callsign, "H270, SPD 115, CFIX ZZZZZ 051 115");

        Assert.False(result.Success, $"the block with an unknown crossing fix was accepted: {result.Message}");
        Assert.Equal(110, phase.SpeedLimitKts);
        Assert.Same(phase, ac.Phases!.CurrentPhase);
        if (hadPendingRoute)
        {
            Assert.NotNull(phase.PendingRoute);
        }

        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData(ProcedureSpeedLimitEnd.LegEnd, null, 5_700, 115, 110)]
    [InlineData(ProcedureSpeedLimitEnd.Altitude, null, 3_700, 115, 110)]
    [InlineData(ProcedureSpeedLimitEnd.Altitude, null, 5_700, 115, null)]
    [InlineData(ProcedureSpeedLimitEnd.InHold, null, 3_700, 115, 110)]
    [InlineData(ProcedureSpeedLimitEnd.InHold, null, 5_700, 115, null)]
    [InlineData(ProcedureSpeedLimitEnd.Established, null, 5_700, 115, null)]
    [InlineData(ProcedureSpeedLimitEnd.Established, null, 5_700, 115, 110, -118)]
    [InlineData(null, ProcedureSpeedLimitEnd.LegEnd, 5_700, 105, 100)]
    [InlineData(null, ProcedureSpeedLimitEnd.Altitude, 3_700, 105, 100)]
    [InlineData(null, ProcedureSpeedLimitEnd.Altitude, 5_700, 105, null)]
    [InlineData(null, ProcedureSpeedLimitEnd.InHold, 3_700, 105, 100)]
    [InlineData(null, ProcedureSpeedLimitEnd.InHold, 5_700, 105, null)]
    [InlineData(null, ProcedureSpeedLimitEnd.Established, 5_700, 105, 100)]
    [InlineData(ProcedureSpeedLimitEnd.LegEnd, ProcedureSpeedLimitEnd.Altitude, 5_700, 110, null)]
    [InlineData(ProcedureSpeedLimitEnd.LegEnd, ProcedureSpeedLimitEnd.InHold, 5_700, 115, 110)]
    public void CrossingSpeed_IsJudgedByTheLimitsThePhaseWouldHoldBeforeTheFix(
        ProcedureSpeedLimitEnd? active,
        ProcedureSpeedLimitEnd? later,
        int altitude,
        int speed,
        int? bindingLimit,
        int headingOffset = 152
    )
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH21",
            holdLegOnly: false,
            holdLimit: null,
            altitude: altitude,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        ac.Position = GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 8);
        ac.TrueHeading = RelativeToHoldInbound(headingOffset);
        ac.TrueTrack = ac.TrueHeading;
        ProcedureLeg direct = phase.Legs[0];
        phase.Legs.InsertRange(
            0,
            [
                Leg(direct, "OAK", GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 6), active, 110),
                Leg(direct, "SFO", GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 4), later, 100),
            ]
        );
        engine.TickOneSecond();
        Assert.Equal(0, phase.ActiveLegIndex);

        CommandResult result = engine.SendCommand(ac.Callsign, $"CFIX SFO 051 {speed}");

        _output.WriteLine(
            $"{active}/{later} at {altitude} ft heading offset {headingOffset}, CFIX SFO at {speed}: {result.Success} {result.Message}"
        );
        if (bindingLimit is { } limit)
        {
            Assert.False(result.Success, $"a crossing at SFO at {speed} above the {limit} KIAS limit was accepted");
            Assert.Equal($"Unable, departure procedure speed limit {limit} knots", result.Message);
        }
        else
        {
            Assert.True(result.Success, result.Message);
        }
    }

    [Theory]
    [InlineData(2_900, 120, 90)]
    [InlineData(2_900, 90, null)]
    [InlineData(5_200, 120, null)]
    public void CrossingSpeed_AtTheHoldFix_MeetsTheInHoldLimitTheAircraftSlowsToBeforeIt(int altitude, int speed, int? bindingLimit)
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase _) = Install(
            engine,
            "OCH23",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.InHold, null),
            altitude,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        engine.TickOneSecond();

        CommandResult result = engine.SendCommand(ac.Callsign, $"CFIX {Fix} 051 {speed}");

        _output.WriteLine($"CFIX {Fix} at {altitude} ft, {speed}: {result.Success} {result.Message}");
        if (bindingLimit is { } limit)
        {
            Assert.False(result.Success, $"a crossing at {Fix} at {speed} above the {limit} KIAS limit was accepted");
            Assert.Equal($"Unable, departure procedure speed limit {limit} knots", result.Message);
        }
        else
        {
            Assert.True(result.Success, result.Message);
        }
    }

    [Fact]
    public void ControllerCeilingAtTheLimit_SurvivesAHigherLaterLimit_AndTheRelease()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH13",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(120, ProcedureSpeedLimitEnd.InHold, null),
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        phase.Legs[0] = new ProcedureLeg(phase.Legs[0]) { SpeedLimit = new ProcedureSpeedLimit(110, ProcedureSpeedLimitEnd.LegEnd, null) };
        engine.TickOneSecond();
        Assert.Equal(110, phase.SpeedLimitKts);
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 110-").Success);
        var moved = new List<string>();
        bool onTheHoldLeg = false;

        for (int second = 0; phase.Status == PhaseStatus.Active; second++)
        {
            Assert.True(second < MaxSeconds, "hung: the procedure never ended");
            engine.TickOneSecond();
            onTheHoldLeg |= (phase.ActiveLegIndex >= 1) && (phase.SpeedLimitKts == 120);
            if (ac.Targets.SpeedCeiling != 110)
            {
                moved.Add($"t={second}: leg {phase.ActiveLegIndex} ceiling {ac.Targets.SpeedCeiling}");
            }
        }

        Assert.True(onTheHoldLeg, "setup: the hold leg's 120 KIAS limit was never in force");
        Assert.Empty(moved);
        Assert.Equal(110, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void EstablishedLimitOnATrackLegWithNoCourse_HoldsUntilTheHeadingMeetsTheFix()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH14",
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        phase.Legs[0] = new ProcedureLeg(phase.Legs[0])
        {
            Type = ProcedureLegType.TrackToFix,
            CourseMagnetic = null,
            SpeedLimit = new ProcedureSpeedLimit(120, ProcedureSpeedLimitEnd.Established, null),
        };
        ac.TrueHeading = RelativeToHoldInbound(-118);
        ac.TrueTrack = ac.TrueHeading;
        engine.TickOneSecond();
        double? heldAfterTheFirstTick = phase.SpeedLimitKts;
        double offAtRelease = double.NaN;

        for (int second = 0; (phase.Status == PhaseStatus.Active) && (phase.ActiveLegIndex == 0); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the track leg never ended");
            engine.TickOneSecond();
            if (phase.SpeedLimitKts is null)
            {
                var toFix = new TrueHeading(GeoMath.BearingTo(ac.Position, HoldingInboundCourseTests.FixPosition(Fix)));
                offAtRelease = ac.TrueHeading.AbsAngleTo(toFix);
                break;
            }
        }

        Assert.Equal(120, heldAfterTheFirstTick);
        Assert.True(offAtRelease < 10, $"released {offAtRelease:F1}° off the bearing to {Fix}");
    }

    [Fact]
    public void SnapshotAfterALatch_UnderAnOwnedLimit_RestoresAsATwin()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = InstallLatchThenSlowing(engine);
        SimulationEngine twinEngine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState twin, DepartureProcedurePhase twinPhase) = InstallLatchThenSlowing(twinEngine);
        string? json = null;

        for (int second = 0; json is null; second++)
        {
            Assert.True(
                (second < MaxSeconds) && ((second == 0) || (phase.Status == PhaseStatus.Active)),
                "setup: the hold's limit was never held over an owned prior ceiling after the altitude latch"
            );
            engine.TickOneSecond();
            twinEngine.TickOneSecond();
            string now = JsonSerializer.Serialize(Dto(phase), RecordingJsonOptions.Default);
            json = EveryLimitFieldSet(now) ? now : null;
        }

        _output.WriteLine(json);
        var restored = DepartureProcedurePhase.FromSnapshot(
            Assert.IsType<DepartureProcedurePhaseDto>(JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default))
        );
        Assert.Equal(json, JsonSerializer.Serialize(Dto(restored), RecordingJsonOptions.Default));
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        phases.Phases[phases.Phases.IndexOf(phase)] = restored;
        var diverged = new List<string>();

        for (int second = 0; (restored.Status == PhaseStatus.Active) || (twinPhase.Status == PhaseStatus.Active); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the procedure never ended");
            engine.TickOneSecond();
            twinEngine.TickOneSecond();
            if (
                (ac.IndicatedAirspeed != twin.IndicatedAirspeed)
                || (ac.Altitude != twin.Altitude)
                || (ac.Targets.SpeedCeiling != twin.Targets.SpeedCeiling)
            )
            {
                diverged.Add(
                    $"t={second}: ias {ac.IndicatedAirspeed:F3}/{twin.IndicatedAirspeed:F3} "
                        + $"ceiling {ac.Targets.SpeedCeiling}/{twin.Targets.SpeedCeiling}"
                );
            }
        }

        Assert.Empty(diverged);
    }

    [Fact]
    public void InHoldLimit_ArrivingAboveTheExitAltitude_NeverSlows()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH12",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.InHold, null),
            altitude: 5_700,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        // The piston would slow to its climb speed on its own; a controller speed holds it at 100 knots, so any slowing is the limit's.
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 100").Success);
        double? before = ac.Targets.SpeedCeiling;
        double minIas = double.MaxValue;
        var ceilings = new List<string>();

        for (int second = 0; (second == 0) || (phase.Status == PhaseStatus.Active); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the procedure never ended");
            engine.TickOneSecond();
            minIas = Math.Min(minIas, ac.IndicatedAirspeed);
            if (ac.Targets.SpeedCeiling != before)
            {
                ceilings.Add($"t={second}: {ac.Targets.SpeedCeiling}");
            }
        }

        Assert.Empty(ceilings);
        Assert.True(minIas >= 99, $"slowed to {minIas:F1} KIAS arriving above the exit altitude");
    }

    /// <summary>
    /// The KHAF fixture eight miles out under a 250-knot ceiling, its direct to OSI limited to 130 KIAS until 3000 ft and its hold to
    /// 90 KIAS: the direct's limit is held over the 250 and latched off at 3000 ft, then the hold's is held over it three minutes out.
    /// </summary>
    private static (AircraftState Aircraft, DepartureProcedurePhase Phase) InstallLatchThenSlowing(SimulationEngine engine)
    {
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            "OCH15",
            holdLegOnly: false,
            holdLimit: new ProcedureSpeedLimit(90, ProcedureSpeedLimitEnd.InHold, null),
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        phase.Legs[0] = new ProcedureLeg(phase.Legs[0]) { SpeedLimit = new ProcedureSpeedLimit(130, ProcedureSpeedLimitEnd.Altitude, 3_000) };
        ac.Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), RelativeToHoldInbound(-28), 8);
        ac.Targets.SpeedCeiling = 250;
        return (ac, phase);
    }

    /// <summary>
    /// The KHAF fixture eight miles out with three legs put before its direct to OSI: direct to points six, four and two miles
    /// out from OSI on the fixture's approach bearing, named for fixes a crossing can name (OAK, SFO, SJC), limited to
    /// <paramref name="firstLimit"/>, nothing and <paramref name="thirdLimit"/> KIAS to the leg's end.
    /// </summary>
    private static (AircraftState Aircraft, DepartureProcedurePhase Phase) InstallThreeLegs(
        SimulationEngine engine,
        string callsign,
        int firstLimit,
        int thirdLimit
    )
    {
        (AircraftState ac, DepartureProcedurePhase phase) = Install(
            engine,
            callsign,
            holdLegOnly: false,
            holdLimit: null,
            altitude: 2_900,
            ProcedureLegResolverTests.OsiHoldPath()
        );
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        ac.Position = GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 8);
        ProcedureLeg direct = phase.Legs[0];
        phase.Legs.InsertRange(
            0,
            [
                Leg(direct, "OAK", GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 6), firstLimit),
                Leg(direct, "SFO", GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 4), null),
                Leg(direct, "SJC", GeoMath.ProjectPoint(fix, RelativeToHoldInbound(-28), 2), thirdLimit),
            ]
        );
        return (ac, phase);
    }

    private static ProcedureLeg Leg(ProcedureLeg direct, string name, LatLon position, int? limit) =>
        new(direct)
        {
            FixName = name,
            FixPosition = position,
            SpeedLimit = (limit is { } kts) ? new ProcedureSpeedLimit(kts, ProcedureSpeedLimitEnd.LegEnd, null) : null,
        };

    /// <summary>
    /// A copy of <paramref name="direct"/> to <paramref name="name"/> limited to <paramref name="kts"/> KIAS, the limit ending as
    /// <paramref name="end"/> (none when null), an altitude limit at <see cref="LimitEndFt"/> and an in-hold one with the leg's exit
    /// altitude there.
    /// </summary>
    private static ProcedureLeg Leg(ProcedureLeg direct, string name, LatLon position, ProcedureSpeedLimitEnd? end, int kts) =>
        new(direct)
        {
            FixName = name,
            FixPosition = position,
            TargetAltitudeFt = (end == ProcedureSpeedLimitEnd.InHold) ? LimitEndFt : direct.TargetAltitudeFt,
            SpeedLimit = (end is { } kind) ? new ProcedureSpeedLimit(kts, kind, (kind == ProcedureSpeedLimitEnd.Altitude) ? LimitEndFt : null) : null,
        };

    /// <summary>Whether a snapshot holds the hold's 90 KIAS limit as an owned ceiling over a prior 250, after the altitude latch.</summary>
    private static bool EveryLimitFieldSet(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        return (Number(root, "SpeedLimitKts") == 90)
            && (Number(root, "PriorSpeedCeilingKts") == 250)
            && (Number(root, "OwnedSpeedCeilingKts") == 90)
            && root.TryGetProperty("SpeedLimitAltitudeReached", out JsonElement reached)
            && (reached.ValueKind == JsonValueKind.True);
    }

    private static double? Number(JsonElement root, string name) =>
        (root.TryGetProperty(name, out JsonElement value) && (value.ValueKind == JsonValueKind.Number)) ? value.GetDouble() : null;

    private static DepartureProcedurePhaseDto Dto(DepartureProcedurePhase phase) => Assert.IsType<DepartureProcedurePhaseDto>(phase.ToSnapshot());

    private static HoldingPatternPhaseDto? ClimbHold(DepartureProcedurePhase phase) => Dto(phase).ClimbHold;

    /// <summary>True once the climb hold runs and the aircraft has reached its fix (past the hold's way to the fix).</summary>
    private static bool InTheHold(DepartureProcedurePhase phase) =>
        (ClimbHold(phase) is { } hold) && (hold.State != (int)HoldingPatternPhase.HoldState.NavigatingToFix);

    /// <summary>
    /// Flies until the aircraft is in the climb hold, below its altitude (the premise of every test here); the seconds flown.
    /// </summary>
    private int FlyUntilInTheHold(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase)
    {
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            Assert.True(phase.Status == PhaseStatus.Active, $"setup: the procedure ended at {ac.Altitude:F0} ft before the hold");
            if (InTheHold(phase))
            {
                _output.WriteLine($"in the hold at t={second}: alt={ac.Altitude:F0} ceiling={ac.Targets.SpeedCeiling}");
                Assert.True(ac.Altitude < ExitFt, $"setup: the aircraft reached the hold at {ac.Altitude:F0} ft");
                return second + 1;
            }
        }

        Assert.Fail("hung: the aircraft never entered the climb hold");
        return MaxSeconds;
    }

    /// <summary>
    /// Flies until <paramref name="phase"/> ends; it must not end before a crossing of the fix at or above the altitude. The
    /// seconds flown.
    /// </summary>
    private int FlyToCompletion(SimulationEngine engine, AircraftState ac, DepartureProcedurePhase phase)
    {
        for (int second = 0; second < MaxSeconds; second++)
        {
            engine.TickOneSecond();
            if (phase.Status != PhaseStatus.Active)
            {
                _output.WriteLine($"procedure ended at t={second}: alt={ac.Altitude:F0} dist={DistanceToFix(ac):F2}");
                return second + 1;
            }
        }

        Assert.Fail($"hung: the climb hold never ended (alt={ac.Altitude:F0})");
        return MaxSeconds;
    }

    private static void AssertLeftAtTheFixAtOrAbove(AircraftState ac)
    {
        Assert.True(ac.Altitude >= ExitFt, $"left the hold at {ac.Altitude:F0} ft");
        Assert.True(DistanceToFix(ac) <= FixCrossingNm, $"left the hold {DistanceToFix(ac):F2} nm from {Fix}");
        Assert.Equal(Next, ac.Targets.NavigationRoute.FirstOrDefault()?.Name);
    }

    private static TrueHeading RelativeToHoldInbound(double offsetDeg) => ProcedureLegResolverTests.RelativeToHoldInbound(offsetDeg);

    private static double DistanceToFix(AircraftState ac) => GeoMath.DistanceNm(ac.Position, HoldingInboundCourseTests.FixPosition(Fix));

    private static NavigationTarget Target(string name) => new() { Name = name, Position = HoldingInboundCourseTests.FixPosition(name) };

    /// <summary>
    /// A piston climbing through 2,900 ft three miles out from OSI, flying toward it on the bearing 28° anticlockwise of the hold's
    /// inbound course (<see cref="RelativeToHoldInbound"/>), with the KHAF 12 hold path's legs (direct OSI, climb in the OSI hold to
    /// 5100) and the route after them (OSI, SAPID) installed as the departure procedure.
    /// </summary>
    /// <param name="engine">The engine the aircraft is added to.</param>
    /// <param name="callsign">The aircraft's callsign.</param>
    /// <param name="holdLegOnly">Install only the climb-hold leg, so no leg before it ends at OSI.</param>
    /// <param name="holdLimit">A speed limit put on the climb-hold leg; none when null.</param>
    /// <param name="altitude">The altitude the aircraft starts at, feet.</param>
    /// <param name="path">The path whose legs are installed: the KHAF 12 hold path, or that path with legs after it.</param>
    private static (AircraftState Aircraft, DepartureProcedurePhase Phase) Install(
        SimulationEngine engine,
        string callsign,
        bool holdLegOnly,
        ProcedureSpeedLimit? holdLimit,
        double altitude,
        OdpPath path
    )
    {
        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(path, runwayMagnetic: null, airport: "KHAF", openTurn: null);
        legs = holdLegOnly ? [.. legs.Where(l => l.Type == ProcedureLegType.HoldToAltitude)] : legs;
        legs =
        [
            .. legs.Select(l =>
                ((holdLimit is not null) && (l.Type == ProcedureLegType.HoldToAltitude)) ? new ProcedureLeg(l) { SpeedLimit = holdLimit } : l
            ),
        ];
        var phase = new DepartureProcedurePhase
        {
            Legs = legs,
            PostRoute = [Target(Fix), Target(Next)],
            CruiseAltitude = 6_700,
        };
        TrueHeading heading = RelativeToHoldInbound(152);
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), RelativeToHoldInbound(-28), 3),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitude,
            IndicatedAirspeed = 100,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "HAF",
                Destination = "SAC",
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(phase);
        engine.World.AddAircraft(ac);
        return (ac, phase);
    }
}
