using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor's scenario-level findings: each shows under the box it is about (rating, primary airport, trigger list,
/// generator row, name) or beside the Aircraft tab, an Info as Info, and the status-bar badge counts every finding of the last
/// run by severity and lists them, Error first, each with the path of its field. Real navdata.
/// </summary>
public sealed class ScenarioFindingsTests : IDisposable
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    private const string Airborne =
        "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": []}";

    private const string NoStand =
        "{\"id\": \"01KSECOND\", \"aircraftId\": \"UAL2\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}";

    private const string TaxiAtOak =
        "{\"id\": \"01KTAXIER\", \"aircraftId\": \"UAL3\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\", \"parking\": \"GA7\"}, "
        + "\"presetCommands\": [{\"id\": \"01KTAXI\", \"command\": \"TAXI B\", \"timeOffset\": 0}]}";

    private const string ArwyTrigger = "\"initializationTriggers\": [{\"id\": \"01KT1\", \"command\": \"ARWY 30\", \"timeOffset\": 0}]";

    private const string BadVfrGenerator =
        "{\"id\": \"01KV1\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 20, \"maxDistance\": 10, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}";

    private const string BadVfrAltitudes =
        "{\"id\": \"01KV2\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 10, \"maxDistance\": 20, "
        + "\"altitudeMin\": 6000, \"altitudeMax\": 4000, \"intervalTime\": 300}";

    private const string BadOverflight =
        "{\"id\": \"01KO1\", \"fromBearingFrom\": 0, \"fromBearingTo\": 90, \"toBearingFrom\": 180, \"toBearingTo\": 270, "
        + "\"initialDistance\": 10, \"maxDistance\": 20, \"altitudeMin\": 9000, \"altitudeMax\": 5000, \"intervalTime\": 300}";

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioFindingsTests() => TestVnasData.EnsureInitialized();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task MinimumRatingFinding_ShowsUnderTheRatingBox()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Rating", $"\"minimumRating\": \"Z9\", {ArwyTrigger}, \"aircraft\": [{Airborne}]");

        ScenarioFieldIssue issue = Assert.IsType<ScenarioFieldIssue>(editor.General!.MinimumRatingIssue);
        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Contains("Z9", issue.Text, StringComparison.Ordinal);
        Assert.True(issue.IsAdvisory);
        Assert.False(issue.IsInfo);
    }

    [Fact]
    public async Task PrimaryAirportIssue_ShowsUnderTheAirportBox()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Airport", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");
        Assert.Null(editor.General!.PrimaryAirportIssue);

        editor.General.ApplyIssues([
            new ScenarioEditIssue(ScenarioEditIssueSeverity.Warning, null, null, ScenarioEditFields.PrimaryAirport, null, "No ground map for KOAK."),
        ]);

        Assert.Equal("No ground map for KOAK.", editor.General.PrimaryAirportIssue?.Text);
        Assert.Equal(ScenarioEditIssueSeverity.Warning, editor.General.PrimaryAirportIssue?.Severity);
    }

    [Fact]
    public async Task ArwyInfoFinding_ShowsUnderTheTriggerList_AsInfo()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Triggers", $"\"aircraft\": [{Airborne}]");

        ScenarioFieldIssue issue = Assert.IsType<ScenarioFieldIssue>(editor.General!.TriggersIssue);
        Assert.Equal(ScenarioEditIssueSeverity.Info, issue.Severity);
        Assert.Contains("ARWY", issue.Text, StringComparison.Ordinal);
        Assert.True(issue.IsInfo);
        Assert.True(issue.IsAdvisory);
    }

    [Fact]
    public async Task GeneratorFinding_ShowsUnderItsRow_AndSurvivesARowRebuild()
    {
        ScenarioEditorViewModel editor = await OpenAsync(
            "S1-OAK Generators",
            $"{ArwyTrigger}, \"aircraft\": [{Airborne}], \"vfrArrivalGenerators\": [{BadVfrGenerator}], \"overflightGenerators\": [{BadOverflight}]"
        );
        ScenarioGeneralViewModel general = editor.General!;
        Assert.Equal("Initial distance is beyond max distance.", general.VfrArrivalGenerators[0].Issue?.Text);
        Assert.Equal("Min altitude is above max altitude.", general.OverflightGenerators[0].Issue?.Text);
        ScenarioVfrArrivalGeneratorRowViewModel before = general.VfrArrivalGenerators[0];

        // The add rebuilds every row; the checks have not run again yet.
        general.AddVfrArrivalGeneratorCommand.Execute(null);

        Assert.NotSame(before, general.VfrArrivalGenerators[0]);
        Assert.Equal("Initial distance is beyond max distance.", general.VfrArrivalGenerators[0].Issue?.Text);
        Assert.Equal(ScenarioEditIssueSeverity.Warning, general.VfrArrivalGenerators[0].Issue?.Severity);
        Assert.Equal("Min altitude is above max altitude.", general.OverflightGenerators[0].Issue?.Text);
    }

    [Fact]
    public async Task EmptyScenarioFinding_ShowsBesideTheAircraftTab()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Empty", ArwyTrigger);

        Assert.Equal(ScenarioEditIssueSeverity.Warning, editor.AircraftTabIssue?.Severity);

        ScenarioEditorViewModel full = await OpenAsync("S1-OAK Full", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]", "L2");
        Assert.Null(full.AircraftTabIssue);
    }

    [Fact]
    public async Task FacilityPrefixInfo_IsInfoNotWarning()
    {
        ScenarioEditorViewModel editor = await OpenAsync("Lima", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");

        ScenarioFieldIssue issue = Assert.IsType<ScenarioFieldIssue>(editor.General!.NameIssue);
        Assert.Equal(ScenarioEditIssueSeverity.Info, issue.Severity);
        Assert.True(issue.IsInfo);
    }

    [Fact]
    public async Task Badge_CountsErrorsWarningsAndInfos_IncludingAircraftFindings()
    {
        ScenarioEditorViewModel editor = await OpenAsync("Lima", $"\"minimumRating\": \"Z9\", \"aircraft\": [{Airborne}, {NoStand}]");
        IReadOnlyList<ScenarioEditIssue> issues = editor.Validation!.Issues;

        Assert.Equal(issues.Count(i => i.Severity == ScenarioEditIssueSeverity.Error), editor.ChecksErrorCount);
        Assert.Equal(issues.Count(i => i.Severity == ScenarioEditIssueSeverity.Warning), editor.ChecksWarningCount);
        Assert.Equal(issues.Count(i => i.Severity == ScenarioEditIssueSeverity.Info), editor.ChecksInfoCount);
        Assert.True(editor.ChecksErrorCount >= 1);
        Assert.True(editor.ChecksWarningCount >= 1);
        Assert.True(editor.ChecksInfoCount >= 2);
        Assert.Contains(editor.Findings, f => (f.AircraftId == "01KSECOND") && (f.Severity == ScenarioEditIssueSeverity.Error));
        Assert.True(editor.ChecksHasFindings);
        Assert.True(editor.ChecksBadgeVisible);
    }

    [Fact]
    public async Task ChecksTip_CountsEachSeverityUnderItsOwnName_AndFollowsAnEdit()
    {
        ScenarioEditorViewModel editor = await OpenAsync(
            "Lima",
            $"\"minimumRating\": \"Z9\", \"aircraft\": [{Airborne}, {NoStand}], "
                + $"\"vfrArrivalGenerators\": [{BadVfrGenerator}, {BadVfrAltitudes}], \"overflightGenerators\": [{BadOverflight}]"
        );
        int[] counts = [editor.ChecksErrorCount, editor.ChecksWarningCount, editor.ChecksInfoCount];
        Assert.Equal(3, counts.Distinct().Count());
        AssertTipHolds(editor);
        string before = editor.ChecksTip;
        bool raised = false;
        editor.PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(ScenarioEditorViewModel.ChecksTip);

        editor.General!.RemoveVfrArrivalGeneratorCommand.Execute(editor.General.VfrArrivalGenerators[0]);
        await SettleAsync(editor);

        Assert.True(raised);
        Assert.NotEqual(before, editor.ChecksTip);
        AssertTipHolds(editor);
    }

    [Fact]
    public void CountOf_OneIsSingular_EveryOtherCountPlural()
    {
        Assert.Equal("1 " + ScenarioEditorViewModel.NoteNoun, ScenarioEditorViewModel.CountOf(1, ScenarioEditorViewModel.NoteNoun));
        Assert.Equal("0 " + ScenarioEditorViewModel.NoteNoun + "s", ScenarioEditorViewModel.CountOf(0, ScenarioEditorViewModel.NoteNoun));
        Assert.Equal("2 " + ScenarioEditorViewModel.NoteNoun + "s", ScenarioEditorViewModel.CountOf(2, ScenarioEditorViewModel.NoteNoun));
    }

    [Fact]
    public async Task Badge_IgnoresNotChecked()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Taxi", $"{ArwyTrigger}, \"aircraft\": [{Airborne}, {TaxiAtOak}]");
        IReadOnlyList<ScenarioEditIssue> issues = editor.Validation!.Issues;
        Assert.Contains(issues, i => i.Severity == ScenarioEditIssueSeverity.NotChecked);

        int counted = issues.Count(i => i.Severity != ScenarioEditIssueSeverity.NotChecked);
        Assert.Equal(counted, editor.ChecksErrorCount + editor.ChecksWarningCount + editor.ChecksInfoCount);
        Assert.Equal(counted, editor.Findings.Count);
        Assert.DoesNotContain(editor.Findings, f => f.Severity == ScenarioEditIssueSeverity.NotChecked);
    }

    [Fact]
    public async Task Badge_ShowsNoProblemsWithNoFindings()
    {
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Clean", $"{ArwyTrigger}, \"aircraft\": [{Airborne}]");

        Assert.Empty(editor.Validation!.Issues);
        Assert.Empty(editor.Findings);
        Assert.Equal(0, editor.ChecksErrorCount + editor.ChecksWarningCount + editor.ChecksInfoCount);
        Assert.False(editor.ChecksHasFindings);
        Assert.True(editor.ChecksBadgeVisible);
    }

    [Fact]
    public async Task List_OrdersErrorWarningInfo_WithFieldPaths()
    {
        ScenarioEditorViewModel editor = await OpenAsync(
            "Lima",
            $"\"minimumRating\": \"Z9\", \"aircraft\": [{Airborne}, {NoStand}], \"vfrArrivalGenerators\": [{BadVfrGenerator}]"
        );
        IReadOnlyList<ScenarioFindingRow> rows = editor.Findings;

        Assert.Equal(rows.OrderBy(r => r.Severity).Select(r => r.Severity), rows.Select(r => r.Severity));
        Assert.Contains(rows, r => (r.FieldPath == "Aircraft › UAL2") && (r.Severity == ScenarioEditIssueSeverity.Error));
        Assert.Contains(rows, r => (r.FieldPath == "Settings › Minimum rating") && (r.Severity == ScenarioEditIssueSeverity.Warning));
        Assert.Contains(rows, r => (r.FieldPath == "Generators › VFR arrival 1") && (r.Severity == ScenarioEditIssueSeverity.Warning));
        Assert.Contains(rows, r => (r.FieldPath == "Initialization triggers") && (r.Severity == ScenarioEditIssueSeverity.Info));
        Assert.Contains(rows, r => (r.FieldPath == "Settings › Name") && (r.Severity == ScenarioEditIssueSeverity.Info));
        Assert.StartsWith($"{rows.Count} ", editor.ChecksHeaderText, StringComparison.Ordinal);
        Assert.EndsWith(" Lima", editor.ChecksHeaderText, StringComparison.Ordinal);

        Assert.Equal("ATC positions › row 2", PathOf(ScenarioEditFields.AtcPosition(1)));
        Assert.Equal("Generators › Overflight 1", PathOf(ScenarioEditFields.OverflightGenerator(0)));
        Assert.Equal("Settings › Primary airport", PathOf(ScenarioEditFields.PrimaryAirport));
        Assert.Equal("Settings › Student position", PathOf(ScenarioEditFields.StudentPosition));
        Assert.Equal($"Settings › {ScenarioGeneralViewModel.LowestPositionLabel}", PathOf(ScenarioEditFields.StudentLowestPosition));
        Assert.Equal("Aircraft tab", PathOf(ScenarioEditFields.Aircraft));
        Assert.Equal("Scenario", PathOf(ScenarioEditFields.Scenario));
    }

    [Fact]
    public async Task GeneratorHint_ClearsOnDelete_UntilTheNextRun()
    {
        ScenarioEditorViewModel editor = await OpenAsync(
            "S1-OAK Delete",
            $"{ArwyTrigger}, \"aircraft\": [{Airborne}], \"vfrArrivalGenerators\": [{BadVfrGenerator}, {BadVfrAltitudes}]"
        );
        ScenarioGeneralViewModel general = editor.General!;
        Assert.Equal("Initial distance is beyond max distance.", general.VfrArrivalGenerators[0].Issue?.Text);

        general.RemoveVfrArrivalGeneratorCommand.Execute(general.VfrArrivalGenerators[0]);

        Assert.Null(general.VfrArrivalGenerators[0].Issue);
        await SettleAsync(editor);
        Assert.Equal("Min altitude is above max altitude.", general.VfrArrivalGenerators[0].Issue?.Text);
    }

    [Fact]
    public async Task AtcHint_ClearsOnMove_UntilTheNextRun()
    {
        _fx.ConfigBody = ScenarioEditorFixture.ZoaConfig();
        string atc =
            "\"atc\": [{\"id\": \"01KA1\", \"artccId\": \"ZOA\", \"positionId\": \"01NOTAPOSITION000000000000\"}, "
            + $"{{\"id\": \"01KA2\", \"artccId\": \"ZOA\", \"positionId\": \"{ScenarioEditorFixture.ZoaSector14Id}\"}}]";
        ScenarioEditorViewModel editor = await OpenAsync("S1-OAK Move", $"{ArwyTrigger}, \"aircraft\": [{Airborne}], {atc}");
        ScenarioGeneralViewModel general = editor.General!;
        Assert.NotNull(general.AtcPositions[0].PositionIssue);
        Assert.Null(general.AtcPositions[1].PositionIssue);

        general.MoveAtcPositionDownCommand.Execute(general.AtcPositions[0]);

        Assert.All(general.AtcPositions, r => Assert.Null(r.PositionIssue));
        await SettleAsync(editor);
        Assert.Null(general.AtcPositions[0].PositionIssue);
        Assert.NotNull(general.AtcPositions[1].PositionIssue);
    }

    [Fact]
    public async Task RowHints_ClearOnUndo_UntilTheNextRun()
    {
        ScenarioEditorViewModel editor = await OpenAsync(
            "Lima",
            $"{ArwyTrigger}, \"aircraft\": [{Airborne}], \"vfrArrivalGenerators\": [{BadVfrGenerator}]"
        );
        ScenarioGeneralViewModel general = editor.General!;
        general.AddVfrArrivalGeneratorCommand.Execute(null);
        await SettleAsync(editor);
        Assert.NotNull(general.VfrArrivalGenerators[0].Issue);

        editor.UndoCommand.Execute(null);

        Assert.Null(editor.General!.VfrArrivalGenerators[0].Issue);
        Assert.NotNull(editor.General.NameIssue);
        await SettleAsync(editor);
        Assert.Equal("Initial distance is beyond max distance.", editor.General.VfrArrivalGenerators[0].Issue?.Text);
    }

    private static void AssertTipHolds(ScenarioEditorViewModel editor)
    {
        string tip = editor.ChecksTip;
        Assert.Contains(ScenarioEditorViewModel.CountOf(editor.ChecksErrorCount, ScenarioEditorViewModel.ErrorNoun), tip, StringComparison.Ordinal);
        Assert.Contains(
            ScenarioEditorViewModel.CountOf(editor.ChecksWarningCount, ScenarioEditorViewModel.WarningNoun),
            tip,
            StringComparison.Ordinal
        );
        Assert.Contains(ScenarioEditorViewModel.CountOf(editor.ChecksInfoCount, ScenarioEditorViewModel.NoteNoun), tip, StringComparison.Ordinal);
    }

    private static string PathOf(string field) =>
        ScenarioFindingRow.Of(new ScenarioEditIssue(ScenarioEditIssueSeverity.Warning, null, null, field, null, "m")).FieldPath;

    // The editor on a new copy, its first runs settled.
    private async Task<ScenarioEditorViewModel> OpenAsync(string name, string extra, string id = "L1")
    {
        _fx.AddCopy(id, name, extra);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(id);
        await SettleAsync(editor);
        return editor;
    }

    // Runs posted actions until the latest run is done, and again while a later run replaced it or a post is still queued.
    private async Task SettleAsync(ScenarioEditorViewModel editor)
    {
        ScenarioValidationViewModel validation = editor.Validation!;
        Task run;
        do
        {
            run = validation.Recomputed;
            await _fx.Ui.Run(run.WaitAsync(HangGuard, TestContext.Current.CancellationToken));
        } while ((!ReferenceEquals(run, validation.Recomputed)) || (_fx.Ui.Count > 0));
    }
}
