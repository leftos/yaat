using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Speech;

namespace Yaat.Client.ViewModels.Authoring;

/// <remarks>
/// Gate areas: the selected stand's parkingAreas entry is edited in the Properties panel (<see cref="GateAreaPanel"/>) and
/// kept in the editor, never fed to the sim (which reads only the written, reloaded catalog), until Write sidecar writes the
/// edits with the marks into the airport's sidecar in the YAAT source checkout. The baseline is read with
/// <see cref="AirportSidecarWriter.ReadParkingAreas"/> beside the marks' baseline.
/// </remarks>
public sealed partial class AirportEditorViewModel : IAirportEditorGateAreaHost
{
    // How many areas the map's legend lists before it counts the rest on one row.
    private const int AreaLegendRowLimit = 10;

    private static readonly IReadOnlyDictionary<string, int> NoAreaStands = new Dictionary<string, int>();

    private readonly List<AreaDraft> _areaDrafts = [];
    private SidecarParkingAreas _areaBaseline = NoAreas();
    private IReadOnlyList<string>? _airlineLabels;
    private string? _airlineLabelsAirport;

    /// <summary>Gets the Gate area section for the selected stand, or null when no stand is selected.</summary>
    public AirportEditorGateAreaPanel? GateAreaPanel { get; private set; }

    /// <summary>Gets the area edits Write sidecar would write: emptied areas first (they delete), then the others in order.</summary>
    public IReadOnlyList<ParkingAreaEdit> PendingAreaEdits =>
        [.. _areaDrafts.Where(d => d.Changed).OrderBy(d => d.Deleted ? 0 : 1).Select(d => new ParkingAreaEdit(d.Source?.Area, d.State))];

    /// <summary>
    /// Gets the map's tint: each stand the areas cover and the place of its area's colour in the palette, in the order the
    /// sim matches areas (a stand two areas cover takes the first one's).
    /// </summary>
    public IReadOnlyDictionary<string, int> AreaStands { get; private set; } = NoAreaStands;

    /// <summary>
    /// Gets the map's area legend: the written file's areas in file order, then the other files', capped at
    /// <see cref="AreaLegendRowLimit"/> rows and then "and {n} more"; empty when the airport has no area.
    /// </summary>
    public IReadOnlyList<AirportEditorAreaLegendRow> AreaLegend { get; private set; } = [];

    /// <summary>Gets the drop-down label of the area the Gate area section shows, or null when it shows none.</summary>
    public string? ShownArea => GateAreaPanel?.ShownLabel;

    /// <inheritdoc/>
    public IReadOnlyList<string> AirlineLabels
    {
        get
        {
            if ((_airlineLabels is null) || (!string.Equals(_airlineLabelsAirport, AirportId, StringComparison.Ordinal)))
            {
                _airlineLabelsAirport = AirportId;
                _airlineLabels = [.. AirlineDirectory.Suggestions(AirportId).Select(s => s.Label)];
            }

            return _airlineLabels;
        }
    }

    private bool HasUnwrittenAreaEdits => _areaDrafts.Exists(d => d.Changed);

    // Why a stand can never be arrival parking, so cannot be tagged: listed as non-gate, or flagged as a helipad.
    private string? StandRefusal(string stand)
    {
        if (_areaBaseline.NonGateParking.Contains(stand))
        {
            return GateAreaRules.NonGateRefusal(stand);
        }

        return EffectiveHelipads().Contains(stand) ? HelipadRefusalFor(stand) : null;
    }

    // The refusal, with each other sidecar that lists the stand named: the flag cannot be cleared from here while one does.
    private string HelipadRefusalFor(string stand) =>
        string.Join(
            '\n',
            [
                GateAreaRules.HelipadRefusal(stand),
                .. _otherHelipads.GetValueOrDefault(stand, []).Select(file => AirportSidecarWriter.AlsoListedLine(stand.ToUpperInvariant(), file)),
            ]
        );

