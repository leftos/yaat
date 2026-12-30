namespace Yaat.Client.Services;

/// <summary>
/// A row of the list that asks which of several matching aircraft a typed callsign means. <see cref="SuggestionItem.InsertText"/>
/// is the whole line with this aircraft's callsign in place of the typed word.
/// </summary>
public sealed class CallsignPickItem : SuggestionItem
{
    /// <summary>The digit that picks the row, or empty for a row past the ninth.</summary>
    public required string Number { get; init; }

    /// <summary>Where the aircraft is: its status on the ground, its altitude and heading in the air.</summary>
    public required string Whereabouts { get; init; }
}
