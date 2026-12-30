using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Airport Editor's state: the open airport map, where it came from, the status line and the selected feature.
/// </summary>
/// <remarks>
/// The map is one immutable <see cref="AirportMapDocument"/> replaced whole, so an undo can hold earlier values. An open
/// that fails keeps the map that was open and shows why in <see cref="StatusText"/>. The one file it writes is the map
/// Export GeoJSON writes where the user picks, through <see cref="GeoJsonMapWriter.WriteFile"/>, which refuses the vNAS
/// cache; the cache is refreshed only by the downloader behind <see cref="AirportMapSourceLoader"/>. Unsaved edits are
/// asked about before the window closes (<see cref="CanCloseAsync"/>) and before another map opens over them.
/// </remarks>
public sealed partial class AirportEditorViewModel : ObservableObject, IAirportEditorEditTarget, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger("AirportEditorViewModel");

    // MapFeature.MinLineVertices, which is internal to Yaat.Sim: a line keeps at least two positions.
    private const int MinLineVertices = 2;

    // How long a run of edits settles before the map is validated again; an open is validated at once.
    private const int ValidationDebounceMilliseconds = 300;

    // The layout id a map with no airport of its own is parsed under.
    private const string MapLayoutId = "map";

    // The issue code a validation run that threw is published under.
    private const string ValidationFailureCode = "validation-failure";

    private readonly AirportMapSourceLoader _loader;
    private readonly IAirportEditorPrompts _prompts;
    private readonly IAirportImagerySource _imagery;
    private readonly string? _preferredArtccId;
    private readonly UndoStack<AirportEditorState> _undo = new();
    private AirportMapDocument? _cleanDocument;
    private string? _mapFilePath;
    private CancellationTokenSource? _openCts;
    private CancellationTokenSource? _imageryCts;
    private CancellationTokenSource? _validationCts;
    private string? _imageryArtccId;
    private AirportMapValidationResult? _validation;
    private AirportMapDocument? _validatedDocument;

    // The newest validation run; it alone ends IsValidating, so a run a newer edit cancelled leaves it set.
    private CancellationTokenSource? _latestValidation;

    // One parse runs at a time: a parse that has started cannot be stopped, so the next run waits for it to finish.
    private readonly Lock _parseGate = new();
    private Task _parseInFlight = Task.CompletedTask;

    // True while an open sets the map, so the set starts no debounced validation of its own: the open starts one once the
    // map's airport is known, and waits for it.
    private bool _openingDocument;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="AirportEditorViewModel"/> class.</summary>
    /// <param name="loader">Opens maps from the vNAS cache, a file or a folder.</param>
    /// <param name="prompts">The dialogs that ask for the airport, the file or the folder.</param>
    /// <param name="imagery">Gives the tower-cab image drawn under an open airport's map.</param>
    /// <param name="preferredArtccId">The ARTCC asked when no ARTCC boundary holds the map's centre, or null for none.</param>
    public AirportEditorViewModel(
        AirportMapSourceLoader loader,
        IAirportEditorPrompts prompts,
        IAirportImagerySource imagery,
        string? preferredArtccId
    )
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(imagery);
        _loader = loader;
        _prompts = prompts;
        _imagery = imagery;
        _preferredArtccId = preferredArtccId;
    }

    /// <summary>
    /// The open map's airport (FAA id), from the vNAS cache or the file stem (<see cref="AirportEditorAirportId"/>), or
    /// null when there is none and so no tower-cab image.
    /// </summary>
    [ObservableProperty]
    private string? _airportId;

    /// <summary>The open airport's tower-cab image, or null while none has arrived or there is none.</summary>
    [ObservableProperty]
    private TowerCabImage? _image;

    /// <summary>Whether imagery is shown; while off, no image is asked for and no tile is fetched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TilesActive))]
    private bool _showImagery = true;

    /// <summary>
    /// What vNAS answered for the open map's tower-cab image; the map's open resets it, and a request the toggle cancelled
    /// leaves it <see cref="AirportEditorVnasAnswer.Pending"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TilesActive))]
    private AirportEditorVnasAnswer _vnasAnswer = AirportEditorVnasAnswer.Unaskable;

    /// <summary>
    /// The vNAS download's progress line (<c>Downloading vNAS imagery: 40%</c>, or <c>… 12 MB</c> when the length is not
    /// given), or null when nothing is downloading.
    /// </summary>
    [ObservableProperty]
    private string? _imageryProgressText;

    /// <summary>Gets the latest image request, completed once its image is applied or dropped. Test seam.</summary>
    internal Task ImageryLoad { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets how a download's progress reaches the UI thread, or null for a <see cref="Progress{T}"/> made on the thread
    /// that asks (the UI thread). Test seam.
    /// </summary>
    internal Action<Action>? ProgressPost { get; init; }

    /// <summary>Gets the latest validation run, completed once its result is published or dropped. Test seam.</summary>
    internal Task ValidationLoad { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets how the debounce waits for the run of edits to settle, or null for <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.
    /// Test seam.
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task>? ValidationDelay { get; init; }

    /// <summary>
    /// Gets how the document is parsed and classified off the UI thread, or null for <see cref="ParseOffThread"/>. Test seam.
    /// </summary>
    internal Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>>? ValidationWork { get; init; }

    /// <summary>
    /// Gets the latest validation of the map: the layout, the issues and the stands no taxiway reaches, as the editor's
    /// background run found them. It stays published while a newer document's run is pending; <see cref="ValidatedDocument"/>
    /// names the document it was built from.
    /// </summary>
    public AirportMapValidationResult? Validation => _validation;

    /// <summary>
    /// Gets the document <see cref="Validation"/> and the movement-area verdicts were built from, or null before the first
    /// result: it stays the earlier document while a newer one's run is pending.
    /// </summary>
    public AirportMapDocument? ValidatedDocument => _validatedDocument;

    /// <summary>Whether the ground graph overlay and the issues panel are shown; off on construction, kept across opens.</summary>
    [ObservableProperty]
    private bool _showGraph;

    /// <summary>Whether a validation run is pending: from the edit or open that started it until it publishes or is dropped.</summary>
    [ObservableProperty]
    private bool _isValidating;

    /// <summary>Gets the latest validation's issues, one row each, and a row for each unreachable stand no issue names.</summary>
    public ObservableCollection<AirportEditorIssueRow> Issues { get; } = [];

    /// <summary>Gets how many rows <see cref="Issues"/> holds.</summary>
    public int IssueCount => Issues.Count;

    /// <summary>Gets a value indicating whether there is any issue, which turns the status bar's count amber.</summary>
    public bool HasIssues => IssueCount > 0;

    /// <summary>Gets the status bar's issue count: "No issues", "1 issue" or "{n} issues".</summary>
    public string IssueCountText => AirportEditorIssueRows.CountText(IssueCount);

    /// <summary>Gets the issues panel's header, "Issues ({n})".</summary>
    public string IssuesHeaderText => string.Create(CultureInfo.InvariantCulture, $"Issues ({IssueCount})");

    /// <summary>Gets a value indicating whether the latest validation found no layout: the map did not parse.</summary>
    public bool ParseFailed => (_validation is not null) && (_validation.Layout is null);

    /// <summary>Raised when an issue row asks the map to centre on its position.</summary>
    public event EventHandler<LatLon>? CenterOnRequested;

    /// <summary>The open map, or null before the first successful open: one immutable value, replaced whole.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFeature))]
    [NotifyPropertyChangedFor(nameof(TilesActive))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyPropertyChangedFor(nameof(HasMap))]
    private AirportMapDocument? _document;

    /// <summary>Gets a value indicating whether a map is open: the draw modes are off and the canvas shows a hint until one is.</summary>
    public bool HasMap => Document is not null;

    /// <summary>Gets whether the open map differs from the one last opened or exported.</summary>
    public bool IsDirty => (Document is not null) && (!ReferenceEquals(Document, _cleanDocument));

    /// <summary>
    /// Gets how an export counts the comment lines of the file it is about to overwrite; a test seam, set to a counter that
    /// throws to stand in for an unreadable destination.
    /// </summary>
    internal Func<string, MapCommentLines> CountDestinationComments { get; init; } = GeoJsonMapReader.CountFileCommentLines;

    /// <summary>
    /// The folder the last export wrote into, where an export of a map with no file of its own is prefilled; null before
    /// the first. The window keeps it across its windows for the app's run.
    /// </summary>
    [ObservableProperty]
    private string? _lastExportFolder;

    /// <summary>Gets the Undo button's tooltip, <c>Undo {edit}</c>, or null when there is nothing to undo.</summary>
    public string? UndoDescription => _undo.NextUndoDescription is { } edit ? $"Undo {edit}" : null;

    /// <summary>Gets the Redo button's tooltip, <c>Redo {edit}</c>, or null when there is nothing to redo.</summary>
    public string? RedoDescription => _undo.NextRedoDescription is { } edit ? $"Redo {edit}" : null;

    /// <summary>
    /// Gets a value indicating whether the USGS tiles are drawn and fetched: imagery on, a map open, and vNAS either cannot
    /// be asked or answered with no image.
    /// </summary>
    public bool TilesActive =>
        (ShowImagery) && (Document is not null) && (VnasAnswer is AirportEditorVnasAnswer.Unaskable or AirportEditorVnasAnswer.None);

    /// <summary>Where the open map came from: <c>{FAA} (vNAS cache)</c> or the file's path; empty before the first open.</summary>
    [ObservableProperty]
    private string _sourceLabel = "";

    /// <summary>The status line an export shows when the picked file is in the vNAS cache, before the picker opens again.</summary>
    public const string VnasCacheReadOnlyText = "The vNAS cache is read only: pick another file.";

    /// <summary>The status line: what the last open did, or why it opened nothing.</summary>
    [ObservableProperty]
    private string _statusText = "";

    /// <summary>The index of the selected feature in the open map's features, or null when nothing is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFeature))]
    private int? _selectedFeatureIndex;

    /// <summary>
    /// The index of the selected vertex in the selected feature's positions, or null when none is; choosing another
    /// feature or opening a map clears it.
    /// </summary>
    [ObservableProperty]
    private int? _selectedVertexIndex;

    /// <summary>
    /// What a left click on the map does; the HUD shows its <see cref="AirportEditorModes.Text"/>. An open returns it to
    /// Select, and an edit keeps it.
    /// </summary>
    [ObservableProperty]
    private AirportEditorMode _mode;

    /// <summary>
    /// Raised on the UI thread when a mode is picked (the same one included) or a map is opened: the canvas drops the
    /// drawing in progress, which only it holds.
    /// </summary>
    public event EventHandler? DrawingCancelRequested;

    /// <summary>
    /// Raised on the UI thread after each successful open, once <see cref="Document"/> holds the new map, so the view fits
    /// itself to it; a later change of the document that is not an open does not raise it.
    /// </summary>
    public event EventHandler? FitRequested;

    /// <summary>Gets the selected feature, or null when nothing is selected or the index is outside the open map.</summary>
    public MapFeature? SelectedFeature =>
        ((Document is { } document) && (SelectedFeatureIndex is int index) && (index >= 0) && (index < document.Features.Count))
            ? document.Features[index]
            : null;

    /// <summary>
    /// Gets the property panel's rows for the selection: empty when nothing is selected, else the feature's number, type,
    /// geometry and position count, the selected vertex's number and position, then its properties together with the
    /// supported keys of its type it lacks, in one ordinal key order. A key it lacks shows <c>null</c>. The name, and the
    /// keys of its type (<see cref="AirportEditorPropertyValues.IsEditable"/>), carry an editor that commits a value as one
    /// <c>Edit {key}</c> step. Rebuilt whenever the selection or the map changes.
    /// </summary>
    public IReadOnlyList<AirportEditorPropertyRow> SelectionRows { get; private set; } = [];

    /// <summary>Opens an airport's vNAS map from the cache.</summary>
    /// <param name="airportId">The airport's FAA or ICAO id.</param>
    /// <returns>A task that completes when the open has finished.</returns>
    public Task OpenAirportAsync(string airportId) => RunOpenAsync(ct => _loader.OpenFromCacheAsync(airportId, ct));

    /// <summary>Opens an airport-map file.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns>A task that completes when the open has finished.</returns>
    public Task OpenFilePathAsync(string path) => RunOpenAsync(ct => AirportMapSourceLoader.OpenFileAsync(path, ct));

    /// <summary>Opens the one combined <c>.geojson</c> a folder holds.</summary>
    /// <param name="folder">The folder's path.</param>
    /// <returns>A task that completes when the open has finished.</returns>
    public Task OpenFolderPathAsync(string folder) => RunOpenAsync(ct => AirportMapSourceLoader.OpenFolderAsync(folder, ct));

    /// <summary>
    /// Applies one edit to the open map as one undo step, keeping the selection where its feature and vertex still exist.
    /// Does nothing when no map is open or the edit returns the document it was given.
    /// </summary>
    /// <param name="description">The edit's name, as the Undo tooltip shows it (<c>Delete vertex</c>).</param>
    /// <param name="edit">Builds the new document from the open one.</param>
    public void ApplyEdit(string description, Func<AirportMapDocument, AirportMapDocument> edit)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(edit);
        if (Document is not { } before)
        {
            return;
        }

        AirportMapDocument after = edit(before);
        if (ReferenceEquals(after, before))
        {
            return;
        }

        _undo.Record(description, Snapshot(before, _filletDraft));
        ReplaceDocument(after);
    }

    /// <summary>Moves one vertex of a line as one <c>Move vertex</c> step; a move to where it already is records nothing.</summary>
    /// <param name="featureIndex">The line's index in the open map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    /// <param name="to">The vertex's new position.</param>
    public void MoveVertex(int featureIndex, int vertexIndex, MapPosition to) => Move("Move vertex", featureIndex, vertexIndex, to);

    /// <summary>Moves a point feature as one <c>Move feature</c> step; a move to where it already is records nothing.</summary>
    /// <param name="featureIndex">The point's index in the open map's features.</param>
    /// <param name="to">The point's new position.</param>
    public void MoveFeature(int featureIndex, MapPosition to) => Move("Move feature", featureIndex, 0, to);

    /// <summary>
    /// Inserts a vertex into a line's segment as one <c>Insert vertex</c> step: on segment k (from vertex k to vertex k + 1)
    /// the new vertex becomes vertex k + 1. Does nothing where <see cref="CanInsertVertex"/> is false.
    /// </summary>
    /// <param name="featureIndex">The line's index in the open map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The new vertex's position.</param>
    public void InsertVertex(int featureIndex, int segmentIndex, MapPosition at)
    {
        if (CanInsertVertex(featureIndex, segmentIndex, at))
        {
            ApplyEdit("Insert vertex", d => MapEdits.InsertVertex(d, featureIndex, segmentIndex + 1, at));
        }
    }

    /// <summary>
    /// Whether a vertex can be inserted on a line's segment at a position: the line has the segment and the position is on
    /// neither of its ends, which would repeat a vertex.
    /// </summary>
    /// <param name="featureIndex">The line's index in the open map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The new vertex's position.</param>
    /// <returns>True for a segment of a line and a position on neither of its ends.</returns>
    public bool CanInsertVertex(int featureIndex, int segmentIndex, MapPosition at) =>
        (IsSegmentOf(featureIndex, segmentIndex))
        && (Document!.Features[featureIndex].Coordinates[segmentIndex] != at)
        && (Document.Features[featureIndex].Coordinates[segmentIndex + 1] != at);

    /// <summary>Whether a line's vertex can be deleted: the line keeps at least its minimum two positions once it has gone.</summary>
    /// <param name="featureIndex">The line's index in the open map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    /// <returns>True when the vertex exists and the line has more than two positions.</returns>
    public bool CanDeleteVertex(int featureIndex, int vertexIndex) =>
        (LineAt(featureIndex) is { } line)
        && (vertexIndex >= 0)
        && (vertexIndex < line.Coordinates.Length)
        && (line.Coordinates.Length > MinLineVertices);

    /// <summary>Deletes a line's vertex as one <c>Delete vertex</c> step; does nothing where <see cref="CanDeleteVertex"/> is false.</summary>
    /// <param name="featureIndex">The line's index in the open map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the line's positions.</param>
    public void DeleteVertex(int featureIndex, int vertexIndex)
    {
        if (CanDeleteVertex(featureIndex, vertexIndex))
        {
            ApplyEdit("Delete vertex", d => MapEdits.DeleteVertex(d, featureIndex, vertexIndex));
        }
    }

    /// <summary>Deletes a feature as one <c>Delete feature</c> step; does nothing for a feature the map does not have.</summary>
    /// <param name="featureIndex">The feature's index in the open map's features.</param>
    public void DeleteFeature(int featureIndex)
    {
        if (FeatureAt(featureIndex) is not null)
        {
            ApplyEdit("Delete feature", d => MapEdits.DeleteFeature(d, featureIndex));
        }
    }

    /// <summary>Whether a taxiway can be split at a vertex: the feature is a taxiway line and the vertex is interior.</summary>
    /// <param name="featureIndex">The taxiway's index in the open map's features.</param>
    /// <param name="vertexIndex">The vertex's index in the taxiway's positions.</param>
    /// <returns>True for an interior vertex of a taxiway line.</returns>
    public bool CanSplitTaxiway(int featureIndex, int vertexIndex) =>
        (TaxiwayAt(featureIndex) is { } taxiway) && (vertexIndex >= 1) && (vertexIndex <= taxiway.Coordinates.Length - 2);

    /// <summary>
    /// Whether a taxiway can be split on a segment at a position: the feature is a taxiway line that has the segment, and the
    /// position is on neither of its ends.
    /// </summary>
    /// <param name="featureIndex">The taxiway's index in the open map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The position of the vertex the halves would share.</param>
    /// <returns>True for a segment of a taxiway line and a position on neither of its ends.</returns>
    public bool CanSplitTaxiwayAt(int featureIndex, int segmentIndex, MapPosition at) =>
        (TaxiwayAt(featureIndex) is not null) && (CanInsertVertex(featureIndex, segmentIndex, at));

    /// <summary>
    /// Splits a taxiway at an interior vertex into two that share it, as one <c>Split taxiway</c> step, leaving the first half
    /// selected; does nothing where <see cref="CanSplitTaxiway"/> is false.
    /// </summary>
    /// <param name="featureIndex">The taxiway's index in the open map's features.</param>
    /// <param name="vertexIndex">The interior vertex to split at.</param>
    public void SplitTaxiway(int featureIndex, int vertexIndex)
    {
        if (CanSplitTaxiway(featureIndex, vertexIndex))
        {
            ApplySplit(featureIndex, d => MapEdits.SplitTaxiway(d, featureIndex, vertexIndex).Document);
        }
    }

    /// <summary>
    /// Inserts a vertex on a taxiway's segment and splits the taxiway there, as one <c>Split taxiway</c> step, leaving the first
    /// half selected; does nothing where <see cref="CanSplitTaxiwayAt"/> is false.
    /// </summary>
    /// <param name="featureIndex">The taxiway's index in the open map's features.</param>
    /// <param name="segmentIndex">The segment's index, its first vertex's index.</param>
    /// <param name="at">The position of the vertex the halves share.</param>
    public void SplitTaxiwayAt(int featureIndex, int segmentIndex, MapPosition at)
    {
        if (CanSplitTaxiwayAt(featureIndex, segmentIndex, at))
        {
            int vertex = segmentIndex + 1;
            ApplySplit(featureIndex, d => MapEdits.SplitTaxiway(MapEdits.InsertVertex(d, featureIndex, vertex, at), featureIndex, vertex).Document);
        }
    }

    /// <summary>Picks the mode a toolbar button or its key names, dropping a drawing in progress; does nothing with no map open.</summary>
    /// <param name="mode">The mode.</param>
    public void PickMode(AirportEditorMode mode)
    {
        if (!HasMap)
        {
            return;
        }

        Mode = mode;
        DrawingCancelRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns a draw or place mode to Select, as Esc does once no drawing is in progress.</summary>
    /// <returns>True when the mode was a draw or place mode; false in Select, where Esc clears the selection instead.</returns>
    public bool ReturnToSelect()
    {
        if (Mode == AirportEditorMode.Select)
        {
            return false;
        }

        Mode = AirportEditorMode.Select;
        return true;
    }

    /// <summary>
    /// Adds a new feature at the end of the open map as one step (<c>Draw taxiway</c>, <c>Draw runway</c>, <c>Place parking</c>,
    /// <c>Place spot</c> or <c>Place helipad</c>), named with its type's prefix and the lowest positive number no feature's
    /// name carries after that prefix (<c>TWY1</c>), and selects it with no vertex. Does nothing when no map is open.
    /// </summary>
    /// <param name="featureType">The feature's type: taxiway, runway, parking, spot or helipad.</param>
    /// <param name="positions">Its positions: at least two for a taxiway or a runway, one for a point.</param>
    /// <exception cref="InvalidOperationException">The editor does not create features of that type.</exception>
    /// <exception cref="ArgumentException">The positions do not fit the type's geometry.</exception>
    public void AddFeature(string featureType, ImmutableArray<MapPosition> positions)
    {
        ArgumentException.ThrowIfNullOrEmpty(featureType);
        (string prefix, string description) = AirportEditorModes.NewFeatureStyle(featureType);
        if (Document is not { } before)
        {
            return;
        }

        string name = NextFeatureName(before, prefix);
        int index = before.Features.Count;
        ApplyEdit(description, d => MapEdits.AddFeature(d, MapEdits.NewFeature(d, featureType, name, positions), null));
        if (!ReferenceEquals(before, Document))
        {
            SelectedFeatureIndex = index;
            SelectedVertexIndex = null;
        }
    }

    /// <summary>
    /// Export GeoJSON: asks where to write the open map in a save picker, prefilled with the map's file (the opened one, or
    /// the last export's), else <c>{FAA}.geojson</c> in the last export folder. Before overwriting a file whose text holds
    /// comment lines it asks whether to overwrite it, pick another file, or stop; a file in the vNAS cache is refused (the
    /// status line says why) and the picker opens again. A written map is no longer unsaved.
    /// </summary>
    /// <returns>True when the map was written; false when no map is open, the user cancelled, or the write failed.</returns>
    public async Task<bool> ExportAsync()
    {
        if (Document is not { } document)
        {
            return false;
        }

        string suggested = SuggestedExportPath();
        while (true)
        {
            string? path = await _prompts.PickExportFileAsync(suggested);
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            if (GeoJsonMapWriter.IsInVnasCache(path))
            {
                StatusText = VnasCacheReadOnlyText;
                suggested = FallbackExportPath();
                continue;
            }

            MapOverwriteChoice choice = await ConfirmOverwriteAsync(path);
            if (choice == MapOverwriteChoice.Overwrite)
            {
                return WriteExport(document, path);
            }

            if (choice == MapOverwriteChoice.Cancel)
            {
                return false;
            }

            suggested = path;
        }
    }

    /// <summary>
    /// Whether the window may close: at once with no unsaved work; otherwise as the user answers
    /// "Export your changes to {name} before closing?" (Export... closes once the export wrote the map).
    /// </summary>
    /// <returns>True to close; false to stay open with the edits.</returns>
    public Task<bool> CanCloseAsync() => ResolveUnsavedWorkAsync(openingName: null);

    /// <summary>Cancels an open in flight; a later open does nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Cancelled, not disposed: the open in flight disposes its own source once it has finished.
        _disposed = true;
        _openCts?.Cancel();
        _openCts = null;
        _imageryCts?.Cancel();
        _imageryCts = null;
        _validationCts?.Cancel();
        _validationCts = null;
        _probeCts?.Cancel();
        _probeCts = null;
    }

    partial void OnDocumentChanged(AirportMapDocument? value)
    {
        RebuildSelectionRows();
        RefreshMarks();
        RefreshAreaTint();
        RefreshEditState();
        if (!_openingDocument)
        {
            StartValidation(debounce: true);
        }
    }

    // The undo and redo state follows the stack, and Delete follows the selection and the map.
    private void RefreshEditState()
    {
        OnPropertyChanged(nameof(UndoDescription));
        OnPropertyChanged(nameof(RedoDescription));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        ExportMapCommand.NotifyCanExecuteChanged();
    }

    // Turned on, vNAS is asked again only when it has not answered (the toggle cancelled the request); turned off, a
    // request in flight is dropped with its progress line.
    partial void OnShowImageryChanged(bool value)
    {
        if (!value)
        {
            _imageryCts?.Cancel();
            _imageryCts = null;
            ImageryProgressText = null;
        }
        else if (VnasAnswer == AirportEditorVnasAnswer.Pending)
        {
            StartImageryRequest();
        }
    }

    // Another feature's vertices are not this one's, so a change of feature drops the vertex.
    partial void OnSelectedFeatureIndexChanged(int? value)
    {
        SelectedVertexIndex = null;
        RebuildSelectionRows();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedVertexIndexChanged(int? value)
    {
        RebuildSelectionRows();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private bool CanUndo() => _undo.CanUndo;

    private bool CanRedo() => _undo.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if ((Document is { } current) && (_undo.Undo(Snapshot(current, _filletDraft)) is { } before))
        {
            RestoreState(before);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if ((Document is { } current) && (_undo.Redo(Snapshot(current, _filletDraft)) is { } after))
        {
            RestoreState(after);
        }
    }

    // An undo or a redo: the draft is restored first without a run of its own, then the marks and notes, then the document
    // when it differs, so one validation run covers both halves; the marks' tint and panel follow the restored state.
    private void RestoreState(AirportEditorState state)
    {
        bool draftChanged = !ReferenceEquals(state.Fillets, _filletDraft);
        if (draftChanged)
        {
            SetFilletDraft(state.Fillets);
        }

        RestoreMarks(state);
        bool documentChanged = !ReferenceEquals(state.Document, Document);
        if (documentChanged)
        {
            ReplaceDocument(state.Document);
        }

        RefreshMarks();
        RebuildMarkPanel();
        if (documentChanged)
        {
            return;
        }

        RefreshEditState();
        if (draftChanged)
        {
            StartValidation(debounce: true);
        }
    }

    // A selected feature can go; a selected vertex only from a line that keeps its minimum once it has gone.
    private bool CanDeleteSelected()
    {
        if (SelectedFeature is not { } feature)
        {
            return false;
        }

        if (SelectedVertexIndex is not int vertex)
        {
            return true;
        }

        return (string.Equals(feature.GeometryType, "LineString", StringComparison.Ordinal))
            && (vertex >= 0)
            && (vertex < feature.Coordinates.Length)
            && (feature.Coordinates.Length > MinLineVertices);
    }

    // The selected vertex, or else the selected feature; the deleted vertex leaves its feature selected.
    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private void DeleteSelected()
    {
        if ((!CanDeleteSelected()) || (SelectedFeatureIndex is not int feature))
        {
            return;
        }

        if (SelectedVertexIndex is int vertex)
        {
            ApplyEdit("Delete vertex", d => MapEdits.DeleteVertex(d, feature, vertex));
            SelectedVertexIndex = null;
        }
        else
        {
            ApplyEdit("Delete feature", d => MapEdits.DeleteFeature(d, feature));
        }
    }

    // A move of a feature's vertex (vertex 0 of a point), recorded only when the position changes.
    private void Move(string description, int featureIndex, int vertexIndex, MapPosition to)
    {
        if ((FeatureAt(featureIndex) is not { GeometryType: not null } feature) || (vertexIndex < 0) || (vertexIndex >= feature.Coordinates.Length))
        {
            return;
        }

        if (feature.Coordinates[vertexIndex] != to)
        {
            ApplyEdit(description, d => MapEdits.MoveVertex(d, featureIndex, vertexIndex, to));
        }
    }

    // The split's halves are new features, so the selection repair cannot find the old one: the first half is selected.
    private void ApplySplit(int featureIndex, Func<AirportMapDocument, AirportMapDocument> split)
    {
        AirportMapDocument? before = Document;
        ApplyEdit("Split taxiway", split);
        if (!ReferenceEquals(before, Document))
        {
            SelectedFeatureIndex = featureIndex;
        }
    }

    // A name counts when the prefix, matched ignoring case, is followed by digits only: TWYA counts for nothing.
    private static string NextFeatureName(AirportMapDocument document, string prefix)
    {
        HashSet<int> used = [];
        foreach (MapFeature feature in document.Features)
        {
            if (NumberAfter(AirportEditorScene.NameOf(feature), prefix) is int number)
            {
                used.Add(number);
            }
        }

        int next = 1;
        while (used.Contains(next))
        {
            next++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{next}");
    }

    private static int? NumberAfter(string? name, string prefix) =>
        (name is not null)
        && (name.Length > prefix.Length)
        && (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        && (int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        && (number > 0)
            ? number
            : null;

    private MapFeature? FeatureAt(int featureIndex) =>
        ((Document is { } document) && (featureIndex >= 0) && (featureIndex < document.Features.Count)) ? document.Features[featureIndex] : null;

    private MapFeature? LineAt(int featureIndex) =>
        ((FeatureAt(featureIndex) is { } feature) && (string.Equals(feature.GeometryType, "LineString", StringComparison.Ordinal))) ? feature : null;

    private MapFeature? TaxiwayAt(int featureIndex) =>
        ((LineAt(featureIndex) is { } line) && (string.Equals(line.FeatureType, "taxiway", StringComparison.Ordinal))) ? line : null;

    private bool IsSegmentOf(int featureIndex, int segmentIndex) =>
        (LineAt(featureIndex) is { } line) && (segmentIndex >= 0) && (segmentIndex < line.Coordinates.Length - 1);

    // An edit, an undo or a redo: the selection stays on its feature (and vertex) when they still exist, else it clears.
    private void ReplaceDocument(AirportMapDocument next)
    {
        AirportMapDocument? previous = Document;
        MapFeature? selected = SelectedFeature;
        int? featureIndex = SelectedFeatureIndex;
        int? vertexIndex = SelectedVertexIndex;
        Document = next;
        if (KeptFeatureIndex(previous, next, featureIndex) is not int kept)
        {
            SelectedVertexIndex = null;
            SelectedFeatureIndex = null;
            return;
        }

        SelectedFeatureIndex = kept;
        MapFeature now = next.Features[kept];
        bool sameVertices = (ReferenceEquals(now, selected)) || (now.Coordinates.Length == selected?.Coordinates.Length);
        SelectedVertexIndex = ((sameVertices) && (vertexIndex is int v) && (v < now.Coordinates.Length)) ? v : null;
    }

    // With the feature count unchanged the edit kept every feature in place; otherwise the selected feature is looked up
    // by reference, so a delete before it moves the index and its own delete clears it.
    private static int? KeptFeatureIndex(AirportMapDocument? previous, AirportMapDocument next, int? featureIndex)
    {
        if ((previous is null) || (featureIndex is not int index) || (index < 0) || (index >= previous.Features.Count))
        {
            return null;
        }

        if (previous.Features.Count == next.Features.Count)
        {
            return index;
        }

        int found = next.Features.IndexOf(previous.Features[index], 0, next.Features.Count, ReferenceEqualityComparer.Instance);
        return (found >= 0) ? found : null;
    }

    private void RebuildSelectionRows()
    {
        NotifyHelipadSelection();
        if ((SelectedFeature is not { } feature) || (SelectedFeatureIndex is not int index) || (Document is not { } doc))
        {
            SelectionRows = [];
            OnPropertyChanged(nameof(SelectionRows));
            return;
        }

        AirportEditorPropertyEditor? EditorFor(string key, string text) =>
            AirportEditorPropertyValues.IsEditable(feature.FeatureType, key)
                ? new AirportEditorPropertyEditor(text, typed => CommitProperty(doc, index, key, typed))
                : null;
        SelectionRows = AirportEditorPropertyRows.Build(feature, index, doc.Features.Count, SelectedVertexIndex, EditorFor);
        OnPropertyChanged(nameof(SelectionRows));
        RebuildMarkPanel();
        RebuildGateAreaPanel();
    }

    // A text typed against a map that has since changed is dropped: its row was rebuilt with the map, so a late focus loss
    // of its box commits nothing.
    private string? CommitProperty(AirportMapDocument builtFor, int featureIndex, string key, string text)
    {
        if (!ReferenceEquals(Document, builtFor))
        {
            return null;
        }

        AirportEditorPropertyEdit edit = AirportEditorPropertyValues.ParseEdit(key, text);
        if (edit.Outcome == AirportEditorPropertyOutcome.Refused)
        {
            return edit.Error;
        }

        ApplyEdit($"Edit {key}", d => MapEdits.SetProperty(d, featureIndex, key, edit.Value));
        return null;
    }

    // Each open asks about unsaved work once the user has picked what to open, so a cancelled pick asks nothing.
    [RelayCommand]
    private async Task OpenFromCacheAsync()
    {
        string? airportId = await _prompts.AskAirportIdAsync();
        if ((!string.IsNullOrWhiteSpace(airportId)) && (await ResolveUnsavedWorkAsync(airportId.Trim().ToUpperInvariant())))
        {
            await OpenAirportAsync(airportId);
        }
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        string? path = await _prompts.PickMapFileAsync();
        if ((!string.IsNullOrWhiteSpace(path)) && (await ResolveUnsavedWorkAsync(Path.GetFileName(path))))
        {
            await OpenFilePathAsync(path);
        }
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        string? folder = await _prompts.PickMapFolderAsync();
        if ((!string.IsNullOrWhiteSpace(folder)) && (await ResolveUnsavedWorkAsync(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)))))
        {
            await OpenFolderPathAsync(folder);
        }
    }

    private bool HasDocument() => HasMap;

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task ExportMapAsync() => await ExportAsync();

    // True when nothing is lost by going on: no unsaved work, the user discarded it, or the export they chose wrote it;
    // then the same for the unwritten sidecar marks.
    private async Task<bool> ResolveUnsavedWorkAsync(string? openingName)
    {
        if (IsDirty)
        {
            UnsavedMapChoice choice = await _prompts.AskUnsavedMapChangesAsync(MapName(), openingName);
            bool goOn = choice switch
            {
                UnsavedMapChoice.Export => await ExportAsync(),
                UnsavedMapChoice.Discard => true,
                _ => false,
            };
            if (!goOn)
            {
                return false;
            }
        }

        return await ResolveUnwrittenSidecarAsync(openingName is null);
    }

    // The map's file name, else its airport, else where it came from.
    private string MapName()
    {
        string? fileName = _mapFilePath is { } path ? Path.GetFileName(path) : null;
        return (fileName is { Length: > 0 }) ? fileName : AirportId ?? SourceLabel;
    }

    // The map's own file, unless it is in the vNAS cache, which an export never writes.
    private string SuggestedExportPath() => ((_mapFilePath is { } path) && (!GeoJsonMapWriter.IsInVnasCache(path))) ? path : FallbackExportPath();

    // {FAA}.geojson in the last export folder, or the bare name when nothing has been exported yet.
    private string FallbackExportPath()
    {
        string fileName = $"{AirportId ?? "airport"}.geojson";
        return LastExportFolder is { Length: > 0 } folder ? Path.Combine(folder, fileName) : fileName;
    }

    // The destination's comment lines are read now, so a file edited since the map opened is judged as it is; one that
    // cannot be read is left to the write, which reports why.
    private async Task<MapOverwriteChoice> ConfirmOverwriteAsync(string path)
    {
        MapCommentLines comments;
        try
        {
            comments = CountDestinationComments(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CouldnTReadToCountIts(ex, path);

            return MapOverwriteChoice.Overwrite;
        }

        return comments.Count > 0 ? await _prompts.AskOverwriteCommentsAsync(Path.GetFileName(path), comments) : MapOverwriteChoice.Overwrite;
    }

    private bool WriteExport(AirportMapDocument document, string path)
    {
        try
        {
            GeoJsonMapWriter.WriteFile(document, path);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.ExportingTheAirportMapToFailed(ex, path);

            StatusText = $"Couldn't export to {path}: {ex.Message}";
            return false;
        }

        _cleanDocument = document;
        _mapFilePath = path;
        LastExportFolder = Path.GetDirectoryName(Path.GetFullPath(path));
        OnPropertyChanged(nameof(IsDirty));
        StatusText = $"Exported {document.Features.Count} features to {path}.";
        return true;
    }

    // A new open cancels the one in flight, whose outcome is then dropped, so the last open asked for is the one shown.
    private async Task RunOpenAsync(Func<CancellationToken, Task<AirportMapOpenOutcome>> open)
    {
        if (_disposed)
        {
            return;
        }

        // The replaced open's source is only cancelled here; that open disposes it once its own await has finished, so
        // no token is read after its source is disposed.
        _openCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _openCts = cts;
        AirportMapOpenOutcome outcome;
        try
        {
            outcome = await open(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            Interlocked.CompareExchange(ref _openCts, null, cts);
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }

        Apply(outcome);
        if (outcome is AirportMapOpenOutcome.Opened)
        {
            // The opened map is validated at once, so its graph and classification are there when the open returns.
            StartValidation(debounce: false);
            await ValidationLoad;
        }
    }

    private void Apply(AirportMapOpenOutcome outcome)
    {
        if (outcome is AirportMapOpenOutcome.Opened opened)
        {
            SelectedVertexIndex = null;
            SelectedFeatureIndex = null;
            _undo.Clear();
            Mode = AirportEditorMode.Select;
            DrawingCancelRequested?.Invoke(this, EventArgs.Empty);
            _cleanDocument = opened.Document;
            _mapFilePath = opened.FilePath;
            ForgetMarks();
            _openingDocument = true;
            try
            {
                Document = opened.Document;
            }
            finally
            {
                _openingDocument = false;
            }

            RefreshEditState();
            SourceLabel = opened.SourceLabel;
            SetImageryTarget(opened);
            ResetFilletDraft();
            LoadBaseline();
            RefreshMarks();
        }

        StatusText = outcome.Message;
        if (outcome is AirportMapOpenOutcome.Opened)
        {
            FitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    // An open starts the map's validation at once; an edit waits for the run of edits to settle. Either way the run in flight
    // is cancelled and its result dropped. The last result stays published meanwhile, cleared only by an open.
    private void StartValidation(bool debounce)
    {
        _validationCts?.Cancel();
        _validationCts = null;
        if ((_disposed) || (Document is not { } document))
        {
            _latestValidation = null;
            IsValidating = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _validationCts = cts;
        _latestValidation = cts;
        IsValidating = true;
        ValidationLoad = RunValidationAsync(ValidationTargetOf(document), cts, debounce);
    }

    // What a validation run of the document is for: its layout id, its airport and the draft overrides now.
    private AirportEditorValidationTarget ValidationTargetOf(AirportMapDocument document)
    {
        string? airport = AirportId;
        string layoutId = string.IsNullOrWhiteSpace(airport) ? MapLayoutId : airport.ToLowerInvariant();
        return new AirportEditorValidationTarget(document, layoutId, airport, FilletDraft, [.. EffectiveHelipads().Order(StringComparer.Ordinal)]);
    }

    private async Task RunValidationAsync(AirportEditorValidationTarget target, CancellationTokenSource cts, bool debounce)
    {
        try
        {
            if ((debounce) && (!await WaitsForTheRunOfEditsAsync(cts)))
            {
                return;
            }

            if ((await ParseInTurnAsync(target, cts) is { } outcome) && (IsCurrent(target, cts)))
            {
                PublishSafely(target, outcome);
            }
        }
        finally
        {
            // Not disposed: a later Cancel on a disposed source would throw.
            Interlocked.CompareExchange(ref _validationCts, null, cts);
            EndRun(cts);
        }
    }

    // The run's outcome, or null when a newer edit cancelled it before or during its parse.
    private async Task<AirportEditorValidationOutcome?> ParseInTurnAsync(AirportEditorValidationTarget target, CancellationTokenSource cts)
    {
        if (await StartParseInTurnAsync(target, cts) is not { } parse)
        {
            return null;
        }

        try
        {
            return await parse;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return FailedOutcome(target, ex);
        }
    }

    // Waits for the parse in flight, then starts this run's own unless a newer edit cancelled it meanwhile: of the runs
    // that waited, only the newest is still uncancelled, so only it parses next.
    private async Task<Task<AirportEditorValidationOutcome>?> StartParseInTurnAsync(AirportEditorValidationTarget target, CancellationTokenSource cts)
    {
        while (true)
        {
            (TaskCompletionSource? slot, Task running) = TakeParseSlot(cts);
            if (slot is not null)
            {
                return StartParseInSlot(target, slot, cts.Token);
            }

            if ((cts.IsCancellationRequested) || (!await FinishesAsync(running, cts)))
            {
                return null;
            }
        }
    }

    // Under the gate only the slot is taken: a placeholder becomes the parse in flight, and the work starts outside the gate.
    // A cancelled run takes nothing; while a parse runs, the caller gets it to wait on.
    private (TaskCompletionSource? Slot, Task Running) TakeParseSlot(CancellationTokenSource cts)
    {
        lock (_parseGate)
        {
            if (cts.IsCancellationRequested)
            {
                return (null, Task.CompletedTask);
            }

            if (!_parseInFlight.IsCompleted)
            {
                return (null, _parseInFlight);
            }

            var slot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _parseInFlight = slot.Task;
            return (slot, slot.Task);
        }
    }

    // The slot is released however the work ends: done, cancelled or thrown (a synchronous throw is a faulted task).
    private Task<AirportEditorValidationOutcome> StartParseInSlot(
        AirportEditorValidationTarget target,
        TaskCompletionSource slot,
        CancellationToken ct
    )
    {
        Task<AirportEditorValidationOutcome> parse = StartParse(target, ct);
        _ = parse.ContinueWith(_ => slot.TrySetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return parse;
    }

    private Task<AirportEditorValidationOutcome> StartParse(AirportEditorValidationTarget target, CancellationToken ct)
    {
        try
        {
            return (ValidationWork ?? ParseOffThread)(target, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Task.FromException<AirportEditorValidationOutcome>(ex);
        }
    }

    // True once the parse in flight has ended, however it ended; false when this run was cancelled while waiting.
    private static async Task<bool> FinishesAsync(Task running, CancellationTokenSource cts)
    {
        try
        {
            Task ended = running.ContinueWith(
                static _ => { },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
            await ended.WaitAsync(cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return false;
        }
    }

    // The newest run ending, published or dropped, ends the pending state; an older run's end leaves the newer one pending.
    private void EndRun(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_latestValidation, cts))
        {
            _latestValidation = null;
            IsValidating = false;
        }
    }

    [RelayCommand]
    private void CenterOnIssue(AirportEditorIssueRow? row)
    {
        if (row?.Position is { } at)
        {
            CenterOnRequested?.Invoke(this, at);
        }
    }

    // The rows follow the published result; the count, its text and the parse state with them.
    private void RefreshIssues()
    {
        Issues.Clear();
        foreach (AirportEditorIssueRow row in AirportEditorIssueRows.Build(_validation))
        {
            Issues.Add(row);
        }

        OnPropertyChanged(nameof(IssueCount));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IssueCountText));
        OnPropertyChanged(nameof(IssuesHeaderText));
        OnPropertyChanged(nameof(ParseFailed));
    }

    // Whether the run's result is the one to publish: not cancelled, the editor alive, and its document still the open one.
    private bool IsCurrent(AirportEditorValidationTarget target, CancellationTokenSource cts) =>
        (!cts.IsCancellationRequested) && (!_disposed) && (ReferenceEquals(Document, target.Document));

    // A run started by an edit is never awaited: a throw out of the panels a result refreshes would vanish, so it is logged.
    private void PublishSafely(AirportEditorValidationTarget target, AirportEditorValidationOutcome outcome)
    {
        try
        {
            Publish(target, outcome);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.PublishingSEditorValidationFailed(ex, target.LayoutId);
        }
    }

    // Live validation runs after every edit: a failure over user-edited input is reported as an issue, never thrown.
    private static AirportEditorValidationOutcome FailedOutcome(AirportEditorValidationTarget target, Exception ex)
    {
        Log.ValidatingForTheEditorFailed(ex, target.LayoutId);

        return new AirportEditorValidationOutcome(FailedValidation(ex), null);
    }

    // The result, the layout and the verdicts it carries, and the panels that read them: the previous result serves an edit
    // until the new one lands, so no reader sees a map without a layout.
    private void Publish(AirportEditorValidationTarget target, AirportEditorValidationOutcome outcome)
    {
        AirportGroundLayout? probedLayout = _validation?.Layout;
        _validatedDocument = target.Document;
        _classifiedLayout = outcome.Validation.Layout;
        _classification = outcome.Classification;
        _validation = outcome.Validation;
        SetFilletReport(outcome.Validation.Fillets, target, IsFailedCheck(outcome.Validation));
        ClearProbeUnlessLayout(probedLayout);
        RefreshIssues();
        OnPropertyChanged(nameof(ValidatedDocument));
        OnPropertyChanged(nameof(Validation));
        RefreshMarks();
        RefreshAreaTint();
        RebuildMarkPanel();
        RebuildGateAreaPanel();
    }

    // True once the run of edits settled; false when a newer document change cancelled this run's wait.
    private async Task<bool> WaitsForTheRunOfEditsAsync(CancellationTokenSource cts)
    {
        try
        {
            await (ValidationDelay ?? Task.Delay)(TimeSpan.FromMilliseconds(ValidationDebounceMilliseconds), cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return false;
        }
    }

    // A newly opened map starts with no result of the last one's: the graph, the verdicts and the issues go together, and
    // nothing of an edit clears them.
    private void ClearValidation()
    {
        AirportGroundLayout? probedLayout = _validation?.Layout;
        _validatedDocument = null;
        _classifiedLayout = null;
        _classification = null;
        _validation = null;
        SetFilletReport(FilletReport.Empty, null, false);
        ClearProbeUnlessLayout(probedLayout);
        RefreshIssues();
        OnPropertyChanged(nameof(ValidatedDocument));
        OnPropertyChanged(nameof(Validation));
    }

    // The shared parse: one validation of the document, and the movement-area verdicts built from the layout it produced.
    private static Task<AirportEditorValidationOutcome> ParseOffThread(AirportEditorValidationTarget target, CancellationToken ct) =>
        Task.Run(() => Parse(target), ct);

    private static AirportEditorValidationOutcome Parse(AirportEditorValidationTarget target)
    {
        LayoutInputs inputs = ValidationInputsOf(target);
        AirportMapValidationResult validation = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
        MovementAreaClassification? classification = validation.Layout is { } layout
            ? MovementAreaClassification.Build(layout, AirportSidecarCatalog.Empty)
            : null;
        return new AirportEditorValidationOutcome(validation, classification);
    }

    // The airport's per-airport inputs a validation run builds the layout with.
    private static LayoutInputs ValidationInputsOf(AirportEditorValidationTarget target)
    {
        string key = target.Airport ?? MapLayoutId;
        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        return new LayoutInputs(sidecars.GetStandLeadIns(key), null, sidecars.GetSpotEdges(key), target.CornerFillets, Helipads: target.Helipads);
    }

    // A check that failed, or a map that did not parse: its report judges no fillet override.
    private static bool IsFailedCheck(AirportMapValidationResult validation) =>
        validation.Issues.Any(issue => issue.Code is "parse-failure" or ValidationFailureCode);

    private static AirportMapValidationResult FailedValidation(Exception ex) =>
        new(null, [new AirportMapIssue(ValidationFailureCode, $"the map could not be validated: {ex.Message}", null)]);

    // The new map's airport and ARTCC; the last map's image is another airport's, so it goes (not disposed: a render
    // snapshot may still hold it) and the new one is asked for.
    private void SetImageryTarget(AirportMapOpenOutcome.Opened opened)
    {
        var bounds = AirportEditorBounds.Of(opened.Document.Features.SelectMany(f => f.Coordinates));
        LatLon? centre = bounds is null ? null : new LatLon((bounds.MinLat + bounds.MaxLat) / 2, (bounds.MinLon + bounds.MaxLon) / 2);
        AirportId = AirportEditorAirportId.Infer(opened.FaaCode, opened.SourceLabel, centre);
        _imageryArtccId = centre is { } at ? AirportEditorArtccResolver.Resolve(at, _preferredArtccId) : null;
        Image = null;
        ImageryProgressText = null;
        bool askable = (AirportId is not null) && (_imageryArtccId is not null);
        VnasAnswer = askable ? AirportEditorVnasAnswer.Pending : AirportEditorVnasAnswer.Unaskable;
        StartImageryRequest();
    }

    // A newer request cancels the older one, whose late image is then dropped; nothing is asked while imagery is off, vNAS
    // has answered, or the map has no airport or ARTCC.
    private void StartImageryRequest()
    {
        _imageryCts?.Cancel();
        _imageryCts = null;
        if ((_disposed) || (!ShowImagery) || (VnasAnswer != AirportEditorVnasAnswer.Pending))
        {
            return;
        }

        if ((AirportId is not { } airportId) || (_imageryArtccId is not { } artccId))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _imageryCts = cts;
        void onProgress(TowerCabDownloadProgress p) => OnImageryProgress(cts, p);
        IProgress<TowerCabDownloadProgress> progress = ProgressPost is { } post
            ? new PostedProgress(post, onProgress)
            : new Progress<TowerCabDownloadProgress>(onProgress);
        ImageryLoad = LoadImageryAsync(artccId, airportId, cts, progress);
    }

    // Only the current request's progress shows; a report posted after its answer or its cancel is dropped.
    private void OnImageryProgress(CancellationTokenSource cts, TowerCabDownloadProgress progress)
    {
        if ((ReferenceEquals(_imageryCts, cts)) && (!cts.IsCancellationRequested))
        {
            ImageryProgressText = AirportEditorImageryProgress.Text(progress);
        }
    }

    // The answer, unless a newer open, the toggle or the window's close dropped the request; a failure counts as None.
    private async Task LoadImageryAsync(string artccId, string airportId, CancellationTokenSource cts, IProgress<TowerCabDownloadProgress> progress)
    {
        TowerCabImage? image = null;
        try
        {
            image = await _imagery.GetAsync(artccId, airportId, progress, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.FailedToLoadTheTowerCab(ex, airportId, artccId);
        }
        finally
        {
            // Not disposed: a source with no timer holds nothing, and a later Cancel on a disposed one would throw.
            Interlocked.CompareExchange(ref _imageryCts, null, cts);
        }

        if (!cts.IsCancellationRequested)
        {
            Image = image;
            ImageryProgressText = null;
            VnasAnswer = image is null ? AirportEditorVnasAnswer.None : AirportEditorVnasAnswer.Image;
        }
    }

    // Runs each report through the post seam.
    private sealed class PostedProgress(Action<Action> post, Action<TowerCabDownloadProgress> handler) : IProgress<TowerCabDownloadProgress>
    {
        public void Report(TowerCabDownloadProgress value) => post(() => handler(value));
    }
}

/// <summary>What one Airport Editor validation run is of.</summary>
/// <param name="Document">The document to parse.</param>
/// <param name="LayoutId">The layout id the parser builds the map under: the airport's lower-case id, or <c>map</c>.</param>
/// <param name="Airport">The airport the run was started for, as the classification cache keys it, or null for none.</param>
/// <param name="CornerFillets">The corner fillet overrides the layout is built with: the editor's draft when the run started.</param>
/// <param name="Helipads">The parking names the layout builds as helipads: the effective set when the run started, ordered.</param>
internal sealed record AirportEditorValidationTarget(
    AirportMapDocument Document,
    string LayoutId,
    string? Airport,
    CornerFilletOverrides CornerFillets,
    IReadOnlyList<string> Helipads
);

/// <summary>One validation run's outcome: the map's validation, and the movement-area verdicts built from its layout.</summary>
/// <param name="Validation">The validation result.</param>
/// <param name="Classification">The movement-area verdicts, or null when the map did not parse.</param>
internal sealed record AirportEditorValidationOutcome(AirportMapValidationResult Validation, MovementAreaClassification? Classification);

/// <summary>How bad an Airport Editor issue is.</summary>
public enum AirportEditorIssueSeverity
{
    /// <summary>The map works but something in it is suspect.</summary>
    Warning,

    /// <summary>The map does not parse, or a stand cannot be reached.</summary>
    Error,
}

/// <summary>One row of the Airport Editor's issues panel.</summary>
/// <param name="Severity">How bad the issue is.</param>
/// <param name="Text">The issue's message.</param>
/// <param name="Position">Where the issue is on the map, or null when it names no place.</param>
public sealed record AirportEditorIssueRow(AirportEditorIssueSeverity Severity, string Text, LatLon? Position)
{
    /// <summary>Gets a value indicating whether the row is an error.</summary>
    public bool IsError => Severity == AirportEditorIssueSeverity.Error;

    /// <summary>Gets the row's severity word, "Error" or "Warning".</summary>
    public string SeverityText => IsError ? "Error" : "Warning";
}

/// <summary>Builds the Airport Editor's issue rows from a validation result.</summary>
internal static class AirportEditorIssueRows
{
    // The codes that mean the map, or a feature of it, could not be read at all.
    private static readonly HashSet<string> ErrorCodes = new(StringComparer.Ordinal)
    {
        "parse-failure",
        "validation-failure",
        "malformed-feature",
        "unknown-feature-type",
    };

    /// <summary>The rows: each issue in result order, then each unreachable stand whose node no issue names (by its node ids).</summary>
    /// <param name="validation">The result, or null for none.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<AirportEditorIssueRow> Build(AirportMapValidationResult? validation)
    {
        if (validation is null)
        {
            return [];
        }

        var rows = new List<AirportEditorIssueRow>(validation.Issues.Count + validation.DisconnectedStands.Count);
        var named = new HashSet<int>();
        foreach (AirportMapIssue issue in validation.Issues)
        {
            named.UnionWith(issue.NodeIds);
            rows.Add(new AirportEditorIssueRow(SeverityOf(issue, validation.Layout), TextOf(issue, validation.Layout), issue.Position));
        }

        foreach (GroundNode stand in validation.DisconnectedStands.Where(s => !named.Contains(s.Id)))
        {
            rows.Add(new AirportEditorIssueRow(AirportEditorIssueSeverity.Error, StandText(stand), stand.Position));
        }

        return rows;
    }

    /// <summary>The status bar's count: "No issues", "1 issue" or "{n} issues".</summary>
    /// <param name="count">How many issues there are.</param>
    /// <returns>The text.</returns>
    public static string CountText(int count) =>
        count switch
        {
            0 => "No issues",
            1 => "1 issue",
            _ => string.Create(CultureInfo.InvariantCulture, $"{count} issues"),
        };

    // An orphan node with a name reads as the feature it is ("Spot SPOT1 has no edges."); every other issue keeps the
    // validator's own text, including an orphan node with no name.
    private static string TextOf(AirportMapIssue issue, AirportGroundLayout? layout)
    {
        if ((issue.Code != "orphan-node") || (issue.NodeIds.Count != 1) || (layout is null))
        {
            return issue.Message;
        }

        return (layout.Nodes.TryGetValue(issue.NodeIds[0], out GroundNode? node)) && (!string.IsNullOrWhiteSpace(node.Name))
            ? $"{node.Type} {node.Name} has no edges."
            : issue.Message;
    }

    private static AirportEditorIssueSeverity SeverityOf(AirportMapIssue issue, AirportGroundLayout? layout) =>
        (ErrorCodes.Contains(issue.Code)) || ((issue.Code == "orphan-node") && (NamesAStand(issue, layout)))
            ? AirportEditorIssueSeverity.Error
            : AirportEditorIssueSeverity.Warning;

    private static bool NamesAStand(AirportMapIssue issue, AirportGroundLayout? layout) =>
        (layout is not null)
        && (issue.NodeIds.Count > 0)
        && (layout.Nodes.TryGetValue(issue.NodeIds[0], out GroundNode? node))
        && (node.Type is GroundNodeType.Parking or GroundNodeType.Spot or GroundNodeType.Helipad);

    private static string StandText(GroundNode stand) =>
        string.Create(CultureInfo.InvariantCulture, $"{stand.Type} {stand.Name ?? $"#{stand.Id}"} is not connected to the taxiway network");
}

/// <summary>What vNAS answered for an Airport Editor map's tower-cab image.</summary>
public enum AirportEditorVnasAnswer
{
    /// <summary>No request can be made: the map has no airport id or no ARTCC.</summary>
    Unaskable,

    /// <summary>Asked (or to be asked once imagery is on), no answer yet.</summary>
    Pending,

    /// <summary>vNAS has an image for the airport.</summary>
    Image,

    /// <summary>vNAS has no image for the airport, or the request failed.</summary>
    None,
}

/// <summary>The Airport Editor's vNAS download progress line.</summary>
internal static class AirportEditorImageryProgress
{
    private const long BytesPerMegabyte = 1024 * 1024;

    /// <summary>The line for a progress report: a percentage when the length is known, else whole megabytes.</summary>
    /// <param name="progress">The report.</param>
    /// <returns>The line.</returns>
    public static string Text(TowerCabDownloadProgress progress) =>
        progress.TotalBytes is long total and > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Downloading vNAS imagery: {Math.Min(100, progress.BytesRead * 100 / total)}%")
            : string.Create(CultureInfo.InvariantCulture, $"Downloading vNAS imagery: {progress.BytesRead / BytesPerMegabyte} MB");
}

/// <summary>One row of the Airport Editor's property panel.</summary>
/// <param name="Name">What the row shows: a fixed heading or a property's key.</param>
/// <param name="Value">The row's value as text.</param>
/// <remarks>Two rows are equal when they show the same name and value; the editor riding on a row is not compared.</remarks>
public sealed record AirportEditorPropertyRow(string Name, string Value)
{
    /// <summary>Gets the row's value editor, or null for a row the panel shows read-only.</summary>
    public AirportEditorPropertyEditor? Editor { get; init; }

    /// <summary>Gets a value indicating whether the panel edits the row's value.</summary>
    public bool IsEditable => Editor is not null;

    /// <summary>Whether another row shows the same name and value.</summary>
    /// <param name="other">The other row.</param>
    /// <returns>True when both rows show the same name and value.</returns>
    public bool Equals(AirportEditorPropertyRow? other) =>
        (other is not null)
        && (string.Equals(Name, other.Name, StringComparison.Ordinal))
        && (string.Equals(Value, other.Value, StringComparison.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Value);
}

/// <summary>Builds the Airport Editor's property panel rows for a selected feature.</summary>
internal static class AirportEditorPropertyRows
{
    private const string NullText = "null";

    /// <summary>Builds the rows of a selected feature.</summary>
    /// <param name="feature">The selected feature.</param>
    /// <param name="index">Its index in the map's features.</param>
    /// <param name="count">How many features the map has.</param>
    /// <param name="vertex">The selected vertex's index, or null for none; one outside the positions adds no rows.</param>
    /// <param name="editorFor">
    /// Gives a property row's editor from its key and text, or null when the row is read-only.
    /// </param>
    /// <returns>The rows, in panel order.</returns>
    public static IReadOnlyList<AirportEditorPropertyRow> Build(
        MapFeature feature,
        int index,
        int count,
        int? vertex,
        Func<string, string, AirportEditorPropertyEditor?> editorFor
    )
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        int positions = feature.Coordinates.Length;
        List<AirportEditorPropertyRow> rows =
        [
            new("Feature", string.Create(inv, $"{index + 1} of {count}")),
            new("Type", feature.FeatureType ?? "(none)"),
            new("Geometry", feature.GeometryType ?? "(none)"),
        ];
        if (positions > 0)
        {
            rows.Add(new("Positions", positions.ToString(inv)));
        }

        if ((vertex is int v) && (v >= 0) && (v < positions))
        {
            MapPosition at = feature.Coordinates[v];
            rows.Add(new("Vertex", string.Create(inv, $"{v + 1} of {positions}")));
            rows.Add(new("Position", string.Create(inv, $"{at.Lat:F7}, {at.Lon:F7}")));
        }

        foreach ((string key, JsonNode? value) in PropertyValues(feature.CloneProperties(), feature.FeatureType))
        {
            string text = TextOf(value);
            rows.Add(new(key, text) { Editor = editorFor(key, text) });
        }

        return rows;
    }

    // The feature's own property keys and the supported keys of its type it lacks, in one ordinal key order; a key it
    // lacks reads as null, so its row shows the value it would have.
    private static IEnumerable<(string Key, JsonNode? Value)> PropertyValues(JsonObject? properties, string? featureType)
    {
        var values = new Dictionary<string, (string Key, JsonNode? Value)>(StringComparer.OrdinalIgnoreCase);
        if (properties is not null)
        {
            foreach (KeyValuePair<string, JsonNode?> property in properties)
            {
                values[property.Key] = (property.Key, property.Value);
            }
        }

        foreach (string key in AirportEditorPropertyValues.SupportedKeys(featureType))
        {
            values.TryAdd(key, (key, null));
        }

        return values.Values.OrderBy(value => value.Key, StringComparer.Ordinal);
    }

    // A JSON string as itself, a null as "null", anything else as its JSON text.
    private static string TextOf(JsonNode? node) =>
        node switch
        {
            null => NullText,
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
            _ => node.ToJsonString(),
        };
}

/// <summary>
/// One undo step's snapshot of the Airport Editor: the open map, the draft corner fillet overrides, the unwritten
/// movement-area marks and the mark notes, restored together.
/// </summary>
/// <param name="Document">The open map.</param>
/// <param name="Fillets">The draft corner fillet overrides.</param>
/// <param name="Marks">
/// The mark of every taxiway marked since the map opened, unwritten or the sidecar's, by taxiway; a taxiway it lacks was
/// first marked after the snapshot and keeps its mark on a restore.
/// </param>
/// <param name="Notes">The mark notes, by taxiway.</param>
internal sealed record AirportEditorState(
    AirportMapDocument Document,
    CornerFilletOverrides Fillets,
    IReadOnlyDictionary<string, MovementAreaMark> Marks,
    IReadOnlyDictionary<string, string> Notes
);

internal static partial class AirportEditorViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read {Path} to count its comment lines before the export")]
    internal static partial void CouldnTReadToCountIts(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Exporting the airport map to {Path} failed")]
    internal static partial void ExportingTheAirportMapToFailed(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Publishing {Airport}'s editor validation failed")]
    internal static partial void PublishingSEditorValidationFailed(this ILogger logger, Exception ex, string airport);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Validating {Airport} for the editor failed")]
    internal static partial void ValidatingForTheEditorFailed(this ILogger logger, Exception ex, string airport);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load the tower-cab image for {AirportId} ({ArtccId})")]
    internal static partial void FailedToLoadTheTowerCab(this ILogger logger, Exception ex, string airportId, string artccId);
}
