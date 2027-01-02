using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A pattern entry given to a VFR aircraft that departed another field, with no destination: <c>APT KOAK, ERD 28R</c> is flown at
/// KOAK, though KHWD, whose runway it took off from, has a 28R too. The departure is flown in the sim, so the aircraft carries the
/// phase list and the assigned runway a real departure leaves it with.
/// </summary>
public sealed class PatternEntryAfterDepartureTests
{
    private const string Callsign = "N655EX";
    private const int DepartureBudgetSeconds = 600;

    private const string LinedUpAtHayward = """
        {
          "id": "vfr-departure-hwd",
          "name": "VFR departure from HWD",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N655EX",
              "aircraftType": "C172",
              "airportId": "HWD",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "28L" },
              "flightplan": {
                "rules": "VFR", "departure": "KHWD", "destination": "", "cruiseAltitude": 2500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    private const string OnFinalAtHayward = """
        {
          "id": "vfr-practice-approach-hwd",
          "name": "VFR practice approach at HWD",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N655EX",
              "aircraftType": "C172",
              "airportId": "HWD",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28L", "distanceFromRunway": 3 },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 2500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    /// <summary>What the aircraft is flying when the entry is given.</summary>
    public enum Flight
    {
        ClimbOut,
        DepartureFinished,
        GoAroundFinished,
        NoPhaseList,
    }

    /// <summary>How the entry reaches the aircraft; the restored ones go through a snapshot while the entry waits.</summary>
    public enum Delivery
    {
        AtOnce,
        Queued,
        QueuedRestored,
        BehindWait,
        BehindWaitRestored,
    }

    public static TheoryData<string> EntryVerbs() => ["ELD", "ERD", "ELB", "ERB", "EF"];

    public static MatrixTheoryData<bool, Flight, Delivery> EntryCases() => new([true, false], Enum.GetValues<Flight>(), Enum.GetValues<Delivery>());

    private readonly ITestOutputHelper _output;

    public PatternEntryAfterDepartureTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [MemberData(nameof(EntryVerbs))]
    public void AfterTheDeparture_TheEntryIsFlownAtTheAirportTheCommandNames(string verb)
    {
        (SimulationEngine engine, AircraftState aircraft) = Departed(phases => phases.IsComplete);
        Assert.Equal("HWD", NavigationDatabase.NormalizeAirport(aircraft.Phases!.AssignedRunway!.AirportId));

        AssertEntersAtOakland(engine, aircraft, $"APT KOAK, {verb} 28R", "28R");
    }

    /// <summary>Runway 30 exists at KOAK only.</summary>
    [Fact]
    public void AfterTheDeparture_ARunwayTheDepartureAirportLacks_IsAccepted()
    {
        (SimulationEngine engine, AircraftState aircraft) = Departed(phases => phases.IsComplete);

        AssertEntersAtOakland(engine, aircraft, "APT KOAK, ERD 30", "30");
    }

    /// <summary>With the climb-out still running, the airport named in front of the entry decides too.</summary>
    [Theory]
    [MemberData(nameof(EntryVerbs))]
    public void InTheClimbOut_TheEntryIsFlownAtTheAirportTheCommandNames(string verb)
    {
        (SimulationEngine engine, AircraftState aircraft) = Departed(phases => phases.CurrentPhase is InitialClimbPhase);

        AssertEntersAtOakland(engine, aircraft, $"APT KOAK, {verb} 28R", "28R");
    }

    /// <summary>In the climb-out an entry with no airport in front of it stays at the field the aircraft is departing.</summary>
    [Fact]
    public void InTheClimbOut_AnEntryNamingNoAirport_StaysAtTheDepartureAirport()
    {
        (SimulationEngine engine, AircraftState aircraft) = Departed(phases => phases.CurrentPhase is InitialClimbPhase);
        aircraft.FlightPlan.Destination = "KOAK";

        CommandResult result = engine.SendCommand(Callsign, "ELD 28L");

        Assert.True(result.Success, result.Message);
        Assert.Equal("HWD", NavigationDatabase.NormalizeAirport(aircraft.Phases!.AssignedRunway!.AirportId));
    }

    /// <summary>
    /// Filed to KOAK, flying from or at KHWD: an airport named in front of the entry decides always; with none named, the field being
    /// departed or gone around at does, and with that departure over the destination. How the entry is delivered changes nothing.
    /// </summary>
    [Theory]
    [MemberData(nameof(EntryCases))]
    public void TheEntryIsFlownAtTheSameAirport_HoweverItIsDelivered(bool named, Flight flight, Delivery delivery)
    {
        (SimulationEngine engine, AircraftState aircraft) = Staged(flight);
        aircraft.FlightPlan.Destination = named ? "KHWD" : "KOAK";

        string airport = EntryAirport(engine, aircraft, named, delivery);

        bool staysAtHayward = !named && (flight is Flight.ClimbOut or Flight.GoAroundFinished);
        Assert.Equal(staysAtHayward ? "HWD" : "OAK", airport);
    }

    [Theory]
    [InlineData(Flight.DepartureFinished)]
    [InlineData(Flight.NoPhaseList)]
    public void WithNoDestinationAndNoAirportNamed_TheEntryIsFlownAtTheAircraftsOwnAirport(Flight flight)
    {
        (SimulationEngine engine, AircraftState aircraft) = Staged(flight);
        aircraft.FlightPlan.Destination = "";

        Assert.Equal("HWD", EntryAirport(engine, aircraft, named: false, Delivery.AtOnce));
    }

    [Theory]
    [InlineData("APT KHWD, DCT VPCBT; ERD 28R", false)]
    [InlineData("APT KHWD, DCT VPCBT; ERD 28R", true)]
    [InlineData("APT KHWD; WAIT 5 ERD 28R", false)]
    [InlineData("APT KHWD; WAIT 5 ERD 28R", true)]
    public void ACorrectedDestination_MovesTheEntryWaitingBehindTheFirstOne(string command, bool restored)
    {
        (SimulationEngine engine, _) = Staged(Flight.DepartureFinished);
        Send(engine, command);
        Send(engine, "APT KOAK");
        if (restored)
        {
            Restore(engine);
        }

        Assert.Equal("OAK", AirportOnceEntered(engine, 900));
        Assert.Equal("KOAK", engine.FindAircraft(Callsign)!.FlightPlan.Destination);
    }

    /// <summary>Its climb finished and filed to KOAK, the aircraft is still sequenced behind a lead in KHWD's pattern.</summary>
    [Fact]
    public void FollowingALeadOnTheDownwind_EntersThePatternOfTheLeadsAirport()
    {
        (SimulationEngine engine, AircraftState aircraft) = Staged(Flight.DepartureFinished);
        aircraft.FlightPlan.Destination = "KOAK";
        RunwayInfo runway = Hayward("28R");
        AircraftState lead = MakeVfr("LEAD1", OffFinal(runway, -1.0, 1.0), runway.TrueHeading.ToReciprocal(), 1000);
        lead.FlightPlan.Destination = "KHWD";
        engine.World.AddAircraft(lead);
        PutOnCircuit(lead, runway, PatternEntryLeg.Downwind);
        aircraft.Approach.HasReportedTrafficInSight = true;

        Send(engine, "FOLLOW LEAD1");

        AssertFollowsInto("28R", aircraft);
    }

    /// <summary>A lead queued to enter for KHWD's other runway takes the follower, filed to KOAK, onto that runway at KHWD.</summary>
    [Fact]
    public void FollowingALeadQueuedForAnotherRunway_StaysInThePatternOfThatAirport()
    {
        (SimulationEngine engine, AircraftState aircraft) = Staged(Flight.DepartureFinished);
        aircraft.FlightPlan.Destination = "KOAK";
        RunwayInfo runway = Hayward("28R");
        PutOnCircuit(aircraft, runway, PatternEntryLeg.Downwind);
        AircraftState lead = MakeVfr("LEAD1", OffFinal(runway, 3.0, 2.0), new TrueHeading(150), 1500);
        lead.FlightPlan.Destination = "KHWD";
        engine.World.AddAircraft(lead);
        CommandResult queued = engine.SendCommand("LEAD1", "DCT VPCBT; ELD 28L");
        Assert.True(queued.Success, queued.Message);
        aircraft.Approach.HasReportedTrafficInSight = true;

        Send(engine, "FOLLOW LEAD1");

        AssertFollowsInto("28L", aircraft);
    }

    private static RunwayInfo Hayward(string designator) =>
        NavigationDatabase.Instance.GetRunway("KHWD", designator) ?? throw new InvalidOperationException($"KHWD {designator} missing from navdata");

    private static void AssertFollowsInto(string runway, AircraftState aircraft)
    {
        Assert.Equal("LEAD1", aircraft.Approach.FollowingCallsign);
        Assert.Equal(runway, aircraft.Phases!.AssignedRunway!.Designator);
        Assert.Equal("HWD", NavigationDatabase.NormalizeAirport(aircraft.Phases.AssignedRunway.AirportId));
    }

    private void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        _output.WriteLine($"{command} -> success={result.Success} msg={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    /// <summary>Gives ERD 28R (28L is the runway flown before it) the way <paramref name="delivery"/> says; the airport it is flown at.</summary>
    private string EntryAirport(SimulationEngine engine, AircraftState aircraft, bool named, Delivery delivery)
    {
        bool queued = delivery is Delivery.Queued or Delivery.QueuedRestored;
        int firesAtHundreds = (int)(aircraft.Altitude / 100) + 2;
        string entry = delivery switch
        {
            Delivery.AtOnce => "ERD 28R",
            Delivery.BehindWait or Delivery.BehindWaitRestored => "WAIT 5 ERD 28R",
            _ => string.Create(CultureInfo.InvariantCulture, $"LV {firesAtHundreds:D3} ERD 28R"),
        };
        Send(engine, named ? $"APT KOAK{((delivery == Delivery.AtOnce) ? "," : ";")} {entry}" : entry);
        if (delivery is Delivery.QueuedRestored or Delivery.BehindWaitRestored)
        {
            Restore(engine);
        }

        if (queued)
        {
            Assert.Single(engine.FindAircraft(Callsign)!.Queue.Blocks);
            engine.FindAircraft(Callsign)!.Targets.TargetAltitude = (firesAtHundreds + 4) * 100;
        }

        return AirportOnceEntered(engine, 60);
    }

    private static void Restore(SimulationEngine engine)
    {
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
    }

    private static string AirportOnceEntered(SimulationEngine engine, int budgetSeconds)
    {
        AircraftState entered = AiTestFixture.TickUntil(
            engine,
            Callsign,
            state => state.Phases is { CurrentPhase: not null, AssignedRunway.Designator: "28R" },
            budgetSeconds
        );
        return NavigationDatabase.NormalizeAirport(entered.Phases!.AssignedRunway!.AirportId);
    }

    private (SimulationEngine Engine, AircraftState Aircraft) Staged(Flight flight)
    {
        if (flight == Flight.GoAroundFinished)
        {
            return GoneAround();
        }

        (SimulationEngine engine, AircraftState aircraft) = Departed(phases =>
            (flight == Flight.ClimbOut) ? phases.CurrentPhase is InitialClimbPhase : phases.IsComplete
        );
        if (flight == Flight.NoPhaseList)
        {
            aircraft.Phases = null;
        }

        return (engine, aircraft);
    }

    /// <summary>The C172 on a practice approach to KHWD 28L, sent around on a heading and flown until the go-around is over.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft) GoneAround()
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("the ZOA snapshot is missing");
        SimulationEngine engine = AiTestFixture.Load(OnFinalAtHayward, zoa, 7, []);
        Send(engine, "GA 280 020");
        AircraftState aircraft = AiTestFixture.TickUntil(engine, Callsign, state => state.Phases is { IsComplete: true }, DepartureBudgetSeconds);
        Assert.IsType<GoAroundPhase>(aircraft.Phases!.Phases[^1]);
        return (engine, aircraft);
    }

    private void AssertEntersAtOakland(SimulationEngine engine, AircraftState aircraft, string command, string runway)
    {
        CommandResult result = engine.SendCommand(Callsign, command);

        _output.WriteLine(
            $"{command} -> success={result.Success} msg={result.Message}; runway {aircraft.Phases?.AssignedRunway?.Designator} at "
                + $"{aircraft.Phases?.AssignedRunway?.AirportId}, destination {aircraft.FlightPlan.Destination}"
        );
        Assert.True(result.Success, $"{command} refused: {result.Message}");
        Assert.Equal("KOAK", aircraft.FlightPlan.Destination);
        Assert.Equal("OAK", NavigationDatabase.NormalizeAirport(aircraft.Phases!.AssignedRunway!.AirportId));
        Assert.Equal(runway, aircraft.Phases.AssignedRunway.Designator);
        Assert.NotNull(aircraft.Phases.CurrentPhase);
    }

    /// <summary>The C172 cleared for takeoff on KHWD 28L and flown until <paramref name="until"/> holds of its phase list.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft) Departed(Func<PhaseList, bool> until)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("the ZOA snapshot is missing");
        SimulationEngine engine = AiTestFixture.Load(LinedUpAtHayward, zoa, 7, []);
        CommandResult cleared = engine.SendCommand(Callsign, "CTO");
        Assert.True(cleared.Success, cleared.Message);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            Callsign,
            state => !state.IsOnGround && (state.Phases is { } phases) && until(phases),
            DepartureBudgetSeconds
        );
        _output.WriteLine($"airborne at {aircraft.Altitude:F0} ft, {aircraft.Position}, phase {aircraft.Phases?.CurrentPhase?.Name ?? "none"}");
        return (engine, aircraft);
    }
}
