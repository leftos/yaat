using System.Globalization;
using SkiaSharp;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Views.Scope;

/// <summary>Everything one scope frame reads to lay its tracks out.</summary>
/// <param name="Aircraft">The tracks to draw, already filtered for visibility.</param>
/// <param name="Selected">The selected aircraft, or null.</param>
/// <param name="Viewport">The viewport the frame is drawn in.</param>
/// <param name="TemplateId">Id of the datablock template in use (see <see cref="ScopeTemplates"/>).</param>
/// <param name="Metrics">Datablock text measurements.</param>
/// <param name="Alerts">Alert overlays the user's preferences allow.</param>
/// <param name="Display">Instructor display hints the user's preferences allow.</param>
/// <param name="ManualOffsets">Per-callsign block offsets from the symbol; a callsign absent here takes the default offset.</param>
/// <param name="HighlightedCallsigns">Callsigns whose blocks are highlighted (middle-click).</param>
/// <param name="MvaFacilityId">
/// The facility whose MVA chart wins where charts overlap (<c>ScopeMapSource.MvaFacilityId</c>, copied on the UI
/// thread); null for none.
/// </param>
/// <param name="OthersLevel">
/// The zoom band's level for tracks the viewer does not own (<see cref="Profiles.ScopeProfile.OthersFull"/> or
/// <see cref="Profiles.ScopeProfile.OthersPartial"/>), copied on the UI thread; with no viewer every track is Full.
/// </param>
/// <param name="VectorMinutes">The vector length in effect, in minutes, copied on the UI thread; 0 draws no vector.</param>
/// <param name="VectorOwnership">The tracks vectors draw on: the viewer's own (every track with no viewer) or all.</param>
/// <param name="HistoryCount">The history dots in effect per track, copied on the UI thread; 0 draws none.</param>
/// <param name="LocalRings">
/// The rings the instructor placed on this scope, by callsign (<c>ScopeViewModel.LocalRings</c>), copied on the UI thread;
/// empty is none. A callsign with no drawn track draws nothing.
/// </param>
/// <param name="HoveredCallsign">The callsign of the track the pointer dwells on (<see cref="ScopeFrame.DwellAt"/>), or null.</param>
/// <param name="VciHoveredCallsign">
/// The callsign of the track whose VCI cell the pointer is on (<see cref="ScopeFrame.HoverAt"/>), or null; its VCI lights
/// without dwelling the block.
/// </param>
/// <param name="LocalDwellLockedCallsigns">
/// Callsigns the instructor dwell-locked on this scope (DataBlockViewState.DwellLockedCallsigns); null is none.
/// </param>
/// <param name="ShowTopDown">
/// Whether top-down mode is on (the canvas's <c>ShowTopDown</c>, copied on the UI thread): an aircraft on the ground then
/// takes the ground-target block on the STARS and ERAM templates.
/// </param>
/// <param name="LocalPtlCallsigns">
/// The callsigns with a PTL on this scope (<c>ScopeViewModel.LocalPtlCallsigns</c>), copied on the UI thread; null is none.
/// Their tracks draw a vector whatever the VECTOR ownership says.
/// </param>
/// <param name="LensPath">
/// Whether the pilot lens's intent path draws (the lens and its PATH both on), copied on the UI thread; it draws for the
/// selected aircraft and for <paramref name="LensPathCallsigns"/>.
/// </param>
/// <param name="LensPathCallsigns">
/// The callsigns whose intent path is toggled on (<c>ScopeViewModel.LensPathCallsigns</c>), copied on the UI thread; null is
/// none.
/// </param>
/// <param name="NavDb">
/// The navigation database the intent path reads: null while none is loaded (then only its shapes draw) and while the lens
/// draws no path.
/// </param>
/// <param name="IntentPaths">
/// The canvas's cache of each drawn track's intent-path routes, so only the projection runs per frame.
/// </param>
/// <param name="LensQueue">
/// Whether the pilot lens's queued-commands badge draws (the lens and its QUEUE both on), copied on the UI thread; it draws
/// for every drawn track with a pending command.
/// </param>
/// <param name="QueueHoveredCallsign">
/// The callsign of the track whose queued-commands badge the pointer is on (<see cref="ScopeFrame.HoverAt"/>), or null; its
/// pending lines show without dwelling the block.
/// </param>
/// <param name="LensCheckIn">
/// Whether the pilot lens's check-in tag draws (the lens and its CHECKIN both on), copied on the UI thread; it draws for every
/// drawn track whose pilot's radio state has a mark (<see cref="ScopeCheckIn.StateOf"/>).
/// </param>
/// <param name="CrrGroups">
/// The room's ERAM CRR groups (<c>MainViewModel.CrrGroups</c>), copied on the UI thread; null is none. A track drawn with an
/// FDB-level ERAM block whose group is among them carries its range data block (<see cref="ScopeCrrReadout"/>).
/// </param>
/// <param name="HiddenCallsigns">
/// The callsigns whose block and leader the instructor hid (<c>ScopeDataBlockViewState.HiddenCallsigns</c>); null is none. A
/// hidden track's block lays out nothing unless the track is selected.
/// </param>
/// <param name="SyncLeaderDirection">
/// Whether a block drawn with the STARS template takes the student's leader direction
/// (<c>UserPreferences.SyncStudentLeaderDirection</c>): its block sits on that side of the symbol until a drag moves it. A block
/// drawn with the ERAM or EuroScope template keeps the default offset.
/// </param>
/// <param name="DeconflictOffsets">
/// The block offsets datablock deconfliction gave, by callsign (<see cref="ScopeDeconfliction"/>); null is none. A callsign
/// here takes its offset over the student's leader direction and the default; a manual offset still wins.
/// </param>
/// <param name="EramConflicts">
/// The room's ERAM conflict pairs (<c>MainViewModel.EramConflictAlerts</c>), copied on the UI thread; null is none. A member
/// <see cref="ScopeEramConflictGate"/> shows the viewer flashes its block when drawn with the ERAM template.
/// </param>
/// <param name="StarsConflicts">
/// The room's STARS conflict pairs (<c>MainViewModel.StarsConflictAlerts</c>), copied on the UI thread; empty is none. A member of
/// a pair <see cref="ScopeStarsConflictGate"/> shows the viewer draws its CA line and ring with the peer that pair names.
/// </param>
/// <param name="UnownedTemplateId">
/// The template a track nobody owns draws with under <see cref="ScopeTemplates.MixedId"/> (the zoom band's
/// <see cref="Profiles.ScopeZoomBand.Unowned"/>): <see cref="ScopeTemplates.StarsId"/> or <see cref="ScopeTemplates.EramId"/>.
/// </param>
/// <param name="RundownRows">
/// The rows of the room's merged RUNDOWN list (<see cref="Scope.RundownRows.Build"/>), built on the UI thread; null is none. The
/// frame lays them out from <see cref="RundownOrigin"/> (<see cref="ScopeRundownList"/>).
/// </param>
/// <param name="RundownOrigin">
/// The top-left of the RUNDOWN title line's text box in canvas points, where the user dragged the list; null is
/// <see cref="ScopeRundownList.DefaultOrigin"/>.
/// </param>
/// <param name="RdbOffset">
/// The Scope's RDB offset (<c>ScopeViewModel.RdbOffset</c>), copied on the UI thread: how far round from the leader each range
/// data block turns (<see cref="ScopeCrrReadout.Place"/>).
/// </param>
/// <param name="SymbolTemplateId">
/// The template the target symbols, the pinned markers and the conflict ring follow, resolved per track as
/// <paramref name="TemplateId"/> is: the profile's own, which the datablock setting leaves alone.
/// </param>
public sealed record ScopeFrameInput(
    IReadOnlyList<AircraftModel> Aircraft,
    AircraftModel? Selected,
    MapViewport Viewport,
    string TemplateId,
    ScopeTextMetrics Metrics,
    ScopeAlertOptions Alerts,
    ScopeDisplayOptions Display,
    IReadOnlyDictionary<string, SKPoint> ManualOffsets,
    IReadOnlySet<string> HighlightedCallsigns,
    string? MvaFacilityId,
    string OthersLevel,
    double VectorMinutes,
    ScopeVectorOwnership VectorOwnership,
    int HistoryCount,
    IReadOnlyDictionary<string, ScopeTrackRings> LocalRings,
    ScopeIntentPathCache IntentPaths,
    string SymbolTemplateId,
    ScopeRdbOffset RdbOffset,
    IReadOnlyList<ConflictAlertDto> StarsConflicts,
    string? HoveredCallsign = null,
    string? VciHoveredCallsign = null,
    IReadOnlySet<string>? LocalDwellLockedCallsigns = null,
    bool ShowTopDown = false,
    IReadOnlySet<string>? LocalPtlCallsigns = null,
    bool LensPath = false,
    IReadOnlySet<string>? LensPathCallsigns = null,
    NavigationDatabase? NavDb = null,
    bool LensQueue = false,
    string? QueueHoveredCallsign = null,
    bool LensCheckIn = false,
    IReadOnlyList<EramCrrGroupHubDto>? CrrGroups = null,
    IReadOnlySet<string>? HiddenCallsigns = null,
    bool SyncLeaderDirection = false,
    IReadOnlyDictionary<string, SKPoint>? DeconflictOffsets = null,
    IReadOnlyList<ConflictAlertDto>? EramConflicts = null,
    ScopeTextMetrics? EramMetrics = null,
    string UnownedTemplateId = ScopeTemplates.EramId,
    IReadOnlyList<RundownRow>? RundownRows = null,
    SKPoint? RundownOrigin = null,
    ScopeTextMetrics? EramLdbMetrics = null,
    ScopeTextMetrics? EramRdbMetrics = null
)
{
    /// <summary>ERAM's target altitude limits (CRC's ALT LIM TARGETS) the frame filters ERAM targets by.</summary>
    public EramAltitudeLimits EramTargetAltitudeLimits { get; init; } = EramAltitudeLimits.Default;

    /// <summary>ERAM's limited data block altitude limits (CRC's ALT LIM LDBS) the frame filters ERAM LDBs by.</summary>
    public EramAltitudeLimits EramLdbAltitudeLimits { get; init; } = EramAltitudeLimits.Default;

    /// <summary>ERAM's RADAR FILTER toggles, which re-admit ERAM targets, histories and LDBs past the altitude limits.</summary>
    public EramRadarFilters EramRadarFilters { get; init; }

    /// <summary>The four-digit beacon codes the QB code list holds, which SELECT BEACON, PR LDB and UNP LDB act on.</summary>
    public IReadOnlyList<string> EramBeaconCodes { get; init; } = [];

    /// <summary>
    /// The text metrics a track resolved to <paramref name="templateId"/> lays out its block at <paramref name="level"/> with:
    /// for an ERAM-template track its FONT kind's (<see cref="EramFontSizes.KindOf"/>), <see cref="EramMetrics"/> for an FDB and
    /// <see cref="EramLdbMetrics"/> (else <see cref="EramMetrics"/>) for an LDB, else <see cref="Metrics"/>; <see cref="Metrics"/>
    /// for any other track.
    /// </summary>
    public ScopeTextMetrics MetricsFor(string templateId, ScopeBlockLevel level)
    {
        if (templateId != ScopeTemplates.EramId)
        {
            return Metrics;
        }

        ScopeTextMetrics fdb = EramMetrics ?? Metrics;
        return (EramFontSizes.KindOf(level) == EramFontKind.Ldb) ? (EramLdbMetrics ?? fdb) : fdb;
    }

    /// <summary>
    /// The text metrics the CRR readout (ERAM's RDB) of a track resolved to <paramref name="templateId"/> lays out with:
    /// <see cref="EramRdbMetrics"/> (else <see cref="EramMetrics"/>, else <see cref="Metrics"/>) for an ERAM-template track,
    /// <see cref="Metrics"/> for any other.
    /// </summary>
    public ScopeTextMetrics RdbMetricsFor(string templateId) =>
        (templateId == ScopeTemplates.EramId) ? (EramRdbMetrics ?? EramMetrics ?? Metrics) : Metrics;
}

/// <summary>
/// One frame's conflict reads: the callsigns whose ERAM block flashes (<see cref="ScopeEramConflictGate.FlashingCallsigns"/>) and
/// each shown ERAM pair member's ring radius in NM, and the STARS pair each member of a shown STARS pair draws.
/// </summary>
/// <param name="EramFlashing">The callsigns whose ERAM block flashes for the viewer.</param>
/// <param name="EramRingNm">
/// The ERAM conflict ring radius of each member of a pair the viewer is shown, an MCI pair's Mode C intruder excepted, by callsign.
/// </param>
/// <param name="StarsPairs">
/// The STARS pair each callsign draws for the viewer (<see cref="ScopeStarsConflictGate.ShownPairs"/>); a callsign absent is in no
/// pair the viewer is shown.
/// </param>
internal sealed record ScopeConflictSets(
    IReadOnlySet<string> EramFlashing,
    IReadOnlyDictionary<string, double> EramRingNm,
    IReadOnlyDictionary<string, ConflictAlertDto> StarsPairs
);

