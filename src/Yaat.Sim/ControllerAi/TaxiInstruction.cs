using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi;

/// <summary>Where a taxi clearance goes: a runway or a parking stand, exactly one of them.</summary>
public readonly record struct TaxiDestination(string? Runway, string? Parking)
{
    /// <summary>The destination as a command names it: <c>30</c>, or <c>@29</c>.</summary>
    public string Token => Runway ?? $"@{Parking}";

    /// <summary>The auto-routed clearance to it: <c>TAXIAUTO 30</c>.</summary>
    public string Auto => $"TAXIAUTO {Token}";

    public static TaxiDestination ToRunway(string runway) => new(runway, null);

    public static TaxiDestination ToParking(string parking) => new(null, parking);
}

/// <summary>A route to put into words, and where it goes.</summary>
internal sealed record PlannedTaxi(TaxiRoute Route, TaxiDestination Destination);

/// <summary>An explicit taxi clearance (<c>TAXI T U W W1 30</c>) and the route it resolves to.</summary>
internal sealed record ExplicitTaxi(string Canonical, TaxiRoute Resolved);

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
    public static GroundCommandHandler.TaxiDispatch DispatchOf(AiRuleScope scope) =>
        new(
            scope.Tick.Scenario.AutoCrossRunwayMode,
            scope.Tick.Scenario.ActiveRunways,
            IsScenarioScripted: true,
            ResultReachesController: false,
            () => scope.Tick.World.GetSnapshot(),
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        );

    /// <summary>The route <c>TAXIAUTO</c> to <paramref name="to"/> gives the aircraft from where it stands; null when it gives none.</summary>
    public static TaxiRoute? PreviewAuto(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiDestination to) =>
        GroundCommandHandler.ResolveTaxiAutoRoute(
            aircraft,
            new TaxiAutoCommand(to.Runway, to.Parking, null, Expedite: false),
            layout,
            DispatchOf(scope)
        );

    /// <summary>
    /// The <c>TAXI</c> that names the taxiways of <paramref name="planned"/>, and the route it resolves to. The taxiway the aircraft
    /// already sits on is left out when the next one is near (<see cref="NameCurrentTaxiwayMinFt"/>) and the shorter text still
    /// drives the same nodes: the router joins the first named taxiway its own way, which is not always along the omitted one.
    /// Null when the route names no taxiway or its text resolves to no route.
    /// </summary>
    public static ExplicitTaxi? For(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, PlannedTaxi planned)
    {
        List<string> names = TaxiRouteFormatter.CleanTaxiwaySequence(planned.Route);
        if (names.Count == 0)
        {
            return null;
        }

        ExplicitTaxi? full = Resolve(scope, aircraft, layout, names, planned.Destination);
        if ((full is null) || (names.Count < 2) || !SitsNearTheSecondTaxiway(aircraft, layout, planned.Route, names[0]))
        {
            return full;
        }

        ExplicitTaxi? brief = Resolve(scope, aircraft, layout, names[1..], planned.Destination);
        return ((brief is not null) && SameNodes(brief.Resolved, full.Resolved)) ? brief : full;
    }

    /// <summary>The clearance naming <paramref name="taxiways"/>, with the route it resolves to; null when it resolves to none.</summary>
    private static ExplicitTaxi? Resolve(
        AiRuleScope scope,
        AircraftState aircraft,
        AirportGroundLayout layout,
        List<string> taxiways,
        TaxiDestination to
    )
    {
        string canonical = $"TAXI {string.Join(' ', taxiways)} {to.Token}";
        CompoundCommand? parsed = CommandParser.ParseCompound(canonical).Value;
        if (parsed?.Blocks.SelectMany(block => block.Commands).OfType<TaxiCommand>().FirstOrDefault() is not { } taxi)
        {
            return null;
        }

        TaxiRoute? route = GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, layout, DispatchOf(scope));
        return (route is not null) ? new ExplicitTaxi(canonical, route) : null;
    }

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
