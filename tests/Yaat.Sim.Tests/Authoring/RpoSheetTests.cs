using System.Text.Json;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="RpoSheet"/> builds the Excel RPO sheet's rows from the committed real scenarios, pinned here against literal
/// values read from those files: the arrival and departure split and counts, the times and their order, the route, parking
/// and note text, and the sheet names the workbook makes unique. No committed scenario carries taxi seconds, an RPO note,
/// an expected approach or a primary approach, or ends on an apostrophe, so a case that needs one sets that member in
/// memory on a real aircraft and leaves every other field the file's.
/// </summary>
public sealed class RpoSheetTests
{
    private const string IdA = "VnasTraining/01H06NVK7VN8BS7MCDXHKJZ7MQ.json";

    private const string IdB = "VnasTraining/01H08FSWF5NCDXTQMQ3BWB0BND.json";

    private const string Oak4 = "issue153-s2-oak-5-2-scenario.json";

    private const string OakArrivals = "sfo-gc-scenario.json";

    private const string Montage = "MontageC2Pursuit.json";

    private static readonly string TestDataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    [Theory]
    [InlineData(IdA, 0, 18)]
    [InlineData(IdB, 0, 30)]
    [InlineData(Oak4, 7, 30)]
    [InlineData(OakArrivals, 53, 53)]
    [InlineData(Montage, 2, 0)]
    public void Counts_MatchScenarioMetrics(string relativePath, int arrivals, int departures)
    {
        Scenario scenario = Read(relativePath);

        RpoSheetModel sheet = RpoSheet.Build(scenario);
        ScenarioMetricsSummary summary = ScenarioMetrics.Compute(scenario, ScenarioMetrics.DefaultIntervalMinutes).Summary;

        Assert.Equal(arrivals, sheet.Arrivals.Count);
        Assert.Equal(departures, sheet.Departures.Count);
        Assert.Equal(arrivals, summary.InAir);
        Assert.Equal(departures, summary.OnGround);
    }

    [Fact]
    public void Arrivals_OrderASpawnDelayTieByCallsign()
    {
        IReadOnlyList<RpoAircraftRow> arrivals = RpoSheet.Build(Read(OakArrivals)).Arrivals;

        Assert.Equal("EJA512", arrivals[0].Callsign);
        Assert.Equal("000000", arrivals[0].Time);
        Assert.Equal("FFT2711", arrivals[1].Callsign);
        Assert.Equal("000000", arrivals[1].Time);
        Assert.Equal("SWA3881", arrivals[2].Callsign);
    }

    [Fact]
    public void Departures_OrderASpawnDelayTieByCallsign()
    {
        IReadOnlyList<RpoAircraftRow> departures = RpoSheet.Build(Read(Oak4)).Departures;

        Assert.Equal("EJA921", departures[0].Callsign);
        Assert.Equal("PCM8702", departures[1].Callsign);
        Assert.Equal("VOI5907", departures[2].Callsign);
        Assert.Equal("000000", departures[2].Time);
        Assert.Equal("FDX5813", departures[3].Callsign);
        Assert.Equal("000203", departures[3].Time);
    }

    [Fact]
    public void Departures_OrderALateSpawnDelayTieByCallsign()
    {
        IReadOnlyList<RpoAircraftRow> departures = RpoSheet.Build(Read(OakArrivals)).Departures;
        int index = departures.ToList().FindIndex(row => row.Time == "010749");

        Assert.True(index >= 0, "No departure is timed 010749.");
        Assert.Equal("SKW5479", departures[index].Callsign);
        Assert.Equal("UAL487", departures[index + 1].Callsign);
        Assert.Equal("010749", departures[index + 1].Time);
    }

    [Theory]
    [InlineData(Oak4, "FDX5813", "000203")]
    [InlineData(OakArrivals, "THY9WC", "000457")]
    [InlineData(Montage, "N52417", "000000")]
    public void Times_AreTheHhmmssOfTheAircraftsDelay(string relativePath, string callsign, string time) =>
        Assert.Equal(time, RowOf(RpoSheet.Build(Read(relativePath)), callsign).Time);

