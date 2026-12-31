using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What Search and replace works over: one ARTCC's store, the copy open in the editor, navdata and the UI thread.</summary>
public sealed record ScenarioSearchContext
{
    /// <summary>Gets the store whose working copies and mirror are searched and written.</summary>
    public required LocalScenarioStore Store { get; init; }

    /// <summary>Gets the ARTCC searched.</summary>
    public required string ArtccId { get; init; }

    /// <summary>Gets the id of the ARTCC's copy open in the editor; null when none is.</summary>
    public required Func<string?> OpenCopyId { get; init; }

    /// <summary>Gets the ARTCC's open copy as a source over its unsaved document; null when none is open.</summary>
    public required Func<ScenarioSearchSource?> OpenCopySource { get; init; }

    /// <summary>Applies changes to the open copy as one unsaved undo step; returns the number applied.</summary>
    public required Func<IReadOnlyList<ScenarioChange>, int> ApplyToOpenCopy { get; init; }

    /// <summary>Gets the loaded navdata the route check needs; null when it is not loaded.</summary>
    public required Func<NavigationDatabase?> Navigation { get; init; }

    /// <summary>Runs an action on the UI thread.</summary>
    public required Action<Action> Post { get; init; }

    /// <summary>Gets the clock new preset command ids and the apply time are taken from.</summary>
    public required TimeProvider Clock { get; init; }

    /// <summary>Gets the random source of new preset command ids.</summary>
    public required Random Random { get; init; }

    /// <summary>
    /// Gets what runs once Apply ticked or Revert last apply wrote working copies to the store, so the editor reads again a
    /// copy whose open read was in flight.
    /// </summary>
    public required Action CopiesWritten { get; init; }
}

/// <summary>
/// Search and replace over one ARTCC's working copies and server mirror: a filter of conditions and a replace row build a
/// preview list of every planned change with its route check, worked out off the UI thread; nothing is written until
/// Apply ticked, which writes the ticked rows (a mirror's on a new working copy) and makes the open copy's an unsaved
/// undo step in the editor; Revert last apply undoes the last apply's writes for the window's life.
/// </summary>
public sealed partial class ScenarioSearchViewModel : ObservableObject, IDisposable
{
    /// <summary>The preview list's heading.</summary>
    public const string PreviewHeaderText = "Preview: nothing is written until you apply";

    /// <summary>The hint beside Apply ticked and Revert last apply.</summary>
    public const string RouteCheckHintText = "Route check runs each new route against current navdata";

    /// <summary>The badge of a row of the copy open in the editor.</summary>
    public const string OpenCopyBadgeText = "open in the editor: changed there, not saved";

    /// <summary>The badge of a row of a server mirror.</summary>
    public const string MirrorBadgeText = "server version → new working copy";

    /// <summary>The route check of a row that adds no finding.</summary>
    public const string NoNewFindingsText = "No new findings";

    /// <summary>The tick a row adding a route issue needs before it can be included.</summary>
    public const string WriteAnywayText = "apply anyway";

    /// <summary>The outcome of the open copy's changes on Apply ticked.</summary>
    public const string AppliedInEditorText = "applied in the editor, unsaved";

    /// <summary>The plan error with no pair to find or no field ticked.</summary>
    public const string NothingToReplaceText = "Enter something to find and tick at least one field.";

    /// <summary>The outcome of the open copy's changes on Apply ticked when the open copy is not as the preview read it.</summary>
    public const string OpenCopyChangedText = "The open copy changed since the preview; preview again.";

    /// <summary>The outcome of the open copy's changes on Revert last apply, which leaves them to the editor's Undo.</summary>
    public const string UseUndoThereText = "open in the editor: use Undo there";

    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioSearchViewModel>();

    private readonly ScenarioSearchContext _context;
    private bool _disposed;

    // The open copy the shown preview read: its id and the text of the document searched; null when none was open.
    private PreviewedCopy? _previewedOpenCopy;

    [ObservableProperty]
    private bool _matchAll = true;

