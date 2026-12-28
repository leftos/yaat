using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>N2FL's real landing on OAK 28R, staged over an engine for the crossing gate's and the takeoff gate's tests.</summary>
internal static class LanderStaging
{
    private const string TwoAircraftOnFinalTemplate = """
        {
          "id": "ai-crossing",
          "name": "AI crossing at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            },
            {
              "id": "a2",
              "aircraftId": "N2FL",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": DISTANCE },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    /// <summary>
    /// Loads OAK with N2FL landing 28R and the crosser parked, tells N2FL to exit at <paramref name="exitTaxiway"/> when one is
    /// given, ticks N2FL to <see cref="LandingPhase"/>, and returns the J crossing site (entry bar as near, far-side bar across the
    /// runway as far) with its farther-downrange bar.
    /// </summary>
    internal static LanderStage StageLander(ArtccConfigRoot zoa, string? exitTaxiway)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CLAND").Success);
        if (exitTaxiway is not null)
        {
            CommandResult exit = engine.SendCommand("N2FL", $"EXIT {exitTaxiway}");
            Assert.True(exit.Success, $"EXIT {exitTaxiway} refused: {exit.Message}");
        }

        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser) ?? throw new InvalidOperationException("KOAK layout missing");
        CrossingSite site = new(layout, OakJCrossing.EntryBarOnJ(layout).Position, OakJCrossing.FarBarOnJ(layout).Position);
        AircraftState lander = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is LandingPhase, 240);
        TrueHeading heading = lander.Phases!.AssignedRunway!.TrueHeading;
        LatLon farther = FartherBar(site, heading);
        return new LanderStage(engine, crosser, lander, pavement, site, farther, heading);
    }

    /// <summary>The crossing bar projecting further downrange along <paramref name="heading"/>, as the gate chooses it.</summary>
    internal static LatLon FartherBar(CrossingSite site, TrueHeading heading) =>
        (GeoMath.AlongTrackDistanceNm(site.Far!.Value, site.Near!.Value, heading) >= 0.0) ? site.Far.Value : site.Near.Value;

    /// <summary>Puts the lander on the ground at <paramref name="position"/>, pointing along the landing heading.</summary>
    internal static void PutOnGroundAt(LanderStage stage, LatLon position)
    {
        AircraftState lander = stage.Lander;
        lander.Position = position;
        lander.Altitude = stage.Pavement.AirportElevationFt;
        lander.IsOnGround = true;
        lander.TrueHeading = stage.Heading;
        lander.TrueTrack = stage.Heading;
    }
}

/// <summary>A landing on 28R with an aircraft to cross it on J: the engine, both aircraft, the crossing site and its bar farther downrange.</summary>
internal sealed record LanderStage(
    SimulationEngine Engine,
    AircraftState Crosser,
    AircraftState Lander,
    RunwayInfo Pavement,
    CrossingSite Site,
    LatLon FartherBar,
    TrueHeading Heading
);
