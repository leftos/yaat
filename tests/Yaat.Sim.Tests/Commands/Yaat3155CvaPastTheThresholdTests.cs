using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A visual approach's join is cut where the final no longer lies ahead: a no-vector angled join on the intercept point it
/// would navigate to (5 nm out for a jet, 3 nm otherwise), every other join on the landing threshold, and an aircraft
/// established over the runway keeps the straight-in. Past the cut the visual is a pattern entry, and an angled join there
/// navigates to an intercept point 5 nm out on the final whose continuous descent, judged by straight-line distance to the
/// threshold, takes the jet down the 3 degree path on the downwind side. KFAT 29R (final course about 305.5 true), a B738
/// at 1,500 ft AGL and 180 kt, 2 nm past the departure end and 1 nm left of the extended centerline on a crosswind (CVA
/// variety case 9), real navdata.
/// </summary>
public sealed class Yaat3155CvaPastTheThresholdTests
{
    private const string Callsign = "N3155";
    private const double PastDepartureEndNm = 2.0;
    private const double LeftOfCenterlineNm = 1.0;
    private const double IssueAglFt = 1500.0;
    private const double IasKts = 180.0;

    // The variety suite's PatternAltitudeUntilAbeam floor for a jet cleared at 1,500 ft AGL: min(1,500, 1,500) - 300 ft.
    private const double PatternFloorAglFt = 1200.0;
    private const int GuardSeconds = 300;

    /// <summary>The jet's angled-join intercept distance, which the test placements are measured against.</summary>
    private const double JetInterceptDistNm = 5.0;

    /// <summary>A 2,000 ft deck with 10 SM visibility: basic VFR, but below the pattern-entry ceiling.</summary>
    private const string TwoThousandFootDeck = "KFAT 121853Z 29008KT 10SM BKN020 20/12 A2992";

    public Yaat3155CvaPastTheThresholdTests() => TestVnasData.EnsureInitialized();

    private static RunwayInfo Fat29R =>
        NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");

    /// <summary>The crosswind exactly 90 degrees off the final (case 9) and one degree inside the angled band.</summary>
    [Theory]
    [InlineData(-90.0)]
    [InlineData(-89.0)]
    public void CrosswindPastTheDepartureEnd_EntersThePattern(double headingOffsetDeg)
    {
        (SimulationEngine engine, AircraftState ac) = Build(headingOffsetDeg);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        Assert.True(phases[0] is PatternEntryPhase or DownwindPhase, $"first phase {phases[0].GetType().Name}");
        Assert.DoesNotContain(phases, p => p is ApproachNavigationPhase);
    }

    /// <summary>AIM 4-3-3: pattern altitude is held on the downwind side until abeam the approach end.</summary>
    [Theory]
    [InlineData(-90.0)]
    [InlineData(-89.0)]
    public void CrosswindPastTheDepartureEnd_HoldsPatternAltitudeUntilAbeamTheThreshold(double headingOffsetDeg)
    {
        (SimulationEngine engine, AircraftState ac) = Build(headingOffsetDeg);
        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);
        var threshold = new LatLon(Fat29R.ThresholdLatitude, Fat29R.ThresholdLongitude);

        double lowestAglFt = double.MaxValue;
        int lowestAt = 0;
        int? abeamAt = null;
        for (int t = 1; (t <= GuardSeconds) && (abeamAt is null); t++)
        {
            engine.TickOneSecond();
            if (GeoMath.AlongTrackDistanceNm(ac.Position, threshold, Fat29R.TrueHeading) <= 0.0)
            {
                abeamAt = t;
            }
            else if (ac.Altitude - Fat29R.ElevationFt < lowestAglFt)
            {
                lowestAglFt = ac.Altitude - Fat29R.ElevationFt;
                lowestAt = t;
            }
        }

