using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi;

/// <summary>A standby's reason in its three forms, made together from the same data.</summary>
/// <param name="Coded">The text after <c>STBY</c>, names coded ("traffic SWA on W").</param>
/// <param name="Written">The words as written ("traffic Southwest on W").</param>
/// <param name="Spoken">The words as said ("traffic southwest on whiskey").</param>
internal sealed record SaidReason(string Coded, string Written, string Spoken)
{
    /// <summary>The written and spoken words, without the command's text.</summary>
    public PilotSpeechText Words => new(Written, Spoken);

    /// <summary>The reason as the command carries it, with the words of <paramref name="reason"/>.</summary>
    public static SaidReason Of(string coded, StandbyReason reason)
    {
        Said said = ControllerWords.Reason(reason);
        return new SaidReason(coded, said.Written, said.Spoken);
    }
}
