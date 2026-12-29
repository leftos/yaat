using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Pilot;

/// <summary>
/// Proactive pilot transmissions that fire on simulator state alone (no controller command
/// to react to). Houses airborne-spawn check-ins, arrival approach requests, controlled-airspace
/// boundary holds, and pending-request follow-up reminders.
///
/// Each entry point is idempotent: it consults the aircraft's <see cref="AircraftState.HasMadeInitialContact"/>
/// (or feature-specific flag) so it fires once per logical event.
/// </summary>
public static class PilotProactive
{
    private static readonly ILogger Log = SimLog.CreateLogger("PilotProactive");

    /// <summary>
    /// The destinations already warned about for a missing field elevation (<see cref="LogMissingElevation"/>). Logging
    /// state only: no simulation decision reads it.
    /// </summary>
    private static readonly HashSet<string> WarnedMissingElevation = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per-aircraft, per-tick airborne-spawn check-in. Fires once when an aircraft is first
    /// observed airborne in solo-training mode and has not yet spoken to ATC. No-op when any
    /// gate fails: solo mode off, on the ground, already made initial contact, student
    /// position is GND or unknown, primary airport unknown, or the airport lookup returns null.
    /// On success, queues the check-in line into <see cref="AircraftState.PendingPilotTransmissions"/>
    /// and sets <see cref="AircraftState.HasMadeInitialContact"/> so subsequent ticks no-op, and puts the pilot on the
    /// student's frequency (<see cref="AircraftState.TunedPosition"/> null). A pilot tuned to a position that is neither the
    /// student's, an AI-staffed one, nor its own track owner, with no handoff to the student pending, holds the call instead:
    /// the instructor is warned once (<see cref="AircraftState.AirborneCheckInHeldWarned"/>) and the check-in stays owed.
    /// A pilot working an AI-staffed position waits with no warning (<see cref="IsWaitingOnAnAiPosition"/>): a departure the
    /// AI Tower will transfer, until that transfer about half a mile past the runway end (7110.65 §3-9-3.b.1), and a pilot on
    /// an AI-staffed radar position an AI controller's CT moved it to, until that position's own transfer puts it on the
    /// student's frequency or the aircraft is too far from its tower plan's runway for that position to still work it.
    /// A pilot told to leave whose contact still waits (<see cref="AircraftState.IsToldToLeave"/>) makes no call and draws no warning.
    /// A VFR check-in is recorded as a pending request (<see cref="RecordVfrCheckIn"/>): the Class B request it carries, else
    /// an initial-contact request the pilot re-calls once if the controller never answers. <paramref name="airspace"/>
    /// places the Class B ahead.
    /// </summary>
    public static void TickAirborneCheckIn(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup
    )
    {
        // A pilot told to leave opens no call, and is not warned as held: the pending contact retunes it.
        if (aircraft.IsToldToLeave || !IsAirborneCheckInDue(aircraft, scenario) || IsWaitingOnAnAiPosition(aircraft, scenario))
        {
            return;
        }

        bool held = IsHeldOffTheStudentsFrequency(aircraft, scenario);
        if (held && aircraft.AirborneCheckInHeldWarned)
        {
            return;
        }

        if (BuildAirborneCheckInLine(aircraft, scenario, airspace, airportLookup) is not { } line)
        {
            return;
        }

        if (held && (aircraft.TunedPosition is { } tuned))
        {
            LogAirborneCheckInHeld(aircraft.Callsign, tuned);
            aircraft.PendingWarnings.Add(HeldCheckInWarning(tuned, line));
            aircraft.AirborneCheckInHeldWarned = true;
            return;
        }

        CheckInWithTheStudent(aircraft, scenario, airspace, airportLookup, line);
    }

    /// <summary>The airborne check-in line, or null when the scenario has no primary airport position or there is nothing to say.</summary>
    private static PilotSpeechText? BuildAirborneCheckInLine(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup
    ) =>
        (PrimaryAirportPosition(scenario, airportLookup) is { } airportPos)
            ? PilotResponder.BuildAirborneCheckIn(aircraft, scenario, airportPos, airspace, airportLookup)
            : null;

