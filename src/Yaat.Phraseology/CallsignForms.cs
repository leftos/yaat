namespace Yaat.Phraseology;

/// <summary>The word a callsign carries for the wake its aircraft leaves.</summary>
public enum WakeWord
{
    None,
    Heavy,
    Super,
}

/// <summary>A callsign in every form it is said in. The host makes them, since the telephony of its airlines is its own.</summary>
/// <param name="Full">The whole callsign, without the wake word.</param>
/// <param name="Short">The shortened registration; null when the callsign may not be shortened.</param>
/// <param name="Wake">The wake word that follows it.</param>
public sealed record CallsignForms(Said Full, Said? Short, WakeWord Wake);
