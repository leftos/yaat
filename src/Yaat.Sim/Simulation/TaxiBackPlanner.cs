using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>The way off the runway, and from there back to its beginning or to a stand, for a pilot who gave up his takeoff.</summary>
/// <param name="Exit">The exit ahead he leaves by, named by side and taxiway.</param>
/// <param name="ExitPath">The nodes of that exit, from where it leaves the runway's centreline to its holding position.</param>
/// <param name="Route">
/// The taxi route from that exit's holding position: to a bar at the beginning of his runway (<see cref="TaxiBackPlanner.Plan"/>) or to a
/// stand, its destination parking (<see cref="TaxiBackPlanner.PlanToStand"/>).
/// </param>
public sealed record TaxiBackPlan(ExitPreference Exit, IReadOnlyList<GroundNode> ExitPath, TaxiRoute Route);

/// <summary>
/// Plans how a pilot who gave up his takeoff gets back to his departure bar, or to a parking stand: off by the first exit ahead he can use,
/// never cleared again from where he stands.
/// </summary>
public static class TaxiBackPlanner
{
    /// <summary>A bar across the runway from his own lies a little further down than it, and still counts as the beginning.</summary>
    private const double BeginningSlackFt = 100;

    /// <summary>The exit search's own line for an exit that turns back: a square turn-off measures a fraction either side of 90 degrees.</summary>
    private const double BackExitDeg = 100;

    /// <summary>
    /// The plan for <paramref name="aircraft"/> as it stands now. It only reads the aircraft, and the same state gives the same plan.
    /// </summary>
    /// <param name="aircraft">The pilot, stopped on the runway after giving up his takeoff.</param>
    /// <param name="layout">The ground layout of the airport he is on.</param>
    /// <param name="occupiedBars">The holding positions other aircraft stand at.</param>
    /// <returns>
    /// Null without a record of a rejected takeoff, without its runway in the layout, without an assigned runway on the aircraft's phases
    /// (<see cref="PhaseList.AssignedRunway"/>, which the exit search runs from), or when no forward exit he fits leads back to the beginning
    /// without crossing or running along that runway.
    /// </returns>
    public static TaxiBackPlan? Plan(AircraftState aircraft, AirportGroundLayout layout, IReadOnlySet<int> occupiedBars) =>
        RejectedRunway.Find(aircraft, layout) is { } own ? BestExit(own, occupiedBars, bar => RouteBack(own, bar)) : null;

    /// <summary>
    /// The plan that ends at a stand: off by the first forward exit he can take from whose bar the route to the nearest free stand
    /// (<see cref="ArrivalParkingPicker.Nearest"/>) neither crosses his runway nor runs along it. It only reads, and the same state gives
    /// the same plan.
    /// </summary>
    /// <param name="aircraft">The pilot, stopped on the runway after giving up his takeoff.</param>
    /// <param name="layout">The ground layout of the airport he is on.</param>
    /// <param name="occupiedBars">The holding positions other aircraft stand at.</param>
    /// <param name="others">Every aircraft in the world; the pilot himself is skipped.</param>
    /// <param name="sidecars">Supplies the airport's <c>nonGateParking</c> and <c>gaOperators</c>.</param>
    /// <returns>
    /// Null without a record of a rejected takeoff, without its runway in the layout, without an assigned runway on the aircraft's phases,
    /// or when no forward exit he fits leads to a free stand that way.
    /// </returns>
    public static TaxiBackPlan? PlanToStand(
        AircraftState aircraft,
        AirportGroundLayout layout,
        IReadOnlySet<int> occupiedBars,
        IReadOnlyList<AircraftState> others,
        AirportSidecarCatalog sidecars
    ) =>
        RejectedRunway.Find(aircraft, layout) is { } own
            ? BestExit(own, occupiedBars, bar => RouteToStand(own, ArrivalParkingPicker.Nearest(aircraft, layout, bar, others, sidecars)))
            : null;

