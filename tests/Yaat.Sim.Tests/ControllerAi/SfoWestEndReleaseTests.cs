using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// What Ground's release of a jet held short of San Francisco's west end never does: drive it through the traffic ahead, end a person's HOLD
/// or GIVEWAY, or let it in front of a departure still on its way.
/// </summary>
public class SfoWestEndReleaseTests
{
    private const string Requested = "[AI-COORD] SFO_GND requests the west end for UAL4607";
    private const string Approved = "[AI-COORD] SFO_TWR approves the west end for UAL4607";
    private const string TakenBack = "[AI-COORD] SFO_TWR takes back the west end for UAL4607";

    private readonly ITestOutputHelper _output;

    public SfoWestEndReleaseTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>
    /// Two jets in trail at Z2 for a departure: once it has gone the first is released, and the second only when it no longer stands stopped
    /// behind the first: no release breaks it out of the detector's stop, and it never comes nearer than where the detector stopped it.
    /// </summary>
    [Fact]
    public void TwoJetsInTrail_AreReleasedOneByOne_AndNeverCloseUp()
    {
        CabRun run = HeldBehindADeparture(Cab);
        AircraftState trailing = TrailingJet(run, 500.0);
        run.For(90);
        Assert.True(trailing.GroundSpeed < 0.5, $"the second jet still moves at {trailing.GroundSpeed:F1} kt");
        Assert.Empty(run.Released);

        DepartureGone(run);
        double stoppedAtFt = GapFt(run.Jet, trailing);
        double closestFt = stoppedAtFt;
        double breakSeconds = 0.0;
        bool wasStopped = true;
        for (int second = 0; (second < 300) && (run.Released.Count < 2); second++)
        {
            run.For(1);
            closestFt = Math.Min(closestFt, GapFt(run.Jet, trailing));
            breakSeconds = Math.Max(breakSeconds, trailing.Ground.ConflictBreakRemainingSeconds);
            wasStopped = GroundCommandHandler.IsDetectorStalled(trailing);
        }

        for (int second = 0; second < 30; second++)
        {
            run.For(1);
            closestFt = Math.Min(closestFt, GapFt(run.Jet, trailing));
            breakSeconds = Math.Max(breakSeconds, trailing.Ground.ConflictBreakRemainingSeconds);
        }

        _output.WriteLine($"closest {closestFt:F1} ft; {string.Join(" | ", run.Released)}; {string.Join(" | ", run.Said)}");
        Assert.Equal([run.Jet.Callsign, TrailingCallsign], run.Released.Select(release => release.Callsign));
        Assert.False(wasStopped && (run.Released[1].Phase is not HoldingShortPhase), "the second was released while stopped behind the first");
        Assert.Equal(0.0, breakSeconds);
        Assert.True(closestFt >= stoppedAtFt - 1.0, $"the two came within {closestFt:F1} ft, stopped at {stoppedAtFt:F1}");
    }

    /// <summary>
    /// The second jet has its approval when it stalls behind the first, which a person holds at Z2. The approval is taken back with one
    /// line, and the first is approved and released as soon as it is free.
    /// </summary>
    [Fact]
    public void AnApprovedJetStalledBehindAHeldOne_LosesItsApproval_AndHoldsUpNobody()
    {
        CabRun run = HeldBehindADeparture(Cab);
        Told(run, "HOLD");
        AircraftState trailing = TrailingJet(run, 500.0);
        run.For(90);
        run.Bus.Stretches.Request(run.Bus.Stretches.OpenRequests("SFO")[0] with { AircraftId = TrailingCallsign, RequestedAtSeconds = 0 });
        run.Bus.Stretches.Approve(TrailingCallsign, HoldOf(run), SfoTower().PositionId, run.Now);
        DepartureGone(run);

        run.For(30);

        Assert.Single(run.Said, line => line == $"[AI-COORD] SFO_TWR takes back the west end for {TrailingCallsign}");
        Assert.Contains(run.Bus.Stretches.OpenRequests("SFO"), request => request.AircraftId == TrailingCallsign);
        Assert.Empty(run.Released);

        run.Jet.Ground.Hold = null;
        run.Until(() => run.Released.Count > 0, 30);
        Assert.Equal(run.Jet.Callsign, run.Released[0].Callsign);
        Assert.True(trailing.GroundSpeed < 0.5, "the second jet moved first");
    }

    /// <summary>A person's HOLD or GIVEWAY given before the jet reaches Z2 stands: no request and no release until it is gone.</summary>
    [Theory]
    [InlineData("HOLD", true)]
    [InlineData("HOLD", false)]
    [InlineData("GIVEWAY UAL9", true)]
    [InlineData("GIVEWAY UAL9", false)]
    public void AJetToldToWaitShortOfZ2_IsNeitherAskedForNorReleased(string told, bool towerWorked)
    {
        CabRun run = Taxiing(Cab(towerWorked), towerWorked);
        SfoGroundHarness.SpawnParked(new SfoGround(run.Engine, run.Jet.Ground.Layout!), "UAL9", "B738", "F21");
        run.Until(() => DistanceToHoldFt(run) < 400.0, 900);
        Told(run, told);

        run.For(60);

        Assert.NotNull(run.Jet.Ground.Hold);
        Assert.Empty(run.Released);
        Assert.Empty(run.Said);

        run.Jet.Ground.Hold = null;
        run.Until(() => run.Released.Count > 0, 60);
        Assert.Equal(towerWorked ? [Requested, Approved] : [], run.Said);
    }

