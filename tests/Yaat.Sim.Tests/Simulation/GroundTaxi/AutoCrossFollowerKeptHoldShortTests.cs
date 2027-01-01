using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A runway hold short given to a <c>FOLLOWG</c> follower outlives the follow: it stands through a HOLD, a lost lead, a
/// <c>FOLLOWG</c> of the same lead and a snapshot, and ends with a crossing clearance for that runway, a new taxi clearance or a
/// <c>FOLLOWG</c> of another aircraft.
/// </summary>
public sealed class AutoCrossFollowerKeptHoldShortTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    /// <summary>How the hold short was given.</summary>
    public enum Given
    {
        TaxiBeforeTheFollow,
        RollingFollow,
        HeldFollow,
        QueuedFollow,
        AtRestWithNoRoute,
        CrossingOnAStaleRoute,
    }

    /// <summary>What comes after the hold short.</summary>
    public enum Next
    {
        Hold,
        LeadGone,
        SecondFollow,
        Snapshot,
        Cross,
        ResumeAcross,
        Taxi,
    }

    public static TheoryData<Given, Next, AutoCrossRunwayMode, bool> Cases()
    {
        var rows = new TheoryData<Given, Next, AutoCrossRunwayMode, bool>();
        foreach (Given given in Enum.GetValues<Given>())
        {
            // With no follow on, or one that only waits for the crossing to end, a HOLD or a lost lead has no follow to end.
            bool followRuns = given is not (Given.AtRestWithNoRoute or Given.CrossingOnAStaleRoute);
            foreach (Next next in Enum.GetValues<Next>().Where(next => followRuns || (next is not (Next.Hold or Next.LeadGone))))
            {
                foreach (AutoCrossRunwayMode mode in Enum.GetValues<AutoCrossRunwayMode>())
                {
                    bool holds = next switch
                    {
                        Next.Cross or Next.ResumeAcross => false,
                        // Another lead ends it, and the bar is then the mode's to cover.
                        Next.LeadGone => mode == AutoCrossRunwayMode.Off,
                        // A TAXI across the bar the aircraft holds at clears that crossing itself.
                        Next.Taxi => (mode == AutoCrossRunwayMode.Off) && (given != Given.HeldFollow),
                        _ => true,
                    };
                    rows.Add(given, next, mode, holds);
                }
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AHoldShortGiven_HoldsUntilItIsLifted(Given given, Next next, AutoCrossRunwayMode mode, bool holds)
    {
        if (StageGiven(given, mode) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, string runway) = staged;
        if ((given == Given.AtRestWithNoRoute) && (next is Next.Cross or Next.ResumeAcross))
        {
            AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        }

        (ground, follower) = Apply(next, ground, follower, runway);
        if ((given == Given.AtRestWithNoRoute) && (next == Next.Snapshot))
        {
            AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        }

        if (holds)
        {
            HoldingShortPhase hold = TickToHoldAt(ground, follower, runway);
            Assert.False(hold.HoldShort.IsCleared, $"the hold short of {runway} reads as cleared");
            HoldAtTheBar(ground, follower, hold);
        }
        else if (next == Next.LeadGone)
        {
            // The new lead starts behind: the follower waits for it at a bar auto-cross has cleared, as its hold reads from its first tick.
            ground.Engine.TickOneSecond();
            ground.Engine.TickOneSecond();
            AssertGetsOn(ground, follower, runway, StageBudgetSeconds);
        }
        else
        {
            AssertGetsOn(ground, follower, runway);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HsOfAFollowerWithNoTaxiRoute_StandsThroughAHoldAndAFollowOfTheSameLeadAlone(bool otherLead)
    {
        if (RollingWithNoTaxiRoute(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        if (otherLead)
        {
            ChangeLead(ground, follower);
            AssertGetsOn(ground, follower, "1L");
            return;
        }

        HoldThenFollow(ground, follower);
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1L"));
    }

    [Fact]
    public void LiftedHs_StaysLiftedForTheNextFollow()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        AssertSent(ground, Follower, "HS 1L");
        AssertSent(ground, Follower, "CROSS 1L");
        HoldThenFollow(ground, follower);

        AssertGetsOn(ground, follower, "1L");
    }

    [Theory]
    [InlineData("HS 9", false)]
    [InlineData("HS 28R", true)]
    [InlineData("HS 1R", true)]
    public void HsToTheQueuedFollow_IsTakenForAnyRunwayOfTheAirport(string holdShort, bool taken)
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        CommandResult result = staged.Ground.Engine.SendCommand(Follower, holdShort);
        Output.WriteLine($"{holdShort} -> {result.Success} {result.Message}");
        Assert.Equal(taken, result.Success);
        if (!taken)
        {
            Assert.Equal($"No match for {holdShort} in follow route or taxi route", result.Message);
        }
    }

    [Fact]
    public void HsWhileCrossingWithNoTaxiRoute_IsTakenOnTrustAndHolds()
    {
        if (RollingWithNoTaxiRoute(AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Leader, "CROSS 1L 1R");
        int heldAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is HoldingShortPhase, StageBudgetSeconds, null);
        Assert.True(heldAt >= 0, $"never held at a bar: {follower.Phases?.CurrentPhase?.Name}");
        AssertSent(ground, Follower, "CROSS 1L");
        int crossingAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is CrossingRunwayPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(crossingAt >= 0, $"never crossed 1L: {follower.Phases?.CurrentPhase?.Name}");
        AssertSent(ground, Follower, "HS 1R");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Theory]
    [InlineData("HS 9", false)]
    [InlineData("HS 28R", true)]
    [InlineData("HS 1R", true)]
    public void HsWhileCrossingOnAStaleRoute_IsTakenForAnyRunwayOfTheAirport(string holdShort, bool taken)
    {
        if (CrossingOneLeftOnAStaleRoute() is not { } staged)
        {
            return;
        }

        CommandResult result = staged.Ground.Engine.SendCommand(Follower, holdShort);
        Output.WriteLine($"{holdShort} -> {result.Success} {result.Message}");
        Assert.Equal(taken, result.Success);
    }

    private (SfoGround Ground, AircraftState Follower, string Runway)? StageGiven(Given given, AutoCrossRunwayMode mode)
    {
        (SfoGround Ground, AircraftState Follower)? staged = given switch
        {
            Given.TaxiBeforeTheFollow => RollingOnItsTaxi(mode),
            Given.RollingFollow => RollingUpToOneLeft(firmStopMakesTheLine: true),
            Given.AtRestWithNoRoute => AtRestWithNoRoute(),
            Given.CrossingOnAStaleRoute => CrossingOneLeftOnAStaleRoute(),
            Given.HeldFollow or Given.QueuedFollow => HeldBehindTheLead(),
            _ => throw new InvalidOperationException($"no staging for {given}"),
        };
        if (staged is not { } at)
        {
            return null;
        }

        string runway = given is Given.QueuedFollow or Given.CrossingOnAStaleRoute ? "1R" : "1L";
        if (given == Given.TaxiBeforeTheFollow)
        {
            AssertSent(at.Ground, Follower, $"{TaxiToOneLeftBar} HS 1L");
            AssertSent(at.Ground, Follower, $"FOLLOWG {Leader}");
        }
        else
        {
            AssertSent(at.Ground, Follower, $"HS {runway}");
        }

        SetMode(at.Ground, mode, []);
        if ((given is Given.TaxiBeforeTheFollow or Given.AtRestWithNoRoute) && (mode == AutoCrossRunwayMode.Off))
        {
            AssertSent(at.Ground, Leader, "CROSS 1L 1R");
        }

        if (given == Given.QueuedFollow)
        {
            AssertSent(at.Ground, Follower, "CROSS 1L");
        }

        if (runway == "1R")
        {
            int offAt = SfoGroundHarness.TickUntil(
                at.Ground.Engine,
                () => at.Follower.Phases?.CurrentPhase is FollowingPhase,
                CrossBudgetSeconds,
                null
            );
            Assert.True(offAt >= 0, $"never followed on past 1L: {at.Follower.Phases?.CurrentPhase?.Name}");
        }

        return (at.Ground, at.Follower, runway);
    }

    /// <summary>The follower taken off its follow by a HOLD short of every runway, at rest with no taxi route.</summary>
    private (SfoGround Ground, AircraftState Follower)? AtRestWithNoRoute()
    {
        if (RollingWithNoTaxiRoute(AutoCrossRunwayMode.All) is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Follower, "HOLD");
        TickToTheEndOfTheFollow(staged.Ground, staged.Follower);
        Assert.Null(staged.Follower.Ground.AssignedTaxiRoute);
        return staged;
    }

    private (SfoGround Ground, AircraftState Follower) Apply(Next next, SfoGround ground, AircraftState follower, string runway)
    {
        bool rolling = follower.Phases?.CurrentPhase is FollowingPhase;
        switch (next)
        {
            case Next.Hold:
                HoldThenFollow(ground, follower);
                break;
            case Next.LeadGone:
                ChangeLead(ground, follower);
                break;
            case Next.SecondFollow:
                AssertSent(ground, Follower, $"FOLLOWG {Leader}");
                break;
            case Next.Snapshot:
                return Restored(ground);
            case Next.Cross:
                AssertSent(ground, Follower, $"CROSS {runway}");
                break;
            case Next.ResumeAcross:
                TickToHoldAt(ground, follower, runway);
                AssertSent(ground, Follower, $"RES CROSS {runway}");
                break;
            case Next.Taxi:
                AssertSent(ground, Follower, $"TAXI {WayOn(ground, follower, runway)} RWY 28L");
                Assert.Empty(follower.Ground.RunwayHoldShorts);
                if (rolling)
                {
                    AssertSent(ground, Follower, $"FOLLOWG {Leader}");
                }

                break;
            default:
                throw new InvalidOperationException($"no staging for {next}");
        }

        return (ground, follower);
    }

    private (SfoGround Ground, AircraftState Follower) Restored(SfoGround ground)
    {
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restored = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off));
        restored.Engine.RestoreFromSnapshot(snapshot);
        return (restored, Assert.IsType<AircraftState>(restored.Engine.FindAircraft(Follower)));
    }

    /// <summary>The taxiways from where the follower stands to 28L across <paramref name="runway"/>.</summary>
    private static string WayOn(SfoGround ground, AircraftState follower, string runway) =>
        (runway == "1R") ? "F"
        : SfoGroundHarness.DistanceToTaxiwayFt(ground.Layout, "F1", follower.Position) < OnTaxiwayFt ? "F1 F"
        : "A F1 F";

    private const double OnTaxiwayFt = 20.0;

    /// <summary>HOLD ends the follow, and once it has ended the follower is told to follow the same leader again.</summary>
    private void HoldThenFollow(SfoGround ground, AircraftState follower)
    {
        AssertSent(ground, Follower, "HOLD");
        TickToTheEndOfTheFollow(ground, follower);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
    }

    private static void TickToTheEndOfTheFollow(SfoGround ground, AircraftState follower)
    {
        int endedAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is HoldingInPositionPhase or HoldingShortPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(endedAt >= 0, $"the follow never ended: {follower.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>
    /// Deletes the leader, waits for the follow to end where one is under way, and follows another: one where the first was when it was
    /// ahead on F, else one that starts where the first started.
    /// </summary>
    private void ChangeLead(SfoGround ground, AircraftState follower)
    {
        LatLon last = Assert.IsType<AircraftState>(ground.Engine.FindAircraft(Leader)).Position;
        ground.Engine.World.RemoveAircraft(Leader);
        TickToTheEndOfTheFollow(ground, follower);
        if (ground.Layout.FindNearestNodeOnTaxiway(last, "F", OnTaxiwayFt * 10.0) is { } onF)
        {
            var toward = new TrueHeading(GeoMath.BearingTo(follower.Position, onF.Position));
            SfoGroundHarness.SpawnAt(ground, SecondLeader, Type, (onF, toward), new HoldingInPositionPhase());
            AssertSent(ground, SecondLeader, "TAXI F RWY 28L");
        }
        else
        {
            SpawnSecondLeader(ground);
        }

        AssertSent(ground, Follower, $"FOLLOWG {SecondLeader}");
    }
}
