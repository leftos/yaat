using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// What <see cref="OdpAvailability"/> and <c>CTO ODPnn</c> judge an obstacle departure for: the flight plan's part the
/// refusals read. The sim builds it from an aircraft (<see cref="From"/>); a client builds it from what it shows of one.
/// </summary>
/// <param name="Airport">The airport whose procedures apply: the assigned runway's airport, else the departure airport.</param>
/// <param name="Departure">The flight plan's departure airport; empty when it names none.</param>
/// <param name="Route">The filed route text, which the group selection and the filed-SID checks read.</param>
/// <param name="FlightRules">The flight plan's rules: <c>IFR</c>, <c>VFR</c> or <c>SVFR</c>.</param>
/// <param name="Callsign">The callsign the debug log names.</param>
/// <param name="FiledAltitudeFt">
/// The flight plan's filed altitude in feet, which an obstacle departure or VCOA climbing above it refuses when no altitude is
/// assigned (R24); null when the plan files none, which judges no filed altitude.
/// </param>
/// <param name="AircraftType">
/// The aircraft's type, whose minimum departure speed a speed limit is judged against
/// (<see cref="AircraftPerformance.MinimumDepartureSpeedKts"/>).
/// </param>
/// <param name="Destination">
/// The destination airport: the cleared destination, else the flight plan's (<see cref="From"/>); its bearing picks a sector
/// altitude, and the route ahead ends at it, when the filed route gives no fix. Null or empty when the request names none.
/// </param>
public sealed record OdpRequest(
    string Airport,
    string Departure,
    string Route,
    string FlightRules,
    string Callsign,
    int? FiledAltitudeFt,
    string AircraftType,
    string? Destination
)
{
    /// <summary>
    /// The altitude the clearance gives, which stands in for an MEA/MCA no airway of the filed route gives; null for none.
    /// </summary>
    public int? GivenAltitudeFt { get; init; }

    /// <summary>
    /// The magnetic declination the sim keeps at the aircraft (east positive), refreshed with the session's magnetic model day, so
    /// a judgement replays exactly; null when the sim has not refreshed it, or a client builds the request, which then reads the
    /// declination at the display evaluation day (<see cref="MagneticDeclination.EvaluationDateUtc"/>).
    /// </summary>
    public double? DeclinationDeg { get; init; }

    /// <summary>The request for <paramref name="aircraft"/>'s flight plan, at its assigned runway's airport, else its departure.</summary>
    internal static OdpRequest From(AircraftState aircraft) =>
        new(
            aircraft.Phases?.AssignedRunway?.AirportId ?? aircraft.FlightPlan.Departure ?? "",
            aircraft.FlightPlan.Departure ?? "",
            aircraft.FlightPlan.Route ?? "",
            aircraft.FlightPlan.FlightRules,
            aircraft.Callsign,
            aircraft.FlightPlan.Altitude.CruiseFeet,
            aircraft.AircraftType,
            string.IsNullOrEmpty(aircraft.ClearedDestination) ? aircraft.FlightPlan.Destination : aircraft.ClearedDestination
        )
        {
            DeclinationDeg = (aircraft.DeclinationCachePosition is not null) ? aircraft.Declination : null,
        };
}

/// <summary>What kind of clause an accepted obstacle departure flies.</summary>
public enum OdpOfferKind
{
    /// <summary>A referral: the clause flies a published departure, as if assigned.</summary>
    Referral,

    /// <summary>A climb on a heading the controller gives inside a range.</summary>
    HeadingRange,

    /// <summary>Coded legs.</summary>
    Legs,
}

/// <summary>A span of headings, both ends included, turning clockwise from <see cref="From"/> when <see cref="Clockwise"/>.</summary>
public sealed record OdpHeadingSpan(int From, int To, bool Clockwise);

/// <summary>
/// The headings a clause climbs on: its range, and the alternative ranges it also accepts (<see cref="OdpAvailability.HeadingAccepted"/>).
/// </summary>
public sealed record OdpHeadingRange(OdpHeadingSpan Main, IReadOnlyList<OdpHeadingSpan> Alternatives)
{
    /// <summary>The range, then its alternatives.</summary>
    public IEnumerable<OdpHeadingSpan> Spans => [Main, .. Alternatives];

    /// <summary>The clause's range and alternatives as the file codes them.</summary>
    internal static OdpHeadingRange Of(OdpHeadingRangeEntry range, IReadOnlyList<OdpHeadingRangeEntry> alternatives) =>
        new(Span(range), [.. alternatives.Select(Span)]);

    private static OdpHeadingSpan Span(OdpHeadingRangeEntry range) => new(range.From, range.To, range.Clockwise);
}

/// <summary>
/// An accepted obstacle departure: its kind, the SID a referral flies, and the range of headings a heading-range clause climbs on.
/// </summary>
public sealed record OdpOffer(OdpOfferKind Kind, string? SidId, OdpHeadingRange? HeadingRange);

