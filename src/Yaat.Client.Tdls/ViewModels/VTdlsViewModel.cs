using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Client.Tdls.Services;
using Yaat.Sim;

namespace Yaat.Client.Tdls.ViewModels;

/// <summary>
/// Root view-model for the vTDLS clone. One instance per active facility tab /
/// pop-out window (multi-facility support — mirrors the Strips multi-instance
/// pattern). Subscribes to the server's TDLS broadcasts and reconciles two
/// observable item collections (DCL = Pending; PDC = Sent / Wilco). User actions
/// emit canonical commands via the injected <c>_sendCommand</c> delegate — no
/// new RPCs; the server applies the command and the resulting broadcast drives
/// reconciliation back.
///
/// Mirrors <see cref="VStripsViewModel"/>. Like Strips, instance identity for
/// <see cref="TdlsItemViewModel"/> is preserved across reconciliation so
/// Avalonia bindings stay stable.
/// </summary>
public partial class VTdlsViewModel : ObservableObject
{
    private readonly ILogger _log = SimLog.CreateLogger("VTdlsViewModel");

    private readonly ITdlsTransport _transport;
    private readonly Func<string, string, string, Task<CommandResultDto?>> _sendCommand;
    private readonly Func<string>? _getUserInitials;

    private readonly Dictionary<string, TdlsItemViewModel> _itemsById = new(StringComparer.Ordinal);

    /// <summary>True while <see cref="SelectedItem"/>'s change is being mirrored into the two lists' own selections.</summary>
    private bool _syncingSelection;

    /// <summary>DCL list — Pending items only.</summary>
    public ObservableCollection<TdlsItemViewModel> DclItems { get; } = [];

    /// <summary>PDC list — Sent and Wilco items.</summary>
    public ObservableCollection<TdlsItemViewModel> PdcItems { get; } = [];

    /// <summary>CPDLC list — permanently empty (VATSIM does not support CPDLC); rendered for parity.</summary>
    public ObservableCollection<TdlsItemViewModel> CpdlcItems { get; } = [];

    [ObservableProperty]
    private bool _isConnected;

    /// <summary>Facilities the current room's student position can open vTDLS windows for. Populated by <see cref="RefreshAccessibleFacilitiesAsync"/>.</summary>
    public ObservableCollection<AccessibleFacilityDto> AccessibleFacilities { get; } = [];

    [ObservableProperty]
    private string? _facilityId;

    [ObservableProperty]
    private string? _facilityName;

    /// <summary>
    /// The TDLS facilities this page shows, keyed by facility id. A leaf facility
    /// holds one entry (itself); a consolidated parent holds one per child TDLS
    /// facility, and the DCL/PDC lists are the union of their items. Each item is
    /// still edited and sent against its <em>own</em> facility's configuration —
    /// SIDs, mandatory fields and ops configs differ per airport.
    /// </summary>
    private readonly Dictionary<string, TdlsConfigDto> _memberConfigs = new(StringComparer.Ordinal);

    /// <summary>True when this page aggregates more than one TDLS facility (upstream's consolidated parent view).</summary>
    public bool IsConsolidated => _memberConfigs.Count > 1;

    /// <summary>
    /// The configuration in force for the current selection: the selected item's
    /// own facility, falling back to the sole member on a single-facility page.
    /// Null on a consolidated page with nothing selected — there is no single
    /// facility to speak for.
    /// </summary>
    public TdlsConfigDto? Config => ResolveConfig(SelectedItem?.FacilityId);

    private TdlsConfigDto? ResolveConfig(string? facilityId)
    {
        if (!string.IsNullOrEmpty(facilityId) && _memberConfigs.TryGetValue(facilityId, out TdlsConfigDto? owned))
        {
            return owned;
        }
        return _memberConfigs.Count == 1 ? _memberConfigs.Values.First() : null;
    }

    [ObservableProperty]
    private TdlsItemViewModel? _selectedItem;

    /// <summary>
    /// The DCL list's own selection — a view of <see cref="SelectedItem"/>, which stays the one selection every action
    /// reads. The two lists cannot share one two-way bound property: a selection pushed into a list that does not hold
    /// it makes that list clear its selection and write null back over the click.
    /// </summary>
    [ObservableProperty]
    private TdlsItemViewModel? _selectedPendingItem;

    /// <summary>
    /// The PDC list's own selection — a view of <see cref="SelectedItem"/>, kept in step the same way as
    /// <see cref="SelectedPendingItem"/>.
    /// </summary>
    [ObservableProperty]
    private TdlsItemViewModel? _selectedSentItem;

    [ObservableProperty]
    private TdlsFlightPlanEditorViewModel? _editor;

    // ── Keyboard model: upstream's highlight and active list ──
    // The highlight is where Up/Down point and what Enter opens; it is not the selection. Only Enter, a row click and a
    // send move the selection, so arrowing through a list never opens an editor.

    /// <summary>The row the keyboard points at in <see cref="ActiveList"/>; null when nothing is highlighted.</summary>
    [ObservableProperty]
    private TdlsItemViewModel? _highlightedItem;

    /// <summary>The list Up, Down and Enter act on; Tab and backtick cycle it DCL, CPDLC, PDC as upstream does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDclListActive), nameof(IsCpdlcListActive), nameof(IsPdcListActive))]
    private TdlsAircraftList _activeList = TdlsAircraftList.Dcl;

    public bool IsDclListActive => ActiveList == TdlsAircraftList.Dcl;

