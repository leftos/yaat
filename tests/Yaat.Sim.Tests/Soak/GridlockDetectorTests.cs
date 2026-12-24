using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

public class GridlockDetectorTests
{
    private static SoakTickContext Context(double elapsed, IReadOnlyList<AircraftState> snapshot) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = [.. snapshot],
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
        };

    private static IReadOnlyList<SoakFinding> Run(List<AircraftState> snapshot, int until, Action<int>? beforeTick = null)
    {
        var aggregator = new FindingAggregator();
        var detector = new GridlockDetector(aggregator);
        for (int t = 0; t <= until; t++)
        {
            beforeTick?.Invoke(t);
            detector.Observe(Context(t, snapshot));
        }

        detector.Finish(Context(until, snapshot));
        return aggregator.Finish(until);
    }

    /// <summary>A taxier stopped by the ground conflict detector (SpeedLimit 0) yielding to another, on the real KOAK layout.</summary>
    private static AircraftState Yielding(string callsign, string target, double offsetNm)
    {
        GroundNode bar = (RunwayBarFixture.RunwayBar("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R bar")).Bar;
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(bar.Position, new TrueHeading(90), offsetNm),
            IsOnGround = true,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KLAX",
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new TaxiingPhase());
        aircraft.Ground.SpeedLimit = 0;
        aircraft.Ground.AutoYieldTarget = target;
        return aircraft;
    }

    private static List<AircraftState> TwoCycleWithChain() =>
        [Yielding("AAL1", "UAL2", 0.10), Yielding("UAL2", "AAL1", 0.12), Yielding("SWA3", "AAL1", 0.14)];

    [Fact]
    public void TwoAircraftCycle121s_OpensOneFinding_WithTheChainMemberAsOccurrence()
    {
        SoakFinding finding = Assert.Single(Run(TwoCycleWithChain(), 121));

        Assert.Equal("gridlock", GridlockDetector.DetectorId);
        Assert.Equal(GridlockDetector.DetectorId, finding.DetectorId);
        Assert.Equal("AAL1+UAL2", finding.SubjectKey);
        Assert.Equal(SoakTier.Progress, finding.Tier);
        Assert.Equal("Warning", finding.Severity);
        Assert.Equal(121, finding.SimTimeFirst);
        Assert.Equal("gridlock: AAL1 -> UAL2 -> AAL1 at 0 kt for 121s", finding.Message);
        Assert.Empty(finding.Aircraft);
        Assert.Equal(["SWA3"], finding.Occurrences);
    }

    [Fact]
    public void TwoAircraftCycle119s_MakesNoFinding() => Assert.Empty(Run(TwoCycleWithChain(), 119));

    [Fact]
    public void OneMemberAboveZero_MakesNoFinding()
    {
        List<AircraftState> snapshot = TwoCycleWithChain();
        snapshot[1].Ground.SpeedLimit = 5;

        Assert.Empty(Run(snapshot, 300));
    }

    [Fact]
    public void ThreeMemberCycle_OpensOneFinding()
    {
        List<AircraftState> snapshot = [Yielding("AAL1", "SWA3", 0.10), Yielding("SWA3", "UAL2", 0.12), Yielding("UAL2", "AAL1", 0.14)];

        SoakFinding finding = Assert.Single(Run(snapshot, 121));

        Assert.Equal("AAL1+SWA3+UAL2", finding.SubjectKey);
        Assert.Equal(121, finding.SimTimeFirst);
        Assert.Equal("gridlock: AAL1 -> SWA3 -> UAL2 -> AAL1 at 0 kt for 121s", finding.Message);
        Assert.Empty(finding.Occurrences);
    }

    [Fact]
    public void SetBreaking_ClosesTheFinding()
    {
        List<AircraftState> snapshot = TwoCycleWithChain();
        IReadOnlyList<SoakFinding> findings = Run(
            snapshot,
            300,
            t =>
            {
                if (t == 200)
                {
                    snapshot[1].Ground.AutoYieldTarget = null;
                }
            }
        );

        SoakFinding finding = Assert.Single(findings);
        Assert.Equal(121, finding.SimTimeFirst);
        Assert.Equal(200, finding.SimTimeLast);
    }
}
