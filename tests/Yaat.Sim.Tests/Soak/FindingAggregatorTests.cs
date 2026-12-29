using System.Text.Json;
using Xunit;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Soak;

public class FindingAggregatorTests
{
    [Fact]
    public void OpenUpdateClose_MakesOneFinding_WithFirstLastDurationAndPeak()
    {
        var aggregator = new FindingAggregator();
        const string detector = "stuck-aircraft";
        aggregator.Open(new SoakConditionOpen(detector, "N152SP", "N152SP", SoakTier.Progress, 20, "no progress", "ft", null));
        aggregator.Update(new SoakConditionUpdate(detector, "N152SP", 30, 12.5, null, "N152SP"));
        aggregator.Update(new SoakConditionUpdate(detector, "N152SP", 50, 41.0, null, null));
        aggregator.Update(new SoakConditionUpdate(detector, "N152SP", 60, 18.0, null, null));
        aggregator.Close(detector, "N152SP", 80);

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(100);

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal(detector, finding.DetectorId);
        Assert.Equal(SoakTier.Progress, finding.Tier);
        Assert.Equal("Warning", finding.Severity);
        Assert.Equal("N152SP", finding.SubjectKey);
        Assert.Equal(20, finding.SimTimeFirst);
        Assert.Equal(80, finding.SimTimeLast);
        Assert.Equal(60, finding.DurationSeconds);
        Assert.Equal(41.0, finding.PeakValue);
        Assert.Equal("ft", finding.PeakUnit);
        Assert.Null(finding.Stack);
        Assert.Equal("no progress", finding.Message);
        Assert.Equal(["N152SP"], finding.Aircraft);
        Assert.Equal(["N152SP"], finding.Occurrences);
    }

    [Fact]
    public void GracePeriod_HoldsNonHardFailureOpensUntilTenSeconds_ButNotHardFailure()
    {
        var aggregator = new FindingAggregator();
        aggregator.Open(new SoakConditionOpen("progress", "A", null, SoakTier.Progress, 5, "too early", null, null));
        aggregator.Close("progress", "A", 8);
        aggregator.Open(new SoakConditionOpen("progress", "B", null, SoakTier.Progress, 5, "held", null, null));
        aggregator.Update(new SoakConditionUpdate("progress", "B", 12, null, null, null));
        aggregator.Close("progress", "B", 20);
        aggregator.Open(new SoakConditionOpen("progress", "C", null, SoakTier.Progress, 5, "still open", null, null));
        aggregator.Open(new SoakConditionOpen("hard", "boom", null, SoakTier.HardFailure, 5, "tick failure", null, null));
        aggregator.Close("hard", "boom", 5);

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(40);

        Assert.Equal(3, findings.Count);
        Assert.DoesNotContain(findings, f => f.SubjectKey == "A");
        SoakFinding held = findings.Single(f => f.SubjectKey == "B");
        Assert.Equal(10, held.SimTimeFirst);
        Assert.Equal(20, held.SimTimeLast);
        Assert.Equal(10, held.DurationSeconds);
        SoakFinding stillOpen = findings.Single(f => f.SubjectKey == "C");
        Assert.Equal(10, stillOpen.SimTimeFirst);
        Assert.Equal(40, stillOpen.SimTimeLast);
        SoakFinding hard = findings.Single(f => f.SubjectKey == "boom");
        Assert.Equal(SoakTier.HardFailure, hard.Tier);
        Assert.Equal(5, hard.SimTimeFirst);
    }

    [Fact]
    public void PerDetectorCap_CountsDuringEpisode_AndSynthesizesOneSuppressedFinding()
    {
        var aggregator = new FindingAggregator();
        for (int i = 0; i < 105; i++)
        {
            string subject = $"S{i:D3}";
            aggregator.Open(new SoakConditionOpen("noisy", subject, null, SoakTier.Progress, 20 + i, "m", null, null));
            aggregator.Close("noisy", subject, 21 + i);
        }

        Assert.Equal(5, aggregator.SuppressedByDetector["noisy"]);

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(200);

        Assert.Equal(101, findings.Count);
        Assert.Equal(100, findings.Count(f => f.SubjectKey != "suppressed"));
        SoakFinding suppressed = findings.Single(f => f.SubjectKey == "suppressed");
        Assert.Equal("suppressed 5 further findings", suppressed.Message);
        Assert.Equal(SoakTier.Progress, suppressed.Tier);
        Assert.Equal(5, aggregator.SuppressedByDetector["noisy"]);
    }

