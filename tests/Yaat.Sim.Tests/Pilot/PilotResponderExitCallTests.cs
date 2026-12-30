using Xunit;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>The written, spoken and RPO terminal texts of the runway-exit unables.</summary>
public class PilotResponderExitCallTests
{
    private static AircraftState Arrival(string aircraftType) => new() { Callsign = "N294MG", AircraftType = aircraftType };

    private static PilotSpeechText Build(AircraftState aircraft, string call) =>
        call switch
        {
            "taxiway" => PilotResponder.BuildUnableToExit(aircraft, "W3"),
            "noExit" => PilotResponder.BuildUnableNoExitAhead(aircraft, "W3"),
            "runway" => PilotResponder.BuildUnableRunwayExit(aircraft, "08R"),
            "behind" => PilotResponder.BuildUnableRunwayExitBehind(aircraft, "01R"),
            "doesNotCross" => PilotResponder.BuildUnableRunwayExitDoesNotCross(aircraft, "10R", "08L"),
            "noRoom" => PilotResponder.BuildUnableRunwayExitNoRoom(aircraft, "01L", "09R"),
            "left" => PilotResponder.BuildUnableRunwayExitSide(aircraft, ExitSide.Left, "04"),
            "right" => PilotResponder.BuildUnableRunwayExitSide(aircraft, ExitSide.Right, "28R"),
            "backTaxi" => PilotResponder.BuildUnableToExitRequestBackTaxi(aircraft, "W3"),
            "stuck" => PilotResponder.BuildUnableToExitRequestBackTaxi(aircraft, null),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "no such exit call"),
        };

    [Theory]
    [InlineData("taxiway", "unable W3.", "unable whiskey three.")]
    [InlineData("noExit", "unable, no W3 ahead.", "unable, no whiskey three ahead.")]
    [InlineData("runway", "Unable runway 8R", "unable runway eight right.")]
    [InlineData("behind", "Unable, runway 1R behind", "unable, runway one right is behind us.")]
    [InlineData("doesNotCross", "Unable, runway 10R does not cross runway 8L", "unable, runway one zero right doesn't cross eight left.")]
    [InlineData("noRoom", "Unable runway 1L: no room short of 9R", "unable runway one left, not enough room short of nine right.")]
    [InlineData("left", "Unable left on runway 4", "unable left on runway four.")]
    [InlineData("right", "Unable right on runway 28R", "unable right on runway two eight right.")]
    [InlineData("backTaxi", "unable to exit, request back-taxi to W3.", "unable to exit, request back-taxi to W3.")]
    [InlineData("stuck", "unable to exit the runway.", "unable to exit the runway.")]
    public void ExitCall_SaysItsTexts(string call, string written, string spokenBody)
    {
        PilotSpeechText said = Build(Arrival("B738"), call);

        Assert.Equal(written, said.Terminal);
        Assert.Equal($"november two nine four mike golf, {spokenBody}", said.Tts);
        Assert.Equal(written, said.TerminalForRpo);
    }

    [Theory]
    [InlineData("B77W", "heavy")]
    [InlineData("A388", "super")]
    public void ExitCall_SaysTheWakeWordAfterTheSpokenCallsignOnly(string aircraftType, string wake)
    {
        PilotSpeechText said = Build(Arrival(aircraftType), "stuck");

        Assert.Equal("unable to exit the runway.", said.Terminal);
        Assert.Equal($"november two nine four mike golf {wake}, unable to exit the runway.", said.Tts);
    }
}
