using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// The controller's crossings issued with a direct the cleared approach keeps (<see cref="ApproachDirectTo"/>): a
/// constrained DCTF's own and each CFIX in the same block, one instruction (7110.65 4-8-1.h.3; AIM 4-4-10.e). They are
/// judged on the chain after the direct, whatever order they were typed in: a crossing at a fix ahead (a lead-in, the
/// direct's fix or a later approach fix) is written on that <see cref="ApproachFix"/> as the controller's, in place of the
/// altitude there (AIM 4-4-10.g); one at a fix the direct skipped or the aircraft flew is unable (AIM 4-4-10.a), in the
/// words of a CFIX at a fix off the route (<see cref="NavigationCommandHandler.FixNotAheadUnable"/>). A published minimum
/// is never broken (AIM 5-4-5.b.1). None of the route's crossing reverts applies: the chain owns the altitude.
/// </summary>
internal static class ApproachDirectCrossings
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachDirectCrossings");

    /// <summary>
    /// A controller's crossing: the fix, the altitude as a restriction stamped ATC, a speed when one was given, and the command
    /// that issued it (a CFIX, or the constrained DCTF whose own crossing it is).
    /// </summary>
    internal sealed record Crossing(string FixName, CifpAltitudeRestriction Altitude, int? SpeedKts, ParsedCommand Source);

    /// <summary>The chain before the direct: the crossing fixes the aircraft flew on it, and the fixes that were ahead on it.</summary>
    internal sealed record ChainBefore(IReadOnlySet<string> Flown, IReadOnlySet<string> Ahead);

    /// <summary>
    /// What the stamping says: the instructor's echo of each CFIX written and each crossing refused, in order, and the unable
    /// of each crossing refused, for the readback.
    /// </summary>
    internal sealed record Stamped(List<string> Echoes, List<CrossingUnable> Unables);

    /// <summary>Whether a command of a block is a crossing the block's kept direct carries: a CFIX.</summary>
    internal static bool IsCarriedCrossing(ParsedCommand command) => command is CrossFixCommand;

    /// <summary>The crossings a kept direct carries: its own when it is a constrained DCTF, then each CFIX of its block, in order.</summary>
    internal static List<Crossing> CrossingsOf(ParsedCommand direct, IReadOnlyList<ParsedCommand> block)
    {
        var crossings = new List<Crossing>();
        if (direct is ConstrainedForceDirectToCommand constrained)
        {
            foreach ((int index, ConstrainedFixAltitude altitude) in constrained.AltitudeConstraints.OrderBy(c => c.Key))
            {
                CifpAltitudeRestriction restriction = FlightCommandHandler.ToAltitudeRestriction(altitude.AltitudeFt, altitude.AltType);
                crossings.Add(new Crossing(constrained.Fixes[index].Name, restriction, null, constrained));
            }
        }

        foreach (CrossFixCommand cfix in block.OfType<CrossFixCommand>())
        {
            crossings.Add(new Crossing(cfix.FixName, FlightCommandHandler.ToAltitudeRestriction(cfix.Altitude, cfix.AltType), cfix.Speed, cfix));
        }

        return crossings;
    }

    /// <summary>
    /// With the direct applied, writes each crossing on the first fix of its name on the chain ahead, keeping that fix's
    /// published floor (<see cref="WithPublishedFloor"/>), and refuses as unable a crossing speed the type cannot fly or may not
    /// be given here (<see cref="NavigationCommandHandler.RefuseCrossingSpeed"/>), a crossing at a fix not ahead, and one whose
    /// ceiling is below the fix's published floor. A crossing at the fix the aircraft now flies to, on a leg that keeps no held
    /// altitude, governs the leg in place of a held or assigned altitude, which is released; one whose floor is above an
    /// assigned altitude not held clears it (AIM 4-4-10.e: the latest altitude instruction). A maintain given earlier in the
    /// direct's block (<paramref name="maintainedFt"/>) is held after each crossing written once it is flown at a lead-in
    /// (<see cref="HoldAfterOwnCrossings"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft whose chain the direct re-pointed.</param>
    /// <param name="crossings">The direct's crossings (<see cref="CrossingsOf"/>).</param>
    /// <param name="before">The chain before the direct, which says why a fix not ahead is not.</param>
    /// <param name="ctx">The dispatch's context, for the speed check.</param>
    /// <param name="maintainedFt">The maintain given earlier in the direct's block (<see cref="MaintainedBefore"/>), or null.</param>
    /// <returns>The echo and the unables of the crossings.</returns>
    internal static Stamped Stamp(AircraftState aircraft, List<Crossing> crossings, ChainBefore before, DispatchContext ctx, int? maintainedFt)
    {
        var stamped = new Stamped([], []);
        if (aircraft.Phases is not { } phases)
        {
            return stamped;
        }

        // Only a crossing written on the chain acts: one the pilot refused leaves no trace (AIM 4-4-7.c).
        var written = new List<Crossing>();
        foreach (Crossing crossing in crossings)
        {
            if (StampOne(aircraft, phases, crossing, before, ctx) is { } refusal)
            {
                stamped.Unables.Add(new CrossingUnable(crossing.Source, refusal.Speech));
                stamped.Echoes.Add(refusal.Echo);
                continue;
            }

            written.Add(crossing);
            if (crossing.Source is CrossFixCommand cfix)
            {
                stamped.Echoes.Add(NavigationCommandHandler.CrossFixReadback(cfix));
            }
        }

        HoldAfterOwnCrossings(phases, ctx.TransmissionId, maintainedFt);
        ReleaseForCrossingFlownTo(aircraft, phases, written);
        RefreshForSpeeds(aircraft, phases, written);
        return stamped;
    }

    /// <summary>
    /// The altitude a maintain earlier in the direct's block assigns (<see cref="CommandDispatcher.AssignedAltitudeOf"/>), the
    /// last when several; null when none. A block applies its commands in order, so that maintain has applied when the
    /// direct writes its crossings; a maintain after the direct writes itself as it applies (<see cref="HoldAfterOwnCrossings"/>).
    /// </summary>
    internal static int? MaintainedBefore(ParsedCommand direct, IReadOnlyList<ParsedCommand> block) =>
        block.TakeWhile(c => !ReferenceEquals(c, direct)).Select(CommandDispatcher.AssignedAltitudeOf).LastOrDefault(a => a is not null);

    /// <summary>
    /// Writes a maintain given in transmission <paramref name="transmissionId"/> as the altitude held after each crossing that
    /// transmission gave on the chain ahead, once it is flown at a lead-in (AIM 4-4-10.g Example 2;
    /// <see cref="ApproachNavigationPhase.HoldAfterCrossings"/>): the stamping writes a maintain that came before the direct in
    /// its block, the maintain one that comes after. Nothing when <paramref name="maintainedFt"/> is null.
    /// </summary>
    internal static void HoldAfterOwnCrossings(PhaseList phases, int transmissionId, int? maintainedFt)
    {
        if (maintainedFt is not { } maintained)
        {
            return;
        }

        foreach ((ApproachNavigationPhase nav, int from) in NavigationAhead(phases))
        {
            nav.HoldAfterCrossings(from, transmissionId, maintained);
        }
    }

    /// <summary>
    /// A crossing refused: the instructor's echo, and the pilot's words as a clause of the readback, never the operator's
    /// message.
    /// </summary>
    internal sealed record Refusal(string Echo, PilotSpeechText Speech)
    {
        /// <summary>A refusal the pilot says as the instructor reads it.</summary>
        public static Refusal Said(string unable) => new(unable, new PilotSpeechText(unable, unable));
    }

    /// <summary>A crossing judged at its fix: the restriction written there, or the refusal.</summary>
    internal sealed record Judged(CifpAltitudeRestriction? Altitude, Refusal? Unable);

    /// <summary>
    /// The pilot's reason for refusing a speed on final inside the §5-7-1.b.4 window whose limit is <paramref name="limitNm"/>:
    /// the final approach fix when it is the closer point, else five miles.
    /// </summary>
    private static string InsideFinalReason(double limitNm) =>
        FinalApproachFix.SpeedAdjustLimitIsFaf(limitNm) ? "we're inside the final approach fix" : "we're inside five miles on final";

    /// <summary>
    /// The one judgement of a crossing at a fix whose restriction is <paramref name="published"/> (null for none): unable
    /// when its speed is one the type cannot fly or may not be given here (<see cref="NavigationCommandHandler.RefuseCrossingSpeed"/>),
    /// or when its ceiling is below the published floor; else the restriction written there (<see cref="WithPublishedFloor"/>).
    /// The stamping and a lead-in's hold both judge by it, so a refused crossing leaves no trace (AIM 4-4-7.c).
    /// </summary>
    internal static Judged Judge(AircraftState aircraft, Crossing crossing, CifpAltitudeRestriction? published, DispatchContext ctx)
    {
        if ((crossing.SpeedKts is not null) && (FlightCommandHandler.InsideFinalGate(aircraft) is { } gate))
        {
            string reason = InsideFinalReason(gate.LimitNm);
            return new Judged(null, SpeedRefusal(crossing.FixName, new PilotSpeechText(reason, reason)));
        }

        if (NavigationCommandHandler.RefuseCrossingSpeed(aircraft, ctx, crossing.SpeedKts, crossing.Altitude.Altitude1Ft) is { } speed)
        {
            PilotSpeechText reason =
                (speed.PilotUnable is { } unable)
                    ? PilotResponder.AsReadbackClause(aircraft, unable)
                    : new PilotSpeechText(speed.Message ?? string.Empty, speed.Message ?? string.Empty);
            return new Judged(null, SpeedRefusal(crossing.FixName, new PilotSpeechText(ReasonOf(reason.Terminal), ReasonOf(reason.Tts))));
        }

        if (WithPublishedFloor(published, crossing.Altitude) is not { } altitude)
        {
            string fix = PhraseologyVerbalizer.FixDisplayTextUpper(crossing.FixName);
            string floor = string.Create(CultureInfo.InvariantCulture, $"{PublishedFloorFt(published):N0}");
            return new Judged(null, Refusal.Said($"unable, the minimum altitude at {fix} is {floor}"));
        }

        return new Judged(altitude, null);
    }

    /// <summary>
    /// Whether a crossing at a lead-in off the chain, where nothing is published, is accepted (<see cref="Judge"/>): only an
    /// accepted one makes its lead-in hold the altitude crossed at.
    /// </summary>
    internal static bool IsAcceptedOffTheChain(AircraftState aircraft, Crossing crossing, DispatchContext ctx) =>
        Judge(aircraft, crossing, null, ctx).Unable is null;

    /// <summary>Writes one crossing on the chain; the refusal when it is refused, else null when it was written.</summary>
    private static Refusal? StampOne(AircraftState aircraft, PhaseList phases, Crossing crossing, ChainBefore before, DispatchContext ctx)
    {
        (ApproachNavigationPhase Phase, int Index)? found = FindAhead(phases, crossing.FixName);
        Judged judged = Judge(aircraft, crossing, found?.Phase.Fixes[found.Value.Index].Altitude, ctx);
        if (judged.Unable is { } refusal)
        {
            return refusal;
        }

        if ((found is not { } at) || (judged.Altitude is not { } altitude))
        {
            return Refusal.Said(NavigationCommandHandler.FixNotAheadUnable(crossing.FixName, NotAheadReason(aircraft, crossing.FixName, before)));
        }

        at.Phase.StampCrossing(at.Index, altitude, crossing.SpeedKts, ctx.TransmissionId);
        ClearAssignedBelow(aircraft, altitude);
        LogStamp(aircraft, crossing.FixName, altitude, crossing.SpeedKts);
        return null;
    }

    /// <summary>
    /// A crossing refused for its speed, naming the crossing: "unable crossing FIX, reason"; the instructor's echo is the
    /// pilot's words.
    /// </summary>
    private static Refusal SpeedRefusal(string fixName, PilotSpeechText reason)
    {
        string fix = PhraseologyVerbalizer.FixDisplayTextUpper(fixName);
        var speech = new PilotSpeechText(UnableCrossing(fix, reason.Terminal), UnableCrossing(fix, reason.Tts));
        return new Refusal(speech.Terminal, speech);
    }

    private static string UnableCrossing(string fix, string reason) =>
        (reason.Length == 0) ? $"unable crossing {fix}" : $"unable crossing {fix}, {reason}";

    /// <summary>The reason a refusal gives: its words without the "unable" that opens them and the full stop that ends them.</summary>
    private static string ReasonOf(string text)
    {
        string reason = text.StartsWith("unable", StringComparison.OrdinalIgnoreCase) ? text["unable".Length..] : text;
        return reason.TrimStart(',', ' ').TrimEnd('.', ' ');
    }

    /// <summary>
    /// Clears the block marks on the chain ahead (<see cref="ApproachNavigationPhase.ClearCrossingMarks"/>): every mark when
    /// <paramref name="before"/> is null, as a kept direct does before writing its own block's crossings; else the marks of
    /// transmissions before it, as a maintain that keeps the approach does (AIM 4-4-10.g): a crossing given in the maintain's
    /// own transmission keeps its mark (AIM 4-4-10.g Example 2).
    /// </summary>
    internal static void ClearMarksAhead(PhaseList phases, int? before)
    {
        foreach ((ApproachNavigationPhase nav, int from) in NavigationAhead(phases))
        {
            nav.ClearCrossingMarks(from, before);
        }
    }

    /// <summary>
    /// A phase the crossings' walk passes over: one of the approach, or of the published missed approach, which only ever
    /// follows a go-around and so never lies ahead of an approach phase.
    /// </summary>
    private static bool IsOnTheChain(Phase phase) => ApproachAltitudeHold.IsApproachPhase(phase) || ApproachDirectTo.IsMissedChainPhase(phase);

    /// <summary>Each approach navigation phase on the chain ahead, with the index of its first fix not yet flown.</summary>
    private static IEnumerable<(ApproachNavigationPhase Nav, int From)> NavigationAhead(PhaseList phases)
    {
        for (int i = phases.CurrentIndex; (i < phases.Phases.Count) && IsOnTheChain(phases.Phases[i]); i++)
        {
            if (phases.Phases[i] is ApproachNavigationPhase nav)
            {
                yield return (nav, (i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0);
            }
        }
    }

    internal static NavigationCommandHandler.FixNotAhead NotAheadReason(AircraftState aircraft, string fixName, ChainBefore before)
    {
        if (before.Flown.Contains(fixName) || aircraft.Targets.HasSequenced(fixName))
        {
            return NavigationCommandHandler.FixNotAhead.Passed;
        }

        return (before.Ahead.Contains(fixName) || aircraft.Targets.HasDropped(fixName))
            ? NavigationCommandHandler.FixNotAhead.Dropped
            : NavigationCommandHandler.FixNotAhead.NotOnRoute;
    }

    /// <summary>
    /// The controller's crossing as written on a fix whose published restriction is <paramref name="published"/>: a published
    /// minimum is never broken (AIM 5-4-5.b.1), so the floor is the higher of the published and the controller's, and an "at
    /// or below" above the published floor is the window between them. Null when the crossing's ceiling is below the
    /// published floor. A fix with no published floor, or whose restriction is already a controller's (the published one no
    /// longer known), takes the crossing as given.
    /// </summary>
    internal static CifpAltitudeRestriction? WithPublishedFloor(CifpAltitudeRestriction? published, CifpAltitudeRestriction atc)
    {
        if (PublishedFloorFt(published) is not { } floor)
        {
            return atc;
        }

        return atc.Type switch
        {
            CifpAltitudeRestrictionType.AtOrAbove => atc with { Altitude1Ft = Math.Max(floor, atc.Altitude1Ft) },
            _ when atc.Altitude1Ft < floor => null,
            CifpAltitudeRestrictionType.AtOrBelow when atc.Altitude1Ft > floor => new CifpAltitudeRestriction(
                CifpAltitudeRestrictionType.Between,
                atc.Altitude1Ft,
                floor
            )
            {
                Source = CifpAltitudeRestrictionSource.Atc,
            },
            CifpAltitudeRestrictionType.AtOrBelow => atc with { Type = CifpAltitudeRestrictionType.At },
            _ => atc,
        };
    }

    /// <summary>The floor of a published restriction; null for none, or for a controller's.</summary>
    internal static int? PublishedFloorFt(CifpAltitudeRestriction? restriction) =>
        (restriction is { Source: not CifpAltitudeRestrictionSource.Atc }) ? FloorFt(restriction) : null;

    /// <summary>The lowest altitude a restriction allows at its fix; null when it sets none.</summary>
    private static int? FloorFt(CifpAltitudeRestriction restriction) =>
        restriction switch
        {
            { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => lower,
            { Type: CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.GlideSlopeIntercept } =>
                restriction.Altitude1Ft,
            _ => null,
        };

    /// <summary>
    /// A crossing whose floor is above an assigned altitude that is not held clears that altitude: the crossing is the latest
    /// altitude instruction (AIM 4-4-10.e), and the profile climbs to it.
    /// </summary>
    private static void ClearAssignedBelow(AircraftState aircraft, CifpAltitudeRestriction crossing)
    {
        if (
            ApproachAltitudeHold.IsHeld(aircraft)
            || (aircraft.Targets.AssignedAltitude is not { } assigned)
            || (FloorFt(crossing) is not { } floor)
            || (floor <= assigned)
        )
        {
            return;
        }

        aircraft.Targets.AssignedAltitude = null;
        Log.ApproachDirectCrossingsAssignedClearedByACrossing(aircraft.Callsign, assigned, floor);
    }

    /// <summary>A crossing speed written on the fix flown to is flown now, and the look-ahead reads the speeds written ahead.</summary>
    private static void RefreshForSpeeds(AircraftState aircraft, PhaseList phases, List<Crossing> crossings)
    {
        if (crossings.Exists(c => c.SpeedKts is not null) && (phases.CurrentPhase is ApproachNavigationPhase nav))
        {
            nav.RefreshCurrentFix(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        }
    }

    /// <summary>The navigation phase and index of the first fix named <paramref name="fixName"/> on the chain ahead, or null.</summary>
    private static (ApproachNavigationPhase Phase, int Index)? FindAhead(PhaseList phases, string fixName)
    {
        for (int i = phases.CurrentIndex; (i < phases.Phases.Count) && IsOnTheChain(phases.Phases[i]); i++)
        {
            if (
                (phases.Phases[i] is ApproachNavigationPhase nav)
                && (IndexIn(nav, (i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0, fixName) is { } index)
            )
            {
                return (nav, index);
            }
        }

        return null;
    }

    private static int? IndexIn(ApproachNavigationPhase nav, int start, string fixName)
    {
        for (int i = start; i < nav.Fixes.Count; i++)
        {
            if (nav.Fixes[i].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
    }

    private static void ReleaseForCrossingFlownTo(AircraftState aircraft, PhaseList phases, List<Crossing> crossings)
    {
        if ((UnheldFixFlownTo(phases) is { } fix) && crossings.Exists(c => c.FixName.Equals(fix.Name, StringComparison.OrdinalIgnoreCase)))
        {
            ReleaseTo(aircraft, fix.Name);
        }
    }

    /// <summary>
    /// Releases a maintain given in transmission <paramref name="transmissionId"/> when the fix flown to, on a leg that keeps
    /// no held altitude, carries a crossing given in that same transmission: the crossing governs the descent or climb to the
    /// fix and the published approach past it (AIM 4-4-10.e), whichever of the two was typed first, as
    /// <see cref="ReleaseForCrossingFlownTo"/> does when the direct applies last. True when it released.
    /// </summary>
    internal static bool ReleaseForOwnCrossingFlownTo(AircraftState aircraft, PhaseList phases, int transmissionId)
    {
        if ((transmissionId == 0) || (UnheldFixFlownTo(phases) is not { } fix) || (fix.CrossingTransmissionId != transmissionId))
        {
            return false;
        }

        ReleaseTo(aircraft, fix.Name);
        return true;
    }

    /// <summary>The fix flown to on a leg that keeps no held altitude, or null.</summary>
    private static ApproachFix? UnheldFixFlownTo(PhaseList phases) =>
        ((phases.CurrentPhase is ApproachNavigationPhase { KeepsAltitudeHold: false } nav) && (nav.CurrentFixIndex < nav.Fixes.Count))
            ? nav.Fixes[nav.CurrentFixIndex]
            : null;

    /// <summary>
    /// The crossing at <paramref name="fixName"/> governs the leg: a held altitude is released, an assigned one cleared. On the
    /// published missed approach only the hold is released: an altitude the controller assigned there stands above the
    /// crossing (AIM 4-4-10.g), and one below its floor was already cleared (<see cref="ClearAssignedBelow"/>).
    /// </summary>
    private static void ReleaseTo(AircraftState aircraft, string fixName)
    {
        double? assigned = aircraft.Targets.AssignedAltitude;
        ApproachAltitudeHold.Release(aircraft, $"crossing at {fixName}");
        aircraft.Targets.AssignedAltitude = ApproachDirectTo.IsFlyingTheMissed(aircraft.Phases) ? assigned : null;
    }

    private static void LogStamp(AircraftState aircraft, string fixName, CifpAltitudeRestriction altitude, int? speedKts)
    {
        Log.ApproachDirectCrossingsCrossingSpeedWrittenOnThe(
            aircraft.Callsign,
            fixName,
            altitude.Type,
            altitude.Altitude1Ft,
            altitude.Altitude2Ft,
            speedKts
        );
    }
}

internal static partial class ApproachDirectCrossingsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachDirectCrossings] {Callsign}: assigned {Assigned} cleared by a crossing floor {Floor}")]
    internal static partial void ApproachDirectCrossingsAssignedClearedByACrossing(this ILogger logger, string callsign, double assigned, int floor);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachDirectCrossings] {Callsign}: crossing {Fix} {Type} {Altitude}/{Lower} (speed {Speed}) written on the chain"
    )]
    internal static partial void ApproachDirectCrossingsCrossingSpeedWrittenOnThe(
        this ILogger logger,
        string callsign,
        string fix,
        CifpAltitudeRestrictionType type,
        int altitude,
        int? lower,
        int? speed
    );
}
