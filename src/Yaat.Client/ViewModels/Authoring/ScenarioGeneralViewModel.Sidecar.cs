using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Client.ViewModels.Authoring;

// The Settings section's YAAT-only fields: the live session flag (a part of the document), and the active runways and the
// student's lowest position, which the session holds beside the document (ScenarioEditSession.SidecarOnly) and a save
// writes to the scenario sidecar. With sidecar writing off those two are shown disabled, with the session's note.
public sealed partial class ScenarioGeneralViewModel
{
    /// <summary>The error an active-runways box shows when navdata is not loaded, so its runways cannot be checked.</summary>
    public const string RunwaysNeedNavdataText = "Navdata not loaded: the runways can't be checked.";

    /// <summary>The start of an active-runways box's watermark when a start-time ARWY trigger sets its airport's runways.</summary>
    public const string ArwyWatermarkPrefix = "From ARWY trigger: ";

    /// <summary>The name of the setting that holds the lowest position the student works, wherever the editor names it.</summary>
    public const string LowestPositionLabel = "Lowest position worked";

    private static readonly ScenarioPickOption NoLowestPosition = new("", "None");

    private readonly ObservableCollection<ScenarioActiveRunwaysRowViewModel> _activeRunwayRows = [];
    private readonly ObservableCollection<ScenarioActiveRunwaysRowViewModel> _mainActiveRunwayRows = [];
    private readonly ObservableCollection<ScenarioActiveRunwaysRowViewModel> _otherActiveRunwayRows = [];
    private readonly ObservableCollection<ScenarioPickOption> _lowestPositionOptions = [];
    private readonly Func<NavigationDatabase?> _navData;
    private bool _liveSession;
    private string _lowestPosition = "";

    /// <summary>Gets one active-runways box per scenario airport: the manifest's airports (primary first), then the sidecar's others.</summary>
    public IReadOnlyList<ScenarioActiveRunwaysRowViewModel> ActiveRunwayRows => _activeRunwayRows;

    /// <summary>
    /// Gets the boxes shown open, in <see cref="ActiveRunwayRows"/> order: the primary airport and each airport with runways
    /// set or a start-time ARWY trigger.
    /// </summary>
    public IReadOnlyList<ScenarioActiveRunwaysRowViewModel> MainActiveRunwayRows => _mainActiveRunwayRows;

    /// <summary>Gets the other airports' boxes, under the collapsed "Other airports" group, in <see cref="ActiveRunwayRows"/> order.</summary>
    public IReadOnlyList<ScenarioActiveRunwaysRowViewModel> OtherActiveRunwayRows => _otherActiveRunwayRows;

    /// <summary>Gets a value indicating whether any airport's box sits under "Other airports".</summary>
    public bool HasOtherAirports => _otherActiveRunwayRows.Count > 0;

    /// <summary>Gets the "Other airports" group's header, with the number of boxes in it.</summary>
    public string OtherAirportsHeader => $"Other airports ({_otherActiveRunwayRows.Count})";

    /// <summary>Gets the refresh of the active-runways boxes once the startup navdata load ends. Tests await it.</summary>
    public Task NavDataRefreshed { get; }

    /// <summary>
    /// Rebuilds the active-runways boxes from the document as it is now (its airports and ARWY watermarks), keeping the text
    /// typed in a box whose airport is still listed: after an edit made elsewhere, and once navdata is loaded.
    /// </summary>
    public void RefreshActiveRunways() => RebuildActiveRunwayRows(keepTyped: true);

    /// <summary>
    /// Gets the lowest position picker's options: "None", then DEL up to the student position's level (DEL to CTR
    /// when its level is unknown), plus the value held when it is above the student, so it shows until it is changed.
    /// </summary>
    public IReadOnlyList<ScenarioPickOption> LowestPositionOptions => _lowestPositionOptions;

    /// <summary>Gets a value indicating whether the active runways and the lowest position can be edited: the session holds the sidecar.</summary>
    public bool IsSidecarEditable => _session.HoldsSidecar;

    /// <summary>Gets why the active runways and the lowest position cannot be edited (the session's note); null when they can.</summary>
    public string? SidecarOffNote => _session.HoldsSidecar ? null : _session.SidecarNote;

    /// <summary>Gets or sets the scenario's live session flag; a change is committed as one undo step.</summary>
    public bool LiveSession
    {
        get => _liveSession;
        set
        {
            if (SetProperty(ref _liveSession, value))
            {
                Apply("Edit live session", s => s.LiveSession = value);
            }
        }
    }

    /// <summary>
    /// Gets or sets the lowest position picker's selection; the user's pick is committed as one undo step, and
    /// "None" removes the setting. Null, the value held, and any pick while sidecar writing is off write nothing.
    /// </summary>
    public ScenarioPickOption? LowestPositionSelection
    {
        get => _lowestPositionOptions.FirstOrDefault(o => o.Value == _lowestPosition);
        set
        {
            if ((value is null) || (value.Value == _lowestPosition) || !_session.HoldsSidecar)
            {
                return;
            }

            _lowestPosition = value.Value;
            OnPropertyChanged(nameof(LowestPositionSelection));
            AtcPositionLevel? level = AtcPositionLevels.TryParse(value.Value, out AtcPositionLevel parsed) ? parsed : null;
            ApplySidecarOnly("Edit lowest position worked", _session.SidecarOnly.WithLowestPosition(level));
            RebuildLowestPositionOptions();
        }
    }

