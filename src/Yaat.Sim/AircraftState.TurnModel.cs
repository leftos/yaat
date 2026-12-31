namespace Yaat.Sim;

public partial class AircraftState
{
    /// <summary>
    /// The session's turn model, stamped by <see cref="SimulationWorld"/> before each pass of the ground conflict detector, so its
    /// prediction of the aircraft's path turns as the aircraft does. Not in the snapshot: the scenario carries it, and a restored
    /// session stamps it again on its first pass.
    /// </summary>
    internal TurnModel TurnModel { get; set; }
}
