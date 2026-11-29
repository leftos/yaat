using Yaat.Sim.Authoring.AirportMap;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The questions the Airport Editor asks the user, answered by the window's dialogs and pickers, so the view model
/// needs no UI to run.
/// </summary>
public interface IAirportEditorPrompts
{
    /// <summary>Asks for the airport whose vNAS map to open from the cache.</summary>
    /// <returns>The airport's FAA or ICAO id, or null when the user cancelled.</returns>
    Task<string?> AskAirportIdAsync();

    /// <summary>Asks for the airport-map file to open (<c>.geojson</c> or <c>.json</c>).</summary>
    /// <returns>The file's path, or null when the user cancelled.</returns>
    Task<string?> PickMapFileAsync();

    /// <summary>Asks for the folder whose combined <c>.geojson</c> to open.</summary>
    /// <returns>The folder's path, or null when the user cancelled.</returns>
    Task<string?> PickMapFolderAsync();

    /// <summary>Asks where Export GeoJSON writes the map, in a save picker.</summary>
    /// <param name="suggestedPath">The path the picker opens prefilled with: a file name, with its folder when there is one.</param>
    /// <returns>The file's path, or null when the user cancelled.</returns>
    Task<string?> PickExportFileAsync(string suggestedPath);

    /// <summary>
    /// Asks before an export overwrites a file whose text holds comment lines, which the export will not keep:
    /// "{file name} has {n} comment lines (such as {first}) that the export will not keep."
    /// </summary>
    /// <param name="fileName">The destination file's name.</param>
    /// <param name="comments">The destination's comment lines, read from it at export time.</param>
    /// <returns>Overwrite it, pick another file, or export nothing.</returns>
    Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments);

    /// <summary>
    /// Asks what to do with unsaved edits before the window closes or another map opens over them:
    /// "Export your changes to {name} before closing?"
    /// </summary>
    /// <param name="mapName">The open map's name: its file's name, else its airport, else where it came from.</param>
    /// <returns>Export them first, drop them, or keep the map open with them and stop.</returns>
    Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName);

    /// <summary>
    /// Asks what to do with movement-area marks and gate areas Write sidecar has not written, before the window closes or
    /// another map opens: "Sidecar changes not written".
    /// </summary>
    /// <param name="airportName">The open map's airport, else its name.</param>
    /// <param name="closing">True when the window is closing; false when another map is about to open.</param>
    /// <returns>Write them first, drop them, or keep them and stop.</returns>
    Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing);
}

/// <summary>The answer to <see cref="IAirportEditorPrompts.AskUnsavedSidecarAsync"/>.</summary>
public enum UnsavedSidecarChoice
{
    /// <summary>Write sidecar, then go on once it wrote the marks and gate areas (Write and close).</summary>
    Write,

    /// <summary>Drop the marks and gate-area edits and go on.</summary>
    Discard,

    /// <summary>Keep the marks and gate-area edits; do not go on.</summary>
    Cancel,
}

/// <summary>The answer to <see cref="IAirportEditorPrompts.AskOverwriteCommentsAsync"/>.</summary>
public enum MapOverwriteChoice
{
    /// <summary>Overwrite the file, losing its comments.</summary>
    Overwrite,

    /// <summary>Pick another file; the commented one is left as it is.</summary>
    SaveElsewhere,

    /// <summary>Export nothing.</summary>
    Cancel,
}

/// <summary>The answer to <see cref="IAirportEditorPrompts.AskUnsavedMapChangesAsync"/>.</summary>
public enum UnsavedMapChoice
{
    /// <summary>Export the map, then go on once the export wrote it.</summary>
    Export,

    /// <summary>Drop the edits and go on.</summary>
    Discard,

    /// <summary>Keep the map open with its edits; do not go on.</summary>
    Cancel,
}

/// <summary>The Airport Editor's question texts, as the window's dialogs show them.</summary>
public static class AirportEditorPromptText
{
    /// <summary>The comment warning: <c>{file name} has {n} comment lines (such as {first}) that the export will not keep.</c></summary>
    /// <param name="fileName">The destination file's name.</param>
    /// <param name="comments">Its comment lines.</param>
    /// <returns>The question.</returns>
    public static string CommentLoss(string fileName, MapCommentLines comments)
    {
        string lines = comments.Count == 1 ? "comment line" : "comment lines";
        string example = comments.First is { Length: > 0 } first ? $" (such as {first})" : "";
        return $"{fileName} has {comments.Count} {lines}{example} that the export will not keep.";
    }

    /// <summary>The unsaved-changes question: <c>Export your changes to {name} before closing?</c></summary>
    /// <param name="mapName">The open map's name.</param>
    /// <returns>The question.</returns>
    public static string UnsavedChanges(string mapName) => $"Export your changes to {mapName} before closing?";

    /// <summary>The unwritten marks and gate areas question: <c>Sidecar changes not written</c>, naming the airport.</summary>
    /// <param name="airportName">The open map's airport.</param>
    /// <returns>The question.</returns>
    public static string UnsavedSidecar(string airportName) =>
        $"Sidecar changes not written: the movement-area marks and gate areas for {airportName} are kept only in this editor.";

    /// <summary>Write sidecar's success line, naming the file and the precompute check due before a commit.</summary>
    /// <param name="file">The written sidecar, relative to the checkout.</param>
    /// <returns>The status line.</returns>
    public static string SidecarWritten(string file) =>
        $"Wrote {file}. Run the precompute check before committing: dotnet run -c Release --project tools/Yaat.PrecomputeCache -- --check.";
}
