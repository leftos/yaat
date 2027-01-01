using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>The pilot names the runway it is about to enter (AIM 4-3-18.a.9), whatever the controller left unsaid.</summary>
public sealed partial class HoldAtRunwayBarTests
{
    /// <summary>A bare RES starts a crossing cleared before the HOLD; it never carries EXP, so the crossing is an ordinary one.</summary>
    [Fact]
    public void ABareResStartingTheCrossing_NamesTheRunwayAndEndsTheExpedite()
    {
        if (HeldAtTheBar(At.RouteEndedThere) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "WAIT 5 CROSS 1L EXP");
        Send(ground, "HOLD");
        Tick(ground, 8);
        CrossingRunwayPhase crossing = Assert.Single(aircraft.Phases!.Phases.OfType<CrossingRunwayPhase>());
        Assert.True(crossing.IsExpedited);

        AssertReadsBack(ground, "RES", "resume taxi, cross runway one left");
        Assert.False(crossing.IsExpedited);
        AssertCrosses(ground, aircraft);
    }

    [Theory]
    [InlineData("RES", "resume taxi, cross runway one left")]
    [InlineData("CROSS", "cross runway one left")]
    public void InTheCrossingAHoldStopped_TheRunwayIsNamed(string command, string spoken)
    {
        if (StoppedInTheCrossing(At.OnItsTaxi, onTheRunway: false) is not { } staged)
        {
            return;
        }

        AssertReadsBack(staged.Ground, command, spoken);
    }

    /// <summary>A bare CROSS with no taxi route ahead to read on from.</summary>
    [Theory]
    [InlineData(At.RouteEndedThere)]
    [InlineData(At.NoRoute)]
    public void ABareCrossWithNoRouteAhead_NamesTheRunway(At at)
    {
        if (HeldAtTheBar(at) is not { } staged)
        {
            return;
        }

        AssertReadsBack(staged.Ground, "CROSS", "cross runway one left");
    }

    /// <summary>Sends <paramref name="command"/> with 1L the end in use, so the one a pilot names that runway by.</summary>
    private void AssertReadsBack(SfoGround ground, string command, string spoken)
    {
        ground.Engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With("SFO", [new ActiveRunway("1L", ActiveRunwayUse.Both)]);
        CommandResult result = ground.Engine.SendCommand(Callsign, command);
        output.WriteLine($"{command} -> {result.Success} {result.Message}; readback {result.PilotReadback?.Speech.Tts}");
        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
        Assert.Equal(spoken, result.PilotReadback?.Speech.Tts);
    }
}
