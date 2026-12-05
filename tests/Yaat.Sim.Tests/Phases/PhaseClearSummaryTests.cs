using Xunit;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// <see cref="PhaseClearSummary"/> labels what a dispatcher-side phase clear cancelled.
/// A bare instrument final (<c>[FinalApproach, Landing]</c>, no VFR circuit) must read as
/// an "approach", not a "pattern" — the SWA4587 OAK ILS 30 warning said "pattern to RWY 30
/// cancelled by RFAS", which is doubly wrong (it's an approach, and RFAS shouldn't clear it).
/// A genuine VFR circuit (a real pattern leg ahead, or <c>TrafficDirection</c> set) still
/// reads as a "pattern".
/// </summary>
public class PhaseClearSummaryTests
{
    private static PhaseList InstrumentFinal() => new() { AssignedRunway = TestRunwayFactory.Make(designator: "30") };

    [Fact]
    public void InstrumentFinal_IsApproachNotPattern()
    {
        PhaseList phases = InstrumentFinal();
        phases.Add(new FinalApproachPhase());
        phases.Add(new LandingPhase());

        string? summary = PhaseClearSummary.Build(phases);

        Assert.Equal("approach to RWY 30", summary);
    }

    [Fact]
    public void PatternWithCircuitLeg_IsPattern()
    {
        PhaseList phases = InstrumentFinal();
        phases.Add(new DownwindPhase());
        phases.Add(new BasePhase());
        phases.Add(new FinalApproachPhase());
        phases.Add(new LandingPhase());

        string? summary = PhaseClearSummary.Build(phases);

        Assert.Equal("pattern to RWY 30", summary);
    }

    /// <summary>The published missed approach is not the approach (7110.65 §4-8-9.a; AIM 5-4-21.h): its fixes read as "missed approach".</summary>
    [Fact]
    public void MissedApproach_IsNamedMissedApproach()
    {
        PhaseList navigation = InstrumentFinal();
        navigation.Add(new ApproachNavigationPhase { Fixes = [], IsMissedApproach = true });

        Assert.Equal("missed approach", PhaseClearSummary.Build(navigation));

        PhaseList hold = InstrumentFinal();
        hold.Add(
            new HoldingPatternPhase
            {
                FixName = "REJOY",
                FixLat = 38.1,
                FixLon = -122.1,
                InboundCourse = 224,
                LegLength = 1.0,
                IsMinuteBased = true,
                Direction = TurnDirection.Right,
                IsMissedApproachHold = true,
            }
        );

        Assert.Equal("missed approach", PhaseClearSummary.Build(hold));
    }

    /// <summary>An instrument go-around with the published missed approach queued behind it reads as the "missed approach".</summary>
    [Fact]
    public void GoAround_OnTheMissed_IsNamedMissedApproach()
    {
        PhaseList phases = InstrumentFinal();
        phases.Add(new GoAroundPhase { ReenterPattern = false });
        phases.Add(new ApproachNavigationPhase { Fixes = [], IsMissedApproach = true });

        Assert.Equal("missed approach", PhaseClearSummary.Build(phases));
    }

    /// <summary>
    /// A go-around with no published missed approach queued behind it (a GA with a heading or altitude, off a visual, or an
    /// approach with no published missed) is not the missed approach: it reads as the "go-around".
    /// </summary>
    [Fact]
    public void GoAround_WithNoPublishedMissed_IsNamedGoAround()
    {
        PhaseList phases = InstrumentFinal();
        phases.Add(new GoAroundPhase { ReenterPattern = false });

        Assert.Equal("go-around", PhaseClearSummary.Build(phases));
    }

    /// <summary>A go-around that re-enters the pattern is not the missed approach: it reads as the "go-around".</summary>
    [Fact]
    public void GoAround_ReenteringThePattern_IsNamedGoAround()
    {
        PhaseList phases = InstrumentFinal();
        phases.Add(new GoAroundPhase { ReenterPattern = true });

        Assert.Equal("go-around", PhaseClearSummary.Build(phases));
    }

    [Fact]
    public void FinalWithTrafficDirection_IsPattern()
    {
        PhaseList phases = InstrumentFinal();
        phases.TrafficDirection = PatternDirection.Left;
        phases.Add(new FinalApproachPhase());
        phases.Add(new LandingPhase());

        string? summary = PhaseClearSummary.Build(phases);

        Assert.Equal("pattern to RWY 30", summary);
    }
}
