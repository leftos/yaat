using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A departure whose line-up or takeoff clearance the controller took back with CTOC, HS or HOLD gets no automatic clearance until the controller
/// has a word for it again: RES, LUAW, CTO or a new taxi. At SFO, where the student works ground and the tower is simulated.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerAwaitsAWordTests
{
    private const string Pilot = "SWA200";
    private const string Ahead = "SWA300";
    private const string StaysShort = "Resume, holding short of runway 28R";
    private const string Refused = "holding short of destination runway 28R — RES does not apply (issue CTO or LUAW)";

    /// <summary>Longer than any delay of an automatic clearance.</summary>
    private const int WatchedSeconds = 120;

    public SimulatedTowerAwaitsAWordTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("CTOC", "RES")]
    [InlineData("CTOC", "LUAW")]
    [InlineData("CTOC", "CTO")]
    [InlineData("CTOC", "TAXI L 28R")]
    [InlineData("HOLD", "RES")]
    public void OneTheTowerCleared_TakenBack_GoesOnlyAfterAWord(string takesBack, string word)
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        // Within the second it is cleared in, since it starts to line up by the end of it.
        SfoDepartureRoom.MakeDue(room.Aircraft(Pilot), room.Now, released: false);
        room.Engine.ProcessDueDepartures();
        Assert.Equal([Pilot], room.Cleared);
        room.Send(Pilot, takesBack);
        AssertStays(room, WatchedSeconds);

        room.Send(Pilot, word);
        AssertDeparts(room, word);
    }

    [Theory]
    [InlineData("HS 28R")]
    [InlineData("HOLD")]
    [InlineData("CTOC")]
    public void ALineUpTakenBack_GoesOnlyAfterAWord(string takesBack)
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        room.Send(Pilot, "LUAW");
        room.Send(Pilot, takesBack);
        AssertStays(room, WatchedSeconds);

        room.Send(Pilot, "RES");
        AssertDeparts(room, "RES");
    }

    [Theory]
    [InlineData("CTOC")]
    [InlineData("HS 28R")]
    public void AClearanceThatWaited_TakenBack_GoesOnlyAfterAWord(string takesBack)
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        room.Send(Pilot, "WAIT 60 CTO 28R");
        room.Send(Pilot, takesBack);
        AssertStays(room, WatchedSeconds);

        room.Send(Pilot, "RES");
        AssertDeparts(room, "RES");
    }

    /// <summary>A runway spawn with no preset, whose clearance would come by itself at its lined-up call point.</summary>
    [Fact]
    public void ARunwaySpawnLinedUp_TakenBack_IsNotClearedAtItsCallPoint()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.LineUpAt(Pilot, "28R", 300);
        pilot.Ground.InitialCallupDecisionProcessed = false;
        pilot.Ground.ReleasedAtSpawnGate = false;
        pilot.HasAnnouncedLinedUpReady = false;
        room.Send(Pilot, "CTOC");

        bool went = room.TickUntil(
            () => pilot.Phases?.CurrentPhase is not LinedUpAndWaitingPhase,
            (int)LinedUpAndWaitingPhase.LinedUpReadyDelaySeconds + 30
        );
        Assert.False(went, $"went with no word: {room.Heard(Pilot)}");
        Assert.Equal(0, room.TimesSaid(Pilot, "[Auto]"));

        room.Send(Pilot, "CTO");
        AssertDeparts(room, "CTO");
    }

    [Fact]
    public void AReleasedOne_TakenBack_GoesOnlyAfterAWord()
    {
        if (AtTheBar(released: true) is not { } room)
        {
            return;
        }

        room.Send(Pilot, "LUAW");
        room.Send(Pilot, "CTOC");
        AssertStays(room, WatchedSeconds);
        Assert.True(room.Aircraft(Pilot).Ground.ReleasedForDeparture, "the release was lost");

        room.Send(Pilot, "RES");
        AssertDeparts(room, "RES");
        Assert.Contains("[HFR] Released", room.Heard(Pilot), StringComparison.Ordinal);
    }

    [Fact]
    public void AVfrDepartureAtAFieldWithNoTower_TakenBackAfterItRefused_GoesByItselfOnlyAfterAWord()
    {
        if (SfoDepartureRoom.LoadAt("FHB", ["GA1", "GA2", "GA3", "GA3"], null) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "31", 0);
        pilot.FlightPlan.FlightRules = "VFR";
        room.LineUpAt(Ahead, "31", 2000);
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 10), $"never refused: {room.Heard(Pilot)}");
        room.Send(Pilot, "WAIT 200 CTO");
        room.Send(Pilot, "CTOC");
        room.Engine.RemoveFromWorld(Ahead);
        AssertStays(room, WatchedSeconds);

        room.Send(Pilot, "RES");
        AssertDeparts(room, "RES");
        Assert.Equal(1, room.TimesSaid(Pilot, "[Auto] Untowered field"));
    }

    [Fact]
    public void ThePilotsOwnRefusal_NeedsNoWord()
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        room.LineUpAt(Ahead, "28R", GateTraffic.AlongFt(room.DepartureBarOf(pilot).Position, SfoDepartureRoom.Runway("28R")) + 1500);
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 20), $"never refused: {room.Heard(Pilot)}");
        Assert.False(pilot.Ground.AwaitsWordAfterTakeBack);

        room.Engine.RemoveFromWorld(Ahead);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 240), $"never cleared again: {room.Heard(Pilot)}");
        Assert.Equal([Pilot], room.Cleared);
    }

    [Fact]
    public void AResumeThatWaits_CountsWhenItIsCarriedOut()
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        room.Send(Pilot, "LUAW");
        room.Send(Pilot, "CTOC");
        room.Send(Pilot, "WAIT 60 RES");
        AssertStays(room, 58);
        Assert.True(room.Aircraft(Pilot).Ground.AwaitsWordAfterTakeBack);

        AssertDeparts(room, "WAIT 60 RES");
    }

    [Fact]
    public void RestoredWhileItWaits_ItStillWaits()
    {
        if (AtTheBar(released: false) is not { } room)
        {
            return;
        }

        room.Send(Pilot, "LUAW");
        room.Send(Pilot, "CTOC");
        string json = JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        Assert.True(room.Aircraft(Pilot).Ground.AwaitsWordAfterTakeBack);
        AssertStays(room, WatchedSeconds);

        room.Send(Pilot, "RES");
        AssertDeparts(room, "RES");
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    public void AResumeAtTheBar_IsTakenOnlyInASoloRoomAfterATakeBack(bool solo, bool holds, bool takenBack)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo);
        AircraftState pilot = room.HoldShortAt(Pilot, "28R", room.Bar("28R", 500));
        if (takenBack)
        {
            room.Send(Pilot, "LUAW");
            room.Send(Pilot, holds ? "HOLD" : "CTOC");
        }

        bool isTaken = solo && takenBack;
        CommandResult result = room.Engine.SendCommand(Pilot, "RES");
        Assert.Equal((isTaken, isTaken ? StaysShort : Refused), (result.Success, result.Message));
        Assert.Equal(takenBack && !isTaken, pilot.Ground.AwaitsWordAfterTakeBack);
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
        Assert.Null(pilot.Ground.Hold);
        if (isTaken)
        {
            PilotTransmission readback = pilot.PendingPilotTransmissions.Last(static line => line.Kind == PilotTransmissionKind.Readback);
            Assert.Contains("28R", readback.Text, StringComparison.Ordinal);
            Assert.Contains("two eight right", readback.SpeechText, StringComparison.Ordinal);
        }
    }

    /// <summary>The departure, due for its automatic clearance, at the bar of 28R at L; null when the room cannot be loaded.</summary>
    private static SfoDepartureRoom? AtTheBar(bool released)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return null;
        }

        room.Send(Pilot, "TAXI A L 28R");
        AircraftState pilot = room.Aircraft(Pilot);
        pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.ForEach(static point => point.IsCleared = point.Reason != HoldShortReason.DestinationRunway);
        SfoDepartureRoom.PutBefore(pilot, room.DepartureBarOf(pilot), 5);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the bar");
        SfoDepartureRoom.MakeDue(pilot, room.Now + 1, released);
        return room;
    }

    private static void AssertStays(SfoDepartureRoom room, int seconds)
    {
        int cleared = room.Cleared.Count;
        bool went = room.TickUntil(
            () => (room.Cleared.Count > cleared) || (room.Aircraft(Pilot).Phases?.CurrentPhase is not HoldingShortPhase),
            seconds
        );
        Assert.False(went, $"went with no word: {room.Heard(Pilot)}");
    }

    private static void AssertDeparts(SfoDepartureRoom room, string word)
    {
        if (word == "LUAW")
        {
            Assert.True(room.TickUntil(() => room.Aircraft(Pilot).Phases?.CurrentPhase is LinedUpAndWaitingPhase, 120), room.Heard(Pilot));
            return;
        }

        Assert.True(room.TickUntil(() => !room.Aircraft(Pilot).IsOnGround, 300), $"never took off after {word}: {room.Heard(Pilot)}");
    }
}
