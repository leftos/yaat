using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Commands;

/// <summary>
/// What <see cref="OdpRouteResolver.Resolve"/> made of a <c>CTO ODPnn</c>: the departure route to fly, or the refusal that says why
/// it cannot be flown (exactly one of the two is set), and the published departure a referral clause names.
/// </summary>
/// <param name="Route">The legs and targets to fly; null when refused.</param>
/// <param name="Refusal">The controller-facing refusal; null when the procedure resolved.</param>
/// <param name="ReferralSidId">The SID a referral clause flies "as if assigned"; null when the clause is not a referral.</param>
/// <param name="VcoaLimit">
/// For an accepted VCOA, the 7110.65 4-3-2.c.2 limit the clearance adds ("remain within 3 miles of MER during the climb"); null
/// otherwise.
/// </param>
internal sealed record OdpResolution(DepartureRouteResult? Route, string? Refusal, string? ReferralSidId, string? VcoaLimit)
{
    /// <summary>
    /// The first climb flown to the rounded MVA where no airway gives the MEA/MCA (<see cref="OdpPath.MvaClimbs"/>); null for none.
    /// </summary>
    public OdpMvaClimb? MvaClimb { get; init; }
}

/// <summary>
/// What <c>CTO VCOAnn</c> is judged on (<see cref="OdpRouteResolver.RefuseVcoa"/>): the flight plan's part, the runway, the
/// altitude the clearance assigns (null for none), the airport's METAR (null for none: no weather gate) and the controller's turn
/// (null for none).
/// </summary>
internal sealed record VcoaQuery(
    OdpRequest Request,
    string Runway,
    int? AssignedAltitude,
    MetarParser.ParsedMetar? Metar,
    TurnDirection? RequestedTurn
);

/// <summary>A referral's SID as the navigation data carries it, and where it came from.</summary>
internal sealed record OdpReferralSid(CifpSidProcedure Sid, ProcedureSource? Source);

/// <summary>
/// What <see cref="OdpRouteResolver.Judge"/> made of a <c>CTO ODPnn</c> before building its route: the refusal (null when
/// none), the runway's clause once one is selected, the path its group selection chose, the airport and runway as refusals
/// name them, and for a referral the SID it flies.
/// </summary>
internal sealed record OdpJudgement(
    string? Refusal,
    OdpProcedure? Clause,
    OdpPath? Path,
    OdpRouteResolver.OdpPlace Place,
    OdpReferralSid? ReferralSid
)
{
    /// <summary>The clause, path and SID that passed every refusal; null when refused, or when no clause was selected.</summary>
    public OdpAccepted? Accepted =>
        ((Refusal is null) && (Clause is { } clause) && (Path is { } path)) ? new OdpAccepted(clause, path, Place, ReferralSid) : null;
}

/// <summary>A clause that passed every refusal of <see cref="OdpRouteResolver.Judge"/>: its path, the place, and a referral's SID.</summary>
internal sealed record OdpAccepted(OdpProcedure Clause, OdpPath Path, OdpRouteResolver.OdpPlace Place, OdpReferralSid? ReferralSid);

/// <summary>
/// Resolves a textual obstacle departure procedure (<see cref="OdpDeparture"/>) from the airport's <c>Odps</c> file into the
/// <see cref="DepartureRouteResult"/> <see cref="DepartureClearanceHandler"/> flies: the clause's coded legs as
/// <see cref="ProcedureLeg"/>s, then the filed route; and a <see cref="VcoaDeparture"/>, the climb in visual conditions over the
/// airport, into the climb over the airport then the VCOA's own legs. Refuses, with the reason, a procedure YAAT cannot fly.
/// </summary>
internal static class OdpRouteResolver
{
    /// <summary>The refusal of <c>CTO ODP</c> to an aircraft on a VFR or SVFR flight plan.</summary>
    internal const string OdpVfrRefusal = "CTO ODP is an IFR departure procedure; the aircraft is VFR";

    /// <summary>The refusal of <c>CTO VCOA</c> to an aircraft on a VFR or SVFR flight plan.</summary>
    internal const string VcoaVfrRefusal = "CTO VCOA is an IFR departure procedure; the aircraft is VFR";

    private static readonly ILogger Log = SimLog.CreateLogger("OdpRouteResolver");

    /// <summary>The airport and the runway as the refusals name them.</summary>
    internal sealed record OdpPlace(string Airport, string Runway);

    /// <summary>
    /// What <paramref name="cto"/>'s obstacle departure or VCOA makes of <paramref name="aircraft"/>: its resolution, whose
    /// <see cref="OdpResolution.Refusal"/> says why it cannot be applied and whose <see cref="OdpResolution.ReferralSidId"/> names
    /// the departure a referral flies; null when it names neither. Read before anything about the aircraft changes. A VCOA is
    /// judged against the airport's weather in <paramref name="weather"/> (none: no weather gate).
    /// </summary>
    internal static OdpResolution? ResolveTakeoffClearance(ClearedForTakeoffCommand cto, AircraftState aircraft, WeatherProfile? weather) =>
        cto.Departure switch
        {
            OdpDeparture odp => Resolve(aircraft, odp, cto.AssignedAltitude),
            VcoaDeparture vcoa => ResolveVcoaClearance(aircraft, vcoa, cto.AssignedAltitude, weather),
            _ => null,
        };

    /// <summary>
    /// <c>CTO VCOAnn</c>: the refusal (<see cref="RefuseVcoa"/>), else the VCOA's route (<see cref="BuildVcoaRoute"/>) with the
    /// limit the clearance adds (<see cref="VcoaRemainWithin"/>); refused when no route builds.
    /// </summary>
    private static OdpResolution ResolveVcoaClearance(AircraftState aircraft, VcoaDeparture vcoa, int? assignedAltitude, WeatherProfile? weather)
    {
        var request = OdpRequest.From(aircraft);
        var query = new VcoaQuery(request, vcoa.Runway, assignedAltitude, weather?.GetStationWeather(request.Airport), vcoa.Turn);
        if (RefuseVcoa(query) is { } refusal)
        {
            return Refused(refusal);
        }

        if (BuildVcoaRoute(aircraft, vcoa.Runway, vcoa.Turn, assignedAltitude) is not { } route)
        {
            return Refused($"YAAT cannot build the runway {RunwayIdentifier.ToDisplayDesignator(vcoa.Runway)} VCOA at {request.Airport}");
        }

        return new OdpResolution(route, null, null, VcoaRemainWithin(aircraft, vcoa.Runway));
    }

    /// <summary>
    /// The departure route of the runway's obstacle departure clause, or the refusal, in this order: no procedure coded for the
    /// airport, none for the runway, a choice between clauses, a clause not fully coded, one not authorised, a filed charted
    /// obstacle departure that is not this runway's, no branch for the filed route or a branch YAAT cannot read, a type whose climb
    /// falls below the climb gradient that opens a course outside every group, a feature on the path flown that YAAT does not fly yet; for a referral, no departure airport in the flight plan, a SID the navigation data
    /// does not carry, then a SID with no route for the runway; for any other clause, the heading rules, then an altitude not
    /// known for the route; then an assigned altitude below the climb, then with none assigned a filed altitude below it (R24),
    /// then the VFR refusal. A referral clause flies the
    /// departure it names, as if assigned. <paramref name="assignedAltitude"/> is the altitude the clearance
    /// assigns, refused when it is below a leg's at-or-above altitude; null checks no assigned altitude.
    /// </summary>
    internal static OdpResolution Resolve(AircraftState aircraft, OdpDeparture odp, int? assignedAltitude) =>
        ResolveWith(
            aircraft,
            odp,
            assignedAltitude,
            (accepted, request) =>
                RefuseBelowAssigned(accepted.Clause, accepted.Path, odp, assignedAltitude, accepted.Place)
                ?? RefuseBelowFiled(accepted, odp, request, assignedAltitude)
        );

    /// <summary>
    /// The route of a clause the takeoff clearance already accepted (<see cref="ResolveTakeoffClearance"/>, with its assigned
    /// altitude): <see cref="Resolve"/>'s refusals without the assigned- and filed-altitude ones, which that clearance judged. A
    /// climb flown to the rounded MVA puts the RPO's notice on the route (<see cref="WithMvaNotice"/>).
    /// </summary>
    internal static OdpResolution ResolveCleared(AircraftState aircraft, OdpDeparture odp, int? assignedAltitude) =>
        WithMvaNotice(aircraft, ResolveWith(aircraft, odp, assignedAltitude, (_, _) => null));

    /// <summary>
    /// The resolution with the RPO's notice of a climb flown to the rounded MVA (<see cref="OdpResolution.MvaClimb"/>) as its
    /// route's warning; unchanged with no such climb or no route.
    /// </summary>
    private static OdpResolution WithMvaNotice(AircraftState aircraft, OdpResolution resolution)
    {
        if ((resolution.MvaClimb is not { } climb) || (resolution.Route is not { } route))
        {
            return resolution;
        }

        return resolution with
        {
            Route = route with { Warnings = [MvaNotice(aircraft, climb)] },
        };
    }

    /// <summary>The RPO's notice of a climb to the rounded MVA where no airway gives the MEA/MCA.</summary>
    internal static string MvaNotice(AircraftState aircraft, OdpMvaClimb climb) =>
        $"{aircraft.Callsign}: no MEA/MCA known for the route from {climb.Fix}; climbing to {climb.AltitudeFt:N0}, "
        + $"the MVA {climb.MvaFt:N0} rounded up; CM to change the climb";

