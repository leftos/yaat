using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor over a working copy and its local scenario sidecar: an open reads the copy merged with the sidecar, a
/// save writes the YAAT-only parts to the sidecar and the rest to the copy, a discard reloads off the UI thread, and an
/// import kept under unsaved edits never reads as a change on disk at the next save.
/// </summary>
public sealed class ScenarioEditorSidecarTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;

    private readonly ScenarioEditorFixture _fx = new();

    // The working copy's local scenario sidecar, beside it in the store.
    private string SidecarPath(string id) => _fx.Store.GetScenarioSidecarPath(Zoa, id);

    public void Dispose() => _fx.Dispose();

    private async Task<(ScenarioBrowserViewModel Browser, ScenarioEditorViewModel Editor)> OpenCopy(string id)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        await _fx.OpenThrough(browser, editor, id);
        Assert.Equal(id, editor.Session?.ScenarioId);
        return (browser, editor);
    }

    private static void Rename(ScenarioEditorViewModel editor, string name)
    {
        ScenarioGeneralViewModel general = editor.General ?? throw new InvalidOperationException("nothing is open");
        general.Name = name;
        general.CommitNameCommand.Execute(null);
    }

    private JsonObject CopyJson(string id) => JsonNode.Parse(File.ReadAllText(_fx.Store.GetWorkingCopyPath(Zoa, id)))!.AsObject();

    [Fact]
    public async Task Open_ThenSave_RoundTripsThroughBothFiles()
    {
        _fx.AddCopy("L1", "Lima", "\"liveSession\": true");
        File.WriteAllText(SidecarPath("L1"), """{"vfrArrivalGenerators": [{"id": "vfr-side"}]}""");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");

        Assert.Equal("vfr-side", Assert.Single(editor.Session!.Document.Scenario.VfrArrivalGenerators).Id);
        Assert.True(editor.Session.Document.Scenario.LiveSession);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);

        Rename(editor, "Lima Two");
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        JsonObject copy = CopyJson("L1");
        Assert.Equal("Lima Two", copy["name"]!.GetValue<string>());
        Assert.False(copy.ContainsKey("liveSession"));
        Assert.False(copy.ContainsKey("vfrArrivalGenerators"));
        JsonObject sidecar = JsonNode.Parse(File.ReadAllText(SidecarPath("L1")))!.AsObject();
        Assert.True(sidecar["liveSession"]!.GetValue<bool>());
        Assert.Equal("vfr-side", sidecar["vfrArrivalGenerators"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Reload_ReadsOffTheUiThread()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        ScenarioEditSession edited = editor.Session!;
        using var read = new HeldStep();
        Func<LocalScenarioStore, string, string, ScenarioEditSession> open = editor.ReadSession;
        editor.ReadSession = (store, artcc, id) =>
        {
            read.Hold();
            return open(store, artcc, id);
        };
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);

        Task<bool> guard = browser.MergeGuard(Zoa, "L1");
        int readThread = await read.Entered;

        Assert.NotEqual(Environment.CurrentManagedThreadId, readThread);
        Assert.Same(edited, editor.Session);
        read.Release();
        await _fx.Ui.Run(guard);
        Assert.True(await guard);
        Assert.NotSame(edited, editor.Session);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task ApplyReplaced_RefreshesTheCopyStamp()
    {
        _fx.AddCopy("L1", "Lima", "\"liveSession\": true");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        Func<string, string, Task<bool>> replaceGuard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await replaceGuard(artcc, id);
            Rename(editor, "Lima Two");
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(File.ReadAllText(SidecarPath("L1")))!["liveSession"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Save_DuringAPendingDiscardReload_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        byte[] before = File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1"));
        using var read = new HeldStep();
        Func<LocalScenarioStore, string, string, ScenarioEditSession> open = editor.ReadSession;
        editor.ReadSession = (store, artcc, id) =>
        {
            read.Hold();
            return open(store, artcc, id);
        };
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        Task<bool> guard = browser.MergeGuard(Zoa, "L1");
        _ = await read.Entered;

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal(before, File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
        read.Release();
        await _fx.Ui.Run(guard);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Equal(before, File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
    }

    [Fact]
    public async Task Save_WaitingForItsTurnWhenADiscardStarts_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        ScenarioEditSession edited = editor.Session!;
        byte[] before = File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1"));
        await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
        Task save = editor.SaveCommand.ExecuteAsync(null);
        using var read = new HeldStep();
        Func<LocalScenarioStore, string, string, ScenarioEditSession> open = editor.ReadSession;
        editor.ReadSession = (store, artcc, id) =>
        {
            read.Hold();
            return open(store, artcc, id);
        };
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        Task<bool> guard = browser.MergeGuard(Zoa, "L1");
        _ = await read.Entered;
        Assert.False(save.IsCompleted);

        browser.ReplaceEnded(Zoa, "L1");
        await _fx.Ui.Run(save);

        Assert.Same(edited, editor.Session);
        Assert.Equal(before, File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
        read.Release();
        await _fx.Ui.Run(guard);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.Equal(before, File.ReadAllBytes(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
    }

    [Fact]
    public async Task FailSave_KeepsTheSidecarStamp_TheNextSaveFinishesTheMove()
    {
        _fx.AddCopy("L1", "Lima", "\"liveSession\": true");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        string blocker = Path.Combine(_fx.Store.RootDirectory, "_backups", Zoa, "L1");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the backup folder goes");

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.StartsWith(ScenarioEditorViewModel.SaveFailedLead, editor.SaveMessage, StringComparison.Ordinal);
        Assert.Contains("L1", editor.SaveMessage, StringComparison.Ordinal);
        Assert.True(editor.IsDirty);
        Assert.True(File.Exists(SidecarPath("L1")));
        File.Delete(blocker);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsDirty);
        Assert.False(CopyJson("L1").ContainsKey("liveSession"));
    }

    [Fact]
    public async Task RefuseSave_ShowsWhichFileChanged_StaysDirty()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        File.WriteAllText(path, ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal($"Nothing was saved: the file changed on disk since it was opened ({path}).", editor.SaveMessage);
        Assert.True(editor.IsDirty);
        Assert.Equal("Changed elsewhere", CopyJson("L1")["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Open_UnreadableSidecar_ShowsTheStatusLine()
    {
        _fx.AddCopy("L1", "Lima");
        File.WriteAllText(SidecarPath("L1"), "{ not json");

        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");

        Assert.StartsWith("Sidecar writing is off:", editor.SaveMessage, StringComparison.Ordinal);
        Assert.Contains(SidecarPath("L1"), editor.SaveMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_CopyChangedOutside_Overwrite_WritesTheSessionText()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
    }

    [Fact]
    public async Task Save_CopyChangedOutside_Reload_ReopensTheFileOnDisk()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Reload);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Changed elsewhere", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.Equal("Changed elsewhere", editor.General?.Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_CopyChangedOutside_Cancel_KeepsTheRefusalMessage()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        File.WriteAllText(path, ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Changed elsewhere", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.True(editor.IsDirty);
        Assert.Equal($"Nothing was saved: the file changed on disk since it was opened ({path}).", editor.SaveMessage);
    }

    [Fact]
    public async Task Save_SidecarChangedOutside_Overwrite_WritesTheSessionParts()
    {
        _fx.AddCopy("L1", "Lima");
        File.WriteAllText(SidecarPath("L1"), """{"liveSession": true}""");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(SidecarPath("L1"), """{"vfrArrivalGenerators": [{"id": "vfr-outside"}]}""");
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.Sidecar], _fx.Prompts.ChangedAsks);
        JsonObject sidecar = JsonNode.Parse(File.ReadAllText(SidecarPath("L1")))!.AsObject();
        Assert.True(sidecar["liveSession"]!.GetValue<bool>());
        Assert.False(sidecar.ContainsKey("vfrArrivalGenerators"));
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_BothChangedOutside_AsksOnce_ForBothFiles()
    {
        _fx.AddCopy("L1", "Lima");
        File.WriteAllText(SidecarPath("L1"), """{"liveSession": true}""");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        File.WriteAllText(SidecarPath("L1"), """{"liveSession": false}""");
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile | ChangedOnDiskFiles.Sidecar], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(File.ReadAllText(SidecarPath("L1")))!["liveSession"]!.GetValue<bool>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_SidecarCreatedOutside_Cancel_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(SidecarPath("L1"), """{"liveSession": true}""");

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.Sidecar], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.Equal("""{"liveSession": true}""", File.ReadAllText(SidecarPath("L1")));
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Save_CopyDeletedOutside_Overwrite_WritesItAgain()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        File.Delete(path);
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.True(File.Exists(path));
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_NoSidecar_CopyChangedOutside_AsksForTheScenarioFile()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        await _fx.OpenThrough(browser, editor, "L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_ImportedInProcess_AsksOnlyTheImportQuestion()
    {
        _fx.AddCopy("L1", "Lima", "\"liveSession\": true");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        ImportOverL1ThenEdit(browser, editor);
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
        Assert.Empty(_fx.Prompts.ChangedAsks);
        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_ImportedThenChangedOutside_AsksTheImportQuestionThenTheDiskOne()
    {
        _fx.AddCopy("L1", "Lima", "\"liveSession\": true");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        ImportOverL1ThenEdit(browser, editor);
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_TwoHeldTogether_CopyChangedOutside_AsksOnce()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        using var write = new HeldStep();
        Action<ScenarioEditSession, ScenarioSaveTicket> session = editor.WriteSession;
        bool held = false;
        editor.WriteSession = (saving, ticket) =>
        {
            if (!held)
            {
                held = true;
                write.Hold();
            }

            session(saving, ticket);
        };
        Task first = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Task second = editor.SaveCommand.ExecuteAsync(null);
        Assert.False(second.IsCompleted);
        File.WriteAllText(path, ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);
        write.Release();

        await _fx.Ui.Run(first);
        await _fx.Ui.Run(second);

        Assert.Single(_fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_RefusedByTheStoresCheck_Overwrite_Writes()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        await _fx.OpenThrough(browser, editor, "L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        Action<ScenarioEditSession, ScenarioSaveTicket> session = editor.WriteSession;
        bool changed = false;
        editor.WriteSession = (saving, ticket) =>
        {
            if (!changed)
            {
                changed = true;
                File.WriteAllText(path, ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
            }

            session(saving, ticket);
        };
        _fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("Lima Two", CopyJson("L1")["name"]!.GetValue<string>());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Close_CopyChangedOutside_Cancel_StaysOpen()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        List<bool> canSave = RecordCanSave(editor);

        Task<bool> leave = editor.ConfirmLeaveAsync();
        await _fx.Ui.Run(leave);

        Assert.False(await leave);
        Assert.True(canSave[^1], "Save stays disabled after the refused save ended.");
        Assert.Equal([ChangedOnDiskFiles.ScenarioFile], _fx.Prompts.ChangedAsks);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.True(editor.IsDirty);
        Assert.Equal("Changed elsewhere", CopyJson("L1")["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Close_WriteFails_StaysOpen_AndSaveIsEnabledAgain()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        Rename(editor, "Lima Two");
        editor.WriteSession = (_, _) => throw new IOException("The disk is full.");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        List<bool> canSave = RecordCanSave(editor);

        Task<bool> leave = editor.ConfirmLeaveAsync();
        await _fx.Ui.Run(leave);

        Assert.False(await leave);
        Assert.EndsWith(": The disk is full.", editor.SaveMessage, StringComparison.Ordinal);
        Assert.True(editor.IsDirty);
        Assert.NotEmpty(canSave);
        Assert.True(canSave[^1], "Save stays disabled after the failed save ended.");
    }

    // What Save's CanExecute reads at each CanExecuteChanged the editor raises.
    private static List<bool> RecordCanSave(ScenarioEditorViewModel editor)
    {
        List<bool> seen = [];
        editor.SaveCommand.CanExecuteChanged += (_, _) => seen.Add(editor.SaveCommand.CanExecute(null));
        return seen;
    }

    // An import of L1 keeping its id, under a new name; right after the replace answer the open copy is renamed, so the
    // import keeps it open with the replaced warning.
    private void ImportOverL1ThenEdit(ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor)
    {
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        Func<string, string, Task<bool>> replaceGuard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await replaceGuard(artcc, id);
            Rename(editor, "Lima Two");
            return replace;
        };
    }

    private const string OakPrimary = "\"primaryAirportId\": \"OAK\"";

    private async Task<ScenarioEditorViewModel> OpenWithSidecar(string extra, string? sidecar)
    {
        TestVnasData.EnsureInitialized();
        _fx.AddCopy("L1", "Lima", extra);
        if (sidecar is not null)
        {
            File.WriteAllText(SidecarPath("L1"), sidecar);
        }

        (_, ScenarioEditorViewModel editor) = await OpenCopy("L1");
        return editor;
    }

    private async Task<JsonObject> SaveAndReadSidecar(ScenarioEditorViewModel editor)
    {
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
        Assert.False(editor.IsDirty);
        return JsonNode.Parse(File.ReadAllText(SidecarPath("L1")))!.AsObject();
    }

    [Fact]
    public async Task ActiveRunways_OneBoxPerScenarioAirport_PrimaryFirst_ThenTheSidecarsOthers()
    {
        const string aircraft =
            "\"aircraft\": [{\"id\": \"A1\", \"aircraftId\": \"N1\", \"aircraftType\": \"C172\", \"airportId\": \"SFO\", "
            + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}]";
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", " + aircraft,
            """{"activeRunways": {"SJC": ["30L"], "OAK": ["28R"]}}"""
        );

        ScenarioGeneralViewModel general = editor.General!;

        Assert.Equal(["OAK", "SFO", "SJC"], general.ActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal(["28R", "", "30L"], general.ActiveRunwayRows.Select(r => r.Text));
        Assert.True(general.IsSidecarEditable);
        Assert.Null(general.SidecarOffNote);
    }

    [Fact]
    public async Task ActiveRunways_ValidList_CommitsOneUndoStep()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, null);
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);

        row.Text = "28r, 30";
        row.CommitCommand.Execute(null);

        ScenarioEditSession session = editor.Session!;
        Assert.Equal(["28R", "30"], session.SidecarOnly.ActiveRunwayTokens["OAK"]);
        Assert.Equal("28R 30", row.Text);
        Assert.Null(row.Error);
        Assert.Equal("Edit active runways", session.UndoDescription);
        Assert.True(editor.IsDirty);
        Assert.True(session.Undo());
        Assert.False(session.CanUndo);
        Assert.Empty(session.SidecarOnly.ActiveRunwayTokens);
        Assert.Equal("", Assert.Single(editor.General!.ActiveRunwayRows).Text);
    }

    [Fact]
    public async Task ActiveRunways_InvalidList_ShowsTheParsersError_CommitsNothing()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, null);
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);

        row.Text = "28R 99";
        row.CommitCommand.Execute(null);

        Assert.Equal(ActiveRunwayListParser.ParseWithNone("OAK", "28R 99", NavigationDatabase.Instance).Error, row.Error);
        Assert.NotNull(row.Error);
        Assert.Equal("28R 99", row.Text);
        Assert.False(editor.Session!.CanUndo);
        Assert.Empty(editor.Session.SidecarOnly.ActiveRunwayTokens);
    }

    [Fact]
    public async Task ActiveRunways_BlankBox_RemovesTheAirport_AndASaveRemovesTheKey()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, """{"activeRunways": {"OAK": ["28R"]}}""");
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);

        row.Text = "  ";
        row.CommitCommand.Execute(null);

        Assert.Empty(editor.Session!.SidecarOnly.ActiveRunwayTokens);
        Assert.False((await SaveAndReadSidecar(editor)).ContainsKey("activeRunways"));
    }

    [Fact]
    public async Task ActiveRunways_StartTimeArwyTrigger_IsTheWatermark_NotTheValue()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", \"initializationTriggers\": [{\"command\": \"ARWY OAK 28R 30\", \"timeOffset\": 0}]",
            null
        );
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);

        Assert.Equal("From ARWY trigger: 28R 30", row.Watermark);
        Assert.Equal("", row.Text);
        Assert.Empty(editor.Session!.SidecarOnly.ActiveRunwayTokens);
    }

    [Fact]
    public async Task LowestPosition_None_RemovesTheKey()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, """{"studentLowestPosition": "TWR"}""");
        ScenarioGeneralViewModel general = editor.General!;
        Assert.Equal("TWR", general.LowestPositionSelection?.Value);

        general.LowestPositionSelection = general.LowestPositionOptions[0];

        Assert.Empty(general.LowestPositionOptions[0].Value);
        Assert.Null(editor.Session!.SidecarOnly.StudentLowestPosition);
        Assert.Equal("Edit " + ScenarioGeneralViewModel.LowestPositionLabel, editor.Session.UndoDescription, ignoreCase: true);
        Assert.False((await SaveAndReadSidecar(editor)).ContainsKey("studentLowestPosition"));
    }

    [Fact]
    public async Task YaatOnlyChip_CountsEachSidecarOnlySetting_EachWithALink()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", \"liveSession\": true",
            """{"activeRunways": {"OAK": ["28R"], "SFO": []}, "studentLowestPosition": "TWR"}"""
        );

        ScenarioYaatOnlyViewModel chip = editor.YaatOnly!;

        Assert.Equal(
            [("Live session", ""), ("Active runways", "OAK"), ("Active runways", "SFO"), (ScenarioGeneralViewModel.LowestPositionLabel, "TWR")],
            chip.Rows.Select(r => (r.Setting, r.Detail))
        );
        Assert.All(chip.Rows, r => Assert.True(r.HasLink));
        Assert.Equal("YAAT-only: 4 settings", chip.ChipText);
    }

    [Fact]
    public async Task YaatOnlyChip_FollowsAnActiveRunwaysCommit()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, null);
        Assert.True(editor.YaatOnly!.IsCompatible);
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);

        row.Text = "NONE";
        row.CommitCommand.Execute(null);

        Assert.Equal(("Active runways", "OAK"), (Assert.Single(editor.YaatOnly!.Rows).Setting, editor.YaatOnly.Rows[0].Detail));
        Assert.Empty(editor.Session!.SidecarOnly.ActiveRunwayTokens["OAK"]);
        Assert.Empty((await SaveAndReadSidecar(editor))["activeRunways"]!["OAK"]!.AsArray());
    }

    private static string Parked(string id, string airport) =>
        $"{{\"id\": \"{id}\", \"aircraftId\": \"N{id}\", \"aircraftType\": \"C172\", \"airportId\": \"{airport}\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}";

    [Fact]
    public async Task ActiveRunways_PrimaryStoredAndArwyAirportsGetABox_TheRestGoUnderOtherAirports()
    {
        string aircraft = string.Join(", ", Parked("A1", "SFO"), Parked("A2", "SJC"), Parked("A3", "HWD"), Parked("A4", "LVK"));
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", \"aircraft\": [" + aircraft + "], \"initializationTriggers\": [{\"command\": \"ARWY HWD 28L\", \"timeOffset\": 0}]",
            """{"activeRunways": {"SJC": ["30L"]}}"""
        );
        ScenarioGeneralViewModel general = editor.General!;

        Assert.Equal(["OAK", "SJC", "HWD"], general.MainActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal(["SFO", "LVK"], general.OtherActiveRunwayRows.Select(r => r.Airport));
        Assert.True(general.HasOtherAirports);
        Assert.Equal("Other airports (2)", general.OtherAirportsHeader);
        Assert.Equal("SFO active runways", general.OtherActiveRunwayRows[0].AccessibleName);

        ScenarioActiveRunwaysRowViewModel sfo = general.OtherActiveRunwayRows[0];
        sfo.Text = "28R";
        sfo.CommitCommand.Execute(null);

        Assert.Equal(["OAK", "SJC", "HWD"], general.MainActiveRunwayRows.Select(r => r.Airport));
        Assert.Same(sfo, general.OtherActiveRunwayRows[0]);
        Assert.Equal("Other airports (2)", general.OtherAirportsHeader);

        general.Reload();

        Assert.Equal(["OAK", "SFO", "SJC", "HWD"], general.MainActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal("28R", general.MainActiveRunwayRows[1].Text);
        Assert.Equal("Other airports (1)", general.OtherAirportsHeader);
    }

    [Fact]
    public async Task ActiveRunways_ANewPrimaryOrArwyAirport_MovesOutOfOtherAirports()
    {
        string aircraft = string.Join(", ", Parked("A1", "SFO"), Parked("A2", "SJC"), Parked("A3", "HWD"));
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary + ", \"aircraft\": [" + aircraft + "]", null);
        ScenarioGeneralViewModel general = editor.General!;
        Assert.Equal(["SFO", "SJC", "HWD"], general.OtherActiveRunwayRows.Select(r => r.Airport));

        editor.Session!.Edit(
            "Add trigger",
            s => s.InitializationTriggers.Add(new Yaat.Sim.Scenarios.InitializationTrigger { Command = "ARWY SFO 28R", TimeOffset = 0 })
        );
        general.RefreshActiveRunways();

        Assert.Equal(["OAK", "SFO"], general.MainActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal(["SJC", "HWD"], general.OtherActiveRunwayRows.Select(r => r.Airport));

        general.PrimaryAirportId = "HWD";
        general.CommitPrimaryAirportCommand.Execute(null);

        Assert.Contains(general.MainActiveRunwayRows, r => r.Airport == "HWD");
        Assert.Equal(["SJC"], general.OtherActiveRunwayRows.Select(r => r.Airport));
    }

    [Fact]
    public async Task ActiveRunways_AnAirportNamedOnlyByAnArwyTrigger_GetsItsOwnBox()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", \"initializationTriggers\": [{\"command\": \"ARWY SJC 30L\", \"timeOffset\": 0}]",
            null
        );
        ScenarioGeneralViewModel general = editor.General!;

        Assert.Equal(["OAK", "SJC"], general.MainActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal("From ARWY trigger: 30L", general.MainActiveRunwayRows[1].Watermark);
        Assert.False(general.HasOtherAirports);
    }

    [Fact]
    public async Task ActiveRunways_PrimaryOnly_OneBoxAndNoOtherAirports()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, null);
        ScenarioGeneralViewModel general = editor.General!;

        Assert.Equal("OAK", Assert.Single(general.MainActiveRunwayRows).Airport);
        Assert.Empty(general.OtherActiveRunwayRows);
        Assert.False(general.HasOtherAirports);
        Assert.Equal("OAK active runways", general.MainActiveRunwayRows[0].AccessibleName);
    }

    [Fact]
    public async Task ActiveRunways_AnAircraftTabEdit_RebuildsTheAirports_KeepingTypedText()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(
            OakPrimary + ", " + "\"aircraft\": [" + Parked("A1", "OAK") + ", " + Parked("A2", "SJC") + "]",
            null
        );
        ScenarioGeneralViewModel general = editor.General!;
        Assert.Equal(["OAK", "SJC"], general.ActiveRunwayRows.Select(r => r.Airport));
        general.ActiveRunwayRows[0].Text = "28R";

        editor.Aircraft!.Selected = editor.Aircraft.Rows.Single(r => r.Id == "A2");
        await _fx.Ui.Run(editor.Aircraft.RemoveAircraftCommand.ExecuteAsync(null));

        Assert.Equal(["OAK"], general.ActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal("28R", general.ActiveRunwayRows[0].Text);
    }

    [Fact]
    public async Task ActiveRunways_UnreadSidecarEntry_RefusesTheRunwaysSave_WithAStatusLineNamingIt()
    {
        const string sidecar = """{"activeRunways": {"SFO": ["28 L"]}}""";
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, sidecar);
        Assert.Equal(["SFO"], editor.Session!.SidecarOnly.UnreadRunwayAirports);
        ScenarioActiveRunwaysRowViewModel row = Assert.Single(editor.General!.ActiveRunwayRows);
        row.Text = "28R";
        row.CommitCommand.Execute(null);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.True(editor.IsDirty);
        Assert.Contains("SFO", editor.SaveMessage, StringComparison.Ordinal);
        Assert.Equal(sidecar, File.ReadAllText(SidecarPath("L1")));
    }

    [Fact]
    public async Task YaatOnlyChip_OnlyActiveRunways_CountsAsYaatOnly()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, """{"activeRunways": {"OAK": ["28R"]}}""");

        ScenarioYaatOnlyViewModel chip = editor.YaatOnly!;

        Assert.Equal(("Active runways", "OAK"), (Assert.Single(chip.Rows).Setting, chip.Rows[0].Detail));
        Assert.False(chip.IsCompatible);
        Assert.Equal("YAAT-only: 1 setting", chip.ChipText);
    }

    [Fact]
    public async Task YaatOnlyChip_SidecarOnlySettingsAtOpen_CountAsYaatOnly()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, """{"activeRunways": {"OAK": ["28R"]}, "studentLowestPosition": "TWR"}""");

        ScenarioYaatOnlyViewModel chip = editor.YaatOnly!;

        Assert.Equal(
            [("Active runways", "OAK"), (ScenarioGeneralViewModel.LowestPositionLabel, "TWR")],
            chip.Rows.Select(r => (r.Setting, r.Detail))
        );
        Assert.False(chip.IsCompatible);
        Assert.Equal("YAAT-only: 2 settings", chip.ChipText);
    }

    [Fact]
    public async Task YaatOnlyChip_NoSidecarOnlySettings_SaysCompatible()
    {
        ScenarioEditorViewModel editor = await OpenWithSidecar(OakPrimary, "{}");

        ScenarioYaatOnlyViewModel chip = editor.YaatOnly!;

        Assert.Empty(chip.Rows);
        Assert.True(chip.IsCompatible);
        Assert.Equal("ATCTrainer-compatible", chip.ChipText);
    }

    [Theory]
    [InlineData(true, false, false, ChangedOnDiskFiles.ScenarioFile)]
    [InlineData(false, true, false, ChangedOnDiskFiles.Sidecar)]
    [InlineData(true, true, false, ChangedOnDiskFiles.ScenarioFile | ChangedOnDiskFiles.Sidecar)]
    [InlineData(true, false, true, ChangedOnDiskFiles.ScenarioFile | ChangedOnDiskFiles.SidecarSaved)]
    public void ChangedFiles_SaysWhichFilesChanged_AndWhetherTheSidecarWasSaved(
        bool copyChanged,
        bool sidecarChanged,
        bool sidecarWritten,
        ChangedOnDiskFiles expected
    )
    {
        var refused = new ScenarioSaveResult(ScenarioSaveOutcome.ChangedOnDisk, "refused")
        {
            Changes = new ScenarioChangedOnDisk(copyChanged, "copy-stamp", sidecarChanged, "sidecar-stamp"),
            SidecarWritten = sidecarWritten,
        };

        Assert.Equal(expected, ScenarioEditorViewModel.ChangedFiles(refused));
    }
}
