using Yaat.Sim.Data.Airport;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Whether a departure cleared now has its separation from the next arrival to the same runway in time (7110.65 3-10-3.a.2), judged from
/// the latest start of its roll.
/// </summary>
internal static class ArrivalSpacing
{
    /// <summary>The paragraph an arrival block carries.</summary>
    private const string Rule = "3-10-3.a.2";

    /// <summary>How long after the start of the roll the separation is looked for.</summary>
    private const int HorizonSeconds = 180;

    /// <summary>The block an arrival makes. It has no opening time: it ends with the landing, which the arrival's own rollout then times.</summary>
    /// <param name="arrival">The arrival.</param>
    public static GateBlock Block(ArrivalEstimate arrival) => new(GateBlockKind.Arrival, arrival.Callsign, Rule, null);

    /// <summary>
    /// Seconds the clearance can still wait before <paramref name="arrival"/> closes the gate, negative when it is closed already: what is
    /// left of the arrival's time after the latest roll start, the time to the separation and
    /// <see cref="GateTiming.NextArrivalSpareSeconds"/>, or less where the airport has a cut-off distance (<see cref="SfoCutoffs"/>).
    /// Null, a closed gate, when the arrival's time cannot be measured or the departure never gets the separation.
    /// </summary>
    /// <param name="arrival">The arrival.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="start">Where its roll starts.</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static double? SpareSeconds(ArrivalEstimate arrival, AircraftState departure, RollStart start, GateInputs inputs)
    {
        SrsCategory category = SameRunwaySeparation.ResolveSrsCategory(inputs.Aircraft.First(aircraft => aircraft.Callsign == arrival.Callsign));
        if (
            (arrival is not { SecondsAtPresentSpeed: { } arrivalSeconds, DistanceNm: { } distanceNm })
            || (SecondsToSeparation(category, departure, start, inputs) is not { } separationSeconds)
        )
        {
            return null;
        }

        double spare = arrivalSeconds - start.LatestSeconds - separationSeconds - GateTiming.NextArrivalSpareSeconds;
        if ((category != SrsCategory.III) || (SfoCutoffs.ArrivalAtRollNm(inputs.Runway.AirportId) is not { } cutoffNm))
        {
            return spare;
        }

        double secondsToCutoff = (distanceNm <= 0) ? 0 : arrivalSeconds * (distanceNm - cutoffNm) / distanceNm;
        return Math.Min(spare, secondsToCutoff - start.LatestSeconds);
    }

    /// <summary>
    /// The first whole second of the roll at which the departure meets 3-10-3.a.2 at the landing threshold; null past
    /// <see cref="HorizonSeconds"/>.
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
