using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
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

    /// <summary>Two consecutive fixes nearer than this are one spot: the leg between them has no course.</summary>
    private const double SameSpotNm = 0.01;

    private int _currentFixIndex;

    /// <summary>
    /// How the VI or CI leg into the fix at <c>FixIndex</c> is being flown (<see cref="FlyInterceptHeading"/>); null before any
    /// such leg starts. Kept in a snapshot; one from before it was kept restores null, and the leg decides it anew.
    /// </summary>
    private (int FixIndex, InterceptMode Mode)? _intercept;

    /// <summary>
    /// The coded turn direction this phase set for the leg it flies (<see cref="SetCodedTurn"/>), cleared as that leg ends
    /// (<see cref="EndCodedTurn"/>); null when it set none, or a controller's direct took the turn over.
    /// </summary>
    private TurnDirection? _codedTurn;

    /// <summary>
    /// Set by <see cref="RejoinAt"/>. When the direct of an AT-fix trigger fired while <see cref="SequenceCurrentFix"/> runs
    /// points this phase at a fix, that sequencing sets no coded turn, the controller's turn governing. Each sequencing clears
    /// it as it starts, then reads and clears it once the fix's triggers have fired; a <see cref="RejoinAt"/> outside sequencing
    /// leaves it set until the next sequencing clears it. Never kept in a snapshot: only the sequencing that clears it reads it.
    /// </summary>
    private bool _rejoinedThisSequence;

    /// <summary>
    /// The fix a controller's direct last pointed this phase at (<see cref="RejoinAt"/>): the course flown into it is the
    /// direct's, unknown to the coding, so <see cref="CourseIntoDeg"/> reads none there and no coded turn is set at it. Kept
    /// for the phase's life, a later direct replacing it, and in a snapshot; one from before it was kept restores null.
    /// </summary>
    private int? _rejoinedFixIndex;

    /// <summary>
    /// Where the aircraft was as the missed approach's first leg started after a CA, VA or FA climb
    /// (<see cref="ApproachClearance.MissedApproachFirstLegCourse"/>): the first leg's course is the bearing from it to the
    /// first fix, and the course into it the climb's (<see cref="LegCourseDeg"/>, <see cref="CourseIntoStartDeg"/>). Null
    /// otherwise, the first leg measured from the MAP; kept in a snapshot, one from before it was kept restores null.
    /// </summary>
    private LatLon? _firstLegStart;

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

    private List<ApproachFix> _fixes = [];

    /// <summary>Ordered fix sequence to fly (name, lat, lon, altitude, speed).</summary>
    public required IReadOnlyList<ApproachFix> Fixes
    {
        get => _fixes;
        init => _fixes = [.. value];
    }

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
    /// on a published segment (AIM 5-4-6.h.1); with none held, the assigned altitude, else the present one, is held from the
    /// fix sequenced.
    /// </summary>
    public bool KeepsAltitudeHold { get; init; }

    /// <summary>
    /// The fix index the phase starts from, skipping every fix already passed: set by an S-turn resume (the fix it was flying
    /// to when the S-turns began) and by a vectored CAPP's fixes after its intercept (0). The start skips forward past every
    /// fix the aircraft is then abeam of or beyond, never back. Null for every other approach navigation.
    /// </summary>
    internal int? ResumeFromFixIndex { get; init; }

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

        Log.ApproachNavInsideThePublishedFAFNo(ctx.Aircraft.Callsign);

        return false;
    }

    /// <summary>
    /// In place, the missed approach too: the leg is driven by its fix index, which a second <see cref="OnStart"/> would
    /// reset, and the hold puts the route to the current fix back.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    public override void OnStart(PhaseContext ctx)
    {
        // The missed approach's first leg is a new route: no fix the arrival sequenced is behind the aircraft on it. A later
        // leg (a lead-in, the rest after it, a re-fly) flies its own fixes anew; a missed fix passed before and not flown
        // again stays passed.
        if (IsMissedApproach)
        {
            StartMissedSequence(ctx);
        }

        _currentFixIndex = StartFixIndex(ctx);
        if (_currentFixIndex < Fixes.Count)
        {
            NavigateToCurrentFix(ctx);
            TurnOntoLeg(ctx);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachNavStartedAtFixFixes(ctx.Aircraft.Callsign, _currentFixIndex, Fixes.Count, string.Join(" → ", Fixes.Select(f => f.Name)));
        }
    }

    /// <summary>
    /// The sequenced fixes as this missed navigation starts: cleared on the missed approach's first leg
    /// (<see cref="IsFirstMissedLeg"/>), which records where it starts after a climb leg (<see cref="_firstLegStart"/>);
    /// otherwise only its own fixes are forgotten.
    /// </summary>
    private void StartMissedSequence(PhaseContext ctx)
    {
        if (IsFirstMissedLeg(ctx))
        {
            ctx.Targets.ClearSequencedFixes();
            _firstLegStart = (ctx.Aircraft.Phases?.ActiveApproach?.MissedApproachFirstLegCourse is not null) ? ctx.Aircraft.Position : null;
            return;
        }

        foreach (ApproachFix fix in Fixes)
        {
            ctx.Targets.ForgetFix(fix.Name);
        }
    }

    /// <summary>
    /// Whether this is the missed approach's first leg, flown on from the MAP: missed navigation with no missed navigation or
    /// missed hold directly before it in the phase list.
    /// </summary>
    private bool IsFirstMissedLeg(PhaseContext ctx) =>
        IsMissedApproach
        && !(
            (ctx.Aircraft.Phases is { } phases)
            && (phases.Phases.IndexOf(this) is var at and > 0)
            && (phases.Phases[at - 1] is ApproachNavigationPhase { IsMissedApproach: true } or HoldingPatternPhase { IsMissedApproachHold: true })
        );

    /// <summary>
    /// The fix the phase starts at: with <see cref="ResumeFromFixIndex"/> set (an S-turn resume, or a vectored CAPP's fixes
    /// after its intercept), that fix index, skipping every fix already passed; after a procedure turn, the first fix still
    /// ahead on the inbound line; otherwise the first fix.
    /// </summary>
    private int StartFixIndex(PhaseContext ctx)
    {
        if (ResumeFromFixIndex is { } resumeAt)
        {
            return FirstFixNotPassed(resumeAt, ctx);
        }

        return PostTurnJoin is { } join ? FirstFixAheadOnInbound(ctx.Aircraft.Position, join) : 0;
    }

    /// <summary>
    /// From <paramref name="fromIndex"/> on, the first fix the aircraft has not passed, or <c>Fixes.Count</c> when it has
    /// passed every one: never an index below <paramref name="fromIndex"/>. A fix is passed once the aircraft is abeam it or
    /// beyond on the course of the leg into it (<see cref="InboundBearingDeg"/>).
    /// </summary>
    internal int FirstFixNotPassed(int fromIndex, PhaseContext ctx)
    {
        int index = fromIndex;
        while ((index < Fixes.Count) && IsFixPassed(index, ctx))
        {
            index++;
        }

        return index;
    }

    /// <summary>Whether the aircraft is abeam the fix at <paramref name="index"/> or beyond it on the leg into it.</summary>
    private bool IsFixPassed(int index, PhaseContext ctx) =>
        (InboundBearingDeg(index, ctx) is { } bearing) && (GeoMath.AlongTrackDistanceNmRaw(ctx.Aircraft.Position, FixPosition(index), bearing) >= 0);

    /// <summary>
    /// The course of the leg into the fix at <paramref name="index"/>: from the nearest fix before it at least
    /// <see cref="SameSpotNm"/> away from it; with none, from it to the nearest such fix after it; with none either, the final
    /// approach course (the runway's); null with no runway in the context.
    /// </summary>
    private double? InboundBearingDeg(int index, PhaseContext ctx)
    {
        LatLon fix = FixPosition(index);
        if (NearestDistinctFix(index, -1) is { } before)
        {
            return GeoMath.BearingTo(FixPosition(before), fix);
        }

        if (NearestDistinctFix(index, 1) is { } after)
        {
            return GeoMath.BearingTo(fix, FixPosition(after));
        }

        return ctx.Runway?.TrueHeading.Degrees;
    }

    /// <summary>
    /// Walking from <paramref name="index"/> in <paramref name="step"/> (-1 back, +1 forward), the nearest fix at least
    /// <see cref="SameSpotNm"/> from the fix at <paramref name="index"/>; null when there is none.
    /// </summary>
    private int? NearestDistinctFix(int index, int step)
    {
        LatLon fix = FixPosition(index);
        for (int i = index + step; (i >= 0) && (i < Fixes.Count); i += step)
        {
            if (GeoMath.DistanceNm(FixPosition(i), fix) >= SameSpotNm)
            {
                return i;
            }
        }

        return null;
    }

    private LatLon FixPosition(int index) => new(Fixes[index].Latitude, Fixes[index].Longitude);

    /// <summary>
    /// A copy of this navigation, with the same configuration, that resumes it after S-turns given before the final approach
    /// fix: it starts at the fix this one is flying to, or a later one the aircraft has passed meanwhile.
    /// </summary>
    internal ApproachNavigationPhase CloneForSTurnResume() =>
        new()
        {
            Fixes = Fixes,
            PostTurnJoin = PostTurnJoin,
            IsMissedApproach = IsMissedApproach,
            KeepsAltitudeHold = KeepsAltitudeHold,
            ResumeFromFixIndex = _currentFixIndex,
            // A follower's latched spacing ceiling survives the S-turns, as it survives a snapshot.
            _spacingCeilingKts = _spacingCeilingKts,
        };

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
            return !FlyFinalHeading(ctx);
        }

        ApplyContinuousDescentTarget(ctx);
        if (!FlyInterceptHeading(ctx) && ShouldSequenceCurrentFix(ctx) && (SequenceCurrentFix(ctx) is { } done))
        {
            return done;
        }

        ApplyPreFinalSpacing(ctx);
        return false;
    }

    /// <summary>
    /// Whether the fix flown to is reached this tick: a fix flown over at its passage (<see cref="FlownOverAtPassage"/>: a
    /// coded turn of at least <see cref="FlyOverMinTurnDeg"/> and at most <see cref="MaxCodedTurnDeg"/> onto the next leg, or a
    /// published fly-over fix with a leg after it other than the FAF or MAP), once passed along the course it is flown over on
    /// (<see cref="FlyOverCourseFlown"/>); a fly-by fix with a following fix and a turn worth anticipating once the aircraft is
    /// past it along the next leg, inside its anticipation distance; any other fix, the FAF, MAP and last fix among them,
    /// within <see cref="FixArrivalThresholdNm"/>.
    /// </summary>
    private bool ShouldSequenceCurrentFix(PhaseContext ctx)
    {
        ApproachFix fix = Fixes[_currentFixIndex];
        var fixPosition = new LatLon(fix.Latitude, fix.Longitude);
        double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, fixPosition);
        if (FlyOverCourseFlown(ctx, fix) is { } course)
        {
            return GeoMath.AlongTrackDistanceNmRaw(ctx.Aircraft.Position, fixPosition, course) >= 0;
        }

        if ((_currentFixIndex >= Fixes.Count - 1) || fix.IsFlyOver)
        {
            return dist < FixArrivalThresholdNm;
        }

        ApproachFix nextFix = Fixes[_currentFixIndex + 1];
        double currentBearing = GeoMath.BearingTo(ctx.Aircraft.Position, fixPosition);
        double nextBearing = GeoMath.BearingTo(fixPosition, new LatLon(nextFix.Latitude, nextFix.Longitude));
        FlightPhysics.FlyByTurn turn = FlightPhysics.FlyByTurnFor(ctx.Aircraft, currentBearing, nextBearing, ctx.TurnModel);

        // As FlightPhysics.SequencingThreshold: whether the fix is flown with anticipation is decided without the roll-in lead,
        // which only moves the sequencing point of a fix already flown that way.
        bool anticipates = FlightPhysics.ComputeAnticipationDistanceNm(turn with { LeadNm = 0 }) > FixArrivalThresholdNm;
        double anticipationNm = anticipates ? FlightPhysics.ComputeAnticipationDistanceNm(turn) : 0;
        if ((anticipationNm <= FixArrivalThresholdNm) || (dist >= anticipationNm))
        {
            return dist < FixArrivalThresholdNm;
        }

        // For fly-by with anticipation, wait until along-track past the waypoint
        return GeoMath.AlongTrackDistanceNmRaw(ctx.Aircraft.Position, fixPosition, nextBearing) >= 0;
    }

    /// <summary>
    /// Sequences the fix reached: records it, fires the triggers at it and flies to the next. The tick's result when it ends
    /// here (false when a trigger ended the phase; true once every fix is flown and nothing is flown after them), else null.
    /// </summary>
    private bool? SequenceCurrentFix(PhaseContext ctx)
    {
        ApproachFix fix = Fixes[_currentFixIndex];
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachNavReachedFixAltFtIAS(
                ctx.Aircraft.Callsign,
                fix.Name,
                _currentFixIndex + 1,
                Fixes.Count,
                ctx.Aircraft.Altitude,
                ctx.Aircraft.IndicatedAirspeed
            );
        }

        // The coded turn onto the next leg, decided once as the fix is sequenced (CodedTurnOnto).
        TurnDirection? codedNext = CodedTurnOnto(_currentFixIndex + 1, ctx);
        _rejoinedThisSequence = false;
        _currentFixIndex++;
        EndCodedTurn(ctx);

        // A missed fix flown is behind the aircraft: a crossing there is unable as passed. The approach's own fixes are
        // left to the route's sequencing as before.
        if (IsMissedApproach)
        {
            ctx.Targets.RecordSequencedFix(fix.Name);
            ctx.Aircraft.Queue.MarkReachedFix(fix.Name, Fixes.Skip(_currentFixIndex).Select(f => f.Name));
        }

        // Before any AT-fix trigger fires, so an altitude that trigger assigns is held anew rather than released.
        SequenceAltitudeHold(ctx, fix.Name);

        // Fire any AT fix triggers in the command queue for this fix
        FlightPhysics.NotifyFixSequenced(ctx.Aircraft, fix.Name);
        bool rejoined = _rejoinedThisSequence;
        _rejoinedThisSequence = false;

        // A block that trigger fired may have ended this phase (a direct re-pointing the approach past it, a clear): it
        // flies nothing more.
        if (Status is PhaseStatus.Skipped or PhaseStatus.Completed)
        {
            return false;
        }

        if (_currentFixIndex >= Fixes.Count)
        {
            return !FlyFinalHeading(ctx);
        }

        NavigateToCurrentFix(ctx);
        if (!rejoined && (codedNext is { } coded))
        {
            SetCodedTurn(ctx, coded);
        }

        return null;
    }

    /// <summary>
    /// As the phase starts, the turn onto the leg to the fix flown to made the way the CIFP codes it
    /// (<see cref="CodedTurnOnto"/>), the long way round if need be: set once as the leg starts, as a controller's turn
    /// direction is, and cleared by the physics when the heading is reached. A fix with a VI or CI leg into it turns onto that
    /// leg's heading instead (<see cref="StartInterceptLeg"/>); one a controller's direct points at (<see cref="RejoinAt"/>)
    /// never turns the coded way.
    /// </summary>
    private void TurnOntoLeg(PhaseContext ctx)
    {
        if (CodedTurnOnto(_currentFixIndex, ctx) is { } coded)
        {
            SetCodedTurn(ctx, coded);
        }
    }

    /// <summary>
    /// The largest turn made the way a missed leg codes it, in degrees: beyond it the aircraft turns the short way, the coded
    /// direction not applied (a YAAT convention, settled with the owner).
    /// </summary>
    private const double MaxCodedTurnDeg = 270.0;

    /// <summary>
    /// The smallest turn the coded direction is set for, in degrees, exclusive: at this or less the shorter turn already is the
    /// coded way, with margin, so nothing is set (a YAAT judgement call, no FAA number).
    /// </summary>
    private const double MinCodedTurnDeg = 150.0;

    /// <summary>
    /// The smallest coded turn, in degrees, inclusive, for which the fix before the leg is flown over rather than flown by: a
    /// near reversal is not anticipated (the owner's ruling, a YAAT judgement call, no FAA number). Below it, down to
    /// <see cref="MinCodedTurnDeg"/>, the coded direction is set and the fix flown by.
    /// </summary>
    private const double FlyOverMinTurnDeg = 170.0;

    /// <summary>
    /// The turn from <paramref name="fromDeg"/> to <paramref name="toDeg"/> made the <paramref name="coded"/> way, in degrees
    /// [0, 360); null when either is unknown.
    /// </summary>
    private static double? CodedTurnDeg(TurnDirection coded, double? fromDeg, double? toDeg)
    {
        if ((fromDeg is not { } from) || (toDeg is not { } to))
        {
            return null;
        }

        double rightDeg = (((to - from) % 360.0) + 360.0) % 360.0;
        return (coded == TurnDirection.Right) ? rightDeg : ((360.0 - rightDeg) % 360.0);
    }

    /// <summary>
    /// The one measure of every coded turn: the direction a turn coded <paramref name="coded"/> is set to, from the true course
    /// flown into the turn point, <paramref name="inDeg"/>, to the true course flown out of it, <paramref name="outDeg"/>, never
    /// from the aircraft's heading. <paramref name="coded"/> when the turn made that way is more than
    /// <see cref="MinCodedTurnDeg"/> and at most <see cref="MaxCodedTurnDeg"/>; else null, the aircraft turning the short way.
    /// </summary>
    private static TurnDirection? CodedTurnSet(TurnDirection coded, double? inDeg, double? outDeg) => DecideCodedTurn(coded, inDeg, outDeg).Direction;

    /// <summary>
    /// The turn decision at a turn point, from numbers alone: the direction set for a turn coded <paramref name="coded"/>
    /// (<see cref="CodedTurnSet"/>'s rule: <paramref name="coded"/> when the turn made that way from the true course in,
    /// <paramref name="inDeg"/>, to the true course out, <paramref name="outDeg"/>, is more than <see cref="MinCodedTurnDeg"/>
    /// and at most <see cref="MaxCodedTurnDeg"/>), and whether the turn point is flown over rather than by: a coded turn of
    /// at least <see cref="FlyOverMinTurnDeg"/> and at most <see cref="MaxCodedTurnDeg"/>. A course unknown (null; the course
    /// into a fix a controller's direct pointed at) or no coded direction decides neither.
    /// </summary>
    internal static CodedTurnDecision DecideCodedTurn(TurnDirection? coded, double? inDeg, double? outDeg)
    {
        double? turnDeg = (coded is { } way) ? CodedTurnDeg(way, inDeg, outDeg) : null;
        TurnDirection? direction = (turnDeg is > MinCodedTurnDeg and <= MaxCodedTurnDeg) ? coded : null;
        return new CodedTurnDecision(direction, turnDeg is >= FlyOverMinTurnDeg and <= MaxCodedTurnDeg);
    }

    /// <summary>
    /// The outcome of <see cref="DecideCodedTurn"/>: the direction set for the turn (null: the short way) and whether the turn
    /// point is flown over.
    /// </summary>
    internal readonly record struct CodedTurnDecision(TurnDirection? Direction, bool FliesOver);

    /// <summary>
    /// The course of a leg into a fix: its published CF course, <paramref name="cfCourseDeg"/>, when it has one, else the
    /// bearing to the fix from the fix before it, <paramref name="bearingDeg"/>.
    /// </summary>
    internal static double? CfCourseOrBearingDeg(double? cfCourseDeg, double? bearingDeg) => cfCourseDeg ?? bearingDeg;

    /// <summary>
    /// Whether the turn direction in force, <paramref name="preferred"/>, is cleared as a leg ends: only while it is still the
    /// direction the phase set, <paramref name="phaseSet"/>; never a controller's, nor one a controller's direct took over
    /// (<see cref="HandTurnToController"/> leaves the phase none).
    /// </summary>
    internal static bool ClearsAtLegEnd(TurnDirection? phaseSet, TurnDirection? preferred) => (phaseSet is { } set) && (preferred == set);

    /// <summary>
    /// The direction set for the turn onto the leg into the fix at <paramref name="index"/> the CIFP codes
    /// (<see cref="ApproachFix.TurnDirection"/>; <see cref="CodedTurnSet"/>): from the course into the leg's start
    /// (<see cref="CourseIntoStartDeg"/>) to the leg's course (<see cref="LegCourseDeg"/>). Null past the last fix, for a fix
    /// with a VI or CI leg into it (<see cref="StartInterceptLeg"/>), or with no direction coded.
    /// </summary>
    private TurnDirection? CodedTurnOnto(int index, PhaseContext ctx) =>
        ((index < Fixes.Count) && (Fixes[index] is { InterceptBefore: null, TurnDirection: { } coded }))
            ? CodedTurnSet(coded, CourseIntoStartDeg(index, ctx), LegCourseDeg(index, ctx))
            : null;

    /// <summary>
    /// The true course flown into the fix at <paramref name="index"/>: none into the fix a controller's direct pointed this
    /// phase at (<see cref="_rejoinedFixIndex"/>); the course into it a VI or CI leg intercepted; else the course of the leg into
    /// it (<see cref="LegCourseDeg"/>).
    /// </summary>
    internal double? CourseIntoDeg(int index, PhaseContext ctx) =>
        (index == _rejoinedFixIndex) ? null
        : ((_intercept is { Mode: InterceptMode.Course } held) && (held.FixIndex == index) && (Fixes[index].InterceptBefore is { } leg))
            ? leg.InboundCourse.Degrees
        : LegCourseDeg(index, ctx);

    /// <summary>
    /// The true course flown into the start of the leg to the fix at <paramref name="index"/>: into the fix before it
    /// (<see cref="CourseIntoDeg"/>); for the first fix of the missed approach's first leg, the course flown into it
    /// (<see cref="FirstLegCourseInDeg"/>); else null.
    /// </summary>
    private double? CourseIntoStartDeg(int index, PhaseContext ctx) =>
        (index > 0) ? CourseIntoDeg(index - 1, ctx)
        : (IsFirstMissedLeg(ctx) && (ctx.Aircraft.Phases?.ActiveApproach is { } clearance)) ? FirstLegCourseInDeg(clearance, ctx)
        : null;

    /// <summary>
    /// The true course flown into the missed approach's first leg: after a CA, VA or FA climb (<see cref="_firstLegStart"/>),
    /// the climb leg's course (<see cref="ApproachClearance.MissedApproachFirstLegCourse"/>, turned true as the go-around flies
    /// it); else the final approach course flown to the MAP (<see cref="ApproachClearance.FinalApproachCourse"/>).
    /// </summary>
    private double FirstLegCourseInDeg(ApproachClearance clearance, PhaseContext ctx) =>
        ((_firstLegStart is not null) && (clearance.MissedApproachFirstLegCourse is { } climb))
            ? climb.TrueDirection(ctx.Aircraft.Declination).Degrees
            : clearance.FinalApproachCourse.Degrees;

    /// <summary>
    /// The true course of the leg into the fix at <paramref name="index"/>: from the second missed fix on, its CF course
    /// (<see cref="CodedLegCourseDeg"/>), else the bearing to it from the fix before it; for the first fix of the missed
    /// approach's first leg, the bearing to it from where that leg started after a climb leg (<see cref="_firstLegStart"/>),
    /// else from the MAP (<see cref="FirstLegMap"/>), its CF course not read; else null.
    /// </summary>
    internal double? LegCourseDeg(int index, PhaseContext ctx) =>
        (index > 0) ? CfCourseOrBearingDeg(CodedLegCourseDeg(index), GeoMath.BearingTo(FixPosition(index - 1), FixPosition(index)))
        : (_firstLegStart is { } start) ? GeoMath.BearingTo(start, FixPosition(0))
        : (FirstLegMap(ctx) is { } map) ? GeoMath.BearingTo(map, FixPosition(0))
        : null;

    /// <summary>
    /// The published true course of the CF leg into the fix at <paramref name="index"/> (<see cref="ApproachFix.LegTrueCourseDeg"/>);
    /// null for any other leg, and for the fix a controller's direct pointed this phase at (<see cref="_rejoinedFixIndex"/>), whose
    /// leg is the direct.
    /// </summary>
    private double? CodedLegCourseDeg(int index) => (index != _rejoinedFixIndex) ? Fixes[index].LegTrueCourseDeg : null;

    /// <summary>
    /// The MAP the missed approach's first leg starts at, read as the go-around reads it for its MAP gate: the procedure's named
    /// MAP fix (<see cref="ApproachCommandHandler.ExtractNamedMapFixPosition"/>), else the context runway's threshold. Null on
    /// any later leg, or with neither.
    /// </summary>
    private LatLon? FirstLegMap(PhaseContext ctx)
    {
        if (!IsFirstMissedLeg(ctx) || (ctx.Aircraft.Phases?.ActiveApproach is not { } clearance))
        {
            return null;
        }

        CifpApproachProcedure? procedure =
            clearance.Procedure ?? NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId);
        LatLon? named = (procedure is not null) ? ApproachCommandHandler.ExtractNamedMapFixPosition(procedure) : null;
        return named ?? ((ctx.Runway is { } runway) ? new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude) : null);
    }

    /// <summary>Sets <paramref name="coded"/> as the turn onto the leg starting and remembers it as this phase's.</summary>
    private void SetCodedTurn(PhaseContext ctx, TurnDirection coded)
    {
        ctx.Targets.PreferredTurnDirection = coded;
        _codedTurn = coded;
    }

    /// <summary>
    /// Ends the coded turn this phase set as its leg ends (a fix sequenced, a VI or CI leg turned to its course or direct)
    /// before the physics has spent it, so the next leg turns its own way: cleared only while it is still the direction this
    /// phase set, never a controller's.
    /// </summary>
    private void EndCodedTurn(PhaseContext ctx)
    {
        if (ClearsAtLegEnd(_codedTurn, ctx.Targets.PreferredTurnDirection))
        {
            ctx.Targets.PreferredTurnDirection = null;
        }

        _codedTurn = null;
    }

    /// <summary>The phase ended mid coded turn never leaves the direction it set (<see cref="EndCodedTurn"/>).</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus) => EndCodedTurn(ctx);

    /// <summary>
    /// On the missed approach, the closing VM heading or FM course past the last missed fix
    /// (<see cref="ApproachClearance.MissedApproachFinalHeading"/>), flown on every tick, levelling at the missed-approach
    /// altitude or holding the altitude reached: true while it is flown. It never ends by itself; a controller's vector clears
    /// the phase. False when these fixes end the missed approach with no such leg, or are not its published fixes.
    /// </summary>
    private bool FlyFinalHeading(PhaseContext ctx)
    {
        if (
            !IsMissedApproach
            || (ctx.Aircraft.Phases?.ActiveApproach is not { MissedApproachFinalHeading: { } leg } clearance)
            || (MissedTailOffset(Fixes, clearance.MissedApproachFixes) is null)
        )
        {
            return false;
        }

        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.TargetTrueHeading = HeadingFlown(ctx, leg.TrueDirection(ctx.Aircraft.Declination), leg.IsCourse);
        if (MissedApproachClimbFt(ctx) is { } climb)
        {
            ctx.Targets.TargetAltitude = climb;
        }

        return true;
    }

    /// <summary>A heading as it is; a course as the heading that holds it as a track in the wind.</summary>
    internal static TrueHeading HeadingFlown(PhaseContext ctx, TrueHeading headingOrCourse, bool isCourse) =>
        isCourse
            ? new TrueHeading(
                headingOrCourse.Degrees
                    + FlightPhysics.WindCorrectionAngleDeg(ctx.Aircraft, ctx.Weather, headingOrCourse.Degrees, ctx.ScenarioElapsedSeconds)
            )
            : headingOrCourse;

    /// <summary>
    /// On the missed approach, a VI or CI leg into the fix flown to (<see cref="ApproachFix.InterceptBefore"/>): its heading or
    /// course is flown, never a direct to the fix, until the course into the fix is intercepted (with the turn's lead), then
    /// that course is tracked to the fix. One that can never intercept (parallel to or diverging from the course, or meeting
    /// it past the fix) flies to the fix directly, decided as the leg starts. True while the heading or course is flown.
    /// </summary>
    private bool FlyInterceptHeading(PhaseContext ctx)
    {
        if (!IsMissedApproach || (Fixes[_currentFixIndex].InterceptBefore is not { } leg))
        {
            return false;
        }

        (InterceptMode mode, bool changed) = AdvanceIntercept(ctx, leg);
        if (mode == InterceptMode.Heading)
        {
            ctx.Targets.NavigationRoute.Clear();
            ctx.Targets.TargetTrueHeading = HeadingFlown(ctx, leg.TrueDirection(ctx.Aircraft.Declination), leg.IsCourse);
            return true;
        }

        if (changed || (ctx.Targets.NavigationRoute.Count == 0))
        {
            NavigateToCurrentFix(ctx);
        }

        return false;
    }

    /// <summary>
    /// The intercept's mode for the fix flown to, decided as its leg starts (<see cref="StartIntercept"/>) and turned to the
    /// course once the heading reaches it; whether this tick changed it.
    /// </summary>
    private (InterceptMode Mode, bool Changed) AdvanceIntercept(PhaseContext ctx, MissedApproachInterceptLeg leg)
    {
        InterceptMode was = ((_intercept is { } held) && (held.FixIndex == _currentFixIndex)) ? held.Mode : StartInterceptLeg(ctx, leg);
        InterceptMode mode = (was == InterceptMode.Heading) ? AfterHeadingTick(ctx, leg) : was;
        _intercept = (_currentFixIndex, mode);
        if (mode != was)
        {
            EndCodedTurn(ctx);
        }

        if ((mode != was) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachNav(
                ctx.Aircraft.Callsign,
                (mode == InterceptMode.Course) ? "intercepted the course into" : "abeam, the course never intercepted: direct",
                Fixes[_currentFixIndex].Name
            );
        }

        return (mode, mode != was);
    }

    /// <summary>
    /// The mode a VI or CI leg flown on its heading or course goes on in: the course once reached; direct to the fix once the
    /// aircraft is abeam or past it without reaching the course (a wind that keeps the track from closing on it); else the
    /// heading still.
    /// </summary>
    private InterceptMode AfterHeadingTick(PhaseContext ctx, MissedApproachInterceptLeg leg)
    {
        var geometry = InterceptGeometry.Of(ctx, FixPosition(_currentFixIndex), leg);
        return geometry.Reached ? InterceptMode.Course
            : (geometry.AlongTrackNm >= 0) ? InterceptMode.Direct
            : InterceptMode.Heading;
    }

    /// <summary>
    /// Starts the VI or CI leg into the fix flown to (<see cref="StartIntercept"/>): flown on its heading or course, the turn
    /// onto it is made the way the CIFP codes it (<see cref="ApproachFix.InterceptTurnDirection"/>), the long way round if
    /// need be, when that turn from the course into the leg's start (<see cref="CourseIntoStartDeg"/>) to its heading or
    /// course as published, never wind-corrected, is set (<see cref="CodedTurnSet"/>): set once as the leg starts and cleared
    /// by the physics when the heading is reached.
    /// </summary>
    private InterceptMode StartInterceptLeg(PhaseContext ctx, MissedApproachInterceptLeg leg)
    {
        InterceptMode mode = StartIntercept(ctx, leg);
        if (
            (mode == InterceptMode.Heading)
            && (Fixes[_currentFixIndex].InterceptTurnDirection is { } coded)
            && (CodedTurnSet(coded, CourseIntoStartDeg(_currentFixIndex, ctx), leg.TrueDirection(ctx.Aircraft.Declination).Degrees) is { } set)
        )
        {
            SetCodedTurn(ctx, set);
        }

        return mode;
    }

    /// <summary>
    /// How a VI or CI leg into the fix flown to starts: on its heading or course when it converges on the course into the fix
    /// before the fix, or is already within the turn's lead of it; otherwise direct to the fix, logged.
    /// </summary>
    private InterceptMode StartIntercept(PhaseContext ctx, MissedApproachInterceptLeg leg)
    {
        var geometry = InterceptGeometry.Of(ctx, FixPosition(_currentFixIndex), leg);
        if (geometry.CanIntercept)
        {
            return InterceptMode.Heading;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachNavTrueNeverInterceptsTheCourse(
                ctx.Aircraft.Callsign,
                leg.TrueDirection(ctx.Aircraft.Declination).Degrees,
                Fixes[_currentFixIndex].Name,
                geometry.CrossTrackNm
            );
        }

        return InterceptMode.Direct;
    }

    /// <summary>The true inbound course a route target to the fix flown to tracks: the intercepted course, else none.</summary>
    private double? InterceptedCourseDeg() =>
        ((_intercept is { Mode: InterceptMode.Course } held) && (held.FixIndex == _currentFixIndex) && (_currentFixIndex < Fixes.Count))
            ? Fixes[_currentFixIndex].InterceptBefore?.InboundCourse.Degrees
            : null;

    /// <summary>How a VI or CI leg into a missed fix is being flown.</summary>
    private enum InterceptMode
    {
        /// <summary>Its heading or course, toward the course into the fix.</summary>
        Heading,

        /// <summary>The course into the fix, intercepted, tracked to it.</summary>
        Course,

        /// <summary>
        /// Direct to the fix: the heading could never intercept the course before it, or reached the fix's abeam without
        /// intercepting it, or a controller's direct to the fix.
        /// </summary>
        Direct,
    }

    /// <summary>
    /// The aircraft against the course line into a missed fix and a VI or CI leg's heading: its signed cross-track
    /// (positive right of the course), the sine and cosine of the heading's angle off the course (positive sine: heading right
    /// of it, so moving right), its along-track distance to the fix (negative before it) and the cross-track at which the turn
    /// onto the course begins.
    /// </summary>
    private readonly record struct InterceptGeometry(double CrossTrackNm, double SinAngle, double CosAngle, double AlongTrackNm, double LeadNm)
    {
        /// <summary>Below this angle off the course a heading is parallel to it.</summary>
        private const double ParallelSine = 0.087;

        public static InterceptGeometry Of(PhaseContext ctx, LatLon fix, MissedApproachInterceptLeg leg)
        {
            double course = leg.InboundCourse.Degrees;
            double heading = leg.TrueDirection(ctx.Aircraft.Declination).Degrees;
            double angle = FlightPhysics.NormalizeAngle(heading - course) * Math.PI / 180.0;
            FlightPhysics.FlyByTurn turn = FlightPhysics.FlyByTurnFor(ctx.Aircraft, heading, course, ctx.TurnModel);
            return new InterceptGeometry(
                GeoMath.SignedCrossTrackDistanceNmRaw(ctx.Aircraft.Position, fix, course),
                Math.Sin(angle),
                Math.Cos(angle),
                GeoMath.AlongTrackDistanceNmRaw(ctx.Aircraft.Position, fix, course),
                FlightPhysics.ComputeAnticipationDistanceNm(turn) * Math.Abs(Math.Sin(angle))
            );
        }

        /// <summary>The heading closes on the course line.</summary>
        private bool Converges => (Math.Abs(SinAngle) >= ParallelSine) && ((CrossTrackNm * SinAngle) < 0);

        /// <summary>Within the turn's lead of the course line, or across it.</summary>
        public bool Reached => !Converges || (Math.Abs(CrossTrackNm) <= LeadNm);

        /// <summary>
        /// The heading meets the course before the fix, or the aircraft is within the turn's lead of a course it is not
        /// parallel to.
        /// </summary>
        public bool CanIntercept =>
            (Math.Abs(SinAngle) >= ParallelSine) && (Converges ? (InterceptAlongNm <= 0) : (Math.Abs(CrossTrackNm) <= LeadNm));

        /// <summary>Where the heading meets the course line, along the course from the fix (negative before it).</summary>
        private double InterceptAlongNm => AlongTrackNm + ((Math.Abs(CrossTrackNm) / Math.Abs(SinAngle)) * CosAngle);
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
    /// approach on from it, the fixes before it skipped (a direct to a fix on the cleared approach, AIM 5-4-6.h). On the missed
    /// approach a VI or CI leg into that fix is not flown: the direct goes to the fix.
    /// </summary>
    /// <param name="fixIndex">Index into <see cref="Fixes"/> of the fix to proceed direct to.</param>
    /// <param name="ctx">The context of the aircraft flying this phase.</param>
    internal void RejoinAt(int fixIndex, PhaseContext ctx)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fixIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(fixIndex, Fixes.Count);
        _currentFixIndex = fixIndex;

        // A controller's direct: the turn is the controller's from here, never cleared as this phase's coded one, nor overwritten
        // by the coded turn of a fix being sequenced as it is given (an AT-fix trigger's direct).
        HandTurnToController();
        _rejoinedThisSequence = true;
        _rejoinedFixIndex = fixIndex;
        if (IsMissedApproach && (Fixes[fixIndex].InterceptBefore is not null))
        {
            _intercept = (fixIndex, InterceptMode.Direct);
        }

        NavigateToCurrentFix(ctx);
    }

    /// <summary>
    /// Hands the turn to a controller's direct: the coded turn this phase set is forgotten, so it is never cleared as this
    /// phase's, and the turn direction stands as the controller leaves it.
    /// </summary>
    private void HandTurnToController() => _codedTurn = null;

    /// <summary>
    /// Gives each fix whose speed a crossing stamped (<see cref="ApproachFix.SpeedTransmissionId"/>) back the speed the
    /// approach publishes there — none where it publishes none — and clears the stamp (7110.65 5-7-1.d; AIM 4-4-12.f), as
    /// the route's own fixes are given theirs back. A crossing speed the cancelling instruction's own transmission made goes
    /// with them: the instruction runs after its block's crossing was written, so a speed given later in the same block is
    /// the newer instruction. Only a stamp newer than the cancelling transmission stays: one written before a deferred AT
    /// or conditional block fires the cancelling instruction under the older id it was queued under. The route keeps a
    /// same-block crossing instead
    /// (<see cref="Commands.NavigationCommandHandler.RestorePublishedSpeedsOfEarlierCrossings"/>); a stamp cleared on the fix
    /// the phase flies to takes the spacing ceiling written from it.
    /// </summary>
    /// <param name="transmissionId">The cancelling transmission.</param>
    /// <param name="published">The speeds the cleared approach publishes, by fix name.</param>
    internal void RestorePublishedSpeedsOfEarlierCrossings(int transmissionId, IReadOnlyDictionary<string, CifpSpeedRestriction> published)
    {
        for (int i = 0; i < _fixes.Count; i++)
        {
            ApproachFix fix = _fixes[i];
            if ((fix.SpeedTransmissionId is not { } stamp) || ((transmissionId != 0) && (stamp > transmissionId)))
            {
                continue;
            }

            CifpSpeedRestriction? restriction = published.GetValueOrDefault(fix.Name);
            _fixes[i] = fix with
            {
                SpeedKts = restriction?.SpeedKts,
                SpeedType = restriction?.Type ?? CifpSpeedRestrictionType.AtOrBelow,
                SpeedTransmissionId = null,
            };

            if (i == _currentFixIndex)
            {
                _spacingCeilingKts = null;
            }
        }
    }

    /// <summary>
    /// A fix sequenced: the next published segment releases a held controller's altitude. A lead-in that flies no published
    /// segment from the fix keeps the hold, or holds the assigned altitude, else the present one, from it when none is held
    /// (<see cref="ApproachAltitudeHold.HoldAssignedOrPresentAltitude"/>, AIM 5-4-7.f); one whose
    /// fix carried a crossing of the direct's own block holds, once it is flown, the maintain given in the crossing's own
    /// transmission when there is one (AIM 4-4-10.g Example 2; <see cref="ApproachFix.HoldAfterAltitudeFt"/>), else the
    /// altitude crossed at (7110.65 4-8-1.b.2). A lead-in whose last fix leads to a fix carrying a crossing of the direct's
    /// own block releases the hold to it: the crossing is flown from the held altitude (AIM 4-4-10.e).
    /// </summary>
    private void SequenceAltitudeHold(PhaseContext ctx, string fixName)
    {
        if (!KeepsAltitudeHold)
        {
            ApproachAltitudeHold.Release(ctx.Aircraft, $"sequenced {fixName}");
        }
        else if (LeadsIntoACrossing(ctx.Aircraft.Phases))
        {
            ApproachAltitudeHold.Release(ctx.Aircraft, $"crossing after {fixName}");
            ctx.Targets.AssignedAltitude = null;
        }
        else if (LeadInCrossingAt(_currentFixIndex - 1) is { } crossing)
        {
            double from = ctx.Targets.AssignedAltitude ?? (Math.Floor(ctx.Aircraft.Altitude / 100) * 100);
            HoldCrossedAltitude(ctx, Fixes[_currentFixIndex - 1].HoldAfterAltitudeFt ?? CrossingTargetFt(crossing, from), fixName);
        }
        else if (!ApproachAltitudeHold.IsHeld(ctx.Aircraft))
        {
            ApproachAltitudeHold.HoldAssignedOrPresentAltitude(ctx.Aircraft);
        }
    }

    /// <summary>
    /// The altitude held from a lead-in fix whose crossing was flown, the maintain given with the crossing or else the altitude
    /// crossed at, held as assigned to the first fix of the approach (AIM 5-4-7.f).
    /// </summary>
    private static void HoldCrossedAltitude(PhaseContext ctx, double crossed, string fixName)
    {
        if (ctx.Aircraft.Phases?.ActiveApproach is not { } clearance)
        {
            return;
        }

        ctx.Targets.AssignedAltitude = crossed;
        ctx.Targets.TargetAltitude = crossed;
        clearance.AltitudeHeldUntilEstablished = true;
        Log.ApproachNavCrossedHeldToTheApproach(ctx.Aircraft.Callsign, fixName, crossed);
    }

    /// <summary>
    /// Writes a controller's crossing on the fix at <paramref name="index"/> in place of its altitude, published or an earlier
    /// controller's (the latest instruction wins), and a crossing speed as a maximum.
    /// </summary>
    internal void StampCrossing(int index, CifpAltitudeRestriction altitude, int? speedKts, int transmissionId)
    {
        ApproachFix stamped = _fixes[index] with { Altitude = altitude, CrossingTransmissionId = transmissionId, HoldAfterAltitudeFt = null };
        _fixes[index] =
            (speedKts is { } speed)
                ? stamped with
                {
                    SpeedKts = speed,
                    SpeedType = CifpSpeedRestrictionType.AtOrBelow,
                    SpeedTransmissionId = transmissionId,
                }
                : stamped;
    }

    /// <summary>
    /// Gives the fix at <paramref name="index"/> back its published altitude restriction, a controller's crossing there
    /// cancelled by a later maintain (AIM 4-4-10.g); a crossing speed stays, as speed restrictions stand until the controller
    /// cancels them (7110.65 4-5-7.h.11 NOTE 1).
    /// </summary>
    internal void RestorePublishedAltitude(int index, CifpAltitudeRestriction? published) =>
        _fixes[index] = _fixes[index] with { Altitude = published, CrossingTransmissionId = null, HoldAfterAltitudeFt = null };

    /// <summary>
    /// Clears the mark of a crossing given in a kept direct's block (<see cref="ApproachFix.CrossingTransmissionId"/>) on each
    /// fix from <paramref name="from"/> marked before <paramref name="transmissionId"/>, or every mark when it is null, with
    /// the maintain held after it (<see cref="ApproachFix.HoldAfterAltitudeFt"/>). The crossing altitude stays on the fix, so
    /// the profile still honours it; a lead-in no longer flies it in place of a held altitude.
    /// </summary>
    internal void ClearCrossingMarks(int from, int? transmissionId)
    {
        for (int i = Math.Max(from, 0); i < _fixes.Count; i++)
        {
            if ((_fixes[i].CrossingTransmissionId is { } mark) && ((transmissionId is null) || (mark < transmissionId)))
            {
                _fixes[i] = _fixes[i] with { CrossingTransmissionId = null, HoldAfterAltitudeFt = null };
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="altitudeFt"/>, a maintain given in transmission <paramref name="transmissionId"/>, as the altitude
    /// held after each fix from <paramref name="from"/> whose crossing that transmission gave
    /// (<see cref="ApproachFix.HoldAfterAltitudeFt"/>).
    /// </summary>
    internal void HoldAfterCrossings(int from, int transmissionId, int altitudeFt)
    {
        for (int i = Math.Max(from, 0); i < _fixes.Count; i++)
        {
            if (_fixes[i].CrossingTransmissionId == transmissionId)
            {
                _fixes[i] = _fixes[i] with { HoldAfterAltitudeFt = altitudeFt };
            }
        }
    }

    /// <summary>
    /// Whether this phase has flown its last fix and the navigation phase after it flies to a fix carrying a crossing given
    /// in a kept direct's own block (<see cref="BlockCrossing"/>).
    /// </summary>
    private bool LeadsIntoACrossing(PhaseList? phases)
    {
        if ((phases is null) || (_currentFixIndex < Fixes.Count))
        {
            return false;
        }

        int index = phases.Phases.IndexOf(this);
        return (index >= 0)
            && (index + 1 < phases.Phases.Count)
            && (phases.Phases[index + 1] is ApproachNavigationPhase { Fixes.Count: > 0 } next)
            && (BlockCrossing(next.Fixes[Math.Min(next.CurrentFixIndex, next.Fixes.Count - 1)]) is not null);
    }

    /// <summary>
    /// The controller's crossing at <paramref name="fix"/> when it was given in a kept direct's own block
    /// (<see cref="ApproachFix.CrossingTransmissionId"/>), else null: a later maintain that omits an earlier crossing
    /// cancels it (AIM 4-4-10.g; 7110.65 4-2-5.b NOTE 1), so only the direct's own crossings act at a lead-in.
    /// </summary>
    private static CifpAltitudeRestriction? BlockCrossing(ApproachFix fix) =>
        (fix is { Altitude: { Source: CifpAltitudeRestrictionSource.Atc } crossing, CrossingTransmissionId: not null }) ? crossing : null;

    /// <summary>
    /// Navigates again to the fix flown to after a controller's crossing was written on the chain
    /// (<see cref="StampCrossing"/>): its speed is flown — unless an ATC speed is in force and the speed is published — and
    /// the look-ahead reads the speeds written ahead, a controller's crossing speed among them.
    /// </summary>
    internal void RefreshCurrentFix(PhaseContext ctx)
    {
        if (_currentFixIndex < Fixes.Count)
        {
            NavigateToCurrentFix(ctx);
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
        ctx.Targets.NavigationRoute.Add(CurrentFixTarget(ctx, fix, overflyLast && (_currentFixIndex == Fixes.Count - 1)));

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
        // Under an ATC speed the phase writes neither, the aircraft "will not meet any published speed restrictions" (7110.65
        // 5-7-2.e EXAMPLE NOTE), as ApplyPreFinalSpacing and FlightPhysics.PublishedSpeedApplies already hold — unless the
        // speed is a controller's own crossing, stamped on the fix, which stands under it.
        if ((fix.SpeedRestriction is { } restriction) && (!ctx.Targets.HasExplicitSpeedCommand || (fix.SpeedTransmissionId is not null)))
        {
            double speed = FixSpeedFlown(ctx, restriction);
            ctx.Targets.TargetSpeed = speed;
            _spacingCeilingKts = speed;
        }
    }

    /// <summary>
    /// The route target of the fix flown to: flown over when <paramref name="flyOver"/> or the fix is published fly-over
    /// (<see cref="ApproachFix.IsFlyOver"/>); on a course and turned at its passage when <see cref="FlyOverInboundDeg"/> gives
    /// one; else on the intercepted course into it, if any.
    /// </summary>
    private NavigationTarget CurrentFixTarget(PhaseContext ctx, ApproachFix fix, bool flyOver)
    {
        double? flyOverCourse = FlyOverInboundDeg(ctx);
        return new NavigationTarget
        {
            Name = fix.Name,
            Position = new LatLon(fix.Latitude, fix.Longitude),
            IsFlyOver = (flyOverCourse is not null) || flyOver || fix.IsFlyOver,
            InboundCourseTrueDeg = flyOverCourse ?? InterceptedCourseDeg(),
        };
    }

    /// <summary>
    /// The true course the fix flown to is flown over on when it is flown over the fix (<see cref="FlownOverAtPassage"/>: a
    /// coded turn, or a published fly-over fix with a leg after it other than the FAF or MAP): the intercepted course into it,
    /// else the bearing to it from where the aircraft is. Null for any other fix, flown by as published.
    /// </summary>
    private double? FlyOverInboundDeg(PhaseContext ctx) =>
        FlownOverAtPassage(_currentFixIndex, ctx)
            ? (InterceptedCourseDeg() ?? GeoMath.BearingTo(ctx.Aircraft.Position, FixPosition(_currentFixIndex)))
            : null;

    /// <summary>
    /// The course the route flies over the fix flown to on (<see cref="FlyOverInboundDeg"/>) while it is flown over the fix
    /// (<see cref="FlownOverAtPassage"/>: a coded turn, or a published fly-over fix with a leg after it other than the FAF or
    /// MAP): the fix is sequenced at its passage along that course, never anticipated. Null otherwise.
    /// </summary>
    private double? FlyOverCourseFlown(PhaseContext ctx, ApproachFix fix) =>
        (
            (ctx.Targets.NavigationRoute is [{ IsFlyOver: true, InboundCourseTrueDeg: { } course } target, ..])
            && (target.Name == fix.Name)
            && FlownOverAtPassage(_currentFixIndex, ctx)
        )
            ? course
            : null;

    /// <summary>
    /// Whether the fix at <paramref name="index"/> is flown over the fix rather than by it: the coded turn onto the leg after
    /// it is flown over the fix, or the fix is published fly-over with a leg after it and is neither the FAF nor the MAP
    /// (<see cref="DecideFixPassage"/>).
    /// </summary>
    private bool FlownOverAtPassage(int index, PhaseContext ctx) => DecideFixPassage(FixPassageInputsAt(index, ctx)).FlownOver;

    /// <summary>
    /// The inputs of the fly-over decision at <c>Fixes[index]</c> (<see cref="DecideFixPassage"/>): the fix's published
    /// fly-over flag, whether a leg follows it, its role, and the coded turn onto that leg
    /// (<see cref="ApproachFix.TurnDirection"/>) measured from the course into this fix (<see cref="CourseIntoDeg"/>) to that
    /// leg's course (<see cref="LegCourseDeg"/>). A leg into the next fix that is a VI or CI intercept carries no coded turn
    /// (<see cref="ApproachFix.InterceptBefore"/>); a fix with no leg after it has no turn either.
    /// </summary>
    private FixPassageInputs FixPassageInputsAt(int index, PhaseContext ctx)
    {
        ApproachFix fix = Fixes[index];
        if (index + 1 >= Fixes.Count)
        {
            return new FixPassageInputs(fix.IsFlyOver, false, fix.Role, null, null, null);
        }

        ApproachFix next = Fixes[index + 1];
        bool readsTurn = (next.InterceptBefore is null) && (next.TurnDirection is not null);
        return new FixPassageInputs(
            fix.IsFlyOver,
            true,
            fix.Role,
            readsTurn ? next.TurnDirection : null,
            readsTurn ? CourseIntoDeg(index, ctx) : null,
            readsTurn ? LegCourseDeg(index + 1, ctx) : null
        );
    }

    /// <summary>
    /// The inputs of the pure fly-over decision at a fix (<see cref="DecideFixPassage"/>): whether the fix is published
    /// fly-over, whether a leg follows it, its role, the coded turn onto that leg (null with none, or a VI or CI intercept
    /// into it) and the true courses into the fix and onto the leg after it in degrees.
    /// </summary>
    internal readonly record struct FixPassageInputs(
        bool IsFlyOver,
        bool HasLegAfter,
        CifpFixRole Role,
        TurnDirection? Coded,
        double? InDeg,
        double? OutDeg
    );

    /// <summary>
    /// The fly-over decision at a fix: whether it is flown over rather than by (a published fly-over fix with a leg after it
    /// other than the FAF or the MAP, or the coded turn onto the leg after it flown over the fix, <see cref="DecideCodedTurn"/>).
    /// </summary>
    internal readonly record struct FixPassageDecision(bool FlownOver);

    /// <summary>
    /// The fly-over decision at a fix from values alone (<see cref="FixPassageInputs"/>): a published fly-over fix with a leg
    /// after it other than the FAF or the MAP, or the coded turn onto the leg after it measured from
    /// <see cref="FixPassageInputs.InDeg"/> to <see cref="FixPassageInputs.OutDeg"/> (<see cref="DecideCodedTurn"/>) flown
    /// over the fix; no turn is read without a leg after the fix.
    /// </summary>
    internal static FixPassageDecision DecideFixPassage(FixPassageInputs inputs)
    {
        bool published = inputs.HasLegAfter && inputs.IsFlyOver && (inputs.Role is not (CifpFixRole.FAF or CifpFixRole.MAP));
        CodedTurnDecision turn = inputs.HasLegAfter ? DecideCodedTurn(inputs.Coded, inputs.InDeg, inputs.OutDeg) : default;
        return new FixPassageDecision(published || turn.FliesOver);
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
    /// The most a ceiling ahead lets the target stand above it per mile to its fix: 7110.65 4-8-1.h.2(a) NOTE, "Controllers
    /// should expect aircraft to descend at approximately 150-300 feet per nautical mile".
    /// </summary>
    private const double CeilingDescentFtPerNm = 300.0;

    /// <summary>
    /// How far off the track from the aircraft to the current fix an earlier fix may lie and still set the floor: the 1 NM of
    /// the published-path test a kept direct uses (<see cref="ApproachOnPath"/>, a YAAT convention).
    /// </summary>
    private const double SkippedFixOnTrackNm = 1.0;

    /// <summary>
    /// Sets <c>TargetAltitude</c> per tick to track the published 3°/6° glideslope extended back through the approach, so the
    /// aircraft descends continuously from CAPP onward. On the approach the profile is held between the segment's floor
    /// (<see cref="SegmentFloorFt"/>) and the ceilings ahead (<see cref="CeilingFt"/>): each at-or-below, window and mandatory
    /// altitude is met by its fix (AIM 5-4-5.b.2, 5-4-5.b NOTE 1, 4-4-10.e), and a floor beats a ceiling (AIM 5-4-5.b.1). The
    /// missed approach climbs to its own altitude, or at or above a published missed altitude holds its present altitude
    /// (<see cref="MissedApproachClimbFt"/>); with no published missed altitude it keeps the highest remaining floor.
    /// The aircraft never climbs to capture the profile from below. A lead-in that keeps a held altitude flies a controller's
    /// crossing at its fix instead (<see cref="FlyLeadInCrossing"/>).
    /// </summary>
    private void ApplyContinuousDescentTarget(PhaseContext ctx)
    {
        if (FlyLeadInCrossing(ctx))
        {
            return;
        }

        // A controller's altitude given outside the final approach fix is held until the next fix, climb or descent, even
        // below a published floor (AIM 5-4-7.f).
        if (ApproachAltitudeHold.IsHeld(ctx.Aircraft) && (ctx.Targets.AssignedAltitude is { } held))
        {
            ctx.Targets.TargetAltitude = held;
            return;
        }

        if (IsMissedApproach && (MissedApproachClimbFt(ctx) is { } climb))
        {
            ctx.Targets.TargetAltitude = climb;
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

        double target = (IsMissedApproach) ? NoClimbToProfile(ctx, Math.Max(gsAltitude, HighestPublishedFloorFt())) : SegmentTarget(ctx, gsAltitude);
        ctx.Targets.TargetAltitude = CappedByAssigned(ctx, target);
    }

    /// <summary>
    /// Cap by controller's assigned ceiling (only relevant when the GS-driven target would otherwise want a lower altitude —
    /// assigned is a clearance).
    /// </summary>
    private static double CappedByAssigned(PhaseContext ctx, double target) =>
        ((ctx.Targets.AssignedAltitude is { } asg) && (target > asg)) ? asg : target;

    /// <summary>
    /// On the missed approach, the altitude flown in place of the profile. The climb is the controller's altitude, climb or
    /// descent (AIM 4-4-10.g: the last clearance has precedence; the go-around clears one assigned before it), else, below
    /// it, the procedure's published missed-approach altitude (<see cref="ClimbToPublishedFt"/>), raised to the highest
    /// controller's crossing floor still ahead on the missed approach while the aircraft is below it (<see cref="AtcFloorAheadFt"/>).
    /// A controller's crossing at the fix flown to is flown from that climb, else from the present altitude. Never the present
    /// altitude below the published one. At or above the published altitude with none assigned and no crossing ahead, the
    /// present altitude held until the controller assigns one (<see cref="HoldAbovePublishedFt"/>); null with no published
    /// altitude (the profile then applies).
    /// </summary>
    private double? MissedApproachClimbFt(PhaseContext ctx)
    {
        double? climb = HigherOf(ctx.Targets.AssignedAltitude ?? CappedClimbToPublishedFt(ctx), AtcFloorAheadFt(ctx));
        if ((_currentFixIndex < Fixes.Count) && (Fixes[_currentFixIndex].Altitude is { Source: CifpAltitudeRestrictionSource.Atc } crossing))
        {
            return CrossingTargetFt(crossing, climb ?? ctx.Aircraft.Altitude);
        }

        return climb ?? HoldAbovePublishedFt(ctx.Aircraft, MissedFixesOf(ctx));
    }

    /// <summary>
    /// The altitude held at or above the published missed-approach altitude with nothing assigned: the present altitude to the
    /// nearest 100 ft, never below the published one (a climb through it levels there, not 100 ft past it), until the
    /// controller assigns one (<see cref="MissedApproachClimbFt"/>). Null below the published altitude, or when the procedure
    /// publishes none.
    /// </summary>
    internal static int? HoldAbovePublishedFt(AircraftState aircraft, IReadOnlyList<ApproachFix> missedFixes)
    {
        if ((PublishedMissedApproachAltitudeFt(missedFixes) is not { } published) || (aircraft.Altitude < published))
        {
            return null;
        }

        return Math.Max((int)published, (int)(Math.Round(aircraft.Altitude / 100.0, MidpointRounding.AwayFromZero) * 100));
    }

    private static double? HigherOf(double? a, double? b) => ((a is { } x) && (b is { } y)) ? Math.Max(x, y) : (a ?? b);

    /// <summary>
    /// The highest floor of a controller's crossing on the fixes still ahead, while the aircraft is at or below it (at it too,
    /// so the level-off at the floor holds it): an at or at-or-above crossing is climbed to from the direct, not only from its
    /// own fix; an at-or-below one caps only at its fix. The fixes ahead run on through the missed navigation phases that
    /// follow this one up to the hold, so a missed lead-in climbs to a crossing on the rest it leads to.
    /// </summary>
    private double? AtcFloorAheadFt(PhaseContext ctx)
    {
        double highest = HighestAtcFloorFt(Fixes, _currentFixIndex);
        if ((ctx.Aircraft.Phases is { } phases) && (phases.Phases.IndexOf(this) is var at and >= 0))
        {
            for (int i = at + 1; (i < phases.Phases.Count) && (phases.Phases[i] is ApproachNavigationPhase { IsMissedApproach: true } next); i++)
            {
                highest = Math.Max(highest, HighestAtcFloorFt(next.Fixes, 0));
            }
        }

        return ((highest > 0) && (highest >= ctx.Aircraft.Altitude)) ? highest : null;
    }

    private static double HighestAtcFloorFt(IReadOnlyList<ApproachFix> fixes, int from)
    {
        double highest = 0;
        for (int i = from; i < fixes.Count; i++)
        {
            if (fixes[i].Altitude is { Source: CifpAltitudeRestrictionSource.Atc } crossing)
            {
                highest = Math.Max(highest, FloorFt(crossing));
            }
        }

        return highest;
    }

    /// <summary>
    /// Where missed fixes flown, <paramref name="fixes"/>, start among the clearance's missed fixes
    /// <paramref name="published"/>: they are the tail of them, from the start or from a fix a re-fly began at, so fix
    /// <c>i</c> is published fix <c>offset + i</c>. Null when they are not that tail (a missed lead-in's fixes).
    /// </summary>
    internal static int? MissedTailOffset(IReadOnlyList<ApproachFix> fixes, IReadOnlyList<ApproachFix> published)
    {
        int offset = published.Count - fixes.Count;
        if (offset < 0)
        {
            return null;
        }

        for (int i = 0; i < fixes.Count; i++)
        {
            if (!fixes[i].Name.Equals(published[offset + i].Name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return offset;
    }

    /// <summary>The procedure's missed fixes as the clearance carries them, unstamped; this phase's when it carries none.</summary>
    private IReadOnlyList<ApproachFix> MissedFixesOf(PhaseContext ctx) =>
        (ctx.Aircraft.Phases?.ActiveApproach is { MissedApproachFixes.Count: > 0 } clearance) ? clearance.MissedApproachFixes : Fixes;

    /// <summary>
    /// The published missed-approach climb (<see cref="ClimbToPublishedFt"/>) no higher than the lowest published "at" or
    /// at-or-below altitude on the fixes still ahead (<see cref="PublishedMissedCapFt"/>), which holds until its fix is passed.
    /// A cap never commands a descent: above it the present altitude is held to the nearest 100 ft, never below the cap (no
    /// descent on the missed approach without a clearance; a climb that overshoots the cap levels on the hundred).
    /// </summary>
    private double? CappedClimbToPublishedFt(PhaseContext ctx)
    {
        if (ClimbToPublishedFt(ctx) is not { } published)
        {
            return null;
        }

        if (PublishedCapAheadFt(ctx) is not { } cap)
        {
            return published;
        }

        double held = Math.Round(ctx.Aircraft.Altitude / 100.0, MidpointRounding.AwayFromZero) * 100;
        return Math.Min(published, Math.Max(cap, held));
    }

    /// <summary>
    /// The lowest published cap on the fixes still ahead (<see cref="PublishedMissedCapFt"/>): this phase's from the fix flown
    /// to, then on through the missed navigation phases that follow it up to the hold, as <see cref="AtcFloorAheadFt"/> reads
    /// them, so a missed lead-in stays under a cap on the rest it leads to.
    /// </summary>
    private double? PublishedCapAheadFt(PhaseContext ctx)
    {
        double? lowest = PublishedMissedCapFt(Fixes, _currentFixIndex);
        if ((ctx.Aircraft.Phases is { } phases) && (phases.Phases.IndexOf(this) is var at and >= 0))
        {
            for (int i = at + 1; (i < phases.Phases.Count) && (phases.Phases[i] is ApproachNavigationPhase { IsMissedApproach: true } next); i++)
            {
                if (PublishedMissedCapFt(next.Fixes, 0) is { } cap)
                {
                    lowest = Math.Min(lowest ?? cap, cap);
                }
            }
        }

        return lowest;
    }

    /// <summary>The published missed-approach altitude while the aircraft is below it, else null.</summary>
    private double? ClimbToPublishedFt(PhaseContext ctx) =>
        ((PublishedMissedApproachAltitudeFt(MissedFixesOf(ctx)) is { } published) && (ctx.Aircraft.Altitude < published)) ? published : null;

    /// <summary>
    /// The procedure's published missed-approach altitude, the final holding altitude: the highest published floor (an "at",
    /// at-or-above or window bottom) over all its missed fixes, the hold's included (AIM 5-5-5.a.4: climb to the altitude
    /// specified in the missed approach procedure); with at-or-below altitudes only, the last one (the hold's, else the last
    /// leg's). It belongs to the procedure, so a skipped fix does not lower it; a controller's crossing is no published
    /// altitude. Earlier "at" and at-or-below altitudes cap the climb until their fix (<see cref="PublishedMissedCapFt"/>).
    /// Null when none publishes an altitude, or for no fixes.
    /// </summary>
    internal static double? PublishedMissedApproachAltitudeFt(IReadOnlyList<ApproachFix> missedFixes)
    {
        double highest = 0;
        double last = 0;
        foreach (ApproachFix fix in missedFixes)
        {
            if (fix.Altitude is { Source: not CifpAltitudeRestrictionSource.Atc } published)
            {
                highest = Math.Max(highest, FloorFt(published));
                last = published.Altitude1Ft;
            }
        }

        double altitude = (highest > 0) ? highest : last;
        return (altitude > 0) ? altitude : null;
    }

    /// <summary>
    /// The lowest published upper limit (an "at", an at-or-below, a window's top) on the missed fixes from
    /// <paramref name="from"/> on: the published missed climb goes no higher until that fix is passed (KOAK RNAV 12 Y: at or
    /// below 1,600 until HISIS, then 5,400). AIM 5-5-5.a.3: the pilot "complies with the missed approach instructions for the
    /// IAP being executed from the MAP, unless other missed approach instructions are specified by ATC", so a published "at"
    /// or at-or-below altitude on a missed fix is met at that fix and the climb past it waits until the fix is passed. A
    /// controller's crossing is not counted. Null when none is published.
    /// </summary>
    internal static double? PublishedMissedCapFt(IReadOnlyList<ApproachFix> missedFixes, int from)
    {
        double? cap = null;
        for (int i = Math.Max(from, 0); i < missedFixes.Count; i++)
        {
            if ((missedFixes[i].Altitude is { Source: not CifpAltitudeRestrictionSource.Atc } published) && (UpperLimitFt(published) is { } upper))
            {
                cap = Math.Min(cap ?? upper, upper);
            }
        }

        return cap;
    }

    /// <summary>
    /// The target on the approach: the 3° profile under the ceilings ahead and over the segment's floor. Below the floor the
    /// aircraft climbs to it (7110.65 4-8-1.b.2 NOTE 3: published altitudes apply once established; an ATC "at" or "at or
    /// above" crossing above it is a climb it flies); otherwise it does not climb to capture the profile from below.
    /// </summary>
    private double SegmentTarget(PhaseContext ctx, double gsAltitude)
    {
        double floor = SegmentFloorFt(ctx.Aircraft.Position);
        double ceiling = CeilingFt(ctx.Aircraft.Position);
        double profile = Math.Max(floor, Math.Min(gsAltitude, ceiling));
        double target = (ctx.Aircraft.Altitude < floor) ? floor : NoClimbToProfile(ctx, profile);
        if ((ceiling < gsAltitude) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachNavCeilingBelowTheProfileDescent(ctx.Aircraft.Callsign, ceiling, gsAltitude, target, floor);
        }

        return target;
    }

    /// <summary>
    /// On a lead-in that keeps a held altitude, a crossing of the direct's own block at the fix flown to is flown in place of
    /// the held or assigned altitude (AIM 4-4-10.e; 7110.65 4-8-1.b.2), from that altitude (<see cref="CrossingTargetFt"/>).
    /// False when the fix carries none.
    /// </summary>
    private bool FlyLeadInCrossing(PhaseContext ctx)
    {
        if (LeadInCrossingAt(_currentFixIndex) is not { } crossing)
        {
            return false;
        }

        ctx.Targets.TargetAltitude = CrossingTargetFt(crossing, ctx.Targets.AssignedAltitude ?? ctx.Aircraft.Altitude);
        return true;
    }

    /// <summary>
    /// The crossing given in a kept direct's own block (<see cref="BlockCrossing"/>) at the fix at <paramref name="index"/>
    /// when this is a lead-in that keeps a held altitude.
    /// </summary>
    private CifpAltitudeRestriction? LeadInCrossingAt(int index) =>
        (KeepsAltitudeHold && (index >= 0) && (index < Fixes.Count)) ? BlockCrossing(Fixes[index]) : null;

    /// <summary>
    /// The altitude a crossing is flown at from <paramref name="fromFt"/>: an "at" altitude itself; an "at or above" or "at or
    /// below" one only when <paramref name="fromFt"/> does not meet it; a window's nearer bound when outside it.
    /// </summary>
    private static double CrossingTargetFt(CifpAltitudeRestriction crossing, double fromFt) =>
        crossing switch
        {
            { Type: CifpAltitudeRestrictionType.AtOrAbove } => Math.Max(fromFt, crossing.Altitude1Ft),
            { Type: CifpAltitudeRestrictionType.AtOrBelow } => Math.Min(fromFt, crossing.Altitude1Ft),
            { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => Math.Clamp(fromFt, lower, crossing.Altitude1Ft),
            _ => crossing.Altitude1Ft,
        };

    /// <summary>A profile above the aircraft holds the lower of the assigned and present altitudes: no climb to capture it.</summary>
    private static double NoClimbToProfile(PhaseContext ctx, double profile) =>
        (profile > ctx.Aircraft.Altitude) ? Math.Min(ctx.Targets.AssignedAltitude ?? ctx.Aircraft.Altitude, ctx.Aircraft.Altitude) : profile;

    /// <summary>
    /// The floor of the segment flown: the next fix's, published or ATC, and that of each earlier fix of this phase still in
    /// force (<see cref="EarlierFloorInForce"/>), whose published minimum stands until the aircraft passes abeam it (AIM
    /// 5-4-7.f, 5-4-5.b.1). Zero when none has one.
    /// </summary>
    private double SegmentFloorFt(LatLon position)
    {
        if (_currentFixIndex >= Fixes.Count)
        {
            return 0;
        }

        ApproachFix next = Fixes[_currentFixIndex];
        double floor = FloorFt(next.Altitude);
        var nextAt = new LatLon(next.Latitude, next.Longitude);
        for (int i = 0; i < _currentFixIndex; i++)
        {
            if (EarlierFloorInForce(position, i, nextAt))
            {
                floor = Math.Max(floor, FloorFt(Fixes[i].Altitude));
            }
        }

        return floor;
    }

    /// <summary>
    /// Whether the fix at <paramref name="index"/>, before the current one, still sets the floor: the aircraft has not passed
    /// abeam it along its published course to the fix after it (the test fix sequencing uses), and it lies within
    /// <see cref="SkippedFixOnTrackNm"/> of the track from the aircraft to the current fix. A fix within the arrival threshold
    /// is one sequenced on reaching it, short of abeam on a straight course, and no longer counts.
    /// </summary>
    private bool EarlierFloorInForce(LatLon position, int index, LatLon nextAt)
    {
        var at = new LatLon(Fixes[index].Latitude, Fixes[index].Longitude);
        var following = new LatLon(Fixes[index + 1].Latitude, Fixes[index + 1].Longitude);
        bool beforeAbeam = GeoMath.AlongTrackDistanceNmRaw(position, at, GeoMath.BearingTo(at, following)) < 0;
        bool onTrack = Math.Abs(ApproachOnPath.CrossTrackNm(position, nextAt, at)) <= SkippedFixOnTrackNm;
        return beforeAbeam && onTrack && (GeoMath.DistanceNm(position, at) > FixArrivalThresholdNm);
    }

    /// <summary>
    /// The lowest of each upper limit ahead (an "at", an "at or below", a window's top) plus
    /// <see cref="CeilingDescentFtPerNm"/> for each mile along the route to its fix: the aircraft to the next fix, then fix to
    /// fix. Only fixes up to the final approach fix count: the final segment is flown on the profile, so an "at" at the
    /// runway or a step-down inside the FAF never pulls the target below it. Infinity when no fix counted has one.
    /// </summary>
    private double CeilingFt(LatLon position)
    {
        double ceiling = double.PositiveInfinity;
        double alongNm = 0;
        LatLon from = position;
        int end = (IndexOfFaf() is { } faf) ? faf + 1 : Fixes.Count;
        for (int i = _currentFixIndex; i < end; i++)
        {
            var at = new LatLon(Fixes[i].Latitude, Fixes[i].Longitude);
            alongNm += GeoMath.DistanceNm(from, at);
            from = at;
            if (UpperLimitFt(Fixes[i].Altitude) is { } upper)
            {
                ceiling = Math.Min(ceiling, upper + (CeilingDescentFtPerNm * alongNm));
            }
        }

        return ceiling;
    }

    /// <summary>The index in <see cref="Fixes"/> of the final approach fix, or null when none is marked.</summary>
    private int? IndexOfFaf()
    {
        for (int i = 0; i < Fixes.Count; i++)
        {
            if (Fixes[i].Role == CifpFixRole.FAF)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// The highest published floor on the remaining fixes: an at, at-or-above or glideslope-intercept altitude, or the lower
    /// bound of a window. Zero when none publishes one. The missed approach's floor only.
    /// </summary>
    private double HighestPublishedFloorFt()
    {
        double floor = 0;
        for (int i = _currentFixIndex; i < Fixes.Count; i++)
        {
            floor = Math.Max(floor, FloorFt(Fixes[i].Altitude));
        }

        return floor;
    }

    /// <summary>A restriction's floor: an at, at-or-above or glideslope-intercept altitude, or a window's bottom; else zero.</summary>
    private static double FloorFt(CifpAltitudeRestriction? restriction) =>
        restriction switch
        {
            {
                Type: CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.GlideSlopeIntercept,
            } alt => alt.Altitude1Ft,
            { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => lower,
            _ => 0,
        };

    /// <summary>A restriction's upper limit: an at or at-or-below altitude, or a window's top; else null.</summary>
    private static double? UpperLimitFt(CifpAltitudeRestriction? restriction) =>
        restriction?.Type is CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrBelow or CifpAltitudeRestrictionType.Between
            ? restriction.Altitude1Ft
            : null;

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
            ResumeFromFixIndex = ResumeFromFixIndex,
            InterceptFixIndex = _intercept?.FixIndex,
            InterceptMode = _intercept?.Mode.ToString(),
            CodedTurn = (int?)_codedTurn,
            RejoinedFixIndex = _rejoinedFixIndex,
            FirstLegStartLat = _firstLegStart?.Lat,
            FirstLegStartLon = _firstLegStart?.Lon,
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
            ResumeFromFixIndex = dto.ResumeFromFixIndex,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _currentFixIndex = dto.CurrentFixIndex,
            _spacingCeilingKts = dto.SpacingCeilingKts,
            _intercept = InterceptFromSnapshot(dto),
            _codedTurn = (TurnDirection?)dto.CodedTurn,
            _rejoinedFixIndex = dto.RejoinedFixIndex,
            _firstLegStart = FirstLegStartFromSnapshot(dto),
        };
        return phase;
    }

    private static LatLon? FirstLegStartFromSnapshot(ApproachNavigationPhaseDto dto) =>
        ((dto.FirstLegStartLat is { } lat) && (dto.FirstLegStartLon is { } lon)) ? new LatLon(lat, lon) : null;

    private static (int FixIndex, InterceptMode Mode)? InterceptFromSnapshot(ApproachNavigationPhaseDto dto) =>
        ((dto.InterceptFixIndex is { } fixIndex) && Enum.TryParse(dto.InterceptMode, out InterceptMode mode)) ? (fixIndex, mode) : null;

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

    /// <summary>
    /// The transmission (<see cref="Commands.DispatchContext.TransmissionId"/>) of the kept direct's block whose crossing
    /// was written on this fix (<see cref="Commands.ApproachDirectCrossings.Stamp"/>); null for a published restriction or a
    /// crossing carried from the route. Only a crossing given in a direct's own block is flown at a lead-in that keeps a
    /// held altitude: a later maintain that omits an earlier crossing cancels it (AIM 4-4-10.g; 7110.65 4-2-5.b NOTE 1).
    /// </summary>
    public int? CrossingTransmissionId { get; init; }

    /// <summary>
    /// The maintain given in the transmission of this fix's crossing (<see cref="CrossingTransmissionId"/>), whatever its order
    /// there: the altitude held from the fix once the crossing is flown at a lead-in (AIM 4-4-10.g Example 2). Null when that
    /// transmission gave none, and the altitude crossed at is held (7110.65 4-8-1.b.2). Written by whichever of
    /// <see cref="Commands.ApproachDirectCrossings.Stamp"/> and the maintain applies second, carried and cleared with the mark.
    /// </summary>
    public int? HoldAfterAltitudeFt { get; init; }

    /// <summary>
    /// The transmission of a controller's speed stamped on this fix (<see cref="ApproachNavigationPhase.StampCrossing"/>);
    /// null for a published speed. An ATC speed in force outranks a published speed but not a controller's own crossing
    /// speed (7110.65 5-7-2.e EXAMPLE NOTE; FlightPhysics.IsControllerSetSpeed).
    /// </summary>
    public int? SpeedTransmissionId { get; init; }

    /// <summary>The fix's speed restriction with its type, or null when it publishes no speed.</summary>
    public CifpSpeedRestriction? SpeedRestriction => SpeedKts is { } kts ? new CifpSpeedRestriction(kts, SpeedType) : null;

    /// <summary>
    /// On the missed approach, the VI or CI leg coded before this fix: its heading or course is flown until the course into the
    /// fix is intercepted, then that course to the fix (<see cref="ApproachNavigationPhase"/>). Null for every other fix,
    /// which is flown to directly.
    /// </summary>
    public MissedApproachInterceptLeg? InterceptBefore { get; init; }

    /// <summary>
    /// On the missed approach, the turn direction the CIFP codes on the leg flown to this fix: the turn onto that leg is made
    /// this way, the long way round if need be (<see cref="ApproachNavigationPhase"/>). Null with none coded, on a hold or arc
    /// leg (whose direction is the hold's or the arc's), on a fix a controller's direct flies to, and on every approach fix.
    /// </summary>
    public TurnDirection? TurnDirection { get; init; }

    /// <summary>
    /// On the missed approach, the turn direction the CIFP codes on the VI or CI leg flown before this fix
    /// (<see cref="InterceptBefore"/>): the turn onto its heading or course is made this way. Null with none coded, and on a fix
    /// a controller's direct flies to.
    /// </summary>
    public TurnDirection? InterceptTurnDirection { get; init; }

    /// <summary>
    /// On the missed approach, the true course of the CF leg flown to this fix, its published magnetic course converted with
    /// the declination it is charted against: a coded turn onto or after this leg is measured on it, not on the fix-to-fix
    /// bearing (<see cref="ApproachNavigationPhase"/>), from the second missed fix on: it is not read for the first missed fix.
    /// Null on any other leg, on a fix a controller's direct flies to, and on every approach fix.
    /// </summary>
    public double? LegTrueCourseDeg { get; init; }

    /// <summary>
    /// This fix as a controller's direct flies to it: directly, with no VI or CI leg into it, no coded turn onto its leg and no
    /// coded course (P/CG FLY HEADING); the controller's own turn direction, if any, governs.
    /// </summary>
    public ApproachFix FlownDirect() =>
        this with
        {
            InterceptBefore = null,
            TurnDirection = null,
            InterceptTurnDirection = null,
            LegTrueCourseDeg = null,
        };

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
            CrossingTransmissionId = CrossingTransmissionId,
            HoldAfterAltitudeFt = HoldAfterAltitudeFt,
            SpeedTransmissionId = SpeedTransmissionId,
            InterceptHeadingDeg = InterceptBefore?.Degrees,
            InterceptIsCourse = InterceptBefore?.IsCourse,
            InterceptInboundCourseDeg = InterceptBefore?.InboundCourse.Degrees,
            TurnDirection = (int?)TurnDirection,
            InterceptTurnDirection = (int?)InterceptTurnDirection,
            LegTrueCourseDeg = LegTrueCourseDeg,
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
            CrossingTransmissionId = dto.CrossingTransmissionId,
            HoldAfterAltitudeFt = dto.HoldAfterAltitudeFt,
            SpeedTransmissionId = dto.SpeedTransmissionId,
            InterceptBefore =
                (dto.InterceptHeadingDeg is { } headingDeg) && (dto.InterceptInboundCourseDeg is { } inboundDeg)
                    ? new MissedApproachInterceptLeg(headingDeg, dto.InterceptIsCourse == true, TrueHeading.FromSnapshot(inboundDeg))
                    : null,
            TurnDirection = (TurnDirection?)dto.TurnDirection,
            InterceptTurnDirection = (TurnDirection?)dto.InterceptTurnDirection,
            LegTrueCourseDeg = dto.LegTrueCourseDeg,
        };
}

/// <summary>
/// A missed approach leg flown on a heading (VA, VI, VM) or a course (CA, CI, FA, FM) rather than to a fix:
/// <paramref name="Degrees"/> is a heading's published magnetic value, turned true with the aircraft's declination as it is
/// flown, as an assigned heading is; or a course's true value, converted from the published magnetic course with the
/// declination it is charted against. A course is flown as a track, corrected for the wind; a heading as it is.
/// </summary>
public sealed record MissedApproachHeadingLeg(double Degrees, bool IsCourse)
{
    /// <summary>The heading or course as true: a heading turned with <paramref name="declination"/>, a course as it is.</summary>
    public TrueHeading TrueDirection(double declination) => IsCourse ? new TrueHeading(Degrees) : new MagneticHeading(Degrees).ToTrue(declination);
}

/// <summary>
/// A VI or CI leg flown before the fix that carries it (<see cref="ApproachFix.InterceptBefore"/>): its heading (magnetic,
/// as published) or course (true) is flown until <paramref name="InboundCourse"/>, the true course into that fix through
/// it, is intercepted, as <see cref="MissedApproachHeadingLeg"/> flies one.
/// </summary>
public sealed record MissedApproachInterceptLeg(double Degrees, bool IsCourse, TrueHeading InboundCourse)
{
    /// <summary>The heading or course as true: a heading turned with <paramref name="declination"/>, a course as it is.</summary>
    public TrueHeading TrueDirection(double declination) => IsCourse ? new TrueHeading(Degrees) : new MagneticHeading(Degrees).ToTrue(declination);
}

internal static partial class ApproachNavigationPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachNav] {Callsign}: inside the published FAF, no boundary hold")]
    internal static partial void ApproachNavInsideThePublishedFAFNo(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachNav] {Callsign}: started at fix {Index}, {Count} fixes [{Names}]")]
    internal static partial void ApproachNavStartedAtFixFixes(this ILogger logger, string callsign, int index, int count, string names);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachNav] {Callsign}: reached fix {Fix} ({Idx}/{Total}), alt={Alt:F0}ft, IAS={Ias:F0}kts")]
    internal static partial void ApproachNavReachedFixAltFtIAS(
        this ILogger logger,
        string callsign,
        string fix,
        int idx,
        int total,
        double alt,
        double ias
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachNav] {Callsign}: {Change} {Fix}")]
    internal static partial void ApproachNav(this ILogger logger, string callsign, string change, string fix);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachNav] {Callsign}: {Heading:F0} true never intercepts the course into {Fix} before it ({CrossTrack:F2} NM off): direct"
    )]
    internal static partial void ApproachNavTrueNeverInterceptsTheCourse(
        this ILogger logger,
        string callsign,
        double heading,
        string fix,
        double crossTrack
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachNav] {Callsign}: crossed {Fix}, {Altitude} held to the approach")]
    internal static partial void ApproachNavCrossedHeldToTheApproach(this ILogger logger, string callsign, string fix, double altitude);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachNav] {Callsign}: ceiling {Ceiling:F0} below the profile {Gs:F0}: descent target {Target:F0} (floor {Floor:F0})"
    )]
    internal static partial void ApproachNavCeilingBelowTheProfileDescent(
        this ILogger logger,
        string callsign,
        double ceiling,
        double gs,
        double target,
        double floor
    );
}
