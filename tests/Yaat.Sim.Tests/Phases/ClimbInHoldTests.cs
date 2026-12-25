using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// YAAT-3884: a climb in a holding pattern (<see cref="HoldingPatternPhase.ClimbToAltitudeFt"/>), built from the
/// committed Hayward (KHAF) runway 12 obstacle departure: "Continue climb in OSI holding pattern (hold southeast, left turns,
/// 321° inbound) to cross OSI VOR/DME at or above 5100". The hold is left on a crossing of the fix at or above the altitude,
/// an aircraft already that high on arrival does not hold, the holding speeds of AIM 5-3-8.j (TBL 5-3-24) are not flown,
/// and the speed ceiling is 310 KIAS while the hold runs (TBL 5-3-24 exception 6), restored after.
/// </summary>
public sealed class ClimbInHoldTests
{
    private const string Fix = "OSI";
    private const string Piston = "C172";
    private const string Jet = "A320";
    private const double ArrivalNm = 0.6;

    private readonly ITestOutputHelper _output;

    public ClimbInHoldTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// A piston reaching OSI below 5,100 ft enters the hold and leaves it only on a crossing of OSI at or above 5,100 ft:
    /// reaching the altitude away from the fix flies on to it.
    /// </summary>
    [Fact]
    public void PistonArrivingBelow_HoldsUntilACrossingAtOrAboveTheAltitude()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        HoldingPatternPhase phase = OsiHold();
        AircraftState ac = AddClimbing(engine, "CIH01", Piston, new Start(AltitudeFt: 3_200, Ias: 100, DistanceNm: 3, TargetFt: 6_700), phase);

        double arrivalAltitudeFt = -1;
        double reachedAwayFromFixNm = -1;
        bool completedEarly = false;
        for (int second = 0; (second < 1_800) && (phase.Status != PhaseStatus.Completed); second++)
        {
            engine.TickOneSecond();
            double distanceNm = DistanceToFix(ac);
            if ((arrivalAltitudeFt < 0) && (phase.State != HoldingPatternPhase.HoldState.NavigatingToFix))
            {
                arrivalAltitudeFt = ac.Altitude;
            }

            if ((reachedAwayFromFixNm < 0) && (ac.Altitude >= Altitude(phase)) && (distanceNm > ArrivalNm))
            {
                reachedAwayFromFixNm = distanceNm;
                completedEarly = phase.Status == PhaseStatus.Completed;
            }
        }

