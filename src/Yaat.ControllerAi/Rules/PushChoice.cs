using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>What the choice among an aircraft's ways out is made from.</summary>
internal sealed record PushQuestion
{
    /// <summary>The aircraft asking to be pushed.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The ways out as the host graded them, in the order preferred; null when the stand has no plan.</summary>
    public required IReadOnlyList<PushOption>? Options { get; init; }

    /// <summary>The asking aircraft's wait, which the choice updates.</summary>
    public required PushWait Wait { get; init; }

    /// <summary>The lanes other pushes end on, compared as the set compares them.</summary>
    public required IReadOnlySet<string> BusyLanes { get; init; }

    /// <summary>Whether nothing will move an aircraft out of the way.</summary>
    public required Func<string, bool> NeverMoves { get; init; }

    /// <summary>Another asker's wait; null when it has none.</summary>
    public required Func<string, PushWait?> WaitOf { get; init; }
}

/// <summary>The choice among an aircraft's ways out.</summary>
/// <param name="Key">The way out to push to, or null when none is clear.</param>
/// <param name="Outcomes">Each way out with its verdict, as a reason lists them.</param>
/// <param name="Hopeless">Whether none is clear and nothing the wait is for can clear.</param>
internal sealed record PushChoice(string? Key, string Outcomes, bool Hopeless)
{
    /// <summary>
    /// The first clear way out whose lane no other push ends on, or the first clear one when every clear way's lane is busy.
    /// The wait takes in what the plan's pass found; with no plan it is left alone. A wait with no clear way out is hopeless
    /// when no aircraft in the way can clear: each is parked waiting on the asker, or nothing will ever move it.
    /// </summary>
    /// <param name="question">The graded ways out, the asker's wait and what is known of the other aircraft.</param>
    /// <returns>The way out chosen, each one's verdict as listed, and whether the wait is hopeless.</returns>
    public static PushChoice Of(PushQuestion question)
    {
        if (question.Options is not { } options)
        {
            return new PushChoice(null, "the stand has no push plan", Hopeless: true);
        }

        PushWait wait = question.Wait;
        foreach (PushOption option in options)
        {
            wait.Remember(option);
        }

        wait.Blockers = options
            .Where(option => option.Verdict == PushVerdict.Blocked)
            .SelectMany(option => option.BlockedBy)
            .ToHashSet(StringComparer.Ordinal);
        List<PushOption> clear = [.. options.Where(option => option.Verdict == PushVerdict.Clear)];
        wait.AnyClear = clear.Count > 0;
        string outcomes = string.Join(", ", options.Select(Listed));
        if (clear.Count == 0)
        {
            return new PushChoice(null, outcomes, !wait.Blockers.Any(blocker => CanClear(question, blocker)));
        }

        PushOption chosen = clear.FirstOrDefault(option => !OnABusyLane(question, option)) ?? clear[0];
        return new PushChoice(chosen.Key, outcomes, Hopeless: false);
    }

    private static string Listed(PushOption option) =>
        option.Verdict switch
        {
            PushVerdict.Clear => $"{option.Key} clear",
            PushVerdict.Blocked => $"{option.Key} blocked by {string.Join(", ", option.BlockedBy)}",
            PushVerdict.Unflyable => $"{option.Key} unflyable",
            _ => throw new ArgumentOutOfRangeException(nameof(option), option.Verdict, "Unknown push verdict"),
        };

    private static bool OnABusyLane(PushQuestion question, PushOption option) => (option.EndsOnLane is { } lane) && question.BusyLanes.Contains(lane);

    private static bool CanClear(PushQuestion question, string blocker) => !WaitsOnTheAsker(question, blocker) && !question.NeverMoves(blocker);

    // The blocker is itself asking for a push with no clear way out on its last pass, and the asker is in one of its ways.
    private static bool WaitsOnTheAsker(PushQuestion question, string blocker) =>
        (question.WaitOf(blocker) is { AnyClear: false } other) && other.Blockers.Contains(question.AircraftId);
}
