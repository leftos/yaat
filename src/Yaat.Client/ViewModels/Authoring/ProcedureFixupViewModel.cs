using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What Procedure fixup works over: one ARTCC's store, the copy open in the editor, navdata and the UI thread.</summary>
public sealed record ProcedureFixupContext
{
    /// <summary>Gets the store whose working copies are analysed and written.</summary>
    public required LocalScenarioStore Store { get; init; }

    /// <summary>Gets the ARTCC analysed.</summary>
    public required string ArtccId { get; init; }

    /// <summary>Gets the id of the ARTCC's copy open in the editor; null when none is.</summary>
    public required Func<string?> OpenCopyId { get; init; }

    /// <summary>Gets a snapshot of the ARTCC's open copy, unsaved edits included; null when none is open.</summary>
    public required Func<Scenario?> OpenCopyScenario { get; init; }

    /// <summary>Gets the ARTCC's open copy's current document text, unsaved edits included; null when none is open.</summary>
    public required Func<string?> OpenCopyText { get; init; }

    /// <summary>Applies selected rows to the open copy as one unsaved undo step; returns the number of fields changed.</summary>
    public required Func<IReadOnlyCollection<ProcedureFixupRow>, int> ApplyToOpenCopy { get; init; }

    /// <summary>Gets the loaded navdata the analysis needs; null when it is not loaded.</summary>
    public required Func<NavigationDatabase?> Navigation { get; init; }

    /// <summary>Runs an action on the UI thread.</summary>
    public required Action<Action> Post { get; init; }

    /// <summary>
    /// Gets what runs once Fix selected wrote working copies to the store (ARTCC scope), so the editor reads again a copy
    /// whose open read was in flight.
    /// </summary>
    public required Action CopiesWritten { get; init; }
}

/// <summary>
/// Procedure fixup over this scenario or every working copy of one ARTCC: one reviewable list of out-of-date SIDs and STARs,
/// grouped by scenario then aircraft, worked out off the UI thread; AUTO renames come ticked, SUGGEST substitutions
/// unticked, LIST and REFUSE rows read-only with their reason. Nothing changes until Fix selected, which writes the closed
/// copies' ticked rows and applies the open copy's as one unsaved undo step in the editor.
/// </summary>
public sealed partial class ProcedureFixupViewModel : ObservableObject, IDisposable
{
    /// <summary>The scope of the copy open in the editor.</summary>
    public const string ThisScenarioText = "This scenario";

    /// <summary>The status of an analysis that found nothing out of date.</summary>
    public const string NothingFoundText = "No out-of-date SIDs or STARs found.";

    /// <summary>The status of a "This scenario" analysis with no copy open.</summary>
    public const string NoOpenCopyText = "No scenario of this ARTCC is open in the editor.";

    /// <summary>The badge of the copy open in the editor.</summary>
    public const string OpenCopyBadgeText = "open in the editor: changed there, not saved";

    /// <summary>The result of a copy written to disk.</summary>
    public const string WrittenText = "written";

    /// <summary>The result of the open copy's rows applied in the editor.</summary>
    public const string FixedInEditorText = "fixed in the editor, unsaved";

    /// <summary>The result of the open copy's rows when none of them still applies.</summary>
    public const string NothingAppliedText = "unchanged: none of its fixes still applies";

    /// <summary>The result of the open copy's rows when it was edited after the analysis.</summary>
    public const string ChangedSinceAnalysisText = "changed since the analysis; refresh and fix again";

    /// <summary>The result of rows of a copy that is no longer open in the editor.</summary>
    public const string NoLongerOpenText = "unchanged: no longer open in the editor; refresh and fix again";

    private static readonly ILogger Log = AppLog.CreateLogger<ProcedureFixupViewModel>();

    private readonly ProcedureFixupContext _context;
    private IReadOnlyList<string> _scopeOptions;
    private int _generation;

    // Set while StartAnalysis falls back to the whole ARTCC, which then starts the analysis itself.
    private bool _fallingBack;

    // The open copy the shown list analysed: its id and its document text then; null when none was open.
    private AnalysedCopy? _analysedOpenCopy;
    private bool _disposed;

