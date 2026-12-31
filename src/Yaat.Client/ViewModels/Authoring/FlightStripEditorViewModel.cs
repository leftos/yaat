using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Strips;
using StripItemType = Yaat.Client.Services.StripItemType;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What the Flight Strip Editor works over: the open copy, its edit path, the selected aircraft and the ARTCC config.</summary>
public sealed class FlightStripEditorContext
{
    /// <summary>Gets the open copy.</summary>
    public required ScenarioEditSession Session { get; init; }

    /// <summary>Gets the edit path: writes one change as one undo step with its description; false when nothing was recorded.</summary>
    public required Func<string, Action<Scenario>, bool> Apply { get; init; }

    /// <summary>Gets the selected aircraft as the document holds it, with its index; null with none selected.</summary>
    public required Func<(int Index, ScenarioAircraft Aircraft)?> Selected { get; init; }

    /// <summary>Gets what raises a change of its Selected property, so the editor follows the selection; may be null.</summary>
    public INotifyPropertyChanged? SelectionSource { get; init; }

    /// <summary>Gets the scenario ARTCC's configuration as the General tab loaded it; null until it has.</summary>
    public required Func<ArtccConfigRoot?> Config { get; init; }

    /// <summary>Gets the source of new preset and placement ids.</summary>
    public required Func<string> NewId { get; init; }

    /// <summary>Gets what shows a preset of the selected aircraft, by its id, selected in the Aircraft tab.</summary>
    public required Action<string> EditPreset { get; init; }
}

/// <summary>A bay the spawn row or the Add move row offers; the spawn row's first option is YAAT's default (no bay).</summary>
/// <param name="Label">What the picker shows.</param>
/// <param name="FacilityId">The bay's facility; null for the default.</param>
/// <param name="BayId">The bay's id; null for the default.</param>
/// <param name="BayName">The bay's name; null for the default.</param>
/// <param name="Racks">The bay's racks.</param>
public sealed record FlightStripBayOption(string Label, string? FacilityId, string? BayId, string? BayName, int Racks)
{
    /// <summary>Gets a value indicating whether this is YAAT's default placement rather than a bay.</summary>
    public bool IsDefault => BayId is null;

    /// <inheritdoc/>
    public override string ToString() => Label;
}

/// <summary>
/// The Flight Strip Editor over the selected aircraft of the open copy: the full strip as vStrips draws it at a view
/// time (printed fields from the engine's own strip code, the owned steps folded by <see cref="StripViewAtTime"/>), the
/// spawn bay, the timeline of owned steps, Add move, and this aircraft's strip checks. Every change writes the aircraft's
/// owned strip presets (or its spawn placement) at once as one undo step, and only when the steps differ by content from
/// what was read, so an unchanged commit never respells a preset. It follows the selection and re-reads after every edit,
/// undo and redo.
/// </summary>
public sealed partial class FlightStripEditorViewModel : ObservableObject, IDisposable
{
    /// <summary>The spawn row's text for an arrival, whose strip never prints into a bay at spawn.</summary>
    public const string ArrivalSpawnText = "Arrival strips print to the arrival printer";

    /// <summary>The hint added to the no-config and no-student texts.</summary>
    public const string StudentHintText = "Set the student position on the General tab.";

    /// <summary>The spawn row's text when the student position can target no bay.</summary>
    public const string NoBaysText = "The student position can reach no strip bay.";

    /// <summary>The annotation boxes' tooltip while the strip is not in a bay at the view time, when they are read-only.</summary>
    public const string NotInBayText = "The strip is not in a bay at this time";

    /// <summary>The timeline's text with no owned step.</summary>
    public const string NoStepsText = "No strip changes yet. Type in a box or add a move.";

    /// <summary>The hint under the timeline while it lists a locked row.</summary>
    public const string LockedRowsHintText = "Locked rows come from other presets on this aircraft (edit them in Preset commands).";

    /// <summary>The print-source line of a strip printed from the aircraft's flight plan.</summary>
    public const string FlightPlanSourceText = "Printed from the flight plan";

