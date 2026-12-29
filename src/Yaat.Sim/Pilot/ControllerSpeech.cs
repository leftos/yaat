using Yaat.Sim.Authoring;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The words an AI controller says for a command it issued, written and spoken. This decides what is said, from the command and
/// the situation, and <see cref="ControllerWords"/> words it. They follow the command: nothing is said that it does not hold, and
/// a command no AI position issues has no words.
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

        Name? station = context.FirstTransmission ? RadioName(context.RadioName) : null;
        var framing = new Framing(station, CallsignPlace.First, CallsignPlace.First);
        Said said = ControllerWords.Say(new Utterance(Callsign(context.Aircraft, context.ShortenRegistration), framing, [instruction]));
        return new PilotSpeechText(said.Written, said.Spoken);
    }

    private static ControllerItem? Instruction(ParsedCommand command, ControllerSpeechContext context) =>
        command switch
        {
            TaxiCommand taxi => Taxi(taxi, context),
            CrossRunwayCommand cross => Cross(cross, context),
            HoldPositionCommand => new HoldPositionItem(),
            ContactCommand contact => Contact(contact, context),
            PushbackCommand push => Push(push, context.PushAtYourDiscretion),
            AcknowledgePilotContactCommand standby => new StandByItem(ReasonOf(standby, context.StandbyReason)),
            _ => null,
        };

    /// <summary>
    /// The callsign: an airline's telephony and flight number, else the registration, with "heavy" or "super" (7110.65 2-4-14,
    /// 2-4-20). Only a U.S. registration has a shorter form (2-4-9).
    /// </summary>
    private static CallsignForms Callsign(AircraftState aircraft, bool shorten)
    {
        string callsign = aircraft.Callsign.Trim().ToUpperInvariant();
        string written =
            ((ScenarioFleetRealism.AirlineOf(callsign) is { } airline) && (TrafficName.AirlineWords(airline) is { } telephony))
                ? $"{telephony.Written} {callsign[airline.Length..]}"
                : callsign;
        Said? shortened =
            (shorten && (CallsignParser.ShortenedNNumberSpoken(callsign) is { } spoken)) ? new Said($"N{callsign[^3..]}", spoken) : null;
        return new CallsignForms(new Said(written, CallsignParser.IcaoToSpoken(callsign)), shortened, TrafficName.WakeOf(aircraft.AircraftType));
    }

    private static Name RadioName(string name) => new(name.Trim(), name.Trim().ToLowerInvariant());

    /// <summary>
    /// The runway or the stand, the path and the runways on the route (<see cref="RunwayBars"/>). Null for a form no AI position
    /// issues (<see cref="IsIssued"/>).
    /// </summary>
    private static TaxiItem? Taxi(TaxiCommand taxi, ControllerSpeechContext context)
    {
        if (!IsIssued(taxi))
        {
            return null;
        }

        ControllerTaxiRoute route =
            context.TaxiRoute ?? throw new ArgumentException("a TAXI needs the route it resolves to, for the runways on it", nameof(context));
        TaxiTo to = taxi.DestinationRunway is { } runway ? new ToRunway(runway) : new ToStand(StandNamed(taxi.DestinationParking!));
        return new TaxiItem(to, [.. taxi.Path.Select(PieceOf)], RunwayBars(taxi, route));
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

    private static PathPiece PieceOf(string name) => new(CommandParser.IsRunwayArg(name) ? PathPieceKind.Runway : PathPieceKind.Taxiway, name);

    /// <summary>
    /// The runways on the route, in its order and each once (7110.65 3-7-2.a to .c): to cross each cleared one up to the first bar
    /// that is not, then to hold short of that one, and nothing beyond it. The departure runway's own
    /// bar is left out, since the runway assignment says it, and so are the route's unsaid bars.
    /// </summary>
    private static RunwaysOnTheWay RunwayBars(TaxiCommand taxi, ControllerTaxiRoute taxiRoute)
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
        return new RunwaysOnTheWay(cleared, holdShort);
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

    /// <summary>Whether <paramref name="bar"/> is a runway's bar on the way, other than the departure runway's own.</summary>
    private static bool IsRunwayOnTheWay(HoldShortPoint bar) =>
        (bar.Reason != HoldShortReason.DestinationRunway) && (bar.TargetName is { Length: > 0 }) && HoldingShortPhase.ProtectsRunway(bar);

    /// <summary>
    /// The runway to cross and where (7110.65 3-7-2.a), then each runway already cleared to cross before the next hold short
    /// (3-7-2.c) and the one to hold short of when one ahead is not cleared. Null unless the command crosses one runway and says
    /// nothing else.
    /// </summary>
    private static CrossRunwayItem? Cross(CrossRunwayCommand cross, ControllerSpeechContext context)
    {
        if ((cross is not { RunwayIds: [{ } runway], HoldShorts.Count: 0, Expedite: false }) || !HoldingShortPhase.IsRunwayTargetName(runway))
        {
            return null;
        }

        return new CrossRunwayItem(
            runway,
            context.CrossingTaxiway,
            new RunwaysOnTheWay(context.CrossingClearedRunways, context.CrossingHoldShortRunway)
        );
    }

    /// <summary>
    /// "contact Tower, 127.2" (7110.65 2-1-17.b): within the facility, or between a tower and a TRACON of the same name, the
    /// position's function alone, else its radio name; a center keeps its name. Null for a bare <c>CT</c>, which names no position.
    /// </summary>
    private static ContactItem? Contact(ContactCommand contact, ControllerSpeechContext context)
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
        return new ContactItem(RadioName((leavesLocationOut && hasFunction) ? function : target.RadioName), target.FrequencyMhz);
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
    private static PushbackItem? Push(PushbackCommand push, bool atYourDiscretion)
    {
        PushPlace? onto = push switch
        {
            { Forced: true } or { FacingTaxiway: not null } or { Destination.ForcedKind: not null } => null,
            { Destination.Spot: { } spot } => new OntoSpot(spot),
            { Destination: null, Taxiway: { } taxiway } => new OntoTaxiway(taxiway),
            _ => null,
        };
        return (onto is null) ? null : new PushbackItem(onto, FacingOf(push), atYourDiscretion);
    }

    /// <summary>The cardinal the push names, by the end of the aircraft it was named for; null without one.</summary>
    private static PushFacing? FacingOf(PushbackCommand push)
    {
        if (push.MagneticHeading is not { } heading)
        {
            return null;
        }

        MagneticHeading named = push.IsTail ? heading.ToReciprocal() : heading;
        return new PushFacing(push.IsTail, Compass.Nearest(named.Degrees));
    }

    /// <summary>The reason the command carries: in the words made with it, else as it was typed; null for a bare one.</summary>
    private static HostReason? ReasonOf(AcknowledgePilotContactCommand standby, PilotSpeechText? words) =>
        (standby.Reason is { Length: > 0 } typed)
            ? new HostReason((words is null) ? new Said(typed, typed) : new Said(words.Terminal, words.Tts))
            : null;

    /// <summary>A stand with the noun the pilot reads it back with (<see cref="PilotResponder.StandNoun"/>).</summary>
    internal static StandName StandNamed(string name) =>
        new(
            PilotResponder.StandNoun(name) switch
            {
                "" => StandNoun.None,
                "gate" => StandNoun.Gate,
                "parking" => StandNoun.Parking,
                { } noun => throw new InvalidOperationException($"no stand noun for {noun}"),
            },
            name
        );
}
