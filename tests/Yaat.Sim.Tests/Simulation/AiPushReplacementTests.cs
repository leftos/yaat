using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-2675: an AI-issued pushback inside its reaction delay is replaced by a newer accepted pushback (AI's or the RPO's)
/// and withdrawn by an accepted AI hold position; RPO-issued pushes keep today's behaviour.
/// </summary>
public class AiPushReplacementTests
{
    private static readonly AiPositionConfig AiGround = new(
        ControlRole.Ground,
        TrackOwner.CreateNonNas("OAK_GND"),
        Tcp: null,
        "OAK_GND",
        "OAK_GND",
        "Oakland Ground",
        "ZOA",
        ["OAK"]
    );

    public AiPushReplacementTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static SimulationEngine BuildEngine(int minDelay, int maxDelay, int rngSeed = 42)
    {
        var engine = new SimulationEngine(new NullGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = rngSeed,
                OriginalScenarioJson = "{}",
                CommandRunDelayMinSeconds = minDelay,
                CommandRunDelayMaxSeconds = maxDelay,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(rngSeed);
        return engine;
    }

    private static AircraftState AddParked(SimulationEngine engine, string callsign = "N152SP")
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(090),
            IsOnGround = true,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan(),
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        aircraft.Ground.ParkingSpot = "S7";
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static void TickToDeferredFire(SimulationEngine engine, int delay) => Tick(engine, delay + 2);

    [Fact]
    public void AiPushThenAiPush_OnlyTheSecondTowHappens()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Tick(engine, 4);
        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH TAIL W").Success);

        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.Equal("PUSH TAIL W", pending.SourceText);
        Assert.True(pending.IsReactionDelay);
        Assert.True(pending.IsScenarioScripted);

        // The old push's 6 s delay runs out at t=6, while the replacement fires at t=10: nothing starts at t=8.
        Tick(engine, 4);
        Assert.IsType<AtParkingPhase>(aircraft.Phases?.CurrentPhase);

        Tick(engine, 4);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void AiPushThenRpoPush_OnlyTheRpoTowHappens()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Assert.True(engine.SendCommand(aircraft.Callsign, "PUSH TAIL W").Success);

        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.Equal("PUSH TAIL W", pending.SourceText);
        Assert.True(pending.IsReactionDelay);
        Assert.False(pending.IsScenarioScripted);

        TickToDeferredFire(engine, 6);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void RpoPushThenRpoPush_BothFireInOrder()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);
        List<TerminalEntry> entries = [];
        engine.TerminalEntryEmitted += entries.Add;

        Assert.True(engine.SendCommand(aircraft.Callsign, "PUSH FACE E").Success);
        Assert.True(engine.SendCommand(aircraft.Callsign, "PUSH").Success);

        Assert.Equal(2, aircraft.DeferredDispatches.Count);
        Assert.Equal("PUSH FACE E", aircraft.DeferredDispatches[0].SourceText);
        Assert.Equal("PUSH", aircraft.DeferredDispatches[1].SourceText);
        Assert.All(aircraft.DeferredDispatches, deferred => Assert.False(deferred.IsScenarioScripted));

        TickToDeferredFire(engine, 6);

