using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// The backups <see cref="LocalScenarioStore"/> keeps of a working copy's text before a write replaces or deletes it:
/// under <c>{root}/_backups/{artccId}/{id}/</c>, named by the UTC time to the millisecond, only when the old text differs
/// from the newest backup, the newest N kept per scenario (N from the live count, 0 to 100, default 10). A backup that
/// cannot be written stops the write, and the store's listings never see the backups.
/// </summary>
public class LocalScenarioStoreBackupTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string IdA = TrainingFixtures.IdA;
    private const string IdB = TrainingFixtures.IdB;
    private const string LocalId = "LOCAL_ONLY-1";

    private static readonly DateTimeOffset Start = new(2026, 11, 28, 9, 30, 15, 250, TimeSpan.Zero);

    // A store over a fresh root with a fake clock and a live count the test can change.
    private static void InRoot(int? kept, Action<string, LocalScenarioStore, FakeClock, StrongBox<int>> body)
    {
        string root = TrainingFixtures.NewRoot();
        var clock = new FakeClock(Start);
        var count = new StrongBox<int>(kept ?? 0);
        try
        {
            var store = new LocalScenarioStore(root, clock, (kept is null) ? null : () => count.Value, null);
            body(root, store, clock, count);
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    private static string BackupDir(string root, string id) => Path.Combine(root, "_backups", Zoa, id);

    private static string[] Backups(string root, string id) =>
        Directory.Exists(BackupDir(root, id)) ? [.. Directory.GetFiles(BackupDir(root, id)).Order(StringComparer.Ordinal)] : [];

    private static string[] BackupTexts(string root, string id) => [.. Backups(root, id).Select(File.ReadAllText)];

    // The backups proper, without the foreign files a test places in the folder.
    private static string[] RealBackups(string root, string id) =>
        [.. Backups(root, id).Where(p => Path.GetFileName(p) is not ("keep.json" or "0-notes.json"))];

    private static string Local(int version) => TrainingFixtures.SuffixName(TrainingFixtures.WithId(IdB, LocalId), $" v{version}");

    // Saves versions from..to of the local-only copy, a second apart.
    private static void SaveVersions(LocalScenarioStore store, FakeClock clock, string id, int from, int to)
    {
        for (int v = from; v <= to; v++)
        {
            store.SaveWorkingCopy(Zoa, id, TrainingFixtures.SuffixName(TrainingFixtures.WithId(IdB, id), $" v{v}"));
            clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    // A working copy of IdA with a server origin, made from its mirror.
    private static string CopyOfIdA(LocalScenarioStore store)
    {
        store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
        store.CreateWorkingCopy(Zoa, IdA);
        return store.ReadWorkingCopyText(Zoa, IdA);
    }

    [Fact]
    public void Save_OverACopy_BacksUpTheOldText_NamedByTheUtcMillisecond() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                Assert.Empty(Backups(root, LocalId));
                clock.Advance(TimeSpan.FromSeconds(1));

                store.SaveWorkingCopy(Zoa, LocalId, Local(2));

                string backup = Assert.Single(Backups(root, LocalId));
                Assert.Equal("20261128-093016-250.json", Path.GetFileName(backup));
                Assert.Equal(Local(1), File.ReadAllText(backup));
                Assert.Equal(Local(2), store.ReadWorkingCopyText(Zoa, LocalId));
                Assert.False(Directory.Exists(Path.Combine(root, Zoa, "_backups")));
            }
        );

    [Fact]
    public void Save_SameTextAgain_AddsNoBackup_WhenTheNewestHoldsIt() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                store.SaveWorkingCopy(Zoa, LocalId, Local(2));
                clock.Advance(TimeSpan.FromSeconds(1));
                store.SaveWorkingCopy(Zoa, LocalId, Local(2));
                clock.Advance(TimeSpan.FromSeconds(1));

                store.SaveWorkingCopy(Zoa, LocalId, Local(2));
                store.SaveWorkingCopy(Zoa, LocalId, Local(2));

                Assert.Equal([Local(1), Local(2)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void ImportKeepId_OverAnExistingCopy_BacksUpTheOldText() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                string old = CopyOfIdA(store);

                store.ImportScenario(Zoa, TrainingFixtures.WithNameSuffix(IdA, " (imported)"), ImportIdChoice.KeepId, () => "UNUSED-1", null);

                Assert.Equal([old], BackupTexts(root, IdA));
            }
        );

    [Fact]
    public void ImportKeepId_OverAMirrorAlone_WritesNoBackup() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                ImportResult result = store.ImportScenario(
                    Zoa,
                    TrainingFixtures.WithNameSuffix(IdA, " (imported)"),
                    ImportIdChoice.KeepId,
                    () => "UNUSED-1",
                    null
                );

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.False(Directory.Exists(Path.Combine(root, "_backups")));
            }
        );

    [Fact]
    public void ApplyMerge_BacksUpTheOldText() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                CopyOfIdA(store);
                string mine = TrainingFixtures.WithNameSuffix(IdA, " (my edit)");
                store.SaveWorkingCopy(Zoa, IdA, mine);
                clock.Advance(TimeSpan.FromSeconds(1));
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Equal(
                    WorkingCopySaveStatus.Saved,
                    store
                        .TryApplyMerge(
                            Zoa,
                            IdA,
                            TrainingFixtures.WithNameSuffix(IdA, " (merged)"),
                            changed,
                            ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))
                        )
                        .Status
                );

                Assert.Equal(mine, BackupTexts(root, IdA)[^1]);
                Assert.Equal(2, Backups(root, IdA).Length);
            }
        );

    [Fact]
    public void ApplyMerge_Refused_WritesNoBackup() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, changed, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.Empty(Backups(root, IdA));
            }
        );

    [Fact]
    public void Delete_BacksUpTheOldText_AndStillDeletes() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                string old = CopyOfIdA(store);

                Assert.True(store.DeleteWorkingCopy(Zoa, IdA));

                Assert.Equal([old], BackupTexts(root, IdA));
                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, IdA)));
            }
        );

    [Fact]
    public void Delete_CorruptCopy_BacksItUp() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, "{ broken");

                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));

                Assert.Equal(["{ broken"], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void Delete_MissingCopy_WritesNoBackup_ReturnsFalse() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                Assert.False(store.DeleteWorkingCopy(Zoa, LocalId));

                Assert.False(Directory.Exists(Path.Combine(root, "_backups")));
            }
        );

    [Fact]
    public void MoreThanN_KeepsTheNNewest() =>
        InRoot(
            3,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 5);

                Assert.Equal([Local(2), Local(3), Local(4)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void One_KeepsOnlyTheNewest() =>
        InRoot(
            1,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 3);

                Assert.Equal([Local(2)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void NoCount_KeepsTen() =>
        InRoot(
            null,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 12);

                Assert.Equal([.. Enumerable.Range(2, 10).Select(Local)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void CountAboveAHundred_KeepsAHundred() =>
        InRoot(
            500,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 102);

                Assert.Equal(100, Backups(root, LocalId).Length);
                Assert.Equal(Local(101), BackupTexts(root, LocalId)[^1]);
            }
        );

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void ZeroOrLess_WritesNone(int kept) =>
        InRoot(
            kept,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 3);
                store.DeleteWorkingCopy(Zoa, LocalId);

                Assert.False(Directory.Exists(Path.Combine(root, "_backups")));
            }
        );

    [Fact]
    public void LoweredCount_PrunesAtTheNextBackup_NotBefore() =>
        InRoot(
            5,
            (root, store, clock, count) =>
            {
                SaveVersions(store, clock, LocalId, 0, 4);
                SaveVersions(store, clock, LocalId, 4, 4);
                Assert.Equal(5, Backups(root, LocalId).Length);
                count.Value = 2;
                store.Load(Zoa);

                // The copy's text (v4) is the newest backup's, so this save writes no backup and prunes nothing.
                SaveVersions(store, clock, LocalId, 5, 5);
                Assert.Equal(5, Backups(root, LocalId).Length);

                SaveVersions(store, clock, LocalId, 6, 6);

                Assert.Equal([Local(4), Local(5)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void SameMillisecond_TakesTheNextFreeMillisecond() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                for (int v = 0; v <= 3; v++)
                {
                    store.SaveWorkingCopy(Zoa, LocalId, Local(v));
                }

                Assert.Equal(
                    ["20261128-093015-250.json", "20261128-093015-251.json", "20261128-093015-252.json"],
                    Backups(root, LocalId).Select(Path.GetFileName)
                );
                Assert.Equal([Local(0), Local(1), Local(2)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void ClockSteppedBack_NamesTheNextBackupsAfterTheNewest_AndComparesWithIt() =>
        InRoot(
            2,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(0));
                clock.Advance(TimeSpan.FromSeconds(10));
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                clock.Advance(TimeSpan.FromSeconds(1));
                store.SaveWorkingCopy(Zoa, LocalId, Local(2));
                Assert.Equal(["20261128-093025-250.json", "20261128-093026-250.json"], Backups(root, LocalId).Select(Path.GetFileName));

                // The clock steps back to t5: each new backup still sorts after the newest.
                clock.Advance(TimeSpan.FromSeconds(-6));
                store.SaveWorkingCopy(Zoa, LocalId, Local(3));
                store.SaveWorkingCopy(Zoa, LocalId, Local(4));

                Assert.Equal(["20261128-093026-251.json", "20261128-093026-252.json"], Backups(root, LocalId).Select(Path.GetFileName));
                Assert.Equal([Local(2), Local(3)], BackupTexts(root, LocalId));

                // The newest by name is the one the same-text check reads: v4 is backed up once, then never again.
                store.SaveWorkingCopy(Zoa, LocalId, Local(4));
                store.SaveWorkingCopy(Zoa, LocalId, Local(4));

                Assert.Equal([Local(3), Local(4)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void CountIsPerScenario_NotPerArtcc() =>
        InRoot(
            2,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, "LOCAL_ONLY-1", 0, 3);
                SaveVersions(store, clock, "LOCAL_ONLY-2", 0, 3);

                Assert.Equal(2, Backups(root, "LOCAL_ONLY-1").Length);
                Assert.Equal(2, Backups(root, "LOCAL_ONLY-2").Length);
            }
        );

    [Theory]
    [InlineData("save")]
    [InlineData("import")]
    [InlineData("merge")]
    [InlineData("delete")]
    public void BackupWriteFails_LeavesTheCopyUntouched_AndThrows(string write) =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                string old = CopyOfIdA(store);
                Directory.CreateDirectory(Path.Combine(root, "_backups", Zoa));
                File.WriteAllText(BackupDir(root, IdA), "a file where the folder goes");
                byte[] sidecar = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);
                string edited = TrainingFixtures.WithNameSuffix(IdA, " (edited)");

                IOException ex = Assert.Throws<IOException>(() =>
                {
                    switch (write)
                    {
                        case "save":
                            store.SaveWorkingCopy(Zoa, IdA, edited);
                            break;
                        case "import":
                            store.ImportScenario(Zoa, edited, ImportIdChoice.KeepId, () => "UNUSED-1", null);
                            break;
                        case "merge":
                            _ = store.TryApplyMerge(Zoa, IdA, edited, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)));
                            break;
                        default:
                            store.DeleteWorkingCopy(Zoa, IdA);
                            break;
                    }
                });

                Assert.StartsWith($"Not written: the backup of {IdA} failed: ", ex.Message, StringComparison.Ordinal);
                Assert.Equal(old, store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(sidecar, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void Backups_AreNeverListedByLoad() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 3);

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.Equal(LocalId, Assert.Single(listing.WorkingCopies).Id);
                Assert.Empty(listing.Mirrors);
                Assert.All(listing.Problems, p => Assert.Equal("index.json", p.FileName));
            }
        );

    [Fact]
    public void Backups_Alone_DoNotCountAsScenarioFiles_ForAMissingIndex() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                SaveVersions(store, clock, LocalId, 0, 2);
                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));
                File.Delete(TrainingFixtures.IndexPath(root));
                Assert.NotEmpty(Backups(root, LocalId));

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.False(listing.IndexRebuilt);
                Assert.Empty(listing.Problems);
                Assert.Empty(listing.WorkingCopies);
            }
        );

    [Fact]
    public void ForeignFileInTheFolder_IsNotCompared_ListedOrPruned() =>
        InRoot(
            2,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(0));
                string folder = BackupDir(root, LocalId);
                Directory.CreateDirectory(folder);
                string keep = Path.Combine(folder, "keep.json");
                string early = Path.Combine(folder, "0-notes.json");
                File.WriteAllText(keep, Local(1));
                File.WriteAllText(early, "notes");
                clock.Advance(TimeSpan.FromSeconds(1));

                // The working copy now holds keep.json's text: were it the newest backup, no backup would be written.
                SaveVersions(store, clock, LocalId, 1, 4);

                Assert.True(File.Exists(keep));
                Assert.True(File.Exists(early));
                Assert.Equal(2, RealBackups(root, LocalId).Length);
                Assert.Equal([Local(2), Local(3)], RealBackups(root, LocalId).Select(File.ReadAllText));
            }
        );

    [Fact]
    public void Save_OverACopyWithABom_BacksItUpByteForByte() =>
        InRoot(
            10,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                byte[] withBom = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Local(2))];
                File.WriteAllBytes(TrainingFixtures.LocalPath(root, LocalId), withBom);
                clock.Advance(TimeSpan.FromSeconds(1));

                store.SaveWorkingCopy(Zoa, LocalId, Local(3));

                string backup = Assert.Single(Backups(root, LocalId));
                Assert.Equal(withBom, File.ReadAllBytes(backup));
            }
        );

    private static string SidecarBackupDir(string root, string id) => Path.Combine(BackupDir(root, id), "sidecar");

    private static string[] SidecarBackups(string root, string id) =>
        Directory.Exists(SidecarBackupDir(root, id)) ? [.. Directory.GetFiles(SidecarBackupDir(root, id)).Order(StringComparer.Ordinal)] : [];

    [Fact]
    public void Delete_BacksUpTheLocalScenarioSidecar_ThenDeletesIt() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                File.WriteAllText(sidecar, "{ \"liveSession\": true }");

                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));

                Assert.False(File.Exists(sidecar));
                string backup = Assert.Single(SidecarBackups(root, LocalId));
                Assert.Equal("20261128-093015-250.json", Path.GetFileName(backup));
                Assert.Equal("{ \"liveSession\": true }", File.ReadAllText(backup));
                Assert.Equal([Local(1)], BackupTexts(root, LocalId));
            }
        );

    [Fact]
    public void SessionSave_OverALocalScenarioSidecar_BacksTheSidecarUp_AndPrunesToTheCount() =>
        InRoot(
            2,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(0));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                for (int v = 1; v <= 3; v++)
                {
                    File.WriteAllText(sidecar, $"{{ \"v\": {v} }}");
                    clock.Advance(TimeSpan.FromSeconds(1));
                    var session = ScenarioEditSession.Open(store, Zoa, LocalId);
                    Assert.True(
                        session.EditSidecarOnly("Edit student lowest position", session.SidecarOnly.WithLowestPosition(AtcPositionLevel.Ground))
                    );
                    Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
                }

                Assert.Equal(["{ \"v\": 2 }", "{ \"v\": 3 }"], [.. SidecarBackups(root, LocalId).Select(File.ReadAllText)]);
                Assert.Contains("\"studentLowestPosition\": \"GND\"", File.ReadAllText(sidecar), StringComparison.Ordinal);
            }
        );

    [Fact]
    public void ImportKeepId_OverACopyWithALocalSidecar_BacksItUp_ThenWritesTheFilesSidecar() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                CopyOfIdA(store);
                string sidecar = store.GetScenarioSidecarPath(Zoa, IdA);
                File.WriteAllText(sidecar, "{ \"liveSession\": true }");

                ImportResult result = store.ImportScenario(
                    Zoa,
                    TrainingFixtures.WithNameSuffix(IdA, " (imported)"),
                    ImportIdChoice.KeepId,
                    () => "UNUSED-1",
                    "{ \"studentLowestPosition\": \"GND\" }"
                );

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(["{ \"liveSession\": true }"], [.. SidecarBackups(root, IdA).Select(File.ReadAllText)]);
                Assert.Equal("{ \"studentLowestPosition\": \"GND\" }", File.ReadAllText(sidecar));
            }
        );

    [Fact]
    public void ImportKeepId_OverACopyWithALocalSidecar_PlainJson_LeavesTheSidecar() =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                CopyOfIdA(store);
                string sidecar = store.GetScenarioSidecarPath(Zoa, IdA);
                File.WriteAllText(sidecar, "{ \"liveSession\": true }");

                store.ImportScenario(Zoa, TrainingFixtures.WithNameSuffix(IdA, " (imported)"), ImportIdChoice.KeepId, () => "UNUSED-1", null);

                Assert.Equal("{ \"liveSession\": true }", File.ReadAllText(sidecar));
            }
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportKeepId_WithASidecar_TheStraySidecarsBackupFails_WritesNoCopy(bool overMirror) =>
        InRoot(
            10,
            (root, store, _, _) =>
            {
                if (overMirror)
                {
                    store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                }

                string stray = store.GetScenarioSidecarPath(Zoa, IdA);
                Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
                File.WriteAllText(stray, "{ \"liveSession\": true }");
                string blocker = SidecarBackupDir(root, IdA);
                Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
                File.WriteAllText(blocker, "a file where the sidecar backups folder goes");

                Assert.ThrowsAny<IOException>(() =>
                    store.ImportScenario(Zoa, TrainingFixtures.WithNameSuffix(IdA, " (imported)"), ImportIdChoice.KeepId, () => "UNUSED-1", "{}")
                );

                Assert.False(File.Exists(store.GetWorkingCopyPath(Zoa, IdA)));
                Assert.Equal("{ \"liveSession\": true }", File.ReadAllText(stray));
            }
        );

    [Fact]
    public void CopyBackups_DoNotListSidecarBackups() =>
        InRoot(
            2,
            (root, store, clock, _) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(0));
                File.WriteAllText(store.GetScenarioSidecarPath(Zoa, LocalId), "{}");
                for (int v = 1; v <= 3; v++)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    store.BackUpLocalScenarioSidecar(Zoa, LocalId, force: false);
                    store.SaveWorkingCopy(Zoa, LocalId, Local(v));
                }

                Assert.Equal([Local(1), Local(2)], [.. RealBackups(root, LocalId).Where(File.Exists).Select(File.ReadAllText)]);
                Assert.Single(SidecarBackups(root, LocalId));
                Assert.Equal(LocalId, Assert.Single(store.Load(Zoa).WorkingCopies).Id);
            }
        );

    // A clock the test moves by hand.
    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
