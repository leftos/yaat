using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="AirportSidecarWriter.WriteMovementMarks"/>: a minimal-diff edit of only the touched movement keys in the
/// airport's sidecar inside a YAAT source checkout, read back by <see cref="AirportSidecarLoader"/>.
/// </summary>
public sealed class AirportSidecarWriterTests : IDisposable
{
    private static readonly string ShippedAirports = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs", "ZOA", "Airports");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-sidecar-writer-" + Guid.NewGuid().ToString("N"));

    public AirportSidecarWriterTests()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_root).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(ZoaAirports);
    }

    private string ZoaAirports => Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("oak.json", "OAK", "TC")]
    [InlineData("sfo.json", "SFO", "M2")]
    public void MarkOneTaxiway_ShippedSidecar_OnlyAppendsThatKey(string fileName, string airport, string taxiway)
    {
        string path = Copy(fileName);
        string original = File.ReadAllText(path);

        AirportSidecarWriteResult result = Write(airport, "ZOA", (taxiway, MovementAreaMark.MovementArea));

        Assert.True(result.Written, result.Message);
        Assert.Equal(path, result.FilePath);
        int lastValueEnd = original.TrimEnd()[..^1].TrimEnd().Length;
        string appended = $",\n  \"movementAreaTaxiways\": [\n    {{\n      \"name\": \"{taxiway}\"\n    }}\n  ]";
        Assert.Equal(original[..lastValueEnd] + appended + original[lastValueEnd..], File.ReadAllText(path));
    }

    [Fact]
    public void ExistingKey_ReplacedInPlace_OtherKeysAndOrderKept()
    {
        string before = "{\n  \"airportId\": \"KOAK\",\n  \"nonMovementTaxilanes\": [ { \"name\": \"TE\" } ],\n";
        string after = "\n  \"standDeparture\": { \"GA1\": \"TaxiOut\" }\n}\n";
        string path = Path.Combine(ZoaAirports, "oak.json");
        File.WriteAllText(path, before + "  \"movementAreaTaxiways\": [ { \"name\": \"B7\", \"notes\": \"Ground.\" } ]," + after);

        AirportSidecarWriteResult result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        Assert.True(result.Written, result.Message);
        string expected =
            before
            + "  \"movementAreaTaxiways\": [\n    {\n      \"name\": \"B7\",\n      \"notes\": \"Ground.\"\n    },\n"
            + "    {\n      \"name\": \"TC\"\n    }\n  ],"
            + after;
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Fact]
    public void WrittenFile_LoaderReadsTheMarks_WithNoWarnings()
    {
        string path = Copy("oak.json");

        Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea), ("TE", MovementAreaMark.NonMovement));

        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([path]);
        Assert.Empty(loaded.Warnings);
        AirportSidecar oak = Assert.Single(loaded.Airports);
        Assert.Equal(["TC"], oak.MovementAreaTaxiways);
        Assert.Equal(["TE"], oak.NonMovementTaxilanes);
    }

    [Fact]
    public void NameMovedBetweenLists_LeavesTheOtherList_KeepingItsNotes()
    {
        string path = Path.Combine(ZoaAirports, "oak.json");
        File.WriteAllText(path, "{\n  \"airportId\": \"KOAK\",\n  \"nonMovementTaxilanes\": [ { \"name\": \"TC\", \"notes\": \"Ramp.\" } ]\n}\n");

        Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Empty(root["nonMovementTaxilanes"]!.AsArray());
        JsonNode moved = Assert.Single(root["movementAreaTaxiways"]!.AsArray())!;
        Assert.Equal("TC", moved["name"]!.GetValue<string>());
        Assert.Equal("Ramp.", moved["notes"]!.GetValue<string>());
    }

    [Fact]
    public void MarkBackToInferred_RemovesTheNameFromBothLists()
    {
        string path = Path.Combine(ZoaAirports, "oak.json");
        File.WriteAllText(
            path,
            "{\n  \"airportId\": \"KOAK\",\n  \"movementAreaTaxiways\": [ { \"name\": \"TC\" }, { \"name\": \"B7\" } ],\n"
                + "  \"nonMovementTaxilanes\": [ { \"name\": \"tc\" } ]\n}\n"
        );

        Write("OAK", "ZOA", ("TC", MovementAreaMark.Inferred));

        AirportSidecar oak = Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports);
        Assert.Equal(["B7"], oak.MovementAreaTaxiways);
        Assert.Empty(oak.NonMovementTaxilanes);
    }

    [Fact]
    public void NoSidecarYet_CreatesTheConventionalFile_WithOnlyAirportIdAndTheKey()
    {
        AirportSidecarWriteResult result = Write("SQL", "ZOA", ("TB", MovementAreaMark.NonMovement));

        string path = Path.Combine(ZoaAirports, "sql.json");
        Assert.True(result.Written, result.Message);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(
            "{\n  \"airportId\": \"SQL\",\n  \"nonMovementTaxilanes\": [\n    {\n      \"name\": \"TB\"\n    }\n  ]\n}\n",
            File.ReadAllText(path)
        );
        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([path]);
        Assert.Empty(loaded.Warnings);
        Assert.Equal(["TB"], Assert.Single(loaded.Airports).NonMovementTaxilanes);
    }

    [Fact]
    public void SeveralSidecarsHoldTheAirport_WritesTheOneThatLoadsLast()
    {
        string first = Path.Combine(ZoaAirports, "a.json");
        string last = Path.Combine(ZoaAirports, "b.json");
        File.WriteAllText(first, "{\n  \"airportId\": \"KOAK\"\n}\n");
        File.WriteAllText(last, "{\n  \"airportId\": \"OAK\"\n}\n");

        AirportSidecarWriteResult result = Write("OAK", null, ("TC", MovementAreaMark.MovementArea));

        Assert.Equal(last, result.FilePath);
        Assert.Equal("{\n  \"airportId\": \"KOAK\"\n}\n", File.ReadAllText(first));
        Assert.Contains("movementAreaTaxiways", File.ReadAllText(last), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void UnknownAirport_Refused_NothingWritten(string? airport)
    {
        AirportSidecarWriteResult result = Write(airport, "ZOA", ("TC", MovementAreaMark.MovementArea));

        Assert.Equal(SidecarWriteStatus.UnknownAirport, result.Status);
        Assert.Contains("airport", result.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(ZoaAirports));
    }

    [Fact]
    public void NoSidecarAndUnknownArtcc_Refused_NothingWritten()
    {
        AirportSidecarWriteResult result = Write("SQL", null, ("TB", MovementAreaMark.NonMovement));

        Assert.Equal(SidecarWriteStatus.UnknownArtcc, result.Status);
        Assert.Contains("ARTCC", result.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(ZoaAirports));
    }

    [Fact]
    public void FolderNotACheckout_Refused_NothingWritten()
    {
        File.Delete(Path.Combine(_root, "yaat.slnx"));

        AirportSidecarWriteResult result = Write("SQL", "ZOA", ("TB", MovementAreaMark.NonMovement));

        Assert.Equal(SidecarWriteStatus.NotACheckout, result.Status);
        Assert.Equal("Write sidecar needs a YAAT source checkout. Choose one under Settings > Sidecar checkout folder.", result.Message);
        Assert.Empty(Directory.EnumerateFiles(ZoaAirports));
    }

    [Fact]
    public void WorktreeFolder_WithGitFile_IsWritten()
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: X/.git/worktrees/w\n");

        AirportSidecarWriteResult result = Write("SQL", "ZOA", ("TB", MovementAreaMark.NonMovement));

        Assert.True(result.Written, result.Message);
        Assert.True(File.Exists(Path.Combine(ZoaAirports, "sql.json")));
    }

    [Theory]
    [InlineData("{\n  \"airportId\": \"SQL\",\n}\n")]
    [InlineData("{\n  // a comment\n  \"airportId\": \"SQL\"\n}\n")]
    public void SidecarThatDoesNotParse_Refused_LeftUntouched(string text)
    {
        string path = Path.Combine(ZoaAirports, "sql.json");
        File.WriteAllText(path, text);

        AirportSidecarWriteResult result = Write("SQL", "ZOA", ("TB", MovementAreaMark.NonMovement));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void WrittenFile_DropsTheByteOrderMark_AndWritesTheEditInTheFilesCrlfLineEnds()
    {
        string path = Path.Combine(ZoaAirports, "oak.json");
        string original = "{\r\n  \"airportId\": \"KOAK\",\r\n  \"standDeparture\": { \"GA1\": \"TaxiOut\" }\r\n}\r\n";
        File.WriteAllText(path, original, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        byte[] bytes = File.ReadAllBytes(path);
        Assert.False((bytes.Length >= 3) && (bytes[0] == 0xEF) && (bytes[1] == 0xBB) && (bytes[2] == 0xBF));
        string expected =
            "{\r\n  \"airportId\": \"KOAK\",\r\n  \"standDeparture\": { \"GA1\": \"TaxiOut\" },\r\n"
            + "  \"movementAreaTaxiways\": [\r\n    {\r\n      \"name\": \"TC\"\r\n    }\r\n  ]\r\n}\r\n";
        Assert.Equal(expected, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void TargetThatCannotBeReplaced_FailsTheWrite_AndLeavesItsBytes()
    {
        string path = Copy("oak.json");
        byte[] before = File.ReadAllBytes(path);

        // Held open for reading, the reads succeed. On Windows the hold alone stops the replacing move; elsewhere a rename
        // over an open file succeeds, so the folder is also made read-only, which stops the temp file beside it.
        AirportSidecarWriteResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(ZoaAirports, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                }

                result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));
            }
            finally
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(ZoaAirports, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
        }

        Assert.Equal(SidecarWriteStatus.Failed, result.Status);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void TargetLockedForRead_FailsTheWrite_AndLeavesItsBytes()
    {
        string path = Copy("oak.json");
        byte[] before = File.ReadAllBytes(path);

        AirportSidecarWriteResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));
        }

        Assert.Equal(SidecarWriteStatus.Failed, result.Status);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void ReadOtherListings_NamesTheEarlierHoldersOfEachName()
    {
        File.WriteAllText(
            Path.Combine(ZoaAirports, "a.json"),
            "{\n  \"airportId\": \"KOAK\",\n  \"nonMovementTaxilanes\": [ { \"name\": \"TE\" } ]\n}\n"
        );
        File.WriteAllText(
            Path.Combine(ZoaAirports, "b.json"),
            "{\n  \"airportId\": \"OAK\",\n  \"movementAreaTaxiways\": [ { \"name\": \"TC\" } ]\n}\n"
        );

        IReadOnlyDictionary<string, IReadOnlyList<string>> listings = AirportSidecarWriter.ReadOtherListings(_root, "OAK", "ZOA");

        Assert.Equal(["src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json"], listings["TE"]);
        Assert.False(listings.ContainsKey("TC"));
    }

    [Fact]
    public void SameMarkAsItsList_LeavesTheEntryInPlace_AndTheFileUnwritten()
    {
        string path = Path.Combine(ZoaAirports, "oak.json");
        string original =
            "{\n  \"airportId\": \"KOAK\",\n"
            + "  \"movementAreaTaxiways\": [ { \"name\": \"TC\" }, { \"name\": \"B7\", \"notes\": \"Ground.\" } ]\n}\n";
        File.WriteAllText(path, original);
        DateTime written = File.GetLastWriteTimeUtc(path);

        AirportSidecarWriteResult result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        Assert.Equal(SidecarWriteStatus.Unchanged, result.Status);
        Assert.StartsWith("No changes to write", result.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Theory]
    [InlineData(SidecarWriteStatus.Unchanged, MovementAreaMark.Inferred)]
    [InlineData(SidecarWriteStatus.Written, MovementAreaMark.NonMovement)]
    public void AnotherHoldingFileListingTheName_IsNamed_AndTheWriteGoesToTheTarget(SidecarWriteStatus status, MovementAreaMark mark)
    {
        string earlier = Path.Combine(ZoaAirports, "a.json");
        string target = Path.Combine(ZoaAirports, "b.json");
        string earlierText = "{\n  \"airportId\": \"KOAK\",\n  \"movementAreaTaxiways\": [ { \"name\": \"TC\" } ]\n}\n";
        File.WriteAllText(earlier, earlierText);
        File.WriteAllText(target, "{\n  \"airportId\": \"OAK\"\n}\n");

        AirportSidecarWriteResult result = Write("OAK", "ZOA", ("TC", mark));

        Assert.Equal(status, result.Status);
        Assert.Equal(target, result.FilePath);
        string line = "TC is also listed in src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json, which still applies; edit it there.";
        Assert.Equal([line], result.AlsoListed);
        Assert.Equal(earlierText, File.ReadAllText(earlier));
    }

    [Theory]
    [InlineData("{\n  \"airportId\": \"SQL\",\n  \"MovementAreaTaxiways\": []\n}\n", "MovementAreaTaxiways")]
    [InlineData("{\n  \"airportId\": \"SQL\",\n  \"nonMovementTaxilanes\": [ { \"Name\": \"TB\" } ]\n}\n", "Name")]
    [InlineData("{\n  \"airportId\": \"SQL\",\n  \"airportId\": \"SQL\"\n}\n", "airportId")]
    public void KeySpelledOtherwiseOrTwice_Refused_LeftUntouched(string text, string named)
    {
        string path = Path.Combine(ZoaAirports, "sql.json");
        File.WriteAllText(path, text);

        AirportSidecarWriteResult result = Write("SQL", "ZOA", ("TB", MovementAreaMark.NonMovement));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains(named, result.Message, StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void ReadMovementMarks_ReadsTheTargetFile_MovementWinningABothListsName()
    {
        File.WriteAllText(
            Path.Combine(ZoaAirports, "oak.json"),
            "{\n  \"airportId\": \"KOAK\",\n  \"movementAreaTaxiways\": [ { \"name\": \"TE\" } ],\n"
                + "  \"nonMovementTaxilanes\": [ { \"name\": \"TE\" }, { \"name\": \"TC\" } ]\n}\n"
        );

        IReadOnlyDictionary<string, MovementAreaMark>? marks = AirportSidecarWriter.ReadMovementMarks(_root, "OAK", "ZOA");

        Assert.NotNull(marks);
        Assert.Equal(MovementAreaMark.MovementArea, marks["TE"]);
        Assert.Equal(MovementAreaMark.NonMovement, marks["TC"]);
        Assert.Empty(AirportSidecarWriter.ReadMovementMarks(_root, "SQL", "ZOA")!);
        Assert.Null(AirportSidecarWriter.ReadMovementMarks(Path.Combine(_root, "missing"), "OAK", "ZOA"));
    }

    private const string TerminalEntry =
        "    {\n      \"area\": \"Terminal 1\",\n      \"stands\": [\"S7\", \"S8B\"],\n      \"notes\": \"South ramp.\"\n    }";

    private const string NorthEntry = "    { \"area\": \"North Field\", \"stands\": [ \"MTN1\", \"MTN2\" ], \"airlines\": [\"FDX\"] }";

    private const string OakFile = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/oak.json";

    [Fact]
    public void UpsertNewArea_OakSidecar_AppendsParkingAreas_EveryOtherByteKept()
    {
        string path = Copy("oak.json");
        string original = File.ReadAllText(path);

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1", "PCM2"]));

        Assert.True(result.Written, result.Message);
        int end = LastValueEnd(original);
        string appended = ",\n  \"parkingAreas\": [\n    {\n      \"area\": \"Cargo\",\n      \"stands\": [\"PCM1\", \"PCM2\"]\n    }\n  ]";
        Assert.Equal(original[..end] + appended + original[end..], File.ReadAllText(path));
    }

    [Fact]
    public void UpsertNewArea_AfterExistingAreas_UntouchedEntriesByteIdentical()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Cargo", ["PCM1"]));

        string added = ",\n    {\n      \"area\": \"Cargo\",\n      \"stands\": [\"PCM1\"]\n    }";
        Assert.Equal(before.Replace(NorthEntry + "\n  ]", NorthEntry + added + "\n  ]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void RenameArea_MatchedByCompaction_RenamedInPlace()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(new ParkingAreaEdit("terminal1", new ParkingAreaState("Terminal One", ["S7", "S8B"], [], null)));

        Assert.Equal(before.Replace("\"Terminal 1\"", "\"Terminal One\"", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void AddAndRemoveAStand_ReserializesOnlyThatEntry_WithItsListsOnOneLine()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(new ParkingAreaEdit("NORTH FIELD", new ParkingAreaState("North Field", ["MTN1", "MTN3"], ["FDX"], null)));

        string north = "    {\n      \"area\": \"North Field\",\n      \"stands\": [\"MTN1\", \"MTN3\"],\n      \"airlines\": [\"FDX\"]\n    }";
        Assert.Equal(before.Replace(NorthEntry, north, StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void RemoveTheLastStand_DeletesTheEntry_OthersKept()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(Area("Terminal 1", []));

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(TerminalEntry + ",\n", "", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void RemoveTheLastArea_LeavesAnEmptyList()
    {
        string before = OakWithAreas(TerminalEntry);

        WriteAreas(Area("Terminal 1", []));

        Assert.Equal(before.Replace("[\n" + TerminalEntry + "\n  ]", "[]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void MaxAdg_SetThenCleared_AddsAndRemovesTheKey()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], adg: AirplaneDesignGroup.IV));
        string withAdg = before.Replace("\"South ramp.\"\n", "\"South ramp.\",\n      \"maxAdg\": \"IV\"\n", StringComparison.Ordinal);
        Assert.Equal(withAdg, OakText());

        WriteAreas(Area("Terminal 1", ["S7", "S8B"]));
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void Airlines_SetThenCleared_AddsAndRemovesTheKey()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], ["UAL", "SKW"]));
        string tagged = before.Replace("\"South ramp.\"\n", "\"South ramp.\",\n      \"airlines\": [\"UAL\", \"SKW\"]\n", StringComparison.Ordinal);
        Assert.Equal(tagged, OakText());

        WriteAreas(Area("Terminal 1", ["S7", "S8B"]), Area("North Field", ["MTN1", "MTN2"]));
        string north = "    {\n      \"area\": \"North Field\",\n      \"stands\": [\"MTN1\", \"MTN2\"]\n    }";
        Assert.Equal(before.Replace(NorthEntry, north, StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void SfoPlotAreaTagged_SignatureInlineEntryUntouched()
    {
        string path = Copy("sfo.json");
        string original = File.ReadAllText(path);
        const string Notes = "\"A numbered plot covers the stands named after it: Plot 9 is 9-3 to 9-9B.\"";

        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(
            _root,
            "SFO",
            "ZOA",
            new Dictionary<string, MovementAreaMark>(),
            [Area("Plot {n}", ["{n}-*"], ["UAL"])]
        );

        Assert.True(result.Written, result.Message);
        string expected = original.Replace(Notes + "\n", Notes + ",\n      \"airlines\": [\"UAL\"]\n", StringComparison.Ordinal);
        Assert.NotEqual(original, expected);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Contains("      \"stands\": [\"SIG*\"],\n", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void MarksAndAreas_WrittenTogether_InOneSave()
    {
        string path = Copy("oak.json");
        string original = File.ReadAllText(path);

        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(
            _root,
            "OAK",
            "ZOA",
            new Dictionary<string, MovementAreaMark> { ["TC"] = MovementAreaMark.MovementArea },
            [Area("Cargo", ["PCM1"])]
        );

        Assert.True(result.Written, result.Message);
        int end = LastValueEnd(original);
        string marks = ",\n  \"movementAreaTaxiways\": [\n    {\n      \"name\": \"TC\"\n    }\n  ]";
        string areas = ",\n  \"parkingAreas\": [\n    {\n      \"area\": \"Cargo\",\n      \"stands\": [\"PCM1\"]\n    }\n  ]";
        Assert.Equal(original[..end] + marks + areas + original[end..], File.ReadAllText(path));
    }

    [Fact]
    public void WrittenAreas_LoaderReadsThem_WithNoWarnings()
    {
        string path = Copy("oak.json");

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], ["SWA"], AirplaneDesignGroup.IV));

        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([path]);
        Assert.Empty(loaded.Warnings);
        ParkingAreaAlias area = Assert.Single(Assert.Single(loaded.Airports).ParkingAreas);
        Assert.Equal("TERMINAL1", area.Area);
        Assert.Equal(["S7", "S8B"], area.Stands);
        Assert.Equal(["SWA"], area.Airlines);
        Assert.Equal(AirplaneDesignGroup.IV, area.MaxAdg);
    }

    [Fact]
    public void NoSidecarYet_AreaWrite_CreatesTheFile_WithOnlyAirportIdAndParkingAreas()
    {
        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(
            _root,
            "SQL",
            "ZOA",
            new Dictionary<string, MovementAreaMark>(),
            [Area("Ramp", ["A1"])]
        );

        string path = Path.Combine(ZoaAirports, "sql.json");
        Assert.True(result.Written, result.Message);
        Assert.Equal(
            "{\n  \"airportId\": \"SQL\",\n  \"parkingAreas\": [\n    {\n      \"area\": \"Ramp\",\n      \"stands\": [\"A1\"]\n    }\n  ]\n}\n",
            File.ReadAllText(path)
        );
    }

    [Fact]
    public void CrlfFile_AreaEdits_WrittenInCrlf()
    {
        string path = Path.Combine(ZoaAirports, "oak.json");
        string entry = "    {\r\n      \"area\": \"Ramp\",\r\n      \"stands\": [\"S7\"]\r\n    }";
        File.WriteAllText(path, "{\r\n  \"airportId\": \"KOAK\",\r\n  \"parkingAreas\": [\r\n" + entry + "\r\n  ]\r\n}\r\n");

        WriteAreas(Area("Ramp", ["S7", "S8B"], adg: AirplaneDesignGroup.III), Area("Cargo", ["PCM1"]));

        string ramp = "    {\r\n      \"area\": \"Ramp\",\r\n      \"stands\": [\"S7\", \"S8B\"],\r\n      \"maxAdg\": \"III\"\r\n    }";
        string cargo = ",\r\n    {\r\n      \"area\": \"Cargo\",\r\n      \"stands\": [\"PCM1\"]\r\n    }";
        Assert.Equal("{\r\n  \"airportId\": \"KOAK\",\r\n  \"parkingAreas\": [\r\n" + ramp + cargo + "\r\n  ]\r\n}\r\n", File.ReadAllText(path));
    }

    [Fact]
    public void TouchedEntry_KeepsItsNotesAndAnUnknownExtensionKey_InTheirPlaces()
    {
        string entry =
            "    {\n      \"area\": \"Ramp\",\n      \"source\": \"airport chart\",\n      \"stands\": [\"S7\"],\n      \"notes\": \"West.\"\n    }";
        string before = OakWithAreas(entry);

        WriteAreas(Area("Ramp", ["S7", "S8B"]));

        Assert.Equal(before.Replace("[\"S7\"]", "[\"S7\", \"S8B\"]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void InvalidEntry_KeptByteForByte_AndANewAreaOfItsNameRefused()
    {
        const string Invalid = "    { \"area\": \"Bad\", \"stands\": [] }";
        string before = OakWithAreas(Invalid, TerminalEntry);

        WriteAreas(Area("Terminal 1", ["S7"]));
        string edited = OakText();
        Assert.StartsWith(before[..before.IndexOf(Invalid, StringComparison.Ordinal)] + Invalid + ",\n", edited, StringComparison.Ordinal);

        AirportSidecarWriteResult refused = WriteAreas(Area("bad", ["S8B"]));
        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, refused.Status);
        Assert.Equal(OakFile + " already has an invalid entry named 'Bad'; fix it by hand first.", refused.Message);
        Assert.Equal(edited, OakText());
    }

    [Fact]
    public void SameAreaState_Unchanged_FileNotRewritten()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(Area("Terminal 1", ["S7", "S8B"]));

        Assert.Equal(SidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void AreaEntryKeySpelledOtherwise_Refused_LeftUntouched()
    {
        string before = OakWithAreas("    { \"area\": \"Ramp\", \"Stands\": [\"S7\"] }");

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1"]));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains("Stands in parkingAreas", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void ReadParkingAreas_ShippedSfo_EntriesAsWritten()
    {
        Copy("sfo.json");

        SidecarParkingAreas read = AirportSidecarWriter.ReadParkingAreas(_root, "SFO", "ZOA", AirportSidecarCatalog.Empty);

        Assert.False(read.FromCatalog);
        Assert.Equal("src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/sfo.json", read.File);
        Assert.Equal(["Signature", "Plot {n}"], read.Target.Select(a => a.Area));
        Assert.Equal(["SIG*"], read.Target[0].Stands);
        Assert.True(read.Target[0].HasPattern);
        Assert.False(read.Target[0].UsesNumber);
        Assert.True(read.Target[1].UsesNumber);
        Assert.All(read.Target, a => Assert.False(a.Skipped));
        Assert.Empty(read.Others);
    }

    [Fact]
    public void ReadParkingAreas_InvalidEntry_ListedAsSkipped()
    {
        OakWithAreas("    { \"area\": \"Bad\", \"stands\": [\"A*B\"] }", NorthEntry);

        SidecarParkingAreas read = AirportSidecarWriter.ReadParkingAreas(_root, "OAK", "ZOA", AirportSidecarCatalog.Empty);

        Assert.True(read.Target[0].Skipped);
        Assert.Equal(["A*B"], read.Target[0].Stands);
        Assert.False(read.Target[1].Skipped);
        Assert.Equal("NORTHFIELD", read.Target[1].Alias!.Area);
        Assert.Equal(["MTN1", "MTN2"], read.Target[1].Stands);
        Assert.Equal(["FDX"], read.Target[1].Airlines);
    }

    [Fact]
    public void ReadParkingAreas_OtherFiles_InLoadOrder_WithTheirFiles()
    {
        File.WriteAllText(
            Path.Combine(ZoaAirports, "a.json"),
            "{\n  \"airportId\": \"KOAK\",\n  \"parkingAreas\": [ { \"area\": \"Alpha\", \"stands\": [\"S7\"] } ]\n}\n"
        );
        File.WriteAllText(
            Path.Combine(ZoaAirports, "b.json"),
            "{\n  \"airportId\": \"OAK\",\n  \"parkingAreas\": [ { \"area\": \"Bravo\", \"stands\": [\"S8B\"] } ]\n}\n"
        );
        File.WriteAllText(
            Path.Combine(ZoaAirports, "c.json"),
            "{\n  \"airportId\": \"OAK\",\n  \"parkingAreas\": [ { \"area\": \"Charlie\", \"stands\": [\"PCM1\"] } ]\n}\n"
        );

        SidecarParkingAreas read = AirportSidecarWriter.ReadParkingAreas(_root, "OAK", "ZOA", AirportSidecarCatalog.Empty);

        Assert.Equal("src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/c.json", read.File);
        Assert.Equal(["Charlie"], read.Target.Select(a => a.Area));
        Assert.Equal(["Alpha", "Bravo"], read.Others.Select(a => a.Area));
        Assert.Equal(
            ["src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json", "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/b.json"],
            read.Others.Select(a => a.File)
        );
    }

    [Fact]
    public void ReadParkingAreas_ShippedFll_NonGateParking()
    {
        string zma = Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZMA", "Airports");
        Directory.CreateDirectory(zma);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs", "ZMA", "Airports", "fll.json"), Path.Combine(zma, "fll.json"));

        SidecarParkingAreas read = AirportSidecarWriter.ReadParkingAreas(_root, "FLL", "ZMA", AirportSidecarCatalog.Empty);

        Assert.Equal(["1", "2", "3", "4"], read.NonGateParking.Order(StringComparer.Ordinal));
        Assert.Empty(read.Target);
    }

    [Fact]
    public void ReadParkingAreas_NotACheckout_FallsBackToTheCatalog()
    {
        File.Delete(Path.Combine(_root, "yaat.slnx"));
        var catalog = new AirportSidecarCatalog(AirportSidecarLoader.LoadFiles([Path.Combine(ShippedAirports, "sfo.json")]).Airports);

        SidecarParkingAreas read = AirportSidecarWriter.ReadParkingAreas(_root, "SFO", "ZOA", catalog);

        Assert.True(read.FromCatalog);
        Assert.Null(read.File);
        Assert.Equal(["SIGNATURE", "PLOT{N}"], read.Target.Select(a => a.Area));
        Assert.All(read.Target, a => Assert.NotNull(a.Alias));
    }

    private static ParkingAreaEdit Area(string name, string[] stands, string[]? airlines = null, AirplaneDesignGroup? adg = null) =>
        new(name, new ParkingAreaState(name, stands, airlines ?? [], adg));

    private static int LastValueEnd(string original) => original.TrimEnd()[..^1].TrimEnd().Length;

    private string OakText() => File.ReadAllText(Path.Combine(ZoaAirports, "oak.json"));

    // The shipped oak.json with a parkingAreas list of the given entries appended, written as the target.
    private string OakWithAreas(params string[] entries)
    {
        string original = File.ReadAllText(Path.Combine(ShippedAirports, "oak.json"));
        int end = LastValueEnd(original);
        string text = original[..end] + ",\n  \"parkingAreas\": [\n" + string.Join(",\n", entries) + "\n  ]" + original[end..];
        File.WriteAllText(Path.Combine(ZoaAirports, "oak.json"), text);
        return text;
    }

    private AirportSidecarWriteResult WriteAreas(params ParkingAreaEdit[] edits) =>
        AirportSidecarWriter.WriteSidecar(_root, "OAK", "ZOA", new Dictionary<string, MovementAreaMark>(), edits);

    private string Copy(string fileName)
    {
        string path = Path.Combine(ZoaAirports, fileName);
        File.Copy(Path.Combine(ShippedAirports, fileName), path);
        return path;
    }

    private AirportSidecarWriteResult Write(string? airport, string? artcc, params (string Name, MovementAreaMark Mark)[] marks) =>
        AirportSidecarWriter.WriteMovementMarks(_root, airport, artcc, marks.ToDictionary(m => m.Name, m => m.Mark));
}
