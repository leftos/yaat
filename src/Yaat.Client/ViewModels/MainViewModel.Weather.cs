using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Weather;

namespace Yaat.Client.ViewModels;

/// <summary>
/// A GFS wind grid the active weather names: its raw GRIB2 bytes, the hash the server stored them under, and its run (cycle and
/// forecast hour).
/// </summary>
public sealed record ActiveWindGrid(byte[] Grib2, string Hash, DateTime CycleUtc, int ForecastHours)
{
    /// <summary>
    /// A grid whose run is read from its own bytes: the first message's reference time and forecast hour (every message of one
    /// fetch shares them).
    /// </summary>
    /// <exception cref="Grib2FormatException">The bytes are not decodable GRIB2.</exception>
    public static ActiveWindGrid FromGrib2(byte[] grib2, string hash)
    {
        Grib2Message run = Grib2Reader.Read(grib2)[0];
        return new ActiveWindGrid(grib2, hash, run.ReferenceTimeUtc, run.ForecastHours);
    }
}

/// <summary>
/// The grid a weather load names, or the reason (a <see cref="GfsGridFetcher"/> or <see cref="SavedWeatherGrid"/> constant, or the
/// server's refusal) it names none; both null when the weather was never to carry one.
/// </summary>
public sealed record WindGridOutcome(ActiveWindGrid? Grid, string? FailureReason)
{
    public static readonly WindGridOutcome None = new(null, null);
}

/// <summary>Weather JSON ready for <c>LoadWeather</c>, with the grid it names or why it names none.</summary>
public sealed record PreparedWeather(string Json, WindGridOutcome WindGrid);

/// <summary>
/// What a weather load says about its winds aloft: the METAR header's source line, the status bar's final message, and the
/// terminal warning it owes, if any.
/// </summary>
public sealed record WindsAloftReport(string Line, string Status, string? Warning);

/// <summary>
/// The METAR header's "Winds aloft:" line and the status bar's final message for each state a weather loads in. The loader knows
/// why a grid is missing; every other member, a rejoin and a replay see only the room's weather (<see cref="ForRoomWeather"/>).
/// </summary>
public static class WindsAloftSource
{
    private const string FdLine = "Winds aloft: FAA FD forecast";
    private const string MetarOnlyLine = "Winds aloft: none · METAR surface winds only";
    private const string ScenarioLine = "Winds aloft: scenario weather";

    /// <summary>
    /// A live load, as the loader sees it: the grid, the FD fallback with its reason, or METAR surface winds only (with
    /// <see cref="GfsGridFetcher.FdUnavailableWarning"/>).
    /// </summary>
    public static WindsAloftReport ForLiveLoad(WeatherProfile profile, WindGridOutcome outcome)
    {
        string name = profile.Name;
        if (outcome.Grid is { } grid)
        {
            string label = GfsGridFetcher.SourceLabel(grid.CycleUtc, grid.ForecastHours);
            return new WindsAloftReport($"Winds aloft: {label}", $"Loaded: {name} · winds aloft: {label}", null);
        }

        if (!HasFdLayers(profile))
        {
            return new WindsAloftReport(
                MetarOnlyLine,
                $"Loaded: {name} · no winds aloft, METAR surface winds only",
                GfsGridFetcher.FdUnavailableWarning
            );
        }

        return outcome.FailureReason is { } reason
            ? new WindsAloftReport($"{FdLine} · GFS unavailable ({reason})", $"Loaded: {name} · winds aloft: FAA FD (GFS unavailable)", null)
            : new WindsAloftReport(FdLine, $"Loaded: {name} · winds aloft: FAA FD", null);
    }

    /// <summary>
    /// A saved or API weather load, as the loader sees it: the file's grid, or — with layers above the surface layer — the FD
    /// fallback and why, or, without them, METAR surface winds only. Null when the weather never named a grid, so the room's
    /// weather sets the line and the load keeps its usual status. A missing FD is not a fetch failure here, so no warning.
    /// </summary>
    public static WindsAloftReport? ForSavedLoad(string name, WindGridOutcome outcome, bool hasFdLayers)
    {
        if (outcome.Grid is { } grid)
        {
            string label = GfsGridFetcher.SourceLabel(grid.CycleUtc, grid.ForecastHours);
            return new WindsAloftReport($"Winds aloft: {label} · saved file", $"Weather loaded: {name} · winds aloft: {label} (saved file)", null);
        }

        return outcome.FailureReason switch
        {
            null => null,
            SavedWeatherGrid.NotInSavedFile when !hasFdLayers => new WindsAloftReport(
                $"{MetarOnlyLine} · {SavedWeatherGrid.NotInSavedFile}",
                $"Weather loaded: {name} · no winds aloft, METAR surface winds only ({SavedWeatherGrid.NotInSavedFile})",
                null
            ),
            SavedWeatherGrid.NotInSavedFile => new WindsAloftReport(
                $"{FdLine} · {SavedWeatherGrid.NotInSavedFile}",
                $"Weather loaded: {name} · winds aloft: FAA FD ({SavedWeatherGrid.NotInSavedFile})",
                null
            ),
            { } reason when !hasFdLayers => new WindsAloftReport(
                $"{MetarOnlyLine} · GFS unavailable ({reason})",
                $"Weather loaded: {name} · no winds aloft, METAR surface winds only (GFS unavailable)",
                null
            ),
            { } reason => new WindsAloftReport(
                $"{FdLine} · GFS unavailable ({reason})",
                $"Weather loaded: {name} · winds aloft: FAA FD (GFS unavailable)",
                null
            ),
        };
    }

