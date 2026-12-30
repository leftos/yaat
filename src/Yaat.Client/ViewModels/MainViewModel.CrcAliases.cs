using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// CRC alias support: reads the alias files from the user's CRC installation and runs the subset of CRC
/// dot commands that have a YAAT equivalent. Entirely client-side — nothing here reaches the server.
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// Dot commands YAAT owns. They take precedence over a CRC alias of the same name; the <c>CRC</c>
    /// input prefix reaches the shadowed alias.
    /// </summary>
    private static readonly HashSet<string> BuiltInDotCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ff",
        ".marker",
        ".markers",
        ".nomarkers",
        ".rbl",
        ".norbl",
        ".reloadaliases",
        ".scope",
        ".view",
    };

    private readonly CrcAliasStore _crcAliases = new();

    /// <summary>
    /// The most recent CRC alias load, complete once its terminal line (if any) is in the terminal; tests await it
    /// before clearing or asserting the terminal.
    /// </summary>
    public Task CrcAliasLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Re-reads the alias files, e.g. after the alias directory changes in Settings.</summary>
    public void ReloadCrcAliases() => CrcAliasLoad = LoadCrcAliasesAsync();

    /// <summary>
    /// Reloads the alias table off the UI thread. Called at startup and whenever the ARTCC changes, since
    /// the ARTCC determines which alias file CRC pairs with the personal one.
    /// </summary>
    private async Task LoadCrcAliasesAsync()
    {
        string? overrideDirectory = _preferences.CrcAliasDirectory;
        string artccId = _preferences.ArtccId;
        int ticket = _crcAliases.BeginLoad();

        try
        {
            CrcAliasLoadResult? result = await Task.Run(() => _crcAliases.Load(ticket, overrideDirectory, artccId, BuiltInDotCommands));
            if (result is null || result.AliasCount == 0)
            {
                return;
            }

            string message = $"CRC aliases: {result.AliasCount} loaded from {string.Join(", ", result.FilesLoaded)}";
            if (result.ShadowedByBuiltins.Count > 0)
            {
                message += $" ({result.ShadowedByBuiltins.Count} shadowed by YAAT commands: {string.Join(", ", result.ShadowedByBuiltins)})";
            }

            await Dispatcher.UIThread.InvokeAsync(() => AddSystemEntry(message));
        }
        catch (Exception ex)
        {
            _log.CRCAliasLoadFailed(ex);
        }
    }

    /// <summary>
    /// Expands <paramref name="text" /> against the CRC alias table and runs the result.
    /// </summary>
    /// <returns>False when nothing in the text matched an alias, so the caller can report it as unknown.</returns>
    private bool TryHandleCrcAlias(string text, ICommandTextSink sink)
    {
        if (text.Equals(".reloadaliases", StringComparison.OrdinalIgnoreCase))
        {
            CrcAliasLoad = LoadCrcAliasesAsync();
            sink.ReportStatus("Reloading CRC aliases");
            return true;
        }

        string? verb = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (verb is null || !_crcAliases.Contains(verb))
        {
            return false;
        }

        if (!_crcAliases.TryExpand(text, out string? expanded, out string? expansionError))
        {
            sink.ReportError($"CRC alias {verb}: {expansionError}");
            return true;
        }

        RunCrcAlias(verb, CrcAliasExecutor.Plan(expanded, BuildCrcAliasContext()), sink);
        return true;
    }

    private void RunCrcAlias(string verb, CrcAliasExecution execution, ICommandTextSink sink)
    {
        switch (execution.Action)
        {
            case CrcAliasAction.Echo:
                foreach (string line in execution.EchoLines)
                {
                    AddSystemEntry(line);
                }

                return;
            case CrcAliasAction.ScopeMarkers:
                TryHandleScopeMarkerCommand(execution.CommandText, sink);
                return;
            case CrcAliasAction.OpenUrl:
                UrlLauncher.OpenInBrowser(execution.Url);
                sink.ReportStatus($"Opened {execution.Url}");
                return;
            case CrcAliasAction.Unsupported:
            case CrcAliasAction.Failed:
                sink.ReportError($"CRC alias {verb}: {execution.Message}");
                return;
            default:
                _log.UnhandledCRCAliasActionFor(execution.Action, verb);
                sink.ReportError($"Could not run the CRC alias {verb}: YAAT does not support what it does.");
                return;
        }
    }

    /// <summary>
    /// Flight-plan fields the alias variables resolve against. CRC binds these to whichever track the
    /// controller has selected, and YAAT's terminal already selects an aircraft when you type its callsign.
    /// </summary>
    private CrcAliasContext BuildCrcAliasContext()
    {
        AircraftModel? aircraft = SelectedAircraft;
        return aircraft is null ? CrcAliasContext.None : new CrcAliasContext(aircraft.Departure, aircraft.Destination, aircraft.Route);
    }
}

internal static partial class MainViewModelCrcAliasesLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "CRC alias load failed")]
    internal static partial void CRCAliasLoadFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled CRC alias action {Action} for {Verb}")]
    internal static partial void UnhandledCRCAliasActionFor(this ILogger logger, CrcAliasAction action, string verb);
}