    [Fact]
    public void PerAircraftSubjectCap_StoresThree_AndCountsOverflow()
    {
        var aggregator = new FindingAggregator();
        for (int i = 0; i < 5; i++)
        {
            aggregator.Open(new SoakConditionOpen("stuck", "N152SP", "N152SP", SoakTier.Progress, 20 + i, $"episode {i}", null, null));
            aggregator.Close("stuck", "N152SP", 30 + i);
        }

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(100);

        Assert.Equal(4, findings.Count);
        Assert.Equal(3, findings.Count(f => (f.SubjectKey == "N152SP") && f.Message.StartsWith("episode", StringComparison.Ordinal)));
        SoakFinding synthetic = findings.Single(f => f.Message == "suppressed 2 further findings");
        Assert.Equal("N152SP", synthetic.SubjectKey);
        Assert.Equal(["N152SP"], synthetic.Aircraft);
        Assert.Equal(2, aggregator.SuppressedByAircraft[("stuck", "N152SP")]);
    }

    [Fact]
    public void CappedAircraft_RepeatedOpenWhileHeld_CountsOncePerEpisodeCondition()
    {
        var aggregator = new FindingAggregator();
        for (int i = 0; i < 3; i++)
        {
            aggregator.Open(new SoakConditionOpen("stuck", $"S{i}", "N1", SoakTier.Progress, 20 + i, "first", null, null));
            aggregator.Close("stuck", $"S{i}", 25 + i);
        }

        for (int t = 30; t <= 90; t++)
        {
            aggregator.Open(new SoakConditionOpen("stuck", "S3", "N1", SoakTier.Progress, t, "held", null, null));
        }

        Assert.Equal(1, aggregator.SuppressedByAircraft[("stuck", "N1")]);
        IReadOnlyList<SoakFinding> findings = aggregator.Finish(100);
        Assert.Equal(4, findings.Count);
        SoakFinding suppressed = findings.Single(f => f.Message == "suppressed 1 further findings");
        Assert.Equal("N1", suppressed.SubjectKey);
        Assert.Equal(["N1"], suppressed.Aircraft);
    }

    [Fact]
    public void Finish_ClosesConditionsStillOpenAtLastSimSecond()
    {
        var aggregator = new FindingAggregator();
        aggregator.Open(new SoakConditionOpen("open", "N1", "N1", SoakTier.Progress, 20, "never closed", null, null));
        aggregator.Update(new SoakConditionUpdate("open", "N1", 35, null, null, null));

        IReadOnlyList<SoakFinding> findings = aggregator.Finish(60);

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal(20, finding.SimTimeFirst);
        Assert.Equal(60, finding.SimTimeLast);
        Assert.Equal(40, finding.DurationSeconds);
    }

    [Fact]
    public void HardOrProgressStarts_CountsHardFailureAndProgressOpens_NotAdvisory()
    {
        var aggregator = new FindingAggregator();
        Assert.Equal(0, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("hard", "S1", null, SoakTier.HardFailure, 20, "hard", null, null));
        Assert.Equal(1, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("progress", "S2", null, SoakTier.Progress, 20, "progress", null, null));
        Assert.Equal(2, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("advisory", "S3", null, SoakTier.Advisory, 20, "advisory", null, null));
        Assert.Equal(2, aggregator.HardOrProgressStarts);
    }

    [Fact]
    public void HardOrProgressStarts_CountsGraceHeldConditionWhenItStarts_NotWhileHeld()
    {
        var aggregator = new FindingAggregator();
        aggregator.Open(new SoakConditionOpen("progress", "A", null, SoakTier.Progress, 5, "held", null, null));
        Assert.Equal(0, aggregator.HardOrProgressStarts);
        aggregator.Update(new SoakConditionUpdate("progress", "A", 8, null, null, null));
        Assert.Equal(0, aggregator.HardOrProgressStarts);
        aggregator.Update(new SoakConditionUpdate("progress", "A", 12, null, null, null));
        Assert.Equal(1, aggregator.HardOrProgressStarts);
        aggregator.Update(new SoakConditionUpdate("progress", "A", 15, null, null, null));
        Assert.Equal(1, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("progress", "B", null, SoakTier.Progress, 5, "closed early", null, null));
        aggregator.Close("progress", "B", 8);
        Assert.Equal(1, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("progress", "D", null, SoakTier.Progress, 5, "closed late", null, null));
        aggregator.Close("progress", "D", 12);
        Assert.Equal(2, aggregator.HardOrProgressStarts);
        aggregator.Open(new SoakConditionOpen("advisory", "C", null, SoakTier.Advisory, 5, "advisory held", null, null));
        aggregator.Update(new SoakConditionUpdate("advisory", "C", 12, null, null, null));
        Assert.Equal(2, aggregator.HardOrProgressStarts);
    }

