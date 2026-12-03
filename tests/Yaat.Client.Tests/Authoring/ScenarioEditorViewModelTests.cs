using System.Text.Json;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor's editor view model over a real store in a temp folder and a real browser: a working copy opens
/// on the browser's Open, Save writes it and re-reads the browser's rows, Undo and Redo re-read the General tab, and
/// leaving a copy with unsaved edits (another open, the window closing, an ARTCC switch) asks first, re-checking after
/// every await that the copy it asked about is still the one open. Prompts are faked (some pending on a
/// TaskCompletionSource) and the post queues, so each test runs the UI work when it chooses.
/// </summary>
public sealed class ScenarioEditorViewModelTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;
    private const string Zny = ScenarioEditorFixture.Zny;
    private const string Zla = "ZLA";

    private readonly ScenarioEditorFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task OpenRequested_OpensTheCopy_ShowsItsName_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        byte[] before = _fx.CopyBytes("L1");

        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        Assert.True(editor.IsOpen);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.OpenError);
        Assert.Equal(before, _fx.CopyBytes("L1"));
    }

    [Fact]
    public async Task CreateRouteComposerContext_WithNoCopyOpen_IsNull()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();

        Assert.Null(editor.CreateRouteComposerContext());
    }

    [Fact]
    public async Task CreateRouteComposerContext_OverAnOpenCopy_CarriesItsArtccAndListsThatArtccsMaps()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.ConfigBody = ConfigJson(("A", "Alpha", 2), ("B", "Brook", 7));
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        RouteComposerContext context = Assert.IsType<RouteComposerContext>(editor.CreateRouteComposerContext());
        Assert.Equal(Zoa, context.ArtccId);
        Assert.Equal(FixResolutionContext.None, context.Fixes);

        IReadOnlyList<RouteComposerMap> maps = await context.LoadMaps(CancellationToken.None);

        Assert.Equal(["Alpha", "Brook"], maps.Select(m => m.Name));
        Assert.NotEmpty(_fx.ConfigRequests);
        Assert.All(_fx.ConfigRequests, path => Assert.EndsWith("/artccs/ZOA", path, StringComparison.Ordinal));
    }

    // A ZOA config listing the given video maps, as data-api answers it.
    private static string ConfigJson(params (string Id, string Name, int StarsId)[] maps) =>
        JsonSerializer.Serialize(
            new ArtccConfigRoot
            {
                Id = Zoa,
                Facility = new FacilityConfig
                {
                    Id = Zoa,
                    Type = "Artcc",
                    Name = "Oakland ARTCC",
                },
                VideoMaps =
                [
                    .. maps.Select(m => new VideoMapConfig
                    {
                        Id = m.Id,
                        Name = m.Name,
                        StarsId = m.StarsId,
                    }),
                ],
            }
        );

    [Fact]
    public async Task OpenAnUnreadableCopy_SetsOpenError_OpensNothing_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        File.WriteAllText(path, "{ not json");

        await _fx.OpenThrough(browser, editor, "L1");

        Assert.False(editor.IsOpen);
        Assert.Null(editor.General);
        Assert.StartsWith("Couldn't open L1: ", editor.OpenError);
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    [Fact]
    public async Task CommitNameThenSave_WritesTheName_ReloadsTheBrowserRow_Clean()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        Rename(editor, "Lima Two");
        Assert.True(editor.IsDirty);
        Assert.True(editor.SaveCommand.CanExecute(null));
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Lima Two", Assert.Single(browser.LocalRows).Name);
        Assert.Equal("L1", browser.SelectedLocalRow?.Id);
        Assert.Equal(ScenarioBrowserTab.Local, browser.SelectedTab);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.False(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Undo_AfterANameCommit_RereadsTheName_RedoRestoresIt()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");

        Assert.Equal("Edit name", editor.UndoDescription);
        Assert.True(editor.UndoCommand.CanExecute(null));
        editor.UndoCommand.Execute(null);

        Assert.Equal("Lima", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Equal("Edit name", editor.RedoDescription);
        Assert.True(editor.RedoCommand.CanExecute(null));
        editor.RedoCommand.Execute(null);

        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task SaveWithNoEdits_IsDisabled_FileUnchanged()
    {
        _fx.AddCopy("L1", "Lima");
        byte[] before = _fx.CopyBytes("L1");
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        Assert.False(editor.SaveCommand.CanExecute(null));
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal(before, _fx.CopyBytes("L1"));
    }

    [Fact]
    public async Task OpenAnotherWhileDirty_Cancel_KeepsTheFirstOpen()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);

        await _fx.OpenThrough(browser, editor, "L2");

        Assert.Equal(["Lima Two"], _fx.Prompts.UnsavedAsked);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task OpenAnotherWhileDirty_Discard_OpensTheSecond_FirstFileUnchanged()
    {
        byte[] first = [];
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers(() => first = _fx.CopyBytes("L1"));
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);

        await _fx.OpenThrough(browser, editor, "L2");

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("Mike", editor.General?.Name);
        Assert.Equal(first, _fx.CopyBytes("L1"));
    }

    [Fact]
    public async Task OpenAnotherWhileDirty_Save_WritesTheFirst_ThenOpensTheSecond_SelectionStaysOnTheSecond()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);

        await _fx.OpenThrough(browser, editor, "L2");

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.False(editor.IsDirty);
        Assert.Equal("L2", browser.SelectedLocalRow?.Id);
        Assert.Contains(browser.LocalRows, r => r.Name == "Lima Two");
    }

    [Fact]
    public async Task OpenRace_SaveAtThePrompt_ANewerOpenDuringTheReload_Wins()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedChangesChoice>();
        _fx.Prompts.Ask = () => answer.Task;

        await _fx.StartOpen(browser, "L2");
        Task openL2 = editor.OpenTask;
        Assert.False(openL2.IsCompleted);
        _fx.Prompts.Ask = null;
        answer.SetResult(UnsavedChangesChoice.Save);
        Assert.False(openL2.IsCompleted);
        Task openL3 = editor.OpenAsync(Zoa, "L3");
        await _fx.Ui.Run(openL2);
        await _fx.Ui.Run(openL3);

        Assert.Equal("L3", editor.Session?.ScenarioId);
        Assert.Equal("November", editor.General?.Name);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task ReopeningTheOpenCopy_DoesNotAsk_KeepsItsEdits()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();

        await _fx.OpenThrough(browser, editor, "L1");

        Assert.Empty(_fx.Prompts.UnsavedAsked);
        Assert.True(editor.IsDirty);
        Assert.Equal("Lima Two", editor.General?.Name);
    }

    [Theory]
    [InlineData(UnsavedAndUnexportedChoice.SaveAndLeave, true, true)]
    [InlineData(UnsavedAndUnexportedChoice.DiscardAndLeave, true, true)]
    [InlineData(UnsavedAndUnexportedChoice.Cancel, false, true)]
    [InlineData(UnsavedAndUnexportedChoice.SaveAndLeave, true, false)]
    [InlineData(UnsavedAndUnexportedChoice.DiscardAndLeave, true, false)]
    [InlineData(UnsavedAndUnexportedChoice.Cancel, false, false)]
    public async Task CanCloseAndCanSwitch_WhileDirty_FollowThePrompt(UnsavedAndUnexportedChoice choice, bool expected, bool closing)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        _fx.Prompts.CombinedAnswers.Enqueue(choice);

        bool left = await LeaveThroughTheGuardAsync(browser, closing);

        Assert.Equal(expected, left);
        Assert.Equal("Lima Two", Assert.Single(_fx.Prompts.CombinedAsked).OpenName);
        Assert.Equal(closing ? UnexportedChangesContext.Close : UnexportedChangesContext.SwitchArtcc, Assert.Single(_fx.Prompts.CombinedContexts));
        Assert.Empty(_fx.Prompts.UnsavedAsked);
        Assert.Equal(choice == UnsavedAndUnexportedChoice.SaveAndLeave ? "Lima Two" : "Lima", _fx.CopyJsonString("L1", "name"));
        Assert.Equal(choice != UnsavedAndUnexportedChoice.DiscardAndLeave, editor.IsOpen);
    }

    [Fact]
    public async Task CanCloseAndCanSwitch_NotDirty_TrueWithoutAsking()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditorOn("L1");

        Assert.True(await browser.CanCloseAsync());
        Assert.True(await browser.CanSwitchArtccAsync());
        Assert.Empty(_fx.Prompts.UnsavedAsked);
    }

    [Fact]
    public async Task APromptThatThrows_AnswersCancel()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.AskCombined = () => Task.FromException<UnsavedAndUnexportedChoice>(new InvalidOperationException("the box failed"));

        Assert.False(await browser.CanCloseAsync());

        Assert.True(editor.IsOpen);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task ARefusedSaveAtThePrompt_KeepsTheCopyOpen_WithTheSaveMessage()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _ = editor.Session!.Edit("Edit name", s => s.Name = "");
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);

        Assert.False(await browser.CanCloseAsync());

        Assert.True(editor.IsOpen);
        Assert.False(string.IsNullOrEmpty(editor.SaveMessage));
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task ArtccSwitch_APendingPrompt_SwitchesOnceDiscardIsAnswered()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        _fx.Prompts.AskCombined = () => answer.Task;

        browser.SelectedArtcc = Zny;
        Task switching = browser.ArtccSwitch;
        Assert.False(switching.IsCompleted);
        Assert.Equal(Zoa, browser.SelectedArtcc);
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        await _fx.Ui.Run(switching);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Equal(Zny, browser.SelectedArtcc);
        Assert.False(editor.IsOpen);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArtccSwitch_ARefusingGuard_SnapsTheSelectorBack(bool pending)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        string? lastPick = _fx.Preferences.ScenarioEditorLastArtcc;
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        if (pending)
        {
            _fx.Prompts.AskCombined = () => answer.Task;
        }
        else
        {
            _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);
        }

        int snaps = 0;
        browser.PropertyChanged += (_, e) => snaps += (e.PropertyName == nameof(ScenarioBrowserViewModel.SelectedArtcc)) ? 1 : 0;
        browser.SelectedArtcc = Zny;
        answer.SetResult(UnsavedAndUnexportedChoice.Cancel);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal(1, snaps);
        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Equal(lastPick, _fx.Preferences.ScenarioEditorLastArtcc);
        Assert.True(editor.IsDirty);
        Assert.Single(_fx.Prompts.CombinedAsked);
    }

    [Fact]
    public async Task DeletingTheOpenCopy_ClosesTheSession_NoPrompt_FileNotRecreated()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        _fx.Prompts.ConfirmDelete = true;

        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));

        Assert.False(editor.IsOpen);
        Assert.Null(editor.General);
        Assert.False(editor.IsDirty);
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Empty(_fx.Prompts.UnsavedAsked);
        Assert.False(File.Exists(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
        Assert.True(await browser.CanCloseAsync());
    }

    [Fact]
    public async Task DeletingAnotherCopy_LeavesTheOpenOne()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.ConfirmDelete = true;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L2");

        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));

        Assert.False(File.Exists(_fx.Store.GetWorkingCopyPath(Zoa, "L2")));
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.True(editor.IsDirty);
        Assert.Empty(_fx.Prompts.UnsavedAsked);
    }

    [Fact]
    public async Task ImportKeepingTheId_OverTheCleanOpenCopy_ReloadsIt_WithoutAsking()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        ImportOver("L1", "Lima Imported");

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Empty(_fx.Prompts.ReplaceAsked);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task ImportKeepingTheId_OverTheDirtyOpenCopy_Replace_ReloadsTheImport()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.ConfirmReplace = true;
        ImportOver("L1", "Lima Imported");

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Equal(["Lima Two"], _fx.Prompts.ReplaceAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Lima Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task ImportKeepingTheId_OverTheDirtyOpenCopy_Cancel_KeepsTheEdits_SkipsOnlyThatFile()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        _fx.Prompts.ConfirmReplace = false;
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles =
        [
            _fx.WriteImportFile("l1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported")),
            _fx.WriteImportFile("l2.json", ScenarioEditorFixture.ScenarioJson("L2", "Mike Imported")),
        ];

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Equal(["Lima Two"], _fx.Prompts.ReplaceAsked);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Mike Imported", _fx.CopyJsonString("L2", "name"));
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task ImportOverTheCleanOpenCopy_AnEditAfterTheGuardAnswered_IsKept_SaveAsksFirst()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        ImportOver("L1", "Lima Imported");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Two");
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Empty(_fx.Prompts.ReplaceAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);

        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.Equal(["Lima Two"], _fx.Prompts.UnsavedAsked);

        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task ImportOverACopyOpenedAndEditedAfterTheGuardAnswered_IsKept_DiscardAtSaveReloadsTheImport()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L2");
        ImportOver("L1", "Lima Imported");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            await editor.OpenAsync(Zoa, "L1");
            Rename(editor, "Lima Two");
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));

        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal("Lima Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Dispose_UnhooksTheBrowser_AndGivesBackItsUnsavedCopy()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();

        editor.Dispose();

        Assert.False(editor.IsOpen);
        Assert.True(await browser.CanCloseAsync());
        await _fx.OpenThrough(browser, editor, "L2");
        Assert.False(editor.IsOpen);
        Assert.Empty(_fx.Prompts.UnsavedAsked);
    }

    [Fact]
    public async Task Dispose_LeavesAnUnsavedCopyThatIsNotItsOwn()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        Func<UnsavedOpenCopy?> other = () => null;
        browser.UnsavedCopy = other;

        editor.Dispose();

        Assert.Same(other, browser.UnsavedCopy);
    }

    // One file to import that keeps the id of a working copy, its clash answered Keep id.
    private void ImportOver(string id, string name)
    {
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile(id + ".json", ScenarioEditorFixture.ScenarioJson(id, name))];
    }

    [Fact]
    public async Task Open_ReadsOffTheUiThread_AndBuildsTheViewModelsOnIt()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        using var read = new HeldStep();
        editor.ReadSession = (store, artcc, id) =>
        {
            read.Hold();
            return ScenarioEditSession.Open(store, artcc, id);
        };

        await _fx.StartOpen(browser, "L1");
        int readThread = await read.Entered;

        Assert.NotEqual(Environment.CurrentManagedThreadId, readThread);
        Assert.False(editor.OpenTask.IsCompleted);
        Assert.Null(editor.Session);
        read.Release();
        await _fx.Ui.WaitForPending(1);
        Assert.Null(editor.Session);
        Assert.Null(editor.General);
        await _fx.Ui.Run(editor.OpenTask);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.NotNull(editor.Aircraft);
        Assert.NotNull(editor.Validation);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Open_SupersededByASecondOpen_OnlyTheSecondOpens_NoOpenError()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        using var read = new HeldStep();
        editor.ReadSession = (store, artcc, id) =>
        {
            if (id == "L1")
            {
                read.Hold();
            }

            return ScenarioEditSession.Open(store, artcc, id);
        };

        await _fx.StartOpen(browser, "L1");
        Task first = editor.OpenTask;
        _ = await read.Entered;
        await _fx.OpenThrough(browser, editor, "L2");
        Assert.Equal("L2", editor.Session?.ScenarioId);
        read.Release();
        await _fx.Ui.Run(first);

        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("Mike", editor.General?.Name);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Open_MissingFile_SetsOpenError_AndOpensNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        File.Delete(_fx.Store.GetWorkingCopyPath(Zoa, "L1"));

        await _fx.OpenThrough(browser, editor, "L1");

        Assert.False(editor.IsOpen);
        Assert.Null(editor.General);
        Assert.StartsWith("Couldn't open L1: ", editor.OpenError);
    }

    [Fact]
    public async Task Save_WritesOffTheUiThread_AndShowsSavingUntilTheWriteEnds()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        int writeThread = await write.Entered;

        Assert.NotEqual(Environment.CurrentManagedThreadId, writeThread);
        Assert.Equal("Saving…", editor.SaveMessage);
        Assert.Equal(ScenarioEditorViewModel.SavingText, editor.SaveMessage);
        Assert.True(editor.IsSaving);
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.True(editor.IsDirty);
        write.Release();
        await _fx.Ui.Run(save);

        Assert.False(editor.IsSaving);
        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_EditDuringTheWrite_StaysDirty_FileHoldsTheSnapshot_NextSaveWritesTheEdit()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Rename(editor, "Lima Three");
        write.Release();
        await _fx.Ui.Run(save);

        Assert.True(editor.IsDirty);
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Three", _fx.CopyJsonString("L1", "name"));
        Assert.Equal(2, write.Calls);
    }

    [Fact]
    public async Task Save_SecondSaveWhileOneIsInFlight_WritesOnce_AndBothReturnTheOutcome()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        UnsavedOpenCopy open = Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy());
        Task<LeaveStep> second = open.SaveAsync();
        Assert.False(second.IsCompleted);
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(second);

        Assert.Equal(LeaveStep.Left, await second);
        Assert.Equal(1, write.Calls);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    // An edit made while a save is written is not in that save, so a second save joining it writes again once it
    // ended, and answers true only then, with the file holding the newer edit.
    [Fact]
    public async Task Save_EditDuringTheWrite_ASecondSaveJoiningIt_WritesAgain_AndTheFileHoldsTheEdit()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Rename(editor, "Lima Three");
        Task<LeaveStep> second = Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy()).SaveAsync();
        Assert.False(second.IsCompleted);
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(second);

        Assert.Equal(LeaveStep.Left, await second);
        Assert.Equal(2, write.Calls);
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Three", _fx.CopyJsonString("L1", "name"));
    }

    // A save that throws what is not a write failure is reported by the caller that started it; a caller that joined
    // it gets false, with no exception.
    [Fact]
    public async Task Save_TheJoinedSaveThrows_TheJoinerGetsFalse_TheStarterGetsTheException()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Failure = new InvalidOperationException("not a write failure");
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Task<LeaveStep> second = Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy()).SaveAsync();
        Assert.False(second.IsCompleted);
        write.Release();
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.Ui.Run(save));
        await _fx.Ui.Run(second);

        Assert.Equal(LeaveStep.Stayed, await second);
        Assert.Equal(1, write.Calls);
        Assert.True(editor.IsDirty);
    }

    // A save joined by the export's Save that ends after its session closed, refused for the file changed on disk,
    // answers false to the export.
    [Fact]
    public async Task Save_TheJoinedSaveIsRefusedAfterItsSessionClosed_TheJoinerGetsFalse()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");
        UnsavedOpenCopy open = Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy());
        var answer = new TaskCompletionSource<UnsavedChangesChoice>();
        _fx.Prompts.Ask = () => answer.Task;
        Task<bool> export = Task.FromResult(true);
        _fx.Ui.OnContext(() => export = editor.PrepareForExportAsync(Zoa, "L1"));
        Assert.Single(_fx.Prompts.UnsavedAsked);

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, "L1"), ScenarioEditorFixture.ScenarioJson("L1", "Lima Outside"));
        answer.SetResult(UnsavedChangesChoice.Save);
        _fx.Ui.Drain();
        Assert.False(export.IsCompleted);
        Assert.Equal(LeaveStep.Left, open.Discard());
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(export);

        Assert.False(await export);
        Assert.False(editor.IsOpen);
        Assert.Equal(1, write.Calls);
        Assert.Equal("Lima Outside", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_CloseWhileWriting_TheLeavePromptWaitsForTheSave_ThenSeesItClean()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Task<bool> close = browser.CanCloseAsync();
        Assert.False(close.IsCompleted);
        Assert.Empty(_fx.Prompts.CombinedAsked);
        write.Release();
        await _fx.Ui.Run(close);
        await _fx.Ui.Run(save);

        Assert.True(await close);
        Assert.Empty(_fx.Prompts.CombinedAsked);
        Assert.Empty(_fx.Prompts.UnsavedAsked);
        Assert.Equal(1, write.Calls);
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_DiscardOrOpenAnotherWhileWriting_NoSaveMessageOnTheNewSession()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using (HeldStep write = HoldWrites(editor))
        {
            write.Failure = new IOException("disk full");
            Rename(editor, "Lima Two");
            Task save = editor.SaveCommand.ExecuteAsync(null);
            _ = await write.Entered;
            Assert.Equal(LeaveStep.Left, Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy()).Discard());
            write.Release();
            await _fx.Ui.Run(save);

            Assert.False(editor.IsOpen);
            Assert.False(editor.IsSaving);
            Assert.Null(editor.SaveMessage);
        }

        await _fx.OpenThrough(browser, editor, "L1");
        using HeldStep second = HoldWrites(editor);
        second.Failure = new IOException("disk full");
        Rename(editor, "Lima Two");
        Task again = editor.SaveCommand.ExecuteAsync(null);
        _ = await second.Entered;
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        await _fx.StartOpen(browser, "L2");
        Assert.False(editor.OpenTask.IsCompleted);
        second.Release();
        await _fx.Ui.Run(again);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Null(editor.SaveMessage);
        Assert.False(editor.IsSaving);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_WriteFails_ShowsCouldntSave_AndStaysDirty()
    {
        _fx.AddCopy("L1", "Lima");
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Failure = new IOException("disk full");
        write.Release();
        Rename(editor, "Lima Two");

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal("Couldn't save: disk full", editor.SaveMessage);
        Assert.True(editor.IsDirty);
        Assert.False(editor.IsSaving);
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task TestInRoom_AfterSaveAndGo_ReadsTheNewText()
    {
        _fx.AddCopy("L1", "Lima");
        var loaded = new List<string>();
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorWith(
            s =>
                s with
                {
                    CanLoadInRoom = () => true,
                    LoadInRoom = (json, _, _, _) =>
                    {
                        loaded.Add(json);
                        return Task.CompletedTask;
                    },
                },
            s => s
        );
        await _fx.OpenThrough(browser, editor, "L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);

        Task test = browser.TestInRoomCommand.ExecuteAsync(null);
        await _fx.Ui.Run(write.Entered);
        Assert.Empty(loaded);
        write.Release();
        await _fx.Ui.Run(test);

        string json = Assert.Single(loaded);
        Assert.Equal("Lima Two", JsonDocument.Parse(json).RootElement.GetProperty("name").GetString());
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Open_EditDuringTheRead_AsksAgainBeforeClosing()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Open_EditDuringTheRead_Declined_KeepsTheEditAndDropsTheOpen()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
        Assert.Null(editor.OpenError);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Open_ClickOnTheOpenCopyWhileAnotherReads_KeepsTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");

        await _fx.StartOpen(browser, "L2");
        Task second = editor.OpenTask;
        _ = await read.Entered;
        await _fx.OpenThrough(browser, editor, "L1");
        read.Release();
        await _fx.Ui.Run(second);

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Save_CompletingAfterAnotherCopyOpened_DoesNotSelectTheOldRow()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");

        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Assert.Equal(LeaveStep.Left, Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy()).Discard());
        await _fx.StartOpen(browser, "L2");
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("L2", browser.SelectedLocalRow?.Id);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_ImportReplacesTheFileDuringTheWrite_KeepsTheReplacedWarning()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        Task save = Task.CompletedTask;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Two");
            save = editor.SaveCommand.ExecuteAsync(null);
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        write.Release();
        await _fx.Ui.Run(save);

        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        Assert.True(editor.IsDirty);
        Assert.False(editor.IsSaving);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal(0, write.Calls);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Open_EditDuringTheLeaveSaveWrite_AsksAgain()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);

        await _fx.StartOpen(browser, "L2");
        _ = await write.Entered;
        Rename(editor, "Lima Three");
        write.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, _fx.Prompts.UnsavedAsked.Count);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L2", editor.Session?.ScenarioId);
    }

    [Fact]
    public async Task Save_StartedWhileAnImportIsPending_WaitsForTheReplace_ThenAsks()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Release();
        Rename(editor, "Lima Two");
        _fx.Prompts.ConfirmReplace = true;
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        Task save = Task.CompletedTask;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Three");
            save = editor.SaveCommand.ExecuteAsync(null);
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(save);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal(0, write.Calls);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Delete_OpenCopyWhileSaving_WaitsForTheSave_AndTheFileStaysDeleted()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");
        using HeldStep write = HoldWrites(editor);
        Rename(editor, "Lima Two");
        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        var asked = new TaskCompletionSource();
        Func<Task> settled = browser.SaveSettled;
        browser.SaveSettled = () =>
        {
            asked.TrySetResult();
            return settled();
        };
        _fx.Prompts.ConfirmDelete = true;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        Task delete = browser.DeleteCommand.ExecuteAsync(null);
        await _fx.Ui.Run(Task.WhenAny(delete, asked.Task));
        Assert.True(asked.Task.IsCompleted);
        Assert.False(delete.IsCompleted);
        Assert.True(File.Exists(path));
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(delete);

        Assert.False(File.Exists(path));
        Assert.False(editor.IsOpen);
    }

    [Fact]
    public async Task Dispose_WithASaveHeldBehindAnImport_WritesNothing()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Release();
        Rename(editor, "Lima Two");
        _fx.Prompts.ConfirmReplace = true;
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        Task save = Task.CompletedTask;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Three");
            save = editor.SaveCommand.ExecuteAsync(null);
            editor.Dispose();
            return replace;
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(save);

        Assert.Equal(0, write.Calls);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Save_StartedDuringAHeldMergeWrite_WaitsForTheMerge()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Release();
        ImportOver("L1", "Lima Merged");
        string? onDiskAtTheReplace = null;
        browser.WorkingCopyReplaced += (_, _) => onDiskAtTheReplace = _fx.CopyJsonString("L1", "name");
        Task save = Task.CompletedTask;
        bool savedBeforeTheWrite = true;
        int callsBeforeTheWrite = -1;
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Two");
            save = editor.SaveCommand.ExecuteAsync(null);
            savedBeforeTheWrite = save.IsCompleted;
            callsBeforeTheWrite = write.Calls;
            return replace;
        };
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.False(savedBeforeTheWrite);
        Assert.Equal(0, callsBeforeTheWrite);
        Assert.Equal("Lima Merged", onDiskAtTheReplace);
        await _fx.Ui.Run(save);

        Assert.Equal(1, write.Calls);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel)]
    [InlineData(UnsavedChangesChoice.Save)]
    [InlineData(UnsavedChangesChoice.Discard)]
    public async Task Open_LeaveSaveHeldBehindAnImport_AsksBeforeOverwriting(UnsavedChangesChoice overwrite)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(overwrite);
        Task open = Task.CompletedTask;
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => open = StartOpenFromThePost(browser, "L2"));

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(open);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, _fx.Prompts.UnsavedAsked.Count);
        Assert.Null(editor.OpenError);
        if (overwrite == UnsavedChangesChoice.Save)
        {
            Assert.Equal("Lima Three", _fx.CopyJsonString("L1", "name"));
            Assert.Equal("L2", editor.Session?.ScenarioId);
            return;
        }

        if (overwrite == UnsavedChangesChoice.Discard)
        {
            Assert.Equal(0, write.Calls);
            Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
            Assert.Equal("L2", editor.Session?.ScenarioId);
            return;
        }

        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    // Cancel in the overwrite question keeps the edit over the import and stops the close; Discard reloads the import, and
    // the close goes on over the clean copy (the open's rule).
    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel)]
    [InlineData(UnsavedChangesChoice.Discard)]
    public async Task CanClose_SaveAndLeaveHeldBehindAnImport_AsksBeforeOverwriting(UnsavedChangesChoice overwrite)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);
        _fx.Prompts.Answers.Enqueue(overwrite);
        Task<bool> close = Task.FromResult(true);
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => close = browser.CanCloseAsync());

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(close);

        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        if (overwrite == UnsavedChangesChoice.Discard)
        {
            Assert.True(await close);
            AssertImportReloaded(editor, write, "Lima Imported");
            return;
        }

        Assert.False(await close);
        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    // Cancel in the overwrite question keeps the edit over the import and stays on the ARTCC; Discard reloads the import,
    // and the switch goes on.
    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel)]
    [InlineData(UnsavedChangesChoice.Discard)]
    public async Task SwitchArtcc_SaveAndLeaveHeldBehindAnImport_AsksBeforeOverwriting(UnsavedChangesChoice overwrite)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);
        _fx.Prompts.Answers.Enqueue(overwrite);
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => browser.SelectedArtcc = Zny);

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        if (overwrite == UnsavedChangesChoice.Discard)
        {
            Assert.Equal(Zny, browser.SelectedArtcc);
            AssertImportReloaded(editor, write, "Lima Imported");
            return;
        }

        Assert.Equal(Zoa, browser.SelectedArtcc);
        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    [Fact]
    public async Task Export_SaveHeldBehindAnImport_AsksBeforeOverwriting()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        Task<bool> export = Task.FromResult(true);
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => export = editor.PrepareForExportAsync(Zoa, "L1"));

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(export);

        Assert.False(await export);
        Assert.Equal([UnsavedChangesContext.Export, UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    [Fact]
    public async Task ExportSave_DiscardInTheOverwriteQuestion_ReloadsAndCancels()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        Task<bool> export = Task.FromResult(true);
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => export = editor.PrepareForExportAsync(Zoa, "L1"));

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(export);

        Assert.False(await export);
        Assert.Equal([UnsavedChangesContext.Export, UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
        AssertImportReloaded(editor, write, "Lima Imported");
    }

    // A save whose completion the UI post refuses fails, and leaves no save in flight behind it: the next open asks its
    // leave question instead of waiting forever on a save that ended.
    [Fact]
    public async Task Save_PostingTheCompletionThrows_ClearsTheSaveAndTheLeaveAsks()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        using (_fx.Ui.RefusePosts())
        {
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null)));
        }

        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);

        var leave = Task.Run(
            async () =>
            {
                await _fx.Ui.Run(StartOpenFromThePost(browser, "L2"));
                await _fx.Ui.Run(editor.OpenTask);
            },
            TestContext.Current.CancellationToken
        );
        var guard = Task.Delay(QueuedPost.Limit, TestContext.Current.CancellationToken);
        Assert.True(leave == await Task.WhenAny(leave, guard), "Hung: the open never asked its leave question.");
        await leave;

        Assert.Equal(1, write.Calls);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.False(editor.IsSaving);
        Assert.Equal("L1", editor.Session?.ScenarioId);
    }

    // A refusal armed for the save meets its completion even when another post comes first: here a post made during the
    // write, after the refusal is armed and before the completion, as a live check finishing then does.
    [Fact]
    public async Task Save_RefusedCompletion_IsTheSavesEvenWhenAnotherPostComesFirst()
    {
        (_, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        Exception? otherPost = null;
        editor.WriteSession = (session, ticket) =>
        {
            otherPost = Record.Exception(() => _fx.Ui.Post(() => { }));
            session.WriteSave(ticket);
        };
        using (_fx.Ui.RefusePosts())
        {
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null)));
        }

        Assert.IsType<InvalidOperationException>(otherPost);
        Assert.False(editor.IsSaving);
    }

    [Fact]
    public async Task MergeGuard_SaveHeldBehindAnImport_AsksBeforeOverwriting()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        Task<bool> merge = Task.FromResult(true);
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three", () => merge = editor.PrepareForMergeAsync(Zoa, "L1"));

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(merge);

        Assert.False(await merge);
        Assert.Equal([UnsavedChangesContext.Merge, UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
        Assert.Empty(_fx.Prompts.MergeRequests);
        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    [Fact]
    public async Task Open_LeaveSaveOverAStandingImportWarning_AsksBeforeOverwriting()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three");
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);

        await _fx.StartOpen(browser, "L2");
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, _fx.Prompts.UnsavedAsked.Count);
        Assert.Null(editor.OpenError);
        AssertKeptOverTheImport(editor, write, "Lima Imported", "Lima Three");
    }

    [Fact]
    public async Task Save_ImportLandingWhileTheOverwriteQuestionIsOpen_AsksAgain()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        ImportOverL1ThenEdit(browser, editor, "Lima Imported", "Lima Three");
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        var first = new TaskCompletionSource<UnsavedChangesChoice>();
        _fx.Prompts.Ask = () => (_fx.Prompts.UnsavedAsked.Count == 1) ? first.Task : Task.FromResult(UnsavedChangesChoice.Cancel);

        Task save = editor.SaveCommand.ExecuteAsync(null);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        browser.ReplaceGuard = guard;
        ImportOverL1ThenEdit(browser, editor, "Lima Imported Two", "Lima Four");
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        first.SetResult(UnsavedChangesChoice.Save);
        await _fx.Ui.Run(save);

        Assert.Equal(2, _fx.Prompts.UnsavedAsked.Count);
        Assert.All(_fx.Prompts.UnsavedContexts, context => Assert.Equal(UnsavedChangesContext.OverwriteImport, context));
        AssertKeptOverTheImport(editor, write, "Lima Imported Two", "Lima Four");
    }

    [Fact]
    public async Task Save_TwoSavesHeldBehindOneImport_AskOnceAndWriteOnce()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        var answer = new TaskCompletionSource<UnsavedChangesChoice>();
        _fx.Prompts.Ask = () => answer.Task;
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);
        Task save = Task.CompletedTask;
        Task<bool> close = Task.FromResult(false);
        ImportOverL1ThenEdit(
            browser,
            editor,
            "Lima Imported",
            "Lima Three",
            () =>
                _fx.Ui.OnContext(() =>
                {
                    save = editor.SaveCommand.ExecuteAsync(null);
                    close = browser.CanCloseAsync();
                })
        );

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.False(editor.IsSaving);
        Assert.Equal(0, write.Calls);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        answer.SetResult(UnsavedChangesChoice.Save);
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(close);

        Assert.True(await close);
        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal(1, write.Calls);
        Assert.Equal("Lima Three", _fx.CopyJsonString("L1", "name"));
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Replace_MarkOnAnotherCopy_KeepsTheFirstHeld()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor, HeldStep write) = await L1RenamedWithWritesReleased();
        using (write)
        {
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            Task save = editor.SaveCommand.ExecuteAsync(null);
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L2"));
            AssertSaveHeld(editor, save, write);
            browser.ReplaceEnded(Zoa, "L2");
            AssertSaveHeld(editor, save, write);
            browser.ReplaceEnded(Zoa, "L1");
            await _fx.Ui.Run(save);

            Assert.Equal(1, write.Calls);
            Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        }
    }

    [Fact]
    public async Task Replace_SecondMarkOnTheSameCopy_HoldsUntilBothEnd()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor, HeldStep write) = await L1RenamedWithWritesReleased();
        using (write)
        {
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            Task save = editor.SaveCommand.ExecuteAsync(null);
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            AssertSaveHeld(editor, save, write);
            browser.ReplaceEnded(Zoa, "L1");
            AssertSaveHeld(editor, save, write);
            browser.ReplaceEnded(Zoa, "L1");
            await _fx.Ui.Run(save);

            Assert.Equal(1, write.Calls);
            Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        }
    }

    [Theory]
    [InlineData(ImportIdChoice.NewId)]
    [InlineData(ImportIdChoice.KeepId)]
    public async Task Replace_ImportOfTheSameIdNeverEndsAMergesMark(ImportIdChoice choice)
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor, HeldStep write) = await L1RenamedWithWritesReleased();
        using (write)
        {
            _fx.Prompts.ConfirmReplace = false;
            _fx.Prompts.ImportChoice = choice;
            _fx.Prompts.ImportFiles = [_fx.WriteImportFile("L1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            Task save = editor.SaveCommand.ExecuteAsync(null);

            await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
            AssertSaveHeld(editor, save, write);
            Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
            browser.ReplaceEnded(Zoa, "L1");
            await _fx.Ui.Run(save);

            Assert.Equal(1, write.Calls);
            Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        }
    }

    [Fact]
    public async Task Dispose_WithSavesHeldBehindTwoMarks_WritesNothing()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor, HeldStep write) = await L1RenamedWithWritesReleased();
        using (write)
        {
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            Task save = editor.SaveCommand.ExecuteAsync(null);
            await _fx.Ui.Run(browser.ReplaceStarting(Zoa, "L1"));
            Task<LeaveStep> leave = Assert.IsType<UnsavedOpenCopy>(browser.UnsavedCopy()).SaveAsync();
            AssertSaveHeld(editor, save, write);

            editor.Dispose();
            await _fx.Ui.Run(save);
            await _fx.Ui.Run(leave);

            Assert.Equal(LeaveStep.Stayed, await leave);
            Assert.Equal(0, write.Calls);
            Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
        }
    }

    [Fact]
    public async Task Open_ImportReloadsTheOpenCopyDuringAnotherCopysRead_TheOpenApplies()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");
        ImportOver("L1", "Lima Imported");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal("Lima Imported", editor.General?.Name);
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.True(editor.OpenTask.IsCompleted);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("Mike", editor.General?.Name);
        Assert.Null(editor.OpenError);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Open_OpenCopyReloadedDuringTheLeaveQuestion_ReJudgesAndOpens()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        write.Release();
        var leave = new TaskCompletionSource<UnsavedChangesChoice>();
        _fx.Prompts.Ask = () => leave.Task;
        _fx.Prompts.ConfirmReplace = true;
        ImportOver("L1", "Lima Imported");

        await _fx.StartOpen(browser, "L2");
        Assert.Single(_fx.Prompts.UnsavedAsked);
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal("Lima Imported", editor.General?.Name);
        leave.SetResult(UnsavedChangesChoice.Save);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal(0, write.Calls);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Null(editor.OpenError);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel)]
    [InlineData(UnsavedChangesChoice.Discard)]
    public async Task Open_UndoDuringTheSaveWriteWhileAnotherCopyReads_AsksBeforeClosing(UnsavedChangesChoice leave)
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");
        using HeldStep write = HoldWrites(editor);
        _fx.Prompts.Answers.Enqueue(leave);

        await StartOpenOnContext(browser, "L2");
        _ = await read.Entered;
        Rename(editor, "Lima Two");
        Task save = Task.CompletedTask;
        _fx.Ui.OnContext(() => save = editor.SaveCommand.ExecuteAsync(null));
        _ = await write.Entered;
        editor.UndoCommand.Execute(null);
        Assert.False(editor.IsDirty);
        Assert.True(editor.IsSaving);
        int posted = _fx.Ui.ContextPosts;
        read.Release();
        await _fx.Ui.WaitForContextPosts(posted + 1);
        _fx.Ui.Drain();

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.False(editor.OpenTask.IsCompleted);
        Assert.Empty(_fx.Prompts.UnsavedAsked);
        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Null(editor.OpenError);
        if (leave == UnsavedChangesChoice.Discard)
        {
            Assert.Equal("L2", editor.Session?.ScenarioId);
            return;
        }

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima", editor.General?.Name);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Open_ImportReplacesTheCopyBeingRead_OpensTheImportedText()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldAfterReadOf(editor, "L2");
        ImportOver("L2", "Mike Imported");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal("Mike Imported", _fx.CopyJsonString("L2", "name"));
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, read.Calls);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("Mike Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Open_AppliedBeforeTheImportOfItsCopyLands_ReloadsTheImport()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldAfterReadOf(editor, "L2");
        ImportOver("L2", "Mike Imported");
        Task applied = AppliedOn(editor, "L2");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            read.Release();
            await applied;
            return replace;
        };

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, read.Calls);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("Mike Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Open_AppliedBeforeTheImport_EditedBeforeItLands_KeepsTheEditWithTheWarning()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldAfterReadOf(editor, "L2");
        ImportOver("L2", "Mike Imported");
        Task applied = AppliedOn(editor, "L2");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            read.Release();
            await applied;
            Rename(editor, "Mike Two");
            return replace;
        };

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal("Mike Two", editor.General?.Name);
        Assert.True(editor.IsDirty);
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);

        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal("Mike Imported", _fx.CopyJsonString("L2", "name"));
        Assert.Equal([UnsavedChangesContext.OverwriteImport], _fx.Prompts.UnsavedContexts);
    }

    [Fact]
    public async Task Replace_SecondImportOverAKeptCopyUndoneToClean_ReloadsIt()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        _fx.Prompts.ConfirmReplace = true;
        ImportOver("L1", "Lima Imported");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, "Lima Two");
            return replace;
        };
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);

        ImportOver("L1", "Lima Second");
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            editor.UndoCommand.Execute(null);
            return replace;
        };
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Equal("Lima Second", editor.General?.Name);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.SaveMessage);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task Replace_CleanOpenCopyWhoseImportCannotBeRead_SetsOpenError()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldAfterReadThenFail(editor, "L2", new IOException("the import cannot be read"));
        ImportOver("L2", "Mike Imported");
        Task applied = AppliedOn(editor, "L2");
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            read.Release();
            await applied;
            return replace;
        };

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(1, read.Calls);
        Assert.StartsWith("Couldn't open L2: ", editor.OpenError);
        Assert.False(editor.IsOpen);
        Assert.Null(editor.General);
    }

    [Fact]
    public async Task Export_SaveDuringThePathPick_TheRowStaysUnexported()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        string target = Path.Combine(Path.GetTempPath(), "yaat-export-" + Guid.NewGuid().ToString("N") + ".json");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskExportPath = () =>
        {
            asked.TrySetResult();
            return picked.Task;
        };
        try
        {
            Task export = browser.ExportJsonCommand.ExecuteAsync(null);
            await _fx.Ui.Run(asked.Task);

            Rename(editor, "Lima Three");
            await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));
            picked.SetResult(target);
            await _fx.Ui.Run(export);

            Assert.True(File.Exists(target));
            Assert.True(browser.LocalRows.Single(r => r.Id == "L1").HasUnexportedChanges);
            WorkingCopyEntry copy = Assert.Single(_fx.Store.Load(Zoa).WorkingCopies);
            Assert.NotNull(copy.LastExport);
            Assert.Empty(browser.Notices);
            using var exported = JsonDocument.Parse(File.ReadAllText(target));
            Assert.Equal("Lima Two", exported.RootElement.GetProperty("name").GetString());
        }
        finally
        {
            File.Delete(target);
        }
    }

    [Fact]
    public async Task Open_CopyDeletedDuringItsRead_OpensNothing()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L2");
        using HeldStep read = HoldAfterReadOf(editor, "L2");
        _fx.Prompts.ConfirmDelete = true;

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));
        Assert.False(File.Exists(path));
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.StartsWith("Couldn't open L2: ", editor.OpenError);
        Assert.NotEqual("L2", editor.Session?.ScenarioId);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Open_SaveStartedByAnEarlierWaiter_IsWaitedForBeforeAsking()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        using HeldStep write = HoldWrites(editor);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        Task save = editor.SaveCommand.ExecuteAsync(null);
        _ = await write.Entered;
        Rename(editor, "Lima Three");
        Task<bool> export = Task.FromResult(false);
        _fx.Ui.OnContext(() => export = editor.PrepareForExportAsync(Zoa, "L1"));
        await StartOpenOnContext(browser, "L2");
        Assert.Empty(_fx.Prompts.UnsavedAsked);

        write.Release();
        await _fx.Ui.Run(save);
        await _fx.Ui.Run(export);
        await _fx.Ui.Run(editor.OpenTask);

        Assert.True(await export);
        Assert.Equal([UnsavedChangesContext.Export], _fx.Prompts.UnsavedContexts);
        Assert.Equal(2, write.Calls);
        Assert.Equal("Lima Three", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Null(editor.OpenError);
    }

    [Fact]
    public async Task MergeGuard_EditDuringItsSaveWrite_TheMergeKeepsTheEdit()
    {
        _fx.Store.ApplyServerBody(Zoa, "L1", ScenarioEditorFixture.ScenarioJson("L1", "Lima"));
        _fx.Store.CreateWorkingCopy(Zoa, "L1");
        _fx.Store.ApplyServerBody(Zoa, "L1", ScenarioEditorFixture.ScenarioJson("L1", "Lima", "\"description\": \"changed on the server\""));
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        using HeldStep write = HoldWrites(editor);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);
        string merged = ScenarioEditorFixture.ScenarioJson("L1", "Lima Merged");
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(merged);
            return new ScenarioMergeResult(merged, []);
        };
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        Task resolve = browser.ResolveServerChangesCommand.ExecuteAsync(null);
        await _fx.Ui.Run(write.Entered);
        Rename(editor, "Lima Three");
        write.Release();
        await _fx.Ui.Run(resolve);

        Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Equal(1, write.Calls);
        Assert.Equal("Lima Merged", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("Lima Three", editor.General?.Name);
        Assert.True(editor.IsDirty);
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
    }

    [Fact]
    public async Task SearchApply_WritesTheCopyBeingRead_TheOpenReadsAgain()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike", "\"aircraft\": [{\"id\": \"ac1\", \"aircraftId\": \"SWA919\"}]");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using ScenarioSearchViewModel search = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        search.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        search.Conditions[0].Operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Equals);
        search.Conditions[0].Value = "SWA919";
        search.Replace.SelectFields(ScenarioSearchField.Callsign);
        search.Replace.Pairs[0].Find = "SWA919";
        search.Replace.Pairs[0].ReplaceWith = "SWA920";
        await _fx.Ui.Run(search.PreviewCommand.ExecuteAsync(null));
        Assert.Single(search.Rows);
        Assert.True(search.ApplyCommand.CanExecute(null));
        using HeldStep read = HoldAfterReadOf(editor, "L2");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        search.ApplyCommand.Execute(null);
        Assert.Contains("SWA920", _fx.Store.ReadWorkingCopyText(Zoa, "L2"), StringComparison.Ordinal);
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal(2, read.Calls);
        Assert.Equal("L2", editor.Session?.ScenarioId);
        Assert.Equal("SWA920", Assert.Single(editor.Session!.Document.Scenario.Aircraft).AircraftId);
        Assert.False(editor.IsDirty);
        Assert.Null(editor.OpenError);
    }

    // Holds the open's read of one copy until the test releases it; every other copy reads at once.
    private static HeldStep HoldReadOf(ScenarioEditorViewModel editor, string heldId)
    {
        var step = new HeldStep();
        editor.ReadSession = (store, artcc, id) =>
        {
            if (id == heldId)
            {
                step.Hold();
            }

            return ScenarioEditSession.Open(store, artcc, id);
        };
        return step;
    }

    // Reads one copy, then holds the open's read until the test releases it, so the copy's file can change under a read
    // already taken; every other copy reads at once.
    private static HeldStep HoldAfterReadOf(ScenarioEditorViewModel editor, string heldId)
    {
        var step = new HeldStep();
        editor.ReadSession = (store, artcc, id) =>
        {
            var session = ScenarioEditSession.Open(store, artcc, id);
            if (id == heldId)
            {
                step.Hold();
            }

            return session;
        };
        return step;
    }

    // Reads one copy, then holds the open's read until the test releases it; every read of it after the first throws failure.
    private static HeldStep HoldAfterReadThenFail(ScenarioEditorViewModel editor, string heldId, Exception failure)
    {
        var step = new HeldStep();
        int calls = 0;
        editor.ReadSession = (store, artcc, id) =>
        {
            if ((id == heldId) && (Interlocked.Increment(ref calls) > 1))
            {
                throw failure;
            }

            var session = ScenarioEditSession.Open(store, artcc, id);
            if (id == heldId)
            {
                step.Hold();
            }

            return session;
        };
        return step;
    }

    // A task that completes once the copy is the one open, as the open applies its read on the UI queue.
    private static Task AppliedOn(ScenarioEditorViewModel editor, string id)
    {
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.PropertyChanged += (_, e) =>
        {
            if ((e.PropertyName == nameof(ScenarioEditorViewModel.Session)) && (editor.Session?.ScenarioId == id))
            {
                applied.TrySetResult();
            }
        };
        return applied.Task;
    }

    // Holds every save's write of this editor until the test releases it, then writes through the session.
    private static HeldStep HoldWrites(ScenarioEditorViewModel editor)
    {
        var step = new HeldStep();
        editor.WriteSession = (session, ticket) =>
        {
            step.Hold();
            session.WriteSave(ticket);
        };
        return step;
    }

    [Fact]
    public async Task LostArtcc_WhileTheCloseQuestionIsOpen_AsksOnlyOnceItIsCancelled()
    {
        (ScenarioBrowserViewModel browser, _) = await TwoArtccsWithL1Dirty();
        var close = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loss = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        _fx.Prompts.AskCombined = () => (Interlocked.Increment(ref asked) == 1) ? close.Task : loss.Task;

        Task<bool> closing = browser.CanCloseAsync();
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (Volatile.Read(ref asked) > 1));
        Assert.Equal(1, Volatile.Read(ref asked));
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        close.SetResult(UnsavedAndUnexportedChoice.Cancel);
        await _fx.Ui.Run(closing);
        _fx.Ui.Drain();
        Assert.Equal(2, Volatile.Read(ref asked));

        Assert.Equal([UnexportedChangesContext.Close, UnexportedChangesContext.SwitchArtcc], _fx.Prompts.CombinedContexts);

        loss.SetResult(UnsavedAndUnexportedChoice.Cancel);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal(2, Volatile.Read(ref asked));
        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Contains(Zoa, browser.Artccs);
    }

    [Fact]
    public async Task LostArtcc_ListedAgainWhileTheCloseQuestionIsOpen_AsksNothing()
    {
        (ScenarioBrowserViewModel browser, _) = await TwoArtccsWithL1Dirty();
        var close = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        _fx.Prompts.AskCombined = () =>
        {
            Interlocked.Increment(ref asked);
            return close.Task;
        };

        Task<bool> closing = browser.CanCloseAsync();
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (Volatile.Read(ref asked) > 1));
        Assert.Equal(1, Volatile.Read(ref asked));
        await reload;
        _fx.Artccs = [Zny, Zoa];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());

        close.SetResult(UnsavedAndUnexportedChoice.Cancel);
        await _fx.Ui.Run(closing);
        _fx.Ui.Drain();

        Assert.Equal(1, Volatile.Read(ref asked));
        Assert.Equal([Zny, Zoa], browser.Artccs);
        Assert.Equal(Zoa, browser.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_DuringTheCloseSaveWrite_AsksNothingWhileTheFlowRuns()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);
        using HeldStep write = HoldWrites(editor);

        Task<bool> closing = browser.CanCloseAsync();
        _ = await write.Entered;
        int before = browser.QuestionFlowsInProgress;
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (browser.QuestionFlowsInProgress > before));
        Assert.Equal(before, browser.QuestionFlowsInProgress);
        Assert.Single(_fx.Prompts.CombinedAsked);
        await reload;

        Assert.Empty(_fx.Prompts.UnexportedAsked);
        Assert.Equal(Zoa, browser.SelectedArtcc);

        write.Release();
        await _fx.Ui.Run(closing);
        await _fx.DrainUntil(() => _fx.Prompts.UnexportedAsked.Count == 1);
        await _fx.Ui.Run(browser.ArtccSwitch);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.True(await closing);
        Assert.False(editor.IsDirty);
        Assert.Equal(Zny, browser.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_WhileTheMergeQuestionIsOpen_AsksAfterIt()
    {
        _fx.Artccs = [Zny, Zoa];
        _fx.Preferences.SetArtccId(Zoa);
        _fx.Store.ApplyServerBody(Zoa, "L1", ScenarioEditorFixture.ScenarioJson("L1", "Lima"));
        _fx.Store.CreateWorkingCopy(Zoa, "L1");
        _fx.Store.ApplyServerBody(Zoa, "L1", ScenarioEditorFixture.ScenarioJson("L1", "Lima", "\"description\": \"changed on the server\""));
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        var merge = new TaskCompletionSource<ScenarioMergeResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.Merge = _ => merge.Task;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        Task resolving = browser.ResolveServerChangesCommand.ExecuteAsync(null);
        await _fx.DrainUntil(() => _fx.Prompts.MergeRequests.Count == 1);
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.UnexportedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.UnexportedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        merge.SetResult(null);
        await _fx.Ui.Run(resolving);
        _fx.Ui.Drain();
        Assert.Single(_fx.Prompts.UnexportedAsked);
        await _fx.Ui.Run(browser.ArtccSwitch);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Equal(Zny, browser.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_WhileTheReplaceQuestionIsOpen_AsksAfterIt()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var replace = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.ReplaceGate = replace.Task;
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);
        ImportOver("L1", "Lima Imported");

        Task importing = browser.ImportCommand.ExecuteAsync(null);
        await _fx.DrainUntil(() => _fx.Prompts.ReplaceAsked.Count == 1);
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.CombinedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.CombinedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        replace.SetResult(false);
        await _fx.Ui.Run(importing);
        _fx.Ui.Drain();
        Assert.Single(_fx.Prompts.CombinedAsked);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Equal("Lima Two", editor.General?.Name);
    }

    [Fact]
    public async Task LostArtcc_WhileTheOpenLeaveQuestionIsOpen_AsksAfterIt()
    {
        _fx.Artccs = [Zny, Zoa];
        _fx.Preferences.SetArtccId(Zoa);
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        var leave = new TaskCompletionSource<UnsavedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.Ask = () => leave.Task;
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);

        await _fx.StartOpen(browser, "L2");
        await _fx.DrainUntil(() => _fx.Prompts.UnsavedAsked.Count == 1);
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.CombinedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.CombinedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        leave.SetResult(UnsavedChangesChoice.Cancel);
        await _fx.Ui.Run(editor.OpenTask);
        _fx.Ui.Drain();
        Assert.Single(_fx.Prompts.CombinedAsked);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal(Zoa, browser.SelectedArtcc);
    }

    [Fact]
    public async Task EveryPrompt_IsAskedInsideAQuestionScope()
    {
        _fx.Artccs = [Zny, Zoa];
        _fx.Preferences.SetArtccId(Zoa);
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        _fx.Prompts.ConfirmDelete = true;
        _fx.Prompts.ExportPath = Path.Combine(_fx.ArtccCacheDir, "lima.json");

        Assert.False(await browser.CanCloseAsync());
        await _fx.StartOpen(browser, "L2");
        await _fx.Ui.Run(editor.OpenTask);
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L2");
        await _fx.Ui.Run(browser.ExportJsonCommand.ExecuteAsync(null));
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");
        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));

        Assert.NotEmpty(_fx.Prompts.QuestionFlowsSeen);
        Assert.All(_fx.Prompts.QuestionFlowsSeen, flows => Assert.True(flows >= 1, $"A prompt was asked with {flows} question flows in progress."));
        Assert.Empty(_fx.Prompts.UnscopedPrompts);
    }

    [Fact]
    public async Task LostArtcc_WhileTheCompareWithPickerIsOpen_WaitsForTheMergeWindow()
    {
        _fx.Artccs = [Zny, Zoa];
        _fx.Preferences.SetArtccId(Zoa);
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Assert.False(editor.IsDirty);
        var pick = new TaskCompletionSource<ScenarioComparePick?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var merge = new TaskCompletionSource<ScenarioMergeResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.CompareGate = pick.Task;
        _fx.Prompts.Merge = _ => merge.Task;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        Task comparing = browser.CompareCommand.ExecuteAsync(null);
        await _fx.DrainUntil(() => _fx.Prompts.ComparePickers.Count == 1);

        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.UnexportedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.UnexportedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        ScenarioComparePickerViewModel picker = Assert.Single(_fx.Prompts.ComparePickers);
        pick.SetResult(new ScenarioComparePick(picker.MineOptions.Single(s => s.Id == "L1"), picker.TheirsOptions.Single(s => s.Id == "L2")));
        await _fx.DrainUntil(() => _fx.Prompts.MergeRequests.Count == 1);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Empty(_fx.Prompts.UnexportedAsked);

        merge.SetResult(null);
        await _fx.Ui.Run(comparing);
        await _fx.DrainUntil(() => _fx.Prompts.UnexportedAsked.Count == 1);
        await _fx.Ui.Run(browser.ArtccSwitch);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Equal(Zny, browser.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_WhileTheImportConflictQuestionIsOpen_WaitsForTheImport()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<ImportConflictAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.ConflictGate = answer.Task;
        _fx.Prompts.ImportChoice = ImportIdChoice.Skip;
        _fx.Prompts.ImportFiles =
        [
            _fx.WriteImportFile("l1.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported")),
            _fx.WriteImportFile("l2.json", ScenarioEditorFixture.ScenarioJson("L2", "Mike Imported")),
        ];
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.Cancel);

        Task importing = browser.ImportCommand.ExecuteAsync(null);
        await _fx.DrainUntil(() => _fx.Prompts.ConflictsAsked.Count == 1);
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.CombinedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.CombinedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);

        answer.SetResult(new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: false));
        await _fx.DrainUntil(() => _fx.Prompts.ConflictsAsked.Count == 2);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Empty(_fx.Prompts.CombinedAsked);

        await _fx.Ui.Run(importing);
        await _fx.DrainUntil(() => _fx.Prompts.CombinedAsked.Count == 1);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Equal("Lima Two", editor.General?.Name);
    }

    [Fact]
    public async Task LostArtcc_WhileTheRpoSheetsUnsavedQuestionIsOpen_HoldsIt()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.Ask = () => answer.Task;
        var path = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> suggested = [];
        RpoSheetViewModel sheet = Assert.IsType<RpoSheetViewModel>(
            editor.CreateRpoSheet(name =>
            {
                suggested.Add(name);
                return path.Task;
            })
        );

        Task exporting = sheet.ExportCommand.ExecuteAsync(null);
        await _fx.DrainUntil(() => _fx.Prompts.UnsavedAsked.Count == 1);
        _fx.Artccs = [Zny];
        Task reload = _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.DrainUntil(() => reload.IsCompleted || (_fx.Prompts.CombinedAsked.Count > 0));
        Assert.Empty(_fx.Prompts.CombinedAsked);
        await reload;

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Empty(_fx.Prompts.UnexportedAsked);

        answer.SetResult(UnsavedChangesChoice.Discard);
        await _fx.DrainUntil(() => suggested.Count == 1);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Empty(_fx.Prompts.UnexportedAsked);

        path.SetResult(_fx.WriteImportFile("rpo-sheet.xlsx", ""));
        await _fx.Ui.Run(exporting);
        await _fx.DrainUntil(() => _fx.Prompts.UnexportedAsked.Count == 1);
        await _fx.Ui.Run(browser.ArtccSwitch);

        Assert.Equal(Zny, browser.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_DiscardAnsweredAfterItIsListedAgain_StaysWithTheEditsKept()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        Task lost = LoseZoaWhileItsQuestionIsOpen(browser);
        await _fx.DrainUntil(() => _fx.Prompts.CombinedAsked.Count == 1);
        _fx.Artccs = [Zny, Zoa];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        await _fx.Ui.Run(lost);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.True(editor.IsOpen);
        Assert.True(editor.IsDirty);
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task LostArtcc_DiscardAnswered_SwitchesAndDiscards()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.DiscardAndLeave);

        _fx.Artccs = [Zny];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal(Zny, browser.SelectedArtcc);
        Assert.False(editor.IsOpen);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Pick_DiscardAnsweredAfterAReadDropsThePick_StaysWithTheEditsKept()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        browser.SelectedArtcc = Zny;
        Task switching = browser.ArtccSwitch;
        Assert.Single(_fx.Prompts.CombinedAsked);
        _fx.Artccs = [Zoa];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        await _fx.Ui.Run(switching);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.Equal([Zoa], browser.Artccs);
        Assert.True(editor.IsOpen);
        Assert.True(editor.IsDirty);
        Assert.Equal("Lima Two", editor.General?.Name);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Pick_DiscardAnsweredAfterAReadDropsBoth_SwitchesToTheDefaultAndDiscards()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        browser.SelectedArtcc = Zny;
        Task switching = browser.ArtccSwitch;
        _fx.Artccs = [Zla];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        await _fx.Ui.Run(switching);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal(Zla, browser.SelectedArtcc);
        Assert.False(editor.IsOpen);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    // The answer applies through the post: an edit made before it runs is not what Discard was given for.
    [Fact]
    public async Task ArtccSwitch_EditBetweenTheDiscardAnswerAndTheSwitch_AsksAgain()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>();
        int asked = 0;
        _fx.Prompts.AskCombined = () => (Interlocked.Increment(ref asked) == 1) ? answer.Task : Task.FromResult(UnsavedAndUnexportedChoice.Cancel);

        browser.SelectedArtcc = Zny;
        Task switching = browser.ArtccSwitch;
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        Assert.False(switching.IsCompleted);
        Rename(editor, "Lima Three");
        await _fx.Ui.Run(switching);

        Assert.Equal(2, _fx.Prompts.CombinedAsked.Count);
        Assert.Equal("Lima Three", _fx.Prompts.CombinedAsked[1].OpenName);
        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.True(editor.IsOpen);
        Assert.Equal("Lima Three", editor.General?.Name);
        Assert.Equal("Lima", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task LostArtcc_SaveAnsweredAfterItIsListedAgain_StaysSaved()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        Task lost = LoseZoaWhileItsQuestionIsOpen(browser);
        await _fx.DrainUntil(() => _fx.Prompts.CombinedAsked.Count == 1);
        _fx.Artccs = [Zny, Zoa];
        await _fx.Ui.Run(browser.ReloadArtccsAsync());
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
        await _fx.Ui.Run(lost);

        Assert.Equal(Zoa, browser.SelectedArtcc);
        Assert.True(editor.IsOpen);
        Assert.False(editor.IsDirty);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task CanClose_ImportReloadsTheCopyUnderTheQuestion_SaveAndClose_ClosesOverTheImport()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        Task<bool> closing = browser.CanCloseAsync();
        await ImportOverL1UnderTheQuestion(browser, editor);
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
        await _fx.Ui.Run(closing);

        Assert.True(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Lima Imported", editor.General?.Name);
    }

    [Fact]
    public async Task CanClose_ImportReloadsTheCopyUnderTheQuestion_DiscardAndClose_Closes()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        Task<bool> closing = browser.CanCloseAsync();
        await ImportOverL1UnderTheQuestion(browser, editor);
        answer.SetResult(UnsavedAndUnexportedChoice.DiscardAndLeave);
        await _fx.Ui.Run(closing);

        Assert.True(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task CanClose_DeleteClosesTheCopyUnderTheQuestion_Closes_FileStaysDeleted()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;
        _fx.Prompts.ConfirmDelete = true;
        string path = _fx.Store.GetWorkingCopyPath(Zoa, "L1");

        Task<bool> closing = browser.CanCloseAsync();
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");
        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));
        Assert.False(editor.IsOpen);
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
        await _fx.Ui.Run(closing);

        Assert.True(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.False(File.Exists(path));
        Assert.False(editor.IsOpen);
    }

    [Fact]
    public async Task CanClose_CopyChangedUnderTheQuestion_Cancel_Stays()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        Task<bool> closing = browser.CanCloseAsync();
        await ImportOverL1UnderTheQuestion(browser, editor);
        answer.SetResult(UnsavedAndUnexportedChoice.Cancel);
        await _fx.Ui.Run(closing);

        Assert.False(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.True(editor.IsOpen);
        Assert.Equal("Lima Imported", editor.General?.Name);
    }

    [Fact]
    public async Task CanClose_CopyChangedUnderTheQuestion_NewCopyUnsaved_AsksAgain()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        _fx.Prompts.AskCombined = () => (Interlocked.Increment(ref asked) == 1) ? answer.Task : Task.FromResult(UnsavedAndUnexportedChoice.Cancel);

        Task<bool> closing = browser.CanCloseAsync();
        await ImportOverL1UnderTheQuestion(browser, editor);
        Rename(editor, "Lima Three");
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
        await _fx.Ui.Run(closing);

        Assert.False(await closing);
        Assert.Equal(2, _fx.Prompts.CombinedAsked.Count);
        Assert.Equal("Lima Three", _fx.Prompts.CombinedAsked[1].OpenName);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.True(editor.IsDirty);
        Assert.Equal("Lima Three", editor.General?.Name);
    }

    [Fact]
    public async Task CanClose_CopyChangedUnderTheQuestion_SaveAndExportAll_ExportsTheMarked()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;
        string folder = Path.Combine(_fx.Root, "out");
        Directory.CreateDirectory(folder);
        _fx.Prompts.ExportFolder = folder;

        Task<bool> closing = browser.CanCloseAsync();
        await ImportOverL1UnderTheQuestion(browser, editor);
        Assert.True(browser.LocalRows.Single(r => r.Id == "L2").HasUnexportedChanges);
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndExportAll);
        await _fx.Ui.Run(closing);

        Assert.True(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal(1, _fx.Prompts.ExportFolderAsked);
        Assert.NotEmpty(Directory.GetFiles(folder));
        Assert.False(browser.LocalRows.Single(r => r.Id == "L2").HasUnexportedChanges);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    // The import lands after the leave's save was written and before the leave judged it: the browser's first post once
    // the write is let go (the save's row reload, which the leave awaits) is held back until the import has run.
    [Fact]
    public async Task CanClose_ImportLandsAfterTheLeaveSave_JudgesAgainAndCloses()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        var browserPost = new HoldNextPost(_fx.Ui);
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorWith(
            s => s with { Post = browserPost.Post },
            s => s with { Post = _fx.Ui.Post }
        );
        await _fx.OpenThrough(browser, editor, "L1");
        Rename(editor, "Lima Two");
        using HeldStep write = HoldWrites(editor);
        _fx.Prompts.CombinedAnswers.Enqueue(UnsavedAndUnexportedChoice.SaveAndLeave);

        Task<bool> closing = browser.CanCloseAsync();
        _ = await write.Entered;
        browserPost.Arm();
        write.Release();
        await _fx.DrainUntil(() => browserPost.Held is not null);
        Assert.False(closing.IsCompleted);
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("Lima", browser.LocalRows.Single(r => r.Id == "L1").Name);
        ImportOver("L1", "Lima Imported");
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal("Lima Imported", editor.General?.Name);
        Action? held = browserPost.Held;
        Assert.NotNull(held);
        held();
        await _fx.Ui.Run(closing);

        Assert.True(await closing);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task ArtccSwitch_CopyChangedUnderTheQuestion_JudgesAgainAndSwitches()
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await TwoArtccsWithL1Dirty();
        var answer = new TaskCompletionSource<UnsavedAndUnexportedChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.AskCombined = () => answer.Task;

        browser.SelectedArtcc = Zny;
        Task switching = browser.ArtccSwitch;
        await ImportOverL1UnderTheQuestion(browser, editor);
        answer.SetResult(UnsavedAndUnexportedChoice.SaveAndLeave);
        await _fx.Ui.Run(switching);
        await _fx.Ui.Run(browser.ResyncTask);

        Assert.Equal(Zny, browser.SelectedArtcc);
        Assert.Single(_fx.Prompts.CombinedAsked);
        Assert.Empty(_fx.Prompts.UnexportedAsked);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task Export_CopyChangedUnderTheQuestion_JudgesAgainAndExports() =>
        Assert.True(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForExportAsync(Zoa, "L1"),
                UnsavedChangesContext.Export,
                UnsavedChangesChoice.Save
            )
        );

    [Fact]
    public async Task Export_CopyChangedUnderTheQuestion_Cancel_DoesNotExport() =>
        Assert.False(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForExportAsync(Zoa, "L1"),
                UnsavedChangesContext.Export,
                UnsavedChangesChoice.Cancel
            )
        );

    [Fact]
    public async Task Merge_CopyChangedUnderTheQuestion_JudgesAgainAndReadsIt() =>
        Assert.True(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForMergeAsync(Zoa, "L1"),
                UnsavedChangesContext.Merge,
                UnsavedChangesChoice.Save
            )
        );

    [Fact]
    public async Task Merge_CopyChangedUnderTheQuestion_Cancel_DoesNotReadIt() =>
        Assert.False(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForMergeAsync(Zoa, "L1"),
                UnsavedChangesContext.Merge,
                UnsavedChangesChoice.Cancel
            )
        );

    [Fact]
    public async Task TestInRoom_CopyChangedUnderTheQuestion_JudgesAgainAndLoadsIt() =>
        Assert.True(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForTestInRoomAsync(Zoa, "L1"),
                UnsavedChangesContext.TestInRoom,
                UnsavedChangesChoice.Save
            )
        );

    [Fact]
    public async Task TestInRoom_CopyChangedUnderTheQuestion_Cancel_DoesNotLoadIt() =>
        Assert.False(
            await SettleWithTheCopyChangedUnderTheQuestion(
                e => e.PrepareForTestInRoomAsync(Zoa, "L1"),
                UnsavedChangesContext.TestInRoom,
                UnsavedChangesChoice.Cancel
            )
        );

    // L1 dirty, its unsaved-changes question (as the guard asks it) answered with the given choice only after an import
    // reloaded the copy; the guard's answer once it ran.
    private async Task<bool> SettleWithTheCopyChangedUnderTheQuestion(
        Func<ScenarioEditorViewModel, Task<bool>> guard,
        UnsavedChangesContext context,
        UnsavedChangesChoice choice
    )
    {
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await DirtyFirstWithOthers();
        var answer = new TaskCompletionSource<UnsavedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fx.Prompts.Ask = () => answer.Task;

        Task<bool> settled = guard(editor);
        await ImportOverL1UnderTheQuestion(browser, editor);
        answer.SetResult(choice);
        await _fx.Ui.Run(settled);

        Assert.Equal([context], _fx.Prompts.UnsavedContexts);
        Assert.Equal("Lima Imported", _fx.CopyJsonString("L1", "name"));
        Assert.False(editor.IsDirty);
        return await settled;
    }

    // An import of L1 keeping its id, its replace question answered yes, run to its end while a leave question is open:
    // the editor reloads the copy from the import.
    private async Task ImportOverL1UnderTheQuestion(ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor)
    {
        _fx.Prompts.ConfirmReplace = true;
        ImportOver("L1", "Lima Imported");
        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        Assert.Equal("Lima Imported", editor.General?.Name);
        Assert.False(editor.IsDirty);
    }

    // ZOA lost by a read while its question is pending; the read's task, which finishes once the answer applied.
    private Task LoseZoaWhileItsQuestionIsOpen(ScenarioBrowserViewModel browser)
    {
        _fx.Artccs = [Zny];
        return browser.ReloadArtccsAsync();
    }

    // The window closing (the browser's close guard) or the ARTCC switching to ZNY (a pick): true when it went on.
    private async Task<bool> LeaveThroughTheGuardAsync(ScenarioBrowserViewModel browser, bool closing)
    {
        if (closing)
        {
            Task<bool> answer = browser.CanCloseAsync();
            await _fx.Ui.Run(answer);
            return await answer;
        }

        browser.SelectedArtcc = Zny;
        await _fx.Ui.Run(browser.ArtccSwitch);
        await _fx.Ui.Run(browser.ResyncTask);
        return browser.SelectedArtcc == Zny;
    }

    // The browser's post seam: once armed, the next action it is given is kept back for the test to run, and every other
    // is queued as usual.
    private sealed class HoldNextPost(QueuedPost queue)
    {
        private int _armed;
        private Action? _held;

        public Action? Held => Volatile.Read(ref _held);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Post(Action action)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Volatile.Write(ref _held, action);
                return;
            }

            queue.Post(action);
        }
    }

    private static void Rename(ScenarioEditorViewModel editor, string name)
    {
        ScenarioGeneralViewModel general = editor.General ?? throw new InvalidOperationException("nothing is open");
        general.Name = name;
        general.CommitNameCommand.Execute(null);
    }

    // An import of L1 keeping its id, under the given name, whose replace question the user answers yes; right after the
    // answer the open copy is renamed edit, so the import keeps it open with the replaced warning, and then the action
    // runs, before the import writes the file.
    private void ImportOverL1ThenEdit(ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor, string name, string edit, Action? then = null)
    {
        _fx.Prompts.ConfirmReplace = true;
        ImportOver("L1", name);
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            Rename(editor, edit);
            then?.Invoke();
            return replace;
        };
    }

    // L1 open under edits the import did not take: the file holds the import, the copy the edit, dirty, with the warning;
    // nothing was written.
    private void AssertKeptOverTheImport(ScenarioEditorViewModel editor, HeldStep write, string imported, string edited)
    {
        Assert.Equal(0, write.Calls);
        Assert.Equal(imported, _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal(edited, editor.General?.Name);
        Assert.True(editor.IsDirty);
        Assert.Equal(ScenarioEditorViewModel.ReplacedByImportText, editor.SaveMessage);
    }

    // L1 reloaded from the import the overwrite question's Discard kept: nothing written, the copy clean under the import.
    private void AssertImportReloaded(ScenarioEditorViewModel editor, HeldStep write, string imported)
    {
        Assert.Equal(0, write.Calls);
        Assert.Equal(imported, _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal(imported, editor.General?.Name);
        Assert.False(editor.IsDirty);
    }

    // The save has started no write: it is not saving, not finished, and the write never ran.
    private static void AssertSaveHeld(ScenarioEditorViewModel editor, Task save, HeldStep write)
    {
        Assert.False(editor.IsSaving);
        Assert.False(save.IsCompleted);
        Assert.Equal(0, write.Calls);
    }

    // Selects the copy's row and starts the browser's Open from inside a posted step; the test runs the queue later.
    private static Task StartOpenFromThePost(ScenarioBrowserViewModel browser, string id)
    {
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == id);
        return browser.OpenCommand.ExecuteAsync(null);
    }

    // Selects the copy's row and runs the browser's Open with the queue's context current where the editor's open starts,
    // so every await of the open resumes through the queue, as on the UI thread.
    private async Task StartOpenOnContext(ScenarioBrowserViewModel browser, string id)
    {
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == id);
        Task open = browser.OpenCommand.ExecuteAsync(null);
        _fx.Ui.OnContext(_fx.Ui.Drain);
        await _fx.Ui.Run(open);
    }

    // L1 "Lima" open and renamed "Lima Two" (unsaved), its writes counted and let through at once.
    private async Task<(ScenarioBrowserViewModel Browser, ScenarioEditorViewModel Editor, HeldStep Write)> L1RenamedWithWritesReleased()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        HeldStep write = HoldWrites(editor);
        write.Release();
        Rename(editor, "Lima Two");
        return (browser, editor, write);
    }

    // L1 "Lima" open and renamed "Lima Two" (unsaved), L2 "Mike" and L3 "November" listed beside it.
    private async Task<(ScenarioBrowserViewModel Browser, ScenarioEditorViewModel Editor)> DirtyFirstWithOthers(Action? afterAdd = null)
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        _fx.AddCopy("L3", "November");
        afterAdd?.Invoke();
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        return (browser, editor);
    }

    // ZOA and ZNY editable, ZOA shown (the Settings ARTCC), L1 open on ZOA and renamed (unsaved).
    private async Task<(ScenarioBrowserViewModel Browser, ScenarioEditorViewModel Editor)> TwoArtccsWithL1Dirty()
    {
        _fx.Artccs = [Zny, Zoa];
        _fx.Preferences.SetArtccId(Zoa);
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Assert.Equal(Zoa, browser.SelectedArtcc);
        Rename(editor, "Lima Two");
        return (browser, editor);
    }

    [Fact]
    public async Task Duplicate_KeepsTheSelectionOnTheOpenCopy_SoDeleteActsOnIt()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        await _fx.Ui.Run(browser.DuplicateCommand.ExecuteAsync(null));

        ScenarioBrowserRowViewModel copy = Assert.Single(browser.LocalRows, r => r.Id != "L1");
        Assert.Equal("Lima (copy)", copy.Name);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);

        _fx.Prompts.ConfirmDelete = true;
        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));

        Assert.False(File.Exists(_fx.Store.GetWorkingCopyPath(Zoa, "L1")));
        Assert.True(File.Exists(_fx.Store.GetWorkingCopyPath(Zoa, copy.Id)));
    }

    [Fact]
    public async Task ImportWithANewId_KeepsTheSelectionOnTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        ImportOver("L1", "Lima Imported");
        _fx.Prompts.ImportChoice = ImportIdChoice.NewId;

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Single(browser.LocalRows, r => r.Name == "Lima Imported (copy)");
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task DeleteAnotherCopy_ReturnsTheSelectionToTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Lima Two");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L2");
        _fx.Prompts.ConfirmDelete = true;

        await _fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task TestInRoom_WithUnsavedEdits_AsksTheTestInRoomQuestion()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorWith(
            s => s with { CanLoadInRoom = () => true, LoadInRoom = (_, _, _, _) => Task.CompletedTask },
            s => s
        );
        await _fx.OpenThrough(browser, editor, "L1");
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);

        await _fx.Ui.Run(browser.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal([UnsavedChangesContext.TestInRoom], _fx.Prompts.UnsavedContexts);
        Assert.Equal(
            "Save your changes to \"Lima Two\" before testing it in the room?",
            Yaat.Client.Views.Authoring.ScenarioBrowserPrompts.UnsavedQuestion("Lima Two", UnsavedChangesContext.TestInRoom)
        );
    }

    [Fact]
    public async Task OverlappingImportAndExport_EachNoticeStaysWithTheCommandThatRaisedIt()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        string first = _fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"));
        string third = _fx.WriteImportFile("xray.json", ScenarioEditorFixture.ScenarioJson("X1", "Xray"));
        _fx.Prompts.ImportFiles = [first, Path.Combine(Path.GetDirectoryName(first)!, "missing.json"), third];
        _fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        _fx.Prompts.ExportPath = Path.Combine(Path.GetDirectoryName(first)!, "mike.json");
        var replaceAsked = new TaskCompletionSource();
        var replace = new TaskCompletionSource<bool>();
        browser.ReplaceGuard = (_, _) =>
        {
            replaceAsked.TrySetResult();
            return replace.Task;
        };
        var exportAsked = new TaskCompletionSource();
        var export = new TaskCompletionSource<bool>();
        browser.ExportGuard = (_, _) =>
        {
            exportAsked.TrySetResult();
            return export.Task;
        };

        Task import = browser.ImportCommand.ExecuteAsync(null);
        await _fx.Ui.Run(Task.WhenAny(import, replaceAsked.Task));
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L2");
        Task exporting = browser.ExportJsonCommand.ExecuteAsync(null);
        await _fx.Ui.Run(Task.WhenAny(exporting, exportAsked.Task));
        replace.SetResult(true);
        await _fx.Ui.Run(import);

        Assert.Equal("Imported 2 of 3 files; 1 failed (see notices).", browser.StatusText);
        string missing = Assert.Single(browser.Notices, n => n.StartsWith("missing.json: ", StringComparison.Ordinal));

        export.SetResult(true);
        await _fx.Ui.Run(exporting);

        Assert.StartsWith("Exported Mike to ", browser.StatusText, StringComparison.Ordinal);
        Assert.Contains(missing, browser.Notices);
    }

    [Fact]
    public async Task AFailedExportsNotice_OutlivesACancelledExport()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        string blocker = _fx.WriteImportFile("blocker", "a file where the folder goes");
        _fx.Prompts.ExportPath = Path.Combine(blocker, "lima.json");
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        await _fx.Ui.Run(browser.ExportJsonCommand.ExecuteAsync(null));
        string notice = Assert.Single(browser.Notices, n => n.StartsWith("Lima: ", StringComparison.Ordinal));

        _fx.Prompts.ExportPath = null;
        await _fx.Ui.Run(browser.ExportJsonCommand.ExecuteAsync(null));

        Assert.Contains(notice, browser.Notices);
    }

    [Fact]
    public async Task Import_CompareAppliedThenSkip_IsNotCountedAsImported()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        string merged = ScenarioEditorFixture.ScenarioJson("L1", "Lima merged");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"))];
        _fx.Prompts.ImportAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: true));
        _fx.Prompts.ImportAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: false));
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(merged);
            return new ScenarioMergeResult(merged, []);
        };

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        Assert.Equal("Lima merged", _fx.CopyJsonString("L1", "name"));
        Assert.DoesNotContain("Imported", browser.StatusText ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartWorkingCopy_KeepsTheSelectionOnTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Store.ApplyServerBody(Zoa, "S1", ScenarioEditorFixture.ScenarioJson("S1", "Sierra"));
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        await _fx.Ui.Run(browser.RefreshCommand.ExecuteAsync(null));
        browser.SelectedTab = ScenarioBrowserTab.Server;
        browser.SelectedServerRow = browser.ServerRows.Single(r => r.Id == "S1");

        await _fx.Ui.Run(browser.StartWorkingCopyCommand.ExecuteAsync(null));

        Assert.Contains(browser.LocalRows, r => r.Id == "S1");
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task Open_CancelledAtTheUnsavedQuestion_ReturnsTheSelectionToTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);

        await _fx.StartOpen(browser, "L2");
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task OpenOfAServerRow_CancelledAtTheUnsavedQuestion_ReturnsTheSelectionToTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Store.ApplyServerBody(Zoa, "S1", ScenarioEditorFixture.ScenarioJson("S1", "Sierra"));
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        await _fx.Ui.Run(browser.RefreshCommand.ExecuteAsync(null));
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        browser.SelectedTab = ScenarioBrowserTab.Server;
        browser.SelectedServerRow = browser.ServerRows.Single(r => r.Id == "S1");

        await _fx.Ui.Run(browser.OpenCommand.ExecuteAsync(null));
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Contains(browser.LocalRows, r => r.Id == "S1");
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task Open_EditDuringTheRead_CancelledWhenAskedAgain_ReturnsTheSelectionToTheOpenCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("L2", "Mike");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        using HeldStep read = HoldReadOf(editor, "L2");

        await _fx.StartOpen(browser, "L2");
        _ = await read.Entered;
        Rename(editor, "Lima Two");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        read.Release();
        await _fx.Ui.Run(editor.OpenTask);

        Assert.Single(_fx.Prompts.UnsavedAsked);
        Assert.Equal("L1", editor.Session?.ScenarioId);
        Assert.Equal("L1", browser.SelectedRow?.Id);
    }

    [Fact]
    public async Task AnOutOfDateLoad_ShowsItsStatusAtOnce_AndALaterExportsLineStays()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        // New's load reads the rows first; a Duplicate's load reads them after it and applies first.
        Task create = browser.NewCommand.ExecuteAsync(null);
        await _fx.Ui.WaitForPending(1);
        Task duplicate = browser.DuplicateCommand.ExecuteAsync(null);
        await _fx.Ui.WaitForPending(2);
        _fx.Ui.RunAt(1);
        _fx.Ui.RunAt(0);
        await _fx.Ui.Run(Task.WhenAll(create, duplicate));

        Assert.Equal("Created New scenario.", browser.StatusText);

        _fx.Prompts.ExportPath = Path.Combine(Path.GetDirectoryName(_fx.WriteImportFile("x.json", "{}"))!, "exported.json");
        await _fx.Ui.Run(browser.ExportJsonCommand.ExecuteAsync(null));

        Assert.StartsWith("Exported ", browser.StatusText, StringComparison.Ordinal);
    }
}
