using System.Globalization;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Views.Scope;

/// <summary>Which alert overlays a block may carry, as the user's preferences set them.</summary>
/// <param name="ShowAtpa">The DB menu's ATPA DIST: the ATPA in-trail distance display, the text only.</param>
/// <param name="ShowAtpaAlertCones">The DB menu's ALERT CONES: an ATPA pair in the Warning or Alert state draws its cone.</param>
/// <param name="ShowAtpaMonitorCones">The DB menu's MONITOR CONES: an ATPA pair in the Monitor state draws its cone.</param>
/// <param name="ShowConflictAlerts">Conflict-alert (CA/MCI) display.</param>
/// <param name="ShowNoLandingClearance">No-landing-clearance warning display.</param>
/// <param name="ShowEramCaRing">
/// The DB menu's CA RING: an ERAM conflict pair draws its ring on each member but an MCI pair's Mode C intruder
/// (<see cref="ScopeRingGeometry.EramConflictRingNm"/>).
/// </param>
public sealed record ScopeAlertOptions(
    bool ShowAtpa,
    bool ShowAtpaAlertCones,
    bool ShowAtpaMonitorCones,
    bool ShowConflictAlerts,
    bool ShowNoLandingClearance,
    bool ShowEramCaRing
);

/// <summary>Which instructor display hints a block carries, as the user's preferences set them.</summary>
/// <param name="MarkStudentLevel">Mark a track the student's scope shows limited or partial with <c>(LDB)</c>/<c>(PDB)</c>.</param>
/// <param name="ShowTypeMismatchHints">Tint the STARS cwt/type token of an aircraft whose actual type differs from its filed type.</param>
/// <param name="ShowMvaAltitudeTint">Tint the altitude by its relation to the MVA floor at the aircraft's position.</param>
/// <param name="SyncStudentColors">Colour each block as the student's STARS scope colours it.</param>
/// <param name="UserInitials">The user's initials, compared with each track's assignee; null applies no tint.</param>
/// <param name="AssignmentTint">The assignment tint is enabled and its colour parsed.</param>
/// <param name="UnassignedTint">The unassigned tint (aircraft assigned to no RPO) is enabled and its colour parsed.</param>
/// <param name="OtherRpoTint">The other-RPO tint (aircraft assigned to an RPO who is not the user) is enabled and its colour parsed.</param>
/// <param name="Viewer">The position the scope is viewed from (<see cref="ScopeViewer"/>).</param>
/// <param name="EramLine4Type">The ERAM line 4 falls back to the aircraft type and equipment suffix when no HSF is set.</param>
/// <param name="EramLine4Destination">The ERAM line 4 falls back to a destination of four characters or fewer after the type.</param>
/// <param name="StarsFieldMenus">
/// The "STARS field menus" setting: a STARS block's altitude, speed, beacon and line-3 fields open pick menus; off, they are
/// inert and a click on them only selects.
/// </param>
/// <param name="EramSatComm">
/// The ERAM DB FIELDS menu's SAT COMM: an ERAM block draws the SatComm star right of a satcom-equipped flight's callsign.
/// </param>
/// <param name="BeaconReadout">
/// The STARS beacon code readout is held (F1): a STARS block shows the beacon code in place of the callsign, and an associated
/// track's block draws Full.
/// </param>
public sealed record ScopeDisplayOptions(
    bool MarkStudentLevel,
    bool ShowTypeMismatchHints,
    bool ShowMvaAltitudeTint,
    bool SyncStudentColors,
    string? UserInitials,
    bool AssignmentTint,
    bool UnassignedTint,
    bool OtherRpoTint,
    ScopeViewer Viewer,
    bool EramLine4Type,
    bool EramLine4Destination,
    bool StarsFieldMenus,
    bool EramSatComm,
    bool BeaconReadout = false
);

/// <summary>Every per-frame input <see cref="TrackPresenter.Present"/> reads.</summary>
/// <param name="Aircraft">The track.</param>
/// <param name="TemplateId">Id of the template to present for (see <see cref="ScopeTemplates"/>).</param>
/// <param name="AtpaLead">The aircraft ahead in this track's ATPA pairing, or null when it is not on the scope.</param>
/// <param name="ConflictPeer">The other member of this track's conflict pair, or null when it is not on the scope.</param>
/// <param name="FlashOn">The 500 ms flash phase: true on the on-phase.</param>
/// <param name="IsSelected">Whether the track is selected; the renderer draws it, so it does not change the presentation.</param>
/// <param name="Alerts">Alert overlays the user's preferences allow on the block.</param>
/// <param name="Display">Instructor display hints the user's preferences allow on the block.</param>
/// <param name="Mva">
/// The altitude's relation to the MVA floor at the track's position, or null when the tint does not apply; computed by
/// <see cref="ScopeFrame.Build"/>.
/// </param>
/// <param name="IsHighlighted">Whether the track's block is highlighted (middle-click).</param>
/// <param name="Level">The block level to present, chosen per track by <see cref="ScopeFrame.Build"/>.</param>
/// <param name="VciPreview">
/// The pointer is on the track's VCI cell: an ERAM FDB lights its VCI while the viewer has an ERAM sector (CRC
/// <c>IsVciDwelled</c>). It changes no level.
/// </param>
/// <param name="InEramConflict">
/// The track is a flashing member of an ERAM conflict pair the viewer's facility gate shows
/// (<see cref="ScopeEramConflictGate.FlashingCallsigns"/>); only a block drawn with the ERAM template reads it.
/// </param>
/// <param name="StarsPair">
/// The STARS pair the track draws its CA line for, one <see cref="ScopeStarsConflictGate"/> shows the viewer; null when it is in
/// none. Its suppressed and acknowledged state style the line; <paramref name="ConflictPeer"/> is its other member.
/// </param>
public sealed record TrackPresenterInput(
    AircraftModel Aircraft,
    string TemplateId,
    AircraftModel? AtpaLead,
    AircraftModel? ConflictPeer,
    bool FlashOn,
    bool IsSelected,
    ScopeAlertOptions Alerts,
    ScopeDisplayOptions Display,
    MvaRelation? Mva,
    bool IsHighlighted,
    ConflictAlertDto? StarsPair,
    ScopeBlockLevel Level = ScopeBlockLevel.Full,
    bool VciPreview = false,
    bool InEramConflict = false
);

/// <summary>
/// What CRC's ERAM data block reads to format FDB line 2 (Field B, its character 4, and Field C), as the YAAT Scope has it.
/// Altitudes are in hundreds of feet unless named in feet.
/// </summary>
public sealed record EramAltitudeInput
{
    /// <summary>Interim altitude (<c>T</c>), or null.</summary>
    public int? InterimAltitude { get; init; }

    /// <summary>Local interim altitude (<c>L</c>), or null.</summary>
    public int? LocalInterimAltitude { get; init; }

    /// <summary>Procedure altitude (<c>P</c>), or null.</summary>
    public int? ProcedureAltitude { get; init; }

    /// <summary>Controller-entered reported altitude (CERA), which stands in for the Mode C altitude; or null.</summary>
    public int? ControllerEnteredAltitude { get; init; }

    /// <summary>The vertical-conformance latch: the track has reached its assigned altitude.</summary>
    public bool ReachedAssignedAltitude { get; init; }

    /// <summary>The flight-plan altitude an ERAM viewer is sent, in feet (a block's ceiling); null or 0 when none.</summary>
    public int? PlanAltitudeFeet { get; init; }

    /// <summary>The filed altitude every non-ERAM display is sent, in feet (a block's ceiling); 0 when none.</summary>
    public int FiledAltitudeFeet { get; init; }

