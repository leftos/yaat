using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Whether a departure may be cleared for takeoff now (7110.65 3-9-5, 3-9-6, 3-9-7, 3-9-10), with every reason it may not and
/// when each ends. It judges the departure's release and taxi, the traffic on its runway, a lander about to be clear of it, the
/// departures ahead with their wake turbulence, the next arrivals to its own end, and traffic from the other end. Traffic on crossing
/// runways is not judged. A command still in the transmit queue is not on the aircraft yet and cannot be seen here: the caller must pass
/// it in on the aircraft it gives the gate.
/// </summary>
internal static class TakeoffGate
{
    /// <summary>Every reason <paramref name="departure"/> may not be cleared for takeoff now; none when it may.</summary>
    /// <param name="departure">The departure, at the hold short, taxiing to it or in position.</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    public static GateResult Evaluate(AircraftState departure, GateInputs inputs)
    {
        List<GateBlock> blocks = [.. OwnBlocks(departure, inputs)];
        var start = RollStart.Of(departure, inputs);
        IReadOnlyList<RunwayInfo> pavements = OppositeDirection.PavementsOf(inputs);
        var blockedWithNoEnd = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState other in inputs.Aircraft.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal))
        {
            if (string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if ((OppositeDirection.BlockBy(other, departure, start, pavements, inputs) ?? RunwayBlock(other, departure, start, inputs)) is { } use)
            {
                blocks.Add(use);
                if (use.OpensAtSeconds is null)
                {
                    blockedWithNoEnd.Add(other.Callsign);
                }
            }

            if (DepartureWake.BlockBehind(other, departure, start, pavements, inputs) is { } wake)
            {
                blocks.Add(wake);
            }
        }

        // An aircraft that closes the gate already, with no opening time, is not listed a second time as an arrival.
        List<(ArrivalEstimate Arrival, double? Spare)> behind =
        [
            .. ArrivalTraffic
                .To(inputs)
                .Where(arrival => !blockedWithNoEnd.Contains(arrival.Callsign))
                .Select(arrival => (arrival, ArrivalSpacing.SpareSeconds(arrival, departure, start, inputs))),
        ];
        blocks.AddRange(behind.Where(next => next.Spare is not >= 0).Select(next => ArrivalSpacing.Block(next.Arrival)));
        return new GateResult(blocks, (blocks.Count == 0) ? inputs.NowSeconds + behind.Min(next => next.Spare) : null);
    }

    /// <summary>The reasons that lie in the departure itself. All wait on an event, so none has an opening time.</summary>
    private static IEnumerable<GateBlock> OwnBlocks(AircraftState departure, GateInputs inputs)
    {
        if (departure.Ground.HeldForRelease)
        {
            yield return new GateBlock(GateBlockKind.HeldForRelease, null, "4-3-4", null);
        }

        if (IsHeavyInMotion(departure))
        {
            yield return new GateBlock(GateBlockKind.HeavyInMotion, null, "3-9-6.c", null);
        }

        if (RunwaySurface.HasCrossingLeft(departure, inputs))
        {
            yield return new GateBlock(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null);
        }
    }

    private static bool IsHeavyInMotion(AircraftState departure) =>
        departure.IsOnGround
        && (departure.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts)
        && (departure.Phases?.CurrentPhase is not TakeoffPhase)
        && CategoryPerformance.IsSuperOrHeavy(departure.AircraftType, AircraftCategorization.Categorize(departure.AircraftType));

    /// <summary>The block <paramref name="other"/> makes by using the runway itself, in the departure's direction or across it.</summary>
    private static GateBlock? RunwayBlock(AircraftState other, AircraftState departure, RollStart start, GateInputs inputs)
    {
        if (RunwayClearance.IsLiningUp(other, inputs.Runway))
        {
            return new GateBlock(GateBlockKind.LineUpOperation, other.Callsign, "3-9-6.a", null);
        }

        RunwayUseKind? kind = RunwaySurface.KindOf(other, inputs);
        if (LanderClear.IsLander(other, inputs))
        {
            return LanderClear.BlockBehind(other, kind, start, inputs);
        }

        if (DepartureSpacing.IsDepartureAhead(other, kind, inputs))
        {
            return DepartureSpacing.BlockBehind(other, departure, start, inputs);
        }

        return kind switch
        {
            RunwayUseKind.OnSurface or RunwayUseKind.Landing => new GateBlock(GateBlockKind.RunwayOccupied, other.Callsign, "3-9-6.b", null),
            RunwayUseKind.Fouling => new GateBlock(GateBlockKind.RunwayFouled, other.Callsign, "3-9-6.b", null),
            RunwayUseKind.Crossing => new GateBlock(GateBlockKind.CrossingInProgress, other.Callsign, "3-1-3", null),
            _ => null,
        };
    }
}
