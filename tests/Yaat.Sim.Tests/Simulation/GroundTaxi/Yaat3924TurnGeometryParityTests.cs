using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3924: the planner simulates a tug move at a 1 ft step while the runtime advances one physics sub-tick of travel per
/// step, so a 90° turn flown by the engine ended 1.3-1.8 ft along and about 0.24 ft sideways from where the planner put it.
/// The turn geometry must not depend on the step it is flown at: the engine's end pose and the planner's agree within
/// 0.05 ft and 0.1°, and so do simulations of the same moves at any step — for a push turn, a pull turn, and a turn the tug
/// runs straight on out of.
/// </summary>
public class Yaat3924TurnGeometryParityTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";

    /// <summary>Well past a 90° turn and a short straight.</summary>
    private const int TurnBudgetSeconds = 300;

    private const double PositionToleranceFt = 0.05;
    private const double HeadingToleranceDeg = 0.1;

    /// <summary>The straight the tug runs on into after the turn, feet: not a whole number of planner steps.</summary>
    private const double StraightAfterTurnFt = 40.3;

    /// <summary>An uneven sequence of steps like the runtime's sub-ticks through acceleration, a turn and the final approach, feet.</summary>
    private static readonly double[] UnevenStepsFt = [0.07, 0.42, 1.48, 0.93, 1.71, 0.3, 1.2, 0.61];

    /// <summary>The plans the engine and the step-independence checks fly, by name.</summary>
    public static TheoryData<string> Plans => ["push turn", "pull turn", "push turn then straight"];

    /// <summary>
    /// A pinned plan off SFO D2 (B737) — a 90° push turn, a 90° pull turn, or a push turn the tug runs straight on out of —
    /// flown by the engine, ends where <see cref="TugKinematics.Simulate"/> at the planner's step puts it.
    /// </summary>
    /// <param name="plan">The plan's name (<see cref="Plans"/>).</param>
    [Theory]
    [MemberData(nameof(Plans))]
    public void PinnedPlan_EngineEndsWhereThePlannerSimulatesIt(string plan)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", "D2");
        pusher.Ground.ParkingSpot = "D2";
        var footprint = AircraftFootprint.FromType(pusher.AircraftType);
        var start = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        TugMove[] moves = MovesFor(plan, start);
        TugSimulation planned = TugKinematics.Simulate(start, moves, footprint, TugMovePlanner.StepFt);
        PushbackPose fine = TugKinematics.Simulate(start, moves, footprint, 0.01).End;
        pusher.Phases = new PhaseList();
        for (int i = 0; i < moves.Length; i++)
        {
            bool last = i == (moves.Length - 1);
            pusher.Phases.Add(
                new PushbackPhase
                {
                    Move = moves[i],
                    PlannedEnd = planned.Moves[i].End.Position,
                    StartsAtStand = i == 0,
                    ContinuesIntoNextMove = !last,
                    ContinuesStandPushOff = false,
                    IsLastMove = last,
                }
            );
        }

        pusher.Phases.Add(new HoldingAfterPushbackPhase());
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty, ground.Layout));

        int second = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            TurnBudgetSeconds,
            null
        );
        Assert.True(second > 0, $"still {pusher.Phases?.CurrentPhase?.Name} after {TurnBudgetSeconds} s");
        var flown = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        PushbackLegKind kind = moves[^1].Kind;
        double travelDeg = flown.TravelTrueDeg(kind);
        output.WriteLine(Describe("engine vs planner", flown, planned.End, travelDeg));
        output.WriteLine(Describe("engine vs 0.01 ft", flown, fine, travelDeg));
        output.WriteLine(Describe("planner vs 0.01 ft", planned.End, fine, travelDeg));

        Assert.True(FeetBetween(flown, planned.End) <= PositionToleranceFt, Describe("engine vs planner", flown, planned.End, travelDeg));
        Assert.True(AbsDiffDeg(flown, planned.End) <= HeadingToleranceDeg, Describe("engine vs planner", flown, planned.End, travelDeg));
    }

    /// <summary>
    /// The same plan simulated at 1 ft, 0.5 ft and 0.25 ft steps, and stepped by hand through an uneven sequence of
    /// sub-tick-sized steps, ends within 0.05 ft and 0.1° of the 1 ft simulation.
    /// </summary>
    /// <param name="plan">The plan's name (<see cref="Plans"/>).</param>
    [Theory]
    [MemberData(nameof(Plans))]
    public void Plan_EndPoseDoesNotDependOnTheStep(string plan)
    {
        var footprint = AircraftFootprint.FromType("B737");
        var start = new PushbackPose(new LatLon(37.615, -122.39), 325.0);
        TugMove[] moves = MovesFor(plan, start);
        PushbackPose reference = TugKinematics.Simulate(start, moves, footprint, 1.0).End;
        double travelDeg = reference.TravelTrueDeg(moves[^1].Kind);
        List<(string Name, PushbackPose End)> ends =
        [
            ("0.5 ft", TugKinematics.Simulate(start, moves, footprint, 0.5).End),
            ("0.25 ft", TugKinematics.Simulate(start, moves, footprint, 0.25).End),
            ("uneven", StepUneven(start, moves, footprint)),
        ];
        foreach ((string name, PushbackPose end) in ends)
        {
            output.WriteLine(Describe($"{name} vs 1 ft", end, reference, travelDeg));
        }

        Assert.All(
            ends,
            e =>
            {
                Assert.True(FeetBetween(e.End, reference) <= PositionToleranceFt, Describe($"{e.Name} vs 1 ft", e.End, reference, travelDeg));
                Assert.True(AbsDiffDeg(e.End, reference) <= HeadingToleranceDeg, Describe($"{e.Name} vs 1 ft", e.End, reference, travelDeg));
            }
        );
    }

    /// <summary>
    /// A straight leg of a whole number of planner steps ends bit for bit where steering and then moving each whole step
    /// along the steered travel puts it, the way every step was flown before the turn geometry became arc-exact.
    /// </summary>
    [Fact]
    public void StraightLeg_EndPoseIsBitIdenticalToSteerThenMove()
    {
        var footprint = AircraftFootprint.FromType("B737");
        var start = new PushbackPose(new LatLon(37.615, -122.39), 325.0);
        var straight = TugMove.Straight(PushbackLegKind.Push, 40.0);
        PushbackPose simulated = TugKinematics.Simulate(start, [straight], footprint, TugMovePlanner.StepFt).End;
        double radiusFt = TugKinematics.TurnRadiusFt(footprint, straight.Tight);
        PushbackPose pose = start;
        var progress = TugMoveProgress.Begin(start, straight);
        while (!TugKinematics.IsComplete(pose, straight, progress))
        {
            double travelDeg = TugKinematics.SteerTravel(pose, straight, progress, radiusFt, TugMovePlanner.StepFt);
            LatLon position = GeoMath.ProjectPoint(pose.Position, new TrueHeading(travelDeg), TugMovePlanner.StepFt / GeoMath.FeetPerNm);
            pose = new PushbackPose(position, PushbackPose.FlipForKind(travelDeg, straight.Kind));
            progress = TugKinematics.Record(progress, pose, straight, TugMovePlanner.StepFt);
        }

        Assert.Equal(pose.Position, simulated.Position);
        Assert.Equal(pose.NoseTrueDeg, simulated.NoseTrueDeg);
    }

    private static TugMove[] MovesFor(string plan, PushbackPose start) =>
        plan switch
        {
            "push turn" => [TugMove.TurnTo(PushbackLegKind.Push, start.NoseTrueDeg + 90.0)],
            "pull turn" => [TugMove.TurnTo(PushbackLegKind.Pull, start.NoseTrueDeg + 90.0)],
            "push turn then straight" =>
            [
                TugMove.TurnTo(PushbackLegKind.Push, start.NoseTrueDeg + 90.0),
                TugMove.Straight(PushbackLegKind.Push, StraightAfterTurnFt),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unknown plan"),
        };

    /// <summary>
    /// Flies moves the way the runtime does, one uneven step at a time: the step cut to what is left of the move, steer,
    /// advance, record, check.
    /// </summary>
    private static PushbackPose StepUneven(PushbackPose start, IReadOnlyList<TugMove> moves, AircraftFootprint footprint)
    {
        PushbackPose pose = start;
        int step = 0;
        foreach (TugMove move in moves)
        {
            double radiusFt = TugKinematics.TurnRadiusFt(footprint, move.Tight);
            var progress = TugMoveProgress.Begin(pose, move);
            while (!TugKinematics.IsComplete(pose, move, progress))
            {
                Assert.True(step < 10_000, "the uneven steps never completed the move");
                double stepFt = UnevenStepsFt[step++ % UnevenStepsFt.Length];
                stepFt = Math.Min(stepFt, TugKinematics.DistanceToEndFt(pose, move, progress, radiusFt) ?? stepFt);
                double travelDeg = TugKinematics.SteerTravel(pose, move, progress, radiusFt, stepFt);
                pose = TugKinematics.Advance(pose, move, travelDeg, stepFt);
                progress = TugKinematics.Record(progress, pose, move, stepFt);
            }
        }

        return pose;
    }

    /// <summary>The gap between two poses: distance, along and across the travel, and the nose difference.</summary>
    private static string Describe(string label, PushbackPose a, PushbackPose b, double travelDeg)
    {
        double alongFt = GeoMath.AlongTrackDistanceNm(a.Position, b.Position, new TrueHeading(travelDeg)) * GeoMath.FeetPerNm;
        double acrossFt = GeoMath.SignedCrossTrackDistanceNm(a.Position, b.Position, new TrueHeading(travelDeg)) * GeoMath.FeetPerNm;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{label}: {FeetBetween(a, b):F3} ft apart ({alongFt:F3} ft along, {acrossFt:F3} ft across), nose {a.NoseTrueDeg:F3} vs {b.NoseTrueDeg:F3}"
        );
    }

    private static double FeetBetween(PushbackPose a, PushbackPose b) => GeoMath.DistanceNm(a.Position, b.Position) * GeoMath.FeetPerNm;

    private static double AbsDiffDeg(PushbackPose a, PushbackPose b) => new TrueHeading(a.NoseTrueDeg).AbsAngleTo(new TrueHeading(b.NoseTrueDeg));
}
