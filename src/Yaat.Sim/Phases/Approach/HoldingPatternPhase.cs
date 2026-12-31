using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// AIM 5-3-8 holding pattern with inbound course, turn direction, leg timing,
/// and automatic entry determination (Direct, Teardrop, Parallel).
/// State machine: Navigate → Entry → Outbound → TurnToInbound → Inbound → TurnToOutbound → repeat.
/// Never self-completes — most RPO commands exit via ClearsPhase; CM/DM/Speed are allowed without exiting — except after
/// <see cref="MaxCircuits"/> laps, or, climbing in the hold (<see cref="ClimbToAltitudeFt"/>), on a crossing of the fix at
/// or above the altitude.
/// </summary>
public sealed class HoldingPatternPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("HoldingPatternPhase");

    private const double ArrivalNm = 0.5;
    private const double HeadingToleranceDeg = 5.0;
    private const double TeardropOffsetDeg = 30.0;

    // AIM 5-3-8(j)(8)(c): when outbound, triple the inbound drift correction.
    private const double TripleDriftFactor = 3.0;
    private const double MinOutboundSeconds = 20.0;
    private const double MaxOutboundSeconds = 300.0;

    // AIM 5-3-8.j.2, TBL 5-3-24 exception 6: a climb in a holding pattern is flown at up to 310 KIAS.
    private const double ClimbHoldSpeedCeilingKts = 310.0;

    // AIM 5-3-8.j.4.a: 1-minute inbound legs at or below 14,000 ft MSL, 1.5 minutes above.
    private const double StandardLegAltitudeFt = 14_000.0;
    private const double StandardLegMinutesLow = 1.0;
    private const double StandardLegMinutesHigh = 1.5;

    public required string FixName { get; init; }
    public required double FixLat { get; init; }
    public required double FixLon { get; init; }
    public required int InboundCourse { get; init; }
    public required double LegLength { get; init; }
    public required bool IsMinuteBased { get; init; }
    public required TurnDirection Direction { get; init; }
    public HoldingEntry? Entry { get; init; }

    /// <summary>
    /// When set, the phase self-completes after this many circuits.
    /// Used for hold-in-lieu of procedure turn (1 circuit).
    /// When null, the hold continues indefinitely (standard behavior).
    /// </summary>
    public int? MaxCircuits { get; init; }

    /// <summary>
    /// True when this hold is an approach's hold-in-lieu of a procedure turn, set by the approach clearance that builds it
    /// (<see cref="ApproachCommandHandler"/>): a segment of the cleared approach. An en-route, published or missed-approach
    /// hold is not one.
    /// </summary>
    public bool IsHoldInLieu { get; init; }

    /// <summary>
    /// True when this hold is the published missed-approach hold an approach clearance builds after its missed-approach
    /// fixes (<see cref="ApproachCommandHandler.BuildMissedApproachPhases"/>): part of the missed approach, not the approach.
    /// </summary>
    public bool IsMissedApproachHold { get; init; }

    /// <summary>
    /// True when the pilot entered this hold on its own over its cleared destination, having reached it on the
    /// clearance-limit direct with no clearance beyond it (<see cref="NavigationTarget.IsClearanceLimitDirect"/>).
    /// </summary>
    public bool IsClearanceLimitHold { get; init; }

    /// <summary>True once the pilot has reported holding at the clearance limit and asked for further clearance.</summary>
    public bool ClearanceLimitReported { get; set; }

    /// <summary>
    /// The altitude a hold-in-lieu of a procedure turn is flown at once the aircraft reaches its fix: the hold leg's published
    /// minimum, whatever crossing the controller gave at the fix, set by the approach clearance that builds the hold
    /// (<see cref="ApproachCommandHandler"/>). The aircraft descends (or climbs) to it in the pattern and holds it until it
    /// leaves inbound (AIM 5-4-9.e: a minimum altitude until established on the inbound course). Null for every other hold,
    /// which leaves the altitude to the aircraft's targets.
    /// </summary>
    public double? HoldAltitudeFt { get; init; }

    /// <summary>
    /// Set for a climb in the holding pattern (an obstacle departure's HA leg): the hold ends on a crossing of the fix at or
    /// above this altitude — arrival at the fix (so an aircraft already that high flies no entry), the return to the fix
    /// that ends a teardrop or parallel entry, or inbound passage; reaching it anywhere else flies on to the fix. The hold
    /// flies no holding speed (AIM 5-3-8.j.2, TBL 5-3-24): the speed ceiling is at most
    /// <see cref="ClimbHoldSpeedCeilingKts"/> while it runs, and the one it found comes back when it ends. Null for every
    /// other hold, which behaves as before.
    /// </summary>
    public double? ClimbToAltitudeFt { get; init; }

    /// <summary>
    /// A climb hold given no leg length: each minute-based outbound leg is timed from the altitude at its start, 1 minute at
    /// or below 14,000 ft MSL and 1.5 above (AIM 5-3-8.j.4.a), in place of <see cref="LegLength"/>. Read only with
    /// <see cref="ClimbToAltitudeFt"/> set and <see cref="IsMinuteBased"/>.
    /// </summary>
    public bool LegTimeByAltitude { get; init; }

    /// <summary>The speed ceiling the climb hold found when it started, put back when it ends; null when there was none.</summary>
    private double? _priorSpeedCeiling;

    /// <summary>
    /// True once the climb hold has set its speed ceiling (<see cref="HoldClimbSpeedCeiling"/>), so only a hold that set
    /// one puts the prior one back: a hold skipped before it started leaves the ceiling alone.
    /// </summary>
    private bool _ceilingHeld;

    private HoldState _state = HoldState.NavigatingToFix;
    private bool _holdingSpeedReductionStarted;
    private HoldingEntry _entry;
    private TrueHeading _outboundHeading;
    private TrueHeading _correctedOutboundHeading;
    private double _legTimerSeconds;
    private int _circuitsCompleted;

    public override string Name => "HoldingPattern";

    /// <summary>
    /// Set on the copy that resumes this hold after a boundary hold, and on a hold installed with
    /// <see cref="EntryFromCourseToFix"/>: the entry is picked from the course to the fix. Read in OnStart only, and both are
    /// started where they are set (InstallHoldingPhase, PhaseRunner.EndHold), so it needs no snapshot field.
    /// </summary>
    private bool _entryFromCourseToFix;

    /// <summary>
    /// Set on a hold installed by a direct to its fix (a direct before the missed approach point to the missed-approach
    /// holding fix, <see cref="CommandDispatcher"/>): its start picks the entry from the bearing to the fix, not the heading
    /// the aircraft has when the hold is installed (AIM 5-3-8.j.3).
    /// </summary>
    internal bool EntryFromCourseToFix
    {
        get => _entryFromCourseToFix;
        init => _entryFromCourseToFix = value;
    }

    /// <summary>The hold's current state (<see cref="HoldState"/>).</summary>
    internal HoldState State => _state;

    /// <summary>
    /// True while the hold flies away from its fix or turns back toward it, not yet established inbound (an entry's outbound
    /// leg, the turn outbound, the outbound leg and the turn inbound), and the fix is at least two standard-rate turn radii
    /// away (r = ground speed / 60π nm). A direct to the fix then turns direct to it and re-enters the hold
    /// (<see cref="ReenterFromPresentPosition"/>); nearer the fix, on the way to it, on an entry's return and inbound it changes
    /// nothing, and the pilot flies on round the hold.
    /// </summary>
    internal bool IsOutboundForReentry(AircraftState aircraft) =>
        (_state is HoldState.EntryOutbound or HoldState.TurnToOutbound or HoldState.Outbound or HoldState.TurnToInbound)
        && (GeoMath.DistanceNm(aircraft.Position, new LatLon(FixLat, FixLon)) >= 2 * aircraft.GroundSpeed / (60 * Math.PI));

    /// <summary>
    /// A direct to the holding fix from the outbound side: the aircraft turns direct to the fix, in <paramref name="turn"/>
    /// when the direct gives one, else, by convention, in the hold's direction (toward the holding side), and re-enters the
    /// hold by the sector rule on the bearing to the fix (AIM 5-3-8.j.3), as a resumed hold picks its entry. The circuits
    /// flown, the circuits allowed and the hold's altitude carry over.
    /// </summary>
    internal void ReenterFromPresentPosition(PhaseContext ctx, TurnDirection? turn)
    {
        var fix = new LatLon(FixLat, FixLon);
        _state = HoldState.NavigatingToFix;
        _entry =
            Entry ?? HoldingEntryCalculator.ComputeEntry(new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, fix)), InboundCourse, Direction);
        ctx.Targets.AssignedMagneticHeading = null;
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(new NavigationTarget { Name = FixName, Position = fix });
        ctx.Targets.ForgetFix(FixName);
        ctx.Targets.PreferredTurnDirection = turn ?? Direction;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.HoldingPatternDirectFromTheOutboundSide(ctx.Aircraft.Callsign, FixName, _entry, turn ?? Direction);
        }
    }

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy of the same hold with no entry given, so its start picks a new entry from the course to the fix, not
    /// the heading the orbit happened to leave; the circuits still owed and the clearance-limit report carry over.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) =>
        HoldResume.RestartWith(
            new HoldingPatternPhase
            {
                _entryFromCourseToFix = true,
                FixName = FixName,
                FixLat = FixLat,
                FixLon = FixLon,
                InboundCourse = InboundCourse,
                LegLength = LegLength,
                IsMinuteBased = IsMinuteBased,
                Direction = Direction,
                MaxCircuits = (MaxCircuits is { } max) ? Math.Max(1, max - _circuitsCompleted) : null,
                IsHoldInLieu = IsHoldInLieu,
                HoldAltitudeFt = HoldAltitudeFt,
                IsMissedApproachHold = IsMissedApproachHold,
                IsClearanceLimitHold = IsClearanceLimitHold,
                ClearanceLimitReported = ClearanceLimitReported,
                _holdingSpeedReductionStarted = _holdingSpeedReductionStarted,
                ClimbToAltitudeFt = ClimbToAltitudeFt,
                LegTimeByAltitude = LegTimeByAltitude,
            }
        );

    public override void OnStart(PhaseContext ctx)
    {
        _outboundHeading = new TrueHeading(InboundCourse + 180);

        // The hold takes the aircraft off its vector. It crosses the holding fix every lap, so the fix is not behind it.
        ctx.Targets.AssignedMagneticHeading = null;
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(new NavigationTarget { Name = FixName, Position = new LatLon(FixLat, FixLon) });
        ctx.Targets.ForgetFix(FixName);

        TrueHeading entryHeading = _entryFromCourseToFix
            ? new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(FixLat, FixLon)))
            : ctx.Aircraft.TrueHeading;
        _entry = Entry ?? HoldingEntryCalculator.ComputeEntry(entryHeading, InboundCourse, Direction);
        HoldClimbSpeedCeiling(ctx);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.HoldingPatternStartedAtInboundEntryMaxCircuits(
                ctx.Aircraft.Callsign,
                FixName,
                InboundCourse,
                Direction,
                _entry,
                MaxCircuits?.ToString(CultureInfo.InvariantCulture) ?? "unlimited"
            );
        }
    }

    /// <summary>A hold that ends on its own, its circuits flown, leaves its fix behind the aircraft (<see cref="RecordFixPassed"/>).</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        RestoreClimbSpeedCeiling(ctx);
        if (endStatus == PhaseStatus.Completed)
        {
            RecordFixPassed(ctx.Aircraft);
        }
    }

    /// <summary>
    /// Records the holding fix as passed (<see cref="ControlTargets.RecordSequencedFix(string)"/>) once the aircraft has
    /// reached it: the hold forgot it when it started, and an aircraft leaving the hold has the fix it flew every lap behind
    /// it. Called when the hold ends on its own (<see cref="OnEnd"/>) and when any command block ends it
    /// (<see cref="CommandDispatcher"/>), except a block holding a CFIX at the holding fix. A hold still on its way to the fix
    /// records nothing: the aircraft has not flown it.
    /// </summary>
    internal void RecordFixPassed(AircraftState aircraft)
    {
        if (_state != HoldState.NavigatingToFix)
        {
            SequenceFix(aircraft);
        }
    }

    private void SequenceFix(AircraftState aircraft)
    {
        aircraft.Targets.RecordSequencedFix(FixName);
        // The live route is the hold's own, at most its fix: nothing is left to fly after the fix until the hold has ended.
        aircraft.Queue.MarkReachedFix(FixName, []);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead lifecycle watchdog for a follow kept on an approach's hold-in-lieu — see ApproachNavigationPhase.OnTick.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        FlyHoldInLieuAltitude(ctx);
        return TickState(ctx);
    }

    /// <summary>Runs the present state's tick; true when the hold ends.</summary>
    private bool TickState(PhaseContext ctx)
    {
        switch (_state)
        {
            case HoldState.NavigatingToFix:
                return TickNavigatingToFix(ctx);
            case HoldState.EntryOutbound:
                TickEntryOutbound(ctx);
                break;
            case HoldState.EntryReturn:
                return TickEntryReturn(ctx);
            case HoldState.TurnToOutbound:
                TickTurnToOutbound(ctx);
                break;
            case HoldState.Outbound:
                TickOutbound(ctx);
                break;
            case HoldState.TurnToInbound:
                TickTurnToInbound(ctx);
                break;
            case HoldState.Inbound:
                return TickInbound(ctx);
        }

        return false;
    }

    /// <summary>
    /// Past the fix, a hold-in-lieu targets its altitude (<see cref="HoldAltitudeFt"/>); a controller's altitude held until
    /// established (<see cref="ApproachAltitudeHold"/>) outranks it. On the way to the fix the targets stay as the approach
    /// left them.
    /// </summary>
    private void FlyHoldInLieuAltitude(PhaseContext ctx)
    {
        if ((HoldAltitudeFt is not { } altitude) || (_state == HoldState.NavigatingToFix) || ApproachAltitudeHold.IsHeld(ctx.Aircraft))
        {
            return;
        }

        ctx.Targets.TargetAltitude = altitude;
    }

    private bool TickNavigatingToFix(PhaseContext ctx)
    {
        ReduceToHoldingSpeedWhenNear(ctx);
        if (!AtFix(ctx))
        {
            return false;
        }

        if (LeavesOnArrival(ctx))
        {
            return true;
        }

        EnterAtHoldingSpeed(ctx);
        ctx.Targets.NavigationRoute.Clear();
        Log.HoldingPatternAtFixEnteringVia(ctx.Aircraft.Callsign, _entry);

        switch (_entry)
        {
            case HoldingEntry.Direct:
                StartTurnToOutbound(ctx);
                break;
            case HoldingEntry.Teardrop:
                StartTeardropOutbound(ctx);
                break;
            case HoldingEntry.Parallel:
                StartParallelOutbound(ctx);
                break;
        }

        return false;
    }

    /// <summary>
    /// The holding-speed reduction near the fix (<see cref="StartHoldingSpeedReductionWhenNear"/>); a climb hold flies none
    /// (AIM 5-3-8.j.2, TBL 5-3-24 exception 6).
    /// </summary>
    private void ReduceToHoldingSpeedWhenNear(PhaseContext ctx)
    {
        if ((ClimbToAltitudeFt is null) && StartHoldingSpeedReductionWhenNear(ctx))
        {
            DecelerateToHoldingSpeed(ctx);
        }
    }

    /// <summary>
    /// At the fix, the holding speed is flown in the pattern: a Mach hold is flown to the fix and ends there, so the holding
    /// speed is not rewritten each tick from the Mach, whether the MACH came before the HOLD or after it. A climb hold keeps
    /// its speed, the Mach and the SMAX (TBL 5-3-24 exception 6).
    /// </summary>
    private void EnterAtHoldingSpeed(PhaseContext ctx)
    {
        if (ClimbToAltitudeFt is not null)
        {
            return;
        }

        Commands.FlightCommandHandler.EndMachHoldAndSpeedMax(ctx.Aircraft);
        DecelerateToHoldingSpeed(ctx);
    }

    /// <summary>True when a climb hold is at or above its altitude (<see cref="ClimbToAltitudeFt"/>).</summary>
    private bool AtOrAboveClimbAltitude(PhaseContext ctx) => (ClimbToAltitudeFt is { } altitude) && (ctx.Aircraft.Altitude >= altitude);

    /// <summary>
    /// A climb hold reaching its fix at or above its altitude on the way to it ends there with no entry flown, the fix
    /// passed.
    /// </summary>
    private bool LeavesOnArrival(PhaseContext ctx)
    {
        if (!AtOrAboveClimbAltitude(ctx))
        {
            return false;
        }

        ctx.Targets.NavigationRoute.Clear();
        SequenceFix(ctx.Aircraft);
        Log.HoldingPatternReachedAtOrAboveFt(ctx.Aircraft.Callsign, FixName, ClimbToAltitudeFt);

        return true;
    }

    /// <summary>A climb hold crossing its fix in the pattern (an entry's return, inbound passage) at or above its altitude ends.</summary>
    private bool LeavesOnClimbCrossing(PhaseContext ctx)
    {
        if (!AtOrAboveClimbAltitude(ctx))
        {
            return false;
        }

        ctx.Targets.NavigationRoute.Clear();
        Log.HoldingPatternCrossedAtFtLeavingThe(ctx.Aircraft.Callsign, FixName, ctx.Aircraft.Altitude);

        return true;
    }

    /// <summary>A climb hold's speed ceiling: the one it found, capped at <see cref="ClimbHoldSpeedCeilingKts"/>.</summary>
    private static double ClimbSpeedCeiling(double? prior) => Math.Min(prior ?? ClimbHoldSpeedCeilingKts, ClimbHoldSpeedCeilingKts);

    /// <summary>A climb hold saves the speed ceiling it finds and flies under min(it, 310 KIAS) (TBL 5-3-24 exception 6).</summary>
    private void HoldClimbSpeedCeiling(PhaseContext ctx)
    {
        if (ClimbToAltitudeFt is null)
        {
            return;
        }

        _priorSpeedCeiling = ctx.Targets.SpeedCeiling;
        ctx.Targets.SpeedCeiling = ClimbSpeedCeiling(_priorSpeedCeiling);
        _ceilingHeld = true;
    }

    /// <summary>
    /// A climb hold, however it ends, puts back the speed ceiling it found, unless something has set another since: that one
    /// stands.
    /// </summary>
    private void RestoreClimbSpeedCeiling(PhaseContext ctx)
    {
        if ((!_ceilingHeld) || (ctx.Targets.SpeedCeiling != ClimbSpeedCeiling(_priorSpeedCeiling)))
        {
            return;
        }

        ctx.Targets.SpeedCeiling = _priorSpeedCeiling;
        _ceilingHeld = false;
    }

    /// <summary>
    /// The minutes of a minute-based leg: <see cref="LegLength"/>, or for a climb hold timed by altitude
    /// (<see cref="LegTimeByAltitude"/>) the standard for the present altitude (AIM 5-3-8.j.4.a).
    /// </summary>
    private double LegMinutes(PhaseContext ctx)
    {
        if ((ClimbToAltitudeFt is null) || (!LegTimeByAltitude))
        {
            return LegLength;
        }

        return (ctx.Aircraft.Altitude <= StandardLegAltitudeFt) ? StandardLegMinutesLow : StandardLegMinutesHigh;
    }

    private void TickEntryOutbound(PhaseContext ctx)
    {
        _legTimerSeconds -= ctx.DeltaSeconds;
        if (_legTimerSeconds <= 0)
        {
            StartEntryReturn(ctx);
        }
    }

    private bool TickEntryReturn(PhaseContext ctx)
    {
        if (!AtFix(ctx))
        {
            return false;
        }

        if (LeavesOnClimbCrossing(ctx))
        {
            return true;
        }

        ctx.Targets.NavigationRoute.Clear();
        StartTurnToOutbound(ctx);
        return false;
    }

    private void TickTurnToOutbound(PhaseContext ctx)
    {
        if (IsHeadingClose(ctx.Aircraft.TrueHeading.Degrees, _correctedOutboundHeading.Degrees))
        {
            StartOutbound(ctx);
        }
    }

    private void TickOutbound(PhaseContext ctx)
    {
        if (IsMinuteBased)
        {
            _legTimerSeconds -= ctx.DeltaSeconds;
            if (_legTimerSeconds <= 0)
            {
                StartTurnToInbound(ctx);
            }
        }
        else
        {
            double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat, FixLon));
            if (dist >= LegLength)
            {
                StartTurnToInbound(ctx);
            }
        }
    }

    /// <summary>
    /// Turns inbound in the hold's direction toward the course-to-fix heading (<see cref="InboundHeading"/>), retargeted as
    /// the aircraft closes on the inbound course, and hands over to the inbound leg once the heading is within
    /// <see cref="HeadingToleranceDeg"/> of it.
    /// </summary>
    private void TickTurnToInbound(PhaseContext ctx)
    {
        TrueHeading inboundHeading = InboundHeading(ctx);
        if (IsHeadingClose(ctx.Aircraft.TrueHeading.Degrees, inboundHeading.Degrees))
        {
            StartInbound(ctx);
            return;
        }

        ctx.Targets.TargetTrueHeading = inboundHeading;
    }

    /// <summary>
    /// The physics flies the inbound leg as a course-to-fix leg (<see cref="StartInbound"/>); the phase starts the fix-end
    /// turn at fix passage along the inbound course (<see cref="FlightPhysics.PassedFixAlongCourse"/>; AIM 5-3-8.g, j.4(b),
    /// j.7(a)(2)), the rule the physics sequences the fix by.
    /// </summary>
    private bool TickInbound(PhaseContext ctx)
    {
        if (FlightPhysics.PassedFixAlongCourse(ctx.Aircraft, new LatLon(FixLat, FixLon), new TrueHeading(InboundCourse)))
        {
            _circuitsCompleted++;
            Log.HoldingPatternCircuitComplete(ctx.Aircraft.Callsign, _circuitsCompleted);

            if (LeavesAfterCircuit(ctx))
            {
                return true;
            }

            ctx.Targets.NavigationRoute.Clear();
            StartTurnToOutbound(ctx);
        }

        return false;
    }

    /// <summary>At inbound passage, the hold ends on a climb hold's crossing at or above its altitude, or its last circuit.</summary>
    private bool LeavesAfterCircuit(PhaseContext ctx)
    {
        if (LeavesOnClimbCrossing(ctx))
        {
            return true;
        }

        if ((MaxCircuits is not { } max) || (_circuitsCompleted < max))
        {
            return false;
        }

        ctx.Targets.NavigationRoute.Clear();
        Log.HoldingPatternMaxCircuitsReachedExiting(ctx.Aircraft.Callsign);

        return true;
    }

    private void StartTeardropOutbound(PhaseContext ctx)
    {
        _state = HoldState.EntryOutbound;
        _legTimerSeconds = GetLegTimerSeconds(ctx);

        double offset = Direction == TurnDirection.Right ? -TeardropOffsetDeg : TeardropOffsetDeg;
        var teardropHeading = new TrueHeading(_outboundHeading.Degrees + offset);

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.TargetTrueHeading = teardropHeading;
        ctx.Targets.PreferredTurnDirection = null;
    }

    private void StartParallelOutbound(PhaseContext ctx)
    {
        _state = HoldState.EntryOutbound;
        _legTimerSeconds = GetLegTimerSeconds(ctx);

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.TargetTrueHeading = _outboundHeading;
        ctx.Targets.PreferredTurnDirection = null;
    }

    private void StartEntryReturn(PhaseContext ctx)
    {
        _state = HoldState.EntryReturn;

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(new NavigationTarget { Name = FixName, Position = new LatLon(FixLat, FixLon) });

        if (_entry == HoldingEntry.Parallel)
        {
            ctx.Targets.PreferredTurnDirection = Direction;
        }
    }

    private void StartTurnToOutbound(PhaseContext ctx)
    {
        _state = HoldState.TurnToOutbound;
        _correctedOutboundHeading = ComputeOutboundHeading(ctx);
        ctx.Targets.TargetTrueHeading = _correctedOutboundHeading;
        ctx.Targets.PreferredTurnDirection = Direction;
    }

    private void StartOutbound(PhaseContext ctx)
    {
        _state = HoldState.Outbound;
        _legTimerSeconds = ComputeOutboundSeconds(ctx);
        ctx.Targets.TargetTrueHeading = _correctedOutboundHeading;
        ctx.Targets.PreferredTurnDirection = null;
    }

    private void StartTurnToInbound(PhaseContext ctx)
    {
        _state = HoldState.TurnToInbound;
        ctx.Targets.TargetTrueHeading = InboundHeading(ctx);
        ctx.Targets.PreferredTurnDirection = Direction;
    }

    /// <summary>
    /// Puts the holding fix back on the route as a course-to-fix leg (<see cref="NavigationTarget.InboundCourseTrueDeg"/>):
    /// the physics tracks the inbound course into the fix, wind-corrected, and the fix stays the route's next fix for lap
    /// sequencing, AT-fix triggers, the route overlay and the datablock. The turn inbound's direction is dropped, so a
    /// course correction across the present heading takes the short way.
    /// </summary>
    private void StartInbound(PhaseContext ctx)
    {
        _state = HoldState.Inbound;

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = FixName,
                Position = new LatLon(FixLat, FixLon),
                InboundCourseTrueDeg = InboundCourse,
            }
        );
        ctx.Targets.PreferredTurnDirection = null;
    }

    /// <summary>
    /// The heading that tracks the inbound course to the fix, wind-corrected (AIM 5-3-8.j.3(a)-(b), j.4(a), j.8(c)): the same
    /// course-to-fix steering the physics flies the inbound leg with (<see cref="FlightPhysics.CourseToFixHeading"/>).
    /// </summary>
    private TrueHeading InboundHeading(PhaseContext ctx) =>
        FlightPhysics.CourseToFixHeading(
            ctx.Aircraft,
            new LatLon(FixLat, FixLon),
            new TrueHeading(InboundCourse),
            ctx.Weather,
            ctx.ScenarioElapsedSeconds
        );

    /// <summary>Entry leg timer (teardrop / parallel): nominal leg length, no wind adjustment.</summary>
    private double GetLegTimerSeconds(PhaseContext ctx)
    {
        if (IsMinuteBased)
        {
            return LegMinutes(ctx) * 60.0;
        }

        // Distance-based: estimate time from current speed.
        double speedNmPerSec = ctx.Aircraft.GroundSpeed / 3600.0;
        return speedNmPerSec > 0 ? LegLength / speedNmPerSec : 60.0;
    }

    /// <summary>
    /// Standard outbound leg timer with wind compensation (AIM 5-3-8).
    /// Predictive: computes the outbound time needed so that the resulting inbound ground distance
    /// equals the target inbound duration at current inbound groundspeed.
    /// Distance-based holds are unchanged (distance determines the outbound endpoint).
    /// </summary>
    private double ComputeOutboundSeconds(PhaseContext ctx)
    {
        if (!IsMinuteBased)
        {
            double speedNmPerSec = ctx.Aircraft.GroundSpeed / 3600.0;
            return speedNmPerSec > 0 ? LegLength / speedNmPerSec : 60.0;
        }

        double legMinutes = LegMinutes(ctx);
        double targetInboundSeconds = legMinutes * 60.0;

        if (ctx.Weather is null)
        {
            return targetInboundSeconds;
        }

        double tas = WindInterpolator.IasToTas(ctx.Aircraft.IndicatedAirspeed, ctx.Aircraft.Altitude);
        if (tas <= 0)
        {
            return targetInboundSeconds;
        }

        WindAtAltitude wind = WindAtAircraft(ctx, ctx.Weather);
        if (wind.SpeedKts <= 0)
        {
            return targetInboundSeconds;
        }

        // Positive headwind = wind opposing inbound direction = reduces inbound groundspeed.
        const double DegToRad = Math.PI / 180.0;
        double headwindInbound = wind.SpeedKts * Math.Cos((wind.DirectionDeg - InboundCourse) * DegToRad);
        double gsInbound = Math.Max(tas - headwindInbound, 1.0);

        // Outbound course is the reciprocal: what was a headwind inbound is a tailwind outbound.
        double gsOutbound = Math.Max(tas + headwindInbound, 1.0);

        // Distance covered at inbound groundspeed during the target inbound time.
        double inboundDistanceNm = gsInbound * (legMinutes / 60.0);

        // Time to cover that same distance at outbound groundspeed.
        double outboundSeconds = (inboundDistanceNm / gsOutbound) * 3600.0;

        return Math.Clamp(outboundSeconds, MinOutboundSeconds, MaxOutboundSeconds);
    }

    /// <summary>
    /// Computes the outbound heading with AIM 5-3-8(j)(8)(c) triple-drift correction.
    /// Applies 3× the inbound WCA in the opposite sense to pre-compensate for crosswind
    /// on the outbound leg, so the inbound track stays close to the inbound course.
    /// </summary>
    private TrueHeading ComputeOutboundHeading(PhaseContext ctx)
    {
        if (ctx.Weather is null)
        {
            return _outboundHeading;
        }

        // Triple-drift outbound: subtract 3× the inbound WCA from the outbound heading
        // (correcting in the opposite sense, tripled — AIM 5-3-8(j)(8)(c)).
        double inboundWca = FlightPhysics.WindCorrectionAngleDeg(ctx.Aircraft, ctx.Weather, InboundCourse, ctx.ScenarioElapsedSeconds);
        return new TrueHeading(_outboundHeading.Degrees - (TripleDriftFactor * inboundWca));
    }

    /// <summary>
    /// The wind at the aircraft's position and altitude. Its cached declination turns a gridded wind magnetic, but in weather whose
    /// directions are true (<see cref="WeatherProfile.WindDirectionsAreTrue"/>) it stays true.
    /// </summary>
    private static WindAtAltitude WindAtAircraft(PhaseContext ctx, WeatherProfile weather) =>
        WindInterpolator.GetWindAt(
            weather,
            new WindSamplePoint(ctx.Aircraft.Position, ctx.Aircraft.Declination),
            ctx.Aircraft.Altitude,
            ctx.ScenarioElapsedSeconds,
            WindVariation.PhaseSecondsFor(ctx.Aircraft.Callsign)
        );

    private bool AtFix(PhaseContext ctx) => GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat, FixLon)) < ArrivalNm;

    /// <summary>
    /// Starts the reduction to the holding speed within <see cref="FlightPhysics.ClearanceLimitSlowdownMinutes"/> of the
    /// fix (AIM 5-3-8.d). A Mach hold and SMAX end here rather than at the fix, so nothing rewrites the target speed from
    /// them while the aircraft slows. True once it has started, so the caller lowers the target every tick after, as a
    /// descent brings the holding maximum for the aircraft's altitude down.
    /// </summary>
    private bool StartHoldingSpeedReductionWhenNear(PhaseContext ctx)
    {
        if (_holdingSpeedReductionStarted)
        {
            return true;
        }

        // AIM 5-3-8.d is the rule used here: the reduction starts 3 minutes from the clearance limit, so the aircraft
        // crosses it at or below the maximum holding airspeed. AIM 5-3-8.j.8(a) and (e) read as "at holding speed by 3
        // minutes"; 3 minutes out is the lower bound of those readings, so starting here satisfies them too.
        double minutesToFix = FlightPhysics.MinutesTo(ctx.Aircraft, new LatLon(FixLat, FixLon));
        if (minutesToFix > FlightPhysics.ClearanceLimitSlowdownMinutes)
        {
            return false;
        }

        _holdingSpeedReductionStarted = true;
        Commands.FlightCommandHandler.EndMachHoldAndSpeedMax(ctx.Aircraft);
        Log.HoldingPatternMinToReducingToThe(ctx.Aircraft.Callsign, minutesToFix, FixName);

        return true;
    }

    private void DecelerateToHoldingSpeed(PhaseContext ctx)
    {
        double maxHold = HoldingTargetSpeed(ctx);
        if (ctx.Targets.TargetSpeed is null || ctx.Targets.TargetSpeed > maxHold)
        {
            ctx.Targets.TargetSpeed = maxHold;
        }
    }

    /// <summary>
    /// The speed a hold is flown at: the holding maximum (AIM 5-3-8.j) for the lower of the present and the hold altitude
    /// (<see cref="AircraftPerformance.HoldingLimitAltitudeFt"/>), capped by what the aircraft is told or
    /// is already flying. A controller's assignment stands, including one below the maximum; with none, the present IAS
    /// does, since a Mach at high altitude can hold below it. The maximum is a ceiling, never a speed to fly up to, so
    /// the reduction never raises the aircraft's speed.
    /// </summary>
    private double HoldingTargetSpeed(PhaseContext ctx)
    {
        double limitAltitudeFt = AircraftPerformance.HoldingLimitAltitudeFt(ctx.Aircraft, SpeedLimitHoldAltitudeFt(ctx.Aircraft));
        double maxHold = AircraftPerformance.HoldingSpeed(ctx.AircraftType, limitAltitudeFt);
        ControlTargets targets = ctx.Aircraft.Targets;
        if ((targets.HasExplicitSpeedCommand) && (targets.AssignedSpeed is { } assigned))
        {
            return Math.Min(assigned, maxHold);
        }

        return Math.Min(maxHold, ctx.Aircraft.IndicatedAirspeed);
    }

    /// <summary>
    /// The hold's own altitude as the holding speed limit reads it (<see cref="AircraftPerformance.HoldingLimitAltitudeFt"/>):
    /// <see cref="HoldAltitudeFt"/>, except while a controller's altitude is held until established
    /// (<see cref="ApproachAltitudeHold.IsHeld"/>), which outranks it, so the hold is flown at the controller's altitude and
    /// none of its own is given.
    /// </summary>
    internal double? SpeedLimitHoldAltitudeFt(AircraftState aircraft) => ApproachAltitudeHold.IsHeld(aircraft) ? null : HoldAltitudeFt;

    private static bool IsHeadingClose(double current, double target)
    {
        double diff = ((current - target) % 360 + 360) % 360;
        if (diff > 180)
        {
            diff = 360 - diff;
        }

        return diff < HeadingToleranceDeg;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Holding manages only the lateral pattern. Altitude and speed adjustments
        // are additive — they retarget without breaking the hold. A hold-in-lieu of a
        // procedure turn is part of the approach, which FOLLOW, a landing or option clearance
        // and a runway exit keep (the dispatcher only records the lead; the others only set
        // what happens at the runway); any other hold is cleared by them.
        bool keptByApproachHold = (cmd == CanonicalCommandType.Follow) || IsLandingClearanceOrExitCommand(cmd);
        if (IsAdditiveAirborneAdjustment(cmd) || (keptByApproachHold && IsHoldInLieu))
        {
            return CommandAcceptance.Allowed;
        }

        // A plain hold ends on OC, exiting direct from present position; a hold-in-lieu is the approach and keeps it.
        return ((cmd == CanonicalCommandType.OnCourse) && IsHoldInLieu) ? OnCourseOnApproach : CommandAcceptance.ClearsPhase;
    }

    public override PhaseDto ToSnapshot() =>
        new HoldingPatternPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FixName = FixName,
            FixLat = FixLat,
            FixLon = FixLon,
            InboundCourse = InboundCourse,
            LegLength = LegLength,
            IsMinuteBased = IsMinuteBased,
            Direction = (int)Direction,
            Entry = Entry is { } e ? (int)e : null,
            MaxCircuits = MaxCircuits,
            IsHoldInLieu = IsHoldInLieu,
            HoldAltitudeFt = HoldAltitudeFt,
            IsMissedApproachHold = IsMissedApproachHold,
            IsClearanceLimitHold = IsClearanceLimitHold,
            ClearanceLimitReported = ClearanceLimitReported,
            SpeedReductionStarted = _holdingSpeedReductionStarted,
            State = (int)_state,
            ResolvedEntry = (int)_entry,
            OutboundHeadingDeg = _outboundHeading.Degrees,
            CorrectedOutboundHeadingDeg = _correctedOutboundHeading.Degrees,
            LegTimerSeconds = _legTimerSeconds,
            CircuitsCompleted = _circuitsCompleted,
            ClimbToAltitudeFt = ClimbToAltitudeFt,
            LegTimeByAltitude = LegTimeByAltitude,
            PriorSpeedCeilingKts = _priorSpeedCeiling,
            SpeedCeilingHeld = _ceilingHeld,
        };

    public static HoldingPatternPhase FromSnapshot(HoldingPatternPhaseDto dto)
    {
        var phase = new HoldingPatternPhase
        {
            FixName = dto.FixName,
            FixLat = dto.FixLat,
            FixLon = dto.FixLon,
            InboundCourse = dto.InboundCourse,
            LegLength = dto.LegLength,
            IsMinuteBased = dto.IsMinuteBased,
            Direction = (TurnDirection)dto.Direction,
            Entry = dto.Entry is { } entry ? (HoldingEntry)entry : null,
            MaxCircuits = dto.MaxCircuits,
            IsHoldInLieu = dto.IsHoldInLieu,
            HoldAltitudeFt = dto.HoldAltitudeFt,
            IsMissedApproachHold = dto.IsMissedApproachHold,
            IsClearanceLimitHold = dto.IsClearanceLimitHold,
            ClearanceLimitReported = dto.ClearanceLimitReported,
            _holdingSpeedReductionStarted = dto.SpeedReductionStarted,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _state = (HoldState)dto.State,
            _entry = (HoldingEntry)dto.ResolvedEntry,
            _outboundHeading = TrueHeading.FromSnapshot(dto.OutboundHeadingDeg),
            _correctedOutboundHeading = TrueHeading.FromSnapshot(dto.CorrectedOutboundHeadingDeg),
            _legTimerSeconds = dto.LegTimerSeconds,
            _circuitsCompleted = dto.CircuitsCompleted,
            ClimbToAltitudeFt = dto.ClimbToAltitudeFt,
            LegTimeByAltitude = dto.LegTimeByAltitude,
            _priorSpeedCeiling = dto.PriorSpeedCeilingKts,
            _ceilingHeld = dto.SpeedCeilingHeld,
        };
        return phase;
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];

    /// <summary>The hold's state machine: on the way to the fix, the entry, then the laps.</summary>
    internal enum HoldState
    {
        NavigatingToFix,
        EntryOutbound,
        EntryReturn,
        TurnToOutbound,
        Outbound,
        TurnToInbound,
        Inbound,
    }
}

