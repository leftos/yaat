using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// Where a <c>PUSHP</c> starts from off a stand: an aircraft that taxied, or holds in position on a taxiway, is pushed back
/// from where it stopped. What it was cleared to do ends with the push.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>How far off a taxiway's line an aircraft may stand and still be on it, feet (a judgement).</summary>
    internal const double OnPushTaxiwayFt = 50.0;

    /// <summary>
    /// Why a PUSHP cannot start from where <paramref name="aircraft"/> is, or null from a stand, the hold after a push, or at
    /// rest on a taxiway (<see cref="PushFromTaxiwayRefusal"/>): a cleared tow still braking takes no new push, a running tow
    /// is re-planned only by PUSHM or left by a taxi, and any other state is not at parking.
    /// </summary>
    private static string? PushPastPhaseRefusal(AircraftState aircraft, AirportGroundLayout? layout) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingAfterPushbackPhase => null,
            _ when StandPresence.IsStillOnStand(aircraft) => null,
            TugReleasePhase => "Unable, tug stopping",
            PushbackPhase => "Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out",
            _ when StartsPushFromTaxi(aircraft) && !HoldsOverRunway(aircraft, layout) => PushFromTaxiwayRefusal(aircraft),
            _ when CannotPushFromHere(aircraft, layout) => "Unable, cannot push from here",
            _ => "Pushback requires aircraft to be at parking",
        };

    /// <summary>
    /// Whether the aircraft is on the ground off any stand in a state no push starts from: at or on a runway, or following.
    /// </summary>
    private static bool CannotPushFromHere(AircraftState aircraft, AirportGroundLayout? layout) =>
        aircraft.Phases?.CurrentPhase
            is HoldingShortPhase
                or CrossingRunwayPhase
                or RunwayExitPhase
                or HoldingAfterExitPhase
                or FollowingPhase
                or LineUpPhase
                or LinedUpAndWaitingPhase
        || HoldsOverRunway(aircraft, layout);

    /// <summary>Whether a push given now starts from a taxi, a hold in position or a taxiway hold short, off the aircraft's stand.</summary>
    private static bool StartsPushFromTaxi(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is TaxiingPhase or HoldingInPositionPhase or HoldingShortPhase { ProtectsARunway: false })
        && !StandPresence.IsStillOnStand(aircraft);

    /// <summary>The tug moves an aircraft at rest only: installed on a rolling one, the push would start at its taxi speed.</summary>
    private static string? PushFromTaxiwayRefusal(AircraftState aircraft) =>
        aircraft.GroundSpeed > TugReleasePhase.AtRestKts ? "Unable, still taxiing; HOLD first" : null;

    /// <summary>Whether the aircraft holds, in position or short of a bar, with any part of its body over a runway's pavement.</summary>
    private static bool HoldsOverRunway(AircraftState aircraft, AirportGroundLayout? layout) =>
        (aircraft.Phases?.CurrentPhase is HoldingInPositionPhase or HoldingShortPhase)
        && IsOverRunway(aircraft.AircraftType, (aircraft.Position, aircraft.TrueHeading.Degrees), layout?.AirportId);

    /// <summary>Whether any part of an aircraft of this type at <paramref name="pose"/> is over a runway's pavement.</summary>
    private static bool IsOverRunway(string aircraftType, (LatLon Position, double HeadingDeg) pose, string? airportId)
    {
        var body = AircraftBody.Of(aircraftType);
        return RunwayOccupancy
            .AirportRunways(airportId)
            .Any(runway => RunwayOccupancy.AnyPartOverStrictPavement(body, AircraftBody.AllParts, pose, runway));
    }

    /// <summary>
    /// Installs a PUSHP's tow. One that starts from a taxi first ends what the aircraft was cleared to do
    /// (<see cref="EndTaxiForPush"/>); any other keeps its hold, which holds the tow.
    /// </summary>
    /// <returns>The notes that end the answer for what the push ended, or null.</returns>
    private static string? InstallPushPast(PushPastContext ctx, TugPlan plan, TugTow tow)
    {
        string? endNote = StartsPushFromTaxi(ctx.Aircraft) ? EndClearancesForPush(ctx.Aircraft) : DroppedClearancesForTug(ctx.Aircraft);
        InstallTugMove(ctx.Aircraft, ctx.Layout, plan, tow, ctx.ActiveRunways);
        return endNote;
    }

    /// <summary>Ends the taxi (<see cref="EndTaxiForPush"/>) and names it and the stored clearances the push drops.</summary>
    private static string? EndClearancesForPush(AircraftState aircraft)
    {
        // Read before the tow's fresh phase list drops them.
        string? dropped = DroppedClearancesForTug(aircraft);
        string? routeCleared = EndTaxiForPush(aircraft) ? "(taxi route cleared)" : null;
        string[] notes = [.. new[] { dropped, routeCleared }.OfType<string>()];
        return notes.Length == 0 ? null : string.Join(' ', notes);
    }

    /// <summary>Whether a crew at <paramref name="position"/> is on <paramref name="taxiway"/> already, so it pushes back along it.</summary>
    private static bool IsOnPushTaxiway(AirportGroundLayout layout, string taxiway, LatLon position) =>
        layout.Edges.Any(edge => edge.MatchesTaxiway(taxiway) && IsWithinPushTaxiway(edge, position));

    private static bool IsWithinPushTaxiway(GroundEdge edge, LatLon position) => OffEdgeFt(edge, position) <= OnPushTaxiwayFt;

    private static double OffEdgeFt(GroundEdge edge, LatLon position) =>
        GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[^1].Position);

    /// <summary>
    /// Ends the taxi an accepted push replaces: its route with the hold shorts on it, its speed and expedite, and the hold,
    /// under which the tug would never steer the aircraft.
    /// </summary>
    /// <returns>Whether the aircraft had a route.</returns>
    private static bool EndTaxiForPush(AircraftState aircraft)
    {
        bool hadRoute = aircraft.Ground.AssignedTaxiRoute is not null;
        EndRouteExpedite(aircraft);
        aircraft.Ground.AssignedTaxiRoute = null;
        aircraft.Ground.CommandedTaxiSpeedKts = null;
        aircraft.Ground.Hold = null;
        return hadRoute;
    }

    /// <summary>The accepted push's answer with <paramref name="note"/> at its very end, after the plan's own notes.</summary>
    private static CommandResult WithEndNote(CommandResult accepted, string? note) =>
        note is null ? accepted : accepted with { Message = $"{accepted.Message} {note}" };
}
