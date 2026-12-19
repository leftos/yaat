using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// The turn direction the CIFP codes on a missed approach leg governs the turn onto that leg, the long way round if need be,
/// while the course-to-course turn made that way is more than 150 and at most 270 degrees: from the course flown into the
/// turn point (the final approach course at the MAP, the course into a fix) to the course flown out of it (the course from
/// the MAP or the fix, a VI or CI leg's heading), never from the aircraft's heading (KLAS ILS 26L: CA 259 to 3,200, then VI
/// 080 coded right). A turn outside those bounds, and one with no direction coded, is made the short way. A coded turn the
/// shorter way under 170 degrees is anticipated as any fly-by (KIAD RNAV 12 at ZULKA); a coded turn of at least 170 degrees
/// at a fix is flown over the fix first (KDTA VOR/DME 17 at DUDTE: 218 degrees from CF course to CF course, 179.7 by the
/// fix-to-fix bearing, which a CF leg's course replaces); a controller's direct, and the turn direction it gives, govern
/// over the coded turn. A fix the CIFP publishes as fly-over is flown over the same way even where a fly-by turn into the
/// next leg would be anticipated (KTUS RNAV 22 at LIKLE, a right turn to RYN under the cap). A fly-over flag that codes only
/// the entry to a hold does not count when the hold is skipped (KCPU RNAV 31 at WUBEB), and the FAF, MAP and last fix keep
/// the 0.5 NM arrival line (KCPU RNAV 31 at KACBY). Each go-around is flown by a C172 cleared straight in.
/// </summary>
public class MissedApproachTurnDirectionTests(ITestOutputHelper output)
{
    private static readonly Stage KlasI26L = new("KLAS", "26L", "I26LZ", "RELIN", 3800);
    private static readonly Stage KoakR10L = new("KOAK", "10L", "R10L", "ENCOL", 1800);
    private static readonly Stage KdenR35R = new("KDEN", "35R", "R35RY", "FRONZ", 7000);
    private static readonly Stage KfcmI10R = new("KFCM", "10R", "I10R", "STUBR", 2600);
    private static readonly Stage KiadR12 = new("KIAD", "12", "R12", "JETMO", 1700);
    private static readonly Stage KgriI35 = new("KGRI", "35", "I35", "SANCY", 3500);
    private static readonly Stage KdtaD17 = new("KDTA", "17", "D17", "EACKS", 6500);
    private static readonly Stage KtusR22 = new("KTUS", "22", "R22", "HEVIN", 4200);
    private static readonly Stage KstlI24 = new("KSTL", "24", "I24", "VELVT", 2100);
    private static readonly Stage KdtaR17 = new("KDTA", "17", "R17", "LUSSI", 6600);
    private static readonly Stage KbamS04 = new("KBAM", "04", "S04", "BAM", 5400);

