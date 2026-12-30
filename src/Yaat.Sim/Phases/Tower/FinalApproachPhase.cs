using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Tracks 3° glideslope from current position to threshold.
/// Checks PhaseList-level landing clearance (CTL can be issued on
/// downwind/base, well before this phase activates).
/// Auto-triggers go-around if no clearance by published DA/MDA when available,
/// otherwise by 200ft AGL.
/// Completes when crossing the threshold.
/// Checks for illegal approach intercept (7110.65 §5-9-1) on
/// first tick when aircraft is established on the localizer.
/// </summary>
public sealed class FinalApproachPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("FinalApproachPhase");

    private const double AutoGoAroundAgl = 200.0;
    private const double NoClearanceWarningDistNm = 1.0;
    private const double MinimumsNoClearanceWarningBufferFt = 1000.0;

    /// <summary>Arm the lateral-alignment go-around inside this distance from the assigned runway's landing threshold (nm).</summary>
    private const double LateralGateArmDistNm = 1.0;

    /// <summary>
    /// Cross-track beyond which short final reads as not aligned (nm, ≈486 ft) — matches
    /// <c>LandingPhase.StabilizedXteNm</c> so nothing clears this gate only to fail the landing
    /// gate on lateral alone; ≈ ¾ of full-scale localizer deflection 1 nm out; about half the
    /// closest-parallel spacing this gate protects (OAK 28L/28R ≈ 1,000 ft).
    /// </summary>
    private const double LateralGateXteNm = 0.08;

    /// <summary>
    /// Continuous seconds off-course-and-not-converging before the go-around fires — looser than
    /// LandingPhase's 1 s stabilization grace because this gate fires much earlier on less information.
    /// </summary>
    private const double LateralGateSustainSeconds = 3.0;

    /// <summary>
    /// Floor (seconds) on the time-to-threshold used by the convergence test, so a very
    /// close-in sample can't demand an unbounded closure rate. The sim deliberately supports
    /// tight joins (short approach, close-in retargets) that roll out on centerline well
    /// inside ¼ nm; anything that realigns by the threshold is left to LandingPhase's
    /// stabilization gate to judge.
    /// </summary>
    private const double LateralGateMinTimeToThresholdSec = 3.0;

    /// <summary>
    /// The gate only accumulates while the aircraft's track is within this many degrees of the
    /// runway course — i.e. established inbound. A base-to-final rollout (a tight SA turn puts
    /// 1,000+ ft of cross-track at 0.2 nm mid-turn), an EF rejoin, or a CLAND sidestep/retarget
    /// sweep all carry a large track-to-course angle while maneuvering exactly as commanded;
    /// they are not "established and misaligned", which is what this gate exists to catch.
    /// </summary>
    private const double LateralGateEstablishedTrackDeg = 45.0;

    /// <summary>
    /// Seconds the gate stays disarmed after a controller-commanded runway retarget
    /// (<see cref="RetargetRunway"/>) — the aircraft starts far off the new centerline by
    /// construction and needs the sidestep to establish before alignment can be judged.
    /// </summary>
    private const double LateralGateRetargetGraceSec = 30.0;

    /// <summary>
    /// Distance from threshold at which the red <c>NoLndgClnc</c> datablock flash arms for a
    /// visual approach (no published minimums). Set earlier than the pilot's verbal short-final
    /// callout (<see cref="NoClearanceWarningDistNm"/>) so the RPO sees the warning and has time
    /// to react before the aircraft reaches short final. Instrument approaches arm the flash at
    /// the published minimums buffer (<see cref="MinimumsNoClearanceWarningBufferFt"/>), already
    /// ~3.8 nm out on a 3° glideslope, so they keep their earlier timing.
    /// </summary>
    private const double NoClearanceFlashDistNm = 2.0;
    private const double InterceptCrossTrackThresholdNm = 0.1;
    private const double InterceptHeadingThresholdDeg = 15.0;

    /// <summary>
    /// Lateral-established gate for starting the glideslope descent: the aircraft's ground track must be
    /// within this many degrees of the final approach course (well inside the 7110.65 §5-9-2 intercept
    /// ceiling) before glideslope capture, so it does not descend while still slewing onto course.
    /// </summary>
    private const double GsEstablishedHeadingDeg = 5.0;

    /// <summary>Cross-track tolerance for the glideslope lateral-established gate ("on centerline").</summary>
    private const double GsEstablishedCrossTrackNm = 0.15;

    private const double AimPointMinNm = 0.1;

    /// <summary>
    /// Default / floor distance from threshold by which the aircraft settles at FAS, used when the
    /// aircraft has no per-aircraft settle distance assigned (pre-feature recordings, direct-construct
    /// test aircraft). Anchored between the VMC 500-ft (~1.6 NM on a 3° GS) and IMC 1000-ft (~3.2 NM)
    /// stabilized approach gates per FAA AC 120-71 / InFO 11009. The kinematic FAS trigger is computed
    /// as <c>reachGate + bleedDistance</c> so the aircraft hits FAS at the reach-gate distance
    /// regardless of how much speed it had to bleed. Spawned aircraft instead carry a per-aircraft
    /// reach gate (<see cref="FinalApproachSpeedVariety"/>) that shifts this outward for variety;
    /// see <see cref="EffectiveFasReachGateNm"/>.
    /// </summary>
    internal const double FasReachGateNm = 2.0;

    /// <summary>
    /// Upper bound on the kinematic FAS trigger: never start the FAS deceleration
    /// earlier than this. Preserves the prior fixed 5.0 NM behavior as a safety cap
    /// for unusually fast or unusually slow-decelerating aircraft.
    /// </summary>
    private const double MaxFasTriggerNm = 5.0;

    /// <summary>
    /// Distance from threshold by which the aircraft must be settled at configuration
    /// speed (1.3·Vref). Sized so heavies arriving hot (typically at 1.6·Vref from the
    /// OnFinal spawn formula or InterceptCoursePhase handoff) finish their first-stage
    /// bleed before the stabilized-approach window begins (FAA AC 120-71 / InFO 11009),
    /// leaving the second-stage FAS bleed to settle inside <see cref="FasReachGateNm"/>.
    /// Mirrors the <c>1.3·FAS</c> step that <see cref="Approach.InterceptCoursePhase"/>
    /// applies for vectored aircraft — re-applied here for OnFinal spawns and for any
    /// aircraft that reach FinalApproachPhase still above the configuration band.
    /// </summary>
    private const double ConfigReachGateNm = 5.0;

    /// <summary>
    /// Upper bound on the configuration reach gate as it slides outward with a large per-aircraft FAS
    /// reach gate. Keeps even a far early-slower's first-stage (1.3·Vref) bleed from starting absurdly
    /// early; typical ILS FAFs sit 5-7 NM out. Above the 2.0 NM floor the offset is preserved
    /// (config = FAS + 3.0 NM) until this cap clamps it, always leaving a plateau ≥ ~2 NM.
    /// </summary>
    private const double ConfigReachCapNm = 7.0;

    /// <summary>
    /// Baseline upper bound on the kinematic configuration trigger — the bleed-start distance, which
    /// slides outward with the per-aircraft reach gate as <c>configReach + (MaxConfigTriggerNm −
    /// ConfigReachGateNm)</c>. At the 2.0 NM floor this is the original 8.0 NM (typical ILS FAFs sit
    /// 5-7 NM out); it reaches ~10 NM only for the far early-slower tail, where 1.3·Vref that far out
    /// is still a legal, non-draggy speed. Caps the start so even a slow-decelerating heavy doesn't
    /// begin the configuration bleed absurdly early.
    /// </summary>
    internal const double MaxConfigTriggerNm = 8.0;

    /// <summary>
    /// Configuration speed multiplier on Vref. 1.3·Vref is the unstabilized-approach
    /// gate (FAA AC 120-71 / InFO 11009) — held as a configuration target lets the
    /// aircraft be at flap-extended approach speed by the stabilization window, then
    /// bleed to Vref in the last 2 NM. Same multiplier used by InterceptCoursePhase.
    /// </summary>
    internal const double ConfigSpeedMultiplier = 1.3;

    /// <summary>
    /// Headroom (nm) beyond the approach-flap reach gate within which the clean→approach-flap bleed may start.
    /// The kinematic trigger is <c>gate + bleed distance</c>, capped at <c>gate + this</c>; a 25-kt bleed at
    /// typical jet decel rates needs ~1 nm, so the cap only binds for unusually slow-decelerating types.
    /// </summary>
    internal const double ApproachFlapTriggerHeadroomNm = 3.0;

    /// <summary>
    /// Time-to-threshold (seconds) inside which the follower stops chasing the
    /// leader and just stabilizes for landing. Committed to the approach at this
    /// point — either land or go around; chasing risks tripping the unstabilized
    /// gate (IAS &gt; 1.3·Vref). At ~75 kt this is ≈1.25 nm ≈ 400 ft AGL on a 3° GS,
    /// firmly inside the industry VMC 500-ft stabilized gate (FAA AC 120-71 /
    /// InFO 11009) and well below the 1000-ft IMC gate.
    /// </summary>
    internal const double StabilizationWindowSeconds = 60.0;

    /// <summary>
    /// Minimum distance-to-threshold (nm) outside which a following aircraft may self-initiate a
    /// shallow spacing S-turn (AIM 4-3-5). Inside this the aircraft is committed to the approach —
    /// no lateral maneuvering; the FAS/stabilization/go-around logic governs. Matches the five miles of
    /// <see cref="ApproachGateDatabase.InsideFafCeilingNm"/>, the §5-7-1.b.4 speed window's outer bound.
    /// </summary>
    private const double STurnSpacingFloorNm = 5.0;

    /// <summary>
    /// Cooldown (seconds) after a spacing S-turn resumes the final before another may fire, so a
    /// follower that's still tight can't stack S-turns every tick. Inherited by the resume phase.
    /// </summary>
    private const double STurnSpacingCooldownSeconds = 45.0;

    /// <summary>
    /// Maximum FAC-vs-runway-heading difference at which an approach is considered "aligned"
    /// for establishment-check fallback purposes. Below this, the runway-heading branch is
    /// allowed (Issue #101 mag-variation tolerance); above it, only the FAC counts as
    /// established. ~10° leaves headroom for the largest mag-variation discrepancies in CONUS
    /// while still excluding genuine offset approaches like KCCR S19R (~18° offset).
    /// </summary>
    private const double IsAlignedToleranceDeg = 10.0;

    /// <summary>
    /// AGL at which the visual-alignment ramp begins for a small (CIFP/mag-var-rounding)
    /// FAC offset. Below this altitude the steering reference (cross-track course AND
    /// lateral anchor) blends from the published FAC toward the runway centerline,
    /// completing by <see cref="MagVarRampEndAgl"/>. 300 ft AGL gives the aircraft enough
    /// time to converge laterally onto the centerline at gentle bank (≤ ~1° for a typical
    /// 3° offset) before flare. Treated as straight-in per AIM 5-4-20.3 (offsets &lt; 30°
    /// from runway alignment).
    /// </summary>
    private const double MagVarRampStartAgl = 300.0;

    /// <summary>
    /// AGL at which the small-offset alignment ramp completes. Anchored at 50 ft AGL —
    /// above the AGL-primary FinalApproach handoff (now <c>agl &lt; 30 || (distNm &lt;
    /// 0.05 &amp;&amp; agl &lt; 50)</c>) so the lerp finishes before LandingPhase takes
    /// over, and close to the AIM 5-4-20.3 visual-segment guidance (transition to visual
    /// reference around 50 ft AGL on a 3° glideslope).
    /// </summary>
    private const double MagVarRampEndAgl = 50.0;

    /// <summary>
    /// Buffer (ft) added above the published MAP-altitude AGL to derive the genuine-offset
    /// ramp start. For non-precision approaches the MAP altitude is the published MDA — a
    /// reasonable DA proxy. The buffer puts the ramp start ~300 ft above DA so the
    /// alignment maneuver overlaps the visual segment per AIM 5-4-16.7.4 (stabilized BY
    /// SAP). FAACIFP18 doesn't publish actual DA on procedure continuation records, so
    /// MAP-altitude + buffer is the closest we can get without commercial NavData.
    /// </summary>
    private const double OffsetRampStartBufferAgl = 300.0;

    /// <summary>
    /// Floor for the genuine-offset ramp start AGL when MAP altitude is unavailable, very
    /// low (precision approach with MAP at threshold), or otherwise produces a too-narrow
    /// window above SAP. 700 ft AGL guarantees at least 200 ft of ramp window above
    /// <see cref="OffsetRampEndAgl"/>.
    /// </summary>
    private const double MinOffsetRampStartAgl = 700.0;

    /// <summary>
    /// AGL at which the offset-approach alignment ramp completes — the Stabilized
    /// Approach Point (SAP) per AIM 5-4-16.7.4. Aircraft must be aligned with extended
    /// runway centerline AND runway heading by this altitude, otherwise the published
    /// stabilized-approach criteria are violated.
    /// </summary>
    private const double OffsetRampEndAgl = 500.0;

    /// <summary>
    /// Minimum FAC-vs-runway-heading offset (degrees) at which the visual-alignment ramp
    /// applies. Below this threshold the ramp is a no-op — the bearing-to-aim-point already
    /// resolves to the runway centerline because FAC == runway, and lerping further would
    /// drag the bearing toward runway heading at the expense of XTE-correction angles
    /// (breaks pattern intercepts that rely on bearing being the aim-point intercept).
    /// </summary>
    private const double FacRampMinOffsetDeg = 0.5;

    /// <summary>
    /// FAC-vs-runway-heading offset (degrees) above which we treat the approach as a
    /// genuine offset (LDA / RNAV-with-offset-CF / VOR-offset / SOIA) rather than a
    /// small CIFP/mag-var rounding artifact. Genuine offsets anchor the alignment ramp
    /// on the SAP (500 ft AGL); rounding artifacts use the tighter 300 → 100 ft window.
    /// 5° is a defensible split — typical CONUS mag-var rounding is well under 5°, and
    /// virtually every published offset approach exceeds it (KCCR S19R = 18°, KSAN
    /// LOC 27 = 9°, etc.).
    /// </summary>
    private const double OffsetApproachThresholdDeg = 5.0;

    private double _thresholdLat;
    private double _thresholdLon;
    private double _thresholdElevation;

    /// <summary>
    /// Physical runway heading — used only by the intercept-legality check (Issue #101 fallback).
    /// All lateral guidance uses <see cref="_finalApproachCourse"/>, which may differ for offset
    /// approaches (LDA, RNAV with offset CF leg, VOR offset).
    /// </summary>
    private TrueHeading _runwayHeading;

    /// <summary>
    /// Published final approach course in true degrees, derived from CIFP via
    /// <see cref="Data.Vnas.FinalApproachCourseExtractor"/>. Equals runway heading for
    /// aligned approaches.
    /// </summary>
    private TrueHeading _finalApproachCourse;

    /// <summary>
    /// Cross-track reference point. For ordinary approaches this is the runway threshold;
    /// for parallel-offset approaches (KDCA LDA-X 19) it is the published MAP fix coordinates.
    /// </summary>
    private double _anchorLat;

    private double _anchorLon;

    /// <summary>
    /// The aircraft's signed cross-track (nm) from the phase's own guidance reference line —
    /// the ramp-lerped FAC/anchor — as of the most recent guidance tick. The lateral-alignment
    /// gate measures deviation against this when the guidance targets the assigned runway, so
    /// an offset approach (angular FAC offset AND a laterally displaced anchor, e.g. a
    /// parallel-offset LDA) is judged by how far the aircraft is from the line it is meant to
    /// fly, not from a centerline the procedure deliberately parallels. Transient — recomputed
    /// every tick before the gate runs.
    /// </summary>
    private double _lastGuidanceXteNm;

    /// <summary>
    /// Accumulated seconds continuously off-course and not converging (lateral-alignment
    /// gate). Transient — a snapshot restore restarts the sustain window.
    /// </summary>
    private double _lateralOffCourseSec;

    /// <summary>
    /// Remaining seconds of post-retarget disarm for the lateral-alignment gate
    /// (<see cref="LateralGateRetargetGraceSec"/>). Transient.
    /// </summary>
    private double _lateralGateGraceSec;

    /// <summary>
    /// The side of the final approach course (+1 right, -1 left, as <see cref="GeoMath.SignedCrossTrackDistanceNm(LatLon, LatLon, TrueHeading)"/>
    /// signs it) a vectored CAPP's join came from, armed at its capture (<see cref="ArmOvershootReport"/>); 0 when no overshoot report
    /// is armed, or the join is over.
    /// </summary>
    private int _overshootFromSide;

    /// <summary>True once the armed join crossed to the far side of the course.</summary>
    private bool _overshootCrossed;

    /// <summary>True once the pilot reported the overshoot: once per join.</summary>
    private bool _overshootReported;

    /// <summary>
    /// Half the localizer's course width at the landing threshold (700 ft full width, AIM 1-1-9.b.2): full-scale deflection's
    /// half-angle is atan(this / runway length) from the antenna at the far end of the runway.
    /// </summary>
    private const double LocalizerHalfWidthAtThresholdFt = 350.0;

    /// <summary>
    /// Full-scale half-angle without a localizer or a runway length to derive it from. A YAAT judgement, not an FAA figure.
    /// </summary>
    internal const double DefaultFullScaleHalfAngleDeg = 2.5;

    /// <summary>
    /// Track off the course within which an armed join counts as rolled out on its own side, short of an overshoot. A YAAT
    /// judgement, not an FAA figure.
    /// </summary>
    private const double OvershootRolloutTrackDeg = 5.0;

    private double _gsAngleDeg;
    private bool _goAroundTriggered;

    /// <summary>
    /// Cached distance from aircraft to threshold, updated each OnTick.
    /// Read by CanAcceptCommand to gate speed-class commands inside <see cref="SpeedGateNm"/>
    /// (where the aircraft is committed to the final approach speed).
    /// </summary>
    internal double DistanceToThresholdNm { get; set; } = double.MaxValue;

    /// <summary>
    /// The §5-7-1.b.4 speed window (nm) of this final, <see cref="FinalApproachFix.SpeedAdjustLimitNm"/> cached each OnTick beside
    /// <see cref="DistanceToThresholdNm"/>: the published FAF or five miles, whichever is closer to the runway. Five miles until the
    /// first tick, and for a final with no runway.
    /// </summary>
    internal double SpeedGateNm { get; set; } = ApproachGateDatabase.InsideFafCeilingNm;
    private bool _noClearanceWarningIssued;
    private bool _noClearanceFlashIssued;
    private bool _interceptChecked;
    private bool _isPatternTraffic;
    private bool _tooHighGoAroundChecked;
    private bool _fasSet;
    private bool _configSet;

    /// <summary>
    /// True once the clean→approach-flap stage (<see cref="FinalApproachSpeedSchedule.ApproachFlapSpeedKts"/>) has
    /// fired, or the category has no distinct stage. An aircraft merely at or below that speed does not set it.
    /// Precedes the configuration gate.
    /// </summary>
    private bool _flapSet;
    private bool _gsCaptured;
    private double _mapDistNm;

    /// <summary>
    /// The most a follower's spacing before the FAS bleed lets it fly: the latest speed this phase's own schedule wrote (the
    /// approach-flap or configuration stage), else the target (or, with none, the airspeed) latched at phase entry.
    /// </summary>
    private double? _spacingCeilingKts;

    /// <summary>
    /// Remaining cooldown (seconds) before another spacing S-turn may fire. Set on the resume
    /// phase after a spacing S-turn is inserted; decremented each tick.
    /// </summary>
    private double _sTurnSpacingCooldownSeconds;

    /// <summary>
    /// True once the one-shot pilot-decision go-around roll has been performed (or deliberately
    /// suppressed on a spacing-S-turn resume), so re-entering <see cref="OnStart"/> doesn't re-roll.
    /// </summary>
    private bool _goAroundRolled;

    /// <summary>
    /// Aircraft is considered "captured" on the glideslope once its altitude reaches the GS
    /// path (within this window from above) — at that point the phase locks onto GS for the
    /// rest of the descent. Below the window and not yet captured, the phase holds the
    /// assigned altitude rather than commanding a climb up to GS.
    /// </summary>
    private const double GsCaptureWindowFt = 50.0;

    /// <summary>Seconds of closure toward the threshold the captured glidepath target leads the aircraft by: a judgement call.</summary>
    private const double LookaheadSec = 10.0;

    /// <summary>Least height, feet, the captured glidepath target sits below the aircraft (twice the altitude snap): a judgement call.</summary>
    private const double MinLeadFt = 2.0 * FlightPhysics.AltitudeSnapFt;

    /// <summary>Within this distance of the threshold the bearing to it is ill-conditioned, so the runway heading stands in.</summary>
    private const double ThresholdBearingMinNm = 0.05;

    /// <summary>
    /// While a controller's altitude is held until established, the glideslope is captured only with the aircraft level at
    /// that altitude: within this many feet of it.
    /// </summary>
    private const double HeldAltitudeLevelToleranceFt = 20.0;

    /// <summary>
    /// When true, skips the illegal intercept distance check.
    /// Set for aircraft that spawn on final (not vectored by RPO).
    /// </summary>
    public bool SkipInterceptCheck { get; init; }

    /// <summary>
    /// Set by controller-commanded tight joins (the #292 low-approach runway retarget builds a
    /// sharp turn onto a short final): starts the phase with the lateral-alignment gate held
    /// off for <see cref="LateralGateRetargetGraceSec"/> so the commanded join can establish
    /// before alignment is judged. Transient — not persisted; a snapshot restored mid-join
    /// re-judges alignment immediately, which at worst produces a conservative go-around.
    /// </summary>
    public bool StartWithLateralGateGrace { get; set; }

    public override string Name => "FinalApproach";

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy (<see cref="CloneForResume"/>) that makes no "turning final" call: the orbit breaks the glideslope
    /// capture, so the copy re-runs the capture and the stabilised-approach gates from scratch, with the pilot's go-around roll
    /// kept consumed so a resume never rolls it twice. It is given no lateral-gate grace, which would hide an approach left
    /// unstable by the orbit. <see cref="SkipInterceptCheck"/> stays set as <see cref="CloneForResume"/> sets it: the
    /// controller-intercept check exempts VFR aircraft, the only ones a boundary hold is for.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx)
    {
        FinalApproachPhase resume = CloneForResume();
        resume._resumeFromPosition = true;
        return HoldResume.RestartWith(resume);
    }

    /// <summary>Set on the copy that resumes this leg after a boundary hold. Read in OnStart only, so it needs no snapshot field.</summary>
    private bool _resumeFromPosition;

    /// <summary>
    /// FinalApproach owns speed: it commands the FAS deceleration and (for followers)
    /// the spacing-adjusted target. Without this, <see cref="FlightPhysics.UpdateSpeed"/>'s
    /// auto-speed-schedule fires whenever <see cref="ControlTargets.TargetSpeed"/> snaps
    /// to null (which happens every time IAS reaches the FAS goal within tolerance) and
    /// reassigns the category-default descent speed (e.g. ~110 kt for a small piston),
    /// causing the aircraft to accelerate from FAS back up through 1.3·Vref before reaching
    /// the threshold and triggering an unprompted unstable-approach go-around.
    /// </summary>
    public override bool ManagesSpeed => true;

    public override PhaseDto ToSnapshot() =>
        new FinalApproachPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            SkipInterceptCheck = SkipInterceptCheck,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            ThresholdElevation = _thresholdElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            FinalApproachCourseDeg = _finalApproachCourse.Degrees,
            AnchorLat = _anchorLat == _thresholdLat ? null : _anchorLat,
            AnchorLon = _anchorLon == _thresholdLon ? null : _anchorLon,
            GsAngleDeg = _gsAngleDeg,
            GoAroundTriggered = _goAroundTriggered,
            NoClearanceWarningIssued = _noClearanceWarningIssued,
            NoClearanceFlashIssued = _noClearanceFlashIssued,
            InterceptChecked = _interceptChecked,
            IsPatternTraffic = _isPatternTraffic,
            TooHighGoAroundChecked = _tooHighGoAroundChecked,
            FasSet = _fasSet,
            ConfigSet = _configSet,
            FlapSet = _flapSet,
            MapDistNm = _mapDistNm,
            DistanceToThresholdNm = DistanceToThresholdNm == double.MaxValue ? null : DistanceToThresholdNm,
            SpeedGateNm = (SpeedGateNm == ApproachGateDatabase.InsideFafCeilingNm) ? null : SpeedGateNm,
            GsCaptured = _gsCaptured,
            STurnSpacingCooldownSeconds = _sTurnSpacingCooldownSeconds,
            GoAroundRolled = _goAroundRolled,
            LateralOffCourseSeconds = _lateralOffCourseSec,
            LateralGateGraceSeconds = _lateralGateGraceSec,
            SpacingCeilingKts = _spacingCeilingKts,
            OvershootReportFromSide = _overshootFromSide == 0 ? null : _overshootFromSide,
            OvershootCrossed = _overshootCrossed ? true : null,
            OvershootReported = _overshootReported ? true : null,
        };

    public static FinalApproachPhase FromSnapshot(FinalApproachPhaseDto dto)
    {
        var phase = new FinalApproachPhase
        {
            SkipInterceptCheck = dto.SkipInterceptCheck,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._thresholdElevation = dto.ThresholdElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        // Pre-FAC-extractor snapshots only have RunwayHeadingDeg; treat that as the FAC.
        phase._finalApproachCourse = dto.FinalApproachCourseDeg is { } facDeg ? TrueHeading.FromSnapshot(facDeg) : phase._runwayHeading;
        phase._anchorLat = dto.AnchorLat ?? phase._thresholdLat;
        phase._anchorLon = dto.AnchorLon ?? phase._thresholdLon;
        phase._gsAngleDeg = dto.GsAngleDeg;
        phase._goAroundTriggered = dto.GoAroundTriggered;
        phase._noClearanceWarningIssued = dto.NoClearanceWarningIssued;
        // Legacy snapshots (NoClearanceFlashIssued absent / default false) seed the flash latch
        // from the speech latch: if the pilot callout already fired, the flash was already on.
        phase._noClearanceFlashIssued = dto.NoClearanceFlashIssued || dto.NoClearanceWarningIssued;
        phase._interceptChecked = dto.InterceptChecked;
        phase._isPatternTraffic = dto.IsPatternTraffic;
        phase._tooHighGoAroundChecked = dto.TooHighGoAroundChecked;
        phase._fasSet = dto.FasSet;
        // Pre-config-gate snapshots (ConfigSet absent / default false) replay correctly:
        // FasSet=true implies the aircraft already cleared the config band, so seed
        // _configSet from FasSet to avoid re-firing the config gate on restored state.
        phase._configSet = dto.ConfigSet || dto.FasSet;
        // Likewise the approach-flap stage precedes the configuration gate: any later stage having fired
        // implies it is done (pre-flap-stage snapshots default FlapSet to false).
        phase._flapSet = dto.FlapSet || phase._configSet;
        phase._mapDistNm = dto.MapDistNm;
        // An unticked phase, and a snapshot from before the field, restore the sentinel the speed gate reads as "unknown".
        phase.DistanceToThresholdNm = dto.DistanceToThresholdNm ?? double.MaxValue;
        // Written only when the FAF is the closer limit; a snapshot without it (and one from before the field) reads five miles.
        phase.SpeedGateNm = dto.SpeedGateNm ?? ApproachGateDatabase.InsideFafCeilingNm;
        phase._gsCaptured = dto.GsCaptured;
        phase._sTurnSpacingCooldownSeconds = dto.STurnSpacingCooldownSeconds;
        phase._goAroundRolled = dto.GoAroundRolled;
        phase._lateralOffCourseSec = dto.LateralOffCourseSeconds ?? 0;
        phase._lateralGateGraceSec = dto.LateralGateGraceSeconds ?? 0;
        phase._spacingCeilingKts = dto.SpacingCeilingKts;
        phase._overshootFromSide = dto.OvershootReportFromSide ?? 0;
        phase._overshootCrossed = dto.OvershootCrossed ?? false;
        phase._overshootReported = dto.OvershootReported ?? false;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        if (ctx.Runway is null)
        {
            return;
        }

        if (!_resumeFromPosition)
        {
            Pattern.PatternReportHelper.EmitTurningLeg(ctx, ReportTrigger.Final);
        }

        if (StartWithLateralGateGrace)
        {
            _lateralGateGraceSec = LateralGateRetargetGraceSec;
            StartWithLateralGateGrace = false;
        }

        ResolveThresholdGeometry(ctx, ctx.Runway);
        ApproachClearance? clearance = ResolveFinalApproachCourse(ctx);
        AlignTargetsWithFinal(ctx);

        // Lateral intercept only (JFAC/JLOC, no CAPP): keep the aircraft's assigned speed —
        // a localizer join does not start the approach deceleration. OnTick holds altitude
        // and skips the FAS/config decel until CAPP authorizes the approach.
        if (clearance?.LateralInterceptOnly == true)
        {
            return;
        }

        double startDist = StartSpeedSchedule(ctx);
        EmitOnFinalCheckIn(ctx, clearance, startDist);
        RollPilotGoAround(ctx);
    }

    /// <summary>
    /// Latches the landing threshold, its elevation, the runway heading, the category's glideslope angle and whether the
    /// aircraft is pattern traffic.
    /// </summary>
    private void ResolveThresholdGeometry(PhaseContext ctx, RunwayInfo runway)
    {
        // Fly the approach to the landing threshold, not the pavement end: on a displaced end the
        // glidepath has to reach the surface where landings may begin (AIM 2-3-3.h.2). Falls back to
        // the pavement threshold when no airport map is loaded.
        LatLon threshold = LandingThreshold.Resolve(runway, ctx.GroundLayout);
        _thresholdLat = threshold.Lat;
        _thresholdLon = threshold.Lon;
        _thresholdElevation = runway.ElevationFt;
        _runwayHeading = runway.TrueHeading;
        _gsAngleDeg = GlideSlopeGeometry.AngleForCategory(ctx.Category);
        _isPatternTraffic = ctx.Aircraft.Phases?.TrafficDirection is not null;
    }

    /// <summary>
    /// Latches the final approach course, its lateral anchor and the MAP distance from the active approach clearance, and
    /// returns the clearance (null when there is none).
    /// </summary>
    private ApproachClearance? ResolveFinalApproachCourse(PhaseContext ctx)
    {
        // Pull the published final approach course and (optional) lateral anchor from the
        // active approach clearance. The clearance is populated by ApproachCommandHandler
        // (and the JFAC handler) via FinalApproachCourseExtractor. When the aircraft was
        // spawned directly into final approach without a clearance, fall back to runway
        // heading + threshold for both fields.
        ApproachClearance? clearance = ctx.Aircraft.Phases?.ActiveApproach;
        _finalApproachCourse = clearance?.FinalApproachCourse ?? _runwayHeading;
        _anchorLat = clearance?.FinalApproachAnchorLat ?? _thresholdLat;
        _anchorLon = clearance?.FinalApproachAnchorLon ?? _thresholdLon;
        _mapDistNm = clearance?.MapDistanceNm ?? 0.5;
        return clearance;
    }

    /// <summary>Steers onto the final approach course and latches the spacing ceiling from the speed the aircraft brings.</summary>
    private void AlignTargetsWithFinal(PhaseContext ctx)
    {
        ctx.Targets.TargetTrueHeading = _finalApproachCourse;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();
        _spacingCeilingKts ??= ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed;
    }

    /// <summary>
    /// Starts the stages of the speed schedule ahead of the bleed when the aircraft starts outside the FAS trigger, and returns
    /// its distance to the threshold.
    /// </summary>
    private double StartSpeedSchedule(PhaseContext ctx)
    {
        double fas = FinalApproachSpeedKts(ctx);
        double decelRate = AircraftPerformance.DecelRate(ctx.AircraftType, ctx.Category);
        double reachGate = EffectiveFasReachGateNm(ctx);

        double startDist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon));

        // A start inside the FAS trigger is left to OnTick's FAS stage, which flies Vapp from the tick's context (weather
        // included), as a crossing into the trigger does; nothing at the start touches an assigned speed. The final gate (the
        // final approach fix or 5 nm, whichever is closer) releases a plain assignment on the first tick, and a forced one (SPEEDF/SPDN) keeps flying, as the instructor asked.
        // Outside the trigger only the stages ahead of the bleed start here: heavies arriving at 1.6·Vref bleed to 1.3 × the
        // phase's approach speed before the stabilized window, and an aircraft already at or below that speed leaves
        // TargetSpeed alone.
        double startFasTrigger = ComputeFasTriggerDistanceNm(ctx.Aircraft.IndicatedAirspeed, fas, ctx.Aircraft.GroundSpeed, decelRate, reachGate);
        if (startDist > startFasTrigger)
        {
            TickPreConfigurationStages(ctx, startDist, fas, decelRate, reachGate);
        }

        LogStart(ctx, startDist, fas);
        return startDist;
    }

    private void LogStart(PhaseContext ctx, double startDist, double fas)
    {
        double configSpeed = fas * ConfigSpeedMultiplier;
        double startXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_anchorLat, _anchorLon), _finalApproachCourse);
        Log.FinalApproachStartedFacRwyDistNm(
            ctx.Aircraft.Callsign,
            _finalApproachCourse.Degrees,
            _runwayHeading.Degrees,
            startDist,
            ctx.Aircraft.Altitude,
            fas,
            configSpeed,
            _configSet,
            _fasSet,
            startXte
        );
    }

    /// <summary>
    /// Pilot check-in for aircraft that spawn directly on final. Aircraft that flew the
    /// approach sequence already announced upstream (at parking, on a STAR check-in) — the
    /// HasMadeInitialContact gate excludes them. Pattern traffic is also excluded:
    /// PatternEntryPhase fires its own initial-call (closed-traffic request), and the
    /// uncleared short-final reminder handles the mid-final pilot speech.
    /// </summary>
    private void EmitOnFinalCheckIn(PhaseContext ctx, ApproachClearance? clearance, double startDist)
    {
        if (_isPatternTraffic)
        {
            return;
        }

        string? atAirportId = ctx.Runway?.AirportId ?? clearance?.AirportCode;
        if (
            (ctx.PilotContacts.ResolveFor(ctx.Aircraft, "TWR", atAirportId, ctx.ToEligibilityContext(), true) is not { } answering)
            || answering.HasInitialContact(ctx.Aircraft)
        )
        {
            return;
        }

        QueueOnFinalCall(ctx, clearance, answering, startDist);
    }

    /// <summary>Transmits the on-final call to <paramref name="answering"/>, records the landing request and marks the contact made.</summary>
    private static void QueueOnFinalCall(PhaseContext ctx, ApproachClearance? clearance, PilotAnsweringPosition answering, double startDist)
    {
        string rwyId = ctx.Runway?.Designator ?? clearance?.RunwayId ?? "the runway";
        bool ifrWithApch = !ctx.Aircraft.FlightPlan.IsVfr && (clearance is not null);
        int distMiles = (int)Math.Round(startDist);
        string facilityCallName = PilotResponder.ResolveAnsweringCallName(answering, "TWR", "tower");
        PilotSpeechText line = PilotResponder.BuildOnFinal(
            ctx.Aircraft,
            rwyId,
            ifrWithApch,
            clearance?.ApproachId,
            distMiles,
            facilityCallName,
            ctx.AtisLetter
        );
        PilotResponder.QueueSoloPilotTransmission(ctx.Aircraft, line, PilotTransmissionKind.Proactive, initialContact: true);
        PilotRequestTracker.RecordRequest(
            ctx.Aircraft,
            PilotPendingRequestKind.Landing,
            ctx.ScenarioElapsedSeconds,
            line,
            PilotRequestContext.Runway(rwyId, facilityCallName)
        );
        answering.MarkInitialContact(ctx.Aircraft);
    }

    private void RollPilotGoAround(PhaseContext ctx)
    {
        // Solo-training pilot-decision go-around. Single roll per approach: AI aircraft on
        // final spontaneously break off the approach with a controller-configurable chance.
        // Consumes one value from the deterministic RNG stream — replays regenerate the same
        // outcome because SimulationWorld.Rng state is captured in StateSnapshotDto.
        if ((!_goAroundRolled) && ctx.SoloTrainingMode && (ctx.SoloGoAroundProbabilityPercent > 0) && (ctx.Rng is not null))
        {
            _goAroundRolled = true;
            double roll = ctx.Rng.NextDouble() * 100.0;
            if (roll < ctx.SoloGoAroundProbabilityPercent)
            {
                _goAroundTriggered = true;
                TriggerGoAround(ctx, "pilot decision");
            }
        }
    }

    /// <summary>
    /// Create a FinalApproachPhase that resumes this approach after an in-final maneuver
    /// (360 or S-turn for spacing): realigned with the final course so the intercept isn't
    /// re-scored, and with the one-shot pilot-decision go-around roll already consumed so a
    /// maneuver can't hand the aircraft a second chance to spontaneously go around.
    /// </summary>
    internal FinalApproachPhase CloneForResume() =>
        new()
        {
            SkipInterceptCheck = true,
            _goAroundRolled = true,
            // Keep a commanded retarget/join's establishment allowance across an auto-S-turn resume.
            _lateralGateGraceSec = _lateralGateGraceSec,
            // Keep the spacing ceiling too, so the resume does not latch the S-turn's slower speed as a new one.
            _spacingCeilingKts = _spacingCeilingKts,
        };

    /// <summary>
    /// Before the FAS bleed a follower spaces by slowing below <see cref="_spacingCeilingKts"/> toward FAS — decrease-only, so
    /// the schedule's latches (<see cref="_flapSet"/>, <see cref="_configSet"/>) stay the schedule's own. An explicit ATC speed
    /// drops the latched ceiling; the first spacing tick after it clears latches it again.
    /// </summary>
    private void ApplyPreFinalSpacing(PhaseContext ctx, double distNm)
    {
        if (ctx.Targets.HasExplicitSpeedCommand)
        {
            _spacingCeilingKts = null;
            return;
        }

        if (_fasSet || (ctx.Aircraft.Approach.FollowingCallsign is null) || !AirborneFollowHelper.MaySpaceBeforeFinal(ctx))
        {
            return;
        }

        _spacingCeilingKts ??= ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed;
        AirborneFollowHelper.ApplyPreFinalSpacing(ctx, _spacingCeilingKts.Value, FinalApproachSpeedKts(ctx), distNm);
    }

    /// <summary>
    /// Re-aim this active phase at a different runway without resetting glideslope /
    /// FAS / intercept state. Used by EF parallel-runway sidestep (7110.65 §5-9-7):
    /// the aircraft is already established on a parallel final, the controller
    /// switches the assigned runway, and the phase keeps running with shifted
    /// threshold + centerline. The cross-track correction in OnTick converges the
    /// aircraft onto the new centerline. The aircraft's <paramref name="activeScore"/> moves to the new runway when this phase
    /// has established, the score is for <paramref name="previousRunwayId"/> (the runway the phase flew before the sidestep) and
    /// its FAF glideslope sample has not been taken yet, so it is sampled at the new runway's FAF. A score already sampled, one
    /// for another runway, or one an unestablished phase found (left by an earlier approach) is left as it is.
    /// </summary>
    internal void RetargetRunway(
        RunwayInfo newRunway,
        AirportGroundLayout? groundLayout,
        double gsAngleDeg,
        ApproachScore? activeScore,
        string previousRunwayId
    )
    {
        if (
            (_interceptChecked || SkipInterceptCheck)
            && (activeScore is { GlideSlopeDeviationAtFafFt: null })
            && activeScore.RunwayId.Equals(previousRunwayId, StringComparison.Ordinal)
        )
        {
            activeScore.RunwayId = newRunway.Designator;
        }

        LatLon threshold = LandingThreshold.Resolve(newRunway, groundLayout);
        _thresholdLat = threshold.Lat;
        _thresholdLon = threshold.Lon;
        _thresholdElevation = newRunway.ElevationFt;
        _runwayHeading = newRunway.TrueHeading;
        _finalApproachCourse = newRunway.TrueHeading;
        _anchorLat = threshold.Lat;
        _anchorLon = threshold.Lon;
        _gsAngleDeg = gsAngleDeg;

        // The controller just moved the target: the aircraft starts far off the NEW
        // centerline by construction, maneuvering to it as instructed. Hold the
        // lateral-alignment gate off long enough for the sidestep/retarget to
        // establish before it may judge the alignment.
        _lateralOffCourseSec = 0;
        _lateralGateGraceSec = LateralGateRetargetGraceSec;

        // The anchor moved: the armed join's overshoot report is over.
        _overshootFromSide = 0;
    }

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        // The NoLndgClnc datablock flash means "on final approach without a landing clearance".
        // Once final approach ends — for any reason (go-around, vectored off the approach, landing) —
        // the warning is moot. FinalApproachPhase is the only writer of this flag, so it owns
        // clearing it here, on the single exit hook that fires for every termination path
        // (AdvanceToNext / SkipTo / Clear). Without this, a manual GA leaves the flash stuck on.
        ctx.Aircraft.NoLandingClearanceWarningActive = false;

        // A CLANDF forced landing belongs to the approach it was cleared for. Vectored off the approach, or with the
        // chain cleared, the override — and the firm airborne deceleration it flies — goes with the phase; ending
        // Completed hands the aircraft to its landing phase, which keeps flying it.
        if (endStatus != PhaseStatus.Completed)
        {
            ForcedLandingProfile.EndForcedLanding(ctx.Aircraft);
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        if (_goAroundTriggered)
        {
            return false;
        }

        // CLANDF forced-landing override: suppress every automatic go-around and drive the
        // aircraft to the threshold regardless of energy state. The flag is only ever set by
        // the (RPO-only) CLANDF command, which also grants landing clearance.
        bool forceLanding = ctx.Aircraft.Phases?.ForceLanding == true;

        // Lead-not-found / lead-on-ground / runaway-distance watchdog. See
        // DownwindPhase.OnTick for the full rationale. The on-ground branch
        // is what catches a leader that lands while we're still on final. A
        // cancel can replace/clear this phase list mid-tick — bail out when it fires.
        // A lead that landed before the FAS bleed ends the spacing on it too.
        double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon));
        if (AirborneFollowHelper.CheckLeadLifecycleRestoringSpacing(ctx, _fasSet ? null : _spacingCeilingKts, distNm))
        {
            return false;
        }

        DistanceToThresholdNm = distNm;
        SpeedGateNm = SpeedGateFor(ctx);

        // JFAC/JLOC lateral intercept without CAPP: track the final approach course but hold
        // the assigned altitude and assigned speed. No approach deceleration here.
        bool lateralOnly = ctx.Aircraft.Phases?.ActiveApproach?.LateralInterceptOnly == true;

        // Two-stage decel. FAS gate fires first (Vref by ~2 NM); if the aircraft is
        // outside that trigger but still above configuration speed (1.3·Vref), the
        // configuration gate fires to start the first-stage bleed. Both respect
        // controller-issued speed commands.
        if (!lateralOnly && !_fasSet && !ctx.Targets.HasExplicitSpeedCommand)
        {
            // Vapp = Vref + half the steady headwind + the full gust increment (capped at
            // 20 kt): standard windy-day technique, and the controller-visible reason
            // tight in-trail spacing degrades in gusts.
            double fas = FinalApproachSpeedKts(ctx);
            double decelRate = AircraftPerformance.DecelRate(ctx.AircraftType, ctx.Category);
            double reachGate = EffectiveFasReachGateNm(ctx);
            double fasTrigger = ComputeFasTriggerDistanceNm(ctx.Aircraft.IndicatedAirspeed, fas, ctx.Aircraft.GroundSpeed, decelRate, reachGate);
            if (distNm <= fasTrigger)
            {
                ctx.Targets.TargetSpeed = fas;
                _fasSet = true;
                _configSet = true;
                _flapSet = true;
                Log.FinalApproachSlowingToFASKtsAt(ctx.Aircraft.Callsign, fas, distNm, fasTrigger);
            }
            else if (!_configSet)
            {
                TickPreConfigurationStages(ctx, distNm, fas, decelRate, reachGate);
            }
        }

        // Break off the follow and go around when the follower can no longer sequence behind a
        // much-slower lead by speed alone (structural overtake) and is closing in trail. Checked
        // before the speed adjustment below so it pre-empts the helper's at-min-speed cancel (which
        // only clears the follow, without going around). This also covers the committed short-final
        // case where the spacing S-turn is no longer available — the only safe option left is to
        // go around rather than overfly the lead (AIM 4-3-3 NOTE 1). Recoverable (non-structural)
        // follows fall through to the speed adjustment and the S-turn.
        if (!_goAroundTriggered && AirborneFollowHelper.BreaksOffFollowForSpacing(ctx))
        {
            _goAroundTriggered = true;
            string lead = ctx.Aircraft.Approach.FollowingCallsign!;
            Log.FinalApproachBreakingOffFollowOnGoing(ctx.Aircraft.Callsign, lead);
            AirborneFollowHelper.ClearFollowState(ctx.Aircraft);
            TriggerGoAround(ctx, "unable to maintain separation");
            return false;
        }

        ApplyPreFinalSpacing(ctx, distNm);

        // Follow speed adjustment on final has three rules:
        // 1. Feed Vref (phase baseline) as normalSpeed — never the previous tick's
        //    target — otherwise the +MaxSpeedAdjust clamp compounds each tick and
        //    TargetSpeed runs away (how N346G hit 167 KIAS in S2-OAK-3).
        // 2. Use the tighter MaxSpeedAdjustFinalKts ceiling so even a legitimate
        //    chase stays clear of the unstabilized-GA gate (IAS > 1.3·Vref).
        // 3. Inside the stabilization window (≤60s to threshold, or leader on
        //    ground), stop adjusting altogether and anchor on Vref. The follower
        //    is committed — land safely or go around, don't chase.
        if (_fasSet && ctx.Aircraft.Approach.FollowingCallsign is not null)
        {
            double vref = FinalApproachSpeedKts(ctx);
            bool inStabilizationWindow = AirborneFollowHelper.IsInsideStabilizationWindow(ctx, distNm);
            AircraftState? lead = ctx.AircraftLookup?.Invoke(ctx.Aircraft.Approach.FollowingCallsign);
            bool leaderOnGround = lead?.IsOnGround ?? true;

            if (inStabilizationWindow || leaderOnGround)
            {
                ctx.Targets.TargetSpeed = vref;
            }
            else
            {
                double? adjusted = AirborneFollowHelper.GetAdjustedSpeed(ctx, vref, vref, AirborneFollowHelper.MaxSpeedAdjustFinalKts);
                if (adjusted is not null)
                {
                    ctx.Targets.TargetSpeed = adjusted.Value;
                }
            }
        }

        // Lateral spacing on final (AIM 4-3-5): a follower that has caught up to less than the
        // desired in-trail spacing while still well outside the FAF self-initiates one shallow
        // S-turn to bleed distance, then resumes the approach. Restricted to outside
        // STurnSpacingFloorNm so it never fires inside the FAS/stabilization/go-around window where
        // the aircraft is committed. Bounded by a per-resume cooldown so it can't stack S-turns.
        if (_sTurnSpacingCooldownSeconds > 0)
        {
            _sTurnSpacingCooldownSeconds = Math.Max(0.0, _sTurnSpacingCooldownSeconds - ctx.DeltaSeconds);
        }
        else if (ShouldAutoSTurnForSpacing(ctx, distNm) && ctx.Aircraft.Phases is { } phasesForSTurn)
        {
            TurnDirection initialDir = ctx.Aircraft.Phases.TrafficDirection == PatternDirection.Right ? TurnDirection.Right : TurnDirection.Left;
            var sTurn = new STurnPhase { InitialDirection = initialDir, Count = 1 };
            FinalApproachPhase resume = CloneForResume();
            resume._sTurnSpacingCooldownSeconds = STurnSpacingCooldownSeconds;
            phasesForSTurn.InsertAfterCurrent([sTurn, resume]);

            string leadCallsign = ctx.Aircraft.Approach.FollowingCallsign!;
            PilotResponder.RouteByTunedPosition(
                ctx.Aircraft,
                PilotReportRouting.From(ctx),
                PilotResponder.BuildSTurnsForSpacing(ctx.Aircraft, leadCallsign)
            );
            Log.FinalApproachSTurnForSpacingBehind(ctx.Aircraft.Callsign, leadCallsign, distNm);
            return true;
        }

        CheckInterceptDistance(ctx, distNm);
        SampleGlideslopeAtFaf(ctx, distNm);

        // Visual-alignment ramp: blend the lateral guidance reference (cross-track course
        // AND anchor) from the published FAC toward the runway centerline as the aircraft
        // descends through the alignment window. The aim-point bearing then naturally
        // rotates from FAC-bearing to runway-heading-bearing, pulling the aircraft onto
        // the centerline in both heading AND lateral position simultaneously — mirroring
        // a pilot's transition at minimums (AIM 5-4-16.7.4/5: stabilize on extended
        // runway centerline by SAP for offset approaches; AIM 5-4-20.3: small offsets
        // are flown straight-in with the visual segment finishing the alignment).
        //
        // Three windows depending on offset magnitude:
        //   * < FacRampMinOffsetDeg          → no-op (FAC ≡ runway centerline)
        //   * < OffsetApproachThresholdDeg   → small CIFP/mag-var rounding: 300 → 50 ft AGL
        //   * ≥ OffsetApproachThresholdDeg   → genuine offset approach (LDA, RNAV w/ offset
        //                                      CF, VOR offset, SOIA): 1000 → 500 ft AGL,
        //                                      ending at the FAA-published Stabilized
        //                                      Approach Point (AIM 5-4-16.7.4).
        //
        // Smoothstep easing (3t²−2t³) gives zero-derivative endpoints — bank rolls in
        // and out smoothly, matching real pilot stick inputs and avoiding the
        // commanded-turn-rate square wave that linear lerping produces.
        double agl = ctx.Aircraft.Altitude - _thresholdElevation;
        double facVsRunwayDeg = _finalApproachCourse.AbsAngleTo(_runwayHeading);

        // A pending low approach holds the aircraft level at its floor, so its height stops falling partway
        // down the ramp. The ramp then reads the glidepath height at this distance instead, so it still
        // completes by the threshold. Every other reader below keeps the aircraft's own height.
        double rampAgl = agl;
        if (!forceLanding && (PendingLowApproach(ctx.Aircraft.Phases) is not null))
        {
            double glidepathAgl =
                GlideSlopeGeometry.AltitudeAtDistance(
                    distNm,
                    _thresholdElevation,
                    CategoryPerformance.WheelCrossingHeightFt(ctx.Category),
                    _gsAngleDeg
                ) - _thresholdElevation;
            rampAgl = Math.Min(agl, glidepathAgl);
        }

        TrueHeading lateralCourse = _finalApproachCourse;
        LatLon lateralAnchor = new(_anchorLat, _anchorLon);

        if (facVsRunwayDeg >= FacRampMinOffsetDeg)
        {
            bool genuineOffset = facVsRunwayDeg >= OffsetApproachThresholdDeg;
            double rampStart = genuineOffset ? ComputeOffsetRampStartAgl(ctx.Aircraft.Phases?.ActiveApproach?.MapAltitudeFt) : MagVarRampStartAgl;
            double rampEnd = genuineOffset ? OffsetRampEndAgl : MagVarRampEndAgl;

            double linearT;
            if (rampAgl >= rampStart)
            {
                linearT = 0.0;
            }
            else if (rampAgl <= rampEnd)
            {
                linearT = 1.0;
            }
            else
            {
                linearT = (rampStart - rampAgl) / (rampStart - rampEnd);
            }

            double rampT = (linearT * linearT) * (3.0 - (2.0 * linearT));
            lateralCourse = TrueHeading.Lerp(_finalApproachCourse, _runwayHeading, rampT);
            lateralAnchor = LatLon.Lerp(new LatLon(_anchorLat, _anchorLon), new LatLon(_thresholdLat, _thresholdLon), rampT);
        }

        // Lateral guidance: steer toward an aim point on the (possibly lerped) reference
        // line. Lead distance based on turn radius — the kinematically natural look-ahead.
        double signedXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, lateralAnchor, lateralCourse);
        double absXte = Math.Abs(signedXte);
        _lastGuidanceXteNm = signedXte;
        CheckOvershootReport(ctx, signedXte, lateralCourse);

        // Turn radius in nm: R = V_kts / (ω_deg/s × 20π)
        double turnRate = _isPatternTraffic
            ? CategoryPerformance.PatternTurnRate(ctx.Category)
            : (ctx.Aircraft.Targets.TurnRateOverride ?? AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category));
        double turnRadiusNm = TurnShape.RadiusNm(ctx.Aircraft.GroundSpeed, turnRate);

        // Blend: at large XTE, lead = turnRadius (kinematic intercept arc).
        // At small XTE, lead → proportional to turn radius (prevents heading oscillation).
        // Floor at 30% of turn radius keeps correction angles gentle near centerline.
        double xteRatio = turnRadiusNm > 0.01 ? Math.Clamp(absXte / turnRadiusNm, 0.0, 1.0) : 1.0;
        double minLead = Math.Max(turnRadiusNm * 0.3, AimPointMinNm);
        // Under the ramp turn model the aim point moves out by the roll-in lead of the turn onto the course.
        double rollInLeadNm = TurnShape.LeadNm(
            TurnLeadInput.Of(ctx.Aircraft, ctx.Aircraft.TrueHeading.SignedAngleTo(lateralCourse), turnRate, ctx.Category, ctx.TurnModel)
        );
        double leadNm = Math.Max((turnRadiusNm * xteRatio) + (absXte * (1.0 - xteRatio)), minLead) + rollInLeadNm;

        double alongTrack = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, lateralAnchor, lateralCourse);
        double aimAlongTrack = alongTrack + leadNm;

        // Aim-point along the (lerped) course relative to the (lerped) anchor. When
        // aimAlongTrack ≥ 0, the projection runs forward along the course (e.g. the
        // aircraft is within leadNm of the anchor — projecting forward along the course
        // keeps bearing aligned with the course rather than collapsing to "direction to
        // anchor"). When negative, the projection runs backward along the reciprocal.
        LatLon aimPoint =
            aimAlongTrack >= 0
                ? GeoMath.ProjectPoint(lateralAnchor, lateralCourse, aimAlongTrack)
                : GeoMath.ProjectPoint(lateralAnchor, lateralCourse.ToReciprocal(), -aimAlongTrack);
        double bearing = GeoMath.BearingTo(ctx.Aircraft.Position, aimPoint);
        // The bearing is the track wanted: the nose is crabbed into the wind so that the wind does not push the aircraft off it.
        ctx.Targets.TargetTrueHeading = FlightPhysics.CrabbedHeading(ctx.Aircraft, ctx.Weather, bearing, ctx.ScenarioElapsedSeconds);

        // JFAC/JLOC lateral intercept without CAPP: hold the assigned altitude on the final
        // approach course — no glideslope descent, no minimums/go-around/landing logic — until
        // CAPP clears LateralInterceptOnly. AIM §5-4-7.a.6 / §5-4-14.b.1: maintain the last
        // assigned altitude until cleared for the approach and established on the glideslope.
        if (lateralOnly)
        {
            ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, ctx.Targets.AssignedAltitude ?? ctx.Aircraft.Altitude);
            ctx.Targets.DesiredVerticalRate = null;
            return false;
        }

        // Target: glideslope altitude at current distance (true 3°/6° path).
        // Only follow GS once the aircraft is at/above it. Below GS and not yet captured, hold the
        // assigned altitude (clamped by current altitude, so no climb up to it) and wait for the GS
        // to descend to meet the aircraft from above; an aircraft must never fly UP to capture a
        // glideslope. A controller's altitude held until established is the exception: it is flown
        // as given, a climb included, and kept until the GS meets it or the FAF releases it.
        double crossingHeightFt = CategoryPerformance.WheelCrossingHeightFt(ctx.Category);
        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(distNm, _thresholdElevation, crossingHeightFt, _gsAngleDeg);
        UpdateGlideslopeCapture(ctx, gsAltitude, absXte);

        // A controller's altitude given outside the final approach fix is held until the glideslope is captured, climb included.
        double? heldAltitude = ApproachAltitudeHold.IsHeld(ctx.Aircraft) ? ctx.Targets.AssignedAltitude : null;

        // The path height is a function of the straight-line distance to the threshold, so the rate it falls under the
        // aircraft is the rate that distance shrinks: the groundspeed's component toward the threshold (from the aircraft
        // before it, from the threshold once past it). A final joined from a turn closes far slower than its groundspeed,
        // and the groundspeed rate would sink it below the path.
        LatLon thresholdPosition = new(_thresholdLat, _thresholdLon);
        bool pastThreshold = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, thresholdPosition, _runwayHeading) > 0;
        double towardThresholdDeg =
            (distNm < ThresholdBearingMinNm)
                ? _runwayHeading.Degrees
                : (
                    pastThreshold
                        ? GeoMath.BearingTo(thresholdPosition, ctx.Aircraft.Position)
                        : GeoMath.BearingTo(ctx.Aircraft.Position, thresholdPosition)
                );
        double closureKts = Math.Max(
            0.0,
            (ctx.Aircraft.GroundSpeed * Math.Cos(ctx.Aircraft.TrueTrack.AbsAngleTo(new TrueHeading(towardThresholdDeg)) * Math.PI / 180.0))
        );

        bool climbingToRestriction = false;
        if (_gsCaptured)
        {
            // The target is the path a few seconds ahead, kept at least MinLeadFt below the aircraft: it only limits the
            // descent, which DesiredVerticalRate flies, so the physics never snaps to a goal moving with the aircraft and
            // reports the rate flown. An aircraft below the path never climbs back to it; it shallows its descent instead.
            double pathAheadFt = CappedPathAheadFt(ctx, distNm, crossingHeightFt, closureKts, pastThreshold);

            // A pending low approach levels off at its floor before the threshold instead of following the
            // path down. Re-read every tick: a mid-final terminal swap (CLAND) lifts the clamp on the next tick.
            // An aircraft already below the category floor holds its own altitude and never climbs back up to it;
            // a restriction (LA 6, 7110.65 3-10-10) is a clearance limit, so an aircraft below it climbs to it.
            LowApproachPhase? lowApproach = forceLanding ? null : PendingLowApproach(ctx.Aircraft.Phases);
            if (lowApproach is not null)
            {
                // The controller's "at or above" altitude holds a low approach at or above it too.
                double target = PatternAltitudeFloor.Clamp(
                    ctx.Aircraft.Phases,
                    lowApproach.HoldAltitudeMsl(_thresholdElevation, ctx.Category, pathAheadFt, ctx.Aircraft.Altitude)
                );
                climbingToRestriction = (lowApproach.AtOrAboveFt is not null) && (ctx.Aircraft.Altitude < target - FlightPhysics.AltitudeSnapFt);
                ctx.Targets.TargetAltitude = target;
            }
            else
            {
                // The controller's "at or above" altitude holds the aircraft above the path; it never climbs to capture it.
                double pathTargetFt = Math.Max(_thresholdElevation, pathAheadFt);
                PatternAltitudeFloor.CheckRequestLower(ctx, pathTargetFt);
                ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, pathTargetFt);
            }
        }
        else if (heldAltitude is { } held)
        {
            PatternAltitudeFloor.CheckRequestLower(ctx, held);
            ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, held);
        }
        else
        {
            double assigned = ctx.Targets.AssignedAltitude ?? ctx.Aircraft.Altitude;
            double levelFt = Math.Min(assigned, ctx.Aircraft.Altitude);
            PatternAltitudeFloor.CheckRequestLower(ctx, levelFt);
            ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, levelFt);
        }

        // Descent rate: geometry-based convergence when above GS, gentle recovery when below. The on-path rate is the
        // closure toward the threshold, read only when captured; the ceiling stays groundspeed-based, so an aircraft
        // high in a turn onto final can still descend.
        double groundspeedFpm = GlideSlopeGeometry.RequiredDescentRate(ctx.Aircraft.GroundSpeed, _gsAngleDeg);
        double standardFpm = GlideSlopeGeometry.RequiredDescentRate(closureKts, _gsAngleDeg);
        double deviation = ctx.Aircraft.Altitude - gsAltitude;
        double maxFpm = distNm > 2.0 ? Math.Max(Math.Min(2500, groundspeedFpm * 2.0), 200) : 1500;

        double fpm;
        if (!_gsCaptured)
        {
            // Below GS waiting for capture: hold level. Without this branch the gentle-recovery
            // formula below would still command a 200 fpm minimum descent (per the Math.Clamp
            // floor) and slowly bleed altitude — opposite of AIM 5-4-14 ("maintain assigned
            // altitude until intercepting the glideslope"). A held controller's altitude is flown to at the normal rate.
            ctx.Targets.DesiredVerticalRate = heldAltitude is null ? 0 : null;
            fpm = 0;
        }
        else if (deviation > 50)
        {
            // Above GS: compute FPM needed to reach GS altitude at a convergence point ahead.
            // Convergence point = min(distNm - 1.0, distNm × 0.7) nm from threshold, floored at 0.5nm.
            double convergeDistNm = Math.Max(Math.Min(distNm - 1.0, distNm * 0.7), 0.5);
            double convergeGsAlt = GlideSlopeGeometry.AltitudeAtDistance(convergeDistNm, _thresholdElevation, crossingHeightFt, _gsAngleDeg);
            double altToLose = ctx.Aircraft.Altitude - convergeGsAlt;
            double distToConverge = distNm - convergeDistNm;

            // Time to convergence point at the current closure toward the threshold (minutes)
            double gs = Math.Max(closureKts, 60);
            double minutesToConverge = (distToConverge / gs) * 60.0;

            if (minutesToConverge > 0.01)
            {
                fpm = altToLose / minutesToConverge;
            }
            else
            {
                fpm = maxFpm;
            }
        }
        else
        {
            // On or below GS (captured): gentle scaling (0.5–1.0×)
            double scale = Math.Clamp(1.0 + deviation / 1000.0, 0.5, 1.0);
            fpm = standardFpm * scale;
        }

        if (_gsCaptured)
        {
            // Climbing up to a low approach restriction flies the type's normal climb rate, not a descent rate.
            // The 200 fpm floor holds only well above the path: on or below it the scaled path rate (0.5-1.0x) is already
            // at least half the path rate, so a slow final keeps the path instead of sinking below it.
            double minFpm = Math.Min(deviation > 50 ? 200 : 0, maxFpm);
            ctx.Targets.DesiredVerticalRate = climbingToRestriction ? null : -Math.Clamp(fpm, minFpm, maxFpm);
        }

        // CLANDF: override the vertical and speed guidance with the forced-landing profile so the
        // aircraft reaches a touchdown on the runway even from far above the glidepath. Runs after the
        // normal descent block so it supersedes the clamped rate. Lateral guidance above already
        // steers toward the centerline; the stabilization and too-high gates are suppressed.
        if (forceLanding)
        {
            ApplyForcedLandingGuidance(ctx);
        }

        // Check landing clearance from PhaseList (set earlier by CTL command)
        bool hasLandingClearance = HasLandingClearance(ctx);

        // Occupied runway on short final: the pilot goes around regardless of clearance (AIM 5-2-5.9).
        if (OccupiedRunwayGoAround.TryTrigger(ctx))
        {
            _goAroundTriggered = true;
            return false;
        }

        if (CheckLateralAlignmentGate(ctx, forceLanding))
        {
            return false;
        }

        ApproachClearance? activeApproach = ctx.Aircraft.Phases?.ActiveApproach;
        if (MinimumsAltitudeFt(activeApproach) is { } mapAltitudeFt)
        {
            double warningAltitudeFt = mapAltitudeFt + MinimumsNoClearanceWarningBufferFt;
            bool withinMinimumsBuffer = (ctx.Aircraft.Altitude <= warningAltitudeFt) && (ctx.Aircraft.Altitude > mapAltitudeFt);

            // Datablock flash arms at the minimums buffer for instrument approaches — already
            // ~3.8 nm out on a 3° glideslope, so it keeps its earlier (pre-decoupling) timing.
            if (withinMinimumsBuffer && !hasLandingClearance)
            {
                _noClearanceFlashIssued = true;
            }

            if (withinMinimumsBuffer && !hasLandingClearance && !_noClearanceWarningIssued)
            {
                _noClearanceWarningIssued = true;
                PilotResponder.RouteByTunedPosition(
                    ctx.Aircraft,
                    PilotReportRouting.From(ctx),
                    PilotResponder.BuildApproachingMinimumsNoLandingClearance(ctx.Aircraft)
                );
            }

            if ((ctx.Aircraft.Altitude <= mapAltitudeFt) && !hasLandingClearance && !forceLanding)
            {
                _goAroundTriggered = true;
                Log.FinalApproachGoAroundTriggeredNoLanding(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude, mapAltitudeFt, distNm);
                TriggerGoAround(ctx, "no landing clearance at minimums");
                return false;
            }
        }
        else
        {
            // Datablock flash arms at 2 nm — earlier than the 1 nm pilot short-final callout
            // below — so the RPO has more time to react (only when auto-CTL is off).
            if ((distNm <= NoClearanceFlashDistNm) && !hasLandingClearance && !ctx.AutoClearedToLand)
            {
                _noClearanceFlashIssued = true;
            }

            // Warn at 1nm if no landing clearance (only when auto-CTL is off).
            // Solo-training VFR pattern aircraft voice the reminder as delayed pilot speech; every other aircraft routes
            // it with RouteByTunedPosition: in solo, spoken when on the student's side or an AI-staffed position, else the
            // controller-facing warning; in RPO mode, the RPO routing.
            if ((distNm <= NoClearanceWarningDistNm) && !hasLandingClearance && !ctx.AutoClearedToLand && !_noClearanceWarningIssued)
            {
                _noClearanceWarningIssued = true;
                if (ctx.SoloTrainingMode && _isPatternTraffic && ctx.Aircraft.FlightPlan.IsVfr)
                {
                    string runwayId = ctx.Runway?.Designator ?? "the runway";
                    PilotResponder.QueueSoloPilotTransmission(
                        ctx.Aircraft,
                        PilotResponder.BuildShortFinalReminder(ctx.Aircraft, runwayId),
                        PilotTransmissionKind.Proactive,
                        initialContact: false
                    );
                }
                else
                {
                    string runwayId = ctx.Runway?.Designator ?? "the runway";
                    PilotResponder.RouteByTunedPosition(
                        ctx.Aircraft,
                        PilotReportRouting.From(ctx),
                        PilotResponder.BuildShortFinalReminder(ctx.Aircraft, runwayId)
                    );
                }
            }

            // Auto go-around if no landing clearance by 200ft AGL
            double aglForClearance = ctx.Aircraft.Altitude - _thresholdElevation;
            if ((aglForClearance <= AutoGoAroundAgl) && !hasLandingClearance && !forceLanding)
            {
                _goAroundTriggered = true;
                Log.FinalApproachGoAroundTriggeredNoLanding2(ctx.Aircraft.Callsign, aglForClearance, distNm);
                TriggerGoAround(ctx, "no landing clearance");
                return false;
            }
        }

        // Datablock state: flash while the flash latch has armed and clearance is still missing.
        // The flash latch arms earlier than the pilot callout (2 nm visual / minimums buffer
        // instrument) so the RPO gets more reaction time. Idempotent — flips off the moment any
        // qualifying clearance is granted.
        ctx.Aircraft.NoLandingClearanceWarningActive = _noClearanceFlashIssued && !hasLandingClearance;

        // The controller's "at or above" altitude is judged at the MAP point on its own, cleared to land or not.
        if (
            (distNm <= _mapDistNm)
            && !forceLanding
            && PatternAltitudeFloor.DecideAtMap(
                ctx,
                TooHighCheckAltitudeFt(ctx.Aircraft.Phases?.ActiveApproach, _thresholdElevation),
                PendingLowApproach(ctx.Aircraft.Phases) is not null
            )
        )
        {
            _goAroundTriggered = true;
            return false;
        }

        // Go-around if too high at the MAP to make it down safely. A restricted low approach (LA 6) is cleared to stay
        // high and never comes down, so the check does not apply to it, nor to a low approach a floor still holds high.
        if (
            (distNm <= _mapDistNm)
            && !_tooHighGoAroundChecked
            && hasLandingClearance
            && !forceLanding
            && (PendingLowApproach(ctx.Aircraft.Phases) is not { AtOrAboveFt: not null })
            && (ctx.Aircraft.Phases?.PatternAltitudeFloorFt is null)
        )
        {
            _tooHighGoAroundChecked = true;
            int mapAlt = TooHighCheckAltitudeFt(ctx.Aircraft.Phases?.ActiveApproach, _thresholdElevation);
            if (IsTooHighAtMap(ctx, mapAlt))
            {
                _goAroundTriggered = true;
                Log.FinalApproachGoAroundTriggeredTooHigh(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude, mapAlt, distNm);
                TriggerGoAround(ctx, "too high at missed approach point");
                return false;
            }
        }

        // Phase complete at threshold. AGL-primary so the FAC-to-runway alignment ramp
        // (MagVarRampEndAgl, OffsetRampEndAgl) reliably completes before LandingPhase
        // takes over. The distance term still fires for aircraft that happen to be high
        // on glideslope at the threshold, but only once they've also descended below
        // 50 ft AGL — preventing the pre-fix case where dist&lt;0.05 fired at AGL ~55 ft
        // and forced the small-offset ramp end to 100 ft (vs the AIM-aligned ~50 ft).
        //
        // Past-threshold safety net: an aircraft that reaches the threshold still above
        // the 50 ft AGL band (a high, unstable, or rushed approach) must still hand off to
        // LandingPhase — which flares if it can or triggers a go-around if it can't — rather
        // than continue in FinalApproach. Without this it would fly on past the threshold and
        // climb away tracking the (unsigned-distance) glideslope that rises again beyond it.
        double pastThresholdNm = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading);
        bool complete = (agl < 30) || ((distNm < 0.05) && (agl < 50)) || (pastThresholdNm > 0);
        if (complete)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.FinalApproachCrossingThresholdDistNmAgl(ctx.Aircraft.Callsign, distNm, agl, ctx.Aircraft.GroundSpeed);
            }
        }

        return complete;
    }

    /// <summary>
    /// The low approach that is next, or null: the phase after the current one when it is a <see cref="LowApproachPhase"/>
    /// that has not started.
    /// </summary>
    internal static LowApproachPhase? PendingLowApproach(PhaseList? phases) =>
        (phases is { } list) && (list.Phases.ElementAtOrDefault(list.CurrentIndex + 1) is LowApproachPhase { Status: PhaseStatus.Pending } next)
            ? next
            : null;

    /// <summary>
    /// The two uncontrolled stages ahead of the FAS bleed, in order: clean → approach-flap speed
    /// (<see cref="FinalApproachSpeedSchedule"/>, settled by a per-aircraft ~9 nm gate), then approach-flap →
    /// configuration speed (1.3·Vref, settled by <see cref="ConfigReachGateNm"/>). Each fires once, at the
    /// kinematic trigger that lands the bleed on its reach gate, and latches when it fires. While the aircraft is
    /// already at or below a stage's speed that stage waits for the tick without latching, so an aircraft sped back
    /// up above it later (the simulated approach controller restoring its speed) still flies the stage. Latches
    /// survive snapshot restore.
    /// </summary>
    private void TickPreConfigurationStages(PhaseContext ctx, double distNm, double fas, double decelRate, double reachGate)
    {
        if (!_flapSet)
        {
            TickApproachFlapStage(ctx, distNm, fas, decelRate);
        }

        if (_configSet)
        {
            return;
        }

        double configSpeed = fas * ConfigSpeedMultiplier;
        if (ctx.Aircraft.IndicatedAirspeed <= configSpeed)
        {
            return;
        }

        double configTrigger = ComputeConfigTriggerDistanceNm(
            ctx.Aircraft.IndicatedAirspeed,
            configSpeed,
            ctx.Aircraft.GroundSpeed,
            decelRate,
            reachGate
        );
        if (distNm <= configTrigger)
        {
            ctx.Targets.TargetSpeed = configSpeed;
            _spacingCeilingKts = configSpeed;
            _configSet = true;
            Log.FinalApproachSlowingToConfigSpeedKts(ctx.Aircraft.Callsign, configSpeed, distNm, configTrigger);
        }
    }

    /// <summary>
    /// Vapp: Vref + half the steady headwind + the full gust increment (capped at 20 kt), on the assigned runway's heading.
    /// </summary>
    private double FinalApproachSpeedKts(PhaseContext ctx) =>
        AircraftPerformance.FinalApproachSpeedKts(ctx.AircraftType, ctx.Category, ctx.Weather, _runwayHeading.Degrees);

    private void TickApproachFlapStage(PhaseContext ctx, double distNm, double fas, double decelRate)
    {
        double? flapGate = FinalApproachSpeedSchedule.ApproachFlapReachGateNm(ctx.Category, ctx.Aircraft.Callsign);
        if (flapGate is null)
        {
            _flapSet = true;
            return;
        }

        double clean = FinalApproachSpeedSchedule.CleanSpeedKts(ctx.AircraftType, ctx.Category, fas, ctx.Aircraft.Callsign);
        double flapSpeed = FinalApproachSpeedSchedule.ApproachFlapSpeedKts(fas, clean);
        if (ctx.Aircraft.IndicatedAirspeed <= flapSpeed)
        {
            return;
        }

        double flapTrigger = ComputeKinematicTriggerNm(
            ctx.Aircraft.IndicatedAirspeed,
            flapSpeed,
            ctx.Aircraft.GroundSpeed,
            decelRate,
            flapGate.Value,
            flapGate.Value + ApproachFlapTriggerHeadroomNm
        );
        if (distNm <= flapTrigger)
        {
            ctx.Targets.TargetSpeed = flapSpeed;
            _spacingCeilingKts = flapSpeed;
            _flapSet = true;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.FinalApproachSlowingToApproachFlapSpeed(ctx.Aircraft.Callsign, flapSpeed, distNm, flapGate.Value, flapTrigger);
            }
        }
    }

    /// <summary>
    /// Computes the latest distance from the threshold at which a deceleration must
    /// begin so the aircraft is settled at <paramref name="targetSpeed"/> by
    /// <paramref name="reachGateNm"/>. Equals <c>reachGateNm + bleedDistance</c>,
    /// capped at <paramref name="maxTriggerNm"/>. Bleed distance uses an average of
    /// pre- and post-decel ground speeds (linear approximation of a constant-decel
    /// kinematic integration).
    /// </summary>
    private static double ComputeKinematicTriggerNm(
        double ias,
        double targetSpeed,
        double groundSpeed,
        double decelRateKtsPerSec,
        double reachGateNm,
        double maxTriggerNm
    )
    {
        double speedDelta = ias - targetSpeed;
        if (speedDelta <= 0)
        {
            return reachGateNm;
        }

        double decelRate = Math.Max(decelRateKtsPerSec, 0.1);
        double bleedSeconds = speedDelta / decelRate;

        // Approximate the post-decel ground speed by scaling current GS in proportion
        // to the IAS reduction. Reasonable below 10k ft where TAS ≈ IAS.
        double iasFloor = Math.Max(ias, 1.0);
        double gsAvg = (groundSpeed + (groundSpeed * targetSpeed / iasFloor)) / 2.0;

        double bleedDistanceNm = bleedSeconds * gsAvg / 3600.0;
        double trigger = reachGateNm + bleedDistanceNm;

        return Math.Min(trigger, maxTriggerNm);
    }

    /// <summary>
    /// Resolves this aircraft's FAS reach gate. Once assigned, the stored per-aircraft settle
    /// distance (<see cref="AircraftApproachState.FinalApproachFasReachGateNm"/>) wins — so it is
    /// stable across ticks and durable across snapshot / rewind / replay. When unset and the scenario
    /// has FAS-reduction variety enabled (live sessions and their recordings), it is lazily assigned
    /// from the deterministic per-callsign distribution (<see cref="FinalApproachSpeedVariety"/>) and
    /// stored. When variety is disabled (pre-feature recordings, direct-construct test aircraft), it
    /// falls back to the tight competent <see cref="FasReachGateNm"/> floor — reproducing the original
    /// uniform behavior so those replays stay faithful. Gating on the scenario flag (not a bare hash)
    /// is what keeps existing recordings replaying byte-for-byte.
    /// </summary>
    private static double EffectiveFasReachGateNm(PhaseContext ctx)
    {
        if (ctx.Aircraft.Approach.FinalApproachFasReachGateNm is { } stored)
        {
            return stored;
        }

        if (!ctx.FinalApproachSpeedVarietyEnabled)
        {
            return FasReachGateNm;
        }

        double gate = FinalApproachSpeedVariety.ComputeReachGateNm(ctx.Aircraft.Callsign);
        ctx.Aircraft.Approach.FinalApproachFasReachGateNm = gate;
        return gate;
    }

    // The FAS and configuration gates slide outward together as the per-aircraft reach gate grows,
    // preserving today's fixed offsets so an aircraft on the 2.0 NM floor reproduces the original
    // constants exactly (fasReach 2.0 / maxFasTrigger 5.0 / configReach 5.0 / maxConfigTrigger 8.0).
    // The configuration reach is capped so even a far early-slower doesn't start its first-stage
    // bleed absurdly early; the FAS gate always leads to a real 1.3·Vref plateau.
    private static double ComputeFasTriggerDistanceNm(double ias, double fas, double groundSpeed, double decelRateKtsPerSec, double fasReachGateNm) =>
        ComputeKinematicTriggerNm(ias, fas, groundSpeed, decelRateKtsPerSec, fasReachGateNm, fasReachGateNm + (MaxFasTriggerNm - FasReachGateNm));

    /// <summary>
    /// Distance from the threshold (nm) by which an aircraft with the given FAS reach gate is settled at configuration
    /// speed (1.3·Vref): <see cref="ConfigReachGateNm"/> sliding outward with the reach gate, capped at
    /// <see cref="ConfigReachCapNm"/>.
    /// </summary>
    internal static double ConfigurationReachGateNm(double fasReachGateNm) =>
        Math.Min(fasReachGateNm + (ConfigReachGateNm - FasReachGateNm), ConfigReachCapNm);

    private static double ComputeConfigTriggerDistanceNm(
        double ias,
        double configSpeed,
        double groundSpeed,
        double decelRateKtsPerSec,
        double fasReachGateNm
    )
    {
        double configReach = ConfigurationReachGateNm(fasReachGateNm);
        return ComputeKinematicTriggerNm(
            ias,
            configSpeed,
            groundSpeed,
            decelRateKtsPerSec,
            configReach,
            configReach + (MaxConfigTriggerNm - ConfigReachGateNm)
        );
    }

    /// <summary>
    /// The altitude the pilot treats as minimums: the clearance's published MAP altitude when it carries one, else the
    /// Cat I decision height — threshold elevation + 200 ft (AIM 1-1-9.i.1; threshold elevation stands in for TDZE,
    /// which YAAT does not load) — for an instrument approach. Null for a visual approach, which has no published
    /// minimums. The instrument test reads the clearance's approach id, which is snapshotted, rather than
    /// <see cref="ApproachClearance.Procedure"/>, which is not: a rewind or recording restore must keep the same
    /// minimums.
    /// </summary>
    private int? MinimumsAltitudeFt(ApproachClearance? clearance) => MinimumsAltitudeFt(clearance, _thresholdElevation);

    private static int? MinimumsAltitudeFt(ApproachClearance? clearance, double thresholdElevationFt)
    {
        if (clearance?.MapAltitudeFt is { } mapAltitudeFt)
        {
            return mapAltitudeFt;
        }

        if ((clearance is null) || ApproachIds.TryParseVisual(clearance.ApproachId, out _))
        {
            return null;
        }

        return (int)(thresholdElevationFt + 200);
    }

    /// <summary>
    /// The altitude the too-high-at-MAP go-around judges against: the minimums (<see cref="MinimumsAltitudeFt(ApproachClearance?)"/>),
    /// else threshold elevation + 200 ft. Shared with <see cref="PatternAltitudeFloor"/>, whose floor at or below it never holds
    /// the aircraft high.
    /// </summary>
    internal static int TooHighCheckAltitudeFt(ApproachClearance? clearance, double thresholdElevationFt) =>
        MinimumsAltitudeFt(clearance, thresholdElevationFt) ?? (int)(thresholdElevationFt + 200);

    /// <summary>
    /// Genuine-offset (≥ <see cref="OffsetApproachThresholdDeg"/>) ramp-start AGL derived
    /// from the published MAP altitude as a DA proxy. A MAP at a named fix carries the published
    /// MDA — close to the controlling minimums. A runway-fix MAP yields no altitude for any
    /// approach type (its leg carries the threshold crossing height, not a minimum), and neither
    /// do visual approaches or non-CIFP cases, so the floor <see cref="MinOffsetRampStartAgl"/>
    /// dominates those.
    /// </summary>
    private double ComputeOffsetRampStartAgl(int? mapAltitudeFtMsl)
    {
        double mapAgl = mapAltitudeFtMsl is { } mslFt ? Math.Max(mslFt - _thresholdElevation, 0.0) : 0.0;
        return Math.Max(mapAgl + OffsetRampStartBufferAgl, MinOffsetRampStartAgl);
    }

    /// <summary>
    /// The ground track's difference from the published final approach course. The track, not the nose, says whether the aircraft
    /// is established: in a crosswind it tracks the course with its nose crabbed off it. Keeps a runway-heading fallback to absorb
    /// magnetic-variation noise when the FAC and runway heading are within <see cref="IsAlignedToleranceDeg"/> of each other — but
    /// never for genuine offset approaches (LDA, RNAV with an offset CF leg, VOR offset like KCCR S19R), where tracking the
    /// runway centerline must not count as established on the offset course.
    /// </summary>
    private double ComputeFacHeadingDiff(PhaseContext ctx)
    {
        double facDiff = ctx.Aircraft.TrueTrack.AbsAngleTo(_finalApproachCourse);
        double facVsRwy = _finalApproachCourse.AbsAngleTo(_runwayHeading);
        return facVsRwy < IsAlignedToleranceDeg ? Math.Min(facDiff, ctx.Aircraft.TrueTrack.AbsAngleTo(_runwayHeading)) : facDiff;
    }

    /// <summary>
    /// Whether the aircraft is laterally established on the final approach course closely enough to
    /// begin the glideslope descent: tracking within <see cref="GsEstablishedHeadingDeg"/> of the FAC and
    /// <see cref="GsEstablishedCrossTrackNm"/> of centerline. PTACF forced intercepts (which
    /// intentionally S-turn back onto course) and visual approaches bypass the gate — the former
    /// would otherwise be stranded high, the latter have no electronic glideslope. A relaxed
    /// JFAC/JLOC join is NOT bypassed even from a steep cut: it held its altitude until CAPP and
    /// must settle onto the localizer before descending. AIM 5-4-7 / 7110.65 5-9-4 ("until
    /// established on the localizer, cleared ILS").
    /// </summary>
    private bool IsLaterallyEstablishedForGs(PhaseContext ctx, double absCrossTrackNm)
    {
        // The gate is an instrument-approach concept: only an aircraft vectored to an electronic
        // final must be established on the localizer before starting down. Bypass it for finals
        // without an approach clearance (pattern/visual turning final), pattern traffic, visual
        // approaches (no electronic glideslope), and PTACF forced intercepts (which intentionally
        // S-turn back onto course and would otherwise be stranded high).
        ApproachClearance? clearance = ctx.Aircraft.Phases?.ActiveApproach;
        if (clearance is null || _isPatternTraffic)
        {
            return true;
        }

        // A capture steeper than the category's own bust-through gate is one the aircraft could not
        // have flown unforced, so it will S-turn onto course; a helicopter force-captured at 35° is
        // still inside its 45° envelope and joins cleanly, so it stays behind the lateral gate.
        bool forcedIntercept =
            clearance.ForcedInterceptCapture
            && clearance.InterceptCaptureAngleDeg is { } angle
            && (angle > InterceptAngleLimits.BeyondGateAngleForCategory(ctx.Category));
        bool visualApproach = clearance.ApproachId.StartsWith("VIS", StringComparison.Ordinal);
        if (forcedIntercept || visualApproach)
        {
            return true;
        }

        return (absCrossTrackNm < GsEstablishedCrossTrackNm) && (ComputeFacHeadingDiff(ctx) < GsEstablishedHeadingDeg);
    }

    /// <summary>
    /// Whether the follower should self-initiate a shallow spacing S-turn this tick: it is following
    /// a live airborne lead that is ahead in trail on the final approach course, the in-trail gap is
    /// below the pattern-tight desired spacing for the lead's category, and the aircraft is still
    /// outside <see cref="STurnSpacingFloorNm"/> (so it isn't committed to the approach). AIM 4-3-5.
    /// </summary>
    private bool ShouldAutoSTurnForSpacing(PhaseContext ctx, double distNm)
    {
        if (distNm <= STurnSpacingFloorNm)
        {
            return false;
        }

        string? leadCallsign = ctx.Aircraft.Approach.FollowingCallsign;
        if (leadCallsign is null)
        {
            return false;
        }

        AircraftState? lead = ctx.AircraftLookup?.Invoke(leadCallsign);
        if (lead is null || lead.IsOnGround)
        {
            return false;
        }

        // Lead must be ahead in trail along the final approach course — not behind or abeam.
        double leadAheadNm = GeoMath.AlongTrackDistanceNm(lead.Position, ctx.Aircraft.Position, _finalApproachCourse);
        if (leadAheadNm <= 0)
        {
            return false;
        }

        // Trigger only on a clear in-trail deficit. Use the along-track gap (not straight-line, which
        // overstates spacing while the follower is still converging on centerline) and a deadband
        // mirroring the free-pursuit law, so a marginal gap doesn't fire an unnecessary S-turn
        // (7110.65 §5-7-1 — keep spacing adjustments to the minimum necessary, avoid over-correction).
        double desiredNm = AirborneFollowHelper.DesiredDistanceForLeader(AircraftCategorization.Categorize(lead.AircraftType));
        return leadAheadNm < desiredNm - AirborneFollowHelper.TrailRegimeDeadbandNm;
    }

    private void CheckInterceptDistance(PhaseContext ctx, double distNm)
    {
        if (_interceptChecked || SkipInterceptCheck || ctx.Runway is null)
        {
            return;
        }

        // VFR aircraft are not included in the approach report at all
        if (ctx.Aircraft.FlightPlan.IsVfr)
        {
            _interceptChecked = true;
            return;
        }

        double crossTrack = Math.Abs(
            GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_anchorLat, _anchorLon), _finalApproachCourse)
        );

        // Establishment check: aircraft must be aligned with the published final approach course.
        double headingDiff = ComputeFacHeadingDiff(ctx);

        if (crossTrack >= InterceptCrossTrackThresholdNm || headingDiff >= InterceptHeadingThresholdDeg)
        {
            return;
        }

        // Aircraft is established on the localizer — check distance
        _interceptChecked = true;
        ApproachScore score = ScoreInterception(ctx, ctx.Runway, distNm);
        ctx.Aircraft.ActiveApproachScore = score;
        ctx.Aircraft.PendingApproachScores.Add(score);
    }

    /// <summary>The approach grade's intercept score at establishment, <paramref name="distNm"/> from the threshold.</summary>
    private ApproachScore ScoreInterception(PhaseContext ctx, RunwayInfo runway, double distNm)
    {
        // The capture distance InterceptCoursePhase recorded on a vector is where the aircraft turned onto the localizer;
        // with none (published legs, a held clearance flown as the route, a direct-to) the establishment distance is
        // recorded in its place, for the report only: IsInterceptDistanceLegal does not judge it.
        double captureDistNm = distNm;

        // Use the capture angle (recorded at the actual intercept moment) when available.
        // At establishment time the aircraft is already aligned (< 15°), making the current
        // difference meaningless for scoring. It is the track's, since a crab is no intercept angle.
        double interceptAngle = ctx.Aircraft.TrueTrack.AbsAngleTo(_finalApproachCourse);
        string approachId = "";
        string airportCode = runway.AirportId;
        bool wasForced = false;
        double? judgedAngle = null;
        if (ctx.Aircraft.Phases?.ActiveApproach is { } clearance)
        {
            captureDistNm = clearance.InterceptCaptureDistanceNm ?? distNm;
            interceptAngle = clearance.InterceptCaptureAngleDeg ?? interceptAngle;
            approachId = clearance.ApproachId;
            airportCode = clearance.AirportCode;
            wasForced = clearance.Force;
            judgedAngle = clearance.InterceptCaptureJudgedAngleDeg;
        }

        double minIntercept = ApproachGateDatabase.GetMinInterceptDistanceNm(
            runway.AirportId,
            runway.Designator,
            LandingThreshold.DisplacementFt(runway, ctx.GroundLayout) / GeoMath.FeetPerNm
        );

        (bool angleLegal, bool distanceLegal, double maxAngle) = JudgeIntercept(ctx, _isPatternTraffic, captureDistNm, interceptAngle, minIntercept);

        // Glideslope deviation at establishment, against the path this aircraft is actually flying —
        // a helicopter established on its 6° path is not 300 ft high on a 3° one.
        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(
            distNm,
            _thresholdElevation,
            CategoryPerformance.WheelCrossingHeightFt(ctx.Category),
            _gsAngleDeg
        );

        var score = new ApproachScore
        {
            Callsign = ctx.Aircraft.Callsign,
            AircraftType = ctx.Aircraft.AircraftType,
            ApproachId = approachId,
            RunwayId = runway.Designator,
            AirportCode = airportCode,
            InterceptAngleDeg = interceptAngle,
            InterceptJudgedAngleDeg = judgedAngle,
            InterceptDistanceNm = captureDistNm,
            MinInterceptDistanceNm = minIntercept,
            GlideSlopeDeviationFt = ctx.Aircraft.Altitude - gsAltitude,
            SpeedAtInterceptKts = ctx.Aircraft.IndicatedAirspeed > 0 ? ctx.Aircraft.IndicatedAirspeed : ctx.Aircraft.GroundSpeed,
            WasForced = wasForced,
            IsPatternTraffic = _isPatternTraffic,
            MaxAllowedAngleDeg = maxAngle,
            IsInterceptAngleLegal = angleLegal,
            IsInterceptDistanceLegal = distanceLegal,
            EstablishedAtSeconds = ctx.ScenarioElapsedSeconds,
            EstablishedLat = ctx.Aircraft.Position.Lat,
            EstablishedLon = ctx.Aircraft.Position.Lon,
        };
        RecordInterceptAltitude(score, ctx.Aircraft.Phases?.ActiveApproach);
        return score;
    }

    /// <summary>
    /// Copies the capture's altitude against the glideslope onto <paramref name="score"/> for the grade (7110.65 5-9-1): only on
    /// an ILS or GLS (an approach id starting I or J) that is not exempt from the vectoring criteria
    /// (<see cref="IsInterceptExempt"/>). A final with no recorded capture carries no value and is not graded for it.
    /// </summary>
    private void RecordInterceptAltitude(ApproachScore score, ApproachClearance? clearance)
    {
        if ((clearance is null) || IsInterceptExempt(clearance, _isPatternTraffic) || !HasGlideslope(clearance.ApproachId))
        {
            return;
        }

        score.GlideSlopeDeviationAtInterceptFt = clearance.InterceptCaptureGsDeviationFt;
        score.InterceptAltitudeFt = clearance.InterceptCaptureAltitudeFt;
        score.MinGlideSlopeInterceptAltitudeFt = clearance.InterceptCaptureMinGsInterceptFt;
    }

    /// <summary>
    /// Arms the overshoot report for a vectored CAPP's join that came from <paramref name="fromSide"/> of the course (its sign:
    /// +1 right, -1 left): the pilot reports once when the join carries the aircraft past full-scale deflection on the far side.
    /// </summary>
    internal void ArmOvershootReport(int fromSide)
    {
        _overshootFromSide = Math.Sign(fromSide);
        _overshootCrossed = false;
        _overshootReported = false;
    }

    /// <summary>
    /// The armed join's overshoot check, on the guidance cross-track: on the far side of the course past
    /// <see cref="OvershootReportThresholdFt"/>, the pilot reports once. The join is over, and the report disarmed, once the
    /// aircraft is back on its own side after crossing, or its track has rolled out on the course on either side (judged after the
    /// far side's threshold check for the tick).
    /// </summary>
    private void CheckOvershootReport(PhaseContext ctx, double signedXteNm, TrueHeading course)
    {
        if ((_overshootFromSide == 0) || _overshootReported)
        {
            return;
        }

        bool rolledOut = ctx.Aircraft.TrueTrack.AbsAngleTo(course) <= OvershootRolloutTrackDeg;
        if (signedXteNm * _overshootFromSide >= 0)
        {
            if (_overshootCrossed || rolledOut)
            {
                _overshootFromSide = 0;
            }

            return;
        }

        _overshootCrossed = true;
        RunwayInfo? runway = ctx.Aircraft.Phases?.AssignedRunway;
        string? approachId = ctx.Aircraft.Phases?.ActiveApproach?.ApproachId;
        double thresholdFt = OvershootReportThresholdFt(runway, DistanceFromAntennaFt(ctx, runway), approachId);
        double offsetFt = Math.Abs(signedXteNm) * GeoMath.FeetPerNm;
        if (offsetFt > thresholdFt)
        {
            _overshootReported = true;
            ReportOvershoot(ctx, signedXteNm, HasLocalizer(approachId), thresholdFt);
        }
        else if (rolledOut)
        {
            _overshootFromSide = 0;
        }
    }

    /// <summary>
    /// <see cref="OvershootReportThresholdFt(RunwayInfo?, double, bool)"/> for the approach <paramref name="approachId"/>: a back course
    /// (route type B) uses the fallback half-angle, its antenna not being at the far end of the landing runway.
    /// </summary>
    internal static double OvershootReportThresholdFt(RunwayInfo? runway, double distanceFromAntennaFt, string? approachId) =>
        OvershootReportThresholdFt(runway, distanceFromAntennaFt, HasLocalizer(approachId) && !approachId!.StartsWith('B'));

    /// <summary>
    /// How far past the course, on the far side, a vectored CAPP's join goes before the pilot reports going through it: full-scale
    /// deflection <paramref name="distanceFromAntennaFt"/> from the localizer antenna, half-angle atan(350 ft / runway length)
    /// (AIM 1-1-9.b.2), or <see cref="DefaultFullScaleHalfAngleDeg"/> with no runway length or no localizer.
    /// </summary>
    internal static double OvershootReportThresholdFt(RunwayInfo? runway, double distanceFromAntennaFt, bool hasLocalizer)
    {
        double lengthFt = runway?.PavementLengthFt ?? 0.0;
        double halfAngleRad =
            (hasLocalizer && (lengthFt > 0.0))
                ? Math.Atan(LocalizerHalfWidthAtThresholdFt / lengthFt)
                : DefaultFullScaleHalfAngleDeg * (Math.PI / 180.0);
        return distanceFromAntennaFt * Math.Tan(halfAngleRad);
    }

    /// <summary>
    /// Distance from the localizer antenna, at the far end of the landing runway; from the threshold without a runway.
    /// </summary>
    private double DistanceFromAntennaFt(PhaseContext ctx, RunwayInfo? runway) =>
        (
            runway is null
                ? GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon))
                : GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(runway.EndLatitude, runway.EndLongitude))
        ) * GeoMath.FeetPerNm;

    /// <summary>
    /// Whether the approach has a localizer, by its ARINC 424 route type: ILS (I), localizer (L), localizer back course (B) or
    /// LDA (X). An SDF's fixed course width is not a localizer's, so it reads as none, as does every other approach.
    /// </summary>
    internal static bool HasLocalizer(string? approachId) => approachId is { Length: > 0 } id && (id[0] is 'I' or 'L' or 'B' or 'X');

    /// <summary>
    /// The pilot's one overshoot report, routed as the intercept's unable calls are; the RPO line adds the approach and how far
    /// off course, left or right, the aircraft is.
    /// </summary>
    private static void ReportOvershoot(PhaseContext ctx, double signedXteNm, bool hasLocalizer, double thresholdFt)
    {
        string label = ctx.Aircraft.Phases?.ActiveApproach?.ApproachId ?? "approach";
        int offsetFt = (int)Math.Round(Math.Abs(signedXteNm) * GeoMath.FeetPerNm);
        string side = signedXteNm > 0 ? "right" : "left";
        PilotSpeechText said = PilotResponder.BuildWentThroughFinalCourse(ctx.Aircraft, hasLocalizer);
        PilotSpeechText text = said with
        {
            RpoTerminal = string.Create(CultureInfo.InvariantCulture, $"{said.Terminal.TrimEnd('.')} — {label}, {offsetFt} ft {side} of course."),
        };
        Log.FinalApproachOvershootFtOfCoursePast(ctx.Aircraft.Callsign, offsetFt, side, thresholdFt);

        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), text);
    }

    /// <summary>True for an approach with a glideslope the intercept is graded against: an ILS or GLS (an id starting I or J).</summary>
    internal static bool HasGlideslope(string approachId) => approachId.StartsWith('I') || approachId.StartsWith('J');

    /// <summary>
    /// The intercept's legality verdicts and TBL 5-9-1's maximum angle for a capture <paramref name="captureDistNm"/> from the
    /// threshold. The angle graded is the clearance's <see cref="ApproachClearance.InterceptCaptureJudgedAngleDeg"/> when
    /// present, else <paramref name="interceptAngle"/>, the angle against the final approach course.
    /// </summary>
    private static (bool AngleLegal, bool DistanceLegal, double MaxAngle) JudgeIntercept(
        PhaseContext ctx,
        bool isPatternTraffic,
        double captureDistNm,
        double interceptAngle,
        double minIntercept
    )
    {
        // 7110.65 §5-9-1/§5-9-2 govern vectors to the final approach course of an *instrument*
        // approach, and TBL 5-9-1's angle limits come with them. Four finals are not that: a visual
        // approach, pattern traffic, a final flown with no approach clearance at all (an EF
        // straight-in), and a JFAC/JLOC join captured with no approach clearance in force, which has
        // no legal limits. §7-4-2/§7-4-3 govern the first three, and the parallel-intercept limit is
        // §7-4-4, not TBL 5-9-1 — grading them against the vectoring criteria fails a controller who
        // did the right thing. The score is still recorded for the report; only the legality verdicts
        // are exempt.
        ApproachClearance? clearance = ctx.Aircraft.Phases?.ActiveApproach;
        bool exempt = IsInterceptExempt(clearance, isPatternTraffic);

        // The distance is judged on a vectored capture only; the score records it either way.
        bool distanceLegal = IsInterceptDistanceLegal(exempt, clearance, minIntercept);

        // TBL 5-9-1: max intercept angle depends on distance to approach gate and on category.
        // Approach gate = minIntercept - 2nm (the 2nm padding is from gate to min intercept)
        double approachGate = minIntercept - 2.0;
        double maxAngle = InterceptAngleLimits.MaxAngleForCategory(ctx.Category, captureDistNm - approachGate);

        // The angle is judged by the capture's own rule (the runway number counts as well as the course); the score still
        // reports the angle against the course.
        double judgedAngle = clearance?.InterceptCaptureJudgedAngleDeg ?? interceptAngle;
        bool angleLegal = exempt || (judgedAngle <= maxAngle);
        return (angleLegal, distanceLegal, maxAngle);
    }

    /// <summary>
    /// True when the intercept is exempt from the vectoring criteria: not vectored to the final approach course (no approach
    /// clearance, pattern traffic, a visual approach), or captured on a JFAC/JLOC join with no approach clearance in force,
    /// which stays exempt even after a CAPP upgraded the clearance in place.
    /// </summary>
    private static bool IsInterceptExempt(ApproachClearance? clearance, bool isPatternTraffic) =>
        (clearance is null)
        || isPatternTraffic
        || clearance.ApproachId.StartsWith("VIS", StringComparison.Ordinal)
        || clearance.InterceptCapturedOnJoin;

    /// <summary>
    /// 7110.65 §5-9-1's minimum intercept distance binds an aircraft vectored onto the final approach course under an approach
    /// clearance, so it is judged only on a capture InterceptCoursePhase recorded (only a vector installs that phase: PTAC,
    /// the implied PTAC of a CAPP on a heading, a JFAC/JLOC join, judged only when a CAPP was in force at the capture). A
    /// final reached by the published legs, a held clearance flown as the route or a direct-to has no capture and is not
    /// scored for the distance; an <paramref name="exempt"/> final (not vectored to the final approach course, or a JFAC/JLOC
    /// join captured with no approach clearance in force) is not judged either.
    /// </summary>
    private static bool IsInterceptDistanceLegal(bool exempt, ApproachClearance? clearance, double minInterceptNm) =>
        exempt || (clearance?.InterceptCaptureDistanceNm is not { } vectoredCaptureNm) || (vectoredCaptureNm >= minInterceptNm);

    /// <summary>
    /// Records the approach grade's glideslope offset (<see cref="ApproachScore.GlideSlopeDeviationAtFafFt"/>) on the first tick the
    /// established aircraft is inside the final approach fix: <see cref="FinalApproachFix.IsInsidePublishedFafOnCourse"/>, within the
    /// runway's table FAF distance of the landing threshold (on a visual too) or five miles without one, on the cleared final approach
    /// course (an offset course is sampled where it crosses that distance). An aircraft established inside the FAF is sampled on its
    /// establishment tick. The latch is the score's own field, so it survives a resume (<see cref="SkipInterceptCheck"/>), a phase rebuild
    /// and a snapshot. Only an established phase samples (its own establishment check done, or a resume copy of one), so a score left by an
    /// approach broken off outside the FAF is not sampled by a later final that has not established; a landed score is no longer the active
    /// one.
    /// </summary>
    private void SampleGlideslopeAtFaf(PhaseContext ctx, double distNm)
    {
        if (
            (!_interceptChecked && !SkipInterceptCheck)
            || (ctx.Aircraft.ActiveApproachScore is not { GlideSlopeDeviationAtFafFt: null } score)
            || (ctx.Runway is not { } runway)
            || !score.RunwayId.Equals(runway.Designator, StringComparison.Ordinal)
            || !FinalApproachFix.IsInsidePublishedFafOnCourse(
                ctx.Aircraft,
                runway,
                ctx.GroundLayout,
                new LatLon(_anchorLat, _anchorLon),
                _finalApproachCourse
            )
        )
        {
            return;
        }

        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(
            distNm,
            _thresholdElevation,
            CategoryPerformance.WheelCrossingHeightFt(ctx.Category),
            _gsAngleDeg
        );
        score.GlideSlopeDeviationAtFafFt = ctx.Aircraft.Altitude - gsAltitude;
    }

    private static bool HasLandingClearance(PhaseContext ctx)
    {
        if (ctx.AutoClearedToLand)
        {
            return true;
        }

        PhaseList? phases = ctx.Aircraft.Phases;
        if (phases is null)
        {
            return false;
        }

        return phases.LandingClearance
            is ClearanceType.ClearedToLand
                or ClearanceType.ClearedForOption
                or ClearanceType.ClearedTouchAndGo
                or ClearanceType.ClearedStopAndGo
                or ClearanceType.ClearedLowApproach;
    }

    private static void TriggerGoAround(PhaseContext ctx, string reason) => GoAroundHelper.Trigger(ctx, reason);

    /// <summary>
    /// More than 200 ft above the MAP altitude at the MAP, when the room's automatic go-arounds include approach quality. With it
    /// off the one-shot check is consumed all the same and the approach continues.
    /// </summary>
    private static bool IsTooHighAtMap(PhaseContext ctx, int mapAlt) =>
        ctx.AllowsAutoGoAround(AutoGoAroundReasons.ApproachQuality) && (ctx.Aircraft.Altitude > mapAlt + 200);

    /// <summary>
    /// A CLANDF forced landing, or a room whose automatic go-arounds leave out approach quality: the not-aligned gate stands down
    /// and the aircraft keeps converging on the centerline as the phase steers it.
    /// </summary>
    private static bool ApproachQualityGateOff(PhaseContext ctx, bool forceLanding) =>
        forceLanding || !ctx.AllowsAutoGoAround(AutoGoAroundReasons.ApproachQuality);

    /// <summary>
    /// Lateral-alignment go-around: on very short final, an aircraft too far off the ASSIGNED
    /// runway's centerline and not converging fast enough to realign by the threshold goes
    /// around. 7110.65 §3-10-5.d is the on-point authority ("aligned with the wrong surface" —
    /// "go-around, you appear to be aligned with the wrong runway"; the automation it emulates
    /// is Approach Runway Verification, §5-14-9); AIM 5-5-5.a.1(b) is the pilot-side authority
    /// (missed approach when a safe landing is not possible; for the IFR case, 14 CFR 91.175(c)
    /// via AIM 5-4-7.d — "the intended runway … normal maneuvers"). Deviation is measured
    /// against the phase's own guidance line while that guidance targets the assigned runway
    /// (so a published offset approach — angular FAC offset or a laterally displaced anchor —
    /// is judged by the line the procedure intends), and against the runway centerline outright
    /// when the guidance targets some other runway — the stale-datum case. NOTE the
    /// established-track window means only a *nearby parallel or small-angle offset* wrong
    /// surface is caught; a crossing/diverging wrong runway keeps the track outside 45° and
    /// never accumulates. The convergence term is the "normal maneuvers" test: with
    /// `required = |xte| / timeToThreshold` it reduces to `sin(track-off) &lt; |xte| / dist` —
    /// the extended ground track must cross the centerline at or before the threshold —
    /// which keeps a legitimately-correcting base rollout, sidestep, or resumed S-turn out of
    /// the gate. CLANDF commits to the runway and suppresses the gate, like every other
    /// go-around, and so does a room whose automatic go-arounds leave out approach quality. Returns true when the go-around fired.
    /// </summary>
    private bool CheckLateralAlignmentGate(PhaseContext ctx, bool forceLanding)
    {
        if (ApproachQualityGateOff(ctx, forceLanding) || ctx.Runway is not { } assignedRunway)
        {
            _lateralOffCourseSec = 0;
            return false;
        }

        LatLon assignedThreshold = LandingThreshold.Resolve(assignedRunway, ctx.GroundLayout);
        double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position.Lat, ctx.Aircraft.Position.Lon, assignedThreshold.Lat, assignedThreshold.Lon);
        double signedXteNm = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, assignedThreshold, assignedRunway.TrueHeading);
        // Along-track (not slant) distance: at large xte close-in the slant overstates the
        // realignment budget exactly where it matters, and it keeps the gate armed past the
        // threshold. Also the datum every "seconds to threshold" figure below is built on.
        double alongNm = Math.Sqrt(Math.Max((distNm * distNm) - (signedXteNm * signedXteNm), 0));

        // Deviation datum: the phase's guidance line when it targets the assigned runway
        // (its ramp-lerped cross-track was captured this tick as _lastGuidanceXteNm), else
        // the assigned centerline itself — an approach chain aimed at a different runway is
        // precisely what the gate must not excuse.
        ApproachClearance? activeApproach = ctx.Aircraft.Phases?.ActiveApproach;
        bool guidanceTargetsAssigned = (activeApproach?.RunwayId is not { } guidanceRunwayId) || assignedRunway.IsActiveEnd(guidanceRunwayId);
        double deviationNm = guidanceTargetsAssigned ? _lastGuidanceXteNm : signedXteNm;
        bool offCourse = Math.Abs(deviationNm) > LateralGateXteNm;

        // Only an aircraft established inbound can be "misaligned" — a commanded joining
        // maneuver (base-to-final rollout, EF rejoin, retarget sweep) carries a large
        // track-to-course angle and takes care of its own alignment.
        bool establishedInbound = ctx.Aircraft.TrueTrack.AbsAngleTo(assignedRunway.TrueHeading) <= LateralGateEstablishedTrackDeg;

        if (_lateralGateGraceSec > 0)
        {
            // A commanded retarget/join gets time to establish — but the moment it is
            // established and on course the maneuver has succeeded, so release early
            // rather than coasting the rest of the grace with the gate blind.
            _lateralGateGraceSec = (establishedInbound && !offCourse) ? 0 : Math.Max(0, _lateralGateGraceSec - ctx.DeltaSeconds);
            _lateralOffCourseSec = 0;
            return false;
        }

        bool notConverging = false;
        if (offCourse && establishedInbound)
        {
            // Analytic cross-track rate (noise-free at tick cadence): + = drifting right of course.
            double gsNmPerSec = Math.Max(ctx.Aircraft.GroundSpeed, 40.0) / 3600.0;
            double trackVsCourseRad = (ctx.Aircraft.TrueTrack.Degrees - assignedRunway.TrueHeading.Degrees) * (Math.PI / 180.0);
            double crossRateNmPerSec = gsNmPerSec * Math.Sin(trackVsCourseRad);
            double closureNmPerSec = deviationNm > 0 ? -crossRateNmPerSec : crossRateNmPerSec;

            // "Realign in time": back on the line by the threshold (see the summary for the
            // sin-vs-ratio reduction). Tight commanded joins legitimately roll out very late;
            // whether a by-the-threshold realignment is stabilized enough is LandingPhase's
            // call — though only outside ~0.1 nm, where the time floor keeps the required
            // rate finite.
            double secondsToThreshold = alongNm / gsNmPerSec;
            double requiredNmPerSec = Math.Abs(deviationNm) / Math.Max(secondsToThreshold, LateralGateMinTimeToThresholdSec);
            notConverging = closureNmPerSec < requiredNmPerSec;
        }

        if ((alongNm > LateralGateArmDistNm) || !offCourse || !establishedInbound || !notConverging)
        {
            _lateralOffCourseSec = 0;
            return false;
        }

        _lateralOffCourseSec += ctx.DeltaSeconds;
        if (_lateralOffCourseSec < LateralGateSustainSeconds)
        {
            return false;
        }

        double xteFt = Math.Abs(signedXteNm) * GeoMath.FeetPerNm;
        _goAroundTriggered = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.FinalApproachGoAroundTriggeredNotAligned(ctx.Aircraft.Callsign, assignedRunway.Designator, xteFt, alongNm);
        }
        GoAroundHelper.Trigger(ctx, PilotResponder.BuildGoingAroundNotAligned(ctx.Aircraft, assignedRunway.Designator, xteFt));
        return true;
    }

    /// <summary>
    /// Returns the glidepath altitude a fixed lead ahead along the closure, capped to stay at least <see cref="MinLeadFt"/> below the aircraft.
    /// </summary>
    private double CappedPathAheadFt(PhaseContext ctx, double distNm, double crossingHeightFt, double closureKts, bool pastThreshold)
    {
        double signedDistNm = pastThreshold ? -distNm : distNm;
        double aheadNm = signedDistNm - (closureKts * LookaheadSec / 3600.0);
        double pathAheadFt = GlideSlopeGeometry.AltitudeAtDistance(aheadNm, _thresholdElevation, crossingHeightFt, _gsAngleDeg);
        return Math.Min(pathAheadFt, ctx.Aircraft.Altitude - MinLeadFt);
    }

    /// <summary>
    /// Glideslope capture: at or above the glideslope less <see cref="GsCaptureWindowFt"/> and laterally established. A
    /// controller's altitude held until established (<see cref="ApproachAltitudeHold"/>) is flown first: a hold set after
    /// capture clears it, and while held the glideslope is captured only when it meets the aircraft level at the held altitude
    /// (within <see cref="GsCaptureWindowFt"/> of it, above or below), so a climb through the glideslope does not capture it
    /// mid-climb and an aircraft held above it keeps the held altitude. Capture releases the hold, and so does crossing the
    /// published final approach fix (<see cref="FinalApproachFix.IsInsidePublishedFaf"/>) with the held altitude still in force;
    /// the capture from above then follows as for any aircraft.
    /// </summary>
    private void UpdateGlideslopeCapture(PhaseContext ctx, double gsAltitude, double absXte)
    {
        bool held = ApproachAltitudeHold.IsHeld(ctx.Aircraft);
        if (held && _gsCaptured)
        {
            _gsCaptured = false;
            LogGlideslopeCaptureCleared(ctx);
        }

        bool withinWindow = held
            ? IsLevelAtHeldAltitude(ctx) && (Math.Abs(ctx.Aircraft.Altitude - gsAltitude) <= GsCaptureWindowFt)
            : ctx.Aircraft.Altitude >= gsAltitude - GsCaptureWindowFt;
        if (!_gsCaptured && withinWindow && IsLaterallyEstablishedForGs(ctx, absXte))
        {
            _gsCaptured = true;
            ApproachAltitudeHold.Release(ctx.Aircraft, "glideslope captured");
        }

        ReleaseHeldAltitudeInsideFaf(ctx);
    }

    /// <summary>Logs at Debug that the glideslope capture was cleared so the aircraft flies its held altitude.</summary>
    private static void LogGlideslopeCaptureCleared(PhaseContext ctx) => Log.FinalApproachGlideslopeCaptureClearedToFly(ctx.Aircraft.Callsign);

    private static bool IsLevelAtHeldAltitude(PhaseContext ctx) =>
        (ctx.Targets.AssignedAltitude is not { } heldAltitude) || (Math.Abs(ctx.Aircraft.Altitude - heldAltitude) <= HeldAltitudeLevelToleranceFt);

    /// <summary>A held altitude still in force when the aircraft crosses the published final approach fix is released there.</summary>
    private static void ReleaseHeldAltitudeInsideFaf(PhaseContext ctx)
    {
        if (
            ApproachAltitudeHold.IsHeld(ctx.Aircraft)
            && (ctx.Runway is { } runway)
            && FinalApproachFix.IsInsidePublishedFaf(ctx.Aircraft, runway, ctx.GroundLayout)
        )
        {
            ApproachAltitudeHold.Release(ctx.Aircraft, "crossed the final approach fix");
        }
    }

    /// <summary>
    /// CLANDF forced-landing vertical/speed guidance. Commits to the glideslope and flies the
    /// <see cref="ForcedLandingProfile"/>: a descent toward an aim point on the runway ahead of the
    /// aircraft (measured signed from the landing threshold, so an aircraft already past it aims
    /// further down the runway, not back at the threshold) plus a firm approach-speed bleed.
    /// <see cref="FlightPhysics.UpdateAltitude"/> honors the commanded rate directly, so no physics
    /// clamp blocks the descent. Go-around suppression is handled by the caller.
    /// </summary>
    private void ApplyForcedLandingGuidance(PhaseContext ctx)
    {
        _gsCaptured = true;
        _fasSet = true;
        _configSet = true;

        ForcedLandingProfile.ApplyAirborneGuidance(ctx, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading, _thresholdElevation);
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Landing / option clearances, CLC, runway exits and GA always pass through.
        bool alwaysAllowed = cmd switch
        {
            CanonicalCommandType.GoAround => true,
            // SPEEDF and SPDN (SPDN RFAS included) are the explicit overrides of the §5-7-1.b.4
            // final-gate restriction; honor them additively without clearing the stabilized approach.
            CanonicalCommandType.ForceSpeedFinal => true,
            CanonicalCommandType.ForceSpeed => true,
            CanonicalCommandType.Follow => true,
            _ => false,
        };
        if (alwaysAllowed || IsLandingClearanceOrExitCommand(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        // OC on final: the pattern's final answers as the pattern does inside its entry point; an approach's final keeps the
        // approach.
        if (cmd == CanonicalCommandType.OnCourse)
        {
            return _isPatternTraffic ? CommandAcceptance.Rejected(PatternCommandHandler.ShortFinalRefusal) : OnCourseOnApproach;
        }

        // Speed-class commands are additive only when the aircraft is still
        // outside SpeedGateNm (the FAF or 5 nm, whichever is closer). Inside that gate the aircraft is
        // committed to the final approach speed: the pilot declines ("unable")
        // rather than the approach being torn down. Rejecting — not clearing —
        // keeps the stabilized final intact (a stray RFAS once wiped SWA4587's
        // OAK ILS 30). SPEEDF (handled above) is the controller's explicit override.
        if (IsSpeedFamilyCommand(cmd))
        {
            return SpeedFamilyAcceptance();
        }

        // Heading / nav / pattern / approach changes all take the aircraft off
        // the stabilized final approach — clear the phase.
        return CommandAcceptance.ClearsPhase;
    }

    /// <summary>
    /// The speed family's answer: allowed outside <see cref="SpeedGateNm"/>, else the pilot's "unable" naming the closer limit (the
    /// final approach fix, or 5nm final).
    /// </summary>
    private CommandAcceptance SpeedFamilyAcceptance() =>
        (DistanceToThresholdNm > SpeedGateNm)
            ? CommandAcceptance.Allowed
            : CommandAcceptance.Rejected($"unable, inside {FinalApproachFix.SpeedAdjustLimitWords(SpeedGateNm)} [7110.65 §5-7-1.b.4]");

    /// <summary>The §5-7-1.b.4 speed window for the tick's runway; five miles when the context carries none.</summary>
    private static double SpeedGateFor(PhaseContext ctx) =>
        (ctx.Runway is { } runway) ? FinalApproachFix.SpeedAdjustLimitNm(runway, ctx.GroundLayout) : ApproachGateDatabase.InsideFafCeilingNm;

    protected override List<ClearanceRequirement> CreateRequirements() =>
        // No per-phase requirements — clearance is tracked at PhaseList level
        [];
}

internal static partial class FinalApproachPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: started, fac={Fac:F0} (rwy {Rwy:F0}), dist={Dist:F1}nm, alt={Alt:F0}ft, apchSpd={Spd:F0}kts, "
            + "configSpd={Cfg:F0}kts, configSet={CfgSet}, fasSet={FasSet}, xte={Xte:F3}nm"
    )]
    internal static partial void FinalApproachStartedFacRwyDistNm(
        this ILogger logger,
        string callsign,
        double fac,
        double rwy,
        double dist,
        double alt,
        double spd,
        double cfg,
        bool cfgSet,
        bool fasSet,
        double xte
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: slowing to FAS {Fas:F0}kts at {Dist:F1}nm (trigger={Trigger:F2}nm)"
    )]
    internal static partial void FinalApproachSlowingToFASKtsAt(this ILogger logger, string callsign, double fas, double dist, double trigger);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: breaking off follow on {Lead}, going around (unable to maintain separation)"
    )]
    internal static partial void FinalApproachBreakingOffFollowOnGoing(this ILogger logger, string callsign, string lead);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[FinalApproach] {Callsign}: S-turn for spacing behind {Lead} at {Dist:F1}nm")]
    internal static partial void FinalApproachSTurnForSpacingBehind(this ILogger logger, string callsign, string lead, double dist);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: go-around triggered (no landing clearance at minimums: alt {Alt:F0}ft, minimums {MapAlt}ft, "
            + "{Dist:F2}nm)"
    )]
    internal static partial void FinalApproachGoAroundTriggeredNoLanding(this ILogger logger, string callsign, double alt, int mapAlt, double dist);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: go-around triggered (no landing clearance at {Agl:F0}ft AGL, {Dist:F2}nm)"
    )]
    internal static partial void FinalApproachGoAroundTriggeredNoLanding2(this ILogger logger, string callsign, double agl, double dist);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: go-around triggered (too high at MAP: {Alt:F0}ft, minimums {MapAlt}ft, at {Dist:F2}nm)"
    )]
    internal static partial void FinalApproachGoAroundTriggeredTooHigh(this ILogger logger, string callsign, double alt, int mapAlt, double dist);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: crossing threshold, dist={Dist:F3}nm, agl={Agl:F0}ft, gs={Gs:F0}kts"
    )]
    internal static partial void FinalApproachCrossingThresholdDistNmAgl(this ILogger logger, string callsign, double dist, double agl, double gs);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: slowing to config speed {Cfg:F0}kts at {Dist:F1}nm (trigger={Trigger:F2}nm)"
    )]
    internal static partial void FinalApproachSlowingToConfigSpeedKts(this ILogger logger, string callsign, double cfg, double dist, double trigger);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: slowing to approach-flap speed {Flap:F0}kts at {Dist:F1}nm (gate={Gate:F1}nm, "
            + "trigger={Trigger:F2}nm)"
    )]
    internal static partial void FinalApproachSlowingToApproachFlapSpeed(
        this ILogger logger,
        string callsign,
        double flap,
        double dist,
        double gate,
        double trigger
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[FinalApproach] {Callsign}: overshoot {Offset} ft {Side} of course past full scale {Threshold:F0} ft: reported"
    )]
    internal static partial void FinalApproachOvershootFtOfCoursePast(
        this ILogger logger,
        string callsign,
        int offset,
        string side,
        double threshold
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[FinalApproach] {Callsign}: go-around triggered (not aligned with {Runway}: {XteFt:F0} ft off centerline at {Dist:F2}nm)"
    )]
    internal static partial void FinalApproachGoAroundTriggeredNotAligned(
        this ILogger logger,
        string callsign,
        string runway,
        double xteFt,
        double dist
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[FinalApproach] {Callsign}: glideslope capture cleared to fly the held altitude")]
    internal static partial void FinalApproachGlideslopeCaptureClearedToFly(this ILogger logger, string callsign);
}
