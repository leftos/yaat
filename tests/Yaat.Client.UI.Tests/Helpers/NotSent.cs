using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>What a view model with no server answers a send with, asked of the product so that no test holds the sentence.</summary>
internal static class NotSent
{
    /// <summary>The cause an unconnected hub gives.</summary>
    public const string Cause = "Not connected.";

    /// <summary>The answer to a command.</summary>
    public static string Command { get; } = FailureText.CommandNotSent(new InvalidOperationException(Cause));
}