    [Fact]
    public void Departure_WithPositiveYaatTaxiSeconds_ShowsAndSortsByTheTaxiSecondsAlone()
    {
        Scenario scenario = Read(Oak4);
        SetTaxiSeconds(Aircraft(scenario, "FDX5813"), JsonSerializer.SerializeToElement(3700));

        IReadOnlyList<RpoAircraftRow> departures = RpoSheet.Build(scenario).Departures;

        // 3700 s is 1 h 1 min 40 s; spawn 123 s added would be 010343. Past every other departure's spawn delay (max 3602).
        Assert.Equal("010140", departures[^1].Time);
        Assert.Equal("FDX5813", departures[^1].Callsign);
    }

    [Theory]
    [InlineData(0.0, "000203")]
    [InlineData(-90.0, "000203")]
    [InlineData(90.5, "000203")]
    public void Departure_WithoutAPositiveWholeTaxiSeconds_KeepsItsSpawnDelay(double taxiSeconds, string time)
    {
        Scenario scenario = Read(Oak4);
        SetTaxiSeconds(Aircraft(scenario, "FDX5813"), JsonSerializer.SerializeToElement(taxiSeconds));

        IReadOnlyList<RpoAircraftRow> departures = RpoSheet.Build(scenario).Departures;

        Assert.Equal(time, departures[3].Time);
        Assert.Equal("FDX5813", departures[3].Callsign);
    }

    [Fact]
    public void ArrivalRoute_WithExpectedApproachInMemory_StarsTheRouteAndTheApproach()
    {
        Scenario scenario = Read(OakArrivals);
        Aircraft(scenario, "EJA512").ExpectedApproach = "I28R";

        Assert.Equal("* DCT GPS I28R", RowOf(RpoSheet.Build(scenario), "EJA512").Route);
    }

    [Fact]
    public void ArrivalRoute_StarsTheRouteAlone() => Assert.Equal("* DCT GPS", RowOf(RpoSheet.Build(Read(OakArrivals)), "EJA512").Route);

    [Fact]
    public void ArrivalRoute_WithApproachOnlyInMemory_StarsTheApproach()
    {
        Scenario scenario = Read(Oak4);
        Aircraft(scenario, "N713UP").ExpectedApproach = "I28R";

        Assert.Equal("* I28R", RowOf(RpoSheet.Build(scenario), "N713UP").Route);
    }

    [Fact]
    public void ArrivalRoute_WithoutRouteOrApproach_IsBlank() => Assert.Equal("", RowOf(RpoSheet.Build(Read(Oak4)), "N713UP").Route);

    [Fact]
    public void DepartureRoute_PutsTheRouteThenAStar() =>
        Assert.Equal("OAK6 OAK SYRAH Q128 JSICA LUDOH BUMMP SSKII3 *", RowOf(RpoSheet.Build(Read(IdA)), "SWA5456").Route);

    [Fact]
    public void Parking_FollowsTheStartKind()
    {
        Assert.Equal("FDX7", RowOf(RpoSheet.Build(Read(Oak4)), "FDX5813").Parking);
        Assert.Equal("28R", RowOf(RpoSheet.Build(Read(OakArrivals)), "EJA512").Parking);
        Assert.Equal("OAK060012", RowOf(RpoSheet.Build(Read(Oak4)), "N713UP").Parking);
        Assert.Equal("37.7350,-121.9550", RowOf(RpoSheet.Build(Read(Montage)), "N52417").Parking);
    }

    [Fact]
    public void RunwayDeparture_ShowsItsRunway()
    {
        Scenario scenario = Read(Oak4);
        StartingConditions start = Aircraft(scenario, "FDX5813").StartingConditions;
        start.Type = StartingConditionKinds.OnRunway;
        start.Runway = "30";

        Assert.Equal("30", RowOf(RpoSheet.Build(scenario), "FDX5813").Parking);
    }

