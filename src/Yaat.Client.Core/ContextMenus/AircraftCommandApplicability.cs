using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// Single source of truth for whether a tower / ground / landing / pattern command
/// is contextually valid for an aircraft's current state. The three right-click menu
/// surfaces (the aircraft list, the Ground view and the Scope) all consult these predicates so
/// they show only commands that make sense for the aircraft, and stay consistent.
///
/// The aircraft phase strings and IFR/VFR rules encoded here were validated against
/// FAA 7110.65 §3-9/§3-10 and AIM 4-3-23, cross-checked with the command handlers
/// (PatternCommandHandler / DepartureClearanceHandler / GroundCommandHandler).
///
/// <para>The phase-based predicates only suppress UI clutter — the command handlers still
/// reject a maneuver that makes no sense from the aircraft's current state. The flight-rules
/// predicates are different: the simulation does not gate on IFR-vs-VFR at all, so the
/// <see cref="VfrCommandsForIfr"/> checks here are the enforcement for menu-issued commands
/// (typed commands go through <c>VfrCommandGate</c>). Dropping a mode check here means
/// the command goes through.</para>
/// </summary>
public static class AircraftCommandApplicability
{
    /// <summary>
    /// Special-purpose / emergency beacon codes (7500 hijack, 7600 radio failure, 7700 emergency, plus
    /// 7400 lost-link and 7777 military interceptor). CRC STARS suppresses the code-mismatch indicator
    /// while the reported code is one of these — the emergency condition takes visual priority.
    /// </summary>
    private static readonly HashSet<uint> SpecialPurposeCodes = [7400, 7500, 7600, 7700, 7777];

    /// <summary>
    /// Airborne phases where the aircraft has a pending landing (instrument approach or
    /// VFR pattern circuit). Landing/option/go-around clearances are issued throughout
    /// this window, not just on final (7110.65 §3-10-5, AIM 4-3-23).
    /// </summary>
    private static bool IsPendingLandingPhase(string phase)
    {
        return phase
            is "FinalApproach"
                or "ApproachNav"
                or "InterceptCourse"
                or "Pattern Entry"
                or "Upwind"
                or "Crosswind"
                or "Downwind"
                or "Base"
                or "MidfieldCrossing";
    }

    /// <summary>
    /// Transient maneuvers that interrupt an approach or pattern — controller-commanded
    /// 360/270 orbits ("TurnL360"/"TurnR270"), S-turns, an instrument procedure turn, or a
    /// teardrop holding-pattern entry — drop the approach/leg name from CurrentPhase. They
    /// only count as "on an arrival" when a landing is still pending (see <see cref="IsOnArrival"/>),
    /// which excludes an enroute aircraft given a 360 for spacing.
    /// </summary>
    private static bool IsTransientArrivalManeuver(string phase) =>
        phase is "S-Turns" or "ProcedureTurn" or "TeardropReentry" || phase.StartsWith("Turn", StringComparison.Ordinal);