/// <summary>What <see cref="OdpAvailability.Odp"/> judged: the refusal <c>CTO ODPnn</c> would give, else the offer.</summary>
public sealed record OdpCheck(string? Refusal, OdpOffer? Offer)
{
    /// <summary>Whether <c>CTO ODPnn</c> would be accepted.</summary>
    public bool Accepted => Refusal is null;
}

/// <summary>
/// What <see cref="OdpAvailability.Vcoa"/> judged: the refusal <c>CTO VCOAnn</c> would give (null when accepted), and the
/// published VCOA's airport to climb over and its at-or-above altitude in feet, when the runway publishes one.
/// </summary>
public sealed record VcoaCheck(string? Refusal, string? Airport, int? AtOrAbove)
{
    /// <summary>Whether <c>CTO VCOAnn</c> would be accepted.</summary>
    public bool Accepted => Refusal is null;
}

/// <summary>
/// Whether <c>CTO ODPnn</c> and <c>CTO VCOAnn</c> would be accepted, without building a route: the same judge the sim runs
/// (<see cref="OdpRouteResolver.Judge"/>, <see cref="OdpRouteResolver.RefuseVcoa"/>), for a menu that offers only what the sim
/// takes. The check runs as a bare <c>CTO ODPnn</c> or <c>CTO VCOAnn</c> would (no assigned altitude); a VCOA is judged without
/// the weather, which the sim reads only when the clearance is sent; a heading-range clause is judged with a
/// heading inside its range, the one its heading box will send. A referral's SID is not built, so a SID that builds no route
/// over the filed route is offered and refused when sent.
/// </summary>
public static class OdpAvailability
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpAvailability");

    /// <summary>Whether <c>CTO ODP{runway}</c> would be accepted for <paramref name="request"/>, and what it would fly.</summary>
    public static OdpCheck Odp(OdpRequest request, string runway)
    {
        var departure = new OdpDeparture(runway, null);
        OdpJudgement judged = OdpRouteResolver.Judge(request, departure);
        if (judged.Clause?.HeadingRange is { } range)
        {
            departure = departure with { InitialHeading = new MagneticHeading(range.From) };
            judged = OdpRouteResolver.Judge(request, departure);
        }

        string? refusal = judged.Refusal;
        refusal ??= (judged.Accepted is { } judgedAccepted) ? OdpRouteResolver.RefuseBelowFiled(judgedAccepted, departure, request, null) : null;
        refusal ??= OdpRouteResolver.RefuseRules(request);
        if (refusal is not null)
        {
            Log.ODPNotOffered(request.Callsign, runway, refusal);

            return new OdpCheck(refusal, null);
        }

        if (judged.Accepted is not { } accepted)
        {
            throw new InvalidOperationException($"CTO ODP{runway} at {request.Airport} was neither refused nor accepted");
        }

        return new OdpCheck(null, OfferOf(accepted));
    }

    private static OdpOffer OfferOf(OdpAccepted accepted)
    {
        if (accepted.ReferralSid is { } referral)
        {
            return new OdpOffer(OdpOfferKind.Referral, referral.Sid.ProcedureId, null);
        }

        OdpProcedure clause = accepted.Clause;
        return (clause.HeadingRange is { } range)
            ? new OdpOffer(OdpOfferKind.HeadingRange, null, OdpHeadingRange.Of(range, clause.HeadingRangeAlternatives))
            : new OdpOffer(OdpOfferKind.Legs, null, null);
    }

    /// <summary>
    /// Whether <c>CTO ODPnn {heading}</c> would be accepted for the offer: a heading-range offer whose range or an alternative holds
    /// it (<see cref="OdpRouteResolver.HeadingAccepted"/>); false for any other offer.
    /// </summary>
    public static bool HeadingAccepted(OdpOffer offer, int heading) =>
        (offer.HeadingRange is { } ranges) && OdpRouteResolver.HeadingAccepted(ranges, heading);

    /// <summary>
    /// Whether <c>CTO VCOA{runway}</c> would be accepted for <paramref name="request"/>, with the runway's published VCOA.
    /// </summary>
    public static VcoaCheck Vcoa(OdpRequest request, string runway)
    {
        string? refusal = OdpRouteResolver.RefuseVcoa(new VcoaQuery(request, runway, null, null, null));
        OdpVcoaEntry? vcoa = NavigationDatabase
            .Instance.Odps.For(request.Airport)
            ?.ClausesFor(runway)
            .Select(c => c.Vcoa)
            .FirstOrDefault(v => v is not null);
        return new VcoaCheck(refusal, vcoa?.Airport, vcoa?.AtOrAbove?.Feet);
    }

    /// <summary>
    /// Whether <paramref name="airport"/> publishes a SID that can be flown from <paramref name="runway"/>, by the runway test a
    /// referral is judged by (a transition for the runway, or none for any runway).
    /// </summary>
    public static bool PublishesSidFor(string airport, string runway) =>
        NavigationDatabase.Instance.GetSids(airport).Any(sid => OdpRouteResolver.ServesRunway(sid, runway));
}

internal static partial class OdpAvailabilityLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP{Runway} not offered: {Refusal}")]
    internal static partial void ODPNotOffered(this ILogger logger, string callsign, string runway, string refusal);
}
