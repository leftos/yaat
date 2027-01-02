using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Continues climb after takeoff, maintains assigned heading,
/// accelerates to normal climb speed. Self-clears when reaching
/// target altitude. Handles navigation setup for route-based departures.
/// </summary>
public sealed class InitialClimbPhase : Phase, IPendingDepartureRoute
{
    private static readonly ILogger Log = SimLog.CreateLogger("InitialClimbPhase");

    private const double DefaultSelfClearAgl = 1500.0;
    private const double HeadingToleranceDeg = 1.0;
    private const double VfrPatternAltMarginFt = 300.0;
    private const double IfrTurnAglFloor = 400.0;
    private const double RvSidPostHandoffDelaySec = 5.0;

    private double _fieldElevation;
    private double _targetAltitude;
    private TrueHeading? _departureHeading;
    private double? _phaseCompletionAltitude;
    private double _selfClearAltitude;

    // Departure turn deferral. VFR (AIM 4-3-3, FIG 4-3-2 Key) waits until past the DER and within 300 ft of
    // pattern altitude; IFR (TERPS — AIM 5-2-9.e.1 / 7110.65 5-8-3 NOTE) waits only until
    // ≥ 400 ft above field elevation, with no lateral past-DER requirement. The "Vfr*" naming
    // on the snapshot DTO fields predates the IFR expansion; the runtime fields are
    // deferral-generic.
    private double _runwayDerLat;
    private double _runwayDerLon;
    private TrueHeading _runwayHeading;
    private bool _deferredTurnApplied = true;

    // Radar vectors SID: fly published heading while tower owns the track.
    // After handoff to a different TCP, continue heading for 5s then turn to first fix.
    private bool _rvSidActive;
    private double _rvSidHandoffElapsed;

    // Typed-leg SID (VA/VI/CF…): hold runway heading to the TERPS gate, then hand off to
    // DepartureProcedurePhase to fly the coded legs. Derived in OnStart; snapshotted for replay.
    private bool _proceduralDeparture;

    // The departure turn gate (MSL), computed at the start for every departure with a runway; null without one.
    private double? _turnGateAltitude;

    /// <summary>The departure turn gate altitude (MSL) computed at the phase's start; null with no runway.</summary>
    public double? TurnGateAltitude => _turnGateAltitude;

    /// <summary>
    /// The aircraft has been turned off the departure: the turn it asked for was deferred and then applied, or a vector or direct
    /// took its place. False for a departure with no turn that is still flown as cleared.
    /// </summary>
    public bool DepartureTurnMade => _vectoredOffDeparture || (_deferredTurnApplied && DepartureRequiresTurn());

    private bool _vectoredOffDeparture;

