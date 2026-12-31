using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Shared go-around trigger used by <see cref="FinalApproachPhase"/> and
/// <see cref="LandingPhase"/>. Inserts a <see cref="GoAroundPhase"/> (plus any
/// instrument-approach missed-approach phases) and advances the phase list.
///
/// Both phases delegate here so the go-around wiring — VFR pattern-direction
/// default, MAP phase selection, pattern-altitude target, the clearances and
/// the follow every go-around voids, and phase-list replacement — lives in one place.
/// </summary>
internal static class GoAroundHelper
{
    /// <summary>
    /// Trigger a go-around from any predecessor phase. Routes the going-around call by the pilot's tuned position (in
    /// solo, spoken when on the student's side or an AI-staffed position, else a warning; the RPO routing in an RPO room),
    /// picks the appropriate missed-approach phase sequence, and advances the phase list to the new <see cref="GoAroundPhase"/>.
    /// </summary>
    public static void Trigger(PhaseContext ctx, string reason) => Trigger(ctx, Pilot.PilotResponder.BuildGoingAround(ctx.Aircraft, reason));

    /// <summary>
    /// <see cref="Trigger(PhaseContext, string)"/> with a caller-supplied transmission, for
    /// go-arounds whose reason must be SPOKEN rather than left in the terminal parenthetical —
    /// AIM §5-5-5.a.2 requires the reason on the air when the pilot initiates the missed
    /// approach (e.g. lost visual reference on a visual approach).
    /// </summary>
    public static void Trigger(PhaseContext ctx, Pilot.PilotSpeechText speech)
    {
        if (ctx.Aircraft.Phases is null)
        {
            return;
        }

        Pilot.PilotResponder.RouteByTunedPosition(ctx.Aircraft, Pilot.PilotReportRouting.From(ctx), speech);

        ClimbOut instructed = CommandDispatcher.TakeOnTheGoClimbOut(ctx.Aircraft, block => !ctx.Aircraft.Queue.IsBehindApplying(block));
        if (instructed != default)
        {
            InstallOnTheGoGoAround(ctx, Merge(ctx.Aircraft, false, default, default, instructed).ClimbOut);
            return;
        }

        ctx.Aircraft.Phases.TrafficDirection = ResolvePatternIntent(ctx.Aircraft);

        bool isPattern = ctx.Aircraft.Phases.TrafficDirection is not null;

        // For instrument approaches with MAP data, queue the published missed-approach phases.
        List<Phase> missedApproachPhases = isPattern ? [] : ApproachCommandHandler.BuildMissedApproachPhases(ctx.Aircraft);

        (int? climbOutFt, int? climbBeyondTriggerFt, bool handsOver) = ResolveMissedApproachClimbOut(ctx, isPattern, missedApproachPhases, null);
        var goAround = new GoAroundPhase
        {
            TargetAltitude = climbOutFt,
            ClimbBeyondTriggerFt = climbBeyondTriggerFt,
            HandsOverAtMissedApproachPoint = handsOver,
            ReenterPattern = isPattern,
            NextLandingFullStop = CaptureLandingFullStopIntent(ctx.Aircraft.Phases),
        };

        InstallGoAroundPhases(ctx, goAround, missedApproachPhases);
    }

