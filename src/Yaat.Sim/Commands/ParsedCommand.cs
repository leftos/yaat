using System.Globalization;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Commands;

public readonly struct ParseResult<T>
    where T : class
{
    public T? Value { get; }
    public string? Reason { get; }
    public bool IsSuccess => Value is not null;

    private ParseResult(T? value, string? reason)
    {
        Value = value;
        Reason = reason;
    }

    public static ParseResult<T> Ok(T value) => new(value, null);

    public static ParseResult<T> Fail(string reason) => new(null, reason);
}

public abstract record ParsedCommand
{
    /// <summary>
    /// The command's own text while it holds a flown-route alias (<c>DCT &amp;NAV2</c>) still to be picked, null otherwise. When its
    /// part runs, the text is parsed again with the fixes the alias then names; until then the command's fix has no real position.
    /// </summary>
    public string? AliasText { get; init; }

    /// <summary>
    /// The command's text with the fixes its aliases were picked to (<c>DCT SUNOL</c>), which a message about it names it by; null for
    /// a command typed with no flown-route alias, or with one still to be picked (<see cref="AliasText"/>).
    /// </summary>
    public string? PickedText { get; init; }
}

public record FlyHeadingCommand(MagneticHeading MagneticHeading) : ParsedCommand
{
    /// <summary>
    /// The 8-point compass cardinal the controller named (<c>FH E</c>, read back "proceeding eastbound"), uppercase,
    /// or null for the numeric form. <see cref="MagneticHeading"/> holds the heading that cardinal flies.
    /// </summary>
    public string? Cardinal { get; init; }
}

public record TurnLeftCommand(MagneticHeading MagneticHeading) : ParsedCommand;

public record TurnRightCommand(MagneticHeading MagneticHeading) : ParsedCommand;

public record LeftTurnCommand(int Degrees) : ParsedCommand;

public record RightTurnCommand(int Degrees) : ParsedCommand;

public record FlyPresentHeadingCommand : ParsedCommand;

public enum AltitudeAssignmentModifier
{
    None,
    AtOrAbove,
    AtOrBelow,
}

public record ClimbMaintainCommand(int Altitude, AltitudeAssignmentModifier Modifier) : ParsedCommand
{
    public ClimbMaintainCommand(int altitude)
        : this(altitude, AltitudeAssignmentModifier.None) { }
}

public record DescendMaintainCommand(int Altitude) : ParsedCommand;

/// <summary>
/// PA: maintain the present altitude, rounded to 100 ft toward the direction of travel when the command is given (a CM at
/// that altitude).
/// </summary>
public record MaintainPresentAltitudeCommand : ParsedCommand;

public enum SpeedModifier
{
    None,
    Floor,
    Ceiling,
}

/// <summary>
/// Maintain-speed assignment. <paramref name="Force"/> true (SPEEDF) overrides the
/// §5-7-1.b.4 "no speed inside 5nm final" rejection and persists past the auto-cancel
/// gate; unlike SPDN it converges via physics rather than teleporting IAS.
/// </summary>
public record SpeedCommand(int Speed, SpeedModifier Modifier = SpeedModifier.None, bool Force = false) : ParsedCommand;

public record ResumeNormalSpeedCommand : ParsedCommand;

public record ResumePublishedSpeedCommand : ParsedCommand;

public record ReduceToFinalApproachSpeedCommand : ParsedCommand;

public record DeleteSpeedRestrictionsCommand : ParsedCommand;

/// <summary>
/// Expedite the vertical rate. With <paramref name="Altitude"/> set, also assigns that
/// altitude — "expedite descent to 1,400" is one command, not a rate tweak layered on an
/// existing clearance. Without it, expedites whatever climb or descent is already running
/// (or the taxi / runway exit, when the aircraft is on the ground).
/// </summary>
public record ExpediteCommand(int? Altitude = null) : ParsedCommand;

public record NormalRateCommand : ParsedCommand;

public record MachCommand(double MachNumber) : ParsedCommand;

/// <summary>
/// "Maintain maximum forward speed" (7110.65 5-7-2): the fastest the type may fly where it is, Vmo below its IAS/Mach
/// crossover and Mmo above it, held until another speed is assigned.
/// </summary>
public record SpeedMaxCommand : ParsedCommand;

public record ForceHeadingCommand(MagneticHeading MagneticHeading) : ParsedCommand;

public record ForceAltitudeCommand(int Altitude) : ParsedCommand;

public record ForceSpeedCommand(int Speed) : ParsedCommand;

/// <summary><c>SPDN RFAS</c>: sets the type's final approach speed instantly, as <see cref="ForceSpeedCommand"/> does a number.</summary>
public record ForceFinalApproachSpeedCommand : ParsedCommand;

public record WarpCommand(string PositionLabel, double Latitude, double Longitude, MagneticHeading? MagneticHeading, int? Altitude, int? Speed)
    : ParsedCommand;

public record WarpGroundCommand(string Taxiway1, string Taxiway2, int? NodeId = null, string? ParkingName = null, string? SpotName = null)
    : ParsedCommand;

public record SquawkCommand(uint Code) : ParsedCommand;

public record SquawkResetCommand : ParsedCommand;

public record SquawkVfrCommand : ParsedCommand;

public record SquawkNormalCommand : ParsedCommand;

public record SquawkStandbyCommand : ParsedCommand;

public record IdentCommand : ParsedCommand;

public record RandomSquawkCommand : ParsedCommand;

public record SquawkAllCommand : ParsedCommand;

public record SquawkNormalAllCommand : ParsedCommand;

public record SquawkStandbyAllCommand : ParsedCommand;

/// <summary>A direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the filed
/// route's remainder the parser appends follows them.</summary>
public record DirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

/// <summary>A forced direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the filed
/// route's remainder the parser appends follows them.</summary>
public record ForceDirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

/// <summary>An append direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the filed
/// route's remainder the parser appends follows them.</summary>
public record AppendDirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

/// <summary>A forced append direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the
/// filed route's remainder the parser appends follows them.</summary>
public record AppendForceDirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

/// <summary>A left turn direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the filed
/// route's remainder the parser appends follows them.</summary>
public record TurnLeftDirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

/// <summary>A right turn direct to the typed fixes. <see cref="TypedFixCount"/> is how many of <see cref="Fixes"/> the controller typed; the filed
/// route's remainder the parser appends follows them.</summary>
public record TurnRightDirectToCommand(List<ResolvedFix> Fixes, List<string> SkippedFixes, int TypedFixCount) : ParsedCommand;

public record ExpectApproachCommand(string ApproachId, string? AirportCode) : ParsedCommand;

public record ResolvedFix(string Name, double Lat, double Lon);

public record SayCommand(string Text) : ParsedCommand;

/// <summary>
/// What a <see cref="ReportCommand"/> arms (or, for <see cref="Cancel"/>, undoes). The four pattern
/// legs and <see cref="Midfield"/> (midfield downwind) re-arm every circuit; <see cref="MileFinal"/>,
/// <see cref="AtFix"/>, <see cref="ReachingAltitude"/> and <see cref="LeavingAltitude"/> are one-shot.
/// </summary>
public enum ReportTrigger
{
    Crosswind,
    Downwind,
    Base,
    Final,
    Midfield,
    MileFinal,
    AtFix,
    Cancel,

    /// <summary><c>REPORT REACHING {altitude}</c>: the pilot calls when the climb or descent reaches the altitude.</summary>
    ReachingAltitude,

    /// <summary><c>REPORT LEAVING {altitude}</c>: the pilot calls once the climb or descent has left the altitude.</summary>
    LeavingAltitude,
}

/// <summary>
/// Controller <c>REPORT</c> command: arms a deferred pilot position report (or cancels one). The fix
/// for <see cref="ReportTrigger.AtFix"/> is resolved to coordinates at dispatch time. For
/// <see cref="ReportTrigger.Cancel"/>, <see cref="CancelTarget"/> names the single report to stop —
/// a pattern leg, <see cref="ReportTrigger.MileFinal"/> (with <see cref="DistanceNm"/>), or
/// <see cref="ReportTrigger.AtFix"/> (with <see cref="FixName"/>) — or is null to cancel all
/// standing reports. <see cref="AltitudeFt"/> is the MSL altitude of <see cref="ReportTrigger.ReachingAltitude"/> and
/// <see cref="ReportTrigger.LeavingAltitude"/>.
/// </summary>
public record ReportCommand(
    ReportTrigger Trigger,
    int? DistanceNm = null,
    string? FixName = null,
    ReportTrigger? CancelTarget = null,
    int? AltitudeFt = null
) : ParsedCommand;

public record SaySpeedCommand : ParsedCommand;

public record SayMachCommand : ParsedCommand;

public record SayExpectedApproachCommand : ParsedCommand;

public record SayAltitudeCommand : ParsedCommand;

public record SayHeadingCommand : ParsedCommand;

public record SayPositionCommand : ParsedCommand;

public record UnsupportedCommand(string RawText) : ParsedCommand;

// Departure instruction hierarchy for CTO commands
public abstract record DepartureInstruction
{
    public abstract DepartureInstructionDto ToSnapshot();

    /// <summary>The runway whose obstacle departure (ODP or VCOA) this instruction flies, or null for any other departure.</summary>
    internal virtual string? ObstacleDepartureRunway => null;

    public static DepartureInstruction FromSnapshot(DepartureInstructionDto dto) =>
        dto switch
        {
            RunwayHeadingDepartureDto rh => new RunwayHeadingDeparture { StraightOut = rh.StraightOut },
            RelativeTurnDepartureDto rt => new RelativeTurnDeparture(rt.Degrees, (TurnDirection)rt.Direction),
            FlyHeadingDepartureDto fh => new FlyHeadingDeparture(
                new MagneticHeading(fh.MagneticHeadingDeg),
                fh.Direction.HasValue ? (TurnDirection)fh.Direction.Value : null
            ),
            OnCourseDepartureDto => new OnCourseDeparture(),
            DirectFixDepartureDto df => new DirectFixDeparture(
                df.FixName,
                df.Lat,
                df.Lon,
                df.Direction.HasValue ? (TurnDirection)df.Direction.Value : null
            ),
            PresentPositionHoverDepartureDto h => new PresentPositionHoverDeparture(h.HoverAltitudeAglFt),
            PatternExitDepartureDto pe => new PatternExitDeparture((PatternEntryLeg)pe.ExitLeg, (PatternDirection)pe.Direction),
            ClosedTrafficDepartureDto ct => new ClosedTrafficDeparture((PatternDirection)ct.Direction, ct.RunwayId, ct.PatternAltitude)
            {
                PatternAltitudeText = ct.PatternAltitudeText,
            },
            OdpDepartureDto odp => new OdpDeparture(
                odp.Runway,
                odp.InitialHeadingDeg.HasValue ? new MagneticHeading(odp.InitialHeadingDeg.Value) : null,
                OdpTurnRules.FromLetter(odp.Turn)
            ),
            VcoaDepartureDto vcoa => new VcoaDeparture(vcoa.Runway, OdpTurnRules.FromLetter(vcoa.Turn)),
            DefaultDepartureDto => new DefaultDeparture(),
            _ => new DefaultDeparture(),
        };
}

