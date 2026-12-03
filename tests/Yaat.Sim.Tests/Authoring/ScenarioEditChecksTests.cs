using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// The Scenario Editor's live checks over real scenarios: the untouched corpus gives no error, and a real scenario edited
/// to break one check fires that check on the aircraft, field and preset it broke. Positions are checked against a
/// catalog of the committed ZOA and ZLA snapshots plus each scenario's own ATC rows; TAXI presets route on the committed
/// OAK layout.
/// </summary>
public sealed class ScenarioEditChecksTests
{
    private const string Oak4 = "01HG3N8Q5PPR7QXZK33ZPC4D5M";

    private static readonly string ExamplesDir = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples");

    private static readonly string TestDataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    private static readonly string[] TestDataScenarios =
    [
        Path.Combine("VnasTraining", "01H06NVK7VN8BS7MCDXHKJZ7MQ.json"),
        Path.Combine("VnasTraining", "01H08FSWF5NCDXTQMQ3BWB0BND.json"),
        "oak-arrival-generators-scenario.json",
        "issue153-s2-oak-5-2-scenario.json",
        "sfo-gc-scenario.json",
    ];

    private static readonly TestAirportGroundData Layouts = new();

    /// <summary>Every example scenario under <c>docs/atctrainer-scenario-examples</c>, then the TestData scenarios.</summary>
    public static TheoryData<string> CorpusScenarios()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(ExamplesDir, "*.json").Order(StringComparer.Ordinal))
        {
            data.Add(path);
        }

        foreach (string relative in TestDataScenarios)
        {
            data.Add(Path.Combine(TestDataDir, relative));
        }

        return data;
    }

    /// <summary>Every starting-condition kind the editor lists.</summary>
    public static TheoryData<string> Kinds() => [.. StartingConditionKinds.Kinds];

    [Theory]
    [MemberData(nameof(CorpusScenarios))]
    public void Corpus_Untouched_ReportsNoErrors(string scenarioPath)
    {
        Scenario scenario = Read(scenarioPath);

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, Layouts));

        foreach (ScenarioEditIssue warning in issues.Where(i => i.Severity != ScenarioEditIssueSeverity.Error))
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{Path.GetFileName(scenarioPath)}: {Describe(warning)}");
        }

        ScenarioEditIssue[] errors = [.. issues.Where(i => i.Severity == ScenarioEditIssueSeverity.Error)];
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(Describe)));
    }

    [Fact]
    public void PresetTypo_FiresOnThatAircraftAndPreset()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        PresetCommand preset = aircraft.PresetCommands[0];
        preset.Command = "DM 2O";

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        Assert.Equal(aircraft.Id, issue.AircraftId);
        Assert.Equal("N80ZU", issue.Callsign);
        Assert.Equal(ScenarioEditFields.PresetCommand, issue.Field);
        Assert.Equal(preset.Id, issue.PresetId);
    }

    [Fact]
    public void ProcedureNotFound_Fires()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        string missing = MissingProcedureOn(scenario);
        NavigationDatabase navDb = NavigationDatabase.Instance;
        Assert.NotNull(navDb.GetFixPosition(missing[..^1]));
        Assert.Null(navDb.GetFixPosition(missing));
        Assert.Null(navDb.ResolveSidId(missing));
        Assert.Null(navDb.ResolveStarId(missing));
        aircraft.StartingConditions.NavigationPath = missing + " OAK";

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        Assert.Equal(aircraft.Id, issue.AircraftId);
        Assert.Equal(ScenarioEditFields.NavigationPath, issue.Field);
        Assert.Contains(missing, issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateCallsign_FiresOnEveryAircraftOfTheGroup_CaseInsensitive()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft first = scenario.Aircraft[0];
        ScenarioAircraft second = scenario.Aircraft[1];
        second.AircraftId = first.AircraftId.ToLowerInvariant();

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

        ScenarioEditIssue[] callsigns = [.. issues.Where(i => i.Field == ScenarioEditFields.Callsign)];
        Assert.Equal([first.Id, second.Id], callsigns.Select(i => i.AircraftId));
        Assert.All(callsigns, i => Assert.Equal(ScenarioEditIssueSeverity.Error, i.Severity));
        Assert.Equal(2, issues.Count(i => i.Severity == ScenarioEditIssueSeverity.Error));
    }

    [Fact]
    public void AutoTrackWithoutPosition_Fires()
    {
        Scenario scenario = Read(Example("01HCHWFSVGKA6H0F0QSFFG9MMN"));
        ScenarioAircraft aircraft = scenario.Aircraft.First(a => a.AutoTrackConditions is not null);
        aircraft.AutoTrackConditions!.PositionId = "";

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        Assert.Equal(aircraft.Id, issue.AircraftId);
        Assert.Equal(ScenarioEditFields.AutoTrackPosition, issue.Field);
    }

    [Fact]
    public void AutoTrackPositionNotInCatalog_Warns_AndQuietWithNoCatalog()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        aircraft.AutoTrackConditions!.PositionId = "01NOTAPOSITION000000000000";

        IReadOnlyList<ScenarioEditIssue> withCatalog = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));
        IReadOnlyList<ScenarioEditIssue> withoutCatalog = ScenarioEditChecks.Run(
            scenario,
            new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, null, null, null, null)
        );

        ScenarioEditIssue issue = Assert.Single(withCatalog, i => (i.AircraftId == aircraft.Id) && (i.Field == ScenarioEditFields.AutoTrackPosition));
        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.DoesNotContain(withoutCatalog, i => i.Field == ScenarioEditFields.AutoTrackPosition);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void KindMissingField_Fires_PerKind(string kind)
    {
        IReadOnlyList<string> required = StartingConditionKinds.RequiredOf(kind);
        Assert.NotEmpty(required);
        foreach (string member in required)
        {
            (Scenario scenario, ScenarioAircraft aircraft) = FirstOfKind(kind);
            Clear(aircraft.StartingConditions, member);

            IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

            ScenarioEditIssue issue = Assert.Single(issues, i => (i.AircraftId == aircraft.Id) && (i.Field == member));
            Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Severity);
        }
    }

    [Fact]
    public void TaxiPresetUnroutable_Fires_OnRealOak()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N172SP");
        PresetCommand preset = aircraft.PresetCommands[0];
        Assert.Equal("TAXI D C B 28R", preset.Command);
        preset.Command = "TAXI D ZZ B 28R";

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, Layouts));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
        Assert.Equal(aircraft.Id, issue.AircraftId);
        Assert.Equal(ScenarioEditFields.PresetCommand, issue.Field);
        Assert.Equal(preset.Id, issue.PresetId);
    }

    [Fact]
    public void TaxiAtGateDestination_IsNotChecked()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N172SP");
        PresetCommand preset = aircraft.PresetCommands[0];
        preset.Command = "TAXI D C @GATE";

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, Layouts));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.PresetId == preset.Id);
        Assert.Equal(ScenarioEditIssueSeverity.NotChecked, issue.Severity);
        Assert.DoesNotContain(issues, i => i.Severity == ScenarioEditIssueSeverity.Error);
    }

    [Fact]
    public void OnlyTheFirstTaxi_IsChecked()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N172SP");
        aircraft.PresetCommands.Add(new PresetCommand { Id = "01KTESTSECONDTAXI000000000", Command = "TAXI D ZZ B 28R" });

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, Layouts));

        Assert.DoesNotContain(issues, i => i.AircraftId == aircraft.Id);
    }

    [Fact]
    public void TaxiOnAParkingStartWithNoMap_IsNotChecked()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N172SP");
        PresetCommand preset = aircraft.PresetCommands[0];
        Assert.Equal(StartingConditionKinds.Parking, aircraft.StartingConditions.Type);
        Assert.Equal("TAXI D C B 28R", preset.Command);

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));

        ScenarioEditIssue issue = Assert.Single(issues, i => i.PresetId == preset.Id);
        Assert.Equal(ScenarioEditIssueSeverity.NotChecked, issue.Severity);
        Assert.Equal(aircraft.Id, issue.AircraftId);
        Assert.Equal(ScenarioEditFields.PresetCommand, issue.Field);
    }

    [Fact]
    public void TaxiOnAnAirborneStart_IsNeverNotChecked()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        PresetCommand preset = aircraft.PresetCommands[0];
        preset.Command = "TAXI B 28R";

        IReadOnlyList<ScenarioEditIssue> withoutMaps = ScenarioEditChecks.Run(scenario, Inputs(scenario, null));
        IReadOnlyList<ScenarioEditIssue> withMaps = ScenarioEditChecks.Run(scenario, Inputs(scenario, Layouts));

        Assert.DoesNotContain(withoutMaps, i => i.PresetId == preset.Id);
        Assert.DoesNotContain(withMaps, i => i.PresetId == preset.Id);
    }

    [Fact]
    public void NavdataNotLoaded_ReportsAnIssue_AndDoesNotThrow()
    {
        Scenario scenario = Read(Example(Oak4));

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(
            scenario,
            new ScenarioEditInputs(() => false, null, Layouts, null, null, null)
        );

        ScenarioEditIssue issue = Assert.Single(issues);
        Assert.Null(issue.AircraftId);
        Assert.Equal(ScenarioEditFields.Scenario, issue.Field);
        Assert.Equal(ScenarioEditChecks.NavdataNotLoadedText, issue.Message);
    }

    [Fact]
    public void SharedStand_TaxiTargetAndParkedAircraft_WarnBoth()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", "A1", null), Parked("N202CD", "SFO", "B2", "TAXI A @A1"));

        List<ScenarioEditIssue> warnings = SharedStandWarnings(scenario);

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(ScenarioEditIssueSeverity.Warning, w.Severity));
        ScenarioEditIssue parked = Assert.Single(warnings, w => w.Callsign == "N101AB");
        Assert.Equal("N101AB and N202CD both name stand A1 at SFO", parked.Message);
        Assert.Equal(ScenarioEditFields.Parking, parked.Field);
        ScenarioEditIssue taxiing = Assert.Single(warnings, w => w.Callsign == "N202CD");
        Assert.Equal("N202CD and N101AB both name stand A1 at SFO", taxiing.Message);
        Assert.Equal(ScenarioEditFields.PresetCommand, taxiing.Field);
        Assert.Equal(scenario.Aircraft[1].PresetCommands[0].Id, taxiing.PresetId);
    }

    [Fact]
    public void SharedStand_TwoTaxiTargets_WarnBoth()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", "B1", "TAXI A @A1"), Parked("N202CD", "SFO", "B2", "TAXI A @a1"));

        List<ScenarioEditIssue> warnings = SharedStandWarnings(scenario);

        Assert.Equal(
            ["N101AB and N202CD both name stand A1 at SFO", "N202CD and N101AB both name stand A1 at SFO"],
            warnings.Select(w => w.Message).Order(StringComparer.Ordinal)
        );
        Assert.All(warnings, w => Assert.Equal(ScenarioEditFields.PresetCommand, w.Field));
    }

    [Fact]
    public void SharedStand_TwoParkedStartsAtOneStand_DoNotWarn()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", "A1", null), Parked("N202CD", "SFO", "A1", null));

        Assert.Empty(SharedStandWarnings(scenario));
    }

    [Fact]
    public void SharedStand_DifferentAirports_DoNotWarn()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", "A1", null), Parked("N202CD", "OAK", "B2", "TAXI A @A1"));

        Assert.Empty(SharedStandWarnings(scenario));
    }

    [Fact]
    public void SharedStand_OwnTaxiToItsOwnStand_PlusAnotherTaxi_WarnsOncePerField()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", "A1", "TAXI A @A1"), Parked("N202CD", "SFO", "B2", "TAXI A @A1"));

        List<ScenarioEditIssue> warnings = SharedStandWarnings(scenario);

        Assert.Equal(
            ["N101AB parking", "N101AB presetCommand", "N202CD presetCommand"],
            warnings.Select(w => $"{w.Callsign} {w.Field}").Order(StringComparer.Ordinal)
        );
        Assert.All(warnings.Where(w => w.Callsign == "N101AB"), w => Assert.Equal("N101AB and N202CD both name stand A1 at SFO", w.Message));
        Assert.Equal("N202CD and N101AB both name stand A1 at SFO", Assert.Single(warnings, w => w.Callsign == "N202CD").Message);
    }

    [Fact]
    public void SharedStand_NamesTheStandAsTheFirstClaimWroteIt()
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", " a1 ", null), Parked("N202CD", "SFO", "B2", "TAXI A @A1"));

        List<ScenarioEditIssue> warnings = SharedStandWarnings(scenario);

        Assert.Equal(
            ["N101AB and N202CD both name stand a1 at SFO", "N202CD and N101AB both name stand a1 at SFO"],
            warnings.Select(w => w.Message).Order(StringComparer.Ordinal)
        );
    }

    private const string Fat7 = "01HM8ARK79GCPJZG7RW6A0EEKW";

    private const string UnknownTypePrefix = "YAAT doesn't recognise type";

    [Fact]
    public void UnknownType_Warns()
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        aircraft.AircraftType = "ZZZ9";

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, aircraft.Id, ScenarioEditFields.AircraftType),
            (issue.Severity, issue.AircraftId, issue.Field)
        );
        Assert.Equal("YAAT doesn't recognise type ZZZ9; it will fly with generic jet performance.", issue.Message);
    }

    [Theory]
    [InlineData("B738/L")]
    [InlineData("H/A333/L")]
    public void KnownFlownType_WithAWakePrefixOrSuffix_DoesNotWarn(string type)
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Read(Example(Oak4));
        Callsign(scenario, "N80ZU").AircraftType = type;

        Assert.DoesNotContain(RunAll(scenario), i => (i.Callsign == "N80ZU") && i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownFlownType_WithASuffix_WarnsWithTheTypeAsWritten()
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        aircraft.AircraftType = "ZZZZ/L";

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));

        Assert.Equal(
            (ScenarioEditIssueSeverity.Warning, "YAAT doesn't recognise type ZZZZ/L; it will fly with generic jet performance."),
            (issue.Severity, issue.Message)
        );
    }

    // The engine flies a type it has no category for as its sibling, so the warning follows the engine: a type known only
    // through the sibling map is silent, and one in neither table still warns.
    [Fact]
    public void SiblingOnlyType_DoesNotWarn_ATypeInNeitherTableStillDoes()
    {
        TestVnasData.EnsureInitialized();
        string siblingPath = Path.Combine(AppContext.BaseDirectory, "Data", "AircraftProfileSiblings.json");
        Dictionary<string, string> siblings = AircraftSiblingMap.LoadFromFile(siblingPath);
        string? siblingOnly = siblings.Keys.FirstOrDefault(type => AircraftCategorization.IsKnownType(type) && (!AircraftTypeCatalog.IsKnown(type)));
        Assert.False(string.IsNullOrEmpty(siblingOnly), "the sibling map holds a type the catalog does not");

        Scenario scenario = Read(Example(Oak4));
        Callsign(scenario, "N80ZU").AircraftType = siblingOnly!;

        Assert.DoesNotContain(RunAll(scenario), i => (i.Callsign == "N80ZU") && i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));

        Callsign(scenario, "N80ZU").AircraftType = "ZZZ9";
        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));

        Assert.Equal("YAAT doesn't recognise type ZZZ9; it will fly with generic jet performance.", issue.Message);
    }

    [Fact]
    public void KnownType_DoesNotWarn()
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Read(Example(Oak4));
        Callsign(scenario, "N80ZU").AircraftType = "C172";

        Assert.DoesNotContain(RunAll(scenario), i => (i.Callsign == "N80ZU") && i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void BlankType_DoesNotWarn()
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Read(Example(Oak4));
        Callsign(scenario, "N80ZU").AircraftType = "  ";

        Assert.DoesNotContain(RunAll(scenario), i => (i.Callsign == "N80ZU") && i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownType_WithAnEmptyCatalog_DoesNotWarn()
    {
        Scenario scenario = Read(Example(Oak4));
        Callsign(scenario, "N80ZU").AircraftType = "ZZZ9";

        using (AircraftTypeCatalog.ScopedOverride([]))
        {
            Assert.DoesNotContain(RunAll(scenario), i => i.Message.StartsWith(UnknownTypePrefix, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void FleetRealism_TypeTheAirlineDoesNotOperate_IsInfo()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        (aircraft.AircraftId, aircraft.AircraftType) = ("SWA123", "A320");

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Message.Contains("YAAT fleet data", StringComparison.Ordinal));

        Assert.Equal((ScenarioEditIssueSeverity.Info, aircraft.Id, ScenarioEditFields.AircraftType), (issue.Severity, issue.AircraftId, issue.Field));
        Assert.Equal("SWA doesn't operate the A320 (YAAT fleet data).", issue.Message);
    }

    [Fact]
    public void FleetRealism_OperatedType_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        (aircraft.AircraftId, aircraft.AircraftType) = ("SWA123", "B738");

        Assert.DoesNotContain(RunAll(scenario), i => i.Message.Contains("YAAT fleet data", StringComparison.Ordinal));
    }

    [Fact]
    public void FleetRealism_GeneralAviationCallsign_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        (aircraft.AircraftId, aircraft.AircraftType) = ("N123AB", "A320");

        Assert.DoesNotContain(RunAll(scenario), i => i.Message.Contains("YAAT fleet data", StringComparison.Ordinal));
    }

    [Fact]
    public void FleetRealism_WakePrefixAndSuffix_FindTheBaseType()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N80ZU");
        (aircraft.AircraftId, aircraft.AircraftType) = ("SWA123", "H/B744/L");

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Message.Contains("YAAT fleet data", StringComparison.Ordinal));

        Assert.Equal("SWA doesn't operate the B744 (YAAT fleet data).", issue.Message);
    }

    private const string HoldNotePrefix = "While HFR ";

    [Fact]
    public void HoldForRelease_DelayedIfrLinedUpWithNoPreset_IsInfo()
    {
        Scenario scenario = Read(Example(Fat7));
        ScenarioAircraft aircraft = Callsign(scenario, "AAL1828");
        Assert.Equal(
            (StartingConditionKinds.OnRunway, "IFR", 971),
            (aircraft.StartingConditions.Type, aircraft.FlightPlan?.Rules, aircraft.SpawnDelay)
        );
        aircraft.PresetCommands = [];

        ScenarioEditIssue issue = Assert.Single(
            RunAll(scenario),
            i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal)
        );

        Assert.Equal((ScenarioEditIssueSeverity.Info, aircraft.Id, ScenarioEditFields.StartKind), (issue.Severity, issue.AircraftId, issue.Field));
        Assert.Equal("While HFR KFAT is armed, this departure does not spawn until released (REL).", issue.Message);
    }

    // The engine holds the spawn whatever the presets; a runway-entry preset fires after the release.
    [Theory]
    [InlineData("CTO")]
    [InlineData("CTOPP")]
    [InlineData("LUAW")]
    public void HoldForRelease_WithARunwayEntryPreset_IsStillInfo(string command)
    {
        Scenario scenario = Read(Example(Fat7));
        ScenarioAircraft aircraft = Callsign(scenario, "AAL1828");
        aircraft.PresetCommands = [new PresetCommand { Id = "01KTESTRUNWAYENTRY00000000", Command = command }];

        Assert.Single(RunAll(scenario), i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void HoldForRelease_NoSpawnDelay_IsSilent()
    {
        Scenario scenario = Read(Example(Fat7));
        ScenarioAircraft aircraft = Callsign(scenario, "SKW5336");
        Assert.Equal(
            (StartingConditionKinds.OnRunway, "IFR", 0),
            (aircraft.StartingConditions.Type, aircraft.FlightPlan?.Rules, aircraft.SpawnDelay)
        );
        aircraft.PresetCommands = [];

        Assert.DoesNotContain(RunAll(scenario), i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void HoldForRelease_BlankFlightPlanDeparture_IsSilent()
    {
        Scenario scenario = Read(Example(Fat7));
        ScenarioAircraft aircraft = Callsign(scenario, "AAL1828");
        aircraft.PresetCommands = [];
        aircraft.FlightPlan!.Departure = " ";

        Assert.DoesNotContain(RunAll(scenario), i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void HoldForRelease_VfrLinedUp_IsSilent()
    {
        Scenario scenario = Read(Example(Fat7));
        ScenarioAircraft aircraft = Callsign(scenario, "N5873");
        Assert.Equal((StartingConditionKinds.OnRunway, "VFR"), (aircraft.StartingConditions.Type, aircraft.FlightPlan?.Rules));
        aircraft.PresetCommands = [];

        Assert.DoesNotContain(RunAll(scenario), i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void HoldForRelease_ParkingStart_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        ScenarioAircraft aircraft = Callsign(scenario, "N172SP");
        Assert.Equal(StartingConditionKinds.Parking, aircraft.StartingConditions.Type);
        aircraft.FlightPlan ??= new ScenarioFlightPlan();
        aircraft.FlightPlan.Rules = "IFR";
        aircraft.PresetCommands = [];

        Assert.DoesNotContain(RunAll(scenario), i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(HoldNotePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void Arwy_AircraftAndNoArwyTrigger_IsInfo()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.InitializationTriggers = [new InitializationTrigger { Command = "SAY HELLO" }];

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Field == ScenarioEditFields.Triggers);

        Assert.Equal((ScenarioEditIssueSeverity.Info, null), (issue.Severity, issue.AircraftId));
        Assert.Equal(
            "No ARWY initialization trigger or active runways; YAAT will ask the mentor to choose active runways when this scenario loads. "
                + "Set them in Active runways.",
            issue.Message
        );
        Assert.Equal(ScenarioEditChecks.NoArwyTriggerText, issue.Message);
    }

    [Fact]
    public void Arwy_NoTriggerAndNoSidecarRunways_IsInfo()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.InitializationTriggers = [];
        ScenarioSidecarOnly lowestOnly = ScenarioSidecarOnly.Empty.WithLowestPosition(Yaat.Sim.Pilot.AtcPositionLevel.Tower);

        ScenarioEditIssue issue = Assert.Single(RunWith(scenario, lowestOnly), i => i.Field == ScenarioEditFields.Triggers);

        Assert.Equal(ScenarioEditChecks.NoArwyTriggerText, issue.Message);
    }

    [Fact]
    public void Arwy_SidecarRunwaysForTheAirport_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.InitializationTriggers = [];
        ScenarioSidecarOnly runways = ScenarioSidecarOnly.Empty.WithRunways("OAK", ["28R"]);

        Assert.DoesNotContain(RunWith(scenario, runways), i => i.Field == ScenarioEditFields.Triggers);
    }

    [Fact]
    public void Arwy_TriggerPresent_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.InitializationTriggers = [new InitializationTrigger { Command = "arwy OAK 28R" }];

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.Triggers);
    }

    [Fact]
    public void Arwy_XarwyIsNotAMatch()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.InitializationTriggers = [new InitializationTrigger { Command = "XARWY OAK 28R" }];

        Assert.Single(RunAll(scenario), i => i.Field == ScenarioEditFields.Triggers);
    }

    [Fact]
    public void Arwy_NoAircraft_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.Aircraft = [];
        scenario.InitializationTriggers = [];

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.Triggers);
    }

    // Oak4's student position is OAK_TWR (LC1) in the committed ZOA snapshot.
    [Fact]
    public void LowestPosition_AboveTheStudent_Warns()
    {
        ScenarioEditIssue issue = Assert.Single(LowestPositionFindings(Read(Example(Oak4)), Yaat.Sim.Pilot.AtcPositionLevel.Approach));

        Assert.Equal((ScenarioEditIssueSeverity.Warning, null), (issue.Severity, issue.AircraftId));
        Assert.Equal("Student lowest position APP is above the student position OAK_TWR (TWR); the room ignores it.", issue.Message);
    }

    [Theory]
    [InlineData(Yaat.Sim.Pilot.AtcPositionLevel.Tower)]
    [InlineData(Yaat.Sim.Pilot.AtcPositionLevel.Delivery)]
    public void LowestPosition_AtOrBelowTheStudent_IsSilent(Yaat.Sim.Pilot.AtcPositionLevel lowest) =>
        Assert.Empty(LowestPositionFindings(Read(Example(Oak4)), lowest));

    [Fact]
    public void LowestPosition_NoStudentPosition_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.StudentPositionId = null;

        Assert.Empty(LowestPositionFindings(scenario, Yaat.Sim.Pilot.AtcPositionLevel.Center));
    }

    [Fact]
    public void LowestPosition_StudentLevelUnknown_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.StudentPositionId = "01K8VZ0XW620A30RRB233RD3NR"; // OAK_RMP, a callsign of no position type

        Assert.Empty(LowestPositionFindings(scenario, Yaat.Sim.Pilot.AtcPositionLevel.Center));
    }

    [Fact]
    public void LowestPosition_NoSidecarOnlySettings_IsSilent()
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("the ZOA snapshot is missing");
        var inputs = new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, null, zoa, null, null);

        Assert.DoesNotContain(ScenarioEditChecks.Run(Read(Example(Oak4)), inputs), i => i.Field == ScenarioEditFields.StudentLowestPosition);
    }

    [Fact]
    public void MinimumRating_Unrecognised_Warns()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.MinimumRating = "Z9";

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Field == ScenarioEditFields.MinimumRating);

        Assert.Equal((ScenarioEditIssueSeverity.Warning, "YAAT doesn't recognise minimum rating \"Z9\"."), (issue.Severity, issue.Message));
    }

    [Fact]
    public void MinimumRating_S1_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.MinimumRating = "S1";

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.MinimumRating);
    }

    [Fact]
    public void MinimumRating_Blank_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.MinimumRating = " ";

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.MinimumRating);
    }

    [Fact]
    public void FacilityPrefix_Present_IsSilent()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.Name = "S1-OAK Dep 1";

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.Name);
    }

    [Fact]
    public void FacilityPrefix_Missing_IsInfo()
    {
        Scenario scenario = Read(Example(Oak4));
        scenario.Name = "OAK Arrival";

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Field == ScenarioEditFields.Name);

        Assert.Equal(ScenarioEditIssueSeverity.Info, issue.Severity);
        Assert.Equal(
            "Name doesn't start with an \"S1-OAK\"-style prefix, so Load Scenario's facility filter lists it under \"Unknown\".",
            issue.Message
        );
    }

    [Fact]
    public void VfrArrivalGenerator_InitialBeyondMax_Warns() =>
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, "Initial distance is beyond max distance.")],
            VfrFindings(new VfrArrivalGeneratorConfig { InitialDistance = 21, MaxDistance = 20 })
        );

    [Fact]
    public void VfrArrivalGenerator_AltitudeMinAboveMax_Warns() =>
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, "Min altitude is above max altitude.")],
            VfrFindings(new VfrArrivalGeneratorConfig { AltitudeMin = 4600, AltitudeMax = 4500 })
        );

    [Fact]
    public void VfrArrivalGenerator_EqualValues_AreSilent() =>
        Assert.Empty(
            VfrFindings(
                new VfrArrivalGeneratorConfig
                {
                    InitialDistance = 20,
                    MaxDistance = 20,
                    AltitudeMin = 4500,
                    AltitudeMax = 4500,
                }
            )
        );

    [Fact]
    public void VfrArrivalGenerator_UnresolvableDirectTo_Warns() =>
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, "Direct-to \"ZZQXJ\" does not resolve; generated arrivals skip it.")],
            VfrFindings(new VfrArrivalGeneratorConfig { DirectTo = "ZZQXJ" })
        );

    [Fact]
    public void VfrArrivalGenerator_MultiFixDirectToOfKnownFixes_IsSilent()
    {
        Assert.NotNull(NavigationDatabase.Instance.ResolveFixOrFrd("SUNOL"));
        Assert.NotNull(NavigationDatabase.Instance.ResolveFixOrFrd("OAK"));

        Assert.Empty(VfrFindings(new VfrArrivalGeneratorConfig { DirectTo = "SUNOL OAK" }));
    }

    [Fact]
    public void VfrArrivalGenerator_MultiFixDirectToWithOneBadToken_Warns() =>
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, "Direct-to \"SUNOL ZZQXJ\" does not resolve; generated arrivals skip it.")],
            VfrFindings(new VfrArrivalGeneratorConfig { DirectTo = "SUNOL ZZQXJ" })
        );

    [Fact]
    public void VfrArrivalGenerator_ResolvableDirectTo_IsSilent()
    {
        Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("SUNOL"));

        Assert.Empty(VfrFindings(new VfrArrivalGeneratorConfig { DirectTo = "SUNOL" }));
        Assert.Empty(VfrFindings(new VfrArrivalGeneratorConfig { DirectTo = "OAK090010" }));
    }

    [Fact]
    public void OverflightGenerator_EachRuleFires()
    {
        var generator = new OverflightGeneratorConfig
        {
            InitialDistance = 26,
            MaxDistance = 25,
            AltitudeMin = 7600,
            AltitudeMax = 7500,
            ExitDistance = 24,
        };

        Assert.Equal(
            [
                (ScenarioEditIssueSeverity.Warning, "Initial distance is beyond max distance."),
                (ScenarioEditIssueSeverity.Warning, "Min altitude is above max altitude."),
                (ScenarioEditIssueSeverity.Warning, "Exit distance is inside the spawn ring; a transit spawned beyond it is deleted at once."),
            ],
            OverflightFindings(generator)
        );
    }

    [Fact]
    public void OverflightGenerator_EqualValues_AreSilent() =>
        Assert.Empty(
            OverflightFindings(
                new OverflightGeneratorConfig
                {
                    InitialDistance = 25,
                    MaxDistance = 25,
                    AltitudeMin = 7500,
                    AltitudeMax = 7500,
                    ExitDistance = 26,
                }
            )
        );

    // The server's live check refuses an exit distance equal to the max distance too.
    [Fact]
    public void OverflightGenerator_ExitDistanceEqualToMax_Warns() =>
        Assert.Equal(
            [(ScenarioEditIssueSeverity.Warning, "Exit distance is inside the spawn ring; a transit spawned beyond it is deleted at once.")],
            OverflightFindings(new OverflightGeneratorConfig { MaxDistance = 25, ExitDistance = 25 })
        );

    [Fact]
    public void OverflightGenerator_NullExitDistance_IsSilent() =>
        Assert.Empty(OverflightFindings(new OverflightGeneratorConfig { ExitDistance = null }));

    [Fact]
    public void EmptyScenario_NoAircraftNoGenerators_Warns()
    {
        Scenario scenario = GeneratorScenario();

        ScenarioEditIssue issue = Assert.Single(RunAll(scenario), i => i.Field == ScenarioEditFields.Aircraft);

        Assert.Equal((ScenarioEditIssueSeverity.Warning, "Scenario has no aircraft and no generators."), (issue.Severity, issue.Message));
    }

    [Fact]
    public void EmptyScenario_OneGenerator_IsSilent()
    {
        Scenario scenario = GeneratorScenario();
        scenario.OverflightGenerators = [new OverflightGeneratorConfig()];

        Assert.DoesNotContain(RunAll(scenario), i => i.Field == ScenarioEditFields.Aircraft);
    }

    [Fact]
    public void InfoSeverity_SortsAfterWarning_AndBeforeNotChecked()
    {
        Assert.True(ScenarioEditIssueSeverity.Warning < ScenarioEditIssueSeverity.Info);
        Assert.True(ScenarioEditIssueSeverity.Info < ScenarioEditIssueSeverity.NotChecked);
    }

    [Fact]
    public void GroundMaps_Null_SkipsBothRules()
    {
        Scenario scenario = SfoParked("ZZ99");
        Assert.Contains(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.NoMap)), i => i.Field == ScenarioEditFields.PrimaryAirport);
        Assert.Contains(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.Ok)), i => i.Field == ScenarioEditFields.Parking);

        IReadOnlyList<ScenarioEditIssue> issues = ScenarioEditChecks.Run(scenario, MapInputs(Layouts, null));

        Assert.DoesNotContain(issues, i => i.Message.Contains("ground map", StringComparison.Ordinal));
    }

    [Fact]
    public void NoMapForThePrimaryAirport_WarnsOnPrimaryAirport()
    {
        Scenario scenario = SfoParked("D1");
        scenario.PrimaryAirportId = "KSFO";

        ScenarioEditIssue issue = Assert.Single(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.NoMap)));

        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Null(issue.AircraftId);
        Assert.Equal(ScenarioEditFields.PrimaryAirport, issue.Field);
        Assert.Equal("vNAS has no ground map for SFO. YAAT can't park or taxi aircraft there; only runway spawns work.", issue.Message);
    }

    [Fact]
    public void NoMapForAnotherAirport_WarnsOnTheScenario()
    {
        Scenario scenario = SfoParked("D1");

        ScenarioEditIssue issue = Assert.Single(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.Ok), Map("OAK", GroundMapOutcome.NoMap)));

        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Equal(ScenarioEditFields.Scenario, issue.Field);
        Assert.Equal("vNAS has no ground map for OAK. YAAT can't park or taxi aircraft there; only runway spawns work.", issue.Message);
    }

    [Fact]
    public void FetchFailedAndParseFailed_AreNotChecked()
    {
        Scenario scenario = SfoParked("D1");
        GroundMapCheckResult unreadable = new("OAK", GroundMapOutcome.ParseFailed, "JsonException: bad map", [], null);

        ScenarioEditIssue[] issues = GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.FetchFailed), unreadable);

        Assert.Equal(
            [
                (
                    ScenarioEditIssueSeverity.NotChecked,
                    ScenarioEditFields.PrimaryAirport,
                    "Not checked: the ground map for SFO could not be fetched."
                ),
                (
                    ScenarioEditIssueSeverity.NotChecked,
                    ScenarioEditFields.Scenario,
                    "Not checked: the ground map for OAK could not be read (JsonException: bad map)."
                ),
            ],
            issues.Select(i => (i.Severity, i.Field, i.Message))
        );
    }

    [Fact]
    public void ParkingSpotNotOnTheMap_Warns()
    {
        Scenario scenario = SfoParked("ZZ99");

        ScenarioEditIssue issue = Assert.Single(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.Ok)));

        Assert.Equal(ScenarioEditIssueSeverity.Warning, issue.Severity);
        Assert.Equal(scenario.Aircraft[0].Id, issue.AircraftId);
        Assert.Equal(ScenarioEditFields.Parking, issue.Field);
        Assert.Equal("Parking spot \"ZZ99\" isn't on the vNAS ground map for SFO; YAAT may not be able to place this aircraft.", issue.Message);
    }

    [Fact]
    public void ParkingSpotOnTheMap_DoesNotWarn()
    {
        Scenario scenario = SfoParked("D1");

        Assert.Empty(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.Ok)));
    }

    [Fact]
    public void ParkingCheck_SkippedWhenTheLayoutHasNoStands()
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(Layouts.GetLayout("TIK"));
        Assert.DoesNotContain(layout.Nodes.Values, n => n.Type == GroundNodeType.Parking);
        Scenario scenario = StandScenario(Parked("N101AB", "TIK", "ZZ99", null));
        scenario.PrimaryAirportId = "TIK";

        Assert.Empty(GroundMapFindings(scenario, Map("TIK", GroundMapOutcome.Ok)));
    }

    [Fact]
    public void ParkingCheck_SkippedWhenTheMapIsMissing()
    {
        Scenario scenario = SfoParked("ZZ99");

        ScenarioEditIssue issue = Assert.Single(GroundMapFindings(scenario, Map("SFO", GroundMapOutcome.NoMap)));

        Assert.Equal(ScenarioEditFields.PrimaryAirport, issue.Field);
    }

    private static IReadOnlyList<ScenarioEditIssue> RunWith(Scenario scenario, ScenarioSidecarOnly sidecarOnly) =>
        ScenarioEditChecks.Run(
            scenario,
            new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, null, null, null, sidecarOnly)
        );

    // The student lowest position findings of a run over the committed ZOA snapshot with the lowest position set.
    private static ScenarioEditIssue[] LowestPositionFindings(Scenario scenario, Yaat.Sim.Pilot.AtcPositionLevel lowest)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("the ZOA snapshot is missing");
        ScenarioSidecarOnly sidecarOnly = ScenarioSidecarOnly.Empty.WithLowestPosition(lowest);
        var inputs = new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, null, zoa, null, sidecarOnly);
        return [.. ScenarioEditChecks.Run(scenario, inputs).Where(i => i.Field == ScenarioEditFields.StudentLowestPosition)];
    }

    private static IReadOnlyList<ScenarioEditIssue> RunAll(Scenario scenario) =>
        ScenarioEditChecks.Run(scenario, new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, null, null, null, null));

    private static Scenario GeneratorScenario() =>
        new()
        {
            Id = "generators",
            Name = "S1-OAK Generators",
            PrimaryAirportId = "OAK",
        };

    private static (ScenarioEditIssueSeverity, string)[] VfrFindings(VfrArrivalGeneratorConfig generator)
    {
        Scenario scenario = GeneratorScenario();
        scenario.VfrArrivalGenerators = [generator];
        return [.. RunAll(scenario).Where(i => i.Field == ScenarioEditFields.VfrArrivalGenerator(0)).Select(i => (i.Severity, i.Message))];
    }

    private static (ScenarioEditIssueSeverity, string)[] OverflightFindings(OverflightGeneratorConfig generator)
    {
        Scenario scenario = GeneratorScenario();
        scenario.OverflightGenerators = [generator];
        return [.. RunAll(scenario).Where(i => i.Field == ScenarioEditFields.OverflightGenerator(0)).Select(i => (i.Severity, i.Message))];
    }

    private static Scenario StandScenario(params ScenarioAircraft[] aircraft) =>
        new()
        {
            Id = "shared-stand",
            Name = "Shared stand",
            Aircraft = [.. aircraft],
        };

    private static ScenarioAircraft Parked(string callsign, string airport, string stand, string? taxi) =>
        new()
        {
            Id = callsign,
            AircraftId = callsign,
            AircraftType = "C172",
            AirportId = airport,
            StartingConditions = new StartingConditions { Type = StartingConditionKinds.Parking, Parking = stand },
            PresetCommands = (taxi is null) ? [] : [new PresetCommand { Id = callsign + "-taxi", Command = taxi }],
        };

    private static List<ScenarioEditIssue> SharedStandWarnings(Scenario scenario) =>
        [
            .. ScenarioEditChecks
                .Run(scenario, new ScenarioEditInputs(() => true, null, null, null, null, null))
                .Where(i => i.Message.Contains("both name stand", StringComparison.Ordinal)),
        ];

    // One parked C172 at SFO, the primary airport, on the given stand of the committed SFO layout.
    private static Scenario SfoParked(string stand)
    {
        Scenario scenario = StandScenario(Parked("N101AB", "SFO", stand, null));
        scenario.PrimaryAirportId = "SFO";
        return scenario;
    }

    private static GroundMapCheckResult Map(string airport, GroundMapOutcome outcome) => new(airport, outcome, Error: null, [], Exception: null);

    private static ScenarioEditInputs MapInputs(TestAirportGroundData? layouts, GroundMapCheckResult[]? maps) =>
        new(
            () => NavigationDatabase.InstanceOrNull is not null,
            null,
            layouts,
            null,
            maps?.ToDictionary(m => m.Airport, StringComparer.OrdinalIgnoreCase),
            null
        );

    // The ground-map findings of a run over the committed layouts with the given map checks.
    private static ScenarioEditIssue[] GroundMapFindings(Scenario scenario, params GroundMapCheckResult[] maps) =>
        [.. ScenarioEditChecks.Run(scenario, MapInputs(Layouts, maps)).Where(i => i.Message.Contains("ground map", StringComparison.Ordinal))];

    private static string Example(string id) => Path.Combine(ExamplesDir, id + ".json");

    private static Scenario Read(string path) => ScenarioDocument.Read(File.ReadAllText(path)).Scenario;

    private static ScenarioAircraft Callsign(Scenario scenario, string callsign) =>
        scenario.Aircraft.Single(a => string.Equals(a.AircraftId, callsign, StringComparison.Ordinal));

    private static ScenarioEditInputs Inputs(Scenario scenario, TestAirportGroundData? layouts) =>
        new(() => NavigationDatabase.InstanceOrNull is not null, Catalog(scenario), layouts, null, null, null);

    // The committed ZOA and ZLA snapshots' positions, plus the scenario's own ATC rows.
    private static HashSet<string> Catalog(Scenario scenario)
    {
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("the ZOA snapshot is missing");
        ArtccConfigRoot zla = TestArtccConfig.LoadZla() ?? throw new InvalidOperationException("the ZLA snapshot is missing");
        var catalog = ArtccPositionCatalog.Build(zoa, [zla], []);
        var ids = new HashSet<string>(catalog.Positions.Select(p => p.PositionId), StringComparer.Ordinal);
        ids.UnionWith((scenario.Atc ?? []).Select(a => a.PositionId));
        return ids;
    }

    // The first aircraft of the kind in the example corpus, in a fresh read of its scenario.
    private static (Scenario Scenario, ScenarioAircraft Aircraft) FirstOfKind(string kind)
    {
        foreach (string path in Directory.EnumerateFiles(ExamplesDir, "*.json").Order(StringComparer.Ordinal))
        {
            Scenario scenario = Read(path);
            if (scenario.Aircraft.FirstOrDefault(a => a.StartingConditions.Type == kind) is { } aircraft)
            {
                return (scenario, aircraft);
            }
        }

        throw new InvalidOperationException($"no example scenario has a {kind} aircraft");
    }

    // A procedure ScenarioValidator reports as not found: a fix of the scenario's routes and paths with a version digit
    // that names no fix, SID or STAR.
    private static string MissingProcedureOn(Scenario scenario)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        IEnumerable<string> tokens = scenario.Aircraft.SelectMany(a =>
            $"{a.StartingConditions.NavigationPath} {a.FlightPlan?.Route}".Split(' ', StringSplitOptions.RemoveEmptyEntries)
        );
        foreach (string fix in tokens.Where(t => t.All(char.IsLetter)).Distinct(StringComparer.Ordinal))
        {
            string candidate = fix + "1";
            bool isProcedure = (navDb.ResolveSidId(candidate) is not null) || (navDb.ResolveStarId(candidate) is not null);
            if (!isProcedure && (navDb.GetFixPosition(candidate) is null) && (navDb.GetFixPosition(fix) is not null))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("no fix of the scenario makes a missing procedure");
    }

    private static void Clear(StartingConditions conditions, string member)
    {
        switch (member)
        {
            case "parking":
                conditions.Parking = null;
                break;
            case "runway":
                conditions.Runway = null;
                break;
            case "fix":
                conditions.Fix = null;
                break;
            case "coordinates":
                conditions.Coordinates = null;
                break;
            default:
                throw new InvalidOperationException($"no clear for {member}");
        }
    }

    private static string Describe(ScenarioEditIssue issue) =>
        $"{issue.Severity} {issue.Callsign ?? "(scenario)"} {issue.Field}{(issue.PresetId is null ? "" : " " + issue.PresetId)}: {issue.Message}";
}
