using System.Globalization;
using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The words an AI controller says for a command it issued, in 7110.65 phraseology, written and spoken. They follow the
/// command: nothing is said that it does not hold, and a command no AI position issues has no words.
/// </summary>
public static class ControllerSpeech
{
    /// <summary>
    /// The transmission of <paramref name="command"/>: the callsign, the position's radio name on its first transmission to the
    /// aircraft (7110.65 2-4-8), then the instruction. Null for a command, or a form of one, that no AI position issues.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The command is a <c>TAXI</c> or a <c>CT</c> and <paramref name="context"/> lacks its route or its target, or its target is another
    /// position than the <c>CT</c> names.
    /// </exception>
    public static PilotSpeechText? Say(ParsedCommand command, ControllerSpeechContext context)
    {
        if (Instruction(command, context) is not { } instruction)
        {
            return null;
        }

        PushWords address = Callsign(context.Aircraft, context.ShortenRegistration);
        if (context.FirstTransmission)
        {
            address += PushWords.Plain(", ") + RadioName(context.RadioName);
        }

        PushWords said = address + PushWords.Plain(", ") + instruction;
        return new PilotSpeechText(said.Terminal, PilotResponder.NormalizeForTts(said.Tts));
    }

    private static PushWords? Instruction(ParsedCommand command, ControllerSpeechContext context) =>
        command switch
        {
            TaxiCommand taxi => Taxi(taxi, context),
            CrossRunwayCommand cross => Cross(cross, context),
            HoldPositionCommand => PushWords.Plain("hold position"),
            ContactCommand contact => Contact(contact, context),
            PushbackCommand push => Push(push, context.PushAtYourDiscretion),
            AcknowledgePilotContactCommand standby => StandBy(standby, context.StandbyReason),
            _ => null,
        };

    /// <summary>
    /// The callsign: an airline's telephony and flight number, else the registration, with "heavy" or "super" (7110.65 2-4-14,
    /// 2-4-20). Only a U.S. registration has a shorter form (2-4-9).
    /// </summary>
    private static PushWords Callsign(AircraftState aircraft, bool shorten)
    {
        PilotSpeechContext form = PilotSpeechContext.Canonical with { ShortenCallsign = shorten };
        string callsign = aircraft.Callsign.Trim().ToUpperInvariant();
        string written = callsign;
        if ((ScenarioFleetRealism.AirlineOf(callsign) is { } airline) && (TrafficName.AirlineWords(airline) is { } telephony))
        {
            written = $"{telephony.Written} {callsign[airline.Length..]}";
        }
        else if (shorten && (CallsignParser.ShortenedNNumberSpoken(callsign) is not null))
        {
            written = $"N{callsign[^3..]}";
        }

        string suffix = (PilotResponder.WakeClassSuffix(aircraft) is { } wake) ? $" {wake}" : "";
        return new PushWords(written + suffix, PilotResponder.SpokenReadbackCallsign(aircraft, form));
    }

    private static PushWords RadioName(string name) => new(name.Trim(), name.Trim().ToLowerInvariant());

    /// <summary>
    /// "runway 30, taxi via T, U, W" (7110.65 3-7-2.b) or "taxi to gate 29 via W, V" (3-7-2.a), then the runways on the route
    /// (<see cref="RunwayBars"/>).
    /// </summary>
    private static PushWords? Taxi(TaxiCommand taxi, ControllerSpeechContext context)
    {
        if (!IsIssued(taxi))
        {
            return null;
        }

        ControllerTaxiRoute route =
            context.TaxiRoute ?? throw new ArgumentException("a TAXI needs the route it resolves to, for the runways on it", nameof(context));
        PushWords words = taxi.DestinationRunway is { } runway
            ? Runway(runway) + PushWords.Plain(", taxi")
            : PushWords.Plain("taxi to ") + Stand(taxi.DestinationParking!);
        return words + Via(taxi.Path) + RunwayBars(taxi, route);
    }

    /// <summary>
    /// Whether an AI position issues this form of <c>TAXI</c>: named taxiways to one runway or one stand, with no modifier. The
    /// others hold parts these words would drop.
    /// </summary>
    private static bool IsIssued(TaxiCommand taxi)
    {
        bool oneDestination = (taxi.DestinationRunway is null) != (taxi.DestinationParking is null);
        bool plainPath = taxi.Path.All(name => name.IndexOfAny(['#', '~']) < 0) && (taxi.PathTurnHints?.All(hint => hint is null) ?? true);
        return oneDestination
            && plainPath
            && taxi is { HoldShorts.Count: 0, CrossRunways: null or { Count: 0 }, DestinationSpot: null, Expedite: false, NoDelete: false };
    }

