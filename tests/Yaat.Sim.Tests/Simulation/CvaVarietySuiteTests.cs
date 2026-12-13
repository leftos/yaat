using Xunit;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3143: a visual approach issued from 22 starting situations around KOAK and KFAT (real navdata): straight-ins,
/// angled joins on an assigned heading or on the pilot's own navigation, every pattern position, high, low, and following a
/// lead. The engine flies each to touchdown or go-around, and the run is judged afterwards on its one-second trace against
/// named thresholds per category (jet, turboprop, light single). Both kinds of visual clearance are covered: RFIS then CVA,
/// and RTIS then CVA FOLLOW behind a lead on the same runway. A case that flies unreasonably today still runs every check:
/// it is skipped only while it breaches a non-empty subset of the thresholds its finding names, fails on any other
/// breach, and fails once its finding no longer reproduces. Nothing is fixed here.
/// </summary>
public sealed partial class CvaVarietySuiteTests
{
    // Stable gate, judged the first time the aircraft passes the gate height inbound. Jet and turboprop: the industry
    // visual-conditions gate of 500 ft; light single: 300 ft. Distance floor: 1.0 / 0.8 / 0.25 nm, the single's from AIM
    // 4-3-3 "complete turn to final at least 1/4 mile from the runway".
    private const double GateHeightAglFtJet = 500.0;
    private const double GateHeightAglFtTurboprop = 500.0;
    private const double GateHeightAglFtSingle = 300.0;
    private const double GateMinDistanceNmJet = 1.0;
    private const double GateMinDistanceNmTurboprop = 0.8;
    private const double GateMinDistanceNmSingle = 0.25;
    private const double GateTrackErrorDegJetTurboprop = 10.0;
    private const double GateTrackErrorDegSingle = 15.0;
    private const double GateCrossTrackNm = 0.10;
    private const double GateBankDeg = 15.0;
    private const double GateDescentFpmMaxJetTurboprop = 1000.0;
    private const double GateDescentFpmMaxSingle = 800.0;

    // The angle from the aircraft to the touchdown aim point: 3 degrees is normal, up to 4.5 at some sites (AIM 2-1-2.a.2).
    private const double GatePathAngleMinDegJetTurboprop = 2.5;
    private const double GatePathAngleMaxDegJetTurboprop = 3.5;
    private const double GatePathAngleMinDegSingle = 2.0;
    private const double GatePathAngleMaxDegSingle = 4.5;
    private const double GateSpeedBelowVappKts = 5.0;
    private const double GateSpeedAboveVappKts = 10.0;

    // The sim's own stabilized sink limit (LandingPhase.StabilizedVsiFpm), judged at the threshold crossing, and the
    // industry 1,000 fpm judged at 500 ft AGL where that is not already the gate height.
    private const double SimStabilizedVsiFpm = 1200.0;
    private const double ConsultDescentFpmAt500Agl = 1000.0;
    private const double ConsultDescentCheckAglFt = 500.0;

    // Touchdown sink rate: the last airborne second (a sim judgement call). Every descent rate is the altitude change
    // between consecutive one-second samples.
    private const double TouchdownSinkFpmMax = 600.0;

    // Whole-trace limits, from the CVA issue to touchdown or go-around. A 2 degree allowance covers the turn model's
    // bank-ramp overshoot.
    private const double MaxBankDeg = 30.0;
    private const double BankRampAllowanceDeg = 2.0;
    private const double MaxBankBelowGateDegJetTurboprop = 15.0;
    private const double MaxBankBelowGateDegSingle = 20.0;
    private const double MaxDescentFpmAboveGateJet = 3000.0;
    private const double MaxDescentFpmAboveGateTurboprop = 2000.0;
    private const double MaxDescentFpmAboveGateSingle = 1200.0;
    private const double Below1000AglFt = 1000.0;
    private const double MaxDescentFpmBelow1000AglJet = 1500.0;
    private const double MaxDescentFpmBelow1000AglTurboprop = 1200.0;
    private const double MaxDescentFpmBelow1000AglSingle = 1000.0;

