using Xunit;
using Yaat.Client.Views.Scope.Toolbar.Eram;

namespace Yaat.Client.Tests.Views.Scope.Toolbar;

/// <summary>
/// The ERAM Master Toolbar's menus as tables: each fixed menu's buttons where CRC's menu file adds them, GeoMap's filters
/// and PREFSET's items laid out from what the Scope holds, each submenu button's lines and kind, and the buttons YAAT drives.
/// </summary>
public class EramMenusTests
{
    private static readonly (EramButtonType Type, int Row, int Column)[] RadarFilter =
    [
        (EramButtonType.AllLdbsFilter, 0, 0),
        (EramButtonType.SelectBeaconTargetFilter, 1, 0),
        (EramButtonType.PairedLdbsFilter, 0, 1),
        (EramButtonType.PermanentEchoFilter, 1, 1),
        (EramButtonType.UnpairedLdbsFilter, 0, 2),
        (EramButtonType.EcmStrobeLinesFilter, 1, 2),
        (EramButtonType.PrimaryTargetFilter, 0, 3),
        (EramButtonType.HistoryFilter, 1, 3),
        (EramButtonType.NonModeCFilter, 0, 4),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] AtcTools =
    [
        (EramButtonType.CrrFix, 0, 0),
        (EramButtonType.SpeedAdvisory, 1, 1),
        (EramButtonType.WeatherMenu, 0, 2),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] Weather =
    [
        (EramButtonType.NexradStrata, 0, 0),
        (EramButtonType.NexradIntensity, 0, 1),
        (EramButtonType.LowIntensityWeather, 1, 0),
        (EramButtonType.MediumIntensityWeather, 1, 1),
        (EramButtonType.HighIntensityWeather, 1, 2),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] Brightness =
    [
        (EramButtonType.MapBrightnessMenu, 0, 0),
        (EramButtonType.BacklightBrightness, 1, 0),
        (EramButtonType.CpdlcBrightnessMenu, 0, 1),
        (EramButtonType.ButtonBrightness, 1, 1),
        (EramButtonType.BackgroundBrightness, 0, 2),
        (EramButtonType.BorderBrightness, 1, 2),
        (EramButtonType.CursorBrightness, 0, 3),
        (EramButtonType.ToolbarBrightness, 1, 3),
        (EramButtonType.TextBrightness, 0, 4),
        (EramButtonType.ToolbarBorderBrightness, 1, 4),
        (EramButtonType.PairedTargetBrightness, 0, 5),
        (EramButtonType.SdBorderBrightness, 1, 5),
        (EramButtonType.UnpairedTargetBrightness, 0, 6),
        (EramButtonType.FdbBrightness, 1, 6),
        (EramButtonType.PairedTargetHistoryBrightness, 0, 7),
        (EramButtonType.FdbPortalBrightness, 1, 7),
        (EramButtonType.UnpairedTargetHistoryBrightness, 0, 8),
        (EramButtonType.SatCommBrightness, 1, 8),
        (EramButtonType.LdbBrightness, 0, 9),
        (EramButtonType.FdbOnFrequencyBrightness, 1, 9),
        (EramButtonType.SelectLdbBrightness, 0, 10),
        (EramButtonType.FdbLine4Brightness, 1, 10),
        (EramButtonType.WeatherBrightness, 0, 11),
        (EramButtonType.DwellBrightness, 1, 11),
        (EramButtonType.NexradBrightness, 0, 12),
        (EramButtonType.FdbPortalFenceBrightness, 1, 12),
        (EramButtonType.FelIndicatorBrightness, 1, 13),
        (EramButtonType.OutageBrightness, 1, 14),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] FontSize =
    [
        (EramButtonType.Fdb4thLineFontSize, 0, 0),
        (EramButtonType.RdbFontSize, 1, 0),
        (EramButtonType.FdbFontSize, 0, 1),
        (EramButtonType.LdbFontSize, 1, 1),
        (EramButtonType.FdbPortalFontSize, 0, 2),
        (EramButtonType.OutageFontSize, 1, 2),
        (EramButtonType.ToolbarFontSize, 0, 3),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] DbFields =
    [
        (EramButtonType.NonRvsmIndicatorDisplay, 0, 0),
        (EramButtonType.NonAdsbIndicatorDisplay, 1, 0),
        (EramButtonType.VriOverride, 0, 1),
        (EramButtonType.NonAdsbBrightness, 1, 1),
        (EramButtonType.BeaconCodeDisplayOverride, 0, 2),
        (EramButtonType.SatCommDisplay, 1, 2),
        (EramButtonType.SpeedDisplayOverride, 0, 3),
        (EramButtonType.TfmRerouteIndicatorDisplay, 1, 3),
        (EramButtonType.DestinationDisplay, 0, 4),
        (EramButtonType.CrrRdbDisplay, 1, 4),
        (EramButtonType.AircraftDataDisplay, 0, 5),
        (EramButtonType.StaRdbDisplay, 1, 5),
        (EramButtonType.FdbLeaderLength, 0, 6),
        (EramButtonType.DelayRdbDisplay, 1, 6),
        (EramButtonType.BcastFlidDisplay, 0, 7),
        (EramButtonType.DelayFormatOverride, 1, 7),
        (EramButtonType.FdbPortalFenceDisplay, 0, 8),
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] Views =
    [
        (EramButtonType.AsView, 0, 0),
        (EramButtonType.DepartureView, 1, 0),
        (EramButtonType.AhiView, 0, 1),
        (EramButtonType.FlightEventView, 1, 1),
        (EramButtonType.CfrView, 0, 2),
        (EramButtonType.GroupSupView, 1, 2),
        (EramButtonType.CodeView, 0, 3),
        (EramButtonType.HoldViewView, 1, 3),
        (EramButtonType.CaView, 0, 4),
        (EramButtonType.InboundView, 1, 4),
        (EramButtonType.SavedAdvisoriesView, 0, 5),
        (EramButtonType.MrpView, 1, 5),
        (EramButtonType.MessageHistoryView, 0, 6),
        (EramButtonType.SaaFilterView, 1, 6),
        (EramButtonType.MessageOutView, 0, 7),
        (EramButtonType.DcrdView, 1, 7),
        (EramButtonType.TocSettingsView, 0, 8),
        (EramButtonType.WxView, 1, 8),
        (EramButtonType.CrrView, 0, 9),
    ];

