using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Turns a working copy's text into the vNAS JSON an author uploads to ATCTrainer. The full export is the copy as the
/// scenario document writes it, every field kept; the clean export drops every field YAAT does not model and the
/// YAAT-only parts (VFR arrival and overflight generators, <c>liveSession</c>, a generator's <c>enabled</c>, an aircraft's
/// <see cref="AircraftTaxiSecondsKey"/> and <see cref="AircraftRpoNoteKey"/>). Both name each YAAT-only part they found, and
/// a copy whose checks report an error is refused. The checks and the parts report read the scenario the Scenario Editor
/// shows (the copy merged with its scenario sidecar); the export itself writes the copy.
/// </summary>
public static class WorkingCopyExporter
{
    /// <summary>
    /// The aircraft extension-data key of the Scenario Editor's taxi time, a whole number of seconds: YAAT-only, so vNAS
    /// ignores it and the clean export drops it.
    /// </summary>
    public const string AircraftTaxiSecondsKey = "yaatTaxiSeconds";

    /// <summary>
    /// The aircraft extension-data key of the Scenario Editor's RPO note, a string: YAAT-only, so vNAS ignores it and the
    /// clean export drops it.
    /// </summary>
    public const string AircraftRpoNoteKey = "yaatRpoNote";

    /// <summary>What leads the list of the parts and settings an export left out.</summary>
    public const string LeftOutLead = "Left out, because only YAAT reads them";

    /// <summary>What leads the list of the YAAT-only parts the exported file holds.</summary>
    public const string KeptLead = "Kept in the file, though only YAAT reads them";

    /// <summary>What leads the list of the parts and settings only the sidecar holds, which the file lacks.</summary>
    public const string NotInFileLead = "Not in the exported file, because only the scenario sidecar holds them";

    /// <summary>The <see cref="YaatOnlyPart.Kind"/> of a VFR arrival generator.</summary>
    public const string VfrArrivalGeneratorKind = "vfrArrivalGenerator";

    /// <summary>The <see cref="YaatOnlyPart.Kind"/> of an overflight generator.</summary>
    public const string OverflightGeneratorKind = "overflightGenerator";

    /// <summary>The <see cref="YaatOnlyPart.Kind"/> of the scenario's <c>liveSession</c> flag.</summary>
    public const string LiveSessionKind = "liveSession";

    /// <summary>The <see cref="YaatOnlyPart.Kind"/> of an aircraft generator's <c>enabled</c> flag.</summary>
    public const string GeneratorEnabledKind = "generatorEnabled";

    /// <summary>The <see cref="YaatOnlyPart.Kind"/> of an aircraft's taxi time or RPO note.</summary>
    public const string AircraftYaatFieldKind = "aircraftYaatField";

    private static readonly ILogger Log = SimLog.CreateLogger("WorkingCopyExporter");

    // The scenario document's own write options: indented, default escaping.
    private static readonly JsonSerializerOptions NodeWriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Prepares an export of a working copy's text without touching any file: reads it, runs
    /// <paramref name="checks"/> on the scenario the editor shows, and writes the copy as the export kind asks.
    /// </summary>
    /// <param name="workingCopyText">The working copy's stored text; the export writes it.</param>
    /// <param name="checkedText">
    /// The text the checks and the parts report read: the copy merged with its scenario sidecar, or the copy's own text
    /// when there is no sidecar.
    /// </param>
    /// <param name="kind">Which export to make.</param>
    /// <param name="checks">The checks run before the export; an error among their issues refuses it.</param>
    /// <returns>
    /// <see cref="ExportOutcome.Written"/> with the JSON to write, <see cref="ExportOutcome.Refused"/> when a check
    /// reported an error, or <see cref="ExportOutcome.Corrupt"/> when the working copy's text is not a readable scenario.
    /// </returns>
    public static ExportResult Prepare(string workingCopyText, string checkedText, ExportKind kind, Func<Scenario, IReadOnlyList<ExportIssue>> checks)
    {
        ArgumentNullException.ThrowIfNull(workingCopyText);
        ArgumentNullException.ThrowIfNull(checkedText);
        ArgumentNullException.ThrowIfNull(checks);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an export kind.");
        }

