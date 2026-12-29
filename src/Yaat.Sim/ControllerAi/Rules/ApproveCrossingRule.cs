using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local's answer to Ground's runway-crossing requests (7110.65 §3-1-3), at each of the position's airports in turn. The core holds the
/// rule (<see cref="ApproveCrossing"/>); this one reads the traffic for it (<see cref="CrossingRows"/>) and puts what it says on the
/// crosser's terminal (<see cref="CoordinationWords"/>). The lines are added once the core has finished the whole pass, in the order it
/// gave its answers. It is said on the interphone, so it takes no transmission slot.
/// </summary>
public sealed class ApproveCrossingRule : IDecisionRule
{
    public string Name => ApproveCrossing.RuleName;

    public void Evaluate(AiRuleScope scope)
    {
        List<string> fieldIds = [.. scope.Position.AirportIds.Where(id => !string.IsNullOrEmpty(id)).Select(NavigationDatabase.NormalizeAirport)];
        var checks = new TickCrossingChecks(scope.Tick);
        foreach (
            CoordinationSaid said in ApproveCrossing.Evaluate(scope.Position.PositionId, fieldIds, scope.Now, scope.Tick.Coordination.Ledger, checks)
        )
        {
            checks.Find(said.AircraftId)?.PendingWarnings.Add(CoordinationWords.For(scope.Position.Callsign, said));
        }
    }

    /// <summary>
    /// Whether the aircraft may cross at the bar now (<see cref="CrossingSafety.IsSafe"/>, over the rows of <see cref="CrossingRows"/>).
    /// False when the bar is no longer uncleared ahead of it.
    /// </summary>
    internal static bool IsSafe(AiTickContext tick, AircraftState crosser, int barNodeId) =>
        CrossingSafety.IsSafe(CrossingRows.CheckOf(tick, crosser, barNodeId), tick.Coordination.Ledger);
}
