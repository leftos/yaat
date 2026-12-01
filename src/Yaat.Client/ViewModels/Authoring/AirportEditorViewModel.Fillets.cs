using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The open map's corner fillet overrides: the set it started from, the draft every validation run uses, and its report;
/// and the Fillet mode's selected corner, its inspector and the list of overrides that match no corner.
/// </summary>
/// <remarks>
/// The selected corner is kept by its apex, taxiways and arm bearings and found again in each new report; a report
/// without it clears the selection. Leaving Fillet mode clears it too.
/// </remarks>
public sealed partial class AirportEditorViewModel
{
    /// <summary>The hint the Fillet section shows while no corner is selected.</summary>
    public const string FilletHintText = "Click a corner on the map to inspect it.";

    private CornerFilletOverrides _filletBaseline = CornerFilletOverrides.None;
    private CornerFilletOverrides _filletDraft = CornerFilletOverrides.None;
    private FilletReport _filletReport = FilletReport.Empty;
    private AirportEditorCornerKey? _selectedCorner;
    private AirportEditorCornerPanel? _cornerPanel;
    private IReadOnlyList<AirportEditorOrphanRow> _orphanRows = [];

    /// <summary>
    /// Gets the corner fillet overrides the open map started from, set on every open and reread after Write sidecar: the
    /// airport's sidecar in the checkout (<see cref="AirportSidecarWriter.ReadCornerFillets"/>) when one is set and readable,
    /// else the sidecar catalog's for its airport.
    /// </summary>
    public CornerFilletOverrides FilletBaseline => _filletBaseline;

    /// <summary>
    /// Gets the corner fillet overrides every validation run builds the layout with in place of the catalog's: the
    /// <see cref="FilletBaseline"/> on open, until <see cref="ReplaceFilletDraft"/> sets another.
    /// </summary>
    public CornerFilletOverrides FilletDraft => _filletDraft;

    /// <summary>
    /// Gets the fillet pass's per-corner report from the latest published validation, or <see cref="FilletReport.Empty"/>
    /// before the first result of the open map.
    /// </summary>
    public FilletReport FilletReport => _filletReport;

    /// <summary>Gets a value indicating whether the editor is in Fillet mode, where a left click selects a corner.</summary>
    public bool IsFilletMode => Mode == AirportEditorMode.Fillet;

    /// <summary>
    /// Gets the corner selected in Fillet mode, as its report row's key (<see cref="AirportEditorCornerKey.Of"/>), or null
    /// when none is.
    /// </summary>
    public AirportEditorCornerKey? SelectedCorner
    {
        get => _selectedCorner;
        private set => SetProperty(ref _selectedCorner, value);
    }

    /// <summary>Gets the selected corner's row in <see cref="FilletReport"/>, or null when no corner is selected.</summary>
    public FilletCornerReport? SelectedCornerReport => _selectedCorner is { } key ? _filletReport.Corners.FirstOrDefault(key.Matches) : null;

    /// <summary>Gets the "Fillet corner" section for the selected corner, or null when no corner is selected.</summary>
    public AirportEditorCornerPanel? CornerPanel
    {
        get => _cornerPanel;
        private set => SetProperty(ref _cornerPanel, value);
    }

    /// <summary>
    /// Gets one row per override of <see cref="FilletReport"/> that matches no single corner (none, or several), in sidecar
    /// order.
    /// </summary>
    public IReadOnlyList<AirportEditorOrphanRow> OrphanRows
    {
        get => _orphanRows;
        private set => SetProperty(ref _orphanRows, value);
    }

    /// <summary>Gets a value indicating whether the Fillet section lists orphaned overrides: in Fillet mode, with any.</summary>
    public bool ShowOrphanRows => IsFilletMode && (_orphanRows.Count > 0);

    /// <summary>Gets the orphan list's heading, e.g. <c>Overrides that match no single corner (1)</c>.</summary>
    public string OrphanHeaderText => $"Overrides that match no single corner ({_orphanRows.Count})";

    /// <summary>Gets a value indicating whether the Fillet section shows its hint: in Fillet mode with no corner selected.</summary>
    public bool ShowFilletHint => IsFilletMode && (_cornerPanel is null);

    /// <summary>
    /// Replaces the draft corner fillet overrides and validates the map again with them, debounced and off the UI thread as
    /// a document edit is.
    /// </summary>
    /// <param name="draft">The overrides every later validation run uses.</param>
    internal void ReplaceFilletDraft(CornerFilletOverrides draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _filletDraft = draft;
        OnPropertyChanged(nameof(FilletDraft));
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        WriteSidecarCommand.NotifyCanExecuteChanged();
        StartValidation(debounce: true);
    }

    /// <summary>
    /// Selects a corner, or clears the selection. Outside Fillet mode, and for a corner the report does not hold, it clears.
    /// </summary>
    /// <param name="corner">The corner, or null to clear the selection.</param>
    public void SelectCorner(AirportEditorCornerKey? corner)
    {
        SelectedCorner = IsFilletMode ? corner : null;
        RefreshCornerPanel();
    }

    /// <summary>Clears the selected corner, as Esc does in Fillet mode.</summary>
    /// <returns>True when a corner was selected; false when there was nothing to clear.</returns>
    public bool ClearSelectedCorner()
    {
        bool wasSet = _selectedCorner is not null;
        SelectCorner(null);
        return wasSet;
    }

