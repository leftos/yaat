using Microsoft.Extensions.Logging;
using Yaat.Client.Services.Registry;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The editor's satellites: the spawn planner over the open copy, refreshed after each edit made in the editor, its
/// applied plans written as one undo step the Aircraft tab shows, and closed with the copy; and what the route composer
/// opens over, the open copy's ARTCC and its video maps; and Apply Route for the selected aircraft, with the Find Route it
/// runs in its own window; the Scenario Metrics and the N-number finder over the open copy, each refreshed after each edit and
/// closed with the copy; and Export RPO sheet over the shown ARTCC's working copies, which reads saved files, so it is
/// neither refreshed by edits nor closed with the copy; and Search and replace and Procedure fixup over the shown ARTCC's
/// working copies, which read the open copy's unsaved document and apply its changes here as one undo step.
/// </summary>
public sealed partial class ScenarioEditorViewModel
{
    private SpawnPlannerViewModel? _spawnPlanner;

    private ScenarioMetricsViewModel? _metrics;

    private NNumberFinderViewModel? _nNumberFinder;

    private FlightStripEditorViewModel? _flightStripEditor;

    /// <summary>Raised when the open copy closes or changes, so the window closes the satellite windows over it.</summary>
    public event EventHandler? SatellitesClosing;

    /// <summary>
    /// Creates a spawn planner over the open copy and keeps it as the current planner, which each edit in the editor
    /// refreshes; a plan it applies is one undo step, and the Aircraft tab reloads to show it.
    /// </summary>
    /// <returns>The planner; null when no copy is open.</returns>
    public SpawnPlannerViewModel? CreateSpawnPlanner()
    {
        if (Session is not { } session)
        {
            return null;
        }

        var planner = new SpawnPlannerViewModel(session, (description, change) => ApplyToSession(session, description, change));
        _spawnPlanner = planner;
        return planner;
    }

    /// <summary>Stops refreshing a planner whose window closed; a planner that is no longer the current one is ignored.</summary>
    /// <param name="planner">The planner whose window closed.</param>
    public void ReleaseSpawnPlanner(SpawnPlannerViewModel planner)
    {
        if (ReferenceEquals(_spawnPlanner, planner))
        {
            _spawnPlanner = null;
        }
    }

    /// <summary>Creates the Scenario Metrics view model over the open copy and keeps it as the current one, which each edit refreshes.</summary>
    /// <returns>The metrics; null when no copy is open.</returns>
    public ScenarioMetricsViewModel? CreateMetrics()
    {
        if (Session is not { } session)
        {
            return null;
        }

        var metrics = new ScenarioMetricsViewModel(session, _services.Preferences);
        _metrics = metrics;
        return metrics;
    }

    /// <summary>Stops refreshing metrics whose window closed; metrics that are no longer the current ones are ignored.</summary>
    /// <param name="metrics">The metrics whose window closed.</param>
    public void ReleaseMetrics(ScenarioMetricsViewModel metrics)
    {
        if (ReferenceEquals(_metrics, metrics))
        {
            _metrics = null;
        }
    }

    /// <summary>
    /// Creates the N-number finder over the open copy and keeps it as the current one, which each edit refreshes; its pick
    /// changes the Aircraft tab's selected aircraft, found again at the click, as one undo step the Aircraft tab shows.
    /// </summary>
    /// <param name="cache">The registry store cache the finder reads and builds.</param>
    /// <returns>The finder, which the caller disposes; null when no copy is open.</returns>
    public NNumberFinderViewModel? CreateNNumberFinder(NNumberStoreCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (Session is not { } session)
        {
            return null;
        }

        var target = new NNumberFinderTarget(
            session,
            (description, change) => ApplyToSession(session, description, change),
            () => Aircraft?.SelectedForStamp(),
            index => Aircraft?.CallsignsExcept(index) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Aircraft
        );
        var finder = new NNumberFinderViewModel(target, cache, _services.Preferences, _services.Post);
        _nNumberFinder = finder;
        return finder;
    }

    /// <summary>Stops refreshing a finder whose window closed; a finder that is no longer the current one is ignored.</summary>
    /// <param name="finder">The finder whose window closed.</param>
    public void ReleaseNNumberFinder(NNumberFinderViewModel finder)
    {
        if (ReferenceEquals(_nNumberFinder, finder))
        {
            _nNumberFinder = null;
        }
    }

