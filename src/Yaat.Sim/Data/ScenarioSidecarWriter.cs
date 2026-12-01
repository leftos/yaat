using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Data;

/// <summary>What a scenario sidecar write, resolve or single-file read found.</summary>
public enum ScenarioSidecarWriteStatus
{
    /// <summary>The sidecar file was written.</summary>
    Written,

    /// <summary>The folder is not a YAAT source checkout; nothing was written.</summary>
    NotACheckout,

    /// <summary>The scenario's ARTCC or id is blank; nothing was written.</summary>
    UnknownScenario,

    /// <summary>
    /// The file already holds the content, or there is no file and nothing to write; nothing was written. For
    /// <see cref="ScenarioSidecarWriter.Resolve"/> and <see cref="ScenarioSidecarLoader.ReadOne"/>: the path resolved (and the
    /// file, if any, was read).
    /// </summary>
    Unchanged,

    /// <summary>The existing file does not parse, or spells an owned key in another case; it was left untouched.</summary>
    UnreadableSidecar,

    /// <summary>Reading or writing the file failed.</summary>
    Failed,

    /// <summary>The sidecar changed on disk since the caller read it; it was left untouched.</summary>
    ChangedOnDisk,
}

/// <summary>The outcome of a scenario sidecar write.</summary>
/// <param name="Status">What the write did.</param>
/// <param name="FilePath">The sidecar file, or null when the refusal came before one was chosen.</param>
/// <param name="Message">What to tell the user; empty when there is nothing to say.</param>
/// <param name="Stamp">
/// The file's stamp after the call (<see cref="ScenarioFileStamp"/>): the written text's, else the file's as it is, or
/// <see cref="ScenarioFileStamp.Absent"/> when there is no file. Absent is also given when the file on a
/// <see cref="ScenarioSidecarWriteStatus.Failed"/> or <see cref="ScenarioSidecarWriteStatus.ChangedOnDisk"/> result could
/// not be read.
/// </param>
public sealed record ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus Status, string? FilePath, string Message, string Stamp)
{
    /// <summary>Gets whether the file was written.</summary>
    public bool Written => Status == ScenarioSidecarWriteStatus.Written;
}

/// <summary>The scenario whose sidecar is read or written, in a YAAT source checkout.</summary>
/// <param name="CheckoutFolder">The YAAT source checkout's root.</param>
/// <param name="ArtccId">The scenario's ARTCC.</param>
/// <param name="ScenarioId">The scenario's id, the sidecar's file name without its extension.</param>
public sealed record ScenarioSidecarTarget(string? CheckoutFolder, string? ArtccId, string? ScenarioId);