/// <summary>One track as the frame draws it: its symbol's screen point and its block laid out at its placed position.</summary>
/// <param name="Aircraft">The track.</param>
/// <param name="Symbol">Screen point of the position symbol.</param>
/// <param name="Block">The block's one layout, placed in screen coordinates; drawing and hit-testing both read it.</param>
/// <param name="IsSelected">Whether the track is selected.</param>
/// <param name="BlockColor">The block's colour role, as the presenter decided it.</param>
/// <param name="IsStale">Whether the track is a coasting live-traffic shadow, drawn at half alpha.</param>
/// <param name="Tint">The RPO tint that applies to the track, as the presenter decided it; it colours the symbol.</param>
/// <param name="VectorEnd">Screen point the vector line from the symbol ends at, or null when the track draws none.</param>
/// <param name="History">Screen points of the history dots, oldest first; null or empty when the track draws none.</param>
/// <param name="Rings">
/// The track's J-ring, cone, DRI halo, ATPA cone and conflict ring in screen points; <see cref="ScopeRingShapes.None"/> for none.
/// </param>
/// <param name="Level">The block level the track was presented at.</param>
/// <param name="ShowsLeader">Whether the block draws its leader, as the presenter decided it.</param>
/// <param name="Dwelled">
/// Whether the pointer dwells on the track or it is dwell-locked; a ground target's block keeps its <see cref="ScopeBlockLevel.Ground"/>
/// level then, so this carries its dwell.
/// </param>
/// <param name="IntentPath">The track's pilot-lens intent path in screen points, or null when it draws none.</param>
/// <param name="QueueBadge">
/// The track's pilot-lens queued-commands badge, or null when the overlay is off or the aircraft has no pending command.
/// </param>
/// <param name="CheckInTag">
/// The track's pilot-lens check-in tag (<see cref="ScopeCheckIn.LabelOf"/>), or null when the overlay is off or the track
/// has no mark.
/// </param>
public sealed record ScopeTrack(
    AircraftModel Aircraft,
    SKPoint Symbol,
    ScopeBlockLayout Block,
    bool IsSelected,
    ScopeBlockColor BlockColor,
    bool IsStale,
    ScopeTintRole Tint,
    SKPoint? VectorEnd,
    IReadOnlyList<SKPoint>? History,
    ScopeRingShapes Rings,
    ScopeBlockLevel Level,
    bool ShowsLeader,
    bool Dwelled,
    ScopeIntentPath? IntentPath,
    ScopeQueueBadgeView? QueueBadge,
    string? CheckInTag
)
{
    /// <summary>How far the dwell box sits outside the text bounds (CRC <c>FdbRenderObject</c>: the fields rect inflated 2 px).</summary>
    public const float DwellBoxInflatePx = 2f;

    /// <summary>
    /// Whether the block is dwelled (hovered or dwell-locked): drawn on top, without the stale alpha, with its dwell box. A
    /// Dwell block always is; a ground target's block is while its level stays Ground.
    /// </summary>
    public bool IsDwelled => Dwelled;

    /// <summary>
    /// Whether the block is dwell-locked, by the instructor on this scope or by the student's CRC: the pick tier above a plain
    /// block (<see cref="ScopeFrame.IndicatorPickAt"/>). A pointer hover alone does not set it, as CRC's move walk resets the
    /// dwell first.
    /// </summary>
    public bool IsDwellLocked { get; init; }

    /// <summary>
    /// Whether the track is a live-traffic shadow — a target the sim does not own — whose symbol outline draws dashed.
    /// </summary>
    public bool IsShadow { get; init; }

    /// <summary>
    /// Whether ERAM's target altitude limits hide the track's target (<see cref="EramAltitudeFilter.ShowsTarget"/>): its glyph is
    /// not drawn and no hit finds it, and it carries no history, vector, rings, intent path, queue badge or check-in tag.
    /// </summary>
    public bool TargetHidden { get; init; }

    /// <summary>
    /// Whether ERAM's LDB altitude limits hide the track's limited data block (<see cref="EramAltitudeFilter.ShowsLdb"/>): it
    /// lays out no block, as a hidden block does, and joins no deconfliction.
    /// </summary>
    public bool LdbHidden { get; init; }

    /// <summary>
    /// The track's range data block (<see cref="ScopeCrrReadout"/>), or null when its block is no FDB-level ERAM block or its
    /// aircraft is in no existing CRR group, or while the block is hidden.
    /// </summary>
    public ScopeCrrReadoutView? CrrReadout { get; init; }

    /// <summary>
    /// The offset from <see cref="Symbol"/> the block was placed at, whatever placed it there: a drag starts from it, so a block
    /// the student's leader direction drew does not jump when it is first moved.
    /// </summary>
    public SKPoint BlockOffset { get; init; }

    /// <summary>
    /// Whether the track's block draws in the ERAM look (it resolved to the ERAM template): its block in yellow, its text at the
    /// ERAM text's row pitch and its leader ending off the block's text box.
    /// </summary>
    public bool EramLook { get; init; }

    /// <summary>
    /// The ERAM FONT kind an ERAM-look track's block and lens text draw at (<see cref="EramFontSizes.KindOf"/> of its level);
    /// FDB for any other track, which ignores it.
    /// </summary>
    public EramFontKind EramFont { get; init; }

    /// <summary>
    /// Whether the track's symbol draws in the ERAM look (its symbol template, the profile's, resolved to ERAM's
    /// whatever the datablock): its target glyph and track-position symbol (<see cref="EramSymbols"/>) in place of the circle, its
    /// history as glyphs and its leader from 6 px out.
    /// </summary>
    public bool EramSymbolLook { get; init; }

    /// <summary>The target glyph and track-position symbol an ERAM-symbol track draws; empty for any other.</summary>
    public EramSymbolState EramSymbols { get; init; }

    /// <summary>
    /// The target glyph of each <see cref="History"/> sample, oldest first, null for a sample drawn without one (taken while
    /// coasting); null for a track not in the ERAM look.
    /// </summary>
    public IReadOnlyList<EramTargetGlyph?>? HistoryGlyphs { get; init; }

    /// <summary>
    /// The block's row pitch (baseline to baseline) for an ERAM-look track, where its full block's leader meets the third row
    /// (<see cref="ScopeRenderer.LeaderEnd"/>); 0 for any other.
    /// </summary>
    public float EramRowPitch { get; init; }

    /// <summary>The text bounds inflated <see cref="DwellBoxInflatePx"/>; the hover hit-test and the emphasis both read it.</summary>
    public SKRect DwellBox
    {
        get
        {
            SKRect box = Block.TextBounds;
            box.Inflate(DwellBoxInflatePx, DwellBoxInflatePx);
            return box;
        }
    }
}

/// <summary>
/// What the pointer hovers: the track whose block it dwells, the track whose VCI it previews, or the track whose queued-commands
/// badge it is on; at most one is set.
/// </summary>
/// <param name="Dwelled">The aircraft whose block the pointer dwells on, or null.</param>
/// <param name="VciPreviewed">The aircraft whose VCI cell the pointer is on, or null.</param>
/// <param name="QueueHovered">The aircraft whose queued-commands badge the pointer is on, or null.</param>
public readonly record struct ScopeHoverHit(AircraftModel? Dwelled, AircraftModel? VciPreviewed, AircraftModel? QueueHovered);

/// <summary>An ERAM direct-action indicator a left press picks ahead of the block fields: whose it is and the action it runs.</summary>
/// <param name="Aircraft">The aircraft whose indicator the press is on.</param>
/// <param name="Action"><see cref="ScopeFieldAction.ToggleHsf"/> or <see cref="ScopeFieldAction.ToggleVci"/>.</param>
public readonly record struct ScopeIndicatorPick(AircraftModel Aircraft, ScopeFieldAction Action);

/// <summary>A field a point landed on, and whose block it is.</summary>
public sealed record ScopeFieldHit(AircraftModel Aircraft, FieldRect Field);

/// <summary>
/// One scope frame's tracks, each block laid out once on the UI thread. The renderer draws from it and the canvas
/// hit-tests against it, so the two can never disagree about where a field is.
/// </summary>
/// <param name="TemplateId">The scope's picked template id (a template id, or <see cref="ScopeTemplates.MixedId"/>, resolved per track).</param>
/// <param name="Tracks">Tracks in draw order: the last one is drawn on top.</param>
public sealed partial record ScopeFrame(string TemplateId, IReadOnlyList<ScopeTrack> Tracks)
{
    /// <summary>How near a symbol a click must land to hit it.</summary>
    public const float TargetHitRadiusPx = 28f;

    /// <summary>How near a symbol the pointer must be to dwell its track (CRC <c>ViewDataBlocks.GetDataBlockByPosition</c>).</summary>
    public const float DwellSymbolRadiusPx = 8f;

    /// <summary>How far a queued-commands badge's hover box sits outside its text box, on every side.</summary>
    private const float QueueBadgeHoverInflatePx = 3f;

    /// <summary>How near the MVA floor an altitude reads as at it.</summary>
    private const int MvaAtBandFt = 100;

    /// <summary>
    /// The template a track nobody owns draws with under <see cref="ScopeTemplates.MixedId"/>
    /// (<see cref="ScopeFrameInput.UnownedTemplateId"/>).
    /// </summary>
    public string UnownedTemplateId { get; init; } = ScopeTemplates.EramId;

    /// <summary>
    /// The template the target symbols, the pinned markers and the conflict ring follow (<see cref="ScopeFrameInput.SymbolTemplateId"/>):
    /// the profile's own, which the datablock setting leaves alone.
    /// </summary>
    public required string SymbolTemplateId { get; init; }

    /// <summary>
    /// The RUNDOWN overlay this frame draws at its origin (<see cref="ScopeFrameInput.RundownRows"/>,
    /// <see cref="ScopeFrameInput.RundownOrigin"/>).
    /// </summary>
    public ScopeRundownList Rundown { get; init; } = ScopeRundownList.Empty;

    /// <summary>The template <paramref name="ac"/> draws with in this frame (<see cref="ScopeOwnerKind.Resolve"/>).</summary>
    public string TemplateIdOf(AircraftModel ac) => ScopeOwnerKind.Resolve(TemplateId, ac, UnownedTemplateId);

    /// <summary>
    /// Lays every track out for this frame, reading the blink phase from <see cref="MapBlink"/> once so the whole frame
    /// shares one phase. Each block sits where <see cref="PlaceBlock"/> puts it; dwelled tracks come last, so they draw on top
    /// and hit-test first: the dwell-locked ones, then the hovered one.
    /// </summary>
    public static ScopeFrame Build(ScopeFrameInput input)
    {
        bool flashOn = MapBlink.IsOn;
        var byCallsign = new Dictionary<string, AircraftModel>(StringComparer.Ordinal);
        foreach (AircraftModel ac in input.Aircraft)
        {
            byCallsign.TryAdd(ac.Callsign, ac);
        }

        var conflicts = new ScopeConflictSets(
            ScopeEramConflictGate.FlashingCallsigns(input.EramConflicts, input.Display.Viewer),
            EramRingRadii(input, byCallsign),
            ScopeStarsConflictGate.ShownPairs(input.StarsConflicts, input.Display.Viewer)
        );
        var tracks = new List<ScopeTrack>(input.Aircraft.Count);
        var locked = new List<ScopeTrack>();
        var hovered = new List<ScopeTrack>();
        foreach (AircraftModel ac in input.Aircraft)
        {
            ScopeTrack track = BuildTrack(input, byCallsign, ac, flashOn, conflicts);
            if (!track.IsDwelled)
            {
                tracks.Add(track);
            }
            else
            {
                (IsHovered(ac, input) ? hovered : locked).Add(track);
            }
        }

        tracks.AddRange(locked);
        tracks.AddRange(hovered);
        input.IntentPaths.Sweep();
        return new ScopeFrame(input.TemplateId, tracks)
        {
            UnownedTemplateId = input.UnownedTemplateId,
            SymbolTemplateId = input.SymbolTemplateId,
            Rundown = ScopeRundownList.Layout(input.RundownRows ?? [], input.Metrics, flashOn, input.RundownOrigin ?? ScopeRundownList.DefaultOrigin),
        };
    }

    /// <summary>
    /// The one place a track's block level is chosen: <see cref="ScopeBlockLevel.Ground"/> for a ground target
    /// (<see cref="IsGroundTarget"/>), dwelled or not; else Limited for an unlinked live-traffic shadow (<see cref="IsUnlinkedBlock"/>),
    /// dwelled or in a conflict or not; else <see cref="ScopeBlockLevel.Dwell"/> while it is <paramref name="dwelled"/> (hovered, or
    /// <see cref="IsDwellLockedTrack"/>); else Full for the viewer's own track and for every track when there is no viewer, and for a
    /// track a conflict pair forces Full (<see cref="IsForcedFullForConflict"/>) or, on a
    /// STARS-template block, a pending point-out does (<see cref="IsForcedFullForPointout"/>), so its <c>PO</c> always shows; else
    /// the others' level for the track's template (<see cref="OthersLevelFor"/>), drawn Full for an associated STARS track while
    /// the beacon code readout is held (<see cref="BeaconReadoutLevel"/>).
    /// </summary>
    private static ScopeBlockLevel LevelFor(AircraftModel ac, string templateId, ScopeFrameInput input, bool dwelled, ScopeConflictSets conflicts)
    {
        if (IsGroundTarget(ac, templateId, input))
        {
            return ScopeBlockLevel.Ground;
        }

        if (IsUnlinkedBlock(ac, templateId))
        {
            return ScopeBlockLevel.Limited;
        }

        if (dwelled)
        {
            return ScopeBlockLevel.Dwell;
        }

        ScopeViewer viewer = input.Display.Viewer;
        if (IsOwnTrack(ac, viewer) || IsForcedFullForConflict(ac, templateId, input.Alerts, conflicts) || IsForcedFullForPointout(ac, templateId))
        {
            return ScopeBlockLevel.Full;
        }

        return BeaconReadoutLevel(ac, templateId, input.Display, OthersLevelFor(templateId, input.OthersLevel));
    }

    /// <summary>
    /// The others' level while the STARS beacon code readout is held (CRC: partial blocks forced Full): an associated track's
    /// (<see cref="AircraftModel.HasFlightPlan"/>) block drawn with the STARS template draws Full; an unassociated track keeps
    /// <paramref name="others"/>, as does every block while the readout is let go.
    /// </summary>
    private static ScopeBlockLevel BeaconReadoutLevel(AircraftModel ac, string templateId, ScopeDisplayOptions display, ScopeBlockLevel others) =>
        (display.BeaconReadout && (templateId == ScopeTemplates.StarsId) && ac.HasFlightPlan) ? ScopeBlockLevel.Full : others;

    /// <summary>
    /// Whether <paramref name="ac"/> draws as an unlinked track (<see cref="AircraftModel.IsUnlinkedShadow"/>, docs/live-traffic.md):
    /// on a STARS-template block the Limited block (beacon code, Mode C, ident), on an ERAM-template block the beacon LDB. A
    /// EuroScope tag keeps its level.
    /// </summary>
    private static bool IsUnlinkedBlock(AircraftModel ac, string templateId) =>
        ac.IsUnlinkedShadow && (templateId is ScopeTemplates.StarsId or ScopeTemplates.EramId);

    /// <summary>
    /// Whether a pending point-out (<see cref="AircraftCommandApplicability.HasPendingPointout"/>) draws <paramref name="ac"/>'s
    /// block Full, so the block's steady yellow always carries its <c>PO</c>: only on a block drawn with the STARS template. An ERAM
    /// or EuroScope block shows no mark and keeps its others' level.
    /// </summary>
    private static bool IsForcedFullForPointout(AircraftModel ac, string templateId) =>
        (templateId == ScopeTemplates.StarsId) && AircraftCommandApplicability.HasPendingPointout(ac);

    /// <summary>
    /// Whether a conflict draws <paramref name="ac"/>'s block Full, so its CA field or whole-block flash shows, while conflict
    /// alerts are on: a block drawn with the ERAM template in an ERAM pair the viewer's gate shows it as flashing (a Mode C
    /// intruder is not) or in an unsuppressed STARS pair the viewer is shown, since its Full block carries the CA line; any other
    /// block in any STARS pair the viewer is shown, so a suppressed pair's steady, dimmed CA line shows.
    /// </summary>
    private static bool IsForcedFullForConflict(AircraftModel ac, string templateId, ScopeAlertOptions alerts, ScopeConflictSets conflicts)
    {
        if (!alerts.ShowConflictAlerts)
        {
            return false;
        }

        bool inEramConflict = conflicts.EramFlashing.Contains(ac.Callsign);
        ConflictAlertDto? starsPair = conflicts.StarsPairs.GetValueOrDefault(ac.Callsign);
        return (templateId == ScopeTemplates.EramId)
            ? (inEramConflict || ((starsPair is not null) && !starsPair.Suppressed))
            : (starsPair is not null);
    }

    /// <summary>
    /// Whether <paramref name="ac"/> is drawn with the ERAM template and dwell-locked, by the instructor on this scope
    /// (<see cref="ScopeFrameInput.LocalDwellLockedCallsigns"/>) or by the student's CRC for the viewer's ERAM sector. A track
    /// is dwelled while the pointer dwells on it or it is locked.
    /// </summary>
    private static bool IsDwellLockedTrack(AircraftModel ac, string templateId, ScopeFrameInput input) =>
        (templateId == ScopeTemplates.EramId)
        && ((input.LocalDwellLockedCallsigns?.Contains(ac.Callsign) ?? false) || EramDwellLock.IsDwellLocked(ac, input.Display.Viewer));

    /// <summary>
    /// Whether <paramref name="ac"/> is a ground target: on the ground while top-down mode is on, drawn with the STARS or ERAM
    /// template (EuroScope keeps its ordinary tag). An airborne aircraft below the display floor is not one.
    /// </summary>
    private static bool IsGroundTarget(AircraftModel ac, string templateId, ScopeFrameInput input) =>
        input.ShowTopDown && ac.IsOnGround && (templateId is ScopeTemplates.StarsId or ScopeTemplates.EramId);

    /// <summary>Whether <paramref name="ac"/> counts as the viewer's own: every track does with no viewer.</summary>
    private static bool IsOwnTrack(AircraftModel ac, ScopeViewer viewer) => !EramColumn0.HasViewer(viewer) || EramColumn0.IsViewersTrack(ac, viewer);

    /// <summary>
    /// The track's vector end, when its ownership draws one (<see cref="ScopeTrackLayers.ShowsVector"/>) or it carries a
    /// PTL (<see cref="ScopeFrameInput.LocalPtlCallsigns"/>); else null.
    /// </summary>
    private static SKPoint? VectorEndFor(AircraftModel ac, ScopeFrameInput input) =>
        (
            ScopeTrackLayers.ShowsVector(input.VectorOwnership, IsOwnTrack(ac, input.Display.Viewer))
            || (input.LocalPtlCallsigns?.Contains(ac.Callsign) == true)
        )
            ? ScopeTrackLayers.VectorEnd(ac, input.VectorMinutes, input.Viewport)
            : null;

