using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Held short of J at OAK and held for release, <c>CROSS 28R; CTO 28L</c>: the queued takeoff clearance carries the crossing, which an HS of 28R
/// takes off it.
/// </summary>
public class ClearedRunwayCarriedCrossingTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    private const string CrossingCancelled = "Cancelled whole by the hold short: CROSS 28R";

    /// <summary>The snapshot is taken and restored nowhere, before the HS, or after it.</summary>
    [Theory]
    [InlineData("nowhere")]
    [InlineData("before the HS")]
    [InlineData("after the HS")]
    public void HoldShortOf28R_TakesTheCrossingOffTheQueuedTakeoffClearance(string restored)
    {
        (SimulationEngine engine, List<string> heard) = WaitingWithTheCrossing();
        CommandBlock given = QueuedClearance(engine);
        RestoreIf(restored == "before the HS", engine);
        Assert.NotEmpty(EntriesOnto28R(engine));
        Assert.All(EntriesOnto28R(engine), static entry => Assert.True(entry is { Crosses: true, CanBeCancelled: true }));

        CommandResult holdShort = engine.SendCommand(Callsign, "HS 28R");
        Assert.True(holdShort.Success, holdShort.Message);
        engine.TickOneSecond();
        Assert.Single(heard, static line => line.Contains(CrossingCancelled, StringComparison.Ordinal));
        RestoreIf(restored == "after the HS", engine);
        Assert.Empty(EntriesOnto28R(engine));
        CommandBlock left = QueuedClearance(engine);
        Assert.Null(left.CrossingsClearedInTransmission);
        Assert.Equal(
            (given.Description, given.SourceCommandText, given.TransmissionId, given.GivenInTransmission),
            (left.Description, left.SourceCommandText, left.TransmissionId, left.GivenInTransmission)
        );
        Assert.True(left.WaitingForRelease);

        Assert.True(engine.SendCommand(Callsign, $"REL {Callsign}").Success);
        RunwayInfo runway = Runway28R();
        for (int second = 0; second < 90; second++)
        {
            engine.TickOneSecond();
            AircraftState aircraft = engine.FindAircraft(Callsign)!;
            Assert.False(RunwayOccupancy.IsOnPavement(aircraft, runway), $"on 28R {second} s after the release: {string.Join(" | ", heard)}");
        }

        Assert.Contains(heard, static line => line.Contains("need to cross runway 28R", StringComparison.Ordinal));
        Assert.True(IsHoldingShortOf(engine.FindAircraft(Callsign)!, "J"), "left the hold short of J");
    }

    [Fact]
    public void HoldShortOfAnotherRunway_LeavesTheCrossing()
    {
        (SimulationEngine engine, List<string> heard) = WaitingWithTheCrossing();

        engine.SendCommand(Callsign, "HS 33");
        engine.TickOneSecond();

        Assert.DoesNotContain(heard, static line => line.Contains("Cancelled whole", StringComparison.Ordinal));
        Assert.NotEmpty(EntriesOnto28R(engine));
    }

    [Fact]
    public void HoldShortOf28R_LeavesASecondRunwayTheClearanceCarries()
    {
        (SimulationEngine engine, _) = WaitingWithTheCrossing();
        QueuedClearance(engine).CrossingsClearedInTransmission = ["28R", "33"];

        Assert.True(engine.SendCommand(Callsign, "HS 28R").Success);

        Assert.Equal(["33"], QueuedClearance(engine).CrossingsClearedInTransmission);
    }

    private (SimulationEngine Engine, List<string> Heard) WaitingWithTheCrossing()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        List<string> heard = [];
        engine.TerminalEntryEmitted += entry => heard.Add(entry.Message);
        engine.WarningEmitted += (_, warning) => heard.Add(warning);
        engine.FindAircraft(Callsign)!.Ground.HeldForRelease = true;
        SendCto(engine, "CROSS 28R; CTO 28L");
        TickUnableHoldCheck(engine);
        Assert.Equal(["28R"], QueuedClearance(engine).CrossingsClearedInTransmission);
        return (engine, heard);
    }

    private static CommandBlock QueuedClearance(SimulationEngine engine) =>
        Assert.Single(engine.FindAircraft(Callsign)!.Queue.Blocks, static block => !block.IsApplied);

    private static void RestoreIf(bool restores, SimulationEngine engine)
    {
        if (!restores)
        {
            return;
        }

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        engine.TickOneSecond();
    }

    private static IReadOnlyList<ClearedRunwayEntry> EntriesOnto28R(SimulationEngine engine)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        return ClearedRunwayEntry.Of(aircraft, Runway28R(), aircraft.Ground.Layout!, waitingPilot: "", engine.Scenario!.SoloTrainingMode);
    }

    private static RunwayInfo Runway28R() => NavigationDatabase.Instance.GetRunway("OAK", "28R")!;
}
