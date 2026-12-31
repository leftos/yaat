using System.Globalization;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Commands;

/// <summary>What a facility word or a radio name comes to: a track owner, a position, or a refusal that says what to give.</summary>
internal abstract record FacilityWordTarget
{
    internal sealed record WithPeer(TrackOwner Owner) : FacilityWordTarget;

    internal sealed record AtPosition(PositionConfig Config) : FacilityWordTarget;

    internal sealed record Refused(string Message) : FacilityWordTarget;
}

/// <summary>
/// Resolves the facility words of CT and MON (<c>TWR</c>, <c>GND</c>, <c>DEP</c>, <c>APP</c>, <c>CTR</c>) to the position of
/// that kind that works the aircraft's airport, and a radio name (<c>OAKLAND TOWER</c>) to the position that carries it. Where
/// several stay open on different frequencies the answer is a refusal that asks for the frequency.
///
/// <para>It reads the configuration, the aircraft, the student's position and the scenario's online positions, all of which a
/// recording holds, so a replay picks the same position. AI staffing and CRC presence are not recorded and are not read.</para>
/// </summary>
internal sealed class FacilityWordResolver
{
    /// <summary>A refusal lists the frequencies to choose from only while the list is short enough to choose from.</summary>
    private const int MostFrequenciesListed = 4;

    private readonly ArtccConfigRoot _config;
    private readonly AircraftState _aircraft;
    private readonly DispatchContext _ctx;
    private readonly ContactAirport _at;
    private readonly PositionConfig? _student;
    private readonly List<PositionConfig> _online;

    private FacilityWordResolver(ArtccConfigRoot config, AircraftState aircraft, DispatchContext ctx)
    {
        _config = config;
        _aircraft = aircraft;
        _ctx = ctx;
        _at = ContactAirport.Of(aircraft, config);
        _student = ctx.StudentPosition is { } student ? PositionOf(config, student) : null;
        _online = OnlineOthers(config, ctx, _student);
    }

    /// <summary>Resolves a CT or MON argument that is a facility word or a radio name.</summary>
    /// <param name="target">The command's argument.</param>
    /// <param name="aircraft">The aircraft told to contact or monitor.</param>
    /// <param name="ctx">The dispatch context.</param>
    /// <returns>The outcome, or null when the argument is neither, or a radio name no position carries.</returns>
    public static FacilityWordTarget? Resolve(string target, AircraftState aircraft, DispatchContext ctx)
    {
        if (ctx.ArtccConfig is not { } config)
        {
            return null;
        }

        if (FacilityWord.FromWord(target) is { } word)
        {
            return new FacilityWordResolver(config, aircraft, ctx).ResolveWord(word);
        }

        return FacilityWord.FromRadioName(target) is { } kind ? new FacilityWordResolver(config, aircraft, ctx).ResolveRadioName(target, kind) : null;
    }

    private FacilityWordTarget ResolveWord(FacilityWord word)
    {
        if ((word == FacilityWord.Tower) || (word == FacilityWord.Ground))
        {
            return ResolveCab(word);
        }

        if (HandoffPeerOf(word) is { } peer)
        {
            return new FacilityWordTarget.WithPeer(peer);
        }

        if (word == FacilityWord.Departure)
        {
            if (_at.Leg != ContactLeg.Departure)
            {
                return NoneOpen(word);
            }

            if (ClearedDeparture() is { } cleared)
            {
                return new FacilityWordTarget.AtPosition(cleared);
            }
        }

        List<PositionConfig> staffed = StaffedOf(word);
        return (staffed.Count == 0) ? NoneOpen(word) : Narrow(staffed, word.Plural);
    }

    private static FacilityWordTarget.Refused NoneOpen(FacilityWord word) => new($"no {word.Noun} position is known, give the frequency");

