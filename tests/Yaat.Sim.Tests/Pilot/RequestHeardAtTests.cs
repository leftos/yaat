using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// When a controller has heard a pilot's request: from the end of the clean airing of the line that voiced it
/// (<see cref="PilotPendingRequest.IsHeardBy"/>), recorded by <see cref="PilotRequestTracker.RecordRequest"/> and the
/// frequency drain. Two C172s parked on OAK's real layout make the calls, built and queued as the calling sites do.
/// </summary>
public sealed class RequestHeardAtTests
{
    private const string First = "N152SP";
    private const string Second = "N738SP";
    private const string Facility = "Oakland Ground";
    private const int Seed = 7;

    private const string TwoParkedAtOak = """
        {
          "id": "request-heard-at",
          "name": "Request heard at",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK",
                "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            },
            {
              "id": "a2",
              "aircraftId": "N738SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "GA16" },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK",
                "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            }
          ]
        }
        """;

    public RequestHeardAtTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void QueuedBehindABusyFrequency_IsNotHeard()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        double busyEnd = Block(engine, aircraft);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);

        Drain(engine, 0);
        Drain(engine, busyEnd - 0.5);

        Assert.True(request.AwaitingAir);
        Assert.Null(request.HeardAtSeconds);
        Assert.False(request.IsHeardBy(busyEnd - 0.5));
    }

    [Fact]
    public void OnTheAir_IsNotHeardUntilItsAirtimeEnds()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);

        Drain(engine, 3);

        double end = EndOfLastAiring(aircraft);
        Assert.Equal(end, request.HeardAtSeconds);
        Assert.False(request.AwaitingAir);
        Assert.False(request.IsHeardBy(end - 0.25));
    }

    [Fact]
    public void AtTheEndOfTheAirtime_IsHeard()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);

        Drain(engine, 3);

        Assert.True(request.IsHeardBy(EndOfLastAiring(aircraft)));
    }

    [Fact]
    public void GarbledCall_IsNotHeard_WhileItsRecallWaits()
    {
        (SimulationEngine engine, PilotPendingRequest request, _, _) = GarbledPair();

        Assert.True(request.Unheard);
        Assert.Null(request.HeardAtSeconds);
        Assert.False(request.IsHeardBy(engine.Scenario!.ElapsedSeconds + 1000));
    }

    [Fact]
    public void CallGarbledTheFirstTime_WasNeverHeard()
    {
        (SimulationEngine engine, PilotPendingRequest request, _, _) = GarbledPair();

        Assert.True(request.AwaitingAir);
        Assert.Null(request.HeardAtSeconds);
        Assert.False(request.HasBeenHeardBy(engine.Scenario!.ElapsedSeconds + 1000));
    }

    [Fact]
    public void GarbledCall_IsHeardFromTheEndOfItsRecall()
    {
        (SimulationEngine engine, PilotPendingRequest request, AircraftState aircraft, int seed) = GarbledPair();

        DrainUntilAired(engine, seed, 0, request);

        double end = EndOfLastAiring(aircraft);
        Assert.Equal(end, request.HeardAtSeconds);
        Assert.False(request.IsHeardBy(end - 0.25));
        Assert.True(request.IsHeardBy(end));
    }

    [Fact]
    public void HeardRequest_WithALaterReAskWaiting_StaysHeard()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);
        double heardAt = EndOfLastAiring(aircraft);

        Block(engine, aircraft);
        Drain(engine, 120);
        ReAsk(aircraft, 120);
        Drain(engine, 121);

        Assert.True(request.IsHeardBy(121));
        Assert.Equal(heardAt, request.HeardAtSeconds);

        Drain(engine, 500);
        Assert.Equal(heardAt, request.HeardAtSeconds);
    }

    [Fact]
    public void HeardRequest_WithAGarbledReAsk_IsNotHeardUntilItGoesOutClean()
    {
        SimulationEngine engine = Loaded();
        AircraftState first = Aircraft(engine, First);
        AircraftState second = Aircraft(engine, Second);
        PilotPendingRequest request = Call(first, PilotPendingRequestKind.Taxi, 0);
        Call(second, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);
        Drain(engine, 60);
        double heardAt = Assert.NotNull(request.HeardAtSeconds);
        engine.World.FrequencyFor(first).Clear();

        ReAsk(first, 120);
        ReAsk(second, 120);
        int seed = CollisionSeed([.. first.PendingPilotTransmissions, .. second.PendingPilotTransmissions], 120, first);
        engine.World.DrainReadyPilotTransmissions(120, seed, studentPosition: null, radioCollisions: true);

        Assert.True(request.Unheard);
        Assert.False(request.IsHeardBy(120));

        for (int tenth = 1200; request.Unheard && (tenth < 2000); tenth++)
        {
            engine.World.DrainReadyPilotTransmissions(tenth / 10.0, seed, studentPosition: null, radioCollisions: true);
        }

        Assert.True(request.IsHeardBy(200));
        Assert.Equal(heardAt, request.HeardAtSeconds);
    }

    [Fact]
    public void ReAskThatRewroteTheLineBeforeTheOriginalAired_LeavesItUnheardUntilTheReAskAirs()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        Block(engine, aircraft);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Pushback, 0);
        string original = request.LastPilotLine;
        Drain(engine, 0);
        ReAsk(aircraft, 120);
        Assert.NotEqual(original, request.LastPilotLine);

        Drain(engine, 120);

        Assert.Equal(original, aircraft.LastPilotTransmission!.Text);
        Assert.False(request.IsHeardBy(EndOfLastAiring(aircraft)));

        DrainUntilAired(engine, Seed, 120, request);

        Assert.Equal(EndOfLastAiring(aircraft), request.HeardAtSeconds);
    }

    [Fact]
    public void RecallDroppedByARetune_LeavesItUnheardUntilAReAskAirs()
    {
        (SimulationEngine engine, PilotPendingRequest request, AircraftState aircraft, int seed) = GarbledPair();
        aircraft.TunedPosition = TrackOwner.CreateNonNas("OAK_TWR");
        Drain(engine, 40);

        Assert.False(request.IsHeardBy(100));

        ReAsk(aircraft, 120);
        DrainUntilAired(engine, seed, 120, request);

        Assert.False(request.Unheard);
        Assert.Equal(EndOfLastAiring(aircraft), request.HeardAtSeconds);
    }

    [Fact]
    public void RecallAnsweredByTheController_CountsFromWhenItWasAsked()
    {
        (SimulationEngine engine, PilotPendingRequest request, AircraftState aircraft, _) = GarbledPair();

        engine.World.CancelPilotRecalls(aircraft, request.LastPilotLine);

        Assert.False(request.AwaitingAir);
        Assert.Null(request.HeardAtSeconds);
        Assert.True(request.IsHeardBy(0));
    }

    [Fact]
    public void NobodyAnswering_DiscardsTheCall_AndTheRequestCountsAtOnce()
    {
        SimulationEngine engine = Loaded();
        engine.Scenario!.SetAiStaffedPositions([]);
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);

        engine.TickOneSecond();

        Assert.False(request.AwaitingAir);
        Assert.Null(request.HeardAtSeconds);
        Assert.True(request.IsHeardBy(1));
    }

    [Fact]
    public void NoLineQueued_IsHeardAtOnce()
    {
        AircraftState aircraft = Aircraft(Loaded(), First);

        PilotPendingRequest request = Record(aircraft, PilotPendingRequestKind.Taxi, 5, PilotResponder.BuildReadyToTaxi(aircraft));

        Assert.False(request.AwaitingAir);
        Assert.True(request.IsHeardBy(5));
    }

    [Fact]
    public void EnginesOwnReadyToTaxiCall_IsHeardAtTheEndOfItsAirtime()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        for (int i = 0; (i < 30) && (aircraft.PendingPilotRequest is null); i++)
        {
            engine.TickOneSecond();
        }

        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(aircraft.PendingPilotRequest);
        for (int i = 0; (i < 60) && request.AwaitingAir; i++)
        {
            engine.TickOneSecond();
        }

        double end = EndOfLastAiring(aircraft);
        Assert.Equal(end, request.HeardAtSeconds);
        Assert.False(request.IsHeardBy(end - 0.25));
        Assert.True(request.IsHeardBy(end));
    }

    [Fact]
    public void SnapshotBeforeTheLineIsOnTheFrequency_RestoresUnheardUntilTheReAsk()
    {
        SimulationEngine engine = Loaded();
        Call(Aircraft(engine, First), PilotPendingRequestKind.Taxi, 0);

        SimulationEngine restored = Restored(Snapshot(engine));
        AircraftState aircraft = Aircraft(restored, First);
        PilotPendingRequest request = aircraft.PendingPilotRequest!;
        Drain(restored, 0);

        Assert.False(request.IsHeardBy(100));

        ReAsk(aircraft, 120);
        Drain(restored, 120);

        Assert.Equal(EndOfLastAiring(aircraft), request.HeardAtSeconds);
    }

    [Fact]
    public void SnapshotWithTheLineOnTheFrequency_RestoresAwaitingAir_AndIsHeardWhenItAirs()
    {
        SimulationEngine engine = Loaded();
        AircraftState before = Aircraft(engine, First);
        double busyEnd = Block(engine, before);
        Call(before, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);

        SimulationEngine restored = Restored(Snapshot(engine));
        AircraftState aircraft = Aircraft(restored, First);
        PilotPendingRequest request = aircraft.PendingPilotRequest!;
        Assert.True(request.AwaitingAir);

        Drain(restored, busyEnd);

        Assert.Equal(EndOfLastAiring(aircraft), request.HeardAtSeconds);
    }

    [Fact]
    public void SnapshotOfAHeardRequest_CarriesTheSecondItWasHeard()
    {
        SimulationEngine engine = Loaded();
        AircraftState before = Aircraft(engine, First);
        Call(before, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);

        SimulationEngine restored = Restored(Snapshot(engine));

        Assert.Equal(before.PendingPilotRequest!.HeardAtSeconds, Aircraft(restored, First).PendingPilotRequest!.HeardAtSeconds);
        Assert.NotNull(Aircraft(restored, First).PendingPilotRequest!.HeardAtSeconds);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void OldSnapshotWithoutTheFields_IsHeardUnlessUnheard(bool unheard, bool heard)
    {
        SimulationEngine engine = Loaded();
        Call(Aircraft(engine, First), PilotPendingRequestKind.Taxi, 3).Unheard = unheard;
        JsonNode root = JsonNode.Parse(Snapshot(engine))!;
        Strip(root, nameof(PilotPendingRequestDto.AwaitingAir), nameof(PilotPendingRequestDto.HeardAtSeconds));

        PilotPendingRequest request = Aircraft(Restored(root.ToJsonString()), First).PendingPilotRequest!;

        Assert.False(request.AwaitingAir);
        Assert.Null(request.HeardAtSeconds);
        Assert.Equal(heard, request.IsHeardBy(3));
    }

    [Fact]
    public void RecordRequest_WithItsLineQueued_AwaitsTheAir()
    {
        AircraftState aircraft = Aircraft(Loaded(), First);

        Assert.True(Call(aircraft, PilotPendingRequestKind.Taxi, 0).AwaitingAir);
    }

    [Fact]
    public void RecordRequest_WithOnlyAnotherLineQueued_DoesNotAwaitTheAir()
    {
        AircraftState aircraft = Aircraft(Loaded(), First);
        Queue(aircraft, PilotResponder.BuildReadyToTaxi(aircraft));

        PilotPendingRequest request = Record(aircraft, PilotPendingRequestKind.Takeoff, 0, new PilotSpeechText("holding short", "holding short"));

        Assert.False(request.AwaitingAir);
    }

    [Fact]
    public void RecordRequest_OfTheSameOpenKind_CarriesAwaitingAir()
    {
        AircraftState aircraft = Aircraft(Loaded(), First);
        Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        aircraft.PendingPilotTransmissions.Clear();

        PilotPendingRequest second = Record(aircraft, PilotPendingRequestKind.Taxi, 10, PilotResponder.BuildReadyToTaxi(aircraft));

        Assert.True(second.AwaitingAir);
    }

    [Fact]
    public void RecordRequest_OfTheSameOpenKind_CarriesTheSecondItWasHeard()
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest first = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);

        PilotPendingRequest second = Call(aircraft, PilotPendingRequestKind.Taxi, 60);

        Assert.Equal(first.HeardAtSeconds, second.HeardAtSeconds);
        Assert.NotNull(second.HeardAtSeconds);
        Assert.False(second.AwaitingAir);
    }

    [Theory]
    [InlineData(PilotPendingRequestKind.Takeoff, PilotPendingRequestResponseState.None)]
    [InlineData(PilotPendingRequestKind.Taxi, PilotPendingRequestResponseState.Satisfied)]
    public void RecordRequest_OfAnotherKindOrAfterAClosedOne_StartsAfresh(PilotPendingRequestKind kind, PilotPendingRequestResponseState state)
    {
        SimulationEngine engine = Loaded();
        AircraftState aircraft = Aircraft(engine, First);
        PilotPendingRequest first = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);
        first.ResponseState = state;

        PilotPendingRequest second = Call(aircraft, kind, 60);

        Assert.Null(second.HeardAtSeconds);
        Assert.True(second.AwaitingAir);
    }

    private static SimulationEngine Loaded()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(TwoParkedAtOak, 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA config is missing");
        engine.Scenario!.ArtccConfig = zoa;
        engine.Scenario.SoloTrainingMode = false;
        engine.Scenario.SetAiStaffedPositions([TestAiPositions.OakGround(zoa)]);
        return engine;
    }

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is not in the world");

    private static void Queue(AircraftState aircraft, PilotSpeechText line) =>
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);

    private static PilotPendingRequest Record(AircraftState aircraft, PilotPendingRequestKind kind, double now, PilotSpeechText line) =>
        PilotRequestTracker.RecordRequest(aircraft, kind, now, line, PilotRequestContext.Facility(Facility));

    /// <summary>Queues the pilot's line and records the request it voices, as every calling site does.</summary>
    private static PilotPendingRequest Call(AircraftState aircraft, PilotPendingRequestKind kind, double now)
    {
        PilotSpeechText line =
            (kind == PilotPendingRequestKind.Pushback)
                ? PilotResponder.BuildPushbackRequest(aircraft, Facility, "A", ReadyToTaxiLocation.ForStandCall(aircraft))
                : PilotResponder.BuildReadyToTaxi(aircraft, Facility, "A");
        Queue(aircraft, line);
        return Record(aircraft, kind, now, line);
    }

    private static void ReAsk(AircraftState aircraft, double now) =>
        Assert.True(PilotRequestTracker.TryQueueFollowUp(aircraft, now, studentPosition: null, _ => null));

    private static void Drain(SimulationEngine engine, double now) =>
        engine.World.DrainReadyPilotTransmissions(now, Seed, studentPosition: null, radioCollisions: false);

    private static void DrainUntilAired(SimulationEngine engine, int seed, int fromSecond, PilotPendingRequest request)
    {
        for (int tenth = fromSecond * 10; (request.AwaitingAir || request.Unheard) && (tenth < (fromSecond + 80) * 10); tenth++)
        {
            engine.World.DrainReadyPilotTransmissions(tenth / 10.0, seed, studentPosition: null, radioCollisions: true);
        }
    }

    private static double EndOfLastAiring(AircraftState aircraft)
    {
        AircraftLastPilotTransmission aired =
            aircraft.LastPilotTransmission ?? throw new InvalidOperationException($"{aircraft.Callsign} has not been on the air");
        return aired.AtSeconds + FrequencyState.EstimateAirtimeSeconds(aired.SpeechText);
    }

    /// <summary>
    /// Puts a fifty-second line that arms no gate at the head of the aircraft's frequency; returns its airtime, which is when
    /// a frequency that airs it at second 0 falls quiet.
    /// </summary>
    private static double Block(SimulationEngine engine, AircraftState aircraft)
    {
        string words = string.Join(' ', Enumerable.Repeat("roger", 200));
        double airtime = FrequencyState.EstimateAirtimeSeconds(words);
        engine
            .World.FrequencyFor(aircraft)
            .Enqueue(new PilotTransmission("N999ZZ", words, words, PilotResponder.SourceResponse, PilotTransmissionKind.Readback, airtime));
        return airtime;
    }

    private static int CollisionSeed(IReadOnlyList<PilotTransmission> lines, double at, AircraftState aircraft)
    {
        var collisions = new RadioCollisionSettings(true, SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition));
        for (int seed = 0; seed <= 999; seed++)
        {
            var replica = new FrequencyState();
            foreach (PilotTransmission line in lines)
            {
                replica.Enqueue(line);
            }

            if (replica.DequeueReady(at, seed, collisions).Count == 2)
            {
                return seed;
            }
        }

        throw new InvalidOperationException("No seed from 0 to 999 makes the two calls collide.");
    }

    /// <summary>Both aircraft call at second 0 and key together; returns the first caller's request.</summary>
    private static (SimulationEngine Engine, PilotPendingRequest Request, AircraftState Aircraft, int Seed) GarbledPair()
    {
        SimulationEngine engine = Loaded();
        AircraftState first = Aircraft(engine, First);
        AircraftState second = Aircraft(engine, Second);
        PilotPendingRequest request = Call(first, PilotPendingRequestKind.Taxi, 0);
        Call(second, PilotPendingRequestKind.Taxi, 0);
        int seed = CollisionSeed([.. first.PendingPilotTransmissions, .. second.PendingPilotTransmissions], 0, first);
        Assert.Equal(2, engine.World.DrainReadyPilotTransmissions(0, seed, studentPosition: null, radioCollisions: true).Count);
        return (engine, request, first, seed);
    }

    private static string Snapshot(SimulationEngine engine) => JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

    private static SimulationEngine Restored(string json)
    {
        SimulationEngine engine = Loaded();
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        return engine;
    }

    private static void Strip(JsonNode? node, params string[] names)
    {
        if (node is JsonObject obj)
        {
            foreach (string name in names)
            {
                obj.Remove(name);
            }

            foreach (KeyValuePair<string, JsonNode?> child in obj.ToList())
            {
                Strip(child.Value, names);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? child in array)
            {
                Strip(child, names);
            }
        }
    }
}
