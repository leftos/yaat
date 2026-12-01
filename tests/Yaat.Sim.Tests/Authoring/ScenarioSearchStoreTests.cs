using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// Writing a checked Search and Replace plan to a temp-root store seeded from the committed OAK training scenarios: IdA as
/// a server mirror with its working copy, IdB as a server mirror alone, and IdB's body as the local-only copy LOCAL_B-1.
/// The plan adds one preset command to every SWA aircraft: 6 in IdA, 7 in IdB.
/// </summary>
public sealed class ScenarioSearchStoreTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string IdA = TrainingFixtures.IdA;
    private const string IdB = TrainingFixtures.IdB;
    private const string LocalB = "LOCAL_B-1";
    private const string Added = "SAY SEARCH";
    private const int SwaInA = 6;
    private const int SwaInB = 7;

    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly ScenarioCopyRef CopyA = new(ScenarioSourceKind.WorkingCopy, IdA);
    private static readonly ScenarioCopyRef CopyB = new(ScenarioSourceKind.WorkingCopy, LocalB);
    private static readonly ScenarioCopyRef MirrorB = new(ScenarioSourceKind.Mirror, IdB);

    private static readonly ScenarioCopyRef MirrorA = new(ScenarioSourceKind.Mirror, IdA);

    private static readonly IReadOnlySet<string> NoneOpen = new HashSet<string>(StringComparer.Ordinal);

    private static void InRoot(Action<string, LocalScenarioStore> body)
    {
        string root = TrainingFixtures.NewRoot();
        try
        {
            var store = new LocalScenarioStore(root, TimeProvider.System, () => 10, null);
            store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
            store.CreateWorkingCopy(Zoa, IdA);
            store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));
            store.SaveWorkingCopy(Zoa, LocalB, TrainingFixtures.WithId(IdB, LocalB));
            body(root, store);
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    // The plan over the given documents, read from the store as they are now.
    private static IReadOnlyList<ScenarioChange> PlanOver(LocalScenarioStore store, params ScenarioCopyRef[] copies)
    {
        ScenarioSearchSource[] sources =
        [
            .. copies.Select(c => new ScenarioSearchSource(
                c,
                ScenarioDocument.Read((c.Kind == ScenarioSourceKind.Mirror) ? store.ReadMirrorText(Zoa, c.Id) : store.ReadWorkingCopyText(Zoa, c.Id))
            )),
        ];
        var filter = new ScenarioSearchFilter(
            [new ScenarioSearchCondition(ScenarioSearchField.Callsign, ScenarioSearchOperator.StartsWith, "SWA", false)],
            ScenarioSearchJoin.All
        );
        var spec = new ScenarioReplaceSpec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Add, Added, "", false, false);
        ScenarioReplacePlan plan = ScenarioSearch.Plan(sources, filter, spec, Now, new Random(7));
        Assert.Null(plan.Error);
        return plan.Changes;
    }

    private static int AddedIn(string text) =>
        ScenarioDocument
            .Read(text)
            .Scenario.Aircraft.Sum(a => a.PresetCommands.Count(p => string.Equals(p.Command, Added, StringComparison.Ordinal)));

    [Fact]
    public void Write_MirrorHit_SeedsTheBundledSidecarBesideTheNewCopy()
    {
        string root = TrainingFixtures.NewRoot();
        string artccs = Path.Combine(root + "-bundled", "ARTCCs");
        string scenarios = Directory.CreateDirectory(Path.Combine(artccs, Zoa, "Scenarios")).FullName;
        string bundled = Path.Combine(scenarios, IdB.ToLowerInvariant() + ".json");
        File.WriteAllText(bundled, "{\n  \"studentLowestPosition\": \"TWR\"\n}\n");
        try
        {
            var store = new LocalScenarioStore(root, TimeProvider.System, () => 10, artccs);
            store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));

            _ = ScenarioSearch.Write(store, Zoa, PlanOver(store, MirrorB), NoneOpen);

            Assert.Equal(1, AddedIn(store.ReadWorkingCopyText(Zoa, IdB)) / SwaInB);
            string local = store.GetScenarioSidecarPath(Zoa, IdB);
            Assert.True(File.Exists(local));
            Assert.Equal(File.ReadAllBytes(bundled), File.ReadAllBytes(local));
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
            TrainingFixtures.DeleteDir(root + "-bundled");
        }
    }

    private static string BackupDir(string root, string id) => Path.Combine(root, "_backups", Zoa, id);

    private static string[] BackupTexts(string root, string id) =>
        Directory.Exists(BackupDir(root, id))
            ? [.. Directory.GetFiles(BackupDir(root, id)).Order(StringComparer.Ordinal).Select(File.ReadAllText)]
            : [];

    private static ScenarioCopyWrite For(ScenarioSearchWriteResult result, ScenarioCopyRef copy) => Assert.Single(result.Copies, c => c.Copy == copy);

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal);

    [Fact]
    public void Write_TwoWorkingCopies_ChangesEachOnDisk_BacksEachUp_AndKeepsTheSidecarOrigin() =>
        InRoot(
            (root, store) =>
            {
                string oldA = store.ReadWorkingCopyText(Zoa, IdA);
                string oldB = store.ReadWorkingCopyText(Zoa, LocalB);

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA, CopyB), NoneOpen);

                Assert.Equal(ScenarioCopyWriteOutcome.Saved, For(result, CopyA).Outcome);
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, For(result, CopyB).Outcome);
                Assert.Equal(SwaInA, AddedIn(store.ReadWorkingCopyText(Zoa, IdA)));
                Assert.Equal(SwaInB, AddedIn(store.ReadWorkingCopyText(Zoa, LocalB)));
                Assert.Equal([oldA], BackupTexts(root, IdA));
                Assert.Equal([oldB], BackupTexts(root, LocalB));
                ArtccStoreListing listing = store.Load(Zoa);
                WorkingCopyEntry a = Assert.Single(listing.WorkingCopies, w => w.Id == IdA);
                Assert.Equal(IdA, a.OriginId);
                Assert.True(a.Modified);
                Assert.Null(Assert.Single(listing.WorkingCopies, w => w.Id == LocalB).OriginId);
            }
        );

    [Fact]
    public void Write_MirrorHit_MakesANewWorkingCopyWithTheChange_AndLeavesTheMirrorByteIdentical() =>
        InRoot(
            (root, store) =>
            {
                byte[] mirror = File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB));

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, PlanOver(store, MirrorB), NoneOpen);

                ScenarioCopyWrite write = For(result, MirrorB);
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, write.Outcome);
                Assert.Equal(IdB, write.WorkingCopyId);
                Assert.Equal(SwaInB, AddedIn(store.ReadWorkingCopyText(Zoa, IdB)));
                Assert.Equal(mirror, File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB)));
                Assert.Equal(IdB, Assert.Single(store.Load(Zoa).WorkingCopies, w => w.Id == IdB).OriginId);
            }
        );

    [Fact]
    public void Write_CopyOpenInTheEditor_IsRefused_AndUntouched() =>
        InRoot(
            (root, store) =>
            {
                byte[] old = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                var open = new HashSet<string>([IdA], StringComparer.Ordinal);

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA, CopyB), open);

                ScenarioCopyWrite write = For(result, CopyA);
                Assert.Equal(ScenarioCopyWriteOutcome.Refused, write.Outcome);
                Assert.Equal(ScenarioSearch.OpenInEditorText, write.Reason);
                Assert.Equal(old, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Empty(BackupTexts(root, IdA));
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, For(result, CopyB).Outcome);
            }
        );

    [Fact]
    public void Write_CorruptCopy_IsSkippedCorrupt_ByName() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, "BROKEN-1", "{ broken");
                var broken = new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, "BROKEN-1");
                IReadOnlyList<ScenarioChange> plan = PlanOver(store, CopyA);
                List<ScenarioChange> changes = [.. plan, plan[0] with { Copy = broken }];

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, changes, NoneOpen);

                ScenarioCopyWrite write = For(result, broken);
                Assert.Equal(ScenarioCopyWriteOutcome.SkippedCorrupt, write.Outcome);
                Assert.Equal("BROKEN-1", write.Copy.Id);
                Assert.False(string.IsNullOrEmpty(write.Reason));
                Assert.Equal("{ broken", store.ReadWorkingCopyText(Zoa, "BROKEN-1"));
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, For(result, CopyA).Outcome);
            }
        );

    [Fact]
    public void Write_BackupFails_FailsThatCopyAlone_ByteIdentical_WhileTheOtherIsSaved() =>
        InRoot(
            (root, store) =>
            {
                IReadOnlyList<ScenarioChange> plan = PlanOver(store, CopyA, CopyB);
                byte[] old = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                Directory.CreateDirectory(Path.Combine(root, "_backups", Zoa));
                File.WriteAllText(BackupDir(root, IdA), "a file where the folder goes");

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, plan, NoneOpen);

                ScenarioCopyWrite write = For(result, CopyA);
                Assert.Equal(ScenarioCopyWriteOutcome.Failed, write.Outcome);
                Assert.StartsWith($"Not written: the backup of {IdA} failed: ", write.Reason, StringComparison.Ordinal);
                Assert.Equal(old, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(ScenarioCopyWriteOutcome.Saved, For(result, CopyB).Outcome);
                Assert.Equal(SwaInB, AddedIn(store.ReadWorkingCopyText(Zoa, LocalB)));
            }
        );

    [Fact]
    public void Revert_RestoresEachSavedCopy_AndDeletesTheMirrorMadeCopy() =>
        InRoot(
            (root, store) =>
            {
                string oldA = store.ReadWorkingCopyText(Zoa, IdA);
                string oldB = store.ReadWorkingCopyText(Zoa, LocalB);
                byte[] mirror = File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB));
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA, CopyB, MirrorB), NoneOpen);
                Assert.All(written.Copies, c => Assert.Equal(ScenarioCopyWriteOutcome.Saved, c.Outcome));

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                Assert.Equal(ScenarioRevertOutcome.Restored, Assert.Single(reverted.Copies, c => c.Copy == CopyA).Outcome);
                Assert.Equal(ScenarioRevertOutcome.Restored, Assert.Single(reverted.Copies, c => c.Copy == CopyB).Outcome);
                Assert.Equal(ScenarioRevertOutcome.Deleted, Assert.Single(reverted.Copies, c => c.Copy == MirrorB).Outcome);
                Assert.Equal(oldA, store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(oldB, store.ReadWorkingCopyText(Zoa, LocalB));
                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, IdB)));
                Assert.Equal(mirror, File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB)));
            }
        );

    [Fact]
    public void Write_EmptyChangeList_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                Dictionary<string, byte[]> before = Snapshot(root);

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, [], NoneOpen);

                Assert.Empty(result.Copies);
                Dictionary<string, byte[]> after = Snapshot(root);
                Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
                Assert.All(before, kv => Assert.Equal(kv.Value, after[kv.Key]));
            }
        );

    private static HashSet<string> Open(string id) => new([id], StringComparer.Ordinal);

    private static string[] LocalFilesOf(string root, string id) => Directory.GetFiles(Path.Combine(root, Zoa, "local"), id + "*");

    [Fact]
    public void Write_MirrorCopySaveFails_LeavesNoCopyBehind() =>
        InRoot(
            (root, store) =>
            {
                IReadOnlyList<ScenarioChange> plan = PlanOver(store, MirrorB);
                byte[] mirror = File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB));
                Directory.CreateDirectory(Path.Combine(root, "_backups", Zoa));
                File.WriteAllText(BackupDir(root, IdB), "a file where the folder goes");

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, plan, NoneOpen);

                ScenarioCopyWrite write = For(result, MirrorB);
                Assert.Equal(ScenarioCopyWriteOutcome.Failed, write.Outcome);
                Assert.StartsWith($"Not written: the backup of {IdB} failed: ", write.Reason, StringComparison.Ordinal);
                Assert.Empty(LocalFilesOf(root, IdB));
                Assert.Equal(mirror, File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdB)));
            }
        );

    [Fact]
    public void Write_MirrorWithAWorkingCopy_IsRefused() =>
        InRoot(
            (root, store) =>
            {
                byte[] old = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, PlanOver(store, MirrorA), NoneOpen);

                ScenarioCopyWrite write = For(result, MirrorA);
                Assert.Equal(ScenarioCopyWriteOutcome.Refused, write.Outcome);
                Assert.Equal(ScenarioSearch.MirrorHasCopyText, write.Reason);
                Assert.Equal(old, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
            }
        );

    [Fact]
    public void Write_RowsWhoseAircraftIsGone_AreUnchanged_WithNoBackup_AndIdenticalBytes() =>
        InRoot(
            (root, store) =>
            {
                IReadOnlyList<ScenarioChange> plan = PlanOver(store, CopyA);
                JsonObject scenario = JsonNode.Parse(store.ReadWorkingCopyText(Zoa, IdA))!.AsObject();
                JsonArray aircraft = scenario["aircraft"]!.AsArray();
                foreach (
                    JsonNode? a in aircraft.Where(a => a!["aircraftId"]!.GetValue<string>().StartsWith("SWA", StringComparison.Ordinal)).ToList()
                )
                {
                    aircraft.Remove(a);
                }

                store.SaveWorkingCopy(Zoa, IdA, scenario.ToJsonString());
                byte[] old = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                int backups = BackupTexts(root, IdA).Length;

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, plan, NoneOpen);

                Assert.Equal(ScenarioCopyWriteOutcome.Unchanged, For(result, CopyA).Outcome);
                Assert.Equal(old, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(backups, BackupTexts(root, IdA).Length);
            }
        );

    [Fact]
    public void Write_SkippedRows_AreNotWritten() =>
        InRoot(
            (root, store) =>
            {
                List<ScenarioChange> skipped =
                [
                    .. PlanOver(store, CopyA).Select(c => c with { Kind = ScenarioChangeKind.Skipped, SkipReason = "not checked" }),
                ];
                byte[] old = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                ScenarioSearchWriteResult result = ScenarioSearch.Write(store, Zoa, skipped, NoneOpen);

                Assert.Empty(result.Copies);
                Assert.Equal(old, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Empty(BackupTexts(root, IdA));
            }
        );

    [Fact]
    public void Revert_LeavesTheWrittenText_AsTheNewestBackup() =>
        InRoot(
            (root, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA), NoneOpen);
                string writtenText = store.ReadWorkingCopyText(Zoa, IdA);
                Assert.Equal(writtenText, For(written, CopyA).WrittenText);

                ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                Assert.Equal(writtenText, BackupTexts(root, IdA)[^1]);
            }
        );

    [Fact]
    public void Revert_CopyOpenInTheEditor_IsRefused_ByteIdentical() =>
        InRoot(
            (root, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA), NoneOpen);
                byte[] after = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, Open(IdA));

                ScenarioCopyRevert revert = Assert.Single(reverted.Copies);
                Assert.Equal(ScenarioRevertOutcome.Refused, revert.Outcome);
                Assert.Equal(ScenarioSearch.OpenInEditorText, revert.Reason);
                Assert.Equal(after, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
            }
        );

    [Fact]
    public void Revert_CopyEditedAfterTheWrite_IsRefused_AndKeepsTheEdit() =>
        InRoot(
            (_, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyA), NoneOpen);
                string edited = TrainingFixtures.SuffixName(store.ReadWorkingCopyText(Zoa, IdA), " (edited)");
                store.SaveWorkingCopy(Zoa, IdA, edited);

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                ScenarioCopyRevert revert = Assert.Single(reverted.Copies);
                Assert.Equal(ScenarioRevertOutcome.Refused, revert.Outcome);
                Assert.Equal(ScenarioSearch.ChangedSinceWriteText, revert.Reason);
                Assert.Equal(edited, store.ReadWorkingCopyText(Zoa, IdA));
            }
        );

    [Fact]
    public void Revert_MirrorMadeCopyEditedAfterTheWrite_IsNotDeleted() =>
        InRoot(
            (_, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, MirrorB), NoneOpen);
                string edited = TrainingFixtures.SuffixName(store.ReadWorkingCopyText(Zoa, IdB), " (edited)");
                store.SaveWorkingCopy(Zoa, IdB, edited);

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                Assert.Equal(ScenarioRevertOutcome.Refused, Assert.Single(reverted.Copies).Outcome);
                Assert.Equal(edited, store.ReadWorkingCopyText(Zoa, IdB));
            }
        );

    [Fact]
    public void Revert_WorkingCopyDeletedAfterTheWrite_IsNotRecreated() =>
        InRoot(
            (root, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, CopyB), NoneOpen);
                store.DeleteWorkingCopy(Zoa, LocalB);

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                ScenarioCopyRevert revert = Assert.Single(reverted.Copies);
                Assert.Equal(ScenarioRevertOutcome.Failed, revert.Outcome);
                Assert.Equal(ScenarioSearch.CopyGoneText, revert.Reason);
                Assert.Empty(LocalFilesOf(root, LocalB));
            }
        );

    [Fact]
    public void Revert_MirrorMadeCopyAlreadyGone_FailsAsGone() =>
        InRoot(
            (root, store) =>
            {
                ScenarioSearchWriteResult written = ScenarioSearch.Write(store, Zoa, PlanOver(store, MirrorB), NoneOpen);
                store.DeleteWorkingCopy(Zoa, IdB);

                ScenarioSearchRevertResult reverted = ScenarioSearch.Revert(store, Zoa, written, NoneOpen);

                ScenarioCopyRevert revert = Assert.Single(reverted.Copies);
                Assert.Equal(ScenarioRevertOutcome.Failed, revert.Outcome);
                Assert.Equal(ScenarioSearch.CopyGoneText, revert.Reason);
                Assert.Empty(LocalFilesOf(root, IdB));
            }
        );
}
