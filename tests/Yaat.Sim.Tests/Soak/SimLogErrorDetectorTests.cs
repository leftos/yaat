using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// <see cref="SimLogErrorDetector"/>: captured Error records open one HardFailure condition per level, category and
/// message template; warnings are ignored.
/// </summary>
public class SimLogErrorDetectorTests
{
    private static CapturedLogRecord Record(LogLevel level, string category, string template, string message, string? exceptionText = null) =>
        new(level, category, new EventId(1, "Test"), message, exceptionText, DateTime.UtcNow, template);

    private static SoakTickContext Context(double elapsed, IReadOnlyList<CapturedLogRecord>? records = null) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = [],
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = records ?? [],
        };

    private static string SingleMessageInSecond(params CapturedLogRecord[] records)
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        detector.Observe(Context(1, records));
        detector.Finish(Context(2));
        return Assert.Single(aggregator.Finish(2)).Message;
    }

    [Fact]
    public void ErrorRecord_OpensOneFinding_KeyedByLevelCategoryAndTemplate()
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        CapturedLogRecord record = Record(
            LogLevel.Error,
            "Yaat.Sim.Taxi",
            "Taxi {Callsign} failed",
            "Taxi AAL1 failed",
            "System.InvalidOperationException: boom\r\n   at Foo.Bar()"
        );

        detector.Observe(Context(1, [record]));
        detector.Finish(Context(2));

        SoakFinding finding = Assert.Single(aggregator.Finish(2));
        Assert.Equal("simlog-error", SimLogErrorDetector.DetectorId);
        Assert.Equal(SimLogErrorDetector.DetectorId, finding.DetectorId);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
        Assert.Equal("Critical", finding.Severity);
        Assert.Equal("Error|Yaat.Sim.Taxi|Taxi {Callsign} failed", finding.SubjectKey);
        Assert.Empty(finding.Aircraft);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Equal("Taxi AAL1 failed: System.InvalidOperationException: boom", finding.Message);
        Assert.Equal(1.0, finding.PeakValue);
        Assert.Equal("records", finding.PeakUnit);
    }

    [Fact]
    public void SameTemplateDifferentValues_UpdatesTheSameFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        detector.Observe(Context(1, [Record(LogLevel.Error, "Cat", "Taxi {Callsign} failed", "Taxi AAL1 failed")]));
        detector.Observe(Context(2, [Record(LogLevel.Error, "Cat", "Taxi {Callsign} failed", "Taxi UAL2 failed")]));
        detector.Finish(Context(3));

        SoakFinding finding = Assert.Single(aggregator.Finish(3));
        Assert.Equal("Error|Cat|Taxi {Callsign} failed", finding.SubjectKey);
        Assert.Equal("Taxi AAL1 failed", finding.Message);
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(3, finding.SimTimeLast);
        Assert.Equal(2.0, finding.PeakValue);
    }

    [Fact]
    public void DifferentTemplate_OpensASecondFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        detector.Observe(
            Context(1, [Record(LogLevel.Error, "Cat", "First {X}", "First 1"), Record(LogLevel.Error, "Cat", "Second {X}", "Second 1")])
        );
        detector.Finish(Context(2));

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(2);
        Assert.Equal(["Error|Cat|First {X}", "Error|Cat|Second {X}"], findings.Select(f => f.SubjectKey));
    }

    [Fact]
    public void WarningRecord_OpensNothing()
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        detector.Observe(Context(1, [Record(LogLevel.Warning, "Cat", "Warn {X}", "Warn 1")]));
        detector.Finish(Context(2));

        Assert.Empty(aggregator.Finish(2));
    }

    [Fact]
    public void SameKeyRecordsInEitherArrivalOrder_OpenWithTheOrdinalFirstMessage()
    {
        CapturedLogRecord aal = Record(LogLevel.Error, "Cat", "Taxi {Callsign} failed", "Taxi AAL1 failed");
        CapturedLogRecord ual = Record(LogLevel.Error, "Cat", "Taxi {Callsign} failed", "Taxi UAL2 failed");

        Assert.Equal("Taxi AAL1 failed", SingleMessageInSecond(aal, ual));
        Assert.Equal("Taxi AAL1 failed", SingleMessageInSecond(ual, aal));
    }

    [Fact]
    public void Finish_ClosesOpenKeysAtTheFinishTime()
    {
        var aggregator = new FindingAggregator();
        var detector = new SimLogErrorDetector(aggregator);
        detector.Observe(Context(1, [Record(LogLevel.Error, "Cat", "Boom {N}", "Boom 1")]));
        detector.Observe(Context(2, [Record(LogLevel.Error, "Cat", "Boom {N}", "Boom 2")]));
        detector.Finish(Context(5));

        SoakFinding finding = Assert.Single(aggregator.Finish(5));
        Assert.Equal(1, finding.SimTimeFirst);
        Assert.Equal(5, finding.SimTimeLast);
        Assert.Equal(4, finding.DurationSeconds);
        Assert.Equal(2.0, finding.PeakValue);
    }
}
