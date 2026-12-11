using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.Asdex;

/// <summary>
/// YAAT-3698 on a bare engine at SFO: RWY OCCUPIED pairs a runway user only with an occupant ahead of it in its direction
/// of travel (or a runway user with the user ahead of it), for departures and arrivals alike; the recorded report is
/// replayed in <see cref="Yaat3698OccupantBehindRunwayUserTests"/>.
/// </summary>
public sealed class Yaat3698OccupantBehindRunwayUserEngineTests
{
    private const string Sfo = "SFO";
    private const string L28D01 = "01GVF4AGA8HX03NSN8QJS4WJS4";
    private const string TwoAtSfo = """
        {
          "id": "asdex-behind", "name": "ASDE-X occupant behind a runway user at SFO", "artccId": "ZOA", "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1", "aircraftId": "UAL1", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates", "coordinates": { "lat": 37.9, "lon": -122.6 }, "altitude": 5000, "heading": 280, "speed": 250
              },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            },
            {
              "id": "a2", "aircraftId": "UAL2", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates", "coordinates": { "lat": 37.95, "lon": -122.6 }, "altitude": 6000, "heading": 280, "speed": 250
              },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    /// <summary>
    /// The engine alone: a departure rolling at 130 kt 3,000 ft down 1L and an aircraft lining up 150 ft past the 1L
    /// threshold, behind it, raise nothing.
    /// </summary>
    [Fact]
    public void ADepartureRolling_WithAnAircraftLiningUpBehindIt_RaisesNoOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r1L = End("1L");
        WithPhase(Place(engine, "UAL1", r1L, 3000, speedKts: 130, headingOffsetDeg: 0), new TakeoffPhase());
        WithPhase(Place(engine, "UAL2", r1L, 150, speedKts: 10, headingOffsetDeg: -60), new LineUpPhase());

        Assert.DoesNotContain(AlertsAfterATick(engine), alert => alert.Kind == AsdexAlertKind.OccupiedRunway);
    }

    /// <summary>
    /// The engine alone: a lander rolling out at 120 kt 3,000 ft down 28R and an aircraft crossing 28R 1,000 ft behind it
    /// (past the threshold, at a crossing it has passed) raise nothing.
    /// </summary>
    [Fact]
    public void ALanderRollingOut_WithAnAircraftCrossingBehindIt_RaisesNoOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r28R = End("28R");
        WithPhase(Place(engine, "UAL1", r28R, 3000, speedKts: 120, headingOffsetDeg: 0), new LandingPhase());
        Place(engine, "UAL2", r28R, 1000, speedKts: 15, headingOffsetDeg: 90);

        Assert.DoesNotContain(AlertsAfterATick(engine), alert => alert.Kind == AsdexAlertKind.OccupiedRunway);
    }

    /// <summary>
    /// The guard on the fix: the same departure with the aircraft lining up 6,000 ft down 1L, ahead of it, raises
    /// RWY OCCUPIED, departure first (the measured vNAS case: UAL5290 with DAL345 ~6,800 ft ahead).
    /// </summary>
    [Fact]
    public void ADepartureRolling_WithAnAircraftOnTheRunwayAheadOfIt_RaisesOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r1L = End("1L");
        WithPhase(Place(engine, "UAL1", r1L, 3000, speedKts: 130, headingOffsetDeg: 0), new TakeoffPhase());
        WithPhase(Place(engine, "UAL2", r1L, 6000, speedKts: 10, headingOffsetDeg: -60), new LineUpPhase());

        AsdexSafetyAlert alert = Assert.Single(AlertsAfterATick(engine), a => a.Kind == AsdexAlertKind.OccupiedRunway);
        Assert.Equal(["UAL1", "UAL2"], alert.Callsigns);
    }

    /// <summary>
    /// An arrival on final over the 28R threshold, 60 ft up at 137 kt, with an aircraft lined up 3,000 ft down 28R, ahead of
    /// it, raises RWY OCCUPIED, the arrival first.
    /// </summary>
    [Fact]
    public void AnArrivalOverTheThreshold_WithAnAircraftOnTheRunwayAheadOfIt_RaisesOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r28R = End("28R");
        WithPhase(Airborne(Place(engine, "UAL1", r28R, 150, speedKts: 137, headingOffsetDeg: 0), heightFt: 60), new FinalApproachPhase());
        WithPhase(Place(engine, "UAL2", r28R, 3000, speedKts: 0, headingOffsetDeg: 0), new LineUpPhase());

        AsdexSafetyAlert alert = Assert.Single(AlertsAfterATick(engine), a => a.Kind == AsdexAlertKind.OccupiedRunway);
        Assert.Equal(["UAL1", "UAL2"], alert.Callsigns);
    }

    /// <summary>
    /// An arrival flying over an aircraft lined up 500 ft past the 28R threshold raises RWY OCCUPIED while the aircraft is
    /// ahead of it, and clears it once it has passed over it, still airborne and fast.
    /// </summary>
    [Fact]
    public void AnArrivalOverflyingAnAircraftLinedUpAtTheThreshold_ClearsOccupiedRunwayOncePast()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r28R = End("28R");
        AircraftState arrival = WithPhase(
            Airborne(Place(engine, "UAL1", r28R, 200, speedKts: 137, headingOffsetDeg: 0), heightFt: 50),
            new FinalApproachPhase()
        );
        WithPhase(Place(engine, "UAL2", r28R, 500, speedKts: 0, headingOffsetDeg: 0), new LineUpPhase());

        Assert.Single(AlertsAfterATick(engine), a => a.Kind == AsdexAlertKind.OccupiedRunway);

        Airborne(Place(engine, arrival.Callsign, r28R, 1500, speedKts: 135, headingOffsetDeg: 0), heightFt: 30);

        Assert.DoesNotContain(AlertsAfterATick(engine), alert => alert.Kind == AsdexAlertKind.OccupiedRunway);
    }

    /// <summary>
    /// Two runway users facing each other, a departure rolling toward the 28R threshold and an arrival crossing it head on,
    /// still raise OPP DIR DEPARTURE, the departure first: the opposite-direction path is unchanged.
    /// </summary>
    [Fact]
    public void TwoRunwayUsersHeadOn_StillRaiseOppDirDeparture()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r28R = End("28R");
        WithPhase(Airborne(Place(engine, "UAL1", r28R, 150, speedKts: 137, headingOffsetDeg: 0), heightFt: 60), new FinalApproachPhase());
        WithPhase(Place(engine, "UAL2", r28R, 8000, speedKts: 85, headingOffsetDeg: 180), new TakeoffPhase());

        AsdexSafetyAlert alert = Assert.Single(AlertsAfterATick(engine));
        Assert.Equal(AsdexAlertKind.OppDirDeparture, alert.Kind);
        Assert.Equal(["UAL2", "UAL1"], alert.Callsigns);
    }

    /// <summary>
    /// The reverse direction: a departure rolling on 19R, toward end 1 of navdata runway 1L/19R (direction -1), at 130 kt
    /// 3,000 ft down it with an aircraft lining up 150 ft past the 19R threshold, behind it, raises nothing.
    /// </summary>
    [Fact]
    public void ADepartureRollingTowardEnd1_WithAnAircraftLiningUpBehindIt_RaisesNoOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r19R = End("19R");
        Assert.Equal(-1, DirectionOf(r19R));
        WithPhase(Place(engine, "UAL1", r19R, 3000, speedKts: 130, headingOffsetDeg: 0), new TakeoffPhase());
        WithPhase(Place(engine, "UAL2", r19R, 150, speedKts: 10, headingOffsetDeg: -60), new LineUpPhase());

        Assert.DoesNotContain(AlertsAfterATick(engine), alert => alert.Kind == AsdexAlertKind.OccupiedRunway);
    }

    /// <summary>
    /// The reverse direction: the same 19R departure (direction -1) with the aircraft lining up 6,000 ft down 19R, ahead of
    /// it, raises RWY OCCUPIED, departure first.
    /// </summary>
    [Fact]
    public void ADepartureRollingTowardEnd1_WithAnAircraftOnTheRunwayAheadOfIt_RaisesOccupiedRunway()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r19R = End("19R");
        Assert.Equal(-1, DirectionOf(r19R));
        WithPhase(Place(engine, "UAL1", r19R, 3000, speedKts: 130, headingOffsetDeg: 0), new TakeoffPhase());
        WithPhase(Place(engine, "UAL2", r19R, 6000, speedKts: 10, headingOffsetDeg: -60), new LineUpPhase());

        AsdexSafetyAlert alert = Assert.Single(AlertsAfterATick(engine), a => a.Kind == AsdexAlertKind.OccupiedRunway);
        Assert.Equal(["UAL1", "UAL2"], alert.Callsigns);
    }

    /// <summary>
    /// Two runway users rolling in opposite directions that have already passed each other, a departure 6,000 ft down 1L
    /// and a lander rolling out toward the 1L threshold 3,000 ft down it, never remembered as an OPP DIR pair, raise
    /// nothing: each is behind the other.
    /// </summary>
    [Fact]
    public void TwoRunwayUsersRollingApartAfterPassing_RaiseNothing()
    {
        SimulationEngine engine = Engine();
        RunwayInfo r1L = End("1L");
        WithPhase(Place(engine, "UAL1", r1L, 6000, speedKts: 100, headingOffsetDeg: 0), new TakeoffPhase());
        WithPhase(Place(engine, "UAL2", r1L, 3000, speedKts: 80, headingOffsetDeg: 180), new LandingPhase());

        Assert.Empty(AlertsAfterATick(engine));
    }

    /// <summary>SFO on the named configuration L28D01, every runway open.</summary>
    private static SimulationEngine Engine()
    {
        TestVnasData.EnsureInitialized();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(TwoAtSfo, 7, MagneticDeclination.EvaluationDateUtc, scenario => scenario.ArtccConfig = ZoaArtccConfig.Full);
        AsdexSafetyLogicConfig config = engine.Scenario!.AsdexSafetyLogicConfigs[Sfo];
        engine.Scenario.AsdexSafetyLogicConfigs = engine.Scenario.AsdexSafetyLogicConfigs.SetItem(
            Sfo,
            config with
            {
                RunwayConfigurationId = L28D01,
            }
        );
        return engine;
    }

    private static RunwayInfo End(string end) =>
        NavigationDatabase.Instance.GetRunway(Sfo, end)
        ?? NavigationDatabase.Instance.GetRunway("K" + Sfo, end)
        ?? throw new InvalidOperationException($"{Sfo} {end} is not in navdata");

    /// <summary>
    /// Puts <paramref name="callsign"/> on the ground on <paramref name="end"/>'s centreline <paramref name="alongFt"/> past
    /// its threshold, heading and tracking <paramref name="headingOffsetDeg"/> off the runway heading.
    /// </summary>
    private static AircraftState Place(
        SimulationEngine engine,
        string callsign,
        RunwayInfo end,
        double alongFt,
        double speedKts,
        double headingOffsetDeg
    )
    {
        AircraftState ac = engine.World.FindAircraft(callsign)!;
        var threshold = new LatLon(end.ThresholdLatitude, end.ThresholdLongitude);
        ac.Position = GeoMath.ProjectPoint(threshold, end.TrueHeading, alongFt / GeoMath.FeetPerNm);
        ac.TrueHeading = new TrueHeading(end.TrueHeading.Degrees + headingOffsetDeg);
        ac.TrueTrack = new TrueHeading(end.TrueHeading.Degrees + headingOffsetDeg);
        ac.IsOnGround = true;
        ac.Altitude = (end.Elevation1Ft + end.Elevation2Ft) / 2;
        ac.IndicatedAirspeed = speedKts;
        return ac;
    }

    /// <summary>Lifts <paramref name="aircraft"/> off the ground to <paramref name="heightFt"/> above where it stands.</summary>
    private static AircraftState Airborne(AircraftState aircraft, double heightFt)
    {
        aircraft.IsOnGround = false;
        aircraft.Altitude += heightFt;
        return aircraft;
    }

    /// <summary>
    /// The direction along its navdata runway's axis that travel from <paramref name="end"/>'s threshold takes: +1 toward
    /// end 2, -1 toward end 1.
    /// </summary>
    private static int DirectionOf(RunwayInfo end) =>
        (GeoMath.AbsBearingDifference(end.TrueHeading.Degrees, new AsdexRunwayAxis(end).BearingDeg) <= 90) ? 1 : -1;

    private static AircraftState WithPhase(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        return aircraft;
    }

    private static IReadOnlyCollection<AsdexSafetyAlert> AlertsAfterATick(SimulationEngine engine)
    {
        engine.TickAsdexAlerts(new SpineCapturingHost(engine));
        return [.. engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts).Values];
    }
}
