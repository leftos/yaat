using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>
/// What <see cref="OdpRouteResolver.Resolve"/> made of a <c>CTO ODPnn</c>: the departure route to fly, or the refusal that says why
/// it cannot be flown (exactly one of the two is set), and the published departure a referral clause names.
/// </summary>
/// <param name="Route">The legs and targets to fly; null when refused.</param>
/// <param name="Refusal">The controller-facing refusal; null when the procedure resolved.</param>
/// <param name="ReferralSidId">The SID a referral clause flies "as if assigned"; null when the clause is not a referral.</param>
internal sealed record OdpResolution(DepartureRouteResult? Route, string? Refusal, string? ReferralSidId);

/// <summary>
/// Resolves a textual obstacle departure procedure (<see cref="OdpDeparture"/>) from the airport's <c>Odps</c> file into the
/// <see cref="DepartureRouteResult"/> <see cref="DepartureClearanceHandler"/> flies: the clause's coded legs as
/// <see cref="ProcedureLeg"/>s, then the filed route. Refuses, with the reason, a procedure YAAT cannot fly, and refuses
/// <see cref="VcoaDeparture"/> until the climb in visual conditions is flown.
/// </summary>
internal static class OdpRouteResolver
{
    /// <summary>The refusal of <c>CTO ODP</c> to an aircraft on a VFR or SVFR flight plan.</summary>
    internal const string OdpVfrRefusal = "CTO ODP is an IFR departure procedure; the aircraft is VFR";

    /// <summary>The refusal of <c>CTO VCOA</c> to an aircraft on a VFR or SVFR flight plan.</summary>
    internal const string VcoaVfrRefusal = "CTO VCOA is an IFR departure procedure; the aircraft is VFR";

    private static readonly ILogger Log = SimLog.CreateLogger("OdpRouteResolver");

    /// <summary>The airport and the runway as the refusals name them.</summary>
    private sealed record OdpPlace(string Airport, string Runway);

    /// <summary>
    /// What <paramref name="cto"/>'s obstacle departure or VCOA makes of <paramref name="aircraft"/>: its resolution, whose
    /// <see cref="OdpResolution.Refusal"/> says why it cannot be applied and whose <see cref="OdpResolution.ReferralSidId"/> names
    /// the departure a referral flies; null when it names neither. Read before anything about the aircraft changes.
    /// </summary>
    internal static OdpResolution? ResolveTakeoffClearance(ClearedForTakeoffCommand cto, AircraftState aircraft) =>
        cto.Departure switch
        {
            OdpDeparture odp => Resolve(aircraft, odp, cto.AssignedAltitude),
            VcoaDeparture vcoa => new OdpResolution(null, RefuseVcoa(aircraft, vcoa), null),
            _ => null,
        };

    /// <summary>
    /// The departure route of the runway's obstacle departure clause, or the refusal, in this order: no procedure coded for the
    /// airport, none for the runway, a choice between clauses, a clause not fully coded, one not authorised, a filed charted
    /// obstacle departure that is not this runway's, no branch for the filed route or a branch YAAT cannot read, a feature on the
    /// path flown that YAAT does not fly yet; for a referral, no departure airport in the flight plan, a SID the navigation data
    /// does not carry, then a SID with no route for the runway; for any other clause, the heading rules, then an altitude not
    /// known for the route; then an assigned altitude below the climb, then the VFR refusal. A referral clause flies the
    /// departure it names, as if assigned. <paramref name="assignedAltitude"/> is the altitude the clearance
    /// assigns, refused when it is below a leg's at-or-above altitude; null checks no assigned altitude.
    /// </summary>
    internal static OdpResolution Resolve(AircraftState aircraft, OdpDeparture odp, int? assignedAltitude)
    {
        string airport = AirportOf(aircraft);
        var place = new OdpPlace(airport, RunwayIdentifier.ToDisplayDesignator(odp.Runway));
        string? refusal = SelectClause(airport, odp.Runway, place, out OdpProcedure? clause);
        if (clause is null)
        {
            return Refused(refusal);
        }

        refusal = RefuseClause(aircraft, clause, odp, place, out OdpPath? path);
        if ((refusal is not null) || (path is null))
        {
            return Refused(refusal);
        }

        OdpResolution resolution = FlyClause(aircraft, clause, path, odp, place);
        refusal = resolution.Refusal ?? RefuseBelowAssigned(clause, path, odp, assignedAltitude, place) ?? (IsVfr(aircraft) ? OdpVfrRefusal : null);
        return (refusal is null) ? resolution : Refused(refusal);
    }

