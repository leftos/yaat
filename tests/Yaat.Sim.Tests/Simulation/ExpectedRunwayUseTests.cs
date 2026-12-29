using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;
using TakeoffGate = Yaat.Sim.ControllerAi.Gates.TakeoffGate;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The runway use of a go-around or low approach that ended short of the landing threshold: made when the aircraft crosses the threshold,
/// gone when it turns away or never gets there.
/// </summary>
[Collection("NavDbMutator")]
public class ExpectedRunwayUseTests
{
    private const string ArrivalCallsign = "UAL1";

    public ExpectedRunwayUseTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("GA", 90, false)]
    [InlineData("GA", 90, true)]
    [InlineData("GA", -90, false)]
    [InlineData("LA", 90, false)]
    [InlineData("LA", 90, true)]
    public void HeavyTurnedAwayShortOfTheThreshold_BreaksItsUseOffAndLeavesNoWake(string operation, double turnDeg, bool restored)
    {
        SimulationEngine engine = Load("B744", "28R", 1.5);
        RunwayInfo runway = Runway("28R");
        BreakOff(engine, operation);
        Send(engine, Heading(engine, runway, turnDeg));
        Assert.NotNull(Arrival(engine).LastRunwayUse);
        if (restored)
        {
            Restore(engine);
        }

        AircraftState turned = AiTestFixture.TickUntil(
            engine,
            ArrivalCallsign,
            arrival => arrival.TrueTrack.AbsAngleTo(runway.TrueHeading) > 85,
            120
        );
        Assert.True(PastThresholdFt(turned, runway) < 0, $"{PastThresholdFt(turned, runway):F0} ft past the threshold once turned");
        AiTestFixture.Tick(engine, 15);

        if (restored)
        {
            Restore(engine);
        }

        Assert.True(Arrival(engine).LastRunwayUse?.IsBrokenOff);
        Assert.DoesNotContain(Takeoff(engine, runway).Blocks, block => block.AircraftId == ArrivalCallsign);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlownOnOverTheThreshold_IsMadeTheSecondItCrosses(bool restored)
    {
        SimulationEngine engine = Load("C172", "10L", 2.5);
        RunwayInfo runway = Runway("10L");
        BreakOff(engine, "GA");
        Send(engine, "FH 099, CM 3000, SPD 62");
        double predicted = Assert.NotNull(Arrival(engine).LastRunwayUse?.AirborneAtSeconds);
        if (restored)
        {
            Restore(engine);
        }

        AiTestFixture.TickUntil(engine, ArrivalCallsign, arrival => PastThresholdFt(arrival, runway) >= 0, 400);
        double crossedAt = engine.Scenario!.ElapsedSeconds;
        AiTestFixture.Tick(engine, 5);

        Assert.True(crossedAt - predicted > 2, $"crossed at {crossedAt:F0} s, predicted {predicted:F1} s");
        Assert.InRange(Assert.NotNull(Arrival(engine).LastRunwayUse?.AirborneAtSeconds), crossedAt - 1, crossedAt + 1);
    }

    [Fact]
    public void HoldingItsPlaceShortOfTheThreshold_LosesItsUseFourMinutesAfterThePredictedSecond()
    {
        SimulationEngine engine = Load("H60", "10L", 1.5);
        BreakOff(engine, "GA");
        Send(engine, "HPP");
        double predicted = Assert.NotNull(Arrival(engine).LastRunwayUse?.AirborneAtSeconds);

        AiTestFixture.TickUntil(engine, ArrivalCallsign, _ => engine.Scenario!.ElapsedSeconds >= predicted + 238, 600);
        Assert.NotNull(Arrival(engine).LastRunwayUse?.ToCome);
        Assert.Contains(Takeoff(engine, Runway("28R")).Blocks, block => block.Kind == GateBlockKind.OppositeDirection);
        AiTestFixture.Tick(engine, 4);

        Assert.Equal(0, Arrival(engine).GroundSpeed, 1.0);
        Assert.True(PastThresholdFt(Arrival(engine), Runway("10L")) < 0);
        Assert.Null(Arrival(engine).LastRunwayUse);
    }

    [Fact]
    public void TurnedTowardACloseParallel_KeepsItsUseUntilItHasCrossedThatCentreline()
    {
        SimulationEngine engine = Load("C172", "10R", 1.5);
        RunwayInfo inUse = Runway("28R");
        RunwayInfo landing = Runway("10R");
        BreakOff(engine, "GA");
        Send(engine, Heading(engine, landing, -40));
        AiTestFixture.TickUntil(engine, ArrivalCallsign, arrival => GateTraffic.HasTurnedAway(arrival, landing), 60);
        double side = Math.Sign(AcrossNm(engine, inUse));

        int held = 0;
        for (; (held < 120) && (Math.Sign(AcrossNm(engine, inUse)) == side); held++)
        {
            Assert.True(PastThresholdFt(Arrival(engine), landing) < 0, "it reached the threshold before the parallel's centreline");
            Assert.True(Arrival(engine).LastRunwayUse?.IsToCome);
            Assert.Contains(Takeoff(engine, inUse).Blocks, block => block.Kind == GateBlockKind.OppositeDirection);
            AiTestFixture.Tick(engine, 1);
        }

        Assert.InRange(held, 3, 119);
        AiTestFixture.Tick(engine, 1);
        Assert.True(Arrival(engine).LastRunwayUse?.IsBrokenOff);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.7)]
    public void TurnedAwayAcrossACrossingRunway_KeepsThatRunwayClosedUntilItIsAcross(double distanceNm)
    {
        SimulationEngine engine = LoadAt("SFO", "B738", "28R", distanceNm);
        RunwayInfo departing = RunwayAt("SFO", "01R");
        RunwayInfo landing = RunwayAt("SFO", "28R");
        BreakOff(engine, "GA");
        Send(engine, Heading(engine, landing, 35));
        double side = Math.Sign(AcrossNm(engine, departing));

        int held = 0;
        bool turned = false;
        for (; (held < 120) && (Math.Sign(AcrossNm(engine, departing)) == side); held++)
        {
            turned |= GateTraffic.HasTurnedAway(Arrival(engine), landing);
            Assert.True(
                Takeoff(engine, departing).Blocks.Any(block => block.Kind == GateBlockKind.IntersectingRunway),
                $"second {held}: open with the arrival {Math.Abs(AcrossNm(engine, departing)):F2} nm short of the path, turned {turned}"
            );
            AiTestFixture.Tick(engine, 1);
        }

        Assert.True(turned);
        Assert.InRange(held, 10, 119);
    }

    [Theory]
    [InlineData("28L")]
    [InlineData("28R")]
    public void ClearedToLandAgainWithoutATurn_LeavesNoUseAndNoWake(string departing)
    {
        SimulationEngine engine = Load("B744", "28R", 8);
        RunwayInfo landing = Runway("28R");
        BreakOff(engine, "GA");
        Send(engine, Heading(engine, landing, 0));
        Send(engine, "EF 28R");
        Send(engine, "CLAND 28R");
        AiTestFixture.Tick(engine, 1);

        int second = 0;
        for (; (second < 600) && !Arrival(engine).IsOnGround; second++)
        {
            Assert.DoesNotContain(Takeoff(engine, Runway(departing)).Blocks, block => block.Kind == GateBlockKind.Wake);
            Assert.True(Arrival(engine).LastRunwayUse is null, $"second {second}: {Arrival(engine).LastRunwayUse}");
            AiTestFixture.Tick(engine, 1);
        }

        Assert.InRange(second, 60, 599);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WarpedAway_HasNoUse(bool vectoredFirst)
    {
        SimulationEngine engine = Load("B744", "28R", 1.5);
        BreakOff(engine, "GA");
        if (vectoredFirst)
        {
            Send(engine, Heading(engine, Runway("28R"), 0));
            Assert.NotNull(Arrival(engine).LastRunwayUse?.ToCome);
        }

        Send(engine, "WARP OAK290004 100 030 170");
        AiTestFixture.Tick(engine, 2);

        Assert.True(PastThresholdFt(Arrival(engine), Runway("28R")) > 0);
        Assert.Null(Arrival(engine).LastRunwayUse);
    }

    [Fact]
    public void BrokenOffOneRunwayAndClimbingLowOverAnother_KeepsTheGateOfTheRunwayItCrossesClosed()
    {
        SimulationEngine engine = LoadAt("SFO", "B738", "28L", 1.5);
        RunwayInfo departing = RunwayAt("SFO", "28R");
        RunwayInfo flownOver = RunwayAt("SFO", "01R");
        BreakOffForGood(engine, RunwayAt("SFO", "28L"));
        Place(Arrival(engine), flownOver, CrossingFt(flownOver, departing) - 1500, 250);

        Assert.Contains(
            Takeoff(engine, departing).Blocks,
            block => block is { Kind: GateBlockKind.IntersectingRunway, AircraftId: ArrivalCallsign, Rule: "3-9-8.b.1" }
        );
    }

    [Fact]
    public void BrokenOffAndPastTheCrossingPath_DoesNotHoldTheGateUntilThePredictedSecond()
    {
        SimulationEngine engine = LoadAt("SFO", "B738", "28R", 1.5);
        RunwayInfo departing = RunwayAt("SFO", "01R");
        RunwayInfo landing = RunwayAt("SFO", "28R");
        BreakOffForGood(engine, landing);
        AircraftState arrival = Arrival(engine);
        Place(arrival, landing, CrossingFt(landing, departing) + 4000, 2000);
        arrival.LastRunwayUse = arrival.LastRunwayUse! with { AirborneAtSeconds = engine.Scenario!.ElapsedSeconds + 60 };

        Assert.Empty(Takeoff(engine, departing).Blocks);
    }

    /// <summary>Goes around from the final of <paramref name="landing"/> and turns right across it until the use is broken off.</summary>
    private static void BreakOffForGood(SimulationEngine engine, RunwayInfo landing)
    {
        BreakOff(engine, "GA");
        Send(engine, Heading(engine, landing, 90));
        AiTestFixture.TickUntil(engine, ArrivalCallsign, arrival => arrival.LastRunwayUse is { IsBrokenOff: true }, 120);
    }

    /// <summary>Puts <paramref name="aircraft"/> in a climb straight along <paramref name="runway"/>.</summary>
    private static void Place(AircraftState aircraft, RunwayInfo runway, double alongFt, double aglFt)
    {
        aircraft.Position = GateTraffic.PointAlong(runway, alongFt);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.Altitude = runway.ElevationFt + aglFt;
        aircraft.VerticalSpeed = 1500;
    }

    /// <summary>Feet down <paramref name="runway"/> to where <paramref name="other"/> crosses it.</summary>
    private static double CrossingFt(RunwayInfo runway, RunwayInfo other)
    {
        (LatLon Point, double T, double U)? crossing = GeoMath.SegmentsIntersect(
            GateTraffic.PointAlong(runway, 0),
            GateTraffic.PointAlong(runway, runway.PavementLengthFt),
            GateTraffic.PointAlong(other, 0),
            GateTraffic.PointAlong(other, other.PavementLengthFt)
        );
        return GateTraffic.AlongFt(Assert.NotNull(crossing).Point, runway);
    }

    private static double AcrossNm(SimulationEngine engine, RunwayInfo runway) =>
        GeoMath.SignedCrossTrackDistanceNm(Arrival(engine).Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading);

    /// <summary>
    /// Starts the go-around or low approach that a vector then ends short of the threshold. The low approach is put on the phase list, since
    /// a cleared one takes over from the final approach only at the threshold.
    /// </summary>
    private static void BreakOff(SimulationEngine engine, string operation)
    {
        if (operation == "LA")
        {
            AircraftState arrival = Arrival(engine);
            var phases = new PhaseList { AssignedRunway = arrival.Phases!.AssignedRunway };
            phases.Add(new LowApproachPhase());
            arrival.Phases = phases;
        }
        else
        {
            Send(engine, operation);
        }

        AiTestFixture.Tick(engine, 1);
    }

    private static void Restore(SimulationEngine engine)
    {
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);
    }

    private static double PastThresholdFt(AircraftState aircraft, RunwayInfo runway)
    {
        LatLon threshold = LandingThreshold.Resolve(runway, new TestAirportGroundData().GetLayout("OAK"));
        return GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    private static string Heading(SimulationEngine engine, RunwayInfo runway, double turnDeg)
    {
        double magnetic = new TrueHeading(runway.TrueHeading.Degrees + turnDeg).ToMagnetic(Arrival(engine).Declination).Degrees;
        return string.Create(CultureInfo.InvariantCulture, $"FH {(int)Math.Round(magnetic):000}");
    }

    private static AircraftState Arrival(SimulationEngine engine) =>
        engine.FindAircraft(ArrivalCallsign) ?? throw new InvalidOperationException($"{ArrivalCallsign} left the world");

    private static void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(ArrivalCallsign, command);
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    private static RunwayInfo Runway(string designator) => RunwayAt("OAK", designator);

    private static RunwayInfo RunwayAt(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    private static SimulationEngine Load(string type, string runway, double distanceNm) => LoadAt("OAK", type, runway, distanceNm);

    private static SimulationEngine LoadAt(string airport, string type, string runway, double distanceNm)
    {
        string json = $$"""
            {
              "id": "expected-runway-use", "name": "Expected runway use", "artccId": "ZOA", "primaryAirportId": "{{airport}}",
              "aircraft": [
                {
                  "id": "{{ArrivalCallsign}}", "aircraftId": "{{ArrivalCallsign}}", "aircraftType": "{{type}}", "transponderMode": "C",
                  "airportId": "{{airport}}",
                  "startingConditions": {
                    "type": "OnFinal", "runway": "{{runway}}", "distanceFromRunway": {{distanceNm.ToString(CultureInfo.InvariantCulture)}}
                  },
                  "flightplan": {
                    "rules": "VFR", "departure": "K{{airport}}", "destination": "K{{airport}}", "cruiseAltitude": 5000, "cruiseSpeed": 110,
                    "route": "", "remarks": "", "aircraftType": "{{type}}"
                  },
                  "presetCommands": []
                }
              ]
            }
            """;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(json, 7, MagneticDeclination.EvaluationDateUtc);
        AiTestFixture.Tick(engine, 1);
        return engine;
    }

    /// <summary>The takeoff gate for a C172 at the bar of <paramref name="runway"/>, with the arrival the only traffic.</summary>
    private static GateResult Takeoff(SimulationEngine engine, RunwayInfo runway)
    {
        var right = new TrueHeading(runway.TrueHeading.Degrees + 90);
        var bar = new HoldShortPoint
        {
            NodeId = 0,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = runway.Designator,
        };
        var hold = new HoldingShortPhase(bar, HoldShortArrival.HeldShort) { Status = PhaseStatus.Active };
        var phases = new PhaseList { AssignedRunway = runway };
        phases.Add(hold);
        var departure = new AircraftState
        {
            Callsign = "N172SP",
            AircraftType = "C172",
            AirportId = runway.AirportId,
            Position = GeoMath.ProjectPoint(GateTraffic.PointAlong(runway, 0), right, 600 / GeoMath.FeetPerNm),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
            Phases = phases,
        };
        var inputs = new GateInputs
        {
            Runway = runway,
            Layout = new TestAirportGroundData().GetLayout(runway.AirportId),
            Aircraft = [Arrival(engine), departure],
            AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
            NowSeconds = engine.Scenario!.ElapsedSeconds,
            LagSeconds = 5,
            Wind = null,
        };
        return TakeoffGate.Evaluate(departure, inputs);
    }
}
