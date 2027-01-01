using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>The first-foul query passes over the tow poses out of reach and still finds the foul the whole sweep finds.</summary>
public partial class GroundConflictPairMatrixTests
{
    /// <summary>How many passes each staging is flown for the comparison.</summary>
    private const int ComparedPasses = 120;

    /// <summary>
    /// The matrix's tow and taxier stagings, flown pass by pass: against every pose of the tow's run, each floor rule's first foul is
    /// the same to the bit as the whole sweep's.
    /// </summary>
    [Fact]
    public void FirstFoul_OverTheMatrixStagings_IsTheWholeSweepsFoul()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (int fouls, int clears) = (0, 0);
        foreach (RunMover[] pair in ComparedPairs(layout))
        {
            for (int pass = 0; pass < ComparedPasses; pass++)
            {
                foreach (PathCrossFloor floor in FloorsFor(pair[1].Aircraft))
                {
                    bool? fouled = SameFirstFoul(pair[0].Aircraft, pair[1].Aircraft, floor);
                    fouls += (fouled == true) ? 1 : 0;
                    clears += (fouled == false) ? 1 : 0;
                }

                RunPass(layout, pair, null);
            }
        }

        _output.WriteLine($"{fouls} fouled, {clears} clear");
        Assert.True((fouls > 100) && (clears > 100), $"the stagings compare too little: {fouls} fouled, {clears} clear");
    }

    private static IEnumerable<RunMover[]> ComparedPairs(AirportGroundLayout layout)
    {
        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        foreach (double sideDeg in new[] { 90.0, 120.0, 180.0, 0.0 })
        {
            foreach (string type in new[] { CrossingType, "B738", "A332", "C172" })
            {
                foreach (AircraftState tow in new[] { MovedPusher(stand, push, LongPushLeftFt), TowAcross(stand.Position, push) })
                {
                    LatLon across = Project(Project(tow.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
                    AircraftState taxier = RoutedTaxierTo(across, push + sideDeg, RouteNodeToward(layout, across, push + 90.0), type);
                    yield return [new RunMover(tow, PushKts, push), new RunMover(taxier, MoverKts, push + sideDeg)];
                }
            }
        }
    }

    private static PathCrossFloor[] FloorsFor(AircraftState taxier) =>
        [
            PathCrossFloor.PairBuffer,
            PathCrossFloor.Contact,
            PathCrossFloor.Anchored(new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), rowClearanceFt: null),
        ];

    /// <summary>Compares the two queries' fouls; whether they fouled, or null when either aircraft has no path left.</summary>
    private static bool? SameFirstFoul(AircraftState tow, AircraftState taxier, PathCrossFloor floor)
    {
        if (
            (GroundConflictDetector.TowSweep(tow) is not { Path.Count: > 0 } run)
            || (taxier.Phases?.CurrentPhase is not TaxiingPhase phase)
            || (taxier.Ground.AssignedTaxiRoute is not { } route)
        )
        {
            return null;
        }

        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = GroundConflictDetector.TaxierAheadSweep(taxier, phase, route).Path;
        var towSize = GroundOutlineSize.Of(AircraftFootprint.FromType(tow.AircraftType), run.TowedNoseFirst);
        var taxierSize = GroundOutlineSize.Of(AircraftFootprint.FromType(taxier.AircraftType), towedNoseFirst: false);
        var mover = new PathCrossMover(path, taxierSize, floor, Frame: null);
        PushbackPose[] poses = [.. run.Path.Select(sample => sample.Pose)];
        GroundOutlineFoul? whole = GroundOutlineSweep.PathCrossPoses(mover, poses, towSize).Foul;
        Assert.Equal(whole, GroundOutlineSweep.FirstFoul(mover, poses, towSize));
        return whole is not null;
    }
}