    /// <summary>What the Full strip tab shows in place of the strip for an aircraft with no flight plan and no filing preset.</summary>
    public const string NoPrintSourceText = "No flight plan and no DA, FP or VP preset: YAAT prints no strip for this aircraft";

    /// <summary>The Full strip tab's hint under the strip.</summary>
    public const string FullStripHintText =
        "Blue boxes are the controller annotation boxes (8A, 8B, 10-18): type and press Enter or Tab, Escape cancels. A '?' shows as a check "
        + "mark, and commas or semicolons are removed because they split commands. The beacon, CID and times are filled in by YAAT.";

    public const string MoveSlotTip = "Slot in the rack, 1 = bottom. Blank or 0 puts it on top.";

    /// <summary>The full strip's error for a slot that is no slot number; a blank one goes on top.</summary>
    public const string MoveSlotErrorText = "Enter a slot of 1 or more, or leave it blank for the top.";

    private const int Nudge = 15;

    private static readonly ILogger Log = AppLog.CreateLogger<FlightStripEditorViewModel>();

    private readonly FlightStripEditorContext _context;
    private List<StripStep> _owned = [];
    private List<StripStep> _external = [];
    private string[] _printed = [];
    private StripCheckInputs _inputs = new(null, "", null, null);

    // Where the fold starts the strip: the spawn target, and when a filing preset (DA, FP or VP) prints a planless
    // aircraft's strip.
    private StripStart _start = new(StripSpawnTarget.None, null);
    private string? _aircraftId;
    private string _callsign = "";
    private bool _isArrival;
    private int _viewTime;

    // A timeline row's refused write, shown on the row the redraw makes for the same step.
    private (StripStep Step, string Error)? _rowError;
    private bool _loading;

    [ObservableProperty]
    private bool _hasAircraft;

    [ObservableProperty]
    private string _title = "Flight Strip Editor";

    [ObservableProperty]
    private string _headerText = "";

    [ObservableProperty]
    private string _viewTimeText = "0:00";

    [ObservableProperty]
    private string? _viewTimeError;

    [ObservableProperty]
    private string _locationText = "";

    [ObservableProperty]
    private string? _boxError;

    [ObservableProperty]
    private string? _boxLockText;

    [ObservableProperty]
    private IReadOnlyList<FlightStripBayOption> _spawnOptions = [];

    [ObservableProperty]
    private FlightStripBayOption? _selectedSpawn;

    [ObservableProperty]
    private int _spawnRack = 1;

    [ObservableProperty]
    private int _spawnRackMax = 1;

    [ObservableProperty]
    private bool _canPickSpawn;

    [ObservableProperty]
    private string? _spawnNote;

    [ObservableProperty]
    private string? _spawnRefusal;

    [ObservableProperty]
    private IReadOnlyList<FlightStripBayOption> _moveOptions = [];

    [ObservableProperty]
    private FlightStripBayOption? _selectedMoveBay;

    [ObservableProperty]
    private int _moveRack = 1;

    [ObservableProperty]
    private int _moveRackMax = 1;

    [ObservableProperty]
    private string _moveSlotText = "";

    [ObservableProperty]
    private string? _moveError;

    [ObservableProperty]
    private bool _canPickBays;

    [ObservableProperty]
    private bool _hasNoSteps = true;

    [ObservableProperty]
    private bool _hasLockedRows;

    [ObservableProperty]
    private string? _printSourceText;

    [ObservableProperty]
    private bool _drawsNoStrip;

    /// <summary>Initializes a new instance of the <see cref="FlightStripEditorViewModel"/> class on the selected aircraft.</summary>
    /// <param name="context">The open copy, its edit path, the selection and the configuration.</param>
    public FlightStripEditorViewModel(FlightStripEditorContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _context.Session.DocumentReplaced += OnDocumentReplaced;
        if (_context.SelectionSource is { } source)
        {
            source.PropertyChanged += OnSelectionSourceChanged;
        }

        Reload();
    }

