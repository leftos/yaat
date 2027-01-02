using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>Withdrawing the read-backs of line-up and takeoff clearances that no longer stand.</summary>
public sealed partial class SimulationWorld
{
    /// <summary>
    /// Drops the read-backs of the clearances refused or taken back since (<see cref="AircraftState.WithdrawnTakeoffReadbacks"/>), wherever they
    /// still wait to be said.
    /// </summary>
    internal void WithdrawTakeoffReadbacks()
    {
        lock (_lock)
        {
            foreach (AircraftState ac in _aircraft.Where(ac => ac.WithdrawnTakeoffReadbacks.Count > 0))
            {
                ac.PendingPilotTransmissions.RemoveAll(line =>
                    (line.TakeoffClearanceTransmission is { } clearance) && ac.WithdrawnTakeoffReadbacks.Contains(clearance)
                );
                foreach (FrequencyState frequency in _frequencies.Values)
                {
                    foreach (int clearance in ac.WithdrawnTakeoffReadbacks)
                    {
                        frequency.WithdrawTakeoffReadbacks(ac.Callsign, clearance);
                    }
                }

                ac.WithdrawnTakeoffReadbacks.Clear();
            }
        }
    }
}
