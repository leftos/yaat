using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>CVA [{runway}] [{airport}] [LEFT|RIGHT] [{floor}] [FOLLOW {callsign}]</c>: the runway comes first when given, an airport alone
/// is the airport-level visual (7110.65 7-4-3.c.4), and a keyword is never read as the runway. Each form round-trips
/// through the canonical text the describer prints.
/// </summary>
public class CvaGrammarTests
{
    [Theory]
    [InlineData("CVA", null, null, null, null, false)]
    [InlineData("CVA 28R", "28R", null, null, null, false)]
    [InlineData("CVA 9", "9", null, null, null, false)]
    [InlineData("CVA 28R OAK", "28R", "OAK", null, null, false)]
    [InlineData("CVA OAK", null, "OAK", null, null, false)]
    [InlineData("CVA KOAK", null, "KOAK", null, null, false)]
    [InlineData("CVA 28R LEFT", "28R", null, PatternDirection.Left, null, false)]
    [InlineData("CVA 28R FOLLOW AAL1", "28R", null, null, "AAL1", false)]
    [InlineData("CVA 28R LEFT FOLLOW AAL1", "28R", null, PatternDirection.Left, "AAL1", false)]
    [InlineData("CVA 28R OAK RIGHT FOLLOW AAL1", "28R", "OAK", PatternDirection.Right, "AAL1", false)]
    [InlineData("CVA LEFT", null, null, PatternDirection.Left, null, false)]
    [InlineData("CVA FOLLOW AAL1", null, null, null, "AAL1", false)]
    [InlineData("CVA OAK FOLLOW AAL1", null, "OAK", null, "AAL1", false)]
    [InlineData("CVAF 28R", "28R", null, null, null, true)]
    [InlineData("CVAF O69", null, "O69", null, null, true)]
    [InlineData("VISUAL 28r oak", "28R", "OAK", null, null, false)]
    public void Parse_ReadsEachForm(string input, string? runway, string? airport, PatternDirection? direction, string? follow, bool force)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);

        Assert.True(result.IsSuccess, result.Reason);
        ClearedVisualApproachCommand cva = Assert.IsType<ClearedVisualApproachCommand>(result.Value);
        Assert.Equal(new ClearedVisualApproachCommand(runway, airport, direction, follow, force, null), cva);
    }

    /// <summary>
    /// The typed input path (<see cref="CommandSchemeParser.ParseCompound(string, CommandScheme)"/>, which the client sends
    /// through) gates a verb on its registry overloads before the parser runs: the bare and airport-only forms must pass it.
    /// </summary>
    [Theory]
    [InlineData("CVA")]
    [InlineData("CVA O69")]
    [InlineData("CVAF")]
    [InlineData("CVAF O69")]
    [InlineData("CVA 28R OAK")]
    public void SchemeParser_AcceptsTheBareAndAirportForms(string input)
    {
        CompoundParseResult? typed = CommandSchemeParser.ParseCompound(input, CommandScheme.Default());

        Assert.NotNull(typed);
        Assert.IsType<ClearedVisualApproachCommand>(CommandParser.Parse(typed.CanonicalString).Value);
    }

    [Theory]
    [InlineData("CVA OAK 28R")]
    [InlineData("CVA 28R OAK SFO")]
    public void Parse_RejectsAnAirportBeforeTheRunwayOrASecondAirport(string input) => Assert.False(CommandParser.Parse(input).IsSuccess);

    [Theory]
    [InlineData("CVA")]
    [InlineData("CVA 28R")]
    [InlineData("CVA 28R OAK")]
    [InlineData("CVA OAK")]
    [InlineData("CVA LEFT")]
    [InlineData("CVA OAK FOLLOW AAL1")]
    [InlineData("CVA 28R OAK RIGHT FOLLOW AAL1")]
    [InlineData("CVAF O69")]
    public void Canonical_RoundTrips(string input)
    {
        ParsedCommand parsed = CommandParser.Parse(input).Value!;

        string canonical = CommandDescriber.DescribeCommand(parsed);

        Assert.Equal(input, canonical);
        Assert.Equal(parsed, CommandParser.Parse(canonical).Value);
    }

    /// <summary>
    /// YAAT-4012: in CVA's floor slot (after the runway, an optional airport and an optional LEFT|RIGHT) a bare 2-4 digit
    /// token is the "at or above" floor, the same altitude its A-prefixed form gives.
    /// </summary>
    [Theory]
    [InlineData("CVA 29R 025", null, null)]
    [InlineData("CVA 29R FAT 025", "FAT", null)]
    [InlineData("CVA 29R KFAT 025", "KFAT", null)]
    [InlineData("CVA 29R LEFT 025", null, PatternDirection.Left)]
    public void Parse_BareFloor_IsTheAPrefixedFloor(string input, string? airport, PatternDirection? direction)
    {
        double? prefixedFloorFt = Assert.IsType<ClearedVisualApproachCommand>(CommandParser.Parse("CVA 29R A025").Value).AtOrAboveFt;
        Assert.Equal(2500.0, prefixedFloorFt);

        ParseResult<ParsedCommand> result = CommandParser.Parse(input);

        Assert.True(result.IsSuccess, result.Reason);
        ClearedVisualApproachCommand cva = Assert.IsType<ClearedVisualApproachCommand>(result.Value);
        Assert.Equal(new ClearedVisualApproachCommand("29R", airport, direction, null, false, prefixedFloorFt), cva);
    }

    /// <summary>With no runway first there is no bare floor: a number after an airport is still a runway out of order.</summary>
    [Theory]
    [InlineData("CVA OAK 30")]
    [InlineData("CVA D86 13")]
    public void Parse_BareNumberAfterAnAirport_IsARunwayOutOfOrder(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);

        Assert.False(result.IsSuccess);
        Assert.Contains("CVA takes the runway before the airport", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_UnexpectedArgument_UsageNamesTheFloor()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("CVA 29R OAK SFO");

        Assert.False(result.IsSuccess);
        Assert.Contains("Unexpected CVA argument 'SFO'", result.Reason, StringComparison.Ordinal);
        Assert.Contains("[floor]", result.Reason, StringComparison.Ordinal);
    }

    /// <summary>The token after FOLLOW is the callsign even when it is all digits; a bare floor after the callsign still counts.</summary>
    [Fact]
    public void Parse_BareDigitsAfterFollow_AreTheCallsign()
    {
        ClearedVisualApproachCommand cva = Assert.IsType<ClearedVisualApproachCommand>(CommandParser.Parse("CVA 29R FOLLOW 1234 025").Value);

        Assert.Equal(new ClearedVisualApproachCommand("29R", null, null, "1234", false, 2500.0), cva);
    }

    /// <summary>Outside CVA the floor keeps its A: a bare number after an ELD runway is still the downwind width.</summary>
    [Fact]
    public void Eld_BareNumber_StaysTheWidth()
    {
        EnterLeftDownwindCommand eld = Assert.IsType<EnterLeftDownwindCommand>(CommandParser.Parse("ELD 29R 10").Value);

        Assert.Equal(new EnterLeftDownwindCommand("29R", 10.0, null), eld);
    }

    [Theory]
    [InlineData("CVA", "Cleared visual approach")]
    [InlineData("CVA OAK", "Cleared visual approach to OAK")]
    [InlineData("CVA 28R", "Cleared visual approach runway 28R")]
    [InlineData("CVA OAK FOLLOW AAL1", "Cleared visual approach to OAK, follow AAL1")]
    public void Natural_NamesTheAirportWhenNoRunway(string input, string expected) =>
        Assert.Equal(expected, CommandDescriber.DescribeNatural(CommandParser.Parse(input).Value!));
}
