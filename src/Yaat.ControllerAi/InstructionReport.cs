namespace Yaat.ControllerAi;

/// <summary>What became of an instruction.</summary>
public enum ReportKind
{
    /// <summary>The pilot has it and has not acted yet; another report on the same number follows.</summary>
    Accepted,

    /// <summary>It took effect.</summary>
    Carried,

    /// <summary>It was refused, at once or when the pilot came to act on it.</summary>
    Refused,

    /// <summary>It was superseded or cancelled before it took effect.</summary>
    Dropped,
}

/// <summary>The host's answer to one instruction.</summary>
/// <param name="Number">The number of the instruction (<see cref="IssuedInstruction.Number"/>).</param>
/// <param name="Kind">What became of it.</param>
/// <param name="Why">Why, for the developer; null when there is nothing to say.</param>
public sealed record InstructionReport(long Number, ReportKind Kind, string? Why);
