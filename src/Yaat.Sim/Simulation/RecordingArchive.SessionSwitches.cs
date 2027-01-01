using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Simulation;

// The switches of the recorded session that a replay must run on, read from its first snapshot.
public sealed partial class RecordingArchive
{
    /// <summary>
    /// The turn model the recorded session flew, from the first snapshot's scenario block, as
    /// <see cref="ReadInitialFinalApproachSpeedVariety"/> reads its flag. <see cref="TurnModel.Instant"/> when the recording
    /// has no snapshots (legacy v1) or its first snapshot predates the field.
    /// </summary>
    public TurnModel ReadInitialTurnModel()
    {
        if (Manifest.Snapshots.Count == 0)
        {
            return TurnModel.Instant;
        }

        return FirstSnapshot.State.Scenario.TurnModel;
    }

    /// <summary>
    /// Whether the recorded session had radio collisions on, from the first snapshot's scenario block, as
    /// <see cref="ReadInitialTurnModel"/> reads its model. False when the recording has no snapshots or its first snapshot
    /// predates the field, so such a recording replays with no collision.
    /// </summary>
    public bool ReadInitialRadioCollisions()
    {
        if (Manifest.Snapshots.Count == 0)
        {
            return false;
        }

        return FirstSnapshot.State.Scenario.RadioCollisions;
    }

    /// <summary>
    /// How the recorded session gave out beacon codes, from the first snapshot's scenario block, as
    /// <see cref="ReadInitialTurnModel"/> reads its model. <see cref="BeaconAllocation.Sequential"/> when the recording has no
    /// snapshots or its first snapshot predates the field, so such a recording keeps its codes.
    /// </summary>
    public BeaconAllocation ReadInitialBeaconAllocation()
    {
        if (Manifest.Snapshots.Count == 0)
        {
            return BeaconAllocation.Sequential;
        }

        return FirstSnapshot.State.Scenario.BeaconAllocation;
    }
}
