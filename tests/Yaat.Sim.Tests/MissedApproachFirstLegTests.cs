using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3081 review: a go-around on a published missed approach that opens with a fix-less CA leg below the missed-approach
/// altitude flies the final approach course to the MAP, then that leg's course, not the runway heading, until it turns; with
/// a named MAP fix it does not turn before it passes that fix along the final approach course (AIM 5-4-21.b). Real Alaska CIFP:
/// PAGX RNAV (GPS) 17 (MAP UXSOJ,
/// "CA 190.6 to 538" on runway 17's 170.6) and PAHL VOR/DME 3 (MAP OTOYU, "CA 002.2 to 700" on runway 3's 032).
/// </summary>
public class MissedApproachFirstLegTests(ITestOutputHelper output)
{
    /// <summary>The steady crosswind (kt) the first-leg tests fly in, from 90 deg left of the first leg's course.</summary>
    private const double CrosswindKts = 25.0;

    private static readonly Stage KsfoI19L = new("KSFO", "19L", "I19L", "SHAKE", 2800);
    private static readonly Stage KcdsS36 = new("KCDS", "36", "S36", "CDS", 3000);
    private static readonly Stage KrfdI07 = new("KRFD", "07", "I07", "CUDUP", 2500);

    /// <summary>
    /// YAAT-3766: KSFO ILS 19L (CA 193.8 to 1,100), a go-around 0.3 NM before the runway MAP in a 25 kt crosswind: past the
    /// MAP the CA course is flown as a track, wind-corrected, so the ground track holds it to the turn altitude: a CA leg is a course, tracked (ARINC 424),
    /// and the missed approach's obstacle protection lies only along its segment (AIM 5-4-21.h).
    /// </summary>
    [Fact]
    public void KsfoIls19L_CaFirstLegInACrosswind_TracksTheCourse()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ShortFinal(KsfoI19L, 0.3, "C172");
        AssertTracksTheCourse(engine, aircraft);
    }

    /// <summary>
    /// YAAT-3766: PAGX RNAV (GPS) 17 (CA 190.6 to 538), a go-around just past UXSOJ in a 25 kt crosswind: the CA course is
    /// held as a track to the turn altitude. Staged at 350 ft past UXSOJ, as <see cref="BareGoAround_PagxR17_AtUxsoj_FliesTheCaCourseToTheTrigger"/> is.
    /// </summary>
    [Fact]
    public void PagxRnav17_CaFirstLegInACrosswind_TracksTheCourse()
    {
        LatLon uxsoj = FixPosition("UXSOJ");
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("PAGX", "R17", ["QOYJY", "CUPDU"], uxsoj, 1.0);
        TrueHeading finalCourse = aircraft.Phases!.ActiveApproach!.FinalApproachCourse;
        TickUntil(engine, aircraft, () => GeoMath.AlongTrackDistanceNm(aircraft.Position, uxsoj, finalCourse) >= 0.0, 120);
        aircraft.Altitude = Math.Min(aircraft.Altitude, 350);
        aircraft.VerticalSpeed = 0;
        AssertTracksTheCourse(engine, aircraft);
    }

    /// <summary>
    /// YAAT-3766: KCDS VOR 36 (FA RW36 3,400 course 352), a go-around just past the runway MAP in a 25 kt crosswind: the FA
    /// course is held as a track to its altitude.
    /// </summary>
    [Fact]
    public void KcdsS36_FaFirstLegInACrosswind_TracksTheCourse()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ShortFinal(KcdsS36, -0.05, "C172");
        AssertTracksTheCourse(engine, aircraft);
    }

    /// <summary>
    /// KRFD ILS 7 (VA 068 to 3,000), a go-around just past the runway MAP in a 25 kt crosswind: a VA leg is a heading, flown
    /// as it is (turned true), and the track drifts with the wind.
    /// </summary>
    [Fact]
    public void KrfdI07_VaFirstLegInACrosswind_HoldsTheHeading()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = ShortFinal(KrfdI07, -0.05, "C172");
        TrueHeading leg = FirstLeg(aircraft, isCourse: false);
        List<(double Track, double Heading)> last = GoAroundInACrosswind(engine, aircraft, leg);
        foreach ((double track, double heading) in last)
        {
            double off = leg.AbsAngleTo(new TrueHeading(heading));
            output.WriteLine($"heading {heading:F1} track {track:F1} true, VA {leg.Degrees:F1}");
            Assert.True(off <= 1.0, $"heading {heading:F1} true is {off:F1} deg off the VA heading {leg.Degrees:F1}");
        }
    }

    /// <summary>
    /// YAAT-3766: a go-around restored past the MAP flies its first-leg course wind-corrected when the snapshot carries the
    /// course flag, and as it is (a heading) when it does not, as a snapshot taken before the flag existed did; the flag is
    /// written only when set.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void GoAroundSnapshot_KeepsTheLegCourseFlag_AndOneWithoutItFliesTheLegRaw(bool? legIsCourse)
    {
        const double legDeg = 207.5;
        var dto = new GoAroundPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 5,
            ReenterPattern = false,
            FieldElevation = 13,
            RunwayTrueHeadingDeg = 193.0,
            HeadingAssigned = false,
            ClimbBeyondTriggerFt = 3000,
            MapInboundCourseDeg = 193.0,
            LegTrueCourseDeg = legDeg,
            LegIsCourse = legIsCourse,
        };
        string json = JsonSerializer.Serialize(dto, RecordingJsonOptions.Default);
        Assert.Equal(legIsCourse is not null, json.Contains("LegIsCourse", StringComparison.OrdinalIgnoreCase));
        GoAroundPhaseDto read = Assert.IsType<GoAroundPhaseDto>(JsonSerializer.Deserialize<GoAroundPhaseDto>(json, RecordingJsonOptions.Default));
        var phase = GoAroundPhase.FromSnapshot(read);
        Assert.Equal(legIsCourse, Assert.IsType<GoAroundPhaseDto>(phase.ToSnapshot()).LegIsCourse);

        TestVnasData.EnsureInitialized();
        var aircraft = new AircraftState
        {
            Callsign = "N123",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(legDeg),
            Altitude = 600,
            IndicatedAirspeed = 100,
            Position = new LatLon(37.6, -122.38),
            FlightPlan = new AircraftFlightPlan { Destination = "KSFO" },
            Phases = new PhaseList(),
        };
        var weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 117.5 - aircraft.Declination, Speed = CrosswindKts }] };
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        var ctx = new PhaseContext
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1,
            ActiveRunways = ActiveRunways.Empty,
            FieldElevation = 13,
            Weather = weather,
            Logger = minimal.Logger,
        };
        phase.OnTick(ctx);

        double wca = FlightPhysics.WindCorrectionAngleDeg(aircraft, weather, legDeg, 0);
        double expected = (legIsCourse == true) ? legDeg + wca : legDeg;
        double flown = Assert.IsType<TrueHeading>(aircraft.Targets.TargetTrueHeading).Degrees;
        output.WriteLine($"flag {legIsCourse?.ToString() ?? "absent"}: flies {flown:F2} true (wca {wca:F2})");
        Assert.True(Math.Abs(wca) > 5.0, $"the crosswind corrects by only {wca:F2} deg");
        Assert.Equal(expected, flown, 3);
    }

    /// <summary>
    /// KSMX RNAV (GPS) 30, a runway MAP: a bare go-around 2 NM out holds the final approach course to the MAP (the runway
    /// threshold), not the CA course 316.5 off runway 30's 301 (AIM 5-4-21.b).
    /// </summary>
    [Fact]
    public void BareGoAround_KsmxR30_BeforeTheRunwayMap_HoldsTheFinalApproachCourse()
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSMX", "30"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("KSMX", "R30", ["ELZUS", "PAMJI"], threshold, 2.0);
        ApproachClearance clearance = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);

        AssertFinalApproachCourseToTheMap(
            engine,
            aircraft,
            clearance.FinalApproachCourse,
            () => GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, clearance.FinalApproachCourse) < 0.0
        );
    }

    /// <summary>
    /// PAGX RNAV (GPS) 17, a named MAP: a bare go-around 1 NM before UXSOJ holds the final approach course to it (AIM
    /// 5-4-21.b: the IAP is flown to the MAP before any turn).
    /// </summary>
    [Fact]
    public void BareGoAround_PagxR17_BeforeUxsoj_HoldsTheFinalApproachCourseToIt()
    {
        LatLon uxsoj = FixPosition("UXSOJ");
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("PAGX", "R17", ["QOYJY", "CUPDU"], uxsoj, 1.0);
        TrueHeading finalCourse = aircraft.Phases!.ActiveApproach!.FinalApproachCourse;
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);

        AssertFinalApproachCourseToTheMap(
            engine,
            aircraft,
            finalCourse,
            () => GeoMath.AlongTrackDistanceNm(aircraft.Position, uxsoj, finalCourse) < 0.0
        );
    }

    /// <summary>
    /// A bare go-around at UXSOJ, below the 538 ft trigger, turns onto the CA course 190.6 and holds it within 3 deg until the
    /// trigger. Staged at 350 ft (212 ft above the field) past UXSOJ so the leg is flown at all.
    /// </summary>
    [Fact]
    public void BareGoAround_PagxR17_AtUxsoj_FliesTheCaCourseToTheTrigger()
    {
        LatLon uxsoj = FixPosition("UXSOJ");
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("PAGX", "R17", ["QOYJY", "CUPDU"], uxsoj, 1.0);
        TrueHeading finalCourse = aircraft.Phases!.ActiveApproach!.FinalApproachCourse;
        TickUntil(engine, aircraft, () => GeoMath.AlongTrackDistanceNm(aircraft.Position, uxsoj, finalCourse) >= 0.0, 120);
        aircraft.Altitude = Math.Min(aircraft.Altitude, 350);
        aircraft.VerticalSpeed = 0;
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        AssertLegCourseToTheTrigger(engine, aircraft, goAround, new MagneticHeading(190.6));
    }

    /// <summary>
    /// PAHL VOR/DME 3: a bare go-around 1.5 NM before OTOYU, the named MAP off the runway line, holds the final approach
    /// course to OTOYU and keeps the go-around until it passes it, though it climbs through the 700 ft trigger first; past
    /// OTOYU it flies the CA course 002.2 until the trigger, and the missed approach starts only then.
    /// </summary>
    [Fact]
    public void BareGoAround_PahlD03_BeforeTheNamedMapFix_DoesNotTurnUntilPastIt()
    {
        LatLon otoyu = FixPosition("OTOYU");
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("PAHL", "D03", ["FITUT", "ZUMEL"], otoyu, 1.5);
        TrueHeading finalCourse = aircraft.Phases!.ActiveApproach!.FinalApproachCourse;
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);

        bool aboveTriggerBeforeTheMap = AssertFinalApproachCourseToTheMap(
            engine,
            aircraft,
            finalCourse,
            () => GeoMath.AlongTrackDistanceNm(aircraft.Position, otoyu, finalCourse) < 0.0
        );

        Assert.True(aboveTriggerBeforeTheMap, "the go-around never climbed above the 700 ft trigger before OTOYU");
        AssertLegCourseToTheTrigger(engine, aircraft, goAround, new MagneticHeading(2.2));
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 60);
        double past = GeoMath.AlongTrackDistanceNm(aircraft.Position, otoyu, finalCourse);
        output.WriteLine($"missed approach began {past:F2} NM past OTOYU at {aircraft.Altitude:F0} ft");
        Assert.True(past >= 0.0, $"the missed approach began {-past:F2} NM before OTOYU");
    }

    /// <summary>
    /// Goes around in a steady crosswind from 90 deg left of the first missed leg's course (a CA or FA course) and asserts the
    /// ground track holds that course within 2 deg from the time the heading settles to the turn altitude.
    /// </summary>
    private void AssertTracksTheCourse(SimulationEngine engine, AircraftState aircraft)
    {
        TrueHeading leg = FirstLeg(aircraft, isCourse: true);
        foreach ((double track, double heading) in GoAroundInACrosswind(engine, aircraft, leg))
        {
            double off = leg.AbsAngleTo(new TrueHeading(track));
            output.WriteLine($"track {track:F1} heading {heading:F1} true, course {leg.Degrees:F1}");
            Assert.True(off <= 2.0, $"track {track:F1} true is {off:F1} deg off the course {leg.Degrees:F1}");
        }
    }

    /// <summary>The first missed leg's course or heading (true), asserted to be a course or a heading as named.</summary>
    private static TrueHeading FirstLeg(AircraftState aircraft, bool isCourse)
    {
        MissedApproachHeadingLeg leg = Assert.IsType<MissedApproachHeadingLeg>(aircraft.Phases?.ActiveApproach?.MissedApproachFirstLegCourse);
        Assert.Equal(isCourse, leg.IsCourse);
        return leg.TrueDirection(aircraft.Declination);
    }

    /// <summary>
    /// Sets a steady <see cref="CrosswindKts"/> wind from 90 deg left of <paramref name="leg"/>, goes around and ticks the
    /// go-around until it completes at the turn altitude. Returns each second's true track and heading once the heading has
    /// settled: after the last second it was 1 deg or more off the heading targeted (the turn onto the leg and its crab), at
    /// least 10 of them.
    /// </summary>
    private List<(double Track, double Heading)> GoAroundInACrosswind(SimulationEngine engine, AircraftState aircraft, TrueHeading leg)
    {
        double fromMagnetic = (((leg.Degrees - 90.0 - aircraft.Declination) % 360.0) + 360.0) % 360.0;
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = fromMagnetic, Speed = CrosswindKts }] };
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        var seconds = new List<(double Track, double Heading, bool Settled)>();
        for (int t = 0; goAround.Status == PhaseStatus.Active; t++)
        {
            Assert.True(t < 900, "the go-around never reached its turn altitude");
            engine.TickOneSecond();
            if (goAround.Status == PhaseStatus.Active)
            {
                bool settled = aircraft.Targets.TargetTrueHeading is { } target && (target.AbsAngleTo(aircraft.TrueHeading) < 1.0);
                seconds.Add((aircraft.TrueTrack.Degrees, aircraft.TrueHeading.Degrees, settled));
            }
        }

        int from = seconds.FindLastIndex(s => !s.Settled) + 1;
        output.WriteLine($"go-around flew {seconds.Count} s, settled for the last {seconds.Count - from} s, completed at {aircraft.Altitude:F0} ft");
        Assert.True(seconds.Count - from >= 10, $"the heading settled only {seconds.Count - from} s before the turn altitude");
        return [.. seconds[from..].Select(s => (s.Track, s.Heading))];
    }

    /// <summary>
    /// Ticks the go-around while <paramref name="beforeTheMap"/> holds: it stays the go-around, its track reaches the final
    /// approach course within 3 deg (it may start off it, flying the final's own track) and, once there, never leaves it.
    /// True when it climbed above 750 ft on the way.
    /// </summary>
    private static bool AssertFinalApproachCourseToTheMap(
        SimulationEngine engine,
        AircraftState aircraft,
        TrueHeading finalCourse,
        Func<bool> beforeTheMap
    )
    {
        bool above750 = false;
        bool onCourse = false;
        for (int t = 1; beforeTheMap(); t++)
        {
            Assert.True(t < 300, "never reached the MAP");
            engine.TickOneSecond();
            if (!beforeTheMap())
            {
                break;
            }

            Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
            double off = finalCourse.AbsAngleTo(aircraft.TrueTrack);
            Assert.True(
                !onCourse || (off <= 3.0),
                $"t={t}: track {aircraft.TrueTrack.Degrees:F1} true left the final approach course {finalCourse.Degrees:F1} by {off:F1} deg"
            );
            onCourse |= off <= 3.0;
            above750 |= aircraft.Altitude >= 750;
        }

        Assert.True(onCourse, $"the go-around never flew the final approach course {finalCourse.Degrees:F1} before the MAP");
        return above750;
    }

    /// <summary>
    /// Ticks the go-around until it completes: once its track is within 3 deg of the leg course it stays there. When the
    /// go-around is still running at the first tick, the track must reach the course before it completes.
    /// </summary>
    private void AssertLegCourseToTheTrigger(SimulationEngine engine, AircraftState aircraft, GoAroundPhase goAround, MagneticHeading course)
    {
        bool ranOn = goAround.Status == PhaseStatus.Active;
        bool onCourse = course.AbsAngleTo(aircraft.MagneticTrack) <= 3.0;
        for (int t = 0; goAround.Status == PhaseStatus.Active; t++)
        {
            Assert.True(t < 600, "the go-around never completed");
            engine.TickOneSecond();
            double off = course.AbsAngleTo(aircraft.MagneticTrack);
            if (off <= 3.0)
            {
                onCourse = true;
            }
            else if (onCourse && (goAround.Status == PhaseStatus.Active))
            {
                Assert.Fail($"t={t}: track {aircraft.MagneticTrack.Degrees:F1} is {off:F1} deg off the leg course {course.Degrees:F1}");
            }
        }

        output.WriteLine($"go-around completed at {aircraft.Altitude:F0} ft, track {aircraft.MagneticTrack.Degrees:F1}");
        Assert.True(!ranOn || onCourse, $"the go-around never flew the leg course {course.Degrees:F1}");
    }

    /// <summary>
    /// A C172 at 3,000 inbound to <paramref name="route"/>'s first fix, cleared for <paramref name="approachId"/> and flown down
    /// the final inside the final approach fix to <paramref name="distanceNm"/> from <paramref name="mapPoint"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedInsideTheFaf(
        string airport,
        string approachId,
        List<string> route,
        LatLon mapPoint,
        double distanceNm
    )
    {
        AircraftState aircraft = InboundAircraft(airport, approachId, route, 0, 3000);
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        TickUntil(
            engine,
            aircraft,
            () =>
                (aircraft.Phases?.CurrentPhase is FinalApproachPhase)
                && ApproachFinalCrossings.IsInsideFaf(aircraft, null)
                && (GeoMath.DistanceNm(aircraft.Position, mapPoint) <= distanceNm),
            2400
        );
        Assert.NotNull(aircraft.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt);
        return (engine, aircraft);
    }
}
