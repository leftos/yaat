using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Strips;

/// <summary>
/// The flight-strip bodies on the bare engine: the spawn hook's auto-print, the approach student's takeoff-roll
/// print, the creating verbs behind <c>SEP</c> / <c>HSC</c>, the deferred strip dispatch the engine applies itself,
/// and the change tracker the router and the post-physics drain step hand to the host. They decide from engine state
/// alone — the scenario, the student position and the ARTCC's bay configuration — so a plain
/// <see cref="SimulationEngine.RunSecond"/> over the real ZOA data reaches every gate the live room reaches, with no
/// server in the process.
/// </summary>
public class StripStepTests
{
    private const string Callsign = "SWA1234";
    private const string FatCallsign = "SKW5150";
    private const string ArrivalCallsign = "ASA451";

    /// <summary>An IFR departure filed at KOAK, parked on the field — what the spawn-time strip auto-print is for.</summary>
    private const string DepartureAtOak = """
        {
          "id": "strip-departure",
          "name": "Strip departure at OAK",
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

    /// <summary>The same shape at KFAT, whose ATCT/TRACON carries the "Friant" bay the FAT_F_APP student's strips print into.</summary>
    private const string DepartureAtFat = """
        {
          "id": "strip-departure-fat",
          "name": "Strip departure at FAT",
          "artccId": "ZOA",
          "primaryAirportId": "FAT",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SKW5150",
              "aircraftType": "CRJ2",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 36.7762, "lon": -119.7181 },
                "altitude": 336,
                "heading": 290,
                "speed": 0
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KFAT",
                "destination": "KLAX",
                "cruiseAltitude": 24000,
                "cruiseSpeed": 250,
                "route": "",
                "remarks": "",
                "aircraftType": "CRJ2"
              },
              "presetCommands": [],
              "spawnDelay": 0,
              "airportId": "FAT",
              "difficulty": "Easy"
            }
          ]
        }
        """;

    /// <summary>An IFR arrival inbound to KOAK, ~40 nm out at 250 KIAS — inside the 20-minute auto-print window.</summary>
    private const string ArrivalToOak = """
        {
          "id": "strip-arrival",
          "name": "Strip arrival at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "ASA451",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.7213, "lon": -121.37 },
                "altitude": 8000,
                "heading": 270,
                "speed": 250
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KSEA",
                "destination": "KOAK",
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

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StripStepTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// A bare engine with the ZOA configuration resolved and the student position set by hand — the Sim's own scenario
    /// load resolves neither — then the strip/TDLS initialisation the server's load runs, which is what pre-creates
    /// the position's empty racks.
    /// </summary>
    private SimulationEngine? Engine(string scenarioJson, string positionCallsign, string positionType)
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(scenarioJson, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars(positionCallsign, positionCallsign[..3], 3, "O");
        scenario.StudentPositionType = positionType;
        engine.InitializeFromArtcc();
        return engine;
    }

    private static AircraftState Departure(SimulationEngine engine, string callsign) => engine.FindAircraft(callsign)!;

    private static ActionOutcome Issue(SimulationEngine engine, IActionHost host, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null), host);

    /// <summary>A recording of everything <paramref name="engine"/> has run so far, carrying the ARTCC the replay re-initialises from.</summary>
    private SessionRecording Recording(SimulationEngine engine, string scenarioJson)
    {
        SimScenarioState scenario = engine.Scenario!;
        return new SessionRecording
        {
            ScenarioJson = scenarioJson,
            RngSeed = 7,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
            ArtccConfigJson = JsonSerializer.Serialize(_zoa, RecordingJsonOptions.Default),
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            StudentPositionState = new ReplayStudentPosition(scenario.StudentPosition, scenario.StudentTcp, scenario.StudentPositionType, false),
        };
    }

    private static List<string> StripIds(SimulationEngine engine) => [.. engine.Strips.Items.Keys.Order(StringComparer.Ordinal)];

    private AccessibleBay Bay(string positionCallsign, string bayName) =>
        _zoa!.GetAllAccessibleStripBays(positionCallsign).Single(b => b.Bay.Name == bayName);

    [Fact]
    public void AfterAircraftSpawned_TowerStudent_PrintsIntoTheFirstGroundBay()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal($"STRIP_{Callsign}", strip.Id);
        Assert.Equal(Callsign, strip.AircraftId);
        Assert.Equal((int)StripItemType.DepartureStrip, strip.Type);
        Assert.Equal(Bay("OAK_TWR", "Ground 1").Bay.Id, strip.BayId);
        Assert.Equal("OAK", strip.FacilityId);
        Assert.Equal(0, strip.Rack);
        Assert.Empty(engine.Strips.DeparturePrinterQueue);
        Assert.Contains(strip.Id, engine.Strips.Bays[strip.BayId]["0"][0]);
    }

    [Fact]
    public void AfterAircraftSpawned_GroundStudent_PrintsToThePrinterQueue()
    {
        if (Engine(DepartureAtOak, "OAK_GND", "GND") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal($"STRIP_{Callsign}", strip.Id);
        Assert.Equal("", strip.BayId);
        Assert.Equal([strip.Id], engine.Strips.DeparturePrinterQueue);
    }

    [Fact]
    public void AfterAircraftSpawned_ConfiguredPlacementWinsAndClampsTheRack()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        AccessibleBay local = Bay("OAK_TWR", "Local 1");
        engine.Scenario!.InitialStripBayByCallsign[Callsign] = new ScenarioStripBayAssignment("OAK", local.Bay.Id, 99);

        engine.AfterAircraftSpawned(Departure(engine, Callsign));

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal(local.Bay.Id, strip.BayId);
        Assert.Equal(local.Bay.NumberOfRacks - 1, strip.Rack);
        Assert.Empty(engine.Strips.DeparturePrinterQueue);
    }

    [Fact]
    public void AfterAircraftSpawned_ApproachStudent_PrintsNothingUntilTakeoffRoll()
    {
        if (Engine(DepartureAtFat, "FAT_F_APP", "APP") is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Departure(engine, FatCallsign);
        engine.AfterAircraftSpawned(aircraft);

        Assert.Empty(engine.Strips.Items);

        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new TakeoffPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));

        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal($"STRIP_{FatCallsign}", strip.Id);
        Assert.Equal(Bay("FAT_F_APP", "FRIANT").Bay.Id, strip.BayId);
        StripChangeSet changes = Assert.Single(spine.StripChanges);
        Assert.Contains(strip.Id, changes.ChangedItemIds);
    }

    [Fact]
    public void Sep_AndHsc_CreateOnTheBareHostAndBakeTheirIds()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        StripBayConfig ground = Bay("OAK_TWR", "Ground 1").Bay;

        ActionOutcome separator = Issue(engine, host, "", "SEP W OAK/Ground 1/1/1 Foo");

        Assert.True(separator.Result.Success, separator.Result.Message);
        StripItemRecord sepRecord = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("SEP_", StringComparison.Ordinal));
        Assert.Equal((int)StripItemType.WhiteSeparator, sepRecord.Type);
        Assert.Equal(ground.Id, sepRecord.BayId);
        Assert.Equal(["Foo"], sepRecord.FieldValues);
        Assert.Equal(sepRecord.Id, separator.ToRecord!.StripId);

        ActionOutcome half = Issue(engine, host, "", @"HSC OAK/Ground 1/1 a\b");

        Assert.True(half.Result.Success, half.Result.Message);
        StripItemRecord halfRecord = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("HSTRIP_", StringComparison.Ordinal));
        Assert.Equal((int)StripItemType.HalfStripLeft, halfRecord.Type);
        Assert.Equal(ground.Id, halfRecord.BayId);
        Assert.Equal(halfRecord.Id, half.ToRecord!.StripId);

        // Re-applying the records over the engine that already holds their ids creates nothing: the ids are baked, so
        // the verbs reuse them instead of minting a second item beside the one the restore carried in.
        engine.Actions.Apply(separator.ToRecord!, host);
        engine.Actions.Apply(half.ToRecord!, host);

        Assert.Equal(2, engine.Strips.Items.Count);
    }

    [Fact]
    public void DeferredAnnotate_AppliesInsideTheEngine()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Departure(engine, Callsign);
        engine.AfterAircraftSpawned(aircraft);
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        engine.DispatchPresetCommands(
            new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = "WAIT 1 AN 1 ✓", TimeOffset = 0 }] }
        );

        Assert.Single(aircraft.DeferredDispatches);
        Assert.Equal("", engine.Strips.Items[stripId].FieldValues[10]);

        engine.TickOneSecond();
        engine.TickOneSecond();

        Assert.Empty(aircraft.PendingStripDispatches);
        // Box 1 is FieldValues[10]; the annotation is applied by the engine's own strip step, with no host involved.
        Assert.Equal("✓", engine.Strips.Items[stripId].FieldValues[10]);
    }

    /// <summary>
    /// The same deferred annotation typed by a controller instead of loaded as a preset. It reaches the engine through
    /// the action router, where the scoped-special splitter sees a comma-less block that expands to two commands
    /// (<c>WAIT</c> + <c>AN</c>) — it must decline to split it, or the router re-routes byte-identical text forever and
    /// the process dies on a stack overflow. Declined, the aviation arm builds the <c>WAIT</c> block exactly as the
    /// preset path does.
    /// </summary>
    [Fact]
    public void WaitPrefixedStripVerb_IssuedThroughTheRouter_AppliesAfterTheWait()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        ActionOutcome outcome = Issue(engine, host, Callsign, "WAIT 1 AN 1 ✓");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("", engine.Strips.Items[stripId].FieldValues[10]);

        engine.TickOneSecond();
        engine.TickOneSecond();

        // Box 1 is FieldValues[10] — the annotation lands when the WAIT fires, not at issue time.
        Assert.Equal("✓", engine.Strips.Items[stripId].FieldValues[10]);

        // One recorded command, the text as typed: the router did not split it into units.
        RecordedCommand recorded = Assert.Single(engine.Scenario!.ActionLog.OfType<RecordedCommand>());
        Assert.Equal("WAIT 1 AN 1 ✓", recorded.Command);
    }

    [Fact]
    public void ChangeSet_DeliversItemsBeforeFullState()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);

        StripChangeSet changes = Assert.Single(spine.StripChanges);
        Assert.Equal(stripId, Assert.Single(changes.ChangedItemIds));
        Assert.True(changes.FullState);
    }

    /// <summary>
    /// A <c>STRIP</c> move rewrites the record's slot in place rather than through a mutation, so nothing else marks
    /// the id — and the move's own full-state push carries the rack layout, not the item. Without the mark the
    /// receiving facility's client is handed an id it has no <see cref="StripItemRecord"/> for and the slot renders
    /// empty. The spawn print is drained first, so what the assertions see is the move's alone.
    /// </summary>
    [Fact]
    public void StripMove_MarksTheMovedItemChanged()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);
        Assert.Single(spine.StripChanges);

        ActionOutcome moved = Issue(engine, spine, Callsign, "STRIP OAK/Local 1/1/1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal(Bay("OAK_TWR", "Local 1").Bay.Id, engine.Strips.Items[stripId].BayId);

        engine.RunSecond(spine);

        StripChangeSet changes = spine.StripChanges[^1];
        Assert.Contains(stripId, changes.ChangedItemIds);
        Assert.True(changes.FullState);
    }

    /// <summary>
    /// The <c>SCAN</c> twin: the copy is written straight into the items, so it is the body that has to mark it. The
    /// copy is the whole point of the verb — the receiving facility has never seen the record — so an unmarked one
    /// leaves the pushed slot empty on the very client it was scanned to.
    /// </summary>
    [Fact]
    public void Scan_MarksTheCopyChanged()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        // OAK_TWR's STARS TCP lives in NCT's configuration, which is what makes NCT's bay an external destination.
        engine.Scenario!.StudentPosition = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string sourceId = Assert.Single(engine.Strips.Items.Values).Id;

        var spine = new SpineCapturingHost(engine);
        engine.RunSecond(spine);
        Assert.Single(spine.StripChanges);

        ActionOutcome scanned = Issue(engine, spine, Callsign, "SCAN NCT/NCT");

        Assert.True(scanned.Result.Success, scanned.Result.Message);
        engine.RunSecond(spine);

        string copyId = Assert.Single(engine.Strips.Items.Keys, id => !string.Equals(id, sourceId, StringComparison.Ordinal));
        StripChangeSet changes = spine.StripChanges[^1];
        Assert.Contains(copyId, changes.ChangedItemIds);
        Assert.True(changes.FullState);
    }

    /// <summary>
    /// <c>HSM</c> relocates through the same mutation the <c>STRIP</c> move uses and rewrites the record afterwards,
    /// so the mark has to come from the mutation. The create's own change set is drained first, leaving the move's
    /// alone for the assertions.
    /// </summary>
    [Fact]
    public void HalfStripMove_MarksTheMovedItemChanged()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        ActionOutcome created = Issue(engine, spine, "", @"HSC OAK/Ground 1/1 a\b");

        Assert.True(created.Result.Success, created.Result.Message);
        string halfStripId = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("HSTRIP_", StringComparison.Ordinal)).Id;
        engine.RunSecond(spine);
        int beforeMove = spine.StripChanges.Count;

        ActionOutcome moved = Issue(engine, spine, "", $"HSM {halfStripId} OAK/Local 1/1/1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal(Bay("OAK_TWR", "Local 1").Bay.Id, engine.Strips.Items[halfStripId].BayId);
        Assert.True(spine.StripChanges.Count > beforeMove, "the half-strip move should have reached the host");

        StripChangeSet changes = spine.StripChanges[^1];
        Assert.Contains(halfStripId, changes.ChangedItemIds);
        Assert.True(changes.FullState);
    }

    /// <summary>The <c>SEPM</c> twin of <see cref="HalfStripMove_MarksTheMovedItemChanged"/>.</summary>
    [Fact]
    public void SeparatorMove_MarksTheMovedItemChanged()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        ActionOutcome created = Issue(engine, spine, "", "SEP W OAK/Ground 1/1/1 Foo");

        Assert.True(created.Result.Success, created.Result.Message);
        string separatorId = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("SEP_", StringComparison.Ordinal)).Id;
        engine.RunSecond(spine);
        int beforeMove = spine.StripChanges.Count;

        ActionOutcome moved = Issue(engine, spine, "", $"SEPM {separatorId} OAK/Local 1/1/1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal(Bay("OAK_TWR", "Local 1").Bay.Id, engine.Strips.Items[separatorId].BayId);
        Assert.True(spine.StripChanges.Count > beforeMove, "the separator move should have reached the host");

        StripChangeSet changes = spine.StripChanges[^1];
        Assert.Contains(separatorId, changes.ChangedItemIds);
        Assert.True(changes.FullState);
    }

    /// <summary>
    /// The amendment reprint draws an id like a creating verb, so it bakes it onto the derived
    /// <see cref="RecordedAmendFlightPlan"/> the <c>FP</c> arm appends — the record a replay reprints from — and onto
    /// the command record through the <c>ctx.StripId</c> channel. Re-applying either record over an engine that already holds the id prints nothing,
    /// which is what keeps a rewind across an amendment from stacking a second departure strip, and a from-scratch
    /// replay lands on the same id set the live run had. The spawn strip sits in a bay here, so
    /// <c>STRIP_{callsign}</c> is taken and the reprint has to mint a duplicate id — the case a re-mint cannot
    /// reproduce.
    /// </summary>
    [Fact]
    public void Amendment_ReprintBakesItsIdAndAReplayDoesNotStackASecondCopy()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        StripItemRecord spawned = Assert.Single(engine.Strips.Items.Values);
        Assert.Empty(engine.Strips.DeparturePrinterQueue);

        ActionOutcome outcome = Issue(engine, host, Callsign, "FP B738/L 350 OAK LAX");

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        string reprinted = Assert.Single(engine.Strips.DeparturePrinterQueue);
        Assert.NotEqual(spawned.Id, reprinted);
        Assert.Equal(2, engine.Strips.Items.Count);

        // Both records the amendment wrote carry the id the reprint drew. The derived one is what a replay reprints
        // from — a recorded FP returns at the arm's IsRecorded guard — so the command record's copy is written but
        // never read back.
        RecordedAmendFlightPlan amendment = Assert.Single(engine.Scenario!.ActionLog.OfType<RecordedAmendFlightPlan>());
        Assert.Equal(reprinted, amendment.StripId);
        Assert.Equal(reprinted, outcome.ToRecord!.StripId);

        SessionRecording recording = Recording(engine, DepartureAtOak);
        List<string> liveIds = StripIds(engine);

        // Re-applied over the engine that already holds the id — a snapshot-based restore's shape — neither record
        // prints: the derived one because the reprint finds its baked id, the command one because the arm refuses a
        // recorded FP outright.
        engine.Actions.ApplyRecorded(amendment, host);
        Assert.Equal(liveIds, StripIds(engine));

        engine.Actions.Apply(outcome.ToRecord!, host);
        Assert.Equal(liveIds, StripIds(engine));

        // And from scratch: the spawn hook prints the bay strip at t=0, the log reprints under the baked id.
        var replayed = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replayed.Replay(recording, engine.Scenario.ElapsedSeconds);

        Assert.Equal(liveIds, StripIds(replayed));
    }

    /// <summary>
    /// A recorded amendment whose aircraft is not in the world — its aircraft left before the replay reached it — is a
    /// refused record: the router answers the amendment's failure and prints no strip for it.
    /// </summary>
    [Fact]
    public void AmendmentReplay_ForAMissingCallsign_FailsAndReprintsNoStrip()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        List<string> before = StripIds(engine);
        var amendment = new RecordedAmendFlightPlan(
            1.0,
            "NOPE123",
            new FlightPlanAmendment(ClearBeaconCode: false, Remarks: "AMENDED"),
            "STRIP_NOPE123",
            null
        );

        CommandResult result = engine.Actions.ApplyRecorded(amendment, host);

        Assert.False(result.Success, result.Message);
        Assert.Equal(before, StripIds(engine));
        Assert.Empty(engine.Strips.DeparturePrinterQueue);
    }

    /// <summary>
    /// The arrival auto-print is gated on the owning facility's <c>enableArrivalStrips</c>: OAK ATCT has it off in the
    /// real ZOA configuration — real vStrips never auto-prints arrivals there — while NCT has it on. Same aircraft,
    /// same ETA, two student positions.
    /// </summary>
    [Fact]
    public void ArrivalAutoPrint_GatedOnEnableArrivalStrips()
    {
        if (Engine(ArrivalToOak, "OAK_TWR", "TWR") is not { } off)
        {
            return;
        }

        Assert.False(Bay("OAK_TWR", "Ground 1").Owner.FlightStripsConfiguration!.EnableArrivalStrips);

        off.TickAutoArrivalStrips();

        Assert.Empty(off.Strips.Items);

        // OAK_APP is an NCT position, and NCT does enable arrival strips.
        SimulationEngine on = Engine(ArrivalToOak, "OAK_APP", "APP")!;
        Assert.True(Bay("OAK_APP", "NCT").Owner.FlightStripsConfiguration!.EnableArrivalStrips);

        on.TickAutoArrivalStrips();

        StripItemRecord strip = Assert.Single(on.Strips.Items.Values);
        Assert.Equal($"ARRIVAL_{ArrivalCallsign}", strip.Id);
        Assert.Equal((int)StripItemType.ArrivalStrip, strip.Type);
        Assert.Equal("NCT", strip.FacilityId);
        Assert.Equal([strip.Id], on.Strips.ArrivalPrinterQueue);
    }

    /// <summary>
    /// <see cref="StripItemRecord.Type"/> is the wire number, and <see cref="StripMutations"/> still carries the
    /// handful of them it compares against as <c>int</c> constants. They and the enum are one numbering or a strip
    /// created through one and matched through the other silently changes kind.
    /// </summary>
    [Fact]
    public void StripItemType_AgreesWithTheMutationConstants()
    {
        Assert.Equal(StripMutations.DepartureStripType, (int)StripItemType.DepartureStrip);
        Assert.Equal(StripMutations.ArrivalStripType, (int)StripItemType.ArrivalStrip);
        Assert.Equal(StripMutations.HalfStripLeft, (int)StripItemType.HalfStripLeft);
        Assert.Equal(StripMutations.HalfStripRight, (int)StripItemType.HalfStripRight);
        Assert.Equal(StripMutations.BlankStripType, (int)StripItemType.BlankStrip);

        // IsSeparator is the fifth reader of the numbering: exactly the four separator styles, nothing else.
        foreach (StripItemType type in Enum.GetValues<StripItemType>())
        {
            bool isSeparator =
                type
                is StripItemType.HandwrittenSeparator
                    or StripItemType.WhiteSeparator
                    or StripItemType.RedSeparator
                    or StripItemType.GreenSeparator;
            Assert.Equal(isSeparator, StripMutations.IsSeparator((int)type));
        }
    }

    /// <summary>
    /// A strip pushed to another facility's bay has no receiver unless someone is signed on there, and the engine
    /// answers that from its own <see cref="SimulationEngine.Attendance"/> — the recorded derivation of the room's CRC
    /// clients — so every run kind reaches the same verdict.
    /// </summary>
    [Fact]
    public void Scan_WarnsWhenNoAttendedPositionStaffsTheReceivingFacility()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        // OAK_TWR's STARS TCP lives in NCT's configuration, which is what resolves a TCP code from this position.
        engine.Scenario!.StudentPosition = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));

        ActionOutcome unattended = Issue(engine, host, Callsign, "SCAN NCT/NCT");

        Assert.True(unattended.Result.Success, unattended.Result.Message);
        Assert.Contains("no controller connected at NCT", unattended.Result.Message);

        // TCP 2B is NCT's: attending it staffs the receiving facility.
        AttendanceTestSupport.Attend(engine, "2B");
        Assert.NotEmpty(engine.Attendance.PositionIds);

        ActionOutcome attended = Issue(engine, host, Callsign, "SCAN NCT/NCT");

        Assert.True(attended.Result.Success, attended.Result.Message);
        Assert.DoesNotContain("no controller connected", attended.Result.Message);
    }

    /// <summary>
    /// Blanks are fungible, so <c>BLANKD &lt;facility&gt;/&lt;bay&gt;</c> with no rack deletes one wherever it sits —
    /// including outside rack 1. The mandatory facility qualifier puts a slash in token 0, which the old
    /// "a slash means a rack was typed" test read as a rack, pinning the search to rack 1.
    /// </summary>
    [Fact]
    public void BlankDelete_NoRack_DeletesABlankOutsideRackZero()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome created = Issue(engine, host, "", "BLANK OAK/Ground 1/2");

        Assert.True(created.Result.Success, created.Result.Message);
        StripItemRecord blank = Assert.Single(engine.Strips.Items.Values, i => i.Type == StripMutations.BlankStripType);
        Assert.Equal(1, blank.Rack); // wire rack 2 → rack index 1, outside the rack the search used to be pinned to

        ActionOutcome deleted = Issue(engine, host, "", "BLANKD OAK/Ground 1");

        Assert.True(deleted.Result.Success, deleted.Result.Message);
        Assert.DoesNotContain(engine.Strips.Items.Values, i => i.Type == StripMutations.BlankStripType);
    }

    /// <summary>
    /// The pick among several blanks is deterministic — lowest rack, then lowest index — because the item store
    /// enumerates in no stable order and a recording has to replay byte-for-byte.
    /// </summary>
    [Fact]
    public void BlankDelete_NoRack_PicksLowestRackThenIndex()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome rack0First = Issue(engine, host, "", "BLANK OAK/Ground 1/1");
        ActionOutcome rack1First = Issue(engine, host, "", "BLANK OAK/Ground 1/2");
        Assert.True(rack0First.Result.Success, rack0First.Result.Message);
        Assert.True(rack1First.Result.Success, rack1First.Result.Message);
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/1").Result.Success);

        ActionOutcome deleted = Issue(engine, host, "", "BLANKD OAK/Ground 1");

        Assert.True(deleted.Result.Success, deleted.Result.Message);
        Assert.NotNull(rack0First.ToRecord);
        Assert.NotNull(rack1First.ToRecord);
        List<StripItemRecord> remaining = [.. engine.Strips.Items.Values.Where(i => i.Type == StripMutations.BlankStripType)];
        Assert.Equal(2, remaining.Count);
        Assert.DoesNotContain(remaining, i => i.Id == rack0First.ToRecord.StripId); // the lowest rack-and-index blank
        Assert.Contains(remaining, i => (i.Id == rack1First.ToRecord.StripId) && (i.Rack == 1) && (i.Index == 0));
        Assert.Contains(remaining, i => (i.Rack == 0) && (i.Index == 0)); // the other wire-rack-1 blank, slid into the freed slot
    }

    /// <summary>
    /// A rack that IS given still narrows the search to that rack: a bay with a blank only in rack 2 fails a
    /// <c>BLANKD</c> aimed at its (empty) rack 1.
    /// </summary>
    [Fact]
    public void BlankDelete_WithRack_OnlySearchesThatRack()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/2").Result.Success);

        ActionOutcome deleted = Issue(engine, host, "", "BLANKD OAK/Ground 1/1");

        Assert.False(deleted.Result.Success);
        Assert.Contains("No blank strips in Ground 1", deleted.Result.Message);
        Assert.Single(engine.Strips.Items.Values, i => i.Type == StripMutations.BlankStripType);
    }

    /// <summary>
    /// A rack past the bay's count is the same typo whether the verb creates or deletes. <c>BLANKD</c> used to search
    /// the impossible rack, find nothing and report the bay empty — a message about the bay, not the rack that was
    /// asked for. It answers with the text the <c>BLANK</c> create answers with instead.
    /// </summary>
    [Fact]
    public void BlankDelete_RackOutOfRange_ReportsRackOutOfRange()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome created = Issue(engine, host, "", "BLANK OAK/Ground 1/99");
        ActionOutcome deleted = Issue(engine, host, "", "BLANKD OAK/Ground 1/99");

        Assert.False(created.Result.Success);
        Assert.Contains("out of range", created.Result.Message);
        Assert.Equal(created.Result.Message, deleted.Result.Message);
        Assert.Empty(engine.Strips.Items.Values);
    }

    /// <summary>
    /// Every strip verb reports an out-of-range rack by the 1-based number the user typed. <c>SEP</c> was the lone
    /// outlier: its create handler printed the 0-based internal rack, so <c>SEP … /99</c> on a 3-rack bay answered
    /// "Rack 98 out of range" — a rack the user never typed. Mirrors <c>BLANK</c>/<c>RACKSORT</c>/<c>STRIP</c>, which
    /// all report <c>rack + 1</c>.
    /// </summary>
    [Fact]
    public void SeparatorCreate_RackOutOfRange_ReportsOneBasedRack()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome created = Issue(engine, host, "", "SEP W OAK/Ground 1/99 Foo");

        Assert.False(created.Result.Success);
        Assert.Contains("out of range", created.Result.Message);
        // The wire rack is 1-based; the error must name the rack the user typed (99), not the 0-based internal index (98).
        Assert.Contains("Rack 99", created.Result.Message);
        Assert.DoesNotContain("Rack 98", created.Result.Message);
    }

    /// <summary>
    /// A blank is moved by the client's own drag idiom — a <c>BLANK</c> create at the target slot plus a
    /// <c>BLANKD</c> of the source left behind; no verb relocates one in place — so the create's insert is what shifts
    /// the blanks it lands in front of. <c>BLANKD</c> picks by the slot a blank's record caches, so a blank shifted
    /// down the rack that still claims its old position makes the pick delete the wrong one. Here the dragged blank
    /// lands at the bottom slot: the blank now first by position is the newcomer, and that is the one a bay-wide
    /// <c>BLANKD</c> has to delete.
    /// </summary>
    [Fact]
    public void BlankDelete_AfterMovingABlank_PicksByCurrentPosition()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/1").Result.Success);
        string bottomId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/1").Result.Success);
        string topId = Assert.Single(engine.Strips.Items.Values, i => !string.Equals(i.Id, bottomId, StringComparison.Ordinal)).Id;

        ActionOutcome dragged = Issue(engine, host, "", "BLANK OAK/Ground 1/1/1");
        Assert.True(dragged.Result.Success, dragged.Result.Message);
        string movedId = Assert
            .Single(
                engine.Strips.Items.Values,
                i => !string.Equals(i.Id, bottomId, StringComparison.Ordinal) && !string.Equals(i.Id, topId, StringComparison.Ordinal)
            )
            .Id;
        Assert.True(Issue(engine, host, "", $"BLANKD {topId}").Result.Success);

        ActionOutcome deleted = Issue(engine, host, "", "BLANKD OAK/Ground 1");

        Assert.True(deleted.Result.Success, deleted.Result.Message);
        Assert.DoesNotContain(engine.Strips.Items.Values, i => string.Equals(i.Id, movedId, StringComparison.Ordinal));
        Assert.Contains(engine.Strips.Items.Values, i => string.Equals(i.Id, bottomId, StringComparison.Ordinal));
    }

    /// <summary>
    /// A half-strip is appended at the rack tail, behind whatever the rack already holds, so its record has to name
    /// that tail slot — not the slot 0 it was built with before the append placed it. Every other item in the row
    /// keeps naming its own slot too.
    /// </summary>
    [Fact]
    public void HalfStripCreate_AppendedBehindBlanks_RecordsNameTheirRowSlots()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        string bayId = Bay("OAK_TWR", "Ground 1").Bay.Id;
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/1").Result.Success);
        Assert.True(Issue(engine, host, "", "BLANK OAK/Ground 1/1").Result.Success);

        ActionOutcome half = Issue(engine, host, "", @"HSC OAK/Ground 1/1 a\b");

        Assert.True(half.Result.Success, half.Result.Message);
        string halfId = half.ToRecord!.StripId!;
        List<string> row = engine.Strips.Bays[bayId]["0"][0];
        Assert.Equal(2, row.IndexOf(halfId));
        AssertRowRecordsNameTheirSlots(engine, bayId, rack: 0);
    }

    /// <summary>
    /// Deleting an item closes the gap it leaves, so every item behind it moves down one slot, and each record has
    /// to follow. <c>SEPD</c>'s numeric locator matches a separator by the slot its record names: a separator that
    /// slid into slot 1 but still claims slot 2 is not found at the position the controller sees it at.
    /// </summary>
    [Fact]
    public void Delete_AheadOfASeparator_SepdFindsItAtItsNewPosition()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome blank = Issue(engine, host, "", "BLANK OAK/Ground 1/1");
        Assert.True(blank.Result.Success, blank.Result.Message);
        ActionOutcome separator = Issue(engine, host, "", "SEP W OAK/Ground 1/1/2 Foo");
        Assert.True(separator.Result.Success, separator.Result.Message);
        Assert.True(Issue(engine, host, "", $"BLANKD {blank.ToRecord!.StripId}").Result.Success);

        ActionOutcome deleted = Issue(engine, host, "", "SEPD OAK/Ground 1/1 1");

        Assert.True(deleted.Result.Success, deleted.Result.Message);
        Assert.DoesNotContain(engine.Strips.Items.Values, i => string.Equals(i.Id, separator.ToRecord!.StripId, StringComparison.Ordinal));
    }

    // ── Pen ink ──────────────────────────────────────────────────

    private static StripInkStroke InkStroke(int points = 3, int colour = 0) =>
        new(colour, 20, false, [.. Enumerable.Range(0, points).Select(i => new StripInkPoint(8 + i, 16))], []);

    private static StripInk OneStroke(int points = 3, int colour = 0) => new([InkStroke(points, colour)]);

    private static CommandResult AppendInk(SimulationEngine engine, string stripId, StripInk stroke) =>
        StripMutations.AppendInk(engine.Strips, stripId, stroke);

    private static void AssertInked(SimulationEngine engine, string stripId, StripInk expected)
    {
        Assert.True(engine.Strips.Items.TryGetValue(stripId, out StripItemRecord? record), $"{stripId} should still exist");
        Assert.Equal(expected, record.Ink);
    }

    private static void AssertSucceeded(ActionOutcome outcome) => Assert.True(outcome.Result.Success, outcome.Result.Message);

    /// <summary>
    /// Every strip kind takes pen ink: a printed strip, a half strip, a blank, each separator style and a handwritten
    /// separator. The first stroke on a strip with none becomes its ink, and the strip is marked changed so the host
    /// pushes it.
    /// </summary>
    [Fact]
    public void Ink_FirstStroke_LandsOnEveryStripKind()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        AssertSucceeded(Issue(engine, host, "", @"HSC OAK/Ground 1/1 a\b"));
        AssertSucceeded(Issue(engine, host, "", "BLANK OAK/Ground 1/1"));
        AssertSucceeded(Issue(engine, host, "", "SEP W OAK/Ground 1/1/1 White"));
        AssertSucceeded(Issue(engine, host, "", "SEP R OAK/Ground 1/1/1 Red"));
        AssertSucceeded(Issue(engine, host, "", "SEP G OAK/Ground 1/1/1 Green"));
        AssertSucceeded(Issue(engine, host, "", "SEP H OAK/Ground 1/1/1 Hand"));
        engine.Strips.Changes.Drain();

        List<StripItemRecord> items = [.. engine.Strips.Items.Values.OrderBy(i => i.Id, StringComparer.Ordinal)];
        Assert.Equal(
            [
                StripItemType.DepartureStrip,
                StripItemType.HandwrittenSeparator,
                StripItemType.WhiteSeparator,
                StripItemType.RedSeparator,
                StripItemType.GreenSeparator,
                StripItemType.HalfStripLeft,
                StripItemType.BlankStrip,
            ],
            items.Select(i => (StripItemType)i.Type).Distinct().Order()
        );
        foreach (StripItemRecord item in items)
        {
            Assert.Null(item.Ink);
            CommandResult result = AppendInk(engine, item.Id, OneStroke());

            Assert.True(result.Success, result.Message);
            AssertInked(engine, item.Id, OneStroke());
        }

        Assert.Equal(items.Select(i => i.Id), engine.Strips.Changes.Drain().ChangedItemIds);
    }

    [Fact]
    public void Ink_AppendKeepsTheEarlierStrokesAndTheTypedBoxes()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        AssertSucceeded(Issue(engine, host, Callsign, "AN 3 RV"));
        string[] boxes = engine.Strips.Items[stripId].FieldValues;

        Assert.True(AppendInk(engine, stripId, OneStroke(colour: 1)).Success);
        Assert.True(AppendInk(engine, stripId, OneStroke(points: 5, colour: 3)).Success);

        AssertInked(engine, stripId, new StripInk([InkStroke(colour: 1), InkStroke(points: 5, colour: 3)]));
        Assert.Equal(boxes, engine.Strips.Items[stripId].FieldValues);
    }

    [Fact]
    public void Ink_The64thStrokeIsAccepted_The65thRefused()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        for (int i = 0; i < StripInk.MaxStrokes; i++)
        {
            CommandResult accepted = AppendInk(engine, stripId, OneStroke(colour: i % 4));
            Assert.True(accepted.Success, $"stroke {i + 1}: {accepted.Message}");
        }

        engine.Strips.Changes.Drain();
        CommandResult refused = AppendInk(engine, stripId, OneStroke());

        Assert.False(refused.Success);
        Assert.Equal("Strip ink is full (64 strokes)", refused.Message);
        Assert.Equal(StripInk.MaxStrokes, engine.Strips.Items[stripId].Ink!.Strokes.Count);
        Assert.False(engine.Strips.Changes.HasAny);
    }

    [Fact]
    public void Ink_A512PointStrokeIsAccepted_513Refused()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        Assert.True(AppendInk(engine, stripId, OneStroke(points: StripInk.MaxPointsPerStroke)).Success);
        CommandResult refused = AppendInk(engine, stripId, OneStroke(points: StripInk.MaxPointsPerStroke + 1));

        Assert.False(refused.Success);
        Assert.Equal("Ink stroke too long (512 points max)", refused.Message);
        AssertInked(engine, stripId, OneStroke(points: StripInk.MaxPointsPerStroke));
    }

    [Fact]
    public void Ink_APayloadThatIsNotExactlyOneStroke_IsUnreadable()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        CommandResult two = AppendInk(engine, stripId, new StripInk([InkStroke(), InkStroke()]));
        CommandResult none = AppendInk(engine, stripId, new StripInk([]));
        CommandResult bytes = StripMutations.AppendInk(engine.Strips, stripId, [0xFF, 0xFF, 0xFF, 0xFF]);

        // A payload that decodes to one stroke with no points (raw 1, 1, 0, 10, 0), and a colour outside the palette.
        byte[] zeroPoints = StripInkCodec.Encode(new StripInk([new StripInkStroke(0, 10, false, [], [])]));
        CommandResult empty = StripMutations.AppendInk(engine.Strips, stripId, zeroPoints);
        CommandResult colour = AppendInk(engine, stripId, new StripInk([InkStroke(colour: 5)]));

        Assert.Equal((false, "Unreadable ink stroke"), (two.Success, two.Message));
        Assert.Equal((false, "Unreadable ink stroke"), (none.Success, none.Message));
        Assert.Equal((false, "Unreadable ink stroke"), (bytes.Success, bytes.Message));
        Assert.Equal((false, "Unreadable ink stroke"), (empty.Success, empty.Message));
        Assert.Equal((false, "Unreadable ink stroke"), (colour.Success, colour.Message));
        Assert.Null(engine.Strips.Items[stripId].Ink);
    }

    [Fact]
    public void Ink_OnAnUnknownStrip_IsRefused()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        CommandResult result = AppendInk(engine, "STRIP_NOPE", OneStroke());

        Assert.Equal((false, "No such strip"), (result.Success, result.Message));
    }

    /// <summary>
    /// A SCAN copy carries the original's ink (owner ruling); from then on the two are separate strips, so a stroke on
    /// one never appears on the other, and deleting the original leaves the copy's ink.
    /// </summary>
    [Fact]
    public void Ink_ScanCopyCarriesTheInk_AndThenTheTwoDiverge()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.Scenario!.StudentPosition = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string sourceId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.True(AppendInk(engine, sourceId, OneStroke(colour: 1)).Success);

        AssertSucceeded(Issue(engine, host, Callsign, "SCAN NCT/NCT"));
        string copyId = Assert.Single(engine.Strips.Items.Keys, id => !string.Equals(id, sourceId, StringComparison.Ordinal));
        AssertInked(engine, copyId, OneStroke(colour: 1));

        Assert.True(AppendInk(engine, copyId, OneStroke(colour: 2)).Success);
        Assert.True(AppendInk(engine, sourceId, OneStroke(colour: 3)).Success);

        AssertInked(engine, copyId, new StripInk([InkStroke(colour: 1), InkStroke(colour: 2)]));
        AssertInked(engine, sourceId, new StripInk([InkStroke(colour: 1), InkStroke(colour: 3)]));

        Assert.True(StripMutations.DeleteStrip(engine.Strips, sourceId));
        AssertInked(engine, copyId, new StripInk([InkStroke(colour: 1), InkStroke(colour: 2)]));
    }

    /// <summary>An amendment reprint is a new strip and starts clean; the inked strip already in the bay keeps its ink.</summary>
    [Fact]
    public void Ink_AmendmentReprintStartsClean_TheBayStripKeepsItsInk()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string bayStripId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.True(AppendInk(engine, bayStripId, OneStroke()).Success);

        AssertSucceeded(Issue(engine, host, Callsign, "FP B738/L 350 OAK LAX"));

        string reprinted = Assert.Single(engine.Strips.DeparturePrinterQueue);
        Assert.Null(engine.Strips.Items[reprinted].Ink);
        AssertInked(engine, bayStripId, OneStroke());
    }

    /// <summary>
    /// An amendment reprint clears the aircraft's outdated strip from the printer queue, and an inked one goes with its
    /// ink: the reprint that takes its place starts clean.
    /// </summary>
    [Fact]
    public void Ink_AnInkedPrinterQueueStrip_IsDroppedByAnAmendmentReprint()
    {
        if (Engine(DepartureAtOak, "OAK_GND", "GND") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string queuedId = Assert.Single(engine.Strips.DeparturePrinterQueue);
        Assert.True(AppendInk(engine, queuedId, OneStroke()).Success);
        string revisionBefore = engine.Strips.Items[queuedId].FieldValues[StripMutations.FieldIdxRevision];

        AssertSucceeded(Issue(engine, host, Callsign, "FP B738/L 350 OAK LAX"));

        string reprinted = Assert.Single(engine.Strips.DeparturePrinterQueue);
        StripItemRecord only = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal(reprinted, only.Id);
        Assert.Null(only.Ink);

        // The record was replaced by the amendment's reprint, not kept: it prints the amended revision.
        string revisionAfter = only.FieldValues[StripMutations.FieldIdxRevision];
        Assert.NotEqual(revisionBefore, revisionAfter);
        Assert.Equal(
            Departure(engine, Callsign).FlightPlan.RevisionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
            revisionAfter
        );
    }

    /// <summary>
    /// Deleting a strip closes the gap it leaves, and the strip that slides into its slot keeps its ink: the slot
    /// rewrite is a <c>with</c> on the record.
    /// </summary>
    [Fact]
    public void Ink_ANeighboursDelete_KeepsTheInkOfTheStripThatSlidesUp()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        string bayId = Bay("OAK_TWR", "Ground 1").Bay.Id;
        ActionOutcome first = Issue(engine, host, "", "BLANK OAK/Ground 1/1");
        ActionOutcome second = Issue(engine, host, "", "BLANK OAK/Ground 1/1");
        Assert.True(first.Result.Success, first.Result.Message);
        Assert.True(second.Result.Success, second.Result.Message);
        string firstId = first.ToRecord!.StripId!;
        string secondId = second.ToRecord!.StripId!;
        Assert.True(AppendInk(engine, secondId, OneStroke(colour: 2)).Success);
        int before = engine.Strips.Items[secondId].Index;

        Assert.True(Issue(engine, host, "", $"BLANKD {firstId}").Result.Success);

        Assert.Equal(before - 1, engine.Strips.Items[secondId].Index);
        AssertRowRecordsNameTheirSlots(engine, bayId, rack: 0);
        AssertInked(engine, secondId, OneStroke(colour: 2));
    }

    /// <summary>
    /// What rewrites a strip's record without replacing the strip keeps its ink: a move, an offset, an annotation box
    /// edit, an auto-sort, a half strip's slide and line edit, a separator's label edit.
    /// </summary>
    [Fact]
    public void Ink_SurvivesMoveOffsetAnnotateAutoSortSlideAndLabelEdits()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        AssertSucceeded(Issue(engine, host, "", @"HSC OAK/Ground 1/1 a\b"));
        string halfId = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("HSTRIP_", StringComparison.Ordinal)).Id;
        AssertSucceeded(Issue(engine, host, "", "SEP W OAK/Ground 1/1/1 Foo"));
        string sepId = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("SEP_", StringComparison.Ordinal)).Id;
        foreach (string id in new[] { stripId, halfId, sepId })
        {
            Assert.True(AppendInk(engine, id, OneStroke()).Success);
        }

        AssertSucceeded(Issue(engine, host, Callsign, "STRIP OAK/Local 1/1/1"));
        AssertSucceeded(Issue(engine, host, Callsign, "STRIPO"));
        AssertSucceeded(Issue(engine, host, Callsign, "AN 3 RV"));
        AssertSucceeded(Issue(engine, host, "", "RACKSORT OAK/Ground 1/1 ON"));
        AssertSucceeded(Issue(engine, host, "", $"HSS {halfId}"));
        AssertSucceeded(Issue(engine, host, "", $@"HSA {halfId} c\d"));
        AssertSucceeded(Issue(engine, host, "", $"SEPE {sepId} Bar"));

        Assert.Equal(Bay("OAK_TWR", "Local 1").Bay.Id, engine.Strips.Items[stripId].BayId);
        Assert.True(engine.Strips.Items[stripId].IsOffset);
        Assert.Equal(["Bar"], engine.Strips.Items[sepId].FieldValues);
        foreach (string id in new[] { stripId, halfId, sepId })
        {
            AssertInked(engine, id, OneStroke());
        }
    }

    /// <summary>A push to another facility's bay keeps the ink.</summary>
    [Fact]
    public void Ink_SurvivesAPushToAnotherFacility()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.Scenario!.StudentPosition = TrackOwner.CreateStars("OAK_TWR", "NCT", 3, "O");
        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.True(AppendInk(engine, stripId, OneStroke()).Success);

        AssertSucceeded(Issue(engine, host, Callsign, "STRIP NCT/NCT"));

        Assert.Equal("NCT", engine.Strips.Items[stripId].FacilityId);
        AssertInked(engine, stripId, OneStroke());
    }

    /// <summary>Deleting an inked strip drops the ink with it: a later stroke for the id finds no strip.</summary>
    [Fact]
    public void Ink_DeleteDropsIt()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.True(AppendInk(engine, stripId, OneStroke()).Success);

        AssertSucceeded(Issue(engine, host, Callsign, "STRIPD"));

        Assert.Empty(engine.Strips.Items);
        Assert.Equal("No such strip", AppendInk(engine, stripId, OneStroke()).Message);
    }

    private static RecordedStripInk InkRecord(SimulationEngine engine, string stripId, StripInk stroke) =>
        new(engine.Scenario!.ElapsedSeconds, stripId, StripInkCodec.Encode(stroke));

    /// <summary>
    /// A refused stroke is the live verdict and never reaches the tape: an unknown strip, an unreadable payload and a
    /// stroke past the cap all answer false through the router's derived path and leave no record. The unknown strip
    /// also pins that the record has its own case — one with none would answer success.
    /// </summary>
    [Fact]
    public void Ink_ARefusedStrokeIsNotRecorded()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        CommandResult unknown = engine.Actions.IssueDerived(InkRecord(engine, "STRIP_NOPE", OneStroke()));
        CommandResult unreadable = engine.Actions.IssueDerived(new RecordedStripInk(0, stripId, [0xFF, 0xFF, 0xFF, 0xFF]));
        CommandResult tooLong = engine.Actions.IssueDerived(InkRecord(engine, stripId, OneStroke(points: StripInk.MaxPointsPerStroke + 1)));

        Assert.Equal((false, "No such strip"), (unknown.Success, unknown.Message));
        Assert.Equal((false, "Unreadable ink stroke"), (unreadable.Success, unreadable.Message));
        Assert.Equal((false, "Ink stroke too long (512 points max)"), (tooLong.Success, tooLong.Message));
        Assert.Empty(engine.Scenario!.ActionLog.OfType<RecordedStripInk>());
        Assert.Null(engine.Strips.Items[stripId].Ink);
    }

    /// <summary>
    /// The tape holds each stroke as the client sent it, and the strip's ink is re-derived from it: a replay from t=0 and
    /// a snapshot restore followed by the tape's tail both reach the ink the live run drew.
    /// </summary>
    [Fact]
    public void Ink_ReplayFromStartAndSnapshotPlusTail_ReachTheLiveInk()
    {
        if (Engine(DepartureAtOak, "OAK_TWR", "TWR") is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.AfterAircraftSpawned(Departure(engine, Callsign));
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        var varying = new StripInk([new StripInkStroke(2, 12, true, [new StripInkPoint(100, 40), new StripInkPoint(90, 60)], [1, -3])]);

        Assert.True(engine.Actions.IssueDerived(InkRecord(engine, stripId, OneStroke(colour: 1)), host).Success);
        string snapshotJson = JsonSerializer.Serialize(engine.CaptureSnapshot());
        RecordedStripInk tail = InkRecord(engine, stripId, varying);
        Assert.True(engine.Actions.IssueDerived(tail, host).Success);

        var live = new StripInk([InkStroke(colour: 1), varying.Strokes[0]]);
        AssertInked(engine, stripId, live);
        Assert.Equal(2, engine.Scenario!.ActionLog.OfType<RecordedStripInk>().Count());

        var replayed = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replayed.Replay(Recording(engine, DepartureAtOak), engine.Scenario.ElapsedSeconds);
        AssertInked(replayed, stripId, live);

        SimulationEngine restored = Engine(DepartureAtOak, "OAK_TWR", "TWR")!;
        restored.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(snapshotJson)!);
        AssertInked(restored, stripId, OneStroke(colour: 1));
        Assert.True(restored.Actions.ApplyRecorded(tail, host).Success);
        AssertInked(restored, stripId, live);
    }

    private static void AssertRowRecordsNameTheirSlots(SimulationEngine engine, string bayId, int rack)
    {
        List<string> row = engine.Strips.Bays[bayId][rack.ToString(System.Globalization.CultureInfo.InvariantCulture)][0];
        for (int index = 0; index < row.Count; index++)
        {
            StripItemRecord record = engine.Strips.Items[row[index]];
            Assert.Equal((bayId, rack, index), (record.BayId, record.Rack, record.Index));
        }
    }
}
