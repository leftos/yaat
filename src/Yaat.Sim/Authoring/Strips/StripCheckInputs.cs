using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// What the strip preconditions, the default spawn placement and the strip checks read about the session: the ARTCC
/// configuration, the student position's callsign and type, and the primary airport. The engine builds it from its
/// scenario state (<see cref="From(SimScenarioState)"/>) and the editor from the scenario document
/// (<see cref="From(Scenario, ArtccConfigRoot?)"/>), so both feed the same functions the same facts.
/// </summary>
/// <param name="Config">The ARTCC configuration; null when none is loaded, which places no strip and checks nothing.</param>
/// <param name="StudentCallsign">The student position's callsign; empty when there is none.</param>
/// <param name="StudentPositionType">The student position's type (TWR, GND, APP, CTR), or null when it has none.</param>
/// <param name="PrimaryAirportId">The scenario's primary airport.</param>
public sealed record StripCheckInputs(ArtccConfigRoot? Config, string StudentCallsign, string? StudentPositionType, string? PrimaryAirportId)
{
    /// <summary>The inputs of a running session, as the engine holds them.</summary>
    /// <param name="scenario">The engine's scenario state.</param>
    /// <returns>The inputs.</returns>
    public static StripCheckInputs From(SimScenarioState scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return new(scenario.ArtccConfig, scenario.StudentPosition?.Callsign ?? "", scenario.StudentPositionType, scenario.PrimaryAirportId);
    }

    /// <summary>
    /// The inputs of a scenario document: the student position id resolved in <paramref name="config"/> to its callsign,
    /// and the type classified from that callsign, as a session's start resolves them.
    /// </summary>
    /// <param name="scenario">The scenario document.</param>
    /// <param name="config">The scenario ARTCC's configuration; null leaves the callsign empty.</param>
    /// <returns>The inputs.</returns>
    public static StripCheckInputs From(Scenario scenario, ArtccConfigRoot? config)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        string callsign =
            ((config is not null) && (!string.IsNullOrWhiteSpace(scenario.StudentPositionId)))
                ? (config.ResolvePosition(scenario.StudentPositionId.Trim())?.Callsign ?? "")
                : "";
        return new(config, callsign, AtcPositionTypeClassifier.Classify(callsign), scenario.PrimaryAirportId);
    }
}
