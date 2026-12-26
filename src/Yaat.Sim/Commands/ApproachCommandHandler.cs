using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Commands;

public static class ApproachCommandHandler
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachCommandHandler");

    /// <summary>
    /// Downwind altitude (feet AGL) for an IFR visual approach pattern entry.
    /// 2000 ft AGL keeps the IFR aircraft 1000+ ft above standard 1000-ft VFR
    /// pattern traffic and 500 ft above 1500-ft VFR-jet pattern traffic.
    /// </summary>
    private const double IfrVisualDownwindAltAglFt = 2000.0;

    /// <summary>
    /// CVA weather minimums (7110.65 §7-4-3.b; AIM §5-5-11.b.1): do not clear a visual
    /// approach unless the reported ceiling is at/above 1000 ft and visibility 3 SM or
    /// greater. Enforced only when weather IS reported — §7-4-3.c allows the clearance
    /// with weather not available. CVAF bypasses (instructor override).
    /// </summary>
    private const int BasicVfrCeilingFt = 1000;

    private const double BasicVfrVisibilitySm = 3.0;

    /// <summary>
    /// Below-bases margin required between the reported ceiling and the 2000 ft AGL IFR
    /// visual downwind before the wide-angle pattern-entry geometry is allowed. Without
    /// it the downwind is built inside (or scraping) the deck and the lost-reference
    /// consequence immediately breaks off the approach it was just cleared for.
    /// </summary>
    private const double PatternEntryCeilingMarginFt = 500.0;

    /// <summary>The margin a visual join's timeout adds to its predicted time to the centerline.</summary>
    private const double VisualJoinTimeoutMarginSeconds = 60.0;

    /// <summary>The least margin a vectored intercept's timeout adds to its predicted time to the centerline. A YAAT judgement.</summary>
    private const double VectoredInterceptMinMarginSeconds = 60.0;

    /// <summary>The share of its predicted time to the centerline a vectored intercept's timeout adds as margin. A YAAT judgement.</summary>
    private const double VectoredInterceptMarginFraction = 0.25;

    /// <summary>
    /// The widest a visual clearance's usable assigned heading may lie off the final course for the aircraft to join the final
    /// directly rather than enter the pattern (120°): a base vector up to this far past the final is held to the centerline. A
    /// join judged from the current heading uses <see cref="MaxOwnHeadingVisualJoinAngleDeg"/> (90°) instead; both are read
    /// through <see cref="MaxJoinAngleDeg"/>. A YAAT judgement (owner ruling), not an FAA figure.
    /// </summary>
    private const double MaxVisualJoinAngleDeg = 120.0;

    /// <summary>
    /// <see cref="MaxVisualJoinAngleDeg"/> for a join judged from the current heading (no usable assigned heading): beyond it
    /// the clearance is a pattern entry. A YAAT judgement, not an FAA figure.
    /// </summary>
    private const double MaxOwnHeadingVisualJoinAngleDeg = 90.0;

    /// <summary>The steepest cut onto the final course at which a CAPP's vector is held to it (7110.65 5-9-2 caps it lower).</summary>
    private const double MaxUsableVectorCutDeg = 90.0;

    /// <summary>
    /// Cross-track from the final course within which an approach fix counts as on it, for a vectored CAPP's crossings. A YAAT
    /// judgement, not an FAA figure.
    /// </summary>
    private const double OnFinalCourseToleranceNm = 0.5;

    /// <summary>How far out the extended centerline reaches when judging whether an assigned heading meets it.</summary>
    private const double ExtendedCenterlineNm = 30.0;

    /// <summary>
    /// How closely the heading target must match the assigned heading for a vector to still count as
    /// in force at a <c>PTAC PH</c>; beyond it a hold, procedure or pattern owns the heading.
    /// </summary>
    private const double PtacAssignedHeadingToleranceDeg = 1.0;

    /// <summary>How far the altitude target must be from the present altitude for <c>PTAC PA</c> to round toward it.</summary>
    private const double PtacTargetDirectionMinFt = 50.0;

    /// <summary>The vertical speed that counts as climbing or descending for <c>PTAC PA</c>'s rounding when no target decides it.</summary>
    private const double PtacVerticalSpeedDirectionMinFpm = 100.0;

    /// <summary>
    /// How close the PTAC altitude must be to the present altitude for the readback to say "maintain" rather than climb or
    /// descend.
    /// </summary>
    private const double PtacLevelToleranceFt = 10.0;

    /// <summary>The words a PTAC reads back for the present heading, in the terminal and spoken forms.</summary>
    private const string PresentHeadingWords = "fly present heading";

    /// <summary>
    /// <c>CAPP</c>, given in transmission <paramref name="transmissionId"/> (the dispatch's
    /// <see cref="DispatchContext.TransmissionId"/>; 0 outside a dispatch): a crossing speed stamped by that transmission is
    /// restated with the clearance and carried onto the approach.
    /// </summary>
    public static CommandResult TryClearedApproach(ClearedApproachCommand cmd, AircraftState aircraft, int transmissionId)
    {
        if (
            (cmd.CrossFixAltType != CrossFixAltitudeType.AtOrBelow)
            && (FlightCommandHandler.RefuseAboveCeiling(aircraft, cmd.CrossFixAltitude) is { } refused)
        )
        {
            return refused;
        }

        ResolvedApproach resolved = ResolveApproach(cmd.ApproachId, cmd.AirportCode, aircraft);
        CommandResult cleared = WithApproachReadback(
            TryClearedApproachCore(cmd, aircraft, resolved, transmissionId),
            CommandDescriber.ToCanonicalType(cmd),
            resolved,
            cmd.Force,
            approach => ClearedApproachReadback(cmd, approach)
        );
        return AttachProcedureSourceAdvisory(cleared, resolved);
    }

    /// <summary>
    /// <paramref name="result"/> carrying the pilot's readback of the approach clearance it reports, built by
    /// <paramref name="build"/> from the resolved approach's name (<see cref="ApproachReadbackName.ForProcedure"/>), and its
    /// RSP rewritten to that readback's words (<see cref="RspText"/>); unchanged when the clearance failed or names an
    /// approach type no readback names, which leaves the readback to the verbalizer.
    /// </summary>
    /// <param name="result">The dispatched clearance.</param>
    /// <param name="readbackType">The canonical type the readback is for.</param>
    /// <param name="resolved">The approach the clearance resolved.</param>
    /// <param name="forced">Whether the clearance was forced, which the RSP states as a trailing hint.</param>
    /// <param name="build">Builds the readback from the approach's readback name.</param>
    private static CommandResult WithApproachReadback(
        CommandResult result,
        CanonicalCommandType readbackType,
        ResolvedApproach resolved,
        bool forced,
        Func<PilotSpeechText, PilotSpeechText?> build
    )
    {
        if (!result.Success || (resolved.Procedure is not { } procedure) || (ApproachReadbackName.ForProcedure(procedure) is not { } approach))
        {
            return result;
        }

        if (build(approach) is not { } readback)
        {
            return result;
        }

        var handlerReadback = new HandlerReadback(readbackType, readback);
        if (
            (ApproachReadbackName.SpokenParts(procedure) is { Runway: { } runway } parts)
            && (ClauseVariants(readbackType, parts.Approach, runway) is { } variants)
        )
        {
            handlerReadback = handlerReadback with { Variants = variants.Set, Captures = variants.Captures };
        }

        return result with
        {
            PilotReadback = handlerReadback,
            Message = RspText(readback.Terminal, forced),
        };
    }

    /// <summary>
    /// The RSP a readback's terminal words become: its own words with a capital first letter, then the force marker as an
    /// RPO-only parenthetical ("Cleared ILS runway 28R approach (forced)").
    /// </summary>
    /// <param name="terminal">The readback's terminal text.</param>
    /// <param name="forced">Whether the clearance was forced.</param>
    /// <returns>The RSP text.</returns>
    /// <summary>
    /// The RSP of an EAPP: the words its readback says for the typed approach id ("approach runway 28R" for an id naming no
    /// type, else <see cref="ApproachReadbackName.ForShorthand"/> or <see cref="ApproachReadbackName.ForCirclingId"/>), then the
    /// resolved procedure's id as an RPO-only parenthetical ("Expect ILS runway 28R approach (I28R)"); "Expect I28R approach"
    /// when the id has no readback name.
    /// </summary>
    /// <param name="typedId">The approach id as the controller typed it.</param>
    /// <param name="procedure">The approach it resolved to.</param>
    /// <returns>The RSP text.</returns>
    internal static string ExpectApproachRsp(string typedId, CifpApproachProcedure procedure)
    {
        string id = procedure.ApproachId;
        if (
            ApproachReadbackName.NamesRunwayButNoType(typedId)
            && (NavigationDatabase.ParseShorthand(typedId.Trim().ToUpperInvariant())?.Runway is { } runway)
        )
        {
            return $"Expect approach runway {PhraseologyVerbalizer.CompactRunway(runway)} ({id})";
        }

        return (ApproachReadbackName.ForShorthand(typedId) ?? ApproachReadbackName.ForCirclingId(typedId)) is { } name
            ? $"Expect {name.Terminal} approach ({id})"
            : $"Expect {id} approach";
    }

    private static string RspText(string terminal, bool forced) => AircraftStatusDescriber.CapitalizeFirst(terminal) + (forced ? " (forced)" : "");

    /// <summary>
    /// The RSP of a clearance whose resolved approach no readback names: "{verb} {id} approach, runway {rwy}", with the force
    /// marker trailing ("Cleared I28R approach, runway 28R (forced)").
    /// </summary>
    /// <param name="verb">The clearance's opening verb ("Cleared", "Cleared straight-in", "Join").</param>
    /// <param name="procedure">The resolved approach.</param>
    /// <param name="forced">Whether the clearance was forced.</param>
    /// <returns>The RSP text.</returns>
    private static string FallbackRsp(string verb, CifpApproachProcedure procedure, bool forced) =>
        $"{verb} {procedure.ApproachId} approach, runway {RunwayIdentifier.ToDisplayDesignator(procedure.Runway ?? "")}"
        + (forced ? " (forced)" : "");

    /// <summary>
    /// The variant set a varied pilot picks the final clearance clause of an approach readback from, and its captures:
    /// <c>{app}</c> the spoken approach type and variant, <c>{rwy}</c> the spoken runway. Null for a command type with no set.
    /// A circling approach (no runway) has none, so callers never ask for it.
    /// </summary>
    /// <param name="readbackType">The canonical type the readback is for; a forced twin shares its plain twin's set.</param>
    /// <param name="approach">The spoken approach type and variant ("ILS", "RNAV Zulu").</param>
    /// <param name="runway">The spoken runway ("two eight right").</param>
    /// <returns>The set and its captures, or null.</returns>
    public static (BuilderVariantSet Set, IReadOnlyDictionary<string, string> Captures)? ClauseVariants(
        CanonicalCommandType readbackType,
        string approach,
        string runway
    )
    {
        BuilderVariantSet? set = readbackType switch
        {
            CanonicalCommandType.ClearedApproach or CanonicalCommandType.ClearedApproachForce => PhraseologyRules.ApproachClearance,
            CanonicalCommandType.ClearedApproachStraightIn => PhraseologyRules.StraightInApproachClearance,
            CanonicalCommandType.JoinApproach or CanonicalCommandType.JoinApproachForce => PhraseologyRules.ApproachJoin,
            CanonicalCommandType.JoinApproachStraightIn => PhraseologyRules.StraightInApproachJoin,
            CanonicalCommandType.ExpectApproach => PhraseologyRules.ExpectedApproach,
            _ => null,
        };
        return set is null ? null : (set, ApproachCaptures(approach, runway));
    }

    /// <summary>The captures of an approach readback's variant rows: <c>{app}</c> and <c>{rwy}</c>, spoken.</summary>
    private static Dictionary<string, string> ApproachCaptures(string approach, string runway) =>
        new(StringComparer.Ordinal) { ["app"] = approach, ["rwy"] = runway };

    /// <summary>The variant set of a CAPP whose id names a runway and no approach type ("cleared approach"), which has no captures.</summary>
    public static (BuilderVariantSet Set, IReadOnlyDictionary<string, string> Captures) NamingNoTypeVariants { get; } =
        (PhraseologyRules.ApproachClearanceNamingNoType, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// The readback of a <c>CAPP</c> (7110.65 4-8-1, AIM 4-4-7.b): the route and crossing restriction it carries first, then the
    /// clearance, "cleared direct SUNOL, cross SUNOL at or above three thousand four hundred, cleared ILS runway two eight right
    /// approach", or "at SUNOL, cleared ..."; a crossing restriction at the AT fix names that fix itself, so it drops the "at"
    /// lead (7110.65 4-8-1.a.4). "cleared approach" when <paramref name="approach"/> is null (nothing names it).
    /// </summary>
    /// <param name="cmd">The approach clearance.</param>
    /// <param name="approach">The approach's readback name, or null when nothing names it.</param>
    /// <returns>The terminal and spoken readback.</returns>
    public static PilotSpeechText ClearedApproachReadback(ClearedApproachCommand cmd, PilotSpeechText? approach)
    {
        PilotSpeechText? crossing = CrossingClause(cmd);
        var clauses = new List<PilotSpeechText>();
        if (cmd.DctFix is { } dctFix)
        {
            clauses.Add(FixClause("cleared direct", dctFix));
        }
        else if ((cmd.AtFix is { } atFix) && (crossing is null))
        {
            clauses.Add(FixClause("at", atFix));
        }

        if (crossing is not null)
        {
            clauses.Add(crossing);
        }

        clauses.Add(ClearanceClause(approach));
        return JoinClauses(clauses);
    }

    /// <summary>"{lead} SUNOL" / "{lead} sunol": a fix the clearance routes by, in the terminal and spoken forms.</summary>
    private static PilotSpeechText FixClause(string lead, string fix) =>
        new($"{lead} {PhraseologyVerbalizer.FixDisplayText(fix)}", $"{lead} {PhraseologyVerbalizer.SpellFix(fix)}");

    /// <summary>
    /// The crossing restriction a <c>CAPP</c> carries at its DCT (else AT) fix, in the cross-fix readback's canonical words
    /// ("cross SUNOL at or above 3400"); null when it carries none.
    /// </summary>
    private static PilotSpeechText? CrossingClause(ClearedApproachCommand cmd)
    {
        if ((cmd.CrossFixAltitude is not { } altitude) || (altitude <= 0) || (CrossingFix(cmd) is not { } fix))
        {
            return null;
        }

        CrossFixAltitudeType altType = cmd.CrossFixAltType ?? CrossFixAltitudeType.At;
        return PhraseologyVerbalizer.CrossFixReadback(new CrossFixCommand(fix.Fix, fix.Lat, fix.Lon, altitude, altType, Speed: null));
    }

    /// <summary>The fix a <c>CAPP</c>'s crossing restriction is at, with its position: the DCT fix, else the AT fix; null with neither.</summary>
    private static (string Fix, double Lat, double Lon)? CrossingFix(ClearedApproachCommand cmd)
    {
        if (cmd.DctFix is { } dctFix)
        {
            return (dctFix, cmd.DctFixLat ?? 0, cmd.DctFixLon ?? 0);
        }

        return cmd.AtFix is { } atFix ? (atFix, cmd.AtFixLat ?? 0, cmd.AtFixLon ?? 0) : null;
    }

    /// <summary>
    /// "cleared ILS runway 28R approach" / "cleared ILS runway two eight right approach"; "cleared approach" when nothing
    /// names it.
    /// </summary>
    private static PilotSpeechText ClearanceClause(PilotSpeechText? approach) =>
        approach is null
            ? new PilotSpeechText("cleared approach", "cleared approach")
            : new PilotSpeechText($"cleared {approach.Terminal} approach", $"cleared {approach.Tts} approach");

    private static PilotSpeechText JoinClauses(IReadOnlyCollection<PilotSpeechText> clauses) =>
        new(string.Join(", ", clauses.Select(clause => clause.Terminal)), string.Join(", ", clauses.Select(clause => clause.Tts)));

    /// <summary>
    /// The readback of a straight-in clearance or a join (7110.65 4-8-1, 5-9-4): "cleared straight in ILS runway two eight
    /// right approach", "join the ILS runway two eight right approach", "join the straight in ..."; the terminal writes
    /// "straight-in". Null for any other command type.
    /// </summary>
    /// <param name="readbackType">The command's canonical type (a forced join reads back as the join).</param>
    /// <param name="approach">The approach's readback name.</param>
    /// <returns>The terminal and spoken readback, or null.</returns>
    public static PilotSpeechText? JoinApproachReadback(CanonicalCommandType readbackType, PilotSpeechText approach)
    {
        (string Terminal, string Spoken)? lead = readbackType switch
        {
            CanonicalCommandType.ClearedApproachStraightIn => ("cleared straight-in", "cleared straight in"),
            CanonicalCommandType.JoinApproach or CanonicalCommandType.JoinApproachForce => ("join the", "join the"),
            CanonicalCommandType.JoinApproachStraightIn => ("join the straight-in", "join the straight in"),
            _ => null,
        };
        return lead is { } words
            ? new PilotSpeechText($"{words.Terminal} {approach.Terminal} approach", $"{words.Spoken} {approach.Tts} approach")
            : null;
    }

    /// <summary>
    /// The readback of a PTAC (7110.65 5-6-2.a.1, 5-9-4.b, 5-9-4.c.2): "turn left heading two four zero" when the heading was given
    /// with a turn direction, else "fly heading two four zero" ("fly present heading" when <paramref name="heading"/> is
    /// null), then the altitude when one is read back, then the clearance ("cleared approach" when
    /// <paramref name="approach"/> is null); a varied pilot picks among it and the rows of the set <see cref="PtacVariants"/>
    /// pairs it with (the six <c>PhraseologyRules.Ptac*</c> sets).
    /// </summary>
    /// <param name="heading">The heading to fly, or null for the present heading.</param>
    /// <param name="direction">The turn direction the heading was given with, or null when none was.</param>
    /// <param name="altitude">The altitude to maintain and how it is said, or null when none is read back.</param>
    /// <param name="approach">The approach's readback name, or null when nothing names it.</param>
    /// <returns>The terminal and spoken readback.</returns>
    public static PilotSpeechText PtacReadback(MagneticHeading? heading, TurnDirection? direction, PtacAltitude? altitude, PilotSpeechText? approach)
    {
        var clauses = new List<PilotSpeechText> { PtacHeadingClause(heading, direction) };
        if (altitude is { } maintain)
        {
            string verb = maintain.Verb();
            clauses.Add(
                new PilotSpeechText(
                    $"{verb} {PhraseologyVerbalizer.CompactAltitude(maintain.Altitude)}",
                    $"{verb} {PhraseologyVerbalizer.AltitudeWords(maintain.Altitude)}"
                )
            );
        }

        clauses.Add(ClearanceClause(approach));
        return JoinClauses(clauses);
    }

    /// <summary>
    /// The variant set a varied pilot picks a PTAC readback from, by its heading kind (a turn direction or none) and its
    /// vertical verb, and its captures: <c>{dir}</c> "left"/"right", <c>{hdg}</c> and <c>{alt}</c> spoken, <c>{app}</c> and
    /// <c>{rwy}</c> the spoken approach and runway. Null, so the readback stays canonical in every band, for the present heading,
    /// no altitude, an approach no readback names, or one with no runway.
    /// </summary>
    /// <param name="direction">The turn direction the heading was given with, or null when none was.</param>
    /// <param name="heading">The heading to fly, or null for the present heading.</param>
    /// <param name="altitude">The altitude read back, or null when none is.</param>
    /// <param name="parts">The spoken approach words and runway, or null when nothing names them.</param>
    /// <returns>The set and its captures, or null.</returns>
    public static (BuilderVariantSet Set, IReadOnlyDictionary<string, string> Captures)? PtacVariants(
        TurnDirection? direction,
        MagneticHeading? heading,
        PtacAltitude? altitude,
        (string Approach, string? Runway)? parts
    )
    {
        if ((heading is not { } flyHeading) || (altitude is not { } maintain) || (parts is not { Runway: { } runway } named))
        {
            return null;
        }

        PtacVertical vertical = maintain.Vertical();
        BuilderVariantSet set = (direction is not null, vertical) switch
        {
            (true, PtacVertical.Climb) => PhraseologyRules.PtacTurnClimb,
            (true, PtacVertical.Descend) => PhraseologyRules.PtacTurnDescend,
            (true, PtacVertical.Maintain) => PhraseologyRules.PtacTurnMaintain,
            (false, PtacVertical.Climb) => PhraseologyRules.PtacFlyHeadingClimb,
            (false, PtacVertical.Descend) => PhraseologyRules.PtacFlyHeadingDescend,
            (false, PtacVertical.Maintain) => PhraseologyRules.PtacFlyHeadingMaintain,
            _ => throw new UnreachableException($"No PTAC variant set for {vertical}"),
        };
        Dictionary<string, string> captures = ApproachCaptures(named.Approach, runway);
        captures["hdg"] = PhraseologyVerbalizer.HeadingDigits(flyHeading);
        captures["alt"] = PhraseologyVerbalizer.AltitudeWords(maintain.Altitude);
        if (direction is { } turn)
        {
            captures["dir"] = TurnWord(turn);
        }

        return (set, captures);
    }

    private static PilotSpeechText PtacHeadingClause(MagneticHeading? heading, TurnDirection? direction)
    {
        if (heading is not { } flyHeading)
        {
            return new PilotSpeechText(PresentHeadingWords, PresentHeadingWords);
        }

        string lead = direction is { } turn ? $"turn {TurnWord(turn)}" : "fly";
        return new PilotSpeechText(
            $"{lead} heading {PhraseologyVerbalizer.HeadingNumber(flyHeading)}",
            $"{lead} heading {PhraseologyVerbalizer.HeadingDigits(flyHeading)}"
        );
    }

    /// <summary>
    /// The altitude a PTAC readback says and what it is said against: climb or descend from <paramref name="PresentAltitude"/>
    /// (within <see cref="PtacLevelToleranceFt"/>, "maintain"); a null <paramref name="PresentAltitude"/> is an altitude the
    /// aircraft keeps (<c>PA</c>), always "maintain" whatever its rounding.
    /// </summary>
    /// <param name="Altitude">The altitude to maintain.</param>
    /// <param name="PresentAltitude">The aircraft's present altitude, or null when the altitude is the one it keeps.</param>
    public readonly record struct PtacAltitude(int Altitude, double? PresentAltitude)
    {
        /// <summary>Whether the aircraft climbs to, descends to or keeps <see cref="Altitude"/>.</summary>
        public PtacVertical Vertical() =>
            (Altitude - PresentAltitude) switch
            {
                > PtacLevelToleranceFt => PtacVertical.Climb,
                < -PtacLevelToleranceFt => PtacVertical.Descend,
                _ => PtacVertical.Maintain,
            };

        /// <summary>"climb and maintain", "descend and maintain" or "maintain".</summary>
        public string Verb() =>
            Vertical() switch
            {
                PtacVertical.Climb => "climb and maintain",
                PtacVertical.Descend => "descend and maintain",
                PtacVertical.Maintain => "maintain",
                _ => throw new UnreachableException($"No PTAC verb for {Vertical()}"),
            };
    }

    /// <summary>The vertical part of a PTAC: a climb, a descent, or the altitude the aircraft is at.</summary>
    public enum PtacVertical
    {
        Climb,
        Descend,
        Maintain,
    }

    /// <summary>Instructor advisory when the cleared/joined approach's coded data did not come from the
    /// current FAA CIFP — recovered from a cached prior cycle, or supplied by an ARTCC CIFP fragment.</summary>
    private static CommandResult AttachProcedureSourceAdvisory(CommandResult result, ResolvedApproach resolved)
    {
        return result.Success && resolved.Source is { } source && resolved.Procedure is { } proc
            ? result with
            {
                Advisory = CommandDispatcher.ProcedureSourceAdvisory("approach", proc.ApproachId, source),
            }
            : result;
    }

    private static CommandResult TryClearedApproachCore(
        ClearedApproachCommand cmd,
        AircraftState aircraft,
        ResolvedApproach resolved,
        int transmissionId
    )
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.CAPPCmdAptDctAtNav(
                aircraft.Callsign,
                cmd.ApproachId ?? "(null)",
                cmd.AirportCode ?? "(null)",
                cmd.DctFix ?? "(null)",
                cmd.AtFix ?? "(null)",
                string.Join(",", aircraft.Targets.NavigationRoute.Select(n => n.Name)),
                aircraft.TrueHeading.Degrees,
                aircraft.Targets.AssignedMagneticHeading?.Degrees.ToString("F0", CultureInfo.InvariantCulture) ?? "null"
            );
        }

        if (!resolved.Success)
        {
            return new CommandResult(false, resolved.Error);
        }

        (CifpApproachProcedure? procedure, RunwayInfo? approachRunway, string? airport) = resolved;

        FinalApproachCourseResult facResult = FinalApproachCourseExtractor.Extract(procedure, approachRunway, NavigationDatabase.Instance);
        TrueHeading finalCourse = facResult.Course;

        if (RefuseStraightInFromPresentPosition(cmd, aircraft, procedure, finalCourse) is { } unableStraightIn)
        {
            return unableStraightIn;
        }

        // Cancel existing speed restrictions per 7110.65 §5-7-1.d
        CancelSpeedsForApproachClearance(aircraft);
        RestateStandingInTrailReduction(aircraft);

        // Build approach fix sequence, selecting best transition if available
        CifpTransition? transition = SelectBestTransition(procedure, aircraft);
        List<ApproachFix> approachFixes = transition is not null
            ? BuildApproachFixesWithTransition(transition, procedure)
            : BuildApproachFixes(procedure);

        // Check conditions for deferred vs immediate approach activation
        bool hasDctFix = cmd.DctFix is not null;

        // The aircraft joins the transition at the first of its fixes on the aircraft's own route, never back at the
        // transition's first fix (AIM 5-4-6.a/b); an AT or DCT fix in the clearance names the entry itself.
        if ((transition is not null) && (cmd.AtFix is null) && !hasDctFix)
        {
            approachFixes = TrimToNavRouteConnection(approachFixes, aircraft);
        }

        // The vector the aircraft is on is the angle an implied-PTAC intercept is judged against, so
        // it is captured here — with the flag derived from the same read — and not after
        // ClearExistingPhases, which can drop the assigned heading before the clearance does.
        MagneticHeading? interceptHeading = aircraft.Targets.AssignedMagneticHeading;
        bool isOnAssignedHeading = interceptHeading is not null;
        // A usable vector holds its heading to the final course: no course reversal; only crossings ahead of the join are flown
        // (AIM 5-4-9.a).
        CappVector vector = JudgeCappVector(
            cmd,
            aircraft,
            finalCourse,
            facResult.AnchorOr(new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude))
        );

        // A transition that ends with HF/HM/HA carries a hold-in-lieu of procedure turn at
        // the IAF. The deferred path stores fixes in NavigationRoute as a plain sequence,
        // which cannot express a holding pattern, so we force immediate activation and let
        // the immediate path insert a HoldingPatternPhase (mirroring JAPP).
        bool transitionHasHilpt =
            !vector.Usable
            && transition is not null
            && transition.Legs.Any(l => l.PathTerminator is CifpPathTerminator.HF or CifpPathTerminator.HM or CifpPathTerminator.HA);

        // Procedure turn (PI leg) — engage per AIM 5-4-9.1 unless an exclusion applies.
        // Three positive triggers:
        //   (1) selected transition contains the PI leg — aircraft is naturally entering
        //       the published course-reversal route (e.g. arriving at CCR after DCT or via
        //       a STAR that drops the aircraft at the PT anchor).
        //   (2) controller's DCT fix matches the PT anchor — explicit "go to the PT fix
        //       and shoot the approach" intent in compound CAPP-DCT form.
        //   (3) instantaneous intercept angle > 90° AND the aircraft is on a transition path
        //       (not following the full published common-leg sequence). When transition is
        //       null the aircraft flies the common legs from the start — the published
        //       feeder course delivers alignment regardless of current heading, so the
        //       instantaneous-heading check would be a false positive (e.g. an aircraft
        //       crossing the IAF heading away from the FAF will turn back through HUKVI
        //       on the published 191° leg long before reaching the FAF).
        // Negative exclusion: NoPT transition. AIM 5-4-9.1 exempts aircraft on a published
        // NoPT feeder (the chart guarantees the geometry); skip PT and let approach
        // navigation deliver the aircraft inbound naturally.
        bool transitionContainsPi = transition is not null && transition.Legs.Any(l => l.PathTerminator == CifpPathTerminator.PI);
        bool transitionIsNoPt = transition is not null && transition.IsNoPt;
        bool dctMatchesPtAnchor =
            cmd.DctFix is not null
            && procedure.ProcedureTurnLeg is not null
            && procedure.ProcedureTurnLeg.FixIdentifier.Equals(cmd.DctFix, StringComparison.OrdinalIgnoreCase);
        // A usable assigned heading is the one the intercept is judged from, as a visual join judges it.
        double interceptAngleDeg = vector.Join.Heading.AbsAngleTo(finalCourse);
        bool interceptTooSteep = interceptAngleDeg > 90.0 && transition is not null;
        bool needsProcedureTurn =
            !vector.Usable
            && procedure.ProcedureTurnLeg is not null
            && !transitionIsNoPt
            && (transitionContainsPi || dctMatchesPtAnchor || interceptTooSteep);

        // Deferred approach: when the STAR delivers to a transition connecting fix,
        // store the clearance as pending and append approach fixes to the nav route.
        // The aircraft continues flying its STAR; approach phases activate when the
        // route empties (aircraft reaches the last approach fix via normal navigation).
        // "AT <fix> CAPP" defers the same way when the AT fix is already in the nav route
        // — the AT is redundant since the STAR already delivers there.
        // DCT always activates immediately (it implies leaving the STAR route).
        if (transition is not null && !hasDctFix && !isOnAssignedHeading && !transitionHasHilpt && !needsProcedureTurn)
        {
            List<ApproachFix> trimmedFixes = TrimToNavRouteConnection(approachFixes, aircraft);
            string connectingFix = trimmedFixes.Count > 0 ? trimmedFixes[0].Name : "";

            // AT fix must match the connecting fix (or no AT fix at all) for deferred path
            bool atFixMatchesConnection = cmd.AtFix is null || connectingFix.Equals(cmd.AtFix, StringComparison.OrdinalIgnoreCase);

            if (trimmedFixes.Count > 0 && atFixMatchesConnection && NavRouteContainsFix(aircraft, connectingFix))
            {
                ApproachClearance clearance = BuildClearance(procedure, transition, airport, facResult, approachRunway, cmd.Force);

                // Re-cleared for the same approach once already established on it: keep the prior connecting fix so the
                // approach's altitudes stay in force rather than waiting for the next approach fix on the route.
                bool reclearedEstablished =
                    (aircraft.Approach.PendingClearance is { } prior)
                    && prior.Clearance.ApproachId.Equals(procedure.ApproachId, StringComparison.OrdinalIgnoreCase)
                    && prior.Clearance.AirportCode.Equals(airport, StringComparison.OrdinalIgnoreCase)
                    && AltitudeRestrictionInForce.PendingApproachEstablished(aircraft);
                aircraft.Approach.PendingClearance = new PendingApproachInfo
                {
                    Clearance = clearance,
                    AssignedRunway = approachRunway,
                    ConnectingFix = reclearedEstablished ? aircraft.Approach.PendingClearance!.ConnectingFix : connectingFix,
                };
                aircraft.Procedure.SetDestinationRunway(approachRunway.Designator, fromStar: false);

                // Append approach fixes after the connecting fix in the NavigationRoute
                AppendApproachFixesToNavRoute(aircraft, trimmedFixes);

                return new CommandResult(true, FallbackRsp("Cleared", procedure, cmd.Force));
            }
        }

        // --- Immediate approach activation ---

        // Clear existing phases
        ClearExistingPhases(aircraft);

        ApproachClearance immClearance = BuildClearance(procedure, transition, airport, facResult, approachRunway, cmd.Force);

        aircraft.Phases = new PhaseList { AssignedRunway = approachRunway, ActiveApproach = immClearance };
        aircraft.ClearLiftoffForApproachClearance();
        aircraft.Procedure.SetDestinationRunway(approachRunway.Designator, fromStar: false);

        // Clear assigned heading — approach takes over steering
        aircraft.Targets.AssignedMagneticHeading = null;

        bool hasAtOrDctFix = cmd.AtFix is not null || hasDctFix;
        bool hasNavRoute = aircraft.Targets.NavigationRoute.Count > 0;

        // Implied PTAC: no AT/DCT fix, aircraft is on vectors (no nav route, on assigned
        // heading) → intercept on present heading. A usable vector holds its heading to the final
        // course even with a route (a CFIX puts one there); the route's crossings at approach fixes
        // the vector still reaches are flown after the intercept. Any other aircraft with a navigation
        // route is navigating direct to a fix, so CAPP builds the published procedure (and engages
        // course reversal if needed).
        if (vector.Usable || (!hasAtOrDctFix && isOnAssignedHeading && !hasNavRoute))
        {
            List<ApproachFix>? fixesAhead = vector.Usable ? FixesAheadOfIntercept(approachFixes, aircraft, vector, transmissionId) : null;
            aircraft.Targets.NavigationRoute.Clear();

            // The intercept's threshold is the landing threshold: its distance is scored against the
            // approach gate, which the P/CG measures from there.
            LatLon interceptThreshold = LandingThreshold.Resolve(approachRunway, aircraft.Ground.Layout);

            if (cmd.CrossFixAltitude is { } interceptCxAlt && interceptCxAlt > 0)
            {
                aircraft.Targets.TargetAltitude = interceptCxAlt;
                aircraft.Targets.AssignedAltitude = interceptCxAlt;
                aircraft.NoteControllerAltitudeCommand();
            }

            var intercept = new InterceptCoursePhase
            {
                FinalApproachCourse = finalCourse,
                ThresholdLat = interceptThreshold.Lat,
                ThresholdLon = interceptThreshold.Lon,
                ApproachId = immClearance.ApproachId,
                AssignedInterceptHeading = interceptHeading,
                ForcedIntercept = cmd.Force,
                // A usable vector joins the course at its cut rather than busting through, as a JLOC does.
                RelaxedJoin = vector.Usable,
                ReportsOvershoot = vector.Usable,
                TimeoutSeconds = vector.TimeoutSeconds,
            };
            AdviseSteepVectoredCut(aircraft, vector, immClearance.ApproachId, approachRunway);
            AddVectoredChain(aircraft.Phases, intercept, fixesAhead, aircraft.AircraftType);

            StartPhases(aircraft);
            return new CommandResult(true, FallbackRsp("Cleared", procedure, cmd.Force));
        }

        // Rich CAPP forms: the AT or DCT fix is the entry
        approachFixes = WithClearanceEntryFix(approachFixes, cmd);

        // Apply crossing fix altitude if specified
        if (cmd.CrossFixAltitude is { } cxAlt && cxAlt > 0)
        {
            aircraft.Targets.TargetAltitude = cxAlt;
            aircraft.Targets.AssignedAltitude = cxAlt;
            aircraft.NoteControllerAltitudeCommand();
        }

        // Procedure turn: insert PT phase BEFORE approach navigation. The PT flies the aircraft to its fix and
        // back inbound, so approach navigation then flies the common route (each fix with its own step-down and
        // role), from the first fix still ahead of the aircraft on the inbound course.
        ProcedureTurnPhase? cappProcedureTurn = null;
        if (needsProcedureTurn && procedure.ProcedureTurnLeg is { } cappPiLeg)
        {
            cappProcedureTurn = BuildProcedureTurnPhase(cappPiLeg, procedure, leadTransition: null, approachRunway.AirportId, finalCourse);
            if (cappProcedureTurn is not null)
            {
                approachFixes = BuildApproachFixes(procedure);
                aircraft.Phases.Add(cappProcedureTurn);
                ApproachAltitudeHold.HoldAssignedOrPresentAltitude(aircraft);
            }
        }

        approachFixes = CarryControllerCrossings(approachFixes, aircraft.Targets.NavigationRoute, transmissionId);

        // Hold-in-lieu of procedure turn: when the chosen transition includes a hold leg
        // (HF/HM/HA), a one-circuit HoldingPatternPhase at the IAF. The aircraft flies the
        // entry fixes to the hold fix (e.g. MOD → ZELAT), the hold phase takes over there
        // (one circuit course-reversal), then the fixes past it and FinalApproachPhase.
        // Skipped when a PI procedure turn is already engaged (PT and HILPT are mutually
        // exclusive on real procedures).
        HoldingPatternPhase? cappHold = null;
        if (cappProcedureTurn is null && transitionHasHilpt && procedure.HoldInLieuLeg is { } cappHoldLeg)
        {
            CifpLeg? holdNavaidLeg = HoldInLieuNavaidLeg(procedure, cappHoldLeg);
            cappHold = BuildHoldInLieuPhase(cappHoldLeg, holdNavaidLeg, approachFixes, approachRunway.AirportId, finalCourse);
        }

        AddNavigationAndHold(aircraft.Phases, approachFixes, cappHold, cappProcedureTurn?.InboundJoin);

        aircraft.Phases.Add(new FinalApproachPhase());
        bool isHeliApch = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
        aircraft.Phases.Add(isHeliApch ? new HelicopterLandingPhase() : new LandingPhase());

        StartPhases(aircraft);

        return new CommandResult(true, FallbackRsp("Cleared", procedure, cmd.Force));
    }

    /// <summary>
    /// The pilot's refusal of a CAPP direct to the final approach fix that is not also an initial approach fix, when the turn
    /// there onto the final approach course exceeds 90°: from a FAF the approach is flown straight in, with no course reversal
    /// (AIM 5-4-9.b.1), and a turn that steep cannot be (judged on the 7110.65 4-8-1.d intercept geometry, FIG 4-8-1), so the
    /// pilot asks for vectors. The turn is the difference between the true course from the aircraft to the fix and
    /// <paramref name="finalCourse"/>. Null for a forced clearance (CAPPF, which captures the final regardless of angle), when
    /// the clearance names no DCT fix, the fix is not that FAF, or the turn is 90° or less.
    /// </summary>
    private static CommandResult? RefuseStraightInFromPresentPosition(
        ClearedApproachCommand cmd,
        AircraftState aircraft,
        CifpApproachProcedure procedure,
        TrueHeading finalCourse
    )
    {
        if (cmd.Force || (cmd.DctFix is not { } fix) || (cmd.DctFixLat is not { } lat) || (cmd.DctFixLon is not { } lon))
        {
            return null;
        }

        if (!IsStraightInOnlyFaf(procedure, fix))
        {
            return null;
        }

        double turnDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(aircraft.Position, new LatLon(lat, lon)), finalCourse.Degrees);
        if (turnDeg <= 90.0)
        {
            return null;
        }

        const string reason = "straight-in from present position, request vectors";
        return new CommandResult(false, "Unable, " + reason) { PilotUnable = PilotResponder.BuildUnable(aircraft, reason) };
    }

    /// <summary>
    /// Whether <paramref name="fix"/> is a final approach fix flown only straight in: some leg codes it 'F' (FAF) in the raw
    /// ARINC 424 waypoint description (<see cref="CifpLeg.FixRoleCode"/>), no leg codes it 'A', 'C' or 'D' (an IAF, alone or
    /// with another role), and it anchors neither the procedure turn nor the hold-in-lieu.
    /// </summary>
    private static bool IsStraightInOnlyFaf(CifpApproachProcedure procedure, string fix)
    {
        if (IsLegAt(procedure.ProcedureTurnLeg, fix) || IsLegAt(procedure.HoldInLieuLeg, fix))
        {
            return false;
        }

        List<CifpLeg> named = [.. procedure.CommonLegs.Concat(procedure.Transitions.Values.SelectMany(t => t.Legs)).Where(l => IsLegAt(l, fix))];
        return named.Any(l => l.FixRoleCode == 'F') && !named.Any(l => l.FixRoleCode is 'A' or 'C' or 'D');
    }

    private static bool IsLegAt(CifpLeg? leg, string fix) => (leg is not null) && fix.Equals(leg.FixIdentifier, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>JAPP</c>/<c>JAPPF</c>, <c>CAPPSI</c> or <c>JAPPSI</c>, read back as that command's canonical type
    /// (<see cref="CommandDescriber.ToCanonicalType"/>), given in transmission <paramref name="transmissionId"/> as for
    /// <see cref="TryClearedApproach"/>.
    /// </summary>
    public static CommandResult TryJoinApproach(ParsedCommand cmd, AircraftState aircraft, int transmissionId)
    {
        (string approachId, string? airportCode, bool force, bool straightIn) = cmd switch
        {
            JoinApproachCommand japp => (japp.ApproachId, japp.AirportCode, japp.Force, false),
            ClearedApproachStraightInCommand cappsi => (cappsi.ApproachId, cappsi.AirportCode, false, true),
            JoinApproachStraightInCommand jappsi => (jappsi.ApproachId, jappsi.AirportCode, false, true),
            _ => throw new ArgumentException($"Not a join or straight-in approach clearance: {cmd}", nameof(cmd)),
        };
        CanonicalCommandType readbackType = CommandDescriber.ToCanonicalType(cmd);
        ResolvedApproach resolved = ResolveApproach(approachId, airportCode, aircraft);
        CommandResult joined = WithApproachReadback(
            TryJoinApproachCore(force, straightIn, aircraft, resolved, transmissionId),
            readbackType,
            resolved,
            force,
            approach => JoinApproachReadback(readbackType, approach)
        );
        return AttachProcedureSourceAdvisory(joined, resolved);
    }

    private static CommandResult TryJoinApproachCore(
        bool force,
        bool straightIn,
        AircraftState aircraft,
        ResolvedApproach resolved,
        int transmissionId
    )
    {
        if (!resolved.Success)
        {
            return new CommandResult(false, resolved.Error);
        }

        (CifpApproachProcedure? procedure, RunwayInfo? approachRunway, string? airport) = resolved;

        // Cancel existing speed restrictions per 7110.65 §5-7-1.d
        CancelSpeedsForApproachClearance(aircraft);
        RestateStandingInTrailReduction(aircraft);

        FinalApproachCourseResult facResult = FinalApproachCourseExtractor.Extract(procedure, approachRunway, NavigationDatabase.Instance);
        TrueHeading finalCourse = facResult.Course;

        // Build approach fix sequence, selecting best transition if available
        CifpTransition? transition = SelectBestTransition(procedure, aircraft);
        List<ApproachFix> approachFixes = transition is not null
            ? BuildApproachFixesWithTransition(transition, procedure)
            : BuildApproachFixes(procedure);

        // For JAPP: the approach fix the aircraft proceeds to on its route (or holds a crossing at), else the nearest IAF/IF
        List<ApproachFix> trimmedFixes = JoinEntryFixes(approachFixes, aircraft);

        // Hold-in-lieu: if procedure has one and NOT straight-in, insert hold
        bool needsHold = procedure.HasHoldInLieu && !straightIn;

        // Procedure turn (PI). For non-straight-in joins, engage per AIM 5-4-9.1 when the
        // published procedure has a PT and the aircraft is entering via the PI-bearing
        // transition or the geometry forces it — unless on a NoPT feeder. For straight-in
        // (CAPPSI/JAPPSI), reject when the intercept is too steep AND a course reversal is
        // published — controller asked to skip a maneuver the geometry actually requires.
        bool jappTransitionContainsPi = transition is not null && transition.Legs.Any(l => l.PathTerminator == CifpPathTerminator.PI);
        bool jappTransitionIsNoPt = transition is not null && transition.IsNoPt;
        double japInterceptAngle = JudgedJoinHeading(
            aircraft,
            finalCourse,
            facResult.AnchorOr(new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude))
        )
            .Heading.AbsAngleTo(finalCourse);
        bool japInterceptTooSteep = japInterceptAngle > 90.0;
        if (straightIn && japInterceptTooSteep && (procedure.ProcedureTurnLeg is not null || procedure.HasHoldInLieu))
        {
            return new CommandResult(
                false,
                $"Unable straight-in {procedure.ApproachId}: intercept angle {japInterceptAngle:F0}° exceeds 90° and a course reversal is published. "
                    + "Request vectors to final or clear for full approach."
            );
        }
        bool jappNeedsProcedureTurn =
            !straightIn && procedure.ProcedureTurnLeg is not null && !jappTransitionIsNoPt && (jappTransitionContainsPi || japInterceptTooSteep);

        // Clear assigned heading — approach takes over steering
        aircraft.Targets.AssignedMagneticHeading = null;

        // Clear existing phases
        ClearExistingPhases(aircraft);

        List<ApproachFix> missedFixes = BuildMissedApproachFixes(procedure, approachRunway);
        int? turnTriggerFt = GetMissedApproachTurnTriggerFt(procedure, missedFixes);

        var clearance = new ApproachClearance
        {
            TransitionName = transition?.Name,
            ApproachId = procedure.ApproachId,
            AirportCode = airport,
            RunwayId = procedure.Runway!,
            FinalApproachCourse = finalCourse,
            FinalApproachAnchorLat = facResult.AnchorLat,
            FinalApproachAnchorLon = facResult.AnchorLon,
            StraightIn = straightIn,
            Procedure = procedure,
            MissedApproachFixes = missedFixes,
            MissedApproachTurnTriggerFt = turnTriggerFt,
            MissedApproachFirstLegCourse = (turnTriggerFt is null) ? null : GetMissedApproachFirstLegCourse(procedure, approachRunway),
            MissedApproachFinalHeading = GetMissedApproachFinalHeading(procedure, approachRunway),
            MapHold = ExtractMissedApproachHold(procedure),
            MapAltitudeFt = ExtractMapAltitude(procedure),
            MapDistanceNm = ExtractMapDistance(procedure, approachRunway),
            Force = force,
        };

        aircraft.Phases = new PhaseList { AssignedRunway = approachRunway, ActiveApproach = clearance };
        aircraft.ClearLiftoffForApproachClearance();
        aircraft.Procedure.SetDestinationRunway(approachRunway.Designator, fromStar: false);

        // Insert procedure turn (PI) if needed — approach navigation then flies the common route from the first
        // fix still ahead on the inbound course (as for CAPP above).
        ProcedureTurnPhase? jappProcedureTurn = null;
        if (jappNeedsProcedureTurn && procedure.ProcedureTurnLeg is { } japPiLeg)
        {
            jappProcedureTurn = BuildProcedureTurnPhase(japPiLeg, procedure, leadTransition: null, approachRunway.AirportId, finalCourse);
            if (jappProcedureTurn is not null)
            {
                trimmedFixes = BuildApproachFixes(procedure);
                aircraft.Phases.Add(jappProcedureTurn);
                ApproachAltitudeHold.HoldAssignedOrPresentAltitude(aircraft);
            }
        }

        trimmedFixes = CarryControllerCrossings(trimmedFixes, aircraft.Targets.NavigationRoute, transmissionId);

        // Hold-in-lieu if needed (skipped when a PT is already engaged), flown on reaching its fix as for CAPP
        HoldingPatternPhase? jappHold = null;
        if (jappProcedureTurn is null && needsHold && procedure.HoldInLieuLeg is { } holdLeg)
        {
            CifpLeg? holdNavaidLeg = HoldInLieuNavaidLeg(procedure, holdLeg);
            jappHold = BuildHoldInLieuPhase(holdLeg, holdNavaidLeg, trimmedFixes, approachRunway.AirportId, finalCourse);
        }

        AddNavigationAndHold(aircraft.Phases, trimmedFixes, jappHold, jappProcedureTurn?.InboundJoin);

        aircraft.Phases.Add(new FinalApproachPhase());
        bool isHeliApch = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
        aircraft.Phases.Add(isHeliApch ? new HelicopterLandingPhase() : new LandingPhase());

        StartPhases(aircraft);

        return new CommandResult(true, FallbackRsp(straightIn ? "Cleared straight-in" : "Join", procedure, force));
    }

    /// <summary>
    /// The pilot's readback of a PTAC the handler clears, with the variant set and captures of its shape when it has one; null
    /// when the resolved approach is of a type no readback names, which leaves the readback to the verbalizer.
    /// </summary>
    private static HandlerReadback? PtacHandlerReadback(
        PositionTurnAltitudeClearanceCommand cmd,
        CifpApproachProcedure procedure,
        PtacHeading resolvedHeading,
        PtacAltitude readbackAltitude
    )
    {
        if (ApproachReadbackName.ForProcedure(procedure) is not { } approach)
        {
            return null;
        }

        MagneticHeading? heading = resolvedHeading.FromPh ? null : new MagneticHeading(resolvedHeading.Heading);
        var readback = new HandlerReadback(
            CommandDescriber.ToCanonicalType(cmd),
            PtacReadback(heading, resolvedHeading.Direction, readbackAltitude, approach)
        );
        return PtacVariants(resolvedHeading.Direction, heading, readbackAltitude, ApproachReadbackName.SpokenParts(procedure)) is { } variants
            ? readback with
            {
                Variants = variants.Set,
                Captures = variants.Captures,
            }
            : readback;
    }

    public static CommandResult TryPtac(PositionTurnAltitudeClearanceCommand cmd, AircraftState aircraft)
    {
        if (FlightCommandHandler.RefuseAboveCeiling(aircraft, cmd.Altitude) is { } aboveCeiling)
        {
            return aboveCeiling;
        }

        ResolvedApproach resolved = ResolveApproach(cmd.ApproachId, null, aircraft);
        if (!resolved.Success)
        {
            return new CommandResult(false, resolved.Error);
        }

        (CifpApproachProcedure? procedure, RunwayInfo? approachRunway, string? airport) = resolved;

        FinalApproachCourseResult facResult = FinalApproachCourseExtractor.Extract(procedure, approachRunway, NavigationDatabase.Instance);
        TrueHeading finalCourse = facResult.Course;

        // Resolve heading: explicit, the assigned heading PH keeps in force, or present (7110.65 §5-9-4)
        PtacHeading resolvedHeading = ResolvePtacHeading(cmd, aircraft);
        int heading = resolvedHeading.Heading;
        // Resolve altitude before anything clears the via state it reads
        int altitude = ResolvePtacAltitude(cmd, aircraft);
        // Read back against the altitude the aircraft is at before the clearance changes its targets; a PA altitude is the
        // one it keeps, so it is always "maintain"
        HandlerReadback? readback = PtacHandlerReadback(
            cmd,
            procedure,
            resolvedHeading,
            new PtacAltitude(altitude, cmd.Altitude is null ? null : aircraft.Altitude)
        );

        ApplyPtacTargets(aircraft, resolvedHeading, altitude);

        // Clear existing phases
        ClearExistingPhases(aircraft);

        List<ApproachFix> missedFixes = BuildMissedApproachFixes(procedure, approachRunway);
        int? turnTriggerFt = GetMissedApproachTurnTriggerFt(procedure, missedFixes);

        var clearance = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = procedure.ApproachId,
            AirportCode = airport,
            RunwayId = procedure.Runway!,
            FinalApproachCourse = finalCourse,
            FinalApproachAnchorLat = facResult.AnchorLat,
            FinalApproachAnchorLon = facResult.AnchorLon,
            Procedure = procedure,
            MissedApproachFixes = missedFixes,
            MissedApproachTurnTriggerFt = turnTriggerFt,
            MissedApproachFirstLegCourse = (turnTriggerFt is null) ? null : GetMissedApproachFirstLegCourse(procedure, approachRunway),
            MissedApproachFinalHeading = GetMissedApproachFinalHeading(procedure, approachRunway),
            MapHold = ExtractMissedApproachHold(procedure),
            MapAltitudeFt = ExtractMapAltitude(procedure),
            MapDistanceNm = ExtractMapDistance(procedure, approachRunway),
            Force = cmd.Forced,
        };

        aircraft.Phases = new PhaseList { AssignedRunway = approachRunway, ActiveApproach = clearance };
        aircraft.ClearLiftoffForApproachClearance();
        aircraft.Procedure.SetDestinationRunway(approachRunway.Designator, fromStar: false);

        // The intercept's threshold is the landing threshold: its distance is scored against the
        // approach gate, which the P/CG measures from there.
        LatLon interceptThreshold = LandingThreshold.Resolve(approachRunway, aircraft.Ground.Layout);

        aircraft.Phases.Add(
            new InterceptCoursePhase
            {
                FinalApproachCourse = finalCourse,
                ThresholdLat = interceptThreshold.Lat,
                ThresholdLon = interceptThreshold.Lon,
                ApproachId = clearance.ApproachId,
                AssignedInterceptHeading = new MagneticHeading(heading),
                ForcedIntercept = cmd.Forced,
                TimeoutSeconds = VectoredInterceptTimeoutSeconds(
                    aircraft,
                    new MagneticHeading(heading),
                    finalCourse,
                    facResult.AnchorOr(interceptThreshold)
                ),
            }
        );
        aircraft.Phases.Add(new FinalApproachPhase());
        bool isHeliApch = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
        aircraft.Phases.Add(isHeliApch ? new HelicopterLandingPhase() : new LandingPhase());

        StartPhases(aircraft);

        string ptacMessage = readback is { } handler
            ? PtacRsp(handler.Speech, resolvedHeading.FromPh ? heading : null, cmd.Forced)
            : PtacFallbackRsp(cmd, resolvedHeading, altitude, procedure);
        return new CommandResult(true, ptacMessage) { PilotReadback = readback };
    }

    /// <summary>
    /// The RSP of a PTAC: its readback's words, with the heading a present-heading (<c>PH</c>) clearance resolves kept as an
    /// RPO-only parenthetical right after <see cref="PresentHeadingWords"/>, and the force marker trailing.
    /// </summary>
    /// <param name="readback">The readback the handler built.</param>
    /// <param name="presentHeading">The heading a <c>PH</c> clearance flies, or null when the controller typed one.</param>
    /// <param name="forced">Whether the clearance was forced.</param>
    /// <returns>The RSP text.</returns>
    private static string PtacRsp(PilotSpeechText readback, int? presentHeading, bool forced)
    {
        string text = readback.Terminal;
        if ((presentHeading is { } heading) && text.StartsWith(PresentHeadingWords, StringComparison.Ordinal))
        {
            text = $"{PresentHeadingWords} ({heading:000}){text[PresentHeadingWords.Length..]}";
        }

        return RspText(text, forced);
    }

    /// <summary>
    /// The RSP of a PTAC whose resolved approach no readback names: "Turn left heading 240, maintain 3000, cleared I28R
    /// approach, runway 28R", with the force marker trailing.
    /// </summary>
    /// <param name="cmd">The PTAC.</param>
    /// <param name="heading">The heading and direction it flies.</param>
    /// <param name="altitude">The altitude it clears to maintain.</param>
    /// <param name="procedure">The resolved approach.</param>
    /// <returns>The RSP text.</returns>
    private static string PtacFallbackRsp(
        PositionTurnAltitudeClearanceCommand cmd,
        PtacHeading heading,
        int altitude,
        CifpApproachProcedure procedure
    )
    {
        string verb = heading.FromPh ? "Fly" : "Turn";
        string lead = heading.Direction is { } direction ? $"{verb} {TurnWord(direction)}" : verb;
        string runway = RunwayIdentifier.ToDisplayDesignator(procedure.Runway ?? "");
        return $"{lead} heading {heading.Heading:000}, maintain {altitude}, cleared {procedure.ApproachId} approach, runway {runway}"
            + (cmd.Forced ? " (forced)" : "");
    }

    /// <summary>
    /// A PTAC's heading, altitude and speed targets: the speed restriction cancelled (7110.65 §5-7-1.d), the heading set at
    /// once and turned the way the controller said when a direction was given, and the altitude made the new assigned
    /// altitude, cancelling the earlier vertical clearance as CM/DM do.
    /// </summary>
    private static void ApplyPtacTargets(AircraftState aircraft, PtacHeading resolvedHeading, int altitude)
    {
        CancelSpeedsForApproachClearance(aircraft);
        RestateStandingInTrailReduction(aircraft);

        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.TargetTrueHeading = new MagneticHeading(resolvedHeading.Heading).ToTrue(aircraft.Declination);
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(resolvedHeading.Heading);
        if (resolvedHeading.Direction is { } direction)
        {
            aircraft.Targets.PreferredTurnDirection = direction;
        }
        else if (!resolvedHeading.KeepTurnDirection)
        {
            aircraft.Targets.PreferredTurnDirection = null;
        }

        aircraft.Targets.TargetAltitude = altitude;
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.AltitudeFloor = null;
        aircraft.Targets.AltitudeCeiling = null;
        aircraft.NoteControllerAltitudeCommand();
        FlightCommandHandler.CancelViaClearances(aircraft);
        aircraft.Procedure.IsExpediting = false;
    }

    /// <summary>
    /// The heading a PTAC intercepts on (7110.65 §5-9-4). An explicit heading argument is used as
    /// given. <c>PH</c> means "no new vector": while an assigned heading is in force and the aircraft
    /// is still steering to it — on no navigation route, and its heading target is that vector rather
    /// than a hold, procedure or pattern leg — the assigned heading stays in force, still turning to
    /// it or already on it, and its turn direction stands so a long-way turn is not reversed.
    /// Otherwise (direct, route, procedure, hold, or no assigned heading at all) PH takes the present
    /// heading.
    /// </summary>
    private static PtacHeading ResolvePtacHeading(PositionTurnAltitudeClearanceCommand cmd, AircraftState aircraft)
    {
        if (cmd.MagneticHeading is { } explicitHeading)
        {
            return new PtacHeading((int)Math.Round(explicitHeading.Degrees), cmd.Direction, FromPh: false, KeepTurnDirection: false);
        }

        if (SteeringAssignedHeading(aircraft) is { } steeringHeading)
        {
            return new PtacHeading((int)Math.Round(steeringHeading.Degrees), Direction: null, FromPh: true, KeepTurnDirection: true);
        }

        return new PtacHeading((int)Math.Round(aircraft.MagneticHeading.Degrees), Direction: null, FromPh: true, KeepTurnDirection: false);
    }

    /// <summary>
    /// The altitude a PTAC clears the aircraft to maintain. An explicit altitude argument is used as
    /// given. <c>PA</c> keeps the altitude still assigned (7110.65 §4-5-7.h.11 NOTE 1, §5-6-2.d NOTE):
    /// the last assigned altitude, unless a descend via or climb via was issued after it or it is the
    /// bound of a VFR at-or-above/at-or-below restriction. Otherwise
    /// PA is the present altitude rounded to 100 ft toward the direction of travel, so the aircraft
    /// never turns back through an altitude it has left: down while descending, up while climbing
    /// (<see cref="PtacVerticalDirection"/>), to the nearest 100 ft when level. A procedure target is never the assigned
    /// altitude.
    /// </summary>
    private static int ResolvePtacAltitude(PositionTurnAltitudeClearanceCommand cmd, AircraftState aircraft)
    {
        if (cmd.Altitude is { } explicitAltitude)
        {
            return explicitAltitude;
        }

        bool viaInForce = AltitudeRestrictionInForce.ViaClearanceInForce(aircraft);
        // A VFR "at or above" / "at or below" restriction records its bound as AssignedAltitude; a bound is not an altitude to maintain.
        // The pilot's own Class B cap is no controller bound.
        bool vfrBoundInForce = (aircraft.Targets.AltitudeFloor is not null) || (aircraft.ControllerAltitudeCeiling is not null);
        if (!viaInForce && !vfrBoundInForce && (aircraft.Targets.AssignedAltitude is { } assigned))
        {
            return (int)Math.Round(assigned);
        }

        return PresentAltitudeRoundedToTravel(aircraft);
    }

    /// <summary>
    /// The present altitude rounded to 100 ft toward the direction of travel (<see cref="PtacVerticalDirection"/>): down while
    /// descending, up while climbing, to the nearest 100 ft when level, so the aircraft never turns back through an altitude
    /// it has left. A PTAC <c>PA</c> with no altitude still assigned, and a bare <c>PA</c> always.
    /// </summary>
    internal static int PresentAltitudeRoundedToTravel(AircraftState aircraft)
    {
        double hundreds = aircraft.Altitude / 100.0;
        double rounded = PtacVerticalDirection(aircraft) switch
        {
            < 0 => Math.Floor(hundreds),
            > 0 => Math.Ceiling(hundreds),
            _ => Math.Round(hundreds, MidpointRounding.AwayFromZero),
        };
        return (int)(rounded * 100);
    }

    /// <summary>
    /// Which way the aircraft is travelling vertically for <see cref="ResolvePtacAltitude"/>: toward its
    /// altitude target when one is set at least <see cref="PtacTargetDirectionMinFt"/> away, else by its
    /// vertical speed when that is at least <see cref="PtacVerticalSpeedDirectionMinFpm"/> either way,
    /// else level (0). Negative is descending, positive climbing.
    /// </summary>
    private static int PtacVerticalDirection(AircraftState aircraft)
    {
        double present = aircraft.Altitude;
        if (aircraft.Targets.TargetAltitude is { } target && (Math.Abs(target - present) >= PtacTargetDirectionMinFt))
        {
            return Math.Sign(target - present);
        }

        if (Math.Abs(aircraft.VerticalSpeed) >= PtacVerticalSpeedDirectionMinFpm)
        {
            return Math.Sign(aircraft.VerticalSpeed);
        }

        return 0;
    }

    /// <summary>
    /// The assigned heading while the aircraft is still steering to it, else null: a vector is in
    /// force only off any navigation route and while the heading target is that vector (within
    /// <see cref="PtacAssignedHeadingToleranceDeg"/>), since a hold, procedure or pattern leg can own
    /// the heading with the route empty and the last vector still on the books.
    /// </summary>
    private static MagneticHeading? SteeringAssignedHeading(AircraftState aircraft)
    {
        if (aircraft.Targets.AssignedMagneticHeading is not { } assignedHeading || aircraft.Targets.NavigationRoute.Count != 0)
        {
            return null;
        }

        if (aircraft.Targets.TargetTrueHeading is not { } targetHeading)
        {
            return null;
        }

        MagneticHeading targetMagnetic = targetHeading.ToMagnetic(aircraft.Declination);
        return targetMagnetic.IsCloseTo(assignedHeading, PtacAssignedHeadingToleranceDeg) ? assignedHeading : null;
    }

    /// <summary>
    /// <see cref="TryPtac"/>'s heading decision. <paramref name="FromPh"/> is true whenever the
    /// heading came from PH rather than an explicit argument, which drives the "Fly heading" wording. <paramref name="Direction"/>
    /// is the turn direction an explicit heading was given with, or null to fly it the shorter way.
    /// </summary>
    private readonly record struct PtacHeading(int Heading, TurnDirection? Direction, bool FromPh, bool KeepTurnDirection);

    /// <summary>The word a turn direction is said and written with: "left" or "right".</summary>
    private static string TurnWord(TurnDirection direction) => direction == TurnDirection.Left ? "left" : "right";

    public static CommandResult TryClearedVisualApproach(ClearedVisualApproachCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        // CVA is for IFR arrivals being vectored to a visual approach (7110.65 §7-4-3).
        // VFR pattern entry uses a different command set (TPAT etc.) and a different
        // pattern geometry (low altitude, deconflicted). Reject VFR aircraft up front
        // so they don't end up on an IFR-shaped pattern.
        if (aircraft.FlightPlan.IsVfr)
        {
            return new CommandResult(false, "CVA requires an IFR flight plan");
        }

        if ((cmd.RunwayId is null) && (NamedRunwayAtToweredField(cmd, aircraft, ctx) is { } namedRunway))
        {
            cmd = cmd with { RunwayId = namedRunway };
        }

        if ((cmd.RunwayId is null) && (RefuseAirportLevelVisual(cmd, aircraft, ctx) is { } airportLevelRefusal))
        {
            return airportLevelRefusal;
        }

        // Forced CVA (CVAF): the RPO folds the pilot's in-sight report into the visual approach
        // clearance so it need not be reported first. RPO-only, like RFISF/RTISF — a solo
        // student must have the pilot make the report. Force whichever report the acquisition
        // gate below requires: traffic-in-sight when following (§7-4-3.c.2), else field-in-sight.
        if (cmd.Force)
        {
            if (ctx.RefusesRpoOnly)
            {
                return CommandDispatcher.OperatorGuidanceRefusal("CVAF is RPO-only; use RFIS/RTIS in solo training");
            }
            if (cmd.FollowCallsign is not null)
            {
                aircraft.Approach.HasReportedTrafficInSight = true;
                aircraft.Approach.LastReportedTrafficCallsign = cmd.FollowCallsign.ToUpperInvariant();
            }
            else
            {
                aircraft.Approach.HasReportedFieldInSight = true;
                aircraft.PendingObservations.RemoveAll(o => o is FieldAcquisitionObservation);
            }
        }

        // Visual-approach acquisition gate (7110.65 §7-4-3.c; AIM §5-4-23.a): the pilot must
        // have EITHER the preceding traffic in sight (when following) OR the airport in sight
        // (otherwise). Per §7-4-3.c.2 NOTE, a following aircraft need not report the field.
        // RPO can force either report with RTISF/RFISF (or CVAF).
        if (cmd.FollowCallsign is not null)
        {
            if (!aircraft.Approach.HasReportedTrafficInSight)
            {
                return new CommandResult(false, "Traffic not in sight — issue RTIS first")
                {
                    PilotUnable = PilotResponder.BuildUnableTheVisual(aircraft, "negative contact on the traffic"),
                };
            }

            // §7-4-3.c.2: the report must be about THE PRECEDING AIRCRAFT. A still-standing
            // report about different traffic (e.g. a lead that landed, which keeps the report —
            // the pilot still sees it) does not authorize following someone else. Mirrors the
            // bare-FOLLOW identity gate; a null identity (restored state) cannot be verified
            // and is accepted, matching that gate's bare form.
            if (
                aircraft.Approach.LastReportedTrafficCallsign is { } reportedCs
                && !reportedCs.Equals(cmd.FollowCallsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                return new CommandResult(false, $"Traffic in sight was reported for {reportedCs} — issue RTIS {cmd.FollowCallsign} first")
                {
                    PilotUnable = PilotResponder.BuildUnableTheVisual(aircraft, "negative contact on the traffic"),
                };
            }

            // Visual separation — and therefore CVA FOLLOW — is not authorized behind a super
            // (7110.65 §7-4-3.d NOTE, §7-2-1; AIM §5-5-11.2.5). Runs after the CVAF forced
            // block so forcing traffic-in-sight cannot bypass the prohibition.
            if (
                ctx.FindAircraft?.Invoke(cmd.FollowCallsign) is { } lead
                && WakeTurbulenceData.WakeClassForType(lead.AircraftType, AircraftCategorization.Categorize(lead.AircraftType))
                    == WakeTurbulenceData.WakeClass.Super
            )
            {
                return new CommandResult(false, $"Unable, visual separation not authorized behind super {cmd.FollowCallsign}");
            }
        }
        else if (!aircraft.Approach.HasReportedFieldInSight)
        {
            return new CommandResult(false, "Field not in sight — issue RFIS first")
            {
                PilotUnable = PilotResponder.BuildUnableTheVisual(aircraft, "negative field in sight"),
            };
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (!TryResolveApproachAirport(cmd.AirportCode, CommandDispatcher.ResolveAirport(aircraft), out string airport))
        {
            return new CommandResult(false, $"Unknown airport {cmd.AirportCode?.Trim().ToUpperInvariant()}");
        }

        if (string.IsNullOrEmpty(airport))
        {
            return new CommandResult(false, "Cannot determine airport for visual approach");
        }

        if ((cmd.RunwayId ?? PilotChosenVisualRunway(aircraft, airport, ctx)?.Designator) is not { } runwayId)
        {
            return new CommandResult(false, $"Unable, no runway at {airport} long enough to land");
        }

        RunwayInfo? runway = navDb.GetRunway(airport, runwayId);
        if (runway is null)
        {
            return new CommandResult(false, $"Unknown runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} at {airport}");
        }

        RunwayInfo approachRunway = runway.IsActiveEnd(runwayId) ? runway : runway.ForApproach(runwayId);

        // The heading the join is judged from, read once before the clearance nulls the assigned heading: the pattern-entry
        // ceiling gate, the join bands and the downwind test all judge it.
        JoinBasis join = JudgedJoinHeading(
            aircraft,
            approachRunway.TrueHeading,
            new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude)
        );

        // Past the join — beyond the landing threshold, or an angled join inside its intercept point with that point
        // behind the aircraft and no own-heading intercept to fly — the visual is a pattern entry whatever its heading:
        // the ceiling gate and the join bands both judge it. A no-vector angled join whose own heading meets the extended
        // centerline far enough out instead holds that heading and intercepts like a vectored join, outside the ceiling
        // gate. The type's category is read here because the intercept distances are its own.
        LatLon landingThreshold = LandingThreshold.Resolve(approachRunway, ctx.GroundLayout ?? aircraft.Ground.Layout);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        VisualJoin visualJoin = ResolveVisualJoin(aircraft, approachRunway, landingThreshold, join, category);

        // Weather gates. 7110.65 §7-4-3.b / AIM §5-5-11.b.1: no visual approach clearance
        // unless the reported weather is at/above basic-VFR minimums (1000 ft ceiling /
        // 3 SM). GetWeatherForAirport falls back to area weather interpolated from nearby
        // stations, so a field with no station of its own is judged on that (the §7-4-2
        // "reasonable assurance" proxy); only a scenario with no weather at all skips the
        // gate. The wide-angle geometry further requires the deck to clear the 2000 ft AGL
        // IFR downwind it would build, plus a below-bases margin — a sim margin stricter
        // than the regulation (a visual needs only "clear of clouds"), because otherwise
        // the pattern is authored inside the cloud and the AIM §5-5-11.a.3 lost-reference
        // consequence breaks it off immediately. CVAF bypasses both gates (instructor
        // override, consistent with its forced reports).
        if (!cmd.Force && ctx.Weather?.GetWeatherForAirport(airport) is { } metar)
        {
            int? ceilingFt = metar.CeilingFeetAgl;
            double? visSm = metar.VisibilityStatuteMiles;
            if ((ceilingFt is { } ceiling && ceiling < BasicVfrCeilingFt) || (visSm is { } vis && vis < BasicVfrVisibilitySm))
            {
                string ceilingText = ceilingFt is { } c ? $"ceiling {c} ft" : "ceiling not reported";
                string visText = visSm is { } v ? $"{v:0.#} SM" : "visibility not reported";
                return new CommandResult(false, $"Unable, {airport} weather below visual approach minimums ({ceilingText}, {visText})");
            }

            double joinAngleOff = join.Heading.AbsAngleTo(approachRunway.TrueHeading);
            if (
                ((joinAngleOff > MaxJoinAngleDeg(join)) || visualJoin.PastJoin)
                && ceilingFt is { } patternCeiling
                && (patternCeiling < (IfrVisualDownwindAltAglFt + PatternEntryCeilingMarginFt))
            )
            {
                return new CommandResult(false, $"Unable, ceiling {patternCeiling} ft too low for a visual pattern entry — vector for a closer join");
            }
        }

        // Too high to descend from the vector onto the final: the pilot keeps the vector and asks for vectors (AIM 5-4-23).
        if (RefuseVisualJoinTooHigh(cmd, aircraft, approachRunway, visualJoin, category) is { } tooHigh)
        {
            return tooHigh;
        }

        // Cancel speed restrictions per 7110.65 §5-7-1.d
        CancelSpeedsForApproachClearance(aircraft);
        RestateStandingInTrailReduction(aircraft);

        // Clear assigned heading — approach takes over steering
        aircraft.Targets.AssignedMagneticHeading = null;

        // The clearance is predicated on the traffic report (the acquisition gate above) and ClearExistingPhases wipes it
        // as generic approach state, so restore the basis the gate consumed. The report only carries when this clearance
        // actually follows someone. The field-in-sight report survives ClearExistingPhases itself: an approach clearance
        // does not put the field out of sight.
        bool hadTrafficReport = aircraft.Approach.HasReportedTrafficInSight;

        // Clear existing phases
        ClearExistingPhases(aircraft);
        aircraft.Approach.HasReportedTrafficInSight = (cmd.FollowCallsign is not null) && hadTrafficReport;

        var clearance = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = ApproachIds.Visual(runwayId),
            AirportCode = airport,
            RunwayId = runwayId,
            FinalApproachCourse = approachRunway.TrueHeading,
            Procedure = null,
        };

        aircraft.Phases = new PhaseList
        {
            AssignedRunway = approachRunway,
            ActiveApproach = clearance,
            PatternAltitudeFloorFt = PatternAltitudeFloor.Carry(cmd.AtOrAboveFt, aircraft.Phases),
            PatternAltitudeFloorAskedLower = PatternAltitudeFloor.CarryAskedLower(cmd.AtOrAboveFt, aircraft.Phases),
        };
        aircraft.ClearLiftoffForApproachClearance();
        // A new visual clearance starts with no loss of visual reference kept from an earlier one.
        aircraft.Approach.SuppressedVisualLoss = Phases.Tower.AutoGoAroundReasons.None;
        aircraft.Procedure.SetDestinationRunway(approachRunway.Designator, fromStar: false);
        aircraft.Approach.Expected = ApproachIds.Visual(approachRunway.Designator);

        if (cmd.FollowCallsign is not null)
        {
            aircraft.Approach.FollowingCallsign = cmd.FollowCallsign;
        }

        // Within MaxJoinAngleDeg of the final (120° from a usable assigned heading, 90° otherwise) and not past the join the
        // aircraft joins it (straight-in or angled); beyond either, it enters the pattern.
        if (!TryAddVisualJoinToFinal(aircraft, aircraft.Phases, approachRunway, visualJoin, category))
        {
            // Pattern entry: downwind → base → final → landing.
            //
            // IFR visual approach geometry: downwind at ≥2000 ft AGL (separates from
            // standard 1000 ft VFR pattern by 1000+ ft and from 1500 ft VFR-jet pattern
            // by 500 ft). Pattern shape is unconstrained — at altitude there's no
            // conflict with low approaches / departures / arrivals on parallel runways,
            // so we skip the runway-deconfliction step that VFR pattern entry uses.
            // Authored size/altitude overrides also bypassed: those are tuned for VFR.
            PatternDirection direction = CvaPatternEntry.PatternSide(aircraft, approachRunway, cmd.TrafficDirection);

            double ifrPatternAltMsl = approachRunway.AirportElevationFt + IfrVisualDownwindAltAglFt;
            // The circuit keeps this altitude through its rebuilds (MLT/MRT, EXT, PS) without it becoming a commanded one.
            aircraft.Phases.CircuitPatternAltitudeFt = ifrPatternAltMsl;
            // The authored size/altitude are deliberately bypassed above, but the threshold displacement
            // is not an override — it is where the runway's landing surface starts, so the ground runway
            // is still supplied for it.
            GroundRunway? authoredRunway = (ctx.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(approachRunway.Designator);
            PatternWaypoints waypoints = PatternGeometry.Compute(
                new PatternGeometryRequest(approachRunway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = null,
                    AltitudeOverrideFt = ifrPatternAltMsl,
                    AirportRunways = null,
                    AuthoredRunway = authoredRunway,
                    ActiveRunways = ctx.ActiveRunways,
                    Commanded = PatternCommanded.Of(aircraft),
                }
            );

            // The entry itself (YAAT-3799 owner rule): no target behind the aircraft, by case A-D (CvaPatternEntry).
            List<Phase> circuitPhases = CvaPatternEntry.BuildPhases(
                new CvaPatternEntryRequest
                {
                    Aircraft = aircraft,
                    JoinHeading = join.Heading,
                    Waypoints = waypoints,
                    Circuit = new PatternCircuitRequest
                    {
                        Runway = approachRunway,
                        Category = category,
                        AircraftType = aircraft.AircraftType,
                        WindSpeedKt = aircraft.WindSpeedKts,
                        Direction = direction,
                        EntryLeg = PatternEntryLeg.Downwind,
                        TouchAndGo = false,
                        FinalDistanceNm = null,
                        PatternSizeNm = null,
                        AltitudeOverrideFt = ifrPatternAltMsl,
                        AirportRunways = null,
                        AuthoredRunway = authoredRunway,
                        ActiveRunways = ctx.ActiveRunways,
                        Commanded = PatternCommanded.Of(aircraft),
                    },
                }
            );

            foreach (Phase phase in circuitPhases)
            {
                aircraft.Phases.Add(phase);
            }
        }

        StartPhases(aircraft);

        return cmd.RunwayId is null ? AirportLevelVisualCleared(cmd, airport, approachRunway.Designator) : RunwayVisualCleared(cmd, runwayId);
    }

    /// <summary>
    /// The runway a runway-less <c>CVA</c> to a towered field clears the visual to: the runway the controller already named
    /// (<see cref="ControllerNamedRunway"/>), which is what 7110.65 7-4-3.c.4 wants named in a towered clearance, so the
    /// clearance clears the visual to it as bare <c>CAPP</c> does. The pilot does not choose it, so it is not held to the
    /// landability a pilot's own pick is (<see cref="ControllerNamedVisualRunway"/>). Null at an untowered field, with no
    /// runway named, or when the airport is not the destination.
    /// </summary>
    private static string? NamedRunwayAtToweredField(ClearedVisualApproachCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        string destination = CommandDispatcher.ResolveAirport(aircraft);
        if (
            !TryResolveApproachAirport(cmd.AirportCode, destination, out string airport)
            || (airport.Length == 0)
            || !ctx.ToweredAirports.IsTowered(airport)
        )
        {
            return null;
        }

        return ControllerNamedRunway(airport, destination, aircraft.Approach.Expected, aircraft.Procedure.DestinationRunway)?.Designator
            ?? ExpectedInstrumentRunway(airport, destination, aircraft);
    }

    /// <summary>
    /// The runway the aircraft's expected instrument approach serves, when <paramref name="airport"/> is its destination and the
    /// airport publishes that runway: the expected approach names its runway even before an EAPP wrote it to the destination
    /// runway.
    /// </summary>
    private static string? ExpectedInstrumentRunway(string airport, string destination, AircraftState aircraft)
    {
        if (!NavigationDatabase.AirportIdsMatch(airport, destination))
        {
            return null;
        }

        string? runway = GroundCommandHandler.ExpectedApproachRunway(aircraft);
        return (runway is not null) && (NavigationDatabase.Instance.GetRunway(airport, runway) is not null) ? runway : null;
    }

    /// <summary>
    /// The result of a visual clearance to a runway: the RSP in the pilot's readback words (AIM 4-4-7.b, 7110.65 7-4-3.c.4),
    /// "cleared visual approach runway two eight right", then the pattern side and the traffic to follow; the RPO's text names
    /// the callsign where the student's says "the traffic", and the RSP keeps the callsign.
    /// </summary>
    internal static CommandResult RunwayVisualCleared(ClearedVisualApproachCommand cmd, string runwayId)
    {
        (PilotSpeechText readback, IReadOnlyDictionary<string, string> captures) = RunwayVisualReadback(cmd, runwayId);
        return new CommandResult(true, RspText(readback.TerminalForRpo, cmd.Force))
        {
            PilotReadback = new HandlerReadback(CommandDescriber.ToCanonicalType(cmd), readback)
            {
                Variants = PhraseologyRules.VisualApproachClearance,
                Captures = captures,
            },
        };
    }

    /// <summary>
    /// The pilot's readback of a visual clearance to a runway, "cleared visual approach runway two eight right", then the
    /// pattern side and the traffic to follow (the RPO's text names its callsign), and the captures of
    /// <see cref="PhraseologyRules.VisualApproachClearance"/>' rows: <c>{rwy}</c> the spoken runway, <c>{side}</c>,
    /// <c>{follow}</c> and <c>{floor}</c> (the "at or above" clause) the comma-led tail clauses, empty when the clearance has none.
    /// </summary>
    /// <param name="cmd">The visual clearance.</param>
    /// <param name="runwayId">The runway it clears to.</param>
    /// <returns>The canonical readback and the captures.</returns>
    public static (PilotSpeechText Readback, IReadOnlyDictionary<string, string> Captures) RunwayVisualReadback(
        ClearedVisualApproachCommand cmd,
        string runwayId
    )
    {
        string traffic = TrafficSideClause(cmd);
        (string floorTerminal, string floorSpoken) = FloorClause(cmd);
        string spokenRunway = PhraseologyVerbalizer.SpellRunway(runwayId);
        string terminal = $"cleared visual approach runway {PhraseologyVerbalizer.CompactRunway(runwayId)}{traffic}";
        string tts = $"cleared visual approach runway {spokenRunway}{traffic}";
        PilotSpeechText readback = new($"{terminal}{floorTerminal}", $"{tts}{floorSpoken}");
        string followClause = "";
        if (cmd.FollowCallsign is { } follow)
        {
            followClause = ", follow the traffic";
            readback = new PilotSpeechText($"{terminal}{followClause}{floorTerminal}", $"{tts}{followClause}{floorSpoken}")
            {
                RpoTerminal = $"{terminal}, follow {follow}{floorTerminal}",
            };
        }

        var captures = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rwy"] = spokenRunway,
            ["side"] = traffic,
            ["follow"] = followClause,
            ["floor"] = floorSpoken,
        };
        return (readback, captures);
    }

    /// <summary>
    /// The readback's "at or above" clause for a visual clearance with a floor, terminal and spoken (", at or above 2500" /
    /// ", at or above two thousand five hundred"); empty without one.
    /// </summary>
    private static (string Terminal, string Spoken) FloorClause(ClearedVisualApproachCommand cmd) =>
        cmd.AtOrAboveFt is { } floorFt
            ? (
                $", at or above {PhraseologyVerbalizer.CompactAltitude((int)floorFt)}",
                $", at or above {PhraseologyVerbalizer.AltitudeWords((int)floorFt)}"
            )
            : ("", "");

    private static string TrafficSideClause(ClearedVisualApproachCommand cmd) =>
        cmd.TrafficDirection switch
        {
            PatternDirection.Left => ", left traffic",
            PatternDirection.Right => ", right traffic",
            _ => "",
        };

    /// <summary>
    /// The airport-level <c>CVA</c> refusals, checked before any report is forced: a towered field with no runway already
    /// named is refused (7110.65 7-4-3.c.4 allows "cleared visual approach to (airport)" only where no control tower
    /// operates), and following traffic (7-4-3.c.2, c.3, both towered-only) needs a runway. Null when the clearance may
    /// proceed, or when the airport does not resolve (the clearance's own airport checks report that).
    /// </summary>
    private static CommandResult? RefuseAirportLevelVisual(ClearedVisualApproachCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        if (!TryResolveApproachAirport(cmd.AirportCode, CommandDispatcher.ResolveAirport(aircraft), out string airport) || (airport.Length == 0))
        {
            return null;
        }

        if (ctx.ToweredAirports.IsTowered(airport))
        {
            return new CommandResult(false, $"Unable, say the runway for a visual approach to {airport}");
        }

        return cmd.FollowCallsign is null ? null : new CommandResult(false, $"Unable, FOLLOW needs a runway for a visual approach to {airport}");
    }

    /// <summary>
    /// The runway end the pilot takes for "cleared visual approach to (airport)" at an untowered field, first that applies:
    /// the runway the controller already named (<see cref="ControllerNamedVisualRunway"/>); the room's active arrival ends at
    /// the airport (a departure-only one skipped), as on CTAF (AC 90-66B 9.4, 11.2); every end of the airport, by the wind
    /// (AC 90-66B 11.6). Each set is ranked by <see cref="RankLandingEnds"/>, and judged per end: only an end the type can
    /// land on is a candidate. When the wind leaves no end of the airport inside the tailwind limit, the straight-in end
    /// stands. Null when the type can land on no end.
    /// </summary>
    private static RunwayInfo? PilotChosenVisualRunway(AircraftState aircraft, string airport, DispatchContext ctx)
    {
        string destination = CommandDispatcher.ResolveAirport(aircraft);
        string? expected = aircraft.Approach.Expected;
        if (ControllerNamedVisualRunway(airport, destination, expected, aircraft.Procedure.DestinationRunway, aircraft.AircraftType) is { } named)
        {
            return named;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        IEnumerable<RunwayInfo> activeEnds = ctx
            .ActiveRunways.For(airport)
            .Where(r => r.Use != ActiveRunwayUse.Departure)
            .Select(r => navDb.GetRunway(airport, r.Designator))
            .OfType<RunwayInfo>()
            .Where(end => IsLandable(end, aircraft.AircraftType));
        if (RankLandingEnds(activeEnds, aircraft, ctx).FirstOrDefault() is { } active)
        {
            return active;
        }

        List<RunwayInfo> landableEnds =
        [
            .. navDb
                .GetRunways(airport)
                .SelectMany(p => new[] { p.ForApproach(p.Id.End1), p.ForApproach(p.Id.End2) })
                .Where(end => IsLandable(end, aircraft.AircraftType)),
        ];
        return RankLandingEnds(landableEnds, aircraft, ctx).FirstOrDefault()
            ?? landableEnds.OrderBy(end => aircraft.TrueTrack.AbsAngleTo(end.TrueHeading)).FirstOrDefault();
    }

    /// <summary>
    /// <paramref name="ends"/> as the pilot would choose among them, best first. An end whose worst-case tailwind is past
    /// <see cref="RunwayUsabilityGate"/>'s limit (10 kt dry, 5 kt wet) is dropped. In a steady wind of
    /// <see cref="RunwayInUseResolver.CalmWindBelowKt"/> or more, the end with the most headwind (to the knot) comes first,
    /// most nearly into the wind (AC 90-66B 11.6), and the aircraft's track only breaks ties; in calm or variable wind, or
    /// with no wind reported, the end most nearly aligned with the track comes first (a straight-in, AC 90-66B 9.5), then
    /// the longest.
    /// </summary>
    private static List<RunwayInfo> RankLandingEnds(IEnumerable<RunwayInfo> ends, AircraftState aircraft, DispatchContext ctx)
    {
        SurfaceWind? wind = RunwayInUseResolver.SampleWind(ctx.Weather);
        DateTime modelDate = ctx.SessionStartUtc.Date;
        double limit = FacilityRunwayKnowledge.IsWet(ctx.Weather) ? RunwayUsabilityGate.MaxTailwindKtWet : RunwayUsabilityGate.MaxTailwindKtDry;
        SurfaceWind? steadyWind = (wind is { Variable: false } && (wind.EffectiveSpeedKt >= RunwayInUseResolver.CalmWindBelowKt)) ? wind : null;
        return
        [
            .. ends.Where(end => (wind is null) || (wind.WorstTailwindOn(MagneticHeading(end, modelDate)) <= limit))
                .OrderByDescending(end => steadyWind is null ? 0 : Math.Round(steadyWind.HeadwindOn(MagneticHeading(end, modelDate))))
                .ThenBy(end => aircraft.TrueTrack.AbsAngleTo(end.TrueHeading))
                .ThenByDescending(end => end.PavementLengthFt),
        ];
    }

    private static double MagneticHeading(RunwayInfo end, DateTime modelDateUtc) =>
        MagneticDeclination.TrueToMagnetic(end.TrueHeading.Degrees, end.ThresholdLatitude, end.ThresholdLongitude, modelDateUtc);

    /// <summary>
    /// The runway the controller already named for a visual to <paramref name="airport"/>: the expected visual's
    /// (<c>VIS{rwy}</c>), else the destination runway, when <paramref name="airport"/> is the destination; else null.
    /// </summary>
    internal static RunwayInfo? ControllerNamedRunway(string airport, string destinationAirport, string? expectedApproach, string? destinationRunway)
    {
        if (!NavigationDatabase.AirportIdsMatch(airport, destinationAirport))
        {
            return null;
        }

        string? named = ApproachIds.TryParseVisual(expectedApproach, out string? visualRunway) ? visualRunway : destinationRunway;
        return (named is not null) ? NavigationDatabase.Instance.GetRunway(airport, named) : null;
    }

    /// <summary>
    /// <see cref="ControllerNamedRunway"/>, held to the end the type can land on: the pilot's own pick at an untowered field.
    /// </summary>
    internal static RunwayInfo? ControllerNamedVisualRunway(
        string airport,
        string destinationAirport,
        string? expectedApproach,
        string? destinationRunway,
        string aircraftType
    ) =>
        (ControllerNamedRunway(airport, destinationAirport, expectedApproach, destinationRunway) is { } runway) && IsLandable(runway, aircraftType)
            ? runway
            : null;

    private static bool IsLandable(RunwayInfo end, string aircraftType) =>
        RunwayLandability.IsLandable(RunwayLandability.LandingDistanceAvailableFt(NavigationDatabase.Instance, end), aircraftType);

    /// <summary>
    /// The result of an airport-level visual clearance ("cleared visual approach to (airport)", 7110.65 7-4-3.c.4): the RSP is
    /// the readback's words, the runway the pilot picked named as its own intention ("landing runway two nine"), never as a
    /// runway ATC assigned, and a pattern side likewise; the readback speaks the field's name without a trailing "Airport", as
    /// pilots say it on the radio.
    /// </summary>
    private static CommandResult AirportLevelVisualCleared(ClearedVisualApproachCommand cmd, string airport, string runway)
    {
        string traffic = TrafficSideClause(cmd);
        (string floorTerminal, string floorSpoken) = FloorClause(cmd);
        string spokenAirport = SpokenFieldName(airport);
        string spokenRunway = PhraseologyVerbalizer.SpellRunway(runway);
        var readback = new PilotSpeechText(
            $"cleared visual approach to {airport}, landing runway {PhraseologyVerbalizer.CompactRunway(runway)}{traffic}{floorTerminal}",
            $"cleared visual approach to {spokenAirport}, landing runway {spokenRunway}{traffic}{floorSpoken}"
        );
        var captures = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["apt"] = spokenAirport,
            ["rwy"] = spokenRunway,
            ["side"] = traffic,
            ["floor"] = floorSpoken,
        };
        return new CommandResult(true, RspText(readback.Terminal, cmd.Force))
        {
            PilotReadback = new HandlerReadback(CommandDescriber.ToCanonicalType(cmd), readback)
            {
                Variants = PhraseologyRules.AirportVisualApproachClearance,
                Captures = captures,
            },
        };
    }

    private static string SpokenFieldName(string airport)
    {
        const string AirportSuffix = " Airport";
        string name = PhraseologyVerbalizer.SpellAirportName(airport);
        return name.EndsWith(AirportSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^AirportSuffix.Length] : name;
    }

    /// <summary>
    /// <c>EAPP VIS{rwy}</c> (7110.65 4-7-10.d "expect visual approach runway"): resolves the runway from the navigation data,
    /// not CIFP, so a runway with no published approach can be expected too, and writes what the procedure form writes: the
    /// expected approach (<c>VIS</c> + the navdata designator), the destination runway, and the active STAR's runway
    /// transition.
    /// </summary>
    public static CommandResult TryExpectVisualApproach(string runwayId, string? airportCode, AircraftState aircraft)
    {
        if (!TryResolveApproachAirport(airportCode, CommandDispatcher.ResolveAirport(aircraft), out string airport))
        {
            return new CommandResult(false, $"Unknown airport {airportCode?.Trim().ToUpperInvariant()}");
        }

        if (string.IsNullOrEmpty(airport))
        {
            return new CommandResult(false, "Cannot determine airport for approach");
        }

        if (NavigationDatabase.Instance.GetRunway(airport, runwayId) is not { } runway)
        {
            return new CommandResult(false, $"Unknown runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} at {airport}");
        }

        string designator = runway.Designator;
        aircraft.Approach.Expected = ApproachIds.Visual(designator);
        aircraft.Procedure.SetDestinationRunway(designator, fromStar: false);
        NavigationCommandHandler.ExtendActiveStarWithRunwayTransition(
            aircraft,
            designator,
            new ExpectApproachCommand(ApproachIds.Visual(designator), airportCode)
        );
        return new CommandResult(true, $"Expect visual approach runway {RunwayIdentifier.ToDisplayDesignator(designator)}");
    }

    private static (double Lat, double Lon) ComputeInterceptPoint(RunwayInfo runway, double distanceNm)
    {
        // Project back from threshold along the reciprocal of the runway heading
        TrueHeading reciprocal = runway.TrueHeading.ToReciprocal();
        return GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, reciprocal, distanceNm);
    }

    // --- Shared helpers ---

    /// <summary>
    /// The parts of an aircraft's arrival state an approach command resolves against: the airport it falls back to with no
    /// airport code (<see cref="CommandDispatcher.ResolveAirport(AircraftState)"/>), and the expected approach and
    /// destination runway a bare clearance takes. A reader that only asks (a scenario load reading its presets in order)
    /// passes its own, so it never writes the aircraft.
    /// </summary>
    internal readonly record struct ApproachResolutionContext(string FallbackAirport, string? ExpectedApproach, string? DestinationRunway)
    {
        public static ApproachResolutionContext Of(AircraftState aircraft) =>
            new(CommandDispatcher.ResolveAirport(aircraft), aircraft.Approach.Expected, aircraft.Procedure.DestinationRunway);
    }

    /// <summary>
    /// The airport an approach command is for: <paramref name="airportCode"/> when it names one (false when the navigation
    /// data does not know it), else <paramref name="fallbackAirport"/> (the aircraft's destination, else its assigned
    /// runway's airport); empty when none applies.
    /// </summary>
    internal static bool TryResolveApproachAirport(string? airportCode, string fallbackAirport, out string airport)
    {
        if (airportCode is null)
        {
            airport = fallbackAirport;
            return true;
        }

        if (!NavigationDatabase.Instance.TryResolveAirport(airportCode, out string canonical))
        {
            airport = "";
            return false;
        }

        airport = canonical;
        return true;
    }

    internal static ResolvedApproach ResolveApproach(string? approachId, string? airportCode, AircraftState aircraft) =>
        ResolveApproach(approachId, airportCode, aircraft, ApproachResolutionContext.Of(aircraft));

    /// <summary>
    /// <see cref="ResolveApproach(string?, string?, AircraftState)"/> against <paramref name="context"/> in place of the
    /// aircraft's own arrival state; the aircraft still supplies its route and position for disambiguation.
    /// </summary>
    internal static ResolvedApproach ResolveApproach(
        string? approachId,
        string? airportCode,
        AircraftState aircraft,
        ApproachResolutionContext context
    )
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (!TryResolveApproachAirport(airportCode, context.FallbackAirport, out string airport))
        {
            return ResolvedApproach.Fail($"Unknown airport {airportCode?.Trim().ToUpperInvariant()}");
        }

        if (string.IsNullOrEmpty(airport))
        {
            return ResolvedApproach.Fail("Cannot determine airport for approach");
        }

        if (approachId is null)
        {
            return AutoResolveApproach(navDb, airport, aircraft, context);
        }

        List<string> candidates = navDb.ResolveApproachCandidates(airport, approachId);
        if (candidates.Count == 0)
        {
            return ResolvedApproach.Fail($"Unknown approach: {approachId} at {airport}");
        }

        if (candidates.Count == 1)
        {
            return BuildResolved(navDb, airport, candidates[0]);
        }

        return DisambiguateCandidates(navDb, airport, candidates, aircraft, context.ExpectedApproach);
    }

    /// <summary>
    /// Auto-resolve approach when bare CAPP is issued (no approach ID specified).
    /// Uses a 3-tier strategy:
    /// <list type="number">
    /// <item>Try hint sources (ExpectedApproach, DestinationRunway) in order.
    ///        For each, verify candidates exist at the airport. If the aircraft is on a nav route,
    ///        also verify route connectivity — skip disconnected hints.</item>
    /// <item>Auto-discover: enumerate all approaches at the airport, pick one that connects
    ///        to the aircraft's navigation route.</item>
    /// <item>Fail with a clear error if nothing works.</item>
    /// </list>
    /// </summary>
    private static ResolvedApproach AutoResolveApproach(
        NavigationDatabase navDb,
        string airport,
        AircraftState aircraft,
        ApproachResolutionContext context
    )
    {
        HashSet<string> knownFixes = BuildKnownFixes(aircraft);
        bool onNavRoute = aircraft.Targets.HasRouteToFly;

        // Tier 1: try hint sources in priority order
        string?[] sources = [context.ExpectedApproach, context.DestinationRunway];

        foreach (string? source in sources)
        {
            // A visual expectation names no procedure: the destination runway it set is the hint that follows.
            if ((source is null) || ApproachIds.TryParseVisual(source, out _))
            {
                continue;
            }

            List<string> candidates = navDb.ResolveApproachCandidates(airport, source);
            if (candidates.Count == 0)
            {
                continue;
            }

            if (onNavRoute)
            {
                // Verify route connectivity — don't blindly use a disconnected approach
                string? connected = FindConnectedCandidate(navDb, airport, candidates, knownFixes);
                if (connected is not null)
                {
                    return BuildResolved(navDb, airport, connected);
                }
                // No connectivity — try next source
                continue;
            }

            // Being vectored — accept without connectivity check
            if (candidates.Count == 1)
            {
                return BuildResolved(navDb, airport, candidates[0]);
            }

            return DisambiguateCandidates(navDb, airport, candidates, aircraft, context.ExpectedApproach);
        }

        // Tier 2: auto-discover any approach at the airport that connects to the route
        if (onNavRoute)
        {
            IReadOnlyList<CifpApproachProcedure> allApproaches = navDb.GetApproaches(airport);
            foreach (CifpApproachProcedure proc in allApproaches)
            {
                if (HasRouteConnectivity(proc, knownFixes))
                {
                    return BuildResolved(navDb, airport, proc.ApproachId);
                }
            }
        }

        return ResolvedApproach.Fail("No approach connects to the aircraft's route — specify explicitly");
    }

    private static string? FindConnectedCandidate(
        NavigationDatabase navDb,
        string airport,
        IReadOnlyList<string> candidates,
        HashSet<string> knownFixes
    )
    {
        foreach (string candidateId in candidates)
        {
            CifpApproachProcedure? proc = navDb.GetApproach(airport, candidateId);
            if (proc is not null && HasRouteConnectivity(proc, knownFixes))
            {
                return candidateId;
            }
        }

        return null;
    }

    /// <summary>
    /// Disambiguate multiple approach candidates using route connectivity.
    /// Prefers ExpectedApproach if it connects, then first connected candidate, then first overall.
    /// </summary>
    private static ResolvedApproach DisambiguateCandidates(
        NavigationDatabase navDb,
        string airport,
        List<string> candidates,
        AircraftState aircraft,
        string? expectedApproach
    )
    {
        HashSet<string> knownFixes = BuildKnownFixes(aircraft);

        // Priority 1: ExpectedApproach, if it matches one of the candidates and connects
        if (expectedApproach is not null)
        {
            string? expMatch = candidates.FirstOrDefault(c => c.Equals(expectedApproach, StringComparison.OrdinalIgnoreCase));
            if (expMatch is not null)
            {
                CifpApproachProcedure? expProc = navDb.GetApproach(airport, expMatch);
                if (expProc is not null && HasRouteConnectivity(expProc, knownFixes))
                {
                    return BuildResolved(navDb, airport, expMatch);
                }
            }
        }

        // Priority 2: first candidate whose fixes overlap with the aircraft's route
        foreach (string candidateId in candidates)
        {
            CifpApproachProcedure? proc = navDb.GetApproach(airport, candidateId);
            if (proc is not null && HasRouteConnectivity(proc, knownFixes))
            {
                return BuildResolved(navDb, airport, candidateId);
            }
        }

        // No connectivity match — fall back to first candidate (preserves prior behavior)
        return BuildResolved(navDb, airport, candidates[0]);
    }

    private static ResolvedApproach BuildResolved(NavigationDatabase navDb, string airport, string approachId)
    {
        CifpApproachProcedure? procedure = navDb.GetApproach(airport, approachId, out ProcedureSource? procedureSource);
        if (procedure?.Runway is null)
        {
            return ResolvedApproach.Fail($"No runway for approach {approachId}");
        }

        RunwayInfo? runway = navDb.GetRunway(airport, procedure.Runway);
        if (runway is null)
        {
            return ResolvedApproach.Fail($"Unknown runway {RunwayIdentifier.ToDisplayDesignator(procedure.Runway ?? "")} at {airport}");
        }

        RunwayInfo approachRunway = runway.IsActiveEnd(procedure.Runway) ? runway : runway.ForApproach(procedure.Runway);

        return new ResolvedApproach(procedure, approachRunway, airport, procedureSource);
    }

    /// <summary>
    /// Builds the set of fix names from the aircraft's flight plan route and active nav route.
    /// Used for approach connectivity disambiguation.
    /// </summary>
    private static HashSet<string> BuildKnownFixes(AircraftState aircraft)
    {
        var fixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(aircraft.FlightPlan.Route))
        {
            foreach (string token in aircraft.FlightPlan.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int dotIdx = token.IndexOf('.');
                string fixName = dotIdx >= 0 ? token[..dotIdx] : token;
                if (!string.IsNullOrEmpty(fixName))
                {
                    fixes.Add(fixName);
                }
            }
        }

        foreach (NavigationTarget navTarget in aircraft.Targets.NavigationRoute)
        {
            fixes.Add(navTarget.Name);
        }

        return fixes;
    }

    /// <summary>
    /// Checks whether an approach procedure has any fix (in transitions or common legs) that
    /// overlaps with the aircraft's known route fixes. Used for disambiguation when multiple
    /// approach variants match the same shorthand (e.g. I17RX vs I17RZ).
    /// </summary>
    private static bool HasRouteConnectivity(CifpApproachProcedure procedure, HashSet<string> knownFixes)
    {
        foreach (CifpTransition transition in procedure.Transitions.Values)
        {
            foreach (CifpLeg leg in transition.Legs)
            {
                if (!string.IsNullOrEmpty(leg.FixIdentifier) && knownFixes.Contains(leg.FixIdentifier))
                {
                    return true;
                }
            }
        }

        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if (!string.IsNullOrEmpty(leg.FixIdentifier) && knownFixes.Contains(leg.FixIdentifier))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> GetApproachFixNames(CifpApproachProcedure procedure)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Collect transition fixes (all transitions — EAPP programs all of them for DCT validation)
        foreach (CifpTransition transition in procedure.Transitions.Values)
        {
            foreach (CifpLeg leg in transition.Legs)
            {
                if (!string.IsNullOrEmpty(leg.FixIdentifier))
                {
                    names.Add(leg.FixIdentifier);
                }
            }
        }

        // Collect common segment fixes (stop before MAP)
        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if (string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }
            if (leg.FixRole == CifpFixRole.MAP)
            {
                break;
            }
            names.Add(leg.FixIdentifier);
        }

        return [.. names];
    }

    /// <summary>The distinct fix names of the procedure's missed approach legs, in the order the legs fly them.</summary>
    public static IReadOnlyList<string> GetMissedApproachFixNames(CifpApproachProcedure procedure)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (CifpLeg leg in procedure.MissedApproachLegs)
        {
            if (!string.IsNullOrEmpty(leg.FixIdentifier) && seen.Add(leg.FixIdentifier))
            {
                names.Add(leg.FixIdentifier);
            }
        }

        return names;
    }

    /// <summary>
    /// Extracts the MAP-role leg's published altitude from CommonLegs when the MAP is a named fix (an MDA-style
    /// altitude). Returns null when the MAP is a runway fix: a runway-fix MAP leg carries the threshold crossing
    /// height, not a minimum, and ARINC 424 publishes no DA or MDA for any approach type. Also null when the
    /// procedure has no MAP leg with an altitude.
    /// </summary>
    public static int? ExtractMapAltitude(CifpApproachProcedure procedure)
    {
        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if ((leg.FixRole == CifpFixRole.MAP) && (leg.Altitude is not null))
            {
                bool isRunwayFix = leg.FixIdentifier.StartsWith("RW", StringComparison.Ordinal);
                return isRunwayFix ? null : leg.Altitude.Altitude1Ft;
            }
        }

        return null;
    }

    /// <summary>
    /// Computes the distance (nm) from the MAP fix to the runway threshold.
    /// Returns null if no MAP fix found, the MAP is a runway fix (which carries no resolvable position), or its
    /// position can't be resolved.
    /// </summary>
    public static double? ExtractMapDistance(CifpApproachProcedure procedure, RunwayInfo runway) =>
        (ExtractNamedMapFixPosition(procedure) is { } map)
            ? GeoMath.DistanceNm(map.Lat, map.Lon, runway.ThresholdLatitude, runway.ThresholdLongitude)
            : null;

    /// <summary>
    /// The position of the procedure's MAP when it is a named fix; null when the MAP is a runway fix (which carries no
    /// resolvable position), there is none, or it can't be resolved.
    /// </summary>
    internal static LatLon? ExtractNamedMapFixPosition(CifpApproachProcedure procedure)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if (leg.FixRole != CifpFixRole.MAP || string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }

            // A runway-fix MAP (RW28R) carries no position: the CIFP has none for it and no fix table has it, so
            // resolving it only logs a miss. ExtractMapAltitude treats the same legs as having no value; GoAroundPhase takes the
            // runway threshold as the MAP. FinalApproachPhase's 0.5 nm default is its cleared-to-land decision point, not the MAP.
            if (IsRunwayFixIdentifier(leg.FixIdentifier))
            {
                continue;
            }

            (double Lat, double Lon)? pos = leg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            return new LatLon(pos.Value.Lat, pos.Value.Lon);
        }

        return null;
    }

    /// <summary>
    /// Whether a MAP leg's fix identifier is a runway end ("RW28R"), matched exactly as ARINC 424 spells it: two digits and
    /// an optional L/C/R. RWF (a navaid) and RWLND (a waypoint) are real fix names, so the prefix alone will not do.
    /// </summary>
    private static bool IsRunwayFixIdentifier(string fixIdentifier) =>
        (fixIdentifier.Length is 4 or 5)
        && fixIdentifier.StartsWith("RW", StringComparison.Ordinal)
        && char.IsAsciiDigit(fixIdentifier[2])
        && char.IsAsciiDigit(fixIdentifier[3])
        && ((fixIdentifier.Length == 4) || (fixIdentifier[4] is 'L' or 'R' or 'C'));

    /// <summary>
    /// The altitude at which the published missed approach's turn begins: the altitude of its first leg when that leg ends at an
    /// altitude (a fix-less CA or VA, or an FA, whose fix is the leg's origin) and the altitude is below the missed-approach
    /// altitude (<see cref="GetMissedApproachAltitude"/> of <paramref name="missedFixes"/>, the procedure's built missed fixes),
    /// or at it (KSTL ILS 24: CA 243.8 to 3,000, then direct FTZ and the hold there at 3,000). The go-around flies the leg
    /// (<see cref="GetMissedApproachFirstLegCourse"/>) to it, then turns and keeps climbing (KSFO ILS 19L: CA 193.8 to 1,100,
    /// then direct PRTLA at 4,000; KCDS VOR 36: FA 352 to 3,400, then direct CDS at 3,500). With no missed fixes, the leg's
    /// altitude when the procedure ends on a heading or course flown until vectored (VM, FM): the go-around climbs to it, and
    /// that leg is flown from there (KRFD ILS 7: VA 068 to 3,000, VM 068).
    /// Null for any other first leg (VI, CI, VM, FM and a fix-bearing leg), with no missed legs, or when the leg's altitude is
    /// above the missed-approach altitude.
    /// </summary>
    internal static int? GetMissedApproachTurnTriggerFt(CifpApproachProcedure procedure, IReadOnlyList<ApproachFix> missedFixes)
    {
        if (FirstAltitudeTerminatedLeg(procedure) is not { Altitude: { } restriction })
        {
            return null;
        }

        int legFt = restriction.Altitude1Ft;
        if (GetMissedApproachAltitude(missedFixes) is not { } missedFt)
        {
            return (FinalManualLeg(procedure) is not null) ? legFt : null;
        }

        // FirstAltitudeTerminatedLeg returns only an FA or a fix-less CA or VA, each finishing its climb before the next leg: at
        // the missed-approach altitude too.
        bool turns = legFt <= missedFt;
        return turns ? legFt : null;
    }

    /// <summary>
    /// The course (CA, FA) or heading (VA) of the missed approach's altitude-terminated first leg, the one
    /// <see cref="GetMissedApproachTurnTriggerFt"/> reads: the go-around flies it in place of the runway heading. A course is
    /// converted to true with the declination the CIFP's courses are charted against, read at the runway threshold; a heading
    /// stays magnetic, turned true as it is flown (<see cref="MissedApproachHeadingLeg"/>). Null with no such leg or no course
    /// on it.
    /// </summary>
    internal static MissedApproachHeadingLeg? GetMissedApproachFirstLegCourse(CifpApproachProcedure procedure, RunwayInfo runway) =>
        (FirstAltitudeTerminatedLeg(procedure) is { OutboundCourse: { } magneticDeg } first)
            ? HeadingOrCourse(first, magneticDeg, CourseFrame.For(procedure, runway), CourseFrame.ThresholdOf(runway))
            : null;

    /// <summary>
    /// The missed approach's closing VM heading (magnetic) or FM course (true), when its last leg is one: flown from the last
    /// missed fix (or from the go-around's climb when there is none) until the controller vectors, with no hold after it. Null
    /// otherwise.
    /// </summary>
    internal static MissedApproachHeadingLeg? GetMissedApproachFinalHeading(CifpApproachProcedure procedure, RunwayInfo runway) =>
        (FinalManualLeg(procedure) is { OutboundCourse: { } magneticDeg } last)
            ? HeadingOrCourse(last, magneticDeg, CourseFrame.For(procedure, runway), CourseFrame.ThresholdOf(runway))
            : null;

    /// <summary>
    /// A leg's published value as flown: a V-leg's heading (VA, VI, VM) kept magnetic, flown as an assigned heading is; any
    /// other leg's course converted to true with the declination it is charted against, read at <paramref name="at"/> with no
    /// runway in <paramref name="frame"/>.
    /// </summary>
    private static MissedApproachHeadingLeg HeadingOrCourse(CifpLeg leg, double magneticDeg, CourseFrame frame, LatLon at) =>
        (leg.PathTerminator is CifpPathTerminator.VA or CifpPathTerminator.VI or CifpPathTerminator.VM)
            ? new MissedApproachHeadingLeg(magneticDeg, false)
            : new MissedApproachHeadingLeg(frame.ToTrue(leg, magneticDeg, at).Degrees, true);

    /// <summary>The missed approach's last leg when it is a VM or FM leg, one that ends only when the controller vectors.</summary>
    private static CifpLeg? FinalManualLeg(CifpApproachProcedure procedure) =>
        (procedure.MissedApproachLegs.Count > 0)
        && (procedure.MissedApproachLegs[^1] is { PathTerminator: CifpPathTerminator.VM or CifpPathTerminator.FM } last)
            ? last
            : null;

    /// <summary>
    /// The missed approach's first leg when it ends at an altitude: a CA or VA leg with no fix, or an FA leg (its fix is the
    /// leg's origin, never a fix flown to); else null.
    /// </summary>
    private static CifpLeg? FirstAltitudeTerminatedLeg(CifpApproachProcedure procedure) =>
        (procedure.MissedApproachLegs.Count > 0) && IsAltitudeTerminatedFirstLeg(procedure.MissedApproachLegs[0])
            ? procedure.MissedApproachLegs[0]
            : null;

    private static bool IsAltitudeTerminatedFirstLeg(CifpLeg leg) =>
        (leg.PathTerminator == CifpPathTerminator.FA)
        || ((leg.PathTerminator is CifpPathTerminator.CA or CifpPathTerminator.VA) && string.IsNullOrEmpty(leg.FixIdentifier));

    /// <summary>
    /// The missed approach's fixes flown to, in order. An altitude-terminated first leg is flown by the go-around, so an FA
    /// leg's fix (its origin) is not among them. A VI or CI leg is carried on the fix-bearing leg after it
    /// (<see cref="ApproachFix.InterceptBefore"/>): its heading or course is flown until the course into that fix is
    /// intercepted. Published magnetic values are converted with the declination read at <paramref name="runway"/>'s
    /// threshold, or at the fix with no runway.
    /// </summary>
    internal static List<ApproachFix> BuildMissedApproachFixes(CifpApproachProcedure procedure, RunwayInfo? runway)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var result = new List<ApproachFix>();
        CifpLeg? flownByTheGoAround = FirstAltitudeTerminatedLeg(procedure);
        var frame = CourseFrame.For(procedure, runway);
        LatLon? from = ExtractNamedMapFixPosition(procedure) ?? frame.Threshold;
        (double Lat, double Lon)? previousFixPos = null;
        CifpLeg? intercept = null;

        foreach (CifpLeg leg in procedure.MissedApproachLegs)
        {
            if (leg.PathTerminator is CifpPathTerminator.VI or CifpPathTerminator.CI)
            {
                intercept = leg;
                continue;
            }

            if (ReferenceEquals(leg, flownByTheGoAround) || (MissedLegFixPosition(leg, navDb) is not { } pos))
            {
                continue;
            }

            ExpandMissedRfArc(result, leg, pos, previousFixPos);
            ExpandMissedAfArc(result, leg, pos, previousFixPos, navDb);
            var fix = new LatLon(pos.Lat, pos.Lon);
            result.Add(MissedFix(leg, fix, intercept, (intercept is null) ? null : InterceptLeg(intercept, leg, fix, from, frame), frame));
            intercept = null;
            previousFixPos = pos;
            from = fix;
        }

        return result;
    }

    /// <summary>
    /// A missed leg's fix flown to at <paramref name="at"/>, with the VI or CI leg flown before it, if any, and the turn
    /// direction coded on each, and the leg's true course when it is a CF (<see cref="CfTrueCourseDeg"/>).
    /// </summary>
    private static ApproachFix MissedFix(
        CifpLeg leg,
        LatLon at,
        CifpLeg? interceptLeg,
        MissedApproachInterceptLeg? interceptBefore,
        CourseFrame frame
    ) =>
        new(leg.FixIdentifier, at.Lat, at.Lon, leg.Altitude, leg.Speed?.SpeedKts, leg.FixRole, leg.IsFlyOver)
        {
            SpeedType = leg.Speed?.Type ?? CifpSpeedRestrictionType.AtOrBelow,
            InterceptBefore = interceptBefore,
            TurnDirection = CodesTheTurnOntoIt(leg) ? CodedTurn(leg.TurnDirection) : null,
            InterceptTurnDirection = (interceptBefore is null) ? null : CodedTurn(interceptLeg?.TurnDirection),
            LegTrueCourseDeg = CfTrueCourseDeg(leg, at, frame),
        };

    /// <summary>
    /// A CF leg's published course as true at <paramref name="fix"/>, converted as <see cref="InterceptLeg"/> converts the course
    /// into a fix; null for any other leg, or a CF with no course.
    /// </summary>
    private static double? CfTrueCourseDeg(CifpLeg leg, LatLon fix, CourseFrame frame) =>
        ((leg.PathTerminator == CifpPathTerminator.CF) && (leg.OutboundCourse is { } courseDeg)) ? frame.ToTrue(leg, courseDeg, fix).Degrees : null;

    /// <summary>
    /// Whether a leg's turn direction codes the turn onto it: not on a hold leg or an RF or AF arc, whose direction is the
    /// hold's or the arc's.
    /// </summary>
    private static bool CodesTheTurnOntoIt(CifpLeg leg) =>
        leg.PathTerminator
            is not (CifpPathTerminator.HA or CifpPathTerminator.HF or CifpPathTerminator.HM or CifpPathTerminator.RF or CifpPathTerminator.AF);

    /// <summary>A CIFP turn direction: 'L' left, 'R' right, anything else none.</summary>
    private static TurnDirection? CodedTurn(char? code) =>
        code switch
        {
            'L' => TurnDirection.Left,
            'R' => TurnDirection.Right,
            _ => null,
        };

    /// <summary>The position of a missed leg's fix flown to; null for a leg with no fix, a procedure turn, or one unresolved.</summary>
    private static (double Lat, double Lon)? MissedLegFixPosition(CifpLeg leg, NavigationDatabase navDb) =>
        (string.IsNullOrEmpty(leg.FixIdentifier) || (leg.PathTerminator == CifpPathTerminator.PI)) ? null : leg.ResolveFixPosition(navDb);

    /// <summary>An RF leg's arc from the previous missed fix, its points added before its fix.</summary>
    private static void ExpandMissedRfArc(
        List<ApproachFix> result,
        CifpLeg leg,
        (double Lat, double Lon) pos,
        (double Lat, double Lon)? previousFixPos
    )
    {
        if (
            (leg.PathTerminator == CifpPathTerminator.RF)
            && (leg.ArcCenterLat is { } centerLat)
            && (leg.ArcCenterLon is { } centerLon)
            && (leg.ArcRadiusNm is { } radiusNm)
            && (previousFixPos is { } previous)
        )
        {
            ExpandApproachArcFixes(result, centerLat, centerLon, radiusNm, previous, pos, leg.TurnDirection);
        }
    }

    /// <summary>An AF leg's DME arc around its navaid from the previous missed fix, its points added before its fix.</summary>
    private static void ExpandMissedAfArc(
        List<ApproachFix> result,
        CifpLeg leg,
        (double Lat, double Lon) pos,
        (double Lat, double Lon)? previousFixPos,
        NavigationDatabase navDb
    )
    {
        if (
            (leg.PathTerminator == CifpPathTerminator.AF)
            && (leg.RecommendedNavaidId is { } navaidId)
            && (leg.Rho is { } rho)
            && (previousFixPos is { } previous)
            && (navDb.GetFixPosition(navaidId) is { } navaidPos)
        )
        {
            ExpandApproachArcFixes(result, navaidPos.Lat, navaidPos.Lon, rho, previous, pos, leg.TurnDirection);
        }
    }

    /// <summary>
    /// The VI or CI leg <paramref name="intercept"/> as flown before the fix of <paramref name="into"/>: its heading or course,
    /// and the course into the fix it intercepts, <paramref name="into"/>'s own course on a CF leg, else the bearing to the fix
    /// from <paramref name="from"/> (the previous missed fix, else the MAP). Null, so the fix is flown to directly, when either
    /// is unknown.
    /// </summary>
    private static MissedApproachInterceptLeg? InterceptLeg(CifpLeg intercept, CifpLeg into, LatLon fix, LatLon? from, CourseFrame frame)
    {
        TrueHeading? inbound =
            ((into.PathTerminator == CifpPathTerminator.CF) && (into.OutboundCourse is { } courseDeg)) ? frame.ToTrue(into, courseDeg, fix)
            : (from is { } origin) && (GeoMath.DistanceNm(origin, fix) > 0.01) ? new TrueHeading(GeoMath.BearingTo(origin, fix))
            : null;
        if ((intercept.OutboundCourse is not { } headingDeg) || (inbound is not { } course))
        {
            LogNoIntercept(intercept, into);
            return null;
        }

        MissedApproachHeadingLeg flown = HeadingOrCourse(intercept, headingDeg, frame, fix);
        return new MissedApproachInterceptLeg(flown.Degrees, flown.IsCourse, course);
    }

    private static void LogNoIntercept(CifpLeg intercept, CifpLeg into) =>
        Log.MissedApproachBeforeNoHeadingOrInbound(intercept.PathTerminator, into.FixIdentifier);

    /// <summary>
    /// Where a procedure's published magnetic courses are converted to true: the procedure's airport, and the runway threshold
    /// the declination is read at when there is a runway (else the position given with each value).
    /// </summary>
    private readonly record struct CourseFrame(string Airport, LatLon? Threshold)
    {
        public static CourseFrame For(CifpApproachProcedure procedure, RunwayInfo? runway) =>
            new(procedure.Airport, (runway is null) ? null : ThresholdOf(runway));

        public static LatLon ThresholdOf(RunwayInfo runway) => new(runway.ThresholdLatitude, runway.ThresholdLongitude);

        /// <summary>A leg's magnetic course or heading as true, with the declination its course is charted against.</summary>
        public TrueHeading ToTrue(CifpLeg leg, double magneticDeg, LatLon at)
        {
            double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination(
                leg.RecommendedNavaidId,
                CifpNavaidRef.ForLeg(leg),
                Airport,
                Threshold ?? at
            );
            return new MagneticHeading(magneticDeg).ToTrue(declination);
        }
    }

    /// <summary>
    /// Build MAP navigation phases from pre-built missed approach fixes on the active approach clearance, for a go-around: the
    /// missed approach from its start, a VI or CI leg into its first fix flown. Returns empty if no instrument approach, no
    /// procedure, or nothing to fly.
    /// </summary>
    internal static List<Phase> BuildMissedApproachPhases(AircraftState aircraft)
    {
        if (aircraft.Phases?.ActiveApproach is not { Procedure: not null } clearance)
        {
            return [];
        }

        if ((clearance.MissedApproachFixes.Count > 0) && (GetMissedApproachAltitude(clearance.MissedApproachFixes) is null))
        {
            Log.PublishesNoMissedApproachAltitudeOn(aircraft.Callsign, clearance.AirportCode, clearance.ApproachId);
        }

        return BuildMissedPhases(aircraft, 0, true);
    }

    /// <summary>
    /// The missed approach's phases from its fix at <paramref name="fromFixIndex"/> (an index into the clearance's missed fixes,
    /// so a fix named twice is told apart): the navigation from that fix with the fixes' published restrictions, then the
    /// published hold, or the closing VM or FM leg in its place (<see cref="ApproachClearance.MissedApproachFinalHeading"/>).
    /// With <paramref name="fromFixIndex"/> past the last fix, the hold (or that leg) alone. A direct re-flies the missed
    /// approach from a fix with it (<see cref="ApproachDirectTo"/>), so that fix is flown to directly, never by a VI or CI
    /// leg into it. Empty with nothing to fly or for a visual approach.
    /// </summary>
    internal static List<Phase> RebuildMissedApproachPhasesFrom(AircraftState aircraft, int fromFixIndex) =>
        BuildMissedPhases(aircraft, fromFixIndex, false);

    private static List<Phase> BuildMissedPhases(AircraftState aircraft, int fromFixIndex, bool flyFirstIntercept)
    {
        ApproachClearance? clearance = aircraft.Phases?.ActiveApproach;
        if ((clearance is null) || (fromFixIndex < 0) || !HasMissedApproachToFly(clearance))
        {
            return [];
        }

        var phases = new List<Phase>();
        if ((fromFixIndex < clearance.MissedApproachFixes.Count) || (clearance.MissedApproachFinalHeading is not null))
        {
            phases.Add(MissedNavigation(clearance, fromFixIndex, flyFirstIntercept));
        }

        if (MissedHold(clearance) is { } hold)
        {
            phases.Add(hold);
        }

        return phases;
    }

    /// <summary>
    /// Whether the clearance has a missed approach to fly: missed fixes or a closing VM or FM leg, on an instrument approach
    /// (a visual approach has no MAP).
    /// </summary>
    internal static bool HasMissedApproachToFly(ApproachClearance clearance) =>
        ((clearance.MissedApproachFixes.Count > 0) || (clearance.MissedApproachFinalHeading is not null))
        && !clearance.ApproachId.StartsWith("VIS", StringComparison.Ordinal);

    /// <summary>
    /// The missed navigation from the fix at <paramref name="fromFixIndex"/>, its first fix flown to directly, its VI or CI leg
    /// and coded turn dropped (<see cref="ApproachFix.FlownDirect"/>), unless <paramref name="flyFirstIntercept"/>.
    /// </summary>
    private static ApproachNavigationPhase MissedNavigation(ApproachClearance clearance, int fromFixIndex, bool flyFirstIntercept)
    {
        List<ApproachFix> fixes = [.. clearance.MissedApproachFixes.Skip(fromFixIndex)];
        if (!flyFirstIntercept && (fixes is [{ } first, ..]))
        {
            fixes[0] = first.FlownDirect();
        }

        return new ApproachNavigationPhase { Fixes = fixes, IsMissedApproach = true };
    }

    /// <summary>The published hold the missed approach ends in; none when it ends on a VM or FM leg instead.</summary>
    private static HoldingPatternPhase? MissedHold(ApproachClearance clearance) =>
        ((clearance.MapHold is not { } hold) || (clearance.MissedApproachFinalHeading is not null))
            ? null
            : new HoldingPatternPhase
            {
                FixName = hold.FixName,
                FixLat = hold.FixLat,
                FixLon = hold.FixLon,
                InboundCourse = hold.InboundCourse,
                LegLength = hold.LegLength,
                IsMinuteBased = hold.IsMinuteBased,
                Direction = hold.Direction,
                MaxCircuits = null,
                IsMissedApproachHold = true,
            };

    /// <summary>
    /// The missed approach altitude: the final holding altitude, the highest "at" or at-or-above altitude over the missed fixes
    /// with the hold's included, or with at-or-below altitudes only the last one
    /// (<see cref="ApproachNavigationPhase.PublishedMissedApproachAltitudeFt"/>, the one definition both sides read). Earlier
    /// altitudes constrain the climb by their marking until their fix (<see cref="ApproachNavigationPhase.PublishedMissedCapFt"/>).
    /// Null when the missed approach publishes no altitude (the caller falls back to its default).
    /// </summary>
    internal static int? GetMissedApproachAltitude(IReadOnlyList<ApproachFix> mapFixes) =>
        (ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(mapFixes) is { } ft) ? (int)ft : null;

    /// <summary>
    /// Extract holding pattern data from the MAP legs (HA/HF/HM terminator on the last fix).
    /// Returns null if no hold leg exists or the fix position can't be resolved.
    /// </summary>
    internal static MissedApproachHold? ExtractMissedApproachHold(CifpApproachProcedure procedure)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        for (int i = procedure.MissedApproachLegs.Count - 1; i >= 0; i--)
        {
            CifpLeg leg = procedure.MissedApproachLegs[i];
            if (leg.PathTerminator is not (CifpPathTerminator.HA or CifpPathTerminator.HF or CifpPathTerminator.HM))
            {
                continue;
            }

            if (string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }

            (double Lat, double Lon)? pos = leg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            // The hold leg's course field is the published inbound holding course (magnetic), not an outbound one.
            int inboundCourse = 0;
            if (leg.OutboundCourse is { } holdMagDeg)
            {
                CifpLeg? navaidLeg = HoldNavaidLeg(procedure.MissedApproachLegs, i);
                double declination = navDb.GetPublishedCourseDeclination(
                    navaidLeg?.RecommendedNavaidId,
                    navaidLeg is null ? null : CifpNavaidRef.ForLeg(navaidLeg),
                    procedure.Airport,
                    new LatLon(pos.Value.Lat, pos.Value.Lon)
                );
                inboundCourse = RoundToWholeDegree(new MagneticHeading(holdMagDeg).ToTrue(declination));
            }

            double legLength = leg.LegDistanceNm ?? 1.0;
            bool isMinuteBased = leg.LegDistanceNm is null;
            TurnDirection direction = leg.TurnDirection == 'L' ? TurnDirection.Left : TurnDirection.Right;

            return new MissedApproachHold(leg.FixIdentifier, pos.Value.Lat, pos.Value.Lon, inboundCourse, legLength, isMinuteBased, direction);
        }

        return null;
    }

    /// <summary>
    /// The transition whose first fix-bearing leg is <paramref name="fixName"/>, else the first transition in procedure
    /// order that contains the fix anywhere, or null when none does. An approach begins at its IAF (7110.65
    /// §4-8-1.a.3; AIM 5-4-6.f: pilots cleared for an IAP are expected to execute the entire procedure commencing at
    /// an IAF), and an aircraft is not overflown past a feeder to come back to that IAF (§4-8-1.a NOTE 8, AIM
    /// 5-4-6.b), so a fix that is one transition's IAF and another's through-fix selects the transition beginning there.
    /// </summary>
    private static CifpTransition? FindTransitionBeginningAt(CifpApproachProcedure procedure, string fixName)
    {
        CifpTransition? containing = procedure.Transitions.Values.FirstOrDefault(transition => TransitionContainsFix(transition, fixName));
        CifpTransition? beginning = procedure.Transitions.Values.FirstOrDefault(transition => TransitionBeginsAt(transition, fixName));
        if (beginning is not null && containing is not null && !ReferenceEquals(beginning, containing))
        {
            Log.TransitionSelectionAtBeginsThereChosen(fixName, beginning.Name, containing.Name);
        }

        return beginning ?? containing;
    }

    private static bool TransitionBeginsAt(CifpTransition transition, string fixName)
    {
        foreach (CifpLeg leg in transition.Legs)
        {
            if (string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }

            return leg.FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool TransitionContainsFix(CifpTransition transition, string fixName) =>
        transition.Legs.Any(leg => string.Equals(leg.FixIdentifier, fixName, StringComparison.OrdinalIgnoreCase));

    internal static CifpTransition? SelectBestTransition(CifpApproachProcedure procedure, AircraftState aircraft)
    {
        if (procedure.Transitions.Count == 0)
        {
            return null;
        }

        // Build set of known fixes from aircraft's flight plan route + active nav route
        var knownFixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(aircraft.FlightPlan.Route))
        {
            foreach (string token in aircraft.FlightPlan.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int dotIdx = token.IndexOf('.');
                string fixName = dotIdx >= 0 ? token[..dotIdx] : token;
                if (!string.IsNullOrEmpty(fixName))
                {
                    knownFixes.Add(fixName);
                }
            }
        }

        foreach (NavigationTarget navTarget in aircraft.Targets.NavigationRoute)
        {
            knownFixes.Add(navTarget.Name);
        }

        // Build set of all fix names in the approach (transitions + common legs).
        var approachFixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if (!string.IsNullOrEmpty(leg.FixIdentifier))
            {
                approachFixes.Add(leg.FixIdentifier);
            }
        }

        foreach (CifpTransition transition in procedure.Transitions.Values)
        {
            foreach (CifpLeg leg in transition.Legs)
            {
                if (!string.IsNullOrEmpty(leg.FixIdentifier))
                {
                    approachFixes.Add(leg.FixIdentifier);
                }
            }
        }

        // If the aircraft's active NavigationRoute contains an approach fix, check where
        // it lives: CommonLegs fix → no transition needed (aircraft heading into common segment);
        // transition-only fix → return that transition (aircraft needs its legs to reach CommonLegs).
        foreach (NavigationTarget navTarget in aircraft.Targets.NavigationRoute)
        {
            if (!approachFixes.Contains(navTarget.Name))
            {
                continue;
            }

            // If the matched fix anchors a course-reversal leg (PI/HM/HF/HA) in any transition,
            // prefer that transition even if the fix also lives in CommonLegs. The controller
            // said "DCT <fix>" implying entry at <fix> with the published course reversal.
            foreach (CifpTransition transition in procedure.Transitions.Values)
            {
                foreach (CifpLeg leg in transition.Legs)
                {
                    if (string.IsNullOrEmpty(leg.FixIdentifier))
                    {
                        continue;
                    }
                    if (!leg.FixIdentifier.Equals(navTarget.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (leg.PathTerminator is CifpPathTerminator.PI or CifpPathTerminator.HM or CifpPathTerminator.HF or CifpPathTerminator.HA)
                    {
                        return transition;
                    }
                }
            }

            // CommonLegs first: boundary fixes (e.g. BERKS in both CCR transition and CommonLegs)
            // must NOT trigger transition selection — aircraft is already heading to the common segment.
            bool isInCommonLegs = procedure.CommonLegs.Any(leg =>
                !string.IsNullOrEmpty(leg.FixIdentifier) && leg.FixIdentifier.Equals(navTarget.Name, StringComparison.OrdinalIgnoreCase)
            );

            if (isInCommonLegs)
            {
                return null;
            }

            // Fix is only in a transition (e.g. HIRMO) — return that transition so the full
            // fix sequence (transition legs + common legs) is built. When the fix is one
            // transition's IAF and another's through-fix (KLIDE inside BORED), the transition
            // beginning there wins: an approach begins at its IAF (7110.65 §4-8-1.a.3) and no
            // feeder is overflown to come back to it (§4-8-1.a NOTE 8, AIM 5-4-6.b).
            if (FindTransitionBeginningAt(procedure, navTarget.Name) is { } transitionAtFix)
            {
                return transitionAtFix;
            }
        }

        // Try route-based match: find a transition whose fix appears in known fixes. The first
        // known route fix found (in transition order) selects the transition beginning there, as
        // in the nav-route branch above; the preference applies to that one fix only.
        if (knownFixes.Count > 0)
        {
            foreach (CifpTransition transition in procedure.Transitions.Values)
            {
                foreach (CifpLeg leg in transition.Legs)
                {
                    if (!string.IsNullOrEmpty(leg.FixIdentifier) && knownFixes.Contains(leg.FixIdentifier))
                    {
                        return FindTransitionBeginningAt(procedure, leg.FixIdentifier);
                    }
                }
            }
        }

        // Fallback: pick the nearest IAF/IF ahead of the aircraft (within ±90° of heading),
        // considering BOTH each transition's first fix AND every common-leg IAF/IF. If the
        // winner lives in CommonLegs, return null so the caller starts the approach at that
        // fix directly via BuildApproachFixes — picking a transition just because it's the
        // nearest *transition* IAF would route an aircraft already on top of a common-leg IAF
        // backwards to the transition entry. Mirrors TrimToNearestEntry's logic at the
        // transition-selection layer.
        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpTransition? bestTransition = null;
        bool bestIsCommonLeg = false;
        double bestDist = double.MaxValue;

        foreach (CifpTransition transition in procedure.Transitions.Values)
        {
            CifpLeg? firstLeg = null;
            foreach (CifpLeg leg in transition.Legs)
            {
                if (!string.IsNullOrEmpty(leg.FixIdentifier))
                {
                    firstLeg = leg;
                    break;
                }
            }

            if (firstLeg is null)
            {
                continue;
            }

            (double Lat, double Lon)? pos = firstLeg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(aircraft.Position, new LatLon(pos.Value.Lat, pos.Value.Lon));
            double angleDiff = aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearing));
            if (angleDiff > 90)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(pos.Value.Lat, pos.Value.Lon));
            if (dist < bestDist)
            {
                bestDist = dist;
                bestTransition = transition;
                bestIsCommonLeg = false;
            }
        }

        foreach (CifpLeg leg in procedure.CommonLegs)
        {
            if (leg.FixRole is not (CifpFixRole.IAF or CifpFixRole.IF))
            {
                continue;
            }
            if (string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }

            (double Lat, double Lon)? pos = leg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(aircraft.Position, new LatLon(pos.Value.Lat, pos.Value.Lon));
            double angleDiff = aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearing));
            if (angleDiff > 90)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(pos.Value.Lat, pos.Value.Lon));
            if (dist < bestDist)
            {
                bestDist = dist;
                bestTransition = null;
                bestIsCommonLeg = true;
            }
        }

        return bestIsCommonLeg ? null : bestTransition;
    }

    /// <summary>
    /// Build a one-circuit HoldingPatternPhase from the procedure's HILPT leg, anchored
    /// at whichever fix in <paramref name="approachFixes"/> matches the leg's identifier.
    /// Returns null if the matching fix isn't present (e.g. user prepended a DCT/AT that
    /// trimmed past it). Used by both CAPP (when transition contains HF/HM/HA) and JAPP
    /// (when procedure.HasHoldInLieu and not straight-in).
    /// </summary>
    internal static HoldingPatternPhase? BuildHoldInLieuPhase(
        CifpLeg holdLeg,
        CifpLeg? holdNavaidLeg,
        IReadOnlyList<ApproachFix> approachFixes,
        string airportId,
        TrueHeading finalCourse
    )
    {
        ApproachFix? holdFix = approachFixes.FirstOrDefault(f => f.Name.Equals(holdLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase));
        if (holdFix is null)
        {
            return null;
        }

        // A hold leg's (HA/HF/HM) course field is the published inbound holding course, in magnetic degrees
        // referenced to the hold's navaid (or the airport's variation of record for an RNAV hold).
        var holdFixPosition = new LatLon(holdFix.Latitude, holdFix.Longitude);
        TrueHeading inboundTrue = holdLeg.OutboundCourse is { } holdMagDeg
            ? new MagneticHeading(holdMagDeg).ToTrue(
                NavigationDatabase.Instance.GetPublishedCourseDeclination(
                    holdNavaidLeg?.RecommendedNavaidId,
                    holdNavaidLeg is null ? null : CifpNavaidRef.ForLeg(holdNavaidLeg),
                    airportId,
                    holdFixPosition
                )
            )
            : finalCourse;
        int inboundCourse = RoundToWholeDegree(inboundTrue);

        return new HoldingPatternPhase
        {
            FixName = holdFix.Name,
            FixLat = holdFix.Latitude,
            FixLon = holdFix.Longitude,
            InboundCourse = inboundCourse,
            LegLength = holdLeg.LegDistanceNm ?? 1.0,
            IsMinuteBased = holdLeg.LegDistanceNm is null,
            Direction = holdLeg.TurnDirection == 'L' ? TurnDirection.Left : TurnDirection.Right,
            MaxCircuits = 1,
            IsHoldInLieu = true,
            HoldAltitudeFt = AltitudeFloorFt(holdLeg),
        };
    }

    /// <summary>
    /// The altitude a hold-in-lieu is flown at past its fix, or a turn's published altitude: the leg's restriction read as a
    /// floor — an at, at-or-above or glideslope-intercept altitude, or the lower bound of a window; null for an at-or-below
    /// leg or one with none (AIM 5-4-9.a: "a minimum altitude until the aircraft is established on the inbound course").
    /// A controller's crossing at the fix binds only at the fix: past it the published altitudes apply (AIM 5-4-7.f).
    /// </summary>
    private static int? AltitudeFloorFt(CifpLeg leg) =>
        leg.Altitude switch
        {
            { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => lower,
            {
                Type: CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.GlideSlopeIntercept,
            } floor => floor.Altitude1Ft,
            _ => null,
        };

    /// <summary>
    /// Build a <see cref="ProcedureTurnPhase"/> from the procedure's PI leg. The PT anchor
    /// fix must already be loadable from the navdata (CCR for KCCR S19R). The inbound course is the
    /// course of the leg into the PT fix (for KCCR S19R the CF CCR FAF leg, not the final approach
    /// course past it). Both it and the PT heading are published magnetic and convert to true with the
    /// declination of their own reference (<see cref="NavigationDatabase.GetPublishedCourseDeclination"/>).
    /// A PI leg without a course flies the standard 45° heading off the outbound course, on the side
    /// the 180° turn back is made away from.
    /// </summary>
    /// <param name="leadTransition">The flown transition whose published leg leads into the turn in the phase list being built;
    /// null when the turn phase comes first, so no published leg is flown to its fix and the altitude is held there.</param>
    internal static ProcedureTurnPhase? BuildProcedureTurnPhase(
        CifpLeg piLeg,
        CifpApproachProcedure procedure,
        CifpTransition? leadTransition,
        string airportId,
        TrueHeading finalCourse
    )
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon)? pos = piLeg.ResolveFixPosition(navDb);
        if (pos is null)
        {
            return null;
        }

        var fixPosition = new LatLon(pos.Value.Lat, pos.Value.Lon);
        TurnDirection turnBack = piLeg.TurnDirection == 'L' ? TurnDirection.Left : TurnDirection.Right;
        IReadOnlyList<CifpLeg> legsIntoFix = ProcedureTurnInboundCandidates(procedure, piLeg);
        TrueHeading inboundTrue = ResolveProcedureTurnInboundCourse(piLeg, legsIntoFix, airportId, fixPosition, finalCourse);
        TrueHeading ptOutboundTrue;
        if (piLeg.OutboundCourse is { } ptMagDeg)
        {
            ptOutboundTrue = new MagneticHeading(ptMagDeg).ToTrue(
                navDb.GetPublishedCourseDeclination(piLeg.RecommendedNavaidId, CifpNavaidRef.ForLeg(piLeg), airportId, fixPosition)
            );
        }
        else
        {
            // A left turn back means the 45° leg was flown to the right of the outbound course, and the reverse.
            ptOutboundTrue = new TrueHeading(inboundTrue.Degrees + 180.0 + (turnBack == TurnDirection.Left ? 45.0 : -45.0));
            Log.ProcedureTurnPILegAtCarriesNo(procedure.ApproachId, piLeg.FixIdentifier, ptOutboundTrue.Degrees);
        }

        int minAlt = piLeg.Altitude is { } restriction ? restriction.Altitude1Ft : 0;

        return new ProcedureTurnPhase
        {
            FixName = piLeg.FixIdentifier,
            FixLat = pos.Value.Lat,
            FixLon = pos.Value.Lon,
            InboundCourseDeg = inboundTrue.Degrees,
            PtOutboundCourseDeg = ptOutboundTrue.Degrees,
            MaxOutboundDistanceNm = piLeg.LegDistanceNm ?? 10.0,
            OneEightyTurnDirection = turnBack,
            MinAltitudeFt = minAlt,
            EntryAltitudeFt = ProcedureTurnEntryAltitudeFt(piLeg, leadTransition, minAlt),
        };
    }

    /// <summary>
    /// The altitude flown on the leg into the procedure turn's fix: the floor of the altitude restriction on the flown
    /// transition's own leg that ends at the fix immediately before the PI leg; the turn's own minimum when that transition
    /// does not carry the PI leg or its leg publishes no floor; and zero with no lead transition at all — the turn phase comes
    /// first, so the altitude stands held to the fix.
    /// </summary>
    private static int ProcedureTurnEntryAltitudeFt(CifpLeg piLeg, CifpTransition? leadTransition, int minAlt)
    {
        if (leadTransition is null)
        {
            return 0;
        }

        int piIndex = IndexOfProcedureTurnLeg(leadTransition.Legs, piLeg);
        if (piIndex <= 0)
        {
            return minAlt;
        }

        CifpLeg intoFix = leadTransition.Legs[piIndex - 1];
        return intoFix.FixIdentifier.Equals(piLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase) ? (AltitudeFloorFt(intoFix) ?? minAlt) : minAlt;
    }

    private static int IndexOfProcedureTurnLeg(IReadOnlyList<CifpLeg> legs, CifpLeg piLeg)
    {
        for (int i = 0; i < legs.Count; i++)
        {
            if ((legs[i].PathTerminator == CifpPathTerminator.PI) && EndsAtFixName(legs[i], piLeg))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The legs that can publish a procedure turn's inbound course, best first: the legs after the PI leg in its
    /// own transition that end at the PT fix with a course (KACK S24: PI ACK then CF ACK 239.6), then the common
    /// legs that do (KCCR S19R: CF CCR 190.6, the FAF leg), the FAF leg first.
    /// </summary>
    private static List<CifpLeg> ProcedureTurnInboundCandidates(CifpApproachProcedure procedure, CifpLeg piLeg)
    {
        bool EndsAtFixWithCourse(CifpLeg leg) =>
            leg.FixIdentifier.Equals(piLeg.FixIdentifier, StringComparison.OrdinalIgnoreCase) && (leg.OutboundCourse is not null);

        var candidates = new List<CifpLeg>();
        foreach (CifpTransition transition in procedure.Transitions.Values)
        {
            int piIndex = transition.Legs.ToList().FindIndex(l => (l.PathTerminator == CifpPathTerminator.PI) && EndsAtFixName(l, piLeg));
            if (piIndex >= 0)
            {
                candidates.AddRange(transition.Legs.Skip(piIndex + 1).Where(EndsAtFixWithCourse));
                break;
            }
        }

        List<CifpLeg> commonIntoFix = [.. procedure.CommonLegs.Where(EndsAtFixWithCourse)];
        candidates.AddRange(commonIntoFix.Where(l => l.FixRole == CifpFixRole.FAF));
        candidates.AddRange(commonIntoFix.Where(l => l.FixRole != CifpFixRole.FAF));
        return candidates;
    }

    private static bool EndsAtFixName(CifpLeg leg, CifpLeg other) =>
        leg.FixIdentifier.Equals(other.FixIdentifier, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The true inbound course of a procedure turn: the published course of the first of
    /// <paramref name="legsIntoFix"/>, converted with its reference's declination. Falls back to the final
    /// approach course when there is none.
    /// </summary>
    private static TrueHeading ResolveProcedureTurnInboundCourse(
        CifpLeg piLeg,
        IReadOnlyList<CifpLeg> legsIntoFix,
        string airportId,
        LatLon fixPosition,
        TrueHeading finalCourse
    )
    {
        CifpLeg? inboundLeg = legsIntoFix.Count > 0 ? legsIntoFix[0] : null;
        if (inboundLeg?.OutboundCourse is not { } inboundMagDeg)
        {
            Log.ProcedureTurnNoLegIntoCarriesA(piLeg.FixIdentifier);

            return finalCourse;
        }

        double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination(
            inboundLeg.RecommendedNavaidId,
            CifpNavaidRef.ForLeg(inboundLeg),
            airportId,
            fixPosition
        );
        return new MagneticHeading(inboundMagDeg).ToTrue(declination);
    }

    /// <summary>
    /// The leg naming the navaid a hold leg's course is referenced to (its identifier, region and kind): the hold leg
    /// itself when it names one, else the nearest preceding leg ending at the same fix (KCCR S19R missed approach: HM REJOY
    /// names none, the CF CCR leg into REJOY names CCR). Null for an RNAV hold, which then converts with the airport's
    /// variation of record.
    /// </summary>
    private static CifpLeg? HoldNavaidLeg(IReadOnlyList<CifpLeg> legs, int holdIndex)
    {
        CifpLeg holdLeg = legs[holdIndex];
        if (!string.IsNullOrWhiteSpace(holdLeg.RecommendedNavaidId))
        {
            return holdLeg;
        }

        for (int i = holdIndex - 1; i >= 0; i--)
        {
            if (EndsAtFixName(legs[i], holdLeg))
            {
                return string.IsNullOrWhiteSpace(legs[i].RecommendedNavaidId) ? null : legs[i];
            }
        }

        return null;
    }

    /// <summary>
    /// The leg naming the hold-in-lieu leg's navaid (<see cref="HoldNavaidLeg"/>), from whichever leg list carries the leg.
    /// </summary>
    internal static CifpLeg? HoldInLieuNavaidLeg(CifpApproachProcedure procedure, CifpLeg holdLeg)
    {
        foreach (IReadOnlyList<CifpLeg> legs in procedure.Transitions.Values.Select(t => t.Legs).Append(procedure.CommonLegs))
        {
            int holdIndex = legs.ToList().IndexOf(holdLeg);
            if (holdIndex >= 0)
            {
                return HoldNavaidLeg(legs, holdIndex);
            }
        }

        return string.IsNullOrWhiteSpace(holdLeg.RecommendedNavaidId) ? null : holdLeg;
    }

    private static int RoundToWholeDegree(TrueHeading heading) => (int)Math.Round(heading.Degrees) % 360;

    internal static List<ApproachFix> BuildApproachFixesWithTransition(CifpTransition transition, CifpApproachProcedure procedure)
    {
        List<ApproachFix> transitionFixes = BuildFixesFromLegs(transition.Legs, stopAtMahp: false);
        List<ApproachFix> commonFixes = BuildFixesFromLegs(procedure.CommonLegs, stopAtMahp: true);

        // Trim common-leg fixes that the transition has already passed. Standard case
        // (e.g. FRA transition ending at DLRAY, common starts at DLRAY): drop the index-0
        // duplicate. HILPT case (e.g. MOD transition ending at ZELAT(HF), common is
        // [DLRAY, ZELAT(FAF), RW28R]): the transition's HF leg establishes the aircraft
        // inbound at the FAF, so drop everything in common up to and including ZELAT —
        // DLRAY is the IAF for a different feeder (FRA/PXN) and would route the aircraft
        // ~13 nm past the IAF on the wrong side of the FAC.
        if (transitionFixes.Count > 0 && commonFixes.Count > 0)
        {
            string transitionEndFix = transitionFixes[^1].Name;
            int idxInCommon = commonFixes.FindIndex(f => f.Name.Equals(transitionEndFix, StringComparison.OrdinalIgnoreCase));
            if (idxInCommon >= 0)
            {
                commonFixes.RemoveRange(0, idxInCommon + 1);
            }
        }

        transitionFixes.AddRange(commonFixes);
        return transitionFixes;
    }

    internal static List<ApproachFix> BuildApproachFixes(CifpApproachProcedure procedure) =>
        BuildFixesFromLegs(procedure.CommonLegs, stopAtMahp: true);

    private static List<ApproachFix> BuildFixesFromLegs(IReadOnlyList<CifpLeg> legs, bool stopAtMahp)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var result = new List<ApproachFix>();
        (double Lat, double Lon)? previousFixPos = null;

        for (int i = 0; i < legs.Count; i++)
        {
            CifpLeg leg = legs[i];
            if (string.IsNullOrEmpty(leg.FixIdentifier))
            {
                continue;
            }

            // Skip past MAP (missed approach) — those are in MissedApproachLegs already
            if (stopAtMahp && leg.FixRole == CifpFixRole.MAP)
            {
                break;
            }

            // Skip procedure turn legs (handled by hold-in-lieu)
            if (leg.PathTerminator == CifpPathTerminator.PI)
            {
                continue;
            }

            (double Lat, double Lon)? pos = leg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            // RF leg: expand arc from previous fix to terminator fix
            if (
                leg.PathTerminator == CifpPathTerminator.RF
                && leg.ArcCenterLat is not null
                && leg.ArcCenterLon is not null
                && leg.ArcRadiusNm is not null
                && previousFixPos is not null
            )
            {
                ExpandApproachArcFixes(
                    result,
                    leg.ArcCenterLat.Value,
                    leg.ArcCenterLon.Value,
                    leg.ArcRadiusNm.Value,
                    previousFixPos.Value,
                    pos.Value,
                    leg.TurnDirection
                );
            }

            // AF leg: expand DME arc from previous fix to terminator fix
            if (
                leg.PathTerminator == CifpPathTerminator.AF
                && leg.RecommendedNavaidId is not null
                && leg.Rho is not null
                && previousFixPos is not null
            )
            {
                (double Lat, double Lon)? navaidPos = navDb.GetFixPosition(leg.RecommendedNavaidId);
                if (navaidPos is not null)
                {
                    ExpandApproachArcFixes(
                        result,
                        navaidPos.Value.Lat,
                        navaidPos.Value.Lon,
                        leg.Rho.Value,
                        previousFixPos.Value,
                        pos.Value,
                        leg.TurnDirection
                    );
                }
            }

            AddOrMergeFix(
                result,
                new ApproachFix(
                    leg.FixIdentifier,
                    pos.Value.Lat,
                    pos.Value.Lon,
                    leg.Altitude,
                    leg.Speed?.SpeedKts,
                    leg.FixRole,
                    CountsFlyOver(leg, (i + 1 < legs.Count) ? legs[i + 1] : null)
                )
                {
                    SpeedType = leg.Speed?.Type ?? CifpSpeedRestrictionType.AtOrBelow,
                }
            );
            previousFixPos = (pos.Value.Lat, pos.Value.Lon);
        }

        return result;
    }

    /// <summary>
    /// Whether the leg's fly-over flag counts toward its fix: a flag coding only the entry to a course reversal does not, since
    /// a straight-in clearance skips the reversal and the fix is flown by; the FAF and MAP are fly-over whatever follows them,
    /// as the approach clearance forces them so.
    /// </summary>
    private static bool CountsFlyOver(CifpLeg leg, CifpLeg? nextLeg) =>
        (leg.FixRole is CifpFixRole.FAF or CifpFixRole.MAP) || (leg.IsFlyOver && !IsCourseReversal(nextLeg));

    /// <summary>Whether the leg is a course reversal: a hold in lieu (HF, HM, HA) or a procedure turn (PI).</summary>
    private static bool IsCourseReversal(CifpLeg? leg) =>
        leg?.PathTerminator is CifpPathTerminator.HF or CifpPathTerminator.HM or CifpPathTerminator.HA or CifpPathTerminator.PI;

    private static void ExpandApproachArcFixes(
        List<ApproachFix> result,
        double centerLat,
        double centerLon,
        double radiusNm,
        (double Lat, double Lon) previousFix,
        (double Lat, double Lon) terminatorFix,
        char? turnDirection
    )
    {
        double startBearing = GeoMath.BearingTo(centerLat, centerLon, previousFix.Lat, previousFix.Lon);
        double endBearing = GeoMath.BearingTo(centerLat, centerLon, terminatorFix.Lat, terminatorFix.Lon);
        bool turnRight = GeoMath.ResolveArcTurnRight(turnDirection, startBearing, endBearing);

        List<(double Lat, double Lon)> arcPoints = GeoMath.GenerateArcPoints(centerLat, centerLon, radiusNm, startBearing, endBearing, turnRight);

        // Insert intermediate points (skip the last one — that's the terminator fix)
        for (int i = 0; i < arcPoints.Count - 1; i++)
        {
            result.Add(new ApproachFix($"ARC{i + 1:D2}", arcPoints[i].Lat, arcPoints[i].Lon));
        }
    }

    private static List<ApproachFix> TrimToNavRouteConnection(List<ApproachFix> fixes, AircraftState aircraft)
    {
        int first = FirstNavRouteFixIndex(fixes, aircraft);
        return first >= 0 ? fixes.GetRange(first, fixes.Count - first) : fixes;
    }

    /// <summary>The index of the first of <paramref name="fixes"/> on the aircraft's navigation route, or -1 when none is.</summary>
    private static int FirstNavRouteFixIndex(List<ApproachFix> fixes, AircraftState aircraft)
    {
        var navNames = new HashSet<string>(aircraft.Targets.NavigationRoute.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        return fixes.FindIndex(f => navNames.Contains(f.Name));
    }

    /// <summary>
    /// JAPP's entry: from the first of <paramref name="fixes"/> on the aircraft's navigation route (the fix it proceeds to or
    /// holds a crossing at), else from the nearest IAF or IF ahead of it.
    /// </summary>
    private static List<ApproachFix> JoinEntryFixes(List<ApproachFix> fixes, AircraftState aircraft)
    {
        int first = FirstNavRouteFixIndex(fixes, aircraft);
        return first >= 0 ? fixes.GetRange(first, fixes.Count - first) : TrimToNearestEntry(fixes, aircraft);
    }

    /// <summary>
    /// A CAPP naming its own AT or DCT fix enters there: at that fix of <paramref name="fixes"/> when it is one, the fixes
    /// before it dropped, else with the fix put in front of them; the CAPP's own crossing altitude is stamped on that entry
    /// (<see cref="WithClearanceCrossing"/>). Without either fix, <paramref name="fixes"/> unchanged.
    /// </summary>
    private static List<ApproachFix> WithClearanceEntryFix(List<ApproachFix> fixes, ClearedApproachCommand cmd)
    {
        (string? name, double? lat, double? lon) =
            ((cmd.AtFix is not null) && (cmd.AtFixLat is not null) && (cmd.AtFixLon is not null))
                ? (cmd.AtFix, cmd.AtFixLat, cmd.AtFixLon)
                : (cmd.DctFix, cmd.DctFixLat, cmd.DctFixLon);
        if ((name is null) || (lat is not { } entryLat) || (lon is not { } entryLon))
        {
            return fixes;
        }

        int index = fixes.FindIndex(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            List<ApproachFix> trimmed = fixes.GetRange(index, fixes.Count - index);
            trimmed[0] = WithClearanceCrossing(trimmed[0], cmd);
            return trimmed;
        }

        fixes.Insert(0, WithClearanceCrossing(new ApproachFix(name, entryLat, entryLon), cmd));
        return fixes;
    }

    /// <summary>
    /// <paramref name="fix"/> carrying the crossing altitude given in the CAPP itself as its ATC-issued restriction, crossed
    /// there as a carried CFIX is (<see cref="CarryControllerCrossings"/>); unchanged when the CAPP gives none.
    /// </summary>
    private static ApproachFix WithClearanceCrossing(ApproachFix fix, ClearedApproachCommand cmd) =>
        ((cmd.CrossFixAltitude is { } crossingFt) && (crossingFt > 0))
            ? fix with
            {
                Altitude = FlightCommandHandler.ToAltitudeRestriction(crossingFt, cmd.CrossFixAltType ?? CrossFixAltitudeType.At),
            }
            : fix;

    /// <summary>
    /// A leg ending at the fix the leg before it ended at (a TF to an IAF, then the IAF's HF hold) adds no point to fly: one
    /// entry keeps the earlier leg's crossing altitude and speed, the first role either leg codes, and fly-over when either
    /// leg flies over. The hold itself is the hold leg's own phase.
    /// </summary>
    private static void AddOrMergeFix(List<ApproachFix> fixes, ApproachFix fix)
    {
        if ((fixes.Count == 0) || !fixes[^1].Name.Equals(fix.Name, StringComparison.OrdinalIgnoreCase))
        {
            fixes.Add(fix);
            return;
        }

        ApproachFix earlier = fixes[^1];
        bool earlierHasSpeed = earlier.SpeedKts is not null;
        fixes[^1] = earlier with
        {
            Altitude = earlier.Altitude ?? fix.Altitude,
            SpeedKts = earlierHasSpeed ? earlier.SpeedKts : fix.SpeedKts,
            SpeedType = earlierHasSpeed ? earlier.SpeedType : fix.SpeedType,
            Role = (earlier.Role != CifpFixRole.None) ? earlier.Role : fix.Role,
            IsFlyOver = earlier.IsFlyOver || fix.IsFlyOver,
        };
    }

    /// <summary>
    /// A crossing the controller gave at a fix of the approach before clearing it stays binding at that fix (7110.65
    /// 4-8-1.b.2, AIM 5-4-7.f): its altitude, of its own kind, replaces the published one there. Its speed replaces the
    /// published speed only when given in the clearance's own transmission, <paramref name="transmissionId"/>: an approach
    /// clearance cancels the speeds assigned before it unless they are restated (7110.65 5-7-1). Past the fix the published
    /// altitudes govern; nothing reverts to an earlier assigned altitude.
    /// </summary>
    private static List<ApproachFix> CarryControllerCrossings(List<ApproachFix> fixes, IReadOnlyList<NavigationTarget> route, int transmissionId)
    {
        var carried = new List<ApproachFix>(fixes.Count);
        foreach (ApproachFix fix in fixes)
        {
            NavigationTarget? crossing = route.FirstOrDefault(t => t.Name.Equals(fix.Name, StringComparison.OrdinalIgnoreCase));
            ApproachFix kept = crossing is null ? fix : WithControllerCrossing(fix, crossing, transmissionId);
            if (!ReferenceEquals(kept, fix) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.ControllerCrossingCarriedOntoApproachFix(fix.Name, kept.Altitude, kept.SpeedKts);
            }

            carried.Add(kept);
        }

        return carried;
    }

    private static ApproachFix WithControllerCrossing(ApproachFix fix, NavigationTarget crossing, int transmissionId)
    {
        ApproachFix carried = crossing.AltitudeRestriction is { Source: CifpAltitudeRestrictionSource.Atc } altitude
            ? fix with
            {
                Altitude = altitude,
            }
            : fix;
        if ((transmissionId != 0) && (crossing.SpeedTransmissionId == transmissionId) && (crossing.SpeedRestriction is { } speed))
        {
            carried = carried with { SpeedKts = speed.SpeedKts, SpeedType = speed.Type, SpeedTransmissionId = transmissionId };
        }

        return carried;
    }

    /// <summary>
    /// A rebuilt chain's fixes carrying the crossing the chain it replaces holds at the same fix, as
    /// <see cref="CarryControllerCrossings"/> put it there: the altitude of its own kind, and the speed (7110.65 4-8-1.b.2,
    /// AIM 5-4-7.f). A fix the old chain does not hold is left as the procedure publishes it.
    /// </summary>
    internal static List<ApproachFix> CarryChainCrossings(List<ApproachFix> fixes, IReadOnlyList<ApproachFix> chain)
    {
        var carried = new List<ApproachFix>(fixes.Count);
        foreach (ApproachFix fix in fixes)
        {
            ApproachFix? crossing = chain.FirstOrDefault(f => f.Name.Equals(fix.Name, StringComparison.OrdinalIgnoreCase));
            carried.Add(crossing is null ? fix : WithChainCrossing(fix, crossing));
        }

        return carried;
    }

    private static ApproachFix WithChainCrossing(ApproachFix fix, ApproachFix crossing)
    {
        ApproachFix carried =
            (crossing.Altitude is { Source: CifpAltitudeRestrictionSource.Atc } altitude)
                ? fix with
                {
                    Altitude = altitude,
                    CrossingTransmissionId = crossing.CrossingTransmissionId,
                    HoldAfterAltitudeFt = crossing.HoldAfterAltitudeFt,
                }
                : fix;
        return (crossing.SpeedKts is { } speed)
            ? carried with
            {
                SpeedKts = speed,
                SpeedType = crossing.SpeedType,
                SpeedTransmissionId = crossing.SpeedTransmissionId,
            }
            : carried;
    }

    /// <summary>
    /// The approach navigation, with a hold-in-lieu flown on reaching its fix: the fixes up to the hold fix, the hold, then
    /// the fixes past it. Without a hold, one navigation phase. <see cref="BuildHoldInLieuPhase"/> builds a hold only at one
    /// of the fixes it is given, these <paramref name="fixes"/>, so the hold's fix is always among them.
    /// </summary>
    internal static void AddNavigationAndHold(
        PhaseList phases,
        List<ApproachFix> fixes,
        HoldingPatternPhase? hold,
        ProcedureTurnInbound? postTurnJoin
    )
    {
        if (hold is null)
        {
            if (fixes.Count > 0)
            {
                phases.Add(new ApproachNavigationPhase { Fixes = fixes, PostTurnJoin = postTurnJoin });
            }

            return;
        }

        int holdIndex = fixes.FindIndex(f => f.Name.Equals(hold.FixName, StringComparison.OrdinalIgnoreCase));
        if (holdIndex < 0)
        {
            throw new InvalidOperationException($"The hold-in-lieu fix {hold.FixName} is not among the approach fixes.");
        }

        phases.Add(new ApproachNavigationPhase { Fixes = fixes.GetRange(0, holdIndex + 1), PostTurnJoin = postTurnJoin });
        phases.Add(hold);
        if (holdIndex + 1 < fixes.Count)
        {
            phases.Add(new ApproachNavigationPhase { Fixes = fixes.GetRange(holdIndex + 1, fixes.Count - holdIndex - 1) });
        }
    }

    private static ApproachClearance BuildClearance(
        CifpApproachProcedure procedure,
        CifpTransition? transition,
        string airport,
        FinalApproachCourseResult fac,
        RunwayInfo approachRunway,
        bool force
    )
    {
        List<ApproachFix> missedFixes = BuildMissedApproachFixes(procedure, approachRunway);
        int? turnTriggerFt = GetMissedApproachTurnTriggerFt(procedure, missedFixes);

        return new ApproachClearance
        {
            TransitionName = transition?.Name,
            ApproachId = procedure.ApproachId,
            AirportCode = airport,
            RunwayId = procedure.Runway!,
            FinalApproachCourse = fac.Course,
            FinalApproachAnchorLat = fac.AnchorLat,
            FinalApproachAnchorLon = fac.AnchorLon,
            Procedure = procedure,
            MissedApproachFixes = missedFixes,
            MissedApproachTurnTriggerFt = turnTriggerFt,
            MissedApproachFirstLegCourse = (turnTriggerFt is null) ? null : GetMissedApproachFirstLegCourse(procedure, approachRunway),
            MissedApproachFinalHeading = GetMissedApproachFinalHeading(procedure, approachRunway),
            MapHold = ExtractMissedApproachHold(procedure),
            MapAltitudeFt = ExtractMapAltitude(procedure),
            MapDistanceNm = ExtractMapDistance(procedure, approachRunway),
            Force = force,
        };
    }

    private static bool NavRouteContainsFix(AircraftState aircraft, string fixName)
    {
        foreach (NavigationTarget target in aircraft.Targets.NavigationRoute)
        {
            if (target.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Appends approach fixes to the NavigationRoute after the connecting fix.
    /// The first fix in approachFixes is the connecting fix (already in the route),
    /// so we skip it and insert the remaining fixes after it.
    /// </summary>
    private static void AppendApproachFixesToNavRoute(AircraftState aircraft, List<ApproachFix> approachFixes)
    {
        if (approachFixes.Count == 0)
        {
            return;
        }

        // The approach fixes go in place of the clearance-limit direct, never after the airport.
        aircraft.Targets.StripClearanceLimitDirect();
        string connectingFix = approachFixes[0].Name;
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;

        // Find the connecting fix in the route
        int insertAfter = -1;
        for (int i = 0; i < route.Count; i++)
        {
            if (route[i].Name.Equals(connectingFix, StringComparison.OrdinalIgnoreCase))
            {
                insertAfter = i;
                break;
            }
        }

        if (insertAfter < 0)
        {
            return;
        }

        // Superseding deferred CAPP: drop the prior approach tail after the STAR connecting fix.
        if (insertAfter + 1 < route.Count)
        {
            route.RemoveRange(insertAfter + 1, route.Count - insertAfter - 1);
        }

        // Convert approach fixes after the connecting fix to NavigationTargets and insert
        var newTargets = new List<NavigationTarget>();
        for (int i = 1; i < approachFixes.Count; i++)
        {
            ApproachFix fix = approachFixes[i];
            newTargets.Add(
                new NavigationTarget
                {
                    Name = fix.Name,
                    Position = new LatLon(fix.Latitude, fix.Longitude),
                    AltitudeRestriction = fix.Altitude is { } altitude ? altitude with { Source = CifpAltitudeRestrictionSource.Approach } : null,
                    SpeedRestriction = fix.SpeedRestriction,
                    IsFlyOver = fix.IsFlyOver,
                }
            );
        }

        route.InsertRange(insertAfter + 1, newTargets);
    }

    /// <summary>
    /// Activates a pending approach clearance. Called from FlightPhysics when the
    /// NavigationRoute empties and a <see cref="PendingApproachInfo"/> exists.
    /// </summary>
    public static void ActivatePendingApproach(AircraftState aircraft, PendingApproachInfo pending)
    {
        aircraft.Approach.PendingClearance = null;

        // Clear STAR state so stale descent logic doesn't conflict with approach phases
        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;

        // End the list being replaced, as every other approach path does, so its phases end through OnEnd (a held level-off
        // under a Class B shelf hands its cap to the pilot's cap record there). No route to the room's active runways: this
        // handler is not given the dispatch context.
        aircraft.Phases?.Clear(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        aircraft.Phases = new PhaseList { AssignedRunway = pending.AssignedRunway, ActiveApproach = pending.Clearance };
        aircraft.ClearLiftoffForApproachClearance();
        aircraft.Phases.Add(new FinalApproachPhase());
        bool isHeli = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
        aircraft.Phases.Add(isHeli ? new HelicopterLandingPhase() : new LandingPhase());

        // A landing clearance issued while the approach was held reaches the sequence here, exactly as one issued
        // against a live sequence would have.
        if (pending.LandingClearance is { } landingClearance)
        {
            aircraft.Phases.LandingClearance = landingClearance;
            aircraft.Phases.ClearedRunwayId = pending.AssignedRunway.Designator;
        }

        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(ctx);
    }

    private static List<ApproachFix> TrimToNearestEntry(List<ApproachFix> fixes, AircraftState aircraft)
    {
        if (fixes.Count == 0)
        {
            return fixes;
        }

        // Find nearest IAF or IF ahead of aircraft
        int bestIndex = -1;
        double bestDist = double.MaxValue;

        for (int i = 0; i < fixes.Count; i++)
        {
            ApproachFix fix = fixes[i];
            if (fix.Role is not (CifpFixRole.IAF or CifpFixRole.IF))
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(aircraft.Position, new LatLon(fix.Latitude, fix.Longitude));
            double angleDiff = aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearing));

            // Only consider fixes within ±90° of current heading
            if (angleDiff > 90)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(fix.Latitude, fix.Longitude));
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIndex = i;
            }
        }

        if (bestIndex >= 0)
        {
            return fixes.GetRange(bestIndex, fixes.Count - bestIndex);
        }

        // Fallback: use all fixes
        return fixes;
    }

    /// <summary>Clears a deferred approach clearance so it cannot activate after an immediate approach.</summary>
    internal static void ClearPendingApproach(AircraftState aircraft) => aircraft.Approach.PendingClearance = null;

    /// <summary>
    /// Clears arrival procedure state when the destination airport is superseded (APT to another airport).
    ///
    /// Two gates decide what happens. The first is intent: only an aircraft that is actually arriving
    /// somewhere — an approach cleared or pending, a VFR circuit, a go-around, a landing clearance — has an
    /// arrival to lose. A departure never does, airborne or not: <see cref="PhaseList.AssignedRunway"/> is
    /// the DEPARTURE runway while <see cref="InitialClimbPhase"/> owns the climb-out, so an airport test
    /// alone would destroy the climb chain of a jet that had just left the field. The second gate is the
    /// airport: when the arrival is flown to <paramref name="newDestination"/> already, the edit is the RPO
    /// correcting a mis-filed plan toward the airport the aircraft is being worked into, and nothing is
    /// cleared at all — cancelling the approach and wiping the route it is flying would be the opposite of
    /// what was asked. Otherwise the arrival belongs to the airport being left: the whole phase chain goes
    /// through <see cref="CommandDispatcher.ClearPhaseChain"/> (runway assignment and landing clearance with
    /// it, the RPO warned that <paramref name="cancelledBy"/> cancelled it), so a following pattern entry
    /// resolves its runway at the new airport, and the route, STAR, expected approach and destination runway
    /// are dropped. Without such an arrival the destination change is a flight-plan edit that moves only the
    /// clearance limit (AIM 4-4-3.a, 7110.65 §4-3-2.b): the controller's direct, route and assigned heading stand
    /// (AIM 4-4-10.a/b). A STAR to the old airport is the exception (<see cref="CancelStarForNewDestination"/>),
    /// unless it also serves the new one. Departure-only fields such as <see cref="AircraftProcedure.DepartureRunway"/>
    /// are never touched.
    /// </summary>
    internal static void ClearArrivalProcedureState(AircraftState aircraft, string newDestination, string cancelledBy)
    {
        bool hasArrivalIntent = HasArrivalIntent(aircraft);
        string? arrivalAirport =
            aircraft.Phases?.AssignedRunway?.AirportId
            ?? aircraft.Phases?.ActiveApproach?.AirportCode
            ?? aircraft.Approach.PendingClearance?.Clearance.AirportCode;

        if (hasArrivalIntent && arrivalAirport is not null && NavigationDatabase.AirportIdsMatch(arrivalAirport, newDestination))
        {
            return;
        }

        string? cancelledStar = hasArrivalIntent ? null : StarCancelledByDestinationChange(aircraft, newDestination);

        if (hasArrivalIntent && aircraft.Phases is not null)
        {
            CommandDispatcher.ClearPhaseChain(aircraft, cancelledBy);
        }
        else
        {
            // ClearPhaseChain drops the FOLLOW state itself; without a chain to tear down, a FOLLOW aimed
            // at traffic into the old airport still has to go with the rest of the arrival state below.
            Phases.AirborneFollowHelper.ClearFollowState(aircraft);
        }

        ClearPendingApproach(aircraft);
        aircraft.Approach.Expected = null;
        aircraft.ExpectedApproachAdvisedAtSeconds = null;
        aircraft.Procedure.SetDestinationRunway(null, fromStar: false);
        aircraft.Approach.HasReportedFieldInSight = false;
        aircraft.Approach.HasReportedTrafficInSight = false;
        aircraft.Approach.SuppressedVisualLoss = Phases.Tower.AutoGoAroundReasons.None;
        aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);

        if (hasArrivalIntent)
        {
            // The approach or circuit to the old airport is cancelled with the route and heading it was flown on.
            aircraft.Targets.NavigationRoute.Clear();
            aircraft.Targets.AssignedMagneticHeading = null;
            ClearStarState(aircraft);
        }
        else if (cancelledStar is not null)
        {
            CancelStarForNewDestination(aircraft, cancelledStar, cancelledBy);
        }
    }

    private static bool HasArrivalIntent(AircraftState aircraft)
    {
        Phase? current = aircraft.Phases?.CurrentPhase;
        return aircraft.Approach.PendingClearance is not null
            || aircraft.Phases?.ActiveApproach is not null
            || IsArrivalApproachPhase(current)
            || (current is not null && PhaseClearSummary.IsPatternFamily(current))
            || current is GoAroundPhase
            || aircraft.Phases?.LandingClearance is not null;
    }

    /// <summary>
    /// The STAR the aircraft is on when it does not also serve <paramref name="newDestination"/>, else null: a STAR serves
    /// every airport whose procedures publish it (CIFP files a multi-airport STAR such as PIRAT3 under each airport it serves).
    /// </summary>
    private static string? StarCancelledByDestinationChange(AircraftState aircraft, string newDestination) =>
        ((aircraft.Procedure.ActiveStarId is { } starId) && (NavigationDatabase.Instance.GetStar(newDestination, starId) is null)) ? starId : null;

    /// <summary>
    /// Ends the STAR: its id, descend-via mode and floor, and, when a STAR was active, its published speeds the way a vector
    /// off it ends them (7110.65 §5-7-1.e; <see cref="FlightCommandHandler.EndPublishedSpeedFloor"/>).
    /// </summary>
    private static void ClearStarState(AircraftState aircraft)
    {
        if (aircraft.Procedure.ActiveStarId is not null)
        {
            aircraft.Procedure.LastCrossedPublishedSpeedKts = null;
            FlightCommandHandler.EndPublishedSpeedFloor(aircraft);
        }

        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;
    }

    /// <summary>
    /// A STAR to the airport being left, cancelled the way leaving a STAR cancels it (AIM 5-4-1.a.2): the STAR's legs go
    /// wherever they sit in the route, with their published restrictions, and the controller's other legs are kept; the
    /// descend-via mode, its floor and the published speeds go; an aircraft left with no route flies present heading,
    /// assigned; the last assigned altitude is held, or the current one when it was descending via (7110.65 §5-6-2.d NOTE:
    /// without one the FMS may level at the procedure's bottom); and the RPO is told.
    /// </summary>
    private static void CancelStarForNewDestination(AircraftState aircraft, string starId, string cancelledBy)
    {
        string oldDestination = aircraft.FlightPlan.Destination;
        bool wasDescendingVia = aircraft.Procedure.StarViaMode;
        DropStarLegs(aircraft.Targets.NavigationRoute, StarLegNames(oldDestination, starId));
        ClearStarState(aircraft);

        if (aircraft.Targets.NavigationRoute.Count == 0)
        {
            aircraft.Targets.AssignedMagneticHeading = aircraft.MagneticHeading;
        }

        if (wasDescendingVia || (aircraft.Targets.AssignedAltitude is null))
        {
            double held = Math.Round(aircraft.Altitude / 100.0) * 100.0;
            aircraft.Targets.AssignedAltitude = held;
            aircraft.Targets.TargetAltitude = held;
            aircraft.Targets.AltitudeFloor = null;
            aircraft.Targets.AltitudeCeiling = null;
        }

        aircraft.PendingWarnings.Add($"{aircraft.Callsign} STAR {starId} cancelled by {cancelledBy}");
    }

    /// <summary>Every fix of <paramref name="starId"/> at <paramref name="airport"/>, transitions included, and the airport itself.</summary>
    private static HashSet<string> StarLegNames(string airport, string starId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { airport };
        if (NavigationDatabase.Instance.GetStar(airport, starId) is { } star)
        {
            IEnumerable<CifpLeg> legs = star
                .CommonLegs.Concat(star.EnrouteTransitions.Values.SelectMany(t => t.Legs))
                .Concat(star.RunwayTransitions.Values.SelectMany(t => t.Legs));
            names.UnionWith(legs.Select(l => l.FixIdentifier).Where(f => !string.IsNullOrEmpty(f)));
        }

        names.UnionWith(NavigationDatabase.Instance.GetStarBody(starId) ?? []);
        return names;
    }

    /// <summary>
    /// Drops every leg named in <paramref name="names"/>, every arc vertex and the clearance-limit direct, wherever it sits
    /// in the route, so a fix the controller appended after the STAR is kept and the STAR's legs before it, with their
    /// published restrictions, are not. A leg carries no provenance, so a controller's direct to a fix that is also on the
    /// STAR is dropped with the STAR's legs.
    /// </summary>
    private static void DropStarLegs(List<NavigationTarget> route, HashSet<string> names)
    {
        route.RemoveAll(IsDroppable);

        bool IsDroppable(NavigationTarget leg) =>
            leg.IsClearanceLimitDirect || names.Contains(leg.Name) || NavigationTarget.IsSyntheticArcName(leg.Name);
    }

    /// <summary>
    /// True when the aircraft's phase puts it inbound on an arrival approach
    /// (approach-navigation, intercept, final, hold, or procedure turn).
    /// </summary>
    internal static bool IsArrivalApproachPhase(Phase? phase) =>
        phase is ApproachNavigationPhase or InterceptCoursePhase or FinalApproachPhase or HoldingPatternPhase or ProcedureTurnPhase;

    /// <summary>
    /// Widest angle between the aircraft's track and the landing course that still counts as being on
    /// final. A pattern downwind tracks the reciprocal and a base leg tracks across it, so both fall
    /// well outside. Shared with <see cref="RunwayOccupancy"/> so "on final" means one thing.
    /// </summary>
    private const double OnFinalTrackToleranceDeg = RunwayOccupancy.FinalTrackToleranceDeg;

    /// <summary>
    /// True when the aircraft is on final for <paramref name="runway"/>, the position §5-7-1.b.4
    /// describes: "inside the final approach fix <em>on final</em> or a point 5 miles from the runway,
    /// whichever is closer to the runway." Both clauses describe a position on final — distance alone is
    /// not enough. A traffic-pattern downwind sits roughly a mile abeam the runway, so testing distance
    /// by itself gated the entire circuit and made a tower speed instruction to pattern traffic
    /// impossible, even though §3-8-1 lists speed among the tower's sequencing tools.
    ///
    /// Established on an approach counts regardless of track — that also keeps the over-the-runway
    /// segment of a low approach gated. Otherwise the aircraft must both be tracking the landing course
    /// and still be flying toward the threshold, so the upwind leg (same heading, opposite side, flying
    /// away) is not mistaken for final.
    /// </summary>
    /// <param name="aircraft">The aircraft being tested.</param>
    /// <param name="runway">The landing runway end.</param>
    /// <param name="layout">
    /// The ground layout the runway's threshold displacement is read from
    /// (<see cref="LandingThreshold.Resolve(RunwayInfo, AirportGroundLayout?)"/>): the threshold being flown toward is
    /// the landing one, so an aircraft over the departures-only pavement behind a displaced threshold is still on final
    /// rather than past it. Null — no ground map for the field — falls back to the pavement threshold.
    /// </param>
    internal static bool IsOnFinal(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (aircraft.Phases?.EffectivePhase is FinalApproachPhase or LandingPhase or LowApproachPhase)
        {
            return true;
        }

        if (aircraft.TrueTrack.AbsAngleTo(runway.TrueHeading) > OnFinalTrackToleranceDeg)
        {
            return false;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        double bearingToThreshold = GeoMath.BearingTo(aircraft.Position, threshold);
        return aircraft.TrueTrack.AbsAngleTo(new TrueHeading(bearingToThreshold)) <= 90.0;
    }

    /// <summary>
    /// True when the aircraft is inbound to land — being vectored or established on an
    /// approach, or cleared to land (including in the pattern). This is the trigger for
    /// the §5-7-1.b.4 5nm-final speed gate (reject new assignments, auto-cancel an
    /// explicit ATC speed). A departure — which carries an <c>AssignedRunway</c> for its
    /// departure runway but has no landing/approach clearance — and a go-around (climbing
    /// out) are deliberately excluded so neither is blocked from a speed assignment.
    /// </summary>
    internal static bool IsInboundToLand(AircraftState aircraft)
    {
        PhaseList? phases = aircraft.Phases;
        if ((phases is null) || (phases.EffectivePhase is GoAroundPhase))
        {
            return false;
        }

        return (phases.LandingClearance is not null) || (phases.ActiveApproach is not null) || IsArrivalApproachPhase(phases.EffectivePhase);
    }

    /// <summary>
    /// An approach clearance cancels any previously assigned speed (7110.65 5-7-1.d; AIM 4-4-12.g) and ends the STAR's
    /// last-crossed published speed with the STAR (7110.65 5-7-1.e and NOTE). The dispatcher puts back a speed accepted
    /// in the clearance's transmission (<see cref="NavigationCommandHandler.SpeedStandsUnderClearance"/>; 7110.65 5-7-1.c). The
    /// same-runway in-trail reduction's ceiling is not a speed the clearance cancels: it belongs to that pass and is
    /// restated with the clearance (<see cref="RestateStandingInTrailReduction"/>).
    /// </summary>
    internal static void CancelSpeedsForApproachClearance(AircraftState aircraft)
    {
        double? ceiling = aircraft.Targets.SpeedCeiling;
        FlightCommandHandler.CancelAssignedSpeed(aircraft);
        if ((aircraft.Approach.SameRunwayProtectionCeilingKts is { } standingReductionKts) && (ceiling == standingReductionKts))
        {
            aircraft.Targets.SpeedCeiling = ceiling;
        }

        aircraft.Procedure.LastCrossedPublishedSpeedKts = null;
    }

    /// <summary>
    /// Says out loud a same-runway in-trail reduction that outlives the approach clearance. The clearance cancels the
    /// speed restrictions above (§5-7-1), but the reduction the simulated TRACON is holding this arrival to is not one
    /// of them — it is re-stamped every tick and the aircraft keeps flying it — and §5-7-1.c requires a previously
    /// assigned speed to be restated at the time the approach clearance is issued if it is to stay in force, because
    /// AIM 4-4-12.g otherwise has the pilot making their own speed adjustments once cleared. Nothing is written to the
    /// aircraft: <see cref="ControlTargets.SpeedCeiling"/> belongs to that pass, and this is only the controller
    /// saying it.
    ///
    /// <para>A latched simulated-tower instruction is not restated. What that arrival was told is "reduce to final
    /// approach speed" — a speed below the §5-7-3.c minima under §5-7-3.f, and never a number — so the approach
    /// controller issuing the clearance has neither the instruction nor the figure to restate.</para>
    /// </summary>
    internal static void RestateStandingInTrailReduction(AircraftState aircraft)
    {
        if (aircraft.Approach.SameRunwayProtectionFasInstructed)
        {
            return;
        }

        if (aircraft.Approach.SameRunwayProtectionCeilingKts is not { } standingReductionKts)
        {
            return;
        }

        aircraft.PendingNotifications.Add(
            SameRunwayArrivalProtection.RestatementLine(
                aircraft.Track.Owner?.Callsign ?? SameRunwayArrivalProtection.SimulatedApproachControllerLabel,
                aircraft.Callsign,
                standingReductionKts
            )
        );
    }

    /// <summary>
    /// The heading a join is judged from; on a usable assigned heading, that heading and how far the aircraft flies along it to
    /// the centerline.
    /// </summary>
    private readonly record struct JoinBasis(TrueHeading Heading, MagneticHeading? UsableAssigned, double DistanceToCenterlineNm);

    /// <summary>
    /// A visual clearance's join basis and whether the aircraft is past the join: beyond the landing threshold, or an
    /// angled join inside its intercept point with that point behind the aircraft and no own-heading intercept to fly.
    /// Past the join the final lies behind the aircraft and the visual is a pattern entry whatever the heading. An
    /// own-heading join carries the distance its heading flies to the centerline, which the intercept phase times.
    /// </summary>
    private readonly record struct VisualJoin(JoinBasis Basis, bool PastJoin, OwnHeadingJoin? OwnHeading);

    /// <summary>
    /// A no-vector angled join flown on the aircraft's own heading: how far the heading flies to the extended centerline,
    /// and how far from the landing threshold the heading meets it.
    /// </summary>
    private readonly record struct OwnHeadingJoin(double DistanceToCenterlineNm, double MeetingFromThresholdNm);

    /// <summary>
    /// The heading a join onto a final course is judged from: the assigned heading, in true terms, when it is usable, else the
    /// current heading. The assigned heading is usable when the pilot, holding it, meets the course's extended centerline
    /// (drawn <see cref="ExtendedCenterlineNm"/> out from the anchor) ahead, on the approach side of the anchor. An aircraft
    /// still turning onto its vector is judged by the vector. Read before an approach clearance nulls the assigned heading.
    /// </summary>
    private static JoinBasis JudgedJoinHeading(AircraftState aircraft, TrueHeading finalCourse, LatLon anchor) =>
        JudgedJoinHeading(aircraft, aircraft.Targets.AssignedMagneticHeading, finalCourse, anchor);

    /// <summary>
    /// The heading a join onto a final course is judged from when the pilot holds <paramref name="vector"/>, as
    /// <see cref="JudgedJoinHeading(AircraftState, TrueHeading, LatLon)"/> judges the assigned heading.
    /// </summary>
    private static JoinBasis JudgedJoinHeading(AircraftState aircraft, MagneticHeading? vector, TrueHeading finalCourse, LatLon anchor)
    {
        if (vector is not { } assigned)
        {
            return new JoinBasis(aircraft.TrueHeading, null, 0.0);
        }

        TrueHeading assignedTrue = assigned.ToTrue(aircraft.Declination);
        // Long enough to reach every point of the extended centerline, so usability is the geometry alone.
        double rayNm = GeoMath.DistanceNm(aircraft.Position, anchor) + ExtendedCenterlineNm;
        LatLon rayEnd = GeoMath.ProjectPoint(aircraft.Position, assignedTrue, rayNm);
        LatLon centerlineOuter = GeoMath.ProjectPoint(anchor, finalCourse.ToReciprocal(), ExtendedCenterlineNm);
        double? distanceNm = GeoMath.SegmentsIntersect(aircraft.Position, rayEnd, centerlineOuter, anchor) is { } hit
            ? GeoMath.DistanceNm(aircraft.Position, hit.Point)
            : null;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.JoinAssignedTrue(
                aircraft.Callsign,
                assigned.Degrees,
                assignedTrue.Degrees,
                distanceNm is { } d
                    ? $"meets the centerline {d:F1}nm ahead: judged from it"
                    : "misses the centerline: judged from the current heading"
            );
        }

        return distanceNm is { } dist ? new JoinBasis(assignedTrue, assigned, dist) : new JoinBasis(aircraft.TrueHeading, null, 0.0);
    }

    /// <summary>
    /// Cross-track from the extended centerline within which an aircraft on a vector counts as already established on a
    /// visual's final, so it flies the straight-in rather than an intercept. A judgement value, not an FAA figure.
    /// </summary>
    private const double EstablishedCrossTrackNm = 0.1;

    /// <summary>
    /// Heading off the final course within which an aircraft on a vector counts as already established on a visual's final.
    /// A judgement value, not an FAA figure.
    /// </summary>
    private const double EstablishedHeadingDeg = 5.0;

    /// <summary>
    /// Height above the landing threshold's elevation within which an aircraft over the runway counts as established on
    /// the final rather than as a pattern entry. Matches the 100 ft YAAT commits a go-around at; a judgement value, not
    /// an FAA figure.
    /// </summary>
    private const double EstablishedOverRunwayMaxAglFt = 100.0;

    /// <summary>
    /// The closest to the landing threshold that a no-vector angled join's own heading may meet the extended centerline
    /// (jets) for the clearance to hold that heading and intercept like a vectored join instead of entering the pattern.
    /// A YAAT judgement from the aviation review, not an FAA figure.
    /// </summary>
    private const double MinOwnHeadingJoinDistJetNm = 1.5;

    /// <summary>
    /// <see cref="MinOwnHeadingJoinDistJetNm"/> for every type that is not a jet. A YAAT judgement from the aviation
    /// review, not an FAA figure.
    /// </summary>
    private const double MinOwnHeadingJoinDistOtherNm = 1.0;

    /// <summary>The widest join off the final course that still joins it directly, for the heading the join is judged from.</summary>
    private static double MaxJoinAngleDeg(JoinBasis join) => (join.UsableAssigned is null) ? MaxOwnHeadingVisualJoinAngleDeg : MaxVisualJoinAngleDeg;

    /// <summary>
    /// A visual clearance's join onto the final when the join heading is within <see cref="MaxJoinAngleDeg"/> of it (120° from
    /// a usable assigned heading, 90° otherwise) and the final still lies ahead (see <see cref="ResolveVisualJoin"/>); false
    /// otherwise, for the pattern entry. On a usable assigned heading the pilot holds it until intercepting the final at any
    /// cut (AIM 5-4-6.h.2; the 7110.65 30-degree intercept limit binds the controller, not the pilot), unless already
    /// established on the final. Without one, the straight-in within 30 degrees and the angled join beyond.
    /// </summary>
    private static bool TryAddVisualJoinToFinal(
        AircraftState aircraft,
        PhaseList phases,
        RunwayInfo approachRunway,
        VisualJoin visualJoin,
        AircraftCategory category
    )
    {
        JoinBasis join = visualJoin.Basis;
        double angleOff = join.Heading.AbsAngleTo(approachRunway.TrueHeading);
        if ((angleOff > MaxJoinAngleDeg(join)) || visualJoin.PastJoin)
        {
            return false;
        }

        bool holdsVector = (join.UsableAssigned is not null) && !IsEstablishedOnFinal(aircraft, approachRunway, angleOff);
        if ((angleOff > 30.0) || holdsVector)
        {
            // Angled join: hold a usable assigned heading to the centerline, or navigate to an intercept point; then final
            AddAngledVisualJoin(aircraft, phases, approachRunway, visualJoin, category);
        }

        phases.Add(new FinalApproachPhase());
        phases.Add(category == AircraftCategory.Helicopter ? new HelicopterLandingPhase() : new LandingPhase());
        return true;
    }

    /// <summary>
    /// The aircraft is already on the runway's final: within <see cref="EstablishedCrossTrackNm"/> of the extended centerline
    /// and its join heading, <paramref name="angleOff"/> degrees off the final course, within <see cref="EstablishedHeadingDeg"/>.
    /// </summary>
    private static bool IsEstablishedOnFinal(AircraftState aircraft, RunwayInfo approachRunway, double angleOff)
    {
        var threshold = new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude);
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, approachRunway.TrueHeading));
        return (crossTrackNm <= EstablishedCrossTrackNm) && (angleOff <= EstablishedHeadingDeg);
    }

    /// <summary>
    /// The distance from the landing threshold at which a no-vector angled join's intercept point is placed: the point an
    /// aircraft without a usable assigned heading navigates to when it joins an angled final.
    /// </summary>
    private static double AngledJoinInterceptDistNm(AircraftCategory category) => category is AircraftCategory.Jet ? 5.0 : 3.0;

    private static double MinOwnHeadingJoinDistNm(AircraftCategory category) =>
        category is AircraftCategory.Jet ? MinOwnHeadingJoinDistJetNm : MinOwnHeadingJoinDistOtherNm;

    /// <summary>
    /// The pilot's refusal of a visual clearance whose direct join on the assigned heading rates Marginal or worse on the
    /// base-descent check (<see cref="VisualJoinDescent"/>): "unable, too high for runway 29L, request vectors", said once
    /// through the refusal's unable, with the assigned heading and altitude left in force. Null otherwise, and always for
    /// CVAF (the RPO override) and the follow form.
    /// </summary>
    private static CommandResult? RefuseVisualJoinTooHigh(
        ClearedVisualApproachCommand cmd,
        AircraftState aircraft,
        RunwayInfo approachRunway,
        VisualJoin visualJoin,
        AircraftCategory category
    )
    {
        if (cmd.Force || (cmd.FollowCallsign is not null) || visualJoin.PastJoin)
        {
            return null;
        }

        if (
            VisualJoinDescent(aircraft, approachRunway, visualJoin.Basis, category)
            is not (BaseDescentFeasibility.Marginal or BaseDescentFeasibility.Infeasible)
        )
        {
            return null;
        }

        string runway = RunwayIdentifier.ToDisplayDesignator(approachRunway.Designator);
        return new CommandResult(false, $"Unable, too high for runway {runway}, request vectors")
        {
            PilotUnable = PilotResponder.BuildUnableTooHighRequestVectors(aircraft, approachRunway.Designator),
        };
    }

    /// <summary>
    /// Test hook: rates the same join <see cref="TryClearedVisualApproach"/> judges, the direct join on the aircraft's present
    /// assigned heading, with the base-descent check (<see cref="PatternCommandHandler.EvaluateBaseDescent"/>, the check behind
    /// ERB's "unable, too high for base"), so a test can assert the rating before it clears. Null when that join is not a held
    /// vector onto the final.
    /// </summary>
    internal static BaseDescentFeasibility? EvaluateVisualJoinDescent(AircraftState aircraft, RunwayInfo approachRunway)
    {
        var threshold = new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude);
        JoinBasis join = JudgedJoinHeading(aircraft, approachRunway.TrueHeading, threshold);
        return VisualJoinDescent(aircraft, approachRunway, join, AircraftCategorization.Categorize(aircraft.AircraftType));
    }

    /// <summary>
    /// The base-descent rating of a direct join that holds a usable assigned heading to the final: the leg flown along that
    /// heading to the extended centerline is the base, and the point it meets the centerline is where it turns final. Null
    /// without a usable assigned heading, beyond <see cref="MaxJoinAngleDeg"/> off the final (a pattern entry), or
    /// already established on the final.
    /// </summary>
    private static BaseDescentFeasibility? VisualJoinDescent(
        AircraftState aircraft,
        RunwayInfo approachRunway,
        JoinBasis join,
        AircraftCategory category
    )
    {
        double angleOff = join.Heading.AbsAngleTo(approachRunway.TrueHeading);
        if ((join.UsableAssigned is null) || (angleOff > MaxJoinAngleDeg(join)) || IsEstablishedOnFinal(aircraft, approachRunway, angleOff))
        {
            return null;
        }

        var threshold = new LatLon(approachRunway.ThresholdLatitude, approachRunway.ThresholdLongitude);
        LatLon joinPoint = GeoMath.ProjectPoint(aircraft.Position, join.Heading, join.DistanceToCenterlineNm);
        double joinOutNm = GeoMath.AlongTrackDistanceNm(joinPoint, threshold, approachRunway.TrueHeading.ToReciprocal());
        return PatternCommandHandler.EvaluateBaseDescent(aircraft, approachRunway, category, join.DistanceToCenterlineNm, joinOutNm, waypoints: null);
    }

    /// <summary>
    /// Resolves a visual clearance's join against the final. Past the landing threshold the final lies behind. Without a
    /// usable assigned heading the angled join navigates to an intercept point <see cref="AngledJoinInterceptDistNm"/>
    /// out from the threshold, so an aircraft inside that point is past the join when the join would fly it back (see
    /// <see cref="ResolveAngledVisualJoin"/>). A no-vector join within 30 degrees never navigates to that point and keeps
    /// the threshold cut. An aircraft established over the runway is on the final whatever its place past the threshold
    /// and flies the straight-in.
    /// </summary>
    private static VisualJoin ResolveVisualJoin(
        AircraftState aircraft,
        RunwayInfo approachRunway,
        LatLon landingThreshold,
        JoinBasis join,
        AircraftCategory category
    )
    {
        if (IsEstablishedOverRunway(aircraft, approachRunway, landingThreshold, join))
        {
            return new VisualJoin(join, false, null);
        }

        double alongTrackNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, landingThreshold, approachRunway.TrueHeading);
        if (alongTrackNm > 0.0)
        {
            return new VisualJoin(join, true, null);
        }

        if (
            (join.UsableAssigned is not null)
            || (alongTrackNm <= -AngledJoinInterceptDistNm(category))
            || (join.Heading.AbsAngleTo(approachRunway.TrueHeading) <= 30.0)
        )
        {
            return new VisualJoin(join, false, null);
        }

        return ResolveAngledVisualJoin(aircraft, approachRunway, landingThreshold, join, category);
    }

    /// <summary>
    /// The no-vector angled join inside its intercept point. When the intercept point still lies ahead of the join
    /// heading the join is unchanged. With the point behind, the aircraft holds its own heading when that heading meets
    /// the extended centerline at least <see cref="MinOwnHeadingJoinDistNm"/> from the landing threshold, and enters the
    /// pattern otherwise: the join would fly it back.
    /// </summary>
    private static VisualJoin ResolveAngledVisualJoin(
        AircraftState aircraft,
        RunwayInfo approachRunway,
        LatLon landingThreshold,
        JoinBasis join,
        AircraftCategory category
    )
    {
        double interceptDistNm = AngledJoinInterceptDistNm(category);
        (double Lat, double Lon) interceptPoint = ComputeInterceptPoint(approachRunway, interceptDistNm);
        double bearingToInterceptDeg = GeoMath.BearingTo(aircraft.Position, new LatLon(interceptPoint.Lat, interceptPoint.Lon));
        if (GeoMath.AbsBearingDifference(join.Heading.Degrees, bearingToInterceptDeg) <= 90.0)
        {
            return new VisualJoin(join, false, null);
        }

        OwnHeadingJoin? ownHeading = OwnHeadingJoinTo(aircraft, approachRunway, landingThreshold, join.Heading);
        if ((ownHeading is not { } own) || (own.MeetingFromThresholdNm < MinOwnHeadingJoinDistNm(category)))
        {
            return new VisualJoin(join, true, null);
        }

        return new VisualJoin(join with { DistanceToCenterlineNm = own.DistanceToCenterlineNm }, false, own);
    }

    /// <summary>
    /// The own-heading join on <paramref name="heading"/>, cast forward the way <see cref="JudgedJoinHeading"/> casts an
    /// assigned heading: the distance it flies to the extended centerline and how far from the landing threshold it meets
    /// it, or null when it never meets the centerline on the approach side.
    /// </summary>
    private static OwnHeadingJoin? OwnHeadingJoinTo(AircraftState aircraft, RunwayInfo approachRunway, LatLon landingThreshold, TrueHeading heading)
    {
        double rayNm = GeoMath.DistanceNm(aircraft.Position, landingThreshold) + ExtendedCenterlineNm;
        LatLon rayEnd = GeoMath.ProjectPoint(aircraft.Position, heading, rayNm);
        LatLon centerlineOuter = GeoMath.ProjectPoint(landingThreshold, approachRunway.TrueHeading.ToReciprocal(), ExtendedCenterlineNm);
        if (GeoMath.SegmentsIntersect(aircraft.Position, rayEnd, centerlineOuter, landingThreshold) is not { } hit)
        {
            return null;
        }

        return new OwnHeadingJoin(GeoMath.DistanceNm(aircraft.Position, hit.Point), GeoMath.DistanceNm(hit.Point, landingThreshold));
    }

    /// <summary>
    /// Whether the aircraft is over the runway on the final: between the landing threshold and the runway's departure end
    /// along the landing course, within <see cref="EstablishedCrossTrackNm"/> of the centerline, within
    /// <see cref="EstablishedHeadingDeg"/> of the landing course, and at most <see cref="EstablishedOverRunwayMaxAglFt"/>
    /// above the landing threshold's elevation.
    /// </summary>
    private static bool IsEstablishedOverRunway(AircraftState aircraft, RunwayInfo approachRunway, LatLon landingThreshold, JoinBasis join)
    {
        double alongTrackNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, landingThreshold, approachRunway.TrueHeading);
        var departureEnd = new LatLon(approachRunway.EndLatitude, approachRunway.EndLongitude);
        double departureEndAlongTrackNm = GeoMath.AlongTrackDistanceNm(departureEnd, landingThreshold, approachRunway.TrueHeading);
        if ((alongTrackNm <= 0.0) || (alongTrackNm > departureEndAlongTrackNm))
        {
            return false;
        }

        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, landingThreshold, approachRunway.TrueHeading));
        double angleOff = join.Heading.AbsAngleTo(approachRunway.TrueHeading);
        double aglFt = aircraft.Altitude - approachRunway.ElevationFt;
        return (crossTrackNm <= EstablishedCrossTrackNm) && (angleOff <= EstablishedHeadingDeg) && (aglFt <= EstablishedOverRunwayMaxAglFt);
    }

    /// <summary>
    /// A visual angled join's lateral phase. On a usable assigned heading the pilot holds the vector and turns on where it
    /// meets the centerline, at whatever cut it gives: a visual join is the pilot's, not a vector judged against the 7110.65
    /// §5-9-2 intercept limits, so it never busts through. A no-vector join with an own-heading intercept holds its current
    /// heading in the same phase. Otherwise it navigates to an intercept point on the final.
    /// </summary>
    private static void AddAngledVisualJoin(
        AircraftState aircraft,
        PhaseList phases,
        RunwayInfo approachRunway,
        VisualJoin visualJoin,
        AircraftCategory category
    )
    {
        JoinBasis join = visualJoin.Basis;
        if ((join.UsableAssigned is not null) || (visualJoin.OwnHeading is not null))
        {
            aircraft.Targets.TargetTrueHeading = join.Heading;
            LatLon threshold = LandingThreshold.Resolve(approachRunway, aircraft.Ground.Layout);
            phases.Add(
                new InterceptCoursePhase
                {
                    FinalApproachCourse = approachRunway.TrueHeading,
                    ThresholdLat = threshold.Lat,
                    ThresholdLon = threshold.Lon,
                    ApproachId = phases.ActiveApproach?.ApproachId,
                    AssignedInterceptHeading = join.UsableAssigned,
                    RelaxedJoin = true,
                    VisualJoin = true,
                    TimeoutSeconds = VisualJoinTimeoutSeconds(aircraft, join, category),
                }
            );
            return;
        }

        (double Lat, double Lon) interceptPoint = ComputeInterceptPoint(approachRunway, AngledJoinInterceptDistNm(category));
        phases.Add(new ApproachNavigationPhase { Fixes = [new ApproachFix("INTCP", interceptPoint.Lat, interceptPoint.Lon)] });
    }

    /// <summary>
    /// How long a visual join on a vector may take before the pilot asks for vectors: the turn onto the vector at the type's
    /// turn rate (the long way round when a turn direction was given that way), plus the leg along it to the centerline at
    /// the current ground speed, plus <see cref="VisualJoinTimeoutMarginSeconds"/>; never less than the intercept's default.
    /// </summary>
    private static double VisualJoinTimeoutSeconds(AircraftState aircraft, JoinBasis join, AircraftCategory category)
    {
        double turnSeconds = TurnToVectorDeg(aircraft, join.Heading) / AircraftPerformance.TurnRate(aircraft.AircraftType, category);
        double legSeconds = join.DistanceToCenterlineNm / Math.Max(aircraft.GroundSpeed, 1.0) * 3600.0;
        return Math.Max(InterceptCoursePhase.DefaultTimeoutSeconds, turnSeconds + legSeconds + VisualJoinTimeoutMarginSeconds);
    }

    /// <summary>
    /// How long a vectored intercept (a CAPP on a vector, a PTAC, a JLOC or JFAC) is flown before the pilot asks for vectors:
    /// the turn onto the vector at the type's turn rate, plus the leg along it to the centerline at the ground speed (the
    /// indicated airspeed before the aircraft has one), plus a margin of <see cref="VectoredInterceptMarginFraction"/> of
    /// that time and at least <see cref="VectoredInterceptMinMarginSeconds"/>; never less than the intercept's default. A
    /// heading that misses the centerline predicts no leg, so its intercept keeps the default.
    /// </summary>
    private static double VectoredInterceptTimeoutSeconds(AircraftState aircraft, JoinBasis join)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double turnSeconds = TurnToVectorDeg(aircraft, join.Heading) / AircraftPerformance.TurnRate(aircraft.AircraftType, category);
        double speedKts = (aircraft.GroundSpeed > 1.0) ? aircraft.GroundSpeed : Math.Max(aircraft.IndicatedAirspeed, 1.0);
        double predictedSeconds = turnSeconds + (join.DistanceToCenterlineNm / speedKts * 3600.0);
        double marginSeconds = Math.Max(VectoredInterceptMinMarginSeconds, predictedSeconds * VectoredInterceptMarginFraction);
        return Math.Max(InterceptCoursePhase.DefaultTimeoutSeconds, predictedSeconds + marginSeconds);
    }

    /// <summary>
    /// <see cref="VectoredInterceptTimeoutSeconds(AircraftState, JoinBasis)"/> for an intercept flown on <paramref name="vector"/>
    /// onto the final course through <paramref name="anchor"/>.
    /// </summary>
    internal static double VectoredInterceptTimeoutSeconds(AircraftState aircraft, MagneticHeading? vector, TrueHeading finalCourse, LatLon anchor) =>
        VectoredInterceptTimeoutSeconds(aircraft, JudgedJoinHeading(aircraft, vector, finalCourse, anchor));

    /// <summary>
    /// A CAPP's vector: its join basis; whether it is usable, that is a usable assigned heading meeting the final course at
    /// <see cref="MaxUsableVectorCutDeg"/> or less with no DCT or AT fix in the clearance; the intercept's timeout; and the
    /// final course line it is judged against.
    /// </summary>
    private readonly record struct CappVector(JoinBasis Join, bool Usable, double TimeoutSeconds, LatLon Anchor, TrueHeading FinalCourse)
    {
        /// <summary>Where the vector, flown from <paramref name="position"/>, meets the final course.</summary>
        public LatLon InterceptPointFrom(LatLon position) => GeoMath.ProjectPoint(position, Join.Heading, Join.DistanceToCenterlineNm);
    }

    /// <summary>
    /// The instructor's advisory when a usable vector's cut, judged on the track it makes good in the wind, exceeds 7110.65 5-9-2
    /// TBL 5-9-1 where it meets the final (<see cref="InterceptAngleLimits.MaxAngleForCategory"/>): the aircraft will capture late
    /// and overshoot. The cut is judged as the intercept judges it: against the final approach course, and against the runway
    /// number on an aligned straight-in (<see cref="InterceptCoursePhase.AlignedRunwayNumberHeading(string, TrueHeading, double)"/>).
    /// </summary>
    private static void AdviseSteepVectoredCut(AircraftState aircraft, CappVector vector, string approachId, RunwayInfo runway)
    {
        if (!vector.Usable)
        {
            return;
        }

        TrueHeading track = TrackOnHeading(aircraft, vector.Join.Heading);
        double cut = track.AbsAngleTo(vector.FinalCourse);
        if (InterceptCoursePhase.AlignedRunwayNumberHeading(approachId, vector.FinalCourse, aircraft.Declination) is { } rwyMag)
        {
            cut = Math.Min(cut, track.ToMagnetic(aircraft.Declination).AbsAngleTo(rwyMag));
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double limit = InterceptAngleLimits.MaxAngleForCategory(category, DistanceOutsideApproachGateNm(aircraft, vector, runway));
        if (Math.Round(cut) > limit)
        {
            // Only a cut past the flat 30 degrees is a capped join that goes through the course; the close-in row's 20 degrees
            // can be exceeded by a cut that still rolls out on it.
            string overshoot = Math.Round(cut) > InterceptCoursePhase.CappedLeadCutDeg ? " — expect overshoot" : "";
            aircraft.PendingWarnings.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CAPP {approachId}: {cut:F0}° intercept exceeds 7110.65 5-9-2 TBL 5-9-1 maximum {limit:F0}°{overshoot}"
                )
            );
        }
    }

    /// <summary>The track <paramref name="heading"/> makes good at the aircraft's true airspeed in its last observed wind.</summary>
    private static TrueHeading TrackOnHeading(AircraftState aircraft, TrueHeading heading)
    {
        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double headingRad = heading.Degrees * (Math.PI / 180.0);
        double northKts = (tasKts * Math.Cos(headingRad)) + aircraft.WindComponents.N;
        double eastKts = (tasKts * Math.Sin(headingRad)) + aircraft.WindComponents.E;
        if ((northKts == 0.0) && (eastKts == 0.0))
        {
            return heading;
        }

        return new TrueHeading(((Math.Atan2(eastKts, northKts) * (180.0 / Math.PI)) + 360.0) % 360.0);
    }

    /// <summary>
    /// How far outside the approach gate the vector meets the final, as the final approach grades its capture: the gate is two
    /// miles inside the runway's minimum intercept distance (7110.65 5-9-1), measured from the landing threshold.
    /// </summary>
    private static double DistanceOutsideApproachGateNm(AircraftState aircraft, CappVector vector, RunwayInfo runway)
    {
        double displacementFt = LandingThreshold.DisplacementFt(runway, aircraft.Ground.Layout);
        double minInterceptNm = ApproachGateDatabase.GetMinInterceptDistanceNm(
            runway.AirportId,
            runway.Designator,
            displacementFt / GeoMath.FeetPerNm
        );
        double approachGateNm = minInterceptNm - 2.0;
        LatLon meets = vector.InterceptPointFrom(aircraft.Position);
        return GeoMath.DistanceNm(meets, LandingThreshold.Resolve(runway, aircraft.Ground.Layout)) - approachGateNm;
    }

    /// <summary>The vector a CAPP is judged on, read before the clearance drops the assigned heading.</summary>
    private static CappVector JudgeCappVector(ClearedApproachCommand cmd, AircraftState aircraft, TrueHeading finalCourse, LatLon anchor)
    {
        JoinBasis join = JudgedJoinHeading(aircraft, finalCourse, anchor);
        bool usable =
            (join.UsableAssigned is not null)
            && (cmd.DctFix is null)
            && (cmd.AtFix is null)
            && (join.Heading.AbsAngleTo(finalCourse) <= MaxUsableVectorCutDeg);
        return new CappVector(join, usable, VectoredInterceptTimeoutSeconds(aircraft, join), anchor, finalCourse);
    }

    /// <summary>
    /// The approach fixes a usable vector still reaches: from the first fix on the final course (within
    /// <see cref="OnFinalCourseToleranceNm"/>) ahead of where the vector meets it, with the controller's crossings carried
    /// onto them (<see cref="CarryControllerCrossings"/>); null when none is carried there, so the intercept hands straight
    /// to the final approach. A crossing at a fix the join is already past is dropped, with a log line naming the fix.
    /// </summary>
    private static List<ApproachFix>? FixesAheadOfIntercept(List<ApproachFix> fixes, AircraftState aircraft, CappVector vector, int transmissionId)
    {
        List<ApproachFix> carried = CarryControllerCrossings(fixes, aircraft.Targets.NavigationRoute, transmissionId);
        double interceptAlongNm = GeoMath.AlongTrackDistanceNm(vector.InterceptPointFrom(aircraft.Position), vector.Anchor, vector.FinalCourse);
        int first = fixes.FindIndex(f => IsOnFinalAhead(f, vector, interceptAlongNm));
        int start = (first < 0) ? fixes.Count : first;
        for (int i = 0; i < start; i++)
        {
            if (!ReferenceEquals(carried[i], fixes[i]) && Log.IsEnabled(LogLevel.Information))
            {
                Log.CAPPCrossingAtDroppedTheVector(aircraft.Callsign, fixes[i].Name);
            }
        }

        bool crossingAhead = Enumerable.Range(start, fixes.Count - start).Any(i => !ReferenceEquals(carried[i], fixes[i]));
        return crossingAhead ? carried.GetRange(start, fixes.Count - start) : null;
    }

    /// <summary>Whether <paramref name="fix"/> lies on the final course, nearer the anchor than the vector's join.</summary>
    private static bool IsOnFinalAhead(ApproachFix fix, CappVector vector, double interceptAlongNm)
    {
        var position = new LatLon(fix.Latitude, fix.Longitude);
        return (Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, vector.Anchor, vector.FinalCourse)) <= OnFinalCourseToleranceNm)
            && (GeoMath.AlongTrackDistanceNm(position, vector.Anchor, vector.FinalCourse) > interceptAlongNm);
    }

    /// <summary>
    /// A vectored CAPP's chain: the intercept; the approach fixes still ahead with a crossing to fly when there are any, started
    /// at the first fix not yet passed at the capture, so a fix the join went by is sequenced without a turn back; then the
    /// final approach and the landing.
    /// </summary>
    private static void AddVectoredChain(PhaseList phases, InterceptCoursePhase intercept, List<ApproachFix>? fixesAhead, string aircraftType)
    {
        phases.Add(intercept);
        if (fixesAhead is not null)
        {
            phases.Add(new ApproachNavigationPhase { Fixes = fixesAhead, ResumeFromFixIndex = 0 });
        }

        phases.Add(new FinalApproachPhase());
        bool isHeli = AircraftCategorization.Categorize(aircraftType) == AircraftCategory.Helicopter;
        phases.Add(isHeli ? new HelicopterLandingPhase() : new LandingPhase());
    }

    /// <summary>The degrees the aircraft turns onto <paramref name="vector"/>: the given turn direction's way, else the short way.</summary>
    private static double TurnToVectorDeg(AircraftState aircraft, TrueHeading vector)
    {
        double rightDeg = aircraft.TrueHeading.SignedAngleTo(vector);
        return aircraft.Targets.PreferredTurnDirection switch
        {
            TurnDirection.Right => rightDeg >= 0.0 ? rightDeg : rightDeg + 360.0,
            TurnDirection.Left => rightDeg <= 0.0 ? -rightDeg : 360.0 - rightDeg,
            _ => Math.Abs(rightDeg),
        };
    }

    private static void ClearExistingPhases(AircraftState aircraft)
    {
        if (aircraft.Phases is not null)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.Clear(ctx);
        }

        // Clear STAR state so stale descent logic doesn't conflict with approach phases
        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;

        ClearPendingApproach(aircraft);

        // Clear the traffic-in-sight and follow state, not the field-in-sight report: an approach clearance does not put
        // the field out of sight (a destination change does, in ClearArrivalProcedureState).
        aircraft.Approach.HasReportedTrafficInSight = false;
        Phases.AirborneFollowHelper.ClearFollowState(aircraft);
        aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);
    }

    private static void StartPhases(AircraftState aircraft)
    {
        if (aircraft.Phases is not null)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.Start(startCtx);
        }
    }

    internal readonly record struct ResolvedApproach
    {
        public bool Success { get; }
        public string? Error { get; }
        public CifpApproachProcedure? Procedure { get; }
        public RunwayInfo? Runway { get; }
        public string? Airport { get; }

        /// <summary>Non-current source that supplied the procedure; null when it came from the current CIFP cycle.</summary>
        public ProcedureSource? Source { get; }

        public ResolvedApproach(CifpApproachProcedure procedure, RunwayInfo runway, string airport, ProcedureSource? source)
        {
            Success = true;
            Procedure = procedure;
            Runway = runway;
            Airport = airport;
            Source = source;
        }

        private ResolvedApproach(string error)
        {
            Success = false;
            Error = error;
        }

        public static ResolvedApproach Fail(string error) => new(error);

        public void Deconstruct(out CifpApproachProcedure procedure, out RunwayInfo runway, out string airport)
        {
            procedure = Procedure!;
            runway = Runway!;
            airport = Airport!;
        }
    }
}

