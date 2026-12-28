using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Discord;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Scenario loading, difficulty selection, and unloading.
/// </summary>
public partial class MainViewModel
{
    // Pending scenario source: either a file path or pre-fetched JSON from the API.
    private string? _pendingScenarioSource;
    private string? _pendingApiScenarioId;

    // Set by LoadTestScenarioAsync for its one load, whatever its outcome, and carried through the setup dialog by
    // _pendingDifficultySkipRecent: a Test in Room load never enters Recent Scenarios.
    private bool _skipRecentScenario;
    private bool _pendingDifficultySkipRecent;

    // The scenario sidecar text a Test in Room load parked at the setup dialog carries (ScenarioPayload.CarriedSidecarJson),
    // held for the dialog's round trip; null for every other load.
    private string? _pendingDifficultySidecarJson;

    // The layout overrides the next load applies: set by the entry point that starts it (a Load Scenario window pick; none
    // for every other entry) and taken by ExecuteLoadScenario, so a pick parked at the switch question never reaches another
    // load. _pendingDifficultyLayoutOverrides carries them through the setup dialog.
    private IReadOnlyList<LayoutOverrideFile> _pendingLayoutOverrides = [];
    private IReadOnlyList<LayoutOverrideFile> _pendingDifficultyLayoutOverrides = [];

    /// <summary>
    /// Sends a load to the server: the scenario and the sidecar it carries, with the three solo pacing percentages
    /// (parking initial call-up, arrival generator, go-around). Tests replace it to see what a load sends.
    /// </summary>
    internal Func<
        ServerConnection,
        ScenarioPayload,
        (int Parking, int Arrival, int GoAround),
        Task<LoadScenarioResultDto>
    > SendLoadScenario { get; set; } =
        static (connection, payload, rates) =>
            connection.LoadScenarioAsync(
                new LoadScenarioRequestDto(
                    payload.Json,
                    rates.Parking,
                    rates.Arrival,
                    rates.GoAround,
                    [.. payload.LayoutOverrideIds],
                    payload.CarriedSidecarJson
                )
            );

    /// <summary>
    /// Uploads one layout override for the load about to be sent (<see cref="ServerConnection.UploadLayoutOverrideAsync"/>):
    /// the airport, the file's GeoJSON and its name. Tests replace it to see what a load uploads, and in what order.
    /// </summary>
    internal Func<
        ServerConnection,
        (string AirportId, string GeoJson, string FileName),
        Task<LayoutOverrideUploadResultDto>
    > UploadLayoutOverride { get; set; } =
        static (connection, upload) => connection.UploadLayoutOverrideAsync(upload.AirportId, upload.GeoJson, upload.FileName);

    // When the active scenario started, as Discord counts it: a joiner's is back-dated by the room's
    // elapsed time so the timer on their profile matches everyone else's rather than restarting at zero.
    private long _richPresenceStartUnixSeconds;

    /// <summary>
    /// Where the active scenario is published as the user's Discord status. Null when the app runs
    /// without the service — headless test hosts, and any host that does not construct it.
    /// </summary>
    public IRichPresencePublisher? RichPresence { get; set; }

    [RelayCommand(CanExecute = nameof(CanLoadScenario))]
    private async Task LoadScenarioAsync()
    {
        if (string.IsNullOrWhiteSpace(ScenarioFilePath) && string.IsNullOrWhiteSpace(_pendingScenarioSource))
        {
            StatusText = "No scenario selected";
            return;
        }

        if (ActiveScenarioId is not null)
        {
            ShowScenarioSwitchConfirmation = true;
            return;
        }

        await ExecuteLoadScenario(null);
    }

    /// <summary>
    /// Export Room as Scenario is offered to the users who may load one (mentor/instructor in a room), once the room has
    /// an aircraft to export.
    /// </summary>
    public bool CanExportRoomAsScenario => CanLoadScenario && (Aircraft.Count > 0);

