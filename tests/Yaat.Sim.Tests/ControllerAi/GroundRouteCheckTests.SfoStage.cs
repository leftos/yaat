using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The San Francisco stage of the route checks.</summary>
public partial class GroundRouteCheckTests
{
    private Stage NewSfoStage() => NewSfoStage(null);

    /// <summary>SFO Ground; a <paramref name="runwayInUse"/> is set for the session, with SFO as the primary airport it applies to.</summary>
    private Stage NewSfoStage(string? runwayInUse)
    {
        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground], runwayInUse, p => new ObserverBrain(p));
        if (runwayInUse is not null)
        {
            engine.Scenario!.PrimaryAirportId = "SFO";
        }

        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout missing");
        return new Stage(engine, layout, new RuleProbe(engine, ground), engine.Scenario!.ElapsedSeconds);
    }
}
