using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The STARS DCB Main page in the Scope host under the STARS profile: each live tile acts through today's Scope feature, a
/// latched spinner steps it live and Esc puts it back, and a tile with no feature yet is disabled.
/// </summary>
public class StarsDcbBarTests
{
    private const double HomeLat = 37.62;
    private const double HomeLon = -122.38;

    // One minute of latitude is one nautical mile.
    private const double DegPerNm = 1.0 / 60.0;

    /// <summary>A STARS-profile Scope host in a window, over a map source centred on the Bay Area with maps of <paramref name="starsIds"/>.</summary>
    private static Task<(MainViewModel Main, ScopeViewModel Scope, ScopeHost Host, Window Window)> ShowStarsHostAsync(params int[] starsIds) =>
        ShowStarsHostAsync([.. starsIds.Select(id => (int?)id)], starsIds);

    /// <summary>A STARS-profile Scope host as above, with the facility map group <paramref name="group"/> (none when null).</summary>
    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeHost Host, Window Window)> ShowStarsHostAsync(
        List<int?>? group,
        params int[] starsIds
    )
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        LoadMaps(main, group, starsIds);
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = 1200,
            Height = 800,
            Content = host,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        main.RunScopeCommand(".scope profile stars");
        Settle(window);
        return (main, scope, host, window);
    }

    /// <summary>
    /// Loads a map source centred on the Bay Area with maps of <paramref name="starsIds"/>, its map group those maps in that order.
    /// </summary>
    private static void LoadMaps(MainViewModel main, params int[] starsIds) => LoadMaps(main, [.. starsIds.Select(id => (int?)id)], starsIds);

    /// <summary>
    /// Loads a map source centred on the Bay Area with maps of <paramref name="starsIds"/> and the map group <paramref name="group"/>.
    /// </summary>
    private static void LoadMaps(MainViewModel main, List<int?>? group, params int[] starsIds) =>
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto(
                "ZOA",
                "NCT",
                [new StarsAreaDto("A", "Area A", HomeLat, HomeLon, 60, [])],
                [.. starsIds.Select(id => new VideoMapInfoDto($"m{id}", $"Map {id}", $"MAP{id}", [], "A", id, false, false))],
                (group is null) ? [] : [new MapGroupDto(group, [])]
            ),
            null,
            null
        );

    /// <summary>Lays out and renders the window, as hit testing reads the rendered scene.</summary>
    private static void Settle(Window window)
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

    /// <summary>The tile of the Main page entry that acts through <paramref name="id"/>.</summary>
    private static DcbTile TileOf(ScopeHost host, ScopeButtonId id) => Bar(host).Tiles[IndexOf(e => e.Button == id)];

    /// <summary>The tile of map slot <paramref name="slot"/>.</summary>
    private static DcbTile MapTile(ScopeHost host, int slot) => Bar(host).Tiles[IndexOf(e => e.MapSlot == slot)];

    private static int IndexOf(Func<StarsDcbEntry, bool> match) => StarsMainPage.Entries.ToList().FindIndex(e => match(e));

    private static Point Centre(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Press(Window window, Control control)
    {
        Point point = Centre(window, control);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    private static void Wheel(Window window, Control control, int notches)
    {
        window.MouseWheel(Centre(window, control), new Vector(0, notches));
        Settle(window);
    }

    // A press on an empty corner of the canvas: it takes the focus and hits no track.
    private static void FocusCanvas(Window window, ScopeView view)
    {
        Point? inWindow = view.Canvas.TranslatePoint(new Point(5, view.Canvas.Bounds.Height - 5), window);
        Assert.NotNull(inWindow);
        window.MouseDown(inWindow.Value, MouseButton.Left);
        window.MouseUp(inWindow.Value, MouseButton.Left);
        Settle(window);
    }

    [AvaloniaFact]
    public async Task TheStarsProfile_ShowsTheStarsDcb()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Bar(host);
            Assert.Empty(host.GetVisualDescendants().OfType<ScopeToolbar>());
            Assert.Equal(StarsMainPage.Entries.Count, bar.Tiles.Count);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Hiding_WhileRangeIsLatched_CancelsTheLatch()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;
            Press(window, range);
            Wheel(window, range, 1);
            Assert.True(scope.IsBarSpinnerLatched);

            main.RunScopeCommand(".scope bar hide");
            Settle(window);

            Assert.False(range.IsLatched);
            Assert.False(scope.IsBarSpinnerLatched);
            Assert.Equal(before, scope.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Hiding_WhileASubmenuIsOpen_ReturnsTheBarToMain()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(2, 10);
        try
        {
            Press(window, Bar(host).Tiles[IndexOf(e => e.Opens == StarsDcbPage.Maps)]);
            Assert.Equal(StarsDcbPage.Maps, Bar(host).Page);
            Assert.True(scope.IsBarSubmenuOpen);

            main.RunScopeCommand(".scope bar hide");
            Settle(window);

            Assert.Equal(StarsDcbPage.Main, Bar(host).Page);
            Assert.Equal(StarsMainPage.Entries.Count, Bar(host).Tiles.Count);
            Assert.False(scope.IsBarSubmenuOpen);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task HidingOnTheAuxPage_ThenShowing_ShowsTheAuxPage()
    {
        (MainViewModel main, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            Press(window, Labelled(host, "SHIFT"));
            Assert.Equal(StarsDcbPage.Aux, Bar(host).Page);

            main.RunScopeCommand(".scope bar hide");
            Settle(window);
            main.RunScopeCommand(".scope bar show");
            Settle(window);

            Assert.Equal(StarsDcbPage.Aux, Bar(host).Page);
            Assert.Equal(StarsSubmenus.Aux.Count, Bar(host).Tiles.Count);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task HidingOnTheYaatToolsPage_ThenShowing_ShowsMain_WithTheTrayClosed()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            Press(window, Bar(host).Tiles[IndexOf(e => e.Opens == StarsDcbPage.Yaat)]);
            Press(window, Bar(host).Tiles[Bar(host).Entries.ToList().FindIndex(e => e.Opens == StarsDcbPage.YaatTools)]);
            Assert.Equal(StarsDcbPage.YaatTools, Bar(host).Page);
            Assert.Equal(ScopeButtonId.Tools, scope.OpenMenu);

            main.RunScopeCommand(".scope bar hide");
            Settle(window);
            main.RunScopeCommand(".scope bar show");
            Settle(window);

            Assert.Equal(StarsDcbPage.Main, Bar(host).Page);
            Assert.Null(scope.OpenMenu);
            Assert.False(scope.IsBarSubmenuOpen);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>The tile of the shown page whose label's first line is <paramref name="firstLine"/>.</summary>
    private static DcbTile Labelled(ScopeHost host, string firstLine)
    {
        StarsDcbBar bar = Bar(host);
        int index = bar.Entries.ToList().FindIndex(e => e.Label.Split('\n')[0] == firstLine);
        Assert.True(index >= 0);
        return bar.Tiles[index];
    }

    [AvaloniaFact]
    public async Task Range_WheelWhileLatched_StepsTheRangeLive_AndEscPutsItBack()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;

            Press(window, range);
            Assert.True(range.IsLatched);
            Wheel(window, range, 1);

            Assert.Equal(before - 1, scope.RangeNm);
            Assert.Equal($"RANGE\n{ScopeToolbarButtons.RangeLabel(before - 1)}", range.Label);

            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.False(range.IsLatched);
            Assert.Equal(before, scope.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Range_EscWhileLatched_WithTheMeasuringToolArmed_CancelsTheSpinnerAndKeepsTheTool()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            FocusCanvas(window, host.ScopeView);
            scope.ArmMeasure();
            Assert.True(main.Measure.IsMeasuring);
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;

            Press(window, range);
            Wheel(window, range, 1);
            Assert.Equal(before - 1, scope.RangeNm);
            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.False(range.IsLatched);
            Assert.Equal(before, scope.RangeNm);
            Assert.True(main.Measure.IsMeasuring);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Rr_WheelStepsAlongTheRingSizeGrid()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile rr = TileOf(host, ScopeButtonId.RrSize);
            Assert.Equal(5, scope.RangeRingSizeNm);

            Press(window, rr);
            Wheel(window, rr, 1);
            Assert.Equal(10, scope.RangeRingSizeNm);
            Wheel(window, rr, 1);
            Assert.Equal(15, scope.RangeRingSizeNm);
            Assert.Equal("RR\n15", rr.Label);
            Wheel(window, rr, -1);
            Wheel(window, rr, -1);
            Wheel(window, rr, -1);
            Assert.Equal(2, scope.RangeRingSizeNm);
            Press(window, rr);

            Assert.False(rr.IsLatched);
            Assert.Equal(2, scope.RangeRingSizeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task OffCntr_DrawsPushedWhileOffCentre_AndAClickRecentres()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile offCntr = TileOf(host, ScopeButtonId.DisplayOffCntr);
            Assert.False(offCntr.IsPushed);

            scope.CenterLat = HomeLat + (0.6 * DegPerNm);
            Settle(window);
            Assert.True(scope.IsOffCenter);
            Assert.True(offCntr.IsPushed);

            Press(window, offCntr);

            Assert.False(scope.IsOffCenter);
            Assert.Equal((HomeLat, HomeLon), (scope.CenterLat, scope.CenterLon));
            Assert.False(offCntr.IsPushed);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MapOne_TogglesTheFirstMap()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(2, 10);
        try
        {
            DcbTile map1 = MapTile(host, 0);
            Assert.Equal("2\nMAP2", map1.Label);
            Assert.False(scope.MapToggles[0].IsOn);

            Press(window, map1);

            Assert.True(scope.MapToggles[0].IsOn);
            Assert.False(scope.MapToggles[1].IsOn);
            Assert.True(map1.IsPushed);

            Press(window, MapTile(host, 0));

            Assert.False(scope.MapToggles[0].IsOn);
            Assert.False(MapTile(host, 0).IsPushed);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // OAK_TWR's STARS map group, with an empty slot and 9999, a map the catalogue lacks; and the catalogue, which holds 2 and 10 too.
    private static readonly List<int?> OakGroup = [590, 3, null, 592, 593, 595, 596, 9999];
    private static readonly int[] OakMaps = [2, 3, 10, 590, 592, 593, 595, 596];

    // The Main page's map slots that hold a map of OakGroup: all but slot 2.
    private static readonly int[] OakFilledSlots = [0, 1, 3, 4, 5];

    /// <summary>Opens the MAPS submenu from the Main page and returns its map tiles, slot 0 first.</summary>
    private static DcbTile[] OpenMapsPage(Window window, ScopeHost host)
    {
        Press(window, Bar(host).Tiles[IndexOf(e => e.Opens == StarsDcbPage.Maps)]);
        StarsDcbBar bar = Bar(host);
        Assert.Equal(StarsDcbPage.Maps, bar.Page);
        return [.. bar.Entries.Select((e, i) => (e, i)).Where(p => p.e.MapSlot >= 0).OrderBy(p => p.e.MapSlot).Select(p => bar.Tiles[p.i])];
    }

    [AvaloniaFact]
    public async Task MainPage_MapTiles_ShowGroupSlotsZeroToFive_InCrcsColumns()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(OakGroup, OakMaps);
        try
        {
            Assert.Equal(
                ["590\nMAP590", "3\nMAP3", "", "592\nMAP592", "593\nMAP593", "595\nMAP595"],
                Enumerable.Range(0, StarsMainPage.MapSlots).Select(slot => MapTile(host, slot).Label)
            );
            Assert.Equal(DcbTileKind.Disabled, MapTile(host, 2).Kind);
            Assert.All(OakFilledSlots, slot => Assert.Equal(DcbTileKind.Toggle, MapTile(host, slot).Kind));

            // CRC's flow stacks group slots 0 and 1 in one column, 2 and 3 in the next, 4 and 5 in the third.
            for (int column = 0; column < 3; column++)
            {
                (Point top, Point bottom) = (Centre(window, MapTile(host, 2 * column)), Centre(window, MapTile(host, (2 * column) + 1)));
                Assert.Equal(top.X, bottom.X);
                Assert.True(top.Y < bottom.Y);
            }

            Assert.True(Centre(window, MapTile(host, 0)).X < Centre(window, MapTile(host, 2)).X);
            Assert.True(Centre(window, MapTile(host, 2)).X < Centre(window, MapTile(host, 4)).X);

            Press(window, MapTile(host, 3));

            Assert.Equal([592], scope.MapToggles.Where(t => t.IsOn).Select(t => t.StarsId));
            Assert.True(MapTile(host, 3).IsPushed);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task WithNoMapGroup_TheMainPagesMapTiles_AreBlankAndDisabled()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync(null, 2, 10);
        try
        {
            for (int slot = 0; slot < StarsMainPage.MapSlots; slot++)
            {
                DcbTile tile = MapTile(host, slot);
                Assert.Equal((DcbTileKind.Disabled, ""), (tile.Kind, tile.Label));
            }
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MapsPage_TileZero_IsGroupSlotSix_AndTogglesItsMap()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(OakGroup, OakMaps);
        try
        {
            DcbTile[] slots = OpenMapsPage(window, host);

            Assert.Equal(StarsSubmenus.MapSlots, slots.Length);
            Assert.Equal(("596\nMAP596", DcbTileKind.Toggle), (slots[0].Label, slots[0].Kind));
            Assert.All(slots.Skip(1), t => Assert.Equal((DcbTileKind.Disabled, ""), (t.Kind, t.Label)));

            Press(window, slots[0]);

            Assert.Equal([596], scope.MapToggles.Where(t => t.IsOn).Select(t => t.StarsId));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MapsPage_WithAGroupOfFour_IsAllBlank()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync([590, 3, 592, 593], OakMaps);
        try
        {
            DcbTile[] slots = OpenMapsPage(window, host);

            Assert.Equal(StarsSubmenus.MapSlots, slots.Length);
            Assert.All(slots, t => Assert.Equal((DcbTileKind.Disabled, ""), (t.Kind, t.Label)));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task WithTwoMaps_SlotsThreeToSix_AreDisabledAndEmpty()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync(2, 10);
        try
        {
            Assert.Equal(DcbTileKind.Toggle, MapTile(host, 1).Kind);
            for (int slot = 2; slot < StarsMainPage.MapSlots; slot++)
            {
                DcbTile tile = MapTile(host, slot);
                Assert.Equal(DcbTileKind.Disabled, tile.Kind);
                Assert.Equal("", tile.Label);
            }
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ADisabledTile_ClickChangesNothing()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(2);
        try
        {
            DcbTile placeCntr = Bar(host).Tiles[IndexOf(e => e.Label == "PLACE\nCNTR")];
            Assert.Equal(DcbTileKind.Disabled, placeCntr.Kind);
            string status = main.StatusText;
            (double, double, double) view = (scope.RangeNm, scope.CenterLat, scope.CenterLon);

            Press(window, placeCntr);

            Assert.False(placeCntr.IsPushed);
            Assert.Equal(status, main.StatusText);
            Assert.Equal(view, (scope.RangeNm, scope.CenterLat, scope.CenterLon));
            Assert.False(scope.MapToggles[0].IsOn);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Esc with the canvas focused and the measuring tool armed reaches the Scope's own Esc chain, which disarms it.</summary>
    private static void AssertEscReachesTheScope(MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window)
    {
        FocusCanvas(window, host.ScopeView);
        scope.ArmMeasure();
        Assert.True(main.Measure.IsMeasuring);
        window.DispatchKey(Key.Escape);
        Settle(window);
        Assert.False(main.Measure.IsMeasuring);
    }

    [AvaloniaFact]
    public async Task Range_BarReplacedWhileLatched_CancelsOnTheScope()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;
            Press(window, range);
            Wheel(window, range, 1);
            Assert.True(scope.IsBarSpinnerLatched);

            main.RunScopeCommand(".scope profile mixed");
            Settle(window);

            Assert.Empty(host.GetVisualDescendants().OfType<StarsDcbBar>());
            Assert.False(scope.IsBarSpinnerLatched);
            Assert.Equal(before, scope.RangeNm);
            AssertEscReachesTheScope(main, scope, host, window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Range_Accept_ClearsTheLatch_SoEscReachesTheScope()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            Press(window, range);
            Assert.True(scope.IsBarSpinnerLatched);
            Press(window, range);

            Assert.False(range.IsLatched);
            Assert.False(scope.IsBarSpinnerLatched);
            AssertEscReachesTheScope(main, scope, host, window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Range_EscWithNoWheel_RunsNoCommand()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            Press(window, range);
            main.StatusText = "untouched";

            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.False(range.IsLatched);
            Assert.False(scope.IsBarSpinnerLatched);
            Assert.Equal("untouched", main.StatusText);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Range_MapSlotCountChangingWhileLatched_CancelsTheLatch()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync(2);
        try
        {
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            Press(window, range);
            Wheel(window, range, 1);
            Assert.True(scope.IsBarSpinnerLatched);

            LoadMaps(main, 2, 10);
            Settle(window);

            Assert.Equal(2, scope.MapToggles.Count);
            Assert.False(range.IsLatched);
            Assert.False(scope.IsBarSpinnerLatched);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Range_DataContextSwappedWhileLatched_RestoresOnTheFirstScope()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        var second = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        try
        {
            StarsDcbBar bar = Bar(host);
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;
            double secondBefore = second.RangeNm;
            Press(window, range);
            Wheel(window, range, 1);
            Assert.Equal(before - 1, scope.RangeNm);

            bar.DataContext = second;
            Settle(window);

            Assert.False(range.IsLatched);
            Assert.Equal(before, scope.RangeNm);
            Assert.Equal(secondBefore, second.RangeNm);
            Assert.False(scope.IsBarSpinnerLatched);
            Assert.False(second.IsBarSpinnerLatched);
        }
        finally
        {
            window.Close();
            second.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task YaatTile_SitsAtTheBarsRightEdge_WhenWide_AndFollowsTheFlow_WhenNarrow()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            int yaat = IndexOf(e => e.Opens == StarsDcbPage.Yaat);
            Rect flowed = DcbLayout.Flow([.. StarsMainPage.Entries.Select(e => e.Shape)])[yaat];
            window.Width = 2400;
            Settle(window);
            StarsDcbBar bar = Bar(host);
            DcbTile tile = bar.Tiles[yaat];

            Assert.Equal(2400, bar.Bounds.Width);
            Assert.Equal(bar.Bounds.Width, tile.TranslatePoint(new Point(tile.Bounds.Width, 0), bar)!.Value.X);

            window.Width = 400;
            Settle(window);

            Assert.Equal(flowed.X, tile.TranslatePoint(new Point(0, 0), bar)!.Value.X);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HideDcbTile_SitsLeftOfTheYaatTile_AtTheRightEdge_WhenWide_AndBothFollowTheFlow_WhenNarrow()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            int hide = IndexOf(e => e.Button == ScopeButtonId.BarHide);
            int yaat = IndexOf(e => e.Opens == StarsDcbPage.Yaat);
            IReadOnlyList<Rect> flow = DcbLayout.Flow([.. StarsMainPage.Entries.Select(e => e.Shape)]);
            window.Width = 2400;
            Settle(window);
            StarsDcbBar bar = Bar(host);
            DcbTile hideTile = bar.Tiles[hide];
            DcbTile yaatTile = bar.Tiles[yaat];

            Assert.Equal(2400, bar.Bounds.Width);
            Assert.Equal(
                yaatTile.TranslatePoint(new Point(0, 0), bar)!.Value.X,
                hideTile.TranslatePoint(new Point(hideTile.Bounds.Width, 0), bar)!.Value.X
            );
            Assert.Equal(bar.Bounds.Width, yaatTile.TranslatePoint(new Point(yaatTile.Bounds.Width, 0), bar)!.Value.X);

            window.Width = 400;
            Settle(window);

            Assert.Equal(flow[hide].X, hideTile.TranslatePoint(new Point(0, 0), bar)!.Value.X);
            Assert.Equal(flow[yaat].X, yaatTile.TranslatePoint(new Point(0, 0), bar)!.Value.X);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A STARS host 400 px wide, its bar narrower than the Main page's tiles; returns the bar.</summary>
    private static StarsDcbBar Narrow(ScopeHost host, Window window)
    {
        window.Width = 400;
        Settle(window);
        StarsDcbBar bar = Bar(host);
        Assert.True(DcbLayout.Flow([.. StarsMainPage.Entries.Select(e => e.Shape)]).Max(r => r.Right) > bar.Bounds.Width);
        return bar;
    }

    private static double LeftIn(StarsDcbBar bar, DcbTile tile) => tile.TranslatePoint(new Point(0, 0), bar)!.Value.X;

    private static void WheelOverBar(Window window, StarsDcbBar bar, int notches)
    {
        window.MouseWheel(bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value, new Vector(0, notches));
        Settle(window);
    }

    [AvaloniaFact]
    public async Task NarrowBar_WheelDownMovesTheTilesLeft25PerNotch_ClampsAtBothEnds_AndNeverZoomsTheScope()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile first = bar.Tiles[0];
            DcbTile last = bar.Tiles[^1];
            double range = scope.RangeNm;
            Assert.Equal(0, LeftIn(bar, first));

            WheelOverBar(window, bar, -1);
            Assert.Equal(-25, LeftIn(bar, first));
            WheelOverBar(window, bar, -2);
            Assert.Equal(-75, LeftIn(bar, first));
            WheelOverBar(window, bar, 10);
            Assert.Equal(0, LeftIn(bar, first));
            WheelOverBar(window, bar, -1000);
            Assert.Equal(bar.Bounds.Width, LeftIn(bar, last) + last.Bounds.Width);

            Assert.Equal(range, scope.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_TheYaatTile_IsReachable_AfterScrollingToTheEnd()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile yaat = bar.Tiles[IndexOf(e => e.Opens == StarsDcbPage.Yaat)];
            Assert.True(LeftIn(bar, yaat) + yaat.Bounds.Width > bar.Bounds.Width);

            WheelOverBar(window, bar, -1000);

            Assert.True(LeftIn(bar, yaat) >= 0);
            Assert.True(LeftIn(bar, yaat) + yaat.Bounds.Width <= bar.Bounds.Width);
            Press(window, yaat);
            Assert.Equal(StarsDcbPage.Yaat, bar.Page);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_HorizontalSwipe_ScrollsTheTiles()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile first = bar.Tiles[0];
            double range = scope.RangeNm;

            SwipeOverBar(window, bar, -1);
            Assert.Equal(-25, LeftIn(bar, first));
            SwipeOverBar(window, bar, -2);
            Assert.Equal(-75, LeftIn(bar, first));
            SwipeOverBar(window, bar, 10);
            Assert.Equal(0, LeftIn(bar, first));

            Assert.Equal(range, scope.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void SwipeOverBar(Window window, StarsDcbBar bar, int notches)
    {
        window.MouseWheel(bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value, new Vector(notches, 0));
        Settle(window);
    }

    [AvaloniaFact]
    public async Task TileFocused_PageDown_IsNotHandledByTheBar()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile tile = bar.Tiles.First(t => t.Focusable);
            Assert.True(tile.Focus());
            bool? handled = null;
            window.AddHandler(InputElement.KeyDownEvent, (_, e) => handled = e.Handled, RoutingStrategies.Bubble, handledEventsToo: true);

            window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.False(handled);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_WheelWhileASpinnerIsLatched_StepsTheSpinner_AndDoesNotScroll()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;
            double left = LeftIn(bar, range);
            Press(window, range);
            Assert.True(range.IsLatched);

            // Unlatched, a wheel down would scroll the tiles left (the bar is at its start, so a wheel up would scroll nothing).
            WheelOverBar(window, bar, -1);

            Assert.Equal(before + 1, scope.RangeNm);
            Assert.Equal(left, LeftIn(bar, range));
            window.DispatchKey(Key.Escape);
            Settle(window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_WheelOverAnUnlatchedSpinner_ScrollsTheTiles_AndLeavesItsValue()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            double before = scope.RangeNm;
            Assert.Equal(0, LeftIn(bar, range));

            Wheel(window, range, -1);

            Assert.False(range.IsLatched);
            Assert.Equal(-25, LeftIn(bar, range));
            Assert.Equal(before, scope.RangeNm);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_PressingAHalfClippedTileThatIsNoSpinner_LeavesTheTilesWhereTheyAre()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile? clipped = null;
            for (int notch = 0; (notch < 60) && (clipped is null); notch++)
            {
                WheelOverBar(window, bar, -1);
                clipped = bar
                    .Tiles.Where((t, i) => (t.Kind is DcbTileKind.Normal or DcbTileKind.Toggle) && (bar.Entries[i].Opens is null))
                    .FirstOrDefault(t => (LeftIn(bar, t) < 0) && (LeftIn(bar, t) + t.Bounds.Width > 4));
            }

            Assert.NotNull(clipped);
            double left = LeftIn(bar, clipped);

            // A left click on the part of the tile still in view, halfway between the bar's left edge and the tile's right edge.
            Point inView = clipped.TranslatePoint(new Point((clipped.Bounds.Width - left) / 2, clipped.Bounds.Height / 2), window)!.Value;
            window.MouseMove(inView);
            window.MouseDown(inView, MouseButton.Left);
            window.MouseUp(inView, MouseButton.Left);
            Settle(window);

            Assert.Equal(left, LeftIn(bar, clipped));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task NarrowBar_LatchingAHalfClippedSpinner_ScrollsItFullyIntoView()
    {
        (_, _, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            StarsDcbBar bar = Narrow(host, window);
            DcbTile range = TileOf(host, ScopeButtonId.Range);
            Assert.True(range.Bounds.Width > 25);
            WheelOverBar(window, bar, -1);
            Assert.Equal(-25, LeftIn(bar, range));

            // A press on the part of the tile still in view, halfway between the bar's left edge and the tile's right edge.
            Point inView = range.TranslatePoint(new Point((range.Bounds.Width + 25) / 2, range.Bounds.Height / 2), window)!.Value;
            window.MouseMove(inView);
            window.MouseDown(inView, MouseButton.Left);
            window.MouseUp(inView, MouseButton.Left);
            Settle(window);

            Assert.True(range.IsLatched);
            Assert.Equal(0, LeftIn(bar, range));
            window.DispatchKey(Key.Escape);
            Settle(window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void SetTiles_ThrowsWhenTheRightGroupIsNotTheTailOfTheTiles_InOrder()
    {
        var bar = new DcbBar();
        DcbTile[] tiles = [.. Enumerable.Range(0, 3).Select(_ => new DcbTile(DcbTileShape.Full, DcbTileKind.Normal, ""))];

        Assert.Throws<ArgumentException>(() => bar.SetTiles(tiles, [tiles[0]]));
        Assert.Throws<ArgumentException>(() => bar.SetTiles(tiles, [tiles[2], tiles[1]]));
        Assert.Throws<ArgumentException>(() => bar.SetTiles(tiles, [new DcbTile(DcbTileShape.Full, DcbTileKind.Normal, "")]));
        bar.SetTiles(tiles, [tiles[1], tiles[2]]);
        bar.SetTiles(tiles, []);
    }

    [AvaloniaFact]
    public async Task PressingHideDcb_HidesTheBar_AndTheHostShowsTheShowDcbTile()
    {
        (_, ScopeViewModel scope, ScopeHost host, Window window) = await ShowStarsHostAsync();
        try
        {
            Press(window, TileOf(host, ScopeButtonId.BarHide));

            Assert.True(scope.IsBarHidden);
            DcbTile show = Assert.IsType<DcbTile>(host.FindControl<ContentControl>("ShowSlot")!.Content);
            Assert.Equal("SHOW\nDCB", show.Label);
            Assert.True(show.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
