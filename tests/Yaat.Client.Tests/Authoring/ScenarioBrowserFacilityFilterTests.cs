using Xunit;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The browser's per-tab facility filter: each tab's options are "All" then its rows' facilities sorted ignoring case,
/// each tab filters only its own rows, the full lists and their readers never change, a hidden selection is dropped,
/// and an ARTCC switch or a refresh treats the chosen facility as the rulings say.
/// </summary>
public sealed class ScenarioBrowserFacilityFilterTests
{
    private const string All = ScenarioBrowserViewModel.AllFacilities;

    [Fact]
    public async Task Facilities_AreAllThenEachPresentFacility_SortedIgnoringCase_PerTab()
    {
        using var fixture = new ScenarioEditorFixture();
        Seed(fixture);

        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();

        Assert.Equal([All, "OAK", "SFO", "Unknown"], browser.LocalFacilities);
        Assert.Equal([All, "OAK", "ZNY"], browser.ServerFacilities);
        Assert.Equal(All, browser.SelectedLocalFacility);
        Assert.Equal(All, browser.SelectedServerFacility);
    }

    [Fact]
    public async Task PickingALocalFacility_ShowsOnlyItsRows_AndLeavesTheServerTabAndFullListsAlone()
    {
        using var fixture = new ScenarioEditorFixture();
        Seed(fixture);
        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();

        browser.SelectedLocalFacility = "OAK";

        Assert.Equal(["C1-OAK A", "C1-OAK B"], browser.VisibleLocalRows.Select(r => r.Name));
        Assert.Equal(4, browser.LocalRows.Count);
        Assert.Equal(2, browser.ServerRows.Count);
        Assert.Equal(browser.ServerRows.Select(r => r.Id), browser.VisibleServerRows.Select(r => r.Id));

        browser.SelectedServerFacility = "ZNY";

        Assert.Equal(["S3-ZNY D"], browser.VisibleServerRows.Select(r => r.Name));
        Assert.Equal(["C1-OAK A", "C1-OAK B"], browser.VisibleLocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task PickingAFacility_DeselectsAHiddenSelectedRow_AndKeepsAVisibleOne()
    {
        using var fixture = new ScenarioEditorFixture();
        Seed(fixture);
        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();

        ScenarioBrowserRowViewModel oak = browser.LocalRows.Single(r => r.Name == "C1-OAK A");
        browser.SelectedLocalRow = oak;
        browser.SelectedLocalFacility = "OAK";

        Assert.Same(oak, browser.SelectedLocalRow);

        browser.SelectedLocalFacility = "SFO";

        Assert.Null(browser.SelectedLocalRow);
    }

    [Fact]
    public async Task ArtccSwitch_ResetsBothFiltersToAll()
    {
        using var fixture = new ScenarioEditorFixture();
        fixture.Artccs = [ScenarioEditorFixture.Zoa, ScenarioEditorFixture.Zny];
        Seed(fixture);
        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();
        browser.SelectedLocalFacility = "OAK";
        browser.SelectedServerFacility = "ZNY";

        browser.SelectedArtcc = ScenarioEditorFixture.Zny;
        await fixture.Ui.Run(browser.ArtccSwitch);
        await fixture.Ui.Run(browser.ResyncTask);

        Assert.Equal(ScenarioEditorFixture.Zny, browser.SelectedArtcc);
        Assert.Equal(All, browser.SelectedLocalFacility);
        Assert.Equal(All, browser.SelectedServerFacility);
        Assert.Equal([All], browser.LocalFacilities);
    }

    [Fact]
    public async Task Refresh_KeepsAFacilityStillPresent()
    {
        using var fixture = new ScenarioEditorFixture();
        Seed(fixture);
        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();
        browser.SelectedLocalFacility = "OAK";

        await fixture.Ui.Run(browser.RefreshCommand.ExecuteAsync(null));

        Assert.Equal("OAK", browser.SelectedLocalFacility);
        Assert.Equal(["C1-OAK A", "C1-OAK B"], browser.VisibleLocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task Refresh_ReturnsToAllWhenTheFacilitysLastRowIsGone()
    {
        using var fixture = new ScenarioEditorFixture();
        fixture.AddCopy("L1", "C1-OAK Solo");
        fixture.AddCopy("L2", "S2-SFO C");
        (ScenarioBrowserViewModel browser, _) = await fixture.OpenEditor();
        browser.SelectedLocalFacility = "OAK";

        Assert.True(fixture.Store.DeleteWorkingCopy(ScenarioEditorFixture.Zoa, "L1"));
        await fixture.Ui.Run(browser.RefreshCommand.ExecuteAsync(null));

        Assert.Equal(All, browser.SelectedLocalFacility);
        Assert.Equal([All, "SFO"], browser.LocalFacilities);
        Assert.Equal(["S2-SFO C"], browser.VisibleLocalRows.Select(r => r.Name));
    }

    // Two OAK copies, one SFO copy and one unprefixed copy for the Local tab; the Server tab its own mix.
    private static void Seed(ScenarioEditorFixture fixture)
    {
        fixture.AddCopy("L1", "C1-OAK A");
        fixture.AddCopy("L2", "C1-OAK B");
        fixture.AddCopy("L3", "S2-SFO C");
        fixture.AddCopy("L4", "ZOA Misc");
        Mirror(fixture, "S1", "S3-ZNY D");
        Mirror(fixture, "S2", "C1-OAK E");
    }

    private static void Mirror(ScenarioEditorFixture fixture, string id, string name) =>
        fixture.Store.ApplyServerBody(ScenarioEditorFixture.Zoa, id, ScenarioEditorFixture.ScenarioJson(id, name));
}
