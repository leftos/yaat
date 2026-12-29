namespace Yaat.Phraseology;

/// <summary>One thing said: an instruction, a report or a request. The kinds are closed, so a test can walk them.</summary>
public abstract record Item
{
    private protected Item() { }
}

/// <summary>One transmission.</summary>
/// <param name="Callsign">The aircraft it is to or from.</param>
/// <param name="Framing">Who is named.</param>
/// <param name="Items">What is said, in order.</param>
public sealed record Utterance(CallsignForms Callsign, Framing Framing, IReadOnlyList<Item> Items);
