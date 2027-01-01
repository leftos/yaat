using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayTakenBackTableTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A crossing of 28R and a taxi that wait beside each other, each in a transmission of its own. The aircraft stands on E short of both parallels,
/// and its present route crosses 28R at E.
/// </summary>
public class ClearedRunwayTakenBackOrderTests
{
    private const string Other = "SWA300";
    private const string ShortOf28L = "on E short of 28L";
    private const string Past28L = "on E past 28L";
    private const string NoRoute = "with no route";

    /// <summary>
    /// The crossing, whether it is given and due before the taxi, the taxi, the hold short, the bar on the new route, and whether it crosses
    /// there. It holds at the bar it is told of, and at another one the crossing counts when it comes due after the taxi.
    /// </summary>
    [Theory]
    [InlineData("CROSS 28R", true, false, "TAXI A D C 19R", "HS 28R@E", "D", true)]
    [InlineData("CROSS 28R", true, false, "RTAXI A D C", "HS 28R@E", "D", true)]
    [InlineData("CROSS 28R", false, false, "TAXI A D C 19R", "HS 28R@E", "D", true)]
    [InlineData("CROSS 28R", true, false, "TAXI A D C 19R", "HS 28R@D", "D", false)]
    [InlineData("CROSS 28R", true, true, "TAXI A D C 19R", "HS 28R@E", "D", false)]
    [InlineData("CROSS 28R", true, false, "TAXIAUTO 19R", "HS 28R@D", "E", true)]
    [InlineData("RES CROSS 28R", true, false, "TAXI A D C 19R", "HS 28R@E", "D", true)]
    [InlineData("RES CROSS 28R", false, false, "TAXI A D C 19R", "HS 28R@E", "D", true)]
    [InlineData("RES CROSS 28R", true, false, "RTAXI A D C", "HS 28R@E", "D", true)]
    [InlineData("RES CROSS 28R", false, false, "RTAXI A D C", "HS 28R@E", "D", true)]
    [InlineData("RES CROSS 28R", false, false, "TAXI A D C 19R", "HS 28R@D", "D", false)]
    [InlineData("RES CROSS 28R", false, false, "TAXI A D C 19R", "HS 28R", "D", false)]
    [InlineData("RES, CROSS 28R", true, false, "TAXI A D C 19R", "HS 28R@E", "D", true)]
    [InlineData("RES, CROSS 28R", true, false, "RTAXI A D C", "HS 28R@E", "D", true)]
    [InlineData("CROSS", true, false, "TAXI A D C 19R", "HS 28R", "D", false)]
    [InlineData("CROSS", false, false, "TAXI A D C 19R", "HS 28R@E", "D", false)]
    [InlineData("CROSS", true, false, "TAXI A D C 19R", "HS 28R@D", "D", false)]
    [InlineData("CROSS", false, false, "RTAXI A D C", "HS 28R", "D", false)]
    [InlineData("CROSS", true, false, "TAXIAUTO 19R", "HS 28R@E", "E", false)]
    public void ACrossingBesideATaxiForLater_AfterHoldShort(
        string crossing,
        bool givenFirst,
        bool dueFirst,
        string taxi,
        string holdShort,
        string bar,
        bool crosses
    )
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, "HOLD");
        bool isDueAtTheBar = crossing != "CROSS 28R";
        string crossingGiven = $"WAIT {(dueFirst ? 3 : isDueAtTheBar ? 40 : 7)} {crossing}";
        string taxiGiven = $"WAIT 4 {taxi}";
        string[] given = givenFirst ? [crossingGiven, taxiGiven] : [taxiGiven, crossingGiven];
        foreach (string transmission in given)
        {
            room.Send(Other, transmission);
        }

        room.Send(Other, holdShort);
        if ((crossing != "CROSS") && holdShort.Contains('@'))
        {
            Assert.Contains(holdShort.EndsWith('E') ? "D" : "E", TaxiwaysOf(room));
        }

        AssertOutcome(room, holdShort, bar, crosses, isDueAtTheBar ? 5 : 8);
    }

    /// <summary>
    /// What it does at the bar of its new route, and that the simulated tower's list says the same: the bar it crosses at is on it, and one it
    /// was told to hold short at is not. A RES is due once it stands at the bar, since it releases nothing before, and so is a bare CROSS, which
    /// clears the next bar whichever that is.
    /// </summary>
    private static void AssertOutcome(SfoDepartureRoom room, string holdShort, string bar, bool crosses, int secondsToTheTaxi)
    {
        AircraftState other = room.Aircraft(Other);
        List<string?> listed = TaxiwaysOf(room);
        string waiting = Payloads(room);
        room.TickUntil(() => false, secondsToTheTaxi);
        GroundNode ahead = BarAhead(other)!;
        string? atBar = RunwayHoldBars.BarTaxiwayName(ahead);
        SfoDepartureRoom.PutBefore(other, ahead, 5);
        bool crossed = room.TickUntil(() => Crosses(room), 90);
        string said = $"{(crossed ? "crosses" : "holds")} at {atBar}, listed [{string.Join(" ", listed)}], {waiting} waiting: {room.Heard(Other)}";
        Assert.True((atBar == bar) && (crossed == crosses), said);
        Assert.True(!crossed || listed.Contains(bar), said);
        Assert.True(holdShort.Contains('@') ? !listed.Contains(holdShort[^1..]) : listed.Count == 0, said);
    }

    /// <summary>The CROSS lies between two taxis, and the last of them decides where the aircraft crosses.</summary>
    [Fact]
    public void ACrossingBetweenTwoTaxisForLater_HoldsShortWhereTheLastOneCrosses()
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, "WAIT 4 TAXI E 19R");
        room.Send(Other, "WAIT 7 CROSS 28R");
        room.Send(Other, "WAIT 5 TAXI A D C 19R");
        room.Send(Other, "HS 28R@D");
        AssertOutcome(room, "HS 28R@D", "D", crosses: false, secondsToTheTaxi: 8);
    }

    /// <summary>
    /// The aircraft, half a minute of taxi before its bar at 28R and still short of 28L, is given the transmissions one after the other, and what
    /// waits then is what is <paramref name="left"/>. However long it is watched, it ends at the bar named and never goes across 28R.
    /// </summary>
    [Theory]
    [InlineData("WAIT 20 CROSS|WAIT 60 CROSS|HS 28R", "", "28L")]
    [InlineData("WAIT 20 CROSS 28L|WAIT 60 CROSS|HS 28R", "CROSS 28L", "28R")]
    [InlineData("WAIT 70 RES, CROSS|HS 28R|CROSS 28L", "RES, CROSS, HS 28R", "28R")]
    [InlineData("WAIT 70 RES, CROSS|HS 28R@E|CROSS 28L", "RES, CROSS, HS 28R@E", "28R")]
    [InlineData("WAIT 100 RES; CROSS|HS 28R|CROSS 28L", "RES, HS 28R; CROSS, HS 28R", "28R")]
    public void ABareCrossingForLater_NeverCrossesTheRunwayHeldShortOf(string given, string left, string holdsAt)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState other = CrosserBefore28R(room, 30);
        foreach (string transmission in given.Split('|'))
        {
            room.Send(Other, transmission);
        }

        string waiting = Payloads(room);
        bool crossed = room.TickUntil(() => RunwayOccupancy.IsOnPavement(other, room.RunwayHere("28R")), 150);
        Assert.False(crossed, $"crosses 28R, with {waiting} waiting: {room.Heard(Other)}");
        Assert.Equal(left, waiting);
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(other.Phases?.CurrentPhase);
        Assert.Contains(holdsAt, hold.HoldShort.TargetName, StringComparison.Ordinal);
    }

    /// <summary>The bars it counts at are those of its present route, and with a taxi beside it any the new route may come to.</summary>
    [Theory]
    [InlineData("WAIT 60 CROSS", "28L", false)]
    [InlineData("WAIT 60 CROSS", "28R", false)]
    [InlineData("WAIT 60 CROSS|WAIT 50 TAXI A D C 19R", "28L", true)]
    [InlineData("WAIT 60 CROSS|WAIT 50 TAXI A D C 19R", "28R", true)]
    [InlineData("WAIT 50 TAXI A D C 19R|WAIT 60 CROSS", "28R", true)]
    public void ABareCrossingForLater_CountsForEachRunwayItMayCross(string given, string designator, bool anyBar)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        AircraftState other = room.Aircraft(Other);
        foreach (string transmission in given.Split('|'))
        {
            room.Send(Other, transmission);
        }

        RunwayInfo runway = room.RunwayHere(designator);
        HashSet<LatLon> bars =
        [
            .. RunwayHoldBars
                .SameSideBars(room.Layout, runway, other.Position)
                .Where(bar => anyBar || (RunwayHoldBars.BarTaxiwayName(bar) == "E"))
                .Select(bar => bar.Position),
        ];
        HashSet<LatLon> listed =
        [
            .. ClearedRunwayEntry.Of(other, runway, room.Layout, waitingPilot: "", room.Engine.Scenario!.SoloTrainingMode).Select(entry => entry.At),
        ];
        Assert.NotEmpty(bars);
        Assert.Equal(bars, listed);

        room.Send(Other, $"HS {designator}");
        Assert.Empty(ClearedRunwayEntry.Of(other, runway, room.Layout, waitingPilot: "", room.Engine.Scenario!.SoloTrainingMode));
    }

    /// <summary>
    /// A bare CROSS clears whatever bar is next when its time comes, and nobody knows which that will be. It goes with every hold short of a
    /// runway, and the warning names it.
    /// </summary>
    [Theory]
    [InlineData("WAIT 60 CROSS", "HS 28R", "")]
    [InlineData("WAIT 60 CROSS", "HS 28R@D", "")]
    [InlineData("WAIT 60 CROSS|WAIT 4 TAXI A D C 19R", "HS 28R", "TAXI A D C RWY 19R, HS 28R")]
    [InlineData("WAIT 4 TAXI A D C 19R|WAIT 60 CROSS", "HS 28R@E", "TAXI A D C RWY 19R, HS 28R@E")]
    [InlineData("WAIT 60 CROSS|WAIT 4 TAXI A D C 19R", "HS 28L", "TAXI A D C RWY 19R, HS 28L")]
    [InlineData("WAIT 60 RES, CROSS|WAIT 4 TAXI A D C 19R", "HS 28R", "RES, HS 28R | TAXI A D C RWY 19R, HS 28R")]
    [InlineData("WAIT 60 RES, CROSS|WAIT 4 TAXI A D C 19R", "HS 28R@D", "RES, HS 28R@D | TAXI A D C RWY 19R, HS 28R@D")]
    public void ABareCrossingForLater_GoesWithEveryHoldShort(string given, string holdShort, string left)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        foreach (string transmission in given.Split('|'))
        {
            room.Send(Other, transmission);
        }

        List<string> warnings = WarningsIn(room);
        room.Send(Other, holdShort);
        Assert.Equal(left, Payloads(room));
        room.TickUntil(() => false, 1);
        Assert.EndsWith(": CROSS", Assert.Single(warnings, IsCutWhole), StringComparison.Ordinal);
    }

    /// <summary>
    /// Behind a RES of its own it is for the next bar, that of 28L, with the hold short behind it should that be passed by then, and behind a
    /// taxi of its own it is for that taxi's route.
    /// </summary>
    [Theory]
    [InlineData("WAIT 60 RES, CROSS", "HS 28R", "RES, CROSS, HS 28R")]
    [InlineData("WAIT 60 TAXI E 19R, CROSS|WAIT 4 TAXI A D C 19R", "HS 28R@E", "TAXI E RWY 19R, CROSS, HS 28R@E | TAXI A D C RWY 19R, HS 28R@E")]
    public void ABareCrossingWhoseBarIsKnown_Stays(string given, string holdShort, string left)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        foreach (string transmission in given.Split('|'))
        {
            room.Send(Other, transmission);
        }

        List<string> warnings = WarningsIn(room);
        room.Send(Other, holdShort);
        Assert.Equal(left, Payloads(room));
        room.TickUntil(() => false, 1);
        Assert.DoesNotContain(warnings, IsCutWhole);
    }

    /// <summary>
    /// A bare CROSS goes with every hold short, but it is no reason to take one of a runway behind the aircraft or not on its way:
    /// <paramref name="refusal"/> is the answer then.
    /// </summary>
    [Theory]
    [InlineData(Past28L, "WAIT 60 CROSS", "HS 28L", "Already entered RWY 28L", "", true)]
    [InlineData(Past28L, "WAIT 60 CROSS|WAIT 50 RES", "HS 28L", "Already entered RWY 28L", "RES", true)]
    [InlineData(Past28L, "WAIT 60 CROSS 28R", "HS 28L", "Already entered RWY 28L", "CROSS 28R", false)]
    [InlineData(ShortOf28L, "WAIT 60 CROSS", "HS 1R", "No match for HS 1R", "", true)]
    [InlineData(ShortOf28L, "WAIT 60 CROSS", "HS 28R", null, "", true)]
    [InlineData(NoRoute, "WAIT 50 TAXI E 19R|WAIT 60 CROSS", "HS 28R", null, "TAXI E RWY 19R, HS 28R", true)]
    public void AHoldShort_IsTakenForABareCrossing_OnlyWhereTheRunwayIsAhead(
        string place,
        string given,
        string holdShort,
        string? refusal,
        string left,
        bool namesTheCrossing
    )
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, place);

        foreach (string transmission in given.Split('|'))
        {
            room.Send(Other, transmission);
        }

        List<string> warnings = WarningsIn(room);
        CommandResult answer = room.Engine.SendCommand(Other, holdShort);
        Assert.Equal(left, Payloads(room));
        Assert.True(answer.Success == (refusal is null), $"answers {answer.Message}");
        Assert.StartsWith(refusal ?? "", answer.Message, StringComparison.Ordinal);
        room.TickUntil(() => false, 1);
        Assert.Equal(namesTheCrossing ? 1 : 0, warnings.Count(IsCutWhole));
    }

    /// <summary>
    /// Bound for 28R from E, a CROSS that comes due with the departure's bar next takes it across there, so a bare one counts at that bar too.
    /// </summary>
    [Theory]
    [InlineData(Past28L, "WAIT 60 CROSS", "", false)]
    [InlineData(Past28L, "WAIT 60 RES, CROSS", "RES, HS 28R", false)]
    [InlineData(ShortOf28L, "WAIT 60 CROSS", "", true)]
    public void ABareCrossingForLater_CountsAtTheDepartureBar(string place, string given, string left, bool isShortOf28L)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, place);
        AircraftState other = room.Aircraft(Other);
        room.Send(Other, "TAXI E 28R");
        HoldShortPoint departureBar = Assert.Single(
            other.Ground.AssignedTaxiRoute!.HoldShortPoints,
            bar => bar.Reason == HoldShortReason.DestinationRunway
        );
        room.Send(Other, given);
        Assert.Equal([room.Layout.Nodes[departureBar.NodeId].Position], ListedFor(room, "28R"));
        Assert.Equal(isShortOf28L, ListedFor(room, "28L").Count > 0);

        room.Send(Other, "HS 28R");
        Assert.Equal(left, Payloads(room));
        Assert.Empty(ListedFor(room, "28R"));
    }

    private static void PutAt(SfoDepartureRoom room, string place)
    {
        AircraftState other = room.Aircraft(Other);
        other.Ground.Layout = room.Layout;
        if (place != NoRoute)
        {
            CrosserBefore28R(room, 30);
        }

        if (place == Past28L)
        {
            room.Send(Other, "CROSS 28L");
            Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is CrossingRunwayPhase, 60), room.Heard(Other));
            Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is TaxiingPhase, 60), room.Heard(Other));
        }
    }

    private static List<LatLon> ListedFor(SfoDepartureRoom room, string designator) =>
        [
            .. ClearedRunwayEntry
                .Of(room.Aircraft(Other), room.RunwayHere(designator), room.Layout, waitingPilot: "", room.Engine.Scenario!.SoloTrainingMode)
                .Select(entry => entry.At),
        ];

    private static bool IsCutWhole(string warning) => warning.Contains("Cancelled whole by the hold short", StringComparison.Ordinal);

    /// <summary>The RES at 7 s is refused, as the aircraft is taxiing, so nothing after the taxi could tell of it.</summary>
    [Fact]
    public void AHoldShortNotOnTheRoute_IsToldAtTheFirstBlock_ThoughALaterOneHasItToo()
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, "WAIT 4 TAXI A D C 19R");
        room.Send(Other, "WAIT 7 RES");
        room.Send(Other, "HS 28R@E");
        List<string> warnings = WarningsIn(room);
        room.TickUntil(() => false, 5);
        Assert.Single(warnings, IsNotApplied);
        room.TickUntil(() => false, 5);
        Assert.Single(warnings, IsNotApplied);
    }

    /// <summary>Typed apart they are two hold shorts: each is told of when its own route has no such bar.</summary>
    [Theory]
    [InlineData("WAIT 60 TAXI E 19R, HS 28R@E", 65, 1)]
    [InlineData("WAIT 7 TAXI A D C 19R, HS 28R@E", 5, 2)]
    public void HoldShortsTypedApart_AreToldOfEachForItself(string second, int secondsMore, int told)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, "WAIT 4 TAXI A D C 19R, HS 28R@E");
        room.Send(Other, second);
        List<string> warnings = WarningsIn(room);
        room.TickUntil(() => false, 5);
        Assert.Single(warnings, IsNotApplied);
        room.TickUntil(() => false, secondsMore);
        Assert.Equal(told, warnings.Count(IsNotApplied));
        Assert.Equal(told == 1 ? "E" : "D", RunwayHoldBars.BarTaxiwayName(BarAhead(room.Aircraft(Other))!));
    }
}