internal static partial class HoldingPatternPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[HoldingPattern] {Callsign}: direct {Fix} from the outbound side, re-entering via {Entry}, turning {Turn}"
    )]
    internal static partial void HoldingPatternDirectFromTheOutboundSide(
        this ILogger logger,
        string callsign,
        string fix,
        HoldingEntry entry,
        TurnDirection turn
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[HoldingPattern] {Callsign}: started at {Fix}, inbound={Crs:000}, {Dir}, entry={Entry}, maxCircuits={Max}"
    )]
    internal static partial void HoldingPatternStartedAtInboundEntryMaxCircuits(
        this ILogger logger,
        string callsign,
        string fix,
        int crs,
        TurnDirection dir,
        HoldingEntry entry,
        string max
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: at fix, entering via {Entry}")]
    internal static partial void HoldingPatternAtFixEnteringVia(this ILogger logger, string callsign, HoldingEntry entry);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: reached {Fix} at or above {Alt:F0}ft, no hold")]
    internal static partial void HoldingPatternReachedAtOrAboveFt(this ILogger logger, string callsign, string fix, double? alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: crossed {Fix} at {Alt:F0}ft, leaving the hold")]
    internal static partial void HoldingPatternCrossedAtFtLeavingThe(this ILogger logger, string callsign, string fix, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: circuit {N} complete")]
    internal static partial void HoldingPatternCircuitComplete(this ILogger logger, string callsign, int n);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: max circuits reached, exiting")]
    internal static partial void HoldingPatternMaxCircuitsReachedExiting(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[HoldingPattern] {Callsign}: {Minutes:F1} min to {Fix}, reducing to the holding speed")]
    internal static partial void HoldingPatternMinToReducingToThe(this ILogger logger, string callsign, double minutes, string fix);
}
