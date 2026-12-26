using System.Collections;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Situation;

namespace Yaat.Client.Models;

/// <summary>One queued command in the expanded aircraft row.</summary>
/// <param name="Number">"[n]", or empty for an active command.</param>
/// <param name="Reason">What it waits on, at the clock the row was composed for.</param>
/// <param name="Command">What it does.</param>
public sealed record PendingCommandRow(string Number, string Reason, string Command)
{
    internal static PendingCommandRow From(PendingCommandItem item, double scenarioElapsedSeconds) =>
        new(item.Number == 0 ? "" : $"[{item.Number}]", PendingCommandText.ReasonText(item, scenarioElapsedSeconds), item.Command);
}

public partial class AircraftModel : ObservableObject, IMenuAircraft
{
    private static readonly ILogger Log = AppLog.CreateLogger("AircraftModel");

    /// <summary>Every unknown turn-about shape name this aircraft has already been warned of.</summary>
    private readonly HashSet<string> _warnedTurnAboutShapes = [];

    /// <summary>Every unknown stand-departure name this aircraft has already been warned of.</summary>
    private readonly HashSet<string> _warnedStandDepartures = [];

    [ObservableProperty]
    private string _callsign = "";

    /// <summary>The pilot's request awaiting the controller (unanswered or on standby), as the server sends it; null when none is open.</summary>
    [ObservableProperty]
    private PendingPilotRequestDto? _pendingPilotRequest;

    /// <summary>True once the pilot has made initial contact on the frequency.</summary>
    [ObservableProperty]
    private bool _hasMadeInitialContact;

    /// <summary>ERAM interim altitude (QQ), hundreds of feet; null when none.</summary>
    [ObservableProperty]
    private int? _eramInterimAltitude;

    /// <summary>ERAM local interim altitude, hundreds of feet; null when none.</summary>
    [ObservableProperty]
    private int? _eramLocalInterimAltitude;

    /// <summary>ERAM procedure altitude, hundreds of feet; null when none.</summary>
    [ObservableProperty]
    private int? _eramProcedureAltitude;

    /// <summary>ERAM controller-entered reported altitude (CERA), hundreds of feet; null when none.</summary>
    [ObservableProperty]
    private int? _eramControllerEnteredAltitude;

    /// <summary>The ERAM vertical-conformance latch: the track has reached its assigned altitude.</summary>
    [ObservableProperty]
    private bool _eramReachedAssignedAltitude;

    /// <summary>The flight-plan altitude an ERAM viewer is sent, in feet; null when the plan has none.</summary>
    [ObservableProperty]
    private int? _eramPlanAltitudeFeet;

    /// <summary>Whether the transponder has ever reported Mode C (CRC's <c>WasModeCPreviouslyReceived</c>).</summary>
    [ObservableProperty]
    private bool _transponderHasReportedModeC;

    /// <summary>The ERAM track is frozen.</summary>
    [ObservableProperty]
    private bool _eramIsFrozen;

    /// <summary>The ERAM track is a coast (QT) track.</summary>
    [ObservableProperty]
    private bool _eramIsCoastTrack;

    /// <summary>The ERAM track is coasting for lack of radar coverage.</summary>
    [ObservableProperty]
    private bool _eramIsCoverageCoasting;

    /// <summary>The ERAM HSF assigned heading annotation (QS), as entered; null when none.</summary>
    [ObservableProperty]
    private string? _eramAssignedHeading;

    /// <summary>The ERAM HSF assigned speed annotation (QS), as entered; null when none.</summary>
    [ObservableProperty]
    private string? _eramAssignedSpeed;

    /// <summary>The ERAM HSF free text (QS); null when none.</summary>
    [ObservableProperty]
    private string? _eramFreeText;

    /// <summary>The ERAM sector ids that marked the aircraft on frequency (VCI).</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _eramOnFrequencySectorIds = [];

    /// <summary>The ERAM sectors whose Field-A dwell lock holds this track's data block.</summary>
    [ObservableProperty]
    private IReadOnlyList<EramSectorKey> _eramDwellLockedSectors = [];

    /// <summary>The ERAM sectors whose bare <c>QS {FLID}</c> suppressed this track's fourth line (the HSF data).</summary>
    [ObservableProperty]
    private IReadOnlyList<EramSectorKey> _eramFourthLineSuppressedSectors = [];

    /// <summary>The ERAM point outs on this track, the FDB line-0 P/A mark's input; empty when there is none.</summary>
    [ObservableProperty]
    private IReadOnlyList<EramPointoutDto> _eramPointouts = [];

    /// <summary>The label of the ERAM CRR group this track is a member of; null when it is in none.</summary>
    [ObservableProperty]
    private string? _eramCrrGroup;

    /// <summary>The ERAM target is correlated with its flight plan.</summary>
    [ObservableProperty]
    private bool _eramIsCorrelated;

    /// <summary>The ERAM Field E special-purpose-code label is inside its blink window.</summary>
    [ObservableProperty]
    private bool _eramSpcBlinking;

    /// <summary>The handoff peer's ERAM Field E id token (<c>40</c>, <c>L25</c>, <c>UNK</c>); null without a handoff.</summary>
    [ObservableProperty]
    private string? _eramHandoffPeerFieldE;

    /// <summary>The pilot's VATSIM CID, ERAM data block line 3; empty when the server sends none.</summary>
    [ObservableProperty]
    private string _cid = "";

    /// <summary>The destination's ERAM airport character; null when the room ARTCC lists none for it.</summary>
    [ObservableProperty]
    private string? _eramAirportLetter;

    /// <summary>The ERAM radar-target symbol the server computes; null from a server that predates it.</summary>
    [ObservableProperty]
    private EramTargetSymbolType? _eramSymbolType;

    /// <summary>The previous owner's sector id while the recently-accepted indicator is open; null otherwise.</summary>
    [ObservableProperty]
    private string? _eramRecentHandoffFromSectorId;

    /// <summary>The previous owner's facility id while the recently-accepted indicator is open; null otherwise.</summary>
    [ObservableProperty]
    private string? _eramRecentHandoffFromFacilityId;

    /// <summary>The recently-accepted handoff was force-taken (K rather than O); false when the indicator is closed.</summary>
    [ObservableProperty]
    private bool _eramRecentHandoffWasForced;

    /// <summary>The acceptor's ERAM Field E id token while the recently-accepted indicator is open; null otherwise.</summary>
    [ObservableProperty]
    private string? _eramRecentHandoffPeerFieldE;

    /// <summary>
    /// Actual aircraft type — what's physically flying. Read by Tower Cab (out-the-window
    /// datablock), physics/performance lookups, and the operator-facing Aircraft List data
    /// grid (including its right-click menu header). Fixed at spawn and never changed by FP
    /// amendments. Flight-plan-bound surfaces (ASDE-X, FP Editor, flight strips) read
    /// <see cref="FiledAircraftType"/> directly; radar surfaces (STARS-style datablock,
    /// EuroScope tag, radar right-click menu) read <see cref="DisplayAircraftType"/>, which
    /// falls back to this physical value when the filed type is blank.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BaseAircraftType))]
    [NotifyPropertyChangedFor(nameof(Category))]
    [NotifyPropertyChangedFor(nameof(AircraftTypeName))]
    [NotifyPropertyChangedFor(nameof(DisplayAircraftType))]
    [NotifyPropertyChangedFor(nameof(HasFiledTypeMismatch))]
    [NotifyPropertyChangedFor(nameof(FiledTypeMismatchTooltip))]
    private string _aircraftType = "";

    /// <summary>
    /// Bare ICAO designator with wake-turbulence prefix and equipment suffix stripped
    /// (e.g. "H/B763/L" → "B763", "B738/L" → "B738"). Mirrors
    /// <see cref="Yaat.Sim.AircraftState.BaseAircraftType"/> for the client-side view.
    /// </summary>
    public string BaseAircraftType => AircraftState.StripTypePrefix(AircraftType);

    /// <summary>The category of <see cref="AircraftType"/>, as the sim categorizes the aircraft it flies.</summary>
    public AircraftCategory Category => AircraftCategorization.Categorize(AircraftType);

    /// <summary>
    /// Human-readable display name for the bare ICAO designator (e.g. "Cessna Skyhawk 172/Cutlass"
    /// for C172, "Boeing 737-800" for B738). Looked up via <see cref="FaaAircraftDatabase.Get"/>
    /// (which handles wake-prefix stripping, equipment-suffix stripping, and sibling-map
    /// fallback) and then through the curated <see cref="AircraftDisplayNames"/> table seeded
    /// from FAA ACD. Empty when no entry is found.
    /// </summary>
    public string AircraftTypeName
    {
        get
        {
            FaaAircraftRecord? record = FaaAircraftDatabase.Get(AircraftType);
            if (record is not null && AircraftDisplayNames.TryGet(record.IcaoCode, out string? name))
            {
                return name;
            }
            // No sibling/database hit — fall back to a direct lookup on the bare ICAO.
            return AircraftDisplayNames.TryGet(BaseAircraftType, out string? direct) ? direct : "";
        }
    }

    /// <summary>
    /// Filed aircraft type — what the flight plan currently records. Read by ASDE-X, the
    /// Flight Plan Editor, and flight strips. Mutated by FP amendments and may be empty when
    /// an instructor blanks the field. Tower Cab and the Aircraft List data grid are driven
    /// by <see cref="AircraftType"/> instead so blanking the FP type does not blank either
    /// the tower's "out the window" view or the operator's situational awareness grid. The
    /// radar surfaces consume <see cref="DisplayAircraftType"/>, which prefers this filed
    /// value but falls back to <see cref="AircraftType"/> when it is blank — YAAT is an RPO
    /// tool and the radar must never hide a physically-known aircraft type.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(DisplayAircraftType))]
    [NotifyPropertyChangedFor(nameof(HasFiledTypeMismatch))]
    [NotifyPropertyChangedFor(nameof(FiledTypeMismatchTooltip))]
    private string _filedAircraftType = "";

    /// <summary>
    /// Instructor-only hint: the aircraft physically flying is not the type the flight plan files
    /// (e.g. an A388 filed as a B744). The student's STARS surfaces show the filed type, so nothing on
    /// the scope reveals the difference; the radar datablock and the Aircraft List mark it for the
    /// instructor instead. Both sides are compared through
    /// <see cref="Yaat.Sim.AircraftState.IsSameBaseType"/>, so a wake prefix or equipment suffix on one
    /// side only ("H/B763/L" vs "B763") is not a mismatch, and the comparison is case-insensitive. A
    /// blank <see cref="FiledAircraftType"/> means "no filed type" — never a mismatch; a blank
    /// <see cref="AircraftType"/> is a model still being populated, not a mismatch either.
    /// </summary>
    public bool HasFiledTypeMismatch =>
        !string.IsNullOrWhiteSpace(FiledAircraftType)
        && !string.IsNullOrWhiteSpace(AircraftType)
        && !AircraftState.IsSameBaseType(AircraftType, FiledAircraftType);

    /// <summary>
    /// Tooltip for the Aircraft List's filed-type marker, naming the type the flight plan carries
    /// (e.g. "Filed as B744"). Null when there is no <see cref="HasFiledTypeMismatch"/> to explain.
    /// </summary>
    public string? FiledTypeMismatchTooltip => HasFiledTypeMismatch ? $"Filed as {FiledAircraftType}" : null;

