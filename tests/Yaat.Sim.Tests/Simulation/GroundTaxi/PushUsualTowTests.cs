using Xunit;
using Yaat.Sim.Data.Airport;
using static Yaat.Sim.Tests.Simulation.GroundTaxi.PushPastNeighboursSetup;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The usual push, which the tow of a push replanned past other aircraft is limited against: it is the push with nobody about,
/// and it is measured once for both margins.
/// </summary>
public class PushUsualTowTests(ITestOutputHelper output)
{
    /// <summary>
    /// The usual push a goal is held to is the push it gets with nobody about: planned as on an empty ramp, where the stand of
    /// the aircraft parked about is as empty as any other. Off 2-1B to spot 4 past 2-1A, and off 12-4 to spot 17 past 12-3, the
    /// push differs when that stand is taken. The first leg measured is compared: a later leg of a PUSHM is measured from where
    /// the plan has got to, not from where the push with nobody about would be.
    /// </summary>
    [Theory]
    [MemberData(nameof(PushesPastOthers), MemberType = typeof(PushPastNeighboursSetup))]
    public void UsualPush_IsThePushWithNobodyAbout(string stand, string push, string past)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest alone = Request(ground, stand, GoalsOf(ground, stand, push));
        var usual = new TugPlanBuilder(ground.Layout, alone) { TightPass = false };
        bool planned = usual.TryPlan(out _);
        var measured = new TugPlanBuilder(ground.Layout, Past(alone, [.. past.Split(' ').Select((other, i) => About(ground, $"UAL30{i}", other))]))
        {
            TightPass = false,
        };
        measured.TryPlan(out _);
        output.WriteLine($"usual {Tows(usual)}; measured {Tows(measured)}");
        List<int> both = [.. usual.UsualTowFt.Keys.Intersect(measured.UsualTowFt.Keys)];
        Assert.NotEmpty(both);
        Assert.Equal(usual.UsualTowFt[both.Min()], measured.UsualTowFt[both.Min()], 0.01);
        if (planned && (alone.Goals.Count == 1))
        {
            Assert.Equal(TowFt(usual.ToPlan()), measured.UsualTowFt[0], 0.01);
        }
    }

    private static string Tows(TugPlanBuilder builder) =>
        string.Join(", ", builder.UsualTowFt.OrderBy(u => u.Key).Select(u => $"{u.Key}: {u.Value:F1} ft"));

    /// <summary>
    /// Planned again at the smaller margin, a push is held to the usual push the first plan measured: it is not measured twice.
    /// </summary>
    [Fact]
    public void PlannedAgainAtTheSmallerMargin_TheUsualPushIsTheFirstPlans()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Past(Request(ground, "F3", GoalsOf(ground, "F3", "T9")), [About(ground, Other, "F2")]);
        var paths = new TugFlownPaths();
        TugPlan plan = Assert.IsType<TugPlan>(TugMovePlanner.PlanKeeping(ground.Layout, request, paths, out _));
        Assert.Equal([Other], plan.TightPasses);
        Assert.Equal(1, paths.UsualTowsMeasured);
    }

    private SfoGround? Build() => SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);
}