    [ObservableProperty]
    private string? _scope;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FixSelectedCommand))]
    private bool _isBusy;

    /// <summary>Creates Procedure fixup over an ARTCC, scoped to the open copy when one of the ARTCC is open.</summary>
    /// <param name="context">What it works over.</param>
    public ProcedureFixupViewModel(ProcedureFixupContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _scopeOptions = BuildScopeOptions();
        _scope = (_context.OpenCopyId() is null) ? AllScopeText : ThisScenarioText;
    }

    /// <summary>Gets the ARTCC analysed.</summary>
    public string ArtccId => _context.ArtccId;

    /// <summary>Gets the window title.</summary>
    public string Title => $"Procedure fixup — {ArtccId}";

    /// <summary>Gets the whole-ARTCC scope's text.</summary>
    public string AllScopeText => $"All working copies in {ArtccId}";

    /// <summary>Gets the scopes: "This scenario" while a copy of the ARTCC is open, and the whole ARTCC.</summary>
    public IReadOnlyList<string> ScopeOptions => _scopeOptions;

    /// <summary>Gets whether the scope is the copy open in the editor.</summary>
    public bool IsThisScenario => string.Equals(Scope, ThisScenarioText, StringComparison.Ordinal);

    /// <summary>Gets the list's scenarios, each with its aircraft and their rows.</summary>
    public ObservableCollection<ProcedureFixupScenarioViewModel> Scenarios { get; } = [];

    /// <summary>Gets every row of the list, in scenario, aircraft and row order.</summary>
    public IEnumerable<ProcedureFixupRowViewModel> Rows => Scenarios.SelectMany(s => s.Aircraft).SelectMany(a => a.Rows);

    /// <summary>Gets the number of ticked rows.</summary>
    public int SelectedCount => Rows.Count(r => r.IsSelected);

    /// <summary>Gets the Fix selected button's text.</summary>
    public string FixSelectedText => $"Fix selected ({SelectedCount})";

    /// <summary>Gets the last Fix selected's result, one line per copy.</summary>
    public ObservableCollection<string> ResultLines { get; } = [];

    /// <summary>Gets the analysis last started; complete once its result is shown or dropped.</summary>
    public Task Analysis { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        UnhookRows();
    }

    /// <summary>
    /// Starts an analysis of the scope; one of "This scenario" with no copy open now falls back to the whole ARTCC. A result
    /// that arrives after a later analysis started or the window closed is dropped.
    /// </summary>
    public void StartAnalysis()
    {
        if (IsThisScenario && (_context.OpenCopyId() is null))
        {
            // Set, and notified, while the scope list still holds it, so the box never shows blank.
            _fallingBack = true;
            try
            {
                Scope = AllScopeText;
            }
            finally
            {
                _fallingBack = false;
            }
        }

        RefreshScopeOptions();
        Analysis = AnalyseAsync();
    }

    partial void OnScopeChanged(string? value)
    {
        if ((value is not null) && (!_fallingBack))
        {
            ResultLines.Clear();
            StartAnalysis();
        }
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        ResultLines.Clear();
        StartAnalysis();
        return Analysis;
    }

    // Reads the open copy here, analyses off the UI thread, then shows the result unless it is stale.
    private async Task AnalyseAsync()
    {
        int generation = ++_generation;
        var request = new AnalysisRequest(
            IsThisScenario,
            _context.OpenCopyId(),
            _context.OpenCopyScenario(),
            _context.OpenCopyText(),
            _context.Navigation()
        );
        IsBusy = true;
        AnalysisOutcome outcome;
        try
        {
            outcome = await Task.Run(() => Compute(request));
        }
        catch (Exception ex)
        {
            Log.ProcedureFixupAnalysisOfFailed(ex, ArtccId);
            outcome = new AnalysisOutcome([], AnalysedOf(request), ex.Message);
        }

        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(() =>
        {
            try
            {
                ShowIfCurrent(generation, outcome);
            }
            finally
            {
                shown.SetResult();
            }
        });
        await shown.Task;
    }

    private AnalysisOutcome Compute(AnalysisRequest request)
    {
        if (request.ThisScenario)
        {
            if ((request.OpenId is not { } id) || (request.OpenScenario is not { } scenario))
            {
                return new AnalysisOutcome([], null, NoOpenCopyText);
            }

            ProcedureFixupPlan plan = ProcedureFixup.Analyze(scenario, request.Navigation);
            return new AnalysisOutcome([new ProcedureFixupCopy(id, scenario.Name, plan, null)], AnalysedOf(request), null);
        }

        var open = new Dictionary<string, Scenario>(StringComparer.Ordinal);
        if ((request.OpenId is { } openId) && (request.OpenScenario is { } openScenario))
        {
            open[openId] = openScenario;
        }

        ProcedureFixupArtccPlan artcc = ProcedureFixup.AnalyzeArtcc(_context.Store, ArtccId, open, request.Navigation);
        return new AnalysisOutcome(artcc.Copies, AnalysedOf(request), null);
    }

    private static AnalysedCopy? AnalysedOf(AnalysisRequest request) =>
        ((request.OpenId is { } id) && (request.OpenText is { } text)) ? new AnalysedCopy(id, text) : null;

    private void ShowIfCurrent(int generation, AnalysisOutcome outcome)
    {
        if (IsStale(generation))
        {
            return;
        }

        IsBusy = false;
        UnhookRows();
        Scenarios.Clear();
        _analysedOpenCopy = outcome.OpenCopy;
        foreach (ProcedureFixupCopy copy in outcome.Copies)
        {
            bool isOpen = string.Equals(copy.CopyId, outcome.OpenCopy?.Id, StringComparison.Ordinal);
            if (ProcedureFixupScenarioViewModel.From(copy, isOpen) is { } scenario)
            {
                Scenarios.Add(scenario);
            }
        }

        HookRows();
        StatusText = outcome.Error ?? ((Scenarios.Count == 0) ? NothingFoundText : null);
        OnSelectionChanged();
    }

    // A result after a later analysis started or the window closed.
    private bool IsStale(int generation)
    {
        if ((!_disposed) && (generation == _generation))
        {
            return false;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ProcedureFixupOfAStaleAnalysis(ArtccId);
        }

        return true;
    }

    private void HookRows()
    {
        foreach (ProcedureFixupRowViewModel row in Rows)
        {
            row.PropertyChanged += OnRowChanged;
        }
    }

    private bool CanFix => (!IsBusy) && (SelectedCount > 0);

    // The closed copies' ticked rows are written (ARTCC scope only); the open copy's become one undo step in the editor.
    // Then the list is analysed again.
    [RelayCommand(CanExecute = nameof(CanFix))]
    private Task FixSelectedAsync()
    {
        var names = Scenarios.ToDictionary(s => s.CopyId, s => s.Name, StringComparer.Ordinal);
        var byCopy = Rows.Where(r => r.IsSelected)
            .GroupBy(r => r.CopyId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<ProcedureFixupRow>)[.. g.Select(r => r.Row)], StringComparer.Ordinal);
        string? openId = _context.OpenCopyId();
        ResultLines.Clear();
        if (IsThisScenario)
        {
            foreach ((string id, IReadOnlyCollection<ProcedureFixupRow> rows) in byCopy)
            {
                string text = string.Equals(id, openId, StringComparison.Ordinal) ? ApplyInEditor(rows) : NoLongerOpenText;
                ResultLines.Add($"{names.GetValueOrDefault(id, id)}: {text}");
            }
        }
        else
        {
            WriteArtcc(byCopy, openId, names);
        }

        StartAnalysis();
        return Analysis;
    }

    private void WriteArtcc(Dictionary<string, IReadOnlyCollection<ProcedureFixupRow>> byCopy, string? openId, Dictionary<string, string> names)
    {
        HashSet<string> openIds = (openId is null) ? [] : new HashSet<string>([openId], StringComparer.Ordinal);
        ProcedureFixupArtccResult result = ProcedureFixup.ApplyArtcc(_context.Store, ArtccId, byCopy, openIds);
        _context.CopiesWritten();
        foreach (ProcedureFixupCopyOutcome copy in result.Copies)
        {
            string text = openIds.Contains(copy.CopyId) ? ApplyInEditor(byCopy[copy.CopyId]) : WriteText(copy);
            ResultLines.Add($"{names.GetValueOrDefault(copy.CopyId, copy.CopyId)}: {text}");
        }
    }

    // Applies the rows in the editor when the copy open now is the one analysed, unedited since; refuses them otherwise.
    private string ApplyInEditor(IReadOnlyCollection<ProcedureFixupRow> rows)
    {
        if (!OpenCopyAsAnalysed())
        {
            return ChangedSinceAnalysisText;
        }

        return (_context.ApplyToOpenCopy(rows) > 0) ? FixedInEditorText : NothingAppliedText;
    }

    private bool OpenCopyAsAnalysed()
    {
        if ((_analysedOpenCopy is not { } analysed) || (!string.Equals(_context.OpenCopyId(), analysed.Id, StringComparison.Ordinal)))
        {
            return false;
        }

        return string.Equals(_context.OpenCopyText(), analysed.Text, StringComparison.Ordinal);
    }

    private static string WriteText(ProcedureFixupCopyOutcome copy) =>
        copy.Outcome switch
        {
            ScenarioCopyWriteOutcome.Saved => WrittenText,
            ScenarioCopyWriteOutcome.Failed => $"failed: {copy.Reason}",
            _ => (copy.Reason is null) ? "unchanged" : $"unchanged: {copy.Reason}",
        };

    private void RefreshScopeOptions()
    {
        IReadOnlyList<string> options = BuildScopeOptions();
        if (!options.SequenceEqual(_scopeOptions, StringComparer.Ordinal))
        {
            _scopeOptions = options;
            OnPropertyChanged(nameof(ScopeOptions));
        }
    }

    private IReadOnlyList<string> BuildScopeOptions() => (_context.OpenCopyId() is null) ? [AllScopeText] : [ThisScenarioText, AllScopeText];

    private void UnhookRows()
    {
        foreach (ProcedureFixupRowViewModel row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProcedureFixupRowViewModel.IsSelected))
        {
            OnSelectionChanged();
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(FixSelectedText));
        FixSelectedCommand.NotifyCanExecuteChanged();
    }

    private sealed record AnalysisRequest(
        bool ThisScenario,
        string? OpenId,
        Scenario? OpenScenario,
        string? OpenText,
        NavigationDatabase? Navigation
    );

    private sealed record AnalysedCopy(string Id, string Text);

    private sealed record AnalysisOutcome(IReadOnlyList<ProcedureFixupCopy> Copies, AnalysedCopy? OpenCopy, string? Error);
}

