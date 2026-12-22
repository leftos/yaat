using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's display state: its BRITE groups, its video-map toggles, its DB settings and top-down mode. Changed only by <c>.scope brite</c>,
/// <c>.scope map</c>, <c>.scope db</c> and <c>.scope tdm</c> (the toolbar and Ctrl+Shift+T run them) and by a pref-set load; never written to the
/// preferences, never sent to the server.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>Set while <see cref="ClearMaps"/> turns every toggle off, so the maps are recomputed once.</summary>
    private bool _isClearingMaps;

    /// <summary>The scope's BRITE groups, opening at <see cref="ScopeBrightness.Default"/>.</summary>
    [ObservableProperty]
    private ScopeBrightness _brightness = ScopeBrightness.Default;

    /// <summary>The scope's DB settings, seeded once from the preferences when the scope opens.</summary>
    [ObservableProperty]
    private ScopeDbSettings _dbSettings;

    /// <summary>
    /// Whether top-down mode is on: the scope then draws aircraft on the ground (with the ground-target block on the STARS
    /// and ERAM templates), airborne ones below the display floor (with the ordinary block) and the TDM-only maps that are
    /// on. A display setting, kept in pref sets and the saved state.
    /// </summary>
    [ObservableProperty]
    private bool _isTdm;

    /// <summary>
    /// The scope's own video-map toggles, one per catalogue map, rebuilt from the map source's maps at every seed: the map
    /// group's maps first, in group order, then the rest in STARS id order. A change to the list or to a toggle's state
    /// raises <see cref="ObservableObject.PropertyChanged"/> for this property.
    /// </summary>
    public ObservableCollection<ScopeMapToggle> MapToggles { get; } = [];

    private IReadOnlyList<ScopeMapToggle?> _mapGroupSlots = [];

    /// <summary>
    /// The map source's map group (the student position's STARS map group, else the facility's) slot by slot: the toggle of
    /// each slot's map, null for an empty slot or an id the catalogue lacks; empty with no group. Rebuilt with
    /// <see cref="MapToggles"/> at every seed. The STARS DCB's Main page shows slots 0 to 5, its MAPS submenu slots 6 to 37.
    /// </summary>
    public IReadOnlyList<ScopeMapToggle?> MapGroupSlots
    {
        get => _mapGroupSlots;
        private set => SetProperty(ref _mapGroupSlots, value);
    }

    /// <summary>
    /// The map ids of <see cref="MapToggles"/> that are TDM-only, derived when the toggles are seeded; the canvas leaves those
    /// maps out of its frame while top-down mode is off.
    /// </summary>
    [ObservableProperty]
    private IReadOnlySet<string> _tdmOnlyMapIds = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="item"/> names a DB on/off item (<c>4thline</c>, <c>dwell</c>, <c>atpa</c>, <c>alertcones</c>,
    /// <c>monitorcones</c>, <c>caring</c>, <c>satcomm</c>; lowercase).
    /// </summary>
    public static bool IsDbToggleItem(string item) =>
        item
            is ScopeToolbarButtons.DbLine4Item
                or ScopeToolbarButtons.DbDwellItem
                or ScopeToolbarButtons.DbAtpaItem
                or ScopeToolbarButtons.DbAtpaAlertConesItem
                or ScopeToolbarButtons.DbAtpaMonitorConesItem
                or ScopeToolbarButtons.DbCaRingItem
                or ScopeToolbarButtons.DbSatCommItem;

    /// <summary>
    /// Sets the BRITE group named <paramref name="group"/> (case-insensitive) to <paramref name="value"/>, as
    /// <c>.scope brite</c> does once it has checked both.
    /// </summary>
    /// <exception cref="ArgumentException">The group is unknown, or the value is outside its range.</exception>
    internal void SetBrightness(string group, int value)
    {
        ScopeBrightnessGroup found = ScopeBrightness.FindGroup(group) ?? throw new ArgumentException($"Unknown BRITE group: {group}", nameof(group));
        if (!found.Contains(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Outside {found.Name}'s {found.Min} to {found.Max}");
        }

        Brightness = found.With(Brightness, value);
    }

    /// <summary>Turns the map with STARS id <paramref name="starsId"/> on or off, as <c>.scope map</c> does.</summary>
    /// <returns>False when the scope has no toggle for that id.</returns>
    internal bool SetMapOn(int starsId, bool on)
    {
        if (MapToggles.FirstOrDefault(t => t.StarsId == starsId) is not { } toggle)
        {
            return false;
        }

        toggle.IsOn = on;
        return true;
    }

    /// <summary>Turns every map toggle off, as <c>.scope map clear</c> (the MAPS tray's CLR ALL) does.</summary>
    internal void ClearMaps()
    {
        _isClearingMaps = true;
        try
        {
            foreach (ScopeMapToggle toggle in MapToggles)
            {
                toggle.IsOn = false;
            }
        }
        finally
        {
            _isClearingMaps = false;
        }

        OnMapsChanged();
    }

    /// <summary>Sets the DB on/off item named <paramref name="item"/> (<see cref="IsDbToggleItem"/>), as <c>.scope db</c> does.</summary>
    /// <exception cref="ArgumentException">The item is no DB on/off item.</exception>
    internal void SetDbToggle(string item, bool on) =>
        DbSettings = item switch
        {
            ScopeToolbarButtons.DbLine4Item => DbSettings with { Line4 = on },
            ScopeToolbarButtons.DbDwellItem => DbSettings with { HoverDwell = on },
            ScopeToolbarButtons.DbAtpaItem => DbSettings with { Atpa = on },
            ScopeToolbarButtons.DbAtpaAlertConesItem => DbSettings with { AtpaAlertCones = on },
            ScopeToolbarButtons.DbAtpaMonitorConesItem => DbSettings with { AtpaMonitorCones = on },
            ScopeToolbarButtons.DbCaRingItem => DbSettings with { EramCaRing = on },
            ScopeToolbarButtons.DbSatCommItem => DbSettings with { SatComm = on },
            _ => throw new ArgumentException($"Unknown scope DB item: {item}", nameof(item)),
        };

    /// <summary>Sets the datablock point size, as <c>.scope db char</c> does.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The size is outside <see cref="ScopeDbSettings.MinCharSize"/> to <see cref="ScopeDbSettings.MaxCharSize"/>.
    /// </exception>
    internal void SetDbCharSize(int size) =>
        DbSettings = ScopeDbSettings.IsCharSize(size)
            ? DbSettings with
            {
                CharSize = size,
            }
            : throw new ArgumentOutOfRangeException(nameof(size), size, "Outside the CHAR size range");

    /// <summary>
    /// Rebuilds <see cref="MapToggles"/> from <paramref name="maps"/>, the map source's map group first, each on only when a
    /// toggle with its map id was on before, lays the group into <see cref="MapGroupSlots"/>, and redraws.
    /// </summary>
    private void SeedMaps(IReadOnlyList<ScopeMapInfo> maps)
    {
        var wasOn = MapToggles.Where(t => t.IsOn).Select(t => t.MapId).ToHashSet(StringComparer.Ordinal);
        RemoveMapToggles();
        IReadOnlyList<int?> group = Main.ScopeMaps.MapGroupMapIds;
        List<ScopeMapToggle> byStarsId = [.. maps.OrderBy(m => m.StarsId).Select(m => NewMapToggle(m, wasOn.Contains(m.MapId)))];
        foreach (ScopeMapToggle toggle in GroupFirst(byStarsId, group))
        {
            toggle.PropertyChanged += OnMapTogglePropertyChanged;
            MapToggles.Add(toggle);
        }

        MapGroupSlots = GroupSlots(byStarsId, group);
        TdmOnlyMapIds = MapToggles
            .Where(t => t.TdmOnly)
            .Select(t => t.MapId)
            .Concat(Main.ScopeMaps.EramGeoMapVideoMaps.Where(m => m.TdmOnly).Select(m => m.Id))
            .ToHashSet(StringComparer.Ordinal);
        OnMapsChanged();
    }

    private static ScopeMapToggle NewMapToggle(ScopeMapInfo map, bool isOn) =>
        new()
        {
            MapId = map.MapId,
            StarsId = map.StarsId,
            ShortName = map.ShortName,
            Name = map.Name,
            BrightnessCategory = map.BrightnessCategory,
            TdmOnly = map.TdmOnly,
            IsOn = isOn,
        };

    /// <summary>
    /// <paramref name="byStarsId"/> with the toggles whose STARS id <paramref name="group"/> names first, in the order of each
    /// id's first slot, then the rest in their STARS id order.
    /// </summary>
    private static IEnumerable<ScopeMapToggle> GroupFirst(IReadOnlyList<ScopeMapToggle> byStarsId, IReadOnlyList<int?> group)
    {
        var rank = new Dictionary<int, int>();
        for (int slot = 0; slot < group.Count; slot++)
        {
            if (group[slot] is { } starsId)
            {
                rank.TryAdd(starsId, slot);
            }
        }

        return byStarsId.OrderBy(t => rank.GetValueOrDefault(t.StarsId, int.MaxValue));
    }

    /// <summary>The toggle of each of <paramref name="group"/>'s slots, null for an empty slot or a STARS id no toggle has.</summary>
    private static ScopeMapToggle?[] GroupSlots(IReadOnlyList<ScopeMapToggle> byStarsId, IReadOnlyList<int?> group)
    {
        var byId = new Dictionary<int, ScopeMapToggle>();
        foreach (ScopeMapToggle toggle in byStarsId)
        {
            byId.TryAdd(toggle.StarsId, toggle);
        }

        return [.. group.Select(id => ((id is { } starsId) && byId.TryGetValue(starsId, out ScopeMapToggle? toggle)) ? toggle : null)];
    }

    /// <summary>
    /// Drops every map toggle and the maps they draw, as a cleared map source leaves the scope, and the current GeoMap with
    /// the source's GeoMaps (the chosen id stays for the next load).
    /// </summary>
    private void ClearSeededMaps()
    {
        RemoveMapToggles();
        ResolveEramGeoMap();
        MapGroupSlots = [];
        TdmOnlyMapIds = new HashSet<string>(StringComparer.Ordinal);
        VideoMaps = [];
        OnPropertyChanged(nameof(MapToggles));
    }

    private void RemoveMapToggles()
    {
        foreach (ScopeMapToggle toggle in MapToggles)
        {
            toggle.PropertyChanged -= OnMapTogglePropertyChanged;
        }

        MapToggles.Clear();
    }

    private void OnMapTogglePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName == nameof(ScopeMapToggle.IsOn)) && !_isClearingMaps)
        {
            OnMapsChanged();
        }
    }

    /// <summary>
    /// Redraws: under the ERAM profile with a current GeoMap, its maps in its video-map order; otherwise the on toggles'
    /// maps in STARS id order (a higher id paints over a lower one, whatever the toggle order). Each comes from the
    /// video-map cache, and a map the cache lacks is skipped. Then tells the toolbar.
    /// </summary>
    private void OnMapsChanged()
    {
        VideoMaps =
            ((ProfileKind == ScopeProfileKind.Eram) && (CurrentEramGeoMap is { } geoMap))
                ? CachedMaps(geoMap.VideoMapIds)
                : CachedMaps(MapToggles.Where(t => t.IsOn).OrderBy(t => t.StarsId).Select(t => t.MapId));
        OnPropertyChanged(nameof(MapToggles));

        // A profile switch changes whether the GeoMap's filters apply.
        OnPropertyChanged(nameof(EramDrawFilters));
        OnPropertyChanged(nameof(EramDrawBcgBrightness));
    }

    // The cached maps of mapIds in their order, skipping any the cache lacks.
    private List<VideoMapData> CachedMaps(IEnumerable<string> mapIds)
    {
        var maps = new List<VideoMapData>();
        foreach (string mapId in mapIds)
        {
            if (Main.GetCachedVideoMap(mapId) is { } map)
            {
                maps.Add(map);
            }
        }

        return maps;
    }
}

