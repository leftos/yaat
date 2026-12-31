using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// Search and Replace over the two committed OAK training scenarios (18 and 30 aircraft). Each expected count is counted
/// straight from the two JSON files.
/// </summary>
public sealed class ScenarioSearchTests
{
    // 6 SWA callsigns in the first file, 7 in the second.
    private const int SwaCallsigns = 13;

    // SWA919 and SWA969 in each file.
    private const int SwaNineCallsigns = 4;

    // HAL47, FDX440, FDX3873, UPS947 in the first; ASA847, FDX440, FDX7384, FDX3873, UPS947 in the second.
    private const int HeavyTypes = 9;

    // B732/W, H/DC10/W, B722/W, all in the second file.
    private const int SlashWTypes = 3;

    // N28697, N3118F, N735EC, N101PA, CAP481 in the second file have no flight plan.
    private const int NoFlightPlan = 5;

    // 48 aircraft, of which 17 file a route holding OAK6.
    private const int AllAircraft = 48;
    private const int RouteWithoutOak6 = 31;

    // Every aircraft of the second file has transponder Standby or Off.
    private const int TransponderNotC = 30;

    // SWA2436, SWA969, SWA1391, SWA1905, SWA1118 in the second file.
    private const int SwaWithTransponderOff = 5;

    // N28697, N739UL, N3796G, N3118F, N735EC, N101PA in the second file.
    private const int NNumbers = 6;

    private const int FirstFileAircraft = 18;

    private const string PresetOne = "01HSEARCHPRESET00000000001";
    private const string PresetTwo = "01HSEARCHPRESET00000000002";
    private const string PresetThree = "01HSEARCHPRESET00000000003";

    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    public ScenarioSearchTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void Contains_MatchesMidStringCaseInsensitively()
    {
        ScenarioSearchResult result = FindIn(Both(), Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Contains, "wa"));