    /// <summary>
    /// The block level <paramref name="othersLevel"/> gives a track drawn with <paramref name="templateId"/>: <c>partial</c>
    /// is ERAM's Partial (its LDB) and STARS' Limited, and leaves EuroScope, which has no collapsed lines, Full; any other
    /// word is Full.
    /// </summary>
    private static ScopeBlockLevel OthersLevelFor(string templateId, string othersLevel)
    {
        if (othersLevel != Profiles.ScopeProfile.OthersPartial)
        {
            return ScopeBlockLevel.Full;
        }

        return templateId switch
        {
            ScopeTemplates.EramId => ScopeBlockLevel.Partial,
            ScopeTemplates.StarsId => ScopeBlockLevel.Limited,
            _ => ScopeBlockLevel.Full,
        };
    }

    private static bool IsHovered(AircraftModel ac, ScopeFrameInput input) =>
        string.Equals(ac.Callsign, input.HoveredCallsign, StringComparison.Ordinal);

    private static ScopeTrack BuildTrack(
        ScopeFrameInput input,
        Dictionary<string, AircraftModel> byCallsign,
        AircraftModel ac,
        bool flashOn,
        ScopeConflictSets conflicts
    )
    {
        bool isSelected = ReferenceEquals(ac, input.Selected);
        string templateId = ScopeOwnerKind.Resolve(input.TemplateId, ac, input.UnownedTemplateId);
        string symbolTemplateId = ScopeOwnerKind.Resolve(input.SymbolTemplateId, ac, input.UnownedTemplateId);
        AircraftModel? atpaLead = Peer(byCallsign, ac.AtpaLeadCallsign);
        EramAltitudeVerdict altitudeLimits = EramAltitudeVerdictFor(ac, templateId, symbolTemplateId, input, conflicts);
        bool hidden = (altitudeLimits.LdbHidden) || IsBlockHidden(input, ac, isSelected);
        bool locked = IsDwellLockedTrack(ac, templateId, input);
        bool dwelled = (IsHovered(ac, input) || locked) && !hidden;
        bool inEramConflict = conflicts.EramFlashing.Contains(ac.Callsign);
        ConflictAlertDto? starsPair = conflicts.StarsPairs.GetValueOrDefault(ac.Callsign);
        var presenterInput = new TrackPresenterInput(
            ac,
            templateId,
            atpaLead,
            Peer(byCallsign, (starsPair is null) ? null : ScopeStarsConflictGate.PeerOf(starsPair, ac.Callsign)),
            flashOn,
            isSelected,
            input.Alerts,
            input.Display,
            MvaRelationFor(ac, input.Display.ShowMvaAltitudeTint, input.MvaFacilityId),
            input.HighlightedCallsigns.Contains(ac.Callsign),
            starsPair,
            LevelFor(ac, templateId, input, dwelled, conflicts),
            VciPreview: string.Equals(ac.Callsign, input.VciHoveredCallsign, StringComparison.Ordinal),
            InEramConflict: inEramConflict
        );
        TrackPresentation presentation = TrackPresenter.Present(presenterInput);
        ScopeBlockLayout atOrigin = DatablockTemplate.Layout(presentation, input.MetricsFor(templateId, presentation.Level));
        (float sx, float sy) = input.Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
        var seed = new ScopeBlockSeed(input, ac, atOrigin, new SKPoint(sx, sy), hidden, templateId) { Level = presentation.Level };
        (ScopeBlockLayout placed, SKPoint offset) = PlaceBlock(seed);
        var track = new ScopeTrack(
            ac,
            new SKPoint(sx, sy),
            WithVciCellForViewer(placed, input.Display.Viewer),
            isSelected,
            presentation.BlockColor,
            ac.LiveTrafficStale,
            presentation.Tint,
            VectorEndFor(ac, input),
            HistoryFor(ac, input, altitudeLimits),
            RingsFor(ac, input, AtpaConeLead(ac, input.Alerts, atpaLead), offset) with
            {
                ConflictRing = ConflictRingFor(ac, symbolTemplateId, input, conflicts),
            },
            presentation.Level,
            presentation.ShowsLeader && !hidden,
            dwelled,
            IntentPathFor(ac, input, isSelected),
            QueueBadgeFor(ac, input.MetricsFor(templateId, presentation.Level), input, sx, sy),
            CheckInTagFor(ac, input)
        )
        {
            IsDwellLocked = locked,
            IsShadow = ac.IsLiveTraffic,
            TargetHidden = altitudeLimits.TargetHidden,
            LdbHidden = altitudeLimits.LdbHidden,
            BlockOffset = offset,
            CrrReadout =
                (!hidden) && (CrrReadoutFor(ac, templateId, presentation.Level, input) is { } crr)
                    ? ScopeCrrReadout.Place(crr, new SKPoint(sx, sy), offset, input.RdbMetricsFor(templateId), input.RdbOffset)
                    : null,
        };
        return WithEramLook(WithoutHiddenTarget(track), templateId, symbolTemplateId, input);
    }

    // With no viewer ERAM sector the VCI can never light, so its cell takes no hover.
    private static ScopeBlockLayout WithVciCellForViewer(ScopeBlockLayout placed, ScopeViewer viewer) =>
        EramDwellLock.HasEramSector(viewer) ? placed : placed with { VciCell = null };

    // The track's history samples, none while ERAM's altitude limits hide its history.
    private static IReadOnlyList<SKPoint>? HistoryFor(AircraftModel ac, ScopeFrameInput input, EramAltitudeVerdict altitudeLimits) =>
        altitudeLimits.HistoryHidden ? null : ScopeTrackLayers.HistoryDots(ac, input.HistoryCount, input.Viewport);

    // A target ERAM's altitude limits hide takes its vector, rings, conflict ring and pilot-lens layers with it.
    private static ScopeTrack WithoutHiddenTarget(ScopeTrack track) =>
        track.TargetHidden
            ? track with
            {
                VectorEnd = null,
                Rings = ScopeRingShapes.None,
                IntentPath = null,
                QueueBadge = null,
                CheckInTag = null,
            }
            : track;

    /// <summary>
    /// What ERAM's altitude limits (<see cref="ScopeFrameInput.EramTargetAltitudeLimits"/>,
    /// <see cref="ScopeFrameInput.EramLdbAltitudeLimits"/>) hide of <paramref name="ac"/> (<see cref="EramAltitudeFilter"/>):
    /// nothing for the selected track or with no viewer. A track counts as having a full data block when it draws one at its
    /// undwelled level, or a handoff or point-out coordinates it with the viewer; it is in conflict when its ERAM block flashes
    /// or the viewer is shown its ERAM pair.
    /// </summary>
    private static EramAltitudeVerdict EramAltitudeVerdictFor(
        AircraftModel ac,
        string templateId,
        string symbolTemplateId,
        ScopeFrameInput input,
        ScopeConflictSets conflicts
    )
    {
        ScopeViewer viewer = input.Display.Viewer;
        if (ReferenceEquals(ac, input.Selected) || (!EramColumn0.HasViewer(viewer)))
        {
            return default;
        }

        ScopeBlockLevel level = LevelFor(ac, templateId, input, dwelled: false, conflicts);
        bool hasFdb = (level is not (ScopeBlockLevel.Limited or ScopeBlockLevel.Partial)) || EramAltitudeFilter.IsCoordinatedWithViewer(ac, viewer);
        bool inConflict = conflicts.EramFlashing.Contains(ac.Callsign) || conflicts.EramRingNm.ContainsKey(ac.Callsign);
        var subject = new EramFilterSubject(
            EramAltitudeInput.EramReportedAltitude(ac),
            hasFdb,
            inConflict,
            EramAltitudeFilter.IsPrimary(EramSymbolState.SteadyTargetOf(ac)),
            ac.EramIsCorrelated,
            IsBeaconSelected(ac, input.EramBeaconCodes)
        );
        var settings = new EramFilterSettings(input.EramTargetAltitudeLimits, input.EramLdbAltitudeLimits, input.EramRadarFilters);
        return EramAltitudeFilter.Verdict(subject, symbolTemplateId == ScopeTemplates.EramId, templateId == ScopeTemplates.EramId, settings);
    }

    /// <summary>
    /// Whether the QB code list (<paramref name="codes"/>) holds <paramref name="ac"/>'s four-digit beacon code: never while its
    /// transponder does not reply (standby or off), as CRC's target then has no beacon code.
    /// </summary>
    private static bool IsBeaconSelected(AircraftModel ac, IReadOnlyList<string> codes) =>
        (codes.Count > 0)
        && (!AircraftTransponder.IsNotReplyingMode(ac.TransponderMode))
        && (codes.Contains(ac.BeaconCode.ToString("0000", CultureInfo.InvariantCulture)));

    /// <summary>
    /// <paramref name="track"/> with its block in the ERAM look when it resolved to the ERAM template
    /// (<paramref name="templateId"/>), with its block's FONT kind and row pitch, and its symbol in the ERAM look when its symbol template
    /// (<paramref name="symbolTemplateId"/>) resolved to it: its glyph and track symbol at its level and the glyph of each of its
    /// newest HIST history samples (<see cref="EramHistoryGlyphs"/>); a track drawing no ERAM symbol has its history record
    /// forgotten, so a return to it seeds afresh.
    /// </summary>
    private static ScopeTrack WithEramLook(ScopeTrack track, string templateId, string symbolTemplateId, ScopeFrameInput input)
    {
        ScopeTrack looked =
            (templateId == ScopeTemplates.EramId)
                ? track with
                {
                    EramLook = true,
                    EramFont = EramFontSizes.KindOf(track.Level),
                    EramRowPitch = input.MetricsFor(templateId, track.Level).LineHeight,
                }
                : track;
        if (symbolTemplateId != ScopeTemplates.EramId)
        {
            EramHistoryGlyphs.Forget(track.Aircraft);
            return looked;
        }

        var symbols = EramSymbolState.Of(track.Aircraft, track.Level);
        return looked with
        {
            EramSymbolLook = true,
            EramSymbols = symbols,
            HistoryGlyphs = EramHistoryGlyphs.For(track.Aircraft, input.HistoryCount, symbols.Target),
        };
    }

    /// <summary>The range data block's text and colour for <paramref name="ac"/>, or null (<see cref="ScopeCrrReadout.Content"/>).</summary>
    private static (string Text, SKColor Color)? CrrReadoutFor(AircraftModel ac, string templateId, ScopeBlockLevel level, ScopeFrameInput input) =>
        input.CrrGroups is { Count: > 0 } groups ? ScopeCrrReadout.Content(ac, templateId, level, groups) : null;

    /// <summary>
    /// The check-in tag of <paramref name="ac"/> while the lens check-in draws (<see cref="ScopeFrameInput.LensCheckIn"/>):
    /// the label of its mark as the frame's viewer sees it; else, or when it has no mark, null.
    /// </summary>
    private static string? CheckInTagFor(AircraftModel ac, ScopeFrameInput input) =>
        input.LensCheckIn ? ScopeCheckIn.LabelOf(ScopeCheckIn.StateOf(ac, input.Display.Viewer), ac.PendingPilotRequest) : null;

    /// <summary>
    /// The queued-commands badge of <paramref name="ac"/> while the lens queue draws (<see cref="ScopeFrameInput.LensQueue"/>)
    /// and the aircraft has a pending line (<see cref="ScopeQueueBadge.PendingLines"/>); else null. Its text box sits below-left
    /// of the symbol at (<paramref name="sx"/>, <paramref name="sy"/>), measured with <paramref name="metrics"/>, the metrics the
    /// track's block lays out with, as its text draws in the track's font.
    /// </summary>
    private static ScopeQueueBadgeView? QueueBadgeFor(AircraftModel ac, ScopeTextMetrics metrics, ScopeFrameInput input, float sx, float sy)
    {
        if (!input.LensQueue)
        {
            return null;
        }

        IReadOnlyList<string> lines = ScopeQueueBadge.PendingLines(ac.PendingCommands);
        if (lines.Count == 0)
        {
            return null;
        }

        string text = lines.Count.ToString(CultureInfo.InvariantCulture);
        float right = sx - ScopeQueueBadge.SymbolGapPx;
        float top = sy + ScopeQueueBadge.SymbolGapPx;
        var rect = new SKRect(right - metrics.Measure(text), top, right, top + metrics.Size);
        bool hovered = string.Equals(ac.Callsign, input.QueueHoveredCallsign, StringComparison.Ordinal);
        return new ScopeQueueBadgeView(lines.Count, lines, rect, hovered);
    }

    /// <summary>
    /// The intent path of <paramref name="ac"/> while the lens path draws (<see cref="ScopeFrameInput.LensPath"/>) and the
    /// track is selected or toggled on (<see cref="ScopeFrameInput.LensPathCallsigns"/>); else null. Through the canvas's
    /// cache (<see cref="ScopeFrameInput.IntentPaths"/>).
    /// </summary>
    private static ScopeIntentPath? IntentPathFor(AircraftModel ac, ScopeFrameInput input, bool isSelected) =>
        (input.LensPath && (isSelected || (input.LensPathCallsigns?.Contains(ac.Callsign) == true)))
            ? input.IntentPaths.PathFor(ac, input.NavDb, input.Viewport)
            : null;

    /// <summary>
    /// The ring layer of <paramref name="ac"/>: its placed rings (<see cref="ScopeFrameInput.LocalRings"/>) and its ATPA cone
    /// toward <paramref name="atpaLead"/>, null when the cone's toggle is off or the lead is not drawn
    /// (<see cref="AtpaConeLead"/>); the J-ring's label sits opposite the leader (<paramref name="leaderOffset"/>).
    /// </summary>
    private static ScopeRingShapes RingsFor(AircraftModel ac, ScopeFrameInput input, AircraftModel? atpaLead, SKPoint leaderOffset)
    {
        ScopeTrackRings rings = input.LocalRings.GetValueOrDefault(ac.Callsign) ?? ScopeTrackRings.None;
        return ScopeRingGeometry.Shapes(ac, rings, atpaLead, leaderOffset, input.Viewport);
    }

    /// <summary>
    /// The lead <paramref name="ac"/>'s ATPA cone points at: <paramref name="atpaLead"/> while the toggle of the cone's state is
    /// on (MONITOR CONES for a Monitor cone, ALERT CONES for a Warning or Alert one), else null. ATPA DIST plays no part: it
    /// gates the distance text only.
    /// </summary>
    private static AircraftModel? AtpaConeLead(AircraftModel ac, ScopeAlertOptions alerts, AircraftModel? atpaLead)
    {
        bool on = (ac.AtpaConeState == AtpaConeState.Monitor) ? alerts.ShowAtpaMonitorCones : alerts.ShowAtpaAlertCones;
        return on ? atpaLead : null;
    }

    /// <summary>
    /// The conflict ring of <paramref name="ac"/> while conflict alerts are on: on a target whose symbol template
    /// (<paramref name="symbolTemplateId"/>) resolved to ERAM's, in a pair <see cref="ScopeEramConflictGate"/> shows the viewer,
    /// the pair's ring (<see cref="EramRingRadii"/>) while CA RING is on;
    /// else, in a STARS pair the viewer is shown, the 3 NM ring, dimmed while the pair is suppressed, whatever CA RING says (it governs ERAM rings
    /// only); else null.
    /// </summary>
    private static ScopeConflictRing? ConflictRingFor(AircraftModel ac, string symbolTemplateId, ScopeFrameInput input, ScopeConflictSets conflicts)
    {
        if (!input.Alerts.ShowConflictAlerts)
        {
            return null;
        }

        if (
            (symbolTemplateId == ScopeTemplates.EramId)
            && input.Alerts.ShowEramCaRing
            && conflicts.EramRingNm.TryGetValue(ac.Callsign, out double eramNm)
        )
        {
            return ScopeRingGeometry.ConflictRing(ac, eramNm, false, input.Viewport);
        }

        return conflicts.StarsPairs.TryGetValue(ac.Callsign, out ConflictAlertDto? starsPair)
            ? ScopeRingGeometry.ConflictRing(ac, ScopeRingGeometry.StarsConflictRingNm, starsPair.Suppressed, input.Viewport)
            : null;
    }

