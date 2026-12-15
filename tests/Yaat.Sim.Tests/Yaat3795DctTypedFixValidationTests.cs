using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3795: the programmed-fix check on a DCT, TLDCT/TRDCT or ADCT covers only the fixes the controller typed. The
/// fixes the parser chains from the filed route after the last typed fix are by definition programmed (a FAT departure
/// filing "BULL3 NTELL FRAME TTE HIHWY IVINS2", no active STAR).
/// </summary>
public class Yaat3795DctTypedFixValidationTests
{
    private const string FatDepartureRoute = "BULL3 NTELL FRAME TTE HIHWY IVINS2";

    private static readonly string[] FrameChain = ["FRAME", "TTE", "HIHWY", "MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"];

    private static readonly string[] StarFixChain = ["MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"];

    public Yaat3795DctTypedFixValidationTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("DCT FRAME", null)]
    [InlineData("TRDCT FRAME", TurnDirection.Right)]
    [InlineData("TLDCT FRAME", TurnDirection.Left)]
    public void DctToTypedRouteFix_BeforeNamedStar_AcceptedAndChainsTheStar(string command, TurnDirection? turn)
    {
        (SimulationEngine engine, AircraftState aircraft) = FatDeparture();

        CommandResult result = engine.SendCommand(aircraft.Callsign, command);

        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
        Assert.DoesNotContain("not programmed", result.Message ?? "");
        Assert.Equal(FrameChain, aircraft.Targets.NavigationRoute.Select(t => t.Name));
        Assert.Equal(turn, aircraft.Targets.PreferredTurnDirection);
    }

    [Fact]
    public void AdctToTypedRouteFix_BeforeNamedStar_Accepted()
    {
        (SimulationEngine engine, AircraftState aircraft) = FatDeparture();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "ADCT FRAME");

        Assert.True(result.Success, $"'{result.Message}'");
        Assert.DoesNotContain("not programmed", result.Message ?? "");
        string[] names = [.. aircraft.Targets.NavigationRoute.Select(t => t.Name)];
        Assert.Equal(FrameChain, names.TakeLast(FrameChain.Length));
    }

    [Theory]
    [InlineData("DCT MAIDD")]
    [InlineData("TLDCT MAIDD")]
    [InlineData("TRDCT MAIDD")]
    public void DctToTypedFixInsideNamedStar_AcceptedAndChainsTheRestOfTheStar(string command)
    {
        (SimulationEngine engine, AircraftState aircraft) = FatDeparture();

        CommandResult result = engine.SendCommand(aircraft.Callsign, command);

        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
        Assert.DoesNotContain("not programmed", result.Message ?? "");
        Assert.Equal(StarFixChain, aircraft.Targets.NavigationRoute.Select(t => t.Name));
    }

    [Fact]
    public void AdctToTypedFixInsideNamedStar_AcceptedAndChainsTheRestOfTheStar()
    {
        (SimulationEngine engine, AircraftState aircraft) = FatDeparture();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "ADCT MAIDD");

        Assert.True(result.Success, $"'{result.Message}'");
        Assert.DoesNotContain("not programmed", result.Message ?? "");
        string[] names = [.. aircraft.Targets.NavigationRoute.Select(t => t.Name)];
        Assert.Equal(StarFixChain, names.TakeLast(StarFixChain.Length));
    }

    [Theory]
    [InlineData("DCT SUNOL")]
    [InlineData("TLDCT SUNOL")]
    [InlineData("TRDCT SUNOL")]
    [InlineData("ADCT SUNOL")]
    public void TypedFixOffTheRoute_NotProgrammed_StillRefused(string command)
    {
        (SimulationEngine engine, AircraftState aircraft) = FatDeparture();

        CommandResult result = engine.SendCommand(aircraft.Callsign, command);

        Assert.False(result.Success);
        Assert.Equal("Fix SUNOL not programmed — use DCTF to override", result.Message);
        Assert.Empty(aircraft.Targets.NavigationRoute);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) FatDeparture()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N500RB",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(100),
            Altitude = 5000,
            IndicatedAirspeed = 200,
            Position = new LatLon(36.776, -119.72),
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KFAT",
                Destination = "KVNY",
                Route = FatDepartureRoute,
            },
            HasMadeInitialContact = true,
            HasControllerAcknowledgedInitialContact = true,
        };
        SimulationEngine engine = NewEngine("FAT");
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }
}
