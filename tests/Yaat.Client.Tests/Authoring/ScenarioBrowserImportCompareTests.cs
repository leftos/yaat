using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// Compare… in the import id-clash question over a real store: the merge window opens two-way over the scenario that
/// holds the id (its working copy, else the server version) and the file, Apply writes the merged text (onto the working
/// copy, or as the server scenario's new working copy), and the file is then done: the clash is asked again only after a
/// Compare that wrote nothing. A Compare answer is never applied to the remaining files. The dialog and the merge window
/// are the faked prompts.
/// </summary>
public sealed class ScenarioBrowserImportCompareTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;

    private const string YaatOnlyNote = "YAAT-only settings in this file are not merged; the working copy keeps its own.";

    private const string MergedNotice = "Lima: merged; fixed 1 empty number YAAT could not read.";

    private const string NullTimeOffset =
        "\"aircraft\": [{\"id\": \"ac1\", \"presetCommands\": [{\"id\": \"p1\", \"command\": \"FH 010\", \"timeOffset\": null}]}]";

    private static readonly ImportConflictAnswer Compare = new(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: true);
    private static readonly ImportConflictAnswer KeepId = new(ImportIdChoice.KeepId, ApplyToRemaining: false, Compare: false);
    private static readonly ImportConflictAnswer Skip = new(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: false);

    private readonly ScenarioEditorFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task CompareApplied_OverAWorkingCopy_MergesTwoWay_AndDoesNotAskAgain()
    {
        _fx.AddCopy("L1", "Lima");
        string mine = _fx.Store.ReadWorkingCopyText(Zoa, "L1");
        string theirs = ScenarioEditorFixture.ScenarioJson("L1", "Lima", "\"description\": \"from the file\"");
        string merged = ScenarioEditorFixture.ScenarioJson("L1", "Lima merged");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(KeepId);
        string? afterApply = null;
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(merged);
            afterApply = _fx.Store.ReadWorkingCopyText(Zoa, "L1");
            return new ScenarioMergeResult(merged, []);
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        ScenarioMergeRequest request = Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Null(request.Texts.Base);
        Assert.Equal(mine, request.Texts.Mine);
        Assert.Equal(theirs, request.Texts.Theirs);
        Assert.Equal(Zoa, request.ArtccId);
        Assert.Equal("L1", request.ScenarioId);
        Assert.Equal("working copy", request.Captions.Mine);
        Assert.Equal(ScenarioBrowserViewModel.ImportCompareTwoWayNote, request.Captions.TwoWayNote);
        Assert.Equal([ScenarioIdConflict.WorkingCopy], _fx.Prompts.ConflictsAsked.Select(q => q.Conflict));
        Assert.Equal(merged, afterApply);
        Assert.Equal(merged, _fx.Store.ReadWorkingCopyText(Zoa, "L1"));
        Assert.Equal([KeepId], _fx.Prompts.ImportAnswers);
    }

    [Fact]
    public async Task CompareThenSkip_TheirNullTimeOffset_IsRepairedInTheAppliedCopy_AndNoticed()
    {
        _fx.AddCopy("L1", "Lima");
        string theirs = ScenarioEditorFixture.ScenarioJson(
            "L1",
            "Lima",
            "\"aircraft\": [{\"id\": \"ac1\", \"presetCommands\": [{\"id\": \"p1\", \"command\": \"FH 010\", \"timeOffset\": null}]}]"
        );
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        JsonNode? applied = null;
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(theirs);
            applied = JsonNode.Parse(_fx.Store.ReadWorkingCopyText(Zoa, "L1"))!;
            return new ScenarioMergeResult(theirs, []);
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.NotNull(applied);
        Assert.Equal(0, applied["aircraft"]![0]!["presetCommands"]![0]!["timeOffset"]!.GetValue<int>());
        string notice = Assert.Single(browser.Notices, n => n.Contains("empty number", StringComparison.Ordinal));
        Assert.Equal("Lima: merged; fixed 1 empty number YAAT could not read.", notice);
        Assert.DoesNotContain(browser.Notices, n => n.StartsWith("Lima: imported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompareApplied_OverAWorkingCopy_NoticesMergedOnly_AndImportsNothingMore()
    {
        _fx.AddCopy("L1", "Lima");
        string theirs = ScenarioEditorFixture.ScenarioJson(
            "L1",
            "Lima",
            "\"aircraft\": [{\"id\": \"ac1\", \"presetCommands\": [{\"id\": \"p1\", \"command\": \"FH 010\", \"timeOffset\": null}]}]"
        );
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(KeepId);
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(theirs);
            return new ScenarioMergeResult(theirs, []);
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Single(browser.Notices, n => n == MergedNotice);
        Assert.DoesNotContain(browser.Notices, n => n.StartsWith("Lima: imported", StringComparison.Ordinal));
        Assert.Single(_fx.Prompts.ConflictsAsked);
        JsonNode stored = JsonNode.Parse(_fx.Store.ReadWorkingCopyText(Zoa, "L1"))!;
        Assert.Equal(0, stored["aircraft"]![0]!["presetCommands"]![0]!["timeOffset"]!.GetValue<int>());
    }

    [Fact]
    public async Task CompareApplied_OverAServerOnlyId_NoticesMergedOnly_AndImportsNothingMore()
    {
        _fx.Store.ApplyServerBody(Zoa, "A1", ScenarioEditorFixture.ScenarioJson("A1", "Alpha"));
        string theirs = ScenarioEditorFixture.ScenarioJson(
            "A1",
            "Alpha",
            "\"aircraft\": [{\"id\": \"ac1\", \"presetCommands\": [{\"id\": \"p1\", \"command\": \"FH 010\", \"timeOffset\": null}]}]"
        );
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("alpha.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(KeepId);
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(theirs);
            return new ScenarioMergeResult(theirs, []);
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Single(browser.Notices, n => n == "Alpha: merged; fixed 1 empty number YAAT could not read.");
        Assert.DoesNotContain(browser.Notices, n => n.StartsWith("Alpha: imported", StringComparison.Ordinal));
        Assert.Single(_fx.Prompts.ConflictsAsked);
    }

    [Fact]
    public async Task CompareOnAServerOnlyId_MineIsTheServerVersion_ApplyMakesItsWorkingCopy()
    {
        string server = ScenarioEditorFixture.ScenarioJson("A1", "Alpha");
        _fx.Store.ApplyServerBody(Zoa, "A1", server);
        string theirs = ScenarioEditorFixture.ScenarioJson("A1", "Alpha", "\"description\": \"from the file\"");
        string merged = ScenarioEditorFixture.ScenarioJson("A1", "Alpha merged");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("alpha.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        _fx.Prompts.Merge = async request =>
        {
            await request.Write(merged);
            return new ScenarioMergeResult(merged, []);
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        ScenarioMergeRequest request = Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Null(request.Texts.Base);
        Assert.Equal(_fx.Store.ReadMirrorText(Zoa, "A1"), request.Texts.Mine);
        Assert.Equal(theirs, request.Texts.Theirs);
        Assert.Equal([ScenarioIdConflict.Mirror], _fx.Prompts.ConflictsAsked.Select(q => q.Conflict));
        Assert.Equal(merged, _fx.Store.ReadWorkingCopyText(Zoa, "A1"));
        WorkingCopyEntry copy = Assert.Single(_fx.Store.Load(Zoa).WorkingCopies);
        Assert.Equal("A1", copy.Id);
        Assert.Equal("A1", copy.OriginId);
        Assert.Contains(browser.LocalRows, r => r.Id == "A1");
        Assert.Equal("A1", browser.SelectedRow?.Id);
    }

    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel)]
    [InlineData(UnsavedChangesChoice.Save)]
    public async Task OpenCopyWithUnsavedEdits_AsksAboutThemBeforeReadingMine(UnsavedChangesChoice answer)
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima edited");
        _fx.Prompts.Answers.Enqueue(answer);

        await Import(browser);

        Assert.Equal(["Lima edited"], _fx.Prompts.UnsavedAsked);
        Assert.Equal([UnsavedChangesContext.Merge], _fx.Prompts.UnsavedContexts);
        Assert.Equal(2, _fx.Prompts.ConflictsAsked.Count);
        if (answer == UnsavedChangesChoice.Cancel)
        {
            Assert.Empty(_fx.Prompts.MergeRequests);
            Assert.True(editor.IsDirty);
            return;
        }

        Assert.Contains("Lima edited", Assert.Single(_fx.Prompts.MergeRequests).Texts.Mine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterApply_TheOpenEditorReloadsTheMergedCopy()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        _fx.Prompts.Merge = WriteThenAnswer(ScenarioEditorFixture.ScenarioJson("L1", "Merged"));
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");

        await Import(browser);

        Assert.Equal("Merged", editor.Session?.Document.Scenario.Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task AFileIdInOtherLetterCase_UsesTheStoredId_AsksTheGuard_AndReloadsTheOpenEditor()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("l1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        _fx.Prompts.Merge = WriteThenAnswer(ScenarioEditorFixture.ScenarioJson("L1", "Merged"));
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn("L1");
        Rename(editor, "Lima edited");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Save);

        await Import(browser);

        Assert.Equal(["Lima edited"], _fx.Prompts.UnsavedAsked);
        Assert.Equal("L1", Assert.Single(_fx.Prompts.MergeRequests).ScenarioId);
        Assert.Equal("Merged", editor.Session?.Document.Scenario.Name);
        Assert.False(editor.IsDirty);
        Assert.Equal("L1", Assert.Single(_fx.Store.Load(Zoa).WorkingCopies).Id);
    }

    [Fact]
    public async Task AMergeWithTheIdInOtherLetterCase_IsSavedUnderTheStoredId()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("l1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        _fx.Prompts.Merge = WriteThenAnswer(ScenarioEditorFixture.ScenarioJson("l1", "Merged"));
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Equal("L1", _fx.CopyJsonString("L1", "id"));
        Assert.Equal("Merged", _fx.CopyJsonString("L1", "name"));
        Assert.Equal("L1", Assert.Single(_fx.Store.Load(Zoa).WorkingCopies).Id);
    }

    [Fact]
    public async Task AServerCopyThatIsNotAScenario_ApplyThrowsNotWritten_WritesNothing()
    {
        _fx.Store.ApplyServerBody(Zoa, "A1", ScenarioEditorFixture.ScenarioJson("A1", "Alpha"));
        File.WriteAllText(_fx.Store.GetMirrorPath(Zoa, "A1"), "{ not json");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("alpha.json", ScenarioEditorFixture.ScenarioJson("A1", "Alpha from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        Exception? thrown = null;
        _fx.Prompts.Merge = async request =>
        {
            thrown = await Record.ExceptionAsync(() => request.Write(ScenarioEditorFixture.ScenarioJson("A1", "Merged")));
            return null;
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Equal("{ not json", Assert.Single(_fx.Prompts.MergeRequests).Texts.Mine);
        Assert.IsType<InvalidOperationException>(thrown);
        Assert.StartsWith("Not written: ", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_fx.Store.Load(Zoa).WorkingCopies);
        Assert.Empty(browser.LocalRows);
    }

    [Fact]
    public async Task Apply_ABackupThatCannotBeWritten_ThrowsNotWritten_AndKeepsTheCopy()
    {
        _fx.AddCopy("L1", "Lima");
        byte[] before = _fx.CopyBytes("L1");
        Directory.CreateDirectory(Path.Combine(_fx.Store.RootDirectory, "_backups", Zoa));
        File.WriteAllText(Path.Combine(_fx.Store.RootDirectory, "_backups", Zoa, "L1"), "a file where the folder goes");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        Exception? thrown = null;
        _fx.Prompts.Merge = async request =>
        {
            thrown = await Record.ExceptionAsync(() => request.Write(ScenarioEditorFixture.ScenarioJson("L1", "Merged")));
            return null;
        };
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        IOException ex = Assert.IsType<IOException>(thrown);
        Assert.StartsWith("Not written: the backup of L1 failed: ", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, _fx.CopyBytes("L1"));
    }

    [Fact]
    public async Task CompareCancelled_WritesNothing_AsksAgain_SkipImportsNothing()
    {
        _fx.AddCopy("L1", "Lima");
        byte[] before = _fx.CopyBytes("L1");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Equal(2, _fx.Prompts.ConflictsAsked.Count);
        Assert.Equal(before, _fx.CopyBytes("L1"));
        Assert.Equal(["L1"], browser.LocalRows.Select(r => r.Id));
        Assert.Single(_fx.Store.Load(Zoa).WorkingCopies);
    }

    [Fact]
    public async Task ACompareAnswer_IsNeverAppliedToTheRemainingFiles()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles =
        [
            _fx.WriteImportFile("one.json", ScenarioEditorFixture.ScenarioJson("L1", "One")),
            _fx.WriteImportFile("two.json", ScenarioEditorFixture.ScenarioJson("L1", "Two")),
        ];
        _fx.Prompts.ImportAnswers.Enqueue(Compare with { ApplyToRemaining = true });
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Equal(["One", "One", "Two"], _fx.Prompts.ConflictsAsked.Select(q => q.ScenarioName));
        Assert.Equal(["L1"], browser.LocalRows.Select(r => r.Id));
    }

    [Fact]
    public async Task CompareOfAZipWithASidecar_ShowsTheYaatOnlyNote_AndApplyKeepsTheCopysSidecar()
    {
        _fx.AddCopy("L1", "Lima");
        const string CopySidecar = "{ \"studentLowestPosition\": \"TWR\" }";
        string sidecarPath = _fx.Store.GetScenarioSidecarPath(Zoa, "L1");
        Directory.CreateDirectory(Path.GetDirectoryName(sidecarPath)!);
        File.WriteAllText(sidecarPath, CopySidecar);
        string theirs = ScenarioEditorFixture.ScenarioJson("L1", "Lima", "\"description\": \"from the zip\"");
        _fx.Prompts.ImportFiles = [WriteZip("lima.zip", theirs, "{ \"studentLowestPosition\": \"GND\" }")];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.Merge = WriteThenAnswer(theirs);
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        ScenarioMergeRequest request = Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Equal(YaatOnlyNote, request.YaatOnlyNote);
        Assert.Equal(YaatOnlyNote, ScenarioMergeViewModel.Create(request).YaatOnlyNote);
        Assert.Single(_fx.Prompts.ConflictsAsked);
        Assert.Equal(theirs, _fx.Store.ReadWorkingCopyText(Zoa, "L1"));
        Assert.Equal(CopySidecar, File.ReadAllText(sidecarPath));
    }

    [Fact]
    public async Task CompareOfAPlainJsonFile_ShowsNoYaatOnlyNote()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.ImportAnswers.Enqueue(Skip);
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        ScenarioMergeRequest request = Assert.Single(_fx.Prompts.MergeRequests);
        Assert.Null(request.YaatOnlyNote);
        Assert.Null(ScenarioMergeViewModel.Create(request).YaatOnlyNote);
    }

    [Fact]
    public async Task CompareApplied_OneFile_TheStatusLineReadsMergedFileIntoName()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", ScenarioEditorFixture.ScenarioJson("L1", "Lima from the file"))];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.Merge = WriteThenAnswer(ScenarioEditorFixture.ScenarioJson("L1", "Lima merged"));
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Equal("Merged lima.json into Lima merged.", browser.StatusText);
    }

    [Fact]
    public async Task ACompareThatRepairedANull_DoesNotCountItsFileAsFailed_OfTwoImported()
    {
        _fx.AddCopy("L1", "Lima");
        string theirs = ScenarioEditorFixture.ScenarioJson("L1", "Lima", NullTimeOffset);
        _fx.Prompts.ImportFiles =
        [
            _fx.WriteImportFile("lima.json", theirs),
            _fx.WriteImportFile("oscar.json", ScenarioEditorFixture.ScenarioJson("O1", "Oscar")),
        ];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.Merge = WriteThenAnswer(theirs);
        ScenarioBrowserViewModel browser = await Browser();

        await Import(browser);

        Assert.Contains(MergedNotice, browser.Notices);
        Assert.Equal("Imported 1 of 2 files.", browser.StatusText);
    }

    [Fact]
    public async Task ANoticeOfTheComparePath_CountsTowardTheImport_AndSurvivesARefresh_UntilTheNextImport()
    {
        _fx.AddCopy("L1", "Lima");
        string theirs = ScenarioEditorFixture.ScenarioJson("L1", "Lima", NullTimeOffset);
        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("lima.json", theirs)];
        _fx.Prompts.ImportAnswers.Enqueue(Compare);
        _fx.Prompts.Merge = WriteThenAnswer(theirs);
        ScenarioBrowserViewModel browser = await Browser();
        await Import(browser);
        Assert.Contains(MergedNotice, browser.Notices);

        await _fx.Ui.Run(browser.RefreshCommand.ExecuteAsync(null));
        await _fx.Ui.Run(browser.ResyncTask);
        Assert.Contains(MergedNotice, browser.Notices);

        _fx.Prompts.ImportFiles = [_fx.WriteImportFile("oscar.json", ScenarioEditorFixture.ScenarioJson("O1", "Oscar"))];
        await Import(browser);

        Assert.DoesNotContain(MergedNotice, browser.Notices);
    }

    private async Task<ScenarioBrowserViewModel> Browser()
    {
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();
        return browser;
    }

    private Task Import(ScenarioBrowserViewModel browser) => _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

    // The window as Apply runs it: writes the merged text, then answers what it wrote.
    private static Func<ScenarioMergeRequest, Task<ScenarioMergeResult?>> WriteThenAnswer(string merged) =>
        async request =>
        {
            await request.Write(merged);
            return new ScenarioMergeResult(merged, []);
        };

    // A scenario zip as Export JSON writes one: the scenario as L1.json and its sidecar as L1.sidecar.json.
    private string WriteZip(string name, string scenario, string sidecar)
    {
        string path = _fx.WriteImportFile(name, "");
        File.Delete(path);
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(zip, "L1.json", scenario);
        WriteEntry(zip, "L1.sidecar.json", sidecar);
        return path;
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void Rename(ScenarioEditorViewModel editor, string name)
    {
        ScenarioGeneralViewModel general = editor.General ?? throw new InvalidOperationException("nothing is open");
        general.Name = name;
        general.CommitNameCommand.Execute(null);
    }
}
