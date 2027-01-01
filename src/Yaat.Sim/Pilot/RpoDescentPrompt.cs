using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Pilot;

/// <summary>The last line an aircraft said to an RPO room about needing to start down, in the order they come.</summary>
public enum RpoDescentPromptLine
{
    /// <summary>Nothing said in the present descent.</summary>
    None,

    /// <summary>Said that it is approaching its top of descent.</summary>
    Ahead,

    /// <summary>Said that it is past its top of descent.</summary>
    Past,
}

/// <summary>
/// What an aircraft remembers of those lines (<see cref="PilotProactive.TickRpoDescentPrompt"/>). An aircraft that has said
/// nothing has none.
/// </summary>
/// <param name="Said">The last line of the present descent.</param>
/// <param name="SaidAtAltitudeFt">The altitude the last line was said at.</param>
/// <param name="SteppedDown">Whether the aircraft has levelled lower after a line.</param>
public sealed record RpoDescentPrompt(RpoDescentPromptLine Said, double SaidAtAltitudeFt, bool SteppedDown)
{
    /// <summary>The memory as a snapshot carries it.</summary>
    public RpoDescentPromptDto ToSnapshot() =>
        new()
        {
            Said = (int)Said,
            SaidAtAltitudeFt = SaidAtAltitudeFt,
            SteppedDown = SteppedDown,
        };

    /// <summary>The snapshot's memory, or an <see cref="InvalidDataException"/> naming a line it does not define.</summary>
    public static RpoDescentPrompt FromSnapshot(RpoDescentPromptDto dto) =>
        Enum.IsDefined(typeof(RpoDescentPromptLine), dto.Said)
            ? new RpoDescentPrompt((RpoDescentPromptLine)dto.Said, dto.SaidAtAltitudeFt, dto.SteppedDown)
            : throw new InvalidDataException($"Snapshot RpoDescentPrompt line {dto.Said} is not a defined value");
}