    [Fact]
    public void HardOrProgressStarts_CountsOnlyConditionsThatStart_NotCappedOrReopened()
    {
        var aggregator = new FindingAggregator();
        for (int i = 0; i < FindingAggregator.MaxFindingsPerAircraftSubject + 1; i++)
        {
            aggregator.Open(new SoakConditionOpen("stuck", $"S{i}", "N1", SoakTier.Progress, 20 + i, "m", null, null));
        }

        Assert.Equal(FindingAggregator.MaxFindingsPerAircraftSubject, aggregator.HardOrProgressStarts);
        Assert.Equal(1, aggregator.SuppressedByAircraft[("stuck", "N1")]);

        aggregator.Open(new SoakConditionOpen("stuck", "S0", "N1", SoakTier.Progress, 30, "again", null, null));
        Assert.Equal(FindingAggregator.MaxFindingsPerAircraftSubject, aggregator.HardOrProgressStarts);
    }

    [Fact]
    public void JsonLine_HasVersionOne_AndTheSpecFieldNames()
    {
        var aggregator = new FindingAggregator();
        aggregator.Open(new SoakConditionOpen("ai-rejection", "gnd|TAXIAUTO|parked", null, SoakTier.Progress, 20, "gnd: rejected", "ft", null));
        aggregator.Update(new SoakConditionUpdate("ai-rejection", "gnd|TAXIAUTO|parked", 25, 12.5, null, "N152SP"));
        aggregator.Close("ai-rejection", "gnd|TAXIAUTO|parked", 30);

        string line = aggregator.Finish(40).Single().ToJsonLine();

        using var document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal("000001", root.GetProperty("id").GetString());
        Assert.Equal("ai-rejection", root.GetProperty("detector").GetString());
        Assert.Equal("Progress", root.GetProperty("tier").GetString());
        Assert.Equal("Warning", root.GetProperty("severity").GetString());
        Assert.Equal("gnd|TAXIAUTO|parked", root.GetProperty("subject").GetString());
        Assert.Equal(20, root.GetProperty("simTimeFirst").GetDouble());
        Assert.Equal(30, root.GetProperty("simTimeLast").GetDouble());
        Assert.Equal(10, root.GetProperty("durationSeconds").GetDouble());
        Assert.Empty(root.GetProperty("aircraft").EnumerateArray());
        Assert.Equal("gnd: rejected", root.GetProperty("message").GetString());
        Assert.Equal(12.5, root.GetProperty("data").GetProperty("peak").GetDouble());
        Assert.Equal("ft", root.GetProperty("data").GetProperty("unit").GetString());
        Assert.False(root.GetProperty("data").TryGetProperty("stack", out _));
        Assert.Equal(["N152SP"], root.GetProperty("occurrences").EnumerateArray().Select(e => e.GetString()!));
    }

    [Fact]
    public void TwoRunsWithSameInputs_ProduceByteIdenticalJson() => Assert.Equal(RunJson(), RunJson());

    private static string RunJson()
    {
        var aggregator = new FindingAggregator();
        aggregator.Open(new SoakConditionOpen("b-detector", "N9", "N9", SoakTier.Progress, 20, "late", null, null));
        aggregator.Update(new SoakConditionUpdate("b-detector", "N9", 40, 3.25, "still late", null));
        aggregator.Close("b-detector", "N9", 55);
        aggregator.Open(new SoakConditionOpen("a-detector", "x|y", null, SoakTier.Advisory, 15, "advisory", null, null));
        aggregator.Close("a-detector", "x|y", 16);
        return string.Join('\n', aggregator.Finish(60).Select(f => f.ToJsonLine()));
    }
}
