using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The Local hand-to-departure rule on a real departure off KOAK 30, evaluated through hand-built tick contexts: which
/// departures it transfers, once each, and which position it names, fallback by fallback.
/// </summary>
public class LocalRulesTests
{
    public const string Callsign = "SWA1234";

    /// <summary>An IFR B738 lined up on KOAK 30, filed on the NIMI6 radar-vectors SID.</summary>
    public const string RvSidDepartureOn30 = """
        {
          "id": "ai-rv-sid-departure",
          "name": "AI RV SID departure off OAK 30",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "30" },
              "flightplan": {
                "rules": "IFR", "departure": "KOAK", "destination": "KSMF", "cruiseAltitude": 17000, "cruiseSpeed": 420,
                "route": "NIMI6 OAK SAU", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public LocalRulesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>How far past the departure runway's end, along its course, the aircraft is.</summary>
    public static double PastEndNm(AircraftState aircraft)
    {
        RunwayInfo runway = aircraft.Phases?.DepartureRunway ?? aircraft.Phases!.AssignedRunway!;
        return GeoMath.AlongTrackDistanceNm(aircraft.Position, new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading);
    }

    [Fact]
    public void DueDeparture_IsTransferredToTheActiveAiApproach_OnceOnly()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1020);
        AiCommandRequest transfer = Assert.Single(harness.Sink.Issued);
        Assert.Equal("CT NCT_APP", transfer.Canonical);
        Assert.Equal("hand-to-departure", transfer.Intent.Rule);

        harness.Memos[Callsign].Complete(success: true, 1021);
        harness.RunUntil(departure, 1030, 1090);
        Assert.Single(harness.Sink.Issued);
    }

    [Fact]
    public void DepartureShortOfHalfAMilePastTheEnd_IsNotTransferred()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.05);
        Assert.True(PastEndNm(departure) < HandToDepartureRule.HandoffClearOfRunwayNm);
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1030);

        Assert.Empty(harness.Sink.Issued);
    }

    [Theory]
    [InlineData("vfr")]
    [InlineData("helicopter")]
    [InlineData("tuned-to-radar")]
    public void SkippedDeparture_IsNotTransferred(string skip)
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        switch (skip)
        {
            case "vfr":
                departure.FlightPlan.FlightRules = "VFR";
                break;
            case "helicopter":
                departure.AircraftType = "S76";
                Assert.Equal(AircraftCategory.Helicopter, AircraftCategorization.Categorize(departure.AircraftType));
                break;
            default:
                departure.TunedPosition = approach.Identity;
                break;
        }

        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [approach]);
        harness.RunUntil(departure, 1000, 1030);

        Assert.Empty(harness.Sink.Issued);
    }

    [Fact]
    public void ClosedTrafficDeparture_IsNotTransferred()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO MRT", 0.6);
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1030);

        Assert.Empty(harness.Sink.Issued);
    }

    [Fact]
    public void RadarTrackOwner_IsNamedBeforeEveryOtherSource()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        departure.Track.Owner = Identity("OAK_DEP");
        engine.Scenario!.AtcPositions.Add(AutoTrackPosition("SFO_DEP"));
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1020);

        Assert.Equal("CT OAK_DEP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void ScenarioAutoTrackPosition_IsNamedBeforeAnActiveAiApproach()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        engine.Scenario!.AtcPositions.Add(AutoTrackPosition("SFO_DEP"));
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1020);

        Assert.Equal("CT SFO_DEP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void StudentRadarPosition_IsNamedWithNoAiApproach()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Identity("OAK_DEP");
        scenario.StudentPositionType = "APP";
        // The AI Ground sent the pilot to the tower, so it is not yet on the student's frequency.
        departure.TunedPosition = TestAiPositions.OakTower(_zoa).Identity;
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), []);

        harness.RunUntil(departure, 1000, 1020);

        Assert.Equal("CT OAK_DEP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void StudentRadarPosition_IsNamedBeforeAnActiveAiApproach()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        MakeStudent(engine, "OAK_DEP");
        departure.TunedPosition = TestAiPositions.OakTower(_zoa).Identity;
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1020);

        Assert.Equal("CT OAK_DEP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void DepartureTurningBeforeTheRunwayEnd_IsTransferredHalfAMileClearOfTheRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.05);
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);
        harness.RunUntil(departure, 1000, 1000);
        Assert.Empty(harness.Sink.Issued);

        RunwayInfo runway = departure.Phases?.DepartureRunway ?? departure.Phases!.AssignedRunway!;
        var midpoint = new LatLon((runway.ThresholdLatitude + runway.EndLatitude) / 2, (runway.ThresholdLongitude + runway.EndLongitude) / 2);
        departure.Position = GeoMath.ProjectPoint(midpoint, new TrueHeading(runway.TrueHeading.Degrees - 90), 0.6);
        Assert.True(PastEndNm(departure) < HandToDepartureRule.HandoffClearOfRunwayNm);

        harness.RunUntil(departure, 1001, 1020);

        Assert.Equal("CT NCT_APP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void MilitaryFastJet_IsNotTransferredBelow2500FeetAboveTheRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        departure.AircraftType = "F16";
        Assert.NotNull(AircraftProfileDatabase.Get("F16")?.StaticRunUpSeconds);
        RunwayInfo runway = departure.Phases?.DepartureRunway ?? departure.Phases!.AssignedRunway!;
        Assert.True(departure.Altitude - runway.ElevationFt < HandToDepartureRule.MilitaryFastJetMinAglFt);
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1020);
        Assert.Empty(harness.Sink.Issued);

        departure.Altitude = runway.ElevationFt + HandToDepartureRule.MilitaryFastJetMinAglFt + 100;
        harness.RunUntil(departure, 1021, 1040);
        Assert.Equal("CT NCT_APP", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void PilotOnTheStudentsRadarFrequency_GetsNoTransfer_EvenAfterTheBrainResets()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        MakeStudent(engine, "OAK_DEP");
        Assert.Null(departure.TunedPosition);
        var harness = new BrainHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        harness.RunUntil(departure, 1000, 1030);
        harness.Brain.Reset();
        harness.RunUntil(departure, 1031, 1060);

        Assert.Empty(harness.Sink.Issued);
    }

    [Fact]
    public void RejectedTransfer_ClearsTheMark_AndTheBrainRetries()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        engine.Scenario!.AiAnomalies.Drain();
        var harness = new BrainHarness(engine, TestAiPositions.OakTower(_zoa), [TestAiPositions.NorCalApproach(_zoa)]);

        // The recording sink never reports an outcome, so the brain counts the first CT rejected at its effect deadline.
        harness.RunUntil(departure, 1000, 1120);

        Assert.True(harness.Sink.Issued.Count >= 2, $"{harness.Sink.Issued.Count} transfers");
        Assert.All(harness.Sink.Issued, request => Assert.Equal("CT NCT_APP", request.Canonical));
        Assert.Contains(engine.Scenario.AiAnomalies.Drain(), e => e.Kind == AiAnomalyKind.CommandRejected);
    }

    [Fact]
    public void BrainReset_ClearsTheMemosAndTheCatalogLookup()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        var harness = new BrainHarness(engine, TestAiPositions.OakTower(_zoa), []);
        harness.RunUntil(departure, 1000, 1020);
        Assert.Single(harness.Sink.Issued);
        Assert.NotEmpty(harness.Brain.Memos);

        harness.Brain.Reset();
        Assert.Empty(harness.Brain.Memos);
        // With the ARTCC config gone a remembered catalog answer would transfer the aircraft again; a cleared one finds nobody.
        engine.Scenario!.ArtccConfig = null;
        harness.RunUntil(departure, 1021, 1060);

        Assert.Single(harness.Sink.Issued);
    }

    [Fact]
    public void UnstaffedCatalogApproach_IsNamedWhenNothingElseIsFound()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        string expected = AiPositionResolver
            .Catalog(_zoa, "OAK", AiTestFixture.NoOverrides)
            .Where(p => (p.Role == ControlRole.Approach) && p.AirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, "OAK")))
            .Select(p => p.Callsign)
            .Where(DeparturePosition.IsRadar)
            .Order(StringComparer.Ordinal)
            .First();
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), []);

        harness.RunUntil(departure, 1000, 1020);

        Assert.Equal($"CT {expected}", Assert.Single(harness.Sink.Issued).Canonical);
    }

    [Fact]
    public void NoDeparturePositionFound_TransfersNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed("CTO", 0.6);
        engine.Scenario!.ArtccConfig = null;
        var harness = new RuleHarness(engine, TestAiPositions.OakTower(_zoa), []);

        harness.RunUntil(departure, 1000, 1030);

        Assert.Empty(harness.Sink.Issued);
    }

    /// <summary>The departure cleared with <paramref name="clearance"/> and flown with no AI until it is that far past the runway end.</summary>
    private (SimulationEngine Engine, AircraftState Departure) Departed(string clearance, double pastEndNm)
    {
        SimulationEngine engine = AiTestFixture.Load(RvSidDepartureOn30, _zoa!, 7, []);
        Assert.True(engine.SendCommand(Callsign, clearance).Success, clearance);
        AircraftState departure = AiTestFixture.TickUntil(engine, Callsign, ac => !ac.IsOnGround && (PastEndNm(ac) >= pastEndNm), 300);
        return (engine, departure);
    }

    private void MakeStudent(SimulationEngine engine, string callsign)
    {
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Identity(callsign);
        scenario.StudentPositionType = "APP";
    }

    private TrackOwner Identity(string callsign) =>
        _zoa!.ResolvePosition(_zoa!.FindPositionByCallsign(callsign, facilityHint: null)!.Id)
        ?? throw new InvalidOperationException($"{callsign} did not resolve");

    private ResolvedAtcPosition AutoTrackPosition(string callsign) =>
        new()
        {
            Source = new ScenarioAtc
            {
                Id = callsign,
                ArtccId = "ZOA",
                PositionId = _zoa!.FindPositionByCallsign(callsign, facilityHint: null)!.Id,
                AutoTrackAirportIds = ["OAK"],
            },
            Owner = Identity(callsign),
        };

    /// <summary>One Local brain ticked second by second over hand-built contexts.</summary>
    private sealed class BrainHarness(SimulationEngine engine, AiPositionConfig tower, IReadOnlyList<AiPositionConfig> others)
    {
        public LocalBrain Brain { get; } = new(tower);

        public RecordingAiCommandSink Sink { get; } = new();

        public void RunUntil(AircraftState aircraft, double from, double to)
        {
            IReadOnlyList<AiPositionConfig> staffed = [tower, .. others];
            for (double now = from; now <= to; now++)
            {
                Brain.Tick(AiTestFixture.Context(engine, [aircraft], staffed, now, [], Sink));
            }
        }
    }

    /// <summary>One Local position's rule state evaluated second by second over hand-built contexts.</summary>
    private sealed class RuleHarness(SimulationEngine engine, AiPositionConfig tower, IReadOnlyList<AiPositionConfig> others)
    {
        private readonly HandToDepartureRule _rule = new();
        private readonly AiPacing _pacing = new();

        public RecordingAiCommandSink Sink { get; } = new();

        public Dictionary<string, AiAircraftMemo> Memos { get; } = new(StringComparer.Ordinal);

        public void RunUntil(AircraftState aircraft, double from, double to)
        {
            IReadOnlyList<AiPositionConfig> staffed = [tower, .. others];
            for (double now = from; now <= to; now++)
            {
                AiTickContext context = AiTestFixture.Context(engine, [aircraft], staffed, now, [], Sink);
                _pacing.BeginTick();
                var scope = new AiRuleScope
                {
                    Tick = context,
                    Position = tower,
                    Jurisdiction = context.View.Jurisdiction(tower),
                    Memos = Memos,
                    Pacing = _pacing,
                };
                _rule.Evaluate(scope);
            }
        }
    }
}
