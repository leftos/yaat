using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Client.Services;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Simulation.Strips;
using StripItemType = Yaat.Client.Services.StripItemType;

namespace Yaat.Client.ViewModels.Authoring;

// The Flight Strip Editor's half-strip part: the half-strip at the view time (HalfStripViewAtTime), its five line cells, the
// bay inputs and the Create, Move, Offset, Slide and Delete buttons, and the Full strip and Half-strip tabs. An aircraft has
// a full strip or a half-strip, not both, so while its owned steps are of one kind the other tab is disabled.
public sealed partial class FlightStripEditorViewModel
{
    /// <summary>The half-strip panel's status line with no half-strip at the view time.</summary>
    public const string NoHalfStripText = "No half-strip at this time. Type lines (optional), pick a bay and create one.";

    /// <summary>The half-strip slot box's tooltip: HSM with no slot inserts at index 0, the visual bottom of the rack.</summary>
    public const string HalfSlotTip = "Slot in the rack, 1 = bottom. Blank or 0 puts it at the bottom.";

    /// <summary>The half-strip panel's error for a slot that is no slot number; a blank one goes to the bottom.</summary>
    public const string HalfSlotErrorText = "Enter a slot of 1 or more, or leave it blank for the bottom.";

    /// <summary>The half-strip panel's error on a Create at a view time that holds this aircraft's HSD.</summary>
    public const string DeletedAtViewTimeText = "The half-strip is deleted at exactly this time. Pick another time above to create a new one.";

    /// <summary>The Full strip tab's index.</summary>
    public const int FullStripTab = 0;

    /// <summary>The Half-strip tab's index.</summary>
    public const int HalfStripTab = 1;

