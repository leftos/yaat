using Xunit;
using Yaat.Sim.LiveTraffic;

namespace Yaat.Sim.Tests.LiveTraffic;

/// <summary>
/// Pins which live-traffic shadows read uncorrelated: Unknown rules, or no plan on a code that is not a VFR conspicuity code,
/// whatever rules the feed carried.
/// </summary>
public class LiveShadowCorrelationTests
{
    [Theory]
    [InlineData(AircraftFlightPlan.UnknownRules, false, 4521u, true)]
    [InlineData(AircraftFlightPlan.UnknownRules, true, 4521u, true)]
    [InlineData("IFR", false, 4521u, true)]
    [InlineData("VFR", false, 4521u, true)]
    [InlineData("VFR", false, 1200u, false)]
    [InlineData("IFR", false, 1200u, false)]
    [InlineData("IFR", true, 4521u, false)]
    [InlineData("VFR", true, 1200u, false)]
    public void IsUncorrelated_FollowsTheRulesTheCorrelationAndTheCode(string rules, bool hasFlightPlan, uint code, bool expected)
    {
        bool isUnknown = rules == AircraftFlightPlan.UnknownRules;

        Assert.Equal(expected, LiveShadowCorrelation.IsUncorrelated(isUnknown, hasFlightPlan, code));
    }

    [Theory]
    [InlineData(1200u, true)]
    [InlineData(1202u, true)]
    [InlineData(1203u, true)]
    [InlineData(1255u, true)]
    [InlineData(1277u, true)]
    [InlineData(4521u, false)]
    [InlineData(0u, false)]
    public void IsVfrConspicuityCode_IsTheSection5211aSet(uint code, bool expected) =>
        Assert.Equal(expected, LiveShadowCorrelation.IsVfrConspicuityCode(code));
}
