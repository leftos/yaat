using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// While the ERAM profile draws a GeoMap, the STARS map commands (.scope map, the map search's Enter, the MAPS entry) refuse
/// with a pointer to MR and change no map; the Mixed profile, and the ERAM profile with no GeoMaps, toggle the maps as before.
/// </summary>
public class ScopeEramGeoMapRefusalTests
{
    private const string Refusal = "ERAM shows GeoMaps: use MR";

    // ZOA's GeoMaps loaded or not, STARS maps 2 and 10 on.
    private static ScopeViewModel Open(ScopeProfileKind profile, bool withGeoMaps)
    {
        ScopeViewModel scope = ScopeViewModelEramGeoMapTests.OpenScope(withGeoMaps);
        scope.Main.OpenScope = scope;
        scope.ProfileKind = profile;
        return scope;
    }

    private static bool[] OnStates(ScopeViewModel scope) => [.. scope.MapToggles.Select(t => t.IsOn)];

    private static bool IsMapOn(ScopeViewModel scope, int starsId) => scope.MapToggles.Single(t => t.StarsId == starsId).IsOn;

    [AvaloniaFact]
    public async Task ScopeMap_TypedOnEram_RefusesAsAnError_AndChangesNoMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Eram, withGeoMaps: true);
        bool[] before = OnStates(scope);

        Assert.True(ScopeKeyedEntry.Type(scope, ".scope map 2 off"));
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;

        Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
        Assert.Equal(Refusal, scope.EntryResponse?.Message);
        Assert.Equal(before, OnStates(scope));
    }

    [AvaloniaFact]
    public void ScopeMapClear_OnEram_Refuses_AndChangesNoMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Eram, withGeoMaps: true);
        bool[] before = OnStates(scope);

        scope.Main.RunScopeCommand(scope, ".scope map clear");

        Assert.Equal(Refusal, scope.Main.StatusText);
        Assert.Equal(before, OnStates(scope));
    }

    [AvaloniaFact]
    public void ScopeMap_OnMixed_StillTogglesTheMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Mixed, withGeoMaps: true);

        scope.Main.RunScopeCommand(scope, ".scope map 2 off");

        Assert.Equal(".scope map 2 off", scope.Main.StatusText);
        Assert.False(IsMapOn(scope, 2));
    }

    [AvaloniaFact]
    public void ScopeMap_OnEramWithNoGeoMaps_StillTogglesTheMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Eram, withGeoMaps: false);

        scope.Main.RunScopeCommand(scope, ".scope map 2 off");

        Assert.Equal(".scope map 2 off", scope.Main.StatusText);
        Assert.False(IsMapOn(scope, 2));
    }

    [AvaloniaFact]
    public void MapSearchEnter_OnEram_Refuses_AndChangesNoMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Eram, withGeoMaps: true);
        bool[] before = OnStates(scope);
        scope.MapSearchText = "2";

        scope.SubmitMapSearch();

        Assert.Equal(Refusal, scope.MapSearchError);
        Assert.Equal(before, OnStates(scope));
    }

    [AvaloniaFact]
    public void MapSearchEnter_OnMixed_StillTogglesTheMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Mixed, withGeoMaps: true);
        scope.MapSearchText = "2";

        scope.SubmitMapSearch();

        Assert.Null(scope.MapSearchError);
        Assert.False(IsMapOn(scope, 2));
    }

    // The MAPS entry is a STARS key's (Ctrl+F2), which the ERAM profile does not bind, so it cannot reach a GeoMap's maps.
    [AvaloniaFact]
    public void MapsKey_OnEram_StartsNoMapsEntry_AndChangesNoMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Eram, withGeoMaps: true);
        bool[] before = OnStates(scope);

        Assert.False(scope.RunKeyAction(Key.F2, KeyModifiers.Control));
        Assert.Equal(before, OnStates(scope));
    }

    [AvaloniaFact]
    public async Task MapsEntry_OnMixed_StillTogglesTheMap()
    {
        using ScopeViewModel scope = Open(ScopeProfileKind.Mixed, withGeoMaps: true);

        Assert.True(scope.RunKeyAction(Key.F2, KeyModifiers.Control));
        Assert.True(scope.TypeEntryText("2"));
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;

        Assert.Equal(ScopeViewModel.AcceptMessage, scope.EntryResponse?.Message);
        Assert.False(IsMapOn(scope, 2));
    }
}