    /// <summary>Gets the strip as drawn at the view time; one instance, updated in place.</summary>
    public StripItemViewModel Strip { get; } = new(new StripItemDto("", null, false, StripItemType.DepartureStrip, false, []));

    /// <summary>Gets the owned full-strip and half-strip steps and the locked rows of the other presets, in firing order.</summary>
    public ObservableCollection<FlightStripStepRowViewModel> Steps { get; } = [];

    /// <summary>Gets this aircraft's strip checks.</summary>
    public ObservableCollection<FlightStripCheckRowViewModel> Checks { get; } = [];

    /// <summary>Gets a value indicating whether the view model was disposed.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>Gets the view time in seconds after spawn.</summary>
    public int ViewTime => _viewTime;

    /// <summary>Re-reads the selected aircraft after an edit, an undo or a redo.</summary>
    public void Refresh() => Reload();

    /// <summary>Sets the view time from text as the preset list's T+ column reads it.</summary>
    /// <param name="text">The time typed.</param>
    /// <returns>Whether it parsed.</returns>
    public bool CommitViewTime(string? text)
    {
        if (!ScenarioFieldText.Time.TryParse(text ?? "", out int seconds) || (seconds < 0))
        {
            ViewTimeError = ScenarioFieldText.Time.ErrorText;
            return false;
        }

        ViewTimeError = null;
        ShowAt(seconds);
        return true;
    }

    /// <summary>
    /// Commits an annotation box typed at the view time: updates the box's step at exactly the view time, else adds one;
    /// nothing when the box already shows the text.
    /// </summary>
    /// <param name="box">The canonical box.</param>
    /// <param name="text">The text; empty clears the box.</param>
    public void CommitBox(string box, string? text)
    {
        if ((_aircraftId is null) || (StripBox.FromCanonical(box) is not { } stripBox))
        {
            return;
        }

        // Not in a bay, an annotation would be refused: the boxes are read-only, and a stray commit puts the box back.
        if (BoxLockText is not null)
        {
            BoxError = null;
            Redraw();
            return;
        }

        // The control shows a typed '?' as a check mark; the preset keeps the '?' the engine swaps at apply time. Text the
        // write would drop (a comma, a semicolon) changes nothing.
        string typed = StripCommandText.CleanText((text ?? "").Replace('\u2713', '?'));
        string shown = StripCommandText.CleanText(
            StripViewAtTime.Fold(_owned, _external, _start, _inputs, _viewTime).BoxText(stripBox).Replace('\u2713', '?')
        );
        if (string.Equals(typed, shown, StringComparison.Ordinal))
        {
            BoxError = null;
            Redraw();
            return;
        }

        var steps = new List<StripStep>(_owned);
        // The box's step at the view time the engine fires last is the one the fold shows, so it is the one typed over.
        int at = StripViewAtTime.FiresLast(
            steps,
            s => (s.Kind == StripStepKind.Annotate) && ReferenceEquals(s.Box, stripBox) && (s.TimeOffsetSeconds == _viewTime)
        );
        var step = new StripStep(StripStepKind.Annotate, _viewTime, Box: stripBox, Text: (typed.Length == 0) ? null : typed);
        if (at >= 0)
        {
            steps[at] = step with { PresetId = steps[at].PresetId, PresetIndex = steps[at].PresetIndex };
        }
        else
        {
            steps.Add(step);
        }

        Write($"Edit strip {stripBox.Label}", steps, error => BoxError = error);
    }

    /// <summary>The boxes' read-only tooltip for where the strip is: null in a bay, <see cref="NotInBayText"/> anywhere else.</summary>
    /// <param name="location">Where the strip is at the view time.</param>
    /// <returns>The tooltip, or null when the boxes are editable.</returns>
    public static string? BoxLockTextFor(StripViewLocation location) => (location == StripViewLocation.Bay) ? null : NotInBayText;

