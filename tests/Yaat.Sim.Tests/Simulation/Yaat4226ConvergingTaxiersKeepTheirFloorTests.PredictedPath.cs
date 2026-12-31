using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The path predicted for each converging taxier under the turn model every live session flies.</summary>
public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    /// <summary>How long the converging taxiers are watched, seconds.</summary>
    private const int PredictedPathSeconds = 60;

    /// <summary>
    /// The F/F1 and the F/N/P stages flown under the ramped turn model: the outline predicted for each taxier, once a second, lies
    /// within the contact slack of the one it then flies at the same distance along its track.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvergingTaxiersUnderRamp_FlyThePathPredictedForThem(bool atFnp)
    {
        if ((atFnp ? StageFnp() : StageF1()) is not { } stage)
        {
            return;
        }

        SimulationEngine engine = stage.Ground.Engine;
        engine.Scenario!.TurnModel = TurnModel.Ramp;
        var watch = new PredictedPathWatch(stage.Taxiers);
        RunSeconds(engine, (1, PredictedPathSeconds), (_, _) => watch.Sample());

        output.WriteLine(watch.Report);
        Assert.True(watch.Free.Compared > 0, "staging: no predicted pose was flown unlimited");
        Assert.True(
            watch.Free.Ft <= GroundOutlineSweep.OutlineClearanceSlackFt,
            FormattableString.Invariant($"{watch.Free.Ft:F3} ft: {watch.Free.At}")
        );
    }

    private FnpStage? StageF1()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        GroundNode junction = JunctionOf(ground.Layout, "F", "F1");
        return new FnpStage(ground, junction, SpawnThreeOnF1(ground, junction));
    }

    /// <summary>How far apart the held and the never-held aircraft may be at the same travel, feet: rounding between two sub-ticks.</summary>
    private const double SameTravelToleranceFt = 0.1;

    /// <summary>
    /// The B738 of the F/F1 stage alone, held from one tick of its first fillet for some passes and released: once it has rolled as
    /// far as the same aircraft never held, it stands where that one stood. On the fillet's last tick both drop what is left of the
    /// sub-tick that ends it, so they may stand up to one sub-tick's travel apart.
    /// </summary>
    [Theory]
    [InlineData(ArcTick.First, 1)]
    [InlineData(ArcTick.First, 10)]
    [InlineData(ArcTick.Middle, 1)]
    [InlineData(ArcTick.Middle, 10)]
    [InlineData(ArcTick.Last, 1)]
    [InlineData(ArcTick.Last, 10)]
    public void FilletHeldThenReleased_StandsWhereTheNeverHeldOneStoodAtTheSameTravel(ArcTick tick, int passes)
    {
        if ((StageF1() is not { } freeStage) || (StageF1() is not { } heldStage))
        {
            return;
        }

        List<HeldArcFlight.Pass> freeTrack = HeldArcFlight.FlyOver(freeStage.Taxiers[0], fillet: true, tick, 0);
        List<HeldArcFlight.Pass> heldTrack = HeldArcFlight.FlyOver(heldStage.Taxiers[0], fillet: true, tick, passes);
        (double worstFt, int compared) = HeldArcFlight.FarthestApart(freeTrack, heldTrack);
        output.WriteLine(FormattableString.Invariant($"{compared} passes compared, worst {worstFt:F3} ft"));
        Assert.True(compared > 0, "staging: no pass compares");
        double toleranceFt = (tick == ArcTick.Last) ? freeTrack.Max(p => p.StepFt) : SameTravelToleranceFt;
        Assert.True(worstFt <= toleranceFt, FormattableString.Invariant($"{worstFt:F2} ft from where the never-held one stood"));
    }
}