/// <summary>The Scope's DB settings. A data record: nothing here reads the preferences after <see cref="FromPreferences"/>.</summary>
/// <param name="Line4">4TH LINE: the ERAM line 4 falls back to the type and the destination when no HSF is set.</param>
/// <param name="HoverDwell">DWELL: the pointer dwells the block it is over; locked blocks dwell either way.</param>
/// <param name="Atpa">ATPA DIST: blocks show the ATPA in-trail distance. The text only: the cones have their own toggles.</param>
/// <param name="AtpaAlertCones">ALERT CONES: an ATPA pair in the Warning or Alert state draws its cone.</param>
/// <param name="AtpaMonitorCones">MONITOR CONES: an ATPA pair in the Monitor state draws its cone.</param>
/// <param name="EramCaRing">CA RING: an ERAM conflict pair draws its ring on each member but an MCI pair's Mode C intruder.</param>
/// <param name="CharSize">CHAR: the datablock point size, <see cref="MinCharSize"/> to <see cref="MaxCharSize"/>.</param>
/// <param name="SatComm">SAT COMM (ERAM DB FIELDS): ERAM blocks draw the SatComm star after a satcom-equipped callsign.</param>
public sealed record ScopeDbSettings(
    bool Line4,
    bool HoverDwell,
    bool Atpa,
    bool AtpaAlertCones,
    bool AtpaMonitorCones,
    bool EramCaRing,
    int CharSize,
    bool SatComm
)
{
    /// <summary>The smallest CHAR size.</summary>
    public const int MinCharSize = 8;

    /// <summary>The largest CHAR size.</summary>
    public const int MaxCharSize = 24;

    /// <summary>Whether <paramref name="size"/> is a CHAR size.</summary>
    public static bool IsCharSize(int size) => size is >= MinCharSize and <= MaxCharSize;

    /// <summary>
    /// The settings a scope opens with: 4TH LINE, DWELL, ALERT CONES, MONITOR CONES and CA RING on, ATPA DIST and CHAR as the
    /// preferences have them, SAT COMM off (CRC's default DB field filters hide the SatComm star).
    /// </summary>
    public static ScopeDbSettings FromPreferences(UserPreferences preferences) =>
        new(
            Line4: true,
            HoverDwell: true,
            Atpa: preferences.ShowAtpa,
            AtpaAlertCones: true,
            AtpaMonitorCones: true,
            EramCaRing: true,
            CharSize: Math.Clamp(preferences.RadarDatablockFontSize, MinCharSize, MaxCharSize),
            SatComm: false
        );
}
