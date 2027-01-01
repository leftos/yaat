namespace Yaat.Sim.Training;

public sealed partial class SoloTrainingEvaluator
{
    /// <summary>
    /// The finding for a takeoff clearance given with a runway still to cross (7110.65 §3-9-10.d): one per callsign and first
    /// runway to cross, however often the clearance is given again.
    /// </summary>
    /// <param name="callsign">The cleared aircraft.</param>
    /// <param name="runways">The runways still to cross, in the order they are met; at least one.</param>
    /// <param name="scenarioElapsedSeconds">When the clearance was given.</param>
    public void RecordTakeoffClearanceBeforeCrossing(string callsign, IReadOnlyList<string> runways, double scenarioElapsedSeconds)
    {
        string id = $"CTO_BEFORE_CROSSING_{NormalizeCallsign(callsign)}_{runways[0]}";

        // A second sample would stretch the finding's exposure and take more points for the same mistake.
        if (_events.ContainsKey(id))
        {
            return;
        }

        string noun = runways.Count == 1 ? "runway" : "runways";
        Upsert(
            new TrainingEventSample(
                id,
                SoloTrainingEventCategory.RunwayWake,
                SoloTrainingEventSeverity.Warning,
                "Takeoff clearance with a runway still to cross",
                $"{callsign} was cleared for takeoff before it had crossed {noun} {string.Join(", ", runways)}. Wait until the aircraft is "
                    + "across, then issue the takeoff clearance; a crossing clearance alone is not enough.",
                "7110.65 3-9-10.d",
                scenarioElapsedSeconds,
                [callsign],
                runways[0],
                null,
                null,
                null,
                null,
                null,
                null
            ),
            scenarioElapsedSeconds
        );
    }
}
