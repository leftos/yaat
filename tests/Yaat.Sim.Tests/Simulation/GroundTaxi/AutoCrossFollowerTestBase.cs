using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>The SFO staging the tests of a <c>FOLLOWG</c> follower under auto-cross share: its route crosses 1L, then 1R, to 28L.</summary>
public abstract class AutoCrossFollowerTestBase(ITestOutputHelper output) : FollowGroundAtRunwayBarTestBase(output)
{
    /// <summary>Sets the room's mode and SFO's active runways, and re-evaluates the world as the server does on a change.</summary>
    private protected static void SetMode(SfoGround ground, AutoCrossRunwayMode mode, IReadOnlyList<ActiveRunway> active)
    {
        SimScenarioState scenario = ground.Engine.Scenario!;
        scenario.AutoCrossRunwayMode = mode;
        scenario.ActiveRunways = ActiveRunways.Empty.With("SFO", active);
        ground.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(mode, scenario.ActiveRunways);
    }

    private protected static void AssertGetsOnOneRight(SfoGround ground, AircraftState follower) => AssertGetsOn(ground, follower, "1R");

    /// <summary>
    /// Ticks until the follower is on the pavement of <paramref name="runway"/>, failing on any hold of it on the way that nothing has
    /// cleared.
    /// </summary>
    private protected static void AssertGetsOn(SfoGround ground, AircraftState follower, string runway) =>
        AssertGetsOn(ground, follower, runway, CrossBudgetSeconds);

    /// <summary>As the other, for a follower that may first wait at the bar for a lead from far behind it.</summary>
    private protected static void AssertGetsOn(SfoGround ground, AircraftState follower, string runway, int budgetSeconds)
    {
        RunwayInfo info = SfoGroundHarness.Runway(runway);
        int onAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                Assert.False(
                    (follower.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.IsCleared: false } hold)
                        && SfoGroundHarness.HoldShortMatches(hold.HoldShort, runway),
                    $"held short of {runway} with no clearance"
                );
                return RunwayOccupancy.IsOnPavement(follower, info);
            },
            budgetSeconds,
            null
        );
        Assert.True(onAt > 0, $"never got on {runway}: {follower.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>Ticks until the follower holds short of <paramref name="runway"/>.</summary>
    private protected static HoldingShortPhase TickToHoldAt(SfoGround ground, AircraftState follower, string runway)
    {
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (follower.Phases?.CurrentPhase is HoldingShortPhase hold) && SfoGroundHarness.HoldShortMatches(hold.HoldShort, runway),
            CrossBudgetSeconds,
            null
        );
        Assert.True(heldAt >= 0, $"never held short of {runway}: {follower.Phases?.CurrentPhase?.Name}");
        return Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
    }

    /// <summary>The follower held at the 1L bar with its follow armed, auto-cross off.</summary>
    private protected (SfoGround Ground, AircraftState Follower)? HeldBehindTheLead()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Follower, $"FOLLOWG {Leader}");
        Assert.IsType<HoldingShortPhase>(staged.Follower.Phases?.CurrentPhase);
        return (staged.Ground, staged.Follower);
    }

    /// <summary>
    /// The follower rolling up to 1L on its follow under auto-cross for every runway, its nose outside 1L's hold line, where the firm
    /// brake rate stops it short of that line, or, with <paramref name="firmStopMakesTheLine"/> false, no longer does.
    /// </summary>
    private protected (SfoGround Ground, AircraftState Follower)? RollingUpToOneLeft(bool firmStopMakesTheLine)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        int at = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => IsLosingTheLineAt(ground.Layout, oneLeft, follower, firmStopMakesTheLine),
            StageBudgetSeconds,
            null
        );
        Assert.True(at >= 0, $"never rolled up to 1L: {follower.Phases?.CurrentPhase?.Name}");
        return (ground, follower);
    }

    /// <summary>The follower rolling on its own taxi route short of every runway, its leader taxiing ahead, under <paramref name="mode"/>.</summary>
    private protected (SfoGround Ground, AircraftState Follower)? RollingOnItsTaxi(AutoCrossRunwayMode mode)
    {
        if (SfoGroundHarness.Build(Output, mode) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, LeaderDownF);
        AssertSent(ground, Follower, TaxiToOneLeftBar);
        ground.Engine.TickOneSecond();
        return (ground, follower);
    }

    /// <summary>
    /// The follower rolling off spot 3 on a <c>FOLLOWG</c> alone, with no taxi route of its own, short of every runway, under
    /// <paramref name="mode"/>.
    /// </summary>
    private protected (SfoGround Ground, AircraftState Follower)? RollingWithNoTaxiRoute(AutoCrossRunwayMode mode)
    {
        if (SfoGroundHarness.Build(Output, mode) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, LeaderDownF);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        ground.Engine.TickOneSecond();
        Assert.Null(follower.Ground.AssignedTaxiRoute);
        return (ground, follower);
    }

    /// <summary>
    /// The follower held at 1L on its follow under no auto-cross, its leader cleared on ahead, with a taxi route of its own that ended
    /// on A, short of every runway.
    /// </summary>
    private protected (SfoGround Ground, AircraftState Follower)? HeldAtOneLeftOnAStaleRoute()
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, $"{LeaderDownF} CROSS 1L 1R");
        AssertSent(ground, Follower, "TAXI A");
        ground.Engine.TickOneSecond();
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        TickToHoldAt(ground, follower, "1L");
        return (ground, follower);
    }

    /// <summary>
    /// The follower of <see cref="HeldAtOneLeftOnAStaleRoute"/> crossing 1L on its follow.
    /// </summary>
    private protected (SfoGround Ground, AircraftState Follower)? CrossingOneLeftOnAStaleRoute()
    {
        if (HeldAtOneLeftOnAStaleRoute() is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "CROSS 1L");
        int crossingAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is CrossingRunwayPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(crossingAt >= 0, $"never crossed 1L: {follower.Phases?.CurrentPhase?.Name}");
        Assert.NotNull(follower.Ground.AssignedTaxiRoute);
        return (ground, follower);
    }

    /// <summary>A second leader, from where the first came, cleared to 28L across both runways.</summary>
    private protected void SpawnSecondLeader(SfoGround ground)
    {
        SfoGroundHarness.SpawnAtSpot(ground, SecondLeader, Type, "1");
        AssertSent(ground, SecondLeader, $"{LeaderDownF} CROSS 1L 1R");
    }

    /// <summary>A second lead on F past 1R, cleared on to 28L.</summary>
    private protected void SpawnAheadOnF(SfoGround ground, AircraftState follower) => SpawnAheadOnF(ground, follower, SecondLeader);

    /// <summary>The lead <paramref name="callsign"/> on F past 1R, cleared on to 28L.</summary>
    private protected void SpawnAheadOnF(SfoGround ground, AircraftState follower, string callsign)
    {
        RunwayInfo oneRight = SfoGroundHarness.Runway("1R");
        GroundNode onF = ground
            .Layout.Nodes.Values.Where(node =>
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId is { } id)
                && id.Overlaps(oneRight.Id)
                && (SfoGroundHarness.DistanceToTaxiwayFt(ground.Layout, "F", node.Position) < 1.0)
            )
            .MaxBy(node => GeoMath.DistanceNm(node.Position, follower.Position))!;
        var heading = new TrueHeading(GeoMath.BearingTo(follower.Position, onF.Position));
        SfoGroundHarness.SpawnAt(ground, callsign, Type, (onF, heading), new HoldingInPositionPhase());
        AssertSent(ground, callsign, "TAXI F RWY 28L");
    }

    private protected const string SecondLeader = "LED2";
}
