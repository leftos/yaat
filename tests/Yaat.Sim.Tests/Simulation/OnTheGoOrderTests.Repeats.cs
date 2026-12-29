using Xunit;
using Yaat.Sim.Phases.Tower;
using static Yaat.Sim.Tests.Simulation.OnTheGoGoAroundTests;

namespace Yaat.Sim.Tests.Simulation;

public partial class OnTheGoOrderTests
{
    private const int SecondsIntoTheGoAround = 28;

    // ─── A repeated bare go-around changes nothing the controller assigned ───

    [Fact]
    public void RepeatedGoAround_WithNothingAssigned_GoesOnToThePublishedAltitude()
    {
        Arrival arrival = GoingAround("GA");
        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
        AssertLevelsAt(arrival, 4000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedGoAround_AfterAClimb_KeepsTheAssignedAltitude(bool roundTrip)
    {
        Arrival arrival = GoingAround("GA");
        arrival.Send("CM 50");
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.Send("GA");

        Assert.Equal(5000, arrival.Aircraft.Targets.AssignedAltitude);
        AssertLevelsAt(arrival, 5000);
    }

    [Fact]
    public void RepeatedGoAround_AfterADescentBelowTheAircraft_DoesWhatTheDescentAloneDoes()
    {
        Arrival alone = ToldToDescendOnTheGoAround();
        Arrival repeated = ToldToDescendOnTheGoAround();
        repeated.Send("GA");

        AssertGoesOnAs(alone, repeated);
        Assert.Equal(3000, repeated.Aircraft.Altitude, 50.0);
    }

    [Fact]
    public void RepeatedGoAround_AfterAHeading_KeepsTheHeadingAndTheAltitudeAsItWas()
    {
        Arrival alone = GoingAround("GA");
        alone.Send("FH 270");
        Arrival repeated = GoingAround("GA");
        repeated.Send("FH 270");
        repeated.Engine.SendCommand(repeated.Callsign, "GA");

        AssertGoesOnAs(alone, repeated);
        Assert.True(repeated.Aircraft.TrueHeading.AbsAngleTo(repeated.TrueOf(270)) < 2, $"on {repeated.Aircraft.TrueHeading}");
    }

    [Fact]
    public void RepeatedGoAround_AfterAHeadingAndAClimb_KeepsBoth()
    {
        Arrival arrival = GoingAround("GA 180");
        arrival.Send("CM 50");
        arrival.Send("GA");

        AssertFlies(arrival with { Map = null }, 180, 5000);
    }

    [Fact]
    public void RepeatedGoAround_AfterAnAltitudeAssignedBeforeTheGoAround_GoesOnToThePublishedAltitude()
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send("CM 60");
        arrival.Send("GA");
        arrival.Tick(SecondsIntoTheGoAround);
        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
        AssertLevelsAt(arrival, 4000);
    }

    /// <summary>A traffic pattern's go-around starts over on a repeated one, whatever was assigned.</summary>
    [Fact]
    public void RepeatedGoAround_InTheVfrPattern_StartsOver()
    {
        Arrival arrival = OnTheVisual30(3.0);
        arrival.Aircraft.FlightPlan.FlightRules = "VFR";
        arrival.Send("GA");
        arrival.Tick(5);
        arrival.Send("CM 10");
        GoAroundPhase first = Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        Assert.NotNull(arrival.Aircraft.Phases.TrafficDirection);
        arrival.Send("GA");

        Assert.NotSame(first, Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases.CurrentPhase));
    }

    [Fact]
    public void RepeatedGoAround_AfterAHeadingAndAltitudeGoAround_ChangesNothing()
    {
        Arrival arrival = GoingAround("GA 180 40");
        GoAroundPhase first = Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        arrival.Send("GA");

        Assert.Same(first, arrival.Aircraft.Phases?.CurrentPhase);
        AssertFlies(arrival with { Map = null }, 180, 4000);
    }

    [Fact]
    public void RepeatedVfrGoAroundOutsideThePattern_AddsToTheOneBefore()
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Aircraft.FlightPlan.FlightRules = "VFR";
        arrival.Send("GA 270 30");
        arrival.Tick(10);
        arrival.Send("GA, CM 40");

        AssertFlies(arrival with { Map = null }, 270, 4000);
    }

    [Fact]
    public void GoAroundWithAHeading_AboveTheKeptAltitude_LevelsWhereItIs()
    {
        Arrival arrival = OnTheIls30("OTG CM 30", 3.0);
        arrival.Send("GA");
        arrival.Tick(SecondsIntoTheGoAround);
        arrival.Aircraft.Altitude = 3266;
        arrival.Send("GA 180");

        Assert.Equal(3300, arrival.Aircraft.Targets.AssignedAltitude);
        AssertFlies(arrival with { Map = null }, 180, 3300);
    }

    // ─── One transmission cut twice ───

    [Fact]
    public void TransmissionCutTwice_KeepsWhatNeitherCutDropped()
    {
        Arrival arrival = OnTheIls30(null, 5.5);
        SendDelayed(arrival, "SQ 4321; OTG FH 270, CM 30, SPD 210", 20);

        arrival.Send("WAIT 3 CAPP I30 OAK");
        arrival.Tick(4);
        RoundTrip(arrival.Engine);
        Assert.Equal(": SQ 4321 | OnTheGoCondition { }: SPD 210", PayloadText(Assert.Single(arrival.Aircraft.DeferredDispatches)));

        arrival.Send("WAIT 3 CLAND");
        arrival.Tick(4);
        RoundTrip(arrival.Engine);
        Assert.Equal(": SQ 4321", PayloadText(Assert.Single(arrival.Aircraft.DeferredDispatches)));

        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);
        arrival.AssertNothingWaits();
        Assert.Equal(4321u, arrival.Aircraft.Transponder.Code);
    }

    // ─── Staging ───

    /// <summary>On the ILS 30, a few seconds into the go-around <paramref name="goAround"/> starts.</summary>
    private static Arrival GoingAround(string goAround)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(goAround);
        arrival.Tick(SecondsIntoTheGoAround);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        return arrival;
    }

    /// <summary>Climbing above 3,300 ft on the go-around, then told <c>DM 30</c>.</summary>
    private static Arrival ToldToDescendOnTheGoAround()
    {
        Arrival arrival = GoingAround("GA");
        arrival.TickUntil(ac => ac.Altitude > 3300);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        arrival.Send("DM 30");
        return arrival;
    }

    private static void AssertGoesOnAs(Arrival alone, Arrival repeated)
    {
        for (int t = 0; t < 180; t++)
        {
            alone.Tick(1);
            repeated.Tick(1);
            Assert.Equal(alone.Aircraft.Altitude, repeated.Aircraft.Altitude, 50.0);
            Assert.True(alone.Aircraft.TrueHeading.AbsAngleTo(repeated.Aircraft.TrueHeading) < 2, $"t={t}: {repeated.Aircraft.TrueHeading}");
        }
    }

    private static void AssertLevelsAt(Arrival arrival, int altitudeFt)
    {
        arrival.TickUntil(ac => Math.Abs(ac.Altitude - altitudeFt) < 50);
        arrival.Tick(120);
        Assert.Equal(altitudeFt, arrival.Aircraft.Altitude, 50.0);
    }
}
