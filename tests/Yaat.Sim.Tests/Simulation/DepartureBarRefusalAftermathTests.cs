using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// What a takeoff clearance refused at the bar (<see cref="DepartureBarRefusalTests"/>) leaves behind: the bars, the runway, the circuit and the
/// words as if it had not been given, and what it said kept for the simulated tower's next clearance.
/// </summary>
[Collection("NavDbMutator")]
public class DepartureBarRefusalAftermathTests
{
    private const string Words = "unable, traffic on the runway";
    private const string Ready = "ready for departure";
    private const string Readback = "cleared for takeoff";
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";

    public DepartureBarRefusalAftermathTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("LUAW", "CTO")]
    [InlineData("CTO", "CTO 250")]
    [InlineData("CTO", "CTO")]
    public void TwoClearancesOnTheWay_TheRefusalClosesTheBarAgain(string first, string second)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", first, 20);
        room.Send(Pilot, second);
        LineUpBeyond(room, room.DepartureBarOf(pilot), "28R");

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 90), "never got to the bar");
        DepartureBarRefusalTests.AssertRefused(room, pilot, "28R");
    }

    [Theory]
    [InlineData("LUAW", "CTO")]
    [InlineData("CTO", "CTO 250")]
    [InlineData("CTO", "CTO")]
    public void TwoClearancesOnTheWay_CancellingClosesTheBarAgain(string first, string second)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", first, 20);
        room.Send(Pilot, second);
        room.Send(Pilot, "CTOC");

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 90), "never got to the bar");
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
        Assert.False(hold.HoldShort.IsCleared);
    }

    [Fact]
    public void RefusedAtACrossingBar_DepartsFromTheRunwayItTaxisTo()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = RefusedAtACrossing(room, "TAXI F C 28R", "28L");
        Assert.Equal("28R", pilot.Phases?.AssignedRunway?.Designator);
        Assert.Equal("28R", RunwaySpawnCall.RunwayOf(pilot)?.Designator);
        Assert.Equal("28R", pilot.Procedure.DepartureRunway);

        room.TickUntil(() => false, 30);
        Assert.Empty(room.Cleared);
        room.Send(Pilot, "CROSS 28L");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 400), $"never took off: {pilot.Phases?.CurrentPhase?.Name}, {room.Heard(Pilot)}");
        Assert.Equal(1, room.TimesSaid(Pilot, "Cleared for takeoff, runway 28R"));
    }

    [Theory]
    [InlineData("CTO 250", "at the bar")]
    [InlineData("CTO MRT", "at the bar")]
    [InlineData("CTO MRC", "at the bar")]
    [InlineData("CTO 250 050", "at the bar")]
    [InlineData("CTO MRC 030", "at the bar")]
    [InlineData("CTO 250", "on the way")]
    [InlineData("CTO MRT", "on the way")]
    [InlineData("CTO MRC 030", "on the way")]
    [InlineData("CTO 250 050", "restored")]
    [InlineData("CTO MRT", "restored")]
    public void SimulatedTower_ClearsAgainWithWhatTheRefusedClearanceSaid(string clearance, string how)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        if (how == "on the way")
        {
            AircraftState taxiing = room.TaxiVia(Pilot, "TAXI A L 28R", clearance, 20);
            LineUpBeyond(room, room.DepartureBarOf(taxiing), "28R");
            Assert.True(room.TickUntil(() => taxiing.Phases?.CurrentPhase is HoldingShortPhase, 90), "never held at the bar");
        }
        else
        {
            RefusedAtTheBar(room, clearance);
        }

        if (how == "restored")
        {
            room.Engine.RestoreFromSnapshot(room.Engine.CaptureSnapshot());
        }

        room.TickUntil(() => false, 30);
        Assert.Empty(room.Cleared);
        SfoDepartureRoom.MakeDue(room.Aircraft(Other), room.Now, released: true);
        Assert.True(room.TickUntil(() => room.Cleared.Contains(Pilot), 300), $"never cleared: {room.ReasonToWait(room.Aircraft(Pilot), "28R")}");

        ClearedForTakeoffCommand said = CommandParser
            .ParseCompound(clearance, null)
            .Value!.Blocks.SelectMany(block => block.Commands)
            .OfType<ClearedForTakeoffCommand>()
            .Single();
        AircraftState pilot = room.Aircraft(Pilot);
        Assert.Equal(said.Departure, pilot.Phases!.Phases.OfType<TakeoffPhase>().Single().Departure);
        Assert.Equal(said.AssignedAltitude, pilot.Targets.AssignedAltitude);
        Assert.Null(pilot.Ground.RefusedTakeoffAtSeconds);
    }

    [Fact]
    public void AClearanceAPersonGives_SaysItsOwn()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = RefusedAtTheBar(room, "CTO 250");
        SendTheOneAheadOff(room);
        room.Send(Pilot, "CTO");

        Assert.IsType<DefaultDeparture>(pilot.Phases!.Phases.OfType<TakeoffPhase>().Single().Departure);
        Assert.Null(pilot.Ground.RefusedTakeoffAtSeconds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RpoRoom_NoReadyCallsAwayFromTheDepartureBar(bool crosses)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: false);
        AircraftState pilot = RefusedAtACrossing(room, "TAXI A L 28R", "1L");
        if (crosses)
        {
            room.Send(Pilot, "CROSS 1L");
            Assert.Null(pilot.Ground.RefusedTakeoffAtSeconds);
            Assert.True(
                room.TickUntil(() => (pilot.Phases?.CurrentPhase is HoldingShortPhase hold) && IsBarOf(hold.HoldShort, "1R"), 120),
                "never held at the next bar"
            );
        }

        room.TickUntil(() => false, 250);
        Assert.True(room.TimesSaid(Pilot, Ready) == 0, $"heard: {room.Heard(Pilot)}");
    }

    [Fact]
    public void ANewTaxiClearance_EndsWhatTheRefusalStoodFor()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = RefusedAtTheBar(room, "CTO");
        room.Send(Pilot, "TAXIAUTO 1L");
        TaxiUpToTheDepartureBar(room, pilot);
        room.LineUpAt(Other, "28R", 2500);
        room.TickUntil(() => false, 60);
        Assert.Null(room.ReasonToWait(pilot, "1L"));
        Assert.Empty(room.Cleared);
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
    }

    [Theory]
    [InlineData("CTO MRT")]
    [InlineData("CTO MLT 28L")]
    [InlineData("CTO MRT 28R 015")]
    [InlineData("CTO MRC")]
    public void RefusedCircuit_LeavesNoneBehind(string clearance)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = RefusedAtTheBar(room, clearance);
        AssertNoCircuit(pilot);
        Assert.Equal("28R", pilot.Phases?.AssignedRunway?.Designator);
        Assert.Null(pilot.Phases?.DepartureRunway);

        SendTheOneAheadOff(room);
        room.Send(Pilot, "CTO");
        AssertNoCircuit(pilot);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), "never took off on the new clearance");
        AssertNoCircuit(pilot);
    }

    [Theory]
    [InlineData("CTO")]
    [InlineData("CTO MRT 28L")]
    public void RefusingAtTheBar_SaysOnlyThat(string clearance)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", 2500);
        room.TickUntil(() => false, 30);
        string before = room.Heard(Pilot);
        room.Send(Pilot, clearance);
        room.TickUntil(() => false, 60);

        Assert.Equal(Words + ".", room.Heard(Pilot)[before.Length..].Trim(' ', '|'));
        Assert.Null(room.Engine.World.Frequency(SimulationWorld.DefaultFrequencyKey).AwaitingReadbackFrom);
    }

    /// <summary>The pilot takes the clearance up after a reaction delay: its readback waits for the frequency by then, or has been said.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void RefusingAfterAReactionDelay_DropsTheReadbackStillQueued(bool frequencyIsBusy, int readbacks)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", 2500);
        room.TickUntil(() => false, 30);
        room.Engine.Scenario!.CommandRunDelayMinSeconds = 5;
        room.Engine.Scenario!.CommandRunDelayMaxSeconds = 5;
        FrequencyState frequency = room.Engine.World.Frequency(SimulationWorld.DefaultFrequencyKey);
        if (frequencyIsBusy)
        {
            string line = string.Join(' ', Enumerable.Repeat("traffic", 100));
            frequency.Enqueue(new PilotTransmission("UAL900", line, line, PilotResponder.SourceResponse, PilotTransmissionKind.SayReadback, 20));
            room.Engine.TickOneSecond();
        }

        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoffAtSeconds is not null, 10), "never refused");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Words) > 0, 120), $"heard: {room.Heard(Pilot)}");
        Assert.True(readbacks == room.TimesSaid(Pilot, Readback), $"heard: {room.Heard(Pilot)}");
        Assert.Null(frequency.AwaitingReadbackFrom);
    }

    /// <summary>A transmission that holds a part back still numbers its read-back as its takeoff clearance.</summary>
    [Theory]
    [InlineData("CTO, WAIT 5 FH 200")]
    [InlineData("WAIT 5 CTO")]
    public void RefusingAClearanceOfAWaitingTransmission_DropsTheReadbackStillQueued(string command)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = BehindTheOneAheadOnABusyFrequency(room, 0);
        room.Send(Pilot, command);
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 20), "never refused");
        room.TickUntil(() => false, 200);

        Assert.True(room.TimesSaid(Pilot, Words) == 1, $"heard: {room.Heard(Pilot)}");
        // The terminal also reports the clearance as the wait expires, which is not the pilot's read-back.
        Assert.True(room.TimesSaid(Pilot, Readback) == room.TimesSaid(Pilot, "[Deferred]"), $"heard: {room.Heard(Pilot)}");
    }

    [Fact]
    public void RefusingOnTheWay_KeepsTheReadback()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", "CTO", 20);
        LineUpBeyond(room, room.DepartureBarOf(pilot), "28R");

        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Words) > 0, 120), $"heard: {room.Heard(Pilot)}");
        Assert.Equal(1, room.TimesSaid(Pilot, Readback));
    }

    [Theory]
    [InlineData("CTO 250")]
    [InlineData("CTO MRT")]
    [InlineData("CTO MLT 28L")]
    [InlineData("CTO MRC 030")]
    public void RestoredBetweenTheClearanceAndTheRefusal_KeepsWhatItSaid(string clearance)
    {
        if (RefusedRecord(clearance, restored: false) is not { } control || RefusedRecord(clearance, restored: true) is not { } restored)
        {
            return;
        }

        Assert.Equal(control.Record.Departure, restored.Record.Departure);
        Assert.Equal(control.Record.AssignedAltitude, restored.Record.AssignedAltitude);
        AssertNoCircuit(restored.Pilot);
    }

    [Fact]
    public void RestoredBeforeAHelicopterRefuses_KeepsWhatItSaid()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.Aircraft(Pilot).AircraftType = "EC35";
        DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", 2500);
        room.TickUntil(() => false, 30);
        room.Send(Pilot, "CTO 250");
        Assert.Contains(room.Aircraft(Pilot).Phases!.Phases, phase => phase is HelicopterTakeoffPhase);
        room.Engine.RestoreFromSnapshot(room.Engine.CaptureSnapshot());
        AircraftState pilot = room.Aircraft(Pilot);
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 10), $"never refused: {room.Heard(Pilot)}");

        Assert.Equal(SaidBy("CTO 250").Departure, pilot.Ground.RefusedTakeoff!.Departure);
    }

    [Theory]
    [InlineData("CTO 250", "10L", false)]
    [InlineData("CTO MLT 28L", "10L", false)]
    [InlineData("CTO 250", "28R", true)]
    public void RunwayAssignedAfterARefusal_DropsWhatWasSaidForTheOtherEnd(string clearance, string runway, bool kept)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = RefusedAtTheBar(room, clearance);
        RefusedTakeoff before = pilot.Ground.RefusedTakeoff!;
        room.Send(Pilot, $"RWY {runway}");

        RefusedTakeoff expected = kept ? before : new RefusedTakeoff(before.AtSeconds, new DefaultDeparture(), AssignedAltitude: null);
        Assert.Equal(expected, pilot.Ground.RefusedTakeoff);
    }

    /// <summary>Two clearances under a reaction delay: the first is refused, the one ahead leaves, and the second is flown.</summary>
    [Fact]
    public void RefusingTheFirstClearance_LeavesTheSecondsReadback()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = BehindTheOneAheadOnABusyFrequency(room, 5);
        room.Send(Pilot, "CTO");
        room.TickUntil(() => false, 3);
        room.Send(Pilot, "CTO 250");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 10), "never refused");
        SetDelay(room, 0);
        room.Send(Other, "CTO");

        Assert.True(room.TickUntil(() => Math.Abs(pilot.MagneticHeading.Degrees - 250) < 3, 300), $"never flew 250: {room.Heard(Pilot)}");
        Assert.True(room.TimesSaid(Pilot, Words) == 1, $"heard: {room.Heard(Pilot)}");
        Assert.True(room.TimesSaid(Pilot, Readback) == 1, $"heard: {room.Heard(Pilot)}");
        Assert.True(room.TimesSaid(Pilot, "250") == 1, $"heard: {room.Heard(Pilot)}");
    }

    [Fact]
    public void RefusingAtTheBar_LeavesTheReadbackOfAnEarlierClearance()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        KeepTheFrequencyBusy(room, 300);
        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", "CTO", 20);
        LineUpBeyond(room, room.DepartureBarOf(pilot), "28R");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 90), "never held at the bar");
        Assert.True(room.TimesSaid(Pilot, Readback) == 0, $"the frequency was not busy: {room.Heard(Pilot)}");
        double firstRefusal = pilot.Ground.RefusedTakeoffAtSeconds!.Value;
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoffAtSeconds > firstRefusal, 10), "never refused again");
        room.TickUntil(() => false, 300);

        Assert.True(room.TimesSaid(Pilot, Readback) == 1, $"heard: {room.Heard(Pilot)}");
    }

    [Fact]
    public void RefusingAfterARestore_DropsTheReadbackStillQueued()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        BehindTheOneAheadOnABusyFrequency(room, 5);
        room.Send(Pilot, "CTO");
        room.Engine.TickOneSecond();
        room.Engine.RestoreFromSnapshot(room.Engine.CaptureSnapshot());
        Assert.True(room.TickUntil(() => room.Aircraft(Pilot).Ground.RefusedTakeoff is not null, 10), "never refused");
        room.TickUntil(() => false, 200);

        Assert.True(room.TimesSaid(Pilot, Words) == 1, $"heard: {room.Heard(Pilot)}");
        Assert.True(room.TimesSaid(Pilot, Readback) == 0, $"heard: {room.Heard(Pilot)}");
    }

    /// <summary>The record of <paramref name="clearance"/> refused at the bar of 28R, restored before the tick that refuses or not.</summary>
    private static (AircraftState Pilot, RefusedTakeoff Record)? RefusedRecord(string clearance, bool restored)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return null;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        room.Send(Pilot, "TAXI A L 28R");
        TaxiUpToTheDepartureBar(room, pilot);
        LineUpBeyond(room, room.DepartureBarOf(pilot), "28R");
        room.Engine.TickOneSecond();
        room.Send(Pilot, clearance);
        Assert.Null(pilot.Ground.RefusedTakeoff);
        if (restored)
        {
            room.Engine.RestoreFromSnapshot(room.Engine.CaptureSnapshot());
            pilot = room.Aircraft(Pilot);
        }

        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 10), $"never refused: {room.Heard(Pilot)}");
        return (pilot, pilot.Ground.RefusedTakeoff!);
    }

    private static ClearedForTakeoffCommand SaidBy(string clearance) =>
        CommandParser.ParseCompound(clearance, null).Value!.Blocks.SelectMany(block => block.Commands).OfType<ClearedForTakeoffCommand>().Single();

    /// <summary>A solo room's departure at the bar of 28R, one lined up ahead, the frequency busy and every command run after a delay.</summary>
    private static AircraftState BehindTheOneAheadOnABusyFrequency(SfoDepartureRoom room, int delaySeconds)
    {
        room.StaffTheTower(solo: true);
        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", 2500);
        room.TickUntil(() => false, 30);
        SetDelay(room, delaySeconds);
        KeepTheFrequencyBusy(room, 100);
        return pilot;
    }

    private static void SetDelay(SfoDepartureRoom room, int seconds)
    {
        room.Engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        room.Engine.Scenario!.CommandRunDelayMaxSeconds = seconds;
    }

    private static void KeepTheFrequencyBusy(SfoDepartureRoom room, int words)
    {
        string line = string.Join(' ', Enumerable.Repeat("traffic", words));
        room.Engine.World.Frequency(SimulationWorld.DefaultFrequencyKey)
            .Enqueue(new PilotTransmission("UAL900", line, line, PilotResponder.SourceResponse, PilotTransmissionKind.SayReadback, 20));
        room.Engine.TickOneSecond();
    }

    /// <summary>The pilot, taxied to the bar of 28R at L, has refused <paramref name="clearance"/> there for the one lined up ahead.</summary>
    private static AircraftState RefusedAtTheBar(SfoDepartureRoom room, string clearance)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        room.Send(Pilot, "TAXI A L 28R");
        TaxiUpToTheDepartureBar(room, pilot);
        LineUpBeyond(room, room.DepartureBarOf(pilot), "28R");
        room.Engine.TickOneSecond();
        room.Send(Pilot, clearance);
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoffAtSeconds is not null, 10), $"never refused: {room.Heard(Pilot)}");
        return pilot;
    }

    /// <summary>Puts the aircraft just before the departure bar of its route, every crossing behind it, and lets it stop there.</summary>
    private static void TaxiUpToTheDepartureBar(SfoDepartureRoom room, AircraftState pilot)
    {
        pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.ForEach(point => point.IsCleared = point.Reason != HoldShortReason.DestinationRunway);
        SfoDepartureRoom.PutBefore(pilot, room.DepartureBarOf(pilot), 5);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the bar");
    }

    /// <summary>
    /// The pilot, on the route of <paramref name="taxi"/>, has refused a takeoff clearance off <paramref name="crossed"/> given at its bar there,
    /// for one lined up on it.
    /// </summary>
    private static AircraftState RefusedAtACrossing(SfoDepartureRoom room, string taxi, string crossed)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        room.Send(Pilot, taxi);
        HoldShortPoint bar = pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.First(point =>
            (point.Reason == HoldShortReason.RunwayCrossing) && IsBarOf(point, crossed)
        );
        SfoDepartureRoom.PutBefore(pilot, room.Layout.Nodes[bar.NodeId], 5);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the crossing");
        LineUpBeyond(room, room.Layout.Nodes[bar.NodeId], crossed);
        room.Engine.TickOneSecond();
        room.Send(Pilot, $"CTO {crossed}");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoffAtSeconds is not null, 10), $"never refused: {room.Heard(Pilot)}");
        return pilot;
    }

    private static bool IsBarOf(HoldShortPoint point, string designator) => RunwayIdentifier.Parse(point.TargetName!).Contains(designator);

    private static void LineUpBeyond(SfoDepartureRoom room, GroundNode bar, string designator) =>
        room.LineUpAt(Other, designator, GateTraffic.AlongFt(bar.Position, SfoDepartureRoom.Runway(designator)) + 1500);

    private static void SendTheOneAheadOff(SfoDepartureRoom room)
    {
        AircraftState ahead = room.Aircraft(Other);
        room.Send(Other, "CTO");
        Assert.True(room.TickUntil(() => !ahead.IsOnGround, 120), "the one ahead never took off");
    }

    private static void AssertNoCircuit(AircraftState pilot)
    {
        Assert.Null(pilot.Phases!.TrafficDirection);
        Assert.Null(pilot.Phases.PatternRunway);
        Assert.Null(pilot.Pattern.TrafficDirection);
        Assert.Null(pilot.Pattern.AltitudeOverrideFt);
        Assert.DoesNotContain(pilot.Phases.Phases, phase => phase is UpwindPhase or CrosswindPhase or DownwindPhase or PatternExitPhase);
    }
}