/// <summary>One scenario of the Procedure fixup list: its aircraft with their rows, or why it could not be analysed.</summary>
public sealed class ProcedureFixupScenarioViewModel
{
    private ProcedureFixupScenarioViewModel(
        ProcedureFixupCopy copy,
        string? reason,
        bool isOpenCopy,
        IReadOnlyList<ProcedureFixupAircraftViewModel> aircraft
    )
    {
        CopyId = copy.CopyId;
        Name = (copy.Name.Length > 0) ? copy.Name : copy.CopyId;
        Reason = reason;
        IsOpenCopy = isOpenCopy;
        Aircraft = aircraft;
    }

    /// <summary>Gets the working copy's id.</summary>
    public string CopyId { get; }

    /// <summary>Gets the scenario's name; its id when the copy could not be read.</summary>
    public string Name { get; }

    /// <summary>Gets why the copy could not be analysed, or the analysis's refusal; null when it was analysed.</summary>
    public string? Reason { get; }

    /// <summary>Gets whether this is the copy open in the editor.</summary>
    public bool IsOpenCopy { get; }

    /// <summary>Gets the scenario's aircraft that have rows, in scenario order.</summary>
    public IReadOnlyList<ProcedureFixupAircraftViewModel> Aircraft { get; }

    /// <summary>Gets the counts of the scenario's rows by action.</summary>
    public string SummaryText
    {
        get
        {
            ProcedureFixupRowViewModel[] rows = [.. Aircraft.SelectMany(a => a.Rows)];
            return string.Join(" · ", rows.GroupBy(r => r.Row.Action).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.First().ActionText}"));
        }
    }

