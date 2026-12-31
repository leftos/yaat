using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="NotesSheet"/> reads a summary sheet (CALLSIGN, TYPE, SPAWN DELAY, NOTES) as CSV or tab-separated text into
/// note edits and issue lines, against the S3-FAT-7 practical's scenario from its committed bundle (YAAT-4009). The
/// scenario has no 90 s spawn, so the SPAWN DELAY case sets N851's in memory and leaves every other field the file's.
/// </summary>
public sealed class NotesSheetTests
{
    private const string RecordingPath = "TestData/s3-fat-7-practical-recording.yaat-bug-report-bundle.zip";

    private const string SeventyCharNote = "Hold short of 29R for the arrival, then line up and wait once it lands";

    private const string QuotedNote = "Practice approach, then full stop";

    // CALLSIGN, TYPE, SPAWN DELAY, NOTES; the callsign case and the column spacing vary as a hand-made sheet's do.
    private static readonly string[][] Rows =
    [
        ["skw5336", "CRJ2", "0", "IFR Jet NW DEP"],
        ["N5873", "C150", "11:56", "VFR Fodder"],
        ["AAL1548", "A319", "3321", "Jet ALTTA#"],
        ["N621RT", "S22T", "0:00", "POP UP TO FCH"],
        ["N172YY", "C172", "1192", QuotedNote],
        ["N200WM", "C421", "3174", ""],
        ["ZZZ999", "B738", "0", "Nobody"],
        ["UPS937", "B763", "2026", "Freight DEP"],
        ["N851", "C172", "2:00", "VFR practice"],
        ["N356B", "C172", "soon", "Pattern work"],
        ["N115UD", "PA32", "2152", SeventyCharNote],
    ];

    private static readonly string[] ExpectedIssues =
    [
        "ZZZ999: no aircraft in this scenario",
        "UPS937: TYPE B763 but the scenario has B752",
        "N851: SPAWN DELAY 2:00 but the scenario has 1:30",
        "N356B: could not read SPAWN DELAY soon",
    ];

    private static readonly (string Callsign, string Note)[] ExpectedEdits =
    [
        ("SKW5336", "IFR Jet NW DEP"),
        ("N5873", "VFR Fodder"),
        ("AAL1548", "Jet ALTTA#"),
        ("N621RT", "POP UP TO FCH"),
        ("N172YY", QuotedNote),
        ("UPS937", "Freight DEP"),
        ("N851", "VFR practice"),
        ("N356B", "Pattern work"),
        ("N115UD", SeventyCharNote),
    ];

    private static Scenario Fat7()
    {
        using RecordingArchive archive =
            RecordingLoader.OpenArchive(RecordingPath) ?? throw new InvalidOperationException($"{RecordingPath} is not present");
        Scenario scenario = ScenarioDocument.Read(archive.ToBaseSessionRecording().ScenarioJson).Scenario;
        scenario.Aircraft.Single(aircraft => aircraft.AircraftId == "N851").SpawnDelay = 90;
        return scenario;
    }

    private static string Csv(string header) =>
        string.Join("\r\n", Rows.Select(row => string.Join(",", row.Select(CsvField))).Prepend(header)) + "\r\n";

    private static string CsvField(string value) => value.Contains(',') ? $"\"{value}\"" : value;

    private static string Tsv() => string.Join("\n", Rows.Select(row => string.Join("\t", row)).Prepend("Callsign\tType\tSpawn Delay\tNotes"));

    private static void AssertSheet(NotesSheetResult result, Scenario scenario)
    {
        Assert.Equal(ExpectedIssues, result.Issues.Take(ExpectedIssues.Length));
        string cut = Assert.Single(result.Issues.Skip(ExpectedIssues.Length));
        Assert.StartsWith("N115UD: ", cut, StringComparison.Ordinal);
        Assert.Contains("70", cut, StringComparison.Ordinal);
        Assert.Contains("64", cut, StringComparison.Ordinal);
        Assert.Equal(ExpectedEdits, result.Edits.Select(edit => (edit.Callsign, edit.Note)));
        Assert.All(result.Edits, edit => Assert.Equal(edit.Callsign, scenario.Aircraft[edit.AircraftIndex].AircraftId));
    }

    [Fact]
    public void Csv_ReadsTheEditsAndTheIssues()
    {
        Scenario scenario = Fat7();

        NotesSheetResult result = NotesSheet.Parse(Csv("CALLSIGN,TYPE,SPAWN DELAY,NOTES"), scenario);

        AssertSheet(result, scenario);
    }

    [Fact]
    public void Tsv_ReadsTheEditsAndTheIssues()
    {
        Scenario scenario = Fat7();

        NotesSheetResult result = NotesSheet.Parse(Tsv(), scenario);

        AssertSheet(result, scenario);
    }

    [Fact]
    public void QuotedNoteWithAQuoteAndALineBreak_ReadsWhole()
    {
        Scenario scenario = Fat7();

        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\n\"n5873\",\"Say \"\"FODDER\"\",\nthen climb\"\n", scenario);

