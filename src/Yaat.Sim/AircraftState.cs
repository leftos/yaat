using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;
using Yaat.Sim.Training;

namespace Yaat.Sim;

public class AircraftState
{
    private static readonly ILogger Log = SimLog.CreateLogger("AircraftState");

    private const int NormalizedBaseTypeCacheCap = 4096;

    private static readonly ConcurrentDictionary<string, string> NormalizedBaseTypeCache = new(StringComparer.Ordinal);

    public required string Callsign { get; set; }
    public required string AircraftType { get; set; }
    public string BaseAircraftType => StripTypePrefix(AircraftType);

    /// <summary>
    /// Extract ICAO type designator from FAA flight plan format.
    /// "B738" → "B738", "H/B763/L" → "B763", "B738/L" → "B738", "2/C130/G" → "C130" (a formation count
    /// filed as the prefix, FAA 7233-4 block 9), "2H/F16" → "F16" (count and indicator together).
    /// </summary>
    public static string StripTypePrefix(string aircraftType)
    {
        string[] parts = aircraftType.Split('/');
        if (parts.Length >= 2 && IsTypePrefix(parts[0]))
        {
            return parts[1];
        }

        return parts[0];
    }

    /// <summary>
    /// The ICAO type designator alone, trimmed and upper-cased: <see cref="StripTypePrefix"/> followed by
    /// <c>Trim().ToUpperInvariant()</c>, memoised per raw input. Memoised because the tick path calls it for every
    /// aircraft on every sub-tick. <see cref="StripTypePrefix"/> is pure, so a cached value never goes stale. The cache
    /// is cleared when it reaches 4,096 entries, so a stream of garbage types cannot grow it without bound.
    /// </summary>
    public static string NormalizedBaseType(string aircraftType)
    {
        if (NormalizedBaseTypeCache.TryGetValue(aircraftType, out string? cached))
        {
            return cached;
        }

        string normalized = StripTypePrefix(aircraftType).Trim().ToUpperInvariant();
        if (NormalizedBaseTypeCache.Count >= NormalizedBaseTypeCacheCap)
        {
            NormalizedBaseTypeCache.Clear();
        }

        NormalizedBaseTypeCache[aircraftType] = normalized;
        return normalized;
    }

    /// <summary>Current entry count of the memoised <see cref="NormalizedBaseType"/> cache. Exists for tests.</summary>
    public static int NormalizedBaseTypeCacheCount => NormalizedBaseTypeCache.Count;

    /// <summary>
    /// True when a leading '/'-separated segment of a filed type is a prefix (ERAM field 03 element a) rather than the
    /// type: a one- or two-digit formation count, an indicator (<c>H</c>, <c>J</c>, <c>S</c>), or a count followed by an
    /// indicator (<c>2H</c>, <c>12H</c>), the indicator in either case. Three digits (<c>123</c>) or trailing text
    /// (<c>2HX</c>) is not a prefix.
    /// </summary>
    public static bool IsTypePrefix(string segment)
    {
        int digits = 0;
        while ((digits < segment.Length) && char.IsAsciiDigit(segment[digits]))
        {
            digits++;
        }

        string indicator = segment[digits..];
        bool isIndicator = (indicator.Length == 1) && (char.ToUpperInvariant(indicator[0]) is 'H' or 'J' or 'S');
        return (digits <= 2) && (((indicator.Length == 0) && (digits > 0)) || isIndicator);
    }

