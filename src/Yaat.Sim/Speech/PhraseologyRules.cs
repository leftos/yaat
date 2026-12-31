using static Yaat.Sim.Commands.CanonicalCommandType;

namespace Yaat.Sim.Speech;

/// <summary>
/// Static catalog of phraseology → canonical command rules. Organized by command category to
/// mirror <c>CommandRegistry</c>. The order within a category rarely matters because
/// <see cref="PhraseologyMapper"/> picks the longest match, with rules containing fewer
/// captures preferred on ties (so literal-only rules beat capture-group rules of the same
/// length).
/// </summary>
/// <remarks>
/// Pattern syntax:
/// <list type="bullet">
///   <item><description><c>literal</c> — case-insensitive exact token match.</description></item>
///   <item><description><c>literal?</c> — optional token.</description></item>
///   <item><description><c>{name}</c> — capture one token into the named group.</description></item>
/// </list>
/// Rules are written against the NORMALIZED transcript:
/// <list type="bullet">
///   <item><description><see cref="AtcNumberParser.NormalizeDigits"/> has replaced spoken numbers with digit strings.</description></item>
///   <item><description>Runway designators like "two eight right" have been collapsed to "28R".</description></item>
///   <item><description>Filler words ("uh", "please", "sir") have been stripped.</description></item>
///   <item><description>Tokens are lowercase.</description></item>
/// </list>
/// Commands intentionally NOT covered by these rules (out of pilot phraseology scope):
/// sim-control (Force*, Warp, Delete, Pause, Rate), track (TrackAircraft, Handoff, Accept),
/// data (Consolidate, CreateFlightPlan, ChangeDestination), coordination (RD/RDH/RDR/RDACK),
/// admin-only bulk ops (SquawkAll, TaxiAll, BreakConflict).
/// </remarks>
public static partial class PhraseologyRules
{
    public static IReadOnlyList<PhraseologyRule> All { get; } = Build();

    private static List<PhraseologyRule> Build()
    {
        var rules = new List<PhraseologyRule>();
        rules.AddRange(HeadingRules());
        rules.AddRange(AltitudeSpeedRules());
        rules.AddRange(NavigationRules());
        rules.AddRange(TowerRules());
        rules.AddRange(ApproachRules());
        rules.AddRange(TrafficAdvisoryRules());
        rules.AddRange(PtacRules());
        rules.AddRange(PatternRules());
        rules.AddRange(HoldRules());
        rules.AddRange(HelicopterRules());
        rules.AddRange(TransponderRules());
        rules.AddRange([.. GroundRules(), .. PushApprovedFacingRules()]);
        rules.AddRange([.. BroadcastRules(), .. ContactRules()]);
        return rules;
    }

    // --- Heading (CommandRegistry.HeadingCommands) ---

