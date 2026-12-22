using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The YAAT Scope window's view model. It keeps its own centre, range, map toggles, brightness and datablock state; nothing
/// is shared with another view. At every facility load of the Scope's map source (<see cref="MainViewModel.ScopeMaps"/>) it
/// takes the facility's map toggles, brightness categories, centre (the ERAM display's own under the ERAM profile when the
/// server sends one) and MVA-tint default, and opens at its profile's default range (<see cref="DefaultRangeOf"/>), keeping on
/// the maps that were on. The selection is the app-wide one: a pick here sets <see cref="MainViewModel.SelectedAircraft"/>, and
/// a pick anywhere else shows here.
/// </summary>
public sealed partial class ScopeViewModel : ObservableObject, IDisposable
{
    /// <summary>The range the scope opens at, and returns to at every facility load, on STARS and Mixed.</summary>
    public const double DefaultRangeNm = 40;

    /// <summary>
    /// The range the scope opens at, and returns to at every facility load, on ERAM: CRC's <c>EramDisplaySettings.Range</c>
    /// (300 NM).
    /// </summary>
    public const double EramDefaultRangeNm = 300;

    /// <summary>The scope's least range, in NM, on STARS and Mixed: CRC STARS's.</summary>
    public const double MinRangeNm = 0.125;

    /// <summary>The scope's greatest range, in NM, on STARS and Mixed: CRC STARS's.</summary>
    public const double MaxRangeNm = 256;

    /// <summary>
    /// The scope's least range, in NM, on ERAM: CRC's <c>DisplayTypeExtensions.MinRange</c> for <c>DisplayType.Eram</c>
    /// (Vatsim.Nas.Render.Engine/DisplayTypeExtensions.cs).
    /// </summary>
    public const double EramMinRangeNm = 0.25;

    /// <summary>
    /// The scope's greatest range, in NM, on ERAM: CRC's <c>DisplayTypeExtensions.MaxRange</c> for <c>DisplayType.Eram</c>
    /// (Vatsim.Nas.Render.Engine/DisplayTypeExtensions.cs).
    /// </summary>
    public const double EramMaxRangeNm = 1300;

    /// <summary>The range, in NM, a scope on <paramref name="kind"/> opens at and returns to at every facility load.</summary>
    internal static double DefaultRangeOf(ScopeProfileKind kind) => (kind == ScopeProfileKind.Eram) ? EramDefaultRangeNm : DefaultRangeNm;

    /// <summary>The least range, in NM, a scope on <paramref name="kind"/> takes.</summary>
    internal static double MinRangeOf(ScopeProfileKind kind) => (kind == ScopeProfileKind.Eram) ? EramMinRangeNm : MinRangeNm;

    /// <summary>The greatest range, in NM, a scope on <paramref name="kind"/> takes.</summary>
    internal static double MaxRangeOf(ScopeProfileKind kind) => (kind == ScopeProfileKind.Eram) ? EramMaxRangeNm : MaxRangeNm;

    /// <summary>The range, in NM, this scope opens at and returns to at every facility load, under its profile.</summary>
    internal double ProfileDefaultRangeNm => DefaultRangeOf(ProfileKind);

    /// <summary>The least range, in NM, this scope takes under its profile.</summary>
    internal double ProfileMinRangeNm => MinRangeOf(ProfileKind);

    /// <summary>The greatest range, in NM, this scope takes under its profile.</summary>
    internal double ProfileMaxRangeNm => MaxRangeOf(ProfileKind);

    private bool _isSyncingSelection;

    // The aircraft whose PropertyChanged feeds SelectedOwnerTemplateId: the selected track, while one is selected.
    private AircraftModel? _ownerTrack;

    /// <summary>Whether <see cref="Dispose"/> has run; a second call changes nothing and saves nothing.</summary>
    private bool _disposed;

    /// <summary>True from a seed by the map source's catalogue until the source is cleared.</summary>
    private bool _isSeeded;

    /// <summary>The centre the latest seed put the scope at, or where a late recentre moved it since; null before the first seed.</summary>
    private (double Lat, double Lon)? _seededCenter;

    /// <summary>The range the latest seed put the scope at, or null before the first seed.</summary>
    private double? _seededRange;

    [ObservableProperty]
    private double _centerLat;

    [ObservableProperty]
    private double _centerLon;

