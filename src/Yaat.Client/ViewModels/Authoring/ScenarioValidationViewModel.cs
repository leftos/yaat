using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>A live-validation finding as the field beside which it shows: its worst severity and its messages.</summary>
/// <param name="Severity">The worst severity of the field's findings.</param>
/// <param name="Text">The findings' messages, joined.</param>
public sealed record ScenarioFieldIssue(ScenarioEditIssueSeverity Severity, string Text)
{
    /// <summary>Gets a value indicating whether the finding is a warning, a note or a check not run, shown in amber rather than red.</summary>
    public bool IsAdvisory => Severity != ScenarioEditIssueSeverity.Error;

    /// <summary>Gets a value indicating whether the finding is a note (Info), shown in its own grey-blue rather than amber.</summary>
    public bool IsInfo => Severity == ScenarioEditIssueSeverity.Info;

    /// <summary>Gets a value indicating whether the finding is a warning, the severity whose glyph is the amber triangle.</summary>
    public bool IsWarning => Severity == ScenarioEditIssueSeverity.Warning;

    /// <summary>The field issue of some findings: the worst severity and every message; null for none.</summary>
    /// <param name="issues">The findings of one field.</param>
    /// <returns>The field issue, or null.</returns>
    public static ScenarioFieldIssue? Of(IEnumerable<ScenarioEditIssue> issues)
    {
        ScenarioEditIssue[] all = [.. issues];
        return (all.Length == 0) ? null : new ScenarioFieldIssue(all.Min(i => i.Severity), string.Join("\n", all.Select(i => i.Message)));
    }
}

/// <summary>One row of the status bar's Checks list: a finding, where its field is, and the field to go to.</summary>
/// <param name="Severity">The finding's severity: Error, Warning or Info.</param>
/// <param name="Message">The finding's message.</param>
/// <param name="FieldPath">Where its field is, as the list shows it ("Settings › Minimum rating").</param>
/// <param name="Field">The field key, one of <see cref="ScenarioEditFields"/>.</param>
/// <param name="AircraftId">The aircraft's document id for an aircraft finding; null for a scenario-level one.</param>
public sealed record ScenarioFindingRow(ScenarioEditIssueSeverity Severity, string Message, string FieldPath, string Field, string? AircraftId)
{
    /// <summary>Gets the severity chip's text.</summary>
    public string SeverityText => Severity.ToString();

    /// <summary>Gets a value indicating whether the finding is an error.</summary>
    public bool IsError => Severity == ScenarioEditIssueSeverity.Error;

    /// <summary>Gets a value indicating whether the finding is a warning.</summary>
    public bool IsWarning => Severity == ScenarioEditIssueSeverity.Warning;

    /// <summary>Gets a value indicating whether the finding is a note.</summary>
    public bool IsInfo => Severity == ScenarioEditIssueSeverity.Info;

    /// <summary>The list row of a finding.</summary>
    /// <param name="issue">The finding.</param>
    /// <returns>The row.</returns>
    public static ScenarioFindingRow Of(ScenarioEditIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return new ScenarioFindingRow(issue.Severity, issue.Message, PathOf(issue), issue.Field, issue.AircraftId);
    }

    /// <summary>
    /// The list of some findings: every one but those not checked, Error first, then Warning, then Info, each in the checks'
    /// order.
    /// </summary>
    /// <param name="issues">The findings of a run.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<ScenarioFindingRow> ListOf(IEnumerable<ScenarioEditIssue> issues) =>
        [.. issues.Where(i => i.Severity != ScenarioEditIssueSeverity.NotChecked).OrderBy(i => i.Severity).Select(Of)];

