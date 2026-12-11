using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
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
    /// <summary>
    /// KSMX RNAV (GPS) 30, a runway MAP: a bare go-around 2 NM out holds the final approach course to the MAP (the
    /// clearance's MAP distance, 0.5 NM with none), not the CA course 316.5 off runway 30's 301 (AIM 5-4-21.b).
    /// </summary>
    [Fact]
    public void BareGoAround_KsmxR30_BeforeTheRunwayMap_HoldsTheFinalApproachCourse()
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSMX", "30"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        (SimulationEngine engine, AircraftState aircraft) = ClearedInsideTheFaf("KSMX", "R30", ["ELZUS", "PAMJI"], threshold, 2.0);
        ApproachClearance clearance = aircraft.Phases!.ActiveApproach!;
        double mapNm = clearance.MapDistanceNm ?? 0.5;
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);

        AssertFinalApproachCourseToTheMap(
            engine,
            aircraft,
            clearance.FinalApproachCourse,
            () => -GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) > mapNm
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
