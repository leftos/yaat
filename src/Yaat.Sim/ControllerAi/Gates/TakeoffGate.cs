using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Host;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Whether a departure may be cleared for takeoff now (7110.65 3-9-5, 3-9-6, 3-9-7, 3-9-8, 3-9-10, 3-10-4), with every reason it may not and
/// when each ends. It reads the world into the controller core's question (<see cref="TakeoffRows"/>) and asks the core
/// (<see cref="Yaat.ControllerAi.Runways.TakeoffGate"/>), which holds every rule: the departure itself, the runway's surface,
/// the crossings that claim it (<see cref="GateInputs.CrossingClaimants"/>), the departures ahead and their wake, traffic from the other end,
/// the next arrivals, and the arrivals, departures and landers on runways that cross its path, with their wake.
/// A command still in the transmit queue is not on the aircraft yet and cannot be seen here: the caller must pass it in on the aircraft it
/// gives the gate.
/// </summary>
internal static class TakeoffGate
{
    /// <summary>Every reason <paramref name="departure"/> may not be cleared for takeoff now; none when it may.</summary>
    /// <param name="departure">The departure, at the hold short, taxiing to it or in position.</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    /// <returns>The gate's answer.</returns>
    public static GateResult Evaluate(AircraftState departure, GateInputs inputs) =>
        Yaat.ControllerAi.Runways.TakeoffGate.Judge(TakeoffRows.QuestionOf(departure, inputs));
}
