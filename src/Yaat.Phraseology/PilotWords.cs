using System.Globalization;

namespace Yaat.Phraseology;

/// <summary>
/// The words of a pilot's own calls: mostly "{station}, {callsign} {call}", with a comma after the callsign for the calls that take one.
/// </summary>
public static class PilotWords
{
    /// <summary>
    /// Words one call. Each kind of call takes one framing: whether it names a station first, and where each text puts the callsign. A
    /// host that sends the spoken text to a voice passes it through <see cref="SpokenText.Normalize"/>; the library never does.
    /// </summary>
    /// <param name="utterance">A single <see cref="PilotCallItem"/>, in the framing its kind takes.</param>
    /// <returns>The written and the spoken text.</returns>
    /// <exception cref="ArgumentException">The framing is not the item's own, or the items are not one pilot call.</exception>
    public static Said Say(Utterance utterance)
    {
        if (utterance.Items is not [PilotCallItem item])
        {
            throw new ArgumentException("A pilot call says exactly one pilot call item", nameof(utterance));
        }

        Framing framing = utterance.Framing;
        var given = new CallFraming(framing.Station is not null, framing.Spoken, framing.Written);
        CallFraming own = FramingOf(item);
        if (given != own)
        {
            throw new ArgumentException($"{item.GetType().Name} takes {own}, not {given}", nameof(utterance));
        }

        Phrase station = framing.Station is { } name ? new Phrase(name.Written, name.Spoken) + Phrase.Plain(", ") : Phrase.None;
        Said full = utterance.Callsign.Full;
        Phrase callsign = new Phrase(full.Written, full.Spoken) + Phrase.Plain(TrafficWords.WakeSuffix(utterance.Callsign.Wake));
        Phrase body = Body(item);
        string joiner = Joiner(item);
        string? instructor = item is FollowItem follow
            ? station.Written + WithCallsign(framing.Written, callsign.Written, joiner, FollowWords.Instructor(follow))
            : null;
        return new Said(
            station.Written + WithCallsign(framing.Written, callsign.Written, joiner, body.Written),
            station.Spoken + WithCallsign(framing.Spoken, callsign.Spoken, joiner, body.Spoken)
        )
        {
            WrittenForInstructor = instructor,
        };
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

    private readonly record struct CallFraming(bool NamesStation, CallsignPlace Spoken, CallsignPlace Written);

    private static CallFraming FramingOf(PilotCallItem item) =>
        item switch
        {
            RequestItem
            or StillWaitingOnPushbackItem
            or HoldingShortReadyItem
            or LinedUpReadyItem
            or ClearanceRequestItem
            or ReleaseRequestItem
            or TaxiInRequestItem
            or TaxiBackRequestItem
            or ClosedTrafficRequestItem
            or OnFinalApproachItem
            or OnFinalMilesItem => new CallFraming(true, CallsignPlace.First, CallsignPlace.Left),
            InitialContactRecallItem or TowerCheckInItem or RadarCheckInItem or VfrCheckInItem => new CallFraming(
                true,
                CallsignPlace.First,
                CallsignPlace.First
            ),
            ApproachAssignmentRequestItem => new CallFraming(false, CallsignPlace.Last, CallsignPlace.Left),
            NothingToRepeatItem
            or MidfieldDownwindReminderItem
            or ShortFinalReminderItem
            or TurningLegItem
            or MidfieldDownwindItem
            or MileFinalItem
            or PassingFixItem
            or LevelItem
            or PassingAltitudeItem
            or LeavingAltitudeItem
            or FollowItem
            or ExitUnableItem => new CallFraming(false, CallsignPlace.First, CallsignPlace.Left),
            CallsignOnlyItem => new CallFraming(false, CallsignPlace.First, CallsignPlace.First),
            _ => throw new ArgumentException($"No framing for pilot call {item.GetType().Name}", nameof(item)),
        };

    // A callsign placed last goes inside the sentence, before the period the call ends with.
    private static string WithCallsign(CallsignPlace place, string callsign, string joiner, string body) =>
        place switch
        {
            CallsignPlace.Left => body,
            CallsignPlace.First => callsign + joiner + body,
            CallsignPlace.Last => $"{body.TrimEnd('.')}{joiner}{callsign}.",
            _ => throw new ArgumentOutOfRangeException(nameof(place), place, "a callsign place without a text"),
        };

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
            TaxiBackRequestItem taxiBack => TaxiBackRequest(taxiBack),
            ClosedTrafficRequestItem closed => ClosedTrafficRequest(closed),
            InitialContactRecallItem => Phrase.Plain("how do you hear me?"),
            OnFinalApproachItem final => new Phrase(final.Approach.Written, final.Approach.Spoken) + Phrase.Plain("."),
            OnFinalMilesItem final => OnFinalMiles(final),
            ApproachAssignmentRequestItem => Phrase.Plain("request approach assignment."),
            NothingToRepeatItem => Phrase.Plain("I didn't say anything"),
            CallsignOnlyItem => Phrase.None,
            TowerCheckInItem checkIn => CheckInWords.Tower(checkIn),
            RadarCheckInItem checkIn => CheckInWords.Radar(checkIn),
            VfrCheckInItem checkIn => CheckInWords.Vfr(checkIn),
            MidfieldDownwindReminderItem reminder => Phrase.Plain("midfield downwind ") + Phrase.Runway(reminder.Runway) + Phrase.Plain("."),
            ShortFinalReminderItem reminder => Phrase.Plain("short final ") + Phrase.Runway(reminder.Runway) + Phrase.Plain("."),
            TurningLegItem turning => TurningLeg(turning),
            MidfieldDownwindItem downwind => MidfieldDownwind(downwind),
            MileFinalItem final => MileFinal(final),
            PassingFixItem passing => Phrase.Plain("passing ") + new Phrase(passing.Fix.Written, passing.Fix.Spoken) + Phrase.Plain("."),
            LevelItem level => Phrase.Plain("level ") + Reported(level.AltitudeFt) + Phrase.Plain("."),
            PassingAltitudeItem passed => Phrase.Plain("passing ") + Reported(passed.AltitudeFt) + GoingTo(passed.ForFt) + Phrase.Plain("."),
            LeavingAltitudeItem left => Phrase.Plain("leaving ") + Reported(left.AltitudeFt) + GoingTo(left.ForFt) + Phrase.Plain("."),
            FollowItem follow => FollowWords.Words(follow),
            ExitUnableItem exit => ExitWords.Words(exit),
            _ => throw new ArgumentException($"Unknown pilot call {item.GetType().Name}", nameof(item)),
        };

