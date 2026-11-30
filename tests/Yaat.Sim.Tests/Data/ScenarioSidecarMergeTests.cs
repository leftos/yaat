using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Data;

public sealed class ScenarioSidecarMergeTests
{
    private const string AircraftUlid = "01HZY3K8Q0ABCDEFGHJKMNPQRS";

    private static readonly string ScenarioJson = $$"""
        {
          "id": "sidecar-merge", "name": "Sidecar merge", "artccId": "ZOA", "primaryAirportId": "OAK",
          "liveSession": false,
          "aircraft": [{ "id": "{{AircraftUlid}}", "aircraftId": "N123AB", "yaatTaxiSeconds": 30, "custom": 1 }],
          "aircraftGenerators": [{ "id": "ifr-1", "runway": "28R", "enabled": true }],
          "vfrArrivalGenerators": [{ "id": "json-vfr" }],
          "unknownTopLevel": { "kept": true }
        }
        """;

    [Fact]
    public void SidecarVfrList_ReplacesTheJsons()
    {
        var sidecar = new ScenarioSidecar { VfrArrivalGenerators = [new VfrArrivalGeneratorConfig { Id = "sidecar-vfr" }] };

        JsonObject merged = MergeToObject(sidecar, []);

        JsonArray vfr = merged["vfrArrivalGenerators"]!.AsArray();
        Assert.Equal("sidecar-vfr", Assert.Single(vfr)!["id"]!.GetValue<string>());
        Assert.True(merged["unknownTopLevel"]!["kept"]!.GetValue<bool>());
    }

    [Fact]
    public void JsonVfrList_StaysWhenTheSidecarHasNone()
    {
        var sidecar = new ScenarioSidecar { LiveSession = true };

        JsonObject merged = MergeToObject(sidecar, []);

        Assert.Equal("json-vfr", Assert.Single(merged["vfrArrivalGenerators"]!.AsArray())!["id"]!.GetValue<string>());
    }

    [Fact]
    public void SidecarValues_WinOverTheJsons()
    {
        var sidecar = new ScenarioSidecar
        {
            LiveSession = true,
            AircraftGeneratorsEnabled = new Dictionary<string, bool> { ["ifr-1"] = false },
            Aircraft = new Dictionary<string, ScenarioSidecarAircraft>
            {
                [AircraftUlid] = new ScenarioSidecarAircraft { YaatTaxiSeconds = 90, YaatRpoNote = "Late call" },
            },
        };
        var warnings = new List<string>();

        JsonObject merged = MergeToObject(sidecar, warnings);

        Assert.Empty(warnings);
        Assert.True(merged["liveSession"]!.GetValue<bool>());
        Assert.False(merged["aircraftGenerators"]![0]!["enabled"]!.GetValue<bool>());
        JsonNode aircraft = merged["aircraft"]![0]!;
        Assert.Equal(90, aircraft["yaatTaxiSeconds"]!.GetValue<int>());
        Assert.Equal("Late call", aircraft["yaatRpoNote"]!.GetValue<string>());
        Assert.Equal(1, aircraft["custom"]!.GetValue<int>());
    }

    [Fact]
    public void OverlayNamingAnUnknownGenerator_IsSkippedWithAWarning()
    {
        var sidecar = new ScenarioSidecar
        {
            AircraftGeneratorsEnabled = new Dictionary<string, bool> { ["no-such-generator"] = false, ["ifr-1"] = false },
        };
        var warnings = new List<string>();

        JsonObject merged = MergeToObject(sidecar, warnings);

        Assert.Contains("no-such-generator", Assert.Single(warnings), StringComparison.Ordinal);
        JsonObject generator = Assert.Single(merged["aircraftGenerators"]!.AsArray())!.AsObject();
        Assert.False(generator["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void NoSidecar_ReturnsTheIdenticalString()
    {
        var warnings = new List<string>();

        Assert.Same(ScenarioJson, ScenarioSidecarMerge.Merge(ScenarioJson, null, warnings));
        Assert.Same(ScenarioJson, ScenarioSidecarMerge.Merge(ScenarioJson, new ScenarioSidecar(), warnings));
        Assert.Empty(warnings);
    }

    [Fact]
    public void MergedJson_LoadsWithTheSidecarGenerators()
    {
        TestVnasData.EnsureInitialized();
        string root = Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-merge-tests", Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "ZOA", "Scenarios");
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "sidecar-merge.json"),
            """{ "vfrArrivalGenerators": [{ "id": "sidecar-vfr", "intervalTime": 600 }], "overflightGenerators": [{ "id": "sidecar-ovf" }] }"""
        );

        try
        {
            ScenarioSidecarLoadResult sidecars = ScenarioSidecarLoader.LoadAll(root);
            Assert.Empty(sidecars.Warnings);
            ScenarioSidecar? sidecar = sidecars.Find("ZOA", ScenarioIdentity.ResolveFromJson(ScenarioJson));
            Assert.NotNull(sidecar);

            string merged = ScenarioSidecarMerge.Merge(ScenarioJson, sidecar, []);
            ScenarioLoadResult loaded = ScenarioLoader.Load(
                merged,
                new TestAirportGroundData(),
                new Random(0),
                MagneticDeclination.EvaluationDateUtc
            );

            VfrArrivalGeneratorConfig vfr = Assert.Single(loaded.VfrArrivalGenerators);
            Assert.Equal("sidecar-vfr", vfr.Id);
            Assert.Equal(600, vfr.IntervalTime);
            Assert.Equal("sidecar-ovf", Assert.Single(loaded.OverflightGenerators).Id);
            Assert.True(loaded.HasArrivalGenerators);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScenarioJsonWithComments_StillGetsTheSidecarParts()
    {
        string commented =
            "// authored by hand\n"
            + ScenarioJson.Replace("\"liveSession\": false,", "\"liveSession\": false, // was true", StringComparison.Ordinal);
        var sidecar = new ScenarioSidecar { VfrArrivalGenerators = [new VfrArrivalGeneratorConfig { Id = "sidecar-vfr" }] };
        var warnings = new List<string>();

        string merged = ScenarioSidecarMerge.Merge(commented, sidecar, warnings);

        Assert.Empty(warnings);
        JsonNode vfr = Assert.Single(JsonNode.Parse(merged)!["vfrArrivalGenerators"]!.AsArray())!;
        Assert.Equal("sidecar-vfr", vfr["id"]!.GetValue<string>());
    }

    [Fact]
    public void UnknownAircraftIdWarning_NamesTheSidecarFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-merge-tests", Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "ZOA", "Scenarios");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "sidecar-merge.json");
        File.WriteAllText(path, """{ "aircraft": { "NO-SUCH-AIRCRAFT": { "yaatTaxiSeconds": 60 } } }""");

        try
        {
            ScenarioSidecar? sidecar = ScenarioSidecarLoader.LoadAll(root).Find("ZOA", "sidecar-merge");
            var warnings = new List<string>();

            ScenarioSidecarMerge.Merge(ScenarioJson, sidecar, warnings);

            string warning = Assert.Single(warnings);
            Assert.StartsWith(path + ": ", warning, StringComparison.Ordinal);
            Assert.Contains("NO-SUCH-AIRCRAFT", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static JsonObject MergeToObject(ScenarioSidecar sidecar, List<string> warnings)
    {
        string merged = ScenarioSidecarMerge.Merge(ScenarioJson, sidecar, warnings);
        return JsonNode.Parse(merged)!.AsObject();
    }
}
