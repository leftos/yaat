using System.Globalization;

namespace Yaat.Phraseology;

/// <summary>What a controller says on the ground, in 7110.65 phraseology, written and spoken.</summary>
public static class ControllerWords
{
    /// <summary>
    /// A controller's transmission: the callsign where the framing puts it, the station when it names itself (7110.65 2-4-8),
    /// then each instruction. The callsign is the short form whenever <see cref="CallsignForms.Short"/> is set, so a host leaves
    /// it null in a transmission that owes the full one: the first, and beside a similar callsign (2-4-9). A host that sends the
    /// spoken text to a voice passes it through <see cref="SpokenText.Normalize"/>; the library never does.
    /// </summary>
    /// <exception cref="ArgumentException">An item is not a controller's.</exception>
    public static Said Say(Utterance utterance)
    {
        Phrase callsign = Callsign(utterance.Callsign);
        Framing framing = utterance.Framing;
        List<Phrase> said = [.. utterance.Items.Select(Instruction)];
        if (framing.Station is { } station)
        {
            said.Insert(0, NameOf(station));
        }

        return new Said(
            Framed(framing.Written, callsign.Written, said.Select(piece => piece.Written)),
            Framed(framing.Spoken, callsign.Spoken, said.Select(piece => piece.Spoken))
        );
    }

    /// <summary>Why a crew is told to stand by, as it follows "stand by, ".</summary>
    public static Said Reason(StandbyReason reason) => StandbyWords.Of(reason).ToSaid();

    private static string Framed(CallsignPlace place, string callsign, IEnumerable<string> said) =>
        string.Join(
            ", ",
            place switch
            {
                CallsignPlace.Left => said,
                CallsignPlace.First => said.Prepend(callsign),
                CallsignPlace.Last => said.Append(callsign),
                _ => throw new ArgumentOutOfRangeException(nameof(place), place, "no such place for a callsign"),
            }
        );

    private static Phrase Callsign(CallsignForms callsign)
    {
        Said form = callsign.Short ?? callsign.Full;
        return new Phrase(form.Written, form.Spoken) + Phrase.Plain(TrafficWords.WakeSuffix(callsign.Wake));
    }

    private static Phrase NameOf(Name name) => new(name.Written, name.Spoken);

    private static Phrase Instruction(Item item) =>
        item switch
        {
            TaxiItem taxi => Taxi(taxi),
            ContinueTaxiingItem release => Phrase.Plain("continue taxiing") + Runways(release.OnTheWay),
            CrossRunwayItem cross => Cross(cross),
            HoldPositionItem => Phrase.Plain("hold position"),
            ContactItem contact => Contact(contact),
            PushbackItem push => Push(push),
            StandByItem standby => StandBy(standby),
            _ => throw new ArgumentException($"a controller has no words for {item.GetType().Name}", nameof(item)),
        };

    /// <summary>"runway 30, taxi via T, U, W" (7110.65 3-7-2.b) or "taxi to gate 29 via W, V" (3-7-2.a), then the runways.</summary>
    private static Phrase Taxi(TaxiItem taxi)
    {
        Phrase movement = Lead(taxi.To) + Via(taxi.Path) + Runways(taxi.OnTheWay);
        return taxi.Condition switch
        {
            null => movement,
            // The aircraft does not move until the traffic has passed, so the wait is heard first (7110.65 3-7-2.a "BEHIND (traffic)").
            { Form: TaxiConditionForm.Behind } wait => Awaited("behind", wait.Traffic) + Phrase.Plain(", ") + movement,
            // The aircraft starts at once and yields on the way, so the yield comes after everything on that way.
            { Form: TaxiConditionForm.GiveWay } wait => movement + Phrase.Plain(", ") + Awaited("give way to", wait.Traffic),
            _ => throw new ArgumentOutOfRangeException(nameof(taxi), taxi.Condition.Form, "no words for this form"),
        };
    }

