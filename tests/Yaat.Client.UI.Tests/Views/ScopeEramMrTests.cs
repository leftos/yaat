using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// MR, CRC's GeoMap request, typed on the Scope: answered on the Scope with CRC's strings and nothing sent; a bare MR lists the
/// GeoMaps, MR with one GeoMap name (any case) switches to it, on the ERAM and Mixed profiles alike.
/// </summary>
public class ScopeEramMrTests
{
    private readonly List<ScopeEramEntryDto> _sent = [];

    private ScopeViewModel Open(bool withGeoMaps, ScopeProfileKind profile)
    {
        ScopeViewModel scope = ScopeViewModelEramGeoMapTests.OpenScope(withGeoMaps);
        scope.ProfileKind = profile;
        scope.EramEntrySender = dto =>
        {
            _sent.Add(dto);
            return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        };
        return scope;
    }

    private static async Task<ScopeEntryResponse> RunAsync(ScopeViewModel scope, string entry)
    {
        Assert.True(ScopeKeyedEntry.Type(scope, entry));
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;
        return Assert.IsType<ScopeEntryResponse>(scope.EntryResponse);
    }

    private void AssertAnswer(ScopeEntryResponse response, ScopeResponseKind kind, string message, params string[] detail)
    {
        Assert.Equal(kind, response.Kind);
        Assert.Equal(message, response.Message);
        Assert.Equal(detail, response.Detail);
        Assert.Empty(_sent);
    }

    [AvaloniaFact]
    public async Task BareMr_WithNoGeoMaps_AnswersNoMapsDefined()
    {
        using ScopeViewModel scope = Open(withGeoMaps: false, ScopeProfileKind.Eram);

        AssertAnswer(await RunAsync(scope, "MR"), ScopeResponseKind.Error, "NO MAPS DEFINED");
    }

    [AvaloniaFact]
    public async Task BareMr_WithGeoMaps_ListsTheirNames()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);

        string names = string.Join(" ", ScopeViewModelEramGeoMapTests.GeoMaps.Select(g => g.Name));
        AssertAnswer(await RunAsync(scope, "MR"), ScopeResponseKind.Text, "AVAILABLE GEOMAPS: " + names);
        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
    }

    [AvaloniaFact]
    public async Task MrWithAGeoMapName_SwitchesToIt_AndAnswersMapRequest()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);

        AssertAnswer(await RunAsync(scope, "MR ZOALOW"), ScopeResponseKind.Accept, "ACCEPT", "MAP REQUEST", "ZOALOW");
        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
    }

    [AvaloniaFact]
    public async Task MrWithAnUnknownName_AnswersMapUnavailable_AndKeepsTheGeoMap()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);

        AssertAnswer(await RunAsync(scope, "MR NOPE"), ScopeResponseKind.Error, "MAP UNAVAILABLE");
        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
    }

    [AvaloniaFact]
    public async Task MrWithAName_AndNoGeoMaps_AnswersMapUnavailable()
    {
        using ScopeViewModel scope = Open(withGeoMaps: false, ScopeProfileKind.Eram);

        AssertAnswer(await RunAsync(scope, "MR ZOALOW"), ScopeResponseKind.Error, "MAP UNAVAILABLE");
        Assert.Null(scope.CurrentEramGeoMap);
    }

    [AvaloniaFact]
    public async Task MrWithTwoParameters_AnswersMessageTooLong_AndKeepsTheGeoMap()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);

        AssertAnswer(await RunAsync(scope, "MR ZOALOW ZOAHI"), ScopeResponseKind.Error, "MESSAGE TOO LONG");
        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
    }

    [AvaloniaFact]
    public async Task MrInLowerCase_SwitchesToTheGeoMap()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);

        await RunAsync(scope, "mr zoalow");

        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Empty(_sent);
    }

    [AvaloniaFact]
    public async Task MrOnTheMixedProfile_SwitchesTheGeoMap()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Mixed);

        AssertAnswer(await RunAsync(scope, "MR ZOALOW"), ScopeResponseKind.Accept, "ACCEPT", "MAP REQUEST", "ZOALOW");
        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
    }

    [AvaloniaFact]
    public async Task MrToTheCurrentGeoMap_ClearsTheFilters()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);
        scope.ToggleEramFilter(1);
        scope.ToggleEramFilter(5);

        await RunAsync(scope, "MR ZOAHI");

        Assert.Equal("ZOAHI", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(0UL, scope.EramActiveFilters);
    }

    [AvaloniaFact]
    public async Task MrToAnotherGeoMap_ClearsTheFilters()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);
        scope.ToggleEramFilter(1);
        scope.ToggleEramFilter(5);

        await RunAsync(scope, "MR ZOALOW");

        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(0UL, scope.EramActiveFilters);
    }

    [AvaloniaFact]
    public async Task Mr_LeavesTheBcgBrightness()
    {
        using ScopeViewModel scope = Open(withGeoMaps: true, ScopeProfileKind.Eram);
        scope.SetEramBcgBrightness(7, 60);
        IReadOnlyList<int> before = scope.EramBcgBrightness;

        await RunAsync(scope, "MR ZOALOW");

        Assert.Equal("ZOALOW", scope.CurrentEramGeoMap?.Name);
        Assert.Equal(before, scope.EramBcgBrightness);
        Assert.Equal(60, scope.EramBcgBrightnessOf(7));
    }
}
