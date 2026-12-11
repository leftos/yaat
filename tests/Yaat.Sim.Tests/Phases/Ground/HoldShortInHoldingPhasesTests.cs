using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// <c>HS</c> in the three stationary holds — Holding In Position, Holding After Exit and Holding After Pushback — arms on
/// the route the aircraft holds (assigned, or the stored rollout route), keeps it holding, and never starts it moving. With
/// no route the instruction is read back and nothing is stored. Every other phase keeps its refusal (YAAT-3710).
/// </summary>
public sealed class HoldShortInHoldingPhasesTests
{
    private const string OakTaxi = "TAXIAUTO 28L";
    private const int HoldsPutSeconds = 10;
    private const double StationaryKts = 0.01;

    /// <summary>A runway no staged route has to carry for a lone <c>HS</c> to read it back.</summary>
    private const string RunwayTarget = "28R";

    /// <summary>The pilot's spoken readback of <see cref="RunwayTarget"/>.</summary>
    private const string SpokenHoldShort = "hold short of runway two eight right";

    private const string Pusher = "PSH1";
    private const string PushCommand = "PUSH $7A";
    private const string SfoPushStand = "F8";
    private const int PushBudgetSeconds = 60;

    private readonly ITestOutputHelper _output;

    public HoldShortInHoldingPhasesTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    public static TheoryData<string> HoldingPhases() => ["Holding In Position", "Holding After Exit", "Holding After Pushback"];