    // After the gate, no climb more than 100 ft above the lowest altitude flown since (below the path the pilot reduces
    // the descent, never climbs back).
    private const double NoClimbAfterGateFt = 100.0;

    // Inside the PAPI's 3.4 nm and +/-10 degree coverage (AIM 2-1-2.b), a descending aircraft stays no more than 100 ft
    // below the 3 degree path (AIM 7-4-8.e.1, VGSI at-or-above). Level flight below the path before intercepting it is
    // the expected behaviour of a low arrival, so only descending seconds count.
    private const double NotBelowPathInsideNm = 3.4;
    private const double NotBelowPathToleranceFt = 100.0;
    private const double NormalPathAngleDeg = 3.0;
    private const double PapiConeDeg = 10.0;

    // 14 CFR 91.117(c): at most 200 kt within 4 nm of the primary Class C airport (its reference point), at or below 2,500 ft
    // above the surface.
    private const double ClassCRadiusNm = 4.0;
    private const double ClassCCeilingAglFt = 2500.0;
    private const double ClassCSpeedKts = 200.0;

    // Turning: at most 90 degrees beyond the geometric minimum turn without a pilot advisory; no reversal of more than 30
    // degrees each way except the turn onto final, which ends within 20 degrees of the course and 0.1 nm of the centerline.
    private const double ExcessTurnDeg = 90.0;
    private const double ReversalDeg = 30.0;
    private const double RollOutExemptionDeg = 20.0;
    private const double RollOutCenterlineNm = 0.1;

    // Overshoot of the extended centerline on the far side after first crossing it, by where the join happened (beyond or
    // inside 3 nm), and never more than half the spacing to a parallel on that side (AIM 4-3-3 key 7).
    private const double OvershootJoinSplitNm = 3.0;
    private const double CenterlineOvershootNmFarJet = 0.5;
    private const double CenterlineOvershootNmNearJet = 0.25;
    private const double CenterlineOvershootNmFarTurboprop = 0.4;
    private const double CenterlineOvershootNmNearTurboprop = 0.2;
    private const double CenterlineOvershootNmFarSingle = 0.25;
    private const double CenterlineOvershootNmNearSingle = 0.15;

    // Straight-in and angled joins starting at or below 1,500 ft AGL (single 1,000): no descent more than 300 ft below the
    // issue altitude before the track is within 45 degrees of the course (AIM 2-1-2: descend on a VGSI only once aligned).
    // Pattern cases: no such descent while the track is more than 135 degrees off the course and the aircraft is not yet
    // abeam the approach end (AIM 4-3-3 key 2: maintain pattern altitude until abeam the approach end on downwind).
    private const double AlignmentTrackErrorDeg = 45.0;
    private const double PatternDownwindTrackErrorDeg = 135.0;
    private const double PatternDescentMarginFt = 300.0;
    private const double PatternCeilingAglFtJetTurboprop = 1500.0;
    private const double PatternCeilingAglFtSingle = 1000.0;

    // Touchdown in the first 3,000 ft past the landing threshold (P/CG touchdown zone), within twice the time the
    // route plus 2 nm takes at Vapp.
    private const double TouchdownZoneFt = 3000.0;
    private const double TimeToTouchdownExtraNm = 2.0;
    private const double TimeToTouchdownFactor = 2.0;

    // A straight-in is within Vapp+20 kt at 1,000 ft AGL (a sim judgement call). Descending on the 3 degree path (within
    // 100 ft of it) below 3,000 ft AGL, the deceleration averaged over 5 s is at most 1.0 kt/s for jets and turboprops and
    // 1.5 kt/s for singles.
    private const double StraightInSpeedCheckAglFt = 1000.0;
    private const double StraightInSpeedAboveVappKts = 20.0;
    private const double MaxDecelKtsPerSecJetTurboprop = 1.0;
    private const double MaxDecelKtsPerSecSingle = 1.5;
    private const int DecelWindowSeconds = 5;
    private const double DecelCheckBelowAglFt = 3000.0;
    private const double OnPathToleranceFt = 100.0;

