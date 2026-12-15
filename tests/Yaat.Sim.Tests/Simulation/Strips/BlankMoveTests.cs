using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Strips;

/// <summary>
/// <c>BLANKM</c> relocates one blank strip by id, so the strip keeps its id, text and ink and leaves the rack or the printer
/// queue it came from. <c>BLANK</c> and <c>BLANKD</c> keep creating and deleting, as recorded sessions replay them.
/// </summary>
public class BlankMoveTests
{
    private const string EmptyOakScenario = """
        {
          "id": "blank-move",
          "name": "Blank strips at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": []
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public BlankMoveTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? Engine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(EmptyOakScenario, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars("OAK_TWR", "OAK", 3, "O");
        scenario.StudentPositionType = "TWR";
        engine.InitializeFromArtcc();
        return engine;
    }

    private string BayId(string facilityId, string bayName) =>
        _zoa!.GetAllAccessibleStripBays("OAK_TWR").Single(b => (b.Owner.Id == facilityId) && (b.Bay.Name == bayName)).Bay.Id;

    private static ActionOutcome Issue(SimulationEngine engine, string command) =>
        engine.Actions.Issue(new ActionInput("", command, "conn-1", "XX", Baked: null), new AttendanceActionHost());

    private static string Create(SimulationEngine engine, string command)
    {
        ActionOutcome created = Issue(engine, command);
        Assert.True(created.Result.Success, created.Result.Message);
        return created.ToRecord!.StripId!;
    }

    private static List<string> Row(SimulationEngine engine, string bayId, int rack) =>
        engine.Strips.Bays[bayId][rack.ToString(System.Globalization.CultureInfo.InvariantCulture)][0];

    private static List<(string Id, string BayId, int Rack, int Index)> Placements(SimulationEngine engine) =>
        [.. engine.Strips.Items.Values.OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => (i.Id, i.BayId, i.Rack, i.Index))];

    private SimulationEngine Replayed(SimulationEngine engine)
    {
        SimScenarioState scenario = engine.Scenario!;
        var recording = new SessionRecording
        {
            ScenarioJson = EmptyOakScenario,
            RngSeed = 7,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
            ArtccConfigJson = JsonSerializer.Serialize(_zoa, RecordingJsonOptions.Default),
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            StudentPositionState = new ReplayStudentPosition(scenario.StudentPosition, scenario.StudentTcp, scenario.StudentPositionType, false),
        };
        var replayed = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replayed.Replay(recording, scenario.ElapsedSeconds);
        return replayed;
    }

    [Theory]
    [InlineData("OAK/Ground 1/2/1", "OAK", "Ground 1", 1)]
    [InlineData("OAK/Local 1/1/1", "OAK", "Local 1", 0)]
    [InlineData("Local 1/1/1", "OAK", "Local 1", 0)]
    [InlineData("NCT/NCT/1/1", "NCT", "NCT", 0)]
    public void Move_KeepsTheStripAndPutsItInTheTargetRackOnly(string destination, string facilityId, string bayName, int rack)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string blankId = Create(engine, "BLANK OAK/Ground 1/1/1");
        engine.Strips.Items[blankId] = engine.Strips.Items[blankId] with { FieldValues = ["HOLD", "FOR"] };
        var ink = new StripInk([new StripInkStroke(1, 20, false, [new StripInkPoint(8, 16), new StripInkPoint(9, 16)], [])]);
        Assert.True(StripMutations.AppendInk(engine.Strips, blankId, ink).Success);

        ActionOutcome moved = Issue(engine, $"BLANKM {blankId} {destination}");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal($"Blank strip moved to {bayName}/{rack + 1}/1", moved.Result.Message);
        StripItemRecord blank = Assert.Single(engine.Strips.Items.Values);
        string targetBay = BayId(facilityId, bayName);
        Assert.Equal((blankId, targetBay, rack, 0), (blank.Id, blank.BayId, blank.Rack, blank.Index));
        Assert.Equal(["HOLD", "FOR"], blank.FieldValues);
        Assert.Equal(ink, blank.Ink);
        Assert.Equal([blankId], Row(engine, targetBay, rack));
        Assert.Empty(Row(engine, BayId("OAK", "Ground 1"), 0));
    }

    [Fact]
    public void Move_WithoutAnIndex_AppendsAtTheRackTail()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string first = Create(engine, "BLANK OAK/Local 1/1");
        string second = Create(engine, "BLANK OAK/Local 1/1");
        string moving = Create(engine, "BLANK OAK/Ground 1/1");
        string local = BayId("OAK", "Local 1");

        ActionOutcome across = Issue(engine, $"BLANKM {moving} OAK/Local 1/1");

        Assert.Equal("Blank strip moved to Local 1/1/3 (appended)", across.Result.Message);
        Assert.Equal([first, second, moving], Row(engine, local, 0));

        ActionOutcome within = Issue(engine, $"BLANKM {first} OAK/Local 1/1");

        Assert.Equal("Blank strip moved to Local 1/1/3 (appended)", within.Result.Message);
        Assert.Equal([second, moving, first], Row(engine, local, 0));
    }

    [Fact]
    public void Move_PastTheRackEnd_NamesTheSlotItLandedIn()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string first = Create(engine, "BLANK OAK/Local 1/1");
        string second = Create(engine, "BLANK OAK/Ground 1/1");

        ActionOutcome moved = Issue(engine, $"BLANKM {second} OAK/Local 1/1/9");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal("Blank strip moved to Local 1/1/2", moved.Result.Message);
        Assert.Equal([first, second], Row(engine, BayId("OAK", "Local 1"), 0));
    }

    [Fact]
    public void Move_ToABayAlone_AppendsToItsFirstRack()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string blankId = Create(engine, "BLANK OAK/Ground 1/1");

        ActionOutcome moved = Issue(engine, $"BLANKM {blankId} OAK/Local 1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal("Blank strip moved to Local 1/1/1 (appended)", moved.Result.Message);
    }

    [Fact]
    public void Move_FromThePrinter_LeavesTheQueue()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string blankId = Create(engine, "BLANK");
        Assert.Equal([blankId], engine.Strips.DeparturePrinterQueue);

        ActionOutcome moved = Issue(engine, $"BLANKM {blankId} OAK/Ground 1/1");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Empty(engine.Strips.DeparturePrinterQueue);
        Assert.Equal([blankId], Row(engine, BayId("OAK", "Ground 1"), 0));
        Assert.Equal(blankId, Assert.Single(engine.Strips.Items.Values).Id);
    }

    [Fact]
    public void Move_RefusesANonBlankAnUnknownIdAndABadDestination()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string separatorId = Create(engine, "SEP W OAK/Ground 1/1/1 Foo");
        string blankId = Create(engine, "BLANK OAK/Ground 1/1");
        List<(string Id, string BayId, int Rack, int Index)> before = Placements(engine);

        ActionOutcome nonBlank = Issue(engine, $"BLANKM {separatorId} OAK/Local 1/1");
        ActionOutcome unknown = Issue(engine, "BLANKM BLANK_999 OAK/Local 1/1");
        ActionOutcome badBay = Issue(engine, $"BLANKM {blankId} OAK/Nowhere/1");
        ActionOutcome badRack = Issue(engine, $"BLANKM {blankId} OAK/Local 1/99");

        Assert.Equal((false, $"Strip '{separatorId}' is not a blank strip"), (nonBlank.Result.Success, nonBlank.Result.Message));
        Assert.Equal((false, "No strip with id 'BLANK_999'"), (unknown.Result.Success, unknown.Result.Message));
        Assert.Equal((false, "Unknown strip bay or invalid rack/index: OAK/Nowhere/1"), (badBay.Result.Success, badBay.Result.Message));
        Assert.False(badRack.Result.Success);
        Assert.Contains("Rack 99 out of range", badRack.Result.Message);
        Assert.Equal(before, Placements(engine));
    }

    [Fact]
    public void Replay_OfARecordedMove_ReachesTheLivePlacement()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string blankId = Create(engine, "BLANK");
        Assert.True(Issue(engine, $"BLANKM {blankId} OAK/Local 1/2").Result.Success);

        Assert.Equal([(blankId, BayId("OAK", "Local 1"), 1, 0)], Placements(Replayed(engine)));
    }

    [Fact]
    public void Replay_OfARecordedCreateAndDeletePair_StillReplacesTheBlank()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string source = Create(engine, "BLANK OAK/Ground 1/1/1");
        Assert.True(Issue(engine, $"BLANKD {source}").Result.Success);
        string replacement = Create(engine, "BLANK OAK/Local 1/2/1");

        Assert.NotEqual(source, replacement);
        Assert.Equal([(replacement, BayId("OAK", "Local 1"), 1, 0)], Placements(Replayed(engine)));
    }

    [Theory]
    [InlineData("BLANKM BLANK_1 OAK/Local 1/1/3")]
    [InlineData("BLANKM BLANK_1 OAK/Local 1/1")]
    public void Canonical_RoundTripsThroughTheParser(string canonical)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(canonical);

        Assert.NotNull(parsed.Value);
        Assert.Equal(canonical, CommandDescriber.DescribeCommand(parsed.Value));
    }

    [Theory]
    [InlineData("BLANKM")]
    [InlineData("BLANKM BLANK_1")]
    public void Parse_WithoutADestination_Fails(string input) => Assert.Null(CommandParser.Parse(input).Value);

    [Fact]
    public void Parse_AStripIdWithoutADestination_ReportsTheDestinationForm()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("BLANKM BLANK_1");

        Assert.Null(parsed.Value);
        Assert.Contains("BLANKM requires a destination (bay[/rack[/index]])", parsed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Qualifier_AddsTheOwningFacilityToTheDestination()
    {
        if (_zoa?.GetAllAccessibleStripBays("OAK_TWR") is not { } bays)
        {
            return;
        }

        Assert.Equal("BLANKM BLANK_1 OAK/Local 1/2/1", StripBayCanonicalQualifier.Qualify("BLANKM BLANK_1 Local 1/2/1", bays));
    }
}