    public override string Name => "InitialClimb";

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>In place: the hold puts the departure heading back and the climb target stands through the orbit.</summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    public override PhaseDto ToSnapshot() =>
        new InitialClimbPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Departure = Departure?.ToSnapshot(),
            AssignedAltitude = AssignedAltitude,
            DepartureRoute = DepartureRoute is { Count: > 0 } ? [.. DepartureRoute.Select(t => t.ToSnapshot())] : null,
            IsVfr = IsVfr,
            CruiseAltitude = CruiseAltitude,
            DepartureSidId = DepartureSidId,
            SidDepartureHeadingMagnetic = SidDepartureHeadingMagnetic,
            FieldElevation = _fieldElevation,
            TargetAltitude = _targetAltitude,
            DepartureHeadingDeg = _departureHeading?.Degrees,
            PhaseCompletionAltitude = _phaseCompletionAltitude,
            SelfClearAltitude = _selfClearAltitude,
            RunwayDerLat = _runwayDerLat,
            RunwayDerLon = _runwayDerLon,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            VfrTurnAltitude = _turnGateAltitude ?? 0.0,
            VfrTurnApplied = _deferredTurnApplied,
            VectoredOffDeparture = _vectoredOffDeparture ? true : null,
            RvSidActive = _rvSidActive,
            RvSidHandoffElapsed = _rvSidHandoffElapsed,
            RvSidDeferHeadingUntilMinAlt = RvSidDeferHeadingUntilMinAlt,
            RvSidHoldRunwayHeading = RvSidHoldRunwayHeading,
            DepartureProcedureLegs = DepartureProcedureLegs?.Select(l => l.ToSnapshot()).ToList(),
            ProceduralDeparture = _proceduralDeparture,
            TurnGateAltitude = _turnGateAltitude,
            OdpSpeedLimitKts = _odpSpeedCeiling.LimitKts,
            OdpPriorSpeedCeilingKts = _odpSpeedCeiling.PriorCeiling,
            OdpOwnedSpeedCeilingKts = _odpSpeedCeiling.OwnedCeiling,
            OdpSpeedLimitCancelled = _odpSpeedCeiling.Cancelled ? true : null,
        };

    public static InitialClimbPhase FromSnapshot(InitialClimbPhaseDto dto)
    {
        DepartureInstruction? departure = dto.Departure is not null ? DepartureInstruction.FromSnapshot(dto.Departure) : null;
        List<NavigationTarget> departureRoute = dto.DepartureRoute?.Select(NavigationTarget.FromSnapshot).ToList() ?? [];
        var phase = new InitialClimbPhase
        {
            Departure = departure,
            AssignedAltitude = dto.AssignedAltitude,
            DepartureRoute = departureRoute,
            IsVfr = dto.IsVfr,
            CruiseAltitude = dto.CruiseAltitude,
            DepartureSidId = dto.DepartureSidId,
            SidDepartureHeadingMagnetic = dto.SidDepartureHeadingMagnetic,
            RvSidDeferHeadingUntilMinAlt = dto.RvSidDeferHeadingUntilMinAlt,
            RvSidHoldRunwayHeading = dto.RvSidHoldRunwayHeading,
            DepartureProcedureLegs = dto.DepartureProcedureLegs?.Select(ProcedureLeg.FromSnapshot).ToList(),
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._targetAltitude = dto.TargetAltitude;
        phase._departureHeading = dto.DepartureHeadingDeg.HasValue ? TrueHeading.FromSnapshot(dto.DepartureHeadingDeg.Value) : null;
        phase._phaseCompletionAltitude = dto.PhaseCompletionAltitude;
        phase._selfClearAltitude = dto.SelfClearAltitude;
        phase._runwayDerLat = dto.RunwayDerLat;
        phase._runwayDerLon = dto.RunwayDerLon;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._deferredTurnApplied = dto.VfrTurnApplied;
        phase._vectoredOffDeparture = dto.VectoredOffDeparture == true;
        phase._rvSidActive = dto.RvSidActive;
        phase._rvSidHandoffElapsed = dto.RvSidHandoffElapsed;
        phase._proceduralDeparture = dto.ProceduralDeparture;
        phase._odpSpeedCeiling.Restore(
            dto.OdpSpeedLimitKts,
            dto.OdpPriorSpeedCeilingKts,
            dto.OdpOwnedSpeedCeilingKts,
            dto.OdpSpeedLimitCancelled == true
        );
        // A snapshot from before the gate was snapshotted: a still-armed deferred turn keeps its gate, anything else has none.
        phase._turnGateAltitude = dto.TurnGateAltitude ?? (dto.VfrTurnApplied ? null : dto.VfrTurnAltitude);
        return phase;
    }

    /// <summary>Departure instruction, set by dispatcher.</summary>
    public DepartureInstruction? Departure { get; init; }

    /// <summary>Target altitude override from CTO command.</summary>
    public int? AssignedAltitude { get; init; }

    /// <summary>Pre-resolved navigation targets for route-based departures; empty when there are none.</summary>
    public List<NavigationTarget> DepartureRoute { get; init; } = [];

    /// <summary>
    /// <see cref="DepartureRoute"/> while a handover will load it: before the deferred-turn gate (the TERPS-gate hand-off to
    /// <see cref="DepartureProcedurePhase"/> for a typed-leg SID, or a deferred-turn departure's route loading at the gate),
    /// or while a radar-vectors SID holds its heading. Null otherwise, when the route is already live (loaded at once, at
    /// the gate, or by a radar-vectors SID's hand-off ahead of the gate: <see cref="RouteLoadedAtHandoff"/>), or a
    /// controller instruction replaced it.
    /// </summary>
    public List<NavigationTarget>? PendingRoute =>
        ((DepartureRoute.Count > 0) && (!_deferredTurnApplied || _rvSidActive) && !RouteLoadedAtHandoff) ? DepartureRoute : null;

    /// <summary>
    /// Whether a radar-vectors SID's post-hand-off delay expired and loaded <see cref="DepartureRoute"/>
    /// (<see cref="UpdateRvSidHeadingHold"/>). A hand-off below the deferred-turn gate loads it before the gate, so the
    /// gate must not load it again.
    /// </summary>
    private bool RouteLoadedAtHandoff => !_rvSidActive && (_rvSidHandoffElapsed >= RvSidPostHandoffDelaySec);

    /// <summary>Whether the aircraft is VFR.</summary>
    public bool IsVfr { get; init; }

    /// <summary>Filed cruise altitude (feet MSL).</summary>
    public int CruiseAltitude { get; init; }

    /// <summary>SID procedure ID to activate on start (e.g. "PORTE3").</summary>
    public string? DepartureSidId { get; init; }

    /// <summary>Magnetic heading from a radar vectors SID (e.g. 315° from NIMI5 VM leg).</summary>
    public double? SidDepartureHeadingMagnetic { get; init; }

    /// <summary>
    /// Hold runway heading until the IFR 400 ft AGL gate before applying the published RV vectors heading.
    /// </summary>
    public bool RvSidDeferHeadingUntilMinAlt { get; init; }

    /// <summary>
    /// Radar-vectors SID whose published vectors heading could not be resolved (CIFP unavailable — e.g.
    /// the procedure was retired from the current FAA cycle). Hold runway heading and await vectors
    /// instead of navigating direct to the first enroute fix. <see cref="DepartureRoute"/> is retained
    /// as the post-vectors route, loaded after comms handoff like any other radar-vectors departure.
    /// </summary>
    public bool RvSidHoldRunwayHeading { get; init; }

    /// <summary>
    /// Coded leading SID legs (VA/VI/VM/CA/CF) to fly via <see cref="DepartureProcedurePhase"/>.
    /// When set, InitialClimb holds runway heading to the TERPS gate, then spawns the procedure
    /// phase and completes instead of turning direct to the first fix.
    /// </summary>
    public List<ProcedureLeg>? DepartureProcedureLegs { get; init; }

    /// <summary>
    /// The obstacle departure speed limit held as the speed ceiling from liftoff, handed to the
    /// <see cref="DepartureProcedurePhase"/> at the gate (<see cref="SpawnDepartureProcedure"/>), which then holds it.
    /// </summary>
    private DepartureProcedurePhase.OdpSpeedCeiling _odpSpeedCeiling = new();

    /// <summary>
    /// The obstacle departure speed limit in force from liftoff, knots, for the <see cref="InitialClimbPhase"/> queued for
    /// <paramref name="ctx"/>'s aircraft: the first leg's speed limit or its VCOA fit ceiling, the lower; null when it flies no
    /// procedure leg, the first carries neither, or a lateral instruction took it off the procedure.
    /// </summary>
    internal static int? LiftoffSpeedLimitKias(PhaseContext ctx) => QueuedClimb(ctx.Aircraft.Phases)?.LiftoffLimitKias(ctx);

    /// <summary>The obstacle departure speed limit hold of the <see cref="InitialClimbPhase"/> in <paramref name="phases"/>.</summary>
    internal static DepartureProcedurePhase.OdpSpeedCeiling? QueuedSpeedCeiling(PhaseList? phases) => QueuedClimb(phases)?._odpSpeedCeiling;

    /// <summary>
    /// Holds the first leg's speed limit or its VCOA fit ceiling, the lower, as the speed ceiling at liftoff, for the initial climb
    /// that follows.
    /// </summary>
    internal static void HoldLiftoffSpeedLimit(PhaseContext ctx) => QueuedClimb(ctx.Aircraft.Phases)?.HoldSpeedLimitFromLiftoff(ctx);

    /// <summary>The departure procedure legs of the <see cref="InitialClimbPhase"/> in <paramref name="phases"/>.</summary>
    internal static List<ProcedureLeg>? QueuedProcedureLegs(PhaseList? phases) => QueuedClimb(phases)?.DepartureProcedureLegs;

    /// <summary>
    /// Carries the obstacle departure speed limit hold over from <paramref name="replaced"/>, the pending climb this one rebuilds
    /// (a flight plan amendment after liftoff), so a limit the takeoff holds keeps its owner; one the rebuilt climb no longer
    /// carries is released on its first tick (<see cref="HoldSpeedLimitFromLiftoff"/>).
    /// </summary>
    internal void TakeOverSpeedLimitHold(InitialClimbPhase replaced) => _odpSpeedCeiling = replaced._odpSpeedCeiling;

    private static InitialClimbPhase? QueuedClimb(PhaseList? phases) => phases?.Phases.OfType<InitialClimbPhase>().FirstOrDefault();

    private int? LiftoffLimitKias(PhaseContext ctx) => _odpSpeedCeiling.Cancelled ? null : FirstLegLimitKias(ctx, DepartureProcedureLegs);

    /// <summary>
    /// The first leg's speed limit, or its climb over the airport's fit ceiling (<see cref="VcoaOrbitFit.CeilingKias"/>), the lower
    /// of the two; null when there is neither.
    /// </summary>
    private static int? FirstLegLimitKias(PhaseContext ctx, List<ProcedureLeg>? legs) =>
        (legs is { Count: > 0 }) ? DepartureProcedurePhase.Lower(legs[0].SpeedLimit?.MaxKias, VcoaOrbitFit.CeilingKias(ctx, legs[0])) : null;

    /// <summary><paramref name="speed"/>, capped at the first departure procedure leg's speed limit or fit ceiling, flown from liftoff.</summary>
    private double CapToLiftoffLimit(PhaseContext ctx, double speed) => Math.Min(speed, LiftoffLimitKias(ctx) ?? double.MaxValue);

    /// <summary>
    /// Holds the first leg's speed limit or its VCOA fit ceiling, the lower, as the speed ceiling while the procedure is still to be
    /// flown, and releases one held when there is neither (an amended route that dropped the procedure).
    /// </summary>
    private void HoldSpeedLimitFromLiftoff(PhaseContext ctx)
    {
        if (LiftoffLimitKias(ctx) is { } kts)
        {
            _odpSpeedCeiling.Hold(ctx, kts);
        }
        else
        {
            _odpSpeedCeiling.Release(ctx);
        }
    }

    public override void OnStart(PhaseContext ctx)
    {
        _fieldElevation = ctx.FieldElevation;
        _targetAltitude = ResolveTargetAltitude(ctx);
        // Self-clear at 1500 AGL OR the resolved target, whichever is lower. Without the
        // clamp, a VFR aircraft with a filed cruise altitude below 1500 AGL (short low
        // hops, e.g. M20P at 1400 ft) levels at cruise but never reaches self-clear, so
        // the phase loops forever and DefaultSpeed eventually pushes IAS toward cruise.
        _selfClearAltitude = Math.Min(_fieldElevation + DefaultSelfClearAgl, _targetAltitude);
        _departureHeading = ResolveDepartureHeading(ctx);
        _phaseCompletionAltitude = AssignedAltitude.HasValue ? (double)AssignedAltitude.Value : null;

        ctx.Targets.TargetAltitude = _targetAltitude;
        ctx.Targets.DesiredVerticalRate = null;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = null;
        }

        // Start at initial climb speed; tick-based scheduling will ramp up through altitude bands
        double initialSpeed = CapToLiftoffLimit(ctx, AircraftPerformance.InitialClimbSpeed(ctx.AircraftType, ctx.Category));
        ctx.Targets.TargetSpeed = initialSpeed;

        // Radar vectors SID: fly published heading, defer nav route until handoff + 5s.
        // The heading is actively held each tick; nav route is NOT loaded yet so
        // FlightPhysics won't override the heading. RvSidHoldRunwayHeading covers the
        // degradation case where the published vectors heading is unavailable (CIFP miss):
        // hold runway heading and await vectors instead of navigating direct to the first fix.
        bool isRvSid = (SidDepartureHeadingMagnetic.HasValue && (DepartureRoute is { Count: > 0 })) || RvSidHoldRunwayHeading;
        if (isRvSid)
        {
            _rvSidActive = true;
        }

        // Typed-leg SID needs an assigned runway to anchor the TERPS gate; without one
        // (e.g. cleared present position) fall back to the flat direct-to-fix route.
        _proceduralDeparture = DepartureProcedureLegs is { Count: > 0 } && ctx.Runway is not null;

        // Defer the assigned departure turn until the aircraft reaches a safe minimum altitude.
        // VFR additionally waits until past the DER (AIM 4-3-3, FIG 4-3-2 Key), using
        // pattern altitude − 300 ft; IFR uses field elevation + 400 ft with no lateral past-DER
        // requirement (TERPS criterion — AIM 5-2-9.e.1 / 7110.65 5-8-3 NOTE assume a climb to
        // 400 ft above DER before the initial turn). RV SIDs with a CA/track leg before the VM leg
        // also defer the vectors heading until that gate (runway heading until ~400 ft AGL).
        bool rvDeferVectorsHeading = isRvSid && RvSidDeferHeadingUntilMinAlt && ctx.Runway is not null;
        bool deferTurn = ctx.Runway is not null && (DepartureRequiresTurn() || rvDeferVectorsHeading || _proceduralDeparture);
        ArmTurnGate(ctx);
        if (deferTurn)
        {
            _deferredTurnApplied = false;
            if (rvDeferVectorsHeading || _proceduralDeparture)
            {
                ctx.Targets.TargetTrueHeading = _runwayHeading;
            }
            else if (isRvSid)
            {
                ctx.Targets.TargetTrueHeading = _departureHeading;
            }
        }
        else if (!isRvSid)
        {
            // No runway info or a non-turning departure: apply heading + nav immediately.
            _deferredTurnApplied = true;
            ApplyDepartureTurn(ctx);
        }
        else
        {
            _deferredTurnApplied = true;
            ctx.Targets.TargetTrueHeading = _departureHeading;
        }

        // Activate SID procedure state (via mode ON by default for departures)
        if (DepartureSidId is not null)
        {
            ctx.Aircraft.Procedure.ActiveSidId = DepartureSidId;
            ctx.Aircraft.Procedure.SidViaMode = true;
            ctx.Aircraft.Procedure.LastCrossedPublishedSpeedKts = null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.InitialClimbStartedTargetAltFtSpeedKts(
                ctx.Aircraft.Callsign,
                _targetAltitude,
                initialSpeed,
                DepartureSidId ?? "none",
                DepartureRoute.Count
            );
        }
    }

    /// <summary>
    /// Arms the departure turn gate for every departure with a runway, turning or not: the deferred turn waits on it, and so
    /// does a direct queued beside the takeoff clearance (<see cref="BlockTriggerType.AfterDepartureTurnGate"/>). VFR uses
    /// pattern altitude - 300 ft and the departure end (AIM 4-3-3, FIG 4-3-2 Key); IFR uses field elevation + 400 ft
    /// (TERPS: AIM 5-2-9.e.1 / 7110.65 5-8-3 NOTE). No runway: no gate.
    /// </summary>
    private void ArmTurnGate(PhaseContext ctx)
    {
        if (ctx.Runway is not { } runway)
        {
            return;
        }

        _runwayDerLat = runway.EndLatitude;
        _runwayDerLon = runway.EndLongitude;
        _runwayHeading = runway.TrueHeading;
        _turnGateAltitude = IsVfr
            ? _fieldElevation + CategoryPerformance.PatternAltitudeAgl(ctx.Category) - VfrPatternAltMarginFt
            : _fieldElevation + IfrTurnAglFloor;
    }

    /// <summary>
    /// The departure turn gate has passed: at or above <see cref="TurnGateAltitude"/>, and for VFR past the departure end of
    /// the runway. VFR pattern departures commence the crosswind turn beyond the departure end (AIM 4-3-3, FIG 4-3-2 Key). IFR DP/ODP/SID
    /// departures impose no lateral past-DER requirement: the turn begins on reaching 400 ft above field elevation regardless
    /// of position over the runway (AIM 5-2-9.e.1; 7110.65 5-8-3 NOTE — TERPS assumes a climb to 400 ft above DER before the
    /// initial turn); requiring past-DER on IFR delayed the turn well past 400 ft AGL on long runways. False with
    /// no gate. The one test for the deferred turn and for a direct queued beside the takeoff clearance.
    /// </summary>
    public bool TurnGateReached(AircraftState aircraft) =>
        (_turnGateAltitude is { } gate) && (aircraft.Altitude >= gate) && (!IsVfr || IsPastDer(aircraft));

    /// <summary>The aircraft is past the runway's departure end, along the runway's course.</summary>
    private bool IsPastDer(AircraftState aircraft) => RunwayDepartureEnd.IsPassedBy(aircraft.Position);

    /// <summary>The runway's departure end and course, from the values <see cref="ArmTurnGate"/> armed.</summary>
    private DepartureEnd RunwayDepartureEnd => new(new LatLon(_runwayDerLat, _runwayDerLon), _runwayHeading);

    /// <summary>
    /// The runway's departure end a VFR departure's turn gate waits to pass (AIM 4-3-3, FIG 4-3-2 Key); null for IFR, which
    /// has no lateral requirement, and with no gate armed.
    /// </summary>
    public DepartureEnd? VfrDepartureEnd => (IsVfr && (_turnGateAltitude is not null)) ? RunwayDepartureEnd : null;

    public override bool OnTick(PhaseContext ctx)
    {
        // Radar vectors SID: hold published heading while tower owns the track.
        // After handoff to a different TCP, continue heading for 5s then turn to first fix.
        if (_rvSidActive)
        {
            UpdateRvSidHeadingHold(ctx);
        }

        // Departure turn deferral: apply heading/nav route once the turn gate passes
        if (!_deferredTurnApplied)
        {
            if (TurnGateReached(ctx.Aircraft))
            {
                _deferredTurnApplied = true;
                if (_proceduralDeparture)
                {
                    SpawnDepartureProcedure(ctx);
                    return true;
                }
                ApplyDepartureTurn(ctx);
            }
        }

        // Update speed target based on current altitude band, under the obstacle departure speed limit held from liftoff
        HoldSpeedLimitFromLiftoff(ctx);
        double appropriateSpeed = CapToLiftoffLimit(
            ctx,
            AircraftPerformance.DefaultSpeed(ctx.AircraftType, ctx.Category, ctx.Aircraft.Altitude, ctx.Targets.TargetAltitude)
        );
        if (ctx.Targets.TargetSpeed is null && Math.Abs(ctx.Aircraft.IndicatedAirspeed - appropriateSpeed) > 5)
        {
            ctx.Targets.TargetSpeed = appropriateSpeed;
        }

        // RV SID hold must persist until ATC hands off comms. Without an explicit
        // CTO-assigned altitude, the heading-met + null-altitude-gate combination
        // would otherwise let the phase exit on the very tick the deferred turn
        // fires (heading just snapped to the VM heading), stopping the heading
        // hold and leaving FlightPhysics to chase whatever route fixes were
        // loaded behind it. While _rvSidActive is true, only UpdateRvSidHeadingHold
        // can release the phase (by flipping _rvSidActive to false after the
        // post-handoff delay).
        TrueHeading? headingTarget = _rvSidActive && !_deferredTurnApplied && RvSidDeferHeadingUntilMinAlt ? _runwayHeading : _departureHeading;
        bool headingDone = _rvSidActive || headingTarget is null || ctx.Aircraft.TrueHeading.AbsAngleTo(headingTarget.Value) < HeadingToleranceDeg;

        bool altitudeDone = _phaseCompletionAltitude is null || ctx.Aircraft.Altitude >= _phaseCompletionAltitude.Value;

        bool complete;
        if (_proceduralDeparture)
        {
            // Only the TERPS-gate hand-off to DepartureProcedurePhase (return true above) ends this phase.
            complete = false;
        }
        else if (_rvSidActive)
        {
            complete = false;
        }
        else if (_departureHeading is not null || _phaseCompletionAltitude is not null)
        {
            complete = headingDone && altitudeDone;
        }
        else
        {
            complete = ctx.Aircraft.Altitude >= _selfClearAltitude;
        }

        if (complete)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.InitialClimbPhaseCompleteHdgAltFt(
                    ctx.Aircraft.Callsign,
                    _departureHeading?.Degrees.ToString("F0", CultureInfo.InvariantCulture) ?? "n/a",
                    ctx.Aircraft.Altitude,
                    ctx.Aircraft.IndicatedAirspeed
                );
            }
        }

        return complete;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Altitude, speed, and lateral (heading/direct) instructions are all
        // additive: they update the corresponding control targets without
        // tearing down the climb. The CTO-assigned altitude continues to
        // drive the phase until reached; heading and route amendments take
        // effect immediately just as a controller would expect during the
        // initial climb after takeoff. OnCommandAccepted releases the RV SID
        // heading hold and the deferred-turn gate when needed so the phase's
        // own state machines don't clobber the controller's instruction.
        if (IsAdditiveAirborneAdjustment(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        // A crossing restriction stamps the pending departure route while a handover will load it; with none pending it
        // clears the phase, so a heading departure's crossing cannot leave the phase waiting on its heading.
        if (cmd == CanonicalCommandType.CrossFix)
        {
            return PendingRoute is not null ? CommandAcceptance.Allowed : CommandAcceptance.ClearsPhase;
        }

        return cmd switch
        {
            CanonicalCommandType.DirectTo
            or CanonicalCommandType.AppendDirectTo
            or CanonicalCommandType.TurnLeftDirectTo
            or CanonicalCommandType.TurnRightDirectTo
            or CanonicalCommandType.ForceDirectTo
            or CanonicalCommandType.AppendForceDirectTo
            or CanonicalCommandType.OnCourse
            or CanonicalCommandType.FlyHeading
            or CanonicalCommandType.TurnLeft
            or CanonicalCommandType.TurnRight
            or CanonicalCommandType.RelativeLeft
            or CanonicalCommandType.RelativeRight
            or CanonicalCommandType.FlyPresentHeading
            or CanonicalCommandType.ForceHeading
            // The pilot keeps flying the departure; the climb via retargets the climb.
            or CanonicalCommandType.ClimbVia => CommandAcceptance.Allowed,
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    /// <summary>
    /// A proceed on course (<c>OC</c>) on the SID with no vector while the departure route is still pending: the aircraft is
    /// already on course, so the next <see cref="OnCommandAccepted"/> of it keeps the turn gate and the pending route.
    /// </summary>
    public bool TryKeepOnCourse()
    {
        _onCourseKept = PendingRoute is not null;
        return _onCourseKept;
    }

    private bool _onCourseKept;

    /// <summary>
    /// OC with the departure route pending: below the turn gate the gate stays and loads the route when it is reached. A
    /// radar-vectors SID's heading hold ends, as its hand-off would end it, and the departure route loads now when the gate
    /// is behind; the SID stays.
    /// </summary>
    private void KeepOnCourse(PhaseContext ctx)
    {
        if (!_rvSidActive)
        {
            return;
        }

        _rvSidActive = false;
        if (_deferredTurnApplied)
        {
            SetupDepartureNavigation(ctx);
        }
    }

    public override void OnCommandAccepted(CanonicalCommandType cmd, PhaseContext ctx)
    {
        _odpSpeedCeiling.OnCommandAccepted(cmd);
        bool keptOnCourse = (cmd == CanonicalCommandType.OnCourse) && _onCourseKept;
        _onCourseKept = false;
        if (keptOnCourse)
        {
            KeepOnCourse(ctx);
            return;
        }

        // Heading and direct-to commands update Targets without clearing the phase.
        // If the RV SID heading hold or deferred-turn gate is still active, OnTick
        // would re-apply the published hold heading every tick (and _rvSidActive
        // forces complete=false), leaving the aircraft stuck in InitialClimb while
        // FlightPhysics steers along the controller's amended route.
        bool releasesRvSidHold =
            cmd
            is CanonicalCommandType.FlyHeading
                or CanonicalCommandType.TurnLeft
                or CanonicalCommandType.TurnRight
                or CanonicalCommandType.RelativeLeft
                or CanonicalCommandType.RelativeRight
                or CanonicalCommandType.FlyPresentHeading
                or CanonicalCommandType.ForceHeading
                or CanonicalCommandType.DirectTo
                or CanonicalCommandType.AppendDirectTo
                or CanonicalCommandType.ForceDirectTo
                or CanonicalCommandType.AppendForceDirectTo
                or CanonicalCommandType.TurnLeftDirectTo
                or CanonicalCommandType.TurnRightDirectTo
                or CanonicalCommandType.OnCourse;

        if (releasesRvSidHold)
        {
            // The instruction replaces the departure route the hold was waiting to load: that route is abandoned, so the
            // speed reverts a crossing left on it apply now, as on any fix a route change drops.
            List<NavigationTarget>? abandoned = PendingRoute;
            _rvSidActive = false;
            _deferredTurnApplied = true;
            _vectoredOffDeparture = true;
            // A vector cancels the obstacle departure, and its speed limit with it.
            _odpSpeedCeiling.Cancel(ctx);
            ApplyAbandonedReverts(ctx, abandoned);
        }
    }

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        // Clear any directional bias the departure set (RelativeTurnDeparture /
        // FlyHeadingDeparture / DirectFixDeparture with direction). The phase
        // exits at HeadingToleranceDeg=1.0°, but UpdateHeading's snap that
        // normally clears PreferredTurnDirection requires <0.5°, so the bias
        // commonly survives phase exit. A queued DCT (or any subsequent
        // navigation) would then inherit the stale direction and turn the
        // long way around to the next heading.
        ctx.Targets.PreferredTurnDirection = null;

        // Ended short of the departure procedure, which would hold the speed limit on: the limit ends here.
        _odpSpeedCeiling.Release(ctx);

        // Ended with the route still pending (the chain cleared before its handover): the route is abandoned.
        ApplyAbandonedReverts(ctx, PendingRoute);
    }

    private static void ApplyAbandonedReverts(PhaseContext ctx, List<NavigationTarget>? abandoned)
    {
        if (abandoned is null)
        {
            return;
        }

        // Cleared once applied, so no later exit applies them again.
        List<NavigationTarget> holders = NavigationCommandHandler.TakePendingSpeedReverts(abandoned);
        NavigationCommandHandler.ApplyTakenSpeedReverts(ctx.Aircraft, holders);
        foreach (NavigationTarget holder in holders)
        {
            NavigationCommandHandler.ClearSpeedReverts(holder);
        }
    }

    /// <summary>
    /// Whether the departure instruction involves a turn away from runway heading.
    /// DefaultDeparture and RunwayHeadingDeparture stay on runway heading.
    /// </summary>
    private bool DepartureRequiresTurn() => Departure is not (null or DefaultDeparture or RunwayHeadingDeparture);

    /// <summary>
    /// Hand off to <see cref="DepartureProcedurePhase"/> to fly the coded SID legs. Inserted
    /// immediately after this phase so it becomes active when InitialClimb completes at the gate.
    /// </summary>
    private void SpawnDepartureProcedure(PhaseContext ctx)
    {
        var proc = new DepartureProcedurePhase
        {
            Legs = [.. DepartureProcedureLegs!],
            PostRoute = DepartureRoute,
            AssignedAltitude = AssignedAltitude,
            CruiseAltitude = CruiseAltitude,
            SpeedCeilingHold = _odpSpeedCeiling,
        };
        _odpSpeedCeiling = new DepartureProcedurePhase.OdpSpeedCeiling();
        ctx.Aircraft.Phases?.InsertAfterCurrent(proc);
        Log.InitialClimbTERPSGateReachedHandingOff(ctx.Aircraft.Callsign, DepartureProcedureLegs!.Count);
    }

    /// <summary>
    /// Set up navigation route and heading for route-based departures.
    /// Called immediately for IFR, deferred for VFR until DER + altitude conditions met.
    /// </summary>
    private void SetupDepartureNavigation(PhaseContext ctx)
    {
        if (DepartureRoute is { Count: > 0 })
        {
            // The departure route replaces the live one, so the speed reverts the live fixes held apply, as on any route
            // change; the departure route's own fixes are re-added as they are, stamps and reverts included.
            List<NavigationTarget> holders = NavigationCommandHandler.TakePendingSpeedReverts(ctx.Targets.NavigationRoute);
            ctx.Targets.NavigationRoute.Clear();
            foreach (NavigationTarget target in DepartureRoute)
            {
                ctx.Targets.NavigationRoute.Add(target);
            }

            NavigationCommandHandler.ApplyTakenSpeedReverts(ctx.Aircraft, holders);

            // For DirectFixDeparture with a turn direction (TRDCT/TLDCT), pre-set the
            // heading toward the first nav target with the preferred direction. Without
            // this, FlightPhysics.UpdateNavigation clears PreferredTurnDirection on its
            // first tick, losing the controller's turn instruction.
            if (Departure is DirectFixDeparture { Direction: not null } dfd)
            {
                NavigationTarget first = DepartureRoute[0];
                double bearing = GeoMath.BearingTo(ctx.Aircraft.Position, first.Position);
                ctx.Targets.TargetTrueHeading = new TrueHeading(bearing);
                ctx.Targets.PreferredTurnDirection = dfd.Direction;
            }
        }
    }

    /// <summary>
    /// Apply the assigned departure heading, preferred turn direction, and (where
    /// applicable) navigation route. Called once the deferral gates are satisfied
    /// (pattern alt − 300 ft AND past DER for VFR; 400 ft AGL only for IFR), or
    /// immediately on phase start when deferral is not possible (no runway info,
    /// or non-turning departure).
    /// </summary>
    private void ApplyDepartureTurn(PhaseContext ctx)
    {
        if (_departureHeading is not null)
        {
            ctx.Targets.TargetTrueHeading = _departureHeading.Value;
        }

        switch (Departure)
        {
            case RelativeTurnDeparture rel:
                ctx.Targets.PreferredTurnDirection = rel.Direction;
                break;
            case FlyHeadingDeparture fh:
                ctx.Targets.PreferredTurnDirection = fh.Direction;
                break;
        }

        // RV SID: don't load the nav route until handoff. The published procedure
        // is a heading only; the V6 (or other enroute) expansion is the post-vector
        // route that the pilot picks up after the controller hands them off.
        // UpdateRvSidHeadingHold calls SetupDepartureNavigation when _rvSidActive
        // flips to false after the post-handoff delay.
        // A hand-off below the gate already loaded the route (RouteLoadedAtHandoff): loading it again would apply the live
        // fixes' speed reverts early and re-add fixes already flown.
        if (!_rvSidActive && !RouteLoadedAtHandoff)
        {
            SetupDepartureNavigation(ctx);
        }

        LogDepartureTurnApplied(ctx);
    }

    /// <summary>Logs at Debug that the departure turn was applied.</summary>
    private void LogDepartureTurnApplied(PhaseContext ctx)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.InitialClimbDepartureTurnAppliedAltFt(
                ctx.Aircraft.Callsign,
                ctx.Aircraft.Altitude,
                _departureHeading?.Degrees.ToString("F0", CultureInfo.InvariantCulture) ?? "nav",
                IsVfr
            );
        }
    }

    /// <summary>
    /// Manages the RV SID heading hold state machine, keyed off comms transfer rather than
    /// track ownership (the two are independent: a HOO or auto-track does not move comms,
    /// FAA 7110.65 §7-6-13). The aircraft must be transferred to a radar position (<see cref="IsTransferredToRadar"/>: a CT, an FCA
    /// or a call that tunes the pilot away from the student to anything but a tower-cab position) before the heading hold releases:
    /// <list type="bullet">
    ///   <item>Until then (the student still has comms, or the pilot is on a tower-cab position): fly the published heading
    ///   indefinitely. A CT to a tower-cab position (TWR, GND, DEL) never starts the timer.</item>
    ///   <item>Once transferred to a radar position: start the 5s post-handoff timer.</item>
    ///   <item>After 5s: load nav route (pilot has retuned and is now flying the route).</item>
    /// </list>
    /// Any explicit nav/heading command (D, H, etc.) clears the phase via CanAcceptCommand
    /// regardless of this state machine — a trained RPO can issue direct-to-fix without ever
    /// calling for the contact-departure handoff.
    /// </summary>
    private void UpdateRvSidHeadingHold(PhaseContext ctx)
    {
        if (!IsTransferredToRadar(ctx.Aircraft, ctx.StudentPosition))
        {
            // No radar position has comms yet — hold heading, reset any accidental timer.
            _rvSidHandoffElapsed = 0;
            ctx.Targets.TargetTrueHeading = ActiveRvSidHoldHeading();
            return;
        }

        if (_rvSidHandoffElapsed == 0)
        {
            Log.InitialClimbRVSIDCommsHandedOff(ctx.Aircraft.Callsign, RvSidPostHandoffDelaySec);
        }

        _rvSidHandoffElapsed += ctx.DeltaSeconds;

        if (_rvSidHandoffElapsed >= RvSidPostHandoffDelaySec)
        {
            // Timer expired — load nav route and let FlightPhysics take over.
            _rvSidActive = false;
            SetupDepartureNavigation(ctx);
            Log.InitialClimbRVSIDVectoredToFirst(ctx.Aircraft.Callsign, _rvSidHandoffElapsed);
        }
        else
        {
            // Still in post-handoff delay — continue holding heading.
            ctx.Targets.TargetTrueHeading = ActiveRvSidHoldHeading();
        }
    }

    /// <summary>
    /// Whether the pilot has been transferred to a position that vectors the departure: tuned away from the student
    /// (<see cref="AircraftState.IsTunedAwayFrom"/>) to anything but a tower-cab position (TWR, GND or DEL by
    /// <see cref="AtcPositionTypeClassifier"/>): an approach, departure or center position, a sector whose callsign names no type
    /// (a TRACON's <c>NCT_4U</c>), or <see cref="TrackOwner.Elsewhere"/>. A tower-cab position, such as an AI Local the pilot called
    /// or was sent to, never releases the hold, whoever the student is.
    /// </summary>
    private static bool IsTransferredToRadar(AircraftState aircraft, TrackOwner? studentPosition)
    {
        if (!aircraft.IsTunedAwayFrom(studentPosition) || (aircraft.TunedPosition is not { } tuned))
        {
            return false;
        }

        return AtcPositionTypeClassifier.Classify(tuned.Callsign) is not ("TWR" or "GND");
    }

    private TrueHeading? ActiveRvSidHoldHeading()
    {
        if (!_deferredTurnApplied && RvSidDeferHeadingUntilMinAlt)
        {
            return _runwayHeading;
        }

        return _departureHeading;
    }

    private TrueHeading? ResolveDepartureHeading(PhaseContext ctx)
    {
        TrueHeading runwayHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        return Departure switch
        {
            RelativeTurnDeparture rel => rel.Direction == TurnDirection.Right
                ? new TrueHeading(runwayHeading.Degrees + rel.Degrees)
                : new TrueHeading(runwayHeading.Degrees - rel.Degrees),
            FlyHeadingDeparture fh => fh.MagneticHeading.ToTrue(ctx.Aircraft.Declination),
            // Radar vectors SID: fly the heading from the VM/VA leg
            DefaultDeparture when SidDepartureHeadingMagnetic.HasValue => new MagneticHeading(SidDepartureHeadingMagnetic.Value).ToTrue(
                ctx.Aircraft.Declination
            ),
            // Radar vectors SID with no resolvable published heading (CIFP unavailable):
            // fly runway heading and await vectors (FAA 7110.65 5-8-2 "FLY RUNWAY HEADING").
            DefaultDeparture when RvSidHoldRunwayHeading => runwayHeading,
            _ => null,
        };
    }

    private double ResolveTargetAltitude(PhaseContext ctx)
    {
        // A climb via issued before this phase began: its top altitude replaces every altitude below.
        if (FlightPhysics.ClimbViaAltitude(ctx.Aircraft) is { } climbVia)
        {
            return climbVia;
        }

        // 0. Controller-assigned altitude from CM/DM issued during takeoff
        // (stored in Targets.AssignedAltitude by FlightCommandHandler, survives TakeoffPhase)
        if (ctx.Aircraft.Targets.AssignedAltitude is { } targetAssigned)
        {
            return targetAssigned;
        }

        // 1. Explicit altitude from CTO command
        if (AssignedAltitude is { } assigned)
        {
            return assigned;
        }

        // 1b. SID transition published initial altitude (TDLS "maintain" altitude). An IFR departure
        // cleared with no explicit altitude climbs to and maintains its SID's published initial
        // altitude until ATC issues a climb (7110.65 4-3-2). VFR and off-SID departures leave it unset.
        if (!IsVfr && ctx.Aircraft.Procedure.SidInitialAltitudeFt is { } sidInitialAlt)
        {
            return sidInitialAlt;
        }

        // 2. Closed traffic → pattern altitude
        if (Departure is ClosedTrafficDeparture)
        {
            return _fieldElevation + CategoryPerformance.PatternAltitudeAgl(ctx.Category);
        }

        // 3. VFR with filed cruise altitude → cruise altitude
        if (IsVfr && CruiseAltitude > 0)
        {
            return CruiseAltitude;
        }

        // 4. VFR without cruise → pattern altitude
        if (IsVfr)
        {
            return _fieldElevation + CategoryPerformance.PatternAltitudeAgl(ctx.Category);
        }

        // 5. IFR with filed cruise altitude → climb to cruise
        if (CruiseAltitude > 0)
        {
            return CruiseAltitude;
        }

        // 6. IFR without cruise altitude → self-clear at 1500 AGL
        return _fieldElevation + DefaultSelfClearAgl;
    }
}