    [ObservableProperty]
    private double _rangeNm = DefaultRangeNm;

    [ObservableProperty]
    private AircraftModel? _selectedAircraft;

    /// <summary>The GeoMap id last chosen (<see cref="SetEramGeoMap"/>), which may name no loaded GeoMap; null for the first.</summary>
    private string? _eramGeoMapId;

    private EramGeoMapConfig? _currentEramGeoMap;

    /// <summary>
    /// The video maps the scope draws, each from the video-map cache: the current ERAM GeoMap's (<see cref="CurrentEramGeoMap"/>)
    /// in its order while the profile is ERAM and there is one, else the maps of the scope's own on toggles
    /// (<see cref="MapToggles"/>) in STARS id order.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<VideoMapData> _videoMaps = [];

    /// <summary>
    /// The ERAM GeoMap the scope draws under the ERAM profile: of the map source's GeoMaps, the one the chosen id names,
    /// else the first in the config's order; null when the source has none.
    /// </summary>
    public EramGeoMapConfig? CurrentEramGeoMap
    {
        get => _currentEramGeoMap;
        private set
        {
            if (SetProperty(ref _currentEramGeoMap, value))
            {
                OnPropertyChanged(nameof(EramDrawFilters));
                OnPropertyChanged(nameof(EramDrawBcgBrightness));
            }
        }
    }

    /// <summary>The highest ERAM GeoMap filter number a Scope can turn on; filter 0 has no button and always draws.</summary>
    internal const int MaxEramFilter = 40;

    /// <summary>Every ERAM GeoMap filter a Scope can turn on, 1 to <see cref="MaxEramFilter"/>, one bit per filter number.</summary>
    private const ulong AllEramFilters = ((1UL << (MaxEramFilter + 1)) - 1) & ~1UL;

    private ulong _eramActiveFilters;

    /// <summary>
    /// The ERAM GeoMap filters that are on, one bit per filter number (bits 1 to 40 only), for the Scope as a whole rather
    /// than per GeoMap: none on a fresh Scope, so only filter 0 draws. MR clears them, a pref set sets the ones it saved.
    /// </summary>
    public ulong EramActiveFilters
    {
        get => _eramActiveFilters;
        private set
        {
            if (SetProperty(ref _eramActiveFilters, value & AllEramFilters))
            {
                OnPropertyChanged(nameof(EramDrawFilters));
            }
        }
    }

    /// <summary>
    /// The filters the drawn video maps' lines are tested against: <see cref="EramActiveFilters"/> while the Scope shows an
    /// ERAM GeoMap (<see cref="ShowsEramGeoMap"/>), else null, and every line draws (STARS, Mixed, ERAM with no GeoMap).
    /// </summary>
    public ulong? EramDrawFilters => ShowsEramGeoMap ? EramActiveFilters : null;

    /// <summary>Turns ERAM GeoMap filter <paramref name="filter"/> (1 to 40) on when it is off, off when it is on.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="filter"/> is outside 1 to 40.</exception>
    internal void ToggleEramFilter(int filter)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(filter, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(filter, MaxEramFilter);
        EramActiveFilters ^= 1UL << filter;
    }

    /// <summary>Whether ERAM GeoMap filter <paramref name="filter"/> is on; false for a number outside 1 to 40.</summary>
    internal bool IsEramFilterOn(int filter) => (filter is >= 1 and <= MaxEramFilter) && ((EramActiveFilters & (1UL << filter)) != 0);

    /// <summary>The highest ERAM GeoMap BCG (brightness control group) number; BCGs run 1 to 40.</summary>
    internal const int MaxEramBcg = 40;

    /// <summary>The brightness every ERAM BCG opens at and <c>.scope brite default</c> resets it to, as CRC's.</summary>
    internal const int DefaultEramBcgBrightness = 12;

    /// <summary>The highest brightness of an ERAM BCG; the lowest is 0, which draws nothing.</summary>
    internal const int MaxEramBcgBrightness = 100;

    /// <summary>How far one MAP BRIGHT step moves an ERAM BCG's brightness, as CRC's.</summary>
    internal const int EramBcgStep = 2;

    private static readonly IReadOnlyList<int> DefaultEramBcgs = Array.AsReadOnly(Enumerable.Repeat(DefaultEramBcgBrightness, MaxEramBcg).ToArray());

