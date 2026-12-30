using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <remarks>
/// Movement-area marks and gate areas: the selected taxiway's mark is set in the Properties panel (<see cref="MarkPanel"/>) and kept in
/// the editor, never fed to the sim's classification, until Write sidecar writes the marks into the airport's sidecar in
/// the YAAT source checkout (<see cref="AirportSidecarWriter"/>). Unwritten marks are asked about before the window
/// closes or another map opens, as are unwritten gate-area edits (AirportEditorViewModel.GateAreas.cs), corner fillet
/// override edits (AirportEditorViewModel.Fillets.cs) and helipad flags (AirportEditorViewModel.Helipads.cs).
/// </remarks>
public sealed partial class AirportEditorViewModel
{
    private static readonly IReadOnlyDictionary<string, MovementAreaMark> NoMarks = new Dictionary<string, MovementAreaMark>();

    private readonly Dictionary<string, MovementAreaMark> _pendingMarks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _markNotes = new(StringComparer.OrdinalIgnoreCase);

    // The marks the airport's sidecar in the checkout gives today (the file Write sidecar writes), or null to read the
    // app's loaded catalog when no checkout is chosen or the file cannot be read.
    private Dictionary<string, MovementAreaMark>? _baseline;

    // What the baseline was read for: the checkout folder and the airport; reread when either changes.
    private bool _baselineRead;
    private string? _baselineFolder;
    private string? _baselineAirport;
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _otherListings = new Dictionary<string, IReadOnlyList<string>>();
    private MovementAreaClassification? _classification;
    private AirportGroundLayout? _classifiedLayout;

    /// <summary>Gets or sets where Write sidecar finds the YAAT source checkout; the window reads it from the preferences.</summary>
    public Func<string?> SidecarCheckoutFolder { get; set; } = () => null;

    /// <summary>
    /// Gets a value indicating whether marks, gate-area edits, corner fillet override edits or helipad flags are set that
    /// Write sidecar has not written.
    /// </summary>
    public bool HasUnwrittenSidecarChanges =>
        (_pendingMarks.Count > 0) || HasUnwrittenAreaEdits || HasUnwrittenFilletEdits || (_pendingHelipads.Count > 0);

    /// <summary>Gets the kinds of edit Write sidecar has not written, for the unwritten-sidecar question.</summary>
    public UnwrittenSidecarKinds UnwrittenSidecarKinds =>
        (_pendingMarks.Count > 0 ? UnwrittenSidecarKinds.MovementMarks : UnwrittenSidecarKinds.None)
        | (HasUnwrittenAreaEdits ? UnwrittenSidecarKinds.GateAreas : UnwrittenSidecarKinds.None)
        | (HasUnwrittenFilletEdits ? UnwrittenSidecarKinds.CornerFillets : UnwrittenSidecarKinds.None)
        | (_pendingHelipads.Count > 0 ? UnwrittenSidecarKinds.Helipads : UnwrittenSidecarKinds.None);

    /// <summary>Gets the marks Write sidecar would write: each touched taxiway and its mark (Inferred clears it).</summary>
    public IReadOnlyDictionary<string, MovementAreaMark> PendingMarks => _pendingMarks;

    /// <summary>Gets the map's marked taxiways and their marks, unwritten or the sidecar's, for the map's tint.</summary>
    public IReadOnlyDictionary<string, MovementAreaMark> TaxiwayMarks { get; private set; } = NoMarks;

    /// <summary>Gets the movement-area section for the selected taxiway, or null when no taxiway is selected.</summary>
    public AirportEditorMarkPanel? MarkPanel { get; private set; }

    /// <summary>Why a taxiway name cannot be marked (A4), or null when it can.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The refusal, or null.</returns>
    public string? MarkRefusal(string name)
    {
        if (Document is not { } doc)
        {
            return "No map is open.";
        }

        bool? inLayout = Classification() is { } classification ? classification.DerivedRule(name) is not null : null;
        return AirportEditorMarkText.Refusal(name, doc.Features.Select(f => (f.FeatureType ?? "", AirportEditorScene.NameOf(f))), inLayout);
    }

    /// <summary>Marks a taxiway, as its Properties-panel choice does; a refused name is left as it was.</summary>
    /// <param name="name">The taxiway.</param>
    /// <param name="mark">The mark; Inferred removes it from both sidecar lists on Write sidecar.</param>
    /// <returns>The refusal, or null when the mark was set.</returns>
    public string? SetMovementMark(string name, MovementAreaMark mark)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (MarkRefusal(name) is { } refusal)
        {
            return refusal;
        }