    private static string PathOf(ScenarioEditIssue issue)
    {
        if (issue.AircraftId is not null)
        {
            return $"Aircraft › {issue.Callsign ?? issue.AircraftId}";
        }

        if (ScenarioEditFields.ListItemOf(issue.Field) is { } item)
        {
            return ListItemPath(item.List, item.Index);
        }

        return issue.Field switch
        {
            ScenarioEditFields.Name => "Settings › Name",
            ScenarioEditFields.MinimumRating => "Settings › Minimum rating",
            ScenarioEditFields.PrimaryAirport => "Settings › Primary airport",
            ScenarioEditFields.StudentPosition => "Settings › Student position",
            ScenarioEditFields.StudentLowestPosition => $"Settings › {ScenarioGeneralViewModel.LowestPositionLabel}",
            ScenarioEditFields.Triggers => "Initialization triggers",
            ScenarioEditFields.Aircraft => "Aircraft tab",
            _ => "Scenario",
        };
    }

    private static string ListItemPath(string list, int index) =>
        list switch
        {
            ScenarioEditFields.AtcList => $"ATC positions › row {index + 1}",
            ScenarioEditFields.VfrArrivalGeneratorList => $"Generators › VFR arrival {index + 1}",
            _ => $"Generators › Overflight {index + 1}",
        };
}

/// <summary>Where the live checks get airport maps from.</summary>
/// <param name="FetchLayout">Fetches an airport's ground layout, which TAXI presets route on; null when it has none.</param>
/// <param name="FetchGeoJson">
/// Fetches an airport's vNAS ground map for the ground-map checks; a null result means the map was not fetched, and the
/// airport is left out of those checks.
/// </param>
public sealed record ScenarioMapSources(
    Func<string, CancellationToken, Task<AirportGroundLayout?>> FetchLayout,
    Func<string, CancellationToken, Task<HttpCacheResult?>> FetchGeoJson
)
{
    /// <summary>
    /// Gets the app's sources: <see cref="ScenarioValidationViewModel.AppLayouts"/> and
    /// <see cref="ScenarioValidationViewModel.AppGeoJson"/>.
    /// </summary>
    public static ScenarioMapSources App { get; } = new(ScenarioValidationViewModel.AppLayouts, ScenarioValidationViewModel.AppGeoJson);
}

