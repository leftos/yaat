using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// <see cref="PositionJurisdiction"/> over a real OAK departure from parking to the air: Ground owns the movement area,
/// Local owns the runway and its traffic, an AI radar position owns what it tracks, and another airport is nobody's.
/// </summary>
public class PositionJurisdictionTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public PositionJurisdictionTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Departure_MovesFromGround_ToLocal_ThroughTheTakeoff()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        string? resolve(AircraftState ac) => Resolve(engine, ac, staffed)?.Callsign;

        Assert.Equal("OAK_GND", resolve(engine.FindAircraft(AiTestFixture.Callsign)!));

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        AircraftState taxiing = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is TaxiingPhase, 30);
        Assert.Equal("OAK_GND", resolve(taxiing));

        AircraftState holdingShort = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 900);
        Assert.Equal("OAK_TWR", resolve(holdingShort));

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CTO").Success);
        AircraftState rolling = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is TakeoffPhase, 120);
        Assert.Equal("OAK_TWR", resolve(rolling));

        AircraftState climbing = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => !ac.IsOnGround, 120);
        Assert.Equal("OAK_TWR", resolve(climbing));
    }

    [Fact]
    public void Arrival_OnFinal_IsLocals()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, _zoa, 7, []);
        AiTestFixture.Tick(engine, 2);

        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("OAK_TWR", Resolve(engine, aircraft, Staffed())?.Callsign);
    }

    [Fact]
    public void AirborneTrack_OwnedByAnAiRadarPosition_IsThatPositions_AndAHumanOwnedTrackIsNobodys()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        AiPositionConfig approach = staffed.Single(p => p.Callsign == "NCT_APP");
        AircraftState cruising = AiTestFixture.Airborne("AAL1", 37.9, -122.0, 8000);

        Assert.Null(Resolve(engine, cruising, staffed));

        cruising.Track.Owner = approach.Identity;
        Assert.Equal("NCT_APP", Resolve(engine, cruising, staffed)?.Callsign);

        // The solo student holds the track: the AI does not act for a human, whatever the phase family says.
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = approach.Identity;
        Assert.Null(Resolve(engine, cruising, staffed));
    }

    [Fact]
    public void AircraftAtAnotherAirport_IsNotTheOakCabs()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState atSfo = AiTestFixture.Airborne("UAL2", 37.62, -122.38, 1200);
        atSfo.AirportId = "SFO";
        atSfo.FlightPlan.Destination = "KSFO";
        atSfo.Phases = new PhaseList();
        atSfo.Phases.Add(new FinalApproachPhase());

        Assert.Null(Resolve(engine, atSfo, [TestAiPositions.OakGround(_zoa), TestAiPositions.OakTower(_zoa)]));
    }

    [Fact]
    public void WorldView_SortsByCallsign_AndGroupsByPosition()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        AiPositionConfig approach = staffed.Single(p => p.Callsign == "NCT_APP");
        AircraftState b = AiTestFixture.Airborne("B", 37.9, -122.0, 8000);
        AircraftState a = AiTestFixture.Airborne("A", 37.8, -122.1, 9000);
        a.Track.Owner = approach.Identity;
        b.Track.Owner = approach.Identity;
        AircraftState parked = engine.FindAircraft(AiTestFixture.Callsign)!;

        AiWorldView view = AiTestFixture.Context(engine, [parked, b, a], staffed, 0, [], new EngineAiCommandSink(engine)).View;

        Assert.Equal(["A", "B", AiTestFixture.Callsign], view.Snapshot.Select(ac => ac.Callsign));
        Assert.Equal(["A", "B"], view.Jurisdiction(approach).Select(ac => ac.Callsign));
        Assert.Equal([AiTestFixture.Callsign], view.Jurisdiction(staffed.Single(p => p.Callsign == "OAK_GND")).Select(ac => ac.Callsign));
        Assert.Empty(view.Jurisdiction(staffed.Single(p => p.Callsign == "OAK_TWR")));
    }

    private IReadOnlyList<AiPositionConfig> Staffed() =>
        [TestAiPositions.OakGround(_zoa!), TestAiPositions.OakTower(_zoa!), TestAiPositions.NorCalApproach(_zoa!)];

    [Fact]
    public void ApproachOnlyStaffing_KeepsItsRadarOwnedArrival_ThroughFinal()
    {
        if (_zoa is null)
        {
            return;
        }

        // Nobody plays the tower: the AI approach that owns the track stays responsible on final instead of the
        // aircraft dropping out of every jurisdiction.
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, _zoa, 7, []);
        AiTestFixture.Tick(engine, 2);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);

        Assert.Null(Resolve(engine, aircraft, [approach]));
        aircraft.Track.Owner = approach.Identity;
        Assert.Equal("NCT_APP", Resolve(engine, aircraft, [approach])?.Callsign);
    }

    [Fact]
    public void OnTheRunway_AlongItIsLocals_AcrossItIsGrounds()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        RunwayInfo runway = RunwayOccupancy.AirportRunways("OAK").Single(r => r.Id.End1 == "28R" || r.Id.End2 == "28R");
        var onRunway = new AircraftState
        {
            Callsign = "N9",
            AircraftType = "C172",
            Position = new LatLon((runway.Lat1 + runway.Lat2) / 2, (runway.Lon1 + runway.Lon2) / 2),
            TrueHeading = runway.TrueHeading1,
            TrueTrack = runway.TrueHeading1,
            IsOnGround = true,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "VFR",
                Departure = "KOAK",
                Destination = "KOAK",
            },
            Phases = new PhaseList(),
        };
        onRunway.Phases.Add(new HoldingInPositionPhase());

        // Holding on the runway, aligned with it: local control's (7110.65 3-1-3.a.4) even though the phase is a ground hold.
        Assert.Equal("OAK_TWR", Resolve(engine, onRunway, Staffed())?.Callsign);

        onRunway.TrueHeading = new TrueHeading(runway.TrueHeading1.Degrees + 90);
        onRunway.TrueTrack = onRunway.TrueHeading;
        Assert.Equal("OAK_GND", Resolve(engine, onRunway, Staffed())?.Callsign);
    }

    [Fact]
    public void FoulerPastTheBar_IsNotSentToLocal()
    {
        // Jurisdiction stays on the pavement rule: an aircraft with its nose over a 28R hold line, off the pavement and with no
        // cab phase, is not on the runway, so its runway use does not make it local control's.
        if ((_zoa is null) || (RunwayBarFixture.RunwayBar("KOAK", "28R") is not { } oak))
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState fouler = RunwayOccupancyTests.SquareToTheMarking(oak.Runway, oak.Bar, "C172", facingRunway: true, 15.0, alongFt: 0);
        fouler.Callsign = "N9";
        fouler.FlightPlan = new AircraftFlightPlan
        {
            FlightRules = "VFR",
            Departure = "KOAK",
            Destination = "KOAK",
        };
        fouler.Phases = new PhaseList();
        RunwayUse? use = RunwayOccupancy.ClassifyBest(fouler, RunwayOccupancy.AirportRunways("OAK"), engine.ResolveGroundLayout(fouler));
        Assert.Equal(RunwayUseKind.Fouling, use?.Kind);

        Assert.Null(Resolve(engine, fouler, Staffed()));
    }

    [Fact]
    public void AssignedToAHumanConnection_IsNobodys()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState parked = engine.FindAircraft(AiTestFixture.Callsign)!;
        var staffing = new HeadlessAiStaffing(Staffed(), engine.Scenario!);

        Assert.NotNull(PositionJurisdiction.Resolve(parked, AiTestFixture.Jurisdiction(engine, staffing) with { IsAssignedToHuman = _ => false }));
        Assert.Null(PositionJurisdiction.Resolve(parked, AiTestFixture.Jurisdiction(engine, staffing) with { IsAssignedToHuman = _ => true }));
    }

    [Fact]
    public void SidDeparture_StaysLocals_UntilItIsTunedToARadarPosition()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        AiPositionConfig approach = staffed.Single(p => p.Callsign == "NCT_APP");
        SimulationEngine engine = AiTestFixture.Load(LocalRulesTests.RvSidDepartureOn30.Replace("NIMI6 OAK SAU", "CNDEL5 SUSEY"), _zoa, 7, []);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        AircraftState onSid = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => ac.Phases?.CurrentPhase is DepartureProcedurePhase,
            600
        );
        // No cab phase family: the traffic role keeps it Local's (7110.65 3-9-3.b.1: the tower transfers it).
        Assert.Null(PositionJurisdiction.RoleForPhase(onSid.Phases!.CurrentPhase!));
        Assert.Equal("OAK_TWR", Resolve(engine, onSid, staffed)?.Callsign);

        onSid.TunedPosition = approach.Identity;
        onSid.Track.Owner = approach.Identity;
        Assert.Equal("NCT_APP", Resolve(engine, onSid, staffed)?.Callsign);
    }

    [Fact]
    public void RadarArrivalFarOut_WithAFullStopPlan_StaysTheRadarPositions()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        AiPositionConfig approach = staffed.Single(p => p.Callsign == "NCT_APP");
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        LatLon farOut = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            30
        );
        AircraftState arrival = AiTestFixture.Airborne("AAL1", farOut.Lat, farOut.Lon, 8000);
        arrival.Track.Owner = approach.Identity;
        // What an approach clearance writes, however far out (7110.65 5-9-4 NOTE).
        arrival.TowerPlan = new TowerPlan(AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, runway, 0, Immediate: false, ClosedTraffic.None);

        Assert.Equal("NCT_APP", Resolve(engine, arrival, staffed)?.Callsign);
    }

    [Fact]
    public void DepartureSentToTheRadarStudent_IsNotLocals_ButWithNoStudentOrAGroundStudentIs()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState departure = AirborneOffOak30("SWA1", AfterRunway.Transfer);
        Assert.Null(departure.TunedPosition);
        Assert.Equal("OAK_TWR", Resolve(engine, departure, staffed)?.Callsign);

        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = TestAiPositions.OakGround(_zoa).Identity;
        scenario.StudentPositionType = "GND";
        Assert.Equal("OAK_TWR", Resolve(engine, departure, staffed)?.Callsign);

        // The AI Tower's CT to the radar student put the pilot on the student's frequency (tuned to nothing): transferred.
        scenario.StudentPosition = staffed.Single(p => p.Callsign == "NCT_APP").Identity;
        scenario.StudentPositionType = "APP";
        Assert.NotEqual("OAK_TWR", Resolve(engine, departure, staffed)?.Callsign);

        MakeCurrent(departure, InitialClimb());
        Assert.NotEqual("OAK_TWR", Resolve(engine, departure, staffed)?.Callsign);
    }

    [Fact]
    public void PatternTrafficTunedToNothing_IsLocals_WithNoStudent()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState closedTraffic = AirborneOffOak30("N152SP", AfterRunway.Keep);
        Assert.Null(closedTraffic.TunedPosition);

        Assert.Equal("OAK_TWR", Resolve(engine, closedTraffic, Staffed())?.Callsign);
    }

    [Theory]
    [InlineData("departure")]
    [InlineData("missed approach")]
    public void TransferredDeparture_StillInACabPhase_IsTheRadarPositions(string kind)
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> staffed = Staffed();
        AiPositionConfig approach = staffed.Single(p => p.Callsign == "NCT_APP");
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AircraftState departure = AirborneOffOak30("SWA1", AfterRunway.Transfer);
        Phase phase = (kind == "departure") ? InitialClimb() : new GoAroundPhase();
        MakeCurrent(departure, phase);

        // Before the tower's CT it is the tower's, whatever the phase.
        Assert.Equal("OAK_TWR", Resolve(engine, departure, staffed)?.Callsign);

        departure.TunedPosition = approach.Identity;
        departure.Track.Owner = approach.Identity;
        Assert.Same(phase, departure.Phases?.CurrentPhase);
        Assert.Equal("NCT_APP", Resolve(engine, departure, staffed)?.Callsign);
    }

    [Theory]
    [InlineData("OAK_GND", true, "OAK_GND")]
    [InlineData("OAK_GND", false, "OAK_TWR")]
    [InlineData("OAK_TWR", true, "OAK_TWR")]
    [InlineData(null, true, "OAK_TWR")]
    public void AtTheDepartureBar_IsLocals_UnlessStillOnAStaffedGroundsFrequency(string? tunedTo, bool groundStaffed, string responsible)
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AiPositionConfig> all = Staffed();
        SimulationEngine engine = AiTestFixture.Load(
            AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\"", StringComparison.Ordinal),
            _zoa,
            7,
            []
        );
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState departure = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
        departure.TunedPosition = (tunedTo is null) ? null : all.Single(p => p.Callsign == tunedTo).Identity;

        AiPositionConfig[] staffed = [.. all.Where(p => groundStaffed || (p.Role != ControlRole.Ground))];
        Assert.Equal(responsible, Resolve(engine, departure, staffed)?.Callsign);
    }

    /// <summary>A pilot tuned to nothing was never sent to the tower: at a person's tower that stays Ground's to do.</summary>
    [Theory]
    [InlineData("OAK_TWR", "OAK_GND")]
    [InlineData(null, null)]
    public void AtTheDepartureBar_TunedToNothing_WithNoAiTower_IsGrounds_OnlyWhereAPersonWorksTheTower(string? student, string? responsible)
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak.Replace("\"SIG1\"", "\"29\"", StringComparison.Ordinal), _zoa, 7, []);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState departure = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
        departure.TunedPosition = null;
        engine.Scenario!.SoloTrainingMode = student is not null;
        engine.Scenario.StudentPosition = (student is null) ? null : TestAiPositions.OakTower(_zoa).Identity;

        Assert.Equal(responsible, Resolve(engine, departure, [TestAiPositions.OakGround(_zoa)])?.Callsign);
    }

    private static InitialClimbPhase InitialClimb() => new() { Departure = new DefaultDeparture(), CruiseAltitude = 5000 };

    private static void MakeCurrent(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList { AssignedRunway = aircraft.TowerPlan!.Runway };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
    }

    /// <summary>An airborne aircraft 2 nm past the OAK 30 end under an immediate plan for OAK 30, tuned to nothing.</summary>
    private static AircraftState AirborneOffOak30(string callsign, AfterRunway afterRunway)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        LatLon position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, 2);
        AircraftState aircraft = AiTestFixture.Airborne(callsign, position.Lat, position.Lon, 2500);
        aircraft.TowerPlan = new TowerPlan(afterRunway, TransferAt.RunwayEndHalfMile, runway, 0, Immediate: true, ClosedTraffic.None);
        return aircraft;
    }

    private static AiPositionConfig? Resolve(SimulationEngine engine, AircraftState aircraft, IReadOnlyList<AiPositionConfig> staffed)
    {
        var staffing = new HeadlessAiStaffing(staffed, engine.Scenario!);
        return PositionJurisdiction.Resolve(aircraft, AiTestFixture.Jurisdiction(engine, staffing));
    }
}
