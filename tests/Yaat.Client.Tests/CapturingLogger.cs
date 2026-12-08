using Microsoft.Extensions.Logging;

namespace Yaat.Client.Tests;

/// <summary>
/// An <see cref="ILogger"/> that records every entry it is handed, so a test can assert on what the
/// Discord service or connector logged. Lock-protected because either may log from a thread other
/// than the one reading the entries.
/// </summary>
internal sealed class CapturingLogger : ILogger
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    /// <summary>Every entry recorded so far, oldest first.</summary>
    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>The formatted message of every entry logged at <paramref name="level"/>, oldest first.</summary>
    public IReadOnlyList<string> Messages(LogLevel level) => [.. Entries.Where(entry => entry.Level == level).Select(entry => entry.Message)];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        lock (_gate)
        {
            _entries.Add((logLevel, message));
        }
    }
}