    /// <summary>" via W, V"; a runway taxied along is "on runway 28R" (7110.65 3-7-2.a). Empty for a path that names nothing.</summary>
    private static PushWords Via(List<string> path)
    {
        PushWords words = PushWords.None;
        for (int i = 0; i < path.Count; i++)
        {
            bool isRunway = CommandParser.IsRunwayArg(path[i]);
            string lead = (i == 0) ? " " : ", ";
            string link = isRunway ? "on " : ((i == 0) ? "via " : "");
            words += PushWords.Plain(lead + link) + (isRunway ? Runway(path[i]) : PushWords.Taxiway(path[i]));
        }

        return words;
    }

    /// <summary>
    /// The runways on the route, in its order and each once (7110.65 3-7-2.a to .c): ", cross runway 28L" for each cleared one up to
    /// the first bar that is not, then ", hold short of runway 28R" for that one, and nothing beyond it. The departure runway's own
    /// bar is left out, since the runway assignment says it, and so are the route's unsaid bars.
    /// </summary>
    private static PushWords RunwayBars(TaxiCommand taxi, ControllerTaxiRoute taxiRoute)
    {
        TaxiRoute route = taxiRoute.Route;
        List<string> named = [.. taxi.Path.Where(CommandParser.IsRunwayArg)];
        if (taxi.DestinationRunway is { } destination)
        {
            named.Add(destination);
        }

        IEnumerable<HoldShortPoint> bars = route
            .HoldShortPoints.Where(bar => IsRunwayOnTheWay(bar) && !taxiRoute.UnsaidBars.Contains(bar))
            .Where(bar => GroundCommandHandler.BarSegment(route, bar) != int.MaxValue)
            .OrderBy(bar => GroundCommandHandler.BarSegment(route, bar));
        (List<string> cleared, string? holdShort) = RunwaysAhead(
            bars,
            bar => PhraseologyVerbalizer.RunwayEndNamed(bar.TargetName!, named, taxiRoute.UnnamedEnd)
        );
        return Crossings(cleared, holdShort);
    }

    /// <summary>
    /// The runways <paramref name="bars"/>, in the route's order, are cleared to cross, each once, up to the first bar that is not
    /// cleared, and that bar's runway as the one to hold short of; nothing beyond it.
    /// </summary>
    /// <param name="bars">The runway bars ahead.</param>
    /// <param name="endOf">The runway end a bar is said by.</param>
    internal static (List<string> Cleared, string? HoldShort) RunwaysAhead(IEnumerable<HoldShortPoint> bars, Func<HoldShortPoint, string> endOf)
    {
        List<string> cleared = [];
        foreach (HoldShortPoint bar in bars)
        {
            string end = endOf(bar);
            if (!bar.IsCleared)
            {
                return (cleared, end);
            }

            if (!cleared.Contains(end, StringComparer.OrdinalIgnoreCase))
            {
                cleared.Add(end);
            }
        }

        return (cleared, null);
    }

    /// <summary>", cross runway 28L" for each of <paramref name="cleared"/>, then ", hold short of runway 30" when there is one.</summary>
    private static PushWords Crossings(IReadOnlyList<string> cleared, string? holdShort)
    {
        PushWords words = PushWords.None;
        foreach (string runway in cleared)
        {
            words += PushWords.Plain(", cross ") + Runway(runway);
        }

        return (holdShort is null) ? words : words + PushWords.Plain(", hold short of ") + Runway(holdShort);
    }

    /// <summary>Whether <paramref name="bar"/> is a runway's bar on the way, other than the departure runway's own.</summary>
    private static bool IsRunwayOnTheWay(HoldShortPoint bar) =>
        (bar.Reason != HoldShortReason.DestinationRunway) && (bar.TargetName is { Length: > 0 }) && HoldingShortPhase.ProtectsRunway(bar);

    /// <summary>
    /// "cross runway 28R at B" (7110.65 3-7-2.a), then each runway already cleared to cross before the next hold short
    /// (3-7-2.c) and ", hold short of runway 30" when one ahead is not cleared. Null unless the command crosses one runway and says
    /// nothing else.
    /// </summary>
    private static PushWords? Cross(CrossRunwayCommand cross, ControllerSpeechContext context)
    {
        if ((cross is not { RunwayIds: [{ } runway], HoldShorts.Count: 0, Expedite: false }) || !HoldingShortPhase.IsRunwayTargetName(runway))
        {
            return null;
        }

        PushWords words = PushWords.Plain("cross ") + Runway(runway);
        if (context.CrossingTaxiway is { } taxiway)
        {
            words += PushWords.Plain(" at ") + PushWords.Taxiway(taxiway);
        }

        return words + Crossings(context.CrossingClearedRunways, context.CrossingHoldShortRunway);
    }

