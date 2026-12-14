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

    /// <summary>Where <see cref="MissedInWind"/> starts the aircraft, inland near Scotts Valley, at 37 N 122 W.</summary>
    private static readonly LatLon WindOrigin = new(37.0, -122.0);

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

        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, gri)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg toward GRI");
        Assert.True(turned < -150.0, $"turned {turned:F0} deg, not left as coded");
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
    /// A first missed leg coded right to a fix left of the go-around's track (constructed: 8 NM beyond the KLAS 26L threshold,
    /// 30 or 3 degrees left of the runway course): the right turn would pass 270 degrees, so the aircraft turns the short way,
    /// to the left, never round to the right.
    /// </summary>
    [Theory]
    [InlineData(-30.0)]
    [InlineData(-3.0)]
    public void ACodedTurnPast270_TurnsTheShortWay(double offsetDeg)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ShortFinal(KlasI26L, 1.0, "C172");
        LatLon turnFix = BeyondThreshold(runway, offsetDeg);
        GoAroundOnto(engine, aircraft, new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon) { TurnDirection = TurnDirection.Right });

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, "TURNP");
        Assert.True(rightmost < 90.0, $"turned {rightmost:F0} deg right toward TURNP");
        Assert.True(leftmost > -90.0, $"turned {-leftmost:F0} deg left toward TURNP");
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
    /// A fly-by fix, TURNP, before a TF leg coded right 175 degrees course to course (in on 090, out on 265) in calm air: a
    /// coded turn of at least 170 degrees, so TURNP is flown over (the aircraft passes within 0.2 NM of it), never anticipated,
    /// and the turn is made to the right (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ACodedTurnOf175AtAFlyBy_IsFlownOver()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(265.0), 20.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            0.0,
            0.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right }
        );

        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, next)), maxLeftStepDeg: 0.5);
        output.WriteLine($"closest to TURNP {closestNm:F2} NM, turned {turned:F0} deg");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from TURNP: anticipated, not flown over");
        Assert.True(turned > 150.0, $"turned {turned:F0} deg, not right as coded");
    }

    /// <summary>
    /// A fly-by fix, TURNP, before a TF leg coded right 160 degrees course to course (in on 090, out on 250) in calm air: more
    /// than 150 degrees, so the right turn is set as TURNP is sequenced, but under 170, so TURNP is anticipated as any fly-by
    /// (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ACodedTurnOf160_IsStillAFlyBy()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(250.0), 20.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            0.0,
            0.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right }
        );

        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        output.WriteLine($"closest to TURNP {closestNm:F2} NM");
        Assert.True(closestNm > 0.2, $"passed {closestNm:F2} NM from TURNP: flown over, not anticipated");
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A missed fix followed by a leg coded left, the longer way (240 degrees): the fix is flown over (the aircraft passes
    /// within 0.2 NM of it) before the turn, which is made to the left, the long way round (constructed, on TF legs; a real CF
    /// case is KDTA VOR/DME 17 at DUDTE).
    /// </summary>
    [Fact]
    public void ACodedTurnTheLongerWay_IsFlownOverTheFixThenTurnsThatWay()
    {
        (SimulationEngine engine, AircraftState aircraft, LatLon turnFix, LatLon next) = SyntheticMissed(TurnDirection.Left);
        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, next)), maxLeftStepDeg: 360.0);

        output.WriteLine($"closest to TURNP {closestNm:F2} NM, turned {turned:F0} deg");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from TURNP: not flown over");
        Assert.True(turned < -180.0, $"turned {turned:F0} deg, not left the long way");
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
    /// A leg whose fix is sequenced before its coded turn is done ends that turn: the direction the phase set is cleared, so
    /// the next leg, coded none, turns the short way. A controller's turn direction given with a direct is never cleared.
    /// </summary>
    [Fact]
    public void ALegEndedMidTurn_ClearsTheCodedTurnItSet_NeverAControllers()
    {
        (AircraftState aircraft, ApproachNavigationPhase nav, PhaseContext ctx) = MissedNavigationOnALine(null);
        Assert.Equal(TurnDirection.Left, ctx.Targets.PreferredTurnDirection);

        aircraft.Position = At(nav.Fixes[0]);
        nav.OnTick(ctx);
        Assert.Equal(1, nav.CurrentFixIndex);
        Assert.Null(ctx.Targets.PreferredTurnDirection);

        (aircraft, nav, ctx) = MissedNavigationOnALine(null);
        nav.RejoinAt(1, ctx);
        ctx.Targets.PreferredTurnDirection = TurnDirection.Right;
        aircraft.Position = At(nav.Fixes[1]);
        nav.OnTick(ctx);
        Assert.Equal(2, nav.CurrentFixIndex);
        Assert.Equal(TurnDirection.Right, ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A DF leg coded right to a fix 4 degrees right of the final approach course, in a wind from the left that crabs the
    /// heading that tracks the bearing to it about 7 degrees left: the course-to-course turn the coded way is 4 degrees, so
    /// nothing is set, the crab never measured; the aircraft turns the few degrees onto its crab, never an orbit to the right
    /// (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ASmallCodedTurnIntoAFixInACrosswind_IsFlownTheShortWay()
    {
        LatLon fix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(94.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(fix, new TrueHeading(94.0), 5.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            4.0,
            13.0,
            new ApproachFix("TURNP", fix.Lat, fix.Lon) { TurnDirection = TurnDirection.Right },
            new ApproachFix("NEXTP", next.Lat, next.Lon)
        );
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, GeoMath.BearingTo(aircraft.Position, fix), 0);
        output.WriteLine($"TURNP bears {GeoMath.BearingTo(aircraft.Position, fix):F1} true from heading 090, WCA {wca:F1}");
        Assert.InRange(wca, -10.0, -5.0);
        Assert.Null(aircraft.Targets.PreferredTurnDirection);

        (double leftmost, double rightmost) = TurnsUntilSequenced(engine, aircraft, "TURNP");
        output.WriteLine($"turned {leftmost:F0} to {rightmost:F0} deg until TURNP");
        Assert.True(rightmost <= 30.0, $"turned {rightmost:F0} deg right toward TURNP: an orbit the coded way");
    }

    /// <summary>
    /// A DF leg coded right to a fix 10 degrees right of the final approach course in calm wind: the course-to-course turn the
    /// coded way is 150 degrees or less, so no direction is set as the leg starts (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ASmallCodedTurnInCalmWind_SetsNoDirection()
    {
        LatLon fix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(100.0), 8.0);
        (_, AircraftState aircraft) = MissedInWind(0.0, 0.0, new ApproachFix("TURNP", fix.Lat, fix.Lon) { TurnDirection = TurnDirection.Right });
        Assert.Null(aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A fly-by fix, TURNP, before a TF leg coded right 272 degrees course to course, just over the cap, so TURNP is
    /// anticipated rather than flown over and nothing is set as it is sequenced: a wind from the right crabs the heading about
    /// 20 degrees right, which would bring a turn measured from the heading under the cap, but the course-to-course turn
    /// decides, and the aircraft turns the short way, left (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void AFlyByFixWithALongWayCodedTurnJustOverTheCap_TurnsTheShortWay()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(2.0), 30.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            180.0,
            36.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right }
        );
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, 90.0, 0);
        output.WriteLine($"WCA on the course into TURNP {wca:F1}");
        Assert.InRange(wca, 17.0, 23.0);

        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double rightDeg = (((GeoMath.BearingTo(aircraft.Position, next) - aircraft.TrueHeading.Degrees) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"closest to TURNP {closestNm:F2} NM; at the sequencing NEXTP is {rightDeg:F1} deg right of the heading");
        Assert.True(closestNm > 0.2, $"passed {closestNm:F2} NM from TURNP: flown over, not anticipated");
        Assert.Null(aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, next)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.InRange(turned, -180.0, -1.0);
    }

    /// <summary>
    /// Mid the coded left turn after DICSA (flown over for it), a "turn left direct DICSA" re-flies the missed approach from
    /// it: the missed navigation ending never clears the controller's left turn, the same way as the coded one.
    /// </summary>
    [Fact]
    public void AControllersSameWayTurnOnAReflyDirect_SurvivesThePhaseEnding()
    {
        (SimulationEngine engine, AircraftState aircraft) = MidTheCodedLeftTurn();
        Send(engine, aircraft, "TLDCT DICSA");
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// Mid the coded left turn after DICSA, a "turn left direct SHAND PRINO" flies SHAND as a lead-in to the missed fix
    /// ahead: the missed navigation ending never clears the controller's left turn, the same way as the coded one.
    /// </summary>
    [Fact]
    public void AControllersSameWayTurnOnALeadInDirectOnTheMissed_SurvivesThePhaseEnding()
    {
        (SimulationEngine engine, AircraftState aircraft) = MidTheCodedLeftTurn();
        Send(engine, aircraft, "TLDCT SHAND PRINO");
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// "AT DICSA TRDCT PRINO" given before DICSA, where the leg to PRINO is coded left the long way: the trigger's direct at the
    /// passage points the navigation at PRINO with the controller's right turn, which the coded left turn never overwrites.
    /// </summary>
    [Fact]
    public void AnAtFixTurnDirectAtALongWayFlyOverFix_KeepsTheControllersTurn()
    {
        (SimulationEngine engine, AircraftState aircraft, LatLon turnFix, _) = SyntheticMissed(TurnDirection.Left, "DICSA", "PRINO");
        Send(engine, aircraft, "AT DICSA TRDCT PRINO");
        FlyToSequenced(engine, aircraft, "DICSA", turnFix);
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A controller's direct to DICSA, a mid-missed fix (constructed: TURNP 8 NM beyond the KLAS 26L threshold, DICSA 6 NM left
    /// of it, then PRINO on a leg coded left, 250 degrees from the course TURNP to DICSA): the course flown into DICSA is the
    /// direct's, which the coding does not know, so nothing is set as DICSA is sequenced, and the aircraft turns the short way,
    /// right, never the coded left orbit from the direct's course.
    /// </summary>
    [Fact]
    public void ADirectToAMidMissedFix_SetsNoCodedTurnAtIt()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ShortFinal(KlasI26L, 1.0, "C172");
        LatLon turnFix = BeyondThreshold(runway, 0.0);
        double inDeg = (runway.TrueHeading.Degrees + 270.0) % 360.0;
        LatLon dicsa = GeoMath.ProjectPoint(turnFix, new TrueHeading(inDeg), 6.0);
        LatLon prino = GeoMath.ProjectPoint(dicsa, new TrueHeading((inDeg + 110.0) % 360.0), 6.0);
        GoAroundOnto(
            engine,
            aircraft,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("DICSA", dicsa.Lat, dicsa.Lon),
            new ApproachFix("PRINO", prino.Lat, prino.Lon) { TurnDirection = TurnDirection.Left }
        );
        double fixToFixLeft = (((GeoMath.BearingTo(turnFix, dicsa) - GeoMath.BearingTo(dicsa, prino)) % 360.0) + 360.0) % 360.0;
        double directLeft = (((GeoMath.BearingTo(aircraft.Position, dicsa) - GeoMath.BearingTo(dicsa, prino)) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"left turn at DICSA: {fixToFixLeft:F1} deg from TURNP's course, {directLeft:F1} deg from the direct's");
        Assert.InRange(fixToFixLeft, 245.0, 255.0);
        Assert.True(directLeft > 270.0, $"fixture: the coded left turn from the direct's course is {directLeft:F1} deg, not an orbit");
        Send(engine, aircraft, "DCT DICSA");
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);

        FlyToSequenced(engine, aircraft, "DICSA", dicsa);
        Assert.Null(aircraft.Targets.PreferredTurnDirection);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, prino)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg toward PRINO");
        Assert.InRange(turned, 1.0, 180.0);
    }

    /// <summary>
    /// A leg coded left the long way, 265 degrees from the course into TURNP to the course out, under the cap: TURNP is flown
    /// over, and the wind from the right that crabs the heading 11 degrees right past it makes the turn from the heading more
    /// than 270 degrees; the long-way decision is the course's, made once, so the turn after the passage is made left, as coded
    /// (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ALongWayFlyOverNearTheCap_TurnsTheCodedWayAfterThePassage()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(185.0), 6.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            180.0,
            20.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Left }
        );
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, 90.0, 0);
        output.WriteLine($"WCA on the course into TURNP {wca:F1}");
        Assert.True(wca > 7.0, $"fixture: a WCA of {wca:F1} keeps the turn from the heading within 270 degrees");

        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, next)), maxLeftStepDeg: 360.0);
        output.WriteLine($"closest to TURNP {closestNm:F2} NM, turned {turned:F0} deg");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from TURNP: not flown over");
        Assert.True(turned < -180.0, $"turned {turned:F0} deg, not left the long way");
    }

    /// <summary>
    /// A fly-by fix, TURNP, before a TF leg coded right 175 degrees course to course (in on 090, out on 265), in a north wind
    /// that crabs the heading about 10 degrees left on the way in and right on the way out: measured from the heading, the
    /// right turn at the anticipated sequencing would pass 180 degrees, but the course-to-course turn decides, so the right
    /// turn is set as TURNP is sequenced and the aircraft turns right, as coded (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ANearReversalCodedTurnAtAFlyByInACrosswind_TurnsTheCodedWay()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(265.0), 20.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            0.0,
            18.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right }
        );
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, 90.0, 0);
        output.WriteLine($"WCA on the course into TURNP {wca:F1}");
        Assert.InRange(wca, -12.0, -8.0);

        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double rightDeg = (((HeadingTracking(engine, aircraft, next).Degrees - aircraft.TrueHeading.Degrees) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"closest to TURNP {closestNm:F2} NM; at the sequencing the heading to NEXTP is {rightDeg:F1} deg right");
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => HeadingTracking(engine, aircraft, next), maxLeftStepDeg: 0.5);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.True(turned > 150.0, $"turned {turned:F0} deg, not right as coded");
    }

    /// <summary>
    /// A fly-by fix, TURNP, due north of the MAP, before a TF leg coded left back due south, an exact reversal in calm air:
    /// the course-to-course turn the coded way is 180 degrees, within the band, so the left turn is set as TURNP is sequenced
    /// and the aircraft turns left, never the way an even split would leave to the physics (constructed, as
    /// <see cref="MissedInWindOn"/>, the fixes on its meridian so every course is exact).
    /// </summary>
    [Fact]
    public void AnExactReversalCodedLeftInCalmAir_TurnsLeft()
    {
        var turnFix = new LatLon(WindOrigin.Lat + (8.0 / 60.0), WindOrigin.Lon);
        var next = new LatLon(WindOrigin.Lat - (12.0 / 60.0), WindOrigin.Lon);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWindOn(
            0.0,
            0.0,
            0.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Left }
        );
        output.WriteLine($"in {GeoMath.BearingTo(WindOrigin, turnFix):F6}, out {GeoMath.BearingTo(turnFix, next):F6} true");

        FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => new TrueHeading(GeoMath.BearingTo(aircraft.Position, next)), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.True(turned < -150.0, $"turned {turned:F0} deg, not left as coded");
    }

    /// <summary>
    /// A published fly-over fix, TURNP, before a TF leg coded right 272 degrees course to course, just past the cap, in a wind
    /// from the right that crabs the heading about 14 degrees right: measured from the heading at the passage, the right turn
    /// would be under the cap, but the course-to-course turn decides, so nothing is set and the aircraft turns the short way,
    /// left, never an orbit to the right (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void APublishedFlyOverFixJustPastTheCap_TurnsTheShortWay()
    {
        LatLon turnFix = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 8.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(2.0), 30.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            180.0,
            25.0,
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon, IsFlyOver: true),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right }
        );
        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, engine.World.Weather, 90.0, 0);
        output.WriteLine($"WCA on the course into TURNP {wca:F1}");
        Assert.InRange(wca, 11.0, 17.0);

        FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        double rightDeg = (((HeadingTracking(engine, aircraft, next).Degrees - aircraft.TrueHeading.Degrees) % 360.0) + 360.0) % 360.0;
        output.WriteLine($"at the passage the heading to NEXTP is {rightDeg:F1} deg right of the heading");
        Assert.InRange(rightDeg, 255.0, 270.0);
        Assert.Null(aircraft.Targets.PreferredTurnDirection);

        double turned = TurnTo(engine, aircraft, () => HeadingTracking(engine, aircraft, next), maxLeftStepDeg: 360.0);
        output.WriteLine($"turned {turned:F0} deg");
        Assert.InRange(turned, -180.0, -1.0);
    }

    /// <summary>
    /// The missed navigation ended (its phases cleared) while the coded turn it set is still being flown: the direction is
    /// cleared with it, never left to turn the next thing flown the coded way.
    /// </summary>
    [Fact]
    public void EndingThePhaseMidCodedTurn_ClearsTheCodedDirection()
    {
        (AircraftState aircraft, _, PhaseContext ctx) = MissedNavigationOnALine(null);
        Assert.Equal(TurnDirection.Left, ctx.Targets.PreferredTurnDirection);

        aircraft.Phases!.Clear(ctx);
        Assert.Null(ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A missed navigation snapshotted mid coded turn and restored still knows the turn as its own: the leg ended, the
    /// direction is cleared.
    /// </summary>
    [Fact]
    public void ACodedTurn_SurvivesAPhaseSnapshotRoundTrip()
    {
        (AircraftState aircraft, ApproachNavigationPhase nav, PhaseContext ctx) = MissedNavigationOnALine(null);
        Assert.Equal(TurnDirection.Left, ctx.Targets.PreferredTurnDirection);

        string json = JsonSerializer.Serialize(Assert.IsType<ApproachNavigationPhaseDto>(nav.ToSnapshot()), RecordingJsonOptions.Default);
        var restored = ApproachNavigationPhase.FromSnapshot(
            Assert.IsType<ApproachNavigationPhaseDto>(JsonSerializer.Deserialize<ApproachNavigationPhaseDto>(json, RecordingJsonOptions.Default))
        );
        aircraft.Position = new LatLon(nav.Fixes[0].Latitude, nav.Fixes[0].Longitude);
        restored.OnTick(ctx);
        Assert.Equal(1, restored.CurrentFixIndex);
        Assert.Null(ctx.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A missed navigation's rejoined fix, and where its first leg started after a climb leg, survive a phase snapshot round
    /// trip; a snapshot taken before they were kept restores neither.
    /// </summary>
    [Fact]
    public void TheRejoinedFixAndTheFirstLegStart_SurviveAPhaseSnapshotRoundTrip()
    {
        (AircraftState aircraft, ApproachNavigationPhase nav, PhaseContext ctx) = MissedNavigationOnALine(new MissedApproachHeadingLeg(300.0, true));
        LatLon start = aircraft.Position;
        nav.RejoinAt(1, ctx);

        string json = JsonSerializer.Serialize(Assert.IsType<ApproachNavigationPhaseDto>(nav.ToSnapshot()), RecordingJsonOptions.Default);
        var restored = ApproachNavigationPhase.FromSnapshot(
            Assert.IsType<ApproachNavigationPhaseDto>(JsonSerializer.Deserialize<ApproachNavigationPhaseDto>(json, RecordingJsonOptions.Default))
        );
        ApproachNavigationPhaseDto again = Assert.IsType<ApproachNavigationPhaseDto>(restored.ToSnapshot());
        Assert.Equal(1, again.RejoinedFixIndex);
        Assert.Equal(start.Lat, again.FirstLegStartLat);
        Assert.Equal(start.Lon, again.FirstLegStartLon);

        string older = JsonSerializer.Serialize(
            Assert.IsType<ApproachNavigationPhaseDto>(MissedNavigationOnALine(null).Nav.ToSnapshot()),
            RecordingJsonOptions.Default
        );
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
        var fix = new ApproachFix("BLD", 35.97, -114.86)
        {
            InterceptBefore = new MissedApproachInterceptLeg(80.0, false, new TrueHeading(118.0)),
            TurnDirection = TurnDirection.Left,
            InterceptTurnDirection = TurnDirection.Right,
        };

        string json = JsonSerializer.Serialize(fix.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ApproachFix.FromSnapshot(
            Assert.IsType<ApproachFixDto>(JsonSerializer.Deserialize<ApproachFixDto>(json, RecordingJsonOptions.Default))
        );
        Assert.Equal(TurnDirection.Left, restored.TurnDirection);
        Assert.Equal(TurnDirection.Right, restored.InterceptTurnDirection);

        var older = new ApproachFixDto
        {
            Name = "BLD",
            Lat = 35.97,
            Lon = -114.86,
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
    /// A fly-by fix, TURNP, the second missed fix, before a leg coded right whose fix-to-fix bearing turns 160 degrees (in on
    /// 090, out on 250) but whose CF course turns 200 (out on 290): the CF course decides, so TURNP is flown over (the
    /// aircraft passes within 0.2 NM of it) (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ACfCourseOver170WhereTheBearingIsUnder_IsFlownOver()
    {
        (SimulationEngine engine, AircraftState aircraft, LatLon turnFix) = SecondFixBefore(250.0, 290.0);
        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        output.WriteLine($"closest to TURNP {closestNm:F2} NM");
        Assert.True(closestNm <= 0.2, $"passed {closestNm:F2} NM from TURNP: anticipated, not flown over");
    }

    /// <summary>
    /// A fly-by fix, TURNP, the second missed fix, before a leg coded right whose fix-to-fix bearing turns 175 degrees (in on
    /// 090, out on 265) but whose CF course turns 160 (out on 250): the CF course decides, so the right turn is set and TURNP
    /// is anticipated as any fly-by (constructed, as <see cref="MissedInWind"/>).
    /// </summary>
    [Fact]
    public void ACfCourseUnder170WhereTheBearingIsOver_IsFlownBy()
    {
        (SimulationEngine engine, AircraftState aircraft, LatLon turnFix) = SecondFixBefore(265.0, 250.0);
        double closestNm = FlyToSequenced(engine, aircraft, "TURNP", turnFix);
        output.WriteLine($"closest to TURNP {closestNm:F2} NM");
        Assert.True(closestNm > 0.2, $"passed {closestNm:F2} NM from TURNP: flown over, not anticipated");
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>
    /// A missed navigation in calm air over FIRST 5 NM east of <see cref="WindOrigin"/>, TURNP 5 NM east of it, and NEXTP
    /// 20 NM from TURNP on <paramref name="bearingDeg"/> true, the CF leg to NEXTP coded right on <paramref name="cfCourseDeg"/>
    /// true (<see cref="ApproachFix.LegTrueCourseDeg"/>).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, LatLon TurnFix) SecondFixBefore(double bearingDeg, double cfCourseDeg)
    {
        LatLon first = GeoMath.ProjectPoint(WindOrigin, new TrueHeading(90.0), 5.0);
        LatLon turnFix = GeoMath.ProjectPoint(first, new TrueHeading(90.0), 5.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading(bearingDeg), 20.0);
        (SimulationEngine engine, AircraftState aircraft) = MissedInWind(
            0.0,
            0.0,
            new ApproachFix("FIRST", first.Lat, first.Lon),
            new ApproachFix("TURNP", turnFix.Lat, turnFix.Lon),
            new ApproachFix("NEXTP", next.Lat, next.Lon) { TurnDirection = TurnDirection.Right, LegTrueCourseDeg = cfCourseDeg }
        );
        return (engine, aircraft, turnFix);
    }

    /// <summary>
    /// A snapshot keeps a missed fix's CF course; a fix snapshotted before it was kept restores with none, and a fix with
    /// none writes none.
    /// </summary>
    [Fact]
    public void Snapshot_KeepsTheLegCourse_AndAnOlderFixReadsNone()
    {
        var fix = new ApproachFix("DTA", 37.30, -112.48) { TurnDirection = TurnDirection.Right, LegTrueCourseDeg = 35.5 };

        string json = JsonSerializer.Serialize(fix.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = ApproachFix.FromSnapshot(
            Assert.IsType<ApproachFixDto>(JsonSerializer.Deserialize<ApproachFixDto>(json, RecordingJsonOptions.Default))
        );
        Assert.Equal(35.5, restored.LegTrueCourseDeg);

        var older = new ApproachFixDto
        {
            Name = "DTA",
            Lat = 37.30,
            Lon = -112.48,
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
    /// <see cref="MissedNavigationFrom"/> over three fixes 5 NM apart on a line east from 37 N 122 W, its clearance's missed
    /// approach first flying <paramref name="firstLegCourse"/> when given.
    /// </summary>
    private static (AircraftState Aircraft, ApproachNavigationPhase Nav, PhaseContext Ctx) MissedNavigationOnALine(
        MissedApproachHeadingLeg? firstLegCourse
    )
    {
        var first = new LatLon(37.0, -122.0);
        LatLon second = GeoMath.ProjectPoint(first, new TrueHeading(90.0), 5.0);
        return MissedNavigationFrom(first, second, GeoMath.ProjectPoint(second, new TrueHeading(90.0), 5.0), firstLegCourse);
    }

    /// <summary>
    /// A C172 at 3,000 ft and 100 KIAS over <see cref="WindOrigin"/> heading 090 true, cleared for a constructed approach whose
    /// final approach course is 090 and whose MAP is <see cref="WindOrigin"/> (<see cref="ClearedFrom"/>), in an engine whose
    /// wind blows from <paramref name="fromTrueDeg"/> at <paramref name="kts"/>, its missed navigation over
    /// <paramref name="fixes"/> started in that wind. Constructed: no real missed leg has the geometry these tests need.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) MissedInWind(double fromTrueDeg, double kts, params ApproachFix[] fixes) =>
        MissedInWindOn(90.0, fromTrueDeg, kts, fixes);

    /// <summary>
    /// <see cref="MissedInWind"/> with the heading, and the final approach course, <paramref name="courseDeg"/> true.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) MissedInWindOn(
        double courseDeg,
        double fromTrueDeg,
        double kts,
        params ApproachFix[] fixes
    )
    {
        TestVnasData.EnsureInitialized();
        var aircraft = new AircraftState
        {
            Callsign = "N123",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(courseDeg),
            Altitude = 3000,
            IndicatedAirspeed = 100,
            Position = WindOrigin,
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST" },
            Phases = new PhaseList(),
        };
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        ClearedFrom(aircraft, WindOrigin, courseDeg, null);
        double fromMagneticDeg = (((fromTrueDeg - aircraft.Declination) % 360.0) + 360.0) % 360.0;
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = fromMagneticDeg, Speed = kts }] };

        aircraft.Phases.Add(new ApproachNavigationPhase { Fixes = [.. fixes], IsMissedApproach = true });
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(
            new PhaseContext
            {
                Aircraft = aircraft,
                Targets = aircraft.Targets,
                Category = minimal.Category,
                DeltaSeconds = 0,
                ActiveRunways = ActiveRunways.Empty,
                Logger = minimal.Logger,
                Runway = minimal.Runway,
                Weather = engine.World.Weather,
            }
        );
        return (engine, aircraft);
    }

    /// <summary>
    /// Clears <paramref name="aircraft"/> for a constructed approach that names no procedure in the navigation data, flown on
    /// <paramref name="finalCourseDeg"/> true to a runway whose threshold, the MAP its missed approach starts at, is
    /// <paramref name="map"/>, its missed approach first flying <paramref name="firstLegCourse"/> when given.
    /// </summary>
    private static void ClearedFrom(AircraftState aircraft, LatLon map, double finalCourseDeg, MissedApproachHeadingLeg? firstLegCourse)
    {
        string designator = $"{(((int)Math.Round(finalCourseDeg / 10.0) + 35) % 36) + 1:00}";
        LatLon end = GeoMath.ProjectPoint(map, new TrueHeading(finalCourseDeg), 1.0);
        aircraft.Phases!.AssignedRunway = TestRunwayFactory.Make(designator, "KTEST", map.Lat, map.Lon, end.Lat, end.Lon, finalCourseDeg);
        aircraft.Phases.ActiveApproach = new ApproachClearance
        {
            ApproachId = $"R{designator}",
            AirportCode = "KTEST",
            RunwayId = designator,
            FinalApproachCourse = new TrueHeading(finalCourseDeg),
            MissedApproachFirstLegCourse = firstLegCourse,
            TransitionName = null,
        };
    }

    /// <summary>
    /// A missed navigation started over three fixes on a line east, the first flown to on a leg coded left, by an aircraft
    /// 3 NM west of the first heading 300 true, cleared for a constructed approach whose final approach course is 300 and whose
    /// MAP is where the aircraft is (<see cref="ClearedFrom"/>): the coded left turn, 210 degrees from that course to the
    /// course from the MAP to the first fix, is set as it starts. With <paramref name="firstLegCourse"/>, the clearance's
    /// missed approach first flies it (<see cref="ClearedFrom"/>).
    /// </summary>
    private static (AircraftState Aircraft, ApproachNavigationPhase Nav, PhaseContext Ctx) MissedNavigationFrom(
        LatLon first,
        LatLon second,
        LatLon third,
        MissedApproachHeadingLeg? firstLegCourse
    )
    {
        var aircraft = new AircraftState
        {
            Callsign = "N123",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(300.0),
            Altitude = 3000,
            IndicatedAirspeed = 100,
            Position = GeoMath.ProjectPoint(first, new TrueHeading(270.0), 3.0),
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST" },
            Phases = new PhaseList(),
        };
        ClearedFrom(aircraft, aircraft.Position, 300.0, firstLegCourse);
        var nav = new ApproachNavigationPhase
        {
            Fixes =
            [
                new ApproachFix("FIRST", first.Lat, first.Lon) { TurnDirection = TurnDirection.Left },
                new ApproachFix("SECOND", second.Lat, second.Lon),
                new ApproachFix("THIRD", third.Lat, third.Lon),
            ],
            IsMissedApproach = true,
        };
        aircraft.Phases.Add(nav);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(ctx);
        return (aircraft, nav, ctx);
    }

    /// <summary>
    /// <see cref="SyntheticMissed(TurnDirection, string, string)"/> with real fix names (DICSA, PRINO, KLAS ILS 26L's
    /// transition fixes, placed where the constructed fixes lie) so a direct can name them, flown until DICSA is sequenced:
    /// the coded left turn the long way to PRINO is set.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) MidTheCodedLeftTurn()
    {
        (SimulationEngine engine, AircraftState aircraft, LatLon turnFix, _) = SyntheticMissed(TurnDirection.Left, "DICSA", "PRINO");
        FlyToSequenced(engine, aircraft, "DICSA", turnFix);
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);
        return (engine, aircraft);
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
    /// KLAS ILS 26L gone around with its missed fixes replaced, through a snapshot of the clearance, by two: TURNP 8 NM
    /// beyond the threshold on the runway's course, then NEXTP 6 NM from it 120 degrees right of that course, the leg to
    /// NEXTP coded <paramref name="coded"/>. Handed over to the missed navigation flying to TURNP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, LatLon TurnFix, LatLon Next) SyntheticMissed(TurnDirection coded) =>
        SyntheticMissed(coded, "TURNP", "NEXTP");

    /// <summary>
    /// <see cref="SyntheticMissed(TurnDirection)"/> with the two fixes named <paramref name="turnName"/> and
    /// <paramref name="nextName"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, LatLon TurnFix, LatLon Next) SyntheticMissed(
        TurnDirection coded,
        string turnName,
        string nextName
    )
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ShortFinal(KlasI26L, 1.0, "C172");
        LatLon turnFix = BeyondThreshold(runway, 0.0);
        LatLon next = GeoMath.ProjectPoint(turnFix, new TrueHeading((runway.TrueHeading.Degrees + 120.0) % 360.0), 6.0);
        GoAroundOnto(
            engine,
            aircraft,
            new ApproachFix(turnName, turnFix.Lat, turnFix.Lon),
            new ApproachFix(nextName, next.Lat, next.Lon) { TurnDirection = coded }
        );
        return (engine, aircraft, turnFix, next);
    }

    /// <summary>The point 8 NM beyond <paramref name="runway"/>'s threshold, <paramref name="offsetDeg"/> right of its course.</summary>
    private static LatLon BeyondThreshold(RunwayInfo runway, double offsetDeg) =>
        GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading((runway.TrueHeading.Degrees + offsetDeg + 360.0) % 360.0),
            8.0
        );

    /// <summary>
    /// The aircraft on short final with its clearance's missed fixes replaced by <paramref name="fixes"/>, through a snapshot
    /// of the clearance, gone around and handed over to the missed navigation.
    /// </summary>
    private static void GoAroundOnto(SimulationEngine engine, AircraftState aircraft, params ApproachFix[] fixes)
    {
        ApproachClearanceDto dto = aircraft.Phases!.ActiveApproach!.ToSnapshot();
        List<ApproachFixDto> missed = Assert.IsType<List<ApproachFixDto>>(dto.MissedApproachFixes);
        missed.Clear();
        missed.AddRange(fixes.Select(f => f.ToSnapshot()));
        aircraft.Phases.ActiveApproach = ApproachClearance.FromSnapshot(dto);

        Send(engine, aircraft, "GA");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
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