    // An assigned heading is held within 3 degrees until the turn onto the course must start: the lead of a 25 degree bank
    // turn at the sampled ground speed, plus 0.3 nm, before the centerline along that heading.
    private const double HeldHeadingToleranceDeg = 3.0;
    private const double HeldHeadingTurnBankDeg = 25.0;
    private const double HeldHeadingMarginNm = 0.3;
    private const double GravityFtPerSec2 = 32.174;

    // A follower keeps at least 3 nm behind a lead of its own class.
    private const double FollowSpacingMinNm = 3.0;

    // Test-side measuring choices: the aim point 1,000 ft past the threshold; the geometric minimum turn goes via a point
    // 1 nm out on final; per-second heading changes under 0.5 degrees are straight flight; a side of the centerline is
    // taken beyond 0.02 nm; a go-around counts as "at the gate" down to 100 ft under it.
    private const double AimPointFt = 1000.0;
    private const double JoinReferenceNm = 1.0;
    private const double TurnNoiseDeg = 0.5;
    private const double CenterlineSideToleranceNm = 0.02;
    private const double GoAroundGateToleranceFt = 100.0;
    private const double LeadSpeedAboveVappKts = 20.0;
    private const double SpawnSpeedAboveVappKts = 10.0;
    private const int InSightWaitSeconds = 15;
    private const int HangGuardSeconds = 1200;

    private static readonly CvaLimits JetLimits = new()
    {
        GateHeightAglFt = GateHeightAglFtJet,
        GateMinDistanceNm = GateMinDistanceNmJet,
        GateTrackErrorDeg = GateTrackErrorDegJetTurboprop,
        GateDescentFpmMax = GateDescentFpmMaxJetTurboprop,
        GatePathAngleMinDeg = GatePathAngleMinDegJetTurboprop,
        GatePathAngleMaxDeg = GatePathAngleMaxDegJetTurboprop,
        MaxBankBelowGateDeg = MaxBankBelowGateDegJetTurboprop,
        MaxDescentFpmAboveGate = MaxDescentFpmAboveGateJet,
        MaxDescentFpmBelow1000Agl = MaxDescentFpmBelow1000AglJet,
        CenterlineOvershootNmFar = CenterlineOvershootNmFarJet,
        CenterlineOvershootNmNear = CenterlineOvershootNmNearJet,
        PatternCeilingAglFt = PatternCeilingAglFtJetTurboprop,
        MaxDecelKtsPerSec = MaxDecelKtsPerSecJetTurboprop,
    };

    private static readonly CvaLimits TurbopropLimits = new()
    {
        GateHeightAglFt = GateHeightAglFtTurboprop,
        GateMinDistanceNm = GateMinDistanceNmTurboprop,
        GateTrackErrorDeg = GateTrackErrorDegJetTurboprop,
        GateDescentFpmMax = GateDescentFpmMaxJetTurboprop,
        GatePathAngleMinDeg = GatePathAngleMinDegJetTurboprop,
        GatePathAngleMaxDeg = GatePathAngleMaxDegJetTurboprop,
        MaxBankBelowGateDeg = MaxBankBelowGateDegJetTurboprop,
        MaxDescentFpmAboveGate = MaxDescentFpmAboveGateTurboprop,
        MaxDescentFpmBelow1000Agl = MaxDescentFpmBelow1000AglTurboprop,
        CenterlineOvershootNmFar = CenterlineOvershootNmFarTurboprop,
        CenterlineOvershootNmNear = CenterlineOvershootNmNearTurboprop,
        PatternCeilingAglFt = PatternCeilingAglFtJetTurboprop,
        MaxDecelKtsPerSec = MaxDecelKtsPerSecJetTurboprop,
    };

