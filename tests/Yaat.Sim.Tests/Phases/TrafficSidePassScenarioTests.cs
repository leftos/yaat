using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// "Keep traffic off your right wing" in the scenario it is used in, S2-OAK-4: N80ZU, a DA62 on a southbound VFR transition at
/// 2,000 ft, crosses the runway 30 final ahead of FDX3807, a B763 on its instrument approach, faster, descending and slowing,
/// which then goes around with no landing clearance. Passing behind it leaves it on the right.
/// </summary>
public class TrafficSidePassScenarioTests(ITestOutputHelper output)
{
    private const string Own = "N80ZU";
    private const string Arrival = "FDX3807";
    private const int CrossedBySecond = 1420;

    private static SimulationEngine Load()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples", "01HG3N8Q5PPR7QXZK33ZPC4D5M.json");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(File.ReadAllText(path), rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        return engine;
    }

    /// <summary>Ticks until the arrival comes within <paramref name="nm"/> of the transition; the sim second it does.</summary>
    private static int TickUntilWithin(SimulationEngine engine, double nm)
    {
        for (int second = 1; second <= CrossedBySecond; second++)
        {
            engine.TickOneSecond();
            if (Distance(engine) <= nm)
            {
                return second;
            }
        }

        Assert.Fail($"{Arrival} never came within {nm} NM of {Own}");
        return 0;
    }

    private static double Distance(SimulationEngine engine) =>
        (engine.FindAircraft(Own) is { IsOnGround: false } own) && (engine.FindAircraft(Arrival) is { IsOnGround: false } arrival)
            ? GeoMath.DistanceNm(own.Position, arrival.Position)
            : double.MaxValue;

    /// <summary>The closest approach with no instruction given.</summary>
    private static double MissWithoutIt(double fromNm)
    {
        SimulationEngine engine = Load();
        double closest = fromNm;
        for (int second = TickUntilWithin(engine, fromNm); second <= CrossedBySecond; second++)
        {
            engine.TickOneSecond();
            closest = Math.Min(closest, Distance(engine));
        }

        return closest;
    }

    /// <summary>Flies until the manoeuvre ends: the closest approach, and how long it took.</summary>
    private static ((double Nm, double Bearing, double Above) Closest, int Seconds) FlyThePass(
        SimulationEngine engine,
        AircraftState own,
        Action eachSecond
    )
    {
        (double Nm, double Bearing, double Above) closest = (double.MaxValue, 0.0, 0.0);
        int second = 0;
        for (; (second < 600) && (own.Phases?.CurrentPhase is TrafficSidePassPhase); second++)
        {
            engine.TickOneSecond();
            eachSecond();
            AircraftState arrival = engine.FindAircraft(Arrival)!;
            if (Distance(engine) < closest.Nm)
            {
                double bearing = GeoMath.SignedBearingDifference(own.TrueTrack.Degrees, GeoMath.BearingTo(own.Position, arrival.Position));
                closest = (Distance(engine), bearing, own.Altitude - arrival.Altitude);
            }
        }

        return (closest, second);
    }

    /// <summary>The typed command, with the arrival reported in sight, flies the pass the handler flies.</summary>
    [Fact]
    public void TypedCommand_FliesTheSamePass()
    {
        SimulationEngine byHandler = Load();
        TickUntilWithin(byHandler, 4.5);
        AircraftState own = byHandler.FindAircraft(Own)!;
        Assert.True(TrafficSidePassHandler.TryKeepOffWing(own, Arrival, WingSide.Right, byHandler.FindAircraft).Success);

        SimulationEngine typed = Load();
        TickUntilWithin(typed, 4.5);
        AircraftState ownTyped = typed.FindAircraft(Own)!;
        Assert.True(typed.SendCommand(Own, $"RTISF {Arrival}").Success);
        CommandResult result = typed.SendCommand(Own, $"KEEP R {Arrival}");

        Assert.Equal((true, $"Keep {Arrival} off the right wing"), (result.Success, result.Message));
        ((double Nm, double Bearing, double Above) closest, int seconds) = FlyThePass(typed, ownTyped, () => { });
        output.WriteLine($"closest {closest.Nm:F2} NM at {closest.Bearing:F0} degrees, over after {seconds} s");
        Assert.Equal(FlyThePass(byHandler, own, () => { }), (closest, seconds));
    }

    [Theory]
    [InlineData(6.0)]
    [InlineData(4.5)]
    [InlineData(3.2)]
    public void SouthboundTransition_PassesBehindTheArrival_ThenGoesOn(double givenAtNm)
    {
        SimulationEngine engine = Load();
        int given = TickUntilWithin(engine, givenAtNm);
        AircraftState own = engine.FindAircraft(Own)!;
        (double?, double?) altitude = (own.Targets.AssignedAltitude, own.Targets.TargetAltitude);

        CommandResult result = TrafficSidePassHandler.TryKeepOffWing(own, Arrival, WingSide.Right, engine.FindAircraft);

        Assert.True(result.Success, result.Message);
        ((double Nm, double Bearing, double Above) closest, int second) = FlyThePass(
            engine,
            own,
            () => Assert.Equal(altitude, (own.Targets.AssignedAltitude, own.Targets.TargetAltitude))
        );

        double without = MissWithoutIt(givenAtNm);
        output.WriteLine(
            $"given at {given} s, {givenAtNm} NM: closest {closest.Nm:F2} NM at {closest.Bearing:F0} degrees, {closest.Above:F0} ft above it; "
                + $"over after {second} s; without it {without:F2} NM"
        );
        Assert.IsNotType<TrafficSidePassPhase>(own.Phases?.CurrentPhase);
        Assert.InRange(closest.Bearing, 0.0, 180.0);
        Assert.True(closest.Nm >= SidePassFigures.For(AircraftCategory.Piston).AcceptNm, $"closest {closest.Nm:F2} NM");
        Assert.True(closest.Nm > without, $"closest {closest.Nm:F2} NM, without it {without:F2} NM");

        // OAK, its only route fix, is behind by then: it goes on direct to its destination.
        Assert.Equal("KPAO", Assert.Single(own.Targets.NavigationRoute).Name);
        for (int s = 0; s < 30; s++)
        {
            engine.TickOneSecond();
        }

        double toDestination = GeoMath.BearingTo(own.Position, own.Targets.NavigationRoute[0].Position);
        Assert.InRange(GeoMath.AbsBearingDifference(own.TrueTrack.Degrees, toDestination), 0.0, 2.0);
    }
}
