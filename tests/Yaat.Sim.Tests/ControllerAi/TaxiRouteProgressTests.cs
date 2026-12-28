using Xunit;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// How far along its route an aircraft is from the bar it stops at next, on the real taxi from OAK's SIG1 to runway 30, which
/// crosses two runways.
/// </summary>
public class TaxiRouteProgressTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TaxiRouteProgressTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiTo30WithCrossings_EveryTick_DistancesAreTheSumOverTheSegmentsLeft()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRun run = Taxiing(_zoa);
        int crossingTicks = 0;
        int departureTicks = 0;
        for (int t = 0; (t < 900) && !IsAtTheDepartureBar(run.Aircraft); t++)
        {
            run.Engine.TickOneSecond();
            CrossWhenStopped(run);
            if (run.Aircraft.Phases?.CurrentPhase is not TaxiingPhase)
            {
                continue;
            }

            double? toCrossing = SumToFirstBarFt(run.Aircraft, HoldShortReason.RunwayCrossing);
            double? toDeparture = SumToFirstBarFt(run.Aircraft, HoldShortReason.DestinationRunway);
            AssertSameFt(toCrossing, TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout)?.DistanceFt);
            AssertSameFt(toDeparture, TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));
            crossingTicks += (toCrossing is null) ? 0 : 1;
            departureTicks += (toDeparture is null) ? 0 : 1;
        }

        Assert.True(IsAtTheDepartureBar(run.Aircraft));
        Assert.True(crossingTicks > 10, $"{crossingTicks} ticks with a crossing ahead");
        Assert.True(departureTicks > 10, $"{departureTicks} ticks with the departure bar next");
    }

    [Fact]
    public void StoppedAtACrossing_IsAtDistanceZero_UntilTheBarIsCleared()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRun run = Taxiing(_zoa);
        AiTestFixture.TickUntil(run.Engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 300);
        HoldShortPoint bar = ((HoldingShortPhase)run.Aircraft.Phases!.CurrentPhase!).HoldShort;

        PendingHoldShort? pending = TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout);
        Assert.Same(bar, pending?.Point);
        Assert.Equal(0, pending?.DistanceFt);
        Assert.Equal(pending, TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, null));
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));

        bar.IsCleared = true;

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout));
    }

    [Fact]
    public void ClearedCrossings_ArePassedOver_AndTheNextUnclearedBarCounts()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRun run = MovingTaxi(_zoa);
        List<HoldShortPoint> crossings = Crossings(run.Route);

        Assert.Same(crossings[0], TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout)?.Point);
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));

        crossings[0].IsCleared = true;
        Assert.Same(crossings[1], TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout)?.Point);
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));

        crossings[1].IsCleared = true;
        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout));
        AssertSameFt(
            SumToFirstBarFt(run.Aircraft, HoldShortReason.DestinationRunway),
            TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout)
        );
        Assert.NotNull(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));
    }

    [Theory]
    [InlineData(HoldShortReason.ExplicitHoldShort)]
    [InlineData(HoldShortReason.RouteIncomplete)]
    public void HoldShortOfATaxiwayFirst_HidesTheBarsBeyondIt(HoldShortReason reason)
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRun run = MovingTaxi(_zoa);
        run.Route.HoldShortPoints.Add(new HoldShortPoint { NodeId = run.Route.CurrentSegment!.ToNodeId, Reason = reason });

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, run.Layout));
        Crossings(run.Route).ForEach(bar => bar.IsCleared = true);
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, run.Layout));
    }

    [Theory]
    [InlineData("no layout")]
    [InlineData("no route")]
    [InlineData("route driven")]
    [InlineData("no bar ahead")]
    public void TaxiingWithNothingToStopAt_HasNoBarAhead(string why)
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRun run = MovingTaxi(_zoa);
        AirportGroundLayout? layout = run.Layout;
        switch (why)
        {
            case "no layout":
                layout = null;
                break;
            case "no route":
                run.Aircraft.Ground.AssignedTaxiRoute = null;
                break;
            case "route driven":
                run.Route.CurrentSegmentIndex = run.Route.Segments.Count;
                break;
            default:
                run.Route.HoldShortPoints.Clear();
                break;
        }

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(run.Aircraft, layout));
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(run.Aircraft, layout));
    }

    [Fact]
    public void ParkedAircraftWithARoute_HasNoBarAhead()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState parked = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.IsType<AtParkingPhase>(parked.Phases?.CurrentPhase);
        parked.Ground.AssignedTaxiRoute = MovingTaxi(_zoa).Route;
        AirportGroundLayout? layout = engine.ResolveGroundLayout(parked);

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(parked, layout));
        Assert.Null(TaxiRouteProgress.DistanceToDestinationBarFt(parked, layout));
    }

    /// <summary>The C172 on SIG1 just given its taxi to runway 30.</summary>
    internal static TaxiRun Taxiing(ArtccConfigRoot zoa)
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, []);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        Assert.Equal(2, Crossings(route).Count);
        return new TaxiRun(engine, aircraft, route, engine.ResolveGroundLayout(aircraft)!);
    }

    /// <summary><see cref="Taxiing"/>, run on until it moves along its route, both crossings still ahead.</summary>
    internal static TaxiRun MovingTaxi(ArtccConfigRoot zoa)
    {
        TaxiRun run = Taxiing(zoa);
        AiTestFixture.TickUntil(
            run.Engine,
            AiTestFixture.Callsign,
            ac => (ac.Phases?.CurrentPhase is TaxiingPhase) && (run.Route.CurrentSegmentIndex > 0),
            120
        );
        Assert.NotNull(SumToFirstBarFt(run.Aircraft, HoldShortReason.RunwayCrossing));
        return run;
    }

    /// <summary>Clears the crossing the aircraft has stopped at.</summary>
    internal static void CrossWhenStopped(TaxiRun run)
    {
        if (run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.RunwayCrossing, IsCleared: false } bar })
        {
            string end = TaxiRouteProgress.CrossingEnd(run.Aircraft, bar.TargetName!, run.Layout, ActiveRunways.Empty);
            Assert.True(run.Engine.SendCommand(AiTestFixture.Callsign, $"CROSS {end}").Success, end);
        }
    }

    internal static bool IsAtTheDepartureBar(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };

    /// <summary>
    /// The way to the first uncleared bar when it is of that kind: straight to the end of the segment in progress, then each
    /// later segment's length. Null when another kind comes first, or none.
    /// </summary>
    internal static double? SumToFirstBarFt(AircraftState aircraft, HoldShortReason wanted)
    {
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        int barAt = route.Segments.FindIndex(
            route.CurrentSegmentIndex,
            segment => route.HoldShortPoints.Any(bar => (bar.NodeId == segment.ToNodeId) && !bar.IsCleared)
        );
        if ((barAt < 0) || route.HoldShortPoints.All(bar => (bar.NodeId != route.Segments[barAt].ToNodeId) || (bar.Reason != wanted)))
        {
            return null;
        }

        double sumFt = GeoMath.DistanceNm(aircraft.Position, route.CurrentSegment!.Edge.ToNode.Position) * GeoMath.FeetPerNm;
        for (int i = route.CurrentSegmentIndex + 1; i <= barAt; i++)
        {
            sumFt += route.Segments[i].Edge.DistanceNm * GeoMath.FeetPerNm;
        }

        return sumFt;
    }

    internal static void AssertSameFt(double? expected, double? actual)
    {
        Assert.Equal(expected is null, actual is null);
        Assert.Equal(expected ?? 0, actual ?? 0, 1e-6);
    }

    private static List<HoldShortPoint> Crossings(TaxiRoute route) =>
        [.. route.HoldShortPoints.Where(bar => bar.Reason == HoldShortReason.RunwayCrossing)];

    internal sealed record TaxiRun(SimulationEngine Engine, AircraftState Aircraft, TaxiRoute Route, AirportGroundLayout Layout);
}
