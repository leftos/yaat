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

    /// <summary>A plain tow's budget off E10V: well past the 31 s it took to complete with the detector blind to E8.</summary>
    private const int PlainTowBudgetSeconds = 120;

    /// <summary>How far along the straight push back off E10V the outline crosses E8's, feet (YAAT-3906, measured).</summary>
    private const double CrossingAlongFt = 67.0;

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
    /// 145°, stopping where the straight push would) dips to about 8.8 ft from D3's outline, under the 9.5 ft floor,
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
        // Re-pinned from 9.03 once turns were flown arc-exact (each step along its chord, the turn ending exactly on its facing).
        Assert.InRange(denseMinFt, 8.79, 8.89);
        Assert.True(denseMinFt < floorFt, $"the path's dense minimum {denseMinFt:F2} ft is not under the {floorFt:F2} ft floor");
        Assert.NotNull(foulAlongFt);
        Assert.True(Math.Abs(foulAlongFt.Value - denseAlongFt) <= 2.5, $"{foulAlongFt.Value:F1} vs {denseAlongFt:F1} ft along");
    }

    /// <summary>
    /// YAAT-3906: a plain tow off SFO E10V (E10's usual type) pushed straight back past an aircraft at E8 crosses E8's
    /// outline about 67 ft along, from a bearing 92° to 152° off its travel. The planner refuses the bare PUSH; flown as a
    /// plain tow (PUSHF, then the forced exemption cleared) the detector must hold it short of the crossing, whatever the
    /// bearing, naming the E8 aircraft.
    /// </summary>
    [Fact]
    public void PlainTow_E10VPastE8_IsHeldShortOfTheCrossing()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _) = StageE10VBesideE8(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"PUSH {push.Success} \"{push.Message}\"");
        Assert.False(push.Success, push.Message);
        Assert.Equal($"Unable, the pushback would swing into {Parked} at E8. To force it: PUSHF", push.Message);

        CommandResult forced = ground.Engine.SendCommand(Pusher, "PUSHF");
        output.WriteLine($"PUSHF {forced.Success} \"{forced.Message}\"");
        Assert.True(forced.Success, forced.Message);
        pusher.Ground.ForcedTowIgnoresParked = false;

        LatLon startPosition = pusher.Position;
        double movedFt = 0.0;
        int second = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PlainTowBudgetSeconds,
            _ => movedFt = Math.Max(movedFt, GeoMath.DistanceNm(startPosition, pusher.Position) * GeoMath.FeetPerNm)
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"completed at {second}, moved {movedFt:F1} ft, {pusher.Phases?.CurrentPhase?.Name} at {pusher.GroundSpeed:F1} kt, "
                    + $"yielding to {pusher.Ground.AutoYieldTarget ?? "nobody"}"
            )
        );

        Assert.Equal(-1, second);
        Assert.True(movedFt < CrossingAlongFt, $"moved {movedFt:F1} ft, past the {CrossingAlongFt} ft crossing");
        Assert.Equal(Parked, pusher.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// YAAT-3906: the sweep finds a dip under the floor that lies between two samples both clear of it. The straight push
    /// back off E10V comes to E8's outline about 67 ft along in a narrow minimum; a chord of the detector's 5 ft spacing
    /// centred on it reads clear at both ends, and the sweep must still report the dip, within 0.05 ft of the dense value.
    /// </summary>
    [Fact]
    public void Sweep_FindsADipBetweenTwoClearSamples()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = StageE10VBesideE8(ground);
        var mover = AircraftFootprint.FromType(pusher.AircraftType);
        var start = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        double straightBackFt = CategoryPerformance.SimplePushbackDistanceNm(mover.LengthFt) * GeoMath.FeetPerNm;
        IReadOnlyList<PushbackPose> samples = TugKinematics
            .Simulate(start, [TugMove.Straight(PushbackLegKind.Push, straightBackFt)], mover, TugMovePlanner.StepFt)
            .Moves[0]
            .Samples;
        var frame = new GroundOutlineFrame(start.Position);
        var moverSize = GroundOutlineSize.Of(mover, towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(AircraftFootprint.FromType(parked.AircraftType), towedNoseFirst: false);
        var neighbourOutline = GroundOutline.At(frame.ToLocal(parked.Position), parked.TrueHeading.Degrees, neighbourSize);
        double ClearanceAlong(double alongFt)
        {
            PushbackPose pose = PoseAlong(samples, alongFt);
            return GroundOutline.Clearance(GroundOutline.At(frame.ToLocal(pose.Position), pose.NoseTrueDeg, moverSize), neighbourOutline);
        }

        double denseMinFt = double.MaxValue;
        double denseAlongFt = 0.0;
        for (double alongFt = 0.0; alongFt <= straightBackFt; alongFt += 0.01)
        {
            double clearanceFt = ClearanceAlong(alongFt);
            if (clearanceFt < denseMinFt)
            {
                (denseMinFt, denseAlongFt) = (clearanceFt, alongFt);
            }
        }

        double fromFt = denseAlongFt - (TugPathSamples.SpacingFt / 2.0);
        double toFt = denseAlongFt + (TugPathSamples.SpacingFt / 2.0);
        List<(PushbackPose Pose, double AlongFt)> path = [(start, 0.0), (PoseAlong(samples, fromFt), fromFt), (PoseAlong(samples, toFt), toFt)];
        GroundOutlineSweepResult swept = GroundOutlineSweep.PathCrossPoses(
            new PathCrossMover(path, moverSize, PathCrossFloor.Anchored(start, rowClearanceFt: null), frame),
            [new PushbackPose(parked.Position, parked.TrueHeading.Degrees)],
            neighbourSize
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"floor {swept.FloorFt:F3} ft, dense minimum {denseMinFt:F3} ft at {denseAlongFt:F2} ft along, chord ends "
                    + $"{ClearanceAlong(fromFt):F3} / {ClearanceAlong(toFt):F3} ft, foul "
                    + $"{(swept.Foul is { } f ? $"{f.ClearanceFt:F3} ft at {f.AlongFt:F2} ft along" : "none")}"
            )
        );

        Assert.InRange(denseAlongFt, 66.0, 68.5);
        Assert.True(denseMinFt < swept.FloorFt, $"the dense minimum {denseMinFt:F3} ft is not under the {swept.FloorFt:F3} ft floor");
        Assert.True(ClearanceAlong(fromFt) >= swept.FloorFt, $"the chord's start reads {ClearanceAlong(fromFt):F3} ft, under the floor");
        Assert.True(ClearanceAlong(toFt) >= swept.FloorFt, $"the chord's end reads {ClearanceAlong(toFt):F3} ft, under the floor");
        Assert.NotNull(swept.Foul);
        Assert.True(Math.Abs(swept.Foul.Value.ClearanceFt - denseMinFt) <= 0.05, $"{swept.Foul.Value.ClearanceFt:F3} vs {denseMinFt:F3} ft");
    }

    /// <summary>UAL462 at E8 with E8's usual type first, then UAL300 at E10V with E10's usual type.</summary>
    private static (AircraftState Pusher, AircraftState Parked) StageE10VBesideE8(SfoGround ground)
    {
        string parkedType = RealStandTypes.MostCommon("KSFO", "E8") ?? throw new InvalidOperationException("no stand type for E8");
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, parkedType, "E8");
        parked.Ground.ParkingSpot = "E8";
        string pusherType = RealStandTypes.MostCommon("KSFO", "E10") ?? throw new InvalidOperationException("no stand type for E10");
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, pusherType, "E10V");
        pusher.Ground.ParkingSpot = "E10V";
        return (pusher, parked);
    }

    /// <summary>The pose <paramref name="alongFt"/> feet along a straight move's samples, interpolated on its chord.</summary>
    private static PushbackPose PoseAlong(IReadOnlyList<PushbackPose> samples, double alongFt)
    {
        double chordStartFt = 0.0;
        for (int i = 1; i < samples.Count; i++)
        {
            double stepFt = GeoMath.DistanceNm(samples[i - 1].Position, samples[i].Position) * GeoMath.FeetPerNm;
            if ((chordStartFt + stepFt) >= alongFt)
            {
                double fraction = stepFt > 0.0 ? (alongFt - chordStartFt) / stepFt : 0.0;
                PushbackPose from = samples[i - 1];
                PushbackPose to = samples[i];
                var position = new LatLon(
                    from.Position.Lat + (fraction * (to.Position.Lat - from.Position.Lat)),
                    from.Position.Lon + (fraction * (to.Position.Lon - from.Position.Lon))
                );
                return new PushbackPose(position, from.NoseTrueDeg);
            }

            chordStartFt += stepFt;
        }

        return samples[^1];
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
