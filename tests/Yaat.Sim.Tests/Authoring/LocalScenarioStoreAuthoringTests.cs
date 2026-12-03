using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// The authoring operations of <see cref="LocalScenarioStore"/>: new, duplicate, delete and import of working copies.
/// Every new id is fresh, a duplicate is always local-only, a delete never touches the server mirror, and an import that
/// keeps a server scenario's id becomes that scenario's working copy.
/// </summary>
public class LocalScenarioStoreAuthoringTests
{
    private const string Zoa = TrainingFixtures.Artcc;
    private const string IdA = TrainingFixtures.IdA;
    private const string IdB = TrainingFixtures.IdB;
    private const string LocalId = "LOCAL_ONLY-1";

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

    private static Func<string> Ids(int seed)
    {
        var random = new Random(seed);
        DateTimeOffset now = new(2026, 11, 21, 0, 0, 0, TimeSpan.Zero);
        int tick = 0;
        return () => ScenarioIdGenerator.Create(now.AddMilliseconds(tick++), random);
    }

    private static string IdIn(string json) => JsonNode.Parse(json)!["id"]!.GetValue<string>();

    private static WorkingCopyEntry CopyOf(LocalScenarioStore store, string id) => store.Load(Zoa).WorkingCopies.Single(c => c.Id == id);

    [Fact]
    public void Ids_StayUniqueOnDuplicateAndImport() =>
        InRoot(
            (root, store) =>
            {
                Func<string> newId = Ids(11);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                string dup1 = newId();
                string dup2 = newId();
                store.DuplicateWorkingCopy(Zoa, IdA, dup1);
                store.DuplicateWorkingCopy(Zoa, IdA, dup2);
                ImportResult imp1 = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, newId, null);
                ImportResult imp2 = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, newId, null);

