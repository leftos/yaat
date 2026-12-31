using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>The predicted path against the flown one under the ramped turn model, and an arc held on one of its passes.</summary>
public partial class RemainingSweepTests
{
    private const int PredictedPathSeconds = 60;

    /// <summary>The D alley's two taxiers under the ramped turn model fly the outline predicted for them, to within the contact slack.</summary>
    [Fact]
    public void AlleyTaxiersUnderRamp_FlyThePathPredictedForThem()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        ground.Engine.Scenario!.TurnModel = TurnModel.Ramp;
        AircraftState third = StageThirdTurningAbout(ground);
        AircraftState holder = ground.Engine.FindAircraft(Taxier) ?? throw new InvalidOperationException($"no {Taxier}");
        var watch = new PredictedPathWatch([third, holder]);
        SubTickDriver.TickSubTicksUntil(ground.Engine, ThirdCallsign, _ => false, PredictedPathSeconds, _ => watch.Sample());

        output.WriteLine(watch.Report);
        Assert.True(watch.Free.Compared > 0, "staging: no predicted pose was flown unlimited");
        Assert.True(
            watch.Free.Ft <= GroundOutlineSweep.OutlineClearanceSlackFt,
            FormattableString.Invariant($"{watch.Free.Ft:F3} ft: {watch.Free.At}")
        );
    }

    /// <summary>How far apart the held and the never-held aircraft may be at the same travel, feet: rounding between two sub-ticks.</summary>
    private const double SameTravelToleranceFt = 0.1;

    /// <summary>
    /// The KOAK aircraft rolling into its turn about on C, held from one tick of its slow turn for some passes and released: once it
    /// has rolled as far as the same aircraft never held, it stands where that one stood. On the arc's last tick both drop what is
    /// left of the sub-tick that ends the arc, so they may stand up to one sub-tick's travel apart.
    /// </summary>
    [Theory]
    [InlineData(ArcTick.First, 1)]
    [InlineData(ArcTick.First, 10)]
    [InlineData(ArcTick.Middle, 1)]
    [InlineData(ArcTick.Middle, 10)]
    [InlineData(ArcTick.Last, 1)]
    [InlineData(ArcTick.Last, 10)]
    public void SlowTurnHeldThenReleased_StandsWhereTheNeverHeldOneStoodAtTheSameTravel(ArcTick tick, int passes)
    {
        if ((KoakTurnAbout(rolling: true) is not { } free) || (KoakTurnAbout(rolling: true) is not { } held))
        {
            return;
        }

        List<HeldArcFlight.Pass> freeTrack = HeldArcFlight.FlyOver(free, fillet: false, tick, 0);
        (double worstFt, int compared) = HeldArcFlight.FarthestApart(freeTrack, HeldArcFlight.FlyOver(held, fillet: false, tick, passes));
        output.WriteLine(FormattableString.Invariant($"{compared} passes compared, worst {worstFt:F3} ft"));
        Assert.True(compared > 0, "staging: no pass compares");
        double toleranceFt = (tick == ArcTick.Last) ? freeTrack.Max(p => p.StepFt) : SameTravelToleranceFt;
        Assert.True(worstFt <= toleranceFt, FormattableString.Invariant($"{worstFt:F2} ft from where the never-held one stood"));
    }
}
