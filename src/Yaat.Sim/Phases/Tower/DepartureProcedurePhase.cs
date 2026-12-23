using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Flies the leading ARINC-424 heading/course legs of a charted SID — VA (heading→altitude),
/// CA (course→altitude), VI/CI (heading/course→intercept), VM (heading→manual), and
/// course-tracked CF — that the flat route resolver drops. Begins after <see cref="InitialClimbPhase"/>
/// clears the DER + 400 ft AGL TERPS gate; on completing the last coded leg it loads the remaining
/// fix-to-fix route into <see cref="ControlTargets.NavigationRoute"/> and hands back to
/// <c>FlightPhysics.UpdateNavigation</c>. A heading or direct-to command takes the aircraft off the
/// procedure (the phase yields immediately).
/// </summary>
public sealed partial class DepartureProcedurePhase : Phase, IPendingDepartureRoute
{
    private static readonly ILogger Log = SimLog.CreateLogger("DepartureProcedurePhase");

    private const double FixArrivalNm = 0.5;
    private const double HeadingEstablishedDeg = 10.0;

    /// <summary>
    /// How close, in degrees, the heading must come to the bearing to a climb hold's fix before the hold starts when the leg
    /// before does not end at that fix (<see cref="ClimbHoldStartsNow"/>): the turn toward the fix is then done, and the hold entry
    /// is judged on the direct course to it. A judgement call, not a published value.
    /// </summary>
    private const double ClimbHoldEntryCourseDeg = 5.0;
    private const double MaxInterceptSeconds = 180.0;

    /// <summary>
    /// How far from the runway's departure end a heading-to-intercept leg that is still closing on its next leg's anchored line
    /// (<see cref="GivesUp"/>) flies before it sequences anyway. YAAT has no designated-mountainous-terrain flag, so this is the
    /// 25 NM of non-mountainous terrain everywhere. A judgement call, not a published value.
    /// </summary>
    private const double MaxInterceptDistanceNm = 25.0;

    /// <summary>
    /// How long a navaid-anchored CA leg held past its altitude by an unended "until established" speed limit
    /// (<see cref="HeldPastAltitude"/>) waits to establish on the radial before it sequences anyway. A judgement call, not a
    /// published value.
    /// </summary>
    private const double MaxEstablishSeconds = 600.0;

    private int _legIndex;
    private bool _overridden;

    /// <summary>A controller altitude assignment — a "maintain" (<c>CM</c>/<c>DM</c>) or a forced altitude
    /// (<c>FA</c>/<c>CMN</c>) — issued while the coded legs are active: it interrupts the SID's vertical
    /// navigation and outranks its published crossing restrictions (7110.65 §4-3-2.e.4 NOTE 2 /
    /// AIM 5-2-9.h.10), so the phase stops writing <c>TargetAltitude</c>, except while a controller crossing on a coded-leg
    /// fix lies ahead (<see cref="ApplyLegAltitudeCap"/>).</summary>
    private bool _controllerAltitude;

    /// <summary>
    /// The pilot has asked for higher, levelled below the altitude that ends a SID heading or course leg
    /// (<see cref="LevelledBelowAltitudeLegEnd"/>): it asks once per departure.
    /// </summary>
    internal bool RequestHigherMade { get; set; }

    /// <summary>
    /// The scenario second the aircraft levelled below the altitude that ends its heading or course leg under a controller's own
    /// altitude, which starts the pilot's wait before it asks for higher; null until then, and cleared by every controller altitude.
    /// </summary>
    internal double? ControllerLevelOffSeconds { get; set; }

    private LatLon? _legEntryPosition;
    private double? _previousSignedCrossTrack;
    private double _legElapsedSeconds;

    /// <summary>The leg index whose live-declination fallback was last logged, so a fallback logs once per leg.</summary>
    private int _radialFallbackLoggedLeg = -1;

    /// <summary>Overall climb ceiling (cruise / assigned). A leg's at-or-below window only ever
    /// caps <i>below</i> this — never raises it — so releasing a leg cap restores the SID's hold altitude when
    /// there is one (an unassigned IFR departure never climbs past it) and this ceiling otherwise, leaving any
    /// higher assigned/top-altitude limit intact.</summary>
    private double _climbCeiling;

    /// <summary>
    /// The climb in the holding pattern an active <see cref="ProcedureLegType.HoldToAltitude"/> leg flies (<see cref="FlyClimbHold"/>):
    /// built and started when the leg first ticks and ticked by this phase, as the phase list ticks only this one; ended when the
    /// hold is left, when a lateral instruction takes the aircraft off the procedure, or when this phase ends. Null otherwise.
    /// </summary>
    private HoldingPatternPhase? _climbHold;

    /// <summary>
    /// Whether the climb in the holding pattern of a <see cref="ProcedureLegType.HoldToAltitude"/> leg is live: the aircraft is
    /// on its way to the hold fix or holding there, and the hold, not the route, owns its lateral path.
    /// </summary>
    public bool InClimbHold => _climbHold is not null;

    /// <summary>
    /// The centre of the orbit an active <see cref="ProcedureLegType.ClimbOverAirport"/> leg flies (<see cref="FlyClimbOverAirport"/>),
    /// fixed when the leg first ticks; null before then, and once the leg ends.
    /// </summary>
    private LatLon? _vcoaOrbitCentre;

    /// <summary>Whether the active climb-over-airport leg has reached its altitude and flies to cross the field.</summary>
    private bool _vcoaCrossing;

    /// <summary>Whether this climb over the airport has logged its drift past the distance limit; logged once per climb.</summary>
    private bool _vcoaExcursionLogged;

    /// <summary>The centre of the active climb-over-airport leg's orbit, once that leg has started; null otherwise.</summary>
    public LatLon? VcoaOrbitCentre => _vcoaOrbitCentre;

    /// <summary>The coded leading legs to fly (heading/course legs and any interior fixes).</summary>
    public required List<ProcedureLeg> Legs { get; init; }

    /// <summary>Fix-to-fix route loaded into NavigationRoute once the coded legs are flown.</summary>
    public required List<NavigationTarget> PostRoute { get; init; }

    /// <summary>
    /// The post-route while this phase flies the coded legs; null once a lateral instruction took the aircraft off them,
    /// as the post-route is then never loaded.
    /// </summary>
    public List<NavigationTarget>? PendingRoute => _overridden ? null : PostRoute;

    /// <summary>
    /// Whether <see cref="Finish"/> loaded the post-route, so neither a later lateral instruction
    /// (<see cref="OnCommandAccepted"/>) nor <see cref="OnEnd"/> applies its reverts as abandoned.
    /// </summary>
    private bool _handedOver;

    /// <summary>Controller-assigned climb-to altitude, if any (CTO bundled CM/DM).</summary>
    public int? AssignedAltitude { get; init; }

    /// <summary>Filed cruise altitude (feet MSL) — climb ceiling when no controller altitude.</summary>
    public int CruiseAltitude { get; init; }

    public override string Name => "DepartureProcedure";

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>In place: the procedure is route-driven, and the hold puts the remaining route back.</summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    /// <summary>Index of the coded leg currently being flown — the first leg the overlay projects from.</summary>
    public int ActiveLegIndex => _legIndex;

    /// <summary>Entry position of the active coded leg (its start anchor), or null before the first tick.</summary>
    public LatLon? LegEntryPosition => _legEntryPosition;

    public override void OnStart(PhaseContext ctx)
    {
        _climbCeiling = ResolveClimbCeiling();
        if (FlightPhysics.ClimbViaAltitude(ctx.Aircraft) is { } climbVia)
        {
            // A climb via issued during the takeoff/initial climb: its top altitude replaces the CTO altitude and cruise.
            ctx.Targets.TargetAltitude = climbVia;
        }
        else if (ctx.Targets.AssignedAltitude is { } assigned && assigned != AssignedAltitude)
        {
            // A "maintain" issued during the takeoff/initial climb, before this phase started: it owns the
            // altitude from the first tick, so a coded leg's crossing window must not re-cap it.
            _controllerAltitude = true;
            ctx.Targets.TargetAltitude = assigned;
        }
        else
        {
            // No controller altitude: an IFR departure holds its SID's published initial altitude (7110.65
            // §4-3-2.e.5 / AIM 5-2-9.h.5) instead of climbing to the filed cruise altitude the ceiling was
            // resolved from.
            ctx.Targets.TargetAltitude = ResolveSidHoldAltitude(ctx) ?? _climbCeiling;
        }

        _legEntryPosition = ctx.Aircraft.Position;
        ApplyActiveLegHeading(ctx);
        ApplyLegSpeedLimit(ctx);
        Log.DepartureProcedureStartedWithCodedLegsCeiling(ctx.Aircraft.Callsign, Legs.Count, ctx.Targets.TargetAltitude);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        if (_overridden)
        {
            // A lateral vector took the aircraft off the coded procedure. Release the leg altitude cap
            // (as Finish does) so the climb resumes instead of stalling at a SID crossing window: a vector
            // off a SID cancels its altitude restrictions, and the pilot flies the altitude ATC assigned —
            // a plain "maintain" interrupting the SID's vertical navigation takes priority (7110.65
            // §4-3-2.c.1 / AIM §5-2-9.h.3). The override does not load the post-route — the vector owns
            // lateral guidance from here — so this is a cap release, not a full Finish().
            ctx.Targets.TargetAltitude = ResolveReleaseAltitude(ctx);
            return true;
        }

        if (_legIndex >= Legs.Count)
        {
            return Finish(ctx);
        }

        _legElapsedSeconds += ctx.DeltaSeconds;
        ProcedureLeg leg = Legs[_legIndex];
        ApplyLegAltitudeCap(ctx, leg);
        ApplyLegSpeedLimit(ctx);
        bool sequence = leg.Type switch
        {
            ProcedureLegType.HeadingToAltitude => FlyToAltitude(ctx, leg, asTrack: false),
            ProcedureLegType.CourseToAltitude => FlyToAltitude(ctx, leg, asTrack: true),
            ProcedureLegType.HeadingToIntercept => FlyToIntercept(ctx, leg, asTrack: false),
            ProcedureLegType.CourseToIntercept => FlyToIntercept(ctx, leg, asTrack: true),
            ProcedureLegType.CourseToFix => TrackCourseToFix(ctx, leg),
            ProcedureLegType.HeadingToManual => HoldManualHeading(ctx, leg),
            ProcedureLegType.CourseToDistance => FlyToDistance(ctx, leg, asTrack: true),
            ProcedureLegType.HeadingToDistance => FlyToDistance(ctx, leg, asTrack: false),
            ProcedureLegType.CourseToRadial => FlyToRadial(ctx, leg, asTrack: true),
            ProcedureLegType.HeadingToRadial => FlyToRadial(ctx, leg, asTrack: false),
            ProcedureLegType.HoldToAltitude => FlyClimbHold(ctx, leg),
            ProcedureLegType.ClimbOverAirport => FlyClimbOverAirport(ctx, leg),
            _ => FlyDirectLeg(ctx, leg),
        };

        if (sequence)
        {
            AdvanceLeg(ctx);
            if (_legIndex >= Legs.Count)
            {
                return Finish(ctx);
            }
        }

        return false;
    }

