namespace Yaat.Phraseology;

/// <summary>Where a text puts the callsign.</summary>
public enum CallsignPlace
{
    /// <summary>The text leaves it out.</summary>
    Left,
    First,
    Last,
}

/// <summary>Who a transmission names, in each of its two texts: a terminal with a column for the callsign leaves it out of the written one.</summary>
/// <param name="Station">The ground station's radio name; null when it is not said.</param>
/// <param name="Spoken">Where the spoken text puts the callsign.</param>
/// <param name="Written">Where the written text puts it.</param>
public sealed record Framing(Name? Station, CallsignPlace Spoken, CallsignPlace Written);
