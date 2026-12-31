using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Scenario Editor's browser: the ARTCCs the user may edit, that ARTCC's working copies (Local) and server mirror
/// (Server) as rows with badges, the status line and progress of the resync, the notices, and the commands of the
/// toolbar and the context menu. Store, file and network work runs off the UI thread; every result reaches the
/// browser's state through the services' post action. A resync runs once on open and on Refresh, one at a time, and a
/// stale load or resync never overwrites newer rows or status.
/// </summary>
public sealed partial class ScenarioBrowserViewModel : ObservableObject, IDisposable
{
    /// <summary>The empty-state text when the server lists no ARTCC to edit.</summary>
    public const string NoServerArtccsText = "This YAAT server lists no ARTCC you may edit.";

    /// <summary>The empty-state text when nothing is known: no cached list and no Settings ARTCC.</summary>
    public const string OfflineNoArtccText = "Offline. Connect, or set your ARTCC in Settings.";

    /// <summary>The empty-state text's lead when reading the list failed.</summary>
    public const string ArtccListUnavailablePrefix = "ARTCC list unavailable: ";

    /// <summary>The facility filter's first option, which shows every row of its tab.</summary>
    public const string AllFacilities = "All";

    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioBrowserViewModel>();

    private readonly ScenarioBrowserServices _services;
    private readonly List<string> _eventNotices = [];

    // The command kind that raised each event notice; a notice not listed is the refresh's (or untagged), which the next
    // refresh clears. Guarded by _noticeGate, as each run's count is.
    private readonly Dictionary<string, string> _noticeKinds = new(StringComparer.Ordinal);
    private readonly Lock _noticeGate = new();
    private IReadOnlyList<string> _storeProblems = [];
    private IReadOnlyList<string> _artccs = [];
    private CancellationTokenSource _runCts = new();
    private CancellationTokenSource? _readCts;
    private string _listEmptyText = OfflineNoArtccText;
    private RowSelection? _pendingSelection;

    // The status line of a command whose reload was out of date: written once a newer load's rows are in.
    private Func<string?>? _pendingStatus;

    // The switch guard still waiting on the user's answer; null when none is pending.
    private Task<bool>? _switchGuard;

    // The open copy a switch's "Discard and switch" was answered for: discarded at the switch's commit only while it still
    // covers the open session, dropped by every branch that stays.
    private UnsavedOpenCopy? _discardConsent;

    // The shown ARTCC whose loss the user declined: it stays listed until a read lists it again or the user switches away.
    private string? _declinedLoss;

    // The question flows in progress, counted with Interlocked: a flow's continuations can run on the pool.
    private int _questionFlows;

    // A loss found while a question flow ran, judged once the last flow ends.
    private volatile bool _lossPending;
    private string? _artcc;
    private int _loadSeq;

    // The sequence of the last load whose rows were applied, on the UI thread.
    private int _appliedSeq;
    private int _artccsSeq;
    private int _resyncSeq;
    private int _resyncRequested;
    private volatile bool _disposed;
    private bool _isStatusOffline;
    private bool _writingOfflineStatus;
    private bool _rebuildingFilters;

    [ObservableProperty]
    private ScenarioBrowserTab _selectedTab;

    [ObservableProperty]
    private ScenarioBrowserRowViewModel? _selectedLocalRow;

    [ObservableProperty]
    private ScenarioBrowserRowViewModel? _selectedServerRow;

    [ObservableProperty]
    private string? _selectedLocalFacility = AllFacilities;

    [ObservableProperty]
    private string? _selectedServerFacility = AllFacilities;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _isResyncRunning;

    [ObservableProperty]
    private int _progressDone;

    [ObservableProperty]
    private int _progressTotal;

    /// <summary>
    /// Gets the empty-state text the browser's status line and empty states and the editor's content area show: null
    /// while an ARTCC is shown, else the cause's one line.
    /// </summary>
    [ObservableProperty]
    private string? _emptyStateText;

