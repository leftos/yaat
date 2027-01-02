using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Whom a waiting aircraft waits on, through the give-way orders the tick's snapshot shows.</summary>
public class GroundWaitGraphTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";

    [Fact]
    public void Reach_FollowsAGiveWayHold()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.Ground.Hold = HoldDirective.GiveWay(Departure);

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }

    [Fact]
    public void Reach_FollowsAGiveWayStillInItsReactionDelay()
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, []);
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        LatLon At(string a, string b) => GroundNodeOf(layout.FindIntersectionNode(a, b), $"{a}/{b} intersection").Position;
        AircraftState asker = HoldingOnTheTaxiway(engine, layout, Arrival, At("W", "B"), At("U", "W"));
        HoldingOnTheTaxiway(engine, layout, Departure, At("T", "S1"), At("U", "T"));
        engine.Scenario!.CommandRunDelayMinSeconds = 10;
        engine.Scenario.CommandRunDelayMaxSeconds = 10;
        CommandResult taxi = engine.SendCommand(Arrival, $"TAXI W U TE @29 GIVEWAY {Departure}");
        Assert.True(taxi.Success, taxi.Message);
        Assert.True(Assert.Single(asker.DeferredDispatches).IsReactionDelay);

        var direct = new HashSet<string>(StringComparer.Ordinal) { Arrival };
        Assert.Contains(Departure, new GroundWaitGraph().Reach(direct, engine.World.GetSnapshot()));
        var probe = new RuleProbe(engine, TestAiPositions.OakGround(zoa));
        AircraftPicture row = Assert.Single(PictureBuilder.Build(probe.Scope([asker], 1000), new DeparturePosition()).Aircraft);
        Assert.Equal(new PendingOrder(OrderKind.Taxi, Departure, FromAi: false), Assert.Single(row.Told));

        AiTestFixture.TickUntil(engine, Arrival, ac => ac.DeferredDispatches.Count == 0, 30);

        Assert.Contains(Departure, new GroundWaitGraph().Reach(direct, engine.World.GetSnapshot()));
        row = Assert.Single(PictureBuilder.Build(probe.Scope([asker], 1000), new DeparturePosition()).Aircraft);
        Assert.Contains(new HeldUp(Departure, HoldCause.ToldToGiveWay), row.HeldUpBy);
    }

    /// <summary>
    /// Which aircraft a deferral makes its aircraft wait for now, and what kind of order the picture tells of it. The deferral is made as
    /// the dispatcher makes it: behind a give-way condition, behind a leading WAIT, else the pilot's reaction delay.
    /// </summary>
    [Theory]
    [InlineData("BEHIND SWA200 TAXI W", "SWA200", OrderKind.Taxi)]
    [InlineData("TAXI W GIVEWAY SWA200", "SWA200", OrderKind.Taxi)]
    [InlineData("CT 121.7; GIVEWAY SWA200 TAXI A C", "SWA200", OrderKind.Taxi)]
    [InlineData("AT SUNOL GIVEWAY SWA200", null, OrderKind.Other)]
    [InlineData("TAXI W; GIVEWAY SWA200", null, OrderKind.Taxi)]
    [InlineData("WAIT 60 GIVEWAY SWA200", null, OrderKind.Other)]
    [InlineData("WAIT 60 BEHIND SWA200 TAXI W", null, OrderKind.Taxi)]
    [InlineData("BEHIND SWA200 TAXI W GIVEWAY DAL300", "SWA200", OrderKind.Taxi)]
    [InlineData(null, null, OrderKind.Other)]
    public void DeferredOrder_WaitsForWhatItsApplyingBlockNames(string? typed, string? waitedFor, OrderKind kind)
    {
        TestVnasData.EnsureInitialized();
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.DeferredDispatches.Add(DeferralOf(typed));

        HashSet<string> reached = new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]);

        Assert.Equal(waitedFor is null ? [Arrival] : [Arrival, waitedFor], reached.Order(StringComparer.Ordinal));
        Assert.Equal(new PendingOrder(kind, waitedFor, FromAi: false), Assert.Single(PictureBuilder.SurfaceRowOf(waiter, null).Told));
    }

    private static DeferredDispatch DeferralOf(string? typed)
    {
        if (typed is null)
        {
            return new DeferredDispatch(5.0, new CompoundCommand([])) { IsReactionDelay = true };
        }

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(typed);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CompoundCommand whole = parsed.Value!;
        if (CommandDispatcher.StripDeferralGateBlocks(whole) is not { } payload)
        {
            return new DeferredDispatch(5.0, whole) { IsReactionDelay = true };
        }

        return (whole.Blocks[0].Condition is GiveWayCondition behind)
            ? new DeferredDispatch(new CompoundCommand(payload), behind.TargetCallsign)
            : new DeferredDispatch(60.0, new CompoundCommand(payload));
    }

    /// <summary>The ground conflict detector may stop an aircraft for another and give it no yield label.</summary>
    [Fact]
    public void YieldTargetsOf_NamesTheBlockerOfAnUnlabelledStandingAircraft_NotOfARollingOne()
    {
        var standing = new AircraftState
        {
            Callsign = Arrival,
            AircraftType = "B738",
            IsOnGround = true,
        };
        standing.Ground.WaitBlockersLastPass = [Departure];
        var rolling = new AircraftState
        {
            Callsign = "SWA300",
            AircraftType = "B738",
            IsOnGround = true,
            IndicatedAirspeed = 10,
        };
        rolling.Ground.WaitBlockersLastPass = [Departure];

        Assert.Equal([Departure], GroundWaitGraph.YieldTargetsOf(Arrival, [standing, rolling]));
        Assert.Empty(GroundWaitGraph.YieldTargetsOf("SWA300", [standing, rolling]));
    }

    [Fact]
    public void Reach_FollowsADeferredGiveWay()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), Departure));

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }
}
