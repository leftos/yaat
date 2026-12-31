namespace Yaat.Client.Services;

/// <summary>How one attempt to connect to a server ended.</summary>
/// <param name="Error">What to tell the user, or null when the client is connected.</param>
/// <param name="CanRetry">
/// Whether the same attempt may succeed later: the server did not answer or the connection broke. False when it ended on
/// something only the user can change, such as an old client, a cancelled sign-in or missing initials.
/// </param>
internal sealed record ConnectAttempt(string? Error, bool CanRetry)
{
    /// <summary>What a controller with no ARTCC of their own and no grant is told.</summary>
    internal const string NoArtccError =
        "Could not find your ARTCC: VATSIM and VATUSA list none for you, and no ARTCC grant is on file for your CID. "
        + "Make sure your VATSIM profile lists a subdivision.";

    /// <summary>The client is connected.</summary>
    internal static ConnectAttempt Connected { get; } = new(null, CanRetry: false);

    /// <summary>The attempt ended on something a retry does not change.</summary>
    internal static ConnectAttempt Refused(string error) => new(error, CanRetry: false);

    /// <summary>The attempt failed on the way to the server.</summary>
    internal static ConnectAttempt Failed(string error) => new(error, CanRetry: true);
}
