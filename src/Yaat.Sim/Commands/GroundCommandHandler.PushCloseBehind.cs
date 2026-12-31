using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>
/// The aircraft stopped in a <c>PUSHP</c> tow's way, whatever it is doing: the planner sees only those held or in a resting
/// phase (<see cref="TugParkedNeighbours.Build"/>), so one that has closed up behind is judged here. A tow that cannot move
/// is refused; one that moves part of the way says whom it holds short of.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>The least a tow must move before reaching an aircraft in its way to count as moving at all, feet (a judgement).</summary>
    private const double PushPastLeastTowFt = 5.0;

    /// <summary>Why the tow cannot move at all, or null.</summary>
    private static CommandResult? CloseBehindRefusal(PushPastContext ctx, TugPlan plan) =>
        StoppedInTheWay(ctx, plan).FirstOrDefault(found => found.StopsTheTow) is { } behind
            ? new CommandResult(false, $"Unable, {behind.Callsign} is close behind")
            : null;

    /// <summary>The plan's warnings with each aircraft the tow holds short of part of the way, once each.</summary>
    private static List<TugPlanWarning> WarningsWithThoseBehind(PushPastContext ctx, TugPlan plan)
    {
        List<TugPlanWarning> warnings = [.. plan.Warnings];
        foreach (InTheWay found in StoppedInTheWay(ctx, plan))
        {
            TugPlanBuilder.AddPassedNeighbour(warnings, new TugPassesNeighbourWarning(found.Callsign, found.ClosestFt));
        }

        return warnings;
    }

    /// <summary>
    /// Every aircraft stopped on the ground that the planned moves close on to inside the floor, nearest along the tow first. One at its
    /// stand is the planner's, and a push off a stand waits there for its neighbours, so neither is judged.
    /// </summary>
    private static IEnumerable<InTheWay> StoppedInTheWay(PushPastContext ctx, TugPlan plan)
    {
        if (ctx.AtStand || (ctx.ListAircraft is null))
        {
            return [];
        }

        AircraftState aircraft = ctx.Aircraft;
        var footprint = AircraftFootprint.FromType(aircraft.AircraftType);
        return ctx.ListAircraft()
            .Where(other => IsStoppedBeside(aircraft, other))
            .Select(other => JudgeInTheWay(aircraft, footprint, plan, other))
            .OfType<InTheWay>()
            .OrderBy(found => found.AlongFt);
    }

    private static bool IsStoppedBeside(AircraftState aircraft, AircraftState other) =>
        !string.Equals(other.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase)
        && other.IsOnGround
        && (other.GroundSpeed <= TugReleasePhase.AtRestKts)
        && !TugParkedNeighbours.IsAtStand(NeighbourCandidate.From(other));

    private static InTheWay? JudgeInTheWay(AircraftState aircraft, AircraftFootprint footprint, TugPlan plan, AircraftState other)
    {
        var neighbour = new TugParkedNeighbour
        {
            Callsign = other.Callsign,
            Position = other.Position,
            TrueHeadingDeg = other.TrueHeading.Degrees,
            Footprint = AircraftFootprint.FromType(other.AircraftType),
            StandName = other.Ground.ParkingSpot,
            AtStand = false,
            TowedNoseFirst = false,
        };
        // The row anchor the planner and the detector judge by, so an aircraft abeam on a parallel lane is passed here as it is there.
        TugRowAnchor? anchor = plan.Moves is [var first, ..] ? new TugRowAnchor(PoseOf(aircraft), first.Move.Kind) : null;
        // The detector gives the row's room to an aircraft at rest and to no other, so no other is passed by it here.
        double? rowFt = GroundConflictDetector.Rests(other)
            ? TugNeighbourSweep.RowClearanceFt(new TugRowClearances(), anchor, footprint, neighbour)
            : null;
        // Judged whether or not the path fouls it: the detector stops a tow that passes it by less than the wingspan room, however the
        // outlines run.
        double? foulFt = TugNeighbourSweep.FirstFoulAlongFt(plan.Moves, neighbour, aircraft.Position, footprint, rowFt);
        double closestFt = TugNeighbourSweep.ClosestFt(plan.Moves, neighbour, aircraft.Position, footprint);
        double reachFt = ReachFt(plan, neighbour, aircraft.Position, footprint);
        bool stops = (foulFt < PushPastLeastTowFt) || WaitsOnUs(other, aircraft, plan, closestFt, reachFt);
        if ((foulFt is null) && !stops)
        {
            return null;
        }

        return new InTheWay(other.Callsign, foulFt ?? 0.0, closestFt, stops);
    }

    /// <summary>
    /// How far apart the pair may stand and still have the tow wait. The detector sets no limit past its push buffer, so the reach
    /// is that buffer and the least a tow moves; for a pair whose outlines the planned moves bring into contact while the two are
    /// farther apart than the buffer nothing would stop the tow, so it has no end.
    /// </summary>
    private static double ReachFt(TugPlan plan, TugParkedNeighbour neighbour, LatLon start, AircraftFootprint footprint)
    {
        bool touchesBeyondTheBuffer =
            (TugNeighbourSweep.FirstContactAt(plan.Moves, neighbour, start, footprint) is { } contactAt)
            && ((GeoMath.DistanceNm(contactAt, neighbour.Position) * GeoMath.FeetPerNm) > GroundConflictDetector.PushbackBufferFt);
        return touchesBeyondTheBuffer ? double.MaxValue : GroundConflictDetector.PushbackBufferFt + PushPastLeastTowFt;
    }

    /// <summary>
    /// Whether <paramref name="other"/>, within <paramref name="reachFt"/>, waits where it stands for <paramref name="aircraft"/>
    /// as the detector judges it, with <paramref name="closestFt"/> the closest the two outlines come over the planned moves. A taxi
    /// the tow keeps the pair's floor from, the start included, is held by the detector itself, and the tow goes on.
    /// </summary>
    private static bool WaitsOnUs(AircraftState other, AircraftState aircraft, TugPlan plan, double closestFt, double reachFt)
    {
        if ((plan.Moves is not [var first, ..]) || GroundConflictDetector.IsTaxierTowKeepsFloorFrom(other, aircraft, closestFt))
        {
            return false;
        }

        bool pulls = first.Move.Kind == PushbackLegKind.Pull;
        double pushDeg = pulls ? aircraft.TrueHeading.Degrees : aircraft.TrueHeading.ToReciprocal().Degrees;
        return GroundConflictDetector.HoldsTowWhereItStands(other, aircraft, pushDeg, reachFt);
    }

    private sealed record InTheWay(string Callsign, double AlongFt, double ClosestFt, bool StopsTheTow);
}
