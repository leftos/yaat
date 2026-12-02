using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The General tab's settings fields over a real session on a working copy in a temp store: each commit is one undo
/// step written to the document, a blank name is refused, the student position picker lists the ARTCC config's
/// positions or falls back to free text, and the rating and auto-delete pickers keep a value they do not list.
/// </summary>
public sealed class ScenarioGeneralViewModelTests : IDisposable
{
    // OAK_TWR (LC1) in the committed ZOA snapshot.
    private const string OakTwrId = "01GEAMB98RKCPP9HCNPW5AVDA5";

    private readonly ScenarioEditorFixture _fx = new();
    private readonly List<ScenarioGeneralViewModel> _generals = [];

    public void Dispose()
    {
        foreach (ScenarioGeneralViewModel general in _generals)
        {
            general.Dispose();
        }

        _fx.Dispose();
    }

    [Fact]
    public async Task CommitBlankName_ShowsTheError_LeavesTheDocument_NothingToUndo()
    {
        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima");

        general.Name = "   ";
        general.CommitNameCommand.Execute(null);

        Assert.Equal("A scenario needs a name.", general.NameError);
        Assert.Equal("Lima", session.Document.Scenario.Name);
        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task CommitTheSameValueTwice_RecordsOneUndoStep()
    {
        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima");

        general.Name = "Lima Two";
        general.CommitNameCommand.Execute(null);
        general.CommitNameCommand.Execute(null);

        Assert.Equal("Lima Two", session.Document.Scenario.Name);
        Assert.True(session.Undo());
        Assert.False(session.CanUndo);
        Assert.Equal("Lima", session.Document.Scenario.Name);
    }

    [Fact]
    public async Task EachCommit_IsOneUndoStepNamedForItsField()
    {
        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima");

        general.Name = "Lima Two";
        general.CommitNameCommand.Execute(null);
        Assert.Equal("Edit name", session.UndoDescription);
        general.StudentPositionId = ScenarioEditorFixture.ZoaSector14Id;
        general.CommitStudentPositionCommand.Execute(null);
        Assert.Equal("Edit student position", session.UndoDescription);
        general.MinimumRating = "Student3";
        general.CommitMinimumRatingCommand.Execute(null);
        Assert.Equal("Edit minimum rating", session.UndoDescription);
        general.PrimaryAirportId = "KOAK";
        general.CommitPrimaryAirportCommand.Execute(null);
        Assert.Equal("Edit primary airport", session.UndoDescription);
        general.PrimaryApproach = "I28R";
        general.CommitPrimaryApproachCommand.Execute(null);
        Assert.Equal("Edit primary approach", session.UndoDescription);
        general.AutoDeleteMode = "Parked";
        general.CommitAutoDeleteCommand.Execute(null);
        Assert.Equal("Edit auto-delete", session.UndoDescription);

        Scenario scenario = session.Document.Scenario;
        Assert.Equal(
            ("Lima Two", ScenarioEditorFixture.ZoaSector14Id, "Student3", "KOAK", "I28R", "Parked"),
            (
                scenario.Name,
                scenario.StudentPositionId,
                scenario.MinimumRating,
                scenario.PrimaryAirportId,
                scenario.PrimaryApproach,
                scenario.AutoDeleteMode
            )
        );
        Assert.Equal(ScenarioEditorFixture.Zoa, general.ArtccId);
    }

    [Fact]
    public async Task Pickers_ConfigLoads_ListTheConfigsPositionsAndAirports()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();

        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.False(general.IsStudentPositionFreeText);
        Assert.False(general.IsPrimaryAirportFreeText);
        Assert.Null(general.ConfigProblem);
        ScenarioPickOption option = Assert.Single(general.StudentPositionOptions);
        Assert.Equal(new ScenarioPickOption(ScenarioEditorFixture.ZoaSector14Id, "OAK_14_CTR — Sector 14 (ZOA)"), option);
        Assert.Equal(["OAK", "SFO"], general.AirportOptions);
    }

    [Fact]
    public async Task Pickers_ConfigCannotLoad_FallBackToFreeText_WithTheLoadsProblem()
    {
        _fx.ConfigBody = null;

        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.True(general.IsStudentPositionFreeText);
        Assert.True(general.IsPrimaryAirportFreeText);
        Assert.Empty(general.AirportOptions);
        Assert.False(string.IsNullOrEmpty(general.ConfigProblem));
        Assert.Contains("ZOA", general.ConfigProblem);
        general.StudentPositionId = "  OAK_14  ";
        general.CommitStudentPositionCommand.Execute(null);
        Assert.Equal("OAK_14", session.Document.Scenario.StudentPositionId);
    }

