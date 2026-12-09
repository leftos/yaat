using System.Text.Json.Serialization;
using Yaat.Sim.Asdex;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

[JsonDerivedType(typeof(RecordedCommand), "Command")]
[JsonDerivedType(typeof(RecordedAmendFlightPlan), "AmendFlightPlan")]
[JsonDerivedType(typeof(RecordedRequestNewBeaconCode), "RequestNewBeaconCode")]
[JsonDerivedType(typeof(RecordedWeatherChange), "WeatherChange")]
[JsonDerivedType(typeof(RecordedSettingChange), "SettingChange")]
[JsonDerivedType(typeof(RecordedAsdexMutation), "AsdexMutation")]
[JsonDerivedType(typeof(RecordedSaidMutation), "SaidMutation")]
[JsonDerivedType(typeof(RecordedArrivalGeneratorsChange), "ArrivalGeneratorsChange")]
[JsonDerivedType(typeof(RecordedAircraftSpawn), "AircraftSpawn")]
[JsonDerivedType(typeof(RecordedChat), "Chat")]
[JsonDerivedType(typeof(RecordedLiveTrafficSample), "LiveTrafficSample")]
[JsonDerivedType(typeof(RecordedLiveTrafficRemoval), "LiveTrafficRemoval")]
[JsonDerivedType(typeof(RecordedLiveTrafficStatus), "LiveTrafficStatus")]
[JsonDerivedType(typeof(RecordedStarsSharedStateChange), "StarsSharedStateChange")]
[JsonDerivedType(typeof(RecordedClearanceChange), "ClearanceChange")]
[JsonDerivedType(typeof(RecordedHoldAnnotationChange), "HoldAnnotationChange")]
[JsonDerivedType(typeof(RecordedEramEntry), "EramEntry")]
[JsonDerivedType(typeof(RecordedEramCrrGroup), "EramCrrGroup")]
[JsonDerivedType(typeof(RecordedEramRoomEntry), "EramRoomEntry")]
[JsonDerivedType(typeof(RecordedStripRequest), "StripRequest")]
[JsonDerivedType(typeof(RecordedStripInk), "StripInk")]
[JsonDerivedType(typeof(RecordedAsdexSafetyLogicChange), "AsdexSafetyLogicChange")]
[JsonDerivedType(typeof(RecordedAttendanceChange), "AttendanceChange")]
[JsonDerivedType(typeof(RecordedAutoTrackChange), "AutoTrackChange")]
public abstract record RecordedAction(double ElapsedSeconds);