    [Fact]
    public void Notes_ReadTheYaatRpoNoteInMemory()
    {
        Scenario scenario = Read(Oak4);
        Aircraft(scenario, "FDX5813").ExtensionData = new Dictionary<string, JsonElement>
        {
            [WorkingCopyExporter.AircraftRpoNoteKey] = JsonSerializer.SerializeToElement("Hold for release"),
        };

        Assert.Equal("Hold for release", RowOf(RpoSheet.Build(scenario), "FDX5813").Notes);
        Assert.Equal("", RowOf(RpoSheet.Build(Read(Oak4)), "FDX5813").Notes);
    }

    [Fact]
    public void SheetName_ReplacesForbiddenCharacters() => Assert.Equal("A_B_C_D_E_F_G_H", RpoSheet.Build(Renamed("A/B:C\\D?E*F[G]H")).Name);

    [Fact]
    public void SheetName_IsCutTo31Characters() => Assert.Equal(new string('N', 31), RpoSheet.Build(Renamed(new string('N', 40))).Name);

    /// <summary>The first 31 characters end with the apostrophe in "Exam's".</summary>
    [Fact]
    public void SheetName_ReplacesAnApostropheTheCutLeavesAtTheEnd() =>
        Assert.Equal("S2-OAK Advanced Practical Exam_", RpoSheet.Build(Renamed("S2-OAK Advanced Practical Exam's Briefing")).Name);

    [Fact]
    public void SheetName_ReplacesApostrophesAtBothEnds() => Assert.Equal("_Quoted_", RpoSheet.Build(Renamed("'Quoted'")).Name);

    [Fact]
    public void SheetNames_AreDeduplicatedCaseInsensitively()
    {
        IReadOnlyList<RpoSheetModel> sheets = RpoSheet.BuildAll([Renamed("OAK Tower"), Renamed("oak tower")]);

        Assert.Equal("OAK Tower", sheets[0].Name);
        Assert.Equal("oak tower (2)", sheets[1].Name);
    }

    [Fact]
    public void SheetName_CollidesWithAGeneratedCopyName()
    {
        IReadOnlyList<RpoSheetModel> sheets = RpoSheet.BuildAll([Renamed("Foo"), Renamed("Foo"), Renamed("Foo (2)")]);

        Assert.Equal("Foo", sheets[0].Name);
        Assert.Equal("Foo (2)", sheets[1].Name);
        Assert.Equal("Foo (2) (2)", sheets[2].Name);
    }

    [Fact]
    public void SheetName_CutsAThirtyCharacterNameAndItsDuplicate()
    {
        const string name = "S2-OAK Advanced Practical Exam";
        IReadOnlyList<RpoSheetModel> sheets = RpoSheet.BuildAll([Renamed(name), Renamed(name)]);

        Assert.Equal(name, sheets[0].Name);
        Assert.Equal("S2-OAK Advanced Practical E (2)", sheets[1].Name);
        Assert.Equal(RpoSheet.MaximumSheetNameLength, sheets[1].Name.Length);
    }

    [Fact]
    public void SheetName_KeepsSummaryReserved() => Assert.Equal("Summary (2)", RpoSheet.Build(Renamed("Summary")).Name);

    [Fact]
    public void SheetName_EmptyBecomesScenario() => Assert.Equal("Scenario", RpoSheet.Build(Renamed("")).Name);

    private static Scenario Read(string relativePath) => ScenarioDocument.Read(File.ReadAllText(Path.Combine(TestDataDir, relativePath))).Scenario;

    private static Scenario Renamed(string name)
    {
        Scenario scenario = Read(IdA);
        scenario.Name = name;
        return scenario;
    }

    private static ScenarioAircraft Aircraft(Scenario scenario, string callsign) => Assert.Single(scenario.Aircraft, a => a.AircraftId == callsign);

    private static void SetTaxiSeconds(ScenarioAircraft aircraft, JsonElement seconds) =>
        aircraft.ExtensionData = new Dictionary<string, JsonElement> { [WorkingCopyExporter.AircraftTaxiSecondsKey] = seconds };

    private static RpoAircraftRow RowOf(RpoSheetModel sheet, string callsign) =>
        Assert.Single([.. sheet.Arrivals, .. sheet.Departures], row => row.Callsign == callsign);
}
