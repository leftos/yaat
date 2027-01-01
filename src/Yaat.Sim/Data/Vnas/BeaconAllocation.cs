namespace Yaat.Sim.Data.Vnas;

/// <summary>
/// How a session gives out discrete beacon codes. <see cref="Sequential"/> gives them in order (the way of every session recorded
/// before the banks were drawn from at random, and the value wherever none is recorded); <see cref="Banked"/> picks at random
/// from the banks of the student's facility (<see cref="BeaconBankSource"/>). Carried by the scenario
/// (<see cref="Simulation.SimScenarioState.BeaconAllocation"/>).
/// </summary>
public enum BeaconAllocation
{
    Sequential = 0,
    Banked = 1,
}