public sealed record RecordedCommand(double ElapsedSeconds, string Callsign, string Command, string Initials, string ConnectionId)
    : RecordedAction(ElapsedSeconds)
{
    /// <summary>
    /// Final pilot-reaction delay in seconds applied to this command at the original live run, or null
    /// if no command-run delay was active. Baked in so replays reproduce the exact delay rather than
    /// re-sampling — re-sampling on replay would draw from a divergent RNG state and break determinism.
    /// </summary>
    public double? ReactionDelaySeconds { get; init; }

    /// <summary>
    /// Airborne spawn jitter in seconds drawn for an immediate single <c>REL</c> of a held
    /// runway/airborne departure, or null for ground releases, auto-spaced (queued) releases, and
    /// non-<c>REL</c> commands. Baked in so replays reproduce the exact spawn time rather than
    /// re-sampling — re-sampling on replay would draw from a divergent RNG state and break determinism.
    /// </summary>
    public int? SpawnJitterSeconds { get; init; }

    /// <summary>
    /// The aircraft an <c>ADD</c> generated at the live run (the generator draws the shared RNG and the beacon pool),
    /// so a replay puts the same aircraft into the world without drawing. Null for every other command and for
    /// recordings written before the field existed — those replay by drawing at the same point in the RNG sequence.
    /// </summary>
    public AircraftSnapshotDto? SpawnedAircraft { get; init; }

    /// <summary>The wall clock a <c>CFR</c> window was anchored to when issued, so a replay anchors to the same instant. Null otherwise.</summary>
    public DateTime? IssuedAtUtc { get; init; }

    /// <summary>
    /// The strip id a creating strip verb minted at the live run: <c>SEP</c> and <c>HSC</c> draw a fresh
    /// <see cref="Guid"/> for the item they create, <c>SCAN</c> for the copy it puts in the external bay, and
    /// <c>BLANK</c> takes the next value off the room's blank counter (which a snapshot carries, so a re-mint over a
    /// restore would hand out the one after it rather than the same one). Replay
    /// creates the item under this id instead of drawing, so a later recorded command addressing it — a
    /// <c>SEPD SEP_x</c>, an <c>HSA</c>/<c>HSD HSTRIP_x</c>, a <c>STRIP</c> move of the copy — resolves the same item
    /// the live run did. Null for every other command and for recordings written before the field existed.
    /// </summary>
    public string? StripId { get; init; }

    /// <summary>
    /// Whether the command was accepted when issued. A replay that reaches a different verdict logs a replay-fidelity
    /// warning. Null on recordings written before rejections were recorded — every such command was accepted.
    /// </summary>
    public bool? Accepted { get; init; }

    /// <summary>
    /// Whether the host decided at issue time that the issuer was the solo-training student — the CID of a hub
    /// connection matched a CRC session at the student position — so a replay reaches the same not-heard verdict without
    /// re-deriving it. Null when no host decided it (the standalone engine, AI, CRC wire commands) and for recordings
    /// written before the field existed; null replays as heard.
    /// </summary>
    public bool? IssuedByStudent { get; init; }

    /// <summary>
    /// Where the ERAM entry that issued the command was typed, CRC or the YAAT Scope (provenance only); null for a command
    /// no ERAM entry issued and for recordings written before the field existed.
    /// </summary>
    public EramEntrySource? Source { get; init; }

    /// <summary>
    /// Whether the command was parsed with the navaid-capability check (a radial, a distance or a fix-radial-distance refused
    /// off a navaid that cannot give it), so a replay reaches the same verdict. True for a command RoomEngine.SendCommandAsync
    /// received from a hub connection that is not the controller AI's synthetic connection (an RPO's, a headless soak's
    /// scripted instructor commands); false for controller-AI, scenario, scripted and CRC commands and for recordings
    /// written before the check existed, which replay unchecked.
    /// </summary>
    public bool ChecksNavaidCapability { get; init; }
}