    /// <summary>
    /// Starts the go-around that flies an on-the-go instruction, commanded and pilot-started alike. With a heading it has no
    /// published missed approach behind it and ends the approach: it climbs straight to the instructed altitude (else the one a
    /// heading given with a go-around climbs to, <see cref="PatternCommandHandler.InstructedGoAroundFloorFt"/>) and turns past the
    /// missed approach point, the runway threshold on a visual approach or none, once <see cref="GoAroundPhase.NoTurnAgl"/> above the
    /// field. With an altitude alone it flies the published missed approach, when there is one, at that altitude.
    /// </summary>
    internal static void InstallOnTheGoGoAround(PhaseContext ctx, ClimbOut climbOut)
    {
        AircraftState aircraft = ctx.Aircraft;
        PhaseList phases = aircraft.Phases!;
        List<Phase> missedApproachPhases = (climbOut.Path is null) ? ApproachCommandHandler.BuildMissedApproachPhases(aircraft) : [];
        bool fliesTheMissed = missedApproachPhases.Count > 0;
        (int? climbOutFt, int? climbBeyondTriggerFt, bool handsOver) = ResolveMissedApproachClimbOut(
            ctx,
            false,
            missedApproachPhases,
            climbOut.AltitudeFt?.Value
        );
        var goAround = new GoAroundPhase
        {
            AssignedMagneticHeading = climbOut.Path?.Value.Heading,
            AssignedTurn = climbOut.Path?.Value.Turn,
            HeadingGivenIn = climbOut.Path?.GivenIn,
            FliesOnTheGo = true,
            TurnsPastMissedApproachPoint = climbOut.Path is not null,
            TargetAltitude = fliesTheMissed
                ? climbOutFt
                : (
                    climbOut.AltitudeFt?.Value ?? PatternCommandHandler.InstructedGoAroundFloorFt(aircraft, phases.ActiveApproach, ctx.FieldElevation)
                ),
            AltitudeGivenIn = climbOut.AltitudeFt?.GivenIn,
            ClimbBeyondTriggerFt = climbBeyondTriggerFt,
            HandsOverAtMissedApproachPoint = handsOver,
            ReenterPattern = false,
            NextLandingFullStop = CaptureLandingFullStopIntent(phases),
        };

        InstallGoAroundPhases(ctx, goAround, missedApproachPhases);
        if (!fliesTheMissed)
        {
            phases.ActiveApproach = null;
        }

        aircraft.Targets.AssignedAltitude = climbOut.AltitudeFt?.Value;
        if (climbOut.AltitudeFt is { Value: var altitudeFt })
        {
            aircraft.Targets.TargetAltitude = altitudeFt;
            if (fliesTheMissed)
            {
                WarnHeldBelowItsTurn(aircraft, altitudeFt);
            }
        }
    }

    /// <summary>The climb-out the running <paramref name="goAround"/> flies: no path while it is the published or default one.</summary>
    internal static ClimbOut ClimbOutFlown(PhaseContext ctx, GoAroundPhase goAround)
    {
        PatternDirection? pattern = goAround.ReenterPattern ? ctx.Aircraft.Phases?.TrafficDirection : null;
        bool namesPath = (goAround.HeadingGivenIn is not null) || (goAround.AssignedMagneticHeading is not null);
        return new ClimbOut(
            namesPath
                ? new GivenValue<ClimbOutPath>(
                    new ClimbOutPath(goAround.AssignedMagneticHeading, goAround.AssignedTurn, pattern),
                    goAround.HeadingGivenIn
                )
                : null,
            new GivenValue<int>(ClimbInForceFt(ctx, goAround), goAround.AltitudeGivenIn)
        );
    }

    /// <summary>
    /// The climb-out flown once <paramref name="commanded"/>, given with a go-around, and <paramref name="instructed"/>, given on the
    /// go, are applied to <paramref name="flown"/> in that order: of the path and of the altitude, the one given later
    /// (<see cref="ClimbOut.With"/>). A go-around that flies an on-the-go instruction, or did before
    /// (<paramref name="fliesOnTheGo"/>), never descends for what it is given (<see cref="WithoutDescendingFt"/>).
    /// </summary>
    internal static MergedClimbOut Merge(AircraftState aircraft, bool fliesOnTheGo, ClimbOut flown, ClimbOut commanded, ClimbOut instructed)
    {
        ClimbOut merged = flown.With(commanded).With(instructed);
        bool onTheGoPath = merged.HasPathOf(instructed);
        bool onTheGoAltitude = merged.HasAltitudeOf(instructed) || (fliesOnTheGo && merged.HasAltitudeOf(flown));
        bool climbsOnly = fliesOnTheGo || onTheGoPath || onTheGoAltitude;
        return new MergedClimbOut((climbsOnly && (merged != flown)) ? WithoutDescending(aircraft, merged) : merged, onTheGoPath, onTheGoAltitude);
    }