    // Rebuilds the active-runways boxes on the UI thread once the startup navdata load ends; a failed load changes nothing.
    private async Task RefreshWhenNavDataReadyAsync(Task navDataReady)
    {
        try
        {
            await navDataReady.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure(ex, "waiting for the navdata load");
            return;
        }

        await PostAsync(() =>
            {
                if (!_disposed)
                {
                    RefreshActiveRunways();
                }
            })
            .ConfigureAwait(false);
    }

    // Re-reads the live session flag, the lowest position and every active-runways box from the session.
    private void ReloadSidecarFields()
    {
        _ = SetProperty(ref _liveSession, _session.Document.Scenario.LiveSession, nameof(LiveSession));
        _lowestPosition = _session.SidecarOnly.StudentLowestPosition is { } level ? AtcPositionLevels.Code(level) : "";
        OnPropertyChanged(nameof(LowestPositionSelection));
        RebuildActiveRunwayRows(keepTyped: false);
    }

    // The lowest position picker's options for the document's student position, resolved in the checked ARTCC config as the
    // checks resolve it: the levels it may work down to, and the value held when it is above them. Rebuilt with the other
    // pickers' options, so a student position edit, a config load and a reload each refresh it.
    private void RebuildLowestPositionOptions()
    {
        string callsign = StripCheckInputs.From(_session.Document.Scenario, CheckedArtccConfig).StudentCallsign;
        IReadOnlyList<AtcPositionLevel> allowed = AtcPositionLevels.AllowedLowest(callsign);
        List<ScenarioPickOption> options =
        [
            NoLowestPosition,
            .. Enum.GetValues<AtcPositionLevel>()
                .Where(level => allowed.Contains(level) || (AtcPositionLevels.Code(level) == _lowestPosition))
                .Select(level => new ScenarioPickOption(AtcPositionLevels.Code(level), AtcPositionLevels.Code(level))),
        ];
        ScenarioFieldText.SetOptions(_lowestPositionOptions, options, () => OnPropertyChanged(nameof(LowestPositionSelection)));
    }

    // Writes one box's runways: blank removes its airport, a list that does not read shows the parser's error and writes
    // nothing, and NONE alone is the empty list.
    private void CommitActiveRunways(ScenarioActiveRunwaysRowViewModel row)
    {
        if (!_session.HoldsSidecar)
        {
            return;
        }

        string text = row.Text.Trim();
        IReadOnlyList<string>? tokens = null;
        if (text.Length > 0)
        {
            (tokens, string? error) = ReadRunways(row.Airport, text);
            if (error is not null)
            {
                row.Error = error;
                return;
            }
        }

        row.Error = null;
        row.Text = (tokens is null) ? "" : RunwaysText(tokens);
        ApplySidecarOnly("Edit active runways", _session.SidecarOnly.WithRunways(row.Airport, tokens));
    }

    // A runway list read as the ARWY command reads it: its tokens, or the parser's refusal.
    private (IReadOnlyList<string>? Tokens, string? Error) ReadRunways(string airport, string text)
    {
        if (_navData() is not { } navDb)
        {
            return (null, RunwaysNeedNavdataText);
        }

        ActiveRunwayParseResult parsed = ActiveRunwayListParser.ParseWithNone(airport, text, navDb);
        return parsed.IsSuccess ? ([.. parsed.Runways.Select(r => r.ToToken())], null) : (null, parsed.Error);
    }

    private static string RunwaysText(IReadOnlyList<string> tokens) => (tokens.Count == 0) ? "NONE" : ActiveRunwaysEditor.ToText(tokens);

    private void ApplySidecarOnly(string description, ScenarioSidecarOnly value)
    {
        _ = _session.EditSidecarOnly(description, value);
        RebuildActiveRunwayRows(keepTyped: true);
        Edited?.Invoke(this, EventArgs.Empty);
    }

    // One box per scenario airport, each box kept while its airport stays; a box keeps its text when keepTyped (a commit
    // elsewhere), else shows the settings' runways. The watermark names a start-time ARWY trigger's runways for an airport
    // the settings leave unset.
    private void RebuildActiveRunwayRows(bool keepTyped)
    {
        Scenario scenario = _session.Document.Scenario;
        IReadOnlyDictionary<string, IReadOnlyList<string>> runways = _session.SidecarOnly.ActiveRunwayTokens;
        NavigationDatabase? navDb = _navData();
        IReadOnlyDictionary<string, List<string>?> arwy =
            (navDb is null) ? new Dictionary<string, List<string>?>() : ScenarioArwyTriggers.Read(scenario, navDb).ActiveRunways;
        List<ScenarioActiveRunwaysRowViewModel> rows =
        [
            .. ScenarioAirports(scenario, navDb, runways, arwy)
                .Select(airport =>
                    _activeRunwayRows.FirstOrDefault(r => r.Airport == airport) ?? new ScenarioActiveRunwaysRowViewModel(airport, CommitActiveRunways)
                ),
        ];
        foreach (ScenarioActiveRunwaysRowViewModel row in rows)
        {
            ShowRow(row, runways, arwy, resetText: !keepTyped || !_activeRunwayRows.Contains(row));
        }

        ReplaceRows(_activeRunwayRows, rows);
        RegroupActiveRunwayRows(rows, scenario, runways, arwy, keepTyped);
    }