    private FacilityWordTarget ResolveCab(FacilityWord word)
    {
        if (_at.AirportId is not { } airport)
        {
            return new FacilityWordTarget.Refused($"no airport is known for {_aircraft.Callsign}, give the frequency");
        }

        if (AiPositionResolver.FindCabFacility(_config.Facility, airport) is not { } cab)
        {
            return new FacilityWordTarget.Refused($"no {word.Noun} at {airport.ToUpperInvariant()}");
        }

        // A TRACON facility can list the cab's positions again under its own ids: the student or an online position there is
        // one of the airport's too.
        List<PositionConfig> candidates = cab.Positions.FindAll(p => word.Names(p.Callsign));
        candidates.AddRange(StaffedOf(word).Where(p => IsNamedForAirport(p.Callsign, airport) && !candidates.Exists(c => c.Id == p.Id)));

        // A combined facility lists the cabs of several fields, whose towers are no choice for an aircraft at one of them.
        if (candidates.Exists(p => IsNamedForAirport(p.Callsign, airport)))
        {
            candidates.RemoveAll(p => !IsNamedForAirport(p.Callsign, airport));
        }

        return (candidates.Count == 0)
            ? new FacilityWordTarget.Refused($"no {word.Noun} at {cab.Id}")
            : Narrow(candidates, $"{word.Plural} at {cab.Id}");
    }

    private static bool IsNamedForAirport(string callsign, string airport) =>
        NavigationDatabase.AirportIdsMatch(callsign[..callsign.IndexOf('_')], airport);

    private FacilityWordTarget? ResolveRadioName(string target, FacilityWord kind)
    {
        string name = string.Join(' ', FacilityWord.Words(target));
        var matches = new List<PositionConfig>();
        CollectByRadioName(_config.Facility, name, matches);

        List<PositionConfig> ofKind = matches.FindAll(p => AnswersTo(kind, p.Callsign));
        List<PositionConfig> candidates = (ofKind.Count > 0) ? ofKind : matches;
        if (candidates.Count == 0)
        {
            return null;
        }

        if ((HandoffPeerOf(kind) is { } peer) && candidates.Exists(p => p.Callsign.Equals(peer.Callsign, StringComparison.OrdinalIgnoreCase)))
        {
            return new FacilityWordTarget.WithPeer(peer);
        }

        if ((kind == FacilityWord.Departure) && (ClearedDeparture() is { } cleared) && candidates.Exists(p => p.Id == cleared.Id))
        {
            return new FacilityWordTarget.AtPosition(cleared);
        }

        return Narrow(candidates, $"positions named {name.ToUpperInvariant()}");
    }

