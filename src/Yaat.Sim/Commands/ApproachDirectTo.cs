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
/// it is still flown (AIM 5-4-6.h.4). Established on the final, a fix ahead on the final course keeps the approach as it is
/// flown (7110.65 4-8-1.a.6). Every other direct falls through to the dispatcher's phase clear, as before.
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
    /// or a negative <see cref="FixIndex"/> when the chain already flies to the fix (a hold at that fix, the final).
    /// </summary>
    private sealed record KeepPlan(int PhaseIndex, int FixIndex, string FixName, TurnDirection? Turn, string Message);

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

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[ApproachDirectTo] {Callsign}: direct {Fix} keeps the approach, phase {Phase} fix {FixIndex}",
                aircraft.Callsign,
                plan.FixName,
                plan.PhaseIndex,
                plan.FixIndex
            );
        }

        if (plan.FixIndex >= 0)
        {
            RePoint(aircraft, phases, plan);
        }

        return CommandDispatcher.Ok(plan.Message);
    }

    private static KeepPlan? FindKeep(ParsedCommand command, AircraftState aircraft)
    {
        if ((ReadDirect(command, aircraft) is not { } direct) || (aircraft.Phases is not { ActiveApproach: not null } phases))
        {
            return null;
        }

        if ((phases.HeldPhase is not null) || (phases.CurrentPhase is not { } current))
        {
            return null;
        }

        string name = direct.Fix.Name;
        (int PhaseIndex, int FixIndex)? at =
            (current is FinalApproachPhase) ? AheadOnFinal(aircraft, phases.ActiveApproach, name) : FindOnChain(phases, name);
        string message = FlightCommandHandler.DirectToReadback(PhraseologyVerbalizer.FixDisplayTextUpper(name), direct.Turn, routeRejoined: false);
        return at is { } found ? new KeepPlan(found.PhaseIndex, found.FixIndex, name, direct.Turn, message) : null;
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
    /// navigation phase after it with only a hold-in-lieu or a procedure turn between. A hold-in-lieu being flown at the
    /// fix is the fix itself (negative fix index). Null when the fix is not ahead on the chain.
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
    /// current fix when <paramref name="isCurrent"/>), -1 for a hold-in-lieu being flown at it, null when the phase does not
    /// hold it ahead.
    /// </summary>
    private static int? MatchInPhase(Phase phase, bool isCurrent, string fixName)
    {
        switch (phase)
        {
            case ApproachNavigationPhase nav:
                int index = IndexOfFix(nav.Fixes, fixName, isCurrent ? nav.CurrentFixIndex : 0);
                return (index >= 0) ? index : null;
            case HoldingPatternPhase hold:
                return (isCurrent && hold.FixName.Equals(fixName, StringComparison.OrdinalIgnoreCase)) ? -1 : null;
            default:
                return null;
        }
    }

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
    /// (<see cref="HoldPresentAltitude"/>).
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
            HoldPresentAltitude(aircraft);
        }
    }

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

    /// <summary>
    /// A direct past fixes of the approach puts the aircraft on an unpublished route until its fix: with no altitude assigned
    /// it holds its present altitude (rounded down to the hundred) until it is established at that fix (AIM 5-4-7.f), through
    /// the approach's held altitude (<see cref="ApproachAltitudeHold"/>), which the next fix sequenced releases.
    /// </summary>
    private static void HoldPresentAltitude(AircraftState aircraft)
    {
        if ((aircraft.Targets.AssignedAltitude is not null) || (aircraft.Phases?.ActiveApproach is not { } clearance))
        {
            return;
        }

        double held = Math.Floor(aircraft.Altitude / 100) * 100;
        aircraft.Targets.AssignedAltitude = held;
        clearance.AltitudeHeldUntilEstablished = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[ApproachDirectTo] {Callsign}: {Altitude} held until the direct's fix", aircraft.Callsign, held);
        }
    }
}
