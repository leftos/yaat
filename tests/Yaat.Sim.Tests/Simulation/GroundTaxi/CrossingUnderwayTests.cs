using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A C172 at KOAK crossing 28R on B toward 28L, given TAXI again during the crossing: the crossing is under way until the tail is past
/// the far line's marking, and is named for as long as that lasts.
/// </summary>
public sealed class CrossingUnderwayTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const string Ahead = "TAXI B RWY 28L";
    private const string BackViaC = "TAXI C B RWY 28L";
    private const int FirstTaxiSecond = 2;
    private const int EarlySecond = 12;
    private const int SecondsPastTheMarking = 10;
    private const int SettleSeconds = 120;

    /// <summary>What the second TAXI said and cleared, and where the tail was when it was given.</summary>
    private sealed record Repeat(Run Run, bool TailPast, int InMessage, int InReadback, bool EntersAgain, bool HoldsAtNearBar, bool FirstBarIsNear);

    [Fact]
    public void Sweep_TaxiAhead_NamesTheCrossingWhileTheTailIsShortOfTheFarMarking()
    {
        List<string> wrong = [];
        int lastSecond = int.MaxValue;
        for (int second = FirstTaxiSecond + 1; second <= lastSecond; second++)
        {
            if (RepeatAt(second, Ahead, solo: false) is not { } repeat)
            {
                return;
            }

            if (repeat.TailPast && (lastSecond == int.MaxValue))
            {
                lastSecond = second + SecondsPastTheMarking;
            }

            int expected = repeat.TailPast ? 0 : 1;
            Output.WriteLine($"s={second} tailPast={repeat.TailPast} message={repeat.InMessage} readback={repeat.InReadback}");
            if ((repeat.InMessage != expected) || (repeat.InReadback != expected))
            {
                wrong.Add($"s={second} tailPast={repeat.TailPast} said {repeat.InMessage} in the answer, {repeat.InReadback} in the readback");
            }

            Assert.True(second < MaxSeconds, "the tail never got past the far marking");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void Sweep_TaxiBackViaC_CarriesTheCrossingAndNeverStandsBetweenTheLines()
    {
        List<string> wrong = [];
        int lastSecond = int.MaxValue;
        for (int second = FirstTaxiSecond + 1; second <= lastSecond; second++)
        {
            if (RepeatAt(second, BackViaC, solo: false) is not { } repeat)
            {
                return;
            }

            if (repeat.TailPast && (lastSecond == int.MaxValue))
            {
                lastSecond = second + SecondsPastTheMarking;
            }

            // A route that enters the runway again from the far line is a crossing of its own, neither said nor cleared here.
            bool carries = !repeat.TailPast && !repeat.EntersAgain;
            Output.WriteLine(
                $"s={second} tailPast={repeat.TailPast} entersAgain={repeat.EntersAgain} message={repeat.InMessage} readback={repeat.InReadback}"
            );
            if (carries && ((repeat.InMessage != 1) || (repeat.InReadback != 1) || repeat.HoldsAtNearBar))
            {
                wrong.Add($"s={second} said {repeat.InMessage}/{repeat.InReadback}, holds at the near bar: {repeat.HoldsAtNearBar}");
            }

            // Where the new route turns back mid-crossing, getting clear before it turns is not this class's to judge.
            bool turnsBack = !repeat.TailPast && repeat.FirstBarIsNear;
            if (StandingBetweenTheLines(repeat.Run) is { } standing)
            {
                Output.WriteLine($"s={second} turnsBack={turnsBack} {standing}");
                if (!turnsBack)
                {
                    wrong.Add($"s={second} {standing}");
                }
            }

            Assert.True(second < MaxSeconds, "the tail never got past the far marking");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    /// <summary>A crossing already under way counts as cleared in a room with an RPO and in a solo one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateInTheCrossing_TaxiBackViaC_NamesTheCrossingAndDoesNotStandBetweenTheLines(bool solo)
    {
        if (RepeatAt(21, BackViaC, solo) is not { } repeat)
        {
            return;
        }

        Assert.False(repeat.TailPast, "the tail is already past the far marking");
        Assert.Equal((1, 1), (repeat.InMessage, repeat.InReadback));
        Assert.Null(StandingBetweenTheLines(repeat.Run));
    }

    /// <summary>A hold short of any reason at the far line's bar speaks for itself: the crossing is not named over it.</summary>
    [Theory]
    [InlineData(HoldShortReason.ExplicitHoldShort)]
    [InlineData(HoldShortReason.DestinationRunway)]
    public void DuringTheCrossing_HoldAtTheFarLinesBar_IsNotNamedOver(HoldShortReason reason)
    {
        // The command asks while the old route is still assigned: one run keeps it, its twin gives the new route.
        if ((CrossingAt(21, solo: false) is not { } before) || (RepeatAt(21, Ahead, solo: false) is not { } repeat))
        {
            return;
        }

        Assert.False(repeat.TailPast, "the tail is already past the far marking");
        Run run = repeat.Run;
        Assert.Equal(run.Aircraft.Position, before.Aircraft.Position);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        var crossed = RunwayIdentifier.Parse("28R");
        RouteRunwayBar? first = RouteRunwayBars.Of(run.Layout, route.Segments).FirstOrDefault(bar => bar.RunwayId.Overlaps(crossed));
        Assert.NotNull(first);
        Assert.Equal(BarsOnB(run).Far.Id, first.NodeId);
        Assert.False(first.IsEntry, "the first bar of 28R is an entry");
        Assert.DoesNotContain(route.HoldShortPoints, hold => hold.NodeId == first.NodeId);

        Assert.Equal("28R/10L", GroundCommandHandler.CrossingLabelWithNoHoldShort(route, run.Layout, before.Aircraft, "28R/10L"));
        route.HoldShortPoints.Add(
            new HoldShortPoint
            {
                NodeId = first.NodeId,
                Reason = reason,
                TargetName = "28R/10L",
            }
        );
        Assert.Null(GroundCommandHandler.CrossingLabelWithNoHoldShort(route, run.Layout, before.Aircraft, "28R/10L"));
    }

    /// <summary>
    /// The crossing under way is read with the other crossings, before the hold short (7110.65 3-7-2.b), whether the route has a bar
    /// of that runway left or not.
    /// </summary>
    [Theory]
    [InlineData(EarlySecond, "TAXI B HS 28L", "taxi via B, cross runway 28R, hold short of runway 28L")]
    [InlineData(21, "TAXI B HS 28L", "taxi via B, cross runway 28R, hold short of runway 28L")]
    [InlineData(EarlySecond, "TAXI B RWY 28L, CROSS 28L", "runway 28L, taxi via B, cross runway 28R and runway 28L")]
    [InlineData(21, "TAXI B RWY 28L, CROSS 28L", "runway 28L, taxi via B, cross runway 28R and runway 28L")]
    [InlineData(21, "TAXI B RWY 28L", "runway 28L, taxi via B, cross runway 28R")]
    [InlineData(EarlySecond, "TAXI B RWY 28L, CROSS 28R", "runway 28L, taxi via B, cross runway 28R")]
    [InlineData(21, "TAXIAUTO 28L", "runway 28L, taxi, cross runway 28R")]
    [InlineData(21, "TAXI B RWY 28L, CROSS 28L EXP", "runway 28L, taxi via B, cross runway 28R, cross runway 28L without delay")]
    public void DuringTheCrossing_ReadsTheCrossingInItsPlace(int second, string command, string expected)
    {
        if (CrossingAt(second, solo: false) is not { } run)
        {
            return;
        }

        Assert.False(TailPastTheFarMarking(run), "the tail is already past the far marking");
        CommandResult result = command.Contains(',') ? DispatchBlock(run, command, solo: false) : Send(run, command);
        Assert.Equal(expected, Readback(result));
    }

    /// <summary>A CROSS 28R beside the TAXI during the crossing does not get the crossing read back twice.</summary>
    [Fact]
    public void DuringTheCrossing_TaxiWithItsOwnCross_ReadsTheCrossingBackOnce()
    {
        if (RepeatAt(EarlySecond, Ahead + ", CROSS 28R", solo: false) is not { } repeat)
        {
            return;
        }

        Assert.False(repeat.TailPast, "the tail is already past the far marking");
        Assert.Equal(1, repeat.InReadback);
    }

    /// <summary>A fresh run at <paramref name="second"/> of the crossing, given CROSS 28R and, early in it, TAXI B RWY 28L.</summary>
    private Run? CrossingAt(int second, bool solo)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return null;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        Tick(run, FirstTaxiSecond);
        Send(run, Ahead);
        Tick(run, second - FirstTaxiSecond);
        return run;
    }

    /// <summary>A fresh run: CROSS 28R, TAXI B RWY 28L early in the crossing, then <paramref name="command"/> at <paramref name="second"/>.</summary>
    private Repeat? RepeatAt(int second, string command, bool solo)
    {
        if (CrossingAt(second, solo) is not { } run)
        {
            return null;
        }

        bool tailPast = TailPastTheFarMarking(run);
        CommandResult result = command.Contains(',') ? DispatchBlock(run, command, solo) : Send(run, command);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        int near = BarsOnB(run).Near.Id;
        var crossed = RunwayIdentifier.Parse("28R");
        RouteRunwayBar? first = RouteRunwayBars.Of(run.Layout, route.Segments).FirstOrDefault(bar => bar.RunwayId.Overlaps(crossed));
        bool entersAgain = (first is { IsEntry: true }) && (first.NodeId != near);
        bool holdsAtNearBar = route.HoldShortPoints.Any(h => (h.NodeId == near) && !h.IsCleared);
        int inMessage = Count(result.Message, "(cross 28R/10L)");
        return new Repeat(run, tailPast, inMessage, Count(Readback(result), "cross "), entersAgain, holdsAtNearBar, first?.NodeId == near);
    }

    /// <summary>The block dispatched as parsed, its readback built as the pilot gives it, returned in the result's place.</summary>
    private CommandResult DispatchBlock(Run run, string command, bool solo)
    {
        CompoundCommand compound = Assert.IsType<CompoundCommand>(CommandParser.ParseCompound(command).Value);
        CommandResult result = CommandDispatcher.DispatchCompound(
            compound,
            run.Aircraft,
            TestDispatch.Context(new SerializableRandom(42), groundLayout: run.Layout, soloTrainingMode: solo)
        );
        Assert.True(result.Success, result.Message);
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            run.Aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        Assert.NotNull(readback);
        Output.WriteLine($"{command}: message={result.Message} readback={readback.Terminal}");
        return result with { PilotReadback = new HandlerReadback(CanonicalCommandType.Taxi, readback) };
    }

    private static int Count(string? text, string part) => (text ?? "").Split(part, StringSplitOptions.None).Length - 1;

    /// <summary>The bar of 28R on B the aircraft holds at before the crossing, and the one across the runway from it.</summary>
    private static (GroundNode Near, GroundNode Far) BarsOnB(Run run)
    {
        List<GroundNode> bars = [.. TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, "28R", "B")];
        return (bars.MaxBy(bar => CentrelineFt(run, "28L", bar.Position))!, bars.MinBy(bar => CentrelineFt(run, "28L", bar.Position))!);
    }

    private static LatLon End(Run run, bool nose)
    {
        AircraftState aircraft = run.Aircraft;
        TrueHeading toEnd = nose ? aircraft.TrueHeading : aircraft.TrueHeading.ToReciprocal();
        return GeoMath.ProjectPoint(aircraft.Position, toEnd, AircraftLength.ResolveFt(Type) / 2.0 / GeoMath.FeetPerNm);
    }

    /// <summary>How far (ft) <paramref name="point"/> is past the marking at the far bar, square to the way across.</summary>
    private static double PastFarMarkingFt(Run run, LatLon point)
    {
        (GroundNode near, GroundNode far) = BarsOnB(run);
        var across = new TrueHeading(GeoMath.BearingTo(near.Position, far.Position));
        return GeoMath.AlongTrackDistanceNm(point, far.Position, across) * GeoMath.FeetPerNm;
    }

    private static bool TailPastTheFarMarking(Run run) => PastFarMarkingFt(run, End(run, nose: false)) > 0.0;

    /// <summary>
    /// Ticks on, and says where the aircraft then stands with a part of it between 28R's two lines on B; null when it moves or is clear.
    /// </summary>
    private static string? StandingBetweenTheLines(Run run)
    {
        Tick(run, SettleSeconds);
        (GroundNode near, GroundNode far) = BarsOnB(run);
        var across = new TrueHeading(GeoMath.BearingTo(near.Position, far.Position));
        double widthFt = GeoMath.AlongTrackDistanceNm(far.Position, near.Position, across) * GeoMath.FeetPerNm;
        double noseFt = GeoMath.AlongTrackDistanceNm(End(run, nose: true), near.Position, across) * GeoMath.FeetPerNm;
        double tailFt = GeoMath.AlongTrackDistanceNm(End(run, nose: false), near.Position, across) * GeoMath.FeetPerNm;
        bool between = (Math.Max(noseFt, tailFt) > 1.0) && (Math.Min(noseFt, tailFt) < widthFt - 1.0);
        return (between && (run.Aircraft.GroundSpeed < 0.5))
            ? $"stands from {Math.Min(noseFt, tailFt):F0} to {Math.Max(noseFt, tailFt):F0} ft of the {widthFt:F0} ft between the lines"
            : null;
    }

    /// <summary>A C172 from JSX1, holding short of 28R on B.</summary>
    private Run? HoldingAt28ROnB()
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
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
                ScenarioId = "test-crossing-underway",
                ScenarioName = "Crossing under way",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        aircraft.AircraftType = Type;
        var run = new Run(engine, aircraft, layout);
        Send(run, "TAXI C B RWY 28L");
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28R", "B"));
        return run;
    }
}
