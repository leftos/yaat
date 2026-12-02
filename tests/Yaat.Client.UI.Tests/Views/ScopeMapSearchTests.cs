using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;
using Yaat.Sim.Data;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Scope's video-map search: a popup over one checkbox list of every map, the maps that are on first, then favourites,
/// then STARS id; a search by STARS id or name; Enter on a number toggles that map. The STARS DCB's MAP LIST tile and the
/// classic MAPS tray's SEARCH open it.
/// </summary>
public class ScopeMapSearchTests
{
    private const double AreaLat = 37.62;
    private const double AreaLon = -122.38;

    // The ARTCC the facility loads under, unique to these tests so the favourite set here touches no other test's.
    private const string Artcc = "TESTMAPSEARCHFAV";

    // The catalogue: STARS id, short name, full name. 3 NCT and 590 OAK go on, 592 SFO is the favourite.
    private static readonly (int Id, string ShortName, string Name)[] Catalogue =
    [
        (596, "MVA", "MVA"),
        (2, "SFO B", "SFO Class B"),
        (10, "VFR", "VFR routes"),
        (590, "OAK", "OAK final"),
        (3, "NCT", "NCT boundary"),
        (592, "SFO", "SFO final"),
        (593, "SJC", "SJC final"),
        (594, "RWY", "Oakland runways"),
        (595, "SFO RWYS", "SFO runways"),
    ];

    private static VideoMapData Map(string id) => new() { MapId = id, Lines = [] };

