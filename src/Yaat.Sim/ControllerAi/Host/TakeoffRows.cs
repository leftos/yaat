using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the core's takeoff question: the departure, the arrivals to its runway, what others do on the runway's surface, and the blocks of
/// the rules about departures ahead, their wake turbulence and traffic from the other end, which judge the world directly.
/// </summary>
internal static class TakeoffRows
{
    /// <summary>How long after the start of the roll the separation from an arrival is looked for.</summary>
    private const int HorizonSeconds = 180;

    /// <summary>The question whether <paramref name="departure"/> may be cleared for takeoff now.</summary>
    /// <param name="departure">The departure, at the hold short, taxiing to it or in position.</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    /// <returns>The question, its lists sorted as the core requires.</returns>
    public static TakeoffQuestion QuestionOf(AircraftState departure, GateInputs inputs)
    {
        var start = RollStart.Of(departure, inputs);
        IReadOnlyList<RunwayInfo> pavements = OppositeDirection.PavementsOf(inputs);
        List<GateBlock> useBlocks = [];
        List<GateBlock> wakeBlocks = [];
        List<SurfaceUse> surface = [];
        foreach (AircraftState other in OthersThan(departure, inputs))
        {
            RunwayUseKind? kind = RunwaySurface.KindOf(other, inputs);
            if (OppositeDirection.BlockBy(other, departure, start, pavements, inputs) is { } opposite)
            {
                useBlocks.Add(opposite);
            }
            else if (SurfaceUseOf(other, kind, inputs) is { } use)
            {
                surface.Add(use);
            }
            else if (
                DepartureSpacing.IsDepartureAhead(other, kind, inputs) && (DepartureSpacing.BlockBehind(other, departure, start, inputs) is { } ahead)
            )
            {
                useBlocks.Add(ahead);
            }

            if (DepartureWake.BlockBehind(other, departure, start, pavements, inputs) is { } wake)
            {
                wakeBlocks.Add(wake);
            }
        }

        return new TakeoffQuestion
        {
            NowSeconds = inputs.NowSeconds,
            LagSeconds = inputs.LagSeconds,
            Departure = RowFor(departure, start, inputs),
            Runway = new TakeoffRunway
            {
                End = inputs.Runway.Designator,
                ArrivalCutoffNm = SfoCutoffs.ArrivalAtRollNm(inputs.Runway.AirportId),
                Arrivals = ArrivalRows.Of(inputs),
                Surface = surface,
            },
            UseBlocks = useBlocks,
            WakeBlocks = wakeBlocks,
        };
    }

    private static IEnumerable<AircraftState> OthersThan(AircraftState departure, GateInputs inputs) =>
        inputs
            .Aircraft.Where(other => !string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase))
            .OrderBy(other => other.Callsign, StringComparer.Ordinal);

    /// <summary>
    /// What <paramref name="other"/> does on the surface of the runway in use, in the departure's direction or across it: lining up, then
    /// landed, then the rest. Null when it does not use it, or is a departure ahead, which <see cref="DepartureSpacing"/> judges.
    /// </summary>
    private static SurfaceUse? SurfaceUseOf(AircraftState other, RunwayUseKind? kind, GateInputs inputs)
    {
        if (RunwayClearance.IsLiningUp(other, inputs.Runway))
        {
            return Untimed(other, SurfaceUseKind.LiningUp);
        }

        if (LanderClear.IsLander(other, inputs))
        {
            bool offPavement = kind is null or RunwayUseKind.Fouling;
            return new SurfaceUse(
                other.Callsign,
                offPavement ? SurfaceUseKind.LanderOffPavement : SurfaceUseKind.LanderOnPavement,
                LanderClear.IsTurningOff(other),
                LanderClear.SecondsToClear(other, inputs)
            );
        }

        if (DepartureSpacing.IsDepartureAhead(other, kind, inputs))
        {
            return null;
        }

        return kind switch
        {
            RunwayUseKind.OnSurface or RunwayUseKind.Landing => Untimed(other, SurfaceUseKind.OnSurface),
            RunwayUseKind.Fouling => Untimed(other, SurfaceUseKind.Fouling),
            RunwayUseKind.Crossing => Untimed(other, SurfaceUseKind.Crossing),
            _ => null,
        };
    }

    private static SurfaceUse Untimed(AircraftState other, SurfaceUseKind kind) => new(other.Callsign, kind, TurningOff: false, ClearSeconds: null);

    private static DepartureRow RowFor(AircraftState departure, RollStart start, GateInputs inputs) =>
        new()
        {
            AircraftId = departure.Callsign,
            HeldForRelease = departure.Ground.HeldForRelease,
            SuperOrHeavyInMotion = IsSuperOrHeavyInMotion(departure),
            CrossingLeft = RunwaySurface.HasCrossingLeft(departure, inputs),
            InPosition = start.InPosition,
            LiningUp = start.LiningUp,
            SecondsToBar = start.SecondsToBar,
            SeparationAfterRoll = new SeparationAfterRoll(
                SecondsToSeparation(SrsCategory.I, departure, start, inputs),
                SecondsToSeparation(SrsCategory.II, departure, start, inputs),
                SecondsToSeparation(SrsCategory.III, departure, start, inputs)
            ),
        };

    private static bool IsSuperOrHeavyInMotion(AircraftState departure) =>
        departure.IsOnGround
        && (departure.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts)
        && (departure.Phases?.CurrentPhase is not TakeoffPhase)
        && CategoryPerformance.IsSuperOrHeavy(departure.AircraftType, AircraftCategorization.Categorize(departure.AircraftType));

    /// <summary>
    /// The first whole second of the roll at which the departure meets 3-10-3.a.2 at the landing threshold, for an arrival of category
    /// <paramref name="arrival"/>; null past <see cref="HorizonSeconds"/>.
    /// </summary>
    private static double? SecondsToSeparation(SrsCategory arrival, AircraftState departure, RollStart start, GateInputs inputs)
    {
        string type = departure.AircraftType;
        double headwindKts = GateTraffic.HeadwindKts(departure, inputs);
        double airborneSeconds = GateTiming.SecondsToAirborne(type, headwindKts);
        double displacementFt = LandingThreshold.DisplacementFt(inputs.Runway, inputs.Layout);
        SrsCategory own = SameRunwaySeparation.ResolveSrsCategory(departure);
        for (int seconds = 0; seconds <= HorizonSeconds; seconds++)
        {
            double alongFt = start.AlongFt + GateTiming.DistanceFtAfter(type, seconds, headwindKts);
            bool airborne = seconds >= airborneSeconds;
            bool crossedEnd = airborne && (alongFt >= inputs.Runway.PavementLengthFt);
            if (SameRunwaySeparation.ArrivalBehindDepartureSatisfied(crossedEnd, airborne, alongFt - displacementFt, own, arrival))
            {
                return seconds;
            }
        }

        return null;
    }
}