    // A check-in's words start with their own comma, since every part of them can be missing.
    private static string Joiner(PilotCallItem item) =>
        item switch
        {
            RequestItem or HoldingShortReadyItem or LinedUpReadyItem or OnFinalMilesItem => " ",
            CallsignOnlyItem or TowerCheckInItem or RadarCheckInItem or VfrCheckInItem => "",
            _ => ", ",
        };

    private static Phrase OnFinalMiles(OnFinalMilesItem item) =>
        new Phrase(item.Miles.ToString(CultureInfo.InvariantCulture), NumberWords.Cardinal(item.Miles))
        + Phrase.Plain("-mile final ")
        + Phrase.Runway(item.Runway)
        + Phrase.Plain($"{AtisClause(item.Atis)}.");

    private static Phrase TurningLeg(TurningLegItem item)
    {
        string leg = item.Leg switch
        {
            PatternLeg.Crosswind => "crosswind",
            PatternLeg.Downwind => "downwind",
            PatternLeg.Base => "base",
            PatternLeg.Final => "final",
            _ => throw new ArgumentException($"Unknown pattern leg {item.Leg}", nameof(item)),
        };
        return Phrase.Plain($"turning {leg} ") + Phrase.Runway(item.Runway) + Phrase.Plain(".");
    }