/// <summary>
/// A runway's departure end and course: the lateral half of the VFR departure turn gate, which commences the turn beyond the
/// departure end (AIM 4-3-3, FIG 4-3-2 Key).
/// </summary>
/// <param name="Point">The departure end of the runway.</param>
/// <param name="Course">The runway's true course.</param>
public readonly record struct DepartureEnd(LatLon Point, TrueHeading Course)
{
    /// <summary>How far past the departure end, along the course, an aircraft must be to have passed it: the end itself.</summary>
    private const double MinDistanceNm = 0.0;

    /// <summary>An aircraft at <paramref name="position"/> is past the departure end, along the runway's course.</summary>
    public bool IsPassedBy(LatLon position) => GeoMath.AlongTrackDistanceNm(position, Point, Course) >= MinDistanceNm;

    /// <summary>The departure end a snapshot wrote, or null when any of its parts is missing.</summary>
    public static DepartureEnd? FromSnapshot(double? lat, double? lon, double? courseDeg) =>
        ((lat is { } la) && (lon is { } lo) && (courseDeg is { } course))
            ? new DepartureEnd(new LatLon(la, lo), TrueHeading.FromSnapshot(course))
            : null;
}

internal static partial class InitialClimbPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[InitialClimb] {Callsign}: started, targetAlt={Alt:F0}ft, speed={Spd:F0}kts, sid={Sid}, route={RouteCount} fixes"
    )]
    internal static partial void InitialClimbStartedTargetAltFtSpeedKts(
        this ILogger logger,
        string callsign,
        double alt,
        double spd,
        string sid,
        int routeCount
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[InitialClimb] {Callsign}: phase complete (hdg={Hdg}, alt={Alt:F0}ft, IAS={Ias:F0}kts)")]
    internal static partial void InitialClimbPhaseCompleteHdgAltFt(this ILogger logger, string callsign, string hdg, double alt, double ias);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[InitialClimb] {Callsign}: TERPS gate reached, handing off to DepartureProcedurePhase ({Count} coded legs)"
    )]
    internal static partial void InitialClimbTERPSGateReachedHandingOff(this ILogger logger, string callsign, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[InitialClimb] {Callsign}: departure turn applied (alt={Alt:F0}ft, hdg={Hdg}, vfr={IsVfr})")]
    internal static partial void InitialClimbDepartureTurnAppliedAltFt(this ILogger logger, string callsign, double alt, string hdg, bool isVfr);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[InitialClimb] {Callsign}: RV SID comms handed off, starting {Delay}s delay before vectoring to route"
    )]
    internal static partial void InitialClimbRVSIDCommsHandedOff(this ILogger logger, string callsign, double delay);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[InitialClimb] {Callsign}: RV SID vectored to first fix after {Elapsed:F1}s post-handoff")]
    internal static partial void InitialClimbRVSIDVectoredToFirst(this ILogger logger, string callsign, double elapsed);
}