    private static readonly EramButtonType[] Live =
    [
        EramButtonType.AtcToolsMenu,
        EramButtonType.RangeView,
        EramButtonType.BrightnessMenu,
        EramButtonType.FontSizeMenu,
        EramButtonType.DbFieldsMenu,
        EramButtonType.VectorLength,
        EramButtonType.ViewsMenu,
        EramButtonType.CheckListsMenu,
        EramButtonType.GeomapMenu,
        EramButtonType.RadarFilterMenu,
        EramButtonType.AltitudeLimitsMenu,
        EramButtonType.PrefsetMenu,
        EramButtonType.HideToolbar,
        EramButtonType.ShowToolbar,
        EramButtonType.CrrView,
        EramButtonType.CaView,
        EramButtonType.WxView,
        EramButtonType.AsView,
        EramButtonType.CodeView,
        EramButtonType.WeatherMenu,
        EramButtonType.NexradIntensity,
        EramButtonType.PairedTargetBrightness,
        EramButtonType.UnpairedTargetBrightness,
        EramButtonType.PairedTargetHistoryBrightness,
        EramButtonType.UnpairedTargetHistoryBrightness,
        EramButtonType.FdbBrightness,
        EramButtonType.FdbLine4Brightness,
        EramButtonType.DwellBrightness,
        EramButtonType.TextBrightness,
        EramButtonType.BacklightBrightness,
        EramButtonType.ButtonBrightness,
        EramButtonType.BackgroundBrightness,
        EramButtonType.BorderBrightness,
        EramButtonType.CursorBrightness,
        EramButtonType.ToolbarBrightness,
        EramButtonType.ToolbarBorderBrightness,
        EramButtonType.SdBorderBrightness,
        EramButtonType.FdbPortalBrightness,
        EramButtonType.SatCommBrightness,
        EramButtonType.LdbBrightness,
        EramButtonType.FdbOnFrequencyBrightness,
        EramButtonType.SelectLdbBrightness,
        EramButtonType.WeatherBrightness,
        EramButtonType.NexradBrightness,
        EramButtonType.FdbPortalFenceBrightness,
        EramButtonType.FelIndicatorBrightness,
        EramButtonType.OutageBrightness,
        EramButtonType.MapBrightnessMenu,
        .. Enumerable.Range(0, 40).Select(i => EramButtonType.MapBcg1 + i),
        EramButtonType.FdbFontSize,
        EramButtonType.RdbFontSize,
        EramButtonType.LdbFontSize,
        EramButtonType.Fdb4thLineFontSize,
        EramButtonType.DestinationDisplay,
        EramButtonType.AircraftDataDisplay,
        EramButtonType.SatCommDisplay,
        EramButtonType.HistoryFilter,
        .. Enumerable.Range(0, EramMenus.MaxPagedEntries).Select(i => EramButtonType.Filter1 + i),
        EramButtonType.PrefsetSet,
        EramButtonType.PrefsetSave,
        EramButtonType.PrefsetSaveAs,
        EramButtonType.PrefsetRename,
        EramButtonType.PrefsetDelete,
        .. Enumerable
            .Range((int)EramButtonType.YaatMenu, (int)EramButtonType.YaatBriteLens - (int)EramButtonType.YaatMenu + 1)
            .Select(i => (EramButtonType)i),
        EramButtonType.PosCheck,
        EramButtonType.EmergCheck,
        EramButtonType.CursorMenu,
        EramButtonType.CursorSize,
        EramButtonType.AllLdbsFilter,
        EramButtonType.PairedLdbsFilter,
        EramButtonType.UnpairedLdbsFilter,
        EramButtonType.PrimaryTargetFilter,
        EramButtonType.NonModeCFilter,
        EramButtonType.SelectBeaconTargetFilter,
    ];