internal static partial class ApproachCommandHandlerLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[MissedApproach] {Leg} before {Fix}: no heading or inbound course, the fix is flown to directly"
    )]
    internal static partial void MissedApproachBeforeNoHeadingOrInbound(this ILogger logger, CifpPathTerminator leg, string fix);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: {Airport} {Approach} publishes no missed approach altitude on its missed fixes (data gap); the default climb applies"
    )]
    internal static partial void PublishesNoMissedApproachAltitudeOn(this ILogger logger, string callsign, string airport, string approach);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Transition selection at {Fix}: {Beginning} begins there, chosen over {Containing}, the first transition containing it"
    )]
    internal static partial void TransitionSelectionAtBeginsThereChosen(this ILogger logger, string fix, string beginning, string containing);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[ProcedureTurn] {ApproachId}: PI leg at {Fix} carries no course, flying {Hdg:000}T (45° off the outbound course)"
    )]
    internal static partial void ProcedureTurnPILegAtCarriesNo(this ILogger logger, string approachId, string fix, double hdg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ProcedureTurn] no leg into {Fix} carries a course, using the final approach course")]
    internal static partial void ProcedureTurnNoLegIntoCarriesA(this ILogger logger, string fix);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Controller crossing carried onto approach fix {Fix}: alt={Alt} speed={Speed}")]
    internal static partial void ControllerCrossingCarriedOntoApproachFix(this ILogger logger, string fix, CifpAltitudeRestriction? alt, int? speed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Join] {Callsign}: assigned {Assigned:000} ({True:F0} true) {Verdict}")]
    internal static partial void JoinAssignedTrue(this ILogger logger, string callsign, double assigned, double @true, string verdict);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[CAPP] {Callsign}: crossing at {Fix} dropped: the vector does not reach it before the join"
    )]
    internal static partial void CAPPCrossingAtDroppedTheVector(this ILogger logger, string callsign, string fix);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[CAPP] {Callsign} cmd=({Apch} apt={Apt} dct={Dct} at={At}) nav=[{Route}] hdg={Hdg:F1} assignedHdg={Assigned}"
    )]
    internal static partial void CAPPCmdAptDctAtNav(
        this ILogger logger,
        string callsign,
        string apch,
        string apt,
        string dct,
        string at,
        string route,
        double hdg,
        string assigned
    );
}
