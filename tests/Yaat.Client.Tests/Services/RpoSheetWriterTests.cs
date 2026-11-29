using ClosedXML.Excel;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Tests.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Tests.Services;

/// <summary>
/// <see cref="RpoSheetWriter"/> writes the workbook <see cref="RpoSheet"/> builds from the committed real scenarios: the
/// summary sheet first, then one sheet per scenario with arrivals on the left and departures on the right, pinned here
/// against literal cells read back from the saved file. No committed scenario carries a primary approach, so the test sets
/// one on the real SFO scenario in memory for the F1 cell.
/// </summary>
public sealed class RpoSheetWriterTests : IDisposable
{
    private const string Oak4 = "issue153-s2-oak-5-2-scenario.json";

    private const string OakArrivals = "sfo-gc-scenario.json";

    private const string Montage = "MontageC2Pursuit.json";

    private const string PrimaryApproach = "I28R";

    private const string SfoScenarioPrefix = "S1-SFO-P";

    private const string MontageScenarioPrefix = "Montage C2";

    private const string IdBScenarioPrefix = "S1-OAK-2";

    private const int NoColourArgb = 0;

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the RPO sheet writer tests read the committed scenarios"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private static readonly string[] FixturePaths =
    [
        Path.Combine("VnasTraining", "01H06NVK7VN8BS7MCDXHKJZ7MQ.json"),
        Path.Combine("VnasTraining", "01H08FSWF5NCDXTQMQ3BWB0BND.json"),
        Oak4,
        OakArrivals,
        Montage,
    ];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "yaat-rpo-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Workbook_HasTheSummarySheetFirstThenOneSheetPerScenario()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);

