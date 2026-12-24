using Xunit;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// Tests that LiveWeatherService.GetArtccCenter maps the Honolulu, Guam and San Juan ARTCCs to
/// their primary airport's navigation-database position, the magnetic-declination proxy for the
/// surface and FD wind layers (GitHub issue #1470).
/// </summary>
public class LiveWeatherArtccCenterTests
{
    public LiveWeatherArtccCenterTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("ZHN", "HNL")]
    [InlineData("ZUA", "GUM")]
    [InlineData("ZSU", "SJU")]
    public void GetArtccCenter_UsesPrimaryAirportPosition(string artccId, string airportId) => AssertArtccCenterMatchesAirport(artccId, airportId);

    [Fact]
    public void GetArtccCenter_Zoa_StillUsesSfo() => AssertArtccCenterMatchesAirport("ZOA", "SFO");

    private static void AssertArtccCenterMatchesAirport(string artccId, string airportId)
    {
        LatLon center = LiveWeatherService.GetArtccCenter(artccId);
        (double Lat, double Lon)? airport = NavigationDatabase.Instance.GetAirportPosition(airportId);
        Assert.True(airport.HasValue, $"No navigation-database position for {airportId}");
        (double lat, double lon) = airport.Value;
        Assert.InRange(Math.Abs(center.Lat - lat), 0, 0.01);
        Assert.InRange(Math.Abs(center.Lon - lon), 0, 0.01);
    }
}
