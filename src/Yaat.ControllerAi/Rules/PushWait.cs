using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>What is kept of one aircraft's wait for a push from one pass to the next.</summary>
internal sealed class PushWait
{
    /// <summary>The ways out the aircraft cannot fly, which the host need not check again.</summary>
    public HashSet<string> Unflyable { get; } = new(StringComparer.Ordinal);

    /// <summary>The aircraft that were in the way on the last pass over a plan.</summary>
    public HashSet<string> Blockers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Whether a way out was clear on the last pass over a plan.</summary>
    public bool AnyClear { get; set; }

    /// <summary>Takes in a graded way out: one the aircraft cannot fly is kept for the rest of the wait.</summary>
    /// <param name="option">The way out, as the host graded it.</param>
    public void Remember(PushOption option)
    {
        if (option.Verdict == PushVerdict.Unflyable)
        {
            Unflyable.Add(option.Key);
        }
    }
}
