using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Aircraft tab over one <see cref="ScenarioEditSession"/>: one read-only row per scenario aircraft in document order,
/// the selected row, and Add, Duplicate and Remove, each one undo step. The rows follow the session's document after every
/// edit and on <see cref="Reload"/> (undo or redo replaced the document): refreshed in place while its aircraft ids and
/// their order are unchanged, made anew otherwise. The selection is held by
/// aircraft id: when its aircraft is gone, the row now at its index is selected, else the last row, else none. A reload
/// that brings back exactly one aircraft selects it; one that takes away exactly one aircraft this tab added selects
/// what was selected before that add. The grid's sort is the view's own and never reorders the document.
/// </summary>
public sealed partial class ScenarioAircraftViewModel : ObservableObject
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioAircraftViewModel>();

    private readonly ScenarioEditSession _session;
    private readonly ScenarioBrowserServices _services;
    private readonly Func<IDisposable> _questionFlow;

    // Each aircraft Add or Duplicate made, by its id, with the id selected before it (null for none).
    private readonly Dictionary<string, string?> _priorSelection = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DuplicateAircraftCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveAircraftCommand))]
    private ScenarioAircraftRowViewModel? _selected;

    /// <summary>Initializes a new instance of the <see cref="ScenarioAircraftViewModel"/> class with nothing selected.</summary>
    /// <param name="session">The open working copy's session.</param>
    /// <param name="services">The clock and random source new aircraft ids are made from, and the grid layout preference.</param>
    /// <param name="questionFlow">Starts the question flow the remove-several question and the parking picker hold while open.</param>
    public ScenarioAircraftViewModel(ScenarioEditSession session, ScenarioBrowserServices services, Func<IDisposable> questionFlow)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _questionFlow = questionFlow ?? throw new ArgumentNullException(nameof(questionFlow));
        Rebuild(null, -1);
    }

    /// <summary>Raised after a command wrote to the document.</summary>
    public event EventHandler? Edited;

    /// <summary>Starts a question flow the browser counts: one of this tab's dialogs is about to open.</summary>
    /// <returns>The scope that ends the flow.</returns>
    public IDisposable BeginQuestionFlow() => _questionFlow();

    /// <summary>Gets the scenario's aircraft, one row each, in the document's order.</summary>
    public ObservableCollection<ScenarioAircraftRowViewModel> Rows { get; } = [];

    /// <summary>Gets the grid's saved column order, widths and sort; null when none was saved.</summary>
    public SavedGridLayout? GridLayout => _services.Preferences.ScenarioEditorAircraftGrid;

    /// <summary>Saves the grid's column order, widths and sort; a view-only preference, never an edit.</summary>
    /// <param name="layout">The layout the grid shows now.</param>
    public void SaveGridLayout(SavedGridLayout layout) => _services.Preferences.SetScenarioEditorAircraftGrid(layout);

    /// <summary>
    /// Rebuilds the rows from the session's document after undo or redo replaced it. Exactly one aircraft id new since
    /// the last rows is selected (an undone Remove, a redone Add); else exactly one id gone that this tab added selects
    /// what was selected before the add; else the selected aircraft stays selected, by the selection rule.
    /// </summary>
    public void Reload()
    {
        var before = new HashSet<string>(Rows.Select(r => r.Id), StringComparer.Ordinal);
        var after = new HashSet<string>(_session.Document.Scenario.Aircraft.Select(a => a.Id), StringComparer.Ordinal);
        string[] appeared = [.. after.Where(id => !before.Contains(id))];
        string[] gone = [.. before.Where(id => !after.Contains(id))];
        string? id = Selected?.Id;
        if (appeared.Length == 1)
        {
            id = appeared[0];
        }
        else if ((gone.Length == 1) && _priorSelection.TryGetValue(gone[0], out string? prior))
        {
            id = prior;
        }

        Rebuild(id, Selected?.Index ?? -1);
    }

    /// <summary>Appends a new aircraft (a Parking start) and selects it.</summary>
    [RelayCommand]
    private void AddAircraft()
    {
        ScenarioAircraft aircraft = ScenarioAircraftFactory.NewAircraft(_session.Document.Scenario, _services.Clock.GetUtcNow(), _services.Random);
        _priorSelection[aircraft.Id] = Selected?.Id;
        Apply("Add aircraft", s => s.Aircraft.Add(aircraft), aircraft.Id);
    }

    /// <summary>
    /// Inserts a copy of each selected aircraft right after it, each with a new id and a callsign no other aircraft has, all
    /// as one undo step ("Duplicate aircraft", or "Duplicate {n} aircraft" for several), and selects the last copy in
    /// document order.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void DuplicateAircraft()
    {
        int[] indices = SelectedDocumentIndices("Duplicate aircraft");
        if (indices.Length == 0)
        {
            return;
        }

        DateTimeOffset now = _services.Clock.GetUtcNow();
        var working = new Scenario { Aircraft = [.. _session.Document.Scenario.Aircraft] };
        List<(int Index, ScenarioAircraft Copy)> copies = [];
        for (int k = indices.Length - 1; k >= 0; k--)
        {
            ScenarioAircraft copy = ScenarioAircraftFactory.Duplicate(working, working.Aircraft[indices[k]], now, _services.Random);
            working.Aircraft.Insert(indices[k] + 1, copy);
            copies.Add((indices[k] + 1, copy));
            _priorSelection[copy.Id] = Selected?.Id;
        }

        string description = (indices.Length == 1) ? "Duplicate aircraft" : $"Duplicate {indices.Length} aircraft";
        Apply(
            description,
            s =>
            {
                foreach ((int index, ScenarioAircraft copy) in copies)
                {
                    s.Aircraft.Insert(index, copy);
                }
            },
            copies[0].Copy.Id
        );
    }

    /// <summary>
    /// Removes the selected aircraft, asking first when more than one is selected, all as one undo step ("Remove aircraft",
    /// or "Remove {n} aircraft" for several); the row now at the first removed index is selected, else the last row, else none.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RemoveAircraftAsync()
    {
        int count = SelectedIds.Count;
        if (count == 0)
        {
            return;
        }

        if (count > 1)
        {
            using IDisposable flow = BeginQuestionFlow();
            if (!await _services.Prompts.ConfirmRemoveAircraftAsync(count))
            {
                return;
            }
        }

        int[] indices = SelectedDocumentIndices("Remove aircraft");
        if (indices.Length == 0)
        {
            return;
        }

        string firstId = _session.Document.Scenario.Aircraft[indices[0]].Id;
        string[] removedIds = [.. indices.Select(i => _session.Document.Scenario.Aircraft[i].Id)];
        string description = (indices.Length == 1) ? "Remove aircraft" : $"Remove {indices.Length} aircraft";
        Apply(
            description,
            s =>
            {
                for (int k = indices.Length - 1; k >= 0; k--)
                {
                    s.Aircraft.RemoveAt(indices[k]);
                }

                // A removed aircraft's spawn placement goes with it, in the same undo step.
                foreach (string removed in removedIds)
                {
                    StripSpawnPlacement.Prune(s, removed);
                }
            },
            firstId,
            indices[0]
        );
    }

    private bool HasSelection() => Selected is not null;

    // The selected aircraft's index in the document: the row's own index while it still holds that aircraft, else the
    // first aircraft with its id; null with nothing selected, or (logged) when the document no longer holds it.
    private int? SelectedDocumentIndex(string what)
    {
        if (Selected is not { } selected)
        {
            return null;
        }

        List<ScenarioAircraft> aircraft = _session.Document.Scenario.Aircraft;
        if ((selected.Index < aircraft.Count) && string.Equals(aircraft[selected.Index].Id, selected.Id, StringComparison.Ordinal))
        {
            return selected.Index;
        }

        int found = aircraft.FindIndex(a => string.Equals(a.Id, selected.Id, StringComparison.Ordinal));
        if (found >= 0)
        {
            return found;
        }

        Log.ScenarioEditorSkippedTheSelectedAircraft(what, selected.Id);

        return null;
    }

    // The selected aircraft's document indices, in document order, as SelectedIds reports them; an id the document no
    // longer holds is skipped (logged).
    private int[] SelectedDocumentIndices(string what)
    {
        List<string> ids = [.. SelectedIds];
        var indices = new List<int>(ids.Count);
        foreach (string id in ids)
        {
            int index = DocumentIndexOf(id);
            if (index >= 0)
            {
                indices.Add(index);
            }
            else
            {
                Log.ScenarioEditorSkippedTheSelectedAircraft(what, id);
            }
        }

        return [.. indices];
    }

    // One edit as one undo step, then the rows rebuilt with selectId selected (by the selection rule when it is gone).
    private void Apply(string description, Action<Scenario> change, string selectId) => Apply(description, change, selectId, Selected?.Index ?? -1);

    // One edit as one undo step, then the rows rebuilt with selectId selected, the row at oldIndex when it is gone. An
    // edit that changed nothing keeps the rows and the selection, re-shows only the committed field's value (every other
    // field keeps its text and its error) and reports nothing.
    private void Apply(string description, Action<Scenario> change, string selectId, int oldIndex)
    {
        if (!_session.Edit(description, change))
        {
            ReloadField(description);
            return;
        }

        Rebuild(selectId, oldIndex);
        Edited?.Invoke(this, EventArgs.Empty);
    }

    // The rows from the document as it is now, with the aircraft of the id selected; when it is gone, the row at the old
    // index, else the last row, else none. No id selects none. When the document holds the rows' ids in the rows' order,
    // each row is refreshed in place, so the grid keeps its row containers (a click being handled still names its row)
    // and its selection; otherwise the rows are made anew. A selection that stays on the same row re-shows the panel.
    private void Rebuild(string? id, int oldIndex)
    {
        List<ScenarioAircraft> aircraft = _session.Document.Scenario.Aircraft;
        if (SameIds(aircraft))
        {
            for (int i = 0; i < aircraft.Count; i++)
            {
                Rows[i].Update(aircraft[i], i);
            }
        }
        else
        {
            Rows.Clear();
            for (int i = 0; i < aircraft.Count; i++)
            {
                Rows.Add(new ScenarioAircraftRowViewModel(aircraft[i], i));
            }
        }

        ScenarioAircraftRowViewModel? before = Selected;
        Selected = Pick(id, oldIndex);
        if (ReferenceEquals(before, Selected))
        {
            LoadDetail();
        }
    }

    // Whether the document's aircraft have the rows' ids, in the rows' order.
    private bool SameIds(List<ScenarioAircraft> aircraft) =>
        (aircraft.Count == Rows.Count) && aircraft.Select(a => a.Id).SequenceEqual(Rows.Select(r => r.Id), StringComparer.Ordinal);

    private ScenarioAircraftRowViewModel? Pick(string? id, int oldIndex)
    {
        if ((id is null) || (Rows.Count == 0))
        {
            return null;
        }

        ScenarioAircraftRowViewModel? same = Rows.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (same is not null)
        {
            return same;
        }

        return ((oldIndex >= 0) && (oldIndex < Rows.Count)) ? Rows[oldIndex] : Rows[^1];
    }
}

internal static partial class ScenarioAircraftViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: {What} skipped: the selected aircraft {Id} is not in the document")]
    internal static partial void ScenarioEditorSkippedTheSelectedAircraft(this ILogger logger, string what, string id);
}
