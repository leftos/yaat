namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The question the route composer asks the user, answered by the window's dialog, so the view model needs no UI to run.
/// </summary>
public interface IRouteComposerPrompts
{
    /// <summary>
    /// Asks what to do with the route's unsaved edits before New or picking another route drops them:
    /// <see cref="RouteComposerPromptText.UnsavedChanges"/>.
    /// </summary>
    /// <param name="routeName">The route's name, trimmed; empty when it has none.</param>
    /// <returns>Save them first, drop them, or keep the route as it is.</returns>
    Task<UnsavedChangesChoice> AskUnsavedRouteChangesAsync(string routeName);
}

/// <summary>The route composer's question texts, as the window's dialog shows them.</summary>
public static class RouteComposerPromptText
{
    /// <summary>
    /// The unsaved-changes question, naming the route, or "this route" when <paramref name="routeName"/> is empty. What Discard
    /// changes loses is worded so that it also holds for a route that was never saved.
    /// </summary>
    /// <param name="routeName">The route's name, trimmed.</param>
    /// <returns>The question.</returns>
    public static string UnsavedChanges(string routeName) =>
        $"Save your changes to {((routeName.Length == 0) ? "this route" : $"the route \"{routeName}\"")} before leaving it? "
        + "Discard changes drops everything since the last save.";
}