    private static void CollectByRadioName(FacilityConfig facility, string name, List<PositionConfig> matches)
    {
        matches.AddRange(
            facility.Positions.Where(p => string.Join(' ', FacilityWord.Words(p.RadioName)).Equals(name, StringComparison.OrdinalIgnoreCase))
        );
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectByRadioName(child, name, matches);
        }
    }

    /// <summary>
    /// Whether a position answers to a word a controller has narrowed otherwise, by a handoff or a radio name. A TRACON position
    /// works departures and arrivals alike, so either of its words takes either callsign suffix.
    /// </summary>
    private static bool AnswersTo(FacilityWord word, string callsign) => word.IsTerminalRadar ? IsTerminalRadar(callsign) : word.Names(callsign);

    private static bool IsTerminalRadar(string callsign) => FacilityWord.Departure.Names(callsign) || FacilityWord.Approach.Names(callsign);

    /// <summary>The position the handoff under way or just accepted goes to, when it answers to the word.</summary>
    private TrackOwner? HandoffPeerOf(FacilityWord word)
    {
        TrackOwner? peer = ContactCommandHandler.HandoffTargetOf(_aircraft);
        return ((peer is not null) && AnswersTo(word, peer.Callsign)) ? peer : null;
    }

    /// <summary>
    /// A departure's TRACON position on the departure frequency of its sent clearance, else on its filed SID's default; null for
    /// any other aircraft.
    /// </summary>
    private PositionConfig? ClearedDeparture() =>
        (_at.Leg == ContactLeg.Departure) ? RadarPositionOn(_aircraft.Clearance.DepFreq) ?? RadarPositionOn(SidDepartureFrequency()) : null;

    private string? SidDepartureFrequency()
    {
        if (
            (_at.AirportId is not { } airport)
            || (NavigationDatabase.InstanceOrNull is not { } navDb)
            || (FiledProcedureLookup.FindSid(navDb, airport, _aircraft.FlightPlan.Route) is not { } sid)
        )
        {
            return null;
        }

        return _config.GetSidTdlsDepartureFrequency(airport, sid.Id, _aircraft.Clearance.Transition);
    }

    private PositionConfig? RadarPositionOn(string? frequency)
    {
        if (!double.TryParse(frequency, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz))
        {
            return null;
        }

        List<PositionConfig> onIt =
        [
            .. _config
                .FindPositionsByFrequency(mhz, _ctx.FacilityHint, new FrequencyListener(_ctx.StudentPosition, _at.AirportId))
                .Where(p => IsTerminalRadar(p.Callsign)),
        ];
        return (onIt.Count == 0) ? null : Preferred(onIt);
    }

    /// <summary>
    /// The one of <paramref name="candidates"/> that is meant: they share one frequency, or one frequency alone is online, or
    /// none is and the student works one. Otherwise a refusal naming the frequencies.
    /// </summary>
    private FacilityWordTarget Narrow(List<PositionConfig> candidates, string what)
    {
        List<List<PositionConfig>> channels = [.. candidates.GroupBy(p => p.Frequency).Select(g => g.ToList())];
        List<List<PositionConfig>> online = channels.FindAll(c => c.Exists(IsOnline));
        List<PositionConfig>? meant = (channels.Count, online.Count) switch
        {
            (1, _) => channels[0],
            (_, 1) => online[0],
            (_, 0) => channels.Find(c => c.Exists(IsStudent)),
            _ => null,
        };
        return meant is null
            ? new FacilityWordTarget.Refused(AskForTheFrequency((online.Count > 1) ? online : channels, what))
            : new FacilityWordTarget.AtPosition(Preferred(meant));
    }

    private static string AskForTheFrequency(List<List<PositionConfig>> channels, string what)
    {
        string count = channels.Count switch
        {
            2 => "two",
            3 => "three",
            4 => "four",
            _ => channels.Count.ToString(CultureInfo.InvariantCulture),
        };
        if (channels.Count > MostFrequenciesListed)
        {
            return $"{count} {what}, give the frequency";
        }

        List<string> frequencies = [.. channels.Select(c => (c[0].Frequency / 1_000_000.0).ToString("0.0##", CultureInfo.InvariantCulture))];
        return $"{count} {what}: {string.Join(", ", frequencies.SkipLast(1))} or {frequencies[^1]}, give the frequency";
    }

    /// <summary>Among positions on one frequency, the student's own (the pilot is then on the student's side), then an online one.</summary>
    private PositionConfig Preferred(List<PositionConfig> onOneFrequency) =>
        onOneFrequency.Find(IsStudent) ?? onOneFrequency.Find(IsOnline) ?? onOneFrequency[0];

    private bool IsStudent(PositionConfig position) => position.Id == _student?.Id;

    private bool IsOnline(PositionConfig position) => _online.Exists(p => p.Id == position.Id);

    private List<PositionConfig> StaffedOf(FacilityWord word)
    {
        List<PositionConfig> staffed = _online.FindAll(p => word.Names(p.Callsign));
        if ((_student is { } student) && word.Names(student.Callsign))
        {
            staffed.Add(student);
        }

        return staffed;
    }

    /// <summary>
    /// The online positions without the student's, told apart by id: another position can carry the student's callsign on
    /// another frequency (SFO_GND is on two).
    /// </summary>
    private static List<PositionConfig> OnlineOthers(ArtccConfigRoot config, DispatchContext ctx, PositionConfig? student)
    {
        var online = new List<PositionConfig>();
        foreach (ResolvedAtcPosition position in ctx.AtcPositions)
        {
            if (position.Source.AutoConnect && (config.FindPosition(position.Source.PositionId).Position is { } found) && (found.Id != student?.Id))
            {
                online.Add(found);
            }
        }

        return online;
    }

    /// <summary>
    /// The configured position of a track owner. One callsign can be on several positions of a facility (SFO_GND is on two
    /// frequencies), so the owner's own sector decides before the callsign does.
    /// </summary>
    private static PositionConfig? PositionOf(ArtccConfigRoot config, TrackOwner owner) =>
        config.FindPositionsByCallsign(owner.Callsign).Find(p => config.ResolvePosition(p.Id) == owner)
        ?? config.FindPositionByCallsign(owner.Callsign, owner.FacilityId);
}
