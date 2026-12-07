using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests;

/// <summary>
/// <c>PRA</c> takes an altitude in hundreds, where 0 clears the pilot-reported altitude — the form
/// CRC's STARS "000" entry sends. The zero form parses to <c>PilotReportedAltitudeCommand(0)</c> and
/// the engine nulls the field; another command that shares the hundreds parser still refuses 0.
/// </summary>
public sealed class PilotReportedAltitudeParserTests
{
    [Theory]
    [InlineData("PRA 0")]
    [InlineData("PRA 00")]
    [InlineData("PRA 000")]
    public void PilotReportedAltitude_Zero_ParsesAsClear(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);

        Assert.True(result.IsSuccess, result.Reason);
        PilotReportedAltitudeCommand command = Assert.IsType<PilotReportedAltitudeCommand>(result.Value);
        Assert.Equal(0, command.AltitudeHundreds);
    }

    [Fact]
    public void PilotReportedAltitude_Fifty_IsFiftyHundredFeet()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("PRA 50");

        Assert.True(result.IsSuccess, result.Reason);
        PilotReportedAltitudeCommand command = Assert.IsType<PilotReportedAltitudeCommand>(result.Value);
        Assert.Equal(50, command.AltitudeHundreds);
    }

    [Fact]
    public void PilotReportedAltitude_WithoutArgument_IsRefused()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("PRA");

        Assert.False(result.IsSuccess);
        Assert.Contains("requires an altitude argument", result.Reason);
    }

    [Fact]
    public void Cruise_Zero_IsStillRefused()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CRUISE 0");

        Assert.False(result.IsSuccess);
        Assert.Contains("invalid altitude '0'", result.Reason);
    }

    [Fact]
    public void ParsedClear_BlanksTheTrackAltitude()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("PRA 0");
        Assert.True(result.IsSuccess, result.Reason);
        PilotReportedAltitudeCommand command = Assert.IsType<PilotReportedAltitudeCommand>(result.Value);

        var ac = new AircraftState { Callsign = "N123AB", AircraftType = "C172" };
        ac.Stars.PilotReportedAltitude = 50;

        CommandResult applied = TrackEngine.HandlePilotReportedAltitude(ac, command.AltitudeHundreds);

        Assert.True(applied.Success);
        Assert.Null(ac.Stars.PilotReportedAltitude);
    }
}