    private void AdvanceLeg(PhaseContext ctx)
    {
        // A joined direct-to-fix leg ends with its turn, its fix still ahead: the route flies the fix after the hand-over, and
        // sequences it, applies its crossings and marks it reached there.
        if (!Legs[_legIndex].EndsAfterTurn)
        {
            ArriveAtLegFix(ctx);
        }

        _legIndex++;
        _legElapsedSeconds = 0;
        _legEntryPosition = ctx.Aircraft.Position;
        _previousSignedCrossTrack = null;
        _directTurnPending = false;
        ctx.Targets.PreferredTurnDirection = null;
        if (_legIndex < Legs.Count)
        {
            ApplyActiveLegHeading(ctx);
        }
    }

    /// <summary>The active leg reaches its fix: its crossings and holds at the fix apply, and the fix is recorded as passed.</summary>
    private void ArriveAtLegFix(PhaseContext ctx)
    {
        ApplyCrossingRevertAtFix(ctx, Legs[_legIndex]);
        ApplyCrossingSpeedRevertAtFix(ctx, Legs[_legIndex]);
        ReportLeavingCrossingHold(ctx);
        InsertCrossingHoldIfLow(ctx);
        // The leg's fix is behind the aircraft now, so a CFIX naming it once a vector or the handover has ended the phase is
        // refused as already past, as RefusePassedCodedFix refuses it while the phase flies on.
        if (Legs[_legIndex].FixName is { } legFix)
        {
            ctx.Targets.RecordSequencedFix(legFix);
            if (!IsFlownAgain(legFix))
            {
                ctx.Aircraft.Queue.MarkReachedFix(legFix, []);
            }
        }
    }

    /// <summary>
    /// Whether a coded leg flies to the fix <paramref name="name"/>. A joined direct-to-fix leg (<see cref="ProcedureLeg.EndsAfterTurn"/>)
    /// does not: it ends with its turn and the route flies its fix after the hand-over, so the hand-over keeps that fix.
    /// </summary>
    internal bool LegFliesTo(string name) => Legs.Any(leg => !leg.EndsAfterTurn && name.Equals(leg.FixName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the current leg's fix <paramref name="name"/> is still ahead: on a later coded leg, or on the pending route past the
    /// leading fixes the handover drops as flown (<see cref="Finish"/>).
    /// </summary>
    private bool IsFlownAgain(string name) =>
        Legs.Skip(_legIndex + 1).Any(leg => name.Equals(leg.FixName, StringComparison.OrdinalIgnoreCase))
        || PostRoute.SkipWhile(target => LegFliesTo(target.Name)).Any(target => name.Equals(target.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets the initial target heading + preferred turn direction when a leg becomes active.</summary>
    private void ApplyActiveLegHeading(PhaseContext ctx)
    {
        ProcedureLeg leg = Legs[_legIndex];
        if (leg.Type is ProcedureLegType.HoldToAltitude or ProcedureLegType.ClimbOverAirport)
        {
            // FlyClimbHold steers a climb hold leg: direct to the fix until the climb hold starts, then the hold's own course and
            // turn. FlyClimbOverAirport steers a VCOA's climb over the airport, whose Turn is its orbit's direction.
            return;
        }

        if (leg.Type == ProcedureLegType.DirectToFix)
        {
            ArmDirectTurn(ctx, leg);
            return;
        }

        if (
            leg.CourseMagnetic is { } course
            && leg.Type is not (ProcedureLegType.TrackToFix or ProcedureLegType.DirectToFix or ProcedureLegType.InitialFix or ProcedureLegType.Arc)
        )
        {
            ctx.Targets.TargetTrueHeading = new MagneticHeading(course).ToTrue(ctx.Aircraft.Declination);
        }

        if (leg.Turn is { } turn && !HeadingEstablished(ctx, leg))
        {
            ctx.Targets.PreferredTurnDirection = turn;
        }
    }

    /// <summary>
    /// Whether the heading is within <see cref="HeadingEstablishedDeg"/> of the leg's course: a navaid-anchored CA/CI leg's course
    /// converted as its line is (<see cref="CourseLineTrue"/>), any other with the aircraft's declination.
    /// </summary>
    private bool HeadingEstablished(PhaseContext ctx, ProcedureLeg leg)
    {
        if (leg.CourseMagnetic is not { } course)
        {
            return true;
        }
        TrueHeading target = CourseLineTrue(ctx, leg, course, asTrack: true);
        return ctx.Aircraft.TrueHeading.AbsAngleTo(target) < HeadingEstablishedDeg;
    }

    /// <summary>
    /// Flies a heading or course to an altitude: the leg ends at or above its altitude (unless <see cref="HeldPastAltitude"/>); a
    /// leg with no altitude ends once established on its anchored line (<see cref="EstablishedOnLine"/>), and never when unanchored.
    /// </summary>
    private bool FlyToAltitude(PhaseContext ctx, ProcedureLeg leg, bool asTrack)
    {
        SteerHeadingOrTrack(ctx, leg, asTrack);
        return (leg.TargetAltitudeFt is { } target)
            ? ((ctx.Aircraft.Altitude >= target) && (!HeldPastAltitude(ctx, leg)))
            : EstablishedOnLine(ctx, leg);
    }

    /// <summary>
    /// Whether an anchored course leg with no altitude (a textual ODP's airway leg) is established on its line: the heading within
    /// <see cref="HeadingEstablishedDeg"/> of the line and the cross-track within <see cref="FixArrivalNm"/>; or, if the line is
    /// never captured, once <see cref="MaxEstablishSeconds"/> have passed on the leg, with a warning. False for an unanchored leg.
    /// </summary>
    private bool EstablishedOnLine(PhaseContext ctx, ProcedureLeg leg)
    {
        if (!NavaidAnchored(leg))
        {
            return false;
        }

        if ((HeadingEstablished(ctx, leg)) && (Math.Abs(RadialCrossTrackNm(ctx, leg)) <= FixArrivalNm))
        {
            return true;
        }

        if (_legElapsedSeconds < MaxEstablishSeconds)
        {
            return false;
        }

        WarnAirwayNotEstablished(ctx, _legIndex, RadialCrossTrackNm(ctx, leg));
        return true;
    }

    private void WarnAirwayNotEstablished(PhaseContext ctx, int legIndex, double crossTrackNm) =>
        Log.DepartureProcedureAirwayLegDidNotEstablish(ctx.Aircraft.Callsign, legIndex, _legElapsedSeconds, crossTrackNm);

    /// <summary>
    /// Whether a navaid-anchored CA leg (<see cref="NavaidAnchored"/>) that has reached its altitude stays active: while its
    /// "until established" speed limit has not ended (<see cref="ActiveLimitEnded"/>), the leg holds until the aircraft is
    /// established on the radial line, or, if the line is never captured, until <see cref="MaxEstablishSeconds"/> on the leg.
    /// </summary>
    private bool HeldPastAltitude(PhaseContext ctx, ProcedureLeg leg)
    {
        if (
            (!NavaidAnchored(leg))
            || (leg.SpeedLimit is not { End: ProcedureSpeedLimitEnd.Established } limit)
            || (ActiveLimitEnded(ctx, leg, limit))
        )
        {
            return false;
        }

        if (_legElapsedSeconds < MaxEstablishSeconds)
        {
            return true;
        }

        Log.DepartureProcedureRadialLegDidNotEstablish(ctx.Aircraft.Callsign, _legIndex, _legElapsedSeconds, RadialCrossTrackNm(ctx, leg));
        return false;
    }

    /// <summary>The signed cross-track distance from a navaid-anchored leg's line (<see cref="CourseLineTrue"/>), NaN without one.</summary>
    private double RadialCrossTrackNm(PhaseContext ctx, ProcedureLeg leg) =>
        ((leg.FixPosition is { } fix) && (leg.CourseMagnetic is { } course))
            ? GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, fix, CourseLineTrue(ctx, leg, course, asTrack: true))
            : double.NaN;

    private bool FlyToIntercept(PhaseContext ctx, ProcedureLeg leg, bool asTrack)
    {
        SteerHeadingOrTrack(ctx, leg, asTrack);

        // Intercept when within the turn-radius lead of the next leg's course line, plus under the ramp turn model the
        // roll-in lead's cross-track component L × sin(theta) (TurnShape.InterceptLeadNm), or when it flips across.
        if (_legIndex + 1 >= Legs.Count)
        {
            return false;
        }
        ProcedureLeg next = Legs[_legIndex + 1];
        if (next.FixPosition is not { } anchor || next.CourseMagnetic is not { } nextCourse)
        {
            return false;
        }

        TrueHeading courseTrue = CourseLineTrue(ctx, next, nextCourse, asTrack: true);
        double signed = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, anchor, courseTrue);
        double turnRate = ctx.Targets.TurnRateOverride ?? AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category);
        double leadNm = TurnShape.InterceptLeadNm(
            TurnLeadInput.Of(ctx.Aircraft, ctx.Aircraft.TrueHeading.SignedAngleTo(courseTrue), turnRate, ctx.Category, ctx.TurnModel)
        );

        bool closing = (_previousSignedCrossTrack is { } previous) && (Math.Abs(signed) < Math.Abs(previous));
        bool flipped = Crossed(_previousSignedCrossTrack, signed);
        _previousSignedCrossTrack = signed;
        if (GivesUp(ctx, next, signed, closing))
        {
            return true;
        }

        return (Math.Abs(signed) <= leadNm) || (flipped);
    }

    /// <summary>Whether the signed cross-track flipped across the line since the previous tick.</summary>
    private static bool Crossed(double? previous, double signed) =>
        (previous is { } prev) && (((prev > 0) && (signed <= 0)) || ((prev < 0) && (signed >= 0)));

    /// <summary>
    /// Guards a divergent heading that never intercepts (bad CIFP data): after <see cref="MaxInterceptSeconds"/> on the leg it
    /// gives up and proceeds to the next leg rather than flying the heading forever, unless the next leg is anchored on a line
    /// (<see cref="NavaidAnchored"/>) the aircraft is still closing on, which may lie beyond what a slow type covers in that time.
    /// Such a leg gives up once <see cref="MaxInterceptDistanceNm"/> from the runway's departure end, with the airway warning.
    /// </summary>
    private bool GivesUp(PhaseContext ctx, ProcedureLeg next, double signed, bool closing)
    {
        if (_legElapsedSeconds < MaxInterceptSeconds)
        {
            return false;
        }

        if ((!NavaidAnchored(next)) || (!closing))
        {
            Log.DepartureProcedureInterceptLegDidNotCapture(ctx.Aircraft.Callsign, _legIndex, _legElapsedSeconds, signed);
            return true;
        }

        if ((FromRunwayEndNm(ctx) is { } flown) && (flown < MaxInterceptDistanceNm))
        {
            return false;
        }

        WarnAirwayNotEstablished(ctx, _legIndex + 1, signed);
        return true;
    }

    /// <summary>The distance from the departure runway's end, null when the phase knows no runway.</summary>
    private static double? FromRunwayEndNm(PhaseContext ctx) =>
        ((ctx.Runway ?? ctx.Aircraft.Phases?.AssignedRunway) is { } runway)
            ? GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(runway.EndLatitude, runway.EndLongitude))
            : null;