    private void WireScenarioExportAvailability()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CanLoadScenario))
            {
                OnPropertyChanged(nameof(CanExportRoomAsScenario));
            }
        };
        Aircraft.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanExportRoomAsScenario));
    }

    /// <summary>
    /// Asks the server for the room's aircraft as scenario JSON, lets the user choose where to save it, and writes it.
    /// Returns the aircraft the author still has to give presets or delete — empty when there are none, or when the export
    /// was refused, cancelled or failed (each of which is reported in the terminal).
    /// </summary>
    public async Task<IReadOnlyList<ScenarioExportFlagDto>> ExportRoomAsScenarioAsync()
    {
        ScenarioExportResultDto result;
        try
        {
            result = await _connection.ExportRoomAsScenarioAsync();
        }
        catch (Exception ex)
        {
            _log.ExportRoomAsScenarioFailed(ex);
            AddWarningEntry($"Export failed: {ex.Message}");
            return [];
        }

        if ((result.DeniedReason is not null) || (result.Json is null))
        {
            AddWarningEntry(result.DeniedReason ?? "Export failed: the server returned no scenario");
            return [];
        }

        string name = string.IsNullOrWhiteSpace(result.Name) ? "room snapshot" : result.Name;
        string? path = await _filePicker.SaveFileAsync(
            new SaveFileOptions(
                Title: "Export Room as Scenario",
                SuggestedFileName: $"{SanitizeFileName(name)}.json",
                Filters: [new FilePickerFilter("JSON", ["*.json"])],
                DefaultExtension: "json"
            )
        );
        if (path is null)
        {
            return [];
        }

        try
        {
            await File.WriteAllTextAsync(path, result.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.WritingExportedScenarioToFailed(ex, path);
            AddWarningEntry($"Export failed: could not write {path}: {ex.Message}");
            return [];
        }

        AddSystemEntry($"Exported {result.AircraftCount} aircraft to {path} ({result.Flags.Count} need review). Weather is not included.");
        return result.Flags;
    }

    /// <summary>
    /// Loads a scenario from pre-fetched JSON, auto-selecting the hardest difficulty.
    /// Used by --scenario CLI argument to skip interactive dialogs.
    /// </summary>
    public async Task AutoLoadScenarioFromJsonAsync(string json, string displayName, string apiId)
    {
        _pendingScenarioSource = json;
        _pendingApiScenarioId = apiId;
        ScenarioFilePath = displayName;
        LoadOverlay.BeginLocal(displayName);

        try
        {
            (string scenarioJson, List<string> warnings, string scenarioId) = await Task.Run(() => SelectHardestDifficulty(json));
            foreach (string w in warnings)
            {
                AddWarningEntry($"[WARN] {w}");
            }

            _pendingScenarioSource = null;
            _pendingApiScenarioId = null;
            (int defaultParkingRate, int defaultArrivalRate) = NoDialogLoadRates();
            await SendScenarioToServer(
                new ScenarioPayload(scenarioJson, null),
                apiId,
                defaultParkingRate,
                defaultArrivalRate,
                _preferences.GetSoloGoAroundProbability(scenarioId)
            );
        }
        catch (Exception ex)
        {
            _log.AutoLoadScenarioError(ex);
            LoadOverlay.ApplyRefusal();
            ReportScenarioActionFailure("Load", ex.Message);
        }
    }

    /// <summary>
    /// Filters the scenario to its hardest difficulty when it offers two or more, and resolves its identity. Pure, so it
    /// runs off the UI thread.
    /// </summary>
    private (string Json, List<string> Warnings, string ScenarioId) SelectHardestDifficulty(string json)
    {
        List<string> difficulties = ScenarioDifficultyHelper.GetAvailableDifficulties(json);
        if (difficulties.Count < 2)
        {
            return (json, [], ScenarioIdentity.ResolveFromJson(json));
        }

        string hardest = difficulties[^1];
        _log.AutoSelectingDifficulty(hardest);

        return FilterAndResolve(json, hardest);
    }

    /// <summary>Filters the scenario to one difficulty level (none: unfiltered) and resolves its identity, off the UI thread.</summary>
    private static (string Json, List<string> Warnings, string ScenarioId) FilterAndResolve(string json, string? level)
    {
        if (level is null)
        {
            return (json, [], ScenarioIdentity.ResolveFromJson(json));
        }

        (string filtered, List<string> warnings) = ScenarioDifficultyHelper.FilterByDifficulty(json, level);
        return (filtered, warnings, ScenarioIdentity.ResolveFromJson(filtered));
    }

    /// <summary>The overlay title at the click: the catalog name, or the local file's name.</summary>
    private string ScenarioLoadTitle(bool fromCatalog) => fromCatalog ? ScenarioFilePath : Path.GetFileName(ScenarioFilePath);

    /// <summary>
    /// Loads a scenario from pre-fetched JSON (e.g. from the vNAS data API), applying <paramref name="layoutOverrides"/>
    /// (a Load Scenario window pick; empty for none).
    /// </summary>
    public async Task LoadScenarioFromJsonAsync(string json, string displayName, string? apiId, IReadOnlyList<LayoutOverrideFile> layoutOverrides)
    {
        _pendingScenarioSource = json;
        _pendingApiScenarioId = apiId;
        _pendingLayoutOverrides = layoutOverrides;
        ScenarioFilePath = displayName;

        if (ActiveScenarioId is not null)
        {
            ShowScenarioSwitchConfirmation = true;
            return;
        }

        await ExecuteLoadScenario(null);
    }

    /// <summary>
    /// The Scenario Editor's Test in Room load: loads pre-fetched JSON as <see cref="LoadScenarioFromJsonAsync"/> does, but
    /// never asks to replace a running scenario (the editor already asked) and never enters Recent Scenarios. An ordinary
    /// load still waiting in the main window, at its switch question or its setup dialog, is dropped: the editor's Yes
    /// replaces it.
    /// </summary>
    /// <param name="json">The working copy's scenario JSON.</param>
    /// <param name="displayName">The scenario's name, shown as the load's title.</param>
    /// <param name="apiId">The server scenario the copy came from; null for a local-only copy.</param>
    /// <param name="scenarioSidecarJson">
    /// The Scenario Editor's sidecar file text the load carries ("{}" when the editor has none), which the server uses in
    /// place of its bundled sidecar; null sends none.
    /// </param>
    /// <returns>A task that completes when the load has run, or has stopped at the setup dialog.</returns>
    public async Task LoadTestScenarioAsync(string json, string displayName, string? apiId, string? scenarioSidecarJson)
    {
        ShowScenarioSwitchConfirmation = false;
        if (ShowScenarioSetup)
        {
            CancelScenarioSetup();
        }

        _pendingScenarioSource = json;
        _pendingApiScenarioId = apiId;
        _pendingLayoutOverrides = [];
        ScenarioFilePath = displayName;
        _skipRecentScenario = true;
        try
        {
            await ExecuteLoadScenario(scenarioSidecarJson);
        }
        finally
        {
            _skipRecentScenario = false;
        }
    }

    [RelayCommand]
    private async Task ConfirmScenarioSwitchAsync()
    {
        ShowScenarioSwitchConfirmation = false;
        await ExecuteLoadScenario(null);
    }

    [RelayCommand]
    private void CancelScenarioSwitch()
    {
        ShowScenarioSwitchConfirmation = false;
        _pendingScenarioSource = null;
        _pendingApiScenarioId = null;
        _pendingLayoutOverrides = [];
    }

    /// <summary>
    /// Loads the scenario file at <paramref name="filePath"/> as the Load Scenario command does, applying
    /// <paramref name="layoutOverrides"/> (a Load Scenario window pick; empty for a Recent Scenarios load).
    /// </summary>
    public async Task LoadScenarioFileAsync(string filePath, IReadOnlyList<LayoutOverrideFile> layoutOverrides)
    {
        ScenarioFilePath = filePath;
        _pendingLayoutOverrides = layoutOverrides;
        await LoadScenarioCommand.ExecuteAsync(null);
    }

    // Loads the pending scenario (or the file at ScenarioFilePath), carrying carriedSidecarJson with it (null for every load
    // but Test in Room's).
    private async Task ExecuteLoadScenario(string? carriedSidecarJson)
    {
        IReadOnlyList<LayoutOverrideFile> layoutOverrides = _pendingLayoutOverrides;
        _pendingLayoutOverrides = [];
        LoadOverlay.BeginLocal(ScenarioLoadTitle(fromCatalog: _pendingScenarioSource is not null));
        try
        {
            string json;
            string? apiId = null;
            if (_pendingScenarioSource is not null)
            {
                json = _pendingScenarioSource;
                apiId = _pendingApiScenarioId;
                _pendingScenarioSource = null;
                _pendingApiScenarioId = null;
                if (_log.IsEnabled(LogLevel.Information))
                {
                    _log.LoadingScenarioFromAPI(ScenarioFilePath);
                }
            }
            else
            {
                if (_log.IsEnabled(LogLevel.Information))
                {
                    _log.LoadingScenarioFrom(ScenarioFilePath);
                }

                json = await File.ReadAllTextAsync(ScenarioFilePath);
            }

            string seedScenarioId = await Task.Run(() => ScenarioIdentity.ResolveFromJson(json));
            bool soloTrainingMode = _preferences.SoloTrainingMode;
            int parkingRate = _preferences.SoloParkingInitialCallupRatePercent;
            int arrivalRate = _preferences.SoloArrivalGeneratorRatePercent;
            int goAroundProbability = _preferences.GetSoloGoAroundProbability(seedScenarioId);
            ScenarioSetupPlan setupPlan = await Task.Run(() =>
                ScenarioSetupPlan.Create(json, soloTrainingMode, parkingRate, arrivalRate, goAroundProbability)
            );

            if (setupPlan.RequiresSetup)
            {
                LoadOverlay.ApplyRefusal();
                ShowScenarioSetupDialog(setupPlan, new ScenarioPayload(json, carriedSidecarJson) { LayoutOverrides = layoutOverrides }, apiId);
                return;
            }

            (int defaultParkingRate, int defaultArrivalRate) = NoDialogLoadRates();
            await SendScenarioToServer(
                new ScenarioPayload(json, carriedSidecarJson) { LayoutOverrides = layoutOverrides },
                apiId,
                defaultParkingRate,
                defaultArrivalRate,
                goAroundProbability
            );
        }
        catch (Exception ex)
        {
            _log.ScenarioLoadError(ex);
            LoadOverlay.ApplyRefusal();
            ReportScenarioActionFailure("Load", ex.Message);
        }
    }

    private void ShowScenarioSetupDialog(ScenarioSetupPlan setupPlan, ScenarioPayload payload, string? apiId)
    {
        DifficultyOptions.Clear();
        foreach (DifficultyOption option in setupPlan.DifficultyOptions)
        {
            DifficultyOptions.Add(option);
        }

        OnPropertyChanged(nameof(ShowScenarioSetupDifficulty));
        SelectedDifficultyIndex = setupPlan.SelectedDifficultyIndex;
        ShowScenarioSetupPacingControls = setupPlan.ShowPacingControls;
        ShowScenarioSetupParkingInitialCallupRate = setupPlan.ShowParkingInitialCallupRate;
        ShowScenarioSetupArrivalGeneratorRate = setupPlan.ShowArrivalGeneratorRate;
        ShowScenarioSetupGoAroundProbability = setupPlan.ShowGoAroundProbability;
        ScenarioSetupParkingInitialCallupRatePercent = setupPlan.ParkingInitialCallupRatePercent;
        ScenarioSetupParkingInitialCallupIntervalSeconds = SoloPacing.ParkingInitialCallupRateToIntervalSeconds(
            setupPlan.ParkingInitialCallupRatePercent
        );
        ScenarioSetupArrivalGeneratorRatePercent = setupPlan.ArrivalGeneratorRatePercent;
        ScenarioSetupSoloGoAroundProbabilityPercent = setupPlan.GoAroundProbabilityPercent;
        _pendingScenarioJson = payload.Json;
        _pendingDifficultyApiId = apiId;
        _pendingDifficultySkipRecent = _skipRecentScenario;
        _pendingDifficultySidecarJson = payload.CarriedSidecarJson;
        _pendingDifficultyLayoutOverrides = payload.LayoutOverrides;
        ShowScenarioSetup = true;
    }

    [RelayCommand]
    private async Task ConfirmScenarioSetupAsync()
    {
        ShowScenarioSetup = false;
        string? json = _pendingScenarioJson;
        string? apiId = _pendingDifficultyApiId;
        bool skipRecent = _pendingDifficultySkipRecent;
        var payload = new ScenarioPayload(json ?? "", _pendingDifficultySidecarJson) { LayoutOverrides = _pendingDifficultyLayoutOverrides };
        _pendingScenarioJson = null;
        _pendingDifficultyApiId = null;
        _pendingDifficultySkipRecent = false;
        _pendingDifficultySidecarJson = null;
        _pendingDifficultyLayoutOverrides = [];

        if (json is null)
        {
            return;
        }

        string? level = null;
        if (DifficultyOptions.Count > 0)
        {
            if (SelectedDifficultyIndex < 0 || SelectedDifficultyIndex >= DifficultyOptions.Count)
            {
                return;
            }

            level = DifficultyOptions[SelectedDifficultyIndex].Level;
        }

        (bool SaveGoAround, (int ParkingRate, int ArrivalRate, int GoAroundProbability) Rates) setup = ResolveSetupRates();
        DifficultyOptions.Clear();
        OnPropertyChanged(nameof(ShowScenarioSetupDifficulty));
        _skipRecentScenario = skipRecent;
        try
        {
            await SendConfirmedScenarioAsync(payload, level, apiId, setup.SaveGoAround, setup.Rates);
        }
        finally
        {
            _skipRecentScenario = false;
        }
    }

    /// <summary>
    /// The rates the dialog's load sends — the chosen values, or the stored Settings default for a pacing control the
    /// dialog did not offer (<see cref="SoloPacing.SelectLoadRates"/>) — and whether the go-around choice is stored for
    /// the scenario. The pacing pair is for this load only: the dialog seeds it from the Settings defaults and never
    /// writes it back.
    /// </summary>
    private (bool SaveGoAround, (int ParkingRate, int ArrivalRate, int GoAroundProbability) Rates) ResolveSetupRates()
    {
        int parkingRate = SoloPacing.ParkingInitialCallupIntervalSecondsToRate(ScenarioSetupParkingInitialCallupIntervalSeconds);
        int arrivalRate = Math.Clamp(ScenarioSetupArrivalGeneratorRatePercent, 0, 100);
        int goAroundProbability = Math.Clamp(ScenarioSetupSoloGoAroundProbabilityPercent, 0, 100);
        (int loadParkingRate, int loadArrivalRate) = SoloPacing.SelectLoadRates(
            ShowScenarioSetupParkingInitialCallupRate,
            ShowScenarioSetupArrivalGeneratorRate,
            (parkingRate, arrivalRate),
            SoloPacing.LoadDefaults(_preferences)
        );
        return (
            ShowScenarioSetupPacingControls && ShowScenarioSetupGoAroundProbability,
            (loadParkingRate, loadArrivalRate, ShowScenarioSetupGoAroundProbability ? goAroundProbability : 0)
        );
    }

    /// <summary>The pacing pair a load the setup dialog did not interrupt sends: the stored Settings defaults.</summary>
    private (int ParkingRate, int ArrivalRate) NoDialogLoadRates()
    {
        (int ParkingInitialCallupRatePercent, int ArrivalGeneratorRatePercent) defaults = SoloPacing.LoadDefaults(_preferences);
        return SoloPacing.SelectLoadRates(showParking: false, showArrival: false, chosen: defaults, defaults: defaults);
    }

    /// <summary>
    /// The setup dialog's load: opens the overlay again, filters to the chosen difficulty off the UI thread, stores the
    /// go-around probability for the scenario when the dialog offered it, and sends the scenario.
    /// </summary>
    private async Task SendConfirmedScenarioAsync(
        ScenarioPayload payload,
        string? level,
        string? apiId,
        bool saveGoAround,
        (int ParkingRate, int ArrivalRate, int GoAroundProbability) rates
    )
    {
        LoadOverlay.BeginLocal(ScenarioLoadTitle(fromCatalog: apiId is not null));
        try
        {
            (string scenarioJson, List<string> warnings, string scenarioId) = await Task.Run(() => FilterAndResolve(payload.Json, level));
            foreach (string w in warnings)
            {
                AddWarningEntry($"[WARN] {w}");
            }

            if (saveGoAround)
            {
                _preferences.SetSoloGoAroundProbabilityForScenario(scenarioId, rates.GoAroundProbability);
            }

            await SendScenarioToServer(payload with { Json = scenarioJson }, apiId, rates.ParkingRate, rates.ArrivalRate, rates.GoAroundProbability);
        }
        catch (Exception ex)
        {
            _log.ScenarioLoadError(ex);
            LoadOverlay.ApplyRefusal();
            ReportScenarioActionFailure("Load", ex.Message);
        }
    }

    [RelayCommand]
    private void CancelScenarioSetup()
    {
        ShowScenarioSetup = false;
        _pendingScenarioJson = null;
        _pendingDifficultyApiId = null;
        _pendingDifficultySkipRecent = false;
        _pendingDifficultySidecarJson = null;
        _pendingDifficultyLayoutOverrides = [];
        DifficultyOptions.Clear();
        OnPropertyChanged(nameof(ShowScenarioSetupDifficulty));
        ShowScenarioSetupPacingControls = false;
        ShowScenarioSetupParkingInitialCallupRate = false;
        ShowScenarioSetupArrivalGeneratorRate = false;
        ShowScenarioSetupGoAroundProbability = false;
    }

    /// <summary>
    /// ARTCC-tab load path. Fetches the canonical scenario JSON from the server (gated by the caller's
    /// permitted ARTCCs and rating against the canonical fields), then runs it through the standard
    /// JSON load pipeline — so catalog loads get the same difficulty and solo-pacing setup as
    /// local-file loads. Surfaces the gate denial inline when the scenario is out of reach.
    /// </summary>
    public async Task LoadScenarioFromIdAsync(string apiScenarioId, string? displayName, IReadOnlyList<LayoutOverrideFile> layoutOverrides)
    {
        try
        {
            ScenarioJsonResultDto result = await _connection.GetScenarioJsonByIdAsync(apiScenarioId);

            if (result.AccessDeniedReason is { } reason)
            {
                _log.ScenarioLoadDenied(reason);

                StatusText = reason;
                AddSystemEntry($"Access denied: {reason}");
                return;
            }

            if (result.Json is null)
            {
                _log.ScenarioFetchByIdReturnedNo();
                StatusText = "Scenario load failed";
                return;
            }

            await LoadScenarioFromJsonAsync(result.Json, displayName ?? apiScenarioId, apiScenarioId, layoutOverrides);
        }
        catch (Exception ex)
        {
            _log.LoadScenarioByIdError(ex);
            ReportScenarioActionFailure("Load", ex.Message);
        }
    }

    private async Task SendScenarioToServer(
        ScenarioPayload payload,
        string? apiId,
        int soloParkingInitialCallupRatePercent,
        int soloArrivalGeneratorRatePercent,
        int soloGoAroundProbabilityPercent
    )
    {
        IReadOnlyList<string> layoutOverrideIds = await UploadLayoutOverridesAsync(payload.LayoutOverrides);
        LoadScenarioResultDto result = await SendLoadScenario(
            _connection,
            payload with
            {
                LayoutOverrideIds = layoutOverrideIds,
            },
            (soloParkingInitialCallupRatePercent, soloArrivalGeneratorRatePercent, soloGoAroundProbabilityPercent)
        );

        if (!result.Success)
        {
            ReportLoadFailure(result);
            return;
        }

        LoadOverlay.ApplyResult(result);
        ApplyScenarioResult(result);
        RememberLoadedScenario(result, apiId);
        StatusText = $"Loaded '{result.Name}': " + $"{result.AllAircraft.Count} aircraft";
        AddSystemEntry($"Scenario loaded: {result.Name}" + $" ({result.AllAircraft.Count} aircraft)");

        // Warnings are already displayed and logged via PendingBroadcasts from the server.
    }

    /// <summary>
    /// Reads every override file again and checks its size, then uploads each, returning the ids in order. Runs after the
    /// load's last confirm, since a load drops the connection's uploads it does not name. A file that cannot be read or is
    /// over the cap throws before anything is uploaded; a refused upload throws with the server's reason and the file named.
    /// Either way the load is not sent.
    /// </summary>
    private async Task<IReadOnlyList<string>> UploadLayoutOverridesAsync(IReadOnlyList<LayoutOverrideFile> files)
    {
        var maps = new List<(LayoutOverrideFile File, string GeoJson)>(files.Count);
        foreach (LayoutOverrideFile file in files)
        {
            (string? geoJson, string? problem) = await LayoutOverrideFileReader.ReadAsync(file.FilePath);
            maps.Add((file, geoJson ?? throw new InvalidDataException(problem)));
        }

        var ids = new List<string>(maps.Count);
        foreach ((LayoutOverrideFile file, string geoJson) in maps)
        {
            string fileName = Path.GetFileName(file.FilePath);
            try
            {
                ids.Add((await UploadLayoutOverride(_connection, (file.AirportId, geoJson, fileName))).Id);
            }
            catch (HubException ex)
            {
                throw new InvalidDataException(
                    $"Layout override {fileName} for {file.AirportId} was refused: {GfsGridFetcher.RefusalReason(ex.Message)}",
                    ex
                );
            }
        }

        return ids;
    }

    /// <summary>
    /// A load the server did not complete. With a step table the overlay stays open on the failed step; a refusal before
    /// the load started has none and closes it. Either way the server's reason reaches the terminal and the status bar.
    /// </summary>
    internal void ReportLoadFailure(LoadScenarioResultDto result)
    {
        // The failed load starts no run, so where it began marks nothing.
        _loadStartSequence = null;
        if (result.Steps.Count > 0)
        {
            LoadOverlay.ApplyResult(result);
        }
        else
        {
            LoadOverlay.ApplyRefusal();
        }

        string? reason = result.Warnings.FirstOrDefault();
        _log.ScenarioLoadFailed(reason ?? "(no reason given)");
        if (reason is null)
        {
            StatusText = "Scenario load failed";
            return;
        }

        StatusText = reason;
        AddSystemEntry(reason);
    }

    /// <summary>
    /// Records a completed load in Recent Scenarios (by its server id, else its file) and logs it; a Test in Room load is
    /// logged only. Internal so a test can check the skip while a load runs, as no load completes headless.
    /// </summary>
    internal void RememberLoadedScenario(LoadScenarioResultDto result, string? apiId)
    {
        string scenarioName = result.Name;
        if (_skipRecentScenario)
        {
            _log.TestInRoomLoadOfNot(scenarioName);
        }
        else if (apiId is not null)
        {
            _preferences.AddRecentScenario("", scenarioName, apiId);
        }
        else if (File.Exists(ScenarioFilePath))
        {
            _preferences.AddRecentScenario(ScenarioFilePath, scenarioName);
        }

        _log.ScenarioLoadedAircraftDelayedTotalWarnings(
            result.Name,
            result.ScenarioId,
            result.AircraftCount,
            result.DelayedCount,
            result.AllAircraft.Count,
            result.Warnings.Count
        );
    }

    /// <summary>
    /// A scenario load progress event for this client's load, raised on a SignalR thread: applied to the overlay on the UI
    /// thread. It may arrive before or after the load's RPC returns.
    /// </summary>
    internal void OnScenarioLoadProgress(ScenarioLoadProgressDto progress) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => LoadOverlay.ApplyProgress(progress));

    /// <summary>
    /// The room's load flag changed (<c>RoomLoadingChanged</c>, raised on a SignalR thread): a member's load started
    /// (<paramref name="loadingBy"/>, their initials) or ended (null).
    /// </summary>
    /// <remarks>
    /// The server raises the flag before it sends the load's own lines (its warnings and the "loaded scenario" line), so
    /// clearing the terminal when the flag goes up keeps them. Only this live event clears, and only when no load was
    /// already running: a join or reconnect mid-load reports the flag through the room state and must keep the lines.
    /// </remarks>
    internal void OnRoomLoadingChanged(string? loadingBy) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if ((loadingBy is not null) && (RoomLoadingBy is null))
            {
                _loadStartSequence = TerminalEntry.LastSequence;
                ClearTerminalForNewRun();
            }

            SetRoomLoadingBy(loadingBy);
        });

    /// <summary>
    /// Records who is loading a scenario in the room and, while someone is, says so in the status bar. The load
    /// ending replaces that status line with a note of its own, unless something else has spoken since.
    /// </summary>
    private void SetRoomLoadingBy(string? loadingBy)
    {
        string? previous = RoomLoadingBy;
        RoomLoadingBy = loadingBy;
        if (loadingBy is not null)
        {
            StatusText = RoomLoadingStatusText(loadingBy);
            return;
        }

        if ((previous is not null) && (StatusText == RoomLoadingStatusText(previous)))
        {
            StatusText = $"Load by {previous} ended";
        }
    }

    partial void OnRoomLoadingByChanged(string? value) => NotifyRoomLoadingChanged();

    /// <summary>Re-evaluates every command a running scenario load disables.</summary>
    private void NotifyRoomLoadingChanged()
    {
        OnPropertyChanged(nameof(IsRoomLoading));
        OnPropertyChanged(nameof(CanLoadScenario));
        OnPropertyChanged(nameof(CanStartLiveSession));
        LoadScenarioCommand.NotifyCanExecuteChanged();
        UnloadScenarioCommand.NotifyCanExecuteChanged();
        RestartScenarioCommand.NotifyCanExecuteChanged();
        NotifyRewindCommandsCanExecuteChanged();
    }

    /// <summary>
    /// The status line while a member's load runs. It never names the scenario: mid-load the room state still carries the
    /// previous scenario's name.
    /// </summary>
    private static string RoomLoadingStatusText(string initials) => $"Loading a scenario (by {initials})…";

    [RelayCommand(CanExecute = nameof(CanUnloadScenario))]
    private async Task UnloadScenarioAsync()
    {
        if (ActiveScenarioId is null)
        {
            StatusText = "No active scenario";
            return;
        }

        try
        {
            ApplyUnloadResult(await _connection.UnloadScenarioAircraftAsync());
        }
        catch (Exception ex)
        {
            _log.UnloadScenarioFailed(ex);
            ReportScenarioActionFailure("Unload", ex.Message);
        }
    }

    /// <summary>
    /// The server's answer to this client's unload: a confirmation to ask for while other clients are in the room, else the
    /// unload is done and the room title takes the label the room fell back to.
    /// </summary>
    internal void ApplyUnloadResult(UnloadScenarioResultDto result)
    {
        if (result.RequiresConfirmation)
        {
            PendingUnloadScenarioWarning = result.Message;
            ShowUnloadScenarioConfirmation = true;
            return;
        }

        ClearScenarioState();
        RelabelRoomTitle(result.ArtccId);
        StatusText = "Scenario unloaded";
    }

    private bool CanUnloadScenario() => CanExecuteInRoom && HasScenario && !IsNonMentor && !IsRoomLoading;

    /// <summary>
    /// Re-runs the loaded scenario from the top with freshly generated traffic. Open to every room
    /// member, mentor or not: unlike Unload it cannot strand the room or switch scenarios, so it is not
    /// one of the mentor-only footgun actions.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestartScenario))]
    private void RestartScenario()
    {
        if (ActiveScenarioId is null)
        {
            StatusText = "No active scenario";
            return;
        }

        ShowRestartScenarioConfirmation = true;
    }

    private bool CanRestartScenario() => CanExecuteInRoom && HasScenario && !IsRoomLoading;

    [RelayCommand]
    private async Task ConfirmRestartScenarioAsync()
    {
        ShowRestartScenarioConfirmation = false;
        try
        {
            CommandResultDto result = await _connection.RestartScenarioAsync();
            if (!result.Success)
            {
                ReportScenarioActionFailure("Restart", result.Message ?? "Restart failed");
                return;
            }

            StatusText = "Scenario restarted";
        }
        catch (Exception ex)
        {
            _log.RestartScenarioFailed(ex);
            ReportScenarioActionFailure("Restart", ex.Message);
        }
    }

    [RelayCommand]
    private void CancelRestartScenario() => ShowRestartScenarioConfirmation = false;

    /// <summary>
    /// Surfaces a rejected scenario action in the terminal as well as the status bar. The status bar
    /// alone reads as "nothing happened" — it is a line of small gray text at the bottom of the window
    /// that a controller watching the scope never sees.
    /// </summary>
    private void ReportScenarioActionFailure(string action, string message)
    {
        StatusText = $"{action} error: {message}";
        AddWarningEntry($"{action} scenario failed: {message}");
    }

    [RelayCommand]
    private async Task ConfirmUnloadScenarioAsync()
    {
        ShowUnloadScenarioConfirmation = false;
        try
        {
            await _connection.ConfirmUnloadScenarioAsync();
            ClearScenarioState();
            StatusText = "Scenario unloaded";
        }
        catch (Exception ex)
        {
            _log.ConfirmUnloadScenarioFailed(ex);
            ReportScenarioActionFailure("Unload", ex.Message);
        }
    }

    [RelayCommand]
    private void CancelUnloadScenario()
    {
        ShowUnloadScenarioConfirmation = false;
        PendingUnloadScenarioWarning = null;
    }

    internal void ApplyScenarioResult(LoadScenarioResultDto result)
    {
        StartLoadedRun();
        RelabelRoomTitle(result.ArtccId);
        ResetPilotVoiceWarningSession();
        ResetScopeProfile();
        SetStudentPositionType(result.StudentPositionType);
        ScopeMaps.ShowMvaHintsDefault = _preferences.GetMvaHintDefault(_studentPositionType);

        ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = result.ScenarioId,
                ScenarioName = result.Name,
                PrimaryAirportId = result.PrimaryAirportId,
                PositionDisplayConfig = result.PositionDisplayConfig,
                StudentPositionCallsign = result.StudentPositionCallsign,
                FlightStripsConfig = result.FlightStripsConfig,
                Aircraft = result.AllAircraft,
                ElapsedSeconds = 0,
                SessionStartUtc = result.SessionStartUtc,
            }
        );
        StashScenarioGeneratorsAndPositions(result.AircraftGenerators, result.VfrArrivalGenerators, result.OverflightGenerators, result.Positions);
        IsLiveSession = result.IsLiveSession;
        ApplySimState(result.IsPaused, result.SimRate, 0, false, 0);
        ApplySessionSettingsFromLoadScenarioResult(result);
        ApplyLoadResultSessionSetup(result);

        _ = SendAutoAcceptDelay();
        _ = SendCommandRunDelay();
        _ = SendAutoDeleteMode();
        _ = SendDepartureAutoDeleteDistance(_preferences.DepartureAutoDeleteDistanceNm);
        _ = SendValidateDctFixes();
        _ = SendSoloTrainingMode();
        _ = SendRpoShowPilotSpeech();
        _ = SendAutoClearedToLand();
        _ = SendAutoCrossRunwayMode();
        _ = SendAutoPullUpToParallel();
        _ = SendAutoGoArounds();
        _ = SendRunScenarioStripMoves();
        _ = SendAutoRejectTakeoffOnOccupiedRunway();
        _ = SendAutoArrivalSpacingOnOccupiedRunway();
    }

    internal void OnScenarioLoaded(ScenarioLoadedDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _log.ScenarioLoadedByAnotherClient(dto.ScenarioName, dto.ScenarioId);
            StartLoadedRun();

            RelabelRoomTitle(dto.ArtccId);
            ResetPilotVoiceWarningSession();
            ResetScopeProfile();

            SetStudentPositionType(dto.StudentPositionType);
            ScopeMaps.ShowMvaHintsDefault = _preferences.GetMvaHintDefault(_studentPositionType);

            ApplyScenarioBootstrap(
                new ScenarioBootstrap
                {
                    ScenarioId = dto.ScenarioId,
                    ScenarioName = dto.ScenarioName,
                    PrimaryAirportId = dto.PrimaryAirportId,
                    PositionDisplayConfig = dto.PositionDisplayConfig,
                    StudentPositionCallsign = dto.StudentPositionCallsign,
                    FlightStripsConfig = dto.FlightStripsConfig,
                    Aircraft = dto.AllAircraft,
                    ElapsedSeconds = 0,
                    SessionStartUtc = dto.SessionStartUtc,
                }
            );
            StashScenarioGeneratorsAndPositions(dto.AircraftGenerators, dto.VfrArrivalGenerators, dto.OverflightGenerators, dto.Positions);
            IsLiveSession = dto.IsLiveSession;
            ApplySimState(dto.IsPaused, dto.SimRate, 0, false, 0);
            ApplyActiveRunways(dto.ActiveRunways);
            ApplyToweredAirports(dto.ToweredAirports);
            // Another member's load replaces the scenario this client's popup was asking about.
            CloseSessionSetup();

            // Apply session settings from the server (set by the loading RPO).
            // Do NOT send our preferences — only the loading RPO applies theirs.
            // Other RPOs can change settings via the session settings flyout.
            ApplySessionSettingsFromScenarioLoaded(dto);

            StatusText = $"Scenario loaded: {dto.ScenarioName}";
            AddSystemEntry($"Scenario loaded: {dto.ScenarioName} ({dto.AllAircraft.Count} aircraft)");
        });
    }

    /// <summary>
    /// Shared scenario-activation router. Applies the fields common to all
    /// three paths (loader, other-clients broadcast, join-room) and fans out
    /// to the sub-VM bootstrap methods. Per-path extras — ApplySimState
    /// signature, ApplySessionSettings*, _studentPositionType, prefs push,
    /// StatusText/AddSystemEntry — stay at the call site.
    /// </summary>
    internal void ApplyScenarioBootstrap(ScenarioBootstrap bootstrap)
    {
        SaveOutgoingScopeStates();
        ActiveStudentPositionKey = RadarSettingsKey.NormalizePosition(bootstrap.StudentPositionCallsign);
        ActiveScenarioId = bootstrap.ScenarioId;
        ActiveScenarioName = bootstrap.ScenarioName;
        SessionStartUtc = bootstrap.SessionStartUtc;
        ActiveScenarioPrimaryAirportId = NormalizeFavoriteAirportId(bootstrap.PrimaryAirportId);
        if (bootstrap.ScenarioName is not null)
        {
            _preferences.SetScenarioName(bootstrap.ScenarioId, bootstrap.ScenarioName);
        }

        _commandInput.PrimaryAirportId = bootstrap.PrimaryAirportId;
        SetRadarAirportPosition(bootstrap.PrimaryAirportId);

        if (!string.IsNullOrEmpty(bootstrap.PrimaryAirportId))
        {
            SetDistanceReference(bootstrap.PrimaryAirportId);
        }

        ResetRangeBearingEntries();
        ClearAircraftList();
        ClearBookmarks();
        int delayed = 0;
        foreach (AircraftDto dto in bootstrap.Aircraft)
        {
            AircraftModel model = CreateAircraftModel(dto);
            ApplyAutoClearedToLand(model);
            Aircraft.Add(model);
            if (model.IsDelayed)
            {
                delayed++;
            }
        }
        InitialDelayedSpawnCount = delayed;
        PendingDelayedSpawnCount = delayed;

        string artccId = _preferences.ArtccId;
        // Stashed so a Ground window opened later in this scenario bootstraps from the same data.
        _lastRadarPrimaryAirportId = bootstrap.PrimaryAirportId;
        _lastScenarioId = bootstrap.ScenarioId;
        ScopeMaps.ApplyScenarioBootstrap(bootstrap, artccId);
        Ground.ApplyScenarioBootstrap(bootstrap, artccId);
        foreach (GroundViewInstance instance in ExtraGroundViews)
        {
            // The new scenario id keys this window's own per-scenario view settings; re-seeding the
            // airport re-evaluates whether it mirrors the primary, whose airport may have just changed.
            instance.Vm.SetScenarioId(bootstrap.ScenarioId);
            SeedGroundAirport(instance);
        }

        VStrips.ApplyBayConfig(bootstrap.FlightStripsConfig);
        // Populate the student VM's accessible-facility list so the View →
        // Strips → New Strips Tab… picker has entries. The ScenarioLoaded
        // broadcast path (other clients) refreshes via VStripsViewModel's
        // own subscription; the loader path goes through here instead.
        _ = VStrips.RefreshAccessibleFacilitiesAsync();
        // The student entry's secondary split pane is constructed with
        // auto-bootstrap off, so feed it the same student strips config here.
        // It keeps its own bay selection; only the facility scope follows.
        if (StripsEntries[0].SecondaryVm is { } splitVm)
        {
            splitVm.ApplyBayConfig(bootstrap.FlightStripsConfig);
            _ = splitVm.RefreshAccessibleFacilitiesAsync();
        }

        // Same bootstrap for vTDLS: populate accessible facilities, then
        // auto-switch to the scenario's primary airport (e.g. OAK for an OAK
        // scenario) so the student tab renders the appropriate DCL/PDC lists
        // without the user picking from the menu. Falls back to the first
        // accessible facility if the primary airport isn't a TDLS facility.
        // No-op silently if the position has no TDLS-configured facility.
        _ = BootstrapStudentTdlsAsync(bootstrap.PrimaryAirportId);

        // Seed the active-position indicator with the student position (server default) before any AS.
        SetActivePositionFromServer(bootstrap.PositionDisplayConfig);

        // Each Scope saved the outgoing view first thing; now each restores the incoming one by the student position's
        // callsign, else the scenario id when it is file-safe, or shows its defaults with neither.
        RestoreScopesForSettingsKey(ActiveRadarSettingsKey);

        // Scenario auto-connect ATC positions appear in the controller list.
        _ = RefreshOnlineControllersAsync();

        RefreshWeatherForPositionFilter();

        StartRichPresence(bootstrap.ElapsedSeconds);
    }

    /// <summary>
    /// Stamps when the newly active scenario started — back-dated by however long it has already been
    /// running, so a joiner's Discord timer matches the room's — and publishes it. Shared by both
    /// scenario-identity writers: the bootstrap router and the recording load.
    /// </summary>
    private void StartRichPresence(double elapsedSeconds)
    {
        _richPresenceStartUnixSeconds = DateTimeOffset.UtcNow.AddSeconds(-elapsedSeconds).ToUnixTimeSeconds();
        RefreshRichPresence();
    }

    /// <summary>
    /// Publishes the active scenario as the user's Discord status, or withdraws whatever is showing
    /// when the setting is off or no scenario is loaded. Called on every scenario activation and
    /// again when the Settings window saves, so the toggle takes effect immediately.
    /// </summary>
    public void RefreshRichPresence()
    {
        if (RichPresence is not { } presence)
        {
            return;
        }

        if (!_preferences.DiscordRichPresenceEnabled || (ActiveScenarioId is null))
        {
            presence.Clear();
            return;
        }

        var activity = new DiscordActivity(
            ActiveScenarioName ?? ActiveScenarioId,
            RichPresenceStateLine(_preferences.ArtccId, ActiveScenarioPrimaryAirportId),
            _richPresenceStartUnixSeconds
        );
        presence.Publish(activity);
    }

    /// <summary>
    /// The second Discord line: the ARTCC and the airport, whichever of the two is known, or null
    /// when neither is — Discord omits the line rather than showing an empty one.
    /// </summary>
    private static string? RichPresenceStateLine(string artccId, string? airportId)
    {
        List<string> parts = [];
        if (!string.IsNullOrWhiteSpace(artccId))
        {
            parts.Add(artccId);
        }

        if (!string.IsNullOrWhiteSpace(airportId))
        {
            parts.Add(airportId);
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private async Task BootstrapStudentTdlsAsync(string? primaryAirportId)
    {
        // Use the returned list directly — AccessibleFacilities is updated via
        // Dispatcher.InvokeAsync inside RefreshAccessibleFacilitiesAsync, but
        // we don't want to race even that bookkeeping.
        List<AccessibleFacilityDto> facilities = await VTdls.RefreshAccessibleFacilitiesAsync();
        string? preferred = ResolvePreferredTdlsFacility(facilities, primaryAirportId);
        if (preferred is not null)
        {
            await VTdls.SwitchFacilityAsync(preferred);
        }
    }

    /// <summary>
    /// Picks the best vTDLS facility to default to for the scenario. Prefers the
    /// facility whose id matches the scenario's primary airport (vNAS convention:
    /// OAK facility serves KOAK; SFO facility serves KSFO; etc.). Falls back to
    /// the first accessible leaf facility — never a consolidated parent, whose
    /// merged page is an explicit choice rather than a sensible default — then to
    /// the first entry of any kind, then null when none are available.
    /// </summary>
    private static string? ResolvePreferredTdlsFacility(List<Services.AccessibleFacilityDto> facilities, string? primaryAirportId)
    {
        if (facilities.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(primaryAirportId))
        {
            string bare = primaryAirportId.StartsWith('K') && primaryAirportId.Length == 4 ? primaryAirportId[1..] : primaryAirportId;
            AccessibleFacilityDto? match =
                facilities.FirstOrDefault(f => string.Equals(f.FacilityId, bare, StringComparison.OrdinalIgnoreCase))
                ?? facilities.FirstOrDefault(f => string.Equals(f.FacilityId, primaryAirportId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match.FacilityId;
            }
        }

        AccessibleFacilityDto? leaf = facilities.FirstOrDefault(f => !f.IsConsolidated);
        return (leaf ?? facilities[0]).FacilityId;
    }

    internal void OnScenarioUnloaded(ScenarioUnloadedDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _log.ScenarioUnloadedByAnotherClient();
            ClearScenarioState();
            RelabelRoomTitle(dto.ArtccId);
            StatusText = "Scenario unloaded";
            AddSystemEntry("Scenario unloaded by another user");
        });
    }

    internal void ClearScenarioState()
    {
        // Every way out of a scenario reaches here (unload, leave room, disconnect, kick, failed rejoin): a value typed
        // into the flyout but not sent yet belonged to that scenario and must not reach the next one.
        _sessionSettingCommitter.DiscardAll("the scenario was cleared");
        ActiveStudentPositionKey = null;
        ActiveScenarioId = null;
        ActiveScenarioName = null;
        ActiveScenarioPrimaryAirportId = null;
        SessionStartUtc = null;
        IsLiveSession = false;
        ClearActiveRunways();
        // Nothing is running, so nothing is shown. Every way out of a scenario reaches here: unload,
        // leaving the room, disconnecting, being kicked, and a rejoin that failed.
        RichPresence?.Clear();
        _richPresenceStartUnixSeconds = 0;
        SetStudentPositionType(null);
        _isAutoClearedToLand = false;
        _commandInput.PrimaryAirportId = null;
        foreach (GroundViewModel ground in AllGroundViews)
        {
            ground.ClearShownTaxiRoutes();
            ground.DataBlockState.Clear();
        }

        // Nothing a window opened after the unload should inherit from the scenario that just went away.
        _lastScenarioId = null;
        _lastRadarPrimaryAirportId = null;
        // A late nav-data load must not recentre the scope on the airport of the scenario just unloaded.
        _radarAirportId = null;
        foreach (ScopeViewModel scope in AllScopeViews)
        {
            scope.ClearTrackState();
        }

        ResetRangeBearingEntries();
        ClearAircraftList();
        // The server drops its ATPA/conflict caches on unload without broadcasting an empty set, so the
        // client's mirrors have to be dropped here too: an aircraft added incrementally in the next
        // scenario is seeded from them (SeedAtpaResult / SeedConflictPeer) and would otherwise inherit a
        // pairing from the scenario that just went away.
        _atpaResults = [];
        ReplaceConflictAlerts([]);
        // The server sends an empty CRR list on unload; a client leaving the room hears nothing, so it drops its own.
        ApplyCrrGroups([]);
        // The server sends an empty coordination set on unload; a client leaving the room hears nothing, so it drops its own.
        ApplyCoordinationLists([]);
        ClearBookmarks();
        InitialDelayedSpawnCount = 0;
        PendingDelayedSpawnCount = 0;
        // Every Ground View clears itself: a mirroring extra follows the cleared layout through
        // PropertyChanged, but its scenario id, ground aircraft and shown routes are its own.
        foreach (GroundViewModel ground in AllGroundViews)
        {
            ground.ClearLayout();
        }

        // Each Scope saves the scenario's view before the maps go, then detaches from its key, so the cleared view saves
        // under no key.
        foreach (ScopeViewModel scope in AllScopeViews)
        {
            scope.EndScenario();
        }

        ScopeMaps.Clear();

        // Clearing the maps drops each position's airport filter, so the weather readout has to be re-derived
        // from it: without this the last position's "No METAR for …" note outlives the filter that justified it.
        RefreshScopeWeather();

        // Strips and PDCs are pushed state that nothing retracts once the session they belong to is gone, so
        // every open view drops its content here — the docked tabs, the split panes and the popped-out windows
        // alike, which hold the same VM instances (MainWindow.axaml.cs pops a window over the entry's Vm rather
        // than a copy). The bay layout and facility scope stay: an unload is not a room exit, and a
        // linked-facility tab is never re-bootstrapped by the next scenario load (see MainViewModel.Strips.cs,
        // which builds it with autoBootstrapFromScenarioLoaded: false), so dropping its facility would leave it
        // blank for the rest of the session. ClearRoomState drops the scope on top of this.
        foreach (VStripsDockEntryViewModel entry in StripsEntries)
        {
            entry.Vm.Clear();
            entry.SecondaryVm?.Clear();
        }
        foreach (VTdlsDockEntryViewModel entry in TdlsEntries)
        {
            entry.Vm.Clear();
        }
        ApplySessionSettings(
            new SessionSettingsDto(
                null,
                null,
                null,
                -1,
                false,
                AutoCrossRunwayMode.Off,
                true,
                AutoGoAroundReasonsExtensions.All,
                true,
                true,
                true,
                true,
                false,
                100,
                100,
                0,
                false,
                false,
                false
            )
        );

        // Active position no longer applies without a scenario; hide the indicator.
        SetActivePositionFromServer(null);

        // Scenario positions are gone; refresh to leave only live CRC controllers (if any).
        _ = RefreshOnlineControllersAsync();

        // No scenario airports → clear the default METARs and weather overlays.
        ApplyDefaultWeatherIfNoWeather();
    }

    /// <summary>
    /// A scenario load's payload: the scenario JSON and the scenario sidecar file text it carries (Test in Room), which the
    /// server uses in place of its bundled sidecar; null for every other load. A Load Scenario window load also carries its
    /// layout override files, uploaded just before the send, whose ids the send then names.
    /// </summary>
    /// <param name="Json">The scenario JSON.</param>
    /// <param name="CarriedSidecarJson">The carried sidecar text, or null.</param>
    internal sealed record ScenarioPayload(string Json, string? CarriedSidecarJson)
    {
        /// <summary>The layout override files the load applies; empty for none.</summary>
        public IReadOnlyList<LayoutOverrideFile> LayoutOverrides { get; init; } = [];

        /// <summary>The ids the server gave the uploaded overrides, which the send names; empty until they are uploaded.</summary>
        public IReadOnlyList<string> LayoutOverrideIds { get; init; } = [];
    }
}

