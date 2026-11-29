using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// Search and replace pairs chained in order over the committed ZOA scenario S1-OAK-1, in memory: a later pair works on
/// what the earlier ones left, the changes merge to one per aircraft field (or preset command) from the original value to
/// the final one, and a chain that ends where it started gives none.
/// </summary>
public sealed class ScenarioReplaceChainTests
{
    private const string Id = "01H06NVK7VN8BS7MCDXHKJZ7MQ";
    private const string PresetId = "01HCHAINPRESET000000000001";

    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PresetCommands_ChainPerCommand_OneChangeFromTheFirstToTheLastText()
    {
        JsonObject scenario = JsonNode.Parse(Fixture())!.AsObject();
        scenario["aircraft"]![0]!["presetCommands"] = new JsonArray(new JsonObject { ["id"] = PresetId, ["command"] = "CM 50" });

        ScenarioReplacePlan plan = Chain(
            Source(scenario.ToJsonString()),
            "SWA5456",
            [Pair(ScenarioSearchField.PresetCommands, "50", "60"), Pair(ScenarioSearchField.PresetCommands, "60", "70")]
        );

        Assert.Null(plan.Error);
        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(PresetId, change.PresetId);
        Assert.Equal("CM 50", change.OldValue);
        Assert.Equal("CM 70", change.NewValue);
    }

    [Fact]
    public void AChainBackToTheStart_GivesNoChange()
    {
        ScenarioReplacePlan plan = Chain(
            Source(Fixture()),
            "SWA919",
            [Pair(ScenarioSearchField.FlightPlanRoute, "HYDRR1", "HYDRR2"), Pair(ScenarioSearchField.FlightPlanRoute, "HYDRR2", "HYDRR1")]
        );

        Assert.Null(plan.Error);
        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void TwoPairsOverTwoFields_MergeToOneChangePerField()
    {
        ScenarioReplacePlan plan = Chain(
            Source(Fixture()),
            "SWA919",
            [
                Pair(ScenarioSearchField.AircraftType, "B737", "B738"),
                Pair(ScenarioSearchField.FlightPlanAircraftType, "B737", "B738"),
                Pair(ScenarioSearchField.AircraftType, "B738", "B38M"),
                Pair(ScenarioSearchField.FlightPlanAircraftType, "B738", "B38M"),
            ]
        );

        Assert.Null(plan.Error);
        Assert.Equal([ScenarioSearchField.AircraftType, ScenarioSearchField.FlightPlanAircraftType], plan.Changes.Select(c => c.Field).Order());
        Assert.All(plan.Changes, c => Assert.Equal("B737/L", c.OldValue));
        Assert.All(plan.Changes, c => Assert.Equal("B38M/L", c.NewValue));
    }

    private static ScenarioReplaceSpec Pair(ScenarioSearchField field, string find, string replaceWith) =>
        new(field, ScenarioReplaceMode.Replace, replaceWith, find, true, false);

    private static ScenarioReplacePlan Chain(ScenarioSearchSource source, string callsign, IReadOnlyList<ScenarioReplaceSpec> specs) =>
        ScenarioReplaceChain.Plan(
            [source],
            new ScenarioSearchFilter(
                [new ScenarioSearchCondition(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, callsign, false)],
                ScenarioSearchJoin.All
            ),
            specs,
            Now,
            new Random(1)
        );

    private static ScenarioSearchSource Source(string text) =>
        new(new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, Id), ScenarioDocument.Read(text));

    private static string Fixture() =>
        File.ReadAllText(
            Path.Combine(
                TestRepo.Root("the chain tests read the committed scenarios"),
                "tests",
                "Yaat.Sim.Tests",
                "TestData",
                "VnasTraining",
                Id + ".json"
            )
        );
}
