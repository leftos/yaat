using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>The speed cap and the acceleration a taxi takes on a segment before any hold ahead lowers it.</summary>
public sealed partial class TaxiingPhase
{
    /// <summary>
    /// The plain speed cap (kt) of <paramref name="aircraft"/> on the current segment of <paramref name="route"/> and the
    /// acceleration it publishes (null for the category's own). No cap near a hold, a pull-up or a spot is part of it.
    /// </summary>
    internal static (double CapKts, double? AccelKtsPerSec) SegmentPace(AircraftState aircraft, TaxiRoute route)
    {
        // A controller-commanded taxi speed replaces the category default outright (slower or
        // faster); it is mutually exclusive with expedite, so at most one branch is in effect.
        // Corner/arc/braking/conflict caps still win downstream via GroundNavigator's Math.Min chain.
        // A route expedite, or a CROSS … EXP for the next hold short ahead — the approach to a pre-cleared bar and the taxi between
        // the runways of a multi-runway CROSS EXP (7110.65 §3-7-2.j) — raises the cap and, with no commanded SPD, the acceleration,
        // published by the tick and cleared on exit (OnEnd).
        // The route-order scan for the next bar runs only when some crossing on the route carries an expedite.
        bool expedite =
            aircraft.Ground.IsExpeditingTaxi
            || (route.HoldShortPoints.Exists(static hs => hs.IsExpedited) && (route.NextHoldShortAhead()?.IsExpedited ?? false));
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        bool superOrHeavy = CategoryPerformance.IsSuperOrHeavy(aircraft.AircraftType, category);
        double? commandedKts = aircraft.Ground.CommandedTaxiSpeedKts;
        double capKts = CategoryPerformance.TaxiSpeedCap(category, commandedKts, expedite, superOrHeavy);

        // A spot line-up pulls up its lane onto the spot slowly; the spot-approach crawl still takes over.
        if ((route.SpotLineUpPullFromSegment is { } pullFrom) && (route.CurrentSegmentIndex >= pullFrom))
        {
            capKts = Math.Min(capKts, SpotLineUpPullSpeedKts);
        }

        return (capKts, CategoryPerformance.TaxiAccelOverride(category, commandedKts, expedite, superOrHeavy));
    }
}