    /// <summary>Initializes a new instance of the <see cref="ScenarioBrowserViewModel"/> class.</summary>
    /// <param name="services">The store, network, prompts, room and UI-thread seams it works through.</param>
    public ScenarioBrowserViewModel(ScenarioBrowserServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Notices.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(NoticeCount));
            OnPropertyChanged(nameof(HasNotices));
            OnPropertyChanged(nameof(NoticesHeaderText));
        };
    }

    /// <summary>
    /// Raised when a working copy is to be opened in the editor: on Open of a working copy, or of a server row once its
    /// working copy exists. Never raised for a corrupt row or a corrupt working copy.
    /// </summary>
    public event EventHandler<ScenarioOpenRequestedEventArgs>? OpenRequested;

    /// <summary>Raised on the UI thread once a working copy is deleted, so an editor that has it open closes it.</summary>
    public event EventHandler<ScenarioWorkingCopyDeletedEventArgs>? WorkingCopyDeleted;

    /// <summary>
    /// Raised on the UI thread once an import that kept its id replaced a working copy's text, so an editor that has it
    /// open reloads it.
    /// </summary>
    public event EventHandler<ScenarioWorkingCopyReplacedEventArgs>? WorkingCopyReplaced;

    /// <summary>Gets the ARTCCs the user may edit, in the access source's order.</summary>
    public IReadOnlyList<string> Artccs
    {
        get => _artccs;
        private set
        {
            if (SetProperty(ref _artccs, value))
            {
                OnPropertyChanged(nameof(IsArtccLabelVisible));
                OnPropertyChanged(nameof(IsArtccSelectorVisible));
            }
        }
    }

    /// <summary>Gets the working-copy rows, by name.</summary>
    public ObservableCollection<ScenarioBrowserRowViewModel> LocalRows { get; } = [];

    /// <summary>Gets the server-mirror rows, by name.</summary>
    public ObservableCollection<ScenarioBrowserRowViewModel> ServerRows { get; } = [];

    /// <summary>Gets the Local tab's filter options: "All" first, then its rows' facilities sorted ignoring case.</summary>
    public ObservableCollection<string> LocalFacilities { get; } = [AllFacilities];

    /// <summary>Gets the Server tab's filter options: "All" first, then its rows' facilities sorted ignoring case.</summary>
    public ObservableCollection<string> ServerFacilities { get; } = [AllFacilities];

    /// <summary>Gets the working-copy rows the Local tab shows: all of them, or the chosen facility's.</summary>
    public ObservableCollection<ScenarioBrowserRowViewModel> VisibleLocalRows { get; } = [];

    /// <summary>Gets the server-mirror rows the Server tab shows: all of them, or the chosen facility's.</summary>
    public ObservableCollection<ScenarioBrowserRowViewModel> VisibleServerRows { get; } = [];

    /// <summary>Gets the notice lines, each once: download failures, store problems and failed commands, each by name.</summary>
    public ObservableCollection<string> Notices { get; } = [];

    /// <summary>Gets how many notices there are, for the warning button's count.</summary>
    public int NoticeCount => Notices.Count;

    /// <summary>Gets a value indicating whether there is a notice, which shows the warning button.</summary>
    public bool HasNotices => Notices.Count > 0;

    /// <summary>Gets the heading of the notices flyout: how many there are.</summary>
    public string NoticesHeaderText => (Notices.Count == 1) ? "1 problem" : $"{Notices.Count} problems";

    /// <summary>
    /// Gets a value indicating whether the status line is the offline status (the download could not reach the server),
    /// which shows it as a warning. Set only with that status; any other status clears it.
    /// </summary>
    public bool IsStatusOffline
    {
        get => _isStatusOffline;
        private set => SetProperty(ref _isStatusOffline, value);
    }

    /// <summary>Gets a value indicating whether the resync's progress has no total yet, so its bar runs without one.</summary>
    public bool IsProgressIndeterminate => ProgressTotal == 0;

    /// <summary>
    /// Gets or sets the ARTCC shown. Setting it to another listed ARTCC asks <see cref="CanSwitchArtccAsync"/>, remembers the
    /// pick in the editor's own preference, cancels a running resync and loads that ARTCC (<see cref="ArtccSwitch"/>).
    /// </summary>
    public string? SelectedArtcc
    {
        get => _artcc;
        set => RequestArtcc(value);
    }

    /// <summary>Gets a value indicating whether there is an ARTCC to edit.</summary>
    public bool HasArtcc => _artcc is not null;

    /// <summary>Gets a value indicating whether the ARTCC shows as a label: the user may edit exactly one.</summary>
    public bool IsArtccLabelVisible => Artccs.Count == 1;

    /// <summary>Gets a value indicating whether the ARTCC shows as a selector: the user may edit several.</summary>
    public bool IsArtccSelectorVisible => Artccs.Count > 1;

    /// <summary>Gets the ARTCC label's text: the ARTCC id, or empty when there is none.</summary>
    public string ArtccLabelText => _artcc ?? "";

    /// <summary>Gets the selected row of the tab that shows, which the commands act on.</summary>
    public ScenarioBrowserRowViewModel? SelectedRow => SelectedTab == ScenarioBrowserTab.Local ? SelectedLocalRow : SelectedServerRow;

    /// <summary>Gets the latest resync, finished once its rows and status are applied; a completed task before the first.</summary>
    public Task ResyncTask { get; private set; } = Task.CompletedTask;

    /// <summary>Gets the latest ARTCC load, finished once its rows are applied and its resync started.</summary>
    public Task ArtccSwitch { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets or sets what the open working copy with unsaved edits is, read on the UI thread when the window closes or the
    /// ARTCC switches: null when nothing is open or nothing is unsaved. The editor sets it; with no editor it answers null.
    /// </summary>
    public Func<UnsavedOpenCopy?> UnsavedCopy { get; set; } = () => null;

    /// <summary>
    /// Gets or sets the id of the working copy the editor has open in an ARTCC, read on the UI thread when a command's
    /// reload picks the row to select: the selection stays on the open copy, so the list never selects a copy the editor
    /// does not show. Null when nothing is open there; with no editor it answers null.
    /// </summary>
    public Func<string, string?> OpenCopyId { get; set; } = _ => null;

    /// <summary>
    /// Gets or sets what is asked, on the UI thread, before an import that keeps its id replaces a working copy (its ARTCC
    /// and id): true to replace it, false to skip that file. The editor sets it to ask when that copy is open with unsaved
    /// edits; with no editor it always answers true.
    /// </summary>
    public Func<string, string, Task<bool>> ReplaceGuard { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>
    /// Gets or sets what is asked, on the UI thread, before Merge server changes, an import's Compare… or Compare with…
    /// reads a working copy (its ARTCC and id): true to go on, false to stop. The editor sets it to ask about that copy's
    /// unsaved edits when it is open; with no editor it always answers true.
    /// </summary>
    public Func<string, string, Task<bool>> MergeGuard { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>
    /// Gets or sets what the leave questions (<see cref="CanCloseAsync"/>, <see cref="CanSwitchArtccAsync"/>) wait for
    /// before they read <see cref="UnsavedCopy"/>: the open copy's save being written. The editor sets it; with no editor,
    /// or no save in flight, it is complete at once.
    /// </summary>
    public Func<Task> SaveSettled { get; set; } = () => Task.CompletedTask;

    /// <summary>
    /// Whether the window may close now. The rows are re-read, then one question is asked: the combined unsaved-and-
    /// unexported question when the open copy (<see cref="UnsavedCopy"/>) has unsaved edits, else the unexported-changes
    /// question when copies have unexported changes. Nothing is saved, discarded or exported before the answer. With
    /// nothing to ask the task is already complete.
    /// </summary>
    /// <returns>True to close.</returns>
    public Task<bool> CanCloseAsync() => AskBeforeLeaving(UnexportedChangesContext.Close);

    /// <summary>
    /// Whether the browser may switch to another ARTCC now, asked as <see cref="CanCloseAsync"/> asks it about the ARTCC
    /// being left. Its Discard discards nothing: it is recorded, and acted on when the switch commits.
    /// </summary>
    /// <returns>True to switch.</returns>
    internal Task<bool> CanSwitchArtccAsync() => AskBeforeLeaving(UnexportedChangesContext.SwitchArtcc);

    /// <summary>
    /// Gets how many question flows are in progress: the leave questions, every prompt and picker of a command, and the
    /// editor's own questions. A lost ARTCC found while one runs is asked once the last one ends.
    /// </summary>
    public int QuestionFlowsInProgress => Volatile.Read(ref _questionFlows);

    /// <summary>
    /// Starts a question flow, which ends when the returned scope is disposed: from its first await to its result, no
    /// question the user did not ask for opens.
    /// </summary>
    /// <returns>The scope that ends the flow.</returns>
    public IDisposable BeginQuestionFlow()
    {
        Interlocked.Increment(ref _questionFlows);
        return new QuestionFlow(this);
    }

    /// <summary>A question-flow hook for a creator with no browser: the questions it starts hold no flow.</summary>
    public static Func<IDisposable> NoQuestionFlow { get; } = static () => NoFlowScope.Instance;

    // The hook's scope: a question held by a creator with no browser of its own changes nothing.
    private sealed class NoFlowScope : IDisposable
    {
        public static readonly NoFlowScope Instance = new();

        public void Dispose() { }
    }

    /// <summary>
    /// Re-reads the rows after the editor saved a working copy, so its name and badges show; does nothing when the copy's
    /// ARTCC is not the one shown.
    /// </summary>
    /// <param name="artccId">The ARTCC whose folder holds the saved copy.</param>
    /// <param name="selectId">The id to select on the Local tab (the Save command's copy), or null to keep the selection.</param>
    /// <returns>A task that finishes when the rows are applied.</returns>
    public Task NotifyWorkingCopySavedAsync(string artccId, string? selectId)
    {
        if (_disposed || (_artcc is not { } artcc) || !string.Equals(artcc, artccId, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        return ReloadAsync(artcc, (selectId is null) ? null : new RowSelection(ScenarioBrowserTab.Local, selectId, FollowEditor: false), null);
    }

    /// <summary>
    /// Reads the ARTCCs the user may edit and shows the default one: the Settings ARTCC when listed, else the remembered
    /// pick, else the first. Finishes once its rows are applied and its resync started; with no ARTCC it lists nothing.
    /// After <see cref="Dispose"/> it ends quietly.
    /// </summary>
    /// <returns>A task that finishes when the first rows are shown.</returns>
    public async Task InitializeAsync()
    {
        if (_disposed)
        {
            return;
        }

        int seq = Interlocked.Increment(ref _artccsSeq);
        CancellationToken ct = StartRead();
        (EditableArtccs? access, string? failure) = await ReadArtccsAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested || _disposed)
        {
            return;
        }

        await OnUiAsync(() => ShowArtccs(seq, access, failure)).ConfigureAwait(false);
        await ArtccSwitch.ConfigureAwait(false);
    }

    /// <summary>
    /// Re-reads the ARTCCs the user may edit and replaces the list: a shown ARTCC the list still has is kept as it is,
    /// while one it has lost, or none shown at all, goes to the default through the same guard as a pick. A loss found
    /// while a question is open is judged once that question closes. Only the newest read applies, and a disposed browser
    /// changes nothing.
    /// </summary>
    /// <returns>A task that finishes once the list and any switch are applied.</returns>
    public Task ReloadArtccsAsync() => ReloadArtccsCoreAsync(startResync: false);

    /// <summary>Cancels a running resync; nothing that completes afterwards changes the browser.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _resyncSeq);
        _runCts.Cancel();
        _runCts.Dispose();
        _readCts?.Cancel();
        _readCts?.Dispose();
    }

    partial void OnSelectedTabChanged(ScenarioBrowserTab value) => OnSelectionChanged();

    partial void OnSelectedLocalRowChanged(ScenarioBrowserRowViewModel? value) => OnSelectionChanged();

    partial void OnSelectedServerRowChanged(ScenarioBrowserRowViewModel? value) => OnSelectionChanged();

    partial void OnSelectedLocalFacilityChanged(string? value)
    {
        if (!_rebuildingFilters)
        {
            RebuildFilter(LocalFilter);
        }
    }

    partial void OnSelectedServerFacilityChanged(string? value)
    {
        if (!_rebuildingFilters)
        {
            RebuildFilter(ServerFilter);
        }
    }

    partial void OnIsResyncRunningChanged(bool value) => NotifyCommands();

    partial void OnStatusTextChanged(string value) => IsStatusOffline = _writingOfflineStatus;

    partial void OnProgressTotalChanged(int value) => OnPropertyChanged(nameof(IsProgressIndeterminate));

    // The one way the offline status is written; every other write of StatusText clears the flag.
    private void ShowOfflineStatus(string text)
    {
        _writingOfflineStatus = true;
        try
        {
            StatusText = text;
            IsStatusOffline = true;
        }
        finally
        {
            _writingOfflineStatus = false;
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedRow));
        NotifyCommands();
    }

    // The ARTCCs and where they came from, or none and why; a cancel (the window closing) ends with none and no reason.
    private async Task<(EditableArtccs? Access, string? Failure)> ReadArtccsAsync(CancellationToken ct)
    {
        try
        {
            EditableArtccs access = await _services.Access.GetEditableArtccsWithOriginAsync(ct).ConfigureAwait(false);
            IReadOnlyList<string> ids =
            [
                .. access.Ids.Select(id => id.Trim().ToUpperInvariant()).Where(LocalScenarioStore.IsValidId).Distinct(StringComparer.Ordinal),
            ];
            return (access with { Ids = ids }, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, null);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "reading the editable ARTCCs");
            return (null, ex.Message);
        }
    }

    // On the UI thread: the newest read replaces the list; an older read that lands later changes nothing.
    private void ShowArtccs(int seq, EditableArtccs? access, string? failure)
    {
        if (_disposed || (seq != Volatile.Read(ref _artccsSeq)))
        {
            return;
        }

        IReadOnlyList<string> ids = access?.Ids ?? [];
        Artccs = ids;
        _listEmptyText = EmptyStateTextFor(access, failure);
        string? artcc = DefaultArtcc(ids);
        if (artcc is null)
        {
            ShowNoArtcc(_listEmptyText);
            NotifyArtccState();
            return;
        }

        EmptyStateText = null;
        ArtccSwitch = SwitchToAsync(artcc);
    }

    private async Task ReloadArtccsCoreAsync(bool startResync)
    {
        if (_disposed)
        {
            return;
        }

        if (startResync)
        {
            Interlocked.Exchange(ref _resyncRequested, 1);
        }

        int seq = Interlocked.Increment(ref _artccsSeq);
        CancellationToken ct = StartRead();
        (EditableArtccs? access, string? failure) = await ReadArtccsAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested || _disposed)
        {
            return;
        }

        Task switched = Task.CompletedTask;
        await OnUiAsync(() => switched = ApplyReload(seq, access, failure, startResync)).ConfigureAwait(false);
        await switched.ConfigureAwait(false);
    }

    // Replaces the running read: only the newest read applies, and a read cancelled for any reason applies nothing.
    private CancellationToken StartRead()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = new CancellationTokenSource();
        return _readCts.Token;
    }

    // On the UI thread: the newest read replaces the list; a shown ARTCC it still lists is kept with its rows, and one it
    // has lost, or none shown at all, goes to the default through the switch guard. A resync a Refresh asked for is
    // carried to whichever read applies.
    private Task ApplyReload(int seq, EditableArtccs? access, string? failure, bool startResync)
    {
        if (_disposed || (seq != Volatile.Read(ref _artccsSeq)))
        {
            return Task.CompletedTask;
        }

        bool resync = ResyncRequested(startResync);
        IReadOnlyList<string> ids = ApplyList(access, failure);
        if (_artcc is null)
        {
            return ShowDefaultArtccAsync(ids);
        }

        if (ids.Contains(_artcc))
        {
            StartReloadResync(resync);
            return Task.CompletedTask;
        }

        if (DeclinedLossInEffect() is { } declined)
        {
            KeepArtccListed(declined);
            StartReloadResync(resync);
            return Task.CompletedTask;
        }

        return LoseShownArtccAsync(resync);
    }

    // On the UI thread: the newest read's list replaces the browser's, with its empty-state line.
    private IReadOnlyList<string> ApplyList(EditableArtccs? access, string? failure)
    {
        IReadOnlyList<string> ids = access?.Ids ?? [];
        Artccs = ids;
        _listEmptyText = EmptyStateTextFor(access, failure);
        EmptyStateText = null;
        ClearDeclinedLossWhenListed(ids);
        ClearLossPendingWhenListed(ids);
        return ids;
    }

    // Whether this read's resync, or one an overtaken Refresh asked for, runs once the read applies.
    private bool ResyncRequested(bool startResync)
    {
        bool carried = Interlocked.Exchange(ref _resyncRequested, 0) == 1;
        return startResync || carried;
    }

    // On the UI thread, with nothing shown: the default ARTCC, or the empty-state line when the list has none.
    private Task ShowDefaultArtccAsync(IReadOnlyList<string> ids)
    {
        string? target = DefaultArtcc(ids);
        if (target is null)
        {
            ShowNoArtcc(_listEmptyText);
            NotifyArtccState();
            return Task.CompletedTask;
        }

        ArtccSwitch = SwitchToAsync(target);
        return ArtccSwitch;
    }

    // On the UI thread: the newest list lacks the shown ARTCC. A guard already pending asks nothing but starts the carried
    // resync now, as the keep branch does while a pick's question is open, and an accepted pick cancels it through its
    // switch; else the guard is asked, and its answer is judged against the newest list.
    private Task LoseShownArtccAsync(bool startResync)
    {
        if (_disposed || (_artcc is null) || Artccs.Contains(_artcc))
        {
            return Task.CompletedTask;
        }

        if (_switchGuard is not null)
        {
            StartReloadResync(startResync);
            return Task.CompletedTask;
        }

        // The loss is recorded before the count is read, and the count is read again once it falls below a flow: whichever
        // side runs second sees the other, so a loss held by the last flow is never lost; the barrier keeps the write ahead
        // of the read.
        _lossPending = true;
        Interlocked.MemoryBarrier();
        if (Volatile.Read(ref _questionFlows) > 0)
        {
            StartReloadResync(startResync);
            return Task.CompletedTask;
        }

        _lossPending = false;
        return SwitchAfterGuardAsync(outcome => ApplyReloadAnswerAsync(outcome, startResync));
    }

    // Ends a question flow: the count falling below a flow posts the judgement, which re-checks everything on the UI thread.
    private void EndQuestionFlow()
    {
        if (Interlocked.Decrement(ref _questionFlows) > 0)
        {
            return;
        }

        if (_lossPending)
        {
            _services.Post(JudgeLoss);
        }
    }

    // On the UI thread: a loss held while question flows ran is judged against the newest list, unless the list has the
    // ARTCC again, the user declined its loss, another guard is pending, or the browser was disposed.
    private void JudgeLoss()
    {
        if (_disposed || !_lossPending || (Volatile.Read(ref _questionFlows) > 0))
        {
            return;
        }

        if ((_switchGuard is not null) || (_artcc is not { } shown))
        {
            return;
        }

        _lossPending = false;
        if (Artccs.Contains(shown) || (DeclinedLossInEffect() is not null))
        {
            return;
        }

        ArtccSwitch = SwitchAfterGuardAsync(outcome => ApplyReloadAnswerAsync(outcome, startResync: false));
    }

    // One question flow: disposing it ends the flow, and the first dispose wins.
    private sealed class QuestionFlow(ScenarioBrowserViewModel browser) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                browser.EndQuestionFlow();
            }
        }
    }

    // On the UI thread: the lost-ARTCC guard's answer against the newest list. A refusal keeps the shown ARTCC listed and
    // its resync running; an acceptance switches away only while the newest list still lacks it.
    private Task ApplyReloadAnswerAsync(GuardOutcome outcome, bool startResync)
    {
        if (_disposed || (_artcc is not { } shown))
        {
            _discardConsent = null;
            return Task.CompletedTask;
        }

        if (outcome != GuardOutcome.Allowed)
        {
            _discardConsent = null;
            RememberDecline(outcome, shown);
            KeepArtccListed(shown);
            StartReloadResync(startResync);
            return Task.CompletedTask;
        }

        if (Artccs.Contains(shown))
        {
            _discardConsent = null;
            StartReloadResync(startResync);
            return Task.CompletedTask;
        }

        if (CommitDiscardConsent(answer => ApplyReloadAnswerAsync(answer, startResync)) is { } instead)
        {
            return instead;
        }

        string? target = DefaultArtcc(Artccs);
        if (target is null)
        {
            SwitchToNone();
            ArtccSwitch = Task.CompletedTask;
            return Task.CompletedTask;
        }

        ArtccSwitch = SwitchToAsync(target);
        return ArtccSwitch;
    }

    // A loss the user declined while the newest list still lacks the ARTCC is remembered; a guard that failed to answer
    // refuses without being a decline, and a list that lists the ARTCC again makes the decline moot.
    private void RememberDecline(GuardOutcome outcome, string shown)
    {
        if ((outcome == GuardOutcome.Declined) && !Artccs.Contains(shown))
        {
            _declinedLoss = shown;
        }
    }

    // On the UI thread: the shown ARTCC was declined a switch away, so it stays listed, at its sorted place, until the
    // user leaves it.
    private void KeepArtccListed(string artcc)
    {
        if (Artccs.Contains(artcc))
        {
            return;
        }

        List<string> ids = [.. Artccs];
        int index = ids.Count(id => StringComparer.OrdinalIgnoreCase.Compare(id, artcc) <= 0);
        ids.Insert(index, artcc);
        Artccs = ids;
    }

    // On the UI thread: a read that lists the declined ARTCC forgets the decline, so a later loss asks again.
    private void ClearDeclinedLossWhenListed(IReadOnlyList<string> ids)
    {
        if ((_declinedLoss is { } declined) && ids.Contains(declined))
        {
            _declinedLoss = null;
        }
    }

    // On the UI thread: a read that lists the shown ARTCC again has nothing left to judge.
    private void ClearLossPendingWhenListed(IReadOnlyList<string> ids)
    {
        if ((_artcc is { } shown) && ids.Contains(shown))
        {
            _lossPending = false;
        }
    }

    // The ARTCC whose loss the user declined, while it is shown and the newest list still lacks it.
    private string? DeclinedLossInEffect() =>
        ((_declinedLoss is { } declined) && (_artcc is { } shown) && string.Equals(declined, shown, StringComparison.Ordinal)) ? declined : null;

    private void StartReloadResync(bool startResync)
    {
        if (startResync)
        {
            _ = StartResync();
        }
    }

    // On the UI thread: nothing is shown any more; the shown ARTCC's runs are cancelled and its rows dropped.
    private void SwitchToNone()
    {
        CancellationTokenSource old = _runCts;
        _runCts = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
        Interlocked.Increment(ref _resyncSeq);
        _artcc = null;
        _declinedLoss = null;
        _lossPending = false;
        _discardConsent = null;
        ClearArtccState();
        ShowNoArtcc(_listEmptyText);
    }

    // On the UI thread: the one line the status line and the empty states show when no ARTCC is shown.
    private void ShowNoArtcc(string text)
    {
        EmptyStateText = text;
        StatusText = text;
    }

    // The cause's one line: a read that threw, a hub call that failed, the server's empty list, or nothing known.
    private static string EmptyStateTextFor(EditableArtccs? access, string? failure)
    {
        if (failure is not null)
        {
            return ArtccListUnavailablePrefix + failure;
        }

        if (access?.ServerFailure is { } serverFailure)
        {
            return ArtccListUnavailablePrefix + serverFailure;
        }

        return ((access?.Origin == ArtccListOrigin.Server) || (access?.Origin == ArtccListOrigin.Cache)) ? NoServerArtccsText : OfflineNoArtccText;
    }

    private string? DefaultArtcc(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return null;
        }

        string settings = _services.Preferences.ArtccId;
        string? last = _services.Preferences.ScenarioEditorLastArtcc;
        if (ids.Contains(settings))
        {
            return settings;
        }

        return ((last is not null) && ids.Contains(last)) ? last : ids[0];
    }

    private void RequestArtcc(string? value)
    {
        if (_disposed || (value is null) || (value == _artcc) || !Artccs.Contains(value))
        {
            return;
        }

        if (_switchGuard is not null)
        {
            OnPropertyChanged(nameof(SelectedArtcc));
            return;
        }

        ArtccSwitch = SwitchAfterGuardAsync(outcome => SwitchIfAllowed(value, outcome));
    }

    // On the UI thread: an accepted pick switches only while the newest list still has it, else it resolves against the
    // newest list without asking again; a declined or failed pick keeps the shown ARTCC shown, as a declined guard does.
    private Task SwitchIfAllowed(string value, GuardOutcome outcome)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        if (outcome != GuardOutcome.Allowed)
        {
            _discardConsent = null;
            OnPropertyChanged(nameof(SelectedArtcc));
            return KeepShownArtccAsync(outcome == GuardOutcome.Declined);
        }

        if ((value != _artcc) && Artccs.Contains(value))
        {
            if (CommitDiscardConsent(answer => SwitchIfAllowed(value, answer)) is { } instead)
            {
                return instead;
            }

            _services.Preferences.SetScenarioEditorLastArtcc(value);
            return SwitchToAsync(value);
        }

        OnPropertyChanged(nameof(SelectedArtcc));
        return ApplyReloadAnswerAsync(GuardOutcome.Allowed, startResync: false);
    }

    // On the UI thread: a declined or failed pick leaves the shown ARTCC shown, its loss remembered only when the user
    // declined, listed at its sorted place when a re-read dropped it.
    private Task KeepShownArtccAsync(bool remember)
    {
        if ((_artcc is { } shown) && !Artccs.Contains(shown))
        {
            if (remember)
            {
                _declinedLoss = shown;
            }

            KeepArtccListed(shown);
        }

        return Task.CompletedTask;
    }

    // On the UI thread, at a switch's commit, in the turn that switches: the Discard the leave question recorded discards
    // the copy only while it still covers the open session (the same session, no edit since). Null to go on with the
    // switch; else what replaces it: the guard asked again when the consent no longer covers, or the answer applied as
    // declined when nothing was discarded and the copy is still open.
    private Task? CommitDiscardConsent(Func<GuardOutcome, Task> apply)
    {
        UnsavedOpenCopy? consent = _discardConsent;
        _discardConsent = null;
        return consent?.DiscardIfCovered() switch
        {
            null or LeaveStep.Left => null,
            LeaveStep.Changed => SwitchAfterGuardAsync(apply),
            _ => apply(GuardOutcome.Declined),
        };
    }

    // The switch guard's answer: the user allowed the switch, declined it, or the question failed to answer.
    private enum GuardOutcome
    {
        Allowed,
        Declined,
        Failed,
    }

    // On the UI thread: asks the switch guard and runs the apply action with its answer; a failed guard refuses as a
    // declined one does, and a disposed browser runs nothing. While a guard is pending, callers ask nothing more.
    private Task SwitchAfterGuardAsync(Func<GuardOutcome, Task> apply)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        Task<bool> guard = CanSwitchArtccAsync();
        if (guard.IsCompleted)
        {
            if (guard.Exception is { } failure)
            {
                LogFailure(failure.GetBaseException(), "asking before the ARTCC switch");
            }

            return apply(OutcomeOf(guard));
        }

        _switchGuard = guard;
        return AwaitGuardAsync(apply, guard);
    }

    // A completed guard's answer: allowed, declined, or failed when it faulted or was cancelled.
    private static GuardOutcome OutcomeOf(Task<bool> guard) =>
        guard.IsCompletedSuccessfully ? ((guard.Result) ? GuardOutcome.Allowed : GuardOutcome.Declined) : GuardOutcome.Failed;

    // A guard that asks the user: its answer is applied through the post, and a failed guard refuses the switch.
    private async Task AwaitGuardAsync(Func<GuardOutcome, Task> apply, Task<bool> guard)
    {
        GuardOutcome outcome;
        try
        {
            outcome = (await guard.ConfigureAwait(false)) ? GuardOutcome.Allowed : GuardOutcome.Declined;
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking before the ARTCC switch");
            outcome = GuardOutcome.Failed;
        }

        Task applied = Task.CompletedTask;
        await OnUiAsync(() =>
            {
                _switchGuard = null;
                applied = apply(outcome);
            })
            .ConfigureAwait(false);
        await applied.ConfigureAwait(false);
    }

    // On the UI thread: cancels and disposes the old ARTCC's run, empties the lists, then loads the new ARTCC and starts
    // its resync unless another switch or Dispose came first.
    private async Task SwitchToAsync(string artcc)
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource old = _runCts;
        _runCts = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
        CancellationToken ct = _runCts.Token;
        Interlocked.Increment(ref _resyncSeq);
        _artcc = artcc;
        _declinedLoss = null;
        _lossPending = false;
        _discardConsent = null;
        ClearArtccState();
        await ReloadAsync(artcc, null, null).ConfigureAwait(false);
        await OnUiAsync(() =>
            {
                if (!_disposed && !ct.IsCancellationRequested)
                {
                    _ = StartResync();
                }
            })
            .ConfigureAwait(false);
    }

    private void ClearArtccState()
    {
        _pendingSelection = null;
        _pendingStatus = null;
        IsResyncRunning = false;
        _eventNotices.Clear();
        lock (_noticeGate)
        {
            _noticeKinds.Clear();
        }

        _storeProblems = [];
        SelectAllFacilities();
        LocalRows.Clear();
        ServerRows.Clear();
        SelectedLocalRow = null;
        SelectedServerRow = null;
        RebuildFilter(LocalFilter);
        RebuildFilter(ServerFilter);
        RebuildNotices();
        NotifyArtccState();
    }

    // Both tabs' filters go back to All, without rebuilding them from the rows about to be dropped.
    private void SelectAllFacilities()
    {
        _rebuildingFilters = true;
        try
        {
            SelectedLocalFacility = AllFacilities;
            SelectedServerFacility = AllFacilities;
        }
        finally
        {
            _rebuildingFilters = false;
        }
    }

    private void NotifyArtccState()
    {
        OnPropertyChanged(nameof(SelectedArtcc));
        OnPropertyChanged(nameof(HasArtcc));
        OnPropertyChanged(nameof(ArtccLabelText));
        NotifyCommands();
    }

    // Reads the ARTCC's rows off the UI thread and applies them through the post, unless a later load or a switch came first.
    private async Task ReloadAsync(string artcc, RowSelection? select, Func<string?>? status)
    {
        int seq = Interlocked.Increment(ref _loadSeq);
        LocalScenarioStore store = _services.Store;
        ScenarioBrowserSnapshot snapshot = await Task.Run(() => ScenarioBrowserRows.Read(store, artcc)).ConfigureAwait(false);
        await OnUiAsync(() => ApplySnapshot(seq, snapshot, select, status)).ConfigureAwait(false);
    }

    // A stale load's rows are dropped; its selection still lands on the newer rows, or on the next load's. The command's
    // status line, when it gives one, is written once the rows are in.
    private void ApplySnapshot(int seq, ScenarioBrowserSnapshot snapshot, RowSelection? select, Func<string?>? status)
    {
        if (_disposed || (snapshot.ArtccId != _artcc))
        {
            return;
        }

        select = FollowOpenCopy(select, snapshot.ArtccId);
        if (seq != Volatile.Read(ref _loadSeq))
        {
            if ((select is not null) && !TrySelect(select))
            {
                _pendingSelection = select;
            }

            // A newer load's rows are already in, so its status shows now; else it waits for them.
            if (_appliedSeq > seq)
            {
                ShowStatus(status);
            }
            else
            {
                _pendingStatus = status ?? _pendingStatus;
            }

            return;
        }

        _appliedSeq = seq;
        Func<string?>? pending = _pendingStatus;
        _pendingStatus = null;
        ApplyRows(snapshot, select ?? _pendingSelection);
        ShowStatus(pending);
        ShowStatus(status);
    }

    private void ShowStatus(Func<string?>? status)
    {
        if (status?.Invoke() is { } line)
        {
            StatusText = line;
        }
    }

    // A local row's name, or the id when the rows do not list it.
    internal string LocalNameOf(string id) => LocalRows.FirstOrDefault(r => r.Id == id)?.Name ?? id;

    private void ApplyRows(ScenarioBrowserSnapshot snapshot, RowSelection? select)
    {
        string? localId = SelectedLocalRow?.Id;
        string? serverId = SelectedServerRow?.Id;
        Replace(LocalRows, snapshot.Local);
        Replace(ServerRows, snapshot.Server);
        RebuildFilter(LocalFilter);
        RebuildFilter(ServerFilter);
        SelectedLocalRow = VisibleLocalRows.FirstOrDefault(r => r.Id == localId);
        SelectedServerRow = VisibleServerRows.FirstOrDefault(r => r.Id == serverId);
        _pendingSelection = null;
        if (select is not null)
        {
            TrySelect(select);
        }

        _storeProblems = snapshot.Problems;
        RebuildNotices();
    }

    private bool TrySelect(RowSelection select)
    {
        bool local = select.Tab == ScenarioBrowserTab.Local;
        ScenarioBrowserRowViewModel? row = (local ? LocalRows : ServerRows).FirstOrDefault(r => r.Id == select.Id);
        if (row is null)
        {
            return false;
        }

        // A filter that hides the row would drop the selection the view pushes back, so its tab shows every row first.
        if (local)
        {
            if (!VisibleLocalRows.Contains(row))
            {
                SelectedLocalFacility = AllFacilities;
            }

            SelectedLocalRow = row;
        }
        else
        {
            if (!VisibleServerRows.Contains(row))
            {
                SelectedServerFacility = AllFacilities;
            }

            SelectedServerRow = row;
        }

        SelectedTab = select.Tab;
        return true;
    }

    // One tab's filter members, so both tabs rebuild through the one helper below.
    private readonly record struct TabFilter(
        ObservableCollection<string> Options,
        ObservableCollection<ScenarioBrowserRowViewModel> Rows,
        ObservableCollection<ScenarioBrowserRowViewModel> Visible,
        Func<string?> SelectedFacility,
        Action<string?> SetFacility,
        Func<ScenarioBrowserRowViewModel?> SelectedRow,
        Action<ScenarioBrowserRowViewModel?> SetRow
    );

    private TabFilter LocalFilter =>
        new(
            LocalFacilities,
            LocalRows,
            VisibleLocalRows,
            () => SelectedLocalFacility,
            value => SelectedLocalFacility = value,
            () => SelectedLocalRow,
            value => SelectedLocalRow = value
        );

    private TabFilter ServerFilter =>
        new(
            ServerFacilities,
            ServerRows,
            VisibleServerRows,
            () => SelectedServerFacility,
            value => SelectedServerFacility = value,
            () => SelectedServerRow,
            value => SelectedServerRow = value
        );

    // One tab's filter over its full rows: the options, the chosen facility when that facility is gone, the rows it
    // shows, and the selection when its row is hidden.
    private void RebuildFilter(TabFilter tab)
    {
        _rebuildingFilters = true;
        try
        {
            // Decided before the options change: removing the option the combo has selected makes the view write null
            // over the chosen facility, which would read as "All" and leave the combo blank.
            List<string> present = [.. tab.Rows.Select(r => r.Facility).Distinct().OrderBy(f => f, StringComparer.OrdinalIgnoreCase)];
            string? chosen = tab.SelectedFacility();
            if ((chosen is not null) && (chosen != AllFacilities) && !present.Contains(chosen))
            {
                tab.SetFacility(AllFacilities);
            }

            UpdateFacilityOptions(tab.Options, present);
            if (tab.SelectedFacility() is null)
            {
                tab.SetFacility(AllFacilities);
            }

            string facility = tab.SelectedFacility() ?? AllFacilities;
            ScenarioBrowserRowViewModel? selected = tab.SelectedRow();
            Replace(tab.Visible, [.. tab.Rows.Where(r => IsShown(r, facility))]);
            tab.SetRow(((selected is not null) && tab.Visible.Contains(selected)) ? selected : null);
        }
        finally
        {
            _rebuildingFilters = false;
        }
    }

    // The filter's options, updated in place so a chosen value that survives never leaves the combo's items: "All" stays
    // first, a facility no row has any more leaves, and a new one arrives at its sorted place.
    private static void UpdateFacilityOptions(ObservableCollection<string> options, List<string> present)
    {
        for (int i = options.Count - 1; i >= 1; i--)
        {
            if (!present.Contains(options[i]))
            {
                options.RemoveAt(i);
            }
        }

        foreach (string facility in present.Where(f => !options.Contains(f)))
        {
            int index = options.Skip(1).Count(f => StringComparer.OrdinalIgnoreCase.Compare(f, facility) <= 0) + 1;
            options.Insert(index, facility);
        }
    }

    // Whether the facility shows the row: every row for "All", else the row's own facility.
    private static bool IsShown(ScenarioBrowserRowViewModel row, string facility) => (facility == AllFacilities) || (row.Facility == facility);

    private static void Replace(ObservableCollection<ScenarioBrowserRowViewModel> rows, IReadOnlyList<ScenarioBrowserRowViewModel> fresh)
    {
        rows.Clear();
        foreach (ScenarioBrowserRowViewModel row in fresh)
        {
            rows.Add(row);
        }
    }

    // On the UI thread: re-reads the rows (another tool may have written copies since the last load), then asks one
    // question, the combined one when the open copy has unsaved edits, else the unexported one when copies are marked;
    // with neither it answers true at once. A failed re-read answers Cancel, with a notice. The question flow is held
    // from here to the answer, its saves and its export included.
    private async Task<bool> AskBeforeLeaving(UnexportedChangesContext context)
    {
        using IDisposable flow = BeginQuestionFlow();
        Task settled = SaveSettled();
        if (!settled.IsCompleted)
        {
            await settled;
        }

        return await AskBeforeLeavingNow(context);
    }

    private Task<bool> AskBeforeLeavingNow(UnexportedChangesContext context)
    {
        if (_disposed)
        {
            return Task.FromResult(true);
        }

        if (!TryRereadRows())
        {
            return Task.FromResult(false);
        }

        ScenarioBrowserRowViewModel[] marked = MarkedRows();
        if (UnsavedCopy() is { } open)
        {
            return AskUnsavedAndUnexportedAsync(open, ListedWith(open, marked), context);
        }

        return ((marked.Length == 0) || (_artcc is not { } artcc)) ? Task.FromResult(true) : AskUnexportedAsync(artcc, marked, context);
    }

    // On the UI thread: false, with a notice, when the shown ARTCC's rows cannot be re-read.
    private bool TryRereadRows()
    {
        if (_artcc is not { } artcc)
        {
            return true;
        }

        try
        {
            ApplySnapshot(Interlocked.Increment(ref _loadSeq), ScenarioBrowserRows.Read(_services.Store, artcc), null, null);
            return true;
        }
        catch (Exception ex)
        {
            LogFailure(ex, "re-reading the rows before asking about unexported changes");
            AddNotice($"Could not check for unexported changes: {ex.Message}");
            return false;
        }
    }

    // The marked copies' saved names with the open copy among them in row order under its edited name (saving leaves it
    // unexported), or last when it has no row shown.
    private string[] ListedWith(UnsavedOpenCopy open, ScenarioBrowserRowViewModel[] marked)
    {
        bool shown = open.ArtccId == _artcc;
        bool IsOpenRow(ScenarioBrowserRowViewModel r) => shown && (r.Id == open.Id) && !r.IsCorrupt;
        string[] names = [.. LocalRows.Where(r => marked.Contains(r) || IsOpenRow(r)).Select(r => IsOpenRow(r) ? open.Name : r.Name)];
        return FirstNames(LocalRows.Any(IsOpenRow) ? names : [.. names, open.Name]);
    }

    // Plain awaits: the answer is acted on in the caller's context, the UI thread, where the editor saves or discards. An
    // answer whose copy changed under it (an import reloaded it, a delete closed it) is judged again over what is open
    // now, keeping the answer's export choice: nothing unsaved leaves (exporting the marked copies first for Save and
    // export all), a copy unsaved now asks the question again. Cancel and a prompt that fails stay.
    private async Task<bool> AskUnsavedAndUnexportedAsync(UnsavedOpenCopy open, string[] names, UnexportedChangesContext context)
    {
        UnsavedOpenCopy asked = open;
        string[] listed = names;
        while (true)
        {
            UnsavedAndUnexportedChoice choice = await AskCombinedChoiceAsync(asked, listed, context);
            LeaveStep step = await ActOnCombinedChoiceAsync(asked, choice, context);
            if (step != LeaveStep.Changed)
            {
                return step == LeaveStep.Left;
            }

            OpenNow now = await JudgeOpenNowAsync();
            if (!now.Read)
            {
                return false;
            }

            if (now.Open is not { } next)
            {
                return (choice != UnsavedAndUnexportedChoice.SaveAndExportAll) || await ExportBeforeLeavingAsync(now.Jobs);
            }

            asked = next;
            listed = now.Names;
        }
    }

    // A prompt that fails answers Cancel, with a notice.
    private async Task<UnsavedAndUnexportedChoice> AskCombinedChoiceAsync(UnsavedOpenCopy open, string[] names, UnexportedChangesContext context)
    {
        try
        {
            return await _services.Prompts.AskUnsavedAndUnexportedAsync(open.Name, names, context);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking about unsaved and unexported changes");
            AddNotice($"Could not check for unexported changes: {ex.Message}");
            return UnsavedAndUnexportedChoice.Cancel;
        }
    }

    // The answer acted on: Left to go on, Stayed to stay, Changed when the copy asked about is no longer the open one.
    private async Task<LeaveStep> ActOnCombinedChoiceAsync(UnsavedOpenCopy open, UnsavedAndUnexportedChoice choice, UnexportedChangesContext context)
    {
        return choice switch
        {
            UnsavedAndUnexportedChoice.DiscardAndLeave => DiscardOrConsent(open, context),
            UnsavedAndUnexportedChoice.SaveAndLeave => await open.SaveAsync(),
            UnsavedAndUnexportedChoice.SaveAndExportAll => await SaveThenExportAllAsync(open),
            _ => LeaveStep.Stayed,
        };
    }

    // Save and export all: the export runs once the open copy is saved and still the one open.
    private async Task<LeaveStep> SaveThenExportAllAsync(UnsavedOpenCopy open)
    {
        LeaveStep saved = await open.SaveAsync();
        if (saved != LeaveStep.Left)
        {
            return saved;
        }

        return (await ExportAllAfterSaveAsync(open)) ? LeaveStep.Left : LeaveStep.Stayed;
    }

    // A close discards at the answer. A switch only records the consent, which its commit acts on (CommitDiscardConsent);
    // a copy with nothing unsaved any more needs none, and the switch goes on.
    private LeaveStep DiscardOrConsent(UnsavedOpenCopy open, UnexportedChangesContext context)
    {
        if (context != UnexportedChangesContext.SwitchArtcc)
        {
            return open.Discard();
        }

        _discardConsent = (UnsavedCopy() is null) ? null : open;
        return LeaveStep.Left;
    }

    // On the UI thread: the rows re-read and what is open now, with the marked copies as full exports.
    private async Task<OpenNow> JudgeOpenNowAsync()
    {
        var now = new OpenNow(false, null, [], []);
        await OnUiAsync(() =>
            {
                if (!TryRereadRows())
                {
                    return;
                }

                ScenarioBrowserRowViewModel[] marked = MarkedRows();
                UnsavedOpenCopy? open = UnsavedCopy();
                ExportJob[] jobs = (_artcc is { } artcc) ? FullJobs(artcc, marked) : [];
                now = new OpenNow(true, open, (open is null) ? [] : ListedWith(open, marked), jobs);
            })
            .ConfigureAwait(false);
        return now;
    }

    private async Task<bool> ExportBeforeLeavingAsync(ExportJob[] jobs) =>
        (jobs.Length == 0) || await ExportAllBeforeLeavingAsync(jobs).ConfigureAwait(false);

    // What a leave question's answer finds open once its copy changed: whether the rows were re-read, the open copy with
    // unsaved edits (null for none), the names the question would list with it, and the marked copies' exports.
    private sealed record OpenNow(bool Read, UnsavedOpenCopy? Open, string[] Names, ExportJob[] Jobs);

    // Save and export all, once the open copy is saved: the rows are re-read on the UI thread, then every marked copy of
    // the shown ARTCC and the open copy, wherever its ARTCC is, are exported.
    private async Task<bool> ExportAllAfterSaveAsync(UnsavedOpenCopy open)
    {
        bool read = false;
        ExportJob[] jobs = [];
        await OnUiAsync(() =>
            {
                read = TryRereadRows();
                jobs = JobsWith(open);
            })
            .ConfigureAwait(false);
        if (!read)
        {
            return false;
        }

        return (jobs.Length == 0) || await ExportAllBeforeLeavingAsync(jobs).ConfigureAwait(false);
    }

    // The shown ARTCC's marked copies as full exports, with the open copy added when it is not among them.
    private ExportJob[] JobsWith(UnsavedOpenCopy open)
    {
        ExportJob[] marked = (_artcc is { } artcc) ? FullJobs(artcc, MarkedRows()) : [];
        if (marked.Any(j => (j.Artcc == open.ArtccId) && (j.Row.Id == open.Id)))
        {
            return marked;
        }

        var row = new ScenarioBrowserRowViewModel
        {
            Id = open.Id,
            Name = open.Name,
            Kind = ScenarioRowKind.WorkingCopy,
        };
        return [.. marked, new ExportJob(open.ArtccId, row, ExportKind.Full, null)];
    }

    private async Task<bool> AskUnexportedAsync(string artcc, ScenarioBrowserRowViewModel[] marked, UnexportedChangesContext context)
    {
        UnexportedChangesChoice choice = await AskUnexportedChoiceAsync(FirstNames([.. marked.Select(r => r.Name)]), context).ConfigureAwait(false);
        return choice switch
        {
            UnexportedChangesChoice.Leave => true,
            UnexportedChangesChoice.ExportAll => await ExportAllBeforeLeavingAsync(FullJobs(artcc, marked)).ConfigureAwait(false),
            _ => false,
        };
    }

    // A prompt that fails answers Cancel, with a notice.
    private async Task<UnexportedChangesChoice> AskUnexportedChoiceAsync(string[] names, UnexportedChangesContext context)
    {
        try
        {
            return await _services.Prompts.AskUnexportedChangesAsync(names, context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "asking about unexported changes");
            await OnUiAsync(() => AddNotice($"Could not check for unexported changes: {ex.Message}")).ConfigureAwait(false);
            return UnexportedChangesChoice.Cancel;
        }
    }

    private static string[] FirstNames(string[] names) =>
        (names.Length <= UnexportedNamesShown) ? names : [.. names.Take(UnexportedNamesShown), $"and {names.Length - UnexportedNamesShown} more"];

    // Runs the action through the post seam and finishes when it has run.
    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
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

    // Starts the asynchronous UI work (a prompt, a room load) through the post seam and finishes with its result.
    private Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
        {
            try
            {
                work().ContinueWith(t => Complete(done, t), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    private static void Complete<T>(TaskCompletionSource<T> done, Task<T> finished)
    {
        if (finished.IsFaulted)
        {
            done.SetException(finished.Exception!.InnerExceptions);
        }
        else if (finished.IsCanceled)
        {
            done.SetCanceled();
        }
        else
        {
            done.SetResult(finished.Result);
        }
    }

    // On the UI thread. A notice of a command run counts toward that run and is cleared with its kind; one with no run is
    // the refresh's (or untagged), which the next refresh clears.
    private void AddNotice(NoticeRun? run, string text)
    {
        if (run is not null)
        {
            lock (_noticeGate)
            {
                run.Raised++;
                _noticeKinds[text] = run.Kind;
            }
        }

        _eventNotices.Add(text);
        RebuildNotices();
    }

    // On the UI thread: a notice raised outside a command run.
    private void AddNotice(string text) => AddNotice(null, text);

    // Ends a command run; a run that succeeded and raised no notice clears the earlier notices of its kind on the UI thread.
    private async Task EndNoticesAsync(NoticeRun run, bool succeeded)
    {
        bool clear;
        lock (_noticeGate)
        {
            clear = succeeded && (run.Raised == 0) && _noticeKinds.ContainsValue(run.Kind);
        }

        if (clear)
        {
            await OnUiAsync(() => ClearNotices(run.Kind)).ConfigureAwait(false);
        }
    }

    // On the UI thread: removes the event notices of a command kind, or with null the refresh's and the untagged ones.
    private void ClearNotices(string? kind)
    {
        lock (_noticeGate)
        {
            _eventNotices.RemoveAll(n => _noticeKinds.TryGetValue(n, out string? owner) ? (owner == kind) : (kind is null));
            foreach (string text in _noticeKinds.Where(p => p.Value == kind).Select(p => p.Key).ToList())
            {
                _noticeKinds.Remove(text);
            }
        }

        RebuildNotices();
    }

    // Runs a command as a run of its kind, handing the run to the command so its notices name it; the command says whether
    // it succeeded.
    private async Task RunNoticedAsync(string kind, Func<NoticeRun, Task<bool>> command)
    {
        var run = new NoticeRun(kind);
        bool succeeded = false;
        try
        {
            succeeded = await command(run).ConfigureAwait(false);
        }
        finally
        {
            await EndNoticesAsync(run, succeeded).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Selects the row of the working copy the editor has open again; the editor calls it on the UI thread when an open
    /// it was asked for did not happen, so the list does not stay on a copy the editor does not show.
    /// </summary>
    /// <returns>True when the open copy's row was selected.</returns>
    public bool SelectOpenCopy() =>
        (_artcc is { } artcc) && (OpenCopyId(artcc) is { } id) && TrySelect(new RowSelection(ScenarioBrowserTab.Local, id, FollowEditor: false));

    private void RebuildNotices()
    {
        Notices.Clear();
        foreach (string notice in _eventNotices.Concat(_storeProblems).Distinct(StringComparer.Ordinal))
        {
            Notices.Add(notice);
        }
    }

    private bool IsCurrentResync(int seq) => !_disposed && (seq == Volatile.Read(ref _resyncSeq));

    private static void LogFailure(Exception ex, string what) => Log.ScenarioBrowserFailed(ex, what);

    // A command run: its kind and how many notices it raised (guarded by _noticeGate).
    private class NoticeRun(string kind)
    {
        public string Kind { get; } = kind;

        public int Raised { get; set; }
    }

    // A selection that follows the editor: the open copy's row when the editor has one open in the ARTCC, else the one asked.
    private RowSelection? FollowOpenCopy(RowSelection? select, string artcc) =>
        ((select is { FollowEditor: true }) && (OpenCopyId(artcc) is { } open))
            ? new RowSelection(ScenarioBrowserTab.Local, open, FollowEditor: false)
            : select;

    // The row to select after a reload: its tab and id; with FollowEditor, the editor's open copy instead when it has one.
    private sealed record RowSelection(ScenarioBrowserTab Tab, string Id, bool FollowEditor);
}

/// <summary>A working copy the browser deleted.</summary>
/// <param name="artccId">The ARTCC whose folder held it.</param>
/// <param name="id">The deleted copy's id.</param>
public sealed class ScenarioWorkingCopyDeletedEventArgs(string artccId, string id) : EventArgs
{
    /// <summary>Gets the ARTCC whose folder held the copy.</summary>
    public string ArtccId { get; } = artccId;

    /// <summary>Gets the deleted copy's id.</summary>
    public string Id { get; } = id;
}

/// <summary>A working copy whose text an import replaced.</summary>
/// <param name="artccId">The ARTCC whose folder holds it.</param>
/// <param name="id">The replaced copy's id.</param>
public sealed class ScenarioWorkingCopyReplacedEventArgs(string artccId, string id) : EventArgs
{
    /// <summary>Gets the ARTCC whose folder holds the copy.</summary>
    public string ArtccId { get; } = artccId;

    /// <summary>Gets the replaced copy's id.</summary>
    public string Id { get; } = id;
}

/// <summary>The open working copy with unsaved edits, as the editor holds it, and what saving or discarding it does.</summary>
/// <param name="ArtccId">The ARTCC whose folder holds it.</param>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name as edited, which the question names.</param>
/// <param name="SaveAsync">
/// Saves it: Left once saved and still the copy open, Stayed when nothing was written and it is still open, Changed when
/// another session is open now, written or not.
/// </param>
/// <param name="Discard">Closes it without saving, at a close's answer: Changed when another session is open now.</param>
/// <param name="DiscardIfCovered">
/// What a switch's commit runs for the Discard answer: closes it without saving only while it is the same session with no
/// edit made since it was read, else Changed.
/// </param>
public sealed record UnsavedOpenCopy(
    string ArtccId,
    string Id,
    string Name,
    Func<Task<LeaveStep>> SaveAsync,
    Func<LeaveStep> Discard,
    Func<LeaveStep> DiscardIfCovered
);

/// <summary>Where an open copy's action, taken for a leave question's answer, left the leave.</summary>
public enum LeaveStep
{
    /// <summary>Done: the leave goes on.</summary>
    Left,

    /// <summary>Nothing done and the copy asked about is still open: the leave stays.</summary>
    Stayed,

    /// <summary>
    /// The copy asked about is no longer the one open, or was edited since the question (an import reloaded it, a delete
    /// closed it): what is open now is judged again.
    /// </summary>
    Changed,
}

internal static partial class ScenarioBrowserViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario browser: {What} failed")]
    internal static partial void ScenarioBrowserFailed(this ILogger logger, Exception ex, string what);
}