    /// <inheritdoc/>
    public AirportEditorGateAreaView View(string stand, string? shownLabel)
    {
        EnsureBaseline();
        if (StandRefusal(stand) is { } refused)
        {
            return new AirportEditorGateAreaView(stand, refused, false, false, [], -1, null);
        }

        List<AreaEntry> entries = AreaEntries();
        AirportGroundLayout? layout = GateLayout();
        int owner = entries.FindIndex(e => Covers(e, stand, layout));
        int shown = shownLabel is null ? owner : entries.FindIndex(e => string.Equals(e.Label, shownLabel, StringComparison.Ordinal));
        shown = shown < 0 ? owner : shown;
        AirportEditorGateAreaShown? area = shown < 0 ? null : Describe(entries, shown, stand, layout);
        bool offered = MoveSource(owner < 0 ? null : entries[owner], stand).Refusal is null;
        return new AirportEditorGateAreaView(stand, null, owner < 0, offered, [.. entries.Select(e => e.Label)], shown, area);
    }

    /// <inheritdoc/>
    public string? RenameArea(string area, string name)
    {
        if (FindDraft(area) is not { } draft)
        {
            return null;
        }

        (List<SidecarParkingArea> all, SidecarParkingArea? self) = AllAreas(draft);
        if (GateAreaRules.CheckAreaName(name, self, all) is { } refusal)
        {
            return refusal;
        }

        draft.State = draft.State with { Name = name.Trim() };
        AreasChanged();
        return null;
    }

    /// <inheritdoc/>
    public AirlineCodeCheck AddAirline(string area, string text)
    {
        if (FindDraft(area) is not { } draft)
        {
            return new AirlineCodeCheck(null, null, []);
        }

        AirlineCodeCheck check = GateAreaRules.CheckAirline(text, draft.State.Airlines, AirportId);
        if (check.Code is { } code)
        {
            draft.State = draft.State with { Airlines = [.. draft.State.Airlines, code] };
            AreasChanged();
        }

        return check;
    }

    /// <inheritdoc/>
    public void RemoveAirline(string area, string code)
    {
        if (FindDraft(area) is { } draft)
        {
            draft.State = draft.State with
            {
                Airlines = [.. draft.State.Airlines.Where(a => !string.Equals(a, code, StringComparison.OrdinalIgnoreCase))],
            };
            AreasChanged();
        }
    }

    /// <inheritdoc/>
    public void SetMaxAdg(string area, AirplaneDesignGroup? group)
    {
        if (FindDraft(area) is { } draft)
        {
            draft.State = draft.State with { MaxAdg = group };
            AreasChanged();
        }
    }

    /// <inheritdoc/>
    public string? EditStand(string area, string stand, bool add)
    {
        if (FindDraft(area) is not { } draft)
        {
            return null;
        }

        if ((add) && (StandRefusal(stand) is { } refused))
        {
            return refused;
        }

        StandEditCheck check = CheckStand(draft.State, stand, add);
        if (check.Outcome != StandEditOutcome.Allowed)
        {
            return check.Message;
        }

        if (add)
        {
            draft.State = draft.State with { Stands = [.. draft.State.Stands, stand] };
        }
        else
        {
            TakeOut(draft, stand);
        }

        AreasChanged();
        return null;
    }

    /// <inheritdoc/>
    public (string? Name, string? Refusal) NewArea(string stand)
    {
        if (stand.IndexOfAny(['*', '{', '}']) >= 0)
        {
            return (null, GateAreaRules.PatternNameRefusal(stand));
        }

        List<AreaEntry> entries = AreaEntries();
        AirportGroundLayout? layout = GateLayout();
        (AreaDraft? from, string? refusal) = MoveSource(entries.Find(e => Covers(e, stand, layout)), stand);
        if (refusal is not null)
        {
            return (null, refusal);
        }

        string name = GateAreaRules.NewAreaName(AllAreas(null).All);
        if (from is not null)
        {
            TakeOut(from, stand);
        }

        _areaDrafts.Add(new AreaDraft(null, new ParkingAreaState(name, [stand], [], null)));
        AreasChanged();
        return (name, null);
    }

