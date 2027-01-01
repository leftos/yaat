using Yaat.ControllerAi.Coordination;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// The traffic as a test gives it: every aircraft is there but those gone, each may be released but those kept, and each stretch is safe
/// unless it is blocked.
/// </summary>
internal sealed class StretchesGiven : IStretchChecks
{
    /// <summary>The aircraft that have left the traffic.</summary>
    public HashSet<string> Gone { get; } = new(StringComparer.Ordinal);

    /// <summary>The aircraft that are held, give way or are stopped behind traffic.</summary>
    public HashSet<string> Kept { get; } = new(StringComparer.Ordinal);

    /// <summary>The departure in the way of each blocked stretch, by the stretch's name.</summary>
    public Dictionary<string, StretchBlock> Blocks { get; } = new(StringComparer.Ordinal);

    public bool IsThere(string aircraftId) => !Gone.Contains(aircraftId);

    public bool IsFreeToGo(string aircraftId) => IsThere(aircraftId) && !Kept.Contains(aircraftId);

    public StretchCheck CheckOf(string fieldId, string stretch) =>
        Blocks.TryGetValue(stretch, out StretchBlock? block) ? StretchCheck.BlockedBy(block) : StretchCheck.Safe;
}
