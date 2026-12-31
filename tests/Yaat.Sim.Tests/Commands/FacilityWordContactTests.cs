using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// CT and MON with a facility word (TWR, GND, DEP, APP, CTR), a radio name or a shared frequency: which position of the
/// aircraft's own airport it means, and when two stay open and the frequency has to be given. Against the committed ZOA config.
/// </summary>
public class FacilityWordContactTests
{
    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public FacilityWordContactTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private ArtccConfigRoot Zoa
    {
        get
        {
            Assert.SkipWhen(_zoa is null, "ZOA config not available");
            return _zoa!;
        }
    }

    private TrackOwner Owner(string callsign, string? facility) => Zoa.ResolvePosition(Zoa.FindPositionByCallsign(callsign, facility)!.Id)!;

    private DispatchContext Ctx(string? student, params string[] online) =>
        TestDispatch.Context(
            new Random(0),
            soloTrainingMode: true,
            artccConfig: Zoa,
            studentPosition: student is null ? null : Owner(student, "NCT")
        ) with
        {
            AtcPositions = [.. online.Select(Online)],
        };

    private ResolvedAtcPosition Online(string callsign) => OnlineAt(Zoa.FindPositionByCallsign(callsign, "NCT")!);

    private ResolvedAtcPosition OnlineAt(PositionConfig position) =>
        new()
        {
            Source = new ScenarioAtc
            {
                Id = position.Id,
                ArtccId = "ZOA",
                PositionId = position.Id,
                AutoConnect = true,
            },
            Owner = Zoa.ResolvePosition(position.Id)!,
        };