    /// <summary>
    /// "contact Tower, 127.2" (7110.65 2-1-17.b): within the facility, or between a tower and a TRACON of the same name, the
    /// position's function alone, else its radio name; a center keeps its name. Null for a bare <c>CT</c>, which names no position.
    /// </summary>
    private static PushWords? Contact(ContactCommand contact, ControllerSpeechContext context)
    {
        if (contact.Target is not { } named)
        {
            return null;
        }

        ControllerContactTarget target =
            context.ContactTarget ?? throw new ArgumentException("a CT needs the position it sends the aircraft to", nameof(context));
        if (!string.Equals(named, target.Callsign.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"the CT names {named} and the context's position is {target.Callsign}", nameof(context));
        }

        string function = FacilityShortname.From(target.Callsign);
        bool hasFunction = !string.Equals(function, target.Callsign.Trim(), StringComparison.Ordinal);
        bool sharesTheName = (function != "Center") && HaveTheSameLocation(context.RadioName, target.RadioName);
        bool leavesLocationOut = target.SameFacility || sharesTheName;
        var frequency = new PushWords(
            target.FrequencyMhz.ToString("0.0##", CultureInfo.InvariantCulture),
            PhraseologyVerbalizer.FrequencyToWords(target.FrequencyMhz)
        );
        return PushWords.Plain("contact ")
            + RadioName((leavesLocationOut && hasFunction) ? function : target.RadioName)
            + PushWords.Plain(", ")
            + frequency;
    }

    /// <summary>Whether two radio names are equal but for their last word ("Monterey Tower", "Monterey Approach").</summary>
    private static bool HaveTheSameLocation(string one, string other) =>
        (LocationOf(one) is { } location) && string.Equals(location, LocationOf(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>A radio name without its last word; null for a name of one word.</summary>
    private static string? LocationOf(string radioName)
    {
        string name = radioName.Trim();
        int lastSpace = name.LastIndexOf(' ');
        return (lastSpace < 0) ? null : name[..lastSpace].TrimEnd();
    }

    /// <summary>
    /// "pushback onto T approved, face south", or, from a stand flagged for it, "pushback onto T at your discretion, face south,
    /// call for taxi". Null for a push that names neither a taxiway nor a spot, forces the tug's motion or faces a taxiway.
    /// </summary>
    private static PushWords? Push(PushbackCommand push, bool atYourDiscretion)
    {
        PushWords? onto = push switch
        {
            { Forced: true } or { FacingTaxiway: not null } or { Destination.ForcedKind: not null } => null,
            { Destination.Spot: { } spot } => PushWords.Named("spot", spot),
            { Destination: null, Taxiway: { } taxiway } => PushWords.Taxiway(taxiway),
            _ => null,
        };
        if (onto is not { } place)
        {
            return null;
        }

        PushWords words = PushWords.Plain("pushback onto ") + place;
        PushWords facing = PushReadbackPhrases.Facing(push);
        return atYourDiscretion
            ? words + PushWords.Plain(" at your discretion") + facing + PushWords.Plain(", call for taxi")
            : words + PushWords.Plain(" approved") + facing;
    }

    /// <summary>"stand by", then the reason the command carries: in the words made with it, else as it was typed.</summary>
    private static PushWords StandBy(AcknowledgePilotContactCommand standby, PilotSpeechText? reason)
    {
        var words = PushWords.Plain("stand by");
        if (standby.Reason is not { Length: > 0 } typed)
        {
            return words;
        }

        return words + PushWords.Plain(", ") + ((reason is null) ? PushWords.Plain(typed) : new PushWords(reason.Terminal, reason.Tts));
    }

    private static PushWords Runway(string runway) =>
        new($"runway {PhraseologyVerbalizer.CompactRunway(runway)}", $"runway {PhraseologyVerbalizer.SpellRunway(runway)}");

    /// <summary>A stand with the noun the pilot reads it back with: "gate 29", "parking RON9", or a name that reads as a word alone.</summary>
    private static PushWords Stand(string name)
    {
        string noun = PilotResponder.StandNoun(name);
        return (noun.Length == 0) ? new PushWords(name, PhraseologyVerbalizer.SpellDestinationName(name, noun)) : PushWords.Named(noun, name);
    }
}