    private static readonly CvaLimits SingleLimits = new()
    {
        GateHeightAglFt = GateHeightAglFtSingle,
        GateMinDistanceNm = GateMinDistanceNmSingle,
        GateTrackErrorDeg = GateTrackErrorDegSingle,
        GateDescentFpmMax = GateDescentFpmMaxSingle,
        GatePathAngleMinDeg = GatePathAngleMinDegSingle,
        GatePathAngleMaxDeg = GatePathAngleMaxDegSingle,
        MaxBankBelowGateDeg = MaxBankBelowGateDegSingle,
        MaxDescentFpmAboveGate = MaxDescentFpmAboveGateSingle,
        MaxDescentFpmBelow1000Agl = MaxDescentFpmBelow1000AglSingle,
        CenterlineOvershootNmFar = CenterlineOvershootNmFarSingle,
        CenterlineOvershootNmNear = CenterlineOvershootNmNearSingle,
        PatternCeilingAglFt = PatternCeilingAglFtSingle,
        MaxDecelKtsPerSec = MaxDecelKtsPerSecSingle,
    };

    /// <summary>
    /// The 22 situations. Positions are from the cleared runway's landing threshold: along the extended centerline (out on
    /// the approach is positive; Midfield and DepartureEnd shift the origin up the runway) and across it (right of the
    /// landing course is positive). The heading is the runway's true course plus an offset; a downwind flies the reciprocal.
    /// A pattern row's legs are the downwind (or outbound) leg, the base and the final its pilot action describes.
    /// </summary>
    private static readonly CvaCase[] CaseTable =
    [
        Oak30(1, "10 nm straight-in, 3,000 ft, 210 kt", "B738", CvaCategory.Jet) with
        {
            AlongNm = 10,
            AltitudeAglFt = 3000,
            IasKts = 210,
        },
        Oak30(2, "4 nm straight-in on path, 180 kt", "B738", CvaCategory.Jet) with
        {
            AlongNm = 4,
            AltitudeAglFt = 1300,
            IasKts = 180,
        },
        // "12 nm, 30 deg off centerline" as a lateral offset, not a radial: a 30 degree radial at 12 nm meets a 30 degree
        // intercept at the threshold. 12 nm out and 3 nm left puts the 30 degree join about 6.8 nm out.
        Fat29R(3, "12 nm left of final, FH for a 30 degree intercept", "B738", CvaCategory.Jet) with
        {
            AlongNm = 12,
            OffsetNm = -3,
            HeadingOffsetDeg = 30,
            AssignHeading = true,
            AltitudeAglFt = 4000,
            IasKts = 210,
        },
        // Case 3 mirrored to the right, on the converging heading with no FH: the pilot's own join.
        Fat29R(4, "12 nm right of final, 30 degrees converging, own navigation", "B738", CvaCategory.Jet) with
        {
            AlongNm = 12,
            OffsetNm = 3,
            HeadingOffsetDeg = -30,
            AltitudeAglFt = 4000,
            IasKts = 210,
        },
        Oak30(5, "base position 8 nm abeam, 6 nm out", "DH8D", CvaCategory.Turboprop) with
        {
            AlongNm = 6,
            OffsetNm = 8,
            HeadingOffsetDeg = -90,
            AltitudeAglFt = 3000,
            IasKts = 200,
        },
        // Downwind from midfield (half of 28R, 0.45 nm) to the base turn 45 degrees past the threshold (1 nm), base 1 nm,
        // final 1 nm.
        Oak28R(6, "left downwind 1 nm abeam midfield", -1.0) with
        {
            HeadingOffsetDeg = 180,
            AlongFrom = CvaAlongBase.Midfield,
            Pattern = true,
            PatternLegsNm = 3.5,
        },
        // As case 6 on the right at 1.5 nm: downwind 0.45 + 1.5, base 1.5, final 1.5.
        Oak28R(7, "right downwind 1.5 nm abeam midfield", 1.5) with
        {
            HeadingOffsetDeg = 180,
            AlongFrom = CvaAlongBase.Midfield,
            Pattern = true,
            PatternLegsNm = 5.0,
        },
        // Base 3 nm, final 3 nm.
        Fat29R(8, "left base, 3 nm final, 3 nm lateral", "DH8D", CvaCategory.Turboprop) with
        {
            AlongNm = 3,
            OffsetNm = -3,
            HeadingOffsetDeg = 90,
            AltitudeAglFt = 1500,
            IasKts = 160,
            Pattern = true,
            PatternLegsNm = 6.0,
        },
        // Downwind from 2 nm past the departure end along 29R (1.5 nm) to a 4 nm final: 7.5; base 1 nm; final 4 nm.
        Fat29R(9, "crosswind 2 nm past the departure end, 1 nm lateral", "B738", CvaCategory.Jet) with
        {
            AlongNm = -2,
            AlongFrom = CvaAlongBase.DepartureEnd,
            OffsetNm = -1,
            HeadingOffsetDeg = -90,
            AltitudeAglFt = 1500,
            IasKts = 180,
            Pattern = true,
            PatternLegsNm = 12.5,
        },
        // Downwind from midfield (half of 30, 0.8 nm) to a 4 nm final: 4.8; base 3 nm; final 4 nm.
        Oak30(10, "downwind 3 nm abeam midfield", "B738", CvaCategory.Jet) with
        {
            AlongFrom = CvaAlongBase.Midfield,
            OffsetNm = -3,
            HeadingOffsetDeg = 180,
            AltitudeAglFt = 2000,
            IasKts = 200,
            Pattern = true,
            PatternLegsNm = 11.8,
        },
        // Outbound from midfield (0.75 nm) to a 5 nm teardrop, then a 5 nm final.
        Fat29R(11, "over the field, crossing perpendicular", "B738", CvaCategory.Jet) with
        {
            AlongFrom = CvaAlongBase.Midfield,
            HeadingOffsetDeg = 90,
            AltitudeAglFt = 2500,
            IasKts = 200,
            Pattern = true,
            PatternLegsNm = 11.0,
        },
        // Downwind past the field: 5 nm to the departure end, the runway (1.7 nm), 6 nm to the base; base 1.5; final 6.
        Oak30(12, "5 nm past the departure end, inbound on the reciprocal", "B738", CvaCategory.Jet) with
        {
            AlongNm = -5,
            AlongFrom = CvaAlongBase.DepartureEnd,
            HeadingOffsetDeg = 180,
            AltitudeAglFt = 3000,
            IasKts = 210,
            Pattern = true,
            PatternLegsNm = 20.0,
        },
        // As case 12 from 8 nm: downwind 8 + 1.5 + 6, base 1.5, final 6.
        Fat29R(13, "8 nm off the departure end, head-on on the reciprocal", "DH8D", CvaCategory.Turboprop) with
        {
            AlongNm = -8,
            AlongFrom = CvaAlongBase.DepartureEnd,
            HeadingOffsetDeg = 180,
            AltitudeAglFt = 3000,
            IasKts = 200,
            Pattern = true,
            PatternLegsNm = 23.0,
        },
        Oak30(14, "high and fast: 8 nm, 6,000 ft, 250 kt", "B738", CvaCategory.Jet) with
        {
            AlongNm = 8,
            AltitudeAglFt = 6000,
            IasKts = 250,
            Expect = CvaExpect.LandOrAlternative,
        },
        Oak30(15, "high and close: 3 nm, 3,000 ft, 200 kt", "B738", CvaCategory.Jet) with
        {
            AlongNm = 3,
            AltitudeAglFt = 3000,
            IasKts = 200,
            Expect = CvaExpect.LandOrAlternative,
        },
        Fat29R(16, "low and slow: 10 nm, 1,000 ft, Vapp+10", "DH8D", CvaCategory.Turboprop) with
        {
            AlongNm = 10,
            AltitudeAglFt = 1000,
        },
        Oak28R(17, "low and slow: 5 nm, 500 ft, 75 kt", 0.0) with
        {
            AlongNm = 5,
            AltitudeAglFt = 500,
            IasKts = 75,
        },
        // 9 nm out on the radial 20 degrees right of the extended centerline, flying the landing course.
        Oak30(18, "FOLLOW a B738 on 5 nm final from 9 nm, 20 degrees off", "B738", CvaCategory.Jet) with
        {
            AlongNm = 8.46,
            OffsetNm = 3.08,
            AltitudeAglFt = 3000,
            IasKts = 210,
            Clearance = CvaClearance.FollowTraffic,
            LeadType = "B738",
            LeadAlongNm = 5,
            MinSpacingNm = FollowSpacingMinNm,
        },
        Fat29R(19, "FOLLOW a B763 on 4 nm final, single at 6 nm", "C172", CvaCategory.Single) with
        {
            AlongNm = 6,
            AltitudeAglFt = 2000,
            IasKts = 100,
            Clearance = CvaClearance.FollowTraffic,
            LeadType = "B763",
            LeadAlongNm = 4,
            StayAboveLead = true,
        },
        // Abeam the threshold on downwind: extend 4 nm, base 1.5 nm, final 4 nm.
        Oak30(20, "abeam the threshold on downwind, 1.5 nm lateral", "B738", CvaCategory.Jet) with
        {
            OffsetNm = -1.5,
            HeadingOffsetDeg = 180,
            AltitudeAglFt = 1500,
            IasKts = 200,
            Pattern = true,
            PatternLegsNm = 9.5,
        },
        // Base at 45 degrees past the threshold: downwind 1.5 nm, base 1.5 nm, final 1.5 nm.
        Oak28R(21, "abeam the threshold on downwind, 1.5 nm lateral", -1.5) with
        {
            HeadingOffsetDeg = 180,
            Pattern = true,
            PatternLegsNm = 4.5,
        },
        // "15 nm, 60 deg off course" as a lateral offset, not a radial: 15 nm out and 6 nm right puts the 60 degree join
        // about 11.5 nm out.
        Fat29R(22, "15 nm right of final, FH for a 60 degree intercept, 250 kt", "B738", CvaCategory.Jet) with
        {
            AlongNm = 15,
            OffsetNm = 6,
            HeadingOffsetDeg = -60,
            AssignHeading = true,
            AltitudeAglFt = 5000,
            IasKts = 250,
        },
    ];

