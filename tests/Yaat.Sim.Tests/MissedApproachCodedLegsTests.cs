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
/// The published missed approach flown as the CIFP codes its legs, on real procedures: a VI or CI leg is flown until the next
/// leg's course is intercepted, never direct to the next fix (KABE ILS 13, KOAK ILS 12); a VM leg is flown as a heading until
/// the controller vectors, with no hold and no turn of its own (KRFD ILS 7); an FA first leg is the leg's course from its fix
/// to its altitude, never a turn back to the fix (KCDS VOR 36). Each go-around is flown by a C172 cleared straight in.
/// </summary>
public class MissedApproachCodedLegsTests(ITestOutputHelper output)
{
    /// <summary>How far the flown track must leave the straight line from a leg's start to its fix to count as an intercept.</summary>
    private const double InterceptDepartureNm = 0.3;

    private static readonly Stage KabeI13 = new("KABE", "13", "I13", "MOOVY", 2400);
    private static readonly Stage KabeI06 = new("KABE", "06", "I06", "SHAGY", 2400);
    private static readonly Stage KoakI12 = new("KOAK", "12", "I12", "PLAZA", 1800);
    private static readonly Stage KschI04 = new("KSCH", "04", "I04", "BUMPS", 3100);
    private static readonly Stage KrfdI07 = new("KRFD", "07", "I07", "CUDUP", 2500);
    private static readonly Stage KcdsS36 = new("KCDS", "36", "S36", "CDS", 3000);