    /// <summary>
    /// The better of the two sides' first exits from whose bar <paramref name="routeFrom"/> gives a route; null when neither has one.
    /// </summary>
    private static TaxiBackPlan? BestExit(RejectedRunway own, IReadOnlySet<int> occupiedBars, Func<GroundNode, TaxiRoute?> routeFrom)
    {
        var passedBy = new HashSet<int>(occupiedBars);
        Candidate? best = null;
        foreach (ExitSide side in (ReadOnlySpan<ExitSide>)[ExitSide.Left, ExitSide.Right])
        {
            if ((FirstUsableExit(own, side, passedBy, routeFrom) is { } candidate) && ((best is null) || candidate.IsBetterThan(best)))
            {
                best = candidate;
            }
        }

        return best?.Plan;
    }

    /// <summary>
    /// Whether <paramref name="route"/> takes <paramref name="aircraft"/> back to the beginning of the runway he gave up his takeoff on: a taxi
    /// to that runway may also end at a bar further down it.
    /// </summary>
    internal static bool LeadsBack(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route) =>
        (RejectedRunway.Find(aircraft, layout) is { } own)
        && (DestinationBar(route) is { TargetName: { } target } bar)
        && RunwayIdentifier.Parse(target).Overlaps(own.Runway.Id)
        && IsAtTheBeginning(own, bar.NodeId);

    /// <summary>The bar of the runway the route takes the aircraft to, wherever it stands: a later hold short is appended after it.</summary>
    internal static HoldShortPoint? DestinationBar(TaxiRoute route) =>
        route.HoldShortPoints.FindLast(point => point.Reason == HoldShortReason.DestinationRunway);

    /// <summary>
    /// The first exit the runway exit's own search finds ahead, preferring <paramref name="side"/>, from whose bar
    /// <paramref name="routeFrom"/> gives a route; each one that does not is added to <paramref name="passedBy"/> and the search asked again.
    /// </summary>
    private static Candidate? FirstUsableExit(RejectedRunway own, ExitSide side, HashSet<int> passedBy, Func<GroundNode, TaxiRoute?> routeFrom)
    {
        AircraftState aircraft = own.Aircraft;
        if (RunwayExitPhase.ExitAheadSearchFor(aircraft, own.Layout, own.Runway.TrueHeading, side) is not { } assigned)
        {
            return null;
        }

        // Judging reach, or the search returns exits behind a stopped aircraft.
        RunwayExitPhase.ExitAheadSearch search = assigned with
        {
            RunwayId = own.Designator,
            JudgeReach = true,
        };
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, own.Layout);
        for (int i = 0; i < own.Bars.Count; i++)
        {
            var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (RunwayExitPhase.FindExitAhead(ctx, search, passedBy, refused) is not { Found: var exit })
            {
                break;
            }

            if (CanTake(own, exit) && (routeFrom(exit.HoldShort) is { } route))
            {
                double aheadNm = GeoMath.AlongTrackDistanceNm(exit.Path[0].Position, aircraft.Position, own.Runway.TrueHeading);
                var preference = new ExitPreference { Side = exit.Side, Taxiway = exit.Taxiway };
                return new Candidate(new TaxiBackPlan(preference, exit.Path, route), exit.WalkCenterline.Id, aheadNm);
            }

            passedBy.Add(exit.HoldShort.Id);
        }

