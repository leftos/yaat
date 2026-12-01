using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <see cref="ScenarioSidecarSplit"/> is the exact reverse of <see cref="ScenarioSidecarMerge"/> (the generator lists in the
/// typed view the loader reads): over every committed scenario,
/// with sidecar parts injected by a seeded generator, the split never changes the merged view, gives back what the merge put in,
/// and leaves every part it cannot address in the working copy.
/// </summary>
public sealed class ScenarioSidecarSplitTests
{
    private const int SeedsPerScenario = 3;
    private const string GeneratorsKey = "aircraftGenerators";
    private const string AircraftKey = "aircraft";

    private static readonly string TestDataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    private static readonly string ExamplesDir = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples");

    private static readonly ScenarioSidecarKinds[] SingleKinds =
    [
        ScenarioSidecarKinds.VfrArrivalGenerators,
        ScenarioSidecarKinds.OverflightGenerators,
        ScenarioSidecarKinds.LiveSession,
        ScenarioSidecarKinds.AircraftGeneratorsEnabled,
        ScenarioSidecarKinds.Aircraft,
    ];

    private static readonly string[] YaatKeys = ["vfrArrivalGenerators", "overflightGenerators", "liveSession", "enabled"];

    private static readonly string[] ListKeys = ["vfrArrivalGenerators", "overflightGenerators"];

    private static readonly JsonSerializerOptions TypedOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Every committed scenario, each with a few generator seeds.</summary>
    public static TheoryData<string, int> CorpusCases()
    {
        var data = new TheoryData<string, int>();
        int index = 0;
        foreach (string path in CorpusPaths())
        {
            index++;
            for (int i = 0; i < SeedsPerScenario; i++)
            {
                data.Add(path, (index * 100) + i);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void MergedViewUnchanged(string scenarioPath, int seed)
    {
        string source = File.ReadAllText(scenarioPath);
        string merged = InjectParts(source, seed, out ScenarioSidecar injected);
        var warnings = new List<string>();
        ScenarioSidecar authored = ScenarioSidecarSplit.Split(source, ScenarioSidecarKinds.All, warnings).Parts;

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(merged, ScenarioSidecarKinds.All, warnings);

        string remerged = ScenarioSidecarMerge.Merge(split.CopyJson, split.Parts, warnings);
        AssertJsonEqual(TypedView(merged), TypedView(remerged));
        AssertJsonEqual(WithoutKeys(merged, ListKeys), WithoutKeys(remerged, ListKeys));
        AssertJsonEqual(JsonSerializer.SerializeToNode(Overlay(authored, injected)), JsonSerializer.SerializeToNode(split.Parts));
        Assert.Empty(warnings);
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void MinimalListObjects_RoundTripInTheTypedView(string scenarioPath, int seed)
    {
        var rng = new Random(seed);
        JsonObject root = Parse(File.ReadAllText(scenarioPath)).AsObject();
        root["vfrArrivalGenerators"] = Parse($$"""[{ "id": "vfr-min" }, { "id": "vfr-some", "intervalTime": {{rng.Next(60, 900)}}, "custom": 1 }]""");
        root["overflightGenerators"] = Parse($$"""[{ "id": "ovf-min", "maxDistance": {{rng.Next(20, 40)}} }]""");
        string merged = root.ToJsonString();
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(merged, ScenarioSidecarKinds.All, warnings);
        string remerged = ScenarioSidecarMerge.Merge(split.CopyJson, split.Parts, warnings);

        Assert.Empty(warnings);
        AssertJsonEqual(TypedView(merged), TypedView(remerged));
        AssertJsonEqual(WithoutKeys(merged, ListKeys), WithoutKeys(remerged, ListKeys));
        Assert.Equal(["vfr-min", "vfr-some"], split.Parts.VfrArrivalGenerators!.Select(generator => generator.Id));
        Assert.Equal("ovf-min", Assert.Single(split.Parts.OverflightGenerators!).Id);
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void ExactReverse(string scenarioPath, int seed)
    {
        var warnings = new List<string>();
        string plain = ScenarioSidecarSplit.Split(File.ReadAllText(scenarioPath), ScenarioSidecarKinds.All, warnings).CopyJson;
        ScenarioSidecar sidecar = RandomSidecar(new Random(seed), Parse(plain).AsObject());
        string merged = ScenarioSidecarMerge.Merge(plain, sidecar, warnings);

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(merged, KindsOf(sidecar), warnings);

        AssertJsonEqual(Parse(plain), Parse(split.CopyJson));
        AssertJsonEqual(JsonSerializer.SerializeToNode(sidecar), JsonSerializer.SerializeToNode(split.Parts));
        Assert.Empty(warnings);
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void NothingDropped(string scenarioPath, int seed)
    {
        var rng = new Random(seed);
        string source = WithUnaddressableParts(File.ReadAllText(scenarioPath), rng);
        ScenarioSidecar sidecar = RandomSidecar(rng, Parse(source).AsObject());
        string merged = ScenarioSidecarMerge.Merge(source, sidecar, []);

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(merged, ScenarioSidecarKinds.All, []);

        string remerged = ScenarioSidecarMerge.Merge(split.CopyJson, split.Parts, []);
        AssertJsonEqual(TypedLists(merged), TypedLists(remerged));
        AssertJsonEqual(NormalizeYaatKeys(WithoutKeys(merged, ListKeys)), NormalizeYaatKeys(WithoutKeys(remerged, ListKeys)));
        JsonObject mergedRoot = Parse(merged).AsObject();
        JsonObject copyRoot = Parse(split.CopyJson).AsObject();
        foreach (ScenarioSidecarKinds kind in SingleKinds)
        {
            Assert.Empty(MovableKeysLeft(copyRoot, kind));
        }

        foreach (string key in new[] { GeneratorsKey, AircraftKey })
        {
            JsonArray mergedItems = mergedRoot[key]!.AsArray();
            JsonArray copyItems = copyRoot[key]!.AsArray();
            Assert.Equal(mergedItems.Count, copyItems.Count);
            HashSet<string> addressable = [.. AddressableIds(mergedItems)];
            for (int i = 0; i < mergedItems.Count; i++)
            {
                if (!IsAddressable(mergedItems[i], addressable))
                {
                    AssertJsonEqual(mergedItems[i], copyItems[i], $"{key}[{i}] is unaddressable and must stay in the copy");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void Idempotent(string scenarioPath, int seed)
    {
        string merged = InjectParts(File.ReadAllText(scenarioPath), seed, out _);
        var warnings = new List<string>();
        ScenarioSidecarSplitResult first = ScenarioSidecarSplit.Split(merged, ScenarioSidecarKinds.All, warnings);

        ScenarioSidecarSplitResult second = ScenarioSidecarSplit.Split(first.CopyJson, ScenarioSidecarKinds.All, warnings);

        Assert.Equal(first.CopyJson, second.CopyJson);
        Assert.Null(second.Parts.VfrArrivalGenerators);
        Assert.Null(second.Parts.OverflightGenerators);
        Assert.Null(second.Parts.LiveSession);
        Assert.True(second.Parts.AircraftGeneratorsEnabled is null or { Count: 0 });
        Assert.True(second.Parts.Aircraft is null or { Count: 0 });
        Assert.Empty(warnings);
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void UnrequestedKindsUntouched(string scenarioPath, int seed)
    {
        string merged = InjectParts(File.ReadAllText(scenarioPath), seed, out _);

        foreach (ScenarioSidecarKinds kind in SingleKinds)
        {
            ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(merged, kind, []);
            Assert.Empty(MovableKeysLeft(Parse(split.CopyJson).AsObject(), kind));

            foreach (ScenarioSidecarKinds other in SingleKinds.Where(other => other != kind))
            {
                AssertJsonEqual(Projection(merged, other), Projection(split.CopyJson, other), $"splitting {kind} changed {other}");
            }
        }
    }

    [Fact]
    public void AbsentKey_MovesNothing()
    {
        const string json = """{ "id": "absent", "name": "No YAAT parts" }""";
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        Assert.Same(json, split.CopyJson);
        Assert.Null(split.Parts.VfrArrivalGenerators);
        Assert.Null(split.Parts.OverflightGenerators);
        Assert.Null(split.Parts.LiveSession);
        Assert.Null(split.Parts.AircraftGeneratorsEnabled);
        Assert.Null(split.Parts.Aircraft);
        Assert.Null(split.Parts.ActiveRunways);
        Assert.Null(split.Parts.StudentLowestPosition);
        Assert.Empty(warnings);
    }

    [Fact]
    public void RepeatedGeneratorId_StaysInCopy()
    {
        const string json = """
            { "aircraftGenerators": [
                { "id": "g1", "enabled": true }, { "id": "g1", "enabled": false }, { "id": "g2", "enabled": false } ] }
            """;

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, []);

        Assert.Equal(new Dictionary<string, bool> { ["g2"] = false }, split.Parts.AircraftGeneratorsEnabled);
        JsonArray generators = Parse(split.CopyJson)[GeneratorsKey]!.AsArray();
        Assert.True(generators[0]!["enabled"]!.GetValue<bool>());
        Assert.False(generators[1]!["enabled"]!.GetValue<bool>());
        Assert.False(generators[2]!.AsObject().ContainsKey("enabled"));
    }

    [Fact]
    public void WrongType_StaysInCopyWithWarning()
    {
        const string json = """
            { "liveSession": "yes",
              "aircraftGenerators": [{ "id": "g1", "enabled": "yes" }],
              "aircraft": [{ "id": "a1", "yaatTaxiSeconds": "soon", "yaatRpoNote": "kept" }] }
            """;
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        JsonObject copy = Parse(split.CopyJson).AsObject();
        Assert.Equal("yes", copy["liveSession"]!.GetValue<string>());
        Assert.Equal("yes", copy[GeneratorsKey]![0]!["enabled"]!.GetValue<string>());
        Assert.Equal("soon", copy[AircraftKey]![0]!["yaatTaxiSeconds"]!.GetValue<string>());
        Assert.Null(split.Parts.LiveSession);
        Assert.Empty(split.Parts.AircraftGeneratorsEnabled!);
        Assert.Equal("kept", split.Parts.Aircraft!["a1"].YaatRpoNote);
        Assert.Null(split.Parts.Aircraft["a1"].YaatTaxiSeconds);
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("enabled", StringComparison.Ordinal) && w.Contains("'g1'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("yaatTaxiSeconds", StringComparison.Ordinal) && w.Contains("'a1'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("liveSession", StringComparison.Ordinal));
    }

    [Fact]
    public void CaseVariantKey_IsMoved()
    {
        const string json = """
            { "LiveSession": true, "VfrArrivalGenerators": [],
              "aircraftGenerators": [{ "id": "g1", "Enabled": false }] }
            """;
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        Assert.Empty(warnings);
        Assert.True(split.Parts.LiveSession);
        Assert.Empty(split.Parts.VfrArrivalGenerators!);
        Assert.False(split.Parts.AircraftGeneratorsEnabled!["g1"]);
        AssertJsonEqual(Parse("""{ "aircraftGenerators": [{ "id": "g1" }] }"""), Parse(split.CopyJson));
    }

    [Fact]
    public void CaseVariantAircraftField_StaysInCopyWithWarning()
    {
        const string json = """{ "aircraft": [{ "id": "a1", "YaatTaxiSeconds": 45, "yaatRpoNote": "note" }] }""";
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        ScenarioSidecarAircraft moved = split.Parts.Aircraft!["a1"];
        Assert.Null(moved.YaatTaxiSeconds);
        Assert.Equal("note", moved.YaatRpoNote);
        AssertJsonEqual(Parse("""{ "aircraft": [{ "id": "a1", "YaatTaxiSeconds": 45 }] }"""), Parse(split.CopyJson));
        string warning = Assert.Single(warnings);
        Assert.Contains("'a1'", warning, StringComparison.Ordinal);
        Assert.Contains("YaatTaxiSeconds", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateCaseKey_StaysInCopyWithWarning()
    {
        const string json = """
            { "liveSession": true, "LiveSession": false,
              "aircraftGenerators": [{ "id": "g1", "enabled": true, "Enabled": false }],
              "aircraft": [{ "id": "a1", "yaatRpoNote": "one", "YaatRpoNote": "two" }] }
            """;
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        AssertJsonEqual(Parse(json), Parse(split.CopyJson));
        Assert.Null(split.Parts.LiveSession);
        Assert.Empty(split.Parts.AircraftGeneratorsEnabled!);
        Assert.Empty(split.Parts.Aircraft!);
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("liveSession ", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("'g1' enabled", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("'a1' yaatRpoNote", StringComparison.Ordinal));
    }

    [Fact]
    public void UnreadableListEntry_LeavesWholeList()
    {
        const string json = """
            { "vfrArrivalGenerators": [{ "id": "v1" }, { "id": "v2", "intervalTime": "soon" }],
              "overflightGenerators": [{ "id": "o1" }, 5] }
            """;
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        Assert.Same(json, split.CopyJson);
        Assert.Null(split.Parts.VfrArrivalGenerators);
        Assert.Null(split.Parts.OverflightGenerators);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(
            warnings,
            w => w.StartsWith("vfrArrivalGenerators entry #2", StringComparison.Ordinal) && w.Contains("intervalTime", StringComparison.Ordinal)
        );
        Assert.Contains(
            warnings,
            w => w.StartsWith("overflightGenerators entry #2", StringComparison.Ordinal) && w.Contains("not an object", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    public void NonArrayList_StaysWithWarning(string value)
    {
        string json = $$"""{ "vfrArrivalGenerators": {{value}}, "overflightGenerators": {{value}} }""";
        var warnings = new List<string>();

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, warnings);

        Assert.Same(json, split.CopyJson);
        Assert.Null(split.Parts.VfrArrivalGenerators);
        Assert.Null(split.Parts.OverflightGenerators);
        Assert.Equal(
            ["vfrArrivalGenerators is not a list; left in the scenario", "overflightGenerators is not a list; left in the scenario"],
            warnings
        );
    }

    [Fact]
    public void UnknownPropertyOnMovedVfrGenerator_IsKept()
    {
        const string json = """{ "vfrArrivalGenerators": [{ "id": "v1", "intervalTime": 600, "customThing": 7 }] }""";

        ScenarioSidecarSplitResult split = ScenarioSidecarSplit.Split(json, ScenarioSidecarKinds.All, []);

        VfrArrivalGeneratorConfig vfr = Assert.Single(split.Parts.VfrArrivalGenerators!);
        Assert.Equal(600, vfr.IntervalTime);
        Assert.Equal(7, vfr.ExtensionData!["customThing"].GetInt32());
        JsonNode remerged = Parse(ScenarioSidecarMerge.Merge(split.CopyJson, split.Parts, []));
        Assert.Equal(7, remerged["vfrArrivalGenerators"]![0]!["customThing"]!.GetValue<int>());
    }

    private static IEnumerable<string> CorpusPaths() =>
        Directory
            .EnumerateFiles(ExamplesDir, "*.json")
            .Order(StringComparer.Ordinal)
            .Concat(Directory.EnumerateFiles(TestDataDir, "*scenario*.json").Order(StringComparer.Ordinal))
            .Concat(Directory.EnumerateFiles(Path.Combine(TestDataDir, "VnasTraining"), "01*.json").Order(StringComparer.Ordinal));

    private static JsonNode Parse(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;

    private static string InjectParts(string json, int seed, out ScenarioSidecar sidecar)
    {
        var warnings = new List<string>();
        sidecar = RandomSidecar(new Random(seed), Parse(json).AsObject());
        string merged = ScenarioSidecarMerge.Merge(json, sidecar, warnings);
        Assert.Empty(warnings);
        return merged;
    }

    private static ScenarioSidecar RandomSidecar(Random rng, JsonObject scenario) =>
        new()
        {
            VfrArrivalGenerators = rng.Next(3) == 0 ? null : [.. Enumerable.Range(0, rng.Next(3)).Select(i => RandomVfr(rng, i))],
            OverflightGenerators = rng.Next(3) == 0 ? null : [.. Enumerable.Range(0, rng.Next(3)).Select(i => RandomOverflight(rng, i))],
            LiveSession = RandomFlag(rng),
            AircraftGeneratorsEnabled = RandomEnabled(rng, scenario),
            Aircraft = RandomAircraftFields(rng, scenario),
        };

    private static Dictionary<string, bool>? RandomEnabled(Random rng, JsonObject scenario) =>
        (Find(scenario, GeneratorsKey) is not JsonArray generators) || (rng.Next(3) == 0)
            ? null
            : RandomSubset(rng, AddressableIds(generators)).ToDictionary(id => id, _ => rng.Next(2) == 0, StringComparer.Ordinal);

    private static Dictionary<string, ScenarioSidecarAircraft>? RandomAircraftFields(Random rng, JsonObject scenario) =>
        (Find(scenario, AircraftKey) is not JsonArray aircraft) || (rng.Next(3) == 0)
            ? null
            : RandomSubset(rng, AddressableIds(aircraft)).ToDictionary(id => id, _ => RandomAircraft(rng), StringComparer.Ordinal);

    // The parts a split of the merge should find: the authored ones, with the injected ones winning where both name a part.
    private static ScenarioSidecar Overlay(ScenarioSidecar authored, ScenarioSidecar injected) =>
        new()
        {
            VfrArrivalGenerators = injected.VfrArrivalGenerators ?? authored.VfrArrivalGenerators,
            OverflightGenerators = injected.OverflightGenerators ?? authored.OverflightGenerators,
            LiveSession = injected.LiveSession ?? authored.LiveSession,
            AircraftGeneratorsEnabled = OverlayEntries(authored.AircraftGeneratorsEnabled, injected.AircraftGeneratorsEnabled, (_, over) => over),
            Aircraft = OverlayEntries(
                authored.Aircraft,
                injected.Aircraft,
                (under, over) =>
                    new ScenarioSidecarAircraft
                    {
                        YaatTaxiSeconds = over.YaatTaxiSeconds ?? under.YaatTaxiSeconds,
                        YaatRpoNote = over.YaatRpoNote ?? under.YaatRpoNote,
                    }
            ),
        };

    private static Dictionary<string, T>? OverlayEntries<T>(
        IReadOnlyDictionary<string, T>? under,
        IReadOnlyDictionary<string, T>? over,
        Func<T, T, T> combine
    )
    {
        if ((under is null) && (over is null))
        {
            return null;
        }

        var entries = new Dictionary<string, T>(under ?? new Dictionary<string, T>(), StringComparer.Ordinal);
        foreach ((string id, T value) in over ?? new Dictionary<string, T>())
        {
            entries[id] = entries.TryGetValue(id, out T? existing) ? combine(existing, value) : value;
        }

        return entries;
    }

    // The scenario as the loader reads it, written back out: equal for two JSONs the loader cannot tell apart.
    private static JsonNode? TypedView(string json) => JsonSerializer.SerializeToNode(JsonSerializer.Deserialize<Scenario>(json, TypedOptions));

    // The two generator lists as the loader reads them, written back out; for a scenario whose other arrays hold items the
    // typed scenario model cannot read.
    private static JsonObject TypedLists(string json)
    {
        JsonObject root = Parse(json).AsObject();
        return new JsonObject
        {
            [ListKeys[0]] = JsonSerializer.SerializeToNode(Find(root, ListKeys[0])?.Deserialize<List<VfrArrivalGeneratorConfig>>(TypedOptions)),
            [ListKeys[1]] = JsonSerializer.SerializeToNode(Find(root, ListKeys[1])?.Deserialize<List<OverflightGeneratorConfig>>(TypedOptions)),
        };
    }

    private static JsonObject WithoutKeys(string json, string[] keys)
    {
        JsonObject root = Parse(json).AsObject();
        foreach (string key in keys)
        {
            root.Remove(key);
        }

        return root;
    }

    // The keys of one kind still in a split copy where the split could have moved them: a root key in any case, an enabled
    // flag in any case on an addressable generator, an aircraft field in the merge's exact spelling on an addressable aircraft.
    private static List<string> MovableKeysLeft(JsonObject copy, ScenarioSidecarKinds kind) =>
        kind switch
        {
            ScenarioSidecarKinds.VfrArrivalGenerators => [.. KeysLike(copy, "vfrArrivalGenerators").Select(p => p.Key)],
            ScenarioSidecarKinds.OverflightGenerators => [.. KeysLike(copy, "overflightGenerators").Select(p => p.Key)],
            ScenarioSidecarKinds.LiveSession => [.. KeysLike(copy, "liveSession").Select(p => p.Key)],
            ScenarioSidecarKinds.AircraftGeneratorsEnabled => ItemKeysLeft(
                copy,
                GeneratorsKey,
                key => string.Equals(key, "enabled", StringComparison.OrdinalIgnoreCase)
            ),
            _ => ItemKeysLeft(copy, AircraftKey, key => key is "yaatTaxiSeconds" or "yaatRpoNote"),
        };

    private static List<string> ItemKeysLeft(JsonObject copy, string arrayKey, Func<string, bool> movable)
    {
        if (Find(copy, arrayKey) is not JsonArray items)
        {
            return [];
        }

        HashSet<string> addressable = [.. AddressableIds(items)];
        return
        [
            .. items
                .Where(item => IsAddressable(item, addressable))
                .SelectMany(item => item!.AsObject().Where(p => movable(p.Key)).Select(p => $"{IdOf(item)}: {p.Key}")),
        ];
    }

    private static List<string> RandomSubset(Random rng, List<string> ids) => [.. ids.Where(_ => rng.Next(2) == 0)];

    private static bool? RandomFlag(Random rng) =>
        rng.Next(3) switch
        {
            0 => null,
            1 => true,
            _ => false,
        };

    private static VfrArrivalGeneratorConfig RandomVfr(Random rng, int index) =>
        new()
        {
            Id = $"vfr-{index}",
            BearingFrom = rng.Next(360),
            BearingTo = rng.Next(360),
            IntervalTime = rng.Next(60, 900),
            Enabled = RandomFlag(rng),
        };

    private static OverflightGeneratorConfig RandomOverflight(Random rng, int index) =>
        new()
        {
            Id = $"ovf-{index}",
            FromBearingFrom = rng.Next(360),
            ToBearingTo = rng.Next(360),
            IntervalTime = rng.Next(60, 900),
            Enabled = RandomFlag(rng),
        };

    private static ScenarioSidecarAircraft RandomAircraft(Random rng) =>
        rng.Next(3) switch
        {
            0 => new ScenarioSidecarAircraft { YaatTaxiSeconds = rng.Next(600) },
            1 => new ScenarioSidecarAircraft { YaatRpoNote = $"note {rng.Next(100)}" },
            _ => new ScenarioSidecarAircraft { YaatTaxiSeconds = rng.Next(600), YaatRpoNote = $"note {rng.Next(100)}" },
        };

    private static ScenarioSidecarKinds KindsOf(ScenarioSidecar sidecar)
    {
        ScenarioSidecarKinds kinds = ScenarioSidecarKinds.None;
        kinds |= sidecar.VfrArrivalGenerators is null ? 0 : ScenarioSidecarKinds.VfrArrivalGenerators;
        kinds |= sidecar.OverflightGenerators is null ? 0 : ScenarioSidecarKinds.OverflightGenerators;
        kinds |= sidecar.LiveSession is null ? 0 : ScenarioSidecarKinds.LiveSession;
        kinds |= sidecar.AircraftGeneratorsEnabled is null ? 0 : ScenarioSidecarKinds.AircraftGeneratorsEnabled;
        kinds |= sidecar.Aircraft is null ? 0 : ScenarioSidecarKinds.Aircraft;
        return kinds;
    }

    // The scenario with parts the split cannot address: repeated, missing, numeric and empty ids, items that are not objects,
    // and case-variant names of the YAAT-only keys.
    private static string WithUnaddressableParts(string json, Random rng)
    {
        JsonObject root = Parse(json).AsObject();
        JsonArray generators = ArrayOf(root, GeneratorsKey);
        RenameToVariant(generators, "enabled", "Enabled", rng);
        generators.Add(new JsonObject { ["id"] = "dup-gen", ["enabled"] = true });
        generators.Add(new JsonObject { ["id"] = "dup-gen", ["enabled"] = false });
        generators.Add(new JsonObject { ["enabled"] = true });
        generators.Add(new JsonObject { ["id"] = 42, ["enabled"] = false });
        generators.Add(new JsonObject { ["id"] = "", ["enabled"] = true });
        generators.Add("not-a-generator");
        generators.Add(7);

        JsonArray aircraft = ArrayOf(root, AircraftKey);
        RenameToVariant(aircraft, "yaatTaxiSeconds", "YaatTaxiSeconds", rng);
        aircraft.Add(new JsonObject { ["id"] = "dup-ac", ["yaatTaxiSeconds"] = 30 });
        aircraft.Add(new JsonObject { ["id"] = "dup-ac", ["yaatRpoNote"] = "second" });
        aircraft.Add(new JsonObject { ["yaatRpoNote"] = "no id" });
        aircraft.Add(new JsonObject { ["id"] = 5, ["yaatTaxiSeconds"] = 10 });
        aircraft.Add((JsonNode?)null);
        aircraft.Add("not-an-aircraft");

        if (Find(root, "liveSession") is not null)
        {
            root.Remove(root.First(p => string.Equals(p.Key, "liveSession", StringComparison.OrdinalIgnoreCase)).Key);
        }

        root["LiveSession"] = rng.Next(2) == 0;
        return root.ToJsonString();
    }

    private static JsonArray ArrayOf(JsonObject root, string key)
    {
        if (root[key] is not JsonArray items)
        {
            items = [];
            root[key] = items;
        }

        return items;
    }

    // Gives the first addressable item the key under a case-variant name.
    private static void RenameToVariant(JsonArray items, string key, string variant, Random rng)
    {
        HashSet<string> addressable = [.. AddressableIds(items)];
        if (items.FirstOrDefault(item => IsAddressable(item, addressable)) is not JsonObject target)
        {
            return;
        }

        if (target.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Key is { } existing)
        {
            target.Remove(existing);
        }

        target[variant] = key == "enabled" ? JsonValue.Create(rng.Next(2) == 0) : JsonValue.Create(rng.Next(600));
    }

    private static JsonNode? Find(JsonObject target, string key) =>
        target.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    private static string? IdOf(JsonNode? item) =>
        (item is JsonObject obj) && (Find(obj, "id") is JsonValue id) && id.TryGetValue(out string? text) && (text.Length > 0) ? text : null;

    // The ids the split addresses: non-empty string ids of object items that appear exactly once.
    private static List<string> AddressableIds(JsonArray items)
    {
        List<string> ids = [.. items.Select(IdOf).OfType<string>()];
        return [.. ids.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Key)];
    }

    private static bool IsAddressable(JsonNode? item, HashSet<string> addressable) => (IdOf(item) is { } id) && addressable.Contains(id);

    // One kind's keys in a scenario, wherever they sit, with every other key left out.
    private static JsonNode Projection(string json, ScenarioSidecarKinds kind)
    {
        JsonObject root = Parse(json).AsObject();
        return kind switch
        {
            ScenarioSidecarKinds.VfrArrivalGenerators => KeysLike(root, "vfrArrivalGenerators"),
            ScenarioSidecarKinds.OverflightGenerators => KeysLike(root, "overflightGenerators"),
            ScenarioSidecarKinds.LiveSession => KeysLike(root, "liveSession"),
            ScenarioSidecarKinds.AircraftGeneratorsEnabled => ItemKeys(root, GeneratorsKey, "enabled"),
            _ => ItemKeys(root, AircraftKey, "yaatTaxiSeconds", "yaatRpoNote"),
        };
    }

    private static JsonArray ItemKeys(JsonObject root, string arrayKey, params string[] keys) =>
        Find(root, arrayKey) is JsonArray items ? [.. items.Select(item => item is JsonObject obj ? KeysLike(obj, keys) : item?.DeepClone())] : [];

    private static JsonObject KeysLike(JsonObject target, params string[] keys)
    {
        var found = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> property in target)
        {
            if (keys.Any(key => string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                found[property.Key] = property.Value?.DeepClone();
            }
        }

        return found;
    }

    // The JSON with every case-variant name of enabled, liveSession and the generator lists spelled as the merge writes it: the
    // loader reads those as typed properties, whatever the case. The aircraft's YAAT-only fields are read by exact name, so they
    // are compared as written.
    private static JsonNode? NormalizeYaatKeys(JsonNode? node) =>
        node switch
        {
            JsonObject obj => new JsonObject(
                obj.Select(p => new KeyValuePair<string, JsonNode?>(CanonicalKey(p.Key), NormalizeYaatKeys(p.Value?.DeepClone())))
            ),
            JsonArray array => new JsonArray([.. array.Select(item => NormalizeYaatKeys(item?.DeepClone()))]),
            _ => node?.DeepClone(),
        };

    private static string CanonicalKey(string key) =>
        YaatKeys.FirstOrDefault(yaat => string.Equals(yaat, key, StringComparison.OrdinalIgnoreCase)) ?? key;

    private static void AssertJsonEqual(JsonNode? expected, JsonNode? actual, string because = "")
    {
        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            $"{because}\nexpected: {Clip(expected?.ToJsonString())}\nactual:   {Clip(actual?.ToJsonString())}"
        );
    }

    private static string Clip(string? text) =>
        text is null ? "null"
        : text.Length <= 3000 ? text
        : text[..3000] + "...";
}
