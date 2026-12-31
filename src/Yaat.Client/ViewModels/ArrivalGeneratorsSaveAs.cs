using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// What the Arrival Generators editor's Save As needs from the main window: the room's loaded scenario JSON from the server,
/// the room's scenario when the editor opened and now, and whether the caller may save at all (mentors and instructors).
/// </summary>
/// <param name="ScenarioJsonProvider">
/// Fetches the room's loaded scenario JSON from the server, given the scenario id the editor opened on; the server refuses
/// when the room runs another.
/// </param>
/// <param name="OpenedScenarioId">The room's scenario id when the editor opened.</param>
/// <param name="CurrentScenarioId">Reads the room's scenario id now.</param>
/// <param name="CanSaveAs">Whether Save As is enabled: false for a non-mentor.</param>
public sealed record ArrivalGeneratorsSaveAsContext(
    Func<string, Task<ScenarioJsonResultDto>> ScenarioJsonProvider,
    string? OpenedScenarioId,
    Func<string?> CurrentScenarioId,
    bool CanSaveAs
);

/// <summary>
/// The Arrival Generators editor's Save As, apart from the file picker and the write: the scenario-changed check, the fetch
/// of the room's scenario JSON, and the merge of the editor's generators into it. Each step that refuses says why in the
/// editor's status line.
/// </summary>
public static class ArrivalGeneratorsSaveAs
{
    /// <summary>The status line when the room's scenario changed after the editor opened.</summary>
    public const string ScenarioChangedMessage = "Could not save the scenario: the room has loaded another one. Close this window and open it again.";

    /// <summary>The status line when the server returned no JSON and no reason.</summary>
    public const string NoJsonMessage = "Could not save the scenario: the server has no copy of the loaded one.";

    private const string SaveAsFailedPrefix = "Could not save the scenario: ";

    private static readonly ILogger Log = AppLog.CreateLogger(nameof(ArrivalGeneratorsSaveAs));

    private static readonly string[] GeneratorKeys = ["aircraftGenerators", "vfrArrivalGenerators", "overflightGenerators"];

    private static string SaveAsFailed(string reason) => $"{SaveAsFailedPrefix}{reason.TrimEnd('.')}.";

    /// <summary>
    /// Whether the room still runs the scenario the editor opened on. When it does not, the status line says so and Save As
    /// stops before the file picker: the editor's generators belong to the old scenario.
    /// </summary>
    public static bool IsScenarioUnchanged(ArrivalGeneratorsEditorViewModel vm, ArrivalGeneratorsSaveAsContext context)
    {
        if (context.CurrentScenarioId() == context.OpenedScenarioId)
        {
            return true;
        }

        vm.StatusMessage = ScenarioChangedMessage;
        return false;
    }

    /// <summary>
    /// The room's loaded scenario JSON from the server. Null, with the reason in the status line, when the server refuses
    /// (a hub error or a denied reason, each after "Could not save the scenario: ") or returns no JSON. The server is asked for the scenario
    /// the editor opened on, so it refuses when the room's scenario changed after the client's own check.
    /// </summary>
    public static async Task<string?> FetchSourceJsonAsync(ArrivalGeneratorsEditorViewModel vm, ArrivalGeneratorsSaveAsContext context)
    {
        ScenarioJsonResultDto source;
        try
        {
            source = await context.ScenarioJsonProvider(context.OpenedScenarioId ?? string.Empty);
        }
        catch (HubException ex)
        {
            Log.SaveAsRefusedByTheServer(ex);
            vm.StatusMessage = SaveAsFailed(GfsGridFetcher.RefusalReason(ex.Message));
            return null;
        }

        if (source.AccessDeniedReason is { } deniedReason)
        {
            vm.StatusMessage = SaveAsFailed(deniedReason);
            return null;
        }

        if (source.Json is not { Length: > 0 } json)
        {
            vm.StatusMessage = NoJsonMessage;
            return null;
        }

        return json;
    }

    /// <summary>
    /// The file Save As writes: the room's loaded scenario JSON from the server with the editor's generators merged in.
    /// Null, with the reason in the status line, when either step refuses.
    /// </summary>
    public static async Task<string?> BuildSaveJsonAsync(ArrivalGeneratorsEditorViewModel vm, ArrivalGeneratorsSaveAsContext context)
    {
        string? sourceJson = await FetchSourceJsonAsync(vm, context);
        return sourceJson is null ? null : MergeGenerators(vm, sourceJson);
    }

    /// <summary>
    /// The scenario JSON with its three generator arrays replaced by the editor's and every other property kept. Null, with
    /// the reason in the status line, when either side is not a JSON object.
    /// </summary>
    public static string? MergeGenerators(ArrivalGeneratorsEditorViewModel vm, string sourceJson)
    {
        if (JsonNode.Parse(sourceJson) is not JsonObject obj)
        {
            vm.StatusMessage = "Could not save the scenario: the loaded scenario file is damaged.";
            return null;
        }

        // The payload carries every generator kind, but each rides in its own top-level scenario array —
        // aircraftGenerators stays the upstream vNAS shape, the other two are YAAT extensions.
        if (JsonNode.Parse(vm.BuildJson()) is not JsonObject payload)
        {
            vm.StatusMessage = "Could not save the scenario: the generators could not be written.";
            return null;
        }

        foreach (string key in GeneratorKeys)
        {
            obj[key] = payload[key]?.DeepClone();
        }

        return obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

internal static partial class ArrivalGeneratorsSaveAsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Save As refused by the server")]
    internal static partial void SaveAsRefusedByTheServer(this ILogger logger, Exception ex);
}
