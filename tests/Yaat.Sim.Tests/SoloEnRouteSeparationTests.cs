using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Authoring;
using Yaat.Sim.Tests.Simulation.Asdex;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests;

/// <summary>
/// The horizontal minimum an IFR pair is scored against by who works it: 5 NM under a center (7110.65 §5-5-4), 3 NM under an
/// approach control, and nothing for a pair that came from an approach control, is at least 3 NM apart and is growing.
/// </summary>
public sealed class SoloEnRouteSeparationTests
{
    private const string CenterScenarioId = "01HR2JAY7SSS096ZZP0EZ2G91A";
    private const double CruiseAltitudeFt = 35_000;

    private static readonly TrackOwner StudentCenter = TrackOwner.CreateEram("OAK_16_CTR", "ZOA", "16");
    private static readonly TrackOwner NeighbourCenter = TrackOwner.CreateEram("LAX_25_CTR", "ZLA", "25");
    private static readonly TrackOwner Approach = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");

    private static readonly TrueHeading East = new(90);
    private static readonly TrueHeading West = new(270);
    private static readonly TrueHeading AwayFromFirst = new(60);
    private static readonly TrueHeading TowardFirst = new(120);

    public SoloEnRouteSeparationTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(4.0)]
    [InlineData(4.9)]
    public void BothOwnedByTheCenter_InsideFiveMiles_IsALossOfFive(double spacingNm)
    {
        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(Pair(spacingNm, East, StudentCenter, StudentCenter), CenterStudent())));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
        Assert.Equal(1000.0, finding.RequiredVerticalFt);
        Assert.Contains("§5-5-4", finding.RuleReference);
        Assert.Matches(@"\b5 NM\b", finding.Description);
        Assert.DoesNotMatch(@"\b3 NM\b", finding.Description);
    }

    [Fact]
    public void BothOwnedByTheCenter_OutsideFiveMiles_IsNoCurrentLoss()
    {
        List<SoloTrainingEvent> notices = Evaluate(Pair(5.1, East, StudentCenter, StudentCenter), CenterStudent());

        Assert.DoesNotContain(Separation(notices), e => e.Severity == SoloTrainingEventSeverity.Safety);
    }

    [Fact]
    public void CenterPair_ConvergingToInsideFiveMilesInAMinute_IsCoached()
    {
        (AircraftState a, AircraftState b) = Pair(4.0, East, StudentCenter, StudentCenter);
        double closureInAMinuteNm = (a.GroundSpeed + b.GroundSpeed) / 60.0;
        b.Position = GeoMath.ProjectPoint(a.Position, East, closureInAMinuteNm + 4.2);
        b.TrueHeading = West;
        b.TrueTrack = West;

        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate((a, b), CenterStudent())));

        Assert.Equal(SoloTrainingEventSeverity.Coach, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void UnownedButCheckedInWithTheCenter_NeedsFiveMiles()
    {
        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(Pair(4.0, East, null, null), CenterStudent())));

        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void NeighbourCenterOwnsOne_NeedsFiveMiles()
    {
        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(Pair(4.0, East, StudentCenter, NeighbourCenter), CenterStudent())));

        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void BothOwnedByAnApproach_KeepThreeMilesForACenterStudent()
    {
        Assert.Empty(Separation(Evaluate(Pair(4.0, East, Approach, Approach), CenterStudent())));

        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(Pair(2.9, East, Approach, Approach), CenterStudent())));
        Assert.Equal(3.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void ApproachStudent_KeepsThreeMiles_WhoeverOwnsTheOther()
    {
        SoloTrainingServiceContext context = Student(Approach, "APP");
        foreach (TrackOwner? other in new[] { Approach, StudentCenter, NeighbourCenter, null })
        {
            Assert.Empty(Separation(Evaluate(Pair(4.0, East, Approach, other), context)));
            Assert.Empty(Separation(Evaluate(Pair(4.9, East, Approach, other), context)));
        }
    }

    [Fact]
    public void FirstHandedOverSecondStillWithTheApproach_Growing_StaysSpared()
    {
        (AircraftState a, AircraftState b) = Pair(3.5, AwayFromFirst, Approach, Approach);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        a.Track.Owner = StudentCenter;

        Assert.Empty(ActiveSeparation(evaluator, a, b, seconds: 101));
        Assert.Empty(ActiveSeparation(evaluator, a, b, seconds: 102));
    }

    [Fact]
    public void FromApproach_Shrinking_IsALossOfFive()
    {
        SoloTrainingEvent finding = Assert.Single(HandedOver(Pair(3.5, TowardFirst, Approach, Approach)));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void FromApproach_InsideThreeMiles_IsALoss_EvenGrowing()
    {
        SoloTrainingEvent finding = Assert.Single(HandedOver(Pair(2.9, AwayFromFirst, Approach, Approach)));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Fact]
    public void FromApproach_InTrailAtOneSpeed_IsALoss()
    {
        SoloTrainingEvent finding = Assert.Single(HandedOver(InTrail(3.5, openingKts: 0, Approach)));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Theory]
    [InlineData(6.1)]
    [InlineData(20)]
    public void FromApproach_OpeningAtSixKnotsOrMore_IsSpared(double openingKts) => Assert.Empty(HandedOver(InTrail(3.5, openingKts, Approach)));

    [Fact]
    public void FromApproach_OpeningSlowerThanSixKnots_IsALoss() => Assert.Single(HandedOver(InTrail(3.5, openingKts: 5.5, Approach)));

    [Fact]
    public void FromApproach_OppositeCoursesPassingInsideThirtySeconds_IsALossOfFive()
    {
        (AircraftState a, AircraftState b) = Pair(3.1, West, Approach, Approach);
        b.Position = GeoMath.ProjectPoint(b.Position, East, 3.0);

        SoloTrainingEvent finding = Assert.Single(HandedOver((a, b)));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void OneFromApproachTheOtherAnOverflight_Growing_IsALoss()
    {
        (AircraftState departure, AircraftState overflight) = Pair(3.5, AwayFromFirst, Approach, StudentCenter);

        SoloTrainingEvent finding = Assert.Single(HandedOver((departure, overflight)));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Fact]
    public void ArrivalTheCenterHandedDown_Growing_IsALoss()
    {
        (AircraftState departure, AircraftState arrival) = Pair(4.0, AwayFromFirst, Approach, StudentCenter);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, departure, arrival, seconds: 100);
        departure.Track.Owner = StudentCenter;
        arrival.Track.Owner = Approach;

        SoloTrainingEvent finding = Assert.Single(ActiveSeparation(evaluator, departure, arrival, seconds: 101));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Fact]
    public void FromApproach_DepartureClimbingThroughTheOther_Diverging_IsSparedThroughout()
    {
        (AircraftState a, AircraftState b) = Pair(4.0, AwayFromFirst, Approach, Approach);
        b.Altitude = a.Altitude - 1500;
        b.VerticalSpeed = 3000;
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;

        for (int second = 1; second <= 60; second++)
        {
            Assert.Empty(ActiveSeparation(evaluator, a, b, seconds: 100 + second));
            Fly(a);
            Fly(b);
        }
    }

    [Fact]
    public void FromApproach_GrowingThroughFiveMiles_RaisesNothing()
    {
        (AircraftState a, AircraftState b) = Pair(3.5, AwayFromFirst, Approach, Approach);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;

        double seconds = 100;
        foreach (double spacingNm in new[] { 3.6, 4.9, 5.0, 5.2, 5.4 })
        {
            seconds++;
            PlaceNorth(a, b, spacingNm);
            Assert.Empty(ActiveSeparation(evaluator, a, b, seconds));
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(60)]
    public void FromApproach_OnceGrownClear_IsHeldToFiveMilesAgain(double secondTrackDegrees)
    {
        (AircraftState a, AircraftState b) = Pair(3.5, AwayFromFirst, Approach, Approach);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;
        PlaceNorth(a, b, 7.0);
        Assert.Empty(ActiveSeparation(evaluator, a, b, seconds: 101));

        PlaceNorth(a, b, 4.0);
        b.TrueHeading = new TrueHeading(secondTrackDegrees);
        b.TrueTrack = b.TrueHeading;

        SoloTrainingEvent finding = Assert.Single(ActiveSeparation(evaluator, a, b, seconds: 102));
        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Fact]
    public void FromApproach_OnceGrownClear_IsHeldToFiveMilesAgain_UnderAnOverflightFarAbove()
    {
        (AircraftState a, AircraftState b) = Pair(3.5, AwayFromFirst, Approach, Approach);
        a.Altitude = 24_000;
        b.Altitude = 26_000;
        AircraftState overflight = Cruising("DAL3", GeoMath.ProjectPoint(a.Position, new TrueHeading(0), 3.5), East, StudentCenter);
        List<AircraftState> traffic = [a, b, overflight];
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, traffic, seconds: 100);
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;
        PlaceNorth(a, b, 7.0);
        Assert.Empty(ActiveSeparation(evaluator, traffic, seconds: 101));

        PlaceNorth(a, b, 4.0);
        Assert.Empty(ActiveSeparation(evaluator, traffic, seconds: 102));

        PlaceNorth(a, b, 4.2);
        b.Altitude = 24_500;
        SoloTrainingEvent finding = Assert.Single(ActiveSeparation(evaluator, traffic, seconds: 103));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
        Assert.Equal(["AAL1", "UAL2"], finding.Callsigns.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void FromApproach_OutsideFiveMilesButConverging_IsStillSparedOnceItGrowsAgain()
    {
        (AircraftState a, AircraftState b) = Pair(5.6, TowardFirst, Approach, Approach);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;
        ActiveSeparation(evaluator, a, b, seconds: 101);

        PlaceNorth(a, b, 4.0);
        b.TrueHeading = AwayFromFirst;
        b.TrueTrack = AwayFromFirst;

        Assert.Empty(ActiveSeparation(evaluator, a, b, seconds: 102));
    }

    [Fact]
    public void ResetBetweenTheApproachAndTheHandover_IsALoss()
    {
        (AircraftState a, AircraftState b) = Pair(3.5, AwayFromFirst, Approach, Approach);
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, a, b, seconds: 100);
        evaluator.Reset();
        a.Track.Owner = StudentCenter;
        b.Track.Owner = StudentCenter;

        Assert.Single(ActiveSeparation(evaluator, a, b, seconds: 101));
    }

    [Fact]
    public void CenterPairCrossingAThousandFeetApart_RaisesNothing()
    {
        Assert.Empty(Evaluate(Crossing(spacingNm: 4.0, verticalFt: 1000), CenterStudent()));
        Assert.Empty(Separation(Evaluate(Crossing(spacingNm: 1.0, verticalFt: 1000), CenterStudent())));
    }

    [Fact]
    public void CenterPairCrossingNineHundredFeetApart_IsALoss()
    {
        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(Crossing(spacingNm: 4.0, verticalFt: 900), CenterStudent())));

        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
    }

    [Fact]
    public void CenterPairSteadyJustOutsideFiveMiles_RaisesNothing() =>
        Assert.Empty(Evaluate(InTrail(5.2, openingKts: 0, StudentCenter), CenterStudent()));

    [Fact]
    public void CenterPairClosingJustOutsideFiveMiles_IsAWarning()
    {
        SoloTrainingEvent finding = Assert.Single(Separation(Evaluate(InTrail(5.2, openingKts: -5, StudentCenter), CenterStudent())));

        Assert.Equal(SoloTrainingEventSeverity.Warning, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
    }

    [Fact]
    public void CenterPairFourMilesApart_OwesNoSafetyAlertOrTrafficAdvisory()
    {
        List<SoloTrainingEvent> notices = Evaluate(Pair(4.0, East, StudentCenter, StudentCenter), CenterStudent());

        Assert.DoesNotContain(notices, e => e.Category == SoloTrainingEventCategory.AdvisoryVisual);
    }

    [Theory]
    [InlineData(2.5, "Safety alert missing")]
    [InlineData(3.2, "Traffic advisory needed")]
    public void CenterPairInsideTheProximityLimits_OwesWhatAnApproachPairDoes(double spacingNm, string expectedTitle)
    {
        List<SoloTrainingEvent> center = Advisories(Evaluate(BelowClassA(Pair(spacingNm, East, StudentCenter, StudentCenter)), CenterStudent()));
        List<SoloTrainingEvent> approach = Advisories(Evaluate(BelowClassA(Pair(spacingNm, East, Approach, Approach)), Student(Approach, "APP")));

        Assert.Equal([expectedTitle, expectedTitle], center.Select(e => e.Title));
        Assert.Equal(approach.Select(e => e.Id), center.Select(e => e.Id));
        Assert.Equal(approach.Select(e => e.Description), center.Select(e => e.Description));
    }

    [Fact]
    public void CenterScenario_TwoAircraftFourMilesApart_AreInTheSessionReport()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(
            TrainingFixtures.Read(CenterScenarioId),
            42,
            MagneticDeclination.EvaluationDateUtc,
            scenario =>
            {
                scenario.ArtccConfig = ZoaArtccConfig.Full;
                scenario.SoloTrainingMode = true;
                scenario.StudentPosition = StudentCenter;
                scenario.StudentPositionType = "CTR";
            }
        );
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        AircraftState first = Assert.IsType<AircraftState>(engine.FindAircraft("SWA2129"));
        AircraftState second = Assert.IsType<AircraftState>(engine.FindAircraft("SWA2236"));
        StageAtCruise(first, first.Position);
        StageAtCruise(second, GeoMath.ProjectPoint(first.Position, new TrueHeading(0), 4.0));

        engine.TickOneSecond();

        SoloTrainingReportData report = engine.SoloTrainingEvaluator.BuildReport(
            soloTrainingMode: true,
            engine.Scenario!.ElapsedSeconds,
            new ApproachReportData([], [], 100, "N/A"),
            AircraftDebriefContext.Empty
        );
        SoloTrainingEvent finding = Assert.Single(Separation(report.Timeline));
        Assert.Equal(SoloTrainingEventSeverity.Safety, finding.Severity);
        Assert.Equal(5.0, finding.RequiredHorizontalNm);
        Assert.Equal(["SWA2129", "SWA2236"], finding.Callsigns.Order(StringComparer.Ordinal));
    }

    private static void StageAtCruise(AircraftState aircraft, LatLon position)
    {
        aircraft.Position = position;
        aircraft.Altitude = CruiseAltitudeFt;
        aircraft.IndicatedAirspeed = 270;
        aircraft.TrueHeading = East;
        aircraft.TrueTrack = East;
        aircraft.Track.Owner = StudentCenter;
    }

    private static List<SoloTrainingEvent> Evaluate((AircraftState A, AircraftState B) pair, SoloTrainingServiceContext context) =>
        new SoloTrainingEvaluator().Evaluate([pair.A, pair.B], scenarioElapsedSeconds: 100, AirspaceDatabase.Default, context);

    /// <summary>
    /// The separation findings active once the aircraft an approach control owns are the center's: one evaluation as staged, one after.
    /// </summary>
    private static List<SoloTrainingEvent> HandedOver((AircraftState A, AircraftState B) pair)
    {
        var evaluator = new SoloTrainingEvaluator();
        ActiveSeparation(evaluator, pair.A, pair.B, seconds: 100);
        pair.A.Track.Owner = StudentCenter;
        pair.B.Track.Owner = StudentCenter;
        return ActiveSeparation(evaluator, pair.A, pair.B, seconds: 101);
    }

    private static List<SoloTrainingEvent> ActiveSeparation(SoloTrainingEvaluator evaluator, AircraftState a, AircraftState b, double seconds) =>
        ActiveSeparation(evaluator, [a, b], seconds);

    private static List<SoloTrainingEvent> ActiveSeparation(SoloTrainingEvaluator evaluator, List<AircraftState> traffic, double seconds)
    {
        evaluator.Evaluate(traffic, seconds, AirspaceDatabase.Default, CenterStudent());
        return Separation(
            evaluator.BuildReport(true, seconds, new ApproachReportData([], [], seconds, "N/A"), AircraftDebriefContext.Empty).ActiveEvents
        );
    }

    private static List<SoloTrainingEvent> Separation(IEnumerable<SoloTrainingEvent> events) =>
        [.. events.Where(e => e.Category == SoloTrainingEventCategory.Separation)];

    private static List<SoloTrainingEvent> Advisories(IEnumerable<SoloTrainingEvent> events) =>
        [.. events.Where(e => e.Category == SoloTrainingEventCategory.AdvisoryVisual)];

    private static SoloTrainingServiceContext CenterStudent() => Student(StudentCenter, "CTR");

    private static SoloTrainingServiceContext Student(TrackOwner student, string positionType) =>
        new(
            new InitialContactEligibilityContext(student, positionType, "ZOA", null, InitialContactTransferCatalog.Empty),
            WakeDirectiveCatalog.Empty,
            null,
            AsdexSafetyLogicSeed.Empty,
            SoloTrainingServiceContext.NoSimulatedTower
        )
        {
            PilotContacts = PilotContactRoster.Build(soloTrainingMode: true, student, positionType, null, [], artccConfig: null),
        };

    /// <summary>
    /// Two IFR jets level at FL350, the second <paramref name="spacingNm"/> north of the first: the first flies east, the second
    /// <paramref name="secondTrack"/>.
    /// </summary>
    private static (AircraftState A, AircraftState B) Pair(double spacingNm, TrueHeading secondTrack, TrackOwner? firstOwner, TrackOwner? secondOwner)
    {
        AircraftState a = Cruising("AAL1", new LatLon(36.50, -119.50), East, firstOwner);
        AircraftState b = Cruising("UAL2", GeoMath.ProjectPoint(a.Position, new TrueHeading(0), spacingNm), secondTrack, secondOwner);
        return (a, b);
    }

    /// <summary>
    /// One jet <paramref name="spacingNm"/> ahead of the other on one track, faster over the ground by <paramref name="openingKts"/>.
    /// </summary>
    private static (AircraftState A, AircraftState B) InTrail(double spacingNm, double openingKts, TrackOwner owner)
    {
        (AircraftState a, AircraftState b) = Pair(spacingNm, East, owner, owner);
        b.Position = GeoMath.ProjectPoint(a.Position, East, spacingNm);
        double wantedKts = a.GroundSpeed + openingKts;
        for (int i = 0; i < 20; i++)
        {
            b.IndicatedAirspeed *= wantedKts / b.GroundSpeed;
        }

        Assert.Equal(openingKts, b.GroundSpeed - a.GroundSpeed, precision: 3);
        return (a, b);
    }

    private static (AircraftState A, AircraftState B) Crossing(double spacingNm, double verticalFt)
    {
        (AircraftState a, AircraftState b) = Pair(spacingNm, new TrueHeading(180), StudentCenter, StudentCenter);
        b.Altitude = a.Altitude - verticalFt;
        return (a, b);
    }

    private static (AircraftState A, AircraftState B) BelowClassA((AircraftState A, AircraftState B) pair)
    {
        pair.A.Altitude = 17_000;
        pair.B.Altitude = 17_000;
        return pair;
    }

    private static void PlaceNorth(AircraftState first, AircraftState second, double spacingNm) =>
        second.Position = GeoMath.ProjectPoint(first.Position, new TrueHeading(0), spacingNm);

    private static void Fly(AircraftState aircraft)
    {
        aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueTrack, aircraft.GroundSpeed / 3600.0);
        aircraft.Altitude += aircraft.VerticalSpeed / 60.0;
    }

    private static AircraftState Cruising(string callsign, LatLon position, TrueHeading track, TrackOwner? owner)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = position,
            TrueHeading = track,
            TrueTrack = track,
            Altitude = CruiseAltitudeFt,
            IndicatedAirspeed = 270,
            HasMadeInitialContact = true,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                AircraftType = "B738",
                FlightRules = "IFR",
            },
        };
        aircraft.Track.Owner = owner;
        return aircraft;
    }
}
