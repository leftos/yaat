using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayEntryHomesTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// CTOC, HS 28R and HOLD take back a line-up or takeoff clearance off SFO's 28R wherever it waits. The student works the tower, so nobody clears the
/// aircraft again.
/// </summary>
[Collection("NavDbMutator")]
public class TakeBackClearanceTests
{
    private const string Other = "SWA300";
    private const string Third = "SWA400";

    public TakeBackClearanceTests() => TestVnasData.EnsureInitialized();

    /// <summary>Where the clearance is when it is taken back.</summary>
    public enum Home
    {
        StoredForTheTaxi,
        StoredCloseToTheBar,
        StoredAtAnotherHold,
        StoredInTheCrossing,
        BehindTheCrossing,
        AtTheBar,
        AtTheBarOfItsTaxi,
        Queued,
        HeldForRelease,
        Deferred,
        InTheReactionDelay,
    }

    /// <summary>The home, what is given, what takes it back, and the answer of a CTOC or the warning of an HS or a HOLD.</summary>
    public static TheoryData<Home, string, string, string> TakenBack()
    {
        var rows = new TheoryData<Home, string, string, string>
        {
            { Home.StoredForTheTaxi, "CTO", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)" },
            { Home.StoredForTheTaxi, "LUAW", "CTOC", "Cancel line up and wait (hold short, Runway 28R)" },
            { Home.StoredForTheTaxi, "LUAW", "HS 28R", "Cancelled by the hold short: LUAW 28R" },
            { Home.StoredForTheTaxi, "CTO", "HS 28R", "Cancelled by the hold short: CTO 28R" },
            { Home.StoredCloseToTheBar, "CTO", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)" },
            { Home.StoredCloseToTheBar, "LUAW", "CTOC", "Cancel line up and wait (hold short, Runway 28R)" },
            { Home.StoredCloseToTheBar, "LUAW", "HS 28R", "Cancelled by the hold short: LUAW 28R" },
            { Home.StoredCloseToTheBar, "CTO", "HS 28R", "Cancelled by the hold short: CTO 28R" },
            { Home.StoredAtAnotherHold, "CTO", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)" },
            { Home.StoredAtAnotherHold, "LUAW", "CTOC", "Cancel line up and wait (hold short, Runway 28R)" },
            { Home.StoredAtAnotherHold, "LUAW", "HS 28R", "Cancelled by the hold short: LUAW 28R" },
            { Home.StoredAtAnotherHold, "CTO", "HS 28R", "Cancelled by the hold short: CTO 28R" },
            { Home.StoredInTheCrossing, "LUAW", "CTOC", "Cancel line up and wait (hold short, Runway 28R)" },
            { Home.StoredInTheCrossing, "CTO", "HS 28R", "Cancelled by the hold short: CTO 28R" },
            { Home.BehindTheCrossing, "CTO", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)" },
            { Home.BehindTheCrossing, "LUAW", "HS 28R", "Cancelled by the hold short: LUAW 28R" },
        };
        foreach (Home bar in new[] { Home.AtTheBar, Home.AtTheBarOfItsTaxi })
        {
            rows.Add(bar, "CTO", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)");
            rows.Add(bar, "CTO MRT", "CTOC", "Cancel takeoff clearance (hold short, Runway 28R)");
            rows.Add(bar, "LUAW", "CTOC", "Cancel line up and wait (hold short, Runway 28R)");
            rows.Add(bar, "LUAW", "HS 28R", "Cancelled by the hold short: LUAW 28R");
            rows.Add(bar, "CTO", "HS 28R", "Cancelled by the hold short: CTO 28R");
            rows.Add(bar, "LUAW", "HOLD", "Cancelled by the hold: LUAW 28R");
            rows.Add(bar, "CTO", "HOLD", "Cancelled by the hold: CTO 28R");
        }

        AddWaiting(rows, Home.Queued, "ONHO ", "on handoff: ");
        AddWaiting(rows, Home.HeldForRelease, "ONHO ", "on handoff: ");
        AddWaiting(rows, Home.Deferred, "WAIT 30 ", "WAIT 30 ");
        AddWaiting(rows, Home.Deferred, "WAITD 0.5 ", "WAITD 0.5 ");
        AddWaiting(rows, Home.Deferred, "BEHIND SWA400 RWY 28R, ", "BEHIND SWA400 ");
        AddWaiting(rows, Home.InTheReactionDelay, "", "");
        return rows;
    }