    /// <summary>
    /// Cases that fly unreasonably today, each with the threshold names it is expected to breach. The case is skipped while
    /// its breaches are a non-empty subset of these.
    /// </summary>
    private static readonly Dictionary<int, CvaFinding> Findings = new()
    {
        [1] = new(
            "(YAAT-3153) B738 straight-in from 10 nm is still 43 kt above Vapp at 1,000 ft, then slows 2.2 kt/s (5 s average) on the path",
            ["StraightInSpeedAboveVappKts", "MaxDecelKtsPerSec"]
        ),
        [2] = new(
            "(YAAT-3153) B738 straight-in from 4 nm is still 36 kt above Vapp at 1,000 ft, then slows 2.0 kt/s on the path",
            ["StraightInSpeedAboveVappKts", "MaxDecelKtsPerSec"]
        ),
        [3] = new(
            "(YAAT-3778, YAAT-3153) B738 on FH for a 30 degree join starts InterceptCoursePhase's full-radius capture lead "
                + "before the harness's turn point (YAAT-3778); slows 2.1 kt/s on the path (YAAT-3153)",
            ["HeldAssignedHeading", "MaxDecelKtsPerSec"]
        ),
        [4] = new("(YAAT-3153) B738 on its own 30 degree join slows 2.0 kt/s on the path", ["MaxDecelKtsPerSec"]),
        [5] = new("(YAAT-3153) DH8D from a base position slows 2.1 kt/s on the path", ["MaxDecelKtsPerSec"]),
        [6] = new(
            "(YAAT-3156) C172 left downwind for 28R passes the 300 ft gate still 59 deg off the final course",
            ["GateTrackErrorDeg", "GateCrossTrackNm", "GateBankDeg"]
        ),
        [7] = new(
            "(YAAT-3156, YAAT-3158) C172 right downwind for 28R passes the 300 ft gate still 58 deg off the final course; 639 fpm at touchdown",
            ["GateTrackErrorDeg", "GateCrossTrackNm", "GateBankDeg", "TouchdownSinkFpmMax"]
        ),
        [8] = new(
            "(YAAT-3154, YAAT-3153) DH8D from a 3 nm left base overshoots the centerline and passes the 500 ft gate 18 deg off course at 19 deg bank",
            ["GateTrackErrorDeg", "GateBankDeg", "MaxBankBelowGateDeg", "CenterlineOvershootNm", "MaxDecelKtsPerSec"]
        ),
        [9] = new(
            "(YAAT-3155, YAAT-3154) B738 from the crosswind descends 685 ft below pattern altitude on the downwind side; "
                + "at the gate 87 deg off course",
            [
                "PatternAltitudeUntilAbeam",
                "GateTrackErrorDeg",
                "GateCrossTrackNm",
                "GateBankDeg",
                "GatePathAngleMinDeg",
                "GateSpeedAboveVappKts",
                "MaxBankBelowGateDeg",
                "ExcessTurnDeg",
                "JoinInsidePapiCone",
            ]
        ),
        [10] = new(
            "(YAAT-3157, YAAT-3154, YAAT-3158, YAAT-3153) B738 from a wide downwind flies an S-turn in the pattern entry "
                + "and overshoots the final turn by 26 deg",
            ["ExcessTurnDeg", "ReversalDeg", "TouchdownSinkFpmMax", "MaxDecelKtsPerSec"]
        ),
        [11] = new(
            "(YAAT-3156, YAAT-3154, YAAT-3158, YAAT-3153) Over KFAT the field is in sight, then the join lies 27 deg inside the PAPI cone, "
                + "the turns add 93 deg, the gate passes 30 deg off course at 18 deg bank; 682 fpm at touchdown, slows 2.0 kt/s on the path",
            [
                "GateTrackErrorDeg",
                "GateCrossTrackNm",
                "MaxBankBelowGateDeg",
                "ExcessTurnDeg",
                "JoinInsidePapiCone",
                "TouchdownSinkFpmMax",
                "MaxDecelKtsPerSec",
            ]
        ),
        [12] = new("(YAAT-3153) B738 from behind the runway slows 1.7 kt/s on the path", ["MaxDecelKtsPerSec"]),
        [13] = new(
            "(YAAT-3153, YAAT-3158) DH8D from beyond the far end slows 1.9 kt/s on the path and touches down at 649 fpm",
            ["MaxDecelKtsPerSec", "TouchdownSinkFpmMax"]
        ),
        [16] = new(
            "(YAAT-3158, YAAT-3153) DH8D on a low straight-in touches down at 659 fpm and slows 2.0 kt/s on the path",
            ["TouchdownSinkFpmMax", "MaxDecelKtsPerSec"]
        ),
        [18] = new("(YAAT-3153) B738 following a B738 slows 2.2 kt/s on the path", ["MaxDecelKtsPerSec"]),
        [19] = new(
            "(YAAT-3159, YAAT-3160, YAAT-3153) C172 following a B763 touches down while the B763 is still on the runway, "
                + "280 ft short of its touchdown point",
            ["LeadClearedRunway", "TouchdownBeyondLead", "MaxDecelKtsPerSec"]
        ),
        [20] = new(
            "(YAAT-3158, YAAT-3153) B738 from downwind abeam the threshold touches down at 672 fpm and slows 1.7 kt/s on the path",
            ["TouchdownSinkFpmMax", "MaxDecelKtsPerSec"]
        ),
        [21] = new(
            "(YAAT-3156) C172 abeam the 28R threshold on downwind has the field in sight, then passes the gate 58 deg off the final course",
            ["GateTrackErrorDeg", "GateCrossTrackNm", "GateBankDeg"]
        ),
        [22] = new(
            "(YAAT-3778, YAAT-3153) B738 on FH for a 60 degree join starts InterceptCoursePhase's full-radius capture lead "
                + "before the harness's turn point (YAAT-3778); slows 2.0 kt/s on the path (YAAT-3153)",
            ["HeldAssignedHeading", "MaxDecelKtsPerSec"]
        ),
    };

