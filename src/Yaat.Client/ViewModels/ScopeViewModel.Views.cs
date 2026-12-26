using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Sim;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's views: the SSA, the LA/CA/MCI list, the RPO queue, the CRR view and ERAM's WX REPORT, ALTIM SET, CODE and Check
/// List views. An open view sits in the views dock, in a fixed order (SSA, LA/CA/MCI, RPO QUEUE, CRR, WX REPORT, ALTIM SET, CODE,
/// CHECK), or floats on the scope at its place (<see cref="ScopeDockViewModel.Place"/>);
/// the SSA opens floating at the scope's top-left and the Check List view at CRC's (20,110) from it. The Check List view shows one
/// list at a time (<see cref="CheckList"/>). Every writer of a view's state (<c>.view</c>, the toolbar's VIEWS toggles, a card's close and dock
/// buttons, a card's move, a pref-set load) goes through <see cref="SetViewOpen"/>, <see cref="SetViewPlace"/>,
/// <see cref="ApplyOpenViews"/> or <see cref="RestoreViewPlace"/>. The stations and codes ERAM's lists show are the Scope's own
/// (<see cref="EramWeatherReports"/>, <see cref="EramAltimeters"/>, <see cref="EramBeaconCodes"/>), kept per pref set.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>The most beacon codes the CODE view's selected list holds, as CRC's QB takes in one entry.</summary>
    internal const int MaxEramBeaconCodes = 9;

    private IReadOnlyList<string> _eramWeatherReports = [];
    private IReadOnlyList<string> _eramAltimeters = [];
    private IReadOnlyList<string> _eramBeaconCodes = [];
    private EramCheckList _checkList = EramCheckList.Pos;

    /// <summary>The stations' ICAO ids <c>WR</c> requested for the WX REPORT view, oldest first.</summary>
    public IReadOnlyList<string> EramWeatherReports
    {
        get => _eramWeatherReports;
        private set => SetProperty(ref _eramWeatherReports, value);
    }

    /// <summary>The stations' ICAO ids <c>AR</c> requested for the ALTIM SET view, oldest first.</summary>
    public IReadOnlyList<string> EramAltimeters
    {
        get => _eramAltimeters;
        private set => SetProperty(ref _eramAltimeters, value);
    }

    /// <summary>The four-digit beacon codes <c>QB</c> selected for the CODE view, in the order they were added; at most nine.</summary>
    public IReadOnlyList<string> EramBeaconCodes
    {
        get => _eramBeaconCodes;
        private set => SetProperty(ref _eramBeaconCodes, value);
    }

    /// <summary>
    /// The list the Check List view shows, or shows when it next opens: the single home of the selected check list. POS CHECK
    /// until a list is picked; never saved, as CRC's ActiveChecklist.
    /// </summary>
    public EramCheckList CheckList
    {
        get => _checkList;
        private set => SetProperty(ref _checkList, value);
    }

    private SsaViewModel _ssa;

    /// <summary>Every view, in dock order.</summary>
    private ScopeDockViewModel[] _allViews;

    /// <summary>The open views, docked or floating, in dock order: the single home of which views are open.</summary>
    private readonly List<ScopeDockViewModel> _openViews = [];

    /// <summary>
    /// The open views that sit in the dock, in dock order, but a view the declutter level hides (<see cref="HidesCrrView"/>);
    /// the dock shows one card per item.
    /// </summary>
    public ObservableCollection<ScopeDockViewModel> DockViews { get; } = [];

    /// <summary>
    /// The open views that float on the scope, in dock order, but a view the declutter level hides; the scope shows one floating
    /// view card per item.
    /// </summary>
    public ObservableCollection<ScopeDockViewModel> FloatingViews { get; } = [];

    /// <summary>Whether any open view the declutter level shows sits in the dock; the dock is hidden otherwise.</summary>
    public bool HasDockedViews => DockViews.Count > 0;

    /// <summary>The open views' names, docked or floating, in dock order.</summary>
    public IReadOnlyList<string> OpenViews => [.. _openViews.Select(v => v.Name)];

    /// <summary>Whether the SSA's 1 s clock is running. Test seam.</summary>
    internal bool IsClockRunning => _ssa.IsClockRunning;

    /// <summary>
    /// Whether <paramref name="name"/> names a view (<c>ssa</c>, <c>ca</c>, <c>rpoq</c>, <c>crr</c>, <c>wxr</c>, <c>altim</c> or
    /// <c>code</c> or <c>check</c>; lowercase).
    /// </summary>
    public static bool IsViewName(string name) =>
        name
            is ScopeToolbarButtons.ViewSsaName
                or ScopeToolbarButtons.ViewCaName
                or ScopeToolbarButtons.ViewRpoQueueName
                or ScopeToolbarButtons.ViewCrrName
                or ScopeToolbarButtons.ViewWxReportName
                or ScopeToolbarButtons.ViewAltimSetName
                or ScopeToolbarButtons.ViewCodeName
                or ScopeToolbarButtons.ViewCheckName;

    /// <summary>Whether the view named <paramref name="name"/> is open.</summary>
    public bool IsViewOpen(string name) => _openViews.Any(v => v.Name == name);

    /// <summary>
    /// Opens or closes the view named <paramref name="name"/>, at the place it has; setting the state it has changes nothing.
    /// </summary>
    /// <exception cref="ArgumentException">The name is no view (<see cref="IsViewName"/>).</exception>
    public void SetViewOpen(string name, bool open)
    {
        ScopeDockViewModel view = ViewNamed(name);
        if (_openViews.Contains(view) == open)
        {
            return;
        }

        if (open)
        {
            Open(view);
        }
        else
        {
            view.StopReading();
            _openViews.Remove(view);
        }

        SyncViewCollections();
    }

    /// <summary>
    /// Opens the view named <paramref name="name"/> if it is closed, then floats it at <paramref name="place"/>, or docks it
    /// when <paramref name="place"/> is null.
    /// </summary>
    /// <exception cref="ArgumentException">The name is no view (<see cref="IsViewName"/>).</exception>
    public void SetViewPlace(string name, ScopePlacement? place)
    {
        ScopeDockViewModel view = ViewNamed(name);
        if (!_openViews.Contains(view))
        {
            Open(view);
        }

        view.Place = place;
        SyncViewCollections();
    }

    /// <summary>Whether the Check List view is open showing <paramref name="list"/>.</summary>
    public bool IsCheckListShown(EramCheckList list) => (CheckList == list) && IsViewOpen(ScopeToolbarButtons.ViewCheckName);

    /// <summary>Shows <paramref name="list"/> in the Check List view, opening the view at its place if it is closed.</summary>
    public void ShowCheckList(EramCheckList list)
    {
        CheckList = list;
        SetViewOpen(ScopeToolbarButtons.ViewCheckName, true);

        // The toolbars redraw their lit buttons on OpenViews, which a switch of list in the open view does not change by itself.
        SyncViewCollections();
    }

    /// <summary>
    /// Opens exactly the views named in <paramref name="names"/> and closes the others; an unknown name is ignored. The Check
    /// List view is left as it is: a pref set never holds it open, as CRC never saves its active check list.
    /// </summary>
    public void ApplyOpenViews(IEnumerable<string> names)
    {
        HashSet<string> wanted = new(names, StringComparer.Ordinal);
        foreach (ScopeDockViewModel view in _allViews.Where(v => v.Name != ScopeToolbarButtons.ViewCheckName))
        {
            SetViewOpen(view.Name, wanted.Contains(view.Name));
        }
    }

    /// <summary>
    /// Gives the view named <paramref name="name"/> <paramref name="place"/> without opening it: a closed view keeps the
    /// place it floats at when it opens, and a null place docks it.
    /// </summary>
    /// <exception cref="ArgumentException">The name is no view (<see cref="IsViewName"/>).</exception>
    internal void RestoreViewPlace(string name, ScopePlacement? place)
    {
        ViewNamed(name).Place = place;
        SyncViewCollections();
    }

    [MemberNotNull(nameof(_ssa), nameof(_allViews))]
    private void InitViews()
    {
        _ssa = new SsaViewModel(this) { Place = new ScopePlacement(ScopeCorner.TopLeft, 8, 8) };
        _allViews =
        [
            _ssa,
            new ConflictListViewModel(this),
            new RpoQueueViewModel(this),
            new CrrViewModel(this),
            new WxReportViewModel(this),
            new AltimSetViewModel(this),
            new BeaconCodeViewModel(this),
            new CheckListViewModel(this) { Place = new ScopePlacement(ScopeCorner.TopLeft, 20, 110) },
        ];
        SetViewOpen(ScopeToolbarButtons.ViewSsaName, true);
    }

    private ScopeDockViewModel ViewNamed(string name) =>
        _allViews.FirstOrDefault(v => v.Name == name) ?? throw new ArgumentException($"Unknown scope view '{name}'.", nameof(name));

    /// <summary>Starts <paramref name="view"/> reading and puts it among the open views, in dock order.</summary>
    private void Open(ScopeDockViewModel view)
    {
        view.StartReading();
        _openViews.Insert(_allViews.Take(Array.IndexOf(_allViews, view)).Count(_openViews.Contains), view);
    }

    /// <summary>Rebuilds the docked and floating projections of the open views, after an open, a close or a place change.</summary>
    private void SyncViewCollections()
    {
        Project(DockViews, v => (v.Place is null) && IsViewShown(v));
        Project(FloatingViews, v => (v.Place is not null) && IsViewShown(v));
        OnPropertyChanged(nameof(OpenViews));
        OnPropertyChanged(nameof(HasDockedViews));
    }

    /// <summary>Whether the declutter level shows <paramref name="view"/>: every view but the CRR view while it hides that.</summary>
    private bool IsViewShown(ScopeDockViewModel view) => !(HidesCrrView && (view.Name == ScopeToolbarButtons.ViewCrrName));

    /// <summary>Makes <paramref name="target"/> the open views that <paramref name="keep"/> keeps; an unchanged list is left alone.</summary>
    private void Project(ObservableCollection<ScopeDockViewModel> target, Func<ScopeDockViewModel, bool> keep)
    {
        ScopeDockViewModel[] wanted = [.. _openViews.Where(keep)];
        if (target.SequenceEqual(wanted))
        {
            return;
        }

        target.Clear();
        foreach (ScopeDockViewModel view in wanted)
        {
            target.Add(view);
        }
    }

    /// <summary>
    /// Replaces ERAM's three lists with <paramref name="set"/>'s: its stations as WR and AR take them (three or four letters or
    /// digits, as their ICAO id), its codes four octal digits, nine at most, each once. Anything else is dropped, with one
    /// warning naming the set and what was dropped.
    /// </summary>
    private void ApplyEramLists(ScopePrefSet set)
    {
        List<string> dropped = [];
        EramWeatherReports = ValidStations(set.EramWeatherReports, dropped);
        EramAltimeters = ValidStations(set.EramAltimeters, dropped);
        EramBeaconCodes = ValidCodes(set.EramBeaconCodes, dropped);
        if (dropped.Count > 0)
        {
            Log.PrefSetHoldsERAMListEntries(set.Name, string.Join(", ", dropped));
        }
    }

    // The saved stations WR and AR would take, as their ICAO ids, each once; the others go to dropped.
    private static List<string> ValidStations(IReadOnlyList<string>? stations, List<string> dropped)
    {
        List<string> valid = [];
        foreach (string station in stations ?? [])
        {
            string upper = station.ToUpperInvariant();
            if (StationFormatError(upper) is not null)
            {
                dropped.Add(station);
            }
            else
            {
                string icao = MetarParser.ToIcao(upper);
                if (!valid.Contains(icao))
                {
                    valid.Add(icao);
                }
            }
        }

        return valid;
    }

    // The saved codes that are four octal digits, each once, nine at most; the others go to dropped.
    private static List<string> ValidCodes(IReadOnlyList<string>? codes, List<string> dropped)
    {
        List<string> valid = [];
        foreach (string code in codes ?? [])
        {
            if (!IsOctalCode(code) || (valid.Count == MaxEramBeaconCodes))
            {
                dropped.Add(code);
            }
            else if (!valid.Contains(code))
            {
                valid.Add(code);
            }
        }

        return valid;
    }

    /// <summary>Whether <paramref name="code"/> is a beacon code: four octal digits.</summary>
    internal static bool IsOctalCode(string code) => (code.Length == 4) && code.All(c => c is >= '0' and <= '7');

    /// <summary>Stops every view's clock and subscriptions, as the Scope closes.</summary>
    private void StopViews()
    {
        foreach (ScopeDockViewModel view in _allViews)
        {
            view.StopReading();
        }
    }
}

