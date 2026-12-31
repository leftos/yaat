using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// Whether an aircraft holds a tow where the two stand. Only <see cref="BlocksTow"/> is shared by the tow under way and the answer to
/// a <c>PUSHP</c>: the pushback yield first lets a push go on past a taxier holding for it (<see cref="TaxierHoldsForTow"/>), then
/// holds it short of one at rest or held inside its floor by the closing limit, and only then asks <see cref="BlocksTow"/>.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// Whether <paramref name="other"/>, within <paramref name="reachFt"/> of <paramref name="tow"/>, is one the tow cannot move
    /// for: it blocks the tow (<see cref="BlocksTow"/>) and, when it drives a route (<see cref="FollowingPhase.DrivenRouteOf"/>),
    /// its way on runs through the tow, so it waits for the tow as the tow waits for it.
    /// </summary>
    /// <param name="other">The aircraft beside the tow.</param>
    /// <param name="tow">The towed aircraft.</param>
    /// <param name="pushDirectionDeg">The direction the tow sets off in, degrees true.</param>
    /// <param name="reachFt">How far apart the two reference points may be, feet.</param>
    internal static bool HoldsTowWhereItStands(AircraftState other, AircraftState tow, double pushDirectionDeg, double reachFt) =>
        ((GeoMath.DistanceNm(other.Position, tow.Position) * FtPerNm) <= reachFt)
        && BlocksTow(other, tow, pushDirectionDeg)
        && ((FollowingPhase.DrivenRouteOf(other) is not { } route) || RunsThrough(route, tow.Position));

    /// <summary>
    /// Whether <paramref name="other"/> is a taxier on a route (<see cref="TaxierRouteOf"/>) that a tow keeps the pair's floor from,
    /// the start included. The detector holds such a taxier for the tow (<see cref="ComputeTaxierHold"/>), and the tow goes on. One
    /// inside the floor gets no hold that lets the tow go, however little closer the tow comes, so the floor here is the pair's
    /// alone (<see cref="PathCrossFloor.PairBuffer"/>), never one anchored to where the two stand.
    /// </summary>
    /// <param name="other">The aircraft beside the tow.</param>
    /// <param name="tow">The towed aircraft.</param>
    /// <param name="closestFt">The closest the two outlines come over the tow's planned moves, the start included, feet.</param>
    internal static bool IsTaxierTowKeepsFloorFrom(AircraftState other, AircraftState tow, double closestFt) =>
        (TaxierRouteOf(other) is not null)
        && (
            closestFt
            >= GroundOutlineSweep.AnchoredFloorFt(
                double.MaxValue,
                rowClearanceFt: null,
                GroundOutlineSweep.PairWingtipBufferFt(
                    AirplaneDesignGroups.GroupForType(other.AircraftType),
                    AirplaneDesignGroups.GroupForType(tow.AircraftType)
                )
            )
        );

    /// <summary>
    /// The part of the rule that needs no route: <paramref name="other"/> is not at rest and the tow cannot pass it laterally
    /// along <paramref name="pushDirectionDeg"/>. The pushback yield stops the tow for such an aircraft inside
    /// <see cref="PushbackBufferFt"/>; a routed one reaches it only when the swept paths hand the pair back.
    /// </summary>
    private static bool BlocksTow(AircraftState other, AircraftState tow, double pushDirectionDeg) =>
        !Rests(other) && !HasWingspanLateralClearance(tow, pushDirectionDeg, other);

    private static bool RunsThrough(TaxiRoute route, LatLon position) =>
        route
            .Segments.Skip(route.CurrentSegmentIndex)
            .Any(segment =>
                GeoMath.DistanceToSegmentFt(position, segment.Edge.FromNode.Position, segment.Edge.ToNode.Position)
                <= GroundCommandHandler.OnPushTaxiwayFt
            );
}
