using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// Navigates the aircraft through an approach procedure's fix sequence
/// (IAF → IF → FAF). Respects altitude/speed restrictions from CIFP legs.
/// Completes when reaching the last fix (typically the FAF), handing off
/// to FinalApproachPhase.
/// </summary>
public sealed class ApproachNavigationPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachNavigationPhase");

    private const double FixArrivalThresholdNm = 0.5;

    private int _currentFixIndex;

    /// <summary>
    /// The most a follower's pre-final spacing lets it fly: latched as the target (or, with none, the airspeed) the first
    /// time spacing runs, replaced by each capped fix speed the phase applies (<see cref="FixSpeedFlown"/>), and dropped under
    /// an explicit ATC speed so the first spacing tick after it re-latches. For every aircraft, following or not, it is read
    /// as the aircraft's own segment speed when the next fix speed is capped. Null when not latched. Never the previous
    /// tick's spacing output.
    /// </summary>
    private double? _spacingCeilingKts;

    /// <summary>Index into <see cref="Fixes"/> of the fix being flown to; <c>Fixes.Count</c> once every fix is reached.</summary>
    public int CurrentFixIndex => _currentFixIndex;

    /// <summary>Ordered fix sequence to fly (name, lat, lon, altitude, speed).</summary>
    public required IReadOnlyList<ApproachFix> Fixes { get; init; }

    /// <summary>
    /// Set when a procedure turn precedes this phase: the inbound course line it leaves the aircraft on. The
    /// phase then starts at the first fix still ahead of the aircraft on that line, skipping the leading fixes
    /// the turn already took it past (AIM 5-4-9: once established inbound, descend via the remaining step-downs).
    /// Null for every other approach navigation, which starts at the first fix.
    /// </summary>
    public ProcedureTurnInbound? PostTurnJoin { get; init; }

    /// <summary>
    /// True when these fixes are the published missed approach (built by <see cref="ApproachCommandHandler.BuildMissedApproachPhases"/>),
    /// flown away from the runway after a go-around: not a segment of the approach inbound.
    /// </summary>
    public bool IsMissedApproach { get; init; }

    /// <summary>
    /// True for a lead-in a direct to several fixes flies before it rejoins the approach where no published segment is flown
    /// from its fixes: a fix off the cleared procedure, a fix of it from which the direct skips ahead, or any lead-in to a
    /// procedure turn flown first. Its fixes do not release a held altitude, which stands until the aircraft is established
    /// on a published segment (AIM 5-4-6.h.1); with none held, the present altitude is held from the fix sequenced.
    /// </summary>
    public bool KeepsAltitudeHold { get; init; }

    public override string Name => "ApproachNav";

    /// <summary>
    /// Outside the published final approach fix only (<see cref="FinalApproachFix.IsInsidePublishedFaf"/> on the context's
    /// runway): this phase completes at the FAF, so a boundary met inside it is the final approach's to judge. With no
    /// runway in the context it can be suspended, and so can a missed-approach leg, flown away from the runway.
    /// </summary>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx)
    {
        if (IsMissedApproach)
        {
            return true;
        }

        if ((ctx.Runway is not { } runway) || !FinalApproachFix.IsInsidePublishedFaf(ctx.Aircraft, runway, ctx.GroundLayout))
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[ApproachNav] {Callsign}: inside the published FAF, no boundary hold", ctx.Aircraft.Callsign);
        }

        return false;
    }

    /// <summary>
    /// In place, the missed approach too: the leg is driven by its fix index, which a second <see cref="OnStart"/> would
    /// reset, and the hold puts the route to the current fix back.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    public override void OnStart(PhaseContext ctx)
    {
        // The missed approach is a new route: no fix the first arrival sequenced is behind the aircraft on it.
        if (IsMissedApproach)
        {
            ctx.Targets.ClearSequencedFixes();
        }

        _currentFixIndex = PostTurnJoin is { } join ? FirstFixAheadOnInbound(ctx.Aircraft.Position, join) : 0;
        if (_currentFixIndex < Fixes.Count)
        {
            NavigateToCurrentFix(ctx);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[ApproachNav] {Callsign}: started at fix {Index}, {Count} fixes [{Names}]",
                ctx.Aircraft.Callsign,
                _currentFixIndex,
                Fixes.Count,
                string.Join(" → ", Fixes.Select(f => f.Name))
            );
        }
    }

    /// <summary>The index of the first fix no farther from the inbound anchor, along the inbound course, than the aircraft.</summary>
    internal int FirstFixAheadOnInbound(LatLon aircraftPosition, ProcedureTurnInbound join)
    {
        double aircraftToAnchorNm = join.DistanceToAnchorNm(aircraftPosition);
        int index = 0;
        while ((index < Fixes.Count) && (join.DistanceToAnchorNm(new LatLon(Fixes[index].Latitude, Fixes[index].Longitude)) > aircraftToAnchorNm))
        {
            index++;
        }

        return index;
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead lifecycle watchdog: a CVA FOLLOW with an angled join rides this phase before
        // FinalApproachPhase, and without the check the same lost-lead event would produce a
        // different outcome here than 30 seconds later on final. A cancel can replace or
        // clear this phase list mid-tick — bail out when it fires. A lead that landed ends the spacing on it too.
        double? spacingCeilingKts = IsMissedApproach ? null : _spacingCeilingKts;
        if (AirborneFollowHelper.CheckLeadLifecycleRestoringSpacing(ctx, spacingCeilingKts, DistanceToThresholdNm(ctx)))
        {
            return false;
        }

        if (_currentFixIndex >= Fixes.Count)
        {
            return true;
        }

        ApplyContinuousDescentTarget(ctx);

        ApproachFix fix = Fixes[_currentFixIndex];
        double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(fix.Latitude, fix.Longitude));

        // Determine sequencing threshold: fly-by fixes with a following fix use anticipation
        double threshold = FixArrivalThresholdNm;
        bool hasNextFix = _currentFixIndex < Fixes.Count - 1;
        double anticipationNm = 0;

        if (hasNextFix && !fix.IsFlyOver)
        {
            ApproachFix nextFix = Fixes[_currentFixIndex + 1];
            double currentBearing = GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(fix.Latitude, fix.Longitude));
            double nextBearing = GeoMath.BearingTo(new LatLon(fix.Latitude, fix.Longitude), new LatLon(nextFix.Latitude, nextFix.Longitude));
            FlightPhysics.FlyByTurn turn = FlightPhysics.FlyByTurnFor(ctx.Aircraft, currentBearing, nextBearing, ctx.TurnModel);

            // As FlightPhysics.SequencingThreshold: whether the fix is flown with anticipation is decided without the
            // roll-in lead, which only moves the sequencing point of a fix already flown that way.
            bool anticipates = FlightPhysics.ComputeAnticipationDistanceNm(turn with { LeadNm = 0 }) > FixArrivalThresholdNm;
            anticipationNm = anticipates ? FlightPhysics.ComputeAnticipationDistanceNm(turn) : 0;
            threshold = Math.Max(anticipationNm, FixArrivalThresholdNm);
        }

        bool inAnticipationZone = anticipationNm > FixArrivalThresholdNm && dist < threshold;

        // For fly-by with anticipation, wait until along-track past the waypoint
        bool shouldSequence;
        if (inAnticipationZone)
        {
            ApproachFix nextFix = Fixes[_currentFixIndex + 1];
            double nextBearing = GeoMath.BearingTo(new LatLon(fix.Latitude, fix.Longitude), new LatLon(nextFix.Latitude, nextFix.Longitude));
            double alongTrack = GeoMath.AlongTrackDistanceNmRaw(ctx.Aircraft.Position, new LatLon(fix.Latitude, fix.Longitude), nextBearing);
            shouldSequence = alongTrack >= 0;
        }
        else
        {
            shouldSequence = dist < FixArrivalThresholdNm;
        }

        if (shouldSequence)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[ApproachNav] {Callsign}: reached fix {Fix} ({Idx}/{Total}), alt={Alt:F0}ft, IAS={Ias:F0}kts",
                    ctx.Aircraft.Callsign,
                    fix.Name,
                    _currentFixIndex + 1,
                    Fixes.Count,
                    ctx.Aircraft.Altitude,
                    ctx.Aircraft.IndicatedAirspeed
                );
            }

            _currentFixIndex++;

            // Before any AT-fix trigger fires, so an altitude that trigger assigns is held anew rather than released.
            SequenceAltitudeHold(ctx, fix.Name);

            // Fire any AT fix triggers in the command queue for this fix
            FlightPhysics.NotifyFixSequenced(ctx.Aircraft, fix.Name);

            // A block that trigger fired may have ended this phase (a direct re-pointing the approach past it, a clear): it
            // flies nothing more.
            if (Status is PhaseStatus.Skipped or PhaseStatus.Completed)
            {
                return false;
            }

            if (_currentFixIndex >= Fixes.Count)
            {
                return true;
            }

            NavigateToCurrentFix(ctx);
        }

        ApplyPreFinalSpacing(ctx);
        return false;
    }

    /// <summary>
    /// A follower on the approach's fixes spaces on its lead by slowing below <see cref="_spacingCeilingKts"/> toward its
    /// approach speed. Not on the published missed approach, which is flown away from the runway.
    /// </summary>
    private void ApplyPreFinalSpacing(PhaseContext ctx)
    {
        if (ctx.Targets.HasExplicitSpeedCommand)
        {
            _spacingCeilingKts = null;
            return;
        }

        if (IsMissedApproach || (ctx.Aircraft.Approach.FollowingCallsign is null) || !AirborneFollowHelper.MaySpaceBeforeFinal(ctx))
        {
            return;
        }

        _spacingCeilingKts ??= ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed;
        AirborneFollowHelper.ApplyPreFinalSpacing(
            ctx,
            _spacingCeilingKts.Value,
            AirborneFollowHelper.PreFinalSpacingFloorKts(ctx),
            DistanceToThresholdNm(ctx)
        );
    }

    /// <summary>Distance to the landing threshold, or infinity with no runway in the context.</summary>
    private static double DistanceToThresholdNm(PhaseContext ctx) =>
        ctx.Runway is { } runway
            ? GeoMath.DistanceNm(ctx.Aircraft.Position, LandingThreshold.Resolve(runway, ctx.GroundLayout))
            : double.PositiveInfinity;

    /// <summary>
    /// Points the running phase at the fix at <paramref name="fixIndex"/>: the aircraft proceeds direct to it and flies the
    /// approach on from it, the fixes before it skipped (a direct to a fix on the cleared approach, AIM 5-4-6.h).
    /// </summary>
    /// <param name="fixIndex">Index into <see cref="Fixes"/> of the fix to proceed direct to.</param>
    /// <param name="ctx">The context of the aircraft flying this phase.</param>
    internal void RejoinAt(int fixIndex, PhaseContext ctx)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fixIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(fixIndex, Fixes.Count);
        _currentFixIndex = fixIndex;
        NavigateToCurrentFix(ctx);
    }

    /// <summary>
    /// A fix sequenced: the next published segment releases a held controller's altitude. A lead-in that flies no published
    /// segment from the fix keeps the hold, or holds the present altitude from it when none is held (AIM 5-4-7.f).
    /// </summary>
    private void SequenceAltitudeHold(PhaseContext ctx, string fixName)
    {
        if (!KeepsAltitudeHold)
        {
            ApproachAltitudeHold.Release(ctx.Aircraft, $"sequenced {fixName}");
        }
        else if (!ApproachAltitudeHold.IsHeld(ctx.Aircraft))
        {
            ApproachAltitudeHold.HoldPresentAltitude(ctx.Aircraft);
        }
    }

    private void NavigateToCurrentFix(PhaseContext ctx)
    {
        ApproachFix fix = Fixes[_currentFixIndex];

        // Past a hold-in-lieu at this phase's last fix the approach goes on through the fixes flown after the hold: on the
        // route too, for the speed look-ahead and the route overlay, with the hold's fix flown over so the route never turns
        // short of the hold.
        IReadOnlyList<ApproachFix> pastHold = FixesPastHold(ctx.Aircraft.Phases);
        bool overflyLast = pastHold.Count > 0;

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = fix.Name,
                Position = new LatLon(fix.Latitude, fix.Longitude),
                IsFlyOver = overflyLast && (_currentFixIndex == Fixes.Count - 1),
            }
        );

        // Add remaining fixes so UpdateSpeedPlanning can scan ahead for speed constraints.
        // Only SpeedRestriction is set — the phase handles altitude constraints itself.
        for (int i = _currentFixIndex + 1; i < Fixes.Count; i++)
        {
            ctx.Targets.NavigationRoute.Add(LookAheadTarget(Fixes[i], overflyLast && (i == Fixes.Count - 1)));
        }

        foreach (ApproachFix future in pastHold)
        {
            ctx.Targets.NavigationRoute.Add(LookAheadTarget(future, false));
        }

        // Speed restriction is applied per fix; altitude is owned by the per-tick
        // continuous-descent path (ApplyContinuousDescentTarget).
        // The capped speed is also the spacing ceiling, so the lead-landed restore returns to it, never to the raw fix speed.
        if (fix.SpeedRestriction is { } restriction)
        {
            double speed = FixSpeedFlown(ctx, restriction);
            ctx.Targets.TargetSpeed = speed;
            _spacingCeilingKts = speed;
        }
    }

    /// <summary>A route target ahead of the fix flown to: its position, fly-over and speed restriction, not its altitude.</summary>
    private static NavigationTarget LookAheadTarget(ApproachFix fix, bool flyOver) =>
        new()
        {
            Name = fix.Name,
            Position = new LatLon(fix.Latitude, fix.Longitude),
            SpeedRestriction = fix.SpeedRestriction,
            IsFlyOver = fix.IsFlyOver || flyOver,
        };

    /// <summary>
    /// The fixes of the approach navigation that <paramref name="phases"/> flies after a hold-in-lieu of a procedure turn
    /// straight after this phase (the hold at this phase's last fix); empty when no hold-in-lieu follows it, as for every
    /// approach without one.
    /// </summary>
    internal IReadOnlyList<ApproachFix> FixesPastHold(PhaseList? phases)
    {
        if ((phases is null) || IsMissedApproach)
        {
            return [];
        }

        int index = phases.Phases.IndexOf(this);
        if ((index < 0) || (index + 2 >= phases.Phases.Count) || (phases.Phases[index + 1] is not HoldingPatternPhase { IsHoldInLieu: true }))
        {
            return [];
        }

        return (phases.Phases[index + 2] is ApproachNavigationPhase { IsMissedApproach: false } next) ? next.Fixes : [];
    }

    /// <summary>
    /// The speed the aircraft flies toward a fix publishing <paramref name="restriction"/> (YAAT-146): the lower of its own
    /// speed and an "at or below" maximum, its own speed but not below an "at or above" minimum, an "at" speed itself (for a
    /// follower, or a type unable to fly it, the lower of its own speed and the "at" speed), each no faster than the type may
    /// fly here (7110.65 5-7-1.d NOTE, AIM 4-4-12.g: pilots fly their own speeds within the published
    /// ones). Its own speed is what it flies on the segment without the fix's: the unspaced ceiling in force, else its
    /// target speed, else its airspeed.
    /// </summary>
    private double FixSpeedFlown(PhaseContext ctx, CifpSpeedRestriction restriction)
    {
        double own = _spacingCeilingKts ?? ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed;
        double envelope = AircraftPerformance.MaxOperatingIasKts(ctx.AircraftType, ctx.Aircraft.Altitude) ?? double.MaxValue;
        bool following = ctx.Aircraft.Approach.FollowingCallsign is not null;
        double flown = restriction.Type switch
        {
            CifpSpeedRestrictionType.AtOrAbove => Math.Max(own, restriction.SpeedKts),
            // A follower's in-trail spacing outranks an "at" speed (AIM 4-4-14.b); a type unable to fly it keeps its own
            // speed rather than its redline (7110.65 5-7-1: a speed "contrary to the aircraft's operating specifications").
            CifpSpeedRestrictionType.Mandatory when following || (restriction.SpeedKts > envelope) => Math.Min(own, restriction.SpeedKts),
            CifpSpeedRestrictionType.Mandatory => restriction.SpeedKts,
            _ => Math.Min(own, restriction.SpeedKts),
        };
        return Math.Min(flown, envelope);
    }

    /// <summary>
    /// Sets <c>TargetAltitude</c> per tick to track the published 3°/6° glideslope
    /// extended back through the approach, so the aircraft descends continuously
    /// from CAPP onward instead of holding its assigned altitude until a fix with
    /// an explicit At/AtOrBelow restriction forces it down. Bounded below by the
    /// highest remaining AtOrAbove constraint and above by the aircraft's current
    /// altitude — the aircraft never climbs to capture the profile from below.
    /// </summary>
    private void ApplyContinuousDescentTarget(PhaseContext ctx)
    {
        // A controller's altitude given outside the final approach fix is held until the next fix, climb or descent, even
        // below a published floor (AIM 5-4-7.f).
        if (ApproachAltitudeHold.IsHeld(ctx.Aircraft) && (ctx.Targets.AssignedAltitude is { } held))
        {
            ctx.Targets.TargetAltitude = held;
            return;
        }

        if (ctx.Runway is null)
        {
            return;
        }

        // The continuous-descent floor is the same 3° path FinalApproachPhase will fly, so it shares
        // that phase's datum: the landing threshold, not the pavement end.
        double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, LandingThreshold.Resolve(ctx.Runway, ctx.GroundLayout));
        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(distNm, ctx.Runway.ElevationFt, ctx.Category);

        double publishedFloor = HighestPublishedFloorFt();
        double floor = Math.Max(gsAltitude, publishedFloor);

        // Below the published floor of the approach's remaining segment (after a held altitude is released), climb back to it
        // (7110.65 4-8-1.b.2 NOTE 3: published altitudes apply once established). Otherwise don't climb to capture the
        // glideslope line from below — hold current altitude (or assigned, whichever is lower) until it descends to meet it.
        double target = floor;
        if (!IsMissedApproach && (ctx.Aircraft.Altitude < publishedFloor))
        {
            target = publishedFloor;
        }
        else if (target > ctx.Aircraft.Altitude)
        {
            double assigned = ctx.Targets.AssignedAltitude ?? ctx.Aircraft.Altitude;
            target = Math.Min(assigned, ctx.Aircraft.Altitude);
        }

        // Cap by controller's assigned ceiling (only relevant when the GS-driven
        // target would otherwise want a lower altitude — assigned is a clearance).
        if (ctx.Targets.AssignedAltitude is { } asg && target > asg)
        {
            target = asg;
        }

        ctx.Targets.TargetAltitude = target;
    }

    /// <summary>
    /// The highest published floor on the remaining fixes: an at, at-or-above or glideslope-intercept altitude, or the lower
    /// bound of a window. Zero when none publishes one.
    /// </summary>
    private double HighestPublishedFloorFt()
    {
        double floor = 0;
        for (int i = _currentFixIndex; i < Fixes.Count; i++)
        {
            double fixFloor = Fixes[i].Altitude switch
            {
                {
                    Type: CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.GlideSlopeIntercept,
                } alt => alt.Altitude1Ft,
                { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => lower,
                _ => 0,
            };
            floor = Math.Max(floor, fixFloor);
        }

        return floor;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Speed/altitude adjust targets without leaving the approach; landing and option
        // clearances and runway exits only set what happens at the runway.
        if (IsAdditiveAirborneAdjustment(cmd) || IsLandingClearanceOrExitCommand(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.GoAround => CommandAcceptance.Allowed,
            // FOLLOW is routed by the dispatcher: it keeps the approach and only records the lead, or replaces
            // the phase list itself for a re-sequence; clearing the phase first would drop the approach.
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            CanonicalCommandType.OnCourse => OnCourseOnApproach,
            // Everything else (heading, direct-to, etc.) takes the aircraft off the approach, except a direct to a fix on
            // the cleared approach, which the dispatcher keeps before it clears anything (ApproachDirectTo).
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    public override PhaseDto ToSnapshot() =>
        new ApproachNavigationPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Fixes = [.. Fixes.Select(f => f.ToSnapshot())],
            CurrentFixIndex = _currentFixIndex,
            PostTurnAnchorLat = PostTurnJoin?.Anchor.Lat,
            PostTurnAnchorLon = PostTurnJoin?.Anchor.Lon,
            PostTurnInboundCourseDeg = PostTurnJoin?.InboundCourse.Degrees,
            IsMissedApproach = IsMissedApproach,
            KeepsAltitudeHold = KeepsAltitudeHold,
            SpacingCeilingKts = _spacingCeilingKts,
        };

    public static ApproachNavigationPhase FromSnapshot(ApproachNavigationPhaseDto dto)
    {
        ProcedureTurnInbound? postTurnJoin =
            (dto.PostTurnAnchorLat is { } lat) && (dto.PostTurnAnchorLon is { } lon) && (dto.PostTurnInboundCourseDeg is { } course)
                ? new ProcedureTurnInbound(new LatLon(lat, lon), TrueHeading.FromSnapshot(course))
                : null;
        var phase = new ApproachNavigationPhase
        {
            Fixes = [.. dto.Fixes.Select(ApproachFix.FromSnapshot)],
            PostTurnJoin = postTurnJoin,
            IsMissedApproach = dto.IsMissedApproach,
            KeepsAltitudeHold = dto.KeepsAltitudeHold,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _currentFixIndex = dto.CurrentFixIndex,
            _spacingCeilingKts = dto.SpacingCeilingKts,
        };
        return phase;
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

/// <summary>
/// The inbound course line a procedure turn re-establishes the aircraft on: through <paramref name="Anchor"/> (the
/// PT fix) on <paramref name="InboundCourse"/>.
/// </summary>
public sealed record ProcedureTurnInbound(LatLon Anchor, TrueHeading InboundCourse)
{
    /// <summary>How far <paramref name="point"/> lies before the anchor along the inbound course (negative past it).</summary>
    public double DistanceToAnchorNm(LatLon point) => -GeoMath.AlongTrackDistanceNm(point, Anchor, InboundCourse);
}

/// <summary>
/// A fix in the approach navigation sequence with optional restrictions.
/// </summary>
public sealed record ApproachFix(
    string Name,
    double Latitude,
    double Longitude,
    CifpAltitudeRestriction? Altitude = null,
    int? SpeedKts = null,
    CifpFixRole Role = CifpFixRole.None,
    bool IsFlyOver = false
)
{
    /// <summary>
    /// The CIFP type of <see cref="SpeedKts"/>. "At or below" when the source carries none: US approach speeds are in practice
    /// maximums (YAAT-146).
    /// </summary>
    public CifpSpeedRestrictionType SpeedType { get; init; } = CifpSpeedRestrictionType.AtOrBelow;

    /// <summary>The fix's speed restriction with its type, or null when it publishes no speed.</summary>
    public CifpSpeedRestriction? SpeedRestriction => SpeedKts is { } kts ? new CifpSpeedRestriction(kts, SpeedType) : null;

    public ApproachFixDto ToSnapshot() =>
        new()
        {
            Name = Name,
            Lat = Latitude,
            Lon = Longitude,
            AltitudeRestriction = Altitude is not null
                ? new AltitudeRestrictionDto
                {
                    Type = (int)Altitude.Type,
                    Altitude1 = Altitude.Altitude1Ft,
                    Altitude2 = Altitude.Altitude2Ft,
                    Source = (int)Altitude.Source,
                }
                : null,
            SpeedRestriction = SpeedKts is { } kts ? new SpeedRestrictionDto { Type = SpeedRestrictionDto.ToTypeCode(SpeedType), Speed = kts } : null,
            IsFlyOver = IsFlyOver,
            IsFaf = Role == CifpFixRole.FAF,
            LegType = 0,
            IsArc = false,
        };

    public static ApproachFix FromSnapshot(ApproachFixDto dto) =>
        new(
            dto.Name,
            dto.Lat,
            dto.Lon,
            dto.AltitudeRestriction is not null
                ? new CifpAltitudeRestriction(
                    (CifpAltitudeRestrictionType)dto.AltitudeRestriction.Type,
                    dto.AltitudeRestriction.Altitude1,
                    dto.AltitudeRestriction.Altitude2
                )
                {
                    Source = (CifpAltitudeRestrictionSource)dto.AltitudeRestriction.Source,
                }
                : null,
            dto.SpeedRestriction?.Speed,
            dto.IsFaf ? CifpFixRole.FAF : CifpFixRole.None,
            dto.IsFlyOver
        )
        {
            // A snapshot from before the type was kept wrote code 1 on every fix, which reads back "at or below".
            SpeedType = dto.SpeedRestriction is { } speed ? SpeedRestrictionDto.FromTypeCode(speed.Type) : CifpSpeedRestrictionType.AtOrBelow,
        };
}
