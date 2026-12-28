using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// What an aircraft flies once a low approach is done, at KOAK: IFR traffic off an instrument approach flies a climb-out
/// (runway heading to 2,000 ft above the field, or the airport sidecar's) and goes to departure, and VFR traffic, IFR traffic
/// off a visual approach and a low approach given with a traffic pattern fly the next circuit, as after any touch-and-go or option.
/// </summary>
public class LowApproachClimbOutTests
{
    private const string Ifr = "SWA1234";

    /// <summary>The start on the OAK 30 runway, for <see cref="Fly"/>.</summary>
    private const string Departing = "departing";

    /// <summary>The start on the OAK 30 final, for <see cref="Fly"/>.</summary>
    private const string Arriving = "arriving";

    /// <summary>KOAK's field elevation (9 ft) plus 2,000 ft, rounded up to the next hundred.</summary>
    private const double DefaultClimbOutFt = 2100;

    private const string IfrOnFinalAtOak30 = """
        {
          "id": "low-approach-climb-out",
          "name": "KSJC arrival on final at OAK 30",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "30", "distanceFromRunway": 6 },
              "flightplan": {
                "rules": "IFR", "departure": "KSJC", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    public LowApproachClimbOutTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void IfrOffAnInstrumentApproach_ClimbsOutOnRunwayHeadingTo2000FtAboveTheField()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");

        TickPastTheRunway(engine, Ifr);

        AssertClimbsOut(engine, Oak30().TrueHeading, DefaultClimbOutFt);
    }

    [Fact]
    public void ClosedTrafficThenAnApproachClearanceThenALowApproach_ClimbsOut()
    {
        SimulationEngine engine = Load(IfrOnFinalAtOak30);
        Send(engine, Ifr, "MLT");
        ClearForTheIls30(engine);
        Send(engine, Ifr, "LA");
        Assert.Equal(PatternDirection.Left, Aircraft(engine, Ifr).Pattern.TrafficDirection);

        TickPastTheRunway(engine, Ifr);

        AssertClimbsOut(engine, Oak30().TrueHeading, DefaultClimbOutFt);
    }

    [Fact]
    public void ClimbOut_ClearsTheLandingAndApproachClearances_AndKeepsTheTransferPlan()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);

        Assert.IsType<InitialClimbPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases.LandingClearance);
        Assert.Null(aircraft.Phases.ClearedRunwayId);
        Assert.Null(aircraft.Phases.ActiveApproach);
        Assert.Equal(AfterRunway.Transfer, aircraft.TowerPlan?.AfterRunway);
    }

    [Fact]
    public void ClimbOut_IsHandedToDepartureByTheAiTower()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            IfrOnFinalAtOak30,
            zoa,
            7,
            [tower, approach],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new ObserverBrain(p)
        );
        ClearForTheIls30(engine);
        Send(engine, Ifr, "LA");

        TickPastTheRunway(engine, Ifr);
        AssertClimbsOut(engine, Oak30().TrueHeading, DefaultClimbOutFt);

        string towerId = AiConnectionId.Format(tower.PositionId);
        RecordedCommand transfer = Assert.Single(
            engine.Scenario!.ActionLog.OfType<RecordedCommand>(),
            action => (action.ConnectionId == towerId) && action.Command.StartsWith("CT ", StringComparison.Ordinal)
        );
        Assert.Equal($"CT {approach.Callsign}", transfer.Command);
    }

    [Theory]
    [InlineData("30", 330, 3000)]
    [InlineData(null, 270, 2500)]
    public void SidecarClimbOut_FliesItsHeadingAndAltitude(string? runway, int heading, int altitudeFt)
    {
        using IDisposable scope = WithClimbOut(new ClimbOutInstruction(runway, heading, altitudeFt, null));
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");

        TickPastTheRunway(engine, Ifr);

        AssertClimbsOut(engine, new MagneticHeading(heading).ToTrue(Aircraft(engine, Ifr).Declination), altitudeFt);
    }

    [Fact]
    public void SidecarClimbOutWithNoHeading_FliesRunwayHeadingToItsAltitude()
    {
        using IDisposable scope = WithClimbOut(new ClimbOutInstruction("30", null, 4000, null));
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");

        TickPastTheRunway(engine, Ifr);

        AssertClimbsOut(engine, Oak30().TrueHeading, 4000);
    }

    [Fact]
    public void SnapshotTakenInTheClimbOut_RestoresAndFliesOn()
    {
        using IDisposable scope = WithClimbOut(new ClimbOutInstruction("30", 330, 3000, null));
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        TickPastTheRunway(engine, Ifr);
        Assert.IsType<InitialClimbPhase>(Aircraft(engine, Ifr).Phases?.CurrentPhase);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        Assert.IsType<InitialClimbPhase>(Aircraft(engine, Ifr).Phases?.CurrentPhase);
        AssertClimbsOut(engine, new MagneticHeading(330).ToTrue(Aircraft(engine, Ifr).Declination), 3000);
    }

    [Theory]
    [InlineData("LA")]
    [InlineData("TG")]
    [InlineData("COPT")]
    public void Vfr_FliesTheNextCircuit(string clearance)
    {
        SimulationEngine engine = Load(AiTestFixture.OnFinalAtOak);
        Send(engine, AiTestFixture.Callsign, clearance);

        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, AiTestFixture.Callsign)));
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("COPT")]
    [InlineData("LA MLT")]
    public void IfrOffAnInstrumentApproach_OnAnyOtherClearance_FliesTheNextCircuit(string clearance)
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, clearance);

        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    [Fact]
    public void IfrOffAVisualApproach_FliesTheNextCircuit()
    {
        SimulationEngine engine = Load(IfrOnFinalAtOak30);
        Send(engine, Ifr, "RFIS");
        Send(engine, Ifr, "CVA 30");
        Send(engine, Ifr, "LA");

        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    [Fact]
    public void IfrCancelledAfterTheLowApproachClearance_FliesTheNextCircuit()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        AiTestFixture.Tick(engine, 20);
        Send(engine, Ifr, "CIFR");
        Assert.Equal(AfterRunway.Keep, Aircraft(engine, Ifr).TowerPlan?.AfterRunway);

        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    /// <summary>The IFR flight plan is cancelled while the low approach is flown: its plan is a keep in effect, and it flies the circuit.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(800)]
    public void IfrCancelledDuringTheLowApproach_KeepsAtOnceAndFliesTheNextCircuit(double aboveFt)
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        int before = Aircraft(engine, Ifr).RunwayOperationCount;
        AiTestFixture.TickUntil(engine, Ifr, ac => (ac.RunwayOperationCount > before) && (ac.Altitude >= aboveFt), 600);
        Assert.IsType<LowApproachPhase>(Aircraft(engine, Ifr).Phases?.CurrentPhase);

        Send(engine, Ifr, "CIFR");

        AircraftState aircraft = Aircraft(engine, Ifr);
        TowerPlan plan = aircraft.TowerPlan ?? throw new InvalidOperationException("no tower plan after CIFR");
        Assert.Equal(AfterRunway.Keep, plan.AfterRunway);
        Assert.True(TowerTrafficRoles.InEffect(plan, aircraft.RunwayOperationCount));
        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    [Fact]
    public void FlightPlanAmendedToVfrAfterTheLowApproachClearance_FliesTheNextCircuit()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        CommandResult amended = engine.AmendFlightPlan(Ifr, new FlightPlanAmendment(ClearBeaconCode: false, FlightRules: "VFR"));
        Assert.True(amended.Success, amended.Message);

        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    /// <summary>KASE's runway ends differ by more than 100 ft: the default altitude is above the field, the same off either.</summary>
    [Theory]
    [InlineData("15")]
    [InlineData("33")]
    public void DefaultClimbOutAltitude_IsAboveTheFieldElevation_OffEitherEnd(string runway)
    {
        RunwayInfo ase = NavigationDatabase.Instance.GetRunway("ASE", runway) ?? throw new InvalidOperationException($"ASE {runway} not in navdata");
        string scenario = IfrOnFinalAtOak30
            .Replace("\"OAK\"", "\"ASE\"", StringComparison.Ordinal)
            .Replace("KOAK", "KASE", StringComparison.Ordinal)
            .Replace("\"runway\": \"30\"", $"\"runway\": \"{runway}\"", StringComparison.Ordinal);
        SimulationEngine engine = Load(scenario);
        Send(engine, Ifr, "LA");

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);

        InitialClimbPhase climbOut = Assert.IsType<InitialClimbPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal((int)Math.Ceiling((ase.AirportElevationFt + 2000) / 100) * 100, climbOut.AssignedAltitude);
    }

    /// <summary>A go-around after a bare LA flies the published missed approach, whatever option clearance it replaced.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("TG")]
    [InlineData("COPT")]
    [InlineData("LA MLT")]
    public void GoAroundAfterALowApproachClearance_FliesThePublishedMissedApproach(string? earlier)
    {
        SimulationEngine engine = OnTheIls30();
        if (earlier is not null)
        {
            Send(engine, Ifr, earlier);
        }

        Send(engine, Ifr, "LA");
        AiTestFixture.TickUntil(engine, Ifr, ac => (ac.Phases?.CurrentPhase is FinalApproachPhase) && (ac.Altitude < 900), 600);
        Send(engine, Ifr, "GA");

        AircraftState aircraft = Aircraft(engine, Ifr);
        PhaseList phases = aircraft.Phases ?? throw new InvalidOperationException("no phases after the go-around");
        GoAroundPhase goAround = Assert.Single(phases.Phases.OfType<GoAroundPhase>());
        Assert.False(goAround.ReenterPattern);
        Assert.Contains(phases.Phases, phase => phase is ApproachNavigationPhase { Status: PhaseStatus.Pending });
        Assert.Equal(AfterRunway.Transfer, aircraft.TowerPlan?.AfterRunway);
        Assert.Equal(TransferAt.PastThreshold, aircraft.TowerPlan?.TransferAt);
    }

    [Fact]
    public void ClosedTrafficThenALowApproach_FliesTheNextCircuit()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "MLT");
        // The pattern entry replaces the approach MLT was given on, and leaves the aircraft in closed traffic.
        Send(engine, Ifr, "ELB 30");
        Send(engine, Ifr, "LA");
        Assert.Equal(PatternDirection.Left, Aircraft(engine, Ifr).Phases?.TrafficDirection);

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);
        Assert.True(IsOnAPatternLeg(aircraft));
    }

    [Theory]
    [InlineData("EXT")]
    [InlineData("EXT DOWNWIND")]
    public void ExtendAheadOfAClimbOut_IsRefused(string extend)
    {
        SimulationEngine engine = Load(IfrOnFinalAtOak30);
        Send(engine, Ifr, "MLT");
        ClearForTheIls30(engine);
        Send(engine, Ifr, "LA");

        Assert.False(engine.SendCommand(Ifr, extend).Success);

        AircraftState aircraft = Aircraft(engine, Ifr);
        Assert.False(aircraft.Pattern.ExtendNextUpwind);
        Assert.Null(aircraft.Pattern.PendingEntryModifier);
    }

    [Fact]
    public void ExtendAfterIfrIsCancelledOnALowApproach_ExtendsTheNextUpwind()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        Send(engine, Ifr, "CIFR");
        Send(engine, Ifr, "EXT");
        Assert.True(Aircraft(engine, Ifr).Pattern.ExtendNextUpwind);

        UpwindPhase upwind = Assert.IsType<UpwindPhase>(TickPastTheRunway(engine, Ifr).Phases?.CurrentPhase);
        Assert.True(upwind.IsExtended);
    }

    [Fact]
    public void ClimbOut_DropsTheModifiersQueuedForACircuitItReplaces()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "TG");
        Send(engine, Ifr, "EXT");
        Send(engine, Ifr, "EXT DOWNWIND");
        Assert.True(Aircraft(engine, Ifr).Pattern.ExtendNextUpwind);
        Assert.NotNull(Aircraft(engine, Ifr).Pattern.PendingEntryModifier);
        Send(engine, Ifr, "LA");

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);

        Assert.IsType<InitialClimbPhase>(aircraft.Phases?.CurrentPhase);
        Assert.False(aircraft.Pattern.ExtendNextUpwind);
        Assert.Null(aircraft.Pattern.PendingEntryModifier);
    }

    [Fact]
    public void ClimbOut_KeepsAModifierQueuedForAPatternEntryStillToCome()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        var queued = new PendingEntryModifier(PendingEntryModifierKind.ExtendLeg, PatternEntryLeg.Downwind, ForNextCircuit: false);
        Aircraft(engine, Ifr).Pattern.PendingEntryModifier = queued;

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);

        Assert.IsType<InitialClimbPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(queued, aircraft.Pattern.PendingEntryModifier);
    }

    [Fact]
    public void StatusOfAnAircraftThatWillClimbOut_NamesNoTraffic()
    {
        SimulationEngine engine = Load(IfrOnFinalAtOak30);
        Send(engine, Ifr, "MLT");
        ClearForTheIls30(engine);
        Send(engine, Ifr, "LA");

        AssertStatusNamesNoTraffic(AiTestFixture.TickUntil(engine, Ifr, ac => ac.Phases?.CurrentPhase is FinalApproachPhase, 600));
        AssertStatusNamesNoTraffic(AiTestFixture.TickUntil(engine, Ifr, IsOption, 600));
        AssertStatusNamesNoTraffic(AiTestFixture.TickUntil(engine, Ifr, ac => !IsOption(ac), 600));
    }

    /// <summary>
    /// Whether closed traffic or the climb-out follows the low approach, by the order the controller gave it in. A step is a
    /// command, or: @ILS puts the aircraft on the ILS 30 (<see cref="ClearForTheIls30"/>), @FINAL flies to the
    /// next final, @FLOWN flies the low approach or option to its end.
    /// </summary>
    [Theory]
    [InlineData(Departing, "CTO MLT|@FINAL|TG|LA", true)]
    [InlineData(Departing, "CTO MLT|@FINAL|LA|LA", true)]
    [InlineData(Arriving, "@ILS|TG|@FLOWN|MLT|@FINAL|TG|LA", true)]
    [InlineData(Arriving, "@ILS|LA|MLT|LA", true)]
    [InlineData(Arriving, "@ILS|LA MLT|CAPP I30 OAK|LA", false)]
    [InlineData(Arriving, "@ILS|LA|MLT|CAPP I30 OAK|LA", false)]
    [InlineData(Arriving, "MLT|@ILS|LA", false)]
    [InlineData(Arriving, "@ILS|LA MLT|LA", false)]
    [InlineData(Arriving, "@ILS|LA MLT|@FLOWN|@FINAL|LA", true)]
    [InlineData(Arriving, "@ILS|TG|LA", false)]
    [InlineData(Arriving, "@ILS|COPT|LA", false)]
    [InlineData(Arriving, "DCT VPCOL; ERD 28R|LA MRT", true)]
    [InlineData(Arriving, "MRT 28R|DCT VPCOL; ERD 28R|LA", true)]
    [InlineData(Arriving, "@ILS|TG|@FLOWN|@FINAL|LA", true)]
    [InlineData(Arriving, "@ILS|SG|@FLOWN|@FINAL|LA", true)]
    [InlineData(Arriving, "@ILS|COPT|@FLOWN|@FINAL|LA", true)]
    [InlineData(Arriving, "@ILS|TG|@FLOWN|@FINAL|GA|@FINAL|LA", true)]
    public void AfterTheLowApproach_ClosedTrafficIsRemembered(string start, string steps, bool circuit) =>
        AssertAfterTheLowApproach(Fly(start, "IFR", steps, roundTrip: false), circuit);

    [Theory]
    [InlineData(Departing, "CTO MLT|@FINAL|TG|LA", true)]
    [InlineData(Arriving, "@ILS|LA MLT|CAPP I30 OAK|LA", false)]
    [InlineData(Arriving, "DCT VPCOL; ERD 28R|LA MRT", true)]
    public void AfterTheLowApproach_ClosedTrafficIsRemembered_AcrossSnapshots(string start, string steps, bool circuit) =>
        AssertAfterTheLowApproach(Fly(start, "IFR", steps, roundTrip: true), circuit);

    /// <summary>The restated approach clearance drops the low approach clearance: with no new one the aircraft flies the missed approach.</summary>
    [Theory]
    [InlineData("@ILS|LA MLT|CAPP I30 OAK")]
    [InlineData("@ILS|LA|MLT|CAPP I30 OAK")]
    public void ApproachClearedAgain_WithNoNewLowApproachClearance_FliesTheMissedApproach(string steps)
    {
        SimulationEngine engine = Fly(Arriving, "IFR", steps, roundTrip: false);

        AircraftState aircraft = AiTestFixture.TickUntil(engine, Ifr, ac => IsOption(ac) || (ac.Phases?.CurrentPhase is GoAroundPhase), 600);

        Assert.False(Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase).ReenterPattern);
    }

    /// <summary>A go-around into the pattern leaves the aircraft in closed traffic, whichever way it was given.</summary>
    [Theory]
    [InlineData("@ILS|LA MLT|GA|@FINAL|LA")]
    [InlineData("@ILS|TG|GA MLT|@FINAL|LA")]
    public void GoAroundIntoThePattern_ThenALowApproach_FliesTheNextCircuit(string steps) =>
        AssertAfterTheLowApproach(Fly(Arriving, "IFR", steps, roundTrip: false), circuit: true);

    [Theory]
    [InlineData(Departing, "CTO MLT|@FINAL|TG|LA")]
    [InlineData(Departing, "CTO MLT|@FINAL|LA|LA")]
    [InlineData(Arriving, "@ILS|TG|@FLOWN|MLT|@FINAL|TG|LA")]
    [InlineData(Arriving, "@ILS|LA|MLT|LA")]
    [InlineData(Arriving, "@ILS|LA MLT|CAPP I30 OAK|LA")]
    [InlineData(Arriving, "@ILS|LA|MLT|CAPP I30 OAK|LA")]
    [InlineData(Arriving, "MLT|@ILS|LA")]
    [InlineData(Arriving, "@ILS|LA MLT|LA")]
    [InlineData(Arriving, "@ILS|LA MLT|@FLOWN|@FINAL|LA")]
    [InlineData(Arriving, "@ILS|TG|LA")]
    [InlineData(Arriving, "@ILS|COPT|LA")]
    [InlineData(Arriving, "DCT VPCOL; ERD 28R|LA MRT")]
    [InlineData(Arriving, "MRT 28R|DCT VPCOL; ERD 28R|LA")]
    public void AfterTheLowApproach_VfrTrafficFliesTheCircuit(string start, string steps) =>
        AssertAfterTheLowApproach(Fly(start, "VFR", steps, roundTrip: false), circuit: true);

    [Fact]
    public void FlightPlanAmendedToVfrAfterTheLowApproachClearance_KeepsAndIsPatternTrafficInTheCircuit()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        AmendToVfr(engine);
        Assert.Equal(AfterRunway.Keep, Aircraft(engine, Ifr).TowerPlan?.AfterRunway);

        AircraftState aircraft = TickPastTheRunway(engine, Ifr);

        Assert.True(IsOnAPatternLeg(aircraft));
        Assert.Equal(TowerTrafficRole.Pattern, TowerTrafficRoles.RoleOf(aircraft, engine.Scenario!.StudentPosition));
    }

    [Fact]
    public void FlightPlanAmendedToVfrDuringTheLowApproach_KeepsAtOnceAndFliesTheNextCircuit()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        int before = Aircraft(engine, Ifr).RunwayOperationCount;
        AiTestFixture.TickUntil(engine, Ifr, ac => ac.RunwayOperationCount > before, 600);
        Assert.IsType<LowApproachPhase>(Aircraft(engine, Ifr).Phases?.CurrentPhase);

        AmendToVfr(engine);

        AircraftState aircraft = Aircraft(engine, Ifr);
        TowerPlan plan = aircraft.TowerPlan ?? throw new InvalidOperationException("no tower plan after the amendment");
        Assert.Equal(AfterRunway.Keep, plan.AfterRunway);
        Assert.True(TowerTrafficRoles.InEffect(plan, aircraft.RunwayOperationCount));
        Assert.True(IsOnAPatternLeg(TickPastTheRunway(engine, Ifr)));
    }

    [Theory]
    [InlineData("LA; OTG FH 270, CM 30", 270, 3000)]
    [InlineData("LA; OTG TR 360, CM 60", 360, 6000)]
    public void LowApproachWithAnOnTheGoInstruction_KeepsTheApproachAndClimbsOutAsSaid(string command, int heading, int altitudeFt)
    {
        SimulationEngine engine = OnTheIls30();

        Send(engine, Ifr, command);

        Assert.NotNull(Aircraft(engine, Ifr).Phases?.ActiveApproach);
        TickPastTheRunway(engine, Ifr);
        AssertClimbsOut(engine, ClimbOutHeading(engine, heading), altitudeFt);
    }

    [Fact]
    public void OnTheGoInstructionSaidLaterOnFinal_IsFlownOnTheClimbOut()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA");
        TickToShortFinal(engine);

        Send(engine, Ifr, "OTG FH 270, CM 30");

        TickPastTheRunway(engine, Ifr);
        AssertClimbsOut(engine, ClimbOutHeading(engine, 270), 3000);
    }

    /// <summary>200 is more than half a circle right of runway 30, so only the said direction takes the aircraft right.</summary>
    [Theory]
    [InlineData(360)]
    [InlineData(200)]
    public void OnTheGoRightTurn_TurnsRight(int heading)
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, $"LA; OTG TR {heading}, CM 60");
        TickPastTheRunway(engine, Ifr);

        AircraftState aircraft = AiTestFixture.TickUntil(engine, Ifr, ac => ac.TrueHeading.AbsAngleTo(Oak30().TrueHeading) > 15, 120);

        double turnedRight = (aircraft.TrueHeading.Degrees - Oak30().TrueHeading.Degrees + 360) % 360;
        Assert.InRange(turnedRight, 15, 90);
    }

    [Fact]
    public void OnTheGoInstructionSnapshottedOnFinal_IsFlownAfterTheRestore()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA; OTG FH 270, CM 30");
        TickToShortFinal(engine);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        TickPastTheRunway(engine, Ifr);
        AssertClimbsOut(engine, ClimbOutHeading(engine, 270), 3000);
    }

    /// <summary>
    /// OTG also fires after a go-around. The published missed approach keeps the lateral path, so of the instruction only the
    /// altitude is flown.
    /// </summary>
    [Fact]
    public void GoAroundWithAnOnTheGoInstruction_TakesItsAltitudeAndStaysOnTheMissedApproach()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA; OTG FH 270, CM 30");
        TickToShortFinal(engine);
        Send(engine, Ifr, "GA");

        AircraftState aircraft = AiTestFixture.TickUntil(engine, Ifr, ac => !HasQueuedInstruction(ac), 600);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        AiTestFixture.Tick(engine, 200);

        aircraft = Aircraft(engine, Ifr);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(3000, aircraft.Altitude, 20.0);
        Assert.True(aircraft.TrueHeading.AbsAngleTo(ClimbOutHeading(engine, 270)) > 15, "the go-around left the missed approach");
    }

    [Fact]
    public void ClearedToLandAfterTheOnTheGoInstruction_NeverFliesIt()
    {
        SimulationEngine engine = OnTheIls30();
        Send(engine, Ifr, "LA; OTG FH 270, CM 30");
        TickToShortFinal(engine);
        CommandBlock instruction = Assert.Single(Aircraft(engine, Ifr).Queue.Blocks, block => !block.IsApplied);

        Send(engine, Ifr, "CLAND");
        AiTestFixture.Tick(engine, 300);

        AircraftState aircraft = Aircraft(engine, Ifr);
        Assert.True(aircraft.IsOnGround);
        Assert.False(instruction.IsApplied);
        Assert.False(HasQueuedInstruction(aircraft));
    }

    /// <summary>In a VFR pattern the next circuit keeps the lateral path, so of the instruction only the altitude is taken.</summary>
    [Fact]
    public void VfrPatternWithAnOnTheGoInstruction_TakesItsAltitudeAndFliesTheCircuit()
    {
        SimulationEngine engine = Load(AiTestFixture.OnFinalAtOak);
        Send(engine, AiTestFixture.Callsign, "LA; OTG FH 270, CM 30");

        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => !HasQueuedInstruction(ac), 900);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is DownwindPhase, 600);

        Assert.Equal(3000, aircraft.Targets.AssignedAltitude);
        Assert.True(aircraft.TrueHeading.AbsAngleTo(new MagneticHeading(270).ToTrue(aircraft.Declination)) > 30, "not flying the circuit");
    }

    private static bool HasQueuedInstruction(AircraftState aircraft) => aircraft.Queue.Blocks.Exists(block => !block.IsApplied);

    private static TrueHeading ClimbOutHeading(SimulationEngine engine, int magnetic) =>
        new MagneticHeading(magnetic).ToTrue(Aircraft(engine, Ifr).Declination);

    /// <summary>Flies down the final to below 900 ft, still short of the runway.</summary>
    private static void TickToShortFinal(SimulationEngine engine) =>
        AiTestFixture.TickUntil(engine, Ifr, ac => (ac.Phases?.CurrentPhase is FinalApproachPhase) && (ac.Altitude < 900), 600);

    private static void AmendToVfr(SimulationEngine engine)
    {
        CommandResult amended = engine.AmendFlightPlan(Ifr, new FlightPlanAmendment(ClearBeaconCode: false, FlightRules: "VFR"));
        Assert.True(amended.Success, amended.Message);
    }

    private static SimulationEngine Fly(string start, string rules, string steps, bool roundTrip)
    {
        string scenario = (start == Departing) ? LocalRulesTests.RvSidDepartureOn30 : IfrOnFinalAtOak30;
        SimulationEngine engine = Load(scenario.Replace("\"rules\": \"IFR\"", $"\"rules\": \"{rules}\"", StringComparison.Ordinal));
        foreach (string step in steps.Split('|'))
        {
            Take(engine, step);
            if (roundTrip)
            {
                string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
                engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);
            }
        }

        return engine;
    }

    private static void Take(SimulationEngine engine, string step)
    {
        switch (step)
        {
            case "@ILS":
                ClearForTheIls30(engine);
                break;
            case "@FINAL":
                AiTestFixture.TickUntil(engine, Ifr, ac => ac.Phases?.CurrentPhase is FinalApproachPhase, 1800);
                break;
            case "@FLOWN":
                TickPastTheRunway(engine, Ifr);
                break;
            default:
                Send(engine, Ifr, step);
                break;
        }
    }

    private static void AssertAfterTheLowApproach(SimulationEngine engine, bool circuit)
    {
        AircraftState aircraft = AiTestFixture.TickUntil(engine, Ifr, ac => ac.Phases?.CurrentPhase is FinalApproachPhase, 1800);
        string status = AircraftStatusDescriber.Describe(aircraft, AircraftStatusContext.None).Text;
        Assert.True(circuit == status.Contains("closed traffic", StringComparison.OrdinalIgnoreCase), status);

        aircraft = AiTestFixture.TickUntil(engine, Ifr, IsOption, 1800);
        Assert.IsType<LowApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(circuit, aircraft.Phases.TrafficDirection is not null);
        Assert.Equal(circuit, engine.SendCommand(Ifr, "EXT").Success);

        aircraft = AiTestFixture.TickUntil(engine, Ifr, ac => !IsOption(ac), 600);
        Assert.True(circuit == IsOnAPatternLeg(aircraft), $"on {aircraft.Phases?.CurrentPhase?.Name} after the low approach");
        Assert.Equal(!circuit, aircraft.Phases?.CurrentPhase is InitialClimbPhase);
    }

    private static void AssertStatusNamesNoTraffic(AircraftState aircraft)
    {
        string status = AircraftStatusDescriber.Describe(aircraft, AircraftStatusContext.None).Text;
        Assert.DoesNotContain("traffic", status, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The real navdata with one climb-out in OAK's sidecar and nothing else in it.</summary>
    private static IDisposable WithClimbOut(ClimbOutInstruction climbOut) =>
        NavigationDatabase.ScopedOverride(
            NavigationDatabase.Instance.WithAirportSidecars(new AirportSidecarCatalog([new AirportSidecar("KOAK") { ClimbOuts = [climbOut] }]))
        );

    private static SimulationEngine Load(string scenarioJson)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(scenarioJson, 7, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        return engine;
    }

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");

    private static void Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static RunwayInfo Oak30() =>
        NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");

    /// <summary>The IFR B738 cleared for the ILS on the OAK 30 final.</summary>
    private static SimulationEngine OnTheIls30()
    {
        SimulationEngine engine = Load(IfrOnFinalAtOak30);
        ClearForTheIls30(engine);
        return engine;
    }

    /// <summary>
    /// Puts the aircraft 6 nm out on the OAK 30 final approach course, level at an assigned 1,900 ft (on the glideslope, and below
    /// the climb-out altitude) at 170 kt, and clears it for the ILS.
    /// </summary>
    private static void ClearForTheIls30(SimulationEngine engine)
    {
        AircraftState aircraft = Aircraft(engine, Ifr);
        RunwayInfo runway = Oak30();
        aircraft.Position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            6
        );
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.Altitude = 1900;
        aircraft.VerticalSpeed = 0;
        aircraft.Targets.TargetAltitude = 1900;
        aircraft.Targets.AssignedAltitude = 1900;
        aircraft.IndicatedAirspeed = 170;
        aircraft.Targets.TargetSpeed = 170;
        Send(engine, Ifr, "CAPP I30 OAK");
    }

    private static bool IsOption(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is TouchAndGoPhase or StopAndGoPhase or LowApproachPhase;

    private static bool IsOnAPatternLeg(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is UpwindPhase or CrosswindPhase or DownwindPhase or BasePhase;

    /// <summary>Ticks through the final and the low approach or option, to the first second on whatever follows it.</summary>
    private static AircraftState TickPastTheRunway(SimulationEngine engine, string callsign)
    {
        AiTestFixture.TickUntil(engine, callsign, IsOption, 600);
        return AiTestFixture.TickUntil(engine, callsign, ac => !IsOption(ac), 600);
    }

    /// <summary>
    /// Flies five minutes on from the end of the low approach: no pattern leg is ever current, and the aircraft ends level at
    /// <paramref name="altitudeFt"/> on <paramref name="heading"/>.
    /// </summary>
    private static void AssertClimbsOut(SimulationEngine engine, TrueHeading heading, double altitudeFt)
    {
        for (int t = 0; t < 300; t++)
        {
            AircraftState climbing = Aircraft(engine, Ifr);
            Assert.False(IsOnAPatternLeg(climbing), $"on the {climbing.Phases?.CurrentPhase?.Name} leg {t}s after the low approach");
            AiTestFixture.Tick(engine, 1);
        }

        AircraftState aircraft = Aircraft(engine, Ifr);
        Assert.Equal(altitudeFt, aircraft.Altitude, 20.0);
        double offHeading = aircraft.TrueHeading.AbsAngleTo(heading);
        Assert.True(offHeading < 2, $"{offHeading:F1} degrees off the climb-out heading");
    }
}