    /// <summary>
    /// Ctrl+click on a stand of the map: adds it to the area the Gate area section shows, or takes it out; a refusal goes to
    /// the status line. The selection does not move.
    /// </summary>
    /// <param name="featureIndex">The stand's index in the map's features.</param>
    public void ToggleStandInShownArea(int featureIndex)
    {
        if ((StandAt(featureIndex) is not { } stand) || (ShownEntry() is not { } entry))
        {
            return;
        }

        if (entry.Draft is not { } draft)
        {
            StatusText = AirportEditorGateAreaText.OtherFileArea(entry.Area.Area, entry.Area.File ?? "");
            return;
        }

        // An earlier refusal does not outlive a successful edit; the edit's own line (an area removed) still shows.
        StatusText = "";
        if (EditStand(draft.State.Name, stand, !Covers(entry, stand, GateLayout())) is { } refusal)
        {
            StatusText = refusal;
            return;
        }

        GateAreaPanel?.Refresh();
    }

    // The stand a Ctrl+click hits, or null when the feature is not a named stand.
    private string? StandAt(int featureIndex)
    {
        if ((Document is not { } document) || (featureIndex < 0) || (featureIndex >= document.Features.Count))
        {
            return null;
        }

        string? name = AirportEditorScene.NameOf(document.Features[featureIndex])?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    // The area the Gate area section shows, or null when it shows none (or one no entry matches).
    private AreaEntry? ShownEntry()
    {
        if (GateAreaPanel?.ShownLabel is not { } label)
        {
            return null;
        }

        EnsureBaseline();
        return AreaEntries().Find(e => string.Equals(e.Label, label, StringComparison.Ordinal));
    }

    private static SidecarParkingAreas NoAreas() => new(null, [], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase), FromCatalog: true);

    private static ParkingAreaState StateOf(SidecarParkingArea area) => new(area.Area, area.Stands, area.Airlines, area.MaxAdg);

    private static bool SameNames(IReadOnlyList<string> a, IReadOnlyList<string> b) => a.SequenceEqual(b, StringComparer.Ordinal);

    private static bool IsStand(string entry, string stand) => string.Equals(entry.Trim(), stand.Trim(), StringComparison.OrdinalIgnoreCase);

    private void RebuildGateAreaPanel()
    {
        AirportEditorGateAreaPanel? panel = null;
        if ((SelectedFeature is { FeatureType: "parking" } feature) && (AirportEditorScene.NameOf(feature) is { } raw) && (raw.Trim().Length > 0))
        {
            panel = new AirportEditorGateAreaPanel(this, raw.Trim());
        }

        if (GateAreaPanel is { } previous)
        {
            previous.PropertyChanged -= OnGateAreaPanelChanged;
        }

        GateAreaPanel = panel;
        panel?.PropertyChanged += OnGateAreaPanelChanged;

        OnPropertyChanged(nameof(GateAreaPanel));
        OnPropertyChanged(nameof(ShownArea));
    }

