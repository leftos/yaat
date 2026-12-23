using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope toolbar's state: which menu's tray is open, and the button actions. Every action runs a dot command through
/// <see cref="RunCommand"/>, which hands it to the handler the command line uses.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>The status line's message when a pref-set press needs an active set and there is none.</summary>
    internal const string NoActivePrefSetMessage = "No pref set is active: use .scope pref saveas <name>";

    // One wheel accumulator per spinner id, shared by every control of that spinner and kept across tray rebuilds,
    // so a part-step on one spinner never carries to another.
    private readonly Dictionary<ScopeButtonId, ScrollStepAccumulator> _spinnerScroll = [];

    /// <summary>
    /// The ERAM display brightness the BRIGHT menu's own cells step, opening at CRC's defaults
    /// (<see cref="Views.Scope.EramBrightness.Default"/>); apart from the STARS BRITE groups, which <c>.scope brite</c> sets.
    /// </summary>
    [ObservableProperty]
    private EramBrightness _eramBrightness = Views.Scope.EramBrightness.Default;

    /// <summary>
    /// ERAM's NEXRAD levels (CRC's NX LVL): 0 draws no precipitation, 1 the extreme cells, 2 adds the heavy, 3 adds the
    /// moderate. Opens at CRC's 3 and is kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private int _nexradLevels = NexradPicture.DefaultLevels;

    /// <summary>
    /// ERAM's FONT sizes (CRC's FONT menu: FDB, LDB, RDB), opening at CRC's 1 each; ERAM-template blocks step from the Scope's
    /// ERAM text base by them. Kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private EramFontSizes _eramFontSizes = Views.Scope.EramFontSizes.Default;

    /// <summary>
    /// ERAM's target altitude limits (CRC's ALT LIM TARGETS, set by the menu and QD): a target outside them, with no full data
    /// block or conflict, is not drawn. Opens at CRC's <c>000B999</c> and is kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private EramAltitudeLimits _eramTargetAltitudeLimits = EramAltitudeLimits.Default;

    /// <summary>
    /// ERAM's limited data block altitude limits (CRC's ALT LIM LDBS, set by the menu and QD): an LDB outside them is not drawn.
    /// Opens at CRC's <c>000B999</c> and is kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private EramAltitudeLimits _eramLdbAltitudeLimits = EramAltitudeLimits.Default;

    /// <summary>
    /// ERAM's RADAR FILTER toggles (CRC's <c>RadarFilters</c>), each re-admitting ERAM targets, histories or LDBs the altitude
    /// limits or the no-Mode-C rule leave out. Opens with none set and is kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private EramRadarFilters _eramRadarFilters;

    /// <summary>
    /// ERAM's CURSOR SIZE, 1 to 5: the size of the ERAM cursor the Radar draws under the ERAM profile. Opens at CRC's 1 and is
    /// kept in pref sets.
    /// </summary>
    [ObservableProperty]
    private int _eramCursorSize = EramCursor.DefaultSize;

    /// <summary>
    /// Whether a spinner on the Scope's STARS DCB holds the pointer, or an ERAM ALT LIM input is being edited, so Esc goes to
    /// the spinner or the edit to cancel it before the Scope view's own Esc chain runs. Set by the bar as the latch or edit
    /// begins and cleared as it is accepted or cancelled.
    /// </summary>
    internal bool IsBarSpinnerLatched { get; set; }

    /// <summary>
    /// Whether the Scope's STARS DCB shows a submenu, so Esc goes to the bar, which returns to its Main page, before the Scope
    /// view's own Esc chain runs. Set by the bar as a submenu opens and cleared as it closes.
    /// </summary>
    internal bool IsBarSubmenuOpen { get; set; }

    /// <summary>The menu whose tray shows under the bar, or null when no tray is open. One tray at a time.</summary>
    [ObservableProperty]
    private ScopeButtonId? _openMenu;

    /// <summary>
    /// Whether the Scope's bar is hidden to its SHOW tile: the host collapses the bar's row, so the scope grows up into it,
    /// and shows the SHOW tile for the bar kind in the scope's top-left corner. Set through <see cref="SetBarHidden"/>.
    /// </summary>
    [ObservableProperty]
    private bool _isBarHidden;

    /// <summary>
    /// Hides the Scope's bar to its SHOW tile (<paramref name="hidden"/>) or shows it again; no change when it already is.
    /// Hiding first closes the open tray and clears the bar's spinner-latch and submenu flags, so Esc reaches the Scope view;
    /// each bar closes its own menus as the flag turns.
    /// </summary>
    internal void SetBarHidden(bool hidden)
    {
        if (hidden == IsBarHidden)
        {
            return;
        }

        if (hidden)
        {
            OpenMenu = null;
            IsBarSpinnerLatched = false;
            IsBarSubmenuOpen = false;
        }

        IsBarHidden = hidden;
    }

    /// <summary>
    /// Raised by a Radar DCB key (<see cref="RunKeyAction(Avalonia.Input.Key, Avalonia.Input.KeyModifiers)"/>) for the STARS DCB
    /// to show a page: the bar shows it as its own opener tile would, and SHIFT's Aux page, asked for while Aux shows, shows
    /// Main again. The page state stays the bar's.
    /// </summary>
    internal event EventHandler<StarsDcbPage>? BarPageRequested;

    /// <summary>Raised by <see cref="LeaveBarSubmenus"/>: each bar on the Scope leaves what it holds open as it does on a hide.</summary>
    internal event EventHandler? BarSubmenusLeaving;

    /// <summary>
    /// Has every bar on the Scope leave what it holds open, as hiding does: each bar follows <see cref="BarSubmenusLeaving"/>
    /// (the STARS DCB back to its Main or Aux page, its submenu flag, Esc handler, tray and latched spinner cleared; the ERAM
    /// bar's menus and the tray a YAAT submenu stands for closed), then the open tray closes, which disarms the Rings tool
    /// TOOLS armed, and the spinner-latch and submenu flags clear. The pop-out runs it as the Scope leaves its docked bar,
    /// which may stay in the tree.
    /// </summary>
    internal void LeaveBarSubmenus()
    {
        BarSubmenusLeaving?.Invoke(this, EventArgs.Empty);
        OpenMenu = null;
        IsBarSpinnerLatched = false;
        IsBarSubmenuOpen = false;
    }

    // Asks the STARS DCB to show page (BarPageRequested).
    private void RequestBarPage(StarsDcbPage page) => BarPageRequested?.Invoke(this, page);

    /// <summary>The wheel accumulator of the spinner with <paramref name="id"/>, made on first use.</summary>
    internal ScrollStepAccumulator SpinnerScroll(ScopeButtonId id)
    {
        if (!_spinnerScroll.TryGetValue(id, out ScrollStepAccumulator? scroll))
        {
            scroll = new ScrollStepAccumulator();
            _spinnerScroll[id] = scroll;
        }

        return scroll;
    }

    /// <summary>The Scope's map toggle for the map with STARS id <paramref name="starsId"/>, or null.</summary>
    internal ScopeMapToggle? FindMapToggle(string starsId) =>
        MapToggles.FirstOrDefault(t => t.StarsId.ToString(CultureInfo.InvariantCulture) == starsId);

    /// <summary>
    /// Runs the dot command <paramref name="text"/> against this Scope, as the toolbar's buttons do, whichever Scope has the
    /// focus: a <c>.view</c> command through <see cref="MainViewModel.RunViewCommand(ScopeViewModel, string)"/>, any other
    /// through <see cref="MainViewModel.RunScopeCommand(ScopeViewModel, string)"/>.
    /// </summary>
    public void RunCommand(string text)
    {
        if (text.StartsWith(".view ", StringComparison.OrdinalIgnoreCase))
        {
            Main.RunViewCommand(this, text);
        }
        else
        {
            Main.RunScopeCommand(this, text);
        }
    }

    /// <summary>
    /// Acts on a click of <paramref name="button"/>: a menu opens its tray, or closes it when it is the open one; a command button closes the
    /// tray and runs its command; a toggle runs its command with the opposite of its state and keeps the tray open; OTHERS flips others' level,
    /// pinning it, VECTOR flips OWN and ALL and TDM flips top-down mode, each closing the tray; DCNF steps deconfliction to its next mode and
    /// keeps the tray open; any other spinner does nothing on a click. A
    /// PREF set or SAVE button runs its command and closes the tray; SAVE AS and RENAME type their command into the command box and close it;
    /// DELETE runs the active set's delete. RENAME and DELETE with no active set answer in the status line instead.
    /// </summary>
    public void Press(ScopeButton button)
    {
        if (TryPressPref(button))
        {
            return;
        }

        if (TryPressLocal(button))
        {
            return;
        }

        switch (button.Kind)
        {
            case ScopeButtonKind.Menu:
                OpenMenu = OpenMenu == button.Id ? null : button.Id;
                break;
            case ScopeButtonKind.Command:
                OpenMenu = null;
                RunButtonCommand(button);
                break;
            case ScopeButtonKind.Toggle:
                RunButtonCommand(button);
                break;
        }
    }

    /// <summary>
    /// Changes the range by <paramref name="delta"/> whole NM from its value, a decimal one kept (12.5 steps to 13.5),
    /// through <c>.scope range</c>; a step that would leave the profile's limits (<see cref="ProfileMinRangeNm"/> to
    /// <see cref="ProfileMaxRangeNm"/> NM) changes nothing.
    /// </summary>
    public void StepRange(int delta)
    {
        double next = RangeNm + delta;
        if ((next >= ProfileMinRangeNm) && (next <= ProfileMaxRangeNm))
        {
            RunCommand(ScopeToolbarButtons.RangeCommand(next));
        }
    }

    /// <summary>
    /// Steps the spinner with <paramref name="id"/> by <paramref name="steps"/> wheel steps, positive for wheel up: RANGE
    /// zooms in (<see cref="StepRange"/> by <c>-steps</c>); CHAR grows by one point a step (<see cref="StepCharSize"/>);
    /// VECTOR lengthens along 0, 0.5, 1, 1.5, 2, 2.5, 3, 4 and 8 minutes (<see cref="StepVector"/>) and HIST adds a dot a step
    /// (<see cref="StepHist"/>), each pinning its value; a BRITE spinner moves its group by <c>steps</c> times its step,
    /// through <c>.scope brite</c>: a step past the group's limit stops at the limit, so a value typed off the step grid
    /// can be wheeled back, and a step at the limit runs no command.
    /// </summary>
    public void StepSpinner(ScopeButtonId id, int steps)
    {
        switch (id)
        {
            case ScopeButtonId.Range:
                StepRange(-steps);
                return;
            case ScopeButtonId.DbChar:
                StepCharSize(steps);
                return;
            case ScopeButtonId.Vector:
                StepVector(steps);
                return;
            case ScopeButtonId.Hist:
                StepHist(steps);
                return;
            case ScopeButtonId.ToolSize:
                StepRingSize(steps);
                return;
            case ScopeButtonId.RrSize:
                StepRangeRingSize(steps);
                return;
        }

        StepBrite(id, steps);
    }

    /// <summary>
    /// The vector minutes <paramref name="steps"/> wheel steps from <paramref name="current"/> along
    /// <see cref="VectorMinutes"/>: the first step goes to the next grid value in the wheel's direction, so a value off the
    /// grid steps onto it, and a step past either end stops there.
    /// </summary>
    internal static double SteppedVectorMinutes(double current, int steps)
    {
        if (steps == 0)
        {
            return current;
        }

        // The grid is ascending: the first value above the current one sits after every value at or below it, and the last
        // value below it is the last of those strictly below.
        int first = (steps > 0) ? VectorMinutes.Count(m => m <= current) : (VectorMinutes.Count(m => m < current) - 1);
        if ((first < 0) || (first >= VectorMinutes.Count))
        {
            return current;
        }

        int index = first + ((steps > 0) ? (steps - 1) : (steps + 1));
        return VectorMinutes[Math.Clamp(index, 0, VectorMinutes.Count - 1)];
    }

    /// <summary>Moves the BRITE group of the spinner with <paramref name="id"/> by <paramref name="steps"/> of its steps.</summary>
    private void StepBrite(ScopeButtonId id, int steps)
    {
        if (ScopeToolbarButtons.BriteGroupOf(id) is not { } group)
        {
            return;
        }

        int current = group.Get(Brightness);
        int next = Math.Clamp(current + (steps * group.Step), group.Min, group.Max);
        if (next != current)
        {
            RunCommand(ScopeToolbarButtons.BriteCommand(group.Name, next));
        }
    }

    /// <summary>
    /// Moves ERAM GeoMap BCG <paramref name="bcg"/> (1 to 40) by <paramref name="steps"/> of <see cref="EramBcgStep"/>, within 0
    /// to <see cref="MaxEramBcgBrightness"/>, through its <c>.scope brite bcgN</c> command; a step that moves it nowhere runs nothing.
    /// </summary>
    /// <param name="bcg">The BCG number, 1 to 40.</param>
    /// <param name="steps">How many steps to move it: positive brighter, negative dimmer.</param>
    internal void StepEramBcg(int bcg, int steps)
    {
        int current = EramBcgBrightnessOf(bcg);
        int next = Math.Clamp(current + (steps * EramBcgStep), 0, MaxEramBcgBrightness);
        if (next != current)
        {
            RunCommand(ScopeToolbarButtons.BriteCommand($"bcg{bcg}", next));
        }
    }

    /// <summary>
    /// Moves the ERAM display BCG <paramref name="bcg"/> by <paramref name="steps"/> of its step, within its range
    /// (<see cref="Views.Scope.EramBrightness.RangeOf"/>); a step past either limit stops there.
    /// </summary>
    /// <param name="bcg">The BCG the BRIGHT cell steps.</param>
    /// <param name="steps">How many steps to move it: positive brighter, negative dimmer.</param>
    internal void StepEramBrightness(EramBcg bcg, int steps)
    {
        EramBcgRange range = Views.Scope.EramBrightness.RangeOf(bcg);
        int current = EramBrightness[bcg];
        int next = Math.Clamp(current + (steps * range.Step), range.Min, range.Max);
        if (next != current)
        {
            EramBrightness = EramBrightness.With(bcg, next);
        }
    }

    /// <summary>
    /// Moves the ERAM FONT size of <paramref name="kind"/> by <paramref name="steps"/>, within 1 and its kind's top
    /// (<see cref="Views.Scope.EramFontSizes.MaxOf"/>); a step past either limit stops there.
    /// </summary>
    /// <param name="kind">The kind the FONT button sizes.</param>
    /// <param name="steps">How many sizes to move it: positive larger, negative smaller.</param>
    internal void StepEramFontSize(EramFontKind kind, int steps)
    {
        int current = EramFontSizes[kind];
        int next = Math.Clamp(current + steps, Views.Scope.EramFontSizes.Min, Views.Scope.EramFontSizes.MaxOf(kind));
        if (next != current)
        {
            EramFontSizes = EramFontSizes.With(kind, next);
        }
    }

    /// <summary>
    /// Steps CRC's FONT LINE 4 (<see cref="Views.Scope.EramFontSizes.Line4"/>) by <paramref name="steps"/>, held to -2 to 0.
    /// </summary>
    /// <param name="steps">How many steps to move it: positive larger, negative smaller.</param>
    internal void StepEramLine4FontSize(int steps)
    {
        int current = EramFontSizes.Line4;
        int next = Math.Clamp(current + steps, Views.Scope.EramFontSizes.Line4Min, Views.Scope.EramFontSizes.Line4Max);
        if (next != current)
        {
            EramFontSizes = EramFontSizes with { Line4 = next };
        }
    }

    /// <summary>Moves ERAM's CURSOR SIZE by <paramref name="steps"/>, within 1 and 5; a step past either end stops there, as CRC's.</summary>
    /// <param name="steps">How many sizes to move it: positive larger, negative smaller.</param>
    internal void StepEramCursorSize(int steps) => EramCursorSize = Math.Clamp(EramCursorSize + steps, EramCursor.MinSize, EramCursor.MaxSize);

    /// <summary>Switches the RADAR FILTER toggle <paramref name="filter"/> on or off, as CRC's toggle button flips its flag.</summary>
    /// <param name="filter">The one filter flag to flip.</param>
    internal void ToggleEramRadarFilter(EramRadarFilters filter) => EramRadarFilters ^= filter;

    /// <summary>
    /// Whether <paramref name="button"/> draws in the active state: a menu while its tray is open, a toggle while what it
    /// turns on is on (<see cref="IsToggleOn"/>), a profile pick while its profile is the shown one, a datablock pick while its
    /// setting is the room's, a command button while the template it picks is in use, a pref-set button while its set is the
    /// active one, OTHERS, VECTOR and HIST while their own value is pinned (VECTOR's minutes; OWN or ALL never pins), AUTO while
    /// any band value is, TDM while top-down mode is on and PILOT LENS while the lens is on or its tray is open.
    /// </summary>
    public bool IsActive(ScopeButton button) =>
        button.Id switch
        {
            ScopeButtonId.Tdm => IsTdm,
            ScopeButtonId.Others => Pins.OthersLevel is not null,
            ScopeButtonId.Vector => Pins.VectorMin is not null,
            ScopeButtonId.Hist => Pins.History is not null,
            ScopeButtonId.Auto => Pins.Any,
            ScopeButtonId.Lens => Lens.Enabled || (OpenMenu == ScopeButtonId.Lens),
            ScopeButtonId.ToolJRing or ScopeButtonId.ToolCone or ScopeButtonId.ToolDri5 or ScopeButtonId.ToolDri3 => ArmedRingTool
                == ScopeToolbarButtons.RingToolOf(button.Id),
            ScopeButtonId.PrefSet => (button.Value is { } name) && (name == ActivePrefSet),
            ScopeButtonId.DisplayOffCntr or ScopeButtonId.RrPlace or ScopeButtonId.DisplayDcnf => IsMapToolActive(button.Id),
            _ when ScopeToolbarButtons.IsProfilePick(button.Id) => button.Value == ScopeProfilePicker.NameOf(ProfileKind),
            _ when ScopeToolbarButtons.IsDatablockPick(button.Id) => button.Value == ScopeProfilePicker.NameOf(DatablockKind),
            _ => IsActiveByKind(button),
        };

    /// <summary>
    /// The buttons the tray of <paramref name="menu"/> shows: for MAPS, CLR ALL, SEARCH while there are maps, then one
    /// toggle per <see cref="MapToggles"/> item in its order (the map group's maps first, in group order, then the rest by
    /// STARS id); for PREF, one button per pref set in file order, then SAVE, SAVE AS, RENAME and DELETE; for any other menu,
    /// its own children.
    /// </summary>
    public IReadOnlyList<ScopeButton> TrayChildren(ScopeButton menu) =>
        menu.Id switch
        {
            ScopeButtonId.Maps => MapsTray(),
            ScopeButtonId.Pref => PrefTray(),
            _ => menu.Children,
        };

    /// <summary>
    /// The value a spinner shows after its label (the range, the CHAR size, a BRITE group's value, the vector minutes in
    /// effect with OWN or ALL, as <c>1m OWN</c>, or the history count in effect), the active pref set's name after PREF's
    /// label, the shown profile's name after PROFILE's, the datablock setting's after DATABLOCK's, others' level in effect after
    /// OTHERS', or null for any other button.
    /// </summary>
    public string? SpinnerValue(ScopeButton button) =>
        button.Id switch
        {
            ScopeButtonId.Pref => ActivePrefSet,
            ScopeButtonId.Profile => ScopeProfilePicker.NameOf(ProfileKind).ToUpperInvariant(),
            ScopeButtonId.Datablock => ScopeProfilePicker.NameOf(DatablockKind).ToUpperInvariant(),
            ScopeButtonId.Range => ScopeToolbarButtons.RangeLabel(RangeNm),
            ScopeButtonId.DbChar => DbSettings.CharSize.ToString(CultureInfo.InvariantCulture),
            ScopeButtonId.ToolSize => ScopeRingGeometry.FormatSize(RingSizeNm),
            _ => BandValue(button.Id) ?? MapToolValue(button.Id) ?? BriteValue(button.Id),
        };

    /// <summary>The band value in effect OTHERS, VECTOR or HIST shows after its label, or null for any other id.</summary>
    private string? BandValue(ScopeButtonId id) =>
        id switch
        {
            ScopeButtonId.Others => EffectiveBand.OthersLevel.ToUpperInvariant(),
            ScopeButtonId.Vector => VectorValue(),
            ScopeButtonId.Hist => EffectiveBand.History.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };

    /// <summary>VECTOR's value: the minutes in effect and OWN or ALL, as <c>1m OWN</c>.</summary>
    private string VectorValue()
    {
        string minutes = EffectiveBand.VectorMin.ToString(CultureInfo.InvariantCulture);
        return $"{minutes}m {ScopeVectorOwnerships.NameOf(VectorOwnership).ToUpperInvariant()}";
    }

    /// <summary>The value of the BRITE group the spinner with <paramref name="id"/> steps, or null when it is no BRITE spinner.</summary>
    private string? BriteValue(ScopeButtonId id) =>
        ScopeToolbarButtons.BriteGroupOf(id) is { } group ? group.Get(Brightness).ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// The press of a button that flips a value: OTHERS runs <c>.scope others</c> with the level other than the one in
    /// effect, VECTOR runs <c>.scope vector</c> with the other of OWN and ALL, TDM runs <c>.scope tdm</c> with the opposite of
    /// top-down mode, each closing the tray; DCNF runs <c>.scope dcnf</c> with the mode after the one in effect, keeping its
    /// tray open so the next press steps on. False for any other id.
    /// </summary>
    private bool TryPressFlip(ScopeButtonId id)
    {
        string? command = id switch
        {
            ScopeButtonId.Others => ScopeToolbarButtons.OthersCommand(FlippedOthersLevel()),
            ScopeButtonId.Vector => ScopeToolbarButtons.VectorOwnershipCommand(FlippedVectorOwnership()),
            ScopeButtonId.Tdm => ScopeToolbarButtons.TdmCommand(!IsTdm),
            ScopeButtonId.DisplayDcnf => ScopeToolbarButtons.DcnfCommand(ScopeDeconfliction.Next(DeconflictMode)),
            _ => null,
        };
        if (command is null)
        {
            return false;
        }

        if (id != ScopeButtonId.DisplayDcnf)
        {
            OpenMenu = null;
        }

        RunCommand(command);
        return true;
    }

    /// <summary>
    /// Whether a toggle's setting is on: a map toggle while the map with its STARS id is on, a DB toggle while its setting
    /// is on, a lens toggle while its lens switch is on, a view toggle while the view it names is open.
    /// </summary>
    private bool IsToggleOn(ScopeButton button) =>
        button.Id switch
        {
            ScopeButtonId.MapToggle => (button.Value is { } starsId) && (FindMapToggle(starsId) is { IsOn: true }),
            ScopeButtonId.Db4thLine => DbSettings.Line4,
            ScopeButtonId.DbDwell => DbSettings.HoverDwell,
            ScopeButtonId.DbAtpa => DbSettings.Atpa,
            ScopeButtonId.DbAtpaAlertCones => DbSettings.AtpaAlertCones,
            ScopeButtonId.DbAtpaMonitorCones => DbSettings.AtpaMonitorCones,
            ScopeButtonId.DbCaRing => DbSettings.EramCaRing,
            ScopeButtonId.DbSatComm => DbSettings.SatComm,
            ScopeButtonId.LensOn or ScopeButtonId.LensPath or ScopeButtonId.LensQueue or ScopeButtonId.LensCheckIn => IsLensToggleOn(button.Id),
            ScopeButtonId.Mva or ScopeButtonId.DisplayFix or ScopeButtonId.DisplayLock or ScopeButtonId.DisplayWx or ScopeButtonId.RrShow =>
                IsMapToolToggleOn(button.Id),
            _ => IsViewToggleOn(button),
        };

    /// <summary>
    /// Whether the VIEWS toggle <paramref name="button"/> is on: a check list's while the Check List view shows its list, any
    /// other's while its view is open.
    /// </summary>
    private bool IsViewToggleOn(ScopeButton button) =>
        (ScopeToolbarButtons.CheckListOf(button.Id) is { } list) ? IsCheckListShown(list) : ((button.Value is { } view) && IsViewOpen(view));

    /// <summary>Whether a press of <paramref name="button"/> was one the Scope acts on itself, rather than by the button's kind.</summary>
    private bool TryPressLocal(ScopeButton button) =>
        TryPressFlip(button.Id) || TryPressRingTool(button) || TryPressMapSearch(button) || TryPressCheckList(button);

    /// <summary>
    /// A press of a check list toggle: shows its list through <c>.view check pos|emerg</c>, switching the open view to it, or
    /// closes the view through <c>.view check off</c> when its list is the one shown; the tray stays open, as for any toggle.
    /// </summary>
    private bool TryPressCheckList(ScopeButton button)
    {
        if (ScopeToolbarButtons.CheckListOf(button.Id) is not { } list)
        {
            return false;
        }

        RunCommand(
            IsCheckListShown(list)
                ? ScopeToolbarButtons.ViewCommand(ScopeToolbarButtons.ViewCheckName, false)
                : ScopeToolbarButtons.CheckListCommand(list)
        );
        return true;
    }

    /// <summary>
    /// Steps the CHAR size by <paramref name="steps"/> points through <c>.scope db char</c>; a step past a limit stops at it,
    /// and a step at the limit runs no command.
    /// </summary>
    private void StepCharSize(int steps)
    {
        int current = DbSettings.CharSize;
        int next = Math.Clamp(current + steps, ScopeDbSettings.MinCharSize, ScopeDbSettings.MaxCharSize);
        if (next != current)
        {
            RunCommand(ScopeToolbarButtons.DbCharCommand(next));
        }
    }

    /// <summary>
    /// Steps the vector minutes in effect by <paramref name="steps"/> along <see cref="VectorMinutes"/>
    /// (<see cref="SteppedVectorMinutes"/>) through <c>.scope vector</c>, pinning them; a step at an end runs no command.
    /// </summary>
    private void StepVector(int steps)
    {
        double current = EffectiveBand.VectorMin;
        double next = SteppedVectorMinutes(current, steps);
        if (next != current)
        {
            RunCommand(ScopeToolbarButtons.VectorCommand(next));
        }
    }

    /// <summary>
    /// Steps the history count in effect by <paramref name="steps"/> dots through <c>.scope hist</c>, pinning it; a step
    /// past 0 or <see cref="MaxHistory"/> stops there, and a step at the limit runs no command.
    /// </summary>
    private void StepHist(int steps)
    {
        int current = EffectiveBand.History;
        int next = Math.Clamp(current + steps, 0, MaxHistory);
        if (next != current)
        {
            RunCommand(ScopeToolbarButtons.HistCommand(next));
        }
    }

    private void RunButtonCommand(ScopeButton button)
    {
        if (button.Command is not { } command)
        {
            return;
        }

        RunCommand(button.Kind == ScopeButtonKind.Toggle ? $"{command} {(IsActive(button) ? "off" : "on")}" : command);
    }

    /// <summary>Whether <paramref name="button"/> draws active by its kind, for a button no id rule covers.</summary>
    private bool IsActiveByKind(ScopeButton button) =>
        button.Kind switch
        {
            ScopeButtonKind.Menu => OpenMenu == button.Id,
            ScopeButtonKind.Toggle => IsToggleOn(button),
            _ => false,
        };

    /// <summary>The MAPS tray: CLR ALL, SEARCH while the Scope has maps, then one toggle per map in <see cref="MapToggles"/> order.</summary>
    private IReadOnlyList<ScopeButton> MapsTray() =>
        HasMapCatalogue
            ?
            [
                ScopeToolbarButtons.MapClear,
                ScopeToolbarButtons.MapSearch,
                .. MapToggles.Select(t => ScopeToolbarButtons.MapToggle(t.StarsId, t.ShortName)),
            ]
            : [ScopeToolbarButtons.MapClear];

    /// <summary>The PREF tray: one button per set in file order, then SAVE, SAVE AS, RENAME and DELETE.</summary>
    private IReadOnlyList<ScopeButton> PrefTray() =>
        [
            .. PrefSetNames.Select(ScopeToolbarButtons.PrefSetButton),
            ScopeToolbarButtons.PrefSave,
            ScopeToolbarButtons.PrefSaveAs,
            ScopeToolbarButtons.PrefRename,
            ScopeToolbarButtons.PrefDelete,
        ];

    /// <summary>
    /// Runs the PREF tray's own press for <paramref name="button"/>: a set or SAVE closes the tray and runs its command,
    /// SAVE AS, RENAME and DELETE act on the active set. False for any other button.
    /// </summary>
    private bool TryPressPref(ScopeButton button)
    {
        if (button.Id is ScopeButtonId.PrefSet or ScopeButtonId.PrefSave)
        {
            OpenMenu = null;
            RunButtonCommand(button);
            return true;
        }

        if (button.Id is ScopeButtonId.PrefSaveAs or ScopeButtonId.PrefRename or ScopeButtonId.PrefDelete)
        {
            PressPrefAction(button.Id);
            return true;
        }

        return false;
    }

    /// <summary>The PREF tray's SAVE AS, RENAME and DELETE presses.</summary>
    private void PressPrefAction(ScopeButtonId id)
    {
        switch (id)
        {
            case ScopeButtonId.PrefSaveAs:
                OpenMenu = null;
                TypePrefCommand(ScopeToolbarButtons.PrefSaveAsPrefix);
                break;
            case ScopeButtonId.PrefRename:
                PressPrefRename();
                break;
            default:
                PressPrefDelete();
                break;
        }
    }

    /// <summary>RENAME: types the active set's rename into the command box, or says what to do when no set is active.</summary>
    private void PressPrefRename()
    {
        if (ActivePrefSet is not { } active)
        {
            Main.StatusText = NoActivePrefSetMessage;
            return;
        }

        OpenMenu = null;
        TypePrefCommand(ScopeToolbarButtons.PrefRenamePrefix(active));
    }

    /// <summary>DELETE: deletes the active set through its verb, or says what to do when no set is active.</summary>
    private void PressPrefDelete()
    {
        if (ActivePrefSet is not { } active)
        {
            Main.StatusText = NoActivePrefSetMessage;
            return;
        }

        RunCommand(ScopeToolbarButtons.PrefDeleteCommand(active));
    }

    /// <summary>Puts <paramref name="text"/> in the command box, caret after it, and asks for the box's focus.</summary>
    private void TypePrefCommand(string text)
    {
        Main.CommandText = text;
        Main.CommandCaretIndex = text.Length;
        Main.FocusCommandInput();
    }
}