/// <summary>Where a scenario's sidecar is, or why it has no place.</summary>
/// <param name="Status">
/// <see cref="ScenarioSidecarWriteStatus.Unchanged"/> when the path was resolved; else
/// <see cref="ScenarioSidecarWriteStatus.NotACheckout"/>, <see cref="ScenarioSidecarWriteStatus.UnknownScenario"/> or
/// <see cref="ScenarioSidecarWriteStatus.Failed"/>.
/// </param>
/// <param name="Path">The sidecar file, existing or not; null when it could not be resolved.</param>
public sealed record ScenarioSidecarResolve(ScenarioSidecarWriteStatus Status, string? Path);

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
    /// <param name="target">The checkout and the scenario whose sidecar is written.</param>
    /// <param name="content">
    /// The parts to write; a null part keeps the file's key for it exactly as it is, present or absent. Its
    /// <see cref="ScenarioSidecar.SourcePath"/> is ignored.
    /// </param>
    /// <param name="removeKeys">The owned keys to remove from the file (such as <c>activeRunways</c>); their parts must be null.</param>
    /// <param name="expectedStamp">
    /// The file's stamp when the caller last read or wrote it (<see cref="ScenarioFileStamp"/>), or
    /// <see cref="ScenarioFileStamp.Absent"/> when there was no file; a file that no longer has it is refused as
    /// <see cref="ScenarioSidecarWriteStatus.ChangedOnDisk"/> before anything is written.
    /// </param>
    /// <returns>
    /// The outcome with the file's stamp after the call; nothing is written unless it is
    /// <see cref="ScenarioSidecarWriteStatus.Written"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="removeKeys"/> names a key the writer does not own, or one whose part <paramref name="content"/> sets.
    /// </exception>
    public static ScenarioSidecarWriteResult Write(
        ScenarioSidecarTarget target,
        ScenarioSidecar content,
        IReadOnlyCollection<string> removeKeys,
        string expectedStamp
    )
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(removeKeys);
        ArgumentNullException.ThrowIfNull(expectedStamp);
        CheckRemovals(content, removeKeys);
        (ScenarioSidecarResolve resolved, string message, string relative) = ResolveIn(target);
        if (resolved.Path is not { } path)
        {
            return new ScenarioSidecarWriteResult(resolved.Status, null, message, ScenarioFileStamp.Absent);
        }

        try
        {
            return File.Exists(path)
                ? EditExisting(path, relative, content, removeKeys, expectedStamp)
                : CreateNew(path, relative, content, expectedStamp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path, ex);
        }
    }

    /// <summary>
    /// Resolves where a scenario's sidecar is, the path <see cref="Write"/> writes: the existing file in the ARTCC's
    /// Scenarios folder whose name is the scenario's id (matched as the loader matches it), else the new file's path.
    /// </summary>
    /// <param name="target">The checkout and the scenario.</param>
    /// <returns>The path with <see cref="ScenarioSidecarWriteStatus.Unchanged"/>, or the refusal with no path.</returns>
    public static ScenarioSidecarResolve Resolve(ScenarioSidecarTarget target) => ResolveIn(target).Resolved;

    // The resolve, with the refusal's message and the path relative to the validated checkout root ("" with no path).
    private static (ScenarioSidecarResolve Resolved, string Message, string Relative) ResolveIn(ScenarioSidecarTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        string? root = target.CheckoutFolder?.Trim();
        if ((YaatCheckout.Validate(root).ArtccsFolder is not { } artccs) || (root is null))
        {
            return (new ScenarioSidecarResolve(ScenarioSidecarWriteStatus.NotACheckout, null), NotACheckoutMessage, "");
        }

        if (!IsPlainName(target.ArtccId) || !IsPlainName(target.ScenarioId))
        {
            return (new ScenarioSidecarResolve(ScenarioSidecarWriteStatus.UnknownScenario, null), UnknownScenarioMessage, "");
        }

        try
        {
            string path = TargetPath(artccs, target.ArtccId, target.ScenarioId);
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            return (new ScenarioSidecarResolve(ScenarioSidecarWriteStatus.Unchanged, path), "", relative);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Resolving the scenario sidecar under {Root} failed", root);
            }

            return (new ScenarioSidecarResolve(ScenarioSidecarWriteStatus.Failed, null), $"Writing {root} failed: {ex.Message}", "");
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

    // A new file is created only where none exists: one that appeared since the caller looked is not overwritten.
    internal static ScenarioSidecarWriteResult CreateNew(string path, string relative, ScenarioSidecar content, string expectedStamp)
    {
        if (expectedStamp != ScenarioFileStamp.Absent)
        {
            return ChangedOnDisk(path, relative, ScenarioFileStamp.Absent);
        }

        List<string> entries = [.. Values(content, "\n").Where(v => v.Value is not null).Select(v => $"  \"{v.Key}\": {v.Value}")];
        if (entries.Count == 0)
        {
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Unchanged, path, "", ScenarioFileStamp.Absent);
        }

        string text = "{\n" + string.Join(",\n", entries) + "\n}\n";
        return StoreFiles.TryCreateAtomically(path, text)
            ? new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Written, path, "", ScenarioFileStamp.Of(text))
            : ChangedOnDisk(path, relative, StampOrAbsent(path));
    }

    private static ScenarioSidecarWriteResult ChangedOnDisk(string path, string relative, string stamp) =>
        new(ScenarioSidecarWriteStatus.ChangedOnDisk, path, $"{relative} changed on disk since it was read; it was left untouched.", stamp);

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
            "activeRunways" => content.ActiveRunwayTokens is not null,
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
        IReadOnlyCollection<string> removeKeys,
        string expectedStamp
    )
    {
        string text = File.ReadAllText(path);
        string stamp = ScenarioFileStamp.Of(text);
        if (stamp != expectedStamp)
        {
            return ChangedOnDisk(path, relative, stamp);
        }

        string? refusal = ParseForEdit(text, relative, out SidecarJsonText? parsed);
        if ((refusal is not null) || (parsed is null))
        {
            string refused = $"{refusal ?? relative + " could not be read"}; it was left untouched.";
            return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.UnreadableSidecar, path, refused, stamp);
        }

        List<(string Key, string? Value)> values =
        [
            .. Values(content, parsed.NewLine).Where(v => v.Value is not null),
            .. removeKeys.Distinct(StringComparer.Ordinal).Select(key => (key, (string?)null)),
        ];
        string updated = parsed.WithValues(values);
        return updated == text ? new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Unchanged, path, "", stamp) : Save(path, updated);
    }

    /// <summary>
    /// Why <see cref="Write"/> would refuse to edit a sidecar file holding <paramref name="text"/> (it does not parse, holds a
    /// duplicate key, or spells an owned key in another case); null when it would edit it.
    /// </summary>
    /// <param name="text">The sidecar file's text.</param>
    /// <param name="name">The file as the reason names it.</param>
    /// <returns>The reason, or null.</returns>
    internal static string? RefusalOf(string text, string name) => ParseForEdit(text, name, out _);

    /// <summary>The message <see cref="Write"/> gives when the target has no sidecar path; empty when it has one.</summary>
    /// <param name="target">The checkout and the scenario.</param>
    /// <returns>The resolve's own reason.</returns>
    internal static string ResolveMessage(ScenarioSidecarTarget target) => ResolveIn(target).Message;

    // The file's text parsed for an edit, or why it may not be edited.
    private static string? ParseForEdit(string text, string name, out SidecarJsonText? parsed)
    {
        parsed = null;
        try
        {
            parsed = SidecarJsonText.Parse(text, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return $"{name} is not valid JSON ({ex.Message})";
        }

        return MisspelledOwnedKey(parsed) is { } misspelled ? $"{name} spells {misspelled.Key} where the editor writes {misspelled.Owned}" : null;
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
            (OwnedKeys[0], Format(content.ActiveRunwayTokens, newLine)),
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
            StoreFiles.WriteAtomically(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(path, ex);
        }

        return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Written, path, "", ScenarioFileStamp.Of(text));
    }

    private static ScenarioSidecarWriteResult Failure(string? path, Exception ex)
    {
        if (Log.IsEnabled(LogLevel.Warning))
        {
            Log.LogWarning(ex, "Writing the scenario sidecar {Path} failed", path);
        }

        return new ScenarioSidecarWriteResult(ScenarioSidecarWriteStatus.Failed, path, $"Writing {path} failed: {ex.Message}", StampOrAbsent(path));
    }

    // The file's stamp, or Absent when there is none or it cannot be read: a failure must not throw from its report.
    private static string StampOrAbsent(string? path)
    {
        try
        {
            return string.IsNullOrEmpty(path) ? ScenarioFileStamp.Absent : ScenarioFileStamp.OfFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Log.IsEnabled(LogLevel.Warning))
            {
                Log.LogWarning(ex, "Reading the scenario sidecar {Path} for its stamp failed", path);
            }

            return ScenarioFileStamp.Absent;
        }
    }
}
