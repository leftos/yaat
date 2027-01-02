using Yaat.Sim.Commands;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Pilot;

/// <summary>The readback of <c>KEEP</c>.</summary>
public static partial class PilotResponder
{
    /// <summary>
    /// "Keep the traffic off our left wing". Like every follow call the pilot names the traffic by position, never by callsign
    /// (docs/pilot-phraseology.md), so the target survives only in the RPO form, which is the instruction itself.
    /// </summary>
    private static PilotSpeechText BuildKeepOffWingClause(KeepTrafficOffWingCommand keep)
    {
        string side = TrafficSidePassPhase.SideWord(keep.Side);
        string spoken = $"keep the traffic off our {side} wing";
        return new PilotSpeechText(spoken, spoken) { RpoTerminal = $"keep {keep.TargetCallsign ?? "the traffic"} off the {side} wing" };
    }
}
