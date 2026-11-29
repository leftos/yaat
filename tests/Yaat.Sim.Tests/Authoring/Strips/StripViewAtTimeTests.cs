using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The strip editor's view at a time: the owned steps at or before the time folded over where the strip starts, on the
/// real ZOA configuration's OAK bays. Box texts and the location come from the steps that fired; a step after STRIPD
/// changes nothing; each STRIPO toggles the offset; with no step the strip is where it spawned.
/// </summary>
public class StripViewAtTimeTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    private static StripBox Box(string canonical) => StripBox.FromCanonical(canonical) ?? throw new InvalidOperationException($"No box {canonical}.");

    [Fact]
    public void OwnedStepsAtOrBeforeTheTime_GiveTheBoxTextsAndTheLocation()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps =
        [
            new(StripStepKind.Annotate, 0, Box: Box("1"), Text: "RW30"),
            new(StripStepKind.Move, 60, FacilityId: "OAK", BayName: "LOCAL 1", Rack: 2, Slot: 1),
            new(StripStepKind.Annotate, 90, Box: Box("8a"), Text: "H?"),
            new(StripStepKind.Annotate, 120, Box: Box("1"), Text: "28R"),
        ];

        StripView early = StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 59);
        StripView later = StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 90);

        Assert.Equal(StripViewLocation.Bay, early.Location);
        Assert.Equal("In OAK / Ground 1, rack 1", early.Description);
        Assert.Equal("RW30", early.BoxText(Box("1")));
        Assert.Equal("", early.BoxText(Box("8a")));
        Assert.Equal(StripViewLocation.Bay, later.Location);
        Assert.Equal("In OAK / Local 1, rack 2, slot 1", later.Description);
        Assert.Equal("RW30", later.BoxText(Box("1")));
        Assert.Equal("H\u2713", later.BoxText(Box("8a")));
        Assert.Equal("28R", StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 120).BoxText(Box("1")));
    }

    [Fact]
    public void AStepAfterStripD_ChangesNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps =
        [
            new(StripStepKind.Delete, 30),
            new(StripStepKind.Annotate, 40, Box: Box("2"), Text: "X"),
            new(StripStepKind.Move, 50, FacilityId: "OAK", BayName: "LOCAL 1", Rack: 1),
        ];

        StripView view = StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 60);

        Assert.Equal(StripViewLocation.Deleted, view.Location);
        Assert.Equal("Strip deleted", view.Description);
        Assert.Equal("", view.BoxText(Box("2")));
    }

    [Fact]
    public void EachOffset_TogglesTheOffset()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep[] steps = [new(StripStepKind.Offset, 10), new(StripStepKind.Offset, 20)];

        Assert.False(StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 5).IsOffset);
        Assert.True(StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 15).IsOffset);
        Assert.False(StripViewAtTime.Fold(steps, [], new StripStart(GroundOne(), null), Inputs(), 25).IsOffset);
    }

    [Fact]
    public void NoSteps_IsWhereTheStripSpawned_AndABoxInThePrinterIsNotWritten()
    {
        var printer = new StripSpawnTarget(StripSpawnTargetKind.DeparturePrinter, FacilityId: "OAK");

        StripView empty = StripViewAtTime.Fold([], [], new StripStart(printer, null), Inputs(), 0);
        StripView annotated = StripViewAtTime.Fold(
            [new(StripStepKind.Annotate, 0, Box: Box("1"), Text: "X")],
            [],
            new StripStart(printer, null),
            Inputs(),
            0
        );

        Assert.Equal(StripViewLocation.Printer, empty.Location);
        Assert.Equal("In the departure printer", empty.Description);
        Assert.False(empty.IsOffset);
        Assert.Equal("", annotated.BoxText(Box("1")));
        Assert.Equal("No strip", StripViewAtTime.Fold([], [], new StripStart(StripSpawnTarget.None, null), Inputs(), 0).Description);
    }

    [Fact]
    public void AMoveToAnUnknownBay_LeavesTheStripWhereItWas()
    {
        if (_zoa is null)
        {
            return;
        }

        StripView view = StripViewAtTime.Fold(
            [new(StripStepKind.Move, 10, FacilityId: "OAK", BayName: "NOSUCH", Rack: 1)],
            [],
            new StripStart(GroundOne(), null),
            Inputs(),
            20
        );

        Assert.Equal("In OAK / Ground 1, rack 1", view.Description);
    }

    [Fact]
    public void AMoveToARackAboveTheBaysCount_LeavesTheStripWhereItWas()
    {
        if (_zoa is null)
        {
            return;
        }

        int racks = Zoa().GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Local 1").Bay.NumberOfRacks;

        StripView view = StripViewAtTime.Fold(
            [new(StripStepKind.Move, 10, FacilityId: "OAK", BayName: "Local 1", Rack: racks + 1)],
            [],
            new StripStart(GroundOne(), null),
            Inputs(),
            20
        );

        Assert.Equal("In OAK / Ground 1, rack 1", view.Description);
    }

    [Fact]
    public void WaitingForTheTakeoffRoll_NoStepApplies()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay ground = Zoa().GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Ground 1");
        var roll = new StripSpawnTarget(StripSpawnTargetKind.TakeoffRollBay, ground, 0, "OAK");
        StripStep[] steps =
        [
            new(StripStepKind.Annotate, 0, Box: Box("1"), Text: "X"),
            new(StripStepKind.Move, 0, FacilityId: "OAK", BayName: "Local 1", Rack: 1),
            new(StripStepKind.Offset, 0),
        ];

        StripView view = StripViewAtTime.Fold(steps, [], new StripStart(roll, null), Inputs(), 10);

        Assert.Equal(StripViewLocation.Pending, view.Location);
        Assert.Equal("Not printed yet: it appears in the Ground 1 bay at the takeoff roll", view.Description);
        Assert.Equal("", view.BoxText(Box("1")));
        Assert.False(view.IsOffset);
    }

    [Fact]
    public void InTheArrivalPrinter_AMoveFilesItIntoTheBay()
    {
        if (_zoa is null)
        {
            return;
        }

        var printer = new StripSpawnTarget(StripSpawnTargetKind.ArrivalPrinter, FacilityId: "OAK");
        StripStep[] steps = [new(StripStepKind.Move, 30, FacilityId: "OAK", BayName: "Local 1", Rack: 2)];

        Assert.Equal("In the arrival printer", StripViewAtTime.Fold(steps, [], new StripStart(printer, null), Inputs(), 10).Description);
        Assert.Equal("In OAK / Local 1, rack 2", StripViewAtTime.Fold(steps, [], new StripStart(printer, null), Inputs(), 30).Description);
    }

    [Fact]
    public void SameTimeSteps_ApplyInPresetOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStep a = new(StripStepKind.Annotate, 10, Box: Box("1"), Text: "A");
        StripStep b = new(StripStepKind.Annotate, 10, Box: Box("1"), Text: "B");

        // Steps not yet written (no preset index) at one second apply in the given order, as Write writes them, so the
        // later step applies last.
        Assert.Equal("B", StripViewAtTime.Fold([a, b], [], new StripStart(GroundOne(), null), Inputs(), 10).BoxText(Box("1")));
        Assert.Equal("A", StripViewAtTime.Fold([b, a], [], new StripStart(GroundOne(), null), Inputs(), 10).BoxText(Box("1")));
    }

    [Fact]
    public void AnOffsetOrAnAnnotationInThePrinter_IsNotApplied()
    {
        var printer = new StripSpawnTarget(StripSpawnTargetKind.DeparturePrinter, FacilityId: "OAK");
        StripStep[] steps = [new(StripStepKind.Offset, 0), new(StripStepKind.Annotate, 0, Box: Box("8b"), Text: "X")];

        StripView view = StripViewAtTime.Fold(steps, [], new StripStart(printer, null), Inputs(), 0);

        Assert.False(view.IsOffset);
        Assert.Equal("", view.BoxText(Box("8b")));
    }

    // The two judges of a move agree: every move StripChecks refuses leaves the folded strip where it was, and every move
    // it accepts moves it.
    [Fact]
    public void StripChecksAndTheFold_JudgeTheSameMovesAlike()
    {
        if (_zoa is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        Scenario scenario = ScenarioDocument.Read(OnGroundAtOak()).Scenario;
        scenario.StudentPositionId = "01GEAMB98RKCPP9HCNPW5AVDA5";
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        StripStep[] written =
        [
            new(StripStepKind.Move, 10, FacilityId: "OAK", BayName: "NOSUCH", Rack: 1),
            new(StripStepKind.Move, 20, FacilityId: "OAK", BayName: "Local 1", Rack: 9),
            new(StripStepKind.Move, 30, FacilityId: "OAK", BayName: "Local 1", Rack: 2),
        ];
        int next = 0;
        aircraft.PresetCommands = StripPresets.Write(aircraft, "OAK", written, () => $"preset-{next++}");
        var inputs = StripCheckInputs.From(scenario, _zoa);
        IReadOnlyList<StripStep> owned = StripPresets.Read(aircraft, "OAK").Owned;
        StripSpawnTarget spawn = StripSpawnDefault.Resolve(inputs, aircraft, StripSpawnPlacement.Get(scenario, aircraft.Id));
        IReadOnlyList<ScenarioEditIssue> issues = StripChecks.Check(scenario, aircraft, inputs);

        bool[] refused = [.. owned.Select(s => issues.Any(i => (i.PresetId == s.PresetId) && (i.Severity == ScenarioEditIssueSeverity.Error)))];
        bool[] moved =
        [
            .. owned.Select(s =>
                StripViewAtTime.Fold(owned, [], new StripStart(spawn, null), inputs, s.TimeOffsetSeconds).Description
                != StripViewAtTime.Fold(owned, [], new StripStart(spawn, null), inputs, s.TimeOffsetSeconds - 1).Description
            ),
        ];

        Assert.Equal([true, true, false], refused);
        Assert.Equal(refused.Select(r => !r), moved);
    }

    [Fact]
    public void ExternalMove_AppliesAtItsDerivedTime_NotBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 30 STRIP OAK/Local 1/2", 10));

        // WAIT 30 at offset 10 fires in second 39, the wait's last counted second (SimulationEngine.WaitPayloadFiringSecond).
        Assert.Equal("In OAK / Ground 1, rack 1", StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 38).Description);
        Assert.Equal("In OAK / Local 1, rack 2", StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 39).Description);
    }

    [Fact]
    public void ExternalAnnotate_AppliesAtItsDerivedTime_NotBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 20 AN 1 RW30", 0));

        Assert.Equal("", StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 19).BoxText(Box("1")));
        Assert.Equal("RW30", StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 20).BoxText(Box("1")));
    }

    [Fact]
    public void ExternalOffset_AppliesAtItsDerivedTime_NotBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 20 STRIPO", 0));

        Assert.False(StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 19).IsOffset);
        Assert.True(StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 20).IsOffset);
    }

    [Fact]
    public void ExternalDelete_AppliesAtItsDerivedTime_NotBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 20 STRIPD", 0));

        Assert.Equal(StripViewLocation.Bay, StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 19).Location);
        Assert.Equal(StripViewLocation.Deleted, StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 20).Location);
    }

    [Fact]
    public void AtOrAfterAndForeignExternalSteps_ChangeNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(
            ("AT SUNOL AN 1 X", 0),
            ("FH 270; STRIPD", 0),
            ("AN STRIP_OTHER1 1 X", 0),
            ("SCAN NCT/NCT/1", 0)
        );
        StripView view = StripViewAtTime.Fold([], external, new StripStart(GroundOne(), null), Inputs(), 1000);

        Assert.Equal(4, external.Count);
        Assert.Equal(("In OAK / Ground 1, rack 1", false), (view.Description, view.IsOffset));
        Assert.Empty(view.Boxes);
    }

    [Fact]
    public void OwnedAndExternalSteps_MergeByTime_TiesInTheEnginesFiringOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<StripStep> external = External(("WAIT 20 AN 1 EXT", 0));
        StripStep[] tie = [new(StripStepKind.Annotate, 20, Box: Box("1"), Text: "OWN")];
        StripStep[] later = [new(StripStepKind.Annotate, 30, Box: Box("1"), Text: "OWN")];

        Assert.Equal("EXT", StripViewAtTime.Fold(tie, external, new StripStart(GroundOne(), null), Inputs(), 20).BoxText(Box("1")));
        Assert.Equal("OWN", StripViewAtTime.Fold(later, external, new StripStart(GroundOne(), null), Inputs(), 30).BoxText(Box("1")));
    }

    [Fact]
    public void DaPreset_PrintsAPlanlessAircraftsStrip_InTheDeparturePrinterAtItsTime()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStart start = PlanlessWithDa(30);

        StripView before = StripViewAtTime.Fold([], [], start, Inputs(), 29);
        StripView at = StripViewAtTime.Fold([], [], start, Inputs(), 30);

        Assert.Equal((StripViewLocation.None, "No strip"), (before.Location, before.Description));
        Assert.Equal((StripViewLocation.Printer, "In the departure printer"), (at.Location, at.Description));
    }

    [Fact]
    public void DaPreset_AMoveBeforeTheDaChangesNothing_AMoveFromItLands()
    {
        if (_zoa is null)
        {
            return;
        }

        StripStart start = PlanlessWithDa(30);
        StripStep[] early = [new(StripStepKind.Move, 10, FacilityId: "OAK", BayName: "Local 1", Rack: 2)];
        StripStep[] onTime = [new(StripStepKind.Move, 30, FacilityId: "OAK", BayName: "Local 1", Rack: 2)];

        Assert.Equal("In the departure printer", StripViewAtTime.Fold(early, [], start, Inputs(), 40).Description);
        Assert.Equal("In OAK / Local 1, rack 2", StripViewAtTime.Fold(onTime, [], start, Inputs(), 30).Description);
    }

    // The parked Oakland aircraft with its flight plan taken out and one DA preset at the given offset, started as the
    // editor starts it.
    private StripStart PlanlessWithDa(int offset)
    {
        TestVnasData.EnsureInitialized();
        string json = StripTestJson.WithoutFlightPlan(OnGroundAtOak());
        ScenarioAircraft aircraft = ScenarioDocument.Read(json).Scenario.Aircraft[0];
        Assert.Null(aircraft.FlightPlan);
        aircraft.PresetCommands =
        [
            new PresetCommand
            {
                Id = "DA1",
                Command = "DA C172 045",
                TimeOffset = offset,
            },
        ];
        StripSpawnTarget spawn = StripSpawnDefault.Resolve(Inputs(), aircraft, null);
        Assert.Equal(StripSpawnTarget.None, spawn);
        return new StripStart(spawn, StripPrintSource.FindDaPreset(aircraft)?.FiringTimeSeconds);
    }

    // The external steps of the parked Oakland departure carrying the given presets.
    private static IReadOnlyList<StripStep> External(params (string Command, int Time)[] presets)
    {
        TestVnasData.EnsureInitialized();
        ScenarioAircraft aircraft = ScenarioDocument.Read(OnGroundAtOak()).Scenario.Aircraft[0];
        aircraft.PresetCommands =
        [
            .. presets.Select(
                (p, i) =>
                    new PresetCommand
                    {
                        Id = $"E{i}",
                        Command = p.Command,
                        TimeOffset = p.Time,
                    }
            ),
        ];
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(aircraft, "OAK");
        Assert.Empty(owned);
        return external;
    }

    private StripCheckInputs Inputs() => new(_zoa, "OAK_TWR", "TWR", "OAK");

    private ArtccConfigRoot Zoa() => _zoa ?? throw new InvalidOperationException("No ZOA configuration.");

    // A departure parked at Oakland, filed to San Francisco.
    private static string OnGroundAtOak() =>
        """
            {
              "id": "strip-view",
              "name": "Strip view",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "01KSTRIPVIEW00000000000001",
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
                    "cruiseAltitude": 24000,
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

    // The OAK tower student's first Ground bay, rack 1: where the default tower placement puts a departure.
    private StripSpawnTarget GroundOne()
    {
        AccessibleBay ground = Zoa().GetAllAccessibleStripBays("OAK_TWR").First(b => b.Bay.Name == "Ground 1");
        return new StripSpawnTarget(StripSpawnTargetKind.Bay, ground, 0, "OAK", ShowDestination: true);
    }

    [Fact]
    public void Fix_ExternalMoveWithNoRack_LandsInRackOne_AndTheOwnedAnnotateAfterItShows()
    {
        if (_zoa is null)
        {
            return;
        }

        var printer = new StripSpawnTarget(StripSpawnTargetKind.DeparturePrinter, FacilityId: "OAK");
        IReadOnlyList<StripStep> external = External(("WAIT 10 STRIP OAK/Ground 1", 0));
        StripStep[] owned = [new(StripStepKind.Annotate, 20, Box: Box("1"), Text: "X")];

        Assert.Equal("In the departure printer", StripViewAtTime.Fold(owned, external, new StripStart(printer, null), Inputs(), 9).Description);
        Assert.Equal("In OAK / Ground 1, rack 1", StripViewAtTime.Fold(owned, external, new StripStart(printer, null), Inputs(), 10).Description);
        Assert.Equal("X", StripViewAtTime.Fold(owned, external, new StripStart(printer, null), Inputs(), 20).BoxText(Box("1")));
    }

    [Fact]
    public void ExternalStepsReachingTheSameTime_ApplyInTheEnginesOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        // A WAIT's payload fires in the second's physics, after every preset of that second, in either list order.
        (string, int)[] ab = [("WAIT 10 AN 1 A", 0), ("AN 1 B; FH 270", 10)];
        (string, int)[] ba = [("AN 1 B; FH 270", 10), ("WAIT 10 AN 1 A", 0)];

        Assert.Equal("A", StripViewAtTime.Fold([], External(ab), new StripStart(GroundOne(), null), Inputs(), 10).BoxText(Box("1")));
        Assert.Equal("A", StripViewAtTime.Fold([], External(ba), new StripStart(GroundOne(), null), Inputs(), 10).BoxText(Box("1")));
        Assert.Equal(("A", "A"), (EngineBox1(WithPresets(ab), 10), EngineBox1(WithPresets(ba), 10)));
    }

    // An owned and an external step at one timed second fire in the engine's preset order: later-listed first.
    [Fact]
    public void OwnedAndExternalSteps_AtOneTimedSecond_ApplyInTheEnginesOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        (string, int)[] ownedFirst = [("AN 1 OWN", 20), ("AN 1 EXT, AN 2 Y", 20)];
        (string, int)[] externalFirst = [("AN 1 EXT, AN 2 Y", 20), ("AN 1 OWN", 20)];

        Assert.Equal(("OWN", "OWN"), (FoldBox1(ownedFirst, 20), EngineBox1(WithPresets(ownedFirst), 20)));
        Assert.Equal(("EXT", "EXT"), (FoldBox1(externalFirst, 20), EngineBox1(WithPresets(externalFirst), 20)));
    }

    // The engine moves the strip for "WAIT 5 STRIP ..." at offset 10 in the second the step's derived time says.
    [Fact]
    public void ExternalWaitMove_TheEngineMovesTheStripInItsDerivedSecond()
    {
        if (_zoa is null)
        {
            return;
        }

        (string, int)[] presets = [("WAIT 5 STRIP OAK/Ground 1/1", 10)];
        SimulationEngine engine = SpawnedEngine(WithPresets(presets), "OAK_GND", "GND");
        string id = EngineStrip(engine).Id;
        Assert.Contains(id, engine.Strips.DeparturePrinterQueue);
        int moved = 0;
        for (int second = 1; (second <= 20) && (moved == 0); second++)
        {
            Tick(engine, 1);
            moved = engine.Strips.DeparturePrinterQueue.Contains(id) ? 0 : second;
        }

        Assert.Equal((14, 14), (External(presets)[0].DerivedTimeSeconds, moved));
        Assert.NotEqual("", EngineStrip(engine).BayId);
    }

    // An aircraft with a spawn delay runs its offset-0 presets at its spawn, before that second's physics counts the wait
    // down, so "WAIT 5 STRIP ..." moves the strip in the second the step's derived time says, counted from the spawn.
    [Fact]
    public void ExternalWaitMove_OnADelayedAircraft_TheEngineMovesTheStripInItsDerivedSecond()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = WithPresets(("WAIT 5 STRIP OAK/Ground 1/1", 0)).Replace("\"spawnDelay\": 0", "\"spawnDelay\": 10", StringComparison.Ordinal);
        int? derived = StripPresets.Read(ScenarioDocument.Read(json).Scenario.Aircraft[0], "OAK").External[0].DerivedTimeSeconds;
        SimulationEngine engine = LoadedEngine(json, "OAK_GND", "GND");
        int spawned = -1;
        int moved = -1;
        string? id = null;
        for (int second = 1; (second <= 30) && (moved < 0); second++)
        {
            Tick(engine, 1);
            if ((id is null) && (engine.FindAircraft("SWA1234") is not null))
            {
                spawned = second;
                id = EngineStrip(engine).Id;
                Assert.Contains(id, engine.Strips.DeparturePrinterQueue);
            }

            moved = ((id is not null) && (!engine.Strips.DeparturePrinterQueue.Contains(id))) ? second - spawned : -1;
        }

        Assert.Equal((4, 4), (derived, moved));
        Assert.NotEqual("", EngineStrip(engine).BayId);
    }

    // Two WAITs: the engine annotates box 1 in the second the external step's derived time says.
    [Fact]
    public void ExternalTwoWaitsAnnotate_TheEngineAnnotatesInItsDerivedSecond() => AssertAnnotatesInItsDerivedSecond("WAIT 5 WAIT 10 AN 1 X");

    // A WAIT block: the engine annotates box 1 in the second the external step's derived time says.
    [Fact]
    public void ExternalWaitBlockAnnotate_TheEngineAnnotatesInItsDerivedSecond() => AssertAnnotatesInItsDerivedSecond("WAIT 5; AN 1 X");

    // A step not yet written (no preset index) at a read step's second folds after it, in its given order; for two
    // annotations Write writes them in that order too, so the fold's order is the order the written presets fire in.
    [Fact]
    public void FiringOrder_NewStepBesideAReadStep_SameSecond_FoldsAfterTheReadStep()
    {
        TestVnasData.EnsureInitialized();
        ScenarioAircraft aircraft = ScenarioDocument.Read(WithPresets(("AN 1 READ", 20))).Scenario.Aircraft[0];
        StripStep read = Assert.Single(StripPresets.Read(aircraft, "OAK").Owned);
        StripStep[] steps = [new(StripStepKind.Annotate, 20, Box: Box("1"), Text: "NEW"), read];
        string[] previewed = [.. StripViewAtTime.FiringOrder(steps).Select(s => $"{s.Kind} {s.Text}")];
        int next = 0;
        aircraft.PresetCommands = StripPresets.Write(aircraft, "OAK", steps, () => $"W{next++}");
        string[] written = [.. StripViewAtTime.FiringOrder(StripPresets.Read(aircraft, "OAK").Owned).Select(s => $"{s.Kind} {s.Text}")];

        Assert.Equal(["Annotate READ", "Annotate NEW"], previewed);
        Assert.Equal(previewed, written);
    }

    // The engine run of the parked departure carrying the preset at offset 42: box 1 reads X first in the second the
    // external step's derived time says.
    private void AssertAnnotatesInItsDerivedSecond(string command)
    {
        if (_zoa is null)
        {
            return;
        }

        (string, int)[] presets = [(command, 42)];
        SimulationEngine engine = SpawnedEngine(WithPresets(presets), "OAK_TWR", "TWR");
        int annotated = -1;
        for (int second = 1; (second <= 80) && (annotated < 0); second++)
        {
            Tick(engine, 1);
            annotated = (EngineBox1(engine) == "X") ? second : -1;
        }

        Assert.Equal(External(presets)[0].DerivedTimeSeconds, annotated);
    }

    // The editor writes a move and an annotation at one timed second so the engine fires the move first: no refusal, and
    // the annotation lands.
    [Fact]
    public void WrittenMoveAndAnnotate_AtOneTimedSecond_FireWithoutARefusal()
    {
        if (_zoa is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        ScenarioAircraft aircraft = ScenarioDocument.Read(OnGroundAtOak()).Scenario.Aircraft[0];
        StripStep[] steps =
        [
            new(StripStepKind.Move, 20, FacilityId: "OAK", BayName: "Ground 1", Rack: 1),
            new(StripStepKind.Annotate, 20, Box: Box("1"), Text: "X"),
        ];
        int next = 0;
        List<PresetCommand> written = StripPresets.Write(aircraft, "OAK", steps, () => $"W{next++}");
        SimulationEngine engine = SpawnedEngine(WithPresets([.. written.Select(p => (p.Command, p.TimeOffset))]), "OAK_GND", "GND");
        var warnings = new List<string>();
        engine.TerminalEntryEmitted += e =>
        {
            if (e.Kind == "Warning")
            {
                warnings.Add(e.Message);
            }
        };

        Tick(engine, 20);

        Assert.Empty(warnings);
        Assert.Equal("X", EngineBox1(engine));
        Assert.NotEqual("", EngineStrip(engine).BayId);
    }

    // The parked Oakland departure carrying the given presets, as scenario JSON.
    private static string WithPresets(params (string Command, int Time)[] presets) =>
        OnGroundAtOak()
            .Replace(
                "\"presetCommands\": []",
                "\"presetCommands\": ["
                    + string.Join(", ", presets.Select((p, i) => $"{{ \"id\": \"E{i}\", \"command\": \"{p.Command}\", \"timeOffset\": {p.Time} }}"))
                    + "]",
                StringComparison.Ordinal
            );

    // Box 1 of the folded strip of the parked departure carrying the presets, at the OAK tower's Ground 1 spawn.
    private string FoldBox1((string Command, int Time)[] presets, int time)
    {
        TestVnasData.EnsureInitialized();
        ScenarioAircraft aircraft = ScenarioDocument.Read(WithPresets(presets)).Scenario.Aircraft[0];
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(aircraft, "OAK");
        return StripViewAtTime.Fold(owned, external, new StripStart(GroundOne(), null), Inputs(), time).BoxText(Box("1"));
    }

    // Box 1 of the engine's strip for the scenario after the given seconds, the student at OAK_TWR.
    private string EngineBox1(string json, int seconds)
    {
        SimulationEngine engine = SpawnedEngine(json, "OAK_TWR", "TWR");
        Tick(engine, seconds);
        return EngineBox1(engine);
    }

    private static string EngineBox1(SimulationEngine engine)
    {
        Assert.True(StripMutations.TryResolveAnnotationFieldIndex("1", out int index));
        return EngineStrip(engine).FieldValues.ElementAtOrDefault(index) ?? "";
    }

    private static StripItemRecord EngineStrip(SimulationEngine engine) => Assert.Single(engine.Strips.Items.Values, s => s.AircraftId == "SWA1234");

    // A bare engine over the scenario with the student at the given position, its spawn strip printed.
    private SimulationEngine SpawnedEngine(string json, string position, string type)
    {
        SimulationEngine engine = LoadedEngine(json, position, type);
        engine.AfterAircraftSpawned(engine.FindAircraft("SWA1234")!);
        return engine;
    }

    // A bare engine over the scenario with the student at the given position; an aircraft with a spawn delay spawns, and
    // prints its strip, when the engine's ticks reach it.
    private SimulationEngine LoadedEngine(string json, string position, string type)
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = AiTestFixture.Load(json, Zoa(), 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars(position, position[..3], 3, "O");
        scenario.StudentPositionType = type;
        engine.InitializeFromArtcc();
        return engine;
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }
}
