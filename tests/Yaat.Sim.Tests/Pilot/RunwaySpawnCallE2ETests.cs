using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// What a runway spawn says at its lined-up call point (YAAT-308): a SAY-only spawn stays silent; a spawn with no preset
/// makes today's lined-up call to a tower student, departs on an automatic takeoff clearance under a radar student at a
/// towered field (FAT, which the ZOA config gives a cab), and, when IFR, asks a radar student for its release at an
/// untowered one (AUN, which it does not) a few seconds after lining up; a VFR spawn there departs on its own. Real spawns
/// from the ZOA inventory: Y-KG FAT PTACs (AAL1828 B738 on FAT 29R) and S3-BAY-2 (N513SJ C421 on AUN 25).
/// </summary>
[Collection("NavDbMutator")]
public class RunwaySpawnCallE2ETests
{
    private static readonly Spawn Fat = new("FAT", "29R", "AAL1828", "B738", "IFR", 0);
    private static readonly Spawn Aun = new("AUN", "25", "N513SJ", "C421", "IFR", 0);

    // A first IFR departure due before the subject at the same field, so under hold for release it is the one that spawns
    // held (at the bar, or lined up where the field has no bar) and the subject stays queued behind it. Its SAY preset keeps
    // it from making a lined-up call or asking for its own release.
    private static readonly Spawn FatFirst = new("FAT", "29R", "AAL1827", "B738", "IFR", 5);
    private static readonly Spawn AunFirst = new("AUN", "25", "N512SJ", "C421", "IFR", 5);
    private static readonly (string Command, int Offset)[] FirstPresets = [("SAY GOOD DAY", 0)];

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RunwaySpawnCallE2ETests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void IsTowered_TrueForAFieldWithACab_FalseForOneWithout()
    {
        if (_zoa is null)
        {
            return;
        }

        Assert.True(AiPositionResolver.IsTowered(_zoa, "FAT"));
        Assert.True(AiPositionResolver.IsTowered(_zoa, "KOAK"));
        Assert.False(AiPositionResolver.IsTowered(_zoa, "AUN"));
    }

