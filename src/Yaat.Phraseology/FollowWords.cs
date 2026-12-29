namespace Yaat.Phraseology;

/// <summary>
/// The words of a follower's and the spacing calls. The written and spoken texts say "the traffic"; the instructor's text names the
/// lead instead.
/// </summary>
internal static class FollowWords
{
    private const string Traffic = "the traffic";

    /// <summary>The written text and the spoken body.</summary>
    internal static Phrase Words(FollowItem item) =>
        item.Call switch
        {
            FollowCall.SeparationLost => Phrase.Plain("unable to maintain separation, breaking off the follow."),
            FollowCall.TrafficLost => new Phrase(
                "Lost sight of traffic, holding position, request taxi instructions",
                "lost the traffic, holding, request taxi."
            ),
            FollowCall.UnableToTurn turn => Phrase.Plain(UnableToTurn(turn.Leg, Traffic)),
            FollowCall.UnableToFollow => Phrase.Plain(UnableToFollow(Traffic)),
            FollowCall.STurning => Phrase.Plain(STurning(Traffic)),
            FollowCall.FallingInBehind => new Phrase(FallingInBehind("We're", Traffic), FallingInBehind("we're", Traffic)),
            FollowCall.ExtendingDownwind => Phrase.Plain(ExtendingDownwind(Traffic)),
            FollowCall.TurningDownwind => Phrase.Plain(TurningDownwind(Traffic)),
            _ => throw Unknown(item),
        };

    /// <summary>The written text for the instructor.</summary>
    internal static string Instructor(FollowItem item) =>
        item.Call switch
        {
            FollowCall.SeparationLost => $"unable to maintain separation from {item.Lead}, breaking off the follow.",
            FollowCall.TrafficLost => $"Lost sight of {item.Lead}, holding position, request taxi instructions",
            FollowCall.UnableToTurn turn => UnableToTurn(turn.Leg, item.Lead),
            FollowCall.UnableToFollow => UnableToFollow(item.Lead),
            FollowCall.STurning => STurning(item.Lead),
            FollowCall.FallingInBehind => FallingInBehind("We're", item.Lead),
            FollowCall.ExtendingDownwind => ExtendingDownwind(item.Lead),
            FollowCall.TurningDownwind => TurningDownwind(item.Lead),
            _ => throw Unknown(item),
        };

    private static ArgumentException Unknown(FollowItem item) => new($"Unknown follow call {item.Call.GetType().Name}", nameof(item));

    private static string UnableToTurn(ExtensionLeg leg, string traffic)
    {
        string word = leg switch
        {
            ExtensionLeg.Upwind => "upwind",
            ExtensionLeg.Crosswind => "crosswind",
            ExtensionLeg.Downwind => "downwind",
            _ => throw new ArgumentException($"Unknown extension leg {leg}", nameof(leg)),
        };
        return $"extending {word} behind {traffic}, unable to turn — request instructions.";
    }

    private static string UnableToFollow(string traffic) => $"unable to follow {traffic}, extending downwind, request base turn.";

    private static string STurning(string traffic) => $"S-turning for spacing behind {traffic}.";

    private static string FallingInBehind(string weAre, string traffic) => $"{weAre} ahead of {traffic}, turning out to fall in behind.";

    private static string ExtendingDownwind(string traffic) => $"extending downwind for spacing behind {traffic}.";

    private static string TurningDownwind(string traffic) => $"turning downwind for spacing behind {traffic}, request base turn.";
}
