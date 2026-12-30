namespace Yaat.Client.Services;

/// <summary>The one sentence a failed action shows: "Could not {action}: {cause}."</summary>
internal static class FailureText
{
    /// <summary>The cause shown when a refusal came with none.</summary>
    internal const string NoReason = "the server gave no reason";

    /// <summary>The cause shown for a server fault, whose message names only the hub method.</summary>
    internal const string ServerFault = "the server ran into an error";

    // SignalR's message for a server exception that is not a HubException, so it carries no reason of the server's.
    private const string UnexplainedInvocation = "An unexpected error occurred invoking ";

    /// <summary>The sentence for an action that threw.</summary>
    /// <param name="action">What was tried, as it reads after "Could not".</param>
    /// <param name="exception">What it threw; the caller logs it whole.</param>
    internal static string CouldNot(string action, Exception exception) => CouldNot(action, Reason(exception));

    /// <summary>The sentence for an action the server refused; a null or blank <paramref name="reason"/> reads as <see cref="NoReason"/>.</summary>
    internal static string CouldNot(string action, string? reason)
    {
        string cause = string.IsNullOrWhiteSpace(reason) ? NoReason : reason.Trim();
        return cause[^1] is '.' or '!' or '?' ? $"Could not {action}: {cause}" : $"Could not {action}: {cause}.";
    }

    /// <summary>The sentence for a command that did not reach the server.</summary>
    internal static string CommandNotSent(Exception exception) => CouldNot("send the command", exception);

    private static string Reason(Exception exception)
    {
        string reason = GfsGridFetcher.RefusalReason(exception.Message);
        return reason.StartsWith(UnexplainedInvocation, StringComparison.Ordinal) ? ServerFault : reason;
    }
}
