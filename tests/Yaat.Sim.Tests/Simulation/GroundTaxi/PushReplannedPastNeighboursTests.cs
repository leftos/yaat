using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A push to a spot is judged over its whole path, however far from its stand: past an aircraft parked at its stand it is
/// flown another way, passes it close when no way keeps the usual floor, or is refused naming it; past one holding after its
/// own push, on the spot itself included, it is accepted, names it and waits. A push onto a taxiway moved to another stop on
/// it, to clear a parked aircraft, still faces the way it was told, and its answer says when it ends facing another way.
/// Real SFO stands, spots and taxiways, B738s.
/// </summary>
public class PushReplannedPastNeighboursTests(ITestOutputHelper output)
{
    private const string Type = "B738";
    private const string Pusher = "UAL462";
    private const string Other = "UAL300";
    private const string Holder = "UAL302";

    /// <summary>Well past the longest of these pushes that completes.</summary>
    private const int BudgetSeconds = 600;

    private const double UsualFloorFt = GroundOutlineSweep.WingtipBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;
    private const double TightFloorFt = TugMovePlanner.TightPassBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>The usual path passes an aircraft at a stand over 400 ft from the start inside the floor, and another path does not.</summary>
    [Theory]
    [InlineData("E10U", "6A", "E7")]
    [InlineData("D9", "5A", "D3")]
    public void PastAParkedAircraftFarFromTheStart_AnotherPathIsFlown_AndNothingIsNoted(string stand, string spot, string parkedStand)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, stand, parkedStand);
        TugPlan usual = UsualPlan(ground, stand, spot);
        double usualFt = ClosestFt(usual, pusher, parked);
        output.WriteLine($"{stand} to {spot}: the usual path passes {usualFt:F1} ft from {parkedStand}");
        Assert.InRange(usualFt, TugMovePlanner.TightPassBufferFt, UsualFloorFt - 1.0);

        CommandResult push = Send(ground, $"PUSH ${spot}");
        Assert.True(push.Success, push.Message);
        Assert.DoesNotContain(Other, push.Message);
        Assert.DoesNotContain("passes close", push.Message);

        double closestFt = FlyToTheEnd(ground, pusher, parked);
        Assert.True(closestFt >= UsualFloorFt, $"came {closestFt:F1} ft from {Other}");
    }

    [Fact]
    public void PastAParkedAircraftFarFromTheStart_WithNoPathAtTheUsualFloor_PassesItClose()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, "D8", "D14");
        CommandResult push = Send(ground, "PUSH $6B");
        Assert.True(push.Success, push.Message);
        Assert.Contains("(passes close to UAL300 at D14)", push.Message);
        Assert.DoesNotContain("holds short", push.Message);
        AssertPilotNamesNoOther(pusher, push, "PUSH $6B");

        double closestFt = FlyToTheEnd(ground, pusher, parked);
        Assert.InRange(closestFt, TightFloorFt, UsualFloorFt - 1.0);
    }

    [Fact]
    public void PastAParkedAircraftFarFromTheStart_WithNoPathAtEitherFloor_IsRefusedNamingIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground, "D10", "D2");
        CommandResult push = Send(ground, "PUSH $5A");
        Assert.False(push.Success, push.Message);
        Assert.Contains("would swing into UAL300 at D2", push.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>The other aircraft stands in the alley after a bare push, or on spot 5A itself: the push waits short of it either way.</summary>
    [Theory]
    [InlineData("D2", "D4", "PUSH")]
    [InlineData("D4", "D3", "PUSH $5A")]
    public void PastAnAircraftHoldingAfterItsPush_NamesIt_WaitsAndCompletesOnceItTaxies(string stand, string otherStand, string otherPush)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground, stand, otherStand);
        CommandResult first = ground.Engine.SendCommand(Other, otherPush);
        Assert.True(first.Success, first.Message);
        TickUntil(ground, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);
        double apartFt = GeoMath.DistanceNm(pusher.Position, holder.Position) * GeoMath.FeetPerNm;
        Assert.True(apartFt <= TugParkedNeighbours.RangeFt, $"test setup: {Other} holds {apartFt:F0} ft from the start");

        LatLon start = pusher.Position;
        CommandResult push = Send(ground, "PUSH $5A");
        Assert.True(push.Success, push.Message);
        Assert.Contains("(waits at the gate for UAL300)", push.Message);
        AssertPilotNamesNoOther(pusher, push, "PUSH $5A");

        TickUntil(ground, () => (pusher.Ground.AutoYieldTarget == Other) && (pusher.GroundSpeed < 0.1));
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Equal(Other, pusher.Ground.AutoYieldTarget);
        double movedFt = GeoMath.DistanceNm(start, pusher.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt < 0.1, $"left the stand by {movedFt:F1} ft while it waits");

        CommandResult taxi = ground.Engine.SendCommand(Other, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        TickUntil(ground, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>An aircraft parked in the way decides before one holding there: the push is refused naming the parked one.</summary>
    [Fact]
    public void PastAHoldingAndAParkedAircraft_WithNoWayPastTheParkedOne_IsRefusedNamingIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground, "D10", "D2");
        AircraftState holder = SfoGroundHarness.SpawnParked(ground, "UAL301", Type, "D4");
        CommandResult first = ground.Engine.SendCommand(holder.Callsign, "PUSH $5A");
        Assert.True(first.Success, first.Message);
        TickUntil(ground, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase);

        CommandResult push = Send(ground, "PUSH $5A");
        Assert.False(push.Success, push.Message);
        Assert.Contains("would swing into UAL300 at D2", push.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Moved to another stop on C, a push facing T421 ends with its nose toward their junction: facing one way along C from
    /// SIG4 and the other from 42-2, the stops lying on either side of it.
    /// </summary>
    [Theory]
    [InlineData("SIG4", "SIG6", 299.0)]
    [InlineData("42-2", "42-1", 118.0)]
    public void ReplannedPushFacingATaxiway_EndsFacingTheJunction(string stand, string parkedStand, double noseTrueDeg)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, stand, parkedStand);
        CommandResult push = Send(ground, "PUSH C T421");
        Assert.True(push.Success, push.Message);
        double closestFt = FlyToTheEnd(ground, pusher, parked);
        Assert.True(closestFt >= TightFloorFt, $"came {closestFt:F1} ft from {Other}");

        GroundNode junction = ground
            .Layout.Nodes.Values.Where(n => n.Edges.Any(e => e.MatchesTaxiway("C")) && n.Edges.Any(e => e.MatchesTaxiway("T421")))
            .MinBy(n => GeoMath.DistanceNm(n.Position, pusher.Position))!;
        double offDeg = pusher.TrueHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(pusher.Position, junction.Position)));
        double junctionFt = GeoMath.DistanceNm(pusher.Position, junction.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"ended heading {pusher.TrueHeading.Degrees:F0}, {offDeg:F0} off the junction {junctionFt:F0} ft away");
        Assert.True(offDeg < 90.0, $"the nose is {offDeg:F0} degrees off the junction");
        Assert.InRange(pusher.TrueHeading.Degrees, noseTrueDeg - 2.0, noseTrueDeg + 2.0);
    }

    /// <summary>Off F11 the usual push onto T7A leaves the nose south; the stop that clears F10 leaves it north, and the answer says so.</summary>
    [Fact]
    public void ReplannedPush_EndingTheOtherWayRound_SaysSo_ThePilotDoesNot()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground, "F11", "F10");
        CommandResult push = Send(ground, "PUSH T7A");
        Assert.True(push.Success, push.Message);
        Assert.EndsWith(" (ends facing north, not south, to clear UAL300 at F10)", push.Message);
        AssertPilotNamesNoOther(pusher, push, "PUSH T7A");
    }

    /// <summary>
    /// A bare push onto M2 moved to another stop on it to clear the same stand: off 2-1 the nose ends 76 degrees off the usual
    /// push's, which the answer says; off 2-1B it ends 24 degrees off, which it does not.
    /// </summary>
    [Theory]
    [InlineData("2-1", 75.6, " (ends facing north, not west, to clear UAL300 at 2-1A)")]
    [InlineData("2-1B", 23.6, null)]
    public void ReplannedBarePush_TurningTheNose_SaysSoFrom45Degrees(string stand, double turnDeg, string? note)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, stand, "2-1A");
        GroundNode exit = Assert.IsType<GroundNode>(ground.Layout.FindExitByTaxiway(pusher.Position, "M2"));
        TugRequest alone = Request(ground, stand, TugGoal.StraightBackTo(exit, "M2"));
        TugPlan usual = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, alone, out _));
        TugPlan moved = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, Past(alone, pusher, parked), out _));
        Assert.Equal(turnDeg, TugMovePlanner.AbsDiffDeg(moved.End.NoseTrueDeg, usual.End.NoseTrueDeg), 0.5);

        CommandResult push = Send(ground, "PUSH M2");
        Assert.True(push.Success, push.Message);
        Assert.Equal(note is not null, push.Message!.Contains("ends facing", StringComparison.Ordinal));
        Assert.EndsWith(note ?? string.Empty, push.Message);
        AssertPilotNamesNoOther(pusher, push, "PUSH M2");
    }

    /// <summary>
    /// Off G6 the stop on A that clears G10 faces the usual way, so nothing is said of it; the tow is as long as the usual
    /// one's note is for, so that note stays.
    /// </summary>
    [Fact]
    public void ReplannedPush_EndingTheSameWay_NotesOnlyTheLongPush()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground, "G6", "G10");
        CommandResult push = Send(ground, "PUSH A T8");
        Assert.True(push.Success, push.Message);
        Assert.Contains("long push)", push.Message);
        Assert.DoesNotContain("ends facing", push.Message);
        Assert.DoesNotContain(Other, push.Message);
        AssertPilotNamesNoOther(pusher, push, "PUSH A T8");
    }

    /// <summary>
    /// The widest way past the aircraft tows some 11,200 ft; one within the limit keeps the usual floor too, and is flown.
    /// </summary>
    [Theory]
    [InlineData("B4", "A13R", 3379.6, 4198.56)]
    [InlineData("B4", "A13V", 3379.6, 4198.56)]
    [InlineData("B4", "A14T", 3379.6, 4198.56)]
    [InlineData("B5S", "A13R", 3404.0, 4188.89)]
    [InlineData("B5S", "A13V", 3404.0, 4188.89)]
    [InlineData("B5S", "A14T", 3404.0, 4188.89)]
    public void PastAParkedAircraft_AMuchLongerWayRoundIsPassedOver_ForOneWithinTheLimit(
        string stand,
        string parkedStand,
        double usualFt,
        double plannedFt
    )
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugPlan usual = UsualPlan(ground, stand, "2");
        TugPlan plan = Assert.IsType<TugPlan>(PlanPast(ground, stand, "2", parkedStand).Plan);
        Assert.Equal(usualFt, TowFt(usual), 10.0);
        Assert.Equal(plannedFt, TowFt(plan), 10.0);
        Assert.Empty(plan.TightPasses);
        Assert.DoesNotContain(plan.Warnings, w => w is TugPassesCloseWarning or TugPassesNeighbourWarning);
    }

    /// <summary>
    /// With A10 taken as well, only the way of some 11,200 ft keeps the usual floor: the usual path is flown close past A13V,
    /// and with A14T in its place, which it would come too close to even so, the push is refused.
    /// </summary>
    [Theory]
    [InlineData("A13V", true)]
    [InlineData("A14T", false)]
    public void PastParkedAircraft_WithOnlyAMuchLongerWayRound_PassesCloseOrIsRefused(string parkedStand, bool passes)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, "B4", parkedStand);
        AircraftState second = SfoGroundHarness.SpawnParked(ground, "UAL301", Type, "A10");
        second.Ground.ParkingSpot = "A10";
        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, Past(SpotRequest(ground, "B4", "2"), pusher, parked, second), out string refusal);
        CommandResult push = Send(ground, "PUSH $2");
        Assert.Equal(passes, push.Success);
        if (passes)
        {
            Assert.Equal(UsualPlan(ground, "B4", "2").Moves.Select(m => m.Move), Assert.IsType<TugPlan>(plan).Moves.Select(m => m.Move));
            Assert.Contains($"(passes close to UAL300 at {parkedStand})", push.Message);
        }
        else
        {
            Assert.Null(plan);
            Assert.Contains($"would swing into UAL300 at {parkedStand}", refusal);
            Assert.Contains($"would swing into UAL300 at {parkedStand}", push.Message);
        }
    }

    /// <summary>A way round within the limit is still taken, and keeps the usual floor.</summary>
    [Fact]
    public void PastAParkedAircraft_WithAWayRoundWithinTheLimit_TakesItAtTheUsualFloor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugPlan usual = UsualPlan(ground, "D9", "5A");
        TugPlan plan = Assert.IsType<TugPlan>(PlanPast(ground, "D9", "5A", "D3").Plan);
        output.WriteLine($"usual {TowFt(usual):F0} ft, planned {TowFt(plan):F0} ft");
        Assert.InRange(TowFt(usual), 1018.0, 1038.0);
        Assert.InRange(TowFt(plan), 1045.0, 1065.0);
        Assert.Empty(plan.TightPasses);
    }

    /// <summary>
    /// A parked aircraft is planned round, and so is one holding after its push, near the start or far from it; the push waits
    /// for the holding one only when no way clears both. <paramref name="holderFrom"/> is the stand the holding one pushed off,
    /// onto <paramref name="holderSpot"/> or, with none, just clear of it.
    /// </summary>
    [Theory]
    [InlineData("D10", "6A", "D9", null, null, false, false)]
    [InlineData("D15", "7B", "E6", "E4", null, false, false)]
    [InlineData("E10U", "6A", "E7", "D10", "6A", false, true)]
    [InlineData("D8", "6B", "D14", "E7", "6B", true, true)]
    [InlineData("E7", "6B", null, "D15", null, false, false)]
    public void PastParkedAndHoldingAircraft_ClearsBothWhereItCan(
        string stand,
        string spot,
        string? parkedStand,
        string? holderFrom,
        string? holderSpot,
        bool passesClose,
        bool waits
    )
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = SpotRequest(ground, stand, spot);
        List<TugParkedNeighbour> about = [];
        if (parkedStand is not null)
        {
            about.Add(Neighbour(Other, StartOf(ground, parkedStand), parkedStand));
        }

        if (holderFrom is not null)
        {
            TugGoal goal = holderSpot is null ? TugGoal.Clear() : SpotRequest(ground, holderFrom, holderSpot).Goals[0];
            TugPlan held = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, Request(ground, holderFrom, goal), out _));
            about.Add(Neighbour(Holder, held.End, standName: null));
        }

        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, Past(request, about), out string refusal);
        Assert.True(plan is not null, refusal);
        output.WriteLine($"{TowFt(plan):F0} ft, {string.Join("; ", plan.Warnings)}");
        Assert.Equal(passesClose ? [Other] : [], plan.TightPasses);
        Assert.Equal(waits ? [Holder] : [], plan.Warnings.OfType<TugPassesNeighbourWarning>().Select(w => w.Callsign));
        AssertUsualPathFouls(ground, request, about);
    }

    /// <summary>One holding on the stand next to the pusher's is planned round as one parked there is.</summary>
    [Fact]
    public void PastAnAircraftHoldingNearTheStart_TakesTheWayRound()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = SpotRequest(ground, "D10", "6A");
        List<TugParkedNeighbour> about = [Neighbour(Holder, StartOf(ground, "D9"), standName: null)];
        TugPlan plan = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, Past(request, about), out _));
        Assert.Empty(plan.Warnings);
        AssertUsualPathFouls(ground, request, about);
    }

    /// <summary>
    /// No push straight to the last spot clears the aircraft parked far from the start, but a tow through the first spot does,
    /// at the usual floor: it is flown, neither refused nor passed close.
    /// </summary>
    [Theory]
    [InlineData("6", "6A", "D12")]
    [InlineData("6", "7B", "E9")]
    public void Pushm_PastAParkedAircraftFarFromTheStart_TowsThroughThePoint(string through, string spot, string parkedStand)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = Stage(ground, "D9", parkedStand);
        Assert.True(GeoMath.DistanceNm(pusher.Position, parked.Position) * GeoMath.FeetPerNm > TugParkedNeighbours.RangeFt);
        CommandResult push = Send(ground, $"PUSHM ${through} ${spot}");
        Assert.True(push.Success, push.Message);
        Assert.DoesNotContain(Other, push.Message);
        double closestFt = FlyToTheEnd(ground, pusher, parked);
        Assert.True(closestFt >= UsualFloorFt, $"came {closestFt:F1} ft from {Other}");
    }

    /// <summary>A PUSHM may name one point twice: each pass is held to a usual tow of its own, not to the other's.</summary>
    [Fact]
    public void Pushm_NamingOnePointTwice_HoldsEachPassToItsOwnUsualTow()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Request(ground, "G10", Spot(ground, "11"), Spot(ground, "9"), Spot(ground, "11"));
        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, request, out string refusal);
        Assert.True(plan is not null, refusal);
        Assert.Equal(1954.8, TowFt(plan), 10.0);

        var builder = new TugPlanBuilder(ground.Layout, request) { TightPass = false };
        Assert.True(builder.TryPlan(out refusal), refusal);
        output.WriteLine($"usual: {string.Join(", ", builder.UsualTowFt.OrderBy(u => u.Key).Select(u => $"{u.Key} {u.Value:F0} ft"))}");
        Assert.True(builder.UsualTowFt[0] < TowFt(plan) / 2.0, $"the first pass's usual tow is {builder.UsualTowFt[0]:F0} ft");
        Assert.Equal(TowFt(plan), builder.UsualTowFt[2], 1.0);
    }

    /// <summary>
    /// The limit is measured from the push made with nobody about, so the first way found past an aircraft parked beside the
    /// stand is held to it too: the much longer one is passed over for one within it that keeps the usual floor.
    /// </summary>
    [Theory]
    [InlineData("F17", "7A", "F16", 1908.75, 1987.33)]
    [InlineData("F14", "7B", "F12", 1711.75, 1808.35)]
    public void PastAParkedAircraftBesideTheStand_AMuchLongerWayRoundIsPassedOver_ForOneWithinTheLimit(
        string stand,
        string spot,
        string parkedStand,
        double usualFt,
        double plannedFt
    )
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (TugPlan usual, TugPlan? plan, string refusal) = PlanBothWays(ground, stand, parkedStand, Spot(ground, spot));
        Assert.True(plan is not null, refusal);
        Assert.Equal(usualFt, TowFt(usual), 10.0);
        Assert.Equal(plannedFt, TowFt(plan), 10.0);
        Assert.Empty(plan.TightPasses);
        Assert.Empty(plan.Warnings);
    }

    /// <summary>
    /// Off B11 past B15 the usual tow on chord steps is short enough that the way round fits inside the limit: it is planned,
    /// ending at (37.608385,-122.386548) nose 117.9° (owner-accepted flip, YAAT-4083).
    /// </summary>
    [Fact]
    public void PastAParkedAircraftBesideTheStand_WithALongerWayRound_TakesTheWayRound()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (TugPlan _, TugPlan? plan, string refusal) = PlanBothWays(ground, "B11", "B15", Spot(ground, "2"));
        Assert.True(plan is not null, refusal);
        double endOffFt = GeoMath.DistanceNm(plan.End.Position, new LatLon(37.608385, -122.386548)) * GeoMath.FeetPerNm;
        Assert.True(endOffFt <= 1.0, $"the plan ends {endOffFt:F1} ft from the measured end");
        Assert.Equal(117.9, plan.End.NoseTrueDeg, 0.5);
    }

    /// <summary>A bare push onto a taxiway along the stand's lead-in is held to the limit as a push to a spot is.</summary>
    [Fact]
    public void BarePushPastAParkedAircraftBesideTheStand_WithOnlyAMuchLongerWayRound_PassesItClose()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        GroundNode exit = Assert.IsType<GroundNode>(ground.Layout.FindExitByTaxiway(StartOf(ground, "F3").Position, "T9"));
        (TugPlan usual, TugPlan? plan, string refusal) = PlanBothWays(ground, "F3", "F2", TugGoal.StraightBackTo(exit, "T9"));
        Assert.True(plan is not null, refusal);
        Assert.Equal(354.0, TowFt(plan), 5.0);
        Assert.True(TowFt(plan) <= TowFt(usual) + TugMovePlanner.MaxReplannedTowExtraFt);
        Assert.Equal([Other], plan.TightPasses);
    }

    [Fact]
    public void PushmPastAParkedAircraftBesideTheStand_KeepsToTheLimit()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (TugPlan usual, TugPlan? plan, string refusal) = PlanBothWays(ground, "F14", "F12", Spot(ground, "7A"), Spot(ground, "9"));
        Assert.True(plan is not null, refusal);
        Assert.Equal(4052.7, TowFt(usual), 10.0);
        Assert.Equal(4153.12, TowFt(plan), 10.0);
        Assert.Empty(plan.TightPasses);
        Assert.Empty(plan.Warnings);
    }

    /// <summary>
    /// The limit counts the whole tow of a PUSHM. With nobody about one tow of some 440 ft passes every point; past D5 each round
    /// is towed on its own, some 500 ft at a time, so the third goes over the limit though no round alone does.
    /// </summary>
    [Fact]
    public void PushmPastAParkedAircraft_WithEachRoundWithinTheLimitButNotTheWholeTow_IsRefusedNamingIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugGoal[] round = [Spot(ground, "5A"), Spot(ground, "5")];
        (TugPlan usual, TugPlan? twice, string refusal) = PlanBothWays(ground, "D4", "D5", [.. round, .. round]);
        Assert.True(twice is not null, refusal);
        Assert.Equal(425.4, TowFt(usual), 10.0);
        Assert.Equal(1115.12, TowFt(twice), 10.0);

        (TugPlan _, TugPlan? thrice, refusal) = PlanBothWays(ground, "D4", "D5", [.. round, .. round, .. round]);
        Assert.Null(thrice);
        Assert.Contains("would swing into UAL300 at D5", refusal);
    }

    /// <summary>
    /// Every push above, and what it is planned past: aircraft parked on stands (<c>E7</c>), and one holding after its own push
    /// onto a spot (<c>D3>5A</c>), after a bare one (<c>D4></c>) or where it stands (<c>@D9</c>). The push is to spots, to a
    /// taxiway, or to a taxiway facing another.
    /// </summary>
    public static TheoryData<string, string, string> PushesPastOthers =>
        new()
        {
            { "E10U", "$6A", "E7" },
            { "D9", "$5A", "D3" },
            { "D8", "$6B", "D14" },
            { "D10", "$5A", "D2" },
            { "D2", "$5A", "D4>" },
            { "D4", "$5A", "D3>5A" },
            { "D10", "$5A", "D2 D4>5A" },
            { "SIG4", "C T421", "SIG6" },
            { "42-2", "C T421", "42-1" },
            { "F11", "T7A", "F10" },
            { "2-1", "M2", "2-1A" },
            { "2-1B", "M2", "2-1A" },
            { "G6", "A T8", "G10" },
            { "B4", "$2", "A13R" },
            { "B4", "$2", "A13V" },
            { "B4", "$2", "A14T" },
            { "B5S", "$2", "A13R" },
            { "B5S", "$2", "A13V" },
            { "B5S", "$2", "A14T" },
            { "B4", "$2", "A13V A10" },
            { "B4", "$2", "A14T A10" },
            { "D10", "$6A", "D9" },
            { "D15", "$7B", "E6 E4>" },
            { "E10U", "$6A", "E7 D10>6A" },
            { "D8", "$6B", "D14 E7>6B" },
            { "E7", "$6B", "D15>" },
            { "D10", "$6A", "@D9" },
            { "D9", "$6 $6A", "D12" },
            { "D9", "$6 $7B", "E9" },
            { "F17", "$7A", "F16" },
            { "F14", "$7B", "F12" },
            { "B11", "$2", "B15" },
            { "F3", "T9", "F2" },
            { "F14", "$7A $9", "F12" },
            { "D4", "$5A $5 $5A $5 $5A $5", "D5" },
            { "2-1B", "$4", "2-1A" },
            { "12-4", "$17", "12-3" },
        };

    [Theory]
    [MemberData(nameof(PushesPastOthers))]
    public void KeepingThePathsFlown_ChangesNoPlan(string stand, string push, string past)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        TugRequest request = Request(ground, stand, GoalsOf(ground, stand, push));
        KeptPathsAssert.ChangeNothing(ground.Layout, Past(request, [.. past.Split(' ').Select((other, i) => About(ground, $"UAL30{i}", other))]));
    }

    /// <summary>
    /// The usual push a goal is held to is the push it gets with nobody about: planned as on an empty ramp, where the stand of
    /// the aircraft parked about is as empty as any other. Off 2-1B to spot 4 past 2-1A, and off 12-4 to spot 17 past 12-3, the
    /// push differs when that stand is taken. The first leg measured is compared: a later leg of a PUSHM is measured from where
    /// the plan has got to, not from where the push with nobody about would be.
    /// </summary>
    [Theory]
    [MemberData(nameof(PushesPastOthers))]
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

    private static string Tows(TugPlanBuilder builder) =>
        string.Join(", ", builder.UsualTowFt.OrderBy(u => u.Key).Select(u => $"{u.Key}: {u.Value:F1} ft"));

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

    private static TugGoal[] GoalsOf(SfoGround ground, string stand, string push)
    {
        string[] words = push.Split(' ');
        if (words[0].StartsWith('$'))
        {
            return [.. words.Select(w => Spot(ground, w[1..]))];
        }

        GroundNode exit = Assert.IsType<GroundNode>(ground.Layout.FindExitByTaxiway(StartOf(ground, stand).Position, words[0]));
        if (words.Length == 1)
        {
            return [TugGoal.StraightBackTo(exit, words[0])];
        }

        GroundNode junction = ground
            .Layout.Nodes.Values.Where(n => n.Edges.Any(e => e.MatchesTaxiway(words[0])) && n.Edges.Any(e => e.MatchesTaxiway(words[1])))
            .MinBy(n => GeoMath.DistanceNm(n.Position, exit.Position))!;
        double facingDeg = GeoMath.BearingTo(exit.Position, junction.Position);
        return [TugGoal.TaxiwayLine(exit, words[0], facingDeg) with { FacingTaxiwayName = words[1] }];
    }

    /// <summary>An aircraft to plan past, as <see cref="KeepingThePathsFlown_ChangesNoPlan"/> writes one.</summary>
    private static TugParkedNeighbour About(SfoGround ground, string callsign, string where)
    {
        if (where.StartsWith('@'))
        {
            return Neighbour(callsign, StartOf(ground, where[1..]), standName: null);
        }

        string[] pushed = where.Split('>');
        if (pushed.Length == 1)
        {
            return Neighbour(callsign, StartOf(ground, where), where);
        }

        TugGoal goal = pushed[1].Length == 0 ? TugGoal.Clear() : Spot(ground, pushed[1]);
        TugPlan held = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, Request(ground, pushed[0], goal), out _));
        return Neighbour(callsign, held.End, standName: null);
    }

    /// <summary>The push planned with nobody about, and the one planned with an aircraft parked on <paramref name="parkedStand"/>.</summary>
    private (TugPlan Usual, TugPlan? Plan, string Refusal) PlanBothWays(SfoGround ground, string stand, string parkedStand, params TugGoal[] goals)
    {
        TugRequest request = Request(ground, stand, goals);
        TugPlan usual = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, request, out _));
        List<TugParkedNeighbour> about = [Neighbour(Other, StartOf(ground, parkedStand), parkedStand)];
        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, Past(request, about), out string refusal);
        string planned = plan is null ? refusal : $"{TowFt(plan):F0} ft, close past [{string.Join(",", plan.TightPasses)}]";
        output.WriteLine($"{stand} past {parkedStand}: usual {TowFt(usual):F0} ft, planned {planned}");
        return (usual, plan, refusal);
    }

    /// <summary>The push planned with nobody about comes inside the usual floor of the first of <paramref name="about"/>.</summary>
    private static void AssertUsualPathFouls(SfoGround ground, TugRequest request, List<TugParkedNeighbour> about)
    {
        TugPlan usual = Assert.IsType<TugPlan>(TugMovePlanner.Plan(ground.Layout, request, out _));
        double usualFt = TugNeighbourSweep.ClosestFt(usual.Moves, about[0], request.Start.Position, request.Footprint);
        Assert.True(usualFt < UsualFloorFt, $"test setup: the usual path passes {usualFt:F1} ft from {about[0].Callsign}");
    }

    private static TugParkedNeighbour Neighbour(string callsign, PushbackPose pose, string? standName) =>
        new()
        {
            Callsign = callsign,
            Position = pose.Position,
            TrueHeadingDeg = pose.NoseTrueDeg,
            Footprint = AircraftFootprint.FromType(Type),
            StandName = standName,
            AtStand = standName is not null,
            TowedNoseFirst = false,
        };

    private static TugRequest Past(TugRequest request, List<TugParkedNeighbour> about)
    {
        ILookup<bool, TugParkedNeighbour> near = about.ToLookup(n =>
            (GeoMath.DistanceNm(n.Position, request.Start.Position) * GeoMath.FeetPerNm) <= TugParkedNeighbours.RangeFt
        );
        return request with { ParkedNeighbours = [.. near[true]], DistantNeighbours = [.. near[false]] };
    }

    private static PushbackPose StartOf(SfoGround ground, string stand)
    {
        GroundNode node = Assert.IsType<GroundNode>(ground.Layout.FindParkingByName(stand));
        return new PushbackPose(node.Position, node.TrueHeading!.Value.Degrees);
    }

    /// <summary>The push to a spot planned by the planner alone with one aircraft parked on a stand, and why it was refused.</summary>
    private static (TugPlan? Plan, string Refusal) PlanPast(SfoGround ground, string stand, string spot, string parkedStand)
    {
        (AircraftState pusher, AircraftState parked) = Stage(ground, stand, parkedStand);
        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, Past(SpotRequest(ground, stand, spot), pusher, parked), out string refusal);
        return (plan, refusal);
    }

    private static TugRequest Past(TugRequest request, AircraftState pusher, params AircraftState[] others)
    {
        var subject = NeighbourCandidate.From(pusher);
        List<NeighbourCandidate> about = [.. others.Select(NeighbourCandidate.From)];
        return request with
        {
            ParkedNeighbours = TugParkedNeighbours.Build(subject, about),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, about),
        };
    }

    private static double TowFt(TugPlan plan) => plan.Moves.Sum(m => m.PathLengthFt);

    private SfoGround? Build() => SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);

    /// <summary>The pusher on <paramref name="stand"/> and the other aircraft parked on <paramref name="otherStand"/>.</summary>
    private static (AircraftState Pusher, AircraftState Other) Stage(SfoGround ground, string stand, string otherStand)
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Type, stand);
        pusher.Ground.ParkingSpot = stand;
        AircraftState other = SfoGroundHarness.SpawnParked(ground, Other, Type, otherStand);
        other.Ground.ParkingSpot = otherStand;
        return (pusher, other);
    }

    private CommandResult Send(SfoGround ground, string command)
    {
        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        return result;
    }

    /// <summary>The push planned with no other aircraft about.</summary>
    private static TugPlan UsualPlan(SfoGround ground, string stand, string spot)
    {
        TugPlan? plan = TugMovePlanner.Plan(ground.Layout, SpotRequest(ground, stand, spot), out string refusal);
        Assert.True(plan is not null, refusal);
        return plan;
    }

    private static TugRequest SpotRequest(SfoGround ground, string stand, string spot) => Request(ground, stand, Spot(ground, spot));

    private static TugGoal Spot(SfoGround ground, string spot) => TugGoal.Spot(Assert.IsType<GroundNode>(ground.Layout.FindSpotNodeByName(spot)));

    private static TugRequest Request(SfoGround ground, string stand, params TugGoal[] goals)
    {
        return PushTargetPlanner.RequestFor(
            StartOf(ground, stand),
            AircraftFootprint.FromType(Type),
            MovementAreaClassification.For(ground.Layout),
            goals[0],
            startsAtStand: true
        ) with
        {
            Goals = goals,
        };
    }

    private static double ClosestFt(TugPlan plan, AircraftState pusher, AircraftState other)
    {
        TugParkedNeighbour neighbour = Assert.Single(
            TugParkedNeighbours.BuildDistant(NeighbourCandidate.From(pusher), [NeighbourCandidate.From(pusher), NeighbourCandidate.From(other)])
        );
        return TugNeighbourSweep.ClosestFt(plan.Moves, neighbour, pusher.Position, AircraftFootprint.FromType(Type));
    }

    /// <summary>Flies the push to its end, which it must reach, and returns the closest the two outlines came, feet.</summary>
    private double FlyToTheEnd(SfoGround ground, AircraftState pusher, AircraftState other)
    {
        double closestFt = double.MaxValue;
        TickUntil(
            ground,
            () =>
            {
                bool pulled = pusher.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull };
                closestFt = Math.Min(closestFt, GroundOutline.ClearanceBetween(pusher, pulled, other));
                return pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
            }
        );
        output.WriteLine($"{pusher.Phases?.CurrentPhase?.Name}, closest {closestFt:F1} ft, waits for {pusher.Ground.AutoYieldTarget ?? "nobody"}");
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return closestFt;
    }

    private static void AssertPilotNamesNoOther(AircraftState pusher, CommandResult result, string command)
    {
        PilotSpeechText spoken = Assert.IsType<PilotSpeechText>(
            PilotResponder.BuildReadbackAsApplied(
                CommandParser.ParseCompound(command).Value!,
                result,
                pusher,
                PilotSpeechContext.Canonical,
                ActiveRunways.Empty
            )
        );
        Assert.DoesNotContain(Other, spoken.Terminal);
        Assert.DoesNotContain("(", spoken.Terminal);
        Assert.DoesNotContain("holds short", spoken.Tts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passes close", spoken.Tts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ends facing", spoken.Tts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("long push", spoken.Tts, StringComparison.OrdinalIgnoreCase);
    }

    private static void TickUntil(SfoGround ground, Func<bool> done)
    {
        for (int t = 0; (t < BudgetSeconds) && !done(); t++)
        {
            ground.Engine.TickOneSecond();
        }
    }
}
