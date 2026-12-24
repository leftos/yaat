using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// STBY with optional reason text: STBY and STANDBY take the rest of the line as the reason verbatim, ROGER and RGR stay
/// bare as before, and the canonical form carries the reason so the recorded and echoed command re-parses to the same text.
/// </summary>
public sealed class StandbyReasonParseTests
{
    private static readonly CommandScheme Scheme = CommandScheme.Default();

    public StandbyReasonParseTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("STBY")]
    [InlineData("STANDBY")]
    [InlineData("ROGER")]
    [InlineData("RGR")]
    public void SchemeParseCompound_AcknowledgeAliasBare_Succeeds(string text)
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound(text, Scheme, out ParseFailure? failure);

        Assert.NotNull(result);
        Assert.Null(failure);
        Assert.Equal("STBY", result.CanonicalString);
    }

    [Fact]
    public void SchemeParseCompound_StbyWithReason_SucceedsWithArgument()
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound("STBY traffic pushing off S5", Scheme, out ParseFailure? failure);

        Assert.NotNull(result);
        Assert.Null(failure);
        Assert.Equal("STBY TRAFFIC PUSHING OFF S5", result.CanonicalString);
        ParsedInput? parsed = CommandSchemeParser.Parse("STBY traffic pushing off S5", Scheme);
        Assert.NotNull(parsed);
        Assert.Equal(CanonicalCommandType.AcknowledgePilotContact, parsed.Type);
        Assert.Equal("TRAFFIC PUSHING OFF S5", parsed.Argument);
    }

    [Theory]
    [InlineData("ROGER traffic")]
    [InlineData("RGR FH 270")]
    public void SchemeParseCompound_RogerWithArgument_FailsDoesNotAcceptArguments(string text)
    {
        CompoundParseResult? result = CommandSchemeParser.ParseCompound(text, Scheme, out ParseFailure? failure);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal("does not accept arguments", failure!.Reason);
    }

    [Fact]
    public void Registry_StbyEntry_IsOptionalArg_WithBareAndReasonForms()
    {
        CommandDefinition definition = Assert.IsType<CommandDefinition>(CommandRegistry.Get(CanonicalCommandType.AcknowledgePilotContact));

        Assert.Equal(ArgMode.Optional, definition.ArgMode);
        Assert.Equal("STBY | STBY [<reason>]", CommandRegistry.RenderSignature(CanonicalCommandType.AcknowledgePilotContact));
    }

    [Theory]
    [InlineData("STBY company B738 pushing off S5", "company B738 pushing off S5")]
    [InlineData("STBY DAL A321 taxiing into the alley behind you", "DAL A321 taxiing into the alley behind you")]
    [InlineData("STBY C172 pushing off S5", "C172 pushing off S5")]
    [InlineData("STBY traffic pushing off S5 and S6", "traffic pushing off S5 and S6")]
    [InlineData("STBY traffic pushing in your area", "traffic pushing in your area")]
    [InlineData("STBY multiple aircraft pushing in your area", "multiple aircraft pushing in your area")]
    [InlineData("STBY traffic taxiing into the alley behind you", "traffic taxiing into the alley behind you")]
    [InlineData("STBY wait then go", "wait then go")]
    public void ParseCompound_StbyWithReason_KeepsTheReasonText(string text, string reason)
    {
        AcknowledgePilotContactCommand command = SingleAcknowledge(text);

        Assert.Equal(reason, command.Reason);
        Assert.Equal(text, CommandDescriber.DescribeCommand(command));
    }

    [Fact]
    public void ParseCompound_StbyWithComma_KeepsTheWholeRestAsReason()
    {
        AcknowledgePilotContactCommand command = SingleAcknowledge("STBY company B738, pushing off S5");

        Assert.Equal("company B738, pushing off S5", command.Reason);
        Assert.Equal("STBY company B738, pushing off S5", CommandDescriber.DescribeCommand(command));
    }

    [Fact]
    public void ParseCompound_StandbyWithReason_KeepsTheReasonText()
    {
        AcknowledgePilotContactCommand command = SingleAcknowledge("STANDBY traffic pushing off S5");

        Assert.Equal("traffic pushing off S5", command.Reason);
    }

    [Theory]
    [InlineData("RGR FH 270")]
    [InlineData("ROGER traffic")]
    public void ParseCompound_RogerWithArgument_StaysUnsupportedAsAtBase(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);

        Assert.True(parsed.IsSuccess, parsed.Reason);
        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        UnsupportedCommand unsupported = Assert.IsType<UnsupportedCommand>(Assert.Single(block.Commands));
        Assert.Equal(text, unsupported.RawText);
    }

    [Fact]
    public void ParseCompound_StbyAlone_HasNoReason()
    {
        AcknowledgePilotContactCommand command = SingleAcknowledge("STBY");

        Assert.Null(command.Reason);
        Assert.Equal("STBY", CommandDescriber.DescribeCommand(command));
    }

    [Fact]
    public void ParseCompound_StbyFollowedByComma_IsNotAFreeTextReason()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("STBY, FH 270 THEN CM 50");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.Equal(2, parsed.Value!.Blocks.Count);
        ParsedBlock first = parsed.Value.Blocks[0];
        Assert.Equal(2, first.Commands.Count);
        AcknowledgePilotContactCommand stby = Assert.IsType<AcknowledgePilotContactCommand>(first.Commands[0]);
        Assert.Null(stby.Reason);
        FlyHeadingCommand heading = Assert.IsType<FlyHeadingCommand>(first.Commands[1]);
        Assert.Equal(270.0, heading.MagneticHeading.Degrees);
        ParsedBlock second = parsed.Value.Blocks[1];
        ClimbMaintainCommand climb = Assert.IsType<ClimbMaintainCommand>(Assert.Single(second.Commands));
        Assert.Equal(5000, climb.Altitude);
    }

    [Fact]
    public void ParseCompound_StbyFollowedByCommaWithAnd_MatchesBaseCommands()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("STBY, FH 270 AND CM 50");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        Assert.Equal(3, block.Commands.Count);
        AcknowledgePilotContactCommand stby = Assert.IsType<AcknowledgePilotContactCommand>(block.Commands[0]);
        Assert.Null(stby.Reason);
        FlyHeadingCommand heading = Assert.IsType<FlyHeadingCommand>(block.Commands[1]);
        Assert.Equal(270.0, heading.MagneticHeading.Degrees);
        ClimbMaintainCommand climb = Assert.IsType<ClimbMaintainCommand>(block.Commands[2]);
        Assert.Equal(5000, climb.Altitude);
    }

    [Fact]
    public void ParseCompound_StbyAfterAChain_SplitsIntoTwoCommands()
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("FH 270, STBY traffic pushing off S5 and S6");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        Assert.Equal(2, block.Commands.Count);
        FlyHeadingCommand heading = Assert.IsType<FlyHeadingCommand>(block.Commands[0]);
        Assert.Equal(270.0, heading.MagneticHeading.Degrees);
        AcknowledgePilotContactCommand standby = Assert.IsType<AcknowledgePilotContactCommand>(block.Commands[1]);
        Assert.Equal("traffic pushing off S5 and S6", standby.Reason);
    }

    [Theory]
    [InlineData("STBY company B738 pushing off S5")]
    [InlineData("STBY traffic pushing off S5 and S6")]
    [InlineData("STBY wait then go")]
    [InlineData("STBY")]
    public void Canonical_Stby_RoundTripsThroughParseCompound(string text)
    {
        AcknowledgePilotContactCommand command = SingleAcknowledge(text);
        string canonical = CommandDescriber.DescribeCommand(command);

        Assert.Equal(text, canonical);
        Assert.Equal(command, SingleAcknowledge(canonical));
    }

    private static AcknowledgePilotContactCommand SingleAcknowledge(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        ParsedBlock block = Assert.Single(parsed.Value!.Blocks);
        return Assert.IsType<AcknowledgePilotContactCommand>(Assert.Single(block.Commands));
    }
}