    /// <summary>Sets the spawn bay and 1-based rack, or clears it for the default option, as one undo step.</summary>
    /// <param name="option">The bay; null or the default option clears the placement.</param>
    /// <param name="rack">The 1-based rack.</param>
    public void SetSpawnBay(FlightStripBayOption? option, int rack)
    {
        if (_aircraftId is not { } id)
        {
            return;
        }

        string? refusal = null;
        if (option is not { FacilityId: { } facility, BayId: { } bayId })
        {
            _context.Apply("Clear spawn bay", s => StripSpawnPlacement.Clear(s, id));
        }
        else
        {
            int rack0 = Math.Clamp(rack, 1, Math.Max(1, option.Racks)) - 1;
            _context.Apply("Set spawn bay", s => refusal = StripSpawnPlacement.Set(s, id, facility, bayId, rack0, _context.NewId));
        }

        Reload();
        SpawnRefusal = refusal;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        _context.Session.DocumentReplaced -= OnDocumentReplaced;
        if (_context.SelectionSource is { } source)
        {
            source.PropertyChanged -= OnSelectionSourceChanged;
        }
    }

    [RelayCommand]
    private void ShowEarlier() => ShowAt(Math.Max(0, _viewTime - Nudge));

    [RelayCommand]
    private void ShowLater() => ShowAt(_viewTime + Nudge);

    [RelayCommand]
    private void AddMove()
    {
        if (SelectedMoveBay is not { IsDefault: false } bay)
        {
            MoveError = "Pick a bay.";
            return;
        }

        int? slot = null;
        string slotText = MoveSlotText.Trim();
        if (slotText.Length > 0)
        {
            if (!int.TryParse(slotText, System.Globalization.CultureInfo.InvariantCulture, out int typed) || (typed < 0))
            {
                MoveError = MoveSlotErrorText;
                return;
            }

            slot = (typed == 0) ? null : typed;
        }

        MoveError = null;
        int rack = Math.Clamp(MoveRack, 1, Math.Max(1, bay.Racks));
        var step = new StripStep(StripStepKind.Move, _viewTime, FacilityId: bay.FacilityId, BayName: bay.BayName, Rack: rack, Slot: slot);
        Write("Add strip move", [.. _owned, step], error => MoveError = error);
    }

    [RelayCommand]
    private void AddOffset() => Write("Add strip offset", [.. _owned, new StripStep(StripStepKind.Offset, _viewTime)], error => MoveError = error);

    [RelayCommand]
    private void AddDelete() => Write("Add strip delete", [.. _owned, new StripStep(StripStepKind.Delete, _viewTime)], error => MoveError = error);

    partial void OnSelectedSpawnChanged(FlightStripBayOption? value)
    {
        if (!_loading)
        {
            SetSpawnBay(value, SpawnRack);
        }
    }

    partial void OnSpawnRackChanged(int value)
    {
        if ((!_loading) && (SelectedSpawn is { IsDefault: false } bay))
        {
            SetSpawnBay(bay, value);
        }
    }

    partial void OnSelectedMoveBayChanged(FlightStripBayOption? value)
    {
        MoveRackMax = Math.Max(1, value?.Racks ?? 1);
        MoveRack = Math.Clamp(MoveRack, 1, MoveRackMax);
    }

    // A timeline row's T+ committed: the step moves to the new time. A locked row's time is its other preset's.
    internal void CommitStepTime(FlightStripStepRowViewModel row, string? text)
    {
        if (row.IsLocked)
        {
            return;
        }

        if (!ScenarioFieldText.Time.TryParse(text ?? "", out int seconds) || (seconds < 0))
        {
            row.TimeError = ScenarioFieldText.Time.ErrorText;
            return;
        }

        row.TimeError = null;
        int at = _owned.IndexOf(row.Step);
        if (at < 0)
        {
            return;
        }

        List<StripStep> steps = [.. _owned];
        steps[at] = row.Step with { TimeOffsetSeconds = seconds };
        Write("Edit strip step time", steps, error => _rowError = (row.Step, error));
    }