        RecordMark(name, mark);
        RebuildMarkPanel();
        return null;
    }

    /// <summary>
    /// Write sidecar: writes the unwritten marks, gate-area edits, corner fillet override edits and helipad flags into the
    /// airport's sidecar in the checkout. The status line says what was written and that the precompute check is due, or why nothing was (no
    /// checkout, no airport, a sidecar that does not parse); a refused write keeps the edits. An override edit the latest
    /// fillet report rejected is left out, its corner kept in the file as it was, and the status line names it. After a write
    /// the override baseline is reread from the file.
    /// </summary>
    /// <returns>True when the edits were written (or there was nothing to write).</returns>
    public async Task<bool> WriteSidecarNowAsync() => (await WriteWhenCheckedAsync()).Written;

    // Waits for the pending check, then writes: whether the edits were written, and whether fillet edits were left out
    // (a failed check, or overrides the check rejected).
    private async Task<(bool Written, bool LeftFilletsOut)> WriteWhenCheckedAsync()
    {
        EnsureBaseline();
        while (!ValidationLoad.IsCompleted)
        {
            await ValidationLoad;
        }

        return WriteSidecarCore();
    }

    // The write itself, once the check of the current map and draft has landed.
    private (bool Written, bool LeftFilletsOut) WriteSidecarCore()
    {
        EnsureBaseline();
        DropGoneHelipads();
        (IReadOnlyList<CornerFilletEdit> fillets, string filletStatus) = WritableFilletEdits();
        var edits = new AirportSidecarEdits(_pendingMarks, PendingAreaEdits, fillets, _pendingHelipads);
        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(SidecarCheckoutFolder(), AirportId, _imageryArtccId, edits);
        if (result.Status is not (SidecarWriteStatus.Written or SidecarWriteStatus.NothingToWrite or SidecarWriteStatus.Unchanged))
        {
            StatusText = result.Message;
            return (false, false);
        }

        string written = result.Written ? AirportEditorPromptText.SidecarWritten(result.RelativePath ?? result.FilePath ?? "") : result.Message;
        StatusText = string.Join(" ", [written, .. result.AlsoListed]) + filletStatus;
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.WriteSidecarFor(AirportId, result.Status, result.FilePath);
        }

        _pendingMarks.Clear();
        _areaDrafts.Clear();
        _pendingHelipads.Clear();
        ReloadFilletBaseline();
        LoadBaseline();
        RefreshMarks();
        RebuildMarkPanel();
        RebuildGateAreaPanel();
        return (true, filletStatus.Length > 0);
    }

    [RelayCommand(CanExecute = nameof(HasUnwrittenSidecarChanges))]
    private async Task WriteSidecar() => await WriteSidecarNowAsync();

    // True when no unwritten sidecar edits are lost by going on: none, the user discarded them, or Write sidecar wrote them.
    private async Task<bool> ResolveUnwrittenSidecarAsync(bool closing)
    {
        EnsureBaseline();
        if (!HasUnwrittenSidecarChanges)
        {
            return true;
        }

        UnsavedSidecarChoice choice = await _prompts.AskUnsavedSidecarAsync(AirportId ?? MapName(), closing);
        if (choice == UnsavedSidecarChoice.Write)
        {
            // A write that left fillet edits out keeps the window, and its status line says what was left out.
            (bool written, bool leftFilletsOut) = await WriteWhenCheckedAsync();
            return written && (!leftFilletsOut);
        }

        if (choice == UnsavedSidecarChoice.Discard)
        {
            _pendingMarks.Clear();
            DiscardAreaEdits();
            DiscardFilletEdits();
            DiscardHelipadEdits();
            RefreshMarks();
            RebuildMarkPanel();
            RebuildGateAreaPanel();
            return true;
        }

        return false;
    }

    // A newly opened map starts with no marks of its own.
    private void ForgetMarks()
    {
        _pendingMarks.Clear();
        _markNotes.Clear();
        _sessionMarked.Clear();
        _baseline = null;
        _baselineRead = false;
        ClearValidation();
        ForgetAreas();
        ForgetHelipads();
    }

    // Rereads the baseline when the checkout folder or the airport changed since it was read; the fillet draft is rebased
    // onto the new override baseline then, but not on the first read after an open, which reads its own.
    private void EnsureBaseline()
    {
        string? folder = SidecarCheckoutFolder()?.Trim();
        bool current =
            string.Equals(folder, _baselineFolder, StringComparison.Ordinal) && string.Equals(AirportId, _baselineAirport, StringComparison.Ordinal);
        if ((!_baselineRead) || (!current))
        {
            bool rebase = _baselineRead;
            HashSet<string> helipads = EffectiveHelipads();
            LoadBaseline();
            if (rebase)
            {
                RebaseFilletDraft();
                if (!helipads.SetEquals(EffectiveHelipads()))
                {
                    StartValidation(debounce: true);
                }
            }
        }
    }

    // Reads the baseline from the checkout's target sidecar, the same file Write sidecar chooses, and the other sidecars
    // of the airport that list names; a pending mark the new baseline already gives is no longer pending.
    private void LoadBaseline()
    {
        string? folder = SidecarCheckoutFolder()?.Trim();
        _baselineRead = true;
        _baselineFolder = folder;
        _baselineAirport = AirportId;
        IReadOnlyDictionary<string, MovementAreaMark>? read = AirportSidecarWriter.ReadMovementMarks(folder, AirportId, _imageryArtccId);
        _baseline = read is null ? null : new Dictionary<string, MovementAreaMark>(read, StringComparer.OrdinalIgnoreCase);
        _otherListings = AirportSidecarWriter.ReadOtherListings(folder, AirportId, _imageryArtccId);
        List<string> settled = [.. _pendingMarks.Where(pair => pair.Value == BaselineMark(pair.Key)).Select(pair => pair.Key)];
        foreach (string name in settled)
        {
            _pendingMarks.Remove(name);
        }

        LoadHelipadBaseline();
        LoadAreaBaseline();
        if (settled.Count > 0)
        {
            RefreshMarks();
        }

        AreasChanged();
    }

    // The taxiway whose notes the latest undo step records while they are typed: later keystrokes join that step.
    private string? _noteStepTaxiway;

    // Every taxiway marked since the map opened: each undo snapshot holds the mark each of them has.
    private readonly HashSet<string> _sessionMarked = new(StringComparer.OrdinalIgnoreCase);

    // A mark is one undo step, "Mark {taxiway} {Movement|Non-movement|Inferred}"; picking the mark it has records nothing.
    private void RecordMark(string name, MovementAreaMark mark)
    {
        string key = name.Trim().ToUpperInvariant();
        if (mark == MarkOf(key))
        {
            return;
        }

        if (Document is { } document)
        {
            _sessionMarked.Add(key);
            _undo.Record($"Mark {key} {MarkStepName(mark)}", Snapshot(document, _filletDraft));
            _noteStepTaxiway = null;
        }

        if (mark == SidecarMarkOf(key))
        {
            _pendingMarks.Remove(key);
        }
        else
        {
            _pendingMarks[key] = mark;
        }

        RefreshMarks();
        RefreshEditState();
    }

    private static string MarkStepName(MovementAreaMark mark) =>
        mark switch
        {
            MovementAreaMark.MovementArea => "Movement",
            MovementAreaMark.NonMovement => "Non-movement",
            MovementAreaMark.Inferred => "Inferred",
            _ => throw new ArgumentOutOfRangeException(nameof(mark), mark, "not a movement-area mark"),
        };

    // A note edit is one undo step, "Mark note on {taxiway}": the keystrokes typed into one taxiway's notes with no other
    // step between them join the step the first one recorded.
    private void RecordNote(string name, string notes)
    {
        if (notes == _markNotes.GetValueOrDefault(name, ""))
        {
            return;
        }

        string description = $"Mark note on {name}";
        bool typing = (_noteStepTaxiway == name) && (_undo.NextUndoDescription == description) && (!_undo.CanRedo);
        if ((!typing) && (Document is { } document))
        {
            _undo.Record(description, Snapshot(document, _filletDraft));
            _noteStepTaxiway = name;
        }

        _markNotes[name] = notes;
        RefreshEditState();
    }

    // One undo step's snapshot: the mark each taxiway marked since the open has now (unwritten or the sidecar's), and the
    // notes.
    private AirportEditorState Snapshot(AirportMapDocument document, CornerFilletOverrides fillets)
    {
        var marks = new Dictionary<string, MovementAreaMark>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in _sessionMarked.Union(_pendingMarks.Keys, StringComparer.OrdinalIgnoreCase))
        {
            marks[name] = MarkOf(name);
        }

        return new AirportEditorState(document, fillets, marks, new Dictionary<string, string>(_markNotes, StringComparer.OrdinalIgnoreCase));
    }

    // An undo or a redo puts the snapshot's marks and notes back; a mark the sidecar already gives is not unwritten, and a
    // taxiway first marked after the snapshot keeps the mark it has.
    private void RestoreMarks(AirportEditorState state)
    {
        EnsureBaseline();
        _noteStepTaxiway = null;
        foreach ((string name, MovementAreaMark mark) in state.Marks)
        {
            if (mark == BaselineMark(name))
            {
                _pendingMarks.Remove(name);
            }
            else
            {
                _pendingMarks[name] = mark;
            }
        }

        _markNotes.Clear();
        foreach ((string name, string notes) in state.Notes)
        {
            _markNotes[name] = notes;
        }
    }

    private void RefreshMarks()
    {
        var marks = new Dictionary<string, MovementAreaMark>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in TaxiwayNames())
        {
            MovementAreaMark mark = MarkOf(name);
            if (mark != MovementAreaMark.Inferred)
            {
                marks[name] = mark;
            }
        }

        TaxiwayMarks = marks.Count > 0 ? marks : NoMarks;
        OnPropertyChanged(nameof(TaxiwayMarks));
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        WriteSidecarCommand.NotifyCanExecuteChanged();
    }

    private IEnumerable<string> TaxiwayNames() =>
        Document is { } doc
            ? doc
                .Features.Where(f => f.FeatureType == "taxiway")
                .Select(AirportEditorScene.NameOf)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
            : [];

    private MovementAreaMark MarkOf(string name) => _pendingMarks.TryGetValue(name, out MovementAreaMark mark) ? mark : SidecarMarkOf(name);

    private MovementAreaMark SidecarMarkOf(string name)
    {
        EnsureBaseline();
        return BaselineMark(name);
    }

    // What the sidecar gives the name: the checkout's target sidecar when one is read, else the app's loaded catalog.
    private MovementAreaMark BaselineMark(string name)
    {
        if (_baseline is { } baseline)
        {
            return baseline.GetValueOrDefault(name, MovementAreaMark.Inferred);
        }

        if ((AirportId is not { } airport) || (NavigationDatabase.InstanceOrNull?.AirportSidecars is not { } sidecars))
        {
            return MovementAreaMark.Inferred;
        }

        if (sidecars.GetMovementAreaTaxiways(airport).Contains(name))
        {
            return MovementAreaMark.MovementArea;
        }

        return sidecars.GetNonMovementTaxilanes(airport).Contains(name) ? MovementAreaMark.NonMovement : MovementAreaMark.Inferred;
    }

    private void RebuildMarkPanel()
    {
        AirportEditorMarkPanel? panel = null;
        if ((SelectedFeature is { FeatureType: "taxiway" } feature) && (AirportEditorScene.NameOf(feature) is { } raw))
        {
            string name = raw.Trim().ToUpperInvariant();
            var state = new AirportEditorMarkState(
                name,
                Classification()?.DerivedRule(name),
                MarkRefusal(name),
                MarkOf(name),
                SidecarMarkOf(name),
                _markNotes.GetValueOrDefault(name, "")
            )
            {
                AlsoListed = [.. _otherListings.GetValueOrDefault(name, []).Select(file => AirportSidecarWriter.AlsoListedLine(name, file))],
            };
            panel = new AirportEditorMarkPanel(state, mark => RecordMark(name, mark), notes => RecordNote(name, notes));
        }

        MarkPanel = panel;
        OnPropertyChanged(nameof(MarkPanel));
    }

    // The inferred verdicts of the map, as the editor's last background validation built them: they stay in force while a
    // newer document's run is pending, so an edit never leaves a reader without a layout.
    private MovementAreaClassification? Classification() => _classification;

    // The map's layout, built with those verdicts; null until the first validation lands and after an open.
    private AirportGroundLayout? GateLayout() => _classifiedLayout;
}

internal static partial class AirportEditorViewModelSidecarLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Write sidecar for {Airport}: {Status} {Path}")]
    internal static partial void WriteSidecarFor(this ILogger logger, string? airport, SidecarWriteStatus status, string? path);
}
