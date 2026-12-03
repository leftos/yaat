using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

public sealed class PilotInitialContactEligibilityTests
{
    private static readonly TrackOwner StudentTower = TrackOwner.CreateStars("SFO_TWR", "SFO", 3, "T");
    private static readonly TrackOwner StudentApproach = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");
    private static readonly TrackOwner OtherApproach = TrackOwner.CreateStars("NCT_APP", "NCT", 5, "B");
    private static readonly TrackOwner OtherCenter = TrackOwner.CreateEram("ZOA_CTR", "ZOA", "C");

    [Fact]
    public void CanInitiate_TowerStudent_AllowsPendingHandoff()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;
        aircraft.Track.HandoffPeer = StudentTower;

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, Context(StudentTower, "TWR"));

        Assert.True(allowed);
    }

    [Fact]
    public void CanInitiate_ApproachStudent_RequiresAcceptedHandoff()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = TrackOwner.CreateStars("ZOA_CTR", "ZOA", 1, "C");
        aircraft.Track.HandoffPeer = StudentApproach;

        bool pendingAllowed = PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, Context(StudentApproach, "APP"));

        aircraft.Track.Owner = StudentApproach;
        aircraft.Track.HandoffPeer = null;
        bool acceptedAllowed = PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, Context(StudentApproach, "APP"));

        Assert.False(pendingAllowed);
        Assert.True(acceptedAllowed);
    }

    [Fact]
    public void CanInitiate_TowerStudent_BlocksOtherOwnerWithoutHandoffOrSopException()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, Context(StudentTower, "TWR"));

        Assert.False(allowed);
    }

    [Fact]
    public void CanInitiate_TowerStudent_BlocksSameCallsignOwnerOfAnotherFacility()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = StudentTower with { FacilityId = "ZLA" };

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(aircraft, Context(StudentTower, "TWR"));

        Assert.False(allowed);
    }

    [Fact]
    public void CanInitiate_TowerStudent_AllowsConfiguredApproachToTowerTransferWithoutTrackHandoff()
    {
        AircraftState aircraft = MakeAircraft(destination: "KSFO");
        aircraft.Track.Owner = OtherApproach;
        var transfers = new InitialContactTransferCatalog([
            new InitialContactTransferRule
            {
                ArtccId = "ZOA",
                AirportId = "SFO",
                FromPositionType = "APP",
                ToCallsign = "SFO_TWR",
                Timing = InitialContactTransferTiming.NoHandoffNecessary,
                ContactAllowedWhen = "noHandoffNecessary",
            },
        ]);

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentTower, "TWR", "ZOA", "KSFO", transfers)
        );

        Assert.True(allowed);
    }

    [Fact]
    public void CanInitiate_CustomArtccRulesOverrideFallbackDefaults()
    {
        AircraftState aircraft = MakeAircraft(destination: "KSFO");
        aircraft.Track.Owner = OtherApproach;
        aircraft.Track.HandoffPeer = StudentTower;
        var transfers = new InitialContactTransferCatalog([
            new InitialContactTransferRule
            {
                ArtccId = "ZOA",
                FromPositionType = "APP",
                ToPositionType = "APP",
                Timing = InitialContactTransferTiming.HandoffAccepted,
                ContactAllowedWhen = "handoffAccepted",
            },
        ]);

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentTower, "TWR", "ZOA", "KSFO", transfers)
        );

        Assert.False(allowed);
    }

    [Fact]
    public void CanInitiate_FallbackDefaultsApplyWhenArtccHasNoCustomRules()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;
        aircraft.Track.HandoffPeer = StudentTower;
        var transfers = new InitialContactTransferCatalog([]);

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentTower, "TWR", "ZAB", "KSFO", transfers)
        );

        Assert.True(allowed);
    }

    [Fact]
    public void CanInitiate_FallbackDefaultsAllowCenterToTowerOnInitiatedHandoff()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherCenter;
        aircraft.Track.HandoffPeer = StudentTower;
        var transfers = new InitialContactTransferCatalog([]);

        bool allowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentTower, "TWR", "ZAB", "KSFO", transfers)
        );

        Assert.True(allowed);
    }

    [Fact]
    public void CanInitiate_CustomRulesRequireAcceptedCenterToApproachHandoff()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherCenter;
        aircraft.Track.HandoffPeer = StudentApproach;
        var transfers = new InitialContactTransferCatalog([
            new InitialContactTransferRule
            {
                ArtccId = "ZOA",
                FromPositionType = "CTR",
                ToPositionType = "APP",
                Timing = InitialContactTransferTiming.HandoffAccepted,
                ContactAllowedWhen = "handoffAccepted",
            },
        ]);

        bool pendingAllowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentApproach, "APP", "ZOA", "KSFO", transfers)
        );

        aircraft.Track.Owner = StudentApproach;
        aircraft.Track.HandoffPeer = null;
        bool acceptedAllowed = PilotInitialContactEligibility.CanInitiateWithStudent(
            aircraft,
            new InitialContactEligibilityContext(StudentApproach, "APP", "ZOA", "KSFO", transfers)
        );

        Assert.False(pendingAllowed);
        Assert.True(acceptedAllowed);
    }

    [Fact]
    public void RegisterControllerContact_NoHandoff_WorkingCommand_EstablishesTwoWayComms()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach; // owned by approach, never handed off to the tower student

        PilotInitialContactEligibility.RegisterControllerContact(
            aircraft,
            TowerStudentScenario(),
            Compound(new DirectToCommand([new ResolvedFix("VPCBT", 37.7197, -122.1064)], [], 1))
        );

        Assert.True(aircraft.HasControllerAcknowledgedInitialContact);
        Assert.True(aircraft.HasMadeInitialContact);
    }

    [Fact]
    public void RegisterControllerContact_NoHandoff_DirectedReportRequest_EstablishesTwoWayComms()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;

        PilotInitialContactEligibility.RegisterControllerContact(aircraft, TowerStudentScenario(), Compound(new SayAltitudeCommand()));

        Assert.True(aircraft.HasControllerAcknowledgedInitialContact);
        // A directed report request (say altitude/speed/heading/position/...) is answered on
        // frequency, so it establishes the two-way communication that lets the aircraft into Class C.
        Assert.True(aircraft.HasMadeInitialContact);
    }

    [Fact]
    public void RegisterControllerContact_NoHandoff_VerbatimSayBroadcast_DoesNotEstablishInitialContact()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;

        PilotInitialContactEligibility.RegisterControllerContact(aircraft, TowerStudentScenario(), Compound(new SayCommand("traffic in sight")));

        Assert.True(aircraft.HasControllerAcknowledgedInitialContact);
        // Dictating verbatim text for the aircraft to broadcast is not the controller
        // establishing communication with the pilot, so it does not release the hold.
        Assert.False(aircraft.HasMadeInitialContact);
    }

    [Fact]
    public void RegisterControllerContact_NoHandoff_ShowQueued_DoesNotEstablishInitialContact()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;

        PilotInitialContactEligibility.RegisterControllerContact(aircraft, TowerStudentScenario(), Compound(new ShowQueuedCommand()));

        Assert.True(aircraft.HasControllerAcknowledgedInitialContact);
        // SHOW is a display-only readout of queued commands, not a radio transmission.
        Assert.False(aircraft.HasMadeInitialContact);
    }

    [Fact]
    public void RegisterControllerContact_PilotCanInitiate_LeavesCheckInToThePilot()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Track.Owner = OtherApproach;
        aircraft.Track.HandoffPeer = StudentTower; // handoff inbound → the pilot will check in normally

        PilotInitialContactEligibility.RegisterControllerContact(
            aircraft,
            TowerStudentScenario(),
            Compound(new DirectToCommand([new ResolvedFix("VPCBT", 37.7197, -122.1064)], [], 1))
        );

        Assert.True(aircraft.HasControllerAcknowledgedInitialContact);
        Assert.False(aircraft.HasMadeInitialContact);
    }

    private static SimScenarioState TowerStudentScenario() =>
        new()
        {
            ScenarioId = "test",
            ScenarioName = "test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            ArtccId = "ZOA",
            PrimaryAirportId = "KSFO",
            StudentPosition = StudentTower,
            StudentPositionType = "TWR",
            InitialContactTransfers = InitialContactTransferCatalog.Empty,
        };

    private static CompoundCommand Compound(params ParsedCommand[] commands) => new([new ParsedBlock(null, [.. commands])]);

    private static AircraftState MakeAircraft(string destination = "") =>
        new()
        {
            Callsign = "AAL123",
            AircraftType = "B738",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(280),
            FlightPlan = new AircraftFlightPlan { FlightRules = "IFR", Destination = destination },
        };

    private static InitialContactEligibilityContext Context(TrackOwner student, string studentPositionType) =>
        new(student, studentPositionType, "ZOA", "KSFO", InitialContactTransferCatalog.Empty);
}
