using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

public partial class CrossingCoordinationE2ETests
{
    [Fact]
    public void TwoDepartures_HeldAtEachOthersRunway_TheSecondWaitsUntilTheFirstsClaimEnds_ThenCrosses()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig[] staffed = [TestAiPositions.SfoGround(_zoa), TestAiPositions.TowerCab(_zoa, "SFO_TWR", ControlRole.Local, "SFO")];
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak.Replace("\"OAK\"", "\"SFO\"").Replace("SIG1", "B12"),
            _zoa,
            7,
            staffed,
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );
        AiControllerService brains = engine.ControllerAi!;
        engine.ControllerAi = null;
        AircraftState for28R = HeldWithItsTakeoffInItsPhases(engine, "N1RR", ("28L", "E"), "28R");
        AircraftState for28L = HeldWithItsTakeoffInItsPhases(engine, "N2LL", ("28R", "C"), "28L");
        engine.ControllerAi = brains;
        SimScenarioState scenario = engine.Scenario!;
        scenario.ActiveRunways = ActiveRunways.Empty.With(
            "SFO",
            [new ActiveRunway("28L", ActiveRunwayUse.Both), new ActiveRunway("28R", ActiveRunwayUse.Both)]
        );

        bool Claims(AircraftState aircraft, string runway)
        {
            AiTickContext tick = AiTestFixture.Context(
                engine,
                engine.World.GetSnapshot(),
                staffed,
                scenario.ElapsedSeconds,
                [],
                new RecordingAiCommandSink(),
                brains.Coordination
            );
            RunwayInfo pavement = RunwayCrossingGate.PavementFor(runway, RunwayOccupancy.AirportRunways("SFO"))!;
            return RunwayClaims.Of(tick, "SFO", pavement).Contains(aircraft.Callsign);
        }

        var claimed = new List<string>();
        for (int t = 0; (t < 1200) && (claimed.Count < 2); t++)
        {
            AiTestFixture.Tick(engine, 1);
            bool oneClaims = Claims(for28R, "28L/10R");
            bool otherClaims = Claims(for28L, "28R/10L");
            Assert.False(oneClaims && otherClaims, $"both claim the runway the other takes off from at {scenario.ElapsedSeconds:F0}s");
            foreach ((AircraftState aircraft, bool claims) in new[] { (for28R, oneClaims), (for28L, otherClaims) })
            {
                if (claims && !claimed.Contains(aircraft.Callsign))
                {
                    claimed.Add(aircraft.Callsign);
                }
            }
        }

        Assert.Equal(2, claimed.Count);
        AircraftState second = claimed[1] == for28R.Callsign ? for28R : for28L;
        string crossing = claimed[1] == for28R.Callsign ? "28L/10R" : "28R/10L";
        AiTestFixture.TickUntil(engine, second.Callsign, ac => ac.Phases?.CurrentPhase is CrossingRunwayPhase, 300);
        AiTestFixture.TickUntil(engine, second.Callsign, ac => !Claims(ac, crossing), 300);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoOpposingQueues_EachHeadedByADeparture_AllFourGetAcross_ClearOfTheDeparturesRolls(bool localStaffed)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa);
        AiPositionConfig[] staffed = localStaffed ? [ground, TestAiPositions.TowerCab(_zoa, "SFO_TWR", ControlRole.Local, "SFO")] : [ground];
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak.Replace("\"OAK\"", "\"SFO\"").Replace("SIG1", "B12"),
            _zoa,
            7,
            staffed,
            null,
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new GroundBrain(p)
        );
        AiControllerService brains = engine.ControllerAi!;
        engine.ControllerAi = null;
        AircraftState northbound = QueuedToCross(engine, "N8RR", ("28L", "E"), "28R", behindFt: 0);
        AircraftState southbound = QueuedToCross(engine, "N9LL", ("28R", "C"), "28L", behindFt: 0);
        foreach (AircraftState departure in new[] { northbound, southbound })
        {
            CommandResult takeoff = engine.SendCommand(departure.Callsign, "CTO");
            Assert.True(takeoff.Success, takeoff.Message);
        }

        AircraftState[] all =
        [
            northbound,
            southbound,
            QueuedToCross(engine, "N1NB", ("28L", "E"), "28R", behindFt: 200),
            QueuedToCross(engine, "N2SB", ("28R", "C"), "28L", behindFt: 200),
        ];
        AiTestFixture.Tick(engine, 60);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ActiveRunways = ActiveRunways.Empty.With(
            "SFO",
            [new ActiveRunway("28L", ActiveRunwayUse.Both), new ActiveRunway("28R", ActiveRunwayUse.Both)]
        );
        engine.ControllerAi = brains;
        bool Claims(AircraftState aircraft, string runway) =>
            RunwayClaims
                .Of(TickNow(engine), "SFO", RunwayCrossingGate.PavementFor(runway, RunwayOccupancy.AirportRunways("SFO"))!)
                .Contains(aircraft.Callsign);

        // The departures in front are kept from being approved until the aircraft behind them have their crossings.
        northbound.Ground.Hold = HoldDirective.HoldPosition;
        southbound.Ground.Hold = HoldDirective.HoldPosition;
        AiTestFixture.TickUntil(engine, all[2].Callsign, _ => Claims(all[2], "28L/10R") && Claims(all[3], "28R/10L"), 300);
        Assert.All([northbound, southbound], ac => Assert.IsType<HoldingShortPhase>(ac.Phases?.CurrentPhase));
        northbound.Ground.Hold = null;
        southbound.Ground.Hold = null;

        var started = new HashSet<string>();
        var across = new HashSet<string>();
        var rolled = new HashSet<string>();
        var log = new List<string>();
        engine.WarningEmitted += (_, warning) => log.Add($"{scenario.ElapsedSeconds:F0} {warning}");
        for (int t = 0; (t < 1200) && ((across.Count < all.Length) || (rolled.Count < 2)); t++)
        {
            AiTestFixture.Tick(engine, 1);
            foreach (AircraftState aircraft in all)
            {
                bool crossing = aircraft.Phases?.CurrentPhase is CrossingRunwayPhase;
                if (crossing)
                {
                    started.Add(aircraft.Callsign);
                }
                else if (started.Contains(aircraft.Callsign))
                {
                    across.Add(aircraft.Callsign);
                }

                if (aircraft.Phases?.CurrentPhase is TakeoffPhase)
                {
                    rolled.Add(aircraft.Callsign);
                }
            }

            AssertNobodyCrossesInFrontOfARoll(engine, all, log);
        }

        Assert.Equal([northbound.Callsign, southbound.Callsign], rolled.Order(StringComparer.Ordinal));
        Assert.True(across.Count == all.Length, $"across: {string.Join(", ", across)}; {PhasesOf(all)}\n{string.Join("\n", log)}");
    }

    private static void AssertNobodyCrossesInFrontOfARoll(SimulationEngine engine, AircraftState[] all, List<string> log)
    {
        string at = $"at {engine.Scenario!.ElapsedSeconds:F0}s ({PhasesOf(all)})\n{string.Join("\n", log)}";
        foreach (AircraftState rolling in all.Where(ac => ac.IsOnGround && (ac.Phases?.CurrentPhase is TakeoffPhase)))
        {
            RunwayInfo runway = rolling.Phases!.AssignedRunway!;
            IReadOnlyList<string> claims = RunwayClaims.Of(TickNow(engine), "SFO", runway);
            AircraftState? inFront = Array.Find(
                all,
                ac =>
                    (claims.Contains(ac.Callsign) || ((ac != rolling) && RunwayOccupancy.IsOnPavement(ac, runway)))
                    && (GeoMath.AlongTrackDistanceNm(ac.Position, rolling.Position, runway.TrueHeading) > 0)
            );
            Assert.True(inFront is null, $"{inFront?.Callsign} is in front of {rolling.Callsign} on {runway.Designator} {at}");
        }
    }

    private static string PhasesOf(AircraftState[] all) =>
        string.Join("; ", all.Select(ac => $"{ac.Callsign} {ac.Phases?.CurrentPhase?.Name} {ac.GroundSpeed:F0} kt"));

    private static AiTickContext TickNow(SimulationEngine engine) =>
        AiTestFixture.Context(
            engine,
            engine.World.GetSnapshot(),
            [],
            engine.Scenario!.ElapsedSeconds,
            [],
            new RecordingAiCommandSink(),
            engine.ControllerAi!.Coordination
        );

    /// <summary>
    /// A C172 taxiing to <paramref name="departure"/> from outside the parallels, <paramref name="behindFt"/> or more behind the bar
    /// where the taxiway first meets the crossed runway; it comes up to that bar or to the aircraft ahead of it there.
    /// </summary>
    private static AircraftState QueuedToCross(
        SimulationEngine engine,
        string callsign,
        (string Runway, string Taxiway) crossing,
        string departure,
        double behindFt
    )
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO")!;
        List<GroundNode> parallelBars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, departure, crossing.Taxiway);
        double FromTheParallelFt(GroundNode node) => parallelBars.Min(bar => GeoMath.DistanceNm(node.Position, bar.Position)) * GeoMath.FeetPerNm;
        GroundNode outerBar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, crossing.Runway, crossing.Taxiway).MaxBy(FromTheParallelFt)!;
        double FromTheBarFt(GroundNode node) => GeoMath.DistanceNm(node.Position, outerBar.Position) * GeoMath.FeetPerNm;
        GroundNode start = layout
            .Nodes.Values.Where(node =>
                node.Edges.Any(edge => edge.TaxiwayName == crossing.Taxiway)
                && (FromTheParallelFt(node) > FromTheParallelFt(outerBar))
                && (FromTheBarFt(node) > behindFt + 80)
            )
            .MinBy(FromTheBarFt)!;
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            callsign,
            "C172",
            (start, new TrueHeading(GeoMath.BearingTo(start.Position, outerBar.Position))),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = engine.SendCommand(callsign, $"TAXI {crossing.Taxiway} {departure}");
        Assert.True(taxi.Success, taxi.Message);
        Assert.Contains(
            aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints,
            bar => (bar.NodeId == outerBar.Id) && (bar.Reason == HoldShortReason.RunwayCrossing) && !bar.IsCleared
        );
        return aircraft;
    }
}