    /// <summary>
    /// Creates the Flight Strip Editor over the open copy's selected aircraft and keeps it as the current one, which each
    /// edit refreshes; each of its changes is one undo step the Aircraft tab and the General tab's strip placements show.
    /// </summary>
    /// <returns>The editor, which the caller disposes; null when no copy is open.</returns>
    public FlightStripEditorViewModel? CreateFlightStripEditor()
    {
        if (Session is not { } session)
        {
            return null;
        }

        var context = new FlightStripEditorContext
        {
            Session = session,
            Apply = (description, change) => ApplyStripEdit(session, description, change),
            Selected = () => Aircraft?.SelectedForStamp(),
            SelectionSource = Aircraft,
            Config = () => General?.CheckedArtccConfig,
            NewId = () => ScenarioIdGenerator.Create(_services.Clock.GetUtcNow(), _services.Random),
            EditPreset = RevealPreset,
        };
        var editor = new FlightStripEditorViewModel(context);
        _flightStripEditor = editor;
        return editor;
    }

    /// <summary>Raised when a preset of the selected aircraft is to be shown on the Aircraft tab, with its row selected.</summary>
    public event EventHandler<ScenarioPresetRowViewModel>? PresetRevealRequested;

    // A Flight Strip Editor locked row's link: the preset's row is selected, and the window shows it on the Aircraft tab.
    private void RevealPreset(string presetId)
    {
        if (Aircraft?.SelectPreset(presetId) is { } row)
        {
            PresetRevealRequested?.Invoke(this, row);
            return;
        }

        Log.FlightStripEditorLinkTheSelected(presetId);
    }

    /// <summary>Stops refreshing a Flight Strip Editor whose window closed; one that is no longer the current one is ignored.</summary>
    /// <param name="editor">The editor whose window closed.</param>
    public void ReleaseFlightStripEditor(FlightStripEditorViewModel editor)
    {
        if (ReferenceEquals(_flightStripEditor, editor))
        {
            _flightStripEditor = null;
        }
    }

    /// <summary>
    /// Creates Export RPO sheet over the shown ARTCC's working copies; a ticked copy open with unsaved edits is asked about
    /// as before a JSON export (<see cref="PrepareForExportAsync"/>).
    /// </summary>
    /// <param name="pickPath">Asks where to write the workbook, offered the suggested file name; null when cancelled.</param>
    /// <returns>The chooser; null when no ARTCC is shown.</returns>
    public RpoSheetViewModel? CreateRpoSheet(Func<string, Task<string?>> pickPath)
    {
        ArgumentNullException.ThrowIfNull(pickPath);
        if (_browser.SelectedArtcc is not { } artccId)
        {
            return null;
        }

        return new RpoSheetViewModel(_services.Store, artccId, PrepareForExportAsync, pickPath, BeginQuestionFlow);
    }

    /// <summary>
    /// Creates what the route composer opens over: the open copy's ARTCC and that ARTCC's video maps, loaded with no room.
    /// </summary>
    /// <returns>The context; null when no copy is open.</returns>
    public RouteComposerContext? CreateRouteComposerContext()
    {
        if (Session is not { } session)
        {
            return null;
        }

        string artccId = session.ArtccId;
        return new RouteComposerContext(
            artccId,
            FixResolutionContext.None,
            ct => ArtccVideoMapLoader.ListAsync(_services.Configs, artccId, ct),
            (mapId, ct) => ArtccVideoMapLoader.LoadOneAsync(_services.DownloadVideoMaps, artccId, mapId, _services.Configs, ct)
        );
    }

    /// <summary>Gets the route library the route composer saves to and Apply Route lists: the services' one.</summary>
    public RouteLibrary Routes => _services.Routes;

    /// <summary>
    /// Creates Apply Route for the Aircraft tab's selected aircraft over the services' stamp profiles and route library, the
    /// navdata as loaded, the shared random source and the system clock; its Apply is one undo step the Aircraft tab shows.
    /// </summary>
    /// <returns>The view model, which the caller disposes; null with no copy open or no aircraft selected.</returns>
    public ApplyRouteViewModel? CreateApplyRoute()
    {
        if ((Session is not { } session) || (Aircraft is not { Selected: not null } aircraft))
        {
            return null;
        }

        var services = new ApplyRouteServices(
            _services.StampProfiles,
            _services.Routes,
            () => NavigationDatabase.InstanceOrNull,
            Random.Shared,
            TimeProvider.System
        );
        return new ApplyRouteViewModel(aircraft, services, session.ArtccId);
    }

