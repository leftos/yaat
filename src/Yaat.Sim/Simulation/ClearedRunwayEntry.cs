using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>
/// A place where an aircraft on the ground is cleared to enter a runway, however far it still is from there and whatever keeps it from going.
/// </summary>
/// <param name="At">The bar it enters by; where the aircraft is when no bar is known.</param>
/// <param name="Taxiway">The taxiway of that bar; null when it has no name or no bar is known.</param>
/// <param name="Crosses">Whether it is cleared across the runway, rather than to line up or take off on it.</param>
/// <param name="CanBeCancelled">
/// Whether there is a clearance to take back yet; false for an instruction the pilot has not acted on that may turn out to give one.
/// </param>
internal readonly record struct ClearedRunwayEntry(LatLon At, string? Taxiway, bool Crosses, bool CanBeCancelled)
{
    /// <summary>
    /// The entries onto <paramref name="runway"/> that <paramref name="aircraft"/> is cleared for, from the moment the clearance is given: those
    /// that can be cancelled first, and of each kind the nearest crossing first. One that waits for <paramref name="waitingPilot"/> to have gone
    /// is none of them, since he would wait for it in turn. In a solo room (<paramref name="isSoloRoom"/>) a taxi clears no crossing by itself.
    /// </summary>
    public static IReadOnlyList<ClearedRunwayEntry> Of(
        AircraftState aircraft,
        RunwayInfo runway,
        AirportGroundLayout layout,
        string waitingPilot,
        bool isSoloRoom
    ) =>
        aircraft.IsOnGround
        && (aircraft.Phases?.CurrentPhase is not (LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase))
        && NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(aircraft), runway.AirportId)
            ? [.. new RunwayEntryHomes(aircraft, runway, layout, waitingPilot, isSoloRoom).All()]
            : [];

    /// <summary>Whether the aircraft has gone past its bar on its way across the runway, or has not yet finished crossing it.</summary>
    public static bool IsCrossing(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase { RunwayId: { } crossed } => IsOf(crossed, runway),
            FollowingPhase follow => follow.CrossingClearedRunways.Any(cleared => cleared.Overlaps(runway.Id))
                && follow.HasEnteredRunway(aircraft, layout, runway.Id),
            TaxiingPhase => IsUnderWayFromTheStart(aircraft, runway, layout),
            RunwayExitPhase => IsRollingAcrossFromItsLahsoHold(aircraft, runway),
            _ => false,
        };

    /// <summary>The crossing of <paramref name="runway"/> the taxi route starts with, until it is over; null when it starts with none.</summary>
    internal static CrossingStart? CrossingFromTheStart(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        (aircraft is { Phases.CurrentPhase: TaxiingPhase, Ground.AssignedTaxiRoute: { } route })
        && (RunwayTailClearance.CrossingFromStart(aircraft, route, layout) is { Bar.TargetName: { } target } crossing)
        && IsOf(target, runway)
            ? crossing
            : null;

    internal static bool IsOf(string designator, RunwayInfo runway) => RunwayIdentifier.Parse(designator).Overlaps(runway.Id);

    /// <summary>One that stands at the bar its route starts with, its nose a little over the line, has not begun to cross.</summary>
    private static bool IsUnderWayFromTheStart(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        (CrossingFromTheStart(aircraft, runway, layout) is { } crossing)
        && !GroundWaitChain.StandsStill(aircraft)
        && (CrossingRunwayPhase.NosePastMarkingFt(aircraft, crossing.NearBar, crossing.AcrossDeg) > 0);

    /// <summary>
    /// Whether it rolls on along the runway it landed on towards <paramref name="runway"/>, which it held short of until it was cleared across.
    /// </summary>
    private static bool IsRollingAcrossFromItsLahsoHold(AircraftState aircraft, RunwayInfo runway)
    {
        if (
            (aircraft.Phases is not { LahsoHoldShort: null } phases)
            || !phases.Phases.Take(phases.CurrentIndex).Any(phase => (phase is RunwayHoldingPhase hold) && IsOf(hold.CrossingRunwayId, runway))
        )
        {
            return false;
        }

        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double rightNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading);
        double towardsRight = Math.Sin((aircraft.TrueHeading.Degrees - runway.TrueHeading.Degrees) * Math.PI / 180);
        return rightNm * towardsRight < 0;
    }
}
