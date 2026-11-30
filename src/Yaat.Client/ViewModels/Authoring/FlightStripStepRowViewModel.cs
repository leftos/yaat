using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// One row of the Flight Strip Editor's timeline: an owned step's T+, kind and arguments, Show and Delete; or a locked
/// row, a strip command in another preset of the aircraft, with its derived time, "Locked" before its kind, its condition,
/// its arguments by meaning then its preset's text, Show and a link to the preset in the Aircraft tab, but no Delete and
/// no editable time.
/// </summary>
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
        _timeText = IsLocked ? LockedTimeText(step) : ScenarioFieldText.FormatTime(step.TimeOffsetSeconds);
    }

    /// <summary>Gets a value indicating whether the row is a strip command in another preset, which the editor never writes.</summary>
    public bool IsLocked => Step.SourceText is not null;

    /// <summary>Gets a value indicating whether the row's time can be typed: an owned step's.</summary>
    public bool CanEditTime => !IsLocked;

    /// <summary>Gets a value indicating whether the row has Delete: an owned step's.</summary>
    public bool CanDelete => !IsLocked;

    /// <summary>Gets the step's kind, as the timeline names it; a locked row's reads "Locked · {kind}".</summary>
    public string KindText => IsLocked ? $"Locked \u00b7 {BaseKindText}" : BaseKindText;

    /// <summary>
    /// Gets a locked row's condition: "not this strip ({key})" for a command that provably names another strip, then its
    /// condition text ("at SUNOL", "after WAIT 5"); empty when it has neither, and for an owned step.
    /// </summary>
    public string ConditionText => IsLocked ? LockedConditionText() : "";

    /// <summary>Gets a value indicating whether a locked row's command provably names a strip other than this aircraft's.</summary>
    public bool IsNotThisStrip => IsLocked && Step.TargetsOtherStrip;

    /// <summary>
    /// Gets the step's arguments by meaning: the bay of a move or a half-strip move, the box and text of an annotation
    /// ("Box 10: X"), the bay and lines of a half-strip create, the lines of a half-strip amend; a locked row's source
    /// text is <see cref="SourceArrowText"/>.
    /// </summary>
    public string MeaningText => IsLocked ? LockedMeaningText() : BaseArgumentsText;

    /// <summary>Gets a locked row's source: an arrow, then its preset's command text; empty for an owned step.</summary>
    public string SourceArrowText => IsLocked ? $"\u2190 {Step.SourceText}" : "";

    private string BaseKindText =>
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

    private string BaseArgumentsText =>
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

    // A locked row's time: its derived firing second, or its earliest when a condition or an earlier block gates it.
    private static string LockedTimeText(StripStep step)
    {
        string time = ScenarioFieldText.FormatTime(step.DerivedTimeSeconds ?? step.TimeOffsetSeconds);
        return step.AtOrAfter ? $"at or after {time}" : time;
    }

    private string LockedConditionText()
    {
        string? notHere = Step.TargetsOtherStrip ? $"not this strip ({Step.TargetKey})" : null;
        return string.Join(", ", new[] { notHere, Step.ConditionText }.Where(p => p is not null));
    }

    // By meaning as an owned row reads it (an annotation by its box, a command with no other argument by the strip it
    // names); an annotation with no box reads its text alone.
    private string LockedMeaningText()
    {
        string meaning = ((Step.Kind == StripStepKind.Annotate) && (Step.Box is null)) ? (Step.Text ?? "(clear)") : BaseArgumentsText;
        return ((meaning.Length == 0) && (Step.TargetKey is { } key)) ? key : meaning;
    }

    // The lines as the half-strip shows them, a backslash between two lines as the command writes it.
    private string LinesText() => string.Join(" \\ ", (Step.Lines ?? []).Reverse().SkipWhile(l => l.Length == 0).Reverse());

    /// <summary>Commits the typed T+, or shows the error.</summary>
    /// <param name="text">The time typed.</param>
    public void CommitTime(string? text) => _owner.CommitStepTime(this, text);

    /// <summary>Puts the T+ box back to the step's time, as Escape does.</summary>
    public void CancelTime()
    {
        TimeError = null;
        TimeText = IsLocked ? LockedTimeText(Step) : ScenarioFieldText.FormatTime(Step.TimeOffsetSeconds);
    }

    [RelayCommand]
    private void Show() => _owner.ShowStep(this);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete() => _owner.RemoveStep(this);

    [RelayCommand]
    private void EditInPresetCommands() => _owner.EditPresetOf(this);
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