    /// <summary>"behind the Southwest taxiing east on T" or "give way to the Southwest taxiing east on T".</summary>
    private static Phrase Awaited(string lead, TrafficOnRoute awaited)
    {
        (Traffic traffic, CompassPoint? way, string? taxiway) = awaited;
        Phrase moving = (way is { } toward) ? Phrase.Plain($" taxiing {Compass.Word(toward)}") : Phrase.None;
        Phrase where = (taxiway is null) ? Phrase.None : Phrase.Plain(" on ") + Phrase.Taxiway(taxiway);
        return Phrase.Plain($"{lead} the ") + TrafficWords.Called(traffic) + moving + where;
    }

    private static Phrase Lead(TaxiTo to) =>
        to switch
        {
            ToRunway end => Phrase.Runway(end.Runway) + Phrase.Plain(", taxi"),
            ToStand end => Phrase.Plain("taxi to ") + Phrase.Stand(end.Stand),
            _ => throw new ArgumentException($"no words for {to.GetType().Name}", nameof(to)),
        };

    /// <summary>" via W, V"; a runway taxied along is "on runway 28R" (7110.65 3-7-2.a). Empty for a path that names nothing.</summary>
    private static Phrase Via(IReadOnlyList<PathPiece> path)
    {
        Phrase words = Phrase.None;
        for (int i = 0; i < path.Count; i++)
        {
            string lead = (i == 0) ? " " : ", ";
            string link = (path[i].Kind == PathPieceKind.Runway) ? "on " : ((i == 0) ? "via " : "");
            words += Phrase.Plain(lead + link) + Named(path[i]);
        }

        return words;
    }

    /// <summary>
    /// ", cross runway 28L" for each runway cleared, then ", hold short of runway 30" or ", hold short of Z2" (7110.65 3-7-2.a to .c).
    /// </summary>
    private static Phrase Runways(RunwaysOnTheWay ahead)
    {
        Phrase words = Phrase.None;
        foreach (string runway in ahead.Cross)
        {
            words += Phrase.Plain(", cross ") + Phrase.Runway(runway);
        }

        return (ahead.HoldShortOf is { } stop) ? words + Phrase.Plain(", hold short of ") + Named(stop) : words;
    }

    private static Phrase Named(PathPiece piece) => (piece.Kind == PathPieceKind.Runway) ? Phrase.Runway(piece.Name) : Phrase.Taxiway(piece.Name);

    /// <summary>"cross runway 28R at B" (7110.65 3-7-2.a), then the runways after it.</summary>
    private static Phrase Cross(CrossRunwayItem cross)
    {
        Phrase at = (cross.AtTaxiway is { } taxiway) ? Phrase.Plain(" at ") + Phrase.Taxiway(taxiway) : Phrase.None;
        return Phrase.Plain("cross ") + Phrase.Runway(cross.Runway) + at + Runways(cross.OnTheWay);
    }

    /// <summary>"contact Tower, 127.2" (7110.65 2-1-17.b).</summary>
    private static Phrase Contact(ContactItem contact)
    {
        var frequency = new Phrase(contact.FrequencyMhz.ToString("0.0##", CultureInfo.InvariantCulture), NumberWords.Frequency(contact.FrequencyMhz));
        return Phrase.Plain("contact ") + NameOf(contact.Position) + Phrase.Plain(", ") + frequency;
    }

    private static Phrase Push(PushbackItem push)
    {
        Phrase onto = Phrase.Plain("pushback onto ") + PlaceOf(push.Onto);
        Phrase facing = (push.Facing is { } way) ? Phrase.Plain($", {(way.ByTail ? "tail" : "face")} {Compass.Word(way.Toward)}") : Phrase.None;
        return push.AtYourDiscretion
            ? onto + Phrase.Plain(" at your discretion") + facing + Phrase.Plain(", call for taxi")
            : onto + Phrase.Plain(" approved") + facing;
    }

    private static Phrase PlaceOf(PushPlace place) =>
        place switch
        {
            OntoTaxiway onto => Phrase.Taxiway(onto.Taxiway),
            OntoSpot onto => Phrase.Stand(new StandName(StandNoun.Spot, onto.Spot)),
            _ => throw new ArgumentException($"no words for {place.GetType().Name}", nameof(place)),
        };

    private static Phrase StandBy(StandByItem standby)
    {
        var words = Phrase.Plain("stand by");
        return (standby.Reason is { } reason) ? words + Phrase.Plain(", ") + StandbyWords.Of(reason) : words;
    }
}
