using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Commands;

/// <summary>Continues an approach clearance in place and applies approach clearances with their published speed floor.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// A plain CAPP for the approach the aircraft is already on, cleared in place rather than by tearing the approach
    /// down and rebuilding it (which would emit a spurious "… cancelled by CAPP" warning). On a JFAC/JLOC lateral join
    /// it authorizes the glideslope descent on the SAME approach, flipping <c>LateralInterceptOnly</c> off. Returns the
    /// clearance result when it cleared in place, or <c>null</c> for the normal CAPP dispatch: forced CAPPF, a different
    /// or newer expected approach, AT/DCT/maintain-altitude forms, a conditional or multi-block transmission, a pattern
    /// circuit's final (<see cref="PhaseList.TrafficDirection"/> set), or an aircraft on no approach it is still flying.
    /// The same visual clearance again (<see cref="SameVisualClearance"/>) is a no-op, pattern circuit or not, unless the
    /// current phase refuses it (the rollout, the flare, the exit), which the normal dispatch then reports.
    /// <para>
    /// The same plain CAPP to an aircraft already fully cleared for that approach (YAAT-2299; AIM 5-4-3.b.1(d),
    /// 5-4-6.f, 5-4-9.a) continues it where it is — on final, intercepting, flying the approach's fixes, in the
    /// hold-in-lieu or the procedure turn — rather than restarting it at the filed transition. <c>JFAC, CAPP</c> on
    /// final or intercepting is that CAPP alone; while flying the approach's fixes it is the join, then upgraded in place.
    /// </para>
    /// </summary>
    private static DispatchRoutePlan? PlanClearApproachInPlace(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (InPlaceCandidate(compound, aircraft) is not { } clearance)
        {
            return null;
        }

        if (SameVisualClearance(compound.Blocks[0].Commands, clearance, aircraft) is { } visual)
        {
            return new DispatchRoutePlan(DispatchRoute.SameVisual, compound, ctx) { Clearance = clearance, Visual = visual };
        }

        // A pattern circuit's final (a VFR go-around re-entering the pattern) is not the approach being continued.
        if (aircraft.Phases?.TrafficDirection is not null)
        {
            return null;
        }

        DispatchRoute? route = compound.Blocks[0].Commands switch
        {
            [ClearedApproachCommand capp] when ContinuesInPlace(capp, clearance, aircraft) => DispatchRoute.ClearInPlace,
            [JoinFinalApproachCourseCommand jfac, ClearedApproachCommand capp] when JoinNamesActiveApproach(jfac, clearance, aircraft) =>
                JoinThenClearInPlaceRoute(capp, clearance, aircraft),
            _ => null,
        };
        return route is { } found ? new DispatchRoutePlan(found, compound, ctx) { Clearance = clearance } : null;
    }

    /// <summary>
    /// The active approach a single unconditioned block could be cleared in place for; null for a conditional or multi-block
    /// transmission or an aircraft on no approach. A pattern circuit's final is refused by the caller after the same-visual
    /// check, since a visual's own pattern entry stamps a traffic direction too.
    /// </summary>
    private static ApproachClearance? InPlaceCandidate(CompoundCommand compound, AircraftState aircraft) =>
        ((compound.Blocks.Count == 1) && (compound.Blocks[0].Condition is null) && (aircraft.Phases?.ActiveApproach is { } clearance))
            ? clearance
            : null;

    /// <summary>
    /// The visual clearance <paramref name="commands"/> give when they clear again the visual approach <paramref name="clearance"/>
    /// already is, and the current phase does not refuse it; null otherwise. That is a
    /// <c>CVA {rwy}</c>, or a bare <c>CAPP</c> with that visual expected (<see cref="BareCappAsVisual"/>), naming the same
    /// runway (and airport, when it names one), the same traffic to follow or none, and no other pattern side. A FOLLOW change,
    /// <c>CVAF</c> or <c>CAPPF</c>, an airport-level <c>CVA</c> and a different runway are new clearances. A phase that rejects
    /// the command (<see cref="Phase.CanAcceptCommand"/>, judged on the command as issued) leaves it to the normal dispatch.
    /// </summary>
    private static ClearedVisualApproachCommand? SameVisualClearance(
        List<ParsedCommand> commands,
        ApproachClearance clearance,
        AircraftState aircraft
    ) =>
        (AsVisualClearance(commands, aircraft) is { } visual)
        && !visual.Force
        && NamesSameVisualRunway(visual, clearance)
        && KeepsFollowAndSide(visual, aircraft)
        && (aircraft.Phases?.CurrentPhase?.CanAcceptCommand(CommandDescriber.ToCanonicalType(commands[0])) is not { IsRejected: true })
            ? visual
            : null;

    /// <summary>The visual clearance a lone <c>CVA</c>, or a lone bare non-forced <c>CAPP</c> with a visual expected, is.</summary>
    private static ClearedVisualApproachCommand? AsVisualClearance(List<ParsedCommand> commands, AircraftState aircraft) =>
        commands switch
        {
            [ClearedVisualApproachCommand cva] => cva,
            [ClearedApproachCommand { Force: false } capp] => BareCappAsVisual(capp, aircraft),
            _ => null,
        };

    /// <summary>
    /// The <c>CVA {rwy}</c> a bare <c>CAPP</c> (no approach, <c>AT</c>/<c>DCT</c> or altitude) is after <c>EAPP VIS{rwy}</c>; null
    /// for any other CAPP or with no visual expected.
    /// </summary>
    private static ClearedVisualApproachCommand? BareCappAsVisual(ClearedApproachCommand capp, AircraftState aircraft) =>
        (
            (capp is { ApproachId: null, AtFix: null, DctFix: null, CrossFixAltitude: null })
            && ApproachIds.TryParseVisual(aircraft.Approach.Expected, out string? runway)
        )
            ? new ClearedVisualApproachCommand(runway, capp.AirportCode, null, null, Force: false, AtOrAboveFt: null)
            : null;

    /// <summary><paramref name="visual"/> names <paramref name="clearance"/>'s visual runway, and its airport when it names one.</summary>
    private static bool NamesSameVisualRunway(ClearedVisualApproachCommand visual, ApproachClearance clearance) =>
        (visual.RunwayId is { } runway)
        && ApproachIds.Visual(runway).Equals(clearance.ApproachId, StringComparison.OrdinalIgnoreCase)
        && ((visual.AirportCode is null) || NavigationDatabase.AirportIdsMatch(visual.AirportCode, clearance.AirportCode));

    /// <summary>The same traffic to follow as the aircraft follows (or none for none), and no pattern side but the one flown.</summary>
    private static bool KeepsFollowAndSide(ClearedVisualApproachCommand visual, AircraftState aircraft) =>
        string.Equals(visual.FollowCallsign, aircraft.Approach.FollowingCallsign, StringComparison.OrdinalIgnoreCase)
        && ((visual.TrafficDirection is null) || (visual.TrafficDirection == PatternSideFlown(aircraft.Phases)));

    /// <summary>
    /// The side of the pattern the phases fly: the phase list's traffic direction, else the downwind's (a visual's own pattern
    /// entry builds a downwind without stamping the direction); null on a straight-in or angled join.
    /// </summary>
    private static PatternDirection? PatternSideFlown(PhaseList? phases) =>
        phases?.TrafficDirection ?? phases?.Phases.OfType<DownwindPhase>().Select(d => d.Waypoints?.Direction).FirstOrDefault(d => d is not null);

    /// <summary>
    /// The same visual clearance again (<see cref="SameVisualClearance"/>): nothing changes — no acquisition or weather
    /// re-check, no speed cancellation, no supersede of queued blocks or pending WAITs, no "cancelled by" warning, the path
    /// and the landing clearance kept — except the "at or above" altitude, which a token sets or replaces in place and none
    /// keeps; the pilot reads it back as the first clearance was read back.
    /// </summary>
    private static CommandResult SameVisualNoOp(
        CompoundCommand compound,
        AircraftState aircraft,
        ApproachClearance clearance,
        ClearedVisualApproachCommand visual
    )
    {
        Log.CVAClearedAgainNoChange(aircraft.Callsign, clearance.ApproachId);

        // The same visual with an "at or above" token sets or replaces the floor in place; one without keeps it.
        aircraft.Phases?.PatternAltitudeFloorAskedLower = PatternAltitudeFloor.CarryAskedLower(visual.AtOrAboveFt, aircraft.Phases);
        aircraft.Phases?.PatternAltitudeFloorFt = PatternAltitudeFloor.Carry(visual.AtOrAboveFt, aircraft.Phases);
        CommandResult readback = ApproachCommandHandler.RunwayVisualCleared(visual, clearance.RunwayId);
        return compound.Blocks[0].Commands[0] is ClearedApproachCommand ? AsCappReadback(readback) : readback;
    }

    /// <summary>A visual clearance's result read back as the bare <c>CAPP</c> the controller issued.</summary>
    private static CommandResult AsCappReadback(CommandResult visual) =>
        visual.PilotReadback is { } readback
            ? visual with
            {
                PilotReadback = readback with { Command = CanonicalCommandType.ClearedApproach },
            }
            : visual;

    /// <summary>
    /// A JFAC that joins <paramref name="clearance"/>'s approach: naming it, or bare while the expected approach is unset
    /// or is that same approach. A bare JFAC resolves to the expected approach first (<c>DispatchJfac</c>), so a newer
    /// EAPP, or an expected visual (which JFAC refuses), takes the ordinary dispatch.
    /// </summary>
    private static bool JoinNamesActiveApproach(JoinFinalApproachCourseCommand jfac, ApproachClearance clearance, AircraftState aircraft)
    {
        if (jfac.ApproachId is not null)
        {
            return NamesActiveApproach(jfac.ApproachId, null, clearance, aircraft);
        }

        return (aircraft.Approach.Expected is not { } expected)
            || (!ApproachIds.TryParseVisual(expected, out _) && NamesActiveApproach(expected, null, clearance, aircraft));
    }

    /// <summary>
    /// A plain CAPP for <paramref name="clearance"/>'s approach that leaves the aircraft's phases in place: a lateral-only
    /// join is upgraded, and a full clearance still being flown (<see cref="CanContinueEstablishedApproach"/>) continues.
    /// </summary>
    private static bool ContinuesInPlace(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft) =>
        IsPlainCappForApproach(capp, clearance, aircraft)
        && (clearance.LateralInterceptOnly || CanContinueEstablishedApproach(capp, clearance, aircraft));

    /// <summary>
    /// A plain, immediate, non-forced CAPP for <paramref name="clearance"/>'s approach (bare, or naming it). Forced (CAPPF),
    /// AT/DCT fixes, a maintain-until-altitude form and a different approach rebuild the approach via the full handler.
    /// </summary>
    private static bool IsPlainCappForApproach(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (capp.Force || (capp.AtFix is not null) || (capp.DctFix is not null) || (capp.CrossFixAltitude is not null))
        {
            return false;
        }

        return NamesActiveApproach(capp.ApproachId, capp.AirportCode, clearance, aircraft);
    }

    /// <summary>True when <paramref name="approachId"/> is null or resolves to <paramref name="clearance"/>'s approach.</summary>
    private static bool NamesActiveApproach(string? approachId, string? airportCode, ApproachClearance clearance, AircraftState aircraft)
    {
        if (approachId is null)
        {
            return true;
        }

        string airport = airportCode ?? ResolveAirport(aircraft);
        string? resolvedId = NavigationDatabase.Instance.ResolveApproachId(airport, approachId);
        return (resolvedId is not null) && resolvedId.Equals(clearance.ApproachId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A full instrument clearance the aircraft is still flying (<see cref="IsApproachStillFlown"/>), which a same-approach
    /// CAPP continues in place. A visual clearance, a bare CAPP while a visual is expected, and a bare CAPP while a newer
    /// expected approach names a different one fall through: a bare CAPP resolves to the expected approach first, as the
    /// full handler does, and never turns a visual into an instrument approach here.
    /// </summary>
    private static bool CanContinueEstablishedApproach(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (ApproachIds.TryParseVisual(clearance.ApproachId, out _))
        {
            return false;
        }

        if ((capp.ApproachId is null) && (aircraft.Approach.Expected is { } expected))
        {
            if (ApproachIds.TryParseVisual(expected, out _) || !NamesActiveApproach(expected, capp.AirportCode, clearance, aircraft))
            {
                return false;
            }
        }

        return IsApproachStillFlown(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// The phases of an approach the aircraft is flying: final, the course intercept, the approach's fixes, the
    /// hold-in-lieu and the procedure turn (AIM 5-4-9.a). A missed approach, its hold and an ATC hold are not.
    /// </summary>
    private static bool IsApproachStillFlown(Phase? phase) =>
        phase
            is FinalApproachPhase
                or InterceptCoursePhase
                or ProcedureTurnPhase
                or ApproachNavigationPhase { IsMissedApproach: false }
                or HoldingPatternPhase { IsHoldInLieu: true, IsMissedApproachHold: false };

    /// <summary>
    /// <c>JFAC, CAPP</c> for the approach the aircraft is cleared for. On final or intercepting the join adds nothing,
    /// so it is the CAPP in place; flying the approach's fixes it is the join alone (onto that approach's course), then
    /// the clearance upgraded in place, never restarted at the transition. Null — the ordinary dispatch — for any other
    /// phase, or a forced or rich CAPP. The JFAC has already been checked to join this approach.
    /// </summary>
    private static DispatchRoute? JoinThenClearInPlaceRoute(ClearedApproachCommand capp, ApproachClearance clearance, AircraftState aircraft)
    {
        if (!ContinuesInPlace(capp, clearance, aircraft))
        {
            return null;
        }

        return aircraft.Phases?.CurrentPhase switch
        {
            FinalApproachPhase or InterceptCoursePhase => DispatchRoute.ClearInPlace,
            ApproachNavigationPhase { IsMissedApproach: false } => DispatchRoute.JoinThenClearInPlace,
            _ => null,
        };
    }

    /// <summary>
    /// The join onto <paramref name="clearance"/>'s course, then the clearance upgraded in place; a refused join is the
    /// result. The turn-rate, turn-direction and follow overrides of the dropped chain are released first, as clearing a
    /// chain does, without its "cancelled" warning. The join's own clearance is replaced by <paramref name="clearance"/>,
    /// the same approach and course, so its missed-approach fixes, missed hold and procedure stay for a go-around.
    /// </summary>
    private static CommandResult JoinThenClear(CompoundCommand compound, ApproachClearance clearance, AircraftState aircraft, DispatchContext ctx)
    {
        ReleaseChainControlState(aircraft, clearedGoAround: false);
        CommandResult joined = NavigationCommandHandler.DispatchJfac(new JoinFinalApproachCourseCommand(clearance.ApproachId), aircraft);
        if (!joined.Success)
        {
            Log.CAPPJFACCAPPInPlaceJoin(aircraft.Callsign, joined.Message);

            return joined;
        }

        PhaseList phases =
            aircraft.Phases
            ?? throw new InvalidOperationException($"{aircraft.Callsign}: JFAC to {clearance.ApproachId} succeeded but left no phase list");
        if (phases.ActiveApproach is null)
        {
            throw new InvalidOperationException($"{aircraft.Callsign}: JFAC to {clearance.ApproachId} succeeded but left no active approach");
        }

        phases.ActiveApproach = clearance;
        return ClearApproachInPlace(compound, aircraft, clearance, ctx);
    }

    /// <summary>
    /// Clears <paramref name="clearance"/> — the approach the aircraft is already flying — in place: a lateral-only join is
    /// authorized to descend, a full clearance continues unchanged, and the approach-clearance speed rules apply again.
    /// Like any fresh transmission it first supersedes the queued work it conflicts with and cancels pending WAITs.
    /// </summary>
    private static CommandResult ClearApproachInPlace(
        CompoundCommand compound,
        AircraftState aircraft,
        ApproachClearance clearance,
        DispatchContext ctx
    )
    {
        aircraft.Queue.Blocks.AddRange(SupersedeForTransmission(compound, aircraft, ctx));
        DropOnTheGoGivenBefore(compound.Blocks[0].Commands[^1], aircraft, ctx);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.CAPPClearedInPlaceLateralOnlyPhase(
                aircraft.Callsign,
                clearance.ApproachId,
                clearance.LateralInterceptOnly,
                aircraft.Phases?.CurrentPhase?.Name
            );
        }

        // Authorize the descent on the join already in progress. The glideslope still gates on the
        // aircraft's lateral establishment (5°/0.15nm) — a relaxed join is not a PTACF forced
        // intercept, so ForcedInterceptCapture stays false and the gate is not bypassed even from a
        // steep cut. Like every approach clearance, the upgrade cancels the assigned speed and its flags and
        // restores the published speeds (7110.65 5-7-1.d (5-7-1.c for a restated speed)), and ends the STAR
        // with its last-crossed published speed (7110.65 5-7-1.e NOTE).
        clearance.LateralInterceptOnly = false;
        ApproachCommandHandler.CancelSpeedsForApproachClearance(aircraft);
        ApproachCommandHandler.RestateStandingInTrailReduction(aircraft);
        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;
        NavigationCommandHandler.DropSpeedReverts(aircraft);
        NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings(aircraft, ctx.TransmissionId);
        TowerPlanWriter.ApplyApproachClearance(aircraft);

        return Ok($"Cleared {clearance.ApproachId} approach, runway {RunwayIdentifier.ToDisplayDesignator(clearance.RunwayId)}");
    }

    /// <summary>
    /// Runs the approach clearance <paramref name="clearance"/> (<paramref name="clear"/>), which ends the on-the-go heading and
    /// altitude given before it (<see cref="DropOnTheGoGivenBefore"/>), cancels any speed assigned before it
    /// (7110.65 5-7-1.d; AIM 4-4-12.g), and puts that speed back when it was accepted in the clearance's transmission or a
    /// later one (<see cref="NavigationCommandHandler.SpeedStandsUnderClearance"/>; 7110.65 5-7-1.c, "maintain 180 until the
    /// final approach fix, cleared ILS") or the clearance is refused. A clearance that applies leaves no crossing restriction able to revert
    /// to an earlier speed past its fix
    /// (<see cref="NavigationCommandHandler.DropSpeedReverts"/>) and gives each fix whose crossing speed an earlier
    /// transmission set its published speed back, whether or not a speed is restated with it
    /// (<see cref="NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings"/>); a pending approach does so when it is
    /// cleared. When its cancel stands a crossing speed of its own transmission stays in force
    /// (<see cref="NavigationCommandHandler.KeepTransmissionCrossingSpeed"/>).
    /// </summary>
    private static CommandResult ApplyApproachClearance(
        ParsedCommand clearance,
        AircraftState aircraft,
        DispatchContext ctx,
        Func<CommandResult> clear
    )
    {
        var before = FlightCommandHandler.AssignedSpeedState.Capture(aircraft);
        bool speedStands = NavigationCommandHandler.SpeedStandsUnderClearance(aircraft, ctx.TransmissionId);
        CommandResult result = clear();
        if (!result.Success)
        {
            before.Restore(aircraft);
            return result;
        }

        DropOnTheGoGivenBefore(clearance, aircraft, ctx);
        NavigationCommandHandler.DropSpeedReverts(aircraft);
        NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings(aircraft, ctx.TransmissionId);
        if (speedStands)
        {
            before.Restore(aircraft);

            // The chain was navigated before the speed came back, and the fix's own speed was written then; read the fix again
            // so a crossing speed of the clearance's own transmission still stands at it (7110.65 5-7-1.c).
            if (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: false } nav)
            {
                nav.RefreshCurrentFix(BuildMinimalContext(aircraft, ActiveRunways.Empty));
            }
        }
        else
        {
            NavigationCommandHandler.KeepTransmissionCrossingSpeed(aircraft, NavigationCommandHandler.EffectiveRoute(aircraft), ctx.TransmissionId);
        }

        return result;
    }

    /// <summary>
    /// A vector or direct's <paramref name="result"/>, having ended the published speed floor when it applied
    /// (<see cref="FlightCommandHandler.EndPublishedSpeedFloor"/>); a refused one leaves it.
    /// </summary>
    private static CommandResult EndingPublishedSpeedFloor(CommandResult result, AircraftState aircraft)
    {
        if (result.Success)
        {
            FlightCommandHandler.EndPublishedSpeedFloor(aircraft);
        }

        return result;
    }
}

internal static partial class CommandDispatcherApproachClearanceLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[CVA] {Callsign} cleared {Approach} again: no change")]
    internal static partial void CVAClearedAgainNoChange(this ILogger logger, string callsign, string approach);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[CAPP] {Callsign} JFAC, CAPP in place: join refused ({Message})")]
    internal static partial void CAPPJFACCAPPInPlaceJoin(this ILogger logger, string callsign, string? message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[CAPP] {Callsign} cleared {Approach} in place (lateralOnly={LateralOnly}, phase={Phase})")]
    internal static partial void CAPPClearedInPlaceLateralOnlyPhase(
        this ILogger logger,
        string callsign,
        string approach,
        bool lateralOnly,
        string? phase
    );
}
