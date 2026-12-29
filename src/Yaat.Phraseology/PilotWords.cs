namespace Yaat.Phraseology;

/// <summary>The words of a pilot's first call-ups to ground and tower: "{station}, {callsign} {call}".</summary>
public static class PilotWords
{
    /// <summary>
    /// Words one call. The station is named first in both texts, then the callsign in the spoken one only. A host that sends the spoken
    /// text to a voice passes it through <see cref="SpokenText.Normalize"/>; the library never does.
    /// </summary>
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

        Phrase body = Body(item);
        string joiner = item is StillWaitingOnPushbackItem ? ", " : " ";
        string callsign = utterance.Callsign.Full.Spoken + TrafficWords.WakeSuffix(utterance.Callsign.Wake);
        return new Said($"{station.Written}, {body.Written}", $"{station.Spoken}, {callsign}{joiner}{body.Spoken}");
    }

    /// <summary>The words for where a pilot calls from: "at gate F8", "holding short of C at T41W".</summary>
    /// <param name="place">The place.</param>
    /// <returns>The written and the spoken text.</returns>
    public static Said PlaceWords(CallPlace place) => Place(place).ToSaid();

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

    private static Phrase Place(CallPlace place) =>
        place switch
        {
            CallPlace.Ramp => Phrase.Plain("at the ramp"),
            CallPlace.AtStand at => Phrase.Plain("at ") + Phrase.Stand(at.Stand),
            CallPlace.PushedBackFrom pushed => Phrase.Plain("pushed back from ") + Phrase.Stand(pushed.Stand),
            CallPlace.OnTaxiway on => Phrase.Plain("on taxiway ") + Phrase.Taxiway(on.Taxiway),
            CallPlace.HoldingShortAt hold => HoldingShort(hold),
            _ => throw new ArgumentException($"Unknown place {place.GetType().Name}", nameof(place)),
        };

    private static Phrase Body(PilotCallItem item) =>
        item switch
        {
            RequestItem request => RequestWords(request),
            StillWaitingOnPushbackItem waiting => Phrase.Plain("still waiting on pushback ") + Place(waiting.At) + Phrase.Plain("."),
            HoldingShortReadyItem holding => Phrase.Plain("holding short ") + Phrase.Runway(holding.Runway) + Phrase.Plain(", ready for departure."),
            LinedUpReadyItem linedUp => Phrase.Runway(linedUp.Runway) + Phrase.Plain(", ready."),
            _ => throw new ArgumentException($"Unknown pilot call {item.GetType().Name}", nameof(item)),
        };

    private static Phrase RequestWords(RequestItem request)
    {
        Phrase place = Place(request.At);
        string atis = AtisClause(request.Atis);
        return request.Kind switch
        {
            RequestKind.Pushback => place + Phrase.Plain($"{atis}, request pushback."),
            RequestKind.TaxiToParking => place + Phrase.Plain($"{atis}, request taxi to parking."),
            RequestKind.ReadyToTaxi => place + Phrase.Plain(atis) + ReadyToTaxi(request.To),
            _ => throw new ArgumentException($"Unknown request {request.Kind}", nameof(request)),
        };
    }

    private static Phrase ReadyToTaxi(FlightTo? to)
    {
        if (to is null)
        {
            return Phrase.Plain(", ready to taxi.");
        }

        string rules = to.Vfr ? "VFR" : "IFR";
        return Phrase.Plain($", {rules} to ") + new Phrase(to.Airport.Written, to.Airport.Spoken) + Phrase.Plain(", ready to taxi.");
    }

    private static Phrase HoldingShort(CallPlace.HoldingShortAt hold)
    {
        string spoken = hold.Target.IsRunway ? NameWords.Runway(hold.Target.Name) : NameWords.Taxiway(hold.Target.Name);
        return Phrase.Plain("holding short of ") + new Phrase(hold.Target.Written, spoken) + Phrase.Plain(" at ") + Phrase.Taxiway(hold.Taxiway);
    }
}