    private static Phrase MidfieldDownwind(MidfieldDownwindItem item)
    {
        string side = item.Side == PatternSide.Right ? "right" : "left";
        var runway = Phrase.Runway(item.Runway);
        return item.Spot switch
        {
            DownwindSpot.Midfield => Phrase.Plain($"midfield {side} downwind ") + runway + Phrase.Plain("."),
            DownwindSpot.PastMidfield => Phrase.Plain($"{side} downwind ") + runway + Phrase.Plain(", past midfield."),
            DownwindSpot.AbeamNumbers => Phrase.Plain($"{side} downwind ") + runway + Phrase.Plain(", abeam the numbers."),
            _ => throw new ArgumentException($"Unknown downwind spot {item.Spot}", nameof(item)),
        };
    }

    // Not the on-final call: its distance is said without a hyphen.
    private static Phrase MileFinal(MileFinalItem item) =>
        new Phrase(item.Miles.ToString(CultureInfo.InvariantCulture) + "-mile", NumberWords.Cardinal(item.Miles) + " mile")
        + Phrase.Plain(" final ")
        + Phrase.Runway(item.Runway)
        + Phrase.Plain(".");

    // A report writes its altitude grouped ("5,000"), unlike a request's.
    private static Phrase Reported(int feet) => new(Compact.GroupedAltitude(feet), NumberWords.Altitude(feet));

    private static Phrase GoingTo(int? feet) => feet is { } altitude ? Phrase.Plain(" for ") + Reported(altitude) : Phrase.None;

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

    internal static Phrase Altitude(int feet) => new(Compact.Altitude(feet), NumberWords.Altitude(feet));

    private static Phrase ReleaseRequest(ReleaseRequestItem item) =>
        Phrase.Runway(item.Runway)
        + Phrase.Plain(" at ")
        + new Phrase(item.Airport.Written, item.Airport.Spoken)
        + Phrase.Plain(", ready for departure, request release.");

    private static Phrase TaxiInRequest(TaxiInRequestItem item)
    {
        Phrase runway = item.Runway is { Length: > 0 } id ? Phrase.Runway(id) : Phrase.Plain("the runway");
        Phrase to = item.To is { } stand ? Phrase.Stand(stand) : Phrase.Plain("parking");
        return Phrase.Plain("clear of ") + runway + ExitAt(item.At) + Phrase.Plain(", taxi to ") + to + Phrase.Plain(".");
    }

    private static Phrase TaxiBackRequest(TaxiBackRequestItem item)
    {
        var runway = Phrase.Runway(item.Runway);
        return Phrase.Plain("clear of ") + runway + ExitAt(item.At) + Phrase.Plain(", request taxi back to ") + runway + Phrase.Plain(".");
    }

    private static Phrase ExitAt(ExitSpot? at) => at is { } spot ? Phrase.Plain(" ") + Exit(spot) : Phrase.None;

    private static Phrase Exit(ExitSpot spot) =>
        spot switch
        {
            ExitSpot.OnTaxiway on => Phrase.Plain("at ") + Phrase.Taxiway(on.Taxiway),
            ExitSpot.OnRunway on => Phrase.Plain("on ") + Phrase.Runway(on.Runway),
            _ => throw new ArgumentException($"Unknown exit spot {spot.GetType().Name}", nameof(spot)),
        };

    private static Phrase ClosedTrafficRequest(ClosedTrafficRequestItem item)
    {
        return Position(item.Miles, item.Direction)
            + Phrase.Plain(" at ")
            + Altitude(item.AltitudeFt)
            + Phrase.Plain($", request closed traffic{AtisClause(item.Atis)}.");
    }

    /// <summary>A position from a field: "5 miles south", "five miles south".</summary>
    internal static Phrase Position(int miles, CompassPoint direction)
    {
        string rest = $" {(miles == 1 ? "mile" : "miles")} {Compass.Word(direction)}";
        return new Phrase(miles.ToString(CultureInfo.InvariantCulture), NumberWords.Digits(miles, 0)) + Phrase.Plain(rest);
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
