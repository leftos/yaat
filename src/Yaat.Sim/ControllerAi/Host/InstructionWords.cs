using Yaat.ControllerAi;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Words the core's instructions as the canonical text a student controller would type.</summary>
internal static class InstructionWords
{
    /// <summary>The instruction's canonical text.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>The text to dispatch.</returns>
    /// <exception cref="ArgumentException">A standby: its text carries the reason the crew hears (<see cref="ForStandby"/>).</exception>
    public static string For(Instruction instruction) =>
        instruction switch
        {
            Instruction.Contact contact => $"CT {contact.Position}",
            Instruction.Cross cross => $"CROSS {cross.RunwayEnd}",
            Instruction.Taxi taxi => TaxiInstruction.CanonicalOf(taxi.Taxiways, new TaxiDestination(taxi.Goal.RunwayEnd, taxi.Goal.Stand)),
            Instruction.Standby => throw new ArgumentException(
                $"A standby is worded with the reason the crew hears: use {nameof(ForStandby)}",
                nameof(instruction)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(instruction), instruction, "No words for this kind of instruction"),
        };

    /// <summary>A standby's canonical text, with the words of the reason it carries.</summary>
    /// <param name="standby">The instruction.</param>
    /// <param name="said">The reason the crew hears, which the host words.</param>
    /// <returns>The text to dispatch and the reason's words.</returns>
    public static (string Canonical, PilotSpeechText Words) ForStandby(Instruction.Standby standby, SaidReason said)
    {
        ArgumentNullException.ThrowIfNull(standby);
        return ForReason(said);
    }

    /// <summary>The canonical text of a standby that carries a reason, with the reason's words.</summary>
    /// <param name="said">The reason the crew hears.</param>
    /// <returns>The text to dispatch and the reason's words.</returns>
    public static (string Canonical, PilotSpeechText Words) ForReason(SaidReason said) => ($"STBY {said.Coded}", said.Words);
}