    private static readonly (EramButtonType Type, int Row, int Column)[] Yaat =
    [
        (EramButtonType.YaatProfileMenu, 0, 0),
        (EramButtonType.YaatOthers, 1, 0),
        (EramButtonType.YaatAuto, 0, 1),
        (EramButtonType.YaatToolsMenu, 1, 1),
        (EramButtonType.YaatTdm, 0, 2),
        (EramButtonType.YaatMva, 1, 2),
        (EramButtonType.YaatDisplayMenu, 0, 3),
        (EramButtonType.YaatDbMenu, 1, 3),
        (EramButtonType.YaatViewsMenu, 0, 4),
        (EramButtonType.YaatLensMenu, 1, 4),
        (EramButtonType.YaatBriteMenu, 0, 5),
        (EramButtonType.YaatDatablockMenu, 1, 5),
    ];

    [Fact]
    public void RadarFilter_IsCrcsTable() => Assert.Equal(RadarFilter, Cells(EramMenus.RadarFilter));

    [Fact]
    public void Cursor_IsCrcsTableAndLabels()
    {
        Assert.Equal(
            [(EramButtonType.CursorSpeed, 0, 0), (EramButtonType.CursorSize, 0, 1), (EramButtonType.AudioVolume, 0, 2)],
            Cells(EramMenus.Cursor)
        );
        Assert.Equal([("SPEED", "1"), ("SIZE", ""), ("VOLUME", "5")], EramMenus.Cursor.Select(b => b.Lines));
    }

    [Fact]
    public void AtcTools_IsCrcsTable() => Assert.Equal(AtcTools, Cells(EramMenus.AtcTools));

    [Fact]
    public void Weather_IsCrcsTableAndLabels()
    {
        Assert.Equal(Weather, Cells(EramMenus.Weather));
        Assert.Equal([("NX 000", "600"), ("NX LVL", ""), ("WX1", ""), ("WX2", ""), ("WX3", "")], EramMenus.Weather.Select(b => b.Lines));
    }

