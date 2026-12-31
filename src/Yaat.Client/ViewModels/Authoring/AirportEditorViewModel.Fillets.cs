using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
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
    private readonly Dictionary<AirportEditorCornerKey, FilletSkipReason?> _forceProbes = [];
    private readonly HashSet<AirportEditorCornerKey> _pendingForceProbes = [];
    private readonly HashSet<AirportEditorCornerKey> _failedForceProbes = [];

    // The validation run the report came from (its document and draft), and whether that run failed; null before one.
    private AirportEditorValidationTarget? _filletRun;
    private bool _filletRunFailed;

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
        SetFilletDraft(draft);
        StartValidation(debounce: true);
    }

    // The draft replaced with no validation run of its own: ReplaceFilletDraft, and an undo or redo, which validates once.
    private void SetFilletDraft(CornerFilletOverrides draft)
    {
        _filletDraft = draft;
        OnPropertyChanged(nameof(FilletDraft));
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        WriteSidecarCommand.NotifyCanExecuteChanged();
        RaiseCornerEditState();
    }

    /// <summary>
    /// Selects a corner, or clears the selection. Outside Fillet mode, and for a corner the report does not hold, it clears.
    /// </summary>
    /// <param name="corner">The corner, or null to clear the selection.</param>
    public void SelectCorner(AirportEditorCornerKey? corner)
    {
        CornerRadiusError = null;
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

    // An orphan row's Show on map button centers the map on the override's saved apex.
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

    /// <summary>What the status line adds after a write that left every fillet override out for a failed check.</summary>
    public const string FilletsNotWrittenText = " Fillet overrides were not written: YAAT could not check the map. Fix its errors, then write again.";

    // The edits Write sidecar writes and what the status line adds about the ones it left out. Only a check of the current
    // map and draft that did not fail can judge them: then every edit whose override that report rejected is left out (the
    // file keeps what it had for that corner); else every fillet edit is.
    private (IReadOnlyList<CornerFilletEdit> Written, string Status) WritableFilletEdits()
    {
        IReadOnlyList<CornerFilletEdit> edits = FilletEdits();
        if (edits.Count == 0)
        {
            return ([], "");
        }

        if (!FilletReportIsCurrent())
        {
            return ([], FilletsNotWrittenText);
        }

        HashSet<CornerFilletOverride> rejected =
        [
            .. _filletReport.Overrides.Where(o => o.Effect == FilletOverrideEffect.Rejected).Select(o => o.Override),
        ];
        List<CornerFilletOverride> leftOut = [.. edits.Select(e => e.After).OfType<CornerFilletOverride>().Where(rejected.Contains)];
        return ([.. edits.Where(e => (e.After is not { } after) || (!rejected.Contains(after)))], LeftOutText(leftOut));
    }

    // Whether the report is a check, that did not fail, of the open document with the current draft.
    private bool FilletReportIsCurrent() =>
        (!_filletRunFailed) && (_filletRun is { } run) && ReferenceEquals(run.Document, Document) && ReferenceEquals(run.CornerFillets, _filletDraft);

    // What the status line adds after a write that left rejected overrides out, or "" when it left none.
    internal static string LeftOutText(List<CornerFilletOverride> leftOut) =>
        leftOut.Count == 0 ? "" : $" Left out {leftOut.Count} rejected fillet {(leftOut.Count == 1 ? "override" : "overrides")}: {Pairs(leftOut)}.";

    private static string Pairs(List<CornerFilletOverride> overrides) => string.Join(", ", overrides.Select(o => $"{o.TaxiwayA}/{o.TaxiwayB}"));

    /// <summary>
    /// Gets the force probes of the latest report, by corner: why forcing the corner would be refused, or null when it would
    /// build. A corner is probed when it is selected; a new report (after a document or draft change) drops them all.
    /// </summary>
    internal IReadOnlyDictionary<AirportEditorCornerKey, FilletSkipReason?> ForceProbes => _forceProbes;

    /// <summary>Gets the latest force probe's run, for a test to await.</summary>
    internal Task ForceProbeLoad { get; private set; } = Task.CompletedTask;

    // The probe's verdict on a corner, read from the cache only: (true, refusal) once probed, (false, null) before.
    private (bool Probed, FilletSkipReason? Refusal) CachedForceProbe(FilletCornerReport row) =>
        (AirportEditorCornerKey.Of(row) is { } key) && _forceProbes.TryGetValue(key, out FilletSkipReason? refusal) ? (true, refusal) : (false, null);

    // Whether the corner's probe threw.
    private bool IsForceProbeFailed(FilletCornerReport row) => (AirportEditorCornerKey.Of(row) is { } key) && _failedForceProbes.Contains(key);

    // Whether the corner's probe is running.
    private bool IsForceProbePending(FilletCornerReport row) => (AirportEditorCornerKey.Of(row) is { } key) && _pendingForceProbes.Contains(key);

    // Starts the probe of a selected corner only a probe can judge, once per report, off the UI thread; the verdict comes
    // back to it. Nothing is probed without a check of the map that did not fail.
    private void StartForceProbe(FilletCornerReport row)
    {
        if (
            (!AirportEditorCornerText.CanForce(row))
            || (AirportEditorCornerKey.Of(row) is not { } key)
            || _forceProbes.ContainsKey(key)
            || (!_pendingForceProbes.Add(key))
        )
        {
            return;
        }

        if ((_filletRun is not { } run) || _filletRunFailed)
        {
            _pendingForceProbes.Remove(key);
            return;
        }

        ForceProbeLoad = ObserveForceProbeAsync(ProbeForceAsync(row, key, run, _filletReport));
    }

    // The probe runs on the report's own run (its document and draft); a newer report drops the verdict.
    private async Task ProbeForceAsync(FilletCornerReport row, AirportEditorCornerKey key, AirportEditorValidationTarget run, FilletReport report)
    {
        FilletSkipReason? refusal = row.SkipReason;
        bool failed = true;
        try
        {
            refusal = await Task.Run(() => ProbeForce(row, run));
            failed = false;
        }
        finally
        {
            // A probe that throws is a refusal too: its corner leaves the pending set either way.
            if (ReferenceEquals(report, _filletReport))
            {
                RecordForceProbe(key, refusal, failed);
            }
        }
    }

    private void RecordForceProbe(AirportEditorCornerKey key, FilletSkipReason? refusal, bool failed)
    {
        _pendingForceProbes.Remove(key);
        _forceProbes[key] = refusal;
        if (failed)
        {
            _failedForceProbes.Add(key);
        }

        OnPropertyChanged(nameof(ForceProbes));
        RaiseCornerEditState();
    }

    // A probe that throws past the parser is logged as an error; its corner keeps Force off.
    private static async Task ObserveForceProbeAsync(Task probe)
    {
        try
        {
            await probe;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.ForceProbeFailed(ex);
        }
    }

    // The fillet pass's probe of the corner on the run's document and draft. A parser failure refuses the force with the
    // corner's skip: the run that built the report parsed the same text, so it never should.
    private static FilletSkipReason? ProbeForce(FilletCornerReport row, AirportEditorValidationTarget run)
    {
        var clock = Stopwatch.StartNew();
        string geoJson = run.Document.Write();
        try
        {
            FilletSkipReason? refusal = FilletArcGenerator.ForceRefusal(run.LayoutId, geoJson, run.Airport, ValidationInputsOf(run), row);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ForceProbeInMs(row.TaxiwayA, row.TaxiwayB, refusal, clock.ElapsedMilliseconds);
            }

            return refusal;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException)
        {
            Log.ForceProbeParsingTheValidatedMap(ex, row.TaxiwayA, row.TaxiwayB);

            return row.SkipReason;
        }
    }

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
    private void SetFilletReport(FilletReport report, AirportEditorValidationTarget? run, bool failed)
    {
        _filletReport = report;
        _filletRun = run;
        _filletRunFailed = failed;
        _forceProbes.Clear();
        _pendingForceProbes.Clear();
        _failedForceProbes.Clear();
        OnPropertyChanged(nameof(ForceProbes));
        OnPropertyChanged(nameof(FilletReport));
        OrphanRows = [.. report.Overrides.Where(o => o.Match != FilletOverrideMatch.Matched).Select(AirportEditorOrphanRow.Of)];
        OnPropertyChanged(nameof(ShowOrphanRows));
        OnPropertyChanged(nameof(OrphanHeaderText));
        RefreshCornerPanel(keepKey: true);
    }

    // A selection takes its report row's key; a new report keeps the held key while its row is the same corner.
    private void RefreshCornerPanel(bool keepKey = false)
    {
        FilletCornerReport? row = SelectedCornerReport;
        if (row is not null)
        {
            StartForceProbe(row);
        }

        SelectedCorner =
            row is null ? null
            : keepKey ? KeptKey(row)
            : AirportEditorCornerKey.Of(row);
        CornerPanel = row is null ? null : AirportEditorCornerPanel.Of(row, _filletReport);
        OnPropertyChanged(nameof(SelectedCornerReport));
        OnPropertyChanged(nameof(ShowFilletHint));
        RaiseCornerEditState();
    }

    /// <summary>What the Radius box shows under it when it holds no radius in feet.</summary>
    public const string RadiusErrorText = "Enter a radius in feet.";

    private string? _cornerRadiusError;

    // The radius text the inspector last showed, so a message clears only when the text changes under it.
    private string _shownRadiusText = "";

    /// <summary>
    /// Gets or sets whether the selected corner's draft entry removes its fillet; setting it is one undo step,
    /// <c>Remove fillet</c> or <c>Restore fillet</c>.
    /// </summary>
    public bool CornerSuppress
    {
        get => SelectedCornerEntry?.Suppress ?? false;
        set => SetCornerSuppress(value);
    }

    /// <summary>
    /// Gets or sets whether the selected corner's draft entry forces a fillet; setting it is one undo step,
    /// <c>Force fillet</c> or <c>Unforce fillet</c>.
    /// </summary>
    public bool CornerForce
    {
        get => SelectedCornerEntry?.Force ?? false;
        set => SetCornerForce(value);
    }

    /// <summary>
    /// Gets a value indicating whether the Force toggle is enabled: the selected corner names both arms, was skipped for a
    /// reason a force bypasses and the fillet pass's probe would build it forced, or its draft entry already forces it.
    /// </summary>
    public bool CanForceCorner =>
        (SelectedCornerReport is { } row)
        && ((SelectedCornerEntry?.Force ?? false) || (AirportEditorCornerText.CanForce(row) && CachedForceProbe(row) is (true, null)));

    /// <summary>Gets the Force toggle's tooltip: what it does, or why it cannot build the selected corner.</summary>
    public string? CornerForceTip =>
        SelectedCornerReport is not { } row ? null
        : CanForceCorner ? AirportEditorCornerText.ForceTip
        : IsForceProbePending(row) ? AirportEditorCornerText.ForceCheckingTip
        : IsForceProbeFailed(row) ? AirportEditorCornerText.ForceCheckFailedTip
        : AirportEditorCornerText.ForceRefusal(AirportEditorCornerText.ForceRefusalOf(row, CachedForceProbe(row).Refusal));

    /// <summary>Gets the Radius box's text: the selected corner's draft radius in feet, or empty when it asks none.</summary>
    public string CornerRadiusText => RadiusText(SelectedCornerEntry);

    /// <summary>Gets the message under the Radius box after a value that is not a radius, or null.</summary>
    public string? CornerRadiusError
    {
        get => _cornerRadiusError;
        private set => SetProperty(ref _cornerRadiusError, value);
    }

    /// <summary>Gets the selected corner's pinned tangent distance on arm A (its report row's first arm), feet, or null.</summary>
    public double? CornerPinA => SelectedCornerPins().A;

    /// <summary>Gets the selected corner's pinned tangent distance on arm B, feet, or null.</summary>
    public double? CornerPinB => SelectedCornerPins().B;

    /// <summary>Gets the Pin A read-out, e.g. <c>40 ft</c>, or <c>Not pinned</c>.</summary>
    public string CornerPinAText => AirportEditorCornerText.Pin(CornerPinA);

    /// <summary>Gets the Pin B read-out, e.g. <c>40 ft</c>, or <c>Not pinned</c>.</summary>
    public string CornerPinBText => AirportEditorCornerText.Pin(CornerPinB);

    /// <summary>Gets a value indicating whether the selected corner has a pinned tangent for Reset pins to clear.</summary>
    public bool CanResetCornerPins => (CornerPinA is not null) || (CornerPinB is not null);

    /// <summary>Gets a value indicating whether the selected corner has a draft entry for Reset corner to remove.</summary>
    public bool CanResetCorner => SelectedCornerEntry is not null;

    // The selected corner's entry in the draft, found by the sidecar's match rule, or null.
    private CornerFilletOverride? SelectedCornerEntry => _selectedCorner is { } key ? EntryFor(key) : null;

    /// <summary>
    /// Applies one edit to the draft corner fillet overrides as one undo step, with the open map, and validates the map
    /// again. Does nothing when no map is open or the edit leaves the draft's entries as they were.
    /// </summary>
    /// <param name="description">The edit's name, as the Undo tooltip shows it (<c>Remove fillet</c>).</param>
    /// <param name="edit">Builds the new draft from the current one.</param>
    public void ApplyFilletEdit(string description, Func<CornerFilletOverrides, CornerFilletOverrides> edit)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(edit);
        if (Document is not { } document)
        {
            return;
        }

        CornerFilletOverrides before = _filletDraft;
        CornerFilletOverrides after = edit(before);
        if ((ReferenceEquals(after, before)) || (after.Entries.SequenceEqual(before.Entries)))
        {
            return;
        }

        _undo.Record(description, Snapshot(document, before));
        ReplaceFilletDraft(after);
        RefreshEditState();
    }

    /// <summary>Removes the selected corner's fillet, or restores it, as one undo step.</summary>
    /// <param name="suppress">True to remove the fillet.</param>
    public void SetCornerSuppress(bool suppress) =>
        EditSelectedCorner(suppress ? "Remove fillet" : "Restore fillet", e => e with { Suppress = suppress });

    /// <summary>Asks the selected corner for a radius, or clears the one it asks, as one undo step.</summary>
    /// <param name="radiusFt">The radius in feet, above zero, or null to clear it; any other value is refused.</param>
    public void SetCornerRadius(double? radiusFt)
    {
        if ((radiusFt is { } radius) && ((!double.IsFinite(radius)) || (radius <= 0)))
        {
            return;
        }

        EditSelectedCorner(radiusFt is null ? "Clear fillet radius" : "Set fillet radius", e => e with { RadiusFt = radiusFt });
    }

    /// <summary>Forces a fillet at the selected corner, or stops forcing it, as one undo step.</summary>
    /// <param name="force">True to force the fillet.</param>
    public void SetCornerForce(bool force) => EditSelectedCorner(force ? "Force fillet" : "Stop forcing fillet", e => e with { Force = force });

    /// <summary>
    /// Pins both of the selected corner's tangent points, or clears both pins, as one undo step. The sidecar keeps the pins
    /// as a pair, so one pin without the other is refused.
    /// </summary>
    /// <param name="aFt">The pin on arm A (the report row's first arm), feet from the apex, or null.</param>
    /// <param name="bFt">The pin on arm B, feet from the apex, or null.</param>
    public void SetCornerTangents(double? aFt, double? bFt)
    {
        if (((aFt is null) != (bFt is null)) || (_selectedCorner is not { } key))
        {
            return;
        }

        EditSelectedCorner(
            aFt is null ? "Reset tangent pins" : "Pin tangent points",
            e => IsSwapped(e, key) ? e with { TangentAFt = bFt, TangentBFt = aFt } : e with { TangentAFt = aFt, TangentBFt = bFt }
        );
    }

    /// <summary>Clears both of the selected corner's tangent pins as one <c>Reset tangent pins</c> step.</summary>
    [RelayCommand(CanExecute = nameof(CanResetCornerPins))]
    public void ResetCornerPins() => SetCornerTangents(null, null);

    /// <summary>Removes the selected corner's draft entry as one <c>Reset corner</c> step.</summary>
    [RelayCommand(CanExecute = nameof(CanResetCorner))]
    public void ResetCorner()
    {
        if (_selectedCorner is { } key)
        {
            EditSelectedCorner("Reset corner", _ => EntryOf(key));
        }
    }

    /// <summary>
    /// Commits the Radius box's text to the corner it was typed for, whether or not that corner is still selected: blank
    /// clears the radius, a number of feet above zero asks it, and anything else is refused with <see cref="RadiusErrorText"/>.
    /// Text that already shows the corner's radius, and text for a corner the report no longer holds, is dropped.
    /// </summary>
    /// <param name="corner">The corner the text was typed for.</param>
    /// <param name="text">What the box holds.</param>
    /// <returns>True when the text was taken or dropped; false when the box should go back to <see cref="CornerRadiusText"/>.</returns>
    public bool CommitCornerRadius(AirportEditorCornerKey corner, string? text)
    {
        ArgumentNullException.ThrowIfNull(corner);
        string trimmed = (text ?? "").Trim();
        if ((!_filletReport.Corners.Any(corner.Matches)) || (trimmed == RadiusText(EntryFor(corner))))
        {
            return true;
        }

        if (!TryParseRadius(trimmed, out double? radius))
        {
            // A corner no longer selected keeps its old radius; its message would show under another corner's box.
            if (corner != _selectedCorner)
            {
                return true;
            }

            CornerRadiusError = RadiusErrorText;
            OnPropertyChanged(nameof(CornerRadiusText));
            return false;
        }

        CornerRadiusError = null;
        EditCorner(corner, radius is null ? "Clear fillet radius" : "Set fillet radius", e => e with { RadiusFt = radius });
        return true;
    }

    // Blank is no radius; a number of feet above zero is one; anything else is not a radius.
    private static bool TryParseRadius(string text, out double? radius)
    {
        radius = null;
        if (text.Length == 0)
        {
            return true;
        }

        bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
        if ((!parsed) || (!double.IsFinite(value)) || (value <= 0))
        {
            return false;
        }

        radius = value;
        return true;
    }

    private static string RadiusText(CornerFilletOverride? entry) =>
        entry?.RadiusFt is { } radius ? radius.ToString("0.##", CultureInfo.InvariantCulture) : "";

    // One edit of the selected corner's draft entry.
    private void EditSelectedCorner(string description, Func<CornerFilletOverride, CornerFilletOverride> change)
    {
        if (_selectedCorner is { } key)
        {
            EditCorner(key, description, change);
        }
    }

    // One edit of a corner's draft entry (a fresh one when it has none), the entry dropped when nothing is left on it.
    private void EditCorner(AirportEditorCornerKey key, string description, Func<CornerFilletOverride, CornerFilletOverride> change) =>
        ApplyFilletEdit(description, draft => WithCorner(draft, DraftIndexOf(draft.Entries, key), EntryOf(key), change));

    private static CornerFilletOverrides WithCorner(
        CornerFilletOverrides draft,
        int at,
        CornerFilletOverride fresh,
        Func<CornerFilletOverride, CornerFilletOverride> change
    )
    {
        List<CornerFilletOverride> entries = [.. draft.Entries];
        CornerFilletOverride after = change(at < 0 ? fresh : entries[at]);
        if (at >= 0)
        {
            entries.RemoveAt(at);
        }

        if (!CornerFilletEdit.IsDefault(after))
        {
            entries.Insert(at < 0 ? entries.Count : at, after);
        }

        return new CornerFilletOverrides(entries);
    }

    // A corner's entry in the draft, or null.
    private CornerFilletOverride? EntryFor(AirportEditorCornerKey key)
    {
        int at = DraftIndexOf(_filletDraft.Entries, key);
        return (at >= 0) ? _filletDraft.Entries[at] : null;
    }

    // Where a corner's entry is in a draft: the entry the generator applied to the corner's report row (matched within the
    // generator's own tolerances) when the draft still holds it, else the entry keyed exactly on the corner; -1 for none.
    private int DraftIndexOf(IReadOnlyList<CornerFilletOverride> entries, AirportEditorCornerKey key)
    {
        int found = (AppliedEntryOf(key) is { } applied) ? IndexOfKey(entries, applied) : -1;
        return (found >= 0) ? found : IndexOfKey(entries, EntryOf(key));
    }

    // The override the latest report says the generator matched to the corner, or null.
    private CornerFilletOverride? AppliedEntryOf(AirportEditorCornerKey key) =>
        (
            (_filletReport.Corners.FirstOrDefault(key.Matches) is { } row)
            && (AirportEditorCornerPanel.AppliedOverride(row, _filletReport) is { } applied)
        )
            ? applied.Override
            : null;

    private static int IndexOfKey(IReadOnlyList<CornerFilletOverride> entries, CornerFilletOverride keyed)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].HasSameKey(keyed))
            {
                return i;
            }
        }

        return -1;
    }

    // An entry with no edit, keyed on the corner as its report row names it: its arm A is the entry's arm A.
    private static CornerFilletOverride EntryOf(AirportEditorCornerKey key) =>
        new(
            key.ApexLat,
            key.ApexLon,
            key.TaxiwayA.Trim().ToUpperInvariant(),
            key.TaxiwayB.Trim().ToUpperInvariant(),
            key.BearingA,
            key.BearingB,
            Suppress: false,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );

    // Whether an entry names the corner's arms the other way round, so its tangent A belongs to the row's arm B.
    private static bool IsSwapped(CornerFilletOverride entry, AirportEditorCornerKey key) =>
        !entry.HasArmAFirst(key.TaxiwayA.Trim(), key.BearingA, key.BearingB);

    // The selected corner's pins in its report row's arm order.
    private (double? A, double? B) SelectedCornerPins()
    {
        if ((_selectedCorner is not { } key) || (SelectedCornerEntry is not { } entry))
        {
            return (null, null);
        }

        return IsSwapped(entry, key) ? (entry.TangentBFt, entry.TangentAFt) : (entry.TangentAFt, entry.TangentBFt);
    }

    // The selection keeps its key while a new report's row is the same corner (SelectedCornerReport found it by the same
    // rule), so a row that names the arms the other way round is not a new selection.
    private AirportEditorCornerKey? KeptKey(FilletCornerReport row) =>
        ((_selectedCorner is { } held) && held.Matches(row)) ? held : AirportEditorCornerKey.Of(row);

    // The inspector's controls follow the selected corner, its draft entry and its report row; a Radius box message goes
    // once the box's text is reset to another radius (an undo, a redo, a new report).
    private void RaiseCornerEditState()
    {
        string radiusText = CornerRadiusText;
        if (radiusText != _shownRadiusText)
        {
            // Raised only on a change: the box's one-way binding would otherwise overwrite text being typed.
            _shownRadiusText = radiusText;
            CornerRadiusError = null;
            OnPropertyChanged(nameof(CornerRadiusText));
        }

        foreach (
            string name in (string[])
                [
                    nameof(CornerSuppress),
                    nameof(CornerForce),
                    nameof(CanForceCorner),
                    nameof(CornerForceTip),
                    nameof(CornerPinA),
                    nameof(CornerPinB),
                    nameof(CornerPinAText),
                    nameof(CornerPinBText),
                    nameof(CanResetCornerPins),
                    nameof(CanResetCorner),
                ]
        )
        {
            OnPropertyChanged(name);
        }

        ResetCornerPinsCommand.NotifyCanExecuteChanged();
        ResetCornerCommand.NotifyCanExecuteChanged();
    }
}

internal static partial class AirportEditorViewModelFilletsLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Force probe failed")]
    internal static partial void ForceProbeFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Force probe {A}/{B}: {Refusal} in {Ms} ms")]
    internal static partial void ForceProbeInMs(this ILogger logger, string? a, string? b, FilletSkipReason? refusal, long ms);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Force probe {A}/{B}: parsing the validated map for the probe failed")]
    internal static partial void ForceProbeParsingTheValidatedMap(this ILogger logger, Exception ex, string? a, string? b);
}