public record DifficultyOption(string Level, int AircraftCount)
{
    public string Display => $"{Level} — {AircraftCount} aircraft";
}

public sealed record ScenarioSetupPlan(
    IReadOnlyList<DifficultyOption> DifficultyOptions,
    int SelectedDifficultyIndex,
    bool ShowPacingControls,
    bool ShowParkingInitialCallupRate,
    bool ShowArrivalGeneratorRate,
    bool ShowGoAroundProbability,
    int ParkingInitialCallupRatePercent,
    int ArrivalGeneratorRatePercent,
    int GoAroundProbabilityPercent
)
{
    public bool RequiresSetup => DifficultyOptions.Count > 0 || ShowPacingControls;

    public static ScenarioSetupPlan Create(
        string scenarioJson,
        bool soloTrainingMode,
        int parkingInitialCallupRatePercent,
        int arrivalGeneratorRatePercent,
        int goAroundProbabilityPercent
    )
    {
        List<string> difficulties = ScenarioDifficultyHelper.GetAvailableDifficulties(scenarioJson);
        var options = new List<DifficultyOption>();
        if (difficulties.Count >= 2)
        {
            Dictionary<string, int> counts = ScenarioDifficultyHelper.GetCountsPerCeiling(scenarioJson, difficulties);
            foreach (string level in difficulties)
            {
                options.Add(new DifficultyOption(level, counts[level]));
            }
        }

        bool showParkingInitialCallupRate = soloTrainingMode && ScenarioDifficultyHelper.HasParkingSpawns(scenarioJson);
        bool showArrivalGeneratorRate = soloTrainingMode && ScenarioDifficultyHelper.HasArrivalGenerators(scenarioJson);
        // Surface the go-around slider only when the setup dialog is already popping for
        // another solo reason. Avoids forcing a popup on every solo-mode load — operators
        // who only want to tweak this can do so via the mid-session settings flyout, which
        // also persists per-scenario.
        bool showGoAroundProbability = soloTrainingMode && (showParkingInitialCallupRate || showArrivalGeneratorRate);

        return new ScenarioSetupPlan(
            options,
            options.Count > 0 ? options.Count - 1 : -1,
            showParkingInitialCallupRate || showArrivalGeneratorRate,
            showParkingInitialCallupRate,
            showArrivalGeneratorRate,
            showGoAroundProbability,
            Math.Clamp(parkingInitialCallupRatePercent, 0, 200),
            Math.Clamp(arrivalGeneratorRatePercent, 0, 100),
            Math.Clamp(goAroundProbabilityPercent, 0, 100)
        );
    }
}

