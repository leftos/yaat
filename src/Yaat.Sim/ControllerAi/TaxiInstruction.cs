using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>Where a taxi clearance goes: a runway or a parking stand, exactly one of them.</summary>
public readonly record struct TaxiDestination(string? Runway, string? Parking)
{
    /// <summary>The destination as a command names it: <c>30</c>, or <c>@29</c>.</summary>
    public string Token => Runway ?? $"@{Parking}";

    public static TaxiDestination ToRunway(string runway) => new(runway, null);

    public static TaxiDestination ToParking(string parking) => new(null, parking);
}

/// <summary>A route to put into words, and where it goes.</summary>
internal sealed record PlannedTaxi(TaxiRoute Route, TaxiDestination Destination);

/// <summary>Whose route is being put into words: the aircraft, on its layout, as the scope's position sees it.</summary>
internal sealed record TaxiWording(AiRuleScope Scope, AircraftState Aircraft, AirportGroundLayout Layout, PlannedTaxi Planned);

/// <summary>An explicit taxi clearance (<c>TAXI T U W 30</c>) and the route it resolves to.</summary>
internal sealed record ExplicitTaxi(string Canonical, TaxiRoute Resolved)
{
    /// <summary>The taxiways it names, in order; empty when it names the destination alone.</summary>
    public required IReadOnlyList<string> Taxiways { get; init; }

    /// <summary>The taxiway it holds short of on the way; null for none.</summary>
    public required string? HoldShortOf { get; init; }
}

/// <summary>
/// The taxi clearances AI Ground issues, each with the exact route it gives: resolved as the dispatcher resolves the command, with
/// nothing installed on the aircraft.
/// </summary>
internal static class TaxiInstruction
{
    /// <summary>
    /// The taxiway the aircraft sits on is named when the next taxiway of its route starts at least this far along it, feet.
    /// </summary>
    public const double NameCurrentTaxiwayMinFt = 750.0;

    /// <summary>How a taxi command of an AI position reaches the ground handler: scripted, its result heard by no controller.</summary>
    public static GroundCommandHandler.TaxiDispatch DispatchOf(AiRuleScope scope) => DispatchOf(scope.Tick.Scenario, scope.Tick.World);

    /// <summary><see cref="DispatchOf(AiRuleScope)"/> for a caller outside a rule's tick.</summary>
    public static GroundCommandHandler.TaxiDispatch DispatchOf(SimScenarioState scenario, SimulationWorld world) =>
        new(
            scenario.AutoCrossRunwayMode,
            scenario.ActiveRunways,
            IsScenarioScripted: true,
            ResultReachesController: false,
            () => world.GetSnapshot(),
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        )
        {
            ClearsHeldCrossing = false,
        };

    /// <summary>
    /// The router's own route to <paramref name="to"/> from where the aircraft stands, a route to put into words (<see cref="For"/>)
    /// and never one to issue; null when it finds none.
    /// </summary>
    public static TaxiRoute? PreviewAuto(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiDestination to) =>
        GroundCommandHandler.ResolveTaxiAutoRoute(
            aircraft,
            new TaxiAutoCommand(to.Runway, to.Parking, null, Expedite: false),
            layout,
            DispatchOf(scope)
        );

    /// <summary>
    /// The <c>TAXI</c> naming <paramref name="taxiways"/> and then where it goes, <c>TAXI T U W 30</c>, and the taxiway it holds short of
    /// when there is one: <c>TAXI B Z C @41-12 HS Z2</c>.
    /// </summary>
    public static string CanonicalOf(IReadOnlyList<string> taxiways, TaxiDestination to, string? holdShortOf) =>
        string.Join(' ', ["TAXI", .. taxiways, to.Token, .. (holdShortOf is null) ? Array.Empty<string>() : ["HS", holdShortOf]]);

    /// <summary>
    /// The <c>TAXI</c> that names the taxiways of <paramref name="planned"/>, and the route it resolves to. To a runway, a last
    /// taxiway that is a numbered variant of the one before it is left out first (the connector onto the approach end, 7110.65
    /// 3-7-2) when the shorter text still ends at the same bar over the same taxiways (<see cref="ByTheConnector"/>), so an
    /// intersection departure keeps it. The taxiway the aircraft already sits on is left out when the next one is near
    /// (<see cref="NameCurrentTaxiwayMinFt"/>) and the shorter text still drives the same nodes:
    /// the router joins the first named taxiway its own way, which is not always along the omitted one.
    /// A route that names no taxiway is worded as its bare destination (<c>TAXI @31</c>). A text whose route ends elsewhere than
    /// <paramref name="planned"/> does counts as resolving to no route. Null when the text resolves to no route.
    /// </summary>
    public static ExplicitTaxi? For(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, PlannedTaxi planned)
    {
        List<string> names = TaxiRouteFormatter.CleanTaxiwaySequence(planned.Route);
        var wording = new TaxiWording(scope, aircraft, layout, planned);
        if (Resolve(wording, names, null) is not { } full)
        {
            return null;
        }

        if ((WithoutRunwayConnector(wording, names) is { } plain) && (ByTheConnector(wording, plain, full) is { } shorter))
        {
            (names, full) = (plain, shorter);
        }

        if ((names.Count < 2) || !SitsNearTheSecondTaxiway(aircraft, layout, planned.Route, names[0]))
        {
            return full;
        }

        return SameRoute(wording, names[1..], full) ?? full;
    }

