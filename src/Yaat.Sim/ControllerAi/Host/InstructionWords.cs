using Yaat.ControllerAi;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Words the core's instructions as the canonical text a student controller would type.</summary>
internal static class InstructionWords
{
    /// <summary>The instruction's canonical text.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>The text to dispatch.</returns>
    public static string For(Instruction instruction) =>
        instruction switch
        {
            Instruction.Contact contact => $"CT {contact.Position}",
            Instruction.Cross cross => $"CROSS {cross.RunwayEnd}",
            _ => throw new ArgumentOutOfRangeException(nameof(instruction), instruction, "No words for this kind of instruction"),
        };
}
