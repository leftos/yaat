using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The merge window names what the Scenario Editor names: the student position and the ATC positions by the ARTCC
/// config's catalog, an id the catalog lacks as "{id} (not in the ARTCC config)", every id as its bare id before the
/// catalog loads or with the config unavailable, and initialization triggers by their time and command, never a ULID
/// or raw JSON.
/// </summary>
public sealed class ScenarioMergeNamesTests : IDisposable
{
    private const string AtcId = "01HATC00000000000000000001";
    private const string SecondAtcId = "01HATC00000000000000000002";
    private const string TriggerId = "01HTR1GGER000000000000001";
    private const string UnknownId = "01HUNKN0WN000000000000001";
    private const string Sector14 = "OAK_14_CTR — Sector 14 (ZOA)";

    private static readonly ScenarioMergeCaptions Captions = new("Compare import", "working copy", "imported file", "none", "Two-way.");

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioMergeNamesTests() => TestVnasData.EnsureInitialized();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ConfigLoaded_StudentAndAtcPositionsReadByName_AnUnknownIdSaysSo()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();
        ScenarioMergeViewModel vm = Merge(Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY"), Side(UnknownId, 60, "ARWY 28R"));

        await _fx.Ui.Run(vm.LoadPickersAsync(_fx.Services(), CancellationToken.None));

        ScenarioMergeRowViewModel student = Row(vm, "General", "studentPositionId");
        Assert.Equal((Sector14, Unknown(UnknownId)), (student.MineText, student.TheirsText));
        ScenarioMergeLineViewModel atc = Line(vm, "ATC positions", AtcId);
        Assert.Equal((Sector14, Sector14, Unknown(UnknownId)), (atc.Label, atc.MineText, atc.TheirsText));
        ScenarioMergeRowViewModel position = Row(vm, "ATC positions", "positionId");
        Assert.Equal((Sector14, Unknown(UnknownId)), (position.MineText, position.TheirsText));
    }

    [Fact]
    public void Triggers_LabelledByTimeAndCommand_NotByTheirId()
    {
        ScenarioMergeViewModel vm = Merge(Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY"), Side(UnknownId, 60, "ARWY 28R"));

        ScenarioMergeLineViewModel trigger = Line(vm, "Initialization triggers", TriggerId);

        Assert.Equal(("0:00 ARWY", "0:00 ARWY", "1:00 ARWY 28R"), (trigger.Label, trigger.MineText, trigger.TheirsText));
    }

    [Fact]
    public async Task ConfigUnavailable_EveryPositionId_ReadsAsItsBareId()
    {
        _fx.ConfigBody = null;
        string known = ScenarioEditorFixture.ZoaSector14Id;
        ScenarioMergeViewModel vm = Merge(Side(known, 0, "ARWY"), Side(UnknownId, 0, "ARWY"));

        await _fx.Ui.Run(vm.LoadPickersAsync(_fx.Services(), CancellationToken.None));

        ScenarioMergeRowViewModel student = Row(vm, "General", "studentPositionId");
        Assert.Equal((known, UnknownId), (student.MineText, student.TheirsText));
        ScenarioMergeLineViewModel atc = Line(vm, "ATC positions", AtcId);
        Assert.Equal((known, known, UnknownId), (atc.Label, atc.MineText, atc.TheirsText));
    }

    [Fact]
    public void BeforeTheNamesLoad_APositionReadsAsItsBareId()
    {
        ScenarioMergeViewModel vm = Merge(Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY"), Side(UnknownId, 0, "ARWY"));

        ScenarioMergeRowViewModel student = Row(vm, "General", "studentPositionId");

        Assert.Equal((ScenarioEditorFixture.ZoaSector14Id, UnknownId), (student.MineText, student.TheirsText));
    }

    [Fact]
    public async Task ConfigLoaded_AnIdTheCatalogLacks_ReadsAsNotInTheConfig()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();
        ScenarioMergeViewModel vm = Merge(Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY"), Side(UnknownId, 0, "ARWY"));

        await _fx.Ui.Run(vm.LoadPickersAsync(_fx.Services(), CancellationToken.None));

        ScenarioMergeRowViewModel student = Row(vm, "General", "studentPositionId");
        Assert.Equal((Sector14, Unknown(UnknownId)), (student.MineText, student.TheirsText));
    }

    [Fact]
    public async Task ConfigLoaded_AtcOrderRows_ReadThePositionsByName_NotByTheirItemIds()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();
        string known = ScenarioEditorFixture.ZoaSector14Id;
        ScenarioMergeViewModel vm = Merge(AtcSide((AtcId, known), (SecondAtcId, UnknownId)), AtcSide((SecondAtcId, UnknownId), (AtcId, known)));

        await _fx.Ui.Run(vm.LoadPickersAsync(_fx.Services(), CancellationToken.None));

        ScenarioMergeOrderListing order = Assert
            .Single(Assert.Single(vm.Sections, s => s.Name == "ATC positions").Lines, line => line.Order is not null)
            .Order!;
        Assert.Equal([Sector14, Unknown(UnknownId)], order.Mine.Select(item => item.Text));
        Assert.Equal([Unknown(UnknownId), Sector14], order.Theirs.Select(item => item.Text));
    }

    [Fact]
    public async Task AnAtcPositionOnlyOneSideHolds_ItsItemRowReadsByName_NotAsJson()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();
        JsonObject theirs = Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY");
        theirs["atc"] = new JsonArray();
        ScenarioMergeViewModel vm = Merge(Side(ScenarioEditorFixture.ZoaSector14Id, 0, "ARWY"), theirs);

        await _fx.Ui.Run(vm.LoadPickersAsync(_fx.Services(), CancellationToken.None));

        ScenarioMergeRowViewModel item = Row(vm, "ATC positions", "[]");
        Assert.Equal((Sector14, ScenarioMergeValueText.NotSet), (item.MineText, item.TheirsText));
    }