    /// <summary>
    /// Aircraft type as the radar surfaces (STARS-style datablock, EuroScope tag, radar
    /// right-click menu header) should display it: prefers <see cref="FiledAircraftType"/>
    /// when set, falls back to <see cref="AircraftType"/> otherwise. Keeps the type visible
    /// on the radar even when the filed FP type was never set or got blanked by an amendment.
    /// </summary>
    public string DisplayAircraftType => string.IsNullOrWhiteSpace(FiledAircraftType) ? AircraftType : FiledAircraftType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadingDisplay))]
    private LatLon _position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadingDisplay))]
    private TrueHeading _heading;

    /// <summary>Live heading in magnetic, 3-digit zero-padded for display (matches the assigned-heading frame).</summary>
    public string HeadingDisplay => CurrentMagneticHeading.ToDisplayString();

    /// <summary>The live heading made magnetic at the aircraft's position.</summary>
    private MagneticHeading CurrentMagneticHeading => Heading.ToMagnetic(MagneticDeclination.GetDeclination(Position));

    /// <summary>
    /// The tug's pose while the aircraft is under tow: the true heading from the nose gear out along the
    /// towbar to the tug, null when no tug is attached. The ground view draws the tug from it.
    /// </summary>
    [ObservableProperty]
    private TrueHeading? _towbarHeading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MachDisplay))]
    private double _altitude;

    [ObservableProperty]
    private double _groundSpeed;

    /// <summary>
    /// The speed the aircraft is commanding, knots, null when it commands none. Tells a parked or held aircraft from one
    /// creeping under command, so the push-route preview plans around the same neighbours the simulation does.
    /// </summary>
    [ObservableProperty]
    private double? _targetSpeedKts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlinkedShadow))]
    private uint _beaconCode;

    [ObservableProperty]
    private uint _assignedBeaconCode;

    // Latched true when the pilot has been told to squawk VFR (SQVFR/SQV). While set, the radar datablock
    // suppresses the assigned-vs-reported beacon-code mismatch flash; released when a new code is assigned.
    [ObservableProperty]
    private bool _commandedSquawkVfr;

    [ObservableProperty]
    private string _transponderMode = "C";

    // Set while the pilot is squawking ident; the sim clears it automatically after
    // AircraftTransponder.IdentDurationSeconds. Drives the dim-pulsing "ID" on the radar datablock.
    [ObservableProperty]
    private bool _isIdenting;

    [ObservableProperty]
    private double _verticalSpeed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignedHeadingDisplay))]
    private MagneticHeading? _assignedHeading;

    /// <summary>
    /// The side the sim turns now onto <see cref="AssignedHeading"/>: +1 right, -1 left, by the commanded direction or the
    /// short way; null with no assigned heading or when already on it. The pilot lens draws the turn on this side.
    /// </summary>
    [ObservableProperty]
    private int? _assignedTurnSide;

    /// <summary>The aircraft's turn rate in degrees per second, as the sim flies it; 0 when the server sent none.</summary>
    [ObservableProperty]
    private double _turnRateDegPerSec;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignedHeadingDisplay))]
    private string _navigatingTo = "";

    public string AssignedHeadingDisplay =>
        !string.IsNullOrEmpty(NavigatingTo) ? NavigatingTo
        : AssignedHeading.HasValue ? AssignedHeading.Value.ToDisplayString()
        : "";

    [ObservableProperty]
    private double? _assignedAltitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignedSpeedDisplay))]
    private double? _assignedSpeed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(HasFlightPlan))]
    private string _departure = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(HasFlightPlan))]
    private string _destination = "";

    // ASDE-style surface fix (exit fix or destination per the airport's ASDE-X/SAID facility config),
    // resolved server-side. Shown on the Ground View datablock and the Aircraft List "Fix" column.
    [ObservableProperty]
    private string _asdexFix = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(HasFlightPlan))]
    [NotifyPropertyChangedFor(nameof(ShowNavRoute))]
    private string _route = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    [NotifyPropertyChangedFor(nameof(FlightRulesDisplay))]
    [NotifyPropertyChangedFor(nameof(IsUnlinkedShadow))]
    private string _flightRules = "IFR";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDisplay))]
    [NotifyPropertyChangedFor(nameof(IsDelayed))]
    private string _status = "";

    public string StatusDisplay => FormatStatus(Status);

    public bool IsDelayed => Status.StartsWith("Delayed", StringComparison.Ordinal);

    /// <summary>
    /// True for any aircraft whose STARS representation is a stationary ghost (no live
    /// surveillance motion). Set in two cases: (1) phantom data blocks created by CRC
    /// <c>DA</c>/<c>VP</c> typing for callsigns with no real aircraft body, and (2) ghost
    /// overlays attached to real scenario aircraft via AID+slew. The Aircraft List filter
    /// uses this together with <see cref="IsGhostOverlay"/> to hide only the phantoms.
    /// </summary>
    [ObservableProperty]
    private bool _isUnsupported;

    /// <summary>
    /// True when <see cref="IsUnsupported"/> is set because a ghost overlay was attached
    /// to an existing scenario aircraft (AID+slew). Distinguishes the overlay-on-real
    /// case from a pure phantom data block so the Aircraft List can keep the row visible.
    /// Clears when the ghost is dropped or auto-merges as the aircraft crosses the STARS
    /// floor.
    /// </summary>
    [ObservableProperty]
    private bool _isGhostOverlay;

    /// <summary>
    /// True for a live-traffic shadow: a real aircraft mirrored from the server's SWIM feed. Read-only until
    /// assumed (<c>ASSUME</c>) — the sim rejects every flight/ground command for it, so the menus offer only
    /// Assume, track/handoff and Delete (hide). Flips to false in the same update that makes it a simulated aircraft.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlinkedShadow))]
    private bool _isLiveTraffic;

    /// <summary>True while the shadow's feed has missed its sweeps and the position is dead-reckoned (coasting).</summary>
    [ObservableProperty]
    private bool _liveTrafficStale;

    /// <summary>Feed the shadow's latest sample came from ("Stars" / "Eram" / "Asdex"); null for simulated aircraft.</summary>
    [ObservableProperty]
    private string? _liveTrafficSource;

    /// <summary>
    /// Seconds since the feed last delivered a sample for the shadow, floored to 5 s steps by the server; null for a
    /// simulated aircraft. The Aircraft List's Age column and the menu header's "Last update" row show it.
    /// </summary>
    [ObservableProperty]
    private int? _liveTrafficAgeSeconds;

    /// <summary>
    /// True for a simulated aircraft that was assumed from the live feed. The only state <c>UNASSUME</c> accepts,
    /// so the menus offer "Release to live feed" exactly for these; back to false when the aircraft becomes a
    /// shadow again.
    /// </summary>
    [ObservableProperty]
    private bool _assumedFromLiveTraffic;

    /// <summary>
    /// True when the sim aircraft has a flight-plan record (the server's <c>AircraftFlightPlan.HasFlightPlan</c>), whatever its
    /// fields. Unlike <see cref="HasFlightPlan"/> it holds for a live shadow's TAIS en-route plan with no airports or route.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlinkedShadow))]
    private bool _hasFlightPlanRecord;

    /// <summary>
    /// True while the displayed altitude rounds to 000 — the aircraft is below the acquisition
    /// floor (AGL &lt; 100 ft, field-elevation adjusted server-side). The radar withholds the target
    /// while set (matching CRC STARS coast/skip); the ground view keeps a ghost overlay visible
    /// across liftoff until this clears.
    /// </summary>
    [ObservableProperty]
    private bool _belowDisplayFloor;

    /// <summary>
    /// True while the aircraft is established on an approach procedure being descended below the MVA
    /// (on final/glideslope, or cleared for a full approach and flying it). Computed server-side via
    /// <c>PhaseList.IsEstablishedOnApproach()</c>; the radar uses it to inhibit the MVA altitude tint
    /// because the procedure provides its own obstacle clearance.
    /// </summary>
    [ObservableProperty]
    private bool _isEstablishedOnApproach;

    private static string FormatStatus(string status)
    {
        if (status.StartsWith("Delayed (", StringComparison.Ordinal) && status.EndsWith("s)", StringComparison.Ordinal))
        {
            ReadOnlySpan<char> numStr = status.AsSpan(9, status.Length - 11);
            if (int.TryParse(numStr, out int seconds))
            {
                int minutes = seconds / 60;
                int secs = seconds % 60;
                return $"Delayed {minutes}:{secs:D2}";
            }
        }
        return status;
    }

    /// <summary>The queued commands as one line each (<see cref="PendingCommandText.Line"/>), composed by <see cref="RefreshPendingText"/>.</summary>
    [ObservableProperty]
    private string _pendingCommands = "";

    /// <summary>The queued commands as the expanded row's columns, composed by <see cref="RefreshPendingText"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingRows))]
    private IReadOnlyList<PendingCommandRow> _pendingRows = [];

    public bool HasPendingRows => PendingRows.Count > 0;

    /// <summary>The queued commands as the server last sent them; <see cref="RefreshPendingText"/> turns them into text.</summary>
    public IReadOnlyList<PendingCommandItem> PendingItems { get; private set; } = [];

    /// <summary>True when a queued command's timer runs, so its text changes with the scenario clock alone.</summary>
    public bool HasPendingTimer => PendingItems.Any(i => i.FiresAtSeconds is not null);

    /// <summary>
    /// Composes <see cref="PendingCommands"/> and <see cref="PendingRows"/> from <see cref="PendingItems"/> at a scenario
    /// second. Each is assigned only when its text changed; returns whether either did.
    /// </summary>
    public bool RefreshPendingText(double scenarioElapsedSeconds)
    {
        string text = string.Join("\n", PendingItems.Select(i => PendingCommandText.Line(i, scenarioElapsedSeconds)));
        bool textChanged = text != PendingCommands;
        if (textChanged)
        {
            PendingCommands = text;
        }

        PendingCommandRow[] rows = [.. PendingItems.Select(i => PendingCommandRow.From(i, scenarioElapsedSeconds))];
        bool rowsChanged = !rows.SequenceEqual(PendingRows);
        if (rowsChanged)
        {
            PendingRows = rows;
        }

        return textChanged || rowsChanged;
    }

    [ObservableProperty]
    private string _currentPhase = "";

    [ObservableProperty]
    private string _assignedRunway = "";

    [ObservableProperty]
    private bool _isOnGround;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseSequenceDisplay))]
    [NotifyPropertyChangedFor(nameof(HasPhases))]
    private string _phaseSequence = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseSequenceDisplay))]
    private int _activePhaseIndex = -1;

    /// <summary>
    /// When true, the scenario has auto-CTL enabled (e.g. GND/APP/CTR positions),
    /// so missing landing clearance should not trigger alerts.
    /// </summary>
    public bool IsAutoClearedToLand { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClearanceDisplay))]
    [NotifyPropertyChangedFor(nameof(ClearanceShorthand))]
    [NotifyPropertyChangedFor(nameof(HasClearance))]
    private string _landingClearance = "";

    /// <summary>
    /// True while the "approaching final without a landing clearance" warning is active for
    /// this aircraft on the current final approach. Drives the flashing red "NoLndgClnc"
    /// datablock line on the radar. Updated by <c>FinalApproachPhase</c> in the sim — cleared
    /// when a landing clearance is granted or the aircraft leaves FinalApproach.
    /// </summary>
    [ObservableProperty]
    private bool _noLandingClearanceWarningActive;

    /// <summary>
    /// The STARS CA inhibit (<c>CA K</c> / <c>CAINH</c>) on the room's shared track, which the student's display honours too:
    /// the Scope's STARS full block draws a triangle after the callsign while it is set (7110.65 §5-14-6.c.4).
    /// </summary>
    [ObservableProperty]
    private bool _isCaInhibited;

    /// <summary>
    /// Callsign of the other member of this aircraft's STARS conflict pair (the pair <c>ScopeStarsConflictGate.PairFor</c> ranks
    /// first), or <c>null</c> when it is in none. This is the ungated automation projection: it names the pair whoever views the
    /// room, for the pause triggers and coaching. The Scope does not read it; it draws STARS conflicts from the pair list through
    /// its viewer's facility gate.
    /// <para>
    /// Unlike every other property here this is <b>not</b> carried on <c>AircraftDto</c> — conflict
    /// alerts are room-level pair state delivered by the separate <c>ConflictAlertsChanged</c>
    /// broadcast, and projected onto both members of each pair by
    /// <c>MainViewModel.ApplyConflictAlerts</c>. It must therefore never be assigned in
    /// <see cref="FromDto"/> or <see cref="UpdateFromDto"/>, or the next per-aircraft update would
    /// clobber it between conflict broadcasts.
    /// </para>
    /// </summary>
    [ObservableProperty]
    private string? _conflictPeerCallsign;

    /// <summary>
    /// Callsign of the aircraft immediately ahead of this one in its ATPA in-trail pairing, or
    /// <c>null</c> when this aircraft is not the trailing member of a pairing. Only the trailing
    /// aircraft carries the pairing; the leader's own fields stay null / 0 / <c>Monitor</c>.
    /// <para>
    /// Like <see cref="ConflictPeerCallsign"/> this is room-level pair state from the separate
    /// <c>AtpaResultsChanged</c> broadcast, projected by <c>MainViewModel.ApplyAtpaResults</c>, and
    /// must never be assigned in <see cref="FromDto"/> or <see cref="UpdateFromDto"/> — the next
    /// per-aircraft update would clobber it between broadcasts.
    /// </para>
    /// <para>
    /// This is the automatic ATPA cone and is never to be conflated with <see cref="TpaType"/> /
    /// <see cref="TpaSize"/>, which are the instructor's manual J-Ring / Cone overlay (issue #189).
    /// </para>
    /// </summary>
    [ObservableProperty]
    private string? _atpaLeadCallsign;

    /// <summary>
    /// Required in-trail separation (nm) for this aircraft's ATPA pairing — the cone's length.
    /// Zero when <see cref="AtpaLeadCallsign"/> is null. Room-level pair state from the
    /// <c>AtpaResultsChanged</c> broadcast; never assigned in <see cref="FromDto"/> or
    /// <see cref="UpdateFromDto"/>. The <b>actual</b> separation is not carried — the radar
    /// recomputes it per frame from the two aircraft's live positions.
    /// </summary>
    [ObservableProperty]
    private double _atpaAllowedSeparationNm;

    /// <summary>
    /// Live advisory level of this aircraft's ATPA pairing (Monitor / Warning / Alert), driving the
    /// cone and in-trail distance colours. <c>Monitor</c> when <see cref="AtpaLeadCallsign"/> is null.
    /// Room-level pair state from the <c>AtpaResultsChanged</c> broadcast; never assigned in
    /// <see cref="FromDto"/> or <see cref="UpdateFromDto"/>.
    /// </summary>
    [ObservableProperty]
    private Yaat.Sim.Data.Vnas.AtpaConeState _atpaConeState;

    /// <summary>
    /// True when a queued <c>ONHS DEL</c> block is armed on this aircraft (or the
    /// per-aircraft <c>PendingAutoDelete</c> flag has been raised). Drives a small
    /// marker in the radar / tower-cab datablock so controllers can see at a glance
    /// which landing aircraft are pre-marked for auto-removal. Cleared by <c>NODEL</c>
    /// and by the auto-delete sweep itself (the aircraft is removed shortly after).
    /// </summary>
    [ObservableProperty]
    private bool _autoDeletePending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClearanceDisplay))]
    [NotifyPropertyChangedFor(nameof(ClearanceShorthand))]
    private string _clearedRunway = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PatternDisplay))]
    [NotifyPropertyChangedFor(nameof(HasPattern))]
    private string _patternDirection = "";

    /// <summary>
    /// When CurrentPhase is "Pattern Entry", classifies how the aircraft is
    /// joining the pattern (Direct / FortyFive / Crosswind / Upwind / Base / Final).
    /// Null when not in a pattern-entry phase.
    /// </summary>
    [ObservableProperty]
    private string? _patternEntryKind;

    /// <summary>
    /// When set, the callsign this aircraft is following (VFR follow / visual
    /// with follow-traffic). Null when not following.
    /// </summary>
    [ObservableProperty]
    private string? _followingCallsign;

    /// <summary>
    /// Callsign of the traffic this aircraft most recently reported in sight (via
    /// RTIS/RTISF). Null until a successful report. Used to gate the "follow this
    /// traffic" context-menu item to traffic the aircraft can actually see.
    /// </summary>
    [ObservableProperty]
    private string? _lastReportedTrafficCallsign;

    /// <summary>
    /// When in <c>Runway Exit</c> or <c>Holding After Exit</c>, the runway being
    /// exited. Distinct from <see cref="AssignedRunway"/> which can change once
    /// the aircraft accepts a taxi clearance. Null otherwise.
    /// </summary>
    [ObservableProperty]
    private string? _exitingRunwayId;

    /// <summary>
    /// When in <c>Crossing Runway</c>, the runway currently being crossed (e.g. "28R/10L").
    /// Distinct from <see cref="AssignedRunway"/>, which holds the aircraft's departure /
    /// destination runway — those differ when an aircraft taxis across one runway to reach
    /// a different departure runway. Null otherwise (or for snapshots pre-dating this field).
    /// </summary>
    [ObservableProperty]
    private string? _crossingRunwayId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNavigationRoute))]
    [NotifyPropertyChangedFor(nameof(ShowNavRoute))]
    [NotifyPropertyChangedFor(nameof(NavigationRouteDisplay))]
    private List<string> _navigationRoute = [];

    /// <summary>The route's fix names as the context menu's read-only view of an aircraft exposes them.</summary>
    IReadOnlyList<string> IMenuAircraft.NavigationRoute => NavigationRoute;

    /// <summary>
    /// Full flown lateral route as projected by the server: each fix's geographic position (arc
    /// vertices, custom fixes, and FRD fixes included) plus any per-fix crossing-restriction label
    /// lines. Drives the Scope's intent path (the pilot lens path and "Show nav route") so it draws the exact path the aircraft flies.
    /// Synthetic arc vertices carry an empty <see cref="NavRouteFixDto.Name"/>; <see cref="NavigationRoute"/>
    /// is the human-readable fix-name list derived from this (arc vertices filtered out).
    /// </summary>
    public List<NavRouteFixDto> NavRouteFixes { get; set; } = [];

    /// <summary>
    /// Server-projected geometry for the active procedure phase (hold racetracks, procedure turns,
    /// open-ended SID coded legs, military route corridors, VFR and airspace-boundary orbit circles) and
    /// for each hold queued at a fix ahead, drawn by the Scope's intent path — paths the flat
    /// <see cref="NavRouteFixes"/> route can't express. Empty unless the aircraft is in such a phase or
    /// has such a hold queued.
    /// </summary>
    public List<NavRouteShapeDto> NavRouteShapes { get; set; } = [];

    private static List<string> DeriveFixNames(List<NavRouteFixDto>? fixes) =>
        fixes is null ? [] : [.. fixes.Where(f => f.Name.Length > 0).Select(f => f.Name)];

    [ObservableProperty]
    private string _equipmentSuffix = "";

    [ObservableProperty]
    private string _icaoEquipmentCodes = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(HasFlightPlan))]
    [NotifyPropertyChangedFor(nameof(ShowNavRoute))]
    private string _activeSidId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(HasFlightPlan))]
    [NotifyPropertyChangedFor(nameof(ShowNavRoute))]
    private string _activeStarId = "";

    [ObservableProperty]
    private string _departureRunway = "";

    [ObservableProperty]
    private string _destinationRunway = "";

    [ObservableProperty]
    private double _indicatedAirspeed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MachDisplay))]
    private double _mach;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignedSpeedDisplay))]
    private double? _assignedMach;

    /// <summary>True while SMAX ("maintain maximum forward speed") is in force; the assigned speed or Mach is its live figure.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignedSpeedDisplay))]
    private bool _speedMax;

    [ObservableProperty]
    private string _wind = "";

    public string MachDisplay => Altitude >= 24000 && Mach >= 0.01 ? $"M.{Mach * 100:F0}" : "";

    public string AssignedSpeedDisplay => SpeedMax ? $"MAX {AssignedFigureDisplay}".TrimEnd() : AssignedFigureDisplay;

    private string AssignedFigureDisplay =>
        AssignedMach.HasValue ? $"M.{AssignedMach.Value * 100:F0}"
        : AssignedSpeed.HasValue ? AssignedSpeed.Value.ToString("F0", CultureInfo.InvariantCulture)
        : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseDisplay))]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    [NotifyPropertyChangedFor(nameof(HasCruise))]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    private int _cruiseAltitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    private int? _blockFloorAltitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    private bool _isVfrOnTop;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    private bool _isAbove;

    /// <summary>The fix of a fix-qualified filed altitude (<c>170/SJC/110</c>), as typed; null for every other form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    private string? _altitudeFix;

    /// <summary>The altitude in feet after <see cref="AltitudeFix"/>; null for every other form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseAltitudeDisplay))]
    private int? _altitudeAfterFixFeet;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseDisplay))]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(FiledSpeedDisplay))]
    [NotifyPropertyChangedFor(nameof(EditorSpeedText))]
    private int _cruiseSpeed;

    /// <summary>The filed Mach number in hundredths (<c>M078</c> is 78); null when the filed speed is not a Mach number.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseDisplay))]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(FiledSpeedDisplay))]
    [NotifyPropertyChangedFor(nameof(EditorSpeedPlaceholder))]
    private int? _cruiseMach;

    /// <summary>Whether the filed speed is classified (<c>SC</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CruiseDisplay))]
    [NotifyPropertyChangedFor(nameof(FlightPlanDisplay))]
    [NotifyPropertyChangedFor(nameof(FiledSpeedDisplay))]
    [NotifyPropertyChangedFor(nameof(EditorSpeedPlaceholder))]
    private bool _isSpeedClassified;

    /// <summary>The filed cruise speed as ERAM writes it (<c>SC</c>, <c>M078</c>, the knots), empty when none is filed.</summary>
    public string FiledSpeedDisplay => AircraftFlightPlan.FormatSpeedField(CruiseSpeed, CruiseMach, IsSpeedClassified);

    private bool IsFiledSpeedMachOrClassified => (CruiseMach is not null) || IsSpeedClassified;

    /// <summary>The flight-plan editor's SPD box text: the knots, or empty (a Mach or classified speed is not editable there).</summary>
    public string EditorSpeedText => CruiseSpeed > 0 ? CruiseSpeed.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>The read-only Mach or classified speed the editor's SPD box shows while empty; null for a knots speed or none.</summary>
    public string? EditorSpeedPlaceholder => IsFiledSpeedMachOrClassified ? FiledSpeedDisplay : null;

    /// <summary>The filed speed with its unit for the flight-plan summaries: knots carry <paramref name="knotsSuffix"/>.</summary>
    private string FiledSpeedWithUnit(string knotsSuffix)
    {
        if (IsFiledSpeedMachOrClassified)
        {
            return FiledSpeedDisplay;
        }
        return CruiseSpeed > 0 ? $"{FiledSpeedDisplay}{knotsSuffix}" : "";
    }

    public bool HasPhases => !string.IsNullOrEmpty(PhaseSequence);

    public string PhaseSequenceDisplay
    {
        get
        {
            if (string.IsNullOrEmpty(PhaseSequence))
            {
                return "";
            }

            string[] parts = PhaseSequence.Split(" > ");
            if (ActivePhaseIndex < 0 || ActivePhaseIndex >= parts.Length)
            {
                return PhaseSequence;
            }

            // The server sends only non-completed phases, so index 0
            // in the split array is the active phase.
            parts[0] = $"[{parts[0]}]";
            return string.Join(" > ", parts);
        }
    }

    public bool HasClearance => !string.IsNullOrEmpty(LandingClearance);

    public string ClearanceDisplay
    {
        get
        {
            if (string.IsNullOrEmpty(LandingClearance))
            {
                return "";
            }

            string humanized = LandingClearance switch
            {
                "ClearedToLand" => "Cleared to land",
                "ClearedForOption" => "Cleared for the option",
                "ClearedTouchAndGo" => "Cleared touch and go",
                "ClearedStopAndGo" => "Cleared stop and go",
                "LineUpAndWait" => "Line up and wait",
                "ClearedForTakeoff" => "Cleared for takeoff",
                _ => LandingClearance,
            };

            if (!string.IsNullOrEmpty(ClearedRunway))
            {
                return $"{humanized} Rwy {RunwayIdentifier.ToDisplayDesignator(ClearedRunway)}";
            }
            return humanized;
        }
    }

    public string ClearanceShorthand
    {
        get
        {
            if (string.IsNullOrEmpty(LandingClearance))
            {
                return "";
            }

            string shorthand = LandingClearance switch
            {
                "ClearedToLand" => "CLAND",
                "ClearedForOption" => "COPT",
                "ClearedTouchAndGo" => "TG",
                "ClearedStopAndGo" => "SG",
                "ClearedLowApproach" => "LA",
                "LineUpAndWait" => "LUAW",
                "ClearedForTakeoff" => "CTO",
                _ => LandingClearance,
            };

            return !string.IsNullOrEmpty(ClearedRunway) ? $"{shorthand} {RunwayIdentifier.ToDisplayDesignator(ClearedRunway)}" : shorthand;
        }
    }

    public bool HasPattern => !string.IsNullOrEmpty(PatternDirection);

    public string PatternDisplay => string.IsNullOrEmpty(PatternDirection) ? "" : $"{PatternDirection} traffic";

    public bool HasNavigationRoute => NavigationRoute.Count > 0;

    public string NavigationRouteDisplay => string.Join(" ", NavigationRoute);

    public bool HasFlightPlan => !string.IsNullOrEmpty(Route) || !string.IsNullOrEmpty(Departure) || !string.IsNullOrEmpty(Destination);

    /// <summary>
    /// The flight rules as the aircraft list and info label show them: <c>UNK</c> for Unknown (SWIM) rules
    /// (<see cref="AircraftFlightPlan.UnknownRules"/>), else <see cref="FlightRules"/> as it is. The plan string stays
    /// <c>UNKNOWN</c>.
    /// </summary>
    public string FlightRulesDisplay => IsUnknownRules ? "UNK" : FlightRules;

    /// <summary>
    /// True for an unlinked live-traffic shadow: an uncorrelated shadow (<see cref="LiveShadowCorrelation.IsUncorrelated"/>:
    /// Unknown rules, or no flight-plan record (<see cref="HasFlightPlanRecord"/>) on a code that is not a VFR conspicuity code,
    /// whatever rules the feed carried) with no owner.
    /// The scope draws it as an unlinked track, beacon code and Mode C with no VFR/IFR marker (docs/live-traffic.md); an owned
    /// one draws as an owned track.
    /// </summary>
    public bool IsUnlinkedShadow =>
        IsLiveTraffic && LiveShadowCorrelation.IsUncorrelated(IsUnknownRules, HasFlightPlanRecord, BeaconCode) && string.IsNullOrEmpty(Owner);

    private bool IsUnknownRules => FlightRules.Equals(AircraftFlightPlan.UnknownRules, StringComparison.OrdinalIgnoreCase);

    public string FlightPlanDisplay
    {
        get
        {
            var parts = new List<string>(4);

            if (!string.IsNullOrEmpty(FlightRules) || !string.IsNullOrEmpty(FiledAircraftType))
            {
                string rulesLabel = IsVfrOnTop ? "OTP" : FlightRulesDisplay;
                parts.Add($"{rulesLabel} {FiledAircraftType}".Trim());
            }

            if (!string.IsNullOrEmpty(Departure) || !string.IsNullOrEmpty(Destination))
            {
                parts.Add($"{Departure}-{Destination}");
            }

            if (CruiseAltitude > 0)
            {
                string altStr = CruiseAltitude >= 18000 ? $"FL{CruiseAltitude / 100}" : $"{CruiseAltitude}";
                string speed = FiledSpeedWithUnit("kt");
                parts.Add(speed.Length > 0 ? $"{altStr}/{speed}" : altStr);
            }

            if (!string.IsNullOrEmpty(ActiveSidId))
            {
                parts.Add($"SID:{ActiveSidId}");
            }
            if (!string.IsNullOrEmpty(ActiveStarId))
            {
                parts.Add($"STAR:{ActiveStarId}");
            }

            string header = string.Join("  ", parts);
            return string.IsNullOrEmpty(Route) ? header : $"{header}\n{Route}";
        }
    }

    public bool ShowNavRoute => HasNavigationRoute && !IsNavRouteOnFiledRoute();

    private bool IsNavRouteOnFiledRoute()
    {
        if (NavigationRoute.Count == 0 || string.IsNullOrEmpty(Route))
        {
            return false;
        }

        var routeFixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in Route.Split(['.', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length >= 2 && "VJTQ".Contains(token[0]) && char.IsDigit(token[1]))
            {
                continue;
            }
            routeFixes.Add(token);
        }

        foreach (string fix in NavigationRoute)
        {
            if (!routeFixes.Contains(fix))
            {
                return false;
            }
        }
        return true;
    }

    public bool HasCruise => CruiseAltitude > 0;

    public string CruiseDisplay
    {
        get
        {
            if (CruiseAltitude <= 0)
            {
                return "";
            }

            string altStr = CruiseAltitude >= 18000 ? $"FL{CruiseAltitude / 100}" : $"{CruiseAltitude}";

            string speed = FiledSpeedWithUnit(" kt");
            return speed.Length > 0 ? $"{altStr} / {speed}" : altStr;
        }
    }

    /// <summary>Reconstructs the filed <see cref="PlannedAltitude"/> from the flattened DTO notation fields.</summary>
    private PlannedAltitude AsPlannedAltitude
    {
        get
        {
            if (BlockFloorAltitude is { } floor)
            {
                return PlannedAltitude.Block(floor, CruiseAltitude);
            }
            if ((AltitudeFix is { } fix) && (AltitudeAfterFixFeet is { } afterFixFeet))
            {
                return PlannedAltitude.UntilFix(CruiseAltitude, fix, afterFixFeet);
            }
            int? alt = CruiseAltitude > 0 ? CruiseAltitude : (int?)null;
            if (IsAbove)
            {
                return PlannedAltitude.Above(CruiseAltitude);
            }
            if (IsVfrOnTop)
            {
                return PlannedAltitude.Otp(alt);
            }
            if (FlightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase))
            {
                return PlannedAltitude.Vfr(alt);
            }
            return alt is { } feet ? PlannedAltitude.Ifr(feet) : PlannedAltitude.None;
        }
    }

    public string CruiseAltitudeDisplay => FlightPlanAltitude.Format(AsPlannedAltitude);

    /// <summary>The cruise of a plain <c>VFR/NNN</c> filed altitude, in feet; null for every other form.</summary>
    public int? FiledVfrCruiseFeet =>
        AsPlannedAltitude is { IsVfr: true, IsVfrOnTop: false, IsAbove: false, BlockFloorFeet: null, AltitudeFix: null, CruiseFeet: { } feet }
            ? feet
            : null;

    /// <summary>The filed altitude in feet (the altitude, or a block's ceiling), as the sim's flight plan reads it; null for none.</summary>
    public int? FiledCruiseFeet => AsPlannedAltitude.CruiseFeet;

    internal static (string Rules, PlannedAltitude Altitude)? ParseAltitudeField(string text) => FlightPlanAltitude.Parse(text);

    [ObservableProperty]
    private string _taxiRoute = "";

    /// <summary>
    /// True when the aircraft has an assigned taxi route with segments still ahead
    /// of it. Drives whether "Resume taxi" appears in the context menu — RES only
    /// resumes a paused route, so we hide it when there's nothing to resume.
    /// </summary>
    [ObservableProperty]
    private bool _hasActiveTaxiRoute;

    /// <summary>
    /// True when the aircraft has no active taxi route but one a TAXI sent on the landing rollout stored behind the runway exit,
    /// started when the exit completes. The ground view draws it, and Give way is offered for it.
    /// </summary>
    [ObservableProperty]
    private bool _hasStoredTaxiRoute;

    /// <summary>
    /// True while the route the aircraft drives (the follow route for a FOLLOWG follower) has a taxiway or spot bar as its
    /// next uncleared hold short ahead, a FOLLOWG follower's controller HS on its follow route included.
    /// </summary>
    [ObservableProperty]
    private bool _hasTaxiwayHoldShortAhead;

    /// <summary>
    /// True while that next uncleared hold short ahead is one a bare RES pre-clears (never a FOLLOWG follower's controller HS, which
    /// stays until it holds there); the menus offer RES to the rolling aircraft on it.
    /// </summary>
    [ObservableProperty]
    private bool _bareResPreClearsAhead;

    /// <summary>
    /// True where the sim refuses a RES: a HOLD broke off a FOLLOWG follow and nothing comes after the hold it ends in, held short
    /// ahead of it included; the menus then offer no RES.
    /// </summary>
    [ObservableProperty]
    private bool _resumeTaxiRefused;

    /// <summary>
    /// The parking / spot the taxi clearance ends at, in command form (<c>@22</c>, <c>$E</c>); empty when none.
    /// The ground overlay needs it to redraw a ramp cut the taxiway sequence alone cannot describe.
    /// </summary>
    [ObservableProperty]
    private string _taxiDestination = "";

    /// <summary>
    /// The shape of the turn about the simulation's taxi route starts with on the taxiway the aircraft stood on, while the
    /// aircraft has not finished that leg; <see cref="TaxiTurnAboutShape.None"/> otherwise. The ground overlay draws exactly
    /// this shape; it never decides one itself.
    /// </summary>
    [ObservableProperty]
    private TaxiTurnAboutShape _taxiTurnAboutShape;

    /// <summary>
    /// The node the pending turn about (<see cref="TaxiTurnAboutShape"/>) turns the aircraft toward: the far end of the
    /// edge it stood mid-way along. Null when no turn about is pending.
    /// </summary>
    [ObservableProperty]
    private int? _taxiTurnAboutTargetNodeId;

    /// <summary>
    /// Kind of active hold: <c>"HoldPosition"</c> for unconditional stop, <c>"GiveWay"</c>
    /// for a controller-issued GIVEWAY relationship, or null when free to move. Mirrored
    /// from <c>AircraftGroundOps.Hold</c> on the server. Drives the ground datablock
    /// status suffix and the right-click menu's hold header.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldStatusDisplay))]
    [NotifyPropertyChangedFor(nameof(IsHeld))]
    private string? _holdKind;

    /// <summary>
    /// Yield target callsign when <see cref="HoldKind"/> is <c>"GiveWay"</c>. Null
    /// for HoldPosition or no hold.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldStatusDisplay))]
    private string? _holdYieldTarget;

    /// <summary>
    /// Callsign this aircraft is auto-yielding to, set by the ground conflict detector for
    /// converging / same-edge-trailing pairs. Display-only — the aircraft is slowing, not held,
    /// so it does NOT set <see cref="IsHeld"/>. Drives the "→{target} (auto)" badge.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldStatusDisplay))]
    private string? _autoYieldTarget;

    /// <summary>
    /// True when <see cref="AutoYieldTarget"/> is a same-edge in-trail follow ("Following") rather
    /// than a converging give-way ("Yielding to"). Drives the right-click menu wording.
    /// </summary>
    [ObservableProperty]
    private bool _autoYieldIsFollowing;

    /// <summary>
    /// Whether the aircraft's push off its stand has not moved it yet and waits for an aircraft in its path. Drives the
    /// "waiting to push" ground state and the BREAK leaf on the pushback menu.
    /// </summary>
    [ObservableProperty]
    private bool _pushWaitsOnStand;

    /// <summary>
    /// 1-based position in the departure line at this aircraft's runway hold-short node, or 0 when not
    /// in a countable line. Computed server-side by <see cref="Yaat.Sim.RunwayDepartureQueue"/>; drives
    /// the "#N" ground-datablock callsign suffix.
    /// </summary>
    [ObservableProperty]
    private int _runwayQueuePosition;

    /// <summary>
    /// Display designator of the runway this aircraft is queued for (e.g. "28R"), empty when not in a line.
    /// Shown next to the ordinal on the ground datablock ("28R #3").
    /// </summary>
    [ObservableProperty]
    private string _runwayQueueRunway = "";

    /// <summary>
    /// Taxiway name of the intersection this aircraft is departing from (e.g. "E"), empty for a full-length
    /// departure or when not in a line. Composed with the runway on the ground datablock ("28R@E #1").
    /// </summary>
    [ObservableProperty]
    private string _runwayQueueIntersection = "";

    /// <summary>
    /// True when the aircraft is under any active hold directive (HoldPosition or
    /// GiveWay). Driven by <see cref="HoldKind"/>. Auto-yield (slowing) is NOT a hold.
    /// </summary>
    public bool IsHeld => !string.IsNullOrEmpty(HoldKind);

    /// <summary>
    /// Compact status string for the ground datablock suffix and the right-click menu header.
    /// A controller hold takes precedence; an auto-detected yield shows "→{target} (auto)".
    /// Empty when there is neither.
    /// </summary>
    public string HoldStatusDisplay =>
        HoldKind switch
        {
            "GiveWay" when !string.IsNullOrEmpty(HoldYieldTarget) => $"→{HoldYieldTarget}",
            "HoldPosition" => "HOLD",
            _ when !string.IsNullOrEmpty(AutoYieldTarget) => $"→{AutoYieldTarget} (auto)",
            _ => string.Empty,
        };

    [ObservableProperty]
    private string _parkingSpot = "";

    [ObservableProperty]
    private string _currentTaxiway = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerDisplay))]
    [NotifyPropertyChangedFor(nameof(IsUnlinkedShadow))]
    private string? _owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerDisplay))]
    private string? _ownerSectorCode;

    /// <summary>
    /// The position symbol the student's STARS scope draws for an owner in another facility, appended to
    /// <see cref="OwnerDisplay"/> as "3Y(1)" unless it repeats the owner's first or last letter or digit. Null when the student's
    /// scope shows the owner's TCP itself.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerDisplay))]
    private string? _studentOwnerSymbol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HandoffDisplay))]
    private string? _handoffPeer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HandoffDisplay))]
    private string? _handoffPeerSectorCode;

    [ObservableProperty]
    private string? _pointoutStatus;

    [ObservableProperty]
    private string? _pointoutToTcpCode;

    [ObservableProperty]
    private string? _ownerFacilityId;

    [ObservableProperty]
    private string? _handoffPeerFacilityId;

    [ObservableProperty]
    private string? _handoffRedirectedByCallsign;

    [ObservableProperty]
    private string? _handoffRedirectedBySectorCode;

    [ObservableProperty]
    private string? _handoffRedirectedByFacilityId;

    [ObservableProperty]
    private string? _pointoutRecipientCode;

    [ObservableProperty]
    private string? _pointoutSenderCode;

    [ObservableProperty]
    private string? _scratchpad1;

    [ObservableProperty]
    private string? _scratchpad2;

    // Destination the student's STARS scope shows in the primary-scratchpad slot when no real SP1
    // is set. Server-resolved and already gated by the student area's display adaptation; the
    // datablock renders it identically to a real SP1, which is what CRC does.
    [ObservableProperty]
    private string? _autoScratchpad1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TempAltDisplay))]
    private int? _temporaryAltitude;

    [ObservableProperty]
    private bool _isAnnotated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpectedApproachDisplay))]
    private string? _activeApproachId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpectedApproachDisplay))]
    private string? _expectedApproach;

    public string ExpectedApproachDisplay => string.IsNullOrEmpty(ActiveApproachId) ? ExpectedApproach ?? "" : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemarks))]
    private string _remarks = "";

    public bool HasRemarks => !string.IsNullOrEmpty(Remarks);

    /// <summary>
    /// Gate the remarks name as a stand (<c>/V/ GATE F14, 28R</c>), shown on the ground datablock as <c>GATE F14</c>
    /// until the aircraft is parked at that stand. Empty when the remarks name no stand, or name only an area
    /// (<c>PARKING SIGNATURE</c>).
    /// </summary>
    public string GateLine =>
        ((_gateRemark.Length > 0) && !string.Equals(ParkingSpot, _gateStand, StringComparison.OrdinalIgnoreCase)) ? _gateRemark : "";

    /// <summary>
    /// The ground datablock's gate line on a layout whose stands are <paramref name="stands"/>: <see cref="GateLine"/> when
    /// the remarks name a gate with a keyword; else <c>GATE C3</c> for a bare <c>/V/ C3</c> remark when the aircraft lands at
    /// <paramref name="layoutAirport"/> (<see cref="NavigationDatabase.AirportIdsMatch"/>), the stands include C3, and it is
    /// not parked at C3; else empty. With no stands (no layout) a bare remark shows no gate.
    /// </summary>
    public string GateLineFor(IReadOnlySet<string>? stands, string? layoutAirport)
    {
        if (GateLine is { Length: > 0 } keyword)
        {
            return keyword;
        }

        bool shown =
            (_bareStand.Length > 0)
            && (stands is not null)
            && stands.Contains(_bareStand)
            && NavigationDatabase.AirportIdsMatch(Destination, layoutAirport)
            && !string.Equals(ParkingSpot, _bareStand, StringComparison.OrdinalIgnoreCase);
        return shown ? $"GATE {_bareStand}" : "";
    }

    // Parsed once when Remarks changes, never per frame: the stand a keyword remark names and the line it renders as, and the
    // stand a bare "/V/ C3" remark would name (only when no keyword remark names any parking), checked against a layout later.
    private string _gateStand = "";
    private string _gateRemark = "";
    private string _bareStand = "";

    partial void OnRemarksChanged(string value)
    {
        ParkingRemark? keyword = FlightPlanParking.Parse(value);
        _gateStand = keyword?.Stand ?? "";
        _gateRemark = (_gateStand.Length > 0) ? $"GATE {_gateStand}" : "";
        _bareStand = (keyword is null) ? (FlightPlanParking.ParseBareStand(value) ?? "") : "";
        OnPropertyChanged(nameof(GateLine));
    }

    partial void OnParkingSpotChanged(string value) => OnPropertyChanged(nameof(GateLine));

    /// <summary>Instructor freetext note, shown as an extra datablock line on radar + ground.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = "";

    public bool HasNote => !string.IsNullOrEmpty(Note);

    [ObservableProperty]
    private string _cwtCode = "";

    // Student-scope STARS view projected by the server (StarsDatablockClassifier). Null when the
    // scenario has no student position. Read by the radar renderer to optionally color the datablock,
    // mark/collapse limited blocks, and orient the leader line to match the student's scope.
    [ObservableProperty]
    private Yaat.Sim.StarsDatablockColor? _studentDatablockColor;

    [ObservableProperty]
    private Yaat.Sim.StarsDatablockLevel? _studentDatablockLevel;

    [ObservableProperty]
    private int? _studentLeaderDirection;

    /// <summary>
    /// Instructor TPA overlay on YAAT's radar (emulates STARS *J/*P): 0=None, 1=J-Ring, 2=Cone.
    /// This is the manual overlay only — the automatic ATPA cone lives on
    /// <see cref="AtpaLeadCallsign"/> / <see cref="AtpaAllowedSeparationNm"/> / <see cref="AtpaConeState"/>
    /// and the two must never be conflated (issue #189).
    /// </summary>
    [ObservableProperty]
    private int _tpaType;

    /// <summary>TPA J-Ring radius / Cone length in nm (only meaningful when <see cref="TpaType"/> != 0).</summary>
    [ObservableProperty]
    private double _tpaSize;

    public string OwnerDisplay
    {
        get
        {
            string owner = OwnerSectorCode ?? Owner ?? "";
            string symbol = StudentOwnerSymbol ?? "";
            bool showsSymbol = (owner.Length > 0) && (symbol.Length > 0) && (!SymbolRepeatsOwner(owner, symbol));
            return showsSymbol ? $"{owner}({symbol})" : owner;
        }
    }

    /// <summary>
    /// True when <paramref name="symbol"/> repeats the first or last letter-or-digit of
    /// <paramref name="owner"/>, so the suffix would only repeat what the owner already shows.
    /// </summary>
    private static bool SymbolRepeatsOwner(string owner, string symbol)
    {
        string? first = null;
        string? last = null;
        foreach (char c in owner)
        {
            if (!char.IsLetterOrDigit(c))
            {
                continue;
            }

            first ??= c.ToString();
            last = c.ToString();
        }

        if (first is null)
        {
            return false;
        }

        return string.Equals(symbol, first, StringComparison.OrdinalIgnoreCase) || string.Equals(symbol, last, StringComparison.OrdinalIgnoreCase);
    }

    public string HandoffDisplay => HandoffPeerSectorCode ?? HandoffPeer ?? "";

    public string TempAltDisplay =>
        TemporaryAltitude.HasValue ? (TemporaryAltitude.Value >= 180 ? $"FL{TemporaryAltitude.Value}" : $"{TemporaryAltitude.Value}") : "";

    public IReadOnlyList<double[]>? PositionHistory { get; set; }

    [ObservableProperty]
    private string? _assignedTo;

    [ObservableProperty]
    private double? _distanceFromFix;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private string _smartStatus = "";

    [ObservableProperty]
    private AircraftStatusSeverity _smartStatusSeverity = AircraftStatusSeverity.Normal;

    [ObservableProperty]
    private AircraftSituation _situation = AircraftSituation.Unknown;

    [ObservableProperty]
    private SituationFlags _situationFlags = SituationFlags.None;

    [ObservableProperty]
    private string? _nextCrossingRunway;

    [ObservableProperty]
    private IReadOnlyList<ExitAheadDto>? _exitsAhead;

    /// <summary>
    /// The deferred reports armed by <c>REPORT</c> (<see cref="AircraftDto.ArmedReports"/>, the sim's projection of its armed
    /// state); null when nothing is armed.
    /// </summary>
    [ObservableProperty]
    private ArmedReportsDto? _armedReports;

    /// <summary>
    /// Where this aircraft's taxi route meets other aircraft's (<see cref="AircraftDto.MeetPoints"/>, predicted by the server's
    /// ground conflict detector): one row per other aircraft at the junction both routes reach; null when it meets none.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<GroundMeetPointDto>? _meetPoints;

    /// <summary>
    /// How the aircraft leaves the stand it is parked on (<see cref="AircraftDto.StandDeparture"/>, computed by the server
    /// from the stand); null when it is not at a stand. The menus hide the push entries for a taxi-out stand.
    /// </summary>
    [ObservableProperty]
    private StandDeparture? _standDeparture;

    /// <summary>The ground track, degrees true (<see cref="AircraftDto.TrueTrack"/>): the traffic-advisory matcher's direction of flight.</summary>
    [ObservableProperty]
    private double _trueTrack;

    /// <summary>
    /// Whether the aircraft is banked past the traffic-advisory matcher's maneuvering threshold
    /// (<see cref="AircraftDto.IsManeuvering"/>).
    /// </summary>
    [ObservableProperty]
    private bool _isManeuvering;

    /// <summary>
    /// Where the aircraft sits in a traffic pattern, as the server's sim classifies it (<see cref="AircraftDto.PatternLeg"/>,
    /// <see cref="AircraftDto.PatternSide"/>, <see cref="AircraftDto.PatternDistanceNm"/>); null when it is not in a pattern.
    /// </summary>
    [ObservableProperty]
    private PatternPosition? _patternPosition;

    // Live CFR release-window badge shown as a prefix in the Aircraft List Info column.
    [ObservableProperty]
    private string _cfrBadge = "";

    [ObservableProperty]
    private bool _hasCfrBadge;

    [ObservableProperty]
    private bool _cfrBadgeExpired;

    /// <summary>
    /// Opt-in transient overlay populated by <see cref="ViewModels.MainViewModel"/> when a
    /// SAY-family or RPO pilot-speech terminal entry arrives. The radar / ground renderers
    /// draw this near the aircraft and drop it once <c>ExpiresAt</c> has passed. Never set
    /// from <see cref="AircraftDto"/> — purely client-side.
    /// </summary>
    [ObservableProperty]
    private AircraftSpeechBubble? _speechBubble;

    /// <summary>
    /// Airport id of the ground layout this aircraft is currently on (server-side
    /// <c>AircraftGroundOps.LayoutAirportId</c>, with the scenario primary airport as a fallback).
    /// Null when airborne / unknown. Read by the radar to decide whether a ground aircraft's
    /// speech bubble needs surfacing because no ground view is currently showing that airport.
    /// </summary>
    public string? GroundAirportId { get; set; }

    /// <inheritdoc />
    public bool IsHeldForRelease { get; set; }

    /// <summary>
    /// AP/1B route the aircraft is cleared into (<c>IR149</c>, <c>AR1</c>), or empty.
    /// </summary>
    public string MilitaryRoute { get; set; } = string.Empty;

    /// <summary>
    /// The route's altitude in the hundreds-of-feet strip form — <c>050B060</c> for a block,
    /// <c>240</c> for a single altitude (FAA JO 7110.65 §4-5-2, §13-1-1). Pre-rendered server-side
    /// from the *resolved MSL* pair actually enforced, not the published notation.
    /// </summary>
    public string MilitaryRouteAltitudeText { get; set; } = string.Empty;

    /// <summary>True when the route is designated for MARSA operations (§9-2-6.c).</summary>
    public bool MilitaryRouteMarsa { get; set; }

    /// <summary>
    /// True when an unfired pattern entry sits in the aircraft's command queue. There is no arrival
    /// phase yet, but a landing/option clearance issued now is pre-issued against that entry — so the
    /// clearance verbs stay applicable in this window.
    /// </summary>
    public bool HasQueuedPatternEntry { get; set; }

    /// <summary>
    /// ClearanceType name of a clearance already pre-issued against that queued entry, or empty.
    /// Distinct from <see cref="LandingClearance"/>, which means the aircraft is cleared on a circuit it
    /// is already flying.
    /// </summary>
    public string PendingLandingClearance { get; set; } = string.Empty;

    /// <inheritdoc />
    public double HeadingDegrees => Heading.Degrees;

    /// <inheritdoc />
    public double MagneticHeadingDegrees => CurrentMagneticHeading.Degrees;

    /// <inheritdoc />
    public double AltitudeFeet => Altitude;

    /// <inheritdoc />
    public double IndicatedAirspeedKnots => IndicatedAirspeed;

    /// <inheritdoc />
    public double GroundSpeedKnots => GroundSpeed;

    /// <inheritdoc />
    public IReadOnlyList<string> RouteFixNames() => FixSuggester.CollectRouteFixNames(this);

    /// <summary>Route and altitude as one label for the Aircraft List and the strip, or empty.</summary>
    public string MilitaryRouteSummary =>
        string.IsNullOrEmpty(MilitaryRoute) ? string.Empty
        : string.IsNullOrEmpty(MilitaryRouteAltitudeText) ? MilitaryRoute
        : $"{MilitaryRoute} {MilitaryRouteAltitudeText}";

    /// <summary>
    /// Absolute-UTC bounds of this aircraft's Call-For-Release window (CFR), or null. Evaluated
    /// against real UTC by the MainViewModel to raise instructor-facing expiry alerts (GitHub issue #230).
    /// </summary>
    public DateTime? CfrWindowStartUtc { get; set; }

    public DateTime? CfrWindowEndUtc { get; set; }

    /// <inheritdoc />
    public bool HasCfrWindow => CfrWindowStartUtc is not null;

    /// <summary>
    /// Recomputes the live CFR release-window badge (Info column) from the window vs <paramref name="nowUtc"/>:
    /// <c>CFR opens M:SS</c> before it opens, <c>CFR M:SS</c> while open, <c>CFR EXP</c> (red) past close.
    /// Shown only while on the ground — it drops at wheels-up. Driven by the view-model's 1 s sweep.
    /// </summary>
    public void UpdateCfrBadge(DateTime nowUtc)
    {
        if (!IsOnGround || CfrWindowStartUtc is not { } start || CfrWindowEndUtc is not { } end)
        {
            CfrBadge = "";
            HasCfrBadge = false;
            CfrBadgeExpired = false;
            return;
        }

        CfrRemaining remaining = CfrCountdown.Evaluate(new ReleaseWindow(start, end), nowUtc);
        (CfrBadge, CfrBadgeExpired) = remaining.Phase switch
        {
            CfrPhase.BeforeOpen => ($"CFR opens {FormatMinSec(remaining.Seconds)}", false),
            CfrPhase.Open => ($"CFR {FormatMinSec(remaining.Seconds)}", false),
            _ => ("CFR EXP", true),
        };
        HasCfrBadge = true;
    }

    private static string FormatMinSec(int seconds) => $"{seconds / 60}:{seconds % 60:D2}";

    /// <summary>
    /// The turn-about shape the server sends by name (<see cref="AircraftDto.TaxiTurnAboutShape"/>): null or empty is
    /// <see cref="TaxiTurnAboutShape.None"/>, and a name this client does not know is treated as none: warned of the first
    /// time this aircraft sends it, logged at Debug on every later update carrying it.
    /// </summary>
    private TaxiTurnAboutShape ParseTaxiTurnAboutShape(string? wire)
    {
        if (string.IsNullOrEmpty(wire))
        {
            return TaxiTurnAboutShape.None;
        }

        if (Enum.TryParse(wire, ignoreCase: false, out TaxiTurnAboutShape shape) && Enum.IsDefined(shape))
        {
            return shape;
        }

        LogLevel level = _warnedTurnAboutShapes.Add(wire) ? LogLevel.Warning : LogLevel.Debug;
        if (Log.IsEnabled(level))
        {
            Log.UnknownTaxiTurnAboutShape(level, Callsign, wire);
        }
        return TaxiTurnAboutShape.None;
    }

    /// <summary>
    /// The stand departure the server sends by name (<see cref="AircraftDto.StandDeparture"/>): null or empty is no stand,
    /// and a name this client does not know is treated as no stand: warned of the first time this aircraft sends it,
    /// logged at Debug on every later update carrying it.
    /// </summary>
    /// <param name="wire">The name the server sent, or null.</param>
    /// <param name="log">The logger the unknown-name line goes to (the model's own logger outside tests).</param>
    /// <returns>The stand departure, or null for no stand and for an unknown name.</returns>
    internal StandDeparture? ParseStandDeparture(string? wire, ILogger log)
    {
        if (string.IsNullOrEmpty(wire))
        {
            return null;
        }

        if (Enum.TryParse(wire, ignoreCase: false, out StandDeparture departure) && Enum.IsDefined(departure))
        {
            return departure;
        }

        LogLevel level = _warnedStandDepartures.Add(wire) ? LogLevel.Warning : LogLevel.Debug;
        if (log.IsEnabled(level))
        {
            log.UnknownStandDeparture(level, Callsign, wire);
        }
        return null;
    }

    public static AircraftModel FromDto(AircraftDto dto, Func<AircraftModel, double?>? computeDistance = null)
    {
        var model = new AircraftModel
        {
            Callsign = dto.Callsign,
            AircraftType = dto.AircraftType,
            FiledAircraftType = dto.FiledAircraftType,
            Position = new LatLon(dto.Latitude, dto.Longitude),
            Heading = new TrueHeading(dto.Heading),
            TowbarHeading = dto.TowbarTrueHeadingDeg.HasValue ? new TrueHeading(dto.TowbarTrueHeadingDeg.Value) : null,
            Altitude = dto.Altitude,
            GroundSpeed = dto.GroundSpeed,
            TargetSpeedKts = dto.TargetSpeedKts,
            BeaconCode = dto.BeaconCode,
            AssignedBeaconCode = dto.AssignedBeaconCode,
            CommandedSquawkVfr = dto.CommandedSquawkVfr,
            TransponderMode = dto.TransponderMode,
            IsIdenting = dto.IsIdenting,
            VerticalSpeed = dto.VerticalSpeed,
            AssignedHeading = dto.AssignedHeading.HasValue ? new MagneticHeading(dto.AssignedHeading.Value) : null,
            AssignedTurnSide = dto.AssignedTurnSide,
            TurnRateDegPerSec = dto.TurnRateDegPerSec,
            NavigatingTo = dto.NavigatingTo,
            AssignedAltitude = dto.AssignedAltitude,
            AssignedSpeed = dto.AssignedSpeed,
            Departure = dto.Departure,
            Destination = dto.Destination,
            AsdexFix = dto.AsdexFix,
            Route = dto.Route,
            Remarks = dto.Remarks,
            Note = dto.Note,
            FlightRules = dto.FlightRules,
            Status = dto.Status,
            PendingItems = dto.PendingItems,
            CurrentPhase = dto.CurrentPhase,
            AssignedRunway = dto.AssignedRunway,
            IsOnGround = dto.IsOnGround,
            GroundAirportId = dto.GroundAirportId,
            IsHeldForRelease = dto.HeldForRelease,
            CfrWindowStartUtc = dto.CfrWindowStartUtc,
            CfrWindowEndUtc = dto.CfrWindowEndUtc,
            PhaseSequence = dto.PhaseSequence,
            ActivePhaseIndex = dto.ActivePhaseIndex,
            LandingClearance = dto.LandingClearance,
            NoLandingClearanceWarningActive = dto.NoLandingClearanceWarningActive,
            IsCaInhibited = dto.IsCaInhibited,
            AutoDeletePending = dto.AutoDeletePending,
            ClearedRunway = dto.ClearedRunway,
            PatternDirection = dto.PatternDirection,
            NavigationRoute = DeriveFixNames(dto.NavigationRoute),
            EquipmentSuffix = dto.EquipmentSuffix,
            IcaoEquipmentCodes = dto.IcaoEquipmentCodes,
            CruiseAltitude = dto.CruiseAltitude,
            BlockFloorAltitude = dto.BlockFloorAltitude,
            IsVfrOnTop = dto.IsVfrOnTop,
            IsAbove = dto.IsAbove,
            AltitudeFix = dto.AltitudeFix,
            AltitudeAfterFixFeet = dto.AltitudeAfterFixFeet,
            CruiseSpeed = dto.CruiseSpeed,
            CruiseMach = dto.CruiseMach,
            IsSpeedClassified = dto.IsSpeedClassified,
            TaxiRoute = dto.TaxiRoute,
            HasActiveTaxiRoute = dto.HasActiveTaxiRoute,
            HasStoredTaxiRoute = dto.HasStoredTaxiRoute,
            HasTaxiwayHoldShortAhead = dto.HasTaxiwayHoldShortAhead,
            BareResPreClearsAhead = dto.BareResPreClearsAhead,
            ResumeTaxiRefused = dto.ResumeTaxiRefused,
            PendingPilotRequest = dto.PendingPilotRequest,
            HasMadeInitialContact = dto.HasMadeInitialContact,
            EramInterimAltitude = dto.EramInterimAltitude,
            EramLocalInterimAltitude = dto.EramLocalInterimAltitude,
            EramProcedureAltitude = dto.EramProcedureAltitude,
            EramControllerEnteredAltitude = dto.EramControllerEnteredAltitude,
            EramReachedAssignedAltitude = dto.EramReachedAssignedAltitude,
            EramPlanAltitudeFeet = dto.EramPlanAltitudeFeet,
            TransponderHasReportedModeC = dto.TransponderHasReportedModeC,
            EramIsFrozen = dto.EramIsFrozen,
            EramIsCoastTrack = dto.EramIsCoastTrack,
            EramIsCoverageCoasting = dto.EramIsCoverageCoasting,
            EramAssignedHeading = dto.EramAssignedHeading,
            EramAssignedSpeed = dto.EramAssignedSpeed,
            EramFreeText = dto.EramFreeText,
            EramOnFrequencySectorIds = [.. dto.EramOnFrequencySectorIds ?? []],
            EramIsCorrelated = dto.EramIsCorrelated,
            EramSpcBlinking = dto.EramSpcBlinking,
            EramHandoffPeerFieldE = dto.EramHandoffPeerFieldE,
            EramRecentHandoffFromSectorId = dto.EramRecentHandoffFromSectorId,
            EramRecentHandoffFromFacilityId = dto.EramRecentHandoffFromFacilityId,
            EramRecentHandoffWasForced = dto.EramRecentHandoffWasForced,
            EramRecentHandoffPeerFieldE = dto.EramRecentHandoffPeerFieldE,
            EramDwellLockedSectors = [.. dto.EramDwellLockedSectors ?? []],
            EramFourthLineSuppressedSectors = [.. dto.EramFourthLineSuppressedSectors ?? []],
            EramCrrGroup = dto.EramCrrGroup,
            Cid = dto.Cid ?? "",
            EramAirportLetter = dto.EramAirportLetter,
            EramSymbolType = dto.EramSymbolType,
            EramPointouts = [.. dto.EramPointouts ?? []],
            TaxiDestination = dto.TaxiDestination,
            TaxiTurnAboutTargetNodeId = dto.TaxiTurnAboutTargetNodeId,
            HoldKind = dto.HoldKind,
            HoldYieldTarget = dto.HoldYieldTarget,
            AutoYieldTarget = dto.AutoYieldTarget,
            AutoYieldIsFollowing = dto.AutoYieldIsFollowing,
            PushWaitsOnStand = dto.PushWaitsOnStand,
            RunwayQueuePosition = dto.RunwayQueuePosition,
            RunwayQueueRunway = dto.RunwayQueueRunway,
            RunwayQueueIntersection = dto.RunwayQueueIntersection,
            MilitaryRoute = dto.MilitaryRoute,
            MilitaryRouteAltitudeText = dto.MilitaryRouteAltitudeText,
            MilitaryRouteMarsa = dto.MilitaryRouteMarsa,
            HasQueuedPatternEntry = dto.HasQueuedPatternEntry,
            PendingLandingClearance = dto.PendingLandingClearance,
            ParkingSpot = dto.ParkingSpot,
            CurrentTaxiway = dto.CurrentTaxiway,
            Owner = dto.Owner,
            OwnerSectorCode = dto.OwnerSectorCode,
            HandoffPeer = dto.HandoffPeer,
            HandoffPeerSectorCode = dto.HandoffPeerSectorCode,
            PointoutStatus = dto.PointoutStatus,
            PointoutToTcpCode = dto.PointoutToTcpCode,
            OwnerFacilityId = dto.OwnerFacilityId,
            HandoffPeerFacilityId = dto.HandoffPeerFacilityId,
            HandoffRedirectedByCallsign = dto.HandoffRedirectedByCallsign,
            HandoffRedirectedBySectorCode = dto.HandoffRedirectedBySectorCode,
            HandoffRedirectedByFacilityId = dto.HandoffRedirectedByFacilityId,
            PointoutRecipientCode = dto.PointoutRecipientCode,
            PointoutSenderCode = dto.PointoutSenderCode,
            Scratchpad1 = dto.Scratchpad1,
            Scratchpad2 = dto.Scratchpad2,
            AutoScratchpad1 = dto.AutoScratchpad1,
            TemporaryAltitude = dto.TemporaryAltitude,
            IsAnnotated = dto.IsAnnotated,
            ActiveApproachId = dto.ActiveApproachId,
            ExpectedApproach = dto.ExpectedApproach,
            CwtCode = dto.CwtCode,
            StudentDatablockColor = dto.StudentDatablockColor,
            StudentDatablockLevel = dto.StudentDatablockLevel,
            StudentLeaderDirection = dto.StudentLeaderDirection,
            StudentOwnerSymbol = dto.StudentOwnerSymbol,
            TpaType = dto.TpaType,
            TpaSize = dto.TpaSize,
            ActiveSidId = dto.ActiveSidId,
            ActiveStarId = dto.ActiveStarId,
            DepartureRunway = dto.DepartureRunway,
            DestinationRunway = dto.DestinationRunway,
            IndicatedAirspeed = dto.IndicatedAirspeed,
            Mach = dto.Mach,
            AssignedMach = dto.AssignedMach,
            SpeedMax = dto.SpeedMax,
            Wind = dto.WindSpeed > 0 ? $"{dto.WindDirection:D3}{dto.WindSpeed:D2}KT" : "",
            PositionHistory = dto.PositionHistory,
            PatternEntryKind = dto.PatternEntryKind,
            FollowingCallsign = dto.FollowingCallsign,
            LastReportedTrafficCallsign = dto.LastReportedTrafficCallsign,
            ExitingRunwayId = dto.ExitingRunwayId,
            CrossingRunwayId = dto.CrossingRunwayId,
            IsUnsupported = dto.IsUnsupported,
            IsGhostOverlay = dto.IsGhostOverlay,
            IsLiveTraffic = dto.IsLiveTraffic,
            LiveTrafficStale = dto.LiveTrafficStale,
            LiveTrafficSource = dto.LiveTrafficSource,
            LiveTrafficAgeSeconds = dto.LiveTrafficAgeSeconds,
            AssumedFromLiveTraffic = dto.AssumedFromLiveTraffic,
            HasFlightPlanRecord = dto.HasFlightPlanRecord,
            BelowDisplayFloor = dto.BelowDisplayFloor,
            IsEstablishedOnApproach = dto.IsEstablishedOnApproach,
            NavRouteFixes = dto.NavigationRoute ?? [],
            NavRouteShapes = dto.NavRouteShapes ?? [],
        };
        model.DistanceFromFix = computeDistance?.Invoke(model);
        model.SmartStatus = dto.SmartStatus;
        model.SmartStatusSeverity = dto.SmartStatusSeverity;
        model.Situation = dto.Situation;
        model.SituationFlags = dto.SituationFlags;
        model.NextCrossingRunway = dto.NextCrossingRunway;
        model.ExitsAhead = dto.ExitsAhead;
        model.ArmedReports = dto.ArmedReports;
        model.MeetPoints = dto.MeetPoints;
        model.TaxiTurnAboutShape = model.ParseTaxiTurnAboutShape(dto.TaxiTurnAboutShape);
        model.StandDeparture = model.ParseStandDeparture(dto.StandDeparture, Log);
        model.TrueTrack = dto.TrueTrack;
        model.IsManeuvering = dto.IsManeuvering;
        model.PatternPosition = ToPatternPosition(dto);
        return model;
    }

    /// <summary>The pattern triple the server sends, as one value; null when the leg or the distance is absent (not in a pattern).</summary>
    internal static PatternPosition? ToPatternPosition(AircraftDto dto) =>
        ((dto.PatternLeg is { } leg) && (dto.PatternDistanceNm is { } distanceNm)) ? new PatternPosition(leg, dto.PatternSide, distanceNm) : null;

    /// <summary>
    /// The current list when the incoming one holds the same items in the same order (so no change is raised), else a copy of
    /// the incoming one; a missing list is empty.
    /// </summary>
    private static IReadOnlyList<T> SameOrCopy<T>(IReadOnlyList<T> current, List<T>? incoming) =>
        current.SequenceEqual(incoming ?? []) ? current : [.. incoming ?? []];

    public void UpdateFromDto(AircraftDto dto, Func<AircraftModel, double?>? computeDistance = null)
    {
        FiledAircraftType = dto.FiledAircraftType;
        Position = new LatLon(dto.Latitude, dto.Longitude);
        Heading = new TrueHeading(dto.Heading);
        TowbarHeading = dto.TowbarTrueHeadingDeg.HasValue ? new TrueHeading(dto.TowbarTrueHeadingDeg.Value) : null;
        Altitude = dto.Altitude;
        GroundSpeed = dto.GroundSpeed;
        TargetSpeedKts = dto.TargetSpeedKts;
        BeaconCode = dto.BeaconCode;
        AssignedBeaconCode = dto.AssignedBeaconCode;
        CommandedSquawkVfr = dto.CommandedSquawkVfr;
        TransponderMode = dto.TransponderMode;
        IsIdenting = dto.IsIdenting;
        VerticalSpeed = dto.VerticalSpeed;
        AssignedHeading = dto.AssignedHeading.HasValue ? new MagneticHeading(dto.AssignedHeading.Value) : null;
        AssignedTurnSide = dto.AssignedTurnSide;
        TurnRateDegPerSec = dto.TurnRateDegPerSec;
        NavigatingTo = dto.NavigatingTo;
        AssignedAltitude = dto.AssignedAltitude;
        AssignedSpeed = dto.AssignedSpeed;
        Departure = dto.Departure;
        Destination = dto.Destination;
        AsdexFix = dto.AsdexFix;
        Route = dto.Route;
        Remarks = dto.Remarks;
        Note = dto.Note;
        FlightRules = dto.FlightRules;
        Status = dto.Status;
        PendingItems = dto.PendingItems;
        CurrentPhase = dto.CurrentPhase;
        AssignedRunway = dto.AssignedRunway;
        IsOnGround = dto.IsOnGround;
        GroundAirportId = dto.GroundAirportId;
        IsHeldForRelease = dto.HeldForRelease;
        CfrWindowStartUtc = dto.CfrWindowStartUtc;
        CfrWindowEndUtc = dto.CfrWindowEndUtc;
        PhaseSequence = dto.PhaseSequence;
        ActivePhaseIndex = dto.ActivePhaseIndex;
        LandingClearance = dto.LandingClearance;
        NoLandingClearanceWarningActive = dto.NoLandingClearanceWarningActive;
        IsCaInhibited = dto.IsCaInhibited;
        AutoDeletePending = dto.AutoDeletePending;
        ClearedRunway = dto.ClearedRunway;
        PatternDirection = dto.PatternDirection;
        NavRouteFixes = dto.NavigationRoute ?? [];
        NavRouteShapes = dto.NavRouteShapes ?? [];
        NavigationRoute = DeriveFixNames(dto.NavigationRoute);
        EquipmentSuffix = dto.EquipmentSuffix;
        IcaoEquipmentCodes = dto.IcaoEquipmentCodes;
        CruiseAltitude = dto.CruiseAltitude;
        BlockFloorAltitude = dto.BlockFloorAltitude;
        IsVfrOnTop = dto.IsVfrOnTop;
        IsAbove = dto.IsAbove;
        AltitudeFix = dto.AltitudeFix;
        AltitudeAfterFixFeet = dto.AltitudeAfterFixFeet;
        CruiseSpeed = dto.CruiseSpeed;
        CruiseMach = dto.CruiseMach;
        IsSpeedClassified = dto.IsSpeedClassified;
        TaxiRoute = dto.TaxiRoute;
        HasActiveTaxiRoute = dto.HasActiveTaxiRoute;
        HasStoredTaxiRoute = dto.HasStoredTaxiRoute;
        HasTaxiwayHoldShortAhead = dto.HasTaxiwayHoldShortAhead;
        BareResPreClearsAhead = dto.BareResPreClearsAhead;
        ResumeTaxiRefused = dto.ResumeTaxiRefused;
        PendingPilotRequest = dto.PendingPilotRequest;
        HasMadeInitialContact = dto.HasMadeInitialContact;
        EramInterimAltitude = dto.EramInterimAltitude;
        EramLocalInterimAltitude = dto.EramLocalInterimAltitude;
        EramProcedureAltitude = dto.EramProcedureAltitude;
        EramControllerEnteredAltitude = dto.EramControllerEnteredAltitude;
        EramReachedAssignedAltitude = dto.EramReachedAssignedAltitude;
        EramPlanAltitudeFeet = dto.EramPlanAltitudeFeet;
        TransponderHasReportedModeC = dto.TransponderHasReportedModeC;
        EramIsFrozen = dto.EramIsFrozen;
        EramIsCoastTrack = dto.EramIsCoastTrack;
        EramIsCoverageCoasting = dto.EramIsCoverageCoasting;
        EramAssignedHeading = dto.EramAssignedHeading;
        EramAssignedSpeed = dto.EramAssignedSpeed;
        EramFreeText = dto.EramFreeText;
        IReadOnlyList<string> onFrequency = dto.EramOnFrequencySectorIds ?? [];
        if (!EramOnFrequencySectorIds.SequenceEqual(onFrequency))
        {
            EramOnFrequencySectorIds = [.. onFrequency];
        }
        EramIsCorrelated = dto.EramIsCorrelated;
        EramSpcBlinking = dto.EramSpcBlinking;
        EramHandoffPeerFieldE = dto.EramHandoffPeerFieldE;
        EramRecentHandoffFromSectorId = dto.EramRecentHandoffFromSectorId;
        EramRecentHandoffFromFacilityId = dto.EramRecentHandoffFromFacilityId;
        EramRecentHandoffWasForced = dto.EramRecentHandoffWasForced;
        EramRecentHandoffPeerFieldE = dto.EramRecentHandoffPeerFieldE;
        EramCrrGroup = dto.EramCrrGroup;
        Cid = dto.Cid ?? "";
        EramAirportLetter = dto.EramAirportLetter;
        EramSymbolType = dto.EramSymbolType;
        EramPointouts = SameOrCopy(EramPointouts, dto.EramPointouts);
        EramDwellLockedSectors = SameOrCopy(EramDwellLockedSectors, dto.EramDwellLockedSectors);
        EramFourthLineSuppressedSectors = SameOrCopy(EramFourthLineSuppressedSectors, dto.EramFourthLineSuppressedSectors);
        TaxiDestination = dto.TaxiDestination;
        TaxiTurnAboutShape = ParseTaxiTurnAboutShape(dto.TaxiTurnAboutShape);
        TaxiTurnAboutTargetNodeId = dto.TaxiTurnAboutTargetNodeId;
        HoldKind = dto.HoldKind;
        HoldYieldTarget = dto.HoldYieldTarget;
        AutoYieldTarget = dto.AutoYieldTarget;
        AutoYieldIsFollowing = dto.AutoYieldIsFollowing;
        PushWaitsOnStand = dto.PushWaitsOnStand;
        RunwayQueuePosition = dto.RunwayQueuePosition;
        RunwayQueueRunway = dto.RunwayQueueRunway;
        RunwayQueueIntersection = dto.RunwayQueueIntersection;
        MilitaryRoute = dto.MilitaryRoute;
        MilitaryRouteAltitudeText = dto.MilitaryRouteAltitudeText;
        MilitaryRouteMarsa = dto.MilitaryRouteMarsa;
        HasQueuedPatternEntry = dto.HasQueuedPatternEntry;
        PendingLandingClearance = dto.PendingLandingClearance;
        ParkingSpot = dto.ParkingSpot;
        CurrentTaxiway = dto.CurrentTaxiway;
        Owner = dto.Owner;
        OwnerSectorCode = dto.OwnerSectorCode;
        HandoffPeer = dto.HandoffPeer;
        HandoffPeerSectorCode = dto.HandoffPeerSectorCode;
        PointoutStatus = dto.PointoutStatus;
        PointoutToTcpCode = dto.PointoutToTcpCode;
        OwnerFacilityId = dto.OwnerFacilityId;
        HandoffPeerFacilityId = dto.HandoffPeerFacilityId;
        HandoffRedirectedByCallsign = dto.HandoffRedirectedByCallsign;
        HandoffRedirectedBySectorCode = dto.HandoffRedirectedBySectorCode;
        HandoffRedirectedByFacilityId = dto.HandoffRedirectedByFacilityId;
        PointoutRecipientCode = dto.PointoutRecipientCode;
        PointoutSenderCode = dto.PointoutSenderCode;
        Scratchpad1 = dto.Scratchpad1;
        Scratchpad2 = dto.Scratchpad2;
        AutoScratchpad1 = dto.AutoScratchpad1;
        TemporaryAltitude = dto.TemporaryAltitude;
        IsAnnotated = dto.IsAnnotated;
        ActiveApproachId = dto.ActiveApproachId;
        ExpectedApproach = dto.ExpectedApproach;
        CwtCode = dto.CwtCode;
        StudentDatablockColor = dto.StudentDatablockColor;
        StudentDatablockLevel = dto.StudentDatablockLevel;
        StudentLeaderDirection = dto.StudentLeaderDirection;
        StudentOwnerSymbol = dto.StudentOwnerSymbol;
        TpaType = dto.TpaType;
        TpaSize = dto.TpaSize;
        ActiveSidId = dto.ActiveSidId;
        ActiveStarId = dto.ActiveStarId;
        DepartureRunway = dto.DepartureRunway;
        DestinationRunway = dto.DestinationRunway;
        IndicatedAirspeed = dto.IndicatedAirspeed;
        Mach = dto.Mach;
        AssignedMach = dto.AssignedMach;
        SpeedMax = dto.SpeedMax;
        Wind = dto.WindSpeed > 0 ? $"{dto.WindDirection:D3}{dto.WindSpeed:D2}KT" : "";
        PositionHistory = dto.PositionHistory;
        PatternEntryKind = dto.PatternEntryKind;
        FollowingCallsign = dto.FollowingCallsign;
        LastReportedTrafficCallsign = dto.LastReportedTrafficCallsign;
        ExitingRunwayId = dto.ExitingRunwayId;
        CrossingRunwayId = dto.CrossingRunwayId;
        IsUnsupported = dto.IsUnsupported;
        IsGhostOverlay = dto.IsGhostOverlay;
        IsLiveTraffic = dto.IsLiveTraffic;
        LiveTrafficStale = dto.LiveTrafficStale;
        LiveTrafficSource = dto.LiveTrafficSource;
        LiveTrafficAgeSeconds = dto.LiveTrafficAgeSeconds;
        AssumedFromLiveTraffic = dto.AssumedFromLiveTraffic;
        HasFlightPlanRecord = dto.HasFlightPlanRecord;
        BelowDisplayFloor = dto.BelowDisplayFloor;
        IsEstablishedOnApproach = dto.IsEstablishedOnApproach;
        DistanceFromFix = computeDistance?.Invoke(this);
        SmartStatus = dto.SmartStatus;
        SmartStatusSeverity = dto.SmartStatusSeverity;
        Situation = dto.Situation;
        SituationFlags = dto.SituationFlags;
        NextCrossingRunway = dto.NextCrossingRunway;
        ExitsAhead = dto.ExitsAhead;
        ArmedReports = dto.ArmedReports;
        MeetPoints = dto.MeetPoints;
        StandDeparture = ParseStandDeparture(dto.StandDeparture, Log);
        TrueTrack = dto.TrueTrack;
        IsManeuvering = dto.IsManeuvering;
        PatternPosition = ToPatternPosition(dto);
    }

    internal static (int Order, int Seconds) ParseStatusSortKey(string status)
    {
        if (status.StartsWith("Delayed (", StringComparison.Ordinal) && status.EndsWith("s)", StringComparison.Ordinal))
        {
            ReadOnlySpan<char> numStr = status.AsSpan(9, status.Length - 11);
            if (int.TryParse(numStr, out int seconds))
            {
                return (1, seconds);
            }
        }
        return (0, 0); // Active
    }
}

