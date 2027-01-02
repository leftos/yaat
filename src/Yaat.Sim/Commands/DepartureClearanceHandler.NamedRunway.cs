using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Which runway a takeoff or line-up clearance is for: the one it names, else the assigned one; with neither, it is refused.</summary>
internal static partial class DepartureClearanceHandler
{
    /// <summary>
    /// The runway a named takeoff runway is matched against: the assigned runway (also the runway a lined-up aircraft is on, which
    /// the line-up reads from it), else the runway held short of by its active end, else the runway the taxi route departs from.
    /// </summary>
    private static string? ReferenceTakeoffRunway(AircraftState aircraft, Phase currentPhase, ActiveRunways activeRunways)
    {
        if (aircraft.Phases?.AssignedRunway is { } assigned)
        {
            return assigned.Designator;
        }

        HoldShortPoint? bar = currentPhase switch
        {
            HoldingShortPhase holding when HeldShortRunway(aircraft, holding) is not null => holding.HoldShort,
            TaxiingPhase or CrossingRunwayPhase when aircraft.Ground.AssignedTaxiRoute is { } route => DepartureHoldShort(route),
            _ => null,
        };
        return (bar?.TargetName is { } target) && (CommandDispatcher.FindRunway(aircraft, target) is { } runway)
            ? RunwayCrossingEnd.ActiveEndOf(aircraft, target, aircraft.Ground.Layout, activeRunways) ?? runway.Designator
            : null;
    }

    /// <summary>
    /// Whether a clearance naming <paramref name="named"/> is for the <paramref name="reference"/> runway: the same end, or with no runway
    /// assigned either end of it, since the clearance is then what says which end is departed.
    /// </summary>
    private static bool IsRunwayToDepart(AircraftState aircraft, string named, string reference) =>
        IsSameRunwayEnd(named, reference)
        || (
            (aircraft.Phases?.AssignedRunway is null)
            && (CommandDispatcher.FindRunway(aircraft, reference) is { } runway)
            && RunwayIdentifier.Parse(named).Overlaps(runway.Id)
        );

    /// <summary>
    /// The end of <paramref name="barRunway"/> a clearance at or for its bar departs: the end it names, else the assigned end
    /// (<see cref="EndToDepart"/>). Null when it names no runway and none is assigned.
    /// </summary>
    private static RunwayInfo? EndCleared(AircraftState aircraft, RunwayInfo barRunway, string? named)
    {
        if (
            (named is not null)
            && RunwayIdentifier.Parse(named).Overlaps(barRunway.Id)
            && (CommandDispatcher.ResolveRunway(aircraft, named) is { } requested)
        )
        {
            return requested;
        }

        return ((named is null) && (aircraft.Phases?.AssignedRunway is null)) ? null : EndToDepart(aircraft, barRunway);
    }

    /// <summary>
    /// The answer to a clearance naming <paramref name="runway"/> at the hold short of <paramref name="taxiway"/>, which does not reach it:
    /// with no runway assigned and the taxi route ending at that runway's bar (<see cref="DepartureHoldShort"/>), the clearance is stored
    /// for the route and the aircraft stays held; otherwise the pilot's query.
    /// </summary>
    private static CommandResult StoreForRouteOrConfirm(AircraftState aircraft, RunwayInfo runway, string taxiway, DepartureRequest request)
    {
        RunwayInfo? assigned = aircraft.Phases?.AssignedRunway;
        bool endsAtItsBar =
            (aircraft.Ground.AssignedTaxiRoute is { } route)
            && (DepartureHoldShort(route) is { TargetName: { } target })
            && (CommandDispatcher.FindRunway(aircraft, target) is { } routeRunway)
            && routeRunway.Id.Overlaps(runway.Id);
        return ((assigned is null) && endsAtItsBar)
            ? StoreStayingHeld(aircraft, taxiway, request)
            : ConfirmRunwayAtTaxiwayHold(aircraft, runway, taxiway, assigned);
    }

    /// <summary>The runway <paramref name="named"/> when the aircraft stands on its pavement; null otherwise.</summary>
    private static RunwayInfo? NamedRunwayUnderfoot(AircraftState aircraft, string? named) =>
        (named is not null) && (CommandDispatcher.ResolveRunway(aircraft, named) is { } runway) && RunwayOccupancy.IsOnPavement(aircraft, runway)
            ? runway
            : null;

    /// <summary>
    /// The refusal of a clearance that names no runway with none assigned (<see cref="DepartureClearanceRefusal.NoRunwayAssigned"/>), for
    /// the <paramref name="bar"/> of <paramref name="runway"/>: it asks for the runway by both ends, and the pilot asks too, saying where
    /// it holds when it holds short of that runway now.
    /// </summary>
    private static CommandResult AskWhichRunway(AircraftState aircraft, ClearanceType type, HoldShortPoint bar, RunwayInfo runway)
    {
        GroundNode? node = aircraft.Ground.Layout?.Nodes.GetValueOrDefault(bar.NodeId);
        RunwayIdentifier ends = node?.RunwayId ?? runway.Id;
        string display = ends.ToDisplayString();
        string clearance = (type == ClearanceType.LineUpAndWait) ? "LUAW" : "CTO";
        bool atTheBar = (aircraft.Phases?.CurrentPhase is HoldingShortPhase holding) && (HeldShortRunway(aircraft, holding) is not null);
        string? taxiway = (atTheBar && (node is not null)) ? RunwayHoldBars.BarTaxiwayName(node) : null;
        return new CommandResult(false, $"No runway assigned — say the runway: {clearance} {display}, or RWY {display} first")
        {
            PilotUnable = PilotResponder.BuildWhichRunway(aircraft, atTheBar ? ends : null, taxiway),
        };
    }
}