    /// <summary>The block floor in feet, or null when the altitude is not a block.</summary>
    public int? BlockFloorFeet { get; init; }

    /// <summary>The altitude is <c>ABV</c>: it has no ceiling.</summary>
    public bool IsAbove { get; init; }

    /// <summary>The altitude is VFR.</summary>
    public bool IsVfr { get; init; }

    /// <summary>The altitude is VFR-on-top (<c>OTP</c>).</summary>
    public bool IsVfrOnTop { get; init; }

    /// <summary>The Mode C altitude, or null when the transponder reports none.</summary>
    public int? ReportedAltitude { get; init; }

    /// <summary>Whether Mode C was ever received (CRC's <c>WasModeCPreviouslyReceived</c>): <c>X</c>/<c>XXX</c> rather than <c>N</c>.</summary>
    public bool ModeCPreviouslyReceived { get; init; }

    /// <summary>
    /// The inputs as <paramref name="ac"/> carries them; Mode C is reported unless the transponder is on standby or off, or the track
    /// coasts.
    /// </summary>
    public static EramAltitudeInput From(AircraftModel ac) =>
        new()
        {
            InterimAltitude = ac.EramInterimAltitude,
            LocalInterimAltitude = ac.EramLocalInterimAltitude,
            ProcedureAltitude = ac.EramProcedureAltitude,
            ControllerEnteredAltitude = ac.EramControllerEnteredAltitude,
            ReachedAssignedAltitude = ac.EramReachedAssignedAltitude,
            PlanAltitudeFeet = ac.EramPlanAltitudeFeet,
            FiledAltitudeFeet = ac.CruiseAltitude,
            BlockFloorFeet = ac.BlockFloorAltitude,
            IsAbove = ac.IsAbove,
            IsVfr = ac.FlightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase),
            IsVfrOnTop = ac.IsVfrOnTop,
            ReportedAltitude = EramReportedAltitude(ac),
            ModeCPreviouslyReceived = ac.TransponderHasReportedModeC,
        };

    /// <summary>
    /// The altitude ERAM reads for <paramref name="ac"/>, in hundreds of feet (CRC's <c>AdjustedAltitude</c>), or null when it
    /// reports no Mode C.
    /// </summary>
    internal static int? EramReportedAltitude(AircraftModel ac) => ReportsModeC(ac) ? (int)ac.Altitude / 100 : null;

    // CRC GetReportedAltitude: a coasting track (QT coast or lost coverage) reports no Mode C, nor does a transponder on standby or off.
    private static bool ReportsModeC(AircraftModel ac) =>
        !ac.EramIsCoastTrack && !ac.EramIsCoverageCoasting && !AircraftTransponder.IsNotReplyingMode(ac.TransponderMode);
}

/// <summary>The ERAM FDB line-2 text and the arrow the renderer draws in its <see cref="TrackPresenter.EramArrowCell"/>.</summary>
/// <param name="Text">Field B, its character 4, then Field C.</param>
/// <param name="Style"><see cref="ScopeFieldStyle.ArrowUp"/> or <see cref="ScopeFieldStyle.ArrowDown"/> when climbing or descending.</param>
public readonly record struct EramAltitude(string Text, ScopeFieldStyle Style);

/// <summary>
/// Decides what one track's datablock says: its level, colour role and the text of every field its template
/// places. Pure: it reads only its input, so the flash phase and every peer aircraft arrive as arguments.
/// </summary>
public static class TrackPresenter
{
    /// <summary>
    /// The character the ERAM altitude text holds in Field B character 4 while climbing or descending; the renderer draws the
    /// arrow in that monospace cell, the realistic text's own Terminus glyph or the compact font's stroked path, so column
    /// alignment never depends on the font's glyph coverage.
    /// </summary>
    public const string EramArrowCell = " ";

    // CRC's ALTITUDE_CONFORMANCE_LIMIT, in hundreds of feet.
    private const int EramConformanceLimit = 2;

    private enum EramConformance
    {
        InConformance,
        Low,
        High,
        Climbing,
        Descending,
        DoesNotExist,
    }

    private readonly record struct EramReported(int Altitude, bool IsCera);

    private readonly record struct EramPlan(int? Altitude, int? BlockLow, bool IsSingle, bool IsBlock, bool IsAbove);

    /// <summary>
    /// ERAM FDB line 2, Field B + character 4 + Field C, as CRC's <c>BaseDataBlockRenderObject</c> formats it
    /// (<c>GetFieldB</c>, <c>GetFieldB4</c>, <c>GetVerticalConformance</c>, <c>GetFieldC</c>, <c>FormatAltitude</c>).
    /// </summary>
    public static EramAltitude EramAltitudeText(EramAltitudeInput input)
    {
        (EramReported? reported, EramPlan plan, EramConformance conformance) = JudgeAltitude(input);
        char b4 = FieldB4(input, reported, plan, conformance);
        ScopeFieldStyle style = b4 switch
        {
            '↑' => ScopeFieldStyle.ArrowUp,
            '↓' => ScopeFieldStyle.ArrowDown,
            _ => ScopeFieldStyle.None,
        };
        string cell = style == ScopeFieldStyle.None ? b4.ToString() : EramArrowCell;
        return new EramAltitude(FieldB(input, plan, conformance) + cell + FieldC(input, reported, plan, conformance), style);
    }

    /// <summary>
    /// ERAM enhanced paired LDB line 2: Field B then Field C, with no character 4 between them (CRC
    /// <c>PairedLdbRenderObject.FormatEnhancedPairedLdb</c>). With no character 4 there is no arrow cell to draw.
    /// </summary>
    public static string EramFieldsBAndC(EramAltitudeInput input)
    {
        (EramReported? reported, EramPlan plan, EramConformance conformance) = JudgeAltitude(input);
        return FieldB(input, plan, conformance) + FieldC(input, reported, plan, conformance);
    }

    /// <summary>
    /// Whether the ERAM plan altitude and the filed (STARS) altitude differ: both set (above 0) and unequal, on a plan that is
    /// neither VFR nor OTP (Field B shows no number there). Block and ABV altitudes compare their ceilings.
    /// </summary>
    public static bool EramAltitudeDiffers(EramAltitudeInput input) =>
        (input.PlanAltitudeFeet is int eram and > 0)
        && (input.FiledAltitudeFeet > 0)
        && (eram != input.FiledAltitudeFeet)
        && !input.IsVfr
        && !input.IsVfrOnTop;

    private static (EramReported? Reported, EramPlan Plan, EramConformance Conformance) JudgeAltitude(EramAltitudeInput input)
    {
        EramReported? reported = ReportedOf(input);
        EramPlan plan = PlanOf(input);
        return (reported, plan, ConformanceOf(reported, input.ReachedAssignedAltitude, plan));
    }

    // CRC GetReportedAltitude: a controller-entered altitude wins over Mode C.
    private static EramReported? ReportedOf(EramAltitudeInput input)
    {
        if (input.ControllerEnteredAltitude is int cera)
        {
            return new EramReported(cera, true);
        }
        return input.ReportedAltitude is int modeC ? new EramReported(modeC, false) : null;
    }

    // CRC ParsedAltitude as the server builds it: IsSingle and IsBlock exclude VFR, OTP and ABV.
    private static EramPlan PlanOf(EramAltitudeInput input)
    {
        int? altitude = input.PlanAltitudeFeet is int feet and > 0 ? feet / 100 : null;
        int? low = input.BlockFloorFeet / 100;
        bool plain = altitude.HasValue && !input.IsVfr && !input.IsVfrOnTop && !input.IsAbove;
        return new EramPlan(altitude, low, plain && !low.HasValue, plain && low.HasValue, input.IsAbove);
    }