        if (!TryRead(workingCopyText, out ScenarioDocument? document, out string? reason))
        {
            return new ExportResult(ExportOutcome.Corrupt, null, [], [new ExportIssue(ExportIssueSeverity.Error, reason)], []);
        }

        Scenario checkedScenario = CheckedScenario(workingCopyText, checkedText, document.Scenario.Id) ?? document.Scenario;
        IReadOnlyList<YaatOnlyPart> parts = FindYaatOnlyParts(checkedScenario);
        IReadOnlyList<YaatOnlyPart> sidecarParts = SidecarOnly(parts, document.Scenario);
        IReadOnlyList<ExportIssue> issues = checks(checkedScenario);
        if (issues.Any(i => i.Severity == ExportIssueSeverity.Error))
        {
            LogRefused(checkedScenario, issues);
            return new ExportResult(ExportOutcome.Refused, null, parts, issues, sidecarParts);
        }

        string json = (kind == ExportKind.Clean) ? WriteClean(document) : document.Write();
        return new ExportResult(ExportOutcome.Written, ToLf(json), parts, issues, sidecarParts);
    }

    // The merged text read as a scenario, so the checks and the parts report what the editor shows; null when the texts are
    // the same or the merged one does not read, which leaves the copy's own scenario and adds nothing new.
    private static Scenario? CheckedScenario(string workingCopyText, string checkedText, string scenarioId)
    {
        if (string.Equals(checkedText, workingCopyText, StringComparison.Ordinal))
        {
            return null;
        }

        if (LocalScenarioStore.CheckScenario(checkedText, out _) is { } refusal)
        {
            LogUnreadableMerged(scenarioId, refusal, null);
            return null;
        }

        try
        {
            return ScenarioDocument.Read(checkedText).Scenario;
        }
        catch (JsonException ex)
        {
            LogUnreadableMerged(scenarioId, ex.Message, ex);
            return null;
        }
    }

    // The merged text did not read, so the export checks the copy instead; said at warning level, since the sidecar's part of
    // what the editor shows goes unchecked.
    private static void LogUnreadableMerged(string scenarioId, string reason, Exception? exception) =>
        Log.TheMergedScenarioDoesNotRead(exception, scenarioId, reason);

    // The reported parts the copy's own text does not carry, matched on kind and name: the ones the merge brought in from
    // the sidecar.
    private static IReadOnlyList<YaatOnlyPart> SidecarOnly(IReadOnlyList<YaatOnlyPart> parts, Scenario copy)
    {
        var own = new HashSet<(string Kind, string Name)>(FindYaatOnlyParts(copy).Select(part => (part.Kind, part.Name)));
        return [.. parts.Where(part => !own.Contains((part.Kind, part.Name)))];
    }

    /// <summary>Writes a prepared export to <paramref name="path"/> in one step, UTF-8 without a BOM, LF line ends.</summary>
    /// <param name="result">A <see cref="ExportOutcome.Written"/> result of <see cref="Prepare"/>.</param>
    /// <param name="path">The file to create or replace; its folder is created when it is missing.</param>
    /// <exception cref="InvalidOperationException">
    /// The result was refused or corrupt, or the path lies inside the vNAS cache, which only the downloaders write; nothing
    /// is written.
    /// </exception>
    public static void WriteTo(ExportResult result, string path)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if ((result.Outcome != ExportOutcome.Written) || (result.Json is null))
        {
            throw new InvalidOperationException($"An export that is {result.Outcome} has nothing to write; {path} was not written.");
        }

        RefuseVnasCache(path);
        StoreFiles.WriteAtomically(path, result.Json);
        Log.ExportedAScenarioTo(path);
    }

    /// <summary>
    /// Writes a scenario zip to <paramref name="path"/> in one step: two entries at its root, <c>{scenarioId}.json</c>
    /// holding <paramref name="json"/> and <c>{scenarioId}.sidecar.json</c> holding <paramref name="sidecarText"/>, both
    /// UTF-8 without a BOM and written as given. The archive is built in memory, then written atomically.
    /// </summary>
    /// <param name="path">The file to create or replace; its folder is created when it is missing.</param>
    /// <param name="json">The export's JSON: the <see cref="ExportResult.Json"/> of a written full export.</param>
    /// <param name="sidecarText">The working copy's scenario sidecar text, as its file holds it.</param>
    /// <param name="scenarioId">The working copy's id, which names both entries.</param>
    /// <exception cref="ArgumentException"><paramref name="scenarioId"/> cannot name a file.</exception>
    /// <exception cref="InvalidOperationException">
    /// The path lies inside the vNAS cache, which only the downloaders write; nothing is written.
    /// </exception>
    public static void WriteZipTo(string path, string json, string sidecarText, string scenarioId)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(sidecarText);
        if (!StoreFiles.IsValidId(scenarioId))
        {
            throw new ArgumentException($"The scenario id {scenarioId} cannot name a file.", nameof(scenarioId));
        }

        RefuseVnasCache(path);
        StoreFiles.WriteBytesAtomically(path, ZipBytes(json, sidecarText, scenarioId));
        Log.ExportedScenarioWithItsSidecarAs(scenarioId, path);
    }

    // The vNAS cache is the downloaders' alone: an export into it is refused before any byte is written.
    private static void RefuseVnasCache(string path)
    {
        string cacheDir = VnasCacheFolder.FullPath();
        if (VnasCacheFolder.Contains(cacheDir, path))
        {
            throw new InvalidOperationException(
                $"{path} is inside YAAT's vNAS cache ({cacheDir}), where only downloads are written. Choose another folder."
            );
        }
    }

    // The zip's bytes: the scenario entry, then the sidecar entry, no folder part in either name.
    private static byte[] ZipBytes(string json, string sidecarText, string scenarioId)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddZipEntry(zip, scenarioId + ".json", json);
            AddZipEntry(zip, scenarioId + LocalScenarioStore.ScenarioSidecarSuffix, sidecarText);
        }

        return buffer.ToArray();
    }

    private static void AddZipEntry(ZipArchive zip, string name, string text)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
    }

    /// <summary>
    /// The checks an export runs until the editor's live checks replace them: <see cref="ScenarioValidator"/>'s preset
    /// command parse failures and procedures not found are errors; a changed procedure version, a substituted transition
    /// fix and an aircraft type that differs from the filed one are warnings.
    /// </summary>
    /// <param name="scenario">The scenario to check.</param>
    /// <returns>One issue per finding.</returns>
    public static IReadOnlyList<ExportIssue> DefaultChecks(Scenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ScenarioValidationResult result = ScenarioValidator.Validate(scenario);
        var issues = new List<ExportIssue>();
        issues.AddRange(
            result.Failures.Select(f => Error($"{f.AircraftId}: YAAT can't read the preset command \"{f.Command}\" ({f.Reason ?? "no reason"})"))
        );
        issues.AddRange(result.ProcedureIssues.Select(ProcedureIssueOf));
        issues.AddRange(result.TransitionFixSubstitutions.Select(TransitionIssueOf));
        issues.AddRange(
            result.AircraftTypeMismatches.Select(m =>
                Warning($"{m.AircraftId}: the aircraft type {m.ActualType} differs from the filed type {m.FiledType}")
            )
        );
        return issues;
    }

    /// <summary>Sorts the YAAT-only parts an export found by what became of each.</summary>
    /// <param name="kind">The export kind: a full export writes the copy's own text, a clean one drops every part.</param>
    /// <param name="parts">The parts the export found.</param>
    /// <param name="sidecarParts">The reported parts the copy's own text does not carry.</param>
    /// <returns>The parts in the exported file, those only the sidecar holds, and those the export left out.</returns>
    public static YaatOnlyFates SortParts(ExportKind kind, IReadOnlyList<YaatOnlyPart> parts, IReadOnlyList<YaatOnlyPart> sidecarParts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(sidecarParts);
        if (kind == ExportKind.Clean)
        {
            return new YaatOnlyFates([], [], parts);
        }

        var onlySidecar = new HashSet<(string Kind, string Name)>(sidecarParts.Select(part => (part.Kind, part.Name)));
        return new YaatOnlyFates([.. parts.Where(part => !onlySidecar.Contains((part.Kind, part.Name)))], sidecarParts, []);
    }

    /// <summary>
    /// The warning naming each YAAT-only part an export kept or left out: a full export lists the parts its file holds, then
    /// the parts and settings (active runways, the lowest position worked) only the sidecar holds, which are not in the
    /// file; a clean export lists everything it left out. Null when there is none of either.
    /// </summary>
    /// <param name="kind">The export kind: a full export keeps the parts, a clean one drops them.</param>
    /// <param name="parts">The parts the export found.</param>
    /// <param name="sidecarParts">The reported parts the copy's own text does not carry.</param>
    /// <param name="sidecarSettings">
    /// The settings only the sidecar holds, as <see cref="DescribeSidecarOnly"/> names them; empty when the export carries
    /// the sidecar or it holds none.
    /// </param>
    /// <returns>The warning text, or null.</returns>
    public static string? DescribeParts(
        ExportKind kind,
        IReadOnlyList<YaatOnlyPart> parts,
        IReadOnlyList<YaatOnlyPart> sidecarParts,
        IReadOnlyList<string> sidecarSettings
    )
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(sidecarParts);
        ArgumentNullException.ThrowIfNull(sidecarSettings);
        YaatOnlyFates fates = SortParts(kind, parts, sidecarParts);
        string?[] sentences =
        [
            ListSentence(LeftOutLead, (kind == ExportKind.Clean) ? [.. Named(fates.Dropped), .. sidecarSettings] : []),
            ListSentence(KeptLead, [.. Named(fates.Kept)]),
            ListSentence(NotInFileLead, (kind == ExportKind.Full) ? [.. Named(fates.NotInFile), .. sidecarSettings] : []),
        ];
        string warning = string.Join(' ', sentences.Where(sentence => sentence is not null));
        return (warning.Length == 0) ? null : warning;
    }

    private static IEnumerable<string> Named(IReadOnlyList<YaatOnlyPart> parts) => parts.Select(DescribePart);

    private static string? ListSentence(string lead, IReadOnlyList<string> names) =>
        (names.Count == 0) ? null : $"{lead}: {string.Join(", ", names)}.";

    /// <summary>
    /// Names each setting only the scenario sidecar holds, as an export warning lists it: "active runways for {airport}"
    /// for each airport with active runways (NONE included), then "lowest position worked {code}".
    /// </summary>
    /// <param name="settings">The sidecar's sidecar-only settings.</param>
    /// <returns>The names, in that order; empty when it holds neither.</returns>
    public static IReadOnlyList<string> DescribeSidecarOnly(ScenarioSidecarOnly settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        List<string> names = [.. settings.ActiveRunwayTokens.Keys.Select(airport => $"active runways for {airport}")];
        if (settings.StudentLowestPosition is { } level)
        {
            names.Add($"lowest position worked {AtcPositionLevels.Code(level)}");
        }

        return names;
    }

    private static string DescribePart(YaatOnlyPart part) =>
        part.Kind switch
        {
            VfrArrivalGeneratorKind => $"VFR arrival generator {RowNumber(part)}",
            OverflightGeneratorKind => $"overflight generator {RowNumber(part)}",
            LiveSessionKind => "live session",
            GeneratorEnabledKind => $"arrival generator {RowNumber(part)} on/off",
            AircraftYaatFieldKind => part.Name,
            _ => $"{part.Kind} {part.Name}",
        };

    // The generator's row as the Checks list counts it, from 1; every generator part carries its target.
    private static int RowNumber(YaatOnlyPart part) => part.Target!.Index + 1;

    // A copy the store lists corrupt (not an object with a text id and name) is corrupt here too, with the store's reason.
    private static bool TryRead(string text, [NotNullWhen(true)] out ScenarioDocument? document, [NotNullWhen(false)] out string? reason)
    {
        document = null;
        reason = LocalScenarioStore.CheckScenario(text, out _);
        if (reason is not null)
        {
            LogUnreadable(reason);
            return false;
        }

        try
        {
            document = ScenarioDocument.Read(text);
            reason = null;
            return true;
        }
        catch (JsonException ex)
        {
            reason = "the working copy can't be read as a scenario: " + ex.Message;
            LogUnreadable(reason);
            return false;
        }
    }

    private static void LogUnreadable(string reason) => Log.AWorkingCopyCouldNotBe(reason);

    /// <summary>
    /// The name an aircraft goes by in a YAAT-only part: its callsign or, when the callsign is empty, "#" and its 1-based
    /// position in the scenario's aircraft list.
    /// </summary>
    /// <param name="aircraft">The aircraft; null names it by its position.</param>
    /// <param name="index">Its 0-based index into the scenario's aircraft list.</param>
    /// <returns>The callsign, or "#" and the position ("#2").</returns>
    public static string AircraftLabel(ScenarioAircraft? aircraft, int index) =>
        string.IsNullOrEmpty(aircraft?.AircraftId) ? $"#{index + 1}" : aircraft.AircraftId;

    /// <summary>
    /// Finds every YAAT-only part of a scenario, in this order: each VFR arrival generator, each overflight generator,
    /// <c>liveSession</c> when it is true, each aircraft generator whose <c>enabled</c> is set, then each aircraft's taxi time
    /// and RPO note. Each part but <c>liveSession</c> carries the <see cref="YaatOnlyPart.Target"/> an editor goes to.
    /// </summary>
    /// <param name="scenario">The scenario to scan; it is only read.</param>
    /// <returns>The parts; empty for a scenario ATCTrainer can run as it is.</returns>
    public static IReadOnlyList<YaatOnlyPart> FindYaatOnlyParts(Scenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var parts = new List<YaatOnlyPart>();
        AddParts(parts, VfrArrivalGeneratorKind, scenario.VfrArrivalGenerators ?? [], _ => true);
        AddParts(parts, OverflightGeneratorKind, scenario.OverflightGenerators ?? [], _ => true);
        if (scenario.LiveSession)
        {
            parts.Add(new YaatOnlyPart(LiveSessionKind, "liveSession"));
        }

        AddParts(parts, GeneratorEnabledKind, scenario.AircraftGenerators ?? [], g => g.Enabled is not null);
        AddAircraftParts(parts, scenario.Aircraft ?? []);
        return parts;
    }

    // One part per YAAT-only key an aircraft's extension data holds, named by the aircraft's callsign or, when the callsign
    // is empty, by "#" and its 1-based position, then the field.
    private static void AddAircraftParts(List<YaatOnlyPart> parts, List<ScenarioAircraft> aircraft)
    {
        for (int i = 0; i < aircraft.Count; i++)
        {
            ScenarioAircraft? one = aircraft[i];
            if (one?.ExtensionData is not { } extension)
            {
                continue;
            }

            string name = AircraftLabel(one, i);
            if (extension.ContainsKey(AircraftTaxiSecondsKey))
            {
                parts.Add(AircraftPart($"{name} taxi time", i, one.Id, AircraftTaxiSecondsKey));
            }

            if (extension.ContainsKey(AircraftRpoNoteKey))
            {
                parts.Add(AircraftPart($"{name} RPO note", i, one.Id, AircraftRpoNoteKey));
            }
        }
    }

    private static YaatOnlyPart AircraftPart(string name, int index, string aircraftId, string field) =>
        new(AircraftYaatFieldKind, name) { Target = new YaatOnlyTarget(ScenarioEditFields.Aircraft, index, aircraftId, field) };

    // One part per generator the filter takes, named by its id or, when the id is empty, by "#" and its 1-based position;
    // its target is the generator's row, or that row's enabled flag.
    private static void AddParts<T>(List<YaatOnlyPart> parts, string kind, List<T> generators, Func<T, bool> include)
        where T : IGeneratorConfig
    {
        for (int i = 0; i < generators.Count; i++)
        {
            T generator = generators[i];
            if ((generator is not null) && include(generator))
            {
                parts.Add(
                    new YaatOnlyPart(kind, string.IsNullOrEmpty(generator.Id) ? $"#{i + 1}" : generator.Id) { Target = GeneratorTarget(kind, i) }
                );
            }
        }
    }

    private static YaatOnlyTarget GeneratorTarget(string kind, int index) =>
        kind switch
        {
            VfrArrivalGeneratorKind => new YaatOnlyTarget(ScenarioEditFields.VfrArrivalGeneratorList, index, null, null),
            OverflightGeneratorKind => new YaatOnlyTarget(ScenarioEditFields.OverflightGeneratorList, index, null, null),
            GeneratorEnabledKind => new YaatOnlyTarget(YaatOnlyTarget.AircraftGeneratorList, index, null, YaatOnlyTarget.EnabledField),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a generator part kind."),
        };

    // Clears every model object's extension data, writes the document, then removes the YAAT-only keys from the JSON:
    // the presence rule still writes a key the source held, an empty array included.
    private static string WriteClean(ScenarioDocument document)
    {
        ClearExtensionData(document.Scenario, new HashSet<object>(ReferenceEqualityComparer.Instance));
        JsonObject root = JsonNode.Parse(document.Write())!.AsObject();
        root.Remove("vfrArrivalGenerators");
        root.Remove("overflightGenerators");
        root.Remove("liveSession");
        if (root["aircraftGenerators"] is JsonArray generators)
        {
            foreach (JsonObject generator in generators.OfType<JsonObject>())
            {
                generator.Remove("enabled");
            }
        }

        return root.ToJsonString(NodeWriteOptions);
    }

    private static void ClearExtensionData(object model, HashSet<object> visited)
    {
        if (!visited.Add(model))
        {
            return;
        }

        foreach (PropertyInfo property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if ((property.GetIndexParameters().Length > 0) || (property.GetGetMethod() is null))
            {
                continue;
            }

            if (property.IsDefined(typeof(JsonExtensionDataAttribute)))
            {
                property.SetValue(model, null);
                continue;
            }

            ClearValue(property.GetValue(model), visited);
        }
    }

    // A model object is cleared; every item of a collection is walked in turn, a dictionary entry by its value, so a
    // model object nested in lists or dictionaries is reached.
    private static void ClearValue(object? value, HashSet<object> visited)
    {
        if (IsModel(value))
        {
            ClearExtensionData(value, visited);
            return;
        }

        if (EntryValue(value) is { } entryValue)
        {
            ClearValue(entryValue, visited);
            return;
        }

        if ((value is IEnumerable items) && (value is not string))
        {
            foreach (object? item in items)
            {
                ClearValue(item, visited);
            }
        }
    }

    // The value of a boxed KeyValuePair (a dictionary's item); null for anything else.
    private static object? EntryValue(object? value)
    {
        Type? type = value?.GetType();
        bool isEntry = (type is not null) && type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>));
        return isEntry ? type!.GetProperty(nameof(KeyValuePair<,>.Value))!.GetValue(value) : null;
    }

    // A scenario model object: a class of the scenario model's namespace.
    private static bool IsModel([NotNullWhen(true)] object? value) =>
        (value is not null) && value.GetType().IsClass && (value.GetType().Namespace == typeof(Scenario).Namespace);

    /// <summary>
    /// The text with every CRLF line end made LF. The writer ends lines with the platform's newline; an exported file
    /// always uses LF. A line end inside a string value is escaped, so only the layout's line ends change.
    /// </summary>
    /// <param name="json">Written JSON.</param>
    /// <returns>The JSON with LF line ends.</returns>
    internal static string ToLf(string json) => json.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static ExportIssue ProcedureIssueOf(ProcedureIssue issue) =>
        (issue.Kind == ProcedureIssueKind.NotFound)
            ? Error($"{issue.AircraftId}: the procedure {issue.ProcedureId} is not in the navdata")
            : Warning($"{issue.AircraftId}: the procedure {issue.ProcedureId} is now {issue.ResolvedId}");

    private static ExportIssue TransitionIssueOf(TransitionFixSubstitution sub) =>
        Warning(
            (sub.NewFix is null)
                ? $"{sub.AircraftId}: {sub.OldFix} is not on {sub.ProcedureId} and no transition fix replaces it"
                : $"{sub.AircraftId}: {sub.OldFix} is not on {sub.ProcedureId}; the nearest transition fix, {sub.NewFix}, replaces it"
        );

    private static ExportIssue Error(string message) => new(ExportIssueSeverity.Error, message);

    private static ExportIssue Warning(string message) => new(ExportIssueSeverity.Warning, message);

    private static void LogRefused(Scenario scenario, IReadOnlyList<ExportIssue> issues)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.ExportOfScenarioRefusedErrorS(scenario.Id, issues.Count(i => i.Severity == ExportIssueSeverity.Error));
        }
    }
}

