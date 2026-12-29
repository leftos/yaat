using Xunit;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Every text of the follow and spacing calls: the written line, the spoken one, and the RPO terminal's, which names the lead.
/// </summary>
public class PilotResponderFollowCallTests
{
    private const string Lead = "N10194";

    private static AircraftState Follower(string aircraftType) => new() { Callsign = "N294MG", AircraftType = aircraftType };

    private static PilotSpeechText Build(AircraftState aircraft, string call) =>
        call switch
        {
            "separation" => PilotResponder.BuildUnableToMaintainSeparation(aircraft, Lead),
            "lost" => PilotResponder.BuildLostTrafficHolding(aircraft, Lead),
            "upwind" or "crosswind" or "downwind" => PilotResponder.BuildFollowExtendingUnableToTurn(aircraft, Lead, call),
            "unableToFollow" => PilotResponder.BuildUnableToFollowExtendingDownwind(aircraft, Lead),
            "sTurns" => PilotResponder.BuildSTurnsForSpacing(aircraft, Lead),
            "fallingIn" => PilotResponder.BuildFallingInBehind(aircraft, Lead),
            "extending" => PilotResponder.BuildExtendingDownwindForSpacing(aircraft, Lead),
            "turning" => PilotResponder.BuildTurningDownwindForSpacing(aircraft, Lead),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "no such follow call"),
        };

    [Theory]
    [InlineData(
        "separation",
        "unable to maintain separation, breaking off the follow.",
        "unable to maintain separation, breaking off the follow.",
        "unable to maintain separation from N10194, breaking off the follow."
    )]
    [InlineData(
        "lost",
        "Lost sight of traffic, holding position, request taxi instructions",
        "lost the traffic, holding, request taxi.",
        "Lost sight of N10194, holding position, request taxi instructions"
    )]
    [InlineData(
        "upwind",
        "extending upwind behind the traffic, unable to turn — request instructions.",
        "extending upwind behind the traffic, unable to turn — request instructions.",
        "extending upwind behind N10194, unable to turn — request instructions."
    )]
    [InlineData(
        "crosswind",
        "extending crosswind behind the traffic, unable to turn — request instructions.",
        "extending crosswind behind the traffic, unable to turn — request instructions.",
        "extending crosswind behind N10194, unable to turn — request instructions."
    )]
    [InlineData(
        "downwind",
        "extending downwind behind the traffic, unable to turn — request instructions.",
        "extending downwind behind the traffic, unable to turn — request instructions.",
        "extending downwind behind N10194, unable to turn — request instructions."
    )]
    [InlineData(
        "unableToFollow",
        "unable to follow the traffic, extending downwind, request base turn.",
        "unable to follow the traffic, extending downwind, request base turn.",
        "unable to follow N10194, extending downwind, request base turn."
    )]
    [InlineData(
        "sTurns",
        "S-turning for spacing behind the traffic.",
        "S-turning for spacing behind the traffic.",
        "S-turning for spacing behind N10194."
    )]
    [InlineData(
        "fallingIn",
        "We're ahead of the traffic, turning out to fall in behind.",
        "we're ahead of the traffic, turning out to fall in behind.",
        "We're ahead of N10194, turning out to fall in behind."
    )]
    [InlineData(
        "extending",
        "extending downwind for spacing behind the traffic.",
        "extending downwind for spacing behind the traffic.",
        "extending downwind for spacing behind N10194."
    )]
    [InlineData(
        "turning",
        "turning downwind for spacing behind the traffic, request base turn.",
        "turning downwind for spacing behind the traffic, request base turn.",
        "turning downwind for spacing behind N10194, request base turn."
    )]
    public void FollowCall_SaysItsThreeTexts(string call, string written, string spokenBody, string instructor)
    {
        PilotSpeechText said = Build(Follower("B738"), call);

        Assert.Equal(written, said.Terminal);
        Assert.Equal($"november two nine four mike golf, {spokenBody}", said.Tts);
        Assert.Equal(instructor, said.TerminalForRpo);
    }

    [Fact]
    public void FollowCall_SaysTheWakeWordAfterTheSpokenCallsignOnly()
    {
        PilotSpeechText said = Build(Follower("B77W"), "sTurns");

        Assert.Equal("S-turning for spacing behind the traffic.", said.Terminal);
        Assert.Equal("november two nine four mike golf heavy, S-turning for spacing behind the traffic.", said.Tts);
    }
}
