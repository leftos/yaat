using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>A runway whose traffic crosses the judged departure's path, with what every aircraft on it is measured against.</summary>
/// <param name="Crossing">Where the paths cross, and the runway oriented to the end its traffic uses.</param>
/// <param name="Departure">The judged departure.</param>
/// <param name="Inputs">The gate's inputs as they would be for a departure from the crossing runway.</param>
/// <param name="PassAfterRollSeconds">When the departure's tail is past the crossing runway, from the start of its roll; null when never.</param>
internal sealed record CrossedRunway(CrossingPavement Crossing, JudgedDeparture Departure, GateInputs Inputs, double? PassAfterRollSeconds)
{
    /// <summary>The crossing runway.</summary>
    public RunwayInfo Runway => Crossing.Runway;

    /// <summary>Feet down the crossing runway at which the tail of <paramref name="aircraft"/> is past the far edge of the departure's.</summary>
    public double ClearAlongFt(AircraftState aircraft) => Crossing.AlongOtherFt + TailPastFt(aircraft);

    /// <summary>Feet from the centreline of the departure's runway at which the tail of <paramref name="aircraft"/> is past its far edge.</summary>
    public double TailPastFt(AircraftState aircraft) => Crossing.OwnHalfWidthFt + (AircraftLength.ResolveFt(aircraft.AircraftType) / 2);
}

/// <summary>
/// Fills the core's rows of traffic on runways that cross the departure's path: when each arrival there reaches it, when each aircraft ahead
/// there is out of the way, the wake turbulence left there, and who else is there to be told about. Whether that closes the gate is the
/// core's to say (<see cref="Yaat.ControllerAi.Runways.TakeoffGate"/>).
/// </summary>
internal static class CrossingTrafficRows
{
    /// <summary>How long after now an aircraft ahead is looked for past a crossing, and how long after its liftoff it may still be ahead.</summary>
    internal const int HorizonSeconds = 180;

    /// <summary>
    /// How long after the start of its roll the departure is looked for past a crossing: a slow one into the wind needs minutes to a final
    /// that crosses miles out.
    /// </summary>
    private const int PassHorizonSeconds = 900;

    /// <summary>How long an aircraft ahead keeps its row once it is out of the way.</summary>
    private const double KeptAfterReleaseSeconds = 5;

    /// <summary>The rows of <paramref name="others"/>, in their order, one at most for each.</summary>
    /// <param name="others">The aircraft beside the departure, sorted by callsign, ordinal.</param>
    /// <param name="departure">The judged departure.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<CrossingTrafficRow> Of(IEnumerable<AircraftState> others, JudgedDeparture departure)
    {
        List<(CrossedRunway Runway, Dictionary<string, ArrivalEstimate> Arrivals)> crossed =
        [
            .. CrossingPavements
                .Of(departure.Inputs)
                .Select(crossing => CrossedBy(crossing, departure))
                .OfType<CrossedRunway>()
                .Select(runway => (runway, ArrivalsTo(runway))),
        ];
        return crossed.Count == 0 ? [] : [.. others.Select(other => RowOf(other, crossed)).OfType<CrossingTrafficRow>()];
    }

    /// <summary>The crossing as the departure meets it; null when its tail is past it before it rolls.</summary>
    private static CrossedRunway? CrossedBy(CrossingPavement crossing, JudgedDeparture departure)
    {
        double? pass = SecondsToPass(crossing, departure);
        return pass is 0 ? null : new CrossedRunway(crossing, departure, departure.Inputs with { Runway = crossing.Runway }, pass);
    }

    /// <summary>The first whole second of the roll at which the departure's tail is past the crossing runway's far edge.</summary>
    private static double? SecondsToPass(CrossingPavement crossing, JudgedDeparture departure)
    {
        string type = departure.Aircraft.AircraftType;
        double headwindKts = GateTraffic.HeadwindKts(departure.Aircraft, departure.Inputs);
        double rollFt = crossing.AlongOwnFt + crossing.OtherHalfWidthFt + (AircraftLength.ResolveFt(type) / 2) - departure.Start.AlongFt;
        for (int seconds = 0; seconds <= PassHorizonSeconds; seconds++)
        {
            if (GateTiming.DistanceFtAfter(type, seconds, headwindKts) >= rollFt)
            {
                return seconds;
            }
        }

        return null;
    }

    private static Dictionary<string, ArrivalEstimate> ArrivalsTo(CrossedRunway runway) =>
        runway.Crossing.LandingCrosses
            ? ArrivalTraffic.To(runway.Inputs).ToDictionary(arrival => arrival.Callsign, StringComparer.Ordinal)
            : new Dictionary<string, ArrivalEstimate>(StringComparer.Ordinal);

    /// <summary>What <paramref name="other"/> does on the crossing runways: of several the one that keeps the departure waiting longest.</summary>
    private static CrossingTrafficRow? RowOf(
        AircraftState other,
        IEnumerable<(CrossedRunway Runway, Dictionary<string, ArrivalEstimate> Arrivals)> crossed
    )
    {
        CrossingTrafficRow row = crossed.Aggregate(
            new CrossingTrafficRow(other.Callsign, null, null, null),
            (held, next) => Both(held, UseOf(other, next.Runway, next.Arrivals))
        );
        return row is { Ahead: null, Arrival: null, Wake: null, IsThere: false } ? null : row;
    }