/// <summary>Which export of a working copy to make.</summary>
public enum ExportKind
{
    /// <summary>The vNAS JSON with every field kept, YAAT-only parts included.</summary>
    Full,

    /// <summary>The vNAS JSON without the fields YAAT does not model and without the YAAT-only parts.</summary>
    Clean,
}

/// <summary>What preparing an export found.</summary>
public enum ExportOutcome
{
    /// <summary>The export is ready to write; any issues are warnings.</summary>
    Written,

    /// <summary>A check reported an error; there is nothing to write.</summary>
    Refused,

    /// <summary>The working copy's text is not a readable scenario; there is nothing to write.</summary>
    Corrupt,
}

/// <summary>How serious an export issue is.</summary>
public enum ExportIssueSeverity
{
    /// <summary>Refuses the export.</summary>
    Error,

    /// <summary>Shown with the export, which is still written.</summary>
    Warning,
}

/// <summary>One finding of an export's checks.</summary>
/// <param name="Severity">Whether it refuses the export.</param>
/// <param name="Message">What is wrong, naming the aircraft where there is one.</param>
public sealed record ExportIssue(ExportIssueSeverity Severity, string Message);

/// <summary>One part of a scenario only YAAT reads, found by an export.</summary>
/// <param name="Kind">
/// <c>vfrArrivalGenerator</c>, <c>overflightGenerator</c>, <c>liveSession</c>, <c>generatorEnabled</c> (an aircraft
/// generator's <c>enabled</c> flag) or <c>aircraftYaatField</c> (an aircraft's taxi time or RPO note).
/// </param>
/// <param name="Name">
/// The generator's id, or <c>#</c> and its 1-based position in its list when the id is empty (<c>#1</c>);
/// <c>liveSession</c>; or the aircraft's callsign, or <c>#</c> and its 1-based position when the callsign is empty, then
/// its field (<c>AAL1 taxi time</c>, <c>#2 RPO note</c>).
/// </param>
public sealed record YaatOnlyPart(string Kind, string Name)
{
    /// <summary>Gets where the part is edited: its list and index, or its aircraft and field; null for <c>liveSession</c>.</summary>
    public YaatOnlyTarget? Target { get; init; }
}

