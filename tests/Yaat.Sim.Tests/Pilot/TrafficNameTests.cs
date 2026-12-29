using Xunit;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>The coded, written and spoken names <see cref="TrafficName"/> gives an aircraft.</summary>
public sealed class TrafficNameTests
{
    public TrafficNameTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Aircraft(string callsign, string type) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = new LatLon(37.6207, -122.3827),
            TrueHeading = new TrueHeading(270),
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };

    [Theory]
    [InlineData("HAL51", "A332", "HAL heavy", "Hawaiian heavy", "hawaiian heavy")]
    [InlineData("UAL456", "B738", "UAL", "United", "united")]
    [InlineData("UAE380", "A388", "UAE super", "Emirates super", "emirates super")]
    [InlineData("UPS2951", "B763", "UPS heavy", "UPS heavy", "ups heavy")]
    [InlineData("KLM605", "B77W", "KLM heavy", "KLM heavy", "klm heavy")]
    [InlineData("N12345", "C172", "C172", "Cessna", "cessna")]
    [InlineData("N1", "PC12", "PC12", "Pilatus", "pilatus")]
    [InlineData("N1", "GLF5", "GLF5", "Gulfstream", "gulfstream")]
    [InlineData("N1", "AT76", "AT76", "ATR", "atr")]
    [InlineData("N1", "AT3T", "AT3T", "AT3T", "alpha tango three tango")]
    [InlineData("N1", "A223", "A223", "A223", "alpha two two three")]
    [InlineData("N12345", "ZZZZ", "ZZZZ", "ZZZZ", "zulu zulu zulu zulu")]
    [InlineData("ZZQ123", "C172", "ZZQ", "Cessna", "cessna")]
    [InlineData("ZZQ123", "", "ZZQ", "traffic", "traffic")]
    public void Of_NamesTheAircraft(string callsign, string type, string coded, string written, string spoken)
    {
        var name = TrafficName.Of(Aircraft(callsign, type));

        Assert.Equal(new TrafficName(coded, written, spoken), name);
    }

    [Fact]
    public void Of_NoAirlineAndNoType_IsNull() => Assert.Null(TrafficName.Of(Aircraft("N12345", "")));
}
