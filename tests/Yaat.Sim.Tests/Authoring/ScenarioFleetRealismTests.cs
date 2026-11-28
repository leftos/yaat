using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioFleetRealism"/> over the real <see cref="AirlineFleets"/> data: SWA flies only 737s there, so the A320
/// (a type the data knows, through other airlines) is a definite "no", and the 747-400 is UPS's but not SWA's.
/// </summary>
public sealed class ScenarioFleetRealismTests
{
    [Fact]
    public void Operates_AirlineAndTypeKnown_NotOperated_IsFalse()
    {
        Assert.True(AirlineFleets.TryGetAirlinesForType("A320", out _));

        Assert.False(ScenarioFleetRealism.Operates("SWA", "A320"));
    }

    [Fact]
    public void Operates_Operated_IsTrue() => Assert.True(ScenarioFleetRealism.Operates("SWA", "B738"));

    [Fact]
    public void Operates_AirlineUnknown_IsNull()
    {
        Assert.False(AirlineFleets.TryGetAirline("QQX", out _));

        Assert.Null(ScenarioFleetRealism.Operates("QQX", "A320"));
    }

    [Fact]
    public void Operates_TypeUnknownToTheMap_IsNull()
    {
        Assert.False(AirlineFleets.TryGetAirlinesForType("ZZZ9", out _));

        Assert.Null(ScenarioFleetRealism.Operates("SWA", "ZZZ9"));
    }

    [Fact]
    public void AirlineOf_GeneralAviationCallsign_IsNull() => Assert.Null(ScenarioFleetRealism.AirlineOf("N123AB"));

    [Fact]
    public void AirlineOf_AirlineCallsign_IsItsThreeLetters() => Assert.Equal("SWA", ScenarioFleetRealism.AirlineOf(" swa1234 "));

    [Fact]
    public void WakePrefixAndEquipmentSuffix_AreStripped()
    {
        Assert.Equal("B744", ScenarioFleetRealism.BaseType("H/B744/L"));
        Assert.Equal("B738", ScenarioFleetRealism.BaseType("B738/L"));
        Assert.True(ScenarioFleetRealism.Operates("UPS", "H/B744/L"));
        Assert.False(ScenarioFleetRealism.Operates("SWA", "H/B744/L"));
    }

    // The loader's split (FlightPlanNormalization.SplitTypeAndSuffix): element a is a count and an H/J/S indicator, so a
    // leading "L/" is the type itself, as the loader files it.
    [Theory]
    [InlineData("2H/F16", "F16")]
    [InlineData("L/B738", "L")]
    public void BaseType_FollowsTheLoadersSplit(string type, string flown) => Assert.Equal(flown, ScenarioFleetRealism.BaseType(type));
}
