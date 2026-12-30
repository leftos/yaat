using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Which ends of a connection attempt <c>--autoconnect</c> may retry, as <see cref="ConnectAttempt.CanRetry"/> says: a
/// loopback stub plays the server up to its hub, which it does not have.
/// </summary>
public sealed class ConnectAttemptTests
{
    private const string AnyVersion = "0.0.1";
    private const string NoVersionIsNewEnough = "9999.0.0";

    [AvaloniaFact]
    public async Task AServerWithoutAHub_FailsAnAttemptThatMayBeRetried()
    {
        using var server = new StubServer(AnyVersion);

        ConnectAttempt attempt = await ConnectAsync(server.Url, CancellationToken.None);

        Assert.NotNull(attempt.Error);
        Assert.True(attempt.CanRetry);
    }

    [AvaloniaFact]
    public async Task AnOldClient_IsRefusedForGood()
    {
        using var server = new StubServer(NoVersionIsNewEnough);

        ConnectAttempt attempt = await ConnectAsync(server.Url, CancellationToken.None);

        Assert.Contains(NoVersionIsNewEnough, attempt.Error, StringComparison.Ordinal);
        Assert.False(attempt.CanRetry);
    }

    [AvaloniaFact]
    public async Task ACancelledAttempt_IsNotRetried()
    {
        using var server = new StubServer(AnyVersion);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        ConnectAttempt attempt = await ConnectAsync(server.Url, cancelled.Token);

        Assert.NotNull(attempt.Error);
        Assert.False(attempt.CanRetry);
    }

    private static async Task<ConnectAttempt> ConnectAsync(string url, CancellationToken ct)
    {
        var viewModel = new MainViewModel(new FakeFilePickerService());
        Task<ConnectAttempt> attempt = viewModel.AttemptConnectAsync(url, ct);
        await HangGuard.AwaitOrHangAsync(attempt, "the connection attempt");
        return await attempt;
    }

    /// <summary>Answers the version check and a dev sign-in, and 404 for the rest, the hub included.</summary>
    private sealed class StubServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _minimumVersion;

        public StubServer(string minimumVersion)
        {
            _minimumVersion = minimumVersion;
            Url = $"http://127.0.0.1:{FreePort()}";
            _listener.Prefixes.Add($"{Url}/");
            _listener.Start();
            _ = ServeAsync();
        }

        public string Url { get; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    // The test closed the stub.
                    return;
                }

                Answer(context);
            }
        }

        private void Answer(HttpListenerContext context)
        {
            string? body = context.Request.Url!.AbsolutePath switch
            {
                "/api/client-requirements" => $$"""{"minimumClientVersion":"{{_minimumVersion}}","recommendedClientVersion":"{{_minimumVersion}}"}""",
                "/auth/required" => """{"required":false}""",
                "/auth/dev" => """{"accessToken":"a.e30.s","refreshToken":"r","cid":"1234567","name":"Test User","isTrainingStaff":true}""",
                _ => null,
            };
            context.Response.StatusCode = body is null ? 404 : 200;
            context.Response.ContentType = "application/json";
            context.Response.Close(Encoding.UTF8.GetBytes(body ?? ""), willBlock: false);
        }

        private static int FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
    }
}
