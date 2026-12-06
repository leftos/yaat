using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Arrival Generators editor's Save As: it refuses when the room's scenario changed since the editor opened, shows the
/// server's refusal or the missing JSON in the status line, and merges only the three generator arrays into the room's
/// scenario JSON.
/// </summary>
public class ArrivalGeneratorsSaveAsTests
{
    private const string SourceJson = """
        {
          "id": "scenario-1",
          "name": "OAK Ground",
          "artccId": "ZOA",
          "aircraft": [ { "aircraftId": "UAL1" } ],
          "aircraftGenerators": [ { "id": "old-ifr" } ],
          "vfrArrivalGenerators": [ { "id": "old-vfr" } ],
          "overflightGenerators": [ { "id": "old-overflight" } ],
          "initializationTriggers": [ { "command": "WAIT 10" } ]
        }
        """;

    private static readonly string[] GeneratorKeys = ["aircraftGenerators", "vfrArrivalGenerators", "overflightGenerators"];

    private static ArrivalGeneratorsEditorViewModel Editor() => new([], [], [], [], []);

    private static ArrivalGeneratorsSaveAsContext Context(string? opened, string? current) =>
        new(_ => Task.FromResult(new ScenarioJsonResultDto(SourceJson, null)), opened, () => current, CanSaveAs: true);

    private static ArrivalGeneratorsSaveAsContext Serving(Func<string, Task<ScenarioJsonResultDto>> provider) =>
        new(provider, "scenario-1", () => "scenario-1", CanSaveAs: true);

    [Fact]
    public void ScenarioChangedSinceOpen_RefusesWithTheReason()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();

        bool unchanged = ArrivalGeneratorsSaveAs.IsScenarioUnchanged(vm, Context("scenario-1", "scenario-2"));

        Assert.False(unchanged);
        Assert.Equal("Save As refused: the room's scenario changed since this editor opened; reopen the editor", vm.StatusMessage);
    }

    [Fact]
    public void ScenarioUnchanged_ProceedsWithoutAStatus()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();
        string? before = vm.StatusMessage;

        bool unchanged = ArrivalGeneratorsSaveAs.IsScenarioUnchanged(vm, Context("scenario-1", "scenario-1"));

        Assert.True(unchanged);
        Assert.Equal(before, vm.StatusMessage);
    }

    [Fact]
    public async Task HubException_ShowsTheServersReasonWithoutTheSignalRWrapper()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();
        const string Wrapped =
            "An unexpected error occurred invoking 'GetLoadedScenarioJson' on the server. HubException: Only a mentor may do that.";

        string? json = await ArrivalGeneratorsSaveAs.FetchSourceJsonAsync(vm, Serving(_ => throw new HubException(Wrapped)));

        Assert.Null(json);
        Assert.Equal("Save As failed: Only a mentor may do that.", vm.StatusMessage);
    }

    [Fact]
    public async Task DeniedReason_ShowsSaveAsFailedWithTheReason()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();

        string? json = await ArrivalGeneratorsSaveAs.FetchSourceJsonAsync(
            vm,
            Serving(_ => Task.FromResult(new ScenarioJsonResultDto(null, "No scenario is loaded")))
        );

        Assert.Null(json);
        Assert.Equal("Save As failed: No scenario is loaded", vm.StatusMessage);
    }

    [Fact]
    public async Task EmptyJson_SaysNoneIsAvailable()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();

        string? json = await ArrivalGeneratorsSaveAs.FetchSourceJsonAsync(vm, Serving(_ => Task.FromResult(new ScenarioJsonResultDto("", null))));

        Assert.Null(json);
        Assert.Equal("Save As needs the originally-loaded scenario JSON; none is available", vm.StatusMessage);
    }

    [Fact]
    public async Task Merge_ReplacesExactlyTheThreeGeneratorArrays()
    {
        ArrivalGeneratorsEditorViewModel vm = Editor();
        var payload = (JsonObject)JsonNode.Parse(vm.BuildJson())!;
        var source = (JsonObject)JsonNode.Parse(SourceJson)!;

        string? asked = null;
        ArrivalGeneratorsSaveAsContext context = Serving(id =>
        {
            asked = id;
            return Task.FromResult(new ScenarioJsonResultDto(SourceJson, null));
        });

        string? merged = await ArrivalGeneratorsSaveAs.BuildSaveJsonAsync(vm, context);

        Assert.Equal("scenario-1", asked);

        var result = (JsonObject)JsonNode.Parse(merged!)!;
        Assert.Equal(source.Select(p => p.Key).Order(), result.Select(p => p.Key).Order());
        foreach ((string key, JsonNode? value) in source)
        {
            JsonNode? expected = GeneratorKeys.Contains(key) ? payload[key] : value;
            Assert.True(JsonNode.DeepEquals(expected, result[key]), $"{key}: expected {expected?.ToJsonString()}, got {result[key]?.ToJsonString()}");
        }

        Assert.All(GeneratorKeys, key => Assert.False(JsonNode.DeepEquals(source[key], result[key]), $"{key} kept the old generators"));
    }
}
