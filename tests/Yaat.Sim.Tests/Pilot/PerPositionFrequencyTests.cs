using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// One frequency per position: an aircraft's lines drain onto the frequency of the position it is tuned to, so one
/// position's exchange never holds another's pilots, a transfer releases the controller-response gate the pilot held on
/// its old frequency, and an aircraft that leaves the world releases its gates at once.
/// </summary>
public sealed class PerPositionFrequencyTests
{
    private const string PositionA = "OAK_GND";
    private const string PositionB = "OAK_TWR";
    private const string ApproachPosition = "NCT_4U";

    private static readonly PilotSpeechText ReadyToTaxi = new(
        "Oakland Ground, november two zero zero bravo bravo, ready to taxi.",
        "Oakland Ground, november two zero zero bravo bravo, ready to taxi."
    );

    [Fact]
    public void AwaitedReadback_OnOnePosition_DoesNotHoldAnotherPositionsReadyCall()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState awaited = NewAircraft("N100AA", PositionA);
        AircraftState other = NewAircraft("N200BB", PositionB);
        world.AddAircraft(other);
        world.AddAircraft(awaited);

        world.ExpectPilotReadback(PositionA, [Readback("N100AA")], elapsedSeconds: 10);
        QueueReadyCall(other);

        List<PilotTransmission> drained = world.DrainReadyPilotTransmissions(elapsedSeconds: 12, rngSeed: 1, studentPosition: null);