    [Fact]
    public void Brightness_IsCrcsTable() => Assert.Equal(Brightness, Cells(EramMenus.Brightness));

    [Fact]
    public void FontSize_IsCrcsTable() => Assert.Equal(FontSize, Cells(EramMenus.FontSize));

    [Fact]
    public void DbFields_IsCrcsTable() => Assert.Equal(DbFields, Cells(EramMenus.DbFields));

    [Fact]
    public void Views_IsCrcsTable() => Assert.Equal(Views, Cells(EramMenus.Views));

    [Fact]
    public void CheckLists_IsCrcsTable()
    {
        Assert.Equal([(EramButtonType.PosCheck, 0, 0), (EramButtonType.EmergCheck, 0, 1)], Cells(EramMenus.CheckLists));
        Assert.Equal([("POS", "CHECK"), ("EMERG", "CHECK")], EramMenus.CheckLists.Select(b => b.Lines));
    }

    [Fact]
    public void MapBrightness_HoldsMapAAndMapB_WhereCrcsFirstTwoBcgsSit()
    {
        Assert.Equal([(EramButtonType.MapBcg1, 0, 0), (EramButtonType.MapBcg2, 0, 1)], Cells(EramMenus.MapBrightness));
        Assert.Equal([("MAP", "A"), ("MAP", "B")], EramMenus.MapBrightness.Select(b => b.Lines));
    }

    [Theory]
    [InlineData(EramButtonType.AtcToolsMenu)]
    [InlineData(EramButtonType.WeatherMenu)]
    [InlineData(EramButtonType.BrightnessMenu)]
    [InlineData(EramButtonType.FontSizeMenu)]
    [InlineData(EramButtonType.DbFieldsMenu)]
    [InlineData(EramButtonType.ViewsMenu)]
    [InlineData(EramButtonType.CheckListsMenu)]
    [InlineData(EramButtonType.RadarFilterMenu)]
    [InlineData(EramButtonType.CursorMenu)]
    [InlineData(EramButtonType.YaatMenu)]
    [InlineData(EramButtonType.YaatProfileMenu)]
    [InlineData(EramButtonType.YaatDatablockMenu)]
    [InlineData(EramButtonType.YaatToolsMenu)]
    [InlineData(EramButtonType.YaatDisplayMenu)]
    [InlineData(EramButtonType.YaatDbMenu)]
    [InlineData(EramButtonType.YaatViewsMenu)]
    [InlineData(EramButtonType.YaatLensMenu)]
    [InlineData(EramButtonType.YaatBriteMenu)]
    public void Fixed_NamesEachFixedMenu(EramButtonType menu) => Assert.NotNull(EramMenus.Fixed(menu));

    [Theory]
    [InlineData(EramButtonType.GeomapMenu)]
    [InlineData(EramButtonType.PrefsetMenu)]
    [InlineData(EramButtonType.MapBrightnessMenu)]
    [InlineData(EramButtonType.CpdlcBrightnessMenu)]
    [InlineData(EramButtonType.RangeView)]
    public void Fixed_IsNull_ForAMenuWithNoFixedTable(EramButtonType menu) => Assert.Null(EramMenus.Fixed(menu));

    [Fact]
    public void Geomap_LaysItsFiltersOutAsCrcsGeomapMenu()
    {
        (int, string)[] maps = [.. Enumerable.Range(1, 25).Select(i => (i, $"M{i}"))];

        IReadOnlyList<EramMenuButton> menu = EramMenus.Geomap(maps, altPage: false);
        IReadOnlyList<EramMenuButton> alt = EramMenus.Geomap(maps, altPage: true);

        Assert.Equal(20, menu.Count);
        Assert.Equal((EramButtonType.Filter1, 0, 0), Cell(menu[0]));
        Assert.Equal((EramButtonType.Filter10, 0, 9), Cell(menu[9]));
        Assert.Equal((EramButtonType.Filter11, 1, 0), Cell(menu[10]));
        Assert.Equal((EramButtonType.Filter20, 1, 9), Cell(menu[19]));
        Assert.Equal(5, alt.Count);
        Assert.Equal((EramButtonType.Filter21, 0, 0), Cell(alt[0]));
        Assert.Equal(("21", "M21"), alt[0].Lines);
        Assert.Equal("21", alt[0].Key);
        Assert.Equal(("1", "M1"), menu[0].Lines);
        Assert.Equal("1", menu[0].Key);
    }