    /// <summary>
    /// Opens Find Route inside Apply Route for the selected aircraft over the services' route sources and starts its search;
    /// its Apply hands the found route to Apply Route, which writes nothing until its own Apply.
    /// </summary>
    /// <param name="applyRoute">The Apply Route the found route goes to.</param>
    /// <returns>The open Find Route, which the caller disposes; null with no copy open or no aircraft selected.</returns>
    public RouteFinderViewModel? CreateApplyRouteFinder(ApplyRouteViewModel applyRoute)
    {
        ArgumentNullException.ThrowIfNull(applyRoute);
        if ((Session is not { } session) || (Aircraft?.SelectedForStamp() is not { } target))
        {
            return null;
        }

        var finderTarget = new RouteFinderTarget(
            target.Aircraft,
            prefix => RouteFinderViewModel.FreeCallsign(session.Document.Scenario, prefix, _services.Random),
            _services.Clock.GetUtcNow().UtcDateTime
        );
        var finder = new RouteFinderViewModel(
            finderTarget,
            _services.RouteFinding.Sources(),
            _services.Post,
            choice => applyRoute.UseFoundRoute(choice.Route)
        );
        finder.StartSearch();
        return finder;
    }

    /// <summary>The undo description of a Search and replace applied to the open copy.</summary>
    public const string SearchReplaceUndoText = "Search and replace";

