using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-396: a taxi whose turn off the stand a parked aircraft blocks waits on the stand. The aircraft does not move until the
/// parked aircraft has left, still counts as on its gate, and is pushed as from any gate meanwhile.
/// </summary>
public class Yaat396WaitOnStandTests(ITestOutputHelper output) : Yaat396StandTestBase(output)
{
    private const string Waiting = "SWA5456";
    private const string Blocker = "SWA1905";

    /// <summary>The wingtip buffer less the half foot of sampling slack: the clearance kept from a parked aircraft, feet.</summary>
    private const double FloorFt = GroundOutlineSweep.WingtipBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    private const string BlockedNote = "29 needs a push first: the turn is blocked by SWA1905 at 27";

    /// <summary>The aircraft stands still, nose-in and on its gate, until the blocker is gone, then taxis out and leaves the gate.</summary>
    [Theory]
    [InlineData("SWA5456", "29", "SWA1905", TrainingFixtures.IdA)]
    [InlineData("SWA5456", "29", "SWA1905", TrainingFixtures.IdB)]
    [InlineData("SWA1118", "24", "SWA2436", TrainingFixtures.IdB)]
    public void BlockedTaxi_WaitsOnItsStand_UntilTheBlockerIsGone(string callsign, string stand, string blocker, string scenario)
    {
        if (Build(scenario) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, callsign);
        LatLon start = aircraft.Position;
        double nose = aircraft.TrueHeading.Degrees;
        Send(engine, callsign, TaxiOut);
        for (int second = 0; second < TaxiBudgetSeconds; second++)
        {
            engine.TickOneSecond();
            Assert.Equal(start, aircraft.Position);
            Assert.Equal(nose, aircraft.TrueHeading.Degrees);
            Assert.Equal(blocker, aircraft.Ground.AutoYieldTarget);
            Assert.False(aircraft.Ground.AutoYieldIsFollowing);
            Assert.Equal(stand, aircraft.Ground.ParkingSpot);
        }

        engine.DeleteAircraft(blocker, "DEL");
        engine.TickOneSecond();
        Assert.Null(aircraft.Ground.ParkingSpot);
        Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt), $"moved {MovedFt(start, aircraft):F0} ft after {blocker} was deleted");
    }

    /// <summary>A push while it waits is the push it would have been before the TAXI, and replaces the TAXI.</summary>
    [Theory]
    [InlineData("PUSH")]
    [InlineData("PUSH TE")]
    [InlineData("PUSH TE FACE S")]
    [InlineData("PUSHF TE")]
    [InlineData("PUSHM #932 #931")]
    [InlineData("PUSHMF #932 #931")]
    public void PushWhileWaiting_IsThePushFromTheGate_AndReplacesTheTaxi(string push)
    {
        if ((Build(TrainingFixtures.IdA) is not { } waited) || (Build(TrainingFixtures.IdA) is not { } parked))
        {
            return;
        }

        Send(waited, Waiting, TaxiOut);
        waited.TickOneSecond();
        parked.TickOneSecond();
        CommandResult expected = Send(parked, Waiting, push);
        CommandResult result = Send(waited, Waiting, push);

        AircraftState aircraft = Aircraft(waited, Waiting);
        Assert.Equal(expected.Message, result.Message);
        Assert.Equal(QueuedMoves(Aircraft(parked, Waiting)), QueuedMoves(aircraft));
        Assert.NotEmpty(QueuedMoves(aircraft));
        Assert.True(aircraft.Phases!.Phases.OfType<PushbackPhase>().First().StartsAtStand);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
        Assert.DoesNotContain(aircraft.Phases.Phases, p => p is TaxiingPhase);

        // The pilot was told the runway; the next TAXI may change it.
        Assert.Equal("30", aircraft.Procedure.DepartureRunway);
    }

    /// <summary>A push off the next stand plans around the waiting aircraft as around a parked one.</summary>
    [Theory]
    [InlineData("SWA1905", "PUSH TE")]
    [InlineData("SWA1905", "PUSH TE FACE S")]
    [InlineData("SWA1391", "PUSH TE")]
    public void PushOffTheNextStand_WhileItWaits_PlansAsPastAParkedAircraft(string pusher, string push)
    {
        if ((Build(TrainingFixtures.IdA) is not { } waited) || (Build(TrainingFixtures.IdA) is not { } parked))
        {
            return;
        }

        Send(waited, Waiting, TaxiOut);
        waited.TickOneSecond();
        parked.TickOneSecond();
        CommandResult expected = Send(parked, pusher, push);
        CommandResult result = Send(waited, pusher, push);
        Assert.Equal(expected.Message, result.Message);
        Assert.Equal(QueuedMoves(Aircraft(parked, pusher)), QueuedMoves(Aircraft(waited, pusher)));
    }

    /// <summary>A restore while it waits goes on as the run that was never interrupted, whenever the blocker leaves.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void RestoredWhileWaiting_LeavesTheStandAsTheLiveRunDoes(int blockerLeavesAfterSeconds)
    {
        if ((Build(TrainingFixtures.IdA) is not { } live) || (Build(TrainingFixtures.IdA) is not { } restored))
        {
            return;
        }

        Send(live, Waiting, TaxiOut);
        for (int second = 0; second < 10; second++)
        {
            live.TickOneSecond();
        }

        restored.RestoreFromSnapshot(RoundTrip(live.CaptureSnapshot()));
        AircraftState liveAircraft = Aircraft(live, Waiting);
        AircraftState restoredAircraft = Aircraft(restored, Waiting);
        Assert.Equal("29", restoredAircraft.Ground.ParkingSpot);
        for (int second = 0; second < 60; second++)
        {
            if (second == blockerLeavesAfterSeconds)
            {
                live.DeleteAircraft(Blocker, "DEL");
                restored.DeleteAircraft(Blocker, "DEL");
            }

            live.TickOneSecond();
            restored.TickOneSecond();
            Assert.Equal(liveAircraft.Ground.ParkingSpot, restoredAircraft.Ground.ParkingSpot);
            Assert.Equal(liveAircraft.Ground.AutoYieldTarget, restoredAircraft.Ground.AutoYieldTarget);
            Assert.Equal(liveAircraft.Position, restoredAircraft.Position);
            Assert.Equal(liveAircraft.TrueHeading, restoredAircraft.TrueHeading);
        }

        Assert.Null(liveAircraft.Ground.ParkingSpot);
    }

    /// <summary>A new taxi clearance while it waits is judged from the gate, as the first one was.</summary>
    [Theory]
    [InlineData("TAXI U T B C")]
    [InlineData("RTAXI TE U W")]
    public void NewTaxiWhileWaiting_IsJudgedFromTheGateAgain(string command)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        (CommandResult taxi, PilotTransmission readback) = SendAndHear(engine, Waiting, command);
        Assert.EndsWith($"({BlockedNote})", taxi.Message);
        Assert.EndsWith(", we're blocked by the aircraft at gate 27, we'll wait", readback.Text);
        engine.TickOneSecond();
        Assert.Equal("29", Aircraft(engine, Waiting).Ground.ParkingSpot);
        Assert.Equal(Blocker, Aircraft(engine, Waiting).Ground.AutoYieldTarget);
    }

    /// <summary>A TAXI no controller reads the answer of puts the blocked note on the amber line, once, and not on its own line.</summary>
    [Theory]
    [InlineData("WAIT 10 TAXI U W RWY 30", 0)]
    [InlineData(TaxiOut, 5)]
    public void DelayedTaxi_PutsTheBlockedNoteOnTheAmberLine(string command, int reactionDelaySeconds)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = Assert.IsType<SimScenarioState>(engine.Scenario);
        scenario.CommandRunDelayMinSeconds = reactionDelaySeconds;
        scenario.CommandRunDelayMaxSeconds = reactionDelaySeconds;
        List<string> warnings = [];
        engine.WarningEmitted += (callsign, warning) =>
        {
            if (callsign == Waiting)
            {
                warnings.Add(warning);
            }
        };
        CommandResult taxi = Send(engine, Waiting, command);
        Assert.DoesNotContain("the turn is blocked by", taxi.Message ?? "");
        for (int second = 0; second < 15; second++)
        {
            engine.TickOneSecond();
        }

        Output.WriteLine(string.Join(" | ", warnings));
        Assert.Equal(BlockedNote, Assert.Single(warnings, w => w.Contains("the turn is blocked by", StringComparison.Ordinal)));
        Assert.Equal("29", Aircraft(engine, Waiting).Ground.ParkingSpot);
    }

    /// <summary>A PUSHP the taxiway has no room for gets the planner's refusal, as from the gate, and leaves the taxi waiting.</summary>
    [Fact]
    public void PushPastWhileWaiting_IsJudgedAsFromTheGate()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        const string push = "PUSHP TE U FACE S";
        string? fromTheGate = engine.SendCommand(Waiting, push).Message;
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        CommandResult result = engine.SendCommand(Waiting, push);
        Assert.Equal("Unable, U is not behind us facing south", fromTheGate);
        Assert.Equal(fromTheGate, result.Message);
        engine.TickOneSecond();
        Assert.Equal(Blocker, Aircraft(engine, Waiting).Ground.AutoYieldTarget);
    }

    /// <summary>
    /// With SWA1905 on 27 and HAL47 on 30 both in the way of the turn off 29, the one met first is named, not the first callsign,
    /// and the other once it has left.
    /// </summary>
    [Fact]
    public void TwoBlockers_TheOneMetFirstInTheTurnIsNamed_ThenTheOther()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        engine.DeleteAircraft("SWA1391", "DEL");
        Send(engine, "HAL47", "WARPG @30");
        CommandResult taxi = Send(engine, Waiting, TaxiOut);
        Assert.EndsWith($"({BlockedNote})", taxi.Message);
        engine.TickOneSecond();
        Assert.Equal(Blocker, Aircraft(engine, Waiting).Ground.AutoYieldTarget);

        engine.DeleteAircraft(Blocker, "DEL");
        engine.TickOneSecond();
        Assert.Equal("HAL47", Aircraft(engine, Waiting).Ground.AutoYieldTarget);
        Assert.Equal("29", Aircraft(engine, Waiting).Ground.ParkingSpot);
    }

    /// <summary>An aircraft resting after its own push is not at its stand: the taxi does not wait on the stand for it.</summary>
    [Fact]
    public void NeighbourHoldingAfterItsPush_DoesNotMakeTheTaxiWaitOnItsStand()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState neighbour = Aircraft(engine, Blocker);
        Send(engine, Blocker, "PUSH");
        for (int second = 0; (second < 300) && (neighbour.Phases?.CurrentPhase is not HoldingAfterPushbackPhase); second++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingAfterPushbackPhase>(neighbour.Phases?.CurrentPhase);
        CommandResult taxi = Send(engine, Waiting, TaxiOut);
        Assert.EndsWith("(29 normally needs a push first)", taxi.Message);
        Assert.Null(Aircraft(engine, Waiting).Ground.ParkingSpot);
    }

    /// <summary>Commands that leave the aircraft waiting on its gate; all but a HOLD and a GIVEWAY let it taxi once the blocker is gone.</summary>
    [Theory]
    [InlineData("HOLD", false)]
    [InlineData("GIVEWAY SWA1391", false)]
    [InlineData(AutoTaxiOut, true)]
    [InlineData("HS W", true)]
    [InlineData("SPD 10", true)]
    [InlineData("CROSS 28L", true)]
    public void CommandWhileWaiting_KeepsTheWait(string command, bool taxisOnceTheBlockerIsGone)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        SendWhileWaiting(engine, command);
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("29", aircraft.Ground.ParkingSpot);
        Assert.Equal(Blocker, aircraft.Ground.AutoYieldTarget);

        engine.DeleteAircraft(Blocker, "DEL");
        Assert.Equal(taxisOnceTheBlockerIsGone, TaxisOut(engine, aircraft, start, LeftAnyStandFt));
        if (!taxisOnceTheBlockerIsGone)
        {
            // Held, it has not moved: it still waits on its gate, and goes on the RES now that nothing blocks the turn.
            Assert.True(WaitsOnStand(aircraft));
            Assert.Equal("29", aircraft.Ground.ParkingSpot);
            Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
            Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt));
        }
    }

    /// <summary>A BREAK makes the aircraft go with the blocker still there.</summary>
    [Fact]
    public void BreakWhileWaiting_EndsTheWait()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        SendWhileWaiting(engine, "BREAK");
        Assert.Null(aircraft.Ground.ParkingSpot);
        Assert.True(aircraft.GroundSpeed > 0.0);
    }

    /// <summary>A RES while it waits is refused, naming the aircraft it waits for, before the first detector pass as after it.</summary>
    [Theory]
    [InlineData("RES", 0)]
    [InlineData("RES", 1)]
    [InlineData("RES HS W", 1)]
    public void ResumeWhileWaiting_IsRefused_NamingTheBlocker(string command, int afterSeconds)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Waiting, TaxiOut);
        Tick(engine, afterSeconds);
        AircraftState aircraft = Aircraft(engine, Waiting);
        int bars = aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.Count;
        CommandResult result = engine.SendCommand(Waiting, command);
        Assert.False(result.Success);
        Assert.Equal("Unable, waiting for SWA1905 at 27", result.Message);
        Assert.Equal(bars, aircraft.Ground.AssignedTaxiRoute.HoldShortPoints.Count);
        AssertStillWaits(engine, aircraft, Blocker);
    }

    /// <summary>A RES after a HOLD or a GIVEWAY releases that alone: the aircraft goes on waiting, and a second RES is refused.</summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData("GIVEWAY SWA1391")]
    public void ResumeAfterAHoldWhileWaiting_ReleasesTheHold_AndTheWaitGoesOn(string hold)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        SendWhileWaiting(engine, hold);
        Assert.NotNull(aircraft.Ground.Hold);
        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        Assert.Null(aircraft.Ground.Hold);
        AssertStillWaits(engine, aircraft, Blocker);
        Assert.False(engine.SendCommand(Waiting, "RES").Success);

        engine.DeleteAircraft(Blocker, "DEL");
        Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt));
    }

    /// <summary>
    /// A BREAK while a HOLD or a GIVEWAY keeps the aircraft waiting is spent on the hold: it is refused, naming the aircraft it waits
    /// for, and arms nothing, so a RES afterwards releases the hold and the wait goes on.
    /// </summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData(GiveWay)]
    public void HoldThenBreakThenRes_KeepsWaiting(string hold)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        SendWhileWaiting(engine, hold);
        CommandResult result = engine.SendCommand(Waiting, "BREAK");
        Assert.False(result.Success);
        Assert.Equal("Unable, waiting for SWA1905 at 27", result.Message);
        Assert.Equal(0.0, aircraft.Ground.ConflictBreakRemainingSeconds);

        Tick(engine, 5);
        Assert.True(WaitsOnStand(aircraft));
        Assert.Equal(Blocker, aircraft.Ground.AutoYieldTarget);
        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        AssertStillWaits(engine, aircraft, Blocker);
    }

    /// <summary>A BREAK followed by a HOLD or a GIVEWAY is spent on the hold when the hold is given, as a BREAK given under it is.</summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData(GiveWay)]
    public void BreakThenHoldBeforeAPass_SpendsTheBreak(string hold)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        Assert.True(engine.SendCommand(Waiting, "BREAK").Success);
        Assert.True(engine.SendCommand(Waiting, hold).Success);
        Assert.Equal(0.0, aircraft.Ground.ConflictBreakRemainingSeconds);
        engine.TickOneSecond();
        Assert.Equal(Blocker, aircraft.Ground.AutoYieldTarget);

        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        AssertStillWaits(engine, aircraft, Blocker);
    }

    /// <summary>A BREAK, a HOLD or GIVEWAY and a RES with no pass between: the hold spent the break, so the RES leaves the wait on.</summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData(GiveWay)]
    public void BreakHoldThenResBeforeAPass_KeepsWaiting(string hold)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        Assert.True(engine.SendCommand(Waiting, "BREAK").Success);
        Assert.True(engine.SendCommand(Waiting, hold).Success);
        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        AssertStillWaits(engine, aircraft, Blocker);
    }

    /// <summary>A BREAK, a HOLD and a push with no pass between: the hold spent the break, so the tow carries none.</summary>
    [Fact]
    public void BreakHoldThenPush_TheTowCarriesNoBreak()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        Assert.True(engine.SendCommand(Waiting, "BREAK").Success);
        Assert.True(engine.SendCommand(Waiting, "HOLD").Success);
        Send(engine, Waiting, "PUSH TE");
        Assert.Equal(0.0, aircraft.Ground.ConflictBreakRemainingSeconds);
    }

    /// <summary>A BREAK under a HOLD while the blocker is under a tug, before any pass: it names the blocker, no longer at a stand.</summary>
    [Fact]
    public void BreakWhileHeldAndTheBlockerUnderATug_NamesTheBlocker()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Waiting, TaxiOut);
        Send(engine, Waiting, "HOLD");
        Send(engine, Blocker, "PUSH TE");
        CommandResult result = engine.SendCommand(Waiting, "BREAK");
        Assert.False(result.Success);
        Assert.Equal("Unable, waiting for SWA1905 at 27", result.Message);
    }

    /// <summary>A BREAK under a HOLD once the blocker is deleted, before the next pass: nothing blocks the turn, so it asks for the RES.</summary>
    [Fact]
    public void BreakWhileHeldJustAfterTheBlockerLeft_AsksForRes()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        SendWhileWaiting(engine, "HOLD");
        engine.DeleteAircraft(Blocker, "DEL");
        CommandResult result = engine.SendCommand(Waiting, "BREAK");
        Assert.False(result.Success);
        Assert.Equal("Unable, holding; RES to taxi", result.Message);
    }

    /// <summary>A RES once the blocker is deleted, before the next pass: nothing blocks the turn, so the RES ends the wait.</summary>
    [Fact]
    public void ResumeJustAfterTheBlockerLeft_Taxis()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        engine.DeleteAircraft(Blocker, "DEL");
        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        Assert.Equal(0.0, aircraft.Ground.ConflictBreakRemainingSeconds);
        Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt));
    }

    /// <summary>
    /// A RES with a hold short once the blocker is deleted, before the next pass: nothing blocks the turn, so it is the ordinary RES,
    /// hold short applied.
    /// </summary>
    [Fact]
    public void ResumeWithAHoldShortJustAfterTheBlockerLeft_AppliesTheHoldShort()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        engine.DeleteAircraft(Blocker, "DEL");
        Send(engine, Waiting, "RES HS W");
        Assert.Equal(0.0, aircraft.Ground.ConflictBreakRemainingSeconds);
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(route.HoldShortPoints, h => (h.Reason == HoldShortReason.ExplicitHoldShort) && (h.TargetName == "W"));
    }

    /// <summary>
    /// A RES right after a restore, before the taxi has built the turn it waits for again: the wait as last judged stands, so the RES
    /// is refused naming the blocker, and the aircraft does not move.
    /// </summary>
    [Fact]
    public void ResumeRightAfterARestore_IsRefused_NamingTheBlocker()
    {
        if ((Build(TrainingFixtures.IdA) is not { } live) || (Build(TrainingFixtures.IdA) is not { } restored))
        {
            return;
        }

        Send(live, Waiting, TaxiOut);
        live.TickOneSecond();
        restored.RestoreFromSnapshot(WithoutPlayback(RoundTrip(live.CaptureSnapshot()), Waiting));
        AircraftState aircraft = Aircraft(restored, Waiting);
        CommandResult result = restored.SendCommand(Waiting, "RES");
        Assert.False(result.Success);
        Assert.Equal("Unable, waiting for SWA1905 at 27", result.Message);
        AssertStillWaits(restored, aircraft, Blocker);
    }

    /// <summary>A BREAK while held on the stand with nothing left in the turn is refused, asking for the RES that lets it taxi.</summary>
    [Fact]
    public void BreakWhileHeldAfterTheBlockerLeft_AsksForRes()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        SendWhileWaiting(engine, "HOLD");
        engine.DeleteAircraft(Blocker, "DEL");
        engine.TickOneSecond();
        CommandResult result = engine.SendCommand(Waiting, "BREAK");
        Assert.False(result.Success);
        Assert.Equal("Unable, holding; RES to taxi", result.Message);

        Assert.Equal("Resume taxi", Send(engine, Waiting, "RES").Message);
        Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt));
    }

    /// <summary>
    /// A BREAK under a HOLD given with the blocked TAXI, before any pass has named the blocker, names the aircraft the wait is for while
    /// it is still on its stand.
    /// </summary>
    [Fact]
    public void TaxiAndHoldBeforeAPass_BreakNamesTheBlocker()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Waiting, TaxiOut);
        Send(engine, Waiting, "HOLD");
        CommandResult result = engine.SendCommand(Waiting, "BREAK");
        Assert.False(result.Success);
        Assert.Equal("Unable, waiting for SWA1905 at 27", result.Message);
    }

    /// <summary>
    /// The wait outlasts the blocker's push: the aircraft stands still while the blocker is pushed, holds after its push and taxis
    /// off, and goes once the blocker is out of its turn, keeping the wingtip buffer from it as it taxis out.
    /// </summary>
    [Theory]
    [InlineData("PUSH TE", "Pushback")]
    [InlineData("PUSH", "Holding After Pushback, Pushback, Taxiing")]
    public void BlockerPushedAndTaxied_TheWaitLastsUntilItIsOutOfTheTurn(string push, string heldThrough)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        AircraftState blocker = Aircraft(engine, Blocker);
        LatLon start = aircraft.Position;
        double nose = aircraft.TrueHeading.Degrees;
        Send(engine, Waiting, TaxiOut);
        Tick(engine, 1);
        Send(engine, Blocker, push);
        var heldIn = new HashSet<string>(StringComparer.Ordinal);
        double closestFt = double.MaxValue;
        int? releasedAt = null;
        for (int second = 0; (second < 600) && (MovedFt(start, aircraft) <= LeftAnyStandFt); second++)
        {
            if ((blocker.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (second % 30 == 0))
            {
                Send(engine, Blocker, "TAXI TE U W RWY 30");
            }

            engine.TickOneSecond();
            if (aircraft.Ground.ParkingSpot is null)
            {
                releasedAt ??= second;
                closestFt = Math.Min(closestFt, GroundOutline.ClearanceBetween(aircraft, aTowedNoseFirst: false, blocker));
                continue;
            }

            heldIn.Add(blocker.Phases!.CurrentPhase!.Name);
            Assert.Equal(start, aircraft.Position);
            Assert.Equal(nose, aircraft.TrueHeading.Degrees);
            Assert.Equal(Blocker, aircraft.Ground.AutoYieldTarget);
        }

        Output.WriteLine(
            $"held in {string.Join(", ", heldIn.Order(StringComparer.Ordinal))}; released at {releasedAt} s, then no closer than {closestFt:F1} ft"
        );
        Assert.Equal(heldThrough, string.Join(", ", heldIn.Order(StringComparer.Ordinal)));
        Assert.NotNull(releasedAt);
        Assert.True(MovedFt(start, aircraft) > LeftAnyStandFt);
        Assert.True(closestFt >= FloorFt, $"outlines {closestFt:F1} ft apart");
    }

    /// <summary>The blocker warped away is out of the turn at once: the aircraft goes on the next pass.</summary>
    [Fact]
    public void BlockerWarpedAway_EndsTheWaitOnTheNextPass()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        SendWhileWaiting(engine, "SPD 10");
        Send(engine, Blocker, "WARPG @1");
        Tick(engine, 1);
        Assert.Null(Aircraft(engine, Waiting).Ground.ParkingSpot);
        Assert.Null(Aircraft(engine, Waiting).Ground.AutoYieldTarget);
    }

    /// <summary>A taxi given while the neighbour is being pushed does not wait on the stand: only an aircraft at its stand starts a wait.</summary>
    [Fact]
    public void NeighbourBeingPushed_DoesNotMakeTheTaxiWaitOnItsStand()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Blocker, "PUSH TE");
        Tick(engine, 10);
        Assert.IsType<PushbackPhase>(Aircraft(engine, Blocker).Phases?.CurrentPhase);
        Assert.EndsWith("(29 normally needs a push first)", Send(engine, Waiting, TaxiOut).Message);
        Assert.Null(Aircraft(engine, Waiting).Ground.ParkingSpot);
    }

    /// <summary>A restore in the middle of the blocker's push, or of its taxi away, releases at the second the live run does.</summary>
    [Theory]
    [InlineData("PUSH TE", "Pushback")]
    [InlineData("PUSH", "Taxiing")]
    public void RestoredWhileTheBlockerMoves_IsReleasedAsTheLiveRunIs(string push, string blockerPhase)
    {
        if ((Build(TrainingFixtures.IdA) is not { } live) || (Build(TrainingFixtures.IdA) is not { } restored))
        {
            return;
        }

        Send(live, Waiting, TaxiOut);
        Send(live, Blocker, push);
        AircraftState blocker = Aircraft(live, Blocker);
        bool taxied = false;
        for (int second = 0; (second < 600) && !((blocker.Phases?.CurrentPhase?.Name == blockerPhase) && (second > 20)); second++)
        {
            live.TickOneSecond();
            taxied = TaxiOnceHolding(live, taxied);
        }

        Assert.Equal(blockerPhase, blocker.Phases?.CurrentPhase?.Name);
        Assert.Equal("29", Aircraft(live, Waiting).Ground.ParkingSpot);
        restored.RestoreFromSnapshot(RoundTrip(live.CaptureSnapshot()));
        bool restoredTaxied = taxied;
        bool released = false;
        for (int second = 0; second < 400; second++)
        {
            taxied = TaxiOnceHolding(live, taxied);
            restoredTaxied = TaxiOnceHolding(restored, restoredTaxied);
            live.TickOneSecond();
            restored.TickOneSecond();
            Assert.Equal(Aircraft(live, Waiting).Ground.ParkingSpot, Aircraft(restored, Waiting).Ground.ParkingSpot);
            Assert.Equal(Aircraft(live, Waiting).Ground.AutoYieldTarget, Aircraft(restored, Waiting).Ground.AutoYieldTarget);
            if (Aircraft(live, Waiting).Ground.ParkingSpot is null)
            {
                released = true;
                break;
            }
        }

        Assert.True(released, "the live run never released the aircraft");
    }

    /// <summary>A scenario's own TAXI off a blocked stand waits like any other, and carries no note.</summary>
    [Fact]
    public void ScriptedTaxi_WaitsOnItsStand_WithNoNote()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        DispatchContext ctx = TestDispatch.Context(
            new Random(42),
            groundLayout: new TestAirportGroundData().GetLayout("OAK"),
            listAircraft: engine.World.GetSnapshot,
            isScenarioScripted: true
        );
        CommandResult taxi = CommandDispatcher.DispatchCompound(CommandParser.ParseCompound(TaxiOut).Value!, aircraft, ctx);
        Assert.True(taxi.Success, taxi.Message);
        Assert.DoesNotContain("push first", taxi.Message);
        Assert.DoesNotContain(aircraft.PendingWarnings, warning => warning.Contains("push first", StringComparison.Ordinal));
        AssertStillWaits(engine, aircraft, Blocker);
    }

    /// <summary>An arrival is not offered the gate of an aircraft waiting on it.</summary>
    [Fact]
    public void TheWaitingAircraftsGate_IsTakenForAnArrival()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        SendWhileWaiting(engine, "SPD 10");
        Assert.Contains("29", ArrivalParkingPicker.TakenSpots(engine.World.GetSnapshot(), "SWA999"));
        engine.DeleteAircraft(Blocker, "DEL");
        Tick(engine, 1);
        Assert.DoesNotContain("29", ArrivalParkingPicker.TakenSpots(engine.World.GetSnapshot(), "SWA999"));
    }

    /// <summary>A follow begun on the gate that loses its lead goes back to the taxi it replaced, and no longer counts as on the gate.</summary>
    [Fact]
    public void FollowBegunWhileWaiting_ThatResumesTheTaxi_LeavesTheGate()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        SendWhileWaiting(engine, "FOLLOWG SWA1391");
        engine.DeleteAircraft("SWA1391", "DEL");
        Tick(engine, 2);
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Ground.ParkingSpot);
    }

    /// <summary>A FOLLOWG or a WARPG replaces the taxi: no wait is left behind.</summary>
    [Theory]
    [InlineData("FOLLOWG SWA1391", "Following SWA1391", "29")]
    [InlineData("WARPG #932", "Holding In Position", null)]
    [InlineData("WARPG @30", "At Parking", "30")]
    public void CommandThatReplacesTheTaxi_LeavesNoWait(string command, string phase, string? stand)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        SendWhileWaiting(engine, command);
        Assert.Equal(phase, aircraft.Phases?.CurrentPhase?.Name);
        Assert.Equal(stand, aircraft.Ground.ParkingSpot);
        Assert.Null(aircraft.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// A PUSH under a GIVEWAY drops the give-way with the taxi it was for and the tow goes; under a HOLD the tow holds until the RES.
    /// </summary>
    [Theory]
    [InlineData("GIVEWAY SWA1391", true)]
    [InlineData("HOLD", false)]
    public void PushWhileWaitingUnderAHold_TheGiveWayGoesWithTheTaxi_AHoldHoldsTheTow(string hold, bool towGoes)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        SendWhileWaiting(engine, hold);
        Assert.NotNull(aircraft.Ground.Hold);
        Send(engine, Waiting, "PUSH TE");
        Assert.Equal(towGoes, aircraft.Ground.Hold is null);
        Tick(engine, 30);
        Assert.Equal(towGoes, MovedFt(start, aircraft) > 0.0);
        if (!towGoes)
        {
            Send(engine, Waiting, "RES");
            Tick(engine, 30);
            Assert.True(MovedFt(start, aircraft) > 0.0);
        }
    }

    /// <summary>
    /// The crew asked for pushback, got a TAXI it waits with, then the PUSH: the ready-to-taxi call is owed after the push as it is for
    /// the same push from the gate, second for second.
    /// </summary>
    [Fact]
    public void PushAfterABlockedTaxi_OwesTheAfterPushCallAsFromTheGate()
    {
        if ((Build(TrainingFixtures.IdA) is not { } waited) || (Build(TrainingFixtures.IdA) is not { } parked))
        {
            return;
        }

        AircraftState inWaited = Aircraft(waited, Waiting);
        AircraftState inParked = Aircraft(parked, Waiting);
        waited.TickOneSecond();
        parked.TickOneSecond();
        AskedForPushback(inWaited);
        AskedForPushback(inParked);
        Send(waited, Waiting, TaxiOut);
        waited.TickOneSecond();
        parked.TickOneSecond();
        Assert.True(WaitsOnStand(inWaited));
        Assert.Equal(InitialCallupPlan.AfterPush, inWaited.Ground.InitialCallup);

        Send(parked, Waiting, "PUSH TE");
        Send(waited, Waiting, "PUSH TE");
        Assert.Equal(InitialCallupPlan.AfterPush, inWaited.Ground.InitialCallup);
        Assert.Equal("29", inWaited.Ground.PushedBackFrom);
        bool called = false;
        bool calledFromTheGate = false;
        for (int second = 0; second < 300; second++)
        {
            waited.TickOneSecond();
            parked.TickOneSecond();
            Assert.Equal(CallupState(inParked), CallupState(inWaited));
            called |= inWaited.Ground.InitialCallupDecisionProcessed;
            calledFromTheGate |= inParked.Ground.InitialCallupDecisionProcessed;
        }

        Output.WriteLine($"after-push call made: {called}; {CallupState(inWaited)}");
        Assert.Equal(calledFromTheGate, called);
        Assert.Equal(CallupState(inParked), CallupState(inWaited));
    }

    /// <summary>The crew asked for pushback and got a TAXI it waited with: once the taxi goes, there is no push to call after.</summary>
    [Fact]
    public void BlockedTaxiThatGoes_OwesNoAfterPushCall()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        engine.TickOneSecond();
        AskedForPushback(aircraft);
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        Assert.Equal(InitialCallupPlan.AfterPush, aircraft.Ground.InitialCallup);
        engine.DeleteAircraft(Blocker, "DEL");
        engine.TickOneSecond();
        Assert.Null(aircraft.Ground.ParkingSpot);
        Assert.Equal(InitialCallupPlan.None, aircraft.Ground.InitialCallup);
    }

    /// <summary>
    /// One pass judges every waiting aircraft as the pass found it, whichever of two the list names first: SWA5456 on 29 waits for
    /// SWA1905 on 27, HAL47 on 30 is in its turn and waits for SWA5456 (no OAK pair waits for one blocker with one in the other's turn).
    /// With SWA1905 gone and HAL47 told to break, HAL47 goes, and SWA5456 waits for HAL47, still on its stand when the pass began.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnePass_JudgesEveryWaitingAircraftAsThePassFoundIt(bool laterFirst)
    {
        if ((Build(TrainingFixtures.IdA) is not { } engine) || (new TestAirportGroundData().GetLayout("OAK") is not { } layout))
        {
            return;
        }

        engine.DeleteAircraft("SWA1391", "DEL");
        Send(engine, "HAL47", "WARPG @30");
        Send(engine, Waiting, TaxiOut);
        Send(engine, "HAL47", AutoTaxiOut);
        engine.TickOneSecond();
        AircraftState first = Aircraft(engine, Waiting);
        AircraftState later = Aircraft(engine, "HAL47");
        Output.WriteLine($"{Waiting} waits for {WaitedFor(first)}, HAL47 for {WaitedFor(later)} (yield {later.Ground.AutoYieldTarget})");
        Assert.Equal(Blocker, WaitedFor(first));
        Assert.Equal(Waiting, WaitedFor(later));

        engine.DeleteAircraft(Blocker, "DEL");
        Send(engine, "HAL47", "BREAK");
        List<AircraftState> others = [.. engine.World.GetSnapshot().Where(other => (other != first) && (other != later))];
        GroundConflictDetector.ApplySpeedLimits(laterFirst ? [.. others, later, first] : [.. others, first, later], layout, 0);
        Assert.False(WaitsOnStand(later));
        Assert.Equal("HAL47", WaitedFor(first));
        Assert.Equal("HAL47", first.Ground.AutoYieldTarget);
    }

    /// <summary>A new taxi clearance given while the blocker is under a tug keeps the wait, as each pass does, and names the blocker.</summary>
    [Theory]
    [InlineData("TAXI U T B C")]
    [InlineData("RTAXI TE U W")]
    [InlineData(AutoTaxiOut)]
    public void NewTaxiWhileTheBlockerIsUnderATug_KeepsTheWait(string command)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        Send(engine, Blocker, "PUSH TE");
        Tick(engine, 5);
        Assert.IsType<PushbackPhase>(Aircraft(engine, Blocker).Phases?.CurrentPhase);
        CommandResult taxi = Send(engine, Waiting, command);
        Assert.EndsWith("(29 needs a push first: the turn is blocked by SWA1905)", taxi.Message);
        engine.TickOneSecond();
        Assert.Equal("29", Aircraft(engine, Waiting).Ground.ParkingSpot);
        Assert.Equal(Blocker, Aircraft(engine, Waiting).Ground.AutoYieldTarget);
    }

    /// <summary>
    /// The wait against the blocker at its stand, under a tug or gone, with no hold, a HOLD or a GIVEWAY, then a new TAXI, a RES or a
    /// PUSH. With the blocker gone and no hold the wait has already ended, so those three meet a taxiing aircraft and are not rows.
    /// </summary>
    public static TheoryData<string, string, string, string> WaitCases =>
        new()
        {
            { "stand", "", NewTaxi, "waits" },
            { "stand", "", "RES", "refused" },
            { "stand", "", "PUSH TE", "towed" },
            { "stand", "HOLD", NewTaxi, "waits" },
            { "stand", "HOLD", "RES", "waits" },
            { "stand", "HOLD", "PUSH TE", "tow held" },
            { "stand", GiveWay, NewTaxi, "waits" },
            { "stand", GiveWay, "RES", "waits" },
            { "stand", GiveWay, "PUSH TE", "towed" },
            { "tug", "", NewTaxi, "waits" },
            { "tug", "", "RES", "refused" },
            { "tug", "", "PUSH TE", "towed" },
            { "tug", "HOLD", NewTaxi, "waits" },
            { "tug", "HOLD", "RES", "waits" },
            { "tug", "HOLD", "PUSH TE", "tow held" },
            { "tug", GiveWay, NewTaxi, "waits" },
            { "tug", GiveWay, "RES", "waits" },
            { "tug", GiveWay, "PUSH TE", "towed" },
            { "gone", "HOLD", NewTaxi, "taxis" },
            { "gone", "HOLD", "RES", "taxis" },
            { "gone", "HOLD", "PUSH TE", "tow held" },
            { "gone", GiveWay, NewTaxi, "taxis" },
            { "gone", GiveWay, "RES", "taxis" },
            { "gone", GiveWay, "PUSH TE", "towed" },
            { "stand", "HOLD", "BREAK", "refused, pushable" },
            { "stand", GiveWay, "BREAK", "refused, pushable" },
        };

    [Theory]
    [MemberData(nameof(WaitCases))]
    public void WaitCase_BlockerByHoldByCommand(string blocker, string hold, string command, string outcome)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, Waiting);
        LatLon start = aircraft.Position;
        Send(engine, Waiting, TaxiOut);
        engine.TickOneSecond();
        if (hold.Length > 0)
        {
            Send(engine, Waiting, hold);
            engine.TickOneSecond();
        }

        StageBlocker(engine, blocker);
        CommandResult result = engine.SendCommand(Waiting, command);
        Output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        Assert.Equal(!outcome.StartsWith("refused", StringComparison.Ordinal), result.Success);
        AssertOutcome(engine, aircraft, start, outcome, blocker != "tug");
    }

    /// <summary>A neighbour's forced push past the waiting aircraft runs as past the parked one: a forced tow does not stop for either.</summary>
    [Theory]
    [InlineData("SWA1905", "PUSHF TE")]
    [InlineData("SWA1391", "PUSHF TE")]
    [InlineData("SWA1905", "PUSHMF #932 #931")]
    public void NeighboursForcedPush_PastTheWaitingAircraft_RunsAsPastAParkedOne(string pusher, string push)
    {
        if ((Build(TrainingFixtures.IdA) is not { } waited) || (Build(TrainingFixtures.IdA) is not { } parked))
        {
            return;
        }

        Send(waited, Waiting, TaxiOut);
        waited.TickOneSecond();
        parked.TickOneSecond();
        Send(parked, pusher, push);
        Send(waited, pusher, push);
        AircraftState inWaited = Aircraft(waited, pusher);
        AircraftState inParked = Aircraft(parked, pusher);
        LatLon start = inWaited.Position;
        for (int second = 0; (second < 120) && WaitsOnStand(Aircraft(waited, Waiting)); second++)
        {
            waited.TickOneSecond();
            parked.TickOneSecond();
            Assert.Equal(inParked.Position, inWaited.Position);
        }

        Output.WriteLine($"{pusher} moved {MovedFt(start, inWaited):F0} ft; {Waiting} still waits: {WaitsOnStand(Aircraft(waited, Waiting))}");
    }

    /// <summary>
    /// A landed aircraft handed straight to its pull-up taxi is on no stand: a gate name kept from a stand it left by a way that keeps it
    /// (FOLLOWG, CTOPP) is gone by then.
    /// </summary>
    [Fact]
    public void PullUpTaxiAfterLanding_CarriesNoGateItLeftBefore()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (
            (TestVnasData.NavigationDb is null)
            || (NavigationDatabase.Instance.GetRunway("OAK", "28L") is not { } runway)
            || (groundData.GetLayout("OAK") is not { } layout)
        )
        {
            return;
        }

        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        AircraftState aircraft = OnShortFinal(runway, layout);
        aircraft.Ground.ParkingSpot = "29";
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "yaat-396-pull-up",
            ScenarioName = "Pull-up after a landing",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoPullUpToParallel = true,
        };
        Send(engine, aircraft.Callsign, "CLAND");
        Send(engine, aircraft.Callsign, "EXIT G");
        for (int second = 0; (second < 500) && (aircraft.Phases?.CurrentPhase is not TaxiingPhase); second++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Ground.ParkingSpot);
    }

    private const string NewTaxi = "TAXI U T B C";
    private const string GiveWay = "GIVEWAY SWA1391";

    private static bool WaitsOnStand(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is TaxiingPhase { WaitsOnStand: true };

    private static string? WaitedFor(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase as TaxiingPhase)?.StandWaitFor;

    /// <summary>The crew asked for pushback from its gate: the after-push call is armed and not yet made.</summary>
    private static void AskedForPushback(AircraftState aircraft)
    {
        aircraft.Ground.InitialCallup = InitialCallupPlan.AfterPush;
        aircraft.Ground.InitialCallupDecisionProcessed = false;
        aircraft.Ground.HasAnnouncedReady = true;
    }

    private static (InitialCallupPlan Plan, bool Made, string? From, string? Spot) CallupState(AircraftState aircraft) =>
        (aircraft.Ground.InitialCallup, aircraft.Ground.InitialCallupDecisionProcessed, aircraft.Ground.PushedBackFrom, aircraft.Ground.PushEndSpot);

    private static void StageBlocker(SimulationEngine engine, string state)
    {
        if (state == "tug")
        {
            Assert.True(engine.SendCommand(Blocker, "PUSH TE").Success);
            Tick(engine, 5);
            Assert.IsType<PushbackPhase>(Aircraft(engine, Blocker).Phases?.CurrentPhase);
        }
        else if (state == "gone")
        {
            engine.DeleteAircraft(Blocker, "DEL");
            engine.TickOneSecond();
        }
    }

    private static void AssertOutcome(SimulationEngine engine, AircraftState aircraft, LatLon start, string outcome, bool towCanMove)
    {
        switch (outcome)
        {
            case "refused, pushable":
                Tick(engine, 2);
                Assert.Equal(start, aircraft.Position);
                Assert.Equal("29", aircraft.Ground.ParkingSpot);
                Assert.True(WaitsOnStand(aircraft));
                Assert.True(engine.SendCommand(Waiting, "PUSH TE").Success);
                break;
            case "waits" or "refused":
                Tick(engine, 2);
                Assert.Equal(start, aircraft.Position);
                Assert.Equal("29", aircraft.Ground.ParkingSpot);
                Assert.True(WaitsOnStand(aircraft));
                break;
            case "taxis":
                Assert.True(TaxisOut(engine, aircraft, start, LeftAnyStandFt));
                break;
            case "towed":
                Assert.Null(aircraft.Ground.Hold);
                Assert.Contains(aircraft.Phases!.Phases, p => p is PushbackPhase);
                Assert.DoesNotContain(aircraft.Phases.Phases, p => p is TaxiingPhase);
                Tick(engine, 30);
                Assert.True(!towCanMove || (MovedFt(start, aircraft) > 0.0));
                break;
            default:
                Tick(engine, 30);
                Assert.Equal(start, aircraft.Position);
                Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
                Assert.Contains(aircraft.Phases!.Phases, p => p is PushbackPhase);
                break;
        }
    }

    /// <summary>
    /// A C172 on a 1 nm final to <paramref name="runway"/>, through its landing and exit (staged as the parallel-crossing tests do).
    /// </summary>
    private static AircraftState OnShortFinal(RunwayInfo runway, AirportGroundLayout layout)
    {
        double reciprocal = (runway.TrueHeading.Degrees + 180) % 360;
        (double lat, double lon) = GeoMath.ProjectPointRaw(runway.ThresholdLatitude, runway.ThresholdLongitude, reciprocal, 1.0);
        var aircraft = new AircraftState
        {
            Callsign = "TST172",
            AircraftType = "C172",
            Position = new LatLon(lat, lon),
            TrueHeading = runway.TrueHeading,
            Altitude = runway.ElevationFt + 318,
            IndicatedAirspeed = 75,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "OAK",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Phases.Add(new RunwayExitPhase());
        aircraft.Phases.Add(new HoldingAfterExitPhase());
        aircraft.Ground.Layout = layout;
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return aircraft;
    }

    private static void SendWhileWaiting(SimulationEngine engine, string command)
    {
        Assert.True(engine.SendCommand(Waiting, TaxiOut).Success);
        engine.TickOneSecond();
        engine.SendCommand(Waiting, command);
        engine.TickOneSecond();
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            engine.TickOneSecond();
        }
    }

    private static void AssertStillWaits(SimulationEngine engine, AircraftState aircraft, string blocker)
    {
        LatLon before = aircraft.Position;
        Tick(engine, 20);
        Assert.Equal(before, aircraft.Position);
        Assert.Equal("29", aircraft.Ground.ParkingSpot);
        Assert.Equal(blocker, aircraft.Ground.AutoYieldTarget);
    }

    /// <summary>Taxis the pushed blocker off once, when it holds after its push; returns whether it has been.</summary>
    private static bool TaxiOnceHolding(SimulationEngine engine, bool taxied)
    {
        if (taxied || (Aircraft(engine, Blocker).Phases?.CurrentPhase is not HoldingAfterPushbackPhase))
        {
            return taxied;
        }

        Assert.True(engine.SendCommand(Blocker, "TAXI TE U W RWY 30").Success);
        return true;
    }

    private static List<TugMove> QueuedMoves(AircraftState aircraft) => [.. aircraft.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];

    /// <summary>
    /// <paramref name="snapshot"/> with no navigator playback left in <paramref name="callsign"/>'s phases, as a snapshot saved without
    /// one: the restored taxi has no turn built until its phase builds it again.
    /// </summary>
    private static StateSnapshotDto WithoutPlayback(StateSnapshotDto snapshot, string callsign)
    {
        JsonNode root = Assert.IsType<JsonObject>(JsonNode.Parse(JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default)));
        JsonObject aircraft = Assert.Single(
            Assert.IsType<JsonArray>(Member(root, "Aircraft")).OfType<JsonObject>(),
            a => string.Equals(Member(a, "Callsign")?.GetValue<string>(), callsign, StringComparison.Ordinal)
        );
        Assert.True(RemovePlayback(Member(aircraft, "Phases")) > 0);
        return Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(root.ToJsonString(), RecordingJsonOptions.Default));
    }

    private static JsonNode? Member(JsonNode node, string name) =>
        node.AsObject().FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Removes every non-null playback under <paramref name="node"/>; returns how many it removed.</summary>
    private static int RemovePlayback(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            return array.Sum(RemovePlayback);
        }

        if (node is not JsonObject obj)
        {
            return 0;
        }

        List<string> keys =
        [
            .. obj.Where(p => (p.Value is not null) && string.Equals(p.Key, "Playback", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key),
        ];
        keys.ForEach(key => obj.Remove(key));
        return keys.Count + obj.Sum(p => RemovePlayback(p.Value));
    }

    private static StateSnapshotDto RoundTrip(StateSnapshotDto snapshot) =>
        Assert.IsType<StateSnapshotDto>(
            JsonSerializer.Deserialize<StateSnapshotDto>(
                JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default),
                RecordingJsonOptions.Default
            )
        );
}
