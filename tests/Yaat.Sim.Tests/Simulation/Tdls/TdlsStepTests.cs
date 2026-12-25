using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Tdls;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Tdls;

/// <summary>
/// The vTDLS bodies on the bare engine: the spawn hook's auto-queue, the four tick steps, the command handler behind
/// <c>TDLSQ</c> / <c>TDLSS</c> / <c>TDLSW</c> / <c>TDLSDUMP</c> / <c>TDLSOPS</c>, and the change tracker the router
/// drains into the host. They decide from engine state alone — the scenario's clock, the ARTCC's TDLS configuration and
/// the world — so a plain <see cref="SimulationEngine.TickOneSecond"/> over the real OAK data reaches every gate the
/// live room reaches, with no server in the process.
/// </summary>
public class TdlsStepTests
{
    private const string Callsign = "SWA1234";
    private const string Facility = "OAK";

    /// <summary>How far past the session anchor the running-clock tests put the clock before issuing a command.</summary>
    private const double RunningClockSeconds = 7;

    /// <summary>The nine <c>TDLSS</c> fields in canonical order: Expect|Sid|Transition|Climbout|Climbvia|InitialAlt|ContactInfo|DepFreq|LocalInfo.</summary>
    private const string SendCanonical = "TDLSS 10 MIN|OAKLAND4|ALTAM||CLIMB VIA SID|5000||120.9|";

    /// <summary>The same send carrying the climb-via alone: no interim altitude, because the climb-via is the altitude instruction.</summary>
    private const string SendClimbViaWithoutMaintain = "TDLSS 10 MIN|OAKLAND4|ALTAM||CLIMB VIA SID|||120.9|";

    /// <summary>Neither altitude instruction — no climb-via and no Maintain.</summary>
    private const string SendWithoutAnyAltitudeInstruction = "TDLSS 10 MIN|OAKLAND4|ALTAM|||||120.9|";

    /// <summary>The FE's "no value" entry sitting in the Maintain field, which is a real selectable list entry at SMF.</summary>
    private const string SendWithPlaceholderMaintain = "TDLSS 10 MIN|OAKLAND4|ALTAM||CLIMB VIA SID|- - - -||120.9|";

    /// <summary>An IFR departure filed at KOAK, parked on the field — what the TDLS auto-queue is for.</summary>
    private const string DepartureAtOak = """
        {
          "id": "tdls-departure",
          "name": "TDLS departure at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.7213, "lon": -122.2208 },
                "altitude": 9,
                "heading": 290,
                "speed": 0
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KOAK",
                "destination": "KSFO",
                "cruiseAltitude": 35000,
                "cruiseSpeed": 250,
                "route": "",
                "remarks": "",
                "aircraftType": "B738"
              },
              "presetCommands": [],
              "spawnDelay": 0,
              "airportId": "OAK",
              "difficulty": "Easy"
            }
          ]
        }
        """;

    private static readonly TrackOwner Student = TrackOwner.CreateStars("NCT_2B", "NCT", 2, "B");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TdlsStepTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// A bare engine with the ZOA configuration resolved and the student position set by hand — the Sim's own scenario
    /// load resolves neither — then the strip/TDLS initialisation the server's load runs, which is what puts OAK's TDLS
    /// configuration on the engine.
    /// </summary>
    private SimulationEngine? Engine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(DepartureAtOak, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = Student;
        scenario.StudentTcp = TrackResolver.FindTcpByCode(scenario, "2B")!;
        engine.InitializeFromArtcc();
        Assert.True(engine.Tdls.Configs.ContainsKey(Facility), "OAK should carry a TDLS configuration from the ZOA tree");
        return engine;
    }

    private static AircraftState Departure(SimulationEngine engine) => engine.FindAircraft(Callsign)!;