    [Theory]
    [MemberData(nameof(HoldingPhases))]
    public void HoldShort_WithARoute_ArmsTheBarAndKeepsHolding(string phaseName)
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, phaseName, RoutePlacement.Assigned);
        TaxiRoute route = staged.Aircraft.ActiveOrStoredTaxiRoute!;

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"HS {staged.CrossingRunway}");

        Assert.True(result.Success, $"{phaseName}: HS was refused: {result.Message}");
        ArmTheBar(route, staged.CrossingRunway);
        Assert.Same(route, staged.Aircraft.ActiveOrStoredTaxiRoute);
        AssertHoldsPut(staged);
    }

    [Fact]
    public void HoldShort_HoldingAfterExit_StoredRolloutRoute_ArmsTheBar()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, "Holding After Exit", RoutePlacement.Stored);
        TaxiRoute route = staged.Aircraft.ActiveOrStoredTaxiRoute!;

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"HS {staged.CrossingRunway}");

        Assert.True(result.Success, $"HS was refused with a stored rollout route: {result.Message}");
        ArmTheBar(route, staged.CrossingRunway);
        Assert.Same(route, staged.Aircraft.ActiveOrStoredTaxiRoute);
        AssertHoldsPut(staged);
    }

    [Theory]
    [MemberData(nameof(HoldingPhases))]
    public void HoldShort_WithNoRoute_ReadsBackAndStoresNothing(string phaseName)
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, phaseName, RoutePlacement.None);
        Assert.Null(staged.Aircraft.ActiveOrStoredTaxiRoute);

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"HS {RunwayTarget}");

        Assert.True(result.Success, $"{phaseName}: HS with no route was refused: {result.Message}");
        Assert.Contains("hold short of", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(RunwayTarget, result.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SpokenHoldShort, PhraseologyVerbalizer.Verbalize(new HoldShortCommand(HoldShortTarget.Parse(RunwayTarget))));
        Assert.Null(staged.Aircraft.ActiveOrStoredTaxiRoute);
        AssertHoldsPut(staged);
    }

    /// <summary>
    /// An <c>HS</c> typed ahead of the route-building command it belongs to, in one block, is refused with instructor
    /// guidance: the readback would stand on no route and be overtaken by a route with no such bar (YAAT-3710 ruling).
    /// </summary>
    [Fact]
    public void HoldShort_AheadOfTheTaxiRoute_IsRefusedWithTheHint()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, "Holding After Pushback", RoutePlacement.None);

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"HS {staged.CrossingRunway}, {OakTaxi}");

        Assert.False(result.Success, $"HS ahead of the taxi route was accepted: {result.Message}");
        Assert.True(result.IsOperatorGuidance, "the refusal must be instructor guidance, not a pilot unable");
        Assert.Contains("Give HS after the taxi route", result.Message ?? "", StringComparison.Ordinal);
        Assert.Null(staged.Aircraft.ActiveOrStoredTaxiRoute);
        AssertHoldsPut(staged);
    }

    /// <summary>
    /// An <c>HS</c> ahead of a route-building command in a later block of the same transmission is refused with the same
    /// instructor guidance: the trailing block would build a route with no such bar.
    /// </summary>
    [Fact]
    public void HoldShort_BeforeTheTaxiRouteInALaterBlock_IsRefusedWithTheHint()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, "Holding After Pushback", RoutePlacement.None);

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"HS {staged.CrossingRunway}; {OakTaxi}");

        Assert.False(result.Success, $"HS ahead of a later taxi block was accepted: {result.Message}");
        Assert.True(result.IsOperatorGuidance, "the refusal must be instructor guidance, not a pilot unable");
        Assert.Contains("Give HS after the taxi route", result.Message ?? "", StringComparison.Ordinal);
        Assert.Null(staged.Aircraft.ActiveOrStoredTaxiRoute);
        AssertHoldsPut(staged);
    }

    /// <summary>An <c>HS</c> after the route command in the same block arms a bar on the route it built.</summary>
    [Fact]
    public void TaxiThenHoldShort_InTheSameBlock_ArmsTheNewRoute()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        Staged staged = Stage(zoa, "Holding After Pushback", RoutePlacement.None);

        CommandResult result = staged.Engine.SendCommand(AiTestFixture.Callsign, $"{OakTaxi}, HS {staged.CrossingRunway}");

        Assert.True(result.Success, result.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(staged.Aircraft.ActiveOrStoredTaxiRoute);
        ArmTheBar(route, staged.CrossingRunway);
        Assert.Equal("Taxiing", staged.Aircraft.Phases?.CurrentPhase?.Name);
    }

    /// <summary>A pushback still has no route to arm a bar on, so <c>HS</c> keeps its refusal.</summary>
    [Fact]
    public void HoldShort_DuringAPushback_IsStillRefused()
    {
        if (SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, Pusher, "B738", SfoPushStand);
        Assert.True(ground.Engine.SendCommand(Pusher, PushCommand).Success, $"the staged {PushCommand} was refused");
        int moving = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (aircraft.Phases?.CurrentPhase is PushbackPhase) && (aircraft.GroundSpeed >= 1.0),
            PushBudgetSeconds,
            null
        );
        Assert.True(moving > 0, $"the push never got moving: {aircraft.Phases?.CurrentPhase?.Name}");

        CommandResult result = ground.Engine.SendCommand(Pusher, "HS 28R");

        Assert.False(result.Success, $"HS was accepted during Pushback: {result.Message}");
        Assert.Equal("No taxi route assigned", result.Message);
    }

    /// <summary>The route holds an uncleared explicit bar for the runway the HS named.</summary>
    private static void ArmTheBar(TaxiRoute route, string runway) =>
        Assert.Contains(
            route.HoldShortPoints,
            bar =>
                (bar.Reason == HoldShortReason.ExplicitHoldShort)
                && !bar.IsCleared
                && bar.TargetName is not null
                && bar.TargetName.Contains(runway, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>The aircraft is still in the phase under test, standing still, after ticks of it.</summary>
    private static void AssertHoldsPut(Staged staged)
    {
        AiTestFixture.Tick(staged.Engine, HoldsPutSeconds);
        Assert.Same(staged.Phase, staged.Aircraft.Phases?.CurrentPhase);
        Assert.True(staged.Aircraft.GroundSpeed < StationaryKts, $"{staged.Phase.Name}: the aircraft moved to {staged.Aircraft.GroundSpeed:F1} kt");
    }

    /// <summary>
    /// The OAK departure parked at SIG1 given a <c>TAXIAUTO 28L</c> route that crosses a runway first, its phase list swapped
    /// for the one under test and that route left assigned, stored or dropped.
    /// </summary>
    private static Staged Stage(ArtccConfigRoot zoa, string phaseName, RoutePlacement placement)
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, []);
        CommandResult taxi = engine.SendCommand(AiTestFixture.Callsign, OakTaxi);
        Assert.True(taxi.Success, $"the staged {OakTaxi} was refused: {taxi.Message}");

        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        engine.TickSituation();
        string crossing =
            aircraft.Situation.NextCrossingRunway ?? throw new Xunit.Sdk.XunitException("the staged route crosses no runway before its destination");

        Phase phase = NewPhase(phaseName);
        var phases = new PhaseList { AssignedRunway = aircraft.Phases!.AssignedRunway };
        phases.Add(phase);
        if (placement == RoutePlacement.Stored)
        {
            phases.TaxiRoute = aircraft.Ground.AssignedTaxiRoute;
        }

        aircraft.Phases = phases;
        if (placement != RoutePlacement.Assigned)
        {
            aircraft.Ground.AssignedTaxiRoute = null;
        }

        phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, engine.Scenario!.ActiveRunways, aircraft.Ground.Layout));
        return new Staged(engine, aircraft, phase, crossing);
    }

    private static Phase NewPhase(string phaseName) =>
        phaseName switch
        {
            "Holding In Position" => new HoldingInPositionPhase(),
            "Holding After Exit" => new HoldingAfterExitPhase("28L", "E", holdShortNodeId: null, heldShortOfRunway: null),
            "Holding After Pushback" => new HoldingAfterPushbackPhase(),
            _ => throw new ArgumentOutOfRangeException(nameof(phaseName), phaseName, "no holding phase under this name"),
        };

    private enum RoutePlacement
    {
        Assigned,
        Stored,
        None,
    }

    private sealed record Staged(SimulationEngine Engine, AircraftState Aircraft, Phase Phase, string CrossingRunway);
}
