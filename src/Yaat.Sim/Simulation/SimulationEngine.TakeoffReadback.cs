using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>The solo pilot's read-back, numbered when it answers a takeoff clearance.</summary>
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Queues the pilot's read-back of <paramref name="compound"/>; one of a takeoff clearance carries the transmission it was given in.
    /// </summary>
    private static void QueueSoloReadback(AircraftState aircraft, PilotSpeechText readback, PilotSpeechText canonical, CompoundCommand compound)
    {
        PilotResponder.QueueSoloPilotTransmission(aircraft, readback, canonical, PilotTransmissionKind.Readback, initialContact: false);
        if (compound.Blocks.SelectMany(block => block.Commands).Any(command => command is ClearedForTakeoffCommand))
        {
            List<PilotTransmission> pending = aircraft.PendingPilotTransmissions;
            pending[^1] = pending[^1] with { TakeoffClearanceTransmission = aircraft.Queue.LastTransmissionId };
        }
    }
}