    private static ActionOutcome Issue(SimulationEngine engine, AttendanceActionHost host, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null), host);

    /// <summary>A recording of everything <paramref name="engine"/> has run so far, carrying the ARTCC the replay re-initialises from.</summary>
    private SessionRecording Recording(SimulationEngine engine)
    {
        SimScenarioState scenario = engine.Scenario!;
        return new SessionRecording
        {
            ScenarioJson = DepartureAtOak,
            RngSeed = 7,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
            ArtccConfigJson = JsonSerializer.Serialize(_zoa, RecordingJsonOptions.Default),
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            StudentPositionState = new ReplayStudentPosition(scenario.StudentPosition, scenario.StudentTcp, scenario.StudentPositionType, false),
        };
    }

    /// <summary>Queues the Pending PDC the way a spawn does, and drops the change the hook marked so a test asserts only its own.</summary>
    private static TdlsItemRecord Queued(SimulationEngine engine)
    {
        engine.AfterAircraftSpawned(Departure(engine));
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        engine.Tdls.Changes.Clear();
        return item;
    }

    [Fact]
    public void AfterAircraftSpawned_QueuesAPendingPdcAndReportsItsId()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        engine.AfterAircraftSpawned(Departure(engine));

        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(Callsign, item.AircraftId);
        Assert.Equal(Facility, item.FacilityId);
        Assert.Equal(TdlsItemStatus.Pending, item.Status);
        Assert.Equal(engine.Scenario!.SimTimeUtc, item.CreatedUtc);
        Assert.Equal(engine.Scenario.SimTimeUtc + TdlsMutations.DefaultTtl, item.ExpiresUtc);

        // The consumer learns of the hook's item at the next drain — here the router's, after an idempotent re-queue.
        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSQ");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsChangeSet changes = Assert.Single(host.TdlsChanges);
        Assert.Equal(item.Id, Assert.Single(changes.ChangedItemIds));
        Assert.Empty(changes.Removed);
        Assert.False(changes.FullState);
    }

    [Fact]
    public void Tdlss_MarksSentSchedulesWilcoAndEmitsTheTerminalLine()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        engine.DrainTerminalEntries();

        ActionOutcome outcome = Issue(engine, host, Callsign, SendCanonical);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(TdlsItemStatus.Sent, item.Status);
        Assert.Equal(engine.Scenario!.SimTimeUtc, item.SentUtc);
        Assert.Equal(engine.Scenario.SimTimeUtc + TdlsCommandHandler.DefaultWilcoDelay, engine.Tdls.ScheduledWilcoAt[item.Id]);

        TdlsClearance payload = item.SentPayload!;
        Assert.Equal("10 MIN", payload.Expect);
        Assert.Equal("OAKLAND4", payload.Sid);
        Assert.Equal("ALTAM", payload.Transition);
        Assert.Null(payload.Climbout);
        Assert.Equal("CLIMB VIA SID", payload.Climbvia);
        Assert.Equal("5000", payload.InitialAlt);
        Assert.Null(payload.ContactInfo);
        Assert.Equal("120.9", payload.DepFreq);
        Assert.Null(payload.LocalInfo);

        TerminalEntry line = Assert.Single(engine.DrainTerminalEntries(), e => e.Kind == "Tdls");
        Assert.Equal(Callsign, line.Callsign);
        Assert.Contains("ACARS: PDC", line.Message, StringComparison.Ordinal);

        TdlsChangeSet changes = Assert.Single(host.TdlsChanges);
        Assert.Equal(queued.Id, Assert.Single(changes.ChangedItemIds));
    }

    [Fact]
    public void Tdlss_ASecondSendIsRefusedWhileTheFirstStands()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Queued(engine);
        Assert.True(Issue(engine, host, Callsign, SendCanonical).Result.Success);

        ActionOutcome second = Issue(engine, host, Callsign, SendCanonical);

        Assert.False(second.Result.Success);
        Assert.Contains("already in status Sent", second.Result.Message);
    }

    /// <summary>
    /// Makes Maintain mandatory at OAK for one test, on a private deep copy of the facility's real configuration. The
    /// ARTCC snapshot is cached for the whole test process and <see cref="TdlsState.InitializeFromArtcc"/> stores the
    /// very object the tree holds, so setting the flag in place would make OAK's Maintain mandatory in every other test
    /// class running beside this one.
    /// </summary>
    private static void RequireMaintainAtOak(SimulationEngine engine) => IsolateOakConfig(engine).MandatoryInitialAlt = true;

    /// <summary>Makes Expect mandatory at OAK for one test, on the same private copy <see cref="RequireMaintainAtOak"/> uses.</summary>
    private static void RequireExpectAtOak(SimulationEngine engine) => IsolateOakConfig(engine).MandatoryExpect = true;

    /// <summary>Replaces OAK's configuration on <paramref name="engine"/> with a deep copy of it and returns the copy.</summary>
    private static TdlsConfig IsolateOakConfig(SimulationEngine engine)
    {
        string json = JsonSerializer.Serialize(engine.Tdls.Configs[Facility], RecordingJsonOptions.Default);
        TdlsConfig isolated = JsonSerializer.Deserialize<TdlsConfig>(json, RecordingJsonOptions.Default)!;
        engine.Tdls.Configs[Facility] = isolated;
        return isolated;
    }

    /// <summary>
    /// A climb-via clearance is itself the altitude instruction (7110.65 §4-3-2), so it satisfies a facility that makes
    /// Maintain mandatory. The two are alternatives — "climb via SID" or "maintain 5000", never both — so demanding an
    /// interim altitude alongside a climb-via would leave the controller no clearance to send at all.
    /// </summary>
    [Fact]
    public void Tdlss_AClimbViaSatisfiesAMandatoryMaintain()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        RequireMaintainAtOak(engine);
        Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, SendClimbViaWithoutMaintain);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(TdlsItemStatus.Sent, item.Status);
        Assert.Equal("CLIMB VIA SID", item.SentPayload!.Climbvia);
        Assert.Null(item.SentPayload.InitialAlt);
    }

    /// <summary>The other half of the same rule: with no altitude instruction of either kind, the mandatory field is still missing.</summary>
    [Fact]
    public void Tdlss_MandatoryMaintainIsRefusedWhenThereIsNoClimbViaEither()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        RequireMaintainAtOak(engine);
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, SendWithoutAnyAltitudeInstruction);

        Assert.False(outcome.Result.Success);
        Assert.Contains("MANDATORY FIELD NOT SET: Maintain", outcome.Result.Message, StringComparison.Ordinal);
        Assert.Equal(TdlsItemStatus.Pending, engine.Tdls.Items[queued.Id].Status);
    }

    /// <summary>
    /// The FE's "- - - -" entry is a real selectable list entry, so a controller can land it in a clearance field. It
    /// names no altitude: the payload keeps null and the PDC text carries no MAINT clause, rather than telling the pilot
    /// to maintain four dashes.
    /// </summary>
    [Fact]
    public void Tdlss_APlaceholderMaintainIsNoValueAtAll()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Queued(engine);
        engine.DrainTerminalEntries();

        ActionOutcome outcome = Issue(engine, host, Callsign, SendWithPlaceholderMaintain);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Null(item.SentPayload!.InitialAlt);

        TerminalEntry line = Assert.Single(engine.DrainTerminalEntries(), e => e.Kind == "Tdls");
        Assert.DoesNotContain("MAINT", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("- - - -", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoWilco_FiresThreeSimSecondsAfterSend()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        Assert.True(Issue(engine, host, Callsign, SendCanonical).Result.Success);

        // Driven through the spine host, so the acknowledgement the tick produces has to reach the consumer through
        // the post-physics drain step rather than through the router.
        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);
        engine.RunSecond(spine);

        Assert.Equal(TdlsItemStatus.Sent, engine.Tdls.Items[queued.Id].Status);
        Assert.Empty(spine.TdlsChanges);

        engine.RunSecond(spine);

        TdlsItemRecord item = engine.Tdls.Items[queued.Id];
        Assert.Equal(TdlsItemStatus.Wilco, item.Status);
        Assert.Equal(engine.Scenario!.SimTimeUtc, item.WilcoUtc);
        Assert.False(engine.Tdls.ScheduledWilcoAt.ContainsKey(queued.Id));
        TdlsChangeSet changes = Assert.Single(spine.TdlsChanges);
        Assert.Equal(queued.Id, Assert.Single(changes.ChangedItemIds));
    }

    [Fact]
    public void Tdlsw_BeforeTheTimerIsIdempotent()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        Assert.True(Issue(engine, host, Callsign, SendCanonical).Result.Success);

        ActionOutcome wilco = Issue(engine, host, Callsign, "TDLSW");

        Assert.True(wilco.Result.Success, wilco.Result.Message);
        TdlsItemRecord acknowledged = engine.Tdls.Items[queued.Id];
        Assert.Equal(TdlsItemStatus.Wilco, acknowledged.Status);
        Assert.Equal(engine.Scenario!.SimTimeUtc, acknowledged.WilcoUtc);
        Assert.Empty(engine.Tdls.ScheduledWilcoAt);

        // The scheduler entry is gone, so the second the timer would have fired on changes nothing.
        engine.TickOneSecond();
        engine.TickOneSecond();
        engine.TickOneSecond();

        TdlsItemRecord afterTimer = engine.Tdls.Items[queued.Id];
        Assert.Equal(TdlsItemStatus.Wilco, afterTimer.Status);
        Assert.Equal(acknowledged.WilcoUtc, afterTimer.WilcoUtc);
    }

    [Fact]
    public void TdlsDump_RemovesWithLockout()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome dump = Issue(engine, host, Callsign, "TDLSDUMP");

        Assert.True(dump.Result.Success, dump.Result.Message);
        Assert.Empty(engine.Tdls.Items);
        TdlsRemoval removal = Assert.Single(Assert.Single(host.TdlsChanges).Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.Equal(Facility, removal.FacilityId);
        Assert.Equal(Callsign, removal.Callsign);
        Assert.True(removal.Dumped);

        // The lockout is what keeps the auto-queue from re-creating what the controller removed.
        engine.AfterAircraftSpawned(Departure(engine));
        Assert.Empty(engine.Tdls.Items);
    }

    [Fact]
    public void TtlExpiry_RemovesWithoutLockout()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        TdlsItemRecord queued = Queued(engine);
        SimScenarioState scenario = engine.Scenario!;
        var spine = new SpineCapturingHost(engine);

        // One second short of the two-hour TTL: the tick that crosses it is what expires the item.
        scenario.ElapsedSeconds = TdlsMutations.DefaultTtl.TotalSeconds - 1;
        engine.RunSecond(spine);

        Assert.False(engine.Tdls.Items.ContainsKey(queued.Id));
        Assert.False(engine.Tdls.ScheduledWilcoAt.ContainsKey(queued.Id));
        Assert.DoesNotContain(new DumpedKey(Facility, Callsign), engine.Tdls.Dumped);

        // The spine's drain step is what carries a tick's removal to the host.
        TdlsRemoval removal = Assert.Single(Assert.Single(spine.TdlsChanges).Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.False(removal.Dumped);

        // An expired item stays gone: the auto-queue does not list it again...
        engine.AfterAircraftSpawned(Departure(engine));
        Assert.Empty(engine.Tdls.Items);

        // ...but TTL expiry is not a dump, so a controller can still queue it by hand.
        ActionOutcome queue = Issue(engine, new AttendanceActionHost(), Callsign, "TDLSQ");
        Assert.True(queue.Result.Success, queue.Result.Message);
        TdlsItemRecord requeued = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(TdlsItemStatus.Pending, requeued.Status);
    }

    /// <summary>
    /// The expiry is remembered, not re-judged: the sweep seconds after it leave the aircraft off the list, and a snapshot
    /// taken then carries the memory, so a restored session does not list it again either.
    /// </summary>
    [Fact]
    public void TtlExpiry_IsNotQueuedAgainBeforeOrAfterASnapshotRestore()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Queued(engine);
        engine.Scenario!.ElapsedSeconds = TdlsMutations.DefaultTtl.TotalSeconds - 1;
        engine.RunSecond(new SpineCapturingHost(engine));
        Assert.Empty(engine.Tdls.Items);

        engine.TickAutoTdlsQueue();
        engine.TickAutoTdlsQueue();
        engine.AfterAircraftSpawned(Departure(engine));
        Assert.Empty(engine.Tdls.Items);

        string json = JsonSerializer.Serialize(TdlsSnapshotMapper.Capture(engine.Tdls), RecordingJsonOptions.Default);
        TdlsSnapshotMapper.Restore(engine.Tdls, JsonSerializer.Deserialize<TdlsSnapshotDto>(json, RecordingJsonOptions.Default)!);

        engine.TickAutoTdlsQueue();
        engine.AfterAircraftSpawned(Departure(engine));
        Assert.Empty(engine.Tdls.Items);
    }

    [Fact]
    public void TrackRemoval_RemovesOnceTheAircraftIsOwned()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        TdlsItemRecord queued = Queued(engine);
        Departure(engine).Track.Owner = Student;
        var spine = new SpineCapturingHost(engine);

        engine.RunSecond(spine);

        Assert.False(engine.Tdls.Items.ContainsKey(queued.Id));
        // An automatic lifecycle removal, not a controller dump — no lockout.
        Assert.DoesNotContain(new DumpedKey(Facility, Callsign), engine.Tdls.Dumped);

        TdlsRemoval removal = Assert.Single(Assert.Single(spine.TdlsChanges).Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.Equal(Facility, removal.FacilityId);
        Assert.False(removal.Dumped);
    }

    /// <summary>
    /// Once the owned aircraft's item is gone the sweep leaves it alone: no item comes back for the track removal to take
    /// away again, so the seconds after the removal neither list an item nor spend an item id.
    /// </summary>
    [Fact]
    public void TrackRemoval_TheOwnedAircraftIsNotQueuedAgain()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Queued(engine);
        Departure(engine).Track.Owner = Student;
        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);
        Assert.Empty(engine.Tdls.Items);
        int nextItemId = engine.Tdls.NextItemId;

        engine.RunSecond(spine);
        engine.RunSecond(spine);

        Assert.Empty(engine.Tdls.Items);
        Assert.Equal(nextItemId, engine.Tdls.NextItemId);
    }

    /// <summary>
    /// The control for the sweep's gate: a departure on the ground, never airborne, untracked and with no departure
    /// message is still awaiting its clearance, so the sweep lists it.
    /// </summary>
    [Fact]
    public void AutoQueue_QueuesADepartureAwaitingItsClearance()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        AircraftState departure = Departure(engine);
        Assert.True(departure.IsOnGround, "The OAK departure should start on the ground");
        Assert.False(departure.HasBeenAirborne);

        engine.TickAutoTdlsQueue();

        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(Facility, item.FacilityId);
        Assert.Equal(TdlsItemStatus.Pending, item.Status);
    }

    [Fact]
    public void AutoQueue_SkipsADepartureThatHasBeenAirborne() => AssertTheSweepSkips((_, ac) => ac.HasBeenAirborne = true);

    /// <summary>Off the ground before the airborne latch has run — an aircraft spawned in flight — is not awaiting a clearance either.</summary>
    [Fact]
    public void AutoQueue_SkipsADepartureOffTheGroundBeforeTheAirborneLatch() =>
        AssertTheSweepSkips(
            (_, ac) =>
            {
                ac.IsOnGround = false;
                ac.HasBeenAirborne = false;
            }
        );

    [Fact]
    public void AutoQueue_SkipsATrackedDeparture() => AssertTheSweepSkips((_, ac) => ac.Track.Owner = Student);

    [Fact]
    public void AutoQueue_SkipsADepartureWithADepartureMessage() =>
        AssertTheSweepSkips((_, ac) => ac.FlightPlan.DepartureMessage = new DepartureMessage("OAK", new TimeOnly(12, 0)));

    /// <summary>An airborne arrival filed out of another TDLS airport is not that airport's clearance to deliver.</summary>
    [Fact]
    public void AutoQueue_SkipsAnAirborneArrivalFiledFromATdlsAirport() =>
        AssertTheSweepSkips(
            (engine, ac) =>
            {
                Assert.NotNull(TdlsMutations.ResolveFacilityForAirport(engine.Tdls, "KSMF"));
                ac.FlightPlan.Departure = "KSMF";
                ac.FlightPlan.Destination = "KSFO";
                ac.IsOnGround = false;
                ac.HasBeenAirborne = true;
            }
        );

    /// <summary>Puts the grounded OAK departure in the state <paramref name="change"/> makes and asserts the sweep lists nothing.</summary>
    private void AssertTheSweepSkips(Action<SimulationEngine, AircraftState> change)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        AircraftState departure = Departure(engine);
        Assert.True(departure.IsOnGround, "The OAK departure should start on the ground");
        change(engine, departure);

        engine.TickAutoTdlsQueue();

        Assert.Empty(engine.Tdls.Items);
    }

    [Fact]
    public void Tdlsops_SelectsTheConfigAndFlagsFullState()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsOpConfig east = engine.Tdls.Configs[Facility].OpConfigs.First(c => string.Equals(c.Name, "OAKE", StringComparison.Ordinal));

        ActionOutcome outcome = Issue(engine, host, "", "TDLSOPS OAK OAKE");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal(east.Id, engine.Tdls.ActiveOpConfigIds[Facility]);
        Assert.Equal(east.Id, engine.Tdls.ResolveActiveOpConfigId(Facility));
        TdlsChangeSet changes = Assert.Single(host.TdlsChanges);
        Assert.True(changes.FullState);

        ActionOutcome unknown = Issue(engine, host, "", "TDLSOPS OAK NOSUCHCONFIG");

        Assert.False(unknown.Result.Success);
        Assert.Contains("(have: OAKW, OAKE, SFOE)", unknown.Result.Message);
        Assert.Equal(east.Id, engine.Tdls.ActiveOpConfigIds[Facility]);
    }

    /// <summary>
    /// The Sim replay pin: a recording whose log carries the <c>TDLSQ</c> and <c>TDLSS</c> a live run issued rebuilds the
    /// PDC on a fresh engine — the item is Sent, under the same id, with the clearance and the send instant the run had.
    /// Client playback is the caller this is for; before the bodies crossed, the replay host refused both verbs.
    /// </summary>
    [Fact]
    public void Replay_RebuildsTheSentPdcFromTheRecordedVerbs()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine));
        Assert.True(Issue(engine, host, Callsign, "TDLSQ").Result.Success);
        engine.TickOneSecond();
        Assert.True(Issue(engine, host, Callsign, SendCanonical).Result.Success);

        TdlsItemRecord live = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(TdlsItemStatus.Sent, live.Status);

        SessionRecording recording = Recording(engine);

        var replayed = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replayed.Replay(recording, engine.Scenario!.ElapsedSeconds);

        TdlsItemRecord item = Assert.Single(replayed.Tdls.Items.Values);
        Assert.Equal(live.Id, item.Id);
        Assert.Equal(TdlsItemStatus.Sent, item.Status);
        Assert.Equal(live.SentUtc, item.SentUtc);
        Assert.Equal(live.SentPayload, item.SentPayload);
    }

    /// <summary>
    /// The load-time half of the same pin: a departure already in the world when the scenario loads carries no recorded
    /// <c>TDLSQ</c> — the live room's spawn hook queued its PDC — so the replay has to run the hook at elapsed 0 too.
    /// Left to the next second's catch-up sweep the item would exist but be stamped a second late.
    /// </summary>
    [Fact]
    public void Replay_QueuesALoadTimeDeparturesPdcAtElapsedZero()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        TdlsItemRecord live = Queued(engine);
        engine.TickOneSecond();
        engine.TickOneSecond();

        SessionRecording recording = Recording(engine);
        // The premise: nothing in the log queues this PDC. Only the spawn hook can.
        Assert.Empty(recording.Actions);

        var replayed = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replayed.Replay(recording, engine.Scenario!.ElapsedSeconds);

        TdlsItemRecord item = Assert.Single(replayed.Tdls.Items.Values);
        Assert.Equal(live.Id, item.Id);
        Assert.Equal(TdlsItemStatus.Pending, item.Status);
        Assert.Equal(recording.SessionStartUtc!.Value, item.CreatedUtc);
        Assert.Equal(live.CreatedUtc, item.CreatedUtc);
        Assert.Equal(live.ExpiresUtc, item.ExpiresUtc);
    }

    /// <summary>
    /// A flight-plan amendment marks the aircraft's PDC changed. The item record itself carries no flight-plan fields —
    /// the host resolves them from the world when it builds the DTO — so the mark is the whole of what an amendment owes
    /// vTDLS, and without it the change set the host drains is empty and no client learns of the new route.
    /// </summary>
    [Fact]
    public void AmendFlightPlan_MarksTheAircraftsPdcChanged()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        TdlsItemRecord queued = Queued(engine);

        engine.AmendFlightPlan(Callsign, new FlightPlanAmendment(ClearBeaconCode: false, Route: "SUNOL ALTAM"));

        Assert.Equal("SUNOL ALTAM", Departure(engine).FlightPlan.Route);
        TdlsChangeSet changes = engine.Tdls.Changes.Drain();
        Assert.Equal(queued.Id, Assert.Single(changes.ChangedItemIds));
    }

    /// <summary>
    /// An amendment that moves the departure to another TDLS airport expires the item at the old facility — a removal
    /// carrying the old facility id, so a client on that page drops it, with no dump lockout — and the next second's
    /// sweep lists the aircraft afresh, Pending, at the new facility.
    /// </summary>
    [Fact]
    public void AmendFlightPlan_ADepartureAtAnotherTdlsFacilityMovesTheItemThere()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string? sfo = TdlsMutations.ResolveFacilityForAirport(engine.Tdls, "KSFO");
        Assert.NotNull(sfo);
        Assert.NotEqual(Facility, sfo);
        TdlsItemRecord queued = Queued(engine);

        engine.AmendFlightPlan(Callsign, new FlightPlanAmendment(ClearBeaconCode: false, Departure: "KSFO"));

        TdlsRemoval removal = Assert.Single(engine.Tdls.Changes.Drain().Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.Equal(Facility, removal.FacilityId);
        Assert.False(removal.Dumped);
        Assert.Empty(engine.Tdls.Items);

        engine.RunSecond(new SpineCapturingHost(engine));

        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(sfo, item.FacilityId);
        Assert.Equal(TdlsItemStatus.Pending, item.Status);
    }

    /// <summary>A departure moved to an airport no TDLS facility serves leaves the aircraft with no item at all.</summary>
    [Fact]
    public void AmendFlightPlan_ADepartureAtNoTdlsFacilityLeavesNoItem()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Assert.Null(TdlsMutations.ResolveFacilityForAirport(engine.Tdls, "KHWD"));
        TdlsItemRecord queued = Queued(engine);

        engine.AmendFlightPlan(Callsign, new FlightPlanAmendment(ClearBeaconCode: false, Departure: "KHWD"));

        TdlsRemoval removal = Assert.Single(engine.Tdls.Changes.Drain().Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.False(removal.Dumped);

        engine.RunSecond(new SpineCapturingHost(engine));

        Assert.Empty(engine.Tdls.Items);
    }

    /// <summary>
    /// <c>APT</c> writes the filed destination straight onto the flight plan instead of going through
    /// <see cref="SimulationEngine.AmendFlightPlan"/>, and the vTDLS header renders the destination — so the arm that
    /// already reprints the departure strip for it owes the PDC the same mark.
    /// </summary>
    [Fact]
    public void Apt_MarksTheAircraftsPdcChanged()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "APT KSJC");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("KSJC", Departure(engine).FlightPlan.Destination);
        TdlsChangeSet changes = Assert.Single(host.TdlsChanges);
        Assert.Contains(queued.Id, changes.ChangedItemIds);
    }

    /// <summary>
    /// <c>CRUISE</c> is the other filed-field writer that bypasses <see cref="SimulationEngine.AmendFlightPlan"/>: it
    /// rewrites the filed altitude, which the vTDLS header shows as the flight level, so the track arm marks the PDC.
    /// </summary>
    [Fact]
    public void Cruise_MarksTheAircraftsPdcChanged()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "CRUISE 150");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal(15000, Departure(engine).FlightPlan.Altitude.CruiseFeet);
        TdlsChangeSet changes = Assert.Single(host.TdlsChanges);
        Assert.Contains(queued.Id, changes.ChangedItemIds);
    }

    /// <summary>
    /// Moves the session clock <see cref="RunningClockSeconds"/> past its anchor without a tick, so neither the auto-queue
    /// sweep nor the auto-WILCO scheduler can act, and returns the instant a command issued now must stamp.
    /// </summary>
    private static DateTime RunTheClockOn(SimulationEngine engine)
    {
        SimScenarioState scenario = engine.Scenario!;
        DateTime anchor = scenario.SessionStartUtc;
        scenario.ElapsedSeconds = RunningClockSeconds;
        Assert.NotEqual(scenario.SessionStartUtc, scenario.SimTimeUtc);
        Assert.Equal(anchor.AddSeconds(RunningClockSeconds), scenario.SimTimeUtc);
        return scenario.SimTimeUtc;
    }

    [Fact]
    public void Tdlsq_WithNoItem_CreatesAPendingPdcOnTheRunningClock()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.Empty(engine.Tdls.Items);
        DateTime now = RunTheClockOn(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSQ");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(TdlsItemStatus.Pending, item.Status);
        Assert.Equal(Facility, item.FacilityId);
        Assert.Equal(Callsign, item.AircraftId);
        Assert.Equal(now, item.CreatedUtc);
        Assert.Equal(now + TdlsMutations.DefaultTtl, item.ExpiresUtc);
    }

    [Fact]
    public void Tdlss_StampsTheSendOnTheRunningClock()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        DateTime now = RunTheClockOn(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, SendCanonical);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal(now, engine.Tdls.Items[queued.Id].SentUtc);
    }

    [Fact]
    public void Tdlsw_StampsTheWilcoOnTheRunningClock()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        Assert.True(Issue(engine, host, Callsign, SendCanonical).Result.Success);
        DateTime now = RunTheClockOn(engine);
        // The auto-WILCO is overdue but has not fired without a tick, so the WILCO below is the handler's.
        Assert.True(engine.Tdls.ScheduledWilcoAt.ContainsKey(queued.Id));

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSW");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Contains("acknowledged (WILCO)", outcome.Result.Message, StringComparison.Ordinal);
        TdlsItemRecord item = engine.Tdls.Items[queued.Id];
        Assert.Equal(TdlsItemStatus.Wilco, item.Status);
        Assert.Equal(now, item.WilcoUtc);
    }

    [Fact]
    public void Tdlsq_AlreadyPending_IsIdempotent()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSQ");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Single(engine.Tdls.Items);
    }

    [Fact]
    public void Tdlsq_OnADumpedLockout_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.Tdls.Dumped.Add(new DumpedKey(Facility, Callsign));

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSQ");

        Assert.False(outcome.Result.Success);
        Assert.Contains("dumped", outcome.Result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tdlsq_WithNoTdlsFacility_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.Tdls.Configs.Clear();

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSQ");

        Assert.False(outcome.Result.Success);
        Assert.Contains("No TDLS facility", outcome.Result.Message);
    }

    [Fact]
    public void Tdlss_MissingMandatoryExpect_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        RequireExpectAtOak(engine);
        Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSS |OAKLAND4|ALTAM|||5000||120.9|");

        Assert.False(outcome.Result.Success);
        Assert.Contains("Expect", outcome.Result.Message);
    }

    [Fact]
    public void Tdlss_WithoutAQueuedPdc_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        ActionOutcome outcome = Issue(engine, host, Callsign, SendCanonical);

        Assert.False(outcome.Result.Success);
        Assert.Contains("No queued PDC", outcome.Result.Message);
    }

    [Fact]
    public void TdlsDump_WithNoItem_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSDUMP");

        Assert.False(outcome.Result.Success);
        Assert.Contains("No PDC", outcome.Result.Message);
    }

    /// <summary>YAAT-4141: a deleted aircraft takes its PDC with it — removed, not dumped, so a respawn is listed again.</summary>
    [Fact]
    public void Delete_RemovesTheAircraftsPdcWithoutLockout()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "DEL");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Empty(engine.Tdls.Items);
        Assert.DoesNotContain(new DumpedKey(Facility, Callsign), engine.Tdls.Dumped);
        TdlsRemoval removal = Assert.Single(Assert.Single(host.TdlsChanges).Removed);
        Assert.Equal(queued.Id, removal.ItemId);
        Assert.False(removal.Dumped);
    }

    /// <summary>A new aircraft spawned under the same callsign at the same facility is listed again after the delete: no lockout.</summary>
    [Fact]
    public void Delete_RespawnAtTheSameFacility_IsListedAgain()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);
        Assert.True(Issue(engine, host, Callsign, "DEL").Result.Success);

        var respawn = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = new LatLon(37.7213, -122.2208),
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "KOAK", Destination = "KSFO" },
        };
        engine.World.AddAircraft(respawn);
        engine.AfterAircraftSpawned(respawn);

        TdlsItemRecord fresh = Assert.Single(engine.Tdls.Items.Values);
        Assert.NotEqual(queued.Id, fresh.Id);
        Assert.Equal(Callsign, fresh.AircraftId);
        Assert.Equal(Facility, fresh.FacilityId);
        Assert.Equal(TdlsItemStatus.Pending, fresh.Status);
        Assert.DoesNotContain(new DumpedKey(Facility, Callsign), engine.Tdls.Dumped);
        Assert.DoesNotContain(new DumpedKey(Facility, Callsign), engine.Tdls.Expired);
    }

    /// <summary>
    /// A TDLSQ sent with a lowercase callsign resolves the aircraft first, so the item stores and broadcasts the
    /// aircraft's own uppercase spelling rather than the raw typed input. A missing aircraft keeps the raw input, which
    /// only TDLSDUMP's orphan path can act on.
    /// </summary>
    [Fact]
    public void Tdlsq_WithALowercaseCallsign_StoresTheAircraftsSpelling()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        ActionOutcome outcome = Issue(engine, host, Callsign.ToLowerInvariant(), "TDLSQ");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        TdlsItemRecord item = Assert.Single(engine.Tdls.Items.Values);
        Assert.Equal(Callsign, item.AircraftId);
    }

    /// <summary>
    /// Every TDLS verb is classified <see cref="ActionScope.Callsign"/> now, so a missing aircraft reaches the handler,
    /// which refuses all four with its own unquoted "Aircraft X not found" (TDLSDUMP having no orphaned item to clear).
    /// </summary>
    [Theory]
    [InlineData("TDLSQ")]
    [InlineData("TDLSS 10 MIN|OAKLAND4|ALTAM||CLIMB VIA SID|5000||120.9|")]
    [InlineData("TDLSW")]
    [InlineData("TDLSDUMP")]
    public void TdlsVerbs_OnAMissingAircraft_RefuseWithTheHandlersMessage(string command)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        ActionOutcome outcome = Issue(engine, host, "N42416", command);

        Assert.False(outcome.Result.Success);
        Assert.Equal(ActionScope.Callsign, outcome.Trace.Scope);
        Assert.Equal("Aircraft N42416 not found", outcome.Result.Message);
    }

    [Fact]
    public void Tdlsw_OnAPendingItem_IsABenignNoop()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        TdlsItemRecord queued = Queued(engine);

        ActionOutcome outcome = Issue(engine, host, Callsign, "TDLSW");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal(TdlsItemStatus.Pending, engine.Tdls.Items[queued.Id].Status);
    }
}
