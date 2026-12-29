using Yaat.ControllerAi.Coordination;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>One tick's traffic, as the core's crossing rules ask about it.</summary>
/// <param name="tick">The tick.</param>
internal sealed class TickCrossingChecks(AiTickContext tick) : ICrossingChecks
{
    /// <summary>The aircraft; null when it is not in the traffic.</summary>
    public AircraftState? Find(string callsign) =>
        tick.Snapshot.FirstOrDefault(aircraft => string.Equals(aircraft.Callsign, callsign, StringComparison.Ordinal));

    public bool IsThere(string aircraftId) => Find(aircraftId) is not null;

    public CrossingCheck? CheckOf(string aircraftId, int barNode) =>
        Find(aircraftId) is { } crosser ? CrossingRows.CheckOf(tick, crosser, barNode) : null;
}
