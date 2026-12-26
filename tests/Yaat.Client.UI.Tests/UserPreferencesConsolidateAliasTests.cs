using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests;

/// <summary>
/// Consolidation moved from CON / CON+ to CONS / CONS+ and CON became a Contact alias. A saved, customised Consolidate alias
/// list that still holds the retired verbs loads with them renamed, so the user's consolidation keeps working and CON reaches
/// Contact; every other alias the user chose is kept.
/// </summary>
public class UserPreferencesConsolidateAliasTests
{
    private static void WriteSavedScheme(JsonObject patterns) =>
        File.WriteAllText(UserPreferences.FilePath, new JsonObject { ["commandScheme"] = new JsonObject { ["patterns"] = patterns } }.ToJsonString());

    private static JsonObject Aliases(params string[] aliases) =>
        new() { ["aliases"] = new JsonArray([.. aliases.Select(a => JsonValue.Create(a))]) };

    [Fact]
    public void SavedConsolidateAliases_WithTheRetiredVerbs_LoadAsCons_AndCustomAliasesStay()
    {
        WriteSavedScheme(
            new JsonObject
            {
                ["Consolidate"] = Aliases("CON", "CC"),
                ["ConsolidateFull"] = Aliases("CON+"),
                ["FlyHeading"] = Aliases("FH", "HDG"),
            }
        );

        CommandScheme scheme = new UserPreferences().CommandScheme;

        Assert.Equal(["CONS", "CC"], scheme.Patterns[CanonicalCommandType.Consolidate].Aliases);
        Assert.Equal(["CONS+"], scheme.Patterns[CanonicalCommandType.ConsolidateFull].Aliases);
        Assert.Equal(["FH", "HDG"], scheme.Patterns[CanonicalCommandType.FlyHeading].Aliases);
        Assert.Contains("CON", scheme.Patterns[CanonicalCommandType.Contact].Aliases);
    }

    [Fact]
    public void SavedCustomContactAliases_GainConAndContact_WhenNoOtherCommandClaimsThem()
    {
        WriteSavedScheme(new JsonObject { ["Contact"] = Aliases("CT", "X"), ["Consolidate"] = Aliases("CON") });

        Assert.Equal(["CT", "X", "CON", "CONTACT"], new UserPreferences().CommandScheme.Patterns[CanonicalCommandType.Contact].Aliases);
    }

    [Fact]
    public void SavedScheme_WithNothingRetired_LoadsAsSaved()
    {
        // A user who removed CON from Contact keeps it removed: nothing retired is in the scheme, so nothing migrates.
        WriteSavedScheme(new JsonObject { ["Consolidate"] = Aliases("CONS"), ["Contact"] = Aliases("CT", "CONT", "X") });

        CommandScheme scheme = new UserPreferences().CommandScheme;

        Assert.Equal(["CONS"], scheme.Patterns[CanonicalCommandType.Consolidate].Aliases);
        Assert.Equal(["CT", "CONT", "X"], scheme.Patterns[CanonicalCommandType.Contact].Aliases);
    }

    [Fact]
    public void SavedContactAliases_EqualToTheRetiredDefault_LoadAsTheNewDefault()
    {
        WriteSavedScheme(new JsonObject { ["Contact"] = Aliases("CONT", "CT") });

        Assert.Equal(
            CommandScheme.Default().Patterns[CanonicalCommandType.Contact].Aliases,
            new UserPreferences().CommandScheme.Patterns[CanonicalCommandType.Contact].Aliases
        );
    }

    [Fact]
    public void SavedCustomContactAliases_DoNotTakeAnAliasAnotherCommandClaims()
    {
        WriteSavedScheme(
            new JsonObject
            {
                ["Contact"] = Aliases("CT"),
                ["FlyHeading"] = Aliases("FH", "CON"),
                ["Consolidate"] = Aliases("CON"),
            }
        );

        Assert.Equal(["CT", "CONTACT"], new UserPreferences().CommandScheme.Patterns[CanonicalCommandType.Contact].Aliases);
    }

    [Fact]
    public void SavedConsolidateAliases_WithTheRetiredVerbs_SendConToContact()
    {
        WriteSavedScheme(new JsonObject { ["Consolidate"] = Aliases("CON", "CC") });

        CommandScheme scheme = new UserPreferences().CommandScheme;

        Assert.Equal(CanonicalCommandType.Contact, CommandSchemeParser.Parse("CON OAK_TWR", scheme)?.Type);
        Assert.Equal(CanonicalCommandType.Consolidate, CommandSchemeParser.Parse("CC 1T 1F", scheme)?.Type);
    }
}
