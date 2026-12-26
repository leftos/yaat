using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// ScopePrefSetStore unit tests. Every test gets its own throwaway root directory, so tests are isolated from each
/// other and from the per-process YAAT_APPDATA_DIR the rest of the project shares.
/// </summary>
public sealed class ScopePrefSetStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-prefset-tests", Guid.NewGuid().ToString("N"));
    private readonly CapturingLogger _log = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void SaveThenLoad_ReturnsTheSet()
    {
        NewStore().SaveSet("ZOA", Set("SR-DAY", 37.5));

        ScopePrefSet loaded = Assert.Single(NewStore().LoadSets("ZOA"));

        Assert.Equal("SR-DAY", loaded.Name);
        Assert.Equal(37.5, loaded.RangeNm);
    }

    [Fact]
    public void SecondSet_AppendsAfterTheFirst()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.Equal(["SR-DAY", "SR-NIGHT"], store.LoadSets("ZOA").Select(set => set.Name));
    }

    [Fact]
    public void SameNameInOtherCase_ReplacesInPlace()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));
        store.SaveSet("ZOA", Set("sr-day", 55));

        IReadOnlyList<ScopePrefSet> sets = store.LoadSets("ZOA");

        Assert.Equal(["SR-DAY", "SR-NIGHT"], sets.Select(set => set.Name));
        Assert.Equal(55.0, sets[0].RangeNm);
    }

    [Fact]
    public void Rename_KeepsPosition()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));
        store.SaveSet("ZOA", Set("SR-DUSK"));

        Assert.True(store.RenameSet("ZOA", "SR-NIGHT", "sr-evening"));

        Assert.Equal(["SR-DAY", "SR-EVENING", "SR-DUSK"], store.LoadSets("ZOA").Select(set => set.Name));
    }

    [Fact]
    public void Rename_ToATakenName_IsFalse_AndChangesNothing()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.False(store.RenameSet("ZOA", "SR-NIGHT", "SR-DAY"));
        Assert.Equal(["SR-DAY", "SR-NIGHT"], store.LoadSets("ZOA").Select(set => set.Name));
    }

    [Fact]
    public void Rename_OfAMissingName_IsFalse()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));

        Assert.False(store.RenameSet("ZOA", "SR-NONE", "SR-OTHER"));
    }

    [Fact]
    public void Delete_Works_AndASecondDeleteIsFalse()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.True(store.DeleteSet("ZOA", "sr-day"));
        Assert.False(store.DeleteSet("ZOA", "SR-DAY"));
        Assert.Equal(["SR-NIGHT"], store.LoadSets("ZOA").Select(set => set.Name));
    }

    [Fact]
    public void Facilities_StaySeparate()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("NCT", Set("SR-NIGHT"));

        Assert.Equal(["SR-DAY"], store.LoadSets("ZOA").Select(set => set.Name));
        Assert.Equal(["SR-NIGHT"], store.LoadSets("NCT").Select(set => set.Name));
    }

    [Fact]
    public void Current_RoundTrips_TheSavedStateAndTheActiveSet()
    {
        ScopePrefSetStore store = NewStore();
        store.SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set(null, 37.5));
        store.SavePositionCurrent("NCT", ScopePrefSetStore.PrimarySlot, Set("SR-DAY", 22));

        ScopePrefSet? unsaved = NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot);
        ScopePrefSet? active = NewStore().LoadPositionCurrent("NCT", ScopePrefSetStore.PrimarySlot);

        Assert.NotNull(unsaved);
        Assert.Null(unsaved.Name);
        Assert.Equal(37.5, unsaved.RangeNm);
        Assert.NotNull(active);
        Assert.Equal("SR-DAY", active.Name);
        Assert.Equal(22.0, active.RangeNm);
    }

    [Fact]
    public void MissingFiles_GiveAnEmptyListAndANullCurrent()
    {
        ScopePrefSetStore store = NewStore();

        Assert.Empty(store.LoadSets("ZOA"));
        Assert.Null(store.LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));
        Assert.Null(store.FindSet("ZOA", "SR-DAY"));
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void CorruptFile_LoadsEmpty_LogsAndKeepsTheExistingBackup_AndTheNextSaveWritesAgain()
    {
        string path = SetsPath("ZOA");
        byte[] corrupt = "{not json"u8.ToArray();
        byte[] older = "an older backup"u8.ToArray();
        WriteFile(path + ".bak", older);
        WriteFile(path, corrupt);

        ScopePrefSetStore store = NewStore();
        Assert.Empty(store.LoadSets("ZOA"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("not valid JSON"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Kept the earlier backup"));
        Assert.Equal(older, File.ReadAllBytes(path + ".bak"));

        store.SaveSet("ZOA", Set("SR-DAY"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("SR-DAY", Assert.Single(store.LoadSets("ZOA")).Name);
        Assert.Equal(older, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void CorruptCurrentFile_LoadsNull_LogsAWarning_AndKeepsABackup()
    {
        string path = CurrentPath("ZOA");
        byte[] corrupt = "{not json"u8.ToArray();
        WriteFile(path, corrupt);

        Assert.Null(NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));

        Assert.Contains(_log.Warnings, warning => warning.Contains("not valid JSON"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Kept the corrupt"));
        Assert.Equal(corrupt, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void PositionCurrent_RoundTrips_EachSlotInItsOwnFile()
    {
        ScopePrefSetStore store = NewStore();
        store.SavePositionCurrent("SJC_APP", ScopePrefSetStore.PrimarySlot, Set("SR-DAY", 25));
        store.SavePositionCurrent("SJC_APP", 2, Set(null, 60));

        ScopePrefSet? primary = NewStore().LoadPositionCurrent("SJC_APP", ScopePrefSetStore.PrimarySlot);

        Assert.Equal("SR-DAY", primary!.Name);
        Assert.Equal(25.0, primary.RangeNm);
        Assert.Equal(60.0, NewStore().LoadPositionCurrent("SJC_APP", 2)!.RangeNm);
        Assert.True(File.Exists(Path.Combine(_root, "current-position", "SJC_APP.json")));
        Assert.True(File.Exists(Path.Combine(_root, "current-position", "SJC_APP#2.json")));
    }

    [Fact]
    public void ScenarioCurrent_RoundTrips_EachSlotInItsOwnFile_ApartFromThePositionState()
    {
        const string ulid = "01H06NVK7VN8BS7MCDXHKJZ7MQ";
        ScopePrefSetStore store = NewStore();
        store.SaveScenarioCurrent(ulid, ScopePrefSetStore.PrimarySlot, Set("SR-DAY", 25));
        store.SaveScenarioCurrent(ulid, 2, Set(null, 60));

        ScopePrefSet? primary = NewStore().LoadScenarioCurrent(ulid, ScopePrefSetStore.PrimarySlot);

        Assert.Equal("SR-DAY", primary!.Name);
        Assert.Equal(25.0, primary.RangeNm);
        Assert.Equal(60.0, NewStore().LoadScenarioCurrent(ulid, 2)!.RangeNm);
        Assert.True(File.Exists(Path.Combine(_root, "current-scenario", ulid + ".json")));
        Assert.True(File.Exists(Path.Combine(_root, "current-scenario", ulid + "#2.json")));
        Assert.Null(NewStore().LoadPositionCurrent(ulid, ScopePrefSetStore.PrimarySlot));
        Assert.Null(NewStore().LoadScenarioCurrent("OTHER", ScopePrefSetStore.PrimarySlot));
    }

    [Theory]
    [InlineData("01H06NVK7VN8BS7MCDXHKJZ7MQ", true)]
    [InlineData("A123456789012345678901234567890123456789012345678901234567890123", true)]
    [InlineData("A1234567890123456789012345678901234567890123456789012345678901234", false)]
    [InlineData("live:ZOA:OAK_TWR:KOAK", false)]
    [InlineData("CON", false)]
    [InlineData("", false)]
    public void IsSafeScenarioId_AcceptsOnlyAFileSafeId(string id, bool safe) => Assert.Equal(safe, ScopePrefSetStore.IsSafeScenarioId(id));

    [Theory]
    [InlineData("live:ZOA:OAK_TWR:KOAK")]
    [InlineData("CON")]
    [InlineData("")]
    public void ScenarioCurrent_RefusesAnUnsafeScenarioId(string id)
    {
        ScopePrefSetStore store = NewStore();

        Assert.Throws<ArgumentException>(() => store.LoadScenarioCurrent(id, ScopePrefSetStore.PrimarySlot));
        Assert.Throws<ArgumentException>(() => store.SaveScenarioCurrent(id, ScopePrefSetStore.PrimarySlot, Set(null)));
        Assert.False(Directory.Exists(Path.Combine(_root, "current-scenario")));
    }

    [Theory]
    [InlineData("SJC_APP", "SJC_APP")]
    [InlineData("sjc_app", "SJC_APP")]
    [InlineData(
        "A123456789012345678901234567890123456789012345678901234567890123",
        "A123456789012345678901234567890123456789012345678901234567890123"
    )]
    public void PositionId_Safe_IsStoredUppercase(string id, string stored)
    {
        NewStore().SavePositionCurrent(id, ScopePrefSetStore.PrimarySlot, Set(null, 33));

        Assert.True(ScopePrefSetStore.TryNormalizePositionId(id, out string? normalized));
        Assert.Equal(stored, normalized);
        Assert.Equal(stored + ".json", Path.GetFileName(Assert.Single(Directory.GetFiles(Path.Combine(_root, "current-position")))));
        Assert.Equal(33.0, NewStore().LoadPositionCurrent(stored.ToLowerInvariant(), ScopePrefSetStore.PrimarySlot)!.RangeNm);
    }

    [Theory]
    [InlineData("A1234567890123456789012345678901234567890123456789012345678901234")]
    [InlineData("CON")]
    [InlineData("A:B")]
    [InlineData("")]
    [InlineData(null)]
    public void PositionId_Unsafe_IsRefused(string? id)
    {
        ScopePrefSetStore store = NewStore();

        Assert.False(ScopePrefSetStore.TryNormalizePositionId(id, out string? normalized));
        Assert.Null(normalized);
        Assert.Throws<ArgumentException>(() => store.LoadPositionCurrent(id!, ScopePrefSetStore.PrimarySlot));
        Assert.Throws<ArgumentException>(() => store.SavePositionCurrent(id!, ScopePrefSetStore.PrimarySlot, Set(null)));
        Assert.False(Directory.Exists(Path.Combine(_root, "current-position")));
    }

    [Fact]
    public void RootNotAnObject_LoadsEmpty_AndKeepsABackup()
    {
        string path = SetsPath("ZOA");
        byte[] notAnObject = "[1,2]"u8.ToArray();
        WriteFile(path, notAnObject);

        Assert.Empty(NewStore().LoadSets("ZOA"));

        Assert.Contains(_log.Warnings, warning => warning.Contains("not valid JSON"));
        Assert.Equal(notAnObject, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void DuplicateVersionKeys_LoadEmpty_AndLog()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, """{ "version": 1, "version": 1, "sets": [] }""");

        Assert.Empty(NewStore().LoadSets("ZOA"));

        Assert.NotEmpty(_log.Warnings);
    }

    [Fact]
    public void OneMalformedEntry_IsDropped_AndTheRestLoad()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            {
              "version": 1,
              "sets": [
                {
                  "name": "SR-DAY",
                  "rangeNm": 40,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                },
                {
                  "name": "SR-BAD",
                  "rangeNm": "x",
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                },
                {
                  "name": "SR-NIGHT",
                  "rangeNm": 30,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                }
              ]
            }
            """
        );

        Assert.Equal(["SR-DAY", "SR-NIGHT"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void EntryWithAnExplicitNull_IsDropped_AndTheRestLoad()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            {
              "version": 1,
              "sets": [
                {
                  "name": "SR-DAY",
                  "rangeNm": 40,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                },
                {
                  "name": "SR-BAD",
                  "rangeNm": 30,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null},
                  "maps": null
                },
                {
                  "name": "SR-NIGHT",
                  "rangeNm": 20,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                }
              ]
            }
            """
        );

        Assert.Equal(["SR-DAY", "SR-NIGHT"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        Assert.Single(_log.Warnings);
    }

    [Theory]
    [InlineData("kind")]
    [InlineData("lens")]
    [InlineData("mapTools")]
    [InlineData("lens.queue")]
    [InlineData("mapTools.rangeRing")]
    [InlineData("db.atpaAlertCones")]
    [InlineData("db.atpaMonitorCones")]
    [InlineData("db.eramCaRing")]
    public void AnEntryMissingARequiredKey_IsDropped_AndTheGoodEntryLoads(string keyPath)
    {
        JsonObject bad = JsonNode.Parse(GoodEntry)!.AsObject();
        bad["name"] = "SR-BAD";
        string[] parts = keyPath.Split('.');
        JsonObject target = bad;
        for (int i = 0; i < (parts.Length - 1); i++)
        {
            target = target[parts[i]]!.AsObject();
        }

        Assert.True(target.Remove(parts[^1]), $"the entry has no '{keyPath}' key to drop");

        string path = SetsPath("ZOA");
        WriteFile(
            path,
            $$"""
            { "version": 1, "sets": [
              {{bad.ToJsonString()}},
              {{GoodEntry}}
            ] }
            """
        );

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void FileWithoutAVersion_LoadsAsCurrent_AndIsNotRewritten()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));

        Assert.Empty(_log.Warnings);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void FileAtVersion0_LoadsAsCurrent()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 0, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));

        Assert.Empty(_log.Warnings);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveSet_OnAFileWithoutAVersion_WritesVersion1()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            $$"""
            { "sets": [
              {{GoodEntry}}
            ] }
            """
        );

        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, document.RootElement.GetProperty("sets").GetArrayLength());
    }

    [Fact]
    public void NewerVersion_Loads_LogsOneWarning_AndLeavesTheFileAlone()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 9, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));

        Assert.Single(_log.Warnings);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveSet_OnANewerFile_KeepsItsVersion()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 9, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );

        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(9, document.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, document.RootElement.GetProperty("sets").GetArrayLength());
    }

    [Fact]
    public void UnknownVersion_LoadsItsSets_AndASaveThrows()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": "x", "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );

        ScopePrefSetStore store = NewStore();
        Assert.Equal(["SR-DAY"], store.LoadSets("ZOA").Select(set => set.Name));

        Assert.Throws<IOException>(() => store.SaveSet("ZOA", Set("SR-NIGHT")));
    }

    [Fact]
    public void UnknownSetField_SurvivesSavingAnotherSet()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 1, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null},
                "futureThing": 3
              }
            ] }
            """
        );

        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement day = document.RootElement.GetProperty("sets")[0];
        Assert.Equal("SR-DAY", day.GetProperty("name").GetString());
        Assert.Equal(3, day.GetProperty("futureThing").GetInt32());
    }

    [Fact]
    public void UnknownSetField_SurvivesRenamingTheSetItself()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 1, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null},
                "futureThing": 3
              }
            ] }
            """
        );

        Assert.True(NewStore().RenameSet("ZOA", "SR-DAY", "SR-EVENING"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement renamed = document.RootElement.GetProperty("sets")[0];
        Assert.Equal("SR-EVENING", renamed.GetProperty("name").GetString());
        Assert.Equal(3, renamed.GetProperty("futureThing").GetInt32());
    }

    [Fact]
    public void UnreadableFile_MakesASaveThrow_AndLeavesTheFileAlone()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 1, "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        FileStream held = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Assert.Throws<IOException>(() => NewStore().SaveSet("ZOA", Set("SR-NIGHT")));
        }
        finally
        {
            held.Dispose();
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Refusing to write"));
    }

    [Fact]
    public void SetWithAnOldTearoffMissingItsButton_Loads_WithNoWarning()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            {
              "version": 1,
              "sets": [
                {
                  "name": "SR-BAD",
                  "rangeNm": 40,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null},
                  "tearoffs": [ { "corner": "tl", "dx": 1, "dy": 2 } ]
                },
                {
                  "name": "SR-NIGHT",
                  "rangeNm": 30,
                  "templateId": "stars",
                  "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                  "kind": "stars",
                  "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                  "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
                }
              ]
            }
            """
        );

        Assert.Equal(["SR-BAD", "SR-NIGHT"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void CorruptFileWhoseBackupCannotBeWritten_LoadsEmpty_AndBothSavesThrow()
    {
        string setsPath = SetsPath("ZOA");
        WriteFile(setsPath, "{not json");
        Directory.CreateDirectory(setsPath + ".bak");
        string currentPath = CurrentPath("ZOA");
        WriteFile(currentPath, "{not json");
        Directory.CreateDirectory(currentPath + ".bak");

        ScopePrefSetStore store = NewStore();
        Assert.Empty(store.LoadSets("ZOA"));
        Assert.Null(store.LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));
        Assert.Throws<IOException>(() => store.SaveSet("ZOA", Set("SR-DAY")));
        Assert.Throws<IOException>(() => store.SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set(null)));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Could not back up"));
    }

    /// <summary>
    /// An unreadable current-state file is not refused because of the read alone: the save copies it to <c>.bak</c> first,
    /// and when that copy fails, as a handle held with no sharing denies every open, the write is refused so the only copy
    /// is not lost.
    /// </summary>
    [Fact]
    public void UnreadableCurrentFile_WhoseBackupCannotBeWritten_RefusesTheWrite_AndKeepsTheOriginal()
    {
        string path = CurrentPath("ZOA");
        WriteFile(
            path,
            """
            { "version": 1, "state": {
                "name": "SR-DAY", "rangeNm": 22, "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars", "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
            } }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        Exception? failure;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            failure = Record.Exception(() => NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33)));
        }

        Assert.IsType<IOException>(failure);
        Assert.Contains(_log.Warnings, warning => warning.Contains("Could not read"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Refusing to write"));
        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("SR-DAY", NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot)!.Name);
    }

    [Fact]
    public void UnknownVersion_Loads_LogsOneWarning_AndLeavesTheFileAlone()
    {
        string path = SetsPath("ZOA");
        WriteFile(
            path,
            """
            { "version": "x", "sets": [
              {
                "name": "SR-DAY",
                "rangeNm": 40,
                "templateId": "stars",
                "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
                "kind": "stars",
                "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
                "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
              }
            ] }
            """
        );
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));

        Assert.Single(_log.Warnings);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("ZOA", true)]
    [InlineData("N90", true)]
    [InlineData("ABCDEFGHIJKLMNOP", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("../x", false)]
    [InlineData("a b", false)]
    [InlineData("ABCDEFGHIJKLMNOPQ", false)]
    [InlineData("CON", false)]
    [InlineData("con", false)]
    [InlineData("NUL", false)]
    [InlineData("COM1", false)]
    [InlineData("com9", false)]
    [InlineData("LPT9", false)]
    [InlineData("LPT0", true)]
    public void IsSafeFacility_AcceptsOnlyShortIdsOfLettersDigitsUnderScoreAndDash(string? facility, bool expected) =>
        Assert.Equal(expected, ScopePrefSetStore.IsSafeFacility(facility));

    [Theory]
    [InlineData("sr-day", "SR-DAY")]
    [InlineData("ZOA", "ZOA")]
    [InlineData("abcdefghijklmnop", "ABCDEFGHIJKLMNOP")]
    public void TryNormalizeName_UpperCasesAValidName(string name, string expected)
    {
        Assert.True(ScopePrefSetStore.TryNormalizeName(name, out string? normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A B")]
    [InlineData("x/y")]
    [InlineData("ABCDEFGHIJKLMNOPQ")]
    [InlineData("con")]
    [InlineData("NUL")]
    public void TryNormalizeName_RefusesAnInvalidName(string name)
    {
        Assert.False(ScopePrefSetStore.TryNormalizeName(name, out string? normalized));
        Assert.Null(normalized);
    }

    [Theory]
    [InlineData("LoadSets")]
    [InlineData("FindSet")]
    [InlineData("SaveSet")]
    [InlineData("RenameSet")]
    [InlineData("DeleteSet")]
    public void UnsafeFacility_ThrowsArgumentExceptionNamingIt(string call)
    {
        ScopePrefSetStore store = NewStore();
        const string unsafeId = "../x";

        ArgumentException error = call switch
        {
            "LoadSets" => Assert.Throws<ArgumentException>(() => store.LoadSets(unsafeId)),
            "FindSet" => Assert.Throws<ArgumentException>(() => store.FindSet(unsafeId, "SR-DAY")),
            "SaveSet" => Assert.Throws<ArgumentException>(() => store.SaveSet(unsafeId, Set("SR-DAY"))),
            "RenameSet" => Assert.Throws<ArgumentException>(() => store.RenameSet(unsafeId, "SR-DAY", "SR-NIGHT")),
            "DeleteSet" => Assert.Throws<ArgumentException>(() => store.DeleteSet(unsafeId, "SR-DAY")),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "unknown call"),
        };

        Assert.Contains(unsafeId, error.Message);
    }

    [Fact]
    public void SavedMapTools_RoundTrip_ThePlacedRingAndTheWeatherSwitch()
    {
        ScopePrefSet set = Set("SR-DAY") with
        {
            MapTools = new ScopePrefMapTools(true, true, new ScopePrefRangeRing(true, 10, 37.5, -122.1), false, null),
        };

        NewStore().SaveSet("ZOA", set);

        ScopePrefSet loaded = Assert.Single(NewStore().LoadSets("ZOA"));

        Assert.Equal(set.MapTools, loaded.MapTools);
        Assert.Equal(new ScopePrefRangeRing(true, 10, 37.5, -122.1), loaded.MapTools.RangeRing);
        Assert.False(loaded.MapTools.Weather);
    }

    [Fact]
    public void SavedMapTools_RoundTrip_AnUnplacedRingKeepsItsNullCentre()
    {
        ScopePrefSet set = Set("SR-DAY") with
        {
            MapTools = new ScopePrefMapTools(false, false, new ScopePrefRangeRing(false, 10, null, null), true, null),
        };

        NewStore().SaveSet("ZOA", set);

        ScopePrefSet loaded = Assert.Single(NewStore().LoadSets("ZOA"));

        Assert.Equal(new ScopePrefRangeRing(false, 10, null, null), loaded.MapTools.RangeRing);
    }

    [Fact]
    public void CorruptFileWithoutABackup_IsBackedUpAtRead_AndTheSaveKeepsIt()
    {
        string path = SetsPath("ZOA");
        byte[] corrupt = "{not json"u8.ToArray();
        WriteFile(path, corrupt);

        ScopePrefSetStore store = NewStore();
        Assert.Empty(store.LoadSets("ZOA"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("Kept the corrupt"));
        Assert.Equal(corrupt, File.ReadAllBytes(path + ".bak"));

        store.SaveSet("ZOA", Set("SR-DAY"));

        Assert.Equal(corrupt, File.ReadAllBytes(path + ".bak"));
        Assert.Equal("SR-DAY", Assert.Single(store.LoadSets("ZOA")).Name);
    }

    [Fact]
    public void NewerCurrentFileWithUnknownEnvelopeFields_GetsABackupBeforeTheRewrite()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, $$"""{ "version": 9, "state": {{GoodEntry}}, "futureEnvelope": true }""");
        byte[] before = File.ReadAllBytes(path);

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(9, document.RootElement.GetProperty("version").GetInt32());
        Assert.False(document.RootElement.TryGetProperty("futureEnvelope", out _));
    }

    [Fact]
    public void VersionlessSetsFile_GetsABackupBeforeTheFirstRewrite_AndTheSecondWriteKeepsIt()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "sets": [ {{GoodEntry}} ] }""");
        byte[] before = File.ReadAllBytes(path);

        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-NIGHT"));
        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));

        store.SaveSet("ZOA", Set("SR-NIGHT"));
        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void Version0SetsFile_GetsABackupBeforeTheFirstRewrite()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "version": 0, "sets": [ {{GoodEntry}} ] }""");
        byte[] before = File.ReadAllBytes(path);

        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public void SetsNotAnArray_GetsABackupBeforeTheRewrite()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, """{ "version": 1, "sets": {} }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Empty(NewStore().LoadSets("ZOA"));
        NewStore().SaveSet("ZOA", Set("SR-DAY"));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void NullSetEntry_GetsABackupBeforeTheRewrite()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "version": 1, "sets": [ null, {{GoodEntry}} ] }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void UnreadableSetEntry_GetsABackupBeforeTheRewrite()
    {
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "version": 1, "sets": [ { "name": "SR-BAD", "rangeNm": "x" }, {{GoodEntry}} ] }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void SetWithARetiredTearoff_GetsNoBackup()
    {
        JsonObject entry = JsonNode.Parse(GoodEntry)!.AsObject();
        entry["tearoffs"] = new JsonArray(
            new JsonObject
            {
                ["corner"] = "tl",
                ["dx"] = 1,
                ["dy"] = 2,
            }
        );
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "version": 1, "sets": [ {{entry.ToJsonString()}} ] }""");

        Assert.Equal(["SR-DAY"], NewStore().LoadSets("ZOA").Select(set => set.Name));
        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.False(File.Exists(path + ".bak"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement day = document.RootElement.GetProperty("sets")[0];
        Assert.False(day.TryGetProperty("tearoffs", out _));
    }

    [Fact]
    public void CleanFile_IsWritten_WithNoBackup()
    {
        string path = SetsPath("ZOA");
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal(["SR-DAY", "SR-NIGHT"], store.LoadSets("ZOA").Select(set => set.Name));
    }

    [Fact]
    public void CurrentFileWithAnUnreadableState_GetsABackupBeforeTheRewrite()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, """{ "version": 1, "state": { "name": "SR-DAY", "rangeNm": "x" } }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Null(NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));
        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void CurrentFileWithUnknownEnvelopeFields_GetsABackupBeforeTheRewrite()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, $$"""{ "version": 1, "state": {{GoodEntry}}, "futureEnvelope": true }""");
        byte[] before = File.ReadAllBytes(path);

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(document.RootElement.TryGetProperty("futureEnvelope", out _));
    }

    [Fact]
    public void LossySetsWrite_DoesNotOverwriteAnExistingBackup()
    {
        string path = SetsPath("ZOA");
        byte[] earlier = "an earlier backup"u8.ToArray();
        WriteFile(path + ".bak", earlier);
        WriteFile(path, $$"""{ "sets": [ {{GoodEntry}} ] }""");

        NewStore().SaveSet("ZOA", Set("SR-NIGHT"));

        Assert.Equal(earlier, File.ReadAllBytes(path + ".bak"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("not backed up"));
    }

    [Fact]
    public void LossyCurrentWrite_DoesNotOverwriteAnExistingBackup()
    {
        string path = CurrentPath("ZOA");
        byte[] earlier = "an earlier backup"u8.ToArray();
        WriteFile(path + ".bak", earlier);
        WriteFile(path, $$"""{ "version": 1, "state": {{GoodEntry}}, "futureEnvelope": true }""");

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(earlier, File.ReadAllBytes(path + ".bak"));
        Assert.Contains(_log.Warnings, warning => warning.Contains("not backed up"));
    }

    [Theory]
    [InlineData("SaveSet")]
    [InlineData("RenameSet")]
    [InlineData("DeleteSet")]
    public void EverySetsWrite_BacksUpALossyFileBeforeWriting(string call)
    {
        string path = SetsPath("ZOA");
        WriteFile(path, $$"""{ "version": 1, "sets": [ null, {{GoodEntry}} ] }""");
        byte[] before = File.ReadAllBytes(path);

        ScopePrefSetStore store = NewStore();
        switch (call)
        {
            case "SaveSet":
                store.SaveSet("ZOA", Set("SR-NIGHT"));
                break;
            case "RenameSet":
                Assert.True(store.RenameSet("ZOA", "SR-DAY", "SR-EVENING"));
                break;
            case "DeleteSet":
                Assert.True(store.DeleteSet("ZOA", "SR-DAY"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(call), call, "unknown call");
        }

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void Version0CurrentFile_GetsABackupBeforeTheRewrite()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, $$"""{ "version": 0, "state": {{GoodEntry}} }""");
        byte[] before = File.ReadAllBytes(path);

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public void VersionlessCurrentFile_GetsABackupBeforeTheRewrite()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, $$"""{ "state": {{GoodEntry}} }""");
        byte[] before = File.ReadAllBytes(path);

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void CurrentFileWithANullState_GetsABackup()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, """{ "version": 1, "state": null }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Null(NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-DAY", 40));

        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void CurrentFileWithNoStateKey_GetsNoBackup()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, """{ "version": 1 }""");

        Assert.Null(NewStore().LoadPositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot));

        NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-DAY", 40));

        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void UnknownVersionCurrentFile_IsRefused_AndLeavesNoBackup()
    {
        string path = CurrentPath("ZOA");
        WriteFile(path, $$"""{ "version": "x", "state": {{GoodEntry}}, "futureEnvelope": true }""");
        byte[] before = File.ReadAllBytes(path);

        Assert.Throws<IOException>(() => NewStore().SavePositionCurrent("ZOA", ScopePrefSetStore.PrimarySlot, Set("SR-NIGHT", 33)));

        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>An entry every key this build requires; the drop tests remove one key at a time from it.</summary>
    private const string GoodEntry = """
        {
          "name": "SR-DAY",
          "rangeNm": 40,
          "templateId": "stars",
          "db": {"line4":true,"hoverDwell":false,"atpa":true,"atpaAlertCones":true,"atpaMonitorCones":true,"eramCaRing":true,"charSize":14},
          "kind": "stars",
          "lens": {"enabled":false,"path":false,"queue":false,"checkIn":false},
          "mapTools": {"mva":false,"lock":false,"rangeRing":null,"weather":null,"fixesAndMarkers":null}
        }
        """;

    [Fact]
    public void ListFiles_ListsTheThreeFolders_WithoutBackupsOrStrayFiles()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveSet("ZOA", Set("SR-DAY"));
        store.SavePositionCurrent("OAK_TWR", 2, Set(null));
        store.SaveScenarioCurrent("SA", ScopePrefSetStore.PrimarySlot, Set(null));
        WriteFile(SetsPath("ZOA") + ".bak", "{}");
        WriteFile(Path.Combine(_root, "current", "ZOA.json"), "{}");
        WriteFile(Path.Combine(_root, "prefsets", "notes.txt"), "x");

        Assert.Equal(["current-position/OAK_TWR#2.json", "current-scenario/SA.json", "prefsets/ZOA.json"], store.ListFiles());
    }

    [Fact]
    public void WriteFile_BacksUpALossyFileOnce_AndRefusesAnythingButAJsonObjectUnderTheFolders()
    {
        ScopePrefSetStore store = NewStore();
        WriteFile(SetsPath("ZOA"), """{"sets":[]}""");
        byte[] incoming = System.Text.Encoding.UTF8.GetBytes("""{"version":1,"sets":[]}""");

        store.WriteFile("prefsets/ZOA.json", incoming);

        Assert.Equal("""{"sets":[]}""", File.ReadAllText(SetsPath("ZOA") + ".bak"));
        Assert.Equal(incoming, File.ReadAllBytes(SetsPath("ZOA")));
        Assert.Throws<ArgumentException>(() => store.WriteFile("../ZOA.json", incoming));
        Assert.Throws<ArgumentException>(() => store.WriteFile("prefsets/ZOA.json.bak", incoming));
        Assert.Throws<InvalidDataException>(() => store.WriteFile("prefsets/NCT.json", System.Text.Encoding.UTF8.GetBytes("[]")));
        Assert.False(File.Exists(SetsPath("NCT")));
    }

    [Theory]
    [InlineData("current-position/OAK_TWR#2.json", true)]
    [InlineData("current-scenario/SA#10.json", true)]
    [InlineData("current-position/OAK_TWR#02.json", false)]
    [InlineData("current-position/OAK_TWR#1.json", false)]
    [InlineData("current-position/OAK_TWR#.json", false)]
    [InlineData("current-position/oak_twr.json", false)]
    [InlineData("current-position/oak_twr#2.json", false)]
    [InlineData("current-scenario/01jabc.json", true)]
    public void AcceptsPath_TakesOnlyTheSlotFormASaveWrites(string path, bool accepted) => Assert.Equal(accepted, NewStore().AcceptsPath(path));

    private ScopePrefSetStore NewStore() => new(_root, _log);

    private string SetsPath(string facility) => Path.Combine(_root, "prefsets", $"{facility}.json");

    private string CurrentPath(string facility) => Path.Combine(_root, "current-position", $"{facility}.json");

    private static void WriteFile(string path, string contents) => WriteFile(path, System.Text.Encoding.UTF8.GetBytes(contents));

    private static void WriteFile(string path, byte[] contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
    }

    private static ScopePrefSet Set(string? name, double rangeNm = 40) =>
        new()
        {
            Name = name,
            RangeNm = rangeNm,
            CenterLat = 37.5,
            CenterLon = -122.5,
            Db = new ScopePrefDb(true, false, true, true, true, true, 14),
            Kind = "stars",
            Lens = new ScopePrefLens(false, false, false, false),
            MapTools = new ScopePrefMapTools(false, false, null, null, null),
        };

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
