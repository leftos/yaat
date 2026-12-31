using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring.Gates;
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
    public void ClimbOuts_AreKeptWhenTheFileIsRewritten()
    {
        const string climbOuts = "  \"climbOuts\": [ { \"runway\": \"28R\", \"heading\": 280, \"altitude\": 3000, \"notes\": \"SOP 4.2\" } ]";
        string path = Path.Combine(ZoaAirports, "oak.json");
        File.WriteAllText(path, "{\n  \"airportId\": \"KOAK\",\n" + climbOuts + "\n}\n");

        AirportSidecarWriteResult result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        Assert.True(result.Written, result.Message);
        Assert.Contains(climbOuts, File.ReadAllText(path), StringComparison.Ordinal);
        AirportSidecar oak = Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports);
        Assert.Equal([new ClimbOutInstruction("28R", 280, 3000, "SOP 4.2")], oak.ClimbOuts);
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
        Assert.Equal(AirportSidecarWriter.NotACheckoutMessage, result.Message);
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
    public void HelipadsKeySpelledOtherwise_Refused_LeftUntouched()
    {
        string path = Path.Combine(ZoaAirports, "sql.json");
        const string Text = "{\n  \"airportId\": \"KSQL\",\n  \"Helipads\": [\"H1\"]\n}\n";
        File.WriteAllText(path, Text);

        AirportSidecarWriteResult result = WriteHelipads("SQL", ("H2", true));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains("Helipads", result.Message, StringComparison.Ordinal);
        Assert.Contains("helipads", result.Message, StringComparison.Ordinal);
        Assert.Equal(Text, File.ReadAllText(path));
    }

    [Fact]
    public void HelipadsWithANonStringElement_Refused_LeftUntouched()
    {
        string path = Path.Combine(ZoaAirports, "sql.json");
        const string Text = "{\n  \"airportId\": \"KSQL\",\n  \"helipads\": [\"H1\", 2]\n}\n";
        File.WriteAllText(path, Text);

        AirportSidecarWriteResult result = WriteHelipads("SQL", ("H2", true));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains(
            "has a helipads value that is not a list of names; it was left untouched. Fix it by hand, then write again.",
            result.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(Text, File.ReadAllText(path));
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

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1", "PCM2"], [], null));

        Assert.True(result.Written, result.Message);
        int end = LastValueEnd(original);
        string appended = ",\n  \"parkingAreas\": [\n    {\n      \"area\": \"Cargo\",\n      \"stands\": [\"PCM1\", \"PCM2\"]\n    }\n  ]";
        Assert.Equal(original[..end] + appended + original[end..], File.ReadAllText(path));
    }

    [Fact]
    public void UpsertNewArea_AfterExistingAreas_UntouchedEntriesByteIdentical()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Cargo", ["PCM1"], [], null));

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

        AirportSidecarWriteResult result = WriteAreas(Area("Terminal 1", [], [], null));

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(TerminalEntry + ",\n", "", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void RemoveTheLastArea_LeavesAnEmptyList()
    {
        string before = OakWithAreas(TerminalEntry);

        WriteAreas(Area("Terminal 1", [], [], null));

        Assert.Equal(before.Replace("[\n" + TerminalEntry + "\n  ]", "[]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void MaxAdg_SetThenCleared_AddsAndRemovesTheKey()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], [], AirplaneDesignGroup.IV));
        string withAdg = before.Replace("\"South ramp.\"\n", "\"South ramp.\",\n      \"maxAdg\": \"IV\"\n", StringComparison.Ordinal);
        Assert.Equal(withAdg, OakText());

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], [], null));
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void Airlines_SetThenCleared_AddsAndRemovesTheKey()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], ["UAL", "SKW"], null));
        string tagged = before.Replace("\"South ramp.\"\n", "\"South ramp.\",\n      \"airlines\": [\"UAL\", \"SKW\"]\n", StringComparison.Ordinal);
        Assert.Equal(tagged, OakText());

        WriteAreas(Area("Terminal 1", ["S7", "S8B"], [], null), Area("North Field", ["MTN1", "MTN2"], [], null));
        string north = "    {\n      \"area\": \"North Field\",\n      \"stands\": [\"MTN1\", \"MTN2\"]\n    }";
        Assert.Equal(before.Replace(NorthEntry, north, StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void SfoPlotAreaTagged_SignatureInlineEntryUntouched()
    {
        string shipped = File.ReadAllText(Path.Combine(ShippedAirports, "sfo.json"));
        string signature = EntryText(shipped, "Signature");
        string reformatted = signature.Replace("\"stands\": [\"SIG*\"],", "\"stands\": [\n          \"SIG*\"\n    ],", StringComparison.Ordinal);
        Assert.NotEqual(signature, reformatted);
        string original = shipped.Replace(signature, reformatted, StringComparison.Ordinal);
        string path = Path.Combine(ZoaAirports, "sfo.json");
        File.WriteAllText(path, original);
        const string Notes = "\"A numbered plot covers the stands named after it: Plot 9 is 9-3 to 9-9B.\"";

        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(
            _root,
            "SFO",
            "ZOA",
            new AirportSidecarEdits(
                new Dictionary<string, MovementAreaMark>(),
                [Area("Plot {n}", ["{n}-*"], ["UAL"], null)],
                [],
                new Dictionary<string, bool>()
            )
        );

        Assert.True(result.Written, result.Message);
        string written = File.ReadAllText(path);
        Assert.Equal(reformatted, EntryText(written, "Signature"));
        string expected = original.Replace(Notes + "\n", Notes + ",\n      \"airlines\": [\"UAL\"]\n", StringComparison.Ordinal);
        Assert.NotEqual(original, expected);
        Assert.Equal(expected, written);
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
            new AirportSidecarEdits(
                new Dictionary<string, MovementAreaMark> { ["TC"] = MovementAreaMark.MovementArea },
                [Area("Cargo", ["PCM1"], [], null)],
                [],
                new Dictionary<string, bool>()
            )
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
            new AirportSidecarEdits(new Dictionary<string, MovementAreaMark>(), [Area("Ramp", ["A1"], [], null)], [], new Dictionary<string, bool>())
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

        WriteAreas(Area("Ramp", ["S7", "S8B"], [], AirplaneDesignGroup.III), Area("Cargo", ["PCM1"], [], null));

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

        WriteAreas(Area("Ramp", ["S7", "S8B"], [], null));

        Assert.Equal(before.Replace("[\"S7\"]", "[\"S7\", \"S8B\"]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void InvalidEntry_KeptByteForByte_AndANewAreaOfItsNameRefused()
    {
        const string Invalid = "    { \"area\": \"Bad\", \"stands\": [] }";
        string before = OakWithAreas(Invalid, TerminalEntry);

        WriteAreas(Area("Terminal 1", ["S7"], [], null));
        string edited = OakText();
        Assert.StartsWith(before[..before.IndexOf(Invalid, StringComparison.Ordinal)] + Invalid + ",\n", edited, StringComparison.Ordinal);

        AirportSidecarWriteResult refused = WriteAreas(Area("bad", ["S8B"], [], null));
        Assert.Equal(SidecarWriteStatus.RefusedEdit, refused.Status);
        Assert.Equal(GateAreaRules.InvalidEntryRefusal(OakFile, "Bad"), refused.Message);
        Assert.Equal(edited, OakText());
    }

    [Fact]
    public void NewArea_NamedLikeALiveEntry_IsRefused()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(new ParkingAreaEdit(null, new ParkingAreaState("Terminal 1", ["PCM1"], [], null)));

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal(GateAreaRules.AreaExistsRefusal("Terminal 1", OakFile), result.Message);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void NewArea_WithANewName_IsAdded()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(new ParkingAreaEdit(null, new ParkingAreaState("Gates 90s", ["PCM1"], [], null)));

        string added = ",\n    {\n      \"area\": \"Gates 90s\",\n      \"stands\": [\"PCM1\"]\n    }";
        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(NorthEntry + "\n  ]", NorthEntry + added + "\n  ]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void RenameOntoAnotherArea_RefusedFileUntouched()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(
            new ParkingAreaEdit("Terminal 1", new ParkingAreaState("North Field", ["S7", "S8B"], [], null))
        );

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal(GateAreaRules.AreaExistsRefusal("North Field", OakFile), result.Message);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void EmptiedNewArea_NamedLikeAnExistingArea_DoesNotDeleteIt()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(new ParkingAreaEdit(null, new ParkingAreaState("Terminal 1", [], [], null)));

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal(GateAreaRules.AreaExistsRefusal("Terminal 1", OakFile), result.Message);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void EditOfAValidArea_SharingAnInvalidEntrysName_IsWritten()
    {
        const string Invalid = "    { \"area\": \"Terminal 1\", \"stands\": [] }";
        string before = OakWithAreas(Invalid, TerminalEntry);

        AirportSidecarWriteResult result = WriteAreas(Area("Terminal 1", ["S7"], [], null));

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace("[\"S7\", \"S8B\"]", "[\"S7\"]", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void EmptyAreaName_Refused_FileUntouched()
    {
        string before = OakWithAreas(TerminalEntry);

        AirportSidecarWriteResult result = WriteAreas(Area("  ", ["PCM1"], [], null));

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal("An area needs a name.", result.Message);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void ParkingAreasNotAList_WithAreaEdits_RefusedAsUnreadable_FileUntouched()
    {
        string before = OakWith(",\n  \"parkingAreas\": { \"area\": \"Ramp\" }");

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1"], [], null));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Equal(
            OakFile + " has a parkingAreas value that is not a list; it was left untouched. Fix it by hand, then write again.",
            result.Message
        );
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void ParkingAreasKeySpelledOtherwise_WithAreaEdits_Refused_FileUntouched()
    {
        string before = OakWith(",\n  \"ParkingAreas\": [\n" + TerminalEntry + "\n  ]");

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1"], [], null));

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains("ParkingAreas", result.Message, StringComparison.Ordinal);
        Assert.Contains("parkingAreas", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void RemoveTheMiddleOfThreeAreas_FirstAndThirdKept_WithTheSeparatorBeforeTheThird()
    {
        const string Cargo = "    { \"area\": \"Cargo\", \"stands\": [\"PCM1\"] }";
        string before = OakWith(",\n  \"parkingAreas\": [\n" + TerminalEntry + ",\n" + NorthEntry + " ,\n\n" + Cargo + "\n  ]");

        AirportSidecarWriteResult result = WriteAreas(Area("North Field", [], [], null));

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(",\n" + NorthEntry + " ,\n\n", " ,\n\n", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void PairWithLoader_ShippedSfo_EveryEntryPaired()
    {
        string path = Path.Combine(ShippedAirports, "sfo.json");
        List<JsonNode?> entries = ShippedAreaNodes(path);
        IReadOnlyList<ParkingAreaAlias> loaded = Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports).ParkingAreas;

        (ParkingAreaAlias?[] aliases, bool matched) = AirportSidecarWriter.PairWithLoader(entries, loaded);

        Assert.True(matched);
        Assert.Equal<ParkingAreaAlias?>(loaded, aliases);
    }

    [Fact]
    public void PairWithLoader_AnAreaNoEntryMatches_IsAMismatch()
    {
        string path = Path.Combine(ShippedAirports, "sfo.json");
        List<JsonNode?> entries = ShippedAreaNodes(path);
        IReadOnlyList<ParkingAreaAlias> loaded = Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports).ParkingAreas;
        entries.RemoveAt(entries.Count - 1);

        (ParkingAreaAlias?[] aliases, bool matched) = AirportSidecarWriter.PairWithLoader(entries, loaded);

        Assert.False(matched);
        Assert.Equal<ParkingAreaAlias?>(loaded.Take(entries.Count), aliases);
    }

    [Fact]
    public void AreaEdit_OnAFileTheLoaderRejects_IsRefusedFileUntouched()
    {
        string before = OakWithAreas("    { \"area\": \"Terminal 1\", \"stands\": [\"S7\", \"S8B\"], \"maxAdg\": 4 }");

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1"], [], null));

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal(GateAreaRules.LoaderMismatchRefusal(OakFile), result.Message);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void SameAreaState_Unchanged_FileNotRewritten()
    {
        string before = OakWithAreas(TerminalEntry, NorthEntry);

        AirportSidecarWriteResult result = WriteAreas(Area("Terminal 1", ["S7", "S8B"], [], null));

        Assert.Equal(SidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void AreaEntryKeySpelledOtherwise_Refused_LeftUntouched()
    {
        string before = OakWithAreas("    { \"area\": \"Ramp\", \"Stands\": [\"S7\"] }");

        AirportSidecarWriteResult result = WriteAreas(Area("Cargo", ["PCM1"], [], null));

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

    [Fact]
    public void MarkOneTaxiway_ShippedOak_KeepsPushbackAtDiscretionStands()
    {
        string path = Copy("oak.json");
        IReadOnlyList<string> shipped = PushbackStandsOf(path);

        AirportSidecarWriteResult result = Write("OAK", "ZOA", ("TC", MovementAreaMark.MovementArea));

        Assert.True(result.Written, result.Message);
        Assert.NotEmpty(shipped);
        Assert.Equal(shipped, PushbackStandsOf(path));
    }

    private static IReadOnlyList<string> PushbackStandsOf(string path) =>
        Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports).PushbackAtDiscretionStands;

    private const string SuppressEntry =
        "    { \"apex\": [-122.2, 37.7], \"taxiways\": [\"A\", \"B\"], \"bearings\": [0, 90], \"suppress\": true, \"note\": \"Kept.\" }";

    private const string RadiusEntry =
        "    {\n      \"apex\": [-122.21, 37.71],\n      \"taxiways\": [\"C\", \"D\"],\n"
        + "      \"bearings\": [10, 200],\n      \"radiusFt\": 80\n    }";

    private const string ForceEntry = "    { \"apex\": [-122.22, 37.72], \"taxiways\": [\"E\", \"F\"], \"bearings\": [45, 135], \"force\": true }";

    private const string NewSuppressText =
        "[\n    {\n      \"apex\": [-122.2, 37.7],\n      \"taxiways\": [\"A\", \"B\"],\n"
        + "      \"bearings\": [0, 90],\n      \"suppress\": true\n    }\n  ]";

    private static readonly CornerFilletOverride SuppressCorner = Corner(37.7, -122.2, "A", "B", 0, 90) with { Suppress = true };

    private static readonly CornerFilletOverride RadiusCorner = Corner(37.71, -122.21, "C", "D", 10, 200) with { RadiusFt = 80 };

    private static readonly CornerFilletOverride ForceCorner = Corner(37.72, -122.22, "E", "F", 45, 135) with { Force = true };

    [Fact]
    public void CornerFillets_NewSection_IntoAnExistingFile()
    {
        string path = Copy("oak.json");
        string original = File.ReadAllText(path);

        AirportSidecarWriteResult result = WriteFillets([], [SuppressCorner]);

        Assert.True(result.Written, result.Message);
        int end = LastValueEnd(original);
        Assert.Equal(original[..end] + ",\n  \"cornerFillets\": " + NewSuppressText + original[end..], File.ReadAllText(path));
    }

    [Fact]
    public void CornerFillets_IntoANewFile()
    {
        AirportSidecarWriteResult result = AirportSidecarWriter.WriteSidecar(_root, "SQL", "ZOA", FilletEdits([], [SuppressCorner]));

        Assert.True(result.Written, result.Message);
        string path = Path.Combine(ZoaAirports, "sql.json");
        Assert.Equal("{\n  \"airportId\": \"SQL\",\n  \"cornerFillets\": " + NewSuppressText + "\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void CornerFillets_UntouchedEntriesKeepTheirBytes()
    {
        string before = OakWithFillets(SuppressEntry, RadiusEntry);

        AirportSidecarWriteResult result = WriteFillets([SuppressCorner, RadiusCorner], [SuppressCorner, RadiusCorner, ForceCorner]);

        Assert.True(result.Written, result.Message);
        string after = OakText();
        Assert.StartsWith(before[..(before.IndexOf(RadiusEntry, StringComparison.Ordinal) + RadiusEntry.Length)], after, StringComparison.Ordinal);
        Assert.Equal([SuppressCorner, RadiusCorner, ForceCorner], LoadedFillets());
    }

    [Fact]
    public void CornerFillets_ChangedEntryRewrittenInPlace()
    {
        string before = OakWithFillets(SuppressEntry, RadiusEntry);
        CornerFilletOverride changed = SuppressCorner with { Suppress = false, RadiusFt = 60 };

        AirportSidecarWriteResult result = WriteFillets([SuppressCorner, RadiusCorner], [changed, RadiusCorner]);

        Assert.True(result.Written, result.Message);
        string rewritten =
            "    {\n      \"apex\": [-122.2, 37.7],\n      \"taxiways\": [\"A\", \"B\"],\n      \"bearings\": [0, 90],\n"
            + "      \"note\": \"Kept.\",\n      \"radiusFt\": 60\n    }";
        Assert.Equal(before.Replace(SuppressEntry, rewritten, StringComparison.Ordinal), OakText());
        Assert.Equal([changed, RadiusCorner], LoadedFillets());
    }

    [Fact]
    public void CornerFillets_RemovedEntryDeleted()
    {
        string before = OakWithFillets(SuppressEntry, RadiusEntry, ForceEntry);

        AirportSidecarWriteResult result = WriteFillets([SuppressCorner, RadiusCorner, ForceCorner], [SuppressCorner, ForceCorner]);

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(RadiusEntry + ",\n", "", StringComparison.Ordinal), OakText());
    }

    [Fact]
    public void CornerFillets_AllDefaultEntryRemoved()
    {
        string before = OakWithFillets(SuppressEntry, RadiusEntry);
        CornerFilletOverride cleared = RadiusCorner with { RadiusFt = null };

        AirportSidecarWriteResult result = WriteFillets([SuppressCorner, RadiusCorner], [SuppressCorner, cleared]);

        Assert.True(result.Written, result.Message);
        Assert.Equal(before.Replace(",\n" + RadiusEntry, "", StringComparison.Ordinal), OakText());
        Assert.Equal([SuppressCorner], LoadedFillets());
    }

    [Fact]
    public void CornerFillets_RoundTripThroughTheLoader()
    {
        string path = Copy("oak.json");
        CornerFilletOverride pinned = Corner(37.7123456789, -122.2234567891, "TC", "W", 12.345678, 271.5) with
        {
            RadiusFt = 75.5,
            Force = true,
            TangentAFt = 40,
            TangentBFt = 55.25,
        };

        AirportSidecarWriteResult result = WriteFillets([], [pinned, SuppressCorner]);

        Assert.True(result.Written, result.Message);
        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([path]);
        Assert.Empty(loaded.Warnings);
        Assert.Equal([pinned, SuppressCorner], Assert.Single(loaded.Airports).CornerFillets);
    }

    [Fact]
    public void CornerFillets_NonListValueLeftUntouchedAndRefused()
    {
        string before = OakWith(",\n  \"cornerFillets\": { \"apex\": [-122.2, 37.7] }");

        AirportSidecarWriteResult result = WriteFillets([], [SuppressCorner]);

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Equal(
            OakFile + " has a cornerFillets value that is not a list; it was left untouched. Fix it by hand, then write again.",
            result.Message
        );
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void ReadCornerFillets_ReadsWhatWasWritten()
    {
        Copy("oak.json");
        WriteFillets([], [RadiusCorner, ForceCorner]);

        CornerFilletOverrides? read = AirportSidecarWriter.ReadCornerFillets(_root, "OAK", "ZOA");

        Assert.NotNull(read);
        Assert.Equal([RadiusCorner, ForceCorner], read.Entries);
        Assert.Empty(AirportSidecarWriter.ReadCornerFillets(_root, "SQL", "ZOA")!.Entries);
        Assert.Null(AirportSidecarWriter.ReadCornerFillets(Path.Combine(_root, "missing"), "OAK", "ZOA"));
    }

    [Fact]
    public void Between_NewAllDefaultDraftEntry_ProducesNoEdit()
    {
        CornerFilletOverride bare = Corner(37.73, -122.23, "G", "H", 5, 95);

        Assert.Empty(CornerFilletEdit.Between([], [bare]));
        Assert.Empty(CornerFilletEdit.Between([RadiusCorner], [RadiusCorner, bare]));
        Assert.Equal([new CornerFilletEdit(RadiusCorner, null)], CornerFilletEdit.Between([RadiusCorner], [RadiusCorner with { RadiusFt = null }]));
        Assert.Throws<ArgumentException>(() => new CornerFilletEdit(null, null));
    }

    [Fact]
    public void CornerFillets_LoaderSkippedEntries_KeptUntouchedAndNeverMatched()
    {
        string[] skipped =
        [
            "    { \"apex\": [-122.2, 37.7], \"taxiways\": [\"A\", \"B\"], \"bearings\": [0, 90], \"suppress\": true, \"foo\": 1 }",
            "    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"radiusFt\": 0 }",
            "    { \"apex\": [-122.22, 37.72], \"taxiways\": [\"E\", \"F\"], \"bearings\": [45, 400], \"force\": true }",
            "    { \"apex\": [-122.23, 37.73], \"taxiways\": [\"G\", \" \"], \"bearings\": [5, 95], \"suppress\": true }",
        ];
        string before = OakWithFillets(skipped);
        CornerFilletOverride[] keys =
        [
            SuppressCorner,
            RadiusCorner with
            {
                RadiusFt = 0,
            },
            Corner(37.72, -122.22, "E", "F", 45, 400) with
            {
                Force = true,
            },
            Corner(37.73, -122.23, "G", "", 5, 95) with
            {
                Suppress = true,
            },
        ];
        CornerFilletOverride changed = SuppressCorner with { Suppress = false, RadiusFt = 60 };

        AirportSidecarWriteResult result = WriteFillets(keys, [changed]);

        Assert.True(result.Written, result.Message);
        string after = OakText();
        string lastSkipped = skipped[^1];
        Assert.StartsWith(before[..(before.IndexOf(lastSkipped, StringComparison.Ordinal) + lastSkipped.Length)], after, StringComparison.Ordinal);
        Assert.Equal(5, JsonNode.Parse(after)!["cornerFillets"]!.AsArray().Count);
        Assert.Equal([changed], Assert.Single(AirportSidecarLoader.LoadFiles([Path.Combine(ZoaAirports, "oak.json")]).Airports).CornerFillets);
    }

    [Theory]
    [InlineData("    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"radiusFt\": \"80\" }")]
    [InlineData("    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"suppress\": \"yes\" }")]
    [InlineData("    5")]
    public void CornerFillets_EntryTheLoaderCannotRead_RefusedAsUnreadable_FileUntouched(string entry)
    {
        string before = OakWithFillets(entry);

        AirportSidecarWriteResult result = WriteFillets([], [SuppressCorner]);

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.StartsWith(OakFile + ": ", result.Message, StringComparison.Ordinal);
        Assert.Contains(" 1 of cornerFillets (", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void CornerFillets_NullAndProblemEntries_KeptAndNeverMatched()
    {
        const string Problem = "    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"radiusFt\": 0 }";
        string before = OakWithFillets("    null", Problem);

        AirportSidecarWriteResult result = WriteFillets([RadiusCorner with { RadiusFt = 0 }], [RadiusCorner]);

        Assert.True(result.Written, result.Message);
        string after = OakText();
        Assert.StartsWith(before[..(before.IndexOf(Problem, StringComparison.Ordinal) + Problem.Length)], after, StringComparison.Ordinal);
        Assert.Equal(3, JsonNode.Parse(after)!["cornerFillets"]!.AsArray().Count);
    }

    [Fact]
    public void CornerFillets_HalfPinned_Refused()
    {
        string path = Copy("oak.json");
        string before = File.ReadAllText(path);

        AirportSidecarWriteResult result = WriteFillets([], [SuppressCorner with { Suppress = false, TangentAFt = 30 }]);

        Assert.Equal(SidecarWriteStatus.RefusedEdit, result.Status);
        Assert.Equal("The corner of A and B pins one tangent only; a sidecar entry pins both or neither.", result.Message);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void CornerFillets_MisspelledEntryKey_Refused()
    {
        string before = OakWithFillets("    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"RadiusFt\": 80 }");

        AirportSidecarWriteResult result = WriteFillets([], [SuppressCorner]);

        Assert.Equal(SidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.Contains("RadiusFt in cornerFillets", result.Message, StringComparison.Ordinal);
        Assert.Contains("radiusFt", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, OakText());
    }

    [Fact]
    public void CornerFillets_DuplicateEntries_LastRewrittenEarlierDeleted()
    {
        const string Earlier = "    { \"apex\": [-122.21, 37.71], \"taxiways\": [\"C\", \"D\"], \"bearings\": [10, 200], \"radiusFt\": 50 }";
        string before = OakWithFillets(Earlier, RadiusEntry);
        CornerFilletOverride changed = RadiusCorner with { RadiusFt = 60 };

        AirportSidecarWriteResult result = WriteFillets([RadiusCorner], [changed]);

        Assert.True(result.Written, result.Message);
        string rewritten = RadiusEntry.Replace("80", "60", StringComparison.Ordinal);
        Assert.Equal(before.Replace(Earlier + ",\n" + RadiusEntry, rewritten, StringComparison.Ordinal), OakText());
        Assert.Equal([changed], LoadedFillets());
    }

    [Fact]
    public void CornerFillets_SwappedTaxiwayOrder_KeepsTheFilesOrder()
    {
        string before = OakWithFillets(
            "    { \"apex\": [-122.2, 37.7], \"taxiways\": [\"B\", \"A\"], \"bearings\": [90, 0], \"tangentFt\": [10, 20] }"
        );
        CornerFilletOverride inFile = Corner(37.7, -122.2, "B", "A", 90, 0) with { TangentAFt = 10, TangentBFt = 20 };
        CornerFilletOverride draft = Corner(37.7, -122.2, "A", "B", 0, 90) with { TangentAFt = 25, TangentBFt = 10 };

        AirportSidecarWriteResult result = WriteFillets([inFile], [draft]);

        Assert.True(result.Written, result.Message);
        Assert.Contains(
            "    {\n      \"apex\": [-122.2, 37.7],\n      \"taxiways\": [\"B\", \"A\"],\n"
                + "      \"bearings\": [90, 0],\n      \"tangentFt\": [10, 25]\n    }",
            OakText(),
            StringComparison.Ordinal
        );
        Assert.NotEqual(before, OakText());
        Assert.Equal([inFile with { TangentBFt = 25 }], LoadedFillets());
    }

    private static CornerFilletOverride Corner(double lat, double lon, string a, string b, double bearingA, double bearingB) =>
        new(lat, lon, a, b, bearingA, bearingB, Suppress: false, RadiusFt: null, Force: false, TangentAFt: null, TangentBFt: null);

    private static AirportSidecarEdits FilletEdits(CornerFilletOverride[] baseline, CornerFilletOverride[] draft) =>
        new(new Dictionary<string, MovementAreaMark>(), [], CornerFilletEdit.Between(baseline, draft), new Dictionary<string, bool>());

    private AirportSidecarWriteResult WriteFillets(CornerFilletOverride[] baseline, CornerFilletOverride[] draft) =>
        AirportSidecarWriter.WriteSidecar(_root, "OAK", "ZOA", FilletEdits(baseline, draft));

    // The shipped oak.json with a cornerFillets list of the given entries appended, written as the target.
    private string OakWithFillets(params string[] entries) => OakWith(",\n  \"cornerFillets\": [\n" + string.Join(",\n", entries) + "\n  ]");

    private IReadOnlyList<CornerFilletOverride> LoadedFillets()
    {
        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([Path.Combine(ZoaAirports, "oak.json")]);
        Assert.Empty(loaded.Warnings);
        return Assert.Single(loaded.Airports).CornerFillets;
    }

    [Fact]
    public void Helipads_FlagThenUnflag_EditsOnlyTheHelipadsKey()
    {
        string path = Copy("oak.json");
        string original = File.ReadAllText(path);
        int lastValueEnd = LastValueEnd(original);

        AirportSidecarWriteResult flagged = WriteHelipads("OAK", ("d10", true));

        Assert.True(flagged.Written, flagged.Message);
        Assert.Equal(original[..lastValueEnd] + ",\n  \"helipads\": [\"D10\"]" + original[lastValueEnd..], File.ReadAllText(path));

        AirportSidecarWriteResult unflagged = WriteHelipads("OAK", ("D10", false));

        Assert.True(unflagged.Written, unflagged.Message);
        Assert.Equal(original[..lastValueEnd] + ",\n  \"helipads\": []" + original[lastValueEnd..], File.ReadAllText(path));
    }

    [Fact]
    public void NoSidecarYet_HelipadWrite_CreatesTheFile_WithOnlyAirportIdAndHelipads()
    {
        AirportSidecarWriteResult result = WriteHelipads("SQL", ("H1", true));

        string path = Path.Combine(ZoaAirports, "sql.json");
        Assert.True(result.Written, result.Message);
        Assert.Equal("{\n  \"airportId\": \"SQL\",\n  \"helipads\": [\"H1\"]\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void WrittenHelipads_LoaderReadsThem_WithNoWarnings()
    {
        string path = Copy("oak.json");

        WriteHelipads("OAK", ("H2", true), ("h1", true));

        AirportSidecarLoadResult loaded = AirportSidecarLoader.LoadFiles([path]);
        Assert.Empty(loaded.Warnings);
        Assert.Equal(["H1", "H2"], Assert.Single(loaded.Airports).Helipads);
        IReadOnlySet<string>? read = AirportSidecarWriter.ReadHelipads(_root, "OAK", "ZOA");
        Assert.NotNull(read);
        Assert.Equal(["H1", "H2"], read.Order(StringComparer.Ordinal));
    }

    private static ParkingAreaEdit Area(string name, string[] stands, string[] airlines, AirplaneDesignGroup? adg) =>
        new(name, new ParkingAreaState(name, stands, airlines, adg));

    private static int LastValueEnd(string original) => original.TrimEnd()[..^1].TrimEnd().Length;

    private string OakText() => File.ReadAllText(Path.Combine(ZoaAirports, "oak.json"));

    // The shipped oak.json with a parkingAreas list of the given entries appended, written as the target.
    private string OakWithAreas(params string[] entries) => OakWith(",\n  \"parkingAreas\": [\n" + string.Join(",\n", entries) + "\n  ]");

    // The shipped oak.json with the text appended after its last value, written as the target.
    private string OakWith(string appended)
    {
        string original = File.ReadAllText(Path.Combine(ShippedAirports, "oak.json"));
        int end = LastValueEnd(original);
        string text = original[..end] + appended + original[end..];
        File.WriteAllText(Path.Combine(ZoaAirports, "oak.json"), text);
        return text;
    }

    // The text of the area's parkingAreas entry, from its opening brace to its closing brace.
    private static string EntryText(string text, string area)
    {
        int at = text.IndexOf($"\"area\": \"{area}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"no entry for {area}");
        int start = text.LastIndexOf('{', at);
        return text[start..(text.IndexOf('}', at) + 1)];
    }

    private static List<JsonNode?> ShippedAreaNodes(string path) => [.. JsonNode.Parse(File.ReadAllText(path))!["parkingAreas"]!.AsArray()];

    private AirportSidecarWriteResult WriteAreas(params ParkingAreaEdit[] edits) =>
        AirportSidecarWriter.WriteSidecar(
            _root,
            "OAK",
            "ZOA",
            new AirportSidecarEdits(new Dictionary<string, MovementAreaMark>(), edits, [], new Dictionary<string, bool>())
        );

    private AirportSidecarWriteResult WriteHelipads(string airport, params (string Name, bool Listed)[] flags) =>
        AirportSidecarWriter.WriteSidecar(
            _root,
            airport,
            "ZOA",
            new AirportSidecarEdits(new Dictionary<string, MovementAreaMark>(), [], [], flags.ToDictionary(f => f.Name, f => f.Listed))
        );

    private string Copy(string fileName)
    {
        string path = Path.Combine(ZoaAirports, fileName);
        File.Copy(Path.Combine(ShippedAirports, fileName), path);
        return path;
    }

    private AirportSidecarWriteResult Write(string? airport, string? artcc, params (string Name, MovementAreaMark Mark)[] marks) =>
        AirportSidecarWriter.WriteMovementMarks(_root, airport, artcc, marks.ToDictionary(m => m.Name, m => m.Mark));
}