    /// <summary>True when a landing phase is still pending anywhere in the phase sequence.</summary>
    private static bool HasPendingLandingPhase(IMenuAircraft ac)
    {
        if (string.IsNullOrEmpty(ac.PhaseSequence))
        {
            return false;
        }

        foreach (string name in ac.PhaseSequence.Split(" > "))
        {
            if (name is "FinalApproach" or "Landing" or "Landing-H")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the aircraft is on an approach or in the pattern with a landing pending —
    /// either by its current leg/approach phase, or while in a transient maneuver that still
    /// has a landing pending in the sequence.
    /// </summary>
    private static bool IsOnArrival(IMenuAircraft ac)
    {
        string phase = ac.CurrentPhase;
        return IsPendingLandingPhase(phase) || (IsTransientArrivalManeuver(phase) && HasPendingLandingPhase(ac));
    }

    internal static bool IsGroundPhase(string phase)
    {
        return phase
                is "At Parking"
                    or "Pushback"
                    or "Holding After Pushback"
                    or "Taxiing"
                    or "Holding In Position"
                    or "Crossing Runway"
                    or "Runway Exit"
                    or "Holding After Exit"
                    or "AirTaxi"
                    or "LiningUp"
                    or "LinedUpAndWaiting"
            || HoldShortMenuHelper.IsHoldingShort(phase)
            || phase.StartsWith("Following", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the aircraft flies a pattern circuit: its phase sequence holds an Upwind, Crosswind, Downwind or Base phase, the
    /// circuit phases the sim's <c>REPORT</c> leg forms need. Pattern Entry and MidfieldCrossing alone are no circuit, and a
    /// straight-in final is none.
    /// </summary>
    public static bool IsInPatternCircuit(IMenuAircraft ac)
    {
        if (string.IsNullOrEmpty(ac.PhaseSequence))
        {
            return false;
        }

        foreach (string name in ac.PhaseSequence.Split(" > "))
        {
            if (name is "Upwind" or "Crosswind" or "Downwind" or "Base")
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsPatternPhase(string phase) =>
        phase is "Pattern Entry" or "Upwind" or "Crosswind" or "Downwind" or "Base" or "MidfieldCrossing";

    internal static bool IsHoldingPhase(string phase) => phase is "HoldingPattern" or "HPP-L" or "HPP-R" or "HPP" or "HoldingAtFix" or "ProceedToFix";

    internal static bool IsTurnPhase(string phase) => phase is "S-Turns" || phase.StartsWith("Turn", StringComparison.Ordinal);

    // --- Live traffic ---

    /// <summary>
    /// Whether the sim will accept flight / ground commands for this aircraft at all. A live-traffic shadow
    /// (<see cref="IMenuAircraft.IsLiveTraffic"/>) is read-only until assumed — the server rejects every such
    /// command with "ASSUME first" — but a command sent to one the sim would auto-assume
    /// (<see cref="CanAssume"/>) counts as controllable: the dispatcher assumes the shadow and applies the
    /// command in the same call, exactly as it does for a typed command. A surface shadow is never assumable
    /// and stays uncontrollable, so no maneuver predicate below offers anything for it.
    /// </summary>
    public static bool IsControllable([NotNullWhen(true)] IMenuAircraft? ac) => ac is not null && (!ac.IsLiveTraffic || CanAssume(ac));

    /// <summary>
    /// A controllable aircraft in the air, which a point menu's heading, direct-to and hold items command toward the
    /// right-clicked point.
    /// </summary>
    public static bool IsAirborneControllable([NotNullWhen(true)] IMenuAircraft? ac) => IsControllable(ac) && !ac.IsOnGround;

    /// <summary>
    /// Assume control of a live-traffic shadow (<c>ASSUME</c>): airborne shadows only. Surface shadows come from
    /// ASDE-X with no flight plan or air vector to seed a simulated aircraft from, so they are never assumable.
    /// </summary>
    public static bool CanAssume(IMenuAircraft? ac) => ac is { IsLiveTraffic: true, IsOnGround: false };

    /// <summary>
    /// A live-traffic shadow that cannot be assumed (<see cref="CanAssume"/>): its menu is read-only, so nothing on it may
    /// command the aircraft.
    /// </summary>
    public static bool IsSurfaceShadow([NotNullWhen(true)] IMenuAircraft? ac) => (ac is { IsLiveTraffic: true }) && !CanAssume(ac);

    /// <summary>
    /// Ask-pilot queries ("say altitude", "say heading") — never for a live-traffic shadow, assumable or not:
    /// they are read-only queries and the auto-assume gate skips those (<c>IsReadOnlyQuery</c>), so the server
    /// answers every one of them with "ASSUME first".
    /// </summary>
    public static bool CanAskPilot(IMenuAircraft? ac) => ac is { IsLiveTraffic: false };

    /// <summary>
    /// Edit an aircraft's flight plan — never for a live-traffic shadow, assumable or not: the flight-plan editor
    /// is not a command, so the edit never reaches the dispatcher's auto-assume gate and the server refuses it.
    /// </summary>
    public static bool CanEditFlightPlan(IMenuAircraft? ac) => ac is { IsLiveTraffic: false };

    /// <summary>
    /// Release an assumed aircraft back to the live feed (<c>UNASSUME</c>): only an aircraft the sim is flying
    /// that came from the feed in the first place — the sim refuses it for a scenario aircraft and for a shadow.
    /// </summary>
    public static bool CanUnassume(IMenuAircraft? ac) => ac is { AssumedFromLiveTraffic: true, IsLiveTraffic: false };

    /// <summary>True when the aircraft is operating under VFR.</summary>
    public static bool IsVfr(IMenuAircraft? ac) => ac is not null && string.Equals(ac.FlightRules, "VFR", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the aircraft is operating under IFR.</summary>
    public static bool IsIfr(IMenuAircraft? ac) => ac is not null && string.Equals(ac.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a VFR-only command may be offered for this aircraft: always for a VFR aircraft,
    /// and for an IFR aircraft only when the controller opted into the full set.
    /// </summary>
    private static bool AllowsVfrOnly(IMenuAircraft? ac, VfrCommandsForIfr mode) =>
        IsControllable(ac) && (IsVfr(ac) || mode == VfrCommandsForIfr.All);

    // --- Departures ---

    /// <summary>
    /// Line up and wait — a departure holding short of a runway it can name (the held runway, else the assigned one,
    /// <see cref="HoldShortMenuHelper.HeldRunway(IMenuAircraft?)"/>), or taxiing with a runway assigned.
    /// </summary>
    public static bool CanLineUpAndWait(IMenuAircraft? ac)
    {
        if (!IsControllable(ac) || !ac.IsOnGround)
        {
            return false;
        }

        return IsHoldingShortOfANamedRunway(ac) || IsTaxiingWithAnAssignedRunway(ac);
    }

    /// <summary>
    /// Cleared for takeoff — a departure holding short of a runway it can name
    /// (<see cref="HoldShortMenuHelper.HeldRunway(IMenuAircraft?)"/>), taxiing with a runway assigned (stored as a
    /// deferred clearance applied when the aircraft reaches the runway), lined up, or lining up (the sim upgrades a
    /// line-up in progress). Never once rolling.
    /// </summary>
    public static bool CanClearForTakeoff(IMenuAircraft? ac)
    {
        if (!IsControllable(ac) || !ac.IsOnGround)
        {
            return false;
        }

        return (ac.CurrentPhase is "LinedUpAndWaiting" or "LiningUp") || IsHoldingShortOfANamedRunway(ac) || IsTaxiingWithAnAssignedRunway(ac);
    }

    private static bool IsHoldingShortOfANamedRunway(IMenuAircraft ac) =>
        HoldShortMenuHelper.IsHoldingShort(ac.CurrentPhase) && (HoldShortMenuHelper.HeldRunway(ac) is { Length: > 0 });

    private static bool IsTaxiingWithAnAssignedRunway(IMenuAircraft ac) => (ac.CurrentPhase == "Taxiing") && !string.IsNullOrEmpty(ac.AssignedRunway);

    /// <summary>
    /// Whether to show the VFR-only takeoff modifiers (closed-traffic / pattern entries
    /// off the departure). An IFR departure normally gets a bare CTO, an assigned heading,
    /// or runway heading only; the pattern-relative modifiers appear for it only when the
    /// controller opted into the full VFR command set.
    /// </summary>
    public static bool ShowVfrTakeoffModifiers(IMenuAircraft? ac, VfrCommandsForIfr mode) => AllowsVfrOnly(ac, mode);

    /// <summary>Cancel takeoff clearance — a departure lining up, lined up and waiting, or rolling.</summary>
    public static bool CanCancelTakeoff(IMenuAircraft? ac)
    {
        if (!IsControllable(ac) || !ac.IsOnGround)
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return phase is "LinedUpAndWaiting" or "LiningUp" or "Takeoff";
    }

    // --- Arrivals / pattern landing ---

    /// <summary>
    /// Cleared to land — any phase with a pending landing, plus go-around (re-clear), plus the window
    /// where a pattern entry is queued but has not fired: there is no arrival phase yet, but the
    /// clearance is pre-issued against that entry and applies when it builds its circuit.
    /// </summary>
    public static bool CanClearToLand(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        return IsOnArrival(ac) || ac.HasQueuedPatternEntry || (ac.CurrentPhase == "GoAround");
    }

    /// <summary>
    /// Cleared for the option / touch-and-go / stop-and-go. Same window as "cleared to land", but
    /// these are VFR operations, so an IFR aircraft is only offered them when the controller opted
    /// into the full VFR command set.
    /// </summary>
    public static bool CanIssueVfrOption(IMenuAircraft? ac, VfrCommandsForIfr mode) => CanClearToLand(ac) && AllowsVfrOnly(ac, mode);

    /// <summary>
    /// Cleared for a low approach (the bare <c>LA</c>, with no traffic pattern). Same window as "cleared to land" but for a
    /// go-around, where the sim refuses it, for either flight rules: an IFR aircraft on an approach is cleared to land or for a
    /// low approach.
    /// </summary>
    public static bool CanIssueLowApproach(IMenuAircraft? ac) => IsControllable(ac) && (IsOnArrival(ac) || ac.HasQueuedPatternEntry);

    /// <summary>
    /// Go around / missed approach — pending-landing phases and the climb-out of an
    /// option maneuver. Deliberately NOT offered during "Landing" rollout (a go-around
    /// once committed/decelerating on the runway is a rejected-landing edge case).
    /// </summary>
    public static bool CanGoAround(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return IsOnArrival(ac) || phase is "TouchAndGo" or "StopAndGo" or "LowApproach";
    }

    /// <summary>
    /// Cancel landing clearance — only when a clearance is currently set, either on the circuit the
    /// aircraft is flying or pre-issued against a pattern entry that is still queued.
    /// </summary>
    public static bool CanCancelLandingClearance(IMenuAircraft? ac) =>
        IsControllable(ac) && (!string.IsNullOrEmpty(ac.LandingClearance) || !string.IsNullOrEmpty(ac.PendingLandingClearance));

    /// <summary>
    /// Exit left / right in the landing and runway exit phases, and on final while the server lists the exits ahead
    /// (<see cref="IMenuAircraft.ExitsAhead"/> not null). There is no category test: a helicopter landing to a spot is in
    /// "Landing-H", which matches neither phase, but one rolling out on a runway gets the items as a fixed-wing aircraft does.
    /// </summary>
    public static bool CanExitRunway(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return (phase is "Landing" or "Runway Exit") || (ac.ExitsAhead is not null);
    }

    /// <summary>
    /// Exit left / right on <paramref name="side"/>: <see cref="CanExitRunway(IMenuAircraft?)"/>, and on the rollout, while the
    /// server lists the exits ahead, only with a listed exit on that side. The exit search falls back to the other side when
    /// nothing is makeable on the one asked for, so an exit offered on a side with none would turn the aircraft the opposite way.
    /// With no list (no layout or hold-short data) the side is not judged. On final the side is not judged here either: with no
    /// exit forecast on it the flyout offers only the "Exit at" box over the runway's exits there, and is not built when the
    /// runway has none on that side (<see cref="ExitFlyout.Build"/>).
    /// </summary>
    public static bool CanExitRunway(IMenuAircraft? ac, ExitSide side) =>
        CanExitRunway(ac) && ((ac!.ExitsAhead is not { } exits) || ExitFlyout.IsOnFinal(ac) || exits.Any(row => row.Side == side));

    // --- Ground movement ---

    /// <summary>
    /// Whether the aircraft is on its stand: parked there, or cleared to taxi and waiting there for a parked aircraft that blocks its
    /// turn. The simulation keeps the parking spot of a taxiing aircraft only while it waits, and pushes it as from the gate.
    /// </summary>
    public static bool IsOnItsStand(IMenuAircraft ac) =>
        (ac.CurrentPhase is "At Parking") || ((ac.CurrentPhase is "Taxiing") && !string.IsNullOrEmpty(ac.ParkingSpot));

    /// <summary>
    /// Push back (<c>PUSH</c>, including the heading and spot-destination variants). GroundCommandHandler.TryPushback
    /// accepts an aircraft at a stand and one resting on a ramp spot after a completed pushback ("Holding After
    /// Pushback"), so a pushed aircraft can be repositioned without a TAXI first. It refuses the other two holds
    /// ("Holding After Exit", "Holding In Position"), which therefore get no item — offering one that can only
    /// produce a refusal is worse than offering nothing. The <see cref="IsControllable"/> guard keeps surface
    /// live-traffic shadows, which are never assumable, out; an assumable (airborne) shadow reaches the phase test
    /// below and is refused there, having no ground phase. An aircraft parked on a taxi-out stand
    /// (<see cref="IMenuAircraft.StandDeparture"/>) gets no item: its stand is left under its own power, so every push
    /// entry is hidden, though the sim still accepts a typed <c>PUSH</c> there. A push-back stand and an either stand (pushed
    /// off or taxied out of alike) get every item. After a completed push the aircraft is off its stand, so the stand's
    /// departure no longer gates it.
    /// </summary>
    public static bool CanPushBack(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        return (ac.CurrentPhase is "Holding After Pushback") || (IsOnItsStand(ac) && (ac.StandDeparture != StandDeparture.TaxiOut));
    }

    /// <summary>
    /// A new bare push (<c>PUSH</c>) for a push that has not moved off its stand and waits for an aircraft in its path
    /// (<see cref="IMenuAircraft.PushWaitsOnStand"/>): the sim re-plans a new <c>PUSH</c> of any form but a facing alone
    /// from the stand round every parked aircraft, and the late-parked warning asks the RPO for one. Only the bare Push back item
    /// takes it: Push back, face, Push back to… and Push route… plan from a parked aircraft or one held after its push, so they stay
    /// on <see cref="CanPushBack"/>. The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanRePushWaitingPush(IMenuAircraft? ac) => IsControllable(ac) && (ac.CurrentPhase == "Pushback") && ac.PushWaitsOnStand;

    /// <summary>
    /// Hold position (<c>HOLD</c>) — an aircraft that is moving under its own or a tug's power: a pushback (plain
    /// or to a spot), a taxi, or a taxi-follow. FollowingPhase is named "Following &lt;callsign&gt;", so the prefix
    /// test matches the ground follow; the airborne pattern-follow phase is named "VFR Follow" and is not matched.
    /// The <see cref="IsControllable"/> guard keeps surface live-traffic shadows, which are never assumable, out,
    /// as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanHoldPosition(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return phase is "Pushback" or "Taxiing" || phase.StartsWith("Following", StringComparison.Ordinal);
    }

    /// <summary>
    /// Resume taxi (<c>RES</c>) out of a stationary hold, or as the pre-clear of the taxiway hold short ahead of a rolling
    /// aircraft. To a stationary aircraft the sim's RES clears a hold directive or breaks a ground-conflict stall, and
    /// refuses ("Aircraft is not held") with neither; each of these three phases is also reachable unheld — Holding In
    /// Position after a WARPG, a completed taxi to a spot, or a rejected/cancelled takeoff — so the phase alone cannot gate
    /// the item. A held aircraft still rolling (<c>Taxiing</c> or a <c>Following…</c> phase) is offered RES as well: the sim
    /// clears its hold directive there. To an aircraft rolling free (<c>Taxiing</c> or a <c>Following…</c> phase, not held)
    /// RES clears the next hold short on its route when that is a taxiway or spot bar
    /// (<see cref="IMenuAircraft.BareResPreClearsAhead"/>), and refuses a runway one. The hold-short holds are a
    /// different RES path (<see cref="CanResumeFromHoldShort"/>). The <see cref="IsControllable"/> guard keeps surface
    /// live-traffic shadows, which are never assumable, out, as in <see cref="CanPushBack"/>. Never where the sim refuses RES
    /// (<see cref="IMenuAircraft.ResumeTaxiRefused"/>: a HOLD broke off a follow and nothing comes after its hold).
    /// </summary>
    public static bool CanResumeTaxi(IMenuAircraft? ac)
    {
        if ((!IsControllable(ac)) || ac.ResumeTaxiRefused)
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        if (ac.IsHeld)
        {
            return (phase is "Holding After Exit" or "Holding After Pushback" or "Holding In Position" or "Taxiing")
                || phase.StartsWith("Following", StringComparison.Ordinal);
        }

        bool rolling = (phase == "Taxiing") || phase.StartsWith("Following", StringComparison.Ordinal);
        return rolling && ac.BareResPreClearsAhead;
    }

    /// <summary>
    /// Resume taxi (<c>RES</c>) from a hold-short, the RES path that needs no hold directive: offered while the
    /// aircraft has an active taxi route to continue on. The sim takes RES at a runway-crossing or explicit hold-short
    /// bar and refuses it at a departure-runway bar or the bar ending an incomplete route; both of those end the route,
    /// so an aircraft held there has no active route. The stationary holds are <see cref="CanResumeTaxi"/>'s. The
    /// <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanPushBack"/>. Never where the
    /// sim refuses RES (<see cref="IMenuAircraft.ResumeTaxiRefused"/>: held short with only a broken-off follow's hold after it).
    /// </summary>
    public static bool CanResumeFromHoldShort(IMenuAircraft? ac) =>
        IsControllable(ac) && !ac.ResumeTaxiRefused && HoldShortMenuHelper.IsHoldingShort(ac.CurrentPhase) && ac.HasActiveTaxiRoute;

    /// <summary>
    /// Cross the runway (<c>CROSS</c>) an aircraft is holding short of: the runway comes from the hold-short phase,
    /// else the assigned runway (<see cref="HoldShortMenuHelper.HeldRunway(string, IMenuAircraft?)"/>), and with neither there is no runway
    /// to name. Never at a taxiway or spot bar (<see cref="HoldShortMenuHelper.IsNonRunwayBar"/>), which protects no
    /// runway to cross. The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in
    /// <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanCrossRunway(IMenuAircraft? ac)
    {
        if (!IsControllable(ac))
        {
            return false;
        }

        return IsHoldingShortOfANamedRunway(ac) && !HoldShortMenuHelper.IsNonRunwayBar(ac.CurrentPhase);
    }

    /// <summary>
    /// Check the release window (<c>CFR CHECK</c>) — an aircraft on the ground that has a call-for-release window to
    /// report on. The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanCheckReleaseWindow(IMenuAircraft? ac) => IsControllable(ac) && ac.IsOnGround && ac.HasCfrWindow;

    /// <summary>
    /// Release an aircraft held for release (<c>REL</c>). No on-ground term: a departure can be held for release off the
    /// ground. The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanCheckReleaseWindow"/>.
    /// </summary>
    public static bool CanReleaseHeld(IMenuAircraft? ac) => IsControllable(ac) && ac.IsHeldForRelease;

    /// <summary>
    /// Break a ground conflict (<c>BREAK</c>), which overrides the ground-conflict speed limit for 15 seconds so one
    /// of two mutually stopped aircraft can push through — offered while taxiing, and on a push that has not moved off its
    /// stand and waits for an aircraft in its path (<see cref="IMenuAircraft.PushWaitsOnStand"/>), where it starts the push
    /// now. The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanBreakConflict(IMenuAircraft? ac) =>
        IsControllable(ac) && ((ac.CurrentPhase == "Taxiing") || ((ac.CurrentPhase == "Pushback") && ac.PushWaitsOnStand));

    /// <summary>
    /// Hold short of a point on the taxi route (<c>HS</c>) — offered while taxiing, while following (<c>FOLLOWG</c>: the sim arms it
    /// on the follow route and the assigned route, a limit on the follow) and while holding short
    /// (<see cref="HoldShortMenuHelper.IsHoldingShort"/>), the phases whose route names the targets and the sim accepts
    /// <c>HS</c> in, and in the three stationary holds that accept it with a route (<see cref="CanHoldShortInTheGroundHolds"/>).
    /// The <see cref="IsControllable"/> guard keeps surface live-traffic shadows out, as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanHoldShort(IMenuAircraft? ac) =>
        IsControllable(ac)
        && (
            (ac.CurrentPhase == "Taxiing")
            || ac.CurrentPhase.StartsWith("Following", StringComparison.Ordinal)
            || HoldShortMenuHelper.IsHoldingShort(ac.CurrentPhase)
            || CanHoldShortInTheGroundHolds(ac)
        );

    /// <summary>
    /// Holding In Position, Holding After Exit and Holding After Pushback take an <c>HS</c> on the route they hold, so they
    /// offer it only when there is one: the assigned route (<see cref="IMenuAircraft.HasActiveTaxiRoute"/>) or a rollout TAXI's
    /// stored route (<see cref="IMenuAircraft.HasStoredTaxiRoute"/>), whose bars the aircraft reaches once taxied.
    /// </summary>
    private static bool CanHoldShortInTheGroundHolds(IMenuAircraft ac) =>
        (ac.CurrentPhase is "Holding In Position" or "Holding After Exit" or "Holding After Pushback")
        && (ac.HasActiveTaxiRoute || ac.HasStoredTaxiRoute);

    /// <summary>
    /// Follow another ground aircraft (<c>FOLLOWG</c>) — offered at parking (start up and trail), while taxiing and in
    /// the three stationary holds, unless the matching relative item replaces it
    /// (<see cref="SelectedCanFollowGround"/>). The <see cref="IsControllable"/> guard keeps
    /// surface live-traffic shadows out, as in <see cref="CanPushBack"/>.
    /// </summary>
    public static bool CanFollowBehind(IMenuAircraft? ac, MenuContext context)
    {
        if (!IsControllable(ac) || SelectedCanFollowGround(ac, context))
        {
            return false;
        }

        return TakesGroundFollowInPhase(ac);
    }

    /// <summary>
    /// Give way to another ground aircraft (<c>GW</c>), which needs an assigned taxi route: offered while taxiing and
    /// holding in position, and in the after-exit and after-pushback holds only while the aircraft has an active taxi
    /// route, since an aircraft resting after a runway exit or a push may have none. Never at parking, which has no
    /// route; and not offered when the matching relative item replaces it (<see cref="SelectedCanGiveWayGround"/>). On the landing rollout and
    /// the runway exit it is offered once a TAXI stored a route behind the exit (<see cref="IMenuAircraft.HasStoredTaxiRoute"/>).
    /// </summary>
    public static bool CanGiveWayTo(IMenuAircraft? ac, MenuContext context)
    {
        if (!IsControllable(ac) || SelectedCanGiveWayGround(ac, context))
        {
            return false;
        }

        return TakesGiveWayInPhase(ac);
    }

    /// <summary>
    /// <c>FOLLOWG</c> as a relative item: offered when the relative ground items apply and the previous selection, which
    /// is sent the command, can take it in its phase, or is already following (the sim replaces the follow).
    /// </summary>
    public static bool SelectedCanFollowGround(IMenuAircraft? rightClicked, MenuContext context) =>
        RelativeTraffic.OffersGroundRelative(rightClicked, context)
        && context.PreviousSelection is { } selected
        && (TakesGroundFollowInPhase(selected) || selected.CurrentPhase.StartsWith("Following", StringComparison.Ordinal));

    /// <summary>
    /// <c>GW</c> as a relative item: offered when the relative ground items apply and the previous selection, which is
    /// sent the command, has the phase and taxi route it needs.
    /// </summary>
    public static bool SelectedCanGiveWayGround(IMenuAircraft? rightClicked, MenuContext context) =>
        RelativeTraffic.OffersGroundRelative(rightClicked, context)
        && context.PreviousSelection is { } selected
        && (TakesGiveWayInPhase(selected) || (selected.CurrentPhase.StartsWith("Following", StringComparison.Ordinal) && ShowsGiveWay(selected)));

    /// <summary>The phases that take <c>FOLLOWG</c>.</summary>
    private static bool TakesGroundFollowInPhase(IMenuAircraft ac) =>
        ac.CurrentPhase is "At Parking" or "Taxiing" or "Holding In Position" or "Holding After Exit" or "Holding After Pushback";

    /// <summary>The phase and taxi route that take <c>GW</c>.</summary>
    private static bool TakesGiveWayInPhase(IMenuAircraft ac)
    {
        string phase = ac.CurrentPhase;
        return (phase is "Taxiing" or "Holding In Position")
            || ((phase is "Holding After Exit" or "Holding After Pushback") && ac.HasActiveTaxiRoute)
            || ac.HasStoredTaxiRoute;
    }

    // --- Ground routing ---

    /// <summary>
    /// Draw / preset a taxi route — offered for on-ground aircraft that are parked, taxiing,
    /// or stopped/held/following mid-ground, so a controller can (re)route them from their
    /// current position. Excludes transient runway phases (crossing / exit / line-up) and
    /// airborne states. Drawing sends a fresh TAXI that clears the active ground phase and
    /// re-plans, so the target phases must accept a new TAXI (HoldingInPositionPhase /
    /// FollowingPhase treat it as ClearsPhase). The airborne pattern-follow phase is named
    /// "VFR Follow", so the "Following" prefix here matches only the ground taxi-follow.
    /// Only the quick list widens it, to the line-up and rollout phases (<see cref="WidensDrawTaxiRoute"/>).
    /// </summary>
    public static bool CanDrawTaxiRoute(IMenuAircraft? ac)
    {
        if (!IsControllable(ac) || !ac.IsOnGround)
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return phase is "At Parking" or "Pushback" or "Taxiing" or "Holding After Exit" or "Holding After Pushback" or "Holding In Position"
            || HoldShortMenuHelper.IsHoldingShort(phase)
            || phase.StartsWith("Following", StringComparison.Ordinal);
    }

    // --- Helicopter ---

    /// <summary>
    /// True when the aircraft physically flying is a helicopter (<see cref="IMenuAircraft.Category"/>), the test the sim
    /// refuses <c>ATXI</c> and <c>LAND</c> by. A type the category lookup does not know is no helicopter.
    /// </summary>
    public static bool IsHelicopter([NotNullWhen(true)] IMenuAircraft? ac) => ac is { Category: AircraftCategory.Helicopter };

    /// <summary>
    /// Air taxi (<c>ATXI</c>) — a helicopter on the ground At parking, Holding on ground, Holding short or in Rollout / exit,
    /// the last only once settled as Cross runway waits (<see cref="IsSettledForCrossing"/>): a ground-movement instruction
    /// is not issued on the landing roll before it decelerates (7110.65 §3-10-9.a NOTE). Not while it already moves
    /// (Taxiing): an air-taxiing helicopter is airborne and is offered Land (<see cref="CanLandHelicopter"/>) instead.
    /// Fixed-wing aircraft never see it, the sim refusing it for them.
    /// </summary>
    public static bool CanAirTaxi(IMenuAircraft? ac) =>
        IsControllable(ac)
        && IsHelicopter(ac)
        && ac.IsOnGround
        && (
            (ac.Situation is AircraftSituation.AtParking or AircraftSituation.HoldingOnGround or AircraftSituation.HoldingShort)
            || ((ac.Situation == AircraftSituation.RolloutExit) && IsSettledForCrossing(ac))
        );

    /// <summary>
    /// Land (<c>LAND</c>) at a helipad, parking position or spot — an airborne helicopter in any situation, air-taxiing included.
    /// Fixed-wing aircraft never see it (<c>CLAND</c> is theirs).
    /// </summary>
    public static bool CanLandHelicopter(IMenuAircraft? ac) => IsAirborneControllable(ac) && IsHelicopter(ac);

    // --- Pattern ---

    /// <summary>
    /// Whether the aircraft is in a state where it could be sequenced into the pattern at all:
    /// airborne and either inbound (free-flight), holding, or in a pending-landing phase.
    /// Says nothing about flight rules.
    /// </summary>
    private static bool IsPatternEntryEligible(IMenuAircraft? ac)
    {
        if (!IsControllable(ac) || ac.IsOnGround)
        {
            return false;
        }

        string phase = ac.CurrentPhase;
        return string.IsNullOrEmpty(phase) || IsPendingLandingPhase(phase) || IsHoldingPhase(phase);
    }

    /// <summary>
    /// Enter the traffic pattern on a circuit leg (left/right downwind, base). These put the
    /// aircraft on a full VFR circuit, so an IFR aircraft is only offered them when the
    /// controller opted into the full VFR command set. Straight-in final is separate —
    /// see <see cref="CanEnterFinal"/>.
    /// </summary>
    public static bool CanEnterPattern(IMenuAircraft? ac, VfrCommandsForIfr mode) => IsPatternEntryEligible(ac) && AllowsVfrOnly(ac, mode);

    /// <summary>
    /// Enter straight-in final (EF). This is the one pattern entry an IFR arrival flying a
    /// visual routinely needs — moving it to the parallel runway — so it is offered under the
    /// default setting as well as the full one (issue #317).
    /// </summary>
    public static bool CanEnterFinal(IMenuAircraft? ac, VfrCommandsForIfr mode) =>
        IsPatternEntryEligible(ac) && (IsVfr(ac) || mode != VfrCommandsForIfr.None);

    /// <summary>
    /// In-pattern maneuvers — leg turns, spacing adjustments, orbits, S-turns, offsets. They only
    /// make sense once the aircraft is flying the circuit, so an IFR aircraft is offered them
    /// only when the controller opted into the full VFR command set.
    /// </summary>
    public static bool CanIssuePatternManeuvers(IMenuAircraft? ac, VfrCommandsForIfr mode) => AllowsVfrOnly(ac, mode);

    // --- Quick-list visibility ---
    //
    // These read the server's situation flags and decide only whether a quick command shows in a situation's quick list;
    // All Commands keeps every entry whatever the flags say. Each answers true outside the situation its rule is about.

    /// <summary>
    /// Cleared for takeoff shows while taxiing only within reach of the departure runway's hold line
    /// (<see cref="SituationFlags.NearingDepartureHoldLine"/>); 7110.65 §3-9-10 allows it while taxiing, but further out
    /// it is clutter.
    /// </summary>
    public static bool ShowsTakeoffWhileTaxiing(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.Taxiing) || ac.SituationFlags.HasFlag(SituationFlags.NearingDepartureHoldLine));

    /// <summary>
    /// Cleared for takeoff and Line up and wait show at a hold-short only when it is the departure runway's
    /// (<see cref="SituationFlags.HoldShortIsDepartureRunway"/>): a runway the aircraft only crosses offers neither (§3-7-2).
    /// </summary>
    public static bool ShowsDepartureClearanceAtHoldShort(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.HoldingShort) || ac.SituationFlags.HasFlag(SituationFlags.HoldShortIsDepartureRunway));

    /// <summary>
    /// Cross runway shows at a hold-short only when it is not the departure runway's, which the aircraft departs from
    /// rather than crosses.
    /// </summary>
    public static bool ShowsCrossAtHoldShort(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.HoldingShort) || !ac.SituationFlags.HasFlag(SituationFlags.HoldShortIsDepartureRunway));

    /// <summary>
    /// Resume taxi shows at a hold-short only when it is not the departure runway's, where the sim refuses <c>RES</c>
    /// (<c>HoldingShortPhase.CanAcceptCommand</c>). Its own predicate although <see cref="ShowsCrossAtHoldShort"/> has the
    /// same body: the two rules answer different questions and may part.
    /// </summary>
    public static bool ShowsResumeTaxiAtHoldShort(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.HoldingShort) || !ac.SituationFlags.HasFlag(SituationFlags.HoldShortIsDepartureRunway));

    /// <summary>
    /// Cleared visual shows only for an IFR aircraft that has reported the field or the preceding traffic in sight
    /// (§7-4-3.a, §7-4-3.c.2), the reports the sim checks before it accepts the clearance.
    /// </summary>
    public static bool ShowsClearedVisual(IMenuAircraft? ac) =>
        ac is not null
        && string.Equals(ac.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase)
        && (ac.SituationFlags.HasFlag(SituationFlags.HasReportedFieldInSight) || ac.SituationFlags.HasFlag(SituationFlags.HasReportedTrafficInSight));

    /// <summary>
    /// Report field in sight shows until the pilot reports the field in sight
    /// (<see cref="SituationFlags.HasReportedFieldInSight"/>, §7-4-3.a). The flag clears when the pilot loses sight of the
    /// field, on a go-around off a visual, or on an approach reset, and the entry returns. The server sends the flag for IFR
    /// aircraft only, so a VFR aircraft always keeps the entry.
    /// </summary>
    public static bool ShowsReportFieldInSight(IMenuAircraft? ac) =>
        ac is not null && !ac.SituationFlags.HasFlag(SituationFlags.HasReportedFieldInSight);

    /// <summary>
    /// A speed adjustment (Speed, Reduce to final approach speed) hides inside the final approach fix
    /// (<see cref="SituationFlags.InsideFinalApproachFix"/>, §5-7-1); Resume normal speed is a termination and is not
    /// gated by this rule.
    /// </summary>
    public static bool ShowsSpeedAdjustment(IMenuAircraft? ac) => ac is not null && !ac.SituationFlags.HasFlag(SituationFlags.InsideFinalApproachFix);

    /// <summary>
    /// Exit left / right shows on the rollout only once the aircraft is decelerating
    /// (<see cref="SituationFlags.RolloutDecelerating"/>): no exit instruction immediately after touchdown (§3-10-9 note).
    /// </summary>
    public static bool ShowsRunwayExit(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.RolloutExit) || ac.SituationFlags.HasFlag(SituationFlags.RolloutDecelerating));

    /// <summary>
    /// Push back and Push back to… hide for a helicopter (<see cref="IsHelicopter"/>), whose quick list offers Air taxi
    /// instead; a wheeled one a scenario parks at a gate still finds them under All Commands.
    /// </summary>
    public static bool ShowsPushback(IMenuAircraft? ac) => ac is not null && !IsHelicopter(ac);

    /// <summary>Squawk normal shows for an aircraft on the ground whose transponder sends no reply (standby or off).</summary>
    public static bool ShowsSquawkNormal(IMenuAircraft? ac) =>
        (ac is { IsOnGround: true }) && AircraftTransponder.IsNotReplyingMode(ac.TransponderMode);

    /// <summary>
    /// Squawk assigned code (bare <c>SQ</c>) shows wherever the datablock flags the reported code as wrong
    /// (<see cref="TryGetSquawkMismatch"/>), so an emergency code or a transponder in standby or off never offers it.
    /// </summary>
    public static bool ShowsSquawkAssigned(IMenuAircraft? ac) => ac is not null && TryGetSquawkMismatch(ac, out _, out _);

    /// <summary>
    /// Ident shows in the quick list while no STARS or ERAM position tracks the aircraft: no owner and no owner sector code
    /// (<see cref="IsOwned"/> false). Once a position owns the track, All Commands keeps the entry and the quick list
    /// leaves it out; a missing aircraft shows nothing.
    /// </summary>
    public static bool ShowsIdentWhenUntracked(IMenuAircraft? ac) => (ac is not null) && (!IsOwned(ac));

    /// <summary>
    /// Whether the aircraft has a beacon code assigned, so bare <c>SQ</c> has a code to reset to; without one it would
    /// squawk 0000.
    /// </summary>
    public static bool HasAssignedBeaconCode(IMenuAircraft? ac) => ac is { AssignedBeaconCode: not 0 };

    /// <summary>
    /// Determines whether an aircraft's reported beacon code differs from its assigned code in a way the
    /// datablock should surface, emulating CRC STARS (<c>DisplayElementTracks.BuildFdb</c>). Shows only
    /// when a discrete code is assigned, the transponder is actively squawking (Mode C — not Standby/Off),
    /// the codes differ, and the reported code is not a special-purpose/emergency code. VFR 1200 vs an
    /// assigned discrete DOES surface — the common "pilot hasn't squawked the assigned code yet" case.
    /// <paramref name="reportedCode"/> and <paramref name="assignedCode"/> are 4-digit strings on success.
    /// </summary>
    public static bool TryGetSquawkMismatch(IMenuAircraft ac, out string reportedCode, out string assignedCode)
    {
        reportedCode = "";
        assignedCode = "";

        // Once the pilot has been told to squawk VFR (SQVFR/SQV), the stale assigned discrete code is
        // noise the RPO should ignore — suppress the flash until another beacon code is assigned (which
        // releases the latch). Unlike CRC's FDB-only mismatch line, YAAT flashes at any datablock level
        // as an RPO aid, so this latch — not track ownership — is what turns it off.
        if (ac.CommandedSquawkVfr)
        {
            return false;
        }

        if ((ac.AssignedBeaconCode == 0) || (ac.BeaconCode == ac.AssignedBeaconCode))
        {
            return false;
        }

        // Suppress unless the transponder is actively transmitting a code. Standby/Off already show via the
        // struck-through "ModeC" line, and there is no reported code to compare against.
        if (AircraftTransponder.IsNotReplyingMode(ac.TransponderMode))
        {
            return false;
        }

        if (SpecialPurposeCodes.Contains(ac.BeaconCode))
        {
            return false;
        }

        reportedCode = ac.BeaconCode.ToString("0000", CultureInfo.InvariantCulture);
        assignedCode = ac.AssignedBeaconCode.ToString("0000", CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// Cleared for takeoff and Line up and wait hide while a hold-for-release keeps the departure from departing: the sim
    /// refuses CTO, CTOPP and LUAW for a held aircraft until it is released.
    /// </summary>
    public static bool ShowsDepartureClearanceWhileHeld(IMenuAircraft? ac) => ac is { IsHeldForRelease: false };

    /// <summary>
    /// Cancel takeoff clearance shows only once the aircraft is cleared for takeoff (<see cref="SituationFlags.HasTakeoffClearance"/>,
    /// §3-9-10) and not past V1 (<see cref="SituationFlags.PastV1"/>), where the sim answers "unable" (§3-9-11).
    /// </summary>
    public static bool ShowsCancelTakeoff(IMenuAircraft? ac) =>
        ac is not null && ac.SituationFlags.HasFlag(SituationFlags.HasTakeoffClearance) && !ac.SituationFlags.HasFlag(SituationFlags.PastV1);

    /// <summary>
    /// Cleared approach hides once the aircraft holds an approach clearance with descent on it
    /// (<see cref="SituationFlags.ApproachClearedForDescent"/>, §5-9-4); a lateral intercept only (JFAC/JLOC) still offers it.
    /// </summary>
    public static bool ShowsApproachClearanceUntilCleared(IMenuAircraft? ac) =>
        ac is not null && !ac.SituationFlags.HasFlag(SituationFlags.ApproachClearedForDescent);

    /// <summary>
    /// Give way shows only with a taxi route, which the sim needs before it accepts <c>GW</c>: an active one, or one a TAXI on the
    /// landing rollout stored behind the runway exit.
    /// </summary>
    public static bool ShowsGiveWay(IMenuAircraft? ac) => ac is { HasActiveTaxiRoute: true } or { HasStoredTaxiRoute: true };

    /// <summary>Cleared to land hides on final once a landing clearance is on the aircraft.</summary>
    public static bool ShowsClearedToLandOnFinal(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.Final) || string.IsNullOrEmpty(ac.LandingClearance));

    /// <summary>
    /// Cleared approach shows after a go-around only once an altitude is assigned: an approach clearance carries the altitude
    /// to maintain until established (§4-8-1).
    /// </summary>
    public static bool ShowsApproachClearanceAfterGoAround(IMenuAircraft? ac) =>
        ac is not null && ((ac.Situation != AircraftSituation.GoAround) || ac.AssignedAltitude is not null);

    /// <summary>
    /// Cleared {expected approach} (one click, bare <c>CAPP</c>) shows to an IFR aircraft expecting an instrument approach (a
    /// visual expectation has Cleared visual approach) once it was given an EAPP
    /// (<see cref="SituationFlags.ExpectedApproachAdvised"/>) or is established on that approach's final course
    /// (<see cref="SituationFlags.EstablishedOnExpectedFinal"/>); it hides once cleared with descent
    /// (<see cref="SituationFlags.ApproachClearedForDescent"/>), while a deferred clearance is pending
    /// (<see cref="SituationFlags.ApproachClearancePending"/>), and after a go-around until an altitude is assigned. On the
    /// ground it never shows (the EAPP stamp survives the landing), as the sim's established test is airborne only.
    /// </summary>
    public static bool ShowsClearedExpectedApproach(IMenuAircraft? ac) =>
        IsAirborneIfrExpectingInstrumentApproach(ac)
        && (ac.SituationFlags.HasFlag(SituationFlags.ExpectedApproachAdvised) || ac.SituationFlags.HasFlag(SituationFlags.EstablishedOnExpectedFinal))
        && (!ac.SituationFlags.HasFlag(SituationFlags.ApproachClearedForDescent))
        && (!ac.SituationFlags.HasFlag(SituationFlags.ApproachClearancePending))
        && ShowsApproachClearanceAfterGoAround(ac);

    /// <summary>An airborne IFR aircraft whose expected approach is an instrument one, not a visual.</summary>
    private static bool IsAirborneIfrExpectingInstrumentApproach([NotNullWhen(true)] IMenuAircraft? ac) =>
        (ac is { IsOnGround: false, ExpectedApproach: { Length: > 0 } expected }) && IsIfr(ac) && (!ApproachIds.TryParseVisual(expected, out _));

    /// <summary>
    /// Climb via SID shows only with a SID to climb via: an active one, or one in the filed route the sim would activate
    /// (<c>NavigationCommandHandler.DispatchClimbVia</c>, which refuses <c>CVIA</c> with neither).
    /// </summary>
    public static bool ShowsClimbViaSid(IMenuAircraft? ac) => ac is not null && (!string.IsNullOrEmpty(ac.ActiveSidId) || HasFiledSid(ac));

    /// <summary>
    /// Descend via STAR shows only with a STAR to descend via: an active one, or one in the filed route the sim would
    /// activate (<c>NavigationCommandHandler.DispatchDescendVia</c>, which refuses <c>DVIA</c> with neither).
    /// </summary>
    public static bool ShowsDescendViaStar(IMenuAircraft? ac) => ac is not null && (!string.IsNullOrEmpty(ac.ActiveStarId) || HasFiledStar(ac));

    /// <summary>
    /// Whether the filed route names a SID the departure airport publishes: the sim's own lookup
    /// (<see cref="FiledProcedureLookup.FindSid"/>), which a VFR aircraft never flies.
    /// </summary>
    private static bool HasFiledSid(IMenuAircraft ac) =>
        (!IsVfr(ac)) && (NavigationDatabase.InstanceOrNull is { } navDb) && (FiledProcedureLookup.FindSid(navDb, ac.Departure, ac.Route) is not null);

    /// <summary>
    /// Whether the filed route names a STAR the destination airport publishes: the sim's own lookup
    /// (<see cref="FiledProcedureLookup.FindStar"/>).
    /// </summary>
    private static bool HasFiledStar(IMenuAircraft ac) =>
        (NavigationDatabase.InstanceOrNull is { } navDb) && (FiledProcedureLookup.FindStar(navDb, ac.Destination, ac.Route) is not null);

    // --- Quick-list widening ---
    //
    // A quick entry these admit shows in its situation's list although its catalog predicate (and so All Commands) leaves
    // it out. Each phase here is one QuickCommandSimAcceptanceTests proves the sim accepts the command in.

    /// <summary>Push route (<c>PUSHM</c>) while the push is under way: the sim takes a tug move as a redirect of the running one.</summary>
    public static bool WidensPushRoute(IMenuAircraft? ac) => IsControllable(ac) && (ac.CurrentPhase == "Pushback");

    /// <summary>
    /// Draw taxi route (a <c>TAXI</c>) while lining up, lined up and waiting, on the landing rollout and in the runway exit,
    /// which the sim accepts as a new route from where the aircraft is.
    /// </summary>
    public static bool WidensDrawTaxiRoute(IMenuAircraft? ac) =>
        IsControllable(ac) && ac.IsOnGround && (ac.CurrentPhase is "LiningUp" or "LinedUpAndWaiting" or "Landing" or "Runway Exit");

    /// <summary>
    /// A downwind or left-base pattern entry over the runway at the start of a go-around or low approach, or any leg entry
    /// in an airspace-boundary hold or an AR anchor; VFR-only, as <see cref="CanEnterPattern"/>. A right base and a
    /// straight-in final are refused over the runway by geometry, so <paramref name="takenInClimbOut"/> is false for them.
    /// </summary>
    public static bool WidensPatternLegEntry(IMenuAircraft? ac, VfrCommandsForIfr mode, bool takenInClimbOut) =>
        IsAirborneControllable(ac)
        && (IsVfr(ac) || (mode == VfrCommandsForIfr.All))
        && (IsBoundaryOrAnchorHold(ac.CurrentPhase) || (takenInClimbOut && (ac.CurrentPhase is "GoAround" or "LowApproach")));

    /// <summary>Straight-in final in an airspace-boundary hold or an AR anchor, under the same rules as <see cref="CanEnterFinal"/>.</summary>
    public static bool WidensEnterFinal(IMenuAircraft? ac, VfrCommandsForIfr mode) =>
        IsAirborneControllable(ac) && (IsVfr(ac) || (mode != VfrCommandsForIfr.None)) && IsBoundaryOrAnchorHold(ac.CurrentPhase);

    /// <summary>
    /// The rejected-takeoff "slowed to taxi speed" threshold (kt ground speed) below which Cross runway shows in a rejected
    /// takeoff: <c>CategoryPerformance.TaxiSpeed</c>'s jet figure, the highest category taxi speed.
    /// </summary>
    public const double RejectedTakeoffCrossMaxGroundSpeedKts = 30.0;

    /// <summary>
    /// Cross runway on the ground while taxiing, holding on the ground (in position, after an exit, after a push) or in a
    /// rollout/exit phase (the landing rollout, the runway exit, clearing the runway, a rejected takeoff), when the next
    /// uncleared bar on the taxi route is a runway to cross (<see cref="IMenuAircraft.NextCrossingRunway"/>, §3-7-2): the
    /// sim takes <c>CROSS</c> for it in every one of those phases, before the aircraft reaches the bar. The menu holds it
    /// back on the landing rollout until the aircraft is decelerating (<see cref="SituationFlags.RolloutDecelerating"/>, no
    /// taxi instruction immediately after touchdown, §3-10-9 note) and in a rejected takeoff until it has slowed to
    /// <see cref="RejectedTakeoffCrossMaxGroundSpeedKts"/>.
    /// </summary>
    public static bool WidensCrossRunway(IMenuAircraft? ac) =>
        IsControllable(ac)
        && ac.IsOnGround
        && (ac.Situation is AircraftSituation.Taxiing or AircraftSituation.HoldingOnGround or AircraftSituation.RolloutExit)
        && !string.IsNullOrEmpty(ac.NextCrossingRunway)
        && IsSettledForCrossing(ac);

    /// <summary>
    /// Not on the landing rollout before it decelerates, and not in a rejected takeoff above taxi speed; every other phase
    /// is settled.
    /// </summary>
    private static bool IsSettledForCrossing(IMenuAircraft ac) =>
        ac.CurrentPhase switch
        {
            "Landing" => ac.SituationFlags.HasFlag(SituationFlags.RolloutDecelerating),
            "Rejected Takeoff" => ac.GroundSpeedKnots <= RejectedTakeoffCrossMaxGroundSpeedKts,
            _ => true,
        };

    /// <summary>
    /// Cancel takeoff clearance while taxiing with a takeoff clearance stored for the runway
    /// (<see cref="SituationFlags.HasTakeoffClearance"/>, §3-9-10): the sim drops the stored clearance and the aircraft
    /// holds short.
    /// </summary>
    public static bool WidensCancelTakeoff(IMenuAircraft? ac) =>
        IsControllable(ac) && ac.IsOnGround && (ac.CurrentPhase == "Taxiing") && ac.SituationFlags.HasFlag(SituationFlags.HasTakeoffClearance);

    /// <summary>
    /// Follow another ground aircraft while already following one: the sim replaces the follow. Not offered when the
    /// relative Follow item replaces it (<see cref="SelectedCanFollowGround"/>).
    /// </summary>
    public static bool WidensFollowWhileFollowing(IMenuAircraft? ac, MenuContext context) =>
        IsControllable(ac) && !SelectedCanFollowGround(ac, context) && ac.CurrentPhase.StartsWith("Following", StringComparison.Ordinal);

    /// <summary>
    /// Give way to another ground aircraft while following one; its taxi-route requirement is <see cref="ShowsGiveWay"/>'s.
    /// Not offered when the relative Give way item replaces it (<see cref="SelectedCanGiveWayGround"/>).
    /// </summary>
    public static bool WidensGiveWayWhileFollowing(IMenuAircraft? ac, MenuContext context) =>
        IsControllable(ac) && !SelectedCanGiveWayGround(ac, context) && ac.CurrentPhase.StartsWith("Following", StringComparison.Ordinal);

    /// <summary>The airspace-boundary holds (LevelBelow…, HoldOutside…) and an AR anchor orbit (AR anchor …).</summary>
    private static bool IsBoundaryOrAnchorHold(string phase) =>
        phase.StartsWith("LevelBelow", StringComparison.Ordinal)
        || phase.StartsWith("HoldOutside", StringComparison.Ordinal)
        || phase.StartsWith("AR anchor ", StringComparison.Ordinal);

    // --- Track state ---

    /// <summary>
    /// True while a position owns the aircraft's track, whether it is named by its callsign or ID
    /// (<see cref="IMenuAircraft.Owner"/>) or by a sector code it resolves to (<see cref="IMenuAircraft.OwnerSectorCode"/>);
    /// either one alone is enough. It offers the handoff, point out and drop items either way, as it does for a track
    /// mirrored from a live feed.
    /// </summary>
    public static bool IsOwned(IMenuAircraft? ac) => (!string.IsNullOrEmpty(ac?.Owner)) || (!string.IsNullOrEmpty(ac?.OwnerSectorCode));

    /// <summary>
    /// True while a track handoff is in progress, whether it names its peer (<see cref="IMenuAircraft.HandoffPeer"/>) or
    /// only the peer's sector (<see cref="IMenuAircraft.HandoffPeerSectorCode"/>), as a handoff to an unstaffed sector does.
    /// </summary>
    public static bool HasHandoffInProgress(IMenuAircraft? ac) =>
        (!string.IsNullOrEmpty(ac?.HandoffPeer)) || (!string.IsNullOrEmpty(ac?.HandoffPeerSectorCode));

    /// <summary>
    /// True while a pointout awaits an answer (<see cref="IMenuAircraft.PointoutStatus"/>,
    /// <see cref="StarsPointoutStatus.Pending"/>); an accepted or rejected pointout counts as none.
    /// </summary>
    public static bool HasPendingPointout(IMenuAircraft? ac) =>
        string.Equals(ac?.PointoutStatus, nameof(StarsPointoutStatus.Pending), StringComparison.Ordinal);

    /// <summary>
    /// True when no track state applies — no owner, no handoff in progress and no pending pointout — which offers the
    /// single Initiate Track item. A missing aircraft carries no state and counts as untracked, so the submenu always
    /// holds at least one item.
    /// </summary>
    public static bool IsUntracked(IMenuAircraft? ac) => !IsOwned(ac) && !HasHandoffInProgress(ac) && !HasPendingPointout(ac);

    /// <summary>
    /// True for a handoff in progress to the position the client acts as (the peer, or the position that redirected it:
    /// <see cref="TrackCoordinationView.IsHandoffToActing"/>); never while that position is unknown. The Scope's handoff
    /// field click uses it to open Accept rather than Cancel.
    /// </summary>
    public static bool IsHandoffToActing(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsHandoffToActing(HandoffPeerOf(ac), RedirectedByOf(ac), acting);

    /// <summary>
    /// Cancel handoff shows in the quick list for a handoff in progress from the position the client acts as (it owns the
    /// track: <see cref="TrackCoordinationView.IsHandoffFromActing"/>); never while that position is unknown.
    /// </summary>
    public static bool ShowsCancelHandoff(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsHandoffFromActing(OwnerOf(ac), HandoffPeerOf(ac), acting);

    /// <summary>
    /// Acknowledge pointout shows in the quick list for a pointout pending to the position the client acts as
    /// (<see cref="TrackCoordinationView.IsPointoutToActing"/>); never while that position is unknown.
    /// </summary>
    public static bool ShowsAcknowledgePointout(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsPointoutToActing(ac.PointoutRecipientCode, acting);

    private static TrackPositionIdentity OwnerOf(IMenuAircraft ac) => new(ac.Owner, ac.OwnerFacilityId, ac.OwnerSectorCode);

    private static TrackPositionIdentity HandoffPeerOf(IMenuAircraft ac) => new(ac.HandoffPeer, ac.HandoffPeerFacilityId, ac.HandoffPeerSectorCode);

    private static TrackPositionIdentity RedirectedByOf(IMenuAircraft ac) =>
        new(ac.HandoffRedirectedByCallsign, ac.HandoffRedirectedByFacilityId, ac.HandoffRedirectedBySectorCode);
}
