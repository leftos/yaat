using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>The read-back of a takeoff clearance its pilot has refused since, waiting to be withdrawn.</summary>
public partial class AircraftState
{
    /// <summary>
    /// The transmission of a takeoff clearance the pilot has answered with a refusal: the next drain of the frequencies drops the readback of
    /// that clearance (<see cref="PilotTransmission.TakeoffClearanceTransmission"/>) where it has not been said yet, and clears this. Set and
    /// drained within one second, so it is not snapshot-serialized.
    /// </summary>
    public int? WithdrawnTakeoffReadback { get; set; }
}