    internal void RemoveStep(FlightStripStepRowViewModel row)
    {
        if (!row.IsLocked)
        {
            Write("Remove strip step", [.. _owned.Where(s => !ReferenceEquals(s, row.Step))], error => _rowError = (row.Step, error));
        }
    }

    internal void ShowStep(FlightStripStepRowViewModel row) => ShowAt(StripViewAtTime.FiringTime(row.Step));

    // A locked row's link: its preset, selected in the Aircraft tab.
    internal void EditPresetOf(FlightStripStepRowViewModel row)
    {
        if (row.IsLocked && (row.Step.PresetId is { } id))
        {
            _context.EditPreset(id);
        }
    }

    private void ShowAt(int seconds)
    {
        _viewTime = Math.Max(0, seconds);
        Redraw();
    }

    // Writes the owned steps as one undo step, only when they differ by content from what was read. A refused write shows
    // its reason where the edit was made and redraws, so no box keeps text that was not written; a write clears the errors.
    private void Write(string description, List<StripStep> steps, Action<string> refused)
    {
        (BoxError, MoveError, SpawnRefusal, HalfError, _rowError) = (null, null, null, null, null);
        if (_aircraftId is not { } id)
        {
            return;
        }

        if (SameSteps(_owned, steps))
        {
            Redraw();
            return;
        }

        if (Refusal(id, steps) is { } error)
        {
            refused(error);
            Redraw();
            return;
        }

        _context.Apply(
            description,
            s =>
            {
                if (s.Aircraft.FirstOrDefault(a => a.Id == id) is { } target)
                {
                    target.PresetCommands = StripPresets.Write(target, s.PrimaryAirportId, steps, _context.NewId);
                }
            }
        );
        Reload();
    }

    // Why a step cannot be written, as StripCommandText says it; null when every step can.
    private string? Refusal(string aircraftId, List<StripStep> steps)
    {
        Scenario scenario = _context.Session.Document.Scenario;
        ScenarioAircraft? aircraft = scenario.Aircraft.FirstOrDefault(a => a.Id == aircraftId);
        string? arrivalId = (aircraft is null) ? null : StripCommandText.ArrivalStripId(aircraft, scenario.PrimaryAirportId);
        foreach (StripStep step in steps)
        {
            if (!StripCommandText.TryFormat(step, arrivalId, out _, out string? error))
            {
                return error;
            }
        }

        return null;
    }

    private static bool SameSteps(List<StripStep> read, List<StripStep> steps) =>
        (read.Count == steps.Count) && read.Zip(steps).All(pair => SameStep(pair.First, pair.Second));

    // StripStep compares its Lines list by reference, so the lines are compared apart.
    private static bool SameStep(StripStep a, StripStep b) =>
        ((a with { Lines = null }) == (b with { Lines = null })) && (a.Lines ?? []).SequenceEqual(b.Lines ?? []);