        Assert.Equal("N200BB", Assert.Single(drained).Callsign);
        Assert.Equal("N100AA", world.Frequency(PositionA).AwaitingReadbackFrom);
        Assert.Null(world.Frequency(PositionB).AwaitingReadbackFrom);
    }

    [Fact]
    public void AwaitedReadback_OnTheSamePosition_HoldsTheReadyCall()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState awaited = NewAircraft("N100AA", PositionA);
        AircraftState other = NewAircraft("N200BB", PositionA);
        world.AddAircraft(other);
        world.AddAircraft(awaited);

        world.ExpectPilotReadback(PositionA, [Readback("N100AA")], elapsedSeconds: 10);
        QueueReadyCall(other);

        Assert.Empty(world.DrainReadyPilotTransmissions(elapsedSeconds: 12, rngSeed: 1, studentPosition: null));
    }

    /// <summary>
    /// The student speaks on the student's frequency whatever the pilot is tuned to: a student instruction to a pilot still
    /// tuned to the position that owns its track is metered there and its read-back awaited there.
    /// </summary>
    [Fact]
    public void StudentInstruction_ToAPilotTunedToAnotherPosition_IsMeteredAndReadBackOnTheStudentsFrequency()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 10) };
        engine.Scenario!.StudentPosition = TrackOwner.CreateStars(PositionB, "OAK", 3, "T");
        var approach = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");
        AircraftState aircraft = NewAircraft("N100AA", tunedTo: null);
        aircraft.Track.Owner = approach;
        aircraft.TunedPosition = approach;
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand("N100AA", "DM 050");

        Assert.True(result.Success, result.Message);
        Assert.NotEmpty(engine.World.DefaultFrequency.ActivityMeter.Transmissions);
        Assert.Equal("N100AA", engine.World.DefaultFrequency.AwaitingReadbackFrom);
        Assert.False(
            engine.World.Frequencies.TryGetValue("NCT_4U", out FrequencyState? approachFrequency)
                && ((approachFrequency.AwaitingReadbackFrom is not null) || (approachFrequency.ActivityMeter.Transmissions.Count > 0))
        );
    }

    /// <summary>
    /// A student contact's read-back to a pilot still tuned to another position is worded at the load of the student's
    /// frequency, the one the instruction is metered and awaited on, not at the load of the frequency the pilot was on.
    /// </summary>
    [Fact]
    public void StudentContact_ToAPilotTunedToAnotherPosition_IsWordedAtTheStudentsFrequencysLoad()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 30) };
        engine.Scenario!.ArtccConfig = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        engine.Scenario.StudentPosition = TrackOwner.CreateStars(PositionB, "OAK", 3, "T");
        var approach = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");
        // N0000A is terse at seed 1 (PilotTraitsTests.For_IsPinned): at a busy meter it speaks at the busy band.
        AircraftState aircraft = NewAircraft("N0000A", tunedTo: null);
        aircraft.Track.Owner = approach;
        aircraft.TunedPosition = approach;
        engine.World.AddAircraft(aircraft);
        // A second at which the busy band groups the contact frequency and the normal band does not (the quiet band never does).
        int second = Enumerable
            .Range(30, 200)
            .First(s =>
                SpokenFormDraws.DrawGroupedContactFrequency("N0000A", FrequencyLoadBand.Busy, 1, s)
                && !SpokenFormDraws.DrawGroupedContactFrequency("N0000A", FrequencyLoadBand.Normal, 1, s)
            );
        engine.Scenario.ElapsedSeconds = second;
        // The student's frequency busy (45 s of the last minute on air); the approach frequency the pilot is on quiet.
        engine.World.DefaultFrequency.ActivityMeter.Record(second - 45, 45);

        CommandResult result = engine.SendCommand("N0000A", "CT OAK_G_APP");

        Assert.True(result.Success, result.Message);
        PilotTransmission transmission = Assert.Single(aircraft.PendingPilotTransmissions);
        Assert.StartsWith("NorCal Approach on twenty five thirty five, ", transmission.SpeechText);
    }

    /// <summary>
    /// An AI controller speaks on the frequency the pilot is tuned to: its instruction to a pilot tuned to its position is
    /// awaited there, not on the student's frequency.
    /// </summary>
    [Fact]
    public void AiInstruction_ToAPilotTunedToAnotherPosition_IsAwaitedOnThatPositionsFrequency()
    {
        (SimulationEngine engine, AiPositionConfig approach) = AiRun("N100AA", elapsedSeconds: 10);

        CommandResult result = engine.DispatchAiCommand(approach, "N100AA", "FH 270");

        Assert.True(result.Success, result.Message);
        Assert.Equal("N100AA", engine.World.Frequency(ApproachPosition).AwaitingReadbackFrom);
        Assert.Null(engine.World.DefaultFrequency.AwaitingReadbackFrom);
    }

    /// <summary>
    /// An AI controller's contact read-back is worded at the load of the frequency the pilot is tuned to, not the student's.
    /// </summary>
    [Fact]
    public void AiContact_ToAPilotTunedToAnotherPosition_IsWordedAtThatPositionsLoad()
    {
        int second = BusyGroupedNormalPlainSecond("N0000A");
        (SimulationEngine engine, AiPositionConfig approach) = AiRun("N0000A", second);
        // The approach frequency the pilot is on busy (45 s of the last minute on air); the student's frequency quiet.
        engine.World.Frequency(ApproachPosition).ActivityMeter.Record(second - 45, 45);

        CommandResult result = engine.DispatchAiCommand(approach, "N0000A", "CT OAK_G_APP");

        Assert.True(result.Success, result.Message);
        PilotTransmission transmission = Assert.Single(engine.FindAircraft("N0000A")!.PendingPilotTransmissions);
        Assert.StartsWith("NorCal Approach on twenty five thirty five, ", transmission.SpeechText);
    }

    /// <summary>
    /// A student contact naming the student's own position leaves the pilot on the student's side (untuned), so its lines
    /// drain on the default frequency and take turns with the student's other pilots rather than on a second frequency.
    /// </summary>
    [Fact]
    public void StudentContact_ToTheStudentsOwnPosition_StaysOnTheDefaultFrequency()
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 10) };
        engine.Scenario!.ArtccConfig = zoa;
        TrackOwner student =
            zoa.ResolvePosition((zoa.FindPositionByCallsign(PositionB, null) ?? throw new InvalidOperationException($"{PositionB} not in ZOA")).Id)
            ?? throw new InvalidOperationException($"{PositionB} does not resolve");
        engine.Scenario.StudentPosition = student;
        AircraftState contacted = NewAircraft("N100AA", tunedTo: null);
        AircraftState other = NewAircraft("N200BB", tunedTo: null);
        engine.World.AddAircraft(contacted);
        engine.World.AddAircraft(other);

        Assert.True(engine.SendCommand("N100AA", $"CT {PositionB}").Success);
        Assert.Null(contacted.TunedPosition);

        QueueReadyCall(other);
        var voiced = new List<PilotTransmission>();
        for (int second = 10; second < 70; second++)
        {
            List<PilotTransmission> drained = engine.World.DrainReadyPilotTransmissions(second, rngSeed: 1, studentPosition: student);
            Assert.True(drained.Count <= 1, $"{drained.Count} pilots voiced in second {second}");
            voiced.AddRange(drained);
        }

        Assert.Contains(voiced, t => t.Callsign == "N100AA");
        Assert.Contains(voiced, t => t.Callsign == "N200BB");
        Assert.False(
            engine.World.Frequencies.TryGetValue(PositionB, out FrequencyState? tower)
                && ((tower.PendingCount > 0) || (tower.ActivityMeter.Transmissions.Count > 0))
        );
    }

    [Fact]
    public void Transfer_MidExchange_ReleasesTheOldFrequencysGate_AndKeepsThePendingRequest()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState caller = NewAircraft("N100AA", tunedTo: null);
        AircraftState other = NewAircraft("N200BB", tunedTo: null);
        world.AddAircraft(caller);
        world.AddAircraft(other);
        PilotRequestTracker.RecordRequest(
            caller,
            PilotPendingRequestKind.Takeoff,
            10,
            ReadyToTaxi,
            PilotRequestContext.Runway("28R", "Oakland Tower")
        );
        QueueReadyCall(caller);
        Assert.Single(world.DrainReadyPilotTransmissions(elapsedSeconds: 10, rngSeed: 1, studentPosition: null));
        Assert.Equal("N100AA", world.DefaultFrequency.AwaitingControllerResponseTo);

        caller.TunedPosition = TrackOwner.CreateNonNas(PositionB);
        QueueReadyCall(other);
        List<PilotTransmission> drained = world.DrainReadyPilotTransmissions(elapsedSeconds: 14, rngSeed: 1, studentPosition: null);

        Assert.Equal("N200BB", Assert.Single(drained).Callsign);
        Assert.Equal("N200BB", world.DefaultFrequency.AwaitingControllerResponseTo);
        Assert.NotNull(caller.PendingPilotRequest);
        Assert.True(caller.PendingPilotRequest.IsOpen);
    }

    [Fact]
    public void Despawn_ReleasesItsControllerResponseGateAtOnce()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState caller = NewAircraft("N100AA", tunedTo: null);
        world.AddAircraft(caller);
        QueueReadyCall(caller);
        Assert.Single(world.DrainReadyPilotTransmissions(elapsedSeconds: 10, rngSeed: 1, studentPosition: null));
        Assert.Equal("N100AA", world.DefaultFrequency.AwaitingControllerResponseTo);

        world.RemoveAircraft("N100AA");

        Assert.Null(world.DefaultFrequency.AwaitingControllerResponseTo);
    }

    /// <summary>
    /// A drained transmission carries the key of the frequency queue it was drained from: the callsign of the position a
    /// pilot is tuned to, "" for a pilot on the student's side, and for an awaited read-back the key of the frequency that
    /// awaits it, even after the pilot was retuned elsewhere.
    /// </summary>
    [Fact]
    public void DrainedTransmission_CarriesTheKeyOfTheQueueItWasDrainedFrom()
    {
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState onPosition = NewAircraft("N100AA", PositionB);
        AircraftState studentSide = NewAircraft("N200BB", tunedTo: null);
        AircraftState retuned = NewAircraft("N300CC", PositionA);
        world.AddAircraft(onPosition);
        world.AddAircraft(studentSide);
        world.AddAircraft(retuned);

        PilotTransmission readback = Readback("N300CC");
        world.ExpectPilotReadback(PositionA, [readback], elapsedSeconds: 10);
        retuned.TunedPosition = TrackOwner.CreateNonNas(PositionB);
        retuned.PendingPilotTransmissions.Add(readback);
        QueueReadyCall(onPosition);
        QueueReadyCall(studentSide);

        var drained = new List<PilotTransmission>();
        for (int second = 10; (second < 120) && (drained.Count < 3); second++)
        {
            drained.AddRange(world.DrainReadyPilotTransmissions(second, rngSeed: 1, studentPosition: null));
        }

        Assert.Equal(PositionB, Assert.Single(drained, t => t.Callsign == "N100AA").FrequencyKey);
        Assert.Equal("", Assert.Single(drained, t => t.Callsign == "N200BB").FrequencyKey);
        Assert.Equal(PositionA, Assert.Single(drained, t => t.Callsign == "N300CC").FrequencyKey);
    }

    /// <summary>
    /// A transfer that fires late, which no frequency awaits, is read back on the frequency the pilot was on before the retune:
    /// the student's own for a student CT or MON to a pilot on the student's side, and an AI position's for that position's CT
    /// to the student or its FCA.
    /// </summary>
    [Theory]
    [InlineData("CT", false, "")]
    [InlineData("MON", false, "")]
    [InlineData("CT", true, PositionA)]
    [InlineData("FCA", true, PositionA)]
    public void UnawaitedTransfer_IsReadBackOnTheFrequencyThePilotWasOn(string verb, bool fromAi, string expectedKey)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        TrackOwner student = ZoaPosition(zoa, fromAi ? PositionB : PositionA);
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        AircraftState aircraft = NewAircraft("N100AA", tunedTo: null);
        aircraft.IsOnGround = true;
        aircraft.TunedPosition = fromAi ? ZoaPosition(zoa, PositionA) : null;
        world.AddAircraft(aircraft);
        DispatchContext ctx = TestDispatch.Context(
            new Random(0),
            soloTrainingMode: true,
            artccConfig: zoa,
            scenarioElapsedSeconds: 10,
            isScenarioScripted: fromAi,
            isControllerAi: fromAi,
            studentPosition: student
        );

        CommandResult result = verb switch
        {
            "CT" => ContactCommandHandler.HandleContact(new ContactCommand(PositionB), aircraft, ctx),
            "MON" => ContactCommandHandler.HandleMonitor(new MonitorCommand(PositionB), aircraft, ctx),
            _ => ContactCommandHandler.HandleFrequencyChangeApproved(aircraft, ctx),
        };

        Assert.True(result.Success, result.Message);
        string readback = Assert.Single(aircraft.PendingPilotTransmissions).Text;
        PilotTransmission? drained = null;
        for (int second = 10; (second < 70) && (drained is null); second++)
        {
            drained = world.DrainReadyPilotTransmissions(second, rngSeed: 1, studentPosition: student).Find(t => t.Text == readback);
        }

        Assert.NotNull(drained);
        Assert.Equal(expectedKey, drained.FrequencyKey);
    }

    /// <summary>
    /// A solo SAY answer, which no frequency awaits, goes out on the frequency the pilot was on as it answered: an FCA after it
    /// in the same command does not take it along.
    /// </summary>
    [Fact]
    public void SayAnswerBeforeAnFca_IsSpokenOnTheFrequencyThePilotAnsweredOn()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 10) };
        AircraftState aircraft = NewAircraft("N100AA", tunedTo: null);
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand("N100AA", "SALT, FCA");

        Assert.True(result.Success, result.Message);
        string answer = Assert.Single(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.SayReadback).Text;
        PilotTransmission? drained = null;
        for (int second = 10; (second < 120) && (drained is null); second++)
        {
            drained = engine.World.DrainReadyPilotTransmissions(second, rngSeed: 1, studentPosition: null).Find(t => t.Text == answer);
        }

        Assert.NotNull(drained);
        Assert.Equal("", drained.FrequencyKey);
    }

    /// <summary>
    /// A waited student contact is awaited when it fires: the student's frequency holds the other pilots until the read-back is
    /// on air, as it does for an immediate command.
    /// </summary>
    [Fact]
    public void WaitedStudentContact_HoldsTheStudentsFrequencyForItsReadback()
    {
        SimulationEngine engine = SoloStudentRun(AiTestFixture.OnFinalAtOak, delaySeconds: 0);
        OccupyFrequency(engine, SimulationWorld.DefaultFrequencyKey);

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "WAIT 2; CT OAK_G_APP");
        Assert.True(result.Success, result.Message);
        AiTestFixture.Tick(engine, 4);

        Assert.Empty(engine.FindAircraft(AiTestFixture.Callsign)!.DeferredDispatches);
        Assert.Equal(AiTestFixture.Callsign, engine.World.DefaultFrequency.AwaitingReadbackFrom);
    }

    /// <summary>
    /// A waited contact whose following instruction is refused when it fires has still been made and read back, so its read-back
    /// is awaited.
    /// </summary>
    [Fact]
    public void WaitedContact_AheadOfARefusedInstruction_HoldsTheStudentsFrequencyForItsReadback()
    {
        SimulationEngine engine = SoloStudentRun(AiTestFixture.OnFinalAtOak, delaySeconds: 0);
        OccupyFrequency(engine, SimulationWorld.DefaultFrequencyKey);
        var warnings = new List<string>();
        engine.TerminalEntryEmitted += e =>
        {
            if (e.Kind == "Warning")
            {
                warnings.Add(e.Message);
            }
        };

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "WAIT 2; CT OAK_G_APP; DVIA");
        Assert.True(result.Success, result.Message);
        AiTestFixture.Tick(engine, 4);

        Assert.Empty(engine.FindAircraft(AiTestFixture.Callsign)!.DeferredDispatches);
        Assert.NotEmpty(warnings);
        Assert.Equal(AiTestFixture.Callsign, engine.World.DefaultFrequency.AwaitingReadbackFrom);
    }

    /// <summary>
    /// A contact held by the reaction delay, in a compound with another instruction, is read back on the student's frequency and
    /// not on the unknown one the pilot is marked as tuned to while the delay runs. The pilot makes no call of its own here: one
    /// would bring it back to the student's side before the contact fires.
    /// </summary>
    [Fact]
    public void ReactionDelayedContact_IsReadBackOnTheStudentsFrequency()
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 10) };
        engine.Scenario!.ArtccConfig = zoa;
        engine.Scenario.StudentPosition = ZoaPosition(zoa, PositionB);
        engine.Scenario.CommandRunDelayMinSeconds = 5;
        engine.Scenario.CommandRunDelayMaxSeconds = 5;
        AircraftState aircraft = NewAircraft("N100AA", tunedTo: null);
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand("N100AA", "FH 270, CT OAK_G_APP");
        Assert.True(result.Success, result.Message);
        AiTestFixture.Tick(engine, 20);

        Assert.Empty(aircraft.DeferredDispatches);
        FrequencyState unknown = engine.World.Frequency(SimulationWorld.FrequencyKeyFor(TrackOwner.Elsewhere));
        Assert.Equal(0, unknown.PendingCount);
        Assert.Empty(unknown.ActivityMeter.Transmissions);
        // The instruction, the heading read-back queued at issue, and the contact read-back queued when the delay ran out.
        Assert.Equal(3, engine.World.DefaultFrequency.ActivityMeter.Transmissions.Count);
    }

    /// <summary>
    /// A waited contact from an AI position is awaited on the frequency the pilot was tuned to before it fired, not the student's.
    /// </summary>
    [Fact]
    public void WaitedAiContact_IsAwaitedOnThePilotsPriorFrequency()
    {
        (SimulationEngine engine, AiPositionConfig approach) = AiRun("N100AA", elapsedSeconds: 10);
        OccupyFrequency(engine, ApproachPosition);

        CommandResult result = engine.DispatchAiCommand(approach, "N100AA", $"WAIT 2; CT {PositionB}");
        Assert.True(result.Success, result.Message);
        AiTestFixture.Tick(engine, 4);

        Assert.Empty(engine.FindAircraft("N100AA")!.DeferredDispatches);
        Assert.Equal("N100AA", engine.World.Frequency(ApproachPosition).AwaitingReadbackFrom);
        Assert.Null(engine.World.DefaultFrequency.AwaitingReadbackFrom);
    }

    /// <summary>No controller spoke a scenario preset, so its waited contact is awaited nowhere, as an immediate preset is not.</summary>
    [Fact]
    public void WaitedScenarioPresetContact_AwaitsNothing()
    {
        string scenario = AiTestFixture.OnFinalAtOak.Replace(
            "\"transponderMode\": \"C\",",
            "\"transponderMode\": \"C\", \"presetCommands\": [ { \"id\": \"p0\", \"command\": \"WAIT 2; CT OAK_G_APP\", \"timeOffset\": 0 } ],",
            StringComparison.Ordinal
        );
        SimulationEngine engine = SoloStudentRun(scenario, delaySeconds: 0);
        OccupyFrequency(engine, SimulationWorld.DefaultFrequencyKey);
        Assert.NotEmpty(engine.FindAircraft(AiTestFixture.Callsign)!.DeferredDispatches);

        AiTestFixture.Tick(engine, 4);

        Assert.Empty(engine.FindAircraft(AiTestFixture.Callsign)!.DeferredDispatches);
        Assert.All(engine.World.Frequencies.Values, f => Assert.Null(f.AwaitingReadbackFrom));
    }

    /// <summary>A solo engine on the OAK scenario, the student working OAK_TWR, with a fixed command-run delay.</summary>
    private static SimulationEngine SoloStudentRun(string scenarioJson, int delaySeconds)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        SimulationEngine engine = AiTestFixture.Load(scenarioJson, zoa, seed: 1, positions: []);
        engine.Scenario!.SoloTrainingMode = true;
        engine.Scenario.StudentPosition = ZoaPosition(zoa, PositionB);
        engine.Scenario.CommandRunDelayMinSeconds = delaySeconds;
        engine.Scenario.CommandRunDelayMaxSeconds = delaySeconds;
        return engine;
    }

    /// <summary>Puts another pilot's long line on the frequency of <paramref name="key"/>, so nothing behind it airs.</summary>
    private static void OccupyFrequency(SimulationEngine engine, string key)
    {
        string text = string.Join(' ', Enumerable.Repeat("traffic", 150));
        double airtime = FrequencyState.EstimateAirtimeSeconds(text);
        engine.World.Frequency(key).Enqueue(new("N999ZZ", text, text, PilotResponder.SourceResponse, PilotTransmissionKind.Readback, airtime));
    }

    private static TrackOwner ZoaPosition(ArtccConfigRoot zoa, string callsign) =>
        zoa.ResolvePosition((zoa.FindPositionByCallsign(callsign, null) ?? throw new InvalidOperationException($"{callsign} not in ZOA")).Id)
        ?? throw new InvalidOperationException($"{callsign} does not resolve");

    /// <summary>
    /// A solo engine, the student working OAK_TWR with no reaction delay, holding <paramref name="callsign"/> tracked by and
    /// tuned to NCT 4U, and the NorCal approach AI position that speaks to it.
    /// </summary>
    private static (SimulationEngine Engine, AiPositionConfig Approach) AiRun(string callsign, double elapsedSeconds)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds) };
        engine.Scenario!.ArtccConfig = zoa;
        engine.Scenario.StudentPosition = TrackOwner.CreateStars(PositionB, "OAK", 3, "T");
        engine.Scenario.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;
        var approach = TrackOwner.CreateStars(ApproachPosition, "NCT", 4, "U");
        AircraftState aircraft = NewAircraft(callsign, tunedTo: null);
        aircraft.Track.Owner = approach;
        aircraft.TunedPosition = approach;
        engine.World.AddAircraft(aircraft);
        return (engine, TestAiPositions.NorCalApproach(zoa));
    }

    /// <summary>A second at which the busy band groups the contact frequency and the normal band does not (the quiet band never does).</summary>
    private static int BusyGroupedNormalPlainSecond(string callsign) =>
        Enumerable
            .Range(30, 200)
            .First(s =>
                SpokenFormDraws.DrawGroupedContactFrequency(callsign, FrequencyLoadBand.Busy, 1, s)
                && !SpokenFormDraws.DrawGroupedContactFrequency(callsign, FrequencyLoadBand.Normal, 1, s)
            );

    private static AircraftState NewAircraft(string callsign, string? tunedTo) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "C172",
            TunedPosition = (tunedTo is null) ? null : TrackOwner.CreateNonNas(tunedTo),
        };

    private static PilotTransmission Readback(string callsign)
    {
        const string Text = "fly heading two seven zero.";
        return new(callsign, Text, Text, PilotResponder.SourceResponse, PilotTransmissionKind.Readback, FrequencyState.EstimateAirtimeSeconds(Text));
    }

    private static void QueueReadyCall(AircraftState aircraft) =>
        aircraft.PendingPilotTransmissions.Add(
            new PilotTransmission(
                aircraft.Callsign,
                ReadyToTaxi.Terminal,
                ReadyToTaxi.Tts,
                PilotResponder.SourceResponse,
                PilotTransmissionKind.Proactive,
                FrequencyState.EstimateAirtimeSeconds(ReadyToTaxi.Tts)
            )
        );

    private static SimScenarioState NewScenario(double elapsedSeconds) =>
        new()
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            ElapsedSeconds = elapsedSeconds,
            SoloTrainingMode = true,
        };
}
