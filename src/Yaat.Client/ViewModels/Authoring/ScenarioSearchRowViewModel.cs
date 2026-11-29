using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// One row of the Search and replace preview: a planned change with its include tick and its route check. A row whose
/// change adds a route error starts unticked and can be ticked only once "write anyway" is (a new warning or note is shown
/// but does not hold the row back); a skipped change, and a route-field change the check refused to run on, can never be
/// ticked.
/// </summary>
public sealed partial class ScenarioSearchRowViewModel : ObservableObject
{
    // The fields whose text the validator reads for procedures and commands: their changes need the route check to run.
    private static readonly HashSet<ScenarioSearchField> RouteFields =
    [
        ScenarioSearchField.NavigationPath,
        ScenarioSearchField.FlightPlanRoute,
        ScenarioSearchField.PresetCommands,
    ];

    private readonly bool _uncheckable;
    private bool _isIncluded;
    private bool _writeAnyway;

    /// <summary>Creates a row over a planned change.</summary>
    /// <param name="change">The change.</param>
    /// <param name="scenarioName">The name of the scenario it is planned on.</param>
    /// <param name="issues">The route issues the change's aircraft gains.</param>
    /// <param name="refusal">Why the route check did not run; null when it ran.</param>
    /// <param name="isOpenCopy">Whether the change is of the copy open in the editor.</param>
    public ScenarioSearchRowViewModel(
        ScenarioChange change,
        string scenarioName,
        IReadOnlyList<ScenarioEditIssue> issues,
        string? refusal,
        bool isOpenCopy
    )
    {
        Change = change ?? throw new ArgumentNullException(nameof(change));
        ScenarioName = scenarioName;
        IsOpenCopy = isOpenCopy;
        HasNewIssues = issues.Count > 0;
        HasNewError = issues.Any(i => i.Severity == ScenarioEditIssueSeverity.Error);
        bool routeRefused = (refusal is not null) && RouteFields.Contains(change.Field);
        _uncheckable = (change.Kind == ScenarioChangeKind.Skipped) || routeRefused;
        RouteText = RouteTextOf(change, issues, refusal, routeRefused);
        _isIncluded = CanInclude;
    }

    /// <summary>Gets the planned change.</summary>
    public ScenarioChange Change { get; }

    /// <summary>Gets the name of the scenario the change is planned on.</summary>
    public string ScenarioName { get; }

    /// <summary>Gets the aircraft's callsign.</summary>
    public string Callsign => Change.Callsign;

    /// <summary>Gets the label of the field changed.</summary>
    public string FieldText => ScenarioSearchFieldOption.Of(Change.Field).Label;

    /// <summary>Gets the value before the change; empty when there was none.</summary>
    public string OldValue => Change.OldValue ?? "";

    /// <summary>Gets the value after the change.</summary>
    public string NewValue => Change.NewValue ?? "";

    /// <summary>Gets whether the change is of the copy open in the editor, so Apply makes it an unsaved undo step there.</summary>
    public bool IsOpenCopy { get; }

    /// <summary>Gets whether the change is of a server mirror, so Apply makes it on a new working copy.</summary>
    public bool IsFromMirror => Change.Copy.Kind == ScenarioSourceKind.Mirror;

    /// <summary>Gets whether the change adds a route issue to its aircraft.</summary>
    public bool HasNewIssues { get; }

    /// <summary>Gets whether the change adds a route error, which holds the row back until "write anyway" is ticked.</summary>
    public bool HasNewError { get; }

    /// <summary>Gets whether the route check found nothing new.</summary>
    public bool RouteIsClean => (!HasNewIssues) && (!_uncheckable);

    /// <summary>Gets the route check column's text.</summary>
    public string RouteText { get; }

    /// <summary>Gets whether the row shows its "write anyway" tick.</summary>
    public bool ShowsWriteAnyway => HasNewError && (!_uncheckable);

    /// <summary>Gets whether the include tick can be set.</summary>
    public bool CanInclude => (!_uncheckable) && ((!HasNewError) || _writeAnyway);

    /// <summary>Gets or sets whether a row with a new route error may be ticked; clearing it unticks the row.</summary>
    public bool WriteAnyway
    {
        get => _writeAnyway;
        set
        {
            if (SetProperty(ref _writeAnyway, value && ShowsWriteAnyway))
            {
                OnPropertyChanged(nameof(CanInclude));
                IsIncluded = IsIncluded && CanInclude;
            }
        }
    }

    /// <summary>Gets or sets whether Apply checked writes the row; it stays clear while it cannot be set.</summary>
    public bool IsIncluded
    {
        get => _isIncluded;
        set => SetProperty(ref _isIncluded, value && CanInclude);
    }

    private static string RouteTextOf(ScenarioChange change, IReadOnlyList<ScenarioEditIssue> issues, string? refusal, bool refused)
    {
        if (change.Kind == ScenarioChangeKind.Skipped)
        {
            return $"Not changed: {change.SkipReason}";
        }

        if (refusal is not null)
        {
            return refused ? refusal : "Route check not run";
        }

        return (issues.Count == 0) ? ScenarioSearchViewModel.NoNewFindingsText : string.Join("\n", issues.Select(IssueText));
    }

    private static string IssueText(ScenarioEditIssue issue) =>
        issue.Severity switch
        {
            ScenarioEditIssueSeverity.Error => $"New error: {issue.Message}",
            ScenarioEditIssueSeverity.Warning => $"New warning: {issue.Message}",
            _ => $"New note: {issue.Message}",
        };
}