    // CRC GetVerticalConformance: a ±2 tolerance unless the altitude is controller-entered; ABV has no ceiling.
    private static EramConformance ConformanceOf(EramReported? reported, bool reached, EramPlan plan)
    {
        if (reported is not { } rep)
        {
            return EramConformance.DoesNotExist;
        }
        if (plan.Altitude is not int assigned)
        {
            return EramConformance.InConformance;
        }

        (int floor, int? ceiling) = ConformanceBand(plan, assigned, rep.IsCera);
        if (rep.Altitude < floor)
        {
            return reached ? EramConformance.Low : EramConformance.Climbing;
        }
        if ((ceiling is int top) && (rep.Altitude > top))
        {
            return reached ? EramConformance.High : EramConformance.Descending;
        }
        return EramConformance.InConformance;
    }

    // The conformance floor (the block floor or the assigned altitude) and ceiling (none for ABV), widened by the tolerance.
    private static (int Floor, int? Ceiling) ConformanceBand(EramPlan plan, int assigned, bool isCera)
    {
        int tolerance = isCera ? 0 : EramConformanceLimit;
        int floor = (plan.BlockLow ?? assigned) - tolerance;
        return (floor, plan.IsAbove ? null : (int?)(assigned + tolerance));
    }

    // The temporary altitude Field B shows ahead of the plan's, with its character 4: local interim, procedure, then interim.
    private static (int Altitude, char Mark)? Temporary(EramAltitudeInput input)
    {
        if (input.LocalInterimAltitude is int local)
        {
            return (local, 'L');
        }
        if (input.ProcedureAltitude is int procedure)
        {
            return (procedure, 'P');
        }
        return input.InterimAltitude is int interim ? (interim, 'T') : null;
    }

    // CRC GetFieldB.
    private static string FieldB(EramAltitudeInput input, EramPlan plan, EramConformance conformance)
    {
        if (Temporary(input) is { } temporary)
        {
            return temporary.Altitude.ToString(CultureInfo.InvariantCulture);
        }
        if ((plan.Altitude is int alt) && (plan.IsSingle || plan.IsAbove || plan.IsBlock))
        {
            return PlanFieldB(plan, alt, conformance).ToString(CultureInfo.InvariantCulture);
        }
        if (input.IsVfrOnTop)
        {
            return "OTP";
        }
        return input.IsVfr ? "VFR" : "";
    }

    // A block shows its floor unless the track is below it (Low or Climbing), when it shows the ceiling.
    private static int PlanFieldB(EramPlan plan, int altitude, EramConformance conformance) =>
        (plan.IsBlock && (plan.BlockLow is int low) && (conformance is not (EramConformance.Low or EramConformance.Climbing))) ? low : altitude;

    // CRC GetFieldB4 (no reported altitude is ever Established in the sim, so that N arm has no input).
    private static char FieldB4(EramAltitudeInput input, EramReported? reported, EramPlan plan, EramConformance conformance)
    {
        if (Temporary(input) is { } temporary)
        {
            return temporary.Mark;
        }
        if (reported is not { } rep)
        {
            return input.ModeCPreviouslyReceived ? 'X' : 'N';
        }
        if (input.IsVfr || input.IsVfrOnTop)
        {
            return '/';
        }
        return plan.Altitude.HasValue ? ConformanceMark(conformance, plan, rep) : 'V';
    }

    private static char ConformanceMark(EramConformance conformance, EramPlan plan, EramReported rep) =>
        conformance switch
        {
            EramConformance.Low => '-',
            EramConformance.High => '+',
            EramConformance.Climbing => '↑',
            EramConformance.Descending => '↓',
            _ when plan.BlockLow.HasValue => 'B',
            _ when rep.IsCera => 'A',
            _ => 'C',
        };

    // CRC GetFieldC. The server always sends a RawValue, so only VFR and OTP take the "no plan altitude" arm.
    private static string FieldC(EramAltitudeInput input, EramReported? reported, EramPlan plan, EramConformance conformance)
    {
        bool hasTemporary = Temporary(input).HasValue;
        if (reported is not { } rep)
        {
            return MissingReportFieldC(input, plan, hasTemporary);
        }
        if (hasTemporary || input.IsVfr || input.IsVfrOnTop)
        {
            return FormatEramAltitude(rep.Altitude, hasTemporary && rep.IsCera);
        }
        return PlanFieldC(rep, plan, conformance);
    }

    // Out of conformance the reported altitude shows; in conformance only a block's ceiling does.
    private static string PlanFieldC(EramReported rep, EramPlan plan, EramConformance conformance)
    {
        if (conformance != EramConformance.InConformance)
        {
            return FormatEramAltitude(rep.Altitude, rep.IsCera);
        }
        return BlockCeiling(plan) is int ceiling ? FormatEramAltitude(ceiling, rep.IsCera) : "";
    }

    private static string MissingReportFieldC(EramAltitudeInput input, EramPlan plan, bool hasTemporary)
    {
        if (input.ModeCPreviouslyReceived)
        {
            return "XXX";
        }
        return (!hasTemporary && (BlockCeiling(plan) is int ceiling)) ? FormatEramAltitude(ceiling, false) : "";
    }

    private static int? BlockCeiling(EramPlan plan) => plan.IsBlock ? plan.Altitude : null;

    // CRC FormatAltitude with pad = false: never zero-padded; a CERA takes '#'.
    private static string FormatEramAltitude(int altitude, bool isCera) => altitude.ToString(CultureInfo.InvariantCulture) + (isCera ? "#" : "");

    /// <summary>
    /// Presents <paramref name="input"/>'s track for its template at its block level. Dwell presents the Full block's fields;
    /// Ground presents the ground target's fields on STARS and ERAM; EuroScope presents its full tag at every level.
    /// </summary>
    /// <exception cref="ArgumentException">The template id is unknown.</exception>
    public static TrackPresentation Present(TrackPresenterInput input)
    {
        List<ScopeField> fields = WithActions(FieldsAt(input), input);
        bool blankedWhole = EramConflictFlashes(input) && !input.FlashOn;
        if (blankedWhole)
        {
            // Every text blanks on the off phase and keeps its stable text, which the layout measures (BlankedWhole).
            fields = fields.ConvertAll(f => f with { Text = "" });
        }
        ScopeTintRole tint = TintFor(input);
        // CRC's ERAM LDBs draw no leader.
        bool leader = !((input.TemplateId == ScopeTemplates.EramId) && (input.Level is ScopeBlockLevel.Limited or ScopeBlockLevel.Partial));
        return new TrackPresentation(input.TemplateId, input.Level, BlockColorFor(input, tint), tint, fields, blankedWhole, leader);
    }

    /// <summary>
    /// What a left click on <paramref name="slot"/> does on a block drawn with <paramref name="templateId"/> (a resolved template:
    /// a Mixed track is presented for its owner's kind). A ground target's fields stay inert whatever this answers.
    /// </summary>
    internal static ScopeFieldAction ActionFor(string templateId, ScopeFieldSlot slot, bool starsFieldMenus) =>
        templateId switch
        {
            ScopeTemplates.StarsId => StarsActionFor(slot, starsFieldMenus),
            ScopeTemplates.EramId => EramActionFor(slot),
            ScopeTemplates.EuroScopeId => EuroScopeActionFor(slot),
            _ => ScopeFieldAction.None,
        };

    // With the "STARS field menus" setting off a STARS field click only selects, as in CRC's STARS; the note still opens its box.
    private static ScopeFieldAction StarsActionFor(ScopeFieldSlot slot, bool fieldMenus) =>
        ((fieldMenus) || (slot == ScopeFieldSlot.InstructorNote)) ? StarsMenuActionFor(slot) : ScopeFieldAction.None;

