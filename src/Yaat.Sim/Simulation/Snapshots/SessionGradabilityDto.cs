namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>What a solo session's grade depends on besides its findings (<see cref="Training.SessionGradability"/>).</summary>
public sealed class SessionGradabilityDto
{
    public required bool StudentHadTraffic { get; init; }
    public required bool StudentIssuedCommand { get; init; }
}
