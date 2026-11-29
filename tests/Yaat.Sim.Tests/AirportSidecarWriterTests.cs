using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;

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

    private string Copy(string fileName)
    {
        string path = Path.Combine(ZoaAirports, fileName);
        File.Copy(Path.Combine(ShippedAirports, fileName), path);
        return path;
    }

    private AirportSidecarWriteResult Write(string? airport, string? artcc, params (string Name, MovementAreaMark Mark)[] marks) =>
        AirportSidecarWriter.WriteMovementMarks(_root, airport, artcc, marks.ToDictionary(m => m.Name, m => m.Mark));
}
