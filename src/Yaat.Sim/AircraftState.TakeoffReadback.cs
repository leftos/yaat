using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>The read-backs of line-up and takeoff clearances that no longer stand, waiting to be withdrawn.</summary>
public partial class AircraftState
{
    /// <summary>
    /// The transmissions of the line-up and takeoff clearances the pilot has refused or the controller has taken back: the next read-back or the next
    /// drain of the frequencies drops the read-backs of those clearances (<see cref="PilotTransmission.TakeoffClearanceTransmission"/>) where they
    /// have not been said yet, and clears this. Set and drained within one second, so it is not snapshot-serialized.
    /// </summary>
    public HashSet<int> WithdrawnTakeoffReadbacks { get; } = [];
}
