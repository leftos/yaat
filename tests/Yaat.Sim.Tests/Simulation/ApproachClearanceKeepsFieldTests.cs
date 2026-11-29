using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3108: an approach clearance keeps the pilot's field-in-sight report. KFAT 29R, a B738 ten miles out at 4000 ft on
/// the final approach course, real navdata: an <c>RFIS</c> first, then an instrument clearance (<c>CAPP</c>, <c>PTAC</c>,
/// <c>JAPP</c>) that leaves the report standing, so the <c>CVA</c> that follows is not refused for want of a second one.
/// </summary>
public class ApproachClearanceKeepsFieldTests
{
    public ApproachClearanceKeepsFieldTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState MakeArrival()
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");
        (double lat, double lon) = GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, runway.TrueHeading.ToReciprocal(), 10);
        return new AircraftState
        {
            Callsign = "N3108",
            AircraftType = "B738",
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = 4000,
            IndicatedAirspeed = 210,
            Position = new LatLon(lat, lon),
            FlightPlan = new AircraftFlightPlan { Destination = "FAT", FlightRules = "IFR" },
        };
    }

    private static CommandResult Dispatch(string text, AircraftState aircraft) =>
        CommandDispatcher.Dispatch(CommandParser.Parse(text).Value!, aircraft, TestDispatch.Context(new Random(1)));

    /// <summary>The arrival with the field reported: an <c>RFIS</c> in clear weather ten miles out acquires it.</summary>
    private static AircraftState Reported()
    {
        AircraftState aircraft = MakeArrival();
        CommandResult rfis = Dispatch("RFIS", aircraft);
        Assert.True(rfis.Success, rfis.Message);
        Assert.True(aircraft.Approach.HasReportedFieldInSight, "the fixture needs the field reported before the clearance");
        return aircraft;
    }

    /// <summary>The clearance applies, the report still stands, and a <c>CVA 29R</c> after it is accepted.</summary>
    private static void AssertReportSurvivesAndTheVisualIsAccepted(AircraftState aircraft, string clearance)
    {
        CommandResult result = Dispatch(clearance, aircraft);
        Assert.True(result.Success, result.Message);
        Assert.True(aircraft.Approach.HasReportedFieldInSight, $"{clearance} must not wipe the field-in-sight report");

        CommandResult visual = Dispatch("CVA 29R", aircraft);
        Assert.True(visual.Success, visual.Message);
        Assert.Equal("VIS29R", aircraft.Phases?.ActiveApproach?.ApproachId);
    }

    [Fact]
    public void Capp_KeepsTheFieldInSightReport()
    {
        AircraftState aircraft = Reported();
        CommandResult expected = Dispatch("EAPP I29RY", aircraft);
        Assert.True(expected.Success, expected.Message);

        AssertReportSurvivesAndTheVisualIsAccepted(aircraft, "CAPP");
    }

    [Fact]
    public void Ptac_KeepsTheFieldInSightReport() => AssertReportSurvivesAndTheVisualIsAccepted(Reported(), "PTAC 290 040 I29RY");

    [Fact]
    public void Japp_KeepsTheFieldInSightReport() => AssertReportSurvivesAndTheVisualIsAccepted(Reported(), "JAPP I29RY");
}
