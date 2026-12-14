using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// CAPP and JAPP enter the approach at the first approach fix on the aircraft's own route (AIM 5-4-6.a/b), never back at
/// the transition's first fix; a CFIX issued before the clearance stays binding at its fix (7110.65 4-8-1.b.2, AIM
/// 5-4-7.f); a transition coding the same fix twice yields it once; a CAPP to the IAF anchoring a hold-in-lieu flies one
/// circuit on reaching it, a straight-in clearance or a radar vector to final none (AIM 5-4-9.a).
/// </summary>
public class CappJappEntryAndCrossingTests(ITestOutputHelper output)
{
    [Fact]
    public void Capp_CrossingAtKlide_IsFlownNearTheAltitude()
    {
        AircraftState aircraft = N71mb();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(250);
        SimulationEngine engine = NewEngine("KSJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX KLIDE 40");
        Send(engine, aircraft, "CAPP");

        ApproachFix klide = Assert.Single(NavFixes(aircraft), f => f.Name == "KLIDE");
        Assert.Equal(CifpAltitudeRestrictionType.At, klide.Altitude?.Type);
        Assert.Equal(4000, klide.Altitude?.Altitude1Ft);

        ApproachNavigationPhase nav = Assert.Single(
            aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>(),
            n => n.Fixes.Any(f => f.Name == "KLIDE")
        );
        int klideIndex = nav.Fixes.Select(f => f.Name).ToList().IndexOf("KLIDE");
        double lowest = aircraft.Altitude;
        double? atKlide = null;
        for (int t = 0; (t < 1800) && (atKlide is null); t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
            if (nav.CurrentFixIndex > klideIndex)
            {
                atKlide = aircraft.Altitude;
            }
        }

        Assert.True(atKlide is not null, "the aircraft never sequenced KLIDE");
        Assert.True(lowest >= 3990, $"descended to {lowest:F0} ft before KLIDE, below the 4,000 crossing");
        Assert.True(atKlide <= 4300, $"crossed KLIDE at {atKlide:F0} ft, not at the 4,000 crossing");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Japp_AfterCfixAtIaf_EntersAtThatIaf(bool pastKlide)
    {
        AircraftState aircraft = N71mb();
        if (pastKlide)
        {
            (double Lat, double Lon) klide = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("KLIDE"));
            (double Lat, double Lon) zulup = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZULUP"));
            // Two miles past KLIDE toward ZULUP and heading for it: ZULUP is the nearest IAF/IF ahead, KLIDE behind.
            var klidePos = new LatLon(klide.Lat, klide.Lon);
            var zulupPos = new LatLon(zulup.Lat, zulup.Lon);
            aircraft.Position = GeoMath.ProjectPoint(klidePos, new TrueHeading(GeoMath.BearingTo(klidePos, zulupPos)), 2.0);
            aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, zulupPos));
            double bearingToKlide = GeoMath.BearingTo(aircraft.Position, new LatLon(klide.Lat, klide.Lon));
            Assert.True(aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingToKlide)) > 90, "fixture: KLIDE is behind the aircraft");
        }

        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CFIX KLIDE 40", ctx);
        Dispatch(aircraft, "JAPP I30L", ctx);

        Assert.Equal("KLIDE", NavFixes(aircraft)[0].Name);
    }

    [Fact]
    public void Capp_OnRouteToMidTransitionFix_EntersAtThatFix()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED 026, CAPP");

        List<ApproachFix> fixes = NavFixes(aircraft);
        AssertEntersAtZebedOnce(fixes);
        Assert.Equal(CifpAltitudeRestrictionType.At, fixes[0].Altitude?.Type);
        Assert.Equal(2600, fixes[0].Altitude?.Altitude1Ft);
        AssertOneCircuitAtZebedBeforeMinck(aircraft);

        TickUntil(engine, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        double fromZebedNm = GeoMath.DistanceNm(aircraft.Position, new LatLon(zebed.Lat, zebed.Lon));
        Assert.True(fromZebedNm <= 1.0, $"the hold began {fromZebedNm:F1} nm from ZEBED, not on reaching it");
    }

    [Fact]
    public void Capp_DctThenCapp_SameEntryAndOneCircuit()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "DCT ZEBED");
        engine.TickOneSecond();
        Send(engine, aircraft, "CAPP");

        AssertEntersAtZebedOnce(NavFixes(aircraft));
        AssertOneCircuitAtZebedBeforeMinck(aircraft);
    }

    [Fact]
    public void Cappsi_ToTheHilptIaf_FliesNoCircuit()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "DCT ZEBED");
        engine.TickOneSecond();
        Send(engine, aircraft, "CAPPSI I10R");

        AssertEntersAtZebedOnce(NavFixes(aircraft));
        Assert.Empty(aircraft.Phases!.Phases.OfType<HoldingPatternPhase>());
    }

    [Fact]
    public void Capp_OnAHeadingInterceptingFinal_FliesNoCircuit()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        // Six miles outside ZEBED on the extended final (097.7 magnetic, 110.7 true), the aircraft eight miles north of it.
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(0), 8.0);
        aircraft.TrueHeading = new TrueHeading(173);
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(160);
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CAPP I10R", ctx);

        Assert.NotNull(aircraft.Phases);
        Assert.Single(aircraft.Phases.Phases.OfType<InterceptCoursePhase>());
        Assert.Empty(aircraft.Phases.Phases.OfType<HoldingPatternPhase>());
    }

    /// <summary>
    /// A CAPP on a 30-degree vector eight miles short of the final, which reaches the localizer more than three minutes after
    /// the clearance, is flown to the capture: the intercept gives up only on a vector that is not closing on the course.
    /// </summary>
    [Fact]
    public void Capp_OnALegalVectorFarFromTheFinal_CapturesTheLocalizer()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Targets.NavigationRoute.Clear();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        // Heading 130 magnetic, 30 degrees off runway 10, eight miles along it short of the final.
        var vector = new MagneticHeading(130);
        aircraft.Targets.AssignedMagneticHeading = vector;
        aircraft.TrueHeading = vector.ToTrue(aircraft.Declination);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(aircraft.TrueHeading.Degrees + 180), 8.0);
        Send(engine, aircraft, "CAPP I10R");
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);

        TickUntil(engine, () => intercept.Status != PhaseStatus.Active, 900);

        Assert.Equal(PhaseStatus.Completed, intercept.Status);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// YAAT-3223: a CAPP on a 60-degree vector (160 magnetic onto runway 10) is a usable vector: it joins the final at its cut
    /// rather than busting through, and the intercept completes.
    /// </summary>
    [Fact]
    public void Capp_VectoredSixtyDegreeCut_JoinsTheFinal()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(0), 8.0);
        aircraft.TrueHeading = new TrueHeading(173);
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(160);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);

        Send(engine, aircraft, "CAPP I10R");

        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, () => intercept.Status != PhaseStatus.Active, 900);
        Assert.Equal(PhaseStatus.Completed, intercept.Status);
    }

    /// <summary>
    /// YAAT-3223: a CAPP on a 60-degree vector far from the approach gate is issued past TBL 5-9-1's 30-degree row (7110.65
    /// 5-9-2), so the instructor is advised once, at the issue.
    /// </summary>
    [Fact]
    public void Capp_VectoredSixtyDegreeCut_AdvisesTheInstructorAtIssue()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnASixtyDegreeVector();

        Send(engine, aircraft, "CAPP I10R");

        string advisory = Assert.Single(aircraft.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        Assert.Contains("exceeds 7110.65 5-9-2 TBL 5-9-1 maximum 30°", advisory, StringComparison.Ordinal);
    }

    /// <summary>
    /// YAAT-3223: a vectored CAPP cutting the final at 60 degrees starts its turn at the 30-degree turn's lead (TurnShape.CappedInterceptLeadNm),
    /// so it goes through the course by R (cos 30 - cos theta), R the turn radius at the capture, and corrects back. The pilot says so
    /// once only when that overshoot passes full-scale deflection (FinalApproachPhase.OvershootReportThresholdFt) where it peaks.
    /// </summary>
    [Fact]
    public void Capp_VectoredSixtyDegreeCut_OvershootsByTheCappedLeadGeometry()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnASixtyDegreeVector();

        Send(engine, aircraft, "CAPP I10R");
        JoinFlown join = FlyTheVectoredJoin(engine, aircraft);
        output.WriteLine(
            $"A: peak {join.PeakFarSideFt:F0} ft, O {join.PredictedOvershootFt:F0} ft, ratio {join.PeakFarSideFt / join.PredictedOvershootFt:F2}"
        );

        Assert.True(
            (join.PeakFarSideFt >= 0.8 * join.PredictedOvershootFt) && (join.PeakFarSideFt <= 1.2 * join.PredictedOvershootFt),
            $"peak far-side offset {join.PeakFarSideFt:F0} ft, predicted {join.PredictedOvershootFt:F0} ft"
        );
        Assert.Equal(join.PeakFarSideFt > join.PeakFullScaleFt ? 1 : 0, join.Reports);
    }

    /// <summary>
    /// YAAT-3223: a vectored CAPP cutting the final at 60 degrees starts its turn where TurnShape.CappedInterceptLeadNm puts it,
    /// within one physics sub-tick's travel, not at the 0.15 nm "already on course" band that a slow aircraft's capped lead
    /// lies inside.
    /// </summary>
    [Fact]
    public void Capp_VectoredSixtyDegreeCut_CapturesAtTheCappedLead()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnASixtyDegreeVector();
        Send(engine, aircraft, "CAPP I10R");
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        var threshold = new LatLon(intercept.ThresholdLat, intercept.ThresholdLon);
        TrueHeading course = intercept.FinalApproachCourse;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double turnRate = AircraftPerformance.TurnRate(aircraft.AircraftType, category);
        TurnModel turnModel = engine.Scenario!.TurnModel;
        double crossTrackFt = double.NaN;
        double stepFt = double.NaN;
        double leadFt = double.NaN;

        AircraftState? captured = SubTickDriver.TickSubTicksUntil(
            engine,
            aircraft.Callsign,
            ac => ac.Phases?.CurrentPhase is FinalApproachPhase,
            600,
            ac =>
            {
                if (ac.Phases?.CurrentPhase is not InterceptCoursePhase)
                {
                    return;
                }

                double nowFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, course)) * GeoMath.FeetPerNm;
                stepFt = crossTrackFt - nowFt;
                crossTrackFt = nowFt;
                var turn = TurnLeadInput.Of(ac, ac.TrueHeading.SignedAngleTo(course), turnRate, category, turnModel);
                leadFt = TurnShape.CappedInterceptLeadNm(turn, 30.0) * GeoMath.FeetPerNm;
            }
        );

        Assert.NotNull(captured);
        Assert.True(
            (crossTrackFt <= leadFt) && (crossTrackFt > leadFt - stepFt),
            $"captured {crossTrackFt:F0} ft off the course; capped lead {leadFt:F0} ft, one sub-tick closes {stepFt:F0} ft"
        );
    }

    /// <summary>
    /// YAAT-3223: a 737 at 210 kt on a vector cutting the final at 85 degrees takes the vectored chain (the instructor is
    /// advised), overshoots by about R (cos 30 - cos 85), well past full scale, and the pilot reports it once.
    /// </summary>
    [Fact]
    public void Capp_VectoredEightyFiveDegreeCutJet_ReportsTheOvershootOnce()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnAnEightyFiveDegreeVectorJet();

        Send(engine, aircraft, "CAPP I10R");
        Assert.Single(aircraft.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        JoinFlown join = FlyTheVectoredJoin(engine, aircraft);
        output.WriteLine(
            $"B: peak {join.PeakFarSideFt:F0} ft, O {join.PredictedOvershootFt:F0} ft, ratio {join.PeakFarSideFt / join.PredictedOvershootFt:F2}"
        );

        Assert.True(
            join.PeakFarSideFt >= 0.8 * join.PredictedOvershootFt,
            $"peak far-side offset {join.PeakFarSideFt:F0} ft, predicted {join.PredictedOvershootFt:F0} ft"
        );
        Assert.Equal(1, join.Reports);
    }

    /// <summary>
    /// YAAT-3223: a CAPP on a 30-degree vector more than two miles from the approach gate is within TBL 5-9-1: no advisory,
    /// and its join does not overshoot past full scale, so the pilot reports nothing.
    /// </summary>
    [Fact]
    public void Capp_ThirtyDegreeVector_NoAdvisoryNoReport()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnAVectorFarFromTheFinal();
        var heard = new List<string>();
        SubscribeToPilotReports(engine, (_, text) => heard.Add(text));

        Send(engine, aircraft, "CAPP I10R");

        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        TickThroughTheFinal(engine, aircraft);
        Assert.DoesNotContain(heard, h => h.Contains(OvershootReport, StringComparison.Ordinal));
    }

    /// <summary>
    /// YAAT-3223: a JLOC on the same 60-degree vector joins at its cut too, but only the vectored CAPP reports the overshoot.
    /// </summary>
    [Fact]
    public void Jloc_SixtyDegreeVector_ReportsNoOvershoot()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnASixtyDegreeVector();
        var heard = new List<string>();
        SubscribeToPilotReports(engine, (_, text) => heard.Add(text));

        Send(engine, aircraft, "JLOC 10R");

        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        TickThroughTheFinal(engine, aircraft);
        Assert.DoesNotContain(heard, h => h.Contains(OvershootReport, StringComparison.Ordinal));
    }

    /// <summary>
    /// YAAT-3223: the vectored join's report flag and the final's overshoot latch survive a snapshot; a snapshot made before
    /// the fields reads none of them.
    /// </summary>
    [Fact]
    public void OvershootReportFields_RoundTripThroughTheSnapshot()
    {
        InterceptCoursePhase Intercept(bool reports) =>
            new()
            {
                FinalApproachCourse = new TrueHeading(110.7),
                ThresholdLat = 36.59,
                ThresholdLon = -121.86,
                AssignedInterceptHeading = new MagneticHeading(160),
                RelaxedJoin = true,
                ReportsOvershoot = reports,
            };
        InterceptCoursePhaseDto vectored = RoundTrip<InterceptCoursePhaseDto>(Intercept(true).ToSnapshot());
        Assert.True(vectored.ReportsOvershoot);
        Assert.True(InterceptCoursePhase.FromSnapshot(vectored).ReportsOvershoot);
        InterceptCoursePhaseDto older = RoundTrip<InterceptCoursePhaseDto>(Intercept(false).ToSnapshot());
        Assert.Null(older.ReportsOvershoot);
        Assert.False(InterceptCoursePhase.FromSnapshot(older).ReportsOvershoot);

        var armed = new FinalApproachPhase();
        armed.ArmOvershootReport(-1);
        string armedJson = JsonSerializer.Serialize<PhaseDto>(armed.ToSnapshot(), RecordingJsonOptions.Default);
        JsonObject node = Assert.IsType<JsonObject>(JsonNode.Parse(armedJson));
        string sideKey = node.Select(p => p.Key).Single(k => k.Equals("OvershootReportFromSide", StringComparison.OrdinalIgnoreCase));
        string Cased(string name) => char.IsLower(sideKey[0]) ? char.ToLowerInvariant(name[0]) + name[1..] : name;
        node[Cased("OvershootCrossed")] = true;
        node[Cased("OvershootReported")] = true;
        FinalApproachPhaseDto latched = Assert.IsType<FinalApproachPhaseDto>(
            JsonSerializer.Deserialize<PhaseDto>(node.ToJsonString(), RecordingJsonOptions.Default)
        );
        FinalApproachPhaseDto restored = Assert.IsType<FinalApproachPhaseDto>(FinalApproachPhase.FromSnapshot(latched).ToSnapshot());
        Assert.Equal(-1, restored.OvershootReportFromSide);
        Assert.True(restored.OvershootCrossed);
        Assert.True(restored.OvershootReported);

        FinalApproachPhaseDto plain = RoundTrip<FinalApproachPhaseDto>(new FinalApproachPhase().ToSnapshot());
        Assert.Null(plain.OvershootReportFromSide);
        FinalApproachPhaseDto plainRestored = Assert.IsType<FinalApproachPhaseDto>(FinalApproachPhase.FromSnapshot(plain).ToSnapshot());
        Assert.Null(plainRestored.OvershootReportFromSide);
        Assert.Null(plainRestored.OvershootCrossed);
        Assert.Null(plainRestored.OvershootReported);
    }

    /// <summary>
    /// YAAT-3223: a CAPP on a 25-degree vector meeting the final less than two miles outside the approach gate exceeds TBL 5-9-1's
    /// 20-degree close-in row, so the instructor is advised, but a cut of 30 degrees or less is not a capped join: the advisory
    /// does not expect an overshoot. The 60-degree cut's advisory does.
    /// </summary>
    [Fact]
    public void Capp_TwentyFiveDegreeCutNearTheGate_AdvisesWithoutExpectingAnOvershoot()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnATwentyFiveDegreeVectorNearTheGate();

        Send(engine, aircraft, "CAPP I10R");

        string advisory = Assert.Single(aircraft.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        Assert.Contains("exceeds 7110.65 5-9-2 TBL 5-9-1 maximum 20°", advisory, StringComparison.Ordinal);
        Assert.EndsWith("maximum 20°", advisory, StringComparison.Ordinal);

        (SimulationEngine steepEngine, AircraftState steep) = OnASixtyDegreeVector();
        Send(steepEngine, steep, "CAPP I10R");
        string steepAdvisory = Assert.Single(steep.PendingWarnings, w => w.StartsWith("CAPP ", StringComparison.Ordinal));
        Assert.EndsWith(" — expect overshoot", steepAdvisory, StringComparison.Ordinal);
    }

    /// <summary>
    /// YAAT-3223: a back course's localizer antenna is not at the far end of the landing runway, so its overshoot threshold uses
    /// the fallback half-angle.
    /// </summary>
    [Fact]
    public void OvershootReportThreshold_BackCourse_UsesTheFallbackHalfAngle()
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("MRY", "10R") ?? throw new InvalidOperationException("KMRY 10R missing");
        const double fromAntennaFt = 30000.0;

        double thresholdFt = FinalApproachPhase.OvershootReportThresholdFt(runway, fromAntennaFt, "B28L");

        Assert.Equal(fromAntennaFt * Math.Tan(FinalApproachPhase.DefaultFullScaleHalfAngleDeg * Math.PI / 180.0), thresholdFt, 6);
    }

    /// <summary>
    /// YAAT-3223: a sidestep or retarget moves the final's anchor, so it ends the armed join's overshoot report.
    /// </summary>
    [Fact]
    public void RetargetRunway_DisarmsTheOvershootReport()
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("MRY", "10R") ?? throw new InvalidOperationException("KMRY 10R missing");
        var phase = new FinalApproachPhase();
        phase.ArmOvershootReport(-1);

        phase.RetargetRunway(runway, null, 3.0, null, "10L");

        FinalApproachPhaseDto dto = Assert.IsType<FinalApproachPhaseDto>(phase.ToSnapshot());
        Assert.Null(dto.OvershootReportFromSide);
    }

    private static T RoundTrip<T>(PhaseDto dto)
        where T : PhaseDto =>
        Assert.IsType<T>(
            JsonSerializer.Deserialize<PhaseDto>(JsonSerializer.Serialize(dto, RecordingJsonOptions.Default), RecordingJsonOptions.Default)
        );

    private const string OvershootReport = "went through the localizer, correcting back";

    /// <summary>
    /// N739TW on a vector cutting the KMRY 10R final at 25 degrees, four miles north of it, meeting it one mile outside the
    /// approach gate.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnATwentyFiveDegreeVectorNearTheGate()
    {
        CifpApproachProcedure procedure = KmryI10r();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        RunwayInfo runway = navDb.GetRunway("MRY", "10R") ?? throw new InvalidOperationException("KMRY 10R missing");
        FinalApproachCourseResult fac = FinalApproachCourseExtractor.Extract(procedure, runway, navDb);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Targets.NavigationRoute.Clear();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        double displacementNm = LandingThreshold.DisplacementFt(runway, aircraft.Ground.Layout) / GeoMath.FeetPerNm;
        double gateNm = ApproachGateDatabase.GetMinInterceptDistanceNm(runway.AirportId, runway.Designator, displacementNm) - 2.0;
        LatLon threshold = LandingThreshold.Resolve(runway, aircraft.Ground.Layout);
        LatLon meet = GeoMath.ProjectPoint(threshold, fac.Course.ToReciprocal(), gateNm + 1.0);
        var heading = new TrueHeading(fac.Course.Degrees + 25.0);
        aircraft.Position = GeoMath.ProjectPoint(meet, heading.ToReciprocal(), 4.0 / Math.Sin(25.0 * Math.PI / 180.0));
        aircraft.TrueHeading = heading;
        aircraft.Targets.AssignedMagneticHeading = heading.ToMagnetic(aircraft.Declination);
        return (engine, aircraft);
    }

    /// <summary>N739TW eight miles north of the final, on a 160 vector: 60 degrees off runway 10.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnASixtyDegreeVector()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(0), 8.0);
        aircraft.TrueHeading = new TrueHeading(173);
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(160);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }

    /// <summary>
    /// SWA3223, a 737 four miles north of the KMRY 10R final at 210 kt groundspeed, on a vector cutting the final course at 85
    /// degrees that meets it ten miles from the threshold.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnAnEightyFiveDegreeVectorJet()
    {
        CifpApproachProcedure procedure = KmryI10r();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        RunwayInfo runway = navDb.GetRunway("MRY", "10R") ?? throw new InvalidOperationException("KMRY 10R missing");
        FinalApproachCourseResult fac = FinalApproachCourseExtractor.Extract(procedure, runway, navDb);
        LatLon meet = GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), fac.Course.ToReciprocal(), 10.0);
        var heading = new TrueHeading(fac.Course.Degrees + 85.0);
        LatLon start = GeoMath.ProjectPoint(meet, heading.ToReciprocal(), 4.0 / Math.Sin(85.0 * Math.PI / 180.0));
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Callsign = "SWA3223";
        aircraft.AircraftType = "B738";
        aircraft.Targets.NavigationRoute.Clear();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        aircraft.Position = start;
        aircraft.TrueHeading = heading;
        aircraft.Targets.AssignedMagneticHeading = heading.ToMagnetic(aircraft.Declination);
        aircraft.IndicatedAirspeed = WindInterpolator.TasToIas(210.0, aircraft.Altitude);
        aircraft.Targets.TargetSpeed = aircraft.IndicatedAirspeed;
        return (engine, aircraft);
    }

    /// <summary>
    /// What a vectored join flew after its capture: the farthest offset on the far side of the course, full-scale deflection
    /// where it peaked, the overshoot the capped lead predicts, and how many times the pilot reported going through.
    /// </summary>
    private sealed record JoinFlown(double PeakFarSideFt, double PeakFullScaleFt, double PredictedOvershootFt, int Reports);

    /// <summary>
    /// Ticks a CAPP's intercept through its capture and the final. The predicted overshoot is R (cos 30 - cos theta), R the turn
    /// radius at the capture tick's groundspeed and turn rate and theta its cut.
    /// </summary>
    private static JoinFlown FlyTheVectoredJoin(SimulationEngine engine, AircraftState aircraft)
    {
        var reportTicks = new HashSet<int>();
        int tick = 0;
        SubscribeToPilotReports(
            engine,
            (callsign, text) =>
            {
                if ((callsign == aircraft.Callsign) && text.Contains(OvershootReport, StringComparison.Ordinal))
                {
                    reportTicks.Add(tick);
                }
            }
        );
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        RunwayInfo runway = aircraft.Phases?.AssignedRunway ?? throw new InvalidOperationException("no assigned runway");
        var threshold = new LatLon(intercept.ThresholdLat, intercept.ThresholdLon);
        var antenna = new LatLon(runway.EndLatitude, runway.EndLongitude);
        TrueHeading course = intercept.FinalApproachCourse;
        double fromSide = Math.Sign(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, course));
        double turnRate = AircraftPerformance.TurnRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        double? predictedFt = null;
        double peakFt = 0.0;
        double peakFullScaleFt = 0.0;
        for (; (tick < 900) && (aircraft.Phases?.CurrentPhase is InterceptCoursePhase or FinalApproachPhase); tick++)
        {
            bool intercepting = aircraft.Phases?.CurrentPhase is InterceptCoursePhase;
            double cutRad = aircraft.TrueHeading.AbsAngleTo(course) * Math.PI / 180.0;
            double groundSpeedKt = aircraft.GroundSpeed;
            engine.TickOneSecond();
            if (intercepting && (aircraft.Phases?.CurrentPhase is FinalApproachPhase))
            {
                double radiusFt = TurnShape.RadiusNm(groundSpeedKt, turnRate) * GeoMath.FeetPerNm;
                predictedFt = radiusFt * (Math.Cos(30.0 * Math.PI / 180.0) - Math.Cos(cutRad));
            }

            double farFt = -fromSide * GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, course) * GeoMath.FeetPerNm;
            if ((predictedFt is not null) && (farFt > peakFt))
            {
                peakFt = farFt;
                double fromAntennaFt = GeoMath.DistanceNm(aircraft.Position, antenna) * GeoMath.FeetPerNm;
                peakFullScaleFt = FinalApproachPhase.OvershootReportThresholdFt(runway, fromAntennaFt, hasLocalizer: true);
            }
        }

        double predicted =
            predictedFt ?? throw new InvalidOperationException($"never captured in {tick} s (ended in {aircraft.Phases?.CurrentPhase?.Name})");
        return new JoinFlown(peakFt, peakFullScaleFt, predicted, reportTicks.Count);
    }

    /// <summary>Every channel a pilot report reaches: a warning, pilot speech (its RPO text) and a terminal line.</summary>
    private static void SubscribeToPilotReports(SimulationEngine engine, Action<string, string> heard)
    {
        engine.WarningEmitted += (callsign, warning) => heard(callsign, warning);
        engine.PilotSpeechEmitted += (callsign, speech) => heard(callsign, speech.TerminalForRpo);
        engine.TerminalEntryEmitted += entry => heard(entry.Callsign, entry.Message);
    }

    /// <summary>Ticks while the aircraft intercepts and flies the final, at most fifteen minutes.</summary>
    private static void TickThroughTheFinal(SimulationEngine engine, AircraftState aircraft)
    {
        for (int t = 0; (t < 900) && (aircraft.Phases?.CurrentPhase is InterceptCoursePhase or FinalApproachPhase); t++)
        {
            engine.TickOneSecond();
        }
    }

    /// <summary>
    /// A PTAC onto a vector eight miles short of the final times its intercept by the vector: longer than the default.
    /// </summary>
    [Fact]
    public void Ptac_OnAVectorFarFromTheFinal_PredictsTheInterceptTimeout()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnAVectorFarFromTheFinal();
        Send(engine, aircraft, "PTAC 130 040 I10R");

        AssertPredictedTimeout(aircraft);
    }

    /// <summary>
    /// A JLOC on a vector eight miles short of the final times its join by the vector: longer than the default.
    /// </summary>
    [Fact]
    public void Jloc_OnAVectorFarFromTheFinal_PredictsTheInterceptTimeout()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnAVectorFarFromTheFinal();
        Send(engine, aircraft, "JLOC 10R");

        AssertPredictedTimeout(aircraft);
    }

    /// <summary>N739TW on a 130 vector, 30 degrees off runway 10, eight miles along it short of the final.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnAVectorFarFromTheFinal()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Targets.NavigationRoute.Clear();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        var vector = new MagneticHeading(130);
        aircraft.Targets.AssignedMagneticHeading = vector;
        aircraft.TrueHeading = vector.ToTrue(aircraft.Declination);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(aircraft.TrueHeading.Degrees + 180), 8.0);
        return (engine, aircraft);
    }

    /// <summary>
    /// The intercept's timeout is the predicted eight miles at about 100 kt plus its margin: well over the default, well
    /// under ten minutes.
    /// </summary>
    private static void AssertPredictedTimeout(AircraftState aircraft)
    {
        InterceptCoursePhase intercept = Assert.Single(aircraft.Phases!.Phases.OfType<InterceptCoursePhase>());
        Assert.InRange(intercept.TimeoutSeconds, InterceptCoursePhase.DefaultTimeoutSeconds + 60.0, 600.0);
    }

    /// <summary>
    /// YAAT-3134: a CAPP on a usable vector, one meeting the final at 90 degrees or less, holds the vector to the final even with
    /// the route to ZEBED still in the FMS, so it builds neither a procedure turn nor the hold-in-lieu at ZEBED (AIM 5-4-9.a).
    /// </summary>
    [Fact]
    public void Capp_OnAUsableVectorWithARoute_BuildsNoProcedureTurnOrHoldInLieu()
    {
        AircraftState aircraft = VectoredNorthOfTheFinal();
        Assert.NotEmpty(aircraft.Targets.NavigationRoute);
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CAPP I10R", ctx);

        Assert.NotNull(aircraft.Phases);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.Phases[0]);
        Assert.Empty(aircraft.Phases.Phases.OfType<ProcedureTurnPhase>());
        Assert.Empty(aircraft.Phases.Phases.OfType<HoldingPatternPhase>());
    }

    /// <summary>
    /// A CAPP direct to the course-reversal fix on a vector still flies the course reversal (AIM 5-4-6.h.4, h.6): the DCT
    /// takes the aircraft off the vector.
    /// </summary>
    [Fact]
    public void Capp_DctToThePtAnchorOnAVector_StillFliesTheCourseReversal()
    {
        AircraftState aircraft = VectoredNorthOfTheFinal();
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CAPP DCT ZEBED I10R", ctx);

        Assert.NotNull(aircraft.Phases);
        Assert.Contains(aircraft.Phases.Phases, p => p is ProcedureTurnPhase or HoldingPatternPhase);
    }

    [Fact]
    public void BuildApproachFixesWithTransition_I10R_HasNoAdjacentDuplicateFix()
    {
        CifpApproachProcedure procedure = KmryI10r();
        List<ApproachFix> fixes = ApproachCommandHandler.BuildApproachFixesWithTransition(procedure.Transitions["SNS"], procedure);

        Assert.Equal(["SNS", "ZEBED", "MINCK"], fixes.Select(f => f.Name));
        ApproachFix zebed = fixes[1];
        Assert.False(zebed.IsFlyOver, "ZEBED's TF-leg fly-over flag codes only the hold-in-lieu entry, which is not a fly-over of ZEBED itself");
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, zebed.Altitude?.Type);
        Assert.Equal(3600, zebed.Altitude?.Altitude1Ft);
    }

    [Fact]
    public void Capp_HoldInLieu_DescendsToTheHoldAltitude_ThenLeavesInbound()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");

        HoldFlown flown = FlyTheHold(engine, aircraft);

        Assert.True(flown.AtHoldStartFt >= 3590, $"reached ZEBED at {flown.AtHoldStartFt:F0} ft, below the feeder's 3,600");
        Assert.True(flown.LowestFt >= 2590, $"descended to {flown.LowestFt:F0} ft before ZEBED inbound, below the hold's 2,600");
        Assert.True(Math.Abs(flown.AtHoldEndFt - 2600) <= 100, $"left the hold at {flown.AtHoldEndFt:F0} ft, not at the hold's 2,600");
        ApproachNavigationPhase after = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Contains(after.Fixes, f => f.Name == "MINCK");
        Assert.True(
            aircraft.TrueHeading.AbsAngleTo(new TrueHeading(flown.InboundCourse)) <= 30,
            $"left the hold on {aircraft.TrueHeading.Degrees:F0}, not inbound {flown.InboundCourse}"
        );
    }

    [Fact]
    public void Capp_CfixAtTheHoldFix_CrossesAtTheCfixThenHoldsAtTheHoldAltitude()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED 030, CAPP");

        HoldFlown flown = FlyTheHold(engine, aircraft);

        AssertCrossedZebedAt3000(flown);
        AssertHeldAt2600(flown);
        Assert.True(flown.HoldLowestFt >= 2590, $"descended to {flown.HoldLowestFt:F0} ft in the hold, below its 2,600 minimum");
    }

    [Fact]
    public void Capp_CfixAtOrAboveBelowTheHoldMinimum_ClimbsToTheHoldAltitude()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED A020, CAPP");

        HoldFlown flown = FlyTheHold(engine, aircraft);

        Assert.True(flown.AtHoldStartFt >= 1990, $"reached ZEBED at {flown.AtHoldStartFt:F0} ft, below the 2,000 crossing");
        double floor = Math.Min(flown.AtHoldStartFt, 2600) - 10;
        Assert.True(flown.HoldLowestFt >= floor, $"descended to {flown.HoldLowestFt:F0} ft in the hold, below its 2,600 minimum");
        AssertHeldAt2600(flown);
    }

    [Fact]
    public void Capp_CfixAtOrBelowAboveTheHoldMinimum_NeverClimbsInTheHold()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED B050, CAPP");

        HoldFlown flown = FlyTheHold(engine, aircraft);

        Assert.True(
            flown.HoldHighestFt <= 2700,
            $"climbed to {flown.HoldHighestFt:F0} ft in the hold, toward the 5,000 ceiling rather than the hold's 2,600"
        );
        AssertHeldAt2600(flown);
    }

    [Fact]
    public void Capp_DctCfixAtTheHoldFix_CrossesAtTheCrossingThenHoldsAtTheHoldAltitude()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP DCT ZEBED CFIX 030 I10R");

        ApproachFix zebed = NavFixes(aircraft)[0];
        Assert.Equal("ZEBED", zebed.Name);
        Assert.Equal(CifpAltitudeRestrictionType.At, zebed.Altitude?.Type);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, zebed.Altitude?.Source);
        Assert.Equal(3000, zebed.Altitude?.Altitude1Ft);

        HoldFlown flown = FlyTheHold(engine, aircraft);

        AssertCrossedZebedAt3000(flown);
        AssertHeldAt2600(flown);
    }

    [Fact]
    public void Capp_QueuedWithItsCfixSpeed_FiredAfterAnotherTransmission_CarriesTheSpeed()
    {
        AircraftState aircraft = N739twBeforeSns();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "AT SNS CFIX ZEBED 030 90, CAPP I10R");
        engine.TickOneSecond();
        Send(engine, aircraft, "SQ 4321");

        TickUntil(engine, () => aircraft.Phases?.ActiveApproach is not null, 900);

        ApproachFix zebed = Assert.Single(NavFixes(aircraft), f => f.Name == "ZEBED");
        Assert.Equal(3000, zebed.Altitude?.Altitude1Ft);
        Assert.Equal(90, zebed.SpeedKts);
    }

    [Fact]
    public void HoldInLieu_MidHoldSnapshot_KeepsTheHoldAltitude()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        TickUntil(engine, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        string json = JsonSerializer.Serialize<PhaseDto>(hold.ToSnapshot(), RecordingJsonOptions.Default);
        HoldingPatternPhaseDto dto = Assert.IsType<HoldingPatternPhaseDto>(JsonSerializer.Deserialize<PhaseDto>(json, RecordingJsonOptions.Default));

        Assert.Equal(2600, HoldingPatternPhase.FromSnapshot(dto).HoldAltitudeFt);
        HoldingPatternPhase plain = new()
        {
            FixName = "ZEBED",
            FixLat = hold.FixLat,
            FixLon = hold.FixLon,
            InboundCourse = hold.InboundCourse,
            LegLength = 1.0,
            IsMinuteBased = true,
            Direction = TurnDirection.Right,
        };
        string plainJson = JsonSerializer.Serialize<PhaseDto>(plain.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("HoldAltitudeFt", plainJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Capp_DmInTheHold_IsFlownOverTheHoldAltitude()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");

        HoldFlown flown = FlyTheHold(engine, aircraft, () => Send(engine, aircraft, "DM 030"));

        Assert.True(flown.HoldLowestFt >= 2950, $"descended to {flown.HoldLowestFt:F0} ft in the hold, below the assigned 3,000");
        Assert.True(Math.Abs(flown.AtHoldEndFt - 3000) <= 100, $"left the hold at {flown.AtHoldEndFt:F0} ft, not at the assigned 3,000");
    }

    [Fact]
    public void Japp_WithSnsAhead_FliesSnsThenHoldsAtZebed()
    {
        AircraftState aircraft = N739twBeforeSns();
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "JAPP I10R");

        Assert.Equal(["SNS", "ZEBED", "MINCK"], NavFixes(aircraft).Select(f => f.Name));
        List<Phase> phases = [.. aircraft.Phases!.Phases];
        int snsIndex = phases.FindIndex(p => p is ApproachNavigationPhase nav && nav.Fixes.Any(f => f.Name == "SNS"));
        int holdIndex = phases.FindIndex(p => p is HoldingPatternPhase);
        Assert.True((snsIndex >= 0) && (snsIndex < holdIndex), "SNS is not flown before the hold at ZEBED");
        AssertOneCircuitAtZebedBeforeMinck(aircraft);

        HoldFlown flown = FlyTheHold(engine, aircraft);

        Assert.True(flown.AtHoldStartFt >= 3590, $"reached ZEBED at {flown.AtHoldStartFt:F0} ft, below the feeder's 3,600");
    }

    [Fact]
    public void Japp_CfixAtTheHoldFix_IsFlown()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED 030");
        engine.TickOneSecond();
        Send(engine, aircraft, "JAPP I10R");

        List<Phase> phases = [.. aircraft.Phases!.Phases];
        int holdIndex = phases.FindIndex(p => p is HoldingPatternPhase);
        int zebedIndex = phases.FindIndex(p => p is ApproachNavigationPhase nav && nav.Fixes.Any(f => f.Name == "ZEBED"));
        Assert.True((zebedIndex >= 0) && (zebedIndex < holdIndex), "ZEBED's crossing is not flown on the way to the hold");
        ApproachFix zebed = ((ApproachNavigationPhase)phases[zebedIndex]).Fixes.Single(f => f.Name == "ZEBED");
        Assert.Equal(CifpAltitudeRestrictionType.At, zebed.Altitude?.Type);
        Assert.Equal(3000, zebed.Altitude?.Altitude1Ft);

        HoldFlown flown = FlyTheHold(engine, aircraft);

        AssertCrossedZebedAt3000(flown);
        AssertHeldAt2600(flown);
    }

    private static void AssertCrossedZebedAt3000(HoldFlown flown) =>
        Assert.True(
            (flown.AtHoldStartFt >= 2990) && (flown.AtHoldStartFt <= 3100),
            $"reached ZEBED at {flown.AtHoldStartFt:F0} ft, not at the 3,000 crossing"
        );

    private static void AssertHeldAt2600(HoldFlown flown) =>
        Assert.True(Math.Abs(flown.AtHoldEndFt - 2600) <= 100, $"left the hold at {flown.AtHoldEndFt:F0} ft, not at the hold's 2,600");

    [Fact]
    public void Capp_OwnDctFixOnTheApproach_TrimsToIt()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP DCT ZEBED I10R");

        Assert.Equal(["ZEBED", "MINCK"], NavFixes(aircraft).Select(f => f.Name));
        AssertOneCircuitAtZebedBeforeMinck(aircraft);
    }

    [Fact]
    public void Capp_CfixSpeedEarlierTransmission_IsNotCarried()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED 030 90");
        engine.TickOneSecond();
        Send(engine, aircraft, "CAPP");

        ApproachFix zebed = Assert.Single(NavFixes(aircraft), f => f.Name == "ZEBED");
        Assert.Equal(3000, zebed.Altitude?.Altitude1Ft);
        Assert.NotEqual(90, zebed.SpeedKts);
    }

    [Fact]
    public void Capp_CfixSpeedSameTransmission_IsCarried()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX ZEBED 030 90, CAPP");

        ApproachFix zebed = Assert.Single(NavFixes(aircraft), f => f.Name == "ZEBED");
        Assert.Equal(3000, zebed.Altitude?.Altitude1Ft);
        Assert.Equal(90, zebed.SpeedKts);
    }

    [Fact]
    public void Japp_CarriesTheCfixAltitude()
    {
        AircraftState aircraft = N71mb();
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CFIX KLIDE 40", ctx);
        Dispatch(aircraft, "JAPP I30L", ctx);

        ApproachFix klide = NavFixes(aircraft)[0];
        Assert.Equal("KLIDE", klide.Name);
        Assert.Equal(CifpAltitudeRestrictionType.At, klide.Altitude?.Type);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, klide.Altitude?.Source);
        Assert.Equal(4000, klide.Altitude?.Altitude1Ft);
    }

    [Fact]
    public void Japp_NoRouteFixOnTheApproach_EntersAtTheNearestIaf()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        aircraft.Targets.NavigationRoute.Clear();
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "JAPP I10R", ctx);

        AssertEntersAtZebedOnce(NavFixes(aircraft));
    }

    [Fact]
    public void Capp_MidTransitionRouteFixWithNoHold_EntersThere()
    {
        TestVnasData.EnsureInitialized();
        (double Lat, double Lon) boredPos = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("BORED"));
        (double Lat, double Lon) swigsPos = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("SWIGS"));
        (double Lat, double Lon) klidePos = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("KLIDE"));
        var bored = new LatLon(boredPos.Lat, boredPos.Lon);
        var swigs = new LatLon(swigsPos.Lat, swigsPos.Lon);
        AircraftState aircraft = N71mb();
        // Three miles short of SWIGS on the BORED-SWIGS leg, BORED behind.
        aircraft.Position = GeoMath.ProjectPoint(swigs, new TrueHeading(GeoMath.BearingTo(swigs, bored)), 3.0);
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, swigs));
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SWIGS", Position = swigs });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KLIDE", Position = new LatLon(klidePos.Lat, klidePos.Lon) });
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CAPP I30L", ctx);

        List<string> names =
            (aircraft.Phases?.Phases.OfType<ApproachNavigationPhase>().Any() == true)
                ? [.. NavFixes(aircraft).Select(f => f.Name)]
                : [.. aircraft.Targets.NavigationRoute.Select(t => t.Name)];
        Assert.Equal("SWIGS", names[0]);
        Assert.DoesNotContain("BORED", names);
        Assert.Empty(aircraft.Phases?.Phases.OfType<HoldingPatternPhase>() ?? []);
    }

    [Fact]
    public void Capp_CfixAtAFixNotOnTheApproach_IsNotCarried()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX OSI 050");
        engine.TickOneSecond();
        Send(engine, aircraft, "CAPP");

        List<ApproachFix> fixes = NavFixes(aircraft);
        Assert.DoesNotContain(fixes, f => f.Altitude?.Source == CifpAltitudeRestrictionSource.Atc);
        ApproachFix zebed = Assert.Single(fixes, f => f.Name == "ZEBED");
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, zebed.Altitude?.Type);
        Assert.Equal(3600, zebed.Altitude?.Altitude1Ft);
    }

    [Fact]
    public void Capp_CfixAtOrAbove_IsCarriedAsAtOrAbove()
    {
        AircraftState aircraft = N71mb();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(250);
        SimulationEngine engine = NewEngine("KSJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX KLIDE A40");
        Send(engine, aircraft, "CAPP");

        ApproachFix klide = Assert.Single(NavFixes(aircraft), f => f.Name == "KLIDE");
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, klide.Altitude?.Type);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, klide.Altitude?.Source);
        Assert.Equal(4000, klide.Altitude?.Altitude1Ft);
    }

    [Fact]
    public void Cappsi_FromTheSnsSide_IsRefusedOverNinetyDegrees()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CAPPSI I10R");

        Assert.False(result.Success, "a straight-in from the SNS side, about 156 degrees off the inbound course, was accepted");
        Assert.Contains("Unable straight-in", result.Message);
    }

    /// <summary>
    /// YAAT-3138: CAPP DCT to the FAF (STORI, not an IAF on I29RY) enters at STORI with no transition behind it and no
    /// hold-in-lieu, and joins the final.
    /// </summary>
    [Fact]
    public void CappDirectToTheFaf_EntersAtTheFafAndJoinsTheFinal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 8, offsetNm: 2, magneticHeading: 270, altitudeFt: 2500);
        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT STORI I29RY");
        Assert.True(capp.Success, capp.Message);
        PhaseList phases = h.Aircraft.Phases!;
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(phases.CurrentPhase);
        Assert.Equal(["STORI"], [.. nav.Fixes.Select(f => f.Name)]);
        Assert.DoesNotContain(phases.Phases, p => p is HoldingPatternPhase);
        h.TickUntil(ac => ac.Phases?.CurrentPhase is FinalApproachPhase, 300);
        Assert.IsType<FinalApproachPhase>(h.Aircraft.Phases?.CurrentPhase);
        Assert.InRange(h.DistanceToThresholdNm(), 3.9, 4.9);
    }

    /// <summary>
    /// YAAT-3138: CAPP DCT to the FAF (STORI, not an IAF on I29RY) from inside the final course's extension heading east: the
    /// turn at STORI onto the final is over 90°, so the pilot asks for vectors and nothing changes.
    /// </summary>
    [Fact]
    public void CappDirectToTheFaf_TurnOverNinetyDegrees_IsRefused()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 1.5, offsetNm: 0, magneticHeading: 110, altitudeFt: 2500);
        PhaseList? phasesBefore = h.Aircraft.Phases;
        List<Phase> listBefore = [.. phasesBefore?.Phases ?? []];
        ControlTargets targets = h.Aircraft.Targets;
        (double?, double?, MagneticHeading?) targetsBefore = (targets.AssignedSpeed, targets.SpeedCeiling, targets.AssignedMagneticHeading);
        List<string> routeBefore = [.. targets.NavigationRoute.Select(n => n.Name)];

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT STORI I29RY");

        Assert.False(capp.Success, "a direct to STORI from west of it, about 180 degrees off the final, was accepted");
        Assert.Equal("Unable, straight-in from present position, request vectors", capp.Message);
        Assert.Equal(PilotResponder.BuildUnable(h.Aircraft, "straight-in from present position, request vectors"), capp.PilotUnable);
        Assert.Same(phasesBefore, h.Aircraft.Phases);
        Assert.Equal(listBefore, h.Aircraft.Phases?.Phases ?? []);
        Assert.Null(h.Aircraft.Phases?.ActiveApproach);
        Assert.Equal(targetsBefore, (targets.AssignedSpeed, targets.SpeedCeiling, targets.AssignedMagneticHeading));
        Assert.Equal(routeBefore, [.. targets.NavigationRoute.Select(n => n.Name)]);
    }

    /// <summary>
    /// The 90° boundary of the straight-in refusal: from abeam STORI, a little outside it (about 80° of turn onto the final
    /// there) the direct is accepted, a little inside it (about 100°) refused.
    /// </summary>
    [Theory]
    [InlineData(80.0, true)]
    [InlineData(100.0, false)]
    public void CappDirectToTheFaf_AtTheNinetyDegreeBoundary(double turnDeg, bool accepted)
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 8, offsetNm: 2, magneticHeading: 270, altitudeFt: 2500);
        (double Lat, double Lon) storiFix = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("STORI"));
        var stori = new LatLon(storiFix.Lat, storiFix.Lon);
        double storiNm = GeoMath.DistanceNm(LandingThreshold.Resolve(h.Runway, h.Layout), stori);
        const double offsetNm = 3.0;
        double alongNm = storiNm + (offsetNm / Math.Tan(turnDeg * Math.PI / 180.0));
        h.Reposition(alongNm, offsetNm, magneticHeading: 200, altitudeFt: 2500);
        double turn = GeoMath.AbsBearingDifference(GeoMath.BearingTo(h.Aircraft.Position, stori), h.Runway.TrueHeading.Degrees);
        Assert.InRange(turn, turnDeg - 3.0, turnDeg + 3.0);

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT STORI I29RY");

        Assert.Equal(accepted, capp.Success);
    }

    /// <summary>
    /// KBFI ILS RWY 32L: LACKR is coded 'D' (IAF and final approach course fix), not 'F' (DUANE is the FAF), so a direct to it is
    /// never refused as a straight-in from a FAF: accepted with the turn there onto the final far over 90°.
    /// </summary>
    [Fact]
    public void CappDirectToAnIafCodedD_TurnOverNinetyDegrees_IsAccepted()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AirportId = "BFI",
                RunwayId = "32L",
                AlongNm = 12,
                OffsetNm = 0,
                AltitudeFt = 3000,
            }
        );
        (double Lat, double Lon) lackrFix = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("LACKR"));
        (double Lat, double Lon) duaneFix = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("DUANE"));
        var lackr = new LatLon(lackrFix.Lat, lackrFix.Lon);
        // One mile past LACKR along the final approach course toward DUANE: the turn at LACKR onto the final is about 180°.
        var finalCourse = new TrueHeading(GeoMath.BearingTo(lackr, new LatLon(duaneFix.Lat, duaneFix.Lon)));
        h.Aircraft.Position = GeoMath.ProjectPoint(lackr, finalCourse, 1.0);

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT LACKR I32L");

        Assert.True(capp.Success, capp.Message);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach);
    }

    /// <summary>A forced clearance (CAPPF) direct to the FAF from where CAPP is refused is flown: it captures regardless of angle.</summary>
    [Fact]
    public void CappfDirectToTheFaf_TurnOverNinetyDegrees_IsAccepted()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 1.5, offsetNm: 0, magneticHeading: 110, altitudeFt: 2500);

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPPF DCT STORI I29RY");

        Assert.True(capp.Success, capp.Message);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach);
    }

    /// <summary>The straight-in refusal is for a FAF only: a direct to an IAF (FRA) from the same place is accepted.</summary>
    [Fact]
    public void CappDirectToAnIaf_FromWhereTheFafIsRefused_IsAccepted()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 1.5, offsetNm: 0, magneticHeading: 110, altitudeFt: 2500);

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT FRA I29RY");

        Assert.True(capp.Success, capp.Message);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach);
    }

    [Fact]
    public void Capp_WithAHold_NavRouteListsTheFixesPastTheHold()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");

        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(["ZEBED", "MINCK"], aircraft.Targets.NavigationRoute.Select(t => t.Name));
        Assert.True(aircraft.Targets.NavigationRoute[0].IsFlyOver, "ZEBED, where the hold starts, is flown by");
    }

    [Fact]
    public void Capp_WithAHold_FollowPathPastTheHoldReachesTheRunway()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("KMRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");

        RunwayInfo runway = Assert.IsType<RunwayInfo>(aircraft.Phases?.AssignedRunway);
        List<ApproachFix> fixes = NavFixes(aircraft);
        ApproachFix zebed = fixes.Single(f => f.Name == "ZEBED");
        ApproachFix minck = fixes.Single(f => f.Name == "MINCK");
        double expectedNm =
            GeoMath.DistanceNm(aircraft.Position, new LatLon(zebed.Latitude, zebed.Longitude))
            + GeoMath.DistanceNm(new LatLon(zebed.Latitude, zebed.Longitude), new LatLon(minck.Latitude, minck.Longitude))
            + GeoMath.DistanceNm(new LatLon(minck.Latitude, minck.Longitude), new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));

        double pathNm = AirborneFollowHelper.FollowerRemainingPathNm(aircraft, runway);

        Assert.True(Math.Abs(pathNm - expectedNm) <= 0.001, $"the follow path is {pathNm:F4} nm, not {expectedNm:F4} nm through ZEBED and MINCK");
    }

    private static void AssertEntersAtZebedOnce(List<ApproachFix> fixes)
    {
        List<string> names = [.. fixes.Select(f => f.Name)];
        Assert.DoesNotContain("SNS", names);
        Assert.Equal("ZEBED", names[0]);
        Assert.Single(names, n => n == "ZEBED");
        Assert.Contains("MINCK", names);
    }

    private static void AssertOneCircuitAtZebedBeforeMinck(AircraftState aircraft)
    {
        List<Phase> phases = [.. aircraft.Phases!.Phases];
        HoldingPatternPhase hold = Assert.Single(phases.OfType<HoldingPatternPhase>());
        Assert.Equal("ZEBED", hold.FixName);
        Assert.Equal(1, hold.MaxCircuits);
        Assert.True(hold.IsHoldInLieu);
        int holdIndex = phases.IndexOf(hold);
        int minckIndex = phases.FindIndex(p => p is ApproachNavigationPhase nav && nav.Fixes.Any(f => f.Name == "MINCK"));
        Assert.True(holdIndex < minckIndex, "the hold at ZEBED is flown after the navigation reaches MINCK");
    }

    /// <summary>The approach's fixes across its navigation phases, in phase order (the missed approach excluded).</summary>
    private static List<ApproachFix> NavFixes(AircraftState aircraft)
    {
        Assert.NotNull(aircraft.Phases);
        return [.. aircraft.Phases.Phases.OfType<ApproachNavigationPhase>().Where(n => !n.IsMissedApproach).SelectMany(n => n.Fixes)];
    }

    /// <summary>
    /// N739TW eight miles north of a point six miles outside ZEBED on the extended final, on a 160 vector that meets the final
    /// at about 60 degrees, with its route to ZEBED and MINCK still in the FMS.
    /// </summary>
    private static AircraftState VectoredNorthOfTheFinal()
    {
        (double Lat, double Lon) zebed = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZEBED"));
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(zebed.Lat, zebed.Lon), new TrueHeading(290.7), 6.0);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: false);
        aircraft.Position = GeoMath.ProjectPoint(onFinal, new TrueHeading(0), 8.0);
        aircraft.TrueHeading = new TrueHeading(173);
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(160);
        return aircraft;
    }

    private static CifpApproachProcedure KmryI10r()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure? procedure = NavigationDatabase.Instance.GetApproach("KMRY", "I10R");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.ContainsKey("SNS"), "fixture: I10R has the SNS transition");
        return procedure;
    }

    /// <summary>
    /// A C172 inbound to KMRY on SNS ZEBED MINCK: eight miles south-east of ZEBED on the SNS-ZEBED leg with SNS behind it,
    /// or ten miles north of ZEBED on the course from KPAO, heading for ZEBED either way.
    /// </summary>
    private static AircraftState N739tw(bool fromSouthEastOfZebed)
    {
        KmryI10r();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon) zebedPos = Assert.NotNull(navDb.GetFixPosition("ZEBED"));
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        (double Lat, double Lon) minckPos = Assert.NotNull(navDb.GetFixPosition("MINCK"));
        var zebed = new LatLon(zebedPos.Lat, zebedPos.Lon);
        LatLon from = fromSouthEastOfZebed ? new LatLon(snsPos.Lat, snsPos.Lon) : new LatLon(37.4611, -122.1150);
        LatLon position = GeoMath.ProjectPoint(zebed, new TrueHeading(GeoMath.BearingTo(zebed, from)), fromSouthEastOfZebed ? 8.0 : 10.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, zebed)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KMRY",
                Route = "SNS ZEBED MINCK",
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZEBED", Position = zebed });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MINCK", Position = new LatLon(minckPos.Lat, minckPos.Lon) });
        aircraft.Approach.Expected = "I10R";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    /// <summary>
    /// What a hold-in-lieu flight shows: the altitude reaching the hold, the lowest before leaving it inbound, the lowest and
    /// highest in the hold, the altitude leaving it.
    /// </summary>
    private sealed record HoldFlown(
        double AtHoldStartFt,
        double LowestFt,
        double HoldLowestFt,
        double HoldHighestFt,
        double AtHoldEndFt,
        int InboundCourse
    );

    /// <summary>Ticks to the hold-in-lieu and through its circuit, until the phase after it starts.</summary>
    private static HoldFlown FlyTheHold(SimulationEngine engine, AircraftState aircraft) => FlyTheHold(engine, aircraft, null);

    /// <summary>As <see cref="FlyTheHold(SimulationEngine, AircraftState)"/>, running <paramref name="inHold"/> one second into the hold.</summary>
    private static HoldFlown FlyTheHold(SimulationEngine engine, AircraftState aircraft, Action? inHold)
    {
        double lowest = aircraft.Altitude;
        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is not HoldingPatternPhase); t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        double atStart = aircraft.Altitude;
        double holdLowest = atStart;
        double holdHighest = atStart;
        for (int t = 0; (t < 1800) && ReferenceEquals(aircraft.Phases?.CurrentPhase, hold); t++)
        {
            engine.TickOneSecond();
            if (t == 0)
            {
                inHold?.Invoke();
            }

            lowest = Math.Min(lowest, aircraft.Altitude);
            holdLowest = Math.Min(holdLowest, aircraft.Altitude);
            holdHighest = Math.Max(holdHighest, aircraft.Altitude);
        }

        Assert.False(ReferenceEquals(aircraft.Phases?.CurrentPhase, hold), "the hold-in-lieu never ended");
        return new HoldFlown(atStart, lowest, holdLowest, holdHighest, aircraft.Altitude, hold.InboundCourse);
    }

    /// <summary>The C172 of <see cref="N739tw"/>, five miles short of SNS on its route SNS ZEBED MINCK, heading for SNS.</summary>
    private static AircraftState N739twBeforeSns()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon) zebedPos = Assert.NotNull(navDb.GetFixPosition("ZEBED"));
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        var sns = new LatLon(snsPos.Lat, snsPos.Lon);
        aircraft.Position = GeoMath.ProjectPoint(sns, new TrueHeading(GeoMath.BearingTo(new LatLon(zebedPos.Lat, zebedPos.Lon), sns)), 5.0);
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, sns));
        aircraft.Targets.NavigationRoute.Insert(0, new NavigationTarget { Name = "SNS", Position = sns });
        return aircraft;
    }

    private static AircraftState N71mb()
    {
        TestVnasData.EnsureInitialized();
        var aircraft = new AircraftState
        {
            Callsign = "N71MB",
            AircraftType = "C25B",
            TrueHeading = new TrueHeading(262.5),
            Altitude = 6000,
            IndicatedAirspeed = 210,
            Position = new LatLon(37.0620, -121.4757),
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KSLC",
                Destination = "KSJC",
                Route = "DEZRT2 MVA GYLET STUBL RAZRR5",
            },
        };
        aircraft.Targets.AssignedAltitude = 6000;
        aircraft.Targets.TargetAltitude = 6000;
        aircraft.Approach.Expected = "I30L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    private static SimulationEngine NewEngine(string airport) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "capp-japp-entry",
                ScenarioName = "capp japp entry",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport[1..],
                CommandRunDelayMinSeconds = 0,
                CommandRunDelayMaxSeconds = 0,
            },
        };

    private static void Send(SimulationEngine engine, AircraftState aircraft, string text)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, text);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }

    private static void TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; t < maxSeconds && !done(); t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(done(), $"the condition did not hold within {maxSeconds} s");
    }

    private static void Dispatch(AircraftState aircraft, string text, DispatchContext ctx)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, ctx);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }
}
