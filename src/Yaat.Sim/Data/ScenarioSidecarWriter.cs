using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data;

/// <summary>What <see cref="ScenarioSidecarWriter.Write"/> did.</summary>
public enum ScenarioSidecarWriteStatus
{
    /// <summary>The sidecar file was written.</summary>
    Written,

    /// <summary>The folder is not a YAAT source checkout; nothing was written.</summary>
    NotACheckout,

    /// <summary>The scenario's ARTCC or id is blank; nothing was written.</summary>
    UnknownScenario,

    /// <summary>The file already holds the content, or there is no file and nothing to write; nothing was written.</summary>
    Unchanged,

    /// <summary>The existing file does not parse, or spells an owned key in another case; it was left untouched.</summary>
    UnreadableSidecar,

    /// <summary>Reading or writing the file failed.</summary>
    Failed,
}

/// <summary>The outcome of a scenario sidecar write.</summary>
/// <param name="Status">What the write did.</param>
/// <param name="FilePath">The sidecar file, or null when the refusal came before one was chosen.</param>
/// <param name="Message">What to tell the user; empty when there is nothing to say.</param>
public sealed record ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus Status, string? FilePath, string Message)
{
    /// <summary>Gets whether the file was written.</summary>
    public bool Written => Status == ScenarioSidecarWriteStatus.Written;
}

/// <summary>
/// Writes a scenario's sidecar (<c>ARTCCs/{ARTCC}/Scenarios/{scenarioId}.json</c>) in a YAAT source checkout. It owns the
/// keys <see cref="ScenarioSidecarLoader"/> reads: a part the content carries writes its key, a null part leaves its key as
/// the file has it, a key named for removal goes, and every other key keeps its bytes and its place. An emptied sidecar
/// stays as an empty object; it is never deleted. An ARTCC or scenario id that could name a path outside the ARTCC's
/// Scenarios folder is refused.
/// </summary>
public static class ScenarioSidecarWriter
{
    /// <summary>The refusal for a folder that is not a YAAT source checkout.</summary>
    public const string NotACheckoutMessage =
        "Writing the scenario sidecar needs a YAAT source checkout. Choose one under Settings > Sidecar checkout folder.";

    private const string UnknownScenarioMessage = "Writing the scenario sidecar needs the scenario's ARTCC and id.";

    private const string ScenariosFolder = "Scenarios";

    private static readonly string[] OwnedKeys =
    [
        "activeRunways",
        "studentLowestPosition",
        "liveSession",
        "vfrArrivalGenerators",
        "overflightGenerators",
        "aircraftGeneratorsEnabled",
        "aircraft",
    ];

    private static readonly char[] PathChars = [.. Path.GetInvalidFileNameChars(), '/', '\\'];

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioSidecarWriter");

