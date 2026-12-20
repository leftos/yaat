using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3918: <c>CTO ODPnn</c> flies a textual obstacle departure leg that intercepts an airway (<c>interceptAirway</c>) as
/// a course leg anchored on the airway's line (<see cref="OdpAirwayIntercepts"/>), on real navdata and the committed sidecars.
/// Lines are asserted as lines: a fix is on one when its cross-track distance from the anchor on the leg's true course is within
/// 0.05 NM.
/// </summary>
public class OdpAirwayInterceptTests
{
    private readonly ITestOutputHelper _output;

    public OdpAirwayInterceptTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private CommandResult Cto(AircraftState ac, string text, int? altitude)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        if (altitude is not null)
        {
            cto = cto with { AssignedAltitude = altitude };
        }

        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

    private static void AssertLeg(ProcedureLeg leg, ProcedureLegType type, double course, double? altitude, TurnDirection? turn)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(course, leg.CourseMagnetic);
        Assert.Equal(altitude, leg.TargetAltitudeFt);
        Assert.Equal(turn, leg.Turn);
    }

    /// <summary>
    /// Flies the aircraft from its takeoff clearance until its DepartureProcedurePhase hands over, and returns at the hand-over
    /// tick, before that second's physics.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac) => FlyUntilTheProcedureHandsOver(ac, _ => { });

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState)"/>, running <paramref name="onProcedureStart"/> once, on the
    /// first tick the DepartureProcedurePhase is current.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart) =>
        FlyUntilTheProcedureHandsOver(ac, onProcedureStart, _ => { }, 1200);

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState, Action{AircraftState})"/>, running <paramref name="eachTick"/>
    /// after every tick's phases (the hand-over tick included), for at most <paramref name="seconds"/>.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart, Action<AircraftState> eachTick, int seconds)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        var ctx = new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
        bool sawProcedure = false;
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            eachTick(ac);
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (sawProcedure && !inProcedure)
            {
                _output.WriteLine($"handed over at t={t}: alt={ac.Altitude:F0}");
                return;
            }

            if (inProcedure && !sawProcedure)
            {
                onProcedureStart(ac);
            }

            sawProcedure |= inProcedure;
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the DepartureProcedurePhase never handed over (saw it: {sawProcedure})");
    }

    private static LatLon Fix(string name)
    {
        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
        Assert.NotNull(pos);
        return new LatLon(pos.Value.Lat, pos.Value.Lon);
    }

    /// <summary>The true course of an anchored CA: its magnetic course made true with its own declination.</summary>
    private static TrueHeading LineCourse(ProcedureLeg leg) => new MagneticHeading(leg.CourseMagnetic!.Value).ToTrue(leg.RadialDeclinationDeg!.Value);

    private static void AssertCourse(TrueHeading course, double expectedTrue)
    {
        double off = GeoMath.AbsBearingDifference(course.Degrees, expectedTrue);
        Assert.True(off <= 0.5, $"course {course.Degrees:F1} true, expected {expectedTrue:F1}");
    }

    private static void AssertOnLine(LatLon anchor, TrueHeading course, string fix)
    {
        double xt = GeoMath.SignedCrossTrackDistanceNm(Fix(fix), anchor, course);
        Assert.True(Math.Abs(xt) <= 0.05, $"{fix} is {xt:F3} NM off the line on {course.Degrees:F1}");
    }

    /// <summary>Asserts the leg is a CA anchored on the airway line through <paramref name="anchor"/> on the given true course.</summary>
    private static void AssertAirwayLeg(ProcedureLeg leg, string anchor, double courseTrue, double? altitude)
    {
        Assert.Equal(ProcedureLegType.CourseToAltitude, leg.Type);
        Assert.Equal(Fix(anchor), leg.FixPosition);
        Assert.Equal(altitude, leg.TargetAltitudeFt);
        Assert.Null(leg.Turn);
        Assert.True(leg.JoinsRouteAhead);
        AssertCourse(LineCourse(leg), courseTrue);
    }

    private List<ProcedureLeg> ClearedLegs(AircraftState ac, string runway)
    {
        CommandResult result = Cto(ac, $"CTO ODP{runway}", null);
        Assert.True(result.Success, result.Message);
        Assert.Equal($"Cleared for takeoff runway {runway}, obstacle departure procedure", result.Message);
        return [.. Climb(ac).DepartureProcedureLegs!];
    }

    [Fact]
    public void Chico31R_DirectRbl_InterceptsV23TowardGongs()
    {
        AircraftState ac = Spawn("KCIC", "I S P 31R RBL");

        List<ProcedureLeg> legs = ClearedLegs(ac, "31R");

        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 230, null, TurnDirection.Left);
        AssertAirwayLeg(legs[1], "GONGS", 338.2, null);
        AssertOnLine(legs[1].FixPosition!.Value, LineCourse(legs[1]), "JINGO");
    }

    [Fact]
    public void Hanford32_Direct_InterceptsV23TowardLaton()
    {
        AircraftState ac = Spawn("KHJO", "I S P 32 FRA");

        List<ProcedureLeg> legs = ClearedLegs(ac, "32");

        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 50, null, TurnDirection.Right);
        AssertAirwayLeg(legs[1], "LATON", 337.5, null);
    }

    [Fact]
    public void Madera30_InterceptsV230Northeastbound()
    {
        AircraftState ac = Spawn("KMAE", "I S P 30 FRA");

        List<ProcedureLeg> legs = ClearedLegs(ac, "30");

        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 110, null, TurnDirection.Right);
        Assert.Equal(ProcedureLegType.CourseToAltitude, legs[1].Type);
        AssertCourse(LineCourse(legs[1]), 58.7);
        AssertOnLine(legs[1].FixPosition!.Value, LineCourse(legs[1]), "AMEER");
    }

    [Fact]
    public void Eureka12_DirectEni_OdpFliesV27South_AndTheVcoaStillFlies()
    {
        AircraftState ac = Spawn("KEKA", "I S P 12 ENI");

        List<ProcedureLeg> legs = ClearedLegs(ac, "12");

        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 265, null, TurnDirection.Right);
        Assert.Equal(ProcedureLegType.CourseToAltitude, legs[1].Type);
        AssertCourse(LineCourse(legs[1]), 179.7);
        AssertOnLine(legs[1].FixPosition!.Value, LineCourse(legs[1]), "FOT");
        AssertOnLine(legs[1].FixPosition!.Value, LineCourse(legs[1]), "HOCUT");

        AircraftState fresh = Spawn("KEKA", "I S P 12 ENI");
        CommandResult vcoa = Cto(fresh, "CTO VCOA12", null);
        Assert.True(vcoa.Success, vcoa.Message);
    }

    [Fact]
    public void Pickens5_ViaV20Sug_HoldsHeading120ToTheIntercept()
    {
        AircraftState ac = Spawn("KLQK", "I S P 5 AHN.V20.SUG");

        List<ProcedureLeg> legs = ClearedLegs(ac, "5");

        Assert.Equal(3, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 48, 2300, null);
        Assert.Equal(ProcedureLegType.HeadingToIntercept, legs[1].Type);
        Assert.Equal(120, legs[1].CourseMagnetic);
        Assert.Equal(TurnDirection.Right, legs[1].Turn);
        AssertAirwayLeg(legs[2], "PEDAL", 23.2, 3400);
    }

    [Fact]
    public void Shafter12_Westbound_ClimbsHeading300To4000ThenOnCourse()
    {
        AircraftState ac = Spawn("KMIT", "I S P 12 AVE");

        ProcedureLeg leg = Assert.Single(ClearedLegs(ac, "12"));

        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 300, 4000, TurnDirection.Right);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Shafter8_Westbound_ClimbsHeading240To4000ThenOnCourse()
    {
        AircraftState ac = Spawn("KMIT", "I S P 8 AVE");

        ProcedureLeg leg = Assert.Single(ClearedLegs(ac, "8"));

        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 240, 4000, TurnDirection.Left);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Shafter12_Eastbound_StillFliesDirectEhf()
    {
        AircraftState ac = Spawn("KMIT", "I S P 12 PMD");

        List<ProcedureLeg> legs = ClearedLegs(ac, "12");

        Assert.Equal(3, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 300, 4000, TurnDirection.Right);
        Assert.Equal(ProcedureLegType.CourseToAltitude, legs[1].Type);
        Assert.Equal(4000, legs[1].TargetAltitudeFt);
        Assert.Equal(ProcedureLegType.DirectToFix, legs[2].Type);
        Assert.Equal("EHF", legs[2].FixName);
        Assert.Equal(TurnDirection.Right, legs[2].Turn);
    }

    [Fact]
    public void Oakland28L_InterceptsV107ToCommo_ThenTheCommoClimbHold()
    {
        AircraftState ac = Spawn("KOAK", "I S P 28L SAC");

        List<ProcedureLeg> legs = ClearedLegs(ac, "28L");

        Assert.Equal(3, legs.Count);
        Assert.Equal(ProcedureLegType.HeadingToIntercept, legs[0].Type);
        Assert.Equal(278, legs[0].CourseMagnetic);
        AssertCommoLeg("28L", legs[1]);
        Assert.Equal(ProcedureLegType.HoldToAltitude, legs[2].Type);
        Assert.Equal("COMMO", legs[2].FixName);
        Assert.Equal(288, legs[2].CourseMagnetic);
        Assert.Equal(TurnDirection.Right, legs[2].Turn);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, legs[2].AltitudeRestriction!.Type);
        Assert.Equal(4000, legs[2].AltitudeRestriction!.Altitude1Ft);
        Assert.Equal("COMMO", Climb(ac).DepartureRoute[0].Name);
    }

    [Theory]
    [InlineData("10L", TurnDirection.Right)]
    [InlineData("10R", TurnDirection.Right)]
    [InlineData("12", TurnDirection.Right)]
    [InlineData("15", TurnDirection.Right)]
    [InlineData("30", TurnDirection.Right)]
    [InlineData("33", TurnDirection.Left)]
    public void Oakland_RunwaysTurnOntoV107(string runway, TurnDirection turn)
    {
        AircraftState ac = Spawn("KOAK", $"I S P {runway} SAC");

        List<ProcedureLeg> legs = ClearedLegs(ac, runway);

        Assert.Equal(turn, legs[0].Turn);
        AssertCommoLeg(runway, legs[0]);
    }

    /// <summary>
    /// Asserts a CF to COMMO on V107's course into COMMO from the OAK VOR, made true with the declination the line was resolved
    /// with: the runway end's, since a freshly spawned aircraft has not computed its own yet.
    /// </summary>
    private static void AssertCommoLeg(string runway, ProcedureLeg leg)
    {
        Assert.Equal(ProcedureLegType.CourseToFix, leg.Type);
        Assert.Equal("COMMO", leg.FixName);
        TrueHeading course = new MagneticHeading(leg.CourseMagnetic!.Value).ToTrue(OdpPredictionStart.At("KOAK", runway, null)!.DeclinationDeg);
        AssertCourse(course, 304.9);
        AssertOnLine(Fix("COMMO"), course, "OAK");
    }

    /// <summary>The magnetic heading's distance, in degrees, from <paramref name="headingMagnetic"/>.</summary>
    private static double OffMagnetic(AircraftState ac, double headingMagnetic) =>
        GeoMath.AbsBearingDifference(ac.MagneticHeading.Degrees, headingMagnetic);

    private static double CrossTrackNm(AircraftState ac, ProcedureLeg line) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, line.FixPosition!.Value, LineCourse(line)));

    /// <summary>What a flight observed of its heading-to-intercept leg (the procedure's leg <c>viIndex</c>).</summary>
    private sealed class ViObserver(int viIndex, double headingMagnetic, ProcedureLeg line)
    {
        public int ViSeconds { get; private set; }

        public double WorstHeadingOffAfterTurn { get; private set; }

        public double? CrossTrackAtSequence { get; private set; }

        private bool _turned;

        public void Observe(AircraftState ac)
        {
            if (ac.Phases!.CurrentPhase is not DepartureProcedurePhase phase)
            {
                return;
            }

            if (phase.ActiveLegIndex == viIndex)
            {
                ViSeconds++;
                double off = OffMagnetic(ac, headingMagnetic);
                _turned |= off <= 5;
                WorstHeadingOffAfterTurn = _turned ? Math.Max(WorstHeadingOffAfterTurn, off) : WorstHeadingOffAfterTurn;
            }
            else if ((phase.ActiveLegIndex == viIndex + 1) && (CrossTrackAtSequence is null))
            {
                CrossTrackAtSequence = CrossTrackNm(ac, line);
            }
        }
    }

    [Fact]
    public void Chico13L_C172_HoldsHeading230PastThreeMinutes_ThenEstablishesOnV23_AndHandsOverTowardGongs()
    {
        AircraftState ac = Spawn("KCIC", "I S P 13L GRIDD.V23.RBL");
        List<ProcedureLeg> legs = ClearedLegs(ac, "13L");
        var vi = new ViObserver(0, 230, legs[1]);

        FlyUntilTheProcedureHandsOver(ac, _ => { }, vi.Observe, 1800);

        _output.WriteLine($"VI {vi.ViSeconds}s, worst heading off {vi.WorstHeadingOffAfterTurn:F1}, xt at sequence {vi.CrossTrackAtSequence:F2}");
        Assert.True(vi.ViSeconds > 180, $"the VI flew {vi.ViSeconds}s");
        Assert.True(vi.WorstHeadingOffAfterTurn <= 5, $"the VI heading strayed {vi.WorstHeadingOffAfterTurn:F1} degrees off 230");
        Assert.True(vi.CrossTrackAtSequence <= 1.5, $"the VI sequenced {vi.CrossTrackAtSequence:F2} NM off the line");
        Assert.True(CrossTrackNm(ac, legs[1]) <= 0.5, $"handed over {CrossTrackNm(ac, legs[1]):F2} NM off V23");
        Assert.True(ac.TrueHeading.AbsAngleTo(new TrueHeading(338)) <= 10, $"handed over on {ac.TrueHeading.Degrees:F0} true");
        Assert.Equal("GONGS", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal("RBL", ac.Targets.NavigationRoute[1].Name);
    }

    [Fact]
    public void Madera12_C172_InterceptsV230EvenPastThreeMinutes()
    {
        AircraftState ac = Spawn("KMAE", "I S P 12 FRA");
        List<ProcedureLeg> legs = ClearedLegs(ac, "12");
        var vi = new ViObserver(0, 80, legs[1]);

        FlyUntilTheProcedureHandsOver(ac, _ => { }, vi.Observe, 1800);

        _output.WriteLine($"VI {vi.ViSeconds}s, xt at sequence {vi.CrossTrackAtSequence:F2}");
        Assert.True(vi.CrossTrackAtSequence <= 1.5, $"the VI sequenced {vi.CrossTrackAtSequence:F2} NM off V230");
    }

    [Fact]
    public void Pickens5_C172_FliesTheV20LegToEstablishedAndAtOrAbove3400()
    {
        AircraftState ac = Spawn("KLQK", "I S P 5 AHN.V20.SUG");
        List<ProcedureLeg> legs = ClearedLegs(ac, "5");

        FlyUntilTheProcedureHandsOver(ac, _ => { }, _ => { }, 1800);

        Assert.True(ac.Altitude >= 3400, $"handed over at {ac.Altitude:F0} ft");
        Assert.True(CrossTrackNm(ac, legs[2]) <= 0.5, $"handed over {CrossTrackNm(ac, legs[2]):F2} NM off V20");
    }

    [Fact]
    public void Oakland28L_B738_TracksV107ToCommo_AndHandsOverWithoutAHold()
    {
        AircraftState ac = Spawn("KOAK", "I L J 28L SAC B738");
        ClearedLegs(ac, "28L");
        LatLon commo = Fix("COMMO");
        var courseTrue = new TrueHeading(GeoMath.BearingTo(commo, Fix("OAK")) + 180);
        double worstNearCommo = 0;
        int samplesNearCommo = 0;
        bool held = false;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                if (aircraft.Phases!.CurrentPhase is not DepartureProcedurePhase phase)
                {
                    return;
                }

                held |= phase.InClimbHold;
                if ((phase.ActiveLegIndex == 1) && (GeoMath.DistanceNm(aircraft.Position, commo) <= 5))
                {
                    double xt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, commo, courseTrue));
                    worstNearCommo = Math.Max(worstNearCommo, xt);
                    samplesNearCommo++;
                }
            },
            1800
        );

        Assert.True(samplesNearCommo > 0, "never flew the CF within 5 NM of COMMO");
        Assert.True(worstNearCommo <= 0.3, $"{worstNearCommo:F2} NM off the OAK-COMMO line in the last 5 NM");
        Assert.False(held, "entered the COMMO climb hold");
    }

    [Fact]
    public void Shafter12_Westbound_B738_HandsOverAt4000OnHeading300()
    {
        AircraftState ac = Spawn("KMIT", "I L J 12 AVE B738");
        ClearedLegs(ac, "12");
        double? lastTargetMagnetic = null;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                if ((aircraft.Phases!.CurrentPhase is DepartureProcedurePhase) && (aircraft.Targets.TargetTrueHeading is { } target))
                {
                    lastTargetMagnetic = target.ToMagnetic(aircraft.Declination).Degrees;
                }
            },
            1200
        );

        // A VA ends at its altitude wherever the turn is (ARINC 424), so a jet hands over still turning toward 300.
        _output.WriteLine($"handed over at {ac.Altitude:F0} ft on {ac.MagneticHeading.Degrees:F0}, steering {lastTargetMagnetic:F0}");
        Assert.True(ac.Altitude >= 4000, $"handed over at {ac.Altitude:F0} ft");
        Assert.NotNull(lastTargetMagnetic);
        Assert.True(GeoMath.AbsBearingDifference(lastTargetMagnetic.Value, 300) <= 1, $"steered {lastTargetMagnetic:F0} at hand-over");
    }

    private static PhaseContext FlightContext(AircraftState ac)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        return new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
    }

    private static CommandResult SeededCto(AircraftState ac, string text) =>
        CommandDispatcher.Dispatch(Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value), ac, TestDispatch.Context(new Random(7)));

    [Fact]
    public void Chico13L_RestoredMidAirwayLeg_FliesOn()
    {
        AircraftState ac = Spawn("KCIC", "I L J 13L GRIDD.V23.RBL B738");
        AircraftState twin = Spawn("KCIC", "I L J 13L GRIDD.V23.RBL B738");
        Assert.True(SeededCto(ac, "CTO ODP13L").Success);
        Assert.True(SeededCto(twin, "CTO ODP13L").Success);
        PhaseContext ctx = FlightContext(ac);
        PhaseContext twinCtx = FlightContext(twin);
        int restoredAt = -1;

        for (int t = 0; (t < 1800) && ((restoredAt < 0) || (t - restoredAt < 60)); t++)
        {
            PhaseRunner.Tick(ac, ctx);
            PhaseRunner.Tick(twin, twinCtx);
            if ((restoredAt < 0) && (ac.Phases!.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 1 } phase))
            {
                string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
                var restored = DepartureProcedurePhase.FromSnapshot(
                    Assert.IsType<DepartureProcedurePhaseDto>(
                        JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
                    )
                );
                ac.Phases.Phases[ac.Phases.Phases.IndexOf(phase)] = restored;
                restoredAt = t;
            }

            FlightPhysics.Update(ac, 1.0);
            FlightPhysics.Update(twin, 1.0);
        }

        Assert.True(restoredAt >= 0, "setup: the airway leg never became active");
        double apart = GeoMath.DistanceNm(ac.Position, twin.Position);
        Assert.True(apart <= 0.01, $"the restored aircraft is {apart:F4} NM from its twin after 60 s");
    }

    /// <summary>
    /// a heading that closes on the airway line but never meets it (staged 3 degrees off V23's course, about 9 NM from the
    /// line) is no longer given up at 180 s while it still closes, but still sequences, with the warning, once 25 NM from the
    /// runway end.
    /// </summary>
    [Fact]
    public void Chico13L_HeadingThatNeverMeetsTheLine_SequencesWithTheWarningAt25Nm()
    {
        AircraftState ac = Spawn("KCIC", "I L J 13L GRIDD.V23.RBL B738");
        List<ProcedureLeg> legs = ClearedLegs(ac, "13L");
        double convergingMagnetic = LineCourse(legs[1]).Degrees - 3 - legs[1].RadialDeclinationDeg!.Value;
        List<ProcedureLeg> staged = Climb(ac).DepartureProcedureLegs!;
        staged[0] = new ProcedureLeg(staged[0]) { CourseMagnetic = (convergingMagnetic + 360) % 360, Turn = null };
        var runwayEnd = new LatLon(ac.Phases!.AssignedRunway!.EndLatitude, ac.Phases.AssignedRunway.EndLongitude);
        var capture = WarningLogCapture.Install();
        PhaseContext ctx = FlightContext(ac);
        double? sequencedAtNm = null;
        double previousXt = double.NaN;

        for (int t = 0; (t < 1800) && (sequencedAtNm is null); t++)
        {
            PhaseRunner.Tick(ac, ctx);
            if (ac.Phases.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 1 })
            {
                sequencedAtNm = GeoMath.DistanceNm(ac.Position, runwayEnd);
            }

            previousXt = CrossTrackNm(ac, legs[1]);
            FlightPhysics.Update(ac, 1.0);
        }

        _output.WriteLine($"sequenced {sequencedAtNm:F1} NM from the runway end, {previousXt:F2} NM off the line");
        Assert.NotNull(sequencedAtNm);
        Assert.InRange(sequencedAtNm.Value, 25.0, 26.5);
        Assert.Contains(capture.Warnings, w => w.Contains("airway leg 1 did not establish", StringComparison.Ordinal));
    }
}
