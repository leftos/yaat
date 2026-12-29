namespace Yaat.Phraseology;

/// <summary>The words of each <see cref="StandbyReason"/>.</summary>
internal static class StandbyWords
{
    /// <summary>The reason as it follows "stand by, ".</summary>
    internal static Phrase Of(StandbyReason reason) =>
        reason switch
        {
            HostReason host => new Phrase(host.Text.Written, host.Text.Spoken),
            TrafficOnRoute or MultipleOnRoute or WorkingOnRoute => OnRoute(reason),
            _ => AtTheStand(reason),
        };

    private static Phrase OnRoute(StandbyReason reason) =>
        reason switch
        {
            TrafficOnRoute traffic => Traffic(traffic),
            MultipleOnRoute => Phrase.Plain("multiple aircraft on your route"),
            WorkingOnRoute => Phrase.Plain("working on your route"),
            _ => throw NoWords(reason),
        };

    private static Phrase AtTheStand(StandbyReason reason) =>
        reason switch
        {
            TrafficPushing push => TrafficWords.Called(push.Traffic) + PushingOff(push.Off),
            TwoPushing two => Phrase.Plain("traffic pushing off ") + TwoStands(two.First, two.Second),
            MultiplePushing => Phrase.Plain("multiple aircraft pushing in your area"),
            BehindForPush behind => Phrase.Plain("behind ")
                + TrafficWords.Called(behind.Traffic)
                + Phrase.Plain(" at ")
                + Phrase.Stand(behind.At)
                + Phrase.Plain(" for push"),
            PushingAhead ahead => TrafficWords.Called(ahead.Traffic) + PushingOff(ahead.Off) + Phrase.Plain(" ahead of you"),
            TaxiingIntoAlley inbound => TrafficWords.Called(inbound.Traffic) + Phrase.Plain(" taxiing into the alley behind you"),
            _ => throw NoWords(reason),
        };

    private static Phrase Traffic(TrafficOnRoute traffic)
    {
        Phrase moving = (traffic.Taxiing is { } way) ? Phrase.Plain($" taxiing {Compass.Word(way)}") : Phrase.None;
        Phrase where = (traffic.Taxiway is { } taxiway) ? Phrase.Plain(" on ") + Phrase.Taxiway(taxiway) : Phrase.Plain(" on your route");
        return TrafficWords.Announced(traffic.Traffic) + moving + where;
    }

    private static Phrase PushingOff(StandName? stand) =>
        (stand is null) ? Phrase.Plain(" pushing in your area") : Phrase.Plain(" pushing off ") + Phrase.Stand(stand);

    /// <summary>
    /// One noun for two stands of a kind ("gates S5 and S6", "parking RON9 and RON10"), else each with its own ("gate S5 and
    /// parking RON9", "gate S5 and CARGO1").
    /// </summary>
    private static Phrase TwoStands(StandName first, StandName second)
    {
        var and = Phrase.Plain(" and ");
        return (first.Noun == second.Noun) && (first.Noun != StandNoun.None)
            ? Phrase.Plain($"{Plural(first.Noun)} ") + Phrase.StandAlone(first) + and + Phrase.StandAlone(second)
            : Phrase.Stand(first) + and + Phrase.Stand(second);
    }

    private static string Plural(StandNoun noun) => (noun == StandNoun.Parking) ? Phrase.Noun(noun) : $"{Phrase.Noun(noun)}s";

    private static ArgumentException NoWords(StandbyReason reason) => new($"no words for {reason.GetType().Name}", nameof(reason));
}
