using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3111: the approach report grades the intercept angle with the same rule as the pilot's capture (the larger of 30° off
/// the true final approach course and 30° off the runway number, the assigned heading included), and a JFAC/JLOC join, which
/// is no approach clearance, is not graded for the intercept at all. KFAT 29R: the final approach course is 305° true, the
/// declination about 12° east.
/// </summary>
public class InterceptGradeFollowsCaptureRuleTests
{
    /// <summary>a. A PTAC 262 is 28° off the runway number (33° true): the pilot accepts it, so the grade does.</summary>
    [Fact]
    public void PtacWithinThirtyOfTheRunwayNumber_IsGradedLegal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 262, altitudeFt: 3000);

        ApproachScore score = ClearAndScore(h, "PTAC 262 030 I29RY");

        Assert.True(score.IsInterceptAngleLegal, $"graded illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
    }

    /// <summary>b. UPS938: assigned 260, 30° off 290, turned onto it from 200 and captured mid-turn.</summary>
    [Fact]
    public void PtacAssignedThirtyOffTheRunwayNumber_CapturedMidTurn_IsGradedLegal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 200, altitudeFt: 3000);

        ApproachScore score = ClearAndScore(h, "PTAC 260 030 I29RY");

        ApproachClearance clearance = Assert.IsType<ApproachClearance>(h.Aircraft.Phases?.ActiveApproach);
        double captureAngle = Assert.NotNull(clearance.InterceptCaptureAngleDeg);
        double onAssignedAngle = new MagneticHeading(260).ToTrue(h.Aircraft.Declination).AbsAngleTo(clearance.FinalApproachCourse);
        Assert.True(
            captureAngle > onAssignedAngle + 1.0,
            $"captured at {captureAngle:F1}° true, on the assigned {onAssignedAngle:F1}°, not mid-turn"
        );
        string broadcast = ApproachEvaluator.FormatEstablishmentBroadcast(score);
        Assert.True(score.IsInterceptAngleLegal, $"graded illegal: {broadcast}");
        Assert.Contains("by the runway number", broadcast, StringComparison.Ordinal);
    }

    /// <summary>f. A plain CAPP on a 260 heading (the implied PTAC) is graded by the same rule.</summary>
    [Fact]
    public void CappOnAHeadingThirtyOffTheRunwayNumber_IsGradedLegal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 260, altitudeFt: 3000);

        ApproachScore score = ClearAndScore(h, "CAPP I29RY");

        Assert.True(score.IsInterceptAngleLegal, $"graded illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
    }

    /// <summary>c. A PTACF 240 is 50° off the runway number (53° true): forced, and graded illegal.</summary>
    [Fact]
    public void ForcedPtacBeyondThirty_IsGradedIllegal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 240, altitudeFt: 3000);

        ApproachScore score = ClearAndScore(h, "PTACF 240 030 I29RY");

        Assert.True(score.WasForced);
        Assert.False(score.IsInterceptAngleLegal);
    }

    /// <summary>d. A JLOC join on 248 has no legal limits: the angle is not graded.</summary>
    [Fact]
    public void JlocJoin_IsNotGradedForTheAngle()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 248, altitudeFt: 3000);

        ApproachScore score = ClearAndScore(h, "JLOC I29RY");

        Assert.True(score.IsInterceptAngleLegal, $"graded illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
    }

    /// <summary>e. A JFAC join inside the minimum intercept distance is neither graded nor warned for the distance.</summary>
    [Fact]
    public void JfacJoinInsideTheMinimum_IsNotGradedOrWarnedForTheDistance()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);

        ApproachScore score = ClearAndScore(h, "JFAC I29RY");

        Assert.True(score.IsInterceptDistanceLegal, $"graded illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
        Assert.DoesNotContain(h.Aircraft.PendingWarnings, w => w.StartsWith("Illegal intercept", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Warnings, w => w.Contains("Illegal intercept", StringComparison.Ordinal));
    }

    /// <summary>
    /// g. A JFAC then a CAPP in place before the capture: the capture is made under an approach clearance, so it is graded
    /// and warned for the distance inside the minimum.
    /// </summary>
    [Fact]
    public void JfacThenCappBeforeTheCapture_IsGradedAndWarnedForTheDistance()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "JFAC I29RY").Success);
        h.Engine.TickOneSecond();
        Assert.Null(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);

        ApproachScore score = ClearAndScore(h, "CAPP I29RY");

        Assert.False(score.IsInterceptDistanceLegal, $"graded legal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
        Assert.Contains(h.Warnings, w => w.Contains("Illegal intercept", StringComparison.Ordinal));
    }

    private static ApproachScore ClearAndScore(FatFinalHarness h, string command)
    {
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, command).Success, command);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);

        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        return Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
    }
}
