using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Ground roll (accelerate to Vr along the <see cref="GroundRollProfile"/> spool ramp — idle-thrust
/// acceleration at brake release rising to the type's steady rate) then liftoff and climb.
/// Completes at 400ft AGL.
/// </summary>
public sealed class TakeoffPhase : Phase, IGroundRollClock, IPendingPursuitClimb
{
    private static readonly ILogger Log = SimLog.CreateLogger("TakeoffPhase");

    private const double CompletionAgl = 400.0;
    private const double CenterlineGainDegPerNm = 150.0;
    private const double MaxCenterlineCorrectionDeg = 10.0;

    private bool _airborne;
    private double _rollElapsedSeconds;
    private double _runUpRemainingSeconds;

    // The first ground-roll tick has passed: what the pilot does before the roll, and the warning at its start, are settled.
    private bool _rollBegun;
    private double _fieldElevation;
    private TrueHeading _runwayHeading;
    private double _thresholdLat;
    private double _thresholdLon;
    private DepartureInstruction? _departure;

    public override string Name => "Takeoff";

    /// <inheritdoc />
    public double RollElapsedSeconds => _rollElapsedSeconds;

    /// <summary>
    /// Seconds of brakes-held run-up a static-start type (<see cref="GroundRollProfile.StaticRunUpSeconds"/>) has still to
    /// hold on the centreline before it releases the brakes; 0 once released, and always 0 for every other type. While it
    /// is above 0 the aircraft is a stopped aircraft on the runway: the roll clock reads 0 and no roll start is recorded.
    /// </summary>
    public double RunUpRemainingSeconds => _runUpRemainingSeconds;

    public override PhaseDto ToSnapshot() =>
        new TakeoffPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Airborne = _airborne,
            FieldElevation = _fieldElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            Departure = (Status == PhaseStatus.Pending ? Departure : _departure)?.ToSnapshot(),
            RollElapsedSeconds = _rollElapsedSeconds,
            RunUpRemainingSeconds = _runUpRemainingSeconds > 0 ? _runUpRemainingSeconds : null,
            PursuesRunwaylessLeadAfterClimb = PursuesRunwaylessLeadAfterClimb ? true : null,
            RollYetToBegin = Status switch
            {
                PhaseStatus.Active when !_rollBegun => true,
                PhaseStatus.Pending when _rollBegun => false,
                _ => null,
            },
        };

    /// <summary>
    /// A takeoff that takes over a roll already under way: nobody decides any more whether it begins, so the pilot does not decline it and
    /// the controller gets no warning about its start.
    /// </summary>
    /// <returns>The phase, not started.</returns>
    public static TakeoffPhase TakingOverARoll() => new() { _rollBegun = true };

    public static TakeoffPhase FromSnapshot(TakeoffPhaseDto dto)
    {
        DepartureInstruction? departure = dto.Departure is not null ? DepartureInstruction.FromSnapshot(dto.Departure) : null;
        var phase = new TakeoffPhase { Status = (PhaseStatus)dto.Status, ElapsedSeconds = dto.ElapsedSeconds };
        phase.RestoreRequirements(dto.Requirements);
        phase._airborne = dto.Airborne;
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._departure = departure;
        phase.Departure = departure;
        phase._rollElapsedSeconds = dto.RollElapsedSeconds;
        phase._runUpRemainingSeconds = dto.RunUpRemainingSeconds ?? 0;
        // A run-up pending says the same as the field, for a snapshot taken before the field existed.
        bool isPastItsRunUp = (phase.Status != PhaseStatus.Pending) && (phase._runUpRemainingSeconds <= 0);
        phase._rollBegun = dto.RollYetToBegin is { } yetToBegin ? !yetToBegin : isPastItsRunUp;
        phase.PursuesRunwaylessLeadAfterClimb = dto.PursuesRunwaylessLeadAfterClimb ?? false;
        return phase;
    }

    /// <summary>
    /// Restores the roll clock of a snapshot taken before the clock existed: its
    /// <see cref="TakeoffPhaseDto.RollElapsedSeconds"/> is 0, which would re-spool an aircraft already
    /// rolling at speed. A still-on-the-ground roll with speed on the clock is seeded the same way
    /// <see cref="OnStart"/> seeds a rolling takeoff.
    /// </summary>
    public void SeedRollClockIfUnset(AircraftState aircraft, AircraftCategory category)
    {
        if ((_rollElapsedSeconds != 0) || _airborne || (aircraft.IndicatedAirspeed <= 0))
        {
            return;
        }

        _rollElapsedSeconds = GroundRollProfile.For(aircraft.AircraftType, category).TimeAtSpeed(aircraft.IndicatedAirspeed);
    }

    /// <summary>Departure instruction from CTO command.</summary>
    public DepartureInstruction? Departure { get; private set; }

    /// <summary>
    /// Armed when FOLLOW accepts a lead with no runway on this climb: the climb is kept and only the lead is set, and the free
    /// pursuit with a pattern return starts when the climb hands over to its circuit's upwind (<see cref="PhaseRunner.Tick"/>).
    /// Cleared wherever the follow ends (<see cref="AirborneFollowHelper.ClearFollowState"/>) or is retargeted to a lead with a
    /// runway, so a stranded flag never starts a pursuit.
    /// </summary>
    public bool PursuesRunwaylessLeadAfterClimb { get; set; }

    /// <summary>
    /// Called by the dispatcher when CTO is issued.
    /// </summary>
    public void SetAssignedDeparture(DepartureInstruction? departure) => Departure = departure;

    public override void OnStart(PhaseContext ctx)
    {
        // The roll is the departure the intersection line-up was for; a later takeoff clearance names no intersection.
        ctx.Aircraft.Phases?.LineUpIntersectionTaxiway = null;
        ctx.Aircraft.Ground.EndFollowWay();

        // Cross-runway closed traffic takes off on the DEPARTURE runway, not the
        // pattern runway carried in AssignedRunway/ctx.Runway.
        RunwayInfo? rwy = RunwayOf(ctx);
        _fieldElevation = ctx.FieldElevation;
        _runwayHeading = rwy?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _thresholdLat = rwy?.ThresholdLatitude ?? ctx.Aircraft.Position.Lat;
        _thresholdLon = rwy?.ThresholdLongitude ?? ctx.Aircraft.Position.Lon;
        _departure = Departure;

        ctx.Aircraft.IsOnGround = true;
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.PreferredTurnDirection = null;

        // The lineup is complete — any brisk "immediate"/"without delay" lineup is done.
        ctx.Aircraft.Ground.IsExpeditingLineup = false;

        // Seed the roll clock from the speed the aircraft arrives with. A rolling takeoff brought the
        // thrust up during the line-up (the FCTM rolling technique: levers to part power while turning
        // onto the runway), so that speed is the proxy for how far the spool has already progressed —
        // it must not re-spool from idle. A standing start arrives at 0 kt and seeds 0.
        _rollElapsedSeconds = GroundRollProfile.For(ctx.AircraftType, ctx.Category).TimeAtSpeed(ctx.Aircraft.IndicatedAirspeed);

        // A static-start type cleared at or near a standstill (the afterburning fighters; one still braking to a stop counts)
        // first runs its engines up against the brakes on the centreline. One with a roll underway (a restored or scripted
        // roll) skips the run-up.
        _runUpRemainingSeconds =
            (ctx.Aircraft.IndicatedAirspeed < RejectedTakeoff.RollUnderwayMinKts) ? (GroundRollProfile.StaticRunUpSeconds(ctx.AircraftType) ?? 0) : 0;

        // The roll starts with the phase: the line-up and any hold in position came before it. A run-up is not roll — the
        // departure intervals run from brake release (7110.65 3-9-6 NOTE) — so a static start is recorded when it releases,
        // and its ramp starts from 0 there (the run-up holds it stopped).
        if (_runUpRemainingSeconds > 0)
        {
            _rollElapsedSeconds = 0;
        }
        else
        {
            GroundFrame.RecordRunwayUse(ctx.Aircraft, rwy, ctx.ScenarioElapsedSeconds, null, GroundFrame.AlongPavementFt(ctx.Aircraft, rwy));
        }

        Log.TakeoffStartedRwyHdgFieldElevFt(ctx.Aircraft.Callsign, _runwayHeading.Degrees, _fieldElevation, _runUpRemainingSeconds);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        double agl = ctx.Aircraft.Altitude - _fieldElevation;

        if (!_airborne)
        {
            return _runUpRemainingSeconds > 0 ? HoldRunUp(ctx) : TickGroundRoll(ctx);
        }

        // A closed-traffic climb told to follow keeps climbing; the lifecycle ends only the follow (a lead landed, despawned
        // or lost from sight), with the pattern legs' texts. A cancel can replace the phase list mid-tick, so this tick ends.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        PatternCompression.HoldClimbCap(ctx, PatternCompression.UpcomingCircuit(ctx.Aircraft.Phases));
        return TickAirborneClimb(agl);
    }

    /// <summary>
    /// One sub-tick of a static-start type's run-up: stopped on the centreline with the brakes set, nose on the runway
    /// heading. The roll, its clock and its recorded roll start begin on the first sub-tick after the run-up has run.
    /// </summary>
    private bool HoldRunUp(PhaseContext ctx)
    {
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.TargetSpeed = null;
        ctx.Aircraft.IndicatedAirspeed = 0;
        _runUpRemainingSeconds -= ctx.DeltaSeconds;
        if (_runUpRemainingSeconds < 1e-9)
        {
            _runUpRemainingSeconds = 0;
            Log.TakeoffTRunUpCompleteReleasing(ctx.ScenarioElapsedSeconds, ctx.Aircraft.Callsign);
        }

        return false;
    }

    private bool TickGroundRoll(PhaseContext ctx)
    {
        bool beginsRoll = !_rollBegun;
        _rollBegun = true;

        // A blocking occupant ahead can end the roll before Vr: the reject installs its own
        // phases (RejectedTakeoffPhase → HoldingInPositionPhase) and this phase is over.
        if (RejectedTakeoff.TryTrigger(ctx, _rollElapsedSeconds, beginsRoll))
        {
            return false;
        }

        if (beginsRoll)
        {
            RejectedTakeoff.WarnIfRollBeginsUnseparated(ctx);
        }

        if (_rollElapsedSeconds <= 0)
        {
            StampRollFromStandstill(ctx);
        }

        // Steer toward runway centerline
        double signedXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading);
        double correction = Math.Clamp(signedXte * CenterlineGainDegPerNm, -MaxCenterlineCorrectionDeg, MaxCenterlineCorrectionDeg);
        ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeading.Degrees - correction);

        double vr = AircraftPerformance.RotationSpeed(ctx.AircraftType, ctx.Category);
        var profile = GroundRollProfile.For(ctx.AircraftType, ctx.Category);

        // The roll integrates GROUNDSPEED (the field's ground-frame meaning); the rotation
        // gate is on INDICATED airspeed, which the headwind component and the density
        // correction both feed — a 20 kt headwind lifts off ~20 kt of groundspeed earlier
        // (v² law: ~25% less runway), a high-elevation field needs more.
        //
        // The increment is the closed form's own gain over this sub-tick, so the discrete roll
        // tracks the spool ramp exactly. The clock is the phase's own roll timer, advanced by the
        // sub-tick it is handed, so a hand-ticked phase rolls the same as an engine-ticked one.
        double rollStartSeconds = _rollElapsedSeconds;
        _rollElapsedSeconds += ctx.DeltaSeconds;
        double increment = profile.SpeedAt(_rollElapsedSeconds) - profile.SpeedAt(rollStartSeconds);
        double groundSpeed = ctx.Aircraft.IndicatedAirspeed + increment;
        ctx.Targets.TargetSpeed = null;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TakeoffRollTRollClockSIas(
                ctx.ScenarioElapsedSeconds,
                ctx.Aircraft.Callsign,
                _rollElapsedSeconds,
                ctx.Aircraft.IndicatedAirspeed,
                groundSpeed,
                increment,
                ctx.Aircraft.Ground.SpeedLimit?.ToString(CultureInfo.InvariantCulture) ?? "(null)"
            );
        }

        // Liftoff at Vr indicated
        if (GroundFrame.IasForGroundSpeed(ctx.Aircraft, groundSpeed) >= vr)
        {
            Liftoff(ctx, vr);
            return false;
        }

        ctx.Aircraft.IndicatedAirspeed = groundSpeed;
        return false;
    }

    /// <summary>
    /// The first roll sub-tick from a standstill. A static start's roll begins here, at brake release: OnStart left the record for
    /// it. Any other start was recorded in OnStart, and keeps that record.
    /// </summary>
    private static void StampRollFromStandstill(PhaseContext ctx)
    {
        if (ctx.Aircraft.LastRunwayUse is not { RollStartedAtSeconds: not null, AirborneAtSeconds: null })
        {
            RunwayInfo? runway = RunwayOf(ctx);
            GroundFrame.RecordRunwayUse(ctx.Aircraft, runway, ctx.ScenarioElapsedSeconds, null, GroundFrame.AlongPavementFt(ctx.Aircraft, runway));
        }
    }

    /// <summary>The departure runway, not the pattern runway of cross-runway closed traffic.</summary>
    private static RunwayInfo? RunwayOf(PhaseContext ctx) => ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;

    /// <summary>
    /// Lifts off at <paramref name="vr"/> (<see cref="GroundFrame.LiftOff"/>): leaves the ground and sets the initial climb
    /// targets.
    /// </summary>
    private void Liftoff(PhaseContext ctx, double vr)
    {
        _airborne = true;
        GroundFrame.LiftOff(ctx.Aircraft, vr, RunwayOf(ctx), ctx.ScenarioElapsedSeconds);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TakeoffAirborneAtVrKtsGs(ctx.Aircraft.Callsign, vr, ctx.Aircraft.GroundSpeed);
        }

        SetInitialClimbTargets(ctx);
    }

    private void SetInitialClimbTargets(PhaseContext ctx)
    {
        double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        ctx.Targets.TargetAltitude = _fieldElevation + CompletionAgl;
        ctx.Targets.DesiredVerticalRate = climbRate;
        PatternWaypoints? circuit = PatternCompression.UpcomingCircuit(ctx.Aircraft.Phases);
        ctx.Targets.TargetSpeed = Math.Min(
            PatternCompression.TakeoffClimbSpeed(circuit, ctx.AircraftType, ctx.Category),
            InitialClimbPhase.LiftoffSpeedLimitKias(ctx) ?? double.MaxValue
        );
        InitialClimbPhase.HoldLiftoffSpeedLimit(ctx);

        // Heading remains the runway heading throughout the airborne portion of
        // TakeoffPhase. The assigned departure heading (relative turn / fly heading /
        // direct fix) is applied later by InitialClimbPhase once the aircraft reaches a
        // safe minimum altitude — TERPS-style 400 ft AGL for IFR (AIM 5-2-9.e.1), or
        // pattern altitude − 300 ft AND past the departure end of runway for VFR (AIM 4-3-2).
    }

    private static bool TickAirborneClimb(double agl) => agl >= CompletionAgl;

    /// <summary>A speed command airborne ends the obstacle departure speed limit hold's ownership of the speed ceiling.</summary>
    public override void OnCommandAccepted(CanonicalCommandType cmd, PhaseContext ctx) =>
        InitialClimbPhase.QueuedSpeedCeiling(ctx.Aircraft.Phases)?.OnCommandAccepted(cmd);

    /// <summary>A takeoff cleared short of the initial climb ends the obstacle departure speed limit held from liftoff.</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (endStatus != PhaseStatus.Completed)
        {
            InitialClimbPhase.QueuedSpeedCeiling(ctx.Aircraft.Phases)?.Release(ctx);
        }
    }

    /// <summary>
    /// The pilot's unable to a PA on the runway (lining up, lined up and waiting, the takeoff roll): there is no altitude to
    /// level at, so the controller assigns one with CM.
    /// </summary>
    public const string PresentAltitudeOnRunwayRefusal = "unable, on the runway — assign an altitude with CM";

    /// <summary>The pilot's unable to a PA airborne in the takeoff phase, below the 400 ft AGL the initial climb starts at.</summary>
    public const string PresentAltitudeBelowInitialClimbRefusal = "unable, below 400 ft AGL on the initial climb";

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // PA levels at present, which neither the runway nor the first 400 ft of the climb has to offer: unable (CM still works).
        if (cmd is CanonicalCommandType.PresentAltitude)
        {
            return CommandAcceptance.Rejected(_airborne ? PresentAltitudeBelowInitialClimbRefusal : PresentAltitudeOnRunwayRefusal);
        }

        // CM/DM set an interim altitude ceiling without interrupting the takeoff phase.
        // The altitude is stored in Targets.AssignedAltitude and picked up by InitialClimbPhase.
        if (cmd is CanonicalCommandType.ClimbMaintain or CanonicalCommandType.DescendMaintain)
        {
            return CommandAcceptance.Allowed;
        }

        if (!_airborne)
        {
            // During ground roll, reject most commands
            return cmd switch
            {
                CanonicalCommandType.CancelTakeoffClearance => CommandAcceptance.Allowed,
                CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
                _ => CommandAcceptance.Rejected("aircraft is on the takeoff roll; only CTOC (before V1), CM/DM, or DEL apply"),
            };
        }

        // Once airborne, speed adjustments are also additive — adjusting the
        // climb-out speed shouldn't cancel the heading guidance baked into the
        // takeoff clearance.
        if (IsSpeedFamilyCommand(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        // A closed-traffic climb is not cleared by FOLLOW: off its pattern runway or a parallel runway of it, it is the circuit's
        // upwind (AIM §4-3-2.c.2) and FOLLOW only sets the lead; the dispatcher clears the chain itself when it installs the
        // follow only for a lead landing another runway or a climb toward a pattern runway at another airport. Either way a
        // refusal leaves the chain untouched. Any other departure climb is cleared.
        if ((cmd == CanonicalCommandType.Follow) && (Departure is ClosedTrafficDeparture))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.GoAround => CommandAcceptance.Rejected(
                "aircraft is in initial climb after takeoff; GA is not applicable (issue a new heading/altitude)"
            ),
            _ => CommandAcceptance.ClearsPhase,
        };
    }
}

internal static partial class TakeoffPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Takeoff] {Callsign}: started, rwy hdg={Hdg:F0}, fieldElev={Elev:F0}ft, runUp={RunUp:F1}s")]
    internal static partial void TakeoffStartedRwyHdgFieldElevFt(this ILogger logger, string callsign, double hdg, double elev, double runUp);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Takeoff] t={Time:F2} {Callsign}: run-up complete, releasing brakes")]
    internal static partial void TakeoffTRunUpCompleteReleasing(this ILogger logger, double time, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Takeoff] {Callsign}: airborne at Vr={Vr:F0}kts (gs={Gs:F0}kts)")]
    internal static partial void TakeoffAirborneAtVrKtsGs(this ILogger logger, string callsign, double vr, double gs);

    // Seven placeholders: the generator's own formatting struct prints null as "", so the maybe-null limit comes pre-formatted.
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Takeoff.Roll] t={Time:F2} {Callsign}: rollClock={Roll:F2}s, ias {Before:F2}->{After:F2}kt (+{Increment:F3}), groundLimit={Limit}"
    )]
    internal static partial void TakeoffRollTRollClockSIas(
        this ILogger logger,
        double time,
        string callsign,
        double roll,
        double before,
        double after,
        double increment,
        string limit
    );
}
