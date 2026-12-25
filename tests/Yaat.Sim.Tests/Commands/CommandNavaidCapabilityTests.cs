using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A command an RPO types (<see cref="FixResolutionContext.ChecksNavaidCapability"/>) is refused when it asks a navaid for
/// a radial or a distance it cannot give: a JRADO off a standalone DME, a fix-radial-distance off a plain VOR, a DME or an
/// NDB. The same text from a scenario preset, a snapshot restore or a pre-change recording keeps resolving, and a typed
/// refusal is recorded with the check so its replay refuses it again.
/// </summary>
public class CommandNavaidCapabilityTests
{
    private const string Callsign = "N429YA";

    private static readonly FixResolutionContext Typed = FixResolutionContext.None with { ChecksNavaidCapability = true };

    public CommandNavaidCapabilityTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("JRADO WVI090", "WVI is a DME and gives no radial")]
    [InlineData("JRADI WVI090", "WVI is a DME and gives no radial")]
    [InlineData("DCT VCV090010", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    [InlineData("DCT WVI090010", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("DCT CEP090010", "CEP is an NDB and cannot define a fix-radial-distance")]
    [InlineData("DCTF WVI090010", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("AT CEP090010 FH 090", "CEP is an NDB and cannot define a fix-radial-distance")]
    [InlineData("AT WVI090 FH 090", "WVI is a DME and gives no radial")]
    [InlineData("HFIXL WVI090010", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("HFIX VCV090010", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    [InlineData("WARP WVI090010 090 050", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("CTO DCT VCV090010", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    public void Typed_OffANavaidThatCannotGiveIt_IsRefused(string command, string expected)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, ctx: Typed);

        // A verb's failure reads "\"VERB\" {reason} — expected: {signature}"; an AT condition's is the reason alone.
        Assert.False(parsed.IsSuccess, $"{command} parsed");
        Assert.Contains(expected, parsed.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("JRADO OAK090")]
    [InlineData("JRADO NUQ090")]
    [InlineData("JRADO VCV090")]
    [InlineData("JRADO CEP090")]
    [InlineData("JRADI CEP090")]
    [InlineData("DCT OAK090010")]
    [InlineData("DCT NUQ090010")]
    [InlineData("DCT SAC090010")]
    [InlineData("DCT SUNOL090010")]
    [InlineData("DCT WVI")]
    [InlineData("AT OAK090010 FH 090")]
    public void Typed_OffACapableNavaidOrAFix_Parses(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, ctx: Typed);

        Assert.True(parsed.IsSuccess, parsed.Reason);
    }

    [Theory]
    [InlineData("JRADO WVI090")]
    [InlineData("DCT VCV090010")]
    [InlineData("DCT WVI090010")]
    [InlineData("AT CEP090010 FH 090")]
    [InlineData("HFIXL WVI090010")]
    public void Untyped_TheSameCommand_StillResolves(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);

        Assert.True(parsed.IsSuccess, parsed.Reason);
    }

    [Fact]
    public void TypedAdd_AtAnFrdOffAPlainVor_IsRefused_AndAScenarioSpawnIsNot()
    {
        (SpawnRequest? typed, string? error) = SpawnParser.Parse("V S P @VCV090010 035", checksNavaidCapability: true);
        Assert.Null(typed);
        Assert.Equal("VCV is a VOR without DME and cannot define a fix-radial-distance", error);

        (SpawnRequest? scenario, string? scenarioError) = SpawnParser.Parse("V S P @VCV090010 035");
        Assert.True(scenario is not null, scenarioError);
        Assert.NotNull(SpawnParser.Parse("V S P @OAK090010 035", checksNavaidCapability: true).Request);
    }

    [Fact]
    public void ScenarioPreset_AnFrdOffAPlainVor_StillResolves()
    {
        SimulationEngine engine = NewEngine();
        AircraftState aircraft = AircraftAt(Fix("OAK"));
        engine.World.AddAircraft(aircraft);
        var warnings = new List<string>();
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Kind == "Warning")
            {
                warnings.Add(entry.Message);
            }
        };

        engine.DispatchPresetCommands(new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = "DCT VCV090010" }] });

        Assert.Empty(warnings);
        Assert.Equal("VCV090010", aircraft.Targets.NavigationRoute.First().Name);
    }

    [Fact]
    public void SnapshotRestore_AJradoOffADmeQueuedUntyped_StillRestores()
    {
        SimulationEngine live = NewEngine();
        AircraftState aircraft = AircraftAt(Fix("WVI"));
        live.World.AddAircraft(aircraft);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("JRADO WVI090");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult dispatched = CommandDispatcher.DispatchCompound(
            parsed.Value!,
            aircraft,
            live.BuildDispatchContext(aircraft, false, isControllerAi: false, facilityHint: null)
        );
        Assert.True(dispatched.Success, dispatched.Message);
        Assert.Contains(aircraft.Queue.Blocks, b => b.SourceCommandText == "JRADO WVI090");

        SimulationEngine restored = NewEngine();
        restored.RestoreFromSnapshot(
            JsonSerializer.Deserialize<StateSnapshotDto>(
                JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default),
                RecordingJsonOptions.Default
            )!
        );

        AircraftState restoredAircraft = Assert.IsType<AircraftState>(restored.FindAircraft(Callsign));
        Assert.Contains(restoredAircraft.Queue.Blocks, b => b.SourceCommandText == "JRADO WVI090");
    }

    [Fact]
    public void TypedRefusal_IsRecordedWithTheCheck_AndItsReplayRefusesItIdentically()
    {
        (SimulationEngine live, _) = EngineWithAircraft();
        ActionOutcome issued = live.Actions.Issue(
            new ActionInput(Callsign, "JRADO WVI090", SimulationEngine.LocalConnectionId, Initials: "", Baked: null) { ChecksNavaidCapability = true }
        );
        Assert.False(issued.Result.Success);
        Assert.StartsWith(
            "Failed to parse command: JRADO WVI090 — \"JRADO\" WVI is a DME and gives no radial",
            issued.Result.Message,
            StringComparison.Ordinal
        );
        RecordedCommand record = ThroughTheRecordingJson(issued.ToRecord ?? throw new InvalidOperationException("the refusal was not recorded"));
        Assert.True(record.ChecksNavaidCapability);
        Assert.False(record.Accepted);

        (SimulationEngine replay, AircraftState replayAircraft) = EngineWithAircraft();
        CommandResult replayed = replay.Actions.Apply(record).Result;

        // The verdict the record holds is the replay's, so no replay-fidelity warning is raised.
        Assert.Equal(record.Accepted, replayed.Success);
        Assert.Equal(issued.Result.Message, replayed.Message);
        Assert.DoesNotContain(replayAircraft.Queue.Blocks, b => b.SourceCommandText == "JRADO WVI090");
    }

    [Fact]
    public void RecordingWithoutTheField_ReplaysATypedFrdOffAPlainVor_AsAccepted()
    {
        var old = new RecordedCommand(0, Callsign, "DCT VCV090010", "", SimulationEngine.LocalConnectionId) { Accepted = true };
        JsonObject node = JsonSerializer.SerializeToNode<RecordedAction>(old, RecordingJsonOptions.Default)!.AsObject();
        node.Remove(nameof(RecordedCommand.ChecksNavaidCapability));
        RecordedCommand record = Assert.IsType<RecordedCommand>(node.Deserialize<RecordedAction>(RecordingJsonOptions.Default));
        Assert.False(record.ChecksNavaidCapability);

        (SimulationEngine replay, _) = EngineWithAircraft();
        CommandResult replayed = replay.Actions.Apply(record).Result;

        Assert.True(replayed.Success, replayed.Message);
    }

    private static RecordedCommand ThroughTheRecordingJson(RecordedCommand record)
    {
        string json = JsonSerializer.Serialize<RecordedAction>(record, RecordingJsonOptions.Default);
        return Assert.IsType<RecordedCommand>(JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default));
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) EngineWithAircraft()
    {
        SimulationEngine engine = NewEngine();
        AircraftState aircraft = AircraftAt(Fix("OAK"));
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }

    /// <summary>An IFR jet at 8,000 ft heading north, 10 nm east of <paramref name="near"/>.</summary>
    private static AircraftState AircraftAt(LatLon near)
    {
        (double lat, double lon) = GeoMath.ProjectPointRaw(near.Lat, near.Lon, 90, 10);
        return new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            Transponder = new AircraftTransponder
            {
                Code = 4521,
                AssignedCode = 4521,
                Mode = "C",
            },
            FlightPlan = new AircraftFlightPlan
            {
                Destination = "OAK",
                FlightRules = "IFR",
                HasFlightPlan = true,
            },
            Track = new AircraftTrack(),
        };
    }

    private static SimulationEngine NewEngine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "navaid-capability",
                ScenarioName = "Navaid capability",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };

    private static LatLon Fix(string name)
    {
        (double Lat, double Lon) position = NavigationDatabase.Instance.GetFixPosition(name)!.Value;
        return new LatLon(position.Lat, position.Lon);
    }
}
