using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>"Keep traffic off your left wing": refuses it with the reason, or installs <see cref="TrafficSidePassPhase"/>.</summary>
internal static class TrafficSidePassHandler
{
    private const string HoldingOutsideAirspace = "holding outside the airspace";

    /// <summary>
    /// Tells a VFR aircraft outside the pattern to keep <paramref name="targetCallsign"/> off its <paramref name="side"/> wing.
    /// Accepted with no phase under way, from a climb-out past its turn gate with no departure route still to load, or during
    /// another pass, which it replaces: judged from where the aircraft is now, with the course the first pass took it off. Refused
    /// in every other phase, a hold included. A refusal changes nothing. That the pilot has the traffic in sight is the caller's
    /// to check.
    /// </summary>
    internal static CommandResult TryKeepOffWing(
        AircraftState aircraft,
        string targetCallsign,
        WingSide side,
        Func<string, AircraftState?> findAircraft
    )
    {
        AircraftState? traffic = CommandDispatcher.NamesItself(aircraft, targetCallsign) ? null : findAircraft(targetCallsign);
        if ((OwnRefusal(aircraft) ?? TrafficRefusal(traffic, targetCallsign)) is { } reason)
        {
            return Unable(reason);
        }

        InterruptedCourse course = (aircraft.Phases?.CurrentPhase as TrafficSidePassPhase)?.Interrupted ?? InterruptedCourse.Of(aircraft);
        SidePassEncounter encounter = TrafficSidePassPhase.EncounterOf(aircraft, course, traffic!);
        var figures = SidePassFigures.For(AircraftCategorization.Categorize(aircraft.AircraftType));
        SidePassVerdict verdict = TrafficSidePass.Judge(encounter, side, figures);
        if (verdict.Chosen is not { } chosen)
        {
            return Unable(JudgeReason(verdict.Refusal, traffic!.Callsign, side));
        }

        Install(
            aircraft,
            new TrafficSidePassPhase
            {
                TargetCallsign = traffic!.Callsign,
                Side = side,
                Interrupted = course,
                OffsetDeg = chosen.OffsetDeg,
            }
        );
        return CommandDispatcher.Ok($"Keep {traffic.Callsign} off the {TrafficSidePassPhase.SideWord(side)} wing");
    }

    private static CommandResult Unable(string reason) => new(false, $"Unable, {reason}");

    private static string? OwnRefusal(AircraftState aircraft)
    {
        if (aircraft.IsOnGround)
        {
            return "on the ground";
        }

        if (!aircraft.FlightPlan.IsVfr)
        {
            return "IFR";
        }

        // A pending approach: with its route put aside the aircraft would start it at once (FlightPhysics.UpdateNavigation).
        // A dispatch lifts a boundary hold off the phase it stands in front of, so the phase list does not show it; with no list
        // left, a command beside this one has ended that phase and the hold with it.
        return (aircraft.Approach.PendingClearance is not null) ? "on an approach"
            : ((aircraft.LiftedBoundaryHold is not null) && (aircraft.Phases is not null)) ? HoldingOutsideAirspace
            : GivesWay(aircraft) ? null
            : PhaseReason(aircraft.Phases!.CurrentPhase!);
    }

    private static bool GivesWay(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is not { } phase)
        || (phase is TrafficSidePassPhase)
        || ((phase is InitialClimbPhase { PendingRoute: null } climb) && IsPastTheTurnGate(climb, aircraft));

    /// <summary>
    /// The gate is behind also for an aircraft that has made its turn on course, or was vectored off the departure, and is back
    /// abeam the departure end.
    /// </summary>
    private static bool IsPastTheTurnGate(InitialClimbPhase climb, AircraftState aircraft) =>
        (climb.TurnGateAltitude is not { } gateFt) || climb.TurnGateReached(aircraft) || (climb.DepartureTurnMade && (aircraft.Altitude >= gateFt));

    private static string PhaseReason(Phase phase) =>
        DepartureOrArrivalReason(phase) ?? ManoeuvreReason(phase) ?? (TowerCabPhases.IsArrivalSide(phase) ? "in the pattern" : "on the ground");

    private static string? DepartureOrArrivalReason(Phase phase) =>
        phase switch
        {
            TakeoffPhase or HelicopterTakeoffPhase or InitialClimbPhase or DepartureProcedurePhase => "still on departure",
            FinalApproachPhase or LandingPhase or HelicopterApproachPhase or HelicopterLandingPhase => "on final",
            ApproachNavigationPhase or InterceptCoursePhase or ProcedureTurnPhase => "on an approach",
            GoAroundPhase => "going around",
            AirTaxiPhase => "air taxiing",
            _ => null,
        };

    private static string? ManoeuvreReason(Phase phase) =>
        phase switch
        {
            VfrFollowPhase follow => $"following {follow.TargetCallsign}",
            VfrHoldPhase or HoldingPatternPhase => "holding",
            AirspaceBoundaryHoldPhase => HoldingOutsideAirspace,
            MakeTurnPhase or STurnPhase => "in a turn",
            MilitaryRoutePhase or AerialRefuelingAnchorPhase => "on a military route",
            _ => null,
        };

    private static string? TrafficRefusal(AircraftState? traffic, string callsign)
    {
        if (traffic is null)
        {
            return $"no traffic {callsign}";
        }

        if (traffic.IsOnGround)
        {
            return $"{callsign} is on the ground";
        }

        // Visual separation is not authorized behind a super (7110.65 §7-2-1).
        AircraftCategory category = AircraftCategorization.Categorize(traffic.AircraftType);
        bool isSuper = WakeTurbulenceData.WakeClassForType(traffic.AircraftType, category) == WakeTurbulenceData.WakeClass.Super;
        return isSuper ? $"visual separation not authorized behind super {callsign}" : null;
    }

    private static string JudgeReason(SidePassRefusal? refusal, string callsign, WingSide side) =>
        refusal switch
        {
            SidePassRefusal.HeadOnNoRoom => $"head-on with {callsign}, no room",
            SidePassRefusal.OnlyByPassingAhead => $"only by passing close ahead of {callsign}",
            SidePassRefusal.OtherSide =>
                $"{callsign} stays off the {TrafficSidePassPhase.SideWord((side == WingSide.Left) ? WingSide.Right : WingSide.Left)} wing",
            _ => $"{callsign} is too close",
        };

    private static void Install(AircraftState aircraft, TrafficSidePassPhase pass)
    {
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        PhaseList? previous = aircraft.Phases;
        (previous?.CurrentPhase as TrafficSidePassPhase)?.HandOverCourse();
        previous?.Clear(ctx);
        aircraft.Phases = new PhaseList();
        // The controller's "at or above" altitude stands through the manoeuvre until it is cancelled.
        PatternAltitudeFloor.CarryOnto(previous, aircraft.Phases);
        aircraft.Phases.Add(pass);
        aircraft.Phases.Start(ctx);
    }
}
