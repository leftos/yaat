using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A flown-route alias in a command's argument: parsed under its own name where the caller accepts one, with the command's text
/// kept for the pick that follows, and refused everywhere else.
/// </summary>
public class FlownAliasParseTests
{
    public FlownAliasParseTests() => TestVnasData.EnsureInitialized();

    private static readonly FixResolutionContext Keeping = FixResolutionContext.ForKeptText(null);

    [Theory]
    [InlineData("DCT &NAV2")]
    [InlineData("DCT &NAV")]
    [InlineData("DCTF &NAV2")]
    [InlineData("DCTF &NAV2/050")]
    [InlineData("ADCT &NAV2")]
    [InlineData("ADCTF &NAV2")]
    [InlineData("TLDCT &NAV2")]
    [InlineData("TRDCT &NAV2")]
    [InlineData("CFIX &NAV2 050")]
    [InlineData("HFIXL &NAV2")]
    [InlineData("HFIXR &NAV2")]
    [InlineData("HFIX &NAV2")]
    [InlineData("HOLDP &NAV2 090 R")]
    [InlineData("DVIA SPD 230 &NAV2")]
    [InlineData("DVXM 250 &NAV2")]
    [InlineData("DEPART &NAV2 270")]
    [InlineData("WARP &NAV2")]
    [InlineData("CAPP DCT &NAV2 I28R")]
    [InlineData("CAPP AT &NAV2 I28R")]
    [InlineData("JRADO &NAV2090")]
    [InlineData("JRADI &NAV2090")]
    [InlineData("SAY next &nav1")]
    public void AnOptedInParse_KeepsTheCommandsText(string text)
    {
        ParseResult<ParsedCommand> kept = CommandParser.Parse(text, null, Keeping);

        Assert.True(kept.IsSuccess, kept.Reason);
        Assert.Equal(text, kept.Value!.AliasText);
    }

    [Theory]
    [InlineData("DCT &NAV2")]
    [InlineData("CFIX &NAV2 050")]
    [InlineData("HFIX &NAV2")]
    [InlineData("CAPP AT &NAV2 I28R")]
    [InlineData("JRADO &NAV2090")]
    public void AnOrdinaryParse_FindsNoSuchFix(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);

        Assert.False(parsed.IsSuccess);
        Assert.Contains("not found", parsed.Reason);
    }

    [Theory]
    [InlineData("CFIX &NAV 050")]
    [InlineData("HFIX &NAV")]
    [InlineData("HOLDP &NAV 090 R")]
    [InlineData("DVIA SPD 230 &NAV")]
    [InlineData("DVXM 250 &NAV")]
    [InlineData("DEPART &NAV 270")]
    [InlineData("WARP &NAV")]
    [InlineData("CAPP DCT &NAV I28R")]
    [InlineData("CAPP AT &NAV I28R")]
    public void OneFixVerbs_RefuseTheWholeRoute(string text) =>
        Assert.Contains("fix '&NAV' not found", CommandParser.Parse(text, null, Keeping).Reason);

    [Fact]
    public void ACommandWithNoAlias_KeepsNoText() => Assert.Null(CommandParser.Parse("DCT SUNOL", null, Keeping).Value!.AliasText);

    [Fact]
    public void AConcatenatedLine_SplitsAfterTheAlias()
    {
        CompoundCommand compound = CommandParser.ParseCompound("DCT &NAV2 SPD 210", null, null, Keeping).Value!;

        Assert.Equal(["DCT &NAV2", null], Assert.Single(compound.Blocks).Commands.Select(c => c.AliasText));
    }

    [Theory]
    [InlineData("AT &NAV2 SPD 180")]
    [InlineData("CM 090; AT &NAV2 SPD 180")]
    public void AtCondition_RefusesAnAlias(string text) =>
        Assert.Equal("AT takes a fix, not &NAV2", CommandParser.ParseCompound(text, null, null, Keeping).Reason);

    [Theory]
    [InlineData("CTO DCT &NAV2")]
    [InlineData("CTO, DCT &NAV2")]
    [InlineData("DCT &NAV2, CTO")]
    [InlineData("CTOPP DCT &NAV2")]
    [InlineData("CTOPP, DCT &NAV2")]
    [InlineData("WAIT 60 CTO DCT &NAV2")]
    [InlineData("AT 5000 CTO, DCT &NAV2")]
    public void Takeoff_RefusesTheAlias(string text) =>
        Assert.Contains(
            "a takeoff clearance cannot take &NAV2: no route is flown before takeoff, so name the fix or use &rte",
            CommandParser.ParseCompound(text, null, null, Keeping).Reason
        );

    [Fact]
    public void AnUnpickedCrossing_ConditionsNothingBehindIt()
    {
        CompoundCommand compound = CommandParser.ParseCompound("CFIX &NAV2 050, WAITD 5; SPD 180", null, null, Keeping).Value!;

        Assert.Null(compound.Blocks[1].Condition);
        Assert.Equal(
            "CFIX &NAV2 050; SPD 180",
            CommandSchemeParser.ParseCompound("CFIX &NAV2 050; SPD 180", CommandScheme.Default(), out _, Keeping)?.CanonicalString
        );
    }

    [Fact]
    public void ScenarioValidator_RefusesTheAlias()
    {
        var scenario = new Scenario
        {
            Id = "test",
            Name = "Test",
            Aircraft =
            [
                new ScenarioAircraft
                {
                    AircraftId = "SWA100",
                    AircraftType = "B738",
                    StartingConditions = new StartingConditions { Type = "Coordinates" },
                    PresetCommands = [new PresetCommand { Command = "WAIT 60 DCT &nav2" }],
                },
            ],
        };

        Assert.Contains("&NAV2", Assert.Single(ScenarioValidator.Validate(scenario).Failures).Reason);
    }
}
