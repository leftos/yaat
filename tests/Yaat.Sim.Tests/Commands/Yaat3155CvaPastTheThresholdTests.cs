using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A visual approach cleared to an aircraft past the landing threshold is a pattern entry whatever its heading,
/// because the final lies behind it; an angled join there navigates to an intercept point 5 nm out on the final and the
/// continuous descent toward it, judged by straight-line distance to the threshold, takes the jet down the 3 degree path on
/// the downwind side. KFAT 29R (final course about 305.5 true), a B738 at 1,500 ft AGL and 180 kt, 2 nm past the departure
/// end and 1 nm left of the extended centerline on a crosswind (CVA variety case 9), real navdata.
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

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(double headingOffsetDeg)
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
        double pastThresholdNm = (rwy.PavementLengthFt / GeoMath.FeetPerNm) + PastDepartureEndNm;
        LatLon onCenterline = GeoMath.ProjectPoint(threshold, rwy.TrueHeading, pastThresholdNm);
        LatLon position = GeoMath.ProjectPoint(onCenterline, rwy.TrueHeading + 90.0, -LeftOfCenterlineNm);
        TrueHeading heading = rwy.TrueHeading + headingOffsetDeg;
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = rwy.ElevationFt + IssueAglFt,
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

    private static List<Phase> Phases(AircraftState ac) => (ac.Phases ?? throw new InvalidOperationException("no phases")).Phases;
}
