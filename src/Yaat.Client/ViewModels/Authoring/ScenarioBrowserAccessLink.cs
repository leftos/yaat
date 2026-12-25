using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// Re-reads a Scenario Editor browser's ARTCC list when the client connects or reconnects: the hub's list needs a
/// signed-in session, and a sign-in has no event of its own, so the connection's stands in for it. Each read runs on
/// the UI thread.
/// </summary>
public sealed class ScenarioBrowserAccessLink : IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioBrowserAccessLink>();

    private readonly ServerConnection _connection;
    private readonly ScenarioBrowserViewModel _browser;

    /// <summary>Starts following the connection.</summary>
    /// <param name="connection">The server connection.</param>
    /// <param name="browser">The Scenario Editor's browser.</param>
    public ScenarioBrowserAccessLink(ServerConnection connection, ScenarioBrowserViewModel browser)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        _connection.Connected += OnConnected;
        _connection.Reconnected += OnReconnected;
    }

    /// <summary>Stops following the connection.</summary>
    public void Dispose()
    {
        _connection.Connected -= OnConnected;
        _connection.Reconnected -= OnReconnected;
    }

    private void OnConnected() => PostReload();

    private void OnReconnected(string? _) => PostReload();

    private void PostReload() => Dispatcher.UIThread.Post(() => Observe(_browser.ReloadArtccsAsync()));

    // The read's failure is logged, never left unobserved.
    private static void Observe(Task reload) =>
        reload.ContinueWith(
            LogFault,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

    private static void LogFault(Task faulted)
    {
        if (Log.IsEnabled(LogLevel.Warning))
        {
            Log.ReReadingTheEditableARTCCsAfter(faulted.Exception?.GetBaseException());
        }
    }
}

internal static partial class ScenarioBrowserAccessLinkLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Re-reading the editable ARTCCs after connecting failed")]
    internal static partial void ReReadingTheEditableARTCCsAfter(this ILogger logger, Exception? ex);
}
