using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Scenario Editor's YAAT-only chip in the status bar: whether the open scenario is still ATCTrainer-compatible, and
/// otherwise each YAAT-only setting it uses (one per part <see cref="WorkingCopyExporter.FindYaatOnlyParts"/> finds, the
/// scan the export runs), each with a link to where it is edited. Runs on the UI thread, reading the live document.
/// </summary>
public sealed partial class ScenarioYaatOnlyViewModel : ObservableObject
{
    /// <summary>The chip's text for a scenario that uses no YAAT-only setting.</summary>
    public const string CompatibleText = "ATCTrainer-compatible";

    /// <summary>The line under the list's header.</summary>
    public const string HintText = "Remove these to make the scenario ATCTrainer-compatible. Click one to go to it.";

    private readonly ScenarioEditSession _session;
    private readonly Action<ScenarioYaatOnlyRow> _goTo;
    private IReadOnlyList<ScenarioYaatOnlyRow> _rows = [];

    /// <summary>Initializes a new instance of the <see cref="ScenarioYaatOnlyViewModel"/> class and scans the document once.</summary>
    /// <param name="session">The open copy's session, whose document is scanned.</param>
    /// <param name="goTo">Goes to a row's setting: called by <see cref="GoToCommand"/> for a row that has a link.</param>
    public ScenarioYaatOnlyViewModel(ScenarioEditSession session, Action<ScenarioYaatOnlyRow> goTo)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(goTo);
        _session = session;
        _goTo = goTo;
        Recompute();
    }

    /// <summary>Gets each YAAT-only setting the scenario uses, in the scan's order.</summary>
    public IReadOnlyList<ScenarioYaatOnlyRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsCompatible));
                OnPropertyChanged(nameof(ChipText));
                OnPropertyChanged(nameof(HeaderText));
            }
        }
    }

    /// <summary>Gets a value indicating whether the scenario uses no YAAT-only setting, so ATCTrainer can run it.</summary>
    public bool IsCompatible => Rows.Count == 0;

    /// <summary>Gets the chip's text: "ATCTrainer-compatible", "YAAT-only: 1 setting" or "YAAT-only: {n} settings".</summary>
    public string ChipText =>
        Rows.Count switch
        {
            0 => CompatibleText,
            1 => "YAAT-only: 1 setting",
            int n => $"YAAT-only: {n} settings",
        };

    /// <summary>Gets the list's header: the chip's text, then that the scenario is not ATCTrainer-compatible.</summary>
    public string HeaderText => $"{ChipText} · not ATCTrainer-compatible";

    /// <summary>Scans the live document again; called after every edit, undo, redo and reload.</summary>
    public void Recompute()
    {
        Scenario scenario = _session.Document.Scenario;
        Rows = [.. WorkingCopyExporter.FindYaatOnlyParts(scenario).Select(p => ScenarioYaatOnlyRow.Of(p, scenario))];
    }

    // A row's link: goes to its setting; a row without one (liveSession) does nothing.
    [RelayCommand]
    private void GoTo(ScenarioYaatOnlyRow? row)
    {
        if (row?.Target is not null)
        {
            _goTo(row);
        }
    }
}

/// <summary>One row of the YAAT-only list: the setting, which one, and the tab it is edited on.</summary>
/// <param name="Setting">What the setting is ("VFR arrival generator", "Taxi time").</param>
/// <param name="Detail">
/// Which one: the generator's id or the aircraft's callsign (else "#" and its 1-based position); empty for the live session
/// flag.
/// </param>
/// <param name="Place">The tab it is edited on: "General" or "Aircraft".</param>
/// <param name="Target">Where to go; null for a setting the editor has no control for yet (the live session flag).</param>
public sealed record ScenarioYaatOnlyRow(string Setting, string Detail, string Place, YaatOnlyTarget? Target)
{
    private const string General = "General";
    private const string AircraftTab = "Aircraft";

    /// <summary>Gets a value indicating whether the row links to its setting.</summary>
    public bool HasLink => Target is not null;

    /// <summary>The row of a part the scan found.</summary>
    /// <param name="part">The part.</param>
    /// <param name="scenario">The scanned scenario, for an aircraft part's callsign.</param>
    /// <returns>The row.</returns>
    public static ScenarioYaatOnlyRow Of(YaatOnlyPart part, Scenario scenario)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(scenario);
        YaatOnlyTarget? target = part.Target;
        return part.Kind switch
        {
            WorkingCopyExporter.VfrArrivalGeneratorKind => new("VFR arrival generator", part.Name, General, target),
            WorkingCopyExporter.OverflightGeneratorKind => new("Overflight generator", part.Name, General, target),
            WorkingCopyExporter.GeneratorEnabledKind => new("Arrival generator Enabled", part.Name, General, target),
            WorkingCopyExporter.AircraftYaatFieldKind => AircraftRow(part, scenario),
            WorkingCopyExporter.LiveSessionKind => new("Live session", "", General, null),
            _ => new(part.Kind, part.Name, General, null),
        };
    }

    // An aircraft part: its field, and the aircraft by callsign (else "#" and its position); its own name without a target.
    private static ScenarioYaatOnlyRow AircraftRow(YaatOnlyPart part, Scenario scenario)
    {
        YaatOnlyTarget? target = part.Target;
        string setting = (target?.Field == WorkingCopyExporter.AircraftRpoNoteKey) ? "RPO note" : "Taxi time";
        if (target is null)
        {
            return new ScenarioYaatOnlyRow(setting, part.Name, AircraftTab, null);
        }

        ScenarioAircraft? aircraft = ((scenario.Aircraft is { } list) && (target.Index < list.Count)) ? list[target.Index] : null;
        return new ScenarioYaatOnlyRow(setting, WorkingCopyExporter.AircraftLabel(aircraft, target.Index), AircraftTab, target);
    }
}
