using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// The refusal of an obstacle departure the type cannot climb: a crossing its still-air climb (<see cref="OdpClimbPredictor"/>)
/// reaches below the crossing's altitude, where no climb hold at the fix makes it up.
/// </summary>
internal static class OdpClimbPerformance
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpClimbPerformance");

    /// <summary>
    /// Refused when a climb hold at a crossing's fix is left above the type's ceiling (<see cref="RefuseHoldAboveCeiling"/>), else
    /// when the type is predicted to reach the first crossing floor below it (<see cref="RefusePredictedShort"/>). Null when the clause
    /// climbs on a heading the controller gives, or the runway is not in the navigation data.
    /// </summary>
    internal static string? RefuseCrossings(OdpRequest request, OdpProcedure clause, OdpDeparture odp, OdpRouteResolver.OdpPlace place, OdpPath path)
    {
        if ((clause.HeadingRange is not null) || (OdpPredictionStart.At(place.Airport, odp.Runway, request.DeclinationDeg) is not { } start))
        {
            return null;
        }

        List<ProcedureLeg> legs = PredictedLegs(clause, path, odp, start, place.Airport);
        string type = AircraftState.NormalizedBaseType(request.AircraftType);
        return RefuseHoldAboveCeiling(legs, path.Crossings, type, place) ?? RefusePredictedShort(request, legs, start, type, place);
    }

    /// <summary>
    /// Refused when a climb hold flown at a crossing's fix is left above the type's ceiling: the hold cannot make the crossing
    /// (AIM 5-2-9.e.6). Null when the type has no known ceiling, or no such hold.
    /// </summary>
    private static string? RefuseHoldAboveCeiling(
        List<ProcedureLeg> legs,
        IReadOnlyList<OdpResolvedCrossing> crossings,
        string type,
        OdpRouteResolver.OdpPlace place
    )
    {
        if (AircraftPerformance.Ceiling(type) is not { } ceiling)
        {
            return null;
        }

        ProcedureLeg? hold = legs.FirstOrDefault(l =>
            (l.Type == ProcedureLegType.HoldToAltitude)
            && (l.TargetAltitudeFt > ceiling)
            && crossings.Any(c => string.Equals(c.Fix, l.FixName, StringComparison.OrdinalIgnoreCase))
        );
        return (hold is { FixName: { } fix, TargetAltitudeFt: { } exit }) ? Unable(fix, (int)exit, place) : null;
    }

    /// <summary>
    /// Refused when the type is predicted to reach the first crossing floor (<see cref="ProcedureLeg.CrossingAtOrAboveFt"/>) below it;
    /// null when no leg has one, the climb is not predictable, or it reaches the floor.
    /// </summary>
    private static string? RefusePredictedShort(
        OdpRequest request,
        List<ProcedureLeg> legs,
        OdpPredictionStart start,
        string type,
        OdpRouteResolver.OdpPlace place
    )
    {
        if (legs.FirstOrDefault(l => l.CrossingAtOrAboveFt is not null) is not { CrossingAtOrAboveFt: { } crossing } leg)
        {
            return null;
        }

        double? predicted = OdpClimbPredictor.AltitudeAtCrossing(legs, start, type, AircraftCategorization.Categorize(type));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign} ODP: {Type} predicted at {Predicted:F0} ft at {Fix}, crossed at or above {Crossing}",
                request.Callsign,
                type,
                predicted,
                leg.FixName,
                crossing
            );
        }

        return ((predicted is { } at) && (at < crossing)) ? Unable(leg.FixName ?? "", crossing, place) : null;
    }

    private static string Unable(string fix, int altitudeFt, OdpRouteResolver.OdpPlace place) =>
        $"Unable to cross {fix} at or above {altitudeFt:N0} on the runway {place.Runway} obstacle departure at {place.Airport}";

    /// <summary>
    /// The procedure legs the clause's path flies (<see cref="OdpRouteResolver.FlownPath"/> with its speed limits), as the clearance
    /// builds them, the runway's magnetic heading taken at the DER.
    /// </summary>
    internal static List<ProcedureLeg> PredictedLegs(OdpProcedure clause, OdpPath path, OdpDeparture odp, OdpPredictionStart start, string airport)
    {
        OdpPath flown = OdpSpeedLimits.WithLimits(clause.Notes, OdpRouteResolver.FlownPath(clause, path, odp));
        double runwayMagnetic = new TrueHeading(start.RunwayTrueDeg).ToMagnetic(start.DeclinationDeg).Degrees;
        return OdpRouteResolver.ProcedureLegsFor(flown, runwayMagnetic, airport, OdpTurnRules.OpenTurn(clause, path, odp.Turn));
    }
}
