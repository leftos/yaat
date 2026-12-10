using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Strips;

/// <summary>
/// YAAT-3696: a vNAS scenario's <c>WAIT 30 STRIP Local</c> preset (S2-SFO-1) names the bay bare, as ATCTrainer's
/// <c>STRIP {bay}</c> does; the student's facility owns it. The deferred move must file the strip into SFO's Local bay.
/// </summary>
public class Yaat3696BareBayStripPresetTests
{
    private const string Callsign = "UAL859";

    /// <summary>An IFR departure filed at KSFO, parked on the field, as S2-SFO-1's departures are.</summary>
    private const string DepartureAtSfo = """
        {
          "id": "strip-departure-sfo",
          "name": "Strip departure at SFO",
          "artccId": "ZOA",
          "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "UAL859",
              "aircraftType": "B77W",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.6160, "lon": -122.3860 },
                "altitude": 13,
                "heading": 280,
                "speed": 0
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KSFO",
                "destination": "RJAA",
                "cruiseAltitude": 35000,
                "cruiseSpeed": 480,
                "route": "",
                "remarks": "",
                "aircraftType": "B77W"
              },
              "presetCommands": [],
              "spawnDelay": 0,
              "airportId": "SFO",
              "difficulty": "Easy"
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public Yaat3696BareBayStripPresetTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? Engine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(DepartureAtSfo, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars("SFO_TWR", "SFO", 3, "O");
        scenario.StudentPositionType = "TWR";
        engine.InitializeFromArtcc();
        return engine;
    }

    private AccessibleBay Bay(string bayName) =>
        _zoa!.GetAllAccessibleStripBays("SFO_TWR").Single(b => (b.Owner.Id == "SFO") && (b.Bay.Name == bayName));

    [Fact]
    public void DeferredStripPreset_BareBayName_FilesIntoTheStudentFacilitysBay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += terminal.Add;
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        engine.AfterAircraftSpawned(aircraft);
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.Equal(Bay("Ground").Bay.Id, engine.Strips.Items[stripId].BayId);

        engine.DispatchPresetCommands(
            new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = "WAIT 1 STRIP Local", TimeOffset = 0 }] }
        );
        engine.TickOneSecond();
        engine.TickOneSecond();

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.DoesNotContain(terminal, e => (e.Callsign == Callsign) && (e.Kind == "Warning"));
        StripItemRecord strip = engine.Strips.Items[stripId];
        Assert.Equal(Bay("Local").Bay.Id, strip.BayId);
        Assert.Equal("SFO", strip.FacilityId);
        Assert.Equal(0, strip.Rack);
    }

    [Fact]
    public void TypedStripMove_BareBayName_FilesIntoTheStudentFacilitysBay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(engine.FindAircraft(Callsign)!);
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;

        ActionOutcome moved = engine.Actions.Issue(new ActionInput(Callsign, "STRIP Local", "conn-1", "XX", Baked: null), new AttendanceActionHost());

        Assert.True(moved.Result.Success, moved.Result.Message);
        StripItemRecord strip = engine.Strips.Items[stripId];
        Assert.Equal(Bay("Local").Bay.Id, strip.BayId);
        Assert.Equal("SFO", strip.FacilityId);
        Assert.Equal(0, strip.Rack);
    }

    /// <summary>
    /// A bare bay resolves against the student position's own bays; a qualified one against the facility it names. NC1 is
    /// an NCT bay SFO_TWR reaches only as an external destination, so its bare name resolves to nothing.
    /// </summary>
    [Theory]
    [InlineData("Local", "SFO", "Local", 0)]
    [InlineData("Local/2", "SFO", "Local", 1)]
    [InlineData("local", "SFO", "Local", 0)]
    [InlineData("Ground", "SFO", "Ground", 0)]
    [InlineData("SFO/Local", "SFO", "Local", 0)]
    [InlineData("Nonexistent", null, null, 0)]
    [InlineData("SFO/Nonexistent", null, null, 0)]
    [InlineData("NC1", null, null, 0)]
    public void ResolveStripDest_BareAndQualifiedBays(string spec, string? expectedFacility, string? expectedBay, int expectedRack)
    {
        if (_zoa is null)
        {
            return;
        }

        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
            [spec],
            _zoa.GetAllAccessibleStripBays("SFO_TWR")
        );

        if (expectedBay is null)
        {
            Assert.Null(resolved);
            return;
        }

        Assert.NotNull(resolved);
        Assert.Equal(expectedFacility, resolved.Value.FacilityId);
        Assert.Equal(expectedBay, resolved.Value.Bay.Name);
        Assert.Equal(expectedRack, resolved.Value.Rack);
        Assert.Null(resolved.Value.Index);
    }

    /// <summary>
    /// BLANKD searches one rack only when a rack was typed. The blank sits in a rack the spec does not name: a spec without a
    /// rack finds it anywhere in the bay, a spec with a rack searches that (empty) rack and finds nothing.
    /// </summary>
    [Theory]
    [InlineData("SFO/Local", 2, true)]
    [InlineData("Local", 2, true)]
    [InlineData("SFO/Local/2", 1, false)]
    [InlineData("Local/2", 1, false)]
    public void BlankDelete_RackTypedOnlyWhenTheSpecNamesOne(string spec, int blankWireRack, bool expectDeleted)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        ActionOutcome created = engine.Actions.Issue(new ActionInput("", $"BLANK SFO/Local/{blankWireRack}", "conn-1", "XX", Baked: null), host);
        Assert.True(created.Result.Success, created.Result.Message);

        ActionOutcome deleted = engine.Actions.Issue(new ActionInput("", $"BLANKD {spec}", "conn-1", "XX", Baked: null), host);

        Assert.Equal(expectDeleted, deleted.Result.Success);
        Assert.Equal(expectDeleted ? 0 : 1, engine.Strips.Items.Values.Count(i => i.Type == StripMutations.BlankStripType));
    }

    private static ActionOutcome Issue(SimulationEngine engine, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null), new AttendanceActionHost());

    private static StripItemRecord Single(SimulationEngine engine, string idPrefix) =>
        Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith(idPrefix, StringComparison.Ordinal));

    [Fact]
    public void Blank_BareBayWithRack_CreatesInTheStudentFacilitysBay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        ActionOutcome created = Issue(engine, "", "BLANK Local/2");

        Assert.True(created.Result.Success, created.Result.Message);
        StripItemRecord blank = Assert.Single(engine.Strips.Items.Values, i => i.Type == StripMutations.BlankStripType);
        Assert.Equal((Bay("Local").Bay.Id, 1), (blank.BayId, blank.Rack));
    }

    [Fact]
    public void SeparatorCreate_BareBay_CreatesInTheStudentFacilitysBay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        ActionOutcome created = Issue(engine, "", "SEP H Local/1 TEST");

        Assert.True(created.Result.Success, created.Result.Message);
        StripItemRecord separator = Single(engine, "SEP_");
        Assert.Equal((Bay("Local").Bay.Id, 0), (separator.BayId, separator.Rack));
    }

    [Fact]
    public void SeparatorEdit_BareLocator_EditsTheSeparator()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Assert.True(Issue(engine, "", "SEP H SFO/Local/1/1 TEST").Result.Success);

        ActionOutcome edited = Issue(engine, "", "SEPE Local/1/1 EDITED");

        Assert.True(edited.Result.Success, edited.Result.Message);
    }

    [Fact]
    public void SeparatorDelete_BareLocator_DeletesTheSeparator()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Assert.True(Issue(engine, "", "SEP H SFO/Local/1/1 TEST").Result.Success);

        ActionOutcome deleted = Issue(engine, "", "SEPD Local/1 1");

        Assert.True(deleted.Result.Success, deleted.Result.Message);
        Assert.DoesNotContain(engine.Strips.Items.Values, i => i.Id.StartsWith("SEP_", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Local/1/2")]
    [InlineData("SFO/Local/1/2")]
    public void SeparatorMove_BareOrQualifiedDestination_MovesIntoSfoLocal(string destination)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Assert.True(Issue(engine, "", "SEP H SFO/Ground/1/1 TEST").Result.Success);
        string separatorId = Single(engine, "SEP_").Id;

        ActionOutcome moved = Issue(engine, "", $"SEPM {separatorId} {destination}");

        Assert.True(moved.Result.Success, moved.Result.Message);
        StripItemRecord separator = engine.Strips.Items[separatorId];
        Assert.Equal((Bay("Local").Bay.Id, 0), (separator.BayId, separator.Rack));
    }

    [Fact]
    public void HalfStripMove_BareDestination_MovesIntoTheStudentFacilitysBay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        ActionOutcome created = Issue(engine, "", @"HSC SFO/Ground/1 a\b");
        Assert.True(created.Result.Success, created.Result.Message);
        string halfStripId = Single(engine, "HSTRIP_").Id;

        ActionOutcome moved = Issue(engine, "", $"HSM {halfStripId} Local/1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        StripItemRecord half = engine.Strips.Items[halfStripId];
        Assert.Equal((Bay("Local").Bay.Id, 0), (half.BayId, half.Rack));
    }

    /// <summary>
    /// SCAN sends a copy to another facility, so its bare bay names an external bay: NC1 is NCT's. Local is the student's
    /// own bay, so a bare SCAN to it names no external bay.
    /// </summary>
    [Theory]
    [InlineData("NC1", "NC1")]
    [InlineData("NCT/NC1", "NC1")]
    [InlineData("Local", null)]
    public void Scan_BareBay_NamesAnExternalBay(string spec, string? expectedNctBay)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        engine.AfterAircraftSpawned(engine.FindAircraft(Callsign)!);
        string sourceId = Assert.Single(engine.Strips.Items.Values).Id;

        ActionOutcome scanned = Issue(engine, Callsign, $"SCAN {spec}");

        if (expectedNctBay is null)
        {
            Assert.False(scanned.Result.Success);
            Assert.Equal($"Unknown strip bay or invalid rack/index: {spec}", scanned.Result.Message);
            return;
        }

        Assert.True(scanned.Result.Success, scanned.Result.Message);
        StripItemRecord copy = Assert.Single(engine.Strips.Items.Values, i => !string.Equals(i.Id, sourceId, StringComparison.Ordinal));
        AccessibleBay nct = _zoa!.GetAllCommandTargetableStripBays("SFO_TWR").Single(b => (b.Owner.Id == "NCT") && (b.Bay.Name == expectedNctBay));
        Assert.Equal(nct.Bay.Id, copy.BayId);
    }

    /// <summary>A bare name two candidate facilities both own (SFO's and SJC's Ground) is ambiguous; one owner resolves.</summary>
    [Fact]
    public void ResolveBareBay_NameTwoFacilitiesShare_IsAmbiguous()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay sfo = _zoa.GetAllAccessibleStripBays("SFO_TWR").Single(b => (b.Owner.Id == "SFO") && (b.Bay.Name == "Ground"));
        AccessibleBay sjc = _zoa.GetAllAccessibleStripBays("SJC_TWR").Single(b => (b.Owner.Id == "SJC") && (b.Bay.Name == "Ground"));

        Assert.Null(StripMutations.ResolveBareBay(["Ground"], [sfo, sjc]));
        Assert.Equal("SJC", StripMutations.ResolveBareBay(["Ground"], [sjc])?.FacilityId);
    }

    /// <summary>
    /// A token whose prefix names an accessible facility is always qualified: for an NCT position, whose own NCT bay shares
    /// the facility's id, "NCT/2" is facility NCT, bay "2" — no such bay — and never bay NCT, rack 2.
    /// </summary>
    [Fact]
    public void ResolveStripDest_PrefixNamingAFacility_NeverFallsBackToBare()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AccessibleBay> bays = _zoa.GetAllAccessibleStripBays("OAK_APP");
        Assert.Contains(bays, b => (!b.IsExternal) && (b.Owner.Id == "NCT") && (b.Bay.Name == "NCT"));

        Assert.Null(StripMutations.ResolveStripDest(["NCT/2"], bays));
    }
}
