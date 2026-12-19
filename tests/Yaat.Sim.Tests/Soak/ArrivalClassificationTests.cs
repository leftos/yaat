using Xunit;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Soak;

/// <summary>The heavy-or-B757 label the spacing report puts on an overtaker, on the real CWT table.</summary>
public class ArrivalClassificationTests
{
    public ArrivalClassificationTests() => Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();

    [Theory]
    [InlineData("B744")]
    [InlineData("B77W")]
    [InlineData("B763")]
    public void Heavies_AreHeavyOrB757(string type)
    {
        Assert.Equal(WakeTurbulenceData.WakeClass.Heavy, ArrivalClassification.WakeClass(type));
        Assert.True(ArrivalClassification.IsHeavyOrB757(type));
    }

    [Theory]
    [InlineData("B752")]
    [InlineData("B753")]
    public void B757s_AreCwtE_AndHeavyOrB757(string type)
    {
        Assert.Equal("E", ArrivalClassification.Cwt(type));
        Assert.True(ArrivalClassification.IsHeavyOrB757(type));
    }

    [Fact]
    public void A388_IsSuper_AndHeavyOrB757()
    {
        Assert.Equal(WakeTurbulenceData.WakeClass.Super, ArrivalClassification.WakeClass("A388"));
        Assert.True(ArrivalClassification.IsHeavyOrB757("A388"));
    }

    [Theory]
    [InlineData("B738")]
    [InlineData("A320")]
    [InlineData("E75L")]
    public void LargeJets_AreNotHeavyOrB757(string type) => Assert.False(ArrivalClassification.IsHeavyOrB757(type));
}