    [Fact]
    public void Geomap_StopsAtCrcsFortyFilters()
    {
        (int, string)[] maps = [.. Enumerable.Range(1, 45).Select(i => (i, ""))];

        IReadOnlyList<EramMenuButton> menu = EramMenus.Geomap(maps, altPage: true);

        Assert.Equal(20, menu.Count);
        Assert.Equal((EramButtonType.Filter40, 1, 9), Cell(menu[^1]));
    }

    [Fact]
    public void GeomapFilters_ShowsFilters1To20_ThenWithAltHeld21To40_InTheSameCells()
    {
        (string, string)[] filters = [.. Enumerable.Range(1, 40).Select(i => ($"F{i}", ""))];

        IReadOnlyList<EramMenuButton> page1 = EramMenus.GeomapFilters(filters, altPage: false);
        IReadOnlyList<EramMenuButton> page2 = EramMenus.GeomapFilters(filters, altPage: true);

        Assert.Equal(Enumerable.Range(0, 20).Select(i => (EramButtonType.Filter1 + i, (i / 10) % 2, i % 10)), Cells(page1));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (EramButtonType.Filter21 + i, (i / 10) % 2, i % 10)), Cells(page2));
        Assert.Equal(("F1", ""), page1[0].Lines);
        Assert.Equal(("F21", ""), page2[0].Lines);
    }

    [Fact]
    public void MapBrightnessBcgs_ShowsBcgs1To20_ThenWithAltHeld21To40_LabelledByTheBcgMenu()
    {
        string[] labels = [.. Enumerable.Range(1, 40).Select(i => (i == 22) ? "" : $"B{i}")];

        IReadOnlyList<EramMenuButton> page1 = EramMenus.MapBrightnessBcgs(labels, altPage: false);
        IReadOnlyList<EramMenuButton> page2 = EramMenus.MapBrightnessBcgs(labels, altPage: true);

        Assert.Equal(Enumerable.Range(0, 20).Select(i => (EramButtonType.MapBcg1 + i, (i / 10) % 2, i % 10)), Cells(page1));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (EramButtonType.MapBcg1 + 20 + i, (i / 10) % 2, i % 10)), Cells(page2));
        Assert.Equal(labels.Take(20).Select(label => (label, "")), page1.Select(b => b.Lines));
        Assert.Equal(labels.Skip(20).Select(label => (label, "")), page2.Select(b => b.Lines));
        Assert.Equal(("", ""), page2[1].Lines);
    }

    [Fact]
    public void MapBrightnessBcgs_ShortList_GivesOneCellPerEntry_AndPastFortyIsIgnored()
    {
        Assert.Equal(3, EramMenus.MapBrightnessBcgs(["A", "B", "C"], altPage: false).Count);
        Assert.Empty(EramMenus.MapBrightnessBcgs(["A", "B", "C"], altPage: true));
        Assert.Equal(20, EramMenus.MapBrightnessBcgs([.. Enumerable.Range(1, 45).Select(i => $"B{i}")], altPage: true).Count);
    }

    [Fact]
    public void Prefset_ListsTheSetsThenSaveSaveAsRenameAndDelete_TwoToAColumn()
    {
        IReadOnlyList<EramMenuButton> menu = EramMenus.Prefset(["DAY", "NIGHT SHIFT B"]);

        Assert.Equal(
            [
                (EramButtonType.PrefsetSet, 0, 0),
                (EramButtonType.PrefsetSet, 1, 0),
                (EramButtonType.PrefsetSave, 0, 1),
                (EramButtonType.PrefsetSaveAs, 1, 1),
                (EramButtonType.PrefsetRename, 0, 2),
                (EramButtonType.PrefsetDelete, 1, 2),
            ],
            Cells(menu)
        );
        Assert.Equal(("DAY", ""), menu[0].Lines);
        Assert.Equal(("NIGHT", "SHIFT B"), menu[1].Lines);
        Assert.Equal(["DAY", "NIGHT SHIFT B"], menu.Take(2).Select(b => b.Key));
    }

    [Theory]
    [InlineData(EramButtonType.PairedTargetHistoryBrightness, "PR HST", "")]
    [InlineData(EramButtonType.MapBrightnessMenu, "MAP", "BRIGHT")]
    [InlineData(EramButtonType.WeatherMenu, "WX", "")]
    [InlineData(EramButtonType.CaView, "CONFLCT", "ALERT")]
    [InlineData(EramButtonType.HistoryFilter, "HISTORY", "")]
    [InlineData(EramButtonType.AircraftDataDisplay, "TYPE", "")]
    [InlineData(EramButtonType.FdbFontSize, "FDB", "")]
    [InlineData(EramButtonType.PrefsetSaveAs, "SAVE", "AS")]
    public void SubmenuButtons_HaveCrcsTwoLines(EramButtonType type, string line1, string line2) => Assert.Equal((line1, line2), type.Lines());

    [Fact]
    public void Lines_CoversEveryButton() => Assert.All(Enum.GetValues<EramButtonType>(), type => type.Lines());

    [Theory]
    [InlineData(EramButtonType.MapBrightnessMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.CpdlcBrightnessMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.WeatherMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.NexradStrata, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.NexradIntensity, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.FdbBrightness, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.DwellBrightness, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.MapBcg1, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.NonAdsbBrightness, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.FdbFontSize, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.HistoryFilter, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.FdbLeaderLength, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.CursorSpeed, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.CursorSize, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.AudioVolume, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.NonModeCFilter, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.SelectBeaconTargetFilter, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.AllLdbsFilter, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.DestinationDisplay, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.CrrView, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.Filter1, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.VriOverride, EramButtonKind.Command)]
    [InlineData(EramButtonType.PrefsetSet, EramButtonKind.Command)]
    [InlineData(EramButtonType.PrefsetDelete, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatProfileMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatToolsMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatDisplayMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatDbMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatViewsMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatLensMenu, EramButtonKind.Menu)]
    [InlineData(EramButtonType.YaatOthers, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatAuto, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatTdm, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.YaatMva, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.YaatToolSize, EramButtonKind.IncDec)]
    [InlineData(EramButtonType.YaatToolJRing, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.YaatDbAtpaAlertCones, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.YaatLensCheckIn, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.PosCheck, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.EmergCheck, EramButtonKind.Toggle)]
    [InlineData(EramButtonType.HideToolbar, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatProfileMixed, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatDisplayDcnf, EramButtonKind.Command)]
    [InlineData(EramButtonType.YaatDisplayOffCntr, EramButtonKind.Command)]
    public void SubmenuButtons_HaveCrcsKind(EramButtonType type, EramButtonKind kind) => Assert.Equal(kind, type.Kind());

    [Fact]
    public void IsBuilt_IsTrueExactlyForTheLiveButtons()
    {
        EramButtonType[] built = [.. Enum.GetValues<EramButtonType>().Where(type => type.IsBuilt()).OrderBy(type => type)];

        Assert.Equal([.. Live.OrderBy(type => type)], built);
    }

    /// <summary>Each YAAT button's classic counterpart's kind: a menu opens, a command commands, SIZE steps, a toggle toggles.</summary>
    private static readonly Dictionary<EramButtonType, EramButtonKind> YaatKinds = new()
    {
        [EramButtonType.YaatMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatProfileMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatDatablockMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatToolsMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatDisplayMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatDbMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatViewsMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatLensMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatBriteMenu] = EramButtonKind.Menu,
        [EramButtonType.YaatOthers] = EramButtonKind.Command,
        [EramButtonType.YaatAuto] = EramButtonKind.Command,
        [EramButtonType.YaatProfileStars] = EramButtonKind.Command,
        [EramButtonType.YaatProfileEram] = EramButtonKind.Command,
        [EramButtonType.YaatProfileMixed] = EramButtonKind.Command,
        [EramButtonType.YaatDatablockDefault] = EramButtonKind.Command,
        [EramButtonType.YaatDatablockEuroScope] = EramButtonKind.Command,
        [EramButtonType.YaatDisplayDcnf] = EramButtonKind.Command,
        [EramButtonType.YaatDisplayOffCntr] = EramButtonKind.Command,
        [EramButtonType.YaatToolSize] = EramButtonKind.IncDec,
        [EramButtonType.YaatTdm] = EramButtonKind.Toggle,
        [EramButtonType.YaatMva] = EramButtonKind.Toggle,
        [EramButtonType.YaatToolJRing] = EramButtonKind.Toggle,
        [EramButtonType.YaatToolCone] = EramButtonKind.Toggle,
        [EramButtonType.YaatToolDri5] = EramButtonKind.Toggle,
        [EramButtonType.YaatToolDri3] = EramButtonKind.Toggle,
        [EramButtonType.YaatDisplayFix] = EramButtonKind.Toggle,
        [EramButtonType.YaatDisplayLock] = EramButtonKind.Toggle,
        [EramButtonType.YaatDbDwell] = EramButtonKind.Toggle,
        [EramButtonType.YaatDbAtpa] = EramButtonKind.Toggle,
        [EramButtonType.YaatDbAtpaAlertCones] = EramButtonKind.Toggle,
        [EramButtonType.YaatDbAtpaMonitorCones] = EramButtonKind.Toggle,
        [EramButtonType.YaatDbCaRing] = EramButtonKind.Toggle,
        [EramButtonType.YaatViewSsa] = EramButtonKind.Toggle,
        [EramButtonType.YaatViewRpoQueue] = EramButtonKind.Toggle,
        [EramButtonType.YaatLensOn] = EramButtonKind.Toggle,
        [EramButtonType.YaatLensPath] = EramButtonKind.Toggle,
        [EramButtonType.YaatLensQueue] = EramButtonKind.Toggle,
        [EramButtonType.YaatLensCheckIn] = EramButtonKind.Toggle,
        [EramButtonType.YaatBriteAlerts] = EramButtonKind.IncDec,
        [EramButtonType.YaatBriteTools] = EramButtonKind.IncDec,
        [EramButtonType.YaatBriteLens] = EramButtonKind.IncDec,
    };

    [Fact]
    public void EveryYaatButton_HasItsClassicCounterpartsKind()
    {
        EramButtonType[] range =
        [
            .. Enum.GetValues<EramButtonType>().Where(type => type is >= EramButtonType.YaatMenu and <= EramButtonType.YaatBriteLens),
        ];

        Assert.Equal(range.Order(), YaatKinds.Keys.Order());
        Assert.All(range, type => Assert.Equal(YaatKinds[type], type.Kind()));
    }

    [Fact]
    public void Yaat_IsTheMocksTable() => Assert.Equal(Yaat, Cells(EramMenus.Yaat));

    [Fact]
    public void YaatDb_HoldsExactlyDwellAtpaDistAlertConesMonitorConesAndCaRing_ColumnByColumn() =>
        Assert.Equal(
            [
                (EramButtonType.YaatDbDwell, 0, 0),
                (EramButtonType.YaatDbAtpa, 1, 0),
                (EramButtonType.YaatDbAtpaAlertCones, 0, 1),
                (EramButtonType.YaatDbAtpaMonitorCones, 1, 1),
                (EramButtonType.YaatDbCaRing, 0, 2),
            ],
            Cells(EramMenus.YaatDb)
        );

    [Fact]
    public void YaatViews_HoldsExactlySsaAndRpoQueue() =>
        Assert.Equal([(EramButtonType.YaatViewSsa, 0, 0), (EramButtonType.YaatViewRpoQueue, 1, 0)], Cells(EramMenus.YaatViews));

    [Fact]
    public void YaatDisplay_HoldsExactlyFixLockDcnfAndOffCntr() =>
        Assert.Equal(
            [
                (EramButtonType.YaatDisplayFix, 0, 0),
                (EramButtonType.YaatDisplayLock, 1, 0),
                (EramButtonType.YaatDisplayDcnf, 0, 1),
                (EramButtonType.YaatDisplayOffCntr, 1, 1),
            ],
            Cells(EramMenus.YaatDisplay)
        );

    [Fact]
    public void YaatBrite_HoldsExactlyAlertsToolsAndLens_ColumnByColumn() =>
        Assert.Equal(
            [(EramButtonType.YaatBriteAlerts, 0, 0), (EramButtonType.YaatBriteTools, 1, 0), (EramButtonType.YaatBriteLens, 0, 1)],
            Cells(EramMenus.YaatBrite)
        );

    [Theory]
    [InlineData(EramButtonType.YaatBriteMenu, "BRITE", "")]
    [InlineData(EramButtonType.YaatBriteAlerts, "ALERTS", "")]
    [InlineData(EramButtonType.YaatBriteTools, "TOOLS", "")]
    [InlineData(EramButtonType.YaatBriteLens, "LENS", "")]
    public void BriteButtons_HaveTheirLines(EramButtonType type, string line1, string line2) => Assert.Equal((line1, line2), type.Lines());

    [Fact]
    public void YaatToolsLensAndProfile_HoldTheClassicTraysInOrder()
    {
        Assert.Equal(
            [
                (EramButtonType.YaatToolJRing, 0, 0),
                (EramButtonType.YaatToolCone, 1, 0),
                (EramButtonType.YaatToolDri5, 0, 1),
                (EramButtonType.YaatToolDri3, 1, 1),
                (EramButtonType.YaatToolSize, 0, 2),
            ],
            Cells(EramMenus.YaatTools)
        );
        Assert.Equal(
            [
                (EramButtonType.YaatLensOn, 0, 0),
                (EramButtonType.YaatLensPath, 1, 0),
                (EramButtonType.YaatLensQueue, 0, 1),
                (EramButtonType.YaatLensCheckIn, 1, 1),
            ],
            Cells(EramMenus.YaatLens)
        );
        Assert.Equal(
            [(EramButtonType.YaatProfileStars, 0, 0), (EramButtonType.YaatProfileEram, 1, 0), (EramButtonType.YaatProfileMixed, 0, 1)],
            Cells(EramMenus.YaatProfile)
        );
        Assert.Equal([(EramButtonType.YaatDatablockDefault, 0, 0), (EramButtonType.YaatDatablockEuroScope, 1, 0)], Cells(EramMenus.YaatDatablock));
    }

    [Fact]
    public void YaatTables_HoldNoneOfTheEntriesEramAlreadyHas()
    {
        IReadOnlyList<EramMenuButton>[] tables =
        [
            EramMenus.Yaat,
            EramMenus.YaatProfile,
            EramMenus.YaatDatablock,
            EramMenus.YaatTools,
            EramMenus.YaatDisplay,
            EramMenus.YaatDb,
            EramMenus.YaatViews,
            EramMenus.YaatLens,
            EramMenus.YaatBrite,
        ];
        string[] labels = [.. tables.SelectMany(t => t).Select(b => $"{b.Lines.Line1} {b.Lines.Line2}".Trim())];

        Assert.NotEmpty(labels);
        Assert.All(["4TH LINE", "CHAR", "WX", "LA/CA/MCI", "CRR"], dropped => Assert.DoesNotContain(dropped, labels));
        Assert.All(tables.SelectMany(t => t), b => Assert.InRange(b.Type, EramButtonType.YaatMenu, EramButtonType.YaatBriteLens));
    }

    private static (EramButtonType Type, int Row, int Column) Cell(EramMenuButton button) => (button.Type, button.Row, button.Column);

    private static (EramButtonType Type, int Row, int Column)[] Cells(IEnumerable<EramMenuButton> menu) => [.. menu.Select(Cell)];
}