    public bool IsCpdlcListActive => ActiveList == TdlsAircraftList.Cpdlc;

    public bool IsPdcListActive => ActiveList == TdlsAircraftList.Pdc;

    /// <summary>Upstream's list order for Tab.</summary>
    private static readonly TdlsAircraftList[] ListCycle = [TdlsAircraftList.Dcl, TdlsAircraftList.Cpdlc, TdlsAircraftList.Pdc];

    private ObservableCollection<TdlsItemViewModel> ActiveItems =>
        ActiveList switch
        {
            TdlsAircraftList.Dcl => DclItems,
            TdlsAircraftList.Pdc => PdcItems,
            _ => CpdlcItems,
        };

    /// <summary>
    /// Moves the highlight <paramref name="step"/> rows through the active list, wrapping at either end. The highlight is
    /// kept on a row of a non-empty list (<see cref="RepairHighlight"/>), so a list without one starts at its first row.
    /// An empty list keeps its (empty) highlight.
    /// </summary>
    public void MoveHighlight(int step)
    {
        ObservableCollection<TdlsItemViewModel> items = ActiveItems;
        if (items.Count == 0)
        {
            return;
        }
        int index = (HighlightedItem is { } current) ? items.IndexOf(current) : -1;
        HighlightedItem = items[(index >= 0) ? Wrap(index + step, items.Count) : 0];
    }

    /// <summary>Where the highlight sat in <see cref="ActiveItems"/> when last seen there; -1 for nowhere.</summary>
    private int _highlightIndex = -1;

    partial void OnHighlightedItemChanged(TdlsItemViewModel? value) => _highlightIndex = (value is null) ? -1 : ActiveItems.IndexOf(value);

    /// <summary>
    /// Keeps the highlight on a row of the active list, as upstream does whenever the list changes: a highlight that is
    /// still listed stays on its row; one whose row left (sent, dumped, removed) moves to the row now at its place, or the
    /// last one; a list that had none gets its first row. The empty CPDLC list keeps none.
    /// </summary>
    private void RepairHighlight()
    {
        ObservableCollection<TdlsItemViewModel> items = ActiveItems;
        if ((HighlightedItem is { } current) && items.Contains(current))
        {
            _highlightIndex = items.IndexOf(current);
            return;
        }
        HighlightedItem = (items.Count == 0) ? null : items[Math.Clamp(_highlightIndex, 0, items.Count - 1)];
    }

    /// <summary>
    /// Makes the next list (<paramref name="step"/> = 1) or the previous one the active list and highlights its first row,
    /// as upstream does; the always-empty CPDLC list is a stop with nothing highlighted.
    /// </summary>
    public void CycleActiveList(int step)
    {
        ActiveList = ListCycle[Wrap(Array.IndexOf(ListCycle, ActiveList) + step, ListCycle.Length)];
        HighlightedItem = ActiveItems.FirstOrDefault();
    }

    /// <summary>
    /// Opens the highlighted row the way a click does, by selecting it. False when no editor can open: one is open
    /// already, or nothing listed is highlighted.
    /// </summary>
    public bool OpenHighlighted()
    {
        if ((Editor is not null) || (HighlightedItem is not { } item) || !(DclItems.Contains(item) || PdcItems.Contains(item)))
        {
            return false;
        }
        SelectedItem = item;
        return true;
    }

    /// <summary><paramref name="index"/> wrapped into 0..<paramref name="count"/>-1, either way round.</summary>
    internal static int Wrap(int index, int count) => ((index % count) + count) % count;

    /// <summary>A selected row is also the highlighted one, in its own list, as a click on it makes it upstream.</summary>
    private void HighlightSelected(TdlsItemViewModel item)
    {
        ActiveList = (item.Status == TdlsStatus.Pending) ? TdlsAircraftList.Dcl : TdlsAircraftList.Pdc;
        HighlightedItem = item;
    }

    /// <summary>
    /// The DCL row the highlight moves to once <paramref name="sent"/> is sent: the row after it, wrapping to the first,
    /// or none when it is the only one left. Taken at send time, since the item leaves the list on the broadcast.
    /// </summary>
    private TdlsItemViewModel? DclRowAfter(TdlsItemViewModel sent)
    {
        int index = DclItems.IndexOf(sent);
        if (index < 0)
        {
            return DclItems.FirstOrDefault();
        }
        return (DclItems.Count > 1) ? DclItems[(index + 1) % DclItems.Count] : null;
    }

    private void ResetHighlight()
    {
        ActiveList = TdlsAircraftList.Dcl;
        HighlightedItem = null;
        _highlightIndex = -1;
    }

    /// <summary>
    /// Moves to the next accessible facility (<paramref name="step"/> = 1) or the previous one, wrapping — Ctrl+Alt+Right
    /// and Ctrl+Alt+Left, as vStrips cycles them. Fetches the facility list first when it was never fetched; does nothing
    /// while disconnected.
    /// </summary>
    public async Task CycleFacilityAsync(int step)
    {
        if (!IsConnected)
        {
            return;
        }
        if (AccessibleFacilities.Count == 0)
        {
            await RefreshAccessibleFacilitiesAsync();
        }
        int count = AccessibleFacilities.Count;
        if (count == 0)
        {
            return;
        }
        int current = AccessibleFacilities.ToList().FindIndex(f => string.Equals(f.FacilityId, FacilityId, StringComparison.Ordinal));
        int next = (current >= 0) ? Wrap(current + step, count) : ((step > 0) ? 0 : count - 1);
        await SwitchFacilityAsync(AccessibleFacilities[next].FacilityId);
    }

