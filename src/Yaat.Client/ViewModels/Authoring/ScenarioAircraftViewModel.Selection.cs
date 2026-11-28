using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Aircraft tab's multi-selection: the rows the grid holds selected (Ctrl-click and Shift-click), with
/// <see cref="Selected"/> the primary row the detail panel shows. Refresh callsigns and routes works over it.
/// </summary>
public sealed partial class ScenarioAircraftViewModel
{
    // The ids the grid holds selected, as it last reported them.
    private readonly HashSet<string> _selectedIds = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the ids of the selected aircraft in document order: every row the grid holds selected and the primary row, each
    /// once; an id no longer in the document is dropped.
    /// </summary>
    public IReadOnlyList<string> SelectedIds =>
        [.. Rows.Where(r => _selectedIds.Contains(r.Id) || string.Equals(r.Id, Selected?.Id, StringComparison.Ordinal)).Select(r => r.Id)];

    /// <summary>Takes the rows the grid holds selected, as the view reports them after each selection change.</summary>
    /// <param name="ids">The selected rows' aircraft ids.</param>
    public void SetSelectedIds(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _selectedIds.Clear();
        _selectedIds.UnionWith(ids);
        OnPropertyChanged(nameof(SelectedIds));
    }

    /// <summary>The document index of the aircraft with an id, as the document holds it now.</summary>
    /// <param name="aircraftId">The aircraft's document id (not its callsign).</param>
    /// <returns>The index, or -1 when the document no longer holds it.</returns>
    public int DocumentIndexOf(string aircraftId) =>
        _session.Document.Scenario.Aircraft.FindIndex(a => string.Equals(a.Id, aircraftId, StringComparison.Ordinal));

    /// <summary>The aircraft at a document index, as the document holds it now.</summary>
    /// <param name="documentIndex">The index; see <see cref="DocumentIndexOf"/>.</param>
    /// <returns>The aircraft.</returns>
    public ScenarioAircraft AircraftAt(int documentIndex) => _session.Document.Scenario.Aircraft[documentIndex];
}