/// <summary>VFR: fly runway heading. IFR: navigate to first route fix.</summary>
public record DefaultDeparture : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() => new DefaultDepartureDto();
}

/// <summary>Fly runway heading on departure (explicit instruction).</summary>
public record RunwayHeadingDeparture : DepartureInstruction
{
    /// <summary>
    /// The <c>MSO</c> modifier, which reads back "straight-out departure"; <c>MRH</c> and <c>RH</c> say "fly runway heading".
    /// </summary>
    public bool StraightOut { get; init; }

    public override DepartureInstructionDto ToSnapshot() => new RunwayHeadingDepartureDto { StraightOut = StraightOut };
}

/// <summary>Turn a relative number of degrees after takeoff (e.g., crosswind = 90°).</summary>
public record RelativeTurnDeparture(int Degrees, TurnDirection Direction) : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() => new RelativeTurnDepartureDto { Degrees = Degrees, Direction = (int)Direction };
}

/// <summary>Fly a specific heading after takeoff, with optional turn direction.</summary>
public record FlyHeadingDeparture(MagneticHeading MagneticHeading, TurnDirection? Direction) : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() =>
        new FlyHeadingDepartureDto { MagneticHeadingDeg = MagneticHeading.Degrees, Direction = Direction.HasValue ? (int)Direction.Value : null };
}

/// <summary>On course: fly direct to destination airport.</summary>
public record OnCourseDeparture : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() => new OnCourseDepartureDto();
}

/// <summary>
/// Present-position hover (helicopter): vertical liftoff, then hold position at
/// <see cref="HoverAltitudeAglFt"/> ft AGL with zero forward speed, awaiting the next
/// instruction. No lateral departure. Produced by bare CTOPP and CTOPP +AGL.
/// </summary>
public record PresentPositionHoverDeparture(int HoverAltitudeAglFt = PresentPositionHoverDeparture.DefaultAltitudeAglFt) : DepartureInstruction
{
    /// <summary>
    /// Default hover-hold altitude (ft AGL) for a bare CTOPP. 25 ft keeps the helicopter in
    /// an in-ground-effect hover — the ceiling a pilot may hold at without requesting a higher
    /// altitude from ATC (AIM 4-3-17.b.2). Use the +AGL form for anything higher.
    /// </summary>
    public const int DefaultAltitudeAglFt = 25;

    public override DepartureInstructionDto ToSnapshot() => new PresentPositionHoverDepartureDto { HoverAltitudeAglFt = HoverAltitudeAglFt };
}

/// <summary>Direct to a named fix after takeoff, with optional turn direction preference.</summary>
public record DirectFixDeparture(string FixName, double Lat, double Lon, TurnDirection? Direction) : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() =>
        new DirectFixDepartureDto
        {
            FixName = FixName,
            Lat = Lat,
            Lon = Lon,
            Direction = Direction.HasValue ? (int)Direction.Value : null,
        };
}

/// <summary>Closed traffic: re-enter the pattern after takeoff.</summary>
/// <param name="Direction">Left or right traffic pattern.</param>
/// <param name="RunwayId">Optional runway for the pattern (cross-runway ops). When null, uses the takeoff runway.</param>
/// <param name="PatternAltitude">Optional pattern altitude override (feet MSL).</param>
public record ClosedTrafficDeparture(PatternDirection Direction, string? RunwayId, int? PatternAltitude) : DepartureInstruction
{
    /// <summary>
    /// The pattern-altitude token exactly as typed, so canonical text renders what the controller
    /// wrote. An AGL altitude (<c>KOAK+005</c> = 509 ft at OAK, below the 1,000 ft the numeric
    /// shorthand can express) has no numeric form that reads back as the same number, so re-rendering
    /// it from the resolved feet would change the clearance on replay.
    /// </summary>
    public string? PatternAltitudeText { get; init; }

    public override DepartureInstructionDto ToSnapshot() =>
        new ClosedTrafficDepartureDto
        {
            Direction = (int)Direction,
            RunwayId = RunwayId,
            PatternAltitude = PatternAltitude,
            PatternAltitudeText = PatternAltitudeText,
        };
}

/// <summary>
/// Pattern exit departure: fly the traffic pattern up to and including <see cref="ExitLeg"/>,
/// then roll out on that leg's heading and depart the area. A crosswind exit (MRC/MLC) flies
/// upwind then turns crosswind; a downwind exit (MRD/MLD) flies upwind, crosswind, then downwind.
/// Unlike <see cref="ClosedTrafficDeparture"/> the circuit has no base/final/landing tail — the
/// aircraft leaves on the exit-leg heading rather than re-entering to land.
/// </summary>
/// <param name="ExitLeg">The leg the aircraft exits on (Crosswind or Downwind).</param>
/// <param name="Direction">Left or right traffic pattern.</param>
public record PatternExitDeparture(PatternEntryLeg ExitLeg, PatternDirection Direction) : DepartureInstruction
{
    public override DepartureInstructionDto ToSnapshot() => new PatternExitDepartureDto { ExitLeg = (int)ExitLeg, Direction = (int)Direction };
}

/// <summary>
/// Fly the runway's textual obstacle departure procedure (<c>CTO ODP30</c>). A procedure that climbs on an assigned
/// heading takes it as <see cref="InitialHeading"/> (<c>CTO ODP15 120</c>); every other procedure takes none.
/// </summary>
/// <param name="Runway">The runway whose obstacle departure is flown, normalised as <see cref="Arguments.RunwayArgument.TryParse"/> gives it.</param>
/// <param name="InitialHeading">The controller's initial heading for a procedure that assigns one; null otherwise.</param>
/// <param name="Turn">The controller's turn direction (<c>TL</c>/<c>TR</c>) for the first turn the procedure leaves open; null for none.</param>
public record OdpDeparture(string Runway, MagneticHeading? InitialHeading, TurnDirection? Turn = null) : DepartureInstruction
{
    internal override string? ObstacleDepartureRunway => Runway;

    public override DepartureInstructionDto ToSnapshot() =>
        new OdpDepartureDto
        {
            Runway = Runway,
            InitialHeadingDeg = InitialHeading?.Degrees,
            Turn = OdpTurnRules.ToLetter(Turn),
        };
}

/// <summary>Climb in visual conditions over the airport: the runway's visual climb over airport (<c>CTO VCOA30</c>).</summary>
/// <param name="Runway">The runway whose VCOA is flown, normalised as <see cref="Arguments.RunwayArgument.TryParse"/> gives it.</param>
/// <param name="Turn">The controller's turn direction (<c>TL</c>/<c>TR</c>) for the climb over the airport; null for none.</param>
public record VcoaDeparture(string Runway, TurnDirection? Turn = null) : DepartureInstruction
{
    internal override string? ObstacleDepartureRunway => Runway;

    public override DepartureInstructionDto ToSnapshot() => new VcoaDepartureDto { Runway = Runway, Turn = OdpTurnRules.ToLetter(Turn) };
}

// Tower commands

/// <summary>
/// LUAW. <see cref="WithoutDelay"/> is set by the IMM/WD/ND modifier
/// ("line up and wait, without delay", 7110.65 §3-7-2.j) and tells the pilot
/// to taxi briskly onto the runway; the aircraft still stops and holds at the centerline.
/// </summary>
public record LineUpAndWaitCommand : ParsedCommand
{
    public bool WithoutDelay { get; init; }

    /// <summary>
    /// The runway the clearance names (<c>LUAW 28L</c>, 7110.65 3-9-4), normalised, or null when it names none and the aircraft's
    /// assigned runway is meant.
    /// </summary>
    public string? Runway { get; init; }
}

/// <summary>
/// CTO with departure instruction and optional altitude override.
/// </summary>
public record ClearedForTakeoffCommand(DepartureInstruction Departure, int? AssignedAltitude = null) : ParsedCommand
{
    public bool CautionWakeTurbulence { get; init; }

    /// <summary>
    /// Set by the IMM/WD/ND modifier — "cleared for immediate takeoff" (AIM §4-4-13,
    /// 7110.65 §3-9-9). Drives a brisk lineup taxi and the rolling (no centerline stop)
    /// takeoff for eligible aircraft.
    /// </summary>
    public bool Immediate { get; init; }

    /// <summary>
    /// The runway the clearance names (<c>CTO 28L</c>, 7110.65 3-9-10.d), normalised, or null when it names none and the
    /// aircraft's assigned runway is meant.
    /// </summary>
    public string? Runway { get; init; }
}

public record CancelTakeoffClearanceCommand : ParsedCommand;

/// <summary>
/// A go-around. <paramref name="RunwayHeading"/> records an explicit "fly runway heading" (<c>GA RH</c>): a controller
/// heading instruction even though no magnetic heading is carried, so the go-around is not a bare one.
/// </summary>
public record GoAroundCommand(MagneticHeading? AssignedMagneticHeading, int? TargetAltitude, PatternDirection? TrafficPattern, bool RunwayHeading)
    : ParsedCommand;

public record ClearedToLandCommand(bool NoDelete = false) : ParsedCommand
{
    public bool CautionWakeTurbulence { get; init; }

    /// <summary>
    /// Optional landing runway. Lets a controller clear an aircraft that has no
    /// assigned runway yet — e.g. one still following traffic — to land on a named
    /// runway (<c>CLAND 28R</c>). Null = use the aircraft's already-assigned runway
    /// (or, while following, inherit the lead's runway when it joins the pattern).
    /// </summary>
    public string? RunwayId { get; init; }
}

public record LandAndHoldShortCommand(string CrossingRunwayId) : ParsedCommand;

public record CancelLandingClearanceCommand : ParsedCommand;

/// <summary>
/// CLANDF — instructor/RPO forced landing. Grants landing clearance and forces a touchdown,
/// suppressing every automatic go-around and disregarding the stabilized-approach / too-high
/// energy limits. RPO-only (rejected in solo training unless the scenario's SoloRpoCommandsAllowed
/// development flag is set). Canceled by GA, CTOC, or touchdown.
/// </summary>
public record ForceLandingCommand : ParsedCommand;