        Assert.Equal(sheets.Count + 1, workbook.Worksheets.Count);
        Assert.Equal(RpoSheet.SummarySheetName, workbook.Worksheet(1).Name);
        for (int i = 0; i < sheets.Count; i++)
        {
            Assert.Equal(sheets[i].Name, workbook.Worksheet(i + 2).Name);
        }
    }

    [Fact]
    public void SummarySheet_HoldsTheHeaderAndOneRowPerScenario()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet summary = workbook.Worksheet(1);
        List<string> headers = ["Scenario", "Airport", "Min Rating", "Auto Delete", "Primary Approach", "Student Position", "ARR", "DEP"];

        Assert.Equal(headers, [.. Enumerable.Range(1, 8).Select(column => summary.Cell(1, column).GetString())]);
        Assert.True(summary.Cell(1, 1).Style.Font.Bold);
        for (int i = 0; i < sheets.Count; i++)
        {
            RpoSummaryRow row = sheets[i].Summary;
            int rowNumber = i + 2;
            Assert.Equal(row.Scenario, summary.Cell(rowNumber, 1).GetString());
            Assert.Equal(row.Airport, summary.Cell(rowNumber, 2).GetString());
            Assert.Equal(row.ArrivalCount, (int)summary.Cell(rowNumber, 7).GetDouble());
            Assert.Equal(row.DepartureCount, (int)summary.Cell(rowNumber, 8).GetDouble());
        }

        int sfoRow = SheetIndex(sheets, SfoScenarioPrefix) + 2;
        Assert.Equal("", summary.Cell(sfoRow, 3).GetString());
        Assert.Equal("Parked", summary.Cell(sfoRow, 4).GetString());
        Assert.Equal(PrimaryApproach, summary.Cell(sfoRow, 5).GetString());
        Assert.Equal("01GEAKYE69CA264JCPH32T4ABK", summary.Cell(sfoRow, 6).GetString());
        Assert.Equal(53, (int)summary.Cell(sfoRow, 7).GetDouble());
        Assert.Equal(53, (int)summary.Cell(sfoRow, 8).GetDouble());
    }

    [Fact]
    public void ScenarioSheet_HoldsTheHeadersLabelsNameAndApproach()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet sheet = SheetOf(workbook, sheets, SfoScenarioPrefix);
        List<string> headers = ["Time", "Callsign", "Type", "Parking", "Route", "Notes"];

        Assert.Equal(headers, [.. Enumerable.Range(1, 6).Select(column => sheet.Cell(3, column).GetString())]);
        Assert.Equal(headers, [.. Enumerable.Range(8, 6).Select(column => sheet.Cell(3, column).GetString())]);
        Assert.Equal("ARR", sheet.Cell(4, 2).GetString());
        Assert.Equal("DEP", sheet.Cell(4, 9).GetString());
        Assert.True(sheet.Cell(4, 2).Style.Font.Bold);
        Assert.True(sheet.Cell(4, 9).Style.Font.Bold);
        Assert.Equal((135, 206, 250), ColourOf(sheet.Cell(4, 2)));
        Assert.Equal((250, 128, 114), ColourOf(sheet.Cell(4, 9)));
        Assert.Equal(sheets[SheetIndex(sheets, SfoScenarioPrefix)].Summary.Scenario, sheet.Cell(1, 1).GetString());
        Assert.True(sheet.Cell(1, 1).Style.Font.Bold);
        Assert.Equal(PrimaryApproach, sheet.Cell(1, 6).GetString());
        Assert.Equal(3, sheet.Column(7).Width);
        Assert.Equal(4, sheet.SheetView.SplitRow);
    }

    [Fact]
    public void ColumnWidths_AreSetExplicitly()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet summary = workbook.Worksheet(1);
        IXLWorksheet sfo = SheetOf(workbook, sheets, SfoScenarioPrefix);
        double[] summaryWidths = [34, 10, 12, 12, 22, 22, 6, 6];
        double[] aircraftWidths = [10, 12, 8, 13, 55, 30];

        for (int i = 0; i < summaryWidths.Length; i++)
        {
            Assert.Equal(summaryWidths[i], summary.Column(i + 1).Width);
        }

        for (int i = 0; i < aircraftWidths.Length; i++)
        {
            Assert.Equal(aircraftWidths[i], sfo.Column(i + 1).Width);
            Assert.Equal(aircraftWidths[i], sfo.Column(i + 8).Width);
        }
    }

    [Fact]
    public void ScenarioSheet_PinsTheFirstRowsOfBothSides()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet sheet = SheetOf(workbook, sheets, SfoScenarioPrefix);
        List<string> arrival = [.. Enumerable.Range(1, 6).Select(column => sheet.Cell(5, column).GetString())];
        List<string> departure = [.. Enumerable.Range(8, 6).Select(column => sheet.Cell(5, column).GetString())];
        List<string> expectedArrival = ["000000", "EJA512", "C68A", "28R", "* DCT GPS", ""];
        List<string> expectedDeparture = ["000000", "EJA427", "E55P", "SIG2", "TRUKN2 ORRCA Q120 GALLI BQU TWF PRESN *", ""];

        Assert.Equal(expectedArrival, arrival);
        Assert.Equal(expectedDeparture, departure);
    }

    [Fact]
    public void Callsigns_AreBoldAndColouredByFlightRules()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet sfo = SheetOf(workbook, sheets, SfoScenarioPrefix);
        IXLWorksheet montage = SheetOf(workbook, sheets, MontageScenarioPrefix);
        IXLWorksheet idB = SheetOf(workbook, sheets, IdBScenarioPrefix);
        IXLCell ifrArrival = sfo.Cell(RowOf(sfo, 2, "EJA512"), 2);
        IXLCell ifrDeparture = sfo.Cell(5, 9);
        IXLCell vfr = montage.Cell(RowOf(montage, 2, "N52417"), 2);
        int plainRow = RowOf(idB, 9, "N28697");

        Assert.True(ifrArrival.Style.Font.Bold);
        Assert.Equal((255, 0, 0), ColourOf(ifrArrival));
        Assert.True(ifrDeparture.Style.Font.Bold);
        Assert.Equal((255, 0, 0), ColourOf(ifrDeparture));
        Assert.True(vfr.Style.Font.Bold);
        Assert.Equal((0, 100, 180), ColourOf(vfr));
        Assert.Equal(NoColourArgb, ArgbOf(idB.Cell(plainRow, 9)));
    }

    [Fact]
    public void TimeCells_AreCentred()
    {
        (IReadOnlyList<RpoSheetModel> sheets, string path) = Write();

        using XLWorkbook workbook = new(path);
        IXLWorksheet sheet = SheetOf(workbook, sheets, SfoScenarioPrefix);

        Assert.Equal(XLAlignmentHorizontalValues.Center, sheet.Cell(5, 1).Style.Alignment.Horizontal);
        Assert.Equal(XLAlignmentHorizontalValues.Center, sheet.Cell(5, 8).Style.Alignment.Horizontal);
    }

    [Fact]
    public void Workbook_WritesASheetNameTheCutEndedOnAnApostrophe()
    {
        Scenario scenario = Read(Oak4);
        scenario.Name = "S2-OAK Advanced Practical Exam's Briefing";
        IReadOnlyList<RpoSheetModel> sheets = RpoSheet.BuildAll([scenario]);
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "apostrophe.xlsx");

        RpoSheetWriter.Write(sheets, path);

        using XLWorkbook workbook = new(path);
        Assert.Equal("S2-OAK Advanced Practical Exam_", workbook.Worksheet(2).Name);
    }

    private (IReadOnlyList<RpoSheetModel> Sheets, string Path) Write()
    {
        IReadOnlyList<Scenario> scenarios = [.. FixturePaths.Select(Read)];
        scenarios.Single(s => s.Name.StartsWith(SfoScenarioPrefix, StringComparison.Ordinal)).PrimaryApproach = PrimaryApproach;
        IReadOnlyList<RpoSheetModel> sheets = RpoSheet.BuildAll(scenarios);
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "RPO sheet.xlsx");
        RpoSheetWriter.Write(sheets, path);
        return (sheets, path);
    }

    private static int SheetIndex(IReadOnlyList<RpoSheetModel> sheets, string scenarioPrefix) =>
        sheets
            .Select((sheet, index) => (Sheet: sheet, Index: index))
            .Single(pair => pair.Sheet.Summary.Scenario.StartsWith(scenarioPrefix, StringComparison.Ordinal))
            .Index;

    private static IXLWorksheet SheetOf(XLWorkbook workbook, IReadOnlyList<RpoSheetModel> sheets, string scenarioPrefix) =>
        workbook.Worksheet(sheets[SheetIndex(sheets, scenarioPrefix)].Name);

    private static Scenario Read(string relativePath) => ScenarioDocument.Read(File.ReadAllText(Path.Combine(TestDataDir, relativePath))).Scenario;

    private static int RowOf(IXLWorksheet sheet, int callsignColumn, string callsign)
    {
        int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 4;
        for (int row = 5; row <= lastRow; row++)
        {
            if (sheet.Cell(row, callsignColumn).GetString() == callsign)
            {
                return row;
            }
        }

        throw new InvalidOperationException($"No row holds callsign '{callsign}'.");
    }

    private static int ArgbOf(IXLCell cell) => cell.Style.Font.FontColor.Color.ToArgb();

    private static (int Red, int Green, int Blue) ColourOf(IXLCell cell)
    {
        System.Drawing.Color colour = cell.Style.Font.FontColor.Color;
        return (colour.R, colour.G, colour.B);
    }
}