public sealed class StatusSortComparer : IComparer
{
    public static readonly StatusSortComparer Instance = new();

    public int Compare(object? x, object? y)
    {
        if (x is not AircraftModel a || y is not AircraftModel b)
        {
            return 0;
        }

        (int Order, int Seconds) ka = AircraftModel.ParseStatusSortKey(a.Status);
        (int Order, int Seconds) kb = AircraftModel.ParseStatusSortKey(b.Status);

        int orderCmp = ka.Order.CompareTo(kb.Order);
        if (orderCmp != 0)
        {
            return orderCmp;
        }

        return ka.Seconds.CompareTo(kb.Seconds);
    }
}

/// <summary>
/// Compares AircraftModel instances by a named property using reflection (cached delegate).
/// </summary>
public sealed class PropertySortComparer : IComparer
{
    private static readonly Dictionary<string, Func<AircraftModel, IComparable?>> _accessorCache = [];
    private readonly Func<AircraftModel, IComparable?> _accessor;

    public PropertySortComparer(string propertyName)
    {
        if (!_accessorCache.TryGetValue(propertyName, out Func<AircraftModel, IComparable?>? accessor))
        {
            PropertyInfo? prop = typeof(AircraftModel).GetProperty(propertyName);
            if (prop is not null)
            {
                accessor = ac => prop.GetValue(ac) as IComparable;
            }
            else
            {
                accessor = _ => null;
            }
            _accessorCache[propertyName] = accessor;
        }
        _accessor = accessor;
    }