// Pattern commands. An entry's AtOrAboveFt is the controller's "at or above" altitude (ft MSL) for its circuit
// (PhaseList.PatternAltitudeFloorFt).
/// <summary>
/// ELD: enter a left downwind; <paramref name="DownwindWidthNm"/> sets the downwind's offset from the centreline for this circuit
/// only.
/// </summary>
public record EnterLeftDownwindCommand(string? RunwayId = null, double? DownwindWidthNm = null, double? AtOrAboveFt = null) : ParsedCommand;

/// <summary>
/// ERD: enter a right downwind; <paramref name="DownwindWidthNm"/> sets the downwind's offset from the centreline for this circuit
/// only.
/// </summary>
public record EnterRightDownwindCommand(string? RunwayId = null, double? DownwindWidthNm = null, double? AtOrAboveFt = null) : ParsedCommand;

public record EnterLeftCrosswindCommand(string? RunwayId = null, double? AtOrAboveFt = null) : ParsedCommand;

public record EnterRightCrosswindCommand(string? RunwayId = null, double? AtOrAboveFt = null) : ParsedCommand;

public record EnterLeftBaseCommand(string? RunwayId = null, double? FinalDistanceNm = null, double? AtOrAboveFt = null) : ParsedCommand;

public record EnterRightBaseCommand(string? RunwayId = null, double? FinalDistanceNm = null, double? AtOrAboveFt = null) : ParsedCommand;

public record EnterFinalCommand(string? RunwayId = null, double? AtOrAboveFt = null) : ParsedCommand;

public record MakeLeftTrafficCommand(string? RunwayId, int? Altitude) : ParsedCommand
{
    /// <summary>
    /// The altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? AltitudeText { get; init; }
}

public record MakeRightTrafficCommand(string? RunwayId, int? Altitude) : ParsedCommand
{
    /// <summary>
    /// The altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? AltitudeText { get; init; }
}

public record TurnCrosswindCommand : ParsedCommand;

public record TurnDownwindCommand : ParsedCommand;

public record TurnBaseCommand : ParsedCommand;

public record ExtendPatternCommand(PatternEntryLeg? Leg = null) : ParsedCommand;

public record MakeShortApproachCommand : ParsedCommand;

public record MakeLeft360Command : ParsedCommand;

public record MakeRight360Command : ParsedCommand;

public record MakeLeft270Command : ParsedCommand;

public record MakeRight270Command : ParsedCommand;

public record PatternSizeCommand(double SizeNm) : ParsedCommand;

public record MakeNormalApproachCommand : ParsedCommand;

public record Cancel270Command : ParsedCommand;

/// <summary>CNCLALT: cancel the "at or above" altitude of a pattern entry or CVA (PhaseList.PatternAltitudeFloorFt).</summary>
public record CancelAltitudeRestrictionCommand : ParsedCommand;

public record MakeLeftSTurnsCommand(int Count = 2) : ParsedCommand;

public record MakeRightSTurnsCommand(int Count = 2) : ParsedCommand;

/// <summary>
/// OFL / OFFSETL: aircraft on upwind/crosswind/downwind doglegs ~30° left of
/// current pattern heading, acquires a parallel track offset
/// <see cref="OffsetNm"/> NM to the left of the original ground track, then
/// resumes the leg heading. Null offset uses the default 0.5 NM.
/// </summary>
public record OffsetLeftPatternCommand(double? OffsetNm = null) : ParsedCommand;

/// <summary>
/// OFR / OFFSETR: aircraft on upwind/crosswind/downwind doglegs ~30° right of
/// current pattern heading, acquires a parallel track offset
/// <see cref="OffsetNm"/> NM to the right of the original ground track, then
/// resumes the leg heading. Null offset uses the default 0.5 NM.
/// </summary>
public record OffsetRightPatternCommand(double? OffsetNm = null) : ParsedCommand;

public record Plan270Command : ParsedCommand;

public record CircleAirportCommand : ParsedCommand;

// Option approach / special ops commands.
//
// Each carries the same pattern modifier CTO does: MLT/MRT with an optional pattern runway and pattern
// altitude. The clearance is flown on the runway the aircraft is already established on; only TG names that
// runway (RunwayId), and a different one is refused, since a new runway needs its own clearance (the RPO
// changes runway with MLT/MRT first). SG, LA and COPT carry no landing runway. The modifier says which
// pattern the aircraft climbs out into, so `COPT MLT 28L` on the 28R final means "the option on 28R, then
// left traffic for 28L". PatternRunwayId is null unless the modifier named one; a null TrafficPattern means
// no modifier was given at all.

/// <summary>
/// <c>TG [landingRwy] [MLT|MRT [patternRwy] [alt]]</c>. <see cref="RunwayId"/> must name the runway the
/// aircraft is established on; a different one is refused.
/// </summary>
public record TouchAndGoCommand(string? RunwayId, PatternDirection? TrafficPattern, string? PatternRunwayId, int? PatternAltitude) : ParsedCommand
{
    /// <summary>
    /// The pattern-altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? PatternAltitudeText { get; init; }
}

/// <summary><c>SG [MLT|MRT [patternRwy] [alt]]</c>.</summary>
public record StopAndGoCommand(PatternDirection? TrafficPattern, string? PatternRunwayId, int? PatternAltitude) : ParsedCommand
{
    /// <summary>
    /// The pattern-altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? PatternAltitudeText { get; init; }
}

/// <summary><c>LA [alt] [MLT|MRT [patternRwy] [alt]]</c>.</summary>
public record LowApproachCommand(PatternDirection? TrafficPattern, string? PatternRunwayId, int? PatternAltitude) : ParsedCommand
{
    /// <summary>
    /// The pattern-altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? PatternAltitudeText { get; init; }

    /// <summary>
    /// The altitude (feet MSL) the low approach is restricted to at or above (<c>LA 6</c>, 7110.65 3-10-10), or null for an
    /// unrestricted low approach. Separate from <see cref="PatternAltitude"/>, which belongs to the trailing pattern modifier.
    /// </summary>
    public int? AtOrAboveAltitude { get; init; }

    /// <summary>The restriction token as typed, rendered verbatim in canonical text, like <see cref="PatternAltitudeText"/>.</summary>
    public string? AtOrAboveAltitudeText { get; init; }
}

/// <summary><c>COPT [MLT|MRT [patternRwy] [alt]]</c>.</summary>
public record ClearedForOptionCommand(PatternDirection? TrafficPattern, string? PatternRunwayId, int? PatternAltitude) : ParsedCommand
{
    /// <summary>
    /// The pattern-altitude token as typed, rendered verbatim in canonical text
    /// (see <see cref="ClosedTrafficDeparture.PatternAltitudeText"/>).
    /// </summary>
    public string? PatternAltitudeText { get; init; }
}

// Hold commands

/// <summary>HPPL / HPPR: 360-degree orbits at present position.</summary>
public record HoldPresentPosition360Command(TurnDirection Direction) : ParsedCommand;

/// <summary>HPP: helicopter hover at present position.</summary>
public record HoldPresentPositionHoverCommand : ParsedCommand;

/// <summary>HFIXL / HFIXR: fly to fix, then orbit with 360-degree turns.</summary>
public record HoldAtFixOrbitCommand(string FixName, double Lat, double Lon, TurnDirection Direction) : ParsedCommand;

/// <summary>HFIX: helicopter fly to fix and hover.</summary>
public record HoldAtFixHoverCommand(string FixName, double Lat, double Lon) : ParsedCommand;

// Helicopter commands

/// <summary>What an <c>ATXI</c> destination token's marker names, the same markers a <c>TAXI</c> destination takes.</summary>
public enum AirTaxiTargetKind
{
    /// <summary>A bare token: a runway (<c>28L</c>, or <c>28L@J</c> for the bar on J).</summary>
    Runway,

    /// <summary>The <c>@</c> marker: a helipad or a parking position.</summary>
    Stand,

    /// <summary>The <c>$</c> marker: a taxi spot.</summary>
    Spot,
}

/// <summary>
/// ATXI: helicopter air taxi. <paramref name="Destination"/> is the name without its marker (<c>28L@J</c>,
/// <c>FDX1</c>, <c>7A</c>); <see cref="TargetKind"/> carries the marker. A command built from a destination alone
/// is the bare form, which is a runway — exactly what the bare command text means.
/// </summary>
public record AirTaxiCommand(string? Destination) : ParsedCommand
{
    public AirTaxiTargetKind TargetKind { get; init; } = AirTaxiTargetKind.Runway;

    /// <summary>The destination as command text, marker included: <c>28L@J</c>, <c>@FDX1</c>, <c>$7A</c>.</summary>
    public string? DestinationToken =>
        Destination is null
            ? null
            : TargetKind switch
            {
                AirTaxiTargetKind.Stand => "@" + Destination,
                AirTaxiTargetKind.Spot => "$" + Destination,
                _ => Destination,
            };
}

public record LandCommand(string SpotName, bool NoDelete = false, bool IsTaxiway = false) : ParsedCommand
{
    /// <summary>The <c>$NAME</c> form: <see cref="SpotName"/> is a taxi spot only, never a helipad or parking position of that name.</summary>
    public bool IsTaxiSpot { get; init; }
}

/// <summary>CTOPP: cleared for takeoff from the present position (helicopter), to a hover or with a departure instruction.</summary>
public record ClearedTakeoffPresentCommand(DepartureInstruction Departure, int? AssignedAltitude = null) : ParsedCommand
{
    /// <summary>
    /// The fixes flown after a <see cref="DirectFixDeparture"/>'s own, in order, when the direct given beside the clearance
    /// has several: the others typed (<c>CTOPP, DCT SUNOL ALTAM</c>), then the filed route's remainder; empty otherwise.
    /// </summary>
    public IReadOnlyList<ResolvedFix> OnwardFixes { get; init; } = [];

    /// <summary>How many of <see cref="OnwardFixes"/> the controller typed, the ones text and readback name.</summary>
    public int TypedOnwardCount { get; init; }

    /// <summary>Whether the direct's typed fixes must be programmed: a DCT, TLDCT or TRDCT given beside the clearance, not a DCTF.</summary>
    public bool ChecksProgrammedFixes { get; init; }

    /// <summary>The typed <see cref="OnwardFixes"/>.</summary>
    internal IEnumerable<ResolvedFix> TypedOnwardFixes => OnwardFixes.Take(TypedOnwardCount);

    /// <summary><see cref="TypedOnwardFixes"/> as they follow the departure's fix in text (" ALTAM"); empty without any.</summary>
    internal string OnwardFixesText => string.Concat(TypedOnwardFixes.Select(fix => $" {fix.Name}"));
}