internal static partial class MainViewModelScenarioLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Export room as scenario failed")]
    internal static partial void ExportRoomAsScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Writing exported scenario to {Path} failed")]
    internal static partial void WritingExportedScenarioToFailed(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auto-load scenario error")]
    internal static partial void AutoLoadScenarioError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Auto-selecting difficulty: {Level}")]
    internal static partial void AutoSelectingDifficulty(this ILogger logger, string level);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading scenario from API: {Name}")]
    internal static partial void LoadingScenarioFromAPI(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading scenario from {Path}")]
    internal static partial void LoadingScenarioFrom(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Scenario load error")]
    internal static partial void ScenarioLoadError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario load denied: {Reason}")]
    internal static partial void ScenarioLoadDenied(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario fetch by id returned no JSON")]
    internal static partial void ScenarioFetchByIdReturnedNo(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Load scenario by id error")]
    internal static partial void LoadScenarioByIdError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario load failed: {Reason}")]
    internal static partial void ScenarioLoadFailed(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Test in Room load of '{Name}': not added to Recent Scenarios")]
    internal static partial void TestInRoomLoadOfNot(this ILogger logger, string name);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Scenario loaded: '{Name}' ({Id}), {Count} aircraft, {Delayed} delayed, {All} total, {Warnings} warnings"
    )]
    internal static partial void ScenarioLoadedAircraftDelayedTotalWarnings(
        this ILogger logger,
        string name,
        string id,
        int count,
        int delayed,
        int all,
        int warnings
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "UnloadScenario failed")]
    internal static partial void UnloadScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "RestartScenario failed")]
    internal static partial void RestartScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "ConfirmUnloadScenario failed")]
    internal static partial void ConfirmUnloadScenarioFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario loaded by another client: '{Name}' ({Id})")]
    internal static partial void ScenarioLoadedByAnotherClient(this ILogger logger, string name, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario unloaded by another client")]
    internal static partial void ScenarioUnloadedByAnotherClient(this ILogger logger);
}