    private static bool TrackCourseToFix(PhaseContext ctx, ProcedureLeg leg)
    {
        if (leg.FixPosition is not { } fix || leg.CourseMagnetic is not { } course)
        {
            return FlyToFix(ctx, leg);
        }

        TrueHeading courseTrue = new MagneticHeading(course).ToTrue(ctx.Aircraft.Declination);
        SteerCourseLine(ctx, fix, courseTrue);
        return GeoMath.DistanceNm(ctx.Aircraft.Position, fix) < FixArrivalNm;
    }

    private bool HoldManualHeading(PhaseContext ctx, ProcedureLeg leg)
    {
        SteerHeadingOrTrack(ctx, leg, asTrack: false);
        // VM/FM terminate on controller vectors; the phase yields via OnCommandAccepted.
        return false;
    }

    /// <summary>CD/FD/FC (track) or VD (heading): fly the course until reaching the DME/along-track distance.</summary>
    private bool FlyToDistance(PhaseContext ctx, ProcedureLeg leg, bool asTrack)
    {
        SteerHeadingOrTrack(ctx, leg, asTrack);
        if (leg.TerminationReferencePosition is not { } reference || leg.TerminationDistanceNm is not { } distance)
        {
            return true;
        }
        return GeoMath.DistanceNm(ctx.Aircraft.Position, reference) >= distance;
    }

    /// <summary>CR (track) or VR (heading): fly the course until crossing the target radial from the reference navaid.</summary>
    private bool FlyToRadial(PhaseContext ctx, ProcedureLeg leg, bool asTrack)
    {
        SteerHeadingOrTrack(ctx, leg, asTrack);
        if (leg.TerminationReferencePosition is not { } reference || leg.TerminationRadialMagnetic is not { } radialMagnetic)
        {
            return true;
        }

        TrueHeading radialTrue = new MagneticHeading(radialMagnetic).ToTrue(ResolveRadialDeclination(ctx, leg));
        var bearingFromNavaid = new TrueHeading(GeoMath.BearingTo(reference, ctx.Aircraft.Position));
        double signed = radialTrue.SignedAngleTo(bearingFromNavaid);
        // Only the near-side (0°) crossing terminates: gating on |angle| < 90° rejects the reciprocal
        // radial, where SignedAngleTo's ±180° wrap would otherwise read as a spurious sign flip.
        bool flipped =
            _previousSignedCrossTrack is { } prev
            && Math.Abs(prev) < 90.0
            && Math.Abs(signed) < 90.0
            && ((prev > 0 && signed <= 0) || (prev < 0 && signed >= 0));
        _previousSignedCrossTrack = signed;

        // Guard against bad CIFP data (a course that never crosses the radial): give up and sequence.
        if (_legElapsedSeconds >= MaxInterceptSeconds)
        {
            Log.DepartureProcedureRadialLegDidNotCross(ctx.Aircraft.Callsign, _legIndex, _legElapsedSeconds);
            return true;
        }

        return flipped;
    }

    /// <summary>
    /// The declination a radial leg's termination radial converts with: the reference navaid's variation of record,
    /// which <see cref="ProcedureLeg.RadialDeclinationDeg"/> carries; a navaid-anchored CA/CI leg's course line
    /// (<see cref="CourseLineTrue"/>) converts with it too. Only a radial leg restored from a pre-V43 snapshot, or an anchored
    /// CA/CI leg restored from a snapshot saved before such legs recorded it, carries none — nothing recorded the navaid then —
    /// so it falls back to the aircraft's live declination, the value that snapshot's flight was flown with, and so replays
    /// the same way.
    /// </summary>
    private double ResolveRadialDeclination(PhaseContext ctx, ProcedureLeg leg)
    {
        if (leg.RadialDeclinationDeg is { } published)
        {
            return published;
        }

        if (_radialFallbackLoggedLeg != _legIndex)
        {
            _radialFallbackLoggedLeg = _legIndex;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.DepartureProcedureRadialLegCarriesNoRecorded(
                    ctx.Aircraft.Callsign,
                    _legIndex,
                    (NavaidAnchored(leg) ? leg.CourseMagnetic : leg.TerminationRadialMagnetic) ?? double.NaN,
                    ctx.Aircraft.Declination
                );
            }
        }