    /// <summary>Loads <see cref="Catalogue"/> under <see cref="Artcc"/>, 592 a favourite for it.</summary>
    private static void LoadCatalogue(MainViewModel main)
    {
        main.Preferences.SetFavoriteVideoMap(FavoriteMapScope.Artcc, Artcc, "m592", true);
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto(
                Artcc,
                "NCT",
                [new StarsAreaDto("A", "Area A", AreaLat, AreaLon, 60, [])],
                [.. Catalogue.Select(m => new VideoMapInfoDto($"m{m.Id}", m.Name, m.ShortName, [], "A", m.Id, false, false))],
                []
            ),
            null,
            null
        );
    }

    /// <summary>A Scope over <see cref="Catalogue"/> with 3 and 590 on.</summary>
    private static ScopeViewModel NewScope(MainViewModel main)
    {
        LoadCatalogue(main);
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.SetMapOn(3, true);
        scope.SetMapOn(590, true);
        return scope;
    }

    private static int[] RowIds(ScopeViewModel scope) => [.. scope.MapSearchRows.Select(r => r.Toggle.StarsId)];

    [AvaloniaFact]
    public void ToggleMapByStarsId_FlipsTheMap_AndRedraws_AndAnswersFalseForAnIdWithNoMap()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.CacheVideoMapForTesting(Map("m593"));
        using ScopeViewModel scope = NewScope(main);
        IReadOnlyList<VideoMapData> before = scope.VideoMaps;

        Assert.True(scope.ToggleMapByStarsId(593));

        Assert.True(scope.MapToggles.Single(t => t.StarsId == 593).IsOn);
        Assert.NotSame(before, scope.VideoMaps);
        Assert.Contains(scope.VideoMaps, m => m.MapId == "m593");

        Assert.True(scope.ToggleMapByStarsId(593));
        Assert.False(scope.MapToggles.Single(t => t.StarsId == 593).IsOn);
        Assert.DoesNotContain(scope.VideoMaps, m => m.MapId == "m593");

        Assert.False(scope.ToggleMapByStarsId(9999));
    }

    [AvaloniaFact]
    public void Open_ListsTheOnMapsFirst_ThenFavourites_ThenByStarsId()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);

        scope.OpenMapSearch();

        Assert.True(scope.IsMapSearchOpen);
        Assert.Equal([3, 590, 592, 2, 10, 593, 594, 595, 596], RowIds(scope));
        Assert.True(scope.MapSearchRows.Single(r => r.Toggle.StarsId == 592).IsFavorite);
        Assert.DoesNotContain(scope.MapSearchRows, r => r.IsFavorite && (r.Toggle.StarsId != 592));
        Assert.Equal("3 NCT", scope.MapSearchRows[0].Label);
        Assert.Equal("9 of 9 maps", scope.MapSearchCount);
    }

    [AvaloniaFact]
    public void Search_MatchesTheIdAndShortName_OnMapsAndFavouritesFirst()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();

        scope.MapSearchText = "59";

        Assert.Equal([590, 592, 593, 594, 595, 596], RowIds(scope));
        Assert.Equal("6 of 9 maps", scope.MapSearchCount);
    }

    [AvaloniaFact]
    public void Search_MatchesTheShortNameOrTheFullName_IgnoringCase()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();

        scope.MapSearchText = "oak";

        Assert.Equal([590, 594], RowIds(scope));
    }

    [AvaloniaFact]
    public void Search_MatchingNone_ListsNothing_AndCountsNoneOfAll()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();

        scope.MapSearchText = "zzz";

        Assert.Empty(scope.MapSearchRows);
        Assert.Equal("0 of 9 maps", scope.MapSearchCount);
    }

    [AvaloniaFact]
    public void Open_WithNoMapOn_ListsFavouritesFirst_AndWithEveryMapOn_ByFavouriteThenId()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.ClearMaps();

        scope.OpenMapSearch();
        Assert.Equal([592, 2, 3, 10, 590, 593, 594, 595, 596], RowIds(scope));

        foreach (ScopeMapToggle toggle in scope.MapToggles)
        {
            toggle.IsOn = true;
        }

        scope.OpenMapSearch();
        Assert.Equal([592, 2, 3, 10, 590, 593, 594, 595, 596], RowIds(scope));
    }

    [AvaloniaFact]
    public void Open_AFavouriteThatIsOn_LeadsTheOnPart()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.SetMapOn(592, true);

        scope.OpenMapSearch();

        Assert.Equal([592, 3, 590, 2, 10, 593, 594, 595, 596], RowIds(scope));
    }

    [AvaloniaFact]
    public void AMapTurnedOnWhileOpen_KeepsItsRow_UntilTheSearchChangesOrThePopupReopens()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();

        scope.RunCommand(".scope map 596 on");

        Assert.True(scope.MapToggles.Single(t => t.StarsId == 596).IsOn);
        Assert.Equal([3, 590, 592, 2, 10, 593, 594, 595, 596], RowIds(scope));

        scope.MapSearchText = "5";
        Assert.Equal([590, 596, 592, 593, 594, 595], RowIds(scope));

        scope.IsMapSearchOpen = false;
        scope.OpenMapSearch();
        Assert.Equal([3, 590, 596, 592, 2, 10, 593, 594, 595], RowIds(scope));
        Assert.Equal("", scope.MapSearchText);
    }

    [AvaloniaFact]
    public void EnterOnANumber_TogglesThatMap_AndClearsTheBox()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();
        scope.MapSearchText = "593";

        scope.SubmitMapSearch();

        Assert.True(scope.MapToggles.Single(t => t.StarsId == 593).IsOn);
        Assert.Equal("", scope.MapSearchText);
        Assert.Null(scope.MapSearchError);
    }

    [AvaloniaFact]
    public void EnterOnANumberWithNoMap_LeavesTheBox_AndSaysNoMap()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();
        scope.MapSearchText = "9999";

        scope.SubmitMapSearch();

        Assert.Equal("9999", scope.MapSearchText);
        Assert.Equal("No map 9999", scope.MapSearchError);

        scope.MapSearchText = "59";
        Assert.Null(scope.MapSearchError);
    }

    [AvaloniaFact]
    public void OpenMapSearch_WithNoCatalogue_StaysClosed()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);

        scope.OpenMapSearch();

        Assert.False(scope.IsMapSearchOpen);
    }

    /// <summary>A Scope host in a window under <paramref name="profile"/>, over <see cref="Catalogue"/> when <paramref name="withMaps"/>.</summary>
    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeHost Host, Window Window)> ShowHostAsync(string profile, bool withMaps)
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
        if (withMaps)
        {
            LoadCatalogue(main);
        }

        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = 1600,
            Height = 800,
            Content = host,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        main.RunScopeCommand($".scope profile {profile}");
        Settle(window);
        return (main, scope, host, window);
    }

    private static void Settle(TopLevel window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static StarsDcbBar Bar(ScopeHost host) => Assert.Single(host.GetVisualDescendants().OfType<StarsDcbBar>());

    private static DcbTile MapListTile(ScopeHost host)
    {
        int index = StarsMainPage.Entries.ToList().FindIndex(e => e.Button == ScopeButtonId.MapSearch);
        return Bar(host).Tiles[index];
    }

    private static Popup MapPopup(ScopeHost host) => host.GetLogicalDescendants().OfType<Popup>().Single(p => p.Child is ScopeMapFlyout);

    private static void Click(TopLevel root, Control control)
    {
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        Settle(root);
    }

    [AvaloniaFact]
    public void StarsMainPage_HasAMapListTile_RightAfterMaps()
    {
        int maps = StarsMainPage.Entries.ToList().FindIndex(e => e.Opens == StarsDcbPage.Maps);
        StarsDcbEntry next = StarsMainPage.Entries[maps + 1];

        Assert.Equal(("MAP\nLIST", DcbTileKind.Normal, (ScopeButtonId?)ScopeButtonId.MapSearch), (next.Label, next.Kind, next.Button));
    }

    [AvaloniaFact]
    public async Task MapListTile_OpensThePopup_UnderTheTile_AndAClickOutsideClosesIt()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: true);
        try
        {
            DcbTile tile = MapListTile(host);
            Assert.Equal(DcbTileKind.Normal, tile.Kind);

            Click(window, tile);

            Popup popup = MapPopup(host);
            Assert.True(popup.IsOpen);
            Assert.True(scope.IsMapSearchOpen);
            Assert.Same(tile, popup.PlacementTarget);
            Assert.Equal(9, scope.MapSearchRows.Count);

            Click(window, host.ScopeView);

            Assert.False(popup.IsOpen);
            Assert.False(scope.IsMapSearchOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MapListTile_WithNoCatalogue_IsDisabled()
    {
        (_, _, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: false);
        try
        {
            Assert.Equal(DcbTileKind.Disabled, MapListTile(host).Kind);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClassicMapsTray_Search_OpensThePopup_AndIsAbsentWithNoCatalogue()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("mixed", withMaps: true);
        var empty = new ScopeViewModel(new MainViewModel(new FakeFilePickerService()), null, null, ScopePrefSetStore.PrimarySlot);
        try
        {
            ScopeButton maps = ScopeToolbarButtons.Find(ScopeButtonId.Maps)!;
            Assert.Equal(["CLR ALL", "SEARCH"], scope.TrayChildren(maps).Take(2).Select(b => b.Label));
            scope.Press(maps);
            Settle(window);

            Button search = host.GetVisualDescendants().OfType<Button>().Single(b => (b.Tag is ScopeButtonId.MapSearch) && b.IsEffectivelyVisible);
            Click(window, search);

            Assert.True(MapPopup(host).IsOpen);
            Assert.Null(scope.OpenMenu);

            Assert.DoesNotContain(empty.TrayChildren(maps), b => b.Id == ScopeButtonId.MapSearch);
        }
        finally
        {
            empty.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClickingARowsCheckbox_TurnsItsMapOn_AndTheRowStaysInPlace_UntilReopen()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: true);
        try
        {
            Click(window, MapListTile(host));
            Popup popup = MapPopup(host);
            CheckBox box = popup
                .Child!.GetVisualDescendants()
                .OfType<CheckBox>()
                .Single(c => c.DataContext is ScopeMapSearchRow { Toggle.StarsId: 595 });
            int before = Array.IndexOf(RowIds(scope), 595);

            Click(TopLevel.GetTopLevel(box)!, box);

            Assert.True(scope.MapToggles.Single(t => t.StarsId == 595).IsOn);
            Assert.Equal(".scope map 595 on", main.StatusText);
            Assert.True(box.IsChecked);
            Assert.Equal(before, Array.IndexOf(RowIds(scope), 595));
            Assert.True(popup.IsOpen);

            scope.IsMapSearchOpen = false;
            scope.OpenMapSearch();
            Assert.Equal([595, 592, 2], RowIds(scope).Take(3));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheCatalogueEmptyingWhileOpen_ClosesThePopup()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using ScopeViewModel scope = NewScope(main);
        scope.OpenMapSearch();

        main.ScopeMaps.Clear();

        Assert.Empty(scope.MapToggles);
        Assert.False(scope.IsMapSearchOpen);
    }

    [AvaloniaFact]
    public async Task AHostSwitchingViewModel_ClosesTheOldOnesPopup_SoItCannotReopenByItself()
    {
        (MainViewModel main, ScopeViewModel first, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: true);
        using var second = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        try
        {
            first.OpenMapSearch();
            Settle(window);
            Assert.True(MapPopup(host).IsOpen);

            host.DataContext = second;
            Settle(window);

            Assert.False(first.IsMapSearchOpen);
            Assert.False(second.IsMapSearchOpen);
            Assert.False(MapPopup(host).IsOpen);

            host.DataContext = first;
            Settle(window);
            Assert.False(MapPopup(host).IsOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Esc_AfterClickingACheckbox_ClosesThePopup()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: true);
        try
        {
            Click(window, MapListTile(host));
            Popup popup = MapPopup(host);
            CheckBox box = popup
                .Child!.GetVisualDescendants()
                .OfType<CheckBox>()
                .Single(c => c.DataContext is ScopeMapSearchRow { Toggle.StarsId: 593 });
            TopLevel root = TopLevel.GetTopLevel(box)!;
            Click(root, box);
            Assert.True(popup.IsOpen);

            root.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Settle(window);

            Assert.False(popup.IsOpen);
            Assert.False(scope.IsMapSearchOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Esc_ReachingTheScopeWhileThePopupIsOpen_ClosesThePopup_AndLeavesTheEntry()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowHostAsync("stars", withMaps: true);
        try
        {
            scope.EntryText = "ABC";
            scope.OpenMapSearch();
            Settle(window);
            Assert.True(MapPopup(host).IsOpen);

            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.False(scope.IsMapSearchOpen);
            Assert.False(MapPopup(host).IsOpen);
            Assert.Equal("ABC", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }
}
