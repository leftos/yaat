using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The arrival's call to ground once it is clear of the landing runway (AIM 4-3-21.c: change to ground control and
/// obtain a taxi clearance): "clear of runway 28R at W, taxi to gate 29", or "…, taxi to parking." with no spot named
/// when the layout has parking but none fits the arrival, or no taxi route reaches what it draws (the instructor
/// assigns one). Made from whichever idle phase the exit ends in — holding after the exit, or holding in position past a
/// parallel it had to cross first — to whichever position answers ground calls at the airport (an AI Ground, the solo
/// student, or an AI tower working the cab alone). While a separately staffed Local answers at the airport, the pilot stays
/// on the tower's frequency until sent to ground (AIM 4-3-14.c, 4-3-21.c: a <c>CT</c> to ground or a frequency change
/// approved); a combined cab needs no release. Nobody answering means the call waits, exactly like the parked aircraft's
/// ready-to-taxi call. After a MON to ground the pilot withholds the call, and makes it once if left unaddressed
/// (<see cref="MonitoringCall"/>). A pilot who gave up his takeoff (<see cref="AircraftGroundOps.RejectedTakeoff"/>) asks for taxi back to
/// his runway instead of parking.
/// </summary>
public static class TaxiInRequest
{
    /// <summary>A short pause after stopping before the pilot keys up.</summary>
    public const double DelaySeconds = 3.0;

    private static readonly ILogger Log = SimLog.CreateLogger("TaxiInRequest");

    /// <summary>Makes the call when it is due and someone answers; true when the request was recorded this tick.</summary>
    public static bool TryAnnounce(PhaseContext ctx, double phaseElapsedSeconds, string? runwayId, string? taxiway)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (!aircraft.Ground.AwaitingTaxiInCall || (phaseElapsedSeconds < DelaySeconds))
        {
            return false;
        }

        // The initial-contact transfer SOP (7110.65 §2-1-17) governs the airborne first call; an aircraft that has
        // landed is the cab's already, so the ground call is not gated on it.
        string? atAirportId = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (ctx.PilotContacts.ResolveFor(aircraft, "GND", atAirportId, ctx.ToEligibilityContext(), false) is not { } answering)
        {
            return false;
        }

        PilotAnsweringPosition? tower = ctx.PilotContacts.ResolveFor(aircraft, "TWR", atAirportId, ctx.ToEligibilityContext(), false);
        bool separateLocal = (tower is not null) && !SamePosition(tower, answering);
        if (separateLocal && !aircraft.Ground.ReleasedToGround)
        {
            return false;
        }

        return MonitoringCall.Make(ctx, answering, makesUnpromptedCall: true, () => AskForTaxi(ctx, answering, runwayId, taxiway));
    }

    /// <summary>
    /// The call itself, to <paramref name="answering"/>: for taxi back after a rejected takeoff, else naming the parking the arrival picked;
    /// none when the layout has none.
    /// </summary>
    private static bool AskForTaxi(PhaseContext ctx, PilotAnsweringPosition answering, string? runwayId, string? taxiway)
    {
        AircraftState aircraft = ctx.Aircraft;
        string facilityCallName = PilotResponder.ResolveAnsweringCallName(answering, "GND", "ground");
        if (aircraft.Ground.RejectedTakeoff is { } rejected)
        {
            PilotSpeechText taxiBack = PilotResponder.BuildTaxiBackRequest(aircraft, facilityCallName, rejected.Runway, taxiway);
            Transmit(ctx, answering, taxiBack, PilotRequestContext.Facility(facilityCallName));
            aircraft.Ground.RejectedTakeoff = null;
            Log.TaxiInAskedForTaxiBack(aircraft.Callsign, facilityCallName, rejected.Runway);
            return true;
        }

        string? parking = PickParking(ctx);
        if (LayoutHasNoParking(ctx, parking))
        {
            Log.TaxiInNoParkingInTheLayout(aircraft.Callsign);
            aircraft.Ground.AwaitingTaxiInCall = false;
            return false;
        }

        PilotSpeechText line = PilotResponder.BuildTaxiInRequest(aircraft, facilityCallName, runwayId, taxiway, parking);
        Transmit(ctx, answering, line, PilotRequestContext.TaxiIn(facilityCallName, parking));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TaxiInAskedForTaxiTo(aircraft.Callsign, facilityCallName, DescribeParking(parking));
        }
        return true;
    }

    private static void Transmit(PhaseContext ctx, PilotAnsweringPosition answering, PilotSpeechText line, PilotRequestContext request)
    {
        AircraftState aircraft = ctx.Aircraft;
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(aircraft, PilotPendingRequestKind.Taxi, ctx.ScenarioElapsedSeconds, line, request);
        answering.MarkInitialContact(aircraft);
        aircraft.Ground.AwaitingTaxiInCall = false;
        aircraft.Ground.ReleasedToGround = false;
    }

    /// <summary>The arrival's own pick of parking (salt 0), against the traffic and the airport's sidecar.</summary>
    private static string? PickParking(PhaseContext ctx) =>
        ArrivalParkingPicker.Pick(
            ctx.Aircraft,
            ctx.GroundLayout,
            ctx.ListAircraft?.Invoke() ?? [],
            0,
            NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty
        );

    /// <summary>
    /// No pick and no parking anywhere in the layout: nothing to ask for, so no call. A layout with parking but an empty
    /// pool still gets the call, naming no spot.
    /// </summary>
    private static bool LayoutHasNoParking(PhaseContext ctx, string? parking) =>
        (parking is null) && !ArrivalParkingPicker.HasParkingNames(ctx.GroundLayout);

    private static string DescribeParking(string? parking) => parking ?? "parking, no spot named";

    /// <summary>The same answering position under two hats (a student, or one AI position working the cab alone).</summary>
    private static bool SamePosition(PilotAnsweringPosition a, PilotAnsweringPosition b) =>
        (a.Agent == b.Agent) && string.Equals(a.PositionId, b.PositionId, StringComparison.Ordinal);
}

internal static partial class TaxiInRequestLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[TaxiIn] {Callsign}: no parking in the layout to ask for; no taxi-in call")]
    internal static partial void TaxiInNoParkingInTheLayout(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TaxiIn] {Callsign}: asked {Facility} for taxi back to runway {Runway}")]
    internal static partial void TaxiInAskedForTaxiBack(this ILogger logger, string callsign, string facility, string runway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TaxiIn] {Callsign}: asked {Facility} for taxi to {Parking}")]
    internal static partial void TaxiInAskedForTaxiTo(this ILogger logger, string callsign, string facility, string parking);
}