    /// <summary>
    /// The ERAM conflict ring radius of each member of every pair <see cref="ScopeEramConflictGate"/> shows the viewer but its Mode C
    /// intruder (<see cref="ScopeRingGeometry.EramConflictRingNm"/>, from both members' altitudes); a member not on the scope counts
    /// as above FL230, and a member of several pairs takes the largest.
    /// </summary>
    private static Dictionary<string, double> EramRingRadii(ScopeFrameInput input, Dictionary<string, AircraftModel> byCallsign)
    {
        var radii = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (ConflictAlertDto pair in input.EramConflicts ?? [])
        {
            if (!ScopeEramConflictGate.IsShown(pair, input.Display.Viewer))
            {
                continue;
            }

            double altitudeA = byCallsign.TryGetValue(pair.CallsignA, out AircraftModel? a) ? a.Altitude : double.MaxValue;
            double altitudeB = byCallsign.TryGetValue(pair.CallsignB, out AircraftModel? b) ? b.Altitude : double.MaxValue;
            double nm = ScopeRingGeometry.EramConflictRingNm(altitudeA, altitudeB);
            AddRingUnlessIntruder(radii, pair.CallsignA, nm, pair);
            AddRingUnlessIntruder(radii, pair.CallsignB, nm, pair);
        }
        return radii;
    }

    /// <summary>
    /// Records <paramref name="nm"/> as <paramref name="callsign"/>'s ERAM ring radius, keeping the larger, unless it is the
    /// pair's Mode C intruder, which keeps its normal block and draws no ring (only the tracked side and the list show the pair).
    /// </summary>
    private static void AddRingUnlessIntruder(Dictionary<string, double> radii, string callsign, double nm, ConflictAlertDto pair)
    {
        if (!string.Equals(callsign, pair.IntruderCallsign, StringComparison.Ordinal))
        {
            radii[callsign] = Math.Max(nm, radii.GetValueOrDefault(callsign));
        }
    }

    /// <summary>
    /// The altitude's relation to the MVA floor at <paramref name="ac"/>'s position, or null when the tint does not apply:
    /// it is off, the aircraft is on the ground, established on an approach, or VFR or Unknown rules (MSAW-inhibited).
    /// Where MVA charts overlap, <paramref name="mvaFacilityId"/>'s chart wins; null for none.
    /// </summary>
    internal static MvaRelation? MvaRelationFor(AircraftModel ac, bool showTint, string? mvaFacilityId)
    {
        if (!showTint || ac.IsOnGround || ac.IsEstablishedOnApproach || IsMsawInhibitedRules(ac.FlightRules))
        {
            return null;
        }

        return MvaDatabase.Default.Classify(ac.Position, ac.Altitude, MvaAtBandFt, mvaFacilityId).Relation;
    }

    // VFR and Unknown (SWIM) flight rules take no MVA tint.
    private static bool IsMsawInhibitedRules(string flightRules) =>
        flightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase)
        || flightRules.Equals(AircraftFlightPlan.UnknownRules, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The topmost field under (<paramref name="x"/>, <paramref name="y"/>), or null. A flashing field keeps its reserved rect
    /// in both blink phases; the EuroScope template hit-tests it only while its text shows, as today's tag does.
    /// </summary>
    public ScopeFieldHit? FieldAt(float x, float y)
    {
        bool onlyShownText = TemplateId == ScopeTemplates.EuroScopeId;
        for (int i = Tracks.Count - 1; i >= 0; i--)
        {
            ScopeTrack track = Tracks[i];
            foreach (FieldRect field in track.Block.Fields)
            {
                if ((onlyShownText && (field.Text.Length == 0)) || !field.Rect.Contains(x, y))
                {
                    continue;
                }
                return new ScopeFieldHit(track.Aircraft, field);
            }
        }
        return null;
    }

    /// <summary>The aircraft the pointer at (<paramref name="x"/>, <paramref name="y"/>) dwells on, or null (<see cref="HoverAt"/>).</summary>
    public AircraftModel? DwellAt(float x, float y) => HoverAt(x, y).Dwelled;

    /// <summary>
    /// What the pointer at (<paramref name="x"/>, <paramref name="y"/>) hovers, by CRC's pick precedence, each pass topmost block
    /// first (<c>ViewDataBlocks.HandleMouseMove</c>): within <see cref="DwellSymbolRadiusPx"/> of a symbol dwells its block;
    /// else inside a track's queued-commands badge, inflated <see cref="QueueBadgeHoverInflatePx"/>, shows its pending lines;
    /// else inside a block's VCI cell, inflated as CRC's <c>OnFrequencyIndicatorBounds</c>, previews its VCI, unless a plain
    /// track's cell lies under a dwell-locked block or an HSF indicator takes the point (<see cref="IndicatorsAt"/>); else
    /// inside a block's <see cref="ScopeTrack.DwellBox"/> dwells it. Separate from the click rule (<see cref="BlockAt"/>,
    /// <see cref="TargetAt"/>), save for the VCI it previews, which a left press toggles (<see cref="IndicatorPickAt"/>).
    /// </summary>
    public ScopeHoverHit HoverAt(float x, float y)
    {
        if (SymbolAt(x, y) is { } symbol)
        {
            return new ScopeHoverHit(symbol, null, null);
        }
        if (QueueBadgeAt(x, y) is { } queued)
        {
            return new ScopeHoverHit(null, null, queued);
        }
        if (IndicatorsAt(x, y).Vci is { } vci)
        {
            return new ScopeHoverHit(null, vci, null);
        }
        return new ScopeHoverHit(Topmost(t => t.DwellBox.Contains(x, y)), null, null);
    }

    private AircraftModel? SymbolAt(float x, float y)
    {
        var point = new SKPoint(x, y);
        return Topmost(t => (!t.TargetHidden) && (SKPoint.Distance(t.Symbol, point) <= DwellSymbolRadiusPx));
    }

    private AircraftModel? QueueBadgeAt(float x, float y) => Topmost(t => (t.QueueBadge is { } badge) && QueueHoverBox(badge.Rect).Contains(x, y));

    /// <summary>
    /// The indicator under (<paramref name="x"/>, <paramref name="y"/>), at most one set, by CRC's two pick tiers
    /// (<c>ViewDataBlocks.IsDwelled</c>: a dwell-locked block, then a plain one) and its order within a tier
    /// (<c>PickPrecedenceManager</c>: the HSF indicator, then the on-frequency indicator, then the block's fields). The VCI
    /// owner is the topmost track whose inflated VCI cell holds the point, a plain track's cell skipped where a dwell-locked
    /// track's <see cref="ScopeTrack.DwellBox"/> holds it; then an HSF indicator of a block in that owner's tier or above,
    /// topmost first, takes the point from the VCI. A hover alone ranks nothing, and selection is no tier. Both null off every
    /// VCI cell.
    /// </summary>
    private (AircraftModel? Vci, AircraftModel? Hsf) IndicatorsAt(float x, float y)
    {
        bool underLockedBlock = Tracks.Any(t => t.IsDwellLocked && t.DwellBox.Contains(x, y));
        if (TopmostTrack(t => OwnsVciAt(t, x, y, underLockedBlock)) is not { } owner)
        {
            return (null, null);
        }

        AircraftModel? hsf = Topmost(t => HsfIndicatorWinsAt(t, owner, x, y));
        return (hsf is null) ? (owner.Aircraft, null) : (null, hsf);
    }

    // Whether the track's inflated VCI cell holds the point in a tier it may pick in: a plain track's cell not under a locked
    // block's dwell box.
    private static bool OwnsVciAt(ScopeTrack t, float x, float y, bool underLockedBlock) =>
        (t.Block.VciCell is { } cell) && VciHoverBox(cell).Contains(x, y) && (t.IsDwellLocked || !underLockedBlock);

    // Whether the track's HSF indicator holds the point in the VCI owner's tier or above. A plain owner already implies that no
    // locked dwell box holds the point, so a plain HSF block qualifies with it.
    private static bool HsfIndicatorWinsAt(ScopeTrack t, ScopeTrack owner, float x, float y) =>
        (t.IsDwellLocked || !owner.IsDwellLocked)
        && t.Block.Fields.Any(f =>
            (f.Action == ScopeFieldAction.ToggleHsf) && f.Style.HasFlag(ScopeFieldStyle.HsfIndicator) && f.Rect.Contains(x, y)
        );

    /// <summary>
    /// The ERAM indicator a left press at (<paramref name="x"/>, <paramref name="y"/>) picks ahead of the block fields
    /// (<see cref="IndicatorsAt"/>): an HSF indicator over a VCI cell in the owner's tier or above toggles the HSF; else the VCI
    /// cell, the one <see cref="HoverAt"/> previews, lit or not, toggles the VCI, as CRC picks <c>OnFrequencyIndicatorBounds</c>.
    /// Null near a symbol, on a queued-commands badge (which <see cref="HoverAt"/> ranks first) and off every VCI cell, so the
    /// press goes on to the block.
    /// </summary>
    public ScopeIndicatorPick? IndicatorPickAt(float x, float y)
    {
        if ((SymbolAt(x, y) is not null) || (QueueBadgeAt(x, y) is not null))
        {
            return null;
        }

        (AircraftModel? vci, AircraftModel? hsf) = IndicatorsAt(x, y);
        if (hsf is not null)
        {
            return new ScopeIndicatorPick(hsf, ScopeFieldAction.ToggleHsf);
        }
        return (vci is not null) ? new ScopeIndicatorPick(vci, ScopeFieldAction.ToggleVci) : null;
    }

    private static SKRect QueueHoverBox(SKRect rect) =>
        new(
            rect.Left - QueueBadgeHoverInflatePx,
            rect.Top - QueueBadgeHoverInflatePx,
            rect.Right + QueueBadgeHoverInflatePx,
            rect.Bottom + QueueBadgeHoverInflatePx
        );

    /// <summary>The VCI cell's hover box: CRC's <c>OnFrequencyIndicatorBounds</c>, 5 px out left and down, 3 px up and right.</summary>
    private static SKRect VciHoverBox(SKRect cell) => new(cell.Left - 5f, cell.Top - 3f, cell.Right + 3f, cell.Bottom + 5f);

    private AircraftModel? Topmost(Func<ScopeTrack, bool> hit) => TopmostTrack(hit)?.Aircraft;

    private ScopeTrack? TopmostTrack(Func<ScopeTrack, bool> hit)
    {
        for (int i = Tracks.Count - 1; i >= 0; i--)
        {
            if (hit(Tracks[i]))
            {
                return Tracks[i];
            }
        }
        return null;
    }

    /// <summary>The aircraft whose block (topmost first) contains (<paramref name="x"/>, <paramref name="y"/>), or null.</summary>
    public AircraftModel? BlockAt(float x, float y)
    {
        for (int i = Tracks.Count - 1; i >= 0; i--)
        {
            if (Tracks[i].Block.Bounds.Contains(x, y))
            {
                return Tracks[i].Aircraft;
            }
        }
        return null;
    }

    /// <summary>
    /// The aircraft whose symbol is nearest (<paramref name="x"/>, <paramref name="y"/>) within <see cref="TargetHitRadiusPx"/>,
    /// or null.
    /// </summary>
    public AircraftModel? TargetAt(float x, float y)
    {
        AircraftModel? nearest = null;
        float best = TargetHitRadiusPx;
        foreach (ScopeTrack track in Tracks.Where(t => !t.TargetHidden))
        {
            float dist = SKPoint.Distance(track.Symbol, new SKPoint(x, y));
            if (dist < best)
            {
                best = dist;
                nearest = track.Aircraft;
            }
        }
        return nearest;
    }

    private static AircraftModel? Peer(Dictionary<string, AircraftModel> byCallsign, string? callsign) =>
        string.IsNullOrEmpty(callsign) ? null : byCallsign.GetValueOrDefault(callsign);
}

/// <summary>What the render thread draws one scope frame from. Built on the UI thread; immutable.</summary>
/// <param name="Frame">The laid-out tracks.</param>
/// <param name="VideoMaps">Video maps to draw.</param>
/// <param name="BrightnessLookup">Brightness category ("A" or "B") by map id; a copy the render thread owns.</param>
/// <param name="Brightness">The scope's BRITE groups: the maps by category, the symbols, the blocks, line 4, the alerts and DWELL.</param>
/// <param name="FontSize">Datablock font size the frame was measured with.</param>
/// <param name="Palette">The user's block colours, read from the preferences on the UI thread.</param>
/// <param name="RangeBearingLines">The measure lines taken on the Scope, resolved for this frame.</param>
/// <param name="PendingRangeBearingLine">The half-placed measure line picked on the Scope, to the cursor; null for none.</param>
/// <param name="RblReadoutRects">Each measure readout's placed rect, by slot (0 for the half-placed line).</param>
/// <param name="MinSep">The STARS min-sep pair and its projection; null for none.</param>
/// <param name="Overlays">The feature overlays' data for this frame; null draws none.</param>
public sealed record ScopeRenderSnapshot(
    ScopeFrame Frame,
    IReadOnlyList<VideoMapData> VideoMaps,
    IReadOnlyDictionary<string, string> BrightnessLookup,
    ScopeBrightness Brightness,
    float FontSize,
    ScopePalette Palette,
    IReadOnlyList<ResolvedRbl> RangeBearingLines,
    ResolvedRbl? PendingRangeBearingLine,
    IReadOnlyDictionary<int, SKRect> RblReadoutRects,
    ScopeMinSep? MinSep,
    ScopeOverlays? Overlays
)
{
    /// <summary>The Terminus strike STARS-owned tracks' text draws at when the STARS text is realistic; null draws it compact.</summary>
    public int? StarsStrikePx { get; init; }

    /// <summary>
    /// The ERAM display brightness the ERAM look draws at: target glyphs at PR TGT or UNP TGT, history at PR HST or UNP HST,
    /// limited blocks at LDB and the VCI at ON-FREQ; CRC's defaults draw today's pixels.
    /// </summary>
    public EramBrightness EramBrightness { get; init; } = EramBrightness.Default;

    /// <summary>
    /// Whether <see cref="EramBrightness"/> applies: only under the ERAM profile, whose frames follow the ERAM template's
    /// symbols; on Mixed and STARS the ERAM-look tracks keep the BRITE groups.
    /// </summary>
    public bool AppliesEramBrightness => Frame.SymbolTemplateId == ScopeTemplates.EramId;

    /// <summary>
    /// The room's NEXRAD picture, drawn just above the background and under the video maps while
    /// <see cref="AppliesEramBrightness"/>; null draws none.
    /// </summary>
    public NexradPicture? Nexrad { get; init; }

    /// <summary>ERAM's NEXRAD levels <see cref="Nexrad"/> draws at: 0 none, 1 extreme, 2 adds heavy, 3 adds moderate.</summary>
    public int NexradLevels { get; init; } = NexradPicture.DefaultLevels;

    /// <summary>
    /// The ERAM GeoMap filters the video maps' lines are tested against (<c>ScopeViewModel.EramDrawFilters</c>); null draws
    /// every line.
    /// </summary>
    public ulong? MapDrawFilters { get; init; }

    /// <summary>
    /// The ERAM BCG brightness the video maps' lines are coloured by (<c>ScopeViewModel.EramDrawBcgBrightness</c>); null
    /// draws them by MAP A and MAP B.
    /// </summary>
    public IReadOnlyList<int>? MapBcgBrightness { get; init; }

    /// <summary>The Terminus strike ERAM-owned tracks' text draws at when the ERAM text is realistic; null draws it compact.</summary>
    public int? EramStrikePx { get; init; }

    /// <summary>
    /// Each ERAM FONT kind's text (FDB, LDB, RDB) ERAM-look tracks draw in, over <see cref="EramStrikePx"/> and
    /// <see cref="FontSize"/>; null draws every ERAM-look track by those.
    /// </summary>
    public EramKindFonts? EramFonts { get; init; }
}

