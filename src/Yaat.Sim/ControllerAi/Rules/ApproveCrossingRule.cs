using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local's answer to Ground's runway-crossing requests (7110.65 §3-1-3), at each of the position's airports in turn. The core holds the
/// rule (<see cref="ApproveCrossing"/>); this one reads the traffic for it (<see cref="CrossingRows"/>) and words what it says on the
/// crosser's terminal. The lines are added once the core has finished the whole pass, in the order it gave its answers. It is said on
/// the interphone, so it takes no transmission slot.
/// </summary>
public sealed class ApproveCrossingRule : IDecisionRule
{
    public string Name => ApproveCrossing.RuleName;

    public void Evaluate(AiRuleScope scope)
    {
        List<string> fieldIds = [.. scope.Position.AirportIds.Where(id => !string.IsNullOrEmpty(id)).Select(NavigationDatabase.NormalizeAirport)];
        var checks = new TickChecks(scope.Tick);
        foreach (
            CoordinationSaid said in ApproveCrossing.Evaluate(scope.Position.PositionId, fieldIds, scope.Now, scope.Tick.Coordination.Ledger, checks)
        )
        {
            checks.Find(said.AircraftId)?.PendingWarnings.Add(LineOf(scope.Position.Callsign, said));
        }
    }

    /// <summary>
    /// Whether the aircraft may cross at the bar now (<see cref="CrossingSafety.IsSafe"/>, over the rows of <see cref="CrossingRows"/>).
    /// False when the bar is no longer uncleared ahead of it.
    /// </summary>
    internal static bool IsSafe(AiTickContext tick, AircraftState crosser, int barNodeId) =>
        CrossingSafety.IsSafe(CrossingRows.CheckOf(tick, crosser, barNodeId), tick.Coordination.Ledger);

    private static string LineOf(string positionCallsign, CoordinationSaid said) =>
        $"[AI-COORD] {positionCallsign} {DoesWhat(said.Step)} runway {said.RunwayEnd} at {said.At} for {said.AircraftId}";

    private static string DoesWhat(CoordinationStep step) =>
        step switch
        {
            CoordinationStep.Approved => "approves crossing",
            CoordinationStep.Withdrawn => "withdraws the crossing of",
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Not a defined CoordinationStep value"),
        };

    /// <summary>The tick's traffic, as the core asks about it.</summary>
    private sealed class TickChecks(AiTickContext tick) : ICrossingChecks
    {
        public AircraftState? Find(string callsign) =>
            tick.Snapshot.FirstOrDefault(aircraft => string.Equals(aircraft.Callsign, callsign, StringComparison.Ordinal));

        public bool IsThere(string aircraftId) => Find(aircraftId) is not null;

        public CrossingCheck? CheckOf(string aircraftId, int barNode) =>
            Find(aircraftId) is { } crosser ? CrossingRows.CheckOf(tick, crosser, barNode) : null;
    }
}