    private static void AddWaiting(TheoryData<Home, string, string, string> rows, Home home, string typed, string shown)
    {
        rows.Add(home, $"{typed}CTO 28R", "CTOC", $"Cancel takeoff clearance (waiting: {shown}CTO 28R)");
        rows.Add(home, $"{typed}LUAW 28R", "CTOC", $"Cancel line up and wait (waiting: {shown}LUAW 28R)");
        rows.Add(home, $"{typed}LUAW 28R", "HS 28R", $"Cancelled by the hold short: {shown}LUAW 28R");
        rows.Add(home, $"{typed}CTO 28R", "HS 28R", $"Cancelled by the hold short: {shown}CTO 28R");
        rows.Add(home, $"{typed}CTO 28R", "HOLD", $"Cancelled by the hold: {shown}CTO 28R");
        rows.Add(home, $"{typed}LUAW 28R", "HOLD", $"Cancelled by the hold: {shown}LUAW 28R");
    }

    [Theory]
    [MemberData(nameof(TakenBack))]
    public void AClearanceNotUsed_IsTakenBack_AndTheAircraftStaysShort(Home home, string given, string takesBack, string says)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        Assert.NotEmpty(Entries(room));

        AssertSays(room, takesBack, says);
        Assert.Empty(Entries(room));
        Release(room, home);
        AssertStaysShort(room, 60);
        Assert.Empty(Entries(room));
        Assert.Empty(room.Aircraft(Other).DeferredDispatches);
        Assert.DoesNotContain(room.Aircraft(Other).Queue.Blocks, static block => !block.IsApplied);
        if (home is Home.StoredForTheTaxi or Home.StoredCloseToTheBar or Home.StoredInTheCrossing or Home.BehindTheCrossing)
        {
            AssertHoldsShortOf28R(room);
        }
    }

    /// <summary>HOLD leaves a clearance stored for the taxi.</summary>
    [Theory]
    [InlineData(Home.StoredForTheTaxi, "CTO", "HOLD")]
    [InlineData(Home.StoredForTheTaxi, "LUAW", "HOLD")]
    [InlineData(Home.StoredAtAnotherHold, "LUAW", "HOLD")]
    public void AClearanceTheCommandIsNotFor_Stays(Home home, string given, string command)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        room.Engine.SendCommand(Other, command);
        Assert.NotEmpty(Entries(room));
        Assert.DoesNotContain("Cancelled by", Heard(room), StringComparison.Ordinal);
    }

    /// <summary>Too close to its bar to stop, the pilot says so and brakes, and the controller is told that he came to rest past the line.</summary>
    [Theory]
    [InlineData("LUAW")]
    [InlineData("CTO")]
    public void AHoldShortInsideTheStoppingDistance_IsAnsweredUnable_AndTheAircraftStops(string given)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        AircraftState aircraft = TaxiingBefore28R(room, 30);
        room.Send(Other, given);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        HoldShortPoint bar = route.HoldShortPoints.Single(static point => point.Reason == HoldShortReason.DestinationRunway);
        double subTick = 1.0 / SimulationEngine.PhysicsSubTickRate;
        Assert.True(
            room.TickUntil(() => TaxiingPhase.IsHoldShortUnmakeable(room.Layout, route, aircraft, bar, subTick), 60),
            $"always able to stop: {Heard(room)}"
        );
        room.Engine.TickOneSecond();
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);

        CommandResult result = room.Engine.SendCommand(Other, "HS 28R");
        Assert.Equal("Unable to hold short of runway 28R, stopping", result.Message);
        Assert.Contains($"Cancelled by the hold short: {given} 28R", Heard(room), StringComparison.Ordinal);
        List<string> warnings = [];
        room.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        room.TickUntil(static () => false, 60);
        Assert.Contains(warnings, static warning => warning.StartsWith("SWA300 could not stop short of runway 28R", StringComparison.Ordinal));
        Assert.Contains("unable to hold short of runway 28R, stopping", Heard(room), StringComparison.Ordinal);
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(0, aircraft.GroundSpeed);
    }

    private const string LineUpCancelled = "hold short of runway 28R, line up and wait cancelled";
    private const string LineUpCancelledSpoken = "hold short of runway two eight right, line up and wait cancelled";

    /// <summary>The pilot reads back what was cancelled: the line-up when it was that alone, and he is short of the runway.</summary>
    [Theory]
    [InlineData(Home.StoredForTheTaxi, "LUAW", LineUpCancelled, LineUpCancelledSpoken)]
    [InlineData(Home.AtTheBar, "LUAW", LineUpCancelled, LineUpCancelledSpoken)]
    [InlineData(Home.Deferred, "WAIT 30 LUAW 28R", LineUpCancelled, LineUpCancelledSpoken)]
    [InlineData(Home.InTheReactionDelay, "LUAW", LineUpCancelled, LineUpCancelledSpoken)]
    [InlineData(Home.AtTheBar, "CTO", "cancel takeoff clearance", "cancel takeoff clearance")]
    [InlineData(Home.Deferred, "WAIT 30 CTO 28R", "cancel takeoff clearance", "cancel takeoff clearance")]
    public void ThePilotReadsBackWhatWasCancelled(Home home, string given, string text, string spoken)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        room.Send(Other, "CTOC");
        AssertReadsBack(room, text, spoken);
    }

    [Fact]
    public void OneLinedUp_ReadsTheCancelBackAsBefore()
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        room.LineUpAt(Other, "28R", 300);
        room.Send(Other, "WAIT 30 LUAW 28R");
        room.Send(Other, "CTOC");
        AssertReadsBack(room, "cancel takeoff clearance", "cancel takeoff clearance");
    }

    private static void AssertReadsBack(SfoDepartureRoom room, string text, string spoken)
    {
        PilotTransmission readback = room.Aircraft(Other).PendingPilotTransmissions.Last(static line => line.Kind == PilotTransmissionKind.Readback);
        Assert.Contains(text, readback.Text, StringComparison.Ordinal);
        Assert.Contains(spoken, readback.SpeechText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("WAIT 30 RES", 0)]
    [InlineData("ONHO RES", 0)]
    [InlineData("RES", 20)]
    public void AResumeThatWaits_IsTakenBackByAHold(string given, int reactionSeconds)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        AircraftState aircraft = TaxiingBefore28R(room, 30);
        room.Send(Other, "HOLD");
        room.Engine.TickOneSecond();
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, given);
        SetRunDelay(room, 0);

        AssertSays(room, "HOLD", $"Cancelled by the hold: {given.Replace("ONHO ", "on handoff: ", StringComparison.Ordinal)}");
        aircraft.Queue.Blocks.ForEach(static block => block.TriggerMet = true);
        room.TickUntil(static () => false, 60);
        Assert.NotNull(aircraft.Ground.Hold);
        Assert.Equal(0, aircraft.GroundSpeed);
    }

    [Fact]
    public void AWaitingTakeoffClearance_IsCancelledForOneLinedUp_WhichStaysInPosition()
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        AircraftState aircraft = room.LineUpAt(Other, "28R", 300);
        room.Send(Other, "WAIT 30 CTO");
        AssertSays(room, "CTOC", "Cancel takeoff clearance (waiting: WAIT 30 CTO)");
        room.TickUntil(static () => false, 60);
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Empty(aircraft.DeferredDispatches);
    }

    [Fact]
    public void AnUnrelatedCommandBesideTheClearance_StaysAndApplies()
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, Home.Deferred, "WAIT 60 CTO 270, SQ 1234");
        string answer = room.Engine.SendCommand(Other, "CTOC").Message!;
        Assert.StartsWith("Cancel takeoff clearance (waiting: WAIT 60 CTO", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("SQ 1234", answer, StringComparison.Ordinal);
        Assert.Single(room.Aircraft(Other).DeferredDispatches);
        Restore(room);
        AssertStaysShort(room, 65);
        Assert.Equal(1234u, room.Aircraft(Other).Transponder.Code);
    }

    /// <summary>The direct is the takeoff's, so it does not turn the aircraft on the ground.</summary>
    [Theory]
    [InlineData("WAIT 30 CTO, DCTF SUNOL")]
    [InlineData("WAIT 30 CTO; DCTF SUNOL")]
    [InlineData("ONHO CTO, DCTF SUNOL")]
    public void TheDirectOfTheClearance_GoesWithIt(string given)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, Home.Deferred, given);
        room.Send(Other, "CTOC");
        Assert.Empty(room.Aircraft(Other).DeferredDispatches);
        Assert.Empty(room.Aircraft(Other).Queue.Blocks);
    }

    [Fact]
    public void SeveralClearances_AreAllCancelled_AndEachIsNamed()
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, Home.StoredForTheTaxi, "LUAW");
        room.Send(Other, "WAIT 30 CTO 28R");
        AssertSays(room, "CTOC", "Cancel line up and wait (hold short, Runway 28R); Cancel takeoff clearance (waiting: WAIT 30 CTO 28R)");
        Assert.Empty(Entries(room));
        AssertStaysShort(room, 60);
    }

    [Fact]
    public void WithNothingToCancel_TheAnswerSaysSo()
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        room.HoldShortAt(Other, "28R", room.Bar("28R", 0));
        CommandResult result = room.Engine.SendCommand(Other, "CTOC");
        Assert.False(result.Success);
        Assert.Equal("No takeoff clearance to cancel", result.Message);
    }

    [Theory]
    [InlineData("LUAW", false)]
    [InlineData("CTO", false)]
    [InlineData("LUAW", true)]
    public void AClearanceGivenAfterTheHold_EndsIt(string clearance, bool givesWay)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, Home.AtTheBarOfItsTaxi, "SQ 1234");
        AircraftState aircraft = room.Aircraft(Other);
        room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
        room.Send(Other, givesWay ? $"GIVEWAY {Third}" : "HOLD");
        Assert.NotNull(aircraft.Ground.Hold);
        room.Send(Other, clearance);
        Assert.Equal(givesWay, aircraft.Ground.Hold is not null);
    }

    [Theory]
    [InlineData(Home.StoredForTheTaxi, "LUAW", "CTOC")]
    [InlineData(Home.AtTheBarOfItsTaxi, "CTO", "CTOC")]
    [InlineData(Home.AtTheBarOfItsTaxi, "LUAW", "HOLD")]
    [InlineData(Home.Queued, "ONHO SQ 1234, LUAW 28R", "HS 28R")]
    public void ASnapshotAfterTheTakeBack_RestoresToTheSame(Home home, string given, string takesBack)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        room.Send(Other, takesBack);
        string before = Describe(room);
        Restore(room);
        Assert.Equal(before, Describe(room));
        Assert.Empty(Entries(room));
        AssertStaysShort(room, 60);
    }

    /// <summary>The clearance works again from where it was taken back.</summary>
    [Theory]
    [InlineData(Home.AtTheBarOfItsTaxi, "CTO MRT")]
    [InlineData(Home.StoredForTheTaxi, "LUAW")]
    public void AfterTheTakeBack_ANewClearanceWorks(Home home, string given)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        room.Send(Other, "CTOC");
        AssertStaysShort(room, 60);
        Assert.Null(room.Aircraft(Other).Phases!.TrafficDirection);
        room.Send(Other, "LUAW");
        Assert.True(room.TickUntil(() => room.Aircraft(Other).Phases?.CurrentPhase is LinedUpAndWaitingPhase, 120), Heard(room));
    }

    [Theory]
    [InlineData(Home.AtTheBar, "LUAW", "HOLD")]
    [InlineData(Home.AtTheBar, "CTO", "CTOC")]
    [InlineData(Home.Deferred, "WAIT 30 CTO 28R", "CTOC")]
    [InlineData(Home.InTheReactionDelay, "LUAW 28R", "HS 28R")]
    public void TheReadbackNotYetSaid_IsWithdrawn(Home home, string given, string takesBack)
    {
        if (RoomWithATowerStudent() is not { } room)
        {
            return;
        }

        Stage(room, home, given);
        AircraftState aircraft = room.Aircraft(Other);
        PilotTransmission readback = Assert.Single(aircraft.PendingPilotTransmissions, static line => line.Kind == PilotTransmissionKind.Readback);
        room.Send(Other, takesBack);
        Assert.DoesNotContain(readback, aircraft.PendingPilotTransmissions);
        room.TickUntil(static () => false, 20);
        Assert.Equal(0, room.TimesSaid(Other, readback.Text));
    }

    private static SfoDepartureRoom? RoomWithATowerStudent()
    {
        SfoDepartureRoom? room = Load("SFO", null);
        room?.StaffTheTower(solo: true);
        return room;
    }

    private static AircraftState TaxiingBefore28R(SfoDepartureRoom room, double seconds)
    {
        room.Send(Other, "TAXIAUTO 28R");
        AircraftState aircraft = room.Aircraft(Other);
        aircraft
            .Ground.AssignedTaxiRoute!.HoldShortPoints.FindAll(static bar => bar.Reason == HoldShortReason.RunwayCrossing)
            .ForEach(static bar => bar.IsCleared = true);
        SfoDepartureRoom.PutBefore(aircraft, room.DepartureBarOf(aircraft), seconds);
        return aircraft;
    }

    private static void Stage(SfoDepartureRoom room, Home home, string given)
    {
        switch (home)
        {
            case Home.StoredForTheTaxi:
                TaxiingBefore28R(room, 30);
                break;
            case Home.StoredCloseToTheBar:
                StopsInTimeForItsBar(room, given);
                return;
            case Home.StoredAtAnotherHold:
                HoldsShortOfATaxiway(room, given);
                return;
            case Home.StoredInTheCrossing:
                CrossesOnTheWay(room, "TAXI A E 28R", given);
                Assert.NotNull(room.Aircraft(Other).Phases!.DepartureClearance);
                return;
            case Home.BehindTheCrossing:
                CrossesStraightIntoTheDeparture(room, isTakeoff: given == "CTO");
                return;
            case Home.AtTheBarOfItsTaxi:
                AircraftState taxiing = TaxiingBefore28R(room, 5);
                Assert.True(
                    room.TickUntil(() => (taxiing.Phases?.CurrentPhase is HoldingShortPhase) && (taxiing.GroundSpeed < 0.5), 60),
                    Heard(room)
                );
                break;
            default:
                room.HoldShortAt(Other, "28R", room.Bar("28R", 0));
                room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
                break;
        }

        room.Aircraft(Other).Ground.HeldForRelease = home == Home.HeldForRelease;
        SetRunDelay(room, home == Home.InTheReactionDelay ? 20 : 0);
        room.Send(Other, given);
        SetRunDelay(room, 0);
        if (home == Home.HeldForRelease)
        {
            room.Aircraft(Other).Queue.Blocks.ForEach(static block => block.TriggerMet = true);
            room.Engine.TickOneSecond();
            Assert.Contains(room.Aircraft(Other).Queue.Blocks, static block => block.WaitingForRelease);
        }
    }

    /// <summary>The clearance is given on the taxi, and the aircraft then crosses 28L on its way.</summary>
    private static void CrossesOnTheWay(SfoDepartureRoom room, string taxi, string given)
    {
        room.Send(Other, taxi);
        AircraftState aircraft = room.Aircraft(Other);
        HoldShortPoint crossed = aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.Last(static bar => bar.Reason == HoldShortReason.RunwayCrossing);
        crossed.IsCleared = true;
        SfoDepartureRoom.PutBefore(aircraft, room.Layout.Nodes[crossed.NodeId], 5);
        room.Send(Other, given);
        Assert.True(room.TickUntil(() => aircraft.Phases?.CurrentPhase is CrossingRunwayPhase, 60), Heard(room));
    }

    /// <summary>The crossing of 28L ends at the bar of 28R itself, so the clearance has become the departure phases behind it.</summary>
    private static void CrossesStraightIntoTheDeparture(SfoDepartureRoom room, bool isTakeoff)
    {
        room.Send(Other, "TAXI F C 28R");
        AircraftState aircraft = room.Aircraft(Other);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        route.HoldShortPoints.ForEach(static bar => bar.IsCleared = true);
        GroundNode nearBar = room.Layout.Nodes[route.HoldShortPoints.Single(static bar => bar.Reason == HoldShortReason.RunwayCrossing).NodeId];
        SfoDepartureRoom.PutBefore(aircraft, nearBar, 0.1);
        route.CurrentSegmentIndex++;
        var phases = new PhaseList { AssignedRunway = room.RunwayHere("28R") };
        phases.Add(new CrossingRunwayPhase(nearBar.Id, room.DepartureBarOf(aircraft).Id, "10R/28L"));
        phases.Add(new LineUpPhase());
        if (!isTakeoff)
        {
            phases.Add(new LinedUpAndWaitingPhase());
        }

        phases.Add(new TakeoffPhase());
        phases.Add(new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 });
        aircraft.Phases = phases;
        phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, room.Layout));
    }

    /// <summary>The clearance is given on the taxi, and the aircraft then rolls on until it can only just stop at its bar.</summary>
    private static void StopsInTimeForItsBar(SfoDepartureRoom room, string given)
    {
        AircraftState aircraft = TaxiingBefore28R(room, 30);
        GroundNode bar = room.DepartureBarOf(aircraft);
        room.Send(Other, given);
        bool near = room.TickUntil(() => GeoMath.DistanceNm(aircraft.Position, bar.Position) * GeoMath.FeetPerNm < 130, 60);
        Assert.True(near && (aircraft.GroundSpeed > 10), Heard(room));
    }

    /// <summary>The clearance is given on the taxi, and the aircraft then stops at a bar of its route short of the departure's.</summary>
    private static void HoldsShortOfATaxiway(SfoDepartureRoom room, string given)
    {
        AircraftState aircraft = TaxiingBefore28R(room, 30);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        room.Send(Other, given);
        GroundNode node = route.Segments[route.CurrentSegmentIndex + 1].Edge.ToNode;
        var bar = new HoldShortPoint
        {
            NodeId = node.Id,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = "1L",
        };
        route.HoldShortPoints.Insert(0, bar);
        aircraft.Phases!.ReplaceUpcoming([new HoldingShortPhase(bar, HoldShortArrival.HeldShort), new TaxiingPhase()]);
        aircraft.Phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, room.Layout));
        Assert.IsType<HoldingShortPhase>(aircraft.Phases.CurrentPhase);
    }

    /// <summary>Lets what the clearance waited for happen.</summary>
    private static void Release(SfoDepartureRoom room, Home home)
    {
        AircraftState aircraft = room.Aircraft(Other);
        aircraft.Ground.HeldForRelease = false;
        aircraft.Queue.Blocks.ForEach(static block => block.TriggerMet = true);
        if (home == Home.Deferred)
        {
            room.Engine.World.RemoveAircraft(Third);
        }
    }

    private static void AssertSays(SfoDepartureRoom room, string command, string says)
    {
        CommandResult result = room.Engine.SendCommand(Other, command);
        Assert.True(result.Success, result.Message);
        if (command == "CTOC")
        {
            Assert.Equal(says, result.Message);
            return;
        }

        Assert.Contains(says, Heard(room), StringComparison.Ordinal);
    }

    private static string Heard(SfoDepartureRoom room) =>
        string.Join(
            " | ",
            room.Aircraft(Other).PendingWarnings.Append(room.Heard(Other)).Append($"in {room.Aircraft(Other).Phases?.CurrentPhase?.Name}")
        );

    private static void AssertStaysShort(SfoDepartureRoom room, int seconds)
    {
        RunwayInfo runway = room.RunwayHere("28R");
        bool entered = room.TickUntil(
            () =>
                (room.Aircraft(Other).Phases?.CurrentPhase is LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase)
                || RunwayOccupancy.IsOnPavement(room.Aircraft(Other), runway),
            seconds
        );
        Assert.False(entered, $"entered 28R: {Heard(room)}");
    }

    private static void AssertHoldsShortOf28R(SfoDepartureRoom room)
    {
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(room.Aircraft(Other).Phases?.CurrentPhase);
        Assert.Contains("28R", hold.HoldShort.TargetName, StringComparison.Ordinal);
        Assert.False(hold.HoldShort.IsCleared);
    }

    private static string Describe(SfoDepartureRoom room)
    {
        AircraftState aircraft = room.Aircraft(Other);
        IEnumerable<string> phases = aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex).Select(static phase => phase.Name);
        IEnumerable<string> bars = aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.Select(static bar => $"{bar.TargetName} {bar.IsCleared}") ?? [];
        IEnumerable<string> queued = aircraft.Queue.Blocks.Select(static block => block.Description);
        return string.Join("; ", [.. phases, .. bars, .. queued, $"{aircraft.Ground.Hold?.Kind}", $"{aircraft.Phases.AssignedRunway?.Designator}"]);
    }
}