    private static OdpResolution Refused(string? refusal) => new(null, refusal, null);

    /// <summary>
    /// The route of a clause that passed its refusals: the departure a referral names, the heading the controller gave a clause
    /// that climbs on a range of headings, else the legs of the path the clause's group selection chose.
    /// </summary>
    private static OdpResolution FlyClause(AircraftState aircraft, OdpProcedure clause, OdpPath path, OdpDeparture odp, OdpPlace place)
    {
        if (clause.Referral is { } referral)
        {
            return ResolveReferral(aircraft, referral, odp.Runway, place);
        }

        if ((clause.HeadingRange is { } range) && (odp.InitialHeading is { } heading))
        {
            OdpLegEntry leg = RangeHeadingLeg(range, heading);
            bool joinsRouteAhead = leg.Altitude?.AtOrAbove?.Feet is not null;
            List<CifpLeg> rangeLegs = BuildCifpLegs(OdpPath.Of([leg], joinsRouteAhead, clause.OnCourseTurn), null);
            return new OdpResolution(BuildRoute(aircraft, rangeLegs, clause.OnCourseTurn, joinsRouteAhead), null, null);
        }

        List<CifpLeg> cifpLegs = BuildCifpLegs(path, RunwayMagneticHeading(aircraft, place.Airport, odp.Runway));
        return new OdpResolution(BuildRoute(aircraft, cifpLegs, path.OnCourseTurn, path.OnCourse), null, null);
    }

    /// <summary>
    /// The one leg of a heading the controller gave inside the clause's range: a VA to the range's altitude, turning as the range
    /// says, or, when the range gives no altitude, a VM held until the controller's next instruction.
    /// </summary>
    private static OdpLegEntry RangeHeadingLeg(OdpHeadingRangeEntry range, MagneticHeading heading) =>
        new()
        {
            Type = (range.Altitude?.AtOrAbove?.Feet is null) ? "VM" : "VA",
            Turn = range.Turn,
            Heading = HeadingDegrees(heading),
            Altitude = range.Altitude,
        };

    /// <summary>The heading in whole degrees, 1-360.</summary>
    private static int HeadingDegrees(MagneticHeading heading)
    {
        int degrees = (int)Math.Round(heading.Degrees) % 360;
        return (degrees == 0) ? 360 : degrees;
    }

