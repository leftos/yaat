using Yaat.ControllerAi.Coordination;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the core's row for an aircraft that needs a runway crossing: which crossing is next, whether anybody works Local, and what the
/// runway is used for. Whether Ground clears it or asks Local is the core's to say (<see cref="Yaat.ControllerAi.Rules.RunwayCrossing"/>).
/// </summary>
internal static class CrossingAskRows
{
    /// <summary>The aircraft's next uncleared crossing.</summary>
    /// <param name="scope">The tick, as the Ground position sees it.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Null when there is none, or its runway is not known.</returns>
    public static CrossingAsk? AskOf(AiRuleScope scope, AircraftState aircraft)
    {
        AirportGroundLayout? layout = scope.Tick.LayoutFor(aircraft);
        if (TaxiRouteProgress.NextUnclearedCrossing(aircraft, layout) is not { Point: var bar })
        {
            return null;
        }

        string target = bar.TargetName ?? "";
        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (RunwayCrossingGate.PavementFor(target, scope.Tick.RunwaysFor(airport)) is not { } pavement)
        {
            return null;
        }

        ActiveRunways active = scope.Tick.Scenario.ActiveRunways;
        string end = TaxiRouteProgress.CrossingEnd(aircraft, target, layout, active);
        return new CrossingAsk
        {
            AircraftId = aircraft.Callsign,
            FieldId = (airport is null) ? null : NavigationDatabase.NormalizeAirport(airport),
            BarNode = bar.NodeId,
            RunwayEndId = CrossingRows.EndIdOf(end),
            RunwayEnd = end,
            LocalStaffed = CabStaffing.LocalIsStaffed(scope, airport),
            ActiveListKnown = (airport is not null) && (active.For(airport).Count > 0),
            ActiveListNamesIt = (airport is not null) && RunwayCrossingEnd.HasActiveEnd(pavement.Id, airport, active),
            UsedAheadByAnother =
                (airport is not null)
                && scope.Tick.Snapshot.Any(other => (other.Callsign != aircraft.Callsign) && UsesPavement(other, pavement, airport)),
            TaxiwayAtBar = TaxiwayAt(aircraft, bar, layout),
            CurrentTaxiway = aircraft.Ground.CurrentTaxiway,
        };
    }

    /// <summary>
    /// True when the aircraft has a takeoff or landing on the pavement at the airport still ahead: on the ground, a takeoff
    /// from its departure or assigned runway; airborne, a landing it is cleared for, approaching or flying. A finished phase
    /// list names none.
    /// </summary>
    private static bool UsesPavement(AircraftState other, RunwayInfo pavement, string airport)
    {
        if (other.Phases is not { IsComplete: false } phases)
        {
            return false;
        }

        return other.IsOnGround ? HasTakeoffAhead(phases, pavement, airport) : HasLandingAhead(other, phases, pavement, airport);
    }

    /// <summary>
    /// A landed arrival leaving the runway still carries it as its assigned runway but has no takeoff to make; a tail still
    /// over the pavement is the gate's to see.
    /// </summary>
    private static bool HasTakeoffAhead(PhaseList phases, RunwayInfo pavement, string airport) =>
        (phases.CurrentPhase is not (RunwayExitPhase or HoldingAfterExitPhase or ClearRunwayPhase))
        && (IsOnPavement(phases.DepartureRunway, pavement, airport) || IsOnPavement(phases.AssignedRunway, pavement, airport));

    private static bool HasLandingAhead(AircraftState other, PhaseList phases, RunwayInfo pavement, string airport)
    {
        string? clearedAt = phases.AssignedRunway?.AirportId ?? PilotContactRoster.SurfaceAirportOf(other);
        return FliesPavementNow(phases, pavement, airport)
            || NamesPavementEnd(phases.ClearedRunwayId, clearedAt, pavement, airport)
            || NamesPavementEnd(phases.ActiveApproach?.RunwayId, phases.ActiveApproach?.AirportCode, pavement, airport);
    }

    /// <summary>
    /// True when the current phase (pattern, final, landing, the takeoff itself) runs on the pavement. A departure's climb
    /// still carries its assigned runway but has left it.
    /// </summary>
    private static bool FliesPavementNow(PhaseList phases, RunwayInfo pavement, string airport) =>
        (phases.CurrentPhase is not (InitialClimbPhase or DepartureProcedurePhase)) && IsOnPavement(phases.CurrentPhaseRunway, pavement, airport);

    private static bool IsOnPavement(RunwayInfo? own, RunwayInfo pavement, string airport) =>
        (own is not null) && NavigationDatabase.AirportIdsMatch(own.AirportId, airport) && own.Id.Overlaps(pavement.Id);

    private static bool NamesPavementEnd(string? end, string? endAirport, RunwayInfo pavement, string airport) =>
        (end is not null) && NavigationDatabase.AirportIdsMatch(endAirport, airport) && pavement.Id.Contains(end);

    /// <summary>
    /// The taxiway the route reaches the bar on — the point §3-1-3.a wants named — else, when the route names none there, the first
    /// by name of the taxiways at the bar's node. Null when neither names one.
    /// </summary>
    private static string? TaxiwayAt(AircraftState aircraft, HoldShortPoint bar, AirportGroundLayout? layout)
    {
        string? onRoute = aircraft.Ground.AssignedTaxiRoute?.Segments.FirstOrDefault(segment => segment.ToNodeId == bar.NodeId)?.TaxiwayName;
        return ((onRoute is not null) && IsTaxiwayName(onRoute))
            ? onRoute
            : layout
                ?.Nodes.GetValueOrDefault(bar.NodeId)
                ?.Edges.SelectMany(edge => (edge is GroundArc arc) ? arc.TaxiwayNames : [edge.TaxiwayName])
                .Where(IsTaxiwayName)
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
    }

    private static bool IsTaxiwayName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase);
}
