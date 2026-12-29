using System.Globalization;

namespace Yaat.Phraseology;

/// <summary>The words of the airborne check-ins after the callsign.</summary>
internal static class CheckInWords
{
    internal static Phrase Tower(TowerCheckInItem item)
    {
        Phrase runway = item.Runway is { Length: > 0 } id ? Clause(Phrase.Runway(id)) : Phrase.None;
        return runway + Assigned(item.Assigned) + End(item.Atis);
    }

    internal static Phrase Radar(RadarCheckInItem item)
    {
        Phrase vertical = item.Vertical is { } state ? Clause(Vertical(state)) : Phrase.None;
        return vertical + Assigned(item.Assigned) + End(item.Atis);
    }

    internal static Phrase Vfr(VfrCheckInItem item)
    {
        Phrase type = item.Type is { } name ? Clause(Spelled(name)) : Phrase.None;
        Phrase altitude = item.AltitudeFt > 0 ? Phrase.Plain(" at ") + PilotWords.Altitude(item.AltitudeFt) : Phrase.None;
        Phrase anchor = item.Anchor is { } field ? Phrase.Plain(" of ") + Spelled(field) : Phrase.None;
        Phrase position = Clause(PilotWords.Position(item.Miles, item.Direction)) + anchor;
        Phrase where = item.ToCenter ? altitude + position : position + altitude;
        return type + where + Assigned(item.Assigned) + Clause(Intent(item.Intent)) + End(item.Atis);
    }

    private static Phrase Clause(Phrase words) => Phrase.Plain(", ") + words;

    private static Phrase End(char? atis) => Phrase.Plain($"{PilotWords.AtisClause(atis)}.");

    private static Phrase Spelled(Name name) => new(name.Written, name.Spoken);

    private static Phrase Vertical(VerticalState state) =>
        state switch
        {
            VerticalState.Level level => Level(level.AltitudeFt),
            VerticalState.Leaving leaving => Leaving(leaving),
            VerticalState.Via via => Via(via),
            _ => throw new ArgumentException($"Unknown vertical state {state.GetType().Name}", nameof(state)),
        };

    private static Phrase Level(int altitudeFt)
    {
        Phrase altitude = PilotWords.Altitude(altitudeFt);
        return NumberWords.IsFlightLevel(altitudeFt) ? altitude : Phrase.Plain("level ") + altitude;
    }

    private static Phrase Leaving(VerticalState.Leaving leaving)
    {
        Phrase toward = leaving.TowardFt is { } feet ? Phrase.Plain(" to ") + PilotWords.Altitude(feet) : Phrase.None;
        string verb = leaving.Climbing ? "climbing" : "descending";
        return Phrase.Plain("leaving ") + PilotWords.Altitude(leaving.FromFt) + Phrase.Plain($", {verb}") + toward;
    }

    private static Phrase Via(VerticalState.Via via)
    {
        Phrase target = via.ForFt is { } feet ? Phrase.Plain(" for ") + PilotWords.Altitude(feet) : Phrase.None;
        (string verb, string kind) = via.Climbing ? ("climbing", "departure") : ("descending", "arrival");
        return Phrase.Plain("leaving ")
            + PilotWords.Altitude(via.FromFt)
            + target
            + Phrase.Plain($", {verb} via the ")
            + Spelled(via.Procedure)
            + Phrase.Plain($" {kind}");
    }

    private static Phrase Assigned(AssignedVector assigned)
    {
        Phrase heading = assigned.Heading is { } degrees
            ? Clause(Phrase.Plain("heading ") + new Phrase(Compact.Heading(degrees), NumberWords.HeadingDigits(degrees)))
            : Phrase.None;
        Phrase speed = assigned.Speed is { } given ? Clause(Phrase.Plain("assigned ") + Speed(given)) : Phrase.None;
        return heading + speed;
    }

    private static Phrase Speed(AssignedSpeed speed) =>
        speed switch
        {
            AssignedSpeed.MaximumForward => Phrase.Plain("maximum forward speed"),
            AssignedSpeed.Knots knots => new Phrase(knots.Speed.ToString(CultureInfo.InvariantCulture), NumberWords.Speed(knots.Speed))
                + Phrase.Plain($" knots{Bound(knots.Bound)}"),
            AssignedSpeed.Mach mach => Phrase.Plain("Mach ")
                + new Phrase(mach.Number.ToString(".00", CultureInfo.InvariantCulture), NumberWords.Mach(mach.Number)),
            _ => throw new ArgumentException($"Unknown assigned speed {speed.GetType().Name}", nameof(speed)),
        };

    private static string Bound(SpeedBound bound) =>
        bound switch
        {
            SpeedBound.None => "",
            SpeedBound.OrGreater => " or greater",
            SpeedBound.OrLess => " or less",
            _ => throw new ArgumentOutOfRangeException(nameof(bound), bound, "a speed bound without words"),
        };

    private static Phrase Intent(VfrIntent intent) =>
        intent switch
        {
            VfrIntent.InboundForLanding => Phrase.Plain("inbound for landing"),
            VfrIntent.RequestLanding => Phrase.Plain("request landing"),
            VfrIntent.Transition transition => Phrase.Plain($"request transition {Bound(transition.Bound)}") + To(transition.To),
            VfrIntent.BravoTransition bravo => Phrase.Plain($"request Bravo transition {Bound(bravo.Bound)}") + To(bravo.To),
            VfrIntent.FollowingTo following => Phrase.Plain("request flight following") + To(following.Airport),
            VfrIntent.FollowingVfr following => Phrase.Plain($"request flight following, VFR {Bound(following.Bound)}"),
            _ => throw new ArgumentException($"Unknown VFR intent {intent.GetType().Name}", nameof(intent)),
        };

    private static string Bound(CompassPoint direction) => $"{Compass.Word(direction)}bound";

    private static Phrase To(Name? airport) => airport is { } name ? Phrase.Plain(" to ") + Spelled(name) : Phrase.None;
}
