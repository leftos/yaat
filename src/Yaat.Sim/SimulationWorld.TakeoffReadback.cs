using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>Withdrawing the read-backs of takeoff clearances their pilots have refused since.</summary>
public sealed partial class SimulationWorld
{
    /// <summary>
    /// Drops the read-back of a takeoff clearance its pilot has refused since (<see cref="AircraftState.WithdrawnTakeoffReadback"/>), wherever it
    /// still waits to be said.
    /// </summary>
    private void WithdrawRefusedTakeoffReadbacks()
    {
        foreach (AircraftState ac in _aircraft.Where(ac => ac.WithdrawnTakeoffReadback is not null))
        {
            int clearance = ac.WithdrawnTakeoffReadback!.Value;
            ac.WithdrawnTakeoffReadback = null;
            ac.PendingPilotTransmissions.RemoveAll(transmission => transmission.TakeoffClearanceTransmission == clearance);
            foreach (FrequencyState frequency in _frequencies.Values)
            {
                frequency.WithdrawTakeoffReadbacks(ac.Callsign, clearance);
            }
        }
    }
}
