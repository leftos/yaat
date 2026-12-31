using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioSections"/> is the merge editor's one table: a section for every top-level scenario key, the sections in
/// view order, and the label the engine gives a General-tab settings field.
/// </summary>
public class ScenarioSectionsTests
{
    // The General-tab settings the editor asks a label for, one scalar value each, and one key no field table names.
    private static readonly (string Key, JsonNode Value)[] GeneralFields =
    [
        ("id", JsonValue.Create("01H06NVK7VN8BS7MCDXHKJZ7MQ")),
        ("name", JsonValue.Create("Sample")),
        ("artccId", JsonValue.Create("ZOA")),
        ("minimumRating", JsonValue.Create(2)),
        ("studentPositionId", JsonValue.Create("A")),
        ("autoDeleteMode", JsonValue.Create("OnLanding")),
        ("primaryAirportId", JsonValue.Create("SFO")),
        ("primaryApproach", JsonValue.Create("ILS")),
        ("customFlag", JsonValue.Create(true)),
    ];

    [Fact]
    public void Rank_EverySection_IsContiguousFromGeneralToAircraft()
    {
        string[] sections =
        [
            "General",
            "ATC positions",
            "Initialization triggers",
            "Generators",
            "VFR arrival generators",
            "Overflight generators",
            "Strip bays",
            "Aircraft",
        ];

        Assert.Equal(Enumerable.Range(0, sections.Length), sections.Select(ScenarioSections.Rank));
        Assert.Equal(0, ScenarioSections.Rank("General"));
        Assert.Equal(sections.Length - 1, ScenarioSections.Rank("Aircraft"));
        Assert.Throws<KeyNotFoundException>(() => ScenarioSections.Rank("No such section"));
    }

    [Fact]
    public void SectionOf_EveryListKey_IsTheSectionTheEngineGaveIt()
    {
        (string Key, string Section)[] lists =
        [
            ("atc", "ATC positions"),
            ("initializationTriggers", "Initialization triggers"),
            ("aircraftGenerators", "Generators"),
            ("vfrArrivalGenerators", "VFR arrival generators"),
            ("overflightGenerators", "Overflight generators"),
            ("flightStripConfigurations", "Strip bays"),
        ];

        Assert.Equal(lists, ScenarioSections.GeneralLists);
        foreach ((string key, string section) in lists)
        {
            Assert.Equal(section, ScenarioSections.SectionOf(key));
            Assert.True(ScenarioSections.IsListKey(key));
        }

        Assert.Equal("Aircraft", ScenarioSections.SectionOf("aircraft"));
        Assert.True(ScenarioSections.IsListKey("aircraft"));
        Assert.Equal("General", ScenarioSections.SectionOf("name"));
        Assert.False(ScenarioSections.IsListKey("name"));
    }

    [Fact]
    public void FieldLabel_EveryGeneralField_IsTheEnginesGeneralRowLabel()
    {
        var fields = new JsonObject();
        foreach ((string key, JsonNode value) in GeneralFields)
        {
            fields[key] = value.DeepClone();
        }

        ScenarioMergePlan plan = ScenarioMerge.Plan(null, fields.ToJsonString(), "{}");
        foreach ((string key, _) in GeneralFields)
        {
            MergeRow row = Assert.Single(plan.Rows, candidate => candidate.Path == "/" + key);
            Assert.Equal(row.Label, ScenarioSections.FieldLabel(key));
        }
    }

    [Fact]
    public void FieldLabel_OfASection_IsTheRowLabel_AndAnUnknownNameThrows()
    {
        const string Mine = """{"aircraftGenerators": [{"id": "G1", "maxTime": 60}]}""";
        const string Theirs = """{"aircraftGenerators": [{"id": "G1"}]}""";
        ScenarioMergePlan plan = ScenarioMerge.Plan(null, Mine, Theirs);
        MergeRow row = Assert.Single(plan.Rows, candidate => candidate.Path.EndsWith("/maxTime", StringComparison.Ordinal));

        Assert.Equal(row.Label, ScenarioSections.FieldLabel(ScenarioSections.ArrivalGenerators, "maxTime"));
        Assert.Throws<KeyNotFoundException>(() => ScenarioSections.FieldLabel(ScenarioSections.ArrivalGenerators, "maxTimes"));
        Assert.Throws<KeyNotFoundException>(() => ScenarioSections.FieldLabel(ScenarioSections.ArrivalGenerators, "bearingFrom"));
        Assert.Throws<KeyNotFoundException>(() => ScenarioSections.FieldLabel("No such section", "maxTime"));
    }
}