    /// <summary>
    /// True when two type strings name the same ICAO designator once wake prefixes and equipment suffixes are stripped
    /// ("H/B763/L" and "b763"). Blank on either side is "no type", never the same type. The one comparison behind the
    /// filed-vs-actual type checks: the radar hint on the client and the scenario validator.
    /// </summary>
    public static bool IsSameBaseType(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        return string.Equals(StripTypePrefix(a).Trim(), StripTypePrefix(b).Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public string? ScenarioId { get; set; }
    public string Cid { get; set; } = "";

    /// <summary>
    /// Operational airport context (e.g. "OAK"). Set from the scenario aircraft's
    /// <c>airportId</c>, the scenario primary airport, or the ADD command's
    /// primary airport. Used by airport-relative commands (pattern entry, ERD)
    /// when <see cref="Phases.AssignedRunway"/> isn't yet set and the aircraft
    /// has no filed flight plan to provide a destination — typical for VFR
    /// cold-call aircraft.
    /// </summary>
    public string AirportId { get; set; } = "";

    /// <summary>Maximum stored length of <see cref="Note"/>. Keeps the datablock line bounded.</summary>
    public const int MaxNoteLength = 64;

    /// <summary>
    /// Instructor freetext note shown as an extra datablock line on the radar and
    /// ground views. Server-synced and snapshot-serialized so it follows the aircraft
    /// across views, reconnects, and recordings. Instructor-only — never projected to
    /// CRC student scopes. Preserves case/spaces; capped at <see cref="MaxNoteLength"/> chars.
    /// </summary>
    public string Note { get; set; } = "";

    /// <summary>
    /// The note as one datablock line: each run of line breaks (CRLF, LF or CR), with the whitespace around it, becomes one
    /// space. Text with no line break is returned as it is.
    /// </summary>
    public static string FlattenNote(string text)
    {
        string[] lines = text.Split(['\r', '\n']);
        if (lines.Length == 1)
        {
            return text;
        }

        IEnumerable<string> pieces = lines.Select((line, i) => TrimAroundBreaks(line, i == 0, i == lines.Length - 1));
        return string.Join(' ', pieces.Where(piece => piece.Length > 0));
    }

    // A line of a multi-line note without the whitespace next to its line breaks: the first keeps its start, the last its end.
    private static string TrimAroundBreaks(string line, bool first, bool last)
    {
        string end = first ? line : line.TrimStart();
        return last ? end : end.TrimEnd();
    }

    /// <summary>Caps note text to <see cref="MaxNoteLength"/> characters (trailing whitespace trimmed).</summary>
    public static string TruncateNote(string text)
    {
        string trimmed = text.TrimEnd();
        return trimmed.Length > MaxNoteLength ? trimmed[..MaxNoteLength] : trimmed;
    }

    /// <summary>Geographic position in degrees.</summary>
    public LatLon Position { get; set; }

    public TrueHeading TrueHeading { get; set; }

    /// <summary>Ground track direction in degrees true. Equals TrueHeading when there is no wind.</summary>
    public TrueHeading TrueTrack { get; set; }

    /// <summary>Cached magnetic declination at this aircraft's position. Updated each tick by FlightPhysics.</summary>
    public double Declination { get; set; }

    /// <summary>
    /// Position at which <see cref="Declination"/> was last recomputed. Used by
    /// <c>FlightPhysics.Update</c> to skip the expensive WMM evaluation when the aircraft
    /// has moved less than ~1 nm. <c>null</c> means "not cached yet". Carried through a snapshot
    /// (<c>AircraftSnapshotDto.DeclinationCachePosition</c>) so a restored aircraft keeps the original's
    /// declination; left out of this type's own JSON.
    /// </summary>
    [JsonIgnore]
    public LatLon? DeclinationCachePosition { get; set; }

    /// <summary>Magnetic heading derived from TrueHeading and Declination.</summary>
    public MagneticHeading MagneticHeading => TrueHeading.ToMagnetic(Declination);

    /// <summary>Magnetic track derived from TrueTrack and Declination.</summary>
    public MagneticHeading MagneticTrack => TrueTrack.ToMagnetic(Declination);

    public double Altitude { get; set; }

    /// <summary>
    /// Most recently observed wind components in knots (North, East), in the direction the
    /// wind blows TOWARD. Updated by FlightPhysics each tick from the WeatherProfile at the
    /// aircraft's altitude, on the ground and airborne alike. Zero when no weather is loaded.
    /// </summary>
    public (double N, double E) WindComponents { get; internal set; }

    /// <summary>
    /// Headwind component along the current heading, in knots (negative = tailwind).
    /// Derived from the cached <see cref="WindComponents"/>, so it round-trips through
    /// snapshots and replays with no extra state.
    /// </summary>
    public double HeadwindKts
    {
        get
        {
            double hdgRad = TrueHeading.Degrees * (Math.PI / 180.0);
            return -((WindComponents.N * Math.Cos(hdgRad)) + (WindComponents.E * Math.Sin(hdgRad)));
        }
    }

    /// <summary>
    /// Total wind speed in knots at the aircraft's position/altitude. Derived from the cached
    /// <see cref="WindComponents"/>, so it round-trips through snapshots and replays. Zero when
    /// no weather is loaded.
    /// </summary>
    public double WindSpeedKts => Math.Sqrt((WindComponents.N * WindComponents.N) + (WindComponents.E * WindComponents.E));

    /// <summary>
    /// Ground speed in knots. On the ground: equals IndicatedAirspeed, which carries wheel
    /// speed there (see that property's frame note). Airborne: derived from IAS → TAS
    /// (altitude correction) plus cached wind vector.
    /// </summary>
    public double GroundSpeed
    {
        get
        {
            if (IsOnGround)
            {
                return IndicatedAirspeed;
            }

            double tasKts = WindInterpolator.IasToTas(IndicatedAirspeed, Altitude);
            double hdgRad = TrueHeading.Degrees * (Math.PI / 180.0);
            double gsN = tasKts * Math.Cos(hdgRad) + WindComponents.N;
            double gsE = tasKts * Math.Sin(hdgRad) + WindComponents.E;
            return Math.Sqrt(gsN * gsN + gsE * gsE);
        }
    }

    /// <summary>
    /// Airborne: indicated airspeed in knots — what the pilot flies and ATC commands.
    /// ON THE GROUND this field carries groundspeed (wheel speed): taxi speeds, rollout
    /// coast/exit speeds, and braking rates are all ground-frame quantities, and the ASI
    /// is only meaningful at roll speeds. <see cref="GroundFrame"/> owns the conversions
    /// at the liftoff/touchdown transitions.
    /// </summary>
    public double IndicatedAirspeed { get; set; }

    public double VerticalSpeed { get; set; }

    public AircraftFlightPlan FlightPlan { get; set; } = new();

    public AircraftGroundOps Ground { get; set; } = new();

    public AircraftTransponder Transponder { get; set; } = new();

    public bool IsOnGround { get; set; }

    /// <summary>
    /// Latched by the tick loop the first time the aircraft is observed airborne and never
    /// cleared. Distinguishes a pre-departure aircraft (on ground, never flown — its flight plan
    /// is still "proposed") from a landed arrival (on ground, but has flown — its plan stays
    /// active). Snapshot-persisted.
    /// </summary>
    public bool HasBeenAirborne { get; set; }

    public ControlTargets Targets { get; } = new();
    public CommandQueue Queue { get; set; } = new();
    public PhaseList? Phases { get; set; }

    /// <summary>
    /// The taxi route the controller sees and a <c>CROSS</c> amends: the active one (<c>Ground.AssignedTaxiRoute</c>), else the one
    /// a TAXI on the landing rollout stored behind the exit (<see cref="PhaseList.TaxiRoute"/>), from the moment it is accepted.
    /// </summary>
    [JsonIgnore]
    public TaxiRoute? ActiveOrStoredTaxiRoute => Ground.AssignedTaxiRoute ?? Phases?.TaxiRoute;

    /// <summary>
    /// A <c>GIVEWAY</c> hold given while the aircraft is still on its landing runway (landing rollout or runway exit): it never slows
    /// or stops the aircraft there, and is neither judged nor aged until the aircraft is off the runway and taxiing.
    /// </summary>
    [JsonIgnore]
    public bool HasGiveWayPendingOnLandingRunway =>
        (Ground.Hold?.Kind == HoldKind.GiveWay) && (Phases?.CurrentPhase is LandingPhase or RunwayExitPhase);

    public List<DeferredDispatch> DeferredDispatches { get; } = [];
    public List<string> PendingWarnings { get; } = [];
    public List<string> PendingNotifications { get; } = [];

    /// <summary>
    /// Strip commands (AN / STRIP / SCAN / HSC / …) produced by preset, deferred, or triggered
    /// dispatch. <see cref="Commands.CommandDispatcher.ApplyCommand"/> queues them here rather than applying them
    /// inline, so a strip verb chained behind an aviation one lands after that dispatch instead of in the middle of
    /// it; the engine's own <c>TickStripDispatches</c> step drains the queue into
    /// <see cref="Simulation.Strips.StripCommandHandler"/> once per second, on every run kind.
    /// Each entry carries whether a scenario script queued it, so the drain can skip a scripted strip move while the
    /// session's "Run scenario strip moves" setting is off. Transient — not snapshot-serialized.
    /// </summary>
    public List<PendingStripDispatch> PendingStripDispatches { get; } = [];

    /// <summary>
    /// A departure-strip reprint the scripted route's flight-plan arm queued (<c>SimulationEngine.QueueDepartureStripReprint</c>)
    /// rather than printing inline: the engine's <c>TickStripDispatches</c> step prints it, ahead of the queued strip
    /// commands, under an id derived from the callsign and the second, on every run kind. Snapshot-serialized only while set, so a
    /// capture between the preset and the strip step restores it.
    /// </summary>
    public bool PendingDepartureStripReprint { get; set; }

    /// <summary>
    /// Pilot transmissions emitted by the sim in RPO mode when the
    /// <c>RpoShowPilotSpeech</c> scenario setting is on. Drained per tick into the
    /// terminal as <c>PilotSpeech</c>-kind entries (green). Each entry keeps both forms
    /// <see cref="Pilot.PilotResponder"/> built: the terminal shows the written
    /// <see cref="Pilot.PilotSpeechText.TerminalForRpo"/> line, and the spoken
    /// <see cref="Pilot.PilotSpeechText.Tts"/> form rides along unused by RPO. Solo mode queues delayed
    /// SAY/audio entries in <see cref="PendingPilotTransmissions"/>; RPO with the setting
    /// off keeps using <see cref="PendingWarnings"/>. Transient — not snapshot-serialized.
    /// </summary>
    public List<Pilot.PilotSpeechText> PendingPilotSpeech { get; } = [];

    /// <summary>
    /// Terse pilot readbacks for visual-acquisition events (RTIS / RFIS — the "Have
    /// N9225L in sight" / "Negative contact, looking" line). Drained per tick into the
    /// terminal as a <c>SayReadback</c>-kind entry (the kind starts with "Say" so the
    /// client routes it to the SAY channel just like the SPOS / SALT verb output).
    /// Used when the green <see cref="PendingPilotSpeech"/> path is not active —
    /// RPO mode without <c>RpoShowPilotSpeech</c> lands here. Solo mode uses the delayed
    /// <see cref="PendingPilotTransmissions"/> queue. Transient — not snapshot-serialized.
    /// </summary>
    public List<string> PendingPilotReadbacks { get; } = [];

    /// <summary>
    /// Typed solo-training pilot transmissions awaiting server broadcast to
    /// the client audio layer. Each entry stores compact terminal text plus
    /// bracket-free spoken text for TTS. Transient — not snapshot-serialized.
    /// </summary>
    public List<PilotTransmission> PendingPilotTransmissions { get; } = [];

    public List<ApproachScore> PendingApproachScores { get; } = [];
    public ApproachScore? ActiveApproachScore { get; set; }

    /// <summary>
    /// Set the first time any pilot transmission fires for this aircraft (spawn check-in,
    /// readback, leg announcement, proactive call). Cross-phase one-shot — gates "fresh-spawn"
    /// check-ins (FinalApproachPhase, future airborne-spawn) so they don't re-fire after the
    /// aircraft has already been talking. Snapshot-serialized so replays produce identical
    /// pilot output.
    /// </summary>
    public bool HasMadeInitialContact { get; set; }

    /// <summary>
    /// The AI-side counterpart of <see cref="HasMadeInitialContact"/>, keyed per answering position: the vNAS position
    /// ids of every AI-staffed position this pilot has already made an initial call to. Per position because AIM
    /// 4-2-3.a.1.1 makes each new facility or controller a fresh initial contact — an aircraft that called AI Oakland
    /// Ground still checks in with AI San Francisco Local on final at SFO. Kept apart from the student flag so a
    /// departure handled by AI Ground and AI Local still checks in with a human student radar position later (the rule
    /// scripted clearances follow). Snapshot-serialized in sorted order so snapshots stay byte-stable.
    /// </summary>
    public SortedSet<string> AiInitialContactPositionIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The vNAS position ids of the AI positions that have spoken to this aircraft: each names itself on its first transmission
    /// only (7110.65 2-4-8). Kept apart from <see cref="AiInitialContactPositionIds"/>, which records the pilot's own first call.
    /// Written with every accepted AI command, live and replayed: a position's <c>CT</c> takes its id out again, since it has sent the
    /// aircraft away, and every other command puts it in. Snapshot-serialized in sorted order.
    /// </summary>
    public SortedSet<string> AiSpokenToByPositionIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Set when the controller has used this aircraft's callsign in a successful live command.
    /// In solo training this satisfies the Class C "two-way radio communications established"
    /// entry gate after the pilot's initial contact (AIM §3-2-4).
    /// </summary>
    public bool HasControllerAcknowledgedInitialContact { get; set; }

    /// <summary>
    /// Whether a re-call of this pilot's garbled line (<see cref="Pilot.PilotTransmission.IsRecall"/>) waits on the frequency
    /// it is tuned to: true from the collision that queued it until it airs clean or is dropped. Set only by
    /// <see cref="SimulationWorld"/>'s pilot-transmission drain and its re-call cancel, so a replay sets it on the same second.
    /// </summary>
    public bool HasQueuedRecall { get; set; }

    /// <summary>
    /// The position the pilot is tuned to, or null when nothing has recorded one (the pilot is on the student's side). Set
    /// by a controller's CT or MON (to the target, <see cref="TrackOwner.Elsewhere"/> when the target resolves to no position)
    /// and FCA (to <see cref="TrackOwner.Elsewhere"/>), a student's or an AI controller's, in both solo training and RPO modes;
    /// by the airborne spawn stamp; and, in solo training, cleared back to the student when the student accepts a handoff from
    /// another position. In solo training a student contact held by the reaction delay marks it
    /// <see cref="TrackOwner.Elsewhere"/> at issue (<see cref="IsToldToLeave"/>). A student instruction never brings a pilot
    /// tuned elsewhere back: it is not heard. A scenario preset never tunes it. Snapshot-serialized so replays / rewinds
    /// restore post-transfer state without re-firing dependent behavior (solo evaluator's advisory scoring;
    /// InitialClimbPhase's radar-vectors SID release). Every write clears <see cref="TunedByAiTransfer"/>: a retune ends the
    /// move an AI controller's CT recorded.
    /// </summary>
    public TrackOwner? TunedPosition
    {
        get => _tunedPosition;
        set
        {
            _tunedPosition = value;
            TunedByAiTransfer = false;
        }
    }

    private TrackOwner? _tunedPosition;

    /// <summary>
    /// The pilot is on <see cref="TunedPosition"/> because an AI controller's CT moved it there (<see cref="TuneByAiTransfer"/>);
    /// cleared by the next retune. A pilot moved to an AI-staffed radar position this way waits for that position's own
    /// transfer before checking in with the student. Snapshot-serialized.
    /// </summary>
    public bool TunedByAiTransfer { get; private set; }

    /// <summary>
    /// Retunes the pilot to <paramref name="position"/> on an AI controller's CT and records that move
    /// (<see cref="TunedByAiTransfer"/>).
    /// </summary>
    public void TuneByAiTransfer(TrackOwner position)
    {
        TunedPosition = position;
        TunedByAiTransfer = true;
    }

    /// <summary>
    /// How many runway operations the aircraft has made in the sim, one at each: a liftoff off a runway
    /// (<see cref="GroundFrame.LiftOff"/>, or a helicopter's off a runway), a touch-and-go's touchdown, a stop-and-go's complete
    /// stop (not its touchdown), a full-stop touchdown on a runway and a low approach's threshold crossing. The touch-and-go,
    /// stop-and-go and low-approach ones are where an aircraft at the runway turns from arriving to departing (7110.65 3-8-2).
    /// Never cleared. Snapshot-serialized.
    /// </summary>
    public int RunwayOperationCount { get; set; }

    /// <summary>
    /// What the aircraft last did as a departure on a runway, and when; null before the first and after a full-stop landing. It is
    /// no count: a go-around writes it and still makes no <see cref="RunwayOperationCount"/>. Snapshot-serialized.
    /// </summary>
    public LastRunwayUse? LastRunwayUse { get; set; }

    /// <summary>
    /// The controller's plan for the aircraft after the runway, written only where the controller states intent; null when
    /// none is stated. The tower traffic role is computed from it (<see cref="TowerTrafficRoles.RoleOf"/>).
    /// Snapshot-serialized.
    /// </summary>
    public TowerPlan? TowerPlan { get; set; }

    /// <summary>
    /// The instructor has been warned once that this aircraft's airborne check-in is held because the pilot is tuned to another
    /// position. Snapshot-serialized so a restored session does not warn again.
    /// </summary>
    public bool AirborneCheckInHeldWarned { get; set; }

    /// <summary>
    /// The position a <c>MON</c> sent the pilot to monitor (the target it tuned to, the student's own position included), or
    /// null when the pilot is not monitoring. While set, the pilot makes none of the calls it would otherwise make to that
    /// position unprompted (<see cref="Pilot.MonitoringCall"/>); its read-backs are never withheld. Cleared by the next
    /// <c>CT</c>, <c>FCA</c> or <c>MON</c>, and by any instruction accepted from the monitored position. Snapshot-serialized.
    /// </summary>
    public TrackOwner? MonitoringUntilAddressed { get; private set; }

    /// <summary>
    /// The scenario time the first call withheld under the monitoring mark would have been made: the clock of
    /// <see cref="Pilot.MonitoringCall.UnpromptedCallDelaySeconds"/>. Null until a call is withheld; kept when the mark clears, so
    /// the withheld call waits out a pending reaction delay, and cleared once it is made.
    /// </summary>
    public double? MonitorWithheldCallAtSeconds { get; set; }

    /// <summary>Sets the monitoring mark to <paramref name="position"/>, restarting the withheld call's clock.</summary>
    public void StartMonitoring(TrackOwner position)
    {
        MonitoringUntilAddressed = position;
        MonitorWithheldCallAtSeconds = null;
    }

    /// <summary>Clears the monitoring mark: the pilot calls as usual again, a withheld call first.</summary>
    public void StopMonitoring() => MonitoringUntilAddressed = null;

    /// <summary>
    /// Ends ground monitoring as the aircraft leaves the ground: the mark and the withheld call's time both go, since no ground
    /// call is owed airborne.
    /// </summary>
    public void EndGroundMonitoring()
    {
        MonitoringUntilAddressed = null;
        MonitorWithheldCallAtSeconds = null;
    }

    /// <summary>
    /// The airport the pilot was cleared to: its filed destination at spawn, or the RPO's <c>APT</c>. The pilot flies
    /// direct to it when its route runs out. Never written by a flight-plan amendment: a scope or Flight Plan Editor
    /// change to <see cref="AircraftFlightPlan.Destination"/> does not reach the pilot. Empty when none.
    /// </summary>
    public string ClearedDestination { get; set; } = "";

    /// <summary>
    /// Clears the pilot to its filed destination (<see cref="ClearedDestination"/>), or to none when the aircraft has no
    /// flight plan. Called once the flight plan is final at spawn and on a live-traffic assume.
    /// </summary>
    public void ClearToFiledDestination() => ClearedDestination = FlightPlan.HasFlightPlan ? FlightPlan.Destination : "";

    /// <summary>
    /// The altitude the pilot filed when the aircraft was created, in feet: the climb a departure with no assigned
    /// altitude and no SID altitude flies to. Set at spawn, or else, while it is unset, by the first filing that carries an
    /// altitude (an amendment carrying a route, departure, destination or aircraft type), which gives it that altitude.
    /// Never written by an altitude-only amendment, so a STARS <c>++</c>, a <c>CRUISE</c>/<c>QZ</c> or an ERAM altitude
    /// amendment of <see cref="AircraftFlightPlan.Altitude"/> stays data only. Null when none was filed.
    /// </summary>
    public int? FiledCruiseAltitudeFt { get; set; }

    /// <summary>
    /// The altitude a climb via is capped at, from the filed altitude's form (<see cref="PlannedAltitude.ClimbViaCapFeet"/>):
    /// a single altitude or a block's ceiling; null for any other form (above, fix-qualified, VFR, VFR-on-top) and when
    /// none was filed. Set beside <see cref="FiledCruiseAltitudeFt"/> at the same filing moments, and like it never written
    /// by an altitude-only amendment.
    /// </summary>
    public int? ClimbViaCruiseCapFt { get; set; }

    /// <summary>
    /// Takes the filed altitude as the pilot's (<see cref="FiledCruiseAltitudeFt"/>) and its climb-via cap
    /// (<see cref="ClimbViaCruiseCapFt"/>). Called once the flight plan is final at spawn, a live-traffic shadow's included
    /// (the assume keeps what the shadow spawned with). A later first filing sets the fields from the altitude it carries
    /// instead.
    /// </summary>
    public void ClearToFiledAltitude()
    {
        FiledCruiseAltitudeFt = FlightPlan.Altitude.CruiseFeet;
        ClimbViaCruiseCapFt = FlightPlan.Altitude.ClimbViaCapFeet;
    }

    /// <summary>
    /// Whether the pilot has left the student's frequency: tuned to a position (<see cref="TunedPosition"/>) that is not
    /// <paramref name="studentPosition"/> by callsign, or tuned to any position when there is no student. Compared by
    /// callsign, never by TCP, because tower-cab positions (OAK_GND, OAK_TWR) share one.
    /// </summary>
    public bool IsTunedAwayFrom(TrackOwner? studentPosition) =>
        (TunedPosition is not null) && ((studentPosition is null) || !TunedPosition.IsSamePositionByCallsign(studentPosition));

    /// <summary>
    /// Whether the pilot has been told to leave the frequency and the contact still waits out its reaction delay: tuned to
    /// <see cref="TrackOwner.Elsewhere"/> with the deferral that marked it pending (<see cref="DeferredDispatch.MarkedToldToLeave"/>).
    /// The crew acknowledges and switches (AIM 4-2-3), so it opens no call of its own meanwhile.
    /// </summary>
    public bool IsToldToLeave =>
        (TunedPosition?.IsSamePositionByCallsign(TrackOwner.Elsewhere) == true) && DeferredDispatches.Exists(d => d.MarkedToldToLeave);

    /// <summary>
    /// Scenario-elapsed seconds at which this aircraft entered the world. Stamped by
    /// <see cref="SimulationEngine"/> at every production spawn path (immediate scenario
    /// load, delayed-queue release, arrival generator, force-spawn, replay restore).
    /// Snapshot-serialized so per-aircraft debrief time-on-frequency survives recording
    /// round-trip. Tests that bypass <c>SimulationEngine</c> and call
    /// <c>SimulationWorld.AddAircraft</c> directly leave it at 0 — debrief metadata is
    /// optional in those paths.
    /// </summary>
    public double SpawnedAtSeconds { get; set; }

    /// <summary>
    /// Count of commanded repositions by WARP or WARPG on this aircraft. Transient: never written to the snapshot DTO,
    /// and a restored aircraft starts at 0. A soak detector compares it between seconds to tell a commanded reposition
    /// from a teleport.
    /// </summary>
    [JsonIgnore]
    public int RepositionCount { get; set; }

    /// <summary>
    /// True when this aircraft was produced by an arrival generator (the simulated-TRACON
    /// arrival stream), set at the single generator spawn path
    /// (<see cref="SimulationEngine.SpawnGeneratedArrival"/>) before the aircraft enters the
    /// world. Scopes the in-trail spacing manager to generator arrivals only. Snapshot-
    /// serialized so it survives recording round-trip / recorded-spawn replay; non-required so
    /// pre-feature recordings default to <see langword="false"/> (no auto-spacing on replay).
    /// </summary>
    public bool IsGeneratorArrival { get; set; }

    /// <summary>
    /// True when this aircraft was produced by an overflight generator — a VFR transit that never lands, so
    /// the destination-matching auto-delete that cleans up arrivals can never reach it. Paired with
    /// <see cref="OverflightExitDistanceNm"/>, which tells the server when the transit has left.
    /// </summary>
    public bool IsGeneratedOverflight { get; set; }

    /// <summary>
    /// Distance from the primary airport, in nautical miles, past which an outbound generated overflight is
    /// deleted. Null for every aircraft that is not a generated overflight.
    /// </summary>
    public double? OverflightExitDistanceNm { get; set; }

    /// <summary>
    /// Scenario-elapsed seconds at which the aircraft's session ended from the student
    /// controller's perspective (landed, handed off, or dropped). Null while the aircraft
    /// is still active. Set by <see cref="Phases.Tower.LandingPhase"/> on touchdown,
    /// <see cref="Commands.ContactCommandHandler"/> on <c>CT</c>/<c>FCA</c>, and the
    /// engine on explicit deletion. Snapshot-serialized.
    /// </summary>
    public double? CompletedAtSeconds { get; set; }

    /// <summary>
    /// Why <see cref="CompletedAtSeconds"/> was stamped. Mirrors the timestamp;
    /// <see cref="Training.CompletionReason.Active"/> while the aircraft is still in
    /// service. Snapshot-serialized.
    /// </summary>
    public CompletionReason CompletionReason { get; set; } = CompletionReason.Active;

    /// <summary>
    /// Free-form completion detail — runway id for <see cref="Training.CompletionReason.Landed"/>,
    /// position callsign for <see cref="Training.CompletionReason.HandedOff"/>. Null while
    /// active. Snapshot-serialized.
    /// </summary>
    public string? CompletionDetail { get; set; }

    /// <summary>
    /// The Class B the pilot holds a VFR clearance into (FAA 7110.65 §7-9-2), explicit (<c>CLBRV</c>) or implied by an
    /// instruction that can only be flown by entering it, named by its area name (the volume's Ident, else its ICAO id),
    /// which covers every shelf volume of that Class B; null when it holds none. Written only by
    /// <see cref="GrantBravoClearance"/> and <see cref="EndBravoClearance"/>. The entry gates read it through
    /// <see cref="IsClearedIntoBravo"/>; the expiry tick (<see cref="Pilot.PilotProactive.TickBravoClearanceExpiry"/>) reads
    /// this field and the two below directly. Snapshot-serialized so replays keep the entry gate state.
    /// </summary>
    public string? ClearedBravoIdent { get; private set; }

    /// <summary>
    /// Whether the aircraft has been laterally inside the Class B named by <see cref="ClearedBravoIdent"/> since the
    /// clearance (explicit or implied) was given. Before entry nothing but a landing or a new grant ends the clearance;
    /// after it, a continuous exit does (<see cref="BravoExitSinceSeconds"/>). Written only by
    /// <see cref="MarkClearedBravoEntered"/> and reset by <see cref="GrantBravoClearance"/> and
    /// <see cref="EndBravoClearance"/>; read directly by the expiry tick. Snapshot-serialized.
    /// </summary>
    public bool HasEnteredClearedBravo { get; private set; }

    /// <summary>Whether the pilot holds a Class B clearance into the Class B named <paramref name="ident"/> (case-insensitive).</summary>
    public bool IsClearedIntoBravo(string ident) => string.Equals(ClearedBravoIdent, ident, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The boundary hold the dispatcher lifted out of the phase list while a controller command is judged against the phase
    /// held behind it (<c>CommandDispatcher.DispatchCompoundCore</c>, <c>BuildApplyAction</c>); null when no lift is in
    /// progress. Kept on the aircraft, not the list, so a command that drops or replaces the list mid-lift still leaves the
    /// hold visible to "is the pilot waiting on this Class B?" (<see cref="ImplicitBravoClearance.CaptureWait"/>). Transient:
    /// a lift never spans a tick, so no snapshot carries it.
    /// </summary>
    [JsonIgnore]
    public AirspaceBoundaryHoldPhase? LiftedBoundaryHold { get; internal set; }

    /// <summary>
    /// Grants the Class B clearance into the Class B named <paramref name="ident"/>, replacing any other; not yet entered.
    /// It also ends a <see cref="RemainOutsideBravo"/> instruction for that Class B: the clearance is what it waited for.
    /// </summary>
    public void GrantBravoClearance(string ident)
    {
        ClearedBravoIdent = ident;
        HasEnteredClearedBravo = false;
        BravoExitSinceSeconds = null;
        if (IsRemainOutsideBravo(ident))
        {
            RemainOutsideBravo = null;
        }
    }

    /// <summary>
    /// The controller's "remain outside Bravo airspace" (<c>RMOB</c>, FAA 7110.65 §7-9-2.a) the pilot is under: the Class
    /// B (its area name), the minutes it was told to expect clearance in, and its one "any estimate on the bravo?" ask;
    /// null when there is none. While it stands the pilot takes no implicit clearance into that Class B and raises no
    /// request of its own for it. It never coexists with a clearance into the same Class B:
    /// <see cref="StartRemainOutsideBravo"/> ends that clearance, and <see cref="GrantBravoClearance"/> (an explicit
    /// <c>CLBRV</c>) ends it. A landing, leaving the area and the clearance-expiry tick leave it alone. Snapshot-serialized.
    /// </summary>
    public Pilot.RemainOutsideBravoState? RemainOutsideBravo { get; private set; }

    /// <summary>
    /// The pilot's own cap beneath a Class B shelf while a phase runs (<see cref="Pilot.PilotProactive.TickBravoCap"/>, solo
    /// training only); null when there is none. Written only by <see cref="StartBravoCap"/> (a new cap, a lowered one, or
    /// the hand-over from a free-flight level-off hold that ends skipped), <see cref="ReleaseBravoCap"/>,
    /// <see cref="DropBravoCap"/>, <see cref="ReassertBravoCap"/>, <see cref="NoteControllerAltitudeCommand"/> and the
    /// snapshot restore (<see cref="FromSnapshot"/>). A phase change or a list replacement never ends it.
    /// </summary>
    public Pilot.BravoCap? BravoCap { get; private set; }

    /// <summary>
    /// How many controller altitude commands (CM, DM, a VFR altitude restriction, PTAC, force altitude, warp) the aircraft
    /// has been given: each one bumps it (<see cref="NoteControllerAltitudeCommand"/>), so the pilot's unable is keyed on
    /// the command, not on the altitude or on the cap that judged it.
    /// </summary>
    public int ControllerAltitudeCommandCount { get; private set; }

    /// <summary>
    /// The <see cref="ControllerAltitudeCommandCount"/> the pilot last advised unable for under a Class B shelf; null when
    /// it never has. An unable fires at most once per controller command, across a cap's release and restart.
    /// </summary>
    public int? AirspaceUnableAdvisedCommand { get; private set; }

    /// <summary>Whether the current controller altitude command has not yet drawn an airspace unable.</summary>
    public bool IsAirspaceUnableDue => AirspaceUnableAdvisedCommand != ControllerAltitudeCommandCount;

    /// <summary>Records that the pilot advised unable for the current controller altitude command.</summary>
    public void MarkAirspaceUnableAdvised() => AirspaceUnableAdvisedCommand = ControllerAltitudeCommandCount;

    /// <summary>
    /// The Class B whose boundary the pilot, flying a running phase below 400 ft AGL, said it is unable to hold for: set
    /// when it says so, null again when that boundary encounter ends (30 s with no projected entry into it, a change of the
    /// current phase, a clearance into it, or out of the in-phase scope), so the line is said once per encounter
    /// (<see cref="Pilot.PilotProactive.TickAirspaceBoundaryRespect"/>).
    /// </summary>
    public string? InPhaseHoldUnableArea { get; internal set; }

    /// <summary>
    /// The scenario second (<see cref="SimScenarioState.ElapsedSeconds"/>) the entry into <see cref="InPhaseHoldUnableArea"/>
    /// was last projected; set and cleared with it.
    /// </summary>
    public double? InPhaseHoldUnableSeenAtSeconds { get; internal set; }

    /// <summary>
    /// The name of the phase the pilot flew when it said it is unable to hold; set and cleared with
    /// <see cref="InPhaseHoldUnableArea"/>.
    /// </summary>
    public string? InPhaseHoldUnablePhase { get; internal set; }

    /// <summary>
    /// The Class B an RPO session's instructor was warned this aircraft's running phase will enter uncleared: set when the
    /// warning goes out, null again when that encounter ends (the entry no longer seen, a clearance into it, or out of the
    /// scope), so the warning goes out once per encounter (<see cref="Pilot.PilotProactive.TickRpoPathWarning"/>).
    /// </summary>
    public string? InPhaseWarnedArea { get; internal set; }

    /// <summary>
    /// The Class B of an orbit put in front of a running phase whose advisory the pilot has not yet said, because the orbit
    /// went in while it was not yet in contact or was tuned away from the student: set when the orbit goes in, said (and null
    /// again) the first second the pilot can speak to the student, or null when that orbit ends first
    /// (<see cref="Pilot.PilotProactive.TickAirspaceBoundaryRespect"/>).
    /// </summary>
    public string? InPhaseOrbitAdvisoryOwed { get; internal set; }

    /// <summary>
    /// A controller altitude command was applied: counts it and ends the Class B cap. A ceiling the command wrote is left
    /// alone; while the cap's own ceiling still stands (the command wrote none) the prior ceiling is put back, so the cap
    /// never outlives its record as a controller bound. Call it before the command writes its ceiling. The next proactive
    /// step judges the cap afresh, with the command's bound as its prior ceiling.
    /// </summary>
    public void NoteControllerAltitudeCommand()
    {
        ControllerAltitudeCommandCount++;
        if ((BravoCap is { } cap) && (Targets.AltitudeCeiling == cap.Ceiling))
        {
            Targets.AltitudeCeiling = cap.PriorCeiling;
        }

        BravoCap = null;
    }

    /// <summary>
    /// The controller's altitude ceiling: <see cref="ControlTargets.AltitudeCeiling"/> with the Class B cap taken out, which
    /// is a pilot self-restriction and never a controller bound.
    /// </summary>
    public double? ControllerAltitudeCeiling =>
        ((BravoCap is { } cap) && (Targets.AltitudeCeiling == cap.Ceiling)) ? cap.PriorCeiling : Targets.AltitudeCeiling;

    /// <summary>
    /// The cap record a snapshot holds, or null when it holds none. Its area, volume and cap are written together, so a
    /// partial set is corrupt: no record is restored and a warning names the aircraft.
    /// </summary>
    private static Pilot.BravoCap? RestoreBravoCap(AircraftSnapshotDto dto)
    {
        if (dto.BravoCapAreaName is not { } area)
        {
            return null;
        }

        if ((dto.BravoCapVolumeId is not { } volumeId) || (dto.BravoCapFtMsl is not { } capFt))
        {
            Log.SnapshotHoldsAPartialClassB(dto.Callsign, area, dto.BravoCapVolumeId, dto.BravoCapFtMsl);
            return null;
        }

        return new Pilot.BravoCap(area, volumeId, capFt, dto.BravoCapPriorCeiling, dto.BravoCapPriorTargetAltitude);
    }

    /// <summary>Starts <paramref name="cap"/> (or replaces the standing one) and writes its ceiling.</summary>
    public void StartBravoCap(Pilot.BravoCap cap)
    {
        BravoCap = cap;
        Targets.AltitudeCeiling = cap.Ceiling;
    }

    /// <summary>
    /// Ends the cap and, while its ceiling still stands, puts back the prior ceiling (a controller's bound when one was in
    /// force) and the prior target altitude that physics nulled on capture, as the level-off hold does.
    /// </summary>
    public void ReleaseBravoCap()
    {
        if (BravoCap is not { } cap)
        {
            return;
        }

        if (Targets.AltitudeCeiling == cap.Ceiling)
        {
            Targets.AltitudeCeiling = cap.PriorCeiling;
            Targets.TargetAltitude ??= cap.PriorTargetAltitude;
        }

        BravoCap = null;
    }

    /// <summary>Ends the cap without touching the targets: a controller altitude command replaced its ceiling.</summary>
    public void DropBravoCap() => BravoCap = null;

    /// <summary>
    /// Writes the cap again after something other than a controller altitude command nulled the ceiling (a go-around drops
    /// every altitude restriction): the cap alone, any prior bound having gone with it, and <paramref name="targetAltitude"/>
    /// (the go-around's own target) as the target put back on release. Returns whether a cap was re-asserted.
    /// </summary>
    public bool ReassertBravoCap(double? targetAltitude)
    {
        if (BravoCap is not { } cap)
        {
            return false;
        }

        BravoCap = cap with { PriorCeiling = null, PriorTargetAltitude = targetAltitude };
        Targets.AltitudeCeiling = cap.CapFtMsl;
        return true;
    }

    /// <summary>Whether the pilot is told to remain outside the Class B named <paramref name="ident"/> (case-insensitive).</summary>
    public bool IsRemainOutsideBravo(string ident) =>
        (RemainOutsideBravo is { } remain) && string.Equals(remain.Ident, ident, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tells the pilot to remain outside the Class B named <paramref name="ident"/>, ending any clearance into it. The ask
    /// is scheduled at <paramref name="askDueSeconds"/> (scenario-elapsed seconds; null for none) unless the pilot has
    /// already voiced its ask under an earlier instruction for the same Class B: it asks once only.
    /// </summary>
    public void StartRemainOutsideBravo(string ident, int? minutes, double? askDueSeconds)
    {
        if (IsClearedIntoBravo(ident))
        {
            EndBravoClearance();
        }

        bool askVoiced = (RemainOutsideBravo is { AskVoiced: true }) && IsRemainOutsideBravo(ident);
        RemainOutsideBravo = new Pilot.RemainOutsideBravoState(ident, minutes, askVoiced ? null : askDueSeconds, askVoiced);
    }

    /// <summary>The pilot has asked "any estimate on the bravo?": no further ask is scheduled.</summary>
    public void MarkRemainOutsideAskVoiced()
    {
        if (RemainOutsideBravo is { } remain)
        {
            RemainOutsideBravo = remain with { AskDueSeconds = null, AskVoiced = true };
        }
    }

    /// <summary>Cancels a scheduled ask (the pilot left the frequency), keeping the instruction itself.</summary>
    public void CancelRemainOutsideAsk()
    {
        if (RemainOutsideBravo is { AskDueSeconds: not null } remain)
        {
            RemainOutsideBravo = remain with { AskDueSeconds = null };
        }
    }

    /// <summary>
    /// When the aircraft, after entering its cleared Class B, was first seen laterally outside every volume of it with no
    /// re-entry projected, in scenario-elapsed seconds; null while it is inside or a re-entry is projected. The clearance
    /// ends once this has held for <see cref="Pilot.ImplicitBravoClearance.ExitGraceSeconds"/>. Written only by
    /// <see cref="MarkOutsideClearedBravo"/>, and cleared by <see cref="ClearBravoExit"/>, <see cref="MarkClearedBravoEntered"/>,
    /// <see cref="GrantBravoClearance"/> and <see cref="EndBravoClearance"/>; read directly by the expiry tick.
    /// Snapshot-serialized.
    /// </summary>
    public double? BravoExitSinceSeconds { get; private set; }

    /// <summary>
    /// Records that the aircraft is laterally inside the Class B it is cleared into, which also ends any exit in progress;
    /// nothing when it holds no clearance.
    /// </summary>
    public void MarkClearedBravoEntered()
    {
        HasEnteredClearedBravo = ClearedBravoIdent is not null;
        BravoExitSinceSeconds = null;
    }

    /// <summary>
    /// Records that the aircraft is outside its cleared Class B with no re-entry projected at <paramref name="nowSeconds"/>,
    /// keeping the first such moment, and returns the seconds since it.
    /// </summary>
    public double MarkOutsideClearedBravo(double nowSeconds)
    {
        BravoExitSinceSeconds ??= nowSeconds;
        return nowSeconds - BravoExitSinceSeconds.Value;
    }

    /// <summary>A re-entry into the cleared Class B is projected again: the exit in progress is over.</summary>
    public void ClearBravoExit() => BravoExitSinceSeconds = null;

    /// <summary>Ends the Class B clearance: the aircraft left that Class B, or landed.</summary>
    public void EndBravoClearance()
    {
        ClearedBravoIdent = null;
        HasEnteredClearedBravo = false;
        BravoExitSinceSeconds = null;
    }

    /// <summary>
    /// Set after <c>LinedUpAndWaitingPhase</c>'s 10-second "ready" reminder fires once. Never
    /// cleared — a single LUAW is one logical event, so a touch-and-go's second LUAW does
    /// not re-fire the reminder. Snapshot-serialized.
    /// </summary>
    public bool HasAnnouncedLinedUpReady { get; set; }

    /// <summary>
    /// True while the "approaching final without a landing clearance" warning has fired on
    /// the current final approach and the aircraft still lacks a landing clearance. Drives
    /// the flashing red <c>NoLndgClnc</c> datablock line on the client. Written each tick by
    /// <see cref="Phases.Tower.FinalApproachPhase"/>; cleared when a landing clearance is
    /// granted or when the phase yields to <c>GoAroundPhase</c>. Snapshot-serialized.
    /// </summary>
    public bool NoLandingClearanceWarningActive { get; set; }

    /// <summary>
    /// Latest solo-training pilot-originated request still waiting on controller action.
    /// Snapshot-serialized so replay/export preserves follow-up timing.
    /// </summary>
    public PilotPendingRequest? PendingPilotRequest { get; set; }

    /// <summary>
    /// When (scenario-elapsed seconds) the student or a controller AI last gave an accepted descent clearance to an
    /// altitude below the aircraft, or any other descent clearance, after the aircraft made its initial contact
    /// (<see cref="PilotRequestTracker.StampDescentClearance"/>). Scripted presets never set it. Null until one is given.
    /// <see cref="PilotProactive.TickDescentRequest"/> waits after it before asking for lower again. Snapshot-serialized.
    /// </summary>
    public double? DescentClearedAtSeconds { get; set; }

    /// <summary>
    /// When (scenario-elapsed seconds) the student or a controller AI last told the pilot what approach to expect with an
    /// accepted EAPP (<see cref="PilotRequestTracker.StampExpectedApproach"/>). The scenario's seeded expected approach and
    /// scripted presets never set it; leaving the destination's arrival state (an airport change) clears it. While set, the
    /// pilot does not request an approach assignment (<see cref="PilotProactive.TickArrivalApproachRequest"/>).
    /// Snapshot-serialized.
    /// </summary>
    public double? ExpectedApproachAdvisedAtSeconds { get; set; }

    /// <summary>
    /// The aircraft's memory of its last capped request for lower: set when one reaches its cap
    /// (<see cref="PilotRequestTracker.TryQueueFollowUp"/>) or re-opens (<see cref="PilotProactive.TickDescentRequest"/>),
    /// kept when another request replaces it, and cleared only by a descent clearance
    /// (<see cref="PilotRequestTracker.StampDescentClearance"/>). Snapshot-serialized.
    /// </summary>
    public DescentRequestCap DescentRequestCap { get; set; }

    /// <summary>
    /// When (scenario-elapsed seconds) the aircraft's capped request for lower was last repeated: set with
    /// <see cref="DescentRequestCap"/> when the cap is reached, cleared with it by a descent clearance. A
    /// <c>Reopenable</c> cap re-opens no sooner than 120 s after it. Snapshot-serialized.
    /// </summary>
    public double? DescentRequestCappedAtSeconds { get; set; }

    /// <summary>
    /// The latest line this aircraft spoke, recorded when the frequency dequeued it. Null until the aircraft transmits.
    /// Snapshot-serialized so a restored aircraft can still repeat it.
    /// </summary>
    public AircraftLastPilotTransmission? LastPilotTransmission { get; set; }

    /// <summary>
    /// A "say again" is waiting for <see cref="LastPilotTransmission"/> to be repeated. Cleared when the repeat is
    /// dequeued, when the frequency is emptied with nobody answering, or when the aircraft has left the student's
    /// frequency (<see cref="IsTunedAwayFrom"/>), which also drops a repeat already queued. Snapshot-serialized so
    /// a rewind still owes the repeat.
    /// </summary>
    public bool PendingRepeat { get; set; }

    /// <summary>
    /// A "say again callsign" is waiting for the aircraft to say its callsign alone. Cleared with
    /// <see cref="PendingRepeat"/>; at most one of the two is set. Snapshot-serialized so a rewind still owes the reply.
    /// </summary>
    public bool PendingRepeatCallsignOnly { get; set; }

    public NavTickDiag? LastNavDiag { get; set; }

    public AircraftTrack Track { get; set; } = new();

    public AircraftStarsState Stars { get; set; } = new();

    public AircraftApproachState Approach { get; set; } = new();

    public AircraftProcedure Procedure { get; set; } = new();

    /// <summary>Current bank angle in degrees. Positive = right bank, negative = left bank. Zero when wings level.</summary>
    public double BankAngle { get; set; }

    /// <summary>
    /// The turn rate the aircraft is flying under the <see cref="TurnModel.Ramp"/> turn model, in signed degrees per second
    /// (positive right); <see cref="BankAngle"/> is derived from it. Null under <see cref="TurnModel.Instant"/> and whenever
    /// the ramp does not apply (no target heading, on the ground, a helicopter hovering or air-taxiing).
    /// </summary>
    public double? AppliedTurnRateDegPerSec { get; set; }

    public AircraftPattern Pattern { get; set; } = new();

    /// <summary>
    /// Pilot-side "watch for a condition" state — populated when RTIS soft-fails
    /// (pilot keeps looking for traffic) or, in the future, for other
    /// report-when-satisfied conditions. Re-evaluated each tick by
    /// <see cref="PilotObservationUpdater"/>. Ephemeral runtime state — not
    /// persisted in snapshots.
    /// </summary>
    public List<PilotObservation> PendingObservations { get; } = [];

    public AircraftVoice Voice { get; set; } = new();

    public AircraftHoldAnnotation HoldAnnotation { get; set; } = new();

    public AircraftEramState Eram { get; set; } = new();

    public AircraftClearance Clearance { get; set; } = new();

    public AircraftGhostTrack Ghost { get; set; } = new();

    public AircraftDataBlock DataBlock { get; set; } = new();

    /// <summary>AP/1B military training route clearance state. See <see cref="AircraftMilitaryRoute"/>.</summary>
    public AircraftMilitaryRoute MilitaryRoute { get; set; } = new();

    /// <summary>The stored situation and liftoff time. See <see cref="AircraftSituationState"/>.</summary>
    public AircraftSituationState Situation { get; set; } = new();

    /// <summary>
    /// Live-traffic state while this aircraft is a shadow of a real aircraft (driven by external
    /// samples via <see cref="LiveTrafficKinematics"/>, not <see cref="FlightPhysics"/>). Null for
    /// every simulated aircraft; assuming a shadow sets it to null.
    /// </summary>
    public AircraftLiveTraffic? LiveTraffic { get; set; }

    /// <summary>True while the aircraft is driven by live-traffic samples rather than the simulation.</summary>
    [JsonIgnore]
    public bool IsShadow => LiveTraffic is not null;

    /// <summary>
    /// True for an aircraft that used to be a live-traffic shadow: <c>LiveTrafficAssumer.Assume</c> sets it when it
    /// converts the shadow and clears <see cref="LiveTraffic"/>. <c>UNASSUME</c> reads it to tell an aircraft the feed
    /// can take back from one the simulation created. A flag rather than the feed identity, because a track no product
    /// gave a GUFI has none. Snapshot-serialized.
    /// </summary>
    public bool AssumedFromLiveTraffic { get; set; }

    /// <summary>Sim-seconds between <see cref="PositionHistory"/> samples (the <c>PositionHistory</c> spine step).</summary>
    public const int PositionHistorySampleSeconds = 5;

    /// <summary>Ring-buffer depth of <see cref="PositionHistory"/> — the history-trail dots every display projects.</summary>
    public const int PositionHistoryCapacity = 10;

    /// <summary>Position history for the radar and surface history trails, one sample every <see cref="PositionHistorySampleSeconds"/>.</summary>
    public List<(double Lat, double Lon)> PositionHistory { get; } = new(PositionHistoryCapacity);

    /// <summary>The snapshot's <see cref="DescentRequestCap"/>, or an <see cref="InvalidDataException"/> naming a value it does not define.</summary>
    private static DescentRequestCap RestoreDescentRequestCap(int value) =>
        Enum.IsDefined(typeof(DescentRequestCap), value)
            ? (DescentRequestCap)value
            : throw new InvalidDataException($"Snapshot DescentRequestCap {value} is not a defined value");

    public static AircraftState FromSnapshot(AircraftSnapshotDto dto, AirportGroundLayout? groundLayout)
    {
        var ac = new AircraftState
        {
            Callsign = dto.Callsign,
            AircraftType = dto.AircraftType,
            ScenarioId = dto.ScenarioId,
            Cid = dto.Cid,
            AirportId = dto.AirportId,
            Note = dto.Note,
            PendingDepartureStripReprint = dto.PendingDepartureStripReprint == true,
            Position = dto.Position,
            TrueHeading = TrueHeading.FromSnapshot(dto.TrueHeadingDeg),
            TrueTrack = TrueHeading.FromSnapshot(dto.TrueTrackDeg),
            Declination = dto.Declination,
            DeclinationCachePosition = dto.DeclinationCachePosition,
            Altitude = dto.Altitude,
            IndicatedAirspeed = dto.IndicatedAirspeed,
            VerticalSpeed = dto.VerticalSpeed,
            BankAngle = dto.BankAngle,
            AppliedTurnRateDegPerSec = dto.AppliedTurnRateDegPerSec,
            FlightPlan = AircraftFlightPlan.FromSnapshot(dto.FlightPlan),
            Ground = AircraftGroundOps.FromSnapshot(dto.Ground, groundLayout),
            Transponder = AircraftTransponder.FromSnapshot(dto.Transponder),
            IsOnGround = dto.IsOnGround,
            HasBeenAirborne = dto.HasBeenAirborne,
            HasMadeInitialContact = dto.HasMadeInitialContact,
            AiInitialContactPositionIds = new SortedSet<string>(dto.AiInitialContactPositionIds ?? [], StringComparer.Ordinal),
            AiSpokenToByPositionIds = new SortedSet<string>(dto.AiSpokenToByPositionIds ?? [], StringComparer.Ordinal),
            HasControllerAcknowledgedInitialContact = dto.HasControllerAcknowledgedInitialContact,
            HasQueuedRecall = dto.HasQueuedRecall,
            TunedPosition = dto.TunedPosition is null ? null : TrackOwner.FromSnapshot(dto.TunedPosition),
            TunedByAiTransfer = dto.TunedByAiTransfer,
            RunwayOperationCount = dto.RunwayOperationCount,
            LastRunwayUse = dto.LastRunwayUse is null ? null : LastRunwayUse.FromSnapshot(dto.LastRunwayUse),
            TowerPlan = dto.TowerPlan is null ? null : TowerPlan.FromSnapshot(dto.TowerPlan, dto.RunwayOperationCount),
            AirborneCheckInHeldWarned = dto.AirborneCheckInHeldWarned,
            MonitoringUntilAddressed = dto.MonitoringUntilAddressed is null ? null : TrackOwner.FromSnapshot(dto.MonitoringUntilAddressed),
            MonitorWithheldCallAtSeconds = dto.MonitorWithheldCallAtSeconds,
            ClearedDestination = dto.ClearedDestination ?? "",
            FiledCruiseAltitudeFt = dto.FiledCruiseAltitudeFt,
            ClimbViaCruiseCapFt = dto.ClimbViaCruiseCapFt,
            SpawnedAtSeconds = dto.SpawnedAtSeconds,
            IsGeneratorArrival = dto.IsGeneratorArrival,
            IsGeneratedOverflight = dto.IsGeneratedOverflight,
            OverflightExitDistanceNm = dto.OverflightExitDistanceNm,
            CompletedAtSeconds = dto.CompletedAtSeconds,
            CompletionReason = (CompletionReason)dto.CompletionReasonValue,
            CompletionDetail = dto.CompletionDetail,
            ClearedBravoIdent = dto.ClearedBravoIdent,
            HasEnteredClearedBravo = dto.HasEnteredClearedBravo,
            BravoExitSinceSeconds = dto.BravoExitSinceSeconds,
            RemainOutsideBravo = dto.RemainOutsideBravoIdent is { } remainIdent
                ? new Pilot.RemainOutsideBravoState(
                    remainIdent,
                    dto.RemainOutsideBravoMinutes,
                    dto.RemainOutsideBravoAskDueSeconds,
                    dto.RemainOutsideBravoAskVoiced
                )
                : null,
            BravoCap = RestoreBravoCap(dto),
            ControllerAltitudeCommandCount = dto.ControllerAltitudeCommandCount,
            AirspaceUnableAdvisedCommand = dto.AirspaceUnableAdvisedCommand,
            InPhaseHoldUnableArea = dto.InPhaseHoldUnableArea,
            InPhaseHoldUnableSeenAtSeconds = dto.InPhaseHoldUnableSeenAtSeconds,
            InPhaseHoldUnablePhase = dto.InPhaseHoldUnablePhase,
            InPhaseWarnedArea = dto.InPhaseWarnedArea,
            InPhaseOrbitAdvisoryOwed = dto.InPhaseOrbitAdvisoryOwed,
            HasAnnouncedLinedUpReady = dto.HasAnnouncedLinedUpReady,
            NoLandingClearanceWarningActive = dto.NoLandingClearanceWarningActive,
            PendingPilotRequest = dto.PendingPilotRequest is not null ? PilotPendingRequest.FromSnapshot(dto.PendingPilotRequest) : null,
            DescentClearedAtSeconds = dto.DescentClearedAtSeconds,
            ExpectedApproachAdvisedAtSeconds = dto.ExpectedApproachAdvisedAtSeconds,
            // Snapshots from before the field restore no capped request for lower.
            DescentRequestCap = RestoreDescentRequestCap(dto.DescentRequestCap),
            DescentRequestCappedAtSeconds = dto.DescentRequestCappedAtSeconds,
            LastPilotTransmission = dto.LastPilotTransmission is not null
                ? AircraftLastPilotTransmission.FromSnapshot(dto.LastPilotTransmission)
                : null,
            PendingRepeat = dto.PendingRepeat,
            PendingRepeatCallsignOnly = dto.PendingRepeatCallsignOnly,
            Track = AircraftTrack.FromSnapshot(dto.Track),
            Stars = AircraftStarsState.FromSnapshot(dto.Stars),
            Approach = AircraftApproachState.FromSnapshot(dto.Approach),
            Procedure = AircraftProcedure.FromSnapshot(dto.Procedure),
            Pattern = AircraftPattern.FromSnapshot(dto.Pattern),
            Voice = AircraftVoice.FromSnapshot(dto.Voice),
            HoldAnnotation = AircraftHoldAnnotation.FromSnapshot(dto.HoldAnnotation),
            Eram = AircraftEramState.FromSnapshot(dto.Eram),
            Clearance = AircraftClearance.FromSnapshot(dto.Clearance),
            Ghost = AircraftGhostTrack.FromSnapshot(dto.Ghost),
            DataBlock = dto.DataBlock is not null ? AircraftDataBlock.FromSnapshot(dto.DataBlock) : new(),
            MilitaryRoute = dto.MilitaryRoute is not null ? AircraftMilitaryRoute.FromSnapshot(dto.MilitaryRoute) : new(),
            LiveTraffic = dto.LiveTraffic is not null ? AircraftLiveTraffic.FromSnapshot(dto.LiveTraffic) : null,
            Situation = dto.Situation is not null ? AircraftSituationState.FromSnapshot(dto.Situation) : new(),
            AssumedFromLiveTraffic = dto.AssumedFromLiveTraffic,
            Queue = CommandQueue.FromSnapshot(dto.Queue),
            Phases = dto.Phases is not null ? PhaseList.FromSnapshot(dto.Phases, groundLayout) : null,
            ActiveApproachScore = dto.ActiveApproachScore is not null ? ApproachScore.FromSnapshot(dto.ActiveApproachScore) : null,
            WindComponents = (dto.WindN, dto.WindE),
        };
        ControlTargets.RestoreFrom(dto.Targets, ac.Targets);

        // Re-link every restored HoldingShortPhase to the taxi route's own HoldShortPoint. Each side round-trips
        // independently, so without this the phase holds a detached copy: it loses TailOverRunwayNodeId (which CLRWY
        // gates on, so the command would be refused for the rest of the session) and its writes — clearing the
        // hold-short — would no longer reach the route the rest of the sim reads.
        if (ac.Phases is { } phases && ac.Ground.AssignedTaxiRoute is { } taxiRoute)
        {
            foreach (Phase phase in phases.Phases)
            {
                if (
                    phase is Phases.Ground.HoldingShortPhase holdingShort
                    && taxiRoute.GetHoldShortAt(holdingShort.HoldShort.NodeId) is { } routeHoldShort
                )
                {
                    holdingShort.RebindHoldShort(routeHoldShort);
                }
            }
        }

        // A snapshot taken before the roll clock existed carries RollElapsedSeconds = 0 even for an
        // aircraft already rolling at speed, which would re-spool it from idle thrust. Seed the clock
        // from the speed the roll is making, the same way a rolling takeoff seeds it at the line-up.
        if (ac.Phases?.CurrentPhase is Phases.Tower.TakeoffPhase takeoff)
        {
            takeoff.SeedRollClockIfUnset(ac, AircraftCategorization.Categorize(ac.AircraftType));
        }

        if (dto.PositionHistory is not null)
        {
            foreach (PositionDto p in dto.PositionHistory)
            {
                ac.PositionHistory.Add((p.Lat, p.Lon));
            }
        }

        if (dto.DeferredDispatches is not null)
        {
            foreach (DeferredDispatchDto dd in dto.DeferredDispatches)
            {
                var dispatch = DeferredDispatch.FromSnapshot(dd, ac.FlightPlan.Route, Commands.FixResolutionContext.From(ac.FlightPlan));
                if (dispatch is not null)
                {
                    ac.DeferredDispatches.Add(dispatch);
                }
            }
        }

        return ac;
    }

    public AircraftSnapshotDto ToSnapshot() =>
        new()
        {
            Callsign = Callsign,
            AircraftType = AircraftType,
            ScenarioId = ScenarioId,
            Cid = Cid,
            AirportId = AirportId,
            Note = Note,
            PendingDepartureStripReprint = PendingDepartureStripReprint ? true : null,
            Position = Position,
            TrueHeadingDeg = TrueHeading.Degrees,
            TrueTrackDeg = TrueTrack.Degrees,
            Declination = Declination,
            DeclinationCachePosition = DeclinationCachePosition,
            Altitude = Altitude,
            IndicatedAirspeed = IndicatedAirspeed,
            VerticalSpeed = VerticalSpeed,
            BankAngle = BankAngle,
            AppliedTurnRateDegPerSec = AppliedTurnRateDegPerSec,
            WindN = WindComponents.N,
            WindE = WindComponents.E,
            FlightPlan = FlightPlan.ToSnapshot(),
            Ground = Ground.ToSnapshot(),
            Transponder = Transponder.ToSnapshot(),
            IsOnGround = IsOnGround,
            HasBeenAirborne = HasBeenAirborne,
            HasMadeInitialContact = HasMadeInitialContact,
            AiInitialContactPositionIds = AiInitialContactPositionIds.Count == 0 ? null : [.. AiInitialContactPositionIds],
            AiSpokenToByPositionIds = AiSpokenToByPositionIds.Count == 0 ? null : [.. AiSpokenToByPositionIds],
            HasControllerAcknowledgedInitialContact = HasControllerAcknowledgedInitialContact,
            HasQueuedRecall = HasQueuedRecall,
            TunedPosition = TunedPosition?.ToSnapshot(),
            TunedByAiTransfer = TunedByAiTransfer,
            RunwayOperationCount = RunwayOperationCount,
            LastRunwayUse = LastRunwayUse?.ToSnapshot(),
            TowerPlan = TowerPlan?.ToSnapshot(),
            AirborneCheckInHeldWarned = AirborneCheckInHeldWarned,
            MonitoringUntilAddressed = MonitoringUntilAddressed?.ToSnapshot(),
            MonitorWithheldCallAtSeconds = MonitorWithheldCallAtSeconds,
            ClearedDestination = ClearedDestination,
            FiledCruiseAltitudeFt = FiledCruiseAltitudeFt,
            ClimbViaCruiseCapFt = ClimbViaCruiseCapFt,
            SpawnedAtSeconds = SpawnedAtSeconds,
            IsGeneratorArrival = IsGeneratorArrival,
            IsGeneratedOverflight = IsGeneratedOverflight,
            OverflightExitDistanceNm = OverflightExitDistanceNm,
            CompletedAtSeconds = CompletedAtSeconds,
            CompletionReasonValue = (int)CompletionReason,
            CompletionDetail = CompletionDetail,
            ClearedBravoIdent = ClearedBravoIdent,
            HasEnteredClearedBravo = HasEnteredClearedBravo,
            BravoExitSinceSeconds = BravoExitSinceSeconds,
            RemainOutsideBravoIdent = RemainOutsideBravo?.Ident,
            RemainOutsideBravoMinutes = RemainOutsideBravo?.Minutes,
            RemainOutsideBravoAskDueSeconds = RemainOutsideBravo?.AskDueSeconds,
            RemainOutsideBravoAskVoiced = RemainOutsideBravo?.AskVoiced ?? false,
            BravoCapAreaName = BravoCap?.AreaName,
            BravoCapVolumeId = BravoCap?.VolumeId,
            BravoCapFtMsl = BravoCap?.CapFtMsl,
            BravoCapPriorCeiling = BravoCap?.PriorCeiling,
            BravoCapPriorTargetAltitude = BravoCap?.PriorTargetAltitude,
            ControllerAltitudeCommandCount = ControllerAltitudeCommandCount,
            AirspaceUnableAdvisedCommand = AirspaceUnableAdvisedCommand,
            InPhaseHoldUnableArea = InPhaseHoldUnableArea,
            InPhaseHoldUnableSeenAtSeconds = InPhaseHoldUnableSeenAtSeconds,
            InPhaseHoldUnablePhase = InPhaseHoldUnablePhase,
            InPhaseWarnedArea = InPhaseWarnedArea,
            InPhaseOrbitAdvisoryOwed = InPhaseOrbitAdvisoryOwed,
            HasAnnouncedLinedUpReady = HasAnnouncedLinedUpReady,
            NoLandingClearanceWarningActive = NoLandingClearanceWarningActive,
            PendingPilotRequest = PendingPilotRequest?.ToSnapshot(),
            DescentClearedAtSeconds = DescentClearedAtSeconds,
            ExpectedApproachAdvisedAtSeconds = ExpectedApproachAdvisedAtSeconds,
            DescentRequestCap = (int)DescentRequestCap,
            DescentRequestCappedAtSeconds = DescentRequestCappedAtSeconds,
            LastPilotTransmission = LastPilotTransmission?.ToSnapshot(),
            PendingRepeat = PendingRepeat,
            PendingRepeatCallsignOnly = PendingRepeatCallsignOnly,
            Track = Track.ToSnapshot(),
            Stars = Stars.ToSnapshot(),
            Approach = Approach.ToSnapshot(),
            Procedure = Procedure.ToSnapshot(),
            Pattern = Pattern.ToSnapshot(),
            Voice = Voice.ToSnapshot(),
            HoldAnnotation = HoldAnnotation.ToSnapshot(),
            Eram = Eram.ToSnapshot(),
            Clearance = Clearance.ToSnapshot(),
            Ghost = Ghost.ToSnapshot(),
            DataBlock = DataBlock.ToSnapshot(),
            MilitaryRoute = MilitaryRoute.ToSnapshot(),
            LiveTraffic = LiveTraffic?.ToSnapshot(),
            Situation = Situation.ToSnapshot(),
            AssumedFromLiveTraffic = AssumedFromLiveTraffic,
            PositionHistory = PositionHistory.Count > 0 ? [.. PositionHistory.Select(p => new PositionDto { Lat = p.Lat, Lon = p.Lon })] : null,
            ActiveApproachScore = ActiveApproachScore?.ToSnapshot(),
            Targets = Targets.ToSnapshot(),
            Queue = Queue.ToSnapshot(),
            Phases = Phases?.ToSnapshot(),
            DeferredDispatches = DeferredDispatches.Count > 0 ? [.. DeferredDispatches.Select(d => d.ToSnapshot())] : null,
        };

    public HashSet<string> GetProgrammedFixes()
    {
        IReadOnlyList<string>? activeApproachFixNames = null;
        if (Phases?.ActiveApproach?.Procedure is { } activeProc)
        {
            activeApproachFixNames =
            [
                .. ApproachCommandHandler.GetApproachFixNames(activeProc),
                .. ApproachCommandHandler.GetMissedApproachFixNames(activeProc),
            ];
        }

        return ProgrammedFixResolver.Resolve(
            FlightPlan.Route,
            Approach.Expected,
            FlightPlan.Destination,
            FlightPlan.Departure,
            activeApproachFixNames,
            Procedure.ActiveStarId,
            Procedure.DestinationRunway
        );
    }
}

/// <summary>
/// One strip command on <see cref="AircraftState.PendingStripDispatches"/>: the command and whether it was a scripted
/// dispatch (<see cref="Commands.DispatchContext.IsScenarioScripted"/>): scenario scripting (a preset, a block a preset
/// created, or a preset's WAIT deferral) or an AI-controller dispatch (<see cref="Commands.DispatchOrigin.ControllerAi"/>).
/// </summary>
public sealed record PendingStripDispatch(ParsedCommand Command, bool IsScenarioScripted);

internal static partial class AircraftStateLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: snapshot holds a partial Class B cap record (area {Area}, volume {Volume}, cap {Cap}); no cap restored"
    )]
    internal static partial void SnapshotHoldsAPartialClassB(this ILogger logger, string callsign, string area, string? volume, int? cap);
}