    [ObservableProperty]
    private string? _errorText;

    [ObservableProperty]
    private string? _routeRefusalText;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private string? _scope;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _isBusy;

    /// <summary>Creates Search and replace over an ARTCC, with one empty condition.</summary>
    /// <param name="context">What it works over.</param>
    public ScenarioSearchViewModel(ScenarioSearchContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _scope = ScopeText;
        AddCondition();
        Rows.CollectionChanged += (_, _) => OnRowsChanged();
    }

    /// <summary>Gets the ARTCC searched.</summary>
    public string ArtccId => _context.ArtccId;

    /// <summary>Gets the window title.</summary>
    public string Title => $"Search and replace — {ArtccId}";

    /// <summary>Gets the filter's conditions.</summary>
    public ObservableCollection<ScenarioSearchConditionViewModel> Conditions { get; } = [];

    /// <summary>Gets the replace block.</summary>
    public ScenarioReplaceFormViewModel Replace { get; } = new();

    /// <summary>Gets the In box's scopes: the whole ARTCC, working copies and server scenarios.</summary>
    public IReadOnlyList<string> ScopeOptions => [ScopeText];

    /// <summary>Gets the whole-ARTCC scope's text.</summary>
    public string ScopeText => $"All working copies and server versions in {ArtccId}";

    /// <summary>Gets or sets whether an aircraft must match any condition rather than all.</summary>
    public bool MatchAny
    {
        get => !MatchAll;
        set => MatchAll = !value;
    }

    /// <summary>Gets the preview list's rows, one per planned change.</summary>
    public ObservableCollection<ScenarioSearchRowViewModel> Rows { get; } = [];

    /// <summary>Gets whether the preview header is shown: not once an Apply has run and left no rows.</summary>
    public bool ShowsPreviewHeader => (_lastApply is null) || (Rows.Count > 0);

    /// <summary>Gets the count beside the preview heading.</summary>
    public string HitCountText
    {
        get
        {
            int scenarios = Rows.Select(r => r.Change.Copy).Distinct().Count();
            return $"{Rows.Count} {((Rows.Count == 1) ? "hit" : "hits")} in {scenarios} {((scenarios == 1) ? "scenario" : "scenarios")}";
        }
    }

    /// <summary>Gets the number of ticked rows.</summary>
    public int CheckedCount => Rows.Count(r => r.IsIncluded);

    /// <summary>Gets the Apply ticked button's text.</summary>
    public string ApplyText => $"Apply ticked ({CheckedCount})";

