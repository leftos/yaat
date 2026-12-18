using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3900: a bare PUSH off SFO D2 (B737) beside D3 (its usual type) was accepted on a 10 ft tight pass, then held at
/// 0 for good: the planner swept the plan's 5 ft trace samples, which straddle the dip past D3's outline (10.1 ft and
/// 12.0 ft either side of a 9.0 ft minimum), while the conflict detector sweeps the same moves subdivided every 5° of
/// nose turn and finds it under the 9.5 ft floor. A push the planner accepts must be one the detector lets finish.
/// </summary>
public class Yaat3900D2PushStallTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";
    private const string Parked = "UAL462";

    /// <summary>Well past the longest push off D2.</summary>
    private const int PushBudgetSeconds = 600;

    /// <summary>The step the dense reference sweep interpolates the flown path at, feet and degrees of nose turn.</summary>
    private const double DenseStep = 0.25;

    /// <summary>
    /// A bare PUSH off D2 beside an aircraft at D3 is accepted with both notes and flown to its end: never accepted and
    /// then held at 0 by the outline stop for the aircraft the plan was accepted past.
    /// </summary>
    [Fact]
    public void BarePush_D2BesideD3_IsFlownToItsEnd()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _) = Stage(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"PUSH {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.Equal($"Push straight back (nose northwest) (passes close to {Parked} at D3) (taxi out blocked by {Parked} at D3)", push.Message);

        int second = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            null
        );
        Assert.True(
            second > 0,
            $"accepted \"{push.Message}\" but still {pusher.Phases?.CurrentPhase?.Name} after {PushBudgetSeconds} s at "
                + $"{pusher.GroundSpeed:F1} kt, yielding to {pusher.Ground.AutoYieldTarget ?? "nobody"}"
        );
    }

    /// <summary>
    /// The planner's neighbour sweep finds where the flown path comes inside the tight-pass floor between two of its
    /// 5 ft samples: the D2 bare push's faced stop (a push turn to 355°, then a push onto the straight-back line along
    /// 145°, stopping where the straight push would) dips to about 9.0 ft from D3's outline, under the 9.5 ft floor,
    /// at a point no 5 ft sample lands on.
    /// </summary>
    [Fact]
    public void PlannerSweep_FindsTheDipBetweenItsFiveFootSamples()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground);
        var mover = AircraftFootprint.FromType(pusher.AircraftType);
        var neighbourFootprint = AircraftFootprint.FromType(parked.AircraftType);
        var start = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        double straightBackFt = CategoryPerformance.SimplePushbackDistanceNm(mover.LengthFt) * GeoMath.FeetPerNm;
        LatLon usualStop = TugKinematics
            .Simulate(start, [TugMove.Straight(PushbackLegKind.Push, straightBackFt)], mover, TugMovePlanner.StepFt)
            .End.Position;
        double lineTravelDeg = start.TravelTrueDeg(PushbackLegKind.Push);
        List<TugMove> moves =
        [
            TugMove.TurnTo(PushbackLegKind.Push, 355.0),
            TugMove.ViaLine(PushbackLegKind.Push, usualStop, lineTravelDeg, usualStop),
        ];
        IReadOnlyList<TugMoveTrace> traces = TugKinematics.Simulate(start, moves, mover, TugMovePlanner.StepFt).Moves;
        Assert.All(traces, t => Assert.True(t.Completed));
        var neighbour = new TugParkedNeighbour
        {
            Callsign = parked.Callsign,
            Position = parked.Position,
            TrueHeadingDeg = parked.TrueHeading.Degrees,
            Footprint = neighbourFootprint,
            StandName = "D3",
            AtStand = true,
            TowedNoseFirst = false,
        };
        double? rowFt = GroundOutlineSweep.RowClearanceFt(
            new TugRowAnchor(start, PushbackLegKind.Push),
            mover,
            new PushbackPose(parked.Position, parked.TrueHeading.Degrees),
            neighbourFootprint
        );
        double? anchorFt = TugNeighbourSweep.AnchorFt(rowFt, tightPass: true);
        double floorFt = GroundOutlineSweep.FloorFt(anchorFt ?? double.MaxValue, GroundOutlineSweep.WingtipBufferFt);

        (double denseMinFt, double denseAlongFt) = DenseMinimum(traces, start.Position, mover, parked, neighbourFootprint);
        double? foulAlongFt = TugNeighbourSweep.FirstFoulAlongFt(traces, neighbour, start.Position, mover, anchorFt);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"usual stop {usualStop}, floor {floorFt:F2} ft, dense minimum {denseMinFt:F2} ft at {denseAlongFt:F1} ft along, "
                    + $"planner sweep foul {(foulAlongFt is { } f ? $"{f:F1} ft along" : "none")}"
            )
        );

        Assert.Equal(9.5, floorFt, 2);
        Assert.InRange(denseMinFt, 8.98, 9.08);
        Assert.True(denseMinFt < floorFt, $"the path's dense minimum {denseMinFt:F2} ft is not under the {floorFt:F2} ft floor");
        Assert.NotNull(foulAlongFt);
        Assert.True(Math.Abs(foulAlongFt.Value - denseAlongFt) <= 2.5, $"{foulAlongFt.Value:F1} vs {denseAlongFt:F1} ft along");
    }

    /// <summary>UAL462 at D3 first, with D3's usual type, then UAL300 at D2 as a B737 (owner ruling).</summary>
    private static (AircraftState Pusher, AircraftState Parked) Stage(SfoGround ground)
    {
        string parkedType = RealStandTypes.MostCommon("KSFO", "D3") ?? throw new InvalidOperationException("no stand type for D3");
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, parkedType, "D3");
        parked.Ground.ParkingSpot = "D3";
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", "D2");
        pusher.Ground.ParkingSpot = "D2";
        return (pusher, parked);
    }

    /// <summary>
    /// The least outline clearance along the flown moves, the 5 ft samples' chords interpolated every
    /// <see cref="DenseStep"/> feet and degrees of nose turn, with how far along it lies.
    /// </summary>
    private static (double MinFt, double AlongFt) DenseMinimum(
        IReadOnlyList<TugMoveTrace> traces,
        LatLon origin,
        AircraftFootprint mover,
        AircraftState parked,
        AircraftFootprint neighbourFootprint
    )
    {
        var frame = new GroundOutlineFrame(origin);
        var moverSize = GroundOutlineSize.Of(mover, towedNoseFirst: false);
        var neighbourOutline = GroundOutline.At(
            frame.ToLocal(parked.Position),
            parked.TrueHeading.Degrees,
            GroundOutlineSize.Of(neighbourFootprint, towedNoseFirst: false)
        );
        List<PushbackPose> samples = [];
        foreach (TugMoveTrace trace in traces)
        {
            samples.AddRange(samples.Count == 0 ? trace.Samples : trace.Samples.Skip(1));
        }

        double minFt = double.MaxValue;
        double minAlongFt = 0.0;
        double alongFt = 0.0;
        for (int i = 1; i < samples.Count; i++)
        {
            PushbackPose from = samples[i - 1];
            PushbackPose to = samples[i];
            double stepFt = GeoMath.DistanceNm(from.Position, to.Position) * GeoMath.FeetPerNm;
            double turnDeg = new TrueHeading(from.NoseTrueDeg).SignedAngleTo(new TrueHeading(to.NoseTrueDeg));
            int pieces = Math.Max(1, (int)Math.Ceiling(Math.Max(stepFt, Math.Abs(turnDeg)) / DenseStep));
            for (int piece = 0; piece <= pieces; piece++)
            {
                double fraction = (double)piece / pieces;
                var position = new LatLon(
                    from.Position.Lat + (fraction * (to.Position.Lat - from.Position.Lat)),
                    from.Position.Lon + (fraction * (to.Position.Lon - from.Position.Lon))
                );
                double clearanceFt = GroundOutline.Clearance(
                    GroundOutline.At(frame.ToLocal(position), from.NoseTrueDeg + (fraction * turnDeg), moverSize),
                    neighbourOutline
                );
                if (clearanceFt < minFt)
                {
                    (minFt, minAlongFt) = (clearanceFt, alongFt + (fraction * stepFt));
                }
            }

            alongFt += stepFt;
        }

        return (minFt, minAlongFt);
    }
}