    /// <summary>
    /// A referral clause flown as if the departure it names were assigned: the SID by its id, else by its name. Refused first when
    /// the flight plan names no departure airport, then when the navigation data carries neither, then when the SID has no
    /// transition for the runway or builds no route from it. The SID is read at index 0 of the filed route when the route leads
    /// with it; another filed SID leading the route is dropped.
    /// </summary>
    private static OdpResolution ResolveReferral(AircraftState aircraft, OdpReferralEntry referral, string runway, OdpPlace place)
    {
        if (string.IsNullOrEmpty(aircraft.FlightPlan.Departure))
        {
            string? named = referral.SidId ?? referral.Name?.Replace(" ", "", StringComparison.Ordinal);
            return Refused($"The {named} departure needs a departure airport in the flight plan");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpSidProcedure? sid = FindReferralSid(navDb, aircraft.FlightPlan.Departure, referral, out ProcedureSource? source);
        if (sid is null)
        {
            return Refused(
                $"The runway {place.Runway} obstacle departure at {place.Airport} is the {referral.Name} departure, "
                    + "which the navigation data does not carry"
            );
        }

        string noTransition = $"The {sid.ProcedureId} departure has no transition for runway {place.Runway}";
        if (!ServesRunway(sid, runway))
        {
            return Refused(noTransition);
        }

        string[] tokens = ReferralRouteTokens(aircraft, navDb, sid, out int sidTokenIndex);
        DepartureRouteResult? route = DepartureClearanceHandler.BuildSidRoute(aircraft, sid, source, tokens, sidTokenIndex);
        return (route is null) ? Refused(noTransition) : new OdpResolution(route, null, sid.ProcedureId);
    }

    private static CifpSidProcedure? FindReferralSid(NavigationDatabase navDb, string airport, OdpReferralEntry referral, out ProcedureSource? source)
    {
        source = null;
        CifpSidProcedure? sid = (referral.SidId is { } sidId) ? navDb.GetSid(airport, sidId, out source) : null;
        return sid ?? (string.IsNullOrWhiteSpace(referral.Name) ? null : navDb.FindSidByBaseName(airport, referral.Name, out source));
    }

    /// <summary>Whether the SID can be flown from the runway: it has a transition for it, or no runway transitions at all.</summary>
    private static bool ServesRunway(CifpSidProcedure sid, string runway) =>
        (sid.RunwayTransitions.Count == 0)
        || (DepartureClearanceHandler.GetRunwayTransitionLegs(sid, RunwayIdentifier.NormalizeDesignator(runway)).Count > 0);

    /// <summary>
    /// The filed route as <see cref="DepartureClearanceHandler.BuildSidRoute"/> reads it for a referral to <paramref name="sid"/>:
    /// whole with index 0 when it leads with that SID (any version of it); else without a leading filed SID, with index -1.
    /// </summary>
    private static string[] ReferralRouteTokens(AircraftState aircraft, NavigationDatabase navDb, CifpSidProcedure sid, out int sidTokenIndex)
    {
        string[] tokens = RouteTokens(aircraft);
        sidTokenIndex = -1;
        if (LeadingFiledSid(aircraft, navDb, tokens) is not { } filed)
        {
            return tokens;
        }

        if (SameBaseName(filed, sid.ProcedureId))
        {
            sidTokenIndex = 0;
            return tokens;
        }

        return tokens[1..];
    }

    private static string[] RouteTokens(AircraftState aircraft) =>
        (aircraft.FlightPlan.Route ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The id of the SID the filed route leads with; null when its first token names none the airport publishes.</summary>
    private static string? LeadingFiledSid(AircraftState aircraft, NavigationDatabase navDb, string[] tokens) =>
        (tokens.Length > 0) ? FiledProcedureLookup.FindSid(navDb, aircraft.FlightPlan.Departure, tokens[0])?.Id : null;

    /// <summary>
    /// The refusal of <c>CTO VCOAnn</c>: none published when no clause for the runway publishes a VCOA, then the VFR refusal,
    /// else not flown yet (the climb in visual conditions is not flown yet).
    /// </summary>
    internal static string RefuseVcoa(AircraftState aircraft, VcoaDeparture vcoa)
    {
        string airport = AirportOf(aircraft);
        string rwy = RunwayIdentifier.ToDisplayDesignator(vcoa.Runway);
        OdpAirport? odps = NavigationDatabase.Instance.Odps.For(airport);
        if ((odps is null) || !odps.ClausesFor(vcoa.Runway).Any(c => c.Vcoa is not null))
        {
            return $"No VCOA is published for runway {rwy} at {airport}";
        }

        return IsVfr(aircraft) ? VcoaVfrRefusal : $"YAAT does not fly the runway {rwy} VCOA at {airport} yet";
    }

    private static string AirportOf(AircraftState aircraft) => aircraft.Phases?.AssignedRunway?.AirportId ?? aircraft.FlightPlan.Departure ?? "";

    private static bool IsVfr(AircraftState aircraft) =>
        aircraft.FlightPlan.IsVfr || aircraft.FlightPlan.FlightRules.Equals("SVFR", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one clause that serves the runway (an exact runway match, else <c>ALL</c>), with VCOA-only clauses dropped; refused when
    /// the airport has no file or no clause serves the runway, and as a choice YAAT does not fly yet when more than one does.
    /// </summary>
    private static string? SelectClause(string airport, string runway, OdpPlace place, out OdpProcedure? clause)
    {
        clause = null;
        OdpAirport? odps = NavigationDatabase.Instance.Odps.For(airport);
        if (odps is null)
        {
            return $"No obstacle departure procedure is coded for {airport}";
        }

        OdpProcedure[] flown = [.. odps.ClausesFor(runway).Where(c => !IsVcoaOnly(c))];
        if (flown.Length == 0)
        {
            return $"No obstacle departure procedure is coded for runway {place.Runway} at {airport}";
        }

        if (flown.Length > 1)
        {
            return Unsupported(place, $"a choice between {flown.Length} procedures");
        }

        clause = flown[0];
        return null;
    }

    private static bool IsVcoaOnly(OdpProcedure clause) =>
        (clause.Legs.Count == 0) && (clause.HeadingRange is null) && (clause.Referral is null) && !clause.OnCourse;

    /// <summary>
    /// The refusals of the clause itself, in order: not fully coded, not authorised, a filed charted obstacle departure that is
    /// not this runway's, then the group selection (no branch for the route, or a branch YAAT cannot read) that gives
    /// <paramref name="path"/>, then the refusals of that path (<see cref="RefusePath"/>). A referral's own refusals (no
    /// departure airport, a SID the navigation data does not carry, a SID with no route for the runway) come when it is flown.
    /// </summary>
    private static string? RefuseClause(AircraftState aircraft, OdpProcedure clause, OdpDeparture odp, OdpPlace place, out OdpPath? path)
    {
        path = null;
        string? refusal = clause.IsCoded
            ? RefuseNotAuthorised(clause, place)
            : $"The runway {place.Runway} obstacle departure at {place.Airport} is not fully coded: \"{clause.Text}\"";
        refusal ??= RefuseFiledChartedOdp(aircraft, clause, place);
        refusal ??= SelectPath(aircraft, clause, place, out path);
        if ((refusal is not null) || (path is null))
        {
            return refusal;
        }

        return RefusePath(aircraft, clause, odp, place, ref path);
    }

    /// <summary>
    /// The path the clause's group selection chooses for the filed route; a feature YAAT does not fly yet for a branch it
    /// cannot read, a refusal when no branch serves the route.
    /// </summary>
    private static string? SelectPath(AircraftState aircraft, OdpProcedure clause, OdpPlace place, out OdpPath? path)
    {
        path = OdpGroupSelector.Select(aircraft, clause, place.Airport, out string? unreadable);
        if (path is not null)
        {
            return null;
        }

        return (unreadable is not null)
            ? Unsupported(place, unreadable)
            : $"The runway {place.Runway} obstacle departure at {place.Airport} has no branch for the filed route";
    }

    /// <summary>
    /// The refusals of the path flown: a feature on its legs YAAT does not fly yet, then for a clause that is not a referral the
    /// heading rules (<see cref="RefuseHeading"/>) and an altitude not known for the route, which otherwise resolves the path's
    /// altitudes.
    /// </summary>
    private static string? RefusePath(AircraftState aircraft, OdpProcedure clause, OdpDeparture odp, OdpPlace place, ref OdpPath path)
    {
        string? refusal = (UnsupportedFeature(clause, path.Legs) is { } feature) ? Unsupported(place, feature) : null;
        if ((refusal is not null) || (clause.Referral is not null))
        {
            return refusal;
        }

        return RefuseHeading(clause, odp, place) ?? ResolveAltitudes(aircraft, clause, place, ref path);
    }

    private static string? RefuseNotAuthorised(OdpProcedure clause, OdpPlace place)
    {
        if (clause.NotAuthorised is not { } notAuthorised)
        {
            return null;
        }

        string reason = (notAuthorised.Reason is null) ? "" : $" ({notAuthorised.Reason})";
        return $"The obstacle departure procedure at {place.Airport} does not authorise departures from runway {place.Runway}{reason}";
    }

    /// <summary>
    /// Refused when the filed route leads with a charted obstacle departure (a SID one of the airport's clauses refers to) that is not the
    /// runway's: the refusal names the runway's referral, or says the runway's textual procedure is not the filed one. Null when
    /// the route leads with no such SID or with the runway's own.
    /// </summary>
    private static string? RefuseFiledChartedOdp(AircraftState aircraft, OdpProcedure clause, OdpPlace place)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (LeadingFiledSid(aircraft, navDb, RouteTokens(aircraft)) is not { } filed)
        {
            return null;
        }

        bool charted = navDb.Odps.For(place.Airport)?.Procedures.Any(p => IsSameProcedure(filed, p.Referral)) ?? false;
        if ((!charted) || (IsSameProcedure(filed, clause.Referral)))
        {
            return null;
        }

        string lead = $"{filed} is filed; the runway {place.Runway} obstacle departure at {place.Airport} is";
        return (clause.Referral is { } referral) ? $"{lead} the {referral.SidId ?? referral.Name} departure" : $"{lead} not the {filed} departure";
    }

    /// <summary>
    /// Whether the SID <paramref name="sidId"/> is the procedure <paramref name="referral"/> names, in any version: the ids compare
    /// equal with their version digits stripped, the referral's name (spaces removed) standing in for an id the export could not
    /// resolve. False when there is no referral.
    /// </summary>
    internal static bool IsSameProcedure(string sidId, OdpReferralEntry? referral)
    {
        string? referred = referral?.SidId ?? referral?.Name?.Replace(" ", "", StringComparison.Ordinal);
        return (referred is not null) && (SameBaseName(sidId, referred));
    }

    private static bool SameBaseName(string a, string b) =>
        NavigationDatabase.StripTrailingDigits(a).Equals(NavigationDatabase.StripTrailingDigits(b), StringComparison.OrdinalIgnoreCase);

    private static string Unsupported(OdpPlace place, string feature) =>
        $"The runway {place.Runway} obstacle departure at {place.Airport} needs {feature}, which YAAT does not fly yet";

    /// <summary>The first feature on the clause's flown path that YAAT does not fly yet, as its refusal names it; null when there is none.</summary>
    private static string? UnsupportedFeature(OdpProcedure clause, IReadOnlyList<OdpLegEntry> legs)
    {
        if (legs.Any(l => l.Type == "HA"))
        {
            return "a climb in a holding pattern";
        }

        if ((legs.Any(l => l.Type is "HF" or "HM")) || (HasNote(clause, "expect_further_clearance")))
        {
            return "a hold for further clearance";
        }

        if (legs.Any(l => l.InterceptAirway is not null))
        {
            return "an airway intercept";
        }

        if (clause.AssignedHeading?.WithinDme is not null)
        {
            return "an assigned heading within a DME distance";
        }

        return UnsupportedNote(clause);
    }

    /// <summary>The feature YAAT does not fly yet that a note of the clause names; null when no note needs one.</summary>
    private static string? UnsupportedNote(OdpProcedure clause)
    {
        if (HasNote(clause, "sector_altitudes"))
        {
            return "crossing altitudes by radial sector";
        }

        if (HasNote(clause, "conditional"))
        {
            return "a conditional climb";
        }

        bool climbToMea = clause.Notes.Any(n =>
            n.TryGetValue("climb_to", out JsonElement value)
            && (value.ValueKind == JsonValueKind.String)
            && string.Equals(value.GetString(), "MEA", StringComparison.OrdinalIgnoreCase)
        );
        return climbToMea ? "a climb to the MEA of the route" : null;
    }

    private static bool HasNote(OdpProcedure clause, string kind) => clause.Notes.Any(n => n.ContainsKey(kind));

    /// <summary>
    /// For a clause that climbs on a range of headings, a refusal when no heading is given and for one outside the range and its
    /// alternatives; a refusal for one that ends on an assigned heading (until the assigned-heading form is flown), and for a
    /// heading given to a clause that assigns none.
    /// </summary>
    private static string? RefuseHeading(OdpProcedure clause, OdpDeparture odp, OdpPlace place)
    {
        if (clause.HeadingRange is { } range)
        {
            string alternatives = string.Concat(clause.HeadingRangeAlternatives.Select(a => $" or between {a.From:000} and {a.To:000} clockwise"));
            if (odp.InitialHeading is { } heading)
            {
                int h = HeadingDegrees(heading);
                bool inside = (InRange(range, h)) || (clause.HeadingRangeAlternatives.Any(a => InRange(a, h)));
                return inside
                    ? null
                    : $"Heading {h:000} is outside the runway {place.Runway} obstacle departure at {place.Airport}: "
                        + $"it climbs on a heading between {range.From:000} and {range.To:000} clockwise{alternatives}";
            }

            return $"CTO ODP{place.Runway} needs an initial heading: the runway {place.Runway} obstacle departure at {place.Airport} "
                + $"climbs on a heading between {range.From:000} and {range.To:000} clockwise{alternatives}. "
                + $"Give it as CTO ODP{place.Runway} HHH";
        }

        if (clause.AssignedHeading is not null)
        {
            return $"CTO ODP{place.Runway} needs a heading: the runway {place.Runway} obstacle departure at {place.Airport} "
                + $"ends on an assigned heading. Give it as CTO ODP{place.Runway} HHH";
        }

        return (odp.InitialHeading is null)
            ? null
            : $"The runway {place.Runway} obstacle departure at {place.Airport} assigns no heading: use CTO ODP{place.Runway}";
    }

    /// <summary>
    /// Resolves the path's altitudes for the filed route (<see cref="OdpMinimumAltitudes.Resolve"/>); refused for the first symbol
    /// (MEA, MCA, MOCA) on the path, a crossing or a route altitude that no airway minimum gives for the route.
    /// </summary>
    private static string? ResolveAltitudes(AircraftState aircraft, OdpProcedure clause, OdpPlace place, ref OdpPath path)
    {
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, FiledRouteTokens(aircraft), out (string Symbol, string? Fix)? unknown);
        if (resolved is not null)
        {
            path = resolved;
            return null;
        }

        string symbol = unknown?.Symbol ?? "MEA";
        string at = unknown?.Fix ?? place.Airport;
        return $"The runway {place.Runway} obstacle departure at {place.Airport} climbs to the {symbol} at {at} for the route of flight, "
            + $"and no {symbol} is known for the filed route from {at}";
    }

    /// <summary>Whether the heading lies in the range, both ends included, turning the way the range runs from its first heading.</summary>
    private static bool InRange(OdpHeadingRangeEntry range, int heading) => InRange(range.From, range.To, range.Clockwise, heading);

    /// <summary>
    /// Whether <paramref name="heading"/> lies between <paramref name="from"/> and <paramref name="to"/>, both included, turning
    /// clockwise from the first when <paramref name="clockwise"/>, else anticlockwise.
    /// </summary>
    internal static bool InRange(int from, int to, bool clockwise, int heading) =>
        clockwise ? (Mod360(heading - from) <= Mod360(to - from)) : (Mod360(from - heading) <= Mod360(from - to));

    private static int Mod360(int degrees) => ((degrees % 360) + 360) % 360;

    /// <summary>
    /// Refused when the clearance's assigned altitude is below the highest at-or-above altitude flown: the path's legs at their
    /// resolved altitudes, and the range's altitude when a heading inside a range is flown.
    /// </summary>
    private static string? RefuseBelowAssigned(OdpProcedure clause, OdpPath path, OdpDeparture odp, int? assignedAltitude, OdpPlace place)
    {
        if (assignedAltitude is not { } assigned)
        {
            return null;
        }

        int? climb = FlownClimb(clause, path, odp);
        return ((climb is { } alt) && (assigned < alt))
            ? $"The runway {place.Runway} obstacle departure at {place.Airport} climbs to {alt:N0}; climb and maintain {assigned:N0} is below it"
            : null;
    }

    /// <summary>The highest at-or-above altitude in feet of the legs flown; null when none gives one.</summary>
    private static int? FlownClimb(OdpProcedure clause, OdpPath path, OdpDeparture odp)
    {
        int? range = (odp.InitialHeading is null) ? null : clause.HeadingRange?.Altitude?.AtOrAbove?.Feet;
        return path.Altitudes.Append(range).Max();
    }

    /// <summary>
    /// The runway's magnetic heading, for a heading or course leg the clause leaves at runway heading; null when the runway is not
    /// found.
    /// </summary>
    private static double? RunwayMagneticHeading(AircraftState aircraft, string airport, string runway)
    {
        string designator = RunwayIdentifier.NormalizeDesignator(runway);
        RunwayInfo? info =
            (aircraft.Phases?.AssignedRunway is { } assigned) && (assigned.Designator == designator)
                ? assigned
                : NavigationDatabase.Instance.GetRunway(airport, runway);
        return info?.TrueHeading.ToMagnetic(aircraft.Declination).Degrees;
    }

    /// <summary>The path's legs as CIFP legs, in order, at their resolved at-or-above altitudes.</summary>
    private static List<CifpLeg> BuildCifpLegs(OdpPath path, double? runwayMagnetic) =>
        [.. path.Legs.Select((leg, i) => ToCifpLeg(leg, i, path.Altitudes[i], runwayMagnetic))];

    /// <summary>
    /// One leg as a CIFP leg: the heading or course (runway heading on a heading or course leg that gives none), the altitudes, the
    /// fix (by ident, else the FRD of its navaid, radial and distance, with its position carried on the leg), and the navaid, radial
    /// and distance a VD/CD or CF reads.
    /// </summary>
    private static CifpLeg ToCifpLeg(OdpLegEntry leg, int sequence, int? atOrAbove, double? runwayMagnetic)
    {
        CifpPathTerminator terminator = Enum.Parse<CifpPathTerminator>(leg.Type!, ignoreCase: true);
        double? course = leg.Heading ?? leg.Course ?? (IsHeadingOrCourseLeg(terminator) ? runwayMagnetic : null);
        (string fixId, (double Lat, double Lon)? fixPos) = ResolveLegFix(leg, terminator);
        return new CifpLeg(
            fixId,
            terminator,
            TurnOf(leg),
            ToRestriction(atOrAbove, leg.Altitude?.AtOrBelow?.Feet),
            null,
            CifpFixRole.None,
            sequence,
            course,
            leg.Dme,
            null,
            RecommendedNavaidId: leg.Navaid,
            Theta: leg.Radial,
            Rho: leg.Dme,
            FixLat: fixPos?.Lat,
            FixLon: fixPos?.Lon
        );
    }

    private static bool IsHeadingOrCourseLeg(CifpPathTerminator terminator) =>
        terminator is CifpPathTerminator.VA or CifpPathTerminator.VI or CifpPathTerminator.VM or CifpPathTerminator.CA or CifpPathTerminator.CI;

    private static char? TurnOf(OdpLegEntry leg) => (leg.Turn is { Length: > 0 } turn) ? char.ToUpperInvariant(turn[0]) : null;

    /// <summary>
    /// The leg's fix and its position: an FM leg's navaid, else the fix ident when it resolves, else the FRD
    /// <c>{navaid}{radial:000}{dme:000}</c>; an empty name for a leg with no fix.
    /// </summary>
    internal static (string Name, (double Lat, double Lon)? Position) ResolveLegFix(OdpLegEntry leg, CifpPathTerminator terminator)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        string? ident = (terminator == CifpPathTerminator.FM) ? (leg.Navaid ?? leg.Fix?.Ident) : leg.Fix?.Ident;
        if (string.IsNullOrWhiteSpace(ident))
        {
            return ("", null);
        }

        if (navDb.ResolveFixOrFrd(ident) is { } pos)
        {
            return (ident, pos);
        }

        if (leg.Fix is { Navaid: { } navaid, Radial: { } radial, Dme: { } dme })
        {
            string frd = $"{navaid}{radial:000}{dme:000}";
            return (frd, navDb.ResolveFixOrFrd(frd));
        }

        return (ident, null);
    }