        Assert.Empty(aircraft.DeferredDispatches);
        PushbackPhase push = Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        // The first push started the tow; the second, fired after it, was refused as a non-facial amendment.
        Assert.Equal(TugGoalKind.Facing, push.Amendment?.GoalKind);
        Assert.Contains(entries, entry => entry.Message.Contains("only face/tail amendment accepted", StringComparison.Ordinal));
    }

    [Fact]
    public void AiPushThenRefusedAiPush_TheFirstStillFires()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        CommandResult refused = engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH @S7 FACE E");

        Assert.False(refused.Success);
        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.Equal("PUSH FACE E", pending.SourceText);

        TickToDeferredFire(engine, 6);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void AiPush_ThenDelayZero_ImmediateAiPush_TheFirstNeverFires()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);
        List<TerminalEntry> entries = [];
        engine.TerminalEntryEmitted += entries.Add;

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Assert.Single(aircraft.DeferredDispatches);

        engine.Scenario!.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;
        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH TAIL W").Success);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);

        Tick(engine, 10);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.DoesNotContain(entries, entry => entry.Message.Contains("could not apply", StringComparison.Ordinal));
    }

    [Fact]
    public void AiPushThenAiHoldPosition_PushWithdrawn_AircraftStaysParked()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);
        LatLon start = aircraft.Position;

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Assert.Single(aircraft.DeferredDispatches);
        CommandResult hold = engine.DispatchAiCommand(AiGround, aircraft.Callsign, "HP");
        Assert.True(hold.Success, hold.Message);

        Assert.DoesNotContain(aircraft.DeferredDispatches, ActionArms.IsPendingAiPush);

        Tick(engine, 10);
        Assert.IsType<AtParkingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(start, aircraft.Position);
    }

    [Fact]
    public void RpoHoldPositionThenRpoPush_TheTowMoves()
    {
        SimulationEngine engine = BuildEngine(0, 0);
        AircraftState aircraft = AddParked(engine);
        LatLon start = aircraft.Position;
        Assert.True(engine.SendCommand(aircraft.Callsign, "HP").Success);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);

        CommandResult push = engine.SendCommand(aircraft.Callsign, "PUSH FACE E");

        Assert.True(push.Success, push.Message);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Ground.Hold);
        for (int second = 0; (second < 120) && (GeoMath.DistanceNm(start, aircraft.Position) * GeoMath.FeetPerNm <= 1.0); second++)
        {
            Tick(engine, 1);
        }

        double movedFt = GeoMath.DistanceNm(start, aircraft.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt > 1.0, $"the tow moved {movedFt:F1} ft off the stand");
    }

    [Fact]
    public void RpoPushThenHoldPositionThenPushFace_TheTowMoves()
    {
        SimulationEngine engine = BuildEngine(0, 0);
        AircraftState aircraft = AddParked(engine);
        LatLon start = aircraft.Position;
        Assert.True(engine.SendCommand(aircraft.Callsign, "PUSH FACE E").Success);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(engine.SendCommand(aircraft.Callsign, "HP").Success);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);

        CommandResult amend = engine.SendCommand(aircraft.Callsign, "PUSH FACE N");

        Assert.True(amend.Success, amend.Message);
        Assert.Null(aircraft.Ground.Hold);
        for (int second = 0; (second < 120) && (GeoMath.DistanceNm(start, aircraft.Position) * GeoMath.FeetPerNm <= 1.0); second++)
        {
            Tick(engine, 1);
        }

        double movedFt = GeoMath.DistanceNm(start, aircraft.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt > 1.0, $"the amended tow moved {movedFt:F1} ft off the stand");
    }

    [Fact]
    public void AiPushThenAiStandby_PushStillFires()
    {
        SimulationEngine engine = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(engine);

        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Assert.True(engine.DispatchAiCommand(AiGround, aircraft.Callsign, "STBY").Success);

        DeferredDispatch pending = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(ActionArms.IsPendingAiPush(pending));

        Tick(engine, 8);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void AiPushReplacement_ReplaysAndRestoresIdentically()
    {
        SimulationEngine live = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(live);
        Assert.True(live.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Tick(live, 4);
        Assert.True(live.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH TAIL W").Success);
        Assert.Equal("PUSH TAIL W", Assert.Single(aircraft.DeferredDispatches).SourceText);

        List<RecordedCommand> recorded = [.. live.Scenario!.ActionLog.OfType<RecordedCommand>()];
        Assert.Equal(2, recorded.Count);
        Assert.All(recorded, command => Assert.Equal(6.0, command.ReactionDelaySeconds));
        Assert.All(recorded, command => Assert.Equal(AiConnectionId.Format("OAK_GND"), command.ConnectionId));

        StateSnapshotDto snapshot = live.CaptureSnapshot();
        Tick(live, 8);
        AircraftState liveEnd = live.FindAircraft(aircraft.Callsign)!;
        TowState expected = Observe(liveEnd);
        Assert.Equal("Pushback", expected.Phase);

        // Snapshot restored mid-delay: the pending replacement survives and fires the same tow.
        live.RestoreFromSnapshot(snapshot);
        Assert.Equal("PUSH TAIL W", Assert.Single(live.FindAircraft(aircraft.Callsign)!.DeferredDispatches).SourceText);
        Tick(live, 8);
        AssertSameTow(expected, Observe(live.FindAircraft(aircraft.Callsign)!));

        // Replay with a different delay setting still honours the recorded 6 s baked on each command.
        SimulationEngine replay = BuildEngine(2, 2);
        AircraftState replayed = AddParked(replay);
        replay.Actions.Apply(recorded[0]);
        Assert.Equal(6.0, Assert.Single(replayed.DeferredDispatches).RemainingSeconds);
        Tick(replay, 4);
        replay.Actions.Apply(recorded[1]);
        DeferredDispatch pendingReplay = Assert.Single(replayed.DeferredDispatches);
        Assert.Equal("PUSH TAIL W", pendingReplay.SourceText);
        Assert.Equal(6.0, pendingReplay.RemainingSeconds);
        Tick(replay, 8);
        AssertSameTow(expected, Observe(replay.FindAircraft(aircraft.Callsign)!));
    }

    [Fact]
    public void AiHoldPositionWithdrawal_ReplaysAndRestoresIdentically()
    {
        SimulationEngine live = BuildEngine(6, 6);
        AircraftState aircraft = AddParked(live);
        LatLon start = aircraft.Position;
        Assert.True(live.DispatchAiCommand(AiGround, aircraft.Callsign, "PUSH FACE E").Success);
        Tick(live, 4);
        CommandResult hold = live.DispatchAiCommand(AiGround, aircraft.Callsign, "HP");
        Assert.True(hold.Success, hold.Message);
        Assert.DoesNotContain(aircraft.DeferredDispatches, ActionArms.IsPendingAiPush);

        List<RecordedCommand> recorded = [.. live.Scenario!.ActionLog.OfType<RecordedCommand>()];
        Assert.Equal(["PUSH FACE E", "HP"], recorded.Select(command => command.Command));
        StateSnapshotDto snapshot = live.CaptureSnapshot();

        Tick(live, 10);
        AircraftState liveEnd = live.FindAircraft(aircraft.Callsign)!;
        Assert.IsType<AtParkingPhase>(liveEnd.Phases?.CurrentPhase);

        live.RestoreFromSnapshot(snapshot);
        Assert.DoesNotContain(live.FindAircraft(aircraft.Callsign)!.DeferredDispatches, ActionArms.IsPendingAiPush);
        Tick(live, 10);
        AircraftState restoredEnd = live.FindAircraft(aircraft.Callsign)!;
        Assert.IsType<AtParkingPhase>(restoredEnd.Phases?.CurrentPhase);
        AssertSameParked(start, restoredEnd);
        Assert.Equal(liveEnd.Ground.Hold, restoredEnd.Ground.Hold);

        SimulationEngine replay = BuildEngine(2, 2);
        AircraftState replayed = AddParked(replay);
        replay.Actions.Apply(recorded[0]);
        Tick(replay, 4);
        replay.Actions.Apply(recorded[1]);
        AircraftState replayPending = replay.FindAircraft(aircraft.Callsign)!;
        Assert.DoesNotContain(replayPending.DeferredDispatches, ActionArms.IsPendingAiPush);
        Tick(replay, 10);
        AircraftState replayEnd = replay.FindAircraft(aircraft.Callsign)!;
        Assert.IsType<AtParkingPhase>(replayEnd.Phases?.CurrentPhase);
        AssertSameParked(start, replayEnd);
        Assert.Equal(liveEnd.Ground.Hold, replayEnd.Ground.Hold);
    }

    private static void AssertSameParked(LatLon start, AircraftState aircraft)
    {
        Assert.Equal(start.Lat, aircraft.Position.Lat, 9);
        Assert.Equal(start.Lon, aircraft.Position.Lon, 9);
    }

    private static TowState Observe(AircraftState aircraft) =>
        new(
            aircraft.Phases?.CurrentPhase?.Name ?? "(none)",
            aircraft.Position.Lat,
            aircraft.Position.Lon,
            aircraft.TrueHeading.Degrees,
            (aircraft.Phases?.CurrentPhase as PushbackPhase)?.EndTaxiway
        );

    private static void AssertSameTow(TowState expected, TowState actual)
    {
        Assert.Equal(expected.Phase, actual.Phase);
        Assert.Equal(expected.Latitude, actual.Latitude, 9);
        Assert.Equal(expected.Longitude, actual.Longitude, 9);
        Assert.Equal(expected.HeadingDeg, actual.HeadingDeg, 4);
        Assert.Equal(expected.EndTaxiway, actual.EndTaxiway);
    }

    private sealed record TowState(string Phase, double Latitude, double Longitude, double HeadingDeg, string? EndTaxiway);
}
