using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Toolbar.Dcb;

namespace Yaat.Client.Views.Scope.Toolbar.Eram;

/// <summary>
/// The Scope's bar under the ERAM profile: CRC's Master Toolbar over the <see cref="ScopeViewModel"/> in its DataContext,
/// its menus opening and closing on their buttons, and each live button acting through the classic bar's own path
/// (<see cref="ScopeViewModel.Press"/>, <see cref="ScopeViewModel.StepSpinner"/>), so it does exactly what its classic
/// counterpart does; a GeoMap's MAP BRIGHT cells step their BCGs through <see cref="ScopeViewModel.StepEramBcg"/>. Toggles
/// and labels follow the view model on every change. A Radar narrower than the bar scrolls it sideways under the wheel, its
/// open menus with it (<see cref="Scroller"/>).
/// </summary>
public sealed class EramBar : UserControl
{
    private static readonly ILogger Log = AppLog.CreateLogger("EramBar");

    private ScopeViewModel? _viewModel;
    private string _builtGeomap = "";
    private string _builtPrefsets = "";
    private string _builtMapBrightness = "";
    private bool _menuCheckPending;
    private TopLevel? _escapeOn;
    private TopLevel? _altOn;
    private bool _altHeld;
    private EramAltitudeLimitsPanel? _altitudeLimitsPanel;

    /// <summary>The bar, with no Scope until its DataContext is one.</summary>
    public EramBar()
    {
        Toolbar = new EramMasterToolbar { MenuSource = MenuFor, PanelSource = PanelFor };
        Toolbar.Menu += OnMenu;
        Toolbar.Toggle += OnPress;
        Toolbar.Command += OnPress;
        Toolbar.IncDec += OnIncDec;
        Toolbar.Wheel += OnWheel;
        Scroller = new KeyIgnoringScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            IsTabStop = false,
            BringIntoViewOnFocusChange = false,
            ClipsVertically = false,
            Content = Toolbar,
        };
        Content = Scroller;
        // Tunnelling, so the scroller's own wheel handling never runs and only RANGE's own wheel reaches its button.
        AddHandler(PointerWheelChangedEvent, OnBarWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The scroller the Master Toolbar sits in at its full width: a Radar narrower than the bar scrolls it sideways, with no
    /// scrollbar, and the open menus, which hang from their buttons, scroll with it.
    /// </summary>
    private KeyIgnoringScrollViewer Scroller { get; }

    /// <summary>The Master Toolbar the bar shows.</summary>
    public EramMasterToolbar Toolbar { get; }

    /// <summary>
    /// Whether the bar acts on a press of <paramref name="type"/>: RANGE's wheel, a menu with buttons to open, an inc/dec
    /// button with a spinner to step, or a button with a classic button to press. True exactly for the buttons
    /// <see cref="EramButtonTypeExtensions.IsBuilt"/> calls built.
    /// </summary>
    /// <param name="type">The button asked about.</param>
    internal static bool HasAction(EramButtonType type) =>
        (type == EramButtonType.RangeView)
        || (type is EramButtonType.GeomapMenu or EramButtonType.PrefsetMenu or EramButtonType.MapBrightnessMenu)
        || (type is >= EramButtonType.MapBcg1 and <= EramButtonType.MapBcg40)
        || (EramMenus.Fixed(type) is not null)
        || (SpinnerOf(type) is not null)
        || (EramDisplayBcgOf(type) is not null)
        || (EramFontKindOf(type) is not null)
        || (
            type
            is EramButtonType.NexradIntensity
                or EramButtonType.AltitudeLimitsMenu
                or EramButtonType.CursorSize
                or EramButtonType.Fdb4thLineFontSize
        )
        || (EramRadarFilterOf(type) is not null)
        || (PressIdOf(type) is not null);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is { } old)
        {
            old.PropertyChanged -= OnViewModelPropertyChanged;
            old.MapToggles.CollectionChanged -= OnMapTogglesChanged;
            old.BarSubmenusLeaving -= OnBarSubmenusLeaving;
            CloseTrays(old);
        }