    /// <summary>Makes the check-in: the pilot's initial call to the student, which puts it on the student's frequency.</summary>
    private static void CheckInWithTheStudent(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup,
        PilotSpeechText line
    )
    {
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: true);
        aircraft.HasMadeInitialContact = true;
        aircraft.TunedPosition = null;
        if (aircraft.FlightPlan.IsVfr)
        {
            RecordVfrCheckIn(aircraft, scenario, airspace, airportLookup, line);
        }
    }

    /// <summary>
    /// Records the VFR check-in <paramref name="line"/> as the aircraft's open request. One that asked for a Class B
    /// transition is that Class B's airspace-entry request, recorded as <see cref="TryRequestBravoClearance"/> records it, so
    /// the pilot does not ask for the same Class B again and the request's own follow-ups re-ask it. Any other is an
    /// initial-contact request (<see cref="PilotPendingRequestKind.InitialContact"/>) for the facility the pilot called.
    /// </summary>
    private static void RecordVfrCheckIn(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup,
        PilotSpeechText line
    )
    {
        if (PilotResponder.CheckInBravoEntry(aircraft, scenario, airspace) is { } crossing)
        {
            AirspaceVolume volume = crossing.Volume;
            PilotPendingRequest request = PilotRequestTracker.RecordRequest(
                aircraft,
                PilotPendingRequestKind.AirspaceEntry,
                scenario.ElapsedSeconds,
                line,
                PilotRequestContext.Airspace(AirspaceClass.Bravo, ImplicitBravoClearance.AreaName(volume), ResolveReference(crossing, airportLookup))
            );
            request.BravoWording = ImplicitBravoClearance.WordingFor(aircraft, volume.Ident, airspace, airportLookup);
            return;
        }

        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.InitialContact,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Facility(PilotResponder.AirborneCheckInFacilityCallName(scenario))
        );
    }

    /// <summary>Logs at Debug that the airborne check-in is held because the pilot is tuned to <paramref name="tuned"/>.</summary>
    private static void LogAirborneCheckInHeld(string callsign, TrackOwner tuned) => Log.AirborneCheckInHeldPilotTuned(callsign, tuned);

    /// <summary>
    /// The airborne check-in's gates before the line is built: solo mode, airborne, no initial contact yet, not traffic the
    /// tower still works (<see cref="IsTheTowersAirborneTraffic"/>), a non-GND student position, and the facility SOP allowing
    /// the call (<see cref="PilotInitialContactEligibility"/>).
    /// </summary>
    private static bool IsAirborneCheckInDue(AircraftState aircraft, SimScenarioState scenario)
    {
        if (!scenario.SoloTrainingMode)
        {
            return false;
        }

        if (aircraft.HasMadeInitialContact)
        {
            return false;
        }

        if (aircraft.IsOnGround)
        {
            return false;
        }

        if (IsTheTowersAirborneTraffic(aircraft, scenario.StudentPosition))
        {
            return false;
        }

        string? positionType = scenario.StudentPositionType;
        if (string.IsNullOrEmpty(positionType) || (positionType == "GND"))
        {
            return false;
        }

        return PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, scenario);
    }

    /// <summary>
    /// Whether the tower still works the aircraft, so the pilot makes no initial call to the student: traffic kept in the tower's
    /// pattern (<see cref="AfterRunway.Keep"/>) while it still flies it (<see cref="TowerCabPhases.IsStillFlyingThePattern"/>),
    /// whatever the pilot is tuned to; an arrival by its tower traffic role
    /// (<see cref="TowerTrafficRoles.RoleOf(AircraftState, TrackOwner)"/>) once on the tower's arrival side
    /// (<see cref="TowerCabPhases.IsArrivalSide"/>), since an aircraft on a three-mile final never makes an initial call to
    /// approach, even when a tower staffed by the AI answered its on-final call and the human student is the radar position
    /// (AIM 5-4-3.a); and a departure short of its transfer point (<see cref="HandToDepartureRule.IsPastTheTransferPoint"/>):
    /// a pattern exit until it is on its exit heading, a missed approach until past the landing threshold and 1/2 mile clear.
    /// With no tower plan, the tower's arrival side by phase (final, landing, pattern, go-around).
    /// </summary>
    private static bool IsTheTowersAirborneTraffic(AircraftState aircraft, TrackOwner? studentPosition)
    {
        if (aircraft.TowerPlan is not { } plan)
        {
            return TowerCabPhases.IsArrivalSide(aircraft.Phases?.EffectivePhase);
        }

        if (plan.AfterRunway == AfterRunway.Keep)
        {
            return TowerCabPhases.IsStillFlyingThePattern(aircraft.Phases);
        }

        return TowerTrafficRoles.RoleOf(aircraft, studentPosition) switch
        {
            TowerTrafficRole.Arrival => TowerCabPhases.IsArrivalSide(aircraft.Phases?.EffectivePhase),
            TowerTrafficRole.Departure => (plan.TransferAt != TransferAt.RunwayEndHalfMile)
                && !HandToDepartureRule.IsPastTheTransferPoint(aircraft, plan),
            _ => false,
        };
    }

    /// <summary>
    /// The instructor's warning for a held check-in: where the pilot is tuned (the position's callsign, or "another frequency"
    /// for <see cref="TrackOwner.Elsewhere"/>), then the check-in line it would have said, so it does not read as a call made.
    /// </summary>
    private static string HeldCheckInWarning(TrackOwner tuned, PilotSpeechText line)
    {
        string where = tuned.IsSamePositionByCallsign(TrackOwner.Elsewhere) ? "another frequency" : tuned.Callsign;
        return $"check-in held, tuned to {where}: {line.Terminal}";
    }

    /// <summary>The scenario's primary airport position, or null when the scenario names none or the lookup does not know it.</summary>
    private static LatLon? PrimaryAirportPosition(SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        string? primaryAirport = scenario.PrimaryAirportId;
        return string.IsNullOrEmpty(primaryAirport) ? null : airportLookup(primaryAirport);
    }

    /// <summary>
    /// Whether the pilot is working an AI-staffed position and the check-in waits, with no warning: the expected handoff, not a
    /// fault. Either the AI Tower will transfer it (<see cref="IsAwaitingTheAiTowersTransfer"/>), or an AI controller's CT moved
    /// it to an AI-staffed radar position that could still work it (<see cref="IsAwaitingTheAiRadarTransfer"/>). A pilot
    /// auto-tracked to an AI-owned track was moved by no CT and keeps the SOP-gated check-in.
    /// </summary>
    private static bool IsWaitingOnAnAiPosition(AircraftState aircraft, SimScenarioState scenario) =>
        (TunedAiPosition(aircraft, scenario.PilotContacts) is { } tuned)
        && (
            IsAwaitingTheAiRadarTransfer(aircraft, tuned.Owner, scenario.StudentPosition)
            || IsAwaitingTheAiTowersTransfer(aircraft, tuned.Owner, tuned.AirportIds, scenario.StudentPosition)
        );

    /// <summary>
    /// Whether the pilot, moved by an AI controller's CT (<see cref="AircraftState.TunedByAiTransfer"/>) to the AI-staffed
    /// radar position <paramref name="owner"/>, waits for that position's own transfer to the student: only while the position
    /// could still work it, a departure by its tower traffic role within <see cref="HandToDepartureRule.WatchRadiusNm"/> of its
    /// plan's runway (<see cref="AircraftState.TowerPlan"/>), since no position's airspace is known here. Past that, or in any
    /// other role, the pilot checks in with the student.
    /// </summary>
    private static bool IsAwaitingTheAiRadarTransfer(AircraftState aircraft, TrackOwner owner, TrackOwner? studentPosition) =>
        aircraft.TunedByAiTransfer
        && DeparturePosition.IsRadar(owner.Callsign)
        && (TowerTrafficRoles.RoleOf(aircraft, studentPosition) == TowerTrafficRole.Departure)
        && (aircraft.TowerPlan is { } plan)
        && (HandToDepartureRule.ClearOfRunwayNm(aircraft, plan.Runway) < HandToDepartureRule.WatchRadiusNm);

    /// <summary>
    /// Whether the pilot, tuned to the AI-staffed tower <paramref name="tower"/> answering for <paramref name="airportIds"/>,
    /// waits for its transfer of communications to the student about half a mile past the runway end (7110.65 §3-9-3.b.1): a
    /// departure that tower transfers (<see cref="HandToDepartureRule.IsTransferredDepartureType"/>), under a plan for one of its
    /// airports' runways and still inside its watch radius, whatever its phase (<see cref="HandToDepartureRule.WatchableDepartureRunway"/>).
    /// An airborne spawn, or a departure past the watch radius with no transfer, checks in as before.
    /// </summary>
    private static bool IsAwaitingTheAiTowersTransfer(
        AircraftState aircraft,
        TrackOwner tower,
        IReadOnlyList<string> airportIds,
        TrackOwner? studentPosition
    ) =>
        (AtcPositionTypeClassifier.Classify(tower.Callsign) is "TWR")
        && HandToDepartureRule.IsTransferredDepartureType(aircraft, studentPosition)
        && (HandToDepartureRule.WatchableDepartureRunway(aircraft, airportIds) is not null);

    /// <summary>
    /// The AI-staffed roster entry the pilot is tuned to, matched by callsign: its owner and the airports it answers for; null
    /// when the pilot is tuned elsewhere or to the student.
    /// </summary>
    private static (TrackOwner Owner, IReadOnlyList<string> AirportIds)? TunedAiPosition(AircraftState aircraft, PilotContactRoster contacts)
    {
        if (aircraft.TunedPosition is not { } tuned)
        {
            return null;
        }

        foreach (PilotAnsweringPosition position in contacts.Positions)
        {
            if ((position.Agent != PilotAnsweringAgent.Student) && (position.Owner is { } owner) && tuned.IsSamePositionByCallsign(owner))
            {
                return (owner, position.AirportIds);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the airborne check-in is held because the pilot is on another frequency: tuned away from the student, not to an
    /// AI-staffed position, not to its own track owner (whose transfer to the student the SOP gate already allowed), and with no
    /// handoff to the student pending (a pending handoff makes the call, which retunes the pilot).
    /// </summary>
    private static bool IsHeldOffTheStudentsFrequency(AircraftState aircraft, SimScenarioState scenario)
    {
        if (!aircraft.IsTunedAwayFrom(scenario.StudentPosition) || PilotResponder.IsTunedToAiStaffedPosition(aircraft, scenario.PilotContacts))
        {
            return false;
        }

        if ((aircraft.Track.Owner is { } owner) && (aircraft.TunedPosition?.IsSamePositionByCallsign(owner) == true))
        {
            return false;
        }

        return !((scenario.StudentPosition is { } student) && (aircraft.Track.HandoffPeer?.MatchesPosition(student) == true));
    }

    public static void TickArrivalApproachRequest(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        if (!scenario.SoloTrainingMode)
        {
            return;
        }

        if (aircraft.IsOnGround)
        {
            return;
        }

        if (aircraft.FlightPlan.IsVfr)
        {
            return;
        }

        if (!aircraft.HasMadeInitialContact)
        {
            return;
        }

        // A capped request (a request for lower that used up its re-asks) does not hold the approach request back, which
        // replaces it; a capped approach request still holds back asking it again.
        if ((aircraft.PendingPilotRequest is { IsOpen: true } open) && (open.BlocksOtherCalls || (open.Kind == PilotPendingRequestKind.Approach)))
        {
            return;
        }

        if (aircraft.PendingPilotTransmissions.Count > 0)
        {
            return;
        }

        // A held (deferred) approach clearance is an approach too, and a pilot the controller told what approach to expect
        // has an assignment; the scenario's seeded expected approach is not one (GitHub #1380).
        if (HasApproachAssignment(aircraft))
        {
            return;
        }

        if (aircraft.Phases?.LandingClearance is not null)
        {
            return;
        }

        string? destination = !string.IsNullOrWhiteSpace(aircraft.FlightPlan.Destination)
            ? aircraft.FlightPlan.Destination
            : scenario.PrimaryAirportId;
        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        LatLon? destinationPosition = airportLookup(destination);
        if (destinationPosition is null)
        {
            return;
        }

        double distanceNm = GeoMath.DistanceNm(destinationPosition.Value, aircraft.Position);
        if (distanceNm > 10.0)
        {
            return;
        }

        string? positionType = scenario.StudentPositionType;
        if (string.IsNullOrWhiteSpace(positionType))
        {
            return;
        }

        if (positionType is "GND" or "TWR")
        {
            return;
        }

        string facilityCallName = PilotResponder.ResolveStudentFacilityCallName(
            scenario,
            positionType,
            positionType == "CTR" ? "center" : "approach"
        );
        // The pilot does not speak a runway (ATC assigns it), but the pending-request context still
        // tracks the planned landing runway for follow-up matching.
        string? runwayId = aircraft.Procedure.DestinationRunway ?? aircraft.Phases?.AssignedRunway?.Designator;
        PilotSpeechText line = PilotResponder.BuildArrivalApproachRequest(aircraft);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Approach,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Runway(runwayId, facilityCallName)
        );
    }

    /// <summary>The descent profile's gradient: 300 ft per NM, the top of the range controllers plan on (7110.65 4-8-1.h.2(a) NOTE).</summary>
    private const double ProfileFtPerNm = 300.0;

    /// <summary>How far above the profile a pilot no controller has given a descent asks for lower.</summary>
    private const double FirstRequestAboveProfileFt = 1000.0;

    /// <summary>
    /// How far above the profile a pilot asks for lower after a descent clearance (the 2,000 ft band), and when it asks
    /// again after an unanswered request asked in the 1,000 ft band used up its re-asks.
    /// </summary>
    private const double StepDownRequestAboveProfileFt = 2000.0;

    /// <summary>The least time after a descent clearance (<see cref="AircraftState.DescentClearedAtSeconds"/>) before the pilot asks again.</summary>
    private const double StepDownWaitSeconds = 180.0;

    /// <summary>
    /// The least time after the last repeat of a capped request for lower, or after the PA that denied it
    /// (<c>PilotRequestTracker.RememberDescentDeny</c>), before it re-opens, once in the 2,000 ft band.
    /// </summary>
    private const double CappedRequestReopenWaitSeconds = 120.0;

    /// <summary>
    /// The straight-line distance from the destination field within which the pilot never asks for lower: the approach
    /// request takes over. A judgement call: FAA publications are silent on it; 10 NM matches the approach-request radius
    /// (<see cref="TickArrivalApproachRequest"/>).
    /// </summary>
    private const double NoDescentRequestWithinNm = 10.0;

    /// <summary>
    /// The height above the destination field elevation at or below which the pilot never asks for lower. A judgement
    /// call: FAA publications are silent on it; it pairs with <see cref="NoDescentRequestWithinNm"/>.
    /// </summary>
    private const double NoDescentRequestBelowFieldPlusFt = 3000.0;

    /// <summary>The altitude below which the 250 KIAS limit applies (14 CFR 91.117(a)).</summary>
    private const double SpeedLimitAltitudeFt = 10000.0;

    /// <summary>The speed limit below <see cref="SpeedLimitAltitudeFt"/>.</summary>
    private const double SpeedLimitKts = 250.0;

    /// <summary>The track a descent adds to slow to <see cref="SpeedLimitKts"/> when it crosses <see cref="SpeedLimitAltitudeFt"/> faster.</summary>
    private const double SpeedLimitSlowdownNm = 10.0;

    /// <summary>
    /// An IFR arrival with no descent clearance in force asks the radar student "request lower" once it is
    /// <see cref="FirstRequestAboveProfileFt"/> above its descent profile (<see cref="DescentProfileFt"/>), at once when
    /// it is already past that (a late handoff). After any descent clearance
    /// (<see cref="AircraftState.DescentClearedAtSeconds"/>) it asks again only <see cref="StepDownWaitSeconds"/> after
    /// it and <see cref="StepDownRequestAboveProfileFt"/> above the profile. The pilot never leaves its altitude on its
    /// own: this only records the request, which <see cref="PilotRequestTracker"/> re-asks and any descent clearance
    /// answers. An unanswered request asked in the 1,000 ft band that used up its re-asks stays open and silent until the
    /// aircraft is <see cref="StepDownRequestAboveProfileFt"/> above the profile, when it is asked once afresh
    /// (<see cref="PilotPendingRequest.ReopenedAfterCap"/>); one asked from 2,000 ft or more above the profile is never
    /// re-opened. A PA that denies the request caps it the same way, the wait counted from the deny
    /// (<c>PilotRequestTracker.RememberDescentDeny</c>).
    /// The aircraft remembers the cap (<see cref="AircraftState.DescentRequestCap"/>), so a request that replaces a capped
    /// one does not reset it; only a descent clearance does. Never within <see cref="NoDescentRequestWithinNm"/> of the
    /// field or at or below
    /// <see cref="NoDescentRequestBelowFieldPlusFt"/> above it (<see cref="IsInsideDescentRequestFloor"/>). Solo only,
    /// like <see cref="TickArrivalApproachRequest"/>.
    /// </summary>
    public static void TickDescentRequest(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        // The aircraft's memory of a capped request for lower, kept when another request replaces it: the one re-open, in
        // the 2,000 ft band, or nothing once that is spent. An open uncapped request holds the pilot back (IsFreeToCall).
        DescentRequestCap cap = aircraft.DescentRequestCap;
        bool reopen = (cap == DescentRequestCap.Reopenable);
        if (
            (cap == DescentRequestCap.Spent)
            || (reopen && !IsCappedRequestReopenWaitOver(aircraft, scenario.ElapsedSeconds))
            || !IsAskForLowerEligible(aircraft, scenario, airportLookup)
            || (ResolveDescentDestination(aircraft, airportLookup) is not { } destination)
        )
        {
            return;
        }

        double aboveFt = aircraft.Altitude - DescentProfileFt(aircraft, destination.Position, destination.ElevationFt);
        double thresholdFt = RequestThresholdAboveProfileFt(aircraft, scenario.ElapsedSeconds, reopen);
        if (aboveFt < thresholdFt)
        {
            return;
        }

        string facilityCallName = StudentRadarFacilityCallName(scenario);
        PilotSpeechText line = PilotResponder.BuildDescentRequest(aircraft, facilityCallName);
        LogDescentRequest(aircraft.Callsign, aboveFt, thresholdFt, reopen);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Descent,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Facility(facilityCallName)
        );
        request.ReopenedAfterCap = reopen;
        // The band is the height above the profile the pilot asks from, not the threshold it crossed.
        request.AskedInStepDownBand = (aboveFt >= StepDownRequestAboveProfileFt);
        if (reopen)
        {
            aircraft.DescentRequestCap = DescentRequestCap.Spent;
        }
    }

    /// <summary>Logs at Debug that the pilot requests lower, with its height above the profile and the threshold it crossed.</summary>
    private static void LogDescentRequest(string callsign, double aboveFt, double thresholdFt, bool reopen) =>
        Log.RequestLowerFtAboveTheProfile(callsign, aboveFt, thresholdFt, reopen);

    /// <summary>
    /// Whether <see cref="CappedRequestReopenWaitSeconds"/> have passed since the last repeat of the aircraft's capped
    /// request for lower, or since the PA that denied it (<see cref="AircraftState.DescentRequestCappedAtSeconds"/>).
    /// </summary>
    private static bool IsCappedRequestReopenWaitOver(AircraftState aircraft, double nowSeconds) =>
        (aircraft.DescentRequestCappedAtSeconds is { } cappedAt) && ((nowSeconds - cappedAt) >= CappedRequestReopenWaitSeconds);

    /// <summary>
    /// Whether the pilot may ask for lower now: the gates of <see cref="IsDescentRequestEligible"/> (a capped request does
    /// not hold it back) and no reason not to ask (<see cref="ShouldNotAskForLower"/>).
    /// </summary>
    private static bool IsAskForLowerEligible(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup) =>
        IsDescentRequestEligible(aircraft, scenario) && !ShouldNotAskForLower(aircraft, scenario.StudentPosition, airportLookup);

    /// <summary>
    /// How far above the profile the pilot must be to ask now: <see cref="FirstRequestAboveProfileFt"/>, or
    /// <see cref="StepDownRequestAboveProfileFt"/> after a descent clearance or for a re-opened request
    /// (<paramref name="reopen"/>), and never (infinity) inside the wait after a descent clearance.
    /// </summary>
    private static double RequestThresholdAboveProfileFt(AircraftState aircraft, double nowSeconds, bool reopen)
    {
        if (aircraft.DescentClearedAtSeconds is { } clearedAt)
        {
            return ((nowSeconds - clearedAt) < StepDownWaitSeconds) ? double.PositiveInfinity : StepDownRequestAboveProfileFt;
        }

        return reopen ? StepDownRequestAboveProfileFt : FirstRequestAboveProfileFt;
    }

    /// <summary>
    /// Whether the aircraft is inside the floor below which the pilot never asks for lower: within
    /// <see cref="NoDescentRequestWithinNm"/> straight-line of its filed destination, or at or below the field elevation
    /// plus <see cref="NoDescentRequestBelowFieldPlusFt"/>. The field's position comes from
    /// <paramref name="airportLookup"/> (the engine's, as for the profile) and its elevation from the navdata. False with
    /// no destination or no position for it; the altitude half needs the field elevation.
    /// </summary>
    internal static bool IsInsideDescentRequestFloor(AircraftState aircraft, Func<string, LatLon?> airportLookup)
    {
        string destination = aircraft.FlightPlan.Destination;
        if (string.IsNullOrWhiteSpace(destination) || (airportLookup(destination) is not { } field))
        {
            return false;
        }

        if (GeoMath.DistanceNm(field, aircraft.Position) <= NoDescentRequestWithinNm)
        {
            return true;
        }

        // A guard: reached only when a STAR altitude ahead pulls the profile below field + 3,000 ft beyond 10 NM; no
        // procedure in today's navdata does.
        return (NavigationDatabase.Instance.GetAirportElevation(destination) is { } elevationFt)
            && (aircraft.Altitude <= (elevationFt + NoDescentRequestBelowFieldPlusFt));
    }

    /// <summary>
    /// An IFR aircraft with no clearance beyond its destination asks the radar student for further clearance about
    /// <see cref="FlightPhysics.FurtherClearanceRequestMinutes"/> before the airport, and on reaching it reports holding
    /// there and records the re-ask <see cref="PilotRequestTracker"/> repeats until a lateral clearance moves it on.
    /// Solo only, like <see cref="TickDescentRequest"/>. A pilot tuned away from the student's frequency says neither the
    /// request nor the holding report, and asks as soon as it is retuned.
    /// </summary>
    public static void TickFurtherClearanceRequest(AircraftState aircraft, SimScenarioState scenario)
    {
        if (aircraft.Phases?.CurrentPhase is HoldingPatternPhase { IsClearanceLimitHold: true } hold)
        {
            ReportHoldingAtClearanceLimit(aircraft, scenario, hold);
            return;
        }

        if (
            !FlightPhysics.IsLastTargetTheClearanceLimit(aircraft)
            || !IsDescentRequestEligible(aircraft, scenario)
            || aircraft.IsTunedAwayFrom(scenario.StudentPosition)
        )
        {
            return;
        }

        NavigationTarget direct = aircraft.Targets.NavigationRoute[0];
        if (MinutesToCallAt(aircraft, direct) is not { } minutes)
        {
            return;
        }

        string facilityCallName = StudentRadarFacilityCallName(scenario);
        PilotSpeechText line = PilotResponder.BuildFurtherClearanceRequest(aircraft, facilityCallName, direct.Name, minutes);
        Log.RequestFurtherClearanceMinAhead(aircraft.Callsign, direct.Name, minutes);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.FurtherClearance,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Facility(facilityCallName)
        );
    }

    /// <summary>
    /// How long after levelling below a SID leg's altitude under a controller's own altitude the pilot waits before it asks for
    /// higher (the owner's ruling); a PDC/TDLS hold asks on levelling.
    /// </summary>
    private const double RequestHigherAfterControllerAltitudeSeconds = 60.0;

    /// <summary>
    /// A SID departure levelled below the altitude that ends its heading or course leg keeps the heading and asks the radar
    /// student once for higher (AIM 5-2-9.e.1, 5-2-9.h.10, 4-4-10.a; <see cref="DepartureProcedurePhase.LevelledBelowAltitudeLegEnd"/>):
    /// on levelling under the SID's PDC/TDLS initial altitude, <see cref="RequestHigherAfterControllerAltitudeSeconds"/> after
    /// levelling under a controller's own altitude. Fire and forget: no request is recorded, so nothing re-asks it. Solo only, like
    /// <see cref="TickFurtherClearanceRequest"/>; a pilot tuned away from the student's frequency asks once it is retuned.
    /// </summary>
    public static void TickRequestHigher(AircraftState aircraft, SimScenarioState scenario)
    {
        if (
            (aircraft.Phases?.CurrentPhase is not DepartureProcedurePhase { RequestHigherMade: false } phase)
            || (phase.LevelledBelowAltitudeLegEnd(aircraft) is not { } level)
            || (!NoteLevelOffAndMayAskHigher(aircraft, scenario, phase, level))
        )
        {
            return;
        }

        string facilityCallName = StudentRadarFacilityCallName(scenario);
        PilotSpeechText line = PilotResponder.BuildRequestHigher(aircraft, facilityCallName, level);
        Log.LevelBelowTheLegSRequest(aircraft.Callsign, level.LevelFt, level.UntilFt);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        phase.RequestHigherMade = true;
    }

    /// <summary>
    /// Stamps the level-off under a controller's own altitude on the phase the first time it is seen (the wait runs from the
    /// level-off, whatever holds the call back meanwhile), then whether the pilot may ask for higher now: the request is due
    /// (<see cref="IsRequestHigherDue"/>), the pilot is free to call the radar student, and it is tuned to the student.
    /// </summary>
    private static bool NoteLevelOffAndMayAskHigher(
        AircraftState aircraft,
        SimScenarioState scenario,
        DepartureProcedurePhase phase,
        DepartureProcedurePhase.LevelOffBelowLegEnd level
    )
    {
        if (!level.HeldBySidHold)
        {
            phase.ControllerLevelOffSeconds ??= scenario.ElapsedSeconds;
        }

        return IsRequestHigherDue(phase, level, scenario.ElapsedSeconds)
            && IsDescentRequestEligible(aircraft, scenario)
            && (!aircraft.IsTunedAwayFrom(scenario.StudentPosition));
    }

    /// <summary>
    /// Whether the request for higher is due: at once under a PDC/TDLS hold; under a controller's own altitude once
    /// <see cref="RequestHigherAfterControllerAltitudeSeconds"/> have passed since the level-off stamped on the phase
    /// (<see cref="DepartureProcedurePhase.ControllerLevelOffSeconds"/>). Reads state only.
    /// </summary>
    private static bool IsRequestHigherDue(DepartureProcedurePhase phase, DepartureProcedurePhase.LevelOffBelowLegEnd level, double nowSeconds) =>
        level.HeldBySidHold
        || ((phase.ControllerLevelOffSeconds is { } levelledAt) && ((nowSeconds - levelledAt) >= RequestHigherAfterControllerAltitudeSeconds));

    /// <summary>
    /// The whole minutes the pilot names when it asks for further clearance now: null beyond
    /// <see cref="FlightPhysics.FurtherClearanceRequestMinutes"/> of the airport, and under a minute out, where the holding
    /// report on arrival carries the request.
    /// </summary>
    private static int? MinutesToCallAt(AircraftState aircraft, NavigationTarget direct)
    {
        if (aircraft.GroundSpeed < 1)
        {
            return null;
        }

        double minutes = FlightPhysics.MinutesTo(aircraft, direct.Position);
        if ((minutes > FlightPhysics.FurtherClearanceRequestMinutes) || (minutes < 1.0))
        {
            return null;
        }

        return (int)Math.Round(minutes, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Once per clearance-limit hold: the holding report, and the request for further clearance recorded for re-asking.
    /// An open request does not hold the report back. A pilot tuned away from the student's frequency holds the report
    /// until it is retuned.
    /// </summary>
    private static void ReportHoldingAtClearanceLimit(AircraftState aircraft, SimScenarioState scenario, HoldingPatternPhase hold)
    {
        bool mayReport =
            !hold.ClearanceLimitReported
            && scenario.SoloTrainingMode
            && IsRadarStudent(scenario.StudentPositionType)
            && IsAirborneIfrInContact(aircraft)
            && (aircraft.PendingPilotTransmissions.Count == 0)
            && !aircraft.IsTunedAwayFrom(scenario.StudentPosition);
        if (!mayReport)
        {
            return;
        }

        string facilityCallName = StudentRadarFacilityCallName(scenario);
        PilotSpeechText report = PilotResponder.BuildHoldingAtClearanceLimitReport(aircraft, facilityCallName, hold.FixName);
        PilotSpeechText reask = PilotResponder.BuildHoldingFurtherClearanceRequest(aircraft, facilityCallName, hold.FixName);
        Log.ReportsHoldingOver(aircraft.Callsign, hold.FixName);
        PilotResponder.QueueSoloPilotTransmission(aircraft, report, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.FurtherClearance,
            scenario.ElapsedSeconds,
            reask,
            PilotRequestContext.Facility(facilityCallName)
        );
        hold.ClearanceLimitReported = true;
    }

    /// <summary>How the pilot addresses the radar student: its radio name, else "center" or "approach" by position type.</summary>
    private static string StudentRadarFacilityCallName(SimScenarioState scenario)
    {
        string positionType = scenario.StudentPositionType!;
        return PilotResponder.ResolveStudentFacilityCallName(scenario, positionType, positionType == "CTR" ? "center" : "approach");
    }

    /// <summary>
    /// Whether the aircraft still waits on a clearance beyond its destination: flying to its clearance limit (the direct,
    /// or a route end at the destination) or holding there. <see cref="PilotRequestTracker"/> reads it to close an open
    /// request for further clearance as moot.
    /// </summary>
    internal static bool IsAwaitingFurtherClearance(AircraftState aircraft) =>
        FlightPhysics.IsLastTargetTheClearanceLimit(aircraft)
        || (aircraft.Phases?.CurrentPhase is HoldingPatternPhase { IsClearanceLimitHold: true });

    /// <summary>
    /// Whether the pilot may make a new call now: solo training with a radar student, an airborne IFR aircraft whose
    /// check-in the controller has acknowledged, nothing queued to say and no request open that holds its calls back
    /// (<see cref="IsFreeToCall"/>).
    /// </summary>
    private static bool IsDescentRequestEligible(AircraftState aircraft, SimScenarioState scenario) =>
        IsInContactWithRadarStudent(aircraft, scenario) && IsFreeToCall(aircraft);

    /// <summary>Solo training with a radar student, and an airborne IFR aircraft whose check-in the controller has acknowledged.</summary>
    private static bool IsInContactWithRadarStudent(AircraftState aircraft, SimScenarioState scenario) =>
        scenario.SoloTrainingMode && IsRadarStudent(scenario.StudentPositionType) && IsAirborneIfrInContact(aircraft);

    /// <summary>Whether the student works a radar position: approach, departure or center, not ground or tower.</summary>
    private static bool IsRadarStudent(string? positionType) => !string.IsNullOrWhiteSpace(positionType) && (positionType is not ("GND" or "TWR"));

    /// <summary>Whether the aircraft is an airborne IFR flight whose check-in the controller has acknowledged.</summary>
    private static bool IsAirborneIfrInContact(AircraftState aircraft) =>
        !aircraft.IsOnGround && !aircraft.FlightPlan.IsVfr && aircraft.HasMadeInitialContact && aircraft.HasControllerAcknowledgedInitialContact;

    /// <summary>
    /// Whether the pilot has nothing queued to say and no request open that holds its calls back: a capped request
    /// (<see cref="PilotPendingRequest.BlocksOtherCalls"/>) does not.
    /// </summary>
    private static bool IsFreeToCall(AircraftState aircraft) =>
        (aircraft.PendingPilotRequest is not { BlocksOtherCalls: true }) && (aircraft.PendingPilotTransmissions.Count == 0);

    /// <summary>
    /// The filed destination's position and field elevation, or null with no destination filed, no position for it, or
    /// (logged as a warning) no elevation for it.
    /// </summary>
    private static (LatLon Position, double ElevationFt)? ResolveDescentDestination(AircraftState aircraft, Func<string, LatLon?> airportLookup)
    {
        string destination = aircraft.FlightPlan.Destination;
        if (string.IsNullOrWhiteSpace(destination) || (airportLookup(destination) is not { } position))
        {
            return null;
        }

        if (NavigationDatabase.Instance.GetAirportElevation(destination) is not { } elevationFt)
        {
            LogMissingElevation(aircraft.Callsign, destination);
            return null;
        }

        return (position, elevationFt);
    }

    /// <summary>
    /// Logs a destination with no field elevation as a warning the first time it is seen, at Debug after. The set is
    /// logging state only: it touches no simulation state, so it cannot change a replay.
    /// </summary>
    private static void LogMissingElevation(string callsign, string destination)
    {
        bool first;
        lock (WarnedMissingElevation)
        {
            first = WarnedMissingElevation.Add(destination);
        }

        if (first)
        {
            Log.NoFieldElevationForDestinationNo(callsign, destination);
        }
        else
        {
            Log.NoFieldElevationForDestinationNo2(callsign, destination);
        }
    }

    /// <summary>
    /// Whether the pilot has no reason to ask for lower, or to repeat an open request for it: a descent is authorised or
    /// queued (<see cref="DescentAuthorized"/>), a climb is in progress or cleared (<see cref="IsClimbingOrDeparting"/>),
    /// the aircraft is off the student's work (<see cref="IsOffTheStudentsWork"/>), or it is inside the floor near the
    /// field (<see cref="IsInsideDescentRequestFloor"/>), where the approach request takes over.
    /// <see cref="PilotRequestTracker"/> reads it to close an open request as moot. <paramref name="studentPosition"/> is
    /// the student's position, against which the pilot's tuned position is read; <paramref name="airportLookup"/> places
    /// the destination for the floor.
    /// </summary>
    internal static bool ShouldNotAskForLower(AircraftState aircraft, TrackOwner? studentPosition, Func<string, LatLon?> airportLookup) =>
        DescentAuthorized(aircraft)
        || IsClimbingOrDeparting(aircraft)
        || IsOffTheStudentsWork(aircraft, studentPosition)
        || IsInsideDescentRequestFloor(aircraft, airportLookup);

    /// <summary>An assigned altitude above it, a climb via, or an initial-climb or departure-procedure phase.</summary>
    private static bool IsClimbingOrDeparting(AircraftState aircraft) =>
        ((aircraft.Targets.AssignedAltitude is { } assigned) && (assigned > aircraft.Altitude + FlightPhysics.AltitudeSnapFt))
        || (aircraft.Procedure.ClimbViaTargetFt is not null)
        || (aircraft.Phases?.CurrentPhase is InitialClimbPhase or DepartureProcedurePhase);

    /// <summary>Off the student's frequency, holding, or cleared to land.</summary>
    private static bool IsOffTheStudentsWork(AircraftState aircraft, TrackOwner? studentPosition) =>
        aircraft.IsTunedAwayFrom(studentPosition)
        || (aircraft.Phases?.CurrentPhase is HoldingPatternPhase)
        || (aircraft.Phases?.LandingClearance is not null);

    /// <summary>
    /// Whether a descent is already authorised or waiting to be applied, so the pilot has no reason to ask: an assigned
    /// altitude below it, a descend via, a controller's crossing on the route, an active or deferred approach clearance,
    /// or a vertical command still queued behind a condition or a pilot-reaction delay.
    /// </summary>
    private static bool DescentAuthorized(AircraftState aircraft) =>
        ((aircraft.Targets.AssignedAltitude is { } assigned) && (assigned < aircraft.Altitude - FlightPhysics.AltitudeSnapFt))
        || aircraft.Procedure.StarViaMode
        || aircraft.Targets.NavigationRoute.Exists(t => t.AltitudeRestriction is { Source: CifpAltitudeRestrictionSource.Atc })
        || HasApproachClearance(aircraft)
        || HasQueuedVerticalCommand(aircraft);

    /// <summary>
    /// Whether the aircraft holds an approach clearance: an active one, or a deferred one held until the STAR delivers it to
    /// the approach (<see cref="AircraftApproachState.PendingClearance"/>).
    /// </summary>
    public static bool HasApproachClearance(AircraftState aircraft) =>
        (aircraft.Phases?.ActiveApproach is not null) || (aircraft.Approach.PendingClearance is not null);

    /// <summary>
    /// Whether the aircraft has an approach assignment: an approach clearance, active or held, or a controller's EAPP
    /// (<see cref="AircraftState.ExpectedApproachAdvisedAtSeconds"/>). The scenario's seeded expected approach is not one.
    /// </summary>
    private static bool HasApproachAssignment(AircraftState aircraft) =>
        HasApproachClearance(aircraft) || (aircraft.ExpectedApproachAdvisedAtSeconds is not null);

    /// <summary>
    /// Whether a vertical command waits to be applied: in a queued block not yet applied (an <c>AT</c> condition), or in a
    /// deferred dispatch (a pilot-reaction delay or a <c>WAIT</c>).
    /// </summary>
    private static bool HasQueuedVerticalCommand(AircraftState aircraft)
    {
        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (!block.IsApplied && !block.TriggerMissed && (block.ParsedCommands is { } commands) && commands.Exists(IsVertical))
            {
                return true;
            }
        }

        foreach (DeferredDispatch deferred in aircraft.DeferredDispatches)
        {
            if (deferred.Payload.Blocks.Any(b => b.Commands.Any(IsVertical)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsVertical(ParsedCommand command) =>
        (CommandDescriber.GetQueuedCommandDimension(command) & CommandDimension.Vertical) != CommandDimension.None;

    /// <summary>
    /// The highest altitude a constant descent to the field allows here: the field elevation plus
    /// <see cref="ProfileFtPerNm"/> of the along-route distance to the destination (the route, then direct to the field).
    /// On a STAR, the first route fix whose published altitude (<see cref="CifpAltitudeRestriction.Altitude1Ft"/>, the
    /// upper bound of a window) is below the aircraft gives a second line, that altitude plus <see cref="ProfileFtPerNm"/>
    /// back from the fix, and the lower of the two lines applies. Planning to an altitude never authorises flying it.
    /// </summary>
    private static double DescentProfileFt(AircraftState aircraft, LatLon destinationPosition, double fieldElevationFt)
    {
        double ceilingFt = aircraft.Altitude - FlightPhysics.AltitudeSnapFt;
        double alongNm = 0.0;
        LatLon previous = aircraft.Position;
        bool onStar = !string.IsNullOrEmpty(aircraft.Procedure.ActiveStarId);
        double? starLineFt = null;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            alongNm += GeoMath.DistanceNm(previous, fix.Position);
            previous = fix.Position;
            if ((starLineFt is null) && onStar && (fix.AltitudeRestriction is { } restriction) && (restriction.Altitude1Ft < ceilingFt))
            {
                starLineFt = ProfileLineFt(aircraft, restriction.Altitude1Ft, alongNm);
            }
        }

        alongNm += GeoMath.DistanceNm(previous, destinationPosition);
        double fieldLineFt = ProfileLineFt(aircraft, fieldElevationFt, alongNm);
        return starLineFt is { } star ? Math.Min(fieldLineFt, star) : fieldLineFt;
    }

    /// <summary>
    /// The profile <paramref name="distanceNm"/> back from where it reaches <paramref name="targetAltitudeFt"/>: that
    /// altitude plus <see cref="ProfileFtPerNm"/> per NM, with <see cref="SpeedLimitSlowdownNm"/> less to descend in when
    /// the descent crosses <see cref="SpeedLimitAltitudeFt"/> faster than <see cref="SpeedLimitKts"/> (the track it takes to
    /// slow).
    /// </summary>
    private static double ProfileLineFt(AircraftState aircraft, double targetAltitudeFt, double distanceNm)
    {
        bool slows =
            (aircraft.Altitude > SpeedLimitAltitudeFt) && (targetAltitudeFt < SpeedLimitAltitudeFt) && (aircraft.IndicatedAirspeed > SpeedLimitKts);
        double descentNm = distanceNm - (slows ? SpeedLimitSlowdownNm : 0.0);
        return targetAltitudeFt + (ProfileFtPerNm * Math.Max(0.0, descentNm));
    }

    private const double ReportAtFixArrivalNm = 0.5;

    /// <summary>How far past the altitude a REPORT LEAVING aircraft must be before it calls: one Mode C increment.</summary>
    private const double ReportLeavingMarginFt = 100.0;

    /// <summary>The vertical speed under which an altitude report counts the aircraft as level.</summary>
    private const double ReportLevelVerticalSpeedFpm = 100.0;

    /// <summary>
    /// Per-tick poll for the one-shot deferred reports armed by <c>REPORT &lt;n&gt; FINAL</c> and
    /// <c>REPORT &lt;fix&gt;</c>. Pattern-leg reports are voiced from the pattern phases, not here.
    /// Each fires once — clearing the armed field — when the aircraft reaches the armed distance to
    /// the assigned-runway threshold (n-mile final, gated to inbound aircraft so a same-runway
    /// departure never reports final) or the resolved fix. Unlike the other proactive ticks this
    /// runs in both solo and RPO mode; <see cref="PilotResponder.RouteByTunedPosition"/> routes
    /// to whoever the pilot is tuned to.
    /// </summary>
    public static void TickReportTriggers(AircraftState aircraft, SimScenarioState scenario)
    {
        if (aircraft.IsOnGround)
        {
            return;
        }

        TickMileFinalReport(aircraft, scenario);
        TickAtFixReport(aircraft, scenario);
        TickReachingReport(aircraft, scenario);
        TickLeavingReport(aircraft, scenario);
    }

    private static void TickMileFinalReport(AircraftState aircraft, SimScenarioState scenario)
    {
        AircraftApproachState approach = aircraft.Approach;
        if (
            approach.ReportFinalMileTarget is { } miles
            && aircraft.Phases?.AssignedRunway is { } runway
            && ApproachCommandHandler.IsInboundToLand(aircraft)
        )
        {
            double distNm = GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
            if (distNm <= miles)
            {
                approach.ReportFinalMileTarget = null;
                string runwayId = RunwayIdentifier.ToDisplayDesignator(runway.Designator);
                PilotResponder.RouteByTunedPosition(
                    aircraft,
                    PilotReportRouting.From(scenario),
                    PilotResponder.BuildMileFinalReport(aircraft, miles, runwayId)
                );
            }
        }
    }

    private static void TickAtFixReport(AircraftState aircraft, SimScenarioState scenario)
    {
        AircraftApproachState approach = aircraft.Approach;
        if (approach.ReportAtFixName is { } fixName && approach.ReportAtFixLat is { } fixLat && approach.ReportAtFixLon is { } fixLon)
        {
            double distNm = GeoMath.DistanceNm(aircraft.Position, new LatLon(fixLat, fixLon));
            if (distNm <= ReportAtFixArrivalNm)
            {
                approach.ReportAtFixName = null;
                approach.ReportAtFixLat = null;
                approach.ReportAtFixLon = null;
                PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting.From(scenario), PilotResponder.BuildAtFixReport(aircraft, fixName));
            }
        }
    }

    /// <summary>
    /// <c>REPORT REACHING</c>: fires on the first sample at which the altitude was crossed or touched since the previous
    /// sample, or the aircraft is level on it (within <see cref="FlightPhysics.AltitudeSnapFt"/>). Otherwise it lapses
    /// silently once the assigned altitude no longer lies at or beyond the report altitude from where the aircraft is
    /// (a new clearance that stops short of it or turns away from it), and else records this sample for the next.
    /// </summary>
    private static void TickReachingReport(AircraftState aircraft, SimScenarioState scenario)
    {
        AircraftApproachState approach = aircraft.Approach;
        if (approach.ReportReachingAltitudeFt is not { } reportFt)
        {
            return;
        }

        double current = aircraft.Altitude;
        bool levelOnIt = IsLevelOn(aircraft, reportFt);
        int? assigned = AssignedAltitudeFt(aircraft);
        if (CrossedSince(approach.ReportLastSampleAltitudeFt, current, reportFt) || levelOnIt)
        {
            ClearReachingReport(approach);
            LogReachedReportAltitude(aircraft.Callsign, reportFt, current);
            PilotSpeechText text = PilotResponder.BuildReachingAltitudeReport(aircraft, reportFt, assigned, levelOnIt);
            PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting.From(scenario), text);
            return;
        }

        if ((assigned is { } target) && !HoldsAssignedAltitude(aircraft, target) && !LiesBetween(reportFt, current, target))
        {
            ClearReachingReport(approach);
            LogReachingReportLapsed(aircraft.Callsign, reportFt, target);
            return;
        }

        approach.ReportLastSampleAltitudeFt = current;
    }

    /// <summary>Logs at Debug that the aircraft reached its REPORT REACHING altitude at <paramref name="current"/>.</summary>
    private static void LogReachedReportAltitude(string callsign, int reportFt, double current) =>
        Log.ReachedTheReportedAltitudeAtFt(callsign, reportFt, current);

    /// <summary>Logs at Debug that the REPORT REACHING lapsed because the aircraft is assigned <paramref name="assigned"/>.</summary>
    private static void LogReachingReportLapsed(string callsign, int reportFt, int assigned) =>
        Log.ReportReachingLapsedAssigned(callsign, reportFt, assigned);

    /// <summary>
    /// <c>REPORT LEAVING</c>: a sample within <see cref="ReportLeavingMarginFt"/> of the altitude (inclusive) marks its near
    /// side seen; once seen, it fires on the first sample at which the aircraft is at least that far past the altitude with
    /// its vertical travel away from it. It stays armed while the aircraft holds the altitude, and lapses silently only when
    /// the aircraft can never reach it (<see cref="StopsShortOf"/>).
    /// </summary>
    private static void TickLeavingReport(AircraftState aircraft, SimScenarioState scenario)
    {
        AircraftApproachState approach = aircraft.Approach;
        if (approach.ReportLeavingAltitudeFt is not { } reportFt)
        {
            return;
        }

        double away = aircraft.Altitude - reportFt;
        int? assigned = AssignedAltitudeFt(aircraft);
        if (Math.Abs(away) <= ReportLeavingMarginFt)
        {
            approach.ReportLeavingNearSideSeen = true;
        }

        if (approach.ReportLeavingNearSideSeen && IsPastAndMovingAway(aircraft, reportFt))
        {
            ClearLeavingReport(approach);
            LogLeftReportAltitude(aircraft, reportFt);
            PilotSpeechText text = PilotResponder.BuildLeavingAltitudeReport(aircraft, reportFt, assigned);
            PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting.From(scenario), text);
            return;
        }

        if ((assigned is { } target) && !HoldsAssignedAltitude(aircraft, target) && StopsShortOf(away, target - reportFt))
        {
            ClearLeavingReport(approach);
            LogLeavingReportLapsed(aircraft.Callsign, reportFt, target);
        }
    }

    /// <summary>Logs at Debug that the aircraft left its REPORT LEAVING altitude, with its altitude now.</summary>
    private static void LogLeftReportAltitude(AircraftState aircraft, int reportFt) =>
        Log.LeftTheReportedAltitudeAtFt(aircraft.Callsign, reportFt, aircraft.Altitude);

    /// <summary>Logs at Debug that the REPORT LEAVING lapsed because the assigned altitude <paramref name="assigned"/> stops short of it.</summary>
    private static void LogLeavingReportLapsed(string callsign, int reportFt, int assigned) =>
        Log.ReportLeavingLapsedAssignedStopsShort(callsign, reportFt, assigned);

    /// <summary>
    /// Whether a REPORT LEAVING aircraft can never reach the altitude to leave it: it is more than
    /// <see cref="ReportLeavingMarginFt"/> short of it (<paramref name="away"/>, its altitude less the report altitude) and its
    /// assigned altitude (<paramref name="assignedAway"/>, likewise) also lies short of it, on the same side. An aircraft
    /// holding the altitude stays armed, whatever it is assigned.
    /// </summary>
    private static bool StopsShortOf(double away, int assignedAway) =>
        (Math.Abs(away) > ReportLeavingMarginFt) && (Math.Sign(assignedAway) == Math.Sign(away));

    /// <summary>Whether the altitude went from one side of <paramref name="reportFt"/> to it or past it since <paramref name="previous"/>.</summary>
    private static bool CrossedSince(double? previous, double current, int reportFt) =>
        (previous is { } p) && (((p < reportFt) && (current >= reportFt)) || ((p > reportFt) && (current <= reportFt)));

    /// <summary>Whether <paramref name="reportFt"/> lies between the aircraft's altitude and its target, both included.</summary>
    private static bool LiesBetween(int reportFt, double current, int target) =>
        (reportFt >= Math.Min(current, target)) && (reportFt <= Math.Max(current, target));

    private static void ClearReachingReport(AircraftApproachState approach)
    {
        approach.ReportReachingAltitudeFt = null;
        approach.ReportLastSampleAltitudeFt = null;
    }

    /// <summary>Whether the aircraft holds its altitude: vertical speed under <see cref="ReportLevelVerticalSpeedFpm"/>.</summary>
    private static bool IsLevel(AircraftState aircraft) => Math.Abs(aircraft.VerticalSpeed) < ReportLevelVerticalSpeedFpm;

    /// <summary>
    /// Whether the aircraft holds its assigned altitude: level, with <paramref name="assignedFt"/> within
    /// <see cref="FlightPhysics.AltitudeSnapFt"/> of where it is. A report armed then waits for a climb or descent clearance.
    /// </summary>
    private static bool HoldsAssignedAltitude(AircraftState aircraft, int assignedFt) =>
        IsLevel(aircraft) && (Math.Abs(aircraft.Altitude - assignedFt) <= FlightPhysics.AltitudeSnapFt);

    /// <summary>
    /// The pilot's answer to a REPORT REACHING / LEAVING: the wilco (armed), or why nothing is armed: already level on the
    /// altitude, already through it, or not instructed to climb or descend to it.
    /// </summary>
    public enum ReportAltitudeAnswer
    {
        Wilco,
        AlreadyLevel,
        AlreadyThrough,
        NotInstructed,
    }

    /// <summary>
    /// How the pilot answers a REPORT REACHING or LEAVING for <paramref name="reportFt"/>, from the aircraft's altitude
    /// <paramref name="altFt"/>, its vertical speed <paramref name="vsFpm"/> (level under <see cref="ReportLevelVerticalSpeedFpm"/>)
    /// and the altitude it is assigned once the whole transmission is applied (<paramref name="assignedAfterFt"/>,
    /// <see cref="AssignedAfterBlock"/>). A REACHING level on the altitude, within <see cref="FlightPhysics.AltitudeSnapFt"/>, is
    /// "already level"; otherwise both are judged along the direction of travel (<see cref="TravelDirection"/>): a REACHING by
    /// <see cref="AnswerReaching"/>, a LEAVING by <see cref="AnswerLeaving"/>. The handler arms only on
    /// <see cref="ReportAltitudeAnswer.Wilco"/>.
    /// </summary>
    internal static ReportAltitudeAnswer AnswerReportAltitude(ReportTrigger trigger, int reportFt, double altFt, double vsFpm, int? assignedAfterFt)
    {
        bool level = Math.Abs(vsFpm) < ReportLevelVerticalSpeedFpm;
        int direction = TravelDirection(altFt, level ? 0 : vsFpm, assignedAfterFt);
        if (trigger == ReportTrigger.LeavingAltitude)
        {
            return AnswerLeaving(reportFt, altFt, direction);
        }

        if (level && (Math.Abs(altFt - reportFt) <= FlightPhysics.AltitudeSnapFt))
        {
            return ReportAltitudeAnswer.AlreadyLevel;
        }

        return AnswerReaching(reportFt, altFt, direction, assignedAfterFt);
    }

    /// <summary>
    /// The direction the aircraft travels in (+1 up, -1 down, 0 none): toward <paramref name="assignedAfterFt"/> when it lies more
    /// than <see cref="FlightPhysics.AltitudeSnapFt"/> away, else the sign of <paramref name="travelFpm"/> (0 when level).
    /// </summary>
    private static int TravelDirection(double altFt, double travelFpm, int? assignedAfterFt) =>
        ((assignedAfterFt is { } assigned) && (Math.Abs(assigned - altFt) > FlightPhysics.AltitudeSnapFt))
            ? Math.Sign(assigned - altFt)
            : Math.Sign(travelFpm);

    /// <summary>
    /// A REPORT REACHING not level on its altitude: "already through" an altitude more than <see cref="FlightPhysics.AltitudeSnapFt"/>
    /// behind the direction of travel; "not instructed" for one beyond the assigned altitude (<see cref="LiesBeyondAssigned"/>);
    /// else the wilco, which a level aircraft with nothing assigned also gets.
    /// </summary>
    private static ReportAltitudeAnswer AnswerReaching(int reportFt, double altFt, int direction, int? assignedAfterFt)
    {
        if ((reportFt - altFt) * direction < -FlightPhysics.AltitudeSnapFt)
        {
            return ReportAltitudeAnswer.AlreadyThrough;
        }

        return ((assignedAfterFt is { } assigned) && LiesBeyondAssigned(reportFt, altFt, assigned))
            ? ReportAltitudeAnswer.NotInstructed
            : ReportAltitudeAnswer.Wilco;
    }

    /// <summary>
    /// A REPORT LEAVING: "already through" once the aircraft is at least <see cref="ReportLeavingMarginFt"/> past the altitude on
    /// the direction of travel's side, else the wilco. A level aircraft holding its assigned altitude has no direction, so it
    /// arms and waits for a clearance; a LEAVING is never "not instructed".
    /// </summary>
    private static ReportAltitudeAnswer AnswerLeaving(int reportFt, double altFt, int direction) =>
        ((altFt - reportFt) * direction >= ReportLeavingMarginFt) ? ReportAltitudeAnswer.AlreadyThrough : ReportAltitudeAnswer.Wilco;

    /// <summary>
    /// Whether <paramref name="reportFt"/> lies more than <see cref="FlightPhysics.AltitudeSnapFt"/> beyond
    /// <paramref name="assignedFt"/>, on its far side from the aircraft; for an aircraft at its assigned altitude, more than the
    /// snap from it on either side.
    /// </summary>
    private static bool LiesBeyondAssigned(int reportFt, double altFt, int assignedFt)
    {
        double past = reportFt - assignedFt;
        double toAssigned = assignedFt - altFt;
        return (Math.Abs(past) > FlightPhysics.AltitudeSnapFt)
            && ((Math.Abs(toAssigned) <= FlightPhysics.AltitudeSnapFt) || (Math.Sign(past) == Math.Sign(toAssigned)));
    }

    /// <summary>
    /// The altitude the aircraft is assigned once a block of a transmission is applied: the last altitude assignment among
    /// <paramref name="blockCommands"/> (<see cref="CommandDispatcher.AssignedAltitudeOf"/>), else <paramref name="assignedNow"/>.
    /// </summary>
    internal static int? AssignedAfterBlock(IReadOnlyList<ParsedCommand> blockCommands, int? assignedNow) =>
        blockCommands.Select(CommandDispatcher.AssignedAltitudeOf).LastOrDefault(altitude => altitude is not null) ?? assignedNow;

    /// <summary>
    /// Whether the pilot answers a REPORT REACHING / LEAVING in <paramref name="block"/> in the readback of its transmission:
    /// the block is the transmission's first, with no condition and no WAIT, so it applies as the transmission is issued (or
    /// when its reaction delay fires).
    /// </summary>
    internal static bool IsAnsweredAtIssue(ParsedBlock block) =>
        (block.Condition is null) && !block.Commands.Exists(c => c is WaitCommand or WaitDistanceCommand);

    /// <summary>
    /// The first block of <paramref name="compound"/> when its REPORT is answered at issue (<see cref="IsAnsweredAtIssue"/>), else
    /// null.
    /// </summary>
    internal static ParsedBlock? BlockAnsweredAtIssue(CompoundCommand compound) =>
        ((compound.Blocks.Count > 0) && IsAnsweredAtIssue(compound.Blocks[0])) ? compound.Blocks[0] : null;

    /// <summary>
    /// The pilot's answer now to <paramref name="report"/>, a REPORT REACHING / LEAVING among <paramref name="blockCommands"/>,
    /// judged against the altitude assigned once the block is applied; null for any other REPORT.
    /// </summary>
    internal static ReportAltitudeAnswer? AnswerAtIssue(AircraftState aircraft, IReadOnlyList<ParsedCommand> blockCommands, ReportCommand report) =>
        ((report.Trigger is ReportTrigger.ReachingAltitude or ReportTrigger.LeavingAltitude) && (report.AltitudeFt is { } altitudeFt))
            ? AnswerReportAltitude(
                report.Trigger,
                altitudeFt,
                aircraft.Altitude,
                aircraft.VerticalSpeed,
                AssignedAfterBlock(blockCommands, AssignedAltitudeFt(aircraft))
            )
            : null;

    /// <summary>
    /// The answers a reaction delay carries for <paramref name="compound"/>: one for each REPORT REACHING / LEAVING of a first
    /// block answered at issue, keyed by trigger and altitude (a repeat keeps the first), judged now, with the aircraft's
    /// altitude now; empty when there is none.
    /// </summary>
    internal static IReadOnlyList<ReportPledge> PledgesAtIssue(AircraftState aircraft, CompoundCommand compound)
    {
        if (BlockAnsweredAtIssue(compound) is not { } block)
        {
            return [];
        }

        List<ReportPledge> pledges = [];
        foreach (ReportCommand report in block.Commands.OfType<ReportCommand>())
        {
            if (
                (report.AltitudeFt is { } altitudeFt)
                && !pledges.Exists(pledge => pledge.Matches(report))
                && (AnswerAtIssue(aircraft, block.Commands, report) is { } answer)
            )
            {
                pledges.Add(new ReportPledge(report.Trigger, altitudeFt, answer, aircraft.Altitude));
            }
        }

        return pledges;
    }

    /// <summary>
    /// Whether a REPORT LEAVING armed now has already had the altitude near: the aircraft was within
    /// <see cref="ReportLeavingMarginFt"/> of <paramref name="reportFt"/> when the report was issued (<paramref name="issueAltFt"/>)
    /// or is now (<paramref name="altFt"/>), or crossed it in between, during the reaction delay.
    /// </summary>
    internal static bool LeavingNearSideSeenAtArming(int reportFt, double issueAltFt, double altFt) =>
        (Math.Abs(issueAltFt - reportFt) <= ReportLeavingMarginFt)
        || (Math.Abs(altFt - reportFt) <= ReportLeavingMarginFt)
        || (Math.Sign(issueAltFt - reportFt) != Math.Sign(altFt - reportFt));

    /// <summary>Whether the aircraft is level within <see cref="FlightPhysics.AltitudeSnapFt"/> of <paramref name="reportFt"/>.</summary>
    internal static bool IsLevelOn(AircraftState aircraft, int reportFt) =>
        IsLevel(aircraft) && (Math.Abs(aircraft.Altitude - reportFt) <= FlightPhysics.AltitudeSnapFt);

    /// <summary>
    /// Whether the aircraft is at least <see cref="ReportLeavingMarginFt"/> past <paramref name="reportFt"/> with its vertical
    /// travel away from it: the moment an armed REPORT LEAVING fires.
    /// </summary>
    internal static bool IsPastAndMovingAway(AircraftState aircraft, int reportFt)
    {
        double away = aircraft.Altitude - reportFt;
        return (Math.Abs(away) >= ReportLeavingMarginFt) && (Math.Sign(away) == Math.Sign(aircraft.VerticalSpeed));
    }

    private static void ClearLeavingReport(AircraftApproachState approach)
    {
        approach.ReportLeavingAltitudeFt = null;
        approach.ReportLeavingNearSideSeen = false;
    }

    /// <summary>The aircraft's assigned altitude in whole feet, or null when it has none.</summary>
    internal static int? AssignedAltitudeFt(AircraftState aircraft) =>
        aircraft.Targets.AssignedAltitude is { } assigned ? (int)Math.Round(assigned) : null;

    /// <summary>
    /// Re-voices or closes the aircraft's open request (<see cref="PilotRequestTracker.TryQueueFollowUp"/>);
    /// <paramref name="airportLookup"/> (the engine's) places the destination for the request-for-lower floor.
    /// </summary>
    public static void TickPendingRequests(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        // Follow-ups re-voice an unanswered request; they belong wherever someone answers pilots (the solo student
        // or an AI position), not only in solo training.
        if (!scenario.PilotContacts.AnyAnswering)
        {
            return;
        }

        PilotRequestTracker.TryQueueFollowUp(aircraft, scenario.ElapsedSeconds, scenario.StudentPosition, airportLookup);
    }

    /// <summary>
    /// Watches airborne VFR aircraft in solo training and inserts a self-clearing boundary
    /// hold when the projected track would enter Class B/C before the required gate is met.
    /// AIM §3-2-1.4 places responsibility on the pilot to meet Class B/C/D entry
    /// requirements before entry; this models that responsibility for the student. An aircraft flying a running phase that
    /// can be suspended gets an orbit in front of that phase instead (<see cref="TickInPhaseBoundaryHold"/>);
    /// <paramref name="phaseContextFor"/> builds the context its gates read, only once the cheap gates pass.
    /// </summary>
    public static void TickAirspaceBoundaryRespect(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup,
        Func<AircraftState, PhaseContext> phaseContextFor
    )
    {
        if (!IsSoloFreeFlightVfr(aircraft, scenario))
        {
            TickInPhaseBoundaryHold(aircraft, scenario, airspace, airportLookup, phaseContextFor);
            return;
        }

        EndInPhaseLatches(aircraft);

        // The request looks further ahead than the hold, so any Bravo entry the hold is about to act on was already
        // seen here: the request goes out first, or with the hold on the same tick.
        TryRequestBravoClearance(aircraft, scenario, airspace, airportLookup);

        AirspaceBoundaryCrossing? crossing = airspace.FindFirstProjectedEntry(aircraft, lookaheadSeconds: 60);
        if (crossing is null || EntryGateSatisfied(aircraft, crossing.Volume))
        {
            return;
        }

        AirspaceVolume volume = crossing.Volume;
        LatLon reference = ResolveReference(crossing, airportLookup);

        // Already laterally inside the footprint means the entry can only be vertical, and no turn avoids
        // a shelf that is directly overhead — level off beneath it and stay on course instead.
        int? levelOffCeiling = volume.ContainsLateral(aircraft.Position)
            ? ResolveLevelOffCeiling(aircraft, volume, scenario.MagneticModelDateUtc)
            : null;
        AirspaceHoldMode mode = levelOffCeiling is null ? AirspaceHoldMode.Orbit : AirspaceHoldMode.LevelOff;

        // A Class B cap that outlived its phases (a departure's, or one a skipped level-off handed over) owns the ceiling
        // beneath its own Class B: no level-off goes on top of it. Lateral orbits and other classes hold as usual.
        if ((mode == AirspaceHoldMode.LevelOff) && IsUnderOwnBravoCap(aircraft, volume))
        {
            return;
        }

        AnnounceUnableAssignedAltitude(aircraft, volume, levelOffCeiling);

        AirspaceBoundaryHoldPhase phase = BuildBoundaryHold(aircraft, crossing, reference, mode, levelOffCeiling);

        var phases = new PhaseList();
        // The controller's "at or above" altitude stands through the boundary hold until it is cancelled.
        PatternAltitudeFloor.CarryOnto(aircraft.Phases, phases);
        phases.Add(phase);
        aircraft.Phases = phases;
    }

    /// <summary>The boundary hold for <paramref name="crossing"/>, orbiting away from the entry point (free flight and in a phase alike).</summary>
    private static AirspaceBoundaryHoldPhase BuildBoundaryHold(
        AircraftState aircraft,
        AirspaceBoundaryCrossing crossing,
        LatLon reference,
        AirspaceHoldMode mode,
        int? levelOffCeiling
    )
    {
        AirspaceVolume volume = crossing.Volume;
        return new AirspaceBoundaryHoldPhase
        {
            AirspaceClass = volume.Class,
            Ident = string.IsNullOrWhiteSpace(volume.Ident) ? volume.IcaoId : volume.Ident,
            NameText = volume.Name,
            ReferencePosition = reference,
            OrbitDirection = AirspaceAvoidance.AwayFrom(aircraft.TrueTrack, aircraft.Position, crossing.Intersection),
            VolumeLowerFtMsl = volume.LowerFtMsl,
            VolumeUpperFtMsl = volume.UpperFtMsl,
            Mode = mode,
            VolumeId = volume.Id,
            LevelOffCeilingFtMsl = levelOffCeiling,
        };
    }

    /// <summary>Solo training, an airborne VFR aircraft, and no running phase: the free-flight boundary step's scope.</summary>
    private static bool IsSoloFreeFlightVfr(AircraftState aircraft, SimScenarioState scenario) =>
        scenario.SoloTrainingMode && !aircraft.IsOnGround && aircraft.FlightPlan.IsVfr && (aircraft.Phases is not { IsComplete: false });

    /// <summary>Solo training, an airborne VFR aircraft, and a running phase: the in-phase boundary step's scope.</summary>
    private static bool IsSoloInPhaseVfr(AircraftState aircraft, SimScenarioState scenario) =>
        scenario.SoloTrainingMode && !aircraft.IsOnGround && aircraft.FlightPlan.IsVfr && (aircraft.Phases is { IsComplete: false });

    /// <summary>
    /// An uncleared VFR aircraft whose running phase would carry it laterally into a Class B within 60 s along the phase's
    /// predicted path (<see cref="BravoPathPredictor"/>; the straight ray for a phase with no path source) orbits in front
    /// of that phase (<see cref="PhaseList.InsertHoldInFront"/>) the second it is seen, and says so when it can (<see cref="InsertInPhaseHold"/>):
    /// staying out of the Class B uncleared (AIM 3-2-3.b, 14 CFR 91.131, 7110.65
    /// §7-9-2.a) comes before AIM 4-3-5's advisory before a 360. Only a current, Active phase that declares it can be
    /// suspended (<see cref="Phase.CanSuspendForBoundaryHold"/>) is held; a Pending phase or a hold already standing is
    /// judged again next second. A Charlie or Delta, a vertical entry (<see cref="TickBravoCap"/> owns it) and a cleared
    /// Class B never hold a phase. Below <see cref="GoAroundPhase.NoTurnAgl"/> AGL the pilot does not orbit and says once per
    /// encounter that it is unable to hold (<see cref="AdviseUnableToHold"/>). An advisory still owed is serviced first,
    /// every second; the phase context is built only for an Active, unheld phase with a Class B within its 60 s reach
    /// (<see cref="BravoPathPredictor.AnyBravoWithin"/>), and the path, the footprint and the clearance are judged under it.
    /// </summary>
    private static void TickInPhaseBoundaryHold(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup,
        Func<AircraftState, PhaseContext> phaseContextFor
    )
    {
        if (!IsSoloInPhaseVfr(aircraft, scenario) || (aircraft.Phases is not { CurrentPhase: { } current } phases))
        {
            EndInPhaseLatches(aircraft);
            return;
        }

        var speech = new InPhaseSpeech(scenario, airspace, airportLookup);
        ServiceOwedOrbitAdvisory(aircraft, phases, speech);
        if (!IsActiveUnheldPhase(current))
        {
            return;
        }

        // The cheap gate: no Class B within the 60 s reach means no entry, and no phase context is built.
        if (!BravoPathPredictor.AnyBravoWithin(airspace, aircraft, BravoPathPredictor.TriggerLookaheadSeconds))
        {
            ExpireUnableToHoldEncounter(aircraft, scenario.ElapsedSeconds, current, crossing: null);
            return;
        }

        PhaseContext ctx = phaseContextFor(aircraft);
        AirspaceBoundaryCrossing? crossing = FindInPhaseBravoEntry(
            aircraft,
            airspace,
            new InPhaseRun(phases, current, ctx, Pending: false, HorizonSeconds: BravoPathPredictor.TriggerLookaheadSeconds)
        );
        ExpireUnableToHoldEncounter(aircraft, scenario.ElapsedSeconds, current, crossing);
        if (crossing is null)
        {
            return;
        }

        if (!current.CanSuspendForBoundaryHold(ctx))
        {
            return;
        }

        double agl = aircraft.Altitude - ctx.FieldElevation;
        if (agl < GoAroundPhase.NoTurnAgl)
        {
            AdviseUnableToHold(aircraft, scenario, crossing.Volume, current, agl);
            return;
        }

        EndUnableToHoldEncounter(aircraft);
        InsertInPhaseHold(aircraft, new InPhaseEntry(phases, current, crossing), speech);
    }

    /// <summary>What the in-phase step words the orbit advisory and records its request with.</summary>
    internal readonly record struct InPhaseSpeech(SimScenarioState Scenario, AirspaceDatabase Airspace, Func<string, LatLon?> AirportLookup);

    /// <summary>The running phase list, its current phase, and the Class B entry that holds that phase.</summary>
    private readonly record struct InPhaseEntry(PhaseList Phases, Phase Current, AirspaceBoundaryCrossing Crossing);

    /// <summary>
    /// The Class B a controller clearance's cleared path enters uncleared, as the dispatch sees it: the area name, where the
    /// path crosses in, how many seconds of travel ahead, and whether the entry is vertical (from inside the footprint, which
    /// the in-phase cap owns in solo training). Whether the read-back asks for the clearance
    /// is decided once the dispatch's controller response has run (<see cref="ShouldAskForBravoClearance"/>).
    /// </summary>
    public sealed record BravoDispatchAdvisory(string Area, LatLon Reference, double Seconds, bool Vertical);

    /// <summary>How long a below-400 ft boundary encounter outlasts the last second its Class B entry was projected.</summary>
    private const double UnableToHoldEncounterGapSeconds = 30.0;

    private static bool IsActiveUnheldPhase(Phase phase) => phase is { Status: PhaseStatus.Active } and not AirspaceBoundaryHoldPhase;

    /// <summary>Whether the aircraft is already inside any volume of the Class B <paramref name="area"/>, its band included.</summary>
    private static bool IsInsideBravoArea(AircraftState aircraft, AirspaceDatabase airspace, string area) =>
        airspace.ClassBArea(area).Any(v => v.Contains(aircraft.Position, aircraft.Altitude));

    /// <summary>
    /// The running phase list, its current phase, the phase context the path is predicted under, how far ahead the path is
    /// judged, and whether the phase has not started yet: then it is planned by
    /// <see cref="BravoPathPredictor.PredictPending"/> (no live route or altitude target), else by
    /// <see cref="BravoPathPredictor.Predict"/> as it runs.
    /// </summary>
    private readonly record struct InPhaseRun(PhaseList Phases, Phase Current, PhaseContext Context, bool Pending, double HorizonSeconds);

    /// <summary>
    /// The Class B entry that would hold the running phase: the phase's predicted path over the run's horizon
    /// (<see cref="FindPathBravoEntry"/>) enters a Class B through its side (from inside the footprint is a vertical
    /// entry), and the aircraft is not cleared into it. Whether the phase can be suspended is asked after.
    /// </summary>
    private static AirspaceBoundaryCrossing? FindInPhaseBravoEntry(AircraftState aircraft, AirspaceDatabase airspace, InPhaseRun run)
    {
        (AirspaceBoundaryCrossing? crossing, bool vertical) = FindPathBravoEntry(aircraft, airspace, run);
        return vertical ? null : crossing;
    }

    /// <summary>
    /// The first entry into an uncleared Class B within the run's horizon (<see cref="InPhaseRun.HorizonSeconds"/>: 60 s from
    /// the in-phase tick, 600 s from a dispatch) along the phase's predicted path (<see cref="BravoPathPredictor"/>), at the
    /// path's altitude, with whether it is vertical (from inside the volume's footprint). A phase with no path keeps the
    /// straight 60 s ray, on which an entry is vertical when the present position is already inside the footprint. Null when
    /// there is none, or when the aircraft is cleared into it.
    /// </summary>
    private static (AirspaceBoundaryCrossing? Crossing, bool Vertical) FindPathBravoEntry(
        AircraftState aircraft,
        AirspaceDatabase airspace,
        InPhaseRun run
    )
    {
        PredictedPath? path = run.Pending
            ? BravoPathPredictor.PredictPending(aircraft, run.Phases, run.Context, run.HorizonSeconds)
            : BravoPathPredictor.Predict(aircraft, run.Phases, run.Current, run.Context, run.HorizonSeconds);
        if (path is null)
        {
            AirspaceBoundaryCrossing? ray = airspace.FindFirstProjectedEntry(aircraft, lookaheadSeconds: 60, AirspaceClass.Bravo);
            if ((ray is null) || EntryGateSatisfied(aircraft, ray.Volume))
            {
                return (null, false);
            }

            return (ray, ray.Volume.ContainsLateral(aircraft.Position));
        }

        if (
            (BravoPathPredictor.FirstEntry(path, airspace, marginNm: 0, onlyArea: null) is not { } entry)
            || EntryGateSatisfied(aircraft, entry.Volume)
        )
        {
            return (null, false);
        }

        var crossing = new AirspaceBoundaryCrossing
        {
            Volume = entry.Volume,
            Intersection = entry.Point,
            DistanceNm = entry.AlongNm,
            LookaheadSeconds = run.HorizonSeconds,
            TimeToEntrySeconds = entry.Seconds,
            EntryAltitudeFtMsl = entry.AltitudeFt,
        };
        return (crossing, entry.Vertical);
    }

    /// <summary>
    /// An RPO session's instructor warning, never a hold, an unable or a pilot line, since in an RPO session the pilot flies
    /// every command as given and the student must not hear of a bust the RPO may be setting up: the first second an
    /// airborne VFR aircraft's running phase is seen to enter an uncleared Class B within 60 s along its predicted path
    /// (<see cref="FindPathBravoEntry"/>, vertical entries included), one amber Warning line
    /// goes to the RPO terminal through <see cref="AircraftState.PendingWarnings"/>, once per encounter
    /// (<see cref="AircraftState.InPhaseWarnedArea"/>). The encounter ends the second the entry is no longer seen, a
    /// clearance into it included, or the aircraft leaves the scope. It writes nothing else on the aircraft, so the
    /// pilot flies on as commanded. An aircraft already inside a volume of that Class B gets no warning for it. The phase
    /// context is built only for an airborne VFR aircraft on an Active, unheld phase with a Class B within its 60 s reach
    /// (<see cref="BravoPathPredictor.AnyBravoWithin"/>).
    /// </summary>
    public static void TickRpoPathWarning(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<AircraftState, PhaseContext> phaseContextFor
    )
    {
        if (
            !IsRpoWarningCandidate(aircraft, scenario, airspace)
            || (aircraft.Phases is not { CurrentPhase: { } current } phases)
            || !IsActiveUnheldPhase(current)
        )
        {
            aircraft.InPhaseWarnedArea = null;
            return;
        }

        (AirspaceBoundaryCrossing? crossing, _) = FindPathBravoEntry(
            aircraft,
            airspace,
            new InPhaseRun(phases, current, phaseContextFor(aircraft), Pending: false, HorizonSeconds: BravoPathPredictor.TriggerLookaheadSeconds)
        );

        // Already inside a volume of that Class B, the aircraft cannot enter it: nothing to warn of.
        if ((crossing is null) || IsInsideBravoArea(aircraft, airspace, ImplicitBravoClearance.AreaName(crossing.Volume)))
        {
            aircraft.InPhaseWarnedArea = null;
            return;
        }

        string area = ImplicitBravoClearance.AreaName(crossing.Volume);
        if (string.Equals(aircraft.InPhaseWarnedArea, area, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        aircraft.InPhaseWarnedArea = area;
        int seconds = (int)Math.Round(crossing.TimeToEntrySeconds);
        aircraft.PendingWarnings.Add(
            $"{aircraft.Callsign}: present course enters the {area} Class B uncleared in {seconds} s (RPO session: no hold)"
        );
        Log.BoundaryHoldRPOWarningPathEntersThe(aircraft.Callsign, current.Name, area, crossing.TimeToEntrySeconds);
    }

    /// <summary>An airborne VFR aircraft in a session that is not solo training, with a Class B within its 60 s reach.</summary>
    private static bool IsRpoWarningCandidate(AircraftState aircraft, SimScenarioState scenario, AirspaceDatabase airspace) =>
        !scenario.SoloTrainingMode
        && !aircraft.IsOnGround
        && aircraft.FlightPlan.IsVfr
        && BravoPathPredictor.AnyBravoWithin(airspace, aircraft, BravoPathPredictor.TriggerLookaheadSeconds);

    /// <summary>How soon after a self-release a new hold is logged as a warning: a sign the trigger and the release disagree.</summary>
    private const double ReHoldWarningSeconds = 30.0;

    /// <summary>
    /// A hold put in within <see cref="ReHoldWarningSeconds"/> of the last self-release of this aircraft's hold
    /// (<see cref="AirspaceBoundaryHoldPhase.SelfReleasedAtSeconds"/>) is logged as a warning.
    /// </summary>
    private static void WarnOfAQuickReHold(AircraftState aircraft, double nowSeconds, string area)
    {
        if ((AirspaceBoundaryHoldPhase.SelfReleasedAtSeconds(aircraft) is not { } releasedAt) || (nowSeconds - releasedAt >= ReHoldWarningSeconds))
        {
            return;
        }

        Log.BoundaryHoldHeldAgainSAfterA(aircraft.Callsign, (int)Math.Round(nowSeconds - releasedAt), area);
    }

    /// <summary>
    /// Puts the orbit in front of the running phase at once, whether or not the pilot can speak. The advisory is owed
    /// (<see cref="AircraftState.InPhaseOrbitAdvisoryOwed"/>) and said now when the pilot is in contact and on the student's
    /// frequency (<see cref="ServiceOwedOrbitAdvisory"/>); tuned away it orbits silently and says it, with its request, the
    /// first second it is back; not yet in contact, with its first call.
    /// </summary>
    private static void InsertInPhaseHold(AircraftState aircraft, InPhaseEntry entry, InPhaseSpeech speech)
    {
        LatLon reference = ResolveReference(entry.Crossing, speech.AirportLookup);
        AirspaceBoundaryHoldPhase hold = BuildBoundaryHold(aircraft, entry.Crossing, reference, AirspaceHoldMode.Orbit, levelOffCeiling: null);
        entry.Phases.InsertHoldInFront(hold);
        WarnOfAQuickReHold(aircraft, speech.Scenario.ElapsedSeconds, hold.Ident);
        bool tunedAway = aircraft.IsTunedAwayFrom(speech.Scenario.StudentPosition);
        Log.BoundaryHoldOrbitInsertedInFrontOf(aircraft.Callsign, hold.OrbitDirection, entry.Current.Name, hold.Ident, tunedAway);
        aircraft.InPhaseOrbitAdvisoryOwed = hold.Ident;
        ServiceOwedOrbitAdvisory(aircraft, entry.Phases, speech);
    }

    /// <summary>
    /// Says an owed orbit advisory (<see cref="AircraftState.InPhaseOrbitAdvisoryOwed"/>) the first second the pilot is in
    /// contact and on the student's frequency, whatever else is queued or open (<see cref="SayOrbitAdvisory"/>). Dropped
    /// unsaid once the orbit in front of the phase is over.
    /// </summary>
    private static void ServiceOwedOrbitAdvisory(AircraftState aircraft, PhaseList phases, InPhaseSpeech speech)
    {
        if (aircraft.InPhaseOrbitAdvisoryOwed is not { } area)
        {
            return;
        }

        if ((phases.CurrentPhase is not AirspaceBoundaryHoldPhase hold) || (phases.HeldPhase is null))
        {
            aircraft.InPhaseOrbitAdvisoryOwed = null;
            Log.BoundaryHoldOrbitAdvisoryForTheClass(aircraft.Callsign, area);
            return;
        }

        if (!aircraft.HasMadeInitialContact || aircraft.IsTunedAwayFrom(speech.Scenario.StudentPosition))
        {
            return;
        }

        aircraft.InPhaseOrbitAdvisoryOwed = null;
        SayOrbitAdvisory(aircraft, hold, speech);
    }

    /// <summary>
    /// Queues the orbit advisory: "that'll take us into the bravo; we'll orbit left here, request bravo clearance." It goes
    /// behind whatever is queued. Not told to remain outside, a queued repeat of the open request gives up its place to it,
    /// and the pilot's Class B request is recorded as <see cref="TryRequestBravoClearance"/> records it, so CLBRV or RMOB
    /// answer it and the tracker repeats it; it replaces any other open request, and an open request for this same Class B
    /// is kept as it stands and its request clause dropped (no repeat of "request bravo clearance", whoever recorded it).
    /// With the clause dropped, or under RMOB where it asks nothing and records no request, it replaces no queued line and
    /// goes behind the open request's queued repeat or unspoken first call, which still asks for the clearance.
    /// </summary>
    private static void SayOrbitAdvisory(AircraftState aircraft, AirspaceBoundaryHoldPhase hold, InPhaseSpeech speech)
    {
        string area = hold.Ident;
        bool remainOutside = aircraft.IsRemainOutsideBravo(area);
        bool requestClearance = !remainOutside && !IsOpenBravoRequestFor(aircraft, area);
        PilotSpeechText line = PilotResponder.BuildBravoOrbitAdvisory(aircraft, hold.OrbitDirection, requestClearance);
        if (requestClearance)
        {
            QueueInPlaceOfARepeat(aircraft, line);
        }
        else
        {
            PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        }

        Log.BoundaryHoldSaidTheOrbitAdvisoryFor(aircraft.Callsign, area, remainOutside);
        RecordBravoRequestFromAdvisory(aircraft, area, hold.ReferencePosition, speech);
    }

    /// <summary>
    /// The Class B entry a controller clearance's cleared path would take an unprotected aircraft into, judged at dispatch:
    /// the first entry, along <see cref="BravoPathPredictor.ReleaseHorizonSeconds"/> of travel (the straight 60 s ray for a
    /// phase with no path source), into a Class B the aircraft is not cleared into. The phase is planned as it runs when it has
    /// started (<see cref="BravoPathPredictor.Predict"/>) and as it will start when it has not
    /// (<see cref="BravoPathPredictor.PredictPending"/>). It returns null unless the aircraft is airborne and VFR, a landing
    /// clearance applies now, the phase list has a current phase that is not the pilot's own hold, and a Class B is inside the
    /// path's reach (<see cref="IsDispatchAdvisoryCandidate"/>); and then also for an aircraft already inside a volume of that
    /// Class B (it cannot enter it) and — with <paramref name="includeVerticalEntries"/> false — for a vertical entry, which
    /// the in-phase cap owns. The RPO warning passes true: no cap runs there. Whether the read-back asks for the clearance
    /// is decided once the dispatch's controller response has run (<see cref="ShouldAskForBravoClearance"/>).
    /// </summary>
    public static BravoDispatchAdvisory? FindDispatchBravoAdvisory(
        AircraftState aircraft,
        CompoundCommand compound,
        AirspaceDatabase airspace,
        bool includeVerticalEntries,
        Func<AircraftState, PhaseContext> phaseContextFor
    )
    {
        if (!IsDispatchAdvisoryCandidate(aircraft, compound, airspace) || (aircraft.Phases is not { CurrentPhase: { } current } phases))
        {
            return null;
        }

        (AirspaceBoundaryCrossing? crossing, bool vertical) = FindPathBravoEntry(
            aircraft,
            airspace,
            new InPhaseRun(
                phases,
                current,
                phaseContextFor(aircraft),
                Pending: current.Status == PhaseStatus.Pending,
                HorizonSeconds: BravoPathPredictor.ReleaseHorizonSeconds
            )
        );
        if ((crossing is null) || (vertical && !includeVerticalEntries))
        {
            return null;
        }

        string area = ImplicitBravoClearance.AreaName(crossing.Volume);
        if (IsInsideBravoArea(aircraft, airspace, area))
        {
            return null;
        }

        return new BravoDispatchAdvisory(area, crossing.Intersection, crossing.TimeToEntrySeconds, vertical);
    }

    /// <summary>
    /// Whether the read-back of a cleared path into <paramref name="area"/>'s Class B asks for the clearance: not told to
    /// remain outside it, and no request for that Class B standing — judged after the dispatch's controller response has
    /// closed or kept the previous request, so what the pilot says and what the tracker records agree.
    /// </summary>
    internal static bool ShouldAskForBravoClearance(AircraftState aircraft, string area) =>
        !aircraft.IsRemainOutsideBravo(area) && !IsOpenBravoRequestFor(aircraft, area);

    /// <summary>
    /// Whether a dispatch can draw the Class B advisory at all: an airborne VFR aircraft, a phase list with a current phase
    /// that is not the pilot's own hold, an immediately applied command of <paramref name="compound"/> that ends in a landing
    /// (<see cref="ImplicitBravoClearance.IsLandingClearanceCommand"/>), and a Class B within the whole path's reach
    /// (<see cref="BravoPathPredictor.AnyBravoWithin"/>) — so no phase context is built for nothing.
    /// </summary>
    private static bool IsDispatchAdvisoryCandidate(AircraftState aircraft, CompoundCommand compound, AirspaceDatabase airspace) =>
        !aircraft.IsOnGround
        && aircraft.FlightPlan.IsVfr
        && (aircraft.Phases is { IsComplete: false, CurrentPhase: { } current })
        && (current is not AirspaceBoundaryHoldPhase)
        && (SoloTrainingEvaluator.EnumerateImmediatelyAppliedCommands(compound).Any(ImplicitBravoClearance.IsLandingClearanceCommand))
        && (BravoPathPredictor.AnyBravoWithin(airspace, aircraft, BravoPathPredictor.ReleaseHorizonSeconds));

    /// <summary>
    /// Records the Class B request an advisory just voiced, as <see cref="TryRequestBravoClearance"/> records it
    /// (<see cref="PilotResponder.BuildBravoClearanceRequest"/> is the recorded line, so the tracker's re-ask asks for the
    /// clearance again): an open request for the same Class B is kept as it stands, a new one replaces whatever other
    /// request stands, and a pilot told to remain outside that Class B asks for nothing.
    /// </summary>
    internal static void RecordBravoRequestFromAdvisory(AircraftState aircraft, string area, LatLon reference, InPhaseSpeech speech)
    {
        if (aircraft.IsRemainOutsideBravo(area) || IsOpenBravoRequestFor(aircraft, area))
        {
            return;
        }

        BravoClearanceWording wording = ImplicitBravoClearance.WordingFor(aircraft, area, speech.Airspace, speech.AirportLookup);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.AirspaceEntry,
            speech.Scenario.ElapsedSeconds,
            PilotResponder.BuildBravoClearanceRequest(aircraft, wording),
            PilotRequestContext.Airspace(AirspaceClass.Bravo, area, reference)
        );
        request.BravoWording = wording;
    }

    /// <summary>
    /// The instructor's warning that a clearance just issued takes an RPO session's aircraft into an uncleared Class B
    /// (<see cref="FindDispatchBravoAdvisory"/> with vertical entries kept): one amber line on the aircraft and nothing
    /// else, since there the pilot flies every command as given (RPO session: no hold). The warning latches
    /// (<see cref="AircraftState.InPhaseWarnedArea"/>) only when the entry is inside the in-phase lookahead, so the tick
    /// warns again once a farther entry comes inside it; an encounter the tick already warned of is not warned twice.
    /// </summary>
    public static void WarnRpoAtDispatch(AircraftState aircraft, BravoDispatchAdvisory advisory)
    {
        if (string.Equals(aircraft.InPhaseWarnedArea, advisory.Area, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        int seconds = (int)Math.Round(advisory.Seconds);
        string area = advisory.Area;
        aircraft.PendingWarnings.Add($"{aircraft.Callsign}: cleared path enters the {area} Class B uncleared in {seconds} s (RPO session: no hold)");
        if (advisory.Seconds <= BravoPathPredictor.TriggerLookaheadSeconds)
        {
            aircraft.InPhaseWarnedArea = area;
        }
    }

    /// <summary>Queues <paramref name="line"/>, in the place of a queued repeat of the open request when there is one.</summary>
    private static void QueueInPlaceOfARepeat(AircraftState aircraft, PilotSpeechText line)
    {
        int repeat = IndexOfQueuedRequestRepeat(aircraft);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        if (repeat < 0)
        {
            return;
        }

        List<PilotTransmission> queue = aircraft.PendingPilotTransmissions;
        queue[repeat] = queue[^1];
        queue.RemoveAt(queue.Count - 1);
    }

    /// <summary>The index of a queued line that repeats the open request's last line, or -1.</summary>
    private static int IndexOfQueuedRequestRepeat(AircraftState aircraft)
    {
        if (aircraft.PendingPilotRequest is not { IsOpen: true } open)
        {
            return -1;
        }

        List<PilotTransmission> queue = aircraft.PendingPilotTransmissions;
        for (int i = 0; i < queue.Count; i++)
        {
            // An initial call is never a repeat: a Class B check-in recorded as the open request keeps its place and goes first.
            if (
                (queue[i].Kind == PilotTransmissionKind.Proactive)
                && !queue[i].IsInitialContact
                && string.Equals(queue[i].Text, open.LastPilotLine, StringComparison.Ordinal)
            )
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Whether the open request is the pilot's airspace-entry request for the Class B <paramref name="area"/>.</summary>
    private static bool IsOpenBravoRequestFor(AircraftState aircraft, string area) =>
        (aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.AirspaceEntry } open)
        && (open.AirspaceClass == nameof(AirspaceClass.Bravo))
        && string.Equals(open.AirspaceIdent, area, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Below <see cref="GoAroundPhase.NoTurnAgl"/> AGL the pilot does not orbit: it says "unable to hold, continuing." once per
    /// boundary encounter (<see cref="AircraftState.InPhaseHoldUnableArea"/>) and flies on under the altitude cap. A Class B
    /// surface area starts at the surface, so near it below 400 ft the pilot flies into it uncleared: the owner's accepted
    /// trade-off for not turning that low. When it cannot speak this second it says it the first second it can.
    /// </summary>
    private static void AdviseUnableToHold(AircraftState aircraft, SimScenarioState scenario, AirspaceVolume volume, Phase current, double agl)
    {
        string area = ImplicitBravoClearance.AreaName(volume);
        if (string.Equals(aircraft.InPhaseHoldUnableArea, area, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Log.BoundaryHoldNoOrbitForTheClass(aircraft.Callsign, area, agl);
        if (!CanRequestBravoClearance(aircraft, scenario.StudentPosition))
        {
            Log.BoundaryHoldUnableToHoldWaitsThe(aircraft.Callsign);
            return;
        }

        PilotResponder.QueueSoloPilotTransmission(
            aircraft,
            PilotResponder.BuildUnableToHold(aircraft),
            PilotTransmissionKind.Proactive,
            initialContact: false
        );
        aircraft.InPhaseHoldUnableArea = area;
        aircraft.InPhaseHoldUnableSeenAtSeconds = scenario.ElapsedSeconds;
        aircraft.InPhaseHoldUnablePhase = current.Name;
        Log.BoundaryHoldSaidUnableToHoldFor(aircraft.Callsign, area);
    }

    /// <summary>
    /// Ends the below-400 ft encounter the pilot said "unable to hold" for once it is over
    /// (<see cref="IsUnableEncounterOver"/>); while the entry is projected, keeps its last-seen second.
    /// </summary>
    private static void ExpireUnableToHoldEncounter(AircraftState aircraft, double nowSeconds, Phase current, AirspaceBoundaryCrossing? crossing)
    {
        if (aircraft.InPhaseHoldUnableArea is not { } area)
        {
            return;
        }

        bool projected =
            (crossing is not null) && string.Equals(ImplicitBravoClearance.AreaName(crossing.Volume), area, StringComparison.OrdinalIgnoreCase);
        if (IsUnableEncounterOver(aircraft, area, current, projected, nowSeconds))
        {
            EndUnableToHoldEncounter(aircraft);
            Log.BoundaryHoldUnableToHoldEncounterWith(aircraft.Callsign, area);
        }
        else if (projected)
        {
            aircraft.InPhaseHoldUnableSeenAtSeconds = nowSeconds;
        }
    }

    /// <summary>
    /// Whether the below-400 ft encounter with the Class B <paramref name="area"/> is over: a clearance into it is held, the
    /// current phase is another, or <see cref="UnableToHoldEncounterGapSeconds"/> have passed with no projected entry into
    /// it (<paramref name="projected"/>). A ray that drops out briefly does not end it.
    /// </summary>
    private static bool IsUnableEncounterOver(AircraftState aircraft, string area, Phase current, bool projected, double nowSeconds)
    {
        double seenAt = aircraft.InPhaseHoldUnableSeenAtSeconds ?? nowSeconds;
        return aircraft.IsClearedIntoBravo(area)
            || !string.Equals(aircraft.InPhaseHoldUnablePhase, current.Name, StringComparison.Ordinal)
            || (!projected && ((nowSeconds - seenAt) >= UnableToHoldEncounterGapSeconds));
    }

    /// <summary>Ends a below-400 ft boundary encounter: the next one draws its own "unable to hold".</summary>
    private static void EndUnableToHoldEncounter(AircraftState aircraft)
    {
        aircraft.InPhaseHoldUnableArea = null;
        aircraft.InPhaseHoldUnableSeenAtSeconds = null;
        aircraft.InPhaseHoldUnablePhase = null;
    }

    /// <summary>Out of the in-phase scope: the below-400 ft encounter is over and an owed orbit advisory is dropped.</summary>
    private static void EndInPhaseLatches(AircraftState aircraft)
    {
        EndUnableToHoldEncounter(aircraft);
        aircraft.InPhaseOrbitAdvisoryOwed = null;
        aircraft.InPhaseWarnedArea = null;
    }

    private static bool IsUnderOwnBravoCap(AircraftState aircraft, AirspaceVolume volume) =>
        (volume.Class == AirspaceClass.Bravo)
        && (aircraft.BravoCap is { } cap)
        && string.Equals(cap.AreaName, AirspaceDatabase.ClassBAreaName(volume), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The pilot's own cap beneath a Class B shelf while a phase runs, solo training only: an RPO session flies every
    /// command as given, and a cap standing when the session stops being solo is released on its next step. An uncleared
    /// VFR aircraft in scope (<see cref="BravoCapScope.Applies"/>) under a shelf, or entering one within
    /// <see cref="BravoCapScope.LookaheadSeconds"/>, gets <see cref="AircraftState.BravoCap"/>, which caps the ceiling at the
    /// level the free-flight level-off uses, lowered under a lower shelf of the same Class B ahead. A controller altitude
    /// command ends the cap (<see cref="AircraftState.NoteControllerAltitudeCommand"/>) and it is judged afresh here; one
    /// that still reaches the shelf draws one unable per command (AIM 5-5-6.a.3; AIM 4-4-1.b; 7110.65 §7-9-2 NOTE 1). The
    /// cap ends on a Class B clearance, laterally clear of the Class B, IFR or on the ground.
    /// </summary>
    public static void TickBravoCap(AircraftState aircraft, SimScenarioState scenario, AirspaceDatabase airspace)
    {
        if (!scenario.SoloTrainingMode)
        {
            ReleaseBravoCap(aircraft, "the session is no longer solo training");
            return;
        }

        if (aircraft.BravoCap is { } cap)
        {
            if (aircraft.Targets.AltitudeCeiling == cap.Ceiling)
            {
                TickStandingBravoCap(aircraft, cap, scenario, airspace);
                return;
            }

            Log.ClassBCapUnderReplacedBy(aircraft.Callsign, cap.CapFtMsl, cap.AreaName, aircraft.Targets.AltitudeCeiling);

            aircraft.DropBravoCap();
        }

        TryStartBravoCap(aircraft, scenario, airspace);
    }

    private static void TickStandingBravoCap(AircraftState aircraft, BravoCap cap, SimScenarioState scenario, AirspaceDatabase airspace)
    {
        if (BravoCapScope.ReleaseReason(aircraft, cap, airspace) is { } reason)
        {
            ReleaseBravoCap(aircraft, reason);
            return;
        }

        TryLowerBravoCap(aircraft, cap, scenario, airspace);
    }

    private static void ReleaseBravoCap(AircraftState aircraft, string reason)
    {
        if (aircraft.BravoCap is not { } cap)
        {
            return;
        }

        Log.ClassBCapUnderReleased(aircraft.Callsign, cap.CapFtMsl, cap.AreaName, reason);

        aircraft.ReleaseBravoCap();
    }

    /// <summary>
    /// Lowers a standing cap (never raises it) when the aircraft is under, or within the look-ahead reaches, a lower shelf
    /// of the same Class B: the pilot descends beneath the lower shelf rather than fly into it. Only a shelf whose floor is
    /// below the floor of the cap's own shelf counts, so a course swing never re-judges the cap under its own shelf.
    /// </summary>
    private static void TryLowerBravoCap(AircraftState aircraft, BravoCap cap, SimScenarioState scenario, AirspaceDatabase airspace)
    {
        if (airspace.FindById(cap.VolumeId) is not { } own)
        {
            return;
        }

        AirspaceVolume? lowest = null;
        int lowestCap = cap.CapFtMsl;
        foreach (AirspaceVolume volume in BravoCapScope.ShelvesAlongTrack(aircraft, cap.AreaName, airspace))
        {
            if ((volume.LowerFtMsl < own.LowerFtMsl) && (ResolveBravoCapFt(aircraft, volume, scenario) is { } capFt) && (capFt < lowestCap))
            {
                lowest = volume;
                lowestCap = capFt;
            }
        }

        if (lowest is null)
        {
            return;
        }

        aircraft.StartBravoCap(cap with { VolumeId = lowest.Id, CapFtMsl = lowestCap });
        Log.ClassBCapLoweredFromTo(aircraft.Callsign, cap.CapFtMsl, lowestCap, lowest.Id, lowest.LowerFtMsl);
    }

    /// <summary>
    /// The cap beneath <paramref name="volume"/>: the free-flight level-off's level, but never below a controller-assigned
    /// altitude that is itself below the floor (a "maintain 3,500" under a 4,000 floor is flown at 3,500). Null under a
    /// surface area, where there is no flyable airspace beneath.
    /// </summary>
    private static int? ResolveBravoCapFt(AircraftState aircraft, AirspaceVolume volume, SimScenarioState scenario)
    {
        if (ResolveLevelOffCeiling(aircraft, volume, scenario.MagneticModelDateUtc) is not { } levelOff)
        {
            return null;
        }

        return ((aircraft.Targets.AssignedAltitude is { } assigned) && (assigned < volume.LowerFtMsl) && (assigned > levelOff))
            ? (int)assigned
            : levelOff;
    }

    private static void TryStartBravoCap(AircraftState aircraft, SimScenarioState scenario, AirspaceDatabase airspace)
    {
        if (!BravoCapScope.Applies(aircraft, airspace) || (BravoCapScope.FindCappingVolume(aircraft, airspace) is not { } volume))
        {
            return;
        }

        if (ResolveBravoCapFt(aircraft, volume, scenario) is not { } capFt)
        {
            return;
        }

        int? unable = BravoCapScope.ConflictingAssignment(aircraft, volume);
        var cap = new BravoCap(
            AirspaceDatabase.ClassBAreaName(volume),
            volume.Id,
            capFt,
            aircraft.Targets.AltitudeCeiling,
            aircraft.Targets.TargetAltitude
        );
        aircraft.StartBravoCap(cap);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ClassBCapSetAtUnder(aircraft.Callsign, cap.Ceiling, cap.AreaName, volume.LowerFtMsl, aircraft.Phases?.CurrentPhase?.Name, unable);
        }

        // Once per controller command: a cap released and started again (a touch-and-go, a brief lateral clear) does not
        // advise again for a command already answered.
        if ((unable is { } assigned) && aircraft.IsAirspaceUnableDue)
        {
            PilotSpeechText line = PilotResponder.BuildUnableAirspaceAltitude(aircraft, assigned, capFt, "bravo");
            PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Readback, initialContact: false);
            aircraft.MarkAirspaceUnableAdvised();
        }
    }

    /// <summary>
    /// Ends the solo Class B clearance once the aircraft has left that Class B (7110.65 §7-9-3.b). Before it has first
    /// been laterally inside the cleared Class B nothing here ends it: a clearance given while turning, on the outbound
    /// half of an orbit or minutes out is kept until it is used. Once it has been inside, the clearance ends when the
    /// aircraft has been laterally outside every volume of that Class B, with no entry into it projected within
    /// <see cref="ImplicitBravoClearance.EntryLookaheadSeconds"/>, for <see cref="ImplicitBravoClearance.ExitGraceSeconds"/>
    /// without a break. Laterally inside, whatever the altitude, it marks the Class B entered. A frequency change does not
    /// end it, and on the ground it is left alone.
    /// </summary>
    public static void TickBravoClearanceExpiry(AircraftState aircraft, AirspaceDatabase airspace, double nowSeconds)
    {
        if ((aircraft.ClearedBravoIdent is not { } ident) || aircraft.IsOnGround)
        {
            return;
        }

        if (ImplicitBravoClearance.IsLaterallyInside(aircraft.Position, ident, airspace))
        {
            aircraft.MarkClearedBravoEntered();
            return;
        }

        if (!aircraft.HasEnteredClearedBravo)
        {
            return;
        }

        if (IsClearedBravoEntryProjected(aircraft, ident, airspace))
        {
            aircraft.ClearBravoExit();
            return;
        }

        double outsideSeconds = aircraft.MarkOutsideClearedBravo(nowSeconds);
        if (outsideSeconds < ImplicitBravoClearance.ExitGraceSeconds)
        {
            return;
        }

        Log.ClassBClearanceIntoEndsS(aircraft.Callsign, ident, outsideSeconds);

        aircraft.EndBravoClearance();
    }

    /// <summary>
    /// The one "{callsign}, any estimate on the bravo?" of a pilot told to remain outside a Class B it was waiting on,
    /// once its ask is due (<see cref="ImplicitBravoClearance.ApplyRemainOutside"/>). It is recorded as an open
    /// airspace-entry request for that Class B, so the controller can answer it: a second <c>RMOB</c> denies it, a
    /// <c>CLBRV</c> clears the aircraft in, and the tracker repeats it once if it goes unanswered. Like the Class B request,
    /// it waits for the pilot to be free to call the student; on the ground it waits. A pilot sent to another frequency
    /// drops the ask and keeps the instruction (AIM 4-4-10.a).
    /// </summary>
    public static void TickRemainOutsideBravoAsk(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        if ((aircraft.RemainOutsideBravo is not { AskDueSeconds: { } due } remain) || aircraft.IsOnGround)
        {
            return;
        }

        if (aircraft.IsTunedAwayFrom(scenario.StudentPosition))
        {
            Log.OffTheFrequencyTheRMOBAsk(aircraft.Callsign, remain.Ident);

            aircraft.CancelRemainOutsideAsk();
            return;
        }

        if ((scenario.ElapsedSeconds < due) || !CanRequestBravoClearance(aircraft, scenario.StudentPosition))
        {
            return;
        }

        Log.AsksForAnEstimateOnUnder(aircraft.Callsign, remain.Ident);

        PilotSpeechText line = PilotResponder.BuildBravoEstimateAsk(aircraft);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.AirspaceEntry,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Airspace(AirspaceClass.Bravo, remain.Ident, airportLookup(remain.Ident) ?? aircraft.Position)
        );
        aircraft.MarkRemainOutsideAskVoiced();
    }

    /// <summary>
    /// Whether an entry into the Class B named <paramref name="ident"/> is projected within
    /// <see cref="ImplicitBravoClearance.EntryLookaheadSeconds"/>, whatever other Class B the track crosses first.
    /// </summary>
    private static bool IsClearedBravoEntryProjected(AircraftState aircraft, string ident, AirspaceDatabase airspace) =>
        AirspaceDatabase.FindFirstProjectedEntry(
            aircraft,
            ImplicitBravoClearance.EntryLookaheadSeconds,
            ImplicitBravoClearance.VolumesOf(ident, airspace)
        )
            is not null;

    /// <summary>
    /// The pilot is free to call the student for a Class B clearance: in contact with the student and not sent to another
    /// frequency, nothing queued to say, and no request open that holds its calls back. An unanswered initial call does not
    /// hold it back: the Class B call replaces it (<see cref="PilotRequestTracker.RecordRequest"/>) and is itself a new call
    /// to the student. Whether it already holds the clearance into the Class B ahead is asked of that Class B
    /// (<see cref="TryRequestBravoClearance"/>).
    /// </summary>
    private static bool CanRequestBravoClearance(AircraftState aircraft, TrackOwner? studentPosition) =>
        aircraft.HasMadeInitialContact
        && !aircraft.IsTunedAwayFrom(studentPosition)
        && (aircraft.PendingPilotTransmissions.Count == 0)
        && (aircraft.PendingPilotRequest is not { BlocksOtherCalls: true, Kind: not PilotPendingRequestKind.InitialContact });

    private static LatLon ResolveReference(AirspaceBoundaryCrossing crossing, Func<string, LatLon?> airportLookup) =>
        airportLookup(crossing.Volume.Ident) ?? airportLookup(crossing.Volume.IcaoId) ?? crossing.Intersection;

    /// <summary>
    /// The Class B entry a VFR pilot asks for, or null: the first Class B entry projected along the present track within
    /// <paramref name="lookaheadSeconds"/>, entered through its side (a climb into a shelf from beneath it is not asked
    /// for), into a Class B the pilot is not cleared into. A pilot cleared into one Class B still asks for a different one
    /// ahead; one told to remain outside a Class B does not ask for it again: its one ask is scheduled
    /// (<see cref="TickRemainOutsideBravoAsk"/>). The Class B request (<see cref="TryRequestBravoClearance"/>) and the
    /// airborne check-in (<see cref="PilotResponder.CheckInBravoEntry"/>) each pass their own lookahead.
    /// </summary>
    internal static AirspaceBoundaryCrossing? FindRequestableBravoEntry(AircraftState aircraft, AirspaceDatabase airspace, double lookaheadSeconds)
    {
        AirspaceBoundaryCrossing? crossing = airspace.FindFirstProjectedEntry(aircraft, lookaheadSeconds, AirspaceClass.Bravo);
        if ((crossing is null) || crossing.Volume.ContainsLateral(aircraft.Position))
        {
            return null;
        }

        string area = ImplicitBravoClearance.AreaName(crossing.Volume);
        return (aircraft.IsClearedIntoBravo(area) || aircraft.IsRemainOutsideBravo(area)) ? null : crossing;
    }

    /// <summary>
    /// The pilot calls for a Class B clearance ahead of the boundary (7110.65 §7-9-2.a; AIM 3-2-3) when the track
    /// enters Class B through its side within <see cref="ImplicitBravoClearance.EntryLookaheadSeconds"/>, and records it
    /// as an open airspace-entry request, which the tracker repeats until the controller answers. Like the arrival
    /// approach request, it waits until the pilot is in contact with the student, the frequency queue is clear, and no
    /// other request is open. A pilot the student has sent to another frequency (<c>CT</c>/<c>FCA</c>) no longer calls
    /// the student. A climb into a shelf from beneath it draws no call: the pilot levels off under the shelf by choice
    /// and says nothing (issue #154).
    /// </summary>
    private static void TryRequestBravoClearance(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup
    )
    {
        if (!CanRequestBravoClearance(aircraft, scenario.StudentPosition))
        {
            return;
        }

        if (FindRequestableBravoEntry(aircraft, airspace, ImplicitBravoClearance.EntryLookaheadSeconds) is not { } crossing)
        {
            return;
        }

        AirspaceVolume volume = crossing.Volume;
        string ident = ImplicitBravoClearance.AreaName(volume);
        BravoClearanceWording wording = ImplicitBravoClearance.WordingFor(aircraft, volume.Ident, airspace, airportLookup);
        PilotSpeechText line = PilotResponder.BuildBravoClearanceRequest(aircraft, wording);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.AirspaceEntry,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Airspace(AirspaceClass.Bravo, ident, ResolveReference(crossing, airportLookup))
        );
        request.BravoWording = wording;
    }

    /// <summary>
    /// A VFR pilot choosing their own altitude says nothing — real pilots don't narrate self-avoidance
    /// (issue #154). But an altitude the controller assigned is a clearance the pilot cannot legally fly,
    /// and AIM 5-5-6.a.3 requires them to say so and offer what they can do instead. Fires once per
    /// assignment: the hold installed straight after this suppresses the boundary tick until the
    /// controller changes something.
    /// </summary>
    private static void AnnounceUnableAssignedAltitude(AircraftState aircraft, AirspaceVolume volume, int? levelOffCeiling)
    {
        if (levelOffCeiling is not { } ceiling || aircraft.Targets.AssignedAltitude is not { } assigned || assigned < volume.LowerFtMsl)
        {
            return;
        }

        // Under a Class B shelf the unable is once per controller command, shared with the in-phase cap that may take this
        // level-off over (AircraftState.AirspaceUnableAdvisedCommand).
        bool bravo = volume.Class == AirspaceClass.Bravo;
        if (bravo && !aircraft.IsAirspaceUnableDue)
        {
            return;
        }

        PilotSpeechText line = PilotResponder.BuildUnableAirspaceAltitude(aircraft, (int)assigned, ceiling, bravo ? "bravo" : "charlie");
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Readback, initialContact: false);
        if (bravo)
        {
            aircraft.MarkAirspaceUnableAdvised();
        }
    }

    /// <summary>
    /// The altitude the pilot levels at beneath <paramref name="volume"/>, or null when there is no flyable
    /// airspace under it (a surface area) and the aircraft must turn away instead. The surface reference is
    /// the volume's primary airport; without it the AGL check falls back to MSL, which is conservative
    /// everywhere the fixture covers.
    /// </summary>
    private static int? ResolveLevelOffCeiling(AircraftState aircraft, AirspaceVolume volume, DateTime magneticModelDateUtc)
    {
        NavigationDatabase navDb = Data.NavigationDatabase.Instance;
        double surfaceElevation = navDb?.GetAirportElevation(volume.Ident) ?? navDb?.GetAirportElevation(volume.IcaoId) ?? 0;
        double magneticCourse = aircraft.TrueTrack.ToMagnetic(MagneticDeclination.GetDeclination(aircraft.Position, magneticModelDateUtc)).Degrees;
        return AirspaceAvoidance.LevelOffCeilingFt(volume.LowerFtMsl, magneticCourse, surfaceElevation);
    }

    private static bool EntryGateSatisfied(AircraftState aircraft, AirspaceVolume volume) =>
        volume.Class switch
        {
            AirspaceClass.Bravo => aircraft.IsClearedIntoBravo(ImplicitBravoClearance.AreaName(volume)),
            AirspaceClass.Charlie => aircraft.HasMadeInitialContact && aircraft.HasControllerAcknowledgedInitialContact,
            _ => true,
        };
}

internal static partial class PilotProactiveLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: airborne check-in held, pilot tuned to {Tuned}")]
    internal static partial void AirborneCheckInHeldPilotTuned(this ILogger logger, string callsign, TrackOwner tuned);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: request lower, {Above:F0} ft above the profile (threshold {Threshold:F0} ft), reopened {Reopen}"
    )]
    internal static partial void RequestLowerFtAboveTheProfile(this ILogger logger, string callsign, double above, double threshold, bool reopen);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: request further clearance, {Airport} {Minutes} min ahead")]
    internal static partial void RequestFurtherClearanceMinAhead(this ILogger logger, string callsign, string airport, int minutes);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: level {Level} below the leg's {Until}, request higher")]
    internal static partial void LevelBelowTheLegSRequest(this ILogger logger, string callsign, int level, int until);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: reports holding over {Airport}")]
    internal static partial void ReportsHoldingOver(this ILogger logger, string callsign, string airport);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Callsign}: no field elevation for destination {Destination}, no request for lower")]
    internal static partial void NoFieldElevationForDestinationNo(this ILogger logger, string callsign, string destination);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: no field elevation for destination {Destination}, no request for lower")]
    internal static partial void NoFieldElevationForDestinationNo2(this ILogger logger, string callsign, string destination);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: reached the reported altitude {Altitude} at {Current:F0} ft")]
    internal static partial void ReachedTheReportedAltitudeAtFt(this ILogger logger, string callsign, int altitude, double current);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: report reaching {Altitude} lapsed, assigned {Assigned}")]
    internal static partial void ReportReachingLapsedAssigned(this ILogger logger, string callsign, int altitude, int assigned);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: left the reported altitude {Altitude} at {Current:F0} ft")]
    internal static partial void LeftTheReportedAltitudeAtFt(this ILogger logger, string callsign, int altitude, double current);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: report leaving {Altitude} lapsed, assigned {Assigned} stops short")]
    internal static partial void ReportLeavingLapsedAssignedStopsShort(this ILogger logger, string callsign, int altitude, int assigned);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[BoundaryHold] {Callsign}: held again {Seconds} s after a self-release at the {Area} Class B"
    )]
    internal static partial void BoundaryHoldHeldAgainSAfterA(this ILogger logger, string callsign, int seconds, string area);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: Class B cap {Cap} under {Area} replaced by a phase's own ceiling {Ceiling}, re-judged"
    )]
    internal static partial void ClassBCapUnderReplacedBy(this ILogger logger, string callsign, int cap, string area, double? ceiling);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: Class B cap {Cap} under {Area} released, {Reason}")]
    internal static partial void ClassBCapUnderReleased(this ILogger logger, string callsign, int cap, string area, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: Class B cap lowered from {Old} to {New} under the lower shelf {Volume} (floor {Floor})"
    )]
    internal static partial void ClassBCapLoweredFromTo(this ILogger logger, string callsign, int old, int @new, string volume, int floor);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: Class B cap set at {Ceiling} under {Area} (floor {Floor}, phase {Phase}, unable {Unable})"
    )]
    internal static partial void ClassBCapSetAtUnder(
        this ILogger logger,
        string callsign,
        double ceiling,
        string area,
        int floor,
        string? phase,
        int? unable
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: Class B clearance into {Ident} ends, {Seconds:F0}s outside it")]
    internal static partial void ClassBClearanceIntoEndsS(this ILogger logger, string callsign, string ident, double seconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: off the frequency, the RMOB ask for {Ident} is cancelled")]
    internal static partial void OffTheFrequencyTheRMOBAsk(this ILogger logger, string callsign, string ident);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: asks for an estimate on {Ident} under RMOB")]
    internal static partial void AsksForAnEstimateOnUnder(this ILogger logger, string callsign, string ident);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[BoundaryHold] {Callsign}: RPO warning: {Phase} path enters the {Area} Class B in {Seconds:F0} s"
    )]
    internal static partial void BoundaryHoldRPOWarningPathEntersThe(this ILogger logger, string callsign, string phase, string area, double seconds);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[BoundaryHold] {Callsign}: orbit {Direction} inserted in front of {Phase} for the {Area} Class B (tuned away: {TunedAway})"
    )]
    internal static partial void BoundaryHoldOrbitInsertedInFrontOf(
        this ILogger logger,
        string callsign,
        TurnDirection direction,
        string phase,
        string area,
        bool tunedAway
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[BoundaryHold] {Callsign}: orbit advisory for the {Area} Class B dropped unsaid, the orbit is over"
    )]
    internal static partial void BoundaryHoldOrbitAdvisoryForTheClass(this ILogger logger, string callsign, string area);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[BoundaryHold] {Callsign}: said the orbit advisory for the {Area} Class B (remain outside: {RemainOutside})"
    )]
    internal static partial void BoundaryHoldSaidTheOrbitAdvisoryFor(this ILogger logger, string callsign, string area, bool remainOutside);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[BoundaryHold] {Callsign}: no orbit for the {Area} Class B at {Agl:F0} ft AGL")]
    internal static partial void BoundaryHoldNoOrbitForTheClass(this ILogger logger, string callsign, string area, double agl);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[BoundaryHold] {Callsign}: unable to hold waits, the pilot cannot speak this second")]
    internal static partial void BoundaryHoldUnableToHoldWaitsThe(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[BoundaryHold] {Callsign}: said unable to hold for the {Area} Class B")]
    internal static partial void BoundaryHoldSaidUnableToHoldFor(this ILogger logger, string callsign, string area);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[BoundaryHold] {Callsign}: unable-to-hold encounter with the {Area} Class B over")]
    internal static partial void BoundaryHoldUnableToHoldEncounterWith(this ILogger logger, string callsign, string area);
}
