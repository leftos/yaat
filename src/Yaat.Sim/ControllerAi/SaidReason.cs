using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// A standby's reason, or a piece of one, in its three forms, made together from the same data.
/// </summary>
/// <param name="Coded">The text after <c>STBY</c>, names coded ("traffic SWA on W").</param>
/// <param name="Written">The words as written ("traffic Southwest on W").</param>
/// <param name="Spoken">The words as said ("traffic southwest on whiskey").</param>
internal sealed record SaidReason(string Coded, string Written, string Spoken)
{
    /// <summary>The written and spoken words, without the command's text.</summary>
    public PilotSpeechText Words => new(Written, Spoken);

    /// <summary>A text that is the same in every form.</summary>
    public static SaidReason Plain(string text) => new(text, text, text);

    /// <summary>A taxiway's name, spelled when spoken.</summary>
    public static SaidReason Taxiway(string name) => new(name, name, PhraseologyVerbalizer.SpellTaxiway(name));

    /// <summary>A stand's name after <paramref name="noun"/>, which it does not repeat; empty for a name that takes none.</summary>
    public static SaidReason Stand(string name, string noun) => new(name, name, PhraseologyVerbalizer.SpellDestinationName(name, noun));

    public static SaidReason operator +(SaidReason a, SaidReason b) => new(a.Coded + b.Coded, a.Written + b.Written, a.Spoken + b.Spoken);
}
