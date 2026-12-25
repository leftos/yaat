using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;
using Yaat.Client.Views.Scope.Toolbar.Eram;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The ERAM bar under the ERAM Scope profile: CRC's Master Toolbar in a bar row of its own height, its menus expanding as
/// CRC's do, and each live button acting through the classic bar's own path.
/// </summary>
public sealed class EramBarTests : IDisposable
{
    /// <summary>A host wide enough for every menu to open right of its button.</summary>
    private const double WideWidth = 2400;

    /// <summary>A host narrower than the Master Toolbar, which then scrolls sideways.</summary>
    private const double NarrowBarWidth = 400;

    private static readonly ActivePositionDto Sector44 = new(
        Callsign: "OAK_44_CTR",
        Name: "Sector 44",
        RadioName: null,
        Frequency: "135.100",
        FacilityId: "ZOA",
        FacilityName: "Oakland Center",
        PositionType: "Artcc",
        HandoffCode: "C44",
        EramSectorId: "44"
    );

    private readonly string _root = ScopeStoreFixture.NewStoreRoot();

    public void Dispose() => ScopeStoreFixture.DeleteStoreRoot(_root);

    [AvaloniaFact]
    public async Task Geomap_PressingAFilter_KeepsItsButton_AndTogglesTheMap()
    {
        await using Opened scope = await OpenAsync(31, 2, 10);
        scope.Click(EramButtonType.GeomapMenu);
        EramToolbarButton[] before = [.. scope.Toolbar.MenuButtons];
        EramToolbarButton first = scope.Toolbar.Find(EramButtonType.Filter1)!;

        scope.Click(first);

        Assert.True(scope.Scope.MapToggles[0].IsOn);
        Assert.Same(first, scope.Toolbar.Find(EramButtonType.Filter1));
        Assert.Equal(before, scope.Toolbar.MenuButtons);
        Assert.True(first.IsOn);
    }

    [AvaloniaFact]
    public async Task Geomap_WithAStarsMapGroup_ListsTheCatalogueInStarsIdOrder()
    {
        int[] catalogue = [590, .. Enumerable.Range(1, 44)];
        MainViewModel main = await ScopeTestFixture.MainAsync();
        LoadMaps(main, [590, 3, null, 10], catalogue);
        await using Opened scope = Show(main, prefStore: null);

        scope.Click(EramButtonType.GeomapMenu);

        string[] ascending = [.. catalogue.Order().Select(id => id.ToString(CultureInfo.InvariantCulture))];
        Assert.Equal("1", scope.Toolbar.Find(EramButtonType.Filter1)!.Line1);
        string?[] filters = [.. FilterTypes().Select(type => scope.Toolbar.Find(type)?.Line1).TakeWhile(line => line is not null)];
        Assert.True(filters.Length > 1);
        Assert.Equal(ascending.Take(filters.Length), filters);
    }

