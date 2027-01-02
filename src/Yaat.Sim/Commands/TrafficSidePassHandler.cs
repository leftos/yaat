using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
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
        if ((OwnRefusal(aircraft) ?? TrafficRefusal(traffic, targetCallsign)) is { } refusal)
        {
            return Unable(aircraft, refusal);
        }

        InterruptedCourse course = (aircraft.Phases?.CurrentPhase as TrafficSidePassPhase)?.Interrupted ?? InterruptedCourse.Of(aircraft);
        SidePassEncounter encounter = TrafficSidePassPhase.EncounterOf(aircraft, course, traffic!);
        var figures = SidePassFigures.For(AircraftCategorization.Categorize(aircraft.AircraftType));
        SidePassVerdict verdict = TrafficSidePass.Judge(encounter, side, figures);
        if (verdict.Chosen is not { } chosen)
        {
            return Unable(aircraft, JudgeReason(verdict.Refusal, traffic!.Callsign, side));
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

    /// <summary>
    /// Why the pilot cannot: the instructor's text, which names the traffic by its callsign, and the pilot's own words, which never
    /// do (docs/pilot-phraseology.md).
    /// </summary>
    private sealed record Refusal(string Reason, string Spoken)
    {
        /// <summary>A reason that names no traffic, in the same words for both.</summary>
        public static Refusal Plain(string reason) => new(reason, reason);
    }

    private static CommandResult Unable(AircraftState aircraft, Refusal refusal) =>
        new(false, $"Unable, {refusal.Reason}") { PilotUnable = PilotResponder.BuildUnable(aircraft, refusal.Spoken) };

    private static Refusal? OwnRefusal(AircraftState aircraft)
    {
        if (aircraft.IsOnGround)
        {
            return Refusal.Plain("on the ground");
        }

        if (!aircraft.FlightPlan.IsVfr)
        {
            return Refusal.Plain("IFR");
        }

        // A pending approach: with its route put aside the aircraft would start it at once (FlightPhysics.UpdateNavigation).
        // A dispatch lifts a boundary hold off the phase it stands in front of, so the phase list does not show it; with no list
        // left, a command beside this one has ended that phase and the hold with it.
        return (aircraft.Approach.PendingClearance is not null) ? Refusal.Plain("on an approach")
            : ((aircraft.LiftedBoundaryHold is not null) && (aircraft.Phases is not null)) ? Refusal.Plain(HoldingOutsideAirspace)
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

    private static Refusal PhaseReason(Phase phase) =>
        (phase is VfrFollowPhase follow)
            ? new Refusal($"following {follow.TargetCallsign}", "following the traffic")
            : Refusal.Plain(
                DepartureOrArrivalReason(phase)
                    ?? ManoeuvreReason(phase)
                    ?? (TowerCabPhases.IsArrivalSide(phase) ? "in the pattern" : "on the ground")
            );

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
            VfrHoldPhase or HoldingPatternPhase => "holding",
            AirspaceBoundaryHoldPhase => HoldingOutsideAirspace,
            MakeTurnPhase or STurnPhase => "in a turn",
            MilitaryRoutePhase or AerialRefuelingAnchorPhase => "on a military route",
            _ => null,
        };

    private static Refusal? TrafficRefusal(AircraftState? traffic, string callsign)
    {
        if (traffic is null)
        {
            return new Refusal($"no traffic {callsign}", "negative contact");
        }

        if (traffic.IsOnGround)
        {
            return new Refusal($"{callsign} is on the ground", "the traffic is on the ground");
        }

        // Visual separation is not authorized behind a super (7110.65 §7-2-1).
        AircraftCategory category = AircraftCategorization.Categorize(traffic.AircraftType);
        bool isSuper = WakeTurbulenceData.WakeClassForType(traffic.AircraftType, category) == WakeTurbulenceData.WakeClass.Super;
        const string Behind = "visual separation not authorized behind";
        return isSuper ? new Refusal($"{Behind} super {callsign}", $"{Behind} a super") : null;
    }

    private static Refusal JudgeReason(SidePassRefusal? refusal, string callsign, WingSide side) =>
        new(JudgeReasonNaming(refusal, callsign, side), JudgeReasonNaming(refusal, "the traffic", side));

    private static string JudgeReasonNaming(SidePassRefusal? refusal, string traffic, WingSide side) =>
        refusal switch
        {
            SidePassRefusal.HeadOnNoRoom => $"head-on with {traffic}, no room",
            SidePassRefusal.OnlyByPassingAhead => $"only by passing close ahead of {traffic}",
            SidePassRefusal.OtherSide =>
                $"{traffic} stays off the {TrafficSidePassPhase.SideWord((side == WingSide.Left) ? WingSide.Right : WingSide.Left)} wing",
            _ => $"{traffic} is too close",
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
