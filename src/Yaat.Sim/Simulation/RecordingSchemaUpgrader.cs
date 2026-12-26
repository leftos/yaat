using System.IO.Compression;
using System.Text.Json;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

/// <summary>
/// Outcome of a surgical schema upgrade. <see cref="Changed"/> is true only when snapshots were
/// migrated; <see cref="NeedsResimulation"/> flags a v1 recording (no snapshots) that the caller must
/// bootstrap by re-simulating. When neither is set, the input was already at the current schema.
/// </summary>
public readonly record struct RecordingUpgradeResult(bool Changed, byte[] Output, bool NeedsResimulation)
{
    /// <summary>Nothing to migrate (already current, or an unrecognized container); output == input.</summary>
    public static RecordingUpgradeResult Unchanged(byte[] input) => new(false, input, false);

    /// <summary>A v1 recording with no snapshots; only re-simulation can bootstrap it to v2.</summary>
    public static RecordingUpgradeResult NeedsResim(byte[] input) => new(false, input, true);

    /// <summary>Snapshots were migrated in place; output holds the rewritten container bytes.</summary>
    public static RecordingUpgradeResult Migrated(byte[] output) => new(true, output, false);
}

/// <summary>
/// Surgically upgrades the state snapshots inside a recording to
/// <see cref="SnapshotSchemaMigrator.CurrentSchemaVersion"/> by transforming each snapshot's JSON in
/// place via <see cref="SnapshotSchemaMigrator"/> — never by re-simulating. Re-simulation with current
/// code would rewrite a frozen pre-fix snapshot into the fixed state, silently invalidating the
/// hybrid-replay tests that pin a bug's setup (see docs/e2e-tdd-issue-debugging.md §5b). Handles the
/// recording containers: a non-zip <see cref="SessionRecording"/> blob (inline snapshots), a v4 archive
/// zip (<c>snapshots/NNN.json.br</c> entries), a bug-report bundle wrapping a v4 archive, and a legacy
/// bundle wrapping an inline-snapshot blob. A v1 recording (no snapshots) is reported via
/// <see cref="RecordingUpgradeResult.NeedsResimulation"/> for the caller to bootstrap.
/// </summary>
public static class RecordingSchemaUpgrader
{
    private const string InnerRecordingEntry = "recording.yaat-recording.zip";
    private const string ActionsEntry = "actions.json.br";
    private const string ArtccConfigEntry = "artcc-config.json.br";
    private const string ScenarioEntry = "scenario.json.br";
    private const int NullableEfcSchemaVersion = 30;
    private static readonly string[] LegacyInlineEntries =
    [
        "recording.yaat-recording.br",
        "recording.yaat-recording.json.gz",
        "recording.yaat-recording.json",
    ];

    /// <summary>
    /// Migrate every snapshot in <paramref name="input"/> to the current schema, returning the rewritten
    /// container bytes. See the type summary for the container-detection contract.
    /// </summary>
    public static RecordingUpgradeResult Upgrade(byte[] input) =>
        RecordingCompression.IsZipArchive(input) ? UpgradeZip(input) : UpgradeSessionRecordingBytes(input);

    // --- non-zip SessionRecording blob (.br / .json[.gz]) ---

