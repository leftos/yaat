using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>The level hold over the runway in a landing's snapshot.</summary>
public sealed partial class LandingPhaseDto
{
    /// <summary>
    /// True while the level hold for an unfinished turn is under way (<see cref="Phases.Tower.LandingPhase"/>). Not written while
    /// there is none, so a snapshot outside a hold serializes as before; an older snapshot reads null, no hold under way.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FloatingForRollout { get; init; }
}
