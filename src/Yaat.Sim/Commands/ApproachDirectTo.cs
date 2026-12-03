using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// A direct to a fix on the cleared approach keeps the approach clearance (AIM 5-4-6.f and h; 7110.65 4-2-5.a.3): only
/// cancelling the approach clearance cancels it (7110.65 4-8-1.a). DCT, DCTF, TLDCT and TRDCT to one fix of a CAPP or JAPP
/// chain re-point that chain in place: the approach navigation phase flying the fix is pointed at it, and a hold-in-lieu or
/// procedure turn before it is dropped with the navigation before it (7110.65 4-8-1.h.3; AIM 5-4-7.f), while one at or past
/// it is still flown (AIM 5-4-6.h.4). In a procedure turn, a direct to the turn's own fix lets the turn continue. Any other
/// fix of the cleared procedure is on the approach too (AIM 5-4-6.a: feeder routes are part of the approach clearance): a
/// fix on another transition switches the approach to that transition, and a fix the join trimmed off is flown to, the
/// chain rebuilt from the procedure from that fix on, with the transition's hold-in-lieu or procedure turn. Established on
/// the final, a fix ahead on the final course keeps the approach as it is flown (7110.65 4-8-1.a.6). Every other direct
/// falls through to the dispatcher's phase clear, as before.
/// </summary>
internal static class ApproachDirectTo
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachDirectTo");

    /// <summary>
    /// The most a fix ahead on the final course may lie off the final approach course, seen from the aircraft. A YAAT
    /// convention borrowed from the controller's intercept limit (7110.65 4-8-1.a.6 and 4-8-1.h.3, which bind the controller,
    /// not the pilot), not an FAA tolerance.
    /// </summary>
    private const double AheadOnFinalMaxDeg = 30.0;

    /// <summary>
    /// Where a kept direct points the chain: the phase list index of the approach navigation phase and the fix index in it,
    /// or a negative <see cref="FixIndex"/> when the chain already flies to the fix (a hold or a procedure turn at that fix,
    /// the final); with a <see cref="Rebuild"/>, the chain is rebuilt from the procedure instead.
    /// </summary>
    private sealed record KeepPlan(int PhaseIndex, int FixIndex, string FixName, TurnDirection? Turn, string Message, ChainRebuild? Rebuild);

    /// <summary>
    /// A chain rebuilt from the procedure for a fix not on it: the clearance it flies on, the transition flown from the fix
    /// (null for the common legs) and the approach fixes from the fix on.
    /// </summary>
    private sealed record ChainRebuild(
        ApproachClearance Clearance,
        CifpApproachProcedure Procedure,
        CifpTransition? Transition,
        List<ApproachFix> Fixes
    );

    /// <summary>The one fix a direct-to command names, its turn direction and its readback's lead words.</summary>
    private sealed record DirectFix(ResolvedFix Fix, TurnDirection? Turn);

    /// <summary>
    /// Whether the phase chain must not be cleared for a block: it holds a direct the cleared approach keeps, and every other
    /// command in it that the current phase would clear for is one too. Changes nothing: the keep itself is applied when the
    /// block's command applies (<see cref="TryKeep"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft the block is for.</param>
    /// <param name="commands">The block's commands.</param>
    /// <returns>True when the block keeps the approach.</returns>
    public static bool KeepsApproach(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if ((aircraft.Phases?.CurrentPhase is not { } phase) || !commands.Any(c => FindKeep(c, aircraft) is not null))
        {
            return false;
        }

        return commands.All(c => (FindKeep(c, aircraft) is not null) || !ClearsThePhase(c, phase));
    }

    private static bool ClearsThePhase(ParsedCommand command, Phase phase) =>
        CommandDispatcher.ReachesPhaseGate(command) && phase.CanAcceptCommand(CommandDescriber.ToCanonicalType(command)).ClearsThePhase;

    /// <summary>
    /// Applies <paramref name="command"/> as a direct that keeps the cleared approach, when it is one: the chain is re-pointed
    /// at the fix and the readback is the plain command's. The approach clearance, the runway, the landing clearance, the
    /// straight-in flag and the hold's circuits are left as they are.
    /// </summary>
    /// <param name="command">The command being applied.</param>
    /// <param name="aircraft">The aircraft it applies to.</param>
    /// <returns>The command's result when the approach was kept; null when the command is not such a direct.</returns>
    public static CommandResult? TryKeep(ParsedCommand command, AircraftState aircraft)
    {
        if ((FindKeep(command, aircraft) is not { } plan) || (aircraft.Phases is not { } phases))
        {
            return null;
        }

        LogKeep(aircraft, plan);
        if (plan.Rebuild is { } rebuild)
        {
            RebuildChain(aircraft, phases, plan, rebuild);
        }
        else if (plan.FixIndex >= 0)
        {
            RePoint(aircraft, phases, plan);
        }

        return CommandDispatcher.Ok(plan.Message);
    }

    private static void LogKeep(AircraftState aircraft, KeepPlan plan)
    {
        if (!Log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (plan.Rebuild is { } rebuild)
        {
            Log.LogDebug(
                "[ApproachDirectTo] {Callsign}: direct {Fix} keeps the approach, rebuilding from transition {Transition}",
                aircraft.Callsign,
                plan.FixName,
                rebuild.Transition?.Name ?? "(common)"
            );
            return;
        }

        Log.LogDebug(
            "[ApproachDirectTo] {Callsign}: direct {Fix} keeps the approach, phase {Phase} fix {FixIndex}",
            aircraft.Callsign,
            plan.FixName,
            plan.PhaseIndex,
            plan.FixIndex
        );
    }

    private static KeepPlan? FindKeep(ParsedCommand command, AircraftState aircraft)
    {
        if ((ReadDirect(command, aircraft) is not { } direct) || (aircraft.Phases is not { ActiveApproach: { } approach } phases))
        {
            return null;
        }

        if ((phases.HeldPhase is not null) || (phases.CurrentPhase is not { } current))
        {
            return null;
        }

        string name = direct.Fix.Name;
        (int PhaseIndex, int FixIndex)? at = (current is FinalApproachPhase) ? AheadOnFinal(aircraft, approach, name) : FindOnChain(phases, name);
        string message = FlightCommandHandler.DirectToReadback(PhraseologyVerbalizer.FixDisplayTextUpper(name), direct.Turn, routeRejoined: false);
        if (at is { } found)
        {
            return new KeepPlan(found.PhaseIndex, found.FixIndex, name, direct.Turn, message, null);
        }

        return (FindRebuild(phases, current, approach, name) is { } rebuild)
            ? new KeepPlan(phases.CurrentIndex, 0, name, direct.Turn, message, rebuild)
            : null;
    }

    /// <summary>
    /// The direct's one fix. The parser appends the filed route's remainder after the controller's fix, so a command is a
    /// one-fix direct when its fixes are that fix and exactly the remainder the filed route adds to it.
    /// </summary>
    private static DirectFix? ReadDirect(ParsedCommand command, AircraftState aircraft) =>
        command switch
        {
            DirectToCommand d => OneFix(d.Fixes, aircraft, null),
            ForceDirectToCommand f => OneFix(f.Fixes, aircraft, null),
            TurnLeftDirectToCommand l => OneFix(l.Fixes, aircraft, TurnDirection.Left),
            TurnRightDirectToCommand r => OneFix(r.Fixes, aircraft, TurnDirection.Right),
            _ => null,
        };

    private static DirectFix? OneFix(List<ResolvedFix> fixes, AircraftState aircraft, TurnDirection? turn) =>
        ((fixes.Count > 0) && IsOneFixWithFiledRemainder(fixes, aircraft.FlightPlan.Route)) ? new DirectFix(fixes[0], turn) : null;

    private static bool IsOneFixWithFiledRemainder(List<ResolvedFix> fixes, string? route)
    {
        if (fixes.Count == 1)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(route))
        {
            return false;
        }

        List<ResolvedFix> expected = [fixes[0]];
        RouteChainer.AppendRouteRemainder(expected, route);
        return expected.Select(f => f.Name).SequenceEqual(fixes.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The fix on the approach chain still ahead: in the running navigation phase at or past its current fix, or in a
    /// navigation phase after it with only a hold-in-lieu or a procedure turn between. A hold-in-lieu or a procedure turn
    /// being flown at the fix is the fix itself (negative fix index). Null when the fix is not ahead on the chain.
    /// </summary>
    private static (int PhaseIndex, int FixIndex)? FindOnChain(PhaseList phases, string fixName)
    {
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            Phase phase = phases.Phases[i];
            if (!IsApproachChainPhase(phase))
            {
                return null;
            }

            if (MatchInPhase(phase, i == phases.CurrentIndex, fixName) is { } index)
            {
                return (i, index);
            }
        }

        return null;
    }

    /// <summary>An approach navigation leg (not the missed approach), a hold-in-lieu or a procedure turn.</summary>
    private static bool IsApproachChainPhase(Phase phase) =>
        phase is ApproachNavigationPhase { IsMissedApproach: false } or HoldingPatternPhase { IsHoldInLieu: true } or ProcedureTurnPhase;

    /// <summary>
    /// Where <paramref name="fixName"/> lies in one phase of the chain: its index among a navigation phase's fixes (from the
    /// current fix when <paramref name="isCurrent"/>), -1 for a hold-in-lieu or a procedure turn being flown at it, null
    /// when the phase does not hold it ahead.
    /// </summary>
    private static int? MatchInPhase(Phase phase, bool isCurrent, string fixName)
    {
        switch (phase)
        {
            case ApproachNavigationPhase nav:
                int index = IndexOfFix(nav.Fixes, fixName, isCurrent ? nav.CurrentFixIndex : 0);
                return (index >= 0) ? index : null;
            case HoldingPatternPhase hold:
                return FlownAt(isCurrent, hold.FixName, fixName);
            case ProcedureTurnPhase turn:
                return FlownAt(isCurrent, turn.FixName, fixName);
            default:
                return null;
        }
    }

    private static int? FlownAt(bool isCurrent, string phaseFix, string fixName) =>
        (isCurrent && phaseFix.Equals(fixName, StringComparison.OrdinalIgnoreCase)) ? -1 : null;

    private static int IndexOfFix(IReadOnlyList<ApproachFix> fixes, string fixName, int start)
    {
        for (int i = start; i < fixes.Count; i++)
        {
            if (fixes[i].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Established on the final: a fix of the procedure's final legs ahead of the aircraft along the final approach course
    /// keeps the approach as it is flown (a lateral no-op, negative fix index). A fix behind, off the course or not on the
    /// procedure is null, and the direct cancels the approach as before. A clearance restored from a snapshot carries no
    /// procedure, so it is looked up again.
    /// </summary>
    private static (int PhaseIndex, int FixIndex)? AheadOnFinal(AircraftState aircraft, ApproachClearance approach, string fixName)
    {
        CifpApproachProcedure? procedure = approach.Procedure ?? NavigationDatabase.Instance.GetApproach(approach.AirportCode, approach.ApproachId);
        CifpLeg? leg = procedure?.CommonLegs.FirstOrDefault(l => l.FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase));
        if ((leg?.ResolveFixPosition(NavigationDatabase.Instance) is not { } position) || (aircraft.Phases is not { } phases))
        {
            return null;
        }

        var fix = new LatLon(position.Lat, position.Lon);
        var bearing = new TrueHeading(GeoMath.BearingTo(aircraft.Position, fix));
        bool ahead = bearing.AbsAngleTo(approach.FinalApproachCourse) <= AheadOnFinalMaxDeg;
        return ahead ? (phases.CurrentIndex, -1) : null;
    }

    /// <summary>
    /// Points the chain at the plan's fix. A navigation phase after the running one becomes the running phase
    /// (<see cref="PhaseList.SkipAheadTo"/>; a hold being flown first records its fix as passed, as any block that ends it
    /// does). A direct that skips a fix not yet flown holds the present altitude until its fix when no altitude is assigned
    /// (<see cref="ApproachAltitudeHold.HoldPresentAltitude"/>).
    /// </summary>
    private static void RePoint(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        int skipped = SkippedFixCount(phases, plan);
        aircraft.Targets.AssignedMagneticHeading = null;
        aircraft.Targets.PreferredTurnDirection = plan.Turn;

        if (plan.PhaseIndex > phases.CurrentIndex)
        {
            if (phases.CurrentPhase is HoldingPatternPhase hold)
            {
                hold.RecordFixPassed(aircraft.Targets);
            }

            phases.SkipAheadTo(plan.PhaseIndex, ctx);
        }

        ((ApproachNavigationPhase)phases.CurrentPhase!).RejoinAt(plan.FixIndex, ctx);
        if (skipped > 0)
        {
            ApproachAltitudeHold.HoldPresentAltitude(aircraft);
        }
    }

    /// <summary>
    /// A fix of the cleared procedure that is neither ahead on the chain nor flown: one on another transition, or one the
    /// join trimmed off. Looked for in the transitions <see cref="CandidateTransitions"/> orders. Null while the chain is not
    /// being flown (the final, an intercept) or when the fix is not on the procedure. A clearance restored from a snapshot
    /// carries no procedure, so it is looked up again.
    /// </summary>
    private static ChainRebuild? FindRebuild(PhaseList phases, Phase current, ApproachClearance approach, string fixName)
    {
        if (!IsApproachChainPhase(current) || WasFlownOnChain(phases, fixName))
        {
            return null;
        }

        CifpApproachProcedure? procedure = approach.Procedure ?? NavigationDatabase.Instance.GetApproach(approach.AirportCode, approach.ApproachId);
        if (procedure is null)
        {
            return null;
        }

        foreach (CifpTransition? transition in CandidateTransitions(procedure, approach.TransitionName, fixName))
        {
            List<ApproachFix> fixes = FixesOf(procedure, transition);
            int index = IndexOfFix(fixes, fixName, 0);
            if (index >= 0)
            {
                return new ChainRebuild(approach, procedure, transition, fixes.GetRange(index, fixes.Count - index));
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the fix was flown on the chain: one of the fixes of a completed navigation phase, or one before the current fix
    /// of the running phase or of a phase a direct skipped. A fix ahead of the running phase is not "flown"; a transition a
    /// switch abandoned leaves its phase in the list Skipped, and its fixes are flown only up to where the aircraft got.
    /// </summary>
    private static bool WasFlownOnChain(PhaseList phases, string fixName)
    {
        foreach (Phase phase in phases.Phases)
        {
            if ((phase is ApproachNavigationPhase { IsMissedApproach: false } nav) && WasFlown(nav, phases, fixName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool WasFlown(ApproachNavigationPhase nav, PhaseList phases, string fixName)
    {
        int index = IndexOfFix(nav.Fixes, fixName, 0);
        return (index >= 0) && (index < FlownFixCount(nav, phases));
    }

    /// <summary>
    /// The fixes of <paramref name="nav"/> the aircraft has flown: all of a completed phase, those before its current fix
    /// otherwise.
    /// </summary>
    private static int FlownFixCount(ApproachNavigationPhase nav, PhaseList phases) =>
        nav.Status switch
        {
            PhaseStatus.Completed => nav.Fixes.Count,
            PhaseStatus.Skipped => nav.CurrentFixIndex,
            _ => ReferenceEquals(nav, phases.CurrentPhase) ? nav.CurrentFixIndex : 0,
        };

    /// <summary>
    /// The transitions to rebuild from, best first: one that starts at the fix, then the flown transition when it holds the
    /// fix (its own legs or the common legs it flies on to), then the common legs when they hold it, then the other
    /// transitions that contain it in their own legs.
    /// </summary>
    private static IEnumerable<CifpTransition?> CandidateTransitions(CifpApproachProcedure procedure, string? flownName, string fixName)
    {
        CifpTransition? flown = FlownTransition(procedure, flownName);
        foreach (CifpTransition starting in procedure.Transitions.Values.Where(t => StartsAt(t, fixName)))
        {
            yield return starting;
        }

        if ((flown is not null) && !StartsAt(flown, fixName) && HoldsFix(procedure, flown, fixName))
        {
            yield return flown;
        }

        if (procedure.CommonLegs.Any(l => l.FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
        {
            yield return null;
        }

        foreach (CifpTransition other in procedure.Transitions.Values.Where(t => IsOtherHoldingFix(t, flown, fixName)))
        {
            yield return other;
        }
    }

    private static CifpTransition? FlownTransition(CifpApproachProcedure procedure, string? flownName) =>
        ((flownName is not null) && procedure.Transitions.TryGetValue(flownName, out CifpTransition? named)) ? named : null;

    /// <summary>Whether the transition flies the fix: in its own legs, or in the common legs it goes on to.</summary>
    private static bool HoldsFix(CifpApproachProcedure procedure, CifpTransition transition, string fixName) =>
        IndexOfFix(FixesOf(procedure, transition), fixName, 0) >= 0;

    private static bool IsOtherHoldingFix(CifpTransition transition, CifpTransition? flown, string fixName) =>
        !ReferenceEquals(transition, flown) && !StartsAt(transition, fixName) && ContainsFix(transition, fixName);

    private static bool StartsAt(CifpTransition transition, string fixName) =>
        (transition.Legs.Count > 0) && transition.Legs[0].FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsFix(CifpTransition transition, string fixName) =>
        transition.Legs.Any(l => l.FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase));

    private static List<ApproachFix> FixesOf(CifpApproachProcedure procedure, CifpTransition? transition) =>
        (transition is null)
            ? ApproachCommandHandler.BuildApproachFixes(procedure)
            : ApproachCommandHandler.BuildApproachFixesWithTransition(transition, procedure);

    /// <summary>
    /// Rebuilds the chain ahead from the procedure at the plan's fix and makes its first phase the running one: the phases of
    /// the chain still ahead are dropped and the same clearance flies the rebuilt one, switched to its transition. A hold
    /// being flown first records its fix as passed. The direct leaves the published route until its fix, so with no
    /// altitude assigned the aircraft holds its present altitude until then
    /// (<see cref="ApproachAltitudeHold.HoldPresentAltitude"/>). A rebuilt chain that starts with the procedure turn holds
    /// the assigned altitude, else the present one, until the turn's fix, which releases it
    /// (<see cref="ApproachAltitudeHold.HoldUntilTurnFix"/>).
    /// </summary>
    private static void RebuildChain(AircraftState aircraft, PhaseList phases, KeepPlan plan, ChainRebuild rebuild)
    {
        ApproachClearance approach = rebuild.Clearance;
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        var chain = new PhaseList();
        ChainRebuild carried = rebuild with { Fixes = ApproachCommandHandler.CarryChainCrossings(rebuild.Fixes, ChainFixes(phases)) };
        AddRebuiltChain(chain, carried, approach, phases.AssignedRunway?.AirportId ?? approach.AirportCode);
        int end = ChainEnd(phases);
        phases.Phases.InsertRange(end, chain.Phases);
        approach.TransitionName = rebuild.Transition?.Name;
        aircraft.Targets.AssignedMagneticHeading = null;
        aircraft.Targets.PreferredTurnDirection = plan.Turn;
        if (phases.CurrentPhase is HoldingPatternPhase hold)
        {
            hold.RecordFixPassed(aircraft.Targets);
        }

        phases.SkipAheadTo(end, ctx);
        if (chain.Phases is [ProcedureTurnPhase, ..])
        {
            ApproachAltitudeHold.HoldUntilTurnFix(aircraft);
        }
        else
        {
            ApproachAltitudeHold.HoldPresentAltitude(aircraft);
        }
    }

    /// <summary>The fixes of the chain still ahead, in order: the fixes that carry the controller's crossings.</summary>
    private static List<ApproachFix> ChainFixes(PhaseList phases)
    {
        var fixes = new List<ApproachFix>();
        int end = ChainEnd(phases);
        for (int i = phases.CurrentIndex; i < end; i++)
        {
            if (phases.Phases[i] is ApproachNavigationPhase nav)
            {
                fixes.AddRange(nav.Fixes);
            }
        }

        return fixes;
    }

    /// <summary>The index of the first phase past the chain still ahead (the final approach, as a rule).</summary>
    private static int ChainEnd(PhaseList phases)
    {
        int end = phases.CurrentIndex;
        while ((end < phases.Phases.Count) && IsApproachChainPhase(phases.Phases[end]))
        {
            end++;
        }

        return end;
    }

    /// <summary>
    /// The rebuilt chain's phases, as a clearance via the transition builds them: with the transition's procedure turn, the
    /// fixes before the turn's fix, the turn, then the common legs from the inbound course; otherwise the fixes with the
    /// transition's hold-in-lieu at its fix unless the approach is straight-in.
    /// </summary>
    private static void AddRebuiltChain(PhaseList chain, ChainRebuild rebuild, ApproachClearance approach, string airportId)
    {
        CifpApproachProcedure procedure = rebuild.Procedure;
        if (TurnFor(rebuild, approach, airportId) is { } turn)
        {
            List<ApproachFix> lead = [.. rebuild.Fixes.TakeWhile(f => !f.Name.Equals(turn.FixName, StringComparison.OrdinalIgnoreCase))];
            ApproachCommandHandler.AddNavigationAndHold(chain, lead, null, null);
            chain.Add(turn);
            ApproachCommandHandler.AddNavigationAndHold(chain, ApproachCommandHandler.BuildApproachFixes(procedure), null, turn.InboundJoin);
            return;
        }

        CifpLeg? holdLeg = approach.StraightIn
            ? null
            : rebuild.Transition?.Legs.FirstOrDefault(l =>
                l.PathTerminator is CifpPathTerminator.HF or CifpPathTerminator.HM or CifpPathTerminator.HA
            );
        HoldingPatternPhase? hold =
            (holdLeg is null)
                ? null
                : ApproachCommandHandler.BuildHoldInLieuPhase(
                    holdLeg,
                    ApproachCommandHandler.HoldInLieuNavaid(procedure, holdLeg),
                    rebuild.Fixes,
                    airportId,
                    approach.FinalApproachCourse
                );
        ApproachCommandHandler.AddNavigationAndHold(chain, rebuild.Fixes, hold, null);
    }

    /// <summary>
    /// The procedure turn the rebuilt chain flies: the procedure's, when the transition carries its PI leg, is not a NoPT
    /// transition, the approach is not straight-in and the turn's fix is still ahead of the direct's fix.
    /// </summary>
    private static ProcedureTurnPhase? TurnFor(ChainRebuild rebuild, ApproachClearance approach, string airportId)
    {
        CifpApproachProcedure procedure = rebuild.Procedure;
        if (approach.StraightIn || (procedure.ProcedureTurnLeg is not { } piLeg) || (rebuild.Transition is not { IsNoPt: false } transition))
        {
            return null;
        }

        bool turnAhead =
            transition.Legs.Any(l => l.PathTerminator == CifpPathTerminator.PI)
            && rebuild.Fixes.Any(f => f.Name.Equals(piLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase));
        return turnAhead
            ? ApproachCommandHandler.BuildProcedureTurnPhase(
                piLeg,
                procedure,
                LeadTransitionOf(rebuild, piLeg, transition),
                airportId,
                approach.FinalApproachCourse
            )
            : null;
    }

    /// <summary>
    /// The transition whose published leg leads into the rebuilt chain's turn: only one whose chain has a fix before the turn's
    /// fix, so a lead navigation phase ends at that fix. With the turn phase first
    /// (<see cref="ProcedureTurnPhase.EntryAltitudeFt"/> 0) the altitude is held to the fix instead, and no transition's leg is
    /// flown to it.
    /// </summary>
    private static CifpTransition? LeadTransitionOf(ChainRebuild rebuild, CifpLeg piLeg, CifpTransition transition) =>
        ((rebuild.Fixes.Count > 0) && !rebuild.Fixes[0].Name.Equals(piLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase)) ? transition : null;

    /// <summary>The fixes not yet flown that the plan's direct passes over: those before its fix on the chain.</summary>
    private static int SkippedFixCount(PhaseList phases, KeepPlan plan)
    {
        int skipped = plan.FixIndex;
        for (int i = phases.CurrentIndex; i < plan.PhaseIndex; i++)
        {
            if (phases.Phases[i] is ApproachNavigationPhase nav)
            {
                skipped += nav.Fixes.Count;
            }
        }

        if (phases.CurrentPhase is ApproachNavigationPhase running)
        {
            skipped -= running.CurrentFixIndex;
        }

        return skipped;
    }
}
