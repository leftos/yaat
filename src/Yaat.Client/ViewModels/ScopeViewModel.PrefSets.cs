using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's pref sets: the display state captured as a <see cref="ScopePrefSet"/> and applied back, the per-facility
/// <see cref="ScopePrefSetStore"/> that <c>.scope pref</c> saves through, and the name of the set the Scope shows. A set is
/// applied straight through the Scope's own setters, never through dot commands, so a load changes the scope and echoes
/// once.
/// </summary>
public sealed partial class ScopeViewModel
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScopeViewModel>();

    /// <summary>
    /// The pref set or saved state applied while the scope waited for the map source (<see cref="IsWaitingForMapSource"/>),
    /// whose maps, range and centre are held and applied right after the next seed.
    /// </summary>
    private ScopePrefSet? _pendingPrefSet;

    /// <summary>
    /// The Radar settings key the scope shows (the student position's callsign, else the scenario id when it is file-safe),
    /// whose state it saves and restores, or null when it has none: then nothing is saved or restored.
    /// </summary>
    private RadarSettingsKey? _stateKey;

    /// <summary>The active set's uppercase name, or null when no set is active.</summary>
    [ObservableProperty]
    private string? _activePrefSet;

    /// <summary>The store <c>.scope pref</c> reads and writes, or null when pref sets are unavailable.</summary>
    internal ScopePrefSetStore? PrefStore { get; }

    /// <summary>The facility's pref-set names, in file order, read on each call; empty without a store or an active facility.</summary>
    internal IReadOnlyList<string> PrefSetNames
    {
        get
        {
            if (PrefStore is not { } store)
            {
                return [];
            }

            string? facility = Viewer.EramFacilityId;
            if (!ScopePrefSetStore.IsSafeFacility(facility))
            {
                return [];
            }

            List<string> names = [];
            foreach (ScopePrefSet set in store.LoadSets(facility))
            {
                if (set.Name is { } name)
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    /// <summary>Tells the Scope's views that the facility's pref sets changed, so an open PREF tray rebuilds.</summary>
    internal void NotifyPrefSetsChanged() => OnPropertyChanged(nameof(PrefSetNames));

    /// <summary>
    /// The scope's display state as a pref set named <paramref name="name"/>: range and centre, template, BRITE, DB, the
    /// maps that are on, the open views and every view's place, the bar's and the views' order, the
    /// profile's name, the pinned band values, the vector lines' OWN or ALL, top-down mode, whether the bar is hidden and the
    /// pilot lens's switches (not its toggled tracks). Bands, and the values that follow them, live only in the profile's file.
    /// </summary>
    /// <param name="name">The set's uppercase name, or null for the scope's unnamed current state.</param>
    /// <remarks>
    /// While a set's maps, range and centre are held for the next seed, those are what the scope is about to show, so they
    /// are captured in place of the live ones, with the held set's ERAM GeoMap, which the seed resolves.
    /// </remarks>
    internal ScopePrefSet CapturePrefSet(string? name)
    {
        ScopePrefSet shown = CaptureShownState(name);
        return (_pendingPrefSet is { } held)
            ? shown with
            {
                RangeNm = held.RangeNm,
                CenterLat = held.CenterLat,
                CenterLon = held.CenterLon,
                Maps = [.. held.Maps],
                EramGeoMap = held.EramGeoMap,
            }
            : shown;
    }

    private ScopePrefSet CaptureShownState(string? name) =>
        new()
        {
            Name = name,
            RangeNm = RangeNm,
            CenterLat = CenterLat,
            CenterLon = CenterLon,
            Brightness = ScopeBrightness.Groups.ToDictionary(group => group.Name, group => group.Get(Brightness)),
            Db = new ScopePrefDb(
                DbSettings.Line4,
                DbSettings.HoverDwell,
                DbSettings.Atpa,
                DbSettings.AtpaAlertCones,
                DbSettings.AtpaMonitorCones,
                DbSettings.EramCaRing,
                DbSettings.CharSize,
                DbSettings.SatComm
            ),
            Maps = CaptureMaps(),
            OpenViews = [.. OpenViews.Where(name => name != ScopeToolbarButtons.ViewCheckName)],
            ViewPlaces = [.. _allViews.Select(CaptureViewPlace)],
            RundownOrigin = (RundownOrigin == DefaultRundownOrigin) ? null : new ScopePrefPoint(RundownOrigin.X, RundownOrigin.Y),
            EramGeoMap = CurrentEramGeoMap?.Id,
            EramMapFilters = CaptureEramMapFilters(),
            EramBcgBrightness = CaptureEramBcgBrightness(),
            EramDisplayBrightness = EramBrightness.ToSaved(),
            NexradLevels = (NexradLevels == NexradPicture.DefaultLevels) ? null : NexradLevels,
            EramTargetAltitudeLimits = SavedLimits(EramTargetAltitudeLimits),
            EramLdbAltitudeLimits = SavedLimits(EramLdbAltitudeLimits),
            EramRadarFilters = (EramRadarFilters == Views.Scope.EramRadarFilters.None) ? null : EramRadarFilters,
            EramCursorSize = (EramCursorSize == EramCursor.DefaultSize) ? null : EramCursorSize,
            EramFontSizes = EramFontSizes.ToSaved(),
            EramWeatherReports = NullIfEmpty(EramWeatherReports),
            EramAltimeters = NullIfEmpty(EramAltimeters),
            EramBeaconCodes = NullIfEmpty(EramBeaconCodes),
            Toolbar = (BarKind == ScopeBarKind.Classic) ? [.. ToolbarButtons.Select(ScopeToolbarButtons.NameOf)] : [],
            Views = [.. _allViews.Select(view => view.Name)],
            Kind = ScopeProfilePicker.NameOf(ProfileKind),
            Datablock = ScopeProfilePicker.NameOf(DatablockKind),
            PinOthersLevel = Pins.OthersLevel,
            PinVectorMin = Pins.VectorMin,
            PinHistory = Pins.History,
            PinRings = Pins.Rings,
            VectorOwnership = ScopeVectorOwnerships.NameOf(VectorOwnership),
            RdbOffset = ScopeCrrReadout.DegreesOf(RdbOffset),
            DeclutterLevel = DeclutterLevel,
            Tdm = IsTdm,
            BarHidden = IsBarHidden,
            Lens = new ScopePrefLens(Lens.Enabled, Lens.Path, Lens.Queue, Lens.CheckIn),
            MapTools = CaptureMapTools(),
        };

    /// <summary>
    /// Applies <paramref name="set"/> to the scope, keeping the current value of any field the set holds out of range or
    /// unknown, and logs a warning for each one. The set's profile is not applied here: the saved-state restore never
    /// changes the profile, and <c>.scope pref load</c> applies it first (<see cref="ApplyPrefSetProfile"/>).
    /// </summary>
    /// <remarks>
    /// While the scope waits for the map source (<see cref="IsWaitingForMapSource"/>) everything but the set's maps, range
    /// and centre applies at once; those three, which the next seed would overwrite, are held and applied right after it.
    /// </remarks>
    /// <returns>The number of the set's maps this scope lacks; 0 while they are held.</returns>
    internal int ApplyPrefSet(ScopePrefSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        bool hold = IsWaitingForMapSource;
        _pendingPrefSet = hold ? set : null;
        ApplyBrightness(set.Brightness);
        ApplyDb(set.Db);
        ApplyPins(set);
        ApplyVectorOwnership(set.VectorOwnership);
        ApplyRdbOffset(set.RdbOffset);
        ApplyDeclutterLevel(set.DeclutterLevel);
        IsTdm = set.Tdm;
        SetBarHidden(set.BarHidden);
        Lens = new ScopeLensSettings(set.Lens.Enabled, set.Lens.Path, set.Lens.Queue, set.Lens.CheckIn);
        WarnUnknownOpenViews(set.OpenViews);
        ApplyOpenViews(set.OpenViews);
        ApplyViewPlaces(set.ViewPlaces);
        ApplyRundownOrigin(set.RundownOrigin);
        ApplyMapTools(set.MapTools);
        SetEramGeoMap(set.EramGeoMap);
        ApplyEramMapFilters(set.EramMapFilters);
        ApplyEramBcgBrightness(set.Name, set.EramBcgBrightness);
        EramBrightness = EramBrightness.FromSaved(set.EramDisplayBrightness, set.Name);
        ApplyNexradLevels(set.NexradLevels ?? NexradPicture.DefaultLevels);
        EramTargetAltitudeLimits = LoadedLimits(set.EramTargetAltitudeLimits, EramTargetAltitudeLimits, set.Name);
        EramLdbAltitudeLimits = LoadedLimits(set.EramLdbAltitudeLimits, EramLdbAltitudeLimits, set.Name);
        EramRadarFilters = set.EramRadarFilters ?? Views.Scope.EramRadarFilters.None;
        ApplyEramCursorSize(set.EramCursorSize ?? EramCursor.DefaultSize, set.Name);
        EramFontSizes = Views.Scope.EramFontSizes.FromSaved(set.EramFontSizes, EramFontSizes, set.Name, Log);
        ApplyEramLists(set);
        return hold ? 0 : ApplySeededParts(set);
    }

    // Takes the saved NEXRAD levels when they are 0 to 3, else keeps the current ones with a warning.
    private void ApplyNexradLevels(int levels)
    {
        if (levels is >= 0 and <= NexradPicture.MaxLevels)
        {
            NexradLevels = levels;
            return;
        }

        Log.NEXRADLevelsOfAreNotOnes(levels, NexradPicture.MaxLevels, NexradLevels);
    }

    // Takes the saved CURSOR SIZE when it is 1 to 5, else keeps the current one with a warning.
    private void ApplyEramCursorSize(int size, string? setName)
    {
        if (size is >= EramCursor.MinSize and <= EramCursor.MaxSize)
        {
            EramCursorSize = size;
            return;
        }

        Log.CursorSizeInPrefSetIs(size, setName, EramCursorSize);
    }

    // An ERAM altitude limit block as a pref set saves it: null at CRC's default 000B999, so the file leaves it out.
    private static string? SavedLimits(EramAltitudeLimits limits) => (limits == EramAltitudeLimits.Default) ? null : limits.ToString();

    // A saved ERAM altitude limit block: CRC's default when the set holds none, else the block the ALT LIM menu reads from it;
    // one the menu would refuse keeps the current block, with a warning.
    private static EramAltitudeLimits LoadedLimits(string? saved, EramAltitudeLimits current, string? setName)
    {
        if (saved is null)
        {
            return EramAltitudeLimits.Default;
        }

        if (EramAltitudeLimits.ParseMenu(saved) is { } limits)
        {
            return limits;
        }

        Log.AltitudeLimitsInPrefSetAre(saved, setName, current);
        return current;
    }

    // One of ERAM's lists as a pref set saves it: null while empty, so the file leaves it out.
    private static List<string>? NullIfEmpty(IReadOnlyList<string> list) => (list.Count == 0) ? null : [.. list];

    // The ERAM GeoMap filters that are on, ascending, or null when none is.
    private List<int>? CaptureEramMapFilters() => (EramActiveFilters == 0) ? null : [.. Enumerable.Range(1, MaxEramFilter).Where(IsEramFilterOn)];

    // Turns on exactly the saved filters (none for null), ignoring numbers outside 1 to 40.
    private void ApplyEramMapFilters(IReadOnlyList<int>? filters) =>
        EramActiveFilters = (filters ?? []).Where(n => n is >= 1 and <= MaxEramFilter).Aggregate(0UL, (mask, n) => mask | (1UL << n));

    // The ERAM GeoMap BCG brightness, or null while every BCG is at its default.
    private List<int>? CaptureEramBcgBrightness() =>
        EramBcgBrightness.All(value => value == DefaultEramBcgBrightness) ? null : [.. EramBcgBrightness];

    // Sets the BCGs to the saved values (all default for null), each clamped to 0 to 100; BCGs past the list's end take the
    // default and entries past the 40th are ignored, with a warning for any value clamped or ignored.
    private void ApplyEramBcgBrightness(string? setName, IReadOnlyList<int>? values)
    {
        WarnOffEramBcgBrightness(setName, values);
        int[] next = new int[MaxEramBcg];
        for (int i = 0; i < MaxEramBcg; i++)
        {
            next[i] = ((values is not null) && (i < values.Count)) ? Math.Clamp(values[i], 0, MaxEramBcgBrightness) : DefaultEramBcgBrightness;
        }

        EramBcgBrightness = Array.AsReadOnly(next);
    }

    // Logs one warning naming the saved BCG values apply cannot take as they are: outside 0 to 100, or past BCG 40.
    private static void WarnOffEramBcgBrightness(string? setName, IReadOnlyList<int>? values)
    {
        List<string> off =
        [
            .. (values ?? [])
                .Select((value, index) => (Bcg: index + 1, Value: value))
                .Where(entry => (entry.Bcg > MaxEramBcg) || (entry.Value is < 0 or > MaxEramBcgBrightness))
                .Select(entry => string.Create(CultureInfo.InvariantCulture, $"BCG {entry.Bcg} = {entry.Value}")),
        ];
        if (off.Count > 0)
        {
            Log.PrefSetHoldsERAMBCGBrightness(setName, string.Join(", ", off));
        }
    }

    /// <summary>Applies the parts of <paramref name="set"/> a seed overwrites: its range, centre and maps.</summary>
    /// <returns>The number of the set's maps this scope lacks.</returns>
    private int ApplySeededParts(ScopePrefSet set)
    {
        ApplyRange(set.RangeNm);
        ApplyCentre(set.CenterLat, set.CenterLon);
        ApplySeededMapTools(set.MapTools);
        return ApplyMaps(set);
    }

    /// <summary>
    /// The scope's pref sets belong to the viewer's facility, so a new viewer brings a new list, and the active set stays
    /// active only when the new facility holds a set of that name. The scope's saved state does not follow the viewer: it
    /// belongs to the student position's callsign, else the scenario id when it is file-safe (<see cref="SetSettingsKey"/>).
    /// </summary>
    partial void OnViewerChanged(ScopeViewer value)
    {
        if ((ActivePrefSet is { } name) && !FacilityHasSet(value.EramFacilityId, name))
        {
            ActivePrefSet = null;
        }

        OnPropertyChanged(nameof(PrefSetNames));
    }

    /// <summary>Whether <paramref name="facility"/> holds a pref set named <paramref name="name"/> in this scope's store.</summary>
    private bool FacilityHasSet(string? facility, string name) =>
        (PrefStore is { } store) && ScopePrefSetStore.IsSafeFacility(facility) && (store.FindSet(facility, name) is not null);

    /// <summary>
    /// Saves the scope's state under its Radar settings key, as a scenario switch, an unload and <see cref="Dispose"/> do;
    /// nothing without a key.
    /// </summary>
    public void SaveState()
    {
        if ((PrefStore is not { } store) || (_stateKey is not { } key))
        {
            return;
        }

        ScopePrefSet state = CapturePrefSet(ActivePrefSet);
        try
        {
            key.SaveScopeState(store, Ordinal, state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CouldNotSaveTheScopeS(ex, key.IsPosition ? "position" : "scenario", key.Value);
        }
    }

    /// <summary>
    /// Makes <paramref name="key"/> the Radar settings key the scope shows (the student position's callsign, else the
    /// scenario id when it is file-safe) and restores that key's saved state. A null key, or a key with no saved state, resets
    /// the scope's maps, range and centre to their defaults, so nothing of the scenario shown before carries over; a map load
    /// in flight holds the restored state for its seed. The caller saves the outgoing state (<see cref="SaveState"/>) before
    /// the load changes the key.
    /// </summary>
    /// <param name="key">The loaded scenario's Radar settings key, or null.</param>
    internal void SetSettingsKey(RadarSettingsKey? key)
    {
        _stateKey = key;
        if ((PrefStore is { } store) && (key?.LoadScopeState(store, Ordinal) is { } state))
        {
            ApplySavedState(store, Viewer.EramFacilityId, state);
            return;
        }

        ResetToDefaults();
    }

    /// <summary>
    /// Brings the scope up to Scope files an import just wrote: the pref-set list redraws, and the saved state its Radar
    /// settings key holds now is restored, so the next <see cref="SaveState"/> writes the imported state rather than the
    /// view shown before the import. A scope whose own file the import did not write keeps its view, and drops an active
    /// set the import removed, as a deleted set does.
    /// </summary>
    /// <param name="writtenPaths">The relative paths of the Scope files the import wrote.</param>
    internal void ReloadAfterImport(IReadOnlyCollection<string> writtenPaths)
    {
        if ((_stateKey is { } key) && writtenPaths.Contains(OwnStateFile(key), StringComparer.OrdinalIgnoreCase))
        {
            SetSettingsKey(key);
        }
        else if ((ActivePrefSet is { } name) && !FacilityHasSet(Viewer.EramFacilityId, name))
        {
            ActivePrefSet = null;
        }

        NotifyPrefSetsChanged();
    }

    // The relative path this scope's state is saved at: its key's folder and file, "#n" for extra window n.
    private string OwnStateFile(RadarSettingsKey key)
    {
        string folder = key.IsPosition ? ScopeBundleFiles.PositionFolder : ScopeBundleFiles.ScenarioFolder;
        string slot = (Ordinal == ScopePrefSetStore.PrimarySlot) ? "" : "#" + Ordinal.ToString(CultureInfo.InvariantCulture);
        return $"{folder}/{key.Value}{slot}.json";
    }

    /// <summary>
    /// Saves the scope's state under its Radar settings key, then detaches from it, as an unload does: the view left on
    /// screen saves under no key.
    /// </summary>
    internal void EndScenario()
    {
        SaveState();
        _stateKey = null;
    }

    /// <summary>
    /// The first view of a key with no saved state: no map on, the profile's default range (<see cref="ProfileDefaultRangeNm"/>)
    /// and centre (the ERAM display's under ERAM when the server sends one, else the map source's), and no active set. A held
    /// set is dropped; while the map source has a load in flight its seed sets the range and centre.
    /// </summary>
    private void ResetToDefaults()
    {
        _pendingPrefSet = null;
        ActivePrefSet = null;
        ClearMaps();
        SetEramGeoMap(null);
        EramActiveFilters = 0;
        RangeNm = ProfileDefaultRangeNm;
        _seededRange = RangeNm;
        (double lat, double lon) = SeededCenter();
        if (IsCentre(lat, lon))
        {
            CenterLat = lat;
            CenterLon = lon;
        }
    }

    /// <summary>
    /// Applies a saved current state and makes its named set the active one when <paramref name="facility"/> holds a set
    /// of that name; otherwise no set is active. A saved range outside the current profile's limits is clamped to them.
    /// </summary>
    private void ApplySavedState(ScopePrefSetStore store, string? facility, ScopePrefSet state)
    {
        ApplyPrefSet(state with { RangeNm = Math.Clamp(state.RangeNm, ProfileMinRangeNm, ProfileMaxRangeNm) });
        bool known = (state.Name is { } name) && (ScopePrefSetStore.IsSafeFacility(facility)) && (store.FindSet(facility, name) is not null);
        ActivePrefSet = known ? state.Name : null;
    }

    /// <summary>The maps a set saves: the on toggles' STARS ids, in ascending order whatever the toggle order.</summary>
    private IReadOnlyList<int> CaptureMaps() => [.. MapToggles.Where(toggle => toggle.IsOn).Select(toggle => toggle.StarsId).Order()];

    private static ScopePrefView CaptureViewPlace(ScopeDockViewModel view) =>
        new(view.Name, view.Place is { } place ? ScopePlacement.NameOf(place.Corner) : null, view.Place?.Dx ?? 0, view.Place?.Dy ?? 0);

    private void ApplyBrightness(IReadOnlyDictionary<string, int> brightness)
    {
        foreach ((string name, int value) in brightness)
        {
            ScopeBrightnessGroup? group = ScopeBrightness.FindGroup(name);
            if ((group is null) || !group.Contains(value))
            {
                Log.APrefSetSBRITEGroup(name, value);
                continue;
            }

            SetBrightness(group.Name, value);
        }
    }

    private void ApplyDb(ScopePrefDb db)
    {
        int size = DbSettings.CharSize;
        if (ScopeDbSettings.IsCharSize(db.CharSize))
        {
            size = db.CharSize;
        }
        else
        {
            Log.APrefSetSCHARIs(db.CharSize, ScopeDbSettings.MinCharSize, ScopeDbSettings.MaxCharSize, size);
        }

        DbSettings = new ScopeDbSettings(db.Line4, db.HoverDwell, db.Atpa, db.AtpaAlertCones, db.AtpaMonitorCones, db.EramCaRing, size, db.SatComm);
    }

    private void ApplyRange(double rangeNm)
    {
        // The range check also refuses NaN, a backstop: JSON cannot carry NaN, so no saved pref set holds one.
        if ((rangeNm >= ProfileMinRangeNm) && (rangeNm <= ProfileMaxRangeNm))
        {
            RangeNm = rangeNm;
            return;
        }

        Log.APrefSetSRangeIs(rangeNm, ProfileMinRangeNm, ProfileMaxRangeNm, RangeNm);
    }

    private void ApplyCentre(double lat, double lon)
    {
        if (!IsCentre(lat, lon))
        {
            Log.APrefSetSCentreIs(lat, lon, CenterLat, CenterLon);
            return;
        }

        CenterLat = lat;
        CenterLon = lon;
    }

    /// <summary>Whether <paramref name="lat"/> and <paramref name="lon"/> are a centre: in range, and neither the "no centre" zero.</summary>
    private static bool IsCentre(double lat, double lon) => (lat is >= -90 and <= 90) && (lon is >= -180 and <= 180) && (lat != 0) && (lon != 0);

    /// <summary>Logs a warning for each open-view name the scope does not know, which <see cref="ApplyOpenViews"/> ignores.</summary>
    private static void WarnUnknownOpenViews(IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (!IsViewName(name))
            {
                Log.APrefSetNamesUnknownView(name);
            }
        }
    }

    // A set without an origin, or with one that is not a point, places the RUNDOWN list at its default.
    private void ApplyRundownOrigin(ScopePrefPoint? origin)
    {
        if (origin is null)
        {
            RundownOrigin = DefaultRundownOrigin;
            return;
        }

        if ((!double.IsFinite(origin.X)) || (!double.IsFinite(origin.Y)))
        {
            Log.APrefSetSRUNDOWNOrigin(origin.X, origin.Y);
            RundownOrigin = DefaultRundownOrigin;
            return;
        }

        RundownOrigin = new Point(origin.X, origin.Y);
    }

    private void ApplyViewPlaces(IReadOnlyList<ScopePrefView> places)
    {
        foreach (ScopePrefView entry in places)
        {
            RestoreViewPlaceFrom(entry);
        }
    }

    private void RestoreViewPlaceFrom(ScopePrefView? entry)
    {
        if (entry?.Name is null)
        {
            Log.APrefSetHoldsAnEmpty();
            return;
        }

        if (!IsViewName(entry.Name))
        {
            Log.APrefSetNamesUnknownView2(entry.Name);
            return;
        }

        if (entry.Corner is null)
        {
            RestoreViewPlace(entry.Name, null);
            return;
        }

        if (!ScopePlacement.TryParseCorner(entry.Corner, out ScopeCorner corner))
        {
            Log.APrefSetGivesViewUnknown(entry.Name, entry.Corner);
            return;
        }

        RestoreViewPlace(entry.Name, new ScopePlacement(corner, Math.Max(0, entry.Dx), Math.Max(0, entry.Dy)));
    }

    /// <summary>
    /// Turns the set's maps on and the rest off. A scope with no map toggles has nothing to turn on, so its maps are left
    /// alone rather than cleared, and every map of the set counts as missing.
    /// </summary>
    private int ApplyMaps(ScopePrefSet set) => (MapToggles.Count == 0) ? set.Maps.Count : ApplyMapsOver(set.Maps);

    /// <summary>Turns the maps with <paramref name="maps"/>' STARS ids on and the rest off.</summary>
    /// <returns>How many of them this scope has no toggle for.</returns>
    private int ApplyMapsOver(IReadOnlyList<int> maps)
    {
        ClearMaps();
        int missing = 0;
        foreach (int starsId in maps)
        {
            if (!SetMapOn(starsId, true))
            {
                missing++;
            }
        }

        return missing;
    }

    /// <summary>
    /// Applies the held set's range, centre and maps, after the seed that has just overwritten them, or after a load that
    /// ended with no new catalogue. A scope with no map toggles has nothing to turn on, so its maps are left alone. It adds
    /// no echo.
    /// </summary>
    private void ApplyPendingPrefSet()
    {
        if (_pendingPrefSet is not { } set)
        {
            return;
        }

        _pendingPrefSet = null;
        _ = ApplySeededParts(set);
    }
}

internal static partial class ScopeViewModelPrefSetsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "NEXRAD levels of {Value} are not ones the scope takes (0 to {Max}); keeping {Current}")]
    internal static partial void NEXRADLevelsOfAreNotOnes(this ILogger logger, int value, int max, int current);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Cursor size {Value} in pref set {Set} is not one the scope takes (1 to 5); keeping {Current}"
    )]
    internal static partial void CursorSizeInPrefSetIs(this ILogger logger, int value, string? set, int current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Altitude limits {Value} in pref set {Set} are not ones the scope takes; keeping {Current}")]
    internal static partial void AltitudeLimitsInPrefSetAre(this ILogger logger, string value, string? set, EramAltitudeLimits current);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Pref set '{Name}' holds ERAM BCG brightness outside 0-100 or past BCG 40 ({Values}); clamping to 0-100 and ignoring BCGs past 40"
    )]
    internal static partial void PrefSetHoldsERAMBCGBrightness(this ILogger logger, string? name, string values);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save the scope's state for {Kind} {Key}")]
    internal static partial void CouldNotSaveTheScopeS(this ILogger logger, Exception ex, string kind, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set's BRITE group '{Group}' = {Value} is not one this scope takes; keeping it")]
    internal static partial void APrefSetSBRITEGroup(this ILogger logger, string group, int value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set's CHAR {Size} is outside {Min}-{Max}; keeping {Current}")]
    internal static partial void APrefSetSCHARIs(this ILogger logger, int size, int min, int max, int current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set's range {Range} is outside {Min}-{Max}; keeping {Current}")]
    internal static partial void APrefSetSRangeIs(this ILogger logger, double range, double min, double max, double current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set's centre {Lat}, {Lon} is not a centre; keeping {CurrentLat}, {CurrentLon}")]
    internal static partial void APrefSetSCentreIs(this ILogger logger, double lat, double lon, double currentLat, double currentLon);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set names unknown view '{Name}' to open; ignoring it")]
    internal static partial void APrefSetNamesUnknownView(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set's RUNDOWN origin {X}, {Y} is not a point; placing the list at its default")]
    internal static partial void APrefSetSRUNDOWNOrigin(this ILogger logger, double x, double y);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set holds an empty view place; skipping it")]
    internal static partial void APrefSetHoldsAnEmpty(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set names unknown view '{Name}'; keeping every view's place")]
    internal static partial void APrefSetNamesUnknownView2(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set gives view '{Name}' unknown corner '{Corner}'; keeping its place")]
    internal static partial void APrefSetGivesViewUnknown(this ILogger logger, string name, string corner);
}