    private static RecordingUpgradeResult UpgradeSessionRecordingBytes(byte[] input)
    {
        string json = RecordingCompression.Decompress(input);
        SessionRecording recording =
            JsonSerializer.Deserialize<SessionRecording>(json, RecordingJsonOptions.Default)
            ?? throw new InvalidOperationException("Failed to deserialize recording.");

        if (!recording.HasSnapshots)
        {
            return RecordingUpgradeResult.NeedsResim(input);
        }

        var gates = ActionGates.For(recording.Snapshots![0].State.SchemaVersion);
        bool changed = MigrateSnapshots(recording.Snapshots!);
        changed |= RewriteRecordedActions(
            recording.Actions,
            ResolveBays(recording.ArtccConfigJson, recording.StudentPositionState?.Position?.Callsign, recording.ScenarioJson),
            gates
        );
        if (!changed)
        {
            return RecordingUpgradeResult.Unchanged(input);
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(recording, RecordingJsonOptions.Default);
        return RecordingUpgradeResult.Migrated(RecordingCompression.Compress(bytes));
    }

    // --- recorded-canonical rewrites: the retired HSE verb becomes HSA's id form, and
    //     strip canonicals predating the required FACILITY/BAY bay token gain it. Both
    //     are idempotent, so no schema gate is needed and re-running is a no-op. The
    //     pre-runway-grammar CTO/LUAW rewrite and the pre-CONS CON/CON+ rewrite are not safe
    //     on current text, so they are gated on the pre-upgrade schema of the first snapshot. ---

    private static IReadOnlyList<AccessibleBay> ResolveBays(string? artccConfigJson, string? positionCallsign, string? scenarioJson)
    {
        if (string.IsNullOrEmpty(artccConfigJson))
        {
            return [];
        }

        ArtccConfigRoot? config = JsonSerializer.Deserialize<ArtccConfigRoot>(artccConfigJson, RecordingJsonOptions.Default);
        if (config is null)
        {
            return [];
        }

        string? callsign = positionCallsign ?? ResolveStudentCallsignFromScenario(config, scenarioJson);
        if (string.IsNullOrEmpty(callsign))
        {
            return [];
        }

        // The display set (own facility + linked external bays) is exactly what the
        // recorded session could address, so it never invents a facility the
        // original controller had no access to.
        return config.GetAllAccessibleStripBays(callsign);
    }

    /// <summary>
    /// Fallback student-position lookup for recordings whose snapshots carry a null
    /// <c>StudentPosition</c> (the server had not resolved one at capture time). The
    /// scenario JSON always names the position by id, which the ARTCC config resolves
    /// to the callsign the bay lookup needs.
    /// </summary>
    private static string? ResolveStudentCallsignFromScenario(ArtccConfigRoot config, string? scenarioJson)
    {
        if (string.IsNullOrEmpty(scenarioJson))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(scenarioJson);
        if (!doc.RootElement.TryGetProperty("studentPositionId", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? positionId = idElement.GetString();
        if (string.IsNullOrEmpty(positionId))
        {
            return null;
        }

        (string? _, string? _, string? _, PositionConfig? position) = config.FindPosition(positionId);
        return position?.Callsign;
    }

    private static bool RewriteRecordedCanonicals(List<RecordedAction> actions, IReadOnlyList<AccessibleBay> bays, ActionGates gates)
    {
        bool changed = gates.PredateCtoRunwayGrammar && DepartureGrammarCanonicalRewriter.RewriteRecordedCommands(actions);
        changed |= gates.PredateConsVerb && ConsolidationVerbCanonicalRewriter.RewriteRecordedCommands(actions);
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not RecordedCommand command)
            {
                continue;
            }
            string rewritten = HalfStripEditCanonicalRewriter.Rewrite(command.Command);
            if (bays.Count > 0)
            {
                rewritten = StripBayCanonicalQualifier.QualifyCompound(rewritten, bays);
            }
            if (string.Equals(rewritten, command.Command, StringComparison.Ordinal))
            {
                continue;
            }
            actions[i] = command with { Command = rewritten };
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Before snapshot schema <see cref="NullableEfcSchemaVersion"/> a hold's <c>Efc</c> was a plain int
    /// whose 0 meant no EFC; from it on, null means no EFC and 0 is an EFC of 0000. A recording's actions
    /// are written with its snapshots, so they predate that schema exactly when its snapshots do, and
    /// then each recorded hold's Efc 0 becomes null, as <see cref="SnapshotSchemaMigrator"/> does for
    /// the snapshots. Gated on the pre-upgrade schema, so a second upgrade leaves a real 0000 alone.
    /// </summary>
    private static bool RewriteRecordedHoldEfcs(List<RecordedAction> actions, bool actionsPredateNullableEfc)
    {
        if (!actionsPredateNullableEfc)
        {
            return false;
        }

        bool changed = false;
        foreach (RecordedAction action in actions)
        {
            if (action is RecordedHoldAnnotationChange { HoldAnnotation: { Efc: 0 } hold })
            {
                hold.Efc = null;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Every rewrite of the recorded actions, each gated on the schema the recording was written at.</summary>
    private static bool RewriteRecordedActions(List<RecordedAction> actions, IReadOnlyList<AccessibleBay> bays, ActionGates gates)
    {
        bool changed = RewriteRecordedHoldEfcs(actions, gates.PredateNullableEfc);
        changed |= gates.PredateFiledCruiseAltitude && FiledAltitudeSpawnStateRewriter.SeedRecordedSpawnStates(actions);
        changed |= gates.PredateClimbViaCap && FiledAltitudeSpawnStateRewriter.SeedRecordedClimbViaCaps(actions);
        changed |= RewriteRecordedCanonicals(actions, bays, gates);
        return changed;
    }

    /// <summary>Which schema-gated action rewrites apply, from the recording's first snapshot as written (none without one).</summary>
    private readonly record struct ActionGates(
        bool PredateNullableEfc,
        bool PredateCtoRunwayGrammar,
        bool PredateFiledCruiseAltitude,
        bool PredateClimbViaCap,
        bool PredateConsVerb
    )
    {
        public static ActionGates For(int? firstSchemaVersion) =>
            firstSchemaVersion is not { } version
                ? default
                : new ActionGates(
                    version < NullableEfcSchemaVersion,
                    DepartureGrammarCanonicalRewriter.PredatesRunwayGrammar(version),
                    FiledAltitudeSpawnStateRewriter.PredatesFiledCruiseAltitude(version),
                    FiledAltitudeSpawnStateRewriter.PredatesClimbViaCap(version),
                    ConsolidationVerbCanonicalRewriter.PredatesConsVerb(version)
                );
    }

    // --- zip containers ---

    private static RecordingUpgradeResult UpgradeZip(byte[] input)
    {
        using var ms = new MemoryStream(input, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        if (zip.GetEntry("manifest.json") is not null)
        {
            (bool changed, byte[]? output) = RewriteArchiveSnapshots(input);
            return changed ? RecordingUpgradeResult.Migrated(output) : RecordingUpgradeResult.Unchanged(input);
        }

        if (zip.GetEntry(InnerRecordingEntry) is not null)
        {
            return UpgradeNestedArchiveBundle(input);
        }

        foreach (string legacy in LegacyInlineEntries)
        {
            if (zip.GetEntry(legacy) is not null)
            {
                return UpgradeLegacyInlineBundle(input, legacy);
            }
        }

        return RecordingUpgradeResult.Unchanged(input);
    }

    private static RecordingUpgradeResult UpgradeNestedArchiveBundle(byte[] outerBytes)
    {
        byte[] inner = ReadZipEntry(outerBytes, InnerRecordingEntry);
        (bool changed, byte[]? newInner) = RewriteArchiveSnapshots(inner);
        return changed
            ? RecordingUpgradeResult.Migrated(ReplaceZipEntry(outerBytes, InnerRecordingEntry, newInner))
            : RecordingUpgradeResult.Unchanged(outerBytes);
    }

    private static RecordingUpgradeResult UpgradeLegacyInlineBundle(byte[] outerBytes, string innerEntry)
    {
        byte[] inner = ReadZipEntry(outerBytes, innerEntry);
        RecordingUpgradeResult result = UpgradeSessionRecordingBytes(inner);
        if (result.NeedsResimulation)
        {
            return RecordingUpgradeResult.NeedsResim(outerBytes);
        }
        return result.Changed
            ? RecordingUpgradeResult.Migrated(ReplaceZipEntry(outerBytes, innerEntry, result.Output))
            : RecordingUpgradeResult.Unchanged(outerBytes);
    }

    // --- v4 archive snapshot rewrite: entry-by-entry, Store framing + brotli content (matches
    //     RecordingArchiveWriter). Non-snapshot entries are copied verbatim so layouts, geojson,
    //     manifest, and bug-bundle logs survive untouched. ---

    private static (bool Changed, byte[] Output) RewriteArchiveSnapshots(byte[] archiveBytes)
    {
        using var source = new MemoryStream(archiveBytes, writable: false);
        using var sourceZip = new ZipArchive(source, ZipArchiveMode.Read);

        StateSnapshotDto? firstSnapshot = ReadFirstArchiveSnapshot(sourceZip);
        IReadOnlyList<AccessibleBay> bays = ResolveArchiveBays(sourceZip, firstSnapshot);
        var gates = ActionGates.For(firstSnapshot?.SchemaVersion);

        bool changed = false;
        using var output = new MemoryStream();
        using (var destZip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in sourceZip.Entries)
            {
                byte[] content = ReadEntryBytes(entry);
                if (IsSnapshotEntry(entry.FullName))
                {
                    content = MigrateSnapshotEntry(content, out bool entryChanged);
                    changed |= entryChanged;
                }
                else if (entry.FullName == ActionsEntry)
                {
                    content = MigrateActionsEntry(content, bays, gates, out bool entryChanged);
                    changed |= entryChanged;
                }

                ZipArchiveEntry dest = destZip.CreateEntry(entry.FullName, CompressionLevel.NoCompression);
                using Stream ds = dest.Open();
                ds.Write(content);
            }
        }

        return changed ? (true, output.ToArray()) : (false, archiveBytes);
    }

    /// <summary>
    /// The accessible bays of the recorded session's student position, read from the
    /// archive's own <c>artcc-config.json.br</c> plus the student position in the
    /// first snapshot's scenario block (the scenario JSON does not carry it — the
    /// server resolves it at load). Empty when either is absent, which skips bay
    /// qualification (the retired-verb rewrite still runs).
    /// </summary>
    private static IReadOnlyList<AccessibleBay> ResolveArchiveBays(ZipArchive zip, StateSnapshotDto? firstSnapshot)
    {
        ZipArchiveEntry? configEntry = zip.GetEntry(ArtccConfigEntry);
        if ((configEntry is null) || (firstSnapshot is null))
        {
            return [];
        }

        string? positionCallsign = firstSnapshot.Scenario.StudentPosition?.Callsign;
        ZipArchiveEntry? scenarioEntry = zip.GetEntry(ScenarioEntry);
        string? scenarioJson = scenarioEntry is null ? null : DecompressBrotli(ReadEntryBytes(scenarioEntry));

        return ResolveBays(DecompressBrotli(ReadEntryBytes(configEntry)), positionCallsign, scenarioJson);
    }

    /// <summary>The archive's first snapshot as written, before any migration; null when it has none.</summary>
    private static StateSnapshotDto? ReadFirstArchiveSnapshot(ZipArchive zip)
    {
        ZipArchiveEntry? snapshotEntry = zip
            .Entries.Where(e => IsSnapshotEntry(e.FullName))
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .FirstOrDefault();
        if (snapshotEntry is null)
        {
            return null;
        }

        string snapshotJson = DecompressBrotli(ReadEntryBytes(snapshotEntry));
        return JsonSerializer.Deserialize<StateSnapshotDto>(snapshotJson, RecordingJsonOptions.Default);
    }

    private static byte[] MigrateActionsEntry(byte[] brotliContent, IReadOnlyList<AccessibleBay> bays, ActionGates gates, out bool changed)
    {
        string json = DecompressBrotli(brotliContent);
        List<RecordedAction> actions =
            JsonSerializer.Deserialize<List<RecordedAction>>(json, RecordingJsonOptions.Default)
            ?? throw new InvalidOperationException("Failed to deserialize actions entry.");

        changed = RewriteRecordedActions(actions, bays, gates);
        return changed ? RecordingCompression.Compress(JsonSerializer.SerializeToUtf8Bytes(actions, RecordingJsonOptions.Default)) : brotliContent;
    }

    private static byte[] MigrateSnapshotEntry(byte[] brotliContent, out bool changed)
    {
        // Snapshot entries are always Brotli — decompress explicitly (mirroring
        // RecordingArchive.ReadBrotliEntry) rather than via the autodetecting
        // RecordingCompression.Decompress, whose plain-JSON heuristic can misfire on a Brotli stream
        // whose first byte happens to be '{' or '['.
        string json = DecompressBrotli(brotliContent);
        StateSnapshotDto dto =
            JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)
            ?? throw new InvalidOperationException("Failed to deserialize snapshot entry.");

        if (dto.SchemaVersion == SnapshotSchemaMigrator.CurrentSchemaVersion)
        {
            changed = false;
            return brotliContent;
        }

        SnapshotSchemaMigrator.Migrate(dto);
        changed = true;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(dto, RecordingJsonOptions.Default);
        return RecordingCompression.Compress(bytes);
    }

    private static bool MigrateSnapshots(List<TimedSnapshot> snapshots)
    {
        bool changed = false;
        foreach (TimedSnapshot snapshot in snapshots)
        {
            if (snapshot.State.SchemaVersion != SnapshotSchemaMigrator.CurrentSchemaVersion)
            {
                SnapshotSchemaMigrator.Migrate(snapshot.State);
                changed = true;
            }
        }

        return changed;
    }

    private static bool IsSnapshotEntry(string name) =>
        name.StartsWith("snapshots/", StringComparison.Ordinal) && name.EndsWith(".json.br", StringComparison.Ordinal);

    // --- outer-bundle zip helpers: Deflate framing (the bundle wraps already-compressed content). ---

    private static byte[] ReadZipEntry(byte[] zipBytes, string entryName)
    {
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.GetEntry(entryName) ?? throw new InvalidOperationException($"Zip entry not found: {entryName}");
        return ReadEntryBytes(entry);
    }

    private static byte[] ReplaceZipEntry(byte[] zipBytes, string entryName, byte[] newContent)
    {
        using var source = new MemoryStream(zipBytes, writable: false);
        using var sourceZip = new ZipArchive(source, ZipArchiveMode.Read);

        using var output = new MemoryStream();
        using (var destZip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in sourceZip.Entries)
            {
                byte[] content = string.Equals(entry.FullName, entryName, StringComparison.Ordinal) ? newContent : ReadEntryBytes(entry);
                ZipArchiveEntry dest = destZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using Stream ds = dest.Open();
                ds.Write(content);
            }
        }

        return output.ToArray();
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using Stream es = entry.Open();
        using var ms = new MemoryStream();
        es.CopyTo(ms);
        return ms.ToArray();
    }

    private static string DecompressBrotli(byte[] brotliBytes)
    {
        using var input = new MemoryStream(brotliBytes);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(brotli);
        return reader.ReadToEnd();
    }
}