                string[] ids = [dup1, dup2, imp1.Id!, imp2.Id!];
                Assert.Equal(4, ids.Distinct(StringComparer.Ordinal).Count());
                Assert.DoesNotContain(IdA, ids);
                Assert.Equal(5, store.Load(Zoa).WorkingCopies.Count);
                Assert.All(ids, id => Assert.Equal(id, IdIn(store.ReadWorkingCopyText(Zoa, id))));
            }
        );

    [Fact]
    public void Duplicate_OfServerDerivedCopy_IsLocalOnly_NeverServerChanged() =>
        InRoot(
            (root, store) =>
            {
                string newId = Ids(1)();
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                store.DuplicateWorkingCopy(Zoa, IdA, newId);
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                WorkingCopyEntry dup = CopyOf(store, newId);
                Assert.Null(dup.OriginId);
                Assert.Null(dup.BaseVersion);
                Assert.False(dup.ServerChanged);
                Assert.False(dup.Corrupt);
                Assert.Equal(newId, IdIn(store.ReadWorkingCopyText(Zoa, newId)));
                Assert.True(CopyOf(store, IdA).ServerChanged);
            }
        );

    [Fact]
    public void Duplicate_OfCorruptCopy_Fails_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                string newId = Ids(2)();
                store.SaveWorkingCopy(Zoa, LocalId, "[1, 2]");

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => store.DuplicateWorkingCopy(Zoa, LocalId, newId));

                Assert.Contains("corrupt", ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, newId)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, newId)));
            }
        );

    [Fact]
    public void Duplicate_OfCorruptCopy_MessageNamesTheVerdictFirstAndThePathLast() =>
        InRoot(
            (root, store) =>
            {
                string newId = Ids(3)();
                const string corrupt = "[1, 2]";
                store.SaveWorkingCopy(Zoa, LocalId, corrupt);
                string sourcePath = TrainingFixtures.LocalPath(root, LocalId);
                string? reason = LocalScenarioStore.CheckScenario(corrupt, out _);

                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => store.DuplicateWorkingCopy(Zoa, LocalId, newId));

                Assert.Equal($"Nothing was duplicated: the working copy is corrupt, {reason} ({sourcePath}).", ex.Message);
            }
        );

    [Fact]
    public void Delete_RemovesJsonAndSidecar_LeavesTheMirror() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] mirrorBefore = File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdA));

                store.DeleteWorkingCopy(Zoa, IdA);

                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, IdA)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, IdA)));
                Assert.Equal(mirrorBefore, File.ReadAllBytes(TrainingFixtures.MirrorPath(root, IdA)));
                ArtccStoreListing listing = store.Load(Zoa);
                Assert.Empty(listing.WorkingCopies);
                Assert.Equal(IdA, Assert.Single(listing.Mirrors).Mirror.Id);
            }
        );

    [Fact]
    public void Delete_CorruptCopy_IsDeleted() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, "{ broken");

                store.DeleteWorkingCopy(Zoa, LocalId);

                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.False(File.Exists(TrainingFixtures.SidecarPath(root, LocalId)));
            }
        );

    [Fact]
    public void Delete_CopyWithoutSidecar_IsDeleted() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                File.Delete(TrainingFixtures.SidecarPath(root, LocalId));

                store.DeleteWorkingCopy(Zoa, LocalId);

                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, LocalId)));
            }
        );

    [Fact]
    public void Import_NewId_RewritesId_LocalOnly() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, Ids(3), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.NotEqual(IdA, result.Id);
                Assert.False(result.Overwrote);
                Assert.False(result.ArtccMismatch);
                Assert.Equal(result.Id, IdIn(store.ReadWorkingCopyText(Zoa, result.Id!)));
                Assert.Null(CopyOf(store, result.Id!).OriginId);
            }
        );

    [Fact]
    public void Import_Skip_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.Skip, Ids(4), null);

                Assert.Equal(ImportOutcome.Skipped, result.Outcome);
                Assert.Null(result.Id);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa, "local")));
            }
        );

    private const string ZipSidecar = "{ \"studentLowestPosition\": \"GND\", \"unknownKey\": [1, 2] }\n";

    private static byte[] Utf8(string text) => new System.Text.UTF8Encoding(false).GetBytes(text);

    [Fact]
    public void Import_KeepId_FreeId_WithASidecar_WritesItBesideTheCopy() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.KeepId, Ids(50), ZipSidecar);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(IdA, result.Id);
                Assert.False(result.SidecarKept);
                Assert.Equal(Utf8(ZipSidecar), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, IdA)));
            }
        );

    [Fact]
    public void Import_NewId_WithASidecar_WritesItUnderTheNewId() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, Ids(51), ZipSidecar);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.NotEqual(IdA, result.Id);
                Assert.False(result.SidecarKept);
                Assert.Equal(Utf8(ZipSidecar), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, result.Id!)));
                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, IdA)));
            }
        );

    [Fact]
    public void Import_NewId_ASidecarAlreadyAtTheNewId_IsKept_AndTheResultSaysSo() =>
        InRoot(
            (root, store) =>
            {
                string newId = Ids(52)();
                string existing = store.GetScenarioSidecarPath(Zoa, newId);
                Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
                File.WriteAllText(existing, "{}");

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, Ids(52), ZipSidecar);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(newId, result.Id);
                Assert.True(result.SidecarKept);
                Assert.Equal("{}", File.ReadAllText(existing));
            }
        );

    [Fact]
    public void Import_KeepId_OverAMirror_WithASidecar_WritesIt() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                ImportResult result = store.ImportScenario(
                    Zoa,
                    TrainingFixtures.WithNameSuffix(IdA, " (mine)"),
                    ImportIdChoice.KeepId,
                    Ids(53),
                    ZipSidecar
                );

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(IdA, result.Id);
                Assert.Equal(Utf8(ZipSidecar), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, IdA)));
            }
        );

    [Fact]
    public void Import_Skip_WithASidecar_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.Skip, Ids(54), ZipSidecar);

                Assert.Equal(ImportOutcome.Skipped, result.Outcome);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa, "local")));
            }
        );

    [Fact]
    public void Import_KeepId_OverExistingCopy_OverwritesText_KeepsSidecar() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                byte[] sidecarBefore = File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA));
                string edited = TrainingFixtures.WithNameSuffix(IdA, " (imported)");
                Assert.Equal(ScenarioIdConflict.Both, store.FindIdConflict(Zoa, IdA));

                ImportResult result = store.ImportScenario(Zoa, edited, ImportIdChoice.KeepId, Ids(5), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(IdA, result.Id);
                Assert.True(result.Overwrote);
                Assert.Equal(edited, store.ReadWorkingCopyText(Zoa, IdA));
                Assert.Equal(sidecarBefore, File.ReadAllBytes(TrainingFixtures.SidecarPath(root, IdA)));
                WorkingCopyEntry copy = CopyOf(store, IdA);
                Assert.Equal(IdA, copy.OriginId);
                Assert.True(copy.Modified);
            }
        );

    [Fact]
    public void Import_KeepId_EqualToAMirror_BecomesItsWorkingCopy_Modified() =>
        InRoot(
            (root, store) =>
            {
                string mirror = TrainingFixtures.Read(IdA);
                store.ApplyServerBody(Zoa, IdA, mirror);
                Assert.Equal(ScenarioIdConflict.Mirror, store.FindIdConflict(Zoa, IdA));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.WithNameSuffix(IdA, " (mine)"), ImportIdChoice.KeepId, Ids(6), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(IdA, result.Id);
                Assert.False(result.Overwrote);
                WorkingCopyEntry copy = CopyOf(store, IdA);
                Assert.Equal(IdA, copy.OriginId);
                Assert.Equal(LocalScenarioStore.ComputeVersion(mirror), copy.BaseVersion);
                Assert.True(copy.Modified);
                Assert.False(copy.ServerChanged);

                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                Assert.True(CopyOf(store, IdA).ServerChanged);
            }
        );

    [Fact]
    public void Import_KeepId_EqualToAMirror_SameContent_NotModified() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                store.ImportScenario(Zoa, TrainingFixtures.Reordered(IdA), ImportIdChoice.KeepId, Ids(7), null);

                WorkingCopyEntry copy = CopyOf(store, IdA);
                Assert.Equal(IdA, copy.OriginId);
                Assert.False(copy.Modified);
            }
        );

    [Fact]
    public void Import_KeepId_NoConflict_IsLocalOnlyWithThatId() =>
        InRoot(
            (root, store) =>
            {
                Assert.Equal(ScenarioIdConflict.None, store.FindIdConflict(Zoa, IdB));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdB), ImportIdChoice.KeepId, Ids(8), null);

                Assert.Equal(IdB, result.Id);
                Assert.False(result.Overwrote);
                Assert.Equal(TrainingFixtures.Read(IdB), store.ReadWorkingCopyText(Zoa, IdB));
                WorkingCopyEntry copy = CopyOf(store, IdB);
                Assert.Null(copy.OriginId);
                Assert.False(copy.ServerChanged);
                Assert.Equal(ScenarioIdConflict.WorkingCopy, store.FindIdConflict(Zoa, IdB));
            }
        );

    [Fact]
    public void Import_KeepId_OverAnExistingCopy_WithOlderEditorNulls_StoresTheRepairedText_CountsTwo() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);

                ImportResult result = store.ImportScenario(Zoa, WithOlderEditorNulls(IdA), ImportIdChoice.KeepId, Ids(30), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.True(result.Overwrote);
                Assert.Equal(2, result.NullsFixed);
                AssertRepaired(store.ReadWorkingCopyText(Zoa, IdA));
            }
        );

    [Fact]
    public void Import_NewId_WithOlderEditorNulls_StoresTheRepairedText_CountsTwo() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, WithOlderEditorNulls(IdB), ImportIdChoice.NewId, Ids(31), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.NotEqual(IdB, result.Id);
                Assert.Equal(2, result.NullsFixed);
                AssertRepaired(store.ReadWorkingCopyText(Zoa, result.Id!));
            }
        );

    [Fact]
    public void Import_KeepId_OverAMirror_WithOlderEditorNulls_StoresTheRepairedText_CountsTwo() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                ImportResult result = store.ImportScenario(Zoa, WithOlderEditorNulls(IdA), ImportIdChoice.KeepId, Ids(32), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.False(result.Overwrote);
                Assert.Equal(2, result.NullsFixed);
                AssertRepaired(store.ReadWorkingCopyText(Zoa, IdA));
            }
        );

    [Fact]
    public void Import_Skip_WithOlderEditorNulls_WritesNothing_CountsZero() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, WithOlderEditorNulls(IdA), ImportIdChoice.Skip, Ids(33), null);

                Assert.Equal(ImportOutcome.Skipped, result.Outcome);
                Assert.Equal(0, result.NullsFixed);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    // A preset with a repeated "command" key: JSON text JsonObject refuses to fill, which the import stores as it is.
    private const string NestedDuplicateKey = """
        {
          "id": "DUP1",
          "name": "Dup",
          "artccId": "ZOA",
          "aircraft": [
            { "id": "ac1", "presetCommands": [{ "id": "p1", "command": "FH 010", "command": "FH 020" }] }
          ]
        }
        """;

    // A null timeOffset beside a duplicate key in the other preset: the text is stored unrepaired, so the null stays.
    private const string DuplicateKeyWithANull = """
        {
          "id": "DUP3",
          "name": "Dup",
          "artccId": "ZOA",
          "aircraft": [
            {
              "id": "ac1",
              "presetCommands": [
                { "id": "p1", "command": "FH 010", "timeOffset": null },
                { "id": "p2", "command": "FH 020", "command": "FH 030" }
              ]
            }
          ]
        }
        """;

    [Theory]
    [InlineData(NestedDuplicateKey)]
    [InlineData(DuplicateKeyWithANull)]
    public void Import_KeepId_WithARepeatedKey_StoresTheTextAsBefore(string json) =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, json, ImportIdChoice.KeepId, Ids(40), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(0, result.NullsFixed);
                Assert.Equal(json, store.ReadWorkingCopyText(Zoa, result.Id!));
            }
        );

    // A root object that names a key twice: no scenario object can be read from it, so the import refuses it by name.
    private const string RepeatedRootKey = """
        {
          "id": "DUP4",
          "name": "Dup",
          "name": "Dup again",
          "artccId": "ZOA"
        }
        """;

    [Fact]
    public void Import_RootKeyRepeated_IsRejectedNamingTheKey_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, RepeatedRootKey, ImportIdChoice.NewId, Ids(41), null);

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.Equal("not a scenario: the key \"name\" appears more than once at the top level", result.Reason);
                Assert.Null(result.Id);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Fact]
    public void Import_RootKeysDifferingOnlyInCase_AreNotARepeat_Imports() =>
        InRoot(
            (root, store) =>
            {
                const string Json = """
                    {
                      "id": "CASE1",
                      "name": "Case",
                      "Name": "Case again",
                      "artccId": "ZOA"
                    }
                    """;

                ImportResult result = store.ImportScenario(Zoa, Json, ImportIdChoice.KeepId, Ids(42), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(Json, store.ReadWorkingCopyText(Zoa, result.Id!));
            }
        );

    [Theory]
    [InlineData("{ not json", ImportIdChoice.NewId)]
    [InlineData("{ not json", ImportIdChoice.KeepId)]
    [InlineData("{ not json", ImportIdChoice.Skip)]
    [InlineData("[1, 2]", ImportIdChoice.NewId)]
    [InlineData("[1, 2]", ImportIdChoice.KeepId)]
    [InlineData("[1, 2]", ImportIdChoice.Skip)]
    [InlineData("""{"name":"No id"}""", ImportIdChoice.NewId)]
    [InlineData("""{"name":"No id"}""", ImportIdChoice.KeepId)]
    [InlineData("""{"name":"No id"}""", ImportIdChoice.Skip)]
    [InlineData("""{"id":"01H06NVK7VN8BS7MCDXHKJZ7MQ"}""", ImportIdChoice.NewId)]
    [InlineData("""{"id":"01H06NVK7VN8BS7MCDXHKJZ7MQ"}""", ImportIdChoice.KeepId)]
    [InlineData("""{"id":"01H06NVK7VN8BS7MCDXHKJZ7MQ"}""", ImportIdChoice.Skip)]
    public void Import_NotAScenario_IsRejectedWithTheReason_WritesNothing(string json, ImportIdChoice choice) =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, json, choice, Ids(9), null);

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.StartsWith("not a scenario", result.Reason, StringComparison.Ordinal);
                Assert.Null(result.Id);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Fact]
    public void Import_FileOfAnotherArtcc_IsImported_FlagsTheMismatch() =>
        InRoot(
            (root, store) =>
            {
                JsonObject scenario = JsonNode.Parse(TrainingFixtures.Read(IdB))!.AsObject();
                scenario["artccId"] = "ZLA";

                ImportResult result = store.ImportScenario(Zoa, scenario.ToJsonString(), ImportIdChoice.KeepId, Ids(10), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.True(result.ArtccMismatch);
                Assert.True(File.Exists(TrainingFixtures.LocalPath(root, IdB)));
            }
        );

    [Fact]
    public void CreateLocalScenario_WritesLocalOnlyCopy_WithTheId() =>
        InRoot(
            (root, store) =>
            {
                string id = Ids(12)();

                store.CreateLocalScenario(Zoa, TrainingFixtures.Read(IdB), id);

                Assert.Equal(id, IdIn(store.ReadWorkingCopyText(Zoa, id)));
                Assert.Equal(store.GetWorkingCopyPath(Zoa, id), TrainingFixtures.LocalPath(root, id));
                WorkingCopyEntry copy = CopyOf(store, id);
                Assert.Null(copy.OriginId);
                Assert.False(copy.Corrupt);
                Assert.DoesNotContain(store.Load(Zoa).Problems, p => p.FileName.StartsWith("local/", StringComparison.Ordinal));
            }
        );

    [Fact]
    public void CreateLocalScenario_OnExistingId_Fails_LeavesTheFile() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                byte[] before = File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId));

                Assert.Throws<InvalidOperationException>(() => store.CreateLocalScenario(Zoa, TrainingFixtures.Read(IdA), LocalId));

                Assert.Equal(before, File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId)));
            }
        );

    [Fact]
    public void ReadWorkingCopyText_ReturnsTheTextAsWritten() =>
        InRoot(
            (root, store) =>
            {
                string json = """{ "id": "LOCAL_ONLY-1", "name": "Numbers", "altitude": 250.0, "speed": 1e3 }""";
                store.SaveWorkingCopy(Zoa, LocalId, json);

                Assert.Equal(json, store.ReadWorkingCopyText(Zoa, LocalId));
            }
        );

    [Fact]
    public void Duplicate_KeepsNumberTextAsWritten() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, """{ "id": "LOCAL_ONLY-1", "name": "Numbers", "altitude": 250.0 }""");

                store.DuplicateWorkingCopy(Zoa, LocalId, "LOCAL_ONLY-2");

                Assert.Contains("250.0", store.ReadWorkingCopyText(Zoa, "LOCAL_ONLY-2"), StringComparison.Ordinal);
            }
        );

    [Fact]
    public void ReadMirrorText_ReturnsTheServerText() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));

                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadMirrorText(Zoa, IdA));
            }
        );

    // IdB under the given id with the two nulls an older YAATEdit file carries: a preset's timeOffset and a generator's
    // maxTime.
    private static string WithOlderEditorNulls(string id)
    {
        JsonObject scenario = JsonNode.Parse(TrainingFixtures.WithId(IdB, id))!.AsObject();
        scenario["aircraft"]![0]!["presetCommands"] = JsonNode.Parse("""[{"id": "preset-1", "command": "FH 010", "timeOffset": null}]""");
        scenario["aircraftGenerators"]![0]!["maxTime"] = null;
        return scenario.ToJsonString();
    }

    // The stored text reads both ways and holds the repaired values: timeOffset 0 and no maxTime member.
    private static void AssertRepaired(string text)
    {
        ScenarioDocument.Read(text);
        ScenarioLoader.Load(text, new TestAirportGroundData(), new Random(0), MagneticDeclination.EvaluationDateUtc);
        JsonNode stored = JsonNode.Parse(text)!;
        Assert.Equal(0, stored["aircraft"]![0]!["presetCommands"]![0]!["timeOffset"]!.GetValue<int>());
        Assert.False(stored["aircraftGenerators"]![0]!.AsObject().ContainsKey("maxTime"));
    }

    [Fact]
    public void Load_DoesNotListALocalScenarioSidecar_AsAWorkingCopy() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                File.WriteAllText(sidecar, "{}");

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.Equal(Path.Combine(LocalDir(root), LocalId + ".sidecar.json"), sidecar);
                Assert.Equal(LocalId, Assert.Single(listing.WorkingCopies).Id);
                Assert.DoesNotContain(listing.Problems, p => p.FileName.Contains(".sidecar", StringComparison.Ordinal));
            }
        );

    [Fact]
    public void LocalScenarioSidecar_Alone_DoesNotCountAsAScenarioFile_ForAMissingIndex() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));
                File.WriteAllText(sidecar, "{}");
                File.Delete(TrainingFixtures.IndexPath(root));

                ArtccStoreListing listing = store.Load(Zoa);

                Assert.False(listing.IndexRebuilt);
                Assert.Empty(listing.WorkingCopies);
            }
        );

    [Fact]
    public void Delete_DeletesTheLocalScenarioSidecar() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                File.WriteAllText(sidecar, "{}");

                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));

                Assert.False(File.Exists(sidecar));
            }
        );

    [Fact]
    public void DiscardNew_DeletesTheLocalScenarioSidecar() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                string sidecar = store.GetScenarioSidecarPath(Zoa, LocalId);
                File.WriteAllText(sidecar, "{}");

                Assert.True(store.DiscardNewWorkingCopy(Zoa, LocalId));

                Assert.False(File.Exists(sidecar));
                Assert.False(File.Exists(TrainingFixtures.LocalPath(root, LocalId)));
            }
        );

    private const string BundledText = "{\n  \"studentLowestPosition\": \"TWR\",\n  \"custom\": 1\n}\n";

    // A store over a fresh root whose bundled ARTCCs folder (ARTCCs/{ARTCC}/Scenarios as YAAT ships it) holds one file,
    // IdA's mirror applied; both folders deleted after.
    private static void WithBundled(string fileName, Action<LocalScenarioStore, string> body)
    {
        string root = TrainingFixtures.NewRoot();
        string artccs = Path.Combine(root + "-bundled", "ARTCCs");
        string scenarios = Directory.CreateDirectory(Path.Combine(artccs, Zoa, "Scenarios")).FullName;
        string bundled = Path.Combine(scenarios, fileName);
        File.WriteAllText(bundled, BundledText);
        try
        {
            var store = new LocalScenarioStore(root, TimeProvider.System, null, artccs);
            store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
            body(store, bundled);
        }
        finally
        {
            TrainingFixtures.DeleteDir(root);
            TrainingFixtures.DeleteDir(root + "-bundled");
        }
    }

    [Fact]
    public void CreateWorkingCopy_BundledSidecarForTheId_IsCopiedBesideIt() =>
        WithBundled(
            IdA.ToLowerInvariant() + ".json",
            (store, bundled) =>
            {
                store.CreateWorkingCopy(Zoa, IdA);

                Assert.Equal(File.ReadAllBytes(bundled), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, IdA)));
                Assert.Equal(BundledText, File.ReadAllText(bundled));
            }
        );

    [Fact]
    public void CreateWorkingCopy_NoBundledFileForTheId_WritesNoLocalSidecar() =>
        WithBundled(
            "other.json",
            (store, _) =>
            {
                store.CreateWorkingCopy(Zoa, IdA);

                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, IdA)));
                Assert.Equal(IdA, CopyOf(store, IdA).Id);
            }
        );

    [Fact]
    public void CreateWorkingCopy_ALocalSidecarAlreadyThere_IsLeftUntouched() =>
        WithBundled(
            IdA + ".json",
            (store, _) =>
            {
                string local = store.GetScenarioSidecarPath(Zoa, IdA);
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                File.WriteAllText(local, "{ \"liveSession\": true }");

                store.CreateWorkingCopy(Zoa, IdA);

                Assert.Equal("{ \"liveSession\": true }", File.ReadAllText(local));
            }
        );

    [Fact]
    public void CreateFreshCopyFromMirror_BundledSidecarForTheServerScenario_IsCopiedBesideTheNewCopy() =>
        WithBundled(
            IdA.ToLowerInvariant() + ".json",
            (store, bundled) =>
            {
                string newId = Ids(41)();

                store.CreateFreshCopyFromMirror(Zoa, IdA, newId);

                Assert.Equal(File.ReadAllBytes(bundled), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, newId)));
                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, IdA)));
            }
        );

    [Fact]
    public void NoBundledFolder_CreatesWriteNoLocalSidecar() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                string newId = Ids(42)();

                store.CreateWorkingCopy(Zoa, IdA);
                store.CreateFreshCopyFromMirror(Zoa, IdA, newId);

                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, IdA)));
                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, newId)));
            }
        );

    [Fact]
    public void CopyLocalScenarioSidecar_CopiesEveryByteBesideTheWorkingCopy() =>
        InRoot(
            (root, store) =>
            {
                string source = WriteLocalSidecar(store, "src-1", BundledText);

                ScenarioSidecarCopyResult result = store.CopyLocalScenarioSidecar(Zoa, "src-1", "new-1");

                Assert.Equal(ScenarioSidecarCopyStatus.Copied, result.Status);
                Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(store.GetScenarioSidecarPath(Zoa, "new-1")));
                Assert.Equal(BundledText, File.ReadAllText(source));
            }
        );

    [Fact]
    public void CopyLocalScenarioSidecar_NoSourceFile_NoSource_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                ScenarioSidecarCopyResult result = store.CopyLocalScenarioSidecar(Zoa, "src-4", "new-4");

                Assert.Equal(ScenarioSidecarCopyStatus.NoSource, result.Status);
                Assert.False(File.Exists(store.GetScenarioSidecarPath(Zoa, "new-4")));
            }
        );

    [Fact]
    public void CopyLocalScenarioSidecar_TargetExists_LeavesItUntouched() =>
        InRoot(
            (root, store) =>
            {
                WriteLocalSidecar(store, "src-5", BundledText);
                const string Existing = "{ \"studentLowestPosition\": \"GND\" }";
                string target = WriteLocalSidecar(store, "new-5", Existing);

                ScenarioSidecarCopyResult result = store.CopyLocalScenarioSidecar(Zoa, "src-5", "new-5");

                Assert.Equal(ScenarioSidecarCopyStatus.TargetExists, result.Status);
                Assert.Equal(Existing, File.ReadAllText(target));
            }
        );

    private static string WriteLocalSidecar(LocalScenarioStore store, string id, string text)
    {
        string path = store.GetScenarioSidecarPath(Zoa, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("../../x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void GetScenarioSidecarPath_IdThatIsNotAPlainName_Throws(string id) =>
        InRoot((root, store) => Assert.ThrowsAny<ArgumentException>(() => store.GetScenarioSidecarPath(Zoa, id)));

    private static string LocalDir(string root) => Path.Combine(root, Zoa, "local");

    private static string[] LocalFileNames(string root) =>
        [.. Directory.GetFiles(LocalDir(root)).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    private static string SidecarOrigin(string root, string id) =>
        JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, id)))!["originId"]!.GetValue<string>();

    // Keep-id over the mirror of IdA, with the file's id in the given casing: the copy takes the mirror's casing in the
    // file name, the JSON id and the sidecar origin, and reads server-changed when the mirror changes.
    private static void KeepIdOverMirror(string fileId) =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                Assert.Equal(ScenarioIdConflict.Mirror, store.FindIdConflict(Zoa, fileId));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.WithId(IdA, fileId), ImportIdChoice.KeepId, Ids(20), null);

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.Equal(IdA, result.Id);
                Assert.Equal([IdA + ".base", IdA + ".json", IdA + ".meta.json"], LocalFileNames(root));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.Equal(IdA, IdIn(store.ReadWorkingCopyText(Zoa, IdA)));
                Assert.Equal(IdA, SidecarOrigin(root, IdA));
                Assert.False(CopyOf(store, IdA).ServerChanged);

                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Changed(IdA));

                Assert.True(CopyOf(store, IdA).ServerChanged);
            }
        );

    [Fact]
    public void Import_KeepId_ExactMirrorId_UsesItInFileNameJsonAndOrigin() => KeepIdOverMirror(IdA);

    [Fact]
    public void Import_KeepId_MirrorIdInOtherCase_TakesTheMirrorsCasing_ReadsServerChanged() => KeepIdOverMirror(IdA.ToLowerInvariant());

    [Fact]
    public void Import_KeepId_WorkingCopyIdInOtherCase_OverwritesThatCopy_KeepsItsCasing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                string lower = IdA.ToLowerInvariant();

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.WithId(IdA, lower), ImportIdChoice.KeepId, Ids(21), null);

                Assert.Equal(IdA, result.Id);
                Assert.True(result.Overwrote);
                Assert.Equal([IdA + ".base", IdA + ".json", IdA + ".meta.json"], LocalFileNames(root));
                Assert.Equal(TrainingFixtures.Read(IdA), store.ReadBaseText(Zoa, IdA));
                Assert.Equal(IdA, IdIn(store.ReadWorkingCopyText(Zoa, IdA)));
                Assert.Equal(IdA, SidecarOrigin(root, IdA));
            }
        );

    [Fact]
    public void Import_KeepId_IdThatCannotNameAFile_IsRejected_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.WithId(IdB, "a/b"), ImportIdChoice.KeepId, Ids(22), null);

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.Contains("cannot name a file", result.Reason, StringComparison.Ordinal);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Theory]
    [InlineData("{ broken", "not a scenario")]
    [InlineData(null, "holds scenario")]
    public void Import_KeepId_OverACorruptMirror_IsRejected_WritesNothing(string? mirrorText, string reason) =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), mirrorText ?? TrainingFixtures.Read(IdB));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.KeepId, Ids(23), null);

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.Contains(reason, result.Reason, StringComparison.Ordinal);
                Assert.False(Directory.Exists(LocalDir(root)));
            }
        );

    [Fact]
    public void Import_KeepId_OverAnUnreadableMirror_IsRejected_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                ImportResult result;
                using (new FileStream(TrainingFixtures.MirrorPath(root, IdA), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.KeepId, Ids(24), null);
                }

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.Contains("unreadable", result.Reason, StringComparison.Ordinal);
                Assert.False(Directory.Exists(LocalDir(root)));
            }
        );

    [Fact]
    public void Import_KeepId_OverAMirrorHoldingAnotherScenario_IsRejected_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                File.WriteAllText(TrainingFixtures.MirrorPath(root, IdA), TrainingFixtures.Read(IdB));

                ImportResult result = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.KeepId, Ids(26), null);

                Assert.Equal(ImportOutcome.Rejected, result.Outcome);
                Assert.Equal(
                    $"the server copy server/{IdA}.json can't be used (holds scenario {IdB}, not {IdA}); import the file with a new id",
                    result.Reason
                );
                Assert.False(Directory.Exists(LocalDir(root)));
                Assert.Equal(TrainingFixtures.Read(IdB), File.ReadAllText(TrainingFixtures.MirrorPath(root, IdA)));
            }
        );

    [Fact]
    public void Import_Skip_FileOfAnotherArtcc_IsSkipped_FlagsTheMismatch() =>
        InRoot(
            (root, store) =>
            {
                JsonObject scenario = JsonNode.Parse(TrainingFixtures.Read(IdB))!.AsObject();
                scenario["artccId"] = "ZLA";

                ImportResult result = store.ImportScenario(Zoa, scenario.ToJsonString(), ImportIdChoice.Skip, Ids(25), null);

                Assert.Equal(ImportOutcome.Skipped, result.Outcome);
                Assert.True(result.ArtccMismatch);
                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Fact]
    public void Import_NewId_GeneratorGivesAnExistingCopysId_Throws_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));
                byte[] before = File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId));

                Assert.Throws<InvalidOperationException>(() =>
                    store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, () => LocalId, null)
                );

                Assert.Equal(before, File.ReadAllBytes(TrainingFixtures.LocalPath(root, LocalId)));
                Assert.Equal([LocalId + ".json", LocalId + ".meta.json"], LocalFileNames(root));
            }
        );

    [Fact]
    public void Import_ChoiceOutOfRange_Throws_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    store.ImportScenario(Zoa, TrainingFixtures.WithId(IdB, "a/b"), (ImportIdChoice)3, Ids(26), null)
                );

                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{"id":"x"}""")]
    public void CreateLocalScenario_NotAScenario_ThrowsArgumentException_WritesNothing(string json) =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<ArgumentException>(() => store.CreateLocalScenario(Zoa, json, LocalId));

                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    [Fact]
    public void Delete_ReturnsWhetherAnythingWasDeleted() =>
        InRoot(
            (root, store) =>
            {
                store.SaveWorkingCopy(Zoa, LocalId, TrainingFixtures.WithId(IdB, LocalId));

                Assert.True(store.DeleteWorkingCopy(Zoa, LocalId));
                Assert.False(store.DeleteWorkingCopy(Zoa, LocalId));
                Assert.False(store.DeleteWorkingCopy(Zoa, "NEVER-1"));
            }
        );

    [Fact]
    public void Duplicate_OfMissingSource_Throws_WritesNothing() =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<InvalidOperationException>(() => store.DuplicateWorkingCopy(Zoa, LocalId, "LOCAL_ONLY-2"));

                Assert.False(Directory.Exists(Path.Combine(root, Zoa)));
            }
        );

    private static readonly DateTimeOffset ExportedAt = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Duplicate_OfAnExportedCopy_StartsNeverExported() =>
        InRoot(
            (root, store) =>
            {
                store.ApplyServerBody(Zoa, IdA, TrainingFixtures.Read(IdA));
                store.CreateWorkingCopy(Zoa, IdA);
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));
                Assert.Equal(ExportedAt, CopyOf(store, IdA).LastExport);

                store.DuplicateWorkingCopy(Zoa, IdA, LocalId);

                WorkingCopyEntry duplicate = CopyOf(store, LocalId);
                Assert.Null(duplicate.LastExport);
                Assert.True(duplicate.UnexportedChanges);
                Assert.False(CopyOf(store, IdA).UnexportedChanges);
            }
        );

    [Fact]
    public void Import_KeepId_OverAMirror_ResetsTheExportRecord() =>
        InRoot(
            (root, store) =>
            {
                string mirror = TrainingFixtures.Read(IdA);
                store.ApplyServerBody(Zoa, IdA, mirror);
                store.CreateWorkingCopy(Zoa, IdA);
                store.RecordExport(Zoa, IdA, ExportedAt, store.ReadExportSource(Zoa, IdA));
                // The copy's file goes and its exported sidecar stays behind, an orphan the import must not inherit.
                File.Delete(TrainingFixtures.LocalPath(root, IdA));

                ImportResult result = store.ImportScenario(
                    Zoa,
                    TrainingFixtures.WithNameSuffix(IdA, " (mine)"),
                    ImportIdChoice.KeepId,
                    Ids(12),
                    null
                );

                Assert.Equal(ImportOutcome.Imported, result.Outcome);
                Assert.False(result.Overwrote);
                WorkingCopyEntry copy = CopyOf(store, IdA);
                Assert.Null(copy.LastExport);
                Assert.True(copy.UnexportedChanges);
                JsonObject sidecar = JsonNode.Parse(File.ReadAllText(TrainingFixtures.SidecarPath(root, IdA)))!.AsObject();
                Assert.Null(sidecar["lastExportHash"]);
                Assert.Null(sidecar["lastExport"]);
            }
        );

    [Fact]
    public void CreateFreshCopyFromMirror_NoMirror_Throws() =>
        InRoot(
            (root, store) =>
            {
                Assert.Throws<FileNotFoundException>(() => store.CreateFreshCopyFromMirror(Zoa, IdA, Ids(21)()));
                Assert.Empty(store.Load(Zoa).WorkingCopies);
            }
        );

    [Fact]
    public void CreateFreshCopyFromMirror_WritesALocalOnlyCopyUnderTheNewId_LeavesTheMirrorAndCopy() =>
        InRoot(
            (root, store) =>
            {
                string mirror = TrainingFixtures.Read(IdA);
                store.ApplyServerBody(Zoa, IdA, mirror);
                store.CreateWorkingCopy(Zoa, IdA);
                string copyBefore = store.ReadWorkingCopyText(Zoa, IdA);
                string newId = Ids(22)();

                store.CreateFreshCopyFromMirror(Zoa, IdA, newId);

                Assert.Equal(newId, IdIn(store.ReadWorkingCopyText(Zoa, newId)));
                WorkingCopyEntry fresh = CopyOf(store, newId);
                Assert.Null(fresh.OriginId);
                Assert.False(fresh.ServerChanged);
                Assert.Equal(mirror, store.ReadMirrorText(Zoa, IdA));
                Assert.Equal(copyBefore, store.ReadWorkingCopyText(Zoa, IdA));
            }
        );

    private static string NamedJson(string id, string name) =>
        new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["artccId"] = Zoa,
        }.ToJsonString();

    private static string NameIn(string json) => JsonNode.Parse(json)!["name"]!.GetValue<string>();

    [Theory]
    [InlineData("A", "", "A (copy)")]
    [InlineData("A (copy)", "", "A (copy 2)")]
    [InlineData("A (copy 2)", "", "A (copy 3)")]
    [InlineData("A (copy) B", "", "A (copy) B (copy)")]
    [InlineData("A (Copy)", "", "A (Copy) (copy)")]
    [InlineData("A", "A (copy)", "A (copy 2)")]
    [InlineData("A (copy)", "A (copy 2)", "A (copy 3)")]
    public void Duplicate_NamesTheCopy_WithTheNextFreeCopySuffix(string name, string other, string expected) =>
        InRoot(
            (root, store) =>
            {
                store.CreateLocalScenario(Zoa, NamedJson(LocalId, name), LocalId);
                if (other.Length > 0)
                {
                    store.CreateLocalScenario(Zoa, NamedJson("LOCAL_ONLY-9", other), "LOCAL_ONLY-9");
                }

                store.DuplicateWorkingCopy(Zoa, LocalId, "LOCAL_ONLY-2");

                Assert.Equal(expected, NameIn(store.ReadWorkingCopyText(Zoa, "LOCAL_ONLY-2")));
                Assert.Equal(name, NameIn(store.ReadWorkingCopyText(Zoa, LocalId)));
            }
        );

    [Fact]
    public void Duplicate_Twice_TheSecondCopyTakesTheNextNumber() =>
        InRoot(
            (root, store) =>
            {
                store.CreateLocalScenario(Zoa, NamedJson(LocalId, "A"), LocalId);

                store.DuplicateWorkingCopy(Zoa, LocalId, "LOCAL_ONLY-2");
                store.DuplicateWorkingCopy(Zoa, LocalId, "LOCAL_ONLY-3");

                Assert.Equal("A (copy)", NameIn(store.ReadWorkingCopyText(Zoa, "LOCAL_ONLY-2")));
                Assert.Equal("A (copy 2)", NameIn(store.ReadWorkingCopyText(Zoa, "LOCAL_ONLY-3")));
            }
        );

    [Fact]
    public void Import_NewId_NamesTheCopy_WithTheNextFreeCopySuffix() =>
        InRoot(
            (root, store) =>
            {
                string name = TrainingFixtures.NameOf(IdA);

                ImportResult first = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, Ids(60), null);
                ImportResult second = store.ImportScenario(Zoa, TrainingFixtures.Read(IdA), ImportIdChoice.NewId, Ids(61), null);

                Assert.Equal(name + " (copy)", NameIn(store.ReadWorkingCopyText(Zoa, first.Id!)));
                Assert.Equal(name + " (copy 2)", NameIn(store.ReadWorkingCopyText(Zoa, second.Id!)));
            }
        );
}