    /// <summary>The leg's altitudes as a CIFP restriction: at or above, at or below, or between; null when it has no feet.</summary>
    private static CifpAltitudeRestriction? ToRestriction(int? above, int? below)
    {
        return (above, below) switch
        {
            ({ } a, { } b) => new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, b, a),
            ({ } a, null) => new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, a),
            (null, { } b) => new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, b),
            _ => null,
        };
    }

    /// <summary>
    /// The route to fly: every resolved leg (not only the leading coded run) as procedure legs, and as targets the legs' fixes then
    /// the filed route ahead.
    /// </summary>
    private static DepartureRouteResult BuildRoute(AircraftState aircraft, List<CifpLeg> cifpLegs, string? onCourseTurn, bool joinsRouteAhead)
    {
        List<ProcedureLeg> legs = AnchorCourseLegs(ProcedureLegResolver.Resolve(cifpLegs), cifpLegs);
        if (legs.Count > 0)
        {
            legs[^1] = WithOnCourse(legs[^1], onCourseTurn, joinsRouteAhead);
        }

        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(cifpLegs);
        targets.AddRange(RouteAheadTargets(aircraft, (targets.Count > 0) ? targets[^1].Name : null));
        DepartureClearanceHandler.StripNearDepartureTargets(targets, aircraft.FlightPlan.Departure);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign} ODP: {Legs} legs, targets {Targets}",
                aircraft.Callsign,
                legs.Count,
                string.Join(' ', targets.Select(t => t.Name))
            );
        }

        return new DepartureRouteResult(targets, null, ProcedureLegs: legs);
    }

    /// <summary>
    /// Gives each CA/CI leg that names a navaid the navaid's position as its intercept anchor, so a heading-to-intercept followed by
    /// it captures. <see cref="ProcedureLegResolver.Resolve"/> keeps every CA/FA/CI leg in order, so the n-th such procedure leg is
    /// the n-th such CIFP leg.
    /// </summary>
    private static List<ProcedureLeg> AnchorCourseLegs(List<ProcedureLeg> legs, List<CifpLeg> cifpLegs)
    {
        Queue<CifpLeg> courseLegs = new(
            cifpLegs.Where(l => l.PathTerminator is CifpPathTerminator.CA or CifpPathTerminator.FA or CifpPathTerminator.CI)
        );
        var anchored = new List<ProcedureLeg>(legs.Count);
        foreach (ProcedureLeg leg in legs)
        {
            bool courseLeg = leg.Type is ProcedureLegType.CourseToAltitude or ProcedureLegType.CourseToIntercept;
            CifpLeg? source = (courseLeg && (courseLegs.Count > 0)) ? courseLegs.Dequeue() : null;
            anchored.Add((source is null) ? leg : WithNavaidAnchor(leg, source.RecommendedNavaidId));
        }

        return anchored;
    }

    private static ProcedureLeg WithNavaidAnchor(ProcedureLeg leg, string? navaid)
    {
        if (string.IsNullOrWhiteSpace(navaid) || (NavigationDatabase.Instance.GetFixPosition(navaid) is not { } pos))
        {
            return leg;
        }

        return new ProcedureLeg
        {
            Type = leg.Type,
            FixPosition = new LatLon(pos.Lat, pos.Lon),
            CourseMagnetic = leg.CourseMagnetic,
            TargetAltitudeFt = leg.TargetAltitudeFt,
            TerminatesOnNextLegIntercept = leg.TerminatesOnNextLegIntercept,
            Turn = leg.Turn,
            AltitudeRestriction = leg.AltitudeRestriction,
            SpeedRestriction = leg.SpeedRestriction,
        };
    }

    /// <summary>
    /// The procedure's last leg with the path's end: <see cref="ProcedureLeg.OnCourseTurn"/> from its turn onto course
    /// (<paramref name="onCourseTurn"/>, "L" or "R"), and <see cref="ProcedureLeg.JoinsRouteAhead"/> when it ends on course
    /// (<paramref name="joinsRouteAhead"/>).
    /// </summary>
    private static ProcedureLeg WithOnCourse(ProcedureLeg leg, string? onCourseTurn, bool joinsRouteAhead) =>
        new()
        {
            Type = leg.Type,
            FixName = leg.FixName,
            FixPosition = leg.FixPosition,
            CourseMagnetic = leg.CourseMagnetic,
            TargetAltitudeFt = leg.TargetAltitudeFt,
            TerminatesOnNextLegIntercept = leg.TerminatesOnNextLegIntercept,
            Turn = leg.Turn,
            AltitudeRestriction = leg.AltitudeRestriction,
            TerminationReferencePosition = leg.TerminationReferencePosition,
            TerminationDistanceNm = leg.TerminationDistanceNm,
            TerminationRadialMagnetic = leg.TerminationRadialMagnetic,
            RadialDeclinationDeg = leg.RadialDeclinationDeg,
            SpeedRestriction = leg.SpeedRestriction,
            IsFlyOver = leg.IsFlyOver,
            OnCourseTurn = onCourseTurn switch
            {
                "L" => TurnDirection.Left,
                "R" => TurnDirection.Right,
                _ => null,
            },
            JoinsRouteAhead = joinsRouteAhead,
        };

    /// <summary>
    /// The filed route ahead as targets: the route with a leading SID token dropped, expanded for navigation, after
    /// <paramref name="lastLegFix"/> when the route repeats it; the destination, after any leg fixes, when the route gives no fix.
    /// </summary>
    private static List<NavigationTarget> RouteAheadTargets(AircraftState aircraft, string? lastLegFix)
    {
        List<NavigationTarget> targets = RouteFixesAhead(aircraft, lastLegFix, out bool routeGaveFix);
        if (!routeGaveFix)
        {
            AddDestination(aircraft, NavigationDatabase.Instance, targets);
        }

        return targets;
    }

    /// <summary>
    /// The fixes of the filed route ahead, the route with a leading SID token dropped and expanded for navigation, after
    /// <paramref name="lastLegFix"/> when the route leads with it; <paramref name="routeGaveFix"/> says whether the route gave any
    /// fix, the one it leads with included.
    /// </summary>
    internal static List<NavigationTarget> RouteFixesAhead(AircraftState aircraft, string? lastLegFix, out bool routeGaveFix)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var targets = new List<NavigationTarget>();
        routeGaveFix = false;
        foreach (string name in navDb.ExpandRouteForNavigation(RouteWithoutLeadingSid(aircraft, navDb), aircraft.FlightPlan.Departure))
        {
            if (navDb.ResolveFixOrFrd(name) is not { } pos)
            {
                continue;
            }

            bool repeatsLegFix = (targets.Count == 0) && string.Equals(name, lastLegFix, StringComparison.OrdinalIgnoreCase);
            routeGaveFix = true;
            if (!repeatsLegFix)
            {
                targets.Add(new NavigationTarget { Name = name.ToUpperInvariant(), Position = new LatLon(pos.Lat, pos.Lon) });
            }
        }

        return targets;
    }

    /// <summary>The filed route's tokens with a leading SID token dropped.</summary>
    internal static string[] FiledRouteTokens(AircraftState aircraft) =>
        RouteWithoutLeadingSid(aircraft, NavigationDatabase.Instance).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string RouteWithoutLeadingSid(AircraftState aircraft, NavigationDatabase navDb)
    {
        string[] tokens = RouteTokens(aircraft);
        return string.Join(' ', (LeadingFiledSid(aircraft, navDb, tokens) is null) ? tokens : tokens[1..]);
    }

    private static void AddDestination(AircraftState aircraft, NavigationDatabase navDb, List<NavigationTarget> targets)
    {
        string? destination = string.IsNullOrEmpty(aircraft.ClearedDestination) ? aircraft.FlightPlan.Destination : aircraft.ClearedDestination;
        if ((destination is not null) && (navDb.GetAirportPosition(destination) is { } pos))
        {
            targets.Add(new NavigationTarget { Name = destination, Position = new LatLon(pos.Lat, pos.Lon) });
        }
    }
}