    /// <summary>Gets the last apply's or revert's result, one line per copy.</summary>
    public ObservableCollection<string> OutcomeLines { get; } = [];

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        foreach (ScenarioSearchRowViewModel row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }
    }

    partial void OnMatchAllChanged(bool value) => OnPropertyChanged(nameof(MatchAny));

    [RelayCommand]
    private void AddCondition() => Conditions.Add(new ScenarioSearchConditionViewModel(c => Conditions.Remove(c)));

    // Reads the form and the open copy here, works the plan and its route check out off the UI thread, then shows it.
    [RelayCommand]
    private async Task PreviewAsync()
    {
        ScenarioSearchSource? openCopy = _context.OpenCopySource();
        var request = new PreviewRequest(
            new ScenarioSearchFilter([.. Conditions.Select(c => c.ToCondition())], MatchAll ? ScenarioSearchJoin.All : ScenarioSearchJoin.Any),
            Replace.Specs(),
            openCopy,
            (openCopy is null) ? null : new PreviewedCopy(openCopy.Copy.Id, openCopy.Document.Write()),
            _context.Clock.GetUtcNow()
        );
        IsBusy = true;
        PreviewOutcome outcome;
        try
        {
            outcome = await Task.Run(() => Compute(request));
        }
        catch (Exception ex)
        {
            Log.SearchAndReplacePreviewOfFailed(ex, ArtccId);
            outcome = PreviewOutcome.Failed(ex.Message);
        }

        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(() =>
        {
            try
            {
                Show(outcome);
            }
            finally
            {
                IsBusy = false;
                shown.SetResult();
            }
        });
        await shown.Task;
    }

    // Throws whatever reading, planning or checking throws; PreviewAsync logs it and shows its message.
    private PreviewOutcome Compute(PreviewRequest request)
    {
        if (request.Specs.Count == 0)
        {
            return PreviewOutcome.Failed(NothingToReplaceText);
        }

        var read = ScenarioSearchSources.Read(_context.Store, ArtccId, request.OpenCopySource);
        string? unreadable = (read.Unreadable > 0) ? UnreadableText(read.Unreadable) : null;
        ScenarioReplacePlan plan = ScenarioReplaceChain.Plan(read.Sources, request.Filter, request.Specs, request.Now, _context.Random);
        if (plan.Error is not null)
        {
            return PreviewOutcome.Failed(plan.Error) with { Unreadable = unreadable };
        }

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes(read.Sources, plan.Changes, _context.Navigation());
        return new PreviewOutcome(plan.Changes, check, read.Names, request.OpenCopy, null) { Unreadable = unreadable };
    }

    private void Show(PreviewOutcome outcome)
    {
        if (_disposed)
        {
            return;
        }

        ClearRows();
        _previewedOpenCopy = outcome.OpenCopy;
        ErrorText = outcome.Error;
        StatusText = outcome.Unreadable;

        RouteRefusalText = outcome.Check?.Refusal;
        ILookup<(ScenarioCopyRef, string), ScenarioEditIssue> issues = (outcome.Check?.Issues ?? []).ToLookup(
            i => (i.Copy, i.AircraftId),
            i => i.Issue
        );
        foreach (ScenarioChange change in outcome.Changes)
        {
            bool open = IsOpenCopy(change.Copy, outcome.OpenCopy?.Id);
            string name = outcome.Names.GetValueOrDefault(change.Copy, change.Copy.Id);
            var row = new ScenarioSearchRowViewModel(change, name, [.. issues[(change.Copy, change.AircraftId)]], RouteRefusalText, open);
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }
    }

    private static string UnreadableText(int count) =>
        (count == 1) ? "1 scenario could not be read and was not searched." : $"{count} scenarios could not be read and were not searched.";

    private static bool IsOpenCopy(ScenarioCopyRef copy, string? openCopyId) =>
        (copy.Kind == ScenarioSourceKind.WorkingCopy) && string.Equals(copy.Id, openCopyId, StringComparison.Ordinal);

    private void ClearRows()
    {
        foreach (ScenarioSearchRowViewModel row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScenarioSearchRowViewModel.IsIncluded))
        {
            OnCheckedChanged();
        }
    }

    private void OnRowsChanged()
    {
        OnPropertyChanged(nameof(ShowsPreviewHeader));
        OnPropertyChanged(nameof(HitCountText));
        OnCheckedChanged();
    }

    private void OnCheckedChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(ApplyText));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private sealed record PreviewRequest(
        ScenarioSearchFilter Filter,
        IReadOnlyList<ScenarioReplaceSpec> Specs,
        ScenarioSearchSource? OpenCopySource,
        PreviewedCopy? OpenCopy,
        DateTimeOffset Now
    );

    private sealed record PreviewedCopy(string Id, string Text);

    private sealed record PreviewOutcome(
        IReadOnlyList<ScenarioChange> Changes,
        ScenarioRouteCheck? Check,
        IReadOnlyDictionary<ScenarioCopyRef, string> Names,
        PreviewedCopy? OpenCopy,
        string? Error
    )
    {
        public string? Unreadable { get; init; }

        public static PreviewOutcome Failed(string error) => new([], null, new Dictionary<ScenarioCopyRef, string>(), null, error);
    }
}

internal static partial class ScenarioSearchViewModelLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Search and replace preview of {ArtccId} failed")]
    internal static partial void SearchAndReplacePreviewOfFailed(this ILogger logger, Exception ex, string artccId);
}
