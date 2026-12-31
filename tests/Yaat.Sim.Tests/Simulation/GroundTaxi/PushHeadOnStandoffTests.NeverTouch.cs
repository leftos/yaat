using Xunit;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>Two aircraft taxied at each other with no controller to hold either.</summary>
public partial class PushHeadOnStandoffTests
{
    /// <summary>Nobody holds either aircraft: the simulation itself keeps them from driving through each other.</summary>
    [Theory]
    [InlineData("SFO A", "B738", "A320")]
    [InlineData("OAK T", "B738", "B738")]
    [InlineData("OAK T", "C172", "B738")]
    [InlineData("OAK D", "C172", "C172")]
    public void TaxiedAtEachOther_NeverTouch(string place, string pushedType, string partnerType)
    {
        if (Meet(PlaceNamed(place), pushedType, partnerType) is not { } meeting)
        {
            return;
        }

        double closestFt = double.MaxValue;
        for (int second = 0; (second < BudgetSeconds) && !BothAtRest(meeting, RestSeconds); second++)
        {
            Tick(meeting);
            closestFt = Math.Min(closestFt, ClearanceFt(meeting));
        }

        output.WriteLine($"closest {closestFt:F1} ft; {Describe(meeting)}");
        Assert.True(closestFt > 0.0, $"{Pushed} and {Partner} drove through each other");
    }
}
