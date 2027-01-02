using Yaat.Sim.Commands;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Pilot;

/// <summary>What the pilot says about a <c>KEEP</c>: the readback, the end of the pass, and no traffic in sight.</summary>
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

    /// <summary>The pilot's call that the traffic he kept off a wing is no factor any more; only the instructor reads which it was.</summary>
    public static PilotSpeechText BuildClearOfTraffic(AircraftState aircraft, string targetCallsign) =>
        new("clear of traffic.", $"{SpokenOwnCallsign(aircraft)}, clear of traffic.") { RpoTerminal = $"clear of {targetCallsign}." };

    /// <summary>
    /// The pilot's answer to an instruction about traffic he does not have in sight (7110.65 Pilot/Controller Glossary, NEGATIVE CONTACT).
    /// </summary>
    public static PilotSpeechText BuildNegativeContact(AircraftState aircraft) =>
        new("negative contact.", $"{SpokenOwnCallsign(aircraft)}, negative contact.");
}
