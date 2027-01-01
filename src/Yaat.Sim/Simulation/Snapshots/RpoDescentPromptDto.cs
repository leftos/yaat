namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>The snapshot form of <see cref="Pilot.RpoDescentPrompt"/>.</summary>
public sealed class RpoDescentPromptDto
{
    public int Said { get; init; }
    public double SaidAtAltitudeFt { get; init; }
    public bool SteppedDown { get; init; }
}
