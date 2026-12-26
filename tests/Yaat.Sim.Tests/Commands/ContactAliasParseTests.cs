using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// CON and CONTACT are aliases of Contact beside CT and CONT, and consolidation moved to CONS / CONS+. A two-word CON is
/// therefore a contact whose target is the whole argument, which the contact handler refuses as an unknown position.
/// </summary>
public class ContactAliasParseTests
{
    [Theory]
    [InlineData("CON OAK_TWR", "OAK_TWR")]
    [InlineData("CONTACT OAK_TWR", "OAK_TWR")]
    [InlineData("CONTACT 4U", "4U")]
    [InlineData("CT OAK_TWR", "OAK_TWR")]
    [InlineData("CONT 4U", "4U")]
    [InlineData("CON 1T 1F", "1T 1F")]
    public void ContactAlias_WithATarget_ParsesAsContact(string text, string target) => AssertParses(text, new ContactCommand(target));

    [Theory]
    [InlineData("CON")]
    [InlineData("CONTACT")]
    public void ContactAlias_Bare_ParsesAsContactWithNoTarget(string text) => AssertParses(text, new ContactCommand(null));

    [Theory]
    [InlineData("CONS 1T 1F", false)]
    [InlineData("CONS+ 1T 1F", true)]
    public void ConsVerb_ParsesAsConsolidation(string text, bool full) => AssertParses(text, new ConsolidateCommand("1T", "1F", full));

    private static void AssertParses(string text, ParsedCommand expected)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);

        Assert.True(parsed.IsSuccess, $"'{text}' failed to parse: {parsed.Reason}");
        Assert.Equal(expected, parsed.Value);
    }
}