    /// <summary>
    /// KABE ILS 13 (CA 135 to 1,300; VI 060; CF LIZZI 115.1): past the CA's altitude the missed approach turns to heading 060
    /// and joins the LIZZI course line, leaving the straight line to LIZZI, and reaches LIZZI.
    /// </summary>
    [Fact]
    public void KabeI13_AfterTheCaAltitude_FliesHeading060AndInterceptsTheLizziCourse()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KabeI13, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 600);

        LegFlown leg = FlyLegTo(engine, aircraft, "LIZZI", 900);
        Assert.True(leg.SecondsOnTrack(60.0) >= 20, $"the missed approach flew track 060 for only {leg.SecondsOnTrack(60.0)} s");
        Assert.True(leg.MaxDepartureNm > InterceptDepartureNm, $"the track left the line to LIZZI by only {leg.MaxDepartureNm:F2} NM");
    }

    /// <summary>
    /// KOAK ILS 12 (VI 116; CF HISIS; VI 090; CF DECOT 113.7): both VI legs are flown; from HISIS the heading 090 joins the
    /// DECOT course line, leaving the straight line from HISIS to DECOT, and the aircraft reaches DECOT.
    /// </summary>
    [Fact]
    public void KoakI12_FromHisis_FliesHeading090AndInterceptsTheDecotCourse()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KoakI12, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);

        LegFlown first = FlyLegTo(engine, aircraft, "HISIS", 900);
        Assert.True(first.MaxDepartureNm <= InterceptDepartureNm, $"the track left the line to HISIS by {first.MaxDepartureNm:F2} NM");
        LegFlown second = FlyLegTo(engine, aircraft, "DECOT", 900);
        Assert.True(second.SecondsOnTrack(90.0) >= 20, $"the missed approach flew track 090 for only {second.SecondsOnTrack(90.0)} s");
        Assert.True(second.MaxDepartureNm > InterceptDepartureNm, $"the track left the line to DECOT by only {second.MaxDepartureNm:F2} NM");
    }

    /// <summary>
    /// KOAK ILS 12, a DCTF DECOT (DECOT is a missed fix only, so a plain DCT finds it unprogrammed) while the VI 116 into
    /// HISIS is flown: DECOT is flown to directly, never by the VI 090 into it, so the aircraft stays on the line from where
    /// the direct was given to DECOT.
    /// </summary>
    [Fact]
    public void KoakI12_DctfDecotOnTheViIntoHisis_FliesDirectToDecot()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheViIntoHisis();
        Send(engine, aircraft, "DCTF DECOT");
        AssertDirectTo(engine, aircraft, aircraft.Position, "DECOT");
    }

    /// <summary>
    /// KOAK ILS 12 restored from a snapshot on the leg into DECOT flies on exactly as the aircraft never snapshotted: on the
    /// VI 090 heading, past the intercept on the DECOT course, and direct to DECOT after a DCTF.
    /// </summary>
    [Theory]
    [InlineData("Heading")]
    [InlineData("Course")]
    [InlineData("Direct")]
    public void KoakI12_RestoredOnTheLegIntoDecot_FliesAsUninterrupted(string mode)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheLegIntoDecot(mode);
        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine resumed = NewEngine("OAK");
        resumed.World.AddAircraft(restored);

        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains("DECOT") ?? false); t++)
        {
            Assert.True(t < 900, "never reached DECOT");
            engine.TickOneSecond();
            resumed.TickOneSecond();
            double apart = GeoMath.DistanceNm(aircraft.Position, restored.Position);
            Assert.True(apart <= 1e-6, $"{mode}, t={t}: the restored aircraft is {apart:E2} NM from the uninterrupted one");
        }
    }

    /// <summary>
    /// KOAK ILS 12 under a wind square to the DECOT course (40 kt for a C172, 100 kt for a B738's climb speed), blowing from
    /// the side the VI 090 closes on it from: the heading, flown as is, never closes on the course, and by the time the
    /// aircraft is abeam DECOT it flies direct to it and reaches it, a C172 and a B738 alike, never turning through more than
    /// 180 degrees on the way.
    /// </summary>
    [Theory]
    [InlineData("C172", 40)]
    [InlineData("B738", 100)]
    public void KoakI12_AViHeadingTheWindKeepsOffTheCourse_GoesDirectAbeamTheFix(string type, int windKts)
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KoakI12, 1.0, type);
        TickUntil(engine, aircraft, () => aircraft.Targets.SequencedFixes?.Contains("HISIS") ?? false, 900);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        ApproachFix decot = nav.Fixes[nav.CurrentFixIndex];
        MissedApproachInterceptLeg leg = Assert.IsType<MissedApproachInterceptLeg>(decot.InterceptBefore);
        var at = new LatLon(decot.Latitude, decot.Longitude);
        int from = (int)Math.Round((leg.InboundCourse.Degrees + 270.0) % 360.0);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = from, Speed = windKts }] };

        for (int t = 0; GeoMath.AlongTrackDistanceNm(aircraft.Position, at, leg.InboundCourse) < 0; t++)
        {
            Assert.True(t < 900, $"hung: {type} never abeam DECOT");
            engine.TickOneSecond();
            bool beforeAbeam = GeoMath.AlongTrackDistanceNm(aircraft.Position, at, leg.InboundCourse) < 0;
            Assert.False(
                beforeAbeam && aircraft.Targets.NavigationRoute.Any(n => n.Name == "DECOT"),
                $"{type}, t={t}: flying to DECOT before abeam it, not on the heading"
            );
        }

        double offNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, at, leg.InboundCourse);
        Assert.True(Math.Abs(offNm) > InterceptDepartureNm, $"abeam DECOT {offNm:F2} NM off its course: the wind let it intercept");
        engine.TickOneSecond();
        Assert.True(aircraft.Targets.NavigationRoute.Any(n => n.Name == "DECOT"), $"abeam DECOT {offNm:F2} NM off its course, still on the heading");

        double turned = 0;
        double last = aircraft.TrueTrack.Degrees;
        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains("DECOT") ?? false); t++)
        {
            Assert.True(t < 600, $"{type}: hung {GeoMath.DistanceNm(aircraft.Position, at):F1} NM from DECOT, turned {turned:F0} deg");
            engine.TickOneSecond();
            double now = aircraft.TrueTrack.Degrees;
            turned += ((now - last + 540.0) % 360.0) - 180.0;
            last = now;
            Assert.True(Math.Abs(turned) <= 180.0, $"{type}, t={t}: turned {turned:F0} deg since going direct, track {now:F0} true");
        }

        output.WriteLine($"{type}: DECOT reached, turned {turned:F0} deg after going direct");
    }

    /// <summary>
    /// KOAK ILS 12, a DCTF MITOE DECOT while the VI 116 into HISIS is flown: MITOE, off the missed approach, is flown first,
    /// then DECOT directly, never by the VI 090 into it, so from MITOE the aircraft stays on the line to DECOT.
    /// </summary>
    [Fact]
    public void KoakI12_DctfMitoeDecotOnTheViIntoHisis_FliesFromMitoeDirectToDecot()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheViIntoHisis();
        Send(engine, aircraft, "DCTF MITOE DECOT");
        TickUntil(engine, aircraft, () => aircraft.Targets.SequencedFixes?.Contains("MITOE") ?? false, 900);
        AssertDirectTo(engine, aircraft, FixPosition("MITOE"), "DECOT");
    }

    /// <summary>
    /// KRFD ILS 7 (VA 068 to 3,000) restored from a snapshot on short final goes around on the VA heading exactly as the
    /// aircraft never snapshotted: the same first leg, and the same true heading and position on every tick of the climb.
    /// </summary>
    [Fact]
    public void KrfdI07_RestoredOnShortFinal_GoesAroundOnTheVaHeadingAsUninterrupted()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ShortFinal(KrfdI07, 1.0, "C172");
        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine resumed = NewEngine("RFD");
        resumed.World.AddAircraft(restored);
        MissedApproachHeadingLeg va = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases?.ActiveApproach?.MissedApproachFirstLegCourse);
        Assert.False(va.IsCourse);
        Assert.Equal(va, restored.Phases?.ActiveApproach?.MissedApproachFirstLegCourse);

        Send(engine, aircraft, "GA");
        Send(resumed, restored, "GA");
        bool flewTheVa = false;
        for (int t = 0; aircraft.Phases?.CurrentPhase is GoAroundPhase; t++)
        {
            Assert.True(t < 600, "hung: the go-around never ended");
            engine.TickOneSecond();
            resumed.TickOneSecond();
            Assert.Equal(aircraft.Targets.TargetTrueHeading?.Degrees, restored.Targets.TargetTrueHeading?.Degrees);
            double apart = GeoMath.DistanceNm(aircraft.Position, restored.Position);
            Assert.True(apart <= 1e-6, $"t={t}: the restored aircraft is {apart:E2} NM from the uninterrupted one");
            flewTheVa |= aircraft.Targets.TargetTrueHeading?.Degrees == va.TrueDirection(aircraft.Declination).Degrees;
        }

        Assert.True(flewTheVa, "past the MAP the go-around never flew the VA heading");
    }

    /// <summary>
    /// A snapshot made before a VA first leg was kept apart carries only <c>MissedApproachFirstLegCourseDeg</c>: it decodes as
    /// a true course of that value, flown as written whatever the declination.
    /// </summary>
    [Fact]
    public void OldSnapshot_FirstLegCourseOnly_DecodesAsATrueCourse()
    {
        TestVnasData.EnsureInitialized();
        var dto = new ApproachClearanceDto
        {
            ApproachId = "I07",
            AirportCode = "KRFD",
            RunwayId = "07",
            FinalApproachCourseDeg = 66.0,
            StraightIn = true,
            Force = false,
            MissedApproachFirstLegCourseDeg = 123.4,
        };

        MissedApproachHeadingLeg leg = Assert.IsType<MissedApproachHeadingLeg>(ApproachClearance.FromSnapshot(dto).MissedApproachFirstLegCourse);
        Assert.True(leg.IsCourse);
        Assert.Equal(123.4, leg.Degrees, 9);
        Assert.Equal(123.4, leg.TrueDirection(-3.15).Degrees, 9);
        Assert.Equal(123.4, leg.TrueDirection(14.0).Degrees, 9);
    }

    /// <summary>
    /// KABE ILS 6 (VI 063; CF MUDRE 063.1): MUDRE lies on the extended final approach course, so the heading flies the MUDRE
    /// course line itself: the missed approach reaches MUDRE without leaving that line.
    /// </summary>
    [Fact]
    public void KabeI06_TheViHeadingLiesOnTheMudreCourse_ReachesMudreOnTheLine()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KabeI06, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);

        LegFlown leg = FlyLegTo(engine, aircraft, "MUDRE", 1200);
        Assert.True(leg.MaxDepartureNm <= InterceptDepartureNm, $"the track left the line to MUDRE by {leg.MaxDepartureNm:F2} NM");
    }

    /// <summary>KSCH ILS 4 (CI 040; FA HEU; DF HEU): after the CI the missed approach reaches HEU.</summary>
    [Fact]
    public void KschI04_AfterTheCiCourse_ReachesHeu()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KschI04, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase { FixName: "HEU" }, 1800);
        output.WriteLine($"holding at HEU at {aircraft.Altitude:F0} ft");
    }

    /// <summary>
    /// KRFD ILS 7 (VA 068 to 3,000; VM 068): at 3,000 the aircraft holds heading 068 at 3,000 for five minutes with no turn
    /// and no hold, until the controller's heading 180 turns it.
    /// </summary>
    [Fact]
    public void KrfdI07_TheVmLeg_HoldsHeading068At3000UntilVectored()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = GoAroundAt(KrfdI07, 1.0, "C172");
        TickUntil(engine, aircraft, () => (aircraft.Phases?.CurrentPhase is not GoAroundPhase) && (aircraft.Altitude >= 2950), 900);
        MissedApproachHeadingLeg vm = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases?.ActiveApproach?.MissedApproachFinalHeading);
        output.WriteLine(
            $"VM {vm.Degrees:F1} flown {vm.TrueDirection(aircraft.Declination).Degrees:F2} true (aircraft declination "
                + $"{aircraft.Declination:F2}); charted at the threshold {vm.TrueDirection(MagneticDeclination(runway)).Degrees:F2} true"
        );

        for (int t = 0; t < 300; t++)
        {
            engine.TickOneSecond();
            Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], p => p is HoldingPatternPhase);
            double off = new MagneticHeading(68.4).AbsAngleTo(aircraft.MagneticTrack);
            Assert.True(off <= 5.0, $"t={t}: track {aircraft.MagneticTrack.Degrees:F1} is {off:F1} deg off 068");
            Assert.True(Math.Abs(aircraft.Altitude - 3000) <= 100, $"t={t}: at {aircraft.Altitude:F0}, not 3,000");
        }

        Send(engine, aircraft, "FH 180");
        TickUntil(engine, aircraft, () => new MagneticHeading(180).AbsAngleTo(aircraft.MagneticTrack) <= 5.0, 120);
    }

    /// <summary>
    /// KCDS VOR 36 (FA RW36 3,400 course 352; DF CDS 3,500; HM CDS), a go-around 2 NM before the runway MAP: it never flies
    /// toward RW36, flies 352 (charted against its navaid) to 3,400, then turns direct CDS and holds there at 3,500.
    /// </summary>
    [Fact]
    public void KcdsS36_GoAroundBeforeTheMap_FliesTheFaCourseThenHoldsAtCds()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KcdsS36, 2.0, "C172");
        AssertFaThenCds(engine, aircraft);
    }

    /// <summary>KCDS VOR 36, a go-around past the runway MAP: the same, from present position, with no turn back to RW36.</summary>
    [Fact]
    public void KcdsS36_GoAroundPastTheMap_FliesTheFaCourseThenHoldsAtCds()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KcdsS36, -0.05, "C172");
        AssertFaThenCds(engine, aircraft);
    }

    /// <summary>
    /// The built missed fixes carry each VI or CI leg on the fix after it, as a true heading or course with the true course
    /// into that fix: KABE ILS 6's VI 063 on MUDRE, KOAK ILS 12's VI 116 on HISIS and VI 090 on DECOT, and KSCH ILS 4's CI 040
    /// (a course) on HEU; KABE ILS 13's CA is flown by the go-around and its VI 060 rides on LIZZI.
    /// </summary>
    [Theory]
    [InlineData("KABE", "06", "I06", "MUDRE", 63.3, false)]
    [InlineData("KOAK", "12", "I12", "HISIS", 116.0, false)]
    [InlineData("KOAK", "12", "I12", "DECOT", 90.0, false)]
    [InlineData("KSCH", "04", "I04", "HEU", 40.0, true)]
    [InlineData("KABE", "13", "I13", "LIZZI", 60.0, false)]
    public void BuildMissedApproachFixes_CarriesTheInterceptLegOnTheFixAfterIt(
        string airport,
        string runwayId,
        string approachId,
        string fix,
        double magneticDeg,
        bool isCourse
    )
    {
        (List<ApproachFix> fixes, RunwayInfo runway) = MissedFixes(airport, runwayId, approachId);
        ApproachFix built = fixes.First(f => (f.Name == fix) && (f.InterceptBefore is not null));
        MissedApproachInterceptLeg leg = Assert.IsType<MissedApproachInterceptLeg>(built.InterceptBefore);
        double expected = isCourse ? new MagneticHeading(magneticDeg).ToTrue(MagneticDeclination(runway)).Degrees : magneticDeg;
        Assert.InRange(new TrueHeading(expected).AbsAngleTo(new TrueHeading(leg.Degrees)), 0.0, 1.5);
        Assert.Equal(isCourse, leg.IsCourse);
    }

    /// <summary>
    /// KCDS VOR 36's FA leg is flown by the go-around: its fix RW36 is not among the missed fixes, the missed altitude is CDS's
    /// 3,500 and the FA's 3,400 is the turn altitude; the FA course 352 is the go-around's leg course.
    /// </summary>
    [Fact]
    public void KcdsS36_TheFaFixIsDroppedAndItsAltitudeIsTheTurn()
    {
        (List<ApproachFix> fixes, RunwayInfo runway) = MissedFixes("KCDS", "36", "S36");
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KCDS", "S36"));
        Assert.DoesNotContain(fixes, f => f.Name == "RW36");
        Assert.Equal(3500, ApproachCommandHandler.GetMissedApproachAltitude(fixes));
        Assert.Equal(3400, ApproachCommandHandler.GetMissedApproachTurnTriggerFt(procedure, fixes));
        MissedApproachHeadingLeg faLeg = Assert.IsType<MissedApproachHeadingLeg>(
            ApproachCommandHandler.GetMissedApproachFirstLegCourse(procedure, runway)
        );
        Assert.True(faLeg.IsCourse);
        var course = new TrueHeading(faLeg.Degrees);
        CifpLeg fa = procedure.MissedApproachLegs[0];
        double charted = NavigationDatabase.Instance.GetPublishedCourseDeclination(
            fa.RecommendedNavaidId,
            CifpNavaidRef.ForLeg(fa),
            "KCDS",
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude)
        );
        Assert.InRange(new MagneticHeading(352).ToTrue(charted).AbsAngleTo(course), 0.0, 0.5);
    }

    /// <summary>A snapshot of KABE ILS 13 cleared keeps the VI 060 carried on LIZZI.</summary>
    [Fact]
    public void KabeI13_SnapshotRoundTrip_KeepsTheInterceptLeg()
    {
        (_, AircraftState aircraft, _) = ClearedStraightIn(KabeI13, "C172");
        ApproachFix lizzi = aircraft.Phases!.ActiveApproach!.MissedApproachFixes.First(f => f.Name == "LIZZI");
        Assert.NotNull(lizzi.InterceptBefore);

        AircraftState restored = RoundTrip(aircraft);
        ApproachFix restoredLizzi = restored.Phases!.ActiveApproach!.MissedApproachFixes.First(f => f.Name == "LIZZI");
        Assert.Equal(lizzi.InterceptBefore, restoredLizzi.InterceptBefore);
    }

    /// <summary>A snapshot of KRFD ILS 7 cleared keeps the closing VM 068.</summary>
    [Fact]
    public void KrfdI07_SnapshotRoundTrip_KeepsTheFinalHeading()
    {
        (_, AircraftState aircraft, _) = ClearedStraightIn(KrfdI07, "C172");
        MissedApproachHeadingLeg vm = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases!.ActiveApproach!.MissedApproachFinalHeading);
        Assert.False(vm.IsCourse);

        AircraftState restored = RoundTrip(aircraft);
        Assert.Equal(vm, restored.Phases!.ActiveApproach!.MissedApproachFinalHeading);
    }

    private static (List<ApproachFix> Fixes, RunwayInfo Runway) MissedFixes(string airport, string runwayId, string approachId)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        return (ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway), runway);
    }

    /// <summary>The declination the procedure's courses are charted against at the threshold, as the builder reads it.</summary>
    private static double MagneticDeclination(RunwayInfo runway) =>
        NavigationDatabase.Instance.GetPublishedCourseDeclination(
            null,
            null,
            runway.AirportId,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude)
        );

    /// <summary>
    /// Flies the KCDS missed approach to its hold: never toward RW36, track 352 from the MAP while below 3,400 once on it,
    /// then the hold at CDS at 3,500.
    /// </summary>
    private void AssertFaThenCds(SimulationEngine engine, AircraftState aircraft)
    {
        MissedApproachHeadingLeg faLeg = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases?.ActiveApproach?.MissedApproachFirstLegCourse);
        TrueHeading faCourse = faLeg.TrueDirection(aircraft.Declination);
        bool onCourse = false;
        for (int t = 0; aircraft.Phases?.CurrentPhase is not HoldingPatternPhase; t++)
        {
            Assert.True(t < 1800, "never reached the hold at CDS");
            engine.TickOneSecond();
            Assert.DoesNotContain(aircraft.Targets.NavigationRoute, n => n.Name == "RW36");
            if ((aircraft.Phases?.CurrentPhase is GoAroundPhase) && (aircraft.Altitude < 3300))
            {
                double off = faCourse.AbsAngleTo(aircraft.TrueTrack);
                Assert.True(!onCourse || (off <= 5.0), $"t={t}: track {aircraft.TrueTrack.Degrees:F1} true left the FA course {faCourse.Degrees:F1}");
                onCourse |= off <= 3.0;
            }
        }

        Assert.True(onCourse, "the go-around never flew the FA course 352");
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("CDS", hold.FixName);
        TickUntil(engine, aircraft, () => aircraft.Altitude >= 3450, 600);
        output.WriteLine($"holding at CDS at {aircraft.Altitude:F0} ft");
    }

    /// <summary>
    /// Ticks the missed approach until it sequences <paramref name="fix"/>, from where the leg into it starts: the most the
    /// track leaves the straight line from that start to the fix before it, and the magnetic tracks flown on the way.
    /// </summary>
    private LegFlown FlyLegTo(SimulationEngine engine, AircraftState aircraft, string fix, int maxSeconds)
    {
        LatLon to = FixPosition(fix);
        LatLon from = aircraft.Position;
        var leg = new LegFlown();
        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains(fix) ?? false); t++)
        {
            Assert.True(t < maxSeconds, $"never reached {fix}: {GeoMath.DistanceNm(aircraft.Position, to):F1} NM from it");
            engine.TickOneSecond();
            double along = GeoMath.AlongTrackDistanceNm(aircraft.Position, from, new TrueHeading(GeoMath.BearingTo(from, to)));
            if (along < GeoMath.DistanceNm(from, to))
            {
                double departure = Math.Abs(
                    GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, from, new TrueHeading(GeoMath.BearingTo(from, to)))
                );
                leg.MaxDepartureNm = Math.Max(leg.MaxDepartureNm, departure);
            }

            leg.Tracks.Add(aircraft.MagneticTrack.Degrees);
        }

        output.WriteLine($"{fix} reached at {aircraft.Altitude:F0} ft, max departure from the line {leg.MaxDepartureNm:F2} NM");
        return leg;
    }

    /// <summary>
    /// A C172 (or <paramref name="type"/>) 4 NM before <paramref name="stage"/>'s final approach fix on the runway's course,
    /// cleared straight in.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) ClearedStraightIn(Stage stage, string type)
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(stage.Airport, stage.RunwayId));
        LatLon faf = FixPosition(stage.Faf);
        LatLon position = GeoMath.ProjectPoint(faf, new TrueHeading((runway.TrueHeading.Degrees + 180.0) % 360.0), 4.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = type,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, faf)),
            Altitude = stage.FafAltitudeFt,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = stage.Airport,
                Route = stage.Faf,
            },
        };
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.AssignedAltitude = stage.FafAltitudeFt;
        aircraft.Targets.TargetAltitude = stage.FafAltitudeFt;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = stage.Faf, Position = faf });
        aircraft.Approach.Expected = stage.ApproachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;

        SimulationEngine engine = NewEngine(stage.Airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPPSI {stage.ApproachId}");
        return (engine, aircraft, runway);
    }

    /// <summary>
    /// The C172 of <see cref="ClearedStraightIn"/>, landing cleared, that goes around <paramref name="toThresholdNm"/>
    /// before the threshold along the runway (negative: past it).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) GoAroundAt(Stage stage, double toThresholdNm, string type)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ShortFinal(stage, toThresholdNm, type);
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        return (engine, aircraft, runway);
    }

    /// <summary>KOAK ILS 12 gone around, 30 s into the VI 116 into HISIS.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnTheViIntoHisis()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KoakI12, 1.0, "C172");
        TickUntil(engine, aircraft, () => MissedFixFlown(aircraft) == "HISIS", 900);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase?.ElapsedSeconds >= 30, 120);
        return (engine, aircraft);
    }

    /// <summary>
    /// KOAK ILS 12 gone around, on the leg into DECOT as <paramref name="mode"/> names it: 20 s on the VI 090 heading past
    /// HISIS, on the DECOT course past the intercept, or 20 s direct to DECOT after a DCTF given on the VI into HISIS.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnTheLegIntoDecot(string mode)
    {
        if (mode == "Direct")
        {
            (SimulationEngine direct, AircraftState flying) = OnTheViIntoHisis();
            Send(direct, flying, "DCTF DECOT");
            Tick(direct, 20);
            return (direct, flying);
        }

        (SimulationEngine engine, AircraftState aircraft, _) = GoAroundAt(KoakI12, 1.0, "C172");
        TickUntil(engine, aircraft, () => aircraft.Targets.SequencedFixes?.Contains("HISIS") ?? false, 900);
        if (mode == "Heading")
        {
            Tick(engine, 20);
            return (engine, aircraft);
        }

        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        ApproachFix decot = nav.Fixes[nav.CurrentFixIndex];
        MissedApproachInterceptLeg leg = Assert.IsType<MissedApproachInterceptLeg>(decot.InterceptBefore);
        TrueHeading inbound = leg.InboundCourse;
        var at = new LatLon(decot.Latitude, decot.Longitude);
        TickUntil(engine, aircraft, () => Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, at, inbound)) <= 0.05, 600);
        Tick(engine, 10);
        return (engine, aircraft);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            engine.TickOneSecond();
        }
    }

    /// <summary>The fix the missed navigation flies to, or null off it.</summary>
    private static string? MissedFixFlown(AircraftState aircraft) =>
        ((aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true } nav) && (nav.CurrentFixIndex < nav.Fixes.Count))
            ? nav.Fixes[nav.CurrentFixIndex].Name
            : null;

    /// <summary>
    /// The aircraft of <see cref="ClearedStraightIn"/>, landing cleared, <paramref name="toThresholdNm"/> before the threshold
    /// along the runway (negative: past it).
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) ShortFinal(Stage stage, double toThresholdNm, string type)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ClearedStraightIn(stage, type);
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 900);
        Send(engine, aircraft, "CLAND");
        TickUntil(engine, aircraft, () => -GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) <= toThresholdNm, 900);
        return (engine, aircraft, runway);
    }

    /// <summary>
    /// Ticks until <paramref name="fix"/> is sequenced, the aircraft never more than <see cref="InterceptDepartureNm"/> off the
    /// line from <paramref name="from"/> to it.
    /// </summary>
    private static void AssertDirectTo(SimulationEngine engine, AircraftState aircraft, LatLon from, string fix)
    {
        LatLon to = FixPosition(fix);
        var line = new TrueHeading(GeoMath.BearingTo(from, to));
        for (int t = 0; !(aircraft.Targets.SequencedFixes?.Contains(fix) ?? false); t++)
        {
            Assert.True(t < 900, $"hung: never reached {fix}: {GeoMath.DistanceNm(aircraft.Position, to):F1} NM from it");
            engine.TickOneSecond();
            double off = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, from, line));
            Assert.True(off <= InterceptDepartureNm, $"t={t}: {off:F2} NM off the line to {fix}");
        }
    }

    private sealed record Stage(string Airport, string RunwayId, string ApproachId, string Faf, int FafAltitudeFt);

    /// <summary>What a missed leg flew: its farthest departure from the straight line to its fix, and its magnetic tracks.</summary>
    private sealed class LegFlown
    {
        public double MaxDepartureNm { get; set; }

        public List<double> Tracks { get; } = [];

        /// <summary>The seconds the leg's track was within 3 deg of <paramref name="magneticDeg"/>.</summary>
        public int SecondsOnTrack(double magneticDeg) =>
            Tracks.Count(track => new MagneticHeading(magneticDeg).AbsAngleTo(new MagneticHeading(track)) <= 3.0);
    }
}