        Assert.Null(result.Error);
        Assert.Equal(SwaCallsigns, result.Hits.Count);
        Assert.All(result.Hits, h => Assert.StartsWith("SWA", h.Callsign, StringComparison.Ordinal));
    }

    [Fact]
    public void Equals_IsWholeValue()
    {
        ScenarioSearchSource[] both = Both();

        Assert.Equal(2, FindIn(both, Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, "swa919")).Hits.Count);
        Assert.Empty(FindIn(both, Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, "SWA9")).Hits);
        Assert.Equal(SwaNineCallsigns, FindIn(both, Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Contains, "SWA9")).Hits.Count);
    }

    [Fact]
    public void StartsWith_IsAnchoredAtStart()
    {
        ScenarioSearchSource[] both = Both();

        Assert.Equal(HeavyTypes, FindIn(both, Cond(ScenarioSearchField.AircraftType, ScenarioSearchOperator.StartsWith, "h/")).Hits.Count);
        Assert.Empty(FindIn(both, Cond(ScenarioSearchField.AircraftType, ScenarioSearchOperator.StartsWith, "/L")).Hits);
    }

    [Fact]
    public void EndsWith_IsAnchoredAtEnd()
    {
        ScenarioSearchSource[] both = Both();

        Assert.Equal(SlashWTypes, FindIn(both, Cond(ScenarioSearchField.AircraftType, ScenarioSearchOperator.EndsWith, "/w")).Hits.Count);
        Assert.Empty(FindIn(both, Cond(ScenarioSearchField.AircraftType, ScenarioSearchOperator.EndsWith, "H/")).Hits);
    }

    [Fact]
    public void NotContains_InvertsAndCountsEmptyAsMatching()
    {
        ScenarioSearchResult result = FindIn(Both(), Cond(ScenarioSearchField.FlightPlanRoute, ScenarioSearchOperator.NotContains, "oak6"));

        Assert.Equal(RouteWithoutOak6, result.Hits.Count);
        Assert.Contains(result.Hits, h => h.Callsign == "N28697");
    }

    [Fact]
    public void NotEquals_InvertsAndCountsEmptyAsMatching()
    {
        ScenarioSearchSource[] both = Both();

        both[0].Document.Scenario.Aircraft[0].AirportId = "KOAK";

        Assert.Equal(AllAircraft - 1, FindIn(both, Cond(ScenarioSearchField.Airport, ScenarioSearchOperator.NotEquals, "koak")).Hits.Count);
        Assert.Equal(TransponderNotC, FindIn(both, Cond(ScenarioSearchField.Transponder, ScenarioSearchOperator.NotEquals, "c")).Hits.Count);
    }

    [Fact]
    public void IsEmpty_TreatsWhitespaceAsEmpty()
    {
        ScenarioSearchSource[] both = Both();
        ScenarioSearchCondition empty = Cond(ScenarioSearchField.FlightPlanRoute, ScenarioSearchOperator.IsEmpty, "");
        Assert.Equal(NoFlightPlan, FindIn(both, empty).Hits.Count);

        both[0].Document.Scenario.Aircraft[0].FlightPlan!.Route = "   ";

        Assert.Equal(NoFlightPlan + 1, FindIn(both, empty).Hits.Count);
    }

    [Fact]
    public void IsNotEmpty_CountsEveryFiledRoute()
    {
        ScenarioSearchResult result = FindIn(Both(), Cond(ScenarioSearchField.FlightPlanRoute, ScenarioSearchOperator.IsNotEmpty, ""));

        Assert.Equal(AllAircraft - NoFlightPlan, result.Hits.Count);
    }

    [Fact]
    public void AndFilter_NeedsEveryCondition()
    {
        ScenarioSearchResult result = FindIn(
            Both(),
            ScenarioSearchJoin.All,
            Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.StartsWith, "SWA"),
            Cond(ScenarioSearchField.Transponder, ScenarioSearchOperator.Equals, "off")
        );

        Assert.Equal(SwaWithTransponderOff, result.Hits.Count);
    }

    [Fact]
    public void OrFilter_NeedsAnyCondition()
    {
        ScenarioSearchResult result = FindIn(
            Both(),
            ScenarioSearchJoin.Any,
            Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, "HAL47"),
            Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, "asa847")
        );

        Assert.Equal(["HAL47", "ASA847"], result.Hits.Select(h => h.Callsign));
    }

    [Fact]
    public void RegexEquals_MatchesWholeValue()
    {
        ScenarioSearchResult result = FindIn(Both(), RegexCond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, @"n\d+[A-Z]*"));

        Assert.Null(result.Error);
        Assert.Equal(NNumbers, result.Hits.Count);
    }

    [Fact]
    public void ScenarioCondition_SelectsWholeScenarios()
    {
        ScenarioSearchResult result = FindIn(Both(), Cond(ScenarioSearchField.ScenarioName, ScenarioSearchOperator.Contains, "clearances intro"));

        Assert.Equal(FirstFileAircraft, result.Hits.Count);
        Assert.All(result.Hits, h => Assert.Equal(TrainingFixtures.IdA, h.Copy.Id));
    }

    [Fact]
    public void BadRegex_ReportsErrorNamingCondition()
    {
        ScenarioSearchResult result = FindIn(
            Both(),
            ScenarioSearchJoin.All,
            Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.StartsWith, "SWA"),
            RegexCond(ScenarioSearchField.AircraftType, ScenarioSearchOperator.Contains, "([")
        );

        Assert.Empty(result.Hits);
        Assert.NotNull(result.Error);
        Assert.Contains($"Condition 2 ({ScenarioSearchFields.LabelOf(ScenarioSearchField.AircraftType)})", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void RegexTimeout_IsReported()
    {
        ScenarioSearchSource[] both = Both();
        both[0].Document.Scenario.Aircraft[0].FlightPlan!.Route = new string('x', 5000);

        ScenarioSearchResult result = FindIn(both, RegexCond(ScenarioSearchField.FlightPlanRoute, ScenarioSearchOperator.Contains, "(x+x+)+y"));

        Assert.Empty(result.Hits);
        Assert.NotNull(result.Error);
        Assert.Contains($"Condition 1 ({ScenarioSearchFields.LabelOf(ScenarioSearchField.FlightPlanRoute)})", result.Error, StringComparison.Ordinal);
        Assert.Contains("longer than", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Replace_ThenWrite_ChangesOnlyThatField()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);

        ScenarioReplacePlan plan = Plan(
            source,
            Callsign("HAL47"),
            Spec(ScenarioSearchField.FlightPlanRoute, ScenarioReplaceMode.Replace, "OAK6 OAK BEBOP")
        );

        Assert.Null(plan.Error);
        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(ScenarioChangeKind.Set, change.Kind);
        Assert.Equal("OAK6 OAK BEBOP R464 BAART R464 BITTA BOOKE BOOKE8", change.OldValue);
        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        JsonNode expected = JsonNode.Parse(TrainingFixtures.Read(TrainingFixtures.IdA))!;
        expected["aircraft"]![2]!["flightplan"]!["route"] = "OAK6 OAK BEBOP";
        AssertJsonEqual(expected, source.Document.Write());
    }

    [Fact]
    public void PartialReplace_TouchesOnlySelectedAircraft()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.FlightPlanRoute, "oak6", "OAK7");

        ScenarioReplacePlan plan = Plan(source, Callsign("HAL47"), spec);

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal("OAK7 OAK BEBOP R464 BAART R464 BITTA BOOKE BOOKE8", change.NewValue);
    }

    [Fact]
    public void RegexPartialReplace_ExpandsGroups()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        ScenarioReplaceSpec spec = RegexPartialSpec(ScenarioSearchField.FlightPlanRoute, @"(oak)6", "$1X");

        ScenarioReplacePlan plan = Plan(source, Callsign("HAL47"), spec);

        Assert.Equal("OAKX OAK BEBOP R464 BAART R464 BITTA BOOKE BOOKE8", Assert.Single(plan.Changes).NewValue);
    }

    [Fact]
    public void BadFindRegex_ReportsPlanError()
    {
        ScenarioReplaceSpec spec = RegexPartialSpec(ScenarioSearchField.FlightPlanRoute, "([", "X");

        ScenarioReplacePlan plan = Plan(Source(TrainingFixtures.IdA), Callsign("HAL47"), spec);

        Assert.Empty(plan.Changes);
        Assert.Contains("not a valid regular expression", plan.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void CallsignReplace_CarriesTheAircraftsStripPresets()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        ScenarioAircraft target = source.Document.Scenario.Aircraft.Single(a => a.AircraftId == "HAL47");
        target.PresetCommands =
        [
            new PresetCommand
            {
                Id = "P1",
                Command = "AN ARRIVAL_HAL47 10 X",
                TimeOffset = 0,
            },
        ];

        ScenarioReplacePlan plan = Plan(source, Callsign("HAL47"), Spec(ScenarioSearchField.Callsign, ScenarioReplaceMode.Replace, "QFA1"));

        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));

        Assert.Equal("QFA1", target.AircraftId);
        Assert.Equal("AN ARRIVAL_QFA1 10 X", target.PresetCommands[0].Command);
    }

    [Fact]
    public void PresetReplace_KeepsIdTimeOffsetAndExtensionData()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithPresets(TrainingFixtures.IdA));
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.PresetCommands, "CM 5", "CM 7");

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), spec);

        Assert.Equal([PresetOne, PresetThree], plan.Changes.Select(c => c.PresetId));
        Assert.Equal(2, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        JsonNode expected = JsonNode.Parse(WithPresets(TrainingFixtures.IdA))!;
        expected["aircraft"]![0]!["presetCommands"]![0]!["command"] = "CM 70";
        expected["aircraft"]![0]!["presetCommands"]![2]!["command"] = "CM 70";
        AssertJsonEqual(expected, source.Document.Write());
    }

    [Fact]
    public void PresetWholeReplace_ReplacesOnlyEqualCommands()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithPresets(TrainingFixtures.IdA));
        var spec = new ScenarioReplaceSpec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Replace, "DM 40", "dm 30", false, false);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), spec);

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(PresetTwo, change.PresetId);
        Assert.Equal("DM 40", change.NewValue);
    }

    [Fact]
    public void Add_AppendsPresetWithNewId()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);

        ScenarioReplacePlan plan = Plan(source, Callsign("HAL47"), Spec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Add, "SAY HELLO"));

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(ScenarioChangeKind.AddPreset, change.Kind);
        Assert.Equal(26, change.PresetId!.Length);
        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        JsonNode expected = JsonNode.Parse(TrainingFixtures.Read(TrainingFixtures.IdA))!;
        expected["aircraft"]![2]!["presetCommands"] = new JsonArray(
            new JsonObject
            {
                ["id"] = change.PresetId,
                ["command"] = "SAY HELLO",
                ["timeOffset"] = 0,
            }
        );
        AssertJsonEqual(expected, source.Document.Write());
    }

    [Fact]
    public void FlightPlanField_OnAircraftWithoutFlightPlan_IsSkippedRow()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdB);

        ScenarioReplacePlan plan = Plan(
            source,
            Callsign("N28697"),
            Spec(ScenarioSearchField.FlightPlanRoute, ScenarioReplaceMode.Replace, "OAK6 OAK")
        );

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(ScenarioChangeKind.Skipped, change.Kind);
        Assert.Equal(ScenarioSearchFields.NoFlightPlanText, change.SkipReason);
        Assert.Equal(0, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        AssertJsonEqual(JsonNode.Parse(TrainingFixtures.Read(TrainingFixtures.IdB))!, source.Document.Write());
    }

    [Fact]
    public void Plan_MutatesNothing()
    {
        ScenarioSearchSource[] both = Both();
        string[] before = [.. both.Select(s => s.Document.Write())];
        var filter = new ScenarioSearchFilter([Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.StartsWith, "SWA")], ScenarioSearchJoin.All);

        ScenarioReplacePlan replace = ScenarioSearch.Plan(
            both,
            filter,
            PartialSpec(ScenarioSearchField.FlightPlanRoute, "OAK6", "OAK7"),
            Now,
            new Random(1)
        );
        ScenarioReplacePlan add = ScenarioSearch.Plan(
            both,
            filter,
            Spec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Add, "SAY HELLO"),
            Now,
            new Random(1)
        );

        Assert.NotEmpty(replace.Changes);
        Assert.Equal(SwaCallsigns, add.Changes.Count);
        Assert.Equal(before, both.Select(s => s.Document.Write()));
    }

    [Fact]
    public void MirrorSource_CarriesItsKindToHitsAndChanges()
    {
        var mirror = new ScenarioSearchSource(
            new ScenarioCopyRef(ScenarioSourceKind.Mirror, TrainingFixtures.IdA),
            ScenarioDocument.Read(TrainingFixtures.Read(TrainingFixtures.IdA))
        );
        var expected = new ScenarioCopyRef(ScenarioSourceKind.Mirror, TrainingFixtures.IdA);

        ScenarioSearchResult found = ScenarioSearch.Find([mirror], Callsign("HAL47"));
        ScenarioReplacePlan plan = Plan(
            mirror,
            Callsign("HAL47"),
            Spec(ScenarioSearchField.FlightPlanRoute, ScenarioReplaceMode.Replace, "OAK6 OAK")
        );

        Assert.Equal(expected, Assert.Single(found.Hits).Copy);
        Assert.Equal(expected, Assert.Single(plan.Changes).Copy);
    }

    [Fact]
    public void RouteCheck_UnknownProcedure_ReportsNewNotFoundForThatAircraftOnly()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithNavPaths(TrainingFixtures.IdA));
        var filter = new ScenarioSearchFilter([Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.StartsWith, "SWA")], ScenarioSearchJoin.All);
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.NavigationPath, "OAK6", "SYRAH9");
        ScenarioReplacePlan plan = ScenarioSearch.Plan([source], filter, spec, Now, new Random(1));

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes([source], plan.Changes, NavigationDatabase.InstanceOrNull);

        Assert.Single(plan.Changes);
        Assert.Null(check.Refusal);
        ScenarioRouteIssue issue = Assert.Single(check.Issues);
        Assert.Equal(source.Document.Scenario.Aircraft[0].Id, issue.AircraftId);
        Assert.Equal(ScenarioEditIssueSeverity.Error, issue.Issue.Severity);
        Assert.Contains("SYRAH9", issue.Issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RouteCheck_ReplacementKeepingRouteValid_ReportsNone()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithNavPaths(TrainingFixtures.IdA));
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.NavigationPath, "SYRAH", "BEBOP");
        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), spec);

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes([source], plan.Changes, NavigationDatabase.InstanceOrNull);

        Assert.Equal("OAK6 OAK BEBOP", Assert.Single(plan.Changes).NewValue);
        Assert.Null(check.Refusal);
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void RouteCheck_ExistingIssuesUnchanged_ReportsNone()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithNavPaths(TrainingFixtures.IdA));
        Scenario scenario = source.Document.Scenario;
        Assert.Contains(
            ScenarioEditChecks.ValidatorFindings(scenario, scenario.Aircraft[3]),
            i => i.Message.Contains("SYRAH9", StringComparison.Ordinal)
        );
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.NavigationPath, "OAK", "BEBOP");
        ScenarioReplacePlan plan = Plan(source, Callsign("SWA969"), spec);

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes([source], plan.Changes, NavigationDatabase.InstanceOrNull);

        Assert.Equal("SYRAH9 BEBOP", Assert.Single(plan.Changes).NewValue);
        Assert.Null(check.Refusal);
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void RouteCheck_WithoutNavigation_Refuses()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithNavPaths(TrainingFixtures.IdA));
        ScenarioReplaceSpec spec = PartialSpec(ScenarioSearchField.NavigationPath, "OAK6", "SYRAH9");
        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), spec);

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes([source], plan.Changes, null);

        Assert.Equal(ScenarioSearch.NavigationNotLoadedText, check.Refusal);
        Assert.Empty(check.Issues);
    }

    [Fact]
    public void Apply_OverMirrorAndCopySharingIds_AppliesOnlyTheCopysRows()
    {
        ScenarioSearchSource mirror = Mirror(TrainingFixtures.IdA);
        ScenarioSearchSource copy = Source(TrainingFixtures.IdA);
        ScenarioReplaceSpec spec = Spec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Add, "SAY HELLO");

        ScenarioReplacePlan plan = ScenarioSearch.Plan([mirror, copy], Callsign("HAL47"), spec, Now, new Random(1));
        int applied = ScenarioSearch.Apply(copy.Document.Scenario, copy.Copy, plan.Changes);

        Assert.Equal(2, plan.Changes.Count);
        Assert.Equal(1, applied);
        Assert.Single(copy.Document.Scenario.Aircraft[2].PresetCommands);
        Assert.Empty(mirror.Document.Scenario.Aircraft[2].PresetCommands);
    }

    [Fact]
    public void PresetWholeRegex_MatchesAnyAlternationWhole()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithPresets(TrainingFixtures.IdA));
        var spec = new ScenarioReplaceSpec(ScenarioSearchField.PresetCommands, ScenarioReplaceMode.Replace, "CM 90", "CM 5|CM 50", false, true);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), spec);

        Assert.Equal([PresetOne, PresetThree], plan.Changes.Select(c => c.PresetId));
    }

    [Fact]
    public void StartKind_ParkingToOnRunway_SwitchesThroughKinds()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), Spec(ScenarioSearchField.StartKind, ScenarioReplaceMode.Replace, "OnRunway"));

        Assert.Equal(ScenarioChangeKind.Set, Assert.Single(plan.Changes).Kind);
        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        JsonNode expected = JsonNode.Parse(TrainingFixtures.Read(TrainingFixtures.IdA))!;
        expected["aircraft"]![0]!["startingConditions"] = new JsonObject { ["type"] = StartingConditionKinds.OnRunway };
        AssertJsonEqual(expected, source.Document.Write());
    }

    [Fact]
    public void StartKind_UnknownKind_IsSkippedRow()
    {
        ScenarioReplacePlan plan = Plan(
            Source(TrainingFixtures.IdA),
            Callsign("SWA5456"),
            Spec(ScenarioSearchField.StartKind, ScenarioReplaceMode.Replace, "Hovering")
        );

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(ScenarioChangeKind.Skipped, change.Kind);
        Assert.Contains("\"Hovering\"", change.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void NavigationPath_OnParkingStart_IsSkippedRow()
    {
        ScenarioReplacePlan plan = Plan(
            Source(TrainingFixtures.IdA),
            Callsign("SWA5456"),
            Spec(ScenarioSearchField.NavigationPath, ScenarioReplaceMode.Replace, "OAK6 OAK")
        );

        ScenarioChange change = Assert.Single(plan.Changes);
        Assert.Equal(ScenarioChangeKind.Skipped, change.Kind);
        Assert.Contains("Parking", change.SkipReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ScenarioSearchField.Callsign, "SWA5457", "SWA5457")]
    [InlineData(ScenarioSearchField.AircraftType, "B739/L", "B739/L")]
    [InlineData(ScenarioSearchField.Transponder, "Standby", "Standby")]
    [InlineData(ScenarioSearchField.Difficulty, "Hard", "Hard")]
    [InlineData(ScenarioSearchField.Airport, "KOAK", "KOAK")]
    [InlineData(ScenarioSearchField.StartKind, StartingConditionKinds.FixOrFrd, StartingConditionKinds.FixOrFrd)]
    [InlineData(ScenarioSearchField.StartDetail, "30", "30")]
    [InlineData(ScenarioSearchField.SpawnTime, "130", "1:30")]
    [InlineData(ScenarioSearchField.AutoTrackPosition, "1C", "1C")]
    [InlineData(ScenarioSearchField.AutoTrackScratchPad, "OAK", "OAK")]
    [InlineData(ScenarioSearchField.FlightPlanDeparture, "KSFO", "KSFO")]
    [InlineData(ScenarioSearchField.FlightPlanDestination, "KSEA", "KSEA")]
    [InlineData(ScenarioSearchField.FlightPlanAircraftType, "B739/L", "B739/L")]
    [InlineData(ScenarioSearchField.FlightPlanRoute, "OAK6 OAK", "OAK6 OAK")]
    [InlineData(ScenarioSearchField.FlightPlanRules, "VFR", "VFR")]
    public void GetSet_RoundTrips(ScenarioSearchField field, string value, string expected)
    {
        Scenario scenario = Source(TrainingFixtures.IdA).Document.Scenario;
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        aircraft.AutoTrackConditions = new AutoTrackConditions();

        Assert.Null(ScenarioSearchFields.SkipReason(aircraft, field, value));
        ScenarioSearchFields.Set(aircraft, field, value);

        Assert.Equal(expected, ScenarioSearchFields.Get(scenario, aircraft, field));
    }

    [Fact]
    public void GetSet_NavigationPathOnFixStart_RoundTrips()
    {
        Scenario scenario = Source(TrainingFixtures.IdA).Document.Scenario;
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        aircraft.StartingConditions = new StartingConditions { Type = StartingConditionKinds.FixOrFrd, Fix = "OAK" };

        Assert.Null(ScenarioSearchFields.SkipReason(aircraft, ScenarioSearchField.NavigationPath, "OAK6 OAK"));
        ScenarioSearchFields.Set(aircraft, ScenarioSearchField.NavigationPath, "OAK6 OAK");

        Assert.Equal("OAK6 OAK", ScenarioSearchFields.Get(scenario, aircraft, ScenarioSearchField.NavigationPath));
    }

    [Fact]
    public void EmptyValue_OnNullableFlightPlanRules_WritesNull()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), Spec(ScenarioSearchField.FlightPlanRules, ScenarioReplaceMode.Replace, ""));

        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        Assert.Null(source.Document.Scenario.Aircraft[0].FlightPlan!.Rules);
    }

    [Fact]
    public void EmptyValue_OnNullableMember_WritesNull()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), Spec(ScenarioSearchField.Difficulty, ScenarioReplaceMode.Replace, ""));

        Assert.Equal(1, ScenarioSearch.Apply(source.Document.Scenario, source.Copy, plan.Changes));
        Assert.Null(source.Document.Scenario.Aircraft[0].Difficulty);
    }

    [Fact]
    public void SpawnTime_SameParsedValue_GivesNoRow()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        source.Document.Scenario.Aircraft[0].SpawnDelay = 90;

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), Spec(ScenarioSearchField.SpawnTime, ScenarioReplaceMode.Replace, "130"));

        Assert.Null(plan.Error);
        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void AutoTrackField_WithoutConditions_IsSkippedRow()
    {
        ScenarioReplacePlan plan = Plan(
            Source(TrainingFixtures.IdA),
            Callsign("HAL47"),
            Spec(ScenarioSearchField.AutoTrackPosition, ScenarioReplaceMode.Replace, "1C")
        );

        Assert.Equal(ScenarioSearchFields.NoAutoTrackText, Assert.Single(plan.Changes).SkipReason);
    }

    [Fact]
    public void StartDetail_OnCoordinatesStart_IsSkippedRow()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        source.Document.Scenario.Aircraft[0].StartingConditions = new StartingConditions { Type = StartingConditionKinds.Coordinates };

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), Spec(ScenarioSearchField.StartDetail, ScenarioReplaceMode.Replace, "30"));

        Assert.Contains("Coordinates", Assert.Single(plan.Changes).SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void SpawnTime_NotATime_IsSkippedRow()
    {
        ScenarioReplacePlan plan = Plan(
            Source(TrainingFixtures.IdA),
            Callsign("SWA5456"),
            Spec(ScenarioSearchField.SpawnTime, ScenarioReplaceMode.Replace, "abc")
        );

        Assert.Contains("\"abc\"", Assert.Single(plan.Changes).SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_RegexTimeout_ReportsPlanError()
    {
        ScenarioSearchSource source = Source(TrainingFixtures.IdA);
        source.Document.Scenario.Aircraft[0].FlightPlan!.Route = new string('x', 5000);

        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), RegexPartialSpec(ScenarioSearchField.FlightPlanRoute, "(x+x+)+y", "z"));

        Assert.Empty(plan.Changes);
        Assert.Contains("took longer than", plan.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_BadFilterRegex_ReportsPlanError()
    {
        var filter = new ScenarioSearchFilter(
            [RegexCond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Contains, "([")],
            ScenarioSearchJoin.All
        );

        ScenarioReplacePlan plan = Plan(
            Source(TrainingFixtures.IdA),
            filter,
            Spec(ScenarioSearchField.Difficulty, ScenarioReplaceMode.Replace, "Hard")
        );

        Assert.Empty(plan.Changes);
        Assert.Contains("Condition 1 (Callsign)", plan.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_WhenAircraftOrPresetGone_SkipsThatChange()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithPresets(TrainingFixtures.IdA));
        ScenarioReplacePlan presets = Plan(source, Callsign("SWA5456"), PartialSpec(ScenarioSearchField.PresetCommands, "CM 5", "CM 7"));
        ScenarioReplacePlan route = Plan(
            source,
            Callsign("HAL47"),
            Spec(ScenarioSearchField.FlightPlanRoute, ScenarioReplaceMode.Replace, "OAK6 OAK")
        );
        Scenario scenario = source.Document.Scenario;
        scenario.Aircraft[0].PresetCommands.RemoveAll(p => p.Id == PresetOne);
        scenario.Aircraft.RemoveAt(2);

        int applied = ScenarioSearch.Apply(scenario, source.Copy, [.. presets.Changes, .. route.Changes]);

        Assert.Equal(1, applied);
        Assert.Equal("CM 70", scenario.Aircraft[0].PresetCommands.Single(p => p.Id == PresetThree).Command);
    }

    [Fact]
    public void CheckRoutes_LeavesSourcesUnchanged()
    {
        ScenarioSearchSource source = WorkingCopy(TrainingFixtures.IdA, WithNavPaths(TrainingFixtures.IdA));
        ScenarioReplacePlan plan = Plan(source, Callsign("SWA5456"), PartialSpec(ScenarioSearchField.NavigationPath, "OAK6", "SYRAH9"));
        string before = source.Document.Write();

        ScenarioRouteCheck check = ScenarioSearch.CheckRoutes([source], plan.Changes, NavigationDatabase.InstanceOrNull);

        Assert.Single(check.Issues);
        Assert.Equal(before, source.Document.Write());
    }

    private static ScenarioSearchFilter Callsign(string callsign) =>
        new([Cond(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, callsign)], ScenarioSearchJoin.All);

    private static ScenarioReplacePlan Plan(ScenarioSearchSource source, ScenarioSearchFilter filter, ScenarioReplaceSpec spec) =>
        ScenarioSearch.Plan([source], filter, spec, Now, new Random(1));

    // The first fixture with three preset commands on its first aircraft (SWA5456); the first carries an unmodelled member.
    private static string WithPresets(string id)
    {
        JsonObject scenario = JsonNode.Parse(TrainingFixtures.Read(id))!.AsObject();
        scenario["aircraft"]![0]!["presetCommands"] = JsonNode.Parse(
            $$"""
            [
              { "id": "{{PresetOne}}", "command": "CM 50", "timeOffset": 30, "authorNote": "kept" },
              { "id": "{{PresetTwo}}", "command": "DM 30", "timeOffset": 0 },
              { "id": "{{PresetThree}}", "command": "cm 50", "timeOffset": 60 }
            ]
            """
        );
        return scenario.ToJsonString();
    }

    private static void AssertJsonEqual(JsonNode expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(actual)), actual);

    private static ScenarioSearchSource Source(string id) => WorkingCopy(id, TrainingFixtures.Read(id));

    private static ScenarioSearchSource WorkingCopy(string id, string json) =>
        new(new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, id), ScenarioDocument.Read(json));

    // The first fixture with SWA5456, SWA919 and SWA969 starting at the OAK fix on the navigation paths OAK6 OAK SYRAH,
    // CNDEL5 KAYEX and SYRAH9 OAK (a Parking start has no navigation path).
    private static string WithNavPaths(string id)
    {
        JsonObject scenario = JsonNode.Parse(TrainingFixtures.Read(id))!.AsObject();
        SetFixStart(scenario, 0, "OAK6 OAK SYRAH");
        SetFixStart(scenario, 1, "CNDEL5 KAYEX");
        SetFixStart(scenario, 3, "SYRAH9 OAK");
        return scenario.ToJsonString();
    }

    private static void SetFixStart(JsonObject scenario, int index, string navigationPath) =>
        scenario["aircraft"]![index]!["startingConditions"] = new JsonObject
        {
            ["type"] = StartingConditionKinds.FixOrFrd,
            ["fix"] = "OAK",
            ["navigationPath"] = navigationPath,
        };

    private static ScenarioSearchSource[] Both() => [Source(TrainingFixtures.IdA), Source(TrainingFixtures.IdB)];

    private static ScenarioSearchCondition Cond(ScenarioSearchField field, ScenarioSearchOperator op, string value) => new(field, op, value, false);

    private static ScenarioSearchCondition RegexCond(ScenarioSearchField field, ScenarioSearchOperator op, string value) =>
        new(field, op, value, true);

    private static ScenarioReplaceSpec Spec(ScenarioSearchField field, ScenarioReplaceMode mode, string value) =>
        new(field, mode, value, "", false, false);

    private static ScenarioReplaceSpec PartialSpec(ScenarioSearchField field, string find, string value) =>
        new(field, ScenarioReplaceMode.Replace, value, find, true, false);

    private static ScenarioReplaceSpec RegexPartialSpec(ScenarioSearchField field, string find, string value) =>
        new(field, ScenarioReplaceMode.Replace, value, find, true, true);

    private static ScenarioSearchSource Mirror(string id) =>
        new(new ScenarioCopyRef(ScenarioSourceKind.Mirror, id), ScenarioDocument.Read(TrainingFixtures.Read(id)));

    private static ScenarioSearchResult FindIn(ScenarioSearchSource[] sources, ScenarioSearchCondition condition) =>
        ScenarioSearch.Find(sources, new ScenarioSearchFilter([condition], ScenarioSearchJoin.All));

    private static ScenarioSearchResult FindIn(
        ScenarioSearchSource[] sources,
        ScenarioSearchJoin join,
        params ScenarioSearchCondition[] conditions
    ) => ScenarioSearch.Find(sources, new ScenarioSearchFilter(conditions, join));
}
