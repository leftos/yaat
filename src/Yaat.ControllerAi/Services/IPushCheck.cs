namespace Yaat.ControllerAi.Services;

/// <summary>Whether a way out of a stand can be taken now.</summary>
public enum PushVerdict
{
    /// <summary>The push can be made.</summary>
    Clear,

    /// <summary>Another aircraft is in its way.</summary>
    Blocked,

    /// <summary>The aircraft cannot fly it.</summary>
    Unflyable,
}

/// <summary>One way out of an aircraft's stand, as the host graded it.</summary>
/// <param name="Key">The host's name for the way out, which a push instruction carries.</param>
/// <param name="EndsOnLane">The lane or spot it leaves the aircraft on, or null when it names none.</param>
/// <param name="Verdict">Whether it can be taken now.</param>
/// <param name="BlockedBy">The aircraft in its way when it is <see cref="PushVerdict.Blocked"/>.</param>
public sealed record PushOption(string Key, string? EndsOnLane, PushVerdict Verdict, IReadOnlyList<string> BlockedBy);

/// <summary>
/// The host's check of the ways out of a stand. It answers for the picture's instant and changes nothing a later answer could
/// differ by.
/// </summary>
public interface IPushCheck
{
    /// <summary>Every way out of the aircraft's stand, each graded, in the order preferred.</summary>
    /// <param name="aircraftId">The aircraft asking to be pushed.</param>
    /// <param name="skip">Keys known unflyable: each is answered in its place as unflyable and not checked.</param>
    /// <returns>The ways out, or null when the stand has no plan.</returns>
    IReadOnlyList<PushOption>? Check(string aircraftId, IReadOnlySet<string> skip);

    /// <summary>One way out of the aircraft's stand, graded alone.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="key">The way out's key, matched ignoring case.</param>
    /// <param name="skip">Keys known unflyable.</param>
    /// <returns>The way out, or null when the stand has no plan or its plan has no such key.</returns>
    PushOption? CheckOne(string aircraftId, string key, IReadOnlySet<string> skip);
}
