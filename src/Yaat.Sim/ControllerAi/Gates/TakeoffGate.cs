using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Whether a departure may be cleared for takeoff now (7110.65 3-9-5, 3-9-6, 3-9-7, 3-9-10), with every reason it may not and
/// when each ends. It judges the departure's release and taxi, the traffic on its runway, the departures ahead of it with their
/// wake turbulence, and traffic from the other end. Arrivals to its own end and traffic on crossing runways are not judged.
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
        foreach (AircraftState other in inputs.Aircraft.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal))
        {
            if (string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            GateBlock?[] found =
            [
                OppositeDirection.BlockBy(other, departure, start, pavements, inputs) ?? RunwayBlock(other, departure, start, inputs),
                DepartureWake.BlockBehind(other, departure, start, pavements, inputs),
            ];
            blocks.AddRange(found.OfType<GateBlock>());
        }

        return new GateResult(blocks, closesAtSeconds: null);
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
