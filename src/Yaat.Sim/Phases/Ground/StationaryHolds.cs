namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// The three stationary ground holds: Holding In Position, Holding After Exit and Holding After Pushback. They take
/// <c>HS</c> on the route they hold and read it back with none.
/// </summary>
internal static class StationaryHolds
{
    public static bool IsHolding(Phase? phase) => phase is HoldingInPositionPhase or HoldingAfterExitPhase or HoldingAfterPushbackPhase;
}