/// <summary>
/// A controller/RPO chat message sent to the training room. Chat has no simulation-state effect,
/// so replay/reconstruction ignores it; it is recorded so exported bundles carry the chat log and
/// forward tape-playback can re-surface it in the terminal. <see cref="Source"/> is where the ERAM entry that posted it
/// (<c>SM</c>, <c>SW</c>) was typed; null for any other chat and for recordings written before the field existed.
/// </summary>
public sealed record RecordedChat(double ElapsedSeconds, string Initials, string Message, EramEntrySource? Source) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A flight-plan amendment applied to the aircraft, from any source: the <c>FP</c>/<c>DA</c>/<c>RMK</c>/<c>APT</c>
/// verbs, the training hub's editor and every CRC amendment. <see cref="StripId"/> is the id the amendment's
/// departure-strip reprint printed under, drawn once live and baked here so a replay reprints under the same id
/// instead of minting a second copy beside the one a snapshot restore carried in; null on a pre-feature record and
/// when the reprint printed nothing, both of which mint as before. <see cref="Source"/> is where the ERAM entry that
/// amended it was typed (provenance only); null for any other amendment and for recordings written before the field existed.
/// </summary>
public sealed record RecordedAmendFlightPlan(
    double ElapsedSeconds,
    string Callsign,
    FlightPlanAmendment Amendment,
    string? StripId,
    EramEntrySource? Source
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A controller "recycle beacon code" request (CRC Flight Plan Editor button, the YAAT training-hub
/// <c>RequestNewBeaconCode</c>, or a bare ERAM <c>QB</c>). Replay re-runs the pool release+draw so the
/// recycled code is reproduced deterministically on rewind. The assigner fields carry the acting ERAM
/// sector when the request came from an ERAM position (CRC's CODE view auto-lists codes it assigned);
/// recordings written before these fields deserialize them as null. <see cref="Source"/> is where the <c>QB</c> was
/// typed, CRC or the YAAT Scope (provenance only); null for any other request.
/// </summary>
public sealed record RecordedRequestNewBeaconCode(
    double ElapsedSeconds,
    string Callsign,
    string? AssignedByFacilityId,
    string? AssignedBySectorId,
    EramEntrySource? Source
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A weather load (<see cref="WeatherJson"/> non-null) or clear (<see cref="WeatherJson"/> null).
/// <see cref="ReconstructMetars"/> records whether dynamic METAR re-issuance was intended for this
/// load (true for file/API weather, false for live-fetched weather); replay uses it to restore the
/// re-issuer after returning to live. Recordings written before this field deserialize it as false.
/// </summary>
public sealed record RecordedWeatherChange(double ElapsedSeconds, string? WeatherJson, bool ReconstructMetars) : RecordedAction(ElapsedSeconds);

public sealed record RecordedSettingChange(double ElapsedSeconds, string Setting, string? Value) : RecordedAction(ElapsedSeconds);

public sealed record RecordedArrivalGeneratorsChange(double ElapsedSeconds, string GeneratorsJson) : RecordedAction(ElapsedSeconds);

public sealed record RecordedAircraftSpawn(double ElapsedSeconds, AircraftSnapshotDto Aircraft) : RecordedAction(ElapsedSeconds)
{
    public bool IsSynthetic { get; init; }
}

/// <summary>
/// One live-traffic sample applied to a shadow aircraft. Applied <b>pre-tick</b> — before the physics of
/// the second it was recorded in, like <see cref="RecordedAircraftSpawn"/> — because live samples land
/// in pre-physics; applying them after the second would put every replayed second one sample behind.
/// <see cref="SpawnState"/> is present only on the sample that created the shadow (it already embeds
/// the sample); later samples carry null.
/// </summary>
public sealed record RecordedLiveTrafficSample(double ElapsedSeconds, string Callsign, LiveTrafficSample Sample, AircraftSnapshotDto? SpawnState)
    : RecordedAction(ElapsedSeconds);

/// <summary>A shadow aircraft leaving the room (feed drop, staleness, scope, delete). Applied after the second like other actions.</summary>
public sealed record RecordedLiveTrafficRemoval(double ElapsedSeconds, string Callsign, LiveTrafficRemovalReason Reason)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// The room's live-traffic feed status at the moment it was broadcast (connection, message age, in-scope count) plus the
/// wall clock it was taken at. Diagnostic only: replay ignores it; bug bundles use the series to show feed health over the
/// session and to map sim seconds to the real-world window the raw feed logs are sliced by.
/// </summary>
public sealed record RecordedLiveTrafficStatus(
    double ElapsedSeconds,
    DateTimeOffset WallUtc,
    bool FeedConfigured,
    bool Connected,
    double? LastMessageAgeSeconds,
    int TracksInScope
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// CRC-sourced ASDE-X mutation. <see cref="Kind"/> is one of <c>EditDbFields</c>, <c>Tag</c>,
/// <c>Terminate</c>, <c>Suspend</c>, <c>Unsuspend</c>, <c>InhibitAlerts</c>, <c>EnableAllAlerts</c>.
/// Applied by <see cref="SimulationEngine.ApplyAsdexMutation"/> onto the aircraft's <c>Asdex*</c> display state on
/// every run kind; a terminate additionally hands the host the callsign, which the live room turns into its one-shot
/// delete marker.
/// </summary>
public sealed record RecordedAsdexMutation(
    double ElapsedSeconds,
    string Kind,
    string? AircraftId,
    string? Callsign,
    string? BeaconCode,
    string? Category,
    string? AircraftType,
    string? Fix,
    string? Scratchpad1,
    string? Scratchpad2
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// CRC-sourced SAAB SAID mutation. <see cref="Kind"/> is one of <c>EditDbFields</c>, <c>Tag</c>,
/// <c>Terminate</c>, <c>Suspend</c>, <c>Unsuspend</c> (SAID has no alerts, so no Inhibit/EnableAll).
/// The SAID twin of <see cref="RecordedAsdexMutation"/>, applied by
/// <see cref="SimulationEngine.ApplySaidMutation"/> onto the aircraft's <c>Said*</c> display state.
/// </summary>
public sealed record RecordedSaidMutation(
    double ElapsedSeconds,
    string Kind,
    string? AircraftId,
    string? Callsign,
    string? BeaconCode,
    string? Category,
    string? AircraftType,
    string? Fix,
    string? Scratchpad1,
    string? Scratchpad2
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A CRC position's per-TCP shared display state on a track (<c>UpdateStarsSharedTrackState</c>: forced FDB, highlight,
/// leader direction, query, TPA, the recently-accepted-pointout flag), keyed by the position's TCP id. Applied by
/// <see cref="Commands.TrackEngine.ApplySharedState"/>, which also drops the completed point-out the recipient's
/// slew-to-clear dismisses.
/// </summary>
public sealed record RecordedStarsSharedStateChange(double ElapsedSeconds, string Callsign, string TcpId, SharedStateDto State)
    : RecordedAction(ElapsedSeconds);

/// <summary>The departure clearance the CRC flight-plan editor sent (<c>SendClearance</c>); replaces the aircraft's clearance whole.</summary>
public sealed record RecordedClearanceChange(double ElapsedSeconds, string Callsign, AircraftClearanceDto Clearance) : RecordedAction(ElapsedSeconds);

/// <summary>A CRC hold annotation set (<c>SetHoldAnnotations</c>) or, with a null annotation, deleted (<c>DeleteHoldAnnotations</c>).</summary>
public sealed record RecordedHoldAnnotationChange(double ElapsedSeconds, string Callsign, AircraftHoldAnnotationDto? HoldAnnotation)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// An ERAM keyboard entry that wrote per-track ERAM state, in the grammar of <see cref="Commands.EramEntryEngine"/>
/// (<c>TRACK [/OK]</c>, <c>FREEZE {lat} {lon}</c>, <c>QQ …</c>, <c>QR {alt}</c>, <c>QS …</c>, <c>LF [{label}]</c>).
/// <see cref="IdentityCode"/> is the acting position's <c>AS</c> code for the entries that act as a position
/// (<c>TRACK</c>); the router resolves it through <see cref="Commands.TrackResolver.ResolveTcpToOwner"/> on apply.
/// On a <c>COAST</c>, <see cref="SweptLat"/>, <see cref="SweptLon"/>, <see cref="SweptTrackDeg"/> and
/// <see cref="SweptSimSeconds"/> are the target pose CRC was showing when the entry was made — the last 12 s sweep, or a
/// coverage-coasting track's coast point — and the sim time that pose belongs to; a <c>COAST</c> with no <c>@</c> starts
/// there. All four are set together or all null (every other entry, an unswept aircraft, and recordings made before they
/// existed). <see cref="Source"/> is where the entry was typed, CRC or the YAAT Scope (provenance only).
/// </summary>
public sealed record RecordedEramEntry(
    double ElapsedSeconds,
    string Callsign,
    string Entry,
    string? IdentityCode,
    double? SweptLat,
    double? SweptLon,
    double? SweptTrackDeg,
    double? SweptSimSeconds,
    EramEntrySource Source
) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A Continuous Range Readout group created, replaced or recolored (<c>LF</c> with a location, <c>SetEramCrrGroupColor</c>),
/// or with a null <see cref="Lat"/> deleted (<c>ClearOrDeleteEramCrrGroup</c>). The group is engine state —
/// <c>SimulationEngine.ApplyCrrGroup</c> applies it on every run kind — while membership rides each aircraft's
/// <c>LF</c> entries. <see cref="Source"/> is where the entry was typed (provenance only).
/// </summary>
public sealed record RecordedEramCrrGroup(double ElapsedSeconds, string Label, string? Color, double? Lat, double? Lon, EramEntrySource Source)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// An ERAM entry that wrote room-level ERAM state for one facility, in an absolute shape — never a toggle. The
/// conflict-alert settings (<c>SimulationEngine.EramRoomSettings</c>): <c>CA {CA|MCI} FUNCTION {ON|OFF}</c> or
/// <c>CA {CA|MCI} DISPLAY {sector}[ {sector}…] {ON|OFF}</c>. The sector messages
/// (<c>SimulationEngine.EramSectorMessages</c>): <c>SM {sector} {text}</c> stores one sector's message and
/// <c>SMDE {sector}</c> deletes it. Sector ids are explicit adapted ids (the recorder expands <c>ALL</c>, so replay never
/// consults adaptation). The entered weather reports (<c>SimulationEngine.EramWeatherReports</c>, room-wide, so the
/// facility is carried for shape only): <c>WX {station} {hhmm} {text}</c> stores one station's report, stamped with the
/// session-clock instant of <see cref="RecordedAction.ElapsedSeconds"/>. <c>SimulationEngine.ApplyEramRoomEntry</c> applies
/// it on every run kind. <see cref="Source"/> is where the entry was typed (provenance only).
/// </summary>
public sealed record RecordedEramRoomEntry(double ElapsedSeconds, string FacilityId, string Entry, EramEntrySource Source)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// A controller asking for a flight strip to be printed for an aircraft: the training-hub
/// <c>RequestFlightStripForAircraft</c> (a null <see cref="FacilityId"/> — the student's own bay, arrival or departure
/// format by the aircraft) or the CRC vStrips <c>RequestFlightStrip</c> (a facility — always a departure strip for it).
/// <see cref="StripId"/> is the id the live print minted, baked onto the record the way a command's reaction delay is:
/// the manual request mints a fresh id per print, so re-deriving it on replay would stack a second copy. On apply the
/// baked id is reused — a room that already holds it (a same-room rewind, whose strip state is not reset) prints
/// nothing, while a from-scratch reconstruction prints it under the same id.
/// </summary>
public sealed record RecordedStripRequest(double ElapsedSeconds, string Callsign, string? FacilityId, string StripId)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// One pen stroke drawn on a strip, from the strip-ink hub method. <see cref="Stroke"/> is the payload the client
/// sent — the vNAS <c>Annotations</c> bytes holding exactly one stroke — not the strip's merged ink: the apply
/// decodes it and appends it through <c>StripMutations.AppendInk</c>, so a replay re-derives the merged ink stroke by
/// stroke. Recorded only when the live append succeeded; nothing is baked, since a stroke mints no id.
/// </summary>
public sealed record RecordedStripInk(double ElapsedSeconds, string StripId, byte[] Stroke) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A CRC ASDE-X safety-logic configuration push (<c>UpdateAsdexSafetyLogicConfiguration</c>) for one facility: the
/// runway areas, the active runway-configuration id and the positions whose arrival alerts are inhibited, carried as
/// the Sim-native <see cref="AsdexSafetyLogicConfig"/> the server's wire DTO projects to. Scenario state, applied by
/// <see cref="SimulationEngine.ApplyRecordedAsdexSafetyLogic"/> on every run kind.
/// </summary>
public sealed record RecordedAsdexSafetyLogicChange(double ElapsedSeconds, string FacilityId, AsdexSafetyLogicConfig Config)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// The set of CRC positions being worked at that second, as the live host derived it from its connection registry.
/// Applying it replaces the engine's <see cref="Attendance"/> wholesale, so a replay, a rewind and a from-scratch
/// reconstruction see the attendance the live session had rather than today's connections. The first recorded
/// <i>input</i> (ADR 0003) rather than a controller action: nothing issues it as a verb, and the live server writes
/// one only when the derived set changes.
/// </summary>
public sealed record RecordedAttendanceChange(double ElapsedSeconds, IReadOnlyList<string> AttendedPositionIds) : RecordedAction(ElapsedSeconds);

/// <summary>
/// A CRC <c>.AUTOTRACK</c> as received: <see cref="Entries"/> is the delta, not the resulting list — a positive
/// airport id the calling position takes (stealing it from whoever held it), <c>-X</c> removing X everywhere, and
/// <c>none</c> clearing the caller's list. Applied by <c>SimulationEngine.ApplyAutoTrackChange</c> on every run kind,
/// so a rewind and a from-scratch reconstruction reach the roster the live session had rather than the scenario's.
/// A recorded input like <see cref="RecordedAttendanceChange"/>: nothing issues it as a verb.
/// </summary>
public sealed record RecordedAutoTrackChange(double ElapsedSeconds, string PositionId, IReadOnlyList<string> Entries)
    : RecordedAction(ElapsedSeconds);

/// <summary>
/// A flight-plan edit applied by <see cref="SimulationEngine.AmendFlightPlan"/>. A null field is "not edited". A field
/// that can be deleted carries its deletion as a value: <see cref="Remarks"/> <c>""</c>,
/// <see cref="SpecialAircraftIndicator"/> <c>false</c> and <see cref="NumberOfAircraft"/> <c>0</c> (stored as none).
/// <see cref="ClearBeaconCode"/> deletes the assigned beacon code (the ERAM <c>AM</c> BCN deletion): the code and who
/// assigned it are cleared, and filing a plan with it draws no discrete code. It is required so that every caller
/// states it; a <see cref="BeaconCode"/> of 0 is an assignment like any other, not a deletion.
/// <see cref="CruiseSpeed"/> is a true airspeed, whose 0 keeps a filed Mach or classified speed
/// (<see cref="AircraftFlightPlan.SetTrueAirspeed"/>): YAAT's flight-plan editor sends 0 for a plan whose speed it shows
/// empty, while yaat-server turns CRC's 0 into no speed edit. <see cref="Remarks"/> is the whole composed remarks string
/// (<see cref="AircraftFlightPlan.ReplaceRemarks"/>); <see cref="InterfacilityRemarks"/> and
/// <see cref="IntrafacilityRemarks"/> amend one part each, <c>""</c> clearing it.
/// </summary>
public record FlightPlanAmendment(
    bool ClearBeaconCode,
    string? AircraftType = null,
    string? EquipmentSuffix = null,
    string? Departure = null,
    string? Destination = null,
    int? CruiseSpeed = null,
    PlannedAltitude? Altitude = null,
    string? FlightRules = null,
    string? Route = null,
    string? Remarks = null,
    string? Scratchpad1 = null,
    string? Scratchpad2 = null,
    uint? BeaconCode = null,
    string? BeaconAssignedByFacilityId = null,
    string? BeaconAssignedBySectorId = null,
    string? IcaoEquipmentCodes = null,
    PlannedAltitude? RequestedAltitude = null,
    bool? SpecialAircraftIndicator = null,
    int? NumberOfAircraft = null
)
{
    /// <summary>A filed Mach number in hundredths (ERAM <c>AM</c> SPD <c>M078</c>). Null = not edited.</summary>
    public int? CruiseMach { get; init; }

    /// <summary>Files a classified speed (ERAM <c>AM</c> SPD <c>SC</c>). False = not edited.</summary>
    public bool ClassifiedSpeed { get; init; }

    /// <summary>The interfacility remarks (ERAM <c>AM</c> RMK after the clear-weather symbol). Null = not edited.</summary>
    public string? InterfacilityRemarks { get; init; }

    /// <summary>The intrafacility remarks (ERAM <c>AM</c> RMK after the overcast symbol). Null = not edited.</summary>
    public string? IntrafacilityRemarks { get; init; }
}