    // The area the section shows decides whether a Ctrl+click on a stand toggles it or selects it.
    private void OnGateAreaPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AirportEditorGateAreaPanel.ShownLabel))
        {
            OnPropertyChanged(nameof(ShownArea));
        }
    }

    // Reads the areas from the checkout (the app's catalog without one); the edits not yet written are carried onto the
    // new baseline, and an edit the baseline already gives is no longer pending.
    private void LoadAreaBaseline()
    {
        List<AreaDraft> carried = [.. _areaDrafts.Where(d => d.Changed)];
        AirportSidecarCatalog catalog = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        _areaBaseline = AirportSidecarWriter.ReadParkingAreas(SidecarCheckoutFolder()?.Trim(), AirportId, _imageryArtccId, catalog);
        ResetAreaDrafts();
        foreach (AreaDraft edit in carried)
        {
            Carry(edit);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.GateAreasForInEditsCarried(AirportId, _areaBaseline.Target.Count, _areaBaseline.File, carried.Count);
        }
    }

    private void Carry(AreaDraft edit)
    {
        AreaDraft? match = edit.Source is { } source
            ? _areaDrafts.Find(d => ParkingAreaState.Compact(d.Source?.Area) == ParkingAreaState.Compact(source.Area))
            : null;
        if (match is not null)
        {
            match.State = edit.Deleted ? edit.State : Renamed(edit.State, match);
        }
        else if (!edit.Deleted)
        {
            _areaDrafts.Add(new AreaDraft(null, Unclashed(edit.State, null)));
        }
    }

    // A carried rename keeps its name unless an area of the new baseline has it; then it takes the next "Area {n}".
    private ParkingAreaState Renamed(ParkingAreaState state, AreaDraft self) =>
        (ParkingAreaState.Compact(self.Source?.Area) == ParkingAreaState.Compact(state.Name)) ? state : Unclashed(state, self);

    // A carried area keeps its name unless another area of the new baseline has it; then it takes the next "Area {n}".
    private ParkingAreaState Unclashed(ParkingAreaState state, AreaDraft? draft)
    {
        (List<SidecarParkingArea> all, SidecarParkingArea? self) = AllAreas(draft);
        if (GateAreaRules.CheckAreaName(state.Name, self, all) is null)
        {
            return state;
        }

        string key = ParkingAreaState.Compact(state.Name);
        string file = all.Find(a => ParkingAreaState.Compact(a.Area) == key)?.File ?? _areaBaseline.File ?? "The sidecar";
        string name = GateAreaRules.NewAreaName(all);
        StatusText = AirportEditorGateAreaText.AreaRenamed(state.Name, name, file);
        return state with { Name = name };
    }

    private void ResetAreaDrafts()
    {
        _areaDrafts.Clear();
        _areaDrafts.AddRange(_areaBaseline.Target.Where(a => !a.Skipped).Select(a => new AreaDraft(a, StateOf(a))));
    }

    private void DiscardAreaEdits()
    {
        ResetAreaDrafts();
        AreasChanged();
    }

    private void ForgetAreas()
    {
        _areaDrafts.Clear();
        _areaBaseline = NoAreas();
        AreaStands = NoAreaStands;
        AreaLegend = [];
        OnPropertyChanged(nameof(AreaStands));
        OnPropertyChanged(nameof(AreaLegend));
    }

    private void AreasChanged()
    {
        RefreshAreaTint();
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        OnPropertyChanged(nameof(PendingAreaEdits));
        WriteSidecarCommand.NotifyCanExecuteChanged();
    }

    // The map's tint and legend: the written file's areas first, then the other files'; a stand two areas cover takes the
    // colour of the first in match order, as the sim ranks it. The edits not yet written are drawn as edited.
    private void RefreshAreaTint()
    {
        List<AreaEntry> entries = AreaEntries();
        List<AreaEntry> ordered = [.. entries.Where(e => e.Draft is not null), .. entries.Where(e => e.Draft is null)];
        AirportGroundLayout? layout = ordered.Count > 0 ? GateLayout() : null;
        var tint = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (AreaEntry entry in entries)
        {
            int colour = ordered.FindIndex(e => ReferenceEquals(e, entry));
            foreach (string stand in CoveredStands(entry, layout))
            {
                tint.TryAdd(stand, colour);
            }
        }

        List<AirportEditorAreaLegendRow> legend = [.. ordered.Take(AreaLegendRowLimit).Select((entry, index) => LegendRow(entry, index))];
        if (ordered.Count > AreaLegendRowLimit)
        {
            legend.Add(new AirportEditorAreaLegendRow(AirportEditorGateAreaText.MoreAreas(ordered.Count - AreaLegendRowLimit), null));
        }

        AreaStands = tint;
        AreaLegend = legend;
        OnPropertyChanged(nameof(AreaStands));
        OnPropertyChanged(nameof(AreaLegend));
    }

    // One legend row: another file's area keeps its file so the map can shorten the path to fit its box.
    private static AirportEditorAreaLegendRow LegendRow(AreaEntry entry, int index) =>
        new(entry.Label, index) { File = entry.Draft is null ? entry.Area.File : null };

    // The names an area covers: its exact stand names, then the stands its patterns cover in the layout.
    private static List<string> CoveredStands(AreaEntry entry, AirportGroundLayout? layout)
    {
        List<string> stands = [.. entry.Alias.Stands.Where(s => !SidecarParkingArea.IsPattern(s)).Select(s => s.Trim())];
        if (layout is not null)
        {
            stands.AddRange(ArrivalExitSide.AllAreaStands(layout, [entry.Alias])[0].Stands.Select(s => s.Name.Trim()));
        }

        return stands;
    }

    private AreaDraft? FindDraft(string area) => _areaDrafts.Find(d => (!d.Deleted) && string.Equals(d.State.Name, area, StringComparison.Ordinal));

    // Takes the stand out; the area's last stand deletes it (a new area is dropped, a written one is emptied, which deletes
    // its entry on Write sidecar).
    private void TakeOut(AreaDraft draft, string stand)
    {
        List<string> left = [.. draft.State.Stands.Where(s => !IsStand(s, stand))];
        if (left.Count > 0)
        {
            draft.State = draft.State with { Stands = left };
            return;
        }

        string name = draft.State.Name;
        if (draft.Source is null)
        {
            _areaDrafts.Remove(draft);
        }
        else
        {
            draft.State = draft.State with { Stands = [] };
        }

        StatusText = AirportEditorGateAreaText.AreaRemoved(name);
    }

    // The area New area takes the stand out of (null when no area covers it), or why New area is not offered: the area
    // covering it is another file's, or covers it by a pattern or a {n} name rather than listing it.
    private (AreaDraft? From, string? Refusal) MoveSource(AreaEntry? owner, string stand)
    {
        if (owner is null)
        {
            return (null, null);
        }

        if (owner.Draft is not { } draft)
        {
            return (null, AirportEditorGateAreaText.InReadOnlyArea(stand, owner.Label));
        }

        StandEditCheck check = CheckStand(draft.State, stand, add: false);
        return check.Outcome == StandEditOutcome.Allowed ? (draft, null) : (null, check.Message);
    }

    // The sim's rule for the edit when the layout holds the stand; else only the rules that need no layout.
    private StandEditCheck CheckStand(ParkingAreaState state, string stand, bool add)
    {
        if ((GateLayout() is { } layout) && (layout.FindParkingByName(stand) is { } node))
        {
            return GateAreaRules.CheckStandEdit(layout, state, node, add);
        }

        if (state.UsesNumber)
        {
            return new StandEditCheck(StandEditOutcome.Refused, GateAreaRules.NumberAreaRefusal(state.Name));
        }

        bool patternName = add && (stand.IndexOfAny(['*', '{', '}']) >= 0);
        return patternName
            ? new StandEditCheck(StandEditOutcome.Refused, GateAreaRules.PatternNameRefusal(stand))
            : new StandEditCheck(StandEditOutcome.Allowed, null);
    }

    // The areas in match order: the other files' (read-only), then the written file's as edited; skipped entries are not listed.
    private List<AreaEntry> AreaEntries()
    {
        List<AreaEntry> entries =
        [
            .. _areaBaseline
                .Others.Where(a => !a.Skipped)
                .Select(a => a.Alias is { } alias ? new AreaEntry(GateAreaRules.OtherFileLabel(a.Area, a.File ?? ""), alias, null, a) : null)
                .OfType<AreaEntry>(),
        ];
        entries.AddRange(_areaDrafts.Where(d => !d.Deleted).Select(d => new AreaEntry(d.State.Name, d.State.ToAlias(), d, ToArea(d))));
        return entries;
    }

    // Every area of the airport for the name rules, with the renamed draft's own entry; a renamed draft's name in the file
    // stays taken (by its source entry) until Write sidecar writes the rename, except for the draft being renamed itself.
    private (List<SidecarParkingArea> All, SidecarParkingArea? Self) AllAreas(AreaDraft? self)
    {
        List<SidecarParkingArea> all = [.. _areaBaseline.Others, .. _areaBaseline.Target.Where(a => a.Skipped)];
        SidecarParkingArea? own = null;
        foreach (AreaDraft draft in _areaDrafts.Where(d => !d.Deleted))
        {
            SidecarParkingArea area = ToArea(draft);
            own = ReferenceEquals(draft, self) ? area : own;
            all.Add(area);
            if (
                (!ReferenceEquals(draft, self))
                && (draft.Source is { } source)
                && (ParkingAreaState.Compact(source.Area) != ParkingAreaState.Compact(draft.State.Name))
            )
            {
                all.Add(source);
            }
        }

        return (all, own);
    }

    private SidecarParkingArea ToArea(AreaDraft draft) =>
        new(draft.State.Name, draft.State.Stands, draft.State.Airlines, draft.State.MaxAdg, _areaBaseline.File) { Alias = draft.State.ToAlias() };

    private static bool Covers(AreaEntry entry, string stand, AirportGroundLayout? layout)
    {
        if (entry.Alias.Stands.Any(s => IsStand(s, stand)))
        {
            return true;
        }

        return (layout is not null) && (ArrivalExitSide.AllAreaStands(layout, [entry.Alias])[0].Stands.Any(s => IsStand(s.Name, stand)));
    }

    private static AirportEditorGateAreaShown Describe(List<AreaEntry> entries, int index, string stand, AirportGroundLayout? layout)
    {
        AreaEntry entry = entries[index];
        ParkingAreaState state = entry.Draft?.State ?? StateOf(entry.Area);
        GateAreaFitResult? fit = layout is null ? null : GateAreaFit.ForArea(layout, entry.Alias);
        string? estimate = fit?.Tightest is { } tightest ? AirportEditorGateAreaText.Estimate(tightest) : null;
        IReadOnlyList<string> sizeNotes =
            (layout is null) || (fit is null) ? [] : GateAreaRules.SizeNotes(state.MaxAdg, fit, GateAreaFit.AirportCeiling(layout));
        return new AirportEditorGateAreaShown(
            entry.Label,
            state.Name,
            entry.Draft is not null,
            state.UsesNumber,
            Covers(entry, stand, layout),
            state.Airlines,
            state.MaxAdg,
            Chips(state, entry.Alias, layout, entry.Draft is not null),
            estimate,
            sizeNotes,
            Warnings(entries, index, state, layout)
        );
    }

    private static List<string> Warnings(List<AreaEntry> entries, int index, ParkingAreaState state, AirportGroundLayout? layout)
    {
        if (layout is null)
        {
            return [];
        }

        List<SidecarParkingArea> earlier = [.. entries.Take(index).Select(e => e.Area)];
        return
        [
            .. GateAreaRules.OverlapWarnings(layout, entries[index].Area.File, earlier, entries[index].Alias),
            .. GateAreaRules.NoMatchWarnings(layout, state),
        ];
    }

    // The stands the area covers in the layout (read-only when a pattern covers them), then its exact names the layout lacks;
    // every chip of an area the editor cannot write (another file's) is read-only.
    private static List<AirportEditorGateStandChip> Chips(ParkingAreaState state, ParkingAreaAlias alias, AirportGroundLayout? layout, bool editable)
    {
        bool fixedStands = (!editable) || (state.UsesNumber);
        List<string> exact = [.. state.Stands.Where(s => !SidecarParkingArea.IsPattern(s)).Select(s => s.Trim())];
        List<string> covered = layout is null
            ? []
            : [.. ArrivalExitSide.AllAreaStands(layout, [alias])[0].Stands.Select(s => s.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        List<AirportEditorGateStandChip> chips =
        [
            .. covered.Select(name => new AirportEditorGateStandChip(name, (fixedStands) || (!exact.Exists(e => IsStand(e, name))), null)),
        ];
        string? note = layout is null ? null : GateAreaRules.NotInLayout;
        chips.AddRange(exact.Where(e => !covered.Exists(c => IsStand(c, e))).Select(e => new AirportEditorGateStandChip(e, fixedStands, note)));
        return chips;
    }

    // One area the panel lists: its drop-down label, the alias the loader reads, its draft when the written file holds it,
    // and its entry as written (or as it would be).
    private sealed record AreaEntry(string Label, ParkingAreaAlias Alias, AreaDraft? Draft, SidecarParkingArea Area);

    // One entry of the written file as edited: the entry it came from (null for a new area) and its state now.
    private sealed class AreaDraft(SidecarParkingArea? source, ParkingAreaState state)
    {
        public SidecarParkingArea? Source { get; } = source;

        public ParkingAreaState State { get; set; } = state;

        public bool Deleted => State.Stands.Count == 0;

        public bool Changed =>
            (Source is not { } s)
            || (!string.Equals(s.Area, State.Name, StringComparison.Ordinal))
            || (!SameNames(s.Stands, State.Stands))
            || (!SameNames(s.Airlines, State.Airlines))
            || (s.MaxAdg != State.MaxAdg);
    }
}

internal static partial class AirportEditorViewModelGateAreasLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Gate areas for {Airport}: {Count} in {File}, {Carried} edits carried")]
    internal static partial void GateAreasForInEditsCarried(this ILogger logger, string? airport, int count, string? file, int carried);
}
