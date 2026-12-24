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

/// <summary>
/// The navaid or fix a VCOA crosses after its climb over the airport (<see cref="OdpRouteResolver.VcoaCrossingFor"/>): its ident, its
/// position and the magnetic course to cross it on.
/// </summary>
internal sealed record VcoaCrossing(string Ident, LatLon Position, double CourseMagnetic);

internal static partial class OdpRouteResolver
{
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
    /// The refusal of <c>CTO VCOAnn</c>, null when it can be flown, in this order: no VCOA published for the runway (V1), a
    /// choice between different VCOAs (V2), a filed charted obstacle departure that is not the runway's (V3), a VCOA not fully
    /// coded (V4), no published VCOA minimums (V4b), a feature on the VCOA YAAT does not fly yet (V5), an altitude not known for
    /// the route (V6), an assigned altitude below the climb (V7), with none assigned a filed altitude below it (V8), a speed limit
    /// YAAT cannot read or below the type's minimum departure speed, the VFR refusal (V9), then weather below the VCOA minimums
    /// (V10) and a type that cannot remain within the VCOA visibility's distance at its minimum departure speed (V11, still air
    /// first, then the METAR's wind at the takeoff clearance). Only the VCOA's own notes and legs are judged.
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
        return refusal ?? RefuseVcoaConditions(query, published.Vcoa, place);
    }

    /// <summary>
    /// The VCOA's conditions: the weather below its minimums (V10, <see cref="RefuseVcoaWeather"/>), then whether the type fits
    /// within the distance its visibility allows (V11, <see cref="RefuseVcoaFit"/>).
    /// </summary>
    private static string? RefuseVcoaConditions(VcoaQuery query, OdpVcoaEntry vcoa, OdpPlace place) =>
        RefuseVcoaWeather(query.Metar, vcoa, place) ?? RefuseVcoaFit(query, vcoa, place);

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
                (UnsupportedVcoaFeature(clause, vcoa) is { } feature)
                    ? $"The runway {place.Runway} VCOA at {place.Airport} needs {feature}, which YAAT does not fly yet"
                    : null
            );
    }

    /// <summary>
    /// The VCOA notes that make the climb depend on a branch YAAT cannot read; the <c>branch</c> and <c>on_course_when</c> notes are
    /// the VCOA's groups (<see cref="OdpVcoaGroups.Groups"/>), read unless <see cref="OdpGroupSelector.UnreadableVcoaBranch"/> says not.
    /// </summary>
    private static readonly HashSet<string> VcoaBranchNotes = new(StringComparer.Ordinal) { "applies_to_courses", "legs_for_other_courses" };

    /// <summary>
    /// The first feature of the VCOA that YAAT does not fly yet, as its refusal names it: a note feature (<see cref="UnsupportedVcoaNotes"/>);
    /// a leg or conditional note feature (<see cref="UnsupportedVcoaLegs"/>); or an airport to climb over that is a navaid or fix the
    /// export gave no <see cref="OdpVcoaEntry.Over"/> for (out-of-date data).
    /// Null when there is none; the informational notes (ATC approval, notify ATC, the on-course direction) need nothing.
    /// </summary>
    internal static string? UnsupportedVcoaFeature(OdpProcedure clause, OdpVcoaEntry vcoa)
    {
        if (UnsupportedVcoaNotes(clause, vcoa) is { } feature)
        {
            return feature;
        }

        if (UnsupportedVcoaLegs(clause, vcoa) is { } legs)
        {
            return legs;
        }

        bool overNavaid = (vcoa.Over is null) && (vcoa.Airport is { } airport) && (NavigationDatabase.Instance.GetFixPosition(airport) is not null);
        return overNavaid ? "a climb in visual conditions over a navaid" : null;
    }

    /// <summary>
    /// The feature the VCOA's notes name that YAAT does not fly yet, in this order: a branch it cannot read
    /// (<see cref="OdpGroupSelector.UnreadableVcoaBranch"/>), a note naming courses or legs for other courses or a radius limit, then
    /// sector altitudes at a fix where the VCOA codes no climb hold; null when none applies.
    /// </summary>
    private static string? UnsupportedVcoaNotes(OdpProcedure clause, OdpVcoaEntry vcoa)
    {
        if (OdpGroupSelector.UnreadableVcoaBranch(OdpVcoaGroups.Groups(vcoa)) is { } when)
        {
            return $"a branch YAAT cannot read (\"{when}\")";
        }

        foreach ((string kind, JsonElement value) in (vcoa.Notes ?? []).SelectMany(n => n))
        {
            if (UnsupportedVcoaNote(kind, value, vcoa) is { } feature)
            {
                return feature;
            }
        }

        OdpProcedure asClause = OdpVcoaGroups.Clause(clause, vcoa);
        return (HasNote(asClause, "sector_altitudes") && (!HoldAtSectorFix(asClause))) ? "crossing altitudes by radial sector" : null;
    }

    /// <summary>
    /// The path the VCOA flies for the filed route: its branch chosen by the course of flight (<see cref="OdpGroupSelector.SelectVcoa"/>),
    /// or all its legs when it has no branches and no sector altitudes; null when no branch serves the route.
    /// </summary>
    private static OdpPath? VcoaPath(OdpRequest request, OdpProcedure clause, OdpVcoaEntry vcoa) =>
        (OdpGroupSelector.SelectVcoa(request, OdpVcoaGroups.Clause(clause, vcoa), request.Airport) is { } path)
            ? OdpVcoaGroups.WithoutClosingFm(path)
            : null;

    /// <summary>
    /// The feature the VCOA's legs or conditional note names that YAAT does not fly yet: an HF/HM leg as a hold for further
    /// clearance, else an airway intercept (a VCOA's airway legs are never resolved), else a conditional climb on a VCOA with no
    /// HA leg; null when none applies.
    /// </summary>
    private static string? UnsupportedVcoaLegs(OdpProcedure clause, OdpVcoaEntry vcoa)
    {
        if ((vcoa.Legs ?? []).Any(l => l.Type is "HF" or "HM"))
        {
            return "a hold for further clearance";
        }

        if ((vcoa.Legs ?? []).Any(l => l.InterceptAirway is not null))
        {
            return "an airway intercept";
        }

        bool conditionalNoHold = ConditionalClimb(clause, vcoa) && (!(vcoa.Legs ?? []).Any(IsHold));
        return conditionalNoHold ? "a conditional climb" : null;
    }

    /// <summary>
    /// Whether the VCOA's own <c>conditional</c> note or its clause's carries the conditional climb: the one rule
    /// <see cref="UnsupportedVcoaLegs"/> and the VCOA's path (<see cref="OdpPath.Conditional"/>) read.
    /// </summary>
    private static bool ConditionalClimb(OdpProcedure clause, OdpVcoaEntry vcoa) =>
        HasNote(clause, "conditional") || (vcoa.Notes ?? []).Any(n => n.ContainsKey("conditional"));

    /// <summary>
    /// The feature YAAT does not fly yet that one VCOA note names: a branch it cannot read, or a radius limit the export gave no
    /// <see cref="OdpVcoaEntry.RemainWithinNm"/> for (out-of-date data); null when the note needs none.
    /// </summary>
    private static string? UnsupportedVcoaNote(string kind, JsonElement value, OdpVcoaEntry vcoa)
    {
        if (VcoaBranchNotes.Contains(kind))
        {
            string when = (value.ValueKind == JsonValueKind.String) ? value.GetString() ?? "" : value.GetRawText();
            return $"a branch YAAT cannot read (\"{when}\")";
        }

        return ((kind == "vcoa_remain_within") && (vcoa.RemainWithinNm is null)) ? "a radius limit for the visual climb" : null;
    }

    /// <summary>
    /// The refusals of the VCOA's climb: a symbolic altitude on its legs not known for the filed route (V6), then against the
    /// highest of its altitude, its legs' altitudes and, when it climbs to the MEA, the MEA floor, an assigned altitude below it
    /// (V7) or, with none assigned, a filed altitude below it (V8).
    /// </summary>
    private static string? RefuseVcoaClimb(VcoaQuery query, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place)
    {
        if (VcoaPath(query.Request, clause, vcoa) is not { } path)
        {
            return $"The runway {place.Runway} VCOA at {place.Airport} has no branch for the filed route";
        }

        var altitudeQuery = new OdpAltitudeQuery(FiledRouteTokens(query.Request), query.AssignedAltitude, query.Request.Airport)
        {
            ClimbsToMea = OdpMinimumAltitudes.ClimbsToMea(vcoa.Notes),
        };
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, altitudeQuery, out (string Symbol, string? Fix)? unknown);
        if (resolved is null)
        {
            return UnknownSymbolRefusal(unknown, place);
        }

        return (resolved.Altitudes.Append(vcoa.AtOrAbove?.Feet).Append(resolved.MeaFloorFt).Max() is { } climb)
            ? RefuseBelowVcoaClimb(query, climb, place)
            : null;
    }

    /// <summary>The VCOA's climb against the assigned altitude below it (V7), else with none assigned the filed altitude below it (V8).</summary>
    private static string? RefuseBelowVcoaClimb(VcoaQuery query, int climb, OdpPlace place)
    {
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
    /// The refusals of the VCOA's flight: the fix it crosses (<see cref="RefuseVcoaCrossing"/>), a turn the clause bars
    /// (<see cref="OdpTurnRules.RefuseBarred"/>), its climb
    /// (<see cref="RefuseVcoaClimb"/>), then its speed limit.
    /// </summary>
    private static string? RefuseVcoaFlight(VcoaQuery query, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place) =>
        RefuseVcoaCrossing(query.Request.Airport, vcoa, place)
        ?? OdpTurnRules.RefuseBarred(clause, query.RequestedTurn, place)
        ?? RefuseVcoaClimb(query, clause, vcoa, place)
        ?? RefuseVcoaSpeedLimit(query.Request, clause, vcoa, place);

    /// <summary>
    /// The refusal of the VCOA's speed notes: a limit whose end YAAT cannot read, else a limit below the type's minimum departure
    /// speed (<see cref="OdpSpeedLimits.RefuseBelowFloor"/>).
    /// </summary>
    private static string? RefuseVcoaSpeedLimit(OdpRequest request, OdpProcedure clause, OdpVcoaEntry vcoa, OdpPlace place)
    {
        if (VcoaPath(request, clause, vcoa) is not { } path)
        {
            return null; // no branch for the route: RefuseVcoaClimb refuses it first
        }

        IReadOnlyList<OdpSpeedLimitNote> notes = OdpSpeedLimits.ReadVcoa(vcoa, out string? unreadable);
        (ProcedureSpeedLimit? climb, IReadOnlyList<ProcedureSpeedLimit?> legs) = OdpSpeedLimits.AssignVcoa(notes, path);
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

    /// <summary>
    /// The still-air fit refusal (V11): the type's minimum departure speed, as true airspeed at the VCOA altitude, above the speed
    /// the orbit can fly within the VCOA's distance limit (<see cref="VcoaLimitNm"/>) at 30 degrees of bank
    /// (<see cref="VcoaOrbitFit.Fits"/>); then the wind at the takeoff clearance (<see cref="RefuseVcoaWind"/>). Null without
    /// published minimums or an altitude in feet.
    /// </summary>
    private static string? RefuseVcoaFit(VcoaQuery query, OdpVcoaEntry vcoa, OdpPlace place)
    {
        if (vcoa.Minimums is not { } minimums)
        {
            return null;
        }

        if (vcoa.AtOrAbove?.Feet is not { } altitudeFt)
        {
            return null;
        }

        string type = AircraftState.NormalizedBaseType(query.Request.AircraftType);
        var fit = new VcoaOrbitFit.VcoaFit(type, AircraftCategorization.Categorize(type), VcoaLimitNm(vcoa, minimums), altitudeFt);
        if (!VcoaOrbitFit.Fits(fit, 0))
        {
            return $"The runway {place.Runway} VCOA at {place.Airport}: unable VCOA, the {type} cannot remain within "
                + $"{FormatMiles(VcoaLimitMiles(vcoa, minimums))} miles of {place.Airport} at its minimum departure speed of "
                + $"{VcoaOrbitFit.FloorKias(type, fit.Category)} KIAS";
        }

        return RefuseVcoaWind(query, fit, VcoaLimitMiles(vcoa, minimums), place);
    }

    /// <summary>
    /// The fit refusal with the METAR's steady wind at the takeoff clearance (V11): the type fits in still air, and the wind speed
    /// taken off the fit speed drops it below the type's minimum departure speed. Null without a steady wind.
    /// </summary>
    private static string? RefuseVcoaWind(VcoaQuery query, VcoaOrbitFit.VcoaFit fit, double miles, OdpPlace place)
    {
        if (query.Metar?.WindSpeedKts is not (int windKts and > 0))
        {
            return null;
        }

        return VcoaOrbitFit.Fits(fit, windKts)
            ? null
            : $"The runway {place.Runway} VCOA at {place.Airport}: unable VCOA, unable to remain within "
                + $"{FormatMiles(miles)} miles of {place.Airport} with the wind, {windKts} knots";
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
    /// The 7110.65 4-3-2.c.2 limit a VCOA clearance adds: "remain within {miles} miles of {airport} during the climb", the
    /// VCOA's limit in miles (<see cref="VcoaLimitMiles"/>, <see cref="FormatMiles"/>) and the airport as the refusals name it; null
    /// when the runway publishes no VCOA with minimums.
    /// </summary>
    internal static string? VcoaRemainWithin(AircraftState aircraft, string runway) =>
        (VcoaLimit(aircraft, runway) is { } limit) ? RemainWithinText(FormatMiles(limit.Miles), limit.Airport) : null;

    /// <summary>
    /// The VCOA's limit in miles (<see cref="VcoaLimitMiles"/>) and the airport as the refusals name it, which the clearance's limit
    /// and the readback read; null when the runway publishes no VCOA with minimums.
    /// </summary>
    internal static (double Miles, string Airport)? VcoaLimit(AircraftState aircraft, string runway)
    {
        var request = OdpRequest.From(aircraft);
        return (PublishedVcoa(request, runway, out _) is { } published)
            ? (VcoaLimitMiles(published.Vcoa, published.Minimums), request.Airport)
            : null;
    }

    /// <summary>
    /// The VCOA's distance limit from the airport, NM, that the fit, the orbit and the steering hold to: the published remain-within
    /// (<see cref="OdpVcoaEntry.RemainWithinNm"/>), else 0.869 x the published visibility (<see cref="VcoaOrbitFit.RemainWithinNm"/>).
    /// </summary>
    internal static double VcoaLimitNm(OdpVcoaEntry vcoa, OdpVcoaMinimumsEntry minimums) =>
        vcoa.RemainWithinNm ?? VcoaOrbitFit.RemainWithinNm(minimums.VisibilitySm);

    /// <summary>
    /// The VCOA's distance limit as the clearance and the refusals state it, in miles: the published remain-within, else the
    /// published visibility in statute miles.
    /// </summary>
    internal static double VcoaLimitMiles(OdpVcoaEntry vcoa, OdpVcoaMinimumsEntry minimums) => vcoa.RemainWithinNm ?? minimums.VisibilitySm;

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
    /// The route of the runway's VCOA, the climb in visual conditions over the airport: a <see cref="ProcedureLegType.ClimbOverAirport"/>
    /// leg at the airport reference point (its orbit's turn by <see cref="VcoaClimbSteering.OrbitTurn"/>, its radius by
    /// <see cref="VcoaClimbSteering.OrbitRadiusNm"/>), then the VCOA's own legs at their altitudes for the filed route (the MEA rule), the
    /// last joining the route ahead when the VCOA ends on course. A VCOA that crosses a navaid or fix off the field
    /// (<see cref="VcoaCrossingFor"/>) crosses it between the two (<see cref="VcoaCrossingLeg"/>), and it leads the targets. As targets
    /// the legs' fixes, then the filed route ahead. Null, with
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
            Log.TheRunwayVCOAAtIsNot(aircraft.Callsign, runway, request.Airport, why);
            return null;
        }

        double? runwayMagnetic = RunwayMagneticHeading(aircraft, request.Airport, runway);
        VcoaCrossing? crossing = VcoaCrossingFor(vcoa.Vcoa, vcoa.Arp);
        List<ProcedureLeg> vcoaLegs = ProcedureLegsFor(vcoa.Path, runwayMagnetic, request.Airport, null);
        List<NavigationTarget> targets = VcoaTargets(aircraft, vcoa.Path, runwayMagnetic, crossing);
        var sides = new VcoaSides(
            requestedTurn,
            RunwayTrueHeading(aircraft, request.Airport, runway),
            crossing?.Position ?? FirstFix(vcoaLegs, targets)
        );
        List<ProcedureLeg> legs = VcoaLegs(aircraft, vcoa, sides, vcoaLegs, crossing);
        LogVcoaRoute(aircraft, legs, targets);
        List<string>? warnings = (FlownMvaClimb(vcoa.Path) is { } mvaClimb) ? [MvaNotice(aircraft, mvaClimb)] : null;
        return new DepartureRouteResult(targets, null, ProcedureLegs: legs, Warnings: warnings);
    }

    /// <summary>
    /// The VCOA's targets: its legs' fixes, then the filed route ahead, those near the departure airport stripped; the fix the
    /// VCOA crosses (<paramref name="crossing"/>) first when it crosses one off the field.
    /// </summary>
    private static List<NavigationTarget> VcoaTargets(AircraftState aircraft, OdpPath path, double? runwayMagnetic, VcoaCrossing? crossing)
    {
        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(BuildCifpLegs(path, runwayMagnetic));
        targets.AddRange(RouteAheadTargets(aircraft, (targets.Count > 0) ? targets[^1].Name : null));
        DepartureClearanceHandler.StripNearDepartureTargets(targets, aircraft.FlightPlan.Departure);
        if ((crossing is not null) && ((targets.Count == 0) || (targets[0].Name != crossing.Ident)))
        {
            targets.Insert(0, new NavigationTarget { Name = crossing.Ident, Position = crossing.Position });
        }

        return targets;
    }

    /// <summary>The first position the route flies to after the climb: the first of the VCOA's legs with a fix, else the first target.</summary>
    private static LatLon? FirstFix(List<ProcedureLeg> vcoaLegs, List<NavigationTarget> targets) =>
        vcoaLegs.Select(l => l.FixPosition).FirstOrDefault(p => p is not null) ?? targets.FirstOrDefault()?.Position;

    /// <summary>
    /// The VCOA's legs: the climb over the airport, the crossing of the fix it crosses off the field (<see cref="VcoaCrossingLeg"/>),
    /// then its own legs; the last of the first two joins the route ahead when the VCOA has no legs of its own and ends on course.
    /// </summary>
    private static List<ProcedureLeg> VcoaLegs(
        AircraftState aircraft,
        VcoaInputs vcoa,
        VcoaSides sides,
        List<ProcedureLeg> vcoaLegs,
        VcoaCrossing? crossing
    )
    {
        List<ProcedureLeg> legs = [ClimbOverAirportLeg(aircraft, vcoa, sides, crossing is not null)];
        if (crossing is not null)
        {
            legs.Add(VcoaCrossingLeg(vcoa.AltitudeFt, crossing));
        }

        if (vcoaLegs.Count == 0)
        {
            legs[^1] = WithOnCourse(legs[^1], null, vcoa.Path.OnCourse);
        }

        legs.AddRange(vcoaLegs);
        return legs;
    }

    /// <summary>The built VCOA at Debug: its leg count, the orbit's turn and radius, and the targets.</summary>
    private static void LogVcoaRoute(AircraftState aircraft, List<ProcedureLeg> legs, List<NavigationTarget> targets)
    {
        if (!Log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        Log.VCOALegsOrbitOfNmTargets(
            aircraft.Callsign,
            legs.Count,
            legs[0].Turn,
            legs[0].OrbitRadiusNm,
            string.Join(' ', targets.Select(t => t.Name))
        );
    }

    /// <summary>
    /// The position of the navaid or fix a VCOA crosses: its ident when it resolves, else the FRD
    /// <c>{navaid}{radial:000}{dme:000}</c> as <see cref="ResolveLegFix"/> builds it; null when neither resolves.
    /// </summary>
    internal static LatLon? OverFixPosition(OdpVcoaOverEntry over)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (string.IsNullOrWhiteSpace(over.Ident))
        {
            return null;
        }

        if (navDb.ResolveFixOrFrd(over.Ident) is { } pos)
        {
            return new LatLon(pos.Lat, pos.Lon);
        }

        bool frd = over is { Navaid: not null, Radial: not null, Dme: not null };
        return (frd && (navDb.ResolveFixOrFrd($"{over.Navaid}{over.Radial:000}{over.Dme:000}") is { } at)) ? new LatLon(at.Lat, at.Lon) : null;
    }

    /// <summary>
    /// The fix the VCOA crosses after its climb over the airport, on its published course after the fix, else the course its
    /// crossing direction names; null when it names no navaid or fix, the fix is not found, it lies within
    /// <see cref="VcoaClimbSteering.CrossingRadiusNm"/> of the airport (the climb over the airport crosses it), or no course is known.
    /// </summary>
    internal static VcoaCrossing? VcoaCrossingFor(OdpVcoaEntry vcoa, LatLon arp)
    {
        if ((vcoa.Over is not { Ident: { } ident } over) || (OverFixPosition(over) is not { } position))
        {
            return null;
        }

        if (GeoMath.DistanceNm(arp, position) < VcoaClimbSteering.CrossingRadiusNm)
        {
            return null;
        }

        return ((over.Course ?? OdpGroupSelector.DirectionBearing(vcoa.CrossDirection)) is { } course)
            ? new VcoaCrossing(ident, position, course)
            : null;
    }

    /// <summary>
    /// The refusal of the fix the VCOA crosses: one not found in the navigation data, else one off the field with no published
    /// course after it and no crossing direction; null when the VCOA names no navaid or fix.
    /// </summary>
    internal static string? RefuseVcoaCrossing(string airport, OdpVcoaEntry vcoa, OdpPlace place)
    {
        if (vcoa.Over is not { Ident: { } ident } over)
        {
            return null;
        }

        if (OverFixPosition(over) is not { } position)
        {
            return $"The runway {place.Runway} VCOA at {place.Airport} crosses {ident}, which YAAT cannot find in its navigation data";
        }

        bool offField =
            (NavigationDatabase.Instance.GetAirportPosition(airport) is { } arp)
            && (GeoMath.DistanceNm(new LatLon(arp.Lat, arp.Lon), position) >= VcoaClimbSteering.CrossingRadiusNm);
        bool noDirection = (over.Course is null) && (OdpGroupSelector.DirectionBearing(vcoa.CrossDirection) is null);
        return (offField && noDirection)
            ? $"The runway {place.Runway} VCOA at {place.Airport} needs a crossing of {ident} in no published direction, which YAAT does not fly yet"
            : null;
    }

    /// <summary>
    /// The crossing of the fix the VCOA crosses: direct to it, at or above the VCOA altitude, crossed on
    /// <see cref="ProcedureLeg.CrossingCourseMagnetic"/>.
    /// </summary>
    private static ProcedureLeg VcoaCrossingLeg(int altitudeFt, VcoaCrossing crossing) =>
        new()
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = crossing.Ident,
            FixPosition = crossing.Position,
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, altitudeFt),
            CrossingCourseMagnetic = crossing.CourseMagnetic,
        };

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

        if (VcoaPath(request, clause, vcoa) is not { } path)
        {
            why = "no branch of the VCOA serves the filed route";
            return null;
        }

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
        OdpPath flown = resolved with { SpeedLimits = legLimits, Conditional = ConditionalClimb(clause, vcoa) };
        return new VcoaInputs(vcoa, minimums, altitudeFt, request.Airport, position, flown, climbLimit);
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
    /// its orbit's turn and radius, and the published crossing course (magnetic) when the VCOA gives a crossing direction and crosses
    /// no fix off the field (<paramref name="crossesFix"/>: the direction then belongs to the fix's crossing).
    /// </summary>
    private static ProcedureLeg ClimbOverAirportLeg(AircraftState aircraft, VcoaInputs vcoa, VcoaSides sides, bool crossesFix)
    {
        double? crossingMagnetic = crossesFix ? null : OdpGroupSelector.DirectionBearing(vcoa.Vcoa.CrossDirection);
        double? crossingTrue = (crossingMagnetic is { } c) ? new MagneticHeading(c).ToTrue(aircraft.Declination).Degrees : null;
        double? onCourseTrue = (sides.Next is { } next) ? GeoMath.BearingTo(vcoa.Arp, next) : null;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double remainWithinNm = VcoaLimitNm(vcoa.Vcoa, vcoa.Minimums);
        return new ProcedureLeg
        {
            Type = ProcedureLegType.ClimbOverAirport,
            FixPosition = vcoa.Arp,
            TargetAltitudeFt = vcoa.AltitudeFt,
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, vcoa.AltitudeFt),
            Turn = VcoaClimbSteering.OrbitTurn(sides.Requested, crossingTrue, sides.RunwayTrue, onCourseTrue),
            OrbitRadiusNm = VcoaClimbSteering.OrbitRadiusNm(aircraft.AircraftType, category, vcoa.AltitudeFt, remainWithinNm),
            RemainWithinNm = remainWithinNm,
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
}

internal static partial class OdpRouteResolverVcoaLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Callsign}: the runway {Runway} VCOA at {Airport} is not built: {Why}")]
    internal static partial void TheRunwayVCOAAtIsNot(this ILogger logger, string callsign, string runway, string airport, string why);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} VCOA: {Legs} legs, {Turn} orbit of {Radius:F2}nm, targets {Targets}")]
    internal static partial void VCOALegsOrbitOfNmTargets(
        this ILogger logger,
        string callsign,
        int legs,
        TurnDirection? turn,
        double? radius,
        string targets
    );
}
