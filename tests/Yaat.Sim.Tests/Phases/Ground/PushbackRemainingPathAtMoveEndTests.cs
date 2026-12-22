using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// YAAT-4083: <see cref="PushbackPhase.RemainingPath"/> read between physics and the next tick, on the sub-tick physics carries
/// a move that runs on into the next one across its end. The move is then complete on its caught-up progress but not yet
/// marked so: the path is the live pose and the run's continuation, as <c>RestOfTow</c> gives it from that grid point. Only the
/// live pose once the move is marked complete, or when it is complete and nothing continues; a move part-way along is unchanged.
/// </summary>
public class PushbackRemainingPathAtMoveEndTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL462";
    private const string Stand = "D4";
    private const string Spot = "5A";
    private const string FallbackType = "B737";
    private const int BudgetSeconds = 600;

    /// <summary>How many sub-ticks before the crossing the part-way reading is taken.</summary>
    private const int MidMoveSubTicksBack = 8;

    [Fact]
    public void CompleteOnTheCaughtUpProgress_WithAContinuation_IsThePoseThenTheNextMove()
    {
        if (StageCrossing() is not { } crossing)
        {
            return;
        }

        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = crossing.AtEnd.Run;
        double nearestToNextEndFt = path.Min(p => GeoMath.DistanceNm(p.Pose.Position, crossing.Next.PlannedEnd) * GeoMath.FeetPerNm);
        output.WriteLine($"{path.Count} samples over {path[^1].AlongFt:F1} ft, {nearestToNextEndFt:F2} ft from the next move's end");
        Assert.True(nearestToNextEndFt <= TugPathSamples.SpacingFt, $"the path holds {path.Count} point(s), none of the next move's");
    }

    [Fact]
    public void Completed_IsThePoseOnly()
    {
        if (StageCrossing() is not { } crossing)
        {
            return;
        }

        Assert.Single(crossing.AtEnd.Phase.RemainingPath(crossing.Aircraft, crossing.AtEnd.Continuation));
    }

    [Fact]
    public void CompleteOnTheCaughtUpProgress_WithNoContinuation_IsThePoseOnly()
    {
        if (StageCrossing() is not { } crossing)
        {
            return;
        }

        Assert.Single(crossing.AtEnd.Alone);
    }

    [Fact]
    public void NotComplete_IsThePoseThenTheRestOfTheRun()
    {
        if (StageCrossing() is not { } crossing)
        {
            return;
        }

        Assert.True(crossing.MidMove.Run.Count > 1, "a move part-way along hands out only its pose");
    }

    /// <summary>
    /// The pull off <see cref="Stand"/> to <see cref="Spot"/> ticked a sub-tick at a time, reading each continuing move's path
    /// after physics, until a later tug move takes over from one; null without navdata.
    /// </summary>
    private Crossing? StageCrossing()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, Callsign, RealStandTypes.MostCommon("KSFO", Stand) ?? FallbackType, Stand);
        aircraft.Ground.ParkingSpot = Stand;
        CommandResult push = ground.Engine.SendCommand(Callsign, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        List<Reading> readings = [];
        PushbackPhase? next = null;
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Callsign,
            _ => next is not null,
            BudgetSeconds,
            a =>
            {
                if (a.Phases?.CurrentPhase is not PushbackPhase phase)
                {
                    return;
                }

                if ((readings.Count > 0) && !ReferenceEquals(readings[^1].Phase, phase))
                {
                    next = phase;
                    return;
                }

                if (phase.ContinuesIntoNextMove && (phase.Status == PhaseStatus.Active))
                {
                    IReadOnlyList<TugMove> continuation = PushbackPhase.RunContinuation(a);
                    readings.Add(new Reading(phase, continuation, phase.RemainingPath(a, continuation), phase.RemainingPath(a, [])));
                }
            }
        );
        Assert.True(next is not null, $"no tug move of {Callsign}'s tow ran on into another within {BudgetSeconds} s");
        Assert.True(readings.Count > MidMoveSubTicksBack, $"only {readings.Count} readings of the continuing move");
        return new Crossing(aircraft, readings[^1], readings[^(MidMoveSubTicksBack + 1)], next);
    }

    /// <summary>A continuing move's paths read after one sub-tick's physics: with the run's continuation, and alone.</summary>
    private sealed record Reading(
        PushbackPhase Phase,
        IReadOnlyList<TugMove> Continuation,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> Run,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> Alone
    );

    /// <summary>The towed aircraft, the reading on the sub-tick physics carried the move across its end, one part-way, and the next move.</summary>
    private sealed record Crossing(AircraftState Aircraft, Reading AtEnd, Reading MidMove, PushbackPhase Next);
}