    /// <summary>
    /// Active operational configuration for the facility in force (<see cref="Config"/>).
    /// Server-owned: the footer menu asks the server to change it and this only updates when
    /// the resulting broadcast arrives, so every vTDLS window in the room stays on the same
    /// config.
    /// </summary>
    public string? ActiveOpConfigId => Config?.ActiveOpConfigId;

    /// <summary>Ops configs offered by the facility in force; empty when it doesn't use them.</summary>
    public IReadOnlyList<TdlsOpConfigDto> OpConfigs => Config?.OpConfigs ?? [];

    /// <summary>True when the footer should render the Ops Config menu — upstream shows it only "when enabled".</summary>
    public bool AreOpConfigsEnabled => Config?.DclOpConfigsEnabled == true;

    /// <summary>Name of the active config, for the footer button ("Ops Config: OAKW").</summary>
    public string ActiveOpConfigName =>
        OpConfigs.FirstOrDefault(c => string.Equals(c.Id, ActiveOpConfigId, StringComparison.Ordinal))?.Name
        ?? (OpConfigs.Count > 0 ? OpConfigs[0].Name : null)
        ?? "";

    /// <summary>
    /// Commits an ops config selection as a global <c>TDLSOPS</c> command. Nothing changes locally
    /// until the server broadcasts back — mirroring upstream, where the menu's Save is what takes
    /// effect. Going through a command rather than an RPC also puts the change in the action log,
    /// so a replay rebuilds clearances from the configuration that was actually active.
    ///
    /// <para>Targets the facility in force, never this page's id: on a consolidated parent the
    /// page id (NCT) owns no TDLS configuration at all, so the command has to name the child
    /// whose item is selected.</para>
    /// </summary>
    public async Task<bool> SaveOpConfigAsync(string opConfigId)
    {
        string? targetFacility = Config?.FacilityId;
        if (string.IsNullOrEmpty(targetFacility))
        {
            return false;
        }
        try
        {
            await _sendCommand("", $"TDLSOPS {targetFacility} {opConfigId}", _getUserInitials?.Invoke() ?? "");
            return true;
        }
        catch (Exception ex)
        {
            _log.FailedToSetTDLSOpsConfig(ex, opConfigId, targetFacility);
            return false;
        }
    }

    /// <summary>
    /// Footer status line, mirroring upstream's "CLEARANCE TYPE: PDC" / "MANDATORY FIELD
    /// NOT SET" message (docs/vtdls/vtdls.md §Footer). Derived rather than pushed so it
    /// tracks the editor's dropdowns on the spot; the view binds it directly.
    /// </summary>
    public string FooterStatusText =>
        CommandError
        ?? Editor switch
        {
            null => "CLEARANCE TYPE: PDC",
            { IsReadOnly: true } => "CLEARANCE TYPE: PDC — SENT (READ ONLY)",
            { IsSendEnabled: true } => "CLEARANCE TYPE: PDC",
            var editor => $"MANDATORY FIELD NOT SET — {editor.MissingMandatoryFieldNames}",
        };

    /// <summary>
    /// True while an error is shown or the open editor is missing a mandatory field — drives the footer's warning colour.
    /// </summary>
    public bool IsFooterStatusWarning => (CommandError is not null) || (Editor is { IsReadOnly: false, IsSendEnabled: false });

    /// <summary>
    /// The last failure the controller has to see: an item that could not be opened, or a send or dump the server did
    /// not accept. Shown in the footer in place of the status line; cleared by the next selection or successful send.
    /// </summary>
    [ObservableProperty]
    private string? _commandError;

    partial void OnCommandErrorChanged(string? value) => RaiseFooterStatusChanged();

