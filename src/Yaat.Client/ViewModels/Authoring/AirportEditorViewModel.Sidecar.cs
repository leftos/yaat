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
/// closes or another map opens, as are unwritten gate-area edits (AirportEditorViewModel.GateAreas.cs).
/// </remarks>
public sealed partial class AirportEditorViewModel
{
    private static readonly IReadOnlyDictionary<string, MovementAreaMark> NoMarks = new Dictionary<string, MovementAreaMark>();

    private readonly Dictionary<string, MovementAreaMark> _pendingMarks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _markNotes = new(StringComparer.OrdinalIgnoreCase);
    private AirportMapDocument? _classifiedDocument;
    private string? _classifiedAirport;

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

    /// <summary>Gets a value indicating whether marks or gate-area edits are set that Write sidecar has not written.</summary>
    public bool HasUnwrittenSidecarChanges => (_pendingMarks.Count > 0) || HasUnwrittenAreaEdits;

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
    /// Write sidecar: writes the unwritten marks into the airport's sidecar in the checkout. The status line says what was
    /// written and that the precompute check is due, or why nothing was (no checkout, no airport, a sidecar that does not
    /// parse); a refused write keeps the marks.
    /// </summary>
    /// <returns>True when the marks were written (or there was nothing to write).</returns>
    public bool WriteSidecarNow()
    {
        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(
            SidecarCheckoutFolder(),
            AirportId,
            _imageryArtccId,
            _pendingMarks,
            PendingAreaEdits
        );
        if (result.Status is not (SidecarWriteStatus.Written or SidecarWriteStatus.NothingToWrite or SidecarWriteStatus.Unchanged))
        {
            StatusText = result.Message;
            return false;
        }

        string written = result.Written ? AirportEditorPromptText.SidecarWritten(result.RelativePath ?? result.FilePath ?? "") : result.Message;
        StatusText = string.Join(" ", [written, .. result.AlsoListed]);
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.LogInformation("Write sidecar for {Airport}: {Status} {Path}", AirportId, result.Status, result.FilePath);
        }

        _pendingMarks.Clear();
        _areaDrafts.Clear();
        LoadBaseline();
        RefreshMarks();
        RebuildMarkPanel();
        RebuildGateAreaPanel();
        return true;
    }

    [RelayCommand(CanExecute = nameof(HasUnwrittenSidecarChanges))]
    private void WriteSidecar() => WriteSidecarNow();

    // True when no unwritten marks are lost by going on: none, the user discarded them, or Write sidecar wrote them.
    private async Task<bool> ResolveUnwrittenSidecarAsync(bool closing)
    {
        if (!HasUnwrittenSidecarChanges)
        {
            return true;
        }

        UnsavedSidecarChoice choice = await _prompts.AskUnsavedSidecarAsync(AirportId ?? MapName(), closing);
        if (choice == UnsavedSidecarChoice.Write)
        {
            return WriteSidecarNow();
        }

        if (choice == UnsavedSidecarChoice.Discard)
        {
            _pendingMarks.Clear();
            DiscardAreaEdits();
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
        _baseline = null;
        _baselineRead = false;
        _classifiedDocument = null;
        _classification = null;
        _classifiedLayout = null;
        ForgetAreas();
    }

    // Rereads the baseline when the checkout folder or the airport changed since it was read.
    private void EnsureBaseline()
    {
        string? folder = SidecarCheckoutFolder()?.Trim();
        bool current =
            string.Equals(folder, _baselineFolder, StringComparison.Ordinal) && string.Equals(AirportId, _baselineAirport, StringComparison.Ordinal);
        if ((!_baselineRead) || (!current))
        {
            LoadBaseline();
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

        LoadAreaBaseline();
        if (settled.Count > 0)
        {
            RefreshMarks();
        }

        AreasChanged();
    }

    private void RecordMark(string name, MovementAreaMark mark)
    {
        string key = name.Trim().ToUpperInvariant();
        if (mark == SidecarMarkOf(key))
        {
            _pendingMarks.Remove(key);
        }
        else
        {
            _pendingMarks[key] = mark;
        }

        RefreshMarks();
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
            panel = new AirportEditorMarkPanel(state, mark => RecordMark(name, mark), notes => _markNotes[name] = notes);
        }

        MarkPanel = panel;
        OnPropertyChanged(nameof(MarkPanel));
    }

    // The inferred verdicts of the open map, built once per map and airport; never with the sidecar's lists or the editor's marks.
    private MovementAreaClassification? Classification()
    {
        if (Document is not { } doc)
        {
            return null;
        }

        if ((!ReferenceEquals(doc, _classifiedDocument)) || (!string.Equals(AirportId, _classifiedAirport, StringComparison.Ordinal)))
        {
            _classifiedDocument = doc;
            _classifiedAirport = AirportId;
            (_classifiedLayout, _classification) = BuildClassification(doc, AirportId);
        }

        return _classification;
    }

    // The open map's layout, built with its movement-area verdicts; null when it did not build.
    private AirportGroundLayout? GateLayout()
    {
        Classification();
        return _classifiedLayout;
    }

    private static (AirportGroundLayout? Layout, MovementAreaClassification? Classification) BuildClassification(
        AirportMapDocument document,
        string? airportId
    )
    {
        string id = string.IsNullOrWhiteSpace(airportId) ? "map" : airportId;
        try
        {
            AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
            var inputs = new LayoutInputs(sidecars.GetStandLeadIns(id), null, sidecars.GetSpotEdges(id), sidecars.GetCornerFillets(id));
            AirportGroundLayout layout = GeoJsonParser.Parse(id.ToLowerInvariant(), document.Write(), airportId, inputs);
            return (layout, MovementAreaClassification.Build(layout, AirportSidecarCatalog.Empty));
        }
        catch (Exception ex)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Building {Airport}'s layout for its movement-area verdicts failed", id);
            }

            return (null, null);
        }
    }
}