        return null;
    }

    /// <summary>
    /// Whether he can turn off here: forward, and with room past the bar for his whole length. The search offers an exit that turns back or is
    /// too short when it has nothing else on a side.
    /// </summary>
    private static bool CanTake(RejectedRunway own, AirportGroundLayout.CenterlineExitResult exit) =>
        (exit.ExitAngle <= BackExitDeg) && !RunwayTailClearance.IsTooShortForAutomaticExit(exit, own.Aircraft);

    /// <summary>The route from an exit's bar to a bar at the beginning that neither crosses his runway nor runs along it; null when none.</summary>
    private static TaxiRoute? RouteBack(RejectedRunway own, GroundNode exitBar)
    {
        AircraftCategory category = AircraftCategorization.Categorize(own.Aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType(own.Aircraft.AircraftType, category);
        if (TaxiPathfinder.FindRunwayRoute(own.Layout, exitBar, own.Designator, category, wake) is not { } route)
        {
            return null;
        }

        return EndsAtTheBeginning(own, route, exitBar) && !TouchesOwnRunway(own, route) ? route : null;
    }

    /// <summary>The route to the <paramref name="nearest"/> stand when it neither crosses his runway nor runs along it; else null.</summary>
    private static TaxiRoute? RouteToStand(RejectedRunway own, NearestStand? nearest) =>
        (nearest is { Route: var route }) && !TouchesOwnRunway(own, route) ? route : null;

    private static bool EndsAtTheBeginning(RejectedRunway own, TaxiRoute route, GroundNode start)
    {
        int endNodeId = route.Segments.Count > 0 ? route.Segments[^1].ToNodeId : start.Id;
        return (route.HoldShortPoints is [.., { Reason: HoldShortReason.DestinationRunway } last])
            && (last.NodeId == endNodeId)
            && IsAtTheBeginning(own, endNodeId);
    }

    private static bool IsAtTheBeginning(RejectedRunway own, int barNodeId) =>
        GateTraffic.AlongFt(own.Layout.Nodes[barNodeId].Position, own.Runway) <= own.BeginningEndsFt;

    private static bool TouchesOwnRunway(RejectedRunway own, TaxiRoute route) =>
        route.Segments.Exists(segment => segment.Edge.Edge.IsRunwayCenterline && segment.Edge.Edge.MatchesRunway(own.Designator))
        || route.HoldShortPoints.Exists(bar =>
            (bar.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(bar.TargetName!).Overlaps(own.Runway.Id)
        );

    /// <summary>The runway the takeoff was given up on, as the record of it names it.</summary>
    /// <param name="Bars">Every holding position of that runway.</param>
    /// <param name="BeginningEndsFt">How far down the runway a bar may lie and still be at its beginning.</param>
    private sealed record RejectedRunway(
        AircraftState Aircraft,
        AirportGroundLayout Layout,
        string Designator,
        RunwayInfo Runway,
        List<GroundNode> Bars,
        double BeginningEndsFt
    )
    {
        public static RejectedRunway? Find(AircraftState aircraft, AirportGroundLayout layout)
        {
            if (
                (aircraft.Ground.RejectedTakeoff is not { } record)
                || (NavigationDatabase.Instance.GetRunway(layout.AirportId, record.Runway) is not { } runway)
            )
            {
                return null;
            }

            List<GroundNode> bars = layout.GetRunwayHoldShortNodes(record.Runway);
            if (bars.Count == 0)
            {
                return null;
            }

            // He may have come onto the runway by no holding position; its first one then marks the beginning.
            double ownBarFt =
                (record.DepartureBarNodeId is { } id) && layout.Nodes.TryGetValue(id, out GroundNode? own)
                    ? GateTraffic.AlongFt(own.Position, runway)
                    : bars.Min(bar => GateTraffic.AlongFt(bar.Position, runway));
            return new RejectedRunway(aircraft, layout, record.Runway, runway, bars, ownBarFt + BeginningSlackFt);
        }
    }

    /// <summary>A usable exit, with the centreline node of its crossing and how far ahead of him it leaves the runway.</summary>
    private sealed record Candidate(TaxiBackPlan Plan, int CrossingNodeId, double AheadNm)
    {
        /// <summary>The nearer exit; of two at one crossing the one with fewer runway crossings, then the shorter route.</summary>
        public bool IsBetterThan(Candidate other) =>
            CrossingNodeId != other.CrossingNodeId ? AheadNm < other.AheadNm
            : Crossings != other.Crossings ? Crossings < other.Crossings
            : Plan.Route.TotalDistanceNm < other.Plan.Route.TotalDistanceNm;

        private int Crossings => Plan.Route.HoldShortPoints.Count(bar => bar.Reason == HoldShortReason.RunwayCrossing);
    }
}