    partial void OnEditorChanged(TdlsFlightPlanEditorViewModel? oldValue, TdlsFlightPlanEditorViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnEditorPropertyChanged;
        }
        if (newValue is not null)
        {
            newValue.PropertyChanged += OnEditorPropertyChanged;
        }
        RaiseFooterStatusChanged();
    }

    private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TdlsFlightPlanEditorViewModel.IsSendEnabled) or nameof(TdlsFlightPlanEditorViewModel.MissingMandatoryFieldNames))
        {
            RaiseFooterStatusChanged();
        }
    }

    private void RaiseFooterStatusChanged()
    {
        OnPropertyChanged(nameof(FooterStatusText));
        OnPropertyChanged(nameof(IsFooterStatusWarning));
    }

    /// <summary>
    /// Dark-mode toggle for the vTDLS view. Mirrors the upstream "Dark Mode" item
    /// in the Facility Menu (see docs/vtdls/vtdls.md §Dark Mode). False = the
    /// realistic light-themed look that controllers see in production vTDLS; true
    /// flips list backgrounds + chrome to dark for use alongside YAAT's other dark
    /// views. The host wires persistence via UserPreferences — this VM stays
    /// preference-free and only owns the observable flag.
    /// </summary>
    [ObservableProperty]
    private bool _isDarkMode;

    /// <summary>
    /// Page-zoom scale applied to the whole vTDLS surface via a LayoutTransformControl
    /// (web-style zoom, mirroring the strips panel). 1.0 = 100%. The host seeds this
    /// from the TDLS zoom preference; this VM stays preference-free.
    /// </summary>
    [ObservableProperty]
    private double _zoomScale = 1.0;

    // ── Facility Menu: Temp. Dep Freqs, Override Dep Freq, Add current frequency ──
    // All three belong to this view and are lost with it, as upstream keeps them in sessionStorage; nothing here is
    // saved to preferences, and switching facility keeps them.

    /// <summary>The view's temporary departure frequencies, offered by every editor it opens after the facility's own.</summary>
    public ObservableCollection<string> TempDepFreqs { get; } = [];

    /// <summary>True when the last Temp. Dep Freqs entry held a token upstream's pattern rejects; the menu shows "Invalid Frequency".</summary>
    [ObservableProperty]
    private bool _isTempDepFreqsInvalid;

    /// <summary>The temporary frequency that replaces the transition's default departure frequency; null for upstream's "None".</summary>
    [ObservableProperty]
    private string? _overrideDepFreq;

    /// <summary>When on, the student position's frequency (<see cref="StudentFrequencyMhz"/>) is put in front of the temp list.</summary>
    [ObservableProperty]
    private bool _addCurrentFrequencyToTempDepFreqs;

    /// <summary>The student position's primary frequency from the facility page ("121.100"); null when it has none on file.</summary>
    [ObservableProperty]
    private string? _studentFrequencyMhz;

    /// <summary>Upstream's per-frequency pattern for Temp. Dep Freqs.</summary>
    [GeneratedRegex("^[A-Z0-9., ]{1,7}$")]
    private static partial Regex TempDepFreqPattern();

    /// <summary>Upstream splits the Temp. Dep Freqs text on runs of whitespace and commas.</summary>
    [GeneratedRegex(@"[\s,]+")]
    private static partial Regex TempDepFreqSeparator();

    /// <summary>
    /// Commits the Temp. Dep Freqs text as upstream's blur handler does: upper-cased, split on whitespace and commas, and
    /// accepted only when every frequency matches the pattern — one bad frequency empties the list and flags the box
    /// invalid. Duplicates collapse to the first. An override no longer in the list is dropped, and taken off the open
    /// editor's departure frequency where it had set it.
    /// </summary>
    public void CommitTempDepFreqs(string? text)
    {
        string[] tokens = [.. TempDepFreqSeparator().Split((text ?? "").ToUpperInvariant()).Where(t => t.Length > 0)];
        bool invalid = tokens.Any(t => !TempDepFreqPattern().IsMatch(t));
        IsTempDepFreqsInvalid = invalid;
        IEnumerable<string> accepted = invalid ? [] : tokens.Distinct(StringComparer.Ordinal);
        TempDepFreqs.Clear();
        foreach (string frequency in accepted)
        {
            TempDepFreqs.Add(frequency);
        }

        if ((OverrideDepFreq is not { } chosen) || TempDepFreqs.Contains(chosen))
        {
            return;
        }
        if ((Editor is { IsEditable: true } editor) && string.Equals(editor.OverrideDepFreq, chosen, StringComparison.Ordinal))
        {
            // Only the departure frequency the override itself set: an editor opened with it and still showing it.
            if (string.Equals(editor.DepFreq, chosen, StringComparison.Ordinal))
            {
                editor.DepFreq = null;
            }
            editor.DropOverrideDepFreq();
        }
        OverrideDepFreq = null;
    }

    partial void OnAddCurrentFrequencyToTempDepFreqsChanged(bool value) => AddStudentFrequencyIfAsked();

    partial void OnStudentFrequencyMhzChanged(string? value) => AddStudentFrequencyIfAsked();

    /// <summary>
    /// Puts the student position's frequency in front of the temp list when the checkbox asks for it, as upstream does on
    /// checking it and on opening the page. Unchecking leaves the list alone, as upstream's does; a position with no
    /// frequency on file adds nothing.
    /// </summary>
    private void AddStudentFrequencyIfAsked()
    {
        if (AddCurrentFrequencyToTempDepFreqs && (StudentFrequencyMhz is { } frequency) && !TempDepFreqs.Contains(frequency))
        {
            TempDepFreqs.Insert(0, frequency);
        }
    }

    partial void OnSelectedItemChanged(TdlsItemViewModel? oldValue, TdlsItemViewModel? newValue)
    {
        LogSelectionChange(oldValue, newValue);
        MirrorListSelections(newValue);

        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        // Config and everything derived from it follow the selection: on a
        // consolidated page each item belongs to a different facility.
        RaiseConfigDerivedChanged();

        if (newValue is null)
        {
            Editor = null;
            return;
        }

        CommandError = null;
        newValue.IsSelected = true;
        HighlightSelected(newValue);
        TdlsConfigDto? config = Config;
        if (config is null)
        {
            _log.NoTDLSConfigurationForItemNot(newValue.FacilityId, newValue.AircraftId);
            RejectSelection(newValue, $"TDLS configuration for {newValue.FacilityId} not found");
            return;
        }

        try
        {
            TdlsFlightPlanEditorViewModel? editor = OpenEditorFor(newValue, config);
            if (editor is null)
            {
                RejectSelection(newValue, $"Could not open {newValue.AircraftId}: it has no sent PDC.");
                return;
            }
            Editor = editor;
        }
        catch (Exception ex)
        {
            _log.OpeningTheTDLSEditorForFailed(ex, newValue.AircraftId);
            RejectSelection(newValue, $"Could not open {newValue.AircraftId}: {ex.Message.TrimEnd('.')}.");
        }
    }

    /// <summary>
    /// Builds the editor for a selected item. Pending items (DCL) open the editable compose editor. Sent/Wilco items
    /// (PDC) open the same editor seeded from the issued clearance but read-only — the controller reviews what was
    /// sent; no edits or resend, only Dump (handled separately). Null for a sent item that carries no clearance, which the
    /// caller rejects.
    /// </summary>
    private TdlsFlightPlanEditorViewModel? OpenEditorFor(TdlsItemViewModel item, TdlsConfigDto config)
    {
        if (item.Status == TdlsStatus.Pending)
        {
            return new TdlsFlightPlanEditorViewModel(
                item.AircraftId,
                config,
                seed: null,
                flightPlan: item.FlightPlan,
                isReadOnly: false,
                opConfigId: ActiveOpConfigId,
                depFreqChoices: new TdlsDepFreqChoices([.. TempDepFreqs], OverrideDepFreq)
            )
            {
                OnSendRequested = OnEditorSendRequested,
            };
        }
        if (item.SentPayload is not null)
        {
            return new TdlsFlightPlanEditorViewModel(
                item.AircraftId,
                config,
                seed: item.SentPayload,
                flightPlan: item.FlightPlan,
                isReadOnly: true,
                opConfigId: ActiveOpConfigId,
                depFreqChoices: null
            );
        }
        return null;
    }

    /// <summary>
    /// A selection that cannot open an editor shows why in the footer and lets go of the row once the selection change
    /// has finished, so the next click on the same row fires again instead of latching "selected, no editor".
    /// </summary>
    private void RejectSelection(TdlsItemViewModel item, string error)
    {
        CommandError = error;
        Editor = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(SelectedItem, item))
            {
                SelectedItem = null;
            }
        });
    }

    /// <summary>
    /// Pushes the one selection into the two lists' own selection properties. Guarded, so the list properties' change
    /// handlers do not read the mirror's own writes back as a fresh pick from a list.
    /// </summary>
    private void MirrorListSelections(TdlsItemViewModel? item)
    {
        _syncingSelection = true;
        try
        {
            SelectedPendingItem = (item?.Status == TdlsStatus.Pending) ? item : null;
            SelectedSentItem = ((item is not null) && (item.Status != TdlsStatus.Pending)) ? item : null;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void LogSelectionChange(TdlsItemViewModel? oldValue, TdlsItemViewModel? newValue)
    {
        if (_log.IsEnabled(LogLevel.Debug))
        {
            _log.Selection(oldValue?.AircraftId, oldValue?.Status, newValue?.AircraftId, newValue?.Status);
        }
    }

    partial void OnSelectedPendingItemChanged(TdlsItemViewModel? oldValue, TdlsItemViewModel? newValue) => OnListSelectionChanged(oldValue, newValue);

    partial void OnSelectedSentItemChanged(TdlsItemViewModel? oldValue, TdlsItemViewModel? newValue) => OnListSelectionChanged(oldValue, newValue);

    /// <summary>
    /// A list reports a pick or a deselection of its own row. While an editor is open (editable, or the read-only review
    /// of a sent PDC) every pick that would change the selection is ignored, so a click on another row cannot throw the
    /// open clearance away; Cancel (F10) or Send frees it. A null write only clears the selection when it lets go of the
    /// item that list was holding, since the other list dropping a selection it never held must not clear it. The
    /// mirror's own writes are ignored.
    /// </summary>
    private void OnListSelectionChanged(TdlsItemViewModel? oldValue, TdlsItemViewModel? newValue)
    {
        if (_syncingSelection)
        {
            return;
        }
        if (Editor is not null)
        {
            bool changesSelection = (newValue is not null) ? !ReferenceEquals(newValue, SelectedItem) : ReferenceEquals(oldValue, SelectedItem);
            if (changesSelection)
            {
                if (_log.IsEnabled(LogLevel.Debug))
                {
                    _log.RowIgnoredTheEditorForIs(newValue?.AircraftId, SelectedItem?.AircraftId);
                }

                // Posted: the ListBox is still inside its own selection change and would overwrite a synchronous write.
                Dispatcher.UIThread.Post(() => MirrorListSelections(SelectedItem));
                return;
            }
        }
        if (newValue is not null)
        {
            SelectedItem = newValue;
            return;
        }
        if (ReferenceEquals(SelectedItem, oldValue))
        {
            SelectedItem = null;
        }
    }

    /// <summary>
    /// Re-raises every property derived from <see cref="Config"/>. Called whenever the
    /// selection moves (which can change the facility in force) or the member configs
    /// are replaced.
    /// </summary>
    private void RaiseConfigDerivedChanged()
    {
        OnPropertyChanged(nameof(Config));
        OnPropertyChanged(nameof(IsConsolidated));
        OnPropertyChanged(nameof(OpConfigs));
        OnPropertyChanged(nameof(ActiveOpConfigId));
        OnPropertyChanged(nameof(AreOpConfigsEnabled));
        OnPropertyChanged(nameof(ActiveOpConfigName));
    }

    /// <param name="sendCommand">
    /// Sends a canonical command (callsign, command, initials) and returns the server's result, or null when the send
    /// threw or never went out.
    /// </param>
    public VTdlsViewModel(ITdlsTransport transport, Func<string, string, string, Task<CommandResultDto?>> sendCommand, Func<string>? getUserInitials)
    {
        _transport = transport;
        _sendCommand = sendCommand;
        _getUserInitials = getUserInitials;

        _transport.TdlsItemChanged += OnTdlsItemChanged;
        _transport.TdlsItemRemoved += OnTdlsItemRemoved;
        _transport.TdlsStateChanged += OnTdlsStateChanged;

        _isConnected = _transport.IsConnected;
        _transport.Connected += () => Dispatcher.UIThread.Post(() => IsConnected = true);
        _transport.Closed += _ => Dispatcher.UIThread.Post(OnConnectionLost);
        _transport.Reconnecting += _ => Dispatcher.UIThread.Post(OnConnectionLost);
        _transport.Reconnected += _ => Dispatcher.UIThread.Post(() => IsConnected = true);
    }

    private void OnConnectionLost()
    {
        IsConnected = false;
        Clear();
    }

    /// <summary>
    /// Empties the page — every item, the selection and any open editor — the way a
    /// <c>TdlsStateChanged</c> carrying no items would. The host calls this when the session the
    /// PDCs belong to goes away (leaving the room, unloading the scenario): no broadcast retracts
    /// them, so without this the list keeps showing the old room's clearances. Must run on the UI thread.
    /// </summary>
    public void Clear()
    {
        Dispatcher.UIThread.VerifyAccess();
        _pageGeneration++;
        _itemsById.Clear();
        DclItems.Clear();
        PdcItems.Clear();
        SelectedItem = null;
        Editor = null;
        CommandError = null;
        ResetHighlight();
    }

    public void SetConnected(bool connected)
    {
        if (IsConnected == connected)
        {
            return;
        }
        if (connected)
        {
            IsConnected = true;
        }
        else
        {
            OnConnectionLost();
        }
    }

    /// <summary>
    /// Pulls the list of facilities the current room's position can open vTDLS
    /// windows for and populates <see cref="AccessibleFacilities"/>. Returns the
    /// freshly fetched list directly so callers (e.g. scenario bootstrap)
    /// don't race the Dispatcher post that updates the observable collection.
    /// Empty list on transport failure (logged at Warning).
    /// </summary>
    public async Task<List<AccessibleFacilityDto>> RefreshAccessibleFacilitiesAsync()
    {
        try
        {
            List<AccessibleFacilityDto> facilities = await _transport.GetAccessibleTdlsFacilitiesAsync();
            // InvokeAsync (not Post) so the caller can safely read AccessibleFacilities
            // on completion. The synchronous return value is the authoritative copy
            // regardless of which thread the caller is on.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AccessibleFacilities.Clear();
                foreach (AccessibleFacilityDto f in facilities)
                {
                    AccessibleFacilities.Add(f);
                }
            });
            return facilities;
        }
        catch (Exception ex)
        {
            _log.FailedToFetchAccessibleTDLSFacilities(ex);
            return [];
        }
    }

    /// <summary>
    /// Switches the VM to a different facility page — pulls its member configs,
    /// clears the current item collections, and requests a fresh full-state
    /// broadcast so the new page's items render. For the page already shown the fetch is skipped, but the full state is
    /// still requested: after a reconnect or a rejoin that request is what lists the items again.
    /// </summary>
    public async Task SwitchFacilityAsync(string facilityId)
    {
        bool samePage = string.Equals(FacilityId, facilityId, StringComparison.Ordinal) && (_memberConfigs.Count > 0);
        if ((!samePage) && (!await FetchAndApplyFacilityViewAsync(facilityId)))
        {
            return;
        }
        await RequestFullStateAsync(facilityId);
    }

    /// <summary>
    /// Re-fetches and re-applies the page shown now, then requests the full state — what a scenario load or unload
    /// needs, since either can change the facility's configuration and its items. Does nothing before a page is chosen.
    /// </summary>
    public async Task ReloadFacilityAsync()
    {
        string? facilityId = FacilityId;
        if (facilityId is null)
        {
            return;
        }
        if (await FetchAndApplyFacilityViewAsync(facilityId))
        {
            await RequestFullStateAsync(facilityId);
        }
    }

    /// <summary>Fetches a facility page and posts its apply to the UI thread. False, logged, when the fetch failed.</summary>
    private async Task<bool> FetchAndApplyFacilityViewAsync(string facilityId)
    {
        int generation = ++_pageGeneration;
        TdlsFacilityViewDto? view;
        try
        {
            view = await _transport.GetTdlsFacilityViewAsync(facilityId);
        }
        catch (Exception ex)
        {
            _log.FailedToFetchTDLSFacilityView(ex, facilityId);
            return false;
        }

        if (generation != _pageGeneration)
        {
            _log.TDLSFacilityViewForSupersededBefore(facilityId);
            return false;
        }
        Dispatcher.UIThread.Post(() =>
        {
            // A clear or a newer fetch may still land between the post and its run.
            if (generation == _pageGeneration)
            {
                ApplyFacilityView(facilityId, view);
            }
        });
        return true;
    }

    /// <summary>
    /// Bumped by <see cref="Clear"/> and at the start of every facility fetch, so a fetch that a clear or a newer fetch
    /// overtook does not apply its page over theirs: the page always reflects the latest of them.
    /// </summary>
    private int _pageGeneration;

    private async Task RequestFullStateAsync(string facilityId)
    {
        try
        {
            await _transport.RequestFullTdlsStateAsync();
        }
        catch (Exception ex)
        {
            _log.RequestFullTdlsStateFailedAfterSwitchTo(ex, facilityId);
        }
    }

    /// <summary>
    /// Applies a fetched facility page to this VM: adopts the member configs and
    /// resets the lists. Synchronous public seam (mirroring
    /// <c>VStripsViewModel.ApplyBayConfig</c>) — <see cref="SwitchFacilityAsync"/>
    /// marshals to the UI thread, tests call it directly. Must run on the UI thread.
    /// </summary>
    public void ApplyFacilityView(string facilityId, TdlsFacilityViewDto? view)
    {
        FacilityId = facilityId;
        FacilityName = view?.FacilityName ?? facilityId;
        StudentFrequencyMhz = view?.StudentFrequencyMhz;

        _memberConfigs.Clear();
        foreach (TdlsConfigDto config in view?.MemberConfigs ?? [])
        {
            _memberConfigs[config.FacilityId] = config;
        }

        // Clear list contents but keep the dictionary so re-applies of the full
        // state still produce stable VM identities for items we already saw.
        DclItems.Clear();
        PdcItems.Clear();
        SelectedItem = null;
        Editor = null;
        CommandError = null;
        ResetHighlight();
        RaiseConfigDerivedChanged();
    }

    private void OnTdlsItemChanged(TdlsItemDto dto) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!MatchesActiveFacility(dto.FacilityId))
            {
                return;
            }
            ApplyItem(dto);
        });

    private void OnTdlsItemRemoved(TdlsItemRemovedDto dto) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!MatchesActiveFacility(dto.FacilityId))
            {
                return;
            }
            if (_itemsById.Remove(dto.ItemId, out TdlsItemViewModel? vm))
            {
                DclItems.Remove(vm);
                PdcItems.Remove(vm);
                if (ReferenceEquals(SelectedItem, vm))
                {
                    SelectedItem = null;
                }
            }
            RepairHighlight();
        });

    private void OnTdlsStateChanged(TdlsStateDto state) =>
        Dispatcher.UIThread.Post(() =>
        {
            // Replace the entire item set scoped to the active facility.
            var fresh = state.Items.Where(i => MatchesActiveFacility(i.FacilityId)).ToList();
            var freshIds = fresh.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);

            // Drop items no longer present.
            foreach (string? staleId in _itemsById.Keys.Where(id => !freshIds.Contains(id)).ToList())
            {
                if (_itemsById.Remove(staleId, out TdlsItemViewModel? vm))
                {
                    DclItems.Remove(vm);
                    PdcItems.Remove(vm);
                    if (ReferenceEquals(SelectedItem, vm))
                    {
                        SelectedItem = null;
                    }
                }
            }

            foreach (TdlsItemDto? dto in fresh)
            {
                ApplyItem(dto);
            }

            ApplyActiveOpConfig(state);
            RepairHighlight();
        });

    /// <summary>
    /// Adopts the server's active ops config for every member facility of this page. The
    /// selection is shared room state, so it can change because someone else saved it — an
    /// open editor is dropped when the facility in force changed, since its SelectedSid holds
    /// an id that may not exist in the new config.
    /// </summary>
    private void ApplyActiveOpConfig(TdlsStateDto state)
    {
        bool affectsCurrent = false;
        foreach (TdlsActiveOpConfigDto incoming in state.ActiveOpConfigs)
        {
            if (!_memberConfigs.TryGetValue(incoming.FacilityId, out TdlsConfigDto? config))
            {
                continue;
            }
            if (string.Equals(config.ActiveOpConfigId, incoming.OpConfigId, StringComparison.Ordinal))
            {
                continue;
            }
            _memberConfigs[incoming.FacilityId] = config with { ActiveOpConfigId = incoming.OpConfigId };
            affectsCurrent |= string.Equals(incoming.FacilityId, Config?.FacilityId, StringComparison.Ordinal);
        }

        if (affectsCurrent)
        {
            SelectedItem = null;
        }
        RaiseConfigDerivedChanged();
    }

    /// <summary>
    /// Whether an item belongs on this page. On a leaf that is an exact facility match;
    /// on a consolidated parent it is membership in the child set — which is the whole
    /// consolidation mechanism, since every item path already filters through here. Before a facility page is applied
    /// nothing belongs: there is no configuration to open an item with, and the full-state request that follows every
    /// page apply brings earlier items back.
    /// </summary>
    private bool MatchesActiveFacility(string facilityId) => _memberConfigs.ContainsKey(facilityId);

    private void ApplyItem(TdlsItemDto dto)
    {
        if (!_itemsById.TryGetValue(dto.Id, out TdlsItemViewModel? vm))
        {
            vm = new TdlsItemViewModel(dto);
            _itemsById[dto.Id] = vm;
            InsertIntoBucket(vm);
            RepairHighlight();
            return;
        }

        // Removing and re-inserting the selected item closes its editor and discards what the controller has composed,
        // so it happens only when the item actually moved: between the DCL and PDC lists, or to another slot in its own.
        // A Sent item acknowledged into Wilco stays put, and so does an amendment that only refreshes the flight-plan
        // header. The third case is an item the dictionary still holds while neither list does — what a facility switch
        // leaves behind — which has to be listed again.
        bool movedBucket = (vm.Status == TdlsStatus.Pending) != (dto.Status == TdlsStatus.Pending);
        bool movedSlot = vm.Sequence != dto.Sequence;
        bool unlisted = !DclItems.Contains(vm) && !PdcItems.Contains(vm);
        vm.Apply(dto);
        if (movedBucket || movedSlot || unlisted)
        {
            // Close the editor before the selected item moves, rather than relying on a bound list dropping its row.
            if (ReferenceEquals(SelectedItem, vm))
            {
                SelectedItem = null;
            }
            DclItems.Remove(vm);
            PdcItems.Remove(vm);
            InsertIntoBucket(vm);
        }

        // The open editor was built from the DTO the item carried at selection time. Pushing the fresh one in updates
        // the header, and the SID and transition with it when the route changed, which resets the fields from the new
        // transition; an amendment that leaves the route alone keeps every dropdown already chosen, which is why the
        // editor is amended in place rather than rebuilt.
        if (ReferenceEquals(SelectedItem, vm) && (Editor is { } editor))
        {
            editor.ApplyAmendedFlightPlan(vm.FlightPlan);
        }
        RepairHighlight();
    }

    private void InsertIntoBucket(TdlsItemViewModel vm) => InsertSortedBySequence(vm.Status == TdlsStatus.Pending ? DclItems : PdcItems, vm);

    private static void InsertSortedBySequence(ObservableCollection<TdlsItemViewModel> list, TdlsItemViewModel vm)
    {
        int idx = 0;
        while (idx < list.Count && list[idx].Sequence <= vm.Sequence)
        {
            idx++;
        }
        list.Insert(idx, vm);
    }

    [RelayCommand]
    private async Task DumpSelectedAsync()
    {
        if ((!IsConnected) || (SelectedItem is null))
        {
            return;
        }
        CommandResultDto? result = await _sendCommand(SelectedItem.AircraftId, VTdlsCanonicalBuilder.BuildDump(), _getUserInitials?.Invoke() ?? "");
        ReportCommandResult(result, "Could not dump the PDC");
    }

    [RelayCommand]
    private async Task ForceWilcoSelectedAsync()
    {
        if (SelectedItem is null || SelectedItem.Status != TdlsStatus.Sent)
        {
            return;
        }
        await _sendCommand(SelectedItem.AircraftId, VTdlsCanonicalBuilder.BuildWilco(), _getUserInitials?.Invoke() ?? "");
    }

    private async Task OnEditorSendRequested(ClearanceDto clearance)
    {
        if ((!IsConnected) || (SelectedItem is not { } sent))
        {
            return;
        }
        TdlsItemViewModel? nextRow = DclRowAfter(sent);
        CommandResultDto? result = await _sendCommand(sent.AircraftId, VTdlsCanonicalBuilder.BuildSend(clearance), _getUserInitials?.Invoke() ?? "");
        ReportCommandResult(result, "Could not send the PDC");
        if (result?.Success == true)
        {
            // Upstream moves the highlight on to the next DCL aircraft, so Enter, F12, Enter works down the list. A broadcast
            // during the send may have taken that row away; the highlight then lands on a row that is still listed.
            ActiveList = TdlsAircraftList.Dcl;
            if ((nextRow is not null) && DclItems.Contains(nextRow))
            {
                HighlightedItem = nextRow;
            }
            else
            {
                RepairHighlight();
            }
        }
    }

    /// <summary>
    /// Shows a send or dump the server did not accept in the footer — null means it never got an answer — and clears
    /// the shown error once one goes through.
    /// </summary>
    private void ReportCommandResult(CommandResultDto? result, string failure) =>
        CommandError = (result?.Success == true) ? null : $"{failure}: {(result?.Message ?? "the server did not answer").TrimEnd('.')}.";
}

