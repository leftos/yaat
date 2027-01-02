using Xunit;
using Yaat.Sim.Data.Airport;
using static Yaat.Sim.Tests.Simulation.GroundTaxi.PushPastNeighboursSetup;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Planning a push past other aircraft keeps each path it has flown for every group of neighbours it is planned around: the plan
/// is the one it would make without the kept paths, and no path is flown twice.
/// </summary>
public class PushKeptPathsTests(ITestOutputHelper output)
{
    [Theory]
    [MemberData(nameof(PushesPastOthers), MemberType = typeof(PushPastNeighboursSetup))]
    public void KeepingThePathsFlown_ChangesNoPlan(string stand, string push, string past)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Request(ground, stand, GoalsOf(ground, stand, push));
        KeptPathsAssert.ChangeNothing(ground.Layout, Past(request, [.. past.Split(' ').Select((other, i) => About(ground, $"UAL30{i}", other))]));
    }

    /// <summary>A forced push is the same push with the kept paths as without, the rules it overrode included.</summary>
    [Fact]
    public void KeepingThePathsFlown_ChangesNoForcedPlan()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Past(SpotRequest(ground, "D10", "6A"), [About(ground, Other, "D9")]) with { Forced = true };
        Assert.NotEmpty(Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, request, out _)).ForcedOverrides);
        KeptPathsAssert.ChangeNothing(ground.Layout, request);
    }

    /// <summary>
    /// A path is flown, and its pavement judged, once for all the groups of neighbours a push is planned around, the plan at the
    /// smaller margin included.
    /// </summary>
    [Fact]
    public void PlannedPastParkedAircraft_EachPathIsFlownOnce()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Past(SpotRequest(ground, "B4", "2"), [About(ground, Other, "A14T"), About(ground, Holder, "A10")]);
        var kept = new TugFlownPaths();
        Assert.Null(TugMovePlanner.PlanKeeping(ground.Layout, request, kept, out _));
        var every = new TugFlownPaths { Keeps = false };
        Assert.Null(TugMovePlanner.PlanKeeping(ground.Layout, request, every, out _));
        foreach (TugFlownPaths paths in new[] { kept, every })
        {
            output.WriteLine($"{paths.Judged} judged, {paths.Distinct} distinct, {paths.Flown} flown, {paths.PavementJudged} pavements judged");
        }

        Assert.Equal((every.Judged, every.Distinct), (kept.Judged, kept.Distinct));
        Assert.Equal(kept.Distinct, kept.Flown);
        Assert.True(kept.Flown * 4 < kept.Judged, $"{kept.Flown} paths flown for {kept.Judged} candidates");
        Assert.True(kept.PavementJudged <= kept.Distinct, $"{kept.PavementJudged} pavement verdicts for {kept.Distinct} paths");
    }

    private SfoGround? Build() => SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);
}
