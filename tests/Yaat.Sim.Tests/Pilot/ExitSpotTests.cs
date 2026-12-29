using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Where a pilot says it is after leaving the runway, decided on the real OAK and SFO layouts, and the compass point of a
/// bearing's word.
/// </summary>
public class ExitSpotTests
{
    public ExitSpotTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("OAK", "W", "30", null)]
    [InlineData("SFO", "E", "28R", null)]
    [InlineData(null, "W", "30", null)]
    [InlineData(null, "RWY01L/19R", "28R", null)]
    public void ATaxiway_IsSaidAsNamed(string? airport, string taxiway, string cleared, string? requested) =>
        Assert.Equal(new ExitSpot.OnTaxiway(taxiway), Decide(airport, taxiway, cleared, requested));

    [Theory]
    [InlineData("OAK", "28L", "28R", null, "28L")]
    [InlineData("SFO", "1L", "28R", null, "1L")]
    [InlineData("SFO", "RWY01L/19R", "28R", "1L", "1L")]
    [InlineData("SFO", "RWY01L/19R", "28R", "19R", "19R")]
    [InlineData("SFO", "RWY01L/19R", "28R", null, "1L")]
    public void ARunway_IsNamedByItsEnd(string airport, string taxiway, string cleared, string? requested, string runway) =>
        Assert.Equal(new ExitSpot.OnRunway(runway), Decide(airport, taxiway, cleared, requested));

    [Theory]
    [InlineData(22.5, CompassPoint.Northeast)]
    [InlineData(22.4, CompassPoint.North)]
    [InlineData(67.5, CompassPoint.East)]
    [InlineData(337.5, CompassPoint.North)]
    [InlineData(-10, CompassPoint.North)]
    [InlineData(135, CompassPoint.Southeast)]
    [InlineData(225, CompassPoint.Southwest)]
    [InlineData(315, CompassPoint.Northwest)]
    public void ABearing_IsThePointOfItsSector(double bearing, CompassPoint point) =>
        Assert.Equal(point, PilotResponder.CompassPointOf(PilotResponder.BearingToCardinal8(bearing)));

    private static ExitSpot Decide(string? airport, string taxiway, string cleared, string? requested)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N152SP",
            AircraftType = "C172",
            Phases = new PhaseList { RequestedExit = requested is null ? null : new ExitPreference { Taxiway = requested } },
        };
        aircraft.Ground.Layout = airport is null ? null : Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));
        return PilotResponder.ExitSpotOf(aircraft, cleared, taxiway);
    }
}
