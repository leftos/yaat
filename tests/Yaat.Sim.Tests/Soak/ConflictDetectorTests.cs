using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// <see cref="SeparationDetector"/>: each STARS conflict-alert and ERAM conflict pair in the engine's sets is one Advisory
/// condition keyed by the conflict id, open while the pair stays in the set and closed at the last second it was seen.
/// </summary>
public class ConflictDetectorTests
{
    private static readonly LatLon A = new(37.80, -122.00);
    private static readonly LatLon B = new(37.81, -122.00);
    private static readonly LatLon Far = new(38.50, -122.00);

    public ConflictDetectorTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Aircraft(string callsign, LatLon position, string rules) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = position,
            Altitude = 4_500,
            IndicatedAirspeed = 250,
            TrueHeading = new TrueHeading(0),
            TrueTrack = new TrueHeading(0),
            Transponder = new AircraftTransponder
            {
                Code = 4521,
                AssignedCode = 4521,
                Mode = "C",
            },
            FlightPlan = new AircraftFlightPlan { HasFlightPlan = true, FlightRules = rules },
            Track = new AircraftTrack(),
        };

    private static SimulationEngine EngineWith(params AircraftState[] aircraft)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };
        foreach (AircraftState ac in aircraft)
        {
            engine.World.AddAircraft(ac);
        }

        return engine;
    }

    private static SoakTickContext Context(double elapsed, SimulationEngine engine) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = engine.World.GetSnapshot(),
            Anomalies = [],
            Conflicts = [.. engine.ConflictAlerts.Conflicts.Values],
            EramConflicts = [.. engine.EramConflicts.Conflicts.Values],
            LogRecords = [],
        };

    /// <summary>Ticks both conflict passes at 20 s and 21 s with the pair close, then at 22 s with B moved away.</summary>
    private static IReadOnlyList<SoakFinding> RunPair(AircraftState a, AircraftState b, Func<FindingAggregator, SeparationDetector> make)
    {
        SimulationEngine engine = EngineWith(a, b);
        var aggregator = new FindingAggregator();
        SeparationDetector detector = make(aggregator);
        for (int t = 20; t <= 22; t++)
        {
            if (t == 22)
            {
                b.Position = Far;
            }

            engine.TickConflictAlerts();
            engine.TickEramConflictAlerts();
            detector.Observe(Context(t, engine));
        }

        Assert.Empty(engine.ConflictAlerts.Conflicts);
        Assert.Empty(engine.EramConflicts.Conflicts);
        detector.Finish(Context(30, engine));
        return aggregator.Finish(30);
    }

    [Fact]
    public void ConflictAlertPair_OpensAnAdvisoryFindingKeyedById_AndClosesWhenItClears()
    {
        AircraftState a = Aircraft("AAL123", A, "IFR");
        AircraftState b = Aircraft("UAL456", B, "IFR");
        string id = ConflictAlertDetector.MakeConflictId("AAL123", "UAL456");

        SoakFinding finding = Assert.Single(RunPair(a, b, SeparationDetector.ConflictAlert));

        Assert.Equal("conflict-alert", SeparationDetector.ConflictAlertId);
        Assert.Equal(SeparationDetector.ConflictAlertId, finding.DetectorId);
        Assert.Equal(SoakTier.Advisory, finding.Tier);
        Assert.Equal(id, finding.SubjectKey);
        Assert.Empty(finding.Aircraft);
        Assert.Equal(20, finding.SimTimeFirst);
        Assert.Equal(21, finding.SimTimeLast);
        Assert.Equal("conflict alert: AAL123 / UAL456", finding.Message);
    }

    [Fact]
    public void EramConflictPair_OpensAnAdvisoryFindingKeyedById_AndClosesWhenItClears()
    {
        AircraftState a = Aircraft("AAL123", A, "IFR");
        a.Track.Owner = TrackOwner.CreateEram("AAL123", "ZOA", "44");
        AircraftState b = Aircraft("UAL456", B, "IFR");
        string id = EramConflictDetector.MakeConflictId("AAL123", "UAL456");

        SoakFinding finding = Assert.Single(RunPair(a, b, SeparationDetector.EramConflict));

        Assert.Equal("eram-conflict", SeparationDetector.EramConflictId);
        Assert.Equal(SeparationDetector.EramConflictId, finding.DetectorId);
        Assert.Equal(SoakTier.Advisory, finding.Tier);
        Assert.Equal(id, finding.SubjectKey);
        Assert.Empty(finding.Aircraft);
        Assert.Equal(20, finding.SimTimeFirst);
        Assert.Equal(21, finding.SimTimeLast);
        Assert.Equal("ERAM conflict: AAL123 / UAL456", finding.Message);
    }

    [Fact]
    public void VfrVfrPair_IsTagged()
    {
        AircraftState a = Aircraft("N123AB", A, "VFR");
        AircraftState b = Aircraft("N456CD", B, "VFR");

        SoakFinding finding = Assert.Single(RunPair(a, b, SeparationDetector.ConflictAlert));

        Assert.Equal("conflict alert: N123AB / N456CD (VFR-VFR)", finding.Message);
    }

    [Fact]
    public void MixedPair_IsNotTagged()
    {
        AircraftState a = Aircraft("N123AB", A, "VFR");
        AircraftState b = Aircraft("UAL456", B, "IFR");

        SoakFinding finding = Assert.Single(RunPair(a, b, SeparationDetector.ConflictAlert));

        Assert.Equal("conflict alert: N123AB / UAL456", finding.Message);
    }
}
