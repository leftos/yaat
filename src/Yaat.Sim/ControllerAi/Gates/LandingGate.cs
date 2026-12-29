using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Host;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Whether an arrival may be cleared to land to a full stop now (7110.65 3-10-3, 3-10-5, 3-10-6, 3-9-6.j), with every reason it may not and
/// when each ends. It reads the world into the controller core's question (<see cref="LandingRows"/>) and asks the core
/// (<see cref="Yaat.ControllerAi.Runways.LandingGate"/>), which holds every rule.
/// An open answer is not enough to clear anyone: other arrivals ahead in the air, traffic on runways that cross and full core safety logic
/// are not in the question.
/// A command still in the transmit queue is not on the aircraft yet and cannot be seen here.
/// </summary>
internal static class LandingGate
{
    /// <summary>
    /// Every reason seen here that <paramref name="follower"/> may not be cleared to land now; none when nothing seen here closes it, which
    /// leaves out arrivals ahead in the air, crossing runways and full core safety logic.
    /// </summary>
    /// <param name="follower">The arrival.</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    /// <returns>The gate's answer.</returns>
    public static GateResult Evaluate(AircraftState follower, GateInputs inputs) =>
        Yaat.ControllerAi.Runways.LandingGate.Judge(LandingRows.QuestionOf(follower, inputs));
}
