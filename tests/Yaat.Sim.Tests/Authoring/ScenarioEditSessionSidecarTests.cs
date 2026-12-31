using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioEditSession.Open"/>: the session holds the working copy merged with the scenario sidecar kept beside
/// it, and a save writes the YAAT-only parts to the sidecar and the rest to the copy, refusing before any byte when either
/// file changed on disk since it was read.
/// </summary>
public sealed class ScenarioEditSessionSidecarTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string Id = "S1";

    private const string Plain = """
        {
          "id": "S1", "name": "Sidecar session", "artccId": "ZOA",
          "aircraft": [{"id": "A1", "aircraftId": "N1"}], "aircraftGenerators": [{"id": "ifr-1", "runway": "28R"}]
        }
        """;

    private const string WithParts = """
        {
          "id": "S1", "name": "Sidecar session", "artccId": "ZOA", "liveSession": true,
          "aircraft": [{"id": "A1", "aircraftId": "N1", "yaatTaxiSeconds": 30, "yaatRpoNote": "Late call"}],
          "aircraftGenerators": [{"id": "ifr-1", "runway": "28R", "enabled": false}],
          "vfrArrivalGenerators": [{"id": "vfr-1"}],
          "overflightGenerators": [{"id": "ovf-1"}]
        }
        """;

    private const string SidecarParts = """
        {
          "vfrArrivalGenerators": [{"id": "vfr-side"}],
          "liveSession": true,
          "aircraftGeneratorsEnabled": {"ifr-1": false},
          "aircraft": {"A1": {"yaatTaxiSeconds": 90}}
        }
        """;

    private const string RoomOnly =
        "{\n  \"activeRunways\": {\n    \"OAK\": [\n      \"28R\"\n    ]\n  },\n  \"studentLowestPosition\": \"TWR\"\n}\n";

    private static readonly string[] ScenarioKeys =
    [
        "liveSession",
        "vfrArrivalGenerators",
        "overflightGenerators",
        "aircraftGeneratorsEnabled",
        "aircraft",
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-edit-session-sidecar-" + Guid.NewGuid().ToString("N"));

    public ScenarioEditSessionSidecarTests()
    {
        Directory.CreateDirectory(_root);
    }

    private string StoreRoot => Path.Combine(_root, "store");

    // The working copy's local scenario sidecar, beside it in the store.
    private string SidecarPath => Path.Combine(StoreRoot, Zoa, "local", Id + LocalScenarioStore.ScenarioSidecarSuffix);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private LocalScenarioStore NewStore(string copyText, int kept = 3)
    {
        var store = new LocalScenarioStore(StoreRoot, TimeProvider.System, () => kept, null);
        store.CreateLocalScenario(Zoa, copyText, Id);
        return store;
    }

    private void WriteSidecar(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SidecarPath)!);
        File.WriteAllText(SidecarPath, text);
    }

    private static JsonObject Parse(string text) => JsonNode.Parse(text)!.AsObject();

    private static JsonObject CopyJson(LocalScenarioStore store) => Parse(store.ReadWorkingCopyText(Zoa, Id));

    // The backups of the working copy's text alone, not of its local scenario sidecar (kept in the sidecar/ subfolder).
    private int CopyBackupCount() =>
        Directory.Exists(Path.Combine(StoreRoot, "_backups", Zoa, Id))
            ? Directory.EnumerateFiles(Path.Combine(StoreRoot, "_backups", Zoa, Id), "*.json").Count()
            : 0;

    // The texts of the local scenario sidecar's backups (the sidecar/ subfolder of the copy's backups), oldest first.
    private string[] LocalSidecarBackupTexts()
    {
        string folder = Path.Combine(StoreRoot, "_backups", Zoa, Id, "sidecar");
        return Directory.Exists(folder) ? [.. Directory.GetFiles(folder).Order(StringComparer.Ordinal).Select(File.ReadAllText)] : [];
    }

    private int BackupCount() =>
        Directory.Exists(Path.Combine(StoreRoot, "_backups"))
            ? Directory.EnumerateFiles(Path.Combine(StoreRoot, "_backups"), "*.json", SearchOption.AllDirectories).Count()
            : 0;

    [Fact]
    public void Open_MergesTheSidecarIntoTheDocument()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(SidecarParts);

        var session = ScenarioEditSession.Open(store, Zoa, Id);

        Assert.Equal(ScenarioSidecarOff.None, session.SidecarOff);
        Assert.Null(session.SidecarNote);
        Assert.Equal("vfr-side", Assert.Single(session.Document.Scenario.VfrArrivalGenerators).Id);
        Assert.True(session.Document.Scenario.LiveSession);
        JsonObject doc = Parse(session.Document.Write());
        Assert.False(doc["aircraftGenerators"]![0]!["enabled"]!.GetValue<bool>());
        Assert.Equal(90, doc["aircraft"]![0]!["yaatTaxiSeconds"]!.GetValue<int>());
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Save_MovesEveryYaatOnlyPartToTheSidecar()
    {
        LocalScenarioStore store = NewStore(WithParts);
        WriteSidecar(RoomOnly);
        JsonObject before = Parse(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        ScenarioSaveResult result = session.Save();

        Assert.Equal(ScenarioSaveOutcome.Saved, result.Outcome);
        Assert.False(session.IsDirty);
        JsonObject copy = CopyJson(store);
        Assert.Equal("Renamed", copy["name"]!.GetValue<string>());
        Assert.All(ScenarioKeys.Where(k => k != "aircraft"), key => Assert.False(copy.ContainsKey(key), key));
        Assert.False(copy["aircraftGenerators"]![0]!.AsObject().ContainsKey("enabled"));
        Assert.False(copy["aircraft"]![0]!.AsObject().ContainsKey("yaatTaxiSeconds"));
        Assert.False(copy["aircraft"]![0]!.AsObject().ContainsKey("yaatRpoNote"));
        JsonObject sidecar = Parse(File.ReadAllText(SidecarPath));
        Assert.All(ScenarioKeys, key => Assert.True(sidecar.ContainsKey(key), key));
        Assert.Equal("Late call", sidecar["aircraft"]!["A1"]!["yaatRpoNote"]!.GetValue<string>());
        Assert.Equal(before["activeRunways"]!.ToJsonString(), sidecar["activeRunways"]!.ToJsonString());
        Assert.Equal(before["studentLowestPosition"]!.ToJsonString(), sidecar["studentLowestPosition"]!.ToJsonString());
        Assert.StartsWith(
            RoomOnly[..RoomOnly.IndexOf("  \"studentLowestPosition\"", StringComparison.Ordinal)],
            File.ReadAllText(SidecarPath),
            StringComparison.Ordinal
        );

        var reopened = ScenarioEditSession.Open(store, Zoa, Id);
        JsonObject merged = Parse(reopened.Document.Write());
        Assert.Equal("Renamed", reopened.Document.Scenario.Name);
        Assert.True(reopened.Document.Scenario.LiveSession);
        Assert.Equal("vfr-1", Assert.Single(reopened.Document.Scenario.VfrArrivalGenerators).Id);
        Assert.Equal("ovf-1", Assert.Single(reopened.Document.Scenario.OverflightGenerators).Id);
        Assert.False(merged["aircraftGenerators"]![0]!["enabled"]!.GetValue<bool>());
        Assert.Equal(30, merged["aircraft"]![0]!["yaatTaxiSeconds"]!.GetValue<int>());
        Assert.Equal("Late call", merged["aircraft"]![0]!["yaatRpoNote"]!.GetValue<string>());
        Assert.False(reopened.IsDirty);
    }

    [Fact]
    public void Save_EditOfAMovedPart_WritesTheSidecar()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(SidecarParts);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Live session off", s => s.LiveSession = false);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.False(Parse(File.ReadAllText(SidecarPath))["liveSession"]!.GetValue<bool>());
        Assert.False(CopyJson(store).ContainsKey("liveSession"));
        Assert.False(ScenarioEditSession.Open(store, Zoa, Id).Document.Scenario.LiveSession);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Save_NoYaatOnlyParts_WritesNoSidecar()
    {
        LocalScenarioStore store = NewStore(Plain);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.False(File.Exists(SidecarPath));
        Assert.Equal("Renamed", CopyJson(store)["name"]!.GetValue<string>());
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Save_SidecarChangedOnDisk_RefusesBeforeAnyByte()
    {
        LocalScenarioStore store = NewStore(WithParts);
        WriteSidecar(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        WriteSidecar(RoomOnly.Replace("TWR", "GND", StringComparison.Ordinal));
        byte[] copyBefore = File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id));
        byte[] sidecarBefore = File.ReadAllBytes(SidecarPath);

        ScenarioSaveResult result = session.Save();

        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, result.Outcome);
        Assert.Equal(ScenarioSaveFile.Sidecar, result.ChangedFile);
        Assert.Equal(SidecarPath, result.ChangedPath);
        Assert.Equal($"Nothing was saved: the file changed on disk since it was opened ({SidecarPath}).", result.Reason);
        Assert.Equal(copyBefore, File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id)));
        Assert.Equal(sidecarBefore, File.ReadAllBytes(SidecarPath));
        Assert.True(session.IsDirty);
    }

    [Fact]
    public void Save_CopyChangedOnDisk_RefusesBeforeAnyByte()
    {
        LocalScenarioStore store = NewStore(WithParts);
        WriteSidecar(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        string copyPath = store.GetWorkingCopyPath(Zoa, Id);
        File.WriteAllText(copyPath, WithParts.Replace("Sidecar session", "Changed elsewhere", StringComparison.Ordinal));
        byte[] copyBefore = File.ReadAllBytes(copyPath);
        byte[] sidecarBefore = File.ReadAllBytes(SidecarPath);

        ScenarioSaveResult result = session.Save();

        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, result.Outcome);
        Assert.Equal(ScenarioSaveFile.WorkingCopy, result.ChangedFile);
        Assert.Equal(copyPath, result.ChangedPath);
        Assert.Equal(copyBefore, File.ReadAllBytes(copyPath));
        Assert.Equal(sidecarBefore, File.ReadAllBytes(SidecarPath));
        Assert.True(session.IsDirty);
    }

    [Fact]
    public void Save_SidecarWrittenThenCopyFails_RefreshesSidecarStampAndStaysDirty()
    {
        LocalScenarioStore store = NewStore(WithParts);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        string blocker = Path.Combine(StoreRoot, "_backups", Zoa, Id);
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the backup folder goes");

        Exception? failure = Record.Exception(() => session.Save());
        File.Delete(blocker);

        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.True(File.Exists(SidecarPath));
        Assert.True(session.IsDirty);
        Assert.True(CopyJson(store)["liveSession"]!.GetValue<bool>());

        ScenarioSaveResult again = session.Save();

        Assert.Equal(ScenarioSaveOutcome.Saved, again.Outcome);
        Assert.False(session.IsDirty);
        Assert.False(CopyJson(store).ContainsKey("liveSession"));
    }

    [Fact]
    public void Save_MoveWithBackupsZero_TakesOneBackup()
    {
        LocalScenarioStore store = NewStore(WithParts, kept: 0);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.Equal(1, BackupCount());

        _ = session.Edit("Rename", s => s.Name = "Renamed again");
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.Equal(1, BackupCount());
    }

    [Fact]
    public void Save_BacksUpTheLocalSidecarsOldBytes_BeforeWritingIt()
    {
        LocalScenarioStore store = NewStore(Plain);
        File.WriteAllText(store.GetScenarioSidecarPath(Zoa, Id), RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("OAK", ["28L"]));
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal([RoomOnly], LocalSidecarBackupTexts());
        Assert.Contains("28L", File.ReadAllText(store.GetScenarioSidecarPath(Zoa, Id)), StringComparison.Ordinal);
    }

    [Fact]
    public void SidecarOnlySave_BacksUpTheLocalSidecar()
    {
        LocalScenarioStore store = NewStore(Plain);
        File.WriteAllText(store.GetScenarioSidecarPath(Zoa, Id), RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.EditSidecarOnly("Edit student lowest position", session.SidecarOnly.WithLowestPosition(AtcPositionLevel.Ground));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal([RoomOnly], LocalSidecarBackupTexts());
        Assert.Equal(0, CopyBackupCount());
    }

    [Fact]
    public void Save_SidecarBackupFails_RefusesBeforeAnyByte()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.EditSidecarOnly("Edit student lowest position", session.SidecarOnly.WithLowestPosition(AtcPositionLevel.Ground));
        string blocker = Path.Combine(StoreRoot, "_backups", Zoa, Id, "sidecar");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the sidecar backup folder goes");
        byte[] copyBefore = File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id));
        byte[] sidecarBefore = File.ReadAllBytes(SidecarPath);

        ScenarioSaveResult result = session.Save();

        Assert.Equal(ScenarioSaveOutcome.SidecarFailed, result.Outcome);
        Assert.StartsWith(ScenarioEditSession.SidecarBackupFailedLead, result.Reason, StringComparison.Ordinal);
        Assert.Equal(sidecarBefore, File.ReadAllBytes(SidecarPath));
        Assert.Equal(copyBefore, File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id)));
        Assert.True(session.IsDirty);
    }

    [Fact]
    public void ForcedMove_BacksUpALocalSidecarThatExisted()
    {
        LocalScenarioStore store = NewStore(WithParts, kept: 0);
        File.WriteAllText(store.GetScenarioSidecarPath(Zoa, Id), "{}");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal(["{}"], LocalSidecarBackupTexts());
        Assert.Equal(1, CopyBackupCount());
    }

    [Fact]
    public void ForcedMove_CreatingTheLocalSidecar_BacksUpNoSidecar()
    {
        LocalScenarioStore store = NewStore(WithParts, kept: 0);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Empty(LocalSidecarBackupTexts());
        Assert.True(File.Exists(store.GetScenarioSidecarPath(Zoa, Id)));
    }

    [Fact]
    public void SidecarHomeIsBesideTheWorkingCopy()
    {
        LocalScenarioStore store = NewStore(WithParts);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal(ScenarioSidecarOff.None, session.SidecarOff);
        Assert.Null(session.SidecarNote);
        Assert.True(session.HoldsSidecar);
        Assert.Null(CopyJson(store)["liveSession"]);
        Assert.True(File.Exists(store.GetScenarioSidecarPath(Zoa, Id)));
    }

    [Fact]
    public void Save_MovesTheYaatOnlyParts_IntoTheLocalSidecar_WithOneForcedCopyBackup()
    {
        LocalScenarioStore store = NewStore(WithParts, kept: 0);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject sidecar = Parse(File.ReadAllText(store.GetScenarioSidecarPath(Zoa, Id)));
        Assert.True(sidecar["liveSession"]!.GetValue<bool>());
        Assert.NotNull(sidecar["vfrArrivalGenerators"]);
        Assert.Null(CopyJson(store)["liveSession"]);
        Assert.Null(CopyJson(store)["vfrArrivalGenerators"]);
        Assert.Equal(1, CopyBackupCount());
    }

    [Fact]
    public void SidecarWritingOff_UnreadableSidecar()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("{ not json");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Live session on", s => s.LiveSession = true);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal(ScenarioSidecarOff.UnreadableSidecar, session.SidecarOff);
        Assert.Contains(SidecarPath, session.SidecarNote, StringComparison.Ordinal);
        Assert.True(CopyJson(store)["liveSession"]!.GetValue<bool>());
        Assert.Equal("{ not json", File.ReadAllText(SidecarPath));
    }

    [Fact]
    public void Save_MoveWritesTheCopyIndented()
    {
        LocalScenarioStore store = NewStore(WithParts);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        string copy = store.ReadWorkingCopyText(Zoa, Id);
        Assert.Equal(JsonNode.Parse(copy)!.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), copy);
        Assert.Contains("\n  \"name\"", copy.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_SecondSidecarOnlyEdit_LeavesTheCopyBytes()
    {
        LocalScenarioStore store = NewStore(WithParts);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        byte[] copyBefore = File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id));

        _ = session.Edit("Live session off", s => s.LiveSession = false);
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal(copyBefore, File.ReadAllBytes(store.GetWorkingCopyPath(Zoa, Id)));
        Assert.False(Parse(File.ReadAllText(SidecarPath))["liveSession"]!.GetValue<bool>());
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void SidecarWritingOff_CaseVariantOwnedKey()
    {
        LocalScenarioStore store = NewStore(Plain);
        const string Variant = """{"LiveSession": true}""";
        WriteSidecar(Variant);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal(ScenarioSidecarOff.UnreadableSidecar, session.SidecarOff);
        Assert.Contains("spells LiveSession", session.SidecarNote, StringComparison.Ordinal);
        Assert.False(session.Document.Scenario.LiveSession);
        Assert.Equal("Renamed", CopyJson(store)["name"]!.GetValue<string>());
        Assert.Equal(Variant, File.ReadAllText(SidecarPath));
    }

    [Fact]
    public void Save_KeepsUnmatchedSidecarEntries_DropsADeletedAircraft()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(
            """
            {
              "aircraftGeneratorsEnabled": {"ifr-1": false, "ghost-gen": true},
              "aircraft": {"A1": {"yaatTaxiSeconds": 90}, "GHOST": {"yaatTaxiSeconds": 5}}
            }
            """
        );
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Delete A1", s => s.Aircraft.RemoveAll(a => a.Id == "A1"));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject sidecar = Parse(File.ReadAllText(SidecarPath));
        JsonObject aircraft = sidecar["aircraft"]!.AsObject();
        Assert.False(aircraft.ContainsKey("A1"));
        Assert.Equal(5, aircraft["GHOST"]!["yaatTaxiSeconds"]!.GetValue<int>());
        Assert.True(sidecar["aircraftGeneratorsEnabled"]!["ghost-gen"]!.GetValue<bool>());
        Assert.False(sidecar["aircraftGeneratorsEnabled"]!["ifr-1"]!.GetValue<bool>());
    }

    [Fact]
    public void Save_UnmatchedIdTheDocumentNowHas_IsNotWrittenBack()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"aircraft": {"A1": {"yaatTaxiSeconds": 90}, "GHOST": {"yaatTaxiSeconds": 5}}}""");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Add GHOST", s => s.Aircraft.Add(new Yaat.Sim.Scenarios.ScenarioAircraft { Id = "GHOST", AircraftId = "N2" }));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject aircraft = Parse(File.ReadAllText(SidecarPath))["aircraft"]!.AsObject();
        Assert.False(aircraft.ContainsKey("GHOST"));
        Assert.Equal(90, aircraft["A1"]!["yaatTaxiSeconds"]!.GetValue<int>());
    }

    [Fact]
    public void Save_UnmatchedGeneratorIdTheDocumentNowHas_IsNotWrittenBack()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"aircraftGeneratorsEnabled": {"ghost-gen": true}}""");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit(
            "Add ghost-gen",
            s => s.AircraftGenerators.Add(new Yaat.Sim.Scenarios.ScenarioGeneratorConfig { Id = "ghost-gen", Runway = "28R" })
        );

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject? enabled = Parse(File.ReadAllText(SidecarPath))["aircraftGeneratorsEnabled"]?.AsObject();
        Assert.False(enabled?.ContainsKey("ghost-gen") ?? false);
    }

    [Fact]
    public void Overwrite_OfAChangedSidecar_WritesTheSidecarOnlyValuesTheEditorShows()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        File.WriteAllText(SidecarPath, RoomOnly.Replace("TWR", "GND", StringComparison.Ordinal).Replace("28R", "28L", StringComparison.Ordinal));

        ScenarioSaveResult refused = session.Save();
        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject sidecar = Parse(File.ReadAllText(SidecarPath));
        Assert.Equal("TWR", sidecar["studentLowestPosition"]!.GetValue<string>());
        Assert.Equal(["28R"], sidecar["activeRunways"]!["OAK"]!.AsArray().Select(token => token!.GetValue<string>()));
    }

    [Fact]
    public void Save_CopyChangedAfterTheChecks_RefusesWithTheStampNow_AndAdoptingWrites()
    {
        LocalScenarioStore store = NewStore(Plain);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        string copyPath = store.GetWorkingCopyPath(Zoa, Id);
        string outside = Plain.Replace("Sidecar session", "Changed elsewhere", StringComparison.Ordinal);
        session.BeforeCopyWrite = () => File.WriteAllText(copyPath, outside);

        ScenarioSaveResult refused = session.Save();

        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        Assert.Equal(ScenarioSaveFile.WorkingCopy, refused.ChangedFile);
        Assert.Equal($"Nothing was saved: the file changed on disk since it was opened ({copyPath}).", refused.Reason);
        Assert.False(refused.SidecarWritten);
        Assert.True(refused.Changes?.CopyChanged);
        Assert.Equal(ScenarioFileStamp.Of(outside), refused.Changes?.CopyStamp);
        Assert.False(refused.Changes?.SidecarChanged);
        Assert.True(session.IsDirty);
        session.BeforeCopyWrite = null;
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.False(session.IsDirty);
        Assert.Equal("Renamed", CopyJson(store)["name"]!.GetValue<string>());
    }

    [Fact]
    public void Save_CopyRefusedAfterTheSidecarWasWritten_SaysSo_AndAdoptingFinishesTheMove()
    {
        LocalScenarioStore store = NewStore(WithParts);
        WriteSidecar(RoomOnly);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        string copyPath = store.GetWorkingCopyPath(Zoa, Id);
        string outside = WithParts.Replace("Sidecar session", "Changed elsewhere", StringComparison.Ordinal);
        session.BeforeCopyWrite = () => File.WriteAllText(copyPath, outside);

        ScenarioSaveResult refused = session.Save();

        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        Assert.Equal(ScenarioSaveFile.WorkingCopy, refused.ChangedFile);
        Assert.Equal($"The sidecar was saved, the scenario file was not: it changed on disk since it was opened ({copyPath}).", refused.Reason);
        Assert.True(refused.SidecarWritten);
        Assert.True(refused.Changes?.CopyChanged);
        Assert.Equal(ScenarioFileStamp.Of(outside), refused.Changes?.CopyStamp);
        Assert.False(refused.Changes?.SidecarChanged);
        Assert.True(session.IsDirty);
        Assert.True(Parse(File.ReadAllText(SidecarPath))["liveSession"]!.GetValue<bool>());
        session.BeforeCopyWrite = null;
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.False(session.IsDirty);
        Assert.False(CopyJson(store).ContainsKey("liveSession"));
    }

    [Fact]
    public void AdoptChanges_WritesOverTheChangeOnDisk()
    {
        LocalScenarioStore store = NewStore(Plain);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        File.WriteAllText(store.GetWorkingCopyPath(Zoa, Id), Plain.Replace("Sidecar session", "Changed elsewhere", StringComparison.Ordinal));

        ScenarioSaveResult refused = session.Save();
        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.False(session.IsDirty);
        Assert.Equal("Renamed", CopyJson(store)["name"]!.GetValue<string>());
    }

    [Fact]
    public void AdoptChanges_AFurtherChangeIsStillRefused()
    {
        LocalScenarioStore store = NewStore(Plain);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        string copyPath = store.GetWorkingCopyPath(Zoa, Id);
        File.WriteAllText(copyPath, Plain.Replace("Sidecar session", "Changed elsewhere", StringComparison.Ordinal));
        ScenarioSaveResult refused = session.Save();
        session.AdoptChanges(refused.Changes!);
        File.WriteAllText(copyPath, WithParts.Replace("Sidecar session", "Changed again", StringComparison.Ordinal));

        ScenarioSaveResult again = session.Save();

        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, again.Outcome);
        Assert.Equal(ScenarioSaveFile.WorkingCopy, again.ChangedFile);
        Assert.True(session.IsDirty);
    }

    private const string RunwaysBytes = "\"activeRunways\": {\n    \"OAK\": [\n      \"28R\"\n    ]\n  }";

    private const string LowestBytes = "\"studentLowestPosition\": \"TWR\"";

    private ScenarioEditSession OpenOverRoomOnly()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar(RoomOnly);
        return ScenarioEditSession.Open(store, Zoa, Id);
    }

    [Fact]
    public void Open_ReadsTheActiveRunwaysAndTheStudentsLowestPosition()
    {
        ScenarioEditSession session = OpenOverRoomOnly();

        Assert.True(session.HoldsSidecar);
        Assert.Equal(["28R"], session.SidecarOnly.ActiveRunwayTokens["OAK"]);
        Assert.Equal(AtcPositionLevel.Tower, session.SidecarOnly.StudentLowestPosition);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void EditSidecarOnly_IsOneUndoStep_UndoAndRedoRestoreIt()
    {
        ScenarioEditSession session = OpenOverRoomOnly();
        ScenarioSidecarOnly opened = session.SidecarOnly;
        int replaced = 0;
        session.DocumentReplaced += (_, _) => replaced++;

        Assert.True(
            session.EditSidecarOnly("Edit active runways", opened.WithRunways("OAK", ["28L", "28R"]).WithLowestPosition(AtcPositionLevel.Ground))
        );
        Assert.True(session.IsDirty);
        Assert.Equal("Edit active runways", session.UndoDescription);

        Assert.True(session.Undo());
        Assert.True(session.SidecarOnly.SameAs(opened));
        Assert.False(session.IsDirty);
        Assert.True(session.Redo());
        Assert.Equal(["28L", "28R"], session.SidecarOnly.ActiveRunwayTokens["OAK"]);
        Assert.Equal(AtcPositionLevel.Ground, session.SidecarOnly.StudentLowestPosition);
        Assert.True(session.IsDirty);
        Assert.Equal(2, replaced);
    }

    [Fact]
    public void EditSidecarOnly_TheSameValue_RecordsNothing_StaysClean()
    {
        ScenarioEditSession session = OpenOverRoomOnly();

        Assert.False(session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("OAK", ["28R"])));

        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Save_ChangedLowestPosition_WritesIt_KeepsTheRunwaysBytes()
    {
        ScenarioEditSession session = OpenOverRoomOnly();
        _ = session.EditSidecarOnly("Edit student lowest position", session.SidecarOnly.WithLowestPosition(AtcPositionLevel.Approach));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.False(session.IsDirty);
        string text = File.ReadAllText(SidecarPath);
        Assert.Contains(RunwaysBytes, text, StringComparison.Ordinal);
        Assert.Equal("APP", Parse(text)["studentLowestPosition"]!.GetValue<string>());
    }

    [Fact]
    public void Save_ChangedRunways_WritesThem_KeepsTheLowestPositionBytes()
    {
        ScenarioEditSession session = OpenOverRoomOnly();
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("OAK", ["28L", "D28R"]));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        string text = File.ReadAllText(SidecarPath);
        Assert.Contains(LowestBytes, text, StringComparison.Ordinal);
        Assert.Equal(["28L", "D28R"], Parse(text)["activeRunways"]!["OAK"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public void Save_ClearedFields_RemoveTheirKeys()
    {
        ScenarioEditSession session = OpenOverRoomOnly();
        _ = session.EditSidecarOnly("Clear", session.SidecarOnly.WithRunways("OAK", null).WithLowestPosition(null));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject sidecar = Parse(File.ReadAllText(SidecarPath));
        Assert.False(sidecar.ContainsKey("activeRunways"));
        Assert.False(sidecar.ContainsKey("studentLowestPosition"));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Save_NoneAirport_IsWrittenAsAnEmptyList()
    {
        ScenarioEditSession session = OpenOverRoomOnly();
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("SFO", []));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject runways = Parse(File.ReadAllText(SidecarPath))["activeRunways"]!.AsObject();
        Assert.Empty(runways["SFO"]!.AsArray());
        Assert.Equal("28R", runways["OAK"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Save_SidecarOnlyEdit_NoSidecarFile_CreatesIt()
    {
        LocalScenarioStore store = NewStore(Plain);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.EditSidecarOnly("Edit student lowest position", session.SidecarOnly.WithLowestPosition(AtcPositionLevel.Ground));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal("GND", Parse(File.ReadAllText(SidecarPath))["studentLowestPosition"]!.GetValue<string>());
    }

    [Fact]
    public void Save_UnreadRunwayEntry_RefusesARunwaysChange_AndKeepsTheEntryOtherwise()
    {
        LocalScenarioStore store = NewStore(Plain);
        const string sidecar = """{"activeRunways": {"OAK": ["28R"], "SFO": ["28 L"]}}""";
        WriteSidecar(sidecar);
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        Assert.Equal(["SFO"], session.SidecarOnly.UnreadRunwayAirports);
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("OAK", ["28L"]));

        ScenarioSaveResult refused = session.Save();

        Assert.Equal(ScenarioSaveOutcome.Refused, refused.Outcome);
        Assert.Contains("SFO", refused.Reason, StringComparison.Ordinal);
        Assert.Equal(sidecar, File.ReadAllText(SidecarPath));
        Assert.True(session.Undo());
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.Contains("\"28 L\"", File.ReadAllText(SidecarPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_HandWrittenEmptyActiveRunways_CountsAsSet_SilencesTheArwyFinding_AndIsKept()
    {
        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {}}""");
        var session = ScenarioEditSession.Open(store, Zoa, Id);

        Assert.True(session.SidecarOnly.HasActiveRunways);
        var inputs = new ScenarioEditInputs(() => true, null, null, null, null, session.SidecarOnly);
        Assert.DoesNotContain(ScenarioEditChecks.Run(session.Document.Scenario, inputs), i => i.Field == ScenarioEditFields.Triggers);
        var none = new ScenarioEditInputs(() => true, null, null, null, null, ScenarioSidecarOnly.Empty);
        Assert.Contains(ScenarioEditChecks.Run(session.Document.Scenario, none), i => i.Field == ScenarioEditFields.Triggers);

        _ = session.Edit("Rename", s => s.Name = "Renamed");
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.Contains("\"activeRunways\": {}", File.ReadAllText(SidecarPath), StringComparison.Ordinal);
    }

    [Fact]
    public void RunwaysEdit_AfterNavdataLoads_OfAKeyOpenedBeforeIt_SavesOneEntry()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"PHNL": ["8L"]}}""");
        ScenarioEditSession session;
        using (NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting()))
        {
            session = ScenarioEditSession.Open(store, Zoa, Id);
            Assert.Equal(["PHNL"], session.SidecarOnly.ActiveRunwayTokens.Keys);
        }

        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        string airport = NavigationDatabase.NormalizeAirport("PHNL");
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways(airport, ["04R"]));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject runways = Parse(File.ReadAllText(SidecarPath))["activeRunways"]!.AsObject();
        Assert.Equal([airport], runways.Select(entry => entry.Key));
        Assert.Equal(["04R"], runways[airport]!.AsArray().Select(token => token!.GetValue<string>()));
    }

    [Fact]
    public void Overwrite_OfAChangedSidecar_WritesARunwayKeyOpenedBeforeNavdataLoads()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"PHNL": ["08L"]}}""");
        ScenarioEditSession session;
        using (NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting()))
        {
            session = ScenarioEditSession.Open(store, Zoa, Id);
        }

        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        string airport = NavigationDatabase.NormalizeAirport("PHNL");
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        File.WriteAllText(SidecarPath, """{"activeRunways": {"PHNL": ["08L"]}, "studentLowestPosition": "GND"}""");

        ScenarioSaveResult refused = session.Save();
        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject runways = Parse(File.ReadAllText(SidecarPath))["activeRunways"]!.AsObject();
        Assert.Equal([airport], runways.Select(entry => entry.Key));
        Assert.Equal(["08L"], runways[airport]!.AsArray().Select(token => token!.GetValue<string>()));
    }

    [Fact]
    public void UndoAfterASave_OfARunwayKeyOpenedBeforeNavdataLoads_WritesOneEntry()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"PHNL": ["08L"]}}""");
        ScenarioEditSession session;
        using (NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting()))
        {
            session = ScenarioEditSession.Open(store, Zoa, Id);
        }

        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        string airport = NavigationDatabase.NormalizeAirport("PHNL");
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways(airport, ["04R"]));
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);
        Assert.True(session.Undo());

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject runways = Parse(File.ReadAllText(SidecarPath))["activeRunways"]!.AsObject();
        Assert.Equal([airport], runways.Select(entry => entry.Key));
        Assert.Equal(["08L"], runways[airport]!.AsArray().Select(token => token!.GetValue<string>()));
    }

    [Fact]
    public void Overwrite_OfAChangedSidecar_WithAnUnreadRunwayAirport_KeepsTheFilesRunways()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"OAK": ["28R"], "SFO": ["28 L"]}, "studentLowestPosition": "TWR"}""");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        Assert.Equal(["SFO"], session.SidecarOnly.UnreadRunwayAirports);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        File.WriteAllText(SidecarPath, """{"activeRunways": {"OAK": ["28L"], "SFO": ["28 L"]}, "studentLowestPosition": "GND"}""");

        ScenarioSaveResult refused = session.Save();
        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject sidecar = Parse(File.ReadAllText(SidecarPath));
        JsonObject runways = sidecar["activeRunways"]!.AsObject();
        Assert.Equal(["28L"], runways["OAK"]!.AsArray().Select(token => token!.GetValue<string>()));
        Assert.Equal(["28 L"], runways["SFO"]!.AsArray().Select(token => token!.GetValue<string>()));
        Assert.Equal("TWR", sidecar["studentLowestPosition"]!.GetValue<string>());
    }

    [Fact]
    public void Overwrite_OfAChangedSidecar_RemovesTheLowestPositionTheEditorLacks()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"OAK": ["28R"]}}""");
        var session = ScenarioEditSession.Open(store, Zoa, Id);
        _ = session.Edit("Rename", s => s.Name = "Renamed");
        File.WriteAllText(SidecarPath, """{"activeRunways": {"OAK": ["28R"]}, "studentLowestPosition": "GND"}""");

        ScenarioSaveResult refused = session.Save();
        Assert.Equal(ScenarioSaveOutcome.ChangedOnDisk, refused.Outcome);
        session.AdoptChanges(refused.Changes!);

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Null(Parse(File.ReadAllText(SidecarPath))["studentLowestPosition"]);
    }

    [Fact]
    public void RunwaysEdit_OfAKeyWithTwoSpellings_KeepsTheFirstsList()
    {
        LocalScenarioStore store = NewStore(Plain);
        WriteSidecar("""{"activeRunways": {"PHNL": ["08L"], "HNL": ["04R"]}}""");
        ScenarioEditSession session;
        using (NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting()))
        {
            session = ScenarioEditSession.Open(store, Zoa, Id);
        }

        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        _ = session.EditSidecarOnly("Edit active runways", session.SidecarOnly.WithRunways("OAK", ["28R"]));

        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        JsonObject runways = Parse(File.ReadAllText(SidecarPath))["activeRunways"]!.AsObject();
        Assert.False(runways.ContainsKey("PHNL"));
        Assert.Equal(["08L"], runways[NavigationDatabase.NormalizeAirport("PHNL")]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal(["28R"], runways["OAK"]!.AsArray().Select(token => token!.GetValue<string>()));
    }
}
