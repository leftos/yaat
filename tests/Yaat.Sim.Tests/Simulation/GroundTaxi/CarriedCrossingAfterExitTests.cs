using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The crossing a TAXI carries over as cleared (7110.65 §3-7-2): leaving a runway, only the bar the aircraft leaves it by;
/// holding short, only the crossing it stands at, and that only for a TAXI typed in a room with an RPO. KOAK, an arrival off 28R at
/// G taxiing C and B back across 28R, and KSFO and KSEA arrivals held between parallel runways.
/// </summary>
public sealed class CarriedCrossingAfterExitTests(ITestOutputHelper output)
{
    private const string Callsign = "ARR1";
    private const string Type = "C172";
    private const string BackAcross = "C B RWY 28L";
    private const int MaxSeconds = 900;

    private sealed record Run(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout);

    /// <summary>The arrival, cleared to land on 28R and told to exit at G, ticked until <paramref name="until"/> holds.</summary>
    private Run? Arrive(Func<Run, bool> until) => ArriveAs(Type, until);

    private Run? ArriveAs(string type, Func<Run, bool> until)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", type, Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        Send(run, "EXIT G");
        TickUntil(run, () => until(run));
        return run;
    }

    private static bool Exiting(Run run) => run.Aircraft.Phases?.CurrentPhase is RunwayExitPhase;

    private static bool Exited(Run run) => run.Aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase;

    /// <summary>On the exit, the nose past 28R's bar on G and the tail still inside it.</summary>
    private static bool NosePastExitBar(Run run)
    {
        double halfLengthFt = AircraftLength.ResolveFt(Type) / 2.0;
        return Exiting(run)
            && TestLayoutNodes
                .RunwayHoldShortsOnTaxiway(run.Layout, "28R", "G")
                .Any(bar => GeoMath.DistanceNm(bar.Position, run.Aircraft.Position) * GeoMath.FeetPerNm < halfLengthFt);
    }

    private static void TickUntil(Run run, Func<bool> done)
    {
        for (int second = 0; (second < MaxSeconds) && !done(); second++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.True(done(), $"not reached in {MaxSeconds} s; phase {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    private CommandResult Send(Run run, string command)
    {
        CommandResult result = run.Engine.SendCommand(run.Aircraft.Callsign, command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
        return result;
    }

    private static List<int> Bars(Run run, string runway, string taxiway) =>
        [.. TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, runway, taxiway).Select(n => n.Id)];

    private HoldingShortPhase TickToHoldShort(Run run)
    {
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase);
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase);
        output.WriteLine($"holding short of {hold.HoldShort.TargetName} at #{hold.HoldShort.NodeId}");
        return hold;
    }

    /// <summary>28R's bar on B on C's side of the runway, the one an aircraft coming off C meets first.</summary>
    private static int NearBarOnB(Run run) =>
        TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, "28R", "B").MaxBy(bar => CentrelineFt(run, "28L", bar.Position))!.Id;

    private static double CentrelineFt(Run run, string runway, LatLon point)
    {
        GroundRunway strip = run.Layout.FindRunway(runway) ?? throw new InvalidOperationException($"no runway {runway}");
        (double lat1, double lon1) = strip.Coordinates[0];
        (double lat2, double lon2) = strip.Coordinates[^1];
        return GeoMath.DistanceToSegmentFt(point, new LatLon(lat1, lon1), new LatLon(lat2, lon2));
    }

    /// <summary>
    /// The first stop is 28R's near bar on B, held until CROSS, which then takes the aircraft across; once clear of 28R after
    /// landing, no part of the way to that stop goes back inside the bar.
    /// </summary>
    private void AssertHeldAtBThenCrosses(Run run)
    {
        bool clear = false;
        double closestFt = double.PositiveInfinity;
        TickUntil(
            run,
            () =>
            {
                double fromCentrelineFt = CentrelineFt(run, "28R", run.Aircraft.Position);
                clear = clear || (fromCentrelineFt > 300.0);
                closestFt = clear ? Math.Min(closestFt, fromCentrelineFt) : closestFt;
                return run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase;
            }
        );
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase);
        output.WriteLine($"holding short of {hold.HoldShort.TargetName} at #{hold.HoldShort.NodeId}, never nearer 28R than {closestFt:F0} ft");
        Assert.Equal(NearBarOnB(run), hold.HoldShort.NodeId);
        Assert.True(closestFt > 200.0, $"came within {closestFt:F0} ft of 28R's centreline before the CROSS");
        for (int second = 0; second < 30; second++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.Same(hold, run.Aircraft.Phases?.CurrentPhase);
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    private static void Tick(Run run, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            run.Engine.TickOneSecond();
        }
    }

    private static string Readback(CommandResult result) => result.PilotReadback?.Speech.Terminal ?? "";

    private static void AssertNoCrossingSaid(CommandResult result)
    {
        Assert.DoesNotContain("cross ", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
    }

    private void AssertNoCrossingCarried(Run run, CommandResult result)
    {
        AssertNoCrossingSaid(result);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        int near = NearBarOnB(run);
        Assert.Contains(route.HoldShortPoints, h => (h.NodeId == near) && !h.IsCleared);
        Assert.DoesNotContain(route.HoldShortPoints, h => (h.NodeId != near) && Bars(run, "28R", "B").Contains(h.NodeId));
        AssertHeldAtBThenCrosses(run);
    }

    [Theory]
    [InlineData("TAXI " + BackAcross)]
    [InlineData("TAXIAUTO 28L")]
    public void AfterExit_TaxiBackAcrossTheRunway_HoldsShortOfIt(string command)
    {
        if (Arrive(Exited) is not { } run)
        {
            return;
        }

        AssertNoCrossingCarried(run, Send(run, command));
    }

    [Fact]
    public void Exiting_NosePastTheBar_TaxiBackAcrossTheRunway_HoldsShortOfIt()
    {
        if (Arrive(NosePastExitBar) is not { } run)
        {
            return;
        }

        AssertNoCrossingCarried(run, Send(run, "TAXI " + BackAcross));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void Exiting_ShortOfTheBar_LeavingBarStaysClearedAndTheLaterCrossingDoesNot(int secondsIntoExit)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Tick(run, secondsIntoExit);
        AssertNoCrossingSaid(Send(run, "TAXI " + BackAcross));
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        List<int> barsOnG = Bars(run, "28R", "G");
        Assert.Contains(route.HoldShortPoints, h => barsOnG.Contains(h.NodeId) && h.IsCleared);

        AssertHeldAtBThenCrosses(run);
    }

    /// <summary>The TAXI given as the exit starts and again while the aircraft is still getting clear of 28R behind G's bar.</summary>
    [Theory]
    [InlineData(22)]
    [InlineData(40)]
    public void TaxiRepeatedWhileGettingClear_HoldsShortOfTheLaterCrossing(int secondsAfterFirst)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, "TAXI " + BackAcross);
        Tick(run, secondsAfterFirst);
        output.WriteLine($"repeated in {run.Aircraft.Phases?.CurrentPhase?.Name}");

        AssertNoCrossingCarried(run, Send(run, "TAXI " + BackAcross));
    }

    /// <summary>RTAXI takes only an aircraft that holds a taxi route, so the TAXI comes first.</summary>
    [Fact]
    public void AfterExit_RtaxiOfTheRouteBackAcross_HoldsShortOfTheRunway()
    {
        if (Arrive(Exited) is not { } run)
        {
            return;
        }

        Send(run, "TAXI " + BackAcross);

        AssertNoCrossingCarried(run, Send(run, "RTAXI " + BackAcross));
    }

    [Fact]
    public void OnTheRollout_StoredTaxi_HoldsShortOfTheLaterCrossing()
    {
        if (
            Arrive(run => run.Aircraft.IsOnGround && (run.Aircraft.GroundSpeed < 60) && run.Aircraft.Phases?.CurrentPhase is LandingPhase)
            is not { } run
        )
        {
            return;
        }

        CommandResult result = Send(run, "TAXI G " + BackAcross);
        Assert.DoesNotContain("cross 28R", result.Message, StringComparison.OrdinalIgnoreCase);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Phases?.TaxiRoute);
        List<int> barsOnB = Bars(run, "28R", "B");
        Assert.DoesNotContain(route.HoldShortPoints, h => barsOnB.Contains(h.NodeId) && h.IsCleared);

        AssertHeldAtBThenCrosses(run);
    }

    /// <summary>SFO: KOAK has no runway crossing 28L or 28R, so no LAHSO hold there.</summary>
    [Fact]
    public void AtLahsoHold_StoredTaxi_ClearsNoCrossingOfTheRunwayButTheLeavingBar()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "E75L", Callsign, 1.0) is not { } spawned)
        {
            return;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        Send(run, "LAHSO 1L");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is RunwayHoldingPhase && (run.Aircraft.GroundSpeed < 0.5));

        CommandResult result = Send(run, "TAXI E");

        Assert.DoesNotContain("cross 28R", result.Message, StringComparison.OrdinalIgnoreCase);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Phases?.TaxiRoute);
        var landed = RunwayIdentifier.Parse("28R");
        Assert.All(
            route.HoldShortPoints.Where(h => h.IsCleared && (h.TargetName is { } name) && RunwayIdentifier.Parse(name).Overlaps(landed)),
            h => Assert.Contains(route.Segments, s => (s.ToNodeId == h.NodeId) && HoldShortAnnotator.IsBarLeavingRunway(run.Layout, s))
        );
    }

    /// <summary>A C172 from JSX1, holding short of 28R on B.</summary>
    private Run? HoldingAt28ROnB()
    {
        if (AtJsx1() is not { } run)
        {
            return null;
        }

        Send(run, "TAXI " + BackAcross);
        HoldingShortPhase hold = TickToHoldShort(run);
        Assert.Contains(hold.HoldShort.NodeId, Bars(run, "28R", "B"));
        return run;
    }

    private Run? AtJsx1()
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
                ScenarioId = "test-carried-crossing",
                ScenarioName = "Carried crossing",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        aircraft.AircraftType = Type;
        return new Run(engine, aircraft, layout);
    }

    [Fact]
    public void HoldingShort_TaxiStraightAcross_CarriesTheHeldCrossing()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        HoldingShortPhase hold = TickToHoldShort(run);
        Assert.Contains(hold.HoldShort.NodeId, Bars(run, "28L", "B"));

        CommandResult result = Send(run, "TAXI B W RWY 30");

        Assert.Contains("cross 28L", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
        List<int> barsOnB = Bars(run, "28L", "B");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase next && !barsOnB.Contains(next.HoldShort.NodeId));
    }

    /// <summary>
    /// The only route from B's bar to G's turns about on B, which no aircraft does from rest at a hold line, so the claim is
    /// on the route's bar: the hold short of 28R at G, uncleared and unread.
    /// </summary>
    [Fact]
    public void HoldingShort_TaxiToAnotherBarOfTheSameRunway_HoldsShortThere()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        CommandResult result = Send(run, "TAXI C G RWY 28L");

        Assert.DoesNotContain("cross 28R", result.Message, StringComparison.OrdinalIgnoreCase);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint crossing = route.HoldShortPoints.First(h => h.Reason == HoldShortReason.RunwayCrossing);
        Assert.Contains(crossing.NodeId, Bars(run, "28R", "G"));
        Assert.False(crossing.IsCleared, $"28R's bar #{crossing.NodeId} on G was carried as cleared");
    }

    /// <summary>
    /// The TAXI across 28R to an aircraft holding short of it leaves it held at the bar, saying hold short and no crossing, until a
    /// CROSS takes it over.
    /// </summary>
    private void AssertStaysHeldUntilCross(Run run, CommandResult result)
    {
        AssertNoCrossingSaid(result);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        int near = NearBarOnB(run);
        Assert.Contains(route.HoldShortPoints, h => (h.NodeId == near) && !h.IsCleared);
        Tick(run, 40);
        Assert.Equal(near, Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase).HoldShort.NodeId);
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    [Fact]
    public void HoldingShort_InASoloSession_TaxiAcross_StaysHeldUntilCross()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = true;

        CommandResult result = Send(run, "TAXI B RWY 28L");
        output.WriteLine($"readback: {Readback(result)}");

        Assert.Contains("short", Readback(result), StringComparison.OrdinalIgnoreCase);
        AssertStaysHeldUntilCross(run, result);
    }

    [Fact]
    public void HoldingShort_TaxiAcrossFromAnAiController_StaysHeldUntilCross()
    {
        if ((HoldingAt28ROnB() is not { } run) || (TestArtccConfig.LoadZoa() is not { } zoa))
        {
            return;
        }

        CommandResult result = run.Engine.DispatchAiCommand(TestAiPositions.OakGround(zoa), Callsign, "TAXI B RWY 28L");
        output.WriteLine($"AI TAXI: success={result.Success} message={result.Message}");
        Assert.True(result.Success, result.Message);

        AssertStaysHeldUntilCross(run, result);
    }

    /// <summary>In a solo session a CROSS given just before the TAXI, and not yet acted on, is the student's own clearance: it stands.</summary>
    [Fact]
    public void HoldingShort_InASoloSession_CrossThenTaxi_KeepsTheCrossing()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = true;
        Send(run, "CROSS 28R");

        Send(run, "TAXI B RWY 28L");

        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(route.HoldShortPoints, h => (h.NodeId == NearBarOnB(run)) && h.IsCleared);
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    /// <summary>How far (ft) the aircraft's centre is from the nearer of 28R's bars on <paramref name="taxiway"/>.</summary>
    private static double FromBarFt(Run run, string taxiway) =>
        TestLayoutNodes
            .RunwayHoldShortsOnTaxiway(run.Layout, "28R", taxiway)
            .Min(bar => GeoMath.DistanceNm(bar.Position, run.Aircraft.Position) * GeoMath.FeetPerNm);

    private void WriteState(Run run, string taxiway) =>
        output.WriteLine(
            $"{run.Aircraft.Phases?.CurrentPhase?.Name}: {FromBarFt(run, taxiway):F1} ft from {taxiway}'s bar, "
                + $"{CentrelineFt(run, "28R", run.Aircraft.Position):F1} ft from 28R's centreline, "
                + $"{CentrelineFt(run, "28L", run.Aircraft.Position):F1} ft from 28L's"
        );

    private void WriteBars(Run run) =>
        output.WriteLine(
            "bars: "
                + string.Join(
                    ", ",
                    run.Aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.Select(h => $"#{h.NodeId} {h.TargetName} {h.Reason} cleared={h.IsCleared}")
                )
        );

    private static void AssertCrossingSaid(CommandResult result)
    {
        Assert.Contains("(cross 28R/10L)", result.Message, StringComparison.Ordinal);
        Assert.Contains("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Taxiing off 28R at G (a B738 makes the turn at J), the centre at the exit's bar and the tail still inside it, a TAXI back over
    /// 28R is a new crossing: the bar is not cleared, and the aircraft holds short there until a CROSS, in a room with an RPO and in a
    /// solo session.
    /// </summary>
    [Theory]
    [InlineData("C172", "G", false)]
    [InlineData("C172", "G", true)]
    [InlineData("B738", "J", false)]
    [InlineData("B738", "J", true)]
    public void TailStillInsideTheBarLeftBy_TaxiBackOverTheRunway_HoldsShortThere(string type, string exit, bool solo)
    {
        if (ArriveAs(type, Exiting) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, $"TAXI {exit} C B");
        TickUntil(run, () => (run.Aircraft.Phases?.CurrentPhase is TaxiingPhase) && (FromBarFt(run, exit) < 15.0));
        WriteState(run, exit);

        CommandResult result = Send(run, $"TAXI {exit} RWY 28L");
        WriteBars(run);

        AssertNoCrossingSaid(result);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint first = route.HoldShortPoints.First(h => h.Reason == HoldShortReason.RunwayCrossing);
        Assert.Contains(first.NodeId, Bars(run, "28R", exit));
        Assert.False(first.IsCleared, $"28R's bar #{first.NodeId} on {exit} was cleared for a new crossing");
        Assert.Equal(first.NodeId, TickToHoldShort(run).HoldShort.NodeId);
        WriteState(run, exit);
        Assert.True(CentrelineFt(run, "28R", run.Aircraft.Position) > 100.0, "held on the runway");
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    /// <summary>A crossing under way is said whenever the TAXI is given again during it, whoever cleared it.</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(12, false)]
    [InlineData(16, false)]
    [InlineData(12, true)]
    public void Crossing_TaxiRepeated_SaysTheCrossingUnderWay(int secondsIntoCrossing, bool solo)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        Tick(run, secondsIntoCrossing);
        WriteState(run, "B");

        CommandResult result = Send(run, "TAXI B RWY 28L");
        output.WriteLine($"readback: {Readback(result)}");
        WriteBars(run);

        AssertCrossingSaid(result);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        List<int> barsOnB = Bars(run, "28R", "B");
        Assert.Contains(route.HoldShortPoints, h => barsOnB.Contains(h.NodeId) && h.IsCleared);
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28L", "B"));
    }

    /// <summary>
    /// Exiting 28R on G's side, a TAXI that leaves the runway by the bar across it goes over the runway, so the crossing is said.
    /// </summary>
    [Theory]
    [InlineData(14, false)]
    [InlineData(20, false)]
    [InlineData(28, false)]
    [InlineData(20, true)]
    public void Exiting_TaxiOverTheRunwayToTheFarBar_SaysTheCrossing(int secondsIntoExit, bool solo)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        Tick(run, secondsIntoExit);
        WriteState(run, "G");

        CommandResult result = Send(run, "TAXI G RWY 28L");
        output.WriteLine($"readback: {Readback(result)}");
        WriteBars(run);

        AssertCrossingSaid(result);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        Assert.True(route.HoldShortPoints.First(h => h.Reason == HoldShortReason.RunwayCrossing).IsCleared, "the leaving bar was not cleared");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HoldingShort_TaxiAuto_ReadsBackOnlyACrossingItCarries(bool solo)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;

        CommandResult result = Send(run, "TAXIAUTO 28L");
        output.WriteLine($"readback: {Readback(result)}");

        if (solo)
        {
            AssertNoCrossingSaid(result);
            Assert.Null(result.PilotReadback);
            return;
        }

        AssertCrossingSaid(result);
        Assert.Equal(CanonicalCommandType.TaxiAuto, result.PilotReadback!.Command);
    }

    /// <summary>
    /// A crossing is read back once in the whole transmission, whether the TAXI carries it, a CROSS beside it gives it, or both.
    /// </summary>
    [Theory]
    [InlineData("TAXIAUTO 28L", false)]
    [InlineData("TAXIAUTO 28L, CROSS 28R", false)]
    [InlineData("CROSS 28R, TAXIAUTO 28L", false)]
    [InlineData("TAXIAUTO 28L, CROSS 28R", true)]
    [InlineData("TAXI B RWY 28L, CROSS 28R", false)]
    public void HoldingShort_TaxiAcross_ReadsTheCrossingBackOnce(string command, bool solo)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        CompoundCommand compound = Assert.IsType<CompoundCommand>(CommandParser.ParseCompound(command).Value);

        // Dispatched as parsed here, since the readback covers a command by its instance.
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
        output.WriteLine($"readback: {readback.Terminal}");
        Assert.Equal(2, readback.Terminal.Split("cross ", StringSplitOptions.None).Length);
        Assert.Equal(2, readback.Tts.Split("cross ", StringSplitOptions.None).Length);
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    private static List<string> CollectCrossingLines(Run run)
    {
        var lines = new List<string>();
        run.Engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Message.Contains("] cross ", StringComparison.Ordinal))
            {
                lines.Add(entry.Message);
            }
        };
        return lines;
    }

    /// <summary>
    /// A TAXI that fires later, at the hold short, names the crossing it carries on the terminal once; one that carries none, as in
    /// a solo session, prints no such line.
    /// </summary>
    [Theory]
    [InlineData("WAIT 3 TAXI B RWY 28L", 0, false, 1)]
    [InlineData("WAIT 3 TAXIAUTO 28L", 0, false, 1)]
    [InlineData("WAIT 3 TAXI B RWY 28L, CROSS 28L", 0, false, 1)]
    [InlineData("WAIT 3 SQ 1234, TAXI B RWY 28L", 0, false, 1)]
    [InlineData("TAXI B RWY 28L", 3, false, 1)]
    [InlineData("WAIT 3 TAXI B RWY 28L", 0, true, 0)]
    public void HoldingShort_DelayedTaxiAcross_NamesTheCrossingWhenItFires(string command, int reactionDelaySeconds, bool solo, int lineCount)
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = solo;
        run.Engine.Scenario.CommandRunDelayMinSeconds = reactionDelaySeconds;
        run.Engine.Scenario.CommandRunDelayMaxSeconds = reactionDelaySeconds;
        run.Engine.World.ReactionDelayRng = new SerializableRandom(42);
        List<string> lines = CollectCrossingLines(run);

        Send(run, command);
        Assert.Empty(lines);
        Assert.NotEmpty(run.Aircraft.DeferredDispatches);
        TickUntil(run, () => run.Aircraft.DeferredDispatches.Count == 0);
        Tick(run, 2);

        Assert.Equal(Enumerable.Repeat("[Deferred] cross 28R/10L", lineCount), lines);
    }

    /// <summary>A TAXI queued behind another fires at the hold short the first one ends at, and names the crossing it carries.</summary>
    [Fact]
    public void QueuedTaxiAcross_NamesTheCrossingWhenItFires()
    {
        if (AtJsx1() is not { } run)
        {
            return;
        }

        List<string> lines = CollectCrossingLines(run);
        Send(run, "TAXI " + BackAcross + "; TAXI B RWY 28L");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);

        Assert.Equal("[Deferred] cross 28R/10L", Assert.Single(lines));
    }

    /// <summary>A scenario preset's TAXI, given at the hold short, names the crossing it carries.</summary>
    [Fact]
    public void HoldingShort_PresetTaxiAcross_NamesTheCrossing()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        List<string> lines = CollectCrossingLines(run);
        SimScenarioState scenario = run.Engine.Scenario!;
        scenario.PresetQueue.Add(
            new ScheduledPreset
            {
                Callsign = Callsign,
                Command = "TAXI B RWY 28L",
                FireAtSeconds = (int)scenario.ElapsedSeconds + 2,
            }
        );
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);

        Assert.Equal("[Preset] cross 28R/10L", Assert.Single(lines));
    }

    /// <summary>A distance wait that runs out during the crossing fires a TAXI that carries the crossing under way.</summary>
    [Fact]
    public void Crossing_DistanceDelayedTaxi_NamesTheCrossingWhenItFires()
    {
        if (HoldingAt28ROnB() is not { } run)
        {
            return;
        }

        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        List<string> lines = CollectCrossingLines(run);
        Send(run, "WAITD 0.01 TAXI B RWY 28L");
        TickUntil(run, () => run.Aircraft.DeferredDispatches.Count == 0);

        Assert.Equal("[Deferred] cross 28R/10L", Assert.Single(lines));
    }

    /// <summary>
    /// An arrival that clears the runway between two parallels and is taxied over the next one holds at that runway's near bar, and
    /// the same TAXI given again there, in a room with an RPO, clears that crossing and says so. KSFO H crosses 19R with no node on
    /// the centreline and bars at unequal distances from it.
    /// </summary>
    [Theory]
    [InlineData("SFO", "19L", "EXIT H", "TAXIAUTO @D8", "19R", "H")]
    [InlineData("SFO", "28L", "ER Q", "TAXIAUTO @SBE8", "28R", "Q")]
    [InlineData("SEA", "34R", "EL D", "TAXIAUTO @N15", "34R", "D")]
    public void BetweenParallels_TaxiOverTheNext_HoldsAtTheNearBarThenCarriesIt(
        string airport,
        string landing,
        string exit,
        string taxi,
        string crossed,
        string taxiway
    )
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand(airport, landing, "B738", Callsign, 1.0) is not { } spawned)
        {
            return;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        Send(run, exit);
        TickUntil(run, () => Exited(run));
        LatLon exited = run.Aircraft.Position;
        int near = TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, crossed, taxiway).MinBy(bar => GeoMath.DistanceNm(bar.Position, exited))!.Id;

        AssertNoCrossingSaid(Send(run, taxi));
        HoldingShortPhase hold = TickToHoldShort(run);
        Assert.Equal(near, hold.HoldShort.NodeId);
        Assert.True(hold.HoldShort.TargetName is { } name && RunwayIdentifier.Parse(name).Contains(crossed));

        CommandResult again = Send(run, taxi);
        Assert.Contains("(cross ", again.Message, StringComparison.OrdinalIgnoreCase);
        TickUntil(
            run,
            () =>
            {
                Assert.False(run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase, "held again after the TAXI cleared the crossing");
                return run.Aircraft.Phases?.CurrentPhase is AtParkingPhase;
            }
        );
    }

    /// <summary>
    /// How far (ft) the part of the aircraft nearest 28R's centreline is outside 28R's hold line on G on that part's side of the
    /// runway; negative while any part of it is inside the lines.
    /// </summary>
    private static double OutsideLinesOnGFt(Run run)
    {
        double halfLengthNm = AircraftLength.ResolveFt(Type) / 2.0 / GeoMath.FeetPerNm;
        AircraftState aircraft = run.Aircraft;
        List<GroundNode> lines = TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, "28R", "G");
        return new[] { aircraft.TrueHeading, aircraft.TrueHeading.ToReciprocal() }
            .Select(toEnd => GeoMath.ProjectPoint(aircraft.Position, toEnd, halfLengthNm))
            .Min(end =>
                CentrelineFt(run, "28R", end) - CentrelineFt(run, "28R", lines.MinBy(line => GeoMath.DistanceNm(line.Position, end))!.Position)
            );
    }

    private static Run Restored(Run run)
    {
        string json = JsonSerializer.Serialize(run.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        run.Engine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState restored = run.Engine.World.GetSnapshot().Single(a => a.Callsign == Callsign);
        Assert.NotSame(run.Aircraft, restored);
        return run with { Aircraft = restored };
    }

    /// <summary>Ticks the aircraft out over 28R's line on G, all of it, failing when it stops with a part inside the lines.</summary>
    private static void TickOutOverTheLine(Run run) =>
        TickUntil(
            run,
            () =>
            {
                bool outside = OutsideLinesOnGFt(run) >= 0.0;
                Assert.True(outside || (run.Aircraft.GroundSpeed > 0.5), $"stopped {-OutsideLinesOnGFt(run):F0} ft inside 28R's line on the way out");
                return outside;
            }
        );

    /// <summary>The next hold is short of 28R at its line on G, with all of the aircraft outside the line.</summary>
    private HoldingShortPhase AssertHoldsShortOnTheWayBack(Run run)
    {
        HoldingShortPhase hold = TickToHoldShort(run);
        double outsideFt = OutsideLinesOnGFt(run);
        output.WriteLine($"held {outsideFt:F1} ft outside the line");
        Assert.Contains(hold.HoldShort.NodeId, Bars(run, "28R", "G"));
        Assert.True(outsideFt > -1.0, $"held with {-outsideFt:F1} ft of it inside 28R's line");
        return hold;
    }

    /// <summary>
    /// The TAXI back over the line given at every whole second of the exit, alone or again after one given as the exit starts: the
    /// aircraft never stops on the way out and always holds short on the way back.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TaxiBackOverTheLine_GivenAtAnySecondOfTheExit_HoldsShortOnTheWayBack(bool alsoAtTheStart)
    {
        List<string> failures = [];
        int second = 0;
        for (bool clearOfTheLine = false; !clearOfTheLine; second++)
        {
            if (Arrive(Exiting) is not { } run)
            {
                return;
            }

            if (alsoAtTheStart)
            {
                Send(run, "TAXI C G RWY 28L");
            }

            Tick(run, second);
            clearOfTheLine = OutsideLinesOnGFt(run) >= 0.0;
            string at = $"{second} s, {run.Aircraft.Phases?.CurrentPhase?.Name}";
            output.WriteLine(at);
            Exception? failure = Record.Exception(() =>
            {
                AssertNoCrossingSaid(Send(run, "TAXI C G RWY 28L"));
                TickOutOverTheLine(run);
                AssertHoldsShortOnTheWayBack(run);
            });
            if (failure is not null)
            {
                failures.Add($"{at}: {failure.Message}");
            }
        }

        Assert.True(second > 10, $"the exit took only {second} s");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// A CROSS given before the line, or between its two passes, takes the aircraft over 28R once with no stop at the line or past it.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CrossGivenAheadOfTheWayBack_CrossesOnceWithoutStopping(bool betweenPasses, bool restoredBeforeTheLine)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, "TAXI C G RWY 28L");
        Tick(run, 5);
        if (betweenPasses)
        {
            TickOutOverTheLine(run);
        }

        CommandResult cross = Send(run, "CROSS 28R");
        output.WriteLine($"readback: {Readback(cross)}");
        Assert.StartsWith("cross runway 28R, continue taxi via ", Readback(cross), StringComparison.Ordinal);
        Assert.EndsWith("G, hold short of runway 28L", Readback(cross), StringComparison.Ordinal);
        run = restoredBeforeTheLine ? Restored(run) : run;

        int crossings = 0;
        bool wasCrossing = false;
        TickUntil(
            run,
            () =>
            {
                bool crossing = run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase;
                crossings += (crossing && !wasCrossing) ? 1 : 0;
                wasCrossing = crossing;
                bool holding = run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase;
                Assert.True(holding || (run.Aircraft.GroundSpeed > 0.5), $"stopped in {run.Aircraft.Phases?.CurrentPhase?.Name}");
                return holding;
            }
        );
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28L", "G"));
        Assert.Equal(1, crossings);
    }

    /// <summary>
    /// The TAXI's readback names the taxiways up to the first line that binds and the hold short there; a route that passes each
    /// line once reads the same as ever.
    /// </summary>
    [Theory]
    [InlineData(false, "TAXI C G RWY 28L", "runway 28L, taxi via G C G, hold short of runway 28R")]
    [InlineData(true, "TAXI C G RWY 28L", "runway 28L, taxi via G C G, hold short of runway 28R")]
    [InlineData(false, "TAXI C B RWY 28L", "runway 28L, taxi via C B, hold short of runway 28R")]
    [InlineData(true, "TAXI C B RWY 28L", "runway 28L, taxi via C B, hold short of runway 28R")]
    public void TaxiReadback_ReadsToTheFirstLineThatBinds(bool afterExit, string taxi, string expected)
    {
        if (Arrive(afterExit ? Exited : Exiting) is not { } run)
        {
            return;
        }

        Assert.Equal(expected, Readback(Send(run, taxi)));
    }

    /// <summary>
    /// The TAXI leads back over the line the aircraft leaves 28R by: it goes out over that line without stopping, then holds short
    /// there on the way back, all of it outside the line, until a CROSS.
    /// </summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void TaxiBackOverTheLineItLeavesBy_GoesOutThenHoldsShortThere(bool afterExit, bool repeated, bool restoredBetweenPasses)
    {
        if (Arrive(afterExit ? Exited : Exiting) is not { } run)
        {
            return;
        }

        AssertNoCrossingSaid(Send(run, "TAXI C G RWY 28L"));
        if (repeated)
        {
            Tick(run, 5);
            AssertNoCrossingSaid(Send(run, "TAXI C G RWY 28L"));
        }

        WriteBars(run);
        TickOutOverTheLine(run);
        run = restoredBetweenPasses ? Restored(run) : run;

        HoldingShortPhase hold = AssertHoldsShortOnTheWayBack(run);
        Tick(run, 30);
        Assert.Same(hold, run.Aircraft.Phases?.CurrentPhase);

        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28L", "G"));
    }

    /// <summary>Getting clear of 28R on one TAXI, a second one that leads back over it never stops the aircraft between the lines.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void SecondTaxiWhileGettingClear_NeverStopsInsideTheLines(int secondsAfterFirst)
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Tick(run, 20);
        Send(run, "TAXI " + BackAcross);
        WriteBars(run);
        Tick(run, secondsAfterFirst);
        WriteState(run, "G");

        Send(run, "TAXI G RWY 28L");
        WriteBars(run);
        TickUntil(
            run,
            () =>
            {
                Assert.True(
                    (run.Aircraft.GroundSpeed > 0.5) || (OutsideLinesOnGFt(run) > -1.0),
                    $"stopped {-OutsideLinesOnGFt(run):F0} ft inside 28R's lines in {run.Aircraft.Phases?.CurrentPhase?.Name}"
                );
                return run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase;
            }
        );
        WriteState(run, "G");
    }
}