        _viewModel = DataContext as ScopeViewModel;
        _altitudeLimitsPanel = null;
        if (_viewModel is { } viewModel)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModel.MapToggles.CollectionChanged += OnMapTogglesChanged;
            viewModel.BarSubmenusLeaving += OnBarSubmenusLeaving;
        }

        Toolbar.RefreshMenu();
        Refresh();
    }

    /// <summary>A bar entering a window follows Alt on it, which pages GEOMAP and MAP BRIGHT.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FollowAlt(TopLevel.GetTopLevel(this));
    }

    /// <summary>A bar leaving the window, as on a dock or a bar swap, closes the trays it opened on its Scope and its menu.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is { } viewModel)
        {
            CloseTray(viewModel);
        }

        Toolbar.OpenMenu = null;
        FollowEscape();
        FollowAlt(null);
    }

    /// <summary>
    /// Sets whether Alt is held, as CRC's <c>AltIsHeld</c>: GEOMAP and MAP BRIGHT show their entries 21 to 40 while it is, 1 to
    /// 20 while it is not, so a change rebuilds whichever of them is open.
    /// </summary>
    /// <param name="held">Whether Alt is down.</param>
    internal void SetAltHeld(bool held)
    {
        if (held == _altHeld)
        {
            return;
        }

        _altHeld = held;
        if ((Toolbar.OpenMenu == EramButtonType.GeomapMenu) || (Toolbar.OpenSubmenu == EramButtonType.MapBrightnessMenu))
        {
            Toolbar.RefreshMenu();
            Refresh();
        }
    }

    /// <summary>
    /// Follows Alt on <paramref name="on"/>, the bar's window, and stops following it on the one before: its Alt keys, seen
    /// even when another handler took them, and its deactivation, which lets Alt go as CRC's does. Null follows nothing.
    /// </summary>
    private void FollowAlt(TopLevel? on)
    {
        if (on == _altOn)
        {
            return;
        }

        if (_altOn is { } old)
        {
            old.RemoveHandler(KeyDownEvent, OnTopLevelAltKey);
            old.RemoveHandler(KeyUpEvent, OnTopLevelAltKey);
            if (old is WindowBase oldWindow)
            {
                oldWindow.Deactivated -= OnTopLevelDeactivated;
            }
        }

        _altOn = on;
        SetAltHeld(false);
        if (on is null)
        {
            return;
        }

        on.AddHandler(KeyDownEvent, OnTopLevelAltKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        on.AddHandler(KeyUpEvent, OnTopLevelAltKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (on is WindowBase window)
        {
            window.Deactivated += OnTopLevelDeactivated;
        }
    }

    // Alt going down or up on the window pages GEOMAP and MAP BRIGHT; the key stays the window's, never marked handled.
    private void OnTopLevelAltKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftAlt or Key.RightAlt)
        {
            SetAltHeld(e.RoutedEvent == KeyDownEvent);
        }
    }

    private void OnTopLevelDeactivated(object? sender, EventArgs e) => SetAltHeld(false);

    /// <summary>
    /// The ERAM display BCG a BRIGHT cell steps on its own (<see cref="ScopeViewModel.StepEramBrightness"/>), or null for any
    /// other button; FDB, TEXT, LINE 4 and DWELL step their BRITE groups instead (<see cref="SpinnerOf"/>).
    /// </summary>
    private static EramBcg? EramDisplayBcgOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.BackgroundBrightness => EramBcg.Background,
            EramButtonType.CursorBrightness => EramBcg.Cursor,
            EramButtonType.PairedTargetBrightness => EramBcg.PairedTarget,
            EramButtonType.UnpairedTargetBrightness => EramBcg.UnpairedTarget,
            EramButtonType.PairedTargetHistoryBrightness => EramBcg.PairedHistory,
            EramButtonType.UnpairedTargetHistoryBrightness => EramBcg.UnpairedHistory,
            EramButtonType.LdbBrightness => EramBcg.Ldb,
            EramButtonType.WeatherBrightness => EramBcg.Weather,
            EramButtonType.NexradBrightness => EramBcg.Nexrad,
            EramButtonType.BacklightBrightness => EramBcg.SystemBrightness,
            EramButtonType.ButtonBrightness => EramBcg.Button,
            EramButtonType.BorderBrightness => EramBcg.Border,
            EramButtonType.ToolbarBrightness => EramBcg.Toolbar,
            EramButtonType.ToolbarBorderBrightness => EramBcg.ToolbarBorder,
            EramButtonType.SdBorderBrightness => EramBcg.ActiveBorderBorder,
            EramButtonType.SatCommBrightness => EramBcg.SatComm,
            EramButtonType.FdbOnFrequencyBrightness => EramBcg.OnFreq,
            EramButtonType.FdbPortalFenceBrightness => EramBcg.Fence,
            EramButtonType.FelIndicatorBrightness => EramBcg.DbFel,
            EramButtonType.OutageBrightness => EramBcg.Outage,
            EramButtonType.SelectLdbBrightness => EramBcg.Sldb,
            EramButtonType.FdbPortalBrightness => EramBcg.Portal,
            _ => null,
        };

    /// <summary>
    /// The ERAM FONT kind a FONT button sizes on its own (<see cref="ScopeViewModel.StepEramFontSize"/>), or null for any other
    /// button; LINE 4 steps on its own (<see cref="ScopeViewModel.StepEramLine4FontSize"/>).
    /// </summary>
    private static EramFontKind? EramFontKindOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.FdbFontSize => EramFontKind.Fdb,
            EramButtonType.LdbFontSize => EramFontKind.Ldb,
            EramButtonType.RdbFontSize => EramFontKind.Rdb,
            _ => null,
        };

    /// <summary>
    /// The RADAR FILTER flag a filter toggle flips (<see cref="ScopeViewModel.ToggleEramRadarFilter"/>), or null for any other
    /// button; PERM ECHO and STROBE LINES stay unbuilt.
    /// </summary>
    private static EramRadarFilters? EramRadarFilterOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.AllLdbsFilter => EramRadarFilters.AllLdbs,
            EramButtonType.PairedLdbsFilter => EramRadarFilters.PairedLdbs,
            EramButtonType.UnpairedLdbsFilter => EramRadarFilters.UnpairedLdbs,
            EramButtonType.PrimaryTargetFilter => EramRadarFilters.AllPrimary,
            EramButtonType.NonModeCFilter => EramRadarFilters.NonModeC,
            EramButtonType.SelectBeaconTargetFilter => EramRadarFilters.SelectBeacon,
            _ => null,
        };

    /// <summary>The spinner an inc/dec button steps, or null for any other button.</summary>
    private static ScopeButtonId? SpinnerOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.VectorLength => ScopeButtonId.Vector,
            EramButtonType.FdbBrightness => ScopeButtonId.BriteFdb,
            EramButtonType.TextBrightness => ScopeButtonId.BriteText,
            EramButtonType.FdbLine4Brightness => ScopeButtonId.BriteLine4,
            EramButtonType.DwellBrightness => ScopeButtonId.BriteDwell,
            EramButtonType.MapBcg1 => ScopeButtonId.BriteMapA,
            EramButtonType.MapBcg2 => ScopeButtonId.BriteMapB,
            EramButtonType.HistoryFilter => ScopeButtonId.Hist,
            EramButtonType.YaatToolSize => ScopeButtonId.ToolSize,
            EramButtonType.YaatBriteAlerts => ScopeButtonId.BriteAlerts,
            EramButtonType.YaatBriteTools => ScopeButtonId.BriteRings,
            EramButtonType.YaatBriteLens => ScopeButtonId.BriteLens,
            _ => null,
        };

    /// <summary>The classic button a toggle or command presses, or null for any other button.</summary>
    private static ScopeButtonId? PressIdOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.HideToolbar => ScopeButtonId.BarHide,
            EramButtonType.ShowToolbar => ScopeButtonId.BarShow,
            EramButtonType.CrrView => ScopeButtonId.ViewCrr,
            EramButtonType.CaView => ScopeButtonId.ViewCa,
            EramButtonType.WxView => ScopeButtonId.ViewWxReport,
            EramButtonType.AsView => ScopeButtonId.ViewAltimSet,
            EramButtonType.CodeView => ScopeButtonId.ViewCode,
            EramButtonType.PosCheck => ScopeButtonId.ViewPosCheck,
            EramButtonType.EmergCheck => ScopeButtonId.ViewEmergCheck,
            EramButtonType.DestinationDisplay or EramButtonType.AircraftDataDisplay => ScopeButtonId.Db4thLine,
            EramButtonType.SatCommDisplay => ScopeButtonId.DbSatComm,
            >= EramButtonType.Filter1 and <= EramButtonType.Filter40 => ScopeButtonId.MapToggle,
            EramButtonType.PrefsetSet => ScopeButtonId.PrefSet,
            EramButtonType.PrefsetSave => ScopeButtonId.PrefSave,
            EramButtonType.PrefsetSaveAs => ScopeButtonId.PrefSaveAs,
            EramButtonType.PrefsetRename => ScopeButtonId.PrefRename,
            EramButtonType.PrefsetDelete => ScopeButtonId.PrefDelete,
            _ => YaatPressIdOf(type),
        };

    /// <summary>The classic button a YAAT menu toggle or command presses, or null for any other button.</summary>
    private static ScopeButtonId? YaatPressIdOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.YaatOthers => ScopeButtonId.Others,
            EramButtonType.YaatAuto => ScopeButtonId.Auto,
            EramButtonType.YaatTdm => ScopeButtonId.Tdm,
            EramButtonType.YaatMva => ScopeButtonId.Mva,
            EramButtonType.YaatProfileStars => ScopeButtonId.ProfileStars,
            EramButtonType.YaatProfileEram => ScopeButtonId.ProfileEram,
            EramButtonType.YaatProfileMixed => ScopeButtonId.ProfileMixed,
            EramButtonType.YaatDatablockDefault => ScopeButtonId.DatablockDefault,
            EramButtonType.YaatDatablockEuroScope => ScopeButtonId.DatablockEuroScope,
            EramButtonType.YaatToolJRing => ScopeButtonId.ToolJRing,
            EramButtonType.YaatToolCone => ScopeButtonId.ToolCone,
            EramButtonType.YaatToolDri5 => ScopeButtonId.ToolDri5,
            EramButtonType.YaatToolDri3 => ScopeButtonId.ToolDri3,
            EramButtonType.YaatDisplayFix => ScopeButtonId.DisplayFix,
            EramButtonType.YaatDisplayLock => ScopeButtonId.DisplayLock,
            EramButtonType.YaatDisplayDcnf => ScopeButtonId.DisplayDcnf,
            EramButtonType.YaatDisplayOffCntr => ScopeButtonId.DisplayOffCntr,
            EramButtonType.YaatDbDwell => ScopeButtonId.DbDwell,
            EramButtonType.YaatDbAtpa => ScopeButtonId.DbAtpa,
            EramButtonType.YaatDbAtpaAlertCones => ScopeButtonId.DbAtpaAlertCones,
            EramButtonType.YaatDbAtpaMonitorCones => ScopeButtonId.DbAtpaMonitorCones,
            EramButtonType.YaatDbCaRing => ScopeButtonId.DbCaRing,
            EramButtonType.YaatViewSsa => ScopeButtonId.ViewSsa,
            EramButtonType.YaatViewRpoQueue => ScopeButtonId.ViewRpoQueue,
            EramButtonType.YaatLensOn => ScopeButtonId.LensOn,
            EramButtonType.YaatLensPath => ScopeButtonId.LensPath,
            EramButtonType.YaatLensQueue => ScopeButtonId.LensQueue,
            EramButtonType.YaatLensCheckIn => ScopeButtonId.LensCheckIn,
            _ => null,
        };

    /// <summary>
    /// The classic tray a YAAT submenu stands for in the Scope's open menu: TOOLS, whose opening arms the ring tool, and
    /// PILOT LENS, the shared tray state the classic bar and IsActive of PILOT LENS read; null for any other submenu. An ERAM
    /// menu button has no lit state, so on this bar the lens shows on the submenu's ON toggle, not on PILOT LENS itself.
    /// </summary>
    private static ScopeButtonId? TrayOf(EramButtonType? submenu) =>
        submenu switch
        {
            EramButtonType.YaatToolsMenu => ScopeButtonId.Tools,
            EramButtonType.YaatLensMenu => ScopeButtonId.Lens,
            _ => null,
        };

    /// <summary>
    /// The classic button an ERAM button stands for: the one it presses (HIDE and SHOW TOOLBAR included), the one whose value
    /// it shows or steps, or the classic menu a YAAT submenu opens the tray of; null for any other button.
    /// </summary>
    internal static ScopeButtonId? ClassicIdOf(EramButtonType type) => PressIdOf(type) ?? ValueIdOf(type) ?? YaatMenuIdOf(type);

    /// <summary>The classic menu whose tray a YAAT submenu opener holds, or null for any other button.</summary>
    private static ScopeButtonId? YaatMenuIdOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.YaatToolsMenu => ScopeButtonId.Tools,
            EramButtonType.YaatDisplayMenu => ScopeButtonId.Display,
            EramButtonType.YaatDbMenu => ScopeButtonId.Db,
            EramButtonType.YaatViewsMenu => ScopeButtonId.Views,
            EramButtonType.YaatLensMenu => ScopeButtonId.Lens,
            _ => null,
        };

    /// <summary>The classic button whose value a button shows on its second line: a spinner's, PROFILE's, DATABLOCK's or OTHERS'.</summary>
    private static ScopeButtonId? ValueIdOf(EramButtonType type) =>
        type switch
        {
            EramButtonType.YaatProfileMenu => ScopeButtonId.Profile,
            EramButtonType.YaatDatablockMenu => ScopeButtonId.Datablock,
            EramButtonType.YaatOthers => ScopeButtonId.Others,
            _ => SpinnerOf(type),
        };

    /// <summary>The PREF tray's pref-set buttons, in file order.</summary>
    private static IEnumerable<ScopeButton> PrefSets(ScopeViewModel viewModel) =>
        viewModel.TrayChildren(Classic(ScopeButtonId.Pref)).Where(button => button.Id == ScopeButtonId.PrefSet);

    /// <summary>The classic bar's button with <paramref name="id"/>; every id the ERAM bar names has one.</summary>
    /// <exception cref="InvalidOperationException">The classic bar has no button with <paramref name="id"/>.</exception>
    private static ScopeButton Classic(ScopeButtonId id) =>
        ScopeToolbarButtons.Find(id) ?? throw new InvalidOperationException($"The classic bar has no {id} button for the ERAM bar to press");

    /// <summary>
    /// The classic button a press of <paramref name="type"/> keyed <paramref name="key"/> stands for: a GeoMap filter's map
    /// toggle by its STARS id, a pref set's tray button by its name, or the classic button of <see cref="PressIdOf"/>.
    /// </summary>
    private static ScopeButton? PressTarget(EramButtonType type, string? key, ScopeViewModel viewModel) =>
        PressIdOf(type) switch
        {
            null => null,
            ScopeButtonId.MapToggle => (key is { } starsId) && (viewModel.FindMapToggle(starsId) is { } toggle)
                ? ScopeToolbarButtons.MapToggle(toggle.StarsId, toggle.ShortName)
                : null,
            ScopeButtonId.PrefSet => PrefSets(viewModel).FirstOrDefault(button => button.Value == key),
            { } id => Classic(id),
        };

    /// <summary>The value a button shows on its second line, or null for a button that keeps its own.</summary>
    private static string? ValueOf(EramButtonType type, ScopeViewModel viewModel)
    {
        if (type == EramButtonType.RangeView)
        {
            return ScopeToolbarButtons.RangeLabel(viewModel.RangeNm);
        }

        if (EramBcgOf(type, viewModel) is { } bcg)
        {
            return viewModel.EramBcgBrightnessOf(bcg).ToString(CultureInfo.InvariantCulture);
        }

        if (EramDisplayValueOf(type, viewModel) is { } displayValue)
        {
            return displayValue;
        }

        // MAP A and MAP B keep their labels: the letter is their second line.
        if ((type is EramButtonType.MapBcg1 or EramButtonType.MapBcg2) || (ValueIdOf(type) is not { } id))
        {
            return null;
        }

        return viewModel.SpinnerValue(Classic(id));
    }

    /// <summary>
    /// The value an ERAM display button the bar steps on its own shows: a BRIGHT cell's brightness, a FONT size, ALT LIM's
    /// limits, NX LVL's levels, CURSOR's SIZE; null for any other button.
    /// </summary>
    private static string? EramDisplayValueOf(EramButtonType type, ScopeViewModel viewModel)
    {
        if (EramDisplayBcgOf(type) is { } displayBcg)
        {
            return viewModel.EramBrightness[displayBcg].ToString(CultureInfo.InvariantCulture);
        }

        if (EramFontKindOf(type) is { } kind)
        {
            return viewModel.EramFontSizes[kind].ToString(CultureInfo.InvariantCulture);
        }

        return SettingValueOf(type, viewModel);
    }

    /// <summary>The value ALT LIM, NX LVL, CURSOR's SIZE and FONT's LINE4 show; null for any other button.</summary>
    private static string? SettingValueOf(EramButtonType type, ScopeViewModel viewModel) =>
        type switch
        {
            EramButtonType.AltitudeLimitsMenu => AltitudeLimitsLabel(viewModel),
            EramButtonType.NexradIntensity => NexradLevelsLabel(viewModel.NexradLevels),
            EramButtonType.CursorSize => viewModel.EramCursorSize.ToString(CultureInfo.InvariantCulture),
            EramButtonType.Fdb4thLineFontSize => EramFontSizes.Line4Label(viewModel.EramFontSizes.Line4),
            _ => null,
        };

    /// <summary>ALT LIM's value line, as CRC's: the limits, or <c>XXXXXXX</c> while the target and LDB limits differ.</summary>
    private static string AltitudeLimitsLabel(ScopeViewModel viewModel) =>
        (viewModel.EramTargetAltitudeLimits == viewModel.EramLdbAltitudeLimits) ? viewModel.EramTargetAltitudeLimits.ToString() : "XXXXXXX";

    /// <summary>
    /// NX LVL's label for <paramref name="levels"/>, as CRC's <c>GetNexradLevelsLabel</c>: the NEXRAD levels drawn, OFF for
    /// none, 3 for the extreme cells alone, 23 with the heavy, 123 with the moderate.
    /// </summary>
    private static string NexradLevelsLabel(int levels) =>
        levels switch
        {
            <= 0 => "OFF",
            1 => "3",
            2 => "23",
            _ => "123",
        };

    /// <summary>The buttons <paramref name="menu"/> holds: GeoMap's, MAP BRIGHT's and PREFSET's from the Scope, the rest from their tables.</summary>
    /// <remarks>Notes the map list or the set names it builds from, so a rebuild happens only when they change.</remarks>
    private IReadOnlyList<EramMenuButton>? MenuFor(EramButtonType menu)
    {
        switch (menu)
        {
            case EramButtonType.GeomapMenu:
                _builtGeomap = GeomapList();
                return GeomapMenu();
            case EramButtonType.PrefsetMenu:
                _builtPrefsets = PrefsetList();
                return EramMenus.Prefset([.. PrefSetNames()]);
            case EramButtonType.MapBrightnessMenu:
                _builtMapBrightness = MapBrightnessList();
                return MapBrightnessMenu();
            default:
                return EramMenus.Fixed(menu);
        }
    }

    /// <summary>The pref sets' names, in file order.</summary>
    /// <remarks>A pref-set button with no name is a bug in the PREF tray: it is left out, with a warning, never drawn blank.</remarks>
    private IEnumerable<string> PrefSetNames()
    {
        foreach (ScopeButton button in (_viewModel is { } vm) ? PrefSets(vm) : [])
        {
            if (button.Value is { } name)
            {
                yield return name;
            }
            else
            {
                Log.ERAMBarAPREFTrayPref();
            }
        }
    }

    /// <summary>
    /// The GeoMap menu's buttons: the current ERAM GeoMap's filters by their labels while the Scope has one, else a filter per
    /// map toggle in catalogue order.
    /// </summary>
    private IReadOnlyList<EramMenuButton> GeomapMenu() =>
        (_viewModel?.CurrentEramGeoMap is { } geoMap)
            ? EramMenus.GeomapFilters([.. geoMap.FilterMenu.Select(f => (f.LabelLine1, f.LabelLine2))], _altHeld)
            : EramMenus.Geomap([.. CatalogueMaps().Select(t => (t.StarsId, t.ShortName))], _altHeld);

    /// <summary>
    /// The list the GeoMap menu is built from: the current ERAM GeoMap's id while the Scope has one, else the map toggles'
    /// STARS ids in order, then the page Alt shows.
    /// </summary>
    private string GeomapList() =>
        (
            (_viewModel?.CurrentEramGeoMap is { } geoMap)
                ? $"geomap:{geoMap.Id}"
                : string.Join(',', CatalogueMaps().Select(t => t.StarsId.ToString(CultureInfo.InvariantCulture)))
        ) + $":{_altHeld}";

    /// <summary>
    /// The MAP BRIGHT menu's buttons: the current ERAM GeoMap's BCGs on the page Alt shows while the Scope has one, else MAP A
    /// and MAP B.
    /// </summary>
    private IReadOnlyList<EramMenuButton> MapBrightnessMenu() =>
        (_viewModel?.CurrentEramGeoMap is { } geoMap) ? EramMenus.MapBrightnessBcgs(geoMap.BcgMenu, _altHeld) : EramMenus.MapBrightness;

    /// <summary>The list the MAP BRIGHT menu is built from: the current ERAM GeoMap's id and the Alt page, or MAP A and MAP B's.</summary>
    private string MapBrightnessList() => (_viewModel?.CurrentEramGeoMap is { } geoMap) ? $"bcg:{geoMap.Id}:{_altHeld}" : "mapab";

    /// <summary>The GEOMAP button's two lines: the current ERAM GeoMap's label while the Scope has one, else its own.</summary>
    private static (string Line1, string Line2) GeomapLines(ScopeViewModel viewModel) =>
        (viewModel.CurrentEramGeoMap is { } geoMap) ? (geoMap.LabelLine1, geoMap.LabelLine2) : EramButtonType.GeomapMenu.Lines();

    /// <summary>The Scope's map toggles in STARS id order, the catalogue order ERAM lists, whatever STARS map group leads the toggles.</summary>
    private IEnumerable<ScopeMapToggle> CatalogueMaps() => (_viewModel?.MapToggles ?? []).OrderBy(t => t.StarsId);

    /// <summary>The Scope's pref-set names as the PREFSET menu is built from them, in file order.</summary>
    private string PrefsetList() => string.Join('\n', PrefSetNames());

    /// <summary>
    /// Checks the open GeoMap, MAP BRIGHT or PREFSET menu against its list once the current changes are over: a map list can
    /// change one toggle at a time, so the check waits for the dispatcher and runs once.
    /// </summary>
    private void ScheduleMenuCheck()
    {
        if (_menuCheckPending)
        {
            return;
        }

        _menuCheckPending = true;
        Dispatcher.UIThread.Post(CheckMenu);
    }

    /// <summary>
    /// Rebuilds the open GeoMap, MAP BRIGHT or PREFSET menu when its list has changed; its buttons' lit state and values are
    /// Refresh's.
    /// </summary>
    private void CheckMenu()
    {
        _menuCheckPending = false;
        bool stale = Toolbar.OpenMenu switch
        {
            EramButtonType.GeomapMenu => GeomapList() != _builtGeomap,
            EramButtonType.PrefsetMenu => PrefsetList() != _builtPrefsets,
            _ => false,
        };
        stale |= (Toolbar.OpenSubmenu == EramButtonType.MapBrightnessMenu) && (MapBrightnessList() != _builtMapBrightness);
        if (stale)
        {
            Toolbar.RefreshMenu();
            Refresh();
        }
    }

    /// <summary>A Master Toolbar menu button opens its menu or closes it when it is the open one; any other opens its submenu.</summary>
    private void OnMenu(object? sender, EramButtonEventArgs e)
    {
        if (EramMasterLayout.Placements.Any(placement => placement.Type == e.Type))
        {
            Toolbar.OpenMenu = (Toolbar.OpenMenu == e.Type) ? null : e.Type;
        }
        else
        {
            Toolbar.OpenSubmenu = (Toolbar.OpenSubmenu == e.Type) ? null : e.Type;
        }

        MirrorTray();
        FollowEscape();
        Refresh();
    }

    /// <summary>
    /// Listens for Esc on the window while a menu is open and stops once none is, as the STARS bar does while a submenu is
    /// open; a bar out of the window listens nowhere.
    /// </summary>
    private void FollowEscape()
    {
        TopLevel? on = (Toolbar.OpenMenu is not null) ? TopLevel.GetTopLevel(this) : null;
        if (on == _escapeOn)
        {
            return;
        }

        _escapeOn?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _escapeOn = on;
        _escapeOn?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
    }

    // Esc while a menu is open closes its submenu, or the menu when none is, unless another handler took it, a Scope popup
    // is open to take it, or the keyboard focus is outside the Scope (an Esc typed in the command box or a grid stays theirs).
    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key != Key.Escape) || e.Handled || (Toolbar.OpenMenu is null) || IsEscapeHeld() || !ScopeBarEscape.IsBarsEscape(this))
        {
            return;
        }

        CloseInnermostMenu();
        Refresh();
        e.Handled = true;
    }

    // An ALT LIM input mid-edit holds Esc, which cancels its edit only.
    private bool IsEscapeHeld() => _viewModel is { IsBarSpinnerLatched: true };

    /// <summary>
    /// ALT LIM opens its panel beside it, or closes it when it is open, as a menu button does its menu; the panel opens split
    /// when the target and LDB limits differ.
    /// </summary>
    private void ToggleAltitudeLimits()
    {
        bool opening = Toolbar.OpenMenu != EramButtonType.AltitudeLimitsMenu;
        _altitudeLimitsPanel?.Open();
        Toolbar.OpenMenu = opening ? EramButtonType.AltitudeLimitsMenu : null;
        MirrorTray();
        FollowEscape();
        Refresh();
    }

    // ALT LIM's panel, kept for the Scope so an edit survives the toolbar rebuilding its expansion.
    private EramAltitudeLimitsPanel? PanelFor(EramButtonType type) =>
        ((type == EramButtonType.AltitudeLimitsMenu) && (_viewModel is { } viewModel))
            ? (_altitudeLimitsPanel ??= new EramAltitudeLimitsPanel(viewModel))
            : null;

    /// <summary>Closes the open submenu and the tray it stands for, or the open menu and its trays when no submenu is open.</summary>
    private void CloseInnermostMenu()
    {
        if (Toolbar.OpenSubmenu is not null)
        {
            Toolbar.OpenSubmenu = null;
            MirrorTray();
        }
        else if (_viewModel is { } viewModel)
        {
            CloseTrays(viewModel);
        }
        else
        {
            Toolbar.OpenMenu = null;
            FollowEscape();
        }
    }

    /// <summary>
    /// Sets the Scope's open menu as the classic bar's tray would be: TOOLS or PILOT LENS while the YAAT submenu standing
    /// for it is open, and none once it closes, so the ring tool arms as on the classic bar and the shared tray state
    /// stays the classic bar's; the lens itself shows on the PILOT LENS submenu's ON toggle, as an ERAM menu button has no
    /// lit state.
    /// </summary>
    private void MirrorTray()
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (TrayOf(Toolbar.OpenSubmenu) is { } tray)
        {
            viewModel.OpenMenu = tray;
        }
        else
        {
            CloseTray(viewModel);
        }
    }

    /// <summary>Closes the classic tray a YAAT submenu stands for, TOOLS or PILOT LENS, when it is the Scope's open menu.</summary>
    private static void CloseTray(ScopeViewModel viewModel)
    {
        if (viewModel.OpenMenu is ScopeButtonId.Tools or ScopeButtonId.Lens)
        {
            viewModel.OpenMenu = null;
        }
    }

    /// <summary>
    /// Closes what this bar opened on <paramref name="viewModel"/> before the bar stops following it: the tray a YAAT
    /// submenu stands for, which disarms the ring tool TOOLS armed, and the bar's open menu with any submenu.
    /// </summary>
    private void CloseTrays(ScopeViewModel viewModel)
    {
        CloseTray(viewModel);
        Toolbar.OpenMenu = null;
        FollowEscape();
    }

    /// <summary>
    /// The Scope has its bars leave their submenus (<see cref="ScopeViewModel.LeaveBarSubmenus"/>): the bar closes its menus
    /// and the tray a YAAT submenu stands for, as on a hide.
    /// </summary>
    private void OnBarSubmenusLeaving(object? sender, EventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            CloseTrays(viewModel);
        }

        Refresh();
    }

    /// <summary>Closes the YAAT TOOLS or PILOT LENS submenu when the Scope closes the tray it stands for (a command press does).</summary>
    private void FollowTray(ScopeViewModel viewModel)
    {
        if ((TrayOf(Toolbar.OpenSubmenu) is { } tray) && (viewModel.OpenMenu != tray))
        {
            Toolbar.OpenSubmenu = null;
        }
    }

    private void OnPress(object? sender, EramButtonEventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (e.Type == EramButtonType.AltitudeLimitsMenu)
        {
            ToggleAltitudeLimits();
            return;
        }

        if (GeoMapFilterOf(e.Type, viewModel) is { } filter)
        {
            viewModel.ToggleEramFilter(filter);
            return;
        }

        if (EramRadarFilterOf(e.Type) is { } radarFilter)
        {
            viewModel.ToggleEramRadarFilter(radarFilter);
            return;
        }

        if (PressTarget(e.Type, e.Key, viewModel) is { } target)
        {
            viewModel.Press(target);
        }
    }

    /// <summary>
    /// The ERAM GeoMap filter number (1 to 40) a GEOMAP filter cell of <paramref name="type"/> toggles while the Scope shows
    /// a GeoMap; null for any other button, and for a filter cell with no GeoMap shown, which presses its STARS map toggle.
    /// </summary>
    private static int? GeoMapFilterOf(EramButtonType type, ScopeViewModel viewModel) =>
        (viewModel.ShowsEramGeoMap && (type is >= EramButtonType.Filter1 and <= EramButtonType.Filter40)) ? type - EramButtonType.Filter1 + 1 : null;

    /// <summary>
    /// The ERAM GeoMap BCG number (1 to 40) a MAP BRIGHT cell of <paramref name="type"/> steps while the Scope shows a GeoMap;
    /// null for any other button, and for MAP A and MAP B with no GeoMap shown, which step their BRITE groups.
    /// </summary>
    private static int? EramBcgOf(EramButtonType type, ScopeViewModel viewModel) =>
        (viewModel.ShowsEramGeoMap && (type is >= EramButtonType.MapBcg1 and <= EramButtonType.MapBcg40)) ? type - EramButtonType.MapBcg1 + 1 : null;

    private void OnIncDec(object? sender, EramButtonEventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (EramBcgOf(e.Type, viewModel) is { } bcg)
        {
            viewModel.StepEramBcg(bcg, e.Delta);
        }
        else if (EramDisplayBcgOf(e.Type) is { } displayBcg)
        {
            viewModel.StepEramBrightness(displayBcg, e.Delta);
        }
        else if (EramFontKindOf(e.Type) is { } kind)
        {
            viewModel.StepEramFontSize(kind, e.Delta);
        }
        else if (SpinnerOf(e.Type) is { } id)
        {
            viewModel.StepSpinner(id, e.Delta);
        }
        else
        {
            StepEramSetting(e.Type, e.Delta, viewModel);
        }
    }

    // NX LVL, CURSOR's SIZE and FONT's LINE4, each stepped within its own range; any other button does nothing.
    private static void StepEramSetting(EramButtonType type, int delta, ScopeViewModel viewModel)
    {
        switch (type)
        {
            case EramButtonType.NexradIntensity:
                // CRC's NX LVL steps 0 to 3 and does nothing past either end.
                viewModel.NexradLevels = Math.Clamp(viewModel.NexradLevels + delta, 0, NexradPicture.MaxLevels);
                break;
            case EramButtonType.CursorSize:
                viewModel.StepEramCursorSize(delta);
                break;
            case EramButtonType.Fdb4thLineFontSize:
                viewModel.StepEramLine4FontSize(delta);
                break;
        }
    }

    /// <summary>
    /// The wheel over the bar, anywhere but up or down over RANGE, scrolls it by the STARS DCB's <see cref="DcbBar.WheelStep"/> a notch, the
    /// wheel down and a leftward swipe moving the buttons left; the Scope never sees it.
    /// </summary>
    private void OnBarWheel(object? sender, PointerWheelEventArgs e)
    {
        // RANGE keeps the wheel's up and down for its range; a sideways swipe over it scrolls the bar.
        if (
            (e.Delta.Y != 0) && ((e.Source as Visual)?.FindAncestorOfType<EramToolbarButton>(includeSelf: true) is { Type: EramButtonType.RangeView })
        )
        {
            return;
        }

        e.Handled = true;
        double max = Math.Max(0, Scroller.Extent.Width - Scroller.Viewport.Width);
        double offset = Scroller.Offset.X - ((e.Delta.Y + e.Delta.X) * DcbBar.WheelStep);
        Scroller.Offset = new Vector(Math.Clamp(offset, 0, max), 0);
    }

    /// <summary>The wheel over RANGE steps the range as the classic RANGE spinner's wheel does.</summary>
    private void OnWheel(object? sender, EramButtonEventArgs e)
    {
        if ((_viewModel is { } viewModel) && (e.Type == EramButtonType.RangeView))
        {
            viewModel.StepSpinner(ScopeButtonId.Range, e.Delta);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScopeViewModel.MapToggles) or nameof(ScopeViewModel.PrefSetNames) or nameof(ScopeViewModel.CurrentEramGeoMap))
        {
            ScheduleMenuCheck();
        }

        if ((e.PropertyName == nameof(ScopeViewModel.OpenMenu)) && (_viewModel is { } viewModel))
        {
            FollowTray(viewModel);
        }

        // A bar that stops being shown, hidden to its SHOW tile or by ERAM's declutter level, closes its tray, its open menu and
        // with it any submenu.
        if ((_viewModel is { } shown) && StopsShowing(e.PropertyName, shown))
        {
            CloseTrays(shown);
        }

        Refresh();
    }

    /// <summary>
    /// Whether the change of <paramref name="propertyName"/> makes the bar stop being shown: the user hid it
    /// (<see cref="ScopeViewModel.IsBarHidden"/>) or ERAM's declutter level hides it (<see cref="ScopeViewModel.IsBarDecluttered"/>).
    /// </summary>
    private static bool StopsShowing(string? propertyName, ScopeViewModel viewModel) =>
        ((propertyName == nameof(ScopeViewModel.IsBarHidden)) && viewModel.IsBarHidden)
        || ((propertyName == nameof(ScopeViewModel.IsBarDecluttered)) && viewModel.IsBarDecluttered);

    private void OnMapTogglesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleMenuCheck();
        Refresh();
    }

    /// <summary>Sets every shown button's state from the Scope: a toggle's or command's IsOn, a value's second line.</summary>
    private void Refresh()
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        Toolbar.Brightness = viewModel.EramBrightness;
        // ALT LIM is lit while its panel is open, as CRC's ToggleButton is while it expands.
        Toolbar.Find(EramButtonType.AltitudeLimitsMenu)?.IsOn = Toolbar.OpenMenu == EramButtonType.AltitudeLimitsMenu;
        foreach (EramToolbarButton button in Toolbar.AllButtons)
        {
            if (GeoMapFilterOf(button.Type, viewModel) is { } filter)
            {
                button.IsOn = viewModel.IsEramFilterOn(filter);
            }
            else if (EramRadarFilterOf(button.Type) is { } radarFilter)
            {
                // A RADAR FILTER toggle is lit while its flag is set, as CRC's ToggleButton.
                button.IsOn = viewModel.EramRadarFilters.HasFlag(radarFilter);
            }
            else if (PressTarget(button.Type, button.Key, viewModel) is { } target)
            {
                button.IsOn = viewModel.IsActive(target);
            }

            if (ValueOf(button.Type, viewModel) is { } value)
            {
                button.SetLines(button.Line1, value);
            }
            else if (button.Type == EramButtonType.GeomapMenu)
            {
                (string line1, string line2) = GeomapLines(viewModel);
                button.SetLines(line1, line2);
            }
        }
    }
}

internal static partial class EramBarLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "ERAM bar: a PREF tray pref-set button has no set name; PREFSET leaves it out")]
    internal static partial void ERAMBarAPREFTrayPref(this ILogger logger);
}
