using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3107: a visual approach clearance (CVA, CVAF, CVA FOLLOW, bare CAPP after EAPP VIS) judges the join from the
/// assigned heading when that heading meets the runway's extended centerline ahead of the aircraft, before the
/// threshold, and from the current heading otherwise. An angled join on a usable assigned heading holds the heading and
/// turns on at the centerline. KFAT 29R (final course about 305.5 true), a B738 twelve miles out on the right of the
/// final, real navdata; the S3-FAT-3 case is "FH 260, CVA 29R" from a heading of 212 true.
/// </summary>
public sealed class Yaat3107JoinFromAssignedHeadingTests
{
    private const string Callsign = "N3107";
    private const string LowDeck = "KFAT 121853Z 29008KT 10SM OVC015 20/12 A2992";
    private const double FinalNm = 12.0;
    private const int Seed = 42;

    public Yaat3107JoinFromAssignedHeadingTests() => TestVnasData.EnsureInitialized();

    private static RunwayInfo Fat29R =>
        NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");

    /// <summary>Row 1: no assigned heading, so the bands run on the current heading (15 degrees off: straight-in).</summary>
    [Fact]
    public void Row01_NoAssignedHeading_JudgedFromCurrentHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(290));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        AssertStraightIn(ac);
    }

    /// <summary>
    /// Row 2 (S3-FAT-3): FH in the same block as the CVA. 260 magnetic is about 273 true at KFAT's declination of about
    /// 13 degrees east, about 33 degrees off the 305.5 true final.
    /// </summary>
    [Fact]
    public void Row02_FhSameBlock_AngledJoinHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));

        Assert.InRange(ac.Declination, 11.0, 15.0);

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 3: an FH from an earlier transmission, still standing.</summary>
    [Fact]
    public void Row03_FhEarlierTransmission_AngledJoinHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));
        Assert.True(engine.SendCommand(Callsign, "FH 260").Success);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 4: the aircraft is still turning toward its assigned heading when cleared.</summary>
    [Fact]
    public void Row04_MidTurnTowardAssignedHeading_JudgedFromTheAssignedHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));
        Assert.True(engine.SendCommand(Callsign, "FH 260").Success);
        Tick(engine, 3);
        TrueHeading target = new MagneticHeading(260).ToTrue(ac.Declination);
        Assert.True(ac.TrueHeading.AbsAngleTo(target) > 10.0, $"still turning: heading {ac.TrueHeading.Degrees:F1}");

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 5: the FH reverses the aircraft by more than 90 degrees; the pilot turns to it, so it is the basis.</summary>
    [Fact]
    public void Row05_FhReversesCurrentHeading_JudgedFromTheAssignedHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(120));

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 6: an assigned heading that diverges from the final never meets it, so the current heading decides.</summary>
    [Fact]
    public void Row06_AssignedHeadingMissesTheCenterline_FallsBackToCurrentHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(290));

        CommandResult result = engine.SendCommand(Callsign, "FH 020, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertStraightIn(ac);
    }

    /// <summary>
    /// Row 7: a usable assigned heading more than 90 but within 120 degrees off the final (180 magnetic, about 113 degrees
    /// off) is a base vector: the pilot holds it and joins the final at the centerline, with no pattern entry (YAAT-4013).
    /// </summary>
    [Fact]
    public void Row07_UsableAssignedHeadingBeyond90_JoinsDirectlyHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(290));

        CommandResult result = engine.SendCommand(Callsign, "FH 180, CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(Phases(ac), p => p is PatternEntryPhase or BasePhase);
        AssertAngledHoldingHeading(ac, 180);
    }

    /// <summary>Row 8: the pattern-entry ceiling gate judges the same heading, so the angled join is accepted at a low deck.</summary>
    [Fact]
    public void Row08a_LowDeck_FhGivesAnAngledJoin_Accepted()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212) { Metar = LowDeck });

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 8: without the FH the current heading is more than 90 degrees off, so the low deck refuses.</summary>
    [Fact]
    public void Row08b_LowDeck_NoAssignedHeading_RefusedForThePatternEntry()
    {
        (SimulationEngine engine, _) = Build(new Setup(212) { Metar = LowDeck });

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.False(result.Success);
        Assert.Contains("too low for a visual pattern entry", result.Message, StringComparison.Ordinal);
    }

    /// <summary>Row 9: CVAF skips the weather gates, and its join is judged from the assigned heading too.</summary>
    [Fact]
    public void Row09_Cvaf_AngledJoinHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212) { FieldInSight = false });

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVAF 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>Row 10: CVA FOLLOW judges the join the same way.</summary>
    [Fact]
    public void Row10_CvaFollow_AngledJoinHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Approach.LastReportedTrafficCallsign = "N456";

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R FOLLOW N456");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
        Assert.Equal("N456", ac.Approach.FollowingCallsign);
    }

    /// <summary>Row 11: a bare CAPP after EAPP VIS is the visual clearance and judges alike.</summary>
    [Fact]
    public void Row11_BareCappAfterEappVis_AngledJoinHoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));
        Assert.True(engine.SendCommand(Callsign, "EAPP VIS29R").Success);

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CAPP");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>
    /// Row 12: the instrument twins judge the intercept from the assigned heading. KCCR X19R publishes a procedure
    /// turn, so a straight-in from a heading more than 90 degrees off the course is refused; a standing vector 52 degrees
    /// off the course that meets the final ahead makes the straight-in flyable.
    /// </summary>
    [Fact]
    public void Row12_InstrumentStraightIn_JudgedFromTheAssignedHeading()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpApproachProcedure procedure = navDb.GetApproach("KCCR", "X19R") ?? throw new InvalidOperationException("KCCR X19R missing");
        RunwayInfo rwy = navDb.GetRunway("CCR", "19R") ?? throw new InvalidOperationException("KCCR 19R missing");
        FinalApproachCourseResult fac = FinalApproachCourseExtractor.Extract(procedure, rwy, navDb);
        LatLon anchor = fac.AnchorOr(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude));
        LatLon onCourse = GeoMath.ProjectPoint(anchor, fac.Course.ToReciprocal(), 10.0);
        LatLon pos = GeoMath.ProjectPoint(onCourse, new TrueHeading(fac.Course.Degrees - 90.0), 3.0);
        TrueHeading vector = new(fac.Course.Degrees + 52.0);
        AircraftState ac = new()
        {
            Callsign = "SWA3107",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(41.0),
            Position = pos,
            Altitude = 6000,
            IndicatedAirspeed = 200,
            Declination = 13.0,
            FlightPlan = new AircraftFlightPlan { Destination = "KCCR", Route = "" },
            Procedure = new AircraftProcedure(),
        };
        ac.Targets.AssignedMagneticHeading = vector.ToMagnetic(ac.Declination);
        ac.Targets.TargetTrueHeading = vector;

        CommandResult result = ApproachCommandHandler.TryJoinApproach(new ClearedApproachStraightInCommand("X19R", "KCCR"), ac, 0);

        Assert.True(result.Success, result.Message);
    }

    /// <summary>Row 13: a reaction-delayed "FH 260, CVA 29R" at a low deck is judged at issue as an immediate one is.</summary>
    [Fact]
    public void Row13_DelayedFhCva_LowDeck_AcceptedAtIssueAndJoinsAngled()
    {
        // Below the deck, so the pilot keeps the field in sight through the reaction delay.
        (SimulationEngine engine, AircraftState ac) = Build(
            new Setup(212)
            {
                Metar = LowDeck,
                DelaySeconds = 5,
                AltitudeFt = 1500,
            }
        );

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.Equal("Pilot complying in 5s", result.Message);
        Tick(engine, 6);
        Assert.Empty(ac.DeferredDispatches);
        AssertAngledHoldingHeading(ac, 260);
    }

    /// <summary>
    /// Row 14: a reversal vector from 7.5 nm right of the final, whose turn and leg to the centerline take longer than the
    /// intercept's default 180 s, is still judged from the vector, builds the angled join, and is established on final when
    /// it reaches the centerline.
    /// </summary>
    [Fact]
    public void Row14_ReversalVectorLongerThanDefaultTimeout_EstablishedOnFinal()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(120) { RightOfFinalNm = 7.5 });

        CommandResult result = engine.SendCommand(Callsign, "FH 260, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertAngledHoldingHeading(ac, 260);
        for (int i = 0; (i < 400) && (ac.Phases?.CurrentPhase is not FinalApproachPhase); i++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<FinalApproachPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal("VIS29R", ac.Phases?.ActiveApproach?.ApproachId);
    }

    /// <summary>
    /// Row 15: a vector 6 degrees off the outbound course from 3 nm right of the final meets it about 40 nm out, beyond the
    /// 30 nm extended centerline, so the current heading (15 degrees off: straight-in) decides.
    /// </summary>
    [Fact]
    public void Row15_AssignedHeadingMeetsTheCenterlineBeyond30Nm_FallsBackToCurrentHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(290));
        var vector = new TrueHeading(Fat29R.TrueHeading.ToReciprocal().Degrees + 6.0);
        int fh = (int)Math.Round(vector.ToMagnetic(ac.Declination).Degrees);

        CommandResult result = engine.SendCommand(Callsign, $"FH {fh:000}, CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertStraightIn(ac);
    }

    /// <summary>
    /// Row 16: a visual join that never reaches the centerline (turned parallel to the final) times out no sooner than its
    /// predicted time and asks to join the runway's final, with no localizer wording; the approach is cancelled.
    /// </summary>
    [Fact]
    public void Row16_VisualJoinTimeout_AsksToJoinTheFinal()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(212));
        Assert.True(engine.SendCommand(Callsign, "FH 260, CVA 29R").Success);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        Assert.True(intercept.VisualJoin);
        Assert.True(intercept.TimeoutSeconds >= InterceptCoursePhase.DefaultTimeoutSeconds);
        ac.TrueHeading = Fat29R.TrueHeading;
        ac.Targets.TargetTrueHeading = Fat29R.TrueHeading;
        PhaseContext ctx = new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Logger = NullLogger.Instance,
        };
        intercept.Status = PhaseStatus.Active;

        bool ended = false;
        while (!ended && (intercept.ElapsedSeconds < intercept.TimeoutSeconds + 5))
        {
            intercept.ElapsedSeconds += 1.0;
            ended = intercept.OnTick(ctx);
        }

        Assert.True(ended);
        Assert.True(intercept.ElapsedSeconds >= intercept.TimeoutSeconds, $"ended at {intercept.ElapsedSeconds}s");
        string warning = Assert.Single(ac.PendingWarnings);
        Assert.Contains("unable to join the final for runway 29R, request vectors", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("localizer", warning, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ac.Phases?.ActiveApproach);
    }

    /// <summary>Row 17: the snapshot round trip keeps a visual join's timeout and flag.</summary>
    [Fact]
    public void Row17_SnapshotRoundTrip_KeepsVisualJoinTimeoutAndFlag()
    {
        var visual = new InterceptCoursePhase
        {
            FinalApproachCourse = Fat29R.TrueHeading,
            ThresholdLat = Fat29R.ThresholdLatitude,
            ThresholdLon = Fat29R.ThresholdLongitude,
            AssignedInterceptHeading = new MagneticHeading(260),
            RelaxedJoin = true,
            VisualJoin = true,
            TimeoutSeconds = 265.0,
        };

        var dto = (InterceptCoursePhaseDto)visual.ToSnapshot();
        var restored = InterceptCoursePhase.FromSnapshot(dto);

        Assert.Equal(265.0, restored.TimeoutSeconds);
        Assert.True(restored.VisualJoin);
    }

    /// <summary>Row 18: any other intercept writes neither field, and a snapshot without them restores the 180 s default.</summary>
    [Fact]
    public void Row18_SnapshotWithoutTheFields_RestoresTheDefault()
    {
        var plain = new InterceptCoursePhase
        {
            FinalApproachCourse = Fat29R.TrueHeading,
            ThresholdLat = Fat29R.ThresholdLatitude,
            ThresholdLon = Fat29R.ThresholdLongitude,
            AssignedInterceptHeading = null,
        };

        var dto = (InterceptCoursePhaseDto)plain.ToSnapshot();
        Assert.Null(dto.TimeoutSeconds);
        Assert.Null(dto.VisualJoin);
        var restored = InterceptCoursePhase.FromSnapshot(dto);

        Assert.Equal(180.0, restored.TimeoutSeconds);
        Assert.False(restored.VisualJoin);
    }

    /// <summary>
    /// Row 19: Row 14's reversal vector predicts more than the default 180 s: the turn onto 260 the short way at the type's
    /// turn rate, the leg along it to the centerline at the current ground speed, and the 60 s margin.
    /// </summary>
    [Fact]
    public void Row19_ReversalVector_TimeoutIsThePredictedTime()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(120) { RightOfFinalNm = 7.5 });

        Assert.True(engine.SendCommand(Callsign, "FH 260, CVA 29R").Success);

        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        double predicted = PredictedTimeoutSeconds(ac, 260, turnDeg: null);
        Assert.True(intercept.TimeoutSeconds > InterceptCoursePhase.DefaultTimeoutSeconds, $"timeout {intercept.TimeoutSeconds:F1}s");
        Assert.Equal(predicted, intercept.TimeoutSeconds, 6);
    }

    /// <summary>Row 20: a turn the long way (TL from 120 true onto 260 magnetic) predicts that longer turn.</summary>
    [Fact]
    public void Row20_TurnTheLongWay_TimeoutIncludesTheLongTurn()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(120) { RightOfFinalNm = 7.5 });

        Assert.True(engine.SendCommand(Callsign, "TL 260, CVA 29R").Success);

        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        TrueHeading vector = new MagneticHeading(260).ToTrue(ac.Declination);
        double leftDeg = 360.0 - ac.TrueHeading.SignedAngleTo(vector);
        Assert.True(leftDeg > 180.0, $"left turn {leftDeg:F1}");
        Assert.Equal(PredictedTimeoutSeconds(ac, 260, leftDeg), intercept.TimeoutSeconds, 6);
    }

    /// <summary>
    /// Row 21: a vector exactly 30 degrees off the final from 3 nm left of it: the pilot holds
    /// the vector until it intercepts the final (AIM 5-4-6.h.2), at any cut.
    /// </summary>
    [Fact]
    public void Row21_Vector30DegreesOff_HeldUntilTheIntercept()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(Fat29R.TrueHeading.Degrees + 30.0 - 1e-6) { RightOfFinalNm = -3.0 });
        TrueHeading vector = AssignPresentHeading(ac);
        Assert.InRange(vector.AbsAngleTo(Fat29R.TrueHeading), 29.99, 30.0);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertHeldUntilTheIntercept(engine, ac, vector);
    }

    /// <summary>Row 22: a vector 15 degrees off the final from 3 nm left of it is held until it intercepts the final.</summary>
    [Fact]
    public void Row22_Vector15DegreesOff3NmOff_HeldUntilTheIntercept()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(Fat29R.TrueHeading.Degrees + 15.0) { RightOfFinalNm = -3.0 });
        TrueHeading vector = AssignPresentHeading(ac);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertHeldUntilTheIntercept(engine, ac, vector);
    }

    /// <summary>Row 23: on a vector 3 degrees off the final 0.05 nm from the centerline the aircraft is established: straight-in.</summary>
    [Fact]
    public void Row23_EstablishedOnTheCenterline_StraightIn()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(Fat29R.TrueHeading.Degrees - 3.0) { RightOfFinalNm = 0.05 });
        AssignPresentHeading(ac);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        AssertStraightIn(ac);
    }

    /// <summary>
    /// Row 24: a vector 3 degrees off the final 0.5 nm from the centerline (meeting it about 9.5 nm ahead) is aligned but not
    /// on the centerline, so it is not established: it holds the vector to the intercept.
    /// </summary>
    [Fact]
    public void Row24_AlignedButOffTheCenterline_HeldUntilTheIntercept()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(Fat29R.TrueHeading.Degrees - 3.0) { RightOfFinalNm = 0.5 });
        AssignPresentHeading(ac);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        Assert.True(intercept.VisualJoin);
    }

    /// <summary>
    /// Row 25: a vector 10 degrees off the final 0.05 nm from the centerline is on the centerline but not aligned, so it is
    /// not established: it holds the vector to the intercept.
    /// </summary>
    [Fact]
    public void Row25_OnTheCenterlineButNotAligned_HeldUntilTheIntercept()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Setup(Fat29R.TrueHeading.Degrees - 10.0) { RightOfFinalNm = 0.05 });
        AssignPresentHeading(ac);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        Assert.True(intercept.VisualJoin);
    }

    /// <summary>
    /// The visual join's predicted timeout, worked from the test's own geometry: the turn (the short way unless
    /// <paramref name="turnDeg"/> is given) at the B738's turn rate, the leg to KFAT 29R's extended centerline at the current
    /// ground speed, and 60 s.
    /// </summary>
    private static double PredictedTimeoutSeconds(AircraftState ac, int assignedMagnetic, double? turnDeg)
    {
        TrueHeading vector = new MagneticHeading(assignedMagnetic).ToTrue(ac.Declination);
        var threshold = new LatLon(Fat29R.ThresholdLatitude, Fat29R.ThresholdLongitude);
        LatLon outer = GeoMath.ProjectPoint(threshold, Fat29R.TrueHeading.ToReciprocal(), 30.0);
        LatLon rayEnd = GeoMath.ProjectPoint(ac.Position, vector, 80.0);
        LatLon hit = (GeoMath.SegmentsIntersect(ac.Position, rayEnd, outer, threshold) ?? throw new InvalidOperationException("no hit")).Point;
        double turnRate = AircraftPerformance.TurnRate(ac.AircraftType, AircraftCategorization.Categorize(ac.AircraftType));
        double turnSeconds = (turnDeg ?? ac.TrueHeading.AbsAngleTo(vector)) / turnRate;
        double legSeconds = GeoMath.DistanceNm(ac.Position, hit) / ac.GroundSpeed * 3600.0;
        return Math.Max(InterceptCoursePhase.DefaultTimeoutSeconds, turnSeconds + legSeconds + 60.0);
    }

    /// <summary>How a case's aircraft and world are set up; the defaults are a B738 at 4000 ft, 3 nm right of the final.</summary>
    private sealed record Setup(double TrueHeading)
    {
        public string? Metar { get; init; }
        public int DelaySeconds { get; init; }
        public bool FieldInSight { get; init; } = true;
        public double AltitudeFt { get; init; } = 4000;
        public double RightOfFinalNm { get; init; } = 3.0;
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(Setup setup)
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3107",
                ScenarioName = "3107",
                RngSeed = Seed,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
                CommandRunDelayMinSeconds = setup.DelaySeconds,
                CommandRunDelayMaxSeconds = setup.DelaySeconds,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(Seed);
        if (setup.Metar is { } metar)
        {
            engine.World.Weather = new WeatherProfile { Metars = [metar] };
        }

        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            TrueHeading = new TrueHeading(setup.TrueHeading),
            TrueTrack = new TrueHeading(setup.TrueHeading),
            Altitude = setup.AltitudeFt,
            IndicatedAirspeed = 210,
            Position = OffFinal(Fat29R, FinalNm, setup.RightOfFinalNm),
            FlightPlan = new AircraftFlightPlan { Destination = "FAT", FlightRules = "IFR" },
        };
        // The real declination at the aircraft, as the first tick would set it, so every FH is converted to true as flown.
        ac.Declination = MagneticDeclination.GetDeclination(ac.Position, engine.Scenario.MagneticModelDateUtc);
        ac.Approach.HasReportedFieldInSight = setup.FieldInSight;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>A point on the runway's extended final, then offset to the right of the inbound course (negative: left).</summary>
    private static LatLon OffFinal(RunwayInfo rwy, double finalNm, double rightNm)
    {
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), finalNm);
        TrueHeading side = new((rwy.TrueHeading.Degrees + (rightNm >= 0 ? 90.0 : 270.0)) % 360.0);
        return GeoMath.ProjectPoint(onFinal, side, Math.Abs(rightNm));
    }

    private static List<Phase> Phases(AircraftState ac) => (ac.Phases ?? throw new InvalidOperationException("no phases")).Phases;

    private static void AssertStraightIn(AircraftState ac) => Assert.IsType<FinalApproachPhase>(Phases(ac)[0]);

    /// <summary>The angled join on a usable assigned heading: hold it, intercept the runway's final course, then final.</summary>
    private static void AssertAngledHoldingHeading(AircraftState ac, int assignedMagnetic)
    {
        List<Phase> phases = Phases(ac);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(phases[0]);
        Assert.Equal(Fat29R.TrueHeading.Degrees, intercept.FinalApproachCourse.Degrees, 3);
        Assert.Equal<double?>(assignedMagnetic, intercept.AssignedInterceptHeading?.Degrees);
        Assert.IsType<FinalApproachPhase>(phases[1]);
        TrueHeading held = new MagneticHeading(assignedMagnetic).ToTrue(ac.Declination);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.True(ac.Targets.TargetTrueHeading.Value.AbsAngleTo(held) < 1.0, $"target {ac.Targets.TargetTrueHeading.Value.Degrees:F1}");
    }

    /// <summary>Assigns the aircraft's present heading as its standing vector, as a flown FH leaves it; returns it, true.</summary>
    private static TrueHeading AssignPresentHeading(AircraftState ac)
    {
        ac.Targets.AssignedMagneticHeading = ac.TrueHeading.ToMagnetic(ac.Declination);
        ac.Targets.TargetTrueHeading = ac.TrueHeading;
        return ac.TrueHeading;
    }

    /// <summary>
    /// The visual join holds the vector: the intercept phase is built, and the aircraft keeps the vector every second until
    /// that phase turns it onto the final.
    /// </summary>
    private static void AssertHeldUntilTheIntercept(SimulationEngine engine, AircraftState ac, TrueHeading vector)
    {
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(Phases(ac)[0]);
        Assert.True(intercept.VisualJoin);
        Assert.IsType<FinalApproachPhase>(Phases(ac)[1]);
        for (int i = 0; (i < 600) && (ac.Phases?.CurrentPhase is InterceptCoursePhase); i++)
        {
            Assert.True(ac.TrueHeading.AbsAngleTo(vector) < 1.0, $"{i}s: heading {ac.TrueHeading.Degrees:F1}, vector {vector.Degrees:F1}");
            engine.TickOneSecond();
        }

        Assert.IsType<FinalApproachPhase>(ac.Phases?.CurrentPhase);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }
}