/// <summary>The vTDLS page's three aircraft lists, in upstream's Tab order.</summary>
public enum TdlsAircraftList
{
    Dcl,
    Cpdlc,
    Pdc,
}

internal static partial class VTdlsViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to set TDLS ops config {OpConfig} at {Facility}")]
    internal static partial void FailedToSetTDLSOpsConfig(this ILogger logger, Exception ex, string opConfig, string facility);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No TDLS configuration for {FacilityId}; item {AircraftId} not opened")]
    internal static partial void NoTDLSConfigurationForItemNot(this ILogger logger, string facilityId, string aircraftId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Opening the TDLS editor for {AircraftId} failed")]
    internal static partial void OpeningTheTDLSEditorForFailed(this ILogger logger, Exception ex, string aircraftId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Selection {OldAircraftId}/{OldStatus} -> {NewAircraftId}/{NewStatus}")]
    internal static partial void Selection(
        this ILogger logger,
        string? oldAircraftId,
        TdlsStatus? oldStatus,
        string? newAircraftId,
        TdlsStatus? newStatus
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Row {AircraftId} ignored: the editor for {OpenAircraftId} is open")]
    internal static partial void RowIgnoredTheEditorForIs(this ILogger logger, string? aircraftId, string? openAircraftId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch accessible TDLS facilities")]
    internal static partial void FailedToFetchAccessibleTDLSFacilities(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch TDLS facility view for {Facility}")]
    internal static partial void FailedToFetchTDLSFacilityView(this ILogger logger, Exception ex, string facility);

    [LoggerMessage(Level = LogLevel.Debug, Message = "TDLS facility view for {Facility} superseded before it arrived; not applied")]
    internal static partial void TDLSFacilityViewForSupersededBefore(this ILogger logger, string facility);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RequestFullTdlsState failed after switch to {Facility}")]
    internal static partial void RequestFullTdlsStateFailedAfterSwitchTo(this ILogger logger, Exception ex, string facility);
}
