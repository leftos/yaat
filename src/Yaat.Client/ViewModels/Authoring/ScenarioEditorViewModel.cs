using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Scenario Editor's editing side: the one working copy open (a <see cref="ScenarioEditSession"/> over the browser's
/// store) and its General and Aircraft tabs, with Save, Undo and Redo. A copy opens on the browser's
/// <see cref="ScenarioBrowserViewModel.OpenRequested"/>; opening another while it has unsaved edits asks to save, discard
/// or cancel first, and closing the window or switching ARTCC asks through the browser, which reads the copy's unsaved
/// state from <see cref="ScenarioBrowserViewModel.UnsavedCopy"/>. Deleting the open copy closes it without asking; an
/// import that replaces it reloads it, asking first (the browser's <see cref="ScenarioBrowserViewModel.ReplaceGuard"/>)
/// when it has unsaved edits. Runs on the UI thread;
/// every await re-checks that the session it started with is still the one open, and an open abandons itself when a
/// newer open started.
/// </summary>
/// <remarks>
/// An edit made after the replace question was answered (or a copy opened after it) is never dropped: the session is
/// kept with <see cref="ReplacedByImportText"/>, and its next Save asks before writing over the import.
/// </remarks>
public sealed partial class ScenarioEditorViewModel : ObservableObject, IDisposable
{
    /// <summary>The save message when an import replaced the open copy's file while it had edits the import would drop.</summary>
    public const string ReplacedByImportText = "The file was replaced by an import; Save would overwrite it.";

    /// <summary>The text beside the Aircraft tab's header when the scenario has no aircraft and no generators.</summary>
    public const string EmptyScenarioText = "Empty scenario";

    /// <summary>The Checks badge's text when the latest run found nothing.</summary>
    public const string NoProblemsText = "No problems";

    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioEditorViewModel>();

    private readonly ScenarioBrowserViewModel _browser;
    private readonly ScenarioBrowserServices _services;
    private readonly ScenarioMapSources _maps;
    private readonly Task _navDataReady;
    private readonly Func<UnsavedOpenCopy?> _unsavedCopy;
    private readonly Func<string, string?> _openCopyId;
    private readonly Func<string, string, Task<bool>> _replaceGuard;
    private readonly Func<string, string, Task<bool>> _exportGuard;
    private readonly Func<string, string, Task<bool>> _testInRoomGuard;
    private readonly Func<string, string, Task<bool>> _mergeGuard;
    private readonly Func<Task> _saveSettled;
    private readonly Func<string, string, Task> _replaceStarting;
    private readonly Action<string, string> _replaceEnded;
    private ScenarioEditSession? _session;
    private ScenarioGeneralViewModel? _general;
    private ScenarioAircraftViewModel? _aircraft;
    private ScenarioValidationViewModel? _validation;
    private ScenarioYaatOnlyViewModel? _yaatOnly;
    private ScenarioFieldIssue? _aircraftTabIssue;
    private int _openSeq;
    private bool _disposed;

    // Counts the replaces and deletes of any working copy, so an open whose read began before one reads again.
    private int _copyEpoch;

    // Counts every committed edit, undo and redo, so the replace reload can tell whether the session changed since.
    private int _edits;

    // The session the replace guard last answered for and its edit count then; null when it answered for none.
    private (ScenarioEditSession Session, int Edits)? _replaceAnswer;

