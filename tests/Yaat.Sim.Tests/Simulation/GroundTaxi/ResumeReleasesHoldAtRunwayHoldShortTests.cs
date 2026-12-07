using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// RES given to an aircraft holding short of a runway crossing releases a HOLD given there, as it does for a taxiing
/// aircraft: the crossing clearance is satisfied and the aircraft moves on (YAAT-2123). Staged on SFO's taxiway F at the
/// 01L/19R crossing — a B738 cleared <c>TAXI F 28L</c> with auto-cross off stops at that crossing's hold short, the
/// aircraft of the issue that got HOLD at t=1806 and RES at t=1915 and never moved again.
/// </summary>
public class ResumeReleasesHoldAtRunwayHoldShortTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL512";
    private const string AircraftType = "B738";
    private const string TaxiCommand = "TAXI F 28L";

    /// <summary>Ticks allowed to reach the crossing's hold short and come to rest there.</summary>
    private const int ReachBudgetSeconds = 300;

    /// <summary>Ticks allowed for the aircraft to start moving once released.</summary>
    private const int MoveBudgetSeconds = 60;

    /// <summary>Ticks allowed to stage an aircraft at its hold short (spot 3 to the 1R bar is a long taxi).</summary>
    private const int StageBudgetSeconds = 600;

    /// <summary>The lead aircraft the armed-follow and give-way cases name.</summary>
    private const string Lead = "UAL900";

    /// <summary>The follower's clearance to the 1R bar: across 1L, held short of 1R.</summary>
    private const string ArmedFollowTaxi = "TAXI A F1 F RWY 28L CROSS 1L HS 1R";

    /// <summary>The explicit taxiway hold-short clearance from the B pose: held at T, the route running on to A.</summary>
    private const string ExplicitHoldShortTaxi = "TAXI B HS T A";

    /// <summary>
    /// HOLD given while holding short of the crossing, then RES: the release clears the hold directive, and the crossing
    /// proceeds. Red before the fix with the hold directive still <see cref="HoldKind.HoldPosition"/> and the aircraft at rest.
    /// </summary>
    [Fact]
    public void Res_AfterHoldAtTheRunwayCrossingHoldShort_ReleasesTheHoldAndMoves()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        AircraftState aircraft = StageHeldShortAtTheCrossing(ground, crossing);

        CommandResult hold = ground.Engine.SendCommand(Callsign, "HOLD");
        output.WriteLine($"HOLD: {hold.Success} — {hold.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(hold.Success, $"HOLD was refused: {hold.Message}");
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);

        CommandResult res = ground.Engine.SendCommand(Callsign, "RES");
        output.WriteLine($"RES: {res.Success} — {res.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(res.Success, $"RES was refused: {res.Message}");
        Assert.Null(aircraft.Ground.Hold);
        AssertReleasedAndMoving(ground, aircraft);
    }

    /// <summary>
    /// The same hold short with no HOLD given: RES releases the crossing and the aircraft moves on. Characterization — green
    /// before and after the fix.
    /// </summary>
    [Fact]
    public void Res_AtTheRunwayCrossingHoldShortWithNoHold_ReleasesAndMoves()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        AircraftState aircraft = StageHeldShortAtTheCrossing(ground, crossing);

        CommandResult res = ground.Engine.SendCommand(Callsign, "RES");
        output.WriteLine($"RES with no HOLD given: {res.Success} — {res.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(res.Success, $"RES was refused: {res.Message}");
        AssertReleasedAndMoving(ground, aircraft);
    }

    /// <summary>
    /// HOLD given while holding short of an explicit taxiway hold short, then RES: the release clears the hold directive and the
    /// aircraft moves on toward its destination.
    /// </summary>
    [Fact]
    public void Res_AfterHoldAtAnExplicitTaxiwayHoldShort_ReleasesTheHoldAndMoves()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState aircraft = StageHeldShortOfTaxiwayT(ground);
        CommandResult hold = ground.Engine.SendCommand(Callsign, "HOLD");
        Assert.True(hold.Success, $"HOLD was refused: {hold.Message}");
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);

        CommandResult res = ground.Engine.SendCommand(Callsign, "RES");
        output.WriteLine($"explicit hold short: RES {res.Success} — {res.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(res.Success, $"RES was refused: {res.Message}");
        Assert.Null(aircraft.Ground.Hold);
        AssertReleasedAndMoving(ground, aircraft);
    }

    /// <summary>
    /// A follow armed behind the runway hold short with a HOLD given at it: RES naming the held runway is a crossing clearance
    /// that releases the bar the way CROSS does, and it must clear the HOLD too or the crossing starts at rest and never moves.
    /// </summary>
    [Fact]
    public void ResAcrossArmedFollowAtTheRunwayHoldShort_ReleasesTheHoldAndMoves()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState aircraft = StageArmedFollowAtOneRight(ground);
        CommandResult hold = ground.Engine.SendCommand(Callsign, "HOLD");
        Assert.True(hold.Success, $"HOLD was refused: {hold.Message}");
        CommandResult follow = ground.Engine.SendCommand(Callsign, $"FOLLOWG {Lead}");
        Assert.True(follow.Success, $"FOLLOWG was refused: {follow.Message}");
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);

        CommandResult res = ground.Engine.SendCommand(Callsign, "RES CROSS 1R");
        output.WriteLine($"armed follow: RES CROSS 1R {res.Success} — {res.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(res.Success, $"RES CROSS 1R was refused: {res.Message}");
        Assert.Null(aircraft.Ground.Hold);
        AssertReleasedAndMoving(ground, aircraft);
    }

    /// <summary>
    /// A GIVEWAY standing at the hold short is left alone by RES: the release is a HOLD's, and a give-way carries on until the
    /// traffic it names has passed.
    /// </summary>
    [Fact]
    public void Res_WithAGiveWayStandingAtTheHoldShort_KeepsTheGiveWay()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Lead, AircraftType, "1");
        AircraftState aircraft = StageHeldShortOfTaxiwayT(ground);
        Assert.True(ground.Engine.SendCommand(Callsign, "HOLD").Success);
        CommandResult giveWay = ground.Engine.SendCommand(Callsign, $"GIVEWAY {Lead}");
        Assert.True(giveWay.Success, $"GIVEWAY was refused: {giveWay.Message}");
        Assert.Equal(HoldKind.GiveWay, aircraft.Ground.Hold?.Kind);

        CommandResult res = ground.Engine.SendCommand(Callsign, "RES");
        output.WriteLine($"give-way standing: RES {res.Success} — {res.Message}; directive {Describe(aircraft.Ground.Hold)}");
        Assert.True(res.Success, $"RES was refused: {res.Message}");
        Assert.Equal(HoldKind.GiveWay, aircraft.Ground.Hold?.Kind);
        Assert.Equal(Lead, aircraft.Ground.Hold?.YieldTarget);
    }

    /// <summary>
    /// Spawns the aircraft on SFO taxiway B westbound toward T (the pose the hold-short annotator tests use), clears it
    /// <see cref="ExplicitHoldShortTaxi"/>, and ticks until it is at rest in the explicit hold short of T. The clearance runs on
    /// to A so the route does not end at T: measured <c>TAXI B HS T A</c> holds at T at t+28 with
    /// <see cref="HoldShortPoint.EndsNoDestinationRoute"/> false, where <c>TAXI B HS T</c> ends its route at T and refuses the RES.
    /// </summary>
    private AircraftState StageHeldShortOfTaxiwayT(SfoGround ground)
    {
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Callsign,
            AircraftType,
            (VirtualNode.Create(37.62162293056421, -122.38495164701898), new TrueHeading(117.95751231891961)),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = ground.Engine.SendCommand(Callsign, ExplicitHoldShortTaxi);
        Assert.True(taxi.Success, $"'{ExplicitHoldShortTaxi}' was refused: {taxi.Message}");
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.ExplicitHoldShort },
            StageBudgetSeconds,
            eachSecond: null
        );
        Assert.True(heldAt > 0, $"{Callsign} never reached the hold short of T: {aircraft.Phases?.CurrentPhase?.Name}");
        int restedAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.GroundSpeed < SfoGroundHarness.StationarySpeedKts,
            MoveBudgetSeconds,
            eachSecond: null
        );
        output.WriteLine($"{Callsign} held short of T at t+{heldAt}s, at rest at t+{restedAt}s: {aircraft.GroundSpeed:F1} kt");
        Assert.True(restedAt > 0, $"{Callsign} never came to rest at the hold short of T: {aircraft.GroundSpeed:F1} kt");
        return aircraft;
    }

    /// <summary>
    /// Stages the follower at spot 3 cleared <see cref="ArmedFollowTaxi"/> and ticks it to the 1R bar, with the lead spawned at
    /// spot 1 and cleared <c>TAXI A L F 28L</c> to follow.
    /// </summary>
    private AircraftState StageArmedFollowAtOneRight(SfoGround ground)
    {
        SfoGroundHarness.SpawnAtSpot(ground, Lead, AircraftType, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Callsign, AircraftType, "3");
        CommandResult taxi = ground.Engine.SendCommand(Callsign, ArmedFollowTaxi);
        Assert.True(taxi.Success, $"'{ArmedFollowTaxi}' was refused: {taxi.Message}");
        ground.Engine.TickOneSecond();
        CommandResult leadTaxi = ground.Engine.SendCommand(Lead, "TAXI A L F 28L");
        Assert.True(leadTaxi.Success, $"the lead's taxi was refused: {leadTaxi.Message}");
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (follower.Phases?.CurrentPhase is HoldingShortPhase hold) && SfoGroundHarness.HoldShortMatches(hold.HoldShort, "1R"),
            StageBudgetSeconds,
            eachSecond: null
        );
        Assert.True(heldAt > 0, $"{Callsign} never held short of 1R: {follower.Phases?.CurrentPhase?.Name}");
        output.WriteLine($"{Callsign} held short of 1R at t+{heldAt}s: {follower.GroundSpeed:F1} kt");
        return follower;
    }

    /// <summary>
    /// Spawns the aircraft at the crossing's approach node, sends <see cref="TaxiCommand"/>, and ticks until it is at rest in
    /// <see cref="HoldingShortPhase"/> for the crossing of <see cref="SfoGroundHarness.CrossingRunway"/>.
    /// </summary>
    private AircraftState StageHeldShortAtTheCrossing(SfoGround ground, SfoCrossing crossing)
    {
        var heading = new TrueHeading(GeoMath.BearingTo(crossing.ApproachNode.Position, crossing.ApproachBar.Position));
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Callsign,
            AircraftType,
            (crossing.ApproachNode, heading),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = ground.Engine.SendCommand(Callsign, TaxiCommand);
        Assert.True(taxi.Success, $"'{TaxiCommand}' was refused: {taxi.Message}");

        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing },
            ReachBudgetSeconds,
            eachSecond: null
        );
        int restedAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.GroundSpeed < SfoGroundHarness.StationarySpeedKts,
            ReachBudgetSeconds,
            eachSecond: null
        );
        output.WriteLine(
            $"{Callsign} held short of {SfoGroundHarness.CrossingRunway} at t+{heldAt}s, at rest at t+{restedAt}s: "
                + $"{aircraft.GroundSpeed:F1} kt in {aircraft.Phases?.CurrentPhase?.Name}"
        );
        Assert.True(heldAt > 0, $"{Callsign} never reached the {SfoGroundHarness.CrossingRunway} crossing hold short");
        Assert.True(restedAt > 0, $"{Callsign} never came to rest at the crossing hold short: {aircraft.GroundSpeed:F1} kt");
        HoldingShortPhase held = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldShortReason.RunwayCrossing, held.HoldShort.Reason);
        return aircraft;
    }

    /// <summary>
    /// Ticks until the aircraft is moving faster than <see cref="SfoGroundHarness.StationarySpeedKts"/> and asserts the hold
    /// directive is gone: a release that leaves the aircraft held at rest is the bug.
    /// </summary>
    private void AssertReleasedAndMoving(SfoGround ground, AircraftState aircraft)
    {
        int movedAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.GroundSpeed > SfoGroundHarness.StationarySpeedKts,
            MoveBudgetSeconds,
            eachSecond: null
        );
        output.WriteLine(
            $"moved at t+{movedAt}s: {aircraft.GroundSpeed:F1} kt in {aircraft.Phases?.CurrentPhase?.Name}, "
                + $"directive {Describe(aircraft.Ground.Hold)}"
        );
        Assert.Null(aircraft.Ground.Hold);
        Assert.True(
            movedAt > 0,
            $"{Callsign} never moved within {MoveBudgetSeconds}s of RES: {aircraft.GroundSpeed:F1} kt in "
                + $"{aircraft.Phases?.CurrentPhase?.Name}, directive {Describe(aircraft.Ground.Hold)}"
        );
    }

    private static string Describe(HoldDirective? hold) => hold?.Kind.ToString() ?? "none";
}
