using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// <see cref="CompletionAccountingDetector"/>: an aircraft that leaves the world while its completion reason is still Active
/// (so the world keeps no completed record for it) is one instant HardFailure finding.
/// </summary>
public class CompletionAccountingDetectorTests
{
    private static SoakTickContext Context(double elapsed, IReadOnlyList<AircraftState> snapshot) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = snapshot,
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
        };

    private static AircraftState Aircraft(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = new LatLon(37.72, -122.22),
            FlightPlan = new AircraftFlightPlan(),
        };

    private static IReadOnlyList<SoakFinding> Vanish(AircraftState aircraft)
    {
        var aggregator = new FindingAggregator();
        var detector = new CompletionAccountingDetector(aggregator);
        detector.Observe(Context(1, [aircraft]));
        detector.Observe(Context(2, []));
        detector.Finish(Context(2, []));
        return aggregator.Finish(2);
    }

    private static SimulationEngine Engine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };

    [Fact]
    public void VanishWhileActive_OpensOneHardFailureFinding()
    {
        SoakFinding finding = Assert.Single(Vanish(Aircraft("N1")));

        Assert.Equal("completion-accounting", CompletionAccountingDetector.DetectorId);
        Assert.Equal(CompletionAccountingDetector.DetectorId, finding.DetectorId);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
        Assert.Equal("N1", finding.SubjectKey);
        Assert.Equal(["N1"], finding.Aircraft);
        Assert.Equal(2, finding.SimTimeFirst);
        Assert.Equal(2, finding.SimTimeLast);
        Assert.Equal("left the world with no completion record (no phase)", finding.Message);
    }

    [Fact]
    public void VanishWithACompletionReason_MakesNoFinding()
    {
        AircraftState aircraft = Aircraft("N1");
        aircraft.CompletionReason = CompletionReason.Landed;

        Assert.Empty(Vanish(aircraft));
    }

    [Fact]
    public void ShadowVanish_MakesNoFinding()
    {
        AircraftState aircraft = Aircraft("N1");
        aircraft.LiveTraffic = new AircraftLiveTraffic();

        Assert.True(aircraft.IsShadow);
        Assert.Empty(Vanish(aircraft));
    }

    [Fact]
    public void PhantomGhostVanish_MakesNoFinding()
    {
        AircraftState aircraft = Aircraft("N1");
        aircraft.Ghost.IsUnsupported = true;

        Assert.Empty(Vanish(aircraft));
    }

    [Fact]
    public void OverlayGhostVanish_OpensOneFinding()
    {
        AircraftState aircraft = Aircraft("N1");
        aircraft.Ghost.IsUnsupported = true;
        aircraft.Ghost.IsOverlay = true;

        SoakFinding finding = Assert.Single(Vanish(aircraft));

        Assert.Equal("N1", finding.SubjectKey);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
    }

    [Fact]
    public void OnhsDelThroughTheEngine_OpensOneFinding()
    {
        SimulationEngine engine = Engine();
        AircraftState aircraft = Aircraft("N1");
        aircraft.Ground.PendingAutoDelete = true;
        var phase = new RunwayExitPhase();
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        engine.World.AddAircraft(aircraft);
        var aggregator = new FindingAggregator();
        var detector = new CompletionAccountingDetector(aggregator);

        detector.Observe(Context(1, engine.World.GetSnapshot()));
        Assert.Same(aircraft, Assert.Single(engine.TickAutoDelete()));
        detector.Observe(Context(2, engine.World.GetSnapshot()));

        SoakFinding finding = Assert.Single(aggregator.Finish(2));
        Assert.Equal("N1", finding.SubjectKey);
        Assert.Equal(SoakTier.HardFailure, finding.Tier);
        Assert.Equal($"left the world with no completion record ({phase.Name})", finding.Message);
        Assert.Equal(CompletionReason.Active, aircraft.CompletionReason);
    }

    [Fact]
    public void SameCallsignReplacementOfAnActiveAircraft_OpensOneFinding()
    {
        SimulationEngine engine = Engine();
        engine.World.AddAircraft(Aircraft("N1"));
        var aggregator = new FindingAggregator();
        var detector = new CompletionAccountingDetector(aggregator);

        detector.Observe(Context(1, engine.World.GetSnapshot()));
        engine.World.AddAircraft(Aircraft("N1"));
        detector.Observe(Context(2, engine.World.GetSnapshot()));
        detector.Observe(Context(3, engine.World.GetSnapshot()));

        SoakFinding finding = Assert.Single(aggregator.Finish(3));
        Assert.Equal("N1", finding.SubjectKey);
        Assert.Equal(2, finding.SimTimeFirst);
    }

    [Fact]
    public void SameCallsignReplacementOfACompletedAircraft_MakesNoFinding()
    {
        SimulationEngine engine = Engine();
        AircraftState old = Aircraft("N1");
        old.CompletionReason = CompletionReason.HandedOff;
        engine.World.AddAircraft(old);
        var aggregator = new FindingAggregator();
        var detector = new CompletionAccountingDetector(aggregator);

        detector.Observe(Context(1, engine.World.GetSnapshot()));
        engine.World.AddAircraft(Aircraft("N1"));
        detector.Observe(Context(2, engine.World.GetSnapshot()));

        Assert.Empty(aggregator.Finish(2));
    }
}
