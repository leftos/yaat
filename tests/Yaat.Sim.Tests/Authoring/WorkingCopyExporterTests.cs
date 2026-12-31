using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="WorkingCopyExporter"/> turns a working copy's text into the vNAS JSON an author uploads: the full export
/// keeps every field and names each YAAT-only part it kept, the clean export drops the fields YAAT does not model and
/// the YAAT-only parts and names each one it dropped, and a copy with validation errors is refused.
/// </summary>
public class WorkingCopyExporterTests
{
    private const string Zoa = TrainingFixtures.Artcc;

    private static readonly string ExamplesDir = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples");

    // A corpus scenario with two aircraft generators and no preset commands.
    private static readonly string GeneratorScenarioPath = Path.Combine(ExamplesDir, "01H08FSWF5NCDXTQMQ3BWB0BND.json");

    private static readonly Func<Scenario, IReadOnlyList<ExportIssue>> NoChecks = _ => [];

    public WorkingCopyExporterTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static JsonObject Source() => JsonNode.Parse(File.ReadAllText(GeneratorScenarioPath))!.AsObject();

    // The corpus scenario with an unmodelled field at the root, in an aircraft and in a generator.
    private static JsonObject WithUnmodelledFields()
    {
        JsonObject source = Source();
        source["unmodelledRootField"] = new JsonObject { ["nested"] = "kept" };
        source["aircraft"]![0]!["unmodelledAircraftField"] = 7;
        source["aircraftGenerators"]![0]!["unmodelledGeneratorField"] = true;
        return source;
    }

