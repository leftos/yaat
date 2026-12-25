using System.Text.Json;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests;

/// <summary>
/// The shareable command-verb file (<c>*.yaat-verbs.json</c>) that Settings → Commands imports and exports.
/// It carries the full scheme, so a round trip must reproduce every command's alias list exactly, and a file
/// from another build must import the commands it shares instead of failing whole.
/// </summary>
public class CommandSchemeFileTests
{
    [Fact]
    public void Serialize_ThenDeserialize_RoundTripsEveryCommand()
    {
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.FlyHeading].Aliases = ["HDG", "TURN"];

        CommandSchemeImport import = CommandSchemeFile.Deserialize(CommandSchemeFile.Serialize(scheme));

        Assert.Empty(import.UnknownCommands);
        Assert.Equal(scheme.Patterns.Count, import.Verbs.Count);
        foreach ((CanonicalCommandType type, CommandPattern? pattern) in scheme.Patterns)
        {
            Assert.Equal(pattern.Aliases, import.Verbs[type]);
        }
    }

    [Fact]
    public void Deserialize_UnknownCommand_ReportedAndSkipped()
    {
        const string json = """{ "verbs": { "FlyHeading": ["HDG"], "NotACommandAtAll": ["XX"] } }""";

        CommandSchemeImport import = CommandSchemeFile.Deserialize(json);

        Assert.Equal(["HDG"], import.Verbs[CanonicalCommandType.FlyHeading]);
        Assert.Single(import.Verbs);
        Assert.Equal(["NotACommandAtAll"], import.UnknownCommands);
    }

    [Fact]
    public void Deserialize_EmptyAliasList_Skipped()
    {
        // A blank-only list would leave the command with no verb at all, which makes it unreachable —
        // so the entry is dropped and the user keeps whatever verb they already had.
        const string json = """{ "verbs": { "FlyHeading": [], "ClimbMaintain": ["  ", ""], "Speed": [" SPD ", ""] } }""";

        CommandSchemeImport import = CommandSchemeFile.Deserialize(json);

        Assert.Empty(import.UnknownCommands);
        Assert.False(import.Verbs.ContainsKey(CanonicalCommandType.FlyHeading));
        Assert.False(import.Verbs.ContainsKey(CanonicalCommandType.ClimbMaintain));
        Assert.Equal(["SPD"], import.Verbs[CanonicalCommandType.Speed]);
    }

    [Fact]
    public void Deserialize_OldFullSchemeExport_MovesConsolidationToCons_AndConToContact()
    {
        // A full-scheme export from a build before CONS: Consolidate was CON, Consolidate (Full) CON+, Contact CT / CONT.
        var old = CommandScheme.Default();
        old.Patterns[CanonicalCommandType.Consolidate].Aliases = ["CON"];
        old.Patterns[CanonicalCommandType.ConsolidateFull].Aliases = ["CON+"];
        old.Patterns[CanonicalCommandType.Contact].Aliases = ["CT", "CONT"];

        CommandSchemeImport import = CommandSchemeFile.Deserialize(CommandSchemeFile.Serialize(old));

        Assert.Equal(["CONS"], import.Verbs[CanonicalCommandType.Consolidate]);
        Assert.Equal(["CONS+"], import.Verbs[CanonicalCommandType.ConsolidateFull]);
        Assert.Equal(CommandScheme.Default().Patterns[CanonicalCommandType.Contact].Aliases, import.Verbs[CanonicalCommandType.Contact]);
        var imported = new CommandScheme { Patterns = import.Verbs.ToDictionary(kvp => kvp.Key, kvp => new CommandPattern { Aliases = kvp.Value }) };
        Assert.Equal(CanonicalCommandType.Contact, CommandSchemeParser.Parse("CON OAK_TWR", imported)?.Type);
        Assert.Equal(CanonicalCommandType.Consolidate, CommandSchemeParser.Parse("CONS 1T 1F", imported)?.Type);
    }

    [Theory]
    [InlineData("""{ "verbs": { "Contact": ["ct", "CONT"] } }""", "Contact", "CT,CONT,CON,CONTACT")]
    [InlineData("""{ "verbs": { "Contact": ["CT", "CONT", "X"], "Consolidate": ["CON"] } }""", "Contact", "CT,CONT,X,CON,CONTACT")]
    [InlineData("""{ "verbs": { "Contact": ["CT"], "FlyHeading": ["FH", "CON"], "Consolidate": ["CON"] } }""", "Contact", "CT,CONTACT")]
    [InlineData("""{ "verbs": { "Contact": ["CT"], "Consolidate": ["CON"] } }""", "Contact", "CT,CON,CONTACT")]
    [InlineData("""{ "verbs": { "Consolidate": ["CONS"] } }""", "Consolidate", "CONS")]
    [InlineData("""{ "verbs": { "Consolidate": ["CON", "CC"] } }""", "Consolidate", "CONS,CC")]
    [InlineData("""{ "verbs": { "ConsolidateFull": ["CON+"] } }""", "ConsolidateFull", "CONS+")]
    public void Deserialize_RetiredAliases_AreMigrated(string json, string command, string expected)
    {
        CommandSchemeImport import = CommandSchemeFile.Deserialize(json);

        Assert.Equal(expected.Split(','), import.Verbs[Enum.Parse<CanonicalCommandType>(command)]);
    }

    [Fact]
    public void Deserialize_MalformedJson_Throws() => Assert.Throws<JsonException>(() => CommandSchemeFile.Deserialize("{ \"verbs\": "));

    [Fact]
    public void Deserialize_MissingVerbsObject_Throws() => Assert.Throws<JsonException>(() => CommandSchemeFile.Deserialize("""{ "macros": [] }"""));
}