    private void Reload()
    {
        if (IsDisposed)
        {
            return;
        }

        _loading = true;
        try
        {
            if (_context.Selected() is not { } selected)
            {
                ShowNone();
                return;
            }

            Load(selected.Aircraft);
            Redraw();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowNone()
    {
        (_aircraftId, _callsign, _owned, _external, _halfDraft) = (null, "", [], [], []);
        HasAircraft = false;
        Title = "Flight Strip Editor";
        HeaderText = "Select an aircraft to edit its flight strip.";
        Steps.Clear();
        Checks.Clear();
        (HasLockedRows, PrintSourceText, DrawsNoStrip, LocationText, SpawnRefusal) = (false, null, false, "", null);
    }

    private void Load(ScenarioAircraft aircraft)
    {
        Scenario scenario = _context.Session.Document.Scenario;
        bool aircraftChanged = !string.Equals(_aircraftId, aircraft.Id, StringComparison.Ordinal);
        if (aircraftChanged)
        {
            (_aircraftId, _viewTime, SpawnRefusal, MoveError, BoxError) = (aircraft.Id, 0, null, null, null);
            (_halfDraft, HalfError) = ([], null);
        }

        _callsign = aircraft.AircraftId;
        _inputs = StripCheckInputs.From(scenario, _context.Config());
        _isArrival = StripCommandText.IsArrival(aircraft, scenario.PrimaryAirportId);
        ScenarioStripBayAssignment? assignment = StripSpawnPlacement.Get(scenario, aircraft.Id);
        StripSpawnTarget spawn = StripSpawnDefault.Resolve(_inputs, aircraft, assignment);
        _start = new StripStart(spawn, StripPrintSource.FindFilingPreset(aircraft)?.FiringTimeSeconds);
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(
            aircraft,
            scenario.PrimaryAirportId,
            StripPreconditions.CommandTargetableBays(_inputs.Config, _inputs.StudentCallsign)
        );
        (_owned, _external) = ([.. owned], [.. external]);
        LoadTabs(aircraftChanged);
        HasAircraft = true;
        Title = $"Flight Strip Editor — {_callsign}";
        HeaderText = Header(scenario, aircraft);
        LoadBays(aircraft, assignment);
        LoadChecks(scenario, aircraft);
        _printed = PrintedFields(aircraft, scenario.PrimaryAirportId);
        Log.FlightStripEditorOnOwnedSteps(_callsign, owned.Count, external.Count);
    }

    // The kinds the timeline lists, owned and locked alike: the full-strip and the half-strip steps.
    private static bool IsTimelineKind(StripStepKind kind) => StripChecks.IsFullStripKind(kind) || HalfStripState.IsHalfStripKind(kind);

    private string Header(Scenario scenario, ScenarioAircraft aircraft)
    {
        string kind = _isArrival ? $"Arrival strip ({StripCommandText.ArrivalStripId(aircraft, scenario.PrimaryAirportId)})" : "Departure strip";
        string student = string.IsNullOrEmpty(_inputs.StudentCallsign)
            ? " \u00b7 no student position set"
            : $" \u00b7 student {_inputs.StudentCallsign}";
        return kind + student + ((_inputs.Config is null) ? " \u00b7 no ARTCC config" : "");
    }

    private void LoadBays(ScenarioAircraft aircraft, ScenarioStripBayAssignment? assignment)
    {
        IReadOnlyList<AccessibleBay> bays = StripPreconditions.CommandTargetableBays(_inputs.Config, _inputs.StudentCallsign);
        List<FlightStripBayOption> options =
        [
            .. bays.Select(b => new FlightStripBayOption(BayLabel(b), b.Owner.Id, b.Bay.Id, b.Bay.Name, b.Bay.NumberOfRacks)),
        ];
        StripSpawnTarget fallback = StripSpawnDefault.Resolve(_inputs, aircraft, null);
        var none = new FlightStripBayOption($"YAAT default ({fallback.Destination})", null, null, null, 1);
        FlightStripBayOption? found = (assignment is null) ? null : options.FirstOrDefault(o => o.BayId == assignment.BayId);
        FlightStripBayOption placed = (assignment is null) ? none : (found ?? Unlisted(assignment));
        SpawnOptions = ((assignment is not null) && (found is null)) ? [none, .. options, placed] : [none, .. options];

        SelectedSpawn = placed;
        SpawnRackMax = Math.Max(1, placed.Racks);
        SpawnRack = Math.Clamp((assignment?.Rack ?? 0) + 1, 1, SpawnRackMax);
        CanPickBays = options.Count > 0;
        CanPickSpawn = (!_isArrival) && CanPickBays;
        SpawnNote = SpawnNoteFor(assignment, options.Count, fallback);
        string? keptMove = SelectedMoveBay?.BayId;
        string? keptHalf = SelectedHalfBay?.BayId;
        MoveOptions = options;
        SelectedMoveBay = options.FirstOrDefault(o => o.BayId == keptMove) ?? options.FirstOrDefault();
        SelectedHalfBay = options.FirstOrDefault(o => o.BayId == keptHalf) ?? options.FirstOrDefault();
    }

    // The spawn row's note: the arrival text, why no bay is offered, or the default's text when no entry exists.
    private string? SpawnNoteFor(ScenarioStripBayAssignment? assignment, int bayCount, StripSpawnTarget fallback) =>
        _isArrival ? ArrivalSpawnText
        : (bayCount == 0) ? NoBaysNote()
        : (assignment is null) ? StripSpawnDefault.DefaultText(fallback)
        : null;

    private string NoBaysNote() =>
        (_inputs.Config is null) ? $"{StripChecks.NoConfigText} {StudentHintText}"
        : string.IsNullOrEmpty(_inputs.StudentCallsign) ? $"{StripChecks.NoStudentText} {StudentHintText}"
        : NoBaysText;

    // A placement in a bay the student position cannot target, named as the configuration names the bay.
    private FlightStripBayOption Unlisted(ScenarioStripBayAssignment assignment)
    {
        string name = BayNameOf(_inputs.Config?.Facility, assignment.BayId) ?? assignment.BayId;
        return new FlightStripBayOption($"{assignment.FacilityId} / {name}", assignment.FacilityId, assignment.BayId, name, assignment.Rack + 1);
    }

    private static string? BayNameOf(FacilityConfig? facility, string bayId)
    {
        if (facility is null)
        {
            return null;
        }

        StripBayConfig? bay = facility.FlightStripsConfiguration?.StripBays.FirstOrDefault(b => b.Id == bayId);
        return bay?.Name ?? facility.ChildFacilities.Select(c => BayNameOf(c, bayId)).FirstOrDefault(n => n is not null);
    }

    private static string BayLabel(AccessibleBay bay) => $"{bay.Owner.Id} / {bay.Bay.Name}" + (bay.IsExternal ? " (other facility)" : "");

    private void LoadChecks(Scenario scenario, ScenarioAircraft aircraft)
    {
        Checks.Clear();
        foreach (ScenarioEditIssue issue in StripChecks.Check(scenario, aircraft, _inputs))
        {
            Checks.Add(new FlightStripCheckRowViewModel(issue.Severity, issue.Message));
        }
    }

    // The printed boxes from the engine's own strip code (a filed plan's, or the fill of the filing preset that files one),
    // with the view's placeholders where the session fills a box in, and the print-source line that says which.
    private string[] PrintedFields(ScenarioAircraft aircraft, string? primaryAirportId)
    {
        StripPrintResult print = StripPrintSource.Resolve(
            aircraft,
            primaryAirportId,
            primaryApproach: null,
            _start.Spawn.ShowDestination,
            _isArrival ? 0 : null
        );
        (PrintSourceText, DrawsNoStrip) = print.Source switch
        {
            StripPrintSourceKind.FlightPlan => (FlightPlanSourceText, false),
            StripPrintSourceKind.DaPreset or StripPrintSourceKind.FpPreset => (PresetSourceText(print), false),
            _ => ((string?)null, true),
        };
        IReadOnlyList<string> built = print.Fields ?? [];
        string[] fields = new string[21];
        for (int i = 0; i < Math.Min(built.Count, 10); i++)
        {
            fields[i] = built[i] ?? "";
        }

        Placeholder(fields, 3, "###");
        Placeholder(fields, 4, "####");
        Placeholder(fields, _isArrival ? 8 : 5, "----");
        if (print.Source == StripPrintSourceKind.None)
        {
            fields[9] = "(no flight plan)";
        }

        return fields;
    }

    /// <summary>The print-source line of a planless aircraft's strip printed from its DA preset.</summary>
    /// <param name="seconds">When the DA preset fires, in seconds after spawn.</param>
    /// <returns>The line.</returns>
    public static string DaSourceText(int seconds) => FilingSourceText("DA", seconds);

    /// <summary>The print-source line of a planless aircraft's strip, which its filing preset prints when it fires.</summary>
    /// <param name="verb">The filing preset's verb: <c>DA</c>, <c>FP</c> or <c>VP</c>.</param>
    /// <param name="seconds">When the preset fires, in seconds after spawn.</param>
    /// <returns>The line.</returns>
    public static string FilingSourceText(string verb, int seconds) =>
        $"No flight plan: printed from the {verb} preset at T+{ScenarioFieldText.FormatTime(seconds)}";

    /// <summary>The print-source line of a filing print source that came back with no firing time.</summary>
    /// <param name="verb">The filing preset's verb: <c>DA</c>, <c>FP</c> or <c>VP</c>.</param>
    /// <returns>The line.</returns>
    public static string FilingSourceNoTimeText(string verb) => $"No flight plan: printed from the {verb} preset";

    // A filing print source's line at its firing time; one with no time is a fault upstream, logged and shown without a
    // time.
    private string PresetSourceText(StripPrintResult print)
    {
        string verb = print.Verb ?? throw new InvalidOperationException($"Print source {print.Source} of {_callsign} has no filing verb");
        if (print.FiringTimeSeconds is { } seconds)
        {
            return FilingSourceText(verb, seconds);
        }

        Log.FlightStripEditorOnPresetHas(_callsign, verb, print.PresetId);
        return FilingSourceNoTimeText(verb);
    }

    private static void Placeholder(string[] fields, int index, string text)
    {
        if (string.IsNullOrEmpty(fields[index]))
        {
            fields[index] = text;
        }
    }

    private void Redraw()
    {
        if (_aircraftId is null)
        {
            return;
        }

        StripView view = StripViewAtTime.Fold(_owned, _external, _start, _inputs, _viewTime);
        ViewTimeText = ScenarioFieldText.FormatTime(_viewTime);
        LocationText = view.Description;
        BoxLockText = BoxLockTextFor(view.Location);
        string[] fields = [.. _printed.Select(f => f ?? "")];
        foreach (StripBox box in StripBox.All)
        {
            fields[FieldIndex(box)] = view.BoxText(box);
        }

        string prefix = _isArrival ? StripMutations.ArrivalStripIdPrefix : StripMutations.DepartureStripIdPrefix;
        StripItemType type = _isArrival ? StripItemType.ArrivalStrip : StripItemType.DepartureStrip;
        Strip.UpdateFromDto(new StripItemDto(prefix + _callsign, _callsign, false, type, view.IsOffset, fields));
        RedrawHalf();
        RebuildSteps();
    }

    // Boxes 10 to 18 at FieldValues[10..18] (canonical 1 to 9), 8a and 8b at [19] and [20], as the engine stores them.
    private static int FieldIndex(StripBox box) =>
        box.Canonical switch
        {
            "8a" => 19,
            "8b" => 20,
            _ => int.Parse(box.Canonical, System.Globalization.CultureInfo.InvariantCulture) + 9,
        };

    private void RebuildSteps()
    {
        Steps.Clear();
        List<StripStep> listed = [.. _owned.Where(s => IsTimelineKind(s.Kind)), .. _external.Where(s => IsTimelineKind(s.Kind))];
        foreach (StripStep step in StripViewAtTime.FiringOrder(listed))
        {
            var row = new FlightStripStepRowViewModel(this, step, StripViewAtTime.FiringTime(step) == _viewTime);
            if ((_rowError is { } refused) && ReferenceEquals(refused.Step, step))
            {
                row.TimeError = refused.Error;
            }

            Steps.Add(row);
        }

        _rowError = null;
        HasNoSteps = Steps.Count == 0;
        HasLockedRows = Steps.Any(s => s.IsLocked);
    }

    private void OnDocumentReplaced(object? sender, EventArgs e) => Reload();

    private void OnSelectionSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScenarioAircraftViewModel.Selected))
        {
            Reload();
        }
    }
}

internal static partial class FlightStripEditorViewModelLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Flight strip editor on {Callsign}: {Owned} owned steps, {Locked} locked")]
    internal static partial void FlightStripEditorOnOwnedSteps(this ILogger logger, string callsign, int owned, int locked);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Flight strip editor on {Callsign}: {Verb} preset {PresetId} has no firing time")]
    internal static partial void FlightStripEditorOnPresetHas(this ILogger logger, string callsign, string verb, string? presetId);
}