    [Fact]
    public void NoPreset_TowerStudent_MakesTodaysLinedUpCall()
    {
        if (Load(Fat, "FAT_TWR", "TWR", []) is not { } run)
        {
            return;
        }

        Tick(run, 100);
        TerminalEntry call = Assert.Single(run.Terminal, t => t.Message.Contains("runway 29R, ready.", StringComparison.Ordinal));
        Assert.Equal(PilotPendingRequestKind.Takeoff, run.Aircraft.PendingPilotRequest!.Kind);
        Assert.DoesNotContain("release", call.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoPreset_TowerStudent_DecisionClosedAfterTakeoff()
    {
        if (Load(Fat, "FAT_TWR", "TWR", []) is not { } run)
        {
            return;
        }

        Tick(run, 100);
        CommandResult cleared = run.Engine.SendCommand("AAL1828", "CTO");
        Assert.True(cleared.Success, cleared.Message);
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, "never took off");

        Assert.True(run.Aircraft.Ground.InitialCallupDecisionProcessed);
    }

    [Fact]
    public void SayOnly_NeverMakesTheLinedUpCall_AndTheSayIsSpoken()
    {
        if (Load(Aun, "FAT_F_APP", "APP", [("SAY READY FOR RELEASE", 0)]) is not { } run)
        {
            return;
        }

        Tick(run, 300);

        Assert.Contains(run.Terminal, e => e.Message.Contains("READY FOR RELEASE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(run.Terminal, e => e.Kind == "SayPilot");
        Assert.Null(run.Aircraft.PendingPilotRequest);
        Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void NoPreset_ApproachStudent_TowerField_TakesOffOnItsOwnAndChecksInAirborne()
    {
        if (Load(Fat, "FAT_F_APP", "APP", []) is not { } run)
        {
            return;
        }

        Tick(run, 85);
        Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);

        int airborneAfter = TickUntil(run, () => !run.Aircraft.IsOnGround, 120);
        Assert.True(airborneAfter > 0, "never took off");
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("ready.", StringComparison.Ordinal));
        Assert.Empty(ReleaseLines(run));

        Assert.True(
            run.Aircraft.HasMadeInitialContact || (TickUntil(run, () => run.Aircraft.HasMadeInitialContact, 180) > 0),
            "no airborne check-in"
        );
        Assert.Contains(run.Terminal, e => e.Kind == "SayPilot");
    }

    [Fact]
    public void GroundStudentWithRange_TowerField_TakesOffOnItsOwn()
    {
        if (LoadWithRange(Fat, "FAT_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        Tick(run, 85);
        Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);

        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, "never took off");
        Assert.Contains(run.Terminal, t => t.Message.Contains("[Auto] Towered field", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("ready.", StringComparison.Ordinal));
        Assert.Empty(ReleaseLines(run));
    }

    [Fact]
    public void GroundStudentWithRange_UntoweredIfr_WaitsForItsCto()
    {
        if (LoadWithRange(Aun, "FAT_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        Tick(run, 180);

        // IFR at an untowered field still needs its release from the overlying approach or center: nothing departs it.
        Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.True(run.Aircraft.IsOnGround, "an untowered IFR spawn departed on its own");
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("[Auto]", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("ready.", StringComparison.Ordinal));
        Assert.Empty(ReleaseLines(run));

        CommandResult cto = run.Engine.SendCommand(Aun.Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, "never took off on its CTO");
    }

    [Fact]
    public void UntoweredField_FcaOnTheGround_IsNotClearedBySimulatedTower()
    {
        if (LoadWithRange(Aun, "FAT_F_APP", "APP", AtcPositionLevel.Approach) is not { } run)
        {
            return;
        }

        Assert.False(Yaat.Sim.ControllerAi.AiPositionResolver.IsTowered(_zoa!, Aun.Airport), "the fixture field must be untowered");
        Assert.True(run.Engine.Scenario!.PilotContacts.TowerIsSimulatedAt(Fat.Airport), "the student's range leaves the FAT tower simulated");
        Assert.False(run.Engine.Scenario.PilotContacts.TowerIsSimulatedAt(Aun.Airport), "a simulated tower at a field with no tower");

        Tick(run, 10);
        CommandResult fca = run.Engine.SendCommand(Aun.Callsign, "FCA");
        Assert.True(fca.Success, fca.Message);
        Tick(run, 120);

        Assert.DoesNotContain(run.Terminal, t => t.Message.StartsWith("[Sim tower]", StringComparison.Ordinal));
    }

    [Fact]
    public void NoPreset_ApproachStudent_TowerField_RpoRoomWithAiTower_KeepsTodaysAutomaticPath()
    {
        if (Prepare(Fat, "FAT_F_APP", "APP", [], null) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = false;
        scenario.SetAiStaffedPositions([TestAiPositions.TowerCab(_zoa!, "FAT_TWR", ControlRole.Local, "FAT")]);

        Tick(engine, 85);
        AircraftState aircraft = engine.FindAircraft(Fat.Callsign) ?? throw new InvalidOperationException($"{Fat.Callsign} did not spawn");
        Assert.False(aircraft.Ground.InitialCallupDecisionProcessed, "the call-up decision closed before the lined-up call point");

        Tick(engine, 35);
        AssertWaitsLinedUpForTheRpo(aircraft, terminal);
        Assert.True(aircraft.HasAnnouncedLinedUpReady, "the automatic path never took the lined-up call's place");
    }

    [Fact]
    public void ApproachStudentWorkingTower_GetsTheLinedUpCall()
    {
        if (LoadWithRange(Fat, "FAT_F_APP", "APP", AtcPositionLevel.Tower) is not { } run)
        {
            return;
        }

        Tick(run, 100);

        Assert.Single(run.Terminal, t => t.Message.Contains("runway 29R, ready.", StringComparison.Ordinal));
        Assert.Equal(PilotPendingRequestKind.Takeoff, run.Aircraft.PendingPilotRequest!.Kind);
        Assert.True(run.Aircraft.IsOnGround);
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("[Auto]", StringComparison.Ordinal));
    }

    [Fact]
    public void NoPreset_ApproachStudent_TowerField_RpoRoom_WaitsLinedUpForTheRpoTakeoffClearance()
    {
        if (Prepare(Fat, "FAT_F_APP", "APP", [], null) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.Scenario!.SoloTrainingMode = false;

        Tick(engine, 120);

        AircraftState aircraft = engine.FindAircraft(Fat.Callsign) ?? throw new InvalidOperationException($"{Fat.Callsign} did not spawn");
        AssertWaitsLinedUpForTheRpo(aircraft, terminal);
    }

    [Fact]
    public void NoPreset_ApproachStudent_UntoweredField_Vfr_RpoRoom_WaitsLinedUpForTheRpoTakeoffClearance()
    {
        if (Prepare(Aun with { Rules = "VFR" }, "FAT_F_APP", "APP", [], null) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.Scenario!.SoloTrainingMode = false;

        Tick(engine, 240);

        AircraftState aircraft = engine.FindAircraft(Aun.Callsign) ?? throw new InvalidOperationException($"{Aun.Callsign} did not spawn");
        AssertWaitsLinedUpForTheRpo(aircraft, terminal);
    }

    [Fact]
    public void HfrGatedRunwaySpawn_UntoweredField_RpoRoom_ReleasedThroughTheGate_WaitsLinedUpForTheRpoTakeoffClearance()
    {
        if (Prepare(Aun with { DelaySeconds = 10 }, "FAT_F_APP", "APP", [], AunFirst) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.Scenario!.SoloTrainingMode = false;
        AircraftState aircraft = ReleaseThroughTheGate(engine, "KAUN", "N513SJ", AunFirst.Callsign);

        Tick(engine, 150);

        AssertWaitsLinedUpForTheRpo(aircraft, terminal);
        Assert.False(aircraft.Ground.ReleasedForDeparture, "the released departure's automatic takeoff is still pending");
    }

    /// <summary>
    /// In an RPO room nothing clears a runway spawn for takeoff: it stays lined up with no clearance, its call-up decision is
    /// closed without a lined-up call, so the RPO's own takeoff clearance is what launches it.
    /// </summary>
    private static void AssertWaitsLinedUpForTheRpo(AircraftState aircraft, List<TerminalEntry> terminal)
    {
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases!.CurrentPhase);
        Assert.False(HasTakeoffClearance(aircraft), "an RPO room's runway spawn was cleared for takeoff automatically");
        Assert.True(aircraft.IsOnGround);
        Assert.True(aircraft.Ground.InitialCallupDecisionProcessed, "the call-up decision is still open");
        Assert.DoesNotContain(terminal, t => t.Message.Contains("[Auto]", StringComparison.Ordinal));
        Assert.DoesNotContain(terminal, t => t.Message.Contains("ready.", StringComparison.Ordinal));
    }

    [Fact]
    public void NoPreset_ApproachStudent_UntoweredField_RequestsReleasePromptly_DepartsOnRelease_AndChecksInAirborne()
    {
        if (Load(Aun, "FAT_F_APP", "APP", []) is not { } run)
        {
            return;
        }

        Assert.True(TickUntil(run, () => ReleaseLines(run).Count > 0, 30) > 0, "no release request");
        double linedUpFor = Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase).ElapsedSeconds;
        Assert.InRange(linedUpFor, 5.0, 11.0);

        TerminalEntry request = Assert.Single(run.Terminal);
        Assert.Contains("runway 25 at Auburn", request.Message, StringComparison.Ordinal);
        Assert.EndsWith("ready for departure, request release.", request.Message, StringComparison.Ordinal);
        Assert.Equal(PilotPendingRequestKind.Release, run.Aircraft.PendingPilotRequest!.Kind);
        Assert.True(run.Aircraft.Ground.HeldForRelease);
        Assert.False(run.Aircraft.HasMadeInitialContact, "a release request is not the initial contact");
        Assert.Equal("N513SJ", run.Engine.World.DefaultFrequency.AwaitingControllerResponseTo);

        CommandResult released = run.Engine.SendCommand("N513SJ", "REL N513SJ");
        Assert.True(released.Success, released.Message);
        Assert.False(run.Aircraft.PendingPilotRequest!.IsOpen);
        Assert.Null(run.Engine.World.DefaultFrequency.AwaitingControllerResponseTo);

        int saidBeforeTakeoff = run.Terminal.Count;
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, "never departed after the release");
        AssertChecksInAirborne(run, saidBeforeTakeoff);
    }

    [Fact]
    public void NoPreset_ApproachStudent_UntoweredField_FollowsUpWithNoRelease()
    {
        if (Load(Aun, "FAT_F_APP", "APP", []) is not { } run)
        {
            return;
        }

        Tick(run, 11 + (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 5);

        Assert.Equal(2, ReleaseLines(run).Count);
        Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void NoPreset_ApproachStudent_UntoweredField_Vfr_DepartsOnItsOwn_AndChecksInAirborne()
    {
        if (Load(Aun with { Rules = "VFR" }, "FAT_F_APP", "APP", []) is not { } run)
        {
            return;
        }

        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 240) > 0, "never took off");
        Assert.Empty(ReleaseLines(run));
        Assert.False(run.Aircraft.Ground.HeldForRelease);

        AssertChecksInAirborne(run, 0);
    }

    [Fact]
    public void UntoweredField_VfrDeclinesForTrafficOnTheRunway_GoesOnceItIsFree()
    {
        if (LoadBehindAnother(Aun with { Rules = "VFR" }) is not { } run)
        {
            return;
        }

        AssertDeclinesLinedUp(run, 240);
        Tick(run, 60);
        Assert.True(run.Aircraft.IsOnGround, "departed with another on the runway");
        Assert.NotNull(run.Aircraft.Ground.RefusedTakeoff);

        run.Engine.RemoveFromWorld(FatFirst.Callsign);
        int saidBefore = run.Terminal.Count;
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 180) > 0, $"never took off: {run.Aircraft.Phases?.CurrentPhase?.Name}");
        Assert.Empty(ReleaseLines(run));
        Assert.Single(run.Terminal.Skip(saidBefore), t => t.Message == "[Auto] Untowered field — VFR departure on its own");
    }

    [Fact]
    public void UntoweredField_VfrDeclinedAndToldToHold_StaysUntilResumed()
    {
        if (LoadBehindAnother(Aun with { Rules = "VFR" }) is not { } run)
        {
            return;
        }

        AssertDeclinesLinedUp(run, 240);
        Send(run, "HOLD");
        Tick(run, 30);
        Assert.True(run.Aircraft.Ground.IsImmobile, "the hold never took effect");
        run.Engine.RemoveFromWorld(FatFirst.Callsign);
        Tick(run, 60);
        Assert.IsType<HoldingInPositionPhase>(run.Aircraft.Phases!.CurrentPhase);

        Send(run, "RES");
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, $"never took off: {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>The room's towered airports also come from the neighbouring ARTCCs, which the room's own config does not name.</summary>
    [Fact]
    public void FieldTheRoomListsAsTowered_VfrDeclines_StaysOnceTheRunwayIsFree()
    {
        if (LoadBehindAnother(Aun with { Rules = "VFR" }) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.ToweredAirports = ToweredAirports.FromIds([Aun.Airport]);
        AssertDeclinesLinedUp(run, 240);
        run.Engine.RemoveFromWorld(FatFirst.Callsign);
        Tick(run, 60);

        Assert.IsType<HoldingInPositionPhase>(run.Aircraft.Phases!.CurrentPhase);
    }

    /// <summary>An IFR pilot who declined the student's clearance there waits for the next one: he does not go by himself.</summary>
    [Fact]
    public void UntoweredField_IfrDeclinesForTrafficOnTheRunway_StaysOnceItIsFree()
    {
        if (LoadBehindAnother(Aun) is not { } run)
        {
            return;
        }

        CommandResult cto = run.Engine.SendCommand(Aun.Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        AssertDeclinesLinedUp(run, 30);
        run.Engine.RemoveFromWorld(FatFirst.Callsign);
        Tick(run, 180);

        Assert.True(run.Aircraft.IsOnGround, "an untowered IFR departure left on its own");
        Assert.IsType<HoldingInPositionPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.DoesNotContain(run.Terminal, t => t.Message.Contains("[Auto]", StringComparison.Ordinal));
    }

    /// <summary>
    /// At the bar after his taxi, at an untowered field with a ground layout (Fernandina Beach): the pilot who found the runway taken goes from
    /// there as one lined up does.
    /// </summary>
    [Fact]
    public void UntoweredField_VfrRefusesAtTheBar_GoesOnceTheRunwayIsFree()
    {
        if (SfoDepartureRoom.LoadAt("FHB", ["GA1", "GA2", "GA3", "GA3"], null) is not { } room)
        {
            return;
        }

        Assert.False(AiPositionResolver.IsTowered(_zoa!, "FHB"));
        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, "SWA200", "31", 0);
        pilot.FlightPlan.FlightRules = "VFR";
        room.LineUpAt("SWA300", "31", 2000);
        room.Send(pilot.Callsign, "CTO");
        Assert.True(room.TickUntil(() => pilot.Ground.RefusedTakeoff is not null, 10), $"never refused: {room.Heard(pilot.Callsign)}");
        Assert.IsType<HoldingShortPhase>(pilot.Phases!.CurrentPhase);

        room.Engine.RemoveFromWorld("SWA300");
        double dueAt = pilot.Ground.RefusedTakeoffAtSeconds!.Value + SimulationEngine.SimulatedTowerCtoDelaySeconds(pilot.Callsign);
        while (room.Now < dueAt - 1)
        {
            room.Engine.TickOneSecond();
            Assert.Equal(0, room.TimesSaid(pilot.Callsign, "[Auto]"));
        }

        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 240), $"never took off: {room.ReasonToWait(pilot, "31")}");
        Assert.Equal(1, room.TimesSaid(pilot.Callsign, "[Auto] Untowered field — VFR departure on its own"));
    }

    /// <summary>
    /// AUN has no ground layout to line up by. In an RPO room the pilot who declined there is on the centreline already, so the controller's next
    /// clearance puts him in position or sends him off from where he stands.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FieldWithNoLayout_RpoRoom_DeclinedLinedUp_GoesOnTheControllersNextClearance(bool linesUpFirst)
    {
        if (LoadBehindAnother(Aun with { Rules = "VFR" }) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SoloTrainingMode = false;
        Assert.Null(new TestAirportGroundData().GetLayout(Aun.Airport));
        Send(run, "CTO");
        AssertDeclinesLinedUp(run, 30);
        run.Engine.RemoveFromWorld(FatFirst.Callsign);
        Tick(run, 60);
        Assert.IsType<HoldingInPositionPhase>(run.Aircraft.Phases!.CurrentPhase);

        if (linesUpFirst)
        {
            Send(run, "LUAW");
            Tick(run, 30);
            Assert.IsType<LinedUpAndWaitingPhase>(run.Aircraft.Phases!.CurrentPhase);
        }

        Send(run, "CTO");
        Assert.True(TickUntil(run, () => !run.Aircraft.IsOnGround, 120) > 0, $"never took off: {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    private static void Send(Run run, string command)
    {
        CommandResult result = run.Engine.SendCommand(run.Aircraft.Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static void AssertDeclinesLinedUp(Run run, int maxSeconds)
    {
        Assert.True(
            TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is HoldingInPositionPhase, maxSeconds) > 0,
            $"never declined: {run.Aircraft.Phases?.CurrentPhase?.Name}; {string.Join(" | ", run.Terminal.Select(t => t.Message))}"
        );
        Assert.NotNull(run.Aircraft.Ground.RefusedTakeoff);
        Assert.True(run.Aircraft.IsOnGround);
    }

    [Fact]
    public void NoPreset_CenterStudent_UntoweredField_AddressesCenter_WhenNoCallNameIsConfigured()
    {
        if (Load(Aun, "OAK_14_CTR", "CTR", []) is not { } run)
        {
            return;
        }

        // A position the config does not know has no radio name, so the call falls back to the generic word.
        SimScenarioState scenario = run.Engine.Scenario!;
        scenario.StudentPosition = scenario.StudentPosition! with { Callsign = "ZZZ_99_CTR" };

        Assert.True(TickUntil(run, () => ReleaseLines(run).Count > 0, 30) > 0, "no release request");
        Assert.StartsWith("center, runway 25 at Auburn", Assert.Single(ReleaseLines(run)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoPreset_ApproachStudent_UntoweredField_HfrOffAnswersTheReleaseRequest_NoFollowUp_AndDeparts()
    {
        if (Load(Aun, "FAT_F_APP", "APP", []) is not { } run)
        {
            return;
        }

        SimScenarioState scenario = run.Engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(scenario, run.Engine.World, "KAUN").Success);
        Assert.True(TickUntil(run, () => ReleaseLines(run).Count > 0, 30) > 0, "no release request");

        Assert.True(HeldReleaseService.Disarm(scenario, run.Engine.World, "KAUN", null).Success);
        Assert.False(run.Aircraft.PendingPilotRequest!.IsOpen, "HFROFF is a release: it answers the request");

        Tick(run, (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 5);

        Assert.Single(ReleaseLines(run));
        Assert.False(run.Aircraft.IsOnGround, "never departed after HFROFF");
    }

    // PAO: a towered field (the ZOA config gives it a cab) the committed ground data has no layout for, so a held runway
    // departure there spawns lined up, held.
    private static readonly Spawn Pao = new("PAO", "31", "N514SJ", "C421", "IFR", 10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HfrHeldRunwaySpawn_ToweredFieldNoBar_SoloRoom_DepartsOnceReleased(bool releaseByHfrOff)
    {
        if (Prepare(Pao, "FAT_F_APP", "APP", [], null) is not { } prepared)
        {
            return;
        }

        Assert.True(AiPositionResolver.IsTowered(_zoa!, "PAO"));
        Assert.Null(new TestAirportGroundData().GetLayout("PAO"));
        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        SimScenarioState scenario = engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(scenario, engine.World, "KPAO").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("N514SJ") is not null, 30) > 0, "the held departure did not spawn on time");
        AircraftState aircraft = engine.FindAircraft("N514SJ")!;
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases!.CurrentPhase);
        Assert.True(aircraft.Ground.HeldForRelease);
        Tick(engine, 60); // well past its lined-up call point while held
        Assert.True(aircraft.IsOnGround, "the held departure left before its release");
        Assert.False(HasTakeoffClearance(aircraft), "the held departure was cleared for takeoff");
        Assert.DoesNotContain(terminal, t => t.Message.Contains("[Auto]", StringComparison.Ordinal)); // no tower clearance while held

        HeldReleaseResult released = releaseByHfrOff
            ? HeldReleaseService.Disarm(scenario, engine.World, "KPAO", null)
            : HeldReleaseService.Release(scenario, engine.World, engine.World.Rng, "N514SJ", null);
        Assert.True(released.Success, released.Message);

        Assert.True(TickUntil(engine, () => !aircraft.IsOnGround, 180) > 0, "the released lined-up departure never departed");
    }

    /// <summary>
    /// A SAY-only runway spawn placed at the bar under hold for release says only its SAY: it makes no holding-short ready
    /// call of its own.
    /// </summary>
    [Fact]
    public void HfrHeldRunwaySpawn_SayOnly_AtTheBar_MakesOnlyItsSayTransmission()
    {
        Spawn oak = new("OAK", "28R", "SWA1", "B738", "IFR", 10);
        if (Prepare(oak, "FAT_F_APP", "APP", [("SAY GOOD DAY", 0)], null) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        Assert.True(HeldReleaseService.Arm(engine.Scenario!, engine.World, "KOAK").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA1") is not null, 30) > 0, "the held departure did not spawn on time");
        Assert.IsType<HoldingShortPhase>(engine.FindAircraft("SWA1")!.Phases!.CurrentPhase);

        Tick(engine, 60);

        // The SAY preset is its one transmission ("Say"); no "holding short …, ready for departure." ("SayPilot") follows.
        Assert.Single(terminal, t => (t.Callsign == "SWA1") && (t.Kind is "Say" or "SayPilot"));
    }

    /// <summary>
    /// A held runway departure at an untowered field with no ground layout (AUN) spawns lined up, held for release, and under a
    /// radar student it still asks for its release at its call point, as a lined-up runway spawn with no preset does.
    /// </summary>
    [Fact]
    public void HfrHeldRunwaySpawn_UntoweredField_NoBar_SpawnsLinedUpHeld_AndAsksForItsRelease()
    {
        if (Prepare(Aun with { DelaySeconds = 10 }, "FAT_F_APP", "APP", [], null) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        Assert.True(HeldReleaseService.Arm(engine.Scenario!, engine.World, "KAUN").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("N513SJ") is not null, 30) > 0, "the held departure did not spawn on time");
        AircraftState aircraft = engine.FindAircraft("N513SJ")!;
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases!.CurrentPhase);
        Assert.True(aircraft.Ground.HeldForRelease);

        Assert.True(
            TickUntil(engine, () => terminal.Any(t => t.Message.Contains("request release", StringComparison.Ordinal)), 30) > 0,
            "the held lined-up departure never asked for its release"
        );
        Assert.Equal(PilotPendingRequestKind.Release, aircraft.PendingPilotRequest!.Kind);
        Assert.True(aircraft.Ground.HeldForRelease);
    }

    [Fact]
    public void HfrGatedRunwaySpawn_UntoweredField_ReleasedThroughTheGate_DepartsOnItsOwn_WithNoReleaseRequest()
    {
        if (Prepare(Aun with { DelaySeconds = 10 }, "FAT_F_APP", "APP", [], AunFirst) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        AircraftState aircraft = ReleaseThroughTheGate(engine, "KAUN", "N513SJ", AunFirst.Callsign);
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases!.CurrentPhase);

        // As one that asked and got REL: the line-up-and-wait auto-clearance after the 5 to 20 s tower jitter.
        Assert.InRange(TickUntil(engine, () => HasTakeoffClearance(aircraft), 30), 1, 30);
        Assert.True(TickUntil(engine, () => !aircraft.IsOnGround, 120) > 0, "never departed");
        Assert.DoesNotContain(terminal, t => t.Message.Contains("request release", StringComparison.Ordinal));
        Assert.False(aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Release });
        Assert.True(aircraft.Ground.InitialCallupDecisionProcessed);
    }

    [Fact]
    public void HfrGatedRunwaySpawn_UntoweredField_HfrOffReleasesThroughTheGate_DepartsOnItsOwn_WithNoReleaseRequest()
    {
        if (Prepare(Aun with { DelaySeconds = 10 }, "FAT_F_APP", "APP", [], AunFirst) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        SimScenarioState scenario = engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(scenario, engine.World, "KAUN").Success);
        Tick(engine, 40);
        Assert.Null(engine.FindAircraft("N513SJ"));

        // HFROFF auto-releases everything still held at the field — including a spawn-gated runway departure. Like a REL
        // through the gate, it already has its release: it must depart on its own and never ask the student for one again.
        Assert.True(HeldReleaseService.Disarm(scenario, engine.World, "KAUN", null).Success);
        ClearTheRunway(engine, AunFirst.Callsign); // the first, held lined up in the world, is released by the HFROFF too
        Assert.True(TickUntil(engine, () => engine.FindAircraft("N513SJ") is not null, 90) > 0, "the released spawn never appeared");
        AircraftState aircraft = engine.FindAircraft("N513SJ")!;

        Assert.True(TickUntil(engine, () => !aircraft.IsOnGround, 120) > 0, "never departed after HFROFF");
        Assert.DoesNotContain(terminal, t => t.Message.Contains("request release", StringComparison.Ordinal));
        Assert.False(aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Release });
    }

    [Fact]
    public void HfrGatedRunwaySpawn_ToweredField_ApproachStudent_TakesTheToweredAutoTakeoff()
    {
        if (Prepare(Fat with { DelaySeconds = 10 }, "FAT_F_APP", "APP", [], FatFirst) is not { } prepared)
        {
            return;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        AircraftState aircraft = ReleaseThroughTheGate(engine, "KFAT", "AAL1828", FatFirst.Callsign);

        // The simulated tower clears it at its lined-up call point, not on the release's tower jitter.
        Tick(engine, 80);
        Assert.False(HasTakeoffClearance(aircraft));
        Assert.True(TickUntil(engine, () => !aircraft.IsOnGround, 150) > 0, "never took off");
        Assert.DoesNotContain(terminal, t => t.Message.Contains("request release", StringComparison.Ordinal));
        Assert.DoesNotContain(terminal, t => t.Message.Contains("ready.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Arms <paramref name="airport"/>; the first departure spawns held and the subject <paramref name="callsign"/> stays queued
    /// behind it at the gate. Releases the subject with REL while it is still queued, then releases the first and clears it
    /// for takeoff so the runway is clear for the subject, and returns the subject once it appears.
    /// </summary>
    private static AircraftState ReleaseThroughTheGate(SimulationEngine engine, string airport, string callsign, string first)
    {
        SimScenarioState scenario = engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(scenario, engine.World, airport).Success);
        Tick(engine, 40);
        Assert.Null(engine.FindAircraft(callsign));
        Assert.True(engine.FindAircraft(first)?.Ground.HeldForRelease, "the first departure is not held in the world");

        HeldReleaseResult released = HeldReleaseService.Release(scenario, engine.World, engine.World.Rng, callsign, null);
        Assert.True(released.Success, released.Message);
        Assert.True(HeldReleaseService.Release(scenario, engine.World, engine.World.Rng, first, null).Success);
        ClearTheRunway(engine, first);
        Assert.True(TickUntil(engine, () => engine.FindAircraft(callsign) is not null, 90) > 0, "the released spawn never appeared");
        return engine.FindAircraft(callsign)!;
    }

    /// <summary>Clears the released first departure for takeoff, so it leaves the runway before the subject spawns on it.</summary>
    private static void ClearTheRunway(SimulationEngine engine, string first)
    {
        CommandResult cto = engine.SendCommand(first, "CTO");
        Assert.True(cto.Success, cto.Message);
    }

    /// <summary>True once the aircraft has a takeoff clearance, or has left its lined-up position on one.</summary>
    private static bool HasTakeoffClearance(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is not LinedUpAndWaitingPhase { HasTakeoffClearance: false };

    private sealed record Spawn(string Airport, string Runway, string Callsign, string Type, string Rules, int DelaySeconds);

    private sealed record Run(SimulationEngine Engine, AircraftState Aircraft, List<TerminalEntry> Terminal);

    private static List<TerminalEntry> ReleaseLines(Run run) =>
        [.. run.Terminal.Where(t => t.Message.Contains("request release", StringComparison.Ordinal))];

    /// <summary>The airborne check-in to the student follows the takeoff: the pilot makes its initial contact and speaks.</summary>
    private static void AssertChecksInAirborne(Run run, int saidBeforeTakeoff)
    {
        Assert.True(
            run.Aircraft.HasMadeInitialContact || (TickUntil(run, () => run.Aircraft.HasMadeInitialContact, 180) > 0),
            "no airborne check-in"
        );
        Assert.True(
            TickUntil(run, () => run.Terminal.Skip(saidBeforeTakeoff).Any(e => e.Kind == "SayPilot"), 60) is not -1,
            "the airborne check-in was never spoken"
        );
    }

    private Run? Load(Spawn spawn, string studentCallsign, string studentType, (string Command, int Offset)[] presets)
    {
        if (Prepare(spawn, studentCallsign, studentType, presets, null) is not { } prepared)
        {
            return null;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.TickOneSecond();
        AircraftState aircraft = engine.FindAircraft(spawn.Callsign) ?? throw new InvalidOperationException($"{spawn.Callsign} did not spawn");
        return new Run(engine, aircraft, terminal);
    }

    /// <summary>
    /// <see cref="Load"/> under an approach student, with another aircraft lined up 1,500 ft down the runway. That one spawns at FAT, since a
    /// runway spawn waits for as long as another is on its runway.
    /// </summary>
    private Run? LoadBehindAnother(Spawn spawn)
    {
        if (Prepare(spawn, "FAT_F_APP", "APP", [], FatFirst with { DelaySeconds = 0 }) is not { } prepared)
        {
            return null;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = true;
        engine.TickOneSecond();
        AircraftState aircraft = engine.FindAircraft(spawn.Callsign) ?? throw new InvalidOperationException($"{spawn.Callsign} did not spawn");
        AircraftState ahead = engine.FindAircraft(FatFirst.Callsign) ?? throw new InvalidOperationException($"{FatFirst.Callsign} did not spawn");
        DepartureBarMovingTrafficTests.Put(ahead, RunwaySpawnCall.RunwayOf(aircraft)!, new LinedUpAndWaitingPhase(), (1500, 0, 0));
        return new Run(engine, aircraft, terminal);
    }

    /// <summary><see cref="Load"/> with no presets and the student's lowest worked level set, so the student has a worked range.</summary>
    private Run? LoadWithRange(Spawn spawn, string studentCallsign, string studentType, AtcPositionLevel lowest)
    {
        if (Prepare(spawn, studentCallsign, studentType, [], null) is not { } prepared)
        {
            return null;
        }

        (SimulationEngine engine, List<TerminalEntry> terminal) = prepared;
        engine.Scenario!.StudentLowestWorkedLevel = lowest;
        engine.TickOneSecond();
        AircraftState aircraft = engine.FindAircraft(spawn.Callsign) ?? throw new InvalidOperationException($"{spawn.Callsign} did not spawn");
        return new Run(engine, aircraft, terminal);
    }

    private (SimulationEngine Engine, List<TerminalEntry> Terminal)? Prepare(
        Spawn spawn,
        string studentCallsign,
        string studentType,
        (string Command, int Offset)[] presets,
        Spawn? first
    )
    {
        if (_zoa is null)
        {
            return null;
        }

        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entry => terminal.Add(entry);
        List<string> warnings = engine.LoadScenario(ScenarioJson(spawn, presets, first), 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        PositionConfig student = _zoa.FindPositionByCallsign(studentCallsign, facilityHint: null)!;
        scenario.StudentPosition = _zoa.ResolvePosition(student.Id);
        scenario.StudentPositionType = studentType;
        return (engine, terminal);
    }

    private static string ScenarioJson(Spawn spawn, (string Command, int Offset)[] presets, Spawn? first)
    {
        string aircraft = first is null
            ? AircraftJson("a1", spawn, presets)
            : $"{AircraftJson("a0", first, FirstPresets)},\n{AircraftJson("a1", spawn, presets)}";
        return $$"""
            {
              "id": "runway-spawn-{{spawn.Callsign}}",
              "name": "Runway spawn call",
              "artccId": "ZOA",
              "primaryAirportId": "{{spawn.Airport}}",
              "aircraft": [
                {{aircraft}}
              ]
            }
            """;
    }

    private static string AircraftJson(string id, Spawn spawn, (string Command, int Offset)[] presets)
    {
        string presetJson = string.Join(
            ", ",
            presets.Select((p, i) => $$"""{ "id": "p{{i}}", "command": "{{p.Command}}", "timeOffset": {{p.Offset}} }""")
        );
        return $$"""
            {
              "id": "{{id}}",
              "aircraftId": "{{spawn.Callsign}}",
              "aircraftType": "{{spawn.Type}}",
              "transponderMode": "C",
              "spawnDelay": {{spawn.DelaySeconds}},
              "startingConditions": { "type": "OnRunway", "runway": "{{spawn.Runway}}" },
              "airportId": "{{spawn.Airport}}",
              "flightplan": { "rules": "{{spawn.Rules}}", "departure": "K{{spawn.Airport}}", "destination": "KOAK", "cruiseAltitude": 9000, "cruiseSpeed": 180, "route": "", "remarks": "", "aircraftType": "{{spawn.Type}}" },
              "presetCommands": [ {{presetJson}} ]
            }
            """;
    }

    private static void Tick(Run run, int seconds) => Tick(run.Engine, seconds);

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static int TickUntil(Run run, Func<bool> done, int maxSeconds) => TickUntil(run.Engine, done, maxSeconds);

    private static int TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int i = 1; i <= maxSeconds; i++)
        {
            engine.TickOneSecond();
            if (done())
            {
                return i;
            }
        }

        return -1;
    }
}