    private static ClimbOut WithoutDescending(AircraftState aircraft, ClimbOut climbOut) =>
        (climbOut.AltitudeFt is { } altitude)
            ? climbOut with
            {
                AltitudeFt = altitude with { Value = WithoutDescendingFt(aircraft, altitude.Value) },
            }
            : climbOut;

    /// <summary>
    /// Gives the running <paramref name="goAround"/> what <paramref name="merged"/> changes of the climb-out it flies, as if it had
    /// been waiting when the go-around started. An on-the-go heading ends the published missed approach and the approach. An altitude
    /// alone leaves the path flown as it is.
    /// </summary>
    internal static void AmendWithOnTheGo(PhaseContext ctx, GoAroundPhase goAround, MergedClimbOut merged)
    {
        PhaseList phases = ctx.Aircraft.Phases!;
        ClimbOut flown = ClimbOutFlown(ctx, goAround);
        ClimbOut climbOut = merged.ClimbOut;
        goAround.FliesOnTheGo |= merged.OnTheGoPath || merged.OnTheGoAltitude;
        if ((climbOut.Path is { } path) && (path != flown.Path))
        {
            goAround.TakeOnTheGoHeading(ctx, path, climbOut.AltitudeFt?.Value ?? ClimbInForceFt(ctx, goAround));
            phases.ReplaceUpcoming([]);
            phases.ActiveApproach = null;
        }

        if ((climbOut.AltitudeFt is not { GivenIn: not null } altitude) || (altitude == flown.AltitudeFt))
        {
            return;
        }

        goAround.TakeOnTheGoAltitude(ctx, altitude.Value, altitude.GivenIn);
        if (goAround.ClimbBeyondTriggerFt is not null)
        {
            WarnHeldBelowItsTurn(ctx.Aircraft, altitude.Value);
        }
    }

    /// <summary>
    /// The altitude a running go-around climbs to once it is given a heading alone: the controller's, when the climb goes there;
    /// on an approach the one a heading given with a go-around climbs to
    /// (<see cref="PatternCommandHandler.InstructedGoAroundFloorFt"/>), and with the approach ended the go-around's own.
    /// </summary>
    internal static int ClimbInForceFt(PhaseContext ctx, GoAroundPhase goAround)
    {
        if (AssignedAltitudeClimbedToFt(ctx.Aircraft) is { } assignedFt)
        {
            return assignedFt;
        }

        ApproachClearance? approach = ctx.Aircraft.Phases?.ActiveApproach;
        return ((approach is null) && (goAround.TargetAltitude is { } ownFt))
            ? ownFt
            : PatternCommandHandler.InstructedGoAroundFloorFt(ctx.Aircraft, approach, ctx.FieldElevation);
    }

    /// <summary>
    /// The assigned altitude when the climb goes there, or is level there; else null. A go-around sets its own climb target as it
    /// starts, so on a running one an altitude assigned before it is not the one climbed to.
    /// </summary>
    internal static int? AssignedAltitudeClimbedToFt(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;
        double climbsToFt = targets.TargetAltitude ?? aircraft.Altitude;
        return ((targets.AssignedAltitude is { } assignedFt) && (Math.Abs(assignedFt - climbsToFt) <= FlightPhysics.AltitudeSnapFt))
            ? (int)assignedFt
            : null;
    }

    /// <summary>
    /// The altitude a commanded go-around levels at from the start: the one given with a go-around that keeps the published missed
    /// approach (<paramref name="keptMissedFt"/>), else an on-the-go one; null for any other.
    /// </summary>
    internal static int? LevelOffAltitudeFt(MergedGoAround merged, int? keptMissedFt) =>
        keptMissedFt ?? (merged.OnTheGoAltitude ? merged.Command.TargetAltitude : null);