    /// <summary>Builds a copy's group; null for an analysed copy with nothing out of date.</summary>
    /// <param name="copy">The copy's analysis.</param>
    /// <param name="isOpenCopy">Whether the copy is open in the editor.</param>
    /// <returns>The group, or null.</returns>
    public static ProcedureFixupScenarioViewModel? From(ProcedureFixupCopy copy, bool isOpenCopy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (copy.Plan is not { } plan)
        {
            return new ProcedureFixupScenarioViewModel(copy, $"Could not check this scenario: {copy.Reason}", isOpenCopy, []);
        }

        if (plan.Refusal is { } refusal)
        {
            return new ProcedureFixupScenarioViewModel(copy, refusal, isOpenCopy, []);
        }

        if (plan.Rows.Count == 0)
        {
            return null;
        }

        List<ProcedureFixupAircraftViewModel> aircraft =
        [
            .. plan
                .Rows.GroupBy(r => r.AircraftId, StringComparer.Ordinal)
                .Select(g => new ProcedureFixupAircraftViewModel(
                    g.Key,
                    g.First().Callsign,
                    [.. g.Select(r => new ProcedureFixupRowViewModel(copy.CopyId, r))]
                )),
        ];
        return new ProcedureFixupScenarioViewModel(copy, null, isOpenCopy, aircraft);
    }
}

