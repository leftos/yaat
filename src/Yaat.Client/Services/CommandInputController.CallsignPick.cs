using Yaat.Client.Models;
using Yaat.Sim;

namespace Yaat.Client.Services;

/// <summary>
/// The suggestion list as the question which of several matching aircraft a sent line means. It is the ordinary list with
/// <see cref="CallsignPickItem"/> rows, so whatever rebuilds or closes that list ends the question too.
/// </summary>
public partial class CommandInputController
{
    private const int MaxNumberedPicks = 9;

    /// <summary>Whether the open list asks for one of several matching aircraft.</summary>
    public bool IsPickingCallsign => IsSuggestionsVisible && (Suggestions is [CallsignPickItem, ..]);

    /// <summary>The highlighted aircraft row, or null when the list asks for no aircraft or none is highlighted.</summary>
    public CallsignPickItem? HighlightedPick =>
        (IsPickingCallsign && (SelectedSuggestionIndex >= 0) && (SelectedSuggestionIndex < Suggestions.Count))
            ? Suggestions[SelectedSuggestionIndex] as CallsignPickItem
            : null;

    /// <summary>The row the digit <paramref name="number"/> picks, or null when the list has none.</summary>
    public CallsignPickItem? PickNumbered(int number) =>
        (IsPickingCallsign && (number is >= 1 and <= MaxNumberedPicks) && (number <= Suggestions.Count))
            ? Suggestions[number - 1] as CallsignPickItem
            : null;

    /// <summary>Lists every aircraft <paramref name="ambiguity"/> matches, the first one highlighted.</summary>
    /// <param name="line">The refused line, which the span of <paramref name="ambiguity"/> is in.</param>
    /// <param name="ambiguity">The word that matches several aircraft.</param>
    internal void OpenCallsignPick(string line, AmbiguousCallsign ambiguity)
    {
        // The next text or caret change must close this list, so nothing may be left that makes the controller skip one.
        _pendingSuppressions = 0;
        ResetHistoryNavigation();

        Suggestions.Clear();
        for (int i = 0; i < ambiguity.Candidates.Count; i++)
        {
            Suggestions.Add(PickRow(line, ambiguity, i));
        }

        IsSuggestionsVisible = Suggestions.Count > 0;
        SelectedSuggestionIndex = IsSuggestionsVisible ? 0 : -1;
    }

    private static CallsignPickItem PickRow(string line, AmbiguousCallsign ambiguity, int index)
    {
        AircraftModel aircraft = ambiguity.Candidates[index];
        return new CallsignPickItem
        {
            Kind = SuggestionKind.Callsign,
            Number = (index < MaxNumberedPicks) ? $"{index + 1}" : "",
            Text = aircraft.Callsign,
            Description = $"{aircraft.FiledAircraftType} {aircraft.Departure}-{aircraft.Destination}".Trim(),
            Whereabouts = WhereaboutsOf(aircraft),
            InsertText = line[..ambiguity.Start] + aircraft.Callsign + line[ambiguity.End..],
            CaretAfterInsert = ambiguity.Start + aircraft.Callsign.Length,
        };
    }

    private static string WhereaboutsOf(AircraftModel aircraft)
    {
        if (aircraft.IsDelayed)
        {
            return aircraft.StatusDisplay;
        }

        if (aircraft.IsOnGround)
        {
            return aircraft.SmartStatus;
        }

        double hundreds = Math.Round(aircraft.Altitude / 100, MidpointRounding.AwayFromZero) * 100;
        return $"{AircraftStatusDescriber.FormatAltitudeCompact(hundreds)}, hdg {aircraft.HeadingDisplay}";
    }
}
