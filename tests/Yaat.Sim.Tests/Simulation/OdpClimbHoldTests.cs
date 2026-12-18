using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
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
/// on the committed Buchanan Field (KCCR) runway 19R procedure: "climb in CCR VOR/DME holding pattern (hold N, left turns, 191°
/// inbound) to cross CCR VOR/DME at or above 3400 before proceeding on course". The phase holds until a crossing of CCR at or
/// above 3400 and then flies on to the route (ALTAM); a heading ends the procedure and puts the speed ceiling back; a "maintain"
/// below the altitude keeps the pilot holding; a snapshot taken in the hold restores it. Through the hold the route end it flies
/// to each lap posts no "end of its route" direct, a lateral instruction leaves the fix behind the aircraft, and every way out
/// of the hold puts back the speed ceiling it found.
/// </summary>
public sealed class OdpClimbHoldTests
{
    private const string Fix = "CCR";
    private const string Next = "ALTAM";
    private const double ExitFt = 3_400;
    private const double FixCrossingNm = 1.0;
    private const int MaxSeconds = 1_800;
    private const double FeetPerNm = 6_076.12;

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
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH01");

        FlyUntilInTheHold(engine, ac, phase);
        FlyToCompletion(engine, ac, phase);

        AssertLeftAtTheFixAtOrAbove(ac);
    }

    [Fact]
    public void HeadingInTheHold_EndsTheProcedure_AndPutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH02");
        double? before = ac.Targets.SpeedCeiling;

        FlyUntilInTheHold(engine, ac, phase);
        Assert.NotEqual(before, ac.Targets.SpeedCeiling);
        Assert.True(engine.SendCommand(ac.Callsign, "FH 270").Success);
        engine.TickOneSecond();

        Assert.NotEqual(PhaseStatus.Active, phase.Status);
        Assert.False(ac.Phases?.CurrentPhase is DepartureProcedurePhase, "the obstacle departure still flies after the heading");
        Assert.Equal(before, ac.Targets.SpeedCeiling);
    }

    [Fact]
    public void MaintainBelowTheAltitude_KeepsHolding()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH03");

        FlyUntilInTheHold(engine, ac, phase);
        Assert.True(engine.SendCommand(ac.Callsign, "CM 030").Success);
        for (int second = 0; second < 120; second++)
        {
            engine.TickOneSecond();
            Assert.True(phase.Status == PhaseStatus.Active, $"the hold ended {second} s after the maintain at {ac.Altitude:F0} ft");
        }

        Assert.NotNull(ClimbHold(phase));
        Assert.Equal(3_000, ac.Targets.AssignedAltitude);
        _output.WriteLine($"120 s after the maintain: alt={ac.Altitude:F3}");
        Assert.True(Math.Abs(ac.Altitude - 3_000) < 10, $"at {ac.Altitude:F0} ft 120 s after a maintain of 3000");
    }

    [Fact]
    public void ThroughTheHold_NoRouteEndDirect_AndTheDepartureStateStays()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        var warnings = new List<string>();
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH05");
        ac.ClearToFiledDestination();
        ac.Procedure.DepartureRunway = "19R";
        string? sidBefore = ac.Procedure.ActiveSidId;

        FlyUntilInTheHold(engine, ac, phase);
        // Held below the exit altitude for a full lap, then cleared above it to leave on the next crossing.
        Assert.True(engine.SendCommand(ac.Callsign, "CM 030").Success);
        for (int second = 0; (ClimbHold(phase) is not { CircuitsCompleted: >= 1 }); second++)
        {
            Assert.True(second < MaxSeconds, "hung: the hold never flew a full lap");
            Assert.True(phase.Status == PhaseStatus.Active, $"setup: the hold ended at {ac.Altitude:F0} ft before a full lap");
            engine.TickOneSecond();
        }

        Assert.True(engine.SendCommand(ac.Callsign, "CM 050").Success);
        FlyToCompletion(engine, ac, phase);

        Assert.DoesNotContain(warnings, w => w.Contains("reached the end of its route", StringComparison.Ordinal));
        Assert.Equal("19R", ac.Procedure.DepartureRunway);
        Assert.Equal(sidBefore, ac.Procedure.ActiveSidId);
    }

    [Fact]
    public void HeadingInTheHold_LeavesTheFixBehind_ACrossingThereIsRefusedAsPassed()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH06");

        FlyUntilInTheHold(engine, ac, phase);
        Assert.True(engine.SendCommand(ac.Callsign, "FH 270").Success);
        engine.TickOneSecond();
        CommandResult cfix = engine.SendCommand(ac.Callsign, $"CFIX {Fix} A050");

        Assert.False(cfix.Success, "a crossing at the hold fix the aircraft turned away from was accepted");
        Assert.Contains(NavigationCommandHandler.FixNotAheadUnable(Fix, NavigationCommandHandler.FixNotAhead.Passed), cfix.Message);
    }

    [Fact]
    public void HoldLeftAtTheAltitude_PutsTheSpeedCeilingBack()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH07");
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
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH08");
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
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH09");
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
            CourseMagnetic = 191,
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
    public void ProcedureLeg_CopyConstructor_KeepsEveryField()
    {
        var leg = new ProcedureLeg
        {
            Type = ProcedureLegType.CourseToRadial,
            FixName = Fix,
            FixPosition = new LatLon(37.5, -122.25),
            CourseMagnetic = 191,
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
            CrossingCourseMagnetic = 90,
            AirportId = "KIZA",
            SpeedLimit = new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Established, null),
        };

        var copy = new ProcedureLeg(leg);

        Assert.Equal(
            JsonSerializer.Serialize(leg.ToSnapshot(), RecordingJsonOptions.Default),
            JsonSerializer.Serialize(copy.ToSnapshot(), RecordingJsonOptions.Default)
        );
    }

    [Fact]
    public void SnapshotInTheHold_RestoresAndCompletesAsATwinThatWasNotRestored()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH04");
        SimulationEngine twinEngine = HoldingInboundCourseTests.BuildEngine();
        (AircraftState twin, DepartureProcedurePhase twinPhase) = Install(twinEngine, "OCH04");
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
        (AircraftState ac, DepartureProcedurePhase phase) = Install(engine, "OCH10", holdLegOnly: true);
        ac.Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), new TrueHeading(180), 0.4);
        ac.TrueHeading = new TrueHeading(90);
        ac.TrueTrack = ac.TrueHeading;

        engine.TickOneSecond();

        Assert.True(phase.Status == PhaseStatus.Active, $"the hold leg ended on arrival at {ac.Altitude:F0} ft");
        Assert.True(phase.InClimbHold, "the climb hold did not start on arrival at the fix below its altitude");
        FlyToCompletion(engine, ac, phase);
        AssertLeftAtTheFixAtOrAbove(ac);
    }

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

    private static double DistanceToFix(AircraftState ac) => GeoMath.DistanceNm(ac.Position, HoldingInboundCourseTests.FixPosition(Fix));

    private static NavigationTarget Target(string name) => new() { Name = name, Position = HoldingInboundCourseTests.FixPosition(name) };

    /// <summary>
    /// A piston climbing through 1,200 ft three miles south of CCR, flying north toward it, with the KCCR 19R hold path's legs
    /// (direct CCR, climb in the CCR hold to 3400) and the route after them (CCR, ALTAM) installed as the departure procedure.
    /// </summary>
    /// <param name="engine">The engine the aircraft is added to.</param>
    /// <param name="callsign">The aircraft's callsign.</param>
    /// <param name="holdLegOnly">Install only the climb-hold leg, so no leg before it ends at CCR.</param>
    private static (AircraftState Aircraft, DepartureProcedurePhase Phase) Install(SimulationEngine engine, string callsign, bool holdLegOnly = false)
    {
        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(ProcedureLegResolverTests.CcrHoldPath(), runwayMagnetic: null, airport: "KCCR");
        legs = holdLegOnly ? [.. legs.Where(l => l.Type == ProcedureLegType.HoldToAltitude)] : legs;
        var phase = new DepartureProcedurePhase
        {
            Legs = legs,
            PostRoute = [Target(Fix), Target(Next)],
            CruiseAltitude = 5_000,
        };
        var heading = new TrueHeading(0);
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = GeoMath.ProjectPoint(HoldingInboundCourseTests.FixPosition(Fix), new TrueHeading(180), 3),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 1_200,
            IndicatedAirspeed = 100,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "CCR",
                Destination = "SAC",
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(phase);
        engine.World.AddAircraft(ac);
        return (ac, phase);
    }
}