    [Fact]
    public void AJetToldToHoldAtZ2_IsNotReleasedUntilTheHoldIsGone()
    {
        CabRun run = HeldBehindADeparture(Cab);
        Told(run, "HOLD");
        DepartureGone(run);

        run.For(60);

        Assert.NotNull(run.Jet.Ground.Hold);
        Assert.IsType<HoldingShortPhase>(run.Jet.Phases?.CurrentPhase);
        Assert.Empty(run.Released);
        Assert.Equal([Requested], run.Said);

        run.Jet.Ground.Hold = null;
        run.Until(() => run.Released.Count > 0, 30);
        Assert.Equal([Requested, Approved], run.Said);
    }

    /// <summary>Held between the approval and the release, the jet loses the approval once, and gets a new one when it is free again.</summary>
    [Fact]
    public void AJetHeldAfterItsApproval_IsJudgedAnewWhenItIsFree()
    {
        CabRun run = Taxiing(Cab, towerWorked: true);
        run.Until(() => run.Said.Contains(Approved), 900);
        Assert.Empty(run.Released);
        Told(run, "HOLD");

        run.For(30);
        Assert.Empty(run.Released);
        Assert.Equal([Requested, Approved, TakenBack], run.Said);

        run.Jet.Ground.Hold = null;
        run.Until(() => run.Released.Count > 0, 30);
        Assert.Equal([Requested, Approved, TakenBack, Approved], run.Said);
    }

    /// <summary>A HOLD while the request waits leaves its clock running: Ground asks again two minutes after it first asked.</summary>
    [Fact]
    public void AHoldWhileTheRequestWaits_LeavesItsClockRunning()
    {
        CabRun run = HeldAtZ2(ground => [new GroundBrain(ground)]);
        double askedAt = run.SaidAt[0];
        Told(run, "HOLD");
        run.For(30);
        run.Jet.Ground.Hold = null;

        run.Until(() => run.Said.Count > 1, 150);

        Assert.Equal(askedAt + 120.0, run.SaidAt[1]);
    }

    /// <summary>The 28s stop departing with the last departure still to go: the jet waits for it, and then goes without a question.</summary>
    [Fact]
    public void The28sStopDeparting_TheHeldJetWaitsForTheLastDeparture()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = HeldInTheRoom(position => new ObserverBrain(position));
        int asked = said.Count;
        engine.Scenario!.ControllerAi = Configured(The01sDepart);
        engine.ControllerAi!.RunwayInUse.Clear();

        AiTestFixture.Tick(engine, 60);
        Assert.IsType<HoldingShortPhase>(jet.Phases?.CurrentPhase);

        engine.World.RemoveAircraft(DepartureCallsign);
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is TaxiingPhase, 30);
        Assert.Equal(asked, said.Count);
    }

    private static IPositionBrain[] Cab(AiPositionConfig ground) => [new GroundBrain(ground), new LocalBrain(SfoTower())];

    private static Func<AiPositionConfig, IPositionBrain[]> Cab(bool towerWorked) => towerWorked ? Cab : ground => [new GroundBrain(ground)];

    /// <summary>The jet standing at Z2, asked for, with a departure cleared for takeoff on 28L.</summary>
    private static CabRun HeldBehindADeparture(Func<AiPositionConfig, IPositionBrain[]> brains)
    {
        CabRun run = Taxiing(brains, towerWorked: true);
        run.World.Add(DepartureOn("28L", WestEndDoing.ClearedForTakeoff, run.Jet.Ground.Layout!));
        run.Until(() => (run.Jet.Phases?.CurrentPhase is HoldingShortPhase) && (run.Jet.GroundSpeed < 0.5) && (run.Said.Count > 0), 900);
        return run;
    }

    private static void DepartureGone(CabRun run) => run.World.RemoveAll(aircraft => aircraft.Callsign == DepartureCallsign);

    private static void Told(CabRun run, string command)
    {
        CommandResult told = run.Engine.SendCommand(run.Jet.Callsign, command);
        Assert.True(told.Success, told.Message);
        Assert.NotNull(run.Jet.Ground.Hold);
    }

    private static int HoldOf(CabRun run) => Assert.IsType<HoldingShortPhase>(run.Jet.Phases?.CurrentPhase).HoldShort.NodeId;

    private static double DistanceToHoldFt(CabRun run) =>
        TaxiRouteProgress.NextUnclearedTaxiwayHold(run.Jet, run.Jet.Ground.Layout)?.DistanceFt ?? double.MaxValue;

    private static double LengthFt(AircraftState jet) => AircraftLength.ResolveFt(jet.AircraftType);

    private static double GapFt(AircraftState ahead, AircraftState behind) =>
        (GeoMath.DistanceNm(ahead.Position, behind.Position) * GeoMath.FeetPerNm) - ((LengthFt(ahead) + LengthFt(behind)) / 2.0);
}