    /// <summary>
    /// The takeoff clearance with <c>CTO ODPnn</c>'s arguments read for its clause: a three-digit argument the parser read as a
    /// heading is the altitude (<c>CTO ODP29L 050</c> is 5,000) when the clause needs no heading, refused when an altitude
    /// follows it. Unchanged for any other clearance, a clause that needs a heading, or no clause.
    /// </summary>
    internal static (ClearedForTakeoffCommand Cto, string? Refusal) Bind(ClearedForTakeoffCommand cto, AircraftState aircraft)
    {
        if (cto.Departure is not OdpDeparture { InitialHeading: { } heading } odp)
        {
            return (cto, null);
        }

        var request = OdpRequest.From(aircraft);
        var place = new OdpPlace(request.Airport, RunwayIdentifier.ToDisplayDesignator(odp.Runway));
        SelectClause(request.Airport, odp.Runway, place, out OdpProcedure? clause);
        if ((clause is null) || NeedsHeading(clause))
        {
            return (cto, null);
        }

        string token = HeadingToken(heading);
        if (cto.AssignedAltitude is { } extra)
        {
            return (
                cto,
                $"The runway {place.Runway} obstacle departure at {place.Airport} assigns no heading, so {token} is the altitude: "
                    + $"{extra:N0} is one too many"
            );
        }

        return (cto with { Departure = odp with { InitialHeading = null }, AssignedAltitude = AltitudeResolver.Resolve(token) }, null);
    }

    /// <summary>Whether the clause climbs on a heading the controller gives: a range of headings, or an assigned heading.</summary>
    private static bool NeedsHeading(OdpProcedure clause) => (clause.HeadingRange is not null) || (clause.AssignedHeading is not null);

    /// <summary>The three digits the parser read a heading from.</summary>
    private static string HeadingToken(MagneticHeading heading) => HeadingDegrees(heading).ToString("000", CultureInfo.InvariantCulture);

    /// <summary>
    /// <see cref="Judge"/>, then the clause's route (<see cref="FlyClause"/>), then <paramref name="altitudeRefusal"/>, then the VFR
    /// refusal. <paramref name="assignedAltitude"/> stands in for an MEA/MCA no airway gives.
    /// </summary>
    private static OdpResolution ResolveWith(
        AircraftState aircraft,
        OdpDeparture odp,
        int? assignedAltitude,
        Func<OdpAccepted, OdpRequest, string?> altitudeRefusal
    )
    {
        OdpRequest request = OdpRequest.From(aircraft) with { GivenAltitudeFt = assignedAltitude };
        OdpJudgement judged = Judge(request, odp);
        if (judged.Accepted is not { } accepted)
        {
            return Refused(judged.Refusal);
        }

        OdpResolution resolution = FlyClause(aircraft, request, accepted, odp);
        string? refusal = resolution.Refusal ?? altitudeRefusal(accepted, request);
        refusal ??= RefuseRules(request);
        return (refusal is null) ? resolution : Refused(refusal);
    }

    /// <summary>
    /// The refusals of <c>CTO ODPnn</c> that read the flight plan and the navigation data, in <see cref="Resolve"/>'s order up to
    /// the route it builds: no procedure coded for the airport, none for the runway, a choice between clauses, then the clause's
    /// own refusals (<see cref="RefuseClause"/>), then for a referral no departure airport, a SID the navigation data does not
    /// carry, or a SID with no transition for the runway. The one judge of <see cref="Resolve"/> and <see cref="OdpAvailability"/>;
    /// the clause is set once one is selected, refused or not.
    /// </summary>
    internal static OdpJudgement Judge(OdpRequest request, OdpDeparture odp)
    {
        var place = new OdpPlace(request.Airport, RunwayIdentifier.ToDisplayDesignator(odp.Runway));
        string? refusal = SelectClause(request.Airport, odp.Runway, place, out OdpProcedure? clause);
        if (clause is null)
        {
            return new OdpJudgement(refusal, null, null, place, null);
        }

        refusal = RefuseClause(request, clause, odp, place, out OdpPath? path);
        OdpReferralSid? sid = null;
        if ((refusal is null) && (path is not null) && (clause.Referral is { } referral))
        {
            refusal = RefuseReferral(request, referral, odp.Runway, place, out sid);
        }

        return new OdpJudgement(refusal, clause, path, place, sid);
    }

    /// <summary>The refusal of <c>CTO ODP</c> for the flight plan's rules: VFR and SVFR are refused; null for IFR.</summary>
    internal static string? RefuseRules(OdpRequest request) => IsVfr(request) ? OdpVfrRefusal : null;

