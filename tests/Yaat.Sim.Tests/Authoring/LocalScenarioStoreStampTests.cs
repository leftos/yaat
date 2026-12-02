using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="LocalScenarioStore.TrySaveWorkingCopy"/> writes a working copy only when the file on disk still has the stamp
/// the caller last saw, deciding before the backup and the first byte, and returns the copy's new stamp.
/// </summary>
public class LocalScenarioStoreStampTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string IdA = TrainingFixtures.IdA;
    private const string IdB = TrainingFixtures.IdB;
    private const string LocalId = "LOCAL_ONLY-1";

    private static void InRoot(int kept, Action<string, LocalScenarioStore> body)
    {
        string root = TrainingFixtures.NewRoot();
        try
        {
            body(root, new LocalScenarioStore(root, TimeProvider.System, () => kept, null));
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
        }
    }

    private static string Local(int version) => TrainingFixtures.SuffixName(TrainingFixtures.WithId(IdB, LocalId), $" v{version}");

    private static bool HasBackups(string root) =>
        Directory.Exists(Path.Combine(root, "_backups"))
        && Directory.EnumerateFiles(Path.Combine(root, "_backups"), "*", SearchOption.AllDirectories).Any();

    [Fact]
    public void TrySave_SameStamp_Saves_ReturnsTheStampOfTheText() =>
        InRoot(
            3,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string stamp = ScenarioFileStamp.OfFile(TrainingFixtures.LocalPath(root, LocalId));

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), stamp, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(Local(2)), result.Stamp);
                Assert.Equal(Local(2), store.ReadWorkingCopyText(Zoa, LocalId));
            }
        );

    [Theory]
    [InlineData(3)]
    [InlineData(0)]
    public void TrySave_OtherStamp_RefusesBeforeTheBackupAndTheFirstByte(int kept) =>
        InRoot(
            kept,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string path = TrainingFixtures.LocalPath(root, LocalId);
                File.WriteAllText(path, Local(9));
                byte[] before = File.ReadAllBytes(path);

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), ScenarioFileStamp.Of(Local(1)), forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.ChangedOnDisk, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(Local(9)), result.Stamp);
                Assert.Equal(before, File.ReadAllBytes(path));
                Assert.False(HasBackups(root));
            }
        );

    [Fact]
    public void TrySave_ForcedBackupAtZero_TakesOne_NotPrunedBySameSave() =>
        InRoot(
            0,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string stamp = ScenarioFileStamp.OfFile(TrainingFixtures.LocalPath(root, LocalId));

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), stamp, forceBackup: true);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                string backup = Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "_backups"), "*.json", SearchOption.AllDirectories));
                Assert.Equal(Local(1), File.ReadAllText(backup));
            }
        );

    [Fact]
    public void TrySave_UnforcedAtZero_TakesNoBackup() =>
        InRoot(
            0,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string stamp = ScenarioFileStamp.OfFile(TrainingFixtures.LocalPath(root, LocalId));

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), stamp, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                Assert.False(HasBackups(root));
            }
        );

    [Fact]
    public void TrySave_NoFile_AbsentExpected_Saves() =>
        InRoot(
            3,
            (root, store) =>
            {
                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(1), ScenarioFileStamp.Absent, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(Local(1)), result.Stamp);
                Assert.Equal(Local(1), store.ReadWorkingCopyText(Zoa, LocalId));
            }
        );

    [Fact]
    public void TrySave_NoFile_StampExpected_Refuses() =>
        InRoot(
            3,
            (root, store) =>
            {
                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), ScenarioFileStamp.Of(Local(1)), forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.ChangedOnDisk, result.Status);
                Assert.Equal(ScenarioFileStamp.Absent, result.Stamp);
                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, LocalId)));
            }
        );

    [Fact]
    public void TrySave_FilePresent_AbsentExpected_Refuses() =>
        InRoot(
            3,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                byte[] before = File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId));

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), ScenarioFileStamp.Absent, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.ChangedOnDisk, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(Local(1)), result.Stamp);
                Assert.Equal(before, File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.False(HasBackups(root));
            }
        );

    [Fact]
    public void TrySave_FileRewrittenWithOnlyABom_StillMatches() =>
        InRoot(
            3,
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, Local(1));
                string path = TrainingFixtures.LocalPath(root, LocalId);
                string stamp = ScenarioFileStamp.OfFile(path);
                File.WriteAllText(path, Local(1), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), stamp, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                Assert.Equal(Local(2), store.ReadWorkingCopyText(Zoa, LocalId));
            }
        );

    [Fact]
    public void TrySave_FileRewrittenWithOtherLineEndings_Refuses() =>
        InRoot(
            3,
            (root, store) =>
            {
                string text = "{\n" + Local(1)[1..^1] + "\n}\n";
                store.SaveWorkingCopy(Zoa, LocalId, text);
                string path = TrainingFixtures.LocalPath(root, LocalId);
                string stamp = ScenarioFileStamp.OfFile(path);
                string swapped = text.Contains("\r\n", StringComparison.Ordinal)
                    ? text.Replace("\r\n", "\n", StringComparison.Ordinal)
                    : text.Replace("\n", "\r\n", StringComparison.Ordinal);
                Assert.NotEqual(text, swapped);
                File.WriteAllText(path, swapped);

                WorkingCopySaveResult result = store.TrySaveWorkingCopy(Zoa, LocalId, Local(2), stamp, forceBackup: false);

                Assert.Equal(WorkingCopySaveStatus.ChangedOnDisk, result.Status);
                Assert.Equal(ScenarioFileStamp.Of(swapped), result.Stamp);
                Assert.Equal(swapped, File.ReadAllText(path));
            }
        );

    [Fact]
    public void ApplyMerge_ReturnsTheStampOfTheRepairedText() =>
        InRoot(
            3,
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string changed = TrainingFixtures.Changed(IdA);
                store.ApplyServerBody(Zoa, IdA, changed);
                JsonObject merged = JsonNode.Parse(TrainingFixtures.WithNameSuffix(IdA, " (merged)"))!.AsObject();
                merged["aircraft"]![0]!["presetCommands"] = JsonNode.Parse("""[{"id": "preset-1", "command": "FH 010", "timeOffset": null}]""");
                string mergedText = merged.ToJsonString();

                WorkingCopySaveResult result = store.TryApplyMerge(
                    Zoa,
                    IdA,
                    mergedText,
                    changed,
                    ScenarioFileStamp.OfFile(store.GetWorkingCopyPath(Zoa, IdA))
                );
                Assert.Equal(WorkingCopySaveStatus.Saved, result.Status);
                string stamp = result.Stamp;

                Assert.Equal(ScenarioFileStamp.OfFile(TrainingFixtures.LocalPath(root, IdA)), stamp);
                Assert.NotEqual(ScenarioFileStamp.Of(mergedText), stamp);
            }
        );
}
