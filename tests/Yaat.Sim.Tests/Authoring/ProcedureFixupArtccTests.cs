using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// Procedure fixup across an ARTCC's working copies, over the committed OAK scenario in a temp-root store: two working
/// copies of it and one corrupt copy. The analysis lists each copy's stale CNDEL5, and a write renames it in every copy
/// it may write, leaves the corrupt copy byte-identical, backs each written copy up, and leaves a copy open in the editor
/// to the editor.
/// </summary>
public sealed class ProcedureFixupArtccTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string CopyA = "COPY-A-1";
    private const string CopyB = "COPY-B-1";
    private const string Broken = "BROKEN-1";
    private const string ScenarioFileName = "issue153-s2-oak-5-2-scenario.json";
    private const string CndelOld = "CNDEL5";
    private const string CndelNew = "CNDEL6";

    private static readonly IReadOnlyDictionary<string, Scenario> NoOpenCopies = new Dictionary<string, Scenario>(StringComparer.Ordinal);

    private static readonly IReadOnlySet<string> NoneOpen = new HashSet<string>(StringComparer.Ordinal);

    public ProcedureFixupArtccTests() => TestVnasData.EnsureInitialized();

    private static string ScenarioText() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", ScenarioFileName));

    private static void InRoot(Action<string, LocalScenarioStore> body)
    {
        string root = TrainingFixtures.NewRoot();
        try
        {
            var store = new LocalScenarioStore(root, TimeProvider.System, () => 10, null);
            store.SaveWorkingCopy(Zoa, CopyA, ScenarioText());
            store.SaveWorkingCopy(Zoa, CopyB, ScenarioText());
            store.SaveWorkingCopy(Zoa, Broken, "{ broken");
            body(root, store);
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    private static ProcedureFixupArtccPlan Analyze(LocalScenarioStore store, IReadOnlyDictionary<string, Scenario> openCopies) =>
        ProcedureFixup.AnalyzeArtcc(store, Zoa, openCopies, NavigationDatabase.Instance);

    private static ProcedureFixupCopy EntryOf(ProcedureFixupArtccPlan plan, string id) =>
        Assert.Single(plan.Copies, c => string.Equals(c.CopyId, id, StringComparison.Ordinal));

    private static ProcedureFixupCopyOutcome OutcomeOf(ProcedureFixupArtccResult result, string id) =>
        Assert.Single(result.Copies, c => string.Equals(c.CopyId, id, StringComparison.Ordinal));

    private static void AssertRenamesCndel(ProcedureFixupCopy copy)
    {
        Assert.Null(copy.Reason);
        Assert.False(string.IsNullOrEmpty(copy.Name));
        Assert.Contains(copy.Plan!.Rows, r => (r.Old == CndelOld) && (r.New == CndelNew) && (r.Action == ProcedureFixupAction.Auto));
    }

    // The copy on disk no longer names CNDEL5 in any aircraft's route.
    private static void AssertNoStaleCndel(LocalScenarioStore store, string id)
    {
        Scenario written = ScenarioDocument.Read(store.ReadWorkingCopyText(Zoa, id)).Scenario;
        Assert.DoesNotContain(written.Aircraft, a => a.FlightPlan?.Route.Contains(CndelOld, StringComparison.Ordinal) == true);
    }

    // Every AUTO row of every analysed copy, a copy with none left out; the corrupt copy with no plan gets none.
    private static Dictionary<string, IReadOnlyCollection<ProcedureFixupRow>> AutoSelections(ProcedureFixupArtccPlan plan)
    {
        var selected = new Dictionary<string, IReadOnlyCollection<ProcedureFixupRow>>(StringComparer.Ordinal);
        foreach (ProcedureFixupCopy copy in plan.Copies.Where(c => c.Plan is not null))
        {
            ProcedureFixupRow[] rows = [.. copy.Plan!.Rows.Where(r => r.Action == ProcedureFixupAction.Auto)];
            if (rows.Length > 0)
            {
                selected[copy.CopyId] = rows;
            }
        }

        return selected;
    }

    private static string BackupDir(string root, string id) => Path.Combine(root, "_backups", Zoa, id);

    private static string[] BackupTexts(string root, string id) =>
        Directory.Exists(BackupDir(root, id))
            ? [.. Directory.GetFiles(BackupDir(root, id)).Order(StringComparer.Ordinal).Select(File.ReadAllText)]
            : [];

    private static Dictionary<string, byte[]> ServerSnapshot(string root)
    {
        string server = Path.Combine(root, Zoa, "server");
        return Directory.Exists(server)
            ? Directory.GetFiles(server, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal)
            : [];
    }

    private static HashSet<string> Open(string id) => [id];

    [Fact]
    public void AnalyzeArtcc_ListsEveryCopysCndel5_AndTheCorruptCopyWithItsReason() =>
        InRoot(
            (_, store) =>
            {
                ProcedureFixupArtccPlan plan = Analyze(store, NoOpenCopies);

                Assert.Equal(3, plan.Copies.Count);
                ProcedureFixupCopy a = EntryOf(plan, CopyA);
                ProcedureFixupCopy b = EntryOf(plan, CopyB);
                AssertRenamesCndel(a);
                AssertRenamesCndel(b);
                Assert.Equal(a.Name, b.Name);
                ProcedureFixupCopy broken = EntryOf(plan, Broken);
                Assert.Null(broken.Plan);
                string? reason = LocalScenarioStore.CheckScenario("{ broken", out JsonObject? _);
                Assert.StartsWith(reason!, broken.Reason, StringComparison.Ordinal);
            }
        );

    [Fact]
    public void ApplyArtcc_WritesEachSelectedCopy_LeavesTheCorruptCopyAndTheMirror_AndKeepsThePreviousTextInTheBackup() =>
        InRoot(
            (root, store) =>
            {
                ProcedureFixupArtccPlan plan = Analyze(store, NoOpenCopies);
                var selected = new Dictionary<string, IReadOnlyCollection<ProcedureFixupRow>>(AutoSelections(plan), StringComparer.Ordinal);
                selected[Broken] = selected[CopyA];
                byte[] brokenBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, Broken));
                string[] brokenBackups = BackupTexts(root, Broken);
                Dictionary<string, byte[]> serverBefore = ServerSnapshot(root);

                ProcedureFixupArtccResult result = ProcedureFixup.ApplyArtcc(store, Zoa, selected, NoneOpen);

                Assert.Equal(ScenarioCopyWriteOutcome.Saved, OutcomeOf(result, CopyA).Outcome);
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, OutcomeOf(result, CopyB).Outcome);
                AssertNoStaleCndel(store, CopyA);
                AssertNoStaleCndel(store, CopyB);
                Assert.Equal(ScenarioText(), BackupTexts(root, CopyA)[^1]);
                Assert.NotEmpty(BackupTexts(root, CopyB));
                Assert.Equal(ScenarioCopyWriteOutcome.SkippedCorrupt, OutcomeOf(result, Broken).Outcome);
                Assert.Equal(brokenBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, Broken)));
                Assert.Equal(brokenBackups, BackupTexts(root, Broken));
                Assert.Equal(serverBefore, ServerSnapshot(root));
            }
        );

    [Fact]
    public void ApplyArtcc_CopyThatCannotBeRead_FailsAlone_WhileTheOthersAreSaved() =>
        InRoot(
            (root, store) =>
            {
                ProcedureFixupArtccPlan plan = Analyze(store, NoOpenCopies);
                var selected = new Dictionary<string, IReadOnlyCollection<ProcedureFixupRow>>(AutoSelections(plan), StringComparer.Ordinal);
                selected["GONE-1"] = selected[CopyA];

                ProcedureFixupArtccResult result = ProcedureFixup.ApplyArtcc(store, Zoa, selected, NoneOpen);

                ProcedureFixupCopyOutcome gone = OutcomeOf(result, "GONE-1");
                Assert.Equal(ScenarioCopyWriteOutcome.Failed, gone.Outcome);
                Assert.False(string.IsNullOrEmpty(gone.Reason));
                Assert.Empty(gone.Changes);
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, OutcomeOf(result, CopyA).Outcome);
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, OutcomeOf(result, CopyB).Outcome);
                Assert.False(Directory.Exists(BackupDir(root, "GONE-1")));
            }
        );

    [Fact]
    public void ApplyArtcc_OpenCopy_IsNotWritten_AndIsLeftToTheEditor() =>
        InRoot(
            (root, store) =>
            {
                ProcedureFixupArtccPlan plan = Analyze(store, NoOpenCopies);
                byte[] before = File.ReadAllBytes(TrainingFixtures.LocalPath(root, CopyA));
                string[] backups = BackupTexts(root, CopyA);

                ProcedureFixupArtccResult result = ProcedureFixup.ApplyArtcc(store, Zoa, AutoSelections(plan), Open(CopyA));

                ProcedureFixupCopyOutcome open = OutcomeOf(result, CopyA);
                Assert.Equal(ScenarioCopyWriteOutcome.Unchanged, open.Outcome);
                Assert.Empty(open.Changes);
                Assert.Equal(ScenarioSearch.OpenInEditorText, open.Reason);
                Assert.Equal(before, File.ReadAllBytes(TrainingFixtures.LocalPath(root, CopyA)));
                Assert.Equal(backups, BackupTexts(root, CopyA));
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, OutcomeOf(result, CopyB).Outcome);
            }
        );

    [Fact]
    public void AnalyzeArtcc_OpenCopy_IsAnalysedFromItsInMemoryScenario() =>
        InRoot(
            (_, store) =>
            {
                Scenario open = ScenarioDocument.Read(ScenarioText()).Scenario;
                open.Name = "edited in the editor, not on disk";
                foreach (ScenarioAircraft aircraft in open.Aircraft)
                {
                    if ((aircraft.FlightPlan?.Route is { } route) && route.Contains(CndelOld, StringComparison.Ordinal))
                    {
                        aircraft.FlightPlan!.Route = route.Replace(CndelOld, CndelNew, StringComparison.Ordinal);
                    }
                }

                var openCopies = new Dictionary<string, Scenario>(StringComparer.Ordinal) { [CopyA] = open };

                ProcedureFixupArtccPlan plan = Analyze(store, openCopies);

                ProcedureFixupCopy a = EntryOf(plan, CopyA);
                Assert.Equal(open.Name, a.Name);
                Assert.DoesNotContain(a.Plan!.Rows, r => r.Old == CndelOld);
                ProcedureFixupCopy b = EntryOf(plan, CopyB);
                Assert.NotEqual(open.Name, b.Name);
                Assert.Contains(b.Plan!.Rows, r => (r.Old == CndelOld) && (r.Action == ProcedureFixupAction.Auto));
            }
        );
}
