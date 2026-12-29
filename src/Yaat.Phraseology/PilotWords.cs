using System.Globalization;

namespace Yaat.Phraseology;

/// <summary>The words of a pilot's own calls: "{station}, {callsign} {call}", with a comma after the callsign for the calls that take one.</summary>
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
        string joiner = Joiner(item);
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
            ClearanceRequestItem clearance => ClearanceRequest(clearance),
            ReleaseRequestItem release => ReleaseRequest(release),
            TaxiInRequestItem taxiIn => TaxiInRequest(taxiIn),
            ClosedTrafficRequestItem closed => ClosedTrafficRequest(closed),
            _ => throw new ArgumentException($"Unknown pilot call {item.GetType().Name}", nameof(item)),
        };

    private static string Joiner(PilotCallItem item) =>
        item is StillWaitingOnPushbackItem or ClearanceRequestItem or ReleaseRequestItem or TaxiInRequestItem or ClosedTrafficRequestItem
            ? ", "
            : " ";

    private static Phrase ClearanceRequest(ClearanceRequestItem item) =>
        Place(item.At) + Phrase.Plain(AtisClause(item.Atis)) + Departure(item.Departure) + Phrase.Plain(".");

    private static Phrase Departure(DepartureAsked departure) =>
        departure switch
        {
            DepartureAsked.IfrTo { Airport: null } => Phrase.Plain(", IFR"),
            DepartureAsked.IfrTo { Airport: { } airport } => Phrase.Plain(", IFR to ") + new Phrase(airport.Written, airport.Spoken),
            DepartureAsked.Vfr vfr => VfrDeparture(vfr),
            _ => throw new ArgumentException($"Unknown departure {departure.GetType().Name}", nameof(departure)),
        };

    private static Phrase VfrDeparture(DepartureAsked.Vfr vfr)
    {
        var words = Phrase.Plain("VFR departure");
        if (vfr.Toward is { } toward)
        {
            words += Phrase.Plain($" to the {Compass.Word(toward)}");
        }

        if (vfr.AltitudeFt is { } altitude)
        {
            words += Phrase.Plain(", at ") + Altitude(altitude);
        }

        return Phrase.Plain(", ") + words;
    }

    private static Phrase Altitude(int feet) => new(Compact.Altitude(feet), NumberWords.Altitude(feet));

    private static Phrase ReleaseRequest(ReleaseRequestItem item) =>
        Phrase.Runway(item.Runway)
        + Phrase.Plain(" at ")
        + new Phrase(item.Airport.Written, item.Airport.Spoken)
        + Phrase.Plain(", ready for departure, request release.");

    private static Phrase TaxiInRequest(TaxiInRequestItem item)
    {
        Phrase runway = item.Runway is { Length: > 0 } id ? Phrase.Runway(id) : Phrase.Plain("the runway");
        Phrase at = item.At is { } spot ? Phrase.Plain(" ") + Exit(spot) : Phrase.None;
        Phrase to = item.To is { } stand ? Phrase.Stand(stand) : Phrase.Plain("parking");
        return Phrase.Plain("clear of ") + runway + at + Phrase.Plain(", taxi to ") + to + Phrase.Plain(".");
    }

    private static Phrase Exit(ExitSpot spot) =>
        spot switch
        {
            ExitSpot.OnTaxiway on => Phrase.Plain("at ") + Phrase.Taxiway(on.Taxiway),
            ExitSpot.OnRunway on => Phrase.Plain("on ") + Phrase.Runway(on.Runway),
            _ => throw new ArgumentException($"Unknown exit spot {spot.GetType().Name}", nameof(spot)),
        };

    private static Phrase ClosedTrafficRequest(ClosedTrafficRequestItem item)
    {
        string unit = item.Miles == 1 ? "mile" : "miles";
        var distance = new Phrase($"{item.Miles.ToString(CultureInfo.InvariantCulture)} {unit}", $"{NumberWords.Digits(item.Miles, 0)} {unit}");
        return distance
            + Phrase.Plain($" {Compass.Word(item.Direction)} at ")
            + Altitude(item.AltitudeFt)
            + Phrase.Plain($", request closed traffic{AtisClause(item.Atis)}.");
    }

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