/// <summary>What became of each YAAT-only part in an export.</summary>
/// <param name="Kept">The parts the exported file holds.</param>
/// <param name="NotInFile">The parts a full export does not hold, because only the scenario sidecar has them.</param>
/// <param name="Dropped">The parts a clean export left out.</param>
public sealed record YaatOnlyFates(IReadOnlyList<YaatOnlyPart> Kept, IReadOnlyList<YaatOnlyPart> NotInFile, IReadOnlyList<YaatOnlyPart> Dropped);

/// <summary>Where a <see cref="YaatOnlyPart"/> is edited in the Scenario Editor.</summary>
/// <param name="List">
/// The scenario list that holds it: <see cref="ScenarioEditFields.VfrArrivalGeneratorList"/>,
/// <see cref="ScenarioEditFields.OverflightGeneratorList"/>, <see cref="AircraftGeneratorList"/> or
/// <see cref="ScenarioEditFields.Aircraft"/>.
/// </param>
/// <param name="Index">Its 0-based index into that list.</param>
/// <param name="AircraftId">The aircraft's document id for an aircraft field; null otherwise.</param>
/// <param name="Field">
/// The field within the item: <see cref="EnabledField"/>, <see cref="WorkingCopyExporter.AircraftTaxiSecondsKey"/> or
/// <see cref="WorkingCopyExporter.AircraftRpoNoteKey"/>; null when the part is the whole item.
/// </param>
public sealed record YaatOnlyTarget(string List, int Index, string? AircraftId, string? Field)
{
    /// <summary>The list an aircraft generator's <see cref="EnabledField"/> target names: the scenario's aircraft generators.</summary>
    public const string AircraftGeneratorList = "aircraftGenerators";

