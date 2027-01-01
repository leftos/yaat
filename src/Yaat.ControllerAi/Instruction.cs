using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi;

/// <summary>What a controller tells an aircraft. Every kind is something a student controller could say.</summary>
public abstract record Instruction
{
    private Instruction() { }

    /// <summary>Change to another position's frequency.</summary>
    /// <param name="Position">The position to contact.</param>
    public sealed record Contact(string Position) : Instruction;

    /// <summary>Taxi to a runway end or a stand.</summary>
    /// <param name="Taxiways">The taxiways to say, in order; empty when the goal alone is said.</param>
    /// <param name="Goal">Where to taxi.</param>
    /// <param name="Ticket">
    /// The host's number for the route chosen, good for the tick in which the host applies the instruction and never saved.
    /// </param>
    /// <param name="HoldShortOf">The taxiway to hold short of on the way; null for none.</param>
    public sealed record Taxi(IReadOnlyList<string> Taxiways, TaxiGoal Goal, int Ticket, string? HoldShortOf) : Instruction;

    /// <summary>Stand by: the request waits.</summary>
    /// <param name="Cause">Why, as far as the crew is told.</param>
    /// <param name="Traffic">The ids of the aircraft waited for, the nearest along the route first; empty when it waits for none.</param>
    public sealed record Standby(StandbyCause Cause, IReadOnlyList<string> Traffic) : Instruction
    {
        /// <summary>The stand the traffic pushes off; null unless the cause is <see cref="StandbyCause.PushingAhead"/>.</summary>
        public string? Stand { get; init; }
    }

    /// <summary>Cross a runway.</summary>
    /// <param name="RunwayEnd">The end the runway is named by.</param>
    public sealed record Cross(string RunwayEnd) : Instruction;

    /// <summary>Resume taxi past the hold short the aircraft is at or comes to next.</summary>
    public sealed record Resume : Instruction;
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
