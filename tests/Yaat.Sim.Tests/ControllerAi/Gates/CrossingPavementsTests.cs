using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Where other runways' traffic crosses a departure's path at San Francisco and Oakland.</summary>
[Collection("NavDbMutator")]
public class CrossingPavementsTests
{
    private const double ToleranceFt = 30;

    public CrossingPavementsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>The pavements cross at a right angle, so each is as wide along the other as it is across.</summary>
    [Fact]
    public void Sfo1LCrosses28R()
    {
        CrossingPavement crossing = Crossing("SFO", "01L", "28R");

        AssertCrossesAt(crossing, alongOwnFt: 5291, alongOtherFt: 5636);
        Assert.True(crossing.LandingCrosses);
        Assert.True(crossing.DepartingCrosses);
        Assert.Equal(crossing.Runway.WidthFt / 2, crossing.OtherHalfWidthFt, tolerance: 1);
        Assert.Equal(Runway("SFO", "01L").WidthFt / 2, crossing.OwnHalfWidthFt, tolerance: 1);
    }

    /// <summary>
    /// Runway 33 starts beyond the 28s: only its final approach crosses them. The navdata has the runway start at its landing threshold,
    /// 286 ft down the pavement, and the distances are from there.
    /// </summary>
    [Theory]
    [InlineData("28R", 4447, -728)]
    [InlineData("28L", 3677, -1993)]
    public void Oak28RSees33Arrival(string departureRunway, double alongOwnFt, double alongOtherFt)
    {
        CrossingPavement crossing = Crossing("OAK", departureRunway, "33");

        AssertCrossesAt(crossing, alongOwnFt, alongOtherFt);
        Assert.True(crossing.LandingCrosses);
        Assert.False(crossing.DepartingCrosses);
    }

    /// <summary>The same place from the other end is in the mile past the runway: a lander that rolls on or goes around crosses too.</summary>
    [Theory]
    [InlineData("28R", 4447, 4101)]
    [InlineData("28L", 3677, 5365)]
    public void Oak28RSees15Departure(string departureRunway, double alongOwnFt, double alongOtherFt)
    {
        CrossingPavement crossing = Crossing("OAK", departureRunway, "15");

        AssertCrossesAt(crossing, alongOwnFt, alongOtherFt);
        Assert.True(crossing.LandingCrosses);
        Assert.True(crossing.DepartingCrosses);
    }

    /// <summary>A departure passes its own end before it crosses the path of 28R's traffic, which is still on the pavement there.</summary>
    [Fact]
    public void Oak15DepartureCrosses28RPastItsOwnEnd()
    {
        CrossingPavement crossing = Crossing("OAK", "15", "28R");

        AssertCrossesAt(crossing, alongOwnFt: 4101, alongOtherFt: 4447);
        Assert.True(crossing.AlongOwnFt > Runway("OAK", "15").PavementLengthFt);
        Assert.True(crossing.LandingCrosses);
        Assert.True(crossing.DepartingCrosses);
    }

    /// <summary>
    /// The paths cross within a mile of runway 12's departure end and farther than that past 15's: a departure from either counts for the
    /// other, and a lander on 15 or 12 only within the mile past its own runway.
    /// </summary>
    [Fact]
    public void Oak12And15_CrossNearOneDepartureEndOnly()
    {
        CrossingPavement from12 = Crossing("OAK", "12", "15");
        AssertCrossesAt(from12, alongOwnFt: 13006, alongOtherFt: 16354);
        Assert.False(from12.LandingCrosses);
        Assert.True(from12.DepartingCrosses);

        CrossingPavement from15 = Crossing("OAK", "15", "12");
        AssertCrossesAt(from15, alongOwnFt: 16354, alongOtherFt: 13006);
        Assert.True(from15.LandingCrosses);
        Assert.True(from15.DepartingCrosses);
    }

    /// <summary>The path crosses the last mile of 30's final, however far that is past 15's own end.</summary>
    [Fact]
    public void Oak15DepartureCrossesTheFinalOf30()
    {
        CrossingPavement crossing = Crossing("OAK", "15", "30");

        AssertCrossesAt(crossing, alongOwnFt: 16354, alongOtherFt: -2501);
        Assert.True(crossing.LandingCrosses);
        Assert.False(crossing.DepartingCrosses);
    }

    /// <summary>The centrelines meet at 52.2 degrees, so each runway is wider along the other than it is across.</summary>
    [Fact]
    public void HalfWidths_AreMeasuredAlongTheOtherRunway()
    {
        const double Sine = 0.790;
        CrossingPavement crossing = Crossing("OAK", "28R", "33");
        double wide33Ft = Runway("OAK", "33").WidthFt;
        double wide28RFt = Runway("OAK", "28R").WidthFt;
        Assert.NotEqual(wide33Ft, wide28RFt);

        Assert.Multiple(
            () => Assert.Equal(wide33Ft / 2 / Sine, crossing.OtherHalfWidthFt, tolerance: 1),
            () => Assert.Equal(wide28RFt / 2 / Sine, crossing.OwnHalfWidthFt, tolerance: 1)
        );
    }

    [Fact]
    public void Oak30HasNone() => Assert.Empty(CrossingsOf("OAK", "30"));

    /// <summary>The 28s are behind the start of the roll.</summary>
    [Fact]
    public void Oak33DepartureSeesNo28s() =>
        Assert.DoesNotContain(CrossingsOf("OAK", "33"), crossing => crossing.Runway.Designator is "28L" or "28R" or "10L" or "10R");

    private static void AssertCrossesAt(CrossingPavement crossing, double alongOwnFt, double alongOtherFt)
    {
        Assert.Equal(alongOwnFt, crossing.AlongOwnFt, ToleranceFt);
        Assert.Equal(alongOtherFt, crossing.AlongOtherFt, ToleranceFt);
    }

    private static CrossingPavement Crossing(string airport, string own, string other) =>
        Assert.Single(CrossingsOf(airport, own), crossing => crossing.Runway.Designator == other);

    private static IReadOnlyList<CrossingPavement> CrossingsOf(string airport, string own) =>
        CrossingPavements.Of(
            new GateInputs
            {
                Runway = Runway(airport, own),
                Layout = null,
                Aircraft = [],
                AirportRunways = RunwayOccupancy.AirportRunways(airport),
                NowSeconds = 0,
                LagSeconds = 5,
                Wind = null,
            }
        );

    private static RunwayInfo Runway(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");
}