    private readonly ITestOutputHelper _output;

    public CvaVarietySuiteTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    public static IEnumerable<TheoryDataRow<int>> Situations() =>
        CaseTable.Select(c => new TheoryDataRow<int>(c.Id) { TestDisplayName = $"CVA case {c.Id:00}: {c.Name}" });

    [Theory]
    [MemberData(nameof(Situations))]
    public void Cva_FromSituation_FliesWithinTheLimits(int caseId)
    {
        CvaCase situation = CaseTable.Single(c => c.Id == caseId);

        CvaRun run = Fly(situation);
        WriteRun(run);
        if (run.Outcome == CvaOutcome.Hung)
        {
            Assert.Fail($"case {caseId} hung: no touchdown or go-around within {HangGuardSeconds} s; last {Describe(run.Samples[^1])}");
        }

        List<CvaBreach> breaches = Judge(run);
        string measured = string.Join("; ", breaches.Select(b => b.Text));
        if (Findings.TryGetValue(caseId, out CvaFinding? finding))
        {
            AssertFindingStillHolds(caseId, finding, breaches, measured);
        }

        Assert.True(breaches.Count == 0, $"case {caseId} ({run.Outcome}): {measured}");
    }

    private static void AssertFindingStillHolds(int caseId, CvaFinding finding, List<CvaBreach> breaches, string measured)
    {
        string[] extra = [.. breaches.Select(b => b.Name).Distinct().Except(finding.Breaches)];
        Assert.True(extra.Length == 0, $"case {caseId}: breaches beyond CVA-FINDING-{caseId} ({string.Join(", ", extra)}): {measured}");
        if (breaches.Count == 0)
        {
            Assert.Fail($"CVA-FINDING-{caseId} no longer reproduces; remove it");
        }

        Assert.Skip($"CVA-FINDING-{caseId}: {finding.Text} [{measured}]");
    }