    private static readonly JsonSerializerOptions ValueOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes <paramref name="content"/> into the scenario's sidecar in the checkout.</summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="artccId">The scenario's ARTCC.</param>
    /// <param name="scenarioId">The scenario's id, the sidecar's file name without its extension.</param>
    /// <param name="content">
    /// The parts to write; a null part keeps the file's key for it exactly as it is, present or absent. Its
    /// <see cref="ScenarioSidecar.SourcePath"/> is ignored.
    /// </param>
    /// <param name="removeKeys">The owned keys to remove from the file (such as <c>activeRunways</c>); their parts must be null.</param>
    /// <returns>The outcome; nothing is written unless it is <see cref="ScenarioSidecarWriteStatus.Written"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="removeKeys"/> names a key the writer does not own, or one whose part <paramref name="content"/> sets.
    /// </exception>
    public static ScenarioSidecarWriteResult Write(
        string? checkoutFolder,
        string? artccId,
        string? scenarioId,
        ScenarioSidecar content,
        IReadOnlyCollection<string> removeKeys
    )
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(removeKeys);
        CheckRemovals(content, removeKeys);
        string? root = checkoutFolder?.Trim();
        if ((YaatCheckout.Validate(root).ArtccsFolder is not { } artccs) || (root is null))
        {
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.NotACheckout, null, NotACheckoutMessage);
        }

        if (!IsPlainName(artccId) || !IsPlainName(scenarioId))
        {
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.UnknownScenario, null, UnknownScenarioMessage);
        }

        string? path = null;
        try
        {
            path = TargetPath(artccs, artccId, scenarioId);
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            return File.Exists(path) ? EditExisting(path, relative, content, removeKeys) : CreateNew(path, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path ?? root, ex);
        }
    }

    // The existing sidecar whose file name is the scenario's id (matched as the loader matches it), else the new file's path.
    private static string TargetPath(string artccs, string artccId, string scenarioId)
    {
        string artcc = artccId.Trim();
        string artccFolder =
            Directory.EnumerateDirectories(artccs).FirstOrDefault(dir => Path.GetFileName(dir).Equals(artcc, StringComparison.OrdinalIgnoreCase))
            ?? Path.Combine(artccs, artcc.ToUpperInvariant());
        string scenarios = Path.Combine(artccFolder, ScenariosFolder);
        string id = ScenarioIdentity.Normalize(scenarioId);
        string? existing = Directory.Exists(scenarios)
            ? Directory
                .GetFiles(scenarios, "*.json")
                .Order(StringComparer.Ordinal)
                .FirstOrDefault(file => ScenarioIdentity.Normalize(Path.GetFileNameWithoutExtension(file)) == id)
            : null;
        return existing ?? Path.Combine(scenarios, scenarioId.Trim() + ".json");
    }

    private static ScenarioSidecarWriteResult CreateNew(string path, ScenarioSidecar content)
    {
        List<string> entries = [.. Values(content, "\n").Where(v => v.Value is not null).Select(v => $"  \"{v.Key}\": {v.Value}")];
        if (entries.Count == 0)
        {
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Unchanged, path, "");
        }

        return Save(path, "{\n" + string.Join(",\n", entries) + "\n}\n");
    }

    // A removal must name an owned key whose part the content leaves null.
    private static void CheckRemovals(ScenarioSidecar content, IReadOnlyCollection<string> removeKeys)
    {
        foreach (string key in removeKeys)
        {
            if (!OwnedKeys.Contains(key, StringComparer.Ordinal))
            {
                throw new ArgumentException($"{key} is not a key the scenario sidecar writer owns.", nameof(removeKeys));
            }

            if (IsSet(content, key))
            {
                throw new ArgumentException($"{key} is named for removal but its part is set.", nameof(removeKeys));
            }
        }
    }

    // Whether the content carries the owned key's part.
    private static bool IsSet(ScenarioSidecar content, string key) =>
        key switch
        {
            "activeRunways" => content.ActiveRunways is not null,
            "studentLowestPosition" => content.StudentLowestPosition is not null,
            "liveSession" => content.LiveSession is not null,
            "vfrArrivalGenerators" => content.VfrArrivalGenerators is not null,
            "overflightGenerators" => content.OverflightGenerators is not null,
            "aircraftGeneratorsEnabled" => content.AircraftGeneratorsEnabled is not null,
            "aircraft" => content.Aircraft is not null,
            _ => false,
        };

    // A non-blank id that names one file or folder: no path separator, no character a file name cannot hold, not "." and no "..".
    private static bool IsPlainName([NotNullWhen(true)] string? id) =>
        (!string.IsNullOrWhiteSpace(id)) && (id.Trim() != ".") && (!id.Contains("..", StringComparison.Ordinal)) && (id.IndexOfAny(PathChars) < 0);

    private static ScenarioSidecarWriteResult EditExisting(
        string path,
        string relative,
        ScenarioSidecar content,
        IReadOnlyCollection<string> removeKeys
    )
    {
        string text = File.ReadAllText(path);
        SidecarJsonText parsed;
        try
        {
            parsed = SidecarJsonText.Parse(text, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            string unreadable = $"{relative} is not valid JSON ({ex.Message}); it was left untouched.";
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.UnreadableSidecar, path, unreadable);
        }

        if (MisspelledOwnedKey(parsed) is { } misspelled)
        {
            string refused = $"{relative} spells {misspelled.Key} where the editor writes {misspelled.Owned}; it was left untouched.";
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.UnreadableSidecar, path, refused);
        }

        List<(string Key, string? Value)> values =
        [
            .. Values(content, parsed.NewLine).Where(v => v.Value is not null),
            .. removeKeys.Distinct(StringComparer.Ordinal).Select(key => (key, (string?)null)),
        ];
        string updated = parsed.WithValues(values);
        return updated == text ? new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Unchanged, path, "") : Save(path, updated);
    }

    // A top-level key equal to an owned key but for its case: the loader would read it, and a write would add the owned twin.
    private static (string Key, string Owned)? MisspelledOwnedKey(SidecarJsonText parsed)
    {
        foreach (string key in parsed.Keys)
        {
            if (OwnedKeys.FirstOrDefault(owned => owned.Equals(key, StringComparison.OrdinalIgnoreCase) && (owned != key)) is { } owned)
            {
                return (key, owned);
            }
        }

        return null;
    }

    // Every owned key in write order, each with its value as a top-level value of a 2-space-indented file, or null when
    // the content does not carry that part.
    private static List<(string Key, string? Value)> Values(ScenarioSidecar content, string newLine) =>
        [
            (OwnedKeys[0], Format(content.ActiveRunways is { } runways ? ActiveRunwayListParser.ToTokenLists(runways) : null, newLine)),
            (OwnedKeys[1], Format(content.StudentLowestPosition is { } level ? AtcPositionLevels.Code(level) : null, newLine)),
            (OwnedKeys[2], Format(content.LiveSession, newLine)),
            (OwnedKeys[3], Format(content.VfrArrivalGenerators, newLine)),
            (OwnedKeys[4], Format(content.OverflightGenerators, newLine)),
            (OwnedKeys[5], Format(content.AircraftGeneratorsEnabled, newLine)),
            (OwnedKeys[6], Format(content.Aircraft, newLine)),
        ];

    private static string? Format(object? value, string newLine) =>
        value is null ? null : JsonSerializer.Serialize(value, value.GetType(), ValueOptions).Replace("\n", newLine + "  ", StringComparison.Ordinal);

    private static ScenarioSidecarWriteResult Save(string path, string text)
    {
        try
        {
            AtomicTextFile.WriteAllText(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path, ex);
        }

        return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Written, path, "");
    }

    private static ScenarioSidecarWriteResult Failure(string? path, Exception ex)
    {
        if (Log.IsEnabled(LogLevel.Warning))
        {
            Log.LogWarning(ex, "Writing the scenario sidecar {Path} failed", path);
        }

        return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Failed, path, $"Writing {path} failed: {ex.Message}");
    }
}