/// <summary>
/// The Scenario Editor's live validation of the open working copy: <see cref="ScenarioEditChecks"/> run off the UI thread on a
/// snapshot of the document after each edit, undo, redo or reload and when the position catalog arrives, the result marshalled
/// back through the post seam. Only the latest run's result is applied, and none once the session is closed (disposed). TAXI
/// presets are routed on the layouts the given source fetches, each airport fetched once per session.
/// </summary>
/// <param name="session">The open working copy's session.</param>
/// <param name="post">Runs an action on the UI thread.</param>
/// <param name="isNavDataLoaded">Whether navdata is loaded; the checks do not run without it.</param>
/// <param name="maps">Where the checks get an airport's ground layout and its vNAS ground map from.</param>
/// <param name="navDataReady">
/// The startup navdata load; a run that finds navdata not loaded while it is still going runs the checks again once it ends.
/// </param>
/// <remarks>Nothing runs until <see cref="Recompute"/>.</remarks>
public sealed partial class ScenarioValidationViewModel(
    ScenarioEditSession session,
    Action<Action> post,
    Func<bool> isNavDataLoaded,
    ScenarioMapSources maps,
    Task navDataReady
) : ObservableObject, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioValidationViewModel>();

    // One downloader for the app's lifetime: every editor session shares its cache.
    private static readonly Lazy<AirportLayoutDownloader> SharedDownloader = new(() => new AirportLayoutDownloader());

    private readonly ScenarioEditSession _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly Action<Action> _post = post ?? throw new ArgumentNullException(nameof(post));
    private readonly Func<bool> _isNavDataLoaded = isNavDataLoaded ?? throw new ArgumentNullException(nameof(isNavDataLoaded));
    private readonly Func<string, CancellationToken, Task<AirportGroundLayout?>> _fetchLayout = (
        maps ?? throw new ArgumentNullException(nameof(maps))
    ).FetchLayout;
    private readonly Func<string, CancellationToken, Task<HttpCacheResult?>> _fetchGeoJson = maps.FetchGeoJson;
    private readonly Task _navDataReady = navDataReady ?? throw new ArgumentNullException(nameof(navDataReady));

    // Per-session caches, one fetch per airport even when two runs race; a failed fetch stays cached for the session.
    private readonly ConcurrentDictionary<string, Lazy<Task<AirportGroundLayout?>>> _layouts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<GroundMapCheckResult?>>> _groundMaps = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private IReadOnlySet<string>? _positionIds;
    private ArtccConfigRoot? _artccConfig;
    private int _generation;
    private bool _disposed;
    private bool _navDataRecheckArranged;

    [ObservableProperty]
    private IReadOnlyList<ScenarioEditIssue> _issues = [];

    [ObservableProperty]
    private string? _scenarioIssue;

    /// <summary>The Checks list: every finding of the latest run but those not checked, Error first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorCount), nameof(WarningCount), nameof(InfoCount))]
    private IReadOnlyList<ScenarioFindingRow> _findings = [];

    /// <summary>Gets the latest run's errors.</summary>
    public int ErrorCount => Findings.Count(f => f.IsError);

    /// <summary>Gets the latest run's warnings.</summary>
    public int WarningCount => Findings.Count(f => f.IsWarning);

    /// <summary>Gets the latest run's notes.</summary>
    public int InfoCount => Findings.Count(f => f.IsInfo);

    /// <summary>Gets the app's layout source: the shared <see cref="AirportLayoutDownloader"/>'s cache, else data-api.</summary>
    public static Func<string, CancellationToken, Task<AirportGroundLayout?>> AppLayouts { get; } =
        (airportId, ct) => SharedDownloader.Value.GetLayoutAsync(airportId, ct);

    /// <summary>Gets the app's vNAS ground-map source: the shared <see cref="AirportLayoutDownloader"/>'s cache, else vNAS.</summary>
    public static Func<string, CancellationToken, Task<HttpCacheResult?>> AppGeoJson { get; } =
        async (airportId, ct) => await SharedDownloader.Value.FetchGeoJsonAsync(airportId, ct).ConfigureAwait(false);

    /// <summary>Gets the latest run, finished once its result is applied or dropped. Tests await it.</summary>
    public Task Recomputed { get; private set; } = Task.CompletedTask;

    /// <summary>Sets the position ids the position checks read (null skips them) and runs the checks again.</summary>
    /// <param name="positionIds">The ARTCC's and its neighbours' position ids; null when a config could not be read.</param>
    public void SetPositionIds(IReadOnlySet<string>? positionIds)
    {
        _positionIds = positionIds;
        Recompute();
    }

    /// <summary>Sets the ARTCC configuration the strip checks read (null reports them not checked) and runs the checks again.</summary>
    /// <param name="config">The scenario ARTCC's configuration as the General tab loaded it; null when it could not be read.</param>
    public void SetArtccConfig(ArtccConfigRoot? config)
    {
        _artccConfig = config;
        Recompute();
    }

    /// <summary>Runs the checks on the document as it is now, off the UI thread; a run already going is overtaken.</summary>
    public void Recompute()
    {
        if (_disposed)
        {
            return;
        }

        if ((!_navDataRecheckArranged) && (!_navDataReady.IsCompleted) && (!_isNavDataLoaded()))
        {
            _navDataRecheckArranged = true;
            _ = RecheckWhenNavDataReadyAsync();
        }

        int generation = ++_generation;
        string json = _session.Document.Write();
        Recomputed = RunAsync(json, _positionIds, _artccConfig, _session.SidecarOnly, generation);
    }

    /// <summary>Drops every result still to come; the session is closed.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }

    // Runs the checks again on the UI thread once the startup navdata load ends, unless the session is closed by then; a
    // failed load runs nothing, so the navdata status stays.
    private async Task RecheckWhenNavDataReadyAsync()
    {
        try
        {
            await _navDataReady.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.ScenarioEditorTheNavdataLoadFailed(ex, _session.ScenarioId);

            return;
        }

        if (!_disposed)
        {
            _post(Recompute);
        }
    }

    private async Task RunAsync(
        string json,
        IReadOnlySet<string>? positionIds,
        ArtccConfigRoot? artccConfig,
        ScenarioSidecarOnly sidecarOnly,
        int generation
    )
    {
        IReadOnlyList<ScenarioEditIssue> issues;
        string? runIssue;
        CancellationToken ct = _cts.Token;
        try
        {
            issues = await Task.Run(() => CheckAsync(json, positionIds, artccConfig, sidecarOnly, ct), ct).ConfigureAwait(false);
            bool notLoaded = issues.Any(i => (i.Field == ScenarioEditFields.Scenario) && (i.Message == ScenarioEditChecks.NavdataNotLoadedText));
            runIssue = notLoaded ? ScenarioEditChecks.NavdataNotLoadedText : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.ScenarioEditorTheLiveChecksOf(ex, _session.ScenarioId);

            issues =
            [
                new ScenarioEditIssue(
                    ScenarioEditIssueSeverity.Warning,
                    null,
                    null,
                    ScenarioEditFields.Scenario,
                    null,
                    $"The checks stopped with an error, so this scenario is not checked: {ex.Message}"
                ),
            ];
            runIssue = issues[0].Message;
        }

        // A session closed while the checks ran posts nothing; one closed after this check is dropped by Apply.
        if (ct.IsCancellationRequested)
        {
            return;
        }

        await PostAsync(() => Apply(issues, runIssue, generation)).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ScenarioEditIssue>> CheckAsync(
        string json,
        IReadOnlySet<string>? positionIds,
        ArtccConfigRoot? artccConfig,
        ScenarioSidecarOnly sidecarOnly,
        CancellationToken ct
    )
    {
        Scenario scenario = ScenarioDocument.Read(json).Scenario;
        IAirportGroundData? layouts = null;
        IReadOnlyDictionary<string, GroundMapCheckResult>? groundMaps = null;
        if (_isNavDataLoaded())
        {
            IReadOnlyList<string> mapRequired = ScenarioResourceManifest.FromJson(json).MapRequiredAirportIds;
            Task<IAirportGroundData> fetchingLayouts = FetchLayoutsAsync(scenario, mapRequired, ct);
            Task<IReadOnlyDictionary<string, GroundMapCheckResult>?> fetchingMaps = FetchGroundMapsAsync(mapRequired, ct);
            await Task.WhenAll(fetchingLayouts, fetchingMaps).ConfigureAwait(false);
            layouts = await fetchingLayouts.ConfigureAwait(false);
            groundMaps = await fetchingMaps.ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        var inputs = new ScenarioEditInputs(_isNavDataLoaded, positionIds, layouts, artccConfig, groundMaps, sidecarOnly);
        return ScenarioEditChecks.Run(scenario, inputs);
    }

    // The layouts of every airport an aircraft with a TAXI preset may start at and of every map-required airport, each
    // fetched once per session, concurrently.
    private async Task<IAirportGroundData> FetchLayoutsAsync(Scenario scenario, IReadOnlyList<string> mapRequired, CancellationToken ct)
    {
        string[] airports =
        [
            .. scenario
                .Aircraft.Where(a => a.PresetCommands.Any(p => p.Command.Contains("TAXI", StringComparison.OrdinalIgnoreCase)))
                .SelectMany(a => new[] { a.AirportId, scenario.PrimaryAirportId, a.FlightPlan?.Departure, a.FlightPlan?.Destination })
                .OfType<string>()
                .Concat(mapRequired)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(KeyOf)
                .Distinct(StringComparer.Ordinal),
        ];
        AirportGroundLayout?[] layouts = await Task.WhenAll(airports.Select(a => _layouts.GetOrAdd(a, id => Once(() => FetchOneAsync(id, ct))).Value))
            .ConfigureAwait(false);
        var fetched = new Dictionary<string, AirportGroundLayout?>(StringComparer.Ordinal);
        for (int i = 0; i < airports.Length; i++)
        {
            fetched[airports[i]] = layouts[i];
        }

        return new FetchedLayouts(fetched);
    }

    // The vNAS ground-map check of every map-required airport, each fetched once per session, concurrently; null when no
    // airport's map was fetched.
    private async Task<IReadOnlyDictionary<string, GroundMapCheckResult>?> FetchGroundMapsAsync(
        IReadOnlyList<string> mapRequired,
        CancellationToken ct
    )
    {
        string[] airports = [.. mapRequired.Where(id => !string.IsNullOrWhiteSpace(id)).Select(KeyOf).Distinct(StringComparer.Ordinal)];
        GroundMapCheckResult?[] results = await Task.WhenAll(
                airports.Select(a => _groundMaps.GetOrAdd(a, id => Once(() => CheckGroundMapAsync(id, ct))).Value)
            )
            .ConfigureAwait(false);
        var maps = new Dictionary<string, GroundMapCheckResult>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < airports.Length; i++)
        {
            if (results[i] is { } result)
            {
                maps[airports[i]] = result;
            }
        }

        return (maps.Count == 0) ? null : maps;
    }

    private async Task<GroundMapCheckResult?> CheckGroundMapAsync(string airportId, CancellationToken ct)
    {
        try
        {
            HttpCacheResult? fetched = await _fetchGeoJson(airportId, ct).ConfigureAwait(false);
            return (fetched is { } result) ? GroundMapCheck.Check(airportId, result) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.ScenarioEditorFetchingTheGroundMap(ex, airportId);

            return new GroundMapCheckResult(airportId, GroundMapOutcome.FetchFailed, Error: null, Issues: [], Exception: null);
        }
    }

    private async Task<AirportGroundLayout?> FetchOneAsync(string airportId, CancellationToken ct)
    {
        try
        {
            return await _fetchLayout(airportId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.ScenarioEditorFetchingTheLayoutOf(ex, airportId);

            return null;
        }
    }

    private static string KeyOf(string airportId) => AirportLayoutDownloader.ToFaaCode(airportId.Trim()).ToUpperInvariant();

    // A fetch started by the first caller only; every other caller awaits that one.
    private static Lazy<Task<T>> Once<T>(Func<Task<T>> fetch) => new(fetch, LazyThreadSafetyMode.ExecutionAndPublication);

    // Applies a run: its findings, and its run-level status (navdata not loaded, the checks failed) as the status-bar text.
    private void Apply(IReadOnlyList<ScenarioEditIssue> issues, string? runIssue, int generation)
    {
        if (_disposed || (generation != _generation))
        {
            return;
        }

        ScenarioIssue = runIssue;
        Findings = ScenarioFindingRow.ListOf(issues);
        Issues = issues;
    }

    // Runs the action through the post seam and finishes when it has run.
    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    // The layouts one run fetched, by FAA code.
    private sealed class FetchedLayouts(Dictionary<string, AirportGroundLayout?> layouts) : IAirportGroundData
    {
        public AirportGroundLayout? GetLayout(string airportId) => layouts.GetValueOrDefault(KeyOf(airportId));

        public string? GetSourceGeoJson(string airportId) => null;
    }
}

internal static partial class ScenarioValidationViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: the navdata load failed; {ScenarioId} is not checked again")]
    internal static partial void ScenarioEditorTheNavdataLoadFailed(this ILogger logger, Exception ex, string scenarioId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: the live checks of {ScenarioId} failed")]
    internal static partial void ScenarioEditorTheLiveChecksOf(this ILogger logger, Exception ex, string scenarioId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Scenario editor: fetching the ground map of {AirportId} failed; its ground-map checks are not run"
    )]
    internal static partial void ScenarioEditorFetchingTheGroundMap(this ILogger logger, Exception ex, string airportId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Scenario editor: fetching the layout of {AirportId} failed; its TAXI presets are not checked"
    )]
    internal static partial void ScenarioEditorFetchingTheLayoutOf(this ILogger logger, Exception ex, string airportId);
}