    private IReadOnlyList<int> _eramBcgBrightness = DefaultEramBcgs;

    /// <summary>
    /// The brightness of each ERAM GeoMap BCG, 0 to 100, index 0 holding BCG 1: for the Scope as a whole rather than per
    /// GeoMap, all <see cref="DefaultEramBcgBrightness"/> on a fresh Scope. MR leaves them, <c>.scope brite default</c> resets
    /// them, a pref set sets the ones it saved. Every change is a new list, so a reader can compare by reference.
    /// </summary>
    public IReadOnlyList<int> EramBcgBrightness
    {
        get => _eramBcgBrightness;
        private set
        {
            if (!_eramBcgBrightness.SequenceEqual(value))
            {
                _eramBcgBrightness = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EramDrawBcgBrightness));
            }
        }
    }

    /// <summary>
    /// The BCG brightness the drawn video maps' lines take: <see cref="EramBcgBrightness"/> while the Scope shows an ERAM
    /// GeoMap (<see cref="ShowsEramGeoMap"/>), else null, and the maps draw by MAP A and MAP B (STARS, Mixed, ERAM with no
    /// GeoMap).
    /// </summary>
    public IReadOnlyList<int>? EramDrawBcgBrightness => ShowsEramGeoMap ? EramBcgBrightness : null;

    /// <summary>Sets ERAM GeoMap BCG <paramref name="bcg"/> (1 to 40) to <paramref name="value"/> (0 to 100).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bcg"/> is outside 1 to 40, or the value outside 0 to 100.</exception>
    internal void SetEramBcgBrightness(int bcg, int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bcg, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bcg, MaxEramBcg);
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxEramBcgBrightness);
        int[] next = [.. EramBcgBrightness];
        next[bcg - 1] = value;
        EramBcgBrightness = Array.AsReadOnly(next);
    }

    /// <summary>The brightness of ERAM GeoMap BCG <paramref name="bcg"/> (1 to 40).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bcg"/> is outside 1 to 40.</exception>
    internal int EramBcgBrightnessOf(int bcg)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bcg, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bcg, MaxEramBcg);
        return EramBcgBrightness[bcg - 1];
    }

    /// <summary>Sets every ERAM GeoMap BCG back to <see cref="DefaultEramBcgBrightness"/>.</summary>
    internal void ResetEramBcgBrightness() => EramBcgBrightness = DefaultEramBcgs;

    /// <summary>
    /// Chooses the ERAM GeoMap by id (null for the first) and redraws; an id the map source's GeoMaps lack resolves to the
    /// first, and a later load resolves the same id against its own GeoMaps.
    /// </summary>
    internal void SetEramGeoMap(string? id)
    {
        _eramGeoMapId = id;
        ResolveEramGeoMap();
        OnMapsChanged();
    }

    // CurrentEramGeoMap from the map source's GeoMaps and the chosen id: null with none, else the id's GeoMap or the first.
    private void ResolveEramGeoMap()
    {
        IReadOnlyList<EramGeoMapConfig> geoMaps = Main.ScopeMaps.EramGeoMaps;
        CurrentEramGeoMap = (geoMaps.Count == 0) ? null : (geoMaps.FirstOrDefault(g => g.Id == _eramGeoMapId) ?? geoMaps[0]);
    }

    /// <summary>Brightness category ("A" or "B") by video map id, copied with the maps.</summary>
    [ObservableProperty]
    private IReadOnlyDictionary<string, string> _brightnessLookup = new Dictionary<string, string>();

    /// <summary>Whether the scope tints altitudes against the MVA, set to the map source's default at every seed.</summary>
    [ObservableProperty]
    private bool _showMvaHints;

    /// <summary>
    /// Id of the datablock template the scope draws (<see cref="ScopeTemplates"/>): the EuroScope template on every track while
    /// the datablock setting is <see cref="ScopeDatablockKind.EuroScope"/>, else the profile's own
    /// (<see cref="ScopeProfilePicker.TemplateIdFor"/>), so the STARS template until the room has a profile, since the scope
    /// runs the STARS profile then. It raises PropertyChanged whenever the profile or the datablock setting changes.
    /// </summary>
    public string TemplateId =>
        (DatablockKind == ScopeDatablockKind.EuroScope) ? ScopeTemplates.EuroScopeId : ScopeProfilePicker.TemplateIdFor(ProfileKind);

    /// <summary>
    /// Id of the template the scope's target symbols follow: the profile's own (<see cref="ScopeProfilePicker.TemplateIdFor"/>,
    /// resolved per track under Mixed), whatever the datablock setting. It raises PropertyChanged whenever the profile changes.
    /// </summary>
    public string SymbolTemplateId => ScopeProfilePicker.TemplateIdFor(ProfileKind);

    /// <summary>
    /// The position the scope is viewed from: the main view model's active position, rebuilt whenever its TCP, position or
    /// acting callsign/facility changes.
    /// </summary>
    [ObservableProperty]
    private ScopeViewer _viewer;

    /// <summary>
    /// Seeds the scope from the map source now when its latest load is over, otherwise at its next load; it then reseeds at
    /// every load, empties its maps when the source is cleared and follows a late recentre while the user has not moved it.
    /// The scope saves and restores its state in the slot <paramref name="ordinal"/> of its Radar settings key: the student
    /// position's callsign, else the scenario id when it is file-safe.
    /// </summary>
    /// <param name="main">The main view model.</param>
    /// <param name="prefStore">The pref-set store <c>.scope pref</c> reads and writes, or null when prefs are unavailable.</param>
    /// <param name="profileStore">The profile files the scope reads its profiles from, or null to use the shipped profiles.</param>
    /// <param name="ordinal">The Scope window's number: 1 for the primary Scope, n for extra window #n.</param>
    public ScopeViewModel(MainViewModel main, ScopePrefSetStore? prefStore, ScopeProfileStore? profileStore, int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ordinal, ScopePrefSetStore.PrimarySlot);
        Ordinal = ordinal;
        Main = main;
        PrefStore = prefStore;
        ProfileStore = profileStore;
        _selectedAircraft = main.SelectedAircraft;
        WatchOwnerTrack(_selectedAircraft);
        _dbSettings = ScopeDbSettings.FromPreferences(main.Preferences);
        _deconflictMode = main.Preferences.RadarDeconflictMode;
        _viewer = BuildViewer(main);
        main.PropertyChanged += OnMainPropertyChanged;
        main.Measure.PropertyChanged += OnMeasurePropertyChanged;
        main.ScopeMaps.Loaded += OnMapSourceLoaded;
        main.ScopeMaps.Cleared += OnMapSourceCleared;
        main.ScopeMaps.PropertyChanged += OnMapSourcePropertyChanged;
        InitViews();
        InitProfile();
        if ((main.ScopeMaps.IsReady) && (main.ScopeMaps.HasCatalogue))
        {
            SeedFromMapSource();
        }
    }

    /// <summary>
    /// Whether a pref set or saved state applied now would be held until the next seed: the map source has not seeded the
    /// scope yet, or it has a load in flight whose seed would overwrite the set.
    /// </summary>
    internal bool IsWaitingForMapSource => (!_isSeeded) || Main.ScopeMaps.IsLoading;

    /// <summary>The main view model: the traffic, the preferences and the app-wide selection.</summary>
    public MainViewModel Main { get; }

    /// <summary>
    /// The Scope window's number: 1 for the primary Scope, n for extra window #n. It names the slot of the student position
    /// callsign the Scope's current state saves in, so each window keeps its own.
    /// </summary>
    public int Ordinal { get; }

    /// <summary>Whether the Scope was disposed: its window closed for good, or the app exited.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>The traffic the scope draws.</summary>
    public ObservableCollection<AircraftModel> Aircraft => Main.Aircraft;

    /// <summary>The user's preferences; the scope seeds <see cref="DbSettings"/> from them once.</summary>
    public UserPreferences Preferences => Main.Preferences;

    /// <summary>The scope's own per-callsign datablock state; the scope places each block from it.</summary>
    public ScopeDataBlockViewState DataBlockState { get; } = new();

    /// <summary>Selects the aircraft with <paramref name="callsign"/>, as a left click on it does; an unknown callsign changes nothing.</summary>
    public void SelectAircraft(string callsign)
    {
        AircraftModel? ac = FindAircraft(callsign);
        if (ac is not null)
        {
            SelectedAircraft = ac;
        }
    }

    /// <summary>
    /// Toggles the instructor's local dwell lock of the aircraft with <paramref name="callsign"/>, as a click on its ERAM block's
    /// Field A does: the block holds at Dwell on this scope only, and nothing is sent to the server. A block the student's CRC
    /// already locks for the viewer's ERAM sector gains no local lock, since it is at Dwell already; a local lock is always
    /// released.
    /// </summary>
    public void ToggleDwellLock(string callsign)
    {
        if (!DataBlockState.DwellLockedCallsigns.Contains(callsign) && (FindAircraft(callsign) is { } ac) && EramDwellLock.IsDwellLocked(ac, Viewer))
        {
            return;
        }

        DataBlockState.ToggleDwellLock(callsign);
    }

    /// <summary>
    /// Toggles the highlight of the aircraft's block on this scope, as a middle click on a STARS or EuroScope block does; the
    /// scope's own state, never another view's.
    /// </summary>
    public void ToggleHighlight(string callsign) => DataBlockState.ToggleHighlight(callsign);

    /// <summary>The aircraft with <paramref name="callsign"/>, or null.</summary>
    public AircraftModel? FindAircraft(string callsign) => Main.Aircraft.FirstOrDefault(a => a.Callsign == callsign);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SaveState();
        Main.PropertyChanged -= OnMainPropertyChanged;
        Main.Measure.PropertyChanged -= OnMeasurePropertyChanged;
        WatchOwnerTrack(null);

        ClearMinSep();
        Main.ScopeMaps.Loaded -= OnMapSourceLoaded;
        Main.ScopeMaps.Cleared -= OnMapSourceCleared;
        Main.ScopeMaps.PropertyChanged -= OnMapSourcePropertyChanged;
        StopViews();
    }

    // Watches one track's owner kind, which picks a Mixed or EuroScope entry's dialect and label (SelectedOwnerTemplateId): a
    // track the server hands to another kind of owner redraws them at once, without a keystroke.
    private void WatchOwnerTrack(AircraftModel? ac)
    {
        if (_ownerTrack is { } previous)
        {
            previous.PropertyChanged -= OnSelectedOwnerTrackPropertyChanged;
        }

        _ownerTrack = ac;
        ac?.PropertyChanged += OnSelectedOwnerTrackPropertyChanged;
    }

    partial void OnSelectedAircraftChanged(AircraftModel? value)
    {
        WatchOwnerTrack(value);
        OnPropertyChanged(nameof(SelectedOwnerTemplateId));

        if (!_isSyncingSelection)
        {
            Main.SelectedAircraft = value;
        }
    }

    // The selected track's owner changed: its owner kind redraws the entry's dialect and label.
    private void OnSelectedOwnerTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AircraftModel.Owner) or nameof(AircraftModel.OwnerSectorCode))
        {
            OnPropertyChanged(nameof(SelectedOwnerTemplateId));
        }
    }

    /// <summary>
    /// Takes the map source's maps (keeping on the maps that were on, by map id), brightness categories, MVA-tint default and
    /// centre, opens at the profile's default range (<see cref="ProfileDefaultRangeNm"/>), then applies a pref set held while
    /// the scope waited.
    /// </summary>
    private void SeedFromMapSource()
    {
        ScopeMapSource source = Main.ScopeMaps;
        _isSeeded = true;
        BrightnessLookup = new Dictionary<string, string>(source.BrightnessLookup);
        ResolveEramGeoMap();
        SeedMaps(source.Maps);
        ShowMvaHints = source.ShowMvaHintsDefault;
        RangeNm = ProfileDefaultRangeNm;
        _seededRange = RangeNm;
        (CenterLat, CenterLon) = SeededCenter();
        _seededCenter = (CenterLat, CenterLon);
        CenterRangeRing();
        ApplyPendingPrefSet();
    }

    // The centre a seed or a reset puts the scope at: the ERAM display's centre under the ERAM profile when the server sends
    // one, else the map source's own centre (the primary airport, else the first STARS area's).
    private (double Lat, double Lon) SeededCenter()
    {
        ScopeMapSource source = Main.ScopeMaps;
        return ((ProfileKind == ScopeProfileKind.Eram) && (source.EramCenter is { } eramCenter))
            ? (eramCenter.Lat, eramCenter.Lon)
            : (source.CenterLat, source.CenterLon);
    }

    private void OnMapSourceLoaded(object? sender, EventArgs e) => SeedFromMapSource();

    /// <summary>
    /// Empties the scope's maps and makes it unseeded again, so a set applied before the next load holds its maps, range
    /// and centre for that load's seed.
    /// </summary>
    private void OnMapSourceCleared(object? sender, EventArgs e)
    {
        _isSeeded = false;
        ClearSeededMaps();
    }

    private void OnMapSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ScopeMapSource.CenterLat) or nameof(ScopeMapSource.CenterLon):
                FollowLateRecentre();
                SyncOffCenter();
                break;
            case nameof(ScopeMapSource.IsLoading):
                OnMapSourceLoadEnded();
                break;
            case nameof(ScopeMapSource.Fixes):
                OnMapSourceFixesChanged();
                break;
        }
    }

    /// <summary>
    /// Once a load ends with no new catalogue (no maps, or the fetch failed) while an older one stands: a scope opened
    /// during the load seeds from the standing catalogue, and a seeded one applies the part of a set held during the load
    /// against its current toggles. A load that seeded did both already; a cleared source keeps the held part for the next
    /// seed.
    /// </summary>
    private void OnMapSourceLoadEnded()
    {
        ScopeMapSource source = Main.ScopeMaps;
        if ((source.IsLoading) || (!source.HasCatalogue))
        {
            return;
        }

        if (_isSeeded)
        {
            ApplyPendingPrefSet();
        }
        else if (source.IsReady)
        {
            SeedFromMapSource();
        }
    }

    /// <summary>
    /// Follows the map source's late recentre while the scope is still at its seeded centre and range; a scope the user
    /// panned or zoomed since stays where it is.
    /// </summary>
    private void FollowLateRecentre()
    {
        if (
            (_seededCenter is not { } seeded)
            || (CenterLat != seeded.Lat)
            || (CenterLon != seeded.Lon)
            || (_seededRange is not { } seededRange)
            || (RangeNm != seededRange)
        )
        {
            return;
        }

        (CenterLat, CenterLon) = SeededCenter();
        _seededCenter = (CenterLat, CenterLon);
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SelectedAircraft):
                _isSyncingSelection = true;
                SelectedAircraft = Main.SelectedAircraft;
                _isSyncingSelection = false;
                break;
            case nameof(MainViewModel.ActiveTcp)
            or nameof(MainViewModel.ActivePosition)
            or nameof(MainViewModel.ActingCallsign)
            or nameof(MainViewModel.ActingTrackFacilityId):
                Viewer = BuildViewer(Main);
                break;
            case nameof(MainViewModel.ScopeProfile):
                OnMainScopeProfileChanged();
                break;
            case nameof(MainViewModel.ScopeDatablock):
                DatablockKind = Main.ScopeDatablock;
                break;
        }
    }

    /// <summary>
    /// The viewer <paramref name="main"/>'s active position names: the acting position as <c>MenuSession.Acting</c> builds it,
    /// and the position's track facility (else its listing facility) and ERAM sector id; the same facility is its STARS
    /// facility when the position is a STARS one (<see cref="IsStarsPosition"/>).
    /// </summary>
    private static ScopeViewer BuildViewer(MainViewModel main)
    {
        ActingPosition? acting = string.IsNullOrEmpty(main.ActiveTcp)
            ? null
            : new ActingPosition(main.ActingCallsign, main.ActingTrackFacilityId, main.ActiveTcp);
        ActivePositionDto? position = main.ActivePosition;
        if ((acting is null) && (position is null))
        {
            return ScopeViewer.None;
        }

        string? facility = position?.TrackFacilityId ?? position?.FacilityId;
        return new ScopeViewer(acting, facility, position?.EramSectorId, IsStarsPosition(position) ? facility : null);
    }

    /// <summary>
    /// A position that is not an ARTCC one and has no ERAM sector (a TRACON, an ATCT, or a combined ATCT/TRACON or ATCT/RAPCON
    /// one, which arrives as <c>Other</c>): one that views STARS conflict alerts as its facility's.
    /// </summary>
    private static bool IsStarsPosition(ActivePositionDto? position) =>
        (position is not null)
        && (position.EramSectorId is null)
        && !string.Equals(position.PositionType, "Artcc", StringComparison.OrdinalIgnoreCase);
}
