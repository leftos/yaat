using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

public class AiRejectionDetectorTests
{
    private static SoakTickContext Context(AiAnomalyLog log, double elapsed) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = [],
            Anomalies = log.Drain(),
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
        };

    [Fact]
    public void CommandRejections_SamePositionVerbReason_DedupToOneFindingWithOccurrences()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N2", 20, "TAXIAUTO 30: aircraft is parked");
        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N1", 25, "TAXIAUTO 30: aircraft is parked");
        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N3", 30, "TAXIAUTO 30: path blocked");
        detector.Observe(Context(log, 30));
        detector.Finish(Context(log, 40));
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(40);

        Assert.Equal(2, findings.Count);
        SoakFinding refused = findings.Single(f => f.Message.Contains("aircraft is parked", StringComparison.Ordinal));
        Assert.Equal("ai-rejection", refused.DetectorId);
        Assert.Equal(SoakTier.Progress, refused.Tier);
        Assert.Equal("gnd|TAXIAUTO|aircraft is parked", refused.SubjectKey);
        Assert.Equal(20, refused.SimTimeFirst);
        Assert.Equal(25, refused.SimTimeLast);
        Assert.Equal(5, refused.DurationSeconds);
        Assert.Empty(refused.Aircraft);
        Assert.Equal(["N1", "N2"], refused.Occurrences);
        SoakFinding blocked = findings.Single(f => f.Message.Contains("path blocked", StringComparison.Ordinal));
        Assert.Empty(blocked.Aircraft);
        Assert.Equal(["N3"], blocked.Occurrences);
    }

    [Fact]
    public void CommandRejections_NumberAndRuleSuffixVariants_DedupToOneFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N1", 20, "TAXIAUTO 30: path blocked at 3");
        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N2", 25, "TAXIAUTO 30: path blocked at 7");
        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N3", 30, "CT tower: no outcome by the effect deadline (TaxiOut)");
        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N4", 35, "CT tower: no outcome by the effect deadline (Pushback)");
        detector.Observe(Context(log, 35));
        detector.Finish(Context(log, 40));
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(40);

        Assert.Equal(2, findings.Count);
        SoakFinding numbered = findings.Single(f => f.SubjectKey == "gnd|TAXIAUTO|path blocked at #");
        Assert.Equal(["N1", "N2"], numbered.Occurrences);
        SoakFinding suffixed = findings.Single(f => f.SubjectKey == "gnd|CT|no outcome by the effect deadline");
        Assert.Equal(["N3", "N4"], suffixed.Occurrences);
    }

    [Fact]
    public void StuckAircraftAnomaly_IsNotAFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Open(AiAnomalyKind.StuckAircraft, "gnd", "N1", 20, "no movement");
        detector.Observe(Context(log, 20));
        log.Close(AiAnomalyKind.StuckAircraft, "gnd", "N1", 50);
        detector.Observe(Context(log, 50));
        detector.Finish(Context(log, 60));

        Assert.Empty(aggregator.Finish(60));
    }

    [Fact]
    public void OtherAiAnomalyKinds_MapIntoProgressFindings()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Open(AiAnomalyKind.PushbackHeld, "gnd", "N1", 20, "pushback from stand A1 held, nothing it waits for can clear");
        log.Open(AiAnomalyKind.CoordinationTimeout, "gnd", "N1", 22, "crossing of runway 30 requested at 5s is still not approved");
        log.Open(AiAnomalyKind.UnansweredPilotRequest, "twr", "N2", 24, "Takeoff request first made at 10s");
        log.Open(AiAnomalyKind.ForgottenHold, "gnd", "N3", 24, "N3 still holds short of Z2; the west end is free: RES releases it");
        detector.Observe(Context(log, 24));
        log.Close(AiAnomalyKind.PushbackHeld, "gnd", "N1", 70);
        log.Close(AiAnomalyKind.ForgottenHold, "gnd", "N3", 70);
        detector.Observe(Context(log, 70));
        detector.Finish(Context(log, 90));
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(90);

        Assert.Equal(4, findings.Count);
        SoakFinding forgotten = findings.Single(f => f.Message.Contains("ForgottenHold", StringComparison.Ordinal));
        Assert.Equal(SoakTier.Progress, forgotten.Tier);
        Assert.Equal(24, forgotten.SimTimeFirst);
        Assert.Equal(70, forgotten.SimTimeLast);
        Assert.Equal(["N3"], forgotten.Aircraft);
        SoakFinding pushback = findings.Single(f => f.Message.Contains("PushbackHeld", StringComparison.Ordinal));
        Assert.Equal(SoakTier.Progress, pushback.Tier);
        Assert.Equal(20, pushback.SimTimeFirst);
        Assert.Equal(70, pushback.SimTimeLast);
        Assert.Equal(50, pushback.DurationSeconds);
        Assert.Equal(["N1"], pushback.Aircraft);
        SoakFinding coordination = findings.Single(f => f.Message.Contains("CoordinationTimeout", StringComparison.Ordinal));
        Assert.Equal(22, coordination.SimTimeFirst);
        Assert.Equal(90, coordination.SimTimeLast);
        Assert.Equal(68, coordination.DurationSeconds);
        Assert.Equal(["N1"], coordination.Aircraft);
        SoakFinding unanswered = findings.Single(f => f.Message.Contains("UnansweredPilotRequest", StringComparison.Ordinal));
        Assert.Equal(24, unanswered.SimTimeFirst);
        Assert.Equal(90, unanswered.SimTimeLast);
        Assert.Equal(["N2"], unanswered.Aircraft);
    }

    [Fact]
    public void CommandAbandoned_IsAnOpenCloseFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Open(AiAnomalyKind.CommandAbandoned, "gnd", "N1", 20, "TAXI A @1: unable");
        detector.Observe(Context(log, 20));
        log.Close(AiAnomalyKind.CommandAbandoned, "gnd", "N1", 60);
        detector.Observe(Context(log, 60));
        detector.Finish(Context(log, 90));

        SoakFinding finding = Assert.Single(aggregator.Finish(90));
        Assert.Equal("gnd CommandAbandoned: TAXI A @1: unable", finding.Message);
        Assert.Equal((20, 60), (finding.SimTimeFirst, finding.SimTimeLast));
        Assert.Equal(["N1"], finding.Aircraft);
    }

    [Fact]
    public void AircraftAnomalyFlapping_IsCappedAtThree_WithOneSuppressedFinding()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        for (int i = 0; i < 5; i++)
        {
            double open = 20 + (i * 10);
            log.Open(AiAnomalyKind.PushbackHeld, "gnd", "N1", open, $"still held {(i + 1) * 150} s after its first ask");
            detector.Observe(Context(log, open));
            log.Close(AiAnomalyKind.PushbackHeld, "gnd", "N1", open + 5);
            detector.Observe(Context(log, open + 5));
        }

        detector.Finish(Context(log, 80));
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(80);

        Assert.Equal(4, findings.Count);
        Assert.Equal(3, findings.Count(f => f.Message.StartsWith("gnd PushbackHeld:", StringComparison.Ordinal)));
        SoakFinding suppressed = findings.Single(f => f.Message == "suppressed 2 further findings");
        Assert.Equal("N1", suppressed.SubjectKey);
        Assert.Equal(["N1"], suppressed.Aircraft);
        Assert.Equal(2, aggregator.SuppressedByAircraft[("ai-rejection", "N1")]);
    }

    [Fact]
    public void RejectionsDuringGrace_AreIgnored()
    {
        var aggregator = new FindingAggregator();
        var detector = new AiRejectionDetector(aggregator);
        var log = new AiAnomalyLog();

        log.Record(AiAnomalyKind.CommandRejected, "gnd", "N1", 5, "CT tower: not owner");
        detector.Observe(Context(log, 5));
        detector.Finish(Context(log, 20));

        Assert.Empty(aggregator.Finish(20));
    }
}
