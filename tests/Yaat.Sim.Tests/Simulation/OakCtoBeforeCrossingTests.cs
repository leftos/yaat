using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Situation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A takeoff clearance given while the taxi route to the departure runway still has a runway to cross (7110.65 3-9-10.d):
/// N45912 at OAK, whose `TAXI D J RWY 28L` crosses 28R.
///
/// Recording: S1-OAK-P (A) | S1 Rating Practical Exam (shared with <see cref="OakCtoAtTaxiwayHoldShortTests"/>).
/// </summary>
public class OakCtoBeforeCrossingTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    private const string TaxiAcross28R = "TAXI D J RWY 28L";

    private const string FindingTitle = "Takeoff clearance with a runway still to cross";

    /// <summary>Long enough that a finding re-sampled by the second clearance would cost exposure points.</summary>
    private const int SecondsBetweenClearances = 20;

    private const string Warning28R =
        "runway 28R still to cross — takeoff clearance is issued only after every runway on the taxi route is crossed (7110.65 3-9-10.d)";

    [Fact]
    public void RunwaysStillToCross_TaxiingTowardACrossing_Names28R()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));

        Assert.Equal(["28R"], ToCross(engine, "28L"));
    }

    [Fact]
    public void RunwaysStillToCross_CrossingClearedButNotFlown_StillNames28R()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));
        Assert.True(engine.SendCommand(Callsign, "CROSS 28R").Success);

        Assert.Equal(["28R"], ToCross(engine, "28L"));
    }

    [Fact]
    public void RunwaysStillToCross_HeldShortOf28R_Names28R()
    {
        SimulationEngine engine = WestFlow(EngineHeldAtTheCrossing());

        Assert.Equal(["28R"], ToCross(engine, "28L"));
    }

    [Fact]
    public void RunwaysStillToCross_CrossingUnderWayAndThenDone_Names28RThenNothing()
    {
        SimulationEngine engine = WestFlow(EngineHeldAtTheCrossing());
        Assert.True(engine.SendCommand(Callsign, "CROSS 28R").Success);

        TickUntil(engine, a => a.Phases?.CurrentPhase is CrossingRunwayPhase, TaxiToHoldLimitSeconds, "crossing 28R");
        Assert.Equal(["28R"], ToCross(engine, "28L"));

        TickUntil(engine, a => a.Phases?.CurrentPhase is not CrossingRunwayPhase, TaxiToHoldLimitSeconds, "across 28R");
        Assert.Empty(ToCross(engine, "28L"));
    }

    [Fact]
    public void RunwaysStillToCross_HeldShortOfTheDepartureRunway_IsEmpty()
    {
        SimulationEngine engine = EngineHeldAtTheCrossing();

        Assert.Empty(ToCross(engine, "28R"));
    }

    [Fact]
    public void RunwaysStillToCross_HeldShortOfTheDepartureRunwayWithAnotherAhead_IsEmpty()
    {
        SimulationEngine engine = EngineHeldShortWithASecondCrossingAhead();

        Assert.Empty(ToCross(engine, "28R"));
    }

    [Fact]
    public void Cto_ForPatternTrafficOnTheOtherRunway_AtAnIntersectionDeparture_DoesNotWarn()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing("TAXI D J HS 28R"));
        Send(engine, "RWY 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is HoldingShortPhase, TaxiToHoldLimitSeconds, "holding short of 28R");

        AircraftState aircraft = Send(engine, "CTO MLT 28L");

        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Cto_LinedUpWithACrossingFurtherOnTheOldRoute_DoesNotWarn()
    {
        SimulationEngine engine = WestFlow(EngineHeldShortWithASecondCrossingAhead());
        Send(engine, "LUAW 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up and waiting");

        AircraftState aircraft = Send(engine, "CTO");

        AssertNotWarned(aircraft);
    }

    [Fact]
    public void RunwaysStillToCross_RouteWithNoCrossing_IsEmpty()
    {
        SimulationEngine engine = EngineTaxiing("TAXI D C B RWY 28R");

        Assert.Empty(ToCross(engine, "28R"));
    }

    [Fact]
    public void Cto_TaxiingTowardACrossing_IsStoredAndWarnsTheRpo()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));

        AircraftState aircraft = Send(engine, "CTO");

        Assert.Equal(ClearanceType.ClearedForTakeoff, aircraft.Phases?.DepartureClearance?.Type);
        Assert.Single(aircraft.PendingWarnings, w => w == Warning28R);
    }

    [Fact]
    public void Warning_WithTwoRunways_NamesBoth()
    {
        Assert.Equal(
            "runways 28R, 28L still to cross — takeoff clearance is issued only after every runway on the taxi route is crossed (7110.65 3-9-10.d)",
            SimulationEngine.TakeoffBeforeCrossingWarning(["28R", "28L"])
        );
    }

    [Theory]
    [InlineData("WAIT 30 CTO")]
    [InlineData("CTO 28L")]
    public void Cto_OtherFormsWithACrossingAhead_Warn(string command)
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));

        AircraftState aircraft = Send(engine, command);

        Assert.Single(aircraft.PendingWarnings, w => w == Warning28R);
    }

    [Theory]
    [InlineData("TAXI D J RWY 28L, CTO")]
    [InlineData("TAXI D J RWY 28L; CTO")]
    [InlineData("TAXI D J RWY 28L CROSS 28R, CTO")]
    public void Cto_InTheTaxiTransmission_Warns(string command)
    {
        SimulationEngine engine = EngineTaxiing(command);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;

        Assert.Single(aircraft.PendingWarnings, w => w.Contains("still to cross", StringComparison.Ordinal));
    }

    [Fact]
    public void Cto_AfterACrossSentEarlierAndNotFlown_Warns()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));
        Send(engine, "CROSS 28R");

        AircraftState aircraft = Send(engine, "CTO");

        Assert.Single(aircraft.PendingWarnings, w => w == Warning28R);
    }

    [Theory]
    [InlineData("CROSS 28R, CTO 28L")]
    [InlineData("CROSS 28R; CTO 28L")]
    [InlineData("CROSS 10L, CTO 28L")]
    [InlineData("CROSS, CTO 28L")]
    [InlineData("CTO 28R")]
    public void Cto_AtTheCrossingHold_WithNothingLeftToJudge_DoesNotWarn(string command)
    {
        SimulationEngine engine = WestFlow(EngineHeldAtTheCrossing());

        AircraftState aircraft = Send(engine, command);

        AssertNotWarned(aircraft);
    }

    [Theory]
    [InlineData("LUAW")]
    [InlineData("AT J CTO")]
    public void LuawAndConditionalCto_DoNotWarn(string command)
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));

        AircraftState aircraft = Send(engine, command);

        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Cto_AfterTheCrossingIsDone_DoesNotWarn()
    {
        SimulationEngine engine = WestFlow(EngineHeldAtTheCrossing());
        Send(engine, "CROSS 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is CrossingRunwayPhase, TaxiToHoldLimitSeconds, "crossing 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is not CrossingRunwayPhase, TaxiToHoldLimitSeconds, "across 28R");

        AircraftState aircraft = Send(engine, "CTO");

        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Cto_FromAnAiController_DoesNotWarn()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));

        CommandResult result = engine.DispatchAiCommand(TestAiPositions.OakTower(TestArtccConfig.LoadZoa()!), Callsign, "CTO");

        Assert.True(result.Success, result.Message);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.NotNull(aircraft.Phases?.DepartureClearance);
        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Cto_FromAPreset_DoesNotWarn()
    {
        SimulationEngine engine = WestFlow(EngineTaxiing(TaxiAcross28R));
        AircraftState aircraft = engine.FindAircraft(Callsign)!;

        engine.DispatchPresetCommands(new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = "CTO" }] });

        Assert.NotNull(aircraft.Phases?.DepartureClearance);
        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Solo_CtoTwiceWithACrossingAhead_IsOneFindingAndNoAmberLine()
    {
        SimulationEngine engine = Solo(WestFlow(EngineTaxiing(TaxiAcross28R)));

        AircraftState aircraft = Send(engine, "CTO");
        for (int t = 0; t < SecondsBetweenClearances; t++)
        {
            engine.TickOneSecond();
        }

        Send(engine, "CTO");

        SoloTrainingReportData report = Report(engine, aircraft);
        SoloTrainingEvent finding = Assert.Single(report.Timeline, e => e.Title == FindingTitle);
        Assert.Equal(SoloTrainingEventCategory.RunwayWake, finding.Category);
        Assert.Equal(SoloTrainingEventSeverity.Warning, finding.Severity);
        Assert.Equal("7110.65 3-9-10.d", finding.RuleReference);
        Assert.Equal("28R", finding.RunwayId);
        Assert.Contains("28R", finding.Description);
        Assert.Equal([Callsign], finding.Callsigns);
        Assert.Single(report.Timeline);
        Assert.Equal(6, Assert.Single(report.ScoreBuckets, b => b.Name == "Runway / Wake").PointsLost);
        AssertNotWarned(aircraft);
    }

    [Fact]
    public void Solo_CtoFromSomeoneElseThanTheStudent_IsNoFinding()
    {
        SimulationEngine engine = Solo(WestFlow(EngineTaxiing(TaxiAcross28R)));

        ActionOutcome outcome = engine.Actions.Issue(
            new ActionInput(Callsign, "CTO", SimulationEngine.LocalConnectionId, Initials: "", Baked: null) { IssuedByStudent = false }
        );

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        AssertNoFinding(engine, engine.FindAircraft(Callsign)!);
    }

    [Fact]
    public void Solo_CtoFromAnAiController_IsNoFinding()
    {
        SimulationEngine engine = Solo(WestFlow(EngineTaxiing(TaxiAcross28R)));

        CommandResult result = engine.DispatchAiCommand(TestAiPositions.OakTower(TestArtccConfig.LoadZoa()!), Callsign, "CTO");

        Assert.True(result.Success, result.Message);
        AssertNoFinding(engine, engine.FindAircraft(Callsign)!);
    }

    [Fact]
    public void Solo_CrossInTheSameTransmission_IsNoFinding()
    {
        SimulationEngine engine = Solo(WestFlow(EngineHeldAtTheCrossing()));

        AircraftState aircraft = Send(engine, "CROSS 28R, CTO 28L");

        AssertNoFinding(engine, aircraft);
    }

    [Fact]
    public void Solo_Luaw_IsNoFinding()
    {
        SimulationEngine engine = Solo(WestFlow(EngineTaxiing(TaxiAcross28R)));

        AircraftState aircraft = Send(engine, "LUAW");

        AssertNoFinding(engine, aircraft);
    }

    private static SimulationEngine Solo(SimulationEngine engine)
    {
        engine.Scenario!.SoloTrainingMode = true;
        return engine;
    }

    private static SoloTrainingReportData Report(SimulationEngine engine, AircraftState aircraft)
    {
        double elapsed = engine.Scenario!.ElapsedSeconds;
        return engine.SoloTrainingEvaluator.BuildReport(
            soloTrainingMode: true,
            elapsed,
            engine.ApproachEvaluator.BuildReport(elapsed),
            new AircraftDebriefContext([aircraft], [], null)
        );
    }

    private static void AssertNoFinding(SimulationEngine engine, AircraftState aircraft)
    {
        Assert.DoesNotContain(Report(engine, aircraft).Timeline, e => e.Title == FindingTitle);
        AssertNotWarned(aircraft);
    }

    private static void AssertNotWarned(AircraftState aircraft) =>
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("still to cross", StringComparison.Ordinal));

    private AircraftState Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        Output.WriteLine($"[{command}] success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
        return engine.FindAircraft(Callsign)!;
    }

    /// <summary>The room's active runways in the west flow, so the crossed runway is named by its 28R end.</summary>
    private static SimulationEngine WestFlow(SimulationEngine engine)
    {
        engine.Scenario!.ActiveRunways = ActiveRunways.Empty.With(
            "OAK",
            [new ActiveRunway("28R", ActiveRunwayUse.Departure), new ActiveRunway("28L", ActiveRunwayUse.Departure)]
        );
        return engine;
    }

    private SimulationEngine EngineHeldAtTheCrossing() => EngineHoldingShortOfRunway(TaxiAcross28R, HoldShortReason.RunwayCrossing);

    /// <summary>Held short of 28R on the way to runway 30, with the crossing of 28L still further along the route.</summary>
    private SimulationEngine EngineHeldShortWithASecondCrossingAhead()
    {
        SimulationEngine engine = EngineAtJsx1();
        Send(engine, "RWY 30 TAXI C B W");
        TickUntil(engine, a => a.Phases?.CurrentPhase is HoldingShortPhase, TaxiToHoldLimitSeconds, "holding short of 28R");
        LogRoute("held with a second crossing", engine.FindAircraft(Callsign)!.Ground.AssignedTaxiRoute);
        return engine;
    }

    /// <summary>A C700 parked at JSX1 under N45912's callsign, whose route to runway 30 crosses 28R and then 28L on B.</summary>
    private SimulationEngine EngineAtJsx1()
    {
        SimulationEngine engine = BuildEngine()!;
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("OAK")!;
        KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "cto-before-crossing",
            ScenarioName = "CTO with a second crossing ahead",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };
        return engine;
    }

    private static IEnumerable<string> ToCross(SimulationEngine engine, string departureRunway)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        return SituationFlagCalculator
            .RunwaysStillToCross(aircraft, aircraft.Ground.Layout, RunwayIdentifier.Parse(departureRunway), engine.Scenario!.ActiveRunways)
            .Select(r => r.Name);
    }
}