    /// <summary>The field of an aircraft generator's <c>enabled</c> flag.</summary>
    public const string EnabledField = "enabled";
}

/// <summary>The outcome of <see cref="WorkingCopyExporter.Prepare"/>.</summary>
/// <param name="Outcome">Whether the export can be written.</param>
/// <param name="Json">The JSON to write when <see cref="ExportOutcome.Written"/>; null otherwise.</param>
/// <param name="Parts">Each YAAT-only part found: kept by a full export, dropped by a clean one.</param>
/// <param name="Issues">The checks' findings, or the one reason a corrupt copy could not be read.</param>
/// <param name="SidecarParts">The reported parts the copy's own text does not carry, so the merge brought them in from the sidecar.</param>
public sealed record ExportResult(
    ExportOutcome Outcome,
    string? Json,
    IReadOnlyList<YaatOnlyPart> Parts,
    IReadOnlyList<ExportIssue> Issues,
    IReadOnlyList<YaatOnlyPart> SidecarParts
)
{
    /// <summary>
    /// Gets the settings only the copy's scenario sidecar holds (active runways, the student's lowest position), named by
    /// <see cref="WorkingCopyExporter.DescribeSidecarOnly"/>: an export without the sidecar drops them. Empty when none.
    /// </summary>
    public IReadOnlyList<string> SidecarSettings { get; init; } = [];
}

internal static partial class WorkingCopyExporterLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The merged scenario {ScenarioId} does not read ({Reason}); the export checks the copy instead"
    )]
    internal static partial void TheMergedScenarioDoesNotRead(this ILogger logger, Exception? ex, string scenarioId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported a scenario to {Path}")]
    internal static partial void ExportedAScenarioTo(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported scenario {ScenarioId} with its sidecar as a zip to {Path}")]
    internal static partial void ExportedScenarioWithItsSidecarAs(this ILogger logger, string scenarioId, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A working copy could not be exported: {Reason}")]
    internal static partial void AWorkingCopyCouldNotBe(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Export of scenario {Id} refused: {Count} error(s)")]
    internal static partial void ExportOfScenarioRefusedErrorS(this ILogger logger, string id, int count);
}
