using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Phases;
using CoreClaims = Yaat.ControllerAi.Coordination.RunwayClaims;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Which runway crossings claim a runway before anyone is on it. The crossing rules read it: no crossing is given that would free
/// the crosser's own takeoff clearance onto a claimed runway. A crossing claims it by an approval between the AI positions, or by
/// the aircraft's own state, so a human's <c>CROSS</c> counts too, from the moment it is issued and to a <c>FOLLOWG</c> follower
/// included. It reads the traffic into the core's rows (<see cref="CrossingRows"/>) and asks the core
/// (<see cref="Yaat.ControllerAi.Coordination.RunwayClaims"/>), which holds the rules. An aircraft on the pavement for any other reason
/// is <see cref="RunwayCrossingGate"/>'s to see.
/// </summary>
public static class RunwayClaims
{
    /// <summary>
    /// The aircraft whose crossing claims <paramref name="pavement"/> at <paramref name="airport"/>, in ordinal order: approved to
    /// cross it, crossing it, or cleared across a bar it holds at or has within
    /// <see cref="RunwayCrossingRule.PreClearDistanceFt"/> along the route it drives, the pilot's reaction delay included.
    /// </summary>
    public static IReadOnlyList<string> Of(AiTickContext tick, string airport, RunwayInfo pavement) =>
        CoreClaims.Of(
            CrossingRows.ClaimRunwayOf(airport, pavement),
            CrossingRows.ClaimRowsOf(tick.Snapshot, airport, pavement),
            tick.Coordination.Ledger
        );
}