    private static ScopeFieldAction StarsMenuActionFor(ScopeFieldSlot slot) =>
        slot switch
        {
            ScopeFieldSlot.Altitude => ScopeFieldAction.OpenAltitudeMenu,
            ScopeFieldSlot.GroundSpeed => ScopeFieldAction.OpenSpeedMenu,
            ScopeFieldSlot.Squawk or ScopeFieldSlot.Ident => ScopeFieldAction.OpenSquawkMenu,
            ScopeFieldSlot.StatusLine3 => ScopeFieldAction.OpenScratchpadMenu,
            ScopeFieldSlot.InstructorNote => ScopeFieldAction.OpenNoteBox,
            _ => ScopeFieldAction.None,
        };

    // Field A keeps the canvas's dwell-lock click; the altitude opens the two-column popup (scope data beside the pilot's
    // Maintain altitude). Each line-4 token opens its own popup, the fallback the heading and speed one, Field D (the CID) the
    // heading one and Field E the speed one, as CRC opens its Heading and Speed Menus from them; the pad before a speed shown
    // alone is inert. The HSF indicator and the VCI cell run their ERAM toggles directly, as CRC's datablock does.
    private static ScopeFieldAction EramActionFor(ScopeFieldSlot slot) =>
        slot switch
        {
            ScopeFieldSlot.EramAltitude => ScopeFieldAction.OpenEramAltitudeMenu,
            ScopeFieldSlot.GroundSpeed or ScopeFieldSlot.Line4Speed => ScopeFieldAction.OpenEramSpeedMenu,
            ScopeFieldSlot.EramCid or ScopeFieldSlot.Line4Heading => ScopeFieldAction.OpenEramHeadingMenu,
            ScopeFieldSlot.Line4FreeText => ScopeFieldAction.OpenEramFreeTextMenu,
            ScopeFieldSlot.Line4Notes => ScopeFieldAction.OpenEramHsfMenu,
            ScopeFieldSlot.StatusLine3 => ScopeFieldAction.OpenHandoffMenu,
            ScopeFieldSlot.HsfIndicator => ScopeFieldAction.ToggleHsf,
            ScopeFieldSlot.Vci => ScopeFieldAction.ToggleVci,
            _ => ScopeFieldAction.None,
        };

    private static ScopeFieldAction EuroScopeActionFor(ScopeFieldSlot slot) =>
        slot switch
        {
            ScopeFieldSlot.Owner => ScopeFieldAction.TakeControl,
            ScopeFieldSlot.OwnerSector => ScopeFieldAction.OpenHandoffMenu,
            ScopeFieldSlot.Altitude or ScopeFieldSlot.AssignedAltitude => ScopeFieldAction.OpenAltitudeMenu,
            ScopeFieldSlot.AssignedSpeed => ScopeFieldAction.OpenSpeedMenu,
            ScopeFieldSlot.AssignedHeading => ScopeFieldAction.StartHeadingVector,
            ScopeFieldSlot.AssignedRunway => ScopeFieldAction.OpenRunwayMenu,
            ScopeFieldSlot.Scratchpad1 or ScopeFieldSlot.Scratchpad2 => ScopeFieldAction.OpenScratchpadMenu,
            ScopeFieldSlot.Handoff => ScopeFieldAction.OpenHandoffMenu,
            ScopeFieldSlot.Squawk or ScopeFieldSlot.Ident => ScopeFieldAction.OpenSquawkMenu,
            ScopeFieldSlot.Destination => ScopeFieldAction.StartDrawRoute,
            ScopeFieldSlot.NextFix => ScopeFieldAction.OpenCopxList,
            ScopeFieldSlot.InstructorNote => ScopeFieldAction.OpenNoteBox,
            _ => ScopeFieldAction.None,
        };

    // Every field takes its slot's action; a ground target's stay inert.
    private static List<ScopeField> WithActions(List<ScopeField> fields, TrackPresenterInput input) =>
        input.Level == ScopeBlockLevel.Ground
            ? fields
            : fields.ConvertAll(f => f with { Action = ActionFor(input.TemplateId, f.Slot, input.Display.StarsFieldMenus) });

    private static List<ScopeField> FieldsAt(TrackPresenterInput input) =>
        (input.TemplateId, input.Level) switch
        {
            (ScopeTemplates.StarsId, ScopeBlockLevel.Limited) => StarsLimitedFields(input),
            (ScopeTemplates.StarsId, ScopeBlockLevel.Partial) => StarsPartialFields(input),
            (ScopeTemplates.EramId, ScopeBlockLevel.Limited or ScopeBlockLevel.Partial) => EramLdbFields(input),
            (ScopeTemplates.StarsId or ScopeTemplates.EramId, ScopeBlockLevel.Ground) => GroundFields(input),
            _ => FullFields(input),
        };

    /// <summary>
    /// CRC's ground target data block (STARS and ERAM Top-Down Mode): the aircraft ID; then the destination when the aircraft
    /// has a flight plan with one, else its beacon code when it squawks one, and the aircraft type the pilot connected with,
    /// bare of its wake prefix and equipment suffix.
    /// </summary>
    private static List<ScopeField> GroundFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        string destination = string.IsNullOrEmpty(ac.Destination) ? "" : ac.Destination;
        return
        [
            Steady(ScopeFieldSlot.Callsign, ac.Callsign, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Destination, destination, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Squawk, (destination.Length > 0) ? "" : BeaconText(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.AircraftType, ac.BaseAircraftType, ScopeColorToken.Default),
        ];
    }

    // The callsign slot of a STARS-template block: the beacon code in place of the callsign while the beacon code readout is
    // held and the track squawks one, else the callsign.
    private static string StarsCallsignText(TrackPresenterInput input) =>
        (input.Display.BeaconReadout && (input.TemplateId == ScopeTemplates.StarsId) && (input.Aircraft.BeaconCode > 0))
            ? BeaconText(input.Aircraft)
            : input.Aircraft.Callsign;

    // The beacon code the aircraft squawks, four digits; empty when none.
    private static string BeaconText(AircraftModel ac) => (ac.BeaconCode > 0) ? ac.BeaconCode.ToString("0000", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// The STARS full block's <paramref name="fields"/>, with the CA-inhibited triangle in a cell after the callsign while
    /// <paramref name="ac"/>'s conflict alerts are inhibited (docs/crc/stars.md, "Conflict alerts inhibited"). ERAM and
    /// EuroScope draw no mark.
    /// </summary>
    private static List<ScopeField> WithCaInhibitMark(List<ScopeField> fields, AircraftModel ac)
    {
        if (ac.IsCaInhibited)
        {
            int callsign = fields.FindIndex(f => f.Slot == ScopeFieldSlot.Callsign);
            fields[callsign] = Styled(ScopeFieldSlot.Callsign, fields[callsign].Text + EramArrowCell, ScopeFieldStyle.CaInhibitMark);
        }

        return fields;
    }

    private static List<ScopeField> FullFields(TrackPresenterInput input)
    {
        List<ScopeField> fields = input.TemplateId switch
        {
            ScopeTemplates.StarsId => WithCaInhibitMark(StarsFields(input), input.Aircraft),
            ScopeTemplates.EramId => EramFields(input),
            ScopeTemplates.EuroScopeId => EuroScopeFields(input),
            _ => throw new ArgumentException($"Unknown scope template id '{input.TemplateId}'.", nameof(input)),
        };
        fields.AddRange(AlertFields(input));
        fields.AddRange(OtherAltitudeFields(input));
        if (input.TemplateId == ScopeTemplates.EramId)
        {
            // The ERAM status text carries the beacon mismatch.
            fields.RemoveAll(f => f.Slot == ScopeFieldSlot.Squawk);
        }
        return fields;
    }

    /// <summary>
    /// The collapsed LDB (<see cref="DatablockText.BuildCollapsedLines"/>): the beacon code in the squawk slot
    /// (empty when none), the altitude and the ident.
    /// </summary>
    private static List<ScopeField> StarsLimitedFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        return
        [
            Steady(ScopeFieldSlot.Squawk, BeaconText(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Altitude, AltitudeHundreds(ac), MvaToken(input.Mva)),
            Flashing(ScopeFieldSlot.Ident, IdentText(ac), input.FlashOn, ScopeColorToken.Default),
        ];
    }

    /// <summary>
    /// The collapsed PDB (<see cref="DatablockText.BuildCollapsedLines"/>): the altitude, the handoff peer, the
    /// ground speed and the ident, then scratchpad 1.
    /// </summary>
    private static List<ScopeField> StarsPartialFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        return
        [
            Steady(ScopeFieldSlot.Altitude, AltitudeHundreds(ac), MvaToken(input.Mva)),
            Steady(ScopeFieldSlot.Handoff, ac.HandoffDisplay, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.GroundSpeed, GroundSpeedTens(ac), ScopeColorToken.Default),
            Flashing(ScopeFieldSlot.Ident, IdentText(ac), input.FlashOn, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Scratchpad1, DatablockText.EffectiveScratchpad1(ac) ?? "", ScopeColorToken.Default),
        ];
    }

