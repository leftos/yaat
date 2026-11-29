using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// ProcedureFixup over the committed OAK scenario and the committed NavData/CIFP: which SID and STAR names it finds out of
/// date at the filed airport, how it classes each, and how it rewrites the accepted ones. A case the scenario lacks changes
/// only the field it needs on a real aircraft.
/// </summary>
public sealed class ProcedureFixupTests
{
    private static readonly string ScenarioPath = Path.Combine(AppContext.BaseDirectory, "TestData", "issue153-s2-oak-5-2-scenario.json");

    public ProcedureFixupTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("EJA921", "CNDEL5", "CNDEL6", ProcedureFixupKind.Sid)]
    [InlineData("FDX5813", "OAK6", "OAK7", ProcedureFixupKind.Sid)]
    [InlineData("EJA921", "SIZLR3", "SIZLR4", ProcedureFixupKind.Star)]
    [InlineData("SWA897", "ZIGGY7", "ZIGGY8", ProcedureFixupKind.Star)]
    [InlineData("CYO448", "WESAT2", "WESAT3", ProcedureFixupKind.Star)]
    [InlineData("SWA970", "YUTES1", "YUTES3", ProcedureFixupKind.Star)]
    [InlineData("FDX5813", "WITTI4", "WITTI5", ProcedureFixupKind.Star)]
    public void Analyze_RealRoute_GivesAutoRenameOnly(string callsign, string old, string expected, ProcedureFixupKind kind)
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, callsign);

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == old));

        Assert.Equal(expected, row.New);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal(ProcedureFixupClass.RenameOnly, row.Class);
        Assert.Equal(kind, row.Kind);
        Assert.Equal(ProcedureFixupField.Route, row.Field);
        Assert.Equal(callsign, row.Callsign);
    }

    [Fact]
    public void Analyze_RealScenario_GivesNoSubstitutionRow()
    {
        ProcedureFixupPlan plan = Analyze(Load());

        Assert.DoesNotContain(plan.Rows, r => r.IsSubstitution || (r.Action == ProcedureFixupAction.Suggest));
    }

    [Theory]
    [InlineData("SWA2237", "COKTL4")]
    [InlineData("SWA1662", "ROKKR3")]
    [InlineData("FDX614", "BRBBQ3")]
    [InlineData("SWA1822", "COMIX2")]
    [InlineData("SWA1321", "RUKKI1")]
    [InlineData("SWA1822", "COAST9")]
    public void Analyze_CurrentName_GivesNoRow(string callsign, string name)
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, callsign);

        Assert.DoesNotContain(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == name));
    }

    [Fact]
    public void Analyze_DestinationWithNoStarsInTheData_GivesNoRow()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "FDX5813");
        aircraft.FlightPlan!.Destination = "LSZH";

        Assert.DoesNotContain(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "WITTI4"));
    }

    [Fact]
    public void Analyze_Nimi5AtOakland_GivesNoAutoRow()
    {
        Scenario scenario = Load();
        string[] ids = [Callsign(scenario, "PCM8702").Id, Callsign(scenario, "N734BN").Id];

        ProcedureFixupRow[] nimi = [.. Analyze(scenario).Rows.Where(r => ids.Contains(r.AircraftId) && (r.Old == "NIMI5"))];

        Assert.Empty(nimi);
    }

    [Fact]
    public void Analyze_ArlinFiledToPhoenix_GetsTheStarNotTheSid()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Destination = "KPHX";
        aircraft.FlightPlan.Route = "CNDEL5 KAYEX LOSHN BLH ARLIN3";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "ARLIN3"));

        Assert.Equal("ARLIN4", row.New);
        Assert.Equal(ProcedureFixupKind.Star, row.Kind);
        Assert.Equal("KPHX", row.Airport);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
    }

    [Fact]
    public void Analyze_SidNotPublishedAtDeparture_IsRefused()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Departure = "KSFO";
        aircraft.FlightPlan.Route = "CNDEL6 NTELL Q174 FLCHR COKTL4";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "CNDEL6"));

        Assert.Equal(ProcedureFixupAction.Refuse, row.Action);
        Assert.Null(row.New);
        Assert.False(row.IsRewrite);
        Assert.Equal("SID CNDEL6 not published at KSFO", row.Reason);
    }

    [Fact]
    public void Analyze_RetiredBaseName_ListsCandidatesWithNoRewrite()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Route = "SYRAH1 KAYEX LOSHN EHF ZIGGY8";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "SYRAH1"));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Null(row.New);
        Assert.Equal(ProcedureFixupKind.Sid, row.Kind);
        Assert.Equal(["CNDEL6", "KATFH4"], row.Candidates);
    }

    [Fact]
    public void Analyze_NoNavigationData_ReturnsTheRefusal()
    {
        ProcedureFixupPlan plan = ProcedureFixup.Analyze(Load(), null);

        Assert.True(plan.IsRefused);
        Assert.Equal(ProcedureFixup.NoNavigationData, plan.Refusal);
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void Apply_AutoRows_RewriteEveryOccurrence_AndReanalyzeHasNoAutoRow()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.FlightPlan!.Route = "CNDEL5 KAYEX LOSHN CLASN SIZLR3 CNDEL5";
        aircraft.StartingConditions.NavigationPath = "CNDEL5 CNDEL KAYEX";

        IReadOnlyList<ProcedureFixupChange> changes = ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        Assert.Equal("CNDEL6 KAYEX LOSHN CLASN SIZLR4 CNDEL6", aircraft.FlightPlan.Route);
        Assert.Equal("CNDEL6 CNDEL KAYEX", aircraft.StartingConditions.NavigationPath);
        Assert.Contains(changes, c => (c.AircraftId == aircraft.Id) && (c.Field == ProcedureFixupField.NavigationPath));
        Assert.DoesNotContain(Analyze(scenario).Rows, r => r.Action == ProcedureFixupAction.Auto);
    }

    [Fact]
    public void Apply_ZiggyNavPathRunwaySuffix_KeepsTheBothRunwayTransition()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.StartingConditions.NavigationPath = "EHF ZIGGY7.26R";

        ProcedureFixupRow[] rows = [.. NavPathRows(Analyze(scenario), aircraft)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow row = Assert.Single(rows);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal(ProcedureFixupClass.RenameOnly, row.Class);
        Assert.Equal("EHF ZIGGY8.26R", aircraft.StartingConditions.NavigationPath);
    }

    [Fact]
    public void Analyze_SizlrNavPathRunwaySuffix_ListsEndsInVectors_AndKeepsTheSuffix()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.StartingConditions.NavigationPath = "CLASN SIZLR3.28";

        ProcedureFixupRow[] rows = [.. NavPathRows(Analyze(scenario), aircraft)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow list = Assert.Single(rows, r => r.Action == ProcedureFixupAction.List);
        Assert.Equal("SIZLR4 has no runway transitions (ends in vectors); .28 kept as written", list.Reason);
        Assert.Equal("SIZLR3.28", list.Old);
        Assert.Contains(rows, r => (r.Action == ProcedureFixupAction.Auto) && (r.New == "SIZLR4"));
        Assert.Equal("CLASN SIZLR4.28", aircraft.StartingConditions.NavigationPath);
    }

    [Fact]
    public void Analyze_CndelNavPathRunwayTheNewSidLacks_ListsItsRunwayTransitions()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.StartingConditions.NavigationPath = "CNDEL5.33 NTELL";

        ProcedureFixupRow[] rows = [.. NavPathRows(Analyze(scenario), aircraft)];

        ProcedureFixupRow list = Assert.Single(rows, r => r.Action == ProcedureFixupAction.List);
        Assert.Equal(["RW28B", "RW30"], list.Candidates);
        ProcedureFixupRow rename = Assert.Single(rows, r => r.Action == ProcedureFixupAction.Auto);
        Assert.Equal("CNDEL6", rename.New);
        Assert.Equal(ProcedureFixupClass.RenameWithChange, rename.Class);
    }

    [Fact]
    public void Apply_Oak6_LeavesTheOakAndOrrcaTokens()
    {
        Scenario scenario = Load();

        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        Assert.Equal("OAK7 OAK SYRAH Q128 JSICA MLF DVC LBL RZC BRBBQ3", Callsign(scenario, "FDX614").FlightPlan!.Route);
        Assert.StartsWith("OAK7 ORRCA MEEAD ", Callsign(scenario, "N176QS").FlightPlan!.Route, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_EmptySelection_ChangesNothing()
    {
        Scenario scenario = Load();
        string before = Texts(scenario);

        IReadOnlyList<ProcedureFixupChange> changes = ProcedureFixup.Apply(scenario, []);

        Assert.Empty(changes);
        Assert.Equal(before, Texts(scenario));
    }

    [Fact]
    public void Apply_JarrPreset_RenamesTheStarAndKeepsTheEntryFix()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.PresetCommands = [new PresetCommand { Id = "p1", Command = "JARR SIZLR3 CLASN" }];

        ProcedureFixupRow[] rows = [.. FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Preset)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow row = Assert.Single(rows);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal("SIZLR4", row.New);
        Assert.Equal("JARR SIZLR4 CLASN", aircraft.PresetCommands[0].Command);
    }

    [Fact]
    public void Analyze_JarrEntryFixOffTheNewStar_KeepsTheFixAndLists()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.PresetCommands = [new PresetCommand { Id = "p1", Command = "JARR SIZLR3 LOSHN" }];

        ProcedureFixupRow[] rows = [.. FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Preset)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow list = Assert.Single(rows, r => r.Action == ProcedureFixupAction.List);
        Assert.Equal("LOSHN", list.Old);
        Assert.Null(list.New);
        Assert.Equal("JARR SIZLR4 LOSHN", aircraft.PresetCommands[0].Command);
    }

    [Fact]
    public void Analyze_ViaPresets_AreUntouched()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.PresetCommands = [new PresetCommand { Id = "p1", Command = "DVIA" }, new PresetCommand { Id = "p2", Command = "CVIA" }];

        Assert.Empty(FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Preset));
    }

    [Fact]
    public void Apply_ArrivalOnStarSpawn_RenamesWhenTheFixIsOnTheNewStar()
    {
        Scenario scenario = Load();
        scenario.PrimaryAirportId = "KUDD";
        scenario.InitializationTriggers.Add(new InitializationTrigger { Id = "t1", Command = "ADD IFR L J CLASN.SIZLR3" });
        int item = scenario.InitializationTriggers.Count - 1;

        ProcedureFixupRow[] rows = [.. Analyze(scenario).Rows.Where(r => r.Field == ProcedureFixupField.Trigger)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow row = Assert.Single(rows);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal(item, row.ItemIndex);
        Assert.Equal("ADD IFR L J CLASN.SIZLR4", scenario.InitializationTriggers[item].Command);
    }

    [Fact]
    public void Analyze_ArrivalOnStarSpawn_FixOffTheNewStar_NeedsRespawn()
    {
        Scenario scenario = Load();
        scenario.PrimaryAirportId = "KUDD";
        scenario.InitializationTriggers.Add(new InitializationTrigger { Id = "t1", Command = "ADD IFR L J LOSHN.SIZLR3" });

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => r.Field == ProcedureFixupField.Trigger);

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Equal("needs re-spawn: LOSHN is not on SIZLR4", row.Reason);
    }

    [Theory]
    [InlineData("PCM8702", "NIMI6")]
    [InlineData("N734BN", "NIMI7")]
    public void Analyze_VersionOnlyInTheArtccFragment_ListsItWithNoRewrite(string callsign, string token)
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, callsign);
        aircraft.FlightPlan!.Route = aircraft.FlightPlan.Route.Replace("NIMI5", token, StringComparison.Ordinal);

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == token));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Null(row.New);
        Assert.Equal(["NIMI5"], row.Candidates);
        Assert.Equal($"SID {token}: NIMI5 at KOAK comes only from an ARTCC fragment; choose by hand", row.Reason);
    }

    [Fact]
    public void Analyze_NonRadarVectorSidWithoutTransitions_ListsTheNextFixOffIt()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Departure = "PAFA";
        aircraft.FlightPlan.Route = "GLEEN7 ENN";

        ProcedureFixupRow[] rows = [.. FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Route)];

        ProcedureFixupRow rename = Assert.Single(rows, r => r.Old == "GLEEN7");
        Assert.Equal("GLEEN8", rename.New);
        Assert.Equal(ProcedureFixupAction.Auto, rename.Action);
        Assert.Equal(ProcedureFixupClass.RenameWithChange, rename.Class);
        ProcedureFixupRow list = Assert.Single(rows, r => r.Old == "ENN");
        Assert.Equal(ProcedureFixupAction.List, list.Action);
        Assert.Equal("ENN is not on GLEEN8, which has no en route transitions; re-author the route", list.Reason);
        Assert.Empty(list.Candidates);
    }

    [Fact]
    public void Analyze_RetiredNameWhoseBaseIsNoFix_ListsCandidates()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Route = "OAKLND1 KAYEX LOSHN EHF ZIGGY8";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "OAKLND1"));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Null(row.New);
        Assert.Equal(["CNDEL6", "KATFH4"], row.Candidates);
        Assert.Equal("SID OAKLND1 is not in the current data at KOAK under any version; choose a procedure by hand", row.Reason);
    }

    [Fact]
    public void Analyze_RetiredNameWhoseBaseIsPublishedElsewhere_ListsItAsRetired()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Departure = "KSFO";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "CNDEL5"));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Equal("SID CNDEL5 is not in the current data at KSFO under any version; choose a procedure by hand", row.Reason);
        Assert.Equal(["SAHEY4", "SSTIK5", "WESLA5"], row.Candidates);
    }

    [Fact]
    public void Analyze_DepartureInTheDataWithNoSids_IsRefused()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Departure = "KPAO";
        aircraft.FlightPlan.Route = "SYRAH1 KAYEX LOSHN EHF ZIGGY8";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "SYRAH1"));

        Assert.Equal(ProcedureFixupAction.Refuse, row.Action);
        Assert.Equal("SID SYRAH1 not published at KPAO", row.Reason);
    }

    [Fact]
    public void Analyze_StaleSidFixOnAnAirwayThroughATransition_SuggestsTheNearestTransition()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Route = "CNDEL5 FLCHR Q174 FLCHR COKTL4";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && r.IsSubstitution);

        Assert.Equal(ProcedureFixupAction.Suggest, row.Action);
        Assert.Equal(1, row.TokenIndex);
        Assert.Equal("FLCHR", row.Old);
        Assert.Equal("NTELL", row.New);
        Assert.Equal("FLCHR is not on CNDEL6; its nearest transition NTELL joins Q174", row.Reason);
    }

    [Fact]
    public void Analyze_StaleSidFixWithNoConnectingAirway_ListsTheTransitions()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Route = "CNDEL5 FLCHR LAS COKTL4";

        ProcedureFixupRow row = Assert.Single(Analyze(scenario).Rows, r => (r.AircraftId == aircraft.Id) && (r.Old == "FLCHR"));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Equal("FLCHR is not on CNDEL6; choose one of its transitions by hand", row.Reason);
        Assert.Equal(["KAYEX", "KTINA", "NTELL", "SUSEY", "YYUNG"], row.Candidates);
    }

    [Fact]
    public void Analyze_JarrRunwayTheNewStarLacks_ListsEndsInVectors()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.PresetCommands = [new PresetCommand { Id = "p1", Command = "JARR SIZLR3 CLASN 28" }];

        ProcedureFixupRow[] rows = [.. FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Preset)];

        ProcedureFixupRow rename = Assert.Single(rows, r => r.Action == ProcedureFixupAction.Auto);
        Assert.Equal("SIZLR4", rename.New);
        ProcedureFixupRow list = Assert.Single(rows, r => r.Action == ProcedureFixupAction.List);
        Assert.Equal("SIZLR3.28", list.Old);
        Assert.Equal("SIZLR4 has no runway transitions (ends in vectors); .28 kept as written", list.Reason);
    }

    [Fact]
    public void Analyze_AfterApply_TheMissingRunwayRowStays()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.StartingConditions.NavigationPath = "CNDEL5.33 NTELL";

        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));
        ProcedureFixupRow row = Assert.Single(NavPathRows(Analyze(scenario), aircraft));

        Assert.Equal("CNDEL6.33 NTELL", aircraft.StartingConditions.NavigationPath);
        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Equal("CNDEL6.33", row.Old);
        Assert.Equal("CNDEL6 has no transition for runway 33; .33 kept as written", row.Reason);
        Assert.Equal(["RW28B", "RW30"], row.Candidates);
    }

    [Fact]
    public void Apply_OnlyTheFirstRenameRow_RewritesEveryOccurrenceOfThatKind()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.FlightPlan!.Route = "CNDEL5 KAYEX LOSHN CLASN SIZLR3 CNDEL5";
        ProcedureFixupRow first = Analyze(scenario).Rows.First(r => (r.AircraftId == aircraft.Id) && (r.Old == "CNDEL5"));

        IReadOnlyList<ProcedureFixupChange> changes = ProcedureFixup.Apply(scenario, [first]);

        Assert.Equal(0, first.TokenIndex);
        Assert.Equal([0, 5], first.Occurrences);
        Assert.Equal("CNDEL6 KAYEX LOSHN CLASN SIZLR3 CNDEL6", aircraft.FlightPlan.Route);
        ProcedureFixupChange change = Assert.Single(changes);
        Assert.Equal("CNDEL5 KAYEX LOSHN CLASN SIZLR3 CNDEL5", change.Before);
    }

    [Fact]
    public void Apply_TheSameRowsTwice_ReportsNoSecondChange()
    {
        Scenario scenario = Load();
        ProcedureFixupRow[] rows = AutoRows(Analyze(scenario));

        IReadOnlyList<ProcedureFixupChange> first = ProcedureFixup.Apply(scenario, rows);
        IReadOnlyList<ProcedureFixupChange> second = ProcedureFixup.Apply(scenario, rows);

        Assert.NotEmpty(first);
        Assert.Empty(second);
    }

    [Fact]
    public void Apply_StaleRowOnADoubleSpacedField_LeavesItByteIdentical()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        ProcedureFixupRow[] rows = [.. AutoRows(Analyze(scenario)).Where(r => r.AircraftId == aircraft.Id)];
        aircraft.FlightPlan!.Route = "CNDEL6  KAYEX  LOSHN";

        IReadOnlyList<ProcedureFixupChange> changes = ProcedureFixup.Apply(scenario, rows);

        Assert.Empty(changes);
        Assert.Equal("CNDEL6  KAYEX  LOSHN", aircraft.FlightPlan.Route);
    }

    [Theory]
    [InlineData("GLRNO")]
    [InlineData("MURDY")]
    public void Analyze_StartingAltitudeAgainstTheStarRestrictions_ListsTheAdvisory(string spawnFix)
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.StartingConditions.NavigationPath = $"{spawnFix} SIZLR3";
        aircraft.StartingConditions.Altitude = 20000;

        ProcedureFixupRow[] rows = [.. NavPathRows(Analyze(scenario), aircraft)];
        ProcedureFixup.Apply(scenario, AutoRows(Analyze(scenario)));

        ProcedureFixupRow advisory = Assert.Single(rows, r => r.Action == ProcedureFixupAction.List);
        Assert.Equal(spawnFix, advisory.Old);
        Assert.Equal(0, advisory.TokenIndex);
        Assert.Equal(
            $"starting altitude 20000 ft conflicts with SIZLR4's published restriction at or after {spawnFix}; kept as written",
            advisory.Reason
        );
        Assert.Equal(20000, aircraft.StartingConditions.Altitude);
        Assert.Equal($"{spawnFix} SIZLR4", aircraft.StartingConditions.NavigationPath);
    }

    [Fact]
    public void Analyze_NavPathOfOnlyARetiredStarName_ListsAStarRow()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.StartingConditions.NavigationPath = "OAKLND1";

        ProcedureFixupRow row = Assert.Single(NavPathRows(Analyze(scenario), aircraft));

        Assert.Equal(ProcedureFixupKind.Star, row.Kind);
        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Equal("KUDD", row.Airport);
        Assert.Equal("STAR OAKLND1 is not in the current data at KUDD under any version; choose a procedure by hand", row.Reason);
        Assert.Empty(row.Candidates);
    }

    [Fact]
    public void Analyze_SidTransitionSuffixFollowedByAFixOffTheNewSid_GivesNoNextFixRow()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Route = "CNDEL5.NTELL FLCHR";

        ProcedureFixupRow row = Assert.Single(FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Route));

        Assert.Equal("CNDEL5", row.Old);
        Assert.Equal("CNDEL6", row.New);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal(ProcedureFixupClass.RenameOnly, row.Class);
    }

    [Fact]
    public void Analyze_LowerCaseTransitionSuffix_MatchesTheTransition()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.FlightPlan!.Route = "CNDEL5.kayex LOSHN";

        ProcedureFixupRow row = Assert.Single(FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Route));

        Assert.Equal("CNDEL6", row.New);
        Assert.Equal(ProcedureFixupClass.RenameOnly, row.Class);
    }

    [Fact]
    public void Apply_NameStaleAsBothKinds_RenamesOnlyTheSelectedKind()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA897");
        aircraft.FlightPlan!.Departure = "KAWO";
        aircraft.FlightPlan.Destination = "KPHX";
        aircraft.FlightPlan.Route = "ARLIN1 BLH ARLIN1";

        ProcedureFixupRow[] rows = [.. FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Route).Where(r => r.Old == "ARLIN1")];
        ProcedureFixupRow sid = Assert.Single(rows, r => r.Kind == ProcedureFixupKind.Sid);
        ProcedureFixupRow star = Assert.Single(rows, r => r.Kind == ProcedureFixupKind.Star);
        ProcedureFixup.Apply(scenario, [sid]);

        Assert.Equal("ARLIN2", sid.New);
        Assert.Equal([0], sid.Occurrences);
        Assert.Equal("ARLIN4", star.New);
        Assert.Equal([2], star.Occurrences);
        Assert.Equal("ARLIN2 BLH ARLIN1", aircraft.FlightPlan.Route);
    }

    [Fact]
    public void Analyze_RwPrefixedRunwaySuffix_MatchesTheBothRunwayTransition()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "SWA2237");
        aircraft.StartingConditions.NavigationPath = "CNDEL5.RW28R NTELL";

        ProcedureFixupRow row = Assert.Single(NavPathRows(Analyze(scenario), aircraft));

        Assert.Equal("CNDEL6", row.New);
        Assert.Equal(ProcedureFixupAction.Auto, row.Action);
        Assert.Equal(ProcedureFixupClass.RenameOnly, row.Class);
    }

    [Fact]
    public void Analyze_JarrBadRunwayOnACurrentStar_ListsTheRunway()
    {
        Scenario scenario = Load();
        ScenarioAircraft aircraft = Callsign(scenario, "EJA921");
        aircraft.PresetCommands = [new PresetCommand { Id = "p1", Command = "JARR SIZLR4 CLASN 28" }];

        ProcedureFixupRow row = Assert.Single(FieldRows(Analyze(scenario), aircraft, ProcedureFixupField.Preset));

        Assert.Equal(ProcedureFixupAction.List, row.Action);
        Assert.Null(row.New);
        Assert.Equal("SIZLR4.28", row.Old);
        Assert.Equal("SIZLR4 has no runway transitions (ends in vectors); .28 kept as written", row.Reason);
    }

    private static Scenario Load() => ScenarioDocument.Read(File.ReadAllText(ScenarioPath)).Scenario;

    private static ScenarioAircraft Callsign(Scenario scenario, string callsign) =>
        scenario.Aircraft.Single(a => string.Equals(a.AircraftId, callsign, StringComparison.Ordinal));

    private static ProcedureFixupRow[] AutoRows(ProcedureFixupPlan plan) => [.. plan.Rows.Where(r => r.Action == ProcedureFixupAction.Auto)];

    private static IEnumerable<ProcedureFixupRow> NavPathRows(ProcedureFixupPlan plan, ScenarioAircraft aircraft) =>
        plan.Rows.Where(r => (r.AircraftId == aircraft.Id) && (r.Field == ProcedureFixupField.NavigationPath));

    private static string Texts(Scenario scenario) =>
        string.Join(
            "\n",
            scenario.Aircraft.Select(a =>
                $"{a.FlightPlan?.Route}|{a.StartingConditions.NavigationPath}|{string.Join(";", a.PresetCommands.Select(p => p.Command))}"
            )
        ) + string.Join(";", scenario.InitializationTriggers.Select(t => t.Command));

    private static IEnumerable<ProcedureFixupRow> FieldRows(ProcedureFixupPlan plan, ScenarioAircraft aircraft, ProcedureFixupField field) =>
        plan.Rows.Where(r => (r.AircraftId == aircraft.Id) && (r.Field == field));

    private static ProcedureFixupPlan Analyze(Scenario scenario) => ProcedureFixup.Analyze(scenario, NavigationDatabase.Instance);
}