    private static string Unknown(string id) => $"{id} (not in the ARTCC config)";

    private static JsonObject Side(string positionId, int time, string command) =>
        new()
        {
            ["id"] = "01H06NVK7VN8BS7MCDXHKJZ7MQ",
            ["name"] = "Names",
            ["artccId"] = ScenarioEditorFixture.Zoa,
            ["studentPositionId"] = positionId,
            ["atc"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = AtcId,
                    ["artccId"] = ScenarioEditorFixture.Zoa,
                    ["facilityId"] = ScenarioEditorFixture.Zoa,
                    ["positionId"] = positionId,
                    ["autoConnect"] = true,
                }
            ),
            ["initializationTriggers"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = TriggerId,
                    ["timeOffset"] = time,
                    ["command"] = command,
                }
            ),
            ["aircraft"] = new JsonArray(),
        };

    // A side whose ATC list holds one item per (item id, position id) pair, in that order.
    private static JsonObject AtcSide(params (string ItemId, string PositionId)[] positions) =>
        new()
        {
            ["id"] = "01H06NVK7VN8BS7MCDXHKJZ7MQ",
            ["name"] = "Names",
            ["artccId"] = ScenarioEditorFixture.Zoa,
            ["studentPositionId"] = ScenarioEditorFixture.ZoaSector14Id,
            ["atc"] = new JsonArray([
                .. positions.Select(entry =>
                    (JsonNode?)
                        new JsonObject
                        {
                            ["id"] = entry.ItemId,
                            ["artccId"] = ScenarioEditorFixture.Zoa,
                            ["facilityId"] = ScenarioEditorFixture.Zoa,
                            ["positionId"] = entry.PositionId,
                            ["autoConnect"] = true,
                        }
                ),
            ]),
            ["initializationTriggers"] = new JsonArray(),
            ["aircraft"] = new JsonArray(),
        };

    private static ScenarioMergeViewModel Merge(JsonObject mine, JsonObject theirs) =>
        ScenarioMergeViewModel.Create(
            new ScenarioMergeRequest(
                ScenarioEditorFixture.Zoa,
                "01H06NVK7VN8BS7MCDXHKJZ7MQ",
                null,
                new(null, mine.ToJsonString(), theirs.ToJsonString()),
                Captions,
                _ => Task.CompletedTask
            )
        );

    private static ScenarioMergeRowViewModel Row(ScenarioMergeViewModel vm, string section, string fieldKey) =>
        Assert.Single(vm.Rows, row => (row.Section == section) && (row.FieldKey == fieldKey));

    private static ScenarioMergeLineViewModel Line(ScenarioMergeViewModel vm, string section, string itemKey) =>
        Assert.Single(Assert.Single(vm.Sections, s => s.Name == section).Lines, line => line.ItemKey == itemKey);
}
