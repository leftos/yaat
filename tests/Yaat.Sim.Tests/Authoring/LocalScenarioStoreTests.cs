using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="LocalScenarioStore"/> keeps an ARTCC's server mirror, working copies and index on disk. These pin the
/// refresh case table: a refresh never deletes or overwrites a working copy, a semantic server change replaces the
/// mirror and marks the copies, and every corrupt file is reported by name.
/// </summary>
public class LocalScenarioStoreTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string IdA = TrainingFixtures.IdA;
    private const string IdB = TrainingFixtures.IdB;

    private static readonly DateTime OldStamp = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static void InRoot(Action<string, LocalScenarioStore> body)
    {
        string root = TrainingFixtures.NewRoot();
        try
        {
            body(root, new LocalScenarioStore(root));
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    [Fact]
    public void Apply_NewServerScenario_WritesMirror_AddsIndexEntry_Downloaded() =>
        InRoot(
            (root, store) =>
            {
                string body = TrainingFixtures.Read(IdA);

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, body);

                Assert.Equal(ServerApplyOutcome.Added, result.Outcome);
                Assert.Equal(body, File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
                Assert.True(File.Exists(TrainingFixtures.IndexPath(root)));
                MirrorEntry entry = Assert.Single(store.Load(Zoa).Mirrors).Mirror;
                Assert.Equal(IdA, entry.Id);
                Assert.Equal(TrainingFixtures.NameOf(IdA), entry.Name);
                Assert.Equal(LocalScenarioStore.ComputeVersion(body), entry.Version);
                Assert.False(entry.GoneFromServer);
            }
        );

    [Fact]
    public void Apply_SameServerScenario_NoWorkingCopy_LeavesMirrorUntouched_Unchanged() =>
        InRoot(
            (root, store) =>
            {
                string mirror = TrainingFixtures.MirrorPath(root, IdA);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.SetLastWriteTimeUtc(mirror, OldStamp);

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                Assert.Equal(ServerApplyOutcome.Unchanged, result.Outcome);
                Assert.Equal(OldStamp, File.GetLastWriteTimeUtc(mirror));
                Assert.Empty(store.Load(Zoa).WorkingCopies);
            }
        );

    [Fact]
    public void Apply_SameServerScenario_WithWorkingCopy_LeavesBothUntouched_Unchanged() =>
        InRoot(
            (root, store) =>
            {
                string mirror = TrainingFixtures.MirrorPath(root, IdA);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.SetLastWriteTimeUtc(mirror, OldStamp);
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                Assert.Equal(ServerApplyOutcome.Unchanged, result.Outcome);
                Assert.Equal(OldStamp, File.GetLastWriteTimeUtc(mirror));
                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.Equal(IdA, copy.OriginId);
                Assert.False(copy.ServerChanged);
                Assert.False(copy.Modified);
            }
        );

    [Fact]
    public void Apply_ChangedServerScenario_NoWorkingCopy_ReplacesMirror_NewBaseVersion_Updated() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                string changed = TrainingFixtures.Changed(IdA);

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, changed);

                Assert.Equal(ServerApplyOutcome.Updated, result.Outcome);
                Assert.Equal(changed, File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
                MirrorEntry entry = Assert.Single(store.Load(Zoa).Mirrors).Mirror;
                Assert.Equal(LocalScenarioStore.ComputeVersion(changed), entry.Version);
                Assert.NotEqual(LocalScenarioStore.ComputeVersion(TrainingFixtures.Read(IdA)), entry.Version);
                Assert.Empty(Directory.GetFiles(Path.Combine(root, Zoa, "server"), "*.tmp"));
            }
        );

    [Fact]
    public void Apply_ChangedServerScenario_UneditedWorkingCopy_LeavesCopyByteForByte_MarksServerChanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, changed);

                Assert.Equal(ServerApplyOutcome.ServerChanged, result.Outcome);
                Assert.Equal(changed, File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.ServerChanged);
                Assert.False(copy.Modified);
            }
        );

    [Fact]
    public void Apply_ChangedServerScenario_EditedWorkingCopy_KeepsModified_MarksServerChanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).Modified);
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                Assert.Equal(ServerApplyOutcome.ServerChanged, result.Outcome);
                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.ServerChanged);
                Assert.True(copy.Modified);
            }
        );

    [Fact]
    public void MarkGone_NoWorkingCopy_KeepsMirror_FlagsGone_Missing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));

                MarkGoneResult result = store.MarkGoneFromServer(Zoa, [IdB]);

                Assert.Equal([IdA], result.Missing);
                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
                ArtccStoreListing listing = store.Load(Zoa);
                Assert.True(listing.Mirrors.Single(m => m.Mirror.Id == IdA).Mirror.GoneFromServer);
                Assert.False(listing.Mirrors.Single(m => m.Mirror.Id == IdB).Mirror.GoneFromServer);
            }
        );

    [Fact]
    public void MarkGone_WithWorkingCopy_KeepsBoth_FlagsGone_Missing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));

                MarkGoneResult result = store.MarkGoneFromServer(Zoa, []);

                Assert.Equal([IdA], result.Missing);
                Assert.True(File.Exists(TrainingFixtures.MirrorPath(root, IdA)));
                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                ArtccStoreListing listing = store.Load(Zoa);
                Assert.True(Assert.Single(listing.Mirrors).Mirror.GoneFromServer);
                Assert.Single(listing.WorkingCopies);
            }
        );

    [Fact]
    public void Refresh_LeavesLocalOnlyWorkingCopyUntouched() =>
        InRoot(
            (root, store) =>
            {
                const string LocalId = "LOCAL_ONLY-1";
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId));
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, LocalId));

                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));
                store.MarkGoneFromServer(Zoa, []);

                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, LocalId)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.Equal(LocalId, copy.Id);
                Assert.Null(copy.OriginId);
                Assert.False(copy.ServerChanged);
                Assert.False(copy.Corrupt);
            }
        );

    [Fact]
    public void Load_IndexMissing_RebuildsFromFilesAndSidecars_ReportsRebuilt() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));
                store.CreateWorkingCopy(Zoa, IdA);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));
                File.Delete(TrainingFixtures.IndexPath(root));

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(listing.IndexRebuilt);
                Assert.Contains(listing.Problems, p => p.FileName == "index.json");
                Assert.True(File.Exists(TrainingFixtures.IndexPath(root)));
                Assert.Equal([IdA, IdB], listing.Mirrors.Select(m => m.Mirror.Id));
                Assert.Equal(LocalScenarioStore.ComputeVersion(TrainingFixtures.Changed(IdA)), listing.Mirrors[0].Mirror.Version);
                WorkingCopyEntry copy = Assert.Single(listing.WorkingCopies);
                Assert.True(copy.ServerChanged);
                Assert.False(copy.Modified);
            }
        );

    [Fact]
    public void Load_IndexCorrupt_KeepsItAsCorruptCopy_Rebuilds_ReportsByName() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.IndexPath(root), "{ not json");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(listing.IndexRebuilt);
                Assert.Contains(listing.Problems, p => p.FileName == "index.json");
                string kept = Assert.Single(Directory.GetFiles(Path.Combine(root, Zoa), "index.json.corrupt-*"));
                Assert.Equal("{ not json", File.ReadAllText(kept));
                Assert.Equal(IdA, Assert.Single(listing.Mirrors).Mirror.Id);
                Assert.False(store.Load(Zoa).IndexRebuilt);
            }
        );

    [Fact]
    public void Apply_CorruptMirror_IsReplacedByFetchedBody_ReportsServerFile() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), "{ broken");

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                Assert.Equal(ServerApplyOutcome.Updated, result.Outcome);
                Assert.Contains(result.Problems, p => p.FileName == $"server/{IdA}.json");
                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
            }
        );

    [Fact]
    public void Load_CorruptWorkingCopy_IsListedCorrupt_NeverRewrittenOrDeleted() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string copyPath = TrainingFixtures.LocalPath(root, IdA);
                File.WriteAllText(copyPath, "[1, 2]");

                ArtccStoreListing listing = store.Load(Zoa);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));
                store.MarkGoneFromServer(Zoa, []);
                ArtccStoreListing after = store.Load(Zoa);

                Assert.True(Assert.Single(listing.WorkingCopies).Corrupt);
                Assert.Contains(listing.Problems, p => p.FileName == $"local/{IdA}.json");
                Assert.Equal("[1, 2]", File.ReadAllText(copyPath));
                Assert.True(Assert.Single(after.WorkingCopies).Corrupt);
            }
        );

    [Fact]
    public void Load_WorkingCopyWithARepeatedRootKey_IsListedCorrupt_WithTheReason() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(
                    TrainingFixtures.LocalPath(root, IdA),
                    """
                    {
                      "id": "A1",
                      "name": "Alpha",
                      "name": "Alpha again",
                      "artccId": "ZOA"
                    }
                    """
                );

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(Assert.Single(listing.WorkingCopies).Corrupt);
                Assert.Contains(
                    listing.Problems,
                    p =>
                        (p.FileName == $"local/{IdA}.json")
                        && p.Reason.Contains("not a scenario: the key \"name\" appears more than once at the top level", StringComparison.Ordinal)
                );
            }
        );

    [Fact]
    public void WorkingCopy_SemanticallyEqualServerReorder_DoesNotMarkChanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Reordered(IdA));

                Assert.Equal(ServerApplyOutcome.Unchanged, result.Outcome);
                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.False(copy.ServerChanged);
                Assert.False(copy.Modified);
            }
        );

    [Fact]
    public void Load_IndexWithNullEntry_IsRebuilt_ReportsTheIndex() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.IndexPath(root), """{"format":1,"mirrors":[null]}""");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(listing.IndexRebuilt);
                Assert.Contains(listing.Problems, p => p.FileName == "index.json");
                Assert.Equal(IdA, Assert.Single(listing.Mirrors).Mirror.Id);
            }
        );

    [Fact]
    public void Load_ChecksMirrorFilesAgainstTheIndex_ReportsEachMismatch() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), "{ broken");
                File.Delete(TrainingFixtures.MirrorPath(root, IdB));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), TrainingFixtures.WithId(IdA, idC));

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.False(listing.IndexRebuilt);
                Assert.Contains(listing.Problems, p => p.FileName == $"server/{IdA}.json");
                Assert.Contains(listing.Problems, p => p.FileName == $"server/{IdB}.json");
                Assert.Contains(listing.Problems, p => p.FileName == $"server/{idC}.json");
                Assert.True(listing.Mirrors.Single(m => m.Mirror.Id == IdA).Corrupt);
                Assert.True(listing.Mirrors.Single(m => m.Mirror.Id == IdB).Corrupt);
                Assert.False(listing.Mirrors.Single(m => m.Mirror.Id == idC).Corrupt);
                ArtccStoreListing again = store.Load(Zoa);
                Assert.DoesNotContain(again.Problems, p => p.FileName == $"server/{idC}.json");
                Assert.Contains(again.Mirrors, m => m.Mirror.Id == idC);
            }
        );

    [Fact]
    public void Apply_CorruptMirror_RefetchedAtTheCopysBase_IsUpdated_NotServerChanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), "{ broken");

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                Assert.Equal(ServerApplyOutcome.Updated, result.Outcome);
                Assert.False(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
            }
        );

    [Fact]
    public void Apply_ChangedServerScenario_OrphanSidecar_IsAProblem_NotAWorkingCopy() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.Delete(TrainingFixtures.LocalPath(root, IdA));

                ServerApplyResult result = store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));
                ArtccStoreListing listing = store.Load(Zoa);

                Assert.Equal(ServerApplyOutcome.Updated, result.Outcome);
                Assert.Contains(result.Problems, p => p.FileName == $"local/{IdA}.meta.json");
                Assert.Empty(listing.WorkingCopies);
                Assert.Contains(listing.Problems, p => p.FileName == $"local/{IdA}.meta.json");
            }
        );

    [Fact]
    public void Load_CorruptMirror_TheIndexKeepsNoCorruptFlag() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), "{ broken");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(Assert.Single(listing.Mirrors).Corrupt);
                Assert.DoesNotContain("\"corrupt\"", File.ReadAllText(TrainingFixtures.IndexPath(root)), StringComparison.OrdinalIgnoreCase);
            }
        );

    [Fact]
    public void Load_IndexVersionBehindTheMirrorText_IsCorrected() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                string changed = TrainingFixtures.Changed(IdA);

                // As a crash between the mirror write and the index save leaves it.
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), changed);

                ArtccStoreListing listing = store.Load(Zoa);

                string expected = LocalScenarioStore.ComputeVersion(changed);
                Assert.Empty(listing.Problems);
                Assert.Equal(expected, Assert.Single(listing.Mirrors).Mirror.Version);
                Assert.Contains(expected, File.ReadAllText(TrainingFixtures.IndexPath(root)), StringComparison.Ordinal);
            }
        );

    [Fact]
    public void Load_MirrorHoldingAnotherScenario_IsReportedAndListedCorrupt() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), TrainingFixtures.Read(IdB));

                ArtccStoreListing listing = store.Load(Zoa);

                StoreProblem problem = Assert.Single(listing.Problems, p => p.FileName == $"server/{IdA}.json");
                Assert.Equal($"holds scenario {IdB}, not {IdA}", problem.Reason);
                Assert.True(Assert.Single(listing.Mirrors).Corrupt);
            }
        );

    [Fact]
    public void Load_LockedMirror_IsReportedByName_TheRestListed() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));
                ArtccStoreListing listing;
                using (new FileStream(TrainingFixtures.MirrorPath(root, IdA), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    listing = store.Load(Zoa);
                }

                Assert.Contains(listing.Problems, p => p.FileName == $"server/{IdA}.json");
                Assert.True(listing.Mirrors.Single(m => m.Mirror.Id == IdA).Corrupt);
                Assert.False(listing.Mirrors.Single(m => m.Mirror.Id == IdB).Corrupt);
            }
        );

    [Theory]
    [InlineData("250.0", "250")]
    [InlineData("250.0", "2.5e2")]
    [InlineData("250.0", "250.000")]
    [InlineData("-0", "0")]
    [InlineData("0", "-0.0")]
    public void WorkingCopy_SameNumberSpelledOtherwise_IsNotModified(string serverText, string copyText) =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.WithAltitudeText(IdA, serverText));
                store.CreateWorkingCopy(Zoa, IdA);

                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithAltitudeText(IdA, copyText));

                Assert.False(Assert.Single(store.Load(Zoa).WorkingCopies).Modified);
            }
        );

    [Fact]
    public void WorkingCopy_OtherNumberValue_IsModified() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.WithAltitudeText(IdA, "250.0"));
                store.CreateWorkingCopy(Zoa, IdA);

                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithAltitudeText(IdA, "250.5"));

                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).Modified);
            }
        );

    [Theory]
    [InlineData("CON")]
    [InlineData("prn")]
    [InlineData("Aux")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("com9")]
    [InlineData("LPT1")]
    [InlineData("lpt9")]
    public void IsValidId_RefusesWindowsReservedDeviceNames(string id) => Assert.False(LocalScenarioStore.IsValidId(id));

    [Theory]
    [InlineData("CONX")]
    [InlineData("COM10")]
    [InlineData("ZOA")]
    public void IsValidId_AcceptsNamesThatOnlyLookReserved(string id) => Assert.True(LocalScenarioStore.IsValidId(id));

    [Fact]
    public void Load_BackupsFolderName_IsRefusedAsAnArtcc() =>
        InRoot(
            (_, store) =>
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(() => store.Load("_backups"));

                Assert.Equal("artccId", ex.ParamName);
            }
        );

    [Fact]
    public void Load_UnindexedMirrorHoldingAnotherScenario_IsReported_NotListed_NotAdded() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), TrainingFixtures.Read(IdA));
                string indexBefore = File.ReadAllText(TrainingFixtures.IndexPath(root));
                string reason = $"not in the index; holds scenario {IdA}, not {idC}";

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.False(listing.IndexRebuilt);
                Assert.Equal(reason, Assert.Single(listing.Problems, p => p.FileName == $"server/{idC}.json").Reason);
                Assert.DoesNotContain(listing.Mirrors, m => m.Mirror.Id == idC);
                Assert.Equal(indexBefore, File.ReadAllText(TrainingFixtures.IndexPath(root)));
                Assert.Equal(reason, Assert.Single(store.Load(Zoa).Problems, p => p.FileName == $"server/{idC}.json").Reason);
            }
        );

    [Fact]
    public void Load_UnindexedMalformedMirror_IsReported_NotListed() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), "{ broken");
                string indexBefore = File.ReadAllText(TrainingFixtures.IndexPath(root));

                ArtccStoreListing listing = store.Load(Zoa);

                StoreProblem problem = Assert.Single(listing.Problems, p => p.FileName == $"server/{idC}.json");
                Assert.StartsWith("not in the index; not a scenario: malformed JSON (", problem.Reason, StringComparison.Ordinal);
                Assert.DoesNotContain(listing.Mirrors, m => m.Mirror.Id == idC);
                Assert.Equal(indexBefore, File.ReadAllText(TrainingFixtures.IndexPath(root)));
            }
        );

    [Fact]
    public void Load_UnindexedMirrorWithNoName_IsReported_NotListed() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), "{\"id\":\"" + idC + "\"}");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.Equal(
                    "not in the index; not a scenario: it has no id or no name",
                    Assert.Single(listing.Problems, p => p.FileName == $"server/{idC}.json").Reason
                );
                Assert.DoesNotContain(listing.Mirrors, m => m.Mirror.Id == idC);
            }
        );

    [Fact]
    public void Load_UnindexedLockedMirror_IsReported_ThenAddedOnceUnlocked() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), TrainingFixtures.WithId(IdA, idC));
                ArtccStoreListing listing;
                using (new FileStream(TrainingFixtures.MirrorPath(root, idC), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    listing = store.Load(Zoa);
                }

                Assert.StartsWith(
                    "not in the index; unreadable: ",
                    Assert.Single(listing.Problems, p => p.FileName == $"server/{idC}.json").Reason,
                    StringComparison.Ordinal
                );
                Assert.DoesNotContain(listing.Mirrors, m => m.Mirror.Id == idC);

                ArtccStoreListing after = store.Load(Zoa);

                Assert.Equal("not in the index; added to it", Assert.Single(after.Problems, p => p.FileName == $"server/{idC}.json").Reason);
                Assert.Contains(after.Mirrors, m => m.Mirror.Id == idC);
            }
        );

    [Theory]
    [InlineData("bad name.json")]
    public void Load_UnindexedMirrorWithAnInvalidFileName_IsReported_NotRead(string fileName) =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(Path.Combine(root, Zoa, "server", fileName), "{ broken");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.Equal(
                    "not in the index; the file name is not a valid scenario id",
                    Assert.Single(listing.Problems, p => p.FileName == $"server/{fileName}").Reason
                );
                Assert.DoesNotContain(listing.Mirrors, m => m.Mirror.Id == Path.GetFileNameWithoutExtension(fileName));
            }
        );

    [Fact]
    public void Load_IndexMissing_RebuildReportsBadMirrorsWithoutTheNotInIndexPrefix() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                string idD = IdA + "-D";
                string idE = IdA + "-E";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.Delete(TrainingFixtures.IndexPath(root));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idD), TrainingFixtures.WithId(IdA, idD));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idE), "{ broken");
                ArtccStoreListing listing;
                using (new FileStream(TrainingFixtures.MirrorPath(root, idD), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    listing = store.Load(Zoa);
                }

                Assert.True(listing.IndexRebuilt);
                Assert.Equal($"holds scenario {IdA}, not {idC}", Assert.Single(listing.Problems, p => p.FileName == $"server/{idC}.json").Reason);
                Assert.StartsWith(
                    "unreadable: ",
                    Assert.Single(listing.Problems, p => p.FileName == $"server/{idD}.json").Reason,
                    StringComparison.Ordinal
                );
                Assert.StartsWith(
                    "not a scenario: malformed JSON (",
                    Assert.Single(listing.Problems, p => p.FileName == $"server/{idE}.json").Reason,
                    StringComparison.Ordinal
                );
                Assert.DoesNotContain(listing.Problems, p => p.Reason.Contains("not in the index", StringComparison.Ordinal));
                Assert.DoesNotContain(listing.Problems, p => p.Reason.Contains("added to it", StringComparison.Ordinal));
                Assert.Equal([IdA], listing.Mirrors.Select(m => m.Mirror.Id));
                Assert.DoesNotContain(idC, File.ReadAllText(TrainingFixtures.IndexPath(root)), StringComparison.Ordinal);
            }
        );

    [Fact]
    public void Load_UnindexedMismatchBesideAGoodIndexedMirror_LeavesTheGoodOneAlone() =>
        InRoot(
            (root, store) =>
            {
                string idC = IdA + "-C";
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.ApplyServerBody(Zoa, IdB, TrainingFixtures.Read(IdB));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, idC), TrainingFixtures.Read(IdA));
                string indexBefore = File.ReadAllText(TrainingFixtures.IndexPath(root));

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.False(listing.IndexRebuilt);
                Assert.Contains(listing.Problems, p => p.FileName == $"server/{idC}.json");
                Assert.Equal([IdA, IdB], listing.Mirrors.Select(m => m.Mirror.Id));
                Assert.All(listing.Mirrors, m => Assert.False(m.Corrupt));
                Assert.Equal(indexBefore, File.ReadAllText(TrainingFixtures.IndexPath(root)));
            }
        );

    [Fact]
    public void Store_RefusesRootUnderCache()
    {
        string underCache = YaatPaths.Combine("cache", "scenarios");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new LocalScenarioStore(underCache));

        Assert.Contains(Path.GetFullPath(underCache), ex.Message, StringComparison.Ordinal);
    }

    private static readonly DateTimeOffset ExportedAt = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RecordExport_ClearsUnexportedChanges_ALaterDifferentSaveSetsIt() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                WorkingCopyEntry edited = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(edited.UnexportedChanges);
                Assert.Null(edited.LastExport);

                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));

                WorkingCopyEntry exported = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.False(exported.UnexportedChanges);
                Assert.Equal(ExportedAt, exported.LastExport);
                Assert.True(exported.Modified);

                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.Reorder(TrainingFixtures.WithNameSuffix(IdA, " (my edit)")));
                Assert.False(Assert.Single(store.Load(Zoa).WorkingCopies).UnexportedChanges);

                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (second edit)"));
                WorkingCopyEntry again = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(again.UnexportedChanges);
                Assert.Equal(ExportedAt, again.LastExport);
            }
        );

    private const string ScenarioSidecarText = "{\n  \"liveSession\": true\n}\n";

    [Fact]
    public void RecordExport_WithAScenarioSidecar_ClearsUnexportedChanges() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(store.GetScenarioSidecarPath(Zoa, IdA), ScenarioSidecarText);

                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));

                WorkingCopyEntry exported = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.False(exported.UnexportedChanges);
                Assert.Equal(ExportedAt, exported.LastExport);
            }
        );

    [Fact]
    public void RecordExport_ThenTheScenarioSidecarAloneEdited_ReadsAsUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string sidecarPath = store.GetScenarioSidecarPath(Zoa, IdA);
                File.WriteAllText(sidecarPath, ScenarioSidecarText);
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));

                File.WriteAllText(sidecarPath, "{\n  \"liveSession\": false\n}\n");

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void RecordExport_ThenAScenarioSidecarAdded_ReadsAsUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));
                Assert.False(Assert.Single(store.Load(Zoa).WorkingCopies).UnexportedChanges);

                File.WriteAllText(store.GetScenarioSidecarPath(Zoa, IdA), ScenarioSidecarText);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void Load_NeverExportedLocalOnlyCopy_HasUnexportedChanges() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, IdB, TrainingFixtures.Read(IdB));

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);

                Assert.Null(copy.OriginId);
                Assert.False(copy.Modified);
                Assert.True(copy.UnexportedChanges);
                Assert.Null(copy.LastExport);
            }
        );

    [Fact]
    public void Load_UnmodifiedServerCopy_HasNoUnexportedChanges() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);

                Assert.False(copy.UnexportedChanges);
                Assert.Null(copy.LastExport);
            }
        );

    [Fact]
    public void Load_CorruptSidecar_ReadsAsNeverExported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));
                File.WriteAllText(TrainingFixtures.SidecarPath(root, IdA), "{ not json");

                ArtccStoreListing listing = store.Load(Zoa);

                WorkingCopyEntry copy = Assert.Single(listing.WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Null(copy.LastExport);
                Assert.Contains(listing.Problems, p => p.FileName == $"local/{IdA}.meta.json");
            }
        );

    [Fact]
    public void RecordExport_OfASourceASaveHasSinceChanged_StaysUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                ScenarioExportSource source = store.ReadExportSource(Zoa, IdA);

                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (saved after the read)"));
                store.RecordExport(Zoa, IdA, ExportedAt, source);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void RecordExport_OfTheSourceOnDisk_ClearsUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(store.GetScenarioSidecarPath(Zoa, IdA), ScenarioSidecarText);
                ScenarioExportSource source = store.ReadExportSource(Zoa, IdA);

                store.RecordExport(Zoa, IdA, ExportedAt, source);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.False(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void RecordExport_SidecarChangedSinceTheSourceRead_StaysUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string sidecarPath = store.GetScenarioSidecarPath(Zoa, IdA);
                File.WriteAllText(sidecarPath, ScenarioSidecarText);
                ScenarioExportSource source = store.ReadExportSource(Zoa, IdA);

                File.WriteAllText(sidecarPath, "{\n  \"liveSession\": false\n}\n");
                store.RecordExport(Zoa, IdA, ExportedAt, source);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void RecordExport_SidecarCreatedSinceTheSourceRead_StaysUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                ScenarioExportSource source = store.ReadExportSource(Zoa, IdA);

                File.WriteAllText(store.GetScenarioSidecarPath(Zoa, IdA), ScenarioSidecarText);
                store.RecordExport(Zoa, IdA, ExportedAt, source);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void RecordExport_SidecarDeletedSinceTheSourceRead_StaysUnexported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string sidecarPath = store.GetScenarioSidecarPath(Zoa, IdA);
                File.WriteAllText(sidecarPath, ScenarioSidecarText);
                ScenarioExportSource source = store.ReadExportSource(Zoa, IdA);

                File.Delete(sidecarPath);
                store.RecordExport(Zoa, IdA, ExportedAt, source);

                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.True(copy.UnexportedChanges);
                Assert.Equal(ExportedAt, copy.LastExport);
            }
        );

    [Fact]
    public void ReadExportSource_MissingCopy_Throws() =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<InvalidOperationException>(() => store.ReadExportSource(Zoa, IdA));

                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, IdA)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void RecordExport_MissingCopy_Throws() =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<InvalidOperationException>(() => store.RecordExport(Zoa, IdA, ExportedAt, new ScenarioExportSource("{}", null)));

                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void RecordExport_CorruptCopy_Throws_LeavesTheSidecar() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(TrainingFixtures.LocalPath(root, IdA), "{ not json");
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));

                Assert.Throws<InvalidOperationException>(() => store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA)));

                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void RecordExport_CorruptCopy_MessageNamesTheVerdictFirstAndThePathLast() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string path = TrainingFixtures.LocalPath(root, IdA);
                const string corrupt = "[1, 2]";
                File.WriteAllText(path, corrupt);
                string? reason = LocalScenarioStore.CheckScenario(corrupt, out _);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
                    store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA))
                );

                Assert.Equal($"No export was recorded: the working copy is corrupt, {reason} ({path}).", ex.Message);
            }
        );

    [Fact]
    public void RecordExport_CorruptSidecar_Throws_LeavesItByteForByte() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(TrainingFixtures.SidecarPath(root, IdA), "{ not json");
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
                    store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA))
                );

                Assert.StartsWith("No export was recorded: the sidecar is corrupt, ", ex.Message);
                Assert.EndsWith($" (local/{IdA}.meta.json).", ex.Message);
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void RecordExport_MissingSidecar_WritesALocalOnlyOneWithTheExport() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.Delete(TrainingFixtures.SidecarPath(root, IdA));

                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));

                Assert.True(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.Null(copy.OriginId);
                Assert.Null(copy.BaseVersion);
                Assert.Equal(ExportedAt, copy.LastExport);
                Assert.False(copy.UnexportedChanges);
            }
        );

    [Fact]
    public void RecordExport_LeavesOriginAndBaseUnchanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                JsonObject before = JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, IdA)))!.AsObject();

                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));

                JsonObject after = JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, IdA)))!.AsObject();
                Assert.True(JsonNode.DeepEquals(before["originId"], after["originId"]));
                Assert.True(JsonNode.DeepEquals(before["baseVersion"], after["baseVersion"]));
                Assert.True(JsonNode.DeepEquals(before["baseContentHash"], after["baseContentHash"]));

                Assert.NotNull(after["lastExportHash"]);
                Assert.NotNull(after["lastExport"]);
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.Equal(IdA, copy.OriginId);
                Assert.True(copy.Modified);
                Assert.False(copy.ServerChanged);
            }
        );

    private static string BasePath(string root, string id) => Path.Combine(root, Zoa, "local", id + ".base");

    [Fact]
    public void CreateWorkingCopy_WritesTheBaseText() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                store.CreateWorkingCopy(Zoa, IdA);

                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(BasePath(root, IdA)));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
            }
        );

    [Fact]
    public void CreateWorkingCopy_CorruptMirror_MessageNamesTheVerdictFirstAndThePathLast() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                string mirrorPath = TrainingFixtures.MirrorPath(root, IdA);
                const string corrupt = "[1, 2]";
                File.WriteAllText(mirrorPath, corrupt);
                string? reason = LocalScenarioStore.CheckScenario(corrupt, out _);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => store.CreateWorkingCopy(Zoa, IdA));

                Assert.Equal($"The server copy is corrupt, {reason} ({mirrorPath}).", ex.Message);
            }
        );

    [Fact]
    public void ReDownload_ChangedServerScenario_KeepsTheCopysBaseText() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
            }
        );

    [Fact]
    public void DeleteWorkingCopy_RemovesTheBaseFile() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                Assert.True(File.Exists(BasePath(root, IdA)));

                Assert.True(store.DeleteWorkingCopy(Zoa, IdA));

                Assert.False(File.Exists(BasePath(root, IdA)));
                Assert.Null(store.ReadBaseText(Zoa, IdA));
            }
        );

    [Fact]
    public void ListWorkingCopies_NeverListsTheBaseFile() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.True(File.Exists(BasePath(root, IdA)));
                Assert.Equal([IdA], listing.WorkingCopies.Select(c => c.Id));
                Assert.Empty(listing.Problems);
            }
        );

    [Fact]
    public void DuplicateWorkingCopy_HasNoBaseText() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                store.DuplicateWorkingCopy(Zoa, IdA, IdB);

                Assert.Null(store.ReadBaseText(Zoa, IdB));
                Assert.False(File.Exists(BasePath(root, IdB)));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
            }
        );

    [Fact]
    public void ReadBaseText_CopyMadeWithoutBase_ReturnsNull() =>
        InRoot(
            (root, store) =>
            {
                const string LocalId = "LOCAL_ONLY-1";
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));

                Assert.Null(store.ReadBaseText(Zoa, LocalId));
            }
        );

    [Fact]
    public void ApplyMerge_SavesTextRecordsNewBaseAndClearsServerChanged() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
                string merged = TrainingFixtures.WithNameSuffix(IdA, " (merged)");

                Assert.Equal(
                    WorkingCopySaveStatus.Saved,
                    store.TryApplyMerge(Zoa, IdA, merged, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))).Status
                );

                Assert.Equal(merged, store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(changed, store.ReadBaseText(Zoa, IdA));
                Assert.Equal(FreshBaseContentHash(changed), BaseContentHashOf(root, IdA));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.False(copy.ServerChanged);
                Assert.True(copy.Modified);
            }
        );

    [Fact]
    public void ApplyMerge_MergedTextWithOlderEditorNulls_IsStoredRepaired() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                JsonObject merged = JsonNode.Parse(TrainingFixtures.WithNameSuffix(IdA, " (merged)"))!.AsObject();
                merged["aircraft"]![0]!["presetCommands"] = JsonNode.Parse("""[{"id": "preset-1", "command": "FH 010", "timeOffset": null}]""");

                Assert.Equal(
                    WorkingCopySaveStatus.Saved,
                    store.TryApplyMerge(Zoa, IdA, merged.ToJsonString(), changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))).Status
                );

                JsonNode stored = JsonNode.Parse(store.ReadWorkingCopyText(Zoa, IdA))!;
                Assert.Equal(0, stored["aircraft"]![0]!["presetCommands"]![0]!["timeOffset"]!.GetValue<int>());
            }
        );

    [Fact]
    public void ApplyMerge_KeepsTheExportRecord() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                JsonObject before = JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, IdA)))!.AsObject();
                string merged = TrainingFixtures.WithNameSuffix(IdA, " (merged)");

                Assert.Equal(
                    WorkingCopySaveStatus.Saved,
                    store.TryApplyMerge(Zoa, IdA, merged, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))).Status
                );

                JsonObject after = JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, IdA)))!.AsObject();
                Assert.True(JsonNode.DeepEquals(before["lastExport"], after["lastExport"]));
                Assert.True(JsonNode.DeepEquals(before["lastExportHash"], after["lastExportHash"]));
                WorkingCopyEntry copy = Assert.Single(store.Load(Zoa).WorkingCopies);
                Assert.Equal(ExportedAt, copy.LastExport);
                Assert.True(copy.UnexportedChanges);
                Assert.False(copy.ServerChanged);
            }
        );

    [Fact]
    public void TryApplyMerge_MineChangedOnDisk_WritesNothing_ReportsTheCurrentStamp() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string copyPath = TrainingFixtures.LocalPath(root, IdA);
                string seen = ScenarioFileStamp.OfFile(copyPath);
                File.WriteAllText(copyPath, TrainingFixtures.WithNameSuffix(IdA, " (outside edit)"));
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                byte[] copyBefore = File.ReadAllBytes(copyPath);
                byte[] metaBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                byte[]? baseBefore = BaseBytes(root, IdA);
                string[] backupsBefore = BackupFiles(root);

                WorkingCopySaveResult result = store.TryApplyMerge(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (merged)"), changed, seen);

                Assert.Equal(WorkingCopySaveStatus.ChangedOnDisk, result.Status);
                Assert.Equal(ScenarioFileStamp.OfFile(copyPath), result.Stamp);
                Assert.Equal(copyBefore, File.ReadAllBytes(copyPath));
                Assert.Equal(metaBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
                Assert.Equal(baseBefore, BaseBytes(root, IdA));
                Assert.Equal(backupsBefore, BackupFiles(root));
                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
            }
        );

    [Fact]
    public void TryApplyMerge_MineAsTheMergeReadIt_WritesAsApplyMergeDoes() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.SaveWorkingCopy(Zoa, IdA, TrainingFixtures.WithNameSuffix(IdA, " (my edit)"));
                string seen = ScenarioFileStamp.OfFile(TrainingFixtures.LocalPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                string merged = TrainingFixtures.WithNameSuffix(IdA, " (merged)");

                WorkingCopySaveResult result = store.TryApplyMerge(Zoa, IdA, merged, changed, seen);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(merged), result.Stamp);
                Assert.Equal(merged, store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(changed, store.ReadBaseText(Zoa, IdA));
                Assert.Equal(FreshBaseContentHash(changed), BaseContentHashOf(root, IdA));
                Assert.False(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
            }
        );

    // The base text file's bytes; null when there is none.
    private static byte[]? BaseBytes(string root, string id) => File.Exists(BasePath(root, id)) ? File.ReadAllBytes(BasePath(root, id)) : null;

    // Every file under the store's backups folder, in order; empty when there is none.
    private static string[] BackupFiles(string root)
    {
        string backups = Path.Combine(root, "_backups");
        return Directory.Exists(backups)
            ? [.. Directory.EnumerateFiles(backups, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)]
            : [];
    }

    [Fact]
    public void ApplyMerge_NoWorkingCopy_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, changed, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, IdA)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
                Assert.False(File.Exists(BasePath(root, IdA)));
            }
        );

    [Fact]
    public void ApplyMerge_UnreadableMergedJson_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, "{ not json", changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void ApplyMerge_UnreadableBaseText_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string merged = TrainingFixtures.WithNameSuffix(IdA, " (merged)");

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, merged, "[1, 2]", ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void ApplyMerge_CopyWithoutSidecar_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.Delete(TrainingFixtures.SidecarPath(root, IdA));
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(
                        Zoa,
                        IdA,
                        TrainingFixtures.WithNameSuffix(IdA, " (merged)"),
                        changed,
                        ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))
                    )
                );

                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(BasePath(root, IdA)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    private static string BaseContentHashOf(string root, string id) =>
        JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, id)))!["baseContentHash"]!.GetValue<string>();

    // The base content hash a working copy of this server text records when it is created fresh: the rule ApplyMerge's
    // new base must follow.
    private static string FreshBaseContentHash(string serverText)
    {
        string root = TrainingFixtures.NewRoot();
        try
        {
            var store = new LocalScenarioStore(root);
            store.ApplyServerBody(Zoa, IdA, serverText);
            store.CreateWorkingCopy(Zoa, IdA);
            return BaseContentHashOf(root, IdA);
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    [Fact]
    public void ApplyMerge_LocalOnlyCopy_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                const string LocalId = "LOCAL_ONLY-1";
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId));
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, LocalId));
                string baseText = TrainingFixtures.Read(IdB);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(
                        Zoa,
                        LocalId,
                        TrainingFixtures.WithId(IdB, LocalId),
                        baseText,
                        ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, LocalId))
                    )
                );

                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, LocalId)));
                Assert.False(File.Exists(BasePath(root, LocalId)));
            }
        );

    [Fact]
    public void ApplyMerge_CorruptWorkingCopy_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(TrainingFixtures.LocalPath(root, IdA), "[1, 2]");
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);

                Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, changed, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.Equal("[1, 2]", File.ReadAllText(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );

    [Fact]
    public void ApplyMerge_CorruptWorkingCopy_MessageNamesTheVerdictFirstAndThePathLast() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string path = TrainingFixtures.LocalPath(root, IdA);
                const string corrupt = "[1, 2]";
                File.WriteAllText(path, corrupt);
                string? reason = LocalScenarioStore.CheckScenario(corrupt, out _);
                string changed = TrainingFixtures.Changed(IdA);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, changed, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.Equal($"Nothing was written: the working copy is corrupt, {reason} ({path}).", ex.Message);
            }
        );

    [Fact]
    public void ApplyMerge_CorruptSidecar_ThrowsAndWritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(TrainingFixtures.SidecarPath(root, IdA), "{ not json");
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                byte[] copyBefore = File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA));
                string changed = TrainingFixtures.Changed(IdA);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
                    store.TryApplyMerge(Zoa, IdA, changed, changed, ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA)))
                );

                Assert.StartsWith("Nothing was written: the sidecar is corrupt, ", ex.Message);
                Assert.EndsWith($" (local/{IdA}.meta.json).", ex.Message);
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
                Assert.Equal(copyBefore, File.ReadAllBytes(TrainingFixtures.LocalPath(root, IdA)));
                Assert.Equal(TrainingFixtures.Read(IdA), File.ReadAllText(BasePath(root, IdA)));
            }
        );

    [Fact]
    public void ReadBaseText_BaseOutOfStepWithSidecar_ReturnsNull() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.WriteAllText(BasePath(root, IdA), TrainingFixtures.Changed(IdA));

                Assert.Null(store.ReadBaseText(Zoa, IdA));
            }
        );

    [Fact]
    public void LocalOnlyCopy_WrittenOverALeftoverBaseFile_HasNoBaseText() =>
        InRoot(
            (root, store) =>
            {
                const string LocalId = "LOCAL_ONLY-1";
                Directory.CreateDirectory(Path.Combine(root, Zoa, "local"));
                File.WriteAllText(BasePath(root, LocalId), TrainingFixtures.Read(IdA));

                store.CreateLocalScenario(Zoa, TrainingFixtures.Read(IdB), LocalId);

                Assert.False(File.Exists(BasePath(root, LocalId)));
                Assert.Null(store.ReadBaseText(Zoa, LocalId));
            }
        );

    [Fact]
    public void ReDownload_CopyWithoutBaseText_IsNotBackfilled() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                File.Delete(BasePath(root, IdA));
                Assert.Null(store.ReadBaseText(Zoa, IdA));

                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                Assert.Null(store.ReadBaseText(Zoa, IdA));
                Assert.False(File.Exists(BasePath(root, IdA)));
                Assert.True(Assert.Single(store.Load(Zoa).WorkingCopies).ServerChanged);
            }
        );
}