// Ground commands

/// <summary>
/// PUSH: a pushback off the stand, to at most one destination — a stand, helipad, ramp spot or graph node
/// (<see cref="Destination"/>) or a taxiway (<see cref="Taxiway"/>) — with an optional facing: a magnetic heading or a
/// taxiway to face toward.
/// </summary>
/// <param name="MagneticHeading">The facing to end on, magnetic, or null.</param>
/// <param name="Taxiway">The taxiway to push onto, or null.</param>
/// <param name="FacingTaxiway">The taxiway to end facing toward, or null.</param>
/// <param name="Destination">The stand, spot or node to push to, or null.</param>
/// <param name="Forced">
/// <c>PUSHF</c>: the tow ignores the taxiway, alley-clearance, overswing and parked-neighbour rules (never the runway,
/// holding-position, outright and start-overlap refusals), and the conflict detector does not stop it for parked aircraft.
/// </param>
public record PushbackCommand(MagneticHeading? MagneticHeading, string? Taxiway, string? FacingTaxiway, PushDestination? Destination, bool Forced)
    : ParsedCommand
{
    /// <summary>
    /// The controller named the facing by the tail (<c>TAIL W</c>, <c>&lt;W</c>): <see cref="MagneticHeading"/> is then the
    /// reciprocal of the cardinal typed, and the readback and canonical text word the cardinal typed. False for a
    /// <c>FACE</c> facing and for a push with no heading.
    /// </summary>
    public bool IsTail { get; init; }
}

/// <summary>
/// Where a <c>PUSH</c> ends, or one point a <c>PUSHM</c> passes, exactly one of: a stand or helipad (<c>@A10</c>), a
/// ramp spot (<c>$7A</c>), a ground-graph node (<c>#1926</c>) or a marked point anywhere on the ramp
/// (<c>~37.615230/-122.386040/270</c>), with the tug motion forced on the leg that ends there when the target carries a
/// <c>/PUSH</c> or <c>/PULL</c> suffix.
/// </summary>
public sealed record PushDestination
{
    private PushDestination() { }

    /// <summary>The stand or helipad, upper-cased, or null.</summary>
    public string? Parking { get; private init; }

    /// <summary>The ramp spot, upper-cased, or null.</summary>
    public string? Spot { get; private init; }

    /// <summary>The ground-graph node id, or null.</summary>
    public int? NodeId { get; private init; }

    /// <summary>The marked point, or null.</summary>
    public PushFreePose? FreePose { get; private init; }

    /// <summary>
    /// The tug motion the leg ending here must use (<c>/PUSH</c> tail-first, <c>/PULL</c> nose-first), or null to let the
    /// planner choose.
    /// </summary>
    public PushbackLegKind? ForcedKind { get; private init; }

    /// <summary>A stand or helipad destination.</summary>
    /// <param name="name">The stand's name, upper-cased.</param>
    /// <param name="forcedKind">The tug motion the leg must use, or null.</param>
    /// <returns>The destination.</returns>
    public static PushDestination AtParking(string name, PushbackLegKind? forcedKind) => new() { Parking = name, ForcedKind = forcedKind };

    /// <summary>A ramp spot destination.</summary>
    /// <param name="name">The spot's name, upper-cased.</param>
    /// <param name="forcedKind">The tug motion the leg must use, or null.</param>
    /// <returns>The destination.</returns>
    public static PushDestination AtSpot(string name, PushbackLegKind? forcedKind) => new() { Spot = name, ForcedKind = forcedKind };

    /// <summary>A ground-graph node destination.</summary>
    /// <param name="nodeId">The node id.</param>
    /// <param name="forcedKind">The tug motion the leg must use, or null.</param>
    /// <returns>The destination.</returns>
    public static PushDestination AtNode(int nodeId, PushbackLegKind? forcedKind) => new() { NodeId = nodeId, ForcedKind = forcedKind };

    /// <summary>A marked point on the ramp.</summary>
    /// <param name="pose">The point, with its facing when it has one.</param>
    /// <param name="forcedKind">The tug motion the leg must use, or null.</param>
    /// <returns>The destination.</returns>
    public static PushDestination AtFreePose(PushFreePose pose, PushbackLegKind? forcedKind) => new() { FreePose = pose, ForcedKind = forcedKind };

    /// <summary>
    /// The target as the grammar writes it, without the suffix: <c>@F8</c>, <c>$7A</c>, <c>#1926</c>,
    /// <c>~37.615230/-122.386040/270</c>. The sigil is what separates spot <c>$7</c> from gate <c>@7</c>.
    /// </summary>
    public string Token =>
        this switch
        {
            { Parking: { } parking } => $"@{parking}",
            { Spot: { } spot } => $"${spot}",
            { NodeId: { } nodeId } => $"#{nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            { FreePose: { } pose } => pose.Token,
            _ => throw new InvalidOperationException("A push destination names a stand, a spot, a node or a marked point"),
        };

    /// <summary>The target in canonical text, suffix included: <c>$7A/PULL</c>, <c>@F8</c>.</summary>
    public string CanonicalToken =>
        ForcedKind switch
        {
            PushbackLegKind.Push => $"{Token}/PUSH",
            PushbackLegKind.Pull => $"{Token}/PULL",
            _ => Token,
        };
}

/// <summary>
/// A marked point: a free position on the ramp, with the magnetic facing to end on when the controller gave one. The
/// parser rounds the position to the six decimals the canonical text carries, so a command and its canonical text are
/// the same command.
/// </summary>
/// <param name="Latitude">Decimal degrees, six decimals.</param>
/// <param name="Longitude">Decimal degrees, six decimals.</param>
/// <param name="Facing">The facing to end on, magnetic, or null.</param>
public sealed record PushFreePose(double Latitude, double Longitude, MagneticHeading? Facing)
{
    /// <summary>The point as the grammar writes it: <c>~37.615230/-122.386040</c>, with <c>/270</c> when it has a facing.</summary>
    public string Token
    {
        get
        {
            System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
            string position = $"~{Latitude.ToString("F6", invariant)}/{Longitude.ToString("F6", invariant)}";
            return Facing is { } facing ? $"{position}/{facing.ToDisplayString()}" : position;
        }
    }
}

/// <summary>
/// PUSHP: a push onto a taxiway, past a crossing taxiway or a named point on it, ending on a cardinal facing. Exactly one
/// of <see cref="PastTaxiway"/> and <see cref="PastPoint"/> is set.
/// </summary>
/// <param name="Taxiway">The taxiway to push onto, upper-cased.</param>
/// <param name="PastTaxiway">The taxiway to push past, upper-cased, or null when the point is a spot, gate or node.</param>
/// <param name="PastPoint">The spot, gate or node to push past, never a marked point and never with a leg kind; or null.</param>
/// <param name="Facing">The facing to end on, magnetic: the reciprocal of the cardinal typed when <see cref="IsTail"/>.</param>
/// <param name="IsTail">The controller named the facing by the tail (<c>TAIL S</c>, <c>&lt;S</c>).</param>
public record PushbackPastCommand(string Taxiway, string? PastTaxiway, PushDestination? PastPoint, MagneticHeading Facing, bool IsTail)
    : ParsedCommand
{
    /// <summary>The point pushed past as the grammar writes it: <c>G</c>, <c>$24</c>, <c>@B14</c>, <c>#1926</c>.</summary>
    public string PastToken =>
        PastTaxiway ?? PastPoint?.Token ?? throw new InvalidOperationException("A PUSHP names a taxiway or a point to push past");
}

/// <summary>
/// PUSHM: a tug move through two or more ramp points, with an optional final rest facing.
/// <para><see cref="Legs"/> keeps each target with the kind of place it names — a spot, a stand, a node or a marked
/// point — so spot <c>$7</c> is never resolved as gate <c>@7</c>, and with the tug motion its leg is forced to.</para>
/// </summary>
/// <param name="Legs">The points to reach, in order. Two or more.</param>
/// <param name="FinalFacing">The facing to leave the aircraft in at the last target, or null to derive one.</param>
/// <param name="Forced"><c>PUSHMF</c>: forced as <see cref="PushbackCommand.Forced"/> is; the pass-through hints still hold.</param>
public record PushbackMultiCommand(IReadOnlyList<PushDestination> Legs, MagneticHeading? FinalFacing, bool Forced) : ParsedCommand
{
    /// <summary>The targets in canonical text, in order, sigils and suffixes included (<c>$6A</c>, <c>@D15</c>, <c>$7A/PULL</c>).</summary>
    public IReadOnlyList<string> Targets => [.. Legs.Select(leg => leg.CanonicalToken)];

    /// <summary>
    /// The controller named the final facing by the tail (<c>TAIL W</c>, <c>&lt;W</c>): <see cref="FinalFacing"/> is then
    /// the reciprocal of the cardinal typed, and the readback and canonical text word the cardinal typed.
    /// </summary>
    public bool IsTail { get; init; }
}

/// <summary>
/// A taxi clearance via named taxiways. <see cref="PathTurnHints"/> carries an optional per-taxiway
/// turn-direction hint (from the <c>&gt;</c>/<c>&lt;</c> glyph the controller may prefix on a token,
/// e.g. <c>TAXI &gt;A B &lt;C</c>): when non-null it has the same length as <see cref="Path"/> and
/// entry <c>i</c> is the turn the aircraft should make onto <c>Path[i]</c> (null = no hint, pathfinder's
/// own choice). The hint biases junction selection only — it never overrides an otherwise-required route.
/// <see cref="DestinationArea"/> is the parking area a flight-plan remark names when <c>@GATE</c> resolved to a stand
/// picked inside it (<see cref="DestinationParking"/>): the readback names the area, the route ends at the stand.
/// </summary>
public record TaxiCommand(
    List<string> Path,
    List<HoldShortTarget> HoldShorts,
    bool Expedite,
    string? DestinationRunway = null,
    bool NoDelete = false,
    string? DestinationParking = null,
    List<string>? CrossRunways = null,
    string? DestinationSpot = null,
    List<TurnDirection?>? PathTurnHints = null,
    string? DestinationArea = null
) : ParsedCommand
{
    /// <summary>
    /// Set by the handler only, when <c>@GATE</c> resolved to a parking area (<see cref="DestinationArea"/>) whose stands that
    /// fit the type are all taken: <see cref="DestinationParking"/> is the stand routed toward, and the route is cut at the
    /// area's ramp edge, where the aircraft holds. False as parsed.
    /// </summary>
    public bool HoldAtAreaRampEdge { get; init; }
}

