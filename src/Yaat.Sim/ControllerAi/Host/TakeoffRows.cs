using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the core's takeoff question: the departure, the arrivals to its runway, what others do on the runway's surface, the leaders (the
/// departures ahead, those whose wake turbulence may count, and the traffic from the other end), and the traffic on crossing runways.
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
        var judged = JudgedDeparture.Of(departure, inputs);
        List<LeaderRow> leaders = [];
        List<SurfaceUse> surface = [];
        foreach (AircraftState other in OthersThan(departure, inputs))
        {
            RunwayUseKind? kind = RunwaySurface.KindOf(other, inputs);
            if (LeaderRows.Of(other, kind, judged) is { } leader)
            {
                leaders.Add(leader);
            }

            if (SurfaceUseOf(other, kind, inputs) is { } use)
            {
                surface.Add(use);
            }
        }

        return new TakeoffQuestion
        {
            NowSeconds = inputs.NowSeconds,
            LagSeconds = inputs.LagSeconds,
            Departure = RowFor(departure, judged.Start, inputs),
            Runway = new TakeoffRunway
            {
                End = inputs.Runway.Designator,
                ArrivalCutoffNm = SfoCutoffs.ArrivalAtRollNm(inputs.Runway.AirportId),
                Arrivals = ArrivalRows.Of(inputs),
                Surface = surface,
                CrossingClaimants = inputs.CrossingClaimants,
            },
            Leaders = leaders,
            Crossing = CrossingTrafficRows.Of(OthersThan(departure, inputs), judged),
        };
    }

    /// <summary>Every aircraft but <paramref name="judged"/>, in ordinal callsign order.</summary>
    internal static IEnumerable<AircraftState> OthersThan(AircraftState judged, GateInputs inputs) =>
        inputs
            .Aircraft.Where(other => !string.Equals(other.Callsign, judged.Callsign, StringComparison.OrdinalIgnoreCase))
            .OrderBy(other => other.Callsign, StringComparer.Ordinal);

    /// <summary>
    /// What <paramref name="other"/> does on the surface of the runway in use, whichever way it goes: lining up in the departure's direction,
    /// then landed, then the rest. Null when it does not use it, or only departs over it.
    /// </summary>
    private static SurfaceUse? SurfaceUseOf(AircraftState other, RunwayUseKind? kind, GateInputs inputs) =>
        RunwayClearance.IsLiningUpOrGoingOn(other, inputs.Runway) ? Untimed(other, SurfaceUseKind.LiningUp) : PresentUseOf(other, kind, inputs);

    /// <summary>
    /// What <paramref name="other"/> does on the surface of the runway in use now, whatever clearance it holds to line up there: landed,
    /// then the rest. Null when it does not use it, or only departs over it.
    /// </summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="kind">How it uses the runway in use (<see cref="RunwaySurface.KindOf"/>).</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    internal static SurfaceUse? PresentUseOf(AircraftState other, RunwayUseKind? kind, GateInputs inputs)
    {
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

        return kind switch
        {
            RunwayUseKind.OnSurface or RunwayUseKind.Landing => Untimed(other, SurfaceUseKind.OnSurface),
            RunwayUseKind.Fouling => Untimed(other, SurfaceUseKind.Fouling),
            RunwayUseKind.Crossing => Untimed(other, SurfaceUseKind.Crossing),
            _ => null,
        };
    }

    private static SurfaceUse Untimed(AircraftState other, SurfaceUseKind kind) => new(other.Callsign, kind, TurningOff: false, ClearSeconds: null);

    /// <summary>The row of <paramref name="departure"/>, its roll starting at <paramref name="start"/>.</summary>
    internal static DepartureRow RowFor(AircraftState departure, RollStart start, GateInputs inputs) =>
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
