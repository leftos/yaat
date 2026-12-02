using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3112: 7110.65 5-9-1's minimum intercept distance binds only an aircraft vectored onto the final approach course
/// (InterceptCoursePhase capturing from an assigned heading). Recording: S3-FAT-3; N160TM is cleared CAPP I29RY at t=188
/// while on the ALTTA9 STAR (held as a pending clearance) and re-cleared at t=491, which flies ALTTA-SANGO-STORI under
/// ApproachNavigationPhase; replayed without the recorded actions, the held clearance flies the same legs as its route
/// and activates on the final at STORI (the RW29 bundle's N421JJ path). Either way it establishes about 4.9 nm out, inside
/// the 7.43 nm minimum, and must not be scored for it.
/// </summary>
public class PublishedProcedureInterceptDistanceScoreTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/s3-fat-3-star-end-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N160TM";
    private const int RestoreTime = 470;
    private const int ScoredBy = 600;

    [Fact]
    public void ApproachNavigationLegs_DoNotScoreTheInterceptDistance() => AssertDistanceNotScored(withRecordedActions: true);

    [Fact]
    public void HeldApproachFlownAsTheRoute_DoesNotScoreTheInterceptDistance() => AssertDistanceNotScored(withRecordedActions: false);

    [Fact]
    public void VectoredInsideTheMinimum_IsStillScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 025 I29RY").Success);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(
            score.InterceptDistanceNm < score.MinInterceptDistanceNm,
            $"captured {score.InterceptDistanceNm:F2} nm, min {score.MinInterceptDistanceNm:F2}"
        );
        Assert.False(score.IsInterceptDistanceLegal);
    }

    /// <summary>A forced PTACF inside the minimum is a vector: scored, and forced.</summary>
    [Fact]
    public void ForcedVectorInsideTheMinimum_IsScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTACF 270 025 I29RY").Success);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.True(score.WasForced);
        Assert.NotNull(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        Assert.False(score.IsInterceptDistanceLegal);
    }

    /// <summary>A direct-to the IF (SANGO) then the approach is no vector: established inside the minimum, not scored for it.</summary>
    [Fact]
    public void DirectToTheIf_DoesNotScoreTheInterceptDistance()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 3, magneticHeading: 270, altitudeFt: 3000);
        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP DCT SANGO I29RY");
        Assert.True(capp.Success, capp.Message);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 1500);

        AssertEstablishedInsideTheMinimumUnscored(h);
    }

    /// <summary>A heading and a plain CAPP far out (the implied PTAC) records the capture and scores it legal outside the minimum.</summary>
    [Fact]
    public void HeadingOntoTheCourseOutsideTheMinimum_IsScoredLegal()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP I29RY").Success);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 600);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        double captureNm = Assert.NotNull(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        Assert.True(captureNm >= score.MinInterceptDistanceNm, $"captured {captureNm:F2} nm, min {score.MinInterceptDistanceNm:F2}");
        Assert.True(score.IsInterceptDistanceLegal);
    }

    /// <summary>A visual established inside the minimum is not scored against the vectoring criteria.</summary>
    [Fact]
    public void VisualInsideTheMinimum_IsNotScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AlongNm = 5,
                OffsetNm = 0,
                AltitudeFt = 1900,
            }
        );
        h.Aircraft.Approach.HasReportedFieldInSight = true;
        CommandResult cva = h.Engine.SendCommand(FatFinalHarness.Callsign, "CVA 29R");
        Assert.True(cva.Success, cva.Message);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.StartsWith("VIS", score.ApproachId, StringComparison.Ordinal);
        AssertEstablishedInsideTheMinimumUnscored(h);
    }

    /// <summary>A straight-in (EF; an IFR arrival's EF flies it as a visual) is not scored against the vectoring criteria.</summary>
    [Fact]
    public void StraightInWithNoApproachClearance_IsNotScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(
            new FinalPlacement
            {
                AlongNm = 5,
                OffsetNm = 0,
                AltitudeFt = 1900,
            }
        );
        CommandResult ef = h.Engine.SendCommand(FatFinalHarness.Callsign, "EF 29R");
        Assert.True(ef.Success, ef.Message);

        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        AssertEstablishedInsideTheMinimumUnscored(h);
    }

    /// <summary>
    /// A JFAC vectored inside the minimum, then a plain CAPP upgrading the same clearance in place, keeps the capture and is
    /// not scored for it: the join was flown with no legal limits (YAAT-3111).
    /// </summary>
    [Fact]
    public void JoinThenCappInPlace_KeepsTheCaptureAndIsNotScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "JFAC I29RY").Success);
        h.TickUntil(ac => ac.Phases?.ActiveApproach?.InterceptCaptureDistanceNm is not null, 300);
        ApproachClearance joined = Assert.IsType<ApproachClearance>(h.Aircraft.Phases?.ActiveApproach);

        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPP I29RY").Success);
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 300);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.Same(joined, h.Aircraft.Phases?.ActiveApproach);
        Assert.NotNull(joined.InterceptCaptureDistanceNm);
        Assert.True(score.IsInterceptDistanceLegal);
    }

    /// <summary>
    /// A JFAC captured inside the minimum, then a forced CAPPF that rebuilds the clearance: the capture is dropped with the
    /// old clearance (the accepted edge), and the rebuilt approach, flown out to its legs and back, is not scored on one.
    /// </summary>
    [Fact]
    public void JoinThenRebuildingCapp_DropsTheCaptureAndIsNotScored()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 6.5, offsetNm: 1.5, magneticHeading: 270, altitudeFt: 2500);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "JFAC I29RY").Success);
        h.TickUntil(ac => ac.Phases?.ActiveApproach?.InterceptCaptureDistanceNm is not null, 300);
        ApproachClearance joined = Assert.IsType<ApproachClearance>(h.Aircraft.Phases?.ActiveApproach);

        CommandResult capp = h.Engine.SendCommand(FatFinalHarness.Callsign, "CAPPF I29RY");
        Assert.True(capp.Success, capp.Message);
        h.TickUntil(ac => ac.ActiveApproachScore is not null, 1500);

        ApproachScore score = Assert.IsType<ApproachScore>(h.Aircraft.ActiveApproachScore);
        Assert.NotSame(joined, h.Aircraft.Phases?.ActiveApproach);
        Assert.Null(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        Assert.True(score.IsInterceptDistanceLegal, $"scored illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
    }

    private static void AssertEstablishedInsideTheMinimumUnscored(FatFinalHarness h)
    {
        AircraftState ac = h.Aircraft;
        ApproachScore? established = ac.ActiveApproachScore;
        Assert.True(
            established is not null,
            $"never established: phase {ac.Phases?.CurrentPhase?.Name ?? "none"}, approach {ac.Phases?.ActiveApproach?.ApproachId ?? "none"}, "
                + $"{h.DistanceToThresholdNm():F2} nm out, {ac.Altitude:F0} ft, warnings [{string.Join("; ", h.Warnings)}]"
        );
        ApproachScore score = established;
        Assert.Null(h.Aircraft.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
        Assert.True(score.InterceptDistanceNm < score.MinInterceptDistanceNm, $"established {score.InterceptDistanceNm:F2} nm");
        Assert.True(score.IsInterceptDistanceLegal, $"scored illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}");
    }

    private void AssertDistanceNotScored(bool withRecordedActions)
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        Assert.NotNull(archive);
        using (archive)
        {
            SimLogBuilder.CreateForTest(output).InitializeSimLog();
            var engine = new SimulationEngine(
                RecordingGroundData.Evergreen("the ALTTA9 route into the I29RY final and its approach score"),
                PushPlanStore.CreateShipped()
            );
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(RestoreTime);
            Assert.NotNull(snapshot);
            engine.RestoreFromSnapshot(snapshot.State);

            engine.FastForwardTo(ScoredBy, withRecordedActions ? recording.Actions : []);

            AircraftState ac = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            ApproachScore score = Assert.IsType<ApproachScore>(ac.ActiveApproachScore);
            Assert.Null(ac.Phases?.ActiveApproach?.InterceptCaptureDistanceNm);
            Assert.True(score.InterceptDistanceNm < score.MinInterceptDistanceNm, $"established {score.InterceptDistanceNm:F2} nm");
            Assert.True(
                score.IsInterceptDistanceLegal,
                $"published-procedure final scored illegal: {ApproachEvaluator.FormatEstablishmentBroadcast(score)}"
            );
        }
    }
}