/// <summary>
/// Auto-routed taxi: TAXIAUTO &lt;RWY&gt; or TAXIAUTO @&lt;PARKING&gt;. The handler
/// uses <c>TaxiPathfinder.FindRoute</c> to discover a taxiway sequence from the
/// aircraft's current position to the destination, then delegates to the regular
/// Taxi pipeline so hold-short annotation, auto-crossing, and phase handoff all
/// work identically to a user-typed TAXI command. Exactly one destination is set;
/// all three are required arguments so every caller has to say which. <see cref="Expedite"/> is the <c>EXP</c>
/// modifier ("taxi without delay", 7110.65 §3-7-2.j), as on <see cref="TaxiCommand"/>.
/// </summary>
public record TaxiAutoCommand(string? DestinationRunway, string? DestinationParking, string? DestinationSpot, bool Expedite) : ParsedCommand
{
    /// <summary>
    /// The parking area a flight-plan remark names when <c>@GATE</c> resolved to a stand picked inside it
    /// (<see cref="TaxiCommand.DestinationArea"/>): the readback names the area, the route ends at the stand. Set by the
    /// handler only; null as parsed.
    /// </summary>
    public string? DestinationArea { get; init; }
}

/// <summary>
/// A re-route that keeps the taxi destination: <c>RTAXI &lt;path&gt; [HS …] [CROSS …] [EXP]</c>. <see cref="Route"/> is the
/// taxi as typed, parsed by the TAXI grammar; a trailing runway, <c>@parking</c> or <c>$spot</c> it names is only checked against
/// the destination the aircraft's route keeps. The handler builds the TAXI a controller would have typed (the path, the kept
/// destination and the RTAXI's own HS / CROSS / EXP) and runs it as a TAXI.
/// </summary>
public record ReRouteTaxiCommand(TaxiCommand Route) : ParsedCommand;

public record HoldPositionCommand : ParsedCommand;

/// <summary>
/// Resume taxi. <c>CrossRunways</c> pre-clears upcoming
/// <see cref="HoldShortReason.RunwayCrossing"/> hold-shorts on the aircraft's
/// taxi route. <c>HoldShorts</c> adds/promotes hold-shorts further on the route
/// — runway targets promote an upcoming RunwayCrossing to ExplicitHoldShort
/// (survives AutoCross); taxiway targets add a new ExplicitHoldShort at the
/// first matching intersection. Both lists are always non-null; empty for bare
/// RES. Canonical form: <c>RES [CROSS rwy...] [HS target...]</c>.
/// </summary>
public record ResumeCommand(IReadOnlyList<string> CrossRunways, IReadOnlyList<HoldShortTarget> HoldShorts) : ParsedCommand;

/// <summary>
/// Cross one or more runways. Each runway in <see cref="RunwayIds"/> is cleared:
/// the one the aircraft is currently holding short of is satisfied immediately
/// (it starts crossing), and any others are pre-cleared on the upcoming taxi
/// route so the aircraft flows through without stopping. <see cref="HoldShorts"/>
/// optionally arms further hold-shorts on the route (same semantics as
/// <see cref="ResumeCommand.HoldShorts"/>). Both lists are always non-null and
/// empty for bare <c>CROSS</c>, which clears the very next uncleared hold-short
/// on the route (runway or taxiway) — exactly one, so the aircraft still stops at
/// subsequent hold-shorts. <see cref="Expedite"/> is the <c>EXP</c> modifier ("cross without delay", 7110.65
/// §3-7-2.j): every crossing the command releases or pre-clears is flown at the expedite cap and acceleration.
/// Canonical form: <c>CROSS [rwy...] [HS target...] [EXP]</c>.
/// </summary>
public record CrossRunwayCommand(IReadOnlyList<string> RunwayIds, IReadOnlyList<HoldShortTarget> HoldShorts, bool Expedite) : ParsedCommand;

public record HoldShortCommand(HoldShortTarget Target) : ParsedCommand;

public record AssignRunwayCommand(string RunwayId) : ParsedCommand;

public record FollowCommand(string? TargetCallsign, bool Force) : ParsedCommand;

public record FollowGroundCommand(string TargetCallsign) : ParsedCommand;

public record GiveWayCommand(string TargetCallsign, string? Location = null) : ParsedCommand;

public record TaxiAllCommand(string? DestinationRunway = null, string? DestinationParking = null, string? DestinationSpot = null) : ParsedCommand;

public record BreakConflictCommand : ParsedCommand;

/// <summary>
/// CLRWY — pull an aircraft holding short of a taxiway with its tail over a runway (issue #172 W2 state)
/// forward just until it is clear of the runway, then hold in position. Valid only from that tail-over-runway
/// hold; rejected otherwise.
/// </summary>
public record ClearRunwayCommand : ParsedCommand;

public record GoCommand : ParsedCommand;

// Exit commands
public record ExitLeftCommand(bool NoDelete = false, string? Taxiway = null, bool Expedite = false) : ParsedCommand;

public record ExitRightCommand(bool NoDelete = false, string? Taxiway = null, bool Expedite = false) : ParsedCommand;

public record ExitTaxiwayCommand(string Taxiway, bool NoDelete = false, bool Expedite = false) : ParsedCommand;

/// <summary>
/// A compound command consisting of sequential blocks,
/// each containing parallel commands and an optional trigger.
/// </summary>
public record WaitCommand(double Seconds) : ParsedCommand;

public record WaitDistanceCommand(double DistanceNm) : ParsedCommand;

/// <summary>
/// A countdown timer. Set form carries <see cref="Seconds"/> and optional free-text
/// <see cref="Message"/> (defaults to "timer expired" at fire time). Cancel form sets
/// <see cref="IsCancel"/> with either a specific <see cref="CancelId"/> or <see cref="CancelAll"/>.
/// Global vs per-aircraft is conveyed by the dispatch callsign, not stored here.
/// </summary>
public record TimerCommand(double? Seconds, string? Message, bool IsCancel, int? CancelId, bool CancelAll) : ParsedCommand;

/// <summary>Which timeline-bookmark operation a <see cref="BookmarkCommand"/> carries.</summary>
public enum BookmarkAction
{
    Add,
    List,
    Rename,
    Delete,
    DeleteAll,
    Goto,
    Next,
    Prev,
}

/// <summary>
/// A timeline-bookmark operation typed into the command terminal. Add/Rename carry
/// <see cref="Name"/> (null means "unnamed"); Rename/Delete/Goto carry a normalized
/// <see cref="Id"/> (<c>bm-3</c> form). The remaining actions carry neither.
/// </summary>
public record BookmarkCommand(BookmarkAction Action, string? Id, string? Name) : ParsedCommand;

/// <summary>
/// <c>FLAG {note}</c>: a timeline bookmark at the current second named by <see cref="Note"/>. The aircraft it is about is the
/// one the command is addressed to, which the dispatch callsign conveys; with none it is about no aircraft.
/// </summary>
public record FlagCommand(string Note) : ParsedCommand;

public record CompoundCommand(List<ParsedBlock> Blocks)
{
    /// <summary>
    /// Original canonical command text that produced this compound command.
    /// Set by the parser or caller for snapshot serialization of CommandQueue.
    /// </summary>
    public string? SourceText { get; init; }
}

public record ParsedBlock(BlockCondition? Condition, List<ParsedCommand> Commands);

public abstract record BlockCondition;

public record LevelCondition(int Altitude) : BlockCondition;

public record AtFixCondition(string FixName, double Lat, double Lon, int? Radial = null, int? Distance = null) : BlockCondition
{
    /// <summary>
    /// Resolves a fix by name from <see cref="Data.NavigationDatabase.Instance"/> and constructs
    /// the condition with its coordinates cached. Use this when you only have the fix name —
    /// callers that already performed a lookup (the parser caches the resolved position) keep
    /// using the positional ctor directly to avoid a redundant lookup.
    /// Throws <see cref="ArgumentException"/> if the fix is unknown to NavData; callers that
    /// expect the fix may not exist should pre-check via <c>GetFixPosition</c> instead.
    /// </summary>
    public static AtFixCondition FromName(string fixName, int? radial = null, int? distance = null)
    {
        (double Lat, double Lon)? pos =
            Data.NavigationDatabase.Instance.GetFixPosition(fixName)
            ?? throw new ArgumentException($"Unknown fix '{fixName}' — NavigationDatabase has no entry.", nameof(fixName));
        return new AtFixCondition(fixName, pos.Value.Lat, pos.Value.Lon, radial, distance);
    }
}

public record GiveWayCondition(string TargetCallsign) : BlockCondition;

public record DistanceFinalCondition(double DistanceNm) : BlockCondition;

public record OnHandoffCondition : BlockCondition;

public record OnHoldShortCondition : BlockCondition;

/// <summary>
/// "On the go": holds the block until the aircraft is climbing out after its next cycle terminator —
/// a touch-and-go, stop-and-go or low approach — or after a go-around off the runway it is flying.
/// </summary>
public record OnTheGoCondition : BlockCondition;

/// <summary>
/// "Once the departure turn gate passes": the condition the takeoff-clearance fold gives the direct it queues behind an
/// unconditioned CTO (<c>CTO, DCTF SUNOL</c>, <c>CTO, DCT A B C</c>), so the direct is flown at the height a single-fix
/// <c>CTO, DCT SUNOL</c> turns at (400 ft above the field IFR; VFR, past the departure end at pattern altitude − 300 ft), or,
/// behind a pattern exit, once the exit completes. Never parsed: only the fold builds it.
/// </summary>
public record AtDepartureTurnGateCondition : BlockCondition;

public enum GroundEntityKind
{
    Taxiway,
    Spot,
    Parking,
    Intersection,
}

/// <summary>
/// AT condition that targets a ground entity rather than an airborne fix or altitude.
/// The parser captures the raw user token only (e.g. "A", "5", "TERM2", "A/B"); resolution
/// to a node id, lat/lon, or canonical taxiway name happens in
/// <see cref="CommandDispatcher"/> where the aircraft's ground layout is reachable.
/// SecondTaxiway is set only for <see cref="GroundEntityKind.Intersection"/>.
/// </summary>
public record AtGroundEntityCondition(GroundEntityKind Kind, string Token, string? SecondTaxiway = null) : BlockCondition;

// Track operations commands
public record SetActivePositionCommand(string TcpCode) : ParsedCommand;

public record TrackAircraftCommand(string? TcpCode = null) : ParsedCommand;

public record DropTrackCommand : ParsedCommand;

public record InitiateHandoffCommand(string? TcpCode) : ParsedCommand;

public record ForceHandoffCommand(string TcpCode) : ParsedCommand;

