using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Simulation;

public sealed partial class SimulationEngine
{
    /// <summary>
    /// A human's takeoff clearance given with a runway still to cross on the way to the departure runway (7110.65 §3-9-10.d),
    /// judged on the route as the dispatch left it: an RPO is warned, and a solo student gets a finding in the session report, an
    /// instructor's clearance there being nobody's mistake. A conditional takeoff clearance is not judged, its condition being free
    /// to lie past the runway.
    /// </summary>
    private void JudgeTakeoffBeforeCrossing(AircraftState aircraft, CompoundCommand compound, bool soloTrainingMode, bool? issuedByStudent)
    {
        if (RunwaysUncrossedAtTakeoffClearance(aircraft, compound) is not { Count: > 0 } runways)
        {
            return;
        }

        List<string> names = [.. runways.Select(r => r.Name)];
        if (!soloTrainingMode)
        {
            aircraft.PendingWarnings.Add(TakeoffBeforeCrossingWarning(names));
        }
        else if (issuedByStudent != false)
        {
            SoloTrainingEvaluator.RecordTakeoffClearanceBeforeCrossing(aircraft.Callsign, names, Scenario?.ElapsedSeconds ?? 0);
        }
    }

    /// <summary>The amber line naming the runways still to cross.</summary>
    public static string TakeoffBeforeCrossingWarning(IReadOnlyList<string> runways)
    {
        string noun = runways.Count == 1 ? "runway" : "runways";
        return $"{noun} {string.Join(", ", runways)} still to cross — takeoff clearance is issued only after every runway on the taxi route "
            + "is crossed (7110.65 3-9-10.d)";
    }

    /// <summary>
    /// The runways the compound's unconditioned takeoff clearance leaves to cross, without those the same transmission crosses
    /// (§3-9-10.e): a CROSS names them, and a bare one takes the first. Null when the compound gives no such clearance.
    /// </summary>
    private List<RunwayToCross>? RunwaysUncrossedAtTakeoffClearance(AircraftState aircraft, CompoundCommand compound)
    {
        ClearedForTakeoffCommand? takeoff = compound
            .Blocks.Where(b => b.Condition is null)
            .SelectMany(b => b.Commands)
            .OfType<ClearedForTakeoffCommand>()
            .FirstOrDefault();
        string? departure = takeoff is null
            ? null
            : takeoff.Runway ?? (aircraft.Phases?.DepartureRunway ?? aircraft.Phases?.AssignedRunway)?.Designator;
        if (departure is null)
        {
            return null;
        }

        List<RunwayToCross> runways =
        [
            .. SituationFlagCalculator.RunwaysStillToCross(
                aircraft,
                aircraft.Ground.Layout,
                RunwayIdentifier.Parse(departure),
                Scenario?.ActiveRunways ?? ActiveRunways.Empty
            ),
        ];
        foreach (CrossRunwayCommand cross in compound.Blocks.SelectMany(b => b.Commands).OfType<CrossRunwayCommand>())
        {
            DropCrossed(runways, cross);
        }

        return runways;
    }

    private static void DropCrossed(List<RunwayToCross> runways, CrossRunwayCommand cross)
    {
        if (cross.RunwayIds.Count == 0)
        {
            runways.RemoveRange(0, Math.Min(1, runways.Count));
            return;
        }

        runways.RemoveAll(r => cross.RunwayIds.Any(id => r.Runway.Overlaps(RunwayIdentifier.Parse(id))));
    }
}
