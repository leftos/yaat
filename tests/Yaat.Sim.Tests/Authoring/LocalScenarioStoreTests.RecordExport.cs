using Xunit;
using Yaat.Sim.Authoring;

namespace Yaat.Sim.Tests.Authoring;

public partial class LocalScenarioStoreTests
{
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

                Assert.StartsWith(LocalScenarioStore.ExportUnmarkedText, ex.Message, StringComparison.Ordinal);
                Assert.EndsWith($"{reason} ({path}).", ex.Message, StringComparison.Ordinal);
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

                Assert.StartsWith(LocalScenarioStore.ExportUnmarkedText, ex.Message, StringComparison.Ordinal);
                Assert.EndsWith($" (local/{IdA}.meta.json).", ex.Message);
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
            }
        );
}
