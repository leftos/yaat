namespace Yaat.Phraseology;

/// <summary>Another aircraft as a crew is told of it, by one name.</summary>
/// <param name="Name">Its airline, model or maker; null when nothing names it, and then it is "traffic".</param>
/// <param name="Wake">The wake word that follows the name; unsaid without one.</param>
public sealed record Traffic(Name? Name, WakeWord Wake);

/// <summary>Another aircraft by who flies it and what it is: "company 737", "United 777 heavy".</summary>
/// <param name="Operator">Who flies it; null when it is not said.</param>
/// <param name="Type">What it is, by its model or maker.</param>
public sealed record OperatedTraffic(TrafficOperator? Operator, Traffic Type)
{
    /// <summary>Said as "traffic" alone.</summary>
    public static OperatedTraffic Unnamed { get; } = new(null, new Traffic(null, WakeWord.None));
}

/// <summary>Who flies other traffic.</summary>
public abstract record TrafficOperator
{
    private protected TrafficOperator() { }
}

/// <summary>The airline of the crew that is spoken to: "company".</summary>
public sealed record OwnCompany : TrafficOperator;

/// <summary>Another airline, by its telephony.</summary>
/// <param name="Telephony">The telephony, which the host knows.</param>
public sealed record OtherAirline(Name Telephony) : TrafficOperator;

/// <summary>Other traffic in words.</summary>
public static class TrafficWords
{
    private const string Unnamed = "traffic";

    /// <summary>The traffic's name with its wake word ("Hawaiian heavy"), else "traffic".</summary>
    public static Said Of(Traffic traffic) => Called(traffic).ToSaid();

    /// <summary>" heavy" or " super", as it follows a name; empty for an aircraft that has no wake word.</summary>
    public static string WakeSuffix(WakeWord wake) =>
        wake switch
        {
            WakeWord.None => "",
            WakeWord.Heavy => " heavy",
            WakeWord.Super => " super",
            _ => throw new ArgumentOutOfRangeException(nameof(wake), wake, "a wake word without a word"),
        };

    internal static Phrase Called(Traffic traffic) =>
        (traffic.Name is { } name) ? new Phrase(name.Written, name.Spoken) + Phrase.Plain(WakeSuffix(traffic.Wake)) : Phrase.Plain(Unnamed);

    internal static Phrase Called(OperatedTraffic traffic) => OperatorLead(traffic.Operator) + Called(traffic.Type);

    /// <summary>"traffic", then its name when it has one.</summary>
    internal static Phrase Announced(Traffic traffic) =>
        (traffic.Name is null) ? Phrase.Plain(Unnamed) : Phrase.Plain($"{Unnamed} ") + Called(traffic);

    private static Phrase OperatorLead(TrafficOperator? flownBy) =>
        flownBy switch
        {
            null => Phrase.None,
            OwnCompany => Phrase.Plain("company "),
            OtherAirline airline => new Phrase($"{airline.Telephony.Written} ", $"{airline.Telephony.Spoken} "),
            _ => throw new ArgumentException($"no words for {flownBy.GetType().Name}", nameof(flownBy)),
        };
}