        return ctx.Aircraft.Declination;
    }

    /// <summary>
    /// Writes the climb target while a coded leg flies: the climb via's altitude, else the controller's assignment, else
    /// the SID hold altitude, else <see cref="_climbCeiling"/> (<see cref="ResolveReleaseAltitude"/>), capped at the active
    /// leg's "at", "at or below", or "between" crossing altitude (AIM §5-2-9.e) only while the SID's published altitudes
    /// are in force (<see cref="AltitudeRestrictionInForce.ProcedureAltitudesInForce"/>: a climb via, or a SID departure
    /// with no controller altitude at all), and at every controller crossing ceiling on a coded-leg fix still ahead
    /// (<see cref="CrossingsAhead"/>). The cap is a pure ceiling, never a target: the aircraft levels off only if it
    /// reaches it before the leg sequences, and the next leg releases it. "At or above" is deliberately excluded — its
    /// floor is satisfied by the climb. A CTO altitude or a TDLS "maintain" value puts the published altitudes out of force
    /// (AIM 5-2-9.h.8 Example 2), so the leg's window never caps below it. A controller crossing on the leg's own fix
    /// replaces that leg's published restriction. A "maintain" issued while the coded legs fly owns the target outright
    /// (7110.65 §4-3-2.e.4 NOTE 2 / AIM 5-2-9.h.10) and the phase writes nothing, until a climb via puts the SID's
    /// restrictions back in force under its top altitude, except while a controller crossing on a coded-leg fix lies
    /// ahead: the crossing drives the target until its fix and the maintain is the altitude after it. With no assignment
    /// the SID's published initial altitude is the base (7110.65 §4-3-2.e.5 / AIM 5-2-9.h.5).
    /// </summary>
    private void ApplyLegAltitudeCap(PhaseContext ctx, ProcedureLeg leg)
    {
        if (LegAltitudeCap(ctx.Aircraft, ctx.Targets, leg) is { } ceiling)
        {
            ctx.Targets.TargetAltitude = ceiling;
        }
    }

    /// <summary>
    /// The target <see cref="ApplyLegAltitudeCap"/> writes for <paramref name="leg"/>: the altitude in force
    /// (<see cref="ReleaseAltitude"/>) capped at the leg's published ceiling and a controller crossing's ceiling ahead; under a
    /// controller "maintain" only while such a crossing lies ahead (<see cref="CrossingUnderMaintain"/>), and null otherwise.
    /// </summary>
    private double? LegAltitudeCap(AircraftState aircraft, ControlTargets targets, ProcedureLeg leg)
    {
        double? climbVia = FlightPhysics.ClimbViaAltitude(aircraft);
        (bool crossingAhead, double? crossingCeiling) = CrossingsAhead();
        if (_controllerAltitude && (climbVia is null))
        {
            return CrossingUnderMaintain(targets, crossingAhead, crossingCeiling);
        }

        double ceiling = ReleaseAltitude(aircraft, targets);
        if (PublishedLegCeiling(aircraft, leg) is { } legCeiling)
        {
            ceiling = Math.Min(ceiling, legCeiling);
        }

        if (crossingCeiling is { } crossing)
        {
            ceiling = Math.Min(ceiling, crossing);
        }

        return ceiling;
    }

    /// <summary>
    /// Under a controller "maintain", the target only while a controller crossing on a coded-leg fix lies ahead: the
    /// maintained altitude, capped at the crossing's ceiling. A crossing whose floor lies above the maintained altitude
    /// assigned its own altitude when it was issued, so the assigned altitude is the target. Null otherwise: nothing is written.
    /// </summary>
    private static double? CrossingUnderMaintain(ControlTargets targets, bool crossingAhead, double? crossingCeiling)
    {
        if ((!crossingAhead) || (targets.AssignedAltitude is not { } assigned))
        {
            return null;
        }

        return Math.Min(assigned, crossingCeiling ?? assigned);
    }

    /// <summary>
    /// The active leg's published ceiling while the SID's published altitudes are in force and no controller crossing
    /// replaced it on the leg's own fix; null otherwise.
    /// </summary>
    private double? PublishedLegCeiling(AircraftState aircraft, ProcedureLeg leg)
    {
        if ((!AltitudeRestrictionInForce.ProcedureAltitudesInForce(aircraft)) || (CrossingAtLegFix(leg) is not null))
        {
            return null;
        }

        return CeilingFt(leg.AltitudeRestriction);
    }

    /// <summary>
    /// Whether a controller crossing (a CFIX stamped on the pending route) lies on a coded-leg fix from the active leg on,
    /// and the lowest ceiling among them: an "at", an "at or below", or a window's top. Such a crossing applies from its
    /// issue until its fix sequences, while earlier legs' in-force restrictions still bind.
    /// </summary>
    private (bool Any, double? Ceiling) CrossingsAhead()
    {
        bool any = false;
        double? lowest = null;
        for (int i = _legIndex; i < Legs.Count; i++)
        {
            if (CrossingAtLegFix(Legs[i]) is not { } holder)
            {
                continue;
            }

            any = true;
            if (CeilingFt(holder.AltitudeRestriction) is { } ceiling)
            {
                lowest = Math.Min(lowest ?? ceiling, ceiling);
            }
        }

        return (any, lowest);
    }

    /// <summary>The ceiling a restriction sets: an "at", an "at or below", or a window's top; null for none or an "at or above".</summary>
    private static double? CeilingFt(CifpAltitudeRestriction? restriction) =>
        restriction is { Type: CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrBelow or CifpAltitudeRestrictionType.Between }
            ? restriction.Altitude1Ft
            : null;

    /// <summary>
    /// The pending-route target named after <paramref name="leg"/>'s fix when a controller crossing is stamped on it; null
    /// when the leg ends at no fix or its fix carries no controller crossing.
    /// </summary>
    private NavigationTarget? CrossingAtLegFix(ProcedureLeg leg)
    {
        int index = PendingFixIndex(leg);
        return (index >= 0) && (PostRoute[index].AltitudeRestriction?.Source == CifpAltitudeRestrictionSource.Atc) ? PostRoute[index] : null;
    }

    /// <summary>The index of the pending-route target named after <paramref name="leg"/>'s fix; -1 when it ends at no fix or has none.</summary>
    private int PendingFixIndex(ProcedureLeg leg)
    {
        if (leg.FixName is not { } name)
        {
            return -1;
        }

        for (int i = 0; i < PostRoute.Count; i++)
        {
            if (PostRoute[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The crossing speed a controller set on the active leg's fix and the straight-line distance to where that leg
    /// sequences (<see cref="FixArrivalNm"/> before the fix), so the speed planner plans the crossing while the live route is
    /// still empty; null when the coded legs are not flying, the active leg ends at no fix, or no controller speed is on it.
    /// </summary>
    internal (CifpSpeedRestriction Restriction, double SequencingDistNm)? ActiveLegCrossingSpeed(AircraftState aircraft)
    {
        if ((_overridden) || (_handedOver) || (_legIndex >= Legs.Count) || (Legs[_legIndex].FixPosition is not { } position))
        {
            return null;
        }

        int index = PendingFixIndex(Legs[_legIndex]);
        if ((index < 0) || (PostRoute[index].SpeedRestriction is not { } restriction) || (!FlightPhysics.IsControllerSetSpeed(PostRoute[index])))
        {
            return null;
        }

        return (restriction, Math.Max(0, GeoMath.DistanceNm(aircraft.Position, position) - FixArrivalNm));
    }

    /// <summary>
    /// When a leg sequences at a fix whose crossing speed a controller set, the speed it replaced comes back there, as on the
    /// live route (<see cref="FlightPhysics.RestoreSpeedPastFix"/>, with the pending fixes after it). The holder's speed
    /// reverts are then cleared, so the handover never applies them again, also when it is the last coded leg.
    /// </summary>
    private void ApplyCrossingSpeedRevertAtFix(PhaseContext ctx, ProcedureLeg leg)
    {
        int index = PendingFixIndex(leg);
        if ((index < 0) || (!NavigationCommandHandler.HasSpeedRevert(PostRoute[index])))
        {
            return;
        }

        NavigationTarget holder = PostRoute[index];
        FlightPhysics.RestoreSpeedPastFix(ctx.Aircraft, holder, PostRoute.GetRange(index + 1, PostRoute.Count - index - 1));
        NavigationCommandHandler.ClearSpeedReverts(holder);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.DepartureProcedureCrossingSpeedAtRevertedAs(ctx.Aircraft.Callsign, holder.Name, ctx.Targets.TargetSpeed, ctx.Targets.AssignedSpeed);
        }
    }

    /// <summary>
    /// When a leg sequences at a fix that carries a controller crossing, the crossing ends there: the target goes back to the
    /// clearance in force (<see cref="ResolveReleaseAltitude"/>: the climb via, the assigned altitude, the SID hold altitude,
    /// the climb ceiling), never to an altitude captured when the crossing was issued. The holder's altitude reverts are
    /// cleared, so the handover never applies them again. Its speed reverts apply in
    /// <see cref="ApplyCrossingSpeedRevertAtFix"/>.
    /// </summary>
    private void ApplyCrossingRevertAtFix(PhaseContext ctx, ProcedureLeg leg)
    {
        if (CrossingAtLegFix(leg) is not { } holder)
        {
            return;
        }

        ctx.Targets.TargetAltitude = ResolveReleaseAltitude(ctx);
        holder.RevertAltitude = null;
        holder.RevertAssignedAltitude = null;
        Log.DepartureProcedureCrossingAtEndedAsIts(ctx.Aircraft.Callsign, holder.Name, ctx.Targets.TargetAltitude);
    }

    /// <summary>
    /// Flies a <see cref="ProcedureLegType.HoldToAltitude"/> leg through its climb hold: built and started when the leg first ticks,
    /// then ticked after the leg altitude cap wrote the climb target. True when the hold is left (a crossing of the fix at or above
    /// the exit altitude, or arrival at it already that high), its speed ceiling put back, so the leg sequences.
    /// </summary>
    /// <exception cref="InvalidOperationException">The leg lacks a field the hold is flown by (<see cref="BuildClimbHold"/>).</exception>
    private bool FlyClimbHold(PhaseContext ctx, ProcedureLeg leg)
    {
        if (_climbHold is null)
        {
            if (!ClimbHoldStartsNow(ctx, leg))
            {
                // Arrival ends the leg only at or above the exit altitude; below it the hold starts there (ClimbHoldStartsNow).
                return FlyToFix(ctx, leg) && (ctx.Aircraft.Altitude >= leg.TargetAltitudeFt);
            }

            _climbHold = BuildClimbHold(ctx, leg, _legIndex);
            _climbHold.OnStart(ctx);
            LogClimbHoldStart(ctx, _climbHold);
        }

        if (!_climbHold.OnTick(ctx))
        {
            return false;
        }

        _climbHold.OnEnd(ctx, PhaseStatus.Completed);
        _climbHold = null;
        return true;
    }

    /// <summary>
    /// Whether a <see cref="ProcedureLegType.HoldToAltitude"/> leg's climb hold starts this tick. Not while the aircraft is at or
    /// above the exit altitude: it flies direct to the fix and the leg ends there with no hold. Below it, at once when the leg
    /// before ends at the hold fix or on arrival at it (within <see cref="FixArrivalNm"/>, the entry then picked from the
    /// current heading); else once the turn toward the fix is done (the heading within <see cref="ClimbHoldEntryCourseDeg"/> of
    /// the bearing to it), so the entry is judged on the direct course to the fix. A leg
    /// with no fix or exit altitude starts at once, for <see cref="BuildClimbHold"/> to refuse.
    /// </summary>
    private bool ClimbHoldStartsNow(PhaseContext ctx, ProcedureLeg leg)
    {
        if ((leg.FixPosition is not { } fix) || (leg.TargetAltitudeFt is not { } exitFt))
        {
            return true;
        }

        if (ctx.Aircraft.Altitude >= exitFt)
        {
            return false;
        }

        bool previousEndsAtFix = (_legIndex > 0) && string.Equals(Legs[_legIndex - 1].FixName, leg.FixName, StringComparison.OrdinalIgnoreCase);
        bool arrived = GeoMath.DistanceNm(ctx.Aircraft.Position, fix) < FixArrivalNm;
        var toFix = new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, fix));
        return previousEndsAtFix || arrived || (ctx.Aircraft.TrueHeading.AbsAngleTo(toFix) < ClimbHoldEntryCourseDeg);
    }

    /// <summary>
    /// The climb hold of a <see cref="ProcedureLegType.HoldToAltitude"/> leg: at its fix, on the leg's true inbound course and turn,
    /// its legs the published minutes or timed by altitude, the entry picked from the course flown to the fix, left at the leg's
    /// exit altitude.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The leg has no fix, true inbound course, turn or exit altitude: the obstacle departure loader marks such a clause uncoded, so
    /// no flown leg can lack one.
    /// </exception>
    private static HoldingPatternPhase BuildClimbHold(PhaseContext ctx, ProcedureLeg leg, int legIndex)
    {
        if (
            (leg.FixName is not { } name)
            || (leg.FixPosition is not { } fix)
            || (leg.HoldInboundTrueDeg is not { } inbound)
            || (leg.Turn is not { } turn)
            || (leg.TargetAltitudeFt is not { } exitFt)
        )
        {
            throw new InvalidOperationException(
                $"{ctx.Aircraft.Callsign}: climb hold leg {legIndex} at {leg.FixName ?? "(no fix)"} has no {MissingClimbHoldFields(leg)}"
            );
        }

        return new()
        {
            FixName = name,
            FixLat = fix.Lat,
            FixLon = fix.Lon,
            InboundCourse = inbound,
            LegLength = leg.HoldLegMinutes ?? 1.0,
            IsMinuteBased = true,
            LegTimeByAltitude = leg.HoldLegMinutes is null,
            Direction = turn,
            EntryFromCourseToFix = true,
            ClimbToAltitudeFt = exitFt,
        };
    }

    /// <summary>The fields a climb hold is flown by that <paramref name="leg"/> lacks, comma-separated.</summary>
    private static string MissingClimbHoldFields(ProcedureLeg leg)
    {
        (bool Missing, string Field)[] fields =
        [
            ((leg.FixName is null) || (leg.FixPosition is null), "fix"),
            (leg.HoldInboundTrueDeg is null, "true inbound course"),
            (leg.Turn is null, "turn"),
            (leg.TargetAltitudeFt is null, "exit altitude"),
        ];
        return string.Join(", ", fields.Where(f => f.Missing).Select(f => f.Field));
    }

    private static void LogClimbHoldStart(PhaseContext ctx, HoldingPatternPhase hold) =>
        Log.DepartureProcedureClimbingInTheHoldTo(ctx.Aircraft.Callsign, hold.FixName, hold.ClimbToAltitudeFt, hold.InboundCourse, hold.Direction);

    /// <summary>
    /// Ends a running climb hold as skipped (a lateral instruction, or this phase ending before the hold is left): the fix it has
    /// flown every lap is left behind the aircraft (<see cref="HoldingPatternPhase.RecordFixPassed"/>, nothing while still on its
    /// way to the fix), and the hold puts back the speed ceiling it found. Nothing when no climb hold runs.
    /// </summary>
    private void EndClimbHold(PhaseContext ctx)
    {
        if (_climbHold is null)
        {
            return;
        }

        _climbHold.RecordFixPassed(ctx.Aircraft);
        _climbHold.OnEnd(ctx, PhaseStatus.Skipped);
        _climbHold = null;
    }

    /// <summary>
    /// Flies a <see cref="ProcedureLegType.ClimbOverAirport"/> leg (<see cref="VcoaClimbSteering"/>): the orbit over the field, its
    /// centre fixed when the leg first ticks, until the aircraft leaves it at the leg's altitude for the field, or for the navaid or
    /// fix the VCOA crosses off the field (<see cref="LeavesForTheFix"/>); true on the crossing of the field or on leaving for the
    /// fix, so the leg sequences. Once it leaves the orbit for the field it flies to cross it until the leg ends, never back
    /// to the orbit.
    /// </summary>
    /// <exception cref="InvalidOperationException">The leg has no airport, airport position, orbit radius, turn or altitude.</exception>
    private bool FlyClimbOverAirport(PhaseContext ctx, ProcedureLeg leg)
    {
        (LatLon arp, double radiusNm, TurnDirection turn, string airport) = VcoaOrbit(ctx, leg, _legIndex);
        if (_vcoaOrbitCentre is not { } centre)
        {
            centre = VcoaClimbSteering.OrbitCentre(arp, radiusNm, turn, VcoaClimbSteering.TrackOverFieldTrue(leg, ctx.Aircraft));
            _vcoaOrbitCentre = centre;
            VcoaClimbSteering.LogClimbStart(ctx, airport, leg, radiusNm);
        }

        if (LeavesForTheFix(ctx, leg))
        {
            return true;
        }

        if ((!_vcoaCrossing) && (!VcoaClimbSteering.LeavesOrbit(ctx.Aircraft, leg, arp)))
        {
            VcoaClimbSteering.SteerOrbit(ctx, centre, radiusNm, turn);
            LogVcoaExcursion(ctx, leg, arp);
            return false;
        }

        bool leftOrbitThisTick = false;
        if (!_vcoaCrossing)
        {
            _vcoaCrossing = true;
            leftOrbitThisTick = true;
            VcoaClimbSteering.LogCrossing(ctx, airport);
        }

        VcoaClimbSteering.SteerToField(ctx, arp, turn, leftOrbitThisTick);
        if (!VcoaClimbSteering.CrossesField(ctx.Aircraft, leg, arp, airport, ctx.DeltaSeconds))
        {
            return false;
        }

        EndVcoaClimb(ctx);
        return true;
    }

    /// <summary>
    /// Whether the aircraft leaves the orbit for the navaid or fix the VCOA crosses off the field: the next leg is that crossing
    /// (<see cref="VcoaClimbSteering.IsVcoaCrossing"/>) and the aircraft is at or above the leg's altitude; the climb then ends here
    /// (<see cref="EndVcoaClimb"/>) and the leg sequences, with no crossing of the field. False otherwise, for the orbit and the
    /// field crossing to go on as before.
    /// </summary>
    private bool LeavesForTheFix(PhaseContext ctx, ProcedureLeg leg)
    {
        bool crossingNext = (_legIndex + 1 < Legs.Count) && VcoaClimbSteering.IsVcoaCrossing(Legs[_legIndex + 1]);
        if ((!crossingNext) || (leg.TargetAltitudeFt is not { } target) || (ctx.Aircraft.Altitude < target))
        {
            return false;
        }

        VcoaClimbSteering.LogLeavingForTheFix(ctx, Legs[_legIndex + 1]);
        EndVcoaClimb(ctx);
        return true;
    }

    /// <summary>
    /// The airport reference point, orbit radius, turn and airport (as logs name it and its runways are found by) a climb-over-airport
    /// leg is flown by.
    /// </summary>
    /// <exception cref="InvalidOperationException">The leg lacks one, or its altitude: the VCOA route builder sets them all.</exception>
    private static (LatLon Arp, double RadiusNm, TurnDirection Turn, string Airport) VcoaOrbit(PhaseContext ctx, ProcedureLeg leg, int legIndex)
    {
        if (
            (leg.FixPosition is { } arp)
            && (leg.OrbitRadiusNm is { } radiusNm)
            && (leg.Turn is { } turn)
            && (leg.AirportId is { } airport)
            && (leg.TargetAltitudeFt is not null)
        )
        {
            return (arp, radiusNm, turn, airport);
        }

        throw new InvalidOperationException(
            $"{ctx.Aircraft.Callsign}: climb-over-airport leg {legIndex} lacks its airport, airport position, orbit radius, turn or altitude"
        );
    }

    /// <summary>
    /// Ends a climb over the airport (the crossing, a lateral instruction, or this phase ending): the orbit's turn rate is put back to
    /// the standard, unless a controller's turn rate (TRATE) is in force. Nothing when none is flown.
    /// </summary>
    private void EndVcoaClimb(PhaseContext ctx)
    {
        if (_vcoaOrbitCentre is null)
        {
            return;
        }

        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = null;
        }

        _vcoaOrbitCentre = null;
        _vcoaCrossing = false;
        _vcoaExcursionLogged = false;
    }

    /// <summary>
    /// Logs, once per climb, an aircraft that has drifted past the climb over the airport's distance limit below the leg's altitude
    /// (wind the 30-degree orbit at the fit ceiling could not hold): the pilot accepts it and makes no call.
    /// </summary>
    private void LogVcoaExcursion(PhaseContext ctx, ProcedureLeg leg, LatLon arp)
    {
        double distanceNm = GeoMath.DistanceNm(ctx.Aircraft.Position, arp);
        if (
            _vcoaExcursionLogged
            || (leg.RemainWithinNm is not { } limitNm)
            || (distanceNm <= limitNm)
            || (ctx.Aircraft.Altitude >= leg.TargetAltitudeFt)
        )
        {
            return;
        }

        _vcoaExcursionLogged = true;
        Log.DepartureProcedureVCOAClimbNmFromOutside(ctx.Aircraft.Callsign, distanceNm, leg.AirportId, limitNm);
    }

    private static bool FlyToFix(PhaseContext ctx, ProcedureLeg leg)
    {
        if (leg.FixPosition is not { } fix)
        {
            return true;
        }
        ctx.Targets.TargetTrueHeading = new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, fix));
        return GeoMath.DistanceNm(ctx.Aircraft.Position, fix) < FixArrivalNm;
    }

    /// <summary>Fly a raw heading (VA/VI), or a wind-corrected ground track (CA/CI) via a synthetic anchor.</summary>
    private void SteerHeadingOrTrack(PhaseContext ctx, ProcedureLeg leg, bool asTrack)
    {
        if (leg.CourseMagnetic is not { } course)
        {
            return;
        }
        TrueHeading courseTrue = CourseLineTrue(ctx, leg, course, asTrack);

        if (asTrack && (CourseLineAnchor(leg) is { } anchor))
        {
            SteerCourseLine(ctx, anchor, courseTrue);
        }
        else
        {
            ctx.Targets.TargetTrueHeading = courseTrue;
        }

        TrueHeading turnGoal = TurnGoal(ctx, leg, courseTrue, asTrack);
        ctx.Targets.PreferredTurnDirection =
            ((leg.Turn is { } turn) && (ctx.Aircraft.TrueHeading.AbsAngleTo(turnGoal) >= HeadingEstablishedDeg)) ? turn : null;
    }

    /// <summary>
    /// The heading the published turn is judged against: a navaid-anchored leg steers an intercept heading up to 45 degrees off
    /// its course that swings back as the line closes, so the turn holds only while the heading is still turning toward that
    /// steering target, or it would carry the aircraft round past it; any other leg turns the published way until the heading
    /// is near the course.
    /// </summary>
    private static TrueHeading TurnGoal(PhaseContext ctx, ProcedureLeg leg, TrueHeading courseTrue, bool asTrack) =>
        ((asTrack) && (NavaidAnchored(leg)) && (ctx.Targets.TargetTrueHeading is { } target)) ? target : courseTrue;

    /// <summary>
    /// The point a course leg's line runs through: a navaid-anchored CA/CI leg's navaid (<see cref="NavaidAnchored"/>), else where
    /// the leg began.
    /// </summary>
    private LatLon? CourseLineAnchor(ProcedureLeg leg) => NavaidAnchored(leg) ? leg.FixPosition : _legEntryPosition;

    /// <summary>
    /// The true course of a leg's line: a navaid-anchored CA/CI leg's course is the navaid's radial, converted with the navaid's
    /// variation of record (<see cref="ResolveRadialDeclination"/>); any other converts with the aircraft's declination.
    /// </summary>
    private TrueHeading CourseLineTrue(PhaseContext ctx, ProcedureLeg leg, double course, bool asTrack) =>
        new MagneticHeading(course).ToTrue(((asTrack) && (NavaidAnchored(leg))) ? ResolveRadialDeclination(ctx, leg) : ctx.Aircraft.Declination);

    /// <summary>
    /// Whether a course-to-altitude or course-to-intercept leg flies the line through a navaid (a textual ODP's radial leg, which
    /// <c>OdpRouteResolver</c> anchors): a CIFP SID's CA/CI leg carries no fix position, and flies from where it began.
    /// </summary>
    private static bool NavaidAnchored(ProcedureLeg leg) =>
        (leg.Type is ProcedureLegType.CourseToAltitude or ProcedureLegType.CourseToIntercept) && (leg.FixPosition is not null);

    /// <summary>Proportional cross-track steering onto a course line through an anchor (intrinsic wind correction).</summary>
    private static void SteerCourseLine(PhaseContext ctx, LatLon anchor, TrueHeading courseTrue) =>
        ctx.Targets.TargetTrueHeading = CourseLineSteering.HeadingToward(ctx.Aircraft.Position, anchor, courseTrue);

    private bool Finish(PhaseContext ctx)
    {
        ctx.Targets.PreferredTurnDirection = null;
        ReleaseSpeedLimit(ctx);
        // Release any leg altitude cap — the remaining route's own crossing restrictions are
        // enforced by FlightPhysics.UpdateNavigation from here. A climb via target or a controller
        // altitude assignment outlives the coded legs, and so does the SID's published initial
        // altitude an unassigned IFR departure holds (7110.65 §4-3-2.e.5 / AIM 5-2-9.h.5).
        ctx.Targets.TargetAltitude =
            FlightPhysics.ClimbViaAltitude(ctx.Aircraft) ?? ctx.Targets.AssignedAltitude ?? ResolveSidHoldAltitude(ctx) ?? _climbCeiling;
        // The live route is replaced, so the speed reverts its fixes held apply, as on any route change.
        List<NavigationTarget> holders = NavigationCommandHandler.TakePendingSpeedReverts(ctx.Targets.NavigationRoute);
        ctx.Targets.NavigationRoute.Clear();

        // A joined direct-to-fix leg's fix is not flown by the legs (LegFliesTo), so it stays the route's first target.
        int start = 0;
        while ((start < PostRoute.Count) && LegFliesTo(PostRoute[start].Name))
        {
            start++;
        }

        // The leading pending fixes the coded legs flew are not re-added. A crossing speed a CFIX in the climb window put on
        // one has already reverted, and been cleared, as its leg sequenced (ApplyCrossingSpeedRevertAtFix), so this finds
        // nothing in normal flow. It stays as a guard for a phase restored from a snapshot taken before that hook ran,
        // whose flown fix still holds its revert: it reverts here rather than being lost with the fix.
        holders.AddRange(NavigationCommandHandler.TakePendingSpeedReverts(PostRoute.GetRange(0, start)));
        for (int i = start; i < PostRoute.Count; i++)
        {
            ctx.Targets.NavigationRoute.Add(PostRoute[i]);
        }

        JoinRouteAhead(ctx, holders);
        NavigationCommandHandler.ApplyTakenSpeedReverts(ctx.Aircraft, holders);
        _handedOver = true;

        Log.DepartureProcedureCodedLegsCompleteLoadedRoute(ctx.Aircraft.Callsign, ctx.Targets.NavigationRoute.Count);
        return true;
    }

    /// <summary>
    /// An obstacle departure that ends on course (<see cref="ProcedureLeg.JoinsRouteAhead"/> on its last leg) joins the route
    /// ahead: the leading route fixes already behind the aircraft are dropped, their pending speed reverts taken into
    /// <paramref name="holders"/> for the hand-over to apply, and the published turn onto course
    /// (<see cref="ProcedureLeg.OnCourseTurn"/>) is set toward the first fix left. The heading is set with the turn, as
    /// <c>InitialClimbPhase.SetupDepartureNavigation</c> does, because FlightPhysics clears the turn on its first tick otherwise.
    /// </summary>
    private void JoinRouteAhead(PhaseContext ctx, List<NavigationTarget> holders)
    {
        if ((Legs.Count == 0) || !Legs[^1].JoinsRouteAhead)
        {
            return;
        }

        List<NavigationTarget> route = ctx.Targets.NavigationRoute;
        while ((route.Count >= 2) && IsPast(ctx.Aircraft.Position, route[0].Position, route[1].Position))
        {
            holders.AddRange(NavigationCommandHandler.TakePendingSpeedReverts([route[0]]));
            route.RemoveAt(0);
        }

        if ((Legs[^1].OnCourseTurn is { } turn) && (route.Count > 0))
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, route[0].Position));
            ctx.Targets.PreferredTurnDirection = turn;
        }
    }

    /// <summary>
    /// Whether the aircraft is past <paramref name="fix"/> on the way to <paramref name="next"/>: the bearing from the fix to the
    /// aircraft is within 90° of the bearing from the fix to the next fix.
    /// </summary>
    private static bool IsPast(LatLon aircraft, LatLon fix, LatLon next) =>
        new TrueHeading(GeoMath.BearingTo(fix, next)).AbsAngleTo(new TrueHeading(GeoMath.BearingTo(fix, aircraft))) < 90.0;

    /// <summary>
    /// The altitude a lateral vector releases the climb to: the climb via target, else the controller's
    /// assignment, else — for an IFR departure flying with none — the SID's published initial altitude, never
    /// below the aircraft's current altitude (a vector is lateral-only and cannot command a descent: the pilot
    /// levels off where it is and awaits an altitude), else the resolved ceiling.
    /// </summary>
    private double ResolveReleaseAltitude(PhaseContext ctx) => ReleaseAltitude(ctx.Aircraft, ctx.Targets);

    /// <summary><see cref="ResolveReleaseAltitude"/> for <paramref name="aircraft"/> flying to <paramref name="targets"/>.</summary>
    private double ReleaseAltitude(AircraftState aircraft, ControlTargets targets)
    {
        if (FlightPhysics.ClimbViaAltitude(aircraft) is { } climbVia)
        {
            return climbVia;
        }

        if (targets.AssignedAltitude is { } assigned)
        {
            return assigned;
        }

        return SidHoldAltitude(aircraft) ?? _climbCeiling;
    }

    /// <summary>
    /// Where a SID departure is levelled below the altitude that ends its active heading or course leg: the altitude in force
    /// (<see cref="AltitudeInForceForCall"/>), the leg's coded heading or course as published and whether it is a course (a CA or
    /// FA leg), the leg's altitude, and whether the SID's PDC/TDLS hold holds it (a maintain, or a climb via whose top came from
    /// the PDC/TDLS) rather than a controller's own altitude (a climb via issued in flight or an assigned altitude).
    /// </summary>
    internal readonly record struct LevelOffBelowLegEnd(int LevelFt, MagneticHeading Course, bool IsCourse, int UntilFt, bool HeldBySidHold);

    /// <summary>
    /// Whether <paramref name="aircraft"/> flies a SID's VA, CA or FA leg levelled below the altitude that ends it
    /// (AIM 5-2-9.e.1 / 5-2-9.h.10): the altitude in force (<see cref="AltitudeInForceForCall"/>, never the target, which physics
    /// clears on capture) lies below the leg's altitude and the aircraft is within <see cref="FlightPhysics.AltitudeSnapFt"/> of
    /// it. An aircraft a published leg ceiling or a crossing levels sits below the altitude in force, and one that levelled above a
    /// hold sits above it, so neither is level. Null otherwise, on an obstacle departure (no active SID), and when the altitude
    /// in force is the filed ceiling.
    /// </summary>
    internal LevelOffBelowLegEnd? LevelledBelowAltitudeLegEnd(AircraftState aircraft)
    {
        if ((ActiveSidAltitudeLeg(aircraft) is not { } active) || (AltitudeInForceForCall(aircraft) is not { } inForce))
        {
            return null;
        }

        bool level = (inForce.AltitudeFt < active.UntilFt) && (Math.Abs(aircraft.Altitude - inForce.AltitudeFt) <= FlightPhysics.AltitudeSnapFt);
        if (!level)
        {
            return null;
        }

        return new LevelOffBelowLegEnd(
            (int)Math.Round(inForce.AltitudeFt),
            new MagneticHeading(active.CourseMagnetic),
            active.Leg.Type == ProcedureLegType.CourseToAltitude,
            (int)Math.Round(active.UntilFt),
            inForce.HeldBySidHold
        );
    }

    /// <summary>The active leg when it is a SID's VA, CA or FA leg with its altitude and coded heading or course; null otherwise.</summary>
    private (ProcedureLeg Leg, double UntilFt, double CourseMagnetic)? ActiveSidAltitudeLeg(AircraftState aircraft)
    {
        if (_overridden || (_legIndex >= Legs.Count) || (aircraft.Procedure.ActiveSidId is null))
        {
            return null;
        }

        ProcedureLeg leg = Legs[_legIndex];
        bool altitudeLeg = leg.Type is ProcedureLegType.HeadingToAltitude or ProcedureLegType.CourseToAltitude;
        return (altitudeLeg && (leg.TargetAltitudeFt is { } until) && (leg.CourseMagnetic is { } course)) ? (leg, until, course) : null;
    }

    /// <summary>
    /// The altitude in force for the request for higher, and whether it is the SID's PDC/TDLS hold: the top of a climb via the
    /// PDC/TDLS put in force (<see cref="AircraftProcedure.ClimbViaTopFromTdls"/>) or the SID's initial altitude itself
    /// (<see cref="SidInitialHold"/>), never raised to the aircraft's altitude; else a controller's own altitude, a climb via
    /// issued in flight (its raw flown top, <see cref="FlightPhysics.FlownClimbViaTopFt(AircraftState)"/>) or an assigned
    /// altitude. Null when neither governs (the filed ceiling).
    /// </summary>
    private (double AltitudeFt, bool HeldBySidHold)? AltitudeInForceForCall(AircraftState aircraft)
    {
        if (FlightPhysics.FlownClimbViaTopFt(aircraft) is { } flownTop)
        {
            return PdcClimbViaTop(aircraft) is { } top ? (top, true) : (flownTop, false);
        }

        if (aircraft.Targets.AssignedAltitude is { } assigned)
        {
            return (assigned, false);
        }

        return SidInitialHold(aircraft) is { } hold ? (hold, true) : null;
    }

    /// <summary>The top of a climb via the PDC/TDLS put in force ("CLIMB VIA SID EXC MAINT 3000FT"); null for any other.</summary>
    private static double? PdcClimbViaTop(AircraftState aircraft) =>
        (aircraft.Procedure.ClimbViaTopFromTdls && (aircraft.Procedure.ClimbViaTargetFt is { } top)) ? top : null;

    /// <summary>
    /// The altitude a coded-leg SID holds for an IFR departure with no controller altitude assignment: the SID's
    /// published initial altitude (the TDLS "maintain" altitude, 7110.65 §4-3-2.e.5 / AIM 5-2-9.h.5), never below
    /// the aircraft's current altitude, so that <see cref="Finish"/> and the lateral-vector release never command a
    /// descent. A leg's own at / at-or-below / between crossing window may still bring the aircraft down to the
    /// window top (<see cref="ApplyLegAltitudeCap"/> takes the minimum). Null when the altitude is the
    /// controller's (a CTO climb-to altitude arrives as <see cref="AssignedAltitude"/>; a climb via or a later
    /// assignment is tested ahead of every caller) or the flight is VFR, whose climb is unchanged.
    /// </summary>
    private double? ResolveSidHoldAltitude(PhaseContext ctx) => SidHoldAltitude(ctx.Aircraft);

    /// <summary>
    /// The SID hold altitude <paramref name="aircraft"/> flies while this phase flies its coded legs with no controller
    /// altitude (<see cref="ResolveSidHoldAltitude"/>): the cleared altitude a crossing given there is measured against.
    /// </summary>
    internal double? SidHoldAltitude(AircraftState aircraft) =>
        (SidInitialHold(aircraft) is { } sidInitial) ? Math.Max(aircraft.Altitude, sidInitial) : null;

    /// <summary>
    /// The SID's published initial altitude (the TDLS "maintain") for an IFR departure this phase flies with no CTO climb-to
    /// altitude (<see cref="AssignedAltitude"/>), as it stands, not raised to the aircraft's altitude; null otherwise.
    /// </summary>
    private int? SidInitialHold(AircraftState aircraft) =>
        ((AssignedAltitude is null) && (!aircraft.FlightPlan.IsVfr)) ? aircraft.Procedure.SidInitialAltitudeFt : null;

    private double ResolveClimbCeiling()
    {
        if (AssignedAltitude is { } assigned)
        {
            return assigned;
        }
        if (CruiseAltitude > 0)
        {
            return CruiseAltitude;
        }
        double highestRestriction = 0;
        foreach (ProcedureLeg leg in Legs)
        {
            if (leg.AltitudeRestriction is { } r && r.Altitude1Ft > highestRestriction)
            {
                highestRestriction = r.Altitude1Ft;
            }
            if (leg.TargetAltitudeFt is { } t && t > highestRestriction)
            {
                highestRestriction = t;
            }
        }
        return highestRestriction > 0 ? highestRestriction : 17000;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        if (IsAdditiveAirborneAdjustment(cmd))
        {
            return CommandAcceptance.Allowed;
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
            // The pilot keeps flying the SID laterally; a climb via or a forced altitude retargets the
            // vertical path (AIM 5-2-9.h.3, h.10). A crossing restriction stamps the pending route this
            // phase hands over, and the coded legs keep steering.
            or CanonicalCommandType.ClimbVia
            or CanonicalCommandType.CrossFix
            or CanonicalCommandType.ForceAltitude => CommandAcceptance.Allowed,
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    /// <summary>
    /// A proceed on course (<c>OC</c>) on the coded legs with no vector: the aircraft is already on course, so the next
    /// <see cref="OnCommandAccepted"/> of it keeps the legs and the pending post-route. False once a lateral instruction took
    /// the aircraft off them or the post-route is loaded, and while a climb hold or a VCOA's climb over the airport flies: the
    /// pilot is not on course there, so OC ends the procedure and turns on course from present position now.
    /// </summary>
    public bool TryKeepOnCourse()
    {
        _onCourseKept = (PendingRoute is not null) && !_handedOver && (_climbHold is null) && (_vcoaOrbitCentre is null);
        return _onCourseKept;
    }

    private bool _onCourseKept;

    public override void OnCommandAccepted(CanonicalCommandType cmd, PhaseContext ctx)
    {
        SpeedCeilingHold.OnCommandAccepted(cmd);
        bool keptOnCourse = (cmd == CanonicalCommandType.OnCourse) && _onCourseKept;
        _onCourseKept = false;

        // A lateral instruction (heading or direct-to) takes the aircraft off the coded procedure;
        // altitude/speed adjustments are additive and leave the procedure flying.
        bool lateralOverride =
            !keptOnCourse
            && cmd switch
            {
                CanonicalCommandType.FlyHeading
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
                or CanonicalCommandType.OnCourse => true,
                _ => false,
            };
        if (lateralOverride && !_overridden && !_handedOver)
        {
            // The instruction abandons the post-route: the speed reverts a crossing in the climb window left on it apply now,
            // before a later command of the same transmission sets speed, as a live route's reverts apply on a route change.
            _overridden = true;
            EndClimbHold(ctx);
            EndVcoaClimb(ctx);
            ReleaseSpeedLimit(ctx);
            ApplyAbandonedReverts(ctx);
        }
        NoteAltitudeCommand(cmd);
    }

    /// <summary>
    /// A controller "maintain" or forced altitude takes the altitude off the SID's vertical navigation; every accepted altitude
    /// command, a climb via or a crossing (which can assign a new altitude) among them, restarts the wait before a request for
    /// higher (<see cref="ControllerLevelOffSeconds"/>).
    /// </summary>
    private void NoteAltitudeCommand(CanonicalCommandType cmd)
    {
        bool maintain = (IsAltitudeFamilyCommand(cmd)) || (cmd == CanonicalCommandType.ForceAltitude);
        if (maintain)
        {
            _controllerAltitude = true;
        }

        if (maintain || (cmd is CanonicalCommandType.ClimbVia or CanonicalCommandType.CrossFix))
        {
            ControllerLevelOffSeconds = null;
        }
    }

    /// <summary>
    /// A phase that ends without its handover or a lateral instruction (the chain cleared) abandons the post-route here, so
    /// the speed reverts a crossing in the climb window left on it apply, as on any fix a route change drops. A lateral
    /// instruction applied them already (<see cref="OnCommandAccepted"/>).
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        EndClimbHold(ctx);
        EndVcoaClimb(ctx);
        ReleaseSpeedLimit(ctx);
        if (!_handedOver && !_overridden)
        {
            ApplyAbandonedReverts(ctx);
        }
    }

    /// <summary>
    /// Applies the speed reverts the abandoned post-route holds and clears them, so no later exit applies them again.
    /// </summary>
    private void ApplyAbandonedReverts(PhaseContext ctx)
    {
        List<NavigationTarget> holders = NavigationCommandHandler.TakePendingSpeedReverts(PostRoute);
        NavigationCommandHandler.ApplyTakenSpeedReverts(ctx.Aircraft, holders);
        foreach (NavigationTarget holder in holders)
        {
            NavigationCommandHandler.ClearSpeedReverts(holder);
        }
    }

    public override PhaseDto ToSnapshot() =>
        new DepartureProcedurePhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Legs = [.. Legs.Select(l => l.ToSnapshot())],
            PostRoute = [.. PostRoute.Select(t => t.ToSnapshot())],
            AssignedAltitude = AssignedAltitude,
            CruiseAltitude = CruiseAltitude,
            LegIndex = _legIndex,
            Overridden = _overridden,
            LegEntryPosition = _legEntryPosition,
            PreviousSignedCrossTrack = _previousSignedCrossTrack,
            LegElapsedSeconds = _legElapsedSeconds,
            DirectTurnPending = _directTurnPending,
            ControllerAltitude = _controllerAltitude ? true : null,
            RequestHigherMade = TrueOrNull(RequestHigherMade),
            ControllerLevelOffSeconds = ControllerLevelOffSeconds,
            ClimbHold = (HoldingPatternPhaseDto?)_climbHold?.ToSnapshot(),
            VcoaOrbitCentre = _vcoaOrbitCentre,
            VcoaCrossing = _vcoaCrossing ? true : null,
            VcoaExcursionLogged = _vcoaExcursionLogged ? true : null,
            SpeedLimitKts = SpeedCeilingHold.LimitKts,
            PriorSpeedCeilingKts = SpeedCeilingHold.PriorCeiling,
            OwnedSpeedCeilingKts = SpeedCeilingHold.OwnedCeiling,
            SpeedLimitEndedLeg = _speedLimitEndedOnLeg,
            SpeedLimitAltitudeReached = TrueOrNull(_speedLimitAltitudeReached),
        };

    public static DepartureProcedurePhase FromSnapshot(DepartureProcedurePhaseDto dto)
    {
        var phase = new DepartureProcedurePhase
        {
            Legs = [.. dto.Legs.Select(ProcedureLeg.FromSnapshot)],
            PostRoute = [.. dto.PostRoute.Select(NavigationTarget.FromSnapshot)],
            AssignedAltitude = dto.AssignedAltitude,
            CruiseAltitude = dto.CruiseAltitude,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._legIndex = dto.LegIndex;
        phase._overridden = dto.Overridden;
        phase._legEntryPosition = dto.LegEntryPosition;
        phase._previousSignedCrossTrack = dto.PreviousSignedCrossTrack;
        phase._legElapsedSeconds = dto.LegElapsedSeconds;
        phase._directTurnPending = dto.DirectTurnPending;
        phase._controllerAltitude = dto.ControllerAltitude ?? false;
        phase.RequestHigherMade = dto.RequestHigherMade == true;
        phase.ControllerLevelOffSeconds = dto.ControllerLevelOffSeconds;
        phase._climbHold = (dto.ClimbHold is { } climbHold) ? HoldingPatternPhase.FromSnapshot(climbHold) : null;
        phase._vcoaOrbitCentre = dto.VcoaOrbitCentre;
        phase._vcoaCrossing = dto.VcoaCrossing ?? false;
        phase._vcoaExcursionLogged = dto.VcoaExcursionLogged ?? false;
        phase.SpeedCeilingHold.Restore(dto.SpeedLimitKts, dto.PriorSpeedCeilingKts, dto.OwnedSpeedCeilingKts, cancelled: false);
        phase._speedLimitEndedOnLeg = dto.SpeedLimitEndedLeg;
        phase._speedLimitAltitudeReached = dto.SpeedLimitAltitudeReached == true;
        // Deterministic from Legs/AssignedAltitude/CruiseAltitude (all restored above) — recompute
        // rather than persist. OnStart is not called on restore.
        phase._climbCeiling = phase.ResolveClimbCeiling();
        return phase;
    }
}