    [AvaloniaFact]
    public async Task Geomap_ANewMapList_RebuildsTheOpenMenuWithItsFilters()
    {
        await using Opened scope = await OpenAsync(2, 10);
        scope.Click(EramButtonType.GeomapMenu);
        Assert.Equal(["2", "10"], scope.Toolbar.MenuButtons.Select(b => b.Line1));

        LoadMaps(scope.Main, 5, 6, 7);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["5", "6", "7"], scope.Toolbar.MenuButtons.Select(b => b.Line1));
        Assert.Equal(["5", "6", "7"], scope.Toolbar.MenuButtons.Select(b => b.Key));
    }

    [AvaloniaFact]
    public async Task Prefset_ActivatingAnotherSet_KeepsTheButtons_AndMovesTheLitOne()
    {
        await using Opened scope = await OpenOnSector44Async(ScopeStoreFixture.Store(_root));
        scope.Main.RunScopeCommand(".scope pref saveas A");
        scope.Main.RunScopeCommand(".scope pref saveas B");
        scope.Click(EramButtonType.PrefsetMenu);
        EramToolbarButton[] before = [.. scope.Toolbar.MenuButtons];
        EramToolbarButton a = before.Single(b => b.Key == "A");
        EramToolbarButton b = before.Single(b => b.Key == "B");
        Assert.True(b.IsOn);
        Assert.False(a.IsOn);

        scope.Click(a);

        Assert.Equal("A", scope.Scope.ActivePrefSet);
        Assert.Equal(before, scope.Toolbar.MenuButtons);
        Assert.True(a.IsOn);
        Assert.False(b.IsOn);
    }

    [AvaloniaFact]
    public async Task EramProfile_ShowsTheEramBar_InARowOfItsHeight()
    {
        await using Opened scope = await OpenAsync();

        Assert.Single(scope.Host.GetVisualDescendants().OfType<EramBar>());
        Assert.Empty(scope.Host.GetVisualDescendants().OfType<ScopeToolbar>());
        Assert.Equal(EramMasterLayout.BarHeight, BarRow(scope.Host).Height.Value);

        scope.Main.RunScopeCommand(".scope profile mixed");
        Dispatcher.UIThread.RunJobs();

        Assert.Single(scope.Host.GetVisualDescendants().OfType<ScopeToolbar>());
        Assert.Equal(45, BarRow(scope.Host).Height.Value);
    }

    [AvaloniaFact]
    public async Task Hiding_WithAMenuAndItsSubmenuOpen_ClosesThem()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);
        Assert.Equal(EramButtonType.BrightnessMenu, scope.Toolbar.OpenMenu);
        Assert.Equal(EramButtonType.MapBrightnessMenu, scope.Toolbar.OpenSubmenu);

        scope.Main.RunScopeCommand(".scope bar hide");
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Toolbar.OpenMenu);
        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Toolbar.Expansion);
    }

    [AvaloniaFact]
    public async Task Bright_OpensWithItsOutline_HidingTheOtherButtonsInPlace_AndAgainCloses()
    {
        await using Opened scope = await OpenAsync();
        EramMasterToolbar toolbar = scope.Toolbar;
        EramToolbarButton views = toolbar.Find(EramButtonType.ViewsMenu)!;
        Rect viewsBounds = views.Bounds;

        scope.Click(EramButtonType.BrightnessMenu);

        Assert.Equal(EramButtonType.BrightnessMenu, toolbar.OpenMenu);
        Assert.NotNull(toolbar.Expansion);
        Assert.Equal(EramColors.BurntCoral, ((ISolidColorBrush)toolbar.Expansion!.BorderBrush!).Color);
        Assert.Equal(new Thickness(2), toolbar.Expansion.BorderThickness);
        Assert.Contains(toolbar.MenuButtons, b => b.Type == EramButtonType.FdbBrightness);
        Assert.Equal(0, views.Opacity);
        Assert.False(views.IsHitTestVisible);
        Assert.Equal(viewsBounds, views.Bounds);
        Assert.Equal(1, toolbar.Find(EramButtonType.BrightnessMenu)!.Opacity);

        scope.Click(EramButtonType.BrightnessMenu);

        Assert.Null(toolbar.OpenMenu);
        Assert.Null(toolbar.Expansion);
        Assert.Empty(toolbar.MenuButtons);
        Assert.Equal(1, views.Opacity);
        Assert.True(views.IsHitTestVisible);
        Assert.Equal(EramColors.DisabledOpacity, toolbar.Find(EramButtonType.AnnotationMenu)!.Opacity);
    }

    [AvaloniaFact]
    public async Task BrightFdb_MiddleRaisesTheFdbBrightnessOneStep_LeftLowersIt()
    {
        await using Opened scope = await OpenAsync();
        ScopeBrightnessGroup fdb = ScopeBrightness.FindGroup("fdb")!;
        int start = fdb.Min + fdb.Step;
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("fdb", start));
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(EramButtonType.FdbBrightness, MouseButton.Middle);

        Assert.Equal(start + fdb.Step, fdb.Get(scope.Scope.Brightness));
        Assert.StartsWith(".scope brite fdb", scope.Main.StatusText);

        scope.Click(EramButtonType.FdbBrightness, MouseButton.Left);

        Assert.Equal(start, fdb.Get(scope.Scope.Brightness));
    }

    [AvaloniaFact]
    public async Task BrightText_MiddleRaisesTheTextBrightnessOneStep_LeftLowersIt()
    {
        await using Opened scope = await OpenAsync();
        ScopeBrightnessGroup text = ScopeBrightness.FindGroup("text")!;
        int start = text.Min + text.Step;
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("text", start));
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(EramButtonType.TextBrightness, MouseButton.Middle);

        Assert.Equal(start + text.Step, text.Get(scope.Scope.Brightness));
        Assert.StartsWith(".scope brite text", scope.Main.StatusText);

        scope.Click(EramButtonType.TextBrightness, MouseButton.Left);

        Assert.Equal(start, text.Get(scope.Scope.Brightness));
    }

    [AvaloniaTheory]
    [InlineData(EramButtonType.PairedTargetBrightness, EramBcg.PairedTarget, EramBcg.UnpairedTarget, 92, 94)]
    [InlineData(EramButtonType.UnpairedTargetBrightness, EramBcg.UnpairedTarget, EramBcg.PairedTarget, 92, 94)]
    [InlineData(EramButtonType.PairedTargetHistoryBrightness, EramBcg.PairedHistory, EramBcg.UnpairedHistory, 16, 18)]
    [InlineData(EramButtonType.UnpairedTargetHistoryBrightness, EramBcg.UnpairedHistory, EramBcg.PairedHistory, 16, 18)]
    public async Task BrightTargetOrHistory_MiddleRaisesOnlyItsOwnEramValueOneStep_LeftLowersIt(
        EramButtonType type,
        EramBcg own,
        EramBcg other,
        int start,
        int raised
    )
    {
        await using Opened scope = await OpenAsync();
        ScopeBrightness stars = scope.Scope.Brightness;
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(type, MouseButton.Middle);

        Assert.Equal(raised, scope.Scope.EramBrightness[own]);
        Assert.Equal(start, scope.Scope.EramBrightness[other]);
        Assert.Equal(stars, scope.Scope.Brightness);
        Assert.Equal(raised.ToString(CultureInfo.InvariantCulture), scope.Toolbar.Find(type)!.Line2);

        scope.Click(type, MouseButton.Left);

        Assert.Equal(start, scope.Scope.EramBrightness[own]);
    }

    [AvaloniaTheory]
    [InlineData(EramButtonType.BackgroundBrightness, EramBcg.Background)]
    [InlineData(EramButtonType.CursorBrightness, EramBcg.Cursor)]
    [InlineData(EramButtonType.PairedTargetBrightness, EramBcg.PairedTarget)]
    [InlineData(EramButtonType.UnpairedTargetBrightness, EramBcg.UnpairedTarget)]
    [InlineData(EramButtonType.PairedTargetHistoryBrightness, EramBcg.PairedHistory)]
    [InlineData(EramButtonType.UnpairedTargetHistoryBrightness, EramBcg.UnpairedHistory)]
    [InlineData(EramButtonType.LdbBrightness, EramBcg.Ldb)]
    [InlineData(EramButtonType.WeatherBrightness, EramBcg.Weather)]
    [InlineData(EramButtonType.NexradBrightness, EramBcg.Nexrad)]
    [InlineData(EramButtonType.BacklightBrightness, EramBcg.SystemBrightness)]
    [InlineData(EramButtonType.ButtonBrightness, EramBcg.Button)]
    [InlineData(EramButtonType.BorderBrightness, EramBcg.Border)]
    [InlineData(EramButtonType.ToolbarBrightness, EramBcg.Toolbar)]
    [InlineData(EramButtonType.ToolbarBorderBrightness, EramBcg.ToolbarBorder)]
    [InlineData(EramButtonType.SdBorderBrightness, EramBcg.ActiveBorderBorder)]
    [InlineData(EramButtonType.SatCommBrightness, EramBcg.SatComm)]
    [InlineData(EramButtonType.FdbOnFrequencyBrightness, EramBcg.OnFreq)]
    [InlineData(EramButtonType.FdbPortalFenceBrightness, EramBcg.Fence)]
    [InlineData(EramButtonType.FelIndicatorBrightness, EramBcg.DbFel)]
    [InlineData(EramButtonType.OutageBrightness, EramBcg.Outage)]
    [InlineData(EramButtonType.SelectLdbBrightness, EramBcg.Sldb)]
    [InlineData(EramButtonType.FdbPortalBrightness, EramBcg.Portal)]
    public async Task BrightEramCell_StepsOnlyItsOwnValueOneStep_AndShowsIt(EramButtonType type, EramBcg bcg)
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        EramBcgRange range = EramBrightness.RangeOf(bcg);
        bool atMax = range.Default == range.Max;
        int expected = atMax ? (range.Default - range.Step) : (range.Default + range.Step);

        scope.Click(type, atMax ? MouseButton.Left : MouseButton.Middle);

        Assert.Equal(EramBrightness.Default.With(bcg, expected), scope.Scope.EramBrightness);
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), scope.Toolbar.Find(type)!.Line2);
    }

    [AvaloniaFact]
    public async Task BrightButtonAndToolbar_RedrawTheButtonFillAndTheTrayBackground()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(EramButtonType.ButtonBrightness, MouseButton.Middle);
        scope.Click(EramButtonType.ToolbarBrightness, MouseButton.Middle);

        // IncDecGreen (0, 205, 0) at BUTTON 82 of its default 80; the toolbar grey 199 at TOOLBAR 42 of its default 40.
        Assert.Equal(Color.FromRgb(0, 210, 0), ((ISolidColorBrush)scope.Toolbar.Find(EramButtonType.FdbBrightness)!.PickArea.Background!).Color);
        Assert.Equal(Color.FromRgb(208, 208, 208), ((ISolidColorBrush)scope.Toolbar.Expansion!.Background!).Color);
        Assert.Equal(Color.FromRgb(208, 208, 208), ((ISolidColorBrush)scope.Toolbar.MoveDown.Background!).Color);
        Assert.Equal(Color.FromRgb(208, 208, 208), ((ISolidColorBrush)scope.Toolbar.Frame.Background!).Color);

        // The border white 243 at TB BRDR 52 of its default 50.
        scope.Click(EramButtonType.ToolbarBorderBrightness, MouseButton.Middle);

        Assert.Equal(Color.FromRgb(252, 252, 252), ((ISolidColorBrush)scope.Toolbar.Frame.BorderBrush!).Color);
    }

    [AvaloniaFact]
    public async Task Vector_MiddleAndLeft_StepTheVectorMinutes()
    {
        await using Opened scope = await OpenAsync();
        scope.Scope.RunCommand(ScopeToolbarButtons.VectorCommand(1));

        scope.Click(EramButtonType.VectorLength, MouseButton.Middle);

        Assert.Equal(ScopeViewModel.SteppedVectorMinutes(1, 1), scope.Scope.EffectiveBand.VectorMin);

        scope.Click(EramButtonType.VectorLength, MouseButton.Left);

        Assert.Equal(1, scope.Scope.EffectiveBand.VectorMin);
    }

    [AvaloniaFact]
    public async Task RadarFilterHistory_StepsTheHistoryCount()
    {
        await using Opened scope = await OpenAsync();
        scope.Scope.RunCommand(ScopeToolbarButtons.HistCommand(2));
        scope.Click(EramButtonType.RadarFilterMenu);

        scope.Click(EramButtonType.HistoryFilter, MouseButton.Middle);

        Assert.Equal(3, scope.Scope.EffectiveBand.History);

        scope.Click(EramButtonType.HistoryFilter, MouseButton.Left);

        Assert.Equal(2, scope.Scope.EffectiveBand.History);
    }

    [AvaloniaFact]
    public async Task GeomapButton_WithGeoMaps_ShowsTheCurrentGeoMapsLabel_AndFollowsASwitch()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        Assert.Equal(("ZOAHI", "MAP"), LinesOf(scope, EramButtonType.GeomapMenu));

        scope.Scope.SetEramGeoMap(ScopeViewModelEramGeoMapTests.GeoMap("ZOALOW").Id);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("ZOALOW", "MAP"), LinesOf(scope, EramButtonType.GeomapMenu));
    }

    [AvaloniaFact]
    public async Task GeomapButton_WithNoGeoMaps_ReadsGeomap()
    {
        await using Opened scope = await OpenAsync(2, 10);

        Assert.Equal(("GEOMAP", ""), LinesOf(scope, EramButtonType.GeomapMenu));
    }

    [AvaloniaFact]
    public async Task Geomap_WithAGeoMap_ListsItsFilters_AndASwitchRebuildsThem()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.GeomapMenu);

        Assert.Equal(("LO-", "SECTOR"), LinesOf(scope, EramButtonType.Filter1));
        Assert.Equal(("VICTOR", ""), LinesOf(scope, EramButtonType.Filter2));
        Assert.Equal(("JET", ""), LinesOf(scope, EramButtonType.Filter3));

        List<EramGeoMapFilterConfig> hi = ScopeViewModelEramGeoMapTests.GeoMap("ZOAHI").FilterMenu;
        List<EramGeoMapFilterConfig> low = ScopeViewModelEramGeoMapTests.GeoMap("ZOALOW").FilterMenu;
        int differs = Enumerable
            .Range(0, Math.Min(hi.Count, low.Count))
            .First(i => (hi[i].LabelLine1, hi[i].LabelLine2) != (low[i].LabelLine1, low[i].LabelLine2));
        scope.Scope.SetEramGeoMap(ScopeViewModelEramGeoMapTests.GeoMap("ZOALOW").Id);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((low[differs].LabelLine1, low[differs].LabelLine2), LinesOf(scope, EramButtonType.Filter1 + differs));
    }

    [AvaloniaFact]
    public async Task Geomap_WithAGeoMap_PressingAFilter_TurnsItsFilterOn()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        bool[] on = [.. scope.Scope.MapToggles.Select(t => t.IsOn)];
        IReadOnlyList<VideoMapData> drawn = scope.Scope.VideoMaps;
        scope.Click(EramButtonType.GeomapMenu);

        scope.Click(EramButtonType.Filter1);

        Assert.Equal(on, scope.Scope.MapToggles.Select(t => t.IsOn));
        Assert.Same(drawn, scope.Scope.VideoMaps);
        Assert.True(scope.Toolbar.Find(EramButtonType.Filter1)!.IsOn);
        Assert.True(scope.Scope.IsEramFilterOn(1));
    }

    [AvaloniaFact]
    public async Task Geomap_WithAGeoMap_PressingFilter21_TurnsItOn()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.GeomapMenu);
        scope.Bar.SetAltHeld(true);
        Assert.Null(scope.Toolbar.Find(EramButtonType.Filter1));
        Assert.Equal(20, Enumerable.Range(0, 20).Count(i => scope.Toolbar.Find(EramButtonType.Filter21 + i) is not null));

        scope.Click(EramButtonType.Filter21);

        Assert.True(scope.Scope.IsEramFilterOn(21));
        Assert.Equal(1UL << 21, scope.Scope.EramActiveFilters);
        Assert.True(scope.Toolbar.Find(EramButtonType.Filter21)!.IsOn);
    }

    [AvaloniaFact]
    public async Task Geomap_WithAGeoMap_PressingAFilterTwice_TurnsItOff()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.GeomapMenu);

        scope.Click(EramButtonType.Filter1);
        scope.Click(EramButtonType.Filter1);

        Assert.False(scope.Scope.IsEramFilterOn(1));
        Assert.Equal(0UL, scope.Scope.EramActiveFilters);
        Assert.False(scope.Toolbar.Find(EramButtonType.Filter1)!.IsOn);
    }

    [AvaloniaFact]
    public async Task Geomap_TogglesTheFirstMap()
    {
        await using Opened scope = await OpenAsync(31, 2, 10);
        scope.Click(EramButtonType.GeomapMenu);
        EramToolbarButton first = scope.Toolbar.Find(EramButtonType.Filter1)!;
        Assert.Equal(("2", "MAP2"), (first.Line1, first.Line2));

        scope.Click(EramButtonType.Filter1);

        Assert.True(scope.Scope.MapToggles[0].IsOn);
        Assert.True(scope.Toolbar.Find(EramButtonType.Filter1)!.IsOn);

        scope.Click(EramButtonType.Filter1);

        Assert.False(scope.Scope.MapToggles[0].IsOn);
    }

    [AvaloniaFact]
    public async Task ViewsCrr_OpensTheCrrView()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.ViewsMenu);

        scope.Click(EramButtonType.CrrView);

        Assert.True(scope.Scope.IsViewOpen(ScopeToolbarButtons.ViewCrrName));
        Assert.True(scope.Toolbar.Find(EramButtonType.CrrView)!.IsOn);
    }

    [AvaloniaFact]
    public async Task CheckLists_OpensPosCheckAndEmergCheck_BothLive()
    {
        await using Opened scope = await OpenAsync();

        scope.Click(EramButtonType.CheckListsMenu);

        Assert.Equal(("POS", "CHECK"), LinesOf(scope, EramButtonType.PosCheck));
        Assert.Equal(("EMERG", "CHECK"), LinesOf(scope, EramButtonType.EmergCheck));
        Assert.False(scope.Toolbar.Find(EramButtonType.PosCheck)!.IsOn);
        Assert.False(scope.Toolbar.Find(EramButtonType.EmergCheck)!.IsOn);
    }

    /// <summary>
    /// A CHECK LISTS button shows its own list, switches the view to it from the other list, and closes the view when its list
    /// is the one shown; only the shown list's button is lit. Left or middle alike.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(null, EramButtonType.PosCheck, EramCheckList.Pos, MouseButton.Left)]
    [InlineData(EramCheckList.Pos, EramButtonType.PosCheck, null, MouseButton.Left)]
    [InlineData(EramCheckList.Emerg, EramButtonType.PosCheck, EramCheckList.Pos, MouseButton.Left)]
    [InlineData(null, EramButtonType.EmergCheck, EramCheckList.Emerg, MouseButton.Middle)]
    [InlineData(EramCheckList.Pos, EramButtonType.EmergCheck, EramCheckList.Emerg, MouseButton.Left)]
    [InlineData(EramCheckList.Emerg, EramButtonType.EmergCheck, null, MouseButton.Middle)]
    public async Task ACheckListPress_OpensSwitchesOrClosesTheCheckListView(
        EramCheckList? shown,
        EramButtonType press,
        EramCheckList? expected,
        MouseButton button
    )
    {
        await using Opened scope = await OpenAsync();
        if (shown is { } list)
        {
            scope.Main.RunViewCommand(ScopeToolbarButtons.CheckListCommand(list));
        }

        scope.Click(EramButtonType.CheckListsMenu);

        scope.Click(press, button);

        EramCheckList? now = scope.Scope.IsViewOpen(ScopeToolbarButtons.ViewCheckName) ? scope.Scope.CheckList : null;
        Assert.Equal(
            (expected, expected == EramCheckList.Pos, expected == EramCheckList.Emerg),
            (now, scope.Toolbar.Find(EramButtonType.PosCheck)!.IsOn, scope.Toolbar.Find(EramButtonType.EmergCheck)!.IsOn)
        );
    }

    [AvaloniaFact]
    public async Task DbFieldsDest_LightsDestAndType_AndShowsTheFourthLine()
    {
        await using Opened scope = await OpenAsync();
        scope.Scope.RunCommand(".scope db 4thline off");
        scope.Click(EramButtonType.DbFieldsMenu);

        scope.Click(EramButtonType.DestinationDisplay);

        Assert.True(scope.Scope.DbSettings.Line4);
        Assert.True(scope.Toolbar.Find(EramButtonType.DestinationDisplay)!.IsOn);
        Assert.True(scope.Toolbar.Find(EramButtonType.AircraftDataDisplay)!.IsOn);
    }

    [AvaloniaFact]
    public async Task DisabledButton_PressChangesNothing()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        ScopeBrightness before = scope.Scope.Brightness;
        string? status = scope.Main.StatusText;
        EramToolbarButton cpdlc = scope.Toolbar.Find(EramButtonType.CpdlcBrightnessMenu)!;
        Assert.False(cpdlc.IsBuilt);
        // The click never reaches the button: a disabled button is not hit-test visible, so the press falls through.
        Assert.False(cpdlc.IsHitTestVisible);

        scope.Click(EramButtonType.CpdlcBrightnessMenu, MouseButton.Middle);

        Assert.Equal(before, scope.Scope.Brightness);
        Assert.Equal(status, scope.Main.StatusText);
        Assert.Equal(EramButtonType.BrightnessMenu, scope.Toolbar.OpenMenu);
    }

    [AvaloniaFact]
    public async Task MapBright_InsideBright_ExpandsMapAAndMapB_AndMapAStepsBriteMapA()
    {
        await using Opened scope = await OpenAsync();
        ScopeBrightnessGroup mapA = ScopeBrightness.FindGroup("mapa")!;
        int start = mapA.Min + mapA.Step;
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("mapa", start));
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(EramButtonType.MapBrightnessMenu);

        Assert.Equal(EramButtonType.MapBrightnessMenu, scope.Toolbar.OpenSubmenu);
        EramToolbarButton a = scope.Toolbar.Find(EramButtonType.MapBcg1)!;
        EramToolbarButton b = scope.Toolbar.Find(EramButtonType.MapBcg2)!;
        Assert.Equal(("MAP", "A"), (a.Line1, a.Line2));
        Assert.Equal(("MAP", "B"), (b.Line1, b.Line2));
        Assert.NotNull(scope.Toolbar.SubmenuExpansion);
        Assert.Equal(EramColors.BurntCoral, ((ISolidColorBrush)scope.Toolbar.SubmenuExpansion!.BorderBrush!).Color);

        scope.Click(EramButtonType.MapBcg1, MouseButton.Middle);

        Assert.Equal(start + mapA.Step, mapA.Get(scope.Scope.Brightness));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_ShowsItsBcgs1To20_EachAtTheDefault12()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        List<string> labels = ScopeViewModelEramGeoMapTests.GeoMap("ZOAHI").BcgMenu;
        scope.Click(EramButtonType.BrightnessMenu);

        scope.Click(EramButtonType.MapBrightnessMenu);

        Assert.All(Enumerable.Range(0, 20), i => Assert.Equal((labels[i], "12"), LinesOf(scope, EramButtonType.MapBcg1 + i)));
        Assert.Equal(("SECTOR", "12"), LinesOf(scope, EramButtonType.MapBcg1));
        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg21));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_AltDownOnTheWindowShowsBcgs21To40_AndAltUpBrings1To20Back()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);

        scope.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftAlt });
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg1));
        Assert.Equal(("STRATUM", "12"), LinesOf(scope, EramButtonType.MapBcg23));
        Assert.Equal(("TDM LBL", "12"), LinesOf(scope, EramButtonType.MapBcg40));
        Assert.Equal(("", "12"), LinesOf(scope, EramButtonType.MapBcg21));

        scope.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftAlt });
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg23));
        Assert.Equal(("SECTOR", "12"), LinesOf(scope, EramButtonType.MapBcg1));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_SetAltHeldShowsBcgs21To40()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);

        scope.Bar.SetAltHeld(true);

        Assert.Equal(("STRATUM", "12"), LinesOf(scope, EramButtonType.MapBcg23));
        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg3));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_MiddleOnBcg3RaisesItOneStep()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);

        scope.Click(EramButtonType.MapBcg3, MouseButton.Middle);

        Assert.Equal(".scope brite bcg3 14", scope.Main.StatusText);
        Assert.Equal(14, scope.Scope.EramBcgBrightnessOf(3));
        Assert.Equal("14", scope.Toolbar.Find(EramButtonType.MapBcg3)!.Line2);
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_LeftOnABcgAt0RunsNothing()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("bcg3", 0));
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);
        Assert.Equal("0", scope.Toolbar.Find(EramButtonType.MapBcg3)!.Line2);
        scope.Main.StatusText = "unchanged";

        scope.Click(EramButtonType.MapBcg3, MouseButton.Left);

        Assert.Equal("unchanged", scope.Main.StatusText);
        Assert.Equal(0, scope.Scope.EramBcgBrightnessOf(3));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAGeoMap_ASwitchRebuildsItsCellsWithTheNewLabels_AndKeepsTheValues()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("bcg18", 20));
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);
        Assert.Equal(("3 NM", "20"), LinesOf(scope, EramButtonType.MapBcg18));

        scope.Scope.SetEramGeoMap(ScopeViewModelEramGeoMapTests.GeoMap("ZOALOW").Id);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("HELO", "20"), LinesOf(scope, EramButtonType.MapBcg18));
        Assert.Equal(("SECTOR", "12"), LinesOf(scope, EramButtonType.MapBcg1));
    }

    [AvaloniaFact]
    public async Task MapBright_WithAltHeld_TheWindowDeactivatingShowsBcgs1To20Again()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        scope.Click(EramButtonType.BrightnessMenu);
        scope.Click(EramButtonType.MapBrightnessMenu);
        scope.Bar.SetAltHeld(true);
        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg1));

        // Headless raises Deactivated only on Hide.
        scope.Window.Hide();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("SECTOR", "12"), LinesOf(scope, EramButtonType.MapBcg1));
        Assert.Null(scope.Toolbar.Find(EramButtonType.MapBcg23));
    }

    [AvaloniaFact]
    public async Task Bar_MovedToAnotherWindow_StopsFollowingAltOnTheOldOne_SoGeomapOpensOnFilters1To20()
    {
        await using Opened scope = await OpenWithGeoMapsAsync();
        var other = new Window { Width = WideWidth, Height = 800 };
        try
        {
            scope.Window.Content = null;
            Dispatcher.UIThread.RunJobs();
            other.Content = scope.Host;
            other.ShowAndRunLayout();

            scope.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftAlt });
            Dispatcher.UIThread.RunJobs();
            EramToolbarButton geomap = scope.Toolbar.Find(EramButtonType.GeomapMenu)!;
            Point? centre = geomap.TranslatePoint(new Point(geomap.Bounds.Width / 2, geomap.Bounds.Height / 2), other);
            Assert.NotNull(centre);
            other.MouseDown(centre.Value, MouseButton.Left);
            other.MouseUp(centre.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(EramButtonType.GeomapMenu, scope.Toolbar.OpenMenu);
            Assert.NotNull(scope.Toolbar.Find(EramButtonType.Filter1));
            Assert.Null(scope.Toolbar.Find(EramButtonType.Filter21));
        }
        finally
        {
            other.Close();
        }
    }

    [AvaloniaFact]
    public async Task Range_WheelUp_StepsTheRangeOneNmIn()
    {
        await using Opened scope = await OpenAsync();
        double before = scope.Scope.RangeNm;

        scope.Wheel(EramButtonType.RangeView, 1);

        Assert.Equal(before - 1, scope.Scope.RangeNm);
        Assert.Equal(ScopeToolbarButtons.RangeLabel(before - 1), scope.Toolbar.Find(EramButtonType.RangeView)!.Line2);
    }

    [AvaloniaTheory]
    [InlineData(EramButtonType.FdbFontSize, EramFontKind.Fdb, "FDB", 5)]
    [InlineData(EramButtonType.LdbFontSize, EramFontKind.Ldb, "LDB", 5)]
    [InlineData(EramButtonType.RdbFontSize, EramFontKind.Rdb, "RDB", 3)]
    public async Task FontSize_ReadsOne_MiddleAndLeftStepIt_StoppingAtItsLimits_AndCharStays(
        EramButtonType type,
        EramFontKind kind,
        string label,
        int max
    )
    {
        await using Opened scope = await OpenAsync();
        int charSize = scope.Scope.DbSettings.CharSize;
        scope.Click(EramButtonType.FontSizeMenu);
        Assert.Equal((label, "1"), LinesOf(scope, type));

        scope.Click(type, MouseButton.Left);
        Assert.Equal(1, scope.Scope.EramFontSizes[kind]);

        for (int i = 0; i < max; i++)
        {
            scope.Click(type, MouseButton.Middle);
        }

        Assert.Equal(max, scope.Scope.EramFontSizes[kind]);
        Assert.Equal((label, max.ToString(CultureInfo.InvariantCulture)), LinesOf(scope, type));

        scope.Click(type, MouseButton.Left);

        Assert.Equal(max - 1, scope.Scope.EramFontSizes[kind]);
        Assert.Equal(EramFontSizes.Default.With(kind, max - 1), scope.Scope.EramFontSizes);
        Assert.Equal(charSize, scope.Scope.DbSettings.CharSize);
    }

    [AvaloniaFact]
    public async Task FontLine4_ReadsEquals_LeftStepsItDownToMinusTwo_MiddleBackToEquals_StoppingAtItsLimits()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.FontSizeMenu);
        Assert.True(EramButtonType.Fdb4thLineFontSize.IsBuilt());
        Assert.Equal(("LINE4", "="), LinesOf(scope, EramButtonType.Fdb4thLineFontSize));

        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Middle);
        Assert.Equal(0, scope.Scope.EramFontSizes.Line4);

        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Left);
        Assert.Equal(-1, scope.Scope.EramFontSizes.Line4);
        Assert.Equal(("LINE4", "-1"), LinesOf(scope, EramButtonType.Fdb4thLineFontSize));

        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Left);
        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Left);
        Assert.Equal(-2, scope.Scope.EramFontSizes.Line4);
        Assert.Equal(("LINE4", "-2"), LinesOf(scope, EramButtonType.Fdb4thLineFontSize));
        Assert.Equal(EramFontSizes.Default with { Line4 = -2 }, scope.Scope.EramFontSizes);

        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Middle);
        scope.Click(EramButtonType.Fdb4thLineFontSize, MouseButton.Middle);

        Assert.Equal(EramFontSizes.Default, scope.Scope.EramFontSizes);
        Assert.Equal(("LINE4", "="), LinesOf(scope, EramButtonType.Fdb4thLineFontSize));
    }

    [AvaloniaFact]
    public async Task ViewsConflictAlert_OpensTheCaView()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.ViewsMenu);

        scope.Click(EramButtonType.CaView);

        Assert.True(scope.Scope.IsViewOpen(ScopeToolbarButtons.ViewCaName));
        Assert.True(scope.Toolbar.Find(EramButtonType.CaView)!.IsOn);
    }

    [AvaloniaFact]
    public async Task AtcToolsWx_OpensTheWeatherMenu_AndLeavesTheWeatherOverlay()
    {
        await using Opened scope = await OpenAsync();
        bool before = scope.Scope.ShowWeather;
        scope.Click(EramButtonType.AtcToolsMenu);

        scope.Click(EramButtonType.WeatherMenu);

        Assert.Equal(EramButtonType.AtcToolsMenu, scope.Toolbar.OpenMenu);
        Assert.Equal(EramButtonType.WeatherMenu, scope.Toolbar.OpenSubmenu);
        Assert.Equal(before, scope.Scope.ShowWeather);
    }

    [AvaloniaFact]
    public async Task NxLvl_Reads123_LeftStepsDownToOff_MiddleStepsBackTo123_StoppingAtEachLimit()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.AtcToolsMenu);
        scope.Click(EramButtonType.WeatherMenu);
        Assert.Equal(NexradPicture.DefaultLevels, scope.Scope.NexradLevels);
        Assert.Equal(("NX LVL", "123"), LinesOf(scope, EramButtonType.NexradIntensity));

        foreach (string label in new[] { "23", "3", "OFF", "OFF" })
        {
            scope.Click(EramButtonType.NexradIntensity, MouseButton.Left);
            Assert.Equal(("NX LVL", label), LinesOf(scope, EramButtonType.NexradIntensity));
        }

        Assert.Equal(0, scope.Scope.NexradLevels);

        foreach (string label in new[] { "3", "23", "123", "123" })
        {
            scope.Click(EramButtonType.NexradIntensity, MouseButton.Middle);
            Assert.Equal(("NX LVL", label), LinesOf(scope, EramButtonType.NexradIntensity));
        }

        Assert.Equal(NexradPicture.MaxLevels, scope.Scope.NexradLevels);
    }

    [AvaloniaFact]
    public async Task Weather_StrataAndWx1To3_AreDimmed_AndAPressChangesNothing()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.AtcToolsMenu);
        scope.Click(EramButtonType.WeatherMenu);
        int levels = scope.Scope.NexradLevels;
        bool weather = scope.Scope.ShowWeather;

        foreach (
            EramButtonType type in new[]
            {
                EramButtonType.NexradStrata,
                EramButtonType.LowIntensityWeather,
                EramButtonType.MediumIntensityWeather,
                EramButtonType.HighIntensityWeather,
            }
        )
        {
            EramToolbarButton button = scope.Toolbar.Find(type)!;
            Assert.False(button.IsBuilt);
            Assert.False(button.IsHitTestVisible);
            scope.Click(type, MouseButton.Middle);
        }

        Assert.Equal(levels, scope.Scope.NexradLevels);
        Assert.Equal(weather, scope.Scope.ShowWeather);
        Assert.Equal(EramButtonType.WeatherMenu, scope.Toolbar.OpenSubmenu);
    }

    [AvaloniaFact]
    public async Task PrefsetSet_LoadsItsSet()
    {
        await using Opened scope = await OpenPrefsetAsync();

        scope.Click(scope.Toolbar.MenuButtons.Single(b => b.Key == "A"));

        Assert.Equal("A", scope.Scope.ActivePrefSet);
        Assert.Equal(".scope pref load A", scope.Main.StatusText);
    }

    [AvaloniaFact]
    public async Task PrefsetSave_SavesTheActiveSet()
    {
        await using Opened scope = await OpenPrefsetAsync();

        scope.Click(EramButtonType.PrefsetSave);

        Assert.StartsWith(ScopeToolbarButtons.PrefSaveCommand, scope.Main.StatusText);
        Assert.Equal("B", scope.Scope.ActivePrefSet);
    }

    [AvaloniaFact]
    public async Task PrefsetDelete_DeletesTheActiveSet()
    {
        await using Opened scope = await OpenPrefsetAsync();

        scope.Click(EramButtonType.PrefsetDelete);

        Assert.Equal(".scope pref delete B", scope.Main.StatusText);
        Assert.DoesNotContain("B", scope.Scope.PrefSetNames);
    }

    [AvaloniaFact]
    public async Task PrefsetSaveAs_TypesThePrefixIntoTheCommandBox()
    {
        await using Opened scope = await OpenPrefsetAsync();

        scope.Click(EramButtonType.PrefsetSaveAs);

        Assert.Equal(".scope pref saveas ", scope.Main.CommandText);
        Assert.Equal(scope.Main.CommandText.Length, scope.Main.CommandCaretIndex);
    }

    [AvaloniaFact]
    public async Task PrefsetRename_TypesTheActiveSetsRenameIntoTheCommandBox()
    {
        await using Opened scope = await OpenPrefsetAsync();

        scope.Click(EramButtonType.PrefsetRename);

        Assert.Equal(".scope pref rename B ", scope.Main.CommandText);
        Assert.Equal(scope.Main.CommandText.Length, scope.Main.CommandCaretIndex);
    }

    [AvaloniaFact]
    public async Task AfterASwitchToMixed_TheOldEramBarNoLongerFollowsTheScope()
    {
        await using Opened scope = await OpenAsync();
        scope.Scope.RunCommand(".scope db 4thline off");
        scope.Click(EramButtonType.DbFieldsMenu);
        EramBar old = Assert.Single(scope.Host.GetVisualDescendants().OfType<EramBar>());
        EramToolbarButton destination = old.Toolbar.Find(EramButtonType.DestinationDisplay)!;
        Assert.False(destination.IsOn);

        scope.Main.RunScopeCommand(".scope profile mixed");
        Dispatcher.UIThread.RunJobs();
        scope.Scope.RunCommand(".scope db 4thline on");

        Assert.True(scope.Scope.DbSettings.Line4);
        Assert.Null(old.DataContext);
        Assert.False(destination.IsOn);
    }

    [AvaloniaFact]
    public async Task Geomap_WithNoMaps_LightsItsButton_AndExpandsNothing()
    {
        await using Opened scope = await OpenAsync();
        Assert.Empty(scope.Scope.MapToggles);

        scope.Click(EramButtonType.GeomapMenu);

        EramToolbarButton geomap = scope.Toolbar.Find(EramButtonType.GeomapMenu)!;
        Assert.Equal(EramButtonType.GeomapMenu, scope.Toolbar.OpenMenu);
        Assert.True(geomap.IsOpenMenu);
        Assert.Equal(EramColors.BurntCoral, ((ISolidColorBrush)geomap.PickArea.Background!).Color);
        Assert.Null(scope.Toolbar.Expansion);
        Assert.Empty(scope.Toolbar.MenuButtons);
    }

    [AvaloniaFact]
    public async Task YaatButtons_CarryTheirTooltips_AndEramsOwnButtonsNone()
    {
        await using Opened scope = await OpenAsync();
        EramMasterToolbar toolbar = scope.Toolbar;
        Assert.Equal(ScopeButtonTips.YaatOpener, ToolTip.GetTip(toolbar.Find(EramButtonType.YaatMenu)!) as string);
        Assert.Null(ToolTip.GetTip(toolbar.Find(EramButtonType.ViewsMenu)!));

        scope.Click(EramButtonType.YaatMenu);

        Assert.Equal(ScopeButtonTips.Of(ScopeButtonId.Auto), ToolTip.GetTip(toolbar.Find(EramButtonType.YaatAuto)!) as string);
        Assert.Equal(ScopeButtonTips.Of(ScopeButtonId.Others), ToolTip.GetTip(toolbar.Find(EramButtonType.YaatOthers)!) as string);
    }

    [Fact]
    public void EveryYaatEramButton_HasATooltip()
    {
        EramButtonType[] yaat = [.. Enum.GetValues<EramButtonType>().Where(t => t.IsYaat())];
        foreach (EramButtonType type in yaat)
        {
            Assert.False(string.IsNullOrWhiteSpace(ScopeButtonTips.Of(type)), $"{type} has no tooltip");
        }

        Assert.Null(ScopeButtonTips.Of(EramButtonType.ViewsMenu));
        Assert.Null(ScopeButtonTips.Of(EramButtonType.CrrView));
    }

    [AvaloniaFact]
    public async Task Yaat_OpensItsMenu_HidingTheOtherButtonsInPlace_AndAgainCloses()
    {
        await using Opened scope = await OpenAsync();
        EramMasterToolbar toolbar = scope.Toolbar;
        EramToolbarButton views = toolbar.Find(EramButtonType.ViewsMenu)!;
        Rect viewsBounds = views.Bounds;

        scope.Click(EramButtonType.YaatMenu);

        Assert.Equal(EramButtonType.YaatMenu, toolbar.OpenMenu);
        Assert.Equal(EramColors.BurntCoral, ((ISolidColorBrush)toolbar.Expansion!.BorderBrush!).Color);
        Assert.True(toolbar.Find(EramButtonType.YaatMenu)!.IsOpenMenu);
        Assert.Equal(EramMenus.Yaat.Select(b => b.Type).Order(), toolbar.MenuButtons.Select(b => b.Type).Order());
        Assert.Equal(0, views.Opacity);
        Assert.False(views.IsHitTestVisible);
        Assert.Equal(viewsBounds, views.Bounds);

        scope.Click(EramButtonType.YaatMenu);

        Assert.Null(toolbar.OpenMenu);
        Assert.Null(toolbar.Expansion);
        Assert.Empty(toolbar.MenuButtons);
        Assert.Equal(1, views.Opacity);
    }

    [AvaloniaFact]
    public async Task Yaat_OpenMenu_HidesTheTenthColumnsHideToolbarInPlace()
    {
        await using Opened scope = await OpenAsync();
        EramToolbarButton hide = scope.Toolbar.Find(EramButtonType.HideToolbar)!;
        Rect hideBounds = hide.Bounds;

        scope.Click(EramButtonType.YaatMenu);

        Assert.Equal(0, hide.Opacity);
        Assert.False(hide.IsHitTestVisible);
        Assert.Equal(hideBounds, hide.Bounds);
    }

    [AvaloniaFact]
    public async Task HideToolbar_HidesTheBar_ToTheShowToolbarTile()
    {
        await using Opened scope = await OpenAsync();
        EramToolbarButton hide = scope.Toolbar.Find(EramButtonType.HideToolbar)!;
        Assert.Equal(("HIDE", "TOOLBAR"), (hide.Line1, hide.Line2));

        scope.Click(hide);

        Assert.True(scope.Scope.IsBarHidden);
        EramToolbarButton tile = Assert.IsType<EramToolbarButton>(scope.Host.FindControl<ContentControl>("ShowSlot")!.Content);
        Assert.Equal(("SHOW", "TOOLBAR"), (tile.Line1, tile.Line2));
    }

    [AvaloniaFact]
    public async Task YaatDb_OpensItsSubmenu_AndAlertConesTogglesWhatTheClassicDbTrayToggles()
    {
        await using Opened scope = await OpenAsync();
        bool before = scope.Scope.DbSettings.AtpaAlertCones;
        scope.Click(EramButtonType.YaatMenu);

        scope.Click(EramButtonType.YaatDbMenu);

        Assert.Equal(EramButtonType.YaatDbMenu, scope.Toolbar.OpenSubmenu);
        Assert.NotNull(scope.Toolbar.SubmenuExpansion);

        scope.Click(EramButtonType.YaatDbAtpaAlertCones);

        Assert.Equal(!before, scope.Scope.DbSettings.AtpaAlertCones);
        Assert.Equal(!before, scope.Scope.IsActive(ScopeToolbarButtons.Find(ScopeButtonId.DbAtpaAlertCones)!));
        Assert.Equal(!before, scope.Toolbar.Find(EramButtonType.YaatDbAtpaAlertCones)!.IsOn);
    }

    [AvaloniaFact]
    public async Task YaatToolsJRing_ArmsTheRingTool_AsTheClassicToolsTrayDoes()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);

        scope.Click(EramButtonType.YaatToolsMenu);

        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);
        Assert.Equal(scope.Scope.BandRingTool(), scope.Scope.ArmedRingTool);

        scope.Click(EramButtonType.YaatToolCone);
        Assert.Equal(ScopeRingTool.Cone, scope.Scope.ArmedRingTool);

        scope.Click(EramButtonType.YaatToolJRing);

        Assert.Equal(ScopeRingTool.JRing, scope.Scope.ArmedRingTool);
        Assert.True(scope.Toolbar.Find(EramButtonType.YaatToolJRing)!.IsOn);
        Assert.False(scope.Toolbar.Find(EramButtonType.YaatToolCone)!.IsOn);

        scope.Click(EramButtonType.YaatToolsMenu);

        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task YaatPilotLens_OpeningSetsTheScopesOpenMenuToLens_AndClosingClearsIt()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);

        scope.Click(EramButtonType.YaatLensMenu);

        Assert.Equal(EramButtonType.YaatLensMenu, scope.Toolbar.OpenSubmenu);
        Assert.Equal(ScopeButtonId.Lens, scope.Scope.OpenMenu);

        scope.Click(EramButtonType.YaatLensMenu);

        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Scope.OpenMenu);
    }

    [AvaloniaFact]
    public async Task YaatOthers_WhileToolsIsOpen_ClosesTools_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);

        scope.Click(EramButtonType.YaatOthers);

        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task ClosingYaat_WhileToolsIsOpen_ClosesTools_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);

        scope.Click(EramButtonType.YaatMenu);

        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task YaatTools_ThenTheBarsDataContextCleared_ClosesTools_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);
        EramBar bar = Assert.Single(scope.Host.GetVisualDescendants().OfType<EramBar>());

        bar.DataContext = null;

        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task YaatTools_ThenTheBarLeavesTheWindow_ClosesTools_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);
        EramBar bar = Assert.Single(scope.Host.GetVisualDescendants().OfType<EramBar>());
        Window window = Assert.IsType<Window>(TopLevel.GetTopLevel(scope.Host));

        window.Content = null;
        Dispatcher.UIThread.RunJobs();

        Assert.Same(scope.Scope, bar.DataContext);
        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task YaatTools_ThenProfileStars_ClosesTools_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.Equal(ScopeButtonId.Tools, scope.Scope.OpenMenu);

        scope.Main.RunScopeCommand(".scope profile stars");
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task YaatTools_ThenDeclutterLevel1_ClosesTools_AndDisarmsTheRingTool_AndLevel0OpensNoMenu()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.NotEqual(ScopeRingTool.None, scope.Scope.ArmedRingTool);

        scope.Scope.ApplyDeclutterLevel(1);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Toolbar.OpenMenu);
        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);

        scope.Scope.ApplyDeclutterLevel(0);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(scope.Toolbar.OpenMenu);
        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Scope.OpenMenu);
    }

    [AvaloniaFact]
    public async Task YaatProfileMixed_SwapsTheBarToTheClassicToolbar()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatProfileMenu);

        scope.Click(EramButtonType.YaatProfileMixed);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ScopeProfileKind.Mixed, scope.Scope.ProfileKind);
        Assert.Single(scope.Host.GetVisualDescendants().OfType<ScopeToolbar>());
        Assert.Empty(scope.Host.GetVisualDescendants().OfType<EramBar>());
    }

    [AvaloniaFact]
    public async Task YaatDatablockEuroScope_ShowsTheEuroScopeBlock_AndKeepsTheEramBar()
    {
        await using Opened scope = await OpenAsync();
        ScopeProfileKind profile = scope.Scope.ProfileKind;
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatDatablockMenu);

        scope.Click(EramButtonType.YaatDatablockEuroScope);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(profile, scope.Scope.ProfileKind);
        Assert.Equal(ScopeDatablockKind.EuroScope, scope.Scope.DatablockKind);
        Assert.Equal(ScopeTemplates.EuroScopeId, scope.Scope.TemplateId);
        Assert.Equal("EUROSCOPE", scope.Toolbar.Find(EramButtonType.YaatDatablockMenu)!.Line2);
        Assert.Single(scope.Host.GetVisualDescendants().OfType<EramBar>());
        Assert.Empty(scope.Host.GetVisualDescendants().OfType<ScopeToolbar>());

        scope.Click(EramButtonType.YaatDatablockDefault);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ScopeTemplates.EramId, scope.Scope.TemplateId);
    }

    [AvaloniaFact]
    public async Task YaatBriteTools_StepsTheValueTheClassicRingsSpinnerSteps()
    {
        await using Opened scope = await OpenAsync();
        ScopeBrightnessGroup rings = ScopeBrightness.FindGroup("rings")!;
        int start = rings.Min + rings.Step;
        scope.Scope.RunCommand(ScopeToolbarButtons.BriteCommand("rings", start));
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatBriteMenu);
        EramToolbarButton tools = scope.Toolbar.Find(EramButtonType.YaatBriteTools)!;
        Assert.Equal(("TOOLS", scope.Scope.SpinnerValue(ScopeToolbarButtons.Find(ScopeButtonId.BriteRings)!)), (tools.Line1, tools.Line2));

        scope.Click(EramButtonType.YaatBriteTools, MouseButton.Middle);

        Assert.Equal(start + rings.Step, rings.Get(scope.Scope.Brightness));
        ScopeButton classic = ScopeToolbarButtons.Find(ScopeButtonId.BriteRings)!;
        Assert.Equal(scope.Scope.SpinnerValue(classic), scope.Toolbar.Find(EramButtonType.YaatBriteTools)!.Line2);

        scope.Scope.StepSpinner(ScopeButtonId.BriteRings, -1);

        Assert.Equal(start, rings.Get(scope.Scope.Brightness));
        Assert.Equal(scope.Scope.SpinnerValue(classic), scope.Toolbar.Find(EramButtonType.YaatBriteTools)!.Line2);
    }

    [AvaloniaFact]
    public async Task YaatDisplay_HoldsNoRangeRingItems()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatDisplayMenu);

        EramToolbarButton[] display = [.. scope.Toolbar.MenuButtons.Skip(EramMenus.Yaat.Count)];

        Assert.Equal(["FIX", "LOCK", "DCNF", "OFF CNTR"], display.Select(button => $"{button.Line1} {button.Line2}".Trim()));
        Assert.DoesNotContain(scope.Toolbar.MenuButtons, button => button.Line1.Contains("RR", StringComparison.Ordinal));
    }

    [AvaloniaTheory]
    [InlineData(1460)]
    [InlineData(1280)]
    public async Task Bright_AtTheRadarsUsualWidths_EscClosesIt(double width)
    {
        await using Opened scope = await OpenAtAsync(width);
        scope.FocusCanvas();
        scope.Click(EramButtonType.BrightnessMenu);
        Border expansion = scope.Toolbar.Expansion!;
        EramToolbarButton bright = scope.Toolbar.Find(EramButtonType.BrightnessMenu)!;
        Visual root = TopLevel.GetTopLevel(scope.Host)!;
        double left = expansion.TranslatePoint(default, root)!.Value.X;
        double brightLeft = bright.TranslatePoint(default, root)!.Value.X;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"width {width}: BRIGHT expansion {left}..{left + expansion.Bounds.Width}, BRIGHT button {brightLeft}..{brightLeft + bright.Bounds.Width}"
        );

        scope.Press(Key.Escape);

        AssertAllMenusClosed(scope.Toolbar);
    }

    [AvaloniaFact]
    public async Task AMenuThatCoversItsOpener_EscClosesIt_AndShowsTheOtherButtonsAgain()
    {
        await using Opened scope = await OpenAtAsync(1280);
        EramMenuButton[] wide = [.. Enumerable.Range(0, 20).Select(column => new EramMenuButton(0, column, EramButtonType.YaatOthers))];
        scope.Toolbar.MenuSource = menu => (menu == EramButtonType.BrightnessMenu) ? wide : EramMenus.Fixed(menu);
        scope.FocusCanvas();
        scope.Click(EramButtonType.BrightnessMenu);
        Border expansion = scope.Toolbar.Expansion!;
        EramToolbarButton bright = scope.Toolbar.Find(EramButtonType.BrightnessMenu)!;
        double left = expansion.TranslatePoint(default, bright)!.Value.X;
        Assert.True((left < bright.Bounds.Width) && (left + expansion.Bounds.Width > 0));

        scope.Press(Key.Escape);

        AssertAllMenusClosed(scope.Toolbar);
    }

    [AvaloniaFact]
    public async Task YaatDbSubmenu_TheFirstEscClosesTheSubmenu_TheSecondTheMenu()
    {
        await using Opened scope = await OpenAsync();
        scope.FocusCanvas();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatDbMenu);

        scope.Press(Key.Escape);

        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Toolbar.SubmenuExpansion);
        Assert.Equal(EramButtonType.YaatMenu, scope.Toolbar.OpenMenu);

        scope.Press(Key.Escape);

        AssertAllMenusClosed(scope.Toolbar);
    }

    [AvaloniaFact]
    public async Task YaatTools_EscClosesIt_AndDisarmsTheRingTool()
    {
        await using Opened scope = await OpenAsync();
        scope.FocusCanvas();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatToolsMenu);
        Assert.NotEqual(ScopeRingTool.None, scope.Scope.ArmedRingTool);

        scope.Press(Key.Escape);

        Assert.Null(scope.Toolbar.OpenSubmenu);
        Assert.Null(scope.Scope.OpenMenu);
        Assert.Equal(ScopeRingTool.None, scope.Scope.ArmedRingTool);
    }

    [AvaloniaFact]
    public async Task Docked_EscInTheCommandBox_LeavesTheMenuOpen()
    {
        (MainWindow main, MainViewModel vm) = await MainWindowHost.BootDockedScopeAsync();
        try
        {
            vm.RunScopeCommand(".scope profile eram");
            MainWindowHost.Pump();
            main.UpdateLayout();
            MainWindowHost.Pump();
            EramMasterToolbar toolbar = Assert.Single(main.GetVisualDescendants().OfType<EramBar>()).Toolbar;
            EramToolbarButton yaat = toolbar.Find(EramButtonType.YaatMenu)!;
            Point centre = yaat.TranslatePoint(new Point(yaat.Bounds.Width / 2, yaat.Bounds.Height / 2), main)!.Value;
            main.MouseDown(centre, MouseButton.Left);
            main.MouseUp(centre, MouseButton.Left);
            MainWindowHost.Pump();
            Assert.Equal(EramButtonType.YaatMenu, toolbar.OpenMenu);
            TextBox box = main.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "CommandInput");
            Assert.True(box.Focus());
            Dispatcher.UIThread.RunJobs();

            main.DispatchKey(Key.Escape);
            MainWindowHost.Pump();

            Assert.Equal(EramButtonType.YaatMenu, toolbar.OpenMenu);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact]
    public async Task NoMenuOpen_EscReachesTheScope()
    {
        await using Opened scope = await OpenAsync();
        scope.FocusCanvas();
        scope.Click(EramButtonType.YaatMenu);
        scope.Click(EramButtonType.YaatMenu);
        scope.Scope.ArmMeasure();
        Assert.True(scope.Main.Measure.IsMeasuring);

        scope.Press(Key.Escape);

        Assert.False(scope.Main.Measure.IsMeasuring);
    }

    [AvaloniaFact]
    public async Task NarrowBar_TheYaatColumnIsReachable_AfterScrolling()
    {
        await using Opened scope = await OpenAtAsync(NarrowBarWidth);
        EramBar bar = scope.Bar;
        EramMasterToolbar toolbar = scope.Toolbar;
        EramToolbarButton first = toolbar.Buttons.MinBy(button => LeftIn(bar, button))!;
        EramToolbarButton yaat = toolbar.Find(EramButtonType.YaatMenu)!;
        EramToolbarButton hide = toolbar.Find(EramButtonType.HideToolbar)!;
        double firstLeft = LeftIn(bar, first);
        Assert.True(LeftIn(bar, hide) + hide.Bounds.Width > bar.Bounds.Width);

        // The wheel over RANGE steps the range and leaves the bar where it is.
        double range = scope.Scope.RangeNm;
        scope.Wheel(EramButtonType.RangeView, 1);
        Assert.Equal(range - 1, scope.Scope.RangeNm);
        Assert.Equal(firstLeft, LeftIn(bar, first));

        // Anywhere else the wheel scrolls the bar a 25 DIP step a notch, and a sideways swipe does too.
        scope.WheelOverBar(new Vector(0, -1));
        Assert.Equal(firstLeft - DcbBar.WheelStep, LeftIn(bar, first));
        scope.WheelOverBar(new Vector(1, 0));
        Assert.Equal(firstLeft, LeftIn(bar, first));
        scope.WheelOverBar(new Vector(0, -1000));

        Assert.InRange(LeftIn(bar, yaat), 0, bar.Bounds.Width - yaat.Bounds.Width);
        Assert.InRange(LeftIn(bar, hide), 0, bar.Bounds.Width - hide.Bounds.Width);
        Assert.Equal(range - 1, scope.Scope.RangeNm);
        scope.Click(EramButtonType.YaatMenu);
        Assert.Equal(EramButtonType.YaatMenu, toolbar.OpenMenu);
    }

    [AvaloniaFact]
    public async Task NarrowBar_SidewaysSwipeOverRange_ScrollsTheBarByOneStep()
    {
        await using Opened scope = await OpenAtAsync(NarrowBarWidth);
        EramBar bar = scope.Bar;
        EramToolbarButton first = scope.Toolbar.Buttons.MinBy(button => LeftIn(bar, button))!;
        double firstLeft = LeftIn(bar, first);
        double range = scope.Scope.RangeNm;

        scope.WheelOver(EramButtonType.RangeView, new Vector(-1, 0));

        Assert.Equal(firstLeft - DcbBar.WheelStep, LeftIn(bar, first));
        Assert.Equal(range, scope.Scope.RangeNm);
    }

    [AvaloniaFact]
    public async Task NarrowBar_OpenMenu_ScrollsWithItsButton()
    {
        await using Opened scope = await OpenAtAsync(NarrowBarWidth);
        EramBar bar = scope.Bar;
        scope.WheelOverBar(new Vector(0, -1000));
        scope.Click(EramButtonType.YaatMenu);
        Border menu = scope.Toolbar.Expansion!;
        EramToolbarButton yaat = scope.Toolbar.Find(EramButtonType.YaatMenu)!;
        double menuLeft = LeftIn(bar, menu);
        double yaatLeft = LeftIn(bar, yaat);

        scope.WheelOverBar(new Vector(0, 1));

        Assert.Equal(yaatLeft + DcbBar.WheelStep, LeftIn(bar, yaat));
        Assert.Equal(menuLeft + DcbBar.WheelStep, LeftIn(bar, menu));
        Assert.Equal(EramButtonType.YaatMenu, scope.Toolbar.OpenMenu);

        // The scrolled menu still takes the pointer: its lowest button in view is the one under it.
        EramToolbarButton lowest = scope.Toolbar.MenuButtons.Where(button => InView(bar, button)).MaxBy(button => TopIn(bar, button))!;
        Point centre = lowest.TranslatePoint(new Point(lowest.Bounds.Width / 2, lowest.Bounds.Height / 2), scope.Window)!.Value;
        Assert.True((scope.Window.InputHitTest(centre) is Visual hit) && ((hit == lowest) || lowest.IsVisualAncestorOf(hit)));
    }

    private static double LeftIn(EramBar bar, Control control) => control.TranslatePoint(default, bar)!.Value.X;

    private static double TopIn(EramBar bar, Control control) => control.TranslatePoint(default, bar)!.Value.Y;

    private static bool InView(EramBar bar, Control control) =>
        (LeftIn(bar, control) >= 0) && ((LeftIn(bar, control) + control.Bounds.Width) <= bar.Bounds.Width);

    // YAAT-4058: ALT LIM, CRC's altitude limits panel.

    private static EramAltitudeLimitsPanel AltitudePanel(Opened scope) => Assert.IsType<EramAltitudeLimitsPanel>(scope.Toolbar.Expansion?.Child);

    /// <summary>Presses and releases the centre of <paramref name="target"/>, a control of the open panel, with <paramref name="button"/>.</summary>
    private static void ClickOn(Opened scope, Control target, MouseButton button = MouseButton.Left)
    {
        scope.Window.UpdateLayout();
        Point? centre = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), scope.Window);
        Assert.NotNull(centre);
        scope.Window.MouseDown(centre.Value, button);
        scope.Window.MouseUp(centre.Value, button);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
    }

    /// <summary>Starts an edit of <paramref name="row"/>'s input, types <paramref name="text"/> and presses Enter.</summary>
    private static void Enter(Opened scope, EramLimitRow row, string text)
    {
        ClickOn(scope, row.Input);
        scope.Window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
        scope.Press(Key.Enter);
    }

    [AvaloniaFact]
    public async Task AltLim_OpensItsPanelBesideIt_LeavingTheOtherButtonsShown_AndASecondPressClosesIt()
    {
        await using Opened scope = await OpenAsync();

        scope.Click(EramButtonType.AltitudeLimitsMenu);

        EramAltitudeLimitsPanel panel = AltitudePanel(scope);
        Assert.Equal(EramButtonType.AltitudeLimitsMenu, scope.Toolbar.OpenMenu);
        Assert.True(scope.Toolbar.Find(EramButtonType.AltitudeLimitsMenu)!.IsOn);
        Assert.All(scope.Toolbar.Buttons, button => Assert.False(button.IsSuppressed));
        Assert.False(panel.IsSplit);
        Assert.Equal(["ALTITUDE LIMITS"], panel.Rows.Select(row => row.LabelText));
        Assert.Equal("000B999", panel.Rows[0].Input.Text);

        scope.Click(EramButtonType.AltitudeLimitsMenu);

        AssertAllMenusClosed(scope.Toolbar);
        Assert.False(scope.Toolbar.Find(EramButtonType.AltitudeLimitsMenu)!.IsOn);
    }

    [AvaloniaFact]
    public async Task AltLim_ValueLine_ShowsTheLimits_OrXxxxxxxWhileTheyDiffer()
    {
        await using Opened scope = await OpenAsync();
        Assert.Equal(("ALT LIM", "000B999"), LinesOf(scope, EramButtonType.AltitudeLimitsMenu));

        scope.Scope.EramTargetAltitudeLimits = new EramAltitudeLimits(100, 230);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("ALT LIM", "XXXXXXX"), LinesOf(scope, EramButtonType.AltitudeLimitsMenu));

        scope.Scope.EramLdbAltitudeLimits = new EramAltitudeLimits(100, 230);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("ALT LIM", "100B230"), LinesOf(scope, EramButtonType.AltitudeLimitsMenu));
    }

    [AvaloniaFact]
    public async Task AltLim_EnterInTheCombinedInput_SetsBothBlocks()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.AltitudeLimitsMenu);
        EramLimitRow row = AltitudePanel(scope).Rows[0];

        ClickOn(scope, row.Input);
        Assert.True(row.Input.IsEditing);
        Assert.Equal("", row.Input.Text);
        scope.Window.KeyTextInput("100b230");
        Dispatcher.UIThread.RunJobs();
        scope.Press(Key.Enter);

        Assert.Equal(new EramAltitudeLimits(100, 230), scope.Scope.EramTargetAltitudeLimits);
        Assert.Equal(new EramAltitudeLimits(100, 230), scope.Scope.EramLdbAltitudeLimits);
        Assert.False(row.Input.IsEditing);
        Assert.Equal("100B230", row.Input.Text);
        Assert.False(scope.Scope.IsBarSpinnerLatched);
    }

    [AvaloniaFact]
    public async Task AltLim_SplitRowsSetOneBlockEach_AndCombiningIsRefusedWhileTheyDiffer()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.AltitudeLimitsMenu);
        EramAltitudeLimitsPanel panel = AltitudePanel(scope);

        ClickOn(scope, panel.Rows[0].Label);
        Assert.True(panel.IsSplit);
        Assert.Equal(["TARGETS", "LDBS"], panel.Rows.Select(row => row.LabelText));

        Enter(scope, panel.Rows[1], "50B180");
        Assert.Equal(EramAltitudeLimits.Default, scope.Scope.EramTargetAltitudeLimits);
        Assert.Equal(new EramAltitudeLimits(50, 180), scope.Scope.EramLdbAltitudeLimits);
        Assert.Equal("050B180", panel.Rows[1].Input.Text);

        ClickOn(scope, panel.Rows[0].Label);
        Assert.True(panel.IsSplit);

        Enter(scope, panel.Rows[0], "50B180");
        ClickOn(scope, panel.Rows[0].Label);
        Assert.False(panel.IsSplit);
    }

    [AvaloniaFact]
    public async Task AltLim_OpeningWhileTheBlocksDiffer_OpensSplit()
    {
        await using Opened scope = await OpenAsync();
        scope.Scope.EramTargetAltitudeLimits = new EramAltitudeLimits(100, 230);

        scope.Click(EramButtonType.AltitudeLimitsMenu);

        Assert.True(AltitudePanel(scope).IsSplit);
    }

    [AvaloniaFact]
    public async Task AltLim_ARefusedEntry_ShowsInvalid_AndKeepsTheEdit()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.AltitudeLimitsMenu);
        EramLimitRow row = AltitudePanel(scope).Rows[0];

        Enter(scope, row, "230B100");

        Assert.True(row.IsInvalidShown);
        Assert.True(row.Input.IsEditing);
        Assert.Equal("230B100", row.Input.Text);
        Assert.Equal(EramAltitudeLimits.Default, scope.Scope.EramTargetAltitudeLimits);
    }

    [AvaloniaFact]
    public async Task AltLim_EscCancelsOnlyTheEdit_AndTheNextEscClosesThePanel()
    {
        await using Opened scope = await OpenAsync();
        scope.FocusCanvas();
        scope.Click(EramButtonType.AltitudeLimitsMenu);
        EramLimitRow row = AltitudePanel(scope).Rows[0];
        ClickOn(scope, row.Input);
        scope.Window.KeyTextInput("1");
        Dispatcher.UIThread.RunJobs();

        scope.Press(Key.Escape);

        Assert.Equal(EramButtonType.AltitudeLimitsMenu, scope.Toolbar.OpenMenu);
        Assert.False(row.Input.IsEditing);
        Assert.Equal("000B999", row.Input.Text);
        Assert.False(scope.Scope.IsBarSpinnerLatched);

        scope.Press(Key.Escape);

        AssertAllMenusClosed(scope.Toolbar);
    }

    [AvaloniaFact]
    public async Task AltLim_AMiddlePressOnTheOtherRowMidEdit_HoldsEscOnlyWhileARowEdits()
    {
        await using Opened scope = await OpenAsync();
        scope.FocusCanvas();
        scope.Click(EramButtonType.AltitudeLimitsMenu);
        EramAltitudeLimitsPanel panel = AltitudePanel(scope);
        ClickOn(scope, panel.Rows[0].Label);
        ClickOn(scope, panel.Rows[0].Input);
        Assert.True(panel.Rows[0].Input.IsEditing);

        ClickOn(scope, panel.Rows[1].Input, MouseButton.Middle);

        bool editing = panel.Rows.Any(row => row.Input.IsEditing);
        Assert.Equal(editing, scope.Scope.IsBarSpinnerLatched);
        if (editing)
        {
            scope.Press(Key.Escape);
        }

        Assert.DoesNotContain(panel.Rows, row => row.Input.IsEditing);
        Assert.False(scope.Scope.IsBarSpinnerLatched);
        Assert.Equal(EramButtonType.AltitudeLimitsMenu, scope.Toolbar.OpenMenu);

        scope.Press(Key.Escape);

        AssertAllMenusClosed(scope.Toolbar);
    }

    [AvaloniaFact]
    public async Task AltLim_APrefSetLoad_RestoresTheLimits()
    {
        await using Opened scope = await OpenOnSector44Async(ScopeStoreFixture.Store(_root));
        scope.Scope.EramTargetAltitudeLimits = new EramAltitudeLimits(100, 230);
        scope.Scope.EramLdbAltitudeLimits = new EramAltitudeLimits(100, 230);
        scope.Main.RunScopeCommand(".scope pref saveas A");
        scope.Scope.EramTargetAltitudeLimits = EramAltitudeLimits.Default;
        scope.Scope.EramLdbAltitudeLimits = EramAltitudeLimits.Default;

        scope.Main.RunScopeCommand(".scope pref load A");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(new EramAltitudeLimits(100, 230), scope.Scope.EramTargetAltitudeLimits);
        Assert.Equal(new EramAltitudeLimits(100, 230), scope.Scope.EramLdbAltitudeLimits);
        Assert.Equal(("ALT LIM", "100B230"), LinesOf(scope, EramButtonType.AltitudeLimitsMenu));
    }

    // YAAT-4059: RADAR FILTER's toggles and CURSOR SIZE.

    [AvaloniaTheory]
    [InlineData(EramButtonType.AllLdbsFilter, EramRadarFilters.AllLdbs)]
    [InlineData(EramButtonType.PairedLdbsFilter, EramRadarFilters.PairedLdbs)]
    [InlineData(EramButtonType.UnpairedLdbsFilter, EramRadarFilters.UnpairedLdbs)]
    [InlineData(EramButtonType.PrimaryTargetFilter, EramRadarFilters.AllPrimary)]
    [InlineData(EramButtonType.NonModeCFilter, EramRadarFilters.NonModeC)]
    [InlineData(EramButtonType.SelectBeaconTargetFilter, EramRadarFilters.SelectBeacon)]
    public async Task RadarFilter_EachToggle_SetsItsFlagAndLights_AndASecondPressClearsIt(EramButtonType type, EramRadarFilters flag)
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.RadarFilterMenu);
        Assert.True(scope.Toolbar.Find(type)!.IsBuilt);
        Assert.False(scope.Toolbar.Find(type)!.IsOn);

        scope.Click(type);

        Assert.Equal(flag, scope.Scope.EramRadarFilters);
        Assert.True(scope.Toolbar.Find(type)!.IsOn);

        scope.Click(type, MouseButton.Middle);

        Assert.Equal(EramRadarFilters.None, scope.Scope.EramRadarFilters);
        Assert.False(scope.Toolbar.Find(type)!.IsOn);
    }

    [AvaloniaFact]
    public async Task RadarFilter_TogglesCombine_EachLitOnItsOwn()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.RadarFilterMenu);

        scope.Click(EramButtonType.PrimaryTargetFilter);
        scope.Click(EramButtonType.SelectBeaconTargetFilter);

        Assert.Equal(EramRadarFilters.AllPrimary | EramRadarFilters.SelectBeacon, scope.Scope.EramRadarFilters);
        Assert.True(scope.Toolbar.Find(EramButtonType.PrimaryTargetFilter)!.IsOn);
        Assert.True(scope.Toolbar.Find(EramButtonType.SelectBeaconTargetFilter)!.IsOn);
        Assert.False(scope.Toolbar.Find(EramButtonType.AllLdbsFilter)!.IsOn);
    }

    [AvaloniaFact]
    public async Task RadarFilter_PermEchoAndStrobeLines_AreDimmed_AndAPressChangesNothing()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.RadarFilterMenu);

        foreach (EramButtonType type in new[] { EramButtonType.PermanentEchoFilter, EramButtonType.EcmStrobeLinesFilter })
        {
            EramToolbarButton button = scope.Toolbar.Find(type)!;
            Assert.False(button.IsBuilt);
            Assert.False(button.IsHitTestVisible);
            scope.Click(type, MouseButton.Middle);
        }

        Assert.Equal(EramRadarFilters.None, scope.Scope.EramRadarFilters);
    }

    [AvaloniaFact]
    public async Task CursorSize_StepsOneToFive_ShowingTheSize_AndStopsAtEitherEnd()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.CursorMenu);
        Assert.Equal(EramButtonType.CursorMenu, scope.Toolbar.OpenMenu);
        Assert.Equal(("SIZE", "1"), LinesOf(scope, EramButtonType.CursorSize));

        for (int i = 0; i < 6; i++)
        {
            scope.Click(EramButtonType.CursorSize, MouseButton.Middle);
        }

        Assert.Equal(5, scope.Scope.EramCursorSize);
        Assert.Equal(("SIZE", "5"), LinesOf(scope, EramButtonType.CursorSize));

        scope.Click(EramButtonType.CursorSize, MouseButton.Left);
        Assert.Equal(4, scope.Scope.EramCursorSize);

        for (int i = 0; i < 6; i++)
        {
            scope.Click(EramButtonType.CursorSize, MouseButton.Left);
        }

        Assert.Equal(1, scope.Scope.EramCursorSize);
        Assert.Equal(("SIZE", "1"), LinesOf(scope, EramButtonType.CursorSize));
    }

    [AvaloniaFact]
    public async Task Cursor_SpeedAndVolume_AreDimmed()
    {
        await using Opened scope = await OpenAsync();
        scope.Click(EramButtonType.CursorMenu);

        foreach (EramButtonType type in new[] { EramButtonType.CursorSpeed, EramButtonType.AudioVolume })
        {
            EramToolbarButton button = scope.Toolbar.Find(type)!;
            Assert.False(button.IsBuilt);
            Assert.False(button.IsHitTestVisible);
        }
    }

    [AvaloniaFact]
    public async Task RadarFilterAndCursorSize_RideThePrefSet_LeftOutAtDefault()
    {
        await using Opened scope = await OpenOnSector44Async(ScopeStoreFixture.Store(_root));
        ScopePrefSet empty = scope.Scope.CapturePrefSet(null);
        Assert.Null(empty.EramRadarFilters);
        Assert.Null(empty.EramCursorSize);

        scope.Scope.EramRadarFilters = EramRadarFilters.AllPrimary | EramRadarFilters.SelectBeacon;
        scope.Scope.EramCursorSize = 3;
        scope.Main.RunScopeCommand(".scope pref saveas A");
        scope.Scope.EramRadarFilters = EramRadarFilters.None;
        scope.Scope.EramCursorSize = 1;

        scope.Main.RunScopeCommand(".scope pref load A");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(EramRadarFilters.AllPrimary | EramRadarFilters.SelectBeacon, scope.Scope.EramRadarFilters);
        Assert.Equal(3, scope.Scope.EramCursorSize);

        // A size the file holds out of 1 to 5 keeps the current one; a set without either loads the defaults.
        scope.Scope.ApplyPrefSet(scope.Scope.CapturePrefSet(null) with { EramCursorSize = 9 });
        Assert.Equal(3, scope.Scope.EramCursorSize);
        scope.Scope.ApplyPrefSet(empty);
        Assert.Equal(EramRadarFilters.None, scope.Scope.EramRadarFilters);
        Assert.Equal(1, scope.Scope.EramCursorSize);
    }

    [Fact]
    public void EveryButton_HasAnAction_ExactlyWhenItIsBuilt() =>
        Assert.All(Enum.GetValues<EramButtonType>(), type => Assert.Equal(type.IsBuilt(), EramBar.HasAction(type)));

    /// <summary>Asserts that no menu or submenu is open and no Master Toolbar button is hidden in place.</summary>
    private static void AssertAllMenusClosed(EramMasterToolbar toolbar)
    {
        Assert.Null(toolbar.OpenMenu);
        Assert.Null(toolbar.Expansion);
        Assert.All(toolbar.Buttons, button => Assert.False(button.IsSuppressed));
    }

    private static RowDefinition BarRow(ScopeHost host) => host.FindControl<Grid>("HostGrid")!.RowDefinitions[0];

    /// <summary>A Scope with the maps of <paramref name="starsIds"/>, under the ERAM profile, in a host wide enough for BRIGHT's menu.</summary>
    private static async Task<Opened> OpenAsync(params int[] starsIds)
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        if (starsIds.Length > 0)
        {
            LoadMaps(main, starsIds);
        }

        return Show(main, prefStore: null);
    }

    /// <summary>A Scope with STARS maps 2 and 10 and ZOA's real ERAM GeoMaps, under the ERAM profile, ZOAHI current.</summary>
    private static async Task<Opened> OpenWithGeoMapsAsync()
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        LoadGeoMaps(main, 2, 10);
        return Show(main, prefStore: null);
    }

    /// <summary>A Scope on ZOA's sector 44 (the ERAM profile) saving its pref sets in <paramref name="prefStore"/>.</summary>
    private static async Task<Opened> OpenOnSector44Async(ScopePrefSetStore prefStore)
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "C44", Sector44, 3, NoStarsDisplay: true));
        LoadMaps(main, 2, 10);
        return Show(main, prefStore);
    }

    /// <summary>A Scope on sector 44 with the pref sets A and B saved, B active, and its PREFSET menu open.</summary>
    private async Task<Opened> OpenPrefsetAsync()
    {
        Opened scope = await OpenOnSector44Async(ScopeStoreFixture.Store(_root));
        scope.Main.RunScopeCommand(".scope pref saveas A");
        scope.Main.RunScopeCommand(".scope pref saveas B");
        scope.Click(EramButtonType.PrefsetMenu);
        return scope;
    }

    /// <summary>The GeoMap menu's filter buttons, Filter1 first, in their number order.</summary>
    private static IEnumerable<EramButtonType> FilterTypes()
    {
        for (int n = 1; Enum.TryParse($"Filter{n}", out EramButtonType type); n++)
        {
            yield return type;
        }
    }

    /// <summary>Loads the Scope's map source with one map per STARS id, in the order given.</summary>
    private static void LoadMaps(MainViewModel main, params int[] starsIds) => LoadMaps(main, null, starsIds);

    /// <summary>Loads the Scope's map source with one map per STARS id, in the order given, and the map group <paramref name="group"/>.</summary>
    private static void LoadMaps(MainViewModel main, List<int?>? group, params int[] starsIds) =>
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(group, starsIds), null, null);

    /// <summary>Loads the Scope's map source with one map per STARS id, in the order given, and ZOA's real ERAM GeoMaps.</summary>
    private static void LoadGeoMaps(MainViewModel main, params int[] starsIds) =>
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(MapsDto(null, starsIds) with { EramGeoMaps = ScopeViewModelEramGeoMapTests.GeoMaps }, null, null);

    /// <summary>A facility with one map per STARS id, in the order given, and the map group <paramref name="group"/>.</summary>
    private static FacilityVideoMapsDto MapsDto(List<int?>? group, int[] starsIds) =>
        new(
            "ZOA",
            "NCT",
            [new StarsAreaDto("A", "Area A", 37.62, -122.38, 60, [])],
            [.. starsIds.Select(id => new VideoMapInfoDto($"m{id}", $"Map {id}", $"MAP{id}", [], "A", id, false, false))],
            (group is null) ? [] : [new MapGroupDto(group, [])]
        );

    private static (string, string) LinesOf(Opened scope, EramButtonType type) =>
        scope.Toolbar.Find(type) is { } button ? (button.Line1, button.Line2) : throw new InvalidOperationException($"No {type} button");

    /// <summary>A Scope under the ERAM profile in a host <paramref name="width"/> wide.</summary>
    private static async Task<Opened> OpenAtAsync(double width)
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        return Show(main, prefStore: null, width);
    }

    private static Opened Show(MainViewModel main, ScopePrefSetStore? prefStore) => Show(main, prefStore, WideWidth);

    private static Opened Show(MainViewModel main, ScopePrefSetStore? prefStore, double width)
    {
        var scope = new ScopeViewModel(main, prefStore, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        main.RunScopeCommand(".scope profile eram");
        var host = new ScopeHost { DataContext = scope };
        var window = new Window
        {
            Width = width,
            Height = 800,
            Content = host,
        };
        window.ShowAndRunLayout();
        return new Opened(main, scope, window, host);
    }

    /// <summary>An open ERAM Scope in its window, closed and disposed at the end of the test.</summary>
    private sealed class Opened(MainViewModel main, ScopeViewModel scope, Window window, ScopeHost host) : IAsyncDisposable
    {
        public MainViewModel Main { get; } = main;

        public ScopeViewModel Scope { get; } = scope;

        public ScopeHost Host { get; } = host;

        public Window Window => window;

        public EramBar Bar => Assert.Single(Host.GetVisualDescendants().OfType<EramBar>());

        public EramMasterToolbar Toolbar => Bar.Toolbar;

        /// <summary>Turns the wheel by <paramref name="delta"/> over the bar's bottom row near its left end, away from RANGE.</summary>
        public void WheelOverBar(Vector delta)
        {
            window.UpdateLayout();
            Point? at = Bar.TranslatePoint(new Point(40, Bar.Bounds.Height * 3 / 4), window);
            Assert.NotNull(at);
            window.MouseWheel(at.Value, delta);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        /// <summary>Presses an empty corner of the Scope's canvas, which takes the keyboard focus and hits no track.</summary>
        public void FocusCanvas()
        {
            Point? corner = Host.ScopeView.Canvas.TranslatePoint(new Point(5, Host.ScopeView.Canvas.Bounds.Height - 5), window);
            Assert.NotNull(corner);
            window.MouseDown(corner.Value, MouseButton.Left);
            window.MouseUp(corner.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        /// <summary>Presses and releases <paramref name="key"/> on the window, as the keyboard does.</summary>
        public void Press(Key key)
        {
            window.DispatchKey(key);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        /// <summary>Presses and releases the centre of the shown button of <paramref name="type"/> with <paramref name="button"/>.</summary>
        public void Click(EramButtonType type, MouseButton button = MouseButton.Left)
        {
            window.UpdateLayout();
            Click(Toolbar.Find(type) ?? throw new InvalidOperationException($"No {type} button is shown"), button);
        }

        /// <summary>
        /// Turns the wheel <paramref name="steps"/> notches up (negative for down) over the shown button of
        /// <paramref name="type"/>.
        /// </summary>
        public void Wheel(EramButtonType type, int steps) => WheelOver(type, new Vector(0, steps));

        /// <summary>Turns the wheel by <paramref name="delta"/> over the shown button of <paramref name="type"/>.</summary>
        public void WheelOver(EramButtonType type, Vector delta)
        {
            window.UpdateLayout();
            EramToolbarButton target = Toolbar.Find(type) ?? throw new InvalidOperationException($"No {type} button is shown");
            Point? centre = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
            Assert.NotNull(centre);
            window.MouseWheel(centre.Value, delta);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Presses and releases the centre of <paramref name="target"/> with <paramref name="button"/>.</summary>
        public void Click(EramToolbarButton target, MouseButton button = MouseButton.Left)
        {
            window.UpdateLayout();
            Point? centre = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
            Assert.NotNull(centre);
            window.MouseDown(centre.Value, button);
            window.MouseUp(centre.Value, button);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        public ValueTask DisposeAsync()
        {
            window.Close();
            Scope.Dispose();
            Dispatcher.UIThread.RunJobs();
            return ValueTask.CompletedTask;
        }
    }
}
