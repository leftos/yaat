using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

/// <summary>
/// What a pilot adds to the approach speed for the reported wind (<see cref="LandingWind"/>), by the kind of aircraft:
/// <list type="bullet">
/// <item>Airliner practice (jets, and turboprops that are not small; Boeing FCTM, Airbus FCOM, FSF ALAR 8.2): half the steady
/// headwind plus the whole gust.</item>
/// <item>Light aircraft (pistons, and small turboprops, <see cref="IsSmallTurboprop"/>): half the gust and nothing for the steady headwind
/// (Airplane Flying Handbook ch. 9, AIM Appendix 3).</item>
/// <item>Helicopters: nothing. The additive is a wing's stall margin; a helicopter pilot flies the closure rate he sees.</item>
/// </list>
/// The total is capped at 20 kt, a tailwind never subtracts, and a variable wind has a gust part but no headwind part.
/// </summary>
public static class ApproachWindAdditive
{
    /// <summary>Boeing FCTM / Airbus FCOM cap on the total wind additive.</summary>
    private const double MaxKts = 20.0;

    /// <summary>The largest maximum takeoff weight of a "small aircraft" (14 CFR 1.1).</summary>
    private const double SmallAircraftMaxTakeoffLb = 12_500.0;

    private const string LightWakeCategory = "L";

    private const double HeadwindShare = 0.5;
    private const double LightGustShare = 0.5;

    private enum Practice
    {
        Airliner,
        Light,
        Helicopter,
    }

    /// <summary>
    /// The whole additive, which makes Vapp of the approach speed. The runway heading is true, and so is the wind's direction in
    /// weather marked <see cref="WeatherProfile.WindDirectionsAreTrue"/>. Unmarked weather's magnetic number is read as it stands,
    /// as the rest of the flight model reads it (the declination error in the cosine is small for a wind anywhere near the runway
    /// axis).
    /// </summary>
    public static double Total(string aircraftType, AircraftCategory category, in LandingWind wind, double runwayTrueHeadingDeg)
    {
        Practice practice = PracticeOf(aircraftType, category);
        return Math.Min(HeadwindPart(practice, wind, runwayTrueHeadingDeg) + GustPart(practice, wind), MaxKts);
    }

    /// <summary>
    /// The gust part alone, which is held to the flare and bled there; the steady-headwind part is already gone from the speed the
    /// flare starts at.
    /// </summary>
    public static double GustPart(string aircraftType, AircraftCategory category, in LandingWind wind) =>
        Math.Min(GustPart(PracticeOf(aircraftType, category), wind), MaxKts);

    private static double HeadwindPart(Practice practice, in LandingWind wind, double runwayTrueHeadingDeg) =>
        (practice == Practice.Airliner) && !wind.Variable
            ? HeadwindShare * Math.Max(0, WindInterpolator.HeadwindComponentKts(wind.DirectionDeg, wind.SpeedKts, runwayTrueHeadingDeg))
            : 0;

    private static double GustPart(Practice practice, in LandingWind wind) =>
        practice switch
        {
            Practice.Airliner => wind.GustExcessKts,
            Practice.Light => LightGustShare * wind.GustExcessKts,
            _ => 0,
        };

    /// <summary>
    /// At most <see cref="SmallAircraftMaxTakeoffLb"/> where the FAA data has the weight, which then decides alone. Without a weight
    /// the ICAO wake category stands in for it: L is small. With neither, not small.
    /// </summary>
    private static bool IsSmallTurboprop(string aircraftType) =>
        FaaAircraftDatabase.Get(aircraftType)?.MtowLb is { } weightLb
            ? weightLb <= SmallAircraftMaxTakeoffLb
            : AircraftTypeCatalog.WakeCategoryOf(AircraftState.NormalizedBaseType(aircraftType)) == LightWakeCategory;

    private static Practice PracticeOf(string aircraftType, AircraftCategory category) =>
        category switch
        {
            AircraftCategory.Piston => Practice.Light,
            AircraftCategory.Helicopter => Practice.Helicopter,
            AircraftCategory.Turboprop when IsSmallTurboprop(aircraftType) => Practice.Light,
            _ => Practice.Airliner,
        };
}