    // The corpus scenario with every kind of YAAT-only part: a VFR arrival generator with an id and one without, an
    // overflight generator, liveSession true and the first aircraft generator's enabled flag.
    private static JsonObject WithYaatOnlyParts()
    {
        JsonObject source = Source();
        source["vfrArrivalGenerators"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "VFR-NORTH",
                ["bearingFrom"] = 340,
                ["bearingTo"] = 20,
            },
            new JsonObject
            {
                ["id"] = "",
                ["bearingFrom"] = 90,
                ["bearingTo"] = 180,
            }
        );
        source["overflightGenerators"] = new JsonArray(new JsonObject { ["id"] = "OVER-1", ["fromBearingFrom"] = 0 });
        source["liveSession"] = true;
        source["aircraftGenerators"]![0]!["enabled"] = false;
        return source;
    }

    private static string GeneratorId(JsonObject source, int index) => source["aircraftGenerators"]![index]!["id"]!.GetValue<string>();

    private static ExportResult Written(string text, ExportKind kind)
    {
        ExportResult result = WorkingCopyExporter.Prepare(text, text, kind, NoChecks);
        Assert.Equal(ExportOutcome.Written, result.Outcome);
        Assert.NotNull(result.Json);
        return result;
    }

    // The corpus scenario with no YAAT-only part of its own, merged with a VFR arrival generator and liveSession that
    // live only in the sidecar.
    private static (string CopyText, string MergedText) WithSidecarParts()
    {
        JsonObject copy = Source();
        JsonObject merged = copy.DeepClone().AsObject();
        merged["vfrArrivalGenerators"] = new JsonArray(new JsonObject { ["id"] = "VFR-SIDECAR" });
        merged["liveSession"] = true;
        return (copy.ToJsonString(), merged.ToJsonString());
    }

    private static YaatOnlyPart[] SidecarPartsExpected() => [new("vfrArrivalGenerator", "VFR-SIDECAR"), new("liveSession", "liveSession")];

    [Fact]
    public void Export_Full_IsJsonEqualToTheWorkingCopyRewrite_UnmodelledFieldIncluded()
    {
        string text = WithUnmodelledFields().ToJsonString();

        ExportResult result = Written(text, ExportKind.Full);

        JsonNode exported = JsonNode.Parse(result.Json!)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ScenarioDocument.Read(text).Write()), exported));
        Assert.Equal("kept", exported["unmodelledRootField"]!["nested"]!.GetValue<string>());
        Assert.Equal(7, exported["aircraft"]![0]!["unmodelledAircraftField"]!.GetValue<int>());
        Assert.Empty(result.Parts);
        Assert.Empty(result.Issues);
        Assert.Null(WorkingCopyExporter.DescribeParts(ExportKind.Full, result.Parts, [], []));
    }

    [Fact]
    public void Export_Clean_DropsAnAircraftsTaxiTimeAndRpoNote_AndNamesEach()
    {
        JsonObject source = Source();
        JsonNode first = source["aircraft"]![0]!;
        string callsign = first["aircraftId"]!.GetValue<string>();
        first[WorkingCopyExporter.AircraftTaxiSecondsKey] = 300;
        first[WorkingCopyExporter.AircraftRpoNoteKey] = "Call ground on the hold short";

        ExportResult clean = Written(source.ToJsonString(), ExportKind.Clean);
        ExportResult full = Written(source.ToJsonString(), ExportKind.Full);

        JsonObject exported = JsonNode.Parse(clean.Json!)!["aircraft"]![0]!.AsObject();
        Assert.False(exported.ContainsKey("yaatTaxiSeconds"));
        Assert.False(exported.ContainsKey("yaatRpoNote"));
        Assert.Equal(300, JsonNode.Parse(full.Json!)!["aircraft"]![0]!["yaatTaxiSeconds"]!.GetValue<int>());
        YaatOnlyPart[] expected = [new("aircraftYaatField", $"{callsign} taxi time"), new("aircraftYaatField", $"{callsign} RPO note")];
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), clean.Parts.Select(p => (p.Kind, p.Name)));
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), full.Parts.Select(p => (p.Kind, p.Name)));
        string warning = WorkingCopyExporter.DescribeParts(ExportKind.Clean, clean.Parts, [], [])!;
        Assert.Contains($"{callsign} taxi time", warning, StringComparison.Ordinal);
        Assert.Contains($"{callsign} RPO note", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAircraftWithNoCallsign_IsNamedByItsPosition_InTheYaatOnlyWarning()
    {
        JsonObject source = Source();
        JsonNode first = source["aircraft"]![0]!;
        first["aircraftId"] = "";
        first[WorkingCopyExporter.AircraftTaxiSecondsKey] = 300;
        first[WorkingCopyExporter.AircraftRpoNoteKey] = "Call ground on the hold short";

        ExportResult clean = Written(source.ToJsonString(), ExportKind.Clean);

        YaatOnlyPart[] expected = [new("aircraftYaatField", "#1 taxi time"), new("aircraftYaatField", "#1 RPO note")];
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), clean.Parts.Select(p => (p.Kind, p.Name)));
        string warning = WorkingCopyExporter.DescribeParts(ExportKind.Clean, clean.Parts, [], [])!;
        Assert.Contains("#1 taxi time", warning, StringComparison.Ordinal);
        Assert.Contains("#1 RPO note", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_Full_YaatOnlyParts_KeptAndListedEach()
    {
        JsonObject source = WithYaatOnlyParts();
        string text = source.ToJsonString();

        ExportResult result = Written(text, ExportKind.Full);

        JsonNode exported = JsonNode.Parse(result.Json!)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ScenarioDocument.Read(text).Write()), exported));
        Assert.Equal(2, exported["vfrArrivalGenerators"]!.AsArray().Count);
        Assert.Single(exported["overflightGenerators"]!.AsArray());
        Assert.True(exported["liveSession"]!.GetValue<bool>());
        Assert.False(exported["aircraftGenerators"]![0]!["enabled"]!.GetValue<bool>());
        YaatOnlyPart[] expected =
        [
            new("vfrArrivalGenerator", "VFR-NORTH"),
            new("vfrArrivalGenerator", "#2"),
            new("overflightGenerator", "OVER-1"),
            new("liveSession", "liveSession"),
            new("generatorEnabled", GeneratorId(source, 0)),
        ];
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), result.Parts.Select(p => (p.Kind, p.Name)));
        YaatOnlyFates fates = WorkingCopyExporter.SortParts(ExportKind.Full, result.Parts, []);
        Assert.Equal(result.Parts, fates.Kept);
        Assert.Empty(fates.NotInFile);
        Assert.Empty(fates.Dropped);
    }

    [Fact]
    public void FindYaatOnlyParts_GivesEachPartItsTarget()
    {
        JsonObject source = WithYaatOnlyParts();
        JsonNode first = source["aircraft"]![0]!;
        string aircraftId = first["id"]!.GetValue<string>();
        first[WorkingCopyExporter.AircraftTaxiSecondsKey] = 300;
        first[WorkingCopyExporter.AircraftRpoNoteKey] = "Call ground on the hold short";
        Scenario scenario = ScenarioDocument.Read(source.ToJsonString()).Scenario;

        IReadOnlyList<YaatOnlyPart> parts = WorkingCopyExporter.FindYaatOnlyParts(scenario);

        YaatOnlyTarget?[] expected =
        [
            new(ScenarioEditFields.VfrArrivalGeneratorList, 0, null, null),
            new(ScenarioEditFields.VfrArrivalGeneratorList, 1, null, null),
            new(ScenarioEditFields.OverflightGeneratorList, 0, null, null),
            null,
            new(YaatOnlyTarget.AircraftGeneratorList, 0, null, YaatOnlyTarget.EnabledField),
            new(ScenarioEditFields.Aircraft, 0, aircraftId, WorkingCopyExporter.AircraftTaxiSecondsKey),
            new(ScenarioEditFields.Aircraft, 0, aircraftId, WorkingCopyExporter.AircraftRpoNoteKey),
        ];
        Assert.Equal(expected, parts.Select(p => p.Target));
        Assert.Equal(WorkingCopyExporter.LiveSessionKind, parts[3].Kind);
    }

    [Fact]
    public void Export_Clean_DropsUnmodelledFieldsAndYaatOnlyParts_ListsEach()
    {
        JsonObject source = WithUnmodelledFields();
        source["aircraftGenerators"]![1]!["enabled"] = true;
        source["vfrArrivalGenerators"] = new JsonArray();
        source["overflightGenerators"] = new JsonArray(new JsonObject { ["id"] = "OVER-1" });
        source["liveSession"] = false;

        ExportResult result = Written(source.ToJsonString(), ExportKind.Clean);

        JsonObject exported = JsonNode.Parse(result.Json!)!.AsObject();
        Assert.False(exported.ContainsKey("unmodelledRootField"));
        Assert.False(exported["aircraft"]![0]!.AsObject().ContainsKey("unmodelledAircraftField"));
        Assert.False(exported["aircraftGenerators"]![0]!.AsObject().ContainsKey("unmodelledGeneratorField"));
        Assert.False(exported.ContainsKey("vfrArrivalGenerators"));
        Assert.False(exported.ContainsKey("overflightGenerators"));
        Assert.False(exported.ContainsKey("liveSession"));
        Assert.All(exported["aircraftGenerators"]!.AsArray(), g => Assert.False(g!.AsObject().ContainsKey("enabled")));
        Assert.Equal(source["aircraft"]!.AsArray().Count, exported["aircraft"]!.AsArray().Count);
        Assert.Equal(source["name"]!.GetValue<string>(), exported["name"]!.GetValue<string>());
        YaatOnlyPart[] expected = [new("overflightGenerator", "OVER-1"), new("generatorEnabled", GeneratorId(source, 1))];
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), result.Parts.Select(p => (p.Kind, p.Name)));
        YaatOnlyFates fates = WorkingCopyExporter.SortParts(ExportKind.Clean, result.Parts, []);
        Assert.Equal(result.Parts, fates.Dropped);
        Assert.Empty(fates.Kept);
    }

    [Fact]
    public void Export_ValidationError_Refuses_WritesNothing()
    {
        JsonObject source = Source();
        source["aircraft"]![0]!["presetCommands"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "p1",
                ["command"] = "XYZZY PLUGH",
                ["timeOffset"] = 0,
            }
        );
        string dir = TrainingFixtures.NewRoot();
        string path = Path.Combine(dir, "export.json");
        try
        {
            ExportResult result = WorkingCopyExporter.Prepare(
                source.ToJsonString(),
                source.ToJsonString(),
                ExportKind.Full,
                WorkingCopyExporter.DefaultChecks
            );

            Assert.Equal(ExportOutcome.Refused, result.Outcome);
            Assert.Null(result.Json);
            ExportIssue error = Assert.Single(result.Issues, i => i.Severity == ExportIssueSeverity.Error);
            Assert.Contains("XYZZY PLUGH", error.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => WorkingCopyExporter.WriteTo(result, path));
            Assert.False(Directory.Exists(dir));
        }
        finally
        {
            TrainingFixtures.DeleteDir(dir);
        }
    }

    [Fact]
    public void WriteTo_UnderCache_Throws()
    {
        ExportResult result = Written(Source().ToJsonString(), ExportKind.Full);
        string path = YaatPaths.Combine("cache", "export-" + Guid.NewGuid().ToString("N") + ".json");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => WorkingCopyExporter.WriteTo(result, path));

        Assert.Contains("vNAS cache", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void WriteZipTo_UnderCache_Throws_WritesNothing()
    {
        string path = YaatPaths.Combine("cache", "export-" + Guid.NewGuid().ToString("N") + ".zip");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
            WorkingCopyExporter.WriteZipTo(path, "{}", "{}", TrainingFixtures.IdA)
        );

        Assert.Contains("vNAS cache", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void WriteZipTo_WritesTheScenarioAndTheSidecar_NamedByTheId_AsGiven()
    {
        const string Json = "{\n  \"id\": \"S1\",\n  \"name\": \"Zürich\"\n}";
        const string Sidecar = "{ \"liveSession\": true, \"unknown\": 1 }\n";
        string dir = TrainingFixtures.NewRoot();
        string path = Path.Combine(dir, "nested", "s1.zip");
        try
        {
            WorkingCopyExporter.WriteZipTo(path, Json, Sidecar, "S1");

            using ZipArchive zip = ZipFile.OpenRead(path);
            Assert.Equal(["S1.json", "S1.sidecar.json"], zip.Entries.Select(e => e.FullName));
            Assert.Equal(new UTF8Encoding(false).GetBytes(Json), EntryBytes(zip.Entries[0]));
            Assert.Equal(new UTF8Encoding(false).GetBytes(Sidecar), EntryBytes(zip.Entries[1]));
            Assert.Equal([path], Directory.GetFiles(dir, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TrainingFixtures.DeleteDir(dir);
        }
    }

    private static byte[] EntryBytes(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Fact]
    public void Export_ValidationWarning_WritesWithTheWarning()
    {
        JsonObject source = Source();
        JsonNode aircraft = source["aircraft"]![0]!;
        string filed = aircraft["flightplan"]!["aircraftType"]!.GetValue<string>();
        string other = filed.Contains("B738", StringComparison.Ordinal) ? "A320" : "B738";
        aircraft["aircraftType"] = other;

        ExportResult result = WorkingCopyExporter.Prepare(
            source.ToJsonString(),
            source.ToJsonString(),
            ExportKind.Full,
            WorkingCopyExporter.DefaultChecks
        );

        Assert.Equal(ExportOutcome.Written, result.Outcome);
        Assert.NotNull(result.Json);
        Assert.DoesNotContain(result.Issues, i => i.Severity == ExportIssueSeverity.Error);
        Assert.Contains(result.Issues, i => (i.Severity == ExportIssueSeverity.Warning) && i.Message.Contains(other, StringComparison.Ordinal));
    }

    [Fact]
    public void Export_CorruptText_IsCorrupt()
    {
        string text = File.ReadAllText(GeneratorScenarioPath)[..200];

        ExportResult result = WorkingCopyExporter.Prepare(text, text, ExportKind.Clean, _ => throw new InvalidOperationException("checks ran"));

        Assert.Equal(ExportOutcome.Corrupt, result.Outcome);
        Assert.Null(result.Json);
        Assert.Empty(result.Parts);
        ExportIssue issue = Assert.Single(result.Issues);
        Assert.Equal(ExportIssueSeverity.Error, issue.Severity);
        Assert.False(string.IsNullOrWhiteSpace(issue.Message));
    }

    [Fact]
    public void EveryModelTypeReachableFromScenario_HasExtensionData()
    {
        var reached = new HashSet<Type>();
        var pending = new Queue<Type>([typeof(Scenario)]);
        while (pending.TryDequeue(out Type? type))
        {
            if (!reached.Add(type))
            {
                continue;
            }

            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if ((property.GetGetMethod() is not null) && !property.IsDefined(typeof(JsonExtensionDataAttribute)))
                {
                    EnqueueModelTypes(property.PropertyType, pending);
                }
            }
        }

        Assert.Contains(typeof(OverflightGeneratorConfig), reached);
        Assert.Contains(typeof(AutoTrackConditions), reached);
        Assert.All(
            reached,
            type =>
                Assert.True(
                    type.GetProperties().Any(p => p.IsDefined(typeof(JsonExtensionDataAttribute))),
                    $"{type.Name} has no [JsonExtensionData] property, so the clean export cannot strip its unmodelled fields"
                )
        );
    }

    // Every scenario model class a property type names: itself, an array's element, and each generic argument at any
    // depth (a list's item, a dictionary's key and value, a list of lists).
    private static void EnqueueModelTypes(Type type, Queue<Type> pending)
    {
        if (type.IsArray)
        {
            EnqueueModelTypes(type.GetElementType()!, pending);
            return;
        }

        if (type.IsGenericType)
        {
            foreach (Type argument in type.GetGenericArguments())
            {
                EnqueueModelTypes(argument, pending);
            }
        }

        if (type.IsClass && (type.Namespace == typeof(Scenario).Namespace))
        {
            pending.Enqueue(type);
        }
    }

    [Fact]
    public void Export_UnmodelledFieldsTwoLevelsDown_CleanStripsThem_FullKeepsThem()
    {
        JsonObject source = Source();
        JsonObject aircraft = source["aircraft"]![0]!.AsObject();
        aircraft["startingConditions"]!["unmodelledStartField"] = 1;
        aircraft["flightplan"]!["unmodelledPlanField"] = "two";
        aircraft["autoTrackConditions"] ??= new JsonObject { ["positionId"] = "1F" };
        aircraft["autoTrackConditions"]!["unmodelledTrackField"] = true;
        string text = source.ToJsonString();

        JsonNode full = JsonNode.Parse(Written(text, ExportKind.Full).Json!)!["aircraft"]![0]!;
        JsonNode clean = JsonNode.Parse(Written(text, ExportKind.Clean).Json!)!["aircraft"]![0]!;

        Assert.Equal(1, full["startingConditions"]!["unmodelledStartField"]!.GetValue<int>());
        Assert.Equal("two", full["flightplan"]!["unmodelledPlanField"]!.GetValue<string>());
        Assert.True(full["autoTrackConditions"]!["unmodelledTrackField"]!.GetValue<bool>());
        Assert.False(clean["startingConditions"]!.AsObject().ContainsKey("unmodelledStartField"));
        Assert.False(clean["flightplan"]!.AsObject().ContainsKey("unmodelledPlanField"));
        Assert.False(clean["autoTrackConditions"]!.AsObject().ContainsKey("unmodelledTrackField"));
    }

    [Fact]
    public void Export_Clean_IsTheFullExportWithTheStrippedKeysRemoved()
    {
        JsonObject source = WithYaatOnlyParts();
        source["unmodelledRootField"] = new JsonObject { ["nested"] = "dropped" };
        source["aircraft"]![0]!["unmodelledAircraftField"] = 7;
        source["aircraftGenerators"]![1]!["unmodelledGeneratorField"] = true;
        string text = source.ToJsonString();

        JsonObject full = JsonNode.Parse(Written(text, ExportKind.Full).Json!)!.AsObject();
        JsonNode clean = JsonNode.Parse(Written(text, ExportKind.Clean).Json!)!;

        foreach (string key in (string[])["vfrArrivalGenerators", "overflightGenerators", "liveSession", "unmodelledRootField"])
        {
            Assert.True(full.Remove(key), key);
        }

        Assert.True(full["aircraft"]![0]!.AsObject().Remove("unmodelledAircraftField"));
        Assert.True(full["aircraftGenerators"]![0]!.AsObject().Remove("enabled"));
        Assert.True(full["aircraftGenerators"]![1]!.AsObject().Remove("unmodelledGeneratorField"));
        Assert.True(JsonNode.DeepEquals(full, clean), clean.ToJsonString());
    }

    [Fact]
    public void Export_Full_SidecarOnlyParts_ListedFromTheMergedText_WithTheSidecarSentence()
    {
        (string copyText, string mergedText) = WithSidecarParts();

        ExportResult result = WorkingCopyExporter.Prepare(copyText, mergedText, ExportKind.Full, NoChecks);

        Assert.Equal(ExportOutcome.Written, result.Outcome);
        JsonObject exported = JsonNode.Parse(result.Json!)!.AsObject();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ScenarioDocument.Read(copyText).Write()), exported));
        Assert.False(exported.ContainsKey("vfrArrivalGenerators"));
        Assert.False(exported.ContainsKey("liveSession"));
        YaatOnlyPart[] expected = SidecarPartsExpected();
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), result.Parts.Select(p => (p.Kind, p.Name)));
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), result.SidecarParts.Select(p => (p.Kind, p.Name)));
        YaatOnlyFates fates = WorkingCopyExporter.SortParts(ExportKind.Full, result.Parts, result.SidecarParts);
        Assert.Empty(fates.Kept);
        Assert.Equal(result.SidecarParts, fates.NotInFile);
    }

    [Fact]
    public void Export_Clean_SidecarOnlyParts_DroppedFromTheFile_AndListedWithoutTheSidecarSentence()
    {
        (string copyText, string mergedText) = WithSidecarParts();

        ExportResult result = WorkingCopyExporter.Prepare(copyText, mergedText, ExportKind.Clean, NoChecks);

        JsonObject exported = JsonNode.Parse(result.Json!)!.AsObject();
        Assert.False(exported.ContainsKey("vfrArrivalGenerators"));
        Assert.False(exported.ContainsKey("liveSession"));
        YaatOnlyPart[] expected = SidecarPartsExpected();
        Assert.Equal(expected.Select(p => (p.Kind, p.Name)), result.Parts.Select(p => (p.Kind, p.Name)));
        YaatOnlyFates fates = WorkingCopyExporter.SortParts(ExportKind.Clean, result.Parts, result.SidecarParts);
        Assert.Equal(result.Parts, fates.Dropped);
        Assert.Empty(fates.NotInFile);
    }

    [Fact]
    public void Export_Full_AnAircraftsSidecarRpoNote_IsReportedAsAPart()
    {
        JsonObject copy = Source();
        JsonObject merged = copy.DeepClone().AsObject();
        JsonNode first = merged["aircraft"]![0]!;
        string callsign = first["aircraftId"]!.GetValue<string>();
        first[WorkingCopyExporter.AircraftRpoNoteKey] = "Call ground on the hold short";

        ExportResult result = WorkingCopyExporter.Prepare(copy.ToJsonString(), merged.ToJsonString(), ExportKind.Full, NoChecks);

        Assert.False(JsonNode.Parse(result.Json!)!["aircraft"]![0]!.AsObject().ContainsKey("yaatRpoNote"));
        Assert.Equal([("aircraftYaatField", $"{callsign} RPO note")], result.Parts.Select(p => (p.Kind, p.Name)));
        Assert.Equal(result.Parts.Select(p => (p.Kind, p.Name)), result.SidecarParts.Select(p => (p.Kind, p.Name)));
        Assert.Contains(
            $"{callsign} RPO note",
            WorkingCopyExporter.DescribeParts(ExportKind.Full, result.Parts, result.SidecarParts, [])!,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Export_Full_OnePartInTheCopyAndOneInTheSidecar_EachIsSortedByWhereItIs()
    {
        JsonObject copy = Source();
        copy["overflightGenerators"] = new JsonArray(new JsonObject { ["id"] = "OVER-COPY" });
        JsonObject merged = copy.DeepClone().AsObject();
        merged["vfrArrivalGenerators"] = new JsonArray(new JsonObject { ["id"] = "VFR-SIDECAR" });
        ExportResult result = WorkingCopyExporter.Prepare(copy.ToJsonString(), merged.ToJsonString(), ExportKind.Full, NoChecks);

        YaatOnlyFates fates = WorkingCopyExporter.SortParts(ExportKind.Full, result.Parts, result.SidecarParts);

        Assert.Equal(["OVER-COPY"], fates.Kept.Select(p => p.Name));
        Assert.Equal(["VFR-SIDECAR"], fates.NotInFile.Select(p => p.Name));
        Assert.Empty(fates.Dropped);
    }

    [Fact]
    public void Export_ObjectWithNoIdOrName_IsCorrupt()
    {
        ExportResult result = WorkingCopyExporter.Prepare("{}", "{}", ExportKind.Full, _ => throw new InvalidOperationException("checks ran"));

        Assert.Equal(ExportOutcome.Corrupt, result.Outcome);
        Assert.Null(result.Json);
        Assert.Equal(ExportIssueSeverity.Error, Assert.Single(result.Issues).Severity);
    }

    [Fact]
    public void ToLf_ChangesOnlyTheLineBreaks()
    {
        string crlf = "{\r\n  \"remarks\": \"line one\\r\\nline two\",\r\n  \"name\": \"x\"\r\n}";

        string lf = WorkingCopyExporter.ToLf(crlf);

        Assert.Equal("{\n  \"remarks\": \"line one\\r\\nline two\",\n  \"name\": \"x\"\n}", lf);
        Assert.Equal("line one\r\nline two", JsonNode.Parse(lf)!["remarks"]!.GetValue<string>());
    }

    [Fact]
    public void WriteTo_WritesUtf8NoBomLf()
    {
        JsonObject source = Source();
        source["name"] = "Zürich — export";
        ExportResult result = Written(source.ToJsonString(), ExportKind.Full);
        string dir = TrainingFixtures.NewRoot();
        string path = Path.Combine(dir, "nested", "export.json");
        try
        {
            WorkingCopyExporter.WriteTo(result, path);

            byte[] bytes = File.ReadAllBytes(path);
            Assert.False((bytes.Length >= 3) && (bytes[0] == 0xEF) && (bytes[1] == 0xBB) && (bytes[2] == 0xBF), "the file starts with a BOM");
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.Contains((byte)'\n', bytes);
            string written = new UTF8Encoding(false, true).GetString(bytes);
            Assert.Equal(result.Json, written);
            Assert.Equal("Zürich — export", ScenarioDocument.Read(written).Scenario.Name);
        }
        finally
        {
            TrainingFixtures.DeleteDir(dir);
        }
    }

    [Fact]
    public void Export_WritesOnlyTheGivenPath_NeverUnderTheStoreOrCache()
    {
        string dir = TrainingFixtures.NewRoot();
        string root = Path.Combine(dir, "scenarios");
        string path = Path.Combine(dir, "out", "export.json");
        try
        {
            var store = new LocalScenarioStore(root);
            string id = TrainingFixtures.IdA;
            store.ApplyServerBody(Zoa, id, TrainingFixtures.Read(id));
            store.CreateWorkingCopy(Zoa, id);
            string[] before = [.. Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

            string copyText = store.ReadWorkingCopyText(Zoa, id);
            ExportResult result = WorkingCopyExporter.Prepare(copyText, copyText, ExportKind.Clean, NoChecks);
            WorkingCopyExporter.WriteTo(result, path);

            string[] after = [.. Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
            Assert.Equal([.. before.Append(path).Order(StringComparer.Ordinal)], after);
            Assert.False(Directory.Exists(Path.Combine(root, "cache")));
        }
        finally
        {
            TrainingFixtures.DeleteDir(dir);
        }
    }
}
