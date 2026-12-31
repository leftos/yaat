using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ApproachGoAroundAndWaitTests;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3816: a go-around altitude below 500 ft above the airport (the restricted low approach minimum, 7110.65 3-10-10) is
/// refused whole, whatever carries it (its own altitude, a folded climb-and-maintain) and whether typed or fired later from a
/// WAIT or a condition, with nothing of the block applied; one at exactly that floor is accepted and its go-around ends.
/// YAAT-3815: inside the published FAF's distance, however far off the course, a bare go-around joins the final approach course
/// (cut at most 30 degrees) and tracks it to the missed approach point before the published missed (AIM 5-4-21.b). Real KOAK
/// ILS 28R and KCCR VOR RWY 19R navdata.
/// </summary>
public class Yaat3815GoAroundRulesTests(ITestOutputHelper output)
{
    /// <summary>The longest a go-around may run before the test calls it hung.</summary>
    private const int HangGuardSeconds = 900;

    private SimulationEngine BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return DctKeepsApproachTestKit.NewEngine("OAK");
    }

    private static DispatchContext Context() => TestDispatch.Context(new SerializableRandom(42));

    private CommandResult Dispatch(AircraftState ac, CompoundCommand compound)
    {
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, Context());
        output.WriteLine($"on {ac.Phases?.CurrentPhase?.GetType().Name}: success={result.Success} — {result.Message}");
        return result;
    }

    private static CompoundCommand One(ParsedCommand command) => new([new ParsedBlock(null, [command])]);

    private static CompoundCommand Parse(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    /// <summary>The largest cut onto the final approach course a joining go-around may take, in degrees.</summary>
    private const double MaxJoinCutDeg = 30.0;

    /// <summary>The lowest whole-foot go-around altitude the floor accepts: the aircraft's airport elevation plus 500 ft.</summary>
    private static int FloorFt(AircraftState ac) => (int)Math.Ceiling(ac.Phases!.AssignedRunway!.AirportElevationFt + 500.0);

    /// <summary>The lowest whole-foot go-around altitude the floor accepts at KOAK.</summary>
    private static int FloorFt() => (int)Math.Ceiling(Oak28R().AirportElevationFt + 500.0);

    /// <summary>The go-around was refused with the instructor's line and the pilot's unable, and nothing of the block applied.</summary>
    private static void AssertRefusedWhole(AircraftState ac, CommandResult result, int altitudeFt, Before before)
    {
        Assert.False(result.Success, result.Message);
        Assert.Equal($"GA {altitudeFt}: a go-around altitude must be at least 500 ft above the airport ({FloorFt(ac)} or higher)", result.Message);
        PilotSpeechText unable = Assert.IsType<PilotSpeechText>(result.PilotUnable);
        Assert.Equal($"unable, {PhraseologyVerbalizer.CompactAltitude(altitudeFt)} is too low for the go-around, request higher.", unable.Terminal);
        Assert.Same(before.Current, ac.Phases!.CurrentPhase);
        Assert.Same(before.Approach, ac.Phases.ActiveApproach);
        Assert.DoesNotContain(ac.Phases.Phases, phase => phase is GoAroundPhase);
        Assert.Equal(before.Assigned, ac.Targets.AssignedAltitude);
    }

    /// <summary>What the aircraft flew before the go-around: its phase, its approach clearance and its assigned altitude.</summary>
    private sealed record Before(Phase Current, ApproachClearance Approach, double? Assigned)
    {
        public static Before Of(AircraftState ac) => new(ac.Phases!.CurrentPhase!, ac.Phases.ActiveApproach!, ac.Targets.AssignedAltitude);
    }

    public static TheoryData<int?, bool> GoAroundForms() =>
        new()
        {
            { 270, false },
            { null, true },
            { null, false },
        };

    /// <summary>
    /// A go-around carrying an altitude 300 ft above the airport, with a heading, on runway heading or alone, is refused with
    /// the instructor's line and the pilot's unable; the aircraft keeps its approach.
    /// </summary>
    [Theory]
    [MemberData(nameof(GoAroundForms))]
    public void GoAround_AltitudeBelowAirportPlus500_IsRefusedWhole(int? heading, bool runwayHeading)
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.FinalInsideFaf);
        var before = Before.Of(ac);
        int belowFt = (int)Math.Round(Oak28R().AirportElevationFt + 300.0);
        MagneticHeading? assignedHeading = (heading is { } h) ? new MagneticHeading(h) : null;

        CommandResult result = Dispatch(ac, One(new GoAroundCommand(assignedHeading, belowFt, null, runwayHeading)));

        AssertRefusedWhole(ac, result, belowFt, before);
    }

    /// <summary>A climb-and-maintain to 300 folded into a go-around is refused whole: neither the go-around nor the altitude applies.</summary>
    [Fact]
    public void ClimbMaintainThenGoAround_BelowTheFloor_IsRefusedWhole()
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.FinalInsideFaf);
        var before = Before.Of(ac);

        CommandResult result = Dispatch(ac, Parse("CM 003, GA"));

        AssertRefusedWhole(ac, result, 300, before);
    }

    /// <summary>A go-around with a heading and 300 ft in the KCCR VOR RWY 19R procedure turn is refused whole.</summary>
    [Fact]
    public void GoAroundWithHeadingBelowTheFloor_InTheProcedureTurn_IsRefusedWhole()
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.ProcedureTurn);
        var before = Before.Of(ac);

        CommandResult result = Dispatch(ac, Parse("GA 270 003"));

        AssertRefusedWhole(ac, result, 300, before);
    }

    /// <summary>A go-around below the floor behind a WAIT is accepted as a deferral, then refused whole when it fires.</summary>
    [Fact]
    public void GoAroundBelowTheFloor_FiredFromWait_IsRefusedWhole()
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.ProcedureTurn);
        Assert.True(Dispatch(ac, Parse("WAIT 5; GA 270 003")).Success);
        DeferredDispatch deferred = Assert.Single(ac.DeferredDispatches);
        var before = Before.Of(ac);

        CommandResult fired = CommandDispatcher.DispatchCompound(deferred.Payload, ac, Context() with { PreserveConditionals = true });

        AssertRefusedWhole(ac, fired, 300, before);
    }

    /// <summary>A climb-and-maintain to 300 folded into a go-around behind a condition is refused whole when its block fires.</summary>
    [Fact]
    public void ClimbMaintainThenGoAroundBelowTheFloor_FiredFromCondition_IsRefusedWhole()
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.ProcedureTurn);
        Assert.True(Dispatch(ac, Parse("AT KTLIN CM 003, GA")).Success);
        CommandBlock block = Assert.Single(ac.Queue.Blocks);
        var before = Before.Of(ac);

        CommandResult fired = block.ApplyAction!(ac, true);

        AssertRefusedWhole(ac, fired, 300, before);
    }

    /// <summary>
    /// A go-around with exactly the airport elevation plus 500 ft is accepted inside the FAF, keeps the published missed approach,
    /// and its go-around phase ends (it hands over to the missed navigation) instead of running on.
    /// </summary>
    [Fact]
    public void GoAround_AtExactlyAirportPlus500_IsAccepted_AndTheGoAroundEndsAtTheMap()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = OnLeg(engine, ApproachLeg.FinalInsideFaf);

        CommandResult result = Dispatch(ac, One(new GoAroundCommand(null, FloorFt(), null, RunwayHeading: false)));

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Contains(ac.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
        output.WriteLine(
            $"target {goAround.TargetAltitude}, beyond {goAround.ClimbBeyondTriggerFt}, hands over {goAround.HandsOverAtMissedApproachPoint}"
        );
        string callsign = ac.Callsign;
        for (int t = 1; ac.Phases?.CurrentPhase is GoAroundPhase; t++)
        {
            Assert.True(t < HangGuardSeconds, $"the go-around never ended: {ac.Altitude:F0} ft after {t} s");
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
        }

        output.WriteLine($"ended at {ac.Altitude:F0} ft, now {ac.Phases?.CurrentPhase?.GetType().Name}");
        Assert.True(ac.Altitude >= FloorFt() - 50, $"ended at {ac.Altitude:F0} ft, below the {FloorFt()} ft go-around altitude");
    }

    /// <summary>
    /// Cleared for the KOAK ILS 28R, 4 NM out, inside the FAF's distance but <paramref name="offCourseNm"/> right of the final
    /// approach course, converging on it at 20 degrees: a bare go-around joins the course, never cutting more than 30 degrees,
    /// and tracks it to the missed approach point (AIM 5-4-21.b), crossing abeam the MAP within 0.1 NM of the course (or, not
    /// yet joined, handing over at the MAP's perpendicular), and then flies the published missed approach.
    /// </summary>
    [Theory]
    [InlineData(0.4)]
    [InlineData(1.0)]
    public void BareGoAround_InsideTheFafOffTheCourse_JoinsTheCourseToTheMap_ThenFliesThePublishedMissed(double offCourseNm)
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = OnLeg(engine, ApproachLeg.FinalInsideFaf);
        RunwayInfo rwy = Oak28R();
        ApproachClearance clearance = ac.Phases!.ActiveApproach!;
        TrueHeading course = clearance.FinalApproachCourse;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon onCourse = GeoMath.ProjectPoint(threshold, course.ToReciprocal(), 4.0);
        ac.Position = GeoMath.ProjectPoint(onCourse, new TrueHeading(course.Degrees + 90.0), offCourseNm);
        ac.TrueHeading = new TrueHeading(course.Degrees - 20.0);
        ac.TrueTrack = ac.TrueHeading;
        Assert.Null(PatternCommandHandler.OutsideTheFinalApproachFixRunway(ac, null));
        LatLon map = ApproachCommandHandler.ExtractNamedMapFixPosition(clearance.Procedure!) ?? threshold;

        CommandResult result = Dispatch(ac, One(new GoAroundCommand(null, null, null, RunwayHeading: false)));

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
        string callsign = ac.Callsign;
        double? crossTrackAtMapNm = null;
        for (int t = 1; crossTrackAtMapNm is null; t++)
        {
            Assert.True(t < HangGuardSeconds, "never reached the missed approach point");
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
            double cutDeg = course.AbsAngleTo(ac.TrueTrack);
            Assert.True(cutDeg <= MaxJoinCutDeg + 1.0, $"t={t}: track {ac.TrueTrack.Degrees:F1} cuts the course at {cutDeg:F1} deg");
            crossTrackAtMapNm =
                (GeoMath.AlongTrackDistanceNm(ac.Position, map, course) >= 0.0)
                    ? GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, course)
                    : null;
        }

        output.WriteLine($"abeam the MAP {crossTrackAtMapNm:F3} NM off the final approach course");
        if (Math.Abs(crossTrackAtMapNm.Value) > 0.1)
        {
            // Not yet joined: it must hand over at the MAP's perpendicular, within a tick of crossing it.
            Assert.True(offCourseNm > 0.5, $"crossed abeam the MAP {crossTrackAtMapNm:F3} NM off the course");
            if (ac.Phases?.CurrentPhase is GoAroundPhase)
            {
                engine.TickOneSecond();
                ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
            }

            Assert.False(ac.Phases?.CurrentPhase is GoAroundPhase, "not joined, and did not hand over at the MAP");
        }

        for (int t = 1; ac.Phases?.CurrentPhase is not ApproachNavigationPhase { IsMissedApproach: true }; t++)
        {
            Assert.True(t < HangGuardSeconds, $"never flew the published missed: on {ac.Phases?.CurrentPhase?.GetType().Name}");
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
        }
    }

    /// <summary>Where an aircraft built by <see cref="ClearedOnFinal"/> is cleared and placed.</summary>
    private sealed record ApproachAt(string Airport, string RunwayId, string ApproachId, LatLon Position, double AltitudeFt);

    /// <summary>
    /// A C172 IFR on <paramref name="at"/>'s runway heading, cleared for its approach (the real CIFP procedure and its missed
    /// approach) and to land, flying its final approach phase.
    /// </summary>
    private static AircraftState ClearedOnFinal(
        SimulationEngine engine,
        ApproachAt at,
        AirportGroundLayout? layout,
        Func<CifpApproachProcedure, CifpApproachProcedure>? reshape = null
    )
    {
        RunwayInfo rwy = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(at.Airport, at.RunwayId));
        CifpApproachProcedure published = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(at.Airport, at.ApproachId));
        CifpApproachProcedure procedure = (reshape is null) ? published : reshape(published);
        var ac = new AircraftState
        {
            Callsign = "GA3815",
            AircraftType = "C172",
            Position = at.Position,
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = at.AltitudeFt,
            IndicatedAirspeed = 90,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = at.Airport,
                Destination = at.Airport,
                FlightRules = "IFR",
                CruiseSpeed = 110,
            },
            Procedure = new AircraftProcedure(),
        };
        engine.World.AddAircraft(ac);
        ac.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = rwy.Designator,
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = at.ApproachId,
                AirportCode = at.Airport,
                RunwayId = rwy.Designator,
                FinalApproachCourse = rwy.TrueHeading,
                Procedure = procedure,
                MissedApproachFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, rwy),
                MissedApproachFinalHeading = ApproachCommandHandler.GetMissedApproachFinalHeading(procedure, rwy),
            },
        };
        ac.Phases.Add(new FinalApproachPhase());
        ac.Phases.Add(new LandingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase);
        return ac;
    }

    /// <summary>The published missed approach was kept: the approach clearance stands and the missed navigation is queued.</summary>
    private static void AssertKeepsThePublishedMissed(AircraftState ac, CommandResult result, ApproachClearance approach)
    {
        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Same(approach, ac.Phases.ActiveApproach);
        Assert.Contains(ac.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
    }

    /// <summary>The KSJC airport map, which carries 30L's threshold displacement.</summary>
    private static AirportGroundLayout SjcLayout() =>
        GeoJsonParser.Parse(
            "SJC",
            File.ReadAllText(Path.Combine("TestData", "sjc.geojson")),
            "SJC",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

    /// <summary>
    /// KSJC 30L (displaced threshold, from the airport map): cleared for the ILS 30L and over the displaced pavement, past the
    /// pavement threshold but short of the landing threshold, the aircraft counts as inside the FAF (there is no lower bound),
    /// and a bare go-around keeps the published missed.
    /// </summary>
    [Fact]
    public void BareGoAround_PastThePavementThreshold_CountsAsInside_AndKeepsThePublishedMissed()
    {
        SimulationEngine engine = BuildEngine();
        AirportGroundLayout layout = SjcLayout();
        RunwayInfo rwy = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSJC", "30L"));
        double displacementFt = LandingThreshold.DisplacementFt(rwy, layout);
        Assert.True(displacementFt > 0, "KSJC 30L carries no displacement in the map");
        var pavement = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon overDisplaced = GeoMath.ProjectPoint(pavement, rwy.TrueHeading, displacementFt / 2.0 / GeoMath.FeetPerNm);
        AircraftState ac = ClearedOnFinal(engine, new ApproachAt("KSJC", "30L", "I30L", overDisplaced, rwy.AirportElevationFt + 100), layout);
        ApproachClearance approach = ac.Phases!.ActiveApproach!;

        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, null, null, RunwayHeading: false), ac, layout, 1);

        AssertKeepsThePublishedMissed(ac, result, approach);
    }

    /// <summary>
    /// A runway whose ILS and RNAV (RNP) Z final approach fixes stand at different distances — KSMF 17L (ILS FAF LEVEY, RNP Z FAF
    /// UWFUR) and KSJC 30L (ILS FAF HIVAK, RNP Z FAF WOXAR): an aircraft on the final between the two is inside the FAF of the
    /// approach whose FAF is the farther one (the published missed is kept) and outside that of the other (present heading, the
    /// approach ended). The FAF is the cleared procedure's own, measured along its final approach course.
    /// </summary>
    /// <summary>The final approach fix each approach the two-FAF test clears codes, by airport and approach.</summary>
    private static readonly Dictionary<string, string> FafNames = new()
    {
        ["KSMF I17L"] = "LEVEY",
        ["KSMF H17LZ"] = "UWFUR",
        ["KSJC I30L"] = "HIVAK",
        ["KSJC H30LZ"] = "WOXAR",
    };

    [Theory]
    [InlineData("KSMF", "17L", "I17L", "H17LZ")]
    [InlineData("KSJC", "30L", "I30L", "H30LZ")]
    public void BareGoAround_BetweenTwoApproachesFafs_IsInsideOnlyTheFartherOnesFaf(string airport, string runwayId, string ils, string rnp)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        RunwayInfo rwy = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        double OutNm(string approachId)
        {
            CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
            Assert.Equal(FafNames[$"{airport} {approachId}"], procedure.CommonLegs.Single(l => l.FixRole == CifpFixRole.FAF).FixIdentifier);
            LatLon faf = Assert.IsType<LatLon>(ApproachFinalCrossings.FafPosition(procedure));
            return -GeoMath.AlongTrackDistanceNm(faf, threshold, rwy.TrueHeading);
        }

        (double ilsNm, double rnpNm) = (OutNm(ils), OutNm(rnp));
        output.WriteLine($"{airport} {runwayId}: {ils} FAF {ilsNm:F2} NM, {rnp} FAF {rnpNm:F2} NM out");
        Assert.True(Math.Abs(ilsNm - rnpNm) >= 0.5, "the two FAFs are not far enough apart to tell");
        (string farther, string nearer) = (ilsNm > rnpNm) ? (ils, rnp) : (rnp, ils);
        LatLon between = GeoMath.ProjectPoint(threshold, rwy.TrueHeading.ToReciprocal(), (ilsNm + rnpNm) / 2.0);
        double altitudeFt = rwy.AirportElevationFt + 2000;
        var ga = new GoAroundCommand(null, null, null, RunwayHeading: false);

        AircraftState inside = ClearedOnFinal(
            DctKeepsApproachTestKit.NewEngine(airport[1..]),
            new ApproachAt(airport, runwayId, farther, between, altitudeFt),
            null
        );
        ApproachClearance approach = inside.Phases!.ActiveApproach!;
        AssertKeepsThePublishedMissed(inside, PatternCommandHandler.TryGoAround(ga, inside, null, 1), approach);

        AircraftState outside = ClearedOnFinal(
            DctKeepsApproachTestKit.NewEngine(airport[1..]),
            new ApproachAt(airport, runwayId, nearer, between, altitudeFt),
            null
        );
        CommandResult ended = PatternCommandHandler.TryGoAround(ga, outside, null, 1);
        Assert.True(ended.Success, ended.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(outside.Phases!.CurrentPhase);
        Assert.Null(outside.Phases.ActiveApproach);
        Assert.NotNull(goAround.AssignedMagneticHeading);
    }

    /// <summary>
    /// KSJC 30L (displaced), cleared for the ILS 30L with its FAF role cleared so the runway table's FAF distance is read: the
    /// table stores the FAF's distance D to the pavement threshold and the test measures from the landing threshold, so the FAF
    /// stands D out from the pavement. An aircraft half the displacement beyond it (D + disp/2 from the pavement) is outside the
    /// FAF (present heading, the approach ended); one half the displacement inside it (D - disp/2) is inside (published missed
    /// kept). Measured from the pavement threshold, the first would wrongly read inside.
    /// </summary>
    [Theory]
    [InlineData(0.5, false)]
    [InlineData(-0.5, true)]
    public void BareGoAround_OnADisplacedRunwayWithTheTableFaf_MeasuresFromTheLandingThreshold(double displacementsBeyondFaf, bool inside)
    {
        SimulationEngine engine = BuildEngine();
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(Simulation.ApproachPublishedFafTests.Cifp.Value);
        AirportGroundLayout layout = SjcLayout();
        RunwayInfo rwy = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSJC", "30L"));
        double displacementNm = LandingThreshold.DisplacementFt(rwy, layout) / GeoMath.FeetPerNm;
        Assert.True(displacementNm > 0, "KSJC 30L carries no displacement in the map");
        double fafToPavementNm = Assert.IsType<double>(ApproachGateDatabase.GetFafDistanceNm("KSJC", "30L", 0.0));
        double outNm = fafToPavementNm + (displacementsBeyondFaf * displacementNm);
        var pavement = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon position = GeoMath.ProjectPoint(pavement, rwy.TrueHeading.ToReciprocal(), outNm);
        output.WriteLine($"FAF {fafToPavementNm:F2} NM from the pavement, displaced {displacementNm:F3} NM, aircraft {outNm:F2} NM out");
        // The FAF role is cleared to force the table fallback: no real KSJC procedure lacks a FAF.
        AircraftState ac = ClearedOnFinal(
            engine,
            new ApproachAt("KSJC", "30L", "I30L", position, rwy.AirportElevationFt + 1500),
            layout,
            procedure =>
                procedure with
                {
                    CommonLegs = [.. procedure.CommonLegs.Select(l => (l.FixRole == CifpFixRole.FAF) ? l with { FixRole = CifpFixRole.None } : l)],
                }
        );
        ApproachClearance approach = ac.Phases!.ActiveApproach!;

        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, null, null, RunwayHeading: false), ac, layout, 1);

        if (inside)
        {
            AssertKeepsThePublishedMissed(ac, result, approach);
            return;
        }

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
        Assert.Null(ac.Phases.ActiveApproach);
        Assert.NotNull(goAround.AssignedMagneticHeading);
    }

    /// <summary>
    /// YAAT-3770: KRFD ILS RWY 7, whose published missed approach is a climb (VA) and a closing heading (VM 068) with no missed
    /// fixes. An altitude-only go-around (climb and maintain 4,000, go around) inside the FAF keeps that missed approach, as it
    /// does one with missed fixes: the approach clearance stands, and past the missed approach point the aircraft flies the
    /// coded VM heading, levelling at 4,000.
    /// </summary>
    [Fact]
    public void AltitudeOnlyGoAround_OnAHeadingOnlyMissed_KeepsThePublishedMissed_AndLevelsAtTheAssignedAltitude()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        SimulationEngine engine = DctKeepsApproachTestKit.NewEngine("RFD");
        RunwayInfo rwy = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KRFD", "07"));
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon onFinal = GeoMath.ProjectPoint(threshold, rwy.TrueHeading.ToReciprocal(), 2.0);
        AircraftState ac = ClearedOnFinal(engine, new ApproachAt("KRFD", "07", "I07", onFinal, rwy.AirportElevationFt + 700), null);
        ApproachClearance approach = ac.Phases!.ActiveApproach!;
        Assert.Empty(approach.MissedApproachFixes);
        MissedApproachHeadingLeg vm = Assert.IsType<MissedApproachHeadingLeg>(approach.MissedApproachFinalHeading);
        Assert.Equal(68.4, vm.Degrees, 1);
        Assert.False(vm.IsCourse);

        CommandResult result = Dispatch(ac, Parse("CM 040, GA"));

        AssertKeepsThePublishedMissed(ac, result, approach);
        string callsign = ac.Callsign;
        for (int t = 1; ac.Phases?.CurrentPhase is not ApproachNavigationPhase { IsMissedApproach: true }; t++)
        {
            Assert.True(t < HangGuardSeconds, $"never reached the missed approach: {ac.Phases?.CurrentPhase?.GetType().Name}");
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
        }

        for (int t = 0; t < 240; t++)
        {
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
        }

        double offDeg = Math.Abs((((ac.MagneticHeading.Degrees - vm.Degrees) % 360.0) + 540.0) % 360.0 - 180.0);
        output.WriteLine(
            $"heading {ac.MagneticHeading.Degrees:F1} (coded {vm.Degrees:F1}), {ac.Altitude:F0} ft, {ac.Phases?.CurrentPhase?.GetType().Name}"
        );
        Assert.True(offDeg <= 5.0, $"flying {ac.MagneticHeading.Degrees:F1}, not the coded VM {vm.Degrees:F1}");
        Assert.Equal(4000, ac.Targets.AssignedAltitude);
        Assert.InRange(ac.Altitude, 3950.0, 4050.0);
    }
}