/// <summary>The user-chosen colours a frame draws with; the render thread reads no preferences.</summary>
/// <param name="AssignedToMe">The assignment tint, or null when it is off or its colour does not parse.</param>
/// <param name="Unassigned">The unassigned tint, or null when it is off or its colour does not parse.</param>
/// <param name="SelectedSymbol">The selected track's symbol colour.</param>
/// <param name="AssignedToOther">The other-RPO tint, or null when it is off or its colour does not parse.</param>
public sealed record ScopePalette(SKColor? AssignedToMe, SKColor? Unassigned, SKColor SelectedSymbol, SKColor? AssignedToOther);

/// <summary>
/// Draws a <see cref="ScopeRenderSnapshot"/> back to front: background, video maps, every track's rings (J-ring, DRI halo,
/// cone, then ATPA cone), every track's history dots, every track's vector line, then each track's symbol, leader and
/// block, then the pilot lens (each track's intent path, queued-commands badge and check-in tag, then a hovered badge's lines), then the
/// measure lines and their readouts. Every block field is drawn from its <see cref="FieldRect"/>; the presenter has already
/// blanked a flashing field's off-phase text, so nothing here flashes.
/// </summary>
public sealed partial class ScopeRenderer : IDisposable
{
    /// <summary>The radius the position symbol's outline draws at; a hidden block's speech bubble anchors on the symbol.</summary>
    internal const float SymbolRadius = 5f;

    private static readonly SKColor SymbolColor = new(0, 176, 255);

    // The history dots' colour.
    private static readonly SKColor HistoryColor = new(0, 176, 255);

    private static readonly SKColor VectorColor = SKColors.White;

    // The pilot lens's colour: apart from every other Scope colour, so an intent path never reads as a map, a track or an alert.
    private static readonly SKColor LensColor = SKColors.Magenta;

    // The half-size of an intent path's fix diamond, and its label lines' spacing.
    private const float IntentDiamondSize = 5f;
    private const float IntentLabelLineHeight = 11f;

    // A hovered queued-commands badge's line box: its gap below the badge and its padding around the lines.
    private const float QueueDetailGapPx = 2f;
    private const float QueueDetailPadPx = 3f;

    // The size labels' font size.
    private const float RingLabelSize = 11f;

    /// <summary>The VCI's three arc radii as fractions of the largest.</summary>
    private static readonly float[] VciArcScales = [1f / 3f, 2f / 3f, 1f];

    /// <summary>The ≠ bars' heights above the baseline as fractions of the cap height, the upper first.</summary>
    private static readonly float[] NotEqualBarHeights = [0.62f, 0.30f];
    private static readonly SKColor BlockColor = SKColors.White;
    private static readonly SKColor SelectedBorderColor = SKColors.White;
    private static readonly SKColor HighlightColor = SKColors.Cyan;

    // The student's STARS block colours, from CRC (DisplayElementTracks).
    private static readonly SKColor StarsOwnedColor = SKColors.White;
    private static readonly SKColor StarsUnownedColor = new(50, 205, 50);
    private static readonly SKColor StarsPointoutColor = SKColors.Yellow;
    private static readonly SKColor EramPointoutPendingColor = SKColors.Yellow;
    private static readonly SKColor EramPointoutAcknowledgedColor = SKColors.White;
    private static readonly SKColor StarsHighlightColor = SKColors.Cyan;
    private static readonly SKColor NoteColor = new(255, 200, 60);
    private static readonly SKColor NoLandingClearanceColor = SKColors.Red;
    private static readonly SKColor ConflictAlertColor = new(255, 60, 60);
    private static readonly SKColor AtpaWarningColor = SKColors.Yellow;
    private static readonly SKColor AtpaAlertColor = new(255, 55, 0);
    private static readonly SKColor TypeMismatchColor = new(0xFF, 0xB0, 0x30);
    private static readonly SKColor MvaBelowColor = new(255, 90, 90);
    private static readonly SKColor MvaAtColor = new(255, 200, 60);

    // The squawk pulse's off-phase brightness (CRC ApplyColorBrightness(color, 25)).
    private const float DimTailBrightness = 0.25f;

    // A coasting live-traffic shadow's alpha.
    private const byte StaleAlpha = 128;

    private readonly VideoMapRenderer _videoMapRenderer = new();
    private readonly RangeBearingRenderer _rangeBearingRenderer = new();

    private readonly MinSepRenderer _minSepRenderer = new();

    private readonly SKPaint _symbolPaint = new()
    {
        StrokeWidth = 1.5f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    // The shadow symbol's dash, shared by every renderer for the life of the process (a paint does not dispose its effect).
    private static readonly SKPathEffect ShadowSymbolDash = SKPathEffect.CreateDash([2.5f, 2.5f], 0);

    // A live-traffic shadow's symbol: the same outline dashed, so a target the sim does not own reads as "not mine" at a
    // glance without changing its colour or its block.
    private readonly SKPaint _shadowSymbolPaint = new()
    {
        StrokeWidth = 1.5f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        PathEffect = ShadowSymbolDash,
    };

    // The ERAM glyphs' 2 px strokes, a shadow's dashed, and their filled bars, all crisp as CRC's bitmap glyphs; coloured each draw.
    // Outside the radar line style: the strokes scale with the canvas, as the 12 x 15 cell and the filled bars do.
    private readonly SKPaint _glyphStrokePaint = new()
    {
        StrokeWidth = EramGlyphs.StrokeWidth,
        Style = SKPaintStyle.Stroke,
        IsAntialias = false,
    };

    private readonly SKPaint _shadowGlyphStrokePaint = new()
    {
        StrokeWidth = EramGlyphs.StrokeWidth,
        Style = SKPaintStyle.Stroke,
        IsAntialias = false,
        PathEffect = ShadowSymbolDash,
    };

    private readonly SKPaint _glyphFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };

    private readonly SKPaint _leaderPaint = new()
    {
        Color = BlockColor,
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _selectedBorderPaint = new()
    {
        Color = SelectedBorderColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    // CRC's dwell emphasis box: a 1 px outline in the block's own colour (FdbRenderObject, StyleManager.FdbEmphasisBox).
    private readonly SKPaint _dwellBoxPaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _historyPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    private readonly SKPaint _vectorPaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _ringPaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _ringLabelBackingPaint = new() { Color = SKColors.Black, Style = SKPaintStyle.Fill };

    private readonly SKPaint _ringTextPaint = new() { IsAntialias = true };

    private readonly SKFont _ringLabelFont = PlatformHelper.MonospaceFontBold(RingLabelSize);

    private readonly SKPaint _textPaint = new() { IsAntialias = true };

    // Antialiased, and outside the radar line style: its width comes from the font each draw.
    private readonly SKPaint _strikethroughPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };

    // The ERAM mark strokes under compact text: the arrow (realistic text draws the strike's own glyph) and the HSF, VCI
    // and ≠ marks, drawn as paths in their monospace cells; the width comes from the font each draw.
    private readonly SKPaint _arrowPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
    };