    private static CrossingTrafficRow UseOf(AircraftState other, CrossedRunway runway, Dictionary<string, ArrivalEstimate> arrivals)
    {
        CrossingWake? wake = CrossingWakeRows.Of(other, runway);
        if (!arrivals.TryGetValue(other.Callsign, out ArrivalEstimate? estimate) || IsOptionPastTheThreshold(other, estimate))
        {
            return new CrossingTrafficRow(other.Callsign, CrossingPrecedingRows.Of(other, runway), Arrival: null, wake)
            {
                IsThere = CrossingPrecedingRows.IsThere(other, runway),
            };
        }

        return (estimate.Leg == ArrivalLeg.Final) && CrossingPrecedingRows.IsPastOnItsFinal(other, runway)
            ? new CrossingTrafficRow(other.Callsign, CrossingPrecedingRows.PastOnItsFinal(other, runway), Arrival: null, wake)
            : new CrossingTrafficRow(other.Callsign, Ahead: null, ArrivalOf(other, estimate, runway), wake);
    }

    private static CrossingTrafficRow Both(CrossingTrafficRow held, CrossingTrafficRow next) =>
        new(
            held.AircraftId,
            Later(held.Ahead, next.Ahead),
            next.Arrival is { } arrival ? Tighter(held.Arrival, arrival) : held.Arrival,
            held.Wake ?? next.Wake
        )
        {
            IsThere = held.IsThere || next.IsThere,
        };

    /// <summary>A touch-and-go or stop-and-go past the threshold is a departure, down yet or not (7110.65 3-8-2).</summary>
    private static bool IsOptionPastTheThreshold(AircraftState other, ArrivalEstimate estimate) =>
        (estimate is { Leg: ArrivalLeg.Final, DistanceNm: 0 }) && (other.Phases?.CurrentPhase is TouchAndGoPhase or StopAndGoPhase);

    private static CrossingArrival ArrivalOf(AircraftState arrival, ArrivalEstimate estimate, CrossedRunway runway)
    {
        bool light = SameRunwaySeparation.ResolveSrsCategory(arrival) != SrsCategory.III;
        RollStart start = runway.Departure.Start;
        return new CrossingArrival(
            EarliestSeconds(arrival, estimate, runway),
            estimate.SecondsAtPresentSpeed,
            estimate.DistanceNm,
            runway.PassAfterRollSeconds,
            light
                ? null
                : SfoCutoffs.CrossingArrivalAtClearanceNm(
                    runway.Departure.Inputs.Runway,
                    runway.Runway,
                    inPosition: start is { InPosition: true, LiningUp: false }
                )
        );
    }

    /// <summary>
    /// The time to the landing threshold, or to the departure's path where that comes first. The estimate is to the point
    /// <see cref="LandingThreshold.DisplacementFt(RunwayInfo, AirportGroundLayout?)"/> down the runway from where the navdata starts it, even at
    /// Oakland's 33, which the navdata starts at its landing threshold. So what lies between the path and that same point is taken off it.
    /// </summary>
    private static double? EarliestSeconds(AircraftState arrival, ArrivalEstimate estimate, CrossedRunway runway)
    {
        double pathBeforeFt = LandingThreshold.DisplacementFt(runway.Runway, runway.Inputs.Layout) - runway.Crossing.AlongOtherFt;
        return (estimate.SecondsAtPresentSpeed is { } seconds) && (pathBeforeFt > 0)
            ? Math.Max(0, seconds - (pathBeforeFt / (arrival.GroundSpeed * GateTiming.KtSecondsToFt)))
            : estimate.SecondsAtPresentSpeed;
    }

    /// <summary>
    /// Of two arrivals of one aircraft the times of the one that leaves the departure less, with the larger of the two cut-offs; one with a
    /// number not known leaves none.
    /// </summary>
    internal static CrossingArrival Tighter(CrossingArrival? held, CrossingArrival next)
    {
        if (held is null)
        {
            return next;
        }

        CrossingArrival tighter = MarginSeconds(next) < MarginSeconds(held) ? next : held;
        return tighter with { CutoffNm = new[] { held.CutoffNm, next.CutoffNm }.Max() };
    }

    private static double MarginSeconds(CrossingArrival arrival) =>
        (arrival.EarliestSeconds - arrival.PassAfterRollSeconds) ?? double.NegativeInfinity;

    /// <summary>Of two uses ahead by one aircraft the one released later; one released too long ago is none.</summary>
    private static CrossingPreceding? Later(CrossingPreceding? held, CrossingPreceding? next)
    {
        if (next is not { ReleasedInSeconds: null or >= -KeptAfterReleaseSeconds })
        {
            return held;
        }

        return (held is null) || (ReleaseSeconds(next) > ReleaseSeconds(held)) ? next : held;
    }

    private static double ReleaseSeconds(CrossingPreceding ahead) => ahead.ReleasedInSeconds ?? double.PositiveInfinity;
}
