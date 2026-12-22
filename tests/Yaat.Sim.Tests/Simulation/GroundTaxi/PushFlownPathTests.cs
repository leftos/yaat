using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The path a push actually flies has to stay inside the margin the planner cleared it against: the aircraft's outline
/// keeps <see cref="TugTaxiwayClearance.ClearanceMarginFt"/> from a taxiway's object-free half-width along the
/// <em>planned</em> trace, so a flown path that wanders further off that trace than the margin can brush a taxiway the
/// plan was chosen to miss.
///
/// <para>The planner and the runtime fly one grid (<see cref="TugKinematics.GridStepFt"/>): each grid step is steered from
/// the grid point it begins at, whatever the sub-ticks, so the flown and the planned path are compared at the same grid
/// points — the planned grid point a given distance along the tow against where the flown path was that same distance
/// along it (YAAT-4083).</para>
/// </summary>
public class PushFlownPathTests
{
    private readonly ITestOutputHelper _output;

    public PushFlownPathTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("D2", "E75L", "PUSH $5A", "D1")]
    [InlineData("D2", "E75L", "PUSH $5A", null)]
    [InlineData("F8", "B738", "PUSH $7A", null)]
    public void FlownPath_StaysWithinTheClearanceMarginOfThePlan(string gate, string type, string command, string? occupiedStand)
    {
        if (SfoGroundHarness.Build(_output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        if (occupiedStand is not null)
        {
            SfoGroundHarness.SpawnParked(ground, "SKW3398", "E75L", occupiedStand);
        }

        AircraftState ac = SfoGroundHarness.SpawnParked(ground, "SKW3396", type, gate);
        var start = new PushbackPose(ac.Position, ac.TrueHeading.Degrees);
        CommandResult result = ground.Engine.SendCommand(ac.Callsign, command);
        Assert.True(result.Success, result.Message);
        List<PushbackPhase> phases = [.. ac.Phases!.Phases.OfType<PushbackPhase>()];
        var footprint = AircraftFootprint.FromType(type);
        List<(double AlongFt, LatLon Position)> grid = PlannedGridPoints(start, [.. phases.Select(p => p.Move)], footprint);

        List<LatLon> flown = FlyPhases(ground.Engine, ac);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases?.CurrentPhase);
        (double worstOffFt, double worstAlongFt, int matched) = WorstOffAtGridPoints(flown, grid);
        _output.WriteLine(
            $"{command} from {gate} in a {type}: {matched} of {grid.Count} grid points matched; worst off {worstOffFt:F2} ft "
                + $"at {worstAlongFt:F0} ft along the tow"
        );

        Assert.True(matched >= grid.Count - 1, $"only {matched} of the {grid.Count} planned grid points lie along the flown tow");
        Assert.True(
            worstOffFt <= TugTaxiwayClearance.ClearanceMarginFt,
            $"the flown path ran {worstOffFt:F2} ft off the planned grid point {worstAlongFt:F0} ft along the tow, "
                + $"past the {TugTaxiwayClearance.ClearanceMarginFt:F0} ft margin"
        );
    }

    /// <summary>
    /// The planned tow's grid points, each with how far along the tow it lies, feet: every move flown on from where the
    /// one before ended a grid step at a time (<see cref="TugKinematics.Fly"/>), the first entry being the start.
    /// </summary>
    private static List<(double AlongFt, LatLon Position)> PlannedGridPoints(PushbackPose start, List<TugMove> moves, AircraftFootprint footprint)
    {
        var points = new List<(double AlongFt, LatLon Position)> { (0.0, start.Position) };
        PushbackPose pose = start;
        double towFt = 0.0;
        foreach (TugMove move in moves)
        {
            double radiusFt = TugKinematics.TurnRadiusFt(footprint, move.Tight);
            var progress = TugMoveProgress.Begin(pose, move);
            while (!TugKinematics.IsComplete(pose, move, progress) && (progress.DistanceFt <= MaxMoveFt))
            {
                (pose, progress, _) = TugKinematics.Fly(pose, move, progress, radiusFt, TugKinematics.GridStepFt);
                double moveFt = progress.Step is { IsFinished: false } step ? step.StartDistanceFt + step.DoneFt : progress.DistanceFt;
                points.Add((towFt + moveFt, pose.Position));
            }

            towFt += progress.DistanceFt;
        }

        return points;
    }

    /// <summary>A bound on any one move here, feet, so a move that never completes cannot loop forever.</summary>
    private const double MaxMoveFt = 5000.0;

    /// <summary>
    /// Runs the tow a physics sub-tick at a time, recording where the aircraft was after each one, the first entry being
    /// where the push started from.
    /// </summary>
    private static List<LatLon> FlyPhases(SimulationEngine engine, AircraftState ac)
    {
        var flown = new List<LatLon> { ac.Position };
        for (int second = 0; (second < 300) && (ac.Phases?.CurrentPhase is PushbackPhase); second++)
        {
            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(1.0 / SimulationEngine.PhysicsSubTickRate, sub);
                flown.Add(ac.Position);
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);
        }

        return flown;
    }

    /// <summary>
    /// The farthest a planned grid point lies from where the flown path was the same distance along the tow (the flown
    /// distance summed sub-tick by sub-tick, interpolated between the two sub-ticks either side), feet; how far along the
    /// tow that was; and how many grid points the flown tow reached.
    /// </summary>
    private static (double OffFt, double AlongFt, int Matched) WorstOffAtGridPoints(List<LatLon> flown, List<(double AlongFt, LatLon Position)> grid)
    {
        double worstOffFt = 0.0;
        double worstAlongFt = 0.0;
        int matched = 0;
        int k = 1;
        double beforeFt = 0.0;
        double stepFt = flown.Count > 1 ? FeetBetween(flown[0], flown[1]) : 0.0;
        foreach ((double alongFt, LatLon planned) in grid)
        {
            while ((k < flown.Count - 1) && (beforeFt + stepFt < alongFt))
            {
                beforeFt += stepFt;
                k++;
                stepFt = FeetBetween(flown[k - 1], flown[k]);
            }

            if (beforeFt + stepFt < alongFt - FlownEndSlackFt)
            {
                break;
            }

            double t = stepFt > 0.0 ? Math.Clamp((alongFt - beforeFt) / stepFt, 0.0, 1.0) : 0.0;
            var at = new LatLon(
                flown[k - 1].Lat + (t * (flown[k].Lat - flown[k - 1].Lat)),
                flown[k - 1].Lon + (t * (flown[k].Lon - flown[k - 1].Lon))
            );
            matched++;
            double offFt = FeetBetween(at, planned);
            if (offFt > worstOffFt)
            {
                (worstOffFt, worstAlongFt) = (offFt, alongFt);
            }
        }

        return (worstOffFt, worstAlongFt, matched);
    }

    /// <summary>How far past the flown tow's end a planned grid point may lie and still be matched to it, feet.</summary>
    private const double FlownEndSlackFt = 0.5;

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
}
