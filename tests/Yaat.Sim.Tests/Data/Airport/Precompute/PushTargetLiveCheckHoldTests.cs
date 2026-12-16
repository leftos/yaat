using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;
using static Yaat.Sim.Tests.Data.Airport.Precompute.PushTargetLiveCheckFixtures;

namespace Yaat.Sim.Tests.Data.Airport.Precompute;

/// <summary>
/// The live check and the simulation agree: a push off OAK gate 26 whose stored path swings into the B738 on gate 27 is
/// planned another way, so the check passes it and the simulation completes it.
/// </summary>
public class PushTargetLiveCheckHoldTests(ITestOutputHelper output)
{
    /// <summary>Gate 26's <c>PUSH TE</c> past the B738 on gate 27 (<see cref="Gate26PushGoesRoundTheB738OnGate27"/>).</summary>
    [Fact]
    public void Oak_Gate26_PushTe_B738OnGate27_CompletesAsTheLiveCheckSays() => Gate26PushGoesRoundTheB738OnGate27("TE");

    /// <summary>Gate 26's <c>PUSH TC</c> past the B738 on gate 27 (<see cref="Gate26PushGoesRoundTheB738OnGate27"/>).</summary>
    [Fact]
    public void Oak_Gate26_PushTc_B738OnGate27_CompletesAsTheLiveCheckSays() => Gate26PushGoesRoundTheB738OnGate27("TC");

    /// <summary>
    /// With B738s on gates 25, 26 and 27, the live check finds gate 26's group-III <c>PUSH <paramref name="taxilane"/></c>
    /// clear, as the simulation plans the push round the B738 on 27, and the simulation completes it.
    /// </summary>
    /// <param name="taxilane">The taxilane the push is onto, <c>TE</c> or <c>TC</c>.</param>
    private void Gate26PushGoesRoundTheB738OnGate27(string taxilane)
    {
        SimulationEngine? engine = Issue222PushbackParkedNeighborTests.BuildEngine(output);
        Assert.NotNull(engine);
        AirportGroundLayout layout = PushTargetPlannerTests.Oak();
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-oak-gate26-push-hold",
            ScenarioName = "OAK gate 26 push hold",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };
        AircraftState subject = Issue222PushbackParkedNeighborTests.SpawnParked(engine, layout, Subject, Narrowbody, "26");
        _ = Issue222PushbackParkedNeighborTests.SpawnParked(engine, layout, Gate25Neighbour, Narrowbody, "25");
        _ = Issue222PushbackParkedNeighborTests.SpawnParked(engine, layout, Gate27Neighbour, Narrowbody, "27");

        PushTargetLiveVerdict verdict = PushTargetLiveCheck.Check(
            Target(PushTargetPlannerFixtures.OakEntries.Value, "26", GroupOf(Narrowbody), taxilane),
            Request(
                layout,
                Parked(Subject, Narrowbody, StartOf(Stand(layout, "26")), "26"),
                AircraftFootprint.FromType(Narrowbody),
                [
                    Parked(Gate25Neighbour, Narrowbody, StartOf(Stand(layout, "25")), "25"),
                    Parked(Gate27Neighbour, Narrowbody, StartOf(Stand(layout, "27")), "27"),
                ]
            )
        );
        CommandResult push = engine.SendCommand(Subject, $"PUSH {taxilane}");
        Assert.True(push.Success, $"PUSH {taxilane} off gate 26 was refused: {push.Message}");
        for (int tick = 1; tick <= HoldSeconds; tick++)
        {
            engine.TickOneSecond();
        }

        output.WriteLine(
            $"{Subject} PUSH {taxilane}: live check {verdict}; after {HoldSeconds}s phase {subject.Phases?.CurrentPhase?.Name}, "
                + $"yielding to {subject.Ground.AutoYieldTarget ?? "-"}, speed {subject.GroundSpeed:F2} kt"
        );
        Assert.Equal(PushTargetLiveVerdict.Clear, verdict);
        Assert.IsType<HoldingAfterPushbackPhase>(subject.Phases?.CurrentPhase);
    }
}