    /// <summary>
    /// Warns that a go-around on the published missed approach levels off at an on-the-go altitude below the one its first leg turns
    /// at (<see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>), so it flies that leg on until it is climbed.
    /// </summary>
    private static void WarnHeldBelowItsTurn(AircraftState aircraft, int altitudeFt)
    {
        if ((aircraft.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt is { } turnFt) && (altitudeFt < turnFt))
        {
            aircraft.PendingWarnings.Add(
                $"{aircraft.Callsign} on the go: holds the missed approach course at {altitudeFt}, its turn is at {turnFt} or above"
            );
        }
    }

    /// <summary>
    /// <paramref name="altitudeFt"/>, or for an aircraft above it the present altitude to the nearest 100 ft: a go-around levels off
    /// where it is rather than descend.
    /// </summary>
    internal static int WithoutDescendingFt(AircraftState aircraft, int altitudeFt) =>
        (aircraft.Altitude <= altitudeFt) ? altitudeFt : Math.Max(altitudeFt, (int)Math.Round(aircraft.Altitude / 100.0) * 100);

    /// <summary>
    /// Resolves whether the aircraft should re-enter the traffic pattern after a go-around, and on
    /// which side. Shared by the automatic go-around (<see cref="Trigger"/>) and the <c>GA</c> command
    /// (<c>PatternCommandHandler.TryGoAround</c>) so both entry points agree — a controller-issued
    /// go-around must not behave differently from one the simulation triggers itself.
    ///
    /// Per the Pilot/Controller Glossary entry for GO AROUND, a VFR aircraft or one on a visual approach
    /// overflies the runway climbing to pattern altitude and enters the pattern via the crosswind leg
    /// unless ATC advises otherwise. An aircraft already flying a pattern keeps its direction; otherwise
    /// the side comes from the controller's last persistent MLT/MRT intent, then the pattern legs the
    /// aircraft has been flying (an <c>ERD 28R</c> survives a <c>CLAND</c>, which drops both direction
    /// fields to signal full-stop intent), then the runway's L/R suffix, then left traffic (AIM 4-3-3.c).
    /// IFR aircraft not already in a pattern return null — they fly the published missed approach or
    /// runway heading and await instructions.
    /// </summary>
    internal static PatternDirection? ResolvePatternIntent(AircraftState aircraft)
    {
        PhaseList? phases = aircraft.Phases;
        if (phases is null)
        {
            return null;
        }

        if (phases.TrafficDirection is { } current)
        {
            return current;
        }

        if (!aircraft.FlightPlan.IsVfr)
        {
            return null;
        }

        return aircraft.Pattern.TrafficDirection
            ?? InferDirectionFromPatternLegs(phases)
            ?? PatternGeometry.InferDefaultPatternDirection(phases.AssignedRunway)
            ?? PatternDirection.Left;
    }

