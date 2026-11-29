using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Flight Strip Editor's view model over the committed Oakland scenario (student OAK_TWR, every departure placed in
/// Ground 1 rack 1) with the committed ZOA configuration: it opens on the selected aircraft and follows the selection, a
/// box commit adds or updates the step at the view time, Add move writes a STRIP, an unchanged commit writes nothing,
/// undo reverts one commit and the editor redraws, the spawn bay is set and cleared and an arrival's is refused, Remove
/// aircraft prunes its placement in one undo step, and a window edit reloads the General tab's placement rows.
/// </summary>
public sealed class FlightStripEditorViewModelTests : IDisposable
{
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";
    private const string Target = "SWA1822";
    private const string Arrival = "ASA451";
    private const string OakGroundId = "01GEAMCGAZ418Q26GEPYNXWZ4A";

    private readonly ScenarioEditorFixture _fx = new();
    private readonly List<IDisposable> _owned = [];

    public FlightStripEditorViewModelTests()
    {
        TestVnasData.EnsureInitialized();
        TestVnasData.EnsureAircraftDataInitialized();
        _fx.ConfigBody = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
    }

    public void Dispose()
    {
        foreach (IDisposable owned in _owned)
        {
            owned.Dispose();
        }

        _fx.Dispose();
    }

    [Fact]
    public async Task Opens_OnTheSelectedAircraft_AndFollowsTheSelection()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.Equal($"Flight Strip Editor: {Target}", strips.Title);
        Assert.Equal(Target, strips.Strip.AircraftIdField);
        Assert.Equal("In OAK / Ground 1, rack 1", strips.LocationText);
        Assert.Equal("Ground 1", strips.SelectedSpawn?.BayName);

        string other = editor.Aircraft!.Rows.First(r => r.Callsign != Target).Callsign;
        Select(editor, other);