    // The session kept open over a file an import replaced; every save of it asks before writing.
    private ScenarioEditSession? _replacedUnder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlaceholder))]
    private string? _openError;

    [ObservableProperty]
    private string? _saveMessage;

    /// <summary>Initializes a new instance of the <see cref="ScenarioEditorViewModel"/> class over a browser.</summary>
    /// <param name="browser">The browser whose opens and deletes it follows, and whose UnsavedCopy hook it answers.</param>
    /// <param name="services">The browser's services: the store, the prompts, the pickers' config source and the post.</param>
    /// <param name="maps">
    /// The airport ground layouts the live validation routes TAXI presets on and the vNAS ground maps it checks: the app's
    /// <see cref="ScenarioMapSources.App"/>, a test's committed layouts or none.
    /// </param>
    /// <param name="navDataReady">The startup navdata load; the live validation runs the checks again once it ends.</param>
    public ScenarioEditorViewModel(ScenarioBrowserViewModel browser, ScenarioBrowserServices services, ScenarioMapSources maps, Task navDataReady)
    {
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _navDataReady = navDataReady ?? throw new ArgumentNullException(nameof(navDataReady));
        _unsavedCopy = UnsavedCopy;
        _openCopyId = artccId => OpenSessionIn(artccId)?.ScenarioId;
        _replaceGuard = ConfirmReplaceAsync;
        _exportGuard = PrepareForExportAsync;
        _testInRoomGuard = PrepareForTestInRoomAsync;
        _mergeGuard = PrepareForMergeAsync;
        _saveSettled = SaveSettledAsync;
        _replaceStarting = StartReplaceAsync;
        _replaceEnded = EndReplace;
        ReadSession = (store, artccId, id) => ScenarioEditSession.Open(store, artccId, id);
        _browser.OpenRequested += OnOpenRequested;
        _browser.WorkingCopyDeleted += OnWorkingCopyDeleted;
        _browser.WorkingCopyReplaced += OnWorkingCopyReplaced;
        _browser.MergeRefused += OnMergeRefused;
        _browser.UnsavedCopy = _unsavedCopy;
        _browser.OpenCopyId = _openCopyId;
        _browser.ReplaceGuard = _replaceGuard;
        _browser.ExportGuard = _exportGuard;
        _browser.TestInRoomGuard = _testInRoomGuard;
        _browser.MergeGuard = _mergeGuard;
        _browser.SaveSettled = _saveSettled;
        _browser.ReplaceStarting = _replaceStarting;
        _browser.ReplaceEnded = _replaceEnded;
    }

    /// <summary>Gets the open working copy's session; null when nothing is open.</summary>
    public ScenarioEditSession? Session
    {
        get => _session;
        private set
        {
            if (SetProperty(ref _session, value))
            {
                OnPropertyChanged(nameof(IsOpen));
                OnPropertyChanged(nameof(ShowsPlaceholder));
                NotifyState();
            }
        }
    }

    /// <summary>Gets the open copy's General tab; null when nothing is open.</summary>
    public ScenarioGeneralViewModel? General
    {
        get => _general;
        private set => SetProperty(ref _general, value);
    }

    /// <summary>Gets the open copy's Aircraft tab; null when nothing is open.</summary>
    public ScenarioAircraftViewModel? Aircraft
    {
        get => _aircraft;
        private set => SetProperty(ref _aircraft, value);
    }

    /// <summary>Gets the open copy's live validation; null when nothing is open.</summary>
    public ScenarioValidationViewModel? Validation
    {
        get => _validation;
        private set
        {
            if (SetProperty(ref _validation, value))
            {
                OnPropertyChanged(nameof(ValidationStatusText));
                NotifyChecks();
            }
        }
    }

    /// <summary>
    /// Gets the status bar's YAAT-only chip of the open copy, shown whatever its checks found; null when nothing is open.
    /// </summary>
    public ScenarioYaatOnlyViewModel? YaatOnly
    {
        get => _yaatOnly;
        private set => SetProperty(ref _yaatOnly, value);
    }

    /// <summary>
    /// Gets the live validation's run-level status (navdata not loaded, or the live checks failed), for the status bar; null for
    /// none. Scenario-level findings show in the Checks list instead.
    /// </summary>
    public string? ValidationStatusText => Validation?.ScenarioIssue;

    /// <summary>
    /// Gets the finding about the aircraft list as a whole (no aircraft and no generators), shown beside the Aircraft tab's
    /// header as its severity glyph and <see cref="EmptyScenarioText"/>; null for none.
    /// </summary>
    public ScenarioFieldIssue? AircraftTabIssue
    {
        get => _aircraftTabIssue;
        private set => SetProperty(ref _aircraftTabIssue, value);
    }

    /// <summary>Gets the Checks list: every finding of the latest run but those not checked, Error first; empty when nothing is open.</summary>
    public IReadOnlyList<ScenarioFindingRow> Findings => Validation?.Findings ?? [];

    /// <summary>Gets the latest run's errors, scenario-level and aircraft-level.</summary>
    public int ChecksErrorCount => Validation?.ErrorCount ?? 0;

    /// <summary>Gets the latest run's warnings, scenario-level and aircraft-level.</summary>
    public int ChecksWarningCount => Validation?.WarningCount ?? 0;

    /// <summary>Gets the latest run's notes, scenario-level and aircraft-level.</summary>
    public int ChecksInfoCount => Validation?.InfoCount ?? 0;

    /// <summary>Gets a value indicating whether the latest run found anything the badge counts; without, it shows muted, "No problems".</summary>
    public bool ChecksHasFindings => Findings.Count > 0;

    /// <summary>Gets a value indicating whether the status bar shows the Checks badge: whenever a copy is open.</summary>
    public bool ChecksBadgeVisible => Validation is not null;

    /// <summary>Gets the Checks list's header: "{n} checks for {scenario name}".</summary>
    public string ChecksHeaderText =>
        $"{Findings.Count} {((Findings.Count == 1) ? "check" : "checks")} for {((Session is { } session) ? DisplayName(session) : "")}";

    /// <summary>Raised when a Checks row was clicked: the view goes to the row's field (the aircraft is already selected).</summary>
    public event EventHandler<ScenarioFindingRow>? GoToFindingRequested;

    /// <summary>
    /// Raised when a link of the YAAT-only list was clicked: the view goes to the target's field (an aircraft field's aircraft
    /// is already selected).
    /// </summary>
    public event EventHandler<YaatOnlyTarget>? GoToYaatOnlyPartRequested;

    /// <summary>Gets a value indicating whether a working copy is open.</summary>
    public bool IsOpen => Session is not null;

    /// <summary>Gets a value indicating whether the browser's placeholder texts show: no copy is open and no open failed.</summary>
    public bool ShowsPlaceholder => (!IsOpen) && (OpenError is null);

    /// <summary>Gets a value indicating whether the open copy has edits not yet saved.</summary>
    public bool IsDirty => Session?.IsDirty ?? false;

    /// <summary>Gets the description of the edit Undo would revert, for its tooltip; null when there is none.</summary>
    public string? UndoDescription => Session?.UndoDescription;

    /// <summary>Gets the description of the edit Redo would reapply, for its tooltip; null when there is none.</summary>
    public string? RedoDescription => Session?.RedoDescription;

    /// <summary>Gets the latest open, finished once the copy is open or the open was refused or failed. Tests await it.</summary>
    public Task OpenTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens a working copy, first asking about the unsaved edits of the copy already open. The copy already open opens
    /// nothing new; an open overtaken by a newer one opens nothing; a copy that cannot be read (or any other failure)
    /// opens nothing, writes nothing and sets <see cref="OpenError"/>. Never throws.
    /// </summary>
    /// <param name="artccId">The ARTCC whose folder holds the copy.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>A task that finishes once the copy is open or the open was refused or failed.</returns>
    public async Task OpenAsync(string artccId, string id)
    {
        try
        {
            await OpenCoreAsync(artccId, id);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "opening " + id);
            OpenError = $"Couldn't open {id}: {ex.Message}";
        }
    }

    /// <summary>
    /// Whether the open copy may be left: true when nothing is open or nothing is unsaved once the save in flight ended
    /// (a save of the open copy started meanwhile, by an earlier waiter on the same save, is waited for too); else the user
    /// is asked. Save saves, then judges again, so an edit made while it was written asks again; Discard
    /// closes the copy without saving; Cancel (or a failed prompt) stays, as does a save that wrote nothing while its copy
    /// is still open. When the open copy changed under the question or the save (an import reloaded it, a delete closed
    /// it), what is open then is judged again instead. False once the editor is disposed.
    /// </summary>
    /// <returns>True to go on.</returns>
    public async Task<bool> ConfirmLeaveAsync()
    {
        using IDisposable flow = _browser.BeginQuestionFlow();
        while (!_disposed)
        {
            await SaveSettledAsync();
            if (IsSaving)
            {
                continue;
            }

            if (Session is not { IsDirty: true } session)
            {
                return true;
            }

            UnsavedChangesChoice choice = await AskLeaveAsync(session);
            if (!ReferenceEquals(Session, session))
            {
                continue;
            }

            if (choice == UnsavedChangesChoice.Discard)
            {
                CloseSession();
                return true;
            }

            if ((choice != UnsavedChangesChoice.Save) || !await SaveThenJudgeAgainAsync(session))
            {
                return false;
            }
        }

        return false;
    }

    // The leave question, as before a close; a failed prompt is Cancel.
    private async Task<UnsavedChangesChoice> AskLeaveAsync(ScenarioEditSession session)
    {
        try
        {
            return await _services.Prompts.AskUnsavedChangesAsync(DisplayName(session), UnsavedChangesContext.Close);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking about unsaved changes");
            return UnsavedChangesChoice.Cancel;
        }
    }

    // The leave question's Save: true to judge the leave again once written (the browser re-reads its rows first, keeping
    // its selection on the copy being opened) or once the session asked about is no longer the one open (the overwrite
    // question's Discard reloaded it); false when nothing was written and that session is still open.
    private async Task<bool> SaveThenJudgeAgainAsync(ScenarioEditSession session)
    {
        if (await TrySaveAsync(session))
        {
            await _browser.NotifyWorkingCopySavedAsync(session.ArtccId, null);
            return true;
        }

        return !ReferenceEquals(Session, session);
    }

    /// <summary>Starts a question flow the browser counts: one of the editor's own dialogs is about to open.</summary>
    /// <returns>The scope that ends the flow.</returns>
    public IDisposable BeginQuestionFlow() => _browser.BeginQuestionFlow();

    /// <summary>
    /// The browser's <see cref="ScenarioBrowserViewModel.ExportGuard"/>: whether a working copy may be exported now. True
    /// at once unless it is the open copy with unsaved edits; then the unsaved-changes question is asked as before an
    /// export. Save saves and goes on only once saved; Discard drops the edits by re-reading the saved file and goes on;
    /// Cancel (or a failed prompt) stops. When the open copy changed while the question was pending, what is open then is
    /// judged again.
    /// </summary>
    /// <param name="artccId">The ARTCC whose folder holds the copy.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>True to export the copy's saved file.</returns>
    public Task<bool> PrepareForExportAsync(string artccId, string id) =>
        SettleUnsavedAsync(artccId, id, UnsavedChangesContext.Export, "asking before an export of " + id);

    /// <summary>
    /// The browser's <see cref="ScenarioBrowserViewModel.TestInRoomGuard"/>: as <see cref="PrepareForExportAsync"/>, with
    /// the unsaved-changes question asked as before a test in the room.
    /// </summary>
    /// <param name="artccId">The ARTCC whose folder holds the copy.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>True to load the copy's saved file into the room.</returns>
    public Task<bool> PrepareForTestInRoomAsync(string artccId, string id) =>
        SettleUnsavedAsync(artccId, id, UnsavedChangesContext.TestInRoom, "asking before a test in the room of " + id);

    /// <summary>
    /// The browser's <see cref="ScenarioBrowserViewModel.MergeGuard"/>: whether a merge (Merge server changes…, the import
    /// clash's Compare…, or Compare with…) may read a working copy now. When it is the open copy with unsaved edits, the
    /// unsaved-changes question is asked as before a close: Save saves first, so mine has the edits; Discard re-reads the
    /// saved file; Cancel (or a failed prompt) stops. When it is open with nothing unsaved, the session is recorded, so a
    /// merge written to it reloads it; an edit made while the guard's own Save was written is not in mine, so the session
    /// is not recorded and the merge keeps it with the replaced warning.
    /// </summary>
    /// <param name="artccId">The ARTCC whose folder holds the copy.</param>
    /// <param name="id">The working copy's id.</param>
    /// <returns>True to read the copy's saved file.</returns>
    public async Task<bool> PrepareForMergeAsync(string artccId, string id)
    {
        _replaceAnswer = null;
        if (!await SettleUnsavedAsync(artccId, id, UnsavedChangesContext.Merge, "asking before a merge of " + id))
        {
            return false;
        }

        if (IsOpenCopy(artccId, id) && (Session is { IsDirty: false } session))
        {
            _replaceAnswer = (session, _edits);
        }

        return true;
    }

    // True at once unless the copy is open with unsaved edits; then the question is asked: Save saves, Discard re-reads
    // the saved file, Cancel (or a failed prompt) stops, whatever happened to the copy meanwhile. When the open copy
    // changed while the question was pending, what is open then is judged again for Save and Discard. False once the
    // editor is disposed. The question flow is held from here to the answer, the save it starts included.
    private async Task<bool> SettleUnsavedAsync(string artccId, string id, UnsavedChangesContext context, string what)
    {
        using IDisposable flow = _browser.BeginQuestionFlow();
        while (!_disposed)
        {
            await SaveSettledAsync();
            if (!IsOpenCopy(artccId, id) || (Session is not { IsDirty: true } session))
            {
                return true;
            }

            UnsavedChangesChoice? choice = await AskSettleAsync(session, context, what);
            if ((choice is not { } answer) || (answer == UnsavedChangesChoice.Cancel))
            {
                return false;
            }

            if (ReferenceEquals(Session, session))
            {
                return await ActOnSettleAsync(session, answer, artccId, id);
            }
        }

        return false;
    }

    // The question SettleUnsavedAsync asks; null when the prompt failed.
    private async Task<UnsavedChangesChoice?> AskSettleAsync(ScenarioEditSession session, UnsavedChangesContext context, string what)
    {
        try
        {
            return await _services.Prompts.AskUnsavedChangesAsync(DisplayName(session), context);
        }
        catch (Exception ex)
        {
            LogFailure(ex, what);
            return null;
        }
    }

    // The answer over the session it was asked about: Save saves, Discard re-reads the saved file, Cancel stops.
    private async Task<bool> ActOnSettleAsync(ScenarioEditSession session, UnsavedChangesChoice answer, string artccId, string id)
    {
        switch (answer)
        {
            case UnsavedChangesChoice.Save:
                return await TrySaveAsync(session);
            case UnsavedChangesChoice.Discard:
                await ReloadAsync(artccId, id);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Stops following the browser, gives back its UnsavedCopy hook when it is still this editor's, and closes the open
    /// copy unsaved.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _openSeq++;
        _browser.OpenRequested -= OnOpenRequested;
        _browser.WorkingCopyDeleted -= OnWorkingCopyDeleted;
        _browser.WorkingCopyReplaced -= OnWorkingCopyReplaced;
        _browser.MergeRefused -= OnMergeRefused;
        GiveBackBrowserHooks();
        CloseSession();
        EndEveryReplace();
    }

    // Puts back the browser's default for each hook still this editor's; a hook another editor set stays.
    private void GiveBackBrowserHooks()
    {
        if (_browser.UnsavedCopy == _unsavedCopy)
        {
            _browser.UnsavedCopy = () => null;
        }

        if (_browser.OpenCopyId == _openCopyId)
        {
            _browser.OpenCopyId = _ => null;
        }

        if (_browser.ReplaceGuard == _replaceGuard)
        {
            _browser.ReplaceGuard = (_, _) => Task.FromResult(true);
        }

        if (_browser.ExportGuard == _exportGuard)
        {
            _browser.ExportGuard = (_, _) => Task.FromResult(true);
        }

        if (_browser.TestInRoomGuard == _testInRoomGuard)
        {
            _browser.TestInRoomGuard = (_, _) => Task.FromResult(true);
        }

        if (_browser.MergeGuard == _mergeGuard)
        {
            _browser.MergeGuard = (_, _) => Task.FromResult(true);
        }

        if (_browser.SaveSettled == _saveSettled)
        {
            _browser.SaveSettled = () => Task.CompletedTask;
        }

        if (_browser.ReplaceStarting == _replaceStarting)
        {
            _browser.ReplaceStarting = (_, _) => Task.CompletedTask;
        }

        if (_browser.ReplaceEnded == _replaceEnded)
        {
            _browser.ReplaceEnded = (_, _) => { };
        }
    }

    private async Task OpenCoreAsync(string artccId, string id)
    {
        if (_disposed)
        {
            return;
        }

        int seq = ++_openSeq;
        if (IsOpenCopy(artccId, id))
        {
            return;
        }

        if (!await ConfirmLeaveAsync())
        {
            // The open did not happen: the list goes back to the copy the editor still shows.
            if (seq == _openSeq)
            {
                await OnUiAsync(() => _browser.SelectOpenCopy());
            }

            return;
        }

        if (seq != _openSeq)
        {
            return;
        }

        OpenStep step;
        do
        {
            int epoch = _copyEpoch;
            (ScenarioEditSession? session, Exception? failure) = await ReadOffUiAsync(ReadSession, _services.Store, artccId, id);
            step = await OnUiAsync(() => ApplyOpen(seq, epoch, id, session, failure));
        } while (await ReadsAgainAsync(seq, step));
    }

    // Whether the open reads its copy again: a replace or delete landed during the read, or the leave question asked
    // again let the open go on and no newer open started meanwhile.
    // A no to the question asked again returns the list to the copy the editor still shows.
    private async Task<bool> ReadsAgainAsync(int seq, OpenStep step)
    {
        if (step != OpenStep.AskAgain)
        {
            return step == OpenStep.ReadAgain;
        }

        if (await ConfirmLeaveAsync())
        {
            return seq == _openSeq;
        }

        if (seq == _openSeq)
        {
            await OnUiAsync(() => _browser.SelectOpenCopy());
        }

        return false;
    }

    // Closes what is open, unsaved, and opens the copy from its file (merged with its sidecar) on the UI thread; throws
    // when it cannot be read.
    private void OpenSessionNow(string artccId, string id)
    {
        CloseSession();
        OpenError = null;
        HookUp(ReadSession(_services.Store, artccId, id));
    }

    // Builds the open copy's tabs and live validation over a session read from its file, on the UI thread.
    private void HookUp(ScenarioEditSession session)
    {
        var general = new ScenarioGeneralViewModel(session, _services, _navDataReady);
        var aircraft = new ScenarioAircraftViewModel(session, _services, _browser.BeginQuestionFlow)
        {
            AirportOptions = general.AirportOptions,
            PositionCatalog = general.PositionCatalog,
            PrimaryAirportId = general.PrimaryAirportId,
        };
        var validation = new ScenarioValidationViewModel(
            session,
            _services.Post,
            () => NavigationDatabase.InstanceOrNull is not null,
            _maps,
            _navDataReady
        );
        session.DocumentReplaced += OnDocumentReplaced;
        general.Edited += OnEdited;
        general.PropertyChanged += OnGeneralPropertyChanged;
        aircraft.Edited += OnEdited;
        validation.PropertyChanged += OnValidationPropertyChanged;
        Session = session;
        General = general;
        Aircraft = aircraft;
        Validation = validation;
        YaatOnly = new ScenarioYaatOnlyViewModel(session, GoToYaatOnlyPart);
        validation.SetArtccConfig(general.CheckedArtccConfig);
        validation.SetPositionIds(general.CheckedPositionIds);
        SaveMessage = OpenStatus(session);
    }

    private bool CanSave() => IsDirty && !IsSaving;

    private bool CanUndo() => Session?.CanUndo ?? false;

    private bool CanRedo() => Session?.CanRedo ?? false;

    /// <summary>
    /// Saves the open copy; the browser then re-reads its rows with it selected. A refused save sets
    /// <see cref="SaveMessage"/>. When an import replaced the file under edits, the unsaved-changes question is asked first:
    /// Save overwrites the import, Discard reloads it, Cancel writes nothing.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (await TrySaveAsync(session) && ReferenceEquals(Session, session))
        {
            await _browser.NotifyWorkingCopySavedAsync(session.ArtccId, session.ScenarioId);
        }
    }

    /// <summary>Reverts the last edit.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        Session?.Undo();
        _edits++;
        NotifyState();
    }

    /// <summary>Reapplies the last undone edit.</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        Session?.Redo();
        _edits++;
        NotifyState();
    }

    // The browser's UnsavedCopy: the open copy when it has unsaved edits, with its edit count as read; its save and a
    // close's discard act only while that session is still the one open, a switch's discard only while no edit was made
    // since either.
    private UnsavedOpenCopy? UnsavedCopy()
    {
        if (Session is not { IsDirty: true } session)
        {
            return null;
        }

        int edits = _edits;
        return new UnsavedOpenCopy(
            session.ArtccId,
            session.ScenarioId,
            DisplayName(session),
            () => SaveIfStillOpenAsync(session),
            () => DiscardIfStillCovered(session, null),
            () => DiscardIfStillCovered(session, edits)
        );
    }

    private async Task<LeaveStep> SaveIfStillOpenAsync(ScenarioEditSession session) =>
        ReferenceEquals(Session, session) ? await SaveBeforeLeaveAsync(session) : LeaveStep.Changed;

    // Closes the session unsaved while it is the one the answer was given for and, when an edit count is given, unedited
    // since; else the leave judges again what is open now.
    private LeaveStep DiscardIfStillCovered(ScenarioEditSession session, int? edits)
    {
        if (!ReferenceEquals(Session, session) || ((edits is { } count) && (count != _edits)))
        {
            return LeaveStep.Changed;
        }

        CloseSession();
        return LeaveStep.Left;
    }

    // The browser's close and ARTCC-switch Save: saves, then has the browser re-read its rows without moving its selection
    // (it is on the ARTCC being switched to); Left when saved and the session is still the one open afterwards. Changed
    // once the session asked about is no longer the one open, written or not (an import reloaded it, the overwrite
    // question's Discard reloaded it), so the browser judges what is open now; Stayed when nothing was written and that
    // session is still open, or the editor was disposed.
    private async Task<LeaveStep> SaveBeforeLeaveAsync(ScenarioEditSession session)
    {
        bool saved = await TrySaveAsync(session);
        if (saved)
        {
            await _browser.NotifyWorkingCopySavedAsync(session.ArtccId, null);
        }

        if (ReferenceEquals(Session, session))
        {
            return saved ? LeaveStep.Left : LeaveStep.Stayed;
        }

        return _disposed ? LeaveStep.Stayed : LeaveStep.Changed;
    }

    private void OnOpenRequested(object? sender, ScenarioOpenRequestedEventArgs e) => OpenTask = OpenAsync(e.ArtccId, e.Id);

    // A delete of any copy bumps the copy epoch, so an open whose read began before it reads again.
    private void OnWorkingCopyDeleted(object? sender, ScenarioWorkingCopyDeletedEventArgs e)
    {
        _copyEpoch++;
        if ((Session is { } session) && (session.ArtccId == e.ArtccId) && (session.ScenarioId == e.Id))
        {
            CloseSession();
        }
    }

    // The browser's ReplaceGuard: an import may replace any copy but the open one with unsaved edits without asking. The
    // answer is about the file, so it stands whatever is open once the question is answered. When the copy is open, the
    // session the answer covers and its edit count are recorded, so the reload drops nothing edited after the answer. The
    // browser marked the copy before asking (ReplaceStarting), so a save of it started from then on waits for the import.
    private async Task<bool> ConfirmReplaceAsync(string artccId, string id)
    {
        _replaceAnswer = null;
        if (!IsOpenCopy(artccId, id))
        {
            return true;
        }

        await SaveSettledAsync();
        return (Session is { } session) && await AnswerReplaceAsync(session, id);
    }

    // The replace question for the open copy, once its save in flight ended: true at once when it has no unsaved edits;
    // records the session the answer covers and its edit count, so the reload drops nothing edited after the answer.
    private async Task<bool> AnswerReplaceAsync(ScenarioEditSession session, string id)
    {
        if (!session.IsDirty)
        {
            _replaceAnswer = (session, _edits);
            return true;
        }

        bool replace;
        try
        {
            replace = await _services.Prompts.ConfirmReplaceOpenCopyAsync(DisplayName(session));
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking before an import replaces " + id);
            return false;
        }

        if (replace && ReferenceEquals(Session, session))
        {
            _replaceAnswer = (session, _edits);
        }

        return replace;
    }

    // An import or merge replaced a working copy's file; the saves of that copy held behind it go on at the browser's
    // ReplaceEnded, which follows. Any copy's replace bumps the copy epoch, so an open whose read began before it reads
    // again.
    private void OnWorkingCopyReplaced(object? sender, ScenarioWorkingCopyReplacedEventArgs e)
    {
        _copyEpoch++;
        ApplyReplaced(e);
    }

    // A merge's write was refused because the copy changed on disk while the merge window was open: nothing was replaced,
    // so the answer the MergeGuard recorded for it goes.
    private void OnMergeRefused(object? sender, ScenarioWorkingCopyReplacedEventArgs e) => _replaceAnswer = null;

    // The session the guard answered for, unedited since, re-reads the file, and so does a session with no unsaved edits
    // and no save in flight: a copy nothing would be lost from never stays open over a file an import wrote after its
    // read. Any other (edited since, or opened after the answer) is kept with a warning, and its next Save asks first. The
    // check and the reload sit in one UI turn, so no edit lands between them.
    private void ApplyReplaced(ScenarioWorkingCopyReplacedEventArgs e)
    {
        (ScenarioEditSession Session, int Edits)? answered = _replaceAnswer;
        _replaceAnswer = null;
        if (!IsOpenCopy(e.ArtccId, e.Id))
        {
            return;
        }

        _replaces++;
        bool answeredIt = (answered is { } a) && ReferenceEquals(a.Session, Session) && (a.Edits == _edits);
        if ((answeredIt) || ((!IsDirty) && (!IsSaving)))
        {
            Reload(e.ArtccId, e.Id);
            return;
        }

        _replacedUnder = Session;
        RestampCopy(e.Id);
        SaveMessage = ReplacedByImportText;
    }

    // The kept session takes the stamp of the file the import wrote, so its next save reads that write as the import's
    // (whose question guards it), not as a change on disk.
    private void RestampCopy(string id)
    {
        try
        {
            Session?.RestampCopy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogFailure(ex, "re-reading the stamp of " + id);
        }
    }

    // Re-reads the copy from its file, dropping the session's edits; a failure leaves nothing open and sets OpenError. It
    // is not an open: an open whose read is in flight still applies afterwards, judging the reloaded session.
    private void Reload(string artccId, string id)
    {
        try
        {
            OpenSessionNow(artccId, id);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "reloading " + id);
            OpenError = $"Couldn't open {id}: {ex.Message}";
        }
    }

    // Re-reads the copy from its file off the UI thread, as an open does, dropping the session's edits; a failure leaves
    // nothing open and sets OpenError. A read overtaken by another open, or by a dispose, is dropped.
    private async Task ReloadAsync(string artccId, string id)
    {
        ScenarioEditSession? before = Session;
        _discarding = before;
        (ScenarioEditSession? session, Exception? failure) = await ReadOffUiAsync(ReadSession, _services.Store, artccId, id);
        await OnUiAsync(() => ApplyReload(before, id, session, failure));
    }

    private bool ApplyReload(ScenarioEditSession? before, string id, ScenarioEditSession? session, Exception? failure)
    {
        if (ReferenceEquals(_discarding, before))
        {
            _discarding = null;
        }

        if (_disposed || !ReferenceEquals(Session, before))
        {
            Log.ScenarioEditorTheReloadOfWas(failure, id);

            return false;
        }

        CloseSession();
        OpenError = null;
        if (session is null)
        {
            LogFailure(failure ?? new InvalidOperationException("The reload's read gave no session."), "reloading " + id);
            OpenError = $"Couldn't open {id}: {failure?.Message}";
            return false;
        }

        HookUp(session);
        return true;
    }

    // The status line an open shows: why sidecar writing is off, else what in the sidecar did not merge; null when there
    // is nothing to say.
    private static string? OpenStatus(ScenarioEditSession session) =>
        session.SidecarOff switch
        {
            ScenarioSidecarOff.UnreadableSidecar => session.SidecarNote,
            ScenarioSidecarOff.None when session.SidecarWarnings.Count > 0 => "The scenario sidecar has problems: "
                + string.Join("; ", session.SidecarWarnings),
            _ => null,
        };

    private bool IsOpenCopy(string artccId, string id) => (Session is { } session) && (session.ArtccId == artccId) && (session.ScenarioId == id);

    private void OnDocumentReplaced(object? sender, EventArgs e)
    {
        General?.Reload();
        Aircraft?.Reload();
        Validation?.Recompute();
        YaatOnly?.Recompute();
    }

    private void OnEdited(object? sender, EventArgs e)
    {
        _edits++;
        NotifyState();
        Validation?.Recompute();
        YaatOnly?.Recompute();
        General?.RefreshActiveRunways();
        RefreshSatellites();
    }

    // The live validation's latest findings: beside the fields of both tabs, and its scenario-level finding in the status bar.
    private void OnValidationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((sender is not ScenarioValidationViewModel validation) || !ReferenceEquals(sender, Validation))
        {
            return;
        }

        if (e.PropertyName == nameof(ScenarioValidationViewModel.Issues))
        {
            Aircraft?.ApplyIssues(validation.Issues);
            General?.ApplyIssues(validation.Issues);
            NotifyChecks();
        }
        else if (e.PropertyName == nameof(ScenarioValidationViewModel.ScenarioIssue))
        {
            OnPropertyChanged(nameof(ValidationStatusText));
        }
    }

    // The General tab's position catalog arrived: the Aircraft tab's auto-track picker offers it too. Its primary airport
    // changed: the Aircraft tab's parking picker follows it.
    private void OnGeneralPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((sender is not ScenarioGeneralViewModel general) || !ReferenceEquals(sender, General) || (Aircraft is not { } aircraft))
        {
            return;
        }

        if (e.PropertyName == nameof(ScenarioGeneralViewModel.PositionCatalog))
        {
            aircraft.PositionCatalog = general.PositionCatalog;
            Validation?.SetArtccConfig(general.CheckedArtccConfig);
            Validation?.SetPositionIds(general.CheckedPositionIds);
        }
        else if (e.PropertyName == nameof(ScenarioGeneralViewModel.PrimaryAirportId))
        {
            aircraft.PrimaryAirportId = general.PrimaryAirportId;
        }
    }

    // The badge, the list and the Aircraft tab's header follow the latest run.
    private void NotifyChecks()
    {
        IEnumerable<ScenarioEditIssue> tab = (Validation?.Issues ?? []).Where(i =>
            (i.AircraftId is null) && (i.Field == ScenarioEditFields.Aircraft) && (i.Severity != ScenarioEditIssueSeverity.NotChecked)
        );
        AircraftTabIssue = ScenarioFieldIssue.Of(tab);
        OnPropertyChanged(nameof(Findings));
        OnPropertyChanged(nameof(ChecksErrorCount));
        OnPropertyChanged(nameof(ChecksWarningCount));
        OnPropertyChanged(nameof(ChecksInfoCount));
        OnPropertyChanged(nameof(ChecksHasFindings));
        OnPropertyChanged(nameof(ChecksBadgeVisible));
        OnPropertyChanged(nameof(ChecksHeaderText));
    }

    // A Checks row: an aircraft finding selects its aircraft on the Aircraft tab; the view then goes to the row's field.
    [RelayCommand]
    private void GoToFinding(ScenarioFindingRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.AircraftId is { } id)
        {
            SelectAircraft(id);
        }

        GoToFindingRequested?.Invoke(this, row);
    }

    // A YAAT-only link: an aircraft field selects its aircraft on the Aircraft tab; the view then goes to the field.
    private void GoToYaatOnlyPart(ScenarioYaatOnlyRow row)
    {
        if (row.Target is not { } target)
        {
            return;
        }

        if (target.AircraftId is { } id)
        {
            SelectAircraft(id);
        }

        GoToYaatOnlyPartRequested?.Invoke(this, target);
    }

    private void SelectAircraft(string id)
    {
        if (Aircraft is not { } aircraft)
        {
            return;
        }

        if (aircraft.Rows.FirstOrDefault(r => r.Id == id) is { } target)
        {
            aircraft.Selected = target;
        }
        else
        {
            Log.ScenarioEditorTheAircraftIsNo(id);
        }
    }

    private void CloseSession()
    {
        CloseSatellites();
        if (Session is { } session)
        {
            session.DocumentReplaced -= OnDocumentReplaced;
        }

        if (General is { } general)
        {
            general.Edited -= OnEdited;
            general.PropertyChanged -= OnGeneralPropertyChanged;
            general.Dispose();
        }

        if (Aircraft is { } aircraft)
        {
            aircraft.Edited -= OnEdited;
        }

        if (Validation is { } validation)
        {
            validation.PropertyChanged -= OnValidationPropertyChanged;
            validation.Dispose();
        }

        YaatOnly = null;
        Validation = null;
        Aircraft = null;
        General = null;
        Session = null;
        SaveMessage = null;
        _replacedUnder = null;
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsSaving));
        OnPropertyChanged(nameof(UndoDescription));
        OnPropertyChanged(nameof(RedoDescription));
        SaveCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private static string DisplayName(ScenarioEditSession session)
    {
        string name = session.Document.Scenario.Name;
        return string.IsNullOrWhiteSpace(name) ? session.ScenarioId : name;
    }

    private static void LogFailure(Exception ex, string what) => Log.ScenarioEditorFailed(ex, what);
}

internal static partial class ScenarioEditorViewModelLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario editor: the reload of {Id} was overtaken; its read is dropped")]
    internal static partial void ScenarioEditorTheReloadOfWas(this ILogger logger, Exception? ex, string id);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scenario editor: the aircraft {AircraftId} is no longer in the scenario; nothing selected")]
    internal static partial void ScenarioEditorTheAircraftIsNo(this ILogger logger, string aircraftId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: {What} failed")]
    internal static partial void ScenarioEditorFailed(this ILogger logger, Exception ex, string what);
}
