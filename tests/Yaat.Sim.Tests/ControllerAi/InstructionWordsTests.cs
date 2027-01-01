using Xunit;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The canonical text of the core's taxi and standby instructions.</summary>
public class InstructionWordsTests
{
    [Fact]
    public void Taxi_NamesItsTaxiwaysThenItsRunway() =>
        Assert.Equal("TAXI T U W 30", InstructionWords.For(new Instruction.Taxi(["T", "U", "W"], new TaxiGoal("30", null), 1, null)));

    [Fact]
    public void Taxi_WithNoTaxiways_NamesTheRunwayAlone() =>
        Assert.Equal("TAXI 30", InstructionWords.For(new Instruction.Taxi([], new TaxiGoal("30", null), 1, null)));

    [Fact]
    public void Taxi_ToAStand_NamesItWithAnAt() =>
        Assert.Equal("TAXI W U TE @29", InstructionWords.For(new Instruction.Taxi(["W", "U", "TE"], new TaxiGoal(null, "29"), 1, null)));

    [Fact]
    public void Resume_IsTheBareVerb() => Assert.Equal("RES", InstructionWords.For(new Instruction.Resume()));

    [Fact]
    public void Standby_CarriesTheReasonsCodedTextAndWords()
    {
        SaidReason said = TaxiChooser.MultipleAircraft;

        (string Canonical, PilotSpeechText Words) worded = InstructionWords.ForStandby(
            new Instruction.Standby(StandbyCause.SeveralOnRoute, ["SWA100", "SWA300"]),
            said
        );

        Assert.Equal(($"STBY {said.Coded}", said.Words), worded);
    }

    [Fact]
    public void Standby_HasNoWordsWithoutItsReason()
    {
        var standby = new Instruction.Standby(StandbyCause.NoRoute, []);

        ArgumentException thrown = Assert.Throws<ArgumentException>(() =>
        {
            InstructionWords.For(standby);
        });

        Assert.Contains(nameof(InstructionWords.ForStandby), thrown.Message, StringComparison.Ordinal);
    }
}
