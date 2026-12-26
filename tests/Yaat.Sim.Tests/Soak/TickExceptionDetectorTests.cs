using System.Text.Json;
using Xunit;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

public class TickExceptionDetectorTests
{
    private static SoakTickContext Context(double elapsed, SoakTickException? failure) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = [],
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
            TickException = failure,
        };

    [Fact]
    public void TickException_MakesOneHardFailureFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new TickExceptionDetector(aggregator);
        var failure = new SoakTickException("System.InvalidOperationException", "boom", "at Foo.Bar()", 42);

        detector.Observe(Context(42, failure));
        detector.Finish(Context(42, failure));
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(42);

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal("tick-exception", TickExceptionDetector.DetectorId);
        Assert.Equal(TickExceptionDetector.DetectorId, finding.DetectorId);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
        Assert.Equal("Critical", finding.Severity);
        Assert.Equal("System.InvalidOperationException", finding.SubjectKey);
        Assert.Equal(42, finding.SimTimeFirst);
        Assert.Equal(42, finding.SimTimeLast);
        Assert.Equal(0, finding.DurationSeconds);
        Assert.Contains("System.InvalidOperationException", finding.Message, StringComparison.Ordinal);
        Assert.Contains("boom", finding.Message, StringComparison.Ordinal);
        Assert.Empty(finding.Aircraft);
        Assert.Equal("at Foo.Bar()", finding.Stack);
        using var document = JsonDocument.Parse(finding.ToJsonLine());
        Assert.Equal("at Foo.Bar()", document.RootElement.GetProperty("data").GetProperty("stack").GetString());
    }

    [Fact]
    public void NoTickException_MakesNoFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new TickExceptionDetector(aggregator);

        detector.Observe(Context(20, null));
        detector.Finish(Context(20, null));

        Assert.Empty(aggregator.Finish(20));
    }

    [Fact]
    public void TickExceptionDuringGrace_IsStillRecorded()
    {
        var aggregator = new FindingAggregator();
        var detector = new TickExceptionDetector(aggregator);
        var failure = new SoakTickException("System.Exception", "early", "", 3);

        detector.Observe(Context(3, failure));
        detector.Finish(Context(3, failure));

        SoakFinding finding = Assert.Single(aggregator.Finish(3));
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
    }
}
