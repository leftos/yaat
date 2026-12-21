using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Aircraft tab's RPO note warning (a note longer than the live note's cap) and its Import notes action, which reads
/// a summary sheet into the aircraft's RPO notes as one undo step and reports what it did (YAAT-4009), over the committed
/// SFO ground scenario as a working copy.
/// </summary>
public sealed class ScenarioAircraftNotesImportTests : IDisposable
{
    private const string CopyId = "N1";

    private const string Warning = "Over 64 characters: the live note is cut to 64";

    private readonly ScenarioEditorFixture _fx = new();

    private readonly string _sheetPath = Path.Combine(Path.GetTempPath(), "yaat-notes-" + Guid.NewGuid().ToString("N") + ".csv");

    public ScenarioAircraftNotesImportTests()
    {
        TestVnasData.EnsureAircraftDataInitialized();
    }

    public void Dispose()
    {
        File.Delete(_sheetPath);
        _fx.Dispose();
    }

    [Fact]
    public void RpoNoteWarning_NullAtTheCap_ShownPastIt()
    {
        (_, ScenarioAircraftViewModel vm) = Open();
        vm.Selected = vm.Rows[0];

        vm.RpoNote = new string('x', AircraftState.MaxNoteLength);
        Assert.Null(vm.RpoNoteWarning);

        vm.RpoNote = new string('x', AircraftState.MaxNoteLength + 1);
        Assert.Equal(Warning, vm.RpoNoteWarning);
    }

    [Fact]
    public async Task ImportNotes_WritesEveryNoteAsOneUndoStep_AndReportsTheIssues()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel vm) = Open();
        vm.Selected = vm.Rows[0];
        File.WriteAllText(_sheetPath, "CALLSIGN,TYPE,NOTES\nEJA427,E55P,IFR Jet NW DEP\nwup875,B350,\"VFR Fodder, slow\"\nZZZ999,B738,Nobody\n");
        _fx.Prompts.NotesSheetPath = _sheetPath;

        await vm.ImportNotesCommand.ExecuteAsync(null);

        Assert.Equal("IFR Jet NW DEP", NoteOf(session, "EJA427"));
        Assert.Equal("VFR Fodder, slow", NoteOf(session, "WUP875"));
        Assert.Equal("IFR Jet NW DEP", vm.RpoNote);
        Assert.Equal("Import notes", session.UndoDescription);
        Assert.Equal(["Imported 2 notes\nZZZ999: no aircraft in this scenario"], _fx.Prompts.NotesReports);

        Assert.True(session.Undo());

        Assert.Null(NoteOf(session, "EJA427"));
        Assert.Null(NoteOf(session, "WUP875"));
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task ImportNotes_PickerCancelled_WritesAndReportsNothing()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel vm) = Open();
        _fx.Prompts.NotesSheetPath = null;

        await vm.ImportNotesCommand.ExecuteAsync(null);

        Assert.False(session.CanUndo);
        Assert.Empty(_fx.Prompts.NotesReports);
    }

    private static string? NoteOf(ScenarioEditSession session, string callsign)
    {
        ScenarioAircraft aircraft = session.Document.Scenario.Aircraft.First(a => a.AircraftId == callsign);
        return ((aircraft.ExtensionData is { } extension) && extension.TryGetValue(WorkingCopyExporter.AircraftRpoNoteKey, out JsonElement v))
            ? v.GetString()
            : null;
    }

    // The committed SFO ground scenario as a working copy, with no RPO notes, opened with nothing selected.
    private (ScenarioEditSession Session, ScenarioAircraftViewModel Aircraft) Open()
    {
        string corpus = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "sfo-gc-scenario.json"));
        JsonNode root = JsonNode.Parse(corpus) ?? throw new InvalidOperationException("sfo-gc-scenario.json is not a JSON object");
        _fx.Store.CreateLocalScenario(ScenarioEditorFixture.Zoa, root.ToJsonString(), CopyId);
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, CopyId);
        var vm = new ScenarioAircraftViewModel(session, _fx.Services(), ScenarioBrowserViewModel.NoQuestionFlow);
        session.DocumentReplaced += (_, _) => vm.Reload();
        return (session, vm);
    }
}
