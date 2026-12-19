using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A preset dispatched at spawn is judged before the aircraft's first tick, so the aircraft's declination must already be the
/// session's (<see cref="SimScenarioState.MagneticModelDateUtc"/>): a preset <c>CTO ODP8</c> at NOW predicts the climb to the
/// JIGEB crossing with it, and a replay on another day judges it the same.
/// </summary>
public class PresetDeclinationTests
{
    public PresetDeclinationTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void PresetCtoOdp_AtSpawn_IsJudgedWithTheSessionDeclination()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        var sessionStart = new DateTime(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "s",
            ScenarioName = "s",
            RngSeed = 0,
            OriginalScenarioJson = "{}",
            ElapsedSeconds = 0,
            SessionStartUtc = sessionStart,
        };
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse("I S P 8 JIGEB.T487.ROSLN SR22");
        Assert.Null(parseError);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request!,
            primaryAirportId: "KNOW",
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        Assert.Null(ac.DeclinationCachePosition);

        engine.DispatchPresetCommands(
            new LoadedAircraft { State = ac, PresetCommands = [new PresetCommand { Command = "CTO ODP8", TimeOffset = 0 }] }
        );

        Assert.NotNull(ac.DeclinationCachePosition);
        Assert.Equal(MagneticDeclination.GetDeclination(ac.Position, sessionStart.Date), ac.Declination);
        Assert.Equal(ac.Declination, OdpRequest.From(ac).DeclinationDeg);
    }
}