    /// <summary>
    /// KLAS ILS 26L: past the CA's 3,200 the missed approach turns onto the VI 080 to the right, as coded, through north,
    /// never to the left, the long way round from the CA's 259.
    /// </summary>
    [Fact]
    public void KlasI26L_AfterTheCaAltitude_TurnsRightTheLongWayOntoTheVi080()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KlasI26L, 1.0, "C172");
        ApproachFix bld = aircraft.Phases!.ActiveApproach!.MissedApproachFixes.First(f => f.Name == "BLD");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);

        MissedApproachInterceptLeg vi = Assert.IsType<MissedApproachInterceptLeg>(bld.InterceptBefore);
        TrueHeading heading = vi.TrueDirection(aircraft.Declination);
        output.WriteLine($"handed over at heading {aircraft.TrueHeading.Degrees:F1} true, VI 080 is {heading.Degrees:F1} true");
        double turned = TurnTo(engine, aircraft, () => heading, maxLeftStepDeg: 0.5);
        Assert.True(turned > 175.0, $"turned {turned:F0} deg onto the VI 080, not right the long way");
    }

    /// <summary>
    /// KGRI ILS 35 (CA 353 to 3,600, then DF GRI coded left): the coded turn is measured from the CA's course to the bearing to
    /// GRI from where the missed navigation starts, at the climb's end, not from the MAP, so the left turn is set there and
    /// the aircraft turns left, as coded.
    /// </summary>
    [Fact]
    public void KgriIls35_DfGriAfterTheCaClimb_TurnsLeftTheCodedWay()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KgriI35, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        LatLon gri = FixPosition("GRI");
        MissedApproachHeadingLeg climb = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases!.ActiveApproach!.MissedApproachFirstLegCourse);
        double climbDeg = climb.TrueDirection(aircraft.Declination).Degrees;
        double bearing = GeoMath.BearingTo(aircraft.Position, gri);
        double leftDeg = (((climbDeg - bearing) % 360.0) + 360.0) % 360.0;
        output.WriteLine(
            $"handed over at heading {aircraft.TrueHeading.Degrees:F1} true; CA {climbDeg:F1}, GRI bears {bearing:F1}, {leftDeg:F1} left"
        );
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, "GRI");
        output.WriteLine($"turned {-leftmost:F0} deg left, {rightmost:F0} right, until GRI");
        Assert.True(leftmost < -150.0, $"turned {-leftmost:F0} deg left toward GRI, not left as coded");
        Assert.True(rightmost < 1.0, $"turned {rightmost:F0} deg right toward GRI, not left as coded");
    }

    /// <summary>
    /// KSTL ILS 24 (CA 243.8 to 3,000, then DF FTZ and the hold at FTZ at 3,000): the CA's altitude is the final missed
    /// altitude, and the CA is flown to it before the turn, as an FA is: the aircraft keeps the CA's course, never turning
    /// toward FTZ, until it is within 100 ft of 3,000.
    /// </summary>
    [Fact]
    public void KstlIls24_CaToTheFinalMissedAltitude_ClimbsBeforeTurning()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = GoAroundAt(KstlI24, 1.0, "C172");
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSTL", "I24"));
        MissedApproachHeadingLeg climb = Assert.IsType<MissedApproachHeadingLeg>(
            ApproachCommandHandler.GetMissedApproachFirstLegCourse(procedure, runway)
        );
        TrueHeading course = climb.TrueDirection(aircraft.Declination);
        output.WriteLine($"CA {course.Degrees:F1} true, turn trigger {aircraft.Phases!.ActiveApproach!.MissedApproachTurnTriggerFt}");
        for (int t = 0; aircraft.Altitude < 2900; t++)
        {
            Assert.True(t < 900, $"never climbed to 2,900 ft: at {aircraft.Altitude:F0}");
            engine.TickOneSecond();
            Assert.True(
                course.AbsAngleTo(aircraft.TrueHeading) <= 10.0,
                $"t={t} at {aircraft.Altitude:F0} ft: heading {aircraft.TrueHeading.Degrees:F0} true, off the CA's {course.Degrees:F0}"
            );
        }
    }

    /// <summary>
    /// KOAK RNAV 10L (CA 109 to 409; DF HAYZE coded left): the left turn to HAYZE would pass 270 degrees, so the aircraft
    /// turns the short way and tracks to HAYZE, never more than 270 degrees to the left.
    /// </summary>
    [Fact]
    public void KoakR10L_ACodedTurnPast270_TurnsTheShortWayToHayze()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KoakR10L, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        LatLon hayze = FixPosition("HAYZE");
        output.WriteLine(
            $"handed over at heading {aircraft.TrueHeading.Degrees:F1} true, HAYZE bears {GeoMath.BearingTo(aircraft.Position, hayze):F1}"
        );

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, "HAYZE");
        Assert.True(leftmost > -270.0, $"turned {-leftmost:F0} deg left toward HAYZE");
        Assert.True(rightmost < 90.0, $"turned {rightmost:F0} deg right toward HAYZE");
    }

    /// <summary>
    /// A DF leg coded right to a fix almost straight ahead (KDEN RNAV Y 35R: CA 352.5, DF EVAFA; KFCM ILS 10R: CA 098,
    /// DF FCM): the aircraft turns the few degrees to the fix, never an orbit the coded way.
    /// </summary>
    [Theory]
    [InlineData("KDEN", "EVAFA")]
    [InlineData("KFCM", "FCM")]
    public void ANearStraightCodedLeg_NeverOrbits(string airport, string fix)
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt((airport == "KDEN") ? KdenR35R : KfcmI10R, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        LatLon at = FixPosition(fix);
        output.WriteLine($"handed over at heading {aircraft.TrueHeading.Degrees:F1} true, {fix} bears {GeoMath.BearingTo(aircraft.Position, at):F1}");

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, fix);
        Assert.True(leftmost > -90.0, $"turned {-leftmost:F0} deg left toward {fix}");
        Assert.True(rightmost < 90.0, $"turned {rightmost:F0} deg right toward {fix}");
    }

    /// <summary>
    /// KIAD RNAV 12 (DF OTSUE; TF ZULKA; TF OLIVR coded right, about 100 degrees the shorter way): ZULKA is flown by with
    /// the turn anticipated, never over it, and the turn to OLIVR is made to the right.
    /// </summary>
    [Fact]
    public void KiadR12_ACodedTurnTheShorterWay_IsAnticipatedAndTurnsThatWay()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KiadR12, 1.0, "C172");
        LatLon zulka = FixPosition("ZULKA");
        LatLon olivr = FixPosition("OLIVR");
        double closestNm = FlyToSequenced(engine, aircraft, "ZULKA", zulka);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, olivr)), maxLeftStepDeg: 0.5);

        output.WriteLine($"closest to ZULKA {closestNm:F2} NM, turned {turned:F0} deg");
        Assert.True(closestNm > 0.2, $"passed {closestNm:F2} NM from ZULKA: flown over, not anticipated");
        Assert.True(turned > 0, $"turned {turned:F0} deg, not to the right");
    }

    /// <summary>
    /// KDTA VOR/DME 17 (CF DUDTE on 165.7 magnetic; CF DTA on 024 coded right): measured on the CF courses the coded right turn
    /// at DUDTE is about 218 degrees (179.7 by the fix-to-fix bearing), at least 170, so DUDTE is flown over (the aircraft
    /// passes within 0.2 NM of it), never anticipated, and the turn to DTA is made to the right.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_DudteCodedRightByCourse_IsFlownOver()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        LatLon dudte = FixPosition("DUDTE");
        LatLon dta = FixPosition("DTA");
        double closestNm = FlyToSequenced(engine, aircraft, "DUDTE", dudte);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, dta)), maxLeftStepDeg: 0.5);

        output.WriteLine($"closest to DUDTE {closestNm:F2} NM, turned {turned:F0} deg");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from DUDTE: anticipated, not flown over");
        Assert.True(turned > 0, $"turned {turned:F0} deg, not to the right");
    }

    /// <summary>
    /// KTUS RNAV (GPS) 22's missed approach runs WADSO, then LIKLE, then RYN, and the CIFP publishes LIKLE as fly-over (its
    /// waypoint description carries Y).
    /// </summary>
    [Fact]
    public void KtusRnav22_LikleCodedFlyOver_IsBuiltFlyOver()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KTUS", "R22"));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KTUS", "22"));
        List<ApproachFix> fixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway);

        Assert.Equal("WADSO", fixes[0].Name);
        Assert.Equal("LIKLE", fixes[1].Name);
        Assert.Equal("RYN", fixes[2].Name);
        Assert.True(fixes[1].IsFlyOver);
    }

    /// <summary>
    /// KTUS RNAV (GPS) 22 past LIKLE: published fly-over, it is flown over (the aircraft passes within 0.2 NM of it), never
    /// anticipated, even though the 101 degree right turn to RYN under the cap would be a fly-by.
    /// </summary>
    [Fact]
    public void KtusRnav22_LikleCodedFlyOver_IsFlownOver()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KtusR22, 1.0, "C172");
        LatLon likle = FixPosition("LIKLE");
        double closestNm = FlyToSequenced(engine, aircraft, "LIKLE", likle);

        output.WriteLine($"closest to LIKLE {closestNm:F2} NM");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from LIKLE: anticipated, not flown over");
    }

    /// <summary>
    /// KCPU RNAV 31: the hold transitions into WUBEB (LIN and KATSO) code its TF leg fly-over only as the entry to the hold
    /// there (the next leg is the HF), so with the hold skipped by a straight-in clearance the fix is not fly-over, and the
    /// aircraft flies by it, never over it, turning onto the final course from 60 degrees off it.
    /// </summary>
    [Fact]
    public void KcpuRnav31_WubebFlyOverFlagOfTheHoldEntry_IsFlownByWhenTheHoldIsSkipped()
    {
        (_, List<ApproachFix> transitions) = KcpuRnav31Fixes();
        LatLon wubeb = FixOf(transitions.First(f => f.Name == "WUBEB"));
        TrueHeading finalCourse = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KCPU", "31")).TrueHeading;
        LatLon position = GeoMath.ProjectPoint(wubeb, new TrueHeading((finalCourse.Degrees + 120.0) % 360.0), 8.0);
        var aircraft = new AircraftState
        {
            Callsign = "N3788X",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, wubeb)),
            Altitude = 6500,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KCOS",
                Destination = "KCPU",
                Route = "WUBEB",
            },
        };
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.AssignedAltitude = 6500;
        aircraft.Targets.TargetAltitude = 6500;
        aircraft.Approach.Expected = "R31";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "WUBEB", Position = wubeb });
        SimulationEngine engine = NewEngine("CPU");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "JAPPSI R31");

        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>());
        ApproachFix fix = Assert.Single(nav.Fixes, f => f.Name == "WUBEB");
        Assert.False(fix.IsFlyOver, "WUBEB takes its fly-over flag only from the hold entry leg");

        int wubebIndex = nav.Fixes.Select(f => f.Name).ToList().IndexOf("WUBEB");
        double closestNm = double.MaxValue;
        for (int t = 0; nav.CurrentFixIndex <= wubebIndex; t++)
        {
            Assert.True(t < 1800, $"hung: never sequenced WUBEB: {GeoMath.DistanceNm(aircraft.Position, wubeb):F1} NM from it");
            engine.TickOneSecond();
            closestNm = Math.Min(closestNm, GeoMath.DistanceNm(aircraft.Position, wubeb));
        }

        output.WriteLine($"closest to WUBEB {closestNm:F2} NM");
        Assert.True(closestNm > 0.2, $"passed {closestNm:F2} NM from WUBEB: flown over, not by");
    }

    /// <summary>
    /// KCPU RNAV 31 cleared straight-in through its FAF: KACBY is followed by the ZESUM stepdown, so the FAF keeps the 0.5 NM
    /// arrival line, sequenced more than 0.3 NM before it, never flown over at passage despite the approach clearance forcing
    /// it fly-over.
    /// </summary>
    [Fact]
    public void KcpuRnav31_StraightInFaf_IsSequencedAtTheArrivalLine()
    {
        (List<ApproachFix> common, _) = KcpuRnav31Fixes();
        LatLon kacby = FixOf(common.First(f => f.Name == "KACBY"));
        TrueHeading finalCourse = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KCPU", "31")).TrueHeading;
        LatLon position = GeoMath.ProjectPoint(kacby, finalCourse.ToReciprocal(), 6.0);
        var aircraft = new AircraftState
        {
            Callsign = "N3788X",
            AircraftType = "C172",
            TrueHeading = finalCourse,
            Altitude = 5500,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KCOS",
                Destination = "KCPU",
                Route = "KACBY",
            },
        };
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.AssignedAltitude = 5500;
        aircraft.Targets.TargetAltitude = 5500;
        aircraft.Approach.Expected = "R31";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KACBY", Position = kacby });
        SimulationEngine engine = NewEngine("CPU");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "JAPPSI R31");

        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>());
        int kacbyIndex = nav.Fixes.Select(f => f.Name).ToList().IndexOf("KACBY");
        Assert.True(kacbyIndex >= 0, "KACBY is not in the approach navigation's fixes");
        for (int t = 0; nav.CurrentFixIndex <= kacbyIndex; t++)
        {
            Assert.True(t < 1800, $"hung: never sequenced KACBY: {GeoMath.DistanceNm(aircraft.Position, kacby):F1} NM from it");
            engine.TickOneSecond();
        }

        Assert.Equal(kacbyIndex + 1, nav.CurrentFixIndex);

        double beforeNm = -GeoMath.AlongTrackDistanceNm(aircraft.Position, kacby, finalCourse);
        output.WriteLine($"KACBY sequenced {beforeNm:F2} NM before it");
        Assert.True(beforeNm >= 0.3, $"the FAF sequenced {beforeNm:F2} NM before it: flown over at passage");
    }

    /// <summary>KCPU RNAV 31's common fixes and its LIN transition's fixes, built from the real CIFP as the clearance builds them.</summary>
    private static (List<ApproachFix> Common, List<ApproachFix> Lin) KcpuRnav31Fixes()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KCPU", "R31"));
        return (
            ApproachCommandHandler.BuildApproachFixes(procedure),
            ApproachCommandHandler.BuildApproachFixesWithTransition(procedure.Transitions["LIN"], procedure)
        );
    }

    private static LatLon FixOf(ApproachFix fix) => new(fix.Latitude, fix.Longitude);

    /// <summary>
    /// The coded-turn bounds at a fly-by fix, course in 090, tested on the pure decision (no real procedure codes a turn of
    /// 150 to 170 degrees at an intermediate fix): a right turn of 160 or 169.9 degrees course to course is more than 150, so
    /// the right turn is set, but under 170, so the fix is anticipated as any fly-by; at 150 nothing is set; at 170 the fix is
    /// flown over.
    /// </summary>
    [Theory]
    [InlineData(160.0, TurnDirection.Right, false)]
    [InlineData(169.9, TurnDirection.Right, false)]
    [InlineData(150.0, null, false)]
    [InlineData(170.0, TurnDirection.Right, true)]
    public void CodedTurnBand_BoundsAtAFlyByFix(double rightTurnDeg, TurnDirection? direction, bool fliesOver)
    {
        ApproachNavigationPhase.CodedTurnDecision decision = ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, 90.0 + rightTurnDeg);
        Assert.Equal(new ApproachNavigationPhase.CodedTurnDecision(direction, fliesOver), decision);
    }

    /// <summary>
    /// A fly-by fix before a leg coded right 272 degrees course to course (in on 090, out on 002), just over the cap, tested
    /// on the pure decision (no real coded turn comes near the cap): nothing is set and the fix is anticipated, so the aircraft
    /// turns the short way, left. The courses decide, never the heading a crosswind crabs (the decision reads no wind).
    /// </summary>
    [Fact]
    public void AFlyByFixWithALongWayCodedTurnJustOverTheCap_TurnsTheShortWay() =>
        Assert.Equal(
            new ApproachNavigationPhase.CodedTurnDecision(null, false),
            ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, 2.0)
        );

    /// <summary>
    /// A published fly-over fix before a leg coded right 272 degrees course to course (in on 090, out on 002), just over the
    /// cap, tested on the pure decision (no real procedure combines a published fly-over fix with a coded turn past the cap):
    /// the published fly-over fix is flown over even though the turn past the cap sets no direction.
    /// </summary>
    [Fact]
    public void APublishedFlyOverFixJustPastTheCap_TurnsTheShortWayAndIsFlownOver()
    {
        Assert.Equal(
            new ApproachNavigationPhase.FixPassageDecision(FlownOver: true),
            ApproachNavigationPhase.DecideFixPassage(
                new ApproachNavigationPhase.FixPassageInputs(true, true, CifpFixRole.None, TurnDirection.Right, 90.0, 2.0)
            )
        );
    }

    /// <summary>
    /// A leg coded left the long way, 265 degrees course to course (in on 090, out on 185), under the cap, tested on the pure
    /// decision (no real coded turn comes near the cap): the fix is flown over and the left turn set, the long-way decision the
    /// courses', never the heading a crosswind crabs past the 270 cap.
    /// </summary>
    [Fact]
    public void ALongWayFlyOverNearTheCap_TurnsTheCodedWayAfterThePassage() =>
        Assert.Equal(
            new ApproachNavigationPhase.CodedTurnDecision(TurnDirection.Left, true),
            ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Left, 90.0, 185.0)
        );

    /// <summary>
    /// A controller's direct to a mid-missed fix, tested on the pure decision (no real procedure has a third missed fix coded
    /// in the band): the course flown into the fix is the direct's, unknown to the coding (null), so a leg after it coded left
    /// sets nothing and the fix is flown by, where the course from the fix before (in on 090, out on 200: left 250) would set
    /// the left turn and fly the fix over.
    /// </summary>
    [Fact]
    public void ADirectToAMidMissedFix_SetsNoCodedTurnAtIt()
    {
        Assert.Equal(
            new ApproachNavigationPhase.CodedTurnDecision(null, false),
            ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Left, null, 200.0)
        );
        Assert.Equal(
            new ApproachNavigationPhase.CodedTurnDecision(TurnDirection.Left, true),
            ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Left, 90.0, 200.0)
        );
    }

    /// <summary>
    /// Whether the turn direction in force is cleared as a leg ends, tested on the pure decision: only while it is still the
    /// direction the phase set; never a controller's.
    /// </summary>
    [Fact]
    public void ClearsAtLegEnd_ClearsTheCodedTurnItSet_NeverAControllers()
    {
        Assert.False(ApproachNavigationPhase.ClearsAtLegEnd(null, TurnDirection.Left));
        Assert.True(ApproachNavigationPhase.ClearsAtLegEnd(TurnDirection.Left, TurnDirection.Left));
    }

    /// <summary>
    /// A fly-by fix, the second missed fix, before a leg coded right whose fix-to-fix bearing turns 160 degrees (in on 090,
    /// out on 250) but whose CF course turns 200 (out on 290), tested on the pure decision (no real CF course and bearing
    /// straddle 170): the CF course decides, so the fix is flown over, where the bearing alone would have it flown by.
    /// </summary>
    [Fact]
    public void ACfCourseOver170WhereTheBearingIsUnder_IsFlownOver()
    {
        double? outDeg = ApproachNavigationPhase.CfCourseOrBearingDeg(290.0, 250.0);
        Assert.True(ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, outDeg).FliesOver);
        Assert.False(ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, 250.0).FliesOver);
    }

    /// <summary>
    /// A fly-by fix, the second missed fix, before a leg coded right whose fix-to-fix bearing turns 175 degrees (in on 090,
    /// out on 265) but whose CF course turns 160 (out on 250), tested on the pure decision (no real CF course and bearing
    /// straddle 170): the CF course decides, so the right turn is set and the fix anticipated as any fly-by.
    /// </summary>
    [Fact]
    public void ACfCourseUnder170WhereTheBearingIsOver_IsFlownBy()
    {
        double? outDeg = ApproachNavigationPhase.CfCourseOrBearingDeg(250.0, 265.0);
        Assert.Equal(
            new ApproachNavigationPhase.CodedTurnDecision(TurnDirection.Right, false),
            ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, outDeg)
        );
        Assert.True(ApproachNavigationPhase.DecideCodedTurn(TurnDirection.Right, 90.0, 265.0).FliesOver);
    }

    /// <summary>
    /// KLAS ILS 26L, a DCTF BLD in the go-around climb before the CA's altitude: BLD is flown to directly, the VI's coded
    /// right turn dropped, so the aircraft turns the short way, to the left.
    /// </summary>
    [Fact]
    public void KlasI26L_DctfBldInTheGoAroundClimb_DropsTheCodedTurnAndTurnsTheShortWay()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KlasI26L, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Altitude >= 2800, 600);
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Send(engine, aircraft, "DCTF BLD");

        LatLon bld = FixPosition("BLD");
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, bld)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg toward BLD");
        Assert.InRange(turned, -180.0, -1.0);
    }

    /// <summary>
    /// KDTA VOR/DME 17, past DUDTE on the coded right turn to DTA: the leg to DTA sequenced before the turn is done ends the
    /// coded turn the phase set, clearing it; a controller's direct to DTA, the leg sequenced there, never clears the
    /// controller's right turn.
    /// </summary>
    [Fact]
    public void ALegEndedMidTurn_ClearsTheCodedTurnItSet_NeverAControllers()
    {
        (_, AircraftState aircraft) = MidTheCodedRightTurnAfterDudte();
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Position = PastFix(aircraft, "DTA", 0.3);
        nav.OnTick(ctx);
        Assert.Equal(2, nav.CurrentFixIndex);
        Assert.Null(ctx.Targets.PreferredTurnDirection);

        (SimulationEngine engine, aircraft) = MidTheCodedRightTurnAfterDudte();
        Send(engine, aircraft, "TRDCT DTA");
        nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
        ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Position = PastFix(aircraft, "DTA", 0.3);
        nav.OnTick(ctx);
        Assert.Equal(2, nav.CurrentFixIndex);
        Assert.Equal(TurnDirection.Right, ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KDTA RNAV 17 (CA 169.3 to 5,300, then DF JULIK coded right, a few degrees right of the CA's course), in a wind from the
    /// left of the course that crabs the heading tracking the bearing to JULIK left: the course-to-course turn the coded way is
    /// a few degrees, so nothing is set, the crab never measured; the aircraft turns the few degrees onto its crab, never an
    /// orbit to the right.
    /// </summary>
    [Fact]
    public void ASmallCodedTurnIntoAFixInACrosswind_IsFlownTheShortWay()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = GoAroundAt(KdtaR17, 1.0, "C172");
        SetWind(engine, aircraft, (runway.TrueHeading.Degrees + 270.0) % 360.0, 13.0);
        LatLon julik = KdtaR17MissedNavigation(engine, aircraft);
        double bearing = GeoMath.BearingTo(aircraft.Position, julik);
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, bearing, 0);
        output.WriteLine($"handed over at heading {aircraft.TrueHeading.Degrees:F1} true, JULIK bears {bearing:F1}, WCA {wca:F1}");
        Assert.True(wca < -5.0, $"fixture: a WCA of {wca:F1} does not crab the heading left");
        Assert.Null(aircraft.Targets.PreferredTurnDirection);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        double caTrueDeg = aircraft.Phases.ActiveApproach!.MissedApproachFirstLegCourse!.TrueDirection(aircraft.Declination).Degrees;
        double outDeg = Assert.IsType<double>(nav.LegCourseDeg(0, CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty)));
        double rightTurnDeg = (((outDeg - caTrueDeg) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"course to course: CA {caTrueDeg:F1} true to {outDeg:F1}, {rightTurnDeg:F1} deg right");
        Assert.InRange(rightTurnDeg, 0.001, 29.999);

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, "JULIK");
        output.WriteLine($"turned {leftmost:F0} to {rightmost:F0} deg until JULIK");
        Assert.True(rightmost <= 30.0, $"turned {rightmost:F0} deg right toward JULIK: an orbit the coded way");
    }

    /// <summary>
    /// KDTA RNAV 17 (CA 169.3 to 5,300, then DF JULIK coded right, a few degrees right of the CA's course) in calm wind: the
    /// course-to-course turn the coded way is 150 degrees or less, so no direction is set as the leg starts.
    /// </summary>
    [Fact]
    public void ASmallCodedTurnInCalmWind_SetsNoDirection()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaR17, 1.0, "C172");
        LatLon julik = KdtaR17MissedNavigation(engine, aircraft);
        output.WriteLine(
            $"handed over at heading {aircraft.TrueHeading.Degrees:F1} true, JULIK bears {GeoMath.BearingTo(aircraft.Position, julik):F1}"
        );
        Assert.Null(aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// Ticks KDTA RNAV 17's go-around until the missed navigation starts; the leg to JULIK is coded right. Returns JULIK's position.
    /// </summary>
    private static LatLon KdtaR17MissedNavigation(SimulationEngine engine, AircraftState aircraft)
    {
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachFix julik = aircraft.Phases!.ActiveApproach!.MissedApproachFixes.First(f => f.Name == "JULIK");
        Assert.Equal(TurnDirection.Right, julik.TurnDirection);
        return At(julik);
    }

    /// <summary>The engine's wind from <paramref name="fromTrueDeg"/> true at <paramref name="kts"/>, its layer's direction magnetic.</summary>
    private static void SetWind(SimulationEngine engine, AircraftState aircraft, double fromTrueDeg, double kts)
    {
        double fromMagneticDeg = (((fromTrueDeg - aircraft.Declination) % 360.0) + 360.0) % 360.0;
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = fromMagneticDeg, Speed = kts }] };
    }

    /// <summary>
    /// KDTA VOR/DME 17, mid the coded right turn after DUDTE, a "turn right direct GIDEY DTA" flies GIDEY, the procedure's
    /// initial fix, as a lead-in to the missed fix ahead: the missed navigation ending never clears the controller's right
    /// turn, the same way as the coded one.
    /// </summary>
    [Fact]
    public void AControllersSameWayTurnOnALeadInDirectOnTheMissed_SurvivesThePhaseEnding()
    {
        (SimulationEngine engine, AircraftState aircraft) = MidTheCodedRightTurnAfterDudte();
        Send(engine, aircraft, "TRDCT GIDEY DTA");
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KDTA VOR/DME 17 on the missed approach: DUDTE is a fix of the missed approach, not of the approach itself, so it is
    /// programmed once the approach is cleared and a turn direct to it is accepted.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_TurnDirectToMissedApproachFix_IsAccepted()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "TRDCT DUDTE");

        Assert.True(result.Success, $"TRDCT DUDTE refused: {result.Message}");
    }

    /// <summary>
    /// KDTA VOR/DME 17 past DUDTE on the missed approach: a turn right direct back to DUDTE is accepted, re-flies the missed
    /// approach from it, and the controller's right turn survives the end of the missed navigation it replaces.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_TurnDirectToMissedApproachFixAlreadyFlown_IsAcceptedAndKeepsTheTurn()
    {
        (SimulationEngine engine, AircraftState aircraft) = MidTheCodedRightTurnAfterDudte();

        Send(engine, aircraft, "TRDCT DUDTE");

        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KDTA VOR/DME 17 cleared and still before the missed approach point: a direct to DUDTE, a fix of the missed approach,
    /// is judged on the approach still cleared, so it is accepted and cancels the approach with its warning.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_DirectToMissedApproachFixBeforeTheMissedPoint_IsAccepted()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ClearedStraightIn(KdtaD17, "C172");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT DUDTE");

        Assert.True(result.Success, $"DCT DUDTE refused: {result.Message}");
        Assert.Contains(aircraft.PendingWarnings, w => w.Contains("cancelled by", StringComparison.Ordinal));
        Assert.NotEmpty(aircraft.Targets.NavigationRoute);
        Assert.Equal("DUDTE", aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>
    /// KDTA VOR/DME 17 cleared and still before the missed approach point: a triggered direct to DUDTE, a fix of the missed
    /// approach, flies to it when its trigger fires.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_AtFixDirectToMissedApproachFixBeforeTheMissedPoint_FliesToIt()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ClearedStraightIn(KdtaD17, "C172");
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        string nextFix = nav.Fixes[nav.CurrentFixIndex].Name;
        Send(engine, aircraft, $"AT {nextFix} DCT DUDTE");

        for (int t = 0; aircraft.Queue.Blocks.Any(b => !b.IsApplied); t++)
        {
            Assert.True(
                t < 1800,
                $"hung: the trigger at {nextFix} never fired: {GeoMath.DistanceNm(aircraft.Position, FixPosition(nextFix)):F1} NM from it"
            );
            engine.TickOneSecond();
        }

        Assert.NotEmpty(aircraft.Targets.NavigationRoute);
        Assert.Equal("DUDTE", aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>
    /// KDTA VOR/DME 17 cleared and still before the missed approach point: a direct to a fix on neither the filed route nor
    /// the approach is still refused as not programmed, and the approach stands.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_DirectToAFixOffTheRouteBeforeTheMissedPoint_IsRefusedAndKeepsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ClearedStraightIn(KdtaD17, "C172");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT SUNOL");

        Assert.False(result.Success);
        Assert.Equal("Fix SUNOL not programmed — use DCTF to override", result.Message);
        Assert.Same(cleared, aircraft.Phases?.ActiveApproach);
    }

    /// <summary>
    /// KDTA VOR/DME 17, "AT DUDTE TLDCT DTA" given before DUDTE, where the leg to DTA is coded right the long way (about 218
    /// degrees, so DUDTE is flown over): the trigger's direct at the passage points the navigation at DTA with the
    /// controller's left turn, which the coded right turn never overwrites.
    /// </summary>
    [Fact]
    public void AnAtFixTurnDirectAtALongWayFlyOverFix_KeepsTheControllersTurn()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        Send(engine, aircraft, "AT DUDTE TLDCT DTA");
        LatLon dudte = FixPosition("DUDTE");
        double closestNm = double.MaxValue;
        for (int t = 0; aircraft.Queue.Blocks.Any(b => !b.IsApplied); t++)
        {
            Assert.True(t < 1800, $"hung: the trigger at DUDTE never fired: {GeoMath.DistanceNm(aircraft.Position, dudte):F1} NM from it");
            engine.TickOneSecond();
            closestNm = Math.Min(closestNm, GeoMath.DistanceNm(aircraft.Position, dudte));
        }

        string sequenced = string.Join(" ", aircraft.Targets.SequencedFixes ?? []);
        output.WriteLine($"fired {closestNm:F2} NM from DUDTE; sequenced {sequenced}; phase {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.True(closestNm <= 0.5, $"the trigger fired {closestNm:F2} NM from DUDTE, not at the passage");
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KDTA VOR/DME 17 at DUDTE, a fly-by fix (CF on 165.7 magnetic in, CF DTA on 024 coded right out, about 218 degrees course
    /// to course), in a wind from the left of the course in that crabs the heading left on the way in: the turn measured from
    /// the heading differs from the course-to-course turn, which decides, so the right turn is set as DUDTE is sequenced and the
    /// aircraft turns right, as coded.
    /// </summary>
    [Fact]
    public void ANearReversalCodedTurnAtAFlyByInACrosswind_TurnsTheCodedWay()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = GoAroundAt(KdtaD17, 1.0, "C172");
        SetWind(engine, aircraft, (runway.TrueHeading.Degrees + 270.0) % 360.0, 18.0);
        LatLon dudte = FixPosition("DUDTE");
        LatLon dta = FixPosition("DTA");
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, runway.TrueHeading.Degrees, 0);
        output.WriteLine($"WCA on the course into DUDTE {wca:F1}");
        Assert.True(wca < -5.0, $"fixture: a WCA of {wca:F1} does not crab the heading left");

        double closestNm = FlyToSequenced(engine, aircraft, "DUDTE", dudte);
        double rightDeg = (((HeadingTracking(engine, aircraft, dta).Degrees - aircraft.TrueHeading.Degrees) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"closest to DUDTE {closestNm:F2} NM; at the sequencing the heading to DTA is {rightDeg:F1} deg right");
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => HeadingTracking(engine, aircraft, dta), maxLeftStepDeg: 0.5);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.True(turned > 150.0, $"turned {turned:F0} deg, not right as coded");
    }

    /// <summary>
    /// KBAM VOR 04 (CF RITYO on 035.9 magnetic, a published fly-over fix; then DF BAM coded left, back down that course): the
    /// turn at RITYO is an exact reversal in calm air, 180 degrees by the courses and by the bearing, within the band, so the
    /// left turn is set as RITYO is sequenced and the aircraft turns left, never the way an even split would leave to the
    /// physics.
    /// </summary>
    [Fact]
    public void AnExactReversalCodedLeftInCalmAir_TurnsLeft()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KbamS04, 1.0, "C172");
        IReadOnlyList<ApproachFix> missed = aircraft.Phases!.ActiveApproach!.MissedApproachFixes;
        LatLon rityo = At(missed.First(f => f.Name == "RITYO"));
        LatLon bam = At(missed.First(f => f.Name == "BAM"));
        output.WriteLine($"RITYO to BAM {GeoMath.BearingTo(rityo, bam):F1} true");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        int at = nav.Fixes.ToList().FindIndex(f => f.Name == "RITYO");
        Assert.Equal("BAM", nav.Fixes[at + 1].Name);
        double inDeg = Assert.IsType<double>(nav.CourseIntoDeg(at, ctx));
        double outDeg = Assert.IsType<double>(nav.LegCourseDeg(at + 1, ctx));
        double leftTurnDeg = (((inDeg - outDeg) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"course to course at RITYO: {inDeg:F1} to {outDeg:F1} true, {leftTurnDeg:F2} deg left");
        Assert.InRange(leftTurnDeg, 179.5, 180.5);

        FlyToSequenced(engine, aircraft, "RITYO", rityo);
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, bam)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.True(turned < -150.0, $"turned {turned:F0} deg, not left as coded");
    }

    /// <summary>
    /// KDTA VOR/DME 17, the missed navigation's leg into DTA, a CF on 024 magnetic coded right: the course the phase reads
    /// for it is the published CF course (<see cref="ApproachFix.LegTrueCourseDeg"/>), never the bearing from DUDTE to DTA.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_TheLegIntoDta_IsItsCfCourse()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        int dta = nav.Fixes.ToList().FindIndex(f => f.Name == "DTA");
        Assert.True(dta > 0, "fixture: DTA is not after a missed fix");
        double cfDeg = Assert.IsType<double>(nav.Fixes[dta].LegTrueCourseDeg);
        double bearingDeg = GeoMath.BearingTo(At(nav.Fixes[dta - 1]), At(nav.Fixes[dta]));
        double? legDeg = nav.LegCourseDeg(dta, CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        output.WriteLine($"leg into DTA {legDeg:F1}, CF {cfDeg:F1}, bearing {bearingDeg:F1} true");
        Assert.Equal(cfDeg, legDeg);
        Assert.True(Math.Abs(cfDeg - bearingDeg) > 1.0, $"fixture: the CF course {cfDeg:F1} and the bearing {bearingDeg:F1} agree");
    }

    /// <summary>
    /// KDTA VOR/DME 17, a controller's direct to DTA on the missed approach: the course into DTA is the direct's, unknown to
    /// the coding, so the phase reads none into it and sets no coded turn, where before the direct it read the CF course.
    /// </summary>
    [Fact]
    public void KdtaVorDme17_ADirectToDtaOnTheMissed_ReadsNoCourseIntoIt()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        int dta = nav.Fixes.ToList().FindIndex(f => f.Name == "DTA");
        Assert.NotNull(nav.CourseIntoDeg(dta, ctx));

        Send(engine, aircraft, "DCT DTA");
        Assert.Same(nav, aircraft.Phases.CurrentPhase);
        Assert.Null(nav.CourseIntoDeg(dta, ctx));
        Assert.Null(Assert.IsType<ApproachNavigationPhaseDto>(nav.ToSnapshot()).CodedTurn);
    }

    /// <summary>
    /// KDTA VOR/DME 17, gone around and past DUDTE mid the coded right turn to DTA, the phases ended there (cleared): the
    /// direction the phase set is cleared with it, never left to turn the next thing flown the coded way.
    /// </summary>
    [Fact]
    public void EndingThePhaseMidCodedTurn_ClearsTheCodedDirection()
    {
        (_, AircraftState aircraft) = MidTheCodedRightTurnAfterDudte();
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        Assert.Equal(TurnDirection.Right, ctx.Targets.PreferredTurnDirection);

        aircraft.Phases!.Clear(ctx);
        Assert.Null(ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KDTA VOR/DME 17, gone around and past DUDTE mid the coded right turn: the navigation snapshotted and restored still
    /// knows the turn as its own, so when the leg ends at DTA mid turn the direction is cleared.
    /// </summary>
    [Fact]
    public void ACodedTurn_SurvivesAPhaseSnapshotRoundTrip()
    {
        (_, AircraftState aircraft) = MidTheCodedRightTurnAfterDudte();
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);

        string json = JsonSerializer.Serialize(Assert.IsType<ApproachNavigationPhaseDto>(nav.ToSnapshot()), RecordingJsonOptions.Default);
        var restored = ApproachNavigationPhase.FromSnapshot(
            Assert.IsType<ApproachNavigationPhaseDto>(JsonSerializer.Deserialize<ApproachNavigationPhaseDto>(json, RecordingJsonOptions.Default))
        );
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Position = PastFix(aircraft, "DTA", 0.3);
        restored.OnTick(ctx);
        Assert.Equal(2, restored.CurrentFixIndex);
        Assert.Null(ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// KGRI ILS 35, gone around and handed to the missed navigation past the CA climb's 3,600 (where its first leg starts),
    /// a direct to GRI rejoins at it: the rejoined fix and where the first leg started survive a phase snapshot round trip;
    /// a snapshot from a phase that has neither (KDTA VOR/DME 17, no climb leg, no rejoin) restores neither.
    /// </summary>
    [Fact]
    public void TheRejoinedFixAndTheFirstLegStart_SurviveAPhaseSnapshotRoundTrip()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KgriI35, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases!.CurrentPhase);
        LatLon start = aircraft.Position;
        Assert.Equal("GRI", nav.Fixes[1].Name);
        nav.RejoinAt(1, CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        ApproachNavigationPhaseDto before = Assert.IsType<ApproachNavigationPhaseDto>(nav.ToSnapshot());
        double startLat = Assert.IsType<double>(before.FirstLegStartLat);
        double startLon = Assert.IsType<double>(before.FirstLegStartLon);
        Assert.Equal(1, before.RejoinedFixIndex);
        double startOffNm = GeoMath.DistanceNm(new LatLon(startLat, startLon), start);
        output.WriteLine($"first leg started {startOffNm:F3} NM from where the missed navigation started");
        Assert.True(startOffNm < 0.5, $"the first leg started {startOffNm:F2} NM from where the missed navigation started");

        string json = JsonSerializer.Serialize(before, RecordingJsonOptions.Default);
        var restored = ApproachNavigationPhase.FromSnapshot(
            Assert.IsType<ApproachNavigationPhaseDto>(JsonSerializer.Deserialize<ApproachNavigationPhaseDto>(json, RecordingJsonOptions.Default))
        );
        ApproachNavigationPhaseDto again = Assert.IsType<ApproachNavigationPhaseDto>(restored.ToSnapshot());
        Assert.Equal(1, again.RejoinedFixIndex);
        Assert.Equal(startLat, again.FirstLegStartLat);
        Assert.Equal(startLon, again.FirstLegStartLon);

        (SimulationEngine kdtaEngine, AircraftState kdtaAircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        TickUntil(kdtaEngine, kdtaAircraft, () => kdtaAircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        ApproachNavigationPhase plain = Assert.IsType<ApproachNavigationPhase>(kdtaAircraft.Phases!.CurrentPhase);
        string older = JsonSerializer.Serialize(Assert.IsType<ApproachNavigationPhaseDto>(plain.ToSnapshot()), RecordingJsonOptions.Default);
        Assert.DoesNotContain("RejoinedFixIndex", older);
        Assert.DoesNotContain("FirstLegStart", older);
        var fromOlder = ApproachNavigationPhase.FromSnapshot(
            Assert.IsType<ApproachNavigationPhaseDto>(JsonSerializer.Deserialize<ApproachNavigationPhaseDto>(older, RecordingJsonOptions.Default))
        );
        ApproachNavigationPhaseDto olderAgain = Assert.IsType<ApproachNavigationPhaseDto>(fromOlder.ToSnapshot());
        Assert.Null(olderAgain.RejoinedFixIndex);
        Assert.Null(olderAgain.FirstLegStartLat);
        Assert.Null(olderAgain.FirstLegStartLon);
    }

    /// <summary>
    /// The built missed fixes carry the turn directions the CIFP codes: on the fix a coded TF, DF or CF leg flies to, and on
    /// the fix after a coded VI leg as its intercept turn; none where none is coded, and none from a hold leg's direction.
    /// </summary>
    [Theory]
    [InlineData("KLAS", "26L", "I26LZ", "BLD", null, TurnDirection.Right)]
    [InlineData("KIAD", "12", "R12", "OLIVR", TurnDirection.Right, null)]
    [InlineData("KIAD", "12", "R12", "ZULKA", null, null)]
    [InlineData("KDTA", "17", "D17", "DTA", TurnDirection.Right, null)]
    [InlineData("KOAK", "10L", "R10L", "HAYZE", TurnDirection.Left, null)]
    public void BuildMissedApproachFixes_FillsTheCodedTurnDirections(
        string airport,
        string runwayId,
        string approachId,
        string fixName,
        TurnDirection? turn,
        TurnDirection? interceptTurn
    )
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        List<ApproachFix> fixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway);

        ApproachFix fix = fixes.First(f => f.Name == fixName);
        Assert.Equal(turn, fix.TurnDirection);
        Assert.Equal(interceptTurn, fix.InterceptTurnDirection);
        Assert.All(fixes.Where(f => f.Name == fixName).Skip(1), f => Assert.Null(f.TurnDirection));
    }

    /// <summary>
    /// A snapshot keeps a missed fix's coded turn directions; a fix snapshotted before they were kept restores with none.
    /// </summary>
    [Fact]
    public void Snapshot_KeepsTheCodedTurnDirections_AndAnOlderFixReadsNone()
    {
        ApproachFix fix = BuiltMissedFix("KLAS", "26L", "I26LZ", "BLD") with { TurnDirection = TurnDirection.Left };
        Assert.NotNull(fix.InterceptBefore);
        Assert.Equal(TurnDirection.Right, fix.InterceptTurnDirection);

        string json = JsonSerializer.Serialize(fix.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ApproachFix.FromSnapshot(
            Assert.IsType<ApproachFixDto>(JsonSerializer.Deserialize<ApproachFixDto>(json, RecordingJsonOptions.Default))
        );
        Assert.Equal(TurnDirection.Left, restored.TurnDirection);
        Assert.Equal(TurnDirection.Right, restored.InterceptTurnDirection);

        var older = new ApproachFixDto
        {
            Name = fix.Name,
            Lat = fix.Latitude,
            Lon = fix.Longitude,
            IsFlyOver = false,
            IsFaf = false,
            LegType = 0,
            IsArc = false,
        };
        var fromOlder = ApproachFix.FromSnapshot(older);
        Assert.Null(fromOlder.TurnDirection);
        Assert.Null(fromOlder.InterceptTurnDirection);
        Assert.DoesNotContain("TurnDirection", JsonSerializer.Serialize(new ApproachFix("X", 1.0, 2.0).ToSnapshot(), RecordingJsonOptions.Default));
    }

    /// <summary>
    /// A snapshot keeps a missed fix's CF course; a fix snapshotted before it was kept restores with none, and a fix with
    /// none writes none.
    /// </summary>
    [Fact]
    public void Snapshot_KeepsTheLegCourse_AndAnOlderFixReadsNone()
    {
        ApproachFix fix = BuiltMissedFix("KDTA", "17", "D17", "DTA");
        double legCourseDeg = Assert.IsType<double>(fix.LegTrueCourseDeg);

        string json = JsonSerializer.Serialize(fix.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ApproachFix.FromSnapshot(
            Assert.IsType<ApproachFixDto>(JsonSerializer.Deserialize<ApproachFixDto>(json, RecordingJsonOptions.Default))
        );
        Assert.Equal(legCourseDeg, restored.LegTrueCourseDeg);

        var older = new ApproachFixDto
        {
            Name = fix.Name,
            Lat = fix.Latitude,
            Lon = fix.Longitude,
            IsFlyOver = false,
            IsFaf = false,
            LegType = 0,
            IsArc = false,
        };
        Assert.Null(ApproachFix.FromSnapshot(older).LegTrueCourseDeg);
        Assert.Null(fix.FlownDirect().LegTrueCourseDeg);
        Assert.DoesNotContain(
            "LegTrueCourseDeg",
            JsonSerializer.Serialize(new ApproachFix("X", 1.0, 2.0).ToSnapshot(), RecordingJsonOptions.Default)
        );
    }

    /// <summary>
    /// The point <paramref name="nm"/> past the fix named <paramref name="fix"/> along the aircraft's first route target's
    /// inbound course, the course it flies over the fix on.
    /// </summary>
    private static LatLon PastFix(AircraftState aircraft, string fix, double nm)
    {
        NavigationTarget target = aircraft.Targets.NavigationRoute[0];
        Assert.Equal(fix, target.Name);
        double course = Assert.IsType<double>(target.InboundCourseTrueDeg);
        return GeoMath.ProjectPoint(FixPosition(fix), new TrueHeading(course), nm);
    }

    /// <summary>
    /// KDTA VOR/DME 17 gone around and flown until DUDTE, flown over for its coded right turn to DTA
    /// (<see cref="KdtaVorDme17_DudteCodedRightByCourse_IsFlownOver"/>), is sequenced: the coded right turn is set.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) MidTheCodedRightTurnAfterDudte()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KdtaD17, 1.0, "C172");
        FlyToSequenced(engine, aircraft, "DUDTE", FixPosition("DUDTE"));
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
        return (engine, aircraft);
    }

    /// <summary>
    /// The first missed fix named <paramref name="fixName"/> of <paramref name="approachId"/> at <paramref name="airport"/>,
    /// built from the pinned CIFP as the clearance builds it (<see cref="ApproachCommandHandler.BuildMissedApproachFixes"/>).
    /// </summary>
    private static ApproachFix BuiltMissedFix(string airport, string runwayId, string approachId, string fixName)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        return ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway).First(f => f.Name == fixName);
    }

    /// <summary>The position of <paramref name="fix"/>.</summary>
    private static LatLon At(ApproachFix fix) => new(fix.Latitude, fix.Longitude);

    /// <summary>The true heading that tracks the bearing to <paramref name="fix"/> from the aircraft in the engine's wind.</summary>
    private static TrueHeading HeadingTracking(SimulationEngine engine, AircraftState aircraft, LatLon fix)
    {
        double bearing = GeoMath.BearingTo(aircraft.Position, fix);
        return new TrueHeading(bearing + FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, bearing, 0));
    }

    /// <summary>
    /// From the missed navigation's start, ticks until <paramref name="fix"/> is sequenced: the farthest the heading turned
    /// left (negative) and right of where it started.
    /// </summary>
    private static (double Leftmost, double Rightmost) TurnsUntilSequenced(SimulationEngine engine, AircraftState aircraft, string fix)
    {
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        double turned = 0;
        double leftmost = 0;
        double rightmost = 0;
        double last = aircraft.TrueHeading.Degrees;
        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains(fix) ?? false); t++)
        {
            Assert.True(t < 1800, $"hung: never reached {fix}, turned {turned:F0} deg");
            engine.TickOneSecond();
            double now = aircraft.TrueHeading.Degrees;
            turned += ((now - last + 540.0) % 360.0) - 180.0;
            last = now;
            leftmost = Math.Min(leftmost, turned);
            rightmost = Math.Max(rightmost, turned);
        }

        return (leftmost, rightmost);
    }

    /// <summary>
    /// Ticks until the heading is within 3 degrees of <paramref name="target"/>: the signed heading change on the way
    /// (positive right), no tick turning left by more than <paramref name="maxLeftStepDeg"/>.
    /// </summary>
    private static double TurnTo(SimulationEngine engine, AircraftState aircraft, Func<TrueHeading> target, double maxLeftStepDeg)
    {
        double turned = 0;
        double last = aircraft.TrueHeading.Degrees;
        for (int t = 0; target().AbsAngleTo(aircraft.TrueHeading) > 3.0; t++)
        {
            Assert.True(t < 600, $"hung: heading {aircraft.TrueHeading.Degrees:F0} true after turning {turned:F0} deg");
            engine.TickOneSecond();
            double now = aircraft.TrueHeading.Degrees;
            double step = ((now - last + 540.0) % 360.0) - 180.0;
            Assert.True(step >= -maxLeftStepDeg, $"t={t}: turned left {-step:F1} deg to {now:F0} true");
            turned += step;
            last = now;
        }

        return turned;
    }

    /// <summary>Ticks until <paramref name="fix"/> is sequenced: the closest the aircraft came to it.</summary>
    private static double FlyToSequenced(SimulationEngine engine, AircraftState aircraft, string fix, LatLon at)
    {
        double closest = double.MaxValue;
        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains(fix) ?? false); t++)
        {
            Assert.True(t < 1800, $"hung: never reached {fix}: {GeoMath.DistanceNm(aircraft.Position, at):F1} NM from it");
            engine.TickOneSecond();
            closest = Math.Min(closest, GeoMath.DistanceNm(aircraft.Position, at));
        }

        return closest;
    }
}