    [Fact]
    public async Task StudentPositionPicker_ADocumentValueTheCatalogDoesNotList_IsShownAndKept()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();

        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima", "\"studentPositionId\": \"GONE1\"");

        Assert.Equal("GONE1", general.StudentPositionId);
        Assert.Equal([ScenarioEditorFixture.ZoaSector14Id, "GONE1"], general.StudentPositionOptions.Select(o => o.Value));
        general.PrimaryApproach = "I28R";
        general.CommitPrimaryApproachCommand.Execute(null);
        Assert.Equal("GONE1", session.Document.Scenario.StudentPositionId);
    }

    [Fact]
    public async Task StudentPositionPicker_UnreadNeighbours_AreNamedInTheProblem()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig("ZLA", "ZSE", "SFO");

        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.False(general.IsStudentPositionFreeText);
        Assert.Equal("positions of ZLA, ZSE could not be read", general.ConfigProblem);
        Assert.Single(general.StudentPositionOptions);
    }

    [Fact]
    public async Task AirportPicker_ADocumentValueTheConfigDoesNotList_StaysOffered()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();

        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima", "\"primaryAirportId\": \"KOAK\"");

        Assert.Equal("KOAK", general.PrimaryAirportId);
        Assert.Equal(["OAK", "SFO", "KOAK"], general.AirportOptions);
        general.PrimaryApproach = "I28R";
        general.CommitPrimaryApproachCommand.Execute(null);
        Assert.Equal(["OAK", "SFO", "KOAK"], general.AirportOptions);
        Assert.Equal("KOAK", session.Document.Scenario.PrimaryAirportId);
        general.PrimaryAirportId = "SFO";
        general.CommitPrimaryAirportCommand.Execute(null);
        Assert.Equal(["OAK", "SFO"], general.AirportOptions);
    }

    [Fact]
    public async Task AirportPicker_ADocumentValueDifferingOnlyInCase_IsOfferedOnce_InTheDocumentsSpelling()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();

        (_, ScenarioGeneralViewModel general) = await Open("Lima", "\"primaryAirportId\": \"oak\"");

        Assert.Equal(["oak", "SFO"], general.AirportOptions);
    }

    [Fact]
    public async Task RatingOptions_AreNoneThenTheElevenLongForms_InOrder()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.Equal(
            [
                "",
                "Observer",
                "Student1",
                "Student2",
                "Student3",
                "Controller1",
                "Controller3",
                "Instructor1",
                "Instructor2",
                "Instructor3",
                "Supervisor",
                "Administrator",
            ],
            general.RatingOptions.Select(o => o.Value)
        );
        Assert.Equal("None", general.RatingOptions[0].Label);
    }

    [Fact]
    public async Task AutoDeleteOptions_AreDefaultNeverOnLandingParked()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.Equal(["Default", "Never", "OnLanding", "Parked"], general.AutoDeleteOptions.Select(o => o.Label));
        Assert.Equal(["", "Never", "OnLanding", "Parked"], general.AutoDeleteOptions.Select(o => o.Value));
        Assert.Equal("", general.AutoDeleteMode);
    }

    [Fact]
    public async Task AutoDelete_ADocumentNone_IsShown_AndSurvivesAnUnrelatedEditAndSave()
    {
        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima", "\"autoDeleteMode\": \"None\"");

        Assert.Equal("None", general.AutoDeleteMode);
        Assert.Equal(["", "Never", "OnLanding", "Parked", "None"], general.AutoDeleteOptions.Select(o => o.Value));
        general.Name = "Lima Two";
        general.CommitNameCommand.Execute(null);
        Assert.Equal(ScenarioSaveOutcome.Saved, session.Save().Outcome);

        Assert.Equal("None", _fx.CopyJsonString("L1", "autoDeleteMode"));
        Assert.Equal("Lima Two", _fx.CopyJsonString("L1", "name"));
    }

    private const string IfrGenerator = "{\"id\": \"G1\", \"runway\": \"28L\", \"intervalTime\": 180}";

    private const string VfrGenerator =
        "{\"id\": \"V1\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 10, \"maxDistance\": 20, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}";

    private const string OverflightGenerator =
        "{\"id\": \"O1\", \"fromBearingFrom\": 0, \"fromBearingTo\": 90, \"toBearingFrom\": 180, \"toBearingTo\": 270, "
        + "\"initialDistance\": 10, \"maxDistance\": 20, \"altitudeMin\": 5000, \"altitudeMax\": 9000, \"intervalTime\": 300}";

    [Fact]
    public async Task GeneratorsHeader_ArrivalOnly_CountsAndSummarizesIt()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima", $"\"aircraftGenerators\": [{IfrGenerator}]");

        Assert.Equal(1, general.GeneratorsCount);
        Assert.Equal("Arrival 28L, every 3:00", general.GeneratorsSummary);
    }

    [Fact]
    public async Task GeneratorsHeader_VfrOnly_CountsAndSummarizesIt()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima", $"\"vfrArrivalGenerators\": [{VfrGenerator}]");

        Assert.Equal(1, general.GeneratorsCount);
        Assert.Equal("VFR arrival, every 5:00", general.GeneratorsSummary);
    }

    [Fact]
    public async Task GeneratorsHeader_OverflightOnly_CountsAndSummarizesIt()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima", $"\"overflightGenerators\": [{OverflightGenerator}]");

        Assert.Equal(1, general.GeneratorsCount);
        Assert.Equal("Overflight, every 5:00", general.GeneratorsSummary);
    }

    [Fact]
    public async Task GeneratorsHeader_AllThreeKinds_CountsAllAndSummarizesArrivalsFirst()
    {
        (_, ScenarioGeneralViewModel general) = await Open(
            "Lima",
            $"\"aircraftGenerators\": [{IfrGenerator}], \"vfrArrivalGenerators\": [{VfrGenerator}], "
                + $"\"overflightGenerators\": [{OverflightGenerator}]"
        );

        Assert.Equal(3, general.GeneratorsCount);
        Assert.Equal("Arrival 28L, every 3:00 · VFR arrival, every 5:00 · Overflight, every 5:00", general.GeneratorsSummary);
    }

    [Fact]
    public async Task GeneratorsHeader_NoGenerators_CountsZeroAndSaysNone()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        Assert.Equal(0, general.GeneratorsCount);
        Assert.Equal("None", general.GeneratorsSummary);
    }

    [Fact]
    public async Task SidecarFields_SidecarWritingOff_AreDisabled_WithTheSessionsNote()
    {
        _fx.AddCopy("L1", "Lima");
        File.WriteAllText(_fx.Store.GetScenarioSidecarPath(ScenarioEditorFixture.Zoa, "L1"), "{ not json");
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, "L1");
        var general = new ScenarioGeneralViewModel(session, _fx.Services());
        _generals.Add(general);
        await _fx.Ui.Run(general.PickersLoaded);

        Assert.False(general.IsSidecarEditable);
        Assert.NotNull(session.SidecarNote);
        Assert.Equal(session.SidecarNote, general.SidecarOffNote);
        general.LowestPositionSelection = general.LowestPositionOptions.First(o => o.Value == "TWR");
        Assert.False(session.CanUndo);
        Assert.Equal("", general.LowestPositionSelection?.Value);
    }

    [Fact]
    public async Task LowestPositionOptions_TwrStudent_OfferDelGndTwr()
    {
        _fx.ConfigBody = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        (_, ScenarioGeneralViewModel general) = await Open("Lima");
        Assert.Equal(["", "DEL", "GND", "TWR", "APP", "CTR"], general.LowestPositionOptions.Select(o => o.Value));

        general.StudentPositionId = OakTwrId;
        general.CommitStudentPositionCommand.Execute(null);

        Assert.Equal(["", "DEL", "GND", "TWR"], general.LowestPositionOptions.Select(o => o.Value));
    }

    [Fact]
    public async Task LowestPositionOptions_StoredValueAboveTheStudent_StaysListed()
    {
        _fx.ConfigBody = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        _fx.AddCopy("L1", "Lima", $"\"studentPositionId\": \"{OakTwrId}\"");
        File.WriteAllText(_fx.Store.GetScenarioSidecarPath(ScenarioEditorFixture.Zoa, "L1"), """{ "studentLowestPosition": "APP" }""");
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, "L1");
        var general = new ScenarioGeneralViewModel(session, _fx.Services());
        _generals.Add(general);
        await _fx.Ui.Run(general.PickersLoaded);

        Assert.Equal(["", "DEL", "GND", "TWR", "APP"], general.LowestPositionOptions.Select(o => o.Value));
        Assert.Equal("APP", general.LowestPositionSelection?.Value);

        general.LowestPositionSelection = general.LowestPositionOptions.First(o => o.Value == "TWR");

        Assert.Equal(["", "DEL", "GND", "TWR"], general.LowestPositionOptions.Select(o => o.Value));
        Assert.Equal("TWR", general.LowestPositionSelection?.Value);
    }

    [Fact]
    public async Task ApplyIssues_LowestPositionWarning_ShowsUnderThePicker()
    {
        (_, ScenarioGeneralViewModel general) = await Open("Lima");

        general.ApplyIssues([
            new ScenarioEditIssue(
                ScenarioEditIssueSeverity.Warning,
                null,
                null,
                ScenarioEditFields.StudentLowestPosition,
                null,
                "Student lowest position APP is above the student position OAK_TWR (TWR); the room ignores it."
            ),
        ]);

        Assert.NotNull(general.LowestPositionIssue);
        Assert.Equal(
            "Student lowest position APP is above the student position OAK_TWR (TWR); the room ignores it.",
            general.LowestPositionIssue.Text
        );
        Assert.True(general.LowestPositionIssue.IsWarning);
    }

    [Fact]
    public async Task LowestPositionOptions_StudentLevelUnknown_OfferAllFive()
    {
        _fx.ConfigBody = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        (_, ScenarioGeneralViewModel general) = await Open("Lima", "\"studentPositionId\": \"GONE1\"");

        Assert.Equal(["", "DEL", "GND", "TWR", "APP", "CTR"], general.LowestPositionOptions.Select(o => o.Value));
    }

    [Fact]
    public async Task LiveSession_Toggle_WritesTheScenariosFlag_AsOneUndoStep()
    {
        (ScenarioEditSession session, ScenarioGeneralViewModel general) = await Open("Lima");
        Assert.False(general.LiveSession);

        general.LiveSession = true;

        Assert.True(session.Document.Scenario.LiveSession);
        Assert.Equal("Edit live session", session.UndoDescription);
        Assert.True(session.Undo());
        general.Reload();
        Assert.False(general.LiveSession);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task ActiveRunways_OpenedBeforeNavdata_FollowTheNavdataLoad()
    {
        TestVnasData.EnsureInitialized();
        _fx.AddCopy(
            "L1",
            "Lima",
            "\"primaryAirportId\": \"OAK\", \"aircraft\": [{\"id\": \"A1\", \"aircraftId\": \"N1\", \"aircraftType\": \"C172\", "
                + "\"airportId\": \"SFO\", \"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}], "
                + "\"initializationTriggers\": [{\"command\": \"ARWY OAK 28R 30\", \"timeOffset\": 0}]"
        );
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, "L1");
        bool loaded = false;
        var ready = new TaskCompletionSource();
        var general = new ScenarioGeneralViewModel(session, _fx.Services(), ready.Task, () => loaded ? NavigationDatabase.Instance : null);
        _generals.Add(general);
        await _fx.Ui.Run(general.PickersLoaded);
        Assert.Equal(["OAK"], general.ActiveRunwayRows.Select(r => r.Airport));
        Assert.Null(general.ActiveRunwayRows[0].Watermark);

        loaded = true;
        ready.SetResult();
        await _fx.Ui.Run(general.NavDataRefreshed);

        Assert.Equal(["OAK", "SFO"], general.ActiveRunwayRows.Select(r => r.Airport));
        Assert.Equal("From ARWY trigger: 28R 30", general.ActiveRunwayRows[0].Watermark);
    }

    private static string SimTestData(string name) => Path.Combine(TestRepo.Root("the ZOA snapshot"), "tests", "Yaat.Sim.Tests", "TestData", name);

    // Working copy L1 with the name and extra members, its session, and a General tab whose pickers have loaded.
    private async Task<(ScenarioEditSession Session, ScenarioGeneralViewModel General)> Open(string name, string extra = "")
    {
        _fx.AddCopy("L1", name, extra);
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, "L1");
        var general = new ScenarioGeneralViewModel(session, _fx.Services());
        _generals.Add(general);
        await _fx.Ui.Run(general.PickersLoaded);
        return (session, general);
    }
}
