using System.ComponentModel;

namespace Yaat.Client.Automation.Tools;

public sealed partial class AutomationTools
{
    /// <summary>How long <c>connect</c> and <c>create_room</c> wait for the client to get there.</summary>
    private const int SessionTimeoutSeconds = 30;

    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(SessionTimeoutSeconds);

    /// <summary>Why <c>connect</c> cannot run now, or null: the client holds one server connection at a time.</summary>
    public string? AlreadyConnected()
    {
        if (_viewModel.IsConnecting)
        {
            return "A connection attempt is already in progress.";
        }

        if (!_viewModel.IsConnected)
        {
            return null;
        }

        string url = string.IsNullOrEmpty(_viewModel.ConnectedServerUrl) ? "a server" : _viewModel.ConnectedServerUrl;
        return $"Already connected to {url}; disconnect first.";
    }

    /// <summary>Why <c>create_room</c> cannot run now, or null.</summary>
    public string? CannotCreateRoom()
    {
        if (NotConnected() is { } notConnected)
        {
            return notConnected;
        }

        if (_viewModel.IsInRoom)
        {
            return "Already in a room; leave it first.";
        }

        if (_viewModel.CreateRoomCommand.IsRunning)
        {
            return "A room creation is still in progress.";
        }

        return _viewModel.IsNonMentor ? "Signed in without mentor or instructor rights: only a mentor or instructor can create a room." : null;
    }

    /// <summary>
    /// Connects through the same method as <c>--autoconnect</c> (version check, VATSIM sign-in, hub connection), once, and answers
    /// when the client is connected or the attempt has failed. A failed attempt is a <see cref="AppToolOutcome.Done"/> naming the
    /// failure, as <c>load_recording</c> reports a failed load: the tool ran.
    /// </summary>
    [AutomationTool(
        "connect",
        "Connects the client to a YAAT server, as --autoconnect does, and waits until it is connected. The 30 s limit "
            + "includes any VATSIM sign-in in the browser.",
        nameof(AlreadyConnected)
    )]
    public async Task<AppToolOutcome> Connect([Description("The server's URL, e.g. http://localhost:5130.")] string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || ((uri.Scheme != Uri.UriSchemeHttp) && (uri.Scheme != Uri.UriSchemeHttps)))
        {
            throw new AppToolArgumentException("url", $"'url' must be an absolute http or https URL, such as http://localhost:5130, not '{url}'.");
        }

        using var timeout = new CancellationTokenSource(SessionTimeout);
        string? error = (await _viewModel.AttemptConnectAsync(url, timeout.Token)).Error;
        if (error is not null)
        {
            // As --autoconnect does: the attempt's own answer becomes the status line the user sees.
            _viewModel.StatusText = error;
        }

        return _viewModel.IsConnected
            ? AppToolOutcome.Done($"Connected to {url}.")
            : AppToolOutcome.Done($"Not connected to {url}. {error ?? _viewModel.StatusText}");
    }

    /// <summary>
    /// Creates a room through the same command as the room list's Create button, and answers when the client has joined it, or
    /// with a <see cref="AppToolOutcome.Done"/> naming the failure when the server refused or did not answer in time.
    /// </summary>
    [AutomationTool("create_room", "Creates a training room and joins it, as the room list's Create button does.", nameof(CannotCreateRoom))]
    public async Task<AppToolOutcome> CreateRoom()
    {
        try
        {
            await _viewModel.CreateRoomCommand.ExecuteAsync(null).WaitAsync(SessionTimeout);
        }
        catch (TimeoutException)
        {
            return AppToolOutcome.Done(
                $"Could not create a room: no answer from the server after {SessionTimeoutSeconds} s; "
                    + "the room may still be created — check list_app_tools."
            );
        }

        return _viewModel.IsInRoom
            ? AppToolOutcome.Done("Created a room.")
            : AppToolOutcome.Done($"Could not create a room: {_viewModel.StatusText}");
    }
}