internal static partial class DepartureProcedurePhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[DepartureProcedure] {Callsign}: started with {Count} coded legs, ceiling={Ceil:F0}ft")]
    internal static partial void DepartureProcedureStartedWithCodedLegsCeiling(this ILogger logger, string callsign, int count, double? ceil);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[DepartureProcedure] {Callsign}: airway leg {Idx} did not establish in {Sec:F0}s (xt={Xt:F1}nm) — sequencing"
    )]
    internal static partial void DepartureProcedureAirwayLegDidNotEstablish(this ILogger logger, string callsign, int idx, double sec, double xt);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[DepartureProcedure] {Callsign}: radial leg {Idx} did not establish in {Sec:F0}s (xt={Xt:F1}nm) — sequencing"
    )]
    internal static partial void DepartureProcedureRadialLegDidNotEstablish(this ILogger logger, string callsign, int idx, double sec, double xt);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[DepartureProcedure] {Callsign}: intercept leg {Idx} did not capture in {Sec:F0}s (xt={Xt:F1}nm) — sequencing"
    )]
    internal static partial void DepartureProcedureInterceptLegDidNotCapture(this ILogger logger, string callsign, int idx, double sec, double xt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[DepartureProcedure] {Callsign}: radial leg {Idx} did not cross in {Sec:F0}s — sequencing")]
    internal static partial void DepartureProcedureRadialLegDidNotCross(this ILogger logger, string callsign, int idx, double sec);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: radial leg {Idx} ({Radial:F1}°) carries no recorded declination "
            + "(restored from an older snapshot) — converting with the live {Decl:F1}°"
    )]
    internal static partial void DepartureProcedureRadialLegCarriesNoRecorded(
        this ILogger logger,
        string callsign,
        int idx,
        double radial,
        double decl
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: crossing speed at {Fix} reverted as its leg sequenced, target {Target}kt assigned {Assigned}kt"
    )]
    internal static partial void DepartureProcedureCrossingSpeedAtRevertedAs(
        this ILogger logger,
        string callsign,
        string fix,
        double? target,
        double? assigned
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: crossing at {Fix} ended as its leg sequenced, target {Target:F0}ft"
    )]
    internal static partial void DepartureProcedureCrossingAtEndedAsIts(this ILogger logger, string callsign, string fix, double? target);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: climbing in the {Fix} hold to {Alt:F0}ft (inbound {Crs:000}, {Dir})"
    )]
    internal static partial void DepartureProcedureClimbingInTheHoldTo(
        this ILogger logger,
        string callsign,
        string fix,
        double? alt,
        int crs,
        TurnDirection dir
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[DepartureProcedure] {Callsign}: VCOA climb {Dist:F2}nm from {Airport}, "
            + "outside its {Limit:F2}nm limit at no more than 30 degrees of bank"
    )]
    internal static partial void DepartureProcedureVCOAClimbNmFromOutside(
        this ILogger logger,
        string callsign,
        double dist,
        string? airport,
        double limit
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[DepartureProcedure] {Callsign}: coded legs complete, loaded {Count} route fixes")]
    internal static partial void DepartureProcedureCodedLegsCompleteLoadedRoute(this ILogger logger, string callsign, int count);
}
