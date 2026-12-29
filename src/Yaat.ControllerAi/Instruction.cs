namespace Yaat.ControllerAi;

/// <summary>What a controller tells an aircraft. Every kind is something a student controller could say.</summary>
public abstract record Instruction
{
    private Instruction() { }

    /// <summary>Change to another position's frequency.</summary>
    /// <param name="Position">The position to contact.</param>
    public sealed record Contact(string Position) : Instruction;

    /// <summary>Cross a runway.</summary>
    /// <param name="RunwayEnd">The end the runway is named by.</param>
    public sealed record Cross(string RunwayEnd) : Instruction;
}

/// <summary>Why an instruction was given, for the developer; it is never spoken.</summary>
/// <param name="Rule">The rule that decided it.</param>
/// <param name="Detail">What the rule saw.</param>
public sealed record Reason(string Rule, string Detail);

/// <summary>An instruction as it leaves the controller.</summary>
/// <param name="Number">Its number, unique within one run.</param>
/// <param name="PositionId">The position that gave it.</param>
/// <param name="AircraftId">The aircraft it is for.</param>
/// <param name="Instruction">What was said.</param>
/// <param name="Why">Why.</param>
public sealed record IssuedInstruction(long Number, string PositionId, string AircraftId, Instruction Instruction, Reason Why);
