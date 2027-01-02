using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Clears, replaces and reinstalls the phase chain when a command takes the aircraft off it.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Replace the first pending approach-ending phase (LandingPhase, HelicopterLandingPhase,
    /// TouchAndGoPhase, StopAndGoPhase, or LowApproachPhase) with the
    /// given replacement. Returns true if a replacement was made.
    /// </summary>
    internal static bool ReplaceApproachEnding(PhaseList phases, Phase replacement)
    {
        for (int i = 0; i < phases.Phases.Count; i++)
        {
            Phase phase = phases.Phases[i];
            if (phase.Status != PhaseStatus.Pending)
            {
                continue;
            }

            if (phase is LandingPhase or HelicopterLandingPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase)
            {
                phases.Phases[i] = replacement;
                return true;
            }
        }

        return false;
    }

    // Climb margin for re-arming the altitude target after a phase clear; mirrors the FlightPhysics
    // altitude snap so a target the aircraft has effectively reached is not re-armed.
    private const double PhaseClearClimbMarginFt = 10.0;

    /// <summary>
    /// A phase-clearing command (e.g. <c>FH</c> issued during a climb phase) is a lateral instruction;
    /// it does not cancel the aircraft's altitude clearance. The cleared phase may have been driving the
    /// climb through an internal target (<c>TakeoffPhase</c> climbs to ~400 ft AGL before handing off,
    /// <c>InitialClimbPhase</c> climbs to the assigned altitude), which would otherwise leave the aircraft
    /// levelling off there. A go-around or missed-approach climb is exempt entirely (see <paramref name="clearedGoAround"/>):
    /// <c>GoAroundPhase</c> climbs to the published missed-approach altitude — the aircraft's real clearance — while
    /// <c>AssignedAltitude</c> still holds the stale approach clearance, so re-arming would either lower the climb (MAP
    /// above the approach clearance) or overshoot it (MAP below); the MAP target is left untouched. Otherwise re-arm the
    /// climb to the last assigned altitude only when the cleared phase was actively climbing (its managed target above
    /// the current altitude), the phase target is at or below the assigned altitude (a guard that never lowers the
    /// target), and the assigned altitude is still above the aircraft. Descents and level-offs are left
    /// untouched — once an aircraft leaves an altitude
    /// it does not climb back without a new clearance (FAA last-assigned-altitude doctrine), so an aircraft
    /// vectored off a descent/approach below its last assigned altitude must hold present altitude, not
    /// climb back up. A command that carries its own altitude applies after this and wins.
    /// </summary>
    internal static void ResumeAssignedAltitudeAfterPhaseClear(AircraftState aircraft, bool clearedGoAround)
    {
        if (aircraft.IsOnGround)
        {
            return;
        }

        // A go-around / missed-approach climb owns its altitude target: GoAroundPhase climbs to the
        // published missed-approach altitude (the real clearance), while AssignedAltitude still holds
        // the stale approach clearance. Re-arming to it would lower the climb (MAP above the approach
        // clearance) or overshoot the MAP (MAP below) — both wrong. Leave the MAP target untouched.
        if (clearedGoAround)
        {
            return;
        }

        if (aircraft.Targets.AssignedAltitude is not { } assigned)
        {
            return;
        }

        if (aircraft.Targets.TargetAltitude is not { } phaseTarget)
        {
            return;
        }

        // The phase was climbing only if its managed target was above the current altitude; this
        // excludes descents/approaches (target at or below current), where re-arming the assigned
        // altitude would command an un-cleared climb back up. The phase-target-at-or-below-assigned
        // guard keeps this from ever lowering a climb target (go-around MAP climbs are handled above).
        bool phaseWasClimbing = phaseTarget > aircraft.Altitude + PhaseClearClimbMarginFt;
        if (phaseWasClimbing && (phaseTarget <= assigned) && (assigned > aircraft.Altitude + PhaseClearClimbMarginFt))
        {
            aircraft.Targets.TargetAltitude = assigned;
        }
    }

    /// <summary>
    /// Tears down the aircraft's whole phase chain and the control state the chain owned: the
    /// <see cref="PhaseList"/> is cleared through a real <see cref="PhaseContext"/> and dropped
    /// (so the runway assignment, landing clearance and cleared-runway id go with it), turn-rate
    /// and turn-direction overrides are released, airborne FOLLOW state is cleared, and the
    /// last assigned altitude is re-armed where <see cref="ResumeAssignedAltitudeAfterPhaseClear"/>
    /// allows it. When the chain described something the controller would want to know about
    /// (<see cref="PhaseClearSummary.Build"/>), a warning naming it and <paramref name="cancelledBy"/>
    /// is appended to <see cref="AircraftState.PendingWarnings"/>.
    /// </summary>
    internal static void ClearPhaseChain(AircraftState aircraft, string cancelledBy)
    {
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext phaseCtx = BuildMinimalContext(aircraft, ActiveRunways.Empty);
        bool clearedGoAround = aircraft.Phases?.CurrentPhase is GoAroundPhase;
        double? missedAltitude = MissedAltitudeOnCancel(aircraft);
        string? clearedSummary = aircraft.Phases is { } pl ? PhaseClearSummary.Build(pl) : null;
        aircraft.Phases?.Clear(phaseCtx);
        aircraft.Phases = null;

        // A tow cleared while moving leaves the tug on for the chain installed behind it to brake to rest; with no chain
        // behind it (DEL) nothing would, so it stops dead here.
        if (aircraft.Ground.TowbarTrueHeading is not null)
        {
            TugReleasePhase.StopDead(aircraft);
        }

        ReleaseChainControlState(aircraft, clearedGoAround);
        ClimbToMissedAltitude(aircraft, missedAltitude);

        if (clearedSummary is not null)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}");
        }
    }

    /// <summary>
    /// The procedure's published missed-approach altitude when the chain cleared flies the published missed approach, in its
    /// go-around climb or its navigation (<see cref="ApproachNavigationPhase.PublishedMissedApproachAltitudeFt"/>); else null.
    /// </summary>
    private static double? MissedAltitudeOnCancel(AircraftState aircraft) =>
        (
            (aircraft.Phases?.CurrentPhase is GoAroundPhase or ApproachNavigationPhase { IsMissedApproach: true })
            && ApproachDirectTo.IsFlyingTheMissed(aircraft.Phases)
            && (aircraft.Phases?.ActiveApproach is { } clearance)
        )
            ? ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(clearance.MissedApproachFixes)
            : null;

    /// <summary>
    /// A cancel off the missed approach with no altitude assigned keeps the climb to the published missed-approach altitude
    /// (AIM 4-4-10.g, 5-4-21.g), not the go-around's first floor; an assigned altitude stands as it is.
    /// </summary>
    private static void ClimbToMissedAltitude(AircraftState aircraft, double? missedAltitude)
    {
        if ((missedAltitude is { } published) && (aircraft.Targets.AssignedAltitude is null) && (aircraft.Altitude < published))
        {
            aircraft.Targets.TargetAltitude = published;
        }
    }

    /// <summary>
    /// Clears the phase chain before <paramref name="commands"/> apply: <see cref="ClearPhaseChainKeepingDepartureClearance"/> when
    /// they hold an <c>RTAXI</c>, otherwise <see cref="ClearPhaseChain"/>. Both the dispatch of a transmission's first block and a
    /// queued or conditional block firing (<c>ApplyBlockCommand</c>) clear through here. A reached hold they end first records its
    /// fix as passed unless they hold a CFIX at that fix (<see cref="RecordHoldingFixLeftBehind"/>).
    /// </summary>
    private static void ClearPhaseChainForBlock(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands, string cancelledBy)
    {
        RecordHoldingFixLeftBehind(aircraft, commands);
        DropCancelledEntryAltitude(aircraft, commands);
        if (commands.Any(c => c is ReRouteTaxiCommand))
        {
            ClearPhaseChainKeepingDepartureClearance(aircraft, cancelledBy);
        }
        else if (commands.Any(c => c is ClearedVisualApproachCommand))
        {
            ClearPhaseChainKeepingFloor(aircraft, cancelledBy);
        }
        else
        {
            ClearPhaseChain(aircraft, cancelledBy);
        }
    }

    /// <summary>
    /// A CM or DM that cancels a pattern entry ends the altitude that entry was given too, so a later entry flies the pattern
    /// altitude again rather than the cancelled one's.
    /// </summary>
    private static void DropCancelledEntryAltitude(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if (IsFlyingToThePattern(aircraft.Phases?.CurrentPhase) && commands.Any(IsClimbOrDescend))
        {
            aircraft.Pattern.SetAltitudeOverride(null, null, AircraftCategorization.Categorize(aircraft.AircraftType), null);
        }
    }

    /// <summary>
    /// <see cref="ClearPhaseChain"/> for a block holding a visual approach clearance, which keeps the controller's "at or above"
    /// altitude (<see cref="PhaseList.PatternAltitudeFloorFt"/>) unless it gives its own: a floor in force is left on an empty
    /// <see cref="PhaseList"/> for the clearance to carry.
    /// </summary>
    private static void ClearPhaseChainKeepingFloor(AircraftState aircraft, string cancelledBy)
    {
        PhaseList? previous = aircraft.Phases;
        ClearPhaseChain(aircraft, cancelledBy);
        if (previous?.PatternAltitudeFloorFt is null)
        {
            return;
        }

        aircraft.Phases = new PhaseList();
        PatternAltitudeFloor.CarryOnto(previous, aircraft.Phases);
    }

    /// <summary>
    /// What a direct to the published missed-approach holding fix, given on the approach before the missed approach point,
    /// leaves to install once the approach it cancels is cleared and the direct has applied (AIM 5-3-8.b): the charted hold,
    /// the procedure's missed fixes and published missed-approach altitude, and the altitude held until established, if any.
    /// </summary>
    private sealed record MissedHoldAfterDirect(MissedApproachHold Hold, IReadOnlyList<ApproachFix> MissedFixes, double? PublishedFt, double? HeldFt);

    /// <summary>
    /// Captured before the clear: the block is one direct alone, to one fix, the clearance's missed-approach holding fix, while
    /// the approach is still flown before the missed approach point. Null for a block with any other command in it (it cancels
    /// the approach as before, with no hold), a direct to several fixes, to the approach's hold-in-lieu fix (AIM 5-4-9.e: that
    /// hold is the approach's, not the missed approach's), or to any other fix.
    /// </summary>
    private static MissedHoldAfterDirect? MissedHoldAfterPreMapDirect(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if ((aircraft.Phases is not { ActiveApproach: { MapHold: { } hold } clearance } phases) || !IsApproachStillFlown(phases.CurrentPhase))
        {
            return null;
        }

        bool toTheHold =
            (commands.Count == 1)
            && ApproachDirectTo.IsDirectTo(commands[0])
            && hold.FixName.Equals(ApproachDirectTo.SingleTypedFix(commands[0]), StringComparison.OrdinalIgnoreCase);
        if (!toTheHold || IsHoldInLieuAhead(phases, hold.FixName))
        {
            return null;
        }

        double? held = ApproachAltitudeHold.IsHeld(aircraft) ? aircraft.Targets.AssignedAltitude : null;
        IReadOnlyList<ApproachFix> missed = clearance.MissedApproachFixes;
        return new MissedHoldAfterDirect(hold, missed, ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(missed), held);
    }

    /// <summary>
    /// Whether the cleared approach still flies a hold-in-lieu at <paramref name="fixName"/>: the running phase or one ahead.
    /// A procedure's hold-in-lieu leg at a fix the clearance does not fly (another transition's, or one a straight-in skips)
    /// does not count.
    /// </summary>
    private static bool IsHoldInLieuAhead(PhaseList phases, string fixName) =>
        phases
            .Phases.Skip(phases.CurrentIndex)
            .Any(p => (p is HoldingPatternPhase { IsHoldInLieu: true } hil) && hil.FixName.Equals(fixName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Once the direct captured by <see cref="MissedHoldAfterPreMapDirect"/> has applied, installs the charted hold at its fix,
    /// indefinite and entered from the bearing to the fix (AIM 5-3-8.j.3), and sets the altitude: the one held until
    /// established; else at or above the published missed-approach altitude the present one
    /// (<see cref="ApproachNavigationPhase.HoldAbovePublishedFt"/>); else the climb to the published one (AIM 5-4-21.g).
    /// </summary>
    private static void InstallMissedHold(AircraftState aircraft, MissedHoldAfterDirect? captured)
    {
        if (captured is null)
        {
            return;
        }

        MissedApproachHold hold = captured.Hold;
        NavigationCommandHandler.InstallHoldingPhase(
            aircraft,
            new HoldingPatternPhase
            {
                FixName = hold.FixName,
                FixLat = hold.FixLat,
                FixLon = hold.FixLon,
                InboundCourse = hold.InboundCourse,
                LegLength = hold.LegLength,
                IsMinuteBased = hold.IsMinuteBased,
                Direction = hold.Direction,
                MaxCircuits = null,
                IsMissedApproachHold = false,
                EntryFromCourseToFix = true,
            }
        );

        double? target = captured.HeldFt ?? ApproachNavigationPhase.HoldAbovePublishedFt(aircraft, captured.MissedFixes) ?? captured.PublishedFt;
        if (target is { } altitude)
        {
            aircraft.Targets.TargetAltitude = altitude;
        }
    }

    /// <summary>
    /// Every command block that clears the phase chain while a hold is the effective phase leaves the holding fix behind the
    /// aircraft, which has flown it every lap: <see cref="HoldingPatternPhase.RecordFixPassed"/> records it as passed (once
    /// the hold has reached it), as when the hold ends on its own. The one exception is a block holding a CFIX at the holding
    /// fix, which records nothing, so that CFIX, validated against the hold, is not then refused as already past. A new route
    /// or approach that holds the fix is still found by the on-route check, which runs before the passed list.
    /// </summary>
    private static void RecordHoldingFixLeftBehind(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if (aircraft.Phases?.EffectivePhase is not HoldingPatternPhase hold)
        {
            return;
        }

        bool cfixAtTheFix = commands.Any(c => (c is CrossFixCommand cfix) && cfix.FixName.Equals(hold.FixName, StringComparison.OrdinalIgnoreCase));
        if (!cfixAtTheFix)
        {
            hold.RecordFixPassed(aircraft);
        }
    }

    /// <summary>
    /// <see cref="ClearPhaseChain"/> for an <c>RTAXI</c>: the chain is cleared as for a TAXI, with the same warning, but a takeoff or
    /// line-up clearance stored on the route is left on an empty <see cref="PhaseList"/>, for the re-route to keep when its new
    /// route reaches the same runway entry (<see cref="GroundCommandHandler.TryReRouteTaxi"/>).
    /// </summary>
    private static void ClearPhaseChainKeepingDepartureClearance(AircraftState aircraft, string cancelledBy)
    {
        if (aircraft.Phases?.DepartureClearance is not { } stored)
        {
            ClearPhaseChain(aircraft, cancelledBy);
            return;
        }

        string? clearedSummary = PhaseClearSummary.Build(aircraft.Phases);
        ReplacePhaseChain(aircraft, new PhaseList { DepartureClearance = stored });
        if (clearedSummary is not null)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}");
        }
    }

    /// <summary>
    /// <see cref="ClearPhaseChain"/> for a command that replaces an approach but keeps its landing clearance
    /// (FOLLOW from an intercept or approach navigation): the chain is cleared and dropped, the turn-rate and
    /// turn-direction overrides released, airborne FOLLOW state cleared and the assigned altitude re-armed, but
    /// an empty <see cref="PhaseList"/> carrying the landing clearance and its runway is left for the caller to
    /// build on. A warning naming <paramref name="cancelledBy"/> is appended.
    /// </summary>
    internal static void ClearPhaseChainKeepingClearance(AircraftState aircraft, string cancelledBy)
    {
        ClearanceType? clearance = aircraft.Phases?.LandingClearance;
        string? clearedRunwayId = aircraft.Phases?.ClearedRunwayId;
        var replacement = new PhaseList { LandingClearance = clearance, ClearedRunwayId = clearedRunwayId };
        // The controller's "at or above" altitude stands until it is cancelled; FOLLOW does not cancel it.
        PatternAltitudeFloor.CarryOnto(aircraft.Phases, replacement);
        string clearedSummary = ReplacePhaseChain(aircraft, replacement);

        string kept = clearance is null ? "" : ", landing clearance kept";
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by {cancelledBy}{kept}");
    }

    /// <summary>
    /// <see cref="ClearPhaseChainKeepingClearance"/> for a FOLLOW that re-sequences an approach follower onto another runway:
    /// the landing clearance and its runway go with the chain (7110.65 §3-10-5.a/c ties a landing clearance to its runway),
    /// leaving an empty <see cref="PhaseList"/> for the caller to build on, and the warning names the cancelled clearance's
    /// runway <paramref name="oldRunway"/>.
    /// </summary>
    private static void ClearPhaseChainDroppingClearance(AircraftState aircraft, string oldRunway)
    {
        var replacement = new PhaseList();
        // The landing clearance goes with its runway; the controller's "at or above" altitude stands until it is cancelled.
        PatternAltitudeFloor.CarryOnto(aircraft.Phases, replacement);
        string clearedSummary = ReplacePhaseChain(aircraft, replacement);
        aircraft.PendingWarnings.Add(FollowVoidedClearanceWarning(aircraft, clearedSummary, oldRunway));
    }

    /// <summary>
    /// The warning every FOLLOW re-sequence that voids a landing clearance gives the RPO (7110.65 §3-10-5.c): the cleared
    /// chain's <paramref name="clearedSummary"/> and the cancelled clearance's runway <paramref name="oldRunway"/>.
    /// </summary>
    private static string FollowVoidedClearanceWarning(AircraftState aircraft, string clearedSummary, string oldRunway)
    {
        string runway = RunwayIdentifier.ToDisplayDesignator(oldRunway);
        return $"{aircraft.Callsign} {clearedSummary} cancelled by FOLLOW, landing clearance RWY {runway} cancelled";
    }

    /// <summary>
    /// <see cref="PatternCommandHandler.TryEnterPattern"/> for a FOLLOW re-sequence onto another runway's pattern: when the
    /// entry voids the standing landing clearance (its runway is no longer the cleared one), the RPO is told with
    /// <see cref="FollowVoidedClearanceWarning"/>, as the approach path does. An entry that keeps the clearance warns nothing.
    /// The entry is for <paramref name="runway"/> at its own airport, wherever the follower departed from or is filed to.
    /// </summary>
    private static CommandResult EnterPatternForFollow(AircraftState aircraft, RunwayInfo runway, EnterPatternRequest request)
    {
        string? clearedRunway = (aircraft.Phases?.LandingClearance is not null) ? aircraft.Phases.ClearedRunwayId : null;
        string clearedSummary = ClearedChainSummary(aircraft);
        EnterPatternRequest onRunway = request with { RunwayId = runway.Designator, RunwayAirport = runway.AirportId };
        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, onRunway);
        if (
            result.Success
            && (clearedRunway is not null)
            && !string.Equals(aircraft.Phases?.ClearedRunwayId, clearedRunway, StringComparison.OrdinalIgnoreCase)
        )
        {
            aircraft.PendingWarnings.Add(FollowVoidedClearanceWarning(aircraft, clearedSummary, clearedRunway));
        }

        return result;
    }

    /// <summary>
    /// Clears and drops the aircraft's phase chain, leaves <paramref name="replacement"/> in its place and releases the control
    /// state the chain owned (<see cref="ReleaseChainControlState"/>). The cleared chain's <see cref="PhaseClearSummary"/>, or
    /// "approach" when it had none.
    /// </summary>
    private static string ReplacePhaseChain(AircraftState aircraft, PhaseList replacement)
    {
        bool clearedGoAround = aircraft.Phases?.CurrentPhase is GoAroundPhase;
        string clearedSummary = ClearedChainSummary(aircraft);
        // No route to the room's active runways: this handler is not given the dispatch context.
        aircraft.Phases?.Clear(BuildMinimalContext(aircraft, ActiveRunways.Empty));
        aircraft.Phases = replacement;
        ReleaseChainControlState(aircraft, clearedGoAround);
        return clearedSummary;
    }

    /// <summary>
    /// The aircraft's phase chain as a warning names it when cleared: its <see cref="PhaseClearSummary"/>, or "approach" when
    /// it has none.
    /// </summary>
    private static string ClearedChainSummary(AircraftState aircraft) =>
        ((aircraft.Phases is { } phases) ? PhaseClearSummary.Build(phases) : null) ?? "approach";

    /// <summary>
    /// The control state a torn-down phase chain owned: turn-rate and turn-direction overrides are released,
    /// airborne FOLLOW state is cleared, and the last assigned altitude is re-armed where
    /// <see cref="ResumeAssignedAltitudeAfterPhaseClear"/> allows it.
    /// </summary>
    private static void ReleaseChainControlState(AircraftState aircraft, bool clearedGoAround)
    {
        aircraft.Targets.TurnRateOverride = null;
        aircraft.Targets.HasExplicitTurnRate = false;
        aircraft.Targets.PreferredTurnDirection = null;
        AirborneFollowHelper.ClearFollowState(aircraft);
        ResumeAssignedAltitudeAfterPhaseClear(aircraft, clearedGoAround);
    }
}
