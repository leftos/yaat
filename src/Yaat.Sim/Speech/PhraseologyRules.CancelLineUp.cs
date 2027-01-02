using static Yaat.Sim.Commands.CanonicalCommandType;

namespace Yaat.Sim.Speech;

public static partial class PhraseologyRules
{
    /// <summary>
    /// A line-up clearance cancelled, with the runway said or not: the CTOC that cancels a takeoff clearance takes it back too. Without these the
    /// mapper skips "cancel" and hears a new line-up clearance. SttOnly: the pilot's read-back is the handler's.
    /// </summary>
    private static PhraseologyRule[] CancelLineUpRules() =>
        [
            new(["cancel", "line", "up", "and", "wait", "clearance?"], "CTOC", CancelTakeoffClearance, SttOnly: true),
            new(["cancel", "line", "up", "and", "wait", "clearance?", "runway", "{rwy}"], "CTOC", CancelTakeoffClearance, SttOnly: true),
            new(["runway", "{rwy}", "cancel", "line", "up", "and", "wait", "clearance?"], "CTOC", CancelTakeoffClearance, SttOnly: true),
        ];
}
