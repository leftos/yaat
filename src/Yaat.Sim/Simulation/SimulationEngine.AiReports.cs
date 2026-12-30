using Yaat.ControllerAi;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Simulation;

// What becomes of an AI controller's instruction that waits out the pilot's reaction delay.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Puts the instruction's <paramref name="number"/> on the reaction delay its dispatch has just made, so its fate is reported under
    /// that number when the delay ends (<see cref="SimScenarioState.AiCommandFates"/>). A command sink calls it right after a successful
    /// dispatch: the text only finds the newest deferral then, and nothing is matched by it later.
    /// </summary>
    /// <returns>False when the command waits for nothing: it has taken effect already.</returns>
    public bool NoteAiAccepted(string callsign, string canonical, long number)
    {
        DeferredDispatch? held = FindAircraft(callsign)
            ?.DeferredDispatches.FindLast(d =>
                d.IsReactionDelay
                && d.IsControllerAi
                && (d.AiInstructionNumber is null)
                && string.Equals(d.SourceText, canonical.Trim(), StringComparison.Ordinal)
            );
        if (held is null)
        {
            return false;
        }

        held.AiInstructionNumber = number;
        return true;
    }

    /// <summary>Notes what became of a numbered AI instruction whose delay has ended.</summary>
    /// <param name="d">The deferral that fired.</param>
    /// <param name="fired">The result of its dispatch; null when nothing was left of it to dispatch.</param>
    private void NoteAiFate(DeferredDispatch d, CommandResult? fired)
    {
        if ((d.AiInstructionNumber is not { } number) || (Scenario is not { } scenario))
        {
            return;
        }

        scenario.AiCommandFates.Add(
            fired switch
            {
                null => new InstructionReport(number, ReportKind.Dropped, null),
                { Success: true } => new InstructionReport(number, ReportKind.Carried, null),
                _ => new InstructionReport(number, ReportKind.Refused, fired.Message),
            }
        );
    }
}
