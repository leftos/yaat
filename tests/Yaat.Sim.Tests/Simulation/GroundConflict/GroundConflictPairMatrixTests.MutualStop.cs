using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// The pair cases a mover's own way decides: a pull a mutual stop releases, and a taxier whose own navigator flies it past a tow
/// that holds for it.
/// </summary>
public partial class GroundConflictPairMatrixTests
{
    /// <summary>How far off the pull track, seen from the puller, the taxier it meets stands, degrees.</summary>
    private const double PullMeetOffTrackDeg = 35.0;

    /// <summary>The clearance the pull and the taxier are staged at, feet: inside the pair's buffer, outside contact.</summary>
    private const double PullMeetGapFt = 12.0;

    /// <summary>
    /// A B738 on a pull under way and an E75L rolling at it from ahead and to the side, already inside each other's buffer: the
    /// mutual stop holds the taxier and releases the pull, whose way leads through the taxier. Run on, the taxier stopped, the
    /// pull never touches it.
    /// </summary>
    [Fact]
    public void PullTaxier_ReleasedPullWhoseWayLeadsThroughTheStoppedTaxier_NeverTouchesIt()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState puller = MovedPuller(stand, push, PullOffFt, LongPushLeftFt, "B738");
        double bearing = push + PullMeetOffTrackDeg;
        double towardPuller = bearing + 180.0;
        AircraftState taxier = RoutedTaxier(layout, Project(puller.Position, bearing, 200.0), towardPuller, towardPuller, "E75L");
        for (int step = 0; (step < 130) && (GroundOutline.ClearanceBetween(puller, true, taxier) > PullMeetGapFt); step++)
        {
            taxier.Position = Project(taxier.Position, towardPuller, 1.0);
        }

        RunMover[] movers = [new RunMover(puller, PushKts, push), new RunMover(taxier, MoverKts, towardPuller)];
        double leastFt = GroundOutline.ClearanceBetween(puller, true, taxier);
        _output.WriteLine($"staged {leastFt:F1} ft apart");
        string[] first = RunPass(layout, movers, null);
        _output.WriteLine(string.Join("\n", first));
        Assert.Contains(first, l => l.Contains("mutual stop: ARR holds, TUG proceeds", StringComparison.Ordinal));
        for (int pass = 1; pass < ManyPasses; pass++)
        {
            RunPass(layout, movers, null);
            leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(puller, true, taxier));
        }

        _output.WriteLine($"least clearance {leastFt:F2} ft; {GroundTrace.OutcomeOf(puller)}; {GroundTrace.OutcomeOf(taxier)}");
        Assert.True(leastFt > 0.0, $"the pull touched the stopped taxier: {leastFt:F2} ft");
    }

    /// <summary>
    /// One pass of the vacating case: the detector over the tow and the taxier, the tow then going at its limit
    /// (<see cref="Advance"/>), the taxier flown by its own phase, navigator and physics at <see cref="VacatingKts"/> at most.
    /// Returns the pass's log.
    /// </summary>
    private static string[] RunFlownPass(CarveOutRun run)
    {
        var log = new List<string>();
        GroundConflictDetector.ApplySpeedLimits([.. run.Movers.Select(m => m.Aircraft)], run.Layout, PassSeconds, log.Add);
        Advance(run.Movers[0]);
        AircraftState taxier = run.Vacating;
        taxier.Ground.CommandedTaxiSpeedKts = VacatingKts;
        var ctx = new PhaseContext
        {
            Aircraft = taxier,
            Targets = taxier.Targets,
            Category = AircraftCategorization.Categorize(taxier.AircraftType),
            DeltaSeconds = PassSeconds,
            GroundLayout = run.Layout,
            ActiveRunways = ActiveRunways.Empty,
            Logger = CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, run.Layout).Logger,
        };
        PhaseRunner.Tick(taxier, ctx);
        FlightPhysics.Update(taxier, PassSeconds);
        return [.. log];
    }
}