    /// <summary>
    /// CRC's paired LDB at Limited and enhanced paired LDB at Partial (<c>PairedLdbRenderObject</c>): the aircraft id; the
    /// padded CERA or Mode C altitude, or Field B and Field C (<see cref="EramFieldsBAndC"/>); then the special-purpose-code
    /// label in the status slot. The whole block blinks while a special code shows (CRC <c>BaseLdbRenderObject</c>): every
    /// text blanks on the off phase.
    /// </summary>
    private static List<ScopeField> EramLdbFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        string spc = EramStatusLine.SpcText(ac) ?? "";
        List<ScopeField> fields = ac.IsUnlinkedShadow ? EramBeaconLdbFields(ac) : EramPairedLdbFields(input);
        fields.Add(Steady(ScopeFieldSlot.StatusLine3, spc, ScopeColorToken.Default));
        bool blankPhase = (spc.Length > 0) && !input.FlashOn;
        return blankPhase ? fields.ConvertAll(f => f with { Text = "" }) : fields;
    }

    // The paired LDB's lines 1 and 2: the aircraft id, then the padded altitude at Limited or Field B and Field C with the
    // mismatch cell at Partial.
    private static List<ScopeField> EramPairedLdbFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        var altitude = EramAltitudeInput.From(ac);
        ScopeField line2 =
            input.Level == ScopeBlockLevel.Limited
                ? Steady(ScopeFieldSlot.Altitude, LdbAltitude(altitude), ScopeColorToken.Default)
                : Steady(ScopeFieldSlot.EramAltitude, EramFieldsBAndC(altitude), ScopeColorToken.Default);
        List<ScopeField> fields = [Steady(ScopeFieldSlot.Callsign, ac.Callsign, ScopeColorToken.Default), line2];
        if (input.Level == ScopeBlockLevel.Partial)
        {
            fields.Add(MismatchField(altitude));
        }
        return fields;
    }

    /// <summary>
    /// An unlinked live-traffic shadow's LDB lines 1 and 2 (<see cref="AircraftModel.IsUnlinkedShadow"/>, docs/live-traffic.md): its
    /// beacon code in the callsign slot (empty when none) and its padded Mode C altitude (empty when it reports none), with no plan
    /// field; <see cref="EramLdbFields"/> adds the special-purpose-code label and its blink.
    /// </summary>
    private static List<ScopeField> EramBeaconLdbFields(AircraftModel ac)
    {
        int? modeC = EramAltitudeInput.From(ac).ReportedAltitude;
        return
        [
            Steady(ScopeFieldSlot.Callsign, BeaconText(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Altitude, (modeC is int altitude) ? PaddedAltitude(altitude) : "", ScopeColorToken.Default),
        ];
    }

    // CRC FormatAltitude with pad = true: three digits (two below zero), a CERA marked '#'; empty with neither altitude.
    private static string LdbAltitude(EramAltitudeInput input)
    {
        if (input.ControllerEnteredAltitude is int cera)
        {
            return PaddedAltitude(cera) + "#";
        }
        return input.ReportedAltitude is int modeC ? PaddedAltitude(modeC) : "";
    }

    private static string PaddedAltitude(int altitude) => altitude.ToString(altitude < 0 ? "D2" : "D3", CultureInfo.InvariantCulture);

    // The ≠ cell after the ERAM altitude while the two sides differ; empty (no rect, no width) otherwise.
    private static ScopeField MismatchField(EramAltitudeInput altitude)
    {
        bool differs = EramAltitudeDiffers(altitude);
        return Styled(
            ScopeFieldSlot.AltitudeMismatch,
            differs ? EramArrowCell : "",
            differs ? ScopeFieldStyle.AltitudeMismatch : ScopeFieldStyle.None
        );
    }

    /// <summary>
    /// The Dwell block's listing of the other side's altitude under line 2 while the two differ, in unpadded hundreds:
    /// <c>STARS {filed}</c> on the ERAM template, <c>ERAM {plan}</c> on the STARS template; nothing at any other level or template.
    /// </summary>
    private static IEnumerable<ScopeField> OtherAltitudeFields(TrackPresenterInput input)
    {
        if ((input.Level != ScopeBlockLevel.Dwell) || (input.TemplateId is not (ScopeTemplates.EramId or ScopeTemplates.StarsId)))
        {
            return [];
        }

        var altitude = EramAltitudeInput.From(input.Aircraft);
        if (!EramAltitudeDiffers(altitude) || (altitude.PlanAltitudeFeet is not int plan))
        {
            return [];
        }

        string text = input.TemplateId == ScopeTemplates.EramId ? "STARS " + Hundreds(altitude.FiledAltitudeFeet) : "ERAM " + Hundreds(plan);
        return [Steady(ScopeFieldSlot.OtherAltitude, text, ScopeColorToken.Default)];
    }

    private static string Hundreds(int feet) => (feet / 100).ToString(CultureInfo.InvariantCulture);

    private static ScopeField EramAltitudeField(EramAltitudeInput altitude)
    {
        EramAltitude eram = EramAltitudeText(altitude);
        return new ScopeField(ScopeFieldSlot.EramAltitude, eram.Text, eram.Text, ScopeColorToken.Default, ScopeFieldAction.None, eram.Style);
    }

    /// <summary>
    /// The block's colour role, in order: the middle-click highlight, then a pending point-out on a STARS-template block
    /// (a Mixed track drawn as STARS included; with sync on, not one the student sent, which keeps the student's colour),
    /// then the RPO tint (mine, unassigned or other RPO), then the student's STARS colour when sync is on, then the default.
    /// Selection does not change it.
    /// </summary>
    private static ScopeBlockColor BlockColorFor(TrackPresenterInput input, ScopeTintRole tint)
    {
        if (input.IsHighlighted)
        {
            return ScopeBlockColor.Highlighted;
        }

        if (ShowsPendingPointout(input) && !IsSyncedStudentSentPointout(input))
        {
            return ScopeBlockColor.StudentPointout;
        }

        return tint switch
        {
            ScopeTintRole.AssignedToMe => ScopeBlockColor.AssignedToMe,
            ScopeTintRole.Unassigned => ScopeBlockColor.Unassigned,
            ScopeTintRole.AssignedToOther => ScopeBlockColor.AssignedToOther,
            _ => input.Display.SyncStudentColors ? StudentBlockColor(input.Aircraft.StudentDatablockColor) : ScopeBlockColor.Default,
        };
    }

    /// <summary>
    /// Whether a pending point-out turns the whole block steady point-out yellow, whoever the recipient is: only a STARS-template
    /// block, since ERAM shows none and EuroScope shows it in a yellow field of its own.
    /// </summary>
    private static bool ShowsPendingPointout(TrackPresenterInput input) =>
        (input.TemplateId == ScopeTemplates.StarsId) && AircraftCommandApplicability.HasPendingPointout(input.Aircraft);

    /// <summary>
    /// Whether sync is on and the pending point-out is one the student's own position sent (<see cref="AircraftModel.PointoutToTcpCode"/>,
    /// set only then), so the block takes the student's STARS colour rather than the pending point-out yellow.
    /// </summary>
    private static bool IsSyncedStudentSentPointout(TrackPresenterInput input) =>
        input.Display.SyncStudentColors && !string.IsNullOrEmpty(input.Aircraft.PointoutToTcpCode);

    /// <summary>The <c>PO</c> a STARS block shows after its callsign while a point-out of the track is pending, else empty.</summary>
    private static string PendingPointoutMark(AircraftModel ac) => AircraftCommandApplicability.HasPendingPointout(ac) ? "PO" : "";

    /// <summary>
    /// The RPO tint that applies to the track whatever its highlight: with the user's initials set, an aircraft assigned to no
    /// RPO takes the unassigned tint, one assigned to the user the assignment tint and one assigned to another RPO the other-RPO
    /// tint, each when enabled.
    /// </summary>
    private static ScopeTintRole TintFor(TrackPresenterInput input)
    {
        ScopeDisplayOptions display = input.Display;
        if (display.UserInitials is null)
        {
            return ScopeTintRole.None;
        }

        string? assignee = input.Aircraft.AssignedTo;
        if (string.IsNullOrEmpty(assignee))
        {
            return display.UnassignedTint ? ScopeTintRole.Unassigned : ScopeTintRole.None;
        }

        if (string.Equals(assignee, display.UserInitials, StringComparison.OrdinalIgnoreCase))
        {
            return display.AssignmentTint ? ScopeTintRole.AssignedToMe : ScopeTintRole.None;
        }

        return display.OtherRpoTint ? ScopeTintRole.AssignedToOther : ScopeTintRole.None;
    }

    private static ScopeBlockColor StudentBlockColor(StarsDatablockColor? student) =>
        student switch
        {
            StarsDatablockColor.Owned => ScopeBlockColor.StudentOwned,
            StarsDatablockColor.Unowned => ScopeBlockColor.StudentUnowned,
            StarsDatablockColor.Pointout => ScopeBlockColor.StudentPointout,
            StarsDatablockColor.Highlighted => ScopeBlockColor.StudentHighlighted,
            _ => ScopeBlockColor.Default,
        };

    private static List<ScopeField> StarsFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        string cwt = string.IsNullOrEmpty(ac.CwtCode) ? "" : ac.CwtCode;
        bool typeMismatch = input.Display.ShowTypeMismatchHints && ac.HasFiledTypeMismatch;
        ScopeColorToken typeToken = typeMismatch ? ScopeColorToken.TypeMismatch : ScopeColorToken.Default;
        return
        [
            .. CallsignFields(input, VfrMarkField(ac)),
            Steady(ScopeFieldSlot.PointoutMark, PendingPointoutMark(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Altitude, AltitudeHundreds(ac), MvaToken(input.Mva)),
            Steady(ScopeFieldSlot.GroundSpeed, GroundSpeedTens(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.CwtType, DatablockText.FormatCwtType(cwt, ac.DisplayAircraftType), typeToken),
            Flashing(ScopeFieldSlot.Ident, IdentText(ac), input.FlashOn, ScopeColorToken.Default),
            new(
                ScopeFieldSlot.StatusLine3,
                DatablockText.BuildOwnerScratchpadLine(ac, showHandoff: input.FlashOn) ?? "",
                DatablockText.BuildOwnerScratchpadLine(ac, showHandoff: true) ?? "",
                ScopeColorToken.Default,
                ScopeFieldAction.None,
                ScopeFieldStyle.None
            ),
            AtpaField(input),
        ];
    }

    // Line 1's callsign, the template's star mark and the student-level marker, as the STARS and ERAM full blocks draw them.
    private static ScopeField[] CallsignFields(TrackPresenterInput input, ScopeField mark)
    {
        AircraftModel ac = input.Aircraft;
        string levelMark = input.Display.MarkStudentLevel ? DatablockText.StudentLevelMarker(ac.StudentDatablockLevel) : "";
        return
        [
            Steady(ScopeFieldSlot.Callsign, StarsCallsignText(input), ScopeColorToken.Default),
            mark,
            Steady(ScopeFieldSlot.StudentLevelMark, levelMark, ScopeColorToken.Default),
        ];
    }

    // The STARS star after a VFR callsign.
    private static ScopeField VfrMarkField(AircraftModel ac) =>
        Steady(ScopeFieldSlot.VfrMark, ac.FlightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase) ? "*" : "", ScopeColorToken.Default);

    // The ERAM SatComm star (CRC FdbRenderObject): a satcom-equipped flight while DB FIELDS > SAT COMM shows it.
    private static ScopeField SatCommMarkField(TrackPresenterInput input) =>
        Steady(
            ScopeFieldSlot.SatCommMark,
            (input.Display.EramSatComm && EramSatComm.IsEquipped(input.Aircraft.IcaoEquipmentCodes)) ? "*" : "",
            ScopeColorToken.Default
        );

    /// <summary>
    /// The ERAM template's fields, as CRC's <c>FdbRenderObject</c> draws them: line 1 the callsign; line 2 Field B and
    /// Field C (the ERAM altitude and its mismatch cell) only; line 3 the CID and Field E; line 4; and column 0. The MVA tint
    /// does not apply: it colours a whole field, and only Field C is the reported altitude.
    /// </summary>
    private static List<ScopeField> EramFields(TrackPresenterInput input)
    {
        var eramAltitude = EramAltitudeInput.From(input.Aircraft);
        List<ScopeField> fields = [.. CallsignFields(input, SatCommMarkField(input)), EramAltitudeField(eramAltitude), MismatchField(eramAltitude)];
        fields.AddRange(EramLine3Fields(input));
        fields.AddRange(EramLine4Fields(input));
        fields.AddRange(EramColumn0Fields(input));
        fields.Add(EramPointoutMarkField(input));
        return fields;
    }

    /// <summary>
    /// ERAM line 0 (CRC <c>FdbRenderObject</c>, docs/crc/eram.md "Point Outs"): a yellow <c>P</c> while a point out shown to the
    /// viewer's sector is open, a white <c>A</c> when every one shown is from that sector and acknowledged, else empty. A point out
    /// is shown when it is not R-side cleared and is from the viewer's sector, or to it and not yet acknowledged. With no ERAM
    /// sector to compare against it is empty.
    /// </summary>
    private static ScopeField EramPointoutMarkField(TrackPresenterInput input)
    {
        (string? sectorId, string? facilityId) = EramStatusLine.ViewerSector(input.Display.Viewer);
        if ((sectorId is null) || (facilityId is null))
        {
            return Steady(ScopeFieldSlot.EramPointoutMark, "", ScopeColorToken.Default);
        }

        List<EramPointoutDto> shown = [.. input.Aircraft.EramPointouts.Where(p => ShowsPointout(p, facilityId, sectorId))];
        if (shown.Count == 0)
        {
            return Steady(ScopeFieldSlot.EramPointoutMark, "", ScopeColorToken.Default);
        }

        return shown.All(p => p.Acknowledged && p.From.Is(facilityId, sectorId))
            ? Steady(ScopeFieldSlot.EramPointoutMark, "A", ScopeColorToken.EramPointoutAcknowledged)
            : Steady(ScopeFieldSlot.EramPointoutMark, "P", ScopeColorToken.EramPointoutPending);
    }

    // CRC FdbRenderObject's point-out filter: not R-side cleared, and from the viewer's sector or to it unacknowledged.
    private static bool ShowsPointout(EramPointoutDto pointout, string facilityId, string sectorId) =>
        !pointout.RSideCleared && (pointout.From.Is(facilityId, sectorId) || (pointout.To.Is(facilityId, sectorId) && !pointout.Acknowledged));

    /// <summary>
    /// ERAM column 0: the VCI mark (a placeholder cell the renderer draws in) while the viewer's sector is on frequency or the
    /// pointer previews it, and <c>R</c> while the track is not the viewer's; each empty otherwise.
    /// </summary>
    private static IEnumerable<ScopeField> EramColumn0Fields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        ScopeViewer viewer = input.Display.Viewer;
        bool onFrequency = EramColumn0.VciLit(ac, viewer);
        bool vci = onFrequency || (input.VciPreview && EramDwellLock.HasEramSector(viewer));
        // A VCI lit only by the preview carries no stable text, so it widens no bounds and adds no field rect; its click target is
        // the block's VCI cell, there lit or not (ScopeBlockLayout.VciCell).
        var vciField = new ScopeField(
            ScopeFieldSlot.Vci,
            vci ? EramArrowCell : "",
            onFrequency ? EramArrowCell : "",
            ScopeColorToken.Default,
            ScopeFieldAction.None,
            vci ? ScopeFieldStyle.Vci : ScopeFieldStyle.None
        );
        return [vciField, Steady(ScopeFieldSlot.NotYourControl, EramColumn0.ShowsNotYourControl(ac, viewer) ? "R" : "", ScopeColorToken.Default)];
    }

    /// <summary>
    /// ERAM line 3 (CRC <c>GetFieldD</c> and <c>GetFieldE</c>): the CID, then Field E: a special status text
    /// (<see cref="EramStatusLine.Special"/>), padded to four columns when the HSF indicator follows it, or else the default,
    /// the destination's airport letter and the ground speed (<see cref="EramStatusLine.DefaultFieldE"/>) in the ground-speed
    /// slot, whose click opens the speed menu. A blinking status is spaces of its length on the off phase, unless the track
    /// is in conflict.
    /// </summary>
    private static IEnumerable<ScopeField> EramLine3Fields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        bool hsf = EramLine4.HasHsf(ac);
        (string text, string stable) = EramSpecialText(input, hsf);
        string fieldE = (stable.Length == 0) ? EramStatusLine.DefaultFieldE(ac) : "";
        return
        [
            Steady(ScopeFieldSlot.EramCid, ac.Cid, ScopeColorToken.Default),
            new(ScopeFieldSlot.StatusLine3, text, stable, ScopeColorToken.Default, ScopeFieldAction.None, ScopeFieldStyle.None),
            Steady(ScopeFieldSlot.GroundSpeed, fieldE, ScopeColorToken.Default),
            Styled(ScopeFieldSlot.HsfIndicator, hsf ? EramArrowCell : "", hsf ? ScopeFieldStyle.HsfIndicator : ScopeFieldStyle.None),
        ];
    }

    // The special Field E (text, stable text), padded to four columns when the HSF indicator follows it; a blinking one is spaces
    // of its length on the off phase, unless the track is in conflict (CRC GetFieldE). Both empty when no special state applies.
    private static (string Text, string Stable) EramSpecialText(TrackPresenterInput input, bool hsf)
    {
        if (EramStatusLine.Special(input.Aircraft, input.Display.Viewer) is not { } special)
        {
            return ("", "");
        }
        string stable = hsf ? special.Text.PadRight(4) : special.Text;
        bool blank = special.Blinks && !input.FlashOn && !ConflictActive(input);
        return (blank ? new string(' ', stable.Length) : stable, stable);
    }

    // ERAM line 4: one of the HSF free text, the heading and speed tokens, or the type/destination fallback.
    private static IEnumerable<ScopeField> EramLine4Fields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        // A bare QS from the viewer's sector suppresses only the HSF data; the indicator above stays, as in CRC.
        bool suppressed = EramDwellLock.IsFourthLineSuppressed(ac, input.Display.Viewer);
        Line4Parts line4 = EramLine4.Parts(ac, input.Display.EramLine4Type, input.Display.EramLine4Destination, suppressed);
        return
        [
            Steady(ScopeFieldSlot.Line4FreeText, line4.FreeText, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Line4Heading, line4.Heading, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Line4Pad, line4.Pad, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Line4Speed, line4.Speed, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Line4Notes, line4.Fallback, ScopeColorToken.Default),
        ];
    }

    private static List<ScopeField> EuroScopeFields(TrackPresenterInput input) =>
        [.. EuroScopeIdentityFields(input), .. EuroScopeFlightFields(input)];

    // The tag's lines 1 and 2, the handoff apart.
    private static List<ScopeField> EuroScopeIdentityFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        return
        [
            Steady(ScopeFieldSlot.Owner, string.IsNullOrEmpty(ac.AssignedTo) ? "--" : ac.AssignedTo, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Callsign, ac.AutoDeletePending ? $"{ac.Callsign}*" : ac.Callsign, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.OwnerSector, ac.OwnerDisplay, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.TypeCwt, EuroScopeTypeCwt(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Destination, ac.Destination ?? "", ScopeColorToken.Default),
            Steady(ScopeFieldSlot.NextFix, NextFixText(ac), ScopeColorToken.Default),
            Flashing(ScopeFieldSlot.Ident, IdentText(ac), input.FlashOn, ScopeColorToken.Default),
        ];
    }

    // The tag's altitudes, speed and heading, runway and scratchpads, the handoff and the point-out.
    private static List<ScopeField> EuroScopeFlightFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        string? sp1 = DatablockText.EffectiveScratchpad1(ac);
        string handoff = string.IsNullOrEmpty(ac.HandoffDisplay) ? "" : $">{ac.HandoffDisplay}";
        return
        [
            Steady(ScopeFieldSlot.Altitude, AltitudeHundreds(ac), MvaToken(input.Mva)),
            Steady(ScopeFieldSlot.AssignedAltitude, ac.AssignedAltitude is double alt ? $"({(int)alt / 100:D3})" : "(---)", ScopeColorToken.Default),
            Steady(ScopeFieldSlot.AssignedSpeed, AssignedSpeedText.Format(ac), ScopeColorToken.Default),
            Steady(
                ScopeFieldSlot.AssignedHeading,
                ac.AssignedHeading is MagneticHeading hdg ? $"H{hdg.ToDisplayString()}" : "AHDG",
                ScopeColorToken.Default
            ),
            AtpaField(input),
            Steady(ScopeFieldSlot.AssignedRunway, RunwayText(ac), ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Scratchpad1, string.IsNullOrEmpty(sp1) ? "" : $".{sp1}", ScopeColorToken.Default),
            Steady(ScopeFieldSlot.Scratchpad2, string.IsNullOrEmpty(ac.Scratchpad2) ? "" : $"+{ac.Scratchpad2}", ScopeColorToken.Default),
            Flashing(ScopeFieldSlot.Handoff, handoff, input.FlashOn, ScopeColorToken.Default),
            Steady(ScopeFieldSlot.PointoutSectors, PointoutSectorsText(ac), ScopeColorToken.Pointout),
        ];
    }

    /// <summary>The EuroScope tag's <c>PO {from}&gt;{to}</c> while a point-out of the track is pending, else empty.</summary>
    private static string PointoutSectorsText(AircraftModel ac) =>
        (
            AircraftCommandApplicability.HasPendingPointout(ac)
            && !string.IsNullOrEmpty(ac.PointoutSenderCode)
            && !string.IsNullOrEmpty(ac.PointoutRecipientCode)
        )
            ? $"PO {ac.PointoutSenderCode}>{ac.PointoutRecipientCode}"
            : "";

    // The fix the aircraft flies to, or the placeholder that keeps the field's click target while it flies to none.
    private static string NextFixText(AircraftModel ac) => (FixList.NextFix(ac) is { Length: > 0 } fix) ? fix : "COPX";

    private static IEnumerable<ScopeField> AlertFields(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        string noLandingClearance = NoLandingClearanceActive(input) ? DatablockText.NoLandingClearanceText : "";
        // ERAM shows a conflict by flashing the block, never with the STARS CA line.
        string conflict = (ConflictActive(input) && !EramConflictFlashes(input)) ? DatablockText.BuildConflictLine(ac, input.ConflictPeer) : "";
        string squawk = SquawkText(ac);
        // The mismatch line keeps its whole text in both phases; only its assigned-code tail dims on the off-phase.
        ScopeFieldStyle squawkStyle = ((squawk.Length > 0) && !input.FlashOn) ? ScopeFieldStyle.DimTail : ScopeFieldStyle.None;
        bool notReplying = AircraftTransponder.IsNotReplyingMode(ac.TransponderMode);
        return
        [
            Styled(ScopeFieldSlot.Squawk, squawk, squawkStyle),
            Styled(ScopeFieldSlot.ModeC, notReplying ? "ModeC" : "", notReplying ? ScopeFieldStyle.Strikethrough : ScopeFieldStyle.None),
            Flashing(ScopeFieldSlot.NoLandingClearance, noLandingClearance, input.FlashOn, ScopeColorToken.NoLandingClearance),
            ConflictField(conflict, input.StarsPair, input.FlashOn),
            Steady(ScopeFieldSlot.InstructorNote, ac.HasNote ? ac.Note : "", ScopeColorToken.Note),
        ];
    }

    /// <summary>
    /// The CA line <paramref name="text"/> in its STARS pair's state: steady at half the ALERTS brightness while the pair is
    /// suppressed, steady red once acknowledged (docs/crc/stars.md, STCA: "the CA text will be displayed in solid red"), and
    /// flashing otherwise.
    /// </summary>
    private static ScopeField ConflictField(string text, ConflictAlertDto? pair, bool flashOn)
    {
        if (pair?.Suppressed == true)
        {
            return new(ScopeFieldSlot.ConflictAlert, text, text, ScopeColorToken.ConflictAlert, ScopeFieldAction.None, ScopeFieldStyle.Dimmed);
        }

        return (pair?.Acknowledged == true)
            ? Steady(ScopeFieldSlot.ConflictAlert, text, ScopeColorToken.ConflictAlert)
            : Flashing(ScopeFieldSlot.ConflictAlert, text, flashOn, ScopeColorToken.ConflictAlert);
    }

    private static ScopeField AtpaField(TrackPresenterInput input)
    {
        AircraftModel ac = input.Aircraft;
        bool paired = input.Alerts.ShowAtpa && !string.IsNullOrEmpty(ac.AtpaLeadCallsign);
        string text = paired ? DatablockText.BuildAtpaLine(ac, input.AtpaLead) : "";
        ScopeColorToken token = ac.AtpaConeState switch
        {
            AtpaConeState.Warning => ScopeColorToken.AtpaWarning,
            AtpaConeState.Alert => ScopeColorToken.AtpaAlert,
            _ => ScopeColorToken.Default,
        };
        return Steady(ScopeFieldSlot.Atpa, text, token);
    }

    private static bool NoLandingClearanceActive(TrackPresenterInput input) =>
        input.Alerts.ShowNoLandingClearance && input.Aircraft.NoLandingClearanceWarningActive && !input.Aircraft.IsAutoClearedToLand;

    private static bool ConflictActive(TrackPresenterInput input) => input.Alerts.ShowConflictAlerts && (input.StarsPair is not null);

    /// <summary>
    /// Whether the whole block flashes for an ERAM conflict, as docs/crc/eram.md (Conflict Alert Processing) has it: "ERAM
    /// continuously monitors all target movement and attempts to predict potential loss of separation between pairs of targets
    /// within the surveillance area. This is known as the Short-Term Conflict Alert (STCA) system. Targets that are currently
    /// in conflict alert status will have flashing data blocks." and "Alerts are only generated if one of the two targets is
    /// owned by a controller in your ERAM facility." True for a block drawn with the ERAM template, at any level but Ground,
    /// in a pair <see cref="ScopeEramConflictGate"/> shows, while conflict alerts are on; a STARS-drawn track never flashes so.
    /// </summary>
    private static bool EramConflictFlashes(TrackPresenterInput input) =>
        input.Alerts.ShowConflictAlerts
        && input.InEramConflict
        && (input.TemplateId == ScopeTemplates.EramId)
        && (input.Level != ScopeBlockLevel.Ground);

    // The reported-versus-assigned code line; none for an unlinked shadow, whose assigned code is plan data.
    private static string SquawkText(AircraftModel ac) =>
        (!ac.IsUnlinkedShadow && AircraftCommandApplicability.TryGetSquawkMismatch(ac, out string reported, out string assigned))
            ? $"{reported} {assigned}"
            : "";

    private static string AltitudeHundreds(AircraftModel ac) => ((int)ac.Altitude / 100).ToString("D3", CultureInfo.InvariantCulture);

    private static string GroundSpeedTens(AircraftModel ac) => ((int)ac.GroundSpeed / 10).ToString("D2", CultureInfo.InvariantCulture);

    private static ScopeColorToken MvaToken(MvaRelation? mva) =>
        mva switch
        {
            MvaRelation.Below => ScopeColorToken.MvaBelow,
            MvaRelation.At => ScopeColorToken.MvaAt,
            _ => ScopeColorToken.Default,
        };

    private static string IdentText(AircraftModel ac) => ac.IsIdenting ? DatablockText.IdentText : "";

    private static string RunwayText(AircraftModel ac) =>
        string.IsNullOrEmpty(ac.AssignedRunway) ? "" : $"R{RunwayIdentifier.ToDisplayDesignator(ac.AssignedRunway)}";

    private static string EuroScopeTypeCwt(AircraftModel ac)
    {
        string type = ac.DisplayAircraftType.Trim();
        string cwt = ac.CwtCode.Trim();
        if ((type.Length > 0) && (cwt.Length > 0))
        {
            return $"{type}/{cwt}";
        }
        return type.Length > 0 ? type : cwt;
    }

    private static ScopeField Steady(ScopeFieldSlot slot, string text, ScopeColorToken token) =>
        new(slot, text, text, token, ScopeFieldAction.None, ScopeFieldStyle.None);

    private static ScopeField Styled(ScopeFieldSlot slot, string text, ScopeFieldStyle style) =>
        new(slot, text, text, ScopeColorToken.Default, ScopeFieldAction.None, style);

    private static ScopeField Flashing(ScopeFieldSlot slot, string stableText, bool flashOn, ScopeColorToken token) =>
        new(slot, flashOn ? stableText : "", stableText, token, ScopeFieldAction.None, ScopeFieldStyle.None);
}
