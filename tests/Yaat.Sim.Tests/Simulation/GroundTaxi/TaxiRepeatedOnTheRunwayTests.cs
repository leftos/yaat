using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A second TAXI to an aircraft still between a runway's bars, given at every second of the way there: which bar of the runway it
/// keeps cleared, and whether the crossing is said (7110.65 §3-7-2). KOAK, arrivals off 28R and a C172 crossing 28R on B.
/// </summary>
public sealed class TaxiRepeatedOnTheRunwayTests(ITestOutputHelper output)
{
    private const string Callsign = "ARR1";
    private const int MaxSeconds = 900;

    private sealed record Run(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout);

    /// <summary>An arrival on 28R told to exit at <paramref name="exit"/>, ticked until it starts to turn off.</summary>
    private Run? Exiting(string type, string exit)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", type, Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        Send(run, $"EXIT {exit}");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is RunwayExitPhase);
        return run;
    }

    /// <summary>A C172 from JSX1, holding short of 28R on B.</summary>
    private Run? HoldingAt28ROnB()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-repeated-taxi",
                ScenarioName = "Repeated taxi",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        aircraft.AircraftType = "C172";
        var run = new Run(engine, aircraft, layout);
        Send(run, "TAXI C B RWY 28L");
        TickUntil(run, () => aircraft.Phases?.CurrentPhase is HoldingShortPhase);
        return run;
    }

    private static void TickUntil(Run run, Func<bool> done)
    {
        for (int second = 0; (second < MaxSeconds) && !done(); second++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.True(done(), $"not reached in {MaxSeconds} s; phase {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    private static void Tick(Run run, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            run.Engine.TickOneSecond();
        }
    }

    private CommandResult Send(Run run, string command)
    {
        CommandResult result = run.Engine.SendCommand(run.Aircraft.Callsign, command);
        output.WriteLine($"{command}: {result.Message} | {Readback(result)}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
        return result;
    }

    private static string Readback(CommandResult result) => result.PilotReadback?.Speech.Terminal ?? "";

    /// <summary>How far (ft) <paramref name="point"/> lies off 28R's centreline, positive toward 28L.</summary>
    private static double TowardTwoEightLeftFt(Run run, LatLon point)
    {
        (LatLon from, TrueHeading along) = Centreline(run, "28R");
        double side = Math.Sign(GeoMath.SignedCrossTrackDistanceNm(Centreline(run, "28L").From, from, along));
        return GeoMath.SignedCrossTrackDistanceNm(point, from, along) * GeoMath.FeetPerNm * side;
    }

    private static (LatLon From, TrueHeading Along) Centreline(Run run, string runway)
    {
        GroundRunway strip = run.Layout.FindRunway(runway) ?? throw new InvalidOperationException($"no runway {runway}");
        (double lat1, double lon1) = strip.Coordinates[0];
        (double lat2, double lon2) = strip.Coordinates[^1];
        var from = new LatLon(lat1, lon1);
        return (from, new TrueHeading(GeoMath.BearingTo(from, new LatLon(lat2, lon2))));
    }

    private static int Bar(Run run, string taxiway, bool towardTwoEightLeft) =>
        TestLayoutNodes
            .RunwayHoldShortsOnTaxiway(run.Layout, "28R", taxiway)
            .Single(bar => (TowardTwoEightLeftFt(run, bar.Position) > 0.0) == towardTwoEightLeft)
            .Id;

    private void AssertHold(Run run, int barNodeId, bool cleared)
    {
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        output.WriteLine("holds: " + string.Join(", ", route.HoldShortPoints.Select(h => $"#{h.NodeId} {h.TargetName} cleared={h.IsCleared}")));
        HoldShortPoint bar = Assert.Single(route.HoldShortPoints, h => h.NodeId == barNodeId);
        Assert.Equal(cleared, bar.IsCleared);
    }

    private static void AssertNoCrossingSaid(CommandResult result)
    {
        Assert.DoesNotContain("cross ", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertCrossingSaid(CommandResult result)
    {
        Assert.Contains("(cross 28R/10L)", result.Message, StringComparison.Ordinal);
        Assert.Contains("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
    }

    private static HoldingShortPhase TickToHoldShort(Run run)
    {
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase);
        return Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase);
    }

    /// <summary>The next stop is short of 28L, so the aircraft went over 28R without holding.</summary>
    private static void AssertGoesOverToTwoEightLeft(Run run)
    {
        Assert.Contains("28L", TickToHoldShort(run).HoldShort.TargetName, StringComparison.Ordinal);
        Assert.True(TowardTwoEightLeftFt(run, run.Aircraft.Position) > 500.0, "held before it was over 28R");
    }

    /// <summary>
    /// Every second from <paramref name="first"/> to <paramref name="last"/>, the odd ones in a solo session and the even ones in a room
    /// with an RPO: what is carried here never depends on the session.
    /// </summary>
    public static TheoryData<int, bool> Seconds(int first, int last)
    {
        var rows = new TheoryData<int, bool>();
        foreach (int second in Enumerable.Range(first, last - first + 1))
        {
            rows.Add(second, (second % 2) == 1);
        }

        return rows;
    }

    /// <summary>
    /// Off at G on a route that comes back over 28R at B, a TAXI that enters 28R again by G's bar is a crossing of its own: held at that
    /// bar until a CROSS.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seconds), 29, 44)]
    public void GettingClear_OnARouteBackOverTheRunway_TaxiBackByTheExitBar_HoldsShortThere(int second, bool solo)
    {
        if (Exiting("C172", "G") is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "TAXI C B RWY 28L");
        Tick(run, second);

        CommandResult result = Send(run, "TAXI G RWY 28L");

        AssertNoCrossingSaid(result);
        int exitBar = Bar(run, "G", towardTwoEightLeft: false);
        AssertHold(run, exitBar, cleared: false);
        HoldingShortPhase hold = TickToHoldShort(run);
        Assert.Equal(exitBar, hold.HoldShort.NodeId);
        Assert.True(TowardTwoEightLeftFt(run, run.Aircraft.Position) < -200.0, "held on the runway");
        Tick(run, 30);
        Assert.Same(hold, run.Aircraft.Phases?.CurrentPhase);
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    /// <summary>
    /// Off at G and along C, close beside D: the TAXI back by G is answered alike all along C until the junction with
    /// G is behind, never "needs D".
    /// </summary>
    [Theory]
    [InlineData("C172", true)]
    [InlineData("C172", false)]
    [InlineData("B738", true)]
    [InlineData("B738", false)]
    public void RollingAlongC_BesideD_TaxiG_AnswersAlikeEverySecond(string type, bool solo)
    {
        List<string> answers = [];
        for (int second = 36; second <= 43; second++)
        {
            if (Exiting("C172", "G") is not { } run)
            {
                return;
            }

            run.Engine.Scenario!.SoloTrainingMode = solo;
            Send(run, "TAXI C B RWY 28L");
            Tick(run, second);
            run.Aircraft.AircraftType = type;
            CommandResult result = run.Engine.SendCommand(Callsign, "TAXI G RWY 28L");
            string answer = $"{result.Success} {result.Message}";
            if (result.Success)
            {
                TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
                answer += $" | {route.TurnAboutShape} {route.ToSummary()}";
            }

            output.WriteLine($"second {second}: {answer}");
            answers.Add(answer);
        }

        Assert.StartsWith("True", Assert.Single(answers.Distinct()), StringComparison.Ordinal);
    }

    /// <summary>
    /// The same first TAXI, the aircraft still short of G's bar: the TAXI's route turns back between the bars and leaves 28R by the bar
    /// on the far side, so that bar is cleared and the crossing said.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seconds), 20, 28)]
    public void ShortOfTheExitBar_OnARouteBackOverTheRunway_TaxiToTheFarBar_SaysTheCrossing(int second, bool solo)
    {
        if (Exiting("C172", "G") is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "TAXI C B RWY 28L");
        Tick(run, second);

        CommandResult result = Send(run, "TAXI G RWY 28L");

        AssertCrossingSaid(result);
        AssertHold(run, Bar(run, "G", towardTwoEightLeft: true), cleared: true);
        AssertGoesOverToTwoEightLeft(run);
    }

    private void AssertLeavesByItsExitBarSilently(string type, string exit, int second, bool solo)
    {
        if (Exiting(type, exit) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "TAXI C B RWY 28L");
        Tick(run, second);

        CommandResult result = Send(run, "TAXI C B RWY 28L");

        AssertNoCrossingSaid(result);
        int exitBar = Bar(run, exit, towardTwoEightLeft: false);
        AssertHold(run, exitBar, cleared: true);
        Assert.NotEqual(exitBar, TickToHoldShort(run).HoldShort.NodeId);
        double halfLengthFt = AircraftLength.ResolveFt(type) / 2.0;
        double barFt = TowardTwoEightLeftFt(run, run.Layout.Nodes[exitBar].Position);
        double centreFt = TowardTwoEightLeftFt(run, run.Aircraft.Position);
        output.WriteLine($"held {centreFt:F0} ft off 28R's centreline, the bar at {barFt:F0} ft");
        Assert.True(centreFt + halfLengthFt <= barFt + 1.0, "stopped with the tail inside the bar it left by");
    }

    /// <summary>A TAXI back over 28R later on, given again on the way off: the bar the aircraft leaves by stays cleared, unsaid.</summary>
    [Theory]
    [MemberData(nameof(Seconds), 2, 18)]
    public void LeavingAtG_SameTaxiAgain_KeepsTheExitBarCleared(int second, bool solo) => AssertLeavesByItsExitBarSilently("C172", "G", second, solo);

    /// <summary>The same for a B738 off at C1.</summary>
    [Theory]
    [MemberData(nameof(Seconds), 2, 14)]
    public void LeavingAtC1_SameTaxiAgain_KeepsTheExitBarCleared(int second, bool solo) =>
        AssertLeavesByItsExitBarSilently("B738", "C1", second, solo);

    /// <summary>
    /// Told 20 s into the exit at G to go back over 28R, the aircraft is on 28R until it is past the far bar: the same TAXI again
    /// keeps that bar cleared and says the crossing, before the centreline and after it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seconds), 1, 39)]
    public void TaxiingToTheFarBar_SameTaxiAgain_SaysTheCrossing(int second, bool solo)
    {
        if (Exiting("C172", "G") is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Tick(run, 20);
        Send(run, "TAXI G RWY 28L");
        Tick(run, second);

        CommandResult result = Send(run, "TAXI G RWY 28L");

        AssertCrossingSaid(result);
        AssertHold(run, Bar(run, "G", towardTwoEightLeft: true), cleared: true);
        AssertGoesOverToTwoEightLeft(run);
    }

    /// <summary>
    /// Crossing 28R on B, a TAXI 2 s into the crossing starts at the near bar; given again once that bar is passed, it keeps the far bar
    /// cleared and says the crossing.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seconds), 3, 18)]
    public void CrossingWithTheStartBarPassed_SameTaxiAgain_SaysTheCrossing(int second, bool solo)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        Tick(run, 2);
        Send(run, "TAXI B RWY 28L");
        Tick(run, second);

        CommandResult result = Send(run, "TAXI B RWY 28L");

        AssertCrossingSaid(result);
        AssertHold(run, Bar(run, "B", towardTwoEightLeft: true), cleared: true);
        AssertGoesOverToTwoEightLeft(run);
    }
}
