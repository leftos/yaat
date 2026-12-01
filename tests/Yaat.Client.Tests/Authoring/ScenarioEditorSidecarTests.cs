using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor over a YAAT source checkout: an open reads the working copy merged with its scenario sidecar, a
/// save writes the YAAT-only parts to the sidecar and the rest to the copy, a discard reloads off the UI thread, and an
/// import kept under unsaved edits never reads as a change on disk at the next save.
/// </summary>
public sealed class ScenarioEditorSidecarTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;

    private readonly ScenarioEditorFixture _fx = new();

    private readonly string _checkout = Path.Combine(Path.GetTempPath(), "yaat-editor-sidecar-" + Guid.NewGuid().ToString("N"));

    public ScenarioEditorSidecarTests()
    {
        Directory.CreateDirectory(Path.Combine(_checkout, "src", "Yaat.Sim", "Data", "ARTCCs", Zoa, "Scenarios"));
        File.WriteAllText(Path.Combine(_checkout, "yaat.slnx"), "<Solution />");
    }

    private string SidecarPath(string id) => Path.Combine(_checkout, "src", "Yaat.Sim", "Data", "ARTCCs", Zoa, "Scenarios", id + ".json");

    public void Dispose()
    {
        _fx.Dispose();
        Directory.Delete(_checkout, recursive: true);
    }

    private async Task<(ScenarioBrowserViewModel Browser, ScenarioEditorViewModel Editor)> OpenOverCheckout(string id)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        editor.SidecarCheckoutFolder = () => _checkout;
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
        (_, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");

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
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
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
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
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
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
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
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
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
        (_, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
        Rename(editor, "Lima Two");
        string blocker = Path.Combine(_fx.Store.RootDirectory, "_backups", Zoa, "L1");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the backup folder goes");

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.StartsWith("Couldn't save:", editor.SaveMessage, StringComparison.Ordinal);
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
        (_, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");
        Rename(editor, "Lima Two");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        File.WriteAllText(path, ScenarioEditorFixture.ScenarioJson("L1", "Changed elsewhere"));

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal($"{path} changed on disk since it was opened; nothing was saved", editor.SaveMessage);
        Assert.True(editor.IsDirty);
        Assert.Equal("Changed elsewhere", CopyJson("L1")["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Open_UnreadableSidecar_ShowsTheStatusLine()
    {
        _fx.AddCopy("L1", "Lima");
        File.WriteAllText(SidecarPath("L1"), "{ not json");

        (_, ScenarioEditorViewModel editor) = await OpenOverCheckout("L1");

        Assert.StartsWith("Sidecar writing is off:", editor.SaveMessage, StringComparison.Ordinal);
        Assert.Contains(SidecarPath("L1"), editor.SaveMessage, StringComparison.Ordinal);
    }
}
