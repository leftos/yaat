using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the core's landing question: the arrival, the departures ahead of it on its runway, what others do on the runway's surface, and
/// the traffic from the other end. Other arrivals ahead in the air have no row, nor has traffic on runways that cross. A departure cleared
/// for takeoff and not rolling is given as in position wherever it is, so it closes the gate until it rolls.
/// </summary>
internal static class LandingRows
{
    /// <summary>The question whether <paramref name="follower"/> may be cleared to land now.</summary>
    /// <param name="follower">The arrival.</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    /// <returns>The question, its lists sorted as the core requires.</returns>
    public static LandingQuestion QuestionOf(AircraftState follower, GateInputs inputs)
    {
        IReadOnlyList<ArrivalEstimate> arrivals = ArrivalTraffic.To(inputs);
        IReadOnlyList<RunwayInfo> pavements = Gates.OppositeDirection.PavementsOf(inputs);
        List<LandingLeader> ahead = [];
        List<SurfaceUse> surface = [];
        List<LeaderRow> opposite = [];
        foreach (AircraftState other in TakeoffRows.OthersThan(follower, inputs))
        {
            RunwayUseKind? kind = RunwaySurface.KindOf(other, inputs);
            LeaderRow? headOn = LeaderRows.ForArrival(other, follower, pavements, inputs);
            if (headOn is not null)
            {
                opposite.Add(headOn);
            }

            if (AheadOf(other, kind, follower, arrivals, inputs) is { } leader)
            {
                ahead.Add(leader);
            }
            else if ((headOn?.UsesFromOtherEnd != OtherEndUse.SameRunway) && (TakeoffRows.PresentUseOf(other, kind, inputs) is { } use))
            {
                // One that uses this runway from the other end closes the gate as opposite-direction traffic, with no time, whatever it does.
                surface.Add(use);
            }
        }

        return new LandingQuestion
        {
            NowSeconds = inputs.NowSeconds,
            LagSeconds = inputs.LagSeconds,
            Follower = RowFor(follower, arrivals),
            RunwayEnd = inputs.Runway.Designator,
            Ahead = ahead,
            Surface = surface,
            CrossingClaimants = inputs.CrossingClaimants,
            Opposite = opposite,
        };
    }

    /// <summary>The arrival's row; it has no time and no distance when it is no arrival to this runway end.</summary>
    private static LandingRow RowFor(AircraftState follower, IReadOnlyList<ArrivalEstimate> arrivals)
    {
        ArrivalEstimate? own = arrivals.FirstOrDefault(arrival => arrival.Callsign == follower.Callsign);
        return new LandingRow(
            follower.Callsign,
            CoreCategories.Of(SameRunwaySeparation.ResolveSrsCategory(follower)),
            own?.SecondsAtPresentSpeed,
            own?.DistanceNm
        );
    }

    /// <summary>
    /// The row of <paramref name="other"/> as a departure in the arrival's direction: in position, else rolling or lifted off and still along
    /// the runway. Null when it is neither, and for an arrival, which one that goes around is until the landing threshold.
    /// </summary>
    private static LandingLeader? AheadOf(
        AircraftState other,
        RunwayUseKind? kind,
        AircraftState follower,
        IReadOnlyList<ArrivalEstimate> arrivals,
        GateInputs inputs
    )
    {
        if (IsInPosition(other, inputs))
        {
            return new LandingLeader.InPosition(other.Callsign);
        }

        bool departs =
            Gates.DepartureSpacing.IsDepartureAhead(other, kind, inputs)
            && (GateTraffic.EndInUse(other, inputs.Runway, inputs) is { } end)
            && GateTraffic.IsSameEnd(end, inputs.Runway)
            && arrivals.All(arrival => arrival.Callsign != other.Callsign);
        return departs
            ? new LandingLeader.RollingDeparture(
                other.Callsign,
                Gates.DepartureSpacing.SecondsToArrivalSpacing(other, SameRunwaySeparation.ResolveSrsCategory(follower), inputs)
            )
            : null;
    }

    /// <summary>
    /// Whether <paramref name="other"/> goes onto the runway in the arrival's direction and does not roll yet: cleared for takeoff or to
    /// line up, from anywhere on its way, or lined up. One taxiing to line up and wait closes the gate as one in position does (7110.65
    /// 3-10-5.e.1, 3-9-4.c.1).
    /// </summary>
    private static bool IsInPosition(AircraftState other, GateInputs inputs)
    {
        if (other.Phases?.CurrentPhase is RejectedTakeoffPhase)
        {
            return false;
        }

        return RunwayClearance.IsClearedForTakeoff(other, inputs.Runway)
            || ((RunwayClearance.EndGoingOnFromTheBar(other, inputs.Runway) is { } end) && GateTraffic.IsSameEnd(end, inputs.Runway))
            || RunwayClearance.IsLiningUp(other, inputs.Runway);
    }
}