    // An orphan row's Centre on button centres the map on the override's saved apex.
    [RelayCommand]
    private void CenterOnOrphan(AirportEditorOrphanRow? row)
    {
        if (row is not null)
        {
            CenterOnRequested?.Invoke(this, row.Apex);
        }
    }

    partial void OnModeChanged(AirportEditorMode oldValue, AirportEditorMode newValue)
    {
        OnPropertyChanged(nameof(IsFilletMode));
        OnPropertyChanged(nameof(ShowOrphanRows));
        if (newValue != AirportEditorMode.Fillet)
        {
            SelectCorner(null);
        }

        OnPropertyChanged(nameof(ShowFilletHint));
    }

    // Whether the draft gives some corner other edits than the baseline: Write sidecar has an override edit to write.
    private bool HasUnwrittenFilletEdits => FilletEdits().Count > 0;

    // The edits Write sidecar writes: the draft compared with the baseline, corner by corner.
    private IReadOnlyList<CornerFilletEdit> FilletEdits() => CornerFilletEdit.Between(_filletBaseline.Entries, _filletDraft.Entries);

    // An open starts the draft from the baseline.
    private void ResetFilletDraft()
    {
        _filletBaseline = ReadFilletBaseline();
        _filletDraft = _filletBaseline;
        OnPropertyChanged(nameof(FilletBaseline));
        OnPropertyChanged(nameof(FilletDraft));
    }

    // After Write sidecar the baseline is what the file now holds; the draft is kept.
    private void ReloadFilletBaseline()
    {
        _filletBaseline = ReadFilletBaseline();
        OnPropertyChanged(nameof(FilletBaseline));
    }

    // A baseline read for another checkout folder or airport: the draft's edits are replayed onto it, or the draft takes it
    // when it had no edit of its own.
    private void RebaseFilletDraft()
    {
        CornerFilletOverrides oldBaseline = _filletBaseline;
        CornerFilletOverrides oldDraft = _filletDraft;
        _filletBaseline = ReadFilletBaseline();
        _filletDraft = ReferenceEquals(oldDraft, oldBaseline)
            ? _filletBaseline
            : new CornerFilletOverrides(Rebased(CornerFilletEdit.Between(oldBaseline.Entries, oldDraft.Entries), _filletBaseline.Entries));
        OnPropertyChanged(nameof(FilletBaseline));
        OnPropertyChanged(nameof(FilletDraft));
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        WriteSidecarCommand.NotifyCanExecuteChanged();
        if (CornerFilletEdit.Between(oldDraft.Entries, _filletDraft.Entries).Count > 0)
        {
            StartValidation(debounce: true);
        }
    }

    // The baseline with each edit replayed: the corner's entries removed, and its new entry put where the first one stood
    // (appended when the baseline lacks the corner) unless the edit removes it.
    private static List<CornerFilletOverride> Rebased(IReadOnlyList<CornerFilletEdit> edits, IReadOnlyList<CornerFilletOverride> baseline)
    {
        List<CornerFilletOverride> entries = [.. baseline];
        foreach (CornerFilletEdit edit in edits)
        {
            CornerFilletOverride corner = edit.Before ?? edit.After!;
            int at = entries.FindIndex(e => e.HasSameKey(corner));
            entries.RemoveAll(e => e.HasSameKey(corner));
            if ((edit.After is { } after) && (!CornerFilletEdit.IsDefault(after)))
            {
                entries.Insert(at < 0 ? entries.Count : at, after);
            }
        }

        return entries;
    }

    // Discarding the unwritten override edits returns the draft to the baseline and validates the map with it again.
    private void DiscardFilletEdits()
    {
        if (ReferenceEquals(_filletDraft, _filletBaseline))
        {
            return;
        }

        _filletDraft = _filletBaseline;
        OnPropertyChanged(nameof(FilletDraft));
        StartValidation(debounce: true);
    }

    // The checkout's sidecar for the map's airport when one is set and readable, else the app's loaded catalog.
    private CornerFilletOverrides ReadFilletBaseline()
    {
        if (AirportSidecarWriter.ReadCornerFillets(SidecarCheckoutFolder()?.Trim(), AirportId, _imageryArtccId) is { } read)
        {
            return read;
        }

        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        return sidecars.GetCornerFillets(AirportId ?? MapLayoutId);
    }

    // A new report: the orphan list is rebuilt, and the selection is found again in it or cleared.
    private void SetFilletReport(FilletReport report)
    {
        _filletReport = report;
        OnPropertyChanged(nameof(FilletReport));
        OrphanRows = [.. report.Overrides.Where(o => o.Match != FilletOverrideMatch.Matched).Select(AirportEditorOrphanRow.Of)];
        OnPropertyChanged(nameof(ShowOrphanRows));
        OnPropertyChanged(nameof(OrphanHeaderText));
        RefreshCornerPanel();
    }

    private void RefreshCornerPanel()
    {
        FilletCornerReport? row = SelectedCornerReport;
        SelectedCorner = row is null ? null : AirportEditorCornerKey.Of(row);
        CornerPanel = row is null ? null : AirportEditorCornerPanel.Of(row, _filletReport);
        OnPropertyChanged(nameof(SelectedCornerReport));
        OnPropertyChanged(nameof(ShowFilletHint));
    }
}
