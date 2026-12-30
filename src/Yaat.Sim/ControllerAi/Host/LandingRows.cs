using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the core's landing question: the arrival, the departures ahead of it on its runway, what others do on the runway's surface, and
/// the traffic from the other end. Other arrivals ahead in the air have no row, nor has traffic on runways that cross. A departure cleared
/// for takeoff and still on its way to the roll is given as cleared, with the time since; one in position, or told to line up and wait,
/// is given as in position and closes the gate until it rolls.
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
    /// The row of <paramref name="other"/> as a departure in the arrival's direction: cleared or in position, else rolling or lifted off and still
    /// along the runway. Null when it is neither, and for an arrival, which one that goes around is until the landing threshold.
    /// </summary>
    private static LandingLeader? AheadOf(
        AircraftState other,
        RunwayUseKind? kind,
        AircraftState follower,
        IReadOnlyList<ArrivalEstimate> arrivals,
        GateInputs inputs
    )
    {
        if (GoingOn(other, inputs) is { } going)
        {
            return going;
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
    /// The row of <paramref name="other"/> when it goes onto the runway in the arrival's direction and does not roll yet: cleared for takeoff
    /// or to line up, from anywhere on its way, or lined up. One taxiing to line up and wait closes the gate as one in position does (7110.65
    /// 3-10-5.e.1, 3-9-4.c.1). Null when it does not go onto it.
    /// </summary>
    private static LandingLeader? GoingOn(AircraftState other, GateInputs inputs)
    {
        if (other.Phases?.CurrentPhase is RejectedTakeoffPhase)
        {
            return null;
        }

        bool cleared = RunwayClearance.IsClearedForTakeoff(other, inputs.Runway);
        if (!cleared && !RunwayClearance.IsLiningUpOrGoingOn(other, inputs.Runway))
        {
            return null;
        }

        return cleared && !RemainsInPosition(other) ? ClearedDepartureOf(other, inputs) : new LandingLeader.InPosition(other.Callsign);
    }

    /// <summary>
    /// Whether a cleared departure still counts as in position: it is lined up or running up, or it has a line-up and wait, on its way to the
    /// pilot or already acted on.
    /// </summary>
    private static bool RemainsInPosition(AircraftState other) =>
        (other.Phases?.CurrentPhase is LinedUpAndWaitingPhase or TakeoffPhase)
        || IsInReactionDelay<LineUpAndWaitCommand>(other)
        || IsToldToWait(other.Phases);

    /// <summary>A line-up and wait stored for the taxi, or a wait ahead that the clearance did not put in by itself.</summary>
    private static bool IsToldToWait(PhaseList? phases) =>
        (phases is not null)
        && (
            (phases.DepartureClearance is { Type: ClearanceType.LineUpAndWait })
            || phases.Phases.Skip(phases.CurrentIndex).Any(phase => phase is LinedUpAndWaitingPhase { BuiltForTakeoff: false })
        );

    /// <summary>Whether a <typeparamref name="TCommand"/> already issued waits for the pilot to react to it.</summary>
    private static bool IsInReactionDelay<TCommand>(AircraftState other)
        where TCommand : ParsedCommand =>
        other
            .DeferredDispatches.Where(deferred => deferred.IsReactionDelay)
            .Select(deferred => deferred.Payload.Blocks.FirstOrDefault())
            .Any(block => (block is { Condition: null }) && block.Commands.Exists(command => command is TCommand));

    private static LandingLeader ClearedDepartureOf(AircraftState other, GateInputs inputs)
    {
        DepartureRow row = TakeoffRows.RowFor(other, RollStart.Of(other, inputs), inputs);
        // One on the runway and not lining up is in position, whatever it taxies there for.
        if (row is { InPosition: true, LiningUp: false })
        {
            return new LandingLeader.InPosition(other.Callsign);
        }

        // One behind another in the line at its bar cannot get there before that one has gone, and nothing says when that is.
        if (!row.LiningUp && (other.Ground.RunwayQueuePosition > 1))
        {
            row = row with { SecondsToBar = null };
        }

        return new LandingLeader.ClearedDeparture(row, SecondsSinceCleared(other, row, inputs));
    }

    /// <summary>
    /// How much of the time from the clearance to the latest roll start has gone: none before the departure is at its bar, then no more than
    /// the pilot's reaction and the time it has stood there or been lining up. It keeps running for one that does not move, so the gate closes
    /// on it in the end (7110.65 3-10-6.a).
    /// </summary>
    private static double SecondsSinceCleared(AircraftState other, DepartureRow row, GateInputs inputs)
    {
        if (
            (row.SecondsToBar != 0)
            || IsInReactionDelay<ClearedForTakeoffCommand>(other)
            || (other.Ground.TakeoffClearedAtSeconds is not { } clearedAt)
        )
        {
            return 0;
        }

        double there = (other.Phases?.CurrentPhase is { } phase) && (phase is LineUpPhase or HoldingShortPhase) ? phase.ElapsedSeconds : 0;
        return Math.Min(inputs.NowSeconds - clearedAt, inputs.LagSeconds + there);
    }
}
