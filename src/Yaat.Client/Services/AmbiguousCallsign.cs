using Yaat.Client.Models;

namespace Yaat.Client.Services;

/// <summary>
/// A typed word that matches several aircraft: the word, the span it takes up in the text it was read from, and the aircraft it
/// matches in the matcher's own order. Putting one's callsign in place of the span makes the text name that aircraft alone.
/// </summary>
/// <param name="Token">The word, as the message quotes it.</param>
/// <param name="Start">Where the word starts in the text.</param>
/// <param name="End">The place after the word's last character.</param>
/// <param name="Candidates">Every aircraft the word matches.</param>
internal sealed record AmbiguousCallsign(string Token, int Start, int End, IReadOnlyList<AircraftModel> Candidates)
{
    /// <summary>What the user is told, naming the first of the <see cref="Candidates"/>.</summary>
    internal string Message => CallsignMatcher.FormatAmbiguityMessage(Token, Candidates);

    /// <summary>The same match in a text that has <paramref name="offset"/> more characters in front of the word.</summary>
    internal AmbiguousCallsign ShiftedBy(int offset) => this with { Start = Start + offset, End = End + offset };
}