        Assert.Empty(result.Issues);
        NotesSheetEdit edit = Assert.Single(result.Edits);
        Assert.Equal("N5873", edit.Callsign);
        Assert.Equal("Say \"FODDER\",\nthen climb", edit.Note);
    }

    [Fact]
    public void CallsignSharedByTwoAircraft_EachGetsTheNote_AndItIsAnIssue()
    {
        Scenario scenario = Fat7();
        scenario.Aircraft.Single(aircraft => aircraft.AircraftId == "N5589").AircraftId = "N5873";

        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\nN5873,VFR Fodder\n", scenario);

        Assert.Equal(["N5873: 2 aircraft have this callsign; each gets the note"], result.Issues);
        Assert.Equal(2, result.Edits.Count);
        Assert.All(result.Edits, edit => Assert.Equal("VFR Fodder", edit.Note));
        Assert.Equal(2, result.Edits.Select(edit => edit.AircraftIndex).Distinct().Count());
        Assert.All(result.Edits, edit => Assert.Equal("N5873", scenario.Aircraft[edit.AircraftIndex].AircraftId));
    }

    [Fact]
    public void CallsignListedTwice_TheLastRowWins_AndItIsAnIssue()
    {
        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\nN5873,First\nN5873,Second\n", Fat7());

        Assert.Equal(["N5873: listed 2 times; the last note given is used"], result.Issues);
        NotesSheetEdit edit = Assert.Single(result.Edits);
        Assert.Equal("Second", edit.Note);
    }

    [Fact]
    public void CallsignListedTwice_AnEmptyLastNote_KeepsTheLastNoteGiven()
    {
        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\nN5873,VFR Fodder\nN5873,,\n", Fat7());

        Assert.Equal(["N5873: listed 2 times; the last note given is used"], result.Issues);
        Assert.Equal("VFR Fodder", Assert.Single(result.Edits).Note);
    }

    [Fact]
    public void UnclosedQuote_StopsReadingAtItsRecord_KeepingEarlierRows()
    {
        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\nN5873,VFR Fodder\nN356B,\"Pattern work\nN115UD,Late\n", Fat7());

        Assert.Equal(["Row 3: a quote is not closed; the rest of the file was not read"], result.Issues);
        NotesSheetEdit edit = Assert.Single(result.Edits);
        Assert.Equal("N5873", edit.Callsign);
    }

    [Fact]
    public void NoteWithNoCallsign_IsAnIssueByItsRow_AndABlankRowIsSilent()
    {
        // Rows are spreadsheet rows from the header as row 1: the two-line note is one row, so the orphan note is row 3.
        NotesSheetResult result = NotesSheet.Parse("CALLSIGN,NOTES\nN5873,\"Line one\nline two\"\n,Orphan note\n,\n", Fat7());

        Assert.Equal(["Row 3: a note with no CALLSIGN"], result.Issues);
        Assert.Equal("Line one\nline two", Assert.Single(result.Edits).Note);
    }

    [Fact]
    public void IssueRow_CountsAMultiLineNoteAsOneRow_AndABlankRowAsARow()
    {
        // Header row 1, the three-line note row 2, the blank row 3, the unclosed quote row 4; the leading blank line is before the header.
        NotesSheetResult result = NotesSheet.Parse("\nCALLSIGN,NOTES\nN5873,\"One\r\ntwo\r\nthree\"\n\nN356B,\"open\n", Fat7());

        Assert.Equal(["Row 4: a quote is not closed; the rest of the file was not read"], result.Issues);
        Assert.Equal("One\r\ntwo\r\nthree", Assert.Single(result.Edits).Note);
    }

    [Fact]
    public void Delimiter_ComesFromTheFirstNonBlankLine()
    {
        NotesSheetResult result = NotesSheet.Parse("\n  \nCALLSIGN\tNOTES\nN5873\tVFR, Fodder\n", Fat7());

        Assert.Empty(result.Issues);
        Assert.Equal("VFR, Fodder", Assert.Single(result.Edits).Note);
    }

    [Fact]
    public void LengthIssue_MeasuresTheFlattenedNote_AndTheEditKeepsTheLineBreaks()
    {
        string note = new string('a', 32) + "\n\n" + new string('b', 32);

        NotesSheetResult result = NotesSheet.Parse($"CALLSIGN,NOTES\nN5873,\"{note}\"\n", Fat7());

        string issue = Assert.Single(result.Issues);
        Assert.StartsWith("N5873: ", issue, StringComparison.Ordinal);
        Assert.Contains("65", issue, StringComparison.Ordinal);
        Assert.Contains("64", issue, StringComparison.Ordinal);
        Assert.Equal(note, Assert.Single(result.Edits).Note);
    }

    [Fact]
    public void MissingNotesHeader_IsAnIssue_AndReadsNoEdits()
    {
        NotesSheetResult result = NotesSheet.Parse(Csv("CALLSIGN,TYPE,SPAWN DELAY,REMARKS"), Fat7());

        Assert.Equal(["Missing column: NOTES"], result.Issues);
        Assert.Empty(result.Edits);
    }

    [Fact]
    public void MissingCallsignHeader_IsAnIssue_AndReadsNoEdits()
    {
        NotesSheetResult result = NotesSheet.Parse("AIRCRAFT,NOTES\nN5873,VFR Fodder\n", Fat7());

        Assert.Equal(["Missing column: CALLSIGN"], result.Issues);
        Assert.Empty(result.Edits);
    }
}