public record AcceptHandoffCommand(string? Callsign = null) : ParsedCommand;

public record CancelHandoffCommand : ParsedCommand;

/// <summary>
/// CT — controller's frequency-change instruction to the pilot ("contact (facility) on (frequency)").
/// Distinct from the radar handoff (HOO/ACCEPT) because in real ATC the radar transfer and the
/// pilot frequency-change are two separate controller actions (FAA 7110.65 §7-6-13).
/// <para><see cref="Target"/> is an optional position pointer — TCP code, position callsign, or
/// facility id. When null, the handler auto-resolves to <c>Track.HandoffPeer</c> (HOO not yet
/// accepted) or <c>Track.Owner</c> (post-accept).</para>
/// </summary>
public record ContactCommand(string? Target) : ParsedCommand;

/// <summary>
/// MON — the ground hand-off a pilot makes without a check-in ("monitor tower", FAA 7110.65 §2-1-17.e): the pilot changes to
/// the position and listens, calling it only when addressed. <see cref="Target"/> takes the forms <see cref="ContactCommand"/>
/// does, and a null one auto-resolves the same way. Refused airborne.
/// </summary>
public record MonitorCommand(string? Target) : ParsedCommand;

/// <summary>
/// FCA — frequency change approved (FAA 7110.65 §7-6-13). Used for VFR transit aircraft leaving
/// the area without a next sector to contact. No state mutation — pure pilot speech.
/// </summary>
public record FrequencyChangeApprovedCommand : ParsedCommand;

/// <summary>
/// CLBRV — explicit VFR Class Bravo clearance. FAA 7110.65 §7-9-2 phraseology accepts
/// "cleared through", "to enter", or "out of" Bravo airspace; YAAT stores one generic gate.
/// </summary>
public record ClearedBravoAirspaceCommand : ParsedCommand;

/// <summary>
/// RMOB [minutes] — FAA 7110.65 §7-9-2.a "REMAIN OUTSIDE BRAVO AIRSPACE", with §7-9-2.c's time to expect clearance when
/// given. Solo training: the VFR pilot stays outside that Class B, and takes no implicit clearance into it, until an
/// explicit <c>CLBRV</c>.
/// </summary>
/// <param name="Minutes">The minutes until the pilot can expect clearance, 1 to 60; null when the controller gave none.</param>
public record RemainOutsideBravoCommand(int? Minutes) : ParsedCommand;

/// <summary>
/// STBY / ROGER - controller response that uses the aircraft callsign and establishes
/// two-way radio communications for VFR Class C/D entry without issuing a maneuver.
/// <see cref="Reason"/> is the optional text said after <c>STBY</c>, such as AI Ground's
/// reason for holding a push; null for a bare standby.
/// </summary>
public record AcknowledgePilotContactCommand : ParsedCommand
{
    public string? Reason { get; init; }
}

/// <summary>
/// AGAIN / AGAIN CS — the controller asks the pilot to say again: its last transmission, or with
/// <paramref name="CallsignOnly"/> only its callsign. Solo training only; the pilot repeats on the frequency once its own
/// queued line is gone, and the request neither acknowledges the pilot's call nor counts as a response to it.
/// </summary>
public record SayAgainCommand(bool CallsignOnly) : ParsedCommand;

/// <summary>
/// AGAINU / AGAINU CS — the unaddressed say again, sent with no callsign: the client sends it for an <c>AGAIN CS</c>, and
/// for an <c>AGAIN</c> typed with nothing selected. The pilot it goes to is chosen when it is applied
/// (<see cref="Pilot.PilotRepeat.PickUnaddressedTarget"/>), so the recorded text names no callsign.
/// </summary>
public record SayAgainUnaddressedCommand(bool CallsignOnly) : ParsedCommand;

/// <summary>
/// STBYU — the unaddressed stand by ("aircraft calling, stand by"), sent with no callsign: the client sends it for a bare
/// <c>STBY</c> typed with nothing selected. With blocked calls waiting it holds every blocked pilot; otherwise the pilot an
/// unaddressed say again would pick waits. A reply without a callsign never establishes communications (AIM 3-2-4).
/// </summary>
public record SayStandByUnaddressedCommand : ParsedCommand;

public record AcceptAllHandoffsCommand : ParsedCommand;

public record InitiateHandoffAllCommand(string TcpCode) : ParsedCommand;

public record PointOutCommand(string? TcpCode = null) : ParsedCommand;

public record AcknowledgeCommand : ParsedCommand;

public record RejectPointoutCommand : ParsedCommand;

public record RetractPointoutCommand : ParsedCommand;

public record ConvertPointoutCommand : ParsedCommand;

public record ForceQuicklookCommand(List<string> TcpCodes) : ParsedCommand;

public record ForceQuicklookClearCommand(string TcpCode) : ParsedCommand;

public record AcknowledgeConflictAlertCommand : ParsedCommand;

public record InhibitConflictAlertCommand : ParsedCommand;

/// <summary>Toggles conflict-alert suppression between this aircraft and <see cref="OtherCallsign"/> (a per-pair CAINH).</summary>
public record SuppressConflictAlertCommand(string OtherCallsign) : ParsedCommand;

public record InhibitDuplicateBeaconCommand : ParsedCommand;

public record PilotReportedAltitudeCommand(int AltitudeHundreds) : ParsedCommand;

public record LeaderDirectionCommand(int Direction) : ParsedCommand;

/// <summary>
/// Instructor TPA J-Ring overlay on YAAT's own radar (emulates STARS <c>*J</c>). <see cref="Size"/>
/// is the ring radius in nm (1-30, per CRC); non-null only when <see cref="Enable"/> is true.
/// </summary>
public record JRingCommand(bool Enable, double? Size) : ParsedCommand;

/// <summary>
/// Instructor TPA Cone overlay on YAAT's own radar (emulates STARS <c>*P</c>). <see cref="Size"/>
/// is the cone length in nm (1-30, per CRC); non-null only when <see cref="Enable"/> is true.
/// </summary>
public record ConeCommand(bool Enable, double? Size) : ParsedCommand;

public record GhostTrackCommand(string Callsign, string? AirportCode, string? RunwayId, double? Latitude, double? Longitude) : ParsedCommand;

/// <summary>
/// STARS Track Reposition Form 2 (<c>&lt;TRK RPOS&gt;&lt;SLEW&gt;&lt;LOCATION&gt;</c>): park the
/// flight-plan datablock of <see cref="Callsign"/> at a fixed location, leaving the surveillance
/// track as a bare unassociated LDB. Canonical: <c>RPOSLOC {callsign} {lat} {lon}</c>.
/// </summary>
public record RepositionToLocationCommand(string Callsign, double Latitude, double Longitude) : ParsedCommand;

/// <summary>
/// STARS Track Reposition Forms 1 &amp; 3 (move a datablock between tracks): move the datablock from
/// <see cref="FromCallsign"/> onto the unassociated track <see cref="ToCallsign"/>, which becomes
/// associated. Canonical: <c>RPOSMOVE {from} {to}</c>.
/// </summary>
public record RepositionMoveCommand(string FromCallsign, string ToCallsign) : ParsedCommand;

/// <summary>
/// AN (strip annotate) parsed command. <see cref="Box"/> is the canonical
/// annotation slot identifier:
/// <list type="bullet">
/// <item><c>"1"</c>..<c>"9"</c> — 3×3 annotation grid (FieldValues[10..18]).</item>
/// <item><c>"8a"</c> / <c>"8b"</c> — col-3 freeform slots below field 8
///   (FieldValues[19..20]). Left-aligned unlike the grid.</item>
/// </list>
/// The parser normalizes the wire tokens (e.g. <c>AN 10 RV</c>, <c>AN 1 RV</c>,
/// and <c>AN 8A RV</c>) to this canonical form so handlers only need to
/// dispatch on the canonical string.
/// </summary>
// Optional <c>StripId</c> targets a specific full strip (departure, arrival,
// or scanned copy) by its <c>STRIP_…</c> id when set. Null means
// callsign-keyed (the historical default), where the handler synthesizes
// <c>STRIP_{callsign}</c>.
public record StripAnnotateCommand(string Box, string? Text, string? StripId = null) : ParsedCommand;

// Tokens = space-separated args after STRIP; server-side handler greedy-matches a bay
// prefix against accessible bays, then parses the remaining 0..2 tokens as rack/index.
// Wire verb stays "STRIP" for backward compat; internal name aligns with HSM (both "move").
public record StripMoveCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// SCAN <bay>[/<rack>[/<index>]] — copies the aircraft's full strip into an external
// facility's bay while leaving the original strip untouched. Tokens follow the same
// slash-compound dest-spec format as STRIP (see StripMutations.ResolveStripDest).
// Destination must be an external bay (IsExternal=true on the resolver entry); the
// server handler rejects internal-bay destinations so STRIP stays the verb for
// in-facility moves and SCAN's distinct semantics ("duplicate, don't relocate") are
// preserved.
public record StripScanCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// <c>StripId</c> targets a specific full strip by id (e.g. a scanned copy
// <c>STRIP_{callsign}_{shortGuid}</c>). Null = callsign-keyed default.
public record StripDeleteCommand(string? StripId = null) : ParsedCommand;

// <c>StripId</c>: same id-form support as <see cref="StripDeleteCommand"/>.
public record StripOffsetCommand(string? StripId = null) : ParsedCommand;

// Bay references are facility-qualified on the wire (FACILITY/BAY[/rack]) because bay
// names are only unique within a facility — see CommandParser.TryParseBaySpec.
public record HalfStripCreateCommand(string FacilityId, string BayName, int? Rack, IReadOnlyList<string> Lines) : ParsedCommand;

public record HalfStripAmendCommand(string? FacilityId, string? BayName, int? Rack, IReadOnlyList<string> Tokens) : ParsedCommand;

public record HalfStripDeleteCommand(string? FacilityId, string? BayName, int? Rack, IReadOnlyList<string> Tokens) : ParsedCommand;

// HSO / HSS: optional source bay + first-line key (single-word source bay only).
//
// HSM is structurally different: bay names can be multi-word ("Local 1") so the
// destination spec spans multiple whitespace tokens, and the parser cannot
// disambiguate without the bay registry. The parser emits raw tokens and the
// handler resolves greedily — matching STRIP's pattern.
public record HalfStripMoveCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

public record HalfStripOffsetCommand(string? FacilityId, string? BayName, int? Rack, string? LookupKey) : ParsedCommand;

public record HalfStripSlideCommand(string? FacilityId, string? BayName, int? Rack, string? LookupKey) : ParsedCommand;