    // The same marks under realistic text, on the pixel grid: no antialiasing, so every pixel is the block colour or empty as
    // the Terminus bitmap glyphs beside them are; the width comes from the font each draw.
    private readonly SKPaint _pixelMarkPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };

    // The pilot lens's intent path: solid legs and diamonds, a dashed leader from
    // the symbol, dashed tails and open-ended shapes.
    private readonly SKPaint _lensLinePaint = new()
    {
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _lensLeaderPaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        PathEffect = SKPathEffect.CreateDash([6, 4], 0),
    };

    private readonly SKPaint _lensDashPaint = new()
    {
        StrokeWidth = 2,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        PathEffect = SKPathEffect.CreateDash([10, 5], 0),
    };

    // A latent restriction token's underline: a short dash in the token's own colour, just below its glyphs.
    private readonly SKPaint _lensUnderlinePaint = new()
    {
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = false,
        PathEffect = SKPathEffect.CreateDash([2, 2], 0),
    };

    private readonly SKPaint _lensFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    // The STARS CA-inhibited triangle after the callsign, filled in the block's colour each draw.
    private readonly SKPaint _markFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    private readonly SKPaint _lensTextPaint = new() { IsAntialias = true };

    // The box a hovered queued-commands badge's lines draw on.
    private readonly SKPaint _lensBackingPaint = new() { Color = new SKColor(0, 0, 0, 180), Style = SKPaintStyle.Fill };

    private readonly SKFont _lensLabelFont = PlatformHelper.MonospaceFont(12);

    private readonly SKFont _lensRestrictionFont = PlatformHelper.MonospaceFont(10);

    // Width of two spaces in the restriction font: the gap between a label line's tokens.
    private readonly float _lensRestrictionTokenGap;

    private readonly SKPath _lensPath = new();

    // Stroke paints drawn in the Scope's line style (no AA, device-pixel width) each frame; each carries its base width in DIPs.
    private readonly (SKPaint Paint, float BaseWidth)[] _strokePaints;

    // The frame's ERAM display brightness under the ERAM profile, null under any other; set at the start of each render.
    private EramBrightness? _eram;

    // The compact fonts by size: one frame draws several (each ERAM FONT kind at its own size), so none is disposed mid-frame.
    private readonly Dictionary<float, SKFont> _compactFonts = [];

    public ScopeRenderer()
    {
        _strokePaints =
        [
            (_symbolPaint, 1.5f),
            (_shadowSymbolPaint, 1.5f),
            (_leaderPaint, 2f),
            (_selectedBorderPaint, 1f),
            (_dwellBoxPaint, 1f),
            (_vectorPaint, 1f),
            (_ringPaint, 1f),
            (_lensLinePaint, 2f),
            (_lensLeaderPaint, 1f),
            (_lensDashPaint, 2f),
        ];
        _lensRestrictionTokenGap = _lensRestrictionFont.MeasureText("  ");
    }

    /// <summary>Draws <paramref name="snapshot"/> into <paramref name="canvas"/>.</summary>
    public void Render(SKCanvas canvas, MapViewport vp, ScopeRenderSnapshot snapshot)
    {
        MapLineStyle.Apply(_strokePaints, MapLineStyle.GetScale(canvas));
        _eram = snapshot.AppliesEramBrightness ? snapshot.EramBrightness : null;
        _mapTools.EramBrightness = _eram ?? EramBrightness.Default;
        canvas.Clear(SKColors.Black);
        DrawNexrad(canvas, vp, snapshot);
        _videoMapRenderer.BrightnessA = snapshot.Brightness.MapA / 100f;
        _videoMapRenderer.BrightnessB = snapshot.Brightness.MapB / 100f;
        _videoMapRenderer.Render(
            canvas,
            vp,
            snapshot.VideoMaps,
            snapshot.BrightnessLookup,
            new VideoMapDrawState(snapshot.MapDrawFilters, snapshot.MapBcgBrightness)
        );
        DrawMapToolsUnder(canvas, snapshot, vp);

        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawRings(canvas, track, snapshot.Brightness.Rings);
            DrawConflictRing(canvas, track, snapshot.Brightness.Alerts);
        }

        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawHistory(canvas, track, snapshot.Brightness.Hist);
        }

        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawVector(canvas, track, snapshot.Brightness.Vector);
        }

        // Each track's text, its CRR readout and its lens text draw in its owner kind's font (FontOf).
        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawTrack(canvas, track, TrackFontsOf(track, snapshot), snapshot.Palette, snapshot.Brightness);
            DrawCrrReadout(canvas, track, FontOf(track, EramFontKind.Rdb, snapshot), snapshot.Brightness);
        }

        // The pilot lens draws over targets and blocks, under the measure layer; a hovered badge's lines over every badge.
        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawIntentPath(canvas, track, snapshot.Brightness.Lens);
            DrawQueueBadge(canvas, track, FontOf(track, snapshot), snapshot.Brightness.Lens);
            DrawCheckInTag(canvas, track, FontOf(track, snapshot), snapshot.Brightness.Lens);
        }

        foreach (ScopeTrack track in snapshot.Frame.Tracks)
        {
            DrawQueueDetail(canvas, track, FontOf(track, snapshot), snapshot.Brightness.Lens);
        }

        DrawRouteOverlay(canvas, snapshot, vp);
        DrawHeadingVector(canvas, snapshot, vp);
        DrawBubbles(canvas, snapshot, vp);
        DrawMenuCue(canvas, snapshot, vp);

        // Last, so measurements stay legible over targets and blocks: white and unscaled by BRITE.
        _rangeBearingRenderer.Draw(canvas, vp, snapshot.RangeBearingLines, snapshot.PendingRangeBearingLine, snapshot.RblReadoutRects);
        _minSepRenderer.Draw(canvas, vp, snapshot.MinSep);
        DrawMapToolsOverlay(canvas, snapshot, vp);

        // Over everything: the RUNDOWN list is screen-space text at the top-left.
        DrawRundown(canvas, snapshot.Frame.Rundown, snapshot);
    }

    /// <summary>
    /// Draws <paramref name="list"/>'s lines in the STARS track font, each in its colour with its baseline at its
    /// <see cref="ScopeRundownLine.Baseline"/>.
    /// </summary>
    private void DrawRundown(SKCanvas canvas, ScopeRundownList list, ScopeRenderSnapshot snapshot)
    {
        if (list.Lines.Count == 0)
        {
            return;
        }

        SKFont font = (snapshot.StarsStrikePx is { } px) ? RealisticFont(px) : FontFor(snapshot.FontSize);
        foreach (ScopeRundownLine line in list.Lines)
        {
            _textPaint.Color = line.Color;
            DrawTextAt(canvas, line.Text, new SKPoint(line.Rect.Left, line.Baseline), font, _textPaint);
        }
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s history dots at HIST: the oldest faintest, the alpha
    /// ramping to full at the newest; an ERAM-look track's as glyphs (<see cref="DrawEramHistory"/>). DWELL never lifts them.
    /// </summary>
    private void DrawHistory(SKCanvas canvas, ScopeTrack track, int percent)
    {
        if (track.History is not { Count: > 0 } dots)
        {
            return;
        }

        if (track.EramSymbolLook)
        {
            DrawEramHistory(canvas, dots, track.HistoryGlyphs, EramHistoryColor(track, percent));
            return;
        }

        SKColor color = ScopeBrightness.Apply(HistoryColor, percent);
        for (int i = 0; i < dots.Count; i++)
        {
            _historyPaint.Color = color.WithAlpha((byte)(255 * (i + 1) / dots.Count));
            canvas.DrawCircle(dots[i].X, dots[i].Y, SymbolRadius / 2f, _historyPaint);
        }
    }

    /// <summary>
    /// Draws each ERAM history sample in <paramref name="dots"/> as the glyph its target had then (<paramref name="glyphs"/>), all
    /// in the one dim history yellow <paramref name="color"/> (<see cref="EramHistoryColor"/>) with no alpha ramp; a sample with no glyph
    /// (taken while coasting) draws nothing.
    /// </summary>
    private void DrawEramHistory(SKCanvas canvas, IReadOnlyList<SKPoint> dots, IReadOnlyList<EramTargetGlyph?>? glyphs, SKColor color)
    {
        if (glyphs is null)
        {
            return;
        }

        _glyphStrokePaint.Color = color;
        _glyphFillPaint.Color = color;
        for (int i = 0; i < Math.Min(dots.Count, glyphs.Count); i++)
        {
            if (glyphs[i] is { } glyph)
            {
                EramGlyphs.Draw(canvas, EramGlyphs.ShapeOf(glyph), dots[i], _glyphStrokePaint, _glyphFillPaint);
            }
        }
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s vector line from its symbol at VECTOR, at half alpha for a stale track; DWELL never
    /// lifts it.
    /// </summary>
    private void DrawVector(SKCanvas canvas, ScopeTrack track, int percent)
    {
        if (track.VectorEnd is not { } end)
        {
            return;
        }

        SKColor color = ScopeBrightness.Apply(VectorColor, percent);
        _vectorPaint.Color = track.IsStale ? color.WithAlpha(StaleAlpha) : color;
        canvas.DrawLine(track.Symbol, end, _vectorPaint);
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s ring layer at RINGS, at half alpha for a stale track: the J-ring and the DRI halo,
    /// the manual cone, then the ATPA cone in its state's colour, each size label on a black box. DWELL never lifts them.
    /// </summary>
    private void DrawRings(SKCanvas canvas, ScopeTrack track, int percent)
    {
        ScopeRingShapes rings = track.Rings;
        if (rings.IsEmpty)
        {
            return;
        }

        SKColor color = RingShade(TargetColors.TpaColor, track, percent);
        if (rings.JRing is { } ring)
        {
            DrawPolyline(canvas, ring.Points, color);
            DrawRingLabel(canvas, ring.LabelAt, ring.Label, color);
        }

        foreach (IReadOnlyList<SKPoint> arc in rings.DriArcs)
        {
            DrawPolyline(canvas, arc, color);
        }

        if (rings.Cone is { } cone)
        {
            DrawWedge(canvas, cone, color);
        }

        if (rings.AtpaCone is { } atpa)
        {
            DrawWedge(canvas, atpa, RingShade(TargetColors.AtpaConeColorFor(rings.AtpaState), track, percent));
        }
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s conflict ring, if any, in the conflict red at the ALERTS group's
    /// <paramref name="alertsPercent"/> (<see cref="ConflictRingPercent"/>). DWELL never lifts it.
    /// </summary>
    private void DrawConflictRing(SKCanvas canvas, ScopeTrack track, int alertsPercent)
    {
        if (track.Rings.ConflictRing is { } ring)
        {
            DrawPolyline(canvas, ring.Points, RingShade(ConflictAlertColor, track, ConflictRingPercent(ring, alertsPercent)));
        }
    }

    /// <summary>
    /// The percent <paramref name="ring"/> draws at: the ALERTS group's <paramref name="alertsPercent"/>, halved for a suppressed
    /// STARS pair's ring.
    /// </summary>
    internal static int ConflictRingPercent(ScopeConflictRing ring, int alertsPercent) => ring.Dimmed ? alertsPercent / 2 : alertsPercent;

    /// <summary><paramref name="color"/> at <paramref name="percent"/>, at the stale alpha when <paramref name="track"/> coasts.</summary>
    private static SKColor RingShade(SKColor color, ScopeTrack track, int percent) => Stale(track, ScopeBrightness.Apply(color, percent));

    private void DrawPolyline(SKCanvas canvas, IReadOnlyList<SKPoint> points, SKColor color)
    {
        using var path = new SKPath();
        path.MoveTo(points[0]);
        for (int i = 1; i < points.Count; i++)
        {
            path.LineTo(points[i]);
        }

        _ringPaint.Color = color;
        canvas.DrawPath(path, _ringPaint);
    }

    /// <summary>Strokes <paramref name="wedge"/>: apex, left, tip, right and back, then its length label at mid-axis.</summary>
    private void DrawWedge(SKCanvas canvas, ScopeWedge wedge, SKColor color)
    {
        using var path = new SKPath();
        path.MoveTo(wedge.Apex);
        path.LineTo(wedge.Left);
        path.LineTo(wedge.Tip);
        path.LineTo(wedge.Right);
        path.Close();
        _ringPaint.Color = color;
        canvas.DrawPath(path, _ringPaint);
        DrawRingLabel(canvas, wedge.LabelAt, wedge.Label, color);
    }

    /// <summary>Draws <paramref name="text"/> centred on <paramref name="center"/> on a black box.</summary>
    private void DrawRingLabel(SKCanvas canvas, SKPoint center, string text, SKColor color)
    {
        float width = _ringLabelFont.MeasureText(text);
        float height = _ringLabelFont.Size;
        float x = center.X - (width / 2f);
        float baseline = center.Y + (height / 2f);
        canvas.DrawRect(x - 2f, baseline - height - 1f, width + 4f, height + 4f, _ringLabelBackingPaint);
        _ringTextPaint.Color = color;
        canvas.DrawText(text, x, baseline, SKTextAlign.Left, _ringLabelFont, _ringTextPaint);
    }

    public void Dispose()
    {
        _videoMapRenderer.Dispose();
        _nexradMaskPaint.Dispose();
        _nexradCheckerPaint.Dispose();
        _rangeBearingRenderer.Dispose();
        _minSepRenderer.Dispose();
        _ringPaint.Dispose();
        _ringLabelBackingPaint.Dispose();
        _ringTextPaint.Dispose();
        _ringLabelFont.Dispose();
        _symbolPaint.Dispose();
        _shadowSymbolPaint.Dispose();
        _leaderPaint.Dispose();
        _selectedBorderPaint.Dispose();
        _dwellBoxPaint.Dispose();
        _historyPaint.Dispose();
        _glyphStrokePaint.Dispose();
        _shadowGlyphStrokePaint.Dispose();
        _glyphFillPaint.Dispose();
        _vectorPaint.Dispose();
        _textPaint.Dispose();
        _strikethroughPaint.Dispose();
        _arrowPaint.Dispose();
        _pixelMarkPaint.Dispose();
        _lensLinePaint.Dispose();
        _lensLeaderPaint.Dispose();
        _lensDashPaint.Dispose();
        _lensUnderlinePaint.Dispose();
        _lensFillPaint.Dispose();
        _markFillPaint.Dispose();
        _lensTextPaint.Dispose();
        _lensBackingPaint.Dispose();
        _lensLabelFont.Dispose();
        _lensRestrictionFont.Dispose();
        _lensPath.Dispose();
        foreach (SKFont compact in _compactFonts.Values)
        {
            compact.Dispose();
        }

        _compactFonts.Clear();
        DisposeTextFonts();
        DisposeFeatures();
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s intent path at LENS: each segment's dashed
    /// leader from the symbol, its legs, a diamond with name and crossing-restriction lines at each named fix, and its vector
    /// tail, then the shapes. DWELL never lifts it; LENS 0 draws nothing.
    /// </summary>
    private void DrawIntentPath(SKCanvas canvas, ScopeTrack track, int percent)
    {
        if ((track.IntentPath is not { } path) || (percent <= 0))
        {
            return;
        }

        SKColor color = ScopeBrightness.Apply(LensColor, percent);
        _lensLinePaint.Color = color;
        _lensDashPaint.Color = color;
        _lensFillPaint.Color = color;
        _lensLeaderPaint.Color = color.WithAlpha(150);
        foreach (ScopeIntentSegment segment in path.Segments)
        {
            DrawIntentSegment(canvas, segment, color);
        }

        foreach (ScopeIntentShape shape in path.Shapes)
        {
            DrawIntentShape(canvas, shape, color);
        }
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s queued-commands badge at LENS: its count in the track font, bottom-aligned in its text
    /// box. DWELL never lifts it; LENS 0 draws nothing.
    /// </summary>
    private void DrawQueueBadge(SKCanvas canvas, ScopeTrack track, SKFont font, int percent)
    {
        if ((track.QueueBadge is not { } badge) || (percent <= 0))
        {
            return;
        }

        _lensTextPaint.Color = ScopeBrightness.Apply(LensColor, percent);
        string text = badge.Count.ToString(CultureInfo.InvariantCulture);
        DrawTextAt(canvas, text, new SKPoint(badge.Rect.Left, badge.Rect.Bottom), font, _lensTextPaint);
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s range data block in its group's colour at FDB, lifted by DWELL when the track is
    /// dwelled as its block is, its baseline at the bottom of its text box. FDB 0 draws nothing.
    /// </summary>
    private void DrawCrrReadout(SKCanvas canvas, ScopeTrack track, SKFont font, ScopeBrightness brightness)
    {
        int percent = Lifted(track, brightness.Fdb, brightness.Dwell);
        if ((track.CrrReadout is not { } crr) || (percent <= 0))
        {
            return;
        }

        _textPaint.Color = ScopeBrightness.Apply(crr.Color, percent);
        DrawTextAt(canvas, crr.Text, new SKPoint(crr.Rect.Left, crr.Rect.Bottom), font, _textPaint);
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s check-in tag at LENS in the track font, its text box's left edge
    /// <see cref="ScopeCheckIn.SymbolGapPx"/> right of the symbol and its top as far below it. LENS 0 draws nothing.
    /// </summary>
    private void DrawCheckInTag(SKCanvas canvas, ScopeTrack track, SKFont font, int percent)
    {
        if ((track.CheckInTag is not { } tag) || (percent <= 0))
        {
            return;
        }

        _lensTextPaint.Color = ScopeBrightness.Apply(LensColor, percent);
        float left = track.Symbol.X + ScopeCheckIn.SymbolGapPx;
        float baseline = track.Symbol.Y + ScopeCheckIn.SymbolGapPx + font.Size;
        DrawTextAt(canvas, tag, new SKPoint(left, baseline), font, _lensTextPaint);
    }

    /// <summary>
    /// Draws the pending lines of <paramref name="track"/>'s hovered queued-commands badge at LENS, one per line in the track
    /// font, on a dark box whose top-left sits just below the badge's bottom-left. LENS 0 draws nothing.
    /// </summary>
    private void DrawQueueDetail(SKCanvas canvas, ScopeTrack track, SKFont font, int percent)
    {
        if ((track.QueueBadge is not { Hovered: true } badge) || (percent <= 0))
        {
            return;
        }

        float width = 0f;
        foreach (string line in badge.Lines)
        {
            width = Math.Max(width, TextWidth(font, line));
        }

        float left = badge.Rect.Left;
        float top = badge.Rect.Bottom + QueueDetailGapPx;
        float height = (badge.Lines.Count * font.Spacing) + (2f * QueueDetailPadPx);
        canvas.DrawRect(left, top, width + (2f * QueueDetailPadPx), height, _lensBackingPaint);
        _lensTextPaint.Color = ScopeBrightness.Apply(LensColor, percent);
        for (int i = 0; i < badge.Lines.Count; i++)
        {
            float baseline = top + QueueDetailPadPx + font.Size + (i * font.Spacing);
            DrawTextAt(canvas, badge.Lines[i], new SKPoint(left + QueueDetailPadPx, baseline), font, _lensTextPaint);
        }
    }

    private void DrawIntentSegment(SKCanvas canvas, ScopeIntentSegment segment, SKColor color)
    {
        if ((segment.LeaderFrom is { } from) && (segment.Points.Count > 0))
        {
            canvas.DrawLine(from, segment.Points[0], _lensLeaderPaint);
        }

        for (int i = 1; i < segment.Points.Count; i++)
        {
            canvas.DrawLine(segment.Points[i - 1], segment.Points[i], _lensLinePaint);
        }

        foreach (ScopeIntentFix fix in segment.Fixes)
        {
            DrawIntentFix(canvas, fix, color);
        }

        if (segment.Tail is { } tail)
        {
            DrawIntentTail(canvas, tail);
        }
    }

    /// <summary>
    /// Draws a fix's diamond and name, its crossing-restriction lines stacked under the name, each line's tokens left to
    /// right two spaces apart, a latent token (published, not in force now) underlined with a short dash.
    /// </summary>
    private void DrawIntentFix(SKCanvas canvas, ScopeIntentFix fix, SKColor color)
    {
        const float d = IntentDiamondSize;
        float x = fix.At.X;
        float y = fix.At.Y;
        canvas.DrawLine(x, y - d, x + d, y, _lensLinePaint);
        canvas.DrawLine(x + d, y, x, y + d, _lensLinePaint);
        canvas.DrawLine(x, y + d, x - d, y, _lensLinePaint);
        canvas.DrawLine(x - d, y, x, y - d, _lensLinePaint);
        _lensTextPaint.Color = color;
        canvas.DrawText(fix.Name, x + 8, y - 4, SKTextAlign.Left, _lensLabelFont, _lensTextPaint);
        if (fix.Restrictions is not { Count: > 0 } lines)
        {
            return;
        }

        float ly = y + 8;
        foreach (IReadOnlyList<NavRouteRestrictionToken> line in lines)
        {
            float tx = x + 8;
            foreach (NavRouteRestrictionToken token in line)
            {
                tx += DrawRestrictionToken(canvas, token, tx, ly, color);
            }

            ly += IntentLabelLineHeight;
        }
    }

    /// <summary>
    /// Draws one crossing-restriction token at <paramref name="tx"/>, <paramref name="ly"/>, its latent state marked by a
    /// dashed underline two pixels under the baseline; returns the advance to the next token.
    /// </summary>
    private float DrawRestrictionToken(SKCanvas canvas, NavRouteRestrictionToken token, float tx, float ly, SKColor color)
    {
        _lensTextPaint.Color = color;
        canvas.DrawText(token.Text, tx, ly, SKTextAlign.Left, _lensRestrictionFont, _lensTextPaint);
        float width = _lensRestrictionFont.MeasureText(token.Text);
        if (token.Latent)
        {
            _lensUnderlinePaint.Color = color;
            canvas.DrawLine(tx, ly + 2, tx + width, ly + 2, _lensUnderlinePaint);
        }

        return width + _lensRestrictionTokenGap;
    }

    /// <summary>Draws a shape as one path, dashed or solid as it says, its arrowhead when it has one, and its label lines.</summary>
    private void DrawIntentShape(SKCanvas canvas, ScopeIntentShape shape, SKColor color)
    {
        if (shape.Points.Count >= 2)
        {
            _lensPath.Reset();
            _lensPath.MoveTo(shape.Points[0]);
            for (int i = 1; i < shape.Points.Count; i++)
            {
                _lensPath.LineTo(shape.Points[i]);
            }

            canvas.DrawPath(_lensPath, shape.Dashed ? _lensDashPaint : _lensLinePaint);
            if (shape.Arrow)
            {
                DrawIntentArrowhead(canvas, shape.Points[^2], shape.Points[^1]);
            }
        }

        if (shape.LabelAt is not { } at)
        {
            return;
        }

        _lensTextPaint.Color = color;
        float ty = at.Y - 4;
        foreach (string label in shape.Labels)
        {
            canvas.DrawText(label, at.X + 8, ty, SKTextAlign.Left, _lensRestrictionFont, _lensTextPaint);
            ty += IntentLabelLineHeight;
        }
    }

    /// <summary>
    /// Draws a vector tail: the turn arc and the arrow as one dashed path from the symbol, and a filled arrowhead at its tip,
    /// turned to the arrow's screen direction.
    /// </summary>
    private void DrawIntentTail(SKCanvas canvas, ScopeIntentTail tail)
    {
        _lensPath.Reset();
        _lensPath.MoveTo((tail.Arc.Count > 0) ? tail.Arc[0] : tail.From);
        for (int i = 1; i < tail.Arc.Count; i++)
        {
            _lensPath.LineTo(tail.Arc[i]);
        }

        _lensPath.LineTo(tail.To);
        canvas.DrawPath(_lensPath, _lensDashPaint);
        DrawIntentArrowhead(canvas, tail.From, tail.To);
    }

    /// <summary>
    /// Draws a filled isosceles arrowhead with its tip at <paramref name="to"/>, turned along the screen direction from
    /// <paramref name="from"/>; nothing when the two are under a pixel apart.
    /// </summary>
    private void DrawIntentArrowhead(SKCanvas canvas, SKPoint from, SKPoint to)
    {
        const float arrowLen = 14f;
        const float arrowHalfWidth = 7f;
        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float len = MathF.Sqrt((dx * dx) + (dy * dy));
        if (len < 1f)
        {
            return;
        }

        float ux = dx / len;
        float uy = dy / len;
        float baseX = to.X - (ux * arrowLen);
        float baseY = to.Y - (uy * arrowLen);
        float perpX = -uy * arrowHalfWidth;
        float perpY = ux * arrowHalfWidth;
        _lensPath.Reset();
        _lensPath.MoveTo(to);
        _lensPath.LineTo(baseX + perpX, baseY + perpY);
        _lensPath.LineTo(baseX - perpX, baseY - perpY);
        _lensPath.Close();
        canvas.DrawPath(_lensPath, _lensFillPaint);
    }

    private SKFont FontFor(float size)
    {
        if (!_compactFonts.TryGetValue(size, out SKFont? font))
        {
            font = PlatformHelper.MonospaceFontBold(size);
            _compactFonts[size] = font;
        }

        return font;
    }

    // A live-traffic shadow's symbol draws dashed; every other track's draws solid.
    private SKPaint SymbolPaintFor(ScopeTrack track) => track.IsShadow ? _shadowSymbolPaint : _symbolPaint;

    // The track's symbol: the ERAM glyphs in the ERAM look, else the round symbol.
    private void DrawSymbol(SKCanvas canvas, ScopeTrack track, ScopePalette palette, ScopeBrightness brightness)
    {
        if (track.EramSymbolLook)
        {
            DrawEramSymbols(canvas, track, palette, brightness);
            return;
        }

        SKPaint symbolPaint = SymbolPaintFor(track);
        symbolPaint.Color = ScopeBrightness.Apply(SymbolColorOf(track, palette), Lifted(track, brightness.Targets, brightness.Dwell));
        canvas.DrawCircle(track.Symbol.X, track.Symbol.Y, SymbolRadius, symbolPaint);
    }

    /// <summary>
    /// Draws <paramref name="track"/>: its symbol at TARGETS, its leader, dwell box and fields at their groups (see
    /// <see cref="FieldPercent"/>), each lifted by DWELL when the track is dwelled, line 4 in its own font (<see cref="TrackFonts"/>);
    /// the selection border never dims.
    /// </summary>
    private void DrawTrack(SKCanvas canvas, ScopeTrack track, TrackFonts fonts, ScopePalette palette, ScopeBrightness brightness)
    {
        if (!track.TargetHidden)
        {
            DrawSymbol(canvas, track, palette, brightness);
        }

        if (track.IsSelected)
        {
            canvas.DrawRect(SelectionBorder(track), _selectedBorderPaint);
        }

        SKColor rawBlockColor = BlockColorOf(track, palette);
        ScopeBrightness blockBrightness = brightness;
        if (EramLdbOf(track) is { } ldb)
        {
            // An ERAM limited block draws at LDB alone, never also at the FDB group.
            rawBlockColor = EramBrightness.Scale(rawBlockColor, EramBcg.Ldb, ldb);
            blockBrightness = brightness with { Fdb = 100 };
        }

        SKColor blockColor = ScopeBrightness.Apply(rawBlockColor, Lifted(track, blockBrightness.Fdb, brightness.Dwell));
        if (track.IsDwelled)
        {
            _dwellBoxPaint.Color = blockColor;
            canvas.DrawRect(track.DwellBox, _dwellBoxPaint);
        }

        DrawLeader(canvas, track, blockColor);
        foreach (FieldRect field in track.Block.Fields)
        {
            if (field.Text.Length > 0)
            {
                int percent = Lifted(track, FieldPercent(field, blockBrightness), brightness.Dwell);
                DrawField(
                    canvas,
                    field,
                    fonts.Of(field),
                    EramOnFreqScaled(track, field, ScopeBrightness.Apply(ColorFor(field.Token, rawBlockColor), percent))
                );
            }
        }
    }

    /// <summary>
    /// Draws <paramref name="track"/>'s leader in <paramref name="color"/> when its block shows one: from the symbol, or for an
    /// ERAM-symbol track from <see cref="EramLeaderStart"/> (none when the block is too close), to <see cref="LeaderEnd"/>.
    /// </summary>
    private void DrawLeader(SKCanvas canvas, ScopeTrack track, SKColor color)
    {
        SKPoint? leaderStart = track.EramSymbolLook ? EramLeaderStart(track) : track.Symbol;
        bool drawsLeader = track.ShowsLeader && (leaderStart is not null);
        if (drawsLeader)
        {
            _leaderPaint.Color = color;
            canvas.DrawLine(leaderStart.GetValueOrDefault(), LeaderEnd(track), _leaderPaint);
        }
    }

    /// <summary>
    /// Draws an ERAM-look track's track-position symbol in FDB yellow at FDB, lifted by DWELL when dwelled, then its target
    /// glyph over it at <see cref="EramTargetColor"/>; a shadow's strokes draw dashed.
    /// </summary>
    private void DrawEramSymbols(SKCanvas canvas, ScopeTrack track, ScopePalette palette, ScopeBrightness brightness)
    {
        SKPaint stroke = track.IsShadow ? _shadowGlyphStrokePaint : _glyphStrokePaint;
        if (track.EramSymbols.Track is { } symbol)
        {
            stroke.Color = ScopeBrightness.Apply(Stale(track, EramGlyphs.FdbColor), Lifted(track, brightness.Fdb, brightness.Dwell));
            _glyphFillPaint.Color = stroke.Color;
            EramGlyphs.Draw(canvas, EramGlyphs.ShapeOf(symbol), track.Symbol, stroke, _glyphFillPaint);
        }

        if (track.EramSymbols.Target is { } target)
        {
            stroke.Color = EramTargetColor(track, palette, brightness);
            _glyphFillPaint.Color = stroke.Color;
            EramGlyphs.Draw(canvas, EramGlyphs.ShapeOf(target), track.Symbol, stroke, _glyphFillPaint);
        }
    }

    /// <summary>Whether <paramref name="track"/> is paired with a flight plan (ERAM correlated), so draws at PR TGT and PR HST.</summary>
    private static bool IsPaired(ScopeTrack track) => track.Aircraft.EramIsCorrelated;

    /// <summary>
    /// An ERAM-look target glyph's colour: under the ERAM profile its symbol colour at PR TGT when paired, UNP TGT when not;
    /// under any other at TARGETS, lifted by DWELL when dwelled.
    /// </summary>
    private SKColor EramTargetColor(ScopeTrack track, ScopePalette palette, ScopeBrightness brightness)
    {
        SKColor color = SymbolColorOf(track, palette);
        if (_eram is not { } eram)
        {
            return ScopeBrightness.Apply(color, Lifted(track, brightness.Targets, brightness.Dwell));
        }

        EramBcg bcg = IsPaired(track) ? EramBcg.PairedTarget : EramBcg.UnpairedTarget;
        return EramBrightness.Scale(color, bcg, eram[bcg]);
    }

    /// <summary>
    /// An ERAM-look history's colour: under the ERAM profile at PR HST when paired, UNP HST when not; under any other at
    /// HIST (<paramref name="percent"/>).
    /// </summary>
    private SKColor EramHistoryColor(ScopeTrack track, int percent)
    {
        if (_eram is not { } eram)
        {
            return ScopeBrightness.Apply(EramGlyphs.HistoryColor, percent);
        }

        EramBcg bcg = IsPaired(track) ? EramBcg.PairedHistory : EramBcg.UnpairedHistory;
        return EramBrightness.Scale(EramGlyphs.HistoryColor, bcg, eram[bcg]);
    }

    /// <summary>The LDB value an ERAM-look limited or partial block draws at under the ERAM profile; null for any other block.</summary>
    private int? EramLdbOf(ScopeTrack track) =>
        ((_eram is { } eram) && track.EramLook && (track.Level is ScopeBlockLevel.Limited or ScopeBlockLevel.Partial)) ? eram[EramBcg.Ldb] : null;

    /// <summary>
    /// <paramref name="color"/> scaled to ON-FREQ when <paramref name="field"/> is an ERAM-look track's VCI under the ERAM
    /// profile.
    /// </summary>
    private SKColor EramOnFreqScaled(ScopeTrack track, FieldRect field, SKColor color) =>
        ((_eram is { } eram) && track.EramLook && field.Style.HasFlag(ScopeFieldStyle.Vci))
            ? EramBrightness.Scale(color, EramBcg.OnFreq, eram[EramBcg.OnFreq])
            : color;

    /// <summary>
    /// <paramref name="percent"/>, lifted by <paramref name="dwell"/> when <paramref name="track"/> is dwelled.
    /// </summary>
    private static int Lifted(ScopeTrack track, int percent, int dwell) => track.IsDwelled ? ScopeBrightness.Lift(percent, dwell) : percent;

    /// <summary>
    /// The group percent <paramref name="field"/> draws at before the dwell lift: the ERAM line 4 at FDB plus LINE 4, clamped
    /// to 0 to 100; a <see cref="ScopeFieldStyle.Dimmed"/> field (a suppressed STARS pair's CA line) at half ALERTS; any other
    /// alert token at ALERTS; any other field at FDB.
    /// </summary>
    internal static int FieldPercent(FieldRect field, ScopeBrightness brightness)
    {
        if (field.Slot.IsLine4())
        {
            return Math.Clamp(brightness.Fdb + brightness.Line4, 0, 100);
        }

        if (field.Style.HasFlag(ScopeFieldStyle.Dimmed))
        {
            return brightness.Alerts / 2;
        }

        return IsAlertToken(field.Token) ? brightness.Alerts : brightness.Fdb;
    }

    /// <summary>Whether <paramref name="token"/> is one the ALERTS group dims: conflict, no landing clearance, ATPA.</summary>
    private static bool IsAlertToken(ScopeColorToken token) =>
        token is ScopeColorToken.ConflictAlert or ScopeColorToken.NoLandingClearance or ScopeColorToken.AtpaWarning or ScopeColorToken.AtpaAlert;

    /// <summary>
    /// Draws <paramref name="field"/> in <paramref name="color"/>, its token's colour at its brightness; the squawk-mismatch
    /// pulse's off phase dims its tail, dwelled or not.
    /// </summary>
    private void DrawField(SKCanvas canvas, FieldRect field, SKFont font, SKColor color)
    {
        if (field.Style.HasFlag(ScopeFieldStyle.DimTail))
        {
            DrawDimTail(canvas, field, font, color, Dim(color, DimTailBrightness));
        }
        else
        {
            _textPaint.Color = color;
            // A field rect spans the font's ascent budget above its baseline, so the baseline is the rect's bottom.
            DrawTextAt(canvas, field.Text, new SKPoint(field.Rect.Left, field.Rect.Bottom), font, _textPaint);
        }

        if (field.Style.HasFlag(ScopeFieldStyle.Strikethrough))
        {
            DrawStrikethrough(canvas, field, font, color);
        }

        float? pitch = GlyphPitchOf(font);
        if ((field.Style & (ScopeFieldStyle.ArrowUp | ScopeFieldStyle.ArrowDown)) != 0)
        {
            DrawArrow(canvas, field, font, color, pitch);
        }

        if (field.Style.HasFlag(ScopeFieldStyle.HsfIndicator))
        {
            DrawCellPath(canvas, field, font, color, cell => HsfPath(field, font, cell, pitch));
        }

        if (field.Style.HasFlag(ScopeFieldStyle.Vci))
        {
            DrawCellPath(canvas, field, font, color, cell => VciPath(field, font, cell, pitch));
        }

        if (field.Style.HasFlag(ScopeFieldStyle.AltitudeMismatch))
        {
            DrawCellPath(canvas, field, font, color, cell => NotEqualPath(field, font, cell, pitch));
        }

        if (field.Style.HasFlag(ScopeFieldStyle.CaInhibitMark))
        {
            DrawCaInhibitMark(canvas, field, font, color);
        }
    }

    /// <summary>
    /// Fills the CA-inhibited triangle (<see cref="CaInhibitPath"/>) in <paramref name="color"/> in the last cell of
    /// <paramref name="field"/>'s text, the <see cref="TrackPresenter.EramArrowCell"/> after the callsign. A path rather than
    /// U+25B2, since the block's monospace face is the first of a fallback list the platform has, whose coverage varies.
    /// </summary>
    private void DrawCaInhibitMark(SKCanvas canvas, FieldRect field, SKFont font, SKColor color)
    {
        int cell = field.Text.LastIndexOf(TrackPresenter.EramArrowCell, StringComparison.Ordinal);
        if (cell < 0)
        {
            return;
        }

        using SKPath path = CaInhibitPath(field, font, cell, GlyphPitchOf(font));
        _markFillPaint.Color = color;
        canvas.DrawPath(path, _markFillPaint);
    }

    /// <summary>
    /// The CA-inhibited triangle in cell <paramref name="cell"/> of <paramref name="field"/>: apex up, its base on the
    /// baseline, the cap height tall and eight tenths of the cell wide, centred in the cell.
    /// </summary>
    internal static SKPath CaInhibitPath(FieldRect field, SKFont font, int cell, float? glyphPitch)
    {
        (float left, float width, float capHeight) = CellOf(field, font, cell, glyphPitch);
        float bottom = field.Rect.Bottom;
        float x = left + (width / 2f);
        float half = width * 0.4f;

        var path = new SKPath();
        path.MoveTo(x - half, bottom);
        path.LineTo(x, bottom - capHeight);
        path.LineTo(x + half, bottom);
        path.Close();
        return path;
    }

    /// <summary>
    /// Strokes the glyph <paramref name="buildPath"/> builds in the monospace cell <see cref="TrackPresenter.EramArrowCell"/>
    /// holds in <paramref name="field"/>'s text (the arrow, the HSF indicator, the VCI, the ≠); nothing when the text holds no
    /// cell. Realistic text draws it on the pixel grid in the field's colour; compact text keeps the antialiased stroke.
    /// </summary>
    private void DrawCellPath(SKCanvas canvas, FieldRect field, SKFont font, SKColor color, Func<int, SKPath> buildPath)
    {
        int cell = field.Text.IndexOf(TrackPresenter.EramArrowCell, StringComparison.Ordinal);
        if (cell < 0)
        {
            return;
        }

        using SKPath path = buildPath(cell);
        if (GlyphPitchOf(font) is { } pitch)
        {
            var origin = new SKPoint(CellOf(field, font, cell, pitch).Left, field.Rect.Bottom);
            DrawPixelCellPath(canvas, path, font, color, origin);
            return;
        }

        _arrowPaint.Color = color;
        _arrowPaint.StrokeWidth = MathF.Max(1f, font.Size / 10f);
        canvas.DrawPath(path, _arrowPaint);
    }

    /// <summary>
    /// Strokes <paramref name="path"/> as the realistic strike's own bitmaps draw beside it: no antialiasing, a whole-pixel
    /// stroke, and its <paramref name="origin"/> snapped to whole pixels, so each pixel is the block colour or empty.
    /// </summary>
    private void DrawPixelCellPath(SKCanvas canvas, SKPath path, SKFont font, SKColor color, SKPoint origin)
    {
        _pixelMarkPaint.Color = color;
        _pixelMarkPaint.StrokeWidth = MathF.Max(1f, SnapToPixel(font.Size / 10f));
        int save = canvas.Save();
        canvas.Translate(SnapToPixel(origin.X) - origin.X, SnapToPixel(origin.Y) - origin.Y);
        canvas.DrawPath(path, _pixelMarkPaint);
        canvas.RestoreToCount(save);
    }

    /// <summary>
    /// <paramref name="value"/> snapped to the whole pixel Skia draws a glyph origin at: halves round away from zero.
    /// </summary>
    private static float SnapToPixel(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Draws <paramref name="field"/>'s ERAM climb or descend arrow in <paramref name="color"/>: the realistic strike's own
    /// glyph in the cell <see cref="TrackPresenter.EramArrowCell"/> holds (<paramref name="pitch"/> is the realistic glyph
    /// pitch), or the stroked <see cref="ArrowPath"/> the compact font draws.
    /// </summary>
    private void DrawArrow(SKCanvas canvas, FieldRect field, SKFont font, SKColor color, float? pitch)
    {
        if (pitch is { } realisticPitch)
        {
            DrawArrowGlyph(canvas, field, font, color, realisticPitch);
            return;
        }

        bool up = field.Style.HasFlag(ScopeFieldStyle.ArrowUp);
        DrawCellPath(canvas, field, font, color, cell => ArrowPath(field, font, cell, up));
    }

    /// <summary>
    /// Draws the ERAM climb or descend arrow as the realistic strike's own glyph (U+2191 or U+2193) in the cell
    /// <see cref="TrackPresenter.EramArrowCell"/> holds in <paramref name="field"/>'s text, at that cell's origin
    /// (<paramref name="pitch"/> apart) in the field's own font and paint, so it is the aliased bitmap beside the block's
    /// other glyphs; nothing when the text holds no cell.
    /// </summary>
    private void DrawArrowGlyph(SKCanvas canvas, FieldRect field, SKFont font, SKColor color, float pitch)
    {
        int cell = field.Text.IndexOf(TrackPresenter.EramArrowCell, StringComparison.Ordinal);
        if (cell < 0)
        {
            return;
        }

        _textPaint.Color = color;
        string glyph = field.Style.HasFlag(ScopeFieldStyle.ArrowUp) ? "↑" : "↓";
        DrawTextAt(canvas, glyph, new SKPoint(field.Rect.Left + (cell * pitch), field.Rect.Bottom), font, _textPaint);
    }

    /// <summary>
    /// Where cell <paramref name="cell"/> of <paramref name="field"/> sits: its left edge, its width and the font's cap height
    /// (seven tenths of the size when the font reports none). With <paramref name="glyphPitch"/> (realistic text) every width
    /// is a whole number of glyph pitches, as the text draws; without it the font measures them.
    /// </summary>
    private static (float Left, float Width, float CapHeight) CellOf(FieldRect field, SKFont font, int cell, float? glyphPitch) =>
        (
            field.Rect.Left + (glyphPitch is { } before ? cell * before : font.MeasureText(field.Text[..cell])),
            glyphPitch is { } pitch ? TrackPresenter.EramArrowCell.Length * pitch : font.MeasureText(TrackPresenter.EramArrowCell),
            font.Metrics.CapHeight > 0 ? font.Metrics.CapHeight : font.Size * 0.7f
        );

    /// <summary>
    /// The VCI path in cell <paramref name="cell"/> of <paramref name="field"/>: three concentric quarter arcs about the cell's
    /// bottom-left corner, opening up and right, the largest as wide as the cell or as tall as the cap height.
    /// </summary>
    internal static SKPath VciPath(FieldRect field, SKFont font, int cell, float? glyphPitch)
    {
        (float left, float width, float capHeight) = CellOf(field, font, cell, glyphPitch);
        float radius = MathF.Min(width, capHeight) * 0.9f;
        float cx = left + (width * 0.05f);
        float cy = field.Rect.Bottom;

        var path = new SKPath();
        foreach (float scale in VciArcScales)
        {
            float r = radius * scale;
            path.AddArc(new SKRect(cx - r, cy - r, cx + r, cy + r), -90f, 90f);
        }
        return path;
    }

    /// <summary>
    /// The ↴ path in cell <paramref name="cell"/> of <paramref name="field"/>: a stroke rightwards a quarter of the cap height
    /// below the cap line, then down to the baseline, with a downward head at its foot.
    /// </summary>
    internal static SKPath HsfPath(FieldRect field, SKFont font, int cell, float? glyphPitch)
    {
        (float left, float width, float capHeight) = CellOf(field, font, cell, glyphPitch);
        float bottom = field.Rect.Bottom;
        float y = bottom - (capHeight * 0.75f);
        float x = left + (width * 0.65f);
        float head = width * 0.3f;

        var path = new SKPath();
        path.MoveTo(left + (width * 0.1f), y);
        path.LineTo(x, y);
        path.LineTo(x, bottom);
        path.MoveTo(x - head, bottom - head);
        path.LineTo(x, bottom);
        path.LineTo(x + head, bottom - head);
        return path;
    }

    /// <summary>
    /// The ≠ path in cell <paramref name="cell"/> of <paramref name="field"/>: two bars across 0.12 to 0.88 of the cell at 0.62
    /// and 0.30 of the cap height above the baseline, the upper first, then a diagonal from 0.72 of the cell at 0.95 of the cap
    /// height down to 0.28 of the cell a twentieth of the cap height below the baseline.
    /// </summary>
    internal static SKPath NotEqualPath(FieldRect field, SKFont font, int cell, float? glyphPitch)
    {
        (float left, float width, float capHeight) = CellOf(field, font, cell, glyphPitch);
        float baseline = field.Rect.Bottom;
        float barLeft = left + (width * 0.12f);
        float barRight = left + (width * 0.88f);

        var path = new SKPath();
        foreach (float height in NotEqualBarHeights)
        {
            float y = baseline - (capHeight * height);
            path.MoveTo(barLeft, y);
            path.LineTo(barRight, y);
        }
        path.MoveTo(left + (width * 0.72f), baseline - (capHeight * 0.95f));
        path.LineTo(left + (width * 0.28f), baseline + (capHeight * 0.05f));
        return path;
    }

    /// <summary>
    /// The ERAM climb or descend arrow's path in cell <paramref name="cell"/> of <paramref name="field"/>: a shaft from the
    /// baseline to the cap height with a head at the pointed end.
    /// </summary>
    internal static SKPath ArrowPath(FieldRect field, SKFont font, int cell, bool up)
    {
        (float left, float width, float capHeight) = CellOf(field, font, cell, glyphPitch: null);
        float bottom = field.Rect.Bottom;
        float top = bottom - capHeight;
        float x = left + (width / 2f);
        float head = width * 0.35f;
        float tip = up ? top : bottom;
        float barb = up ? top + head : bottom - head;

        var path = new SKPath();
        path.MoveTo(x, bottom);
        path.LineTo(x, top);
        path.MoveTo(x - head, barb);
        path.LineTo(x, tip);
        path.LineTo(x + head, barb);
        return path;
    }

    /// <summary>
    /// Draws the text before the first space at <paramref name="color"/>, then the rest (its leading space included) at
    /// <paramref name="tailColor"/>, placed as <c>TargetColors.DrawSquawkMismatchLine</c> places its head and tail, which the
    /// Ground view still uses for its squawk-mismatch lines.
    /// </summary>
    private void DrawDimTail(SKCanvas canvas, FieldRect field, SKFont font, SKColor color, SKColor tailColor)
    {
        string text = field.Text;
        float x = field.Rect.Left;
        float baseline = field.Rect.Bottom;
        int space = text.IndexOf(' ');
        string head = space < 0 ? text : text[..space];
        _textPaint.Color = color;
        DrawTextAt(canvas, head, new SKPoint(x, baseline), font, _textPaint);
        if (space < 0)
        {
            return;
        }

        float headWidth = TextWidth(font, head);
        _textPaint.Color = tailColor;
        DrawTextAt(canvas, text[space..], new SKPoint(x + headWidth, baseline), font, _textPaint);
    }

    /// <summary>A line across <paramref name="field"/> at the font's strikeout position (the ModeC strike).</summary>
    private void DrawStrikethrough(SKCanvas canvas, FieldRect field, SKFont font, SKColor color)
    {
        SKFontMetrics metrics = font.Metrics;
        // StrikeoutPosition is negative (above the baseline); a font that reports none falls back to a third of its size.
        float strikeOffset = metrics.StrikeoutPosition.GetValueOrDefault();
        if (strikeOffset == 0)
        {
            strikeOffset = -font.Size / 3f;
        }
        float strikeY = field.Rect.Bottom + strikeOffset;
        _strikethroughPaint.Color = color;
        _strikethroughPaint.StrokeWidth = MathF.Max(1f, metrics.StrikeoutThickness.GetValueOrDefault());
        canvas.DrawLine(field.Rect.Left, strikeY, field.Rect.Right, strikeY, _strikethroughPaint);
    }

    /// <summary>Scales <paramref name="color"/>'s RGB toward black by <paramref name="factor"/>, keeping its alpha.</summary>
    private static SKColor Dim(SKColor color, float factor) =>
        new((byte)(color.Red * factor), (byte)(color.Green * factor), (byte)(color.Blue * factor), color.Alpha);

    /// <summary>
    /// The colour of <paramref name="track"/>'s leader, dwell box and every <see cref="ScopeColorToken.Default"/> field, at the
    /// stale alpha when it coasts, unless it is dwelled: a dwelled block skips the stale alpha.
    /// </summary>
    internal static SKColor BlockColorOf(ScopeTrack track, ScopePalette palette)
    {
        SKColor color = track.EramLook ? ResolveEramBlockColor(track, palette) : ResolveBlockColor(track.BlockColor, palette);
        return track.IsDwelled ? color : Stale(track, color);
    }

    /// <summary>
    /// The colour of <paramref name="track"/>'s symbol: the selected colour when selected, else its tint, else the symbol blue
    /// (an ERAM-symbol track's target glyph: the target yellow), at the stale alpha when it coasts. The highlight and student colours
    /// leave the symbol alone.
    /// </summary>
    internal static SKColor SymbolColorOf(ScopeTrack track, ScopePalette palette)
    {
        SKColor? tint = track.Tint switch
        {
            ScopeTintRole.AssignedToMe => palette.AssignedToMe,
            ScopeTintRole.Unassigned => palette.Unassigned,
            ScopeTintRole.AssignedToOther => palette.AssignedToOther,
            _ => null,
        };
        SKColor plain = track.EramSymbolLook ? EramGlyphs.TargetColor : SymbolColor;
        return Stale(track, track.IsSelected ? palette.SelectedSymbol : (tint ?? plain));
    }

    /// <summary>
    /// An ERAM-look block's colour: the middle-click highlight, else the user's RPO tint when set, else ERAM yellow
    /// (<see cref="EramDefaultBlockColor"/>); the student's ownership colours do not apply, as ERAM shows no ownership colour.
    /// </summary>
    private static SKColor ResolveEramBlockColor(ScopeTrack track, ScopePalette palette)
    {
        SKColor yellow = EramDefaultBlockColor(track.Level);
        return track.BlockColor switch
        {
            ScopeBlockColor.Highlighted => HighlightColor,
            ScopeBlockColor.AssignedToMe => palette.AssignedToMe ?? yellow,
            ScopeBlockColor.Unassigned => palette.Unassigned ?? yellow,
            ScopeBlockColor.AssignedToOther => palette.AssignedToOther ?? yellow,
            _ => yellow,
        };
    }

    /// <summary>The ERAM LDB yellow for a Limited or Partial block, the FDB yellow for any other.</summary>
    private static SKColor EramDefaultBlockColor(ScopeBlockLevel level) =>
        (level is ScopeBlockLevel.Limited or ScopeBlockLevel.Partial) ? EramGlyphs.LdbColor : EramGlyphs.FdbColor;

    /// <summary>
    /// Where an ERAM-look track's leader starts: <see cref="EramGlyphs.LeaderAnchorOffsetPx"/> out from the target toward
    /// <see cref="LeaderEnd"/>; null when the block's edge is no farther than that, so no leader draws.
    /// </summary>
    internal static SKPoint? EramLeaderStart(ScopeTrack track)
    {
        SKPoint end = LeaderEnd(track);
        float dx = end.X - track.Symbol.X;
        float dy = end.Y - track.Symbol.Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length <= EramGlyphs.LeaderAnchorOffsetPx)
        {
            return null;
        }

        float k = EramGlyphs.LeaderAnchorOffsetPx / length;
        return new SKPoint(track.Symbol.X + (dx * k), track.Symbol.Y + (dy * k));
    }

    /// <summary>The colour <paramref name="token"/> draws in; <see cref="ScopeColorToken.Default"/> takes <paramref name="block"/>.</summary>
    internal static SKColor ColorFor(ScopeColorToken token, SKColor block) =>
        token switch
        {
            ScopeColorToken.TypeMismatch => TypeMismatchColor,
            ScopeColorToken.MvaBelow => MvaBelowColor,
            ScopeColorToken.MvaAt => MvaAtColor,
            ScopeColorToken.Note => NoteColor,
            ScopeColorToken.NoLandingClearance => NoLandingClearanceColor,
            ScopeColorToken.ConflictAlert => ConflictAlertColor,
            ScopeColorToken.AtpaWarning => AtpaWarningColor,
            ScopeColorToken.AtpaAlert => AtpaAlertColor,
            ScopeColorToken.Pointout => StarsPointoutColor,
            ScopeColorToken.EramPointoutPending => EramPointoutPendingColor,
            ScopeColorToken.EramPointoutAcknowledged => EramPointoutAcknowledgedColor,
            _ => block,
        };

    private static SKColor ResolveBlockColor(ScopeBlockColor role, ScopePalette palette) =>
        role switch
        {
            ScopeBlockColor.StudentOwned => StarsOwnedColor,
            ScopeBlockColor.StudentUnowned => StarsUnownedColor,
            ScopeBlockColor.StudentPointout => StarsPointoutColor,
            ScopeBlockColor.StudentHighlighted => StarsHighlightColor,
            ScopeBlockColor.Highlighted => HighlightColor,
            ScopeBlockColor.AssignedToMe => palette.AssignedToMe ?? BlockColor,
            ScopeBlockColor.Unassigned => palette.Unassigned ?? BlockColor,
            ScopeBlockColor.AssignedToOther => palette.AssignedToOther ?? BlockColor,
            _ => BlockColor,
        };

    private static SKColor Stale(ScopeTrack track, SKColor color) => track.IsStale ? color.WithAlpha(StaleAlpha) : color;

    /// <summary>
    /// Where <paramref name="track"/>'s leader ends: an ERAM-look full block's at <see cref="EramLeaderEnd"/>; any other block's at
    /// the nearest point of the text bounds, so column 0 never moves it (CRC attaches the leader to the fields box).
    /// </summary>
    internal static SKPoint LeaderEnd(ScopeTrack track) =>
        (track.EramLook && (track.Level is ScopeBlockLevel.Full or ScopeBlockLevel.Dwell))
            ? EramLeaderEnd(track)
            : ClampToBlockEdge(track.Symbol, track.Block.TextBounds);

    /// <summary>
    /// Where an ERAM-look full block's leader ends, <see cref="EramGlyphs.BlockGapPx"/> off its text box so it never crosses it.
    /// With the target outside the box's horizontal span widened by the gap (CRC's default to the east, or any block beside its
    /// target), beside the box at its third row (<see cref="EramSideLeaderEnd"/>), which at the default is the mock's lane A2
    /// end. With the target under or over the box (the N or S slot, a block dragged above or below), off the near edge
    /// (<see cref="EramEdgeLeaderEnd"/>).
    /// </summary>
    private static SKPoint EramLeaderEnd(ScopeTrack track)
    {
        SKRect text = track.Block.TextBounds;
        float x = track.Symbol.X;
        bool beside = (x < text.Left - EramGlyphs.BlockGapPx) || (x > text.Right + EramGlyphs.BlockGapPx);
        return beside ? EramSideLeaderEnd(track, text) : EramEdgeLeaderEnd(track.Symbol, text);
    }

    /// <summary>
    /// The leader end beside <paramref name="text"/>: <see cref="EramGlyphs.BlockGapPx"/> off its left edge when its centre is
    /// right of the target, else off its right, level with <see cref="EramGlyphs.LeaderRow"/> row pitches below its top (the
    /// third row).
    /// </summary>
    private static SKPoint EramSideLeaderEnd(ScopeTrack track, SKRect text)
    {
        float x = (text.MidX >= track.Symbol.X) ? text.Left - EramGlyphs.BlockGapPx : text.Right + EramGlyphs.BlockGapPx;
        return new SKPoint(x, text.Top + (EramGlyphs.LeaderRow * track.EramRowPitch));
    }

    /// <summary>
    /// The leader end off <paramref name="text"/>'s near top or bottom edge: at the target's x clamped into the box's span,
    /// <see cref="EramGlyphs.BlockGapPx"/> below the box when the target is below it, above when above; a target level with
    /// the box keeps its own y, so the leader is too short to draw.
    /// </summary>
    private static SKPoint EramEdgeLeaderEnd(SKPoint symbol, SKRect text) =>
        new(Math.Clamp(symbol.X, text.Left, text.Right), Math.Clamp(symbol.Y, text.Top - EramGlyphs.BlockGapPx, text.Bottom + EramGlyphs.BlockGapPx));

    /// <summary>The rect a selected track's border is drawn on: its text block, so column 0 never moves it.</summary>
    internal static SKRect SelectionBorder(ScopeTrack track) => track.Block.TextBounds;

    /// <summary>The point on <paramref name="rect"/>'s edge nearest <paramref name="point"/>, or the point itself when inside.</summary>
    private static SKPoint ClampToBlockEdge(SKPoint point, SKRect rect) =>
        rect.Contains(point.X, point.Y) ? point : new SKPoint(Math.Clamp(point.X, rect.Left, rect.Right), Math.Clamp(point.Y, rect.Top, rect.Bottom));
}