    public int Compare(object? x, object? y)
    {
        if (x is not AircraftModel a || y is not AircraftModel b)
        {
            return 0;
        }

        IComparable? va = _accessor(a);
        IComparable? vb = _accessor(b);

        if (va is null && vb is null)
        {
            return 0;
        }
        if (va is null)
        {
            return -1;
        }
        if (vb is null)
        {
            return 1;
        }

        return va.CompareTo(vb);
    }
}

/// <summary>
/// Sorts the Aircraft List's Age column by <see cref="AircraftModel.LiveTrafficAgeSeconds"/>, aircraft with no age
/// (simulated) after every aircraft with one.
/// </summary>
public sealed class LiveTrafficAgeSortComparer : IComparer
{
    public static readonly LiveTrafficAgeSortComparer Instance = new();

    public int Compare(object? x, object? y)
    {
        if ((x is not AircraftModel a) || (y is not AircraftModel b))
        {
            return 0;
        }

        return (a.LiveTrafficAgeSeconds, b.LiveTrafficAgeSeconds) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            ({ } ageA, { } ageB) => ageA.CompareTo(ageB),
        };
    }
}

/// <summary>
/// Wraps any IComparer to always sort Active aircraft before Delayed,
/// then delegates to the inner comparer within each group.
/// </summary>
public sealed class GroupStableSortComparer(IComparer inner) : IComparer
{
    private readonly IComparer _inner = inner;

