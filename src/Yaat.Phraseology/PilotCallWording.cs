namespace Yaat.Phraseology;

/// <summary>The words of a pilot's first call-ups to ground and tower: "{station}, {callsign} {call}".</summary>
public static class PilotCallWording
{
    /// <summary>Words one call. The station is named first in both texts, then the callsign in the spoken one only.</summary>
    /// <param name="utterance">A single <see cref="PilotCallItem"/>, framed with a station.</param>
    /// <returns>The written and the spoken text.</returns>
    /// <exception cref="ArgumentException">The framing is not the one above, or the items are not one pilot call.</exception>
    public static Said Say(Utterance utterance)
    {
        if (utterance.Framing is not { Station: { } station, Spoken: CallsignPlace.First, Written: CallsignPlace.Left })
        {
            throw new ArgumentException("A pilot call names a station, then the callsign in the spoken text only", nameof(utterance));
        }

        if (utterance.Items is not [PilotCallItem item])
        {
            throw new ArgumentException("A pilot call says exactly one pilot call item", nameof(utterance));
        }

        Said body = Body(item);
        string joiner = item is StillWaitingOnPushback ? ", " : " ";
        return new Said($"{station.Written}, {body.Written}", $"{station.Spoken}, {SpokenCallsign(utterance.Callsign)}{joiner}{body.Spoken}");
    }

    /// <summary>The words for where a pilot calls from: "at gate F8", "holding short of C at T41W".</summary>
    /// <param name="place">The place.</param>
    /// <returns>The written and the spoken text.</returns>
    public static Said PlaceWords(CallPlace place) =>
        place switch
        {
            CallPlace.Ramp => new Said("at the ramp", "at the ramp"),
            CallPlace.AtStand stand => Stand("at", stand.Noun, stand.Name),
            CallPlace.PushedBackFrom pushed => Stand("pushed back from", pushed.Noun, pushed.Name),
            CallPlace.OnTaxiway on => new Said($"on taxiway {on.Taxiway}", $"on taxiway {NameWords.Taxiway(on.Taxiway)}"),
            CallPlace.HoldingShortAt hold => HoldingShort(hold),
            _ => throw new ArgumentException($"Unknown place {place.GetType().Name}", nameof(place)),
        };

    /// <summary>The ", with information X" clause, the same in both texts; empty when no letter is stated.</summary>
    /// <param name="letter">The ATIS information letter, or null.</param>
    public static string AtisClause(char? letter)
    {
        if (letter is not { } given)
        {
            return "";
        }

        char upper = char.ToUpperInvariant(given);
        string word = NatoPhoneticAlphabet.TryGetWord(upper, out string? nato) ? nato : upper.ToString();
        return $", with information {char.ToUpperInvariant(word[0])}{word[1..]}";
    }

    private static string SpokenCallsign(CallsignForms callsign) =>
        callsign.Wake switch
        {
            WakeWord.None => callsign.Full.Spoken,
            WakeWord.Heavy => $"{callsign.Full.Spoken} heavy",
            WakeWord.Super => $"{callsign.Full.Spoken} super",
            _ => throw new ArgumentException($"Unknown wake word {callsign.Wake}", nameof(callsign)),
        };

    private static Said Body(PilotCallItem item) =>
        item switch
        {
            Request request => RequestWords(request),
            StillWaitingOnPushback waiting => Around("still waiting on pushback ", PlaceWords(waiting.At), "."),
            HoldingShortReady holding => Runway("holding short runway ", holding.Runway, ", ready for departure."),
            LinedUpReady linedUp => Runway("runway ", linedUp.Runway, ", ready."),
            _ => throw new ArgumentException($"Unknown pilot call {item.GetType().Name}", nameof(item)),
        };

    private static Said RequestWords(Request request)
    {
        Said place = PlaceWords(request.At);
        string atis = AtisClause(request.Atis);
        return request.Kind switch
        {
            RequestKind.Pushback => Around("", place, $"{atis}, request pushback."),
            RequestKind.TaxiToParking => Around("", place, $"{atis}, request taxi to parking."),
            RequestKind.ReadyToTaxi => ReadyToTaxi(place, atis, request.To),
            _ => throw new ArgumentException($"Unknown request {request.Kind}", nameof(request)),
        };
    }

    private static Said ReadyToTaxi(Said place, string atis, FlightTo? to)
    {
        if (to is null)
        {
            return Around("", place, $"{atis}, ready to taxi.");
        }

        string rules = to.Vfr ? "VFR" : "IFR";
        return new Said(
            $"{place.Written}{atis}, {rules} to {to.Airport.Written}, ready to taxi.",
            $"{place.Spoken}{atis}, {rules} to {to.Airport.Spoken}, ready to taxi."
        );
    }

    private static Said Around(string before, Said middle, string after) =>
        new($"{before}{middle.Written}{after}", $"{before}{middle.Spoken}{after}");

    private static Said Runway(string before, string runway, string after) =>
        Around(before, new Said(Compact.Runway(runway), NameWords.Runway(runway)), after);

    private static Said Stand(string preposition, StandNoun noun, string name)
    {
        string word = NounWord(noun);
        string written = noun == StandNoun.Spot ? DropLeadingSpotWord(name) : name;
        return new Said($"{preposition} {WithNoun(written, word)}", $"{preposition} {WithNoun(NameWords.DestinationName(name, word), word)}");
    }

    private static Said HoldingShort(CallPlace.HoldingShortAt hold)
    {
        string spoken = hold.Target.IsRunway ? NameWords.Runway(hold.Target.Name) : NameWords.Taxiway(hold.Target.Name);
        return new Said(
            $"holding short of {hold.Target.Written} at {hold.Taxiway}",
            $"holding short of {spoken} at {NameWords.Taxiway(hold.Taxiway)}"
        );
    }

    private static string NounWord(StandNoun noun) =>
        noun switch
        {
            StandNoun.None => "",
            StandNoun.Gate => "gate",
            StandNoun.Parking => "parking",
            StandNoun.Spot => "spot",
            _ => throw new ArgumentException($"Unknown stand noun {noun}", nameof(noun)),
        };

    // A spot name's leading "SPOT" would repeat the noun ("SPOT7" reads "7"); a name that is only the word keeps it.
    private static string DropLeadingSpotWord(string name)
    {
        string trimmed = name.Trim();
        if ((trimmed.Length > 4) && trimmed.StartsWith("SPOT", StringComparison.OrdinalIgnoreCase) && !char.IsLetter(trimmed[4]))
        {
            return trimmed[4..].TrimStart(' ', '-');
        }

        return trimmed;
    }

    private static string WithNoun(string name, string noun) => noun.Length > 0 ? $"{noun} {name}" : name;
}