    /// <summary>
    /// The line for the room's weather as every member sees it: the grid's run when the server names one ("· recorded" in a
    /// replay), else by the weather's shape. Weather shaped like live weather (<see cref="IsLiveShaped"/>) flies the FD forecast,
    /// or METAR surface winds alone without layers above it; any other weather is authored scenario weather. Null when the room
    /// has no weather.
    /// </summary>
    public static string? ForRoomWeather(WeatherChangedDto dto, bool playback)
    {
        if (dto.Name is null)
        {
            return null;
        }

        if ((dto.WindGridCycleUtc is { } cycleUtc) && (dto.WindGridForecastHours is { } forecastHours))
        {
            string line = $"Winds aloft: {GfsGridFetcher.SourceLabel(cycleUtc, forecastHours)}";
            return playback ? $"{line} · recorded" : line;
        }

        if (!IsLiveShaped(dto))
        {
            return ScenarioLine;
        }

        return (dto.WindLayers is { } layers) && layers.Any(l => l.Altitude > 0) ? FdLine : MetarOnlyLine;
    }

    /// <summary>
    /// True for room weather shaped like live weather: METARs, and a first wind layer at 0 ft. The DTO keeps the profile's layer
    /// order, so this is the rule <see cref="WindGridRegistry.IsLiveWeather"/> applies to decide which weather may carry a grid.
    /// </summary>
    public static bool IsLiveShaped(WeatherChangedDto dto) => (dto.Metars is { Count: > 0 }) && (dto.WindLayers is [{ Altitude: 0 }, ..]);

    /// <summary>The weather's own name, from the top-level <c>name</c> of its JSON (a profile or a timeline); null without one.</summary>
    public static string? NameOf(string weatherJson)
    {
        using var doc = JsonDocument.Parse(weatherJson);
        return
            (doc.RootElement.ValueKind == JsonValueKind.Object)
            && doc.RootElement.TryGetProperty("name", out JsonElement name)
            && (name.ValueKind == JsonValueKind.String)
            ? name.GetString()
            : null;
    }

    /// <summary>True when <paramref name="profile"/> has wind layers above the METAR surface layer: the FD winds aloft.</summary>
    public static bool HasFdLayers(WeatherProfile profile) => profile.WindLayers.Any(l => l.Altitude > 0);

    /// <summary>
    /// True when the saved weather <paramref name="weatherJson"/> carries layers above the METAR surface layer, by
    /// <see cref="HasFdLayers(WeatherProfile)"/>'s rule. A timeline — the server's own v2 split, a <c>periods</c> array — counts
    /// as having them, as does a JSON that is not an object. A profile whose <c>windLayers</c> is missing, null or not an array
    /// has none. Read with plain JSON: parsing the file as a weather profile or timeline would attach its grid client-side
    /// before the loader has sent it.
    /// </summary>
    public static bool HasFdLayers(string weatherJson)
    {
        using var doc = JsonDocument.Parse(weatherJson);
        JsonElement root = doc.RootElement;
        if ((root.ValueKind != JsonValueKind.Object) || WeatherTimelineParser.IsTimelineRoot(root, out _))
        {
            return true;
        }

        if (!TryGetPropertyIgnoringCase(root, "windLayers", out JsonElement layers) || (layers.ValueKind != JsonValueKind.Array))
        {
            return false;
        }

        foreach (JsonElement layer in layers.EnumerateArray())
        {
            if (IsAboveSurface(layer))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One property of a JSON object by name, matched case-insensitively as the server's own v1 parse matches it.</summary>
    private static bool TryGetPropertyIgnoringCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>True when one saved <c>windLayers</c> entry carries an altitude above the 0 ft surface layer.</summary>
    private static bool IsAboveSurface(JsonElement layer) =>
        (layer.ValueKind == JsonValueKind.Object)
        && TryGetPropertyIgnoringCase(layer, "altitude", out JsonElement altitude)
        && (altitude.ValueKind == JsonValueKind.Number)
        && (altitude.GetDouble() > 0);
}

/// <summary>One airport's raw METAR string, as broadcast for the currently active weather.</summary>
public record MetarEntry(string? StationId, string Raw, bool IsFavorite, bool CanFavorite);

public record WeatherDisplayInfo(
    string? StationId,
    int? WindDirectionDeg,
    int? WindSpeedKts,
    int? WindGustKts,
    double? AltimeterInHg,
    // Cloud ceiling (lowest BKN/OVC base) in feet AGL, or null when clear / scattered-only. The ground
    // view keeps an aircraft visible until it climbs through the ceiling (or 6,000 ft AGL if clear).
    int? CeilingFeetAgl = null,
    // The METAR dddVddd variable-direction extremes (clockwise), when the report carries them.
    int? WindVarFromDeg = null,
    int? WindVarToDeg = null
)
{
    public string ToDisplayString()
    {
        var parts = new List<string>(4);

        if (StationId is not null)
        {
            parts.Add(StationId);
        }

        if (AltimeterInHg is not null)
        {
            parts.Add($"{AltimeterInHg:F2}");
        }

        if (WindDirectionDeg is not null || WindSpeedKts is not null)
        {
            // A parsed VRB (variable-direction) wind has no numeric direction; render the METAR "VRB" token.
            string direction = WindDirectionDeg is { } dir ? $"{dir:D3}" : "VRB";
            string wind = $"{direction}{WindSpeedKts:D2}";
            if (WindGustKts is not null)
            {
                wind += $"G{WindGustKts:D2}";
            }

            wind += "KT";
            parts.Add(wind);

            if (WindVarFromDeg is { } varFrom && WindVarToDeg is { } varTo)
            {
                parts.Add($"{varFrom:D3}V{varTo:D3}");
            }
        }

        return string.Join(" ", parts);
    }
}

/// <summary>
/// Weather loading and clearing commands, and the WeatherChanged event handler.
/// </summary>
public partial class MainViewModel
{
    private readonly LiveWeatherService _liveWeather = new();
    private readonly GfsGridFetcher _gfsGrid = new(new HttpClientHandler(), GfsGridFetcher.DefaultRequestTimeout);
    private readonly ArtccAirportResolver _airportResolver = new();

    private Func<string, bool, Task<CommandResultDto>>? _loadWeatherSender;

    private string? _activeWeatherJson;

    // The GFS grid the active weather JSON names, kept so Save Weather can embed its bytes.
    private ActiveWindGrid? _activeWindGrid;
    private IReadOnlyList<WeatherDisplayInfo>? _allWeatherInfo;
    private IReadOnlyList<string>? _lastPopulatedMetars;
    private string? _windsAloftLine;

    // The weather (JSON and name) this client's own load report describes: the room's echo of that same weather knows less (no
    // GFS failure reason, no saved-file origin), so it leaves the loader's line in place.
    private (string Json, string? Name)? _loadedWindsAloft;

    // The room's last weather broadcast, re-read when playback starts or ends (the "· recorded" suffix follows it).
    private WeatherChangedDto? _lastRoomWeather;

    // The record the server sends when a room's weather is cleared, which is how every room exit drops it here.
    private static readonly WeatherChangedDto NoRoomWeather = new(null, null, null, null, null, null, null);

    /// <summary>
    /// Where the active weather's winds aloft come from, shown under the weather name in the METAR header; null without weather.
    /// </summary>
    public string? WindsAloftLine
    {
        get => _windsAloftLine;
        private set => SetProperty(ref _windsAloftLine, value);
    }

    /// <summary>Raw METAR strings for the active weather, one per airport, shown in the METAR window.</summary>
    public ObservableCollection<MetarEntry> Metars { get; } = [];

    public string? ActiveWeatherJson => _activeWeatherJson;

    public bool HasActiveWeather => _activeWeatherJson is not null;

    /// <summary>Sends a weather JSON to the hub (the JSON, reconstructMetars); replaceable so tests can stand in for it.</summary>
    internal Func<string, bool, Task<CommandResultDto>> LoadWeatherSender
    {
        get => _loadWeatherSender ?? _connection.LoadWeatherAsync;
        set => _loadWeatherSender = value;
    }

    private void SetActiveWeatherJson(string? json, ActiveWindGrid? windGrid)
    {
        _activeWeatherJson = json;
        _activeWindGrid = windGrid;
        OnPropertyChanged(nameof(ActiveWeatherJson));
        OnPropertyChanged(nameof(HasActiveWeather));
        SaveWeatherCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteInRoom))]
    private async Task LoadWeatherAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            _log.LoadingWeatherFrom(filePath);

