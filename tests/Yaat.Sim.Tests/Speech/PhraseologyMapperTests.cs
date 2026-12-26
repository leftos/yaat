using System.Globalization;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Speech;

public class PhraseologyMapperTests
{
    public PhraseologyMapperTests()
    {
        // PhraseologyMapper now validates rule outputs via CommandParser.Parse, which needs the
        // NavigationDatabase loaded for fix-based commands (DCT, HFIX, etc.). Load real nav data
        // from TestData/ so every rule's parser path works — synthetic stubs would hide integration
        // problems per the repo's testing convention.
        TestVnasData.EnsureInitialized();
    }

    private static readonly MapContext NoContext = MapContext.Empty;

    // --- Heading rules ---

    [Theory]
    [InlineData("fly heading two seven zero", "FH 270")]
    [InlineData("fly heading zero niner zero", "FH 090")]
    [InlineData("heading two seven zero", "FH 270")]
    [InlineData("turn left heading two seven zero", "TL 270")]
    [InlineData("turn right heading zero niner zero", "TR 090")]
    [InlineData("fly present heading", "FPH")]
    [InlineData("maintain present heading", "FPH")]
    public void Heading_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("proceed northbound", "FH N")]
    [InlineData("proceed northeastbound", "FH NE")]
    [InlineData("proceed eastbound", "FH E")]
    [InlineData("proceed southeastbound", "FH SE")]
    [InlineData("proceed southbound", "FH S")]
    [InlineData("proceed southwestbound", "FH SW")]
    [InlineData("proceed westbound", "FH W")]
    [InlineData("proceed northwestbound", "FH NW")]
    public void ProceedCardinal_MapsToFhCardinal(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // Only the 7110.65 5-6-2 canonical form: "TURN (N) DEGREES LEFT/RIGHT".
    [InlineData("turn ten degrees left", "RELL 10")]
    [InlineData("turn twenty degrees right", "RELR 20")]
    [InlineData("turn thirty degrees right", "RELR 30")]
    public void RelativeTurn_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Altitude rules ---

    [Theory]
    [InlineData("climb and maintain five thousand", "CM 5000")]
    [InlineData("climb maintain five thousand", "CM 5000")]
    [InlineData("climb to five thousand", "CM 5000")]
    [InlineData("climb five thousand", "CM 5000")]
    [InlineData("descend and maintain three thousand", "DM 3000")]
    [InlineData("descend to three thousand", "DM 3000")]
    [InlineData("descend and maintain flight level three five zero", "DM 35000")]
    [InlineData("descent and maintain three thousand", "DM 3000")]
    [InlineData("descendant maintain four thousand", "DM 4000")]
    [InlineData("climb and maintain 8,000 to fly heading to 7-0.", "CM 8000, FH 270")]
    [InlineData("expedite climb to one one thousand", "EXP 11000")]
    [InlineData("expedite descent to five thousand", "EXP 5000")]
    // Must stay: a "climb" without "via" is a climb-and-maintain, never CVIA.
    [InlineData("climb and maintain one three thousand", "CM 13000")]
    public void Altitude_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Speed rules ---

    [Theory]
    [InlineData("maintain two five zero until cepin", "SPD 250 UNTIL CEPIN")]
    [InlineData("maintain two five zero knots until cepin", "SPD 250 UNTIL CEPIN")]
    public void SpeedUntilFix_Rules(string transcript, string expected)
    {
        // CommandSchemeParser.ExpandSpeedUntil rewrites "SPD 250 UNTIL CEPIN" downstream into
        // "SPD 250; AT CEPIN RNS" — the STT rule just emits the literal compound canonical.
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    [Theory]
    // FAA 7110.65 §4-5: "Cruise (altitude)" block-altitude assignment.
    [InlineData("cruise five thousand", "CRUISE 5000")]
    [InlineData("cruise flight level two five zero", "CRUISE 25000")]
    public void Cruise_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("reduce speed to two five zero", "SPD 250")]
    [InlineData("reduce speed two five zero", "SPD 250")]
    [InlineData("increase speed to two eight zero", "SPD 280")]
    [InlineData("maintain speed two five zero", "SPD 250")]
    [InlineData("resume normal speed", "RNS")]
    [InlineData("reduce to final approach speed", "RFAS")]
    [InlineData("maintain maximum forward speed", "SMAX")]
    public void Speed_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Navigation rules ---

    [Theory]
    [InlineData("direct to cepin", "DCT CEPIN")]
    [InlineData("direct cepin", "DCT CEPIN")]
    [InlineData("proceed direct cepin", "DCT CEPIN")]
    [InlineData("proceed direct to cepin", "DCT CEPIN")]
    [InlineData("fly direct cepin", "DCT CEPIN")]
    public void Navigation_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        // Fix names come through in whatever case the transcript had — mapper is lowercase
        // internally but passes captures through. Tower-layer normalization happens later.
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    // --- Cross-fix altitude restrictions ---
    // FAA 7110.65 §4-5-7 / §5-7 / AIM §4-4-10 / §5-3-1: "CROSS (fix) AT (altitude)", with
    // AT OR ABOVE/BELOW modifiers and the AIM "at and maintain" variant. Flight-level forms
    // are normalized to a single digit token by AtcNumberParser, so they match the basic
    // "{alt}" capture without a dedicated rule.

    [Theory]
    [InlineData("cross cepin at five thousand", "CFIX CEPIN AT 5000")]
    [InlineData("cross cepin at and maintain five thousand", "CFIX CEPIN AT 5000")]
    [InlineData("cross cepin at maintain five thousand", "CFIX CEPIN AT 5000")]
    [InlineData("cross cepin at flight level two five zero", "CFIX CEPIN AT 25000")]
    [InlineData("cross cepin at or above five thousand", "CFIX CEPIN A5000")]
    [InlineData("cross cepin at or below five thousand", "CFIX CEPIN B5000")]
    [InlineData("cross cepin at or above flight level two five zero", "CFIX CEPIN A25000")]
    [InlineData("cross cepin at and maintain five thousand at two five zero knots", "CFIX CEPIN AT 5000 250")]
    [InlineData("cross cepin at five thousand at two five zero knots", "CFIX CEPIN AT 5000 250")]
    public void CrossFix_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    [Fact]
    public void CrossFix_RunwayCrossWins_NoFixMisparse()
    {
        // Regression guard: ground-side "cross runway 28R" must keep mapping to CROSS (taxi),
        // not be hijacked by the new "cross {fix} at {alt}" rule with {fix}="runway".
        MapResult? result = PhraseologyMapper.Map("cross runway two eight right", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CROSS 28R", result!.CanonicalCommand);
    }

    [Theory]
    // Whisper drops the second "at" in the altitude+speed crossing, and speaks the speed
    // digit-by-digit after the "thousand" altitude. Both defects must still yield 14000 / 240.
    [InlineData("cross altam at maintain one four thousand two four zero knots", "CFIX ALTAM AT 14000 240")]
    [InlineData("cross altam at and maintain one four thousand at two four zero knots", "CFIX ALTAM AT 14000 240")]
    // Whisper's mishear of the fix ("ultem" for ALTAM) and the shortest spoken form, with the
    // "maintain" and second "at" both dropped.
    [InlineData("cross ultem at maintain one four thousand two four zero knots", "CFIX ALTAM AT 14000 240")]
    [InlineData("cross altam at one four thousand two four zero knots", "CFIX ALTAM AT 14000 240")]
    public void CrossFix_AltitudeThenDigitSpokenSpeed_ParsesBothNumbers(string transcript, string expected)
    {
        var ctx = new MapContext([], ["ALTAM"]);
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    [Fact]
    public void CrossFix_PlusClearedApproach_CompoundsViaGreedyMatcher()
    {
        // §4-8 / §5-9 / AIM §5-4: "Cross (fix) at or above (altitude), cleared (type) approach."
        // The greedy multi-clause matcher should consume CrossFix then ClearedApproach as
        // two adjacent clauses joined by ", " — no special compound rule needed.
        MapResult? result = PhraseologyMapper.Map("cross cepin at or above five thousand cleared ils runway two eight right approach", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CFIX CEPIN A5000, CAPP ILS28R", result!.CanonicalCommand.ToUpperInvariant());
    }

    // --- ClimbVia (CLIMB VIA SID) ---
    // FAA 7110.65 §4-3-2, §4-5-7, §5-2-9, §5-5-14. Bare "climb via SID" and the
    // "except maintain {alt}" override form. Named-SID variants (e.g. "climb via the
    // SUZAN2 departure") require a SID-name normalizer that isn't yet in the pipeline.

    [Theory]
    [InlineData("climb via sid", "CVIA")]
    [InlineData("climb via sid except maintain five thousand", "CVIA 5000")]
    [InlineData("climb via sid except maintain flight level one eight zero", "CVIA 18000")]
    public void ClimbVia_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // Whisper garbles the SID word after "climb via" ("sid" heard as "sidd"/"si"/"sit", or a
    // stray word). The one-word capture recovers the bare CVIA without a real SID name.
    [InlineData("climb via sidd", "CVIA")]
    [InlineData("climb via fabrics", "CVIA")]
    [InlineData("climb via si except maintain two thousand", "CVIA 2000")]
    [InlineData("climb via sit except maintain one three thousand", "CVIA 13000")]
    // Whisper dropped the SID word entirely, or kept the article with it.
    [InlineData("climb via except maintain five thousand", "CVIA 5000")]
    [InlineData("climb via the sid except maintain five thousand", "CVIA 5000")]
    [InlineData("climb via the bizee two", "CVIA")]
    public void ClimbVia_GarbledSidWord_StillEmitsBareCvia(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void ClimbVia_NumberWordAfterVia_IsNotCvia()
    {
        // "climb via one zero thousand" is not a climb-via: the {viaword} guard rejects a numeric
        // capture, so no rule matches and the LLM fallback gets the transcript.
        MapResult? result = PhraseologyMapper.Map("climb via one zero thousand", NoContext);
        Assert.Null(result);
    }

    [Fact]
    public void ClimbVia_UnknownSidName_FailsAndFallsThrough()
    {
        // The named-SID form keeps its procedure validation: with a scenario that knows only
        // SUZAN2, "climb via the oshen one departure" is not a climb-via and falls to the LLM,
        // exactly as StarUnknownName_FailsAndFallsThrough does for STARs.
        MapResult? result = PhraseologyMapper.Map("climb via the oshen one departure", ProcedureContext(Suzan2Sid));
        Assert.Null(result);
    }

    [Fact]
    public void ClimbVia_PlusCrossFix_ExceptModifierChainsViaGreedyMatcher()
    {
        // FAA 7110.65 §4-5: "CLIMB VIA SID, EXCEPT CROSS (fix) (revised altitude)".
        // The greedy multi-clause matcher should parse the bare CV rule plus the CrossFix rule
        // as two adjacent clauses joined by ", ", with "except" skipped as an unmatched filler.
        MapResult? result = PhraseologyMapper.Map("climb via sid except cross cepin at or above five thousand", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CVIA, CFIX CEPIN A5000", result!.CanonicalCommand.ToUpperInvariant());
    }

    // --- Named-procedure forms (ClimbVia / DescendVia / JoinStar with SID/STAR names) ---
    // FAA 7110.65 §4-5, §4-7, AIM §5-4. The SID/STAR name is multi-token in spoken English
    // ("eagul five"); SidStarNameNormalizer collapses it via PhoneticFixMatcher fuzzy matching
    // against base-name candidates from MapContext.Procedures.

    private static readonly ProcedurePattern Eagul5Star = new("EAGUL5", ProcedureKind.Star, "EAGUL", "5");
    private static readonly ProcedurePattern Suzan2Sid = new("SUZAN2", ProcedureKind.Sid, "SUZAN", "2");
    private static readonly ProcedurePattern Goshi1Trans = new("GOSHI1", ProcedureKind.Star, "GOSHI", "1");

    private static MapContext ProcedureContext(params ProcedurePattern[] procedures) => MapContext.Empty with { Procedures = procedures };

    [Theory]
    [InlineData("descend via the eagul five arrival", "JARR EAGUL5")]
    [InlineData("descend via eagul five arrival", "JARR EAGUL5")]
    // Whisper transcription variant — phonetic Levenshtein should still resolve.
    [InlineData("descend via the eagle five arrival", "JARR EAGUL5")]
    public void DescendViaNamed_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, ProcedureContext(Eagul5Star));
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("climb via the suzan two departure", "CVIA")]
    [InlineData("climb via suzan two departure", "CVIA")]
    [InlineData("climb via the suzan two departure except maintain five thousand", "CVIA 5000")]
    public void ClimbViaNamed_DropsNameEmitsBare(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, ProcedureContext(Suzan2Sid));
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void StarBareClearance_EmitsJoinStar()
    {
        MapResult? result = PhraseologyMapper.Map("eagul five arrival", ProcedureContext(Eagul5Star));
        Assert.NotNull(result);
        Assert.Equal("JARR EAGUL5", result!.CanonicalCommand);
    }

    [Fact]
    public void StarUnknownName_FailsAndFallsThrough()
    {
        // "apple five arrival" has no matching procedure — the procedure-validation post-pass
        // rejects the rule, returning null so the LLM fallback gets a shot.
        MapResult? result = PhraseologyMapper.Map("descend via the apple five arrival", ProcedureContext(Eagul5Star));
        Assert.Null(result);
    }

    [Fact]
    public void StarEmptyProcedureContext_FiresUnsafely()
    {
        // No procedures registered — validation is skipped (mirrors runway-validation behavior).
        // The normalizer also no-ops, so leading "{star}" captures the raw token (which after
        // AtcNumberParser is the digit "5" — the first non-fix-like-looking thing the rule mapper
        // sees in this transcript). Result is a nonsense JARR but no crash. Pinned here to
        // document the fallthrough; production callers populate Procedures so this can't fire.
        MapResult? result = PhraseologyMapper.Map("eagul five arrival", MapContext.Empty);
        Assert.NotNull(result);
        Assert.StartsWith("JARR ", result!.CanonicalCommand);
    }

    // --- Single-canonical clusters (Stage 11+) ---

    [Theory]
    // §5-6-6: "DEPART (fix) HEADING (degrees)".
    [InlineData("depart cepin heading two seven zero", "DEPART CEPIN 270")]
    [InlineData("depart cepin heading zero niner zero", "DEPART CEPIN 090")]
    public void DepartFix_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    [Theory]
    // §3-10-11 "option approved" — alternate to "cleared for the option".
    [InlineData("option approved", "COPT")]
    public void OptionApproved_Rule(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // §2-1-20 "CAUTION WAKE TURBULENCE" — bare wake-turbulence caution. The trailing
    // traffic description is captured by the variadic and dropped (CWT carries no args).
    [InlineData("caution wake turbulence", "CWT")]
    [InlineData("caution wake turbulence boeing seven three seven on five mile final", "CWT")]
    public void WakeAdvisory_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Taxi/ground verb synonyms (FAA 7110.65 §3-7) ---
    // The §3-7 phraseology block lists "TAXI / CONTINUE TAXIING / PROCEED VIA (route)" as
    // synonyms, "BEHIND (traffic)" as an alternate to FOLLOW, and "HOLD FOR (reason)" /
    // "ACROSS RUNWAY (number)" as alternate forms. Shipping all of these as STT synonyms.

    // A re-route: an amended / new / revised taxi instructions preface before a route with no destination is RTAXI,
    // which keeps the aircraft's taxi destination.
    [Theory]
    [InlineData("amended taxi instructions, taxi via bravo charlie", "RTAXI B C")]
    [InlineData("new taxi instructions, taxi via bravo charlie", "RTAXI B C")]
    [InlineData("revised taxi instructions, taxi via bravo charlie", "RTAXI B C")]
    public void ReRouteTaxiPreface_DestinationlessRoute_MapsToRtaxi(string transcript, string expected)
    {
        MapContext ctx = MapContext.Empty with
        {
            TaxiwayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "B", "C" },
        };
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("continue taxiing via bravo charlie", "TAXI B C")]
    [InlineData("proceed via bravo charlie", "TAXI B C")]
    [InlineData("across runway two eight right", "CROSS 28R")]
    [InlineData("hold for wake turbulence", "HOLD")]
    [InlineData("hold for traffic", "HOLD")]
    public void TaxiAndGroundSynonyms_Rules(string transcript, string expected)
    {
        MapContext ctx = MapContext.Empty with
        {
            TaxiwayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "B", "C" },
        };
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void TaxiAndGroundSynonyms_BehindCallsign_Pattern()
    {
        // In the full pipeline TrafficCallsignNormalizer collapses a spoken telephony after
        // "behind" into one ICAO token before matching (OuroborosGap_Rules covers that path).
        // This test covers only the raw pattern: "behind {callsign}" takes one token.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(["behind", "{callsign}"], ["behind", "ualx5321"]);
        Assert.NotNull(captures);
        Assert.Equal("ualx5321", captures!["callsign"]);
    }

    // --- Runway-exit instructions (FAA 7110.65 §3-10-9) ---
    // "TURN LEFT/RIGHT (taxiway)" and "IF ABLE, TURN LEFT/RIGHT (taxiway)". The "if able"
    // preamble silently skips via the no-match advance; the new turn-left/right rules pick up
    // at the verb. TaxiwayNames validation rejects nonsense captures so "turn left harriet"
    // falls through to the LLM rather than producing "EL harriet".

    private static MapContext TaxiwayContext(params string[] taxiways) =>
        MapContext.Empty with
        {
            TaxiwayNames = new HashSet<string>(taxiways, StringComparer.OrdinalIgnoreCase),
        };

    [Theory]
    [InlineData("turn left charlie", "EL C")]
    [InlineData("turn right alpha", "ER A")]
    [InlineData("if able turn left charlie", "EL C")]
    [InlineData("if able turn right alpha", "ER A")]
    public void TurnExit_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, TaxiwayContext("A", "C"));
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void TurnExit_UnknownTaxiway_FailsValidation()
    {
        // "harriet" isn't a NATO letter and isn't in the taxiway list — rule rejects, result null.
        MapResult? result = PhraseologyMapper.Map("turn left harriet", TaxiwayContext("A", "C"));
        Assert.Null(result);
    }

    [Fact]
    public void TurnExit_TurnLeftHeadingStillWins()
    {
        // Regression: longer "turn left heading {hdg}" rule (4 tokens) must still win over the
        // new 3-token "turn left {taxiway}" rule for heading inputs.
        MapResult? result = PhraseologyMapper.Map("turn left heading two seven zero", TaxiwayContext("A", "C"));
        Assert.NotNull(result);
        Assert.Equal("TL 270", result!.CanonicalCommand);
    }

    [Theory]
    // Bare "Exit left/right when able" without a taxiway — preamble tokens silent-skip when
    // there's no taxiway to capture, leaving the bare EL/ER form.
    [InlineData("exit left when able", "EL")]
    [InlineData("exit right when able", "ER")]
    [InlineData("exit left if able", "EL")]
    // Trailing "when able" AFTER the taxiway also works — preamble tokens silent-skip after
    // {taxiway} is captured.
    [InlineData("exit left charlie when able", "EL C")]
    [InlineData("exit left at charlie when able", "EL C")]
    // Mid-preamble between verb and taxiway, with various connectors ("on", "at", "to") and
    // both "when" and "if" forms. Optional slots in the rule consume these inline.
    [InlineData("exit left when able charlie", "EL C")]
    [InlineData("exit right if able delta", "ER D")]
    [InlineData("exit right on delta if able", "ER D")]
    [InlineData("exit left at charlie if able", "EL C")]
    [InlineData("exit left to alpha when able", "EL A")]
    [InlineData("turn left when able charlie", "EL C")]
    [InlineData("turn right if able delta", "ER D")]
    public void ExitLeftRight_PreambleAndConnectors(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, TaxiwayContext("A", "C", "D"));
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void ExitLeft_WhenAbleNoContext_DoesNotEmitNonsenseTaxiway()
    {
        // Regression: even without TaxiwayNames context, the taxiway sanity check must reject
        // pure-letter 4-char captures like "when" so we get bare "EL" instead of "EL when".
        MapResult? result = PhraseologyMapper.Map("exit left when able", NoContext);
        Assert.NotNull(result);
        Assert.Equal("EL", result!.CanonicalCommand);
    }

    // --- Pattern-entry APPROVED shorthand (FAA 7110.65 §3-10-1) ---
    // Controllers commonly use the bare-direction approval form when accepting a pilot's
    // request, e.g. "straight in approved" / "right traffic approved". Maps to the same
    // canonicals as the longer "make right traffic" / "enter straight-in" forms.

    [Theory]
    [InlineData("straight in approved", "EF")]
    [InlineData("right traffic approved", "MRT")]
    [InlineData("left traffic approved", "MLT")]
    public void PatternEntryApproved_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Tower modifier wedges (FAA 7110.65 §3-9-7, §3-9-10, §3-10-1, §3-10-2) ---
    // Between the runway designator and the verb, controllers insert "shortened" / "full
    // length" (runway availability) or "wind (direction) at (velocity)" (informational).
    // These modifiers don't change the canonical command — the sim doesn't model reduced
    // landing distance available — so the rules silently consume them.

    [Theory]
    [InlineData("runway two eight right shortened cleared for takeoff", "CTO")]
    [InlineData("runway two eight right full length cleared for takeoff", "CTO 28R")]
    [InlineData("runway two eight right wind two seven zero at one five cleared for takeoff", "CTO")]
    [InlineData("runway two eight right shortened cleared to land", "CLAND")]
    [InlineData("runway two eight right wind two seven zero at one five cleared to land", "CLAND")]
    [InlineData("runway two eight right shortened line up and wait", "LUAW")]
    [InlineData("runway two eight right full length line up and wait", "LUAW 28R")]
    // §3-9-10 sub 7 — runway intersection departure + shortened modifier wedge.
    [InlineData("runway two eight right at charlie five intersection departure shortened cleared for takeoff", "CTO")]
    // §3-10 — "change to runway" preamble drops; the second runway literal anchors the verb.
    [InlineData("change to runway two eight right runway two eight right cleared to land", "CLAND")]
    public void TowerModifierWedges_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Tower rules ---

    [Theory]
    [InlineData("cleared for takeoff", "CTO")]
    [InlineData("cleared for takeoff runway two eight right", "CTO 28R")]
    [InlineData("runway two eight left cleared for takeoff", "CTO 28L")]
    [InlineData("runway two eight left clear for takeoff", "CTO 28L")]
    [InlineData("runway two eight right at echo cleared for takeoff", "CTO 28R")]
    [InlineData("line up and wait", "LUAW")]
    [InlineData("runway two eight left line up and wait", "LUAW 28L")]
    [InlineData("runway two eight left position and hold", "LUAW 28L")]
    [InlineData("line up and wait runway two eight right", "LUAW 28R")]
    // 7110.65 3-9-4.m intersection and 3-9-4.n full-length line up and wait.
    [InlineData("runway three three at kilo line up and wait", "LUAW 33")]
    [InlineData("runway two eight left full length line up and wait", "LUAW 28L")]
    // 7110.65 3-9-10.e: a crossing and the takeoff or line-up clearance beyond it in one transmission.
    [InlineData("cross runway two eight right, runway two eight left cleared for takeoff", "CROSS 28R, CTO 28L")]
    [InlineData("cross runway two eight right, runway two eight left line up and wait", "CROSS 28R, LUAW 28L")]
    [InlineData("cleared to land", "CLAND")]
    [InlineData("cleared to land runway two eight right", "CLAND")]
    [InlineData("go around", "GA")]
    public void Tower_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // "On course" after a takeoff clearance is the clearance's own modifier (CTO OC), never a standalone OC; on its own it
    // is the airborne proceed on course.
    [Theory]
    [InlineData("runway two eight right cleared for takeoff, on course", "CTO 28R OC")]
    [InlineData("runway two eight right cleared for takeoff on course", "CTO 28R OC")]
    [InlineData("cleared for takeoff runway two eight right, on course", "CTO 28R OC")]
    [InlineData("cleared for takeoff, on course", "CTO OC")]
    [InlineData("runway two eight right clear for takeoff, on course", "CTO 28R OC")]
    [InlineData("runway two eight right at echo cleared for takeoff, on course", "CTO 28R OC")]
    [InlineData("runway two eight right full length cleared for takeoff, on course", "CTO 28R OC")]
    [InlineData("clear for takeoff, on course", "CTO OC")]
    [InlineData("proceed on course", "OC")]
    [InlineData("on course", "OC")]
    public void OnCourse_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Approach rules ---

    [Theory]
    [InlineData("cleared approach", "CAPP")]
    [InlineData("cleared ils two eight right approach", "CAPP ILS28R")]
    [InlineData("cleared ils runway two eight right approach", "CAPP ILS28R")]
    [InlineData("cleared rnav two eight right approach", "CAPP RNAV28R")]
    [InlineData("cleared visual approach runway two eight right", "CVA 28R")]
    [InlineData("cleared visual approach runway niner", "CVA 9")]
    public void Approach_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Approach-type variants beyond ILS/RNAV (LOC, LOC BC, VOR, LDA) ---
    // FAA 7110.65 §4-8-1, AIM §5-4. Canonical encodes the type as a prefix on the
    // approach ID: ILS=I, LOC=L, LOC BC=B, VOR=V, LDA=X — all resolved by
    // NavigationDatabase.ResolveApproachId.

    [Theory]
    [InlineData("cleared localizer runway two eight right approach", "CAPP LOC28R")]
    [InlineData("cleared localizer two eight right approach", "CAPP LOC28R")]
    [InlineData("cleared localizer back course runway one one approach", "CAPP B11")]
    [InlineData("cleared vor runway three four approach", "CAPP VOR34")]
    [InlineData("cleared vor three four approach", "CAPP VOR34")]
    [InlineData("cleared lda runway one seven left approach", "CAPP LDA17L")]
    public void ApproachType_Variants(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- ExpectApproach type-token variants (FAA 7110.65 §4-7-5, AIM §5-4) ---
    // Same alternation as ClearedApproach above — LOC, LOC BC, VOR, LDA in addition to
    // ILS/RNAV/visual that were already covered.

    [Theory]
    [InlineData("expect localizer runway two eight right approach", "EAPP LOC28R")]
    [InlineData("expect localizer back course runway one one approach", "EAPP B11")]
    [InlineData("expect vor runway three four approach", "EAPP VOR34")]
    [InlineData("expect lda runway one seven left approach", "EAPP LDA17L")]
    [InlineData("expect visual approach runway two eight right", "EAPP VIS28R")]
    public void ExpectApproachType_Variants(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- PTAC rules (combined vector + altitude + approach clearance) ---

    [Theory]
    [InlineData(
        "turn left heading two seven zero descend and maintain three thousand cleared ils runway two eight right approach",
        "PTAC L270 3000 ILS28R"
    )]
    [InlineData(
        "turn right heading one zero zero descend and maintain two thousand five hundred cleared ils runway two eight left approach",
        "PTAC R100 2500 ILS28L"
    )]
    [InlineData("fly heading two seven zero descend and maintain three thousand cleared ils runway two eight right approach", "PTAC 270 3000 ILS28R")]
    [InlineData("turn left heading two seven zero descend and maintain three thousand cleared ils two eight right approach", "PTAC L270 3000 ILS28R")]
    [InlineData(
        "turn left heading two seven zero descend maintain three thousand cleared ils runway two eight right approach",
        "PTAC L270 3000 ILS28R"
    )]
    [InlineData(
        "turn left heading three six zero climb and maintain five thousand cleared ils runway two eight right approach",
        "PTAC L360 5000 ILS28R"
    )]
    [InlineData(
        "turn right heading one eight zero descend and maintain four thousand cleared rnav runway two eight right approach",
        "PTAC R180 4000 RNAV28R"
    )]
    [InlineData("fly heading two seven zero descend and maintain three thousand cleared rnav runway one two approach", "PTAC 270 3000 RNAV12")]
    public void Ptac_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Transponder rules ---

    [Theory]
    [InlineData("squawk seven five zero zero", "SQ 7500")]
    [InlineData("squawk vfr", "SQVFR")]
    [InlineData("squawk ident", "IDENT")]
    [InlineData("ident", "IDENT")]
    public void Transponder_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Compound commands ---

    [Fact]
    public void Compound_ClimbAndFly()
    {
        MapResult? result = PhraseologyMapper.Map("climb and maintain five thousand and fly heading two seven zero", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CM 5000, FH 270", result!.CanonicalCommand);
        Assert.Equal(2, result.MatchedRuleCount);
    }

    [Fact]
    public void Compound_DescendSpeedHeading()
    {
        MapResult? result = PhraseologyMapper.Map(
            "descend and maintain three thousand reduce speed to two five zero turn left heading one eight zero",
            NoContext
        );
        Assert.NotNull(result);
        Assert.Equal("DM 3000, SPD 250, TL 180", result!.CanonicalCommand);
    }

    // --- Capture validation (rejects noisy mistranscriptions) ---

    [Fact]
    public void Climb_To_NonNumericAltitude_RejectsMatch()
    {
        // Whisper mistranscription of "climb and maintain flight level three five zero" as
        // "climb to main aim flight level tree five zero". The rule engine must NOT accept
        // "climb to {alt}" with {alt}="main" and produce the nonsense canonical "CM main".
        // Instead it should fail to match and let a later position (the flight level) pick up
        // the actual altitude — or fall through to null if nothing valid is found.
        MapResult? result = PhraseologyMapper.Map("climb to main aim flight level tree five zero", NoContext);
        if (result is not null)
        {
            // Whatever we produce, it must not have "main" or any non-digit token after CM.
            Assert.DoesNotContain("CM main", result.CanonicalCommand, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("main", result.CanonicalCommand, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("aim", result.CanonicalCommand, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void FlyHeading_NonNumericHeading_RejectsMatch()
    {
        // "fly heading apple" should not match "fly heading {hdg}" with {hdg}="apple".
        MapResult? result = PhraseologyMapper.Map("fly heading apple", NoContext);
        Assert.Null(result);
    }

    [Fact]
    public void Squawk_NonNumericCode_RejectsMatch()
    {
        // "squawk vfr" is a special-case rule (SQVFR); "squawk random" should not match.
        MapResult? result = PhraseologyMapper.Map("squawk random", NoContext);
        Assert.Null(result);
    }

    [Fact]
    public void ClimbToFlightLevel_ValidAltitude_StillMatches()
    {
        // Happy path regression: verify the validator didn't break normal "climb to {alt}" matching.
        MapResult? result = PhraseologyMapper.Map("climb to flight level three five zero", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CM 35000", result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("taxi to parking bravo one two", "TAXI @B12")]
    [InlineData("taxi to spot seven alpha", "TAXI $7A")]
    [InlineData("taxi via alpha bravo to parking bravo one two", "TAXI A B @B12")]
    [InlineData("taxi via alpha bravo to spot seven alpha", "TAXI A B $7A")]
    [InlineData("taxi to parking bravo one two via alpha bravo", "TAXI A B @B12")]
    [InlineData("taxi to spot seven alpha via alpha", "TAXI A $7A")]
    [InlineData("taxi to parking four one dash one zero", "TAXI @41-10")]
    [InlineData("taxi to gate bravo one two", "TAXI @B12")]
    [InlineData("taxi to stand bravo one two via alpha", "TAXI A @B12")]
    [InlineData("taxi via alpha to helipad heli one", "TAXI A @HELI1")]
    public void Taxi_ToParkingOrSpot_JoinsTheSpokenName(string transcript, string expected)
    {
        // The capture is re-joined into the layout's name form. Both orders are accepted (AIM
        // 4-3-18.b.4.c "taxi to Page via …" and §3-11-1.c "via … to …"); gate / stand / helipad
        // are STT synonyms for the @ destination.
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // The ouroboros scenario's KOAK context: its parking names and spot numbers, and its taxiways.
    private static readonly MapContext OuroborosParkingContext = new([], [])
    {
        TaxiwayNames = new HashSet<string>(
            ["A", "B", "C", "D", "E", "F", "G", "H", "J", "K", "L", "P", "R", "S", "U", "V", "W", "T", "TC", "TE"],
            StringComparer.OrdinalIgnoreCase
        ),
        DestinationNames = new HashSet<string>(
            ["CARGO1", "GA5", "S12", "KAI3", "FDX12", "1", "2", "3", "4", "5", "7", "9"],
            StringComparer.OrdinalIgnoreCase
        ),
    };

    [Theory]
    [InlineData("taxi via bravo charlie to gate golf alfa five", "TAXI B C @GA5")]
    [InlineData("taxi to parking kilo alfa india three via alfa", "TAXI A @KAI3")]
    [InlineData("taxi to parking golf alfa five via bravo cross runway two eight right", "TAXI B @GA5 CROSS 28R")]
    [InlineData("taxi via romeo delta to parking golf alfa five hold short of runway one nine left", "TAXI R D @GA5 HS 19L")]
    public void Taxi_ToParkingSpelledWithAlfa_JoinsTheSpokenName(string transcript, string expected)
    {
        // Whisper writes the ICAO spelling "alfa" (synth-20260928-099-taxi-parking-hs heard "to parking
        // golf alfa five"); it collapses to A like "alpha", so the joined name matches the layout's GA5.
        MapResult? result = PhraseologyMapper.Map(transcript, OuroborosParkingContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void Alfa_NonExamples_StayUnmappedOrUnrewritten()
    {
        // No digit and not a layout name: the joined KAI is no parking.
        Assert.Null(PhraseologyMapper.Map("taxi to parking kilo alfa india", OuroborosParkingContext));

        // A programmed fix spelled ALFA stays the fix; the alias never turns it into the letter A. The
        // tokens are the pin: no navdata fix is named ALFA, so the DCT itself does not map.
        var ctx = new MapContext([], ["ALFA", "CEPIN"]);
        Assert.Equal("direct to alfa", PhraseologyMapper.MapWithTrace("direct to alfa", ctx).Trace.NormalizedTokens);
        Assert.Equal("direct to juliet", PhraseologyMapper.MapWithTrace("direct to juliet", new MapContext([], ["JULIET"])).Trace.NormalizedTokens);

        // Only the alias spellings are shielded: a canonical NATO word still collapses even when it is a programmed fix.
        Assert.Equal("direct to A", PhraseologyMapper.MapWithTrace("direct to alpha", new MapContext([], ["ALPHA"])).Trace.NormalizedTokens);
        Assert.Equal("taxi via A B", PhraseologyMapper.MapWithTrace("taxi via alfa bravo", OuroborosParkingContext).Trace.NormalizedTokens);
    }

    /// <summary>A stand-in fix is taken only where it stands exactly: never corrected, and never what another word is corrected to.</summary>
    [Theory]
    [InlineData("SUNSS", "proceed direct SUNOL", "DCT SUNOL")]
    [InlineData("SUNSS", "proceed direct SUNSE, then proceed direct SUNOL", "DCT SUNSS, DCT SUNOL")]
    [InlineData("SUNOL", "proceed direct SUNSE, then proceed direct SUNOL", "DCT SUNOL")]
    [InlineData("SUNOL", "proceed direct SUNOX, then proceed direct SUNOL", "DCT SUNOL")]
    public void StandInFix_IsKeptApartFromEveryOtherFix(string programmed, string transcript, string expected)
    {
        TestVnasData.EnsureInitialized();
        var standIns = new HashSet<string>(["SUNOL"], StringComparer.OrdinalIgnoreCase);
        var ctx = new MapContext([], [programmed]) { StandInFixes = standIns };

        Assert.Equal(expected, PhraseologyMapper.Map(transcript, ctx)?.CanonicalCommand);
    }

    [Fact]
    public void Taxi_ToParking_ValidatesAgainstTheLoadedLayout()
    {
        // With a layout loaded the spoken name must be one of its parking / spot / helipad names —
        // word-like names ("JANET", "CARGO1") pass, an invented gate fails, and "spot seven" resolves
        // to a layout that names its spots "SPOT7" (PHL).
        var ctx = new MapContext([], []) { DestinationNames = new HashSet<string>(["JANET", "CARGO1", "SPOT7"], StringComparer.OrdinalIgnoreCase) };

        Assert.Equal("TAXI @JANET", PhraseologyMapper.Map("taxi to parking janet", ctx)!.CanonicalCommand);
        Assert.Equal("TAXI A @CARGO1", PhraseologyMapper.Map("taxi via alpha to parking cargo one", ctx)!.CanonicalCommand);
        Assert.Equal("TAXI $SPOT7", PhraseologyMapper.Map("taxi to spot seven", ctx)!.CanonicalCommand);
        Assert.Null(PhraseologyMapper.Map("taxi to parking bravo one two", ctx));

        // Without a layout a bare English word is still rejected — nothing to validate it against.
        Assert.Null(PhraseologyMapper.Map("taxi to parking janet", NoContext));
    }

    [Theory]
    [InlineData("taxi to parking sierra bravo echo four", "TAXI @SBE4")]
    [InlineData("taxi to parking delta one two", "TAXI @D12")]
    public void Taxi_ToParking_TelephonyShapedTailStaysPartOfTheName(string transcript, string expected)
    {
        // "echo four" spells ECS4 and "delta one two" spells DAL12, but nobody by those callsigns is
        // on frequency — the tokens after the noun are the position's name.
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Null(result!.Callsign);
        Assert.Equal(expected, result.CanonicalCommand);
    }

    [Fact]
    public void Taxi_ToParking_BareNounNeverLosesItsNameToACallsign()
    {
        // Even with DAL12 on frequency, "parking" followed by nothing is not a clearance — the name
        // reading wins directly after the noun.
        MapResult? result = PhraseologyMapper.Map("taxi to parking delta one two", new MapContext(["DAL12"], []));
        Assert.NotNull(result);
        Assert.Null(result!.Callsign);
        Assert.Equal("TAXI @D12", result.CanonicalCommand);
    }

    [Fact]
    public void Taxi_ToParking_TrailingCallsignAfterTheNameIsStillExtracted()
    {
        MapResult? result = PhraseologyMapper.Map("taxi to parking bravo one two delta one five", new MapContext(["DAL15"], []));
        Assert.NotNull(result);
        Assert.Equal("DAL15", result!.Callsign);
        Assert.Equal("TAXI @B12", result.CanonicalCommand);
    }

    [Fact]
    public void Taxi_ToParking_TelephonyShapedNameIsTheCallsignOnlyWhenOnFrequency()
    {
        // "bravo one two" spells both gate B12 and airline callsign BRV12. With BRV12 on frequency the
        // trailing tokens are the callsign and the gate is C3; otherwise the whole spelling is the gate.
        const string transcript = "taxi to parking charlie three bravo one two";

        MapResult? onFrequency = PhraseologyMapper.Map(transcript, new MapContext(["BRV12"], []));
        Assert.NotNull(onFrequency);
        Assert.Equal("BRV12", onFrequency!.Callsign);
        Assert.Equal("TAXI @C3", onFrequency.CanonicalCommand);

        MapResult? notOnFrequency = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(notOnFrequency);
        Assert.Null(notOnFrequency!.Callsign);
        Assert.Equal("TAXI @C3B12", notOnFrequency.CanonicalCommand);
    }

    [Fact]
    public void Taxi_ToParkingWithAnEnglishWord_IsRejected() =>
        // "the ramp" is not a name a layout could resolve — reject so the LLM path gets the transcript.
        Assert.Null(PhraseologyMapper.Map("taxi to parking the ramp", NoContext));

    [Theory]
    [InlineData("B 12", "parking", "", "B12")]
    [InlineData("41 dash 10", "parking", "", "41-10")]
    [InlineData("ATLANTIC 1", "parking", "", "ATLANTIC1")]
    [InlineData("B 12 via A", "parking", "", null)]
    [InlineData("B 12 hold short of runway 28R", "parking", "", null)]
    [InlineData("the ramp", "parking", "", null)]
    [InlineData("janet", "parking", "", null)]
    [InlineData("janet", "parking", "JANET,CARGO1", "JANET")]
    [InlineData("7", "spot", "SPOT7", "SPOT7")]
    [InlineData("B 12", "parking", "JANET", null)]
    public void ResolveDestinationName_JoinsAndValidates(string spoken, string capture, string layoutNames, string? expected)
    {
        // A greedy capture that swallowed a route word is a mis-parse; with a layout loaded the name
        // must be one of its positions (or the noun-prefixed form PHL uses for spots).
        var names = new HashSet<string>(layoutNames.Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expected, PhraseologyMapper.ResolveDestinationName(spoken, capture, names));
    }

    [Theory]
    [InlineData("taxi to parking bravo one two hold short of runway two eight right", "TAXI @B12 HS 28R")]
    [InlineData("taxi via alpha to spot seven alpha cross runway two eight right", "TAXI A $7A CROSS 28R")]
    [InlineData(
        "taxi to parking bravo one two via alpha cross runway two eight left hold short of runway two eight right",
        "TAXI A @B12 CROSS 28L HS 28R"
    )]
    [InlineData("taxi via alpha to parking bravo one two hold short of charlie at juliett", "TAXI A @B12 HS C@J")]
    public void Taxi_ToParkingWithRunwayClauses_KeepsTheWholeClearance(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("taxi to runway two eight right", "TAXI 28R")]
    [InlineData("taxi runway one left", "TAXI 01L")]
    public void Taxi_ToRunwayWithoutPath_IsBareRunwayTaxi(string transcript, string expected)
    {
        // A bare "taxi to runway 28R" carries no route; it is the clearance for an aircraft already
        // at its runway (issue #393) and must stay distinct from the via forms, which still win
        // whenever a route is spoken (see the ground-command theory below).
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Callsign extraction ---

    [Fact]
    public void Callsign_Leading_Airline()
    {
        MapResult? result = PhraseologyMapper.Map("southwest one two three climb and maintain five thousand", NoContext);
        Assert.NotNull(result);
        Assert.Equal("SWA123", result!.Callsign);
        Assert.Equal("CM 5000", result.CanonicalCommand);
    }

    [Fact]
    public void Callsign_Trailing_Airline()
    {
        MapResult? result = PhraseologyMapper.Map("climb and maintain five thousand southwest one two three", NoContext);
        Assert.NotNull(result);
        Assert.Equal("SWA123", result!.Callsign);
        Assert.Equal("CM 5000", result.CanonicalCommand);
    }

    [Fact]
    public void Callsign_Trailing_UsGaMangledSuffix_SnapsAndStripsTheSuffixToken()
    {
        MapResult? result = PhraseologyMapper.Map("reduce speed to 230 november 9225 lien", new MapContext(["N9225L", "UAL234"], []));
        Assert.NotNull(result);
        Assert.Equal("N9225L", result!.Callsign);
        Assert.Equal("SPD 230", result.CanonicalCommand);
    }

    [Fact]
    public void Callsign_Leading_UsGa()
    {
        MapResult? result = PhraseologyMapper.Map("november one two three four five cleared for takeoff", NoContext);
        Assert.NotNull(result);
        Assert.Equal("N12345", result!.Callsign);
        Assert.Equal("CTO", result.CanonicalCommand);
    }

    [Fact]
    public void Callsign_Leading_UsGa_HybridWhisperForm()
    {
        // Whisper's initial_prompt is seeded with the ICAO form "N9225L", so it normalizes the
        // tail mid-transcription while still emitting the word "november" the speaker prefixed.
        // Regression test for the hybrid form reaching the mapper.
        MapResult? result = PhraseologyMapper.Map("november N9225L climb and maintain 2000", NoContext);
        Assert.NotNull(result);
        Assert.Equal("N9225L", result!.Callsign);
        Assert.Equal("CM 2000", result.CanonicalCommand);
    }

    [Fact]
    public void Callsign_Leading_UsGa_BareIcaoForm()
    {
        // Fully-normalized form: Whisper emitted just "N9225L" with no "november" prefix.
        MapResult? result = PhraseologyMapper.Map("N9225L climb and maintain 2000", NoContext);
        Assert.NotNull(result);
        Assert.Equal("N9225L", result!.Callsign);
        Assert.Equal("CM 2000", result.CanonicalCommand);
    }

    // --- Condition prefixes ---

    [Fact]
    public void Condition_AtFix()
    {
        MapResult? result = PhraseologyMapper.Map("at cepin climb and maintain five thousand", NoContext);
        Assert.NotNull(result);
        Assert.Equal("AT CEPIN CM 5000", result!.CanonicalCommand);
    }

    [Fact]
    public void Condition_WhenLevelAt()
    {
        MapResult? result = PhraseologyMapper.Map("when level at five thousand fly heading two seven zero", NoContext);
        Assert.NotNull(result);
        Assert.Equal("LV 5000 FH 270", result!.CanonicalCommand);
    }

    // --- Disregard ---

    [Fact]
    public void Disregard_ClearsPriorCommands()
    {
        // Controller: "Climb and maintain 5000. Disregard. Descend and maintain 3000."
        MapResult? result = PhraseologyMapper.Map("climb and maintain five thousand disregard descend and maintain three thousand", NoContext);
        Assert.NotNull(result);
        Assert.Equal("DM 3000", result!.CanonicalCommand);
    }

    [Fact]
    public void Disregard_AloneDoesNotMatch()
    {
        // Just "disregard" by itself has nothing to cancel and no command — return null.
        MapResult? result = PhraseologyMapper.Map("disregard", NoContext);
        Assert.Null(result);
    }

    [Fact]
    public void Disregard_ClearsLatchedRunwayInvalidFlag()
    {
        // A garbled runway in a clause BEFORE "disregard" latches the runwayInvalid veto. "disregard"
        // retracts that clause, so the valid clause after it must still map — the stale flag must
        // not null the whole transmission. "285" has no phonetic snap (trailing 5) and bare "28"
        // isn't a runway at KOAK, so the first clause sets runwayInvalid during pass 1.
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L");
        MapResult? result = PhraseologyMapper.Map("cross runway 285 disregard cross runway two eight right", ctx);
        Assert.NotNull(result);
        Assert.Equal("CROSS 28R", result!.CanonicalCommand);
    }

    // --- Edge cases ---

    [Fact]
    public void Empty_ReturnsNull()
    {
        Assert.Null(PhraseologyMapper.Map("", NoContext));
        Assert.Null(PhraseologyMapper.Map("   ", NoContext));
    }

    [Fact]
    public void OnlyFiller_ReturnsNull() => Assert.Null(PhraseologyMapper.Map("uh um please sir", NoContext));

    [Fact]
    public void NoMatch_ReturnsNull() =>
        // Pure garbage with no rule match yields null.
        Assert.Null(PhraseologyMapper.Map("quantum entanglement gravitational waves", NoContext));

    [Fact]
    public void FillerWords_AreStripped()
    {
        // "please" and "uh" are filler; the core command still matches.
        MapResult? result = PhraseologyMapper.Map("uh climb and maintain five thousand please", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CM 5000", result!.CanonicalCommand);
    }

    // --- Pattern rules ---

    [Theory]
    [InlineData("enter left downwind runway two eight right", "ELD 28R")]
    [InlineData("enter right base runway two eight right", "ERB 28R")]
    [InlineData("enter final", "EF")]
    [InlineData("make left traffic", "MLT")]
    [InlineData("make right traffic runway two eight right", "MRT 28R")]
    [InlineData("turn crosswind", "TC")]
    [InlineData("turn downwind", "TD")]
    [InlineData("turn base", "TB")]
    [InlineData("turn final", "EF")]
    [InlineData("extend downwind", "EXT")]
    [InlineData("make short approach", "SA")]
    [InlineData("short approach", "SA")]
    [InlineData("circle the airport", "CIRCLE")]
    // Two-pass filler stripping: the user says "enter right downwind FOR runway 28R" (with "for"
    // as a conversational filler). Pass 1 against the unmodified tokens fails to match the
    // five-token rule because "downwind" isn't directly followed by "runway" — pass 1 falls back
    // to the bare "ERD" three-token rule. Pass 2 strips "for" and the five-token rule then
    // matches cleanly, recovering the runway capture.
    [InlineData("enter right downwind for runway two eight right", "ERD 28R")]
    [InlineData("enter left downwind for runway one eight left", "ELD 18L")]
    public void Pattern_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Runway capture validation ---
    //
    // PhraseologyMapper validates {rwy} captures against MapContext.AvailableRunways and fails
    // the rule when the captured token isn't a real runway in any scenario airport. This catches
    // Whisper mishears like "288" so the LLM fallback gets a chance to recover the intended
    // runway. When AvailableRunways is empty (the default for MapContext.Empty / NoContext), the
    // validator is skipped — every existing test in this file exercises that path implicitly.

    /// <summary>
    /// Build a MapContext containing a single airport's runway list. Used by the runway-validation
    /// tests below to drive the post-pass without touching scenario-loading machinery.
    /// </summary>
    private static MapContext ContextWithRunways(string airport, params string[] runways)
    {
        return new MapContext([], [])
        {
            AvailableRunways = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { [airport] = runways },
        };
    }

    [Fact]
    public void RunwayCapture_ValidRunway_Matches()
    {
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L", "30", "12", "33", "15");
        MapResult? result = PhraseologyMapper.Map("enter right downwind for runway two eight right", ctx);
        Assert.NotNull(result);
        Assert.Equal("ERD 28R", result!.CanonicalCommand);
    }

    [Fact]
    public void RunwayCapture_InvalidRunway_NoFuzzyRecovery_FailsRule()
    {
        // A captured runway with no fuzzy-recovery signal (e.g. "274" — trailing 4 has no
        // phonetic mapping) drops the rule match entirely so the LLM fallback gets a chance to
        // recover with full transcript context. The 28R/28L/etc. variants ARE in the airport's
        // list, so the only reason this fails is the absent phonetic snap for trailing 4.
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L", "30", "12", "33", "15");
        MapResult? result = PhraseologyMapper.Map("enter right downwind for runway 274", ctx);
        Assert.Null(result);
    }

    [Fact]
    public void RunwayCapture_InvalidRunway_NoContext_PassesThrough()
    {
        // With AvailableRunways empty, validation is skipped — the rule still fires and produces
        // its raw capture. This protects every existing PhraseologyMapperTests case that passes
        // MapContext.Empty (NoContext) from regressing when the validator is added.
        MapResult? result = PhraseologyMapper.Map("enter right downwind for runway 288", NoContext);
        Assert.NotNull(result);
        Assert.Equal("ERD 288", result!.CanonicalCommand);
    }

    [Theory]
    // Single-digit runway numbers are zero-padded to two digits during the runway-collapse pass
    // so they match real-world designators ("01R", "09L"). Without this, "one right" would become
    // "1R" and miss the airport's actual runway list.
    [InlineData("enter right downwind runway one right", "ERD 01R")]
    [InlineData("enter right downwind runway zero one right", "ERD 01R")]
    [InlineData("enter right downwind runway nine left", "ERD 09L")]
    [InlineData("enter right downwind runway zero nine left", "ERD 09L")]
    public void RunwayCapture_SingleDigit_ZeroPadded(string transcript, string expected)
    {
        // Validation requires the runway to be in AvailableRunways — supply both the padded form
        // (the actual airport runway) and confirm the collapse produces it.
        MapContext ctx = ContextWithRunways("KSFO", "01L", "01R", "19L", "19R", "09L", "09R", "27L", "27R");
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // CollapseRunwayDesignators uses .EndsWith matching for "ight" and "eft" so the long tail of
    // Whisper rhyme mishears all collapse to the right suffix without us maintaining a static
    // vocab. "10 tight" / "10 ight" / "10 sight" / "10 light" → 10R; "10 deft" / "10 weft" → 10L.
    [InlineData("enter right downwind runway one zero tight", "ERD 10R")]
    [InlineData("enter right downwind runway one zero ight", "ERD 10R")]
    [InlineData("enter right downwind runway one zero light", "ERD 10R")]
    [InlineData("enter right downwind runway one zero sight", "ERD 10R")]
    [InlineData("enter right downwind runway one zero might", "ERD 10R")]
    [InlineData("enter right downwind runway one zero kite", "ERD 10R")]
    [InlineData("enter right downwind runway one zero bite", "ERD 10R")]
    [InlineData("enter right downwind runway one zero rite", "ERD 10R")]
    [InlineData("enter right downwind runway one zero deft", "ERD 10L")]
    [InlineData("enter right downwind runway one zero weft", "ERD 10L")]
    [InlineData("enter right downwind runway one zero eft", "ERD 10L")]
    public void RunwayCapture_PhoneticSuffixCollapse(string transcript, string expected)
    {
        MapContext ctx = ContextWithRunways("KOAK", "10L", "10R", "28L", "28R");
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // TryRecoverRunway: when the {rwy} capture is a 3-digit token (Whisper concatenated
    // "two eight right" → "288"), snap to the matching real runway via the trailing-digit
    // phonetic mapping. Trailing 8 → R is the strongest signal (right rhymes with eight) —
    // this is the user's reported case.
    [InlineData("288", "ERD 28R")]
    [InlineData("108", "ERD 10R")]
    [InlineData("018", "ERD 01R")]
    [InlineData("098", "ERD 09R")]
    public void RunwayCapture_FuzzyRecovery_TrailingEight(string captured, string expected)
    {
        MapContext ctx = ContextWithRunways("KOAK", "01R", "01L", "09R", "09L", "10R", "10L", "28R", "28L");
        MapResult? result = PhraseologyMapper.Map($"enter right downwind runway {captured}", ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // Trailing 0 → L is a weaker fallback (used when "left" gets dropped into a digit slot).
    // Only applied when the L-suffixed runway exists at that base; otherwise tries C, then bare.
    [InlineData("280", "ERD 28L")]
    [InlineData("100", "ERD 10L")]
    public void RunwayCapture_FuzzyRecovery_TrailingZero_PrefersLeft(string captured, string expected)
    {
        MapContext ctx = ContextWithRunways("KOAK", "10R", "10L", "28R", "28L");
        MapResult? result = PhraseologyMapper.Map($"enter right downwind runway {captured}", ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void RunwayCapture_FuzzyRecovery_NoSignal_FailsRule()
    {
        // Trailing digits other than 8 and 0 have no phonetic mapping — TryRecoverRunway returns
        // null, which escalates runwayInvalid and Map returns null. The LLM fallback (which
        // doesn't run in this unit test) would then own recovery.
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L");
        MapResult? result = PhraseologyMapper.Map("enter right downwind runway 285", ctx);
        Assert.Null(result);
    }

    [Fact]
    public void RunwayCapture_FuzzyRecovery_BareNumberFallback()
    {
        // 3-digit "300" with no L/R/C variant in the airport's list — falls back to the bare
        // base "30" if it exists.
        MapContext ctx = ContextWithRunways("KOAK", "30", "12", "33", "15");
        MapResult? result = PhraseologyMapper.Map("enter right downwind runway 300", ctx);
        Assert.NotNull(result);
        Assert.Equal("ERD 30", result!.CanonicalCommand);
    }

    [Fact]
    public void RunwayCapture_UnionAcrossMultipleAirports()
    {
        // Membership check spans every airport in AvailableRunways, not just one — a controller
        // working multiple destinations should be able to issue a runway clearance for any of them.
        var ctx = new MapContext([], [])
        {
            AvailableRunways = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["KOAK"] = ["28R", "28L"],
                ["KSFO"] = ["28L", "28R", "01L", "01R"],
            },
        };
        MapResult? result = PhraseologyMapper.Map("enter right downwind runway zero one right", ctx);
        Assert.NotNull(result);
        Assert.Equal("ERD 01R", result!.CanonicalCommand);
    }

    [Theory]
    // The two-pass logic must NOT regress rules that legitimately use "for" as a literal token.
    // Pass 1 against the unmodified tokens matches these rules directly, so pass 2 is never
    // invoked (matchedRules already contains a rule whose pattern includes "for").
    [InlineData("cleared for takeoff", "CTO")]
    [InlineData("cleared for the option", "COPT")]
    [InlineData("cleared for low approach", "LA")]
    [InlineData("cleared for touch and go", "TG")]
    [InlineData("cleared for stop and go", "SG")]
    public void TwoPassFiller_PreservesForLiteralRules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void TwoPassFiller_RunwayInvalidFromPass1_DoesNotPoisonWinningPass2()
    {
        // "cross runway for two eight right" — pass 1's "cross runway {rwy}" rule captures the
        // conversational filler "for" as the runway. A digit-less capture is no longer a runway
        // mention, so it never sets the invalid flag; pass 2 strips the filler, resolves CROSS 28R
        // and wins. No digit-bearing pass 1 artifact is known ("for" is the only second-pass
        // filler), so this no longer exercises "pass 2's flag is authoritative" — the live veto
        // direction of that branch is pinned by RunwayCapture_InvalidRunway_NoFuzzyRecovery_FailsRule.
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L");
        MapResult? result = PhraseologyMapper.Map("cross runway for two eight right", ctx);
        Assert.NotNull(result);
        Assert.Equal("CROSS 28R", result!.CanonicalCommand);
    }

    [Fact]
    public void TwoPassFiller_RunwayInvalidInBothPasses_StillFailsRule()
    {
        // Genuinely invalid runway: 18L isn't at the airport, so both passes fail validation.
        // The invalid-runway guard must still drop the match so the LLM fallback owns recovery.
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L");
        MapResult? result = PhraseologyMapper.Map("cross runway for one eight left", ctx);
        Assert.Null(result);
    }

    // --- Hold rules ---

    [Theory]
    [InlineData("hold present position", "HPP")]
    [InlineData("hold present position left turns", "HPPL")]
    [InlineData("hold present position right turns", "HPPR")]
    [InlineData("hold at cepin", "HFIX CEPIN")]
    [InlineData("hold at cepin left turns", "HFIXL CEPIN")]
    [InlineData("hold at cepin right turns", "HFIXR CEPIN")]
    public void Hold_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand.ToUpperInvariant());
    }

    // --- Helicopter rules ---

    [Theory]
    [InlineData("cleared for air taxi", "ATXI")]
    [InlineData("cleared air taxi", "ATXI")]
    [InlineData("air taxi to helipad hotel one", "ATXI @H1")]
    [InlineData("air taxi to gate delta one", "ATXI @D1")]
    [InlineData("air taxi to spot seven", "ATXI $7")]
    [InlineData("air taxi to runway two seven", "ATXI 27")]
    [InlineData("cleared for takeoff present position", "CTOPP")]
    public void Helicopter_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Ground rules ---

    [Theory]
    [InlineData("pushback approved", "PUSH")]
    [InlineData("hold position", "HOLD")]
    [InlineData("resume taxi", "RES")]
    [InlineData("continue taxi", "RES")]
    [InlineData("cross runway two eight right", "CROSS 28R")]
    [InlineData("hold short of runway two eight right", "HS 28R")]
    [InlineData("exit left", "EL")]
    [InlineData("exit right", "ER")]
    // Taxi with NATO-phonetic path. Empty taxiway set → each NATO word splits to one letter.
    [InlineData("taxi via delta hotel", "TAXI D H")]
    [InlineData("taxi via tango uniform whiskey", "TAXI T U W")]
    [InlineData("runway two eight right taxi via bravo charlie", "TAXI B C 28R")]
    [InlineData("taxi to runway two eight right via bravo charlie", "TAXI B C 28R")]
    [InlineData("taxi via bravo charlie hold short of runway two eight right", "TAXI B C HS 28R")]
    [InlineData("taxi via bravo charlie hold short of two eight right", "TAXI B C HS 28R")]
    [InlineData("taxi via bravo charlie cross runway two five left", "TAXI B C CROSS 25L")]
    // Dual runway clearance: cross + hold-short (7110.65 §3-7-2.b).
    [InlineData("taxi via charlie cross runway two seven left hold short of runway two seven right", "TAXI C CROSS 27L HS 27R")]
    [InlineData("taxi via charlie cross runway two seven left hold short of two seven right", "TAXI C CROSS 27L HS 27R")]
    // Leading-runway + hold-short (combined rule — mirrors line 632).
    [InlineData("runway three zero taxi via bravo charlie hold short of runway two eight right", "TAXI B C 30 HS 28R")]
    [InlineData("runway three zero taxi via bravo charlie hold short runway two eight right", "TAXI B C 30 HS 28R")]
    // Leading-runway + cross (combined rule).
    [InlineData("runway three zero taxi via bravo charlie cross runway two five left", "TAXI B C 30 CROSS 25L")]
    // Leading-runway + cross + hold-short (combined rule).
    [InlineData("runway three zero taxi via charlie cross runway two seven left hold short of runway two seven right", "TAXI C 30 CROSS 27L HS 27R")]
    // Regression guard for the exact production failure: Whisper hyphenated digits ("Runway 3-0",
    // "2-8-Rate") plus the /aɪt/ → /eɪt/ mishear. Exercises the digit-merge pass, the
    // EndsWith("ate") suffix match, and the new leading-runway + hold-short rule together.
    [InlineData("runway 3 0 taxi via bravo charlie hold short runway 2 8 rate", "TAXI B C 30 HS 28R")]
    // Pushback — onto taxiway variations.
    [InlineData("pushback onto tango approved", "PUSH T")]
    [InlineData("push back onto tango approved", "PUSH T")]
    // Whisper writes "onto" as two words — the "on to" twin of the plain onto-rule.
    [InlineData("pushback on to tango approved", "PUSH T")]
    [InlineData("push back on to tango approved", "PUSH T")]
    [InlineData("pushback on to delta approved", "PUSH D")]
    [InlineData("pushback onto tango facing taxiway uniform approved", "PUSH T U")]
    [InlineData("pushback onto tango facing taxiway uniform", "PUSH T U")]
    [InlineData("pushback approved facing north", "PUSH FACE N")]
    [InlineData("pushback facing south", "PUSH FACE S")]
    [InlineData("pushback onto tango facing east", "PUSH T FACE E")]
    [InlineData("pushback onto tango facing west approved", "PUSH T FACE W")]
    // "face" synonym (no -ing).
    [InlineData("pushback face north", "PUSH FACE N")]
    [InlineData("pushback approved face south", "PUSH FACE S")]
    [InlineData("pushback onto tango face east", "PUSH T FACE E")]
    [InlineData("pushback onto tango face west approved", "PUSH T FACE W")]
    // "tail" — instructs the tail direction; canonical emits TAIL.
    [InlineData("pushback tail north", "PUSH TAIL N")]
    [InlineData("pushback approved tail east", "PUSH TAIL E")]
    [InlineData("pushback onto tango tail south", "PUSH T TAIL S")]
    [InlineData("pushback onto tango tail west approved", "PUSH T TAIL W")]
    public void Ground_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void Taxi_Via_TopologyDisambiguation_CollapsesMultiLetterTaxiway()
    {
        // Airport has taxiway "TE" — "tango echo" should collapse to a single TE token
        // rather than two letters. Rule output carries the multi-letter name through.
        var ctx = new MapContext([], []) { TaxiwayNames = new HashSet<string>(["TE"], StringComparer.OrdinalIgnoreCase) };
        MapResult? result = PhraseologyMapper.Map("taxi via tango echo", ctx);
        Assert.NotNull(result);
        Assert.Equal("TAXI TE", result!.CanonicalCommand);
    }

    [Fact]
    public void Taxi_Via_TopologyDisambiguation_SplitsWhenMultiLetterAbsent()
    {
        // Airport has separate T and E taxiways with no TE — "tango echo" must split.
        var ctx = new MapContext([], []) { TaxiwayNames = new HashSet<string>(["T", "E"], StringComparer.OrdinalIgnoreCase) };
        MapResult? result = PhraseologyMapper.Map("taxi via tango echo", ctx);
        Assert.NotNull(result);
        Assert.Equal("TAXI T E", result!.CanonicalCommand);
    }

    [Fact]
    public void Pushback_Onto_Cardinal_WithTaxiwaySet()
    {
        // Taxiway set present; single-letter "tango" still collapses, cardinal still resolves.
        var ctx = new MapContext([], []) { TaxiwayNames = new HashSet<string>(["T"], StringComparer.OrdinalIgnoreCase) };
        MapResult? result = PhraseologyMapper.Map("pushback onto tango facing north", ctx);
        Assert.NotNull(result);
        Assert.Equal("PUSH T FACE N", result!.CanonicalCommand);
    }

    [Fact]
    public void LoggingPipeline_EmitsCorrectiveStepLines()
    {
        // Not a behavior test — this is a regression guard on the debug logging output. The
        // user wants every corrective step to surface in the client log file so STT failures
        // can be debugged post-hoc. Capture PhraseologyMapper's debug output against a
        // transcript that exercises most of the transformations and assert each step logged.
        var output = new CollectingOutput();
        SimLogBuilder.CreateForTest(output).EnableCategory("PhraseologyMapper", LogLevel.Debug).InitializeSimLog();

        MapResult? result = PhraseologyMapper.Map("runway 288 right uh taxi via tingo uniform whiskey november 346 gulf", NoContext);
        Assert.NotNull(result);

        // The order below is the exact pipeline order; each string is a tag from the log line.
        string[] expectedSteps =
        [
            "NumberNormalize", // "288 right" → "28R" etc
            "FillerStrip", // "uh" removed
            "NatoNearMiss", // "tingo" → "tango", "gulf" → "golf"
            "CallsignExtract", // "november 346 golf" → N346G
            "NatoCollapse", // "tango uniform whiskey" → "T U W"
            "RuleMatch", // matched rule
        ];

        string log = output.ToString();
        foreach (string step in expectedSteps)
        {
            Assert.Contains($"[Speech] {step}", log);
        }

        // Reset SimLog to the null factory so subsequent tests don't inherit this capture.
        SimLog.InitializeForTest(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    }

    // xUnit 2.x ITestOutputHelper shim that captures all output into a single string so the
    // test can assert on accumulated log content without needing the real TestOutputHelper
    // (which rejects output after the test completes).
    private sealed class CollectingOutput : ITestOutputHelper
    {
        private readonly System.Text.StringBuilder _sb = new();

        public void WriteLine(string message) => _sb.AppendLine(message);

        public void WriteLine(string format, params object[] args) => _sb.AppendLine(string.Format(CultureInfo.InvariantCulture, format, args));

        public void Write(string message) => _sb.Append(message);

        public void Write(string format, params object[] args) => _sb.Append(string.Format(CultureInfo.InvariantCulture, format, args));

        public string Output => _sb.ToString();

        public override string ToString() => _sb.ToString();
    }

    [Fact]
    public void Taxi_LiveWhisperRegression_TingoAndGulfMishear()
    {
        // Live Whisper transcript after the NATO-scramble fix: "runway 288 right taxi via
        // tingo uniform whiskey november 346 gulf". Whisper misheard "tango" as "tingo" and
        // "golf" as "gulf". Both are 1-char phonetic mishears that the callsign parser and
        // NATO normalizer can't resolve on their own. With the near-miss resolver in place,
        // "tingo" → "tango" and "gulf" → "golf" before callsign extraction, letting the full
        // pipeline recover the intended canonical command.
        MapResult? result = PhraseologyMapper.Map("runway 288 right taxi via tingo uniform whiskey november 346 gulf", NoContext);
        Assert.NotNull(result);
        Assert.Equal("N346G", result!.Callsign);
        Assert.Equal("TAXI T U W 28R", result.CanonicalCommand);
    }

    [Fact]
    public void Taxi_LiveWhisperRegression_288RightWithNatoPath()
    {
        // Regression: live Whisper transcript from an instructor saying "runway two eight right
        // taxi via tango uniform whiskey, November 346 Golf". Whisper doubled up the eight/right
        // homophone → "288 right" (which must collapse to "28R", not "288R"), and the callsign
        // trailed with a "for November..." leading filler that was a pilot-style signoff.
        // Both mappers previously failed here; with the fix the rule engine handles it end-to-end.
        MapResult? result = PhraseologyMapper.Map("runway 288 right taxi via tango uniform whiskey november three four six golf", NoContext);
        Assert.NotNull(result);
        Assert.Equal("N346G", result!.Callsign);
        Assert.Equal("TAXI T U W 28R", result.CanonicalCommand);
    }

    [Fact]
    public void Pushback_Facing_InvalidCardinal_DropsFacingClause()
    {
        // "facing northeast" is an intercardinal and deliberately out of scope — the cardinal
        // post-pass fails the facing-cardinal rule, and the greedy engine falls back to the
        // bare "pushback approved" rule, silently dropping the facing clause. Known limitation;
        // the LLM fallback path can't engage here because the rule engine already produced a
        // valid canonical. Document the behavior with a test so regressions are caught.
        MapResult? result = PhraseologyMapper.Map("pushback approved facing northeast", NoContext);
        Assert.NotNull(result);
        Assert.Equal("PUSH", result!.CanonicalCommand);
    }

    // --- Broadcast request rules ---

    [Theory]
    [InlineData("say speed", "SSPD")]
    [InlineData("say your speed", "SSPD")]
    [InlineData("say altitude", "SALT")]
    [InlineData("verify altitude", "SALT")]
    [InlineData("verify your altitude", "SALT")]
    [InlineData("say heading", "SHDG")]
    [InlineData("say position", "SPOS")]
    [InlineData("report position", "SPOS")]
    public void Broadcast_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    // --- Say again (7110.65 PCG "SAY AGAIN": "Used to request a repeat of the last transmission";
    // AIM 3-2: "Aircraft calling Dulles approach control, standby") ---

    [Theory]
    [InlineData("say again", "AGAIN")]
    [InlineData("please say again", "AGAIN")]
    [InlineData("say again your callsign", "AGAIN CS")]
    [InlineData("say again your call sign", "AGAIN CS")]
    [InlineData("say again callsign", "AGAIN CS")]
    // "Aircraft/station calling, say again" is unaddressed: the last caller repeats even when
    // another aircraft is selected.
    [InlineData("aircraft calling say again", "AGAINU")]
    [InlineData("station calling say again", "AGAINU")]
    [InlineData("aircraft calling say again your call sign", "AGAINU CS")]
    [InlineData("station calling say again callsign", "AGAINU CS")]
    // A facility name may sit between "calling" and "say again" (AIM 3-2).
    [InlineData("aircraft calling oakland approach say again", "AGAINU")]
    [InlineData("station calling oakland tower say again your call sign", "AGAINU CS")]
    // Partial repeats are unsupported: the whole transmission is repeated, and the tail of an
    // "all after/before X" is swallowed rather than dispatched as a second command.
    [InlineData("say again all after abram", "AGAIN")]
    [InlineData("say again all after cleared to land", "AGAIN")]
    [InlineData("say again all after maintain 5000", "AGAIN")]
    [InlineData("say again all before cleared to land", "AGAIN")]
    // The unaddressed form swallows the tail the same way, with and without a facility name.
    [InlineData("aircraft calling say again all after maintain five thousand", "AGAINU")]
    [InlineData("station calling say again all before cleared to land", "AGAINU")]
    [InlineData("aircraft calling oakland tower say again all after maintain five thousand", "AGAINU")]
    // "Blocked" answers a garbled call: the blocked pilots call again (AIM 4-2-2).
    [InlineData("blocked say again", "AGAINU")]
    [InlineData("aircraft calling oakland ground you were blocked say again", "AGAINU")]
    [InlineData("aircraft calling you were blocked say again", "AGAINU")]
    // The unaddressed stand by (AIM 3-2: "Aircraft calling Dulles approach control, standby").
    [InlineData("aircraft calling oakland ground standby", "STBYU")]
    [InlineData("aircraft calling oakland ground stand by", "STBYU")]
    [InlineData("station calling standby", "STBYU")]
    [InlineData("aircraft calling stand by", "STBYU")]
    [InlineData("say again altitude", "AGAIN")]
    [InlineData("roger say again", "STBY, AGAIN")]
    // "I say again" is the controller repeating its own message, not a request: it emits nothing.
    [InlineData("turn left heading two seven zero i say again turn left heading two seven zero", "TL 270, TL 270")]
    [InlineData("descend and maintain five thousand i say again descend and maintain five thousand", "DM 5000, DM 5000")]
    // The say-again rules never steal the broadcast-request family.
    [InlineData("say altitude again", "SALT")]
    [InlineData("say your altitude", "SALT")]
    public void SayAgain_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    [InlineData("again")]
    [InlineData("repeat")]
    public void SayAgain_NonExamples_NoMatch(string transcript) => Assert.Null(PhraseologyMapper.Map(transcript, NoContext));

    /// <summary>"Blocked" inside another instruction is not the answer to a garbled call.</summary>
    [Fact]
    public void Blocked_InsideAnotherInstruction_IsNotASayAgain()
    {
        MapResult? result = PhraseologyMapper.Map("november one two three runway two eight left is blocked taxi via charlie", NoContext);
        Assert.DoesNotContain("AGAINU", result?.CanonicalCommand ?? "", StringComparison.Ordinal);
    }

    /// <summary>A bare "standby" to a known aircraft stays the addressed stand by.</summary>
    [Fact]
    public void Standby_WithAnAircraftContext_StaysAddressed()
    {
        MapResult? result = PhraseologyMapper.Map("standby", new MapContext(["N123AB"], []));
        Assert.NotNull(result);
        Assert.Equal("STBY", result!.CanonicalCommand);
    }

    [Fact]
    public void SayAgain_AddressedByName_StaysAddressed()
    {
        MapContext ctx = MapContext.Empty with { ActiveCallsigns = ["UAL234"] };

        MapResult? addressed = PhraseologyMapper.Map("united 234 say again your call sign", ctx);
        Assert.NotNull(addressed);
        Assert.Equal("UAL234", addressed!.Callsign);
        Assert.Equal("AGAIN CS", addressed.CanonicalCommand);

        MapResult? trailing = PhraseologyMapper.Map("say again united 234", ctx);
        Assert.NotNull(trailing);
        Assert.Equal("UAL234", trailing!.Callsign);
        Assert.Equal("AGAIN", trailing.CanonicalCommand);
    }

    // --- Tower expanded ---

    [Theory]
    [InlineData("cancel takeoff clearance", "CTOC")]
    [InlineData("cancel landing clearance", "CLC")]
    [InlineData("cleared for touch and go", "TG")]
    [InlineData("cleared touch and go runway two eight right", "TG")]
    [InlineData("cleared for stop and go", "SG")]
    [InlineData("cleared for low approach", "LA")]
    [InlineData("cleared low approach", "LA")]
    [InlineData("cleared low approach at or above six hundred", "LA 006")]
    [InlineData("cleared for low approach at or above six hundred", "LA 006")]
    [InlineData("cleared low approach at or above one thousand five hundred", "LA 1500")]
    [InlineData("cleared low approach at or above six hundred fifty", "LA 0650")]
    [InlineData("cleared for the option", "COPT")]
    [InlineData("cleared for option", "COPT")]
    public void Tower_ExpandedRules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    /// <summary>A spoken low approach restriction parses to the feet spoken: hundreds under 1,000 ft, feet from 1,000 ft.</summary>
    [Theory]
    [InlineData("cleared low approach at or above six hundred", 600)]
    [InlineData("cleared for low approach at or above one thousand five hundred", 1500)]
    [InlineData("cleared low approach at or above six hundred fifty", 650)]
    public void Tower_RestrictedLowApproach_ParsesToTheSpokenFeet(string transcript, int expectedFt)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);

        Yaat.Sim.Commands.LowApproachCommand la = Assert.IsType<Yaat.Sim.Commands.LowApproachCommand>(
            Yaat.Sim.Commands.CommandParser.Parse(result!.CanonicalCommand).Value
        );
        Assert.Equal(expectedFt, la.AtOrAboveAltitude);
    }

    // --- Phase 3: phonetic fix matcher integration ---

    [Fact]
    public void Fix_ExactMatch_PassedThrough()
    {
        // When the transcript has the correct fix name, the matcher is a no-op.
        var ctx = new MapContext([], ["CEPIN", "SUNOL"]);
        MapResult? result = PhraseologyMapper.Map("direct to cepin", ctx);
        Assert.NotNull(result);
        Assert.Equal("DCT CEPIN", result!.CanonicalCommand);
    }

    [Fact]
    public void Fix_MistranscribedAgainstProgrammedFixes_IsCorrected()
    {
        // Whisper heard "sepin"; real fix is CEPIN. The matcher should swap it in.
        var ctx = new MapContext([], ["CEPIN", "SUNOL"]);
        MapResult? result = PhraseologyMapper.Map("direct to sepin", ctx);
        Assert.NotNull(result);
        Assert.Equal("DCT CEPIN", result!.CanonicalCommand);
    }

    [Fact]
    public void Fix_NoProgrammedFixes_PassesThroughRaw()
    {
        // With no programmed fixes context, the matcher can't correct and the raw token
        // survives (upper-cased by the fill-template step? actually captures preserve case).
        MapResult? result = PhraseologyMapper.Map("direct to sepin", NoContext);
        Assert.NotNull(result);
        // Either raw or matched via nav DB fallback (if it happened to load in this test).
        // For the no-nav-DB test context, we just assert a DCT command was produced.
        Assert.StartsWith("DCT ", result!.CanonicalCommand);
    }

    [Fact]
    public void Fix_WrongTokenDoesNotCorruptOtherCaptures()
    {
        // Ensure the matcher only rewrites capture values, not literal tokens from the rule.
        var ctx = new MapContext([], ["CEPIN", "SUNOL"]);
        MapResult? result = PhraseologyMapper.Map("climb and maintain five thousand direct to sepin", ctx);
        Assert.NotNull(result);
        Assert.Equal("CM 5000, DCT CEPIN", result!.CanonicalCommand);
    }

    // --- Variadic capture {name...} ---

    [Fact]
    public void Variadic_Trailing_GreedyConsumesAllRemaining()
    {
        // Trailing variadic in the last position consumes every remaining token into one capture.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(
            ["taxi", "via", "{path...}"],
            ["taxi", "via", "b", "c", "d"]
        );
        Assert.NotNull(captures);
        Assert.Equal("b c d", captures!["path"]);
    }

    [Fact]
    public void Variadic_MidPattern_StopsAtNextLiteral()
    {
        // Variadic followed by a required literal captures up to (not including) the first
        // occurrence of that literal. Minimum 1 token consumed.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(
            ["taxi", "via", "{path...}", "hold", "short"],
            ["taxi", "via", "b", "c", "hold", "short"]
        );
        Assert.NotNull(captures);
        Assert.Equal("b c", captures!["path"]);
    }

    [Fact]
    public void Variadic_SingleTokenCapture_IsAllowed()
    {
        // Minimum-size match: exactly one variadic token before the trailing literal.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(
            ["taxi", "via", "{path...}", "hold"],
            ["taxi", "via", "b", "hold"]
        );
        Assert.NotNull(captures);
        Assert.Equal("b", captures!["path"]);
    }

    [Fact]
    public void Variadic_ZeroTokensCaptured_Fails()
    {
        // Variadic requires at least one token — an empty slice (literal immediately follows)
        // must not match.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(
            ["taxi", "via", "{path...}", "hold"],
            ["taxi", "via", "hold"]
        );
        Assert.Null(captures);
    }

    [Fact]
    public void Variadic_Trailing_ZeroInput_Fails()
    {
        // Trailing variadic with no remaining tokens must fail — minimum 1 token consumed.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(["taxi", "via", "{path...}"], ["taxi", "via"]);
        Assert.Null(captures);
    }

    [Fact]
    public void Variadic_NoMatchingNextLiteral_Fails()
    {
        // Variadic followed by a literal that never appears in the input must fail.
        Dictionary<string, string>? captures = PhraseologyMapper.TryMatchPatternForTests(
            ["taxi", "via", "{path...}", "hold"],
            ["taxi", "via", "b", "c", "d"]
        );
        Assert.Null(captures);
    }

    [Fact]
    public void Variadic_FollowedByOptional_ThrowsRuleAuthoringError()
    {
        // Optional literal directly after a variadic is ambiguous and not supported.
        Assert.Throws<InvalidOperationException>(() =>
            PhraseologyMapper.TryMatchPatternForTests(["taxi", "via", "{path...}", "hold?"], ["taxi", "via", "b", "hold"])
        );
    }

    [Fact]
    public void Variadic_FollowedByCapture_ThrowsRuleAuthoringError()
    {
        // Another capture directly after a variadic has no anchor to stop the greedy consume.
        Assert.Throws<InvalidOperationException>(() =>
            PhraseologyMapper.TryMatchPatternForTests(["taxi", "via", "{path...}", "{rwy}"], ["taxi", "via", "b", "28R"])
        );
    }

    // --- Military route (CMTR) ---

    [Fact]
    public void ClearedIntoRoute_MaintainRouteAltitudes_KeepsRouteDesignator()
    {
        // "cleared into IR149, maintain route altitudes" is the published-altitudes CMTR form
        // (7110.65 §9-2-6.a). The route ID must survive into the canonical — CMTR IR149, not the
        // literal word "route". Regression guard for the doubled {route} capture in the rule
        // ["cleared","into","{route}","maintain","{route}","altitudes"], where the second capture
        // overwrote the designator with the token "route".
        MapResult? result = PhraseologyMapper.Map("cleared into IR149 maintain route altitudes", NoContext);
        Assert.NotNull(result);
        Assert.Equal("CMTR IR149", result!.CanonicalCommand.ToUpperInvariant());
    }

    // --- Rule gaps found by the ATC ouroboros run ---

    [Theory]
    // Digit normalization turns "three sixty" / "two seventy" into 360 / 270 before matching.
    [InlineData("make left three sixty", "L360")]
    [InlineData("make a left three sixty", "L360")]
    [InlineData("make right three sixty", "R360")]
    [InlineData("left three sixty", "L360")]
    [InlineData("right three sixty", "R360")]
    [InlineData("make left two seventy", "L270")]
    [InlineData("make right two seventy", "R270")]
    [InlineData("cancel two seventy", "NO270")]
    [InlineData("cancel the two seventy", "NO270")]
    // NATO collapse turns "bravo" into "B" before matching.
    [InlineData("cleared into bravo airspace", "CLBRV")]
    [InlineData("cleared through bravo airspace", "CLBRV")]
    [InlineData("cleared to enter bravo airspace", "CLBRV")]
    [InlineData("cleared out of bravo airspace", "CLBRV")]
    [InlineData("cleared bravo airspace", "CLBRV")]
    [InlineData("cleared into the class bravo airspace", "CLBRV")]
    [InlineData("cleared through the class bravo airspace", "CLBRV")]
    // A multi-word traffic callsign after a follow / give-way cue becomes one ICAO token.
    [InlineData("follow american twenty two thirty one", "FOLLOW AAL2231")]
    [InlineData("follow the american twenty two thirty one", "FOLLOW AAL2231")]
    [InlineData("follow traffic american twenty two thirty one", "FOLLOW AAL2231")]
    [InlineData("follow american twenty two thirty one on ground", "FOLLOWG AAL2231")]
    [InlineData("follow november three four six golf on ground", "FOLLOWG N346G")]
    [InlineData("give way to american twenty two thirty one", "GIVEWAY AAL2231")]
    [InlineData("behind american twenty two thirty one", "GIVEWAY AAL2231")]
    public void OuroborosGap_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
        Assert.Null(result.Callsign);
    }

    [Theory]
    // FAA 7110.65 §7-9-2.a REMAIN OUTSIDE BRAVO AIRSPACE, with the expected-clearance minutes when given.
    [InlineData("remain outside bravo airspace", "RMOB")]
    [InlineData("remain outside the bravo", "RMOB")]
    [InlineData("remain outside the class bravo airspace", "RMOB")]
    [InlineData("remain outside bravo airspace expect clearance in five minutes", "RMOB 5")]
    [InlineData("remain outside the bravo expect clearance in five minutes", "RMOB 5")]
    public void RemainOutsideBravo_Rules(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Theory]
    // "runway" itself must not fill the {rwy} slot of the shorter rule and veto the longer one.
    [InlineData("cleared visual approach runway two eight right", "CVA 28R")]
    [InlineData("cleared visual approach two eight right", "CVA 28R")]
    public void OuroborosGap_VisualApproach_WithScenarioRunways(string transcript, string expected)
    {
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L", "30", "12", "33", "15");
        MapResult? result = PhraseologyMapper.Map(transcript, ctx);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.CanonicalCommand);
    }

    [Fact]
    public void OuroborosGap_AddressedCallsignAndFollowTraffic_AreTold_Apart()
    {
        MapResult? result = PhraseologyMapper.Map("american twenty two thirty one follow united four fifty six", NoContext);
        Assert.NotNull(result);
        Assert.Equal("AAL2231", result!.Callsign);
        Assert.Equal("FOLLOW UAL456", result.CanonicalCommand);
    }

    [Theory]
    [InlineData("cleared into IR149 maintain route altitudes", "CMTR IR149")]
    [InlineData("traffic off your right slightly behind you two miles a cessna", "RTIS RR 2 CESSNA")]
    // A cue at the end, and a cue whose callsign parse fails, leave the tokens as spoken.
    [InlineData("taxi via alpha behind", "TAXI A BEHIND")]
    // A {callsign} capture with no digit is not a callsign: no "GIVEWAY the".
    [InlineData("give way to the cessna", "(null)")]
    // §3-9-4.a forbids this conditional; "the" / "landing" must never become a traffic callsign,
    // and the line-up-and-wait clause still maps.
    [InlineData("behind the landing traffic, line up and wait", "LUAW")]
    public void OuroborosGap_NonExamples_KeepTodaysOutput(string transcript, string expected)
    {
        MapResult? result = PhraseologyMapper.Map(transcript, NoContext);
        Assert.Equal(expected, result?.CanonicalCommand.ToUpperInvariant() ?? "(null)");
    }

    [Fact]
    public void OuroborosGap_NonExample_DigitRunwayMishear_StillVetoes()
    {
        MapContext ctx = ContextWithRunways("KOAK", "28R", "28L", "10R", "10L", "30", "12", "33", "15");
        Assert.Null(PhraseologyMapper.Map("enter right downwind for runway 274", ctx));
    }

    [Fact]
    public void OuroborosGap_NonExample_TelephonyShapedTypeNotOnFrequency_IsNotACallsign()
    {
        // BOEING is an airline telephony, so "boeing seven three seven" parses as BOE737. With traffic
        // on frequency and BOE737 not among it, the phrase is an aircraft description, not a callsign.
        MapContext ctx = MapContext.Empty with
        {
            ActiveCallsigns = ["AAL2231", "UAL456"],
        };
        MapResult? result = PhraseologyMapper.Map("follow the boeing seven three seven", ctx);
        Assert.NotEqual("FOLLOW BOE737", result?.CanonicalCommand.ToUpperInvariant());
    }
}
