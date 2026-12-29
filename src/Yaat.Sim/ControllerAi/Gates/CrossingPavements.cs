using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// One end of another runway whose traffic crosses the path of a departure from the runway in use. Distances are in feet from where the
/// <see cref="RunwayInfo"/> starts at the end used, as <see cref="GateTraffic.AlongFt"/> measures. Where the navdata starts a runway with a
/// displaced threshold at that threshold, as Oakland's 33, that is the landing threshold and not the end of the pavement.
/// </summary>
/// <param name="Runway">The other runway, oriented to the end its traffic lands on or departs from.</param>
/// <param name="AlongOwnFt">Where the centrelines cross, along the runway in use.</param>
/// <param name="AlongOtherFt">Where they cross, along <paramref name="Runway"/>; negative before its start.</param>
/// <param name="OtherHalfWidthFt">Half the other runway's width, measured along the runway in use.</param>
/// <param name="OwnHalfWidthFt">Half the width of the runway in use, measured along the other.</param>
internal sealed record CrossingPavement(RunwayInfo Runway, double AlongOwnFt, double AlongOtherFt, double OtherHalfWidthFt, double OwnHalfWidthFt)
{
    /// <summary>
    /// Whether an aircraft landing on this end crosses the path: on its last mile of final, on the pavement, or in the mile past its end,
    /// which it reaches by going around.
    /// </summary>
    public bool LandingCrosses => AlongOtherFt <= Runway.PavementLengthFt + CrossingPavements.LimitFt;

    /// <summary>Whether an aircraft departing from this end crosses the path: anywhere from the start of its roll on.</summary>
    public bool DepartingCrosses => AlongOtherFt >= 0;
}

/// <summary>
/// Which runways cross the path of a departure (7110.65 3-9-8, 3-9-9, 3-10-4). Straight-out paths that cross beyond the pavements count when
/// they do so 1 NM or less past either runway's departure end (3-9-9.b), however far past the other's. A final approach counts for its
/// last mile, however far that is past the departure's own end: 3-10-4.a sets no limit.
/// </summary>
internal static class CrossingPavements
{
    /// <summary>How far past a departure end, or before a landing runway's start, a crossing counts.</summary>
    internal const double LimitFt = RunwayDepartureSeparation.ProjectedConvergingRunwayLimitNm * GeoMath.FeetPerNm;

    /// <summary>
    /// The runway ends whose traffic crosses the path of a departure from the runway in use, ordered by designator. The path runs straight out
    /// from where <see cref="GateInputs.Runway"/> starts, so for a roll that starts farther down the caller drops the crossings behind it.
    /// </summary>
    /// <param name="inputs">The runway in use and the airport's runways.</param>
    /// <returns>The crossings.</returns>
    public static IReadOnlyList<CrossingPavement> Of(GateInputs inputs) =>
        [
            .. inputs
                .AirportRunways.Where(other => !GateTraffic.IsSamePavement(other, inputs.Runway))
                .SelectMany(other => new[] { other.ForApproach(other.Id.End1), other.ForApproach(other.Id.End2) })
                .DistinctBy(end => end.Designator, StringComparer.Ordinal)
                .OrderBy(end => end.Designator, StringComparer.Ordinal)
                .Select(end => CrossingWith(end, inputs.Runway))
                .OfType<CrossingPavement>(),
        ];

    private static CrossingPavement? CrossingWith(RunwayInfo other, RunwayInfo own)
    {
        // Neither path can reach the crossing later than this once the other is inside its limit.
        double reachFt = own.PavementLengthFt + other.PavementLengthFt + (2 * LimitFt) + StartsApartFt(own, other);
        (LatLon Point, double T, double U)? crossing = GeoMath.SegmentsIntersect(
            GateTraffic.PointAlong(own, 0),
            GateTraffic.PointAlong(own, reachFt),
            GateTraffic.PointAlong(other, -LimitFt),
            GateTraffic.PointAlong(other, reachFt)
        );
        if (crossing is not { } at)
        {
            return null;
        }

        double alongOwnFt = GateTraffic.AlongFt(at.Point, own);
        double alongOtherFt = GateTraffic.AlongFt(at.Point, other);
        bool nearOwnEnd = alongOwnFt <= own.PavementLengthFt + LimitFt;
        bool nearOtherEnd = alongOtherFt <= other.PavementLengthFt + LimitFt;
        if (!nearOwnEnd && !nearOtherEnd)
        {
            return null;
        }

        double sine = Math.Sin(own.TrueHeading.AbsAngleTo(other.TrueHeading) * Math.PI / 180);
        return new CrossingPavement(other, alongOwnFt, alongOtherFt, other.WidthFt / 2 / sine, own.WidthFt / 2 / sine);
    }

    private static double StartsApartFt(RunwayInfo own, RunwayInfo other) =>
        GeoMath.DistanceNm(GateTraffic.PointAlong(own, 0), GateTraffic.PointAlong(other, 0)) * GeoMath.FeetPerNm;
}