// Separator style: matches StripItemType values HandwrittenSeparator=2, WhiteSeparator=3, RedSeparator=4, GreenSeparator=5.
public enum SeparatorStyle
{
    Handwritten = 0,
    White = 1,
    Red = 2,
    Green = 3,
}

public record SeparatorCreateCommand(SeparatorStyle Style, IReadOnlyList<string> Tokens) : ParsedCommand;

// SEPD <bay> [<rack>] <label-or-position>:
// Tokens are the args after SEPD. The handler peels bay via greedy prefix match,
// then treats the trailing token as label-first (match separator labels in bay);
// if no label matches and the token is numeric, fall back to rack/index position.
public record SeparatorDeleteCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// SEPM <stripId> [<facility>/]<bay>/<rack>/<index>: relocate a separator to a new
// rack slot without changing its label or style. Identifies by stripId
// so a drag-drop survives concurrent moves on other clients. DestTokens are
// the destination spec as typed; the handler resolves them like STRIP's
// (see StripMutations.ResolveStripDest), so a bare bay names an own bay.
public record SeparatorMoveCommand(string StripId, IReadOnlyList<string> DestTokens) : ParsedCommand;

// RACKSORT <facility>/<bay>/<rack> ON|OFF: keep one rack sorted by callsign (tails first), or stop sorting it.
// Rack is 0-based here, 1-based on the wire.
public record RackSortCommand(string FacilityId, string BayName, int Rack, bool On) : ParsedCommand;

// SEPE <bay> <rack> <oldLabelOrIndex> <new label...>: atomic label edit. Bay +
// rack + (label-or-1-based-index) locate the existing separator; remaining
// tokens are the new label. Replaces the prior client-side delete+create
// pattern which could race under reconnect. Label may contain spaces.
public record SeparatorEditCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// BLANK [<bay> [<rack>] [<index>]]: empty tokens → create in printer queue.
public record BlankCreateCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// vTDLS commands. All four are callsign-prefixed; the server resolves the active TDLS item by
// (facility-derived-from-filed-departure, callsign). TdlsSendCommand carries the nine
// ClearanceDto fields in positional order (Expect, Sid, Transition, Climbout, Climbvia,
// InitialAlt, ContactInfo, DepFreq, LocalInfo) delimited by '|'; empty fields mean null.
public record TdlsQueueCommand : ParsedCommand;

public record TdlsSendCommand(IReadOnlyList<string> Fields) : ParsedCommand;

/// <summary>
/// Selects a TDLS facility's active operational configuration. Global (no callsign) — the
/// configuration is facility-scoped, not aircraft-scoped. <see cref="Config"/> matches an ops
/// config id first, then falls back to a case-insensitive name match so a controller can type
/// "OAKE" rather than a ULID; names may contain spaces, so it holds the rest of the line.
/// </summary>
public record TdlsOpsConfigCommand(string FacilityId, string Config) : ParsedCommand;

public record TdlsWilcoCommand : ParsedCommand;

public record TdlsDumpCommand : ParsedCommand;

// BLANKD <bay> [<rack>]: server picks any blank from the matched bay/rack and deletes it.
public record BlankDeleteCommand(IReadOnlyList<string> Tokens) : ParsedCommand;

// BLANKM <stripId> [<facility>/]<bay>[/<rack>[/<index>]]: relocate a blank strip, keeping its id, text and ink.
// DestTokens are the destination spec as typed; the handler resolves them as SEPM's. No index means the rack's tail.
public record BlankMoveCommand(string StripId, IReadOnlyList<string> DestTokens) : ParsedCommand;

public record Scratchpad1Command(string Text) : ParsedCommand;

public record Scratchpad2Command(string Text) : ParsedCommand;

public record TemporaryAltitudeCommand(int AltitudeHundreds) : ParsedCommand;

public record CruiseCommand(int AltitudeHundreds) : ParsedCommand;

public record OnHandoffCommand : ParsedCommand;

// Coordination commands
public record CoordinationReleaseCommand(string? ListId) : ParsedCommand;

public record CoordinationHoldCommand(string? ListId, string? Text) : ParsedCommand;

public record CoordinationRecallCommand(string? ListId) : ParsedCommand;

public record CoordinationAcknowledgeCommand(string? ListId) : ParsedCommand;

public record CoordinationAutoAckCommand(string ListId, bool? Enable) : ParsedCommand;

public record CoordinationDeleteCommand(string? ListId) : ParsedCommand;

public record CoordinationReorderCommand(string? ListId, int Position) : ParsedCommand;

public record CoordinationModifyCommand(string? ListId, string Text) : ParsedCommand;

// Approach commands

public enum CrossFixAltitudeType
{
    At,
    AtOrAbove,
    AtOrBelow,
}

public enum HoldingEntry
{
    Direct,
    Teardrop,
    Parallel,
}

public record ClearedApproachCommand(
    string? ApproachId,
    string? AirportCode,
    bool Force,
    string? AtFix,
    double? AtFixLat,
    double? AtFixLon,
    string? DctFix,
    double? DctFixLat,
    double? DctFixLon,
    int? CrossFixAltitude,
    CrossFixAltitudeType? CrossFixAltType
) : ParsedCommand;

public record JoinApproachCommand(string ApproachId, string? AirportCode, bool Force) : ParsedCommand;

public record ClearedApproachStraightInCommand(string ApproachId, string? AirportCode) : ParsedCommand;

public record JoinApproachStraightInCommand(string ApproachId, string? AirportCode) : ParsedCommand;

public record JoinFinalApproachCourseCommand(string? ApproachId) : ParsedCommand;

public record JoinStarCommand(string StarId, string? Transition, string? RunwayTransition) : ParsedCommand;

public record JoinAirwayCommand(string AirwayId) : ParsedCommand;

/// <summary>
/// FAA JO 7110.65 §9-2-6.a "CLEARED INTO IR (designator)". <paramref name="AltitudeFt"/> is null
/// when the clearance is the published-route-altitudes form; <paramref name="AtOrBelow"/> marks the
/// "MAINTAIN AT OR BELOW (altitude)" variant, which caps the block without lifting its floor.
/// </summary>
public record ClearedIntoMilitaryRouteCommand(string Designator, int? AltitudeFt, bool AtOrBelow) : ParsedCommand;

/// <summary>FAA JO 7110.65 §9-2-6.a "MAINTAIN IR (designator) ALTITUDES".</summary>
public record MaintainMilitaryRouteAltitudesCommand : ParsedCommand;

/// <summary>
/// FAA JO 7110.65 §9-2-6.b "CLEARED TO (destination) FROM IR (designator/exit fix) VIA (route)".
/// The published phraseology is two lines ending "MAINTAIN (altitude)", so the exit clearance
/// carries the altitude to fly after the route; null leaves the aircraft's altitude as it was.
/// </summary>
public record ClearedOutOfMilitaryRouteCommand(string Destination, string? Route, int? AltitudeFt) : ParsedCommand;

/// <summary>
/// FAA JO 7110.65 §9-2-6.e "VERIFY YOUR EXIT FIX ESTIMATE AND REQUESTED ALTITUDE AFTER EXIT".
/// </summary>
public record SayExitFixEstimateCommand : ParsedCommand;

/// <summary>
/// FAA JO 7110.65 §9-2-13 "CLEARED TO CONDUCT REFUELING ALONG (number) TRACK". The altitude clause
/// is a block ("MAINTAIN BLOCK (altitude) THROUGH (altitude)"), so both bounds are given or neither
/// is — a null pair means the track's own published block.
/// </summary>
public record ClearedToConductRefuelingCommand(string Designator, int? BlockFloorFt, int? BlockCeilingFt) : ParsedCommand;

public record JoinRadialOutboundCommand(string FixName, double FixLat, double FixLon, int Radial) : ParsedCommand;

public record JoinRadialInboundCommand(string FixName, double FixLat, double FixLon, int Radial) : ParsedCommand;

/// <summary>
/// <c>HOLDP fix course [leg] [direction] [entry] [EFC time]</c>. <see cref="LegLength"/> is null when the controller omitted the leg: the
/// altitude standard (AIM 5-3-8(j)(4)(a)), resolved when the hold is dispatched. <see cref="IsMinuteBased"/> is meaningful only
/// for an explicit leg, and is true for an omitted one. <see cref="Efc"/> is the expect-further-clearance time the pilot reads
/// back, null when none was given; the pilot never leaves the hold at it on its own (7110.65 4-6-2.b.3 NOTE).
/// </summary>
public record HoldingPatternCommand(
    string FixName,
    double FixLat,
    double FixLon,
    int InboundCourse,
    double? LegLength,
    bool IsMinuteBased,
    TurnDirection Direction,
    HoldingEntry? Entry,
    HoldEfc? Efc
) : ParsedCommand;

/// <summary>
/// A HOLDP's expect-further-clearance time, in the form the controller gave it: exactly one of <see cref="ZuluHhmm"/> (<c>EFC 1530</c>)
/// and <see cref="MinutesFromNow"/> (<c>EFC +15</c>) is set. The relative form stays unconverted on the command, so its canonical
/// text re-prints it and a replay converts it on the replay clock; it becomes a Zulu time when the hold is dispatched.
/// </summary>
public sealed record HoldEfc
{
    /// <summary>An EFC in one form; exactly one of the two values is set, or this throws.</summary>
    /// <param name="zuluHhmm">The Zulu time as HHMM (0000-2359), or null for the relative form.</param>
    /// <param name="minutesFromNow">Minutes from the dispatch (1-99), or null for the Zulu form.</param>
    /// <exception cref="ArgumentException">Both values or neither are set.</exception>
    public HoldEfc(int? zuluHhmm, int? minutesFromNow)
    {
        if ((zuluHhmm is null) == (minutesFromNow is null))
        {
            throw new ArgumentException(
                $"HoldEfc needs exactly one of ZuluHhmm and MinutesFromNow (ZuluHhmm={zuluHhmm?.ToString(CultureInfo.InvariantCulture) ?? "null"}, "
                    + $"MinutesFromNow={minutesFromNow?.ToString(CultureInfo.InvariantCulture) ?? "null"})"
            );
        }

        ZuluHhmm = zuluHhmm;
        MinutesFromNow = minutesFromNow;
    }

    /// <summary>The Zulu time as HHMM (0000-2359), or null for the relative form.</summary>
    public int? ZuluHhmm { get; }

    /// <summary>Minutes from the dispatch (1-99), or null for the Zulu form.</summary>
    public int? MinutesFromNow { get; }

    /// <summary>An EFC at the Zulu time <paramref name="hhmm"/>.</summary>
    public static HoldEfc AtZulu(int hhmm) => new(hhmm, null);