    /// <summary>Whether the flight plan is VFR or SVFR, which <c>CTO ODP</c> and <c>CTO VCOA</c> refuse.</summary>
    private static bool IsVfr(OdpRequest request) =>
        request.FlightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase)
        || request.FlightRules.Equals("SVFR", StringComparison.OrdinalIgnoreCase);

    private static OdpResolution Refused(string? refusal) => new(null, refusal, null, null);

    /// <summary>
    /// The route of a clause that passed its refusals: the departure a referral names, the heading the controller gave a clause
    /// that climbs on a range of headings, else the legs of the path the clause's group selection chose.
    /// </summary>
    private static OdpResolution FlyClause(AircraftState aircraft, OdpRequest request, OdpAccepted accepted, OdpDeparture odp)
    {
        (OdpProcedure clause, OdpPath path, OdpPlace place, OdpReferralSid? referral) = accepted;
        if (referral is { } sid)
        {
            return FlyReferral(aircraft, request, sid, place);
        }

        OdpPath flown = OdpSpeedLimits.WithLimits(clause.Notes, FlownPath(clause, path, odp));
        if ((clause.AssignedHeading is { WithinDme: { } withinDme } assigned) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign} ODP: resolving a turn {Turn} to the assigned heading within {Dme} DME of {Navaid}, from the 400 ft gate",
                aircraft.Callsign,
                assigned.Turn,
                withinDme,
                assigned.Navaid
            );
        }

        if ((clause.HeadingRange is not null) && (odp.InitialHeading is not null))
        {
            return new OdpResolution(BuildRoute(aircraft, flown, null, place.Airport, null), null, null, null);
        }

        double? runwayMagnetic = RunwayMagneticHeading(aircraft, place.Airport, odp.Runway);
        TurnDirection? openTurn = OdpTurnRules.OpenTurn(clause, path, odp.Turn);
        return new OdpResolution(BuildRoute(aircraft, flown, runwayMagnetic, place.Airport, openTurn), null, null, null)
        {
            MvaClimb = FlownMvaClimb(flown),
        };
    }

    /// <summary>
    /// The path a clause that passed its refusals flies: a heading outside the range that its climb gradient opens as a plain vectored
    /// heading (<see cref="OpenedHeadingPath"/>), else the one leg of the heading the controller gave inside its range
    /// (<see cref="RangeHeadingLeg"/>), ending on course when the range gives an altitude, else its path with each hold's altitude
    /// raised to the resolved crossings at its fix and its crossing floors
    /// (<see cref="WithHoldCrossings(IReadOnlyList{OdpResolvedCrossing}, OdpPath)"/>).
    /// </summary>
    internal static OdpPath FlownPath(OdpProcedure clause, OdpPath path, OdpDeparture odp) =>
        ((clause.HeadingRange is { } range) && (odp.InitialHeading is { } heading))
            ? (
                HeadingOpened(clause, odp)
                    ? OpenedHeadingPath(clause, heading, odp.Turn)
                    : OdpPath.Of(
                        [RangeHeadingLeg(range, heading, OdpTurnRules.FirstTurn(clause, path, odp.Turn))],
                        range.Altitude?.AtOrAbove?.Feet is not null,
                        clause.OnCourseTurn
                    )
            )
            : WithHoldCrossings(path.Crossings, path);

    /// <summary>
    /// The one leg of a heading outside the clause's range that its climb gradient opens: a plain vectored heading held until the
    /// controller's next instruction, turning the controller's way else the way the clause does not bar; no altitude, no speed
    /// limit, not ending on course.
    /// </summary>
    private static OdpPath OpenedHeadingPath(OdpProcedure clause, MagneticHeading heading, TurnDirection? requested) =>
        OdpPath.Of(
            [
                new OdpLegEntry
                {
                    Type = "VM",
                    Turn = OdpTurnRules.ToLetter(requested ?? OdpTurnRules.Opposite(OdpTurnRules.Barred(clause))),
                    Heading = HeadingDegrees(heading),
                },
            ],
            false,
            null
        );

    /// <summary>
    /// The path's first climb to the rounded MVA (<see cref="OdpPath.MvaClimbs"/>) that is flown: a climb hold an earlier leg
    /// already climbs to or above is left out (<see cref="HoldClimbMetEarlier"/>), and so is its climb. Null when none is flown.
    /// </summary>
    internal static OdpMvaClimb? FlownMvaClimb(OdpPath path) =>
        path.MvaClimbs.FirstOrDefault(climb => !(IsHold(path.Legs[climb.LegIndex]) && HoldClimbMetEarlier(path, climb.LegIndex)));

    /// <summary>
    /// The path a climb gradient is judged on for the heading the controller gave a clause that climbs on a range of headings: the
    /// one leg <see cref="FlownPath"/> flies on it, as a VA to <paramref name="toFt"/>, the gradient's altitude, with that leg's
    /// heading, turn and speed limit.
    /// </summary>
    internal static OdpPath HeadingClimbPath(OdpProcedure clause, OdpPath path, OdpDeparture odp, int toFt)
    {
        OdpLegEntry flown = FlownPath(clause, path, odp).Legs[0];
        var climb = new OdpLegEntry
        {
            Type = "VA",
            Turn = flown.Turn,
            Heading = flown.Heading,
            Altitude = new OdpAltitudeEntry { AtOrAbove = new OdpAltitudeValue(toFt, null) },
            SpeedMaxKias = flown.SpeedMaxKias,
        };
        return OdpPath.Of([climb], false, null);
    }

    /// <summary>
    /// The one leg of a heading the controller gave inside the clause's range: a VA to the range's altitude, turning as the range
    /// says, else as <paramref name="turn"/> (<see cref="OdpTurnRules.FirstTurn"/>), or, when the range gives no altitude, a VM held
    /// until the controller's next instruction; with the range's speed.
    /// </summary>
    private static OdpLegEntry RangeHeadingLeg(OdpHeadingRangeEntry range, MagneticHeading heading, TurnDirection? turn) =>
        new()
        {
            Type = (range.Altitude?.AtOrAbove?.Feet is null) ? "VM" : "VA",
            Turn = range.Turn ?? OdpTurnRules.ToLetter(turn),
            Heading = HeadingDegrees(heading),
            Altitude = range.Altitude,
            SpeedMaxKias = range.SpeedMaxKias,
        };

    /// <summary>The heading in whole degrees, 1-360.</summary>
    internal static int HeadingDegrees(MagneticHeading heading)
    {
        int degrees = (int)Math.Round(heading.Degrees) % 360;
        return (degrees == 0) ? 360 : degrees;
    }

    /// <summary>
    /// The refusals of a referral clause, which <see cref="Judge"/> runs after the clause's own: no departure airport in the flight
    /// plan, then a SID the navigation data carries neither by its id nor by its name, then a SID with no transition for the runway;
    /// <paramref name="found"/> is the SID when none refuses. <see cref="FlyReferral"/> builds its route, refused when none builds.
    /// </summary>
    private static string? RefuseReferral(OdpRequest request, OdpReferralEntry referral, string runway, OdpPlace place, out OdpReferralSid? found)
    {
        found = null;
        if (string.IsNullOrEmpty(request.Departure))
        {
            string? named = referral.SidId ?? referral.Name?.Replace(" ", "", StringComparison.Ordinal);
            return $"The {named} departure needs a departure airport in the flight plan";
        }

        CifpSidProcedure? sid = FindReferralSid(NavigationDatabase.Instance, request.Departure, referral, out ProcedureSource? source);
        if (sid is null)
        {
            return $"The runway {place.Runway} obstacle departure at {place.Airport} is the {referral.Name} departure, "
                + "which the navigation data does not carry";
        }

        if (!ServesRunway(sid, runway))
        {
            return NoTransition(sid, place);
        }

        found = new OdpReferralSid(sid, source);
        return null;
    }

    private static string NoTransition(CifpSidProcedure sid, OdpPlace place) =>
        $"The {sid.ProcedureId} departure has no transition for runway {place.Runway}";

    /// <summary>
    /// The route of a referral that passed its refusals: the SID flown as if assigned, built over the filed route, read at index 0
    /// when the route leads with it (another filed SID leading the route is dropped); refused when it builds none.
    /// </summary>
    private static OdpResolution FlyReferral(AircraftState aircraft, OdpRequest request, OdpReferralSid referral, OdpPlace place)
    {
        CifpSidProcedure sid = referral.Sid;
        string[] tokens = ReferralRouteTokens(request, NavigationDatabase.Instance, sid, out int sidTokenIndex);
        DepartureRouteResult? route = DepartureClearanceHandler.BuildSidRoute(aircraft, sid, referral.Source, tokens, sidTokenIndex);
        return (route is null) ? Refused(NoTransition(sid, place)) : new OdpResolution(route, null, sid.ProcedureId, null);
    }

    private static CifpSidProcedure? FindReferralSid(NavigationDatabase navDb, string airport, OdpReferralEntry referral, out ProcedureSource? source)
    {
        source = null;
        CifpSidProcedure? sid = (referral.SidId is { } sidId) ? navDb.GetSid(airport, sidId, out source) : null;
        return sid ?? (string.IsNullOrWhiteSpace(referral.Name) ? null : navDb.FindSidByBaseName(airport, referral.Name, out source));
    }

    /// <summary>Whether the SID can be flown from the runway: it has a transition for it, or no runway transitions at all.</summary>
    internal static bool ServesRunway(CifpSidProcedure sid, string runway) =>
        (sid.RunwayTransitions.Count == 0)
        || (DepartureClearanceHandler.GetRunwayTransitionLegs(sid, RunwayIdentifier.NormalizeDesignator(runway)).Count > 0);

    /// <summary>
    /// The filed route as <see cref="DepartureClearanceHandler.BuildSidRoute"/> reads it for a referral to <paramref name="sid"/>:
    /// whole with index 0 when it leads with that SID (any version of it); else without a leading filed SID, with index -1.
    /// </summary>
    private static string[] ReferralRouteTokens(OdpRequest request, NavigationDatabase navDb, CifpSidProcedure sid, out int sidTokenIndex)
    {
        string[] tokens = RouteTokens(request);
        sidTokenIndex = -1;
        if (LeadingFiledSid(request, navDb, tokens) is not { } filed)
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

    private static string[] RouteTokens(OdpRequest request) => (request.Route ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The id of the SID the filed route leads with; null when its first token names none the airport publishes.</summary>
    private static string? LeadingFiledSid(OdpRequest request, NavigationDatabase navDb, string[] tokens) =>
        (tokens.Length > 0) ? FiledProcedureLookup.FindSid(navDb, request.Departure, tokens[0])?.Id : null;

    /// <summary>
    /// The refusal of <c>CTO VCOAnn</c>, null when it can be flown, in this order: no VCOA published for the runway (V1), a
    /// choice between different VCOAs (V2), a filed charted obstacle departure that is not the runway's (V3), a VCOA not fully
    /// coded (V4), no published VCOA minimums (V4b), a feature on the VCOA YAAT does not fly yet (V5), an altitude not known for
    /// the route (V6), an assigned altitude below the climb (V7), with none assigned a filed altitude below it (V8), a speed limit
    /// YAAT cannot read or below the type's minimum departure speed, the VFR refusal (V9), then weather below the VCOA minimums
    /// (V10). Only the VCOA's own notes and legs are judged.
    /// </summary>
    internal static string? RefuseVcoa(VcoaQuery query)
    {
        OdpRequest request = query.Request;
        var place = new OdpPlace(request.Airport, RunwayIdentifier.ToDisplayDesignator(query.Runway));
        string? refusal = SelectVcoa(request.Airport, query.Runway, place, out (OdpProcedure Clause, OdpVcoaEntry Vcoa)? selected);
        if (selected is not { } published)
        {
            return refusal;
        }

        refusal = RefuseVcoaClause(request, published.Clause, published.Vcoa, place);
        refusal ??= RefuseVcoaFlight(query, published.Clause, published.Vcoa, place);
        refusal ??= IsVfr(request) ? VcoaVfrRefusal : null;
        return refusal ?? RefuseVcoaWeather(query.Metar, published.Vcoa, place);
    }

    /// <summary>
    /// The runway's VCOA and its clause (the first clause for the runway that publishes one); refused when none does (V1), and as
    /// a choice YAAT does not fly yet when the runway's clauses publish different VCOAs (V2).
    /// </summary>
    private static string? SelectVcoa(string airport, string runway, OdpPlace place, out (OdpProcedure Clause, OdpVcoaEntry Vcoa)? selected)
    {
        selected = null;
        IEnumerable<OdpProcedure> clauses = NavigationDatabase.Instance.Odps.For(airport)?.ClausesFor(runway) ?? [];
        OdpProcedure[] publishing = [.. clauses.Where(c => c.Vcoa is not null)];
        if ((publishing.Length == 0) || (publishing[0].Vcoa is not { } vcoa))
        {
            return $"No VCOA is published for runway {place.Runway} at {airport}";
        }

        int distinct = publishing.Select(c => JsonSerializer.Serialize(c.Vcoa)).Distinct(StringComparer.Ordinal).Count();
        if (distinct > 1)
        {
            return $"The runway {place.Runway} VCOA at {airport} needs a choice between {distinct} procedures, which YAAT does not fly yet";
        }

        selected = (publishing[0], vcoa);
        return null;
    }

    /// <summary>
    /// The refusals of the VCOA's clause and entry: a filed charted obstacle departure that is not the runway's (V3), not fully
    /// coded (V4), no published VCOA minimums (V4b), then a feature YAAT does not fly yet (V5, <see cref="UnsupportedVcoaFeature"/>).
    /// </summary>
    private static string? RefuseVcoaClause(OdpRequest request, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place)
    {
        string? refusal = RefuseFiledChartedOdp(request, clause, place);
        refusal ??= clause.VcoaIsCoded ? null : $"The runway {place.Runway} VCOA at {place.Airport} is not fully coded: \"{vcoa.Text}\"";
        refusal ??=
            (vcoa.Minimums is null)
                ? $"The runway {place.Runway} VCOA at {place.Airport} has no published VCOA minimums, which YAAT needs to fly it"
                : null;
        return refusal
            ?? (
                (UnsupportedVcoaFeature(vcoa) is { } feature)
                    ? $"The runway {place.Runway} VCOA at {place.Airport} needs {feature}, which YAAT does not fly yet"
                    : null
            );
    }

    /// <summary>The VCOA notes that make the climb depend on a branch YAAT cannot read.</summary>
    private static readonly HashSet<string> VcoaBranchNotes = new(StringComparer.Ordinal)
    {
        "branch",
        "on_course_when",
        "applies_to_courses",
        "legs_for_other_courses",
    };

    /// <summary>The VCOA notes that name a feature YAAT does not fly yet, with the feature as the refusal names it.</summary>
    private static readonly Dictionary<string, string> VcoaNoteFeatures = new(StringComparer.Ordinal)
    {
        ["sector_altitudes"] = "crossing altitudes by radial sector",
        ["conditional"] = "a conditional climb",
        ["expect_further_clearance"] = "a hold for further clearance",
        ["vcoa_remain_within"] = "a radius limit for the visual climb",
    };

    /// <summary>
    /// The first feature of the VCOA that YAAT does not fly yet, as its refusal names it: a note naming a branch, radial sectors, a
    /// conditional climb, a hold for further clearance, a radius limit or a climb to the MEA; an HF/HM leg; or an airport to climb
    /// over that is a navaid or fix. Null when there is none; the informational notes (ATC approval, notify ATC, the on-course
    /// direction) need nothing.
    /// </summary>
    private static string? UnsupportedVcoaFeature(OdpVcoaEntry vcoa)
    {
        foreach ((string kind, JsonElement value) in (vcoa.Notes ?? []).SelectMany(n => n))
        {
            if (UnsupportedVcoaNote(kind, value) is { } feature)
            {
                return feature;
            }
        }

        if ((vcoa.Legs ?? []).Any(l => l.Type is "HF" or "HM"))
        {
            return "a hold for further clearance";
        }

        bool overNavaid = (vcoa.Airport is { } airport) && (NavigationDatabase.Instance.GetFixPosition(airport) is not null);
        return overNavaid ? "a climb in visual conditions over a navaid" : null;
    }

    /// <summary>The feature YAAT does not fly yet that one VCOA note names; null when the note needs none.</summary>
    private static string? UnsupportedVcoaNote(string kind, JsonElement value)
    {
        if (VcoaBranchNotes.Contains(kind))
        {
            string when = (value.ValueKind == JsonValueKind.String) ? value.GetString() ?? "" : value.GetRawText();
            return $"a branch YAAT cannot read (\"{when}\")";
        }

        if (VcoaNoteFeatures.TryGetValue(kind, out string? feature))
        {
            return feature;
        }

        bool climbToMea =
            (kind == "climb_to")
            && (value.ValueKind == JsonValueKind.String)
            && string.Equals(value.GetString(), "MEA", StringComparison.OrdinalIgnoreCase);
        return climbToMea ? "a climb to the MEA of the route" : null;
    }

    /// <summary>
    /// The refusals of the VCOA's climb: a symbolic altitude on its legs not known for the filed route (V6), then against the
    /// highest of its altitude and its legs' altitudes, an assigned altitude below it (V7) or, with none assigned, a filed
    /// altitude below it (V8).
    /// </summary>
    private static string? RefuseVcoaClimb(VcoaQuery query, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place)
    {
        var path = OdpPath.Of(vcoa.Legs ?? [], vcoa.OnCourse, null);
        var altitudeQuery = new OdpAltitudeQuery(FiledRouteTokens(query.Request), query.AssignedAltitude, query.Request.Airport);
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, altitudeQuery, out (string Symbol, string? Fix)? unknown);
        if (resolved is null)
        {
            return UnknownSymbolRefusal(unknown, place);
        }

        if (resolved.Altitudes.Append(vcoa.AtOrAbove?.Feet).Max() is not { } climb)
        {
            return null;
        }

        if (query.AssignedAltitude is { } assigned)
        {
            return (assigned < climb)
                ? $"The runway {place.Runway} VCOA at {place.Airport} climbs to {climb:N0}; climb and maintain {assigned:N0} is below it"
                : null;
        }

        return ((query.Request.FiledAltitudeFt is { } filed) && (filed < climb))
            ? $"The runway {place.Runway} VCOA at {place.Airport} climbs to {climb:N0}; the filed altitude {filed:N0} is below it"
            : null;
    }

    /// <summary>
    /// The refusals of the VCOA's flight: a turn the clause bars (<see cref="OdpTurnRules.RefuseBarred"/>), its climb
    /// (<see cref="RefuseVcoaClimb"/>), then its speed limit.
    /// </summary>
    private static string? RefuseVcoaFlight(VcoaQuery query, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place) =>
        OdpTurnRules.RefuseBarred(clause, query.RequestedTurn, place)
        ?? RefuseVcoaClimb(query, clause, vcoa, place)
        ?? RefuseVcoaSpeedLimit(query.Request, vcoa, place);

    /// <summary>
    /// The refusal of the VCOA's speed notes: a limit whose end YAAT cannot read, else a limit below the type's minimum departure
    /// speed (<see cref="OdpSpeedLimits.RefuseBelowFloor"/>).
    /// </summary>
    private static string? RefuseVcoaSpeedLimit(OdpRequest request, OdpVcoaEntry vcoa, OdpPlace place)
    {
        IReadOnlyList<OdpSpeedLimitNote> notes = OdpSpeedLimits.ReadVcoa(vcoa, out string? unreadable);
        (ProcedureSpeedLimit? climb, IReadOnlyList<ProcedureSpeedLimit?> legs) = OdpSpeedLimits.AssignVcoa(
            notes,
            OdpPath.Of(vcoa.Legs ?? [], vcoa.OnCourse, null)
        );
        string lead = $"The runway {place.Runway} VCOA at {place.Airport}";
        return (unreadable is not null)
            ? $"{lead} needs a speed limit YAAT cannot read (\"{unreadable}\"), which YAAT does not fly yet"
            : OdpSpeedLimits.RefuseBelowFloor([climb, .. legs], request, lead);
    }

    /// <summary>
    /// The V6 refusal: the symbolic altitude (MEA by default) at the fix (the airport by default) that no airway minimum gives for
    /// the filed route.
    /// </summary>
    private static string UnknownSymbolRefusal((string Symbol, string? Fix)? unknown, OdpPlace place)
    {
        string symbol = unknown?.Symbol ?? "MEA";
        string at = unknown?.Fix ?? place.Airport;
        return $"The runway {place.Runway} VCOA at {place.Airport} climbs to the {symbol} at {at} for the route of flight, "
            + $"and no {symbol} is known for the filed route from {at}";
    }

    /// <summary>
    /// The weather refusal (V10): the METAR's ceiling (feet above the ground) below the VCOA minimums' ceiling (feet above the
    /// airport), or its visibility below theirs. Null with no METAR, or a ceiling and visibility it does not report.
    /// </summary>
    private static string? RefuseVcoaWeather(MetarParser.ParsedMetar? metar, OdpVcoaEntry vcoa, OdpPlace place)
    {
        if ((metar is null) || (vcoa.Minimums is not { } minimums))
        {
            return null;
        }

        int? ceiling = MetarParser.CeilingFromLayers(metar.Layers);
        double? visibility = metar.VisibilityStatuteMiles;
        if (!IsBelowMinimums(ceiling, visibility, minimums))
        {
            return null;
        }

        return $"The runway {place.Runway} VCOA at {place.Airport} needs a ceiling of {minimums.CeilingFt:N0} and visibility "
            + $"{FormatMiles(minimums.VisibilitySm)} miles for the climb in visual conditions; {place.Airport} reports "
            + ReportedWeather(ceiling, visibility);
    }

    /// <summary>Whether a reported ceiling (feet above the ground) or visibility is below the VCOA minimums; an unreported one is not.</summary>
    private static bool IsBelowMinimums(int? ceiling, double? visibility, OdpVcoaMinimumsEntry minimums) =>
        ((ceiling is { } c) && (c < minimums.CeilingFt)) || ((visibility is { } v) && (v < minimums.VisibilitySm));

    /// <summary>The weather as the refusal reports it: "ceiling 1,500, visibility 10 miles", each part only when reported.</summary>
    private static string ReportedWeather(int? ceiling, double? visibility)
    {
        string? reportedCeiling = (ceiling is { } rc) ? $"ceiling {rc:N0}" : null;
        string? reportedVisibility = (visibility is { } rv) ? $"visibility {FormatMiles(rv)} miles" : null;
        return string.Join(", ", new[] { reportedCeiling, reportedVisibility }.OfType<string>());
    }

    /// <summary>
    /// The 7110.65 4-3-2.c.2 limit a VCOA clearance adds: "remain within {visibility} miles of {airport} during the climb", the
    /// published VCOA visibility (<see cref="FormatMiles"/>) and the airport as the refusals name it; null when the runway
    /// publishes no VCOA with minimums.
    /// </summary>
    internal static string? VcoaRemainWithin(AircraftState aircraft, string runway) =>
        (VcoaLimit(aircraft, runway) is { } limit) ? RemainWithinText(FormatMiles(limit.VisibilitySm), limit.Airport) : null;

    /// <summary>
    /// The published VCOA visibility in statute miles and the airport as the refusals name it, which the clearance's limit reads;
    /// null when the runway publishes no VCOA with minimums.
    /// </summary>
    internal static (double VisibilitySm, string Airport)? VcoaLimit(AircraftState aircraft, string runway)
    {
        var request = OdpRequest.From(aircraft);
        return (PublishedVcoa(request, runway, out _) is { } published) ? (published.Minimums.VisibilitySm, request.Airport) : null;
    }

    /// <summary>The limit's words around the miles and the airport, written or spoken.</summary>
    internal static string RemainWithinText(string miles, string airport) => $"remain within {miles} miles of {airport} during the climb";

    /// <summary>Statute miles as the minimums write them: whole as "3", quarters as "2½", "¾"; any other value to two decimals.</summary>
    internal static string FormatMiles(double miles)
    {
        int quarters = (int)Math.Round(miles * 4);
        if (Math.Abs((quarters / 4.0) - miles) > 1e-9)
        {
            return miles.ToString("0.##", CultureInfo.InvariantCulture);
        }

        string fraction = (quarters % 4) switch
        {
            1 => "¼",
            2 => "½",
            3 => "¾",
            _ => "",
        };
        int whole = quarters / 4;
        return ((whole == 0) && (fraction.Length > 0)) ? fraction : whole.ToString(CultureInfo.InvariantCulture) + fraction;
    }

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
    /// not this runway's, then the group selection that gives <paramref name="path"/> (a branch YAAT cannot read; no branch for
    /// the route when no group, climb gradient or shared legs serve it); for a course a climb gradient opens, the type's climb
    /// falling below that gradient (<see cref="RefuseOpenedCourse"/>); then the turn rules and the refusals of the path
    /// (<see cref="RefuseFlown"/>, <see cref="RefusePath"/>). A referral's own refusals (no
    /// departure airport, a SID the navigation data does not carry, a SID with no transition for the runway) follow in
    /// <see cref="Judge"/> (<see cref="RefuseReferral"/>), and a SID that builds no route in <see cref="FlyReferral"/>.
    /// </summary>
    private static string? RefuseClause(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, out OdpPath? path)
    {
        path = null;
        string? refusal = clause.IsCoded
            ? RefuseNotAuthorised(clause, place)
            : $"The runway {place.Runway} obstacle departure at {place.Airport} is not fully coded: \"{clause.Text}\"";
        refusal ??= RefuseFiledChartedOdp(request, clause, place);
        OdpCourseOpening? opened = null;
        refusal ??= SelectPath(request, clause, place, out path, out opened);
        if ((refusal is not null) || (path is null))
        {
            return refusal;
        }

        return RefuseOpenedCourse(request, odp, place, opened) ?? RefuseFlown(request, clause, odp, place, ref path);
    }

    /// <summary>The refusals of the turns the path flies (<see cref="OdpTurnRules"/>), then of the path (<see cref="RefusePath"/>).</summary>
    private static string? RefuseFlown(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, ref OdpPath path)
    {
        string? turns = HeadingOpened(clause, odp)
            ? OdpTurnRules.RefuseBarred(clause, odp.Turn, place)
            : OdpTurnRules.Refuse(clause, path, odp.Turn, place);
        return turns ?? RefusePath(request, clause, odp, place, ref path);
    }

    /// <summary>
    /// For a course outside every group a climb gradient opens (<paramref name="opened"/>), refused when the type's still-air climb
    /// on it falls below the gradient (<see cref="OdpClimbPerformance.RefuseCourseGradient"/>); null when it meets it, or none opened.
    /// </summary>
    private static string? RefuseOpenedCourse(OdpRequest request, OdpDeparture odp, OdpPlace place, OdpCourseOpening? opened) =>
        (opened is { } o)
            ? OdpClimbPerformance.RefuseCourseGradient(request, odp, place, CourseClimbPath(o.Course, o.Gradient.ToFt), o.Gradient)
            : null;

    /// <summary>
    /// The path a climb gradient is judged on for a course of flight outside every group of a legs clause: one VA leg on the course
    /// (whole magnetic degrees), climbed to <paramref name="toFt"/>, the gradient's altitude.
    /// </summary>
    internal static OdpPath CourseClimbPath(int course, int toFt)
    {
        var climb = new OdpLegEntry
        {
            Type = "VA",
            Heading = course,
            Altitude = new OdpAltitudeEntry { AtOrAbove = new OdpAltitudeValue(toFt, null) },
        };
        return OdpPath.Of([climb], false, null);
    }

    /// <summary>
    /// The path the clause's group selection chooses for the filed route, with the course a climb gradient opens
    /// (<paramref name="opened"/>, <see cref="OdpGroupSelector.Select"/>); a feature YAAT does not fly yet for a branch it
    /// cannot read, a refusal when no branch serves the route (no group matches, no gradient covers the course, no shared legs).
    /// </summary>
    private static string? SelectPath(OdpRequest request, OdpProcedure clause, OdpPlace place, out OdpPath? path, out OdpCourseOpening? opened)
    {
        path = OdpGroupSelector.Select(request, clause, place.Airport, out string? unreadable, out opened);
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
    /// heading rules (<see cref="RefuseHeading"/>), an altitude not known for the route, which otherwise resolves the path's
    /// altitudes, the clause's speed limit (<see cref="RefuseSpeedLimit"/>), a crossing the type is predicted to reach below
    /// its altitude (<see cref="OdpClimbPerformance.RefuseCrossings"/>), a climb gradient for every departure the type falls below
    /// (<see cref="OdpClimbPerformance.RefuseAllGradients"/>), and a climb in hold barred to jets (<see cref="RefuseClimbInHold"/>).
    /// </summary>
    private static string? RefusePath(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, ref OdpPath path)
    {
        string? refusal = (UnsupportedFeature(clause, path.Legs) is { } feature) ? Unsupported(place, feature) : null;
        if ((refusal is not null) || (clause.Referral is not null))
        {
            return refusal;
        }

        return RefuseHeading(request, clause, odp, place, path)
            ?? ResolveAltitudes(request, clause, place, ref path)
            ?? RefuseSpeedLimit(request, clause, odp, place, path)
            ?? OdpClimbPerformance.RefuseCrossings(request, clause, odp, place, path)
            ?? OdpClimbPerformance.RefuseAllGradients(request, clause, odp, place, path)
            ?? RefuseClimbInHold(request, clause, odp, place, path);
    }

    /// <summary>
    /// The refusal of the clause's speed notes: a limit whose end YAAT cannot read (a field crossing is a VCOA's end, unread on the
    /// procedure), else a limit below the type's minimum departure speed (<see cref="OdpSpeedLimits.RefuseBelowFloor"/>).
    /// </summary>
    internal static string? RefuseSpeedLimit(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, OdpPath path)
    {
        IReadOnlyList<OdpSpeedLimitNote> notes = OdpSpeedLimits.Read(clause.Notes, out string? unreadable);
        unreadable ??= notes.FirstOrDefault(n => n.Until == OdpSpeedLimitUntil.FieldCrossing)?.Text;
        return (unreadable is not null)
            ? Unsupported(place, $"a speed limit YAAT cannot read (\"{unreadable}\")")
            : OdpSpeedLimits.RefuseBelowFloor(
                OdpSpeedLimits.Assign(notes, FlownPath(clause, path, odp)),
                request,
                $"The runway {place.Runway} obstacle departure at {place.Airport}"
            );
    }

    /// <summary>
    /// Refused for a jet (<see cref="AircraftCategory.Jet"/>) on a clause whose note bars the climb in hold to turbojets
    /// (<c>{"climb_in_hold_not_authorised": "turbojet"}</c>, LVS 32), when the path flies a climb hold and the type is predicted to
    /// reach the hold's fix below its resolved altitude (<see cref="OdpClimbPredictor.AltitudeAtCrossing"/>): it would have to climb
    /// in the hold. A jet predicted at or above it leaves the hold at once and flies the clause; any other type flies the hold.
    /// </summary>
    private static string? RefuseClimbInHold(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, OdpPath path)
    {
        string type = AircraftState.NormalizedBaseType(request.AircraftType);
        if (!ClimbInHoldBarredToJets(clause) || (AircraftCategorization.Categorize(type) != AircraftCategory.Jet))
        {
            return null;
        }

        if (OdpPredictionStart.At(place.Airport, odp.Runway, request.DeclinationDeg) is not { } start)
        {
            return null;
        }

        List<ProcedureLeg> legs = OdpClimbPerformance.PredictedLegs(clause, path, odp, start, place.Airport);
        int hold = legs.FindIndex(l => (l.Type == ProcedureLegType.HoldToAltitude) && (l.TargetAltitudeFt is not null));
        if ((hold < 1) || (legs[hold].TargetAltitudeFt is not { } holdFt))
        {
            return null;
        }

        List<ProcedureLeg> toFix = [.. legs.Take(hold - 1), new ProcedureLeg(legs[hold - 1]) { CrossingAtOrAboveFt = (int)holdFt }];
        double? atFix = OdpClimbPredictor.AltitudeAtCrossing(toFix, start, type, AircraftCategory.Jet);
        return ((atFix is { } at) && (at < holdFt))
            ? $"Unable the runway {place.Runway} obstacle departure at {place.Airport}, climb in hold not authorized for jets"
            : null;
    }

    private static bool ClimbInHoldBarredToJets(OdpProcedure clause) =>
        clause.Notes.Any(n =>
            n.TryGetValue("climb_in_hold_not_authorised", out JsonElement value)
            && (value.ValueKind == JsonValueKind.String)
            && string.Equals(value.GetString(), "turbojet", StringComparison.OrdinalIgnoreCase)
        );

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
    private static string? RefuseFiledChartedOdp(OdpRequest request, OdpProcedure clause, OdpPlace place)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (LeadingFiledSid(request, navDb, RouteTokens(request)) is not { } filed)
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
        if ((legs.Any(l => l.Type is "HF" or "HM")) || (HasNote(clause, "expect_further_clearance")))
        {
            return "a hold for further clearance";
        }

        if (legs.Any(l => l.InterceptAirway is not null))
        {
            return "an airway intercept";
        }

        return UnsupportedNote(clause);
    }

    /// <summary>The feature YAAT does not fly yet that a note of the clause names; null when no note needs one.</summary>
    private static string? UnsupportedNote(OdpProcedure clause)
    {
        if (HasNote(clause, "sector_altitudes") && (!HoldAtSectorFix(clause)))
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

    /// <summary>
    /// Whether the clause codes a climb hold at its sector altitudes' fix, which the altitude picked by bearing is flown in
    /// (<see cref="OdpGroupSelector.Select"/>); sector altitudes at a fix with no hold (a crossing alone) are not flown yet.
    /// </summary>
    private static bool HoldAtSectorFix(OdpProcedure clause) =>
        (OdpSectorAltitudes.From(clause.Notes)?.Fix is { } fix)
        && clause.Legs.Any(l => IsHold(l) && string.Equals(l.Fix?.Ident, fix, StringComparison.OrdinalIgnoreCase));

    private static bool HasNote(OdpProcedure clause, string kind) => clause.Notes.Any(n => n.ContainsKey(kind));

    /// <summary>
    /// For a clause that climbs on a range of headings, a refusal when no heading is given, and for one outside the range and its
    /// alternatives that no climb gradient covers (<see cref="GradientCovering"/>), or whose gradient the type's still-air climb
    /// falls below (<see cref="OdpClimbPerformance.RefuseHeadingGradient"/>); a refusal for one that ends on an assigned heading.
    /// Null for a clause that needs no heading: <see cref="Bind"/> has already read a three-digit argument to it as the altitude.
    /// </summary>
    private static string? RefuseHeading(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpPlace place, OdpPath path)
    {
        if (clause.HeadingRange is { } range)
        {
            string alternatives = string.Concat(clause.HeadingRangeAlternatives.Select(a => $" or between {a.From:000} and {a.To:000} clockwise"));
            if (odp.InitialHeading is { } heading)
            {
                int h = HeadingDegrees(heading);
                if (HeadingAccepted(OdpHeadingRange.Of(range, clause.HeadingRangeAlternatives), h))
                {
                    return null;
                }

                return (GradientCovering(clause, h) is { } gradient)
                    ? OdpClimbPerformance.RefuseHeadingGradient(request, odp, place, HeadingClimbPath(clause, path, odp, gradient.ToFt), gradient)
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

        return null;
    }

    /// <summary>
    /// The climb gradient that opens a heading outside the clause's own ranges: one whose headings (each clockwise) include it, else
    /// one for all other courses (the headings outside the clause's ranges); null when none does, and the heading stays refused.
    /// A course of flight outside every group of a legs clause is read the same way (<see cref="OdpGroupSelector.Select"/>).
    /// </summary>
    internal static OdpClimbGradient? GradientCovering(OdpProcedure clause, int heading)
    {
        IReadOnlyList<OdpClimbGradient> gradients = OdpClimbGradient.From(clause.Notes);
        return gradients.FirstOrDefault(g => (g.Kind == OdpGradientKind.Headings) && g.Headings.Any(r => InRange(r.From, r.To, true, heading)))
            ?? gradients.FirstOrDefault(g => g.Kind == OdpGradientKind.Other);
    }

    /// <summary>
    /// Resolves the path's altitudes for the filed route (<see cref="OdpMinimumAltitudes.Resolve"/>); refused for the first symbol
    /// (MEA, MCA, MOCA) on the path or a crossing that no rule gives for the route, or a symbolic route altitude.
    /// </summary>
    private static string? ResolveAltitudes(OdpRequest request, OdpProcedure clause, OdpPlace place, ref OdpPath path)
    {
        var query = new OdpAltitudeQuery(FiledRouteTokens(request), request.GivenAltitudeFt, request.Airport);
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, query, out (string Symbol, string? Fix)? unknown);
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

    /// <summary>
    /// Whether the controller's heading is one the clause's range opens only by its climb gradient: the clause climbs on a range of
    /// headings and the heading lies outside the range and its alternatives. Such a heading is flown as a plain vectored heading.
    /// </summary>
    internal static bool HeadingOpened(OdpProcedure clause, OdpDeparture odp) =>
        (clause.HeadingRange is { } range)
        && (odp.InitialHeading is { } heading)
        && !HeadingAccepted(OdpHeadingRange.Of(range, clause.HeadingRangeAlternatives), HeadingDegrees(heading));

    /// <summary>
    /// Whether <paramref name="heading"/> lies in the clause's range or one of its alternatives, both ends included, each turning the
    /// way it runs from its first heading: the test <c>CTO ODPnn HHH</c> is refused by, and the menu's heading box sends by.
    /// </summary>
    internal static bool HeadingAccepted(OdpHeadingRange ranges, int heading) =>
        ranges.Spans.Any(span => InRange(span.From, span.To, span.Clockwise, heading));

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

    /// <summary>
    /// R24: with no altitude assigned, refused when the flight plan's filed altitude is below the highest at-or-above altitude
    /// flown (<see cref="FlownClimb"/>). Null when an altitude is assigned (R18 judges it), the plan files no altitude, or the
    /// path gives no climb.
    /// </summary>
    internal static string? RefuseBelowFiled(OdpAccepted accepted, OdpDeparture odp, OdpRequest request, int? assignedAltitude)
    {
        if ((assignedAltitude is not null) || (request.FiledAltitudeFt is not { } filed))
        {
            return null;
        }

        int? climb = FlownClimb(accepted.Clause, accepted.Path, odp);
        return ((climb is { } alt) && (filed < alt))
            ? $"The runway {accepted.Place.Runway} obstacle departure at {accepted.Place.Airport} climbs to {alt:N0}; "
                + $"the filed altitude {filed:N0} is below it"
            : null;
    }

    /// <summary>
    /// The highest at-or-above altitude in feet of the legs flown; null when none gives one. A heading outside the range that its
    /// climb gradient opens (<see cref="HeadingOpened"/>) is not raised to the range's altitude.
    /// </summary>
    private static int? FlownClimb(OdpProcedure clause, OdpPath path, OdpDeparture odp)
    {
        int? range = ((odp.InitialHeading is null) || HeadingOpened(clause, odp)) ? null : clause.HeadingRange?.Altitude?.AtOrAbove?.Feet;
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

    /// <summary>
    /// The path's legs as CIFP legs, in order, at their resolved at-or-above altitudes. An HA leg climbs to its exit altitude
    /// (<see cref="HoldExitAltitude"/>), and is left out when an earlier leg already crosses its fix above the HA's own altitude, or
    /// at it on a leg other than a DF/TF/CF (<see cref="HoldMetEarlier"/>): there is nothing to climb in the hold. A DF/TF/CF to the
    /// same altitude keeps the HA, which the phase skips for an aircraft that arrives at or above it.
    /// </summary>
    /// <param name="path">The path the clause flies, at its resolved altitudes.</param>
    /// <param name="runwayMagnetic">The runway's magnetic heading, for a heading or course leg that gives none.</param>
    /// <returns>The CIFP legs, each with its index on the path as its sequence.</returns>
    internal static List<CifpLeg> BuildCifpLegs(OdpPath path, double? runwayMagnetic)
    {
        var legs = new List<CifpLeg>(path.Legs.Count);
        for (int i = 0; i < path.Legs.Count; i++)
        {
            bool hold = IsHold(path.Legs[i]);
            if (hold && HoldMetEarlier(path, i))
            {
                continue;
            }

            int? atOrAbove = hold ? HoldExitAltitude(path, i) : path.Altitudes[i];
            CifpLeg leg = ToCifpLeg(path.Legs[i], i, atOrAbove, runwayMagnetic, path.SpeedLimits.ElementAtOrDefault(i));
            legs.Add(leg with { OdpCrossingAtOrAboveFt = path.CrossingFloors.ElementAtOrDefault(i) });
        }

        return legs;
    }

    /// <summary>Whether <paramref name="leg"/> is an HA leg, a climb in a holding pattern.</summary>
    private static bool IsHold(OdpLegEntry leg) => string.Equals(leg.Type, "HA", StringComparison.OrdinalIgnoreCase);

    /// <summary>The at-or-above altitudes of the legs before leg <paramref name="index"/> that end at its fix.</summary>
    private static IEnumerable<int?> EarlierAtFix(OdpPath path, int index) =>
        Enumerable.Range(0, index).Where(i => SameFix(path.Legs[i], path.Legs[index])).Select(i => path.Altitudes[i]);

    private static bool SameFix(OdpLegEntry a, OdpLegEntry b) =>
        (a.Fix?.Ident is { } fix) && string.Equals(fix, b.Fix?.Ident, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an earlier leg ending at the HA leg's fix already climbs above the HA's own at-or-above altitude, or to it on a leg
    /// that is not a DF/TF/CF: a DF/TF/CF to the same altitude only targets the climb, so the published hold stays for an aircraft
    /// that arrives below it (the phase skips the hold for one that arrives at or above it).
    /// </summary>
    private static bool HoldMetEarlier(OdpPath path, int index) =>
        (path.Altitudes[index] is { } own)
        && Enumerable
            .Range(0, index)
            .Any(i => SameFix(path.Legs[i], path.Legs[index]) && (path.Altitudes[i] is { } earlier) && MeetsHold(path.Legs[i], earlier, own));

    private static bool MeetsHold(OdpLegEntry earlier, int altitude, int own) =>
        (altitude > own) || ((altitude == own) && (earlier.Type is not ("DF" or "TF" or "CF")));

    /// <summary>
    /// Whether an earlier leg ending at the HA leg's fix climbs to the HA's own altitude or higher, so the hold's climb to a rounded
    /// MVA adds nothing the RPO needs telling (<see cref="FlownMvaClimb"/>).
    /// </summary>
    private static bool HoldClimbMetEarlier(OdpPath path, int index) =>
        (path.Altitudes[index] is { } own) && EarlierAtFix(path, index).Any(altitude => altitude >= own);

    /// <summary>
    /// The altitude an HA leg's hold is left at: the highest of its own at-or-above altitude (a clause crossing at its fix folded in
    /// by <see cref="WithHoldCrossings(IReadOnlyList{OdpResolvedCrossing}, OdpPath)"/>) and those of the earlier legs ending at its fix.
    /// </summary>
    private static int? HoldExitAltitude(OdpPath path, int index) => EarlierAtFix(path, index).Append(path.Altitudes[index]).Max();

    /// <summary>
    /// The path with each HA leg's altitude raised to a clause crossing at its fix, so the hold is left at or above both; the other
    /// legs' altitudes are unchanged.
    /// </summary>
    /// <param name="crossings">The clause's crossings (<see cref="OdpProcedure.Crossings"/>).</param>
    /// <param name="path">The path the clause flies, at its resolved altitudes.</param>
    /// <returns>The path, its HA legs' altitudes raised to the crossings at their fixes.</returns>
    internal static OdpPath WithHoldCrossings(IReadOnlyList<OdpCrossingEntry> crossings, OdpPath path) =>
        WithHoldCrossings(
            [
                .. crossings
                    .Select(c => ((c.Fix is { } fix) && (c.AtOrAbove?.Feet is { } feet)) ? new OdpResolvedCrossing(fix, feet) : null)
                    .OfType<OdpResolvedCrossing>(),
            ],
            path
        );

    /// <summary>
    /// The path with each HA leg's altitude raised to a crossing at its fix, so the hold is left at or above both, and each leg's
    /// crossing floor (<see cref="OdpPath.CrossingFloors"/>, <see cref="CrossingFloor"/>); the other legs' altitudes are unchanged.
    /// </summary>
    /// <param name="crossings">The clause's crossings at their altitudes for the filed route (<see cref="OdpPath.Crossings"/>).</param>
    /// <param name="path">The path the clause flies, at its resolved altitudes.</param>
    /// <returns>The path, its HA legs' altitudes raised to the crossings at their fixes, with its crossing floors.</returns>
    internal static OdpPath WithHoldCrossings(IReadOnlyList<OdpResolvedCrossing> crossings, OdpPath path)
    {
        OdpPath raised = path with
        {
            Altitudes =
            [
                .. path.Altitudes.Select(
                    (altitude, i) => IsHold(path.Legs[i]) ? CrossingsAt(crossings, path.Legs[i]).Append(altitude).Max() : altitude
                ),
            ],
        };
        return raised with { CrossingFloors = [.. path.Legs.Select((_, i) => CrossingFloor(crossings, raised, i))] };
    }

    /// <summary>The altitudes of the crossings at <paramref name="leg"/>'s fix.</summary>
    private static IEnumerable<int?> CrossingsAt(IReadOnlyList<OdpResolvedCrossing> crossings, OdpLegEntry leg) =>
        crossings.Where(c => string.Equals(c.Fix, leg.Fix?.Ident, StringComparison.OrdinalIgnoreCase)).Select(c => (int?)c.AltitudeFt);

    /// <summary>
    /// The crossing floor of the leg at <paramref name="index"/>: the highest crossing at its fix when it is the last leg other than
    /// an HA to end there and no climb hold at that fix is flown (an HA an earlier leg meets is not, <see cref="HoldMetEarlier"/>);
    /// null otherwise, and for an HA leg, which leaves the fix at or above the crossing.
    /// </summary>
    private static int? CrossingFloor(IReadOnlyList<OdpResolvedCrossing> crossings, OdpPath path, int index)
    {
        OdpLegEntry leg = path.Legs[index];
        bool endedLater = path.Legs.Skip(index + 1).Any(later => (!IsHold(later)) && SameFix(later, leg));
        return (IsHold(leg) || endedLater || HoldFlownAt(path, leg)) ? null : CrossingsAt(crossings, leg).Max();
    }

    /// <summary>Whether an HA leg at <paramref name="leg"/>'s fix is flown: one no earlier leg meets (<see cref="HoldMetEarlier"/>).</summary>
    private static bool HoldFlownAt(OdpPath path, OdpLegEntry leg) =>
        Enumerable.Range(0, path.Legs.Count).Any(i => IsHold(path.Legs[i]) && SameFix(path.Legs[i], leg) && (!HoldMetEarlier(path, i)));

    /// <summary>
    /// One leg as a CIFP leg: the heading or course (runway heading on a heading or course leg that gives none), the altitudes, the
    /// fix (by ident, else the FRD of its navaid, radial and distance, with its position carried on the leg), and the navaid, radial
    /// and distance a VD/CD or CF reads, and the leg's speed limit. An HA leg's course and turn are its hold's inbound course and turn.
    /// </summary>
    private static CifpLeg ToCifpLeg(OdpLegEntry leg, int sequence, int? atOrAbove, double? runwayMagnetic, ProcedureSpeedLimit? speedLimit)
    {
        CifpPathTerminator terminator = Enum.Parse<CifpPathTerminator>(leg.Type!, ignoreCase: true);
        double? course =
            (terminator == CifpPathTerminator.HA)
                ? leg.Hold?.InboundCourse
                : (leg.Heading ?? leg.Course ?? (IsHeadingOrCourseLeg(terminator) ? runwayMagnetic : null));
        (string fixId, (double Lat, double Lon)? fixPos) = ResolveLegFix(leg, terminator);
        return new CifpLeg(
            fixId,
            terminator,
            TurnOf(leg, terminator),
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
        )
        {
            OdpSpeedLimit = speedLimit,
        };
    }

    private static bool IsHeadingOrCourseLeg(CifpPathTerminator terminator) =>
        terminator is CifpPathTerminator.VA or CifpPathTerminator.VI or CifpPathTerminator.VM or CifpPathTerminator.CA or CifpPathTerminator.CI;

    /// <summary>The leg's turn, an HA leg's its hold's: its first letter, upper case; null when it gives none.</summary>
    private static char? TurnOf(OdpLegEntry leg, CifpPathTerminator terminator) =>
        (((terminator == CifpPathTerminator.HA) ? leg.Hold?.Turn : leg.Turn) is { Length: > 0 } turn) ? char.ToUpperInvariant(turn[0]) : null;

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
    /// the filed route ahead. The path's own end (<see cref="OdpPath.OnCourse"/>, <see cref="OdpPath.OnCourseTurn"/>) closes the
    /// last leg.
    /// </summary>
    private static DepartureRouteResult BuildRoute(
        AircraftState aircraft,
        OdpPath path,
        double? runwayMagnetic,
        string airport,
        TurnDirection? openTurn
    )
    {
        List<ProcedureLeg> legs = ProcedureLegsFor(path, runwayMagnetic, airport, openTurn);
        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(BuildCifpLegs(path, runwayMagnetic));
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
    /// The procedure legs a path flies: its CIFP legs (<see cref="BuildCifpLegs"/>) resolved with their holds flown
    /// (<see cref="ProcedureLegResolver.Resolve"/>), each CA/CI leg anchored on its navaid, and the last leg given the path's end
    /// (<see cref="WithOnCourse"/>: its <see cref="OdpPath.OnCourseTurn"/> and <see cref="OdpPath.OnCourse"/>).
    /// </summary>
    /// <param name="path">The path the clause flies, at its resolved altitudes.</param>
    /// <param name="runwayMagnetic">The runway's magnetic heading, for a heading or course leg that gives none.</param>
    /// <param name="airport">The procedure's airport, which a hold's published inbound course is read with.</param>
    /// <param name="openTurn">The first turn the clause leaves open (<see cref="OdpTurnRules.OpenTurn"/>), written where it is flown
    /// (<see cref="OdpTurnRules.WithFirstTurn"/>); null for none.</param>
    /// <returns>The procedure legs, in order.</returns>
    internal static List<ProcedureLeg> ProcedureLegsFor(OdpPath path, double? runwayMagnetic, string airport, TurnDirection? openTurn)
    {
        List<CifpLeg> cifpLegs = BuildCifpLegs(path, runwayMagnetic);
        List<ProcedureLeg> legs = AnchorCourseLegs(ProcedureLegResolver.Resolve(cifpLegs, airport), cifpLegs);
        if (legs.Count > 0)
        {
            legs[^1] = WithOnCourse(legs[^1], path.OnCourseTurn, path.OnCourse);
        }

        return OdpTurnRules.WithFirstTurn(legs, openTurn);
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
            anchored.Add((source is null) ? leg : WithNavaidAnchor(leg, source));
        }

        return anchored;
    }

    /// <summary>
    /// The leg anchored on its source's navaid: the navaid's position as its <see cref="ProcedureLeg.FixPosition"/>, the course line
    /// the leg flies and intercepts, and the navaid's variation of record as its <see cref="ProcedureLeg.RadialDeclinationDeg"/>, so
    /// the line is the published radial (<see cref="RadialConversion"/>). The leg unchanged when the navaid is not in the navdata.
    /// </summary>
    private static ProcedureLeg WithNavaidAnchor(ProcedureLeg leg, CifpLeg source)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        string? navaid = source.RecommendedNavaidId;
        if (string.IsNullOrWhiteSpace(navaid) || (navDb.GetFixPosition(navaid) is not { } pos))
        {
            return leg;
        }

        var position = new LatLon(pos.Lat, pos.Lon);
        return new ProcedureLeg(leg)
        {
            FixPosition = position,
            RadialDeclinationDeg = RadialConversion.Declination(navDb, navaid, CifpNavaidRef.ForLeg(source), position),
        };
    }

    /// <summary>
    /// The procedure's last leg with the path's end: <see cref="ProcedureLeg.OnCourseTurn"/> from its turn onto course
    /// (<paramref name="onCourseTurn"/>, "L" or "R"), and <see cref="ProcedureLeg.JoinsRouteAhead"/> when it ends on course
    /// (<paramref name="joinsRouteAhead"/>).
    /// </summary>
    private static ProcedureLeg WithOnCourse(ProcedureLeg leg, string? onCourseTurn, bool joinsRouteAhead) =>
        new(leg)
        {
            OnCourseTurn = onCourseTurn switch
            {
                "L" => TurnDirection.Left,
                "R" => TurnDirection.Right,
                _ => null,
            },
            JoinsRouteAhead = joinsRouteAhead,
        };

    /// <summary>
    /// The route of the runway's VCOA, the climb in visual conditions over the airport: a <see cref="ProcedureLegType.ClimbOverAirport"/>
    /// leg at the airport reference point (its orbit's turn by <see cref="VcoaClimbSteering.OrbitTurn"/>, its radius by
    /// <see cref="VcoaClimbSteering.OrbitRadiusNm"/>), then the VCOA's own legs at their altitudes for the filed route (the MEA rule), the
    /// last joining the route ahead when the VCOA ends on course; as targets those legs' fixes, then the filed route ahead. Null, with
    /// the reason logged, when no clause for the runway publishes a VCOA, it has no published minimums or no altitude in feet, the
    /// airport has no known position, or a symbolic altitude is not known for the filed route. The first clause for the runway that
    /// publishes a VCOA is flown.
    /// </summary>
    /// <param name="aircraft">The departing aircraft, whose flight plan gives the airport and the filed route.</param>
    /// <param name="runway">The departure runway.</param>
    /// <param name="requestedTurn">The orbit direction the controller gave; null for none.</param>
    /// <param name="assignedAltitude">The altitude the clearance assigns, standing in for an MEA/MCA no airway gives; null for none.</param>
    internal static DepartureRouteResult? BuildVcoaRoute(AircraftState aircraft, string runway, TurnDirection? requestedTurn, int? assignedAltitude)
    {
        OdpRequest request = OdpRequest.From(aircraft) with { GivenAltitudeFt = assignedAltitude };
        if (ResolveVcoa(request, runway, out string why) is not { } vcoa)
        {
            Log.LogWarning("{Callsign}: the runway {Runway} VCOA at {Airport} is not built: {Why}", aircraft.Callsign, runway, request.Airport, why);
            return null;
        }

        double? runwayMagnetic = RunwayMagneticHeading(aircraft, request.Airport, runway);
        List<ProcedureLeg> vcoaLegs = ProcedureLegsFor(vcoa.Path, runwayMagnetic, request.Airport, null);
        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(BuildCifpLegs(vcoa.Path, runwayMagnetic));
        targets.AddRange(RouteAheadTargets(aircraft, (targets.Count > 0) ? targets[^1].Name : null));
        DepartureClearanceHandler.StripNearDepartureTargets(targets, aircraft.FlightPlan.Departure);
        LatLon? next = vcoaLegs.Select(l => l.FixPosition).FirstOrDefault(p => p is not null) ?? targets.FirstOrDefault()?.Position;
        ProcedureLeg climb = ClimbOverAirportLeg(
            aircraft,
            vcoa,
            new VcoaSides(requestedTurn, RunwayTrueHeading(aircraft, request.Airport, runway), next)
        );
        List<ProcedureLeg> legs = [(vcoaLegs.Count == 0) ? WithOnCourse(climb, null, vcoa.Path.OnCourse) : climb, .. vcoaLegs];
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign} VCOA: {Legs} legs, {Turn} orbit of {Radius:F2}nm, targets {Targets}",
                aircraft.Callsign,
                legs.Count,
                climb.Turn,
                climb.OrbitRadiusNm,
                string.Join(' ', targets.Select(t => t.Name))
            );
        }

        List<string>? warnings = (FlownMvaClimb(vcoa.Path) is { } mvaClimb) ? [MvaNotice(aircraft, mvaClimb)] : null;
        return new DepartureRouteResult(targets, null, ProcedureLegs: legs, Warnings: warnings);
    }

    /// <summary>
    /// What a VCOA is built from: its clause's entry, its minimums, its altitude in feet, the airport as the request names it and its
    /// position, its path (its legs' speed limits on it), and the speed limit on the climb over the airport.
    /// </summary>
    private sealed record VcoaInputs(
        OdpVcoaEntry Vcoa,
        OdpVcoaMinimumsEntry Minimums,
        int AltitudeFt,
        string Airport,
        LatLon Arp,
        OdpPath Path,
        ProcedureSpeedLimit? ClimbSpeedLimit
    );

    /// <summary>The controller's orbit direction, the runway's true heading, and the first position the route flies to after the climb.</summary>
    private sealed record VcoaSides(TurnDirection? Requested, double? RunwayTrue, LatLon? Next);

    /// <summary>
    /// The inputs of the runway's VCOA (<see cref="VcoaInputs"/>), its path's altitudes resolved for the filed route; null with
    /// <paramref name="why"/> when one is missing (<see cref="BuildVcoaRoute"/>).
    /// </summary>
    private static VcoaInputs? ResolveVcoa(OdpRequest request, string runway, out string why)
    {
        if (PublishedVcoa(request, runway, out why) is not { } published)
        {
            return null;
        }

        (OdpProcedure clause, OdpVcoaEntry vcoa, OdpVcoaMinimumsEntry minimums, int altitudeFt) = published;
        if (NavigationDatabase.Instance.GetAirportPosition(request.Airport) is not { } arp)
        {
            why = "the airport has no known position";
            return null;
        }

        var path = OdpPath.Of(vcoa.Legs ?? [], vcoa.OnCourse, null);
        var query = new OdpAltitudeQuery(FiledRouteTokens(request), request.GivenAltitudeFt, request.Airport);
        if (OdpMinimumAltitudes.Resolve(clause, path, query, out (string Symbol, string? Fix)? unknown) is not { } resolved)
        {
            why = $"no {unknown?.Symbol ?? "MEA"} is known for the filed route from {unknown?.Fix ?? request.Airport}";
            return null;
        }

        (ProcedureSpeedLimit? climbLimit, IReadOnlyList<ProcedureSpeedLimit?> legLimits) = OdpSpeedLimits.AssignVcoa(
            OdpSpeedLimits.ReadVcoa(vcoa, out _),
            resolved
        );
        var position = new LatLon(arp.Lat, arp.Lon);
        return new VcoaInputs(vcoa, minimums, altitudeFt, request.Airport, position, resolved with { SpeedLimits = legLimits }, climbLimit);
    }

    /// <summary>
    /// The first clause for the runway that publishes a VCOA, with the VCOA, its minimums and its altitude in feet; null with
    /// <paramref name="why"/> when there is none, or it has no minimums or no altitude in feet.
    /// </summary>
    private static (OdpProcedure Clause, OdpVcoaEntry Vcoa, OdpVcoaMinimumsEntry Minimums, int AltitudeFt)? PublishedVcoa(
        OdpRequest request,
        string runway,
        out string why
    )
    {
        OdpProcedure? clause = NavigationDatabase.Instance.Odps.For(request.Airport)?.ClausesFor(runway).FirstOrDefault(c => c.Vcoa is not null);
        why = "no VCOA is published for the runway";
        if (clause?.Vcoa is not { } vcoa)
        {
            return null;
        }

        why = "no VCOA minimums are published for the runway";
        if (vcoa.Minimums is not { } minimums)
        {
            return null;
        }

        why = "its altitude is not in feet";
        return (vcoa.AtOrAbove?.Feet is { } altitudeFt) ? (clause, vcoa, minimums, altitudeFt) : null;
    }

    /// <summary>
    /// The VCOA's <see cref="ProcedureLegType.ClimbOverAirport"/> leg: at the airport reference point, at or above the VCOA altitude,
    /// its orbit's turn and radius, and the published crossing course (magnetic) when the VCOA gives a crossing direction.
    /// </summary>
    private static ProcedureLeg ClimbOverAirportLeg(AircraftState aircraft, VcoaInputs vcoa, VcoaSides sides)
    {
        double? crossingMagnetic = OdpGroupSelector.DirectionBearing(vcoa.Vcoa.CrossDirection);
        double? crossingTrue = (crossingMagnetic is { } c) ? new MagneticHeading(c).ToTrue(aircraft.Declination).Degrees : null;
        double? onCourseTrue = (sides.Next is { } next) ? GeoMath.BearingTo(vcoa.Arp, next) : null;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return new ProcedureLeg
        {
            Type = ProcedureLegType.ClimbOverAirport,
            FixPosition = vcoa.Arp,
            TargetAltitudeFt = vcoa.AltitudeFt,
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, vcoa.AltitudeFt),
            Turn = VcoaClimbSteering.OrbitTurn(sides.Requested, crossingTrue, sides.RunwayTrue, onCourseTrue),
            OrbitRadiusNm = VcoaClimbSteering.OrbitRadiusNm(aircraft.AircraftType, category, vcoa.AltitudeFt, vcoa.Minimums.VisibilitySm),
            CrossingCourseMagnetic = crossingMagnetic,
            AirportId = vcoa.Airport,
            SpeedLimit = vcoa.ClimbSpeedLimit,
        };
    }

    /// <summary>The runway's true heading; null when the runway is not found.</summary>
    private static double? RunwayTrueHeading(AircraftState aircraft, string airport, string runway)
    {
        string designator = RunwayIdentifier.NormalizeDesignator(runway);
        RunwayInfo? info =
            (aircraft.Phases?.AssignedRunway is { } assigned) && (assigned.Designator == designator)
                ? assigned
                : NavigationDatabase.Instance.GetRunway(airport, runway);
        return info?.TrueHeading.Degrees;
    }

    /// <summary>
    /// The filed route ahead as targets: the route with a leading SID token dropped, expanded for navigation, after
    /// <paramref name="lastLegFix"/> when the route repeats it; the destination, after any leg fixes, when the route gives no fix.
    /// </summary>
    private static List<NavigationTarget> RouteAheadTargets(AircraftState aircraft, string? lastLegFix)
    {
        var request = OdpRequest.From(aircraft);
        List<NavigationTarget> targets = RouteFixesAhead(request, lastLegFix, out bool routeGaveFix);
        if (!routeGaveFix)
        {
            AddDestination(request, NavigationDatabase.Instance, targets);
        }

        return targets;
    }

    /// <summary>
    /// The fixes of the filed route ahead, the route with a leading SID token dropped and expanded for navigation, after
    /// <paramref name="lastLegFix"/> when the route leads with it; <paramref name="routeGaveFix"/> says whether the route gave any
    /// fix, the one it leads with included.
    /// </summary>
    internal static List<NavigationTarget> RouteFixesAhead(OdpRequest request, string? lastLegFix, out bool routeGaveFix)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var targets = new List<NavigationTarget>();
        routeGaveFix = false;
        foreach (string name in navDb.ExpandRouteForNavigation(RouteWithoutLeadingSid(request, navDb), request.Departure))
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
    internal static string[] FiledRouteTokens(OdpRequest request) =>
        RouteWithoutLeadingSid(request, NavigationDatabase.Instance).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string RouteWithoutLeadingSid(OdpRequest request, NavigationDatabase navDb)
    {
        string[] tokens = RouteTokens(request);
        return string.Join(' ', (LeadingFiledSid(request, navDb, tokens) is null) ? tokens : tokens[1..]);
    }

    private static void AddDestination(OdpRequest request, NavigationDatabase navDb, List<NavigationTarget> targets)
    {
        string? destination = request.Destination;
        if ((destination is not null) && (navDb.GetAirportPosition(destination) is { } pos))
        {
            targets.Add(new NavigationTarget { Name = destination, Position = new LatLon(pos.Lat, pos.Lon) });
        }
    }
}