    // Lines typed while no half-strip exists at the view time: the draft the next Create writes.
    private List<string> _halfDraft = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HalfOpacity))]
    private bool _hasHalfStrip;

    [ObservableProperty]
    private string _halfStatusText = NoHalfStripText;

    [ObservableProperty]
    private string? _halfError;

    [ObservableProperty]
    private FlightStripBayOption? _selectedHalfBay;

    [ObservableProperty]
    private int _halfRack = 1;

    [ObservableProperty]
    private int _halfRackMax = 1;

    [ObservableProperty]
    private string _halfSlotText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFullStripTab))]
    private int _selectedTabIndex = FullStripTab;

    [ObservableProperty]
    private bool _canUseFullTab = true;

    [ObservableProperty]
    private bool _canUseHalfTab = true;

    [ObservableProperty]
    private string? _fullTabTip;

    [ObservableProperty]
    private string? _halfTabTip;

    /// <summary>Gets the half-strip as drawn at the view time, or the draft; one instance, updated in place.</summary>
    public StripItemViewModel HalfStrip { get; } = new(new StripItemDto("", null, false, StripItemType.HalfStripLeft, false, []));

    /// <summary>Gets the half-strip panel's opacity: dimmed while no half-strip exists at the view time.</summary>
    public double HalfOpacity => HasHalfStrip ? 1.0 : 0.55;

    /// <summary>Gets a value indicating whether the Full strip tab is the one shown.</summary>
    public bool IsFullStripTab => SelectedTabIndex == FullStripTab;

    /// <summary>
    /// Commits the half-strip's cells typed at the view time; cells 1 to 5 are its lines, cell 0 the callsign YAAT writes.
    /// With a half-strip, lines that differ from the shown ones replace the HSA at the view time (it applies after the HSC),
    /// else update the HSC there, else add an HSA; with none, they become the draft the next Create writes.
    /// </summary>
    /// <param name="cells">The six cells, in the control's row-major order.</param>
    public void CommitHalfLines(IReadOnlyList<string> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (_aircraftId is null)
        {
            return;
        }

        List<string> typed = CleanLines(cells.Skip(1));
        HalfStripView view = HalfStripViewAtTime.Fold(_owned, _external, _inputs, _callsign.Trim(), _viewTime);
        if (!view.Exists)
        {
            (_halfDraft, HalfError) = (typed, null);
            Redraw();
            return;
        }

        if (typed.SequenceEqual(CleanLines(view.Lines)))
        {
            HalfError = null;
            Redraw();
            return;
        }

        Write("Edit half-strip lines", WithLinesAtViewTime(typed), error => HalfError = error);
    }

    /// <summary>The tooltip of the tab an aircraft's steps of the other kind disable.</summary>
    /// <param name="kind">The kind the aircraft has: "full strip" or "half-strip".</param>
    /// <returns>The tooltip.</returns>
    public static string OtherKindText(string kind) => $"This aircraft has a {kind}. An aircraft has one or the other, not both.";

    // Each line cleaned as the write cleans it, capped at the five user lines, trailing blank lines dropped.
    private static List<string> CleanLines(IEnumerable<string?> lines)
    {
        List<string> cleaned =
        [
            .. lines
                .Take(StripCommandText.MaxHalfStripUserLines)
                .Select(l => StripCommandText.CleanText((l ?? "").Replace("\\", "", StringComparison.Ordinal))),
        ];
        while ((cleaned.Count > 0) && (cleaned[^1].Length == 0))
        {
            cleaned.RemoveAt(cleaned.Count - 1);
        }

        return cleaned;
    }

    // The steps with the lines written at the view time: into the HSA there the engine fires last (the write ranks it
    // after the HSC, so it is the one shown), else into the HSC there, else a new HSA.
    private List<StripStep> WithLinesAtViewTime(List<string> lines)
    {
        List<StripStep> steps = [.. _owned];
        int amend = StripViewAtTime.FiresLast(steps, s => (s.Kind == StripStepKind.HalfAmend) && (s.TimeOffsetSeconds == _viewTime));
        int create = StripViewAtTime.FiresLast(steps, s => (s.Kind == StripStepKind.HalfCreate) && (s.TimeOffsetSeconds == _viewTime));
        if (amend >= 0)
        {
            steps[amend] = steps[amend] with { Lines = lines };
        }
        else if (create >= 0)
        {
            steps[create] = steps[create] with { Lines = lines };
        }
        else
        {
            steps.Add(new StripStep(StripStepKind.HalfAmend, _viewTime, Lines: lines));
        }

        return steps;
    }

    [RelayCommand]
    private void CreateHalf()
    {
        if (SelectedHalfBay is not { IsDefault: false } bay)
        {
            HalfError = "Pick a bay.";
            return;
        }

        // The write ranks an HSC before an HSD within one second, so a Create there would be deleted at once.
        if (_owned.Any(s => (s.Kind == StripStepKind.HalfDelete) && (s.TimeOffsetSeconds == _viewTime)))
        {
            HalfError = DeletedAtViewTimeText;
            return;
        }

        int rack = Math.Clamp(HalfRack, 1, Math.Max(1, bay.Racks));
        var step = new StripStep(
            StripStepKind.HalfCreate,
            _viewTime,
            FacilityId: bay.FacilityId,
            BayName: bay.BayName,
            Rack: rack,
            Lines: [.. _halfDraft]
        );
        Write("Add half-strip", [.. _owned, step], error => HalfError = error);
        if (HasHalfStrip)
        {
            _halfDraft = [];
        }
    }

    [RelayCommand]
    private void MoveHalf()
    {
        if (SelectedHalfBay is not { IsDefault: false } bay)
        {
            HalfError = "Pick a bay.";
            return;
        }

        string slotText = HalfSlotText.Trim();
        int typed = 0;
        if ((slotText.Length > 0) && ((!int.TryParse(slotText, CultureInfo.InvariantCulture, out typed)) || (typed < 0)))
        {
            HalfError = HalfSlotErrorText;
            return;
        }

        int rack = Math.Clamp(HalfRack, 1, Math.Max(1, bay.Racks));
        int? slot = (typed == 0) ? null : typed;
        var step = new StripStep(StripStepKind.HalfMove, _viewTime, FacilityId: bay.FacilityId, BayName: bay.BayName, Rack: rack, Slot: slot);
        Write("Add half-strip move", [.. _owned, step], error => HalfError = error);
    }

    [RelayCommand]
    private void OffsetHalf() => AddHalfStep("Add half-strip offset", StripStepKind.HalfOffset);

    [RelayCommand]
    private void SlideHalf() => AddHalfStep("Add half-strip slide", StripStepKind.HalfSlide);

    [RelayCommand]
    private void DeleteHalf() => AddHalfStep("Add half-strip delete", StripStepKind.HalfDelete);

    private void AddHalfStep(string description, StripStepKind kind) =>
        Write(description, [.. _owned, new StripStep(kind, _viewTime)], error => HalfError = error);

    partial void OnSelectedHalfBayChanged(FlightStripBayOption? value)
    {
        HalfRackMax = Math.Max(1, value?.Racks ?? 1);
        HalfRack = Math.Clamp(HalfRack, 1, HalfRackMax);
    }

    // The tabs for the aircraft's owned steps: the other kind's tab is disabled while the steps are all of one kind, and a
    // newly selected aircraft opens on its kind's tab.
    private void LoadTabs(bool aircraftChanged)
    {
        bool hasFull = _owned.Any(s => StripChecks.IsFullStripKind(s.Kind));
        bool hasHalf = _owned.Any(s => HalfStripState.IsHalfStripKind(s.Kind));
        bool halfOnly = hasHalf && (!hasFull);
        bool fullOnly = hasFull && (!hasHalf);
        CanUseFullTab = !halfOnly;
        CanUseHalfTab = !fullOnly;
        FullTabTip = TabTip(halfOnly, "half-strip");
        HalfTabTip = TabTip(fullOnly, "full strip");
        bool onDisabledTab = IsFullStripTab ? halfOnly : fullOnly;
        if (aircraftChanged || onDisabledTab)
        {
            SelectedTabIndex = halfOnly ? HalfStripTab : FullStripTab;
        }
    }

    // A tab's tooltip: why it is disabled, naming the kind the aircraft has; null while it is enabled.
    private static string? TabTip(bool disabled, string kind) => disabled ? OtherKindText(kind) : null;

    // The half-strip at the view time, or the draft when there is none: the callsign line, then the user lines.
    private void RedrawHalf()
    {
        HalfStripView view = HalfStripViewAtTime.Fold(_owned, _external, _inputs, _callsign.Trim(), _viewTime);
        HasHalfStrip = view.Exists;
        HalfStatusText = view.Exists ? view.Description : NoHalfStripText;
        IReadOnlyList<string> lines = view.Exists ? view.Lines : _halfDraft;
        string[] fields = new string[6];
        fields[0] = _callsign;
        for (int i = 1; i < fields.Length; i++)
        {
            fields[i] = (i - 1 < lines.Count) ? lines[i - 1] : "";
        }

        StripItemType type = view.IsRight ? StripItemType.HalfStripRight : StripItemType.HalfStripLeft;
        HalfStrip.UpdateFromDto(new StripItemDto(StripMutations.HalfStripIdPrefix + _callsign, _callsign, false, type, view.IsOffset, fields));
    }
}