/// <summary>One aircraft of a Procedure fixup scenario, with its rows; the initialization triggers' rows have no aircraft.</summary>
/// <param name="aircraftId">The aircraft's id; empty for the triggers.</param>
/// <param name="callsign">The aircraft's callsign; empty for the triggers.</param>
/// <param name="rows">The aircraft's rows.</param>
public sealed class ProcedureFixupAircraftViewModel(string aircraftId, string callsign, IReadOnlyList<ProcedureFixupRowViewModel> rows)
{
    /// <summary>The heading of the initialization triggers' rows.</summary>
    public const string TriggersText = "Initialization triggers";

    /// <summary>Gets the aircraft's id; empty for the triggers.</summary>
    public string AircraftId { get; } = aircraftId;

    /// <summary>Gets the aircraft's callsign; empty for the triggers.</summary>
    public string Callsign { get; } = callsign;

    /// <summary>Gets the group's heading: the callsign, or the triggers' heading.</summary>
    public string HeaderText => (Callsign.Length > 0) ? Callsign : TriggersText;

    /// <summary>Gets the aircraft's rows.</summary>
    public IReadOnlyList<ProcedureFixupRowViewModel> Rows { get; } = rows;
}

/// <summary>One Procedure fixup row: a rewrite the author may tick, or a read-only finding with its reason.</summary>
/// <param name="copyId">The working copy the row was found in.</param>
/// <param name="row">The finding; the row starts ticked when it is an AUTO rewrite.</param>
public sealed partial class ProcedureFixupRowViewModel(string copyId, ProcedureFixupRow row) : ObservableObject
{
    /// <summary>The action of a rewrite that starts ticked.</summary>
    public const string RenameText = "Rename";

    /// <summary>The action of a rewrite the author must tick.</summary>
    public const string SuggestedText = "Suggested";

    /// <summary>The action of a finding the author fixes in the editor.</summary>
    public const string ByHandText = "By hand";

    /// <summary>The action of a finding the fixup does not touch.</summary>
    public const string LeftAsIsText = "Left as is";

    [ObservableProperty]
    private bool _isSelected = (row.Action == ProcedureFixupAction.Auto) && row.IsRewrite;

    /// <summary>Gets the working copy the row was found in.</summary>
    public string CopyId { get; } = copyId;

    /// <summary>Gets the finding.</summary>
    public ProcedureFixupRow Row { get; } = row;

    /// <summary>Gets whether the row offers a rewrite and so can be ticked (AUTO and SUGGEST).</summary>
    public bool CanSelect => Row.IsRewrite;

    /// <summary>Gets the action: Rename, Suggested, By hand or Left as is.</summary>
    public string ActionText =>
        Row.Action switch
        {
            ProcedureFixupAction.Auto => RenameText,
            ProcedureFixupAction.Suggest => SuggestedText,
            ProcedureFixupAction.List => ByHandText,
            ProcedureFixupAction.Refuse => LeftAsIsText,
            _ => throw new InvalidOperationException($"No label for the procedure fixup action {Row.Action}."),
        };

    /// <summary>Gets SID or STAR.</summary>
    public string KindText => (Row.Kind == ProcedureFixupKind.Sid) ? "SID" : "STAR";

    /// <summary>Gets the field the token sits in.</summary>
    public string FieldText =>
        Row.Field switch
        {
            ProcedureFixupField.Route => "Route",
            ProcedureFixupField.NavigationPath => ScenarioSearchFields.LabelOf(ScenarioSearchField.NavigationPath),
            ProcedureFixupField.Preset => $"Preset {Row.ItemIndex + 1}",
            _ => $"Trigger {Row.ItemIndex + 1}",
        };

    /// <summary>Gets the change: old → new, or the name alone when the row offers no rewrite.</summary>
    public string ChangeText => (Row.New is { } next) ? $"{Row.Old} → {next}" : Row.Old;

    /// <summary>Gets why the row exists.</summary>
    public string Reason => Row.Reason;

    /// <summary>Gets the choices the author may pick from by hand; null when there are none.</summary>
    public string? CandidatesText => (Row.Candidates.Count == 0) ? null : $"Choose from: {string.Join(", ", Row.Candidates)}";

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && (!CanSelect))
        {
            IsSelected = false;
        }
    }
}

internal static partial class ProcedureFixupViewModelLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Procedure fixup analysis of {ArtccId} failed")]
    internal static partial void ProcedureFixupAnalysisOfFailed(this ILogger logger, Exception ex, string artccId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Procedure fixup of {ArtccId}: a stale analysis result was dropped")]
    internal static partial void ProcedureFixupOfAStaleAnalysis(this ILogger logger, string artccId);
}