    public int Compare(object? x, object? y)
    {
        if (x is not AircraftModel a || y is not AircraftModel b)
        {
            return 0;
        }

        // Active (false=0) before Delayed (true=1)
        int groupCmp = a.IsDelayed.CompareTo(b.IsDelayed);
        if (groupCmp != 0)
        {
            return groupCmp;
        }

        return _inner.Compare(x, y);
    }
}

/// <summary>
/// Sort comparer that never reorders (every pair compares equal). Used as the fallback for a
/// DataGrid column with no resolvable sort property, so the sort can never fall back to
/// <c>Comparer&lt;object&gt;.Default</c> — which throws "At least one object must implement
/// IComparable" on the raw <see cref="AircraftModel"/> rows, aborting the view rebuild mid-sort and
/// silently dropping rows from the aircraft list.
/// </summary>
public sealed class NoOpSortComparer : IComparer
{
    public static readonly NoOpSortComparer Instance = new();

    public int Compare(object? x, object? y) => 0;
}

internal static partial class AircraftModelLog
{
    [LoggerMessage(Message = "{Callsign}: unknown taxi turn-about shape '{Shape}' from the server; drawing no turn about")]
    internal static partial void UnknownTaxiTurnAboutShape(this ILogger logger, LogLevel level, string callsign, string shape);

    [LoggerMessage(Message = "{Callsign}: unknown stand departure '{Departure}' from the server; treating the aircraft as on no stand")]
    internal static partial void UnknownStandDeparture(this ILogger logger, LogLevel level, string callsign, string departure);
}
