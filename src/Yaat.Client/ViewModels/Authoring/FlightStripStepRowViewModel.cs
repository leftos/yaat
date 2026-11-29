using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>One row of the Flight Strip Editor's timeline: an owned step's T+, kind and arguments, Show and Delete.</summary>
public sealed partial class FlightStripStepRowViewModel : ObservableObject
{
    private readonly FlightStripEditorViewModel _owner;

    [ObservableProperty]
    private string _timeText;

    [ObservableProperty]
    private string? _timeError;

    internal FlightStripStepRowViewModel(FlightStripEditorViewModel owner, StripStep step, bool isAtViewTime)
    {
        _owner = owner;
        Step = step;
        IsAtViewTime = isAtViewTime;
        _timeText = ScenarioFieldText.FormatTime(step.TimeOffsetSeconds);
    }

    /// <summary>Gets the step's kind, as the timeline names it.</summary>
    public string KindText =>
        Step.Kind switch
        {
            StripStepKind.Move => "Move",
            StripStepKind.Annotate => "Annotate",
            StripStepKind.Offset => "Offset",
            StripStepKind.Delete => "Delete strip",
            StripStepKind.HalfCreate => "Half create",
            StripStepKind.HalfAmend => "Half amend",
            StripStepKind.HalfMove => "Half move",
            StripStepKind.HalfOffset => "Half offset",
            StripStepKind.HalfSlide => "Half slide",
            StripStepKind.HalfDelete => "Half delete",
            _ => Step.Kind.ToString(),
        };

    /// <summary>
    /// Gets the step's arguments: the bay of a move or a half-strip move, the box and text of an annotation, the bay and lines
    /// of a half-strip create, the lines of a half-strip amend.
    /// </summary>
    public string ArgumentsText =>
        Step.Kind switch
        {
            StripStepKind.Move or StripStepKind.HalfMove => BayText(),
            StripStepKind.Annotate => $"{Step.Box?.Label}: {Step.Text ?? "(clear)"}",
            StripStepKind.HalfCreate => (LinesText() is { Length: > 0 } lines) ? $"{BayText()}: {lines}" : BayText(),
            StripStepKind.HalfAmend => (LinesText() is { Length: > 0 } lines) ? lines : "(no lines)",
            _ => "",
        };

    /// <summary>Gets a value indicating whether the step fires at the view time.</summary>
    public bool IsAtViewTime { get; }

    internal StripStep Step { get; }

    private string BayText() => $"{Step.FacilityId} / {Step.BayName}, rack {Step.Rack}" + ((Step.Slot is { } slot) ? $", slot {slot}" : "");

    // The lines as the half-strip shows them, a backslash between two lines as the command writes it.
    private string LinesText() => string.Join(" \\ ", (Step.Lines ?? []).Reverse().SkipWhile(l => l.Length == 0).Reverse());

    /// <summary>Commits the typed T+, or shows the error.</summary>
    /// <param name="text">The time typed.</param>
    public void CommitTime(string? text) => _owner.CommitStepTime(this, text);

    /// <summary>Puts the T+ box back to the step's time, as Escape does.</summary>
    public void CancelTime()
    {
        TimeError = null;
        TimeText = ScenarioFieldText.FormatTime(Step.TimeOffsetSeconds);
    }

    [RelayCommand]
    private void Show() => _owner.ShowStep(this);

    [RelayCommand]
    private void Delete() => _owner.RemoveStep(this);
}

/// <summary>One of the aircraft's strip checks, with the severity mark the Checks badge uses.</summary>
/// <param name="Severity">The finding's severity.</param>
/// <param name="Message">The finding.</param>
public sealed record FlightStripCheckRowViewModel(ScenarioEditIssueSeverity Severity, string Message)
{
    /// <summary>Gets the severity's name.</summary>
    public string SeverityText => Severity.ToString();

    /// <summary>Gets a value indicating whether the finding is an error.</summary>
    public bool IsError => Severity == ScenarioEditIssueSeverity.Error;

    /// <summary>Gets a value indicating whether the finding is a warning.</summary>
    public bool IsWarning => Severity == ScenarioEditIssueSeverity.Warning;

    /// <summary>Gets a value indicating whether the finding is info or says what was not checked.</summary>
    public bool IsInfoOrNotChecked => Severity is not (ScenarioEditIssueSeverity.Error or ScenarioEditIssueSeverity.Warning);
}