    /// <summary>
    /// <paramref name="plain"/> with a hold short of <paramref name="taxiway"/> added. Null when the longer text does not drive the same
    /// nodes, or does not hold at <paramref name="holdNode"/> and nowhere else for that taxiway.
    /// </summary>
    public static ExplicitTaxi? HoldingShort(TaxiWording wording, ExplicitTaxi plain, string taxiway, int holdNode)
    {
        if ((Resolve(wording, plain.Taxiways, taxiway) is not { } held) || !SameNodes(held.Resolved, plain.Resolved))
        {
            return null;
        }

        IEnumerable<int> holds = held
            .Resolved.HoldShortPoints.Where(bar => (bar.Reason == HoldShortReason.ExplicitHoldShort) && !bar.IsCleared)
            .Select(bar => bar.NodeId);
        return holds.SequenceEqual([holdNode]) ? held : null;
    }

    /// <summary>
    /// <paramref name="names"/> without a runway clearance's numbered connector: the last taxiway left out when it is a numbered
    /// variant of the one before it (<c>W W1</c>), and a route that names the connector alone worded as the taxiway the aircraft
    /// sits on, when the connector is that taxiway's variant. Null when there is no such wording.
    /// </summary>
    private static List<string>? WithoutRunwayConnector(TaxiWording wording, List<string> names)
    {
        if (wording.Planned.Destination.Runway is null)
        {
            return null;
        }

        return names switch
        {
            [.., var before, var last] when SegmentExpander.IsNumberedVariant(last, before) => names[..^1],
            [var only] when BaseUnder(wording, only) is { } under => [under],
            _ => null,
        };
    }

    /// <summary>The taxiway the aircraft, not at a stand, sits on that <paramref name="connector"/> is a numbered variant of.</summary>
    private static string? BaseUnder(TaxiWording wording, string connector) =>
        (wording.Aircraft.Phases?.CurrentPhase is AtParkingPhase) || (wording.Layout.FindNearestTaxiEdge(wording.Aircraft.Position) is not { } under)
            ? null
            : RampLaneReposition.EdgeNames(under.Edge).FirstOrDefault(name => SegmentExpander.IsNumberedVariant(connector, name));

    /// <summary>
    /// The clearance naming <paramref name="taxiways"/>, a runway's connector left out, when its route drives the same taxiways as
    /// <paramref name="full"/>, the connector included, to the same bar. The nodes may differ: the router rounds the turn onto a
    /// connector it was not told in its own way.
    /// </summary>
    private static ExplicitTaxi? ByTheConnector(TaxiWording wording, List<string> taxiways, ExplicitTaxi full) =>
        (
            (Resolve(wording, taxiways, null) is { } other)
            && TaxiRouteFormatter.CleanTaxiwaySequence(other.Resolved).SequenceEqual(TaxiRouteFormatter.CleanTaxiwaySequence(full.Resolved))
        )
            ? other
            : null;

    /// <summary>The clearance naming <paramref name="taxiways"/> when it drives the same nodes as <paramref name="full"/>, else null.</summary>
    private static ExplicitTaxi? SameRoute(TaxiWording wording, List<string> taxiways, ExplicitTaxi full) =>
        ((Resolve(wording, taxiways, null) is { } other) && SameNodes(other.Resolved, full.Resolved)) ? other : null;

    /// <summary>
    /// The clearance naming <paramref name="taxiways"/>, and the one to hold short of if any, with the route it resolves to; null when it
    /// resolves to none, or to one that ends elsewhere than <paramref name="planned"/> does (<see cref="EndTogether"/>).
    /// </summary>
    private static ExplicitTaxi? Resolve(TaxiWording wording, IReadOnlyList<string> taxiways, string? holdShortOf)
    {
        (AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, PlannedTaxi planned) = wording;
        string canonical = CanonicalOf(taxiways, planned.Destination, holdShortOf);
        CompoundCommand? parsed = CommandParser.ParseCompound(canonical).Value;
        if (parsed?.Blocks.SelectMany(block => block.Commands).OfType<TaxiCommand>().FirstOrDefault() is not { } taxi)
        {
            return null;
        }

        TaxiRoute? route = GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, layout, DispatchOf(scope));
        return ((route is not null) && EndTogether(route, planned.Route))
            ? new ExplicitTaxi(canonical, route) { Taxiways = taxiways, HoldShortOf = holdShortOf }
            : null;
    }

    /// <summary>
    /// Whether two routes to one destination end on the same node: the destination's own end, a stand or a runway's hold short. Two with
    /// no segments do: the aircraft already stands there.
    /// </summary>
    private static bool EndTogether(TaxiRoute a, TaxiRoute b) =>
        (a.Segments, b.Segments) switch
        {
            ([], []) => true,
            ([.., { } lastOfA], [.., { } lastOfB]) => lastOfA.ToNodeId == lastOfB.ToNodeId,
            _ => false,
        };

    /// <summary>
    /// Whether the aircraft, not at a stand, sits on <paramref name="first"/>, the route's first taxiway, with the second starting
    /// less than <see cref="NameCurrentTaxiwayMinFt"/> along the route.
    /// </summary>
    private static bool SitsNearTheSecondTaxiway(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, string first)
    {
        if (
            (aircraft.Phases?.CurrentPhase is AtParkingPhase)
            || (layout.FindNearestTaxiEdge(aircraft.Position) is not { } under)
            || !RampLaneReposition.EdgeNames(under.Edge).Contains(first, StringComparer.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        int second = route.Segments.IndexOf(TaxiRouteFormatter.TaxiwayLegs(route)[1].Segment);
        double alongFt = (second == 0) ? 0.0 : route.RemainingDistanceFt(aircraft.Position, second);
        return alongFt < NameCurrentTaxiwayMinFt;
    }

    private static bool SameNodes(TaxiRoute a, TaxiRoute b) =>
        a
            .Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId))
            .SequenceEqual(b.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId)));
}
