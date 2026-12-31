using System.IO.Compression;
using System.Text;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>What the scenario browser's status line and notices name: the copy whose sidecar was kept, and the window that failed.</summary>
public sealed class ScenarioBrowserTextTests : IDisposable
{
    private readonly ScenarioEditorFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void SidecarKeptText_NamesTheNewCopy_OrTheDuplicateWhenBothCarryOneName()
    {
        string named = ScenarioBrowserViewModel.SidecarKeptText("Lima", "Mike");
        string sameName = ScenarioBrowserViewModel.SidecarKeptText("Lima", "Lima");

        Assert.StartsWith("Mike ", named, StringComparison.Ordinal);
        Assert.DoesNotContain("Lima", named, StringComparison.Ordinal);
        Assert.DoesNotContain("Lima", sameName, StringComparison.Ordinal);
        Assert.EndsWith(ScenarioBrowserViewModel.SidecarKeptClause, sameName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATestInRoomLoadThatFails_IsANotice_NamingTheScenarioAndTheFailure_NotAWindow()
    {
        _fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditorWith(
            s =>
                s with
                {
                    CanLoadInRoom = () => true,
                    LoadInRoom = (_, _, _, _) => Task.FromException(new InvalidOperationException("the server said no")),
                },
            s => s
        );
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        await _fx.Ui.Run(browser.TestInRoomCommand.ExecuteAsync(null));

        string notice = Assert.Single(browser.Notices);
        Assert.Contains("Lima", notice, StringComparison.Ordinal);
        Assert.EndsWith(": the server said no", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("window", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnImportedCopyWhoseSidecarIsKept_IsNamedByTheCopy_NotByTheFilesScenario()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        _fx.AddCopy("S1", "Sierra");
        string orphan = _fx.Store.GetScenarioSidecarPath(ScenarioEditorFixture.Zoa, ScenarioIdGenerator.Create(now, new Random(3)));
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllText(orphan, "{}");
        string zipPath = _fx.WriteImportFile("s1.zip", "");
        File.Delete(zipPath);
        using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "S1.json", ScenarioEditorFixture.ScenarioJson("S1", "Sierra"));
            WriteEntry(zip, "S1.sidecar.json", "{ \"studentLowestPosition\": \"GND\" }");
        }

        _fx.Prompts.ImportFiles = [zipPath];
        _fx.Prompts.ImportChoice = ImportIdChoice.NewId;
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditorWith(s => s with { Clock = new FixedClock(now), Random = new Random(3) }, s => s);

        await _fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        string copy = Assert.Single(browser.LocalRows, r => r.Id != "S1").Name;
        Assert.NotEqual("Sierra", copy);
        Assert.Contains(ScenarioBrowserViewModel.SidecarKeptText("Sierra", copy), browser.Notices);
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task AMergeWindowThatDoesNotOpen_IsANotice_NamingTheScenarioAndTheFailure_NotAQuestion()
    {
        _fx.AddCopy("L1", "Lima");
        _fx.AddCopy("K1", "Kilo");
        _fx.Prompts.Compare = p => new ScenarioComparePick(p.MineOptions.Single(o => o.Id == "L1"), p.TheirsOptions.Single(o => o.Id == "K1"));
        _fx.Prompts.Merge = _ => Task.FromException<ScenarioMergeResult?>(new InvalidOperationException("the window failed"));
        (ScenarioBrowserViewModel browser, _) = await _fx.OpenEditor();

        await _fx.Ui.Run(browser.CompareCommand.ExecuteAsync(null));

        string notice = Assert.Single(browser.Notices);
        Assert.EndsWith("Lima: the window failed", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("question", notice, StringComparison.Ordinal);
    }
}
