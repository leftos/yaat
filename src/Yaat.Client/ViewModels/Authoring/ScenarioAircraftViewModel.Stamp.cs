using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>The Aircraft tab's side of Apply Route: the selected aircraft as the document holds it, and the one-edit write of a stamp.</summary>
public sealed partial class ScenarioAircraftViewModel
{
    /// <summary>The undo description of an Apply Route write.</summary>
    public const string ApplyRouteStep = "Apply Route";

    /// <summary>The undo description of a Refresh callsigns and routes write.</summary>
    public const string RefreshStep = "Refresh callsigns and routes";

    /// <summary>The selected aircraft as the document holds it now, with its index in the document.</summary>
    /// <returns>The index and the aircraft; null with nothing selected or the selected aircraft gone from the document.</returns>
    public (int Index, ScenarioAircraft Aircraft)? SelectedForStamp() =>
        (SelectedDocumentIndex(ApplyRouteStep) is { } index) ? (index, _session.Document.Scenario.Aircraft[index]) : null;

    /// <summary>Every callsign in the scenario but that of the aircraft at <paramref name="documentIndex"/>, ignoring case.</summary>
    /// <param name="documentIndex">The index of the aircraft being stamped.</param>
    /// <returns>The other aircraft's callsigns.</returns>
    public IReadOnlySet<string> CallsignsExcept(int documentIndex)
    {
        List<ScenarioAircraft> aircraft = _session.Document.Scenario.Aircraft;
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < aircraft.Count; i++)
        {
            if (i != documentIndex)
            {
                taken.Add(aircraft[i].AircraftId);
            }
        }

        return taken;
    }

    /// <summary>
    /// Replaces the aircraft at <paramref name="documentIndex"/> with its stamped copy as one undo step "Apply Route", the rows
    /// rebuilt and <see cref="Edited"/> raised; nothing when that index no longer holds the aircraft the copy was made from.
    /// </summary>
    /// <param name="documentIndex">The aircraft's index in the document.</param>
    /// <param name="stamped">The stamped copy, with the same aircraft id as the one it replaces.</param>
    public void ApplyStamp(int documentIndex, ScenarioAircraft stamped)
    {
        ArgumentNullException.ThrowIfNull(stamped);
        List<ScenarioAircraft> aircraft = _session.Document.Scenario.Aircraft;
        if (
            (documentIndex < 0)
            || (documentIndex >= aircraft.Count)
            || !string.Equals(aircraft[documentIndex].Id, stamped.Id, StringComparison.Ordinal)
        )
        {
            Log.ScenarioEditorApplyRouteSkippedAircraft(stamped.Id, documentIndex);

            return;
        }

        Apply(
            ApplyRouteStep,
            s =>
            {
                string oldCallsign = s.Aircraft[documentIndex].AircraftId;
                s.Aircraft[documentIndex] = stamped;
                StripCallsignRename.Rename(s, oldCallsign, stamped.AircraftId);
            },
            stamped.Id
        );
    }

    /// <summary>
    /// Replaces each aircraft at its index with its stamped copy, all as one undo step "Refresh callsigns and routes", the rows
    /// rebuilt and <see cref="Edited"/> raised once; a copy whose index no longer holds the aircraft it was made from is
    /// skipped (logged), and nothing is written when every copy is.
    /// </summary>
    /// <param name="stamps">The index and stamped copy of each aircraft, each with the same aircraft id as the one it replaces.</param>
    /// <returns>The number of aircraft written.</returns>
    public int ApplyStamps(IReadOnlyList<(int Index, ScenarioAircraft Stamped)> stamps)
    {
        ArgumentNullException.ThrowIfNull(stamps);
        List<ScenarioAircraft> aircraft = _session.Document.Scenario.Aircraft;
        (int Index, ScenarioAircraft Stamped)[] fresh = [.. stamps.Where(s => HoldsAt(aircraft, s.Index, s.Stamped.Id))];
        if ((fresh.Length < stamps.Count) && Log.IsEnabled(LogLevel.Warning))
        {
            Log.ScenarioEditorRefreshSkippedAircraftNo(stamps.Count - fresh.Length);
        }

        if (fresh.Length == 0)
        {
            return 0;
        }

        Apply(
            RefreshStep,
            s =>
            {
                // Every copy first, then the rename: a reference to one refreshed aircraft is rewritten with the whole
                // batch's pairs, never chained through another aircraft's new callsign.
                var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach ((int index, ScenarioAircraft stamped) in fresh)
                {
                    renames[s.Aircraft[index].AircraftId] = stamped.AircraftId;
                    s.Aircraft[index] = stamped;
                }

                StripCallsignRename.Rename(s, renames);
            },
            Selected?.Id ?? fresh[0].Stamped.Id
        );
        return fresh.Length;
    }

    private static bool HoldsAt(List<ScenarioAircraft> aircraft, int index, string id) =>
        (index >= 0) && (index < aircraft.Count) && string.Equals(aircraft[index].Id, id, StringComparison.Ordinal);
}

internal static partial class ScenarioAircraftViewModelStampLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: Apply Route skipped: aircraft {Id} is not at index {Index}")]
    internal static partial void ScenarioEditorApplyRouteSkippedAircraft(this ILogger logger, string id, int index);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scenario editor: Refresh skipped {Count} aircraft no longer at their index")]
    internal static partial void ScenarioEditorRefreshSkippedAircraftNo(this ILogger logger, int count);
}
