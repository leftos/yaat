using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests;

public sealed class SoloTrainingEvaluatorTests
{
    public SoloTrainingEvaluatorTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Evaluate_IfrPairInsideThreeMiles_RecordsSafetyEvent()
    {
        AircraftState a = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(37.6213, -122.3790), altitude: 5000, isOnGround: false);
        AircraftState b = CreateAircraft(
            "UAL2",
            "A320",
            flightRules: "IFR",
            GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 2.5),
            altitude: 5000,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 100, new ApproachReportData([], [], 100, "N/A"), AircraftDebriefContext.Empty);

        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(SoloTrainingEventSeverity.Safety, notice.Severity);
        Assert.Contains("7110.65 §5-5-4", notice.RuleReference);
        Assert.Single(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.True(report.Score < 100);
    }

    [Fact]
    public void DiagnosticPhaseTimings_AreScopedToTheEvaluatorThatOwnsThem()
    {
        var timingsA = new Dictionary<string, (int Count, double Ms)>();
        var evaluatorA = new SoloTrainingEvaluator { DiagnosticPhaseTimings = timingsA };
        var evaluatorB = new SoloTrainingEvaluator();

        evaluatorB.Evaluate([], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        Assert.Empty(timingsA);

        evaluatorA.Evaluate([], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        Assert.Contains("Solo.Pairwise", timingsA.Keys);
    }

    [Fact]
    public void Evaluate_WithNoDiagnosticTimings_RecordsNothingAndDoesNotThrow()
    {
        var evaluator = new SoloTrainingEvaluator();

        Exception? thrown = Record.Exception(() => evaluator.Evaluate([], scenarioElapsedSeconds: 100, AirspaceDatabase.Default));

        Assert.Null(thrown);
    }

    [Fact]
    public void Evaluate_ClassBVfrBehindTurbojet_UsesOnePointFiveMilesOrFiveHundredFeet()
    {
        AircraftState jet = CreateAircraft("SWA1", "B738", flightRules: "IFR", new LatLon(37.6213, -122.3790), altitude: 3000, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(jet.Position, new TrueHeading(90), 1.4),
            altitude: 3000,
            isOnGround: false
        );
        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(jet, vfr, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Equal(1.5, requirement.RequiredHorizontalNm);
        Assert.Equal(500.0, requirement.RequiredVerticalFt);
        Assert.Contains("7110.65 §7-9-4", requirement.RuleReference);
    }

    [Fact]
    public void Evaluate_ClassBSmallVfrPair_UsesTargetResolutionOrFiveHundredFeet()
    {
        AircraftState first = CreateAircraft("N123AB", "C172", flightRules: "VFR", new LatLon(37.6213, -122.3790), altitude: 2500, isOnGround: false);
        AircraftState second = CreateAircraft(
            "N456CD",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(first.Position, new TrueHeading(90), 0.2),
            altitude: 2500,
            isOnGround: false
        );
        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(first, second, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Equal(0.25, requirement.RequiredHorizontalNm);
        Assert.Equal(500.0, requirement.RequiredVerticalFt);
        Assert.Contains("target-resolution", requirement.Name);
    }

    [Fact]
    public void Evaluate_ClassCIfrVfrPairInsideCharlie_UsesTargetResolutionOrFiveHundredFeet()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.7213, -122.2208), altitude: 1000, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 1000,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([ifr, vfr], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        SoloTrainingEvent separation = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(SoloTrainingEventSeverity.Safety, separation.Severity);
        Assert.Contains("7110.65 §7-8-3", separation.RuleReference);
        Assert.Equal(0.25, separation.RequiredHorizontalNm);
        Assert.Equal(500.0, separation.RequiredVerticalFt);
    }

    [Fact]
    public void Evaluate_ClassCIfrVfrPairOutsideCharlie_DoesNotRecordSeparationEvent()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.0000, -121.0000), altitude: 2500, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 2500,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([ifr, vfr], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 20, new ApproachReportData([], [], 20, "N/A"), AircraftDebriefContext.Empty);

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
        Assert.DoesNotContain(report.Timeline, e => e.Category == SoloTrainingEventCategory.Separation);
    }

    [Fact]
    public void Evaluate_ClassCVfrPairInsideCharlie_DoesNotRecordSeparationEvent()
    {
        AircraftState first = CreateAircraft("N123AB", "C172", flightRules: "VFR", new LatLon(37.7213, -122.2208), altitude: 1000, isOnGround: false);
        AircraftState second = CreateAircraft(
            "N456CD",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(first.Position, new TrueHeading(90), 0.2),
            altitude: 1000,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([first, second], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 20, new ApproachReportData([], [], 20, "N/A"), AircraftDebriefContext.Empty);

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
        Assert.All(report.Timeline, e => Assert.Equal(SoloTrainingEventCategory.AdvisoryVisual, e.Category));
    }

    [Fact]
    public void Evaluate_ProjectedClassCEntryUsesProjectedAirspaceForCoach()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.8300, -122.4200), altitude: 2000, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 2000,
            isOnGround: false
        );
        ifr.TrueTrack = new TrueHeading(90);
        ifr.IndicatedAirspeed = 120;
        vfr.TrueTrack = new TrueHeading(90);
        vfr.IndicatedAirspeed = 120;
        var evaluator = new SoloTrainingEvaluator();

        SoloTrainingEvaluator.SeparationRequirement? currentRequirement = SoloTrainingEvaluator.ResolveRequirement(
            ifr,
            vfr,
            AirspaceDatabase.Default
        );
        SoloTrainingEvaluator.SeparationRequirement? projectedRequirement = SoloTrainingEvaluator.ResolveRequirement(
            ifr,
            vfr,
            AirspaceDatabase.Default,
            lookaheadSeconds: 60
        );
        Assert.NotNull(currentRequirement);
        Assert.Contains("outer-area", currentRequirement.Name);
        Assert.NotNull(projectedRequirement);

        List<SoloTrainingEvent> notices = evaluator.Evaluate([ifr, vfr], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        SoloTrainingEvent separation = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(SoloTrainingEventSeverity.Safety, separation.Severity);
        Assert.Contains("7110.65 §7-8-3", separation.RuleReference);
    }

    [Fact]
    public void ResolveRequirement_SkipsClassCShelfUntilProjectedAltitudeEntersVolume()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.8400, -122.3000), altitude: 1000, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 1000,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? currentRequirement = SoloTrainingEvaluator.ResolveRequirement(
            ifr,
            vfr,
            AirspaceDatabase.Default
        );
        Assert.NotNull(currentRequirement);
        Assert.Contains("outer-area", currentRequirement.Name);

        ifr.VerticalSpeed = 600;
        vfr.VerticalSpeed = 600;

        SoloTrainingEvaluator.SeparationRequirement? projectedRequirement = SoloTrainingEvaluator.ResolveRequirement(
            ifr,
            vfr,
            AirspaceDatabase.Default,
            lookaheadSeconds: 60
        );
        Assert.NotNull(projectedRequirement);
        Assert.Contains("7110.65 §7-8-3", projectedRequirement.RuleReference);
    }

    [Fact]
    public void Evaluate_ClassCSafetyAlertUsesDirectedSafalProof()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.7213, -122.2208), altitude: 1000, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 1000,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            ifr,
            SingleCommand(new SafetyAlertCommand(new SafetyAlertDetails(12, 1, null, null))),
            scenarioElapsedSeconds: 19,
            [ifr, vfr]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([ifr, vfr], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(vfr.Callsign, advisory.Callsigns[0]);
        Assert.Equal(ifr.Callsign, advisory.Callsigns[1]);
        Assert.Contains("7110.65 §2-1-6", advisory.RuleReference);
    }

    [Fact]
    public void Evaluate_VisualFollowPair_DoesNotRecordSeparationEvent()
    {
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", new LatLon(37.6213, -122.3790), altitude: 2500, isOnGround: false);
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(lead.Position, new TrueHeading(90), 0.1),
            altitude: 2500,
            isOnGround: false
        );
        follower.Approach.HasReportedTrafficInSight = true;
        follower.Approach.FollowingCallsign = lead.Callsign;
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 30, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 30, new ApproachReportData([], [], 30, "N/A"), AircraftDebriefContext.Empty);

        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_MissingTrafficAdvisoryForProjectedSeparationLoss_RecordsAdvisoryEvents()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        var advisories = notices.Where(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual).ToList();
        Assert.Equal(2, advisories.Count);
        Assert.All(advisories, e => Assert.Equal(SoloTrainingEventSeverity.Warning, e.Severity));
        Assert.All(advisories, e => Assert.Contains("7110.65 §2-1-21", e.RuleReference));
        Assert.All(advisories, e => Assert.Contains("structured RTIS", e.ActualText));
    }

    [Fact]
    public void Evaluate_StructuredRtisProofSuppressesOnlyDirectedAdvisory()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "W", b.AircraftType, 5000))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    /// <summary>
    /// A traffic call over a landmark that only the recipient's destination CIFP names (CFBMS, a KBCT terminal waypoint
    /// NavData lacks) is credited as the directed advisory, the same as one over a NavData fix.
    /// </summary>
    [Fact]
    public void Evaluate_LandmarkTrafficCallNearCfbms_CreditedForKbctArrival()
    {
        var cfbms = new LatLon(26.3661, -80.1989);
        AircraftState a = CreateAircraft(
            "AAL1",
            "B738",
            flightRules: "IFR",
            GeoMath.ProjectPoint(cfbms, new TrueHeading(270), 5.0),
            altitude: 5000,
            isOnGround: false
        );
        AircraftState b = CreateAircraft("UAL2", "A320", flightRules: "IFR", cfbms, altitude: 5000, isOnGround: false);
        b.TrueHeading = new TrueHeading(270);
        b.TrueTrack = new TrueHeading(270);
        a.FlightPlan.Destination = "KBCT";
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficLandmarkCommand(new TrafficLandmarkDetails("CFBMS", b.AircraftType))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void Evaluate_ExactStructuredRtis_AddsNoImpreciseNote()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair(); // b is at a's 12 o'clock, 5 NM, westbound, 5,000 ft
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "W", b.AircraftType, 5000))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.DoesNotContain(notices, e => e.Title == "Traffic advisory imprecise");
    }

    [Fact]
    public void Evaluate_ImpreciseButAcceptedRtis_ClearsNeededAndAddsCoachNote()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        // Clock off 2 (called 10, actual 12) — within tolerance, so it resolves and proves the advisory,
        // but it is imprecise, so it also earns a low-severity coaching note.
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(10, 5, "W", b.AircraftType, 5000))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        // The a->b "advisory needed" is cleared by the accepted (if imprecise) call.
        Assert.DoesNotContain(notices, e => e.Title == "Traffic advisory needed" && e.Callsigns[0] == a.Callsign && e.Callsigns[1] == b.Callsign);
        SoloTrainingEvent imprecise = Assert.Single(notices, e => e.Title == "Traffic advisory imprecise");
        Assert.Equal(SoloTrainingEventSeverity.Coach, imprecise.Severity);
        Assert.Equal(SoloTrainingEventCategory.AdvisoryVisual, imprecise.Category);
        Assert.Equal(a.Callsign, imprecise.Callsigns[0]);
        Assert.Equal(b.Callsign, imprecise.Callsigns[1]);
        Assert.Contains("clock off 2", imprecise.ActualText);
    }

    [Fact]
    public void Evaluate_RelativeVfrRtis_SuppressesAdvisoryNeeded()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair(); // b is at a's 12 o'clock, 5 NM
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficRelativeCommand(new TrafficRelativeDetails("NOSE", 5, b.AircraftType))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.DoesNotContain(notices, e => e.Title == "Traffic advisory needed" && e.Callsigns[0] == a.Callsign && e.Callsigns[1] == b.Callsign);
    }

    [Fact]
    public void Evaluate_RpoShortcutRtisDoesNotSuppressAdvisoryScoring()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(a, SingleCommand(new ReportTrafficInSightCommand(b.Callsign)), scenarioElapsedSeconds: 5, [a, b]);
        evaluator.RecordControllerCommand(b, SingleCommand(new ReportTrafficInSightForcedCommand(a.Callsign)), scenarioElapsedSeconds: 6, [a, b]);

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed"));
    }

    [Fact]
    public void Evaluate_BareRtisDoesNotSuppressAdvisoryScoring()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        a.Approach.LastReportedTrafficCallsign = b.Callsign;
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(a, SingleCommand(new ReportTrafficInSightCommand(null)), scenarioElapsedSeconds: 5, [a, b]);

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed"));
    }

    [Fact]
    public void Evaluate_QueuedRtisDoesNotCountBeforeDispatch()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        var queuedCommand = new CompoundCommand([
            new ParsedBlock(null, [new WaitCommand(10)]),
            new ParsedBlock(null, [new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "W", b.AircraftType, 5000))]),
        ]);
        evaluator.RecordControllerCommand(a, queuedCommand, scenarioElapsedSeconds: 5, [a, b]);

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
    }

    [Fact]
    public void Evaluate_AdvisoryProofAfterActiveEventClearsOnNextEvaluation()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "W", b.AircraftType, 5000))),
            scenarioElapsedSeconds: 11,
            [a, b]
        );
        evaluator.RecordControllerCommand(
            b,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "E", a.AircraftType, 5000))),
            scenarioElapsedSeconds: 11,
            [a, b]
        );
        evaluator.Evaluate([a, b], scenarioElapsedSeconds: 12, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 12, new ApproachReportData([], [], 12, "N/A"), AircraftDebriefContext.Empty);

        Assert.DoesNotContain(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(2, report.Timeline.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
    }

    [Fact]
    public void Evaluate_WrongRtisTargetDoesNotSuppressAdvisory()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(3, 5, "W", "B737", 5000))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );
        evaluator.RecordControllerCommand(
            b,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "E", a.AircraftType, 5000))),
            scenarioElapsedSeconds: 6,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(a.Callsign, advisory.Callsigns[0]);
        Assert.Equal(b.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void Evaluate_MissingTrafficAdvisory_DedupesAcrossRepeatedTicks()
    {
        (AircraftState? a, AircraftState? b) = CreateConflictingIfrPair();
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> first = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);
        List<SoloTrainingEvent> second = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 11, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 11, new ApproachReportData([], [], 11, "N/A"), AircraftDebriefContext.Empty);

        Assert.Equal(2, first.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
        Assert.Empty(second);
        Assert.Equal(2, report.Timeline.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
    }

    [Fact]
    public void Reset_ClearsTrafficAdvisoryProofAndEvents()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "W", b.AircraftType, 5000))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );
        evaluator.RecordControllerCommand(
            b,
            SingleCommand(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(12, 5, "E", a.AircraftType, 5000))),
            scenarioElapsedSeconds: 6,
            [a, b]
        );
        Assert.DoesNotContain(
            evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default),
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual
        );

        evaluator.Reset();
        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 11, AirspaceDatabase.Default);

        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
    }

    [Fact]
    public void SendCommand_StructuredRtisRecordsTrafficAdvisoryProofIntoEvaluator()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = NewScenario(soloTrainingMode: true, elapsedSeconds: 5),
        };
        engine.World.AddAircraft(a);
        engine.World.AddAircraft(b);

        CommandResult result = engine.SendCommand(a.Callsign, $"RTIS 12 5 W {b.AircraftType} 050");
        List<SoloTrainingEvent> notices = engine.SoloTrainingEvaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.True(result.Success, result.Message);
        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void Replay_StructuredRtisRecordsTrafficAdvisoryProofUsingFullSnapshot()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        var recording = new SessionRecording
        {
            ScenarioJson = BuildReplayProofScenarioJson(),
            RngSeed = 1,
            TotalElapsedSeconds = 2,
            Actions =
            [
                new RecordedSettingChange(0, "SoloTrainingMode", "True"),
                new RecordedCommand(1, "AAL1", "RTIS 12 2 W A320 050", "TS", "test-conn"),
            ],
        };

        engine.Replay(recording, 2);
        AircraftState? a = engine.FindAircraft("AAL1");
        AircraftState? b = engine.FindAircraft("UAL2");
        Assert.NotNull(a);
        Assert.NotNull(b);
        a.HasMadeInitialContact = true;
        b.HasMadeInitialContact = true;

        List<SoloTrainingEvent> notices = engine.SoloTrainingEvaluator.Evaluate([a, b], scenarioElapsedSeconds: 2, AirspaceDatabase.Default);

        SoloTrainingEvent advisory = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void SendCommand_StructuredRfisRecordsProofAndStartsFieldAcquisition()
    {
        AircraftState aircraft = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(38.10, -122.70), altitude: 5000, isOnGround: false);
        aircraft.FlightPlan.Destination = "KOAK";
        AircraftState other = CreateAircraft("UAL2", "A320", flightRules: "IFR", new LatLon(39.00, -123.00), altitude: 7000, isOnGround: false);
        RunwayInfo runway = CreateRunway();
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = runway,
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "VIS28R",
                AirportCode = "KOAK",
                RunwayId = "28R",
                FinalApproachCourse = runway.TrueHeading,
            },
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = NewScenario(soloTrainingMode: true, elapsedSeconds: 5),
        };
        engine.World.AddAircraft(aircraft);
        engine.World.AddAircraft(other);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "RFIS 12 12");
        List<SoloTrainingEvent> notices = engine.SoloTrainingEvaluator.Evaluate(
            [aircraft, other],
            scenarioElapsedSeconds: 10,
            AirspaceDatabase.Default
        );

        Assert.True(result.Success, result.Message);
        Assert.True(
            aircraft.Approach.HasReportedFieldInSight || aircraft.PendingObservations.Any(o => o is FieldAcquisitionObservation),
            "Structured RFIS should either resolve field acquisition immediately or arm the soft-fail observation."
        );
        Assert.DoesNotContain(notices, e => e.Title == "Visual approach field proof missing");
    }

    [Fact]
    public void Evaluate_CvaWithoutFieldProofRecordsVisualWarningUntilRfisProof()
    {
        (AircraftState? aircraft, AircraftState? other) = CreateClosingIfrPair();
        other.Position = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(90), 10.0);
        RunwayInfo runway = CreateRunway();
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = runway,
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "VIS28R",
                AirportCode = "KOAK",
                RunwayId = "28R",
                FinalApproachCourse = runway.TrueHeading,
            },
        };
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([aircraft, other], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);
        SoloTrainingEvent visual = Assert.Single(notices, e => e.Title == "Visual approach field proof missing");
        Assert.Contains("7110.65 §7-4-3", visual.RuleReference);

        evaluator.RecordControllerCommand(
            aircraft,
            SingleCommand(new ReportFieldAdvisoryCommand(new FieldAdvisoryDetails(12, 10))),
            scenarioElapsedSeconds: 11,
            [aircraft, other]
        );
        evaluator.Evaluate([aircraft, other], scenarioElapsedSeconds: 12, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 12, new ApproachReportData([], [], 12, "N/A"), AircraftDebriefContext.Empty);

        Assert.DoesNotContain(report.ActiveEvents, e => e.Title == "Visual approach field proof missing");
    }

    [Fact]
    public void Evaluate_CvaWithoutFieldProofScoresOnceWithoutTrafficPair()
    {
        AircraftState aircraft = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(38.10, -122.70), altitude: 5000, isOnGround: false);
        RunwayInfo runway = CreateRunway();
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = runway,
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "VIS28R",
                AirportCode = "KOAK",
                RunwayId = "28R",
                FinalApproachCourse = runway.TrueHeading,
            },
        };
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([aircraft], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.Single(notices, e => e.Title == "Visual approach field proof missing");
    }

    [Fact]
    public void ResolveRequirement_ClassCOuterAreaIfrVfrPair_AppliesTargetResolution()
    {
        AircraftState ifr = CreateAircraft("AAL1", "C172", flightRules: "IFR", new LatLon(37.95, -122.22), altitude: 2500, isOnGround: false);
        AircraftState vfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(ifr.Position, new TrueHeading(90), 0.2),
            altitude: 2500,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(ifr, vfr, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Contains("outer-area", requirement.Name);
        Assert.Contains("AIM §3-2-4", requirement.RuleReference);
        Assert.Equal(SoloTrainingEventCategory.Separation, requirement.Category);
    }

    // ── VFR-on-top (OTP) is an IFR flight but is never owed IFR separation ──────────────────────
    // (AIM §4-4-8; 7110.65 §7-3-1 NOTE 2). For separation the OTP aircraft is treated as the VFR
    // party in every branch.

    [Fact]
    public void ResolveRequirement_OtpVsIfr_OutsideControlledAirspace_NoIfrRadarSeparation()
    {
        // Outside Class B/C, IFR separation is not applied to VFR-on-top — only a traffic advisory
        // (7110.65 §7-3-1 NOTE 2). A plain IFR/IFR pair here would be owed 3 NM / 1000 ft.
        AircraftState otp = CreateOtpAircraft("AAL1", new LatLon(37.0000, -121.0000), altitude: 2500);
        AircraftState ifr = CreateAircraft(
            "UAL2",
            "C172",
            flightRules: "IFR",
            GeoMath.ProjectPoint(otp.Position, new TrueHeading(90), 0.2),
            altitude: 2500,
            isOnGround: false
        );

        Assert.Null(SoloTrainingEvaluator.ResolveRequirement(otp, ifr, AirspaceDatabase.Default));
    }

    [Fact]
    public void ResolveRequirement_OtpVsIfr_InClassB_UsesReducedClassBStandardNotIfrRadar()
    {
        // VFR-on-top in Class B gets the reduced Class B VFR standard (0.25 NM / 500 ft for light
        // aircraft, 7110.65 §7-9-4), NOT 3 NM / 1000 ft IFR radar separation.
        AircraftState otp = CreateOtpAircraft("AAL1", new LatLon(37.6213, -122.3790), altitude: 2500);
        AircraftState ifr = CreateAircraft(
            "UAL2",
            "C172",
            flightRules: "IFR",
            GeoMath.ProjectPoint(otp.Position, new TrueHeading(90), 0.2),
            altitude: 2500,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(otp, ifr, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Equal(0.25, requirement.RequiredHorizontalNm);
        Assert.Equal(500.0, requirement.RequiredVerticalFt);
        Assert.Contains("Class B", requirement.Name);
    }

    [Fact]
    public void ResolveRequirement_OtpVsIfr_InClassC_UsesTargetResolution()
    {
        // Class C separates IFR-from-VFR; the OTP aircraft is the VFR party (7110.65 §7-8-3).
        AircraftState otp = CreateOtpAircraft("AAL1", new LatLon(37.7213, -122.2208), altitude: 1000);
        AircraftState ifr = CreateAircraft(
            "UAL2",
            "C172",
            flightRules: "IFR",
            GeoMath.ProjectPoint(otp.Position, new TrueHeading(90), 0.2),
            altitude: 1000,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(otp, ifr, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Equal(0.25, requirement.RequiredHorizontalNm);
        Assert.Equal(500.0, requirement.RequiredVerticalFt);
        Assert.Contains("Class C", requirement.Name);
    }

    [Fact]
    public void ResolveRequirement_OtpVsOtp_InClassC_NoSeparationRequirement()
    {
        // Class C separates IFR-from-VFR but not VFR-from-VFR; two VFR-on-top aircraft are
        // advisory-only (7110.65 §7-8-2).
        AircraftState a = CreateOtpAircraft("AAL1", new LatLon(37.7213, -122.2208), altitude: 1000);
        AircraftState b = CreateOtpAircraft("UAL2", GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 0.2), altitude: 1000);

        Assert.Null(SoloTrainingEvaluator.ResolveRequirement(a, b, AirspaceDatabase.Default));
    }

    [Fact]
    public void ResolveRequirement_OtpVsOtp_InClassB_UsesReducedClassBStandard()
    {
        // Class B DOES separate VFR-from-VFR (unlike Class C): two VFR-on-top aircraft in Class B
        // still take the reduced Class B standard (0.25 NM / 500 ft light, 7110.65 §7-9-4.3). This
        // locks the B-vs-C asymmetry — the Class B branch must never be gated on a mixed pair.
        AircraftState a = CreateOtpAircraft("AAL1", new LatLon(37.6213, -122.3790), altitude: 2500);
        AircraftState b = CreateOtpAircraft("UAL2", GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 0.2), altitude: 2500);

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(a, b, AirspaceDatabase.Default);

        Assert.NotNull(requirement);
        Assert.Equal(0.25, requirement.RequiredHorizontalNm);
        Assert.Equal(500.0, requirement.RequiredVerticalFt);
        Assert.Contains("Class B", requirement.Name);
    }

    // ── Class B VFR standard is keyed on the aircraft the VFR is separated FROM (7110.65 §7-9-4.2/.3),
    //    not on the VFR party's own weight/type. ──────────────────────────────────────────────────

    [Fact]
    public void ResolveRequirement_ClassBVfrTurbojetVsLightIfr_UsesTargetResolutionNotOnePointFive()
    {
        // §7-9-4.3: a VFR aircraft separated from a ≤19,000 lb aircraft gets target resolution. The
        // VFR party being a turbojet is irrelevant — the standard keys on the *other* (light IFR)
        // aircraft, so this pair is 0.25 NM, not 1.5 NM.
        AircraftState vfrJet = CreateAircraft("SWA1", "B738", flightRules: "VFR", new LatLon(37.6213, -122.3790), altitude: 3000, isOnGround: false);
        AircraftState lightIfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "IFR",
            GeoMath.ProjectPoint(vfrJet.Position, new TrueHeading(90), 0.2),
            altitude: 3000,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(
            vfrJet,
            lightIfr,
            AirspaceDatabase.Default
        );

        Assert.NotNull(requirement);
        Assert.Equal(0.25, requirement.RequiredHorizontalNm);
        Assert.Contains("target-resolution", requirement.Name);
    }

    [Fact]
    public void ResolveRequirement_ClassBVfrPairWithTurbojet_UsesOnePointFive()
    {
        // §7-9-4.2: in a VFR-from-VFR pair each aircraft is separated from the other, so a turbojet
        // on either side binds the 1.5 NM standard (the light aircraft must be 1.5 from the jet).
        AircraftState vfrJet = CreateAircraft("SWA1", "B738", flightRules: "VFR", new LatLon(37.6213, -122.3790), altitude: 3000, isOnGround: false);
        AircraftState lightVfr = CreateAircraft(
            "N123AB",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(vfrJet.Position, new TrueHeading(90), 0.2),
            altitude: 3000,
            isOnGround: false
        );

        SoloTrainingEvaluator.SeparationRequirement? requirement = SoloTrainingEvaluator.ResolveRequirement(
            vfrJet,
            lightVfr,
            AirspaceDatabase.Default
        );

        Assert.NotNull(requirement);
        Assert.Equal(1.5, requirement.RequiredHorizontalNm);
        Assert.Contains("large/turbojet", requirement.Name);
    }

    [Fact]
    public void Evaluate_NoMinimaProximityCreatesAdvisoryOnlyEvents()
    {
        AircraftState first = CreateAircraft("N123AB", "C172", flightRules: "VFR", new LatLon(37.0000, -121.0000), altitude: 2500, isOnGround: false);
        AircraftState second = CreateAircraft(
            "N456CD",
            "C172",
            flightRules: "VFR",
            GeoMath.ProjectPoint(first.Position, new TrueHeading(90), 2.0),
            altitude: 2500,
            isOnGround: false
        );
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([first, second], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual));
        Assert.All(notices, e => Assert.Contains("7110.65 §2-1-21", e.RuleReference));
    }

    [Fact]
    public void Evaluate_TransferredAwayRecipientDoesNotReceiveMissingAdvisoryScoring()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        a.TunedPosition = TrackOwner.Elsewhere;

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        SoloTrainingEvent advisory = Assert.Single(
            notices,
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed"
        );
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void Evaluate_DifferentOwnerRecipientDoesNotReceiveMissingAdvisoryScoringWhenStudentPositionKnown()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var student = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
        a.Track.Owner = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");
        b.Track.Owner = student;
        var evaluator = new SoloTrainingEvaluator();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default, student);

        SoloTrainingEvent advisory = Assert.Single(
            notices,
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed"
        );
        Assert.Equal(b.Callsign, advisory.Callsigns[0]);
        Assert.Equal(a.Callsign, advisory.Callsigns[1]);
    }

    [Fact]
    public void Evaluate_TowerStudentScoresRecipientWhenOriginatingControllerHasInitiatedHandoff()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var student = TrackOwner.CreateStars("SFO_TWR", "SFO", 3, "T");
        a.Track.Owner = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");
        a.Track.HandoffPeer = student;
        b.Track.Owner = student;
        var evaluator = new SoloTrainingEvaluator();
        var serviceContext = new SoloTrainingServiceContext(
            new InitialContactEligibilityContext(student, "TWR", "ZOA", "KSFO", InitialContactTransferCatalog.Empty),
            WakeDirectiveCatalog.Empty,
            null,
            AsdexSafetyLogicSeed.Empty,
            SoloTrainingServiceContext.NoSimulatedTower
        )
        {
            PilotContacts = PilotContactRoster.Empty,
        };

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default, serviceContext);

        Assert.Equal(2, notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed"));
    }

    [Fact]
    public void Evaluate_SafetyAlertProofSuppressesOnlyCurrentSafetyAlertScoring()
    {
        (AircraftState? a, AircraftState? b) = CreateConflictingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new SafetyAlertCommand(new SafetyAlertDetails(12, 3, null, null))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );
        evaluator.RecordControllerCommand(
            b,
            SingleCommand(new SafetyAlertCommand(new SafetyAlertDetails(6, 3, null, null))),
            scenarioElapsedSeconds: 6,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
        Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.Separation);
    }

    [Fact]
    public void Evaluate_SafetyAlertOutsideCurrentSafetyStateRecordsOveruse()
    {
        (AircraftState? a, AircraftState? b) = CreateClosingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        evaluator.RecordControllerCommand(
            a,
            SingleCommand(new SafetyAlertCommand(new SafetyAlertDetails(12, 5, null, null))),
            scenarioElapsedSeconds: 5,
            [a, b]
        );

        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Safety alert overused");
    }

    [Fact]
    public void Evaluate_DepartureBehindDepartureBeforeDerOrSpacing_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 11, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Equal(SoloTrainingEventSeverity.Safety, notice.Severity);
        Assert.Equal("28R", notice.RunwayId);
        Assert.Contains("7110.65 §3-9-6(a)", notice.RuleReference);
        Assert.Contains("6,000 ft", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_DepartureBehindDepartureAfterDer_DoesNotRecordViolation()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 11, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 11, new ApproachReportData([], [], 11, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_DepartureBehindLandingStillOnRunway_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 1500), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft("N222BB", "C172", flightRules: "VFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 21, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Contains("7110.65 §3-9-6(b)", notice.RuleReference);
        Assert.Contains("clear of the runway", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ArrivalBehindDepartureInsideRequiredThresholdDistance_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 2500), altitude: 500, isOnGround: false);
        SetPhase(lead, runway, new InitialClimbPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, -500), altitude: 100, isOnGround: false);
        SetPhase(follower, runway, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 30, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(runway, 100);
        SetPhase(follower, runway, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 31, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Contains("7110.65 §3-10-3(a)(2)", notice.RuleReference);
        Assert.Contains("6,000 ft", notice.RequiredText);
    }

    [Fact]
    public void SimulatedTowerDeparture_IsNotScoredAgainstTheStudent()
    {
        RunwayInfo runway = CreateRunway();
        SoloTrainingServiceContext context = SimulatedTowerContext(runway);
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default, context);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 101, AirspaceDatabase.Default, context);
        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    [Fact]
    public void SimulatedTowerArrival_IsNotScoredAgainstTheStudent()
    {
        RunwayInfo runway = CreateRunway();
        SoloTrainingServiceContext context = SimulatedTowerContext(runway);
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 2500), altitude: 500, isOnGround: false);
        SetPhase(lead, runway, new InitialClimbPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, -500), altitude: 100, isOnGround: false);
        SetPhase(follower, runway, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 30, AirspaceDatabase.Default, context);

        follower.Position = PositionOnRunway(runway, 100);
        SetPhase(follower, runway, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 31, AirspaceDatabase.Default, context);
        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    /// <summary>A service context whose roster simulates the tower at <paramref name="runway"/>'s airport.</summary>
    private static SoloTrainingServiceContext SimulatedTowerContext(RunwayInfo runway) =>
        new(
            InitialContactEligibilityContext.Empty,
            WakeDirectiveCatalog.Empty,
            null,
            AsdexSafetyLogicSeed.Empty,
            airportId => string.Equals(airportId, runway.AirportId, StringComparison.OrdinalIgnoreCase)
        )
        {
            PilotContacts = PilotContactRoster.Empty,
        };

    [Fact]
    public void Evaluate_ArrivalBehindLandedAircraft_AppliesCategoryOneDistanceException()
    {
        RunwayInfo runway = CreateRunway();
        var evaluator = new SoloTrainingEvaluator();
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 2500), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            PositionOnRunway(runway, -500),
            altitude: 100,
            isOnGround: false
        );
        SetPhase(follower, runway, new FinalApproachPhase());
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 40, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(runway, 100);
        SetPhase(follower, runway, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 41, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Contains("7110.65 §3-10-3(a)(1)", notice.RuleReference);
        Assert.Contains("3,000 ft", notice.RequiredText);

        evaluator.Reset();
        lead.Position = PositionOnRunway(runway, 3500);
        follower.Position = PositionOnRunway(runway, -500);
        SetPhase(follower, runway, new FinalApproachPhase());
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 50, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(runway, 100);
        SetPhase(follower, runway, new LandingPhase());

        notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 51, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 51, new ApproachReportData([], [], 51, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    /// <summary>
    /// 7110.65 §3-10-3(a)(1) states its distance exception as "the following minimum distance from the
    /// <em>landing threshold</em>". On a displaced runway a preceding arrival 3,500 ft past the pavement
    /// has only used 1,500 ft of landable runway, so the 3,000 ft Category I exception must not apply —
    /// the same geometry that clears without a displacement has to violate with one (issue #324).
    /// </summary>
    [Fact]
    public void Evaluate_ArrivalBehindLandedAircraft_DisplacedThreshold_MeasuresFromTheLandingThreshold()
    {
        RunwayInfo runway = CreateRunway();
        AirportGroundLayout layout = DisplacedLayout(runway, "28R", displacementFt: 2000);
        var evaluator = new SoloTrainingEvaluator();

        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 3500), altitude: 10, isOnGround: true);
        lead.Ground.Layout = layout;
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            PositionOnRunway(runway, -500),
            altitude: 100,
            isOnGround: false
        );
        follower.Ground.Layout = layout;
        SetPhase(follower, runway, new FinalApproachPhase());
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 40, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(runway, 2100); // 100 ft past the displaced landing threshold
        SetPhase(follower, runway, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 41, AirspaceDatabase.Default);

        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Contains("7110.65 §3-10-3(a)(1)", notice.RuleReference);
        Assert.Contains("3,000 ft", notice.RequiredText);
    }

    /// <summary>
    /// The same geometry without the displacement clears, which is what makes the test above a datum
    /// test rather than a distance test.
    /// </summary>
    [Fact]
    public void Evaluate_ArrivalBehindLandedAircraft_NoDisplacement_StillClearsAtTheSameGeometry()
    {
        RunwayInfo runway = CreateRunway();
        var evaluator = new SoloTrainingEvaluator();

        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 3500), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            PositionOnRunway(runway, -500),
            altitude: 100,
            isOnGround: false
        );
        SetPhase(follower, runway, new FinalApproachPhase());
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 40, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(runway, 2100);
        SetPhase(follower, runway, new LandingPhase());

        Assert.Empty(evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 41, AirspaceDatabase.Default));
    }

    private static AirportGroundLayout DisplacedLayout(RunwayInfo runway, string designator, double displacementFt)
    {
        var layout = new AirportGroundLayout { AirportId = runway.AirportId };
        layout.Runways.Add(
            new GroundRunway
            {
                Name = $"{runway.Id.End1}/{runway.Id.End2}",
                Coordinates = [(runway.Lat1, runway.Lon1), (runway.Lat2, runway.Lon2)],
                WidthFt = runway.WidthFt,
                ThresholdDisplacementFtByEnd = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [designator] = displacementFt },
            }
        );
        return layout;
    }

    [Fact]
    public void Evaluate_SameRunwayViolation_DedupesAcrossRepeatedTicks()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 60, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> first = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 61, AirspaceDatabase.Default);
        List<SoloTrainingEvent> second = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 62, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 62, new ApproachReportData([], [], 62, "N/A"), AircraftDebriefContext.Empty);

        Assert.Single(first, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Empty(second);
        Assert.Single(report.Timeline, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Single(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    [Fact]
    public void Reset_ClearsSameRunwayTrackerState()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 70, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());
        Assert.Single(evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 71, AirspaceDatabase.Default));

        evaluator.Reset();

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 72, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 72, new ApproachReportData([], [], 72, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_ReciprocalDepartureBeforePrecedingDepartureCrossesRunwayEnd_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway28R = CreateRunway();
        RunwayInfo runway10L = runway28R.ForApproach("10L");
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway28R, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway28R, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway10L, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway10L, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 73, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway28R, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway28R, new InitialClimbPhase());
        SetPhase(follower, runway10L, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 74, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Equal(SoloTrainingEventSeverity.Safety, notice.Severity);
        Assert.Equal("28R/10L", notice.RunwayId);
        Assert.Contains("7110.65 §3-9-6(a)", notice.RuleReference);
        Assert.Contains("opposite-direction", notice.Title);
        Assert.Contains("crossed DER/runway end", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ReciprocalDepartureAfterPrecedingDepartureCrossesRunwayEnd_DoesNotRecordViolation()
    {
        RunwayInfo runway28R = CreateRunway();
        RunwayInfo runway10L = runway28R.ForApproach("10L");
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway28R, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway28R, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway10L, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway10L, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 75, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway28R, runway28R.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway28R, new InitialClimbPhase());
        SetPhase(follower, runway10L, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 76, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 76, new ApproachReportData([], [], 76, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_IntersectingDepartureBehindDepartureBeforeIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo crossing = CreateCrossingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 2000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(crossing, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, crossing, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 77, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 3000);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, crossing, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 78, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-9-8", notice.RuleReference);
        Assert.Contains("intersecting-runway", notice.Title);
        Assert.Contains("passed the intersection", notice.RequiredText);
        Assert.Contains("before runway-intersection separation existed", notice.Description);
    }

    [Fact]
    public void Evaluate_IntersectingDepartureBehindDepartureAfterIntersection_DoesNotRecordViolation()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo crossing = CreateCrossingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 2000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(crossing, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, crossing, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 79, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 6000);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, crossing, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 80, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 80, new ApproachReportData([], [], 80, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_IntersectingDepartureBehindLandingBeforeIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo crossing = CreateCrossingRunway();
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 3000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft("N222BB", "C172", flightRules: "VFR", PositionOnRunway(crossing, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, crossing, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 81, AirspaceDatabase.Default);

        SetPhase(follower, crossing, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 82, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-9-8", notice.RuleReference);
        Assert.Contains("Departure behind landing intersecting-runway", notice.Title);
        Assert.Contains("clear of runway or passed the intersection", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_IntersectingArrivalBehindDepartureBeforeIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo crossing = CreateCrossingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 3000), altitude: 500, isOnGround: false);
        SetPhase(lead, runway, new InitialClimbPhase());
        AircraftState follower = CreateAircraft(
            "UAL2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(crossing, -500),
            altitude: 100,
            isOnGround: false
        );
        SetPhase(follower, crossing, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 83, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(crossing, 100);
        SetPhase(follower, crossing, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 84, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-10-4", notice.RuleReference);
        Assert.Contains("Arrival behind departure intersecting-runway", notice.Title);
        Assert.Contains("passed the intersection/flight path", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_IntersectingArrivalBehindLandingBeforeIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo crossing = CreateCrossingRunway();
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 3000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            PositionOnRunway(crossing, -500),
            altitude: 100,
            isOnGround: false
        );
        SetPhase(follower, crossing, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 81, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(crossing, 100);
        SetPhase(follower, crossing, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 82, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-10-4", notice.RuleReference);
        Assert.Contains("intersecting-runway", notice.Title);
        Assert.Contains("clear of runway or passed the intersection", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ConvergingDepartureBehindDepartureBeforeProjectedIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateProjectedConvergingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 3000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(converging, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, converging, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 85, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 5000);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, converging, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 86, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Equal("28R/16", notice.RunwayId);
        Assert.Contains("7110.65 §3-9-9", notice.RuleReference);
        Assert.Contains("converging-runway", notice.Title);
        Assert.Contains("projected intersection", notice.RequiredText);
        Assert.Contains("before converging-runway separation existed", notice.Description);
    }

    [Fact]
    public void Evaluate_ConvergingDepartureBehindDepartureAfterProjectedIntersection_DoesNotRecordViolation()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateProjectedConvergingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 3000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(converging, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, converging, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 87, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 9500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, converging, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 88, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 88, new ApproachReportData([], [], 88, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_ConvergingDepartureBehindLandingBeforeProjectedIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateProjectedConvergingRunway();
        AircraftState lead = CreateAircraft("N111AA", "C172", flightRules: "VFR", PositionOnRunway(runway, 5000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new LandingPhase());
        AircraftState follower = CreateAircraft(
            "N222BB",
            "C172",
            flightRules: "VFR",
            PositionOnRunway(converging, 0),
            altitude: 10,
            isOnGround: true
        );
        SetPhase(follower, converging, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 89, AirspaceDatabase.Default);

        SetPhase(follower, converging, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 90, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-9-9", notice.RuleReference);
        Assert.Contains("Departure behind landing converging-runway", notice.Title);
        Assert.Contains("clear of runway or passed the projected intersection", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ConvergingArrivalBehindDepartureBeforeProjectedIntersection_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateProjectedConvergingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 5000), altitude: 500, isOnGround: false);
        SetPhase(lead, runway, new InitialClimbPhase());
        AircraftState follower = CreateAircraft(
            "UAL2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(converging, -500),
            altitude: 100,
            isOnGround: false
        );
        SetPhase(follower, converging, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 91, AirspaceDatabase.Default);

        follower.Position = PositionOnRunway(converging, 100);
        SetPhase(follower, converging, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 92, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-10-4", notice.RuleReference);
        Assert.Contains("Arrival behind departure converging-runway", notice.Title);
        Assert.Contains("passed the projected intersection/flight path", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ConvergingRunwayViolation_DedupesAcrossRepeatedTicks()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateProjectedConvergingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 3000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(converging, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, converging, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 93, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 5000);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, converging, new TakeoffPhase());

        List<SoloTrainingEvent> first = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 94, AirspaceDatabase.Default);
        List<SoloTrainingEvent> second = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 95, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 95, new ApproachReportData([], [], 95, "N/A"), AircraftDebriefContext.Empty);

        Assert.Single(first, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Empty(second);
        Assert.Single(report.Timeline, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Single(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    [Fact]
    public void Evaluate_NonIntersectingConvergingRunways_DoNotRecordRunwayConflict()
    {
        RunwayInfo runway = CreateRunway();
        RunwayInfo converging = CreateNonIntersectingConvergingRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 2000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(converging, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, converging, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 83, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, converging, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 84, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 84, new ApproachReportData([], [], 84, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_DepartureWakeIntervalBeforeRequiredTime_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);
        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §3-9-6(f)", notice.RuleReference);
        Assert.Contains("2 minutes", notice.RequiredText);
        Assert.Contains("60 seconds", notice.ActualText);
    }

    [Fact]
    public void Evaluate_DepartureWakeIntervalWithoutCwtProof_RecordsAdvisoryEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake && e.Title == "Departure wake interval");
        SoloTrainingEvent advisory = Assert.Single(
            notices,
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing"
        );
        Assert.Equal(follower.Callsign, advisory.Callsigns[0]);
        Assert.Equal(lead.Callsign, advisory.Callsigns[1]);
        Assert.Contains("7110.65 §2-1-20", advisory.RuleReference);
    }

    [Fact]
    public void Evaluate_CwtProofSuppressesSingleWakeAdvisoryContext()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);
        evaluator.RecordControllerCommand(
            follower,
            SingleCommand(new ClearedForTakeoffCommand(new DefaultDeparture()) { CautionWakeTurbulence = true }),
            159,
            [lead, follower]
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake && e.Title == "Departure wake interval");
        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_BareCwtProofSuppressesCurrentSingleWakeAdvisoryContext()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> first = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);
        Assert.Contains(first, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");

        evaluator.RecordControllerCommand(follower, SingleCommand(new WakeAdvisoryCommand()), scenarioElapsedSeconds: 161, [lead, follower]);
        List<SoloTrainingEvent> second = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 162, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 162, new ApproachReportData([], [], 162, "N/A"), AircraftDebriefContext.Empty);

        Assert.DoesNotContain(second, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
        Assert.DoesNotContain(
            report.ActiveEvents,
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing"
        );
    }

    [Fact]
    public void Evaluate_EarlyBareCwtProofDoesNotSuppressLaterWakeAdvisoryContext()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);
        evaluator.RecordControllerCommand(follower, SingleCommand(new WakeAdvisoryCommand()), scenarioElapsedSeconds: 120, [lead, follower]);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_QueuedCwtProofDoesNotCountBeforeDispatch()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);
        var queuedCommand = new CompoundCommand([new ParsedBlock(null, [new WaitCommand(10)]), new ParsedBlock(null, [new WakeAdvisoryCommand()])]);
        evaluator.RecordControllerCommand(follower, queuedCommand, scenarioElapsedSeconds: 159, [lead, follower]);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_WakeDirectiveSuppressesMatchingWakeIntervalButKeepsAdvisoryRequirement()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 100,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(SuppressWakeIntervalRule())
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 160,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(SuppressWakeIntervalRule())
        );

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake && e.Title == "Departure wake interval");
        SoloTrainingEvent advisory = Assert.Single(
            notices,
            e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing"
        );
        Assert.Equal(follower.Callsign, advisory.Callsigns[0]);
        Assert.Equal(lead.Callsign, advisory.Callsigns[1]);
        Assert.Contains("facility directive", advisory.RuleReference);
    }

    [Fact]
    public void Evaluate_WakeDirectiveDoesNotSuppressNonMatchingCwtCategory()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 100,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(NonMatchingCwtRule())
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 160,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(NonMatchingCwtRule())
        );

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake && e.Title == "Departure wake interval");
    }

    [Fact]
    public void Evaluate_WakeDirectiveRequiresAdvisoryWhenWakeIntervalIsSatisfied()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 100,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(RequireWakeAdvisoryRule())
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 230,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(RequireWakeAdvisoryRule())
        );

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_WakeDirectiveAdvisoryIsSuppressedByCwtProof()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 100,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(RequireWakeAdvisoryRule())
        );
        evaluator.RecordControllerCommand(
            follower,
            SingleCommand(new ClearedForTakeoffCommand(new DefaultDeparture()) { CautionWakeTurbulence = true }),
            scenarioElapsedSeconds: 229,
            [lead, follower]
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 230,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(RequireWakeAdvisoryRule())
        );

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_WakeDirectiveSuppressesAdvisoryOnly()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 100,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(SuppressWakeAdvisoryRule())
        );

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate(
            [lead, follower],
            scenarioElapsedSeconds: 160,
            AirspaceDatabase.Default,
            WakeDirectiveServiceContext(SuppressWakeAdvisoryRule())
        );

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake && e.Title == "Departure wake interval");
        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_DepartureWakeIntervalAfterRequiredTime_DoesNotRecordViolation()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 221, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 221, new ApproachReportData([], [], 221, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_DepartureWakeIntervalBeforeRequiredTime_DoesNotRecordWhenCwtDistanceExists()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 6.0 * GeoMath.FeetPerNm);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 160, new ApproachReportData([], [], 160, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_ParallelRunwayUnderWakeThreshold_AppliesDepartureWakeInterval()
    {
        RunwayInfo leadRunway = CreateRunway();
        RunwayInfo followerRunway = CreateParallelRunway("28L", offsetFt: 1000);
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(leadRunway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, leadRunway, new TakeoffPhase());
        AircraftState follower = CreateAircraft(
            "SWA2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(followerRunway, 0),
            altitude: 10,
            isOnGround: true
        );
        SetPhase(follower, followerRunway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(leadRunway, leadRunway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, leadRunway, new InitialClimbPhase());
        SetPhase(follower, followerRunway, new TakeoffPhase());

        SoloTrainingEvent notice = Assert.Single(
            evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default),
            e => e.Category == SoloTrainingEventCategory.RunwayWake
        );
        Assert.Contains("7110.65 §3-9-6(f)", notice.RuleReference);
        Assert.Contains("parallel runways less than 2,500 ft", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_ParallelRunwayOutsideWakeThreshold_DoesNotApplyDepartureWakeInterval()
    {
        RunwayInfo leadRunway = CreateRunway();
        RunwayInfo followerRunway = CreateParallelRunway("28L", offsetFt: 3000);
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(leadRunway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, leadRunway, new TakeoffPhase());
        AircraftState follower = CreateAircraft(
            "SWA2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(followerRunway, 0),
            altitude: 10,
            isOnGround: true
        );
        SetPhase(follower, followerRunway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(leadRunway, leadRunway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, leadRunway, new InitialClimbPhase());
        SetPhase(follower, followerRunway, new TakeoffPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 160, new ApproachReportData([], [], 160, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_IntersectionDepartureWakeInterval_UsesSection397()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("UAL1", "B752", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("N222BB", "C172", flightRules: "VFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        SoloTrainingEvent notice = Assert.Single(
            evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 220, AirspaceDatabase.Default),
            e => e.Category == SoloTrainingEventCategory.RunwayWake
        );
        Assert.Contains("7110.65 §3-9-7(a)", notice.RuleReference);
        Assert.Contains("3 minutes", notice.RequiredText);
        Assert.Contains("120 seconds", notice.ActualText);
    }

    [Fact]
    public void Evaluate_IntersectionDepartureWakeIntervalWithoutMileAlternative_ReportsTimeOnly()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("FFT1", "A320", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("N222BB", "C172", flightRules: "VFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        SoloTrainingEvent notice = Assert.Single(
            evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default),
            e => e.Category == SoloTrainingEventCategory.RunwayWake
        );
        Assert.Contains("7110.65 §3-9-7(a)", notice.RuleReference);
        Assert.Contains("3 minutes", notice.RequiredText);
        Assert.DoesNotContain("CWT spacing", notice.RequiredText);
    }

    [Fact]
    public void Evaluate_TerminalApproachCwtSpacingInsideRequiredDistance_RecordsRunwayWakeSafetyEvent()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("UAE1", "A388", flightRules: "IFR", PositionOnRunway(runway, -100), altitude: 100, isOnGround: false);
        SetPhase(lead, runway, new FinalApproachPhase());
        AircraftState follower = CreateAircraft(
            "SWA2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(runway, -6.0 * GeoMath.FeetPerNm),
            altitude: 700,
            isOnGround: false
        );
        SetPhase(follower, runway, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 300, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 0);
        SetPhase(lead, runway, new LandingPhase());

        SoloTrainingEvent notice = Assert.Single(
            evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 301, AirspaceDatabase.Default),
            e => e.Category == SoloTrainingEventCategory.RunwayWake
        );
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, notice.Category);
        Assert.Contains("7110.65 §5-5-4(i)", notice.RuleReference);
        Assert.Contains("7 NM", notice.RequiredText);
        Assert.Contains("6.0 NM", notice.ActualText);
    }

    [Fact]
    public void Evaluate_TerminalApproachCwtSpacingAtRequiredDistance_DoesNotRecordViolation()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("UAE1", "A388", flightRules: "IFR", PositionOnRunway(runway, -100), altitude: 100, isOnGround: false);
        SetPhase(lead, runway, new FinalApproachPhase());
        AircraftState follower = CreateAircraft(
            "SWA2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(runway, -8.0 * GeoMath.FeetPerNm),
            altitude: 700,
            isOnGround: false
        );
        SetPhase(follower, runway, new FinalApproachPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 300, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, 0);
        SetPhase(lead, runway, new LandingPhase());

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 301, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 301, new ApproachReportData([], [], 301, "N/A"), AircraftDebriefContext.Empty);
        Assert.Empty(notices);
        Assert.Empty(report.Timeline);
    }

    [Fact]
    public void Evaluate_ApproachWakeDirectiveAdvisory_DedupesAcrossRepeatedTicks()
    {
        // Spacing is satisfied (8 NM >= the 7 NM §5-5-4(i) requirement), so there is no runway/wake
        // violation. A facility directive requires the wake advisory anyway, so the only finding is the
        // directive-required "Wake turbulence advisory missing" note. That note must be one stable finding
        // for the encounter, not a fresh one every tick.
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("UAE1", "A388", flightRules: "IFR", PositionOnRunway(runway, -100), altitude: 100, isOnGround: false);
        SetPhase(lead, runway, new FinalApproachPhase());
        AircraftState follower = CreateAircraft(
            "SWA2",
            "B738",
            flightRules: "IFR",
            PositionOnRunway(runway, -8.0 * GeoMath.FeetPerNm),
            altitude: 700,
            isOnGround: false
        );
        SetPhase(follower, runway, new FinalApproachPhase());

        var serviceContext = new SoloTrainingServiceContext(
            new InitialContactEligibilityContext(null, null, "ZOA", "KOAK", InitialContactTransferCatalog.Empty),
            new WakeDirectiveCatalog([ApproachWakeRequireAdvisoryRule()]),
            null,
            AsdexSafetyLogicSeed.Empty,
            SoloTrainingServiceContext.NoSimulatedTower
        )
        {
            PilotContacts = PilotContactRoster.Empty,
        };

        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 300, AirspaceDatabase.Default, serviceContext);

        lead.Position = PositionOnRunway(runway, 0);
        SetPhase(lead, runway, new LandingPhase());

        List<SoloTrainingEvent> first = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 301, AirspaceDatabase.Default, serviceContext);
        List<SoloTrainingEvent> second = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 302, AirspaceDatabase.Default, serviceContext);
        SoloTrainingReportData report = evaluator.BuildReport(true, 302, new ApproachReportData([], [], 302, "N/A"), AircraftDebriefContext.Empty);

        Assert.Contains(first, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
        Assert.DoesNotContain(second, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
        Assert.Single(report.Timeline, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Wake turbulence advisory missing");
    }

    [Fact]
    public void Evaluate_WakeIntervalViolation_DedupesAcrossRepeatedTicks()
    {
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("BAW1", "B744", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("SWA2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 100, AirspaceDatabase.Default);

        lead.Position = PositionOnRunway(runway, runway.PavementLengthFt + 100);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());

        List<SoloTrainingEvent> first = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 160, AirspaceDatabase.Default);
        List<SoloTrainingEvent> second = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 161, AirspaceDatabase.Default);
        SoloTrainingReportData report = evaluator.BuildReport(true, 161, new ApproachReportData([], [], 161, "N/A"), AircraftDebriefContext.Empty);

        Assert.Single(first, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Empty(second);
        Assert.Single(report.Timeline, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Single(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    [Fact]
    public void Debrief_TopFindingFlipsByExposure_NoteMustNotBeStale()
    {
        AircraftState x = CreateAircraft("NX", "C172", flightRules: "IFR", new LatLon(37.6213, -122.3790), altitude: 5000, isOnGround: false);
        AircraftState y = CreateAircraft(
            "NY",
            "C172",
            flightRules: "IFR",
            GeoMath.ProjectPoint(x.Position, new TrueHeading(90), 2.5),
            altitude: 5000,
            isOnGround: false
        );
        AircraftState z = CreateAircraft("NZ", "C172", flightRules: "VFR", x.Position, altitude: 5000, isOnGround: false);
        var evaluator = new SoloTrainingEvaluator();
        var debriefContext = new AircraftDebriefContext([x, z], [], "SFO");

        evaluator.Evaluate([x, y], scenarioElapsedSeconds: 0, AirspaceDatabase.Default);
        evaluator.Evaluate([x, y, z], scenarioElapsedSeconds: 50, AirspaceDatabase.Default);
        evaluator.Evaluate([x, z], scenarioElapsedSeconds: 60, AirspaceDatabase.Default);
        SoloTrainingReportData first = evaluator.BuildReport(true, 60, new ApproachReportData([], [], 60, "N/A"), debriefContext);

        AircraftDebriefData firstRow = Assert.Single(first.AircraftDebriefs, r => r.Callsign == "NX");
        Assert.StartsWith("Safety: IFR radar separation loss", firstRow.CoachingNote);

        evaluator.Evaluate([x, z], scenarioElapsedSeconds: 120, AirspaceDatabase.Default);
        SoloTrainingReportData second = evaluator.BuildReport(true, 120, new ApproachReportData([], [], 120, "N/A"), debriefContext);

        AircraftDebriefData secondRow = Assert.Single(second.AircraftDebriefs, r => r.Callsign == "NX");
        Assert.StartsWith("Safety: Class B", secondRow.CoachingNote);
    }

    [Fact]
    public void BuildReport_ActiveFindingGrowsWithoutWinnerChange_ReusesCachedDebriefList()
    {
        (AircraftState x, AircraftState y) = CreateConflictingIfrPair();
        var evaluator = new SoloTrainingEvaluator();
        var debriefContext = new AircraftDebriefContext([x, y], [], "SFO");

        evaluator.Evaluate([x, y], scenarioElapsedSeconds: 60, AirspaceDatabase.Default);
        SoloTrainingReportData first = evaluator.BuildReport(true, 60, new ApproachReportData([], [], 60, "N/A"), debriefContext);

        evaluator.Evaluate([x, y], scenarioElapsedSeconds: 61, AirspaceDatabase.Default);
        SoloTrainingReportData second = evaluator.BuildReport(true, 61, new ApproachReportData([], [], 61, "N/A"), debriefContext);

        Assert.Same(first.AircraftDebriefs, second.AircraftDebriefs);
    }

    [Fact]
    public void Evaluate_GroundStudent_PairOwnedAndTunedToApproach_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();

        Assert.False(ScoresSeparation(a, b, StudentContext(SfoGround, "GND", lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_GroundStudent_PairWithOneTunedToTheStudent_IsScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.TunedPosition = null;

        Assert.True(ScoresSeparation(a, b, StudentContext(SfoGround, "GND", lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_TowerStudent_PairWithOneTrackTheStudentOwns_IsScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.Track.Owner = SfoTower;
        a.HasMadeInitialContact = false;

        Assert.True(ScoresSeparation(a, b, StudentContext(SfoTower, "TWR", lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_TowerStudent_TrafficTunedToTheGroundTheyWork_IsScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.TunedPosition = SfoGround;

        Assert.True(ScoresSeparation(a, b, StudentContext(SfoTower, "TWR", lowestWorked: AtcPositionLevel.Ground)));
    }

    [Fact]
    public void Evaluate_TowerStudent_TrafficTunedToAGroundTheyDoNotWork_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.TunedPosition = SfoGround;

        Assert.False(ScoresSeparation(a, b, StudentContext(SfoTower, "TWR", lowestWorked: AtcPositionLevel.Tower)));
        Assert.False(ScoresSeparation(a, b, StudentContext(SfoTower, "TWR", lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_PairBeforeFirstContact_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.TunedPosition = null;
        a.Track.Owner = null;
        a.HasMadeInitialContact = false;

        Assert.False(ScoresSeparation(a, b, StudentContext(SfoGround, "GND", lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_PairTransferredAwayBeforeTheLoss_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        SoloTrainingServiceContext context = StudentContext(SfoGround, "GND", lowestWorked: null);
        a.TunedPosition = null;
        LatLon conflictingPosition = b.Position;
        b.Position = GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 20.0);
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default, context);

        a.TunedPosition = NctApproach;
        b.Position = conflictingPosition;
        List<SoloTrainingEvent> notices = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 11, AirspaceDatabase.Default, context);

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.Separation);
    }

    [Fact]
    public void Evaluate_StudentTransfersAwayDuringTheLoss_FindingStopsBeingActive()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        SoloTrainingServiceContext context = StudentContext(SfoGround, "GND", lowestWorked: null);
        a.TunedPosition = null;
        var evaluator = new SoloTrainingEvaluator();
        List<SoloTrainingEvent> first = evaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default, context);

        a.TunedPosition = NctApproach;
        evaluator.Evaluate([a, b], scenarioElapsedSeconds: 11, AirspaceDatabase.Default, context);
        SoloTrainingReportData report = evaluator.BuildReport(true, 11, new ApproachReportData([], [], 11, "N/A"), AircraftDebriefContext.Empty);

        Assert.Contains(first, e => e.Category == SoloTrainingEventCategory.Separation);
        Assert.DoesNotContain(report.ActiveEvents, e => e.Category == SoloTrainingEventCategory.Separation);
    }

    [Fact]
    public void Evaluate_NoStudentPosition_PairTunedToNamedPositions_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();

        Assert.False(ScoresSeparation(a, b, StudentContext(student: null, positionType: null, lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_NoStudentPosition_PairOnNoNamedFrequencyAfterContact_IsScored()
    {
        (AircraftState a, AircraftState b) = CreateConflictingIfrPair();

        Assert.True(ScoresSeparation(a, b, StudentContext(student: null, positionType: null, lowestWorked: null)));
    }

    [Fact]
    public void Evaluate_GroundStudent_DepartureBehindDepartureOnTheTowersFrequency_IsNotScored() =>
        Assert.DoesNotContain(DepartureBehindDeparture(OakTower), e => e.Category == SoloTrainingEventCategory.RunwayWake);

    [Fact]
    public void Evaluate_GroundStudent_DepartureBehindDepartureOnTheStudentsFrequency_IsScored() =>
        Assert.Contains(DepartureBehindDeparture(tunedTo: null), e => e.Category == SoloTrainingEventCategory.RunwayWake);

    [Fact]
    public void Evaluate_GroundStudent_RejectedTakeoffOnTheTowersFrequency_IsNotScored() =>
        Assert.DoesNotContain(AutoRejectedTakeoff(OakTower), e => e.Title == "Departure rejected its takeoff for a runway occupant");

    [Fact]
    public void Evaluate_GroundStudent_RejectedTakeoffOnTheStudentsFrequency_IsScored() =>
        Assert.Contains(AutoRejectedTakeoff(tunedTo: null), e => e.Title == "Departure rejected its takeoff for a runway occupant");

    [Fact]
    public void BuildReport_TowerStudent_ApproachEstablishedOnTheApproachFrequency_LosesNoApproachPoints() =>
        Assert.Equal(0, FailedApproachPointsLost(NctApproach, NctApproach));

    [Fact]
    public void BuildReport_TowerStudent_ApproachEstablishedOnTheStudentsFrequencyThenRetunedAway_StillLosesApproachPoints() =>
        Assert.Equal(8, FailedApproachPointsLost(tunedAtEstablishment: null, tunedAfter: NctApproach));

    [Fact]
    public void BuildReport_TowerStudent_ApproachEstablishedElsewhereThenRetunedToTheStudent_LosesNoApproachPoints() =>
        Assert.Equal(0, FailedApproachPointsLost(tunedAtEstablishment: NctApproach, tunedAfter: null));

    [Fact]
    public void Evaluate_TowerStudent_TrafficTunedToAnAiStaffedGroundInTheirRange_IsNotScored()
    {
        (AircraftState a, AircraftState b) = ApproachControllersConflictingPair();
        a.TunedPosition = SfoGround;
        b.TunedPosition = SfoGround;
        var aiGround = new AiPositionConfig(ControlRole.Ground, SfoGround, null, "sfo-gnd", SfoGround.Callsign, "SFO Ground", "SFO", ["KSFO"]);
        var range = new StudentWorkedRange(AtcPositionLevel.Tower, AtcPositionLevel.Ground, []);
        SoloTrainingServiceContext context = StudentContext(SfoTower, "TWR", lowestWorked: AtcPositionLevel.Ground) with
        {
            PilotContacts = PilotContactRoster.Build(soloTrainingMode: true, SfoTower, "TWR", range, [aiGround], artccConfig: null),
        };

        Assert.False(ScoresSeparation(a, b, context));
    }

    [Fact]
    public void BuildReport_TowerStudent_ApproachEstablishedOnTheStudentsFrequency_LosesApproachPoints() =>
        Assert.Equal(8, FailedApproachPointsLost(tunedAtEstablishment: null, tunedAfter: null));

    [Theory]
    [InlineData(null, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void Issue_RtisRecordsProofOnlyForACommandNotJudgedSomeoneElses(bool? issuedByStudent, int advisoriesNeeded)
    {
        (AircraftState a, AircraftState b) = CreateClosingIfrPair();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = NewScenario(soloTrainingMode: true, elapsedSeconds: 5),
        };
        engine.World.AddAircraft(a);
        engine.World.AddAircraft(b);
        var input = new ActionInput(a.Callsign, $"RTIS 12 5 W {b.AircraftType} 050", SimulationEngine.LocalConnectionId, Initials: "", Baked: null)
        {
            IssuedByStudent = issuedByStudent,
        };

        CommandResult result = engine.Actions.Issue(input).Result;
        List<SoloTrainingEvent> notices = engine.SoloTrainingEvaluator.Evaluate([a, b], scenarioElapsedSeconds: 10, AirspaceDatabase.Default);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            advisoriesNeeded,
            notices.Count(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual && e.Title == "Traffic advisory needed")
        );
    }

    private static readonly TrackOwner SfoGround = TrackOwner.CreateNonNas("SFO_GND");
    private static readonly TrackOwner SfoTower = TrackOwner.CreateStars("SFO_TWR", "SFO", 3, "T");
    private static readonly TrackOwner OakGround = TrackOwner.CreateNonNas("OAK_GND");
    private static readonly TrackOwner OakTower = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
    private static readonly TrackOwner NctApproach = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");

    /// <summary>The conflicting IFR pair, both the approach controller's: its tracks, tuned to its frequency.</summary>
    private static (AircraftState A, AircraftState B) ApproachControllersConflictingPair()
    {
        (AircraftState a, AircraftState b) = CreateConflictingIfrPair();
        foreach (AircraftState aircraft in new[] { a, b })
        {
            aircraft.Track.Owner = NctApproach;
            aircraft.TunedPosition = NctApproach;
        }

        return (a, b);
    }

    /// <summary>A solo context for <paramref name="student"/>, working down to <paramref name="lowestWorked"/> when one is given.</summary>
    private static SoloTrainingServiceContext StudentContext(TrackOwner? student, string? positionType, AtcPositionLevel? lowestWorked)
    {
        StudentWorkedRange? range =
            (student is not null) && (lowestWorked is { } lowest)
                ? new StudentWorkedRange(AtcPositionLevels.LevelOf(student.Callsign)!.Value, lowest, [])
                : null;
        return new SoloTrainingServiceContext(
            new InitialContactEligibilityContext(student, positionType, "ZOA", "KSFO", InitialContactTransferCatalog.Empty),
            WakeDirectiveCatalog.Empty,
            null,
            AsdexSafetyLogicSeed.Empty,
            SoloTrainingServiceContext.NoSimulatedTower
        )
        {
            PilotContacts = PilotContactRoster.Build(soloTrainingMode: true, student, positionType, range, [], artccConfig: null),
        };
    }

    private static bool ScoresSeparation(AircraftState a, AircraftState b, SoloTrainingServiceContext context) =>
        new SoloTrainingEvaluator()
            .Evaluate([a, b], scenarioElapsedSeconds: 100, AirspaceDatabase.Default, context)
            .Any(e => e.Category == SoloTrainingEventCategory.Separation);

    /// <summary>
    /// A departure rolls behind one still short of the departure end, both tuned to <paramref name="tunedTo"/>, under a Ground student.
    /// </summary>
    private static List<SoloTrainingEvent> DepartureBehindDeparture(TrackOwner? tunedTo)
    {
        SoloTrainingServiceContext context = StudentContext(OakGround, "GND", lowestWorked: null);
        RunwayInfo runway = CreateRunway();
        AircraftState lead = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1000), altitude: 10, isOnGround: true);
        SetPhase(lead, runway, new TakeoffPhase());
        AircraftState follower = CreateAircraft("UAL2", "B738", flightRules: "IFR", PositionOnRunway(runway, 0), altitude: 10, isOnGround: true);
        SetPhase(follower, runway, new LinedUpAndWaitingPhase());
        lead.TunedPosition = tunedTo;
        follower.TunedPosition = tunedTo;
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 10, AirspaceDatabase.Default, context);

        lead.Position = PositionOnRunway(runway, 2500);
        lead.IsOnGround = false;
        SetPhase(lead, runway, new InitialClimbPhase());
        SetPhase(follower, runway, new TakeoffPhase());
        return evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 11, AirspaceDatabase.Default, context);
    }

    /// <summary>A departure tuned to <paramref name="tunedTo"/> rejects its takeoff for a runway occupant, under a Ground student.</summary>
    private static List<SoloTrainingEvent> AutoRejectedTakeoff(TrackOwner? tunedTo)
    {
        RunwayInfo runway = CreateRunway();
        AircraftState departure = CreateAircraft("AAL1", "B738", flightRules: "IFR", PositionOnRunway(runway, 1500), altitude: 10, isOnGround: true);
        SetPhase(departure, runway, new RejectedTakeoffPhase(rollElapsedSeconds: 10) { AutoTriggered = true });
        departure.TunedPosition = tunedTo;
        return new SoloTrainingEvaluator().Evaluate(
            [departure],
            scenarioElapsedSeconds: 10,
            AirspaceDatabase.Default,
            StudentContext(OakGround, "GND", lowestWorked: null)
        );
    }

    /// <summary>
    /// The Approaches points a tower student loses for an F approach established while tuned to
    /// <paramref name="tunedAtEstablishment"/>, then tuned to <paramref name="tunedAfter"/> for one more evaluation.
    /// </summary>
    private static int FailedApproachPointsLost(TrackOwner? tunedAtEstablishment, TrackOwner? tunedAfter)
    {
        AircraftState arrival = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(37.70, -122.10), altitude: 3000, isOnGround: false);
        arrival.TunedPosition = tunedAtEstablishment;
        var score = new ApproachScore
        {
            Callsign = arrival.Callsign,
            AircraftType = arrival.AircraftType,
            ApproachId = "I28R",
            RunwayId = "28R",
            AirportCode = "KOAK",
            EstablishedAtSeconds = 50,
        };
        arrival.ActiveApproachScore = score;
        var evaluator = new SoloTrainingEvaluator();
        SoloTrainingServiceContext context = StudentContext(OakTower, "TWR", lowestWorked: null);
        evaluator.Evaluate([arrival], scenarioElapsedSeconds: 50, AirspaceDatabase.Default, context);
        arrival.TunedPosition = tunedAfter;
        evaluator.Evaluate([arrival], scenarioElapsedSeconds: 51, AirspaceDatabase.Default, context);

        var approaches = new ApproachReportData([new ScoredApproach(score, "F", null)], [], 60, "F");
        SoloTrainingReportData report = evaluator.BuildReport(true, 60, approaches, AircraftDebriefContext.Empty);
        return report.ScoreBuckets.Single(bucket => bucket.Name == "Approaches").PointsLost;
    }

    private static AircraftState CreateAircraft(
        string callsign,
        string type,
        string flightRules,
        LatLon position,
        double altitude,
        bool isOnGround
    ) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = position,
            TrueHeading = new TrueHeading(90),
            TrueTrack = new TrueHeading(90),
            Altitude = altitude,
            IndicatedAirspeed = 180,
            IsOnGround = isOnGround,
            HasMadeInitialContact = true,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                AircraftType = type,
                FlightRules = flightRules,
            },
        };

    // VFR-on-top: an IFR flight plan carrying the VFR-on-top altitude notation.
    private static AircraftState CreateOtpAircraft(string callsign, LatLon position, double altitude)
    {
        AircraftState ac = CreateAircraft(callsign, "C172", flightRules: "IFR", position, altitude, isOnGround: false);
        ac.FlightPlan.Altitude = PlannedAltitude.Otp(null);
        return ac;
    }

    private static (AircraftState A, AircraftState B) CreateConflictingIfrPair()
    {
        AircraftState a = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(37.6213, -122.3790), altitude: 5000, isOnGround: false);
        AircraftState b = CreateAircraft(
            "UAL2",
            "A320",
            flightRules: "IFR",
            GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 2.5),
            altitude: 5000,
            isOnGround: false
        );
        return (a, b);
    }

    private static (AircraftState A, AircraftState B) CreateClosingIfrPair()
    {
        AircraftState a = CreateAircraft("AAL1", "B738", flightRules: "IFR", new LatLon(37.6213, -122.3790), altitude: 5000, isOnGround: false);
        AircraftState b = CreateAircraft(
            "UAL2",
            "A320",
            flightRules: "IFR",
            GeoMath.ProjectPoint(a.Position, new TrueHeading(90), 5.0),
            altitude: 5000,
            isOnGround: false
        );
        a.TrueHeading = new TrueHeading(90);
        a.TrueTrack = new TrueHeading(90);
        b.TrueHeading = new TrueHeading(270);
        b.TrueTrack = new TrueHeading(270);
        return (a, b);
    }

    private static SoloTrainingServiceContext WakeDirectiveServiceContext(params WakeDirectiveRule[] rules) =>
        new(
            new InitialContactEligibilityContext(null, null, "ZOA", "KOAK", InitialContactTransferCatalog.Empty),
            new WakeDirectiveCatalog(rules),
            null,
            AsdexSafetyLogicSeed.Empty,
            SoloTrainingServiceContext.NoSimulatedTower
        )
        {
            PilotContacts = PilotContactRoster.Empty,
        };

    private static WakeDirectiveRule SuppressWakeIntervalRule() =>
        WakeDirectiveRule("test-suppress-wake-interval", WakeDirectiveEffect.SuppressWakeInterval, WakeDirectiveEffect.RequireWakeAdvisory);

    private static WakeDirectiveRule RequireWakeAdvisoryRule() =>
        WakeDirectiveRule("test-require-wake-advisory", WakeDirectiveEffect.RequireWakeAdvisory);

    private static WakeDirectiveRule SuppressWakeAdvisoryRule() =>
        WakeDirectiveRule("test-suppress-wake-advisory", WakeDirectiveEffect.SuppressWakeAdvisory);

    private static WakeDirectiveRule ApproachWakeRequireAdvisoryRule() =>
        new()
        {
            Id = "test-approach-wake-require-advisory",
            Operation = WakeDirectiveOperation.ApproachBehindArrival,
            Relation = WakeDirectiveRelation.SameRunway,
            Effects = [WakeDirectiveEffect.RequireWakeAdvisory],
            RuleReference = "7110.65 §2-1-20; facility directive",
            Notes = "Unit test directive",
        };

    private static WakeDirectiveRule NonMatchingCwtRule() =>
        new()
        {
            Id = "test-nonmatching-cwt",
            ArtccId = "ZOA",
            AirportId = "KOAK",
            Runways = ["28R"],
            Operation = WakeDirectiveOperation.DepartureBehindDeparture,
            Relation = WakeDirectiveRelation.SameRunway,
            PrecedingCwt = ['B'],
            SucceedingCwt = ['I'],
            SourceRuleReferences = ["7110.65 §3-9-6(f)"],
            Effects = [WakeDirectiveEffect.SuppressWakeInterval],
            RuleReference = "7110.65 §2-1-20; facility directive",
            Notes = "Unit test directive",
        };

    private static WakeDirectiveRule WakeDirectiveRule(string id, params WakeDirectiveEffect[] effects) =>
        new()
        {
            Id = id,
            ArtccId = "ZOA",
            AirportId = "KOAK",
            Runways = ["28R"],
            Operation = WakeDirectiveOperation.DepartureBehindDeparture,
            Relation = WakeDirectiveRelation.SameRunway,
            PrecedingCwt = ['B'],
            SucceedingCwt = ['F'],
            SourceRuleReferences = ["7110.65 §3-9-6(f)"],
            Effects = [.. effects],
            RuleReference = "7110.65 §2-1-20; facility directive",
            Notes = "Unit test directive",
        };

    private static CompoundCommand SingleCommand(ParsedCommand command) => new([new ParsedBlock(null, [command])]);

    private static SimScenarioState NewScenario(bool soloTrainingMode, double elapsedSeconds) =>
        new()
        {
            ScenarioId = "solo-training-evaluator-test",
            ScenarioName = "Solo Training Evaluator Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            ElapsedSeconds = elapsedSeconds,
            SoloTrainingMode = soloTrainingMode,
        };

    private static string BuildReplayProofScenarioJson() =>
        """
            {
              "name": "Replay Proof Scenario",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "test-ac-1",
                  "aircraftId": "AAL1",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": 37.6213, "lon": -122.3790 },
                    "altitude": 5000,
                    "heading": 90,
                    "speed": 180
                  },
                  "flightplan": {
                    "rules": "VFR",
                    "departure": "KSFO",
                    "destination": "KOAK",
                    "cruiseAltitude": 5000,
                    "cruiseSpeed": 250,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "B738"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "airportId": "OAK",
                  "difficulty": "Easy"
                },
                {
                  "id": "test-ac-2",
                  "aircraftId": "UAL2",
                  "aircraftType": "A320",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": 37.6213, "lon": -122.3350 },
                    "altitude": 5000,
                    "heading": 270,
                    "speed": 180
                  },
                  "flightplan": {
                    "rules": "VFR",
                    "departure": "KSJC",
                    "destination": "KOAK",
                    "cruiseAltitude": 5000,
                    "cruiseSpeed": 220,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "A320"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "airportId": "OAK",
                  "difficulty": "Easy"
                }
              ]
            }
            """;

    private static RunwayInfo CreateRunway() =>
        new()
        {
            AirportId = "KOAK",
            Id = new RunwayIdentifier("28R", "10L"),
            Designator = "28R",
            Lat1 = 37.721300,
            Lon1 = -122.220000,
            Elevation1Ft = 10,
            TrueHeading1 = new TrueHeading(90),
            Lat2 = 37.721300,
            Lon2 = -122.190000,
            Elevation2Ft = 10,
            TrueHeading2 = new TrueHeading(270),
            WidthFt = 150,
        };

    private static RunwayInfo CreateParallelRunway(string designator, double offsetFt)
    {
        RunwayInfo baseRunway = CreateRunway();
        LatLon start = GeoMath.ProjectPoint(new LatLon(baseRunway.Lat1, baseRunway.Lon1), new TrueHeading(0), offsetFt / GeoMath.FeetPerNm);
        LatLon end = GeoMath.ProjectPoint(new LatLon(baseRunway.Lat2, baseRunway.Lon2), new TrueHeading(0), offsetFt / GeoMath.FeetPerNm);
        return new RunwayInfo
        {
            AirportId = baseRunway.AirportId,
            Id = new RunwayIdentifier(designator, "10R"),
            Designator = designator,
            Lat1 = start.Lat,
            Lon1 = start.Lon,
            Elevation1Ft = baseRunway.Elevation1Ft,
            TrueHeading1 = baseRunway.TrueHeading1,
            Lat2 = end.Lat,
            Lon2 = end.Lon,
            Elevation2Ft = baseRunway.Elevation2Ft,
            TrueHeading2 = baseRunway.TrueHeading2,
            WidthFt = baseRunway.WidthFt,
        };
    }

    private static RunwayInfo CreateCrossingRunway() =>
        new()
        {
            AirportId = "KOAK",
            Id = new RunwayIdentifier("18", "36"),
            Designator = "18",
            Lat1 = 37.735000,
            Lon1 = -122.205000,
            Elevation1Ft = 10,
            TrueHeading1 = new TrueHeading(180),
            Lat2 = 37.707600,
            Lon2 = -122.205000,
            Elevation2Ft = 10,
            TrueHeading2 = new TrueHeading(0),
            WidthFt = 150,
        };

    private static RunwayInfo CreateProjectedConvergingRunway() =>
        new()
        {
            AirportId = "KOAK",
            Id = new RunwayIdentifier("16", "34"),
            Designator = "16",
            Lat1 = 37.735000,
            Lon1 = -122.205000,
            Elevation1Ft = 10,
            TrueHeading1 = new TrueHeading(160),
            Lat2 = 37.725000,
            Lon2 = -122.195000,
            Elevation2Ft = 10,
            TrueHeading2 = new TrueHeading(340),
            WidthFt = 150,
        };

    private static RunwayInfo CreateNonIntersectingConvergingRunway() =>
        new()
        {
            AirportId = "KOAK",
            Id = new RunwayIdentifier("16", "34"),
            Designator = "16",
            Lat1 = 37.735000,
            Lon1 = -122.245000,
            Elevation1Ft = 10,
            TrueHeading1 = new TrueHeading(160),
            Lat2 = 37.707600,
            Lon2 = -122.215000,
            Elevation2Ft = 10,
            TrueHeading2 = new TrueHeading(340),
            WidthFt = 150,
        };

    private static LatLon PositionOnRunway(RunwayInfo runway, double alongFt) =>
        GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, alongFt / GeoMath.FeetPerNm);

    private static void SetPhase(AircraftState aircraft, RunwayInfo runway, Phase phase)
    {
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(phase);
    }
}
