using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The pusher the push rule's cases stage, and which lane the rule puts it in.</summary>
public partial class GroundRulesTests
{
    /// <summary>
    /// An aircraft that pushed off F8, taxied away and is pushed again on A is where it is, not in F8's alley: it does not hold
    /// the push of the jet now on F8.
    /// </summary>
    [Fact]
    public void PushOffStand_TowFromATaxiwayByAnEarlierPushOffTheStand_DoesNotHoldThePush()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(JetAt("F8").Replace("OAK", "SFO", StringComparison.Ordinal), _zoa, 7, [ground]);
        AircraftState aircraft = PushbackRequested(engine, AiTestFixture.Callsign, 15);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        GroundNode onAlpha = layout
            .GetNodesOnTaxiway("A")
            .OrderByDescending(n => GeoMath.DistanceNm(n.Position, StandPosition(layout, "F8")))
            .First();
        AircraftState pusher = Pusher(layout, "SFO", onAlpha.Position, pushedBackFrom: "F8");
        pusher.Ground.TowedFromStand = null;

        AiCommandRequest issued = FirstAnswer(engine, ground, [aircraft, pusher]);

        Assert.StartsWith("PUSH ", issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// A B738 under a tug push, not in the engine, at <paramref name="at"/> on <paramref name="airportId"/>'s ground: pushed
    /// off <paramref name="pushedBackFrom"/> (null for a tow from a non-stand origin), its push leg running 300 ft south.
    /// </summary>
    private static AircraftState Pusher(AirportGroundLayout layout, string airportId, LatLon at, string? pushedBackFrom)
    {
        LatLon legEnd = GeoMath.ProjectPoint(at, new TrueHeading(180), 300.0 / GeoMath.FeetPerNm);
        var pusher = new AircraftState
        {
            Callsign = "N8PSH",
            AircraftType = "B738",
            Position = at,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            AirportId = airportId,
            IndicatedAirspeed = 3,
            Phases = new PhaseList(),
        };
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.ToPoint(PushbackLegKind.Push, legEnd),
                PlannedEnd = legEnd,
                StartsAtStand = pushedBackFrom is not null,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty, layout));
        pusher.Ground.PushedBackFrom = pushedBackFrom;
        pusher.Ground.TowedFromStand = pushedBackFrom;
        pusher.Ground.PushbackTrueHeading = new TrueHeading(180);
        return pusher;
    }
}