    private static AircraftState OnGroundAt(string airport) =>
        new()
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            IsOnGround = true,
            AirportId = airport,
        };

    private static AircraftState AirborneFrom(string departure, string destination, string near)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetAirportPosition(near)!.Value;
        var aircraft = new AircraftState
        {
            Callsign = "UAL200",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            Altitude = 3000,
        };
        aircraft.FlightPlan.Departure = departure;
        aircraft.FlightPlan.Destination = destination;
        return aircraft;
    }

    private static string? TunedAfterContact(AircraftState aircraft, string target, DispatchContext ctx)
    {
        CommandResult result = ContactCommandHandler.HandleContact(new ContactCommand(target), aircraft, ctx);
        Assert.True(result.Success, result.Message);
        return aircraft.TunedPosition?.Callsign;
    }

    private static string RefusalOf(AircraftState aircraft, string target, DispatchContext ctx)
    {
        CommandResult result = ContactCommandHandler.HandleContact(new ContactCommand(target), aircraft, ctx);
        Assert.False(result.Success, $"CT {target} tuned {aircraft.TunedPosition?.Callsign}");
        Assert.Null(aircraft.TunedPosition);
        Assert.Empty(aircraft.PendingPilotTransmissions);
        return result.Message!;
    }

    // --- Tower and ground: the airport's cab ---

    [Theory]
    [InlineData("KHWD", "TWR", "HWD_TWR", "Hayward Tower on one two zero point two")]
    [InlineData("HWD", "GND", "HWD_GND", "Hayward Ground on one two one point four")]
    [InlineData("KSJC", "TWR", "SJC_TWR", "San Jose Tower on one two four")]
    [InlineData("KSFO", "TWR", "SFO_TWR", "San Francisco Tower on one two zero point five")]
    public void OnePositionOrOneSharedFrequency_IsTaken(string airport, string word, string callsign, string readback)
    {
        AircraftState aircraft = OnGroundAt(airport);

        Assert.Equal(callsign, TunedAfterContact(aircraft, word, Ctx(null)));
        Assert.StartsWith(readback, Assert.Single(aircraft.PendingPilotTransmissions).SpeechText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("KOAK", "TWR", "127.2", "118.3")]
    [InlineData("KOAK", "GND", "121.75", "121.9")]
    [InlineData("KSFO", "GND", "121.8", "124.25")]
    public void TwoWithNoneOnline_AsksForTheFrequency(string airport, string word, string first, string second)
    {
        string refusal = RefusalOf(OnGroundAt(airport), word, Ctx(null));

        Assert.Contains(first, refusal, StringComparison.Ordinal);
        Assert.Contains(second, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoWithBothOnline_AsksForTheFrequency()
    {
        string refusal = RefusalOf(OnGroundAt("KOAK"), "TWR", Ctx(null, "OAK_TWR", "OAK_N_TWR"));

        Assert.Contains("127.2", refusal, StringComparison.Ordinal);
        Assert.Contains("118.3", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoWithOneOnline_TakesTheOnlineOne() =>
        Assert.Equal("OAK_N_TWR", TunedAfterContact(OnGroundAt("KOAK"), "TWR", Ctx("OAK_GND", "OAK_N_TWR")));

    [Fact]
    public void StudentAndAnotherOnline_TakesTheOther() =>
        Assert.Equal("OAK_N_GND", TunedAfterContact(OnGroundAt("KOAK"), "GND", Ctx("OAK_GND", "OAK_N_GND")));

    [Fact]
    public void StudentWithNoOtherOnline_IsTheStudent()
    {
        AircraftState aircraft = OnGroundAt("KOAK");
        aircraft.TunedPosition = Owner("OAK_TWR", "NCT");

        Assert.Null(TunedAfterContact(aircraft, "GND", Ctx("OAK_GND")));
    }

    [Fact]
    public void StudentAtAnotherFacilitysTwin_IsTheStudent()
    {
        AircraftState aircraft = OnGroundAt("KOAK");
        aircraft.TunedPosition = Owner("OAK_GND", "NCT");
        DispatchContext ctx = Ctx(null) with { StudentPosition = Owner("OAK_2_TWR", "O90") };

        Assert.Null(TunedAfterContact(aircraft, "TWR", ctx));
    }

    [Fact]
    public void StudentsCallsignOnAnotherFrequencyOnline_TakesTheOther()
    {
        // SFO_GND names a position on 121.8, the student's, and one on 124.25.
        AircraftState aircraft = OnGroundAt("KSFO");
        DispatchContext ctx = Ctx("SFO_GND") with { AtcPositions = [OnlineAt(PositionOn("SFO_GND", 124.25))] };

        CommandResult result = ContactCommandHandler.HandleContact(new ContactCommand("GND"), aircraft, ctx);

        Assert.True(result.Success, result.Message);
        Assert.Contains("one two four point two five", Assert.Single(aircraft.PendingPilotTransmissions).SpeechText, StringComparison.Ordinal);
    }

    private PositionConfig PositionOn(string callsign, double mhz) =>
        Zoa.FindPositionsByCallsign(callsign).Find(p => p.Frequency == (long)Math.Round(mhz * 1_000_000.0))!;

    [Theory]
    [InlineData("KSAC", "TWR", "SAC_TWR")]
    [InlineData("KSAC", "GND", "SAC_GND")]
    public void ACombinedFacilitysCab_IsTheAirportsPositionsAlone(string airport, string word, string expected)
    {
        // Without Executive's own cab the airport is worked by MC1, which lists the cabs of four fields.
        ArtccConfigRoot config = JsonSerializer.Deserialize<ArtccConfigRoot>(File.ReadAllText(ZoaSnapshotPath), RecordingJsonOptions.Default)!;
        FacilityConfig norcal = config.Facility.ChildFacilities.Find(f => f.Id == "NCT")!;
        Assert.Equal(1, norcal.ChildFacilities.RemoveAll(f => f.Id == "SAC"));

        Assert.Equal(expected, TunedAfterContact(OnGroundAt(airport), word, Ctx(null) with { ArtccConfig = config }));
    }

    [Fact]
    public void UntoweredField_IsRefusedNamingTheAirport() =>
        Assert.Contains("HAF", RefusalOf(OnGroundAt("KHAF"), "TWR", Ctx(null)), StringComparison.Ordinal);

    // --- The aircraft's airport ---

    [Fact]
    public void OnTheGround_TheDestinationIsNeverTheAirport()
    {
        AircraftState aircraft = OnGroundAt("KHWD");
        aircraft.FlightPlan.Departure = "KHWD";
        aircraft.FlightPlan.Destination = "KSJC";

        Assert.Equal("HWD_TWR", TunedAfterContact(aircraft, "TWR", Ctx(null)));
    }

    [Theory]
    [InlineData("KHWD", "KSEA", "KHWD", "HWD_TWR")]
    [InlineData("KSEA", "KHWD", "KHWD", "HWD_TWR")]
    [InlineData("KHWD", "KSJC", "KHWD", "HWD_TWR")]
    [InlineData("KHWD", "KSJC", "KSJC", "SJC_TWR")]
    public void Airborne_TheAirportIsTheDeparturesOriginOrTheArrivalsDestination(string from, string to, string near, string expected) =>
        Assert.Equal(expected, TunedAfterContact(AirborneFrom(from, to, near), "TWR", Ctx(null)));

    [Fact]
    public void Airborne_AnAssignedArrivalRunwayDecidesOverTheDestination()
    {
        AircraftState aircraft = AirborneFrom("KSEA", "KSFO", "KSJC");
        aircraft.Phases = new PhaseList { AssignedRunway = NavigationDatabase.Instance.GetRunway("KSJC", "30R") };

        Assert.Equal("SJC_TWR", TunedAfterContact(aircraft, "TWR", Ctx(null)));
    }

    // --- Which side of its flight an airborne aircraft is on, in the order the signs are read ---

    private void AssertAirport(string airport, ContactLeg leg, AircraftState aircraft)
    {
        var at = ContactAirport.Of(aircraft, Zoa);

        Assert.True(NavigationDatabase.AirportIdsMatch(airport, at.AirportId), $"expected {airport}, got {at.AirportId}");
        Assert.Equal(leg, at.Leg);
    }

    private static PhaseList OnRunway(string airport, string runway) =>
        new() { AssignedRunway = NavigationDatabase.Instance.GetRunway(airport, runway) };

    [Fact]
    public void Row1_AnActiveApproachIsAnArrivalAtItsAirport()
    {
        AircraftState returning = AirborneFrom("KSJC", "KSEA", "KSJC");
        returning.Procedure.ActiveSidId = "TECKY4";
        returning.Procedure.SetDestinationRunway("30R", fromStar: false);
        returning.Phases = OnRunway("KSJC", "30R");
        returning.Phases.ActiveApproach = new ApproachClearance
        {
            ApproachId = "I30R",
            AirportCode = "KSJC",
            RunwayId = "30R",
            FinalApproachCourse = new TrueHeading(316),
            TransitionName = null,
        };

        AssertAirport("KSJC", ContactLeg.Arrival, returning);
        Assert.Equal("SJC_TWR", TunedAfterContact(returning, "TWR", Ctx(null)));
    }

    [Fact]
    public void Row1_ALandingClearanceIsAnArrivalAtTheAssignedRunwaysAirport()
    {
        AircraftState returning = AirborneFrom("KSJC", "KSEA", "KSJC");
        returning.Phases = OnRunway("KSJC", "30R");
        returning.Phases.LandingClearance = ClearanceType.ClearedToLand;

        AssertAirport("KSJC", ContactLeg.Arrival, returning);
    }

    [Theory]
    [InlineData("TakeoffPhase")]
    [InlineData("HelicopterTakeoffPhase")]
    [InlineData("InitialClimbPhase")]
    public void Row2_ATakeoffWithNoFiledDepartureIsADepartureFromItsRunway(string phase)
    {
        AircraftState aircraft = AirborneFrom("", "KOAK", "KSJC");
        aircraft.Phases = OnRunway("KSJC", "30R");
        aircraft.Phases.Add(
            phase switch
            {
                "TakeoffPhase" => new TakeoffPhase(),
                "HelicopterTakeoffPhase" => new HelicopterTakeoffPhase(),
                _ => new InitialClimbPhase(),
            }
        );

        AssertAirport("KSJC", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row4_AnActiveSidIsADepartureHoweverNearTheDestination()
    {
        AircraftState aircraft = AirborneFrom("KHWD", "KOAK", "KOAK");
        aircraft.Procedure.ActiveSidId = "OAK6";

        AssertAirport("KHWD", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row3_AnActiveStarIsAnArrivalAtTheFiledDestination()
    {
        AircraftState aircraft = AirborneFrom("KSEA", "KSFO", "KSJC");
        aircraft.Procedure.ActiveStarId = "SERFR4";
        aircraft.Phases = OnRunway("KSJC", "30R");

        AssertAirport("KSFO", ContactLeg.Arrival, aircraft);
    }

    [Fact]
    public void Row5_ARunwayAwayFromTheFiledDepartureIsAnArrivalThere()
    {
        AircraftState aircraft = AirborneFrom("KHWD", "KSFO", "KHWD");
        aircraft.Phases = OnRunway("KSJC", "30R");

        AssertAirport("KSJC", ContactLeg.Arrival, aircraft);
    }

    [Fact]
    public void Row5_ADepartureRunwayWithNoFiledDepartureIsADepartureFromIt()
    {
        AircraftState aircraft = AirborneFrom("", "KOAK", "KOAK");
        aircraft.Procedure.DepartureRunway = "30R";
        aircraft.Phases = OnRunway("KSJC", "30R");

        AssertAirport("KSJC", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row6_ADestinationRunwayIsAnArrivalOnlyWhereTheConfigurationHasATower()
    {
        AircraftState toHayward = AirborneFrom("KSJC", "KHWD", "KSJC");
        toHayward.Procedure.SetDestinationRunway("28L", fromStar: false);
        AssertAirport("KHWD", ContactLeg.Arrival, toHayward);

        AircraftState toSeattle = AirborneFrom("KSJC", "KSEA", "KSJC");
        toSeattle.Procedure.SetDestinationRunway("16L", fromStar: false);
        AssertAirport("KSJC", ContactLeg.Departure, toSeattle);
    }

    [Fact]
    public void Row7_WithNoSignTheNearerFiledAirportDecides()
    {
        AssertAirport("KHWD", ContactLeg.Departure, AirborneFrom("KHWD", "KSJC", "KHWD"));
        AssertAirport("KSJC", ContactLeg.Arrival, AirborneFrom("KHWD", "KSJC", "KSJC"));
    }

    [Fact]
    public void Row2_ATakeoffFromAnotherAirportThanFiledIsADepartureFromItsRunway()
    {
        AircraftState aircraft = AirborneFrom("KOAK", "KHWD", "KHWD");
        aircraft.Phases = OnRunway("KHWD", "28L");
        aircraft.Phases.Add(new TakeoffPhase());

        AssertAirport("KHWD", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row5_WithNothingFiledARunwayIsAnArrivalAtItsAirport()
    {
        AircraftState aircraft = AirborneFrom("", "", "KHWD");
        aircraft.AirportId = "OAK";
        aircraft.Phases = OnRunway("KHWD", "28L");

        AssertAirport("KHWD", ContactLeg.Arrival, aircraft);
        Assert.Equal("HWD_TWR", TunedAfterContact(aircraft, "TWR", Ctx(null)));
    }

    [Fact]
    public void Row1Over2_ALandingClearanceOutranksATakeoffPhase()
    {
        AircraftState aircraft = AirborneFrom("KOAK", "KSEA", "KSJC");
        aircraft.Phases = OnRunway("KSJC", "30R");
        aircraft.Phases.Add(new TakeoffPhase());
        aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;

        AssertAirport("KSJC", ContactLeg.Arrival, aircraft);
    }

    [Fact]
    public void Row2Over3_ATakeoffOutranksAStar()
    {
        AircraftState aircraft = AirborneFrom("KSJC", "KSFO", "KSJC");
        aircraft.Procedure.ActiveStarId = "SERFR4";
        aircraft.Phases = OnRunway("KSJC", "30R");
        aircraft.Phases.Add(new TakeoffPhase());

        AssertAirport("KSJC", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row3Over4_AStarOutranksTheSidStillSet()
    {
        AircraftState aircraft = AirborneFrom("KSMF", "KSFO", "KSJC");
        aircraft.Procedure.ActiveSidId = "TECKY4";
        aircraft.Procedure.ActiveStarId = "SERFR4";

        AssertAirport("KSFO", ContactLeg.Arrival, aircraft);
    }

    [Fact]
    public void Row4Over5_ASidOutranksARunwayElsewhere()
    {
        AircraftState aircraft = AirborneFrom("KHWD", "KSFO", "KHWD");
        aircraft.Procedure.ActiveSidId = "OAK6";
        aircraft.Phases = OnRunway("KSJC", "30R");

        AssertAirport("KHWD", ContactLeg.Departure, aircraft);
    }

    [Fact]
    public void Row5Over6_AnAssignedRunwayOutranksADestinationRunway()
    {
        AircraftState aircraft = AirborneFrom("KHWD", "KSFO", "KHWD");
        aircraft.Procedure.SetDestinationRunway("28R", fromStar: false);
        aircraft.Phases = OnRunway("KSJC", "30R");

        AssertAirport("KSJC", ContactLeg.Arrival, aircraft);
    }

    [Fact]
    public void Overflight_HasNoTower() => RefusalOf(AirborneFrom("KSEA", "KLAX", "KOAK"), "TWR", Ctx(null, "OAK_TWR"));

    // --- Departure, approach and center ---

    [Fact]
    public void Departure_TheHandoffPeerIsTakenFirst()
    {
        AircraftState aircraft = AirborneFrom("KOAK", "KSEA", "KOAK");
        aircraft.Track.HandoffPeer = Owner("OAK_DEP", "NCT");
        aircraft.Clearance.DepFreq = "135.100";

        Assert.Equal("OAK_DEP", TunedAfterContact(aircraft, "DEP", Ctx(null)));
    }

    [Fact]
    public void Departure_ThenTheSentClearancesFrequency()
    {
        AircraftState aircraft = AirborneFrom("KOAK", "KSEA", "KOAK");
        aircraft.FlightPlan.Route = "OAK6 SAC";
        aircraft.Clearance.DepFreq = "135.100";

        TunedAfterContact(aircraft, "DEP", Ctx(null, "OAK_D_DEP"));

        Assert.Contains("one three five point one", Assert.Single(aircraft.PendingPilotTransmissions).SpeechText, StringComparison.Ordinal);
    }

    [Fact]
    public void Departure_ThenTheSidsDefault()
    {
        AircraftState aircraft = AirborneFrom("KOAK", "KLAX", "KOAK");
        aircraft.FlightPlan.Route = $"{FiledCndel()} SUSEY";

        TunedAfterContact(aircraft, "DEP", Ctx(null, "OAK_D_DEP"));

        Assert.Contains("one three five point one", Assert.Single(aircraft.PendingPilotTransmissions).SpeechText, StringComparison.Ordinal);
    }

    private static string FiledCndel() => NavigationDatabase.Instance.FindSidByBaseName("OAK", "CNDEL", out _)!.ProcedureId;

    [Fact]
    public void Departure_ThenTheOneOnline() =>
        Assert.Equal("OAK_D_DEP", TunedAfterContact(AirborneFrom("KOAK", "KSEA", "KOAK"), "DEP", Ctx(null, "OAK_D_DEP", "OAK_TWR")));

    [Fact]
    public void Departure_ByNone_IsRefused() => RefusalOf(AirborneFrom("KOAK", "KSEA", "KOAK"), "DEP", Ctx(null));

    [Fact]
    public void Departure_ForAnArrival_IsThePeerOnly()
    {
        RefusalOf(AirborneFrom("KSEA", "KOAK", "KOAK"), "DEP", Ctx(null, "OAK_DEP"));

        AircraftState handedOff = AirborneFrom("KSEA", "KOAK", "KOAK");
        handedOff.Track.HandoffPeer = Owner("OAK_DEP", "NCT");
        Assert.Equal("OAK_DEP", TunedAfterContact(handedOff, "DEP", Ctx(null)));
    }

    [Theory]
    [InlineData("APP", "NCT_APP", "OAK_G_APP")]
    [InlineData("CTR", "OAK_43_CTR", "OAK_44_CTR")]
    public void ApproachAndCenter_ArePeerThenTheOneOnlineThenAsked(string word, string peer, string online)
    {
        AircraftState handedOff = AirborneFrom("KSEA", "KOAK", "KOAK");
        handedOff.Track.HandoffPeer = Owner(peer, null);
        Assert.Equal(peer, TunedAfterContact(handedOff, word, Ctx(null, online)));

        Assert.Equal(online, TunedAfterContact(AirborneFrom("KSEA", "KOAK", "KOAK"), word, Ctx(null, online)));

        RefusalOf(AirborneFrom("KSEA", "KOAK", "KOAK"), word, Ctx(null));
    }

    // --- Radio names ---

    [Fact]
    public void RadioName_OfOnePosition_IsTakenAtAnyAirport() =>
        Assert.Equal("HWD_TWR", TunedAfterContact(OnGroundAt("KOAK"), "HAYWARD TOWER", Ctx(null)));

    [Fact]
    public void RadioName_OfSeveral_NarrowsAsTheWordDoes()
    {
        string refusal = RefusalOf(OnGroundAt("KHWD"), "OAKLAND TOWER", Ctx(null));
        Assert.Contains("127.2", refusal, StringComparison.Ordinal);
        Assert.Contains("118.3", refusal, StringComparison.Ordinal);

        Assert.Equal("OAK_N_TWR", TunedAfterContact(OnGroundAt("KHWD"), "Oakland Tower", Ctx("OAK_GND", "OAK_N_TWR")));
    }

    [Fact]
    public void RadioName_OfADeparturePosition_IsTaken() =>
        Assert.Equal("NCT_DEP", TunedAfterContact(AirborneFrom("KOAK", "KSEA", "KOAK"), "NORCAL DEPARTURE", Ctx(null)));

    [Fact]
    public void RadioName_OfNone_IsAnUnknownPosition() =>
        Assert.Equal("unknown position NOWHERE TOWER", RefusalOf(OnGroundAt("KOAK"), "NOWHERE TOWER", Ctx(null)));

    // --- A frequency several positions share ---

    [Fact]
    public void SharedFrequency_IsTheAircraftsAirports() => Assert.Equal("SJC_GND", TunedAfterContact(OnGroundAt("KSJC"), "121.7", Ctx(null)));

    [Fact]
    public void SharedFrequency_InTheStudentsFacility_IsTheAircraftsAirports() =>
        Assert.Equal("SJC_GND", TunedAfterContact(OnGroundAt("KSJC"), "121.7", Ctx("OAK_GND") with { FacilityHint = "NCT" }));

    [Fact]
    public void SharedFrequency_IsTheStudentsFacilitysFirst() =>
        Assert.Equal("BAY_R_DEP", TunedAfterContact(OnGroundAt("KOAK"), "120.9", Ctx(null) with { FacilityHint = "O90" }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedFrequency_TheStudentWorks_IsTheStudents(bool monitor)
    {
        AircraftState aircraft = OnGroundAt("KSFO");
        aircraft.TunedPosition = Owner("SFO_GND", "NCT");
        DispatchContext ctx = Ctx("SFO_DEP") with { FacilityHint = "NCT" };

        CommandResult result = monitor
            ? ContactCommandHandler.HandleMonitor(new MonitorCommand("135.1"), aircraft, ctx)
            : ContactCommandHandler.HandleContact(new ContactCommand("135.1"), aircraft, ctx);

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.TunedPosition);
    }

    // --- MON ---

    [Theory]
    [InlineData("KHWD", "TWR", "HWD_TWR")]
    [InlineData("KHWD", "GND", "HWD_GND")]
    [InlineData("KHWD", "HAYWARD TOWER", "HWD_TWR")]
    [InlineData("KSJC", "121.7", "SJC_GND")]
    [InlineData("KOAK", "DEP", "OAK_D_DEP")]
    [InlineData("KOAK", "APP", "OAK_G_APP")]
    [InlineData("KOAK", "CTR", "OAK_44_CTR")]
    public void Monitor_ResolvesAsContactDoes(string airport, string target, string expected)
    {
        AircraftState aircraft = OnGroundAt(airport);

        CommandResult result = ContactCommandHandler.HandleMonitor(
            new MonitorCommand(target),
            aircraft,
            Ctx(null, "OAK_D_DEP", "OAK_G_APP", "OAK_44_CTR")
        );

        Assert.True(result.Success, result.Message);
        Assert.Equal(expected, aircraft.TunedPosition?.Callsign);
        Assert.Equal(expected, aircraft.MonitoringUntilAddressed?.Callsign);
    }

    [Fact]
    public void Monitor_AirborneWithAWord_StaysRefused()
    {
        CommandResult result = ContactCommandHandler.HandleMonitor(new MonitorCommand("TWR"), AirborneFrom("KHWD", "KSEA", "KHWD"), Ctx(null));

        Assert.False(result.Success);
        Assert.Equal(ContactCommandHandler.MonitorAirborneRefusal, result.Message);
    }

    // --- Replay ---

    [Fact]
    public void ReplayOfARecordedWord_PicksTheSamePosition()
    {
        SimulationEngine live = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        live.Scenario!.AtcPositions = [Online("OAK_N_TWR")];
        Assert.True(live.SendCommand(AiTestFixture.Callsign, "CT TWR").Success);
        Assert.Equal("OAK_N_TWR", live.FindAircraft(AiTestFixture.Callsign)!.TunedPosition?.Callsign);

        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = AiTestFixture.ParkedAtOak,
            RngSeed = 7,
            SessionStartUtc = live.Scenario.SessionStartUtc,
            ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
            ToweredAirportIds = live.Scenario.ToweredAirports.Ids,
            InitialAtcPositions = [.. live.Scenario.AtcPositions.Select(p => p.ToSnapshot())],
            Actions = [new RecordedCommand(2, AiTestFixture.Callsign, "CT TWR", "RP", "conn")],
            TotalElapsedSeconds = 5,
        };
        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(recording, 5);

        Assert.Equal("OAK_N_TWR", replay.FindAircraft(AiTestFixture.Callsign)!.TunedPosition?.Callsign);
    }
}