/// <summary>
/// One view of the Scope, shown as a card: its name (as <c>.view</c> takes it), its title, its place, and its close and
/// dock actions. A view reads its data only while open.
/// </summary>
public abstract partial class ScopeDockViewModel(ScopeViewModel scope, string name, string title) : ObservableObject
{
    /// <summary>Where the view floats on the scope, or null while it sits in the dock; it survives the view closing.</summary>
    [ObservableProperty]
    private ScopePlacement? _place;

    /// <summary>The Scope the view belongs to.</summary>
    public ScopeViewModel Scope { get; } = scope;

    /// <summary>The view's name, as <c>.view</c> takes it.</summary>
    public string Name { get; } = name;

    private string _title = title;

    /// <summary>The title the card's header shows; a view whose title carries live data sets it.</summary>
    public string Title
    {
        get => _title;
        protected set => SetProperty(ref _title, value);
    }

    /// <summary>Starts reading the view's data, as the view opens.</summary>
    internal abstract void StartReading();

    /// <summary>Stops reading the view's data, as the view closes or the Scope closes.</summary>
    internal abstract void StopReading();

    /// <summary>Closes the view through <c>.view {name} off</c>, as the card's close button does.</summary>
    [RelayCommand]
    private void Close() => Scope.RunCommand(ScopeToolbarButtons.ViewCommand(Name, false));

    /// <summary>Returns the view to the dock through <c>.view {name} dock</c>, as a floating card's dock button does.</summary>
    [RelayCommand]
    private void Dock() => Scope.RunCommand(ScopeToolbarButtons.ViewDockCommand(Name));
}

internal static partial class ScopeViewModelViewsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Pref set '{Name}' holds ERAM list entries that are no station or beacon code, or codes past nine ({Values}); ignoring them"
    )]
    internal static partial void PrefSetHoldsERAMListEntries(this ILogger logger, string? name, string values);
}
