// Derived from Zafiro.Avalonia.Mcp (https://github.com/SuperJMN/Zafiro.Avalonia.Mcp), MIT License,
// Copyright (c) 2026 José Manuel Nieto. Modified for YAAT.

using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Yaat.Client.Automation.Transport;
using Yaat.Client.Automation.Tree;
using Yaat.Client.Logging;

namespace Yaat.Client.Automation;

/// <summary>
/// The in-process automation endpoint: a named pipe speaking line-delimited JSON requests, found through a discovery
/// file. <see cref="Start"/> opens the pipe and writes the file; <see cref="Dispose"/> closes the pipe and deletes it.
/// </summary>
/// <param name="pipeName">The pipe's name, unique per process.</param>
/// <param name="discoveryDirectory">The directory the discovery file <c>&lt;pid&gt;.json</c> is written to.</param>
/// <param name="sources">Where the windows, simulation state and app tools are read, and the clock the wait timeouts run on.</param>
public sealed class AutomationHost(string pipeName, string discoveryDirectory, AutomationSources sources) : IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger("AutomationHost");
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AutomationDispatcher _dispatcher = new(
        new NodeRegistry(sources.Roots),
        sources.State,
        sources.Tools,
        sources.Time,
        sources.ClientOrigin
    );
    private readonly NamedPipeTransport _transport = new(pipeName);
    private readonly DiscoveryFile _discoveryFile = new(discoveryDirectory, pipeName);
    private int _disposed;

    /// <summary>The path of this process's discovery file.</summary>
    public string DiscoveryFilePath => _discoveryFile.FilePath;

    /// <summary>
    /// Raised once a request is cancelled because its client disconnected, on the thread that saw the connection end. The
    /// request's token is already cancelled when it fires.
    /// </summary>
    internal event Action? RequestCancelledByDisconnect;

    public void Start()
    {
        _transport.Start(HandleConnection);
        _discoveryFile.Write();
        Log.AutomationHostListeningOnPipeDiscovery(pipeName, _discoveryFile.FilePath);
    }

    private async Task HandleConnection(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: -1, leaveOpen: true);
        var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: -1, leaveOpen: true) { AutoFlush = true };
        await using ConfiguredAsyncDisposable writerScope = writer.ConfigureAwait(false);

        Task<string?> nextLine = reader.ReadLineAsync(ct).AsTask();
        while (await nextLine.ConfigureAwait(false) is { } line)
        {
            // Read ahead while the request runs, so the end of the stream (the client has gone) cancels it.
            nextLine = reader.ReadLineAsync(ct).AsTask();
            string? response = await DispatchWhileConnected(line, nextLine, ct).ConfigureAwait(false);
            if (response is null)
            {
                break;
            }

            await writer.WriteLineAsync(response.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Dispatches <paramref name="line"/> with a token cancelled on host shutdown (<paramref name="ct"/>) or when
    /// <paramref name="nextLine"/> shows the client has disconnected; null when the client disconnected mid-request.
    /// </summary>
    private async Task<string?> DispatchWhileConnected(string line, Task<string?> nextLine, CancellationToken ct)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<string> dispatch = _dispatcher.Dispatch(line, request.Token);
        Task finished = await Task.WhenAny((Task)dispatch, nextLine).ConfigureAwait(false);
        if ((finished == nextLine) && IsDisconnect(nextLine))
        {
            await request.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            return await dispatch.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.AutomationRequestCancelledOnPipeThe(pipeName);
            RequestCancelledByDisconnect?.Invoke();
            return null;
        }
    }

    /// <summary>A finished read-ahead that is the end of the stream or a broken pipe, rather than the client's next request.</summary>
    private static bool IsDisconnect(Task<string?> nextLine) =>
        (nextLine.Exception is not null) || (nextLine.IsCompletedSuccessfully && (nextLine.Result is null));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _transport.Dispose();
        _discoveryFile.Dispose();
        Log.AutomationHostOnPipeStopped(pipeName);
    }
}

internal static partial class AutomationHostLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Automation host listening on pipe {PipeName}; discovery file {DiscoveryFile}")]
    internal static partial void AutomationHostListeningOnPipeDiscovery(this ILogger logger, string pipeName, string discoveryFile);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Automation request cancelled on pipe {PipeName}: the client disconnected")]
    internal static partial void AutomationRequestCancelledOnPipeThe(this ILogger logger, string pipeName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Automation host on pipe {PipeName} stopped")]
    internal static partial void AutomationHostOnPipeStopped(this ILogger logger, string pipeName);
}