    /// <summary>
    /// Gets the open copy as a Search and replace source: its working-copy ref over a snapshot of the open session's current
    /// document, unsaved edits included, so a search off the UI thread never reads the live document.
    /// </summary>
    /// <returns>The source; null when no copy is open.</returns>
    public ScenarioSearchSource? OpenCopySearchSource()
    {
        if (Session is not { } session)
        {
            return null;
        }

        var copy = new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, session.ScenarioId);
        return new ScenarioSearchSource(copy, ScenarioDocument.Read(session.Document.Write()));
    }

    /// <summary>
    /// Applies a Search and replace plan's changes of the open copy to its session as one undo step
    /// (<see cref="SearchReplaceUndoText"/>), leaving it dirty and its file unwritten until Save; changes of other copies
    /// are ignored.
    /// </summary>
    /// <param name="changes">The plan's changes, of any copies.</param>
    /// <returns>The number of changes applied; zero when no copy is open.</returns>
    public int ApplyToOpenCopy(IReadOnlyList<ScenarioChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (Session is not { } session)
        {
            return 0;
        }

        var copy = new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, session.ScenarioId);
        int applied = 0;
        bool recorded = ApplyToSession(session, SearchReplaceUndoText, scenario => applied = ScenarioSearch.Apply(scenario, copy, changes));
        return recorded ? applied : 0;
    }

    /// <summary>
    /// Creates Search and replace over the shown ARTCC's working copies and server mirror; it reads the open copy's unsaved
    /// document and applies the open copy's changes here as one undo step (<see cref="ApplyToOpenCopy"/>).
    /// </summary>
    /// <returns>The view model, which the caller disposes; null when no ARTCC is shown.</returns>
    public ScenarioSearchViewModel? CreateSearchReplace() =>
        (CreateSearchReplaceContext() is { } context) ? new ScenarioSearchViewModel(context) : null;

    /// <summary>
    /// Creates what Search and replace works over for the shown ARTCC: the services' store, clock, random source and post,
    /// the open copy when it is of that ARTCC, and the navdata as loaded.
    /// </summary>
    /// <returns>The context; null when no ARTCC is shown.</returns>
    public ScenarioSearchContext? CreateSearchReplaceContext()
    {
        if (_browser.SelectedArtcc is not { } artccId)
        {
            return null;
        }

        return new ScenarioSearchContext
        {
            Store = _services.Store,
            ArtccId = artccId,
            OpenCopyId = () => OpenSessionIn(artccId)?.ScenarioId,
            OpenCopySource = () => (OpenSessionIn(artccId) is null) ? null : OpenCopySearchSource(),
            ApplyToOpenCopy = ApplyToOpenCopy,
            Navigation = () => NavigationDatabase.InstanceOrNull,
            Post = _services.Post,
            Clock = _services.Clock,
            Random = _services.Random,
            CopiesWritten = NoteCopiesWritten,
        };
    }

    /// <summary>The undo description of a Procedure fixup applied to the open copy.</summary>
    public const string ProcedureFixupUndoText = "Procedure fixup";

    /// <summary>
    /// Gets a snapshot of the open session's current scenario, unsaved edits included, so an analysis off the UI thread never
    /// reads the live document.
    /// </summary>
    /// <returns>The snapshot; null when no copy is open.</returns>
    public Scenario? OpenCopyFixupScenario() => (Session is { } session) ? ScenarioDocument.Read(session.Document.Write()).Scenario : null;

    /// <summary>
    /// Applies Procedure fixup rows of the open copy to its session as one undo step (<see cref="ProcedureFixupUndoText"/>),
    /// leaving it dirty and its file unwritten until Save.
    /// </summary>
    /// <param name="rows">The rows the author ticked, analysed over the open copy.</param>
    /// <returns>The number of fields changed; zero when no copy is open or nothing was recorded.</returns>
    public int ApplyProcedureFixupToOpenCopy(IReadOnlyCollection<ProcedureFixupRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Session is not { } session)
        {
            return 0;
        }

        int changed = 0;
        bool recorded = ApplyToSession(session, ProcedureFixupUndoText, scenario => changed = ProcedureFixup.Apply(scenario, rows).Count);
        return recorded ? changed : 0;
    }

    /// <summary>
    /// Creates Procedure fixup over the shown ARTCC's working copies; it analyses the open copy's unsaved document and
    /// applies the open copy's rows here as one undo step (<see cref="ApplyProcedureFixupToOpenCopy"/>).
    /// </summary>
    /// <returns>The view model, which the caller disposes; null when no ARTCC is shown.</returns>
    public ProcedureFixupViewModel? CreateProcedureFixup() =>
        (CreateProcedureFixupContext() is { } context) ? new ProcedureFixupViewModel(context) : null;

    /// <summary>
    /// Creates what Procedure fixup works over for the shown ARTCC: the services' store and post, the open copy when it is
    /// of that ARTCC, and the navdata as loaded.
    /// </summary>
    /// <returns>The context; null when no ARTCC is shown.</returns>
    public ProcedureFixupContext? CreateProcedureFixupContext()
    {
        if (_browser.SelectedArtcc is not { } artccId)
        {
            return null;
        }

        return new ProcedureFixupContext
        {
            Store = _services.Store,
            ArtccId = artccId,
            OpenCopyId = () => OpenSessionIn(artccId)?.ScenarioId,
            OpenCopyScenario = () => (OpenSessionIn(artccId) is null) ? null : OpenCopyFixupScenario(),
            OpenCopyText = () => OpenSessionIn(artccId)?.Document.Write(),
            ApplyToOpenCopy = rows => (OpenSessionIn(artccId) is null) ? 0 : ApplyProcedureFixupToOpenCopy(rows),
            Navigation = () => NavigationDatabase.InstanceOrNull,
            Post = _services.Post,
            CopiesWritten = NoteCopiesWritten,
        };
    }

    // A satellite wrote working copies to the store; they raise no replace, so the copy epoch moves here and an open whose
    // read began before reads again.
    private void NoteCopiesWritten() => _copyEpoch++;

    // The open session when its copy belongs to the ARTCC; null otherwise.
    private ScenarioEditSession? OpenSessionIn(string artccId) =>
        ((Session is { } session) && string.Equals(session.ArtccId, artccId, StringComparison.OrdinalIgnoreCase)) ? session : null;

    // A satellite's edit on the copy it was opened over; one on a copy no longer open writes nothing.
    // Returns whether the edit was recorded as an undo step.
    private bool ApplyToSession(ScenarioEditSession session, string description, Action<Scenario> change)
    {
        if (!ReferenceEquals(session, Session))
        {
            return false;
        }

        if (!session.Edit(description, change))
        {
            return false;
        }

        Aircraft?.Reload();
        OnEdited(this, EventArgs.Empty);
        return true;
    }

    // A Flight Strip Editor edit: the General tab's strip placement rows read the same configurations, so they reload too.
    private bool ApplyStripEdit(ScenarioEditSession session, string description, Action<Scenario> change)
    {
        if (!ApplyToSession(session, description, change))
        {
            return false;
        }

        General?.Reload();
        return true;
    }

    private void RefreshSatellites()
    {
        _spawnPlanner?.Refresh();
        _metrics?.Refresh();
        _nNumberFinder?.Refresh();
        _flightStripEditor?.Refresh();
    }

    private void CloseSatellites() => SatellitesClosing?.Invoke(this, EventArgs.Empty);
}

internal static partial class ScenarioEditorViewModelSatellitesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Flight Strip Editor link: the selected aircraft has no preset {PresetId}")]
    internal static partial void FlightStripEditorLinkTheSelected(this ILogger logger, string presetId);
}
