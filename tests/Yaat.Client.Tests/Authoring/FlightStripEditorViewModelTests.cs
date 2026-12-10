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
        Assert.Equal("Box 10: RW30", Assert.Single(strips.Steps).MeaningText);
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
        // Timed presets due together fire later-listed first, so an-b, listed first, fires last and shows.
        ScenarioEditorViewModel editor = await OpenOakAsync(("an-b", "AN 10 B", 60), ("an-a", "AN 10 A", 60));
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

    [Fact]
    public async Task CreateHalf_WritesAnHscWithTheDraftLines_AtTheViewTime()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("0:45"));
        Assert.False(strips.HasHalfStrip);
        Assert.Equal(FlightStripEditorViewModel.NoHalfStripText, strips.HalfStatusText);

        strips.CommitHalfLines([Target, "RWY 30", "IFR", "", "", ""]);

        Assert.False(editor.Session!.IsDirty);
        Assert.Equal((Target, "RWY 30", "IFR"), (strips.HalfStrip.HalfCell0, strips.HalfStrip.HalfCell1, strips.HalfStrip.HalfCell2));

        strips.SelectedHalfBay = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        strips.HalfRack = 2;
        strips.CreateHalfCommand.Execute(null);

        PresetCommand create = Assert.Single(Presets(editor), p => p.Command.StartsWith("HSC ", StringComparison.Ordinal));
        Assert.Equal(("HSC OAK/Local 1/2 RWY 30\\IFR", 45), (create.Command, create.TimeOffset));
        Assert.True(strips.HasHalfStrip);
        Assert.Equal("In OAK / Local 1, rack 2", strips.HalfStatusText);
        Assert.Equal((Target, "RWY 30"), (strips.HalfStrip.HalfCell0, strips.HalfStrip.HalfCell1));
        FlightStripStepRowViewModel row = Assert.Single(strips.Steps);
        Assert.Equal(("Half create", "OAK / LOCAL 1, rack 2: RWY 30 \\ IFR"), (row.KindText, row.MeaningText));
        Assert.False(strips.HasLockedRows);
    }

    [Fact]
    public async Task HalfLines_AtTheCreateTime_RewriteTheHsc_ElsewhereAddThenUpdateAnHsa()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        string createId = Presets(editor).Single(p => p.Command.StartsWith("HSC ", StringComparison.Ordinal)).Id;

        strips.CommitHalfLines([Target, "RWY 28R", "", "", "", ""]);

        PresetCommand create = Assert.Single(Presets(editor), p => p.Command.StartsWith("HSC ", StringComparison.Ordinal));
        Assert.Equal((createId, "HSC OAK/LOCAL 1/1 RWY 28R"), (create.Id, create.Command));
        Assert.DoesNotContain(Presets(editor), p => p.Command.StartsWith("HSA", StringComparison.Ordinal));

        Assert.True(strips.CommitViewTime("1:00"));
        strips.CommitHalfLines([Target, "RWY 28R", "VFR", "", "", ""]);
        PresetCommand amend = Assert.Single(Presets(editor), p => p.Command.StartsWith("HSA", StringComparison.Ordinal));
        Assert.Equal(("HSA RWY 28R\\VFR", 60), (amend.Command, amend.TimeOffset));

        strips.CommitHalfLines([Target, "RWY 28R", "VFR", "HOLD", "", ""]);

        PresetCommand updated = Assert.Single(Presets(editor), p => p.Command.StartsWith("HSA", StringComparison.Ordinal));
        Assert.Equal((amend.Id, "HSA RWY 28R\\VFR\\HOLD"), (updated.Id, updated.Command));
        Assert.Equal("Half amend", strips.Steps[1].KindText);
        Assert.Equal("RWY 28R \\ VFR \\ HOLD", strips.Steps[1].MeaningText);
    }

    [Fact]
    public async Task HalfLinesEqualToTheShownOnes_WriteNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("1:00"));

        strips.CommitHalfLines(["typed over the callsign", "RWY 30", "", "", "", ""]);

        Assert.DoesNotContain(Presets(editor), p => p.Command.StartsWith("HSA", StringComparison.Ordinal));
        Assert.Equal(Target, strips.HalfStrip.HalfCell0);
        Assert.True(editor.Session!.Undo());
        Assert.False(editor.Session!.CanUndo);
    }

    [Fact]
    public async Task MoveOffsetSlideAndDeleteHalf_WriteHsmHsoHssAndHsd()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("0:30"));
        strips.SelectedHalfBay = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        strips.HalfRack = 2;
        strips.HalfSlotText = "1";

        strips.MoveHalfCommand.Execute(null);
        strips.OffsetHalfCommand.Execute(null);
        strips.SlideHalfCommand.Execute(null);

        Assert.Equal("In OAK / Local 1, rack 2, slot 1 \u00b7 slid right \u00b7 offset", strips.HalfStatusText);
        Assert.True(strips.HalfStrip.IsHalfStripRight);
        Assert.True(strips.HalfStrip.IsOffset);

        strips.DeleteHalfCommand.Execute(null);

        // A timed second's steps are written in reverse, so the engine fires them later-listed first: HSM, HSO, HSS, HSD.
        Assert.Equal(["HSD", "HSS", "HSO", "HSM OAK/LOCAL 1/2/1"], Presets(editor).Where(p => p.TimeOffset == 30).Select(p => p.Command));
        Assert.False(strips.HasHalfStrip);
        Assert.Equal(FlightStripEditorViewModel.NoHalfStripText, strips.HalfStatusText);
        Assert.Equal(["Half create", "Half move", "Half offset", "Half slide", "Half delete"], strips.Steps.Select(s => s.KindText));
        Assert.False(strips.HasLockedRows);
    }

    [Fact]
    public async Task Undo_RevertsOneHalfStep_AndTheHalfStripRedraws()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        strips.SlideHalfCommand.Execute(null);
        Assert.True(strips.HalfStrip.IsHalfStripRight);

        editor.UndoCommand.Execute(null);

        Assert.False(strips.HalfStrip.IsHalfStripRight);
        Assert.Equal("Half create", Assert.Single(strips.Steps).KindText);
    }

    [Fact]
    public async Task ASecondCreate_IsAnErrorInTheChecks()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("0:30"));

        strips.CreateHalfCommand.Execute(null);

        Assert.Contains(strips.Checks, c => c.IsError && (c.Message == StripChecks.SecondHalfStripText));
    }

    [Fact]
    public async Task ARefusedHsa_ShowsTheReasonInTheHalfErrorLine_AndRedraws()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("1:00"));

        strips.CommitHalfLines([Target, "OAK/X", "", "", "", ""]);

        Assert.Equal("the first line's first word 'OAK/X' would read as a bay or a half-strip id", strips.HalfError);
        Assert.Equal("RWY 30", strips.HalfStrip.HalfCell1);
        Assert.DoesNotContain(Presets(editor), p => p.Command.StartsWith("HSA", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tabs_OpenOnTheAircraftsStripKind_AndTheOtherKindIsDisabled()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel first = Open(editor);
        Assert.Equal((0, true, true), (first.SelectedTabIndex, first.CanUseFullTab, first.CanUseHalfTab));

        first.CommitBox("1", "RW30");

        Assert.False(first.CanUseHalfTab);
        Assert.Equal("This aircraft has a full strip. An aircraft has one or the other, not both.", first.HalfTabTip);
        Assert.True(editor.Session!.Undo());

        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        FlightStripEditorViewModel reopened = Open(editor);

        Assert.Equal((1, false, true), (reopened.SelectedTabIndex, reopened.CanUseFullTab, reopened.CanUseHalfTab));
        Assert.Equal("This aircraft has a half-strip. An aircraft has one or the other, not both.", reopened.FullTabTip);
        Assert.Equal(1, strips.SelectedTabIndex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1")]
    public async Task MoveHalf_WithABlankZeroOrFirstSlot_GoesToTheBottomSlot(string slotText)
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("0:30"));
        strips.SelectedHalfBay = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        strips.HalfRack = 2;
        strips.HalfSlotText = slotText;

        strips.MoveHalfCommand.Execute(null);

        PresetCommand move = Assert.Single(Presets(editor), p => p.Command.StartsWith("HSM ", StringComparison.Ordinal));
        string expected = (slotText == "1") ? "HSM OAK/Local 1/2/1" : "HSM OAK/Local 1/2";
        Assert.Equal(expected, move.Command);
        Assert.Null(strips.HalfError);
        Assert.StartsWith("In OAK / Local 1, rack 2", strips.HalfStatusText, StringComparison.Ordinal);
        Assert.Contains("1 = bottom", FlightStripEditorViewModel.HalfSlotTip, StringComparison.Ordinal);
    }

    [Fact]
    public void MoveSlotTip_SaysSlotOneIsTheBottom_AndBlankAppendsAtTheTop()
    {
        Assert.Contains("1 = bottom", FlightStripEditorViewModel.MoveSlotTip, StringComparison.Ordinal);
        Assert.Contains("0 or blank appends at the top", FlightStripEditorViewModel.MoveSlotTip, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("x")]
    public async Task MoveHalf_WithASlotBelowZeroOrNotANumber_ShowsTheSlotError_AndWritesNoHsm(string slotText)
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        strips.HalfSlotText = slotText;

        strips.MoveHalfCommand.Execute(null);

        Assert.Equal("Enter a slot of 1 or more, or 0 or blank for the bottom.", strips.HalfError);
        Assert.DoesNotContain(Presets(editor), p => p.Command.StartsWith("HSM", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACreateAtTheTimeOfADelete_IsRefused_AndWritesNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = CreatedHalfStrip(editor);
        Assert.True(strips.CommitViewTime("0:30"));
        strips.DeleteHalfCommand.Execute(null);
        List<string> before = [.. Presets(editor).Select(p => p.Command)];

        strips.CreateHalfCommand.Execute(null);

        Assert.Equal(FlightStripEditorViewModel.DeletedAtViewTimeText, strips.HalfError);
        Assert.Equal("A half-strip is deleted at this time. Move the view time to create a new one.", strips.HalfError);
        Assert.Equal(before, Presets(editor).Select(p => p.Command));
        Assert.False(strips.HasHalfStrip);
    }

    [Fact]
    public async Task HalfLines_AtASecondWithAnHscAndAnHsa_LandInTheHsa_AndTheFoldShowsThem()
    {
        // Timed presets due together fire later-listed first, so the HSC, listed last, fires before the HSA.
        ScenarioEditorViewModel editor = await OpenOakAsync(("hsa", "HSA RWY 30\\IFR", 20), ("hsc", "HSC OAK/LOCAL 1/1 RWY 30", 20));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("0:20"));
        Assert.Equal("IFR", strips.HalfStrip.HalfCell2);

        strips.CommitHalfLines([Target, "RWY 30", "VFR", "", "", ""]);

        Assert.Equal("HSA RWY 30\\VFR", Presets(editor).Single(p => p.Id == "hsa").Command);
        Assert.Equal("HSC OAK/LOCAL 1/1 RWY 30", Presets(editor).Single(p => p.Id == "hsc").Command);
        Assert.Equal(("RWY 30", "VFR"), (strips.HalfStrip.HalfCell1, strips.HalfStrip.HalfCell2));
    }

    // The target with a half-strip created at T+0 in OAK / Local 1, rack 1, with the line "RWY 30".
    private FlightStripEditorViewModel CreatedHalfStrip(ScenarioEditorViewModel editor)
    {
        FlightStripEditorViewModel strips = Open(editor);
        strips.CommitHalfLines([Target, "RWY 30", "", "", "", ""]);
        strips.SelectedHalfBay = strips.MoveOptions.Single(o => o.BayName == "Local 1");
        strips.HalfRack = 1;
        strips.CreateHalfCommand.Execute(null);
        Assert.True(strips.HasHalfStrip);
        return strips;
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

    // Two owned steps and three strip commands in other presets, as the C4b mock draws them: a WAIT, a condition and a
    // half-strip delete keyed by another aircraft. The aircraft spawns after a delay, so the WAIT 5 payload of a preset at
    // 0:42 fires in the wait's last counted second, 0:46.
    private static readonly (string Id, string Command, int Time)[] MockPresets =
    [
        ("P-OWNED-AN", "AN 10 RV", 0),
        ("P-WAIT", "WAIT 5 AN 10 X", 42),
        ("P-SUNOL", "AT SUNOL AN 11 Y", 42),
        ("P-OTHER", "HSD OTHER1", 60),
        ("P-OWNED-MOVE", "STRIP OAK/Local 1/1", 90),
    ];

    [Fact]
    public async Task LockedRows_AreListedAmongTheOwnedOnes_WithTheirTimeKindConditionAndSource()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(MockPresets);
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.Equal(
            [
                ("0:00", "Annotate", "", "Box 10: RV", "", false),
                ("at or after 0:42", "Locked \u00b7 Annotate", "at SUNOL", "Box 11: Y", "\u2190 AT SUNOL AN 11 Y", true),
                ("0:46", "Locked \u00b7 Annotate", "after WAIT 5", "Box 10: X", "\u2190 WAIT 5 AN 10 X", true),
                ("1:00", "Locked \u00b7 Half delete", "not this strip (OTHER1)", "OTHER1", "\u2190 HSD OTHER1", true),
                ("1:30", "Move", "", "OAK / LOCAL 1, rack 1", "", false),
            ],
            strips.Steps.Select(s => (s.TimeText, s.KindText, s.ConditionText, s.MeaningText, s.SourceArrowText, s.IsLocked))
        );
        Assert.True(strips.HasLockedRows);

        strips.Steps[2].ShowCommand.Execute(null);

        Assert.Equal(46, strips.ViewTime);
        Assert.Equal("X", strips.Strip.Annotation10);
        Assert.True(strips.Steps[2].IsAtViewTime);
    }

    [Fact]
    public async Task ALockedRow_HasNoDeleteAndNoEditableTime_AndWritesNothing()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(MockPresets);
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        FlightStripStepRowViewModel locked = strips.Steps.Single(s => s.SourceArrowText.EndsWith("WAIT 5 AN 10 X", StringComparison.Ordinal));

        Assert.False(locked.CanDelete);
        Assert.False(locked.CanEditTime);
        Assert.False(locked.DeleteCommand.CanExecute(null));
        locked.CommitTime("2:00");
        locked.DeleteCommand.Execute(null);

        Assert.False(editor.Session!.IsDirty);
        Assert.Contains(Presets(editor), p => (p.Id == "P-WAIT") && (p.Command == "WAIT 5 AN 10 X") && (p.TimeOffset == 42));
        FlightStripStepRowViewModel owned = strips.Steps[0];
        Assert.True(owned.CanDelete && owned.CanEditTime);
    }

    [Fact]
    public async Task ABoxCommit_OverALockedRowsText_WritesAnOwnedStep_AndLeavesTheOtherPresetAlone()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(MockPresets);
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        Assert.True(strips.CommitViewTime("0:46"));

        strips.CommitBox("1", "Z");

        Assert.Contains(Presets(editor), p => (p.Command == "AN 10 Z") && (p.TimeOffset == 46));
        Assert.Contains(Presets(editor), p => (p.Id == "P-WAIT") && (p.Command == "WAIT 5 AN 10 X"));
        editor.UndoCommand.Execute(null);
        Assert.DoesNotContain(Presets(editor), p => p.Command == "AN 10 Z");
        Assert.Contains(Presets(editor), p => (p.Id == "P-WAIT") && (p.Command == "WAIT 5 AN 10 X"));
    }

    [Fact]
    public async Task EditInPresetCommands_SelectsThatPresetInTheAircraftTab()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(MockPresets);
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);
        ScenarioPresetRowViewModel? revealed = null;
        editor.PresetRevealRequested += (_, row) => revealed = row;

        strips.Steps.Single(s => s.SourceArrowText.EndsWith("HSD OTHER1", StringComparison.Ordinal)).EditInPresetCommandsCommand.Execute(null);

        ScenarioPresetRowViewModel selected = Assert.Single(editor.Aircraft!.Presets, p => p.IsSelected);
        Assert.Equal("P-OTHER", selected.Id);
        Assert.Same(selected, revealed);
        Assert.False(editor.Session!.IsDirty);
    }

    [Fact]
    public async Task PrintSourceLine_NamesTheFlightPlan()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.Equal("Printed from the flight plan", strips.PrintSourceText);
        Assert.False(strips.DrawsNoStrip);
    }

    [Fact]
    public async Task PrintSourceLine_NamesTheDaPreset_AndTheStripIsTheDasFill()
    {
        ScenarioEditorViewModel editor = await OpenOakPlanlessAsync(("P-DA", "DA C172 045", 30));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.Equal("No flight plan: printed from the DA preset at T+0:30", strips.PrintSourceText);
        Assert.False(strips.DrawsNoStrip);
        Assert.True(strips.CommitViewTime("0:30"));
        Assert.Equal("In the departure printer", strips.LocationText);
    }

    [Fact]
    public async Task PrintSourceLine_NamesAnFpPreset_AndDrawsTheStrip()
    {
        ScenarioEditorViewModel editor = await OpenOakPlanlessAsync(("P-FP", "FP B738 220 KOAK KSFO", 30));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.Equal("No flight plan: printed from the FP preset at T+0:30", strips.PrintSourceText);
        Assert.False(strips.DrawsNoStrip);
    }

    [Fact]
    public async Task NoFlightPlanAndNoDaPreset_DrawsNoStrip_OnlyThePlaceholderLine()
    {
        ScenarioEditorViewModel editor = await OpenOakPlanlessAsync();
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.True(strips.DrawsNoStrip);
        Assert.Null(strips.PrintSourceText);
    }

    // A locked row's condition column: "not this strip ({key})" only for a command that provably names another strip,
    // then its condition and its wait, joined by ", ".
    [Theory]
    [InlineData("HSD OTHER1", "not this strip (OTHER1)")]
    [InlineData("HSO OAK/LOCAL/2 OTHER1", "not this strip (OAK/LOCAL/2 OTHER1)")]
    [InlineData("AN STRIP_X 10 Y", "not this strip (STRIP_X)")]
    [InlineData("HSO OAK/LOCAL/1 SWA1822", "")]
    [InlineData("HSS OAK/LOCAL/1 SWA1822", "")]
    [InlineData("HSD OAK/LOCAL/1 SWA1822", "")]
    [InlineData("HSM SWA1822 NOWHERE", "")]
    [InlineData("AN STRIP_SWA1822 10 X", "")]
    [InlineData("AT SUNOL HSD OTHER1", "not this strip (OTHER1), at SUNOL")]
    [InlineData("WAIT 5; AT SUNOL AN 11 Y", "after WAIT 5, at SUNOL")]
    public async Task ALockedRowsCondition_SaysNotThisStripOnlyForAnotherStrip_AndJoinsItsConditionAndWait(string command, string condition)
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("P-EXT", command, 60));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        FlightStripStepRowViewModel locked = Assert.Single(strips.Steps, s => s.IsLocked);
        Assert.Equal((condition, condition.StartsWith("not this strip", StringComparison.Ordinal)), (locked.ConditionText, locked.IsNotThisStrip));
    }

    [Fact]
    public async Task ALockedRowThatTargetsThisStripButCannotBePreviewed_DoesNotSayNotThisStrip()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("P-EXT", "HSC OAK/Local 1/1 A\\B\\C\\D\\E\\F", 60));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        FlightStripStepRowViewModel locked = Assert.Single(strips.Steps, s => s.IsLocked);
        Assert.Equal(("", false), (locked.ConditionText, locked.IsNotThisStrip));
        Assert.Equal("Half create", locked.KindText.Replace("Locked \u00b7 ", "", StringComparison.Ordinal));
    }

    /// <summary>
    /// A bare bay (<c>STRIP Local 1/2</c>, as vNAS scenarios write it) reads against the student's bays as the checks and
    /// the engine read it: OAK_TWR's Local 1, rack 2.
    /// </summary>
    [Fact]
    public async Task ALockedBareBayMove_ReadsAsTheStudentsOwnBay()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("P-EXT", "WAIT 10 STRIP Local 1/2", 60));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        FlightStripStepRowViewModel locked = Assert.Single(strips.Steps, s => s.IsLocked);
        Assert.Equal("Locked \u00b7 Move", locked.KindText);
        Assert.Contains("OAK / LOCAL 1, rack 2", locked.MeaningText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExternalCommandOfAnotherKind_IsNotATimelineRow_AndShowsNoLockedRowsHint()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync(("P-SCAN", "SCAN NCT/NCT/1", 60));
        Select(editor, Target);
        FlightStripEditorViewModel strips = Open(editor);

        Assert.DoesNotContain(strips.Steps, s => s.IsLocked);
        Assert.False(strips.HasLockedRows);
    }

    private async Task<ScenarioEditorViewModel> OpenOakPlanlessAsync(params (string Id, string Command, int Time)[] targetPresets)
    {
        string json = WithoutFlightPlan(WithPresets(File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), targetPresets));
        _fx.Store.CreateLocalScenario(ScenarioEditorFixture.Zoa, json, OakId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(OakId);
        Assert.NotNull(editor.General!.CheckedArtccConfig);
        return editor;
    }

    // The scenario with the target aircraft's flight plan removed.
    private static string WithoutFlightPlan(string json)
    {
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("The scenario is not JSON.");
        JsonObject target =
            (root["aircraft"]?.AsArray() ?? throw new InvalidOperationException("No aircraft."))
                .Single(a => (string?)a?["aircraftId"] == Target)
                ?.AsObject()
            ?? throw new InvalidOperationException("No target aircraft.");
        target.Remove("flightplan");
        return root.ToJsonString();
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
