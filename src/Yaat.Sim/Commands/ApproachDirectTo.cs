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
/// the final, a fix ahead on the final course keeps the approach as it is flown (7110.65 4-8-1.a.6). On a vector to
/// intercept the final approach course with the approach cleared, a fix of the procedure outside the final approach fix
/// is flown to and the chain rebuilt from it in place of the intercept; with no transition flown, the procedure's
/// hold-in-lieu or procedure turn is flown when the fix is its fix. A direct to several fixes is judged on the fixes the
/// controller typed: it keeps the approach when a direct to its last fix alone would and the typed fixes of the procedure
/// come in procedure order, none of them flown; the fixes before the last are flown first as a lead-in, with no hold at any
/// of them, then the approach from the last. A held altitude stands through a lead-in fix from which no published segment
/// is flown (AIM 5-4-6.h.1), and through every lead-in to a procedure turn flown first. A constrained DCTF is judged on its
/// fixes the same way, and its crossings and those of each CFIX in its block are written on the chain after the direct
/// (<see cref="ApproachDirectCrossings"/>); an enroute lead-in with a crossing, or one on another transition, then holds
/// the crossed altitude to the first approach fix (7110.65 4-8-1.b.2; AIM 5-4-7.f). Every other direct falls through to the
/// dispatcher's phase clear, as before.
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
    /// the final); with a <see cref="Rebuild"/>, the chain is rebuilt from the procedure instead. The fix is the last one
    /// typed; the <see cref="LeadIns"/> typed before it are flown first. On the missed approach, a
    /// <see cref="ReflyFromFixIndex"/> re-flies it from that index of the clearance's missed fixes instead.
    /// </summary>
    private sealed record KeepPlan(
        int PhaseIndex,
        int FixIndex,
        string FixName,
        TurnDirection? Turn,
        string Message,
        ChainRebuild? Rebuild,
        List<LeadInFix> LeadIns
    )
    {
        /// <summary>
        /// The index in the clearance's missed fixes from which the missed approach is re-flown, its phases built anew
        /// (<see cref="ReflyTheMissed"/>); past the last fix, only its hold. Null for any other plan.
        /// </summary>
        public int? ReflyFromFixIndex { get; init; }
    }

    /// <summary>A typed fix a direct flies before its last one, and whether a held altitude stands through it.</summary>
    private sealed record LeadInFix(ResolvedFix Fix, bool KeepsHold);

    /// <summary>
    /// A chain rebuilt from the procedure for a fix not on it: the clearance it flies on, the transition flown from the fix
    /// (null for the common legs), the approach fixes from the fix on, and whether it replaces an intercept (no transition
    /// flown).
    /// </summary>
    private sealed record ChainRebuild(
        ApproachClearance Clearance,
        CifpApproachProcedure Procedure,
        CifpTransition? Transition,
        List<ApproachFix> Fixes,
        bool FromIntercept
    );

    /// <summary>The fixes a direct-to command's controller typed, in order, and its turn direction.</summary>
    private sealed record DirectFixes(List<ResolvedFix> Typed, TurnDirection? Turn)
    {
        public ResolvedFix Last => Typed[^1];
    }

    /// <summary>
    /// Whether the phase chain must not be cleared for a block: it holds a direct the cleared approach keeps, and every other
    /// command in it that the current phase would clear for is one too, or a CFIX, which the direct carries as one of its
    /// crossings (<see cref="ApproachDirectCrossings"/>). Changes nothing: the keep itself is applied when the
    /// block's command applies (<see cref="TryKeep"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft the block is for.</param>
    /// <param name="commands">The block's commands.</param>
    /// <returns>True when the block keeps the approach.</returns>
    public static bool KeepsApproach(AircraftState aircraft, IReadOnlyList<ParsedCommand> commands)
    {
        if ((aircraft.Phases?.CurrentPhase is not { } phase) || !commands.Any(c => KeepsWithItsCrossings(c, commands, aircraft)))
        {
            return false;
        }

        return commands.All(c => KeepsWithItsCrossings(c, commands, aircraft) || !ClearsThePhase(c, phase));
    }

    /// <summary>
    /// Whether <paramref name="command"/> is a direct the approach keeps with the crossings of its block. On the final a
    /// direct to a fix ahead changes nothing and keeps its crossings, which are judged there
    /// (<see cref="ApproachFinalCrossings"/>). Off the final, a direct whose keep changes nothing (to a hold-in-lieu or
    /// procedure-turn fix while that hold or turn is flown) is not kept while it carries a crossing: it is left to the
    /// dispatcher's clear. The published missed-approach hold's fix while that hold is flown is kept with its crossings.
    /// </summary>
    private static bool KeepsWithItsCrossings(ParsedCommand command, IReadOnlyList<ParsedCommand> block, AircraftState aircraft) =>
        (FindKeep(command, aircraft) is { } plan)
        && !(
            ChangesNothing(plan)
            && (aircraft.Phases?.CurrentPhase is not FinalApproachPhase)
            && !IsTheMissedHoldsFix(aircraft, plan)
            && (ApproachDirectCrossings.CrossingsOf(command, block).Count > 0)
        );

    /// <summary>
    /// Whether the plan's fix is the fix of the published missed-approach hold being flown: a crossing there keeps the hold
    /// (AIM 4-4-10.a, a crossing is a provision of the clearance, not a new limit). A hold-in-lieu's fix is not this.
    /// </summary>
    private static bool IsTheMissedHoldsFix(AircraftState aircraft, KeepPlan plan) => IsAtTheMissedHold(aircraft.Phases, plan.FixName);

    /// <summary>Whether the published missed-approach hold is the running phase and <paramref name="fixName"/> is its fix.</summary>
    private static bool IsAtTheMissedHold(PhaseList? phases, string fixName) =>
        (phases?.CurrentPhase is HoldingPatternPhase { IsMissedApproachHold: true } hold)
        && hold.FixName.Equals(fixName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A crossing at the fix of the missed-approach hold being flown, which has no fix of its own to write it on (AIM 4-4-10.a).
    /// Judged against the hold fix's published restriction as a crossing on the missed navigation is
    /// (<see cref="ApproachDirectCrossings.Judge"/>), and its speed applied first as a SPD is: a refused one leaves no trace
    /// (AIM 4-4-7.c). Else the altitude flown in the hold is the altitude in force (<see cref="AltitudeInForceFt"/>) brought
    /// into the crossing's window; one that differs from an assigned altitude replaces it (AIM 4-4-10.e), one equal to it
    /// keeps it. It reads back as the plain crossing.
    /// </summary>
    private static void ApplyCrossingInTheMissedHold(
        AircraftState aircraft,
        ApproachDirectCrossings.Crossing crossing,
        ApproachDirectCrossings.Stamped stamped,
        DispatchContext ctx
    )
    {
        ApproachDirectCrossings.Judged judged = ApproachDirectCrossings.Judge(
            aircraft,
            crossing,
            PublishedAtTheHoldFix(aircraft, crossing.FixName),
            ctx
        );
        ApproachDirectCrossings.Refusal? refusal = judged.Unable ?? SpeedRefusal(aircraft, crossing, ctx);
        if ((refusal is not null) || (judged.Altitude is not { } altitude))
        {
            refusal ??= ApproachDirectCrossings.Refusal.Said($"unable crossing {crossing.FixName}");
            stamped.Unables.Add(new CrossingUnable(crossing.Source, refusal.Speech));
            stamped.Echoes.Add(refusal.Echo);
            return;
        }

        double target = HoldTargetFt(altitude, AltitudeInForceFt(aircraft));
        if ((aircraft.Targets.AssignedAltitude is { } assigned) && (assigned != target))
        {
            aircraft.Targets.AssignedAltitude = null;
        }

        aircraft.Targets.TargetAltitude = target;
        if (crossing.Source is CrossFixCommand cfix)
        {
            stamped.Echoes.Add(NavigationCommandHandler.CrossFixReadback(cfix));
        }
    }

    /// <summary>The published restriction at the missed hold's fix: the last missed fix of that name on the clearance.</summary>
    private static CifpAltitudeRestriction? PublishedAtTheHoldFix(AircraftState aircraft, string fixName) =>
        aircraft.Phases?.ActiveApproach?.MissedApproachFixes.LastOrDefault(f => f.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase))?.Altitude;

    /// <summary>
    /// Applies the crossing's speed as a SPD does (<see cref="FlightCommandHandler.ApplySpeed"/>), as the final's crossings do;
    /// the refusal when the speed is refused, else null (also with no speed).
    /// </summary>
    private static ApproachDirectCrossings.Refusal? SpeedRefusal(
        AircraftState aircraft,
        ApproachDirectCrossings.Crossing crossing,
        DispatchContext ctx
    ) =>
        ((crossing.SpeedKts is { } speed) && (FlightCommandHandler.ApplySpeed(new SpeedCommand(speed), aircraft, ctx) is { Success: false } refused))
            ? ApproachDirectCrossings.Refusal.Said(refused.Message ?? $"unable crossing {crossing.FixName}")
            : null;

    /// <summary>
    /// The altitude in force in the missed hold: the assigned one; else at or above the published missed-approach altitude the
    /// present one (<see cref="ApproachNavigationPhase.HoldAbovePublishedFt"/>); else the published one; else the present one
    /// to the nearest 100 ft when the procedure publishes none.
    /// </summary>
    private static double AltitudeInForceFt(AircraftState aircraft)
    {
        IReadOnlyList<ApproachFix> missed = aircraft.Phases?.ActiveApproach?.MissedApproachFixes ?? [];
        return aircraft.Targets.AssignedAltitude
            ?? ApproachNavigationPhase.HoldAbovePublishedFt(aircraft, missed)
            ?? ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(missed)
            ?? (Math.Round(aircraft.Altitude / 100.0, MidpointRounding.AwayFromZero) * 100);
    }

    /// <summary>
    /// <paramref name="inForceFt"/> brought into the crossing's window: an "at" its altitude; an at or above raised to its
    /// floor, an at or below lowered to its ceiling, a window clamped between both.
    /// </summary>
    private static double HoldTargetFt(CifpAltitudeRestriction crossing, double inForceFt) =>
        crossing.Type switch
        {
            CifpAltitudeRestrictionType.AtOrAbove => Math.Max(crossing.Altitude1Ft, inForceFt),
            CifpAltitudeRestrictionType.AtOrBelow => Math.Min(crossing.Altitude1Ft, inForceFt),
            CifpAltitudeRestrictionType.Between => Math.Clamp(inForceFt, crossing.Altitude2Ft ?? crossing.Altitude1Ft, crossing.Altitude1Ft),
            _ => crossing.Altitude1Ft,
        };

    private static bool ChangesNothing(KeepPlan plan) =>
        (plan.Rebuild is null) && (plan.FixIndex < 0) && (plan.LeadIns.Count == 0) && (plan.ReflyFromFixIndex is null);

    private static bool ClearsThePhase(ParsedCommand command, Phase phase) =>
        !ApproachDirectCrossings.IsCarriedCrossing(command)
        && CommandDispatcher.ReachesPhaseGate(command)
        && phase.CanAcceptCommand(CommandDescriber.ToCanonicalType(command)).ClearsThePhase;

    /// <summary>
    /// Applies <paramref name="command"/> as a direct that keeps the cleared approach, when it is one: the chain is re-pointed
    /// at the fix and the readback is the plain command's. The approach clearance, the runway, the landing clearance, the
    /// straight-in flag and the hold's circuits are left as they are. The block's crossings are then written on the chain
    /// (<see cref="ApproachDirectCrossings.Stamp"/>), or judged on the final approach course when the aircraft is on the final
    /// or inside the final approach fix (<see cref="ApproachFinalCrossings"/>): the message echoes each CFIX written or
    /// refused, and the result carries the unable of each crossing refused for the readback.
    /// </summary>
    /// <param name="command">The command being applied.</param>
    /// <param name="block">The commands of its block, the CFIX among them.</param>
    /// <param name="aircraft">The aircraft it applies to.</param>
    /// <param name="ctx">The dispatch's context.</param>
    /// <returns>The command's result when the approach was kept; null when the command is not such a direct.</returns>
    public static CommandResult? TryKeep(ParsedCommand command, IReadOnlyList<ParsedCommand> block, AircraftState aircraft, DispatchContext ctx)
    {
        if ((FindKeep(command, aircraft) is not { } found) || (aircraft.Phases is not { } phases))
        {
            return null;
        }

        if (IsFlyingTheMissed(phases))
        {
            return KeepOnMissed(aircraft, phases, found, ApproachDirectCrossings.CrossingsOf(command, block), ctx);
        }

        // Only this block's crossings carry a mark: an earlier block's crossing keeps its altitude but is no longer flown at a
        // lead-in in place of a held altitude.
        ApproachDirectCrossings.ClearMarksAhead(phases, null);
        List<ApproachDirectCrossings.Crossing> crossings = ApproachDirectCrossings.CrossingsOf(command, block);
        KeepPlan plan = WithCrossingHolds(found, phases, crossings.FindAll(c => ApproachDirectCrossings.IsAcceptedOffTheChain(aircraft, c, ctx)));
        var issue = new ApproachFinalCrossings.Issue(
            ChainBeforeOf(phases, crossings),
            ApproachFinalCrossings.IsInsideFaf(aircraft, ctx.GroundLayout)
        );
        LogKeep(aircraft, plan);
        if (plan.Rebuild is { } rebuild)
        {
            RebuildChain(aircraft, phases, plan, rebuild);
        }
        else if (plan.LeadIns.Count > 0)
        {
            RePointAfterLeadIns(aircraft, phases, plan);
        }
        else if (plan.FixIndex >= 0)
        {
            RePoint(aircraft, phases, plan);
        }

        int? maintained = ApproachDirectCrossings.MaintainedBefore(command, block);
        ApproachDirectCrossings.Stamped stamped = ApproachFinalCrossings.Write(aircraft, crossings, issue, ctx, maintained);
        return CommandDispatcher.Ok(string.Join(", ", [plan.Message, .. stamped.Echoes])) with { CrossingUnables = stamped.Unables };
    }

    /// <summary>
    /// Applies a direct kept on the missed approach (<see cref="ApplyOnMissed"/>): pointed at a fix ahead, the missed
    /// navigation skips the fixes before it with their restrictions and the rest and the hold stay; a fix already flown
    /// re-flies the missed approach from it (<see cref="ReflyTheMissed"/>); a direct to several fixes flies its lead-ins
    /// first. No altitude is held, as the missed approach climbs to its published altitude or the controller's (AIM
    /// 5-5-5.a.4, 4-4-10.g). In the missed hold, a direct to its own fix from the outbound side turns direct to it and
    /// re-enters the hold (<see cref="HoldingPatternPhase.ReenterFromPresentPosition"/>).
    /// The block's crossings are written on the missed fixes ahead (<see cref="ApproachDirectCrossings.Stamp"/>); one at the
    /// missed hold's own fix is flown in the hold (<see cref="ApplyCrossingInTheMissedHold"/>).
    /// </summary>
    private static CommandResult KeepOnMissed(
        AircraftState aircraft,
        PhaseList phases,
        KeepPlan plan,
        List<ApproachDirectCrossings.Crossing> crossings,
        DispatchContext ctx
    )
    {
        LogKeep(aircraft, plan);
        var before = new ApproachDirectCrossings.ChainBefore(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(MissedFixesAhead(phases), StringComparer.OrdinalIgnoreCase)
        );
        ApplyOnMissed(aircraft, phases, plan);

        // A crossing at the missed hold's own fix is flown in the hold; the rest are written on the missed fixes ahead.
        List<ApproachDirectCrossings.Crossing> inTheHold = crossings.FindAll(c => IsAtTheMissedHold(phases, c.FixName));
        ApproachDirectCrossings.Stamped stamped = ApproachDirectCrossings.Stamp(
            aircraft,
            crossings.FindAll(c => !inTheHold.Contains(c)),
            before,
            ctx,
            null
        );
        inTheHold.ForEach(c => ApplyCrossingInTheMissedHold(aircraft, c, stamped, ctx));
        return CommandDispatcher.Ok(string.Join(", ", [plan.Message, .. stamped.Echoes])) with { CrossingUnables = stamped.Unables };
    }

    /// <summary>
    /// Changes the missed approach as the plan says: re-flown from a fix (<see cref="ReflyTheMissed"/>), lead-ins flown before
    /// a fix ahead (<see cref="RePointAfterLeadIns"/>), or pointed at a fix ahead (<see cref="RePointOnMissed"/>), or in the
    /// missed hold, from the outbound side, the hold re-entered at its fix.
    /// </summary>
    private static void ApplyOnMissed(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        if (plan.ReflyFromFixIndex is { } from)
        {
            ReflyTheMissed(aircraft, phases, plan, from);
        }
        else if (plan.LeadIns.Count > 0)
        {
            RePointAfterLeadIns(aircraft, phases, plan);
        }
        else if (plan.FixIndex >= 0)
        {
            RePointOnMissed(aircraft, phases, plan);
        }
        else if ((phases.CurrentPhase is HoldingPatternPhase { IsMissedApproachHold: true } hold) && hold.IsOutboundForReentry(aircraft))
        {
            // The hold's own fix from the outbound side: turn direct to it and re-enter the hold (AIM 5-3-8.j.3).
            hold.ReenterFromPresentPosition(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty), plan.Turn);
        }
    }

    /// <summary>
    /// Re-flies the missed approach from the clearance's missed fix at <paramref name="fromFixIndex"/>: its phases from that
    /// fix are built anew (<see cref="ApproachCommandHandler.RebuildMissedApproachPhasesFrom"/>), go in after the
    /// missed approach being flown and become the running phase, as a rebuilt approach chain does
    /// (<see cref="RebuildChain"/>): the running phase is left Skipped and the missed phases between it and the new ones (the
    /// old hold) are removed (<see cref="PhaseList.SkipAheadTo"/>). A hold being flown first records its fix as passed.
    /// Fixes already passed are flown again with their published restrictions; a controller's crossing at a fix
    /// not yet passed is carried. No altitude is held: the missed approach climbs, or at or above its published altitude
    /// holds (<see cref="ApproachNavigationPhase.HoldAbovePublishedFt"/>), and an assigned altitude stands. The plan's lead-ins
    /// are flown first, as missed-approach navigation.
    /// </summary>
    private static void ReflyTheMissed(AircraftState aircraft, PhaseList phases, KeepPlan plan, int fromFixIndex)
    {
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        List<Phase> missed = CarryMissedCrossings(
            phases,
            ApproachCommandHandler.RebuildMissedApproachPhasesFrom(aircraft, fromFixIndex),
            fromFixIndex
        );
        missed.InsertRange(0, LeadInPhases(plan.LeadIns, false, MissedAheadFixes(phases), true));
        int end = MissedChainEnd(phases);
        phases.Phases.InsertRange(end, missed);
        aircraft.Targets.AssignedMagneticHeading = null;
        if (phases.CurrentPhase is HoldingPatternPhase hold)
        {
            hold.RecordFixPassed(aircraft);
        }

        phases.SkipAheadTo(end, ctx);

        // Set after the missed navigation ends, which clears the coded turn it set, and the re-flown one starts: the
        // controller's turn governs.
        aircraft.Targets.PreferredTurnDirection = plan.Turn;
    }

    /// <summary>
    /// The re-flown missed phases with each controller's crossing the missed navigation ahead holds at a fix not yet passed
    /// carried onto the same fix (<see cref="ApproachCommandHandler.CarryChainCrossings"/>), matched by its index in the
    /// clearance's missed fixes, not by name. As built when nothing is carried.
    /// </summary>
    private static List<Phase> CarryMissedCrossings(PhaseList phases, List<Phase> missed, int fromFixIndex)
    {
        if ((missed is not [ApproachNavigationPhase built, ..]) || (phases.ActiveApproach is not { } approach))
        {
            return missed;
        }

        IReadOnlyList<ApproachFix> published = approach.MissedApproachFixes;
        if (MissedFixesBehind(phases, published) is not { } behind)
        {
            return missed;
        }

        Dictionary<int, ApproachFix> ahead = MissedTailFixesAhead(phases, published);
        var fixes = new List<ApproachFix>(built.Fixes.Count);
        for (int i = 0; i < built.Fixes.Count; i++)
        {
            int at = fromFixIndex + i;
            fixes.Add(
                ((at >= behind) && ahead.TryGetValue(at, out ApproachFix? flownFix))
                    ? ApproachCommandHandler.CarryChainCrossings([built.Fixes[i]], [flownFix])[0]
                    : built.Fixes[i]
            );
        }

        missed[0] = new ApproachNavigationPhase { Fixes = fixes, IsMissedApproach = true };
        return missed;
    }

    /// <summary>
    /// The fixes of the missed navigation phases from the running one to the hold that are a tail of the clearance's missed
    /// fixes, keyed by their published index (<see cref="ApproachNavigationPhase.MissedTailOffset"/>).
    /// </summary>
    private static Dictionary<int, ApproachFix> MissedTailFixesAhead(PhaseList phases, IReadOnlyList<ApproachFix> published)
    {
        var byIndex = new Dictionary<int, ApproachFix>();
        for (int i = phases.CurrentIndex; (i < phases.Phases.Count) && IsMissedChainPhase(phases.Phases[i]); i++)
        {
            if ((phases.Phases[i] is ApproachNavigationPhase nav) && (ApproachNavigationPhase.MissedTailOffset(nav.Fixes, published) is { } offset))
            {
                for (int j = 0; j < nav.Fixes.Count; j++)
                {
                    byIndex.TryAdd(offset + j, nav.Fixes[j]);
                }
            }
        }

        return byIndex;
    }

    /// <summary>The index of the first phase past the missed approach being flown: its navigation and its hold.</summary>
    private static int MissedChainEnd(PhaseList phases)
    {
        int end = phases.CurrentIndex;
        while ((end < phases.Phases.Count) && IsMissedChainPhase(phases.Phases[end]))
        {
            end++;
        }

        return end;
    }

    /// <summary>
    /// How many of the clearance's missed fixes <paramref name="published"/> are behind the aircraft, by published index: on a
    /// missed navigation that flies their tail from <c>k</c>, every one before <c>k</c> plus its current fix; on a missed
    /// lead-in, every one before the tail it leads to; in the missed hold every one but the hold's own fix (the last of its
    /// name), and those after it. Null in any other phase, or on a lead-in that leads to no tail.
    /// </summary>
    private static int? MissedFixesBehind(PhaseList phases, IReadOnlyList<ApproachFix> published) =>
        phases.CurrentPhase switch
        {
            ApproachNavigationPhase { IsMissedApproach: true } nav => (ApproachNavigationPhase.MissedTailOffset(nav.Fixes, published) is { } offset)
                ? offset + nav.CurrentFixIndex
                : NextTailOffset(phases, published),
            HoldingPatternPhase { IsMissedApproachHold: true } hold => HoldFixIndex(published, hold.FixName) ?? published.Count,
            _ => null,
        };

    /// <summary>Where the first missed navigation after the running one that flies a tail of the published fixes starts.</summary>
    private static int? NextTailOffset(PhaseList phases, IReadOnlyList<ApproachFix> published)
    {
        for (
            int i = phases.CurrentIndex + 1;
            (i < phases.Phases.Count) && (phases.Phases[i] is ApproachNavigationPhase { IsMissedApproach: true } nav);
            i++
        )
        {
            if (ApproachNavigationPhase.MissedTailOffset(nav.Fixes, published) is { } offset)
            {
                return offset;
            }
        }

        return null;
    }

    /// <summary>The published index of the missed hold's fix: the last missed fix of its name; null when none is.</summary>
    private static int? HoldFixIndex(IReadOnlyList<ApproachFix> published, string holdFix)
    {
        for (int i = published.Count - 1; i >= 0; i--)
        {
            if (published[i].Name.Equals(holdFix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// The index in the clearance's missed fixes of <paramref name="fixName"/> already flown on the missed approach, judged by
    /// published index (<see cref="MissedFixesBehind"/>): the latest occurrence behind the aircraft when it is named twice;
    /// null when it is not behind.
    /// </summary>
    private static int? FindFlownOnMissed(PhaseList phases, string fixName)
    {
        if ((phases.ActiveApproach is not { } approach) || (MissedFixesBehind(phases, approach.MissedApproachFixes) is not { } behind))
        {
            return null;
        }

        IReadOnlyList<ApproachFix> published = approach.MissedApproachFixes;
        for (int i = Math.Min(behind, published.Count) - 1; i >= 0; i--)
        {
            if (published[i].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// The missed navigation's fixes still ahead, before a direct re-points it: a crossing at one the direct skips is unable
    /// as dropped from the route. From the go-around climb, the queued navigation's fixes from its start.
    /// </summary>
    private static IEnumerable<string> MissedFixesAhead(PhaseList phases) => MissedAheadFixes(phases).Select(f => f.Name);

    /// <summary>
    /// The missed navigation's fixes still ahead, with their restrictions, published or the controller's: the ones a missed
    /// lead-in fix carries (<see cref="LeadInPhases"/>).
    /// </summary>
    private static List<ApproachFix> MissedAheadFixes(PhaseList phases)
    {
        int index = (phases.CurrentPhase is GoAroundPhase) ? phases.CurrentIndex + 1 : phases.CurrentIndex;
        return (phases.Phases[index] is ApproachNavigationPhase nav)
            ? [.. nav.Fixes.Skip((index == phases.CurrentIndex) ? nav.CurrentFixIndex : 0)]
            : [];
    }

    /// <summary>
    /// Points the missed navigation at the plan's fix (<see cref="ApproachNavigationPhase.RejoinAt"/>), so the hold after it
    /// stays in the list; from the go-around climb the queued missed navigation becomes the running phase first.
    /// </summary>
    private static void RePointOnMissed(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Targets.AssignedMagneticHeading = null;
        if (plan.PhaseIndex > phases.CurrentIndex)
        {
            phases.SkipAheadTo(plan.PhaseIndex, ctx);
        }

        ApproachNavigationPhase nav =
            (ApproachNavigationPhase?)phases.CurrentPhase ?? throw new InvalidOperationException("no missed navigation to re-point");
        nav.RejoinAt(plan.FixIndex, ctx);

        // Set after the missed navigation starts, whose first leg would turn the coded way: the controller's turn governs.
        aircraft.Targets.PreferredTurnDirection = plan.Turn;
    }

    /// <summary>The chain before the direct, for the crossings' unables: their fixes flown on it, and the fixes ahead on it.</summary>
    private static ApproachDirectCrossings.ChainBefore ChainBeforeOf(PhaseList phases, List<ApproachDirectCrossings.Crossing> crossings) =>
        new(
            new HashSet<string>(crossings.Select(c => c.FixName).Where(n => WasFlownOnChain(phases, n)), StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(FixesAhead(phases).Select(f => f.Name), StringComparer.OrdinalIgnoreCase)
        );

    /// <summary>
    /// The plan with each lead-in that carries a crossing and is not on the chain ahead (an enroute fix, or one of another
    /// transition) keeping a held altitude: the crossing is flown, then the altitude crossed at is held to the first approach
    /// fix (7110.65 4-8-1.b.2; AIM 5-4-7.f). <paramref name="crossings"/> are the accepted ones only
    /// (<see cref="ApproachDirectCrossings.IsAcceptedOffTheChain"/>): a refused crossing leaves the lead-in as it was.
    /// </summary>
    private static KeepPlan WithCrossingHolds(KeepPlan plan, PhaseList phases, List<ApproachDirectCrossings.Crossing> crossings)
    {
        if ((plan.LeadIns.Count == 0) || (crossings.Count == 0))
        {
            return plan;
        }

        List<ApproachFix> ahead = FixesAhead(phases);
        return plan with { LeadIns = [.. plan.LeadIns.Select(l => HoldsForCrossing(l, ahead, crossings) ? l with { KeepsHold = true } : l)] };
    }

    private static bool HoldsForCrossing(LeadInFix leadIn, List<ApproachFix> ahead, List<ApproachDirectCrossings.Crossing> crossings) =>
        crossings.Exists(c => c.FixName.Equals(leadIn.Fix.Name, StringComparison.OrdinalIgnoreCase))
        && !ahead.Exists(f => f.Name.Equals(leadIn.Fix.Name, StringComparison.OrdinalIgnoreCase));

    private static void LogKeep(AircraftState aircraft, KeepPlan plan)
    {
        if (!Log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (plan.Rebuild is { } rebuild)
        {
            Log.ApproachDirectToDirectLeadInKeepsThe(
                aircraft.Callsign,
                plan.FixName,
                plan.LeadIns.Count,
                aircraft.Phases?.CurrentPhase?.Name,
                rebuild.Transition?.Name ?? "(common)"
            );
            return;
        }

        Log.ApproachDirectToDirectLeadInKeepsThe2(
            aircraft.Callsign,
            plan.FixName,
            plan.LeadIns.Count,
            plan.PhaseIndex,
            plan.FixIndex,
            plan.ReflyFromFixIndex
        );
    }

    private static KeepPlan? FindKeep(ParsedCommand command, AircraftState aircraft)
    {
        if ((ReadDirect(command) is not { } direct) || (aircraft.Phases is not { ActiveApproach: { } approach } phases))
        {
            return null;
        }

        if ((phases.HeldPhase is not null) || (phases.CurrentPhase is not { } current))
        {
            return null;
        }

        if (IsFlyingTheMissed(phases))
        {
            return PlanOnMissed(phases, direct, approach);
        }

        return (LeadInsOf(aircraft, phases, direct.Typed, approach) is { } leadIns)
            ? WithLeadIns(PlanTo(aircraft, phases, current, approach, direct), leadIns)
            : null;
    }

    /// <summary>
    /// Whether the aircraft flies the published missed approach: its navigation or its hold is the running phase, or the
    /// go-around climb is, with the missed approach queued behind it (the missed approach is commenced, AIM 5-5-5.a).
    /// </summary>
    internal static bool IsFlyingTheMissed(PhaseList? phases) =>
        (phases?.CurrentPhase is { } current)
        && (
            IsMissedChainPhase(current)
            || (
                (current is GoAroundPhase)
                && (phases.CurrentIndex + 1 < phases.Phases.Count)
                && IsMissedChainPhase(phases.Phases[phases.CurrentIndex + 1])
            )
        );

    /// <summary>The published missed approach's navigation or its hold.</summary>
    internal static bool IsMissedChainPhase(Phase phase) =>
        phase is ApproachNavigationPhase { IsMissedApproach: true } or HoldingPatternPhase { IsMissedApproachHold: true };

    /// <summary>
    /// The plan for a direct while flying the missed approach: a direct to one fix of it still ahead keeps the rest of it and
    /// its published hold (7110.65 4-8-9.a); its hold's own fix while in the hold keeps the hold (no fix index), re-entered
    /// from the outbound side (<see cref="KeepOnMissed"/>); a fix of it already flown re-flies it from that fix
    /// (<see cref="KeepPlan.ReflyFromFixIndex"/>). A direct to several fixes is judged on its last fix the same way, its
    /// earlier fixes flown first as lead-ins (<see cref="WithMissedLeadIns"/>). Null, so the direct cancels the approach as
    /// before, for a last fix off the missed approach, or for a direct to several fixes that
    /// <see cref="WithMissedLeadIns"/> refuses.
    /// </summary>
    private static KeepPlan? PlanOnMissed(PhaseList phases, DirectFixes direct, ApproachClearance approach)
    {
        KeepPlan? plan = PlanToOnMissed(phases, direct);
        return ((plan is null) || (direct.Typed.Count == 1)) ? plan : WithMissedLeadIns(phases, plan, direct.Typed, approach);
    }

    /// <summary>
    /// The plan for a direct to the last typed fix on the missed approach: pointed at it ahead, or re-flown from it when it
    /// was flown; null when it is neither.
    /// </summary>
    private static KeepPlan? PlanToOnMissed(PhaseList phases, DirectFixes direct)
    {
        string name = direct.Last.Name;
        if (FindOnMissed(phases, name) is { } at)
        {
            return new KeepPlan(at.PhaseIndex, at.FixIndex, name, direct.Turn, ReadbackOf(direct), null, []);
        }

        return (FindFlownOnMissed(phases, name) is { } from)
            ? new KeepPlan(phases.CurrentIndex, -1, name, direct.Turn, ReadbackOf(direct), null, []) { ReflyFromFixIndex = from }
            : null;
    }

    /// <summary>
    /// The missed plan with the direct's earlier typed fixes flown first as lead-ins of the missed approach, with no altitude
    /// held (the missed approach climbs; AIM 5-4-21.g); a fix off the missed approach is allowed among them, as on the
    /// approach. In the missed hold with its own fix last, the missed approach is re-flown from the hold's fix after the
    /// lead-ins (the fix, then the hold anew), so a crossing there has a fix to sit on. Typed missed fixes that are
    /// consecutive and in published order, the first already flown, re-fly from that first one
    /// (<see cref="ReflyFromFirstTyped"/>). Null, so the direct cancels the approach, when the last fix is off the missed
    /// fixes, the typed missed fixes are out of their order, or another lead-in missed fix was already flown
    /// (<see cref="WasFlownOnMissed"/>).
    /// </summary>
    private static KeepPlan? WithMissedLeadIns(PhaseList phases, KeepPlan plan, List<ResolvedFix> typed, ApproachClearance approach)
    {
        if (ReflyFromFirstTyped(phases, plan, typed, approach) is { } refly)
        {
            return refly;
        }

        List<ApproachFix> route = [.. approach.MissedApproachFixes];
        var onMissed = new HashSet<string>(route.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        List<string> missedFixes = [.. typed.Select(f => f.Name).Where(onMissed.Contains)];
        bool refused =
            !onMissed.Contains(typed[^1].Name)
            || !InOrder(route, missedFixes)
            || missedFixes.Take(missedFixes.Count - 1).Any(n => WasFlownOnMissed(phases, n));
        if (refused)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ApproachDirectToDirectCancelsTheMissedApproach(string.Join(" ", typed.Select(f => f.Name)));
            }

            return null;
        }

        List<LeadInFix> leadIns = [.. typed.Take(typed.Count - 1).Select(f => new LeadInFix(f, false))];
        bool inTheHold = (plan.FixIndex < 0) && (plan.ReflyFromFixIndex is null);
        return inTheHold
            ? plan with
            {
                LeadIns = leadIns,
                ReflyFromFixIndex = HoldFixIndex(approach.MissedApproachFixes, plan.FixName) ?? approach.MissedApproachFixes.Count,
            }
            : plan with
            {
                LeadIns = leadIns,
            };
    }

    /// <summary>
    /// The re-fly for a direct whose typed missed fixes run consecutively in published order to its last fix, the first of
    /// them already flown (<see cref="WasFlownOnMissed"/>): the missed approach re-flown from that first one, the typed fixes
    /// before it flown first as lead-ins. Null for any other direct.
    /// </summary>
    private static KeepPlan? ReflyFromFirstTyped(PhaseList phases, KeepPlan plan, List<ResolvedFix> typed, ApproachClearance approach)
    {
        IReadOnlyList<ApproachFix> published = approach.MissedApproachFixes;
        int first = typed.FindIndex(f => published.Any(p => p.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)));
        if ((first < 0) || !WasFlownOnMissed(phases, typed[first].Name) || (FindFlownOnMissed(phases, typed[first].Name) is not { } from))
        {
            return null;
        }

        for (int i = first + 1; i < typed.Count; i++)
        {
            int at = from + i - first;
            if ((at >= published.Count) || !published[at].Name.Equals(typed[i].Name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return plan with
        {
            PhaseIndex = phases.CurrentIndex,
            FixIndex = -1,
            LeadIns = [.. typed.Take(first).Select(f => new LeadInFix(f, false))],
            ReflyFromFixIndex = from,
        };
    }

    /// <summary>
    /// The missed equivalent of <see cref="WasFlownOnChain"/>: the fix was flown on the missed approach
    /// (<see cref="FindFlownOnMissed"/>) and is not ahead on it again.
    /// </summary>
    private static bool WasFlownOnMissed(PhaseList phases, string fixName) =>
        (FindOnMissed(phases, fixName) is null) && (FindFlownOnMissed(phases, fixName) is not null);

    /// <summary>
    /// The fix on the missed approach still ahead: in its navigation at or past the current fix, or the hold's fix while the
    /// hold is flown (negative fix index). From the go-around climb the queued missed approach is searched from its start.
    /// </summary>
    private static (int PhaseIndex, int FixIndex)? FindOnMissed(PhaseList phases, string fixName)
    {
        int start = (phases.CurrentPhase is GoAroundPhase) ? phases.CurrentIndex + 1 : phases.CurrentIndex;
        for (int i = start; (i < phases.Phases.Count) && IsMissedChainPhase(phases.Phases[i]); i++)
        {
            if (MatchInPhase(phases.Phases[i], i == phases.CurrentIndex, fixName) is { } index)
            {
                return (i, index);
            }
        }

        return null;
    }

    private static string ReadbackOf(DirectFixes direct) =>
        FlightCommandHandler.DirectToReadback(
            string.Join(" ", direct.Typed.Select(f => PhraseologyVerbalizer.FixDisplayTextUpper(f.Name))),
            direct.Turn,
            routeRejoined: false
        );

    /// <summary>The plan for a direct to the last typed fix, as a direct to that fix alone is kept; null when it cancels.</summary>
    private static KeepPlan? PlanTo(AircraftState aircraft, PhaseList phases, Phase current, ApproachClearance approach, DirectFixes direct)
    {
        string name = direct.Last.Name;
        (int PhaseIndex, int FixIndex)? at = (current is FinalApproachPhase) ? AheadOnFinal(aircraft, approach, name) : FindOnChain(phases, name);
        string message = ReadbackOf(direct);
        if (at is { } found)
        {
            return new KeepPlan(found.PhaseIndex, found.FixIndex, name, direct.Turn, message, null, []);
        }

        return (FindRebuild(phases, current, approach, name) is { } rebuild)
            ? new KeepPlan(phases.CurrentIndex, 0, name, direct.Turn, message, rebuild, [])
            : null;
    }

    /// <summary>
    /// The plan with the direct's lead-in fixes. A lead-in cannot come before a hold or a procedure turn being flown at the
    /// last fix, nor before a fix ahead on the final: such a direct cancels the approach.
    /// </summary>
    private static KeepPlan? WithLeadIns(KeepPlan? plan, List<LeadInFix> leadIns)
    {
        if ((plan is null) || (leadIns.Count == 0))
        {
            return plan;
        }

        return ((plan.Rebuild is null) && (plan.FixIndex < 0)) ? null : plan with { LeadIns = leadIns };
    }

    /// <summary>The one fix a direct names when the controller typed one; null for any other command or several fixes.</summary>
    internal static string? SingleTypedFix(ParsedCommand command) => (ReadDirect(command) is { Typed.Count: 1 } direct) ? direct.Last.Name : null;

    /// <summary>The direct-to commands: the ones this class reads, and the ones the dispatcher's fire-time gate recognises.</summary>
    internal static bool IsDirectTo(ParsedCommand command) =>
        command is DirectToCommand or ForceDirectToCommand or TurnLeftDirectToCommand or TurnRightDirectToCommand or ConstrainedForceDirectToCommand;

    /// <summary>
    /// The fixes the controller typed, as the parser counted them before the filed route's remainder; a constrained DCTF's
    /// fixes are all typed.
    /// </summary>
    private static DirectFixes? ReadDirect(ParsedCommand command)
    {
        return command switch
        {
            DirectToCommand d => Typed(d.Fixes, d.TypedFixCount, null),
            ForceDirectToCommand f => Typed(f.Fixes, f.TypedFixCount, null),
            TurnLeftDirectToCommand l => Typed(l.Fixes, l.TypedFixCount, TurnDirection.Left),
            TurnRightDirectToCommand r => Typed(r.Fixes, r.TypedFixCount, TurnDirection.Right),
            ConstrainedForceDirectToCommand c => Typed(c.Fixes, c.Fixes.Count, null),
            _ => null,
        };
    }

    private static DirectFixes? Typed(List<ResolvedFix> fixes, int count, TurnDirection? turn) =>
        ((count > 0) && (count <= fixes.Count)) ? new DirectFixes(fixes.GetRange(0, count), turn) : null;

    /// <summary>
    /// The typed fixes before the last, each marked to keep a held altitude or not (<see cref="KeepsHoldFrom"/>); empty for a
    /// direct to one fix. Null when the direct cancels the approach (<see cref="LeadInRefusal"/>).
    /// </summary>
    private static List<LeadInFix>? LeadInsOf(AircraftState aircraft, PhaseList phases, List<ResolvedFix> typed, ApproachClearance approach)
    {
        if (typed.Count == 1)
        {
            return [];
        }

        List<List<ApproachFix>>? routes = RoutesOf(approach);
        string? refusal = (routes is null) ? "the procedure was not found" : LeadInRefusal(phases, typed, routes);
        if (refusal is not null)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ApproachDirectToDirectCancelsTheApproach(aircraft.Callsign, string.Join(" ", typed.Select(f => f.Name)), refusal);
            }

            return null;
        }

        return [.. typed.Take(typed.Count - 1).Select((f, i) => new LeadInFix(f, KeepsHoldFrom(routes!, f.Name, typed[i + 1].Name)))];
    }

    /// <summary>
    /// The procedure's routes: the common legs, and each transition with the common legs it flies on to. Null when the
    /// procedure is not found; a clearance can carry none (an approach nav data does not have), so it is looked up again.
    /// </summary>
    private static List<List<ApproachFix>>? RoutesOf(ApproachClearance approach)
    {
        CifpApproachProcedure? procedure = approach.Procedure ?? NavigationDatabase.Instance.GetApproach(approach.AirportCode, approach.ApproachId);
        return (procedure is null) ? null : [FixesOf(procedure, null), .. procedure.Transitions.Values.Select(t => FixesOf(procedure, t))];
    }

    /// <summary>
    /// Why a direct to several fixes cancels the approach, or null when it does not on its typed fixes: its last fix is not a
    /// fix of the procedure, the typed fixes of the procedure are not in procedure order (on one route, each after the one
    /// before), or a lead-in fix of the procedure was flown, as a direct to a flown fix alone cancels.
    /// </summary>
    private static string? LeadInRefusal(PhaseList phases, List<ResolvedFix> typed, List<List<ApproachFix>> routes)
    {
        var onProcedure = new HashSet<string>(routes.SelectMany(r => r.Select(f => f.Name)), StringComparer.OrdinalIgnoreCase);
        if (!onProcedure.Contains(typed[^1].Name))
        {
            return "its last fix is not on the procedure";
        }

        List<string> procedureFixes = [.. typed.Select(f => f.Name).Where(onProcedure.Contains)];
        if (!routes.Any(r => InOrder(r, procedureFixes)))
        {
            return "the fixes of the procedure are out of order";
        }

        return procedureFixes.Take(procedureFixes.Count - 1).Any(n => WasFlownOnChain(phases, n)) ? "a lead-in fix of the procedure was flown" : null;
    }

    /// <summary>
    /// Whether a lead-in fix keeps a held altitude: unless it is a fix of the procedure and the next typed fix follows it on
    /// one of its routes with every fix between on the published path (<see cref="ApproachOnPath.OnPublishedPath"/>), the leg
    /// from it is no published segment (AIM 5-4-6.h.1).
    /// </summary>
    private static bool KeepsHoldFrom(List<List<ApproachFix>> routes, string fixName, string nextName) =>
        !routes.Any(r => FollowsOnPath(r, fixName, nextName));

    private static bool FollowsOnPath(List<ApproachFix> route, string fixName, string nextName)
    {
        int at = IndexOfFix(route, fixName, 0);
        int next = (at >= 0) ? IndexOfFix(route, nextName, at + 1) : -1;
        return (next > at) && ApproachOnPath.OnPublishedPath(PositionOf(route[at]), Between(route, at, next), PositionOf(route[next]));
    }

    private static List<LatLon> Between(List<ApproachFix> route, int from, int to) =>
        [.. route.Skip(from + 1).Take(to - from - 1).Select(PositionOf)];

    private static LatLon PositionOf(ApproachFix fix) => new(fix.Latitude, fix.Longitude);

    private static bool InOrder(List<ApproachFix> route, List<string> fixNames)
    {
        int at = -1;
        foreach (string name in fixNames)
        {
            at = IndexOfFix(route, name, at + 1);
            if (at < 0)
            {
                return false;
            }
        }

        return true;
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
    internal static bool IsApproachChainPhase(Phase phase) =>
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
    /// procedure is null, and the direct cancels the approach as before. A clearance that carries none is looked up again.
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
    /// Flies the plan's lead-in fixes, then the chain from its fix: the lead-in and the rest of the navigation phase from the
    /// fix go in after that phase, which is left behind with the phases before it, and the lead-in becomes the running phase.
    /// Unless the first lead-in is the running chain phase's current fix, the direct leaves the published route, so the
    /// assigned altitude, else the present one, is held from the direct
    /// (<see cref="ApproachAltitudeHold.HoldAssignedOrPresentAltitude"/>); a lead-in fix that flies no published segment does
    /// not release it. A current fix on a lead-in that keeps a held altitude is off the published route too, so it holds the
    /// altitude as well (AIM 5-4-7.f). From the current fix nothing is skipped before the first lead-in. On the missed
    /// approach the lead-in and the rest are missed-approach navigation and no altitude is held: the missed approach climbs. The
    /// rest's first fix is flown to directly, never by a VI or CI leg into it.
    /// </summary>
    private static void RePointAfterLeadIns(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        var target = (ApproachNavigationPhase)phases.Phases[plan.PhaseIndex];
        bool missed = target.IsMissedApproach;
        bool offTheRoute =
            !missed
            && (!IsCurrentFix(phases, plan.LeadIns[0].Fix.Name) || (phases.CurrentPhase is ApproachNavigationPhase { KeepsAltitudeHold: true }));
        List<ApproachFix> restFixes = [.. target.Fixes.Skip(plan.FixIndex)];
        if (restFixes is [{ } first, ..])
        {
            restFixes[0] = first.FlownDirect();
        }

        var rest = new ApproachNavigationPhase
        {
            Fixes = restFixes,
            KeepsAltitudeHold = target.KeepsAltitudeHold,
            IsMissedApproach = missed,
        };
        List<ApproachFix> ahead = missed ? MissedAheadFixes(phases) : FixesAhead(phases);
        phases.Phases.InsertRange(plan.PhaseIndex + 1, [.. LeadInPhases(plan.LeadIns, false, ahead, missed), rest]);
        aircraft.Targets.AssignedMagneticHeading = null;
        if (phases.CurrentPhase is HoldingPatternPhase hold)
        {
            hold.RecordFixPassed(aircraft);
        }

        phases.SkipAheadTo(plan.PhaseIndex + 1, ctx);

        // Set after the phase left behind ends, which clears a coded turn it set: the controller's turn governs.
        aircraft.Targets.PreferredTurnDirection = plan.Turn;
        if (offTheRoute)
        {
            ApproachAltitudeHold.HoldAssignedOrPresentAltitude(aircraft);
        }
    }

    private static bool IsCurrentFix(PhaseList phases, string fixName) =>
        (phases.CurrentPhase is ApproachNavigationPhase nav)
        && (nav.CurrentFixIndex < nav.Fixes.Count)
        && nav.Fixes[nav.CurrentFixIndex].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The lead-in's navigation phases, one per run of fixes that keep a held altitude or not
    /// (<see cref="ApproachNavigationPhase.KeepsAltitudeHold"/>); every one keeps it when <paramref name="allKeep"/>, a lead-in
    /// to a procedure turn flown first, whose fix releases it. A fix that is on the chain ahead (<paramref name="ahead"/>)
    /// carries the chain's altitude and speed restriction there, published or the controller's; any other carries none. On the
    /// missed approach (<paramref name="missed"/>) each is missed-approach navigation.
    /// </summary>
    private static List<Phase> LeadInPhases(List<LeadInFix> leadIns, bool allKeep, List<ApproachFix> ahead, bool missed)
    {
        var phases = new List<Phase>();
        int i = 0;
        while (i < leadIns.Count)
        {
            bool keeps = allKeep || leadIns[i].KeepsHold;
            var fixes = new List<ApproachFix>();
            for (; (i < leadIns.Count) && ((allKeep || leadIns[i].KeepsHold) == keeps); i++)
            {
                ResolvedFix fix = leadIns[i].Fix;
                ApproachFix? onChain = ahead.Find(f => f.Name.Equals(fix.Name, StringComparison.OrdinalIgnoreCase));
                fixes.Add(
                    new ApproachFix(fix.Name, fix.Lat, fix.Lon, onChain?.Altitude, onChain?.SpeedKts)
                    {
                        CrossingTransmissionId = onChain?.CrossingTransmissionId,
                        HoldAfterAltitudeFt = onChain?.HoldAfterAltitudeFt,
                        SpeedTransmissionId = onChain?.SpeedTransmissionId,
                    }
                );
            }

            phases.Add(
                new ApproachNavigationPhase
                {
                    Fixes = fixes,
                    KeepsAltitudeHold = keeps,
                    IsMissedApproach = missed,
                }
            );
        }

        return phases;
    }

    /// <summary>
    /// Points the chain at the plan's fix. A navigation phase after the running one becomes the running phase
    /// (<see cref="PhaseList.SkipAheadTo"/>; a hold being flown first records its fix as passed, as any block that ends it
    /// does). A direct that skips a fix not yet flown off the published path (<see cref="ApproachOnPath.OnPublishedPath"/>)
    /// holds the assigned altitude, else the present one, until its fix
    /// (<see cref="ApproachAltitudeHold.HoldAssignedOrPresentAltitude"/>); one on it descends by the published altitudes.
    /// </summary>
    private static void RePoint(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        bool holdsAltitude = SkipsOffPath(aircraft, phases, plan);
        aircraft.Targets.AssignedMagneticHeading = null;
        aircraft.Targets.PreferredTurnDirection = plan.Turn;

        if (plan.PhaseIndex > phases.CurrentIndex)
        {
            if (phases.CurrentPhase is HoldingPatternPhase hold)
            {
                hold.RecordFixPassed(aircraft);
            }

            phases.SkipAheadTo(plan.PhaseIndex, ctx);
        }

        ((ApproachNavigationPhase)phases.CurrentPhase!).RejoinAt(plan.FixIndex, ctx);
        if (holdsAltitude)
        {
            ApproachAltitudeHold.HoldAssignedOrPresentAltitude(aircraft);
        }
    }

    /// <summary>
    /// A fix of the cleared procedure that is neither ahead on the chain nor flown: one on another transition, or one the
    /// join trimmed off; or, on a vector to intercept the final approach course, any fix of the procedure outside the final
    /// approach fix. Looked for in the transitions <see cref="CandidateTransitions"/> orders. Null on the final, on an
    /// intercept that is not an approach clearance (a lateral intercept, a visual join) or when the fix is not on the
    /// procedure. A clearance that carries none is looked up again.
    /// </summary>
    private static ChainRebuild? FindRebuild(PhaseList phases, Phase current, ApproachClearance approach, string fixName)
    {
        if (!IsRebuiltFrom(current, approach) || WasFlownOnChain(phases, fixName))
        {
            return null;
        }

        CifpApproachProcedure? procedure = approach.Procedure ?? NavigationDatabase.Instance.GetApproach(approach.AirportCode, approach.ApproachId);
        return (procedure is null) ? null : RebuildAt(procedure, approach, fixName, current is InterceptCoursePhase);
    }

    /// <summary>
    /// Whether a chain can be rebuilt from the running phase: one of the approach chain, or the intercept of a cleared
    /// approach (PTAC or a CAPP on a vector), never a lateral intercept (JFAC, JLOC) or a visual join.
    /// </summary>
    private static bool IsRebuiltFrom(Phase current, ApproachClearance approach) =>
        IsApproachChainPhase(current) || ((current is InterceptCoursePhase { VisualJoin: false }) && !approach.LateralInterceptOnly);

    /// <summary>
    /// The rebuild from the first candidate transition that holds the fix. From an intercept no transition has been flown,
    /// whichever the clearance named, and a fix inside the final approach fix is not flown to, nor any fix of a procedure
    /// that codes no final approach fix: the direct cancels the approach.
    /// </summary>
    private static ChainRebuild? RebuildAt(CifpApproachProcedure procedure, ApproachClearance approach, string fixName, bool fromIntercept)
    {
        string? flown = fromIntercept ? null : approach.TransitionName;
        foreach (CifpTransition? transition in CandidateTransitions(procedure, flown, fixName))
        {
            List<ApproachFix> fixes = FixesOf(procedure, transition);
            int index = IndexOfFix(fixes, fixName, 0);
            if (index < 0)
            {
                continue;
            }

            return (fromIntercept && IsInsideFaf(fixes, index))
                ? null
                : new ChainRebuild(approach, procedure, transition, fixes.GetRange(index, fixes.Count - index), fromIntercept);
        }

        return null;
    }

    /// <summary>
    /// Whether the fix at <paramref name="index"/> lies past the final approach fix. A list with no fix coded as the final
    /// approach fix cannot tell, which counts as inside.
    /// </summary>
    internal static bool IsInsideFaf(List<ApproachFix> fixes, int index)
    {
        int faf = fixes.FindIndex(f => f.Role == CifpFixRole.FAF);
        return (faf < 0) || (index > faf);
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
    /// being flown first records its fix as passed. The direct leaves the published route until its fix, so the assigned
    /// altitude, else the present one, is held until then
    /// (<see cref="ApproachAltitudeHold.HoldAssignedOrPresentAltitude"/>): a rebuilt chain that starts with the procedure turn
    /// holds it to the turn's fix, which releases it.
    /// </summary>
    private static void RebuildChain(AircraftState aircraft, PhaseList phases, KeepPlan plan, ChainRebuild rebuild)
    {
        ApproachClearance approach = rebuild.Clearance;
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        var chain = new PhaseList();
        ChainRebuild carried = rebuild with { Fixes = ApproachCommandHandler.CarryChainCrossings(rebuild.Fixes, ChainFixes(phases)) };
        AddRebuiltChain(chain, carried, approach, phases.AssignedRunway?.AirportId ?? approach.AirportCode);
        bool turnFirst = chain.Phases is [ProcedureTurnPhase, ..];
        chain.Phases.InsertRange(0, LeadInPhases(plan.LeadIns, turnFirst, FixesAhead(phases), false));
        int end = ChainEnd(phases);
        phases.Phases.InsertRange(end, chain.Phases);
        approach.TransitionName = rebuild.Transition?.Name;
        aircraft.Targets.AssignedMagneticHeading = null;
        aircraft.Targets.PreferredTurnDirection = plan.Turn;
        if (phases.CurrentPhase is HoldingPatternPhase hold)
        {
            hold.RecordFixPassed(aircraft);
        }

        phases.SkipAheadTo(end, ctx);
        ApproachAltitudeHold.HoldAssignedOrPresentAltitude(aircraft);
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

    /// <summary>The fixes of the chain still ahead, from the running phase's current fix on.</summary>
    private static List<ApproachFix> FixesAhead(PhaseList phases) =>
        [.. ChainFixes(phases).Skip((phases.CurrentPhase is ApproachNavigationPhase nav) ? nav.CurrentFixIndex : 0)];

    /// <summary>
    /// The index of the first phase past the chain still ahead (the final approach, as a rule). A running intercept is part of
    /// it: the rebuilt chain goes in after it and replaces it.
    /// </summary>
    private static int ChainEnd(PhaseList phases)
    {
        int end = (phases.CurrentPhase is InterceptCoursePhase) ? phases.CurrentIndex + 1 : phases.CurrentIndex;
        while ((end < phases.Phases.Count) && IsApproachChainPhase(phases.Phases[end]))
        {
            end++;
        }

        return end;
    }

    /// <summary>
    /// The rebuilt chain's phases, as a clearance via the transition builds them: with the transition's procedure turn, the
    /// fixes before the turn's fix, the turn, then the common legs from the inbound course; otherwise the fixes with the
    /// transition's hold-in-lieu at its fix unless the approach is straight-in. Replacing an intercept with no transition,
    /// the procedure's hold-in-lieu or procedure turn is flown when the direct's fix is its fix.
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

        CifpLeg? holdLeg = approach.StraightIn ? null : HoldLegFor(rebuild);
        HoldingPatternPhase? hold =
            (holdLeg is null)
                ? null
                : ApproachCommandHandler.BuildHoldInLieuPhase(
                    holdLeg,
                    ApproachCommandHandler.HoldInLieuNavaidLeg(procedure, holdLeg),
                    rebuild.Fixes,
                    airportId,
                    approach.FinalApproachCourse
                );
        ApproachCommandHandler.AddNavigationAndHold(chain, rebuild.Fixes, hold, null);
    }

    /// <summary>
    /// The hold-in-lieu leg the rebuilt chain flies: the transition's, or replacing an intercept with no transition the
    /// procedure's when the direct's fix is the hold's fix.
    /// </summary>
    private static CifpLeg? HoldLegFor(ChainRebuild rebuild) =>
        rebuild.Transition switch
        {
            null => (rebuild.FromIntercept && (rebuild.Procedure.HoldInLieuLeg is { } leg) && StartsAtFix(rebuild, leg.FixIdentifier)) ? leg : null,
            { } transition => transition.Legs.FirstOrDefault(l =>
                l.PathTerminator is CifpPathTerminator.HF or CifpPathTerminator.HM or CifpPathTerminator.HA
            ),
        };

    /// <summary>
    /// The procedure turn the rebuilt chain flies: the procedure's, when the approach is not straight-in and either the
    /// transition carries its PI leg, is not a NoPT transition and the turn's fix is still ahead of the direct's fix, or the
    /// chain replaces an intercept with no transition and the direct's fix is the turn's fix.
    /// </summary>
    private static ProcedureTurnPhase? TurnFor(ChainRebuild rebuild, ApproachClearance approach, string airportId)
    {
        CifpApproachProcedure procedure = rebuild.Procedure;
        if (approach.StraightIn || (procedure.ProcedureTurnLeg is not { } piLeg) || !FliesTurn(rebuild, piLeg))
        {
            return null;
        }

        return ApproachCommandHandler.BuildProcedureTurnPhase(
            piLeg,
            procedure,
            LeadTransitionOf(rebuild, piLeg),
            airportId,
            approach.FinalApproachCourse
        );
    }

    private static bool FliesTurn(ChainRebuild rebuild, CifpLeg piLeg) =>
        rebuild.Transition switch
        {
            null => rebuild.FromIntercept && StartsAtFix(rebuild, piLeg.FixIdentifier),
            { IsNoPt: true } => false,
            { } transition => transition.Legs.Any(l => l.PathTerminator == CifpPathTerminator.PI)
                && rebuild.Fixes.Any(f => f.Name.Equals(piLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase)),
        };

    private static bool StartsAtFix(ChainRebuild rebuild, string fixName) =>
        (rebuild.Fixes.Count > 0) && rebuild.Fixes[0].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The transition whose published leg leads into the rebuilt chain's turn: only one whose chain has a fix before the turn's
    /// fix, so a lead navigation phase ends at that fix. With the turn phase first
    /// (<see cref="ProcedureTurnPhase.EntryAltitudeFt"/> 0) the altitude is held to the fix instead, and no transition's leg is
    /// flown to it.
    /// </summary>
    private static CifpTransition? LeadTransitionOf(ChainRebuild rebuild, CifpLeg piLeg) =>
        ((rebuild.Fixes.Count > 0) && !StartsAtFix(rebuild, piLeg.FixIdentifier)) ? rebuild.Transition : null;

    /// <summary>
    /// Whether the direct from the aircraft to the plan's fix skips a fix not yet flown off the published path
    /// (<see cref="ApproachOnPath.OnPublishedPath"/>).
    /// </summary>
    private static bool SkipsOffPath(AircraftState aircraft, PhaseList phases, KeepPlan plan)
    {
        List<ApproachFix> skipped = SkippedFixes(phases, plan);
        if (skipped.Count == 0)
        {
            return false;
        }

        var target = (ApproachNavigationPhase)phases.Phases[plan.PhaseIndex];
        return !ApproachOnPath.OnPublishedPath(aircraft.Position, [.. skipped.Select(PositionOf)], PositionOf(target.Fixes[plan.FixIndex]));
    }

    /// <summary>The chain's fixes not yet flown before the plan's fix, in order: the fixes the direct skips.</summary>
    private static List<ApproachFix> SkippedFixes(PhaseList phases, KeepPlan plan)
    {
        var skipped = new List<ApproachFix>();
        for (int i = phases.CurrentIndex; i <= plan.PhaseIndex; i++)
        {
            if (phases.Phases[i] is ApproachNavigationPhase nav)
            {
                int start = (i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0;
                int end = (i == plan.PhaseIndex) ? plan.FixIndex : nav.Fixes.Count;
                skipped.AddRange(nav.Fixes.Skip(start).Take(end - start));
            }
        }

        return skipped;
    }
}

internal static partial class ApproachDirectToLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachDirectTo] {Callsign}: direct {Fix} (+{LeadIns} lead-in) keeps the approach from {Phase}, rebuilt from {Transition}"
    )]
    internal static partial void ApproachDirectToDirectLeadInKeepsThe(
        this ILogger logger,
        string callsign,
        string fix,
        int leadIns,
        string? phase,
        string transition
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachDirectTo] {Callsign}: direct {Fix} (+{LeadIns} lead-in) keeps the approach, phase {Phase} fix {FixIndex}, re-fly from "
            + "{Refly}"
    )]
    internal static partial void ApproachDirectToDirectLeadInKeepsThe2(
        this ILogger logger,
        string callsign,
        string fix,
        int leadIns,
        int phase,
        int fixIndex,
        int? refly
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachDirectTo] direct {Fixes} cancels the missed approach")]
    internal static partial void ApproachDirectToDirectCancelsTheMissedApproach(this ILogger logger, string fixes);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachDirectTo] {Callsign}: direct {Fixes} cancels the approach: {Reason}")]
    internal static partial void ApproachDirectToDirectCancelsTheApproach(this ILogger logger, string callsign, string fixes, string reason);
}