        Assert.Equal($"Flight Strip Editor: {other}", strips.Title);
        Assert.Equal(other, strips.Strip.AircraftIdField);
    }

    [Fact]
    public async Task ABoxCommit_AddsTheStepAtTheViewTime_AndASecondUpdatesIt()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("1:00"));

        strips.CommitBox("1", "RW30");

        PresetCommand added = Assert.Single(Presets(editor), p => p.Command.StartsWith("AN ", StringComparison.Ordinal));
        Assert.Equal("AN 10 RW30", added.Command);
        Assert.Equal(60, added.TimeOffset);
        Assert.Equal("RW30", strips.Strip.Annotation10);
        Assert.Equal("Annotate", Assert.Single(strips.Steps).KindText);

        strips.CommitBox("1", "28R");

        PresetCommand updated = Assert.Single(Presets(editor), p => p.Command.StartsWith("AN ", StringComparison.Ordinal));
        Assert.Equal("AN 10 28R", updated.Command);
        Assert.Equal(added.Id, updated.Id);
        Assert.Equal("28R", strips.Strip.Annotation10);
    }

    [Fact]
    public async Task AddMove_WritesAStripMoveAtTheViewTime()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("30"));
        strips.SelectedMoveBay = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        strips.MoveRack = 2;
        strips.MoveSlotText = "";

        strips.AddMoveCommand.Execute(null);

        PresetCommand move = Assert.Single(Presets(editor), p => p.Command.StartsWith("STRIP ", StringComparison.Ordinal));
        Assert.Equal("STRIP OAK/Local 1/2", move.Command);
        Assert.Equal(30, move.TimeOffset);
        Assert.Equal("In OAK / Local 1, rack 2", strips.LocationText);
        Assert.Equal("Move", Assert.Single(strips.Steps).KindText);
    }

    [Fact]
    public async Task AnUnchangedCommit_WritesNothing_AndLeavesTheDocumentClean()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        strips.CommitBox("1", "");
        strips.CommitViewTime("0:15");
        strips.Refresh();

        Assert.False(editor.Session!.IsDirty);
        Assert.False(editor.Session!.CanUndo);
    }

    [Fact]
    public async Task Undo_RevertsOneCommit_AndTheEditorRedraws()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        strips.CommitBox("1", "RW30");
        strips.CommitBox("2", "H");

        editor.UndoCommand.Execute(null);

        Assert.Equal("RW30", strips.Strip.Annotation10);
        Assert.Equal("", strips.Strip.Annotation11);
        Assert.Equal("Box 10: RW30", Assert.Single(strips.Steps).ArgumentsText);
    }

    [Fact]
    public async Task SpawnBay_SetAndClear_AndAnArrivalIsRefused()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        string id = editor.Aircraft!.Selected!.Id;
        FlightStripBayOption local = strips.SpawnOptions.Single(o => o.BayName == "Local 1");

        strips.SetSpawnBay(local, 2);

        ScenarioStripBayAssignment placed = Assert.IsType<ScenarioStripBayAssignment>(StripSpawnPlacement.Get(Scenario(editor), id));
        Assert.Equal(local.BayId, placed.BayId);
        Assert.Equal(1, placed.Rack);
        Assert.Equal("In OAK / Local 1, rack 2", strips.LocationText);

        strips.SetSpawnBay(strips.SpawnOptions[0], 1);

        Assert.Null(StripSpawnPlacement.Get(Scenario(editor), id));
        Assert.True(strips.SelectedSpawn!.IsDefault);
        Assert.Equal("YAAT default: OAK Ground 1, rack 1. Set a spawn bay to override.", strips.SpawnNote);

        Assert.True(editor.Session!.Edit("Add an arrival", s => s.Aircraft.Add(ScenarioDocument.Read(InboundToOak()).Scenario.Aircraft[0])));
        editor.Aircraft!.Reload();
        Select(editor, Arrival);

        Assert.False(strips.CanPickSpawn);
        Assert.Equal(FlightStripEditorViewModel.ArrivalSpawnText, strips.SpawnNote);
        strips.SetSpawnBay(local, 1);
        Assert.Equal("ASA451 is an arrival: its strip never prints into a bay at spawn", strips.SpawnRefusal);
        Assert.Null(StripSpawnPlacement.Get(Scenario(editor), editor.Aircraft!.Selected!.Id));
    }

    [Fact]
    public async Task RemoveAircraft_PrunesItsPlacement_InOneUndoStep()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        string id = editor.Aircraft!.Selected!.Id;
        Assert.NotNull(StripSpawnPlacement.Get(Scenario(editor), id));

        await editor.Aircraft!.RemoveAircraftCommand.ExecuteAsync(null);

        Assert.DoesNotContain(Scenario(editor).FlightStripConfigurations, c => c.AircraftIds.Contains(id));
        Assert.True(editor.Session!.Undo());
        Assert.Contains(Scenario(editor).Aircraft, a => a.Id == id);
        Assert.Contains(Scenario(editor).FlightStripConfigurations, c => c.AircraftIds.Contains(id));
        Assert.False(editor.Session!.CanUndo);
    }

    [Fact]
    public async Task AnEditorEdit_ReloadsTheGeneralTabsPlacementRows()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        int before = editor.General!.StripPlacements.Count;
        FlightStripBayOption local = strips.SpawnOptions.Single(o => o.BayName == "Local 1");

        strips.SetSpawnBay(local, 1);

        Assert.Equal(before + 1, editor.General!.StripPlacements.Count);
        StripPlacementRowViewModel added = editor.General!.StripPlacements[^1];
        Assert.Equal(StripPlacementRowViewModel.BayValueOf("OAK", local.BayId), added.BayValue);
        Assert.Equal("0", added.RackText);
    }

    [Fact]
    public async Task ARowTimeCommittedUnchanged_KeepsTheHandSpelledPreset_AndWritesNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("hand-an", "AN 8B x", 0), ("hand-move", "STRIP OAK/Local 1/2", 30));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        FlightStripStepRowViewModel move = strips.Steps.Single(r => r.KindText == "Move");

        move.CommitTime(move.TimeText);

        Assert.Equal("AN 8B x", Presets(editor).Single(p => p.Id == "hand-an").Command);
        Assert.False(editor.Session!.IsDirty);
        Assert.False(editor.Session!.CanUndo);
    }

    [Fact]
    public async Task TypingOverTheShownBox_RewritesTheLastStepAtThatTime()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("an-a", "AN 10 A", 60), ("an-b", "AN 10 B", 60));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("1:00"));
        Assert.Equal("B", strips.Strip.Annotation10);

        strips.CommitBox("1", "C");

        Assert.Equal("AN 10 A", Presets(editor).Single(p => p.Id == "an-a").Command);
        Assert.Equal("AN 10 C", Presets(editor).Single(p => p.Id == "an-b").Command);
        Assert.Equal("C", strips.Strip.Annotation10);
    }

    [Fact]
    public async Task InThePrinter_TheBoxesAreReadOnly_AndACommitWritesNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        string id = editor.Aircraft!.Selected!.Id;
        // A ground student's departure with no spawn bay prints to the departure printer.
        Assert.True(
            editor.Session!.Edit(
                "Ground student",
                s =>
                {
                    s.StudentPositionId = OakGroundId;
                    StripSpawnPlacement.Clear(s, id);
                }
            )
        );
        FlightStripEditorViewModel strips = Open(editor);
        Assert.Equal("In the departure printer", strips.LocationText);

        strips.CommitBox("1", "RW30");

        Assert.Equal(FlightStripEditorViewModel.NotInBayText, strips.BoxLockText);
        Assert.DoesNotContain(Presets(editor), p => p.Command.StartsWith("AN ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AfterAStripDelete_TheBoxesAreReadOnly()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.Null(strips.BoxLockText);

        strips.AddDeleteCommand.Execute(null);

        Assert.Equal("Strip deleted", strips.LocationText);
        Assert.Equal(FlightStripEditorViewModel.NotInBayText, strips.BoxLockText);
    }

    [Fact]
    public void WaitingForTheTakeoffRoll_TheBoxesAreReadOnly()
    {
        Assert.Equal(FlightStripEditorViewModel.NotInBayText, FlightStripEditorViewModel.BoxLockTextFor(StripViewLocation.Pending));
        Assert.Equal(FlightStripEditorViewModel.NotInBayText, FlightStripEditorViewModel.BoxLockTextFor(StripViewLocation.None));
        Assert.Null(FlightStripEditorViewModel.BoxLockTextFor(StripViewLocation.Bay));
    }

    [Fact]
    public async Task ARefusedWrite_ShowsWhereItWasMade_AndAWriteClearsIt()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        FlightStripBayOption local = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        // A facility with a space cannot be written into a STRIP command.
        strips.SelectedMoveBay = local with
        {
            FacilityId = "O A K",
        };

        strips.AddMoveCommand.Execute(null);

        Assert.Equal("Move needs a facility, a bay, a rack of 1 or more and an optional slot of 1 or more", strips.MoveError);
        Assert.False(editor.Session!.IsDirty);
        Assert.Equal("In OAK / Ground 1, rack 1", strips.LocationText);

        strips.SelectedMoveBay = local;
        strips.AddMoveCommand.Execute(null);

        Assert.Null(strips.MoveError);
        Assert.Contains(Presets(editor), p => p.Command == "STRIP OAK/Local 1/1");
    }

    [Fact]
    public async Task TextTheWriteWouldDrop_WritesNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        strips.CommitBox("1", "RW30");

        strips.CommitBox("1", "RW30,");

        Assert.Equal("AN 10 RW30", Assert.Single(Presets(editor), p => p.Command.StartsWith("AN ", StringComparison.Ordinal)).Command);
        Assert.Equal("RW30", strips.Strip.Annotation10);
        Assert.True(editor.Session!.Undo());
        Assert.False(editor.Session!.CanUndo);
    }

    [Fact]
    public async Task Duplicate_CopiesNoPlacement()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        HashSet<string> before = [.. Scenario(editor).Aircraft.Select(a => a.Id)];

        editor.Aircraft!.DuplicateAircraftCommand.Execute(null);

        ScenarioAircraft copy = Assert.Single(Scenario(editor).Aircraft, a => !before.Contains(a.Id));
        Assert.DoesNotContain(Scenario(editor).FlightStripConfigurations, c => c.AircraftIds.Contains(copy.Id));
    }

    private async Task<ScenarioEditorViewModel> OpenOakAsync(params (string Id, string Command, int Time)[] targetPresets)
    {
        string json = File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json"));
        if (targetPresets.Length > 0)
        {
            json = WithPresets(json, targetPresets);
        }

        _fx.Store.CreateLocalScenario(ScenarioEditorFixture.Zoa, json, OakId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(OakId);
        Assert.NotNull(editor.General!.CheckedArtccConfig);
        return editor;
    }

    private FlightStripEditorViewModel Open(ScenarioEditorViewModel editor)
    {
        FlightStripEditorViewModel strips = editor.CreateFlightStripEditor() ?? throw new InvalidOperationException("No copy is open.");
        _owned.Insert(0, strips);
        return strips;
    }

    private static void Select(ScenarioEditorViewModel editor, string callsign)
    {
        ScenarioAircraftViewModel aircraft = editor.Aircraft!;
        aircraft.Selected = aircraft.Rows.Single(r => r.Callsign == callsign);
    }

    private static Scenario Scenario(ScenarioEditorViewModel editor) => editor.Session!.Document.Scenario;

    private static List<PresetCommand> Presets(ScenarioEditorViewModel editor) =>
        Scenario(editor).Aircraft.Single(a => a.Id == editor.Aircraft!.Selected!.Id).PresetCommands;

    // The committed scenario with the target aircraft's presets replaced by these.
    private static string WithPresets(string json, (string Id, string Command, int Time)[] presets)
    {
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("The scenario is not JSON.");
        JsonNode target =
            (root["aircraft"]?.AsArray() ?? throw new InvalidOperationException("No aircraft.")).Single(a => (string?)a?["aircraftId"] == Target)
            ?? throw new InvalidOperationException("No target aircraft.");
        target["presetCommands"] = new JsonArray([
            .. presets.Select(p =>
                (JsonNode)
                    new JsonObject
                    {
                        ["id"] = p.Id,
                        ["command"] = p.Command,
                        ["timeOffset"] = p.Time,
                    }
            ),
        ]);
        return root.ToJsonString();
    }

    private static string SimTestData(string name) =>
        Path.Combine(TestRepo.Root("the Oakland scenario"), "tests", "Yaat.Sim.Tests", "TestData", name);

    // An airborne Coordinates spawn over the field, filed KSFO to KOAK: the engine gives it an arrival strip.
    private static string InboundToOak() =>
        $$"""
            {
              "id": "strip-editor-arrival",
              "name": "Strip editor arrival",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "01KSTRIPEDITOR000000000002",
                  "aircraftId": "{{Arrival}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": 37.9, "lon": -122.4 },
                    "altitude": 5000,
                    "heading": 120,
                    "speed": 220
                  },
                  "flightplan": {
                    "rules": "IFR",
                    "departure": "KSFO",
                    "destination": "KOAK",
                    "cruiseAltitude": 5000,
                    "cruiseSpeed": 250,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "B738"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "difficulty": "Easy"
                }
              ]
            }
            """;
}