            string fileJson = await File.ReadAllTextAsync(filePath);
            PreparedWeather prepared = await PrepareSavedWeatherAsync(fileJson);
            CommandResultDto result = await LoadWeatherSender(prepared.Json, true);

            if (result.Success)
            {
                string name = Path.GetFileNameWithoutExtension(filePath);
                _preferences.AddRecentWeather(filePath, name);
                SetActiveWeatherJson(prepared.Json, prepared.WindGrid.Grid);
                ReportSavedWindsAloft(prepared, name, result.Message ?? "Weather loaded");
            }
            else
            {
                StatusText = result.Message ?? FailureText.CouldNot("load the weather", reason: null);
                _log.WeatherLoadFailed(result.Message);
            }
        }
        catch (Exception ex)
        {
            _log.WeatherLoadError(ex);
            StatusText = FailureText.CouldNot("load the weather", ex);
        }
    }

    /// <summary>
    /// Loads weather from pre-fetched JSON (e.g. from the vNAS data API or editor).
    /// </summary>
    public async Task LoadWeatherFromJsonAsync(string json, string displayName, string? apiId = null)
    {
        try
        {
            _log.LoadingWeatherFromAPI(displayName);

            PreparedWeather prepared = await PrepareSavedWeatherAsync(json);
            CommandResultDto result = await LoadWeatherSender(prepared.Json, true);

            if (result.Success)
            {
                if (apiId is not null)
                {
                    _preferences.AddRecentWeather("", displayName, apiId);
                }
                SetActiveWeatherJson(prepared.Json, prepared.WindGrid.Grid);
                ReportSavedWindsAloft(prepared, displayName, result.Message ?? $"Weather loaded: {displayName}");
            }
            else
            {
                StatusText = result.Message ?? FailureText.CouldNot("load the weather", reason: null);
                _log.WeatherLoadFailed(result.Message);
            }
        }
        catch (Exception ex)
        {
            _log.WeatherLoadError(ex);
            StatusText = FailureText.CouldNot("load the weather", ex);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadLiveWeather))]
    private async Task LoadLiveWeatherAsync()
    {
        try
        {
            StatusText = "Fetching live weather…";
            string artccId = _preferences.ArtccId;
            IReadOnlyList<string> airportIds = ArtccAirportResolver.ChooseLiveWeatherAirports(
                await _airportResolver.GetAirportIdsAsync(artccId),
                ActiveScenarioPrimaryAirportId
            );
            if (airportIds.Count == 0)
            {
                StatusText = $"Could not load live weather: no airports found for {artccId}.";
                return;
            }

            DateTime nowUtc = DateTime.UtcNow;
            using var gridCancel = new CancellationTokenSource();
            Task<GfsGridFetchResult> gridTask = _gfsGrid.FetchAsync(artccId, nowUtc, gridCancel.Token);
            WeatherProfile? profile = await BuildLiveWeatherBesideGridAsync(artccId, airportIds, gridTask, gridCancel);
            if (profile is null)
            {
                StatusText = "Could not load live weather: no weather data came back. Try again, or load a weather file.";
                return;
            }

            if (profile.Metars.Count == 0)
            {
                AddWarningEntry("Live weather: METARs unavailable — winds aloft only. Altimeter and surface wind will use defaults.");
            }

            WindGridOutcome windGrid = await AwaitLiveWindGridAsync(profile, gridTask, nowUtc);
            await SendLiveWeatherAsync(profile, windGrid);
        }
        catch (Exception ex)
        {
            _log.LiveWeatherError(ex);
            StatusText = FailureText.CouldNot("load live weather", ex);
        }
    }

    /// <summary>Sends the fetched live weather and, once the room has it, shows where its winds aloft come from.</summary>
    internal async Task SendLiveWeatherAsync(WeatherProfile profile, WindGridOutcome windGrid)
    {
        WindsAloftReport report = WindsAloftSource.ForLiveLoad(profile, windGrid);
        if (report.Warning is { } warning)
        {
            _log.WeatherWarning(warning);
            AddWarningEntry(warning);
        }

        string json = JsonSerializer.Serialize(profile);
        // Live-fetched real METARs are left untouched (no dynamic reconstruction).
        CommandResultDto result = await LoadWeatherSender(json, false);

        if (result.Success)
        {
            SetActiveWeatherJson(json, windGrid.Grid);
            ApplyLoadedWindsAloft(json, report);
        }
        else
        {
            StatusText = result.Message ?? FailureText.CouldNot("load live weather", reason: null);
            _log.LiveWeatherLoadFailed(result.Message);
        }
    }

    /// <summary>
    /// The AWC weather, built while the grid fetch runs. When there is no weather (null or a throw), the grid fetch is cancelled
    /// and awaited, so its GETs stop and its outcome is logged.
    /// </summary>
    private async Task<WeatherProfile?> BuildLiveWeatherBesideGridAsync(
        string artccId,
        IReadOnlyList<string> airportIds,
        Task<GfsGridFetchResult> gridTask,
        CancellationTokenSource gridCancel
    )
    {
        WeatherProfile? profile;
        try
        {
            profile = await _liveWeather.BuildLiveWeatherAsync(artccId, airportIds);
        }
        catch
        {
            await StopGridFetchAsync(gridTask, gridCancel);
            throw;
        }

        if (profile is null)
        {
            await StopGridFetchAsync(gridTask, gridCancel);
        }

        return profile;
    }

    private async Task StopGridFetchAsync(Task<GfsGridFetchResult> gridTask, CancellationTokenSource gridCancel)
    {
        await gridCancel.CancelAsync();
        try
        {
            GfsGridFetchResult dropped = await gridTask;
            if (_log.IsEnabled(LogLevel.Information))
            {
                _log.GFSGridFetchStoppedWithoutLive(dropped.FailureReason ?? "fetched");
            }
        }
        catch (Exception ex)
        {
            _log.GFSGridFetchFaulted(ex);
        }
    }

    /// <summary>
    /// Awaits the grid fetch (showing the GFS status line while it is still running) and, for live-shaped weather, uploads it and
    /// names it on <paramref name="profile"/>. Other weather drops the bytes without a warning.
    /// </summary>
    private async Task<WindGridOutcome> AwaitLiveWindGridAsync(WeatherProfile profile, Task<GfsGridFetchResult> gridTask, DateTime nowUtc)
    {
        if (!gridTask.IsCompleted)
        {
            DateTime cycle = GfsGridFetcher.NewestCycle(nowUtc);
            StatusText = GfsGridFetcher.FetchingStatus(cycle, GfsGridFetcher.ForecastHour(cycle, nowUtc));
        }

        GfsGridFetchResult grid = await gridTask;
        return WindGridRegistry.IsLiveWeather(profile) ? await AttachLiveWindGridAsync(profile, grid) : WindGridOutcome.None;
    }

    /// <summary>
    /// Uploads the fetched grid and names it on <paramref name="profile"/>; the reason (after the GFS warning) when there is none
    /// to name.
    /// </summary>
    private async Task<WindGridOutcome> AttachLiveWindGridAsync(WeatherProfile profile, GfsGridFetchResult grid)
    {
        if (grid.Grib2 is not { } grib2)
        {
            string reason = grid.FailureReason ?? throw new InvalidOperationException("GFS grid fetch returned neither a grid nor a reason");
            WarnGfsUnavailable(reason, WindsAloftSource.HasFdLayers(profile));
            return new WindGridOutcome(null, reason);
        }

        if ((grid.CycleUtc is not { } cycleUtc) || (grid.ForecastHour is not { } forecastHour))
        {
            throw new InvalidOperationException("GFS grid fetch returned a grid without its cycle and forecast hour");
        }

        (string? hash, string? refusal) = await UploadWindGridAsync(grib2, WindsAloftSource.HasFdLayers(profile));
        if (hash is null)
        {
            return new WindGridOutcome(null, refusal);
        }

        profile.WindGridHash = hash;
        return new WindGridOutcome(new ActiveWindGrid(grib2, hash, cycleUtc, forecastHour), null);
    }

    /// <summary>
    /// Readies a saved or API weather JSON for <c>LoadWeather</c>: marked as holding true wind directions,
    /// whoever wrote it. An embedded grid is uploaded first and its server hash named; a grid that is missing, corrupt or refused
    /// leaves the JSON naming none, with the GFS warning. The JSON returned never carries the embedded bytes.
    /// </summary>
    internal async Task<PreparedWeather> PrepareSavedWeatherAsync(string json)
    {
        SavedWeatherGridExtract extract = SavedWeatherGrid.Extract(MarkWindFrame(json));
        if (extract.GridMissing)
        {
            WarnGfsUnavailable(SavedWeatherGrid.NotInSavedFile, WindsAloftSource.HasFdLayers(extract.Json));
            return new PreparedWeather(extract.Json, new WindGridOutcome(null, SavedWeatherGrid.NotInSavedFile));
        }

        if (extract.Grib2 is not { } grib2)
        {
            return new PreparedWeather(extract.Json, WindGridOutcome.None);
        }

        (string? hash, string? refusal) = await UploadWindGridAsync(grib2, WindsAloftSource.HasFdLayers(extract.Json));
        if (hash is null)
        {
            return new PreparedWeather(SavedWeatherGrid.WithHash(extract.Json, null), new WindGridOutcome(null, refusal));
        }

        string? savedHash = SavedWeatherGrid.NamedHash(extract.Json);
        if (!string.Equals(savedHash, hash, StringComparison.Ordinal))
        {
            _log.SavedWeatherNamesGFSWindGrid(savedHash, hash);
        }

        // The server decoded these bytes to accept them, so the run is read from the same decode.
        return new PreparedWeather(SavedWeatherGrid.WithHash(extract.Json, hash), new WindGridOutcome(ActiveWindGrid.FromGrib2(grib2, hash), null));
    }

    /// <summary>
    /// The weather marked as holding true wind directions. Text that is no JSON object comes back as it stands: the server refuses
    /// it, and its reason is what the user reads.
    /// </summary>
    private string MarkWindFrame(string json)
    {
        try
        {
            return WindFrameMark.Mark(json);
        }
        catch (JsonException ex)
        {
            _log.WeatherToMarkIsNoObject(ex);
            return json;
        }
    }

    /// <summary>
    /// Uploads a grid within the client cap; returns the server's hash, or no hash and the reason after the GFS warning, worded
    /// for whether the weather the grid belongs to flies the FD layers.
    /// </summary>
    private async Task<(string? Hash, string? Refusal)> UploadWindGridAsync(byte[] grib2, bool hasFdLayers)
    {
        if (grib2.Length > WindGridRegistry.MaxGridBytes)
        {
            WarnGfsUnavailable(GfsGridFetcher.OverUploadLimit, hasFdLayers);
            return (null, GfsGridFetcher.OverUploadLimit);
        }

        string hash;
        try
        {
            hash = await _connection.UploadWindGridAsync(grib2);
        }
        catch (HubException ex)
        {
            string refusal = GfsGridFetcher.RefusalReason(ex.Message);
            WarnGfsUnavailable(refusal, hasFdLayers);
            return (null, refusal);
        }

        string localHash = WindGridRegistry.HashOf(grib2);
        if (!string.Equals(localHash, hash, StringComparison.Ordinal))
        {
            _log.GFSWindGridHashedHereBut(localHash, hash);
        }

        return (hash, null);
    }

    /// <summary>Logs the GFS warning and shows it in the terminal, worded for whether this weather flies the FD layers.</summary>
    private void WarnGfsUnavailable(string reason, bool hasFdLayers)
    {
        string warning = GfsGridFetcher.WarningText(reason, hasFdLayers);
        _log.WeatherWarning(warning);
        AddWarningEntry(warning);
    }

    /// <summary>
    /// Shows this client's own load report: the METAR header line, kept over the room's echo of <paramref name="json"/>, and the
    /// status bar's final message.
    /// </summary>
    internal void ApplyLoadedWindsAloft(string json, WindsAloftReport report)
    {
        _loadedWindsAloft = (json, WindsAloftSource.NameOf(json));
        WindsAloftLine = report.Line;
        StatusText = report.Status;
    }

    /// <summary>
    /// A saved or API load's report whenever the load named a grid — held, missing or refused; otherwise its usual status, the
    /// room's weather setting the line. The name shown is the weather's own (<see cref="WindsAloftSource.NameOf"/>), else
    /// <paramref name="fallbackName"/> — the file's stem, or the caller's display name.
    /// </summary>
    internal void ReportSavedWindsAloft(PreparedWeather prepared, string fallbackName, string usualStatus)
    {
        string name = WindsAloftSource.NameOf(prepared.Json) ?? fallbackName;
        bool hasFdLayers = WindsAloftSource.HasFdLayers(prepared.Json);
        if (WindsAloftSource.ForSavedLoad(name, prepared.WindGrid, hasFdLayers) is { } report)
        {
            ApplyLoadedWindsAloft(prepared.Json, report);
        }
        else
        {
            StatusText = usualStatus;
        }
    }

    /// <summary>Sets the winds-aloft line from the room's weather, unless it is the weather this client's own report describes.</summary>
    private void ApplyRoomWindsAloft(WeatherChangedDto dto)
    {
        _lastRoomWeather = dto;
        bool loadersOwn =
            !IsPlaybackMode
            && (_loadedWindsAloft is { } loaded)
            && (dto.Name is not null)
            && string.Equals(dto.Name, loaded.Name, StringComparison.Ordinal)
            && string.Equals(dto.SourceJson, loaded.Json, StringComparison.Ordinal);
        if (loadersOwn)
        {
            return;
        }

        _loadedWindsAloft = null;
        WindsAloftLine = WindsAloftSource.ForRoomWeather(dto, IsPlaybackMode);
    }

    // Take Control and Go Live end playback with a SimState alone, no WeatherChanged: the line is re-read from the last broadcast.
    partial void OnIsPlaybackModeChanged(bool value)
    {
        if (_lastRoomWeather is { } dto)
        {
            ApplyRoomWindsAloft(dto);
        }
    }

    private bool CanLoadLiveWeather() =>
        IsConnected && ActiveRoomId is not null && !string.IsNullOrWhiteSpace(_preferences.ArtccId) && _commandInput.NavDbReady;

    [RelayCommand(CanExecute = nameof(CanClearWeather))]
    private async Task ClearWeatherAsync()
    {
        try
        {
            await _connection.ClearWeatherAsync();
            StatusText = "Weather cleared";
        }
        catch (Exception ex)
        {
            _log.ClearWeatherError(ex);
            StatusText = FailureText.CouldNot("clear the weather", ex);
        }
    }

    private bool CanClearWeather() => CanExecuteInRoom && ActiveWeatherName is not null;

    [RelayCommand(CanExecute = nameof(HasActiveWeather))]
    private async Task SaveWeatherAsync()
    {
        // Captured before the picker opens: the room's weather may change while it is open.
        if (_activeWeatherJson is not { } json)
        {
            return;
        }

        ActiveWindGrid? held = _activeWindGrid;
        string sanitized = SanitizeFileName(ActiveWeatherName ?? "weather");
        string? path = await _filePicker.SaveFileAsync(
            new SaveFileOptions(
                Title: "Save Weather As…",
                SuggestedFileName: sanitized,
                Filters: [new FilePickerFilter("JSON", ["*.json"])],
                DefaultExtension: "json"
            )
        );

        if (path is null)
        {
            return;
        }

        try
        {
            WeatherSaveContents saved = await WeatherSaveGrid.PrepareAsync(json, held, _connection.GetWindGridAsync, _log);
            AdoptFetchedWindGrid(saved.FetchedGrid);
            await File.WriteAllTextAsync(path, saved.Contents);
            string name = Path.GetFileNameWithoutExtension(path);
            _preferences.AddRecentWeather(path, name);
            if (saved.StrippedReason is { } reason)
            {
                string warning = $"Saved without its GFS grid: {reason}";
                _log.WeatherWarning(warning);
                AddWarningEntry(warning);
                StatusText = warning;
            }
            else
            {
                StatusText = $"Weather saved: {name}";
            }
        }
        catch (Exception ex)
        {
            _log.SaveWeatherError(ex);
            StatusText = FailureText.CouldNot("save the weather", ex);
        }
    }

    // A grid fetched for a save is kept, so the next save is free, only while the active weather still names it.
    private void AdoptFetchedWindGrid(ActiveWindGrid? fetched)
    {
        if ((fetched is not null) && SavedWeatherGrid.NamesGrid(_activeWeatherJson, fetched.Hash))
        {
            _activeWindGrid = fetched;
        }
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sanitized = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
        {
            sanitized.Append(invalid.Contains(c) ? '_' : c);
        }
        return sanitized.ToString();
    }

    private void OnWeatherChanged(WeatherChangedDto dto) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyWeatherChanged(dto));

    /// <summary>Applies a room weather change to the METAR list and every radar and ground view. Runs on the UI thread.</summary>
    internal void ApplyWeatherChanged(WeatherChangedDto dto)
    {
        ActiveWeatherName = dto.Name;
        ApplyRoomWindsAloft(dto);

        if (dto.Name is null)
        {
            SetActiveWeatherJson(null, null);
            ApplyDefaultWeatherIfNoWeather();
        }
        else
        {
            // The room's weather keeps the grid bytes only while it names the same grid.
            bool sameGrid = (_activeWindGrid is { } held) && SavedWeatherGrid.NamesGrid(dto.SourceJson, held.Hash);
            SetActiveWeatherJson(dto.SourceJson, sameGrid ? _activeWindGrid : null);

            IReadOnlyList<WeatherDisplayInfo>? allInfo = ExtractAllWeatherDisplay(dto.Metars);
            _allWeatherInfo = allInfo;
            ApplyWeatherToAllViews(allInfo);
            PopulateMetars(dto.Metars);
        }
    }

    public void PopulateMetars(IReadOnlyList<string>? metars)
    {
        _lastPopulatedMetars = metars;
        Metars.Clear();
        if (metars is null)
        {
            return;
        }

        RadarSettingsKey? favorites = ActiveRadarSettingsKey;
        var entries = new List<MetarEntry>(metars.Count);
        foreach (string raw in metars)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            // Strip K prefix for US ICAO stations (KOAK → OAK) for the display label.
            string? stationId = MetarParser.Parse(raw)?.StationId;
            if (stationId is { Length: 4 } && stationId.StartsWith('K'))
            {
                stationId = stationId[1..];
            }

            bool canFavorite = (stationId is not null) && (favorites is not null);
            bool isFavorite =
                (stationId is not null) && (favorites is { } key) && _preferences.IsFavoriteMetarStation(key.MetarScope, key.Value, stationId);
            entries.Add(new MetarEntry(stationId, raw.Trim(), isFavorite, canFavorite));
        }

        // Favorited stations first, then alphabetical within each group; entries whose
        // METAR failed to parse (no station id) sort last, keeping broadcast order.
        foreach (
            MetarEntry? entry in entries
                .OrderByDescending(e => e.IsFavorite)
                .ThenBy(e => e.StationId is null)
                .ThenBy(e => e.StationId, StringComparer.OrdinalIgnoreCase)
        )
        {
            Metars.Add(entry);
        }
    }

    /// <summary>
    /// Re-sorts the METAR list from the last broadcast, picking up the active student position's
    /// (else the scenario's) favorites. Called after a favorite toggle and on every scenario transition.
    /// </summary>
    private void RefreshMetarOrdering()
    {
        if (_lastPopulatedMetars is not null)
        {
            PopulateMetars(_lastPopulatedMetars);
        }
    }

    [RelayCommand]
    private void ToggleMetarFavorite(MetarEntry entry)
    {
        if ((entry.StationId is null) || (ActiveRadarSettingsKey is not { } favorites))
        {
            return;
        }

        _preferences.SetFavoriteMetarStation(favorites.MetarScope, favorites.Value, entry.StationId, !entry.IsFavorite);
        RefreshMetarOrdering();
    }

    private static List<WeatherDisplayInfo>? ExtractAllWeatherDisplay(List<string>? metars)
    {
        if (metars is null || metars.Count == 0)
        {
            return null;
        }

        var list = new List<WeatherDisplayInfo>(metars.Count);
        foreach (string raw in metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(raw);
            if (parsed is null)
            {
                continue;
            }

            // Key the station by the FAA id the layouts, airport pickers and position configs carry: a
            // 4-letter ICAO loses its K or P prefix (KOAK → OAK, PHNL → HNL).
            if (AirportAirlines.NormalizeAirportId(parsed.StationId) is not { } displayId)
            {
                continue;
            }

            list.Add(
                new WeatherDisplayInfo(
                    displayId,
                    parsed.WindDirectionDeg,
                    parsed.WindSpeedKts,
                    parsed.WindGustKts,
                    parsed.AltimeterInHg,
                    parsed.CeilingFeetAgl,
                    parsed.WindVarFromDeg,
                    parsed.WindVarToDeg
                )
            );
        }

        return list.Count > 0 ? list : null;
    }

    /// <summary>
    /// The report for the airport a Ground View depicts, or null when the loaded weather carries no station
    /// for it (or the view's airport is not known yet). Never another airport's report: the view then shows
    /// <see cref="GroundWeatherNote"/> in place of its weather readout. Both ids are normalized, so a
    /// P-prefixed METAR (PHNL) matches the layout's FAA id (HNL).
    /// </summary>
    internal static WeatherDisplayInfo? PickGroundWeather(IReadOnlyList<WeatherDisplayInfo>? allInfo, string? airportId)
    {
        string? normalized = AirportAirlines.NormalizeAirportId(airportId);
        if (allInfo is null || normalized is null)
        {
            return null;
        }

        foreach (WeatherDisplayInfo info in allInfo)
        {
            if (string.Equals(AirportAirlines.NormalizeAirportId(info.StationId), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>
    /// The loaded weather's report for <paramref name="airportId"/> (an FAA or ICAO id), as a Ground View depicting that airport
    /// picks it (<see cref="PickGroundWeather"/>), or null when the weather carries no station for it.
    /// </summary>
    internal WeatherDisplayInfo? GroundWeatherFor(string airportId) => PickGroundWeather(_allWeatherInfo, airportId);

    /// <summary>
    /// The note a Ground View shows instead of a weather readout when the loaded weather carries no station
    /// for the airport it depicts. Null when there is no weather to be missing, when the view's airport is not
    /// known, or when its station is present.
    /// </summary>
    private static string? GroundWeatherNote(IReadOnlyList<WeatherDisplayInfo>? allInfo, string? airportId)
    {
        if (allInfo is not { Count: > 0 } || string.IsNullOrWhiteSpace(airportId))
        {
            return null;
        }

        return PickGroundWeather(allInfo, airportId) is null ? $"No METAR for {airportId}" : null;
    }

    /// <summary>
    /// The note the Scope map tools' weather list shows instead of a weather readout when the loaded weather carries no station
    /// for any of the position's underlying airports. Null when there is no weather to be missing, when no
    /// position filter is set, or when a station matched.
    /// </summary>
    private static string? RadarWeatherNote(IReadOnlyList<WeatherDisplayInfo>? allInfo, IReadOnlyList<string> weatherAirports)
    {
        if (allInfo is not { Count: > 0 } || weatherAirports.Count == 0)
        {
            return null;
        }

        return FilterWeatherForPosition(allInfo, weatherAirports) is { Count: > 0 } ? null : $"No METAR for {string.Join(" ", weatherAirports)}";
    }

    /// <summary>
    /// Filters weather display info to only stations matching the position's underlying airports. Returns all
    /// stations if no position filter is set, and none when the filter matches nothing (the view then shows
    /// <see cref="RadarWeatherNote"/> in place of its weather readout). Both sides are normalized, so a
    /// P-prefixed METAR (PHNL) matches the position's FAA id (HNL).
    /// </summary>
    private static IReadOnlyList<WeatherDisplayInfo>? FilterWeatherForPosition(
        IReadOnlyList<WeatherDisplayInfo>? allInfo,
        IReadOnlyList<string> weatherAirports
    )
    {
        if (allInfo is null)
        {
            return null;
        }

        if (weatherAirports.Count == 0)
        {
            return allInfo;
        }

        var filtered = new List<WeatherDisplayInfo>();
        foreach (WeatherDisplayInfo info in allInfo)
        {
            string? stationId = AirportAirlines.NormalizeAirportId(info.StationId);
            if (
                stationId is not null
                && weatherAirports.Any(a => string.Equals(AirportAirlines.NormalizeAirportId(a), stationId, StringComparison.OrdinalIgnoreCase))
            )
            {
                filtered.Add(info);
            }
        }

        return filtered;
    }

    /// <summary>
    /// Pushes a freshly-extracted weather set to every Ground View instance. Each ground view picks the
    /// report for the airport it is showing, so the instances can legitimately end up displaying different
    /// stations.
    /// </summary>
    private void ApplyWeatherToAllViews(IReadOnlyList<WeatherDisplayInfo>? allInfo)
    {
        foreach (GroundViewModel ground in AllGroundViews)
        {
            ground.WeatherInfo = PickGroundWeather(allInfo, ground.Layout?.AirportId);
            ground.WeatherNote = GroundWeatherNote(allInfo, ground.Layout?.AirportId);
        }

        RefreshScopeWeather();
    }

    /// <summary>
    /// Re-reads the weather lines of every Scope window: after a weather load, when the active position changes
    /// (<see cref="OnPositionDisplayChanged"/>), and after a scenario unload drops the position filter.
    /// </summary>
    internal void RefreshScopeWeather()
    {
        foreach (ScopeViewModel scope in AllScopeViews)
        {
            scope.RefreshWeather();
        }
    }

    /// <summary>
    /// When no weather profile is loaded, fills the METAR view AND the radar/ground per-airport
    /// wind/altimeter overlays with a standard default report (calm wind, 10SM, clear, 29.92) for
    /// each scenario airport, so every weather surface reflects the calm/standard conditions the sim
    /// already applies rather than showing nothing. No-op when real weather is loaded.
    /// </summary>
    private void ApplyDefaultWeatherIfNoWeather()
    {
        if (HasActiveWeather)
        {
            return;
        }

        DateTime now = WallClock.GetUtcNow().UtcDateTime;
        var defaults = new List<string>();
        foreach (string icao in CollectScenarioAirportIcaos())
        {
            defaults.Add(DefaultMetar.Build(icao, now));
        }

        PopulateMetars(defaults);

        IReadOnlyList<WeatherDisplayInfo>? allInfo = ExtractAllWeatherDisplay(defaults);
        _allWeatherInfo = allInfo;
        ApplyWeatherToAllViews(allInfo);
    }

    /// <summary>
    /// Redraws the Scope's weather after the position's airport filter changed, which raises no change notification;
    /// with no weather loaded, shows the default METARs instead.
    /// </summary>
    private void RefreshWeatherForPositionFilter()
    {
        if (HasActiveWeather)
        {
            RefreshScopeWeather();
        }
        else
        {
            ApplyDefaultWeatherIfNoWeather();
        }
    }

    private List<string> CollectScenarioAirportIcaos()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            string upper = id.Trim().ToUpperInvariant();
            string icao = MetarParser.ToIcao(upper);
            // The same airport arrives in either form (a position's "HNL", a scenario's "PHNL"): key the
            // dedupe on the normalized id so one airport gets one default report, not two.
            if (seen.Add(AirportAirlines.NormalizeAirportId(icao) ?? icao))
            {
                result.Add(icao);
            }
        }

        foreach (string airport in ScopeMaps.WeatherAirports)
        {
            Add(airport);
        }

        Add(ActiveScenarioPrimaryAirportId);

        // Every Ground View's own airport as well: with no profile loaded each view's overlay shows the
        // synthetic fair-weather report for the airport it depicts, which exists only if it is listed here.
        foreach (GroundViewModel ground in AllGroundViews)
        {
            Add(ground.Layout?.AirportId);
        }

        return result;
    }
}

internal static partial class MainViewModelWeatherLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Loading weather from {Path}")]
    internal static partial void LoadingWeatherFrom(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Weather load failed: {Message}")]
    internal static partial void WeatherLoadFailed(this ILogger logger, string? message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Weather load error")]
    internal static partial void WeatherLoadError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading weather from API: {Name}")]
    internal static partial void LoadingWeatherFromAPI(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    internal static partial void WeatherWarning(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live weather load failed: {Message}")]
    internal static partial void LiveWeatherLoadFailed(this ILogger logger, string? message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Live weather error")]
    internal static partial void LiveWeatherError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "GFS grid fetch stopped without live weather to go with it ({Outcome})")]
    internal static partial void GFSGridFetchStoppedWithoutLive(this ILogger logger, string outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "GFS grid fetch faulted")]
    internal static partial void GFSGridFetchFaulted(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Saved weather names GFS wind grid {SavedHash}, but the server stored its bytes as {Hash}; using the server's"
    )]
    internal static partial void SavedWeatherNamesGFSWindGrid(this ILogger logger, string? savedHash, string hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GFS wind grid hashed {LocalHash} here but the server returned {Hash}; using the server's")]
    internal static partial void GFSWindGridHashedHereBut(this ILogger logger, string localHash, string hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Weather text is not a JSON object; sending it unmarked for the server to refuse")]
    internal static partial void WeatherToMarkIsNoObject(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Clear weather error")]
    internal static partial void ClearWeatherError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Save weather error")]
    internal static partial void SaveWeatherError(this ILogger logger, Exception ex);
}
