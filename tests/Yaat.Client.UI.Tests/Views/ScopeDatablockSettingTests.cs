using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The room's datablock setting beside its profile: <c>.scope datablock default|euroscope</c> picks the datablock every track
/// draws, while the profile keeps the scope's bar, its target symbols and the dialect typed entries read in.
/// </summary>
public sealed class ScopeDatablockSettingTests : IDisposable
{
    public void Dispose()
    {
        // A pick by hand is saved for the room's type: these rooms have none, so their pick is the no-type one.
        var preferences = new UserPreferences();
        preferences.ClearScopeDatablockOverride(null);
        preferences.ClearScopeProfileOverride(null);
    }

    [AvaloniaFact]
    public async Task DatablockEuroScope_OnStars_DrawsTheEuroScopeBlock_AndKeepsTheStarsProfileAndBar()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope profile stars");

            main.RunScopeCommand(".scope datablock euroscope");

            Assert.Equal("Radar datablock EUROSCOPE", main.StatusText);
            Assert.Equal(ScopeDatablockKind.EuroScope, main.ScopeDatablock);
            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TemplateId);
            Assert.Equal(ScopeProfileKind.Stars, scope.ProfileKind);
            Assert.Equal(ScopeBarKind.Stars, scope.BarKind);
            Assert.Equal(ScopeTemplates.StarsId, scope.SymbolTemplateId);

            main.RunScopeCommand(".scope datablock default");

            Assert.Equal("Radar datablock DEFAULT", main.StatusText);
            Assert.Equal(ScopeTemplates.StarsId, scope.TemplateId);
        }
    }

    [AvaloniaFact]
    public async Task DatablockCommand_WithoutAValue_AnswersItsUsage_AndAnUnknownValueIsNamed()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope datablock");
            Assert.Equal("Usage: .scope datablock <default|euroscope>", main.StatusText);

            main.RunScopeCommand(".scope datablock vrc");
            Assert.Equal("Unknown Radar datablock 'vrc'", main.StatusText);
            Assert.Equal(ScopeDatablockKind.Default, main.ScopeDatablock);
        }
    }

    [AvaloniaFact]
    public async Task OnStarsWithTheEuroScopeDatablock_AStarJEntry_StillReadsAsAStarsEntry()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope profile stars");
            main.RunScopeCommand(".scope datablock euroscope");

            Assert.True(scope.TypeEntryText("*J5"));

            Assert.Equal(ScopeEntryKind.Stars, scope.EntryReading.Kind);
        }
    }

    [AvaloniaFact]
    public async Task OnEramWithTheEuroScopeDatablock_TheBlockIsEuroScopes_AndTheSymbolAndBarStayEram()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope profile eram");

            main.RunScopeCommand(".scope datablock euroscope");

            AircraftModel ac = AddAircraft(main, "UAL2", 25000);
            ac.Owner = "OAK_36_CTR";
            ac.OwnerSectorCode = "C36";
            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TrackTemplateId(ac));
            Assert.Equal(ScopeTemplates.EramId, scope.SymbolTemplateId);
            Assert.Equal(ScopeBarKind.Eram, scope.BarKind);
        }
    }

    [AvaloniaFact]
    public async Task OnMixedWithTheEuroScopeDatablock_EveryOwnersTrackDrawsTheEuroScopeBlock()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope profile mixed");
            AircraftModel starsOwned = AddAircraft(main, "AAL1", 5000);
            starsOwned.OwnerSectorCode = "1A";
            AircraftModel eramOwned = AddAircraft(main, "UAL2", 25000);
            eramOwned.Owner = "OAK_36_CTR";
            eramOwned.OwnerSectorCode = "C36";
            Assert.Equal(ScopeTemplates.StarsId, scope.TrackTemplateId(starsOwned));
            Assert.Equal(ScopeTemplates.EramId, scope.TrackTemplateId(eramOwned));

            main.RunScopeCommand(".scope datablock euroscope");

            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TrackTemplateId(starsOwned));
            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TrackTemplateId(eramOwned));
            Assert.Equal(ScopeTemplates.MixedId, scope.SymbolTemplateId);
            Assert.Equal(ScopeBarKind.Classic, scope.BarKind);
        }
    }

    [AvaloniaFact]
    public async Task ProfileEuroScope_AnswersThatItIsRetired_AndChangesNothing()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope profile eram");

            main.RunScopeCommand(".scope profile euroscope");

            Assert.Equal("retired: use .scope datablock euroscope", main.StatusText);
            Assert.Equal(ScopeProfileKind.Eram, main.ScopeProfile);
            Assert.Equal(ScopeDatablockKind.Default, main.ScopeDatablock);
            Assert.Equal(ScopeTemplates.EramId, scope.TemplateId);
        }
    }

    [AvaloniaFact]
    public async Task ScopeUsage_ListsThreeProfiles_AndTheDatablockCommand()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            main.RunScopeCommand(".scope");

            Assert.Contains(
                " | .scope profile <stars|eram|mixed> | .scope datablock <default|euroscope> | ",
                main.StatusText,
                StringComparison.Ordinal
            );

            main.RunScopeCommand(".scope profile");

            Assert.Equal("Usage: .scope profile <stars|eram|mixed>", main.StatusText);
        }
    }
}