    private static PhraseologyRule[] HeadingRules() =>
        [
            new(
                ["turn", "left", "heading", "{hdg}"],
                "TL {hdg}",
                TurnLeft,
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("turning left heading {hdg}", PilotVariantTags.None),
                        new PilotVariant("left heading {hdg}, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [new PilotVariant("left heading {hdg}", PilotVariantTags.None)],
                    [new PilotVariant("left heading {hdg}", PilotVariantTags.None)]
                )
            ),
            new(
                ["turn", "right", "heading", "{hdg}"],
                "TR {hdg}",
                TurnRight,
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("turning right heading {hdg}", PilotVariantTags.None),
                        new PilotVariant("right heading {hdg}, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [new PilotVariant("right heading {hdg}", PilotVariantTags.None)],
                    [new PilotVariant("right heading {hdg}", PilotVariantTags.None)]
                )
            ),
            // Relative turns — canonical 7110.65 5-6-2 form is "TURN (N) DEGREES LEFT/RIGHT".
            new(
                ["turn", "{deg}", "degrees", "left"],
                "RELL {deg}",
                RelativeLeft,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("turning {deg} degrees left", PilotVariantTags.None)],
                    [new PilotVariant("{deg} degrees left", PilotVariantTags.None)],
                    [new PilotVariant("{deg} degrees left", PilotVariantTags.None)]
                )
            ),
            new(
                ["turn", "{deg}", "degrees", "right"],
                "RELR {deg}",
                RelativeRight,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("turning {deg} degrees right", PilotVariantTags.None)],
                    [new PilotVariant("{deg} degrees right", PilotVariantTags.None)],
                    [new PilotVariant("{deg} degrees right", PilotVariantTags.None)]
                )
            ),
            new(
                ["fly", "heading", "{hdg}"],
                "FH {hdg}",
                FlyHeading,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("fly heading {hdg}, {cs}, thanks", PilotVariantTags.None)],
                    [new PilotVariant("heading {hdg}", PilotVariantTags.None)],
                    [new PilotVariant("heading {hdg}", PilotVariantTags.None)]
                )
            ),
            new(["heading", "{hdg}"], "FH {hdg}", FlyHeading),
            // Cardinal VFR forms: the controller says "proceed eastbound" and the canonical keeps the cardinal.
            // STT only — the readback of a cardinal heading is the direction word itself (PhraseologyVerbalizer).
            new(["proceed", "northbound"], "FH N", FlyHeading, SttOnly: true),
            new(["proceed", "northeastbound"], "FH NE", FlyHeading, SttOnly: true),
            new(["proceed", "eastbound"], "FH E", FlyHeading, SttOnly: true),
            new(["proceed", "southeastbound"], "FH SE", FlyHeading, SttOnly: true),
            new(["proceed", "southbound"], "FH S", FlyHeading, SttOnly: true),
            new(["proceed", "southwestbound"], "FH SW", FlyHeading, SttOnly: true),
            new(["proceed", "westbound"], "FH W", FlyHeading, SttOnly: true),
            new(["proceed", "northwestbound"], "FH NW", FlyHeading, SttOnly: true),
            new(
                ["fly", "present", "heading"],
                "FPH",
                FlyPresentHeading,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("maintaining present heading", PilotVariantTags.None)],
                    [],
                    [new PilotVariant("present heading", PilotVariantTags.None)]
                )
            ),
            new(["maintain", "present", "heading"], "FPH", FlyPresentHeading),
        ];

    // --- Altitude / Speed (CommandRegistry.AltitudeSpeedCommands) ---

    private static PhraseologyRule[] AltitudeSpeedRules() =>
        [
            // Climb forms
            new(
                ["climb", "and?", "maintain", "{alt}"],
                "CM {alt}",
                ClimbMaintain,
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("climbing {alt}", PilotVariantTags.None),
                        new PilotVariant("climbing to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("alright, we'll climb and maintain {alt}, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [new PilotVariant("climbing to {alt}", PilotVariantTags.FlightLevelOnly)],
                    [
                        new PilotVariant("climbing to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("up to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("{alt}", PilotVariantTags.None),
                        new PilotVariant("climbing {alt}", PilotVariantTags.None),
                        new PilotVariant("{alt:group}", PilotVariantTags.GroupFormRange),
                        new PilotVariant("climbing {alt:group}", PilotVariantTags.GroupFormRange),
                    ]
                )
            ),
            new(["climb", "to?", "{alt}"], "CM {alt}", ClimbMaintain),
            new(["expedite", "climb", "to?", "{alt}"], "EXP {alt}", Expedite),
            new(["expedite", "climb"], "EXP", Expedite),
            // Descend forms
            new(
                ["descend", "and?", "maintain", "{alt}"],
                "DM {alt}",
                DescendMaintain,
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("descending {alt}", PilotVariantTags.None),
                        new PilotVariant("descending to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("alright, we'll descend and maintain {alt}, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [new PilotVariant("descending to {alt}", PilotVariantTags.FlightLevelOnly)],
                    [
                        new PilotVariant("descending to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("down to {alt}", PilotVariantTags.FlightLevelOnly),
                        new PilotVariant("{alt}", PilotVariantTags.None),
                        new PilotVariant("descending {alt}", PilotVariantTags.None),
                        new PilotVariant("{alt:group}", PilotVariantTags.GroupFormRange),
                        new PilotVariant("descending {alt:group}", PilotVariantTags.GroupFormRange),
                    ]
                )
            ),
            new(["descend", "to?", "{alt}"], "DM {alt}", DescendMaintain),
            // "descent and maintain" — STT-only acoustic alias for Whisper mistranscriptions of
            // the verb "descend" as the homophone-adjacent noun "descent". Pattern is distinct
            // from "expedite descent {alt}" (different leading verb). SttOnly so the pilot AI
            // never speaks "descent and maintain" — the canonical pilot readback stays
            // "descend and maintain".
            new(["descent", "and?", "maintain", "{alt}"], "DM {alt}", DescendMaintain, SttOnly: true),
            // "descendant maintain" — STT-only acoustic alias: Whisper fuses "descend and" into
            // the single word "descendant" (observed on real mic captures, e.g. the probe-2
            // eval-corpus clip). Same rationale as the "descent" alias above.
            new(["descendant", "maintain", "{alt}"], "DM {alt}", DescendMaintain, SttOnly: true),
            new(["expedite", "descent", "to?", "{alt}"], "EXP {alt}", Expedite),
            new(["expedite", "descent"], "EXP", Expedite),
            // Neutral "maintain {alt}" — caller may want CM vs DM based on current alt.
            // For now we emit CM; a future iteration can add context-sensitive dispatch.
            new(["maintain", "{alt}"], "CM {alt}", ClimbMaintain),
            // Speed — 7110.65 §5-7-2.a.1 canonical form is "MAINTAIN (speed) KNOTS".
            new(
                ["maintain", "{spd}", "knots"],
                "SPD {spd}",
                Speed,
                // The speed-change rows speak only against the aircraft's current speed (AIM 4-4-12.c, 7110.65 5-7-2.a.4 form).
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("slowing to {spd} knots", PilotVariantTags.SlowingOnly),
                        new PilotVariant("speeding up to {spd} knots", PilotVariantTags.SpeedingOnly),
                        new PilotVariant("maintaining {spd} knots", PilotVariantTags.MaintainingOnly),
                        new PilotVariant("we'll maintain {spd} knots, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [
                        new PilotVariant("{spd} knots", PilotVariantTags.None),
                        new PilotVariant("slowing to {spd} knots", PilotVariantTags.SlowingOnly),
                        new PilotVariant("speeding up to {spd} knots", PilotVariantTags.SpeedingOnly),
                        new PilotVariant("maintaining {spd} knots", PilotVariantTags.MaintainingOnly),
                    ],
                    [
                        new PilotVariant("{spd} knots", PilotVariantTags.None),
                        new PilotVariant("speed {spd}", PilotVariantTags.None),
                        new PilotVariant("{spd:group} knots", PilotVariantTags.None),
                        new PilotVariant("speed {spd:group}", PilotVariantTags.None),
                    ]
                )
            ),
            new(["reduce", "speed", "to?", "{spd}"], "SPD {spd}", Speed),
            new(["increase", "speed", "to?", "{spd}"], "SPD {spd}", Speed),
            new(["maintain", "speed", "{spd}"], "SPD {spd}", Speed),
            new(["speed", "{spd}"], "SPD {spd}", Speed),
            new(["slow", "to?", "{spd}"], "SPD {spd}", Speed),
            // A busy "wilco" reads back resume normal speed, resume published speed and reduce to final approach speed, which carry no number
            // (7110.65 2-4-3 NOTE 1.1); delete speed restrictions keeps its words (7110.65 5-7-4.a NOTE vs 5-7-4.d).
            new(
                ["resume", "normal", "speed"],
                "RNS",
                ResumeNormalSpeed,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("resuming normal speed", PilotVariantTags.None)],
                    [],
                    [new PilotVariant("wilco", PilotVariantTags.None)]
                )
            ),
            new(
                ["resume", "published", "speed"],
                "RPS",
                ResumePublishedSpeed,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("resuming published speed", PilotVariantTags.None)],
                    [],
                    [new PilotVariant("wilco", PilotVariantTags.None)]
                )
            ),
            new(["no", "speed", "restrictions"], "DSR", DeleteSpeedRestrictions),
            new(["delete", "speed", "restrictions"], "DSR", DeleteSpeedRestrictions),
            // "Reduce to final approach speed" / "reduce to final" aren't in the 7110.65 phrase
            // boxes but are commonly spoken on frequency. Keep as recognition rules.
            new(
                ["reduce", "to", "final", "approach", "speed"],
                "RFAS",
                ReduceToFinalApproachSpeed,
                PilotVariants: PilotVariantSet.BusyOnly(new PilotVariant("wilco", PilotVariantTags.None))
            ),
            new(["reduce", "to", "final"], "RFAS", ReduceToFinalApproachSpeed),
            new(["normal", "rate"], "NORM", NormalRate),
            new(
                ["maintain", "mach", "{mach}"],
                "MACH {mach}",
                Mach,
                PilotVariants: PilotVariantSet.BusyOnly(new PilotVariant("mach {mach}", PilotVariantTags.None))
            ),
            new(["mach", "{mach}"], "MACH {mach}", Mach),
            // FAA 7110.65 §5-7-2: "MAINTAIN MAXIMUM FORWARD SPEED". The readback is PilotResponder.BuildMaximumForwardSpeed's.
            new(["maintain", "maximum", "forward", "speed"], "SMAX", SpeedMax),
            // FAA 7110.65 §5-7, AIM §4-4: "Maintain (speed) until (fix), then …". The canonical
            // form "SPD {spd} UNTIL {fix}" is rewritten by CommandSchemeParser.ExpandSpeedUntil
            // into "SPD {spd}; AT {fix} RNS" — a sequenced speed assignment that resumes normal
            // speed when the aircraft crosses the fix.
            new(["maintain", "{spd}", "knots?", "until", "{fix}"], "SPD {spd} UNTIL {fix}", Speed),
            // FAA 7110.65 §4-5, §6-6, AIM §4-4: "CRUISE (altitude)" — block-altitude assignment
            // (aircraft may operate at any altitude from MEA up to and including the assigned
            // cruise altitude). ParseAltitudeHundreds normalizes feet → hundreds, so "5000" and
            // "50" both store as 50 hundreds.
            new(["cruise", "{alt}"], "CRUISE {alt}", Cruise),
            // Climb via SID (FAA 7110.65 §4-3-2, §4-5-7, §5-2-9, §5-5-14). The bare form
            // engages SID vertical guidance using the aircraft's already-assigned SID; the
            // "except maintain" override sets a temporary ceiling via ClimbViaCommand.Altitude.
            // Named-SID phrasings ("climb via the SUZAN2 departure") need a SID-name
            // normalizer that doesn't exist yet — out of scope for this rule set.
            new(["climb", "via", "sid"], "CVIA", ClimbVia),
            new(["climb", "via", "sid", "except", "maintain", "{alt}"], "CVIA {alt}", ClimbVia),
            // Whisper dropped the SID word entirely ("climb via except maintain five thousand").
            new(["climb", "via", "except", "maintain", "{alt}"], "CVIA {alt}", ClimbVia, SttOnly: true),
            // Whisper garbles the SID word after "climb via" ("sid" heard as "sidd" / "si" /
            // "sit", or any other stray word). The one-word capture is dropped from the output —
            // bare CVIA uses the aircraft's already-filed SID. SttOnly so the pilot AI keeps
            // reading back the literal "climb via sid" form. The literal "sid" rules win the
            // equal-length tie on literal count; the "{sid} departure" rules consume more tokens
            // and win on length when their SID validates. The {viaword} guard in PhraseologyMapper
            // rejects a clearance keyword or numeric capture, and any capture followed by
            // "departure", so the SID-name form keeps its procedure validation.
            new(["climb", "via", "the?", "{viaword}"], "CVIA", ClimbVia, SttOnly: true),
            new(["climb", "via", "the?", "{viaword}", "except", "maintain", "{alt}"], "CVIA {alt}", ClimbVia, SttOnly: true),
            // Climb via with explicit SID name (FAA 7110.65 §4-5: "CLIMB VIA (SID name and number)").
            // The SID name is dropped — bare CVIA uses the aircraft's already-filed SID, and we
            // don't model on-the-fly SID amendment as a canonical. SttOnly so the pilot AI keeps
            // reading back as the bare "climb via sid" form. {sid} capture is validated against
            // MapContext.Procedures so we don't emit CVIA when the spoken name isn't a real SID.
            new(["climb", "via", "the?", "{sid}", "departure"], "CVIA", ClimbVia, SttOnly: true),
            new(["climb", "via", "the?", "{sid}", "departure", "except", "maintain", "{alt}"], "CVIA {alt}", ClimbVia, SttOnly: true),
            // Descend via with explicit STAR name (FAA 7110.65 §4-5, §4-7, AIM §5-4: "DESCEND VIA
            // (STAR) ARRIVAL"). Emits JARR which routes to JoinStarCommand — the DV parser also
            // falls through to JoinStar on non-numeric arg, so DV/JARR are interchangeable here.
            // SttOnly because pilots typically read this back as "descending via …" pilot speech,
            // not the controller phrasing.
            new(["descend", "via", "the?", "{star}", "arrival"], "JARR {star}", JoinStar, SttOnly: true),
            new(["descend", "via", "the?", "{star}", "arrival", "{transition}", "transition"], "JARR {star} {transition}", JoinStar, SttOnly: true),
            // Bare STAR clearance (FAA 7110.65 §4-7, AIM §5-4: "(STAR name and number) ARRIVAL"
            // and optional "(transition) TRANSITION"). Leading-capture rules are risk-bounded by
            // the {star} procedure-validation post-pass in PhraseologyMapper — only canonical
            // STAR names from the active scenario satisfy it.
            new(["cleared", "{star}", "arrival"], "JARR {star}", JoinStar, SttOnly: true),
            new(["cleared", "{star}", "arrival", "{transition}", "transition"], "JARR {star} {transition}", JoinStar, SttOnly: true),
            new(["{star}", "arrival", "{transition}", "transition"], "JARR {star} {transition}", JoinStar, SttOnly: true),
            new(["{star}", "arrival"], "JARR {star}", JoinStar, SttOnly: true),
        ];

    // --- Navigation (CommandRegistry.NavigationCommands) ---

    private static PhraseologyRule[] NavigationRules() =>
        [
            new(
                ["proceed", "direct", "to?", "{fix}"],
                "DCT {fix}",
                DirectTo,
                PilotVariants: new PilotVariantSet(
                    [
                        new PilotVariant("we'll head direct {fix}", PilotVariantTags.None),
                        new PilotVariant("alright, direct {fix}, {cs}, thanks", PilotVariantTags.None),
                    ],
                    [new PilotVariant("direct {fix}", PilotVariantTags.None)],
                    [new PilotVariant("direct {fix}", PilotVariantTags.None)]
                )
            ),
            new(["direct", "to?", "{fix}"], "DCT {fix}", DirectTo),
            new(["fly", "direct", "{fix}"], "DCT {fix}", DirectTo),
            // Proceed on course (7110.65 4-3-2, 9-2-10): the handler builds the readback, naming the fix it rejoined at
            // (OnCourseDirect, OnCourseToDestination).
            new(["proceed", "on", "course"], "OC", OnCourse, SttOnly: true),
            new(["on", "course"], "OC", OnCourse),
            new(
                ["turn", "left", "direct", "to?", "{fix}"],
                "TLDCT {fix}",
                TurnLeftDirectTo,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("turning left direct {fix}", PilotVariantTags.None)],
                    [],
                    [new PilotVariant("left direct {fix}", PilotVariantTags.None)]
                )
            ),
            new(
                ["turn", "right", "direct", "to?", "{fix}"],
                "TRDCT {fix}",
                TurnRightDirectTo,
                PilotVariants: new PilotVariantSet(
                    [new PilotVariant("turning right direct {fix}", PilotVariantTags.None)],
                    [],
                    [new PilotVariant("right direct {fix}", PilotVariantTags.None)]
                )
            ),
            new(
                ["when", "able", "direct", "to?", "{fix}"],
                "ADCT {fix}",
                AppendDirectTo,
                PilotVariants: PilotVariantSet.BusyOnly(new PilotVariant("when able direct {fix}", PilotVariantTags.None))
            ),
            new(["after", "{current}", "direct", "to?", "{fix}"], "ADCT {fix}", AppendDirectTo),
            // Cross-fix altitude restrictions. FAA 7110.65 §4-5-7, §5-7-2.d, AIM §4-4-10, §5-3-1.
            // The verbalizer reads back every cross-fix restriction without a speed, and the
            // at-or-above / at-or-below ones with a speed, from the CrossFixAt* variant sets below
            // rather than these rules, so AT-OR-ABOVE / AT-OR-BELOW are marked SttOnly. Flight-level
            // forms ("at flight level two five zero") are normalized to a single digit token by
            // AtcNumberParser so they match "{alt}" directly without a dedicated rule.
            new(["cross", "{fix}", "at", "{alt}"], "CFIX {fix} AT {alt}", CrossFix),
            new(["cross", "{fix}", "at", "and?", "maintain", "{alt}"], "CFIX {fix} AT {alt}", CrossFix),
            new(["cross", "{fix}", "at", "or", "above", "{alt}"], "CFIX {fix} A{alt}", CrossFix, SttOnly: true),
            new(["cross", "{fix}", "at", "or", "below", "{alt}"], "CFIX {fix} B{alt}", CrossFix, SttOnly: true),
            // Combined altitude + speed crossing (7110.65 §5-7-2.d: "CROSS (fix) AT AND MAINTAIN
            // (altitude) AT (specified speed) KNOTS"). The trailing "{speed} knots" literal
            // anchors the second "at" so it can't be confused with the first.
            new(["cross", "{fix}", "at", "and?", "maintain?", "{alt}", "at", "{speed}", "knots"], "CFIX {fix} AT {alt} {speed}", CrossFix),
            // Whisper drops the second "at" ("... one four thousand two four zero knots"). The
            // {speed} literal "knots" anchors the tail, so no second "at" is needed. SttOnly so
            // the pilot AI keeps reading back the codified "... maintain {alt} at {speed}" form.
            new(["cross", "{fix}", "at", "and?", "maintain?", "{alt}", "{speed}", "knots"], "CFIX {fix} AT {alt} {speed}", CrossFix, SttOnly: true),
            // FAA 7110.65 §5-6-6: "DEPART (fix) HEADING (degrees)" — departure-fix heading
            // assignment used for radar departures off published fixes.
            new(["depart", "{fix}", "heading", "{hdg}"], "DEPART {fix} {hdg}", DepartFix),
            // Military training routes (7110.65 §9-2-6.a) and aerial refueling (§9-2-13).
            //
            // All SttOnly: these recognise the controller's spoken form, but the pilot readback is
            // built in PilotResponder.VerbalizeForReadback instead. Two reasons the rule renderer
            // cannot produce it. Selection: CMTR has three forms (published altitudes, an assigned
            // altitude, at-or-below) that differ by which argument is present, and rule choice
            // happens per canonical type without seeing the arguments, so the longest pattern wins
            // and an assigned altitude is silently read back as "maintain route altitudes".
            // Punctuation: RenderPattern joins tokens with spaces, and these clauses need the comma
            // that separates the clearance from its altitude.
            new(["cleared", "into", "{route}", "maintain", "route", "altitudes"], "CMTR {route}", ClearedIntoMilitaryRoute, SttOnly: true),
            new(["cleared", "into", "{route}"], "CMTR {route}", ClearedIntoMilitaryRoute, SttOnly: true),
            new(["cleared", "into", "{route}", "maintain", "{alt}"], "CMTR {route} {alt}", ClearedIntoMilitaryRoute, SttOnly: true),
            new(
                ["cleared", "into", "{route}", "maintain", "at", "or", "below", "{alt}"],
                "CMTR {route} B{alt}",
                ClearedIntoMilitaryRoute,
                SttOnly: true
            ),
            // §9-2-13's designator inverts against §2-5-1.f: the number is spoken and "track"
            // follows it, so the letters "A-R" are never said.
            new(
                ["cleared", "to", "conduct", "refueling", "along", "{track}", "track", "maintain", "block", "{floor}", "through", "{ceiling}"],
                "CAR {track} {floor} {ceiling}",
                ClearedToConductRefueling,
                SttOnly: true
            ),
            new(["cleared", "to", "conduct", "refueling", "along", "{track}", "track"], "CAR {track}", ClearedToConductRefueling, SttOnly: true),
        ];

    // --- Tower (CommandRegistry.TowerCommands) ---

    private static PhraseologyRule[] TowerRules() =>
        [
            // Line up and wait. FAA 7110.65 3-9-4 leads with the runway ("RUNWAY 28R, LINE UP AND
            // WAIT"); the runway-suffix form mirrors ICAO. The {rwy} capture is carried as the
            // clearance's named runway (LUAW {rwy}), judged as CTO's below.
            new(["runway", "{rwy}", "line", "up", "and", "wait"], "LUAW {rwy}", LineUpAndWait),
            new(["runway", "{rwy}", "position", "and", "hold"], "LUAW {rwy}", LineUpAndWait),
            // 7110.65 3-9-4.m intersection: "RUNWAY 33 AT K, LINE UP AND WAIT"; 3-9-4.n: "RUNWAY 28L FULL LENGTH, LINE UP AND WAIT".
            new(["runway", "{rwy}", "at", "{taxiway}", "line", "up", "and", "wait"], "LUAW {rwy}", LineUpAndWait),
            new(["runway", "{rwy}", "full", "length", "line", "up", "and", "wait"], "LUAW {rwy}", LineUpAndWait),
            new(["line", "up", "and", "wait", "runway", "{rwy}"], "LUAW {rwy}", LineUpAndWait),
            new(["line", "up", "and", "wait"], "LUAW", LineUpAndWait),
            new(["position", "and", "hold"], "LUAW", LineUpAndWait), // legacy US phraseology
            // Cleared for takeoff. FAA 7110.65 3-9-10 leads with the runway ("RUNWAY 28R, cleared
            // for takeoff"); ICAO phraseology trails it ("cleared for takeoff runway 28R"). The
            // {rwy} capture is carried as the clearance's named runway (CTO {rwy}): a runway that
            // matches the aircraft's assigned one clears it as a bare CTO would, and one that does not
            // is queried or refused by the pilot instead of being dropped.
            new(["runway", "{rwy}", "cleared", "for", "takeoff"], "CTO {rwy}", ClearedForTakeoff),
            new(["runway", "{rwy}", "clear", "for", "takeoff"], "CTO {rwy}", ClearedForTakeoff),
            // 7110.65 3-9-10.b intersection departure: "RUNWAY 28R AT E, cleared for takeoff".
            new(["runway", "{rwy}", "at", "{taxiway}", "cleared", "for", "takeoff"], "CTO {rwy}", ClearedForTakeoff),
            // 7110.65 3-9-10 full-length departure: "RUNWAY 28R FULL LENGTH, cleared for takeoff".
            new(["runway", "{rwy}", "full", "length", "cleared", "for", "takeoff"], "CTO {rwy}", ClearedForTakeoff),
            new(["cleared", "for", "takeoff", "runway", "{rwy}"], "CTO {rwy}", ClearedForTakeoff),
            // "cleared for takeoff, on course": on course is the takeoff clearance's own modifier (CTO OC), so the longer
            // match keeps it from mapping to a standalone airborne OC.
            new(["runway", "{rwy}", "cleared", "for", "takeoff", "on", "course"], "CTO {rwy} OC", ClearedForTakeoff, SttOnly: true),
            new(["cleared", "for", "takeoff", "runway", "{rwy}", "on", "course"], "CTO {rwy} OC", ClearedForTakeoff, SttOnly: true),
            new(["runway", "{rwy}", "clear", "for", "takeoff", "on", "course"], "CTO {rwy} OC", ClearedForTakeoff, SttOnly: true),
            new(
                ["runway", "{rwy}", "at", "{taxiway}", "cleared", "for", "takeoff", "on", "course"],
                "CTO {rwy} OC",
                ClearedForTakeoff,
                SttOnly: true
            ),
            new(["runway", "{rwy}", "full", "length", "cleared", "for", "takeoff", "on", "course"], "CTO {rwy} OC", ClearedForTakeoff, SttOnly: true),
            new(["cleared", "for", "takeoff", "on", "course"], "CTO OC", ClearedForTakeoff, SttOnly: true),
            new(["clear", "for", "takeoff", "on", "course"], "CTO OC", ClearedForTakeoff, SttOnly: true),
            new(["cleared", "for", "takeoff"], "CTO", ClearedForTakeoff),
            new(["clear", "for", "takeoff"], "CTO", ClearedForTakeoff),
            new(["cancel", "takeoff", "clearance"], "CTOC", CancelTakeoffClearance),
            // Cleared to land. Same word-order story as CTO above — accept both runway-prefixed
            // (US tower phraseology) and runway-suffixed (ICAO) forms.
            new(["runway", "{rwy}", "cleared", "to", "land"], "CLAND", ClearedToLand),
            new(["runway", "{rwy}", "clear", "to", "land"], "CLAND", ClearedToLand),
            new(["cleared", "to", "land", "runway", "{rwy}"], "CLAND", ClearedToLand),
            new(["cleared", "to", "land"], "CLAND", ClearedToLand),
            new(["clear", "to", "land"], "CLAND", ClearedToLand),
            new(["cancel", "landing", "clearance"], "CLC", CancelLandingClearance),
            // Land and hold short
            // FAA 7110.65 3-11-2: "RUNWAY 28R, cleared to land, hold short of runway 33." Runway
            // leads; the hold-short runway tail-anchors the clearance. Both word orders accepted.
            new(["runway", "{rwy}", "cleared", "to", "land", "hold", "short", "of?", "runway", "{holdrwy}"], "LAHSO {holdrwy}", LandAndHoldShort),
            new(["cleared", "to", "land", "runway", "{rwy}", "hold", "short", "of?", "runway", "{holdrwy}"], "LAHSO {holdrwy}", LandAndHoldShort),
            new(["lahso", "runway", "{rwy}"], "LAHSO {rwy}", LandAndHoldShort),
            // Go around
            new(["go", "around", "fly", "heading", "{hdg}"], "GA {hdg}", GoAround),
            new(["go", "around", "make", "left", "traffic"], "GA MLT", GoAround),
            new(["go", "around", "make", "right", "traffic"], "GA MRT", GoAround),
            new(["go", "around"], "GA", GoAround),
            // Option/touch-and-go. Per 7110.65 3-8-2 the runway leads ("RUNWAY 28R, cleared
            // touch and go") in US tower phraseology; runway-suffix form accepted for ICAO parity.
            new(["runway", "{rwy}", "cleared", "for", "touch", "and", "go"], "TG", TouchAndGo),
            new(["runway", "{rwy}", "cleared", "touch", "and", "go"], "TG", TouchAndGo),
            new(["cleared", "touch", "and", "go", "runway", "{rwy}"], "TG", TouchAndGo),
            new(["cleared", "for", "touch", "and", "go"], "TG", TouchAndGo),
            new(["cleared", "touch", "and", "go"], "TG", TouchAndGo),
            new(["touch", "and", "go"], "TG", TouchAndGo),
            new(["cleared", "for", "stop", "and", "go"], "SG", StopAndGo),
            new(["cleared", "stop", "and", "go"], "SG", StopAndGo),
            new(["stop", "and", "go"], "SG", StopAndGo),
            // 7110.65 3-10-10 restricted low approach. Ahead of the bare rules so the longer phrase wins. SttOnly: the
            // pilot's readback is built by PilotResponder, which places the altitude ahead of the runway.
            new(["cleared", "for", "low", "approach", "at", "or", "above", "{alt}"], "LA {alt}", LowApproach, SttOnly: true),
            new(["cleared", "low", "approach", "at", "or", "above", "{alt}"], "LA {alt}", LowApproach, SttOnly: true),
            new(["cleared", "for", "low", "approach"], "LA", LowApproach),
            new(["cleared", "low", "approach"], "LA", LowApproach),
            new(["cleared", "for", "the", "option"], "COPT", ClearedForOption),
            new(["cleared", "for", "option"], "COPT", ClearedForOption),
            // §3-10-11 "option approved" — alternate shorthand. SttOnly so the pilot AI
            // keeps reading back as the canonical "cleared for the option".
            new(["option", "approved"], "COPT", ClearedForOption, SttOnly: true),
            // §2-1-20 "CAUTION WAKE TURBULENCE" — bare wake-turbulence caution. Trailing
            // traffic description is dropped because WakeAdvisory carries no args.
            new(["caution", "wake", "turbulence"], "CWT", WakeAdvisory),
            new(["caution", "wake", "turbulence", "{traffic...}"], "CWT", WakeAdvisory, SttOnly: true),
            // FAA 7110.65 §7-9-2: CLEARED THROUGH/TO ENTER/OUT OF BRAVO AIRSPACE.
            new(["cleared", "through", "bravo", "airspace"], "CLBRV", ClearedBravoAirspace),
            new(["cleared", "to", "enter", "bravo", "airspace"], "CLBRV", ClearedBravoAirspace),
            new(["cleared", "into", "bravo", "airspace"], "CLBRV", ClearedBravoAirspace),
            new(["cleared", "out", "of", "bravo", "airspace"], "CLBRV", ClearedBravoAirspace),
            new(["cleared", "bravo", "airspace"], "CLBRV", ClearedBravoAirspace),
            // Letter twins of the forms above: NATO collapse turns "bravo" into "B" before matching,
            // so the spoken literals only serve the pilot verbalizer. "the class bravo airspace" is
            // accepted here too.
            new(["cleared", "through", "the?", "class?", "b", "airspace"], "CLBRV", ClearedBravoAirspace, SttOnly: true),
            new(["cleared", "to", "enter", "the?", "class?", "b", "airspace"], "CLBRV", ClearedBravoAirspace, SttOnly: true),
            new(["cleared", "into", "the?", "class?", "b", "airspace"], "CLBRV", ClearedBravoAirspace, SttOnly: true),
            new(["cleared", "out", "of", "the?", "class?", "b", "airspace"], "CLBRV", ClearedBravoAirspace, SttOnly: true),
            new(["cleared", "the?", "class?", "b", "airspace"], "CLBRV", ClearedBravoAirspace, SttOnly: true),
            // FAA 7110.65 §7-9-2.a REMAIN OUTSIDE BRAVO AIRSPACE, and §7-9-2.c's time to expect clearance. The forms with the
            // minutes are SttOnly: the pilot's readback is built by PilotResponder, which says the minutes digit by digit.
            new(
                ["remain", "outside", "bravo", "airspace", "expect", "clearance", "in", "{minutes}", "minutes?", "minute?"],
                "RMOB {minutes}",
                RemainOutsideBravo,
                SttOnly: true
            ),
            new(
                ["remain", "outside", "the", "bravo", "expect", "clearance", "in", "{minutes}", "minutes?", "minute?"],
                "RMOB {minutes}",
                RemainOutsideBravo,
                SttOnly: true
            ),
            new(["remain", "outside", "bravo", "airspace"], "RMOB", RemainOutsideBravo),
            new(["remain", "outside", "the", "bravo"], "RMOB", RemainOutsideBravo),
            // Letter twins of the forms above, for the NATO collapse of "bravo" into "B".
            new(
                ["remain", "outside", "the?", "class?", "b", "airspace?", "expect", "clearance", "in", "{minutes}", "minutes?", "minute?"],
                "RMOB {minutes}",
                RemainOutsideBravo,
                SttOnly: true
            ),
            new(["remain", "outside", "the?", "class?", "b", "airspace?"], "RMOB", RemainOutsideBravo, SttOnly: true),
            // AIM 3-2: "Aircraft calling Dulles approach control, standby" answers a caller without its
            // callsign, so it never establishes communications (AIM 3-2-4 note 3): the unaddressed STBYU,
            // ahead of the addressed "standby" below. "{facility...}" scans up to the required "standby"/"stand".
            new(["aircraft", "calling", "standby"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "stand", "by"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["station", "calling", "standby"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["station", "calling", "stand", "by"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "standby"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "stand", "by"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "standby"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "stand", "by"], "STBYU", SayStandByUnaddressed, SttOnly: true),
            // AIM 3-2-4 / 3-2-5 and 7110.65 7-8-4: "(aircraft callsign) standby"
            // establishes two-way radio communications for Class C/D entry.
            new(["standby"], "STBY", AcknowledgePilotContact),
            new(["roger"], "STBY", AcknowledgePilotContact),
        ];

    // --- Approach (CommandRegistry.ApproachCommands) ---

    private static PhraseologyRule[] ApproachRules() =>
        [
            // Cleared — ILS/RNAV use CAPP with type-prefixed runway (ILS28R, RNAV28R).
            new(["cleared", "ils", "runway", "{rwy}", "approach"], "CAPP ILS{rwy}", ClearedApproach),
            new(["cleared", "ils", "{rwy}", "approach"], "CAPP ILS{rwy}", ClearedApproach),
            new(["cleared", "rnav", "runway", "{rwy}", "approach"], "CAPP RNAV{rwy}", ClearedApproach),
            new(["cleared", "rnav", "{rwy}", "approach"], "CAPP RNAV{rwy}", ClearedApproach),
            // Approach-type variants beyond ILS/RNAV (7110.65 §4-8-1, AIM §5-4). The type
            // prefix on the canonical approach ID is resolved by NavigationDatabase
            // .ResolveApproachId — LOC→L, LOC BC→B, VOR→V, LDA→X.
            new(["cleared", "localizer", "back", "course", "runway", "{rwy}", "approach"], "CAPP B{rwy}", ClearedApproach),
            new(["cleared", "localizer", "back", "course", "{rwy}", "approach"], "CAPP B{rwy}", ClearedApproach),
            new(["cleared", "localizer", "runway", "{rwy}", "approach"], "CAPP LOC{rwy}", ClearedApproach),
            new(["cleared", "localizer", "{rwy}", "approach"], "CAPP LOC{rwy}", ClearedApproach),
            new(["cleared", "vor", "runway", "{rwy}", "approach"], "CAPP VOR{rwy}", ClearedApproach),
            new(["cleared", "vor", "{rwy}", "approach"], "CAPP VOR{rwy}", ClearedApproach),
            new(["cleared", "lda", "runway", "{rwy}", "approach"], "CAPP LDA{rwy}", ClearedApproach),
            new(["cleared", "lda", "{rwy}", "approach"], "CAPP LDA{rwy}", ClearedApproach),
            new(["cleared", "straight", "in", "ils", "runway", "{rwy}", "approach"], "CAPPSI ILS{rwy}", ClearedApproachStraightIn),
            new(["cleared", "straight", "in", "rnav", "runway", "{rwy}", "approach"], "CAPPSI RNAV{rwy}", ClearedApproachStraightIn),
            // Visual approach — distinct canonical (CVA, not CAPP). 7110.65 7-4-3.b:
            // "CLEARED VISUAL APPROACH RUNWAY (number)".
            new(["cleared", "visual", "approach", "runway", "{rwy}"], "CVA {rwy}", ClearedVisualApproach),
            new(["cleared", "visual", "approach", "{rwy}"], "CVA {rwy}", ClearedVisualApproach),
            // Generic auto-resolve form
            new(["cleared", "approach"], "CAPP", ClearedApproach),
            new(["cleared", "for", "the?", "approach"], "CAPP", ClearedApproach),
            // Join approach
            new(["join", "the?", "ils", "runway", "{rwy}", "approach"], "JAPP ILS{rwy}", JoinApproach),
            new(["join", "the?", "rnav", "runway", "{rwy}", "approach"], "JAPP RNAV{rwy}", JoinApproach),
            // Expect approach — 7110.65 form is "EXPECT (type) APPROACH RUNWAY (number)".
            new(["expect", "ils", "runway", "{rwy}", "approach"], "EAPP ILS{rwy}", ExpectApproach),
            new(["expect", "ils", "approach", "runway", "{rwy}"], "EAPP ILS{rwy}", ExpectApproach),
            new(["expect", "rnav", "runway", "{rwy}", "approach"], "EAPP RNAV{rwy}", ExpectApproach),
            new(["expect", "rnav", "approach", "runway", "{rwy}"], "EAPP RNAV{rwy}", ExpectApproach),
            new(["expect", "visual", "approach", "runway", "{rwy}"], "EAPP VIS{rwy}", ExpectApproach),
            // Expect-approach type variants beyond ILS/RNAV/visual (FAA 7110.65 §4-7-5).
            // Same prefix encoding as ClearedApproach above.
            new(["expect", "localizer", "back", "course", "runway", "{rwy}", "approach"], "EAPP B{rwy}", ExpectApproach),
            new(["expect", "localizer", "runway", "{rwy}", "approach"], "EAPP LOC{rwy}", ExpectApproach),
            new(["expect", "vor", "runway", "{rwy}", "approach"], "EAPP VOR{rwy}", ExpectApproach),
            new(["expect", "lda", "runway", "{rwy}", "approach"], "EAPP LDA{rwy}", ExpectApproach),
            // Traffic following
            new(["follow", "traffic", "{callsign}"], "FOLLOW {callsign}", Follow),
            new(["follow", "the?", "{callsign}"], "FOLLOW {callsign}", Follow),
            // Report-in-sight — 7110.65 5-11-1 uses "REPORT (airport) IN SIGHT".
            // "Field in sight" is colloquial; we accept both.
            new(["report", "airport", "in", "sight"], "RFIS", ReportFieldInSight),
            new(["report", "field", "in", "sight"], "RFIS", ReportFieldInSight),
            new(["report", "traffic", "in", "sight"], "RTIS", ReportTrafficInSight),
        ];

    // --- VFR-style traffic advisories (CommandRegistry.ReportTrafficInSight descriptive forms) ---
    //
    // Controller-issued advisories spoken in plain VFR-tower phraseology, mapped to the canonical
    // RTIS descriptive forms (relative-position / pattern-leg / landmark). All SttOnly: the pilot AI
    // never speaks these — they are things the controller says, recovered from the controller's mic.
    // Optional "mile?"/"miles?" absorbs either unit spelling; "a?"/"an?" absorbs the article before
    // the type word. Landmark names collapse to a fix identifier in the pronunciation pre-pass
    // (NavigationDatabase) before matching, so "{landmark}" sees a single token (e.g. VPCOL).
    private static PhraseologyRule[] TrafficAdvisoryRules() =>
        [
            // Relative position off the nose (8 octants).
            TrafficAdvisory(
                ["traffic", "off", "your?", "the?", "nose", "and?", "to?", "the?", "right", "{miles}", "mile?", "miles?"],
                "RTIS NR {miles} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "off", "your?", "the?", "nose", "and?", "to?", "the?", "left", "{miles}", "mile?", "miles?"],
                "RTIS NL {miles} {type}"
            ),
            TrafficAdvisory(["traffic", "off", "your?", "the?", "nose", "{miles}", "mile?", "miles?"], "RTIS NOSE {miles} {type}"),
            TrafficAdvisory(
                ["traffic", "off", "your?", "the?", "right", "and?", "slightly?", "behind", "you?", "{miles}", "mile?", "miles?"],
                "RTIS RR {miles} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "off", "your?", "the?", "left", "and?", "slightly?", "behind", "you?", "{miles}", "mile?", "miles?"],
                "RTIS LR {miles} {type}"
            ),
            TrafficAdvisory(["traffic", "off", "your?", "to?", "your?", "the?", "right", "{miles}", "mile?", "miles?"], "RTIS R {miles} {type}"),
            TrafficAdvisory(["traffic", "off", "your?", "to?", "your?", "the?", "left", "{miles}", "mile?", "miles?"], "RTIS L {miles} {type}"),
            TrafficAdvisory(["traffic", "off", "your?", "the?", "tail", "{miles}", "mile?", "miles?"], "RTIS TAIL {miles} {type}"),
            TrafficAdvisory(["traffic", "behind", "{miles}", "mile?", "miles?"], "RTIS TAIL {miles} {type}"),
            // Pattern legs.
            TrafficAdvisory(
                ["traffic", "on?", "a?", "{miles}", "mile?", "miles?", "left", "downwind", "for?", "runway?", "{rwy}"],
                "RTIS DW L {miles} {rwy} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "on?", "a?", "{miles}", "mile?", "miles?", "right", "downwind", "for?", "runway?", "{rwy}"],
                "RTIS DW R {miles} {rwy} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "on?", "a?", "{miles}", "mile?", "miles?", "left", "base", "for?", "runway?", "{rwy}"],
                "RTIS BASE L {miles} {rwy} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "on?", "a?", "{miles}", "mile?", "miles?", "right", "base", "for?", "runway?", "{rwy}"],
                "RTIS BASE R {miles} {rwy} {type}"
            ),
            TrafficAdvisory(
                ["traffic", "on?", "a?", "{miles}", "mile?", "miles?", "final", "for?", "runway?", "{rwy}"],
                "RTIS FINAL {miles} {rwy} {type}"
            ),
            // Landmark / VFR reporting point.
            TrafficAdvisory(["traffic", "over", "the?", "{landmark}"], "RTIS OVER {landmark} {type}"),
        ];

    /// <summary>
    /// One traffic-advisory rule: the spoken position, then the shared type tail. The type follows an
    /// optional article ("a" / "an") or a stray "of" / "to", which is how Whisper often hears "a Boeing".
    /// </summary>
    private static PhraseologyRule TrafficAdvisory(string[] position, string canonical) =>
        new([.. position, "a?", "an?", "of?", "to?", "{type}"], canonical, ReportTrafficInSight, SttOnly: true);

    // --- Position-Turn-Altitude-Clearance (CommandRegistry.PositionTurnAltitudeClearance) ---
    //
    // PTAC is a combined vector + altitude + approach clearance issued as a single instruction.
    // When the controller speaks the full "turn heading X, descend to Y, cleared approach Z"
    // sequence in one transmission, the longest-match engine collapses it to a single PTAC
    // clause rather than emitting TL + DM + CAPP as three separate outputs — this preserves the
    // atomic "Position Turn" phase semantics in the sim (the command dispatcher wires heading,
    // altitude, and approach together so the aircraft turns onto the vector, descends, and
    // intercepts without any gap).
    //
    // 7110.65 5-6-2.a.1 gives the vector phraseology (TURN LEFT/RIGHT HEADING (degrees), FLY HEADING
    // (degrees)) and 5-9-4 the approach clearance that follows it:
    //   TURN LEFT/RIGHT HEADING (degrees), MAINTAIN (altitude) UNTIL ESTABLISHED...,
    //   CLEARED (type) APPROACH RUNWAY (number).
    // A spoken turn direction is carried into the canonical (PTAC L270 ...); "fly heading" carries none.
    //
    // These rules must come BEFORE the individual TL/FH/DM/CAPP rules in <see cref="Build"/> so
    // the longer PTAC match wins when the full phrase is spoken. (Longest-match selection inside
    // <see cref="PhraseologyMapper"/> handles the actual precedence — file order is for clarity.)

    private static PhraseologyRule[] PtacRules() =>
        [
            // ILS, descend intercept (typical — above glideslope capture alt)
            new(
                ["turn", "left", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC L{hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["turn", "right", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC R{hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["fly", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC {hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            // ILS, climb intercept (below glideslope capture alt — less common but valid)
            new(
                ["turn", "left", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC L{hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["turn", "right", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC R{hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["fly", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "ils", "runway?", "{rwy}", "approach"],
                "PTAC {hdg} {alt} ILS{rwy}",
                PositionTurnAltitudeClearance
            ),
            // RNAV, descend intercept
            new(
                ["turn", "left", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC L{hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["turn", "right", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC R{hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["fly", "heading", "{hdg}", "descend", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC {hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
            // RNAV, climb intercept
            new(
                ["turn", "left", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC L{hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["turn", "right", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC R{hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
            new(
                ["fly", "heading", "{hdg}", "climb", "and?", "maintain", "{alt}", "cleared", "rnav", "runway?", "{rwy}", "approach"],
                "PTAC {hdg} {alt} RNAV{rwy}",
                PositionTurnAltitudeClearance
            ),
        ];

    // --- Pattern (CommandRegistry.PatternCommands) ---

    private static PhraseologyRule[] PatternRules() =>
        [
            // Pattern entry. FAA 7110.65 3-10-4: "ENTER (left/right) BASE FOR RUNWAY (number)" is
            // the standard suffix form, and pilot readbacks echo it suffix-first ("entering left
            // downwind, runway 28R"). The runway-prefix variant ("Runway 28R, enter left
            // downwind") is common informal controller phrasing and accepted for STT, but the
            // suffix form must stay first so the pilot AI's verbalizer picks it on capture-count
            // ties (PhraseologyVerbalizer.PickPreferredRule).
            new(["enter", "left", "downwind", "runway", "{rwy}"], "ELD {rwy}", EnterLeftDownwind),
            new(["enter", "right", "downwind", "runway", "{rwy}"], "ERD {rwy}", EnterRightDownwind),
            new(["runway", "{rwy}", "enter", "left", "downwind"], "ELD {rwy}", EnterLeftDownwind),
            new(["runway", "{rwy}", "enter", "right", "downwind"], "ERD {rwy}", EnterRightDownwind),
            new(["enter", "left", "downwind"], "ELD", EnterLeftDownwind),
            new(["enter", "right", "downwind"], "ERD", EnterRightDownwind),
            new(["enter", "left", "base", "runway", "{rwy}"], "ELB {rwy}", EnterLeftBase),
            new(["enter", "right", "base", "runway", "{rwy}"], "ERB {rwy}", EnterRightBase),
            new(["runway", "{rwy}", "enter", "left", "base"], "ELB {rwy}", EnterLeftBase),
            new(["runway", "{rwy}", "enter", "right", "base"], "ERB {rwy}", EnterRightBase),
            new(["enter", "left", "base"], "ELB", EnterLeftBase),
            new(["enter", "right", "base"], "ERB", EnterRightBase),
            new(["enter", "left", "crosswind", "runway", "{rwy}"], "ELC {rwy}", EnterLeftCrosswind),
            new(["enter", "right", "crosswind", "runway", "{rwy}"], "ERC {rwy}", EnterRightCrosswind),
            new(["runway", "{rwy}", "enter", "left", "crosswind"], "ELC {rwy}", EnterLeftCrosswind),
            new(["runway", "{rwy}", "enter", "right", "crosswind"], "ERC {rwy}", EnterRightCrosswind),
            new(["enter", "left", "crosswind"], "ELC", EnterLeftCrosswind),
            new(["enter", "right", "crosswind"], "ERC", EnterRightCrosswind),
            // Enter final / make straight-in (7110.65 §3-10-1.a "MAKE STRAIGHT-IN"; the runway per
            // §3-10-1.b). The "enter final" and "…approach" forms are SttOnly: accepted when
            // spoken, never verbalized. The runway is captured into the EF canonical so the entry
            // phase knows which final.
            new(["enter", "final"], "EF", EnterFinal, SttOnly: true),
            new(["make", "straight", "in", "approach", "runway", "{rwy}"], "EF {rwy}", EnterFinal, SttOnly: true),
            new(["make", "straight", "in", "runway", "{rwy}"], "EF {rwy}", EnterFinal),
            new(["enter", "straight", "in", "runway", "{rwy}"], "EF {rwy}", EnterFinal),
            new(["runway", "{rwy}", "make", "straight", "in", "approach"], "EF {rwy}", EnterFinal, SttOnly: true),
            new(["runway", "{rwy}", "make", "straight", "in"], "EF {rwy}", EnterFinal),
            new(["runway", "{rwy}", "enter", "straight", "in"], "EF {rwy}", EnterFinal),
            new(["make", "straight", "in", "approach"], "EF", EnterFinal, SttOnly: true),
            new(["make", "straight", "in"], "EF", EnterFinal),
            new(["enter", "straight", "in"], "EF", EnterFinal),
            new(["make", "left", "traffic", "runway", "{rwy}"], "MLT {rwy}", MakeLeftTraffic),
            new(["make", "right", "traffic", "runway", "{rwy}"], "MRT {rwy}", MakeRightTraffic),
            new(["runway", "{rwy}", "make", "left", "traffic"], "MLT {rwy}", MakeLeftTraffic),
            new(["runway", "{rwy}", "make", "right", "traffic"], "MRT {rwy}", MakeRightTraffic),
            new(["make", "left", "traffic"], "MLT", MakeLeftTraffic),
            new(["make", "right", "traffic"], "MRT", MakeRightTraffic),
            // Pattern-entry APPROVED shorthand (FAA 7110.65 §3-10-1). Controllers respond to a
            // pilot's pattern-entry request with the bare-direction approval form. Marked
            // SttOnly so the pilot AI's verbalizer doesn't pick "approved" over the canonical
            // "make right traffic" / "enter straight-in" forms above.
            new(["straight", "in", "approved"], "EF", EnterFinal, SttOnly: true),
            new(["left", "traffic", "approved"], "MLT", MakeLeftTraffic, SttOnly: true),
            new(["right", "traffic", "approved"], "MRT", MakeRightTraffic, SttOnly: true),
            new(["turn", "crosswind"], "TC", TurnCrosswind),
            new(["turn", "downwind"], "TD", TurnDownwind),
            new(["turn", "base"], "TB", TurnBase),
            new(["turn", "final"], "EF", EnterFinal),
            new(["extend", "upwind"], "EXT", ExtendPattern),
            new(["extend", "crosswind"], "EXT", ExtendPattern),
            new(["extend", "downwind"], "EXT", ExtendPattern),
            new(["make", "short", "approach"], "SA", MakeShortApproach),
            new(["short", "approach"], "SA", MakeShortApproach),
            new(["make", "normal", "approach"], "MNA", MakeNormalApproach),
            new(["make", "left", "three", "sixty"], "L360", MakeLeft360),
            new(["make", "right", "three", "sixty"], "R360", MakeRight360),
            new(["left", "three", "sixty"], "L360", MakeLeft360),
            new(["right", "three", "sixty"], "R360", MakeRight360),
            new(["make", "left", "two", "seventy"], "L270", MakeLeft270),
            new(["make", "right", "two", "seventy"], "R270", MakeRight270),
            new(["cancel", "the?", "two", "seventy"], "NO270", Cancel270),
            // Digit twins of the spoken 360/270 forms above: number normalization turns "three sixty" into 360 before
            // matching, so the word rows above only feed the STT vocabulary (WhisperBiasingPrompt, NatoNearMissResolver,
            // LocalLlmCommandMapper). The pilot's 360/270 readback is rendered by PhraseologyVerbalizer.RenderDirectClause.
            new(["make", "a?", "left", "360"], "L360", MakeLeft360, SttOnly: true),
            new(["make", "a?", "right", "360"], "R360", MakeRight360, SttOnly: true),
            new(["left", "360"], "L360", MakeLeft360, SttOnly: true),
            new(["right", "360"], "R360", MakeRight360, SttOnly: true),
            new(["make", "a?", "left", "270"], "L270", MakeLeft270, SttOnly: true),
            new(["make", "a?", "right", "270"], "R270", MakeRight270, SttOnly: true),
            new(["cancel", "the?", "270"], "NO270", Cancel270, SttOnly: true),
            new(["circle", "the?", "airport"], "CIRCLE", CircleAirport),
        ];

    // --- Hold (CommandRegistry.HoldCommands) ---

    private static PhraseologyRule[] HoldRules() =>
        [
            new(["hold", "present", "position", "left", "turns"], "HPPL", HoldPresentPosition360Left),
            new(["hold", "present", "position", "right", "turns"], "HPPR", HoldPresentPosition360Right),
            new(["hold", "present", "position"], "HPP", HoldPresentPositionHover),
            new(["hold", "at", "{fix}", "left", "turns"], "HFIXL {fix}", HoldAtFixLeft),
            new(["hold", "at", "{fix}", "right", "turns"], "HFIXR {fix}", HoldAtFixRight),
            new(["hold", "at", "{fix}"], "HFIX {fix}", HoldAtFixHover),
        ];

    // --- Helicopter (CommandRegistry.HelicopterCommands) ---

    private static PhraseologyRule[] HelicopterRules() =>
        [
            new(["cleared", "for", "air", "taxi"], "ATXI", AirTaxi),
            new(["cleared", "air", "taxi"], "ATXI", AirTaxi),
            // An air taxi to a runway ends holding short of it, so the readback names the runway (and, for the
            // located form, the taxiway the bar is on — the AT locative ground phraseology uses for an
            // intersection). 7110.65 3-11-1.c; AIM 4-3-18.a.5/6, 4-4-7.b.4.
            new(["air", "taxi", "to", "runway", "{rwy}", "at", "{taxiway}"], "ATXI {rwy}@{taxiway}", AirTaxi),
            new(["air", "taxi", "to", "runway", "{rwy}", "at", "taxiway", "{taxiway}"], "ATXI {rwy}@{taxiway}", AirTaxi, SttOnly: true),
            new(["air", "taxi", "to", "runway", "{rwy}", "on", "{taxiway}"], "ATXI {rwy}@{taxiway}", AirTaxi, SttOnly: true),
            new(["air", "taxi", "to", "runway", "{rwy}"], "ATXI {rwy}", AirTaxi),
            // A helipad, gate or spot destination takes the TAXI markers — a bare ATXI token is a runway — so the
            // spoken noun picks the marker: "parking", "gate", "stand" and "helipad" are @, "spot" is $. A name
            // spoken with no noun is a helipad or gate, the destination the rule has always named.
            .. AirTaxiStandRules(),
            new(["air", "taxi", "to", "spot", "{spot...}"], "ATXI ${spot}", AirTaxi, SttOnly: true),
            new(["air", "taxi", "to", "{helipad}"], "ATXI @{helipad}", AirTaxi),
            new(["cleared", "takeoff", "present", "position"], "CTOPP", ClearedTakeoffPresent),
            new(["cleared", "for", "takeoff", "present", "position"], "CTOPP", ClearedTakeoffPresent),
        ];

    // --- Transponder (CommandRegistry.TransponderCommands) ---

    private static PhraseologyRule[] TransponderRules() =>
        [
            new(["squawk", "{code}"], "SQ {code}", Squawk),
            new(["squawk", "vfr"], "SQVFR", SquawkVfr),
            new(["squawk", "normal"], "SQNORM", SquawkNormal),
            new(["squawk", "standby"], "SQSBY", SquawkStandby),
            new(["squawk", "ident"], "IDENT", Ident),
            new(["ident"], "IDENT", Ident),
        ];

    // --- Ground (CommandRegistry.GroundCommands) ---
    //
    // Ground rules accept what INSTRUCTORS / RPOs typing or speaking as PILOTS would say — not
    // strict 7110.65 controller phraseology. See project memory `project_stt_pilot_framing.md`:
    // the speech pipeline's users are role-playing pilots, so pilot colloquialisms like
    // "taxi to runway 28R via bravo charlie" or "hold short of 28R" (no "runway") are accepted
    // even though a controller wouldn't speak them that way.
    //
    // Taxi and pushback rules rely on two upstream normalization steps in PhraseologyMapper:
    //   1. NatoLetterNormalizer.Collapse — turns "bravo charlie" into single tokens "B" and "C",
    //      with multi-letter taxiway disambiguation driven by MapContext.TaxiwayNames. After
    //      collapse, plain {taxiway} / {path...} captures work unchanged.
    //   2. AtcNumberParser.TryResolveCardinalLetter (via CardinalCaptureNames post-pass in
    //      TryMatchRule) — turns {cardinal} captures like "north" into "N".
    //
    // Accepted taxi phraseology (pilot-side):
    //   - "Taxi to runway 28R" — runway only, no route (an aircraft already at its runway; also the
    //     TAXIAUTO readback)
    //   - "Taxi to parking bravo one two" / "Taxi via alpha bravo to spot seven alpha" / "Taxi to
    //     gate cargo one via alpha" — parking or spot destination, with or without a route
    //   - "Taxi via delta hotel" — path only
    //   - "Runway 28R, taxi via bravo charlie" — canonical departure clearance readback
    //   - "Taxi to runway 28R via bravo charlie" — pilot colloquialism; not 7110.65 controller
    //     form but commonly spoken by pilots
    //   - "Taxi via bravo charlie hold short of [runway] 28R" — path + hold-short
    //   - "Taxi via bravo charlie cross runway 28R [hold short of 25L]" — cross, optionally
    //     combined with a hold-short at the next runway
    //
    // Alphanumeric taxiway names ("B6", "A13") are deferred — "bravo six" normalization collides
    // with AtcNumberParser's digit pass. Those transcripts fall through to the LLM fallback.

    /// <summary>
    /// Spoken nouns that introduce a parking / spot destination name in a taxi clearance. Shared with
    /// <see cref="PhraseologyMapper"/>, which treats the tokens after one of these as the position's
    /// name when deciding whether a trailing telephony-shaped run is a callsign.
    /// </summary>
    public static readonly IReadOnlySet<string> DestinationNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "parking",
        "spot",
        "gate",
        "stand",
        "helipad",
    };

    /// <summary>
    /// STT-only twins of the "parking" rules for the synonyms crews actually say — "gate" (AIM 5-2-1),
    /// "stand", and "helipad" (7110.65 §3-11-1.c) — all mapping to the <c>@</c> destination.
    /// </summary>
    private static IEnumerable<PhraseologyRule> ParkingSynonymRules()
    {
        foreach (string? noun in new[] { "gate", "stand", "helipad" })
        {
            yield return new(["taxi", "to?", noun, "{parking...}"], "TAXI @{parking}", Taxi, SttOnly: true);
            yield return new(["taxi", "to?", noun, "{parking...}", "via", "{path...}"], "TAXI {path} @{parking}", Taxi, SttOnly: true);
            yield return new(["taxi", "via", "{path...}", "to", noun, "{parking...}"], "TAXI {path} @{parking}", Taxi, SttOnly: true);
        }
    }

    /// <summary>
    /// STT-only air-taxi rules for a named stand — "air taxi to helipad hotel one", "air taxi to gate delta one" —
    /// each mapping to the <c>@</c> destination, the same nouns the TAXI parking rules take.
    /// </summary>
    private static IEnumerable<PhraseologyRule> AirTaxiStandRules()
    {
        foreach (string? noun in new[] { "parking", "gate", "stand", "helipad" })
        {
            yield return new(["air", "taxi", "to", noun, "{parking...}"], "ATXI @{parking}", AirTaxi, SttOnly: true);
        }
    }

    /// <summary>
    /// STT-only parking / spot destination rules that also carry a runway crossing and / or hold-short
    /// ("taxi via alpha to parking bravo one two, cross runway two eight left, hold short of runway two
    /// eight right"), in every destination order. Without them the mapper would drop the taxi clause and
    /// keep only the crossing. The pilot AI direct-renders these shapes, so no TTS twin is needed.
    /// </summary>
    private static IEnumerable<PhraseologyRule> ParkingRunwayClauseRules()
    {
        (string Noun, string Capture, string Sigil)[] destinations = [("parking", "parking", "@"), ("spot", "spot", "$")];
        (string[] Pattern, string Template)[] runwayClauses =
        [
            (
                ["cross", "runway", "{crossrwy}", "hold", "short", "of?", "runway?", "{holdshort}", "at", "{hson}"],
                " CROSS {crossrwy} HS {holdshort}@{hson}"
            ),
            (["cross", "runway", "{crossrwy}", "hold", "short", "of?", "runway?", "{holdshort}"], " CROSS {crossrwy} HS {holdshort}"),
            (["cross", "runway", "{crossrwy}"], " CROSS {crossrwy}"),
            (["hold", "short", "of?", "runway?", "{holdshort}", "at", "{hson}"], " HS {holdshort}@{hson}"),
            (["hold", "short", "of?", "runway?", "{holdshort}"], " HS {holdshort}"),
        ];

        foreach ((string? noun, string? capture, string? sigil) in destinations)
        {
            string name = "{" + capture + "...}";
            string destination = sigil + "{" + capture + "}";
            (string[] Pattern, string Template)[] orders =
            [
                (["taxi", "to?", noun, name], "TAXI " + destination),
                (["taxi", "to?", noun, name, "via", "{path...}"], "TAXI {path} " + destination),
                (["taxi", "via", "{path...}", "to", noun, name], "TAXI {path} " + destination),
            ];

            foreach ((string[]? orderPattern, string? orderTemplate) in orders)
            {
                foreach ((string[]? clausePattern, string? clauseTemplate) in runwayClauses)
                {
                    yield return new([.. orderPattern, .. clausePattern], orderTemplate + clauseTemplate, Taxi, SttOnly: true);
                }
            }
        }
    }

    private static PhraseologyRule[] GroundRules() =>
        [
            // Taxi — runway-only, path-only and path-with-runway forms. The runway-only form is the
            // readback for a bare "TAXI 1L" issued to an aircraft already at its runway (and for
            // TAXIAUTO); the via forms below carry more captures and win whenever a route is spoken.
            // The busy variant row keeps the AIM 4-3-18.a.9 mandatory readback (the runway assignment) and the word "taxi".
            new(
                ["taxi", "to?", "runway", "{rwy}"],
                "TAXI {rwy}",
                Taxi,
                PilotVariants: PilotVariantSet.BusyOnly(new PilotVariant("taxi runway {rwy}", PilotVariantTags.None))
            ),
            // Parking / spot destinations — 7110.65 §3-7-2.a "TAXI TO (location)", the pilot naming
            // the position. The name is spoken as words and characters ("cargo one", "bravo one
            // two", "four one dash one zero"), so it is a variadic capture that PhraseologyMapper
            // re-joins into the layout's name form. Both orders are accepted: "to (location) via
            // (route)" (AIM 4-3-18.d.3) and "via (route) to (location)" (§3-11-1.c). A variadic
            // must be followed by a required literal, so the "to"/"via" after it are mandatory.
            // The pilot AI always reads a parking destination back as "parking"; the airline
            // vocabulary ("gate", "stand") and "helipad" are STT-only synonyms for the @ form.
            new(["taxi", "to?", "parking", "{parking...}"], "TAXI @{parking}", Taxi),
            new(["taxi", "to?", "spot", "{spot...}"], "TAXI ${spot}", Taxi),
            new(["taxi", "to?", "parking", "{parking...}", "via", "{path...}"], "TAXI {path} @{parking}", Taxi),
            new(["taxi", "to?", "spot", "{spot...}", "via", "{path...}"], "TAXI {path} ${spot}", Taxi),
            new(["taxi", "via", "{path...}", "to", "parking", "{parking...}"], "TAXI {path} @{parking}", Taxi),
            new(["taxi", "via", "{path...}", "to", "spot", "{spot...}"], "TAXI {path} ${spot}", Taxi),
            .. ParkingSynonymRules(),
            .. ParkingRunwayClauseRules(),
            // A re-route: "amended / new / revised taxi instructions" then a route with no destination keeps the aircraft's
            // destination (RTAXI). STT-only: the pilot reads an RTAXI back as the full TAXI it ran.
            new(["amended", "taxi", "instructions", "taxi", "via", "{path...}"], "RTAXI {path}", ReRouteTaxi, SttOnly: true),
            new(["new", "taxi", "instructions", "taxi", "via", "{path...}"], "RTAXI {path}", ReRouteTaxi, SttOnly: true),
            new(["revised", "taxi", "instructions", "taxi", "via", "{path...}"], "RTAXI {path}", ReRouteTaxi, SttOnly: true),
            new(["taxi", "via", "{path...}"], "TAXI {path}", Taxi),
            new(["taxi", "to?", "runway", "{rwy}", "via", "{path...}"], "TAXI {path} {rwy}", Taxi),
            new(["runway", "{rwy}", "taxi", "via", "{path...}"], "TAXI {path} {rwy}", Taxi),
            // §3-7 lists "TAXI / CONTINUE TAXIING / PROCEED VIA (route)" as three synonyms. STT
            // alternates marked SttOnly so the pilot AI keeps reading them back as "taxi via".
            new(["continue", "taxiing", "via", "{path...}"], "TAXI {path}", Taxi, SttOnly: true),
            new(["proceed", "via", "{path...}"], "TAXI {path}", Taxi, SttOnly: true),
            // Taxi with hold-short instruction. "runway" is optional because pilots often drop it
            // when the runway designator is already unambiguous ("hold short of 28R"). Each form
            // has a LOCATED twin (issue #358) declared first — "… hold short of charlie at
            // juliett" → HS C@J — so the "at {hson}" tail is consumed instead of being swallowed
            // into the {path...} variadic (which produced a malformed canonical).
            // Spot twin (issue #394): "… hold short of spot one seven" → HS $17. Declared before the
            // generic form so "spot" is consumed as the keyword, not captured as the target.
            new(["taxi", "via", "{path...}", "hold", "short", "of?", "spot", "{spot}"], "TAXI {path} HS ${spot}", Taxi),
            new(
                ["taxi", "via", "{path...}", "hold", "short", "of?", "runway?", "{holdshort}", "at", "{hson}"],
                "TAXI {path} HS {holdshort}@{hson}",
                Taxi
            ),
            new(["taxi", "via", "{path...}", "hold", "short", "of?", "runway?", "{holdshort}"], "TAXI {path} HS {holdshort}", Taxi),
            // Leading-runway + hold-short: "runway 30, taxi via B C, hold short of runway 28R".
            // Mirrors the hold-short rule above, with the destination runway stated first.
            new(["runway", "{rwy}", "taxi", "via", "{path...}", "hold", "short", "of?", "spot", "{spot}"], "TAXI {path} {rwy} HS ${spot}", Taxi),
            new(
                ["runway", "{rwy}", "taxi", "via", "{path...}", "hold", "short", "of?", "runway?", "{holdshort}", "at", "{hson}"],
                "TAXI {path} {rwy} HS {holdshort}@{hson}",
                Taxi
            ),
            new(
                ["runway", "{rwy}", "taxi", "via", "{path...}", "hold", "short", "of?", "runway?", "{holdshort}"],
                "TAXI {path} {rwy} HS {holdshort}",
                Taxi
            ),
            // Taxi with explicit runway cross.
            new(["taxi", "via", "{path...}", "cross", "runway", "{crossrwy}"], "TAXI {path} CROSS {crossrwy}", Taxi),
            // Leading-runway + cross: "runway 30, taxi via B C, cross runway 25L".
            new(["runway", "{rwy}", "taxi", "via", "{path...}", "cross", "runway", "{crossrwy}"], "TAXI {path} {rwy} CROSS {crossrwy}", Taxi),
            // Taxi with cross-then-hold-short (dual runway clearance, 7110.65 §3-7-2.b).
            // Example: "taxi via charlie cross runway 27L hold short of runway 27R".
            // Located twins first, as above.
            new(
                ["taxi", "via", "{path...}", "cross", "runway", "{crossrwy}", "hold", "short", "of?", "runway?", "{holdshort}", "at", "{hson}"],
                "TAXI {path} CROSS {crossrwy} HS {holdshort}@{hson}",
                Taxi
            ),
            new(
                ["taxi", "via", "{path...}", "cross", "runway", "{crossrwy}", "hold", "short", "of?", "runway?", "{holdshort}"],
                "TAXI {path} CROSS {crossrwy} HS {holdshort}",
                Taxi
            ),
            // Leading-runway + cross + hold-short: full dual-runway clearance with stated destination.
            new(
                [
                    "runway",
                    "{rwy}",
                    "taxi",
                    "via",
                    "{path...}",
                    "cross",
                    "runway",
                    "{crossrwy}",
                    "hold",
                    "short",
                    "of?",
                    "runway?",
                    "{holdshort}",
                    "at",
                    "{hson}",
                ],
                "TAXI {path} {rwy} CROSS {crossrwy} HS {holdshort}@{hson}",
                Taxi
            ),
            new(
                ["runway", "{rwy}", "taxi", "via", "{path...}", "cross", "runway", "{crossrwy}", "hold", "short", "of?", "runway?", "{holdshort}"],
                "TAXI {path} {rwy} CROSS {crossrwy} HS {holdshort}",
                Taxi
            ),
            // Pushback — 7110.65 and AIM don't standardize pushback phraseology (it's ramp/gate
            // control, not ATC). The forms below match real-world ramp-operator convention
            // across US carriers: "push approved, face south", "pushback onto T facing U",
            // "push and start, nose east", etc. The rules accept both "pushback" and "push back"
            // spellings; "approved" is optional in the facing variants since rampers commonly
            // drop it ("push facing east").
            new(["pushback", "approved"], "PUSH", Pushback),
            new(["push", "back", "approved"], "PUSH", Pushback),
            new(["pushback", "onto", "{taxiway}", "approved"], "PUSH {taxiway}", Pushback),
            new(["push", "back", "onto", "{taxiway}", "approved"], "PUSH {taxiway}", Pushback),
            // Whisper writes "onto" as two words. SttOnly twin of the plain onto-rule; the facing /
            // face / tail variants keep their single-word "onto" spelling.
            new(["pushback", "on", "to", "{taxiway}", "approved"], "PUSH {taxiway}", Pushback, SttOnly: true),
            new(["push", "back", "on", "to", "{taxiway}", "approved"], "PUSH {taxiway}", Pushback, SttOnly: true),
            new(["pushback", "onto", "{taxiway}", "facing", "taxiway", "{facing}", "approved?"], "PUSH {taxiway} {facing}", Pushback),
            new(["push", "back", "onto", "{taxiway}", "facing", "taxiway", "{facing}", "approved?"], "PUSH {taxiway} {facing}", Pushback),
            // FACE synonyms: "facing" / "face" both map to PUSH FACE {cardinal}.
            new(["pushback", "onto", "{taxiway}", "facing", "{cardinal}", "approved?"], "PUSH {taxiway} FACE {cardinal}", Pushback),
            new(["pushback", "onto", "{taxiway}", "face", "{cardinal}", "approved?"], "PUSH {taxiway} FACE {cardinal}", Pushback),
            new(["pushback", "approved", "facing", "{cardinal}"], "PUSH FACE {cardinal}", Pushback),
            new(["pushback", "approved", "face", "{cardinal}"], "PUSH FACE {cardinal}", Pushback),
            new(["pushback", "facing", "{cardinal}"], "PUSH FACE {cardinal}", Pushback),
            new(["pushback", "face", "{cardinal}"], "PUSH FACE {cardinal}", Pushback),
            // TAIL: "tail east" = tail toward east; canonical form is PUSH TAIL {cardinal}.
            new(["pushback", "onto", "{taxiway}", "tail", "{cardinal}", "approved?"], "PUSH {taxiway} TAIL {cardinal}", Pushback),
            new(["pushback", "approved", "tail", "{cardinal}"], "PUSH TAIL {cardinal}", Pushback),
            new(["pushback", "tail", "{cardinal}"], "PUSH TAIL {cardinal}", Pushback),
            new(["hold", "position"], "HOLD", HoldPosition),
            // §3-7 "HOLD FOR (reason)" — wake turbulence, traffic, etc. The reason is captured
            // into a variadic so the rule consumes the entire utterance; the canonical drops it
            // because the sim's HoldPosition doesn't carry a reason argument.
            new(["hold", "for", "{reason...}"], "HOLD", HoldPosition, SttOnly: true),
            new(["resume", "taxi"], "RES", Resume),
            new(["continue", "taxi"], "RES", Resume),
            new(["cross", "runway", "{rwy}"], "CROSS {rwy}", CrossRunway),
            // §3-7 "ACROSS RUNWAY (number)" — alternate to "CROSS RUNWAY". SttOnly so the pilot AI
            // keeps reading back as "cross runway".
            new(["across", "runway", "{rwy}"], "CROSS {rwy}", CrossRunway, SttOnly: true),
            // Located hold-short (issue #358): "hold short of charlie at juliett" → HS C@J — the
            // §3-7-2.a "at (runway/taxiway)" locative picks WHICH crossing binds when the route
            // meets the target more than once. Declared before the bare forms so the located
            // utterance is consumed whole instead of the location being silently dropped. "at
            // taxiway juliett" and the colloquial "on juliett" are SttOnly aliases so the pilot AI
            // reads back the codified bare-"at" form.
            // Spot hold-short (issue #394): "hold short of spot one seven" → HS $17. Declared before
            // the bare taxiway form so "spot" is the keyword, not a captured taxiway name.
            new(["hold", "short", "of?", "spot", "{spot}"], "HS ${spot}", HoldShort),
            new(["hold", "short", "of?", "runway", "{rwy}", "at", "{hson}"], "HS {rwy}@{hson}", HoldShort),
            new(["hold", "short", "of?", "{taxiway}", "at", "{hson}"], "HS {taxiway}@{hson}", HoldShort),
            new(["hold", "short", "of?", "runway", "{rwy}", "at", "taxiway", "{hson}"], "HS {rwy}@{hson}", HoldShort, SttOnly: true),
            new(["hold", "short", "of?", "{taxiway}", "at", "taxiway", "{hson}"], "HS {taxiway}@{hson}", HoldShort, SttOnly: true),
            new(["hold", "short", "of?", "runway", "{rwy}", "on", "{hson}"], "HS {rwy}@{hson}", HoldShort, SttOnly: true),
            new(["hold", "short", "of?", "{taxiway}", "on", "{hson}"], "HS {taxiway}@{hson}", HoldShort, SttOnly: true),
            new(["hold", "short", "of?", "runway", "{rwy}"], "HS {rwy}", HoldShort),
            new(["hold", "short", "of?", "{taxiway}"], "HS {taxiway}", HoldShort),
            new(["follow", "the?", "{callsign}", "on", "ground"], "FOLLOWG {callsign}", FollowGround),
            // §3-7-2.a "BEHIND (traffic)" — a taxi element separate from FOLLOW: yield to the traffic
            // and trail it on your own route, which is GIVEWAY (COMMANDS.md lists BEHIND as its alias).
            // SttOnly: the readback is built in PilotResponder ("behind the traffic"); this rule only maps the spoken form to GIVEWAY.
            new(["behind", "{callsign}"], "GIVEWAY {callsign}", GiveWay, SttOnly: true),
            new(["give", "way", "to", "{callsign}"], "GIVEWAY {callsign}", GiveWay),
            new(["exit", "left"], "EL", ExitLeft),
            new(["exit", "right"], "ER", ExitRight),
            // Exit instruction with the taxiway named. The readback mirrors the instruction —
            // "exit left W3", "exit right W3", "exit W3" — so no filler word is carried.
            new(["exit", "left", "{taxiway}"], "EL {taxiway}", ExitLeft),
            new(["exit", "right", "{taxiway}"], "ER {taxiway}", ExitRight),
            new(["exit", "{taxiway}"], "EXIT {taxiway}", ExitTaxiway),
            // Speech-input only ("exit left when able at charlie" → EL C, "exit if able on delta" →
            // EXIT D). The optional slots exist to accept the spoken form and must never be spoken
            // back — the pilot reads back through the clean rules above:
            //   when?/if?/able? — informal pilot/controller "if able" or "when able" condition
            //   at?/on?/to? — connector words ("at charlie", "on delta", "to alpha")
            // Trailing "when able" / "if able" AFTER the taxiway silently skips via the no-match
            // advance, so we don't need to enumerate them in the rule pattern. {taxiway} capture
            // is sanity-checked + validated against MapContext.TaxiwayNames in PhraseologyMapper.
            new(["exit", "left", "when?", "if?", "able?", "at?", "on?", "to?", "{taxiway}"], "EL {taxiway}", ExitLeft, SttOnly: true),
            new(["exit", "right", "when?", "if?", "able?", "at?", "on?", "to?", "{taxiway}"], "ER {taxiway}", ExitRight, SttOnly: true),
            new(["exit", "when?", "if?", "able?", "at?", "on?", "to?", "{taxiway}"], "EXIT {taxiway}", ExitTaxiway, SttOnly: true),
            // FAA 7110.65 §3-10-9: "TURN LEFT/RIGHT (taxiway)" runway-exit instruction. SttOnly so
            // the pilot AI keeps reading these back as the mirrored "exit left W3" / "exit right W3"
            // form (the clean exit rules above), never as a "turn" instruction.
            // Same speech-input optional slots as the exit-form rules above.
            new(["turn", "left", "when?", "if?", "able?", "at?", "on?", "to?", "{taxiway}"], "EL {taxiway}", ExitLeft, SttOnly: true),
            new(["turn", "right", "when?", "if?", "able?", "at?", "on?", "to?", "{taxiway}"], "ER {taxiway}", ExitRight, SttOnly: true),
        ];

    // --- Broadcast requests (CommandRegistry.BroadcastCommands) ---

    private static PhraseologyRule[] BroadcastRules() =>
        [
            new(["say", "speed"], "SSPD", SaySpeed),
            new(["say", "your?", "speed"], "SSPD", SaySpeed),
            new(["say", "mach"], "SMACH", SayMach),
            new(["say", "altitude"], "SALT", SayAltitude),
            new(["say", "your?", "altitude"], "SALT", SayAltitude),
            // 7110.65 5-2-15.d "VERIFY ALTITUDE": answered the same way as SAY ALTITUDE. SttOnly, so the pilot's
            // readback keeps the "say altitude" form and no controller-side wording speaks this one.
            new(["verify", "your?", "altitude"], "SALT", SayAltitude, SttOnly: true),
            new(["say", "heading"], "SHDG", SayHeading),
            new(["say", "your?", "heading"], "SHDG", SayHeading),
            new(["say", "position"], "SPOS", SayPosition),
            new(["report", "position"], "SPOS", SayPosition),
            new(["say", "expected", "approach"], "SEAPP", SayExpectedApproach),
            // 7110.65 PCG "SAY AGAIN": "Used to request a repeat of the last transmission. Usually
            // specifies transmission or portion thereof not understood or received; e.g., 'Say
            // again all after ABRAM VOR.'" Partial repeats are unsupported, so the whole
            // transmission is repeated. AIM 3-2 has the unaddressed form, "Aircraft calling Dulles
            // approach control, standby": "aircraft calling" (FAA) and "station calling" (ICAO),
            // with an optional facility name, address the last caller even when another aircraft is
            // selected. A spoken callsign keeps the line addressed because the client puts it in
            // front of the command (MainViewModel.HandleSpeechServiceCommandReady), so
            // AsUnaddressedAnswer never sees a bare AGAIN. All SttOnly: the pilot answers with
            // PilotRepeat, and no readback speaks this controller-side wording.
            new(["say", "again"], "AGAIN", SayAgain, SttOnly: true),
            new(["say", "again", "your?", "callsign"], "AGAIN CS", SayAgain, SttOnly: true),
            new(["say", "again", "your?", "call", "sign"], "AGAIN CS", SayAgain, SttOnly: true),
            // "{rest...}" is the matcher's rest-of-line slot: everything after "all after/before"
            // belongs to the repeat request, never a second command.
            new(["say", "again", "all", "after", "{rest...}"], "AGAIN", SayAgain, SttOnly: true),
            new(["say", "again", "all", "before", "{rest...}"], "AGAIN", SayAgain, SttOnly: true),
            new(["aircraft", "calling", "say", "again"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            // "Blocked, say again" answers a garbled call: every blocked pilot calls again. A rule matches anywhere in the
            // transcript, so "blocked" alone is no rule ("runway two eight left is blocked"); "say again" must follow it.
            // "Aircraft calling (facility), you were blocked, say again" is already the "{facility...}" form below.
            new(["blocked", "say", "again"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "say", "again"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "say", "again", "your?", "callsign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "say", "again", "your?", "call", "sign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "say", "again", "your?", "callsign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "say", "again", "your?", "call", "sign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            // A facility name may sit between "calling" and "say again" ("Aircraft calling Dulles
            // approach control, say again"): "{facility...}" scans up to the required "say".
            new(["aircraft", "calling", "{facility...}", "say", "again"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "say", "again"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "say", "again", "your?", "callsign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "say", "again", "your?", "call", "sign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "say", "again", "your?", "callsign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "say", "again", "your?", "call", "sign"], "AGAINU CS", SayAgainUnaddressed, SttOnly: true),
            // The unaddressed forms swallow an "all after/before" tail the same way the addressed ones do:
            // the repeat request owns everything after it, so it is never dispatched as a second command.
            new(["aircraft", "calling", "say", "again", "all", "after", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "say", "again", "all", "before", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "say", "again", "all", "after", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "say", "again", "all", "before", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "say", "again", "all", "after", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["aircraft", "calling", "{facility...}", "say", "again", "all", "before", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "say", "again", "all", "after", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            new(["station", "calling", "{facility...}", "say", "again", "all", "before", "{rest...}"], "AGAINU", SayAgainUnaddressed, SttOnly: true),
            // 7110.65 §9-2-6.e. The pilot's answer is built by PilotSayBuilder rather than rendered
            // from this pattern, so these exist to recognise the controller's spoken form.
            new(["verify", "your?", "exit", "fix", "estimate", "and?", "requested?", "altitude?", "after?", "exit?"], "SAYEXIT", SayExitFixEstimate),
            new(["say", "exit", "fix", "estimate"], "SAYEXIT", SayExitFixEstimate, SttOnly: true),
            new(["report", "exit", "fix", "estimate"], "SAYEXIT", SayExitFixEstimate, SttOnly: true),
        ];

    // --- Clause-builder variant sets ---
    // The readbacks PilotResponder and PhraseologyVerbalizer build directly, not from a rule above: one set per shape, chosen
    // by the builder from the same flag that picks its words (VFR or not, at or above or at or below, climb or descent, on the
    // ground or leaving the runway). A shape the builder extends (a cross-fix restriction with a speed, a military route's
    // at-or-below altitude) has no set and is read back canonical in every band. The group form is busy only and only from
    // 10,000 to 17,999 ft (7110.65 2-4-17.b.1 NOTE), never at a flight level; quiet rows keep the verb, and courtesy rows
    // place the callsign before ", thanks".

    /// <summary>"maintain at or above {alt}": the qualifier is kept whole in every band, never "above" alone.</summary>
    public static BuilderVariantSet RestrictionAtOrAbove { get; } =
        new(
            "restriction at or above",
            ["maintain", "at", "or", "above", "{alt}"],
            ClimbMaintain,
            new PilotVariantSet(
                [new PilotVariant("maintaining at or above {alt}, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("at or above {alt}", PilotVariantTags.None),
                    new PilotVariant("at or above {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"maintain at or below {alt}": the qualifier is kept whole in every band, never "below" alone.</summary>
    public static BuilderVariantSet RestrictionAtOrBelow { get; } =
        new(
            "restriction at or below",
            ["maintain", "at", "or", "below", "{alt}"],
            ClimbMaintain,
            new PilotVariantSet(
                [new PilotVariant("maintaining at or below {alt}, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("at or below {alt}", PilotVariantTags.None),
                    new PilotVariant("at or below {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"maintain VFR at or above {alt}" for a VFR aircraft; "VFR" is kept in every band.</summary>
    public static BuilderVariantSet RestrictionVfrAtOrAbove { get; } =
        new(
            "restriction VFR at or above",
            ["maintain", "VFR", "at", "or", "above", "{alt}"],
            ClimbMaintain,
            new PilotVariantSet(
                [new PilotVariant("maintaining VFR at or above {alt}, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("VFR at or above {alt}", PilotVariantTags.None),
                    new PilotVariant("VFR at or above {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"maintain VFR at or below {alt}" for a VFR aircraft; "VFR" is kept in every band.</summary>
    public static BuilderVariantSet RestrictionVfrAtOrBelow { get; } =
        new(
            "restriction VFR at or below",
            ["maintain", "VFR", "at", "or", "below", "{alt}"],
            ClimbMaintain,
            new PilotVariantSet(
                [new PilotVariant("maintaining VFR at or below {alt}, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("VFR at or below {alt}", PilotVariantTags.None),
                    new PilotVariant("VFR at or below {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>
    /// "climb and maintain {alt}, expedite climb" (7110.65 2-1-5.b): the verb stays while the expedite
    /// clause is spoken.
    /// </summary>
    public static BuilderVariantSet ExpediteClimbToAltitude { get; } =
        new(
            "expedite climb with altitude",
            ["climb", "and", "maintain", "{alt},", "expedite", "climb"],
            Expedite,
            new PilotVariantSet(
                [new PilotVariant("climb and maintain {alt}, expedite climb, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("climbing {alt}, expediting", PilotVariantTags.None),
                    new PilotVariant("climbing {alt:group}, expediting", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"descend and maintain {alt}, expedite descent" (7110.65 2-1-5.b): the verb stays while the expedite clause is spoken.</summary>
    public static BuilderVariantSet ExpediteDescentToAltitude { get; } =
        new(
            "expedite descent with altitude",
            ["descend", "and", "maintain", "{alt},", "expedite", "descent"],
            Expedite,
            new PilotVariantSet(
                [new PilotVariant("descend and maintain {alt}, expedite descent, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("descending {alt}, expediting", PilotVariantTags.None),
                    new PilotVariant("descending {alt:group}, expediting", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>
    /// "expedite climb". No bare "wilco": the controller needs to hear "expedite" confirmed (7110.65
    /// 2-1-5.b, P/CG EXPEDITE).
    /// </summary>
    public static BuilderVariantSet ExpediteClimb { get; } =
        new(
            "expedite climb",
            ["expedite", "climb"],
            Expedite,
            new PilotVariantSet(
                [new PilotVariant("expediting climb", PilotVariantTags.None)],
                [new PilotVariant("expediting", PilotVariantTags.None)],
                [new PilotVariant("expediting", PilotVariantTags.None)]
            )
        );

    /// <summary>"expedite descent". No bare "wilco" (7110.65 2-1-5.b, P/CG EXPEDITE).</summary>
    public static BuilderVariantSet ExpediteDescent { get; } =
        new(
            "expedite descent",
            ["expedite", "descent"],
            Expedite,
            new PilotVariantSet(
                [new PilotVariant("expediting descent", PilotVariantTags.None)],
                [new PilotVariant("expediting", PilotVariantTags.None)],
                [new PilotVariant("expediting", PilotVariantTags.None)]
            )
        );

    /// <summary>"taxi without delay" (7110.65 3-7-2.j): no shorter form and no "wilco".</summary>
    public static BuilderVariantSet ExpediteTaxi { get; } =
        new(
            "expedite taxi",
            ["taxi", "without", "delay"],
            Expedite,
            new PilotVariantSet([new PilotVariant("taxiing without delay", PilotVariantTags.None)], [], [])
        );

    /// <summary>"exit without delay" (7110.65 3-7-2.j): no shorter form and no "wilco".</summary>
    public static BuilderVariantSet ExpediteExit { get; } =
        new(
            "expedite exit",
            ["exit", "without", "delay"],
            Expedite,
            new PilotVariantSet([new PilotVariant("exiting without delay", PilotVariantTags.None)], [], [])
        );

    /// <summary>"cross {fix} at {alt}" with no speed: "cross" is never dropped.</summary>
    public static BuilderVariantSet CrossFixAt { get; } =
        new(
            "cross fix at",
            ["cross", "{fix}", "at", "{alt}"],
            CrossFix,
            new PilotVariantSet(
                [new PilotVariant("we'll cross {fix} at {alt}", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("cross {fix} at {alt}", PilotVariantTags.None),
                    new PilotVariant("cross {fix} at {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"cross {fix} at or above {alt}" with no speed: "cross" and the qualifier are never dropped.</summary>
    public static BuilderVariantSet CrossFixAtOrAbove { get; } =
        new(
            "cross fix at or above",
            ["cross", "{fix}", "at", "or", "above", "{alt}"],
            CrossFix,
            new PilotVariantSet(
                [new PilotVariant("we'll cross {fix} at or above {alt}", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("cross {fix} at or above {alt}", PilotVariantTags.None),
                    new PilotVariant("cross {fix} at or above {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>"cross {fix} at or below {alt}" with no speed: "cross" and the qualifier are never dropped.</summary>
    public static BuilderVariantSet CrossFixAtOrBelow { get; } =
        new(
            "cross fix at or below",
            ["cross", "{fix}", "at", "or", "below", "{alt}"],
            CrossFix,
            new PilotVariantSet(
                [new PilotVariant("we'll cross {fix} at or below {alt}", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("cross {fix} at or below {alt}", PilotVariantTags.None),
                    new PilotVariant("cross {fix} at or below {alt:group}", PilotVariantTags.GroupFormRange),
                ]
            )
        );

    /// <summary>
    /// "cleared {app} runway {rwy} approach" (7110.65 4-8-1, AIM 4-4-7.b), also for CAPPF: a busy pilot drops "approach", then
    /// the word runway, never the approach type, its variant or the runway; no "alright" before a clearance.
    /// </summary>
    public static BuilderVariantSet ApproachClearance { get; } =
        new(
            "cleared approach",
            ["cleared", "{app}", "runway", "{rwy}", "approach"],
            ClearedApproach,
            new PilotVariantSet(
                [new PilotVariant("cleared {app} runway {rwy} approach, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>"cleared approach", an approach clearance whose id names no approach type: only a quiet courtesy, never shorter.</summary>
    public static BuilderVariantSet ApproachClearanceNamingNoType { get; } =
        new(
            "cleared approach naming no type",
            ["cleared", "approach"],
            ClearedApproach,
            new PilotVariantSet([new PilotVariant("cleared approach, {cs}, thanks", PilotVariantTags.None)], [], [])
        );

    /// <summary>"cleared straight in {app} runway {rwy} approach" (7110.65 4-8-1.e): "straight in" is never dropped.</summary>
    public static BuilderVariantSet StraightInApproachClearance { get; } =
        new(
            "cleared straight in approach",
            ["cleared", "straight", "in", "{app}", "runway", "{rwy}", "approach"],
            ClearedApproachStraightIn,
            PilotVariantSet.BusyOnly(
                new PilotVariant("cleared straight in {app} runway {rwy}", PilotVariantTags.None),
                new PilotVariant("cleared straight in {app} {rwy}", PilotVariantTags.None)
            )
        );

    /// <summary>"join the {app} runway {rwy} approach", also for JAPPF: a join is not the approach clearance, so the word runway stays.</summary>
    public static BuilderVariantSet ApproachJoin { get; } =
        new(
            "join approach",
            ["join", "the", "{app}", "runway", "{rwy}", "approach"],
            JoinApproach,
            PilotVariantSet.BusyOnly(new PilotVariant("join the {app} runway {rwy}", PilotVariantTags.None))
        );

    /// <summary>"join the straight in {app} runway {rwy} approach": "join" and "straight in" are never dropped.</summary>
    public static BuilderVariantSet StraightInApproachJoin { get; } =
        new(
            "join straight in approach",
            ["join", "the", "straight", "in", "{app}", "runway", "{rwy}", "approach"],
            JoinApproachStraightIn,
            PilotVariantSet.BusyOnly(new PilotVariant("join the straight in {app} runway {rwy}", PilotVariantTags.None))
        );

    /// <summary>"expect {app} runway {rwy} approach", an expected instrument approach (7110.65 4-7-10.a.1): the runway always stays.</summary>
    public static BuilderVariantSet ExpectedApproach { get; } =
        new(
            "expect approach",
            ["expect", "{app}", "runway", "{rwy}", "approach"],
            ExpectApproach,
            new PilotVariantSet(
                [new PilotVariant("we'll expect the {app} runway {rwy}", PilotVariantTags.None)],
                [new PilotVariant("expect the {app} runway {rwy}", PilotVariantTags.None)],
                [new PilotVariant("expect {app} runway {rwy}", PilotVariantTags.None)]
            )
        );

    /// <summary>
    /// "cleared visual approach runway {rwy}" (7110.65 7-4-3), then the pattern side, the traffic to follow and the "at or above"
    /// altitude as comma-led captures: a busy pilot drops "approach", then the word runway, never "visual", the side, the follow
    /// or the altitude.
    /// </summary>
    public static BuilderVariantSet VisualApproachClearance { get; } =
        new(
            "cleared visual approach",
            ["cleared", "visual", "approach", "runway", "{rwy}", "{side}", "{follow}", "{floor}"],
            ClearedVisualApproach,
            new PilotVariantSet(
                [new PilotVariant("cleared visual approach runway {rwy} {side} {follow} {floor}, {cs}, thanks", PilotVariantTags.None)],
                [],
                [
                    new PilotVariant("cleared visual runway {rwy} {side} {follow} {floor}", PilotVariantTags.None),
                    new PilotVariant("cleared visual {rwy} {side} {follow} {floor}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "cleared visual approach to {apt}, landing runway {rwy}" (7110.65 7-4-3), the runway the pilot's own pick: a busy pilot
    /// drops only "approach", never "landing runway", the side or the "at or above" altitude.
    /// </summary>
    public static BuilderVariantSet AirportVisualApproachClearance { get; } =
        new(
            "cleared visual approach to airport",
            ["cleared", "visual", "approach", "to", "{apt},", "landing", "runway", "{rwy}", "{side}", "{floor}"],
            ClearedVisualApproach,
            PilotVariantSet.BusyOnly(new PilotVariant("cleared visual to {apt}, landing runway {rwy} {side} {floor}", PilotVariantTags.None))
        );

    /// <summary>
    /// "on course, direct {fix}", proceed on course rejoining the filed route at {fix}: the pilot names the fix so the
    /// instructor sees where it rejoins (a vector's end, 7110.65 5-6-2.a.5); a busy pilot keeps only the direct.
    /// </summary>
    public static BuilderVariantSet OnCourseDirect { get; } =
        new(
            "on course direct",
            ["on", "course,", "direct", "{fix}"],
            OnCourse,
            new PilotVariantSet(
                [new PilotVariant("proceeding on course, direct {fix}, {cs}", PilotVariantTags.None)],
                [],
                [new PilotVariant("direct {fix}", PilotVariantTags.None)]
            )
        );

    /// <summary>
    /// "on course", proceed on course direct to the destination (VFR, or no route fix ahead): never names the airport, which
    /// would sound like a clearance limit.
    /// </summary>
    public static BuilderVariantSet OnCourseToDestination { get; } =
        new(
            "on course",
            ["on", "course"],
            OnCourse,
            new PilotVariantSet([new PilotVariant("proceeding on course, {cs}", PilotVariantTags.None)], [], [])
        );

    /// <summary>"follow the traffic", an airborne follow (7110.65 7-2-1, AIM 5-5-12): a busy pilot keeps "the traffic" and the callsign.</summary>
    public static BuilderVariantSet FollowTrafficAirborne { get; } =
        new(
            "follow traffic airborne",
            ["follow", "the", "traffic"],
            Follow,
            new PilotVariantSet(
                [new PilotVariant("we'll follow the traffic", PilotVariantTags.None)],
                [],
                [new PilotVariant("following the traffic, {cs}", PilotVariantTags.None)]
            )
        );

    /// <summary>
    /// "turn {dir} heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with a turn direction
    /// (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): the direction, heading, altitude, type and runway always stay.
    /// </summary>
    public static BuilderVariantSet PtacTurnClimb { get; } =
        new(
            "PTAC turn heading climb",
            ["turn", "{dir}", "heading", "{hdg},", "climb", "and", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [
                    new PilotVariant(
                        "turn {dir} heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks",
                        PilotVariantTags.None
                    ),
                ],
                [new PilotVariant("{dir} heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                    new PilotVariant("{dir} heading {hdg}, climbing {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "turn {dir} heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with a turn direction
    /// (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): the direction, heading, altitude, type and runway always stay.
    /// </summary>
    public static BuilderVariantSet PtacTurnDescend { get; } =
        new(
            "PTAC turn heading descend",
            ["turn", "{dir}", "heading", "{hdg},", "descend", "and", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [
                    new PilotVariant(
                        "turn {dir} heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks",
                        PilotVariantTags.None
                    ),
                ],
                [new PilotVariant("{dir} heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                    new PilotVariant("{dir} heading {hdg}, descending {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "turn {dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with a turn direction at its own
    /// altitude (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): no progressive row; the direction, heading, altitude, type and runway
    /// always stay.
    /// </summary>
    public static BuilderVariantSet PtacTurnMaintain { get; } =
        new(
            "PTAC turn heading maintain",
            ["turn", "{dir}", "heading", "{hdg},", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [
                    new PilotVariant(
                        "turn {dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks",
                        PilotVariantTags.None
                    ),
                ],
                [new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("{dir} heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "fly heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with no turn direction
    /// (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): the word heading, the heading, altitude, type and runway always stay.
    /// </summary>
    public static BuilderVariantSet PtacFlyHeadingClimb { get; } =
        new(
            "PTAC fly heading climb",
            ["fly", "heading", "{hdg},", "climb", "and", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [
                    new PilotVariant(
                        "fly heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks",
                        PilotVariantTags.None
                    ),
                ],
                [new PilotVariant("heading {hdg}, climb and maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                    new PilotVariant("heading {hdg}, climbing {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "fly heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with no turn direction
    /// (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): the word heading, the heading, altitude, type and runway always stay.
    /// </summary>
    public static BuilderVariantSet PtacFlyHeadingDescend { get; } =
        new(
            "PTAC fly heading descend",
            ["fly", "heading", "{hdg},", "descend", "and", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [
                    new PilotVariant(
                        "fly heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks",
                        PilotVariantTags.None
                    ),
                ],
                [new PilotVariant("heading {hdg}, descend and maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                    new PilotVariant("heading {hdg}, descending {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>
    /// "fly heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach", a PTAC with no turn direction at its own
    /// altitude (7110.65 5-6-2.a.1, 5-9-4, AIM 4-4-7.b): no progressive row; the word heading, the heading, altitude, type and
    /// runway always stay.
    /// </summary>
    public static BuilderVariantSet PtacFlyHeadingMaintain { get; } =
        new(
            "PTAC fly heading maintain",
            ["fly", "heading", "{hdg},", "maintain", "{alt},", "cleared", "{app}", "runway", "{rwy}", "approach"],
            PositionTurnAltitudeClearance,
            new PilotVariantSet(
                [new PilotVariant("fly heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach, {cs}, thanks", PilotVariantTags.None)],
                [new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} runway {rwy} approach", PilotVariantTags.None)],
                [
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} runway {rwy}", PilotVariantTags.None),
                    new PilotVariant("heading {hdg}, maintain {alt}, cleared {app} {rwy}", PilotVariantTags.None),
                ]
            )
        );

    /// <summary>Every clause-builder variant set, for the aviation-floor test over all rows.</summary>
    public static IReadOnlyList<BuilderVariantSet> BuilderVariantSets { get; } =
    [
        RestrictionAtOrAbove,
        RestrictionAtOrBelow,
        RestrictionVfrAtOrAbove,
        RestrictionVfrAtOrBelow,
        ExpediteClimbToAltitude,
        ExpediteDescentToAltitude,
        ExpediteClimb,
        ExpediteDescent,
        ExpediteTaxi,
        ExpediteExit,
        CrossFixAt,
        CrossFixAtOrAbove,
        CrossFixAtOrBelow,
        ApproachClearance,
        ApproachClearanceNamingNoType,
        StraightInApproachClearance,
        ApproachJoin,
        StraightInApproachJoin,
        ExpectedApproach,
        VisualApproachClearance,
        AirportVisualApproachClearance,
        FollowTrafficAirborne,
        PtacTurnClimb,
        PtacTurnDescend,
        PtacTurnMaintain,
        PtacFlyHeadingClimb,
        PtacFlyHeadingDescend,
        PtacFlyHeadingMaintain,
    ];
}