    /// <summary>An EFC <paramref name="minutes"/> minutes after the dispatch.</summary>
    public static HoldEfc InMinutes(int minutes) => new(null, minutes);

    /// <summary>The EFC as a Zulu HHMM, the relative form counted from <paramref name="sessionNowUtc"/> (wrapping past midnight).</summary>
    public int ZuluAt(DateTime sessionNowUtc)
    {
        if (MinutesFromNow is not { } minutes)
        {
            return ZuluHhmm ?? throw new InvalidOperationException("HoldEfc has neither ZuluHhmm nor MinutesFromNow");
        }

        DateTime at = sessionNowUtc.AddMinutes(minutes);
        return (at.Hour * 100) + at.Minute;
    }
}

public record PositionTurnAltitudeClearanceCommand(
    MagneticHeading? MagneticHeading,
    TurnDirection? Direction,
    int? Altitude,
    string? ApproachId,
    bool Forced
) : ParsedCommand;

public record ClimbViaCommand(int? Altitude) : ParsedCommand;

public record DescendViaCommand(int? Altitude, int? Speed = null, string? SpeedFixName = null, double? SpeedFixLat = null, double? SpeedFixLon = null)
    : ParsedCommand;

/// <summary>
/// DVXM: descend via the STAR, except maintain <see cref="Speed"/> knots (or <see cref="Mach"/>) until <see cref="FixName"/>,
/// or, when no fix is named, until ATC changes it (7110.65 §5-7-2.e). Exactly one of the speed and the Mach is set.
/// </summary>
public record DescendViaExceptSpeedCommand(int? Speed, double? Mach, string? FixName, double? FixLat, double? FixLon) : ParsedCommand;

public record CrossFixCommand(string FixName, double FixLat, double FixLon, int Altitude, CrossFixAltitudeType AltType, int? Speed) : ParsedCommand;

public record ConstrainedFixAltitude(int AltitudeFt, CrossFixAltitudeType AltType);

public record ConstrainedForceDirectToCommand(
    List<ResolvedFix> Fixes,
    Dictionary<int, ConstrainedFixAltitude> AltitudeConstraints,
    Dictionary<int, int>? SpeedConstraints,
    List<string>? SkippedFixes
) : ParsedCommand;

public record DepartFixCommand(string FixName, double FixLat, double FixLon, MagneticHeading MagneticHeading) : ParsedCommand;

public record ListApproachesCommand(string? AirportCode) : ParsedCommand;

/// <summary>
/// <c>CVA</c>: a visual approach clearance (7110.65 7-4-3). <see cref="RunwayId"/> null is the airport-level form ("cleared
/// visual approach to (airport)", 7-4-3.c.4), where the pilot picks the runway; <see cref="AirportCode"/> null is the
/// aircraft's destination. <see cref="AtOrAboveFt"/> is the controller's "at or above" altitude (ft MSL) for the approach.
/// </summary>
public record ClearedVisualApproachCommand(
    string? RunwayId,
    string? AirportCode,
    PatternDirection? TrafficDirection,
    string? FollowCallsign,
    bool Force,
    double? AtOrAboveFt
) : ParsedCommand;

public record ReportFieldInSightCommand : ParsedCommand;

public record ReportFieldAdvisoryCommand(FieldAdvisoryDetails Details) : ParsedCommand;

public record ReportFieldInSightForcedCommand : ParsedCommand;

public record ReportTrafficInSightCommand(string? TargetCallsign) : ParsedCommand;

public record ReportTrafficAdvisoryCommand(TrafficAdvisoryDetails Details) : ParsedCommand;

public record ReportTrafficRelativeCommand(TrafficRelativeDetails Details) : ParsedCommand;

public record ReportTrafficPatternCommand(TrafficPatternDetails Details) : ParsedCommand;

public record ReportTrafficLandmarkCommand(TrafficLandmarkDetails Details) : ParsedCommand;

public record ReportTrafficInSightForcedCommand(string? TargetCallsign) : ParsedCommand;

public record SafetyAlertCommand(SafetyAlertDetails Details) : ParsedCommand;

public record WakeAdvisoryCommand : ParsedCommand;

// Queue meta-commands
public record DeleteQueuedCommand(int? BlockNumber = null) : ParsedCommand;

public record ShowQueuedCommand : ParsedCommand;

// Flight plan amendment commands
public record ChangeDestinationCommand(string Airport) : ParsedCommand;

/// <summary><c>FP</c> / <c>VP</c>: files a flight plan.</summary>
/// <param name="FlightRules"><c>IFR</c>, <c>VFR</c> or <c>OTP</c> (VFR-on-top, an IFR flight).</param>
/// <param name="AircraftType">The type, with an optional <c>/suffix</c>.</param>
/// <param name="Altitude">
/// The filed altitude whole, fix-qualified and above forms included. The rules and the altitude come from one parse, so a
/// <c>VFR</c> command carries a <see cref="PlannedAltitude.Vfr"/> altitude and the canonical <c>VP</c> text writes only its feet.
/// </param>
/// <param name="Route">Departure, en-route elements and destination, space separated.</param>
public record CreateFlightPlanCommand(string FlightRules, string AircraftType, PlannedAltitude Altitude, string Route) : ParsedCommand;

public record CreateAbbreviatedFlightPlanCommand(
    uint? BeaconCode,
    string? Scratchpad1,
    string? Scratchpad2,
    string? AircraftType,
    int? CruiseAltitude,
    string FlightRules
) : ParsedCommand;

public record SetRemarksCommand(string Text) : ParsedCommand;

/// <summary>Instructor freetext note assigned to an aircraft (NOTE command). Empty text clears it.</summary>
public record NoteCommand(string Text) : ParsedCommand;

public record CancelIfrCommand : ParsedCommand;

// Turn rate override
public record SetTurnRateCommand(double DegreesPerSecond) : ParsedCommand;

public record ClearTurnRateCommand : ParsedCommand;

public enum AsdexEditField
{
    Scratchpad1,
    Scratchpad2,
    Callsign,
    BeaconCode,
    Category,
    AircraftType,
    Fix,
}

public enum AsdexVerb
{
    Tag,
    Terminate,
    Suspend,
    Unsuspend,
    InhibitAlerts,
}

/// <summary>
/// ASDE-X display field override issued from the YAAT terminal.
/// <see cref="Field"/> selects which override slot on <c>AircraftStarsState</c> to write.
/// </summary>
public record AsdexEditCommand(AsdexEditField Field, string Text) : ParsedCommand;

/// <summary>
/// ASDE-X per-aircraft verb command (suspend/terminate/etc.).
/// </summary>
public record AsdexVerbCommand(AsdexVerb Verb) : ParsedCommand;

/// <summary>
/// Room-wide ASDE-X command to clear all alert inhibits. No aircraft target.
/// </summary>
public record AsdexEnableAllAlertsCommand : ParsedCommand;

// Server/global commands
public record DeleteCommand : ParsedCommand;

/// <summary>Takes control of a live-traffic shadow (see <c>Yaat.Sim.LiveTraffic.LiveTrafficAssumer</c>).</summary>
public record AssumeCommand : ParsedCommand;

/// <summary>
/// Proceed on course (<c>OC</c>), airborne: direct to the next fix ahead on the filed route and the rest of it, else direct
/// to the destination. Distinct from <see cref="OnCourseDeparture"/>, the takeoff clearance's on-course modifier.
/// </summary>
public record ProceedOnCourseCommand : ParsedCommand;

/// <summary>
/// Hands an aircraft that was assumed from live traffic back to the feed: it leaves the world the way <c>DEL</c>
/// removes an aircraft, but without the feed suppression, so the next sync re-spawns it as a shadow.
/// </summary>
public record UnassumeCommand : ParsedCommand;

/// <summary>
/// Cancel any pending auto-delete on this aircraft and re-arm
/// <see cref="AircraftGroundOps.AutoDeleteExempt"/>. Also sets <see cref="AircraftGroundOps.NoDeleteRequested"/>, which keeps
/// the aircraft from the session's departure-distance auto-delete. Bare verb <c>NODEL</c>.
/// </summary>
public record CancelAutoDeleteCommand : ParsedCommand;

public record PauseCommand : ParsedCommand;

public record UnpauseCommand : ParsedCommand;

public record SimRateCommand(int Rate) : ParsedCommand;

public record SpawnNowCommand : ParsedCommand;

public record SpawnDelayCommand(int Seconds) : ParsedCommand;

/// <summary>Arm hold-for-release for an airport's IFR departures (<c>HFR &lt;airport&gt;</c>).</summary>
public record HoldForReleaseCommand(string Airport) : ParsedCommand;

/// <summary>
/// Disarm hold-for-release for an airport (<c>HFROFF &lt;airport&gt; [minutes]</c>); releases anything still held and reschedules the
/// queued held departures: keeping their spacing, or, with <paramref name="IntervalSeconds"/>, one every interval until back on
/// schedule.
/// </summary>
public record DisarmHoldForReleaseCommand(string Airport, int? IntervalSeconds) : ParsedCommand;

/// <summary>
/// Set, clear or show an airport's active runways (<c>ARWY [airport] {runway}…</c>). <paramref name="AirportId"/> is
/// null when the instructor named none (the scenario's primary airport). <paramref name="RunwayText"/> is the runway
/// tokens, upper-cased and space-separated (<c>D28L A28R 30</c>): empty for the show form, <c>NONE</c> to clear. The
/// tokens are checked against the navigation data when the command fires, not here.
/// </summary>
public record ActiveRunwaysCommand(string? AirportId, string RunwayText) : ParsedCommand;

/// <summary>
/// Release a held departure (<c>REL</c> / <c>CTOA</c>). <paramref name="Target"/> is an airport
/// (release the next pending there, or the whole queue when <paramref name="IntervalSeconds"/> is
/// set) or a specific callsign. Disambiguated against the held set at routing time.
/// </summary>
public record ReleaseDepartureCommand(string Target, int? IntervalSeconds = null) : ParsedCommand;

/// <summary>
/// A Call-For-Release command for the selected departure (<c>CFR</c>).
/// <paramref name="Action"/> selects set / clear / check; <paramref name="Hhmm"/> is the optional Zulu
/// release time when setting (null → immediate release). Alert-only — never gates takeoff.
/// </summary>
public record CfrDepartureCommand(int? Hhmm, CfrAction Action) : ParsedCommand;

public record AddAircraftCommand(string Args) : ParsedCommand;

public record ConsolidateCommand(string ReceivingTcpCode, string SendingTcpCode, bool Full) : ParsedCommand;

public record DeconsolidateCommand(string TcpCode) : ParsedCommand;