    /// <summary>
    /// Recovers the pattern side from the aircraft's own pattern legs. Completed legs stay in the
    /// phase list with their waypoints intact, so a circuit flown before the direction fields were
    /// cleared still names the side the controller assigned.
    /// </summary>
    private static PatternDirection? InferDirectionFromPatternLegs(PhaseList phases)
    {
        foreach (Phase phase in phases.Phases)
        {
            PatternDirection? direction = phase switch
            {
                UpwindPhase { Waypoints: { } up } => up.Direction,
                CrosswindPhase { Waypoints: { } cw } => cw.Direction,
                DownwindPhase { Waypoints: { } dw } => dw.Direction,
                BasePhase { Waypoints: { } bp } => bp.Direction,
                _ => (PatternDirection?)null,
            };

            if (direction is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolve the climb-out target altitude for a go-around when the controller did not specify one: when missed-approach
    /// phases were built, the altitude the published missed approach turns at when it has one
    /// (<see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>: the go-around flies its first leg to it, then the missed
    /// approach turns and climbs on), else the published missed-approach altitude no higher than the lowest published cap on
    /// the missed fixes (<see cref="CappedMissedApproachAltitudeFt"/>: the go-around climbs toward it to the missed approach
    /// point and hands over to the missed navigation there); otherwise pattern altitude less the upwind's handoff margin
    /// (AIM 4-3-2) for a pattern go-around, otherwise null (the phase self-clears at 2000 ft AGL).
    /// </summary>
    internal static int? ResolveClimbOutAltitude(PhaseContext ctx, bool isPattern, IReadOnlyList<Phase> missedApproachPhases)
    {
        if (missedApproachPhases.Count > 0)
        {
            ApproachClearance clearance = ctx.Aircraft.Phases!.ActiveApproach!;
            return clearance.MissedApproachTurnTriggerFt ?? CappedMissedApproachAltitudeFt(clearance.MissedApproachFixes);
        }

        // AIM 4-3-2: hand off to UpwindPhase at pattern altitude less its crosswind-turn margin, so
        // the turn becomes available at the same threshold as a VFR departure.
        if (isPattern)
        {
            return (int)(ResolvePatternAltitudeMsl(ctx) - UpwindPhase.PatternHandoffMarginFt);
        }

        return null;
    }

    /// <summary>
    /// The altitude a go-around flying the published missed approach climbs to while its climb-out target is the missed
    /// approach's turn altitude (<see cref="GoAroundPhase.ClimbBeyondTriggerFt"/>): the published missed-approach altitude, no
    /// higher than the lowest published cap on the missed fixes (<see cref="ApproachNavigationPhase.PublishedMissedCapFt"/>), and
    /// never below the turn trigger, so the go-around still reaches its own target and hands over; the turn altitude itself
    /// when the missed fixes publish none. Null with no missed-approach phases or no turn altitude.
    /// </summary>
    internal static int? ResolveClimbBeyondTriggerFt(PhaseContext ctx, IReadOnlyList<Phase> missedApproachPhases)
    {
        if ((missedApproachPhases.Count == 0) || (ctx.Aircraft.Phases?.ActiveApproach is not { MissedApproachTurnTriggerFt: not null } clearance))
        {
            return null;
        }

        int triggerFt = clearance.MissedApproachTurnTriggerFt.Value;
        return Math.Max(CappedMissedApproachAltitudeFt(clearance.MissedApproachFixes) ?? triggerFt, triggerFt);
    }

    /// <summary>
    /// The published missed-approach altitude (<see cref="ApproachCommandHandler.GetMissedApproachAltitude"/>), lowered to the
    /// lowest published cap on the missed fixes (<see cref="ApproachNavigationPhase.PublishedMissedCapFt"/>) when that is below
    /// it. Null when the missed approach publishes no altitude.
    /// </summary>
    private static int? CappedMissedApproachAltitudeFt(IReadOnlyList<ApproachFix> missedFixes)
    {
        int? missedFt = ApproachCommandHandler.GetMissedApproachAltitude(missedFixes);
        return ((missedFt is { } ft) && (ApproachNavigationPhase.PublishedMissedCapFt(missedFixes, 0) is { } cap) && (cap < ft))
            ? (int)cap
            : missedFt;
    }

    /// <summary>
    /// Whether a go-around hands over to the missed navigation at the missed approach point
    /// (<see cref="GoAroundPhase.HandsOverAtMissedApproachPoint"/>): it flies a published missed approach whose first leg has
    /// no coded turn altitude (no <see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>).
    /// </summary>
    internal static bool HandsOverAtMissedApproachPoint(PhaseContext ctx, IReadOnlyList<Phase> missedApproachPhases) =>
        (missedApproachPhases.Count > 0) && (ctx.Aircraft.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt is null);

    /// <summary>
    /// The climb-out of a go-around that flies the published missed approach, or of any other with no altitude given: its
    /// target (<see cref="ResolveClimbOutAltitude"/>), the altitude it climbs to past a coded turn altitude
    /// (<see cref="ResolveClimbBeyondTriggerFt"/>, or <paramref name="keptAssignedFt"/>, the altitude given with a go-around that
    /// keeps the published missed approach) and whether it hands over at the missed approach point
    /// (<see cref="HandsOverAtMissedApproachPoint(PhaseContext, IReadOnlyList{Phase})"/>).
    /// </summary>
    internal static (int? TargetAltitude, int? ClimbBeyondTriggerFt, bool HandsOver) ResolveMissedApproachClimbOut(
        PhaseContext ctx,
        bool isPattern,
        IReadOnlyList<Phase> missedApproachPhases,
        int? keptAssignedFt
    )
    {
        int? climbBeyondTriggerFt = ResolveClimbBeyondTriggerFt(ctx, missedApproachPhases);
        int? beyondFt = ((keptAssignedFt is { } assignedFt) && (climbBeyondTriggerFt is not null)) ? assignedFt : climbBeyondTriggerFt;
        return (ResolveClimbOutAltitude(ctx, isPattern, missedApproachPhases), beyondFt, HandsOverAtMissedApproachPoint(ctx, missedApproachPhases));
    }

    /// <summary>
    /// Pattern altitude (feet MSL) the go-around climbs toward. Resolves the airport-authored TPA
    /// and any commanded override (<c>MRT 15</c>) exactly as the auto-cycled circuit does in
    /// <c>PhaseRunner</c>, so the go-around hands off at the same altitude the following
    /// <c>UpwindPhase</c> levels at. Falls back to the context's field elevation when no runway is
    /// assigned — a nullable-arithmetic collapse there would silently revert the aircraft to the
    /// 2000 ft AGL self-clear climb.
    /// </summary>
    private static double ResolvePatternAltitudeMsl(PhaseContext ctx)
    {
        double categoryAglFt = CategoryPerformance.PatternAltitudeAgl(ctx.Category);
        if (ctx.Runway is not { } runway)
        {
            return ctx.FieldElevation + categoryAglFt;
        }

        AirportGroundLayout? layout = ctx.GroundLayout ?? ctx.Aircraft.Ground.Layout;
        (double? _, double? altitudeOverrideFt) = PatternGeometry.ResolveAuthoredOverrides(
            runway,
            layout?.FindRunway(runway.Designator),
            ctx.Category,
            commandSizeNm: null,
            ctx.Aircraft.Pattern.AltitudeOverrideFt
        );

        return altitudeOverrideFt ?? (runway.AirportElevationFt + categoryAglFt);
    }

    /// <summary>
    /// Replace the upcoming phases with the go-around (plus any missed-approach phases),
    /// advance the phase list to it, and fire the phase-advanced hook. Shared by the
    /// automatic (<see cref="Trigger"/>) and manual (GA command) go-around paths, and every
    /// go-around clears the follow along with the clearances it supersedes.
    /// </summary>
    internal static void InstallGoAroundPhases(PhaseContext ctx, GoAroundPhase goAround, IReadOnlyList<Phase> missedApproachPhases)
    {
        PhaseList phaseList = ctx.Aircraft.Phases!;
        TowerPlanWriter.ApplyGoAround(ctx.Aircraft, goAround.ReenterPattern);

        // Any go-around off a visual approach voids the clearance (7110.65 §7-4-1: handled as
        // any go-around; a visual has no missed approach segment, so nothing survives to fly).
        // Without this, TickVisualDetection keeps running the acquisition ladder against a dead
        // clearance and can silently re-acquire on the climbout. Shared by the automatic
        // (Trigger) and manual (GA command) paths. A fresh CVA re-arms everything.
        if (phaseList.ActiveApproach?.ApproachId.StartsWith("VIS", StringComparison.Ordinal) == true)
        {
            VisualApproachHelper.VoidVisualApproach(ctx.Aircraft);
        }

        // Every go-around voids the landing-family clearance, visual or not: 7110.65 7-4-1
        // handles a broken-off visual "as any go-around", and AIM 5-5-5.a.6 has the pilot
        // *request* the next action after a missed approach — so no clearance survives, and
        // the 3-9-4.c.1.(b) LUAW restriction (which applies only while a clearance still
        // stands) correctly lifts. ActiveApproach deliberately survives (7110.65 4-8-9.a:
        // the approach clearance itself authorizes flying the published missed approach).
        phaseList.LandingClearance = null;
        phaseList.ClearedRunwayId = null;

        // An ELD/ERD downwind width was for the circuit this go-around abandons; the next circuit is normal size.
        phaseList.CircuitDownwindWidthNm = null;
        // So was an IFR visual approach's pattern altitude.
        phaseList.CircuitPatternAltitudeFt = null;
        // And the controller's "at or above" altitude: a go-around or missed approach cancels it.
        phaseList.PatternAltitudeFloorFt = null;
        phaseList.PatternAltitudeFloorAskedLower = false;

        // An altitude assigned before the go-around is no altitude for the missed approach, which climbs to the published
        // missed-approach altitude (AIM 5-5-5.a.4): it is cleared, so an altitude the controller gives with the go-around or
        // after it is the only one the missed approach reads as assigned (AIM 4-4-10.g).
        if (missedApproachPhases.Count > 0)
        {
            ApproachAltitudeHold.Release(ctx.Aircraft, "go-around");
            ctx.Aircraft.Targets.AssignedAltitude = null;
        }

        ctx.Aircraft.Pattern.PendingLandingClearance = null;

        // The follow goes with it: accepting a follow means maneuvering to keep in-trail separation (AIM 4-4-14.b), and a
        // go-around abandons it — the pilot asks ATC for the next action (AIM 5-5-5.a.6), as with the landing clearance above.
        // Cleared before ReplaceUpcoming so ClearFollowState disarms the outgoing climb's pending pursuit, not the new go-around's.
        AirborneFollowHelper.ClearFollowState(ctx.Aircraft);

        // The hold-short target goes with it: AIM 4-3-11.b.5 holds an accepted LAHSO clearance only "unless an
        // amended clearance is obtained", and a go-around amends it. Left set, LandingPhase.OnStart re-arms the
        // hold short on the next landing this aircraft flies — which may be a different runway.
        phaseList.LahsoHoldShort = null;

        // A taxi route stored on the rollout (a TAXI given on it) and the exit it implied were the plan for this landing's exit:
        // left set, CROSS would amend a route that never starts and the next landing would exit where this one was told to. An
        // exit instruction the controller gave on its own stays, as on any go-around.
        if ((phaseList.TaxiImpliedExit is { } implied) && ReferenceEquals(phaseList.RequestedExit, implied))
        {
            phaseList.RequestedExit = null;
        }

        // An HS given on the rollout held this landing's exit short of a runway; the go-around ends that exit, so the hold-short
        // goes, and a preference that carried nothing else goes with it.
        if (phaseList.RequestedExit is { } requested)
        {
            requested.HoldShortRunway = null;
            phaseList.RequestedExit = ExitPreference.AsExitInstruction(requested);
        }

        phaseList.TaxiImpliedExit = null;
        if (phaseList.TaxiRoute is not null)
        {
            phaseList.ClearStoredTaxiRoute();
        }

        var phases = new List<Phase> { goAround };
        phases.AddRange(missedApproachPhases);

        phaseList.ReplaceUpcoming(phases);
        phaseList.AdvanceToNext(ctx);
        FlightPhysics.NotifyPhaseAdvanced(ctx.Aircraft);
    }

    /// <summary>
    /// Captures the aircraft's pre-go-around landing intent from the last pending
    /// approach-ending phase. Drives the next auto-cycled circuit's terminator: a
    /// TG aircraft keeps cycling TG (returns false), a landing aircraft keeps trying
    /// to land (returns true). Without this, every VFR aircraft would be forced into
    /// TG cycling after a go-around regardless of what the pilot was originally doing.
    /// Default true (full-stop) when no terminator is queued — a visual aircraft
    /// stays in landing intent instead of being silently switched to TG.
    /// </summary>
    internal static bool CaptureLandingFullStopIntent(PhaseList list)
    {
        for (int i = list.Phases.Count - 1; i >= 0; i--)
        {
            Phase phase = list.Phases[i];
            if (phase.Status != PhaseStatus.Pending)
            {
                continue;
            }

            switch (phase)
            {
                case LandingPhase:
                case HelicopterLandingPhase:
                    return true;
                case TouchAndGoPhase:
                case StopAndGoPhase:
                case LowApproachPhase:
                    return false;
            }
        }

        return true;
    }
}
