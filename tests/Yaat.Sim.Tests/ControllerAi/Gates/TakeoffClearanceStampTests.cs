using System.Text.Json;
using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>
/// What a takeoff clearance records for the landing gate: when it was given, and whether the wait in position behind it is one the clearance
/// put in by itself. Both survive a snapshot and go when the clearance is withdrawn.
/// </summary>
[Collection("NavDbMutator")]
public class TakeoffClearanceStampTests
{
    private const string Heavy = "UAL900";
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";

    public TakeoffClearanceStampTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("at the bar")]
    [InlineData("lined up")]
    [InlineData("taxiing")]
    public void Clearance_StampsTheSecondItIsGiven(string place)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        Assert.Null(room.Aircraft(Pilot).Ground.TakeoffClearedAtSeconds);
        AircraftState pilot = Cleared(room, Pilot, place);

        Assert.Equal(room.Now, pilot.Ground.TakeoffClearedAtSeconds);
    }

    [Fact]
    public void ASecondClearance_OverwritesTheStamp()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = Cleared(room, Pilot, "taxiing");
        double first = room.Now;
        room.TickUntil(() => false, 3);
        room.Send(Pilot, "CTO");

        Assert.True(room.Now > first);
        Assert.Equal(room.Now, pilot.Ground.TakeoffClearedAtSeconds);
    }

    [Fact]
    public void ADelayedClearance_StampsWhenItTakesEffect()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.Engine.Scenario!.CommandRunDelayMinSeconds = 5;
        room.Engine.Scenario.CommandRunDelayMaxSeconds = 5;
        double issued = room.Now;
        room.Send(Pilot, "CTO");

        Assert.Null(pilot.Ground.TakeoffClearedAtSeconds);
        Assert.True(room.TickUntil(() => pilot.Ground.TakeoffClearedAtSeconds is not null, 15), "the clearance never took effect");
        Assert.True(pilot.Ground.TakeoffClearedAtSeconds >= issued + 5);
    }

    [Fact]
    public void AClearanceFiredFromTheQueue_StampsTheSecondItFires()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        double issued = room.Now;
        AircraftState pilot = TaxiingWithAQueuedClearance(room);
        Assert.Null(pilot.Ground.TakeoffClearedAtSeconds);

        Assert.True(room.TickUntil(() => pilot.Ground.TakeoffClearedAtSeconds is not null, 900), $"never fired: {room.Heard(Pilot)}");
        double stamp = pilot.Ground.TakeoffClearedAtSeconds!.Value;

        Assert.True(stamp > issued + 1, $"stamped {stamp}, issued {issued}");
        Assert.InRange(stamp, room.Now - 1, room.Now);
    }

    [Fact]
    public void ARewindBeforeTheQueuedClearanceFires_GivesTheSameStampAndState()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        _ = TaxiingWithAQueuedClearance(room);
        room.TickUntil(() => false, 5);
        string queued = Serialize(room);
        Assert.True(room.TickUntil(() => room.Aircraft(Pilot).Ground.TakeoffClearedAtSeconds is not null, 900), "never fired");
        double? stamp = room.Aircraft(Pilot).Ground.TakeoffClearedAtSeconds;
        double firedAt = room.Now;
        string live = Serialize(room);

        room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(queued, RecordingJsonOptions.Default)!);
        Assert.True(room.TickUntil(() => room.Now >= firedAt, 900), "never got back");

        Assert.Equal(stamp, room.Aircraft(Pilot).Ground.TakeoffClearedAtSeconds);
        Assert.Equal(live, Serialize(room));
    }

    [Fact]
    public void APresetClearance_Stamps()
    {
        SimulationEngine engine = LandingGateTests.Load(
            "SFO",
            LandingGateTests.Spawn(
                Pilot,
                "B738",
                """{ "type": "OnRunway", "runway": "28R" }""",
                """{ "id": "p1", "command": "CTO", "timeOffset": 0 }"""
            )
        );

        Assert.NotNull(engine.FindAircraft(Pilot)!.Ground.TakeoffClearedAtSeconds);
    }

    [Fact]
    public void ASimulatedTowerClearance_Stamps()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        SfoDepartureRoom.MakeDue(pilot, room.Now + 1, released: false);

        Assert.True(room.TickUntil(() => room.Cleared.Contains(Pilot), 30), $"never cleared: {room.Heard(Pilot)}");
        Assert.NotNull(pilot.Ground.TakeoffClearedAtSeconds);
    }

    [Fact]
    public void ARefusalAtTheBar_ClearsTheStamp()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = Cleared(room, Pilot, "at the bar");
        room.LineUpAt(Other, "28R", GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway("28R")) + 1500);
        room.Engine.TickOneSecond();

        Assert.NotNull(pilot.Ground.RefusedTakeoff);
        Assert.Null(pilot.Ground.TakeoffClearedAtSeconds);
    }

    [Theory]
    [InlineData(Pilot, "lined up")]
    [InlineData(Pilot, "taxiing")]
    [InlineData(Pilot, "lining up")]
    [InlineData(Heavy, "lining up")]
    [InlineData(Pilot, "lifting off vertically")]
    [InlineData(Pilot, "running up")]
    public void Cancelling_ClearsTheStamp(string callsign, string place)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = Cleared(room, callsign, place);
        Assert.NotNull(pilot.Ground.TakeoffClearedAtSeconds);
        room.Send(callsign, "CTOC");

        Assert.Null(pilot.Ground.TakeoffClearedAtSeconds);
        // A wait already behind the aircraft, as in the run-up, is history.
        PhaseList phases = pilot.Phases!;
        Assert.DoesNotContain(phases.Phases.Skip(phases.CurrentIndex), phase => phase is LinedUpAndWaitingPhase { BuiltForTakeoff: true });
    }

    [Fact]
    public void ARejectedTakeoff_KeepsTheStamp()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = Cleared(room, Pilot, "at the bar");
        Assert.True(room.TickUntil(() => (pilot.Phases?.CurrentPhase is TakeoffPhase) && (pilot.GroundSpeed > 30), 200), "never rolled");
        double? stamp = pilot.Ground.TakeoffClearedAtSeconds;
        room.Send(Pilot, "CTOC");

        Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(stamp, pilot.Ground.TakeoffClearedAtSeconds);
    }

    [Fact]
    public void ASnapshotMidLineUp_KeepsBoth_AndARewindGivesTheSameState()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = Cleared(room, Heavy, "lining up");
        room.TickUntil(() => false, 3);
        double? stamp = pilot.Ground.TakeoffClearedAtSeconds;
        string midLineUp = Serialize(room);
        room.TickUntil(() => false, 5);
        string later = Serialize(room);

        room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(midLineUp, RecordingJsonOptions.Default)!);

        AircraftState restored = room.Aircraft(Heavy);
        Assert.Equal(stamp, restored.Ground.TakeoffClearedAtSeconds);
        Assert.True(restored.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single().BuiltForTakeoff);
        Assert.Equal(midLineUp, Serialize(room));
        room.TickUntil(() => false, 5);
        Assert.Equal(later, Serialize(room));
    }

    [Fact]
    public void WhileAtTheirDefaults_NeitherIsWritten()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.LineUpAt(Pilot, "28R", 0);
        string json = Serialize(room);

        Assert.DoesNotContain("TakeoffClearedAtSeconds", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BuiltForTakeoff", json, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Near its departure bar on the taxi, every crossing cleared, with a takeoff clearance queued behind the taxi.</summary>
    private static AircraftState TaxiingWithAQueuedClearance(SfoDepartureRoom room)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        room.Send(Pilot, "TAXIAUTO 28R; CTO");
        pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.ForEach(point => point.IsCleared = point.Reason != HoldShortReason.DestinationRunway);
        SfoDepartureRoom.PutBefore(pilot, room.DepartureBarOf(pilot), 30);
        return pilot;
    }

    private static string Serialize(SfoDepartureRoom room) => JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);

    /// <summary>The departure, given its takeoff clearance at <paramref name="place"/> and, where the place says so, ticked on to it.</summary>
    private static AircraftState Cleared(SfoDepartureRoom room, string callsign, string place)
    {
        switch (place)
        {
            case "taxiing":
                return room.TaxiTowards(callsign, "28R", "CTO", 20);
            case "lined up":
                AircraftState linedUp = room.LineUpAt(callsign, "28R", 0);
                room.Send(callsign, "CTO");
                return linedUp;
        }

        AircraftState pilot = room.Aircraft(callsign);
        bool vertical = place == "lifting off vertically";
        bool runUp = place == "running up";
        pilot.AircraftType = vertical ? "EC35" : (runUp ? "F16" : pilot.AircraftType);
        _ = DepartureBarRefusalTests.AtTheBar(room, callsign, "28R", 0);
        room.Send(callsign, "CTO");
        if (place == "at the bar")
        {
            return pilot;
        }

        Func<bool> there = place switch
        {
            "lifting off vertically" => () => pilot.Phases?.CurrentPhase is HelicopterTakeoffPhase,
            "running up" => () => pilot.Phases?.CurrentPhase is TakeoffPhase { RunUpRemainingSeconds: > 0 },
            _ => () => pilot.Phases?.CurrentPhase is LineUpPhase,
        };
        Assert.True(room.TickUntil(there, 200), $"never {place}: {pilot.Phases?.CurrentPhase?.Name}");
        return pilot;
    }
}
