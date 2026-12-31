namespace Yaat.Sim;

public sealed partial class SimulationWorld
{
    /// <summary>One pass of the ground conflict detector, every aircraft carrying the session's turn model into it.</summary>
    private void ApplyGroundSpeedLimits(double deltaSeconds)
    {
        foreach (AircraftState ac in _aircraft)
        {
            ac.TurnModel = TurnModel;
        }

        GroundConflictDetector.ApplySpeedLimits(_aircraft, GroundLayout, deltaSeconds);
    }
}