    // Splits the boxes between the open list (the primary, runways set, an ARWY trigger) and "Other airports". The primary
    // and an ARWY trigger's airports are always open. When keepTyped (a commit), an open box stays open and a box under
    // "Other airports" stays there though runways were set for it, so focus and place survive the commit, until the next
    // reload or undo.
    private void RegroupActiveRunwayRows(
        List<ScenarioActiveRunwaysRowViewModel> rows,
        Scenario scenario,
        IReadOnlyDictionary<string, IReadOnlyList<string>> runways,
        IReadOnlyDictionary<string, List<string>?> arwy,
        bool keepTyped
    )
    {
        string primary = string.IsNullOrWhiteSpace(scenario.PrimaryAirportId) ? "" : NavigationDatabase.NormalizeAirport(scenario.PrimaryAirportId);
        bool Always(string airport) => (airport == primary) || arwy.ContainsKey(airport);
        bool Stored(ScenarioActiveRunwaysRowViewModel row) =>
            keepTyped
                ? _mainActiveRunwayRows.Contains(row) || (!_otherActiveRunwayRows.Contains(row) && runways.ContainsKey(row.Airport))
                : runways.ContainsKey(row.Airport);
        bool Open(ScenarioActiveRunwaysRowViewModel row) => Always(row.Airport) || Stored(row);
        List<ScenarioActiveRunwaysRowViewModel> open = [.. rows.Where(Open)];
        ReplaceRows(_mainActiveRunwayRows, open);
        ReplaceRows(_otherActiveRunwayRows, [.. rows.Except(open)]);
        OnPropertyChanged(nameof(HasOtherAirports));
        OnPropertyChanged(nameof(OtherAirportsHeader));
    }

    private static void ReplaceRows(ObservableCollection<ScenarioActiveRunwaysRowViewModel> target, List<ScenarioActiveRunwaysRowViewModel> rows)
    {
        if (rows.SequenceEqual(target))
        {
            return;
        }

        target.Clear();
        foreach (ScenarioActiveRunwaysRowViewModel row in rows)
        {
            target.Add(row);
        }
    }

    private static void ShowRow(
        ScenarioActiveRunwaysRowViewModel row,
        IReadOnlyDictionary<string, IReadOnlyList<string>> runways,
        IReadOnlyDictionary<string, List<string>?> arwy,
        bool resetText
    )
    {
        bool isSet = runways.TryGetValue(row.Airport, out IReadOnlyList<string>? tokens);
        if (resetText)
        {
            row.Text = (isSet && (tokens is not null)) ? RunwaysText(tokens) : "";
            row.Error = null;
        }

        row.Watermark =
            (!isSet && arwy.TryGetValue(row.Airport, out List<string>? set) && (set is not null)) ? ArwyWatermarkPrefix + RunwaysText(set) : null;
    }

    // The scenario's airports as its resource manifest lists them (the primary first; the primary alone without navdata),
    // then each airport only the settings or a start-time ARWY trigger list, once each by its normalized id.
    private List<string> ScenarioAirports(
        Scenario scenario,
        NavigationDatabase? navDb,
        IReadOnlyDictionary<string, IReadOnlyList<string>> runways,
        IReadOnlyDictionary<string, List<string>?> arwy
    )
    {
        IEnumerable<string> listed =
            (navDb is not null) ? ScenarioResourceManifest.FromJson(_session.Document.Write()).AirportIds
            : string.IsNullOrWhiteSpace(scenario.PrimaryAirportId) ? []
            : [scenario.PrimaryAirportId];
        return [.. listed.Select(NavigationDatabase.NormalizeAirport).Concat(runways.Keys).Concat(arwy.Keys).Distinct(StringComparer.Ordinal)];
    }
}

/// <summary>
/// One active-runways box of the General tab: a scenario airport and the runway list typed for it, as the ARWY command
/// reads it (NONE alone for none). Its Commit command (the view calls it on focus loss or Enter) writes the list; a list
/// that does not read shows <see cref="Error"/> and writes nothing.
/// </summary>
/// <param name="airport">The airport, normalized as the sidecar keys it.</param>
/// <param name="commit">Writes the box's text.</param>
public sealed partial class ScenarioActiveRunwaysRowViewModel(string airport, Action<ScenarioActiveRunwaysRowViewModel> commit) : ObservableObject
{
    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _watermark;

    /// <summary>Gets the airport, the box's label.</summary>
    public string Airport { get; } = airport;

    /// <summary>Gets the box's accessible name: "{airport} active runways".</summary>
    public string AccessibleName => $"{Airport} active runways";

    [RelayCommand]
    private void Commit() => commit(this);
}
