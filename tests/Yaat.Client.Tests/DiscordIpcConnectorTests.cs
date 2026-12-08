using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Client.Services.Discord;

namespace Yaat.Client.Tests;

/// <summary>
/// Pins the connector's log-once rule: a client without Discord sweeps the ten endpoints forever, so
/// the summary goes out once per absence and again only after a connection has succeeded in between.
/// </summary>
public class DiscordIpcConnectorTests
{
    private const string AbsentMessage = "Discord is not running";

    [Fact]
    public async Task DiscordAbsent_IsLoggedOncePerAbsence()
    {
        var log = new CapturingLogger();
        bool running = false;
        var connector = new DiscordIpcConnector(log, (index, _) => Task.FromResult<Stream?>((running && (index == 0)) ? new MemoryStream() : null));

        Assert.Null(await connector.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Null(await connector.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, AbsenceLines(log));

        running = true;
        using Stream? connected = await connector.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(connected);
        Assert.Contains(log.Entries, entry => (entry.Level == LogLevel.Debug) && entry.Message.Contains("Connected to Discord IPC endpoint"));
        Assert.Equal(1, AbsenceLines(log));

        running = false;
        Assert.Null(await connector.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Null(await connector.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, AbsenceLines(log));
    }

    private static int AbsenceLines(CapturingLogger log) =>
        log.Entries.Count(entry => (entry.Level == LogLevel.Debug) && entry.Message.Contains(AbsentMessage));
}
