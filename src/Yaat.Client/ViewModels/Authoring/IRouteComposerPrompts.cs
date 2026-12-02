namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The question the route composer asks the user, answered by the window's dialog, so the view model needs no UI to run.
/// </summary>
public interface IRouteComposerPrompts
{
    /// <summary>
    /// Asks what to do with the route's unsaved edits before New or picking another route drops them:
    /// <c>The route "{name}" has unsaved changes.</c>, or <c>This route has unsaved changes.</c> when it has no name.
    /// </summary>
    /// <param name="routeName">The route's name, trimmed; empty when it has none.</param>
    /// <returns>Save them first, drop them, or keep the route as it is.</returns>
    Task<UnsavedChangesChoice> AskUnsavedRouteChangesAsync(string routeName);
}

/// <summary>The route composer's question texts, as the window's dialog shows them.</summary>
public static class RouteComposerPromptText
{
    /// <summary>
    /// The unsaved-changes question: <c>The route "{name}" has unsaved changes.</c>, or
    /// <c>This route has unsaved changes.</c> when <paramref name="routeName"/> is empty.
    /// </summary>
    /// <param name="routeName">The route's name, trimmed.</param>
    /// <returns>The question.</returns>
    public static string UnsavedChanges(string routeName) =>
        (routeName.Length == 0) ? "This route has unsaved changes." : $"The route \"{routeName}\" has unsaved changes.";
}