    private static CvaLimits LimitsFor(CvaCategory category) =>
        category switch
        {
            CvaCategory.Jet => JetLimits,
            CvaCategory.Turboprop => TurbopropLimits,
            CvaCategory.Single => SingleLimits,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "no limits for this category"),
        };

    private static CvaCase Oak30(int id, string name, string type, CvaCategory category) =>
        new()
        {
            Id = id,
            Name = $"KOAK 30 {name}",
            AirportId = "OAK",
            RunwayId = "30",
            AircraftType = type,
            Category = category,
        };

    private static CvaCase Oak28R(int id, string name, double offsetNm) =>
        new()
        {
            Id = id,
            Name = $"KOAK 28R C172 {name}",
            AirportId = "OAK",
            RunwayId = "28R",
            ParallelRunwayId = "28L",
            AircraftType = "C172",
            Category = CvaCategory.Single,
            OffsetNm = offsetNm,
            AltitudeAglFt = 1000,
            IasKts = 90,
        };

    private static CvaCase Fat29R(int id, string name, string type, CvaCategory category) =>
        new()
        {
            Id = id,
            Name = $"KFAT 29R {name}",
            AirportId = "FAT",
            RunwayId = "29R",
            ParallelRunwayId = "29L",
            AircraftType = type,
            Category = category,
        };
}
