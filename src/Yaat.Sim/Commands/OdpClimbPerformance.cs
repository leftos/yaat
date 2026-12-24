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
        Log.ODPPredictedAtFtAtCrossed(request.Callsign, type, predicted, leg.FixName, crossing);

        return ((predicted is { } at) && (at < crossing)) ? Unable(leg.FixName ?? "", crossing, place) : null;
    }

    private const double DerCrossingHeightFt = 35;

    /// <summary>
    /// Refused when the type's still-air climb on the heading the controller gave outside the clause's ranges
    /// (<paramref name="climb"/>, <see cref="OdpRouteResolver.HeadingClimbPath"/>) falls below the climb gradient that covers it
    /// (<see cref="MeetsGradient"/>); null when it meets it, or the climb or the runway is not predictable.
    /// </summary>
    internal static string? RefuseHeadingGradient(
        OdpRequest request,
        OdpDeparture odp,
        OdpRouteResolver.OdpPlace place,
        OdpPath climb,
        OdpClimbGradient gradient
    )
    {
        if ((odp.InitialHeading is not { } heading) || (OdpPredictionStart.At(place.Airport, odp.Runway, request.DeclinationDeg) is not { } start))
        {
            return null;
        }

        int degrees = OdpRouteResolver.HeadingDegrees(heading);
        string unable =
            $"Unable heading {degrees:000}, we can't make {gradient.FtPerNm} feet per mile to {gradient.ToFt:N0} "
            + $"on the runway {place.Runway} obstacle departure at {place.Airport}";
        return RefuseGradient(request, ClimbLegs(climb, start, place.Airport), start, gradient, unable);
    }

    /// <summary>
    /// Refused when the type's still-air climb on a course of flight outside every group of a legs clause (<paramref name="climb"/>,
    /// <see cref="OdpRouteResolver.CourseClimbPath"/>) falls below the climb gradient that opens it (<see cref="MeetsGradient"/>);
    /// null when it meets it, or the climb or the runway is not predictable.
    /// </summary>
    internal static string? RefuseCourseGradient(
        OdpRequest request,
        OdpDeparture odp,
        OdpRouteResolver.OdpPlace place,
        OdpPath climb,
        OdpClimbGradient gradient
    )
    {
        if (OdpPredictionStart.At(place.Airport, odp.Runway, request.DeclinationDeg) is not { } start)
        {
            return null;
        }

        string unable =
            $"Unable {gradient.FtPerNm} feet per mile to {gradient.ToFt:N0} on the runway {place.Runway} obstacle departure at {place.Airport}";
        return RefuseGradient(request, ClimbLegs(climb, start, place.Airport), start, gradient, unable);
    }

    /// <summary>
    /// Refused for the first climb gradient that applies to every departure on the clause (<see cref="OdpGradientKind.All"/>) the
    /// type's still-air climb falls below: on the heading the controller gave a clause that climbs on a range of headings, else
    /// along the path's predicted legs. A noise abatement gradient is never judged. Null when every one is met or not predictable.
    /// </summary>
    internal static string? RefuseAllGradients(
        OdpRequest request,
        OdpProcedure clause,
        OdpDeparture odp,
        OdpRouteResolver.OdpPlace place,
        OdpPath path
    )
    {
        if (OdpPredictionStart.At(place.Airport, odp.Runway, request.DeclinationDeg) is not { } start)
        {
            return null;
        }

        // The heading the controller gave a range clause, climbed to the gradient's altitude, else the path's predicted legs.
        List<ProcedureLeg> Legs(int toFt) =>
            ((clause.HeadingRange is not null) && (odp.InitialHeading is not null))
                ? ClimbLegs(OdpRouteResolver.HeadingClimbPath(clause, path, odp, toFt), start, place.Airport)
                : PredictedLegs(clause, path, odp, start, place.Airport);

        foreach (OdpClimbGradient gradient in OdpClimbGradient.From(clause.Notes))
        {
            if (gradient.Kind == OdpGradientKind.NoiseAbatement)
            {
                LogNoiseAbatement(request, gradient);
                continue;
            }

            string unable =
                $"Unable {gradient.FtPerNm} feet per mile to {gradient.ToFt:N0} on the runway {place.Runway} obstacle departure at {place.Airport}";
            string? refusal = (gradient.Kind == OdpGradientKind.All) ? RefuseGradient(request, Legs(gradient.ToFt), start, gradient, unable) : null;
            if (refusal is not null)
            {
                return refusal;
            }
        }

        return null;
    }

    private static void LogNoiseAbatement(OdpRequest request, OdpClimbGradient gradient) =>
        Log.OdpClimbGradientVerdictFor(request.Callsign, gradient.FtPerNm, gradient.ToFt);

    /// <summary>The procedure legs of a heading climb path, the runway's magnetic heading taken at the DER.</summary>
    internal static List<ProcedureLeg> ClimbLegs(OdpPath climb, OdpPredictionStart start, string airport)
    {
        double runwayMagnetic = new TrueHeading(start.RunwayTrueDeg).ToMagnetic(start.DeclinationDeg).Degrees;
        return OdpRouteResolver.ProcedureLegsFor(climb, runwayMagnetic, airport, null);
    }

    /// <summary><paramref name="unable"/> when the type's still-air climb along the legs falls below the gradient's line; else null.</summary>
    private static string? RefuseGradient(
        OdpRequest request,
        IReadOnlyList<ProcedureLeg> legs,
        OdpPredictionStart start,
        OdpClimbGradient gradient,
        string unable
    )
    {
        string type = AircraftState.NormalizedBaseType(request.AircraftType);
        List<OdpClimbSample> samples = OdpClimbPredictor.AltitudeAlongTrack(legs, start, type, AircraftCategorization.Categorize(type));
        bool? meets = MeetsGradient(samples, start.DerElevationFt, gradient);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.OdpClimbGradientVerdict(
                request.Callsign,
                type,
                (meets is null) ? "not predictable against" : ((meets == true) ? "meets" : "falls below"),
                gradient.FtPerNm,
                gradient.ToFt
            );
        }

        return (meets == false) ? unable : null;
    }

    /// <summary>
    /// The gradient's line at <paramref name="distanceNm"/> flown from the DER: the DER elevation plus 35 ft plus the gradient times
    /// the distance, no higher than the gradient's altitude.
    /// </summary>
    internal static double GradientLineFt(double derElevationFt, OdpClimbGradient gradient, double distanceNm) =>
        Math.Min(derElevationFt + DerCrossingHeightFt + (gradient.FtPerNm * distanceNm), gradient.ToFt);

    /// <summary>
    /// Whether the climb meets the gradient: false at the first sample below its line (<see cref="GradientLineFt"/>), true at the
    /// first that reaches the gradient's altitude, null when the climb ends first (not predictable). No margin: a sample on the line
    /// meets it.
    /// </summary>
    internal static bool? MeetsGradient(IReadOnlyList<OdpClimbSample> samples, double derElevationFt, OdpClimbGradient gradient)
    {
        foreach (OdpClimbSample sample in samples)
        {
            double line = GradientLineFt(derElevationFt, gradient, sample.DistanceNm);
            if (sample.AltitudeFt < line)
            {
                return false;
            }

            if (sample.AltitudeFt >= gradient.ToFt)
            {
                return true;
            }
        }

        return null;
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

internal static partial class OdpClimbPerformanceLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign} ODP: {Type} predicted at {Predicted:F0} ft at {Fix}, crossed at or above {Crossing}"
    )]
    internal static partial void ODPPredictedAtFtAtCrossed(
        this ILogger logger,
        string callsign,
        string type,
        double? predicted,
        string? fix,
        int crossing
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP: {FtPerNm} ft/NM to {To} is for noise abatement, not judged")]
    internal static partial void OdpClimbGradientVerdictFor(this ILogger logger, string callsign, int ftPerNm, int to);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP: {Type} {Verdict} {FtPerNm} ft/NM to {To}")]
    internal static partial void OdpClimbGradientVerdict(this ILogger logger, string callsign, string type, string verdict, int ftPerNm, int to);
}