        _output.WriteLine(
            $"arrived at {arrivalAltitudeFt:F0} ft; reached {Altitude(phase):F0} ft {reachedAwayFromFixNm:F1} nm from {Fix}; "
                + $"left at {ac.Altitude:F0} ft {DistanceToFix(ac):F2} nm from {Fix}, state {phase.State}"
        );
        Assert.Equal(PhaseStatus.Completed, phase.Status);
        Assert.InRange(arrivalAltitudeFt, 0, Altitude(phase) - 1);
        Assert.True(reachedAwayFromFixNm > ArrivalNm, "premise: the altitude was reached away from the fix");
        Assert.False(completedEarly, "the hold ended where the altitude was reached, away from the fix");
        Assert.True(ac.Altitude >= Altitude(phase), $"left the hold at {ac.Altitude:F0} ft");
        Assert.True(DistanceToFix(ac) < ArrivalNm, $"left the hold {DistanceToFix(ac):F2} nm from {Fix}");
        Assert.NotEqual(HoldingPatternPhase.HoldState.NavigatingToFix, phase.State);
    }

    /// <summary>An aircraft reaching OSI at 5,700 ft, above the 5,100 ft altitude, completes at the fix with no entry flown.</summary>
    [Fact]
    public void ArrivingAtOrAbove_CompletesAtTheFixWithNoEntry()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        HoldingPatternPhase phase = OsiHold();
        AircraftState ac = AddClimbing(engine, "CIH02", Piston, new Start(AltitudeFt: 5_700, Ias: 100, DistanceNm: 3, TargetFt: 5_700), phase);

        HoldingPatternPhase.HoldState stateAtEnd = phase.State;
        for (int second = 0; (second < 900) && (phase.Status != PhaseStatus.Completed); second++)
        {
            stateAtEnd = phase.State;
            engine.TickOneSecond();
        }

        _output.WriteLine($"completed {phase.Status}, {DistanceToFix(ac):F2} nm from {Fix} at {ac.Altitude:F0} ft");
        Assert.Equal(PhaseStatus.Completed, phase.Status);
        Assert.Equal(HoldingPatternPhase.HoldState.NavigatingToFix, stateAtEnd);
        Assert.Equal(HoldingPatternPhase.HoldState.NavigatingToFix, phase.State);
        Assert.True(DistanceToFix(ac) < ArrivalNm, $"completed {DistanceToFix(ac):F2} nm from {Fix}");
        Assert.True(ac.Targets.HasSequenced(Fix), $"{Fix} not recorded as passed");
    }

    /// <summary>
    /// A jet entering the hold level below the altitude, then climbing in it: its target speed is never reduced to a
    /// holding speed of TBL 5-3-24 (200 / 230 / 265 KIAS), the speed ceiling is min(its own, 310 KIAS) while the hold runs,
    /// and its own ceiling comes back when the hold ends. The hold sits at MENDO (F34), outside the Class B 200-knot shelf, so
    /// no airspace speed limit caps the ceiling below 310 KIAS.
    /// </summary>
    [Fact]
    public void ClimbingInTheHold_FliesNoHoldingSpeedUnderA310Ceiling()
    {
        const double ownCeilingKts = 330;
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        HoldingPatternPhase phase = OsiHold(5_100, fixName: "MENDO", airport: "F34");
        AircraftState ac = AddClimbing(engine, "CIH03", Jet, new Start(AltitudeFt: 3_700, Ias: 220, DistanceNm: 6, TargetFt: 3_700), phase);
        ac.Targets.SpeedCeiling = ownCeilingKts;

        double[] holdingSpeeds = [200.0, 230.0, 265.0];
        double maxCeilingSeen = 0;
        bool climbIssued = false;
        for (int second = 0; (second < 1_800) && (phase.Status != PhaseStatus.Completed); second++)
        {
            engine.TickOneSecond();
            if ((!climbIssued) && (phase.State != HoldingPatternPhase.HoldState.NavigatingToFix))
            {
                ac.Targets.TargetAltitude = 6_700;
                ac.Targets.AssignedAltitude = 6_700;
                climbIssued = true;
            }

            if (phase.Status == PhaseStatus.Active)
            {
                maxCeilingSeen = Math.Max(maxCeilingSeen, ac.Targets.SpeedCeiling ?? double.MaxValue);
                Assert.DoesNotContain(ac.Targets.TargetSpeed ?? -1, holdingSpeeds);
            }
        }

        _output.WriteLine($"completed {phase.Status} at {ac.Altitude:F0} ft, ceiling during {maxCeilingSeen:F0}, after {ac.Targets.SpeedCeiling}");
        Assert.True(climbIssued, "the jet never reached the fix");
        Assert.Equal(PhaseStatus.Completed, phase.Status);
        Assert.Equal(310, maxCeilingSeen);
        Assert.Equal(ownCeilingKts, ac.Targets.SpeedCeiling);
    }

    /// <summary>
    /// A snapshot taken mid-pattern, through its JSON as a recording's, restores the climb altitude and the speed ceiling
    /// the hold saved, and the restored run leaves the hold as the live one does and restores the same ceiling.
    /// </summary>
    [Fact]
    public void SnapshotMidPattern_ResumesTheSameClimbHold()
    {
        const double ownCeilingKts = 330;
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        HoldingPatternPhase phase = OsiHold();
        AircraftState ac = AddClimbing(engine, "CIH04", Piston, new Start(AltitudeFt: 3_200, Ias: 100, DistanceNm: 3, TargetFt: 6_700), phase);
        ac.Targets.SpeedCeiling = ownCeilingKts;

        for (int second = 0; (second < 900) && (phase.State == HoldingPatternPhase.HoldState.NavigatingToFix); second++)
        {
            engine.TickOneSecond();
        }

        // Twenty seconds into the entry, away from the fix and below the altitude.
        for (int second = 0; second < 20; second++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"snapshot in {phase.State} at {ac.Altitude:F0} ft, {DistanceToFix(ac):F2} nm from {Fix}");
        Assert.NotEqual(HoldingPatternPhase.HoldState.NavigatingToFix, phase.State);
        Assert.Equal(PhaseStatus.Active, phase.Status);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        StateSnapshotDto snapshot = Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default));
        SimulationEngine restoredEngine = HoldingInboundCourseTests.BuildEngine();
        restoredEngine.RestoreFromSnapshot(snapshot);
        AircraftState restored = Assert.IsType<AircraftState>(restoredEngine.FindAircraft(ac.Callsign));
        HoldingPatternPhase restoredPhase = Assert.IsType<HoldingPatternPhase>(restored.Phases?.CurrentPhase);

        HoldingPatternPhaseDto live = Assert.IsType<HoldingPatternPhaseDto>(phase.ToSnapshot());
        HoldingPatternPhaseDto back = Assert.IsType<HoldingPatternPhaseDto>(restoredPhase.ToSnapshot());
        Assert.Equal(Altitude(phase), back.ClimbToAltitudeFt);
        Assert.True(back.LegTimeByAltitude);
        Assert.Equal(ownCeilingKts, back.PriorSpeedCeilingKts);
        Assert.True(back.SpeedCeilingHeld);
        Assert.Equal(live.State, back.State);
        Assert.Equal(live.LegTimerSeconds, back.LegTimerSeconds);
        Assert.Equal(310, restored.Targets.SpeedCeiling);

        int liveSeconds = FlyToCompletion(engine, phase);
        int restoredSeconds = FlyToCompletion(restoredEngine, restoredPhase);
        _output.WriteLine($"live left after {liveSeconds} s at {ac.Altitude:F0} ft, restored after {restoredSeconds} s at {restored.Altitude:F0} ft");
        Assert.True(liveSeconds > 0, "the live run never left the hold");
        Assert.Equal(liveSeconds, restoredSeconds);
        Assert.Equal(ac.Position.Lat, restored.Position.Lat);
        Assert.Equal(ac.Position.Lon, restored.Position.Lon);
        Assert.Equal(ac.Altitude, restored.Altitude);
        Assert.Equal(ownCeilingKts, ac.Targets.SpeedCeiling);
        Assert.Equal(ownCeilingKts, restored.Targets.SpeedCeiling);
    }

    /// <summary>
    /// A heading given mid-pattern ends the climb hold (it clears the phase), and the speed ceiling the aircraft had before
    /// the hold comes back.
    /// </summary>
    [Fact]
    public void HoldEndedByAHeading_RestoresTheCeiling()
    {
        const double ownCeilingKts = 330;
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        HoldingPatternPhase phase = OsiHold();
        AircraftState ac = AddClimbing(engine, "CIH05", Piston, new Start(AltitudeFt: 3_200, Ias: 100, DistanceNm: 3, TargetFt: 6_700), phase);
        ac.Targets.SpeedCeiling = ownCeilingKts;

        for (int second = 0; (second < 900) && (phase.State == HoldingPatternPhase.HoldState.NavigatingToFix); second++)
        {
            engine.TickOneSecond();
        }

        engine.TickOneSecond();
        Assert.Equal(PhaseStatus.Active, phase.Status);
        Assert.Equal(310, ac.Targets.SpeedCeiling);

        Assert.True(engine.SendCommand(ac.Callsign, "FH 090").Success);
        engine.TickOneSecond();

        _output.WriteLine($"after FH 090: hold {phase.Status}, ceiling {ac.Targets.SpeedCeiling}");
        Assert.NotEqual(PhaseStatus.Active, phase.Status);
        Assert.Equal(ownCeilingKts, ac.Targets.SpeedCeiling);
    }

    /// <summary>
    /// A climb hold that never started, skipped from the phase list, set no ceiling, so it puts none back: a 310 KIAS
    /// ceiling the aircraft already holds stays.
    /// </summary>
    [Fact]
    public void PendingClimbHoldSkipped_KeepsTheCeilingItNeverSet()
    {
        HoldingPatternPhase phase = OsiHold();
        var ac = new AircraftState
        {
            Callsign = "CIH06",
            AircraftType = Piston,
            Position = FixPosition(),
            Altitude = 3_700,
            IsOnGround = false,
            Phases = new PhaseList(),
        };
        ac.Phases.Add(phase);
        ac.Targets.SpeedCeiling = 310;
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Logger = NullLogger.Instance,
        };

        ac.Phases.SkipTo<FinalApproachPhase>(ctx);

        Assert.Equal(PhaseStatus.Skipped, phase.Status);
        Assert.Equal(310, ac.Targets.SpeedCeiling);
    }

    /// <summary>
    /// AIM 5-3-8.j.4.a: a climb hold timed by altitude (<see cref="HoldingPatternPhase.LegTimeByAltitude"/>, given a
    /// 1-minute <see cref="HoldingPatternPhase.LegLength"/>) times an outbound leg begun above 14,000 ft at 1.5 minutes and
    /// one begun at or below at 1 minute. The OSI hold's published geometry, flown level below a 20,000 ft climb altitude,
    /// with no wind so the leg time is the timer.
    /// </summary>
    [Theory]
    [InlineData(16_000, 90)]
    [InlineData(14_000, 60)]
    [InlineData(10_000, 60)]
    public void LegTimeByAltitude_TimesTheOutboundLegFromItsStartAltitude(int altitudeFt, double expectedSeconds)
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        engine.World.Weather = null;
        HoldingPatternPhase phase = OsiHold(climbToFt: 20_000);
        AircraftState ac = AddClimbing(engine, "CIH07", Jet, new Start(AltitudeFt: altitudeFt, Ias: 210, DistanceNm: 6, TargetFt: altitudeFt), phase);

        for (int second = 0; (second < 1_200) && (phase.State != HoldingPatternPhase.HoldState.Outbound); second++)
        {
            engine.TickOneSecond();
        }

        HoldingPatternPhaseDto dto = Assert.IsType<HoldingPatternPhaseDto>(phase.ToSnapshot());
        _output.WriteLine($"outbound at {ac.Altitude:F0} ft, timer {dto.LegTimerSeconds:F1} s");
        Assert.Equal(HoldingPatternPhase.HoldState.Outbound, phase.State);
        Assert.Equal(altitudeFt, ac.Altitude, 1.0);
        // The engine ticks in sub-second steps, so up to one second of the leg has run when the state is read.
        Assert.InRange(dto.LegTimerSeconds, expectedSeconds - 1, expectedSeconds);
    }

    /// <summary>A climb hold with no climb altitude writes none of the climb fields into its snapshot JSON.</summary>
    [Fact]
    public void PlainHold_WritesNoClimbFields()
    {
        HoldingPatternPhase climb = OsiHold();
        var plain = new HoldingPatternPhase
        {
            FixName = climb.FixName,
            FixLat = climb.FixLat,
            FixLon = climb.FixLon,
            InboundCourse = climb.InboundCourse,
            LegLength = 1.0,
            IsMinuteBased = true,
            Direction = TurnDirection.Left,
        };

        string json = JsonSerializer.Serialize<PhaseDto>(plain.ToSnapshot(), RecordingJsonOptions.Default);

        Assert.DoesNotContain("ClimbToAltitudeFt", json, StringComparison.Ordinal);
        Assert.DoesNotContain("LegTimeByAltitude", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PriorSpeedCeilingKts", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SpeedCeilingHeld", json, StringComparison.Ordinal);
    }

    private static int FlyToCompletion(SimulationEngine engine, HoldingPatternPhase phase)
    {
        for (int second = 1; second <= 1_800; second++)
        {
            engine.TickOneSecond();
            if (phase.Status == PhaseStatus.Completed)
            {
                return second;
            }
        }

        return -1;
    }

    private static double Altitude(HoldingPatternPhase phase) => Assert.IsType<double>(phase.ClimbToAltitudeFt);

    private static double DistanceToFix(AircraftState ac) => GeoMath.DistanceNm(ac.Position, FixPosition());

    private static LatLon FixPosition() => HoldingInboundCourseTests.FixPosition(Fix);

    /// <summary>
    /// The KHAF runway 12 climb hold as the committed Odps file codes it (<see cref="ProcedureLegResolverTests.OsiHoldPath"/>):
    /// its HA leg's fix, inbound course (magnetic, turned true with the declination a published hold course is read with, as the
    /// approach's hold-in-lieu is), turn and at-or-above altitude, 5,100 ft. Minute legs timed by altitude, the entry picked from
    /// the course to the fix.
    /// </summary>
    private static HoldingPatternPhase OsiHold() => OsiHold(5_100);

    /// <summary>
    /// The KHAF runway 12 climb hold (<see cref="OsiHold()"/>) climbing to <paramref name="climbToFt"/>. A
    /// <paramref name="fixName"/> builds OSI's coded hold geometry (inbound 321, left turns) at that fix instead, its course
    /// turned true with the declination read at that fix for <paramref name="airport"/>.
    /// </summary>
    private static HoldingPatternPhase OsiHold(double climbToFt, string fixName = Fix, string airport = "KHAF")
    {
        OdpLegEntry ha = ProcedureLegResolverTests.OsiHoldPath().Legs.Single(l => l.Type == "HA");
        OdpHoldEntry hold = Assert.IsType<OdpHoldEntry>(ha.Hold);
        Assert.Equal(Fix, ha.Fix?.Ident);
        Assert.Equal(321, hold.InboundCourse);
        Assert.Equal("L", hold.Turn);
        int altitudeFt = Assert.IsType<int>(ha.Altitude?.AtOrAbove?.Feet);
        Assert.Equal(5_100, altitudeFt);

        LatLon fix = HoldingInboundCourseTests.FixPosition(fixName);
        double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination(fixName, null, airport, fix);
        TrueHeading inboundTrue = new MagneticHeading(Assert.IsType<double>(hold.InboundCourse)).ToTrue(declination);
        return new HoldingPatternPhase
        {
            FixName = fixName,
            FixLat = fix.Lat,
            FixLon = fix.Lon,
            InboundCourse = (int)Math.Round(inboundTrue.Degrees) % 360,
            LegLength = 1.0,
            IsMinuteBased = true,
            LegTimeByAltitude = true,
            Direction = hold.Turn == "L" ? TurnDirection.Left : TurnDirection.Right,
            EntryFromCourseToFix = true,
            ClimbToAltitudeFt = climbToFt,
        };
    }

    /// <summary>
    /// Where an aircraft starts: <see cref="DistanceNm"/> out from the hold fix, flying toward it, on the bearing 28° anticlockwise
    /// of the hold's inbound course (<see cref="ProcedureLegResolverTests.RelativeToHoldInbound"/>).
    /// </summary>
    private sealed record Start(double AltitudeFt, double Ias, double DistanceNm, double TargetFt);

    private static AircraftState AddClimbing(SimulationEngine engine, string callsign, string type, Start start, HoldingPatternPhase phase)
    {
        TrueHeading heading = ProcedureLegResolverTests.RelativeToHoldInbound(152);
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Position = GeoMath.ProjectPoint(
                new LatLon(phase.FixLat, phase.FixLon),
                ProcedureLegResolverTests.RelativeToHoldInbound(-28),
                start.DistanceNm
            ),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = start.AltitudeFt,
            IndicatedAirspeed = start.Ias,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "HAF",
                Destination = "SAC",
            },
        };
        ac.Targets.TargetAltitude = start.TargetFt;
        ac.Targets.AssignedAltitude = start.TargetFt;
        ac.Phases = new PhaseList();
        ac.Phases.Add(phase);
        engine.World.AddAircraft(ac);
        return ac;
    }
}