        Assert.True(abeamAt is not null, $"never abeam the threshold within {GuardSeconds} s");
        Assert.True(
            lowestAglFt >= PatternFloorAglFt,
            $"descended to {lowestAglFt:F0} ft AGL at t+{lowestAt}s before abeam the threshold (t+{abeamAt}s); floor {PatternFloorAglFt:F0}"
        );
    }

    /// <summary>Flying runway heading past the departure end: the final lies behind it, so a straight-in is no join.</summary>
    [Fact]
    public void RunwayHeadingPastTheDepartureEnd_EntersThePattern()
    {
        (SimulationEngine engine, AircraftState ac) = Build(0.0);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        Assert.True(phases[0] is PatternEntryPhase or DownwindPhase, $"first phase {phases[0].GetType().Name}");
        Assert.DoesNotContain(phases, p => p is ApproachNavigationPhase);
    }

    /// <summary>
    /// A position from the landing threshold: along the runway heading (negative short of the threshold), across it
    /// (negative left of the centerline), and the heading flown, as an offset off the final.
    /// </summary>
    private readonly record struct Placement(double AlongTrackNm, double CrossTrackNm, double HeadingOffsetDeg, string AircraftType, double AglFt);

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(double headingOffsetDeg) =>
        Build(
            new Placement(
                (Fat29R.PavementLengthFt / GeoMath.FeetPerNm) + PastDepartureEndNm,
                -LeftOfCenterlineNm,
                headingOffsetDeg,
                "B738",
                IssueAglFt
            )
        );

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(Placement placement)
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3155",
                ScenarioName = "3155",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
            },
        };

        RunwayInfo rwy = Fat29R;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon onCenterline = GeoMath.ProjectPoint(threshold, rwy.TrueHeading, placement.AlongTrackNm);
        LatLon position = GeoMath.ProjectPoint(onCenterline, rwy.TrueHeading + 90.0, placement.CrossTrackNm);
        TrueHeading heading = rwy.TrueHeading + placement.HeadingOffsetDeg;
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = placement.AircraftType,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = rwy.ElevationFt + placement.AglFt,
            IndicatedAirspeed = IasKts,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "FAT",
                Destination = "FAT",
                FlightRules = "IFR",
            },
        };
        ac.Declination = MagneticDeclination.GetDeclination(ac.Position, engine.Scenario.MagneticModelDateUtc);
        ac.Approach.HasReportedFieldInSight = true;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>
    /// A jet 2 nm short, 1 nm right of the centerline and converging at 60 degrees off, is inside its 5 nm intercept
    /// point with that point behind it, so the angled join would fly it back; it enters the pattern instead.
    /// </summary>
    [Fact]
    public void JetTwoMilesShortAt60DegreesOff_EntersThePatternInsteadOfFlyingBackToTheJoin()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-2.0, 1.0, -60.0, "B738", IssueAglFt));
        RunwayInfo rwy = Fat29R;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        LatLon interceptPoint = GeoMath.ProjectPoint(threshold, rwy.TrueHeading.ToReciprocal(), JetInterceptDistNm);
        double bearingToInterceptDeg = GeoMath.BearingTo(ac.Position, interceptPoint);
        Assert.True(
            GeoMath.AbsBearingDifference(ac.TrueHeading.Degrees, bearingToInterceptDeg) > 90.0,
            $"the fixture must put the jet's intercept point behind it: bearing {bearingToInterceptDeg:F0}, heading {ac.TrueHeading.Degrees:F0}"
        );

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        Assert.True(phases[0] is PatternEntryPhase or DownwindPhase, $"first phase {phases[0].GetType().Name}");
        Assert.DoesNotContain(phases, p => p is ApproachNavigationPhase);
    }

    /// <summary>
    /// Inside its intercept point with that point behind it, a jet whose own heading meets the centerline 3.4 nm from the
    /// threshold holds that heading and intercepts like a vectored join: it is not a pattern entry, and a 2,000 ft deck
    /// that refuses a pattern entry under the ceiling gate accepts the clearance.
    /// </summary>
    [Fact]
    public void JetFourMilesOutAt40DegreesOff_JoinsOnItsOwnHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-4.0, 0.5, -40.0, "B738", IssueAglFt));
        engine.World.Weather = new WeatherProfile { Metars = [TwoThousandFootDeck] };
        TrueHeading held = ac.TrueHeading;

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        InterceptCoursePhase join = Assert.IsType<InterceptCoursePhase>(phases[0]);
        Assert.Null(join.AssignedInterceptHeading);
        Assert.IsType<FinalApproachPhase>(phases[1]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase or DownwindPhase);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.True(
            ac.Targets.TargetTrueHeading.Value.AbsAngleTo(held) < 1.0,
            $"target {ac.Targets.TargetTrueHeading.Value.Degrees:F1}, held {held.Degrees:F1}"
        );
    }

    /// <summary>
    /// Inside its intercept point, the point itself still lies ahead of the join heading (about 28 degrees off it), so the
    /// aircraft flies the angled join to it.
    /// </summary>
    [Fact]
    public void InterceptPointAhead_FliesTheAngledJoin()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-4.0, 3.0, -80.0, "B738", IssueAglFt));

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        ApproachNavigationPhase join = Assert.IsType<ApproachNavigationPhase>(phases[0]);
        Assert.Contains(join.Fixes, f => f.Name == "INTCP");
    }

    /// <summary>A no-vector join within 30 degrees never navigates to an intercept point, so the threshold cut stands.</summary>
    [Fact]
    public void NoVectorStraightInWithin30Degrees_KeepsTheThresholdCut()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-2.0, 0.5, -20.0, "B738", IssueAglFt));

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.IsType<FinalApproachPhase>(Phases(ac)[0]);
    }

    /// <summary>A piston 4 nm short is outside its 3 nm intercept point, so it still flies the angled join to it.</summary>
    [Fact]
    public void PistonFourMilesOutAt60DegreesOff_FliesTheAngledJoin()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-4.0, 0.0, 60.0, "C172", IssueAglFt));

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        ApproachNavigationPhase join = Assert.IsType<ApproachNavigationPhase>(phases[0]);
        Assert.Contains(join.Fixes, f => f.Name == "INTCP");
    }

    /// <summary>
    /// Half a mile past the landing threshold on the centerline, on the runway heading at 50 ft AGL: established over the
    /// runway, so the clearance keeps the straight-in instead of building a pattern.
    /// </summary>
    [Fact]
    public void EstablishedOverTheRunwayLow_IsNotAPatternEntry()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(0.5, 0.0, 0.0, "B738", 50.0));

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        Assert.IsType<FinalApproachPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase or DownwindPhase);
    }

    /// <summary>The same position at 1,000 ft AGL is above the established height and enters the pattern.</summary>
    [Fact]
    public void OverTheRunwayAtPatternHeight_EntersThePattern()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(0.5, 0.0, 0.0, "B738", 1000.0));

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        List<Phase> phases = Phases(ac);
        Assert.True(phases[0] is PatternEntryPhase or DownwindPhase, $"first phase {phases[0].GetType().Name}");
        Assert.DoesNotContain(phases, p => p is ApproachNavigationPhase);
    }

    private static List<Phase> Phases(AircraftState ac) => (ac.Phases ?? throw new InvalidOperationException("no phases")).Phases;
}
