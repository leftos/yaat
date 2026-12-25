using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Services;

/// <summary>
/// One video map of the loaded facility as the Scope lists it: the server's map info plus whether the user favourited it
/// for the ARTCC, airport or Radar settings key (the student position, else the scenario) the maps were loaded for.
/// </summary>
public sealed record ScopeMapInfo(
    string MapId,
    string ShortName,
    string Name,
    string BrightnessCategory,
    int StarsId,
    bool TdmOnly,
    bool IsFavoriteArtcc,
    bool IsFavoriteAirport,
    bool IsFavoritePosition
);

/// <summary>
/// The main facility's map and display catalogue for the Scope: its video maps, brightness categories, map group, weather
/// airports, primary airport, centre, fixes and MVA facility, loaded from the server and fed by <see cref="MainViewModel"/>
/// on the scenario, recording and room paths. It holds what the facility offers, never which maps a view turned on.
/// </summary>
public sealed partial class ScopeMapSource(ServerConnection connection, VideoMapService videoMapService, UserPreferences preferences)
    : ObservableObject
{
    private readonly ILogger _log = AppLog.CreateLogger<ScopeMapSource>();

    private readonly ServerConnection _connection = connection;
    private readonly VideoMapService _videoMapService = videoMapService;
    private readonly UserPreferences _preferences = preferences;

    private readonly List<ScopeMapInfo> _maps = [];
    private readonly Dictionary<string, string> _brightnessLookup = [];
    private List<int?>? _positionMapGroupMapIds;
    private List<int?>? _dtoMapGroupMapIds;
    private LatLon _primaryAirportPosition;
    private LatLon? _areaFallbackCenter;
    private Func<string, double?>? _getAirportElevation;

    // The favourite keys the last LoadAsync was given, which FinishLoadForTesting finishes a load under.
    private LoadKeys? _requestedKeys;

    private string? _mvaFacilityId;
    private string? _primaryAirportId;
    private double _centerLat;
    private double _centerLon;
    private IReadOnlyList<(string Name, double Lat, double Lon)>? _fixes;
    private bool _isReady;
    private bool _isLoading;
    private bool _hasCatalogue;

    /// <summary>Whether a view shows MVA hints by default for the student's position type; false with no scenario.</summary>
    [ObservableProperty]
    private bool _showMvaHintsDefault;

    /// <summary>
    /// The facility whose video maps were loaded, whose MVA chart wins where charts overlap; null before a load and after
    /// <see cref="Clear"/>.
    /// </summary>
    public string? MvaFacilityId
    {
        get => _mvaFacilityId;
        private set => SetProperty(ref _mvaFacilityId, value);
    }

    /// <summary>The scenario's primary airport id, as the scenario names it; null when none.</summary>
    public string? PrimaryAirportId
    {
        get => _primaryAirportId;
        private set => SetProperty(ref _primaryAirportId, value);
    }

    /// <summary>The latitude a load centres on: the primary airport when its position is known, else the first area's centre.</summary>
    public double CenterLat
    {
        get => _centerLat;
        private set => SetProperty(ref _centerLat, value);
    }

    /// <summary>The longitude a load centres on: the primary airport when its position is known, else the first area's centre.</summary>
    public double CenterLon
    {
        get => _centerLon;
        private set => SetProperty(ref _centerLon, value);
    }

    /// <summary>The chartable fixes once the navigation database is ready; null before.</summary>
    public IReadOnlyList<(string Name, double Lat, double Lon)>? Fixes
    {
        get => _fixes;
        private set => SetProperty(ref _fixes, value);
    }

    /// <summary>
    /// True once the latest load is over (maps downloaded, no maps, or failed); false while one runs and after
    /// <see cref="Clear"/>.
    /// </summary>
    public bool IsReady
    {
        get => _isReady;
        private set => SetProperty(ref _isReady, value);
    }

    /// <summary>
    /// True from the start of a load until the latest one ends (applied, no maps or failed) or <see cref="Clear"/> runs.
    /// It turns false after <see cref="Loaded"/> is raised.
    /// </summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>True once a load applied a facility's map list; false before and after <see cref="Clear"/>.</summary>
    public bool HasCatalogue
    {
        get => _hasCatalogue;
        private set => SetProperty(ref _hasCatalogue, value);
    }

    /// <summary>The facility's video maps in the server's order.</summary>
    public IReadOnlyList<ScopeMapInfo> Maps => _maps;

    /// <summary>Brightness category ("A" or "B") by map id: the STARS maps' and the ERAM GeoMaps' maps alike.</summary>
    public IReadOnlyDictionary<string, string> BrightnessLookup => _brightnessLookup;

    /// <summary>
    /// The student centre's ERAM GeoMaps in the config's order; empty for a non-ERAM student, from an older server that
    /// sends none, before a load and after <see cref="Clear"/>.
    /// </summary>
    public IReadOnlyList<EramGeoMapConfig> EramGeoMaps { get; private set; } = [];

    /// <summary>
    /// The video maps the <see cref="EramGeoMaps"/> draw, by map id; kept apart from <see cref="Maps"/>, the STARS
    /// facility's maps, and empty whenever <see cref="EramGeoMaps"/> is.
    /// </summary>
    public IReadOnlyList<VideoMapInfoDto> EramGeoMapVideoMaps { get; private set; } = [];

    /// <summary>
    /// The ERAM display's centre the server sends, the average of the ARTCC's visibility centres; null when it lists none, from an
    /// older server, before a load and after <see cref="Clear"/>.
    /// </summary>
    public LatLon? EramCenter { get; private set; }

    /// <summary>The ERAM position relief check list's items in order; empty when the server sends none and after <see cref="Clear"/>.</summary>
    public IReadOnlyList<string> EramPositionReliefChecklist { get; private set; } = [];

    /// <summary>The ERAM emergency check list's items in order; empty when the server sends none and after <see cref="Clear"/>.</summary>
    public IReadOnlyList<string> EramEmergencyChecklist { get; private set; } = [];

    /// <summary>The map group's STARS ids: the position's group when one was applied, else the facility's first group, else empty.</summary>
    public IReadOnlyList<int?> MapGroupMapIds => _positionMapGroupMapIds ?? _dtoMapGroupMapIds ?? [];

    /// <summary>The airports under the active position's STARS area, whose weather the scope shows.</summary>
    public IReadOnlyList<string> WeatherAirports { get; private set; } = [];

    /// <summary>The ARTCC key the loaded maps' favourites are read under (upper case); null before a load.</summary>
    public string? ActiveArtccId { get; private set; }

    /// <summary>The airport key the loaded maps' favourites are read under; null when the load named none.</summary>
    public string? ActiveAirportId { get; private set; }

    /// <summary>
    /// The Radar settings key (the student position, else the scenario) the loaded maps' third favourites are read under;
    /// null when the load named none.
    /// </summary>
    public RadarSettingsKey? ActiveSettingsKey { get; private set; }

    /// <summary>Counts load starts and clears; only the latest load applies its maps and marks the source ready.</summary>
    internal int Generation { get; private set; }

    /// <summary>
    /// Raised once per load that applied the server's map list, after its maps were downloaded or their download failed,
    /// unless a newer load or a clear began since.
    /// </summary>
    public event EventHandler? Loaded;

    /// <summary>Raised by <see cref="Clear"/>.</summary>
    public event EventHandler? Cleared;

    /// <summary>Loads the facility's video maps for <paramref name="artccId"/> and downloads them; a failure is logged, never thrown.</summary>
    public Task LoadAsync(string artccId, string? airportId, RadarSettingsKey? settingsKey)
    {
        var keys = new LoadKeys(artccId, airportId, settingsKey);
        _requestedKeys = keys;
        return RunLoadAsync(
            BeginLoad(),
            keys,
            () => _connection.GetFacilityVideoMapsForArtccAsync(artccId, airportId),
            maps => _videoMapService.LoadMapsAsync(artccId, maps)
        );
    }

    /// <summary>
    /// Applies a scenario activation: its primary airport, the facility's maps when an ARTCC is set, and a STARS position's
    /// display config.
    /// </summary>
    public void ApplyScenarioBootstrap(ScenarioBootstrap bootstrap, string? artccId)
    {
        SetPrimaryAirportId(bootstrap.PrimaryAirportId);

        if (!string.IsNullOrEmpty(artccId))
        {
            _ = LoadAsync(artccId, bootstrap.PrimaryAirportId, RadarSettingsKey.For(bootstrap.StudentPositionCallsign, bootstrap.ScenarioId));
        }

        if (bootstrap.PositionDisplayConfig is { NoStarsDisplay: false })
        {
            ApplyPositionDisplayConfig(bootstrap.PositionDisplayConfig);
        }
    }

    /// <summary>Takes the position's map group, which wins over the facility's, and its weather airports.</summary>
    public void ApplyPositionDisplayConfig(PositionDisplayConfigDto config)
    {
        _positionMapGroupMapIds = config.MapGroupMapIds;
        WeatherAirports = config.UnderlyingAirports;
        _log.ScopeAppliedPositionDisplayConfigFor(config.TcpCode, config.MapGroupMapIds.Count, config.UnderlyingAirports.Count);
    }

    /// <summary>Sets the scenario's primary airport id.</summary>
    public void SetPrimaryAirportId(string? id) => PrimaryAirportId = id;

    /// <summary>Records the primary airport's position, which the next load centres on.</summary>
    public void SetPrimaryAirportPosition(double lat, double lon) => _primaryAirportPosition = new LatLon(lat, lon);

    /// <summary>
    /// Forgets the primary airport's position and the area fallback a load remembered, so the next load centres on its own
    /// first area; a position known later still arrives through <see cref="SetPrimaryAirportPosition"/>.
    /// </summary>
    public void ClearPrimaryAirportPosition()
    {
        _primaryAirportPosition = default;
        _areaFallbackCenter = null;
    }

    /// <summary>
    /// Records the primary airport's position once it becomes known late, and centres on it while the centre is still the
    /// area fallback a load put there; a centre changed since is left alone.
    /// </summary>
    public void RecenterOnPrimaryAirport(double lat, double lon)
    {
        SetPrimaryAirportPosition(lat, lon);
        if ((_areaFallbackCenter is not { } fallback) || (CenterLat != fallback.Lat) || (CenterLon != fallback.Lon))
        {
            return;
        }

        _areaFallbackCenter = null;
        CenterLat = lat;
        CenterLon = lon;
    }

    /// <summary>Drops the loaded catalogue and the scenario's defaults, ends any load in flight, and raises <see cref="Cleared"/>.</summary>
    public void Clear()
    {
        IsReady = false;
        Generation++;
        _maps.Clear();
        _brightnessLookup.Clear();
        EramGeoMaps = [];
        EramGeoMapVideoMaps = [];
        EramCenter = null;
        EramPositionReliefChecklist = [];
        EramEmergencyChecklist = [];
        MvaFacilityId = null;
        _positionMapGroupMapIds = null;
        _dtoMapGroupMapIds = null;
        WeatherAirports = [];
        _videoMapService.ClearMemoryCache();
        PrimaryAirportId = null;
        _primaryAirportPosition = default;
        _areaFallbackCenter = null;
        ShowMvaHintsDefault = false;
        HasCatalogue = false;
        IsLoading = false;
        Cleared?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the airport-elevation lookup <see cref="GetFieldElevation"/> reads.</summary>
    public void SetElevationLookup(Func<string, double?> lookup) => _getAirportElevation = lookup;

    /// <summary>Marks the navigation database ready and builds <see cref="Fixes"/> from it.</summary>
    public void SetNavDbReady() => Fixes = BuildChartFixes(true);

    /// <summary>The destination's field elevation, else the primary airport's, else 0.</summary>
    public double GetFieldElevation(string? destination) => ResolveFieldElevation(_getAirportElevation, destination, PrimaryAirportId);

    /// <summary>
    /// The point as an FRD from the nearest fix; null when the fixes or the navigation database are not loaded, or no fix is
    /// in range.
    /// </summary>
    public string? DescribePoint(double lat, double lon) => ToFrd(Fixes, lat, lon);

    /// <summary>
    /// The point named by <see cref="FrdResolver.ToFrd"/> over <paramref name="fixes"/> and the loaded nav database; null when
    /// the fixes or the nav database are not loaded yet, or no fix is in range.
    /// </summary>
    internal static string? ToFrd(IReadOnlyList<(string Name, double Lat, double Lon)>? fixes, double lat, double lon) =>
        (fixes is not null) && (NavigationDatabase.InstanceOrNull is { } navDb) ? FrdResolver.ToFrd(lat, lon, fixes, navDb) : null;

    /// <summary>
    /// The navigation database's chartable fixes: every fix with a position, less the adapted fixes whose identifiers are
    /// themselves FRD strings. Empty when the database is not ready.
    /// </summary>
    internal static IReadOnlyList<(string Name, double Lat, double Lon)> BuildChartFixes(bool navDbReady)
    {
        if (!navDbReady)
        {
            return [];
        }

        string[] names = NavigationDatabase.Instance.AllFixNames;
        var result = new List<(string, double, double)>(names.Length);
        foreach (string name in names)
        {
            // vNAS publishes thousands of adapted fixes whose identifiers are themselves FRD strings
            // (OAK169001). They stay typeable in the command bar, but they aren't chartable waypoints, so
            // they neither paint on the scope nor anchor a deduced FRD.
            if (FrdResolver.IsFrdIdentifier(name))
            {
                continue;
            }

            (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
            if (pos.HasValue)
            {
                result.Add((name, pos.Value.Lat, pos.Value.Lon));
            }
        }

        return result;
    }

    /// <summary>The destination's field elevation from <paramref name="lookup"/>, else the primary airport's, else 0.</summary>
    internal static double ResolveFieldElevation(Func<string, double?>? lookup, string? destination, string? primaryAirportId)
    {
        if (lookup is null)
        {
            return 0;
        }

        if (!string.IsNullOrEmpty(destination) && (lookup(destination) is { } destinationElevation))
        {
            return destinationElevation;
        }

        if (!string.IsNullOrEmpty(primaryAirportId) && (lookup(primaryAirportId) is { } primaryElevation))
        {
            return primaryElevation;
        }

        return 0;
    }

    /// <summary>
    /// Applies a facility's video-map list as a whole load would, with no server round trip or download, and raises
    /// <see cref="Loaded"/>. Test seam.
    /// </summary>
    /// <param name="dto">The facility's maps; its ARTCC id is the favourites' ARTCC key.</param>
    /// <param name="airportId">The airport key a load would have been given.</param>
    /// <param name="settingsKey">The Radar settings key a load would have been given.</param>
    internal void ApplyVideoMapsDtoForTesting(FacilityVideoMapsDto dto, string? airportId, RadarSettingsKey? settingsKey) =>
        RunLoadAsync(
                BeginLoad(),
                new LoadKeys(dto.ArtccId, airportId, settingsKey),
                () => Task.FromResult<FacilityVideoMapsDto?>(dto),
                _ => Task.FromResult(new List<VideoMapData>())
            )
            .GetAwaiter()
            .GetResult();

    /// <summary>Starts a load as <see cref="LoadAsync"/> does and returns its token for <see cref="FinishLoadForTesting"/>. Test seam.</summary>
    internal int BeginLoadForTesting() => BeginLoad();

    /// <summary>
    /// Ends the load <paramref name="token"/> started as <see cref="LoadAsync"/> would once the server answered with
    /// <paramref name="dto"/> (null for no maps), its download then failing with <paramref name="downloadFailure"/> when one
    /// is given, under the favourite keys the last <see cref="LoadAsync"/> was given (none without one). Test seam.
    /// </summary>
    internal void FinishLoadForTesting(int token, FacilityVideoMapsDto? dto, Exception? downloadFailure) =>
        RunLoadAsync(
                token,
                (_requestedKeys ?? new LoadKeys("", null, null)) with
                {
                    ArtccId = dto?.ArtccId ?? "",
                },
                () => Task.FromResult(dto),
                _ => (downloadFailure is null) ? Task.FromResult(new List<VideoMapData>()) : Task.FromException<List<VideoMapData>>(downloadFailure)
            )
            .GetAwaiter()
            .GetResult();

    /// <summary>Sets <see cref="Fixes"/> as the navigation database would. Test seam.</summary>
    internal void SetFixesForTesting(IReadOnlyList<(string Name, double Lat, double Lon)> fixes) => Fixes = fixes;

    private int BeginLoad()
    {
        IsReady = false;
        IsLoading = true;
        return ++Generation;
    }

    /// <summary>
    /// Fetches the facility's map list, applies it when this is still the latest load, then downloads its maps; a failure is
    /// logged. The load ends in <see cref="FinishLoad"/> whatever happened.
    /// </summary>
    private async Task RunLoadAsync(
        int load,
        LoadKeys keys,
        Func<Task<FacilityVideoMapsDto?>> fetch,
        Func<IReadOnlyList<VideoMapInfoDto>, Task<List<VideoMapData>>> download
    )
    {
        bool applied = false;
        try
        {
            FacilityVideoMapsDto? dto = await fetch();

            // A newer load or a clear since this one began owns the catalogue instead.
            if (load != Generation)
            {
                return;
            }

            if (dto is null)
            {
                _log.NoVideoMapsFor(keys.ArtccId);
                return;
            }

            SetFavoriteKeys(keys);
            ApplyVideoMapsDto(dto);
            applied = true;
            List<VideoMapData> data = await download(MapsToDownload(dto));
            _log.ScopeVideoMapsLoadedMapsFor(data.Count, dto.FacilityId);
        }
        catch (Exception ex)
        {
            _log.FailedToLoadScopeVideoMaps(ex, keys.ArtccId);
        }
        finally
        {
            FinishLoad(load, applied);
        }
    }

    private void FinishLoad(int load, bool applied)
    {
        // A newer load or a clear since this one began owns the ready and loading flags instead.
        if (load != Generation)
        {
            return;
        }

        IsReady = true;
        if (applied)
        {
            Loaded?.Invoke(this, EventArgs.Empty);
        }

        // Last, so a listener that holds work until the load ends sees the Loaded handlers' result.
        IsLoading = false;
    }

    private void SetFavoriteKeys(LoadKeys keys)
    {
        ActiveArtccId = string.IsNullOrWhiteSpace(keys.ArtccId) ? null : keys.ArtccId.ToUpperInvariant();
        ActiveAirportId = MainViewModel.NormalizeFavoriteAirportId(keys.AirportId);
        ActiveSettingsKey = keys.SettingsKey;
    }

    private void ApplyVideoMapsDto(FacilityVideoMapsDto dto)
    {
        MvaFacilityId = string.IsNullOrWhiteSpace(dto.FacilityId) ? null : dto.FacilityId;
        _brightnessLookup.Clear();
        _maps.Clear();
        foreach (VideoMapInfoDto map in dto.VideoMaps)
        {
            _brightnessLookup[map.Id] = map.BrightnessCategory;
            _maps.Add(
                new ScopeMapInfo(
                    map.Id,
                    map.ShortName,
                    map.Name,
                    map.BrightnessCategory,
                    map.StarsId,
                    map.TdmOnly,
                    IsFavorite(FavoriteMapScope.Artcc, ActiveArtccId, map.Id),
                    IsFavorite(FavoriteMapScope.Airport, ActiveAirportId, map.Id),
                    (ActiveSettingsKey is { } settingsKey) && IsFavorite(settingsKey.MapScope, settingsKey.Value, map.Id)
                )
            );
        }

        ApplyEramGeoMaps(dto);
        ApplyEramDisplayData(dto);
        _dtoMapGroupMapIds = dto.MapGroups.Count > 0 ? dto.MapGroups[0].MapIds : null;
        ApplyLoadCenter(dto);
        HasCatalogue = true;
    }

    // The GeoMaps and their maps, whose brightness categories join the STARS maps' in the one lookup. A map can be in both lists;
    // the server builds both from the same infos, so its category is the same either way, and MapsToDownload fetches it once.
    private void ApplyEramGeoMaps(FacilityVideoMapsDto dto)
    {
        EramGeoMaps = dto.EramGeoMaps ?? [];
        EramGeoMapVideoMaps = dto.EramGeoMapVideoMaps ?? [];
        foreach (VideoMapInfoDto map in EramGeoMapVideoMaps)
        {
            _brightnessLookup[map.Id] = map.BrightnessCategory;
        }
    }

    // The ERAM display's centre and check lists; null and empty from an older server that sends none.
    private void ApplyEramDisplayData(FacilityVideoMapsDto dto)
    {
        EramCenter = (dto.EramCenterLat, dto.EramCenterLon) is (double lat, double lon) ? new LatLon(lat, lon) : null;
        EramPositionReliefChecklist = dto.EramPositionReliefChecklist ?? [];
        EramEmergencyChecklist = dto.EramEmergencyChecklist ?? [];
    }

    // The STARS maps, then the GeoMaps' maps the STARS list lacks, so one download fetches both into the cache.
    private static List<VideoMapInfoDto> MapsToDownload(FacilityVideoMapsDto dto)
    {
        var ids = dto.VideoMaps.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        return [.. dto.VideoMaps, .. (dto.EramGeoMapVideoMaps ?? []).Where(m => ids.Add(m.Id))];
    }

    private bool IsFavorite(FavoriteMapScope scope, string? key, string mapId) =>
        (key is not null) && _preferences.IsFavoriteVideoMap(scope, key, mapId);

    // Prefer the primary airport; fall back to the first STARS area's centre, remembered so a late airport position can replace it.
    private void ApplyLoadCenter(FacilityVideoMapsDto dto)
    {
        _areaFallbackCenter = null;
        if ((_primaryAirportPosition.Lat != 0) || (_primaryAirportPosition.Lon != 0))
        {
            CenterLat = _primaryAirportPosition.Lat;
            CenterLon = _primaryAirportPosition.Lon;
        }
        else if (dto.Areas.Count > 0)
        {
            StarsAreaDto area = dto.Areas[0];
            CenterLat = area.CenterLat;
            CenterLon = area.CenterLon;
            _areaFallbackCenter = new LatLon(area.CenterLat, area.CenterLon);
        }
    }

    /// <summary>The keys a load reads the maps' favourites under.</summary>
    private sealed record LoadKeys(string ArtccId, string? AirportId, RadarSettingsKey? SettingsKey);
}

internal static partial class ScopeMapSourceLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Scope applied position display config for TCP {TcpCode}: {MapCount} maps, {AirportCount} weather airports"
    )]
    internal static partial void ScopeAppliedPositionDisplayConfigFor(this ILogger logger, string tcpCode, int mapCount, int airportCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No video maps for {Artcc}")]
    internal static partial void NoVideoMapsFor(this ILogger logger, string artcc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scope video maps loaded: {Count} maps for {Facility}")]
    internal static partial void ScopeVideoMapsLoadedMapsFor(this ILogger logger, int count, string facility);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to load scope video maps for {Artcc}")]
    internal static partial void FailedToLoadScopeVideoMaps(this ILogger logger, Exception ex, string artcc);
}
