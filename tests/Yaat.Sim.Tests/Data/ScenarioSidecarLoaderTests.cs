using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data;

public sealed class ScenarioSidecarLoaderTests
{
    [Fact]
    public void Find_ReturnsParsedRunways()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["D28L", "A28R", "30"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            ActiveRunway[] expected = [new("28L", ActiveRunwayUse.Departure), new("28R", ActiveRunwayUse.Arrival), new("30", ActiveRunwayUse.Both)];
            Assert.Equal(expected, sidecar!.ActiveRunways!.For("OAK"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadAll_ShippedArtccs_HasNoWarnings()
    {
        string shipped = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");
        Assert.True(Directory.Exists(shipped), $"{shipped} is missing from the test output");

        ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(shipped);

        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Find_MatchesIdCaseInsensitively()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "OAK.json", """{ "activeRunways": { "OAK": ["28L"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("zoa", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal("28L", Assert.Single(sidecar!.ActiveRunways!.For("OAK")).Designator);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Find_KeysIcaoAndMixedCaseToTheSameAirport()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "kOaK": ["28L"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal("28L", Assert.Single(sidecar!.ActiveRunways!.For("OAK")).Designator);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingScenariosFolder_FindsNothing()
    {
        string root = NewRoot();
        Directory.CreateDirectory(Path.Combine(root, "ZOA", "CustomFixes"));

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Null(result.Find("ZOA", "oak"));
            Assert.Empty(result.Warnings);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MalformedJson_IsSkippedAndOthersLoad()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "broken.json", """{ "activeRunways": """);
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["28L"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Null(result.Find("ZOA", "broken"));
            Assert.NotNull(result.Find("ZOA", "oak"));
            Assert.Contains(
                result.Warnings,
                w => w.Contains("broken.json", StringComparison.Ordinal) && w.Contains("could not be read or parsed", StringComparison.Ordinal)
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FileOfNull_IsSkippedWithAWarning()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "nothing.json", "null");
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["28L"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Null(result.Find("ZOA", "nothing"));
            Assert.NotNull(result.Find("ZOA", "oak"));
            Assert.Contains(
                result.Warnings,
                w => w.Contains("nothing.json", StringComparison.Ordinal) && w.Contains("deserialized to null", StringComparison.Ordinal)
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "studentLowestPosition": "GND" }""")]
    [InlineData("""{ "activeRunways": null, "studentLowestPosition": "GND" }""")]
    public void NoActiveRunwaysKey_LeavesActiveRunwaysNull(string json)
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", json);

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Null(sidecar!.ActiveRunways);
            Assert.Null(sidecar.ActiveRunwayTokens);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmptyList_KeptInTokens_RuntimeHasNoRunways()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": [] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar sidecar = result.Find("ZOA", "oak")!;
            KeyValuePair<string, IReadOnlyList<string>> oak = Assert.Single(sidecar.ActiveRunwayTokens!);
            Assert.Equal("OAK", oak.Key);
            Assert.Empty(oak.Value);
            Assert.NotNull(sidecar.ActiveRunways);
            Assert.Empty(sidecar.ActiveRunways.For("OAK"));
            Assert.Equal(ActiveRunways.Empty, sidecar.ActiveRunways);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("OAK", "28l", "28l")]
    [InlineData("KOAK", "28L", "KOAK")]
    public void ActiveRunwayTokens_NotCanonical_Throws(string airport, string token, string named)
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [airport] = [token] };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new ScenarioSidecar { ActiveRunwayTokens = tokens });

        Assert.Contains("not canonical", ex.Message, StringComparison.Ordinal);
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveRunwayTokens_BadToken_Throws()
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = ["XYZ"] };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new ScenarioSidecar { ActiveRunwayTokens = tokens });

        Assert.Contains("XYZ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveRunwayTokens_Duplicate_Throws()
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = ["28L", "D28L"] };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new ScenarioSidecar { ActiveRunwayTokens = tokens });

        Assert.Contains("listed twice", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveRunwayTokens_Canonical_Accepted()
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = ["D28L", "A28R", "30"], ["SFO"] = [] };

        var sidecar = new ScenarioSidecar { ActiveRunwayTokens = tokens };

        Assert.Equal(["D28L", "A28R", "30"], sidecar.ActiveRunwayTokens!["OAK"]);
        Assert.Empty(sidecar.ActiveRunwayTokens["SFO"]);
        Assert.Equal(["D28L", "A28R", "30"], sidecar.ActiveRunways!.For("OAK").Select(runway => runway.ToToken()));
    }

    [Fact]
    public void ActiveRunwayTokens_CallerMutationAfterConstruction_ChangesNothing()
    {
        List<string> oak = ["28L"];
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = oak };
        var sidecar = new ScenarioSidecar { ActiveRunwayTokens = tokens };

        oak.Add("28R");
        tokens["SFO"] = ["10L"];

        Assert.Equal(["28L"], Assert.Single(sidecar.ActiveRunwayTokens!).Value);
        Assert.Equal(["28L"], sidecar.ActiveRunways!.For("OAK").Select(runway => runway.ToToken()));
        Assert.Empty(sidecar.ActiveRunways.For("SFO"));
    }

    [Fact]
    public void StudentLowestPosition_IsRead()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "studentLowestPosition": "del" }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal(AtcPositionLevel.Delivery, sidecar!.StudentLowestPosition);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void StudentLowestPosition_Unknown_WarnsAndIsNull()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["28L"] }, "studentLowestPosition": "TRACON" }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Null(sidecar!.StudentLowestPosition);
            Assert.Equal("28L", Assert.Single(sidecar.ActiveRunways!.For("OAK")).Designator);
            string warning = Assert.Single(result.WarningsFor("ZOA"));
            Assert.Contains("oak.json", warning, StringComparison.Ordinal);
            Assert.Contains("studentLowestPosition 'TRACON'", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnknownProperties_AreIgnored()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["28L"] }, "somethingElse": { "x": 1 }, "note": "future settings" }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal("28L", Assert.Single(sidecar!.ActiveRunways!.For("OAK")).Designator);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "activeRunways": { "OAK": null, "SFO": ["10L"] } }""", "OAK has no runway list")]
    [InlineData("""{ "activeRunways": { "OAK": ["28L", null], "SFO": ["10L"] } }""", "OAK has a null runway entry")]
    [InlineData("""{ "activeRunways": { "OAK": ["28L 28R"], "SFO": ["10L"] } }""", "OAK: Not a runway: 28L 28R")]
    [InlineData("""{ "activeRunways": { "OAK": ["28L", "D28L"], "SFO": ["10L"] } }""", "OAK: runway 28L listed twice")]
    [InlineData("""{ "activeRunways": { "OAK": ["D99"], "SFO": ["10L"] } }""", "OAK: Not a runway: D99")]
    public void UnreadableAirport_IsDroppedWithAWarningAndTheRestKept(string json, string expectedWarning)
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", json);

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Empty(sidecar!.ActiveRunways!.For("OAK"));
            Assert.Equal("10L", Assert.Single(sidecar.ActiveRunways!.For("SFO")).Designator);
            Assert.False(sidecar.ActiveRunwayTokens!.ContainsKey("OAK"));
            Assert.Equal(["10L"], sidecar.ActiveRunwayTokens["SFO"]);
            Assert.Contains(
                result.Warnings,
                w => w.Contains("oak.json", StringComparison.Ordinal) && w.Contains(expectedWarning, StringComparison.Ordinal)
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "activeRunways": { "OAK": ["28L"], "oak": ["10L"] } }""", "oak names the same airport as OAK")]
    [InlineData("""{ "activeRunways": { "KOAK": ["28L"], "OAK": ["10L"] } }""", "OAK names the same airport as KOAK")]
    public void SameAirportNamedTwice_SecondSpellingIsSkippedWithAWarning(string json, string expectedWarning)
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", json);

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal("28L", Assert.Single(sidecar!.ActiveRunways!.For("OAK")).Designator);
            Assert.Contains(result.Warnings, w => w.Contains(expectedWarning, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TwoFilesNormalizingToOneScenarioId_SecondIsSkippedWithAWarning()
    {
        // A case-insensitive filesystem cannot hold `oak.json` and `OAK.json` at once (the second write replaces the
        // first), so the twin here differs by a leading space: both names trim and upper-case to the same scenario id.
        // The loader orders the files ordinally, so the leading space sorts first and that file is the one that loads.
        string root = NewRoot();
        WriteSidecar(root, "ZOA", " oak.json", """{ "activeRunways": { "OAK": ["28L"] } }""");
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["10L"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            ScenarioSidecar? sidecar = result.Find("ZOA", "oak");
            Assert.NotNull(sidecar);
            Assert.Equal("28L", Assert.Single(sidecar!.ActiveRunways!.For("OAK")).Designator);
            string warning = Assert.Single(result.Warnings);
            Assert.Contains("is already loaded from", warning, StringComparison.Ordinal);
            Assert.Contains("oak.json", warning, StringComparison.Ordinal);
            Assert.Contains(" oak.json", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Warnings_AreSplitByTheArtccTheyCameFrom()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "broken.json", """{ "activeRunways": """);
        WriteSidecar(root, "ZLA", "bad-token.json", """{ "activeRunways": { "LAX": ["99X"] } }""");

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Equal(2, result.Warnings.Count);
            Assert.Contains("broken.json", Assert.Single(result.WarningsFor("zoa")), StringComparison.Ordinal);
            Assert.Contains("bad-token.json", Assert.Single(result.WarningsOutside("zoa")), StringComparison.Ordinal);
            Assert.Contains("bad-token.json", Assert.Single(result.WarningsFor("ZLA")), StringComparison.Ordinal);
            Assert.Empty(result.WarningsFor("ZNY"));
            Assert.Equal(2, result.WarningsOutside("ZNY").Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingArtccsDirectory_WarnsOutsideEveryArtcc()
    {
        string root = NewRoot();

        ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

        Assert.Empty(result.WarningsFor("ZOA"));
        Assert.Contains("ARTCCs directory not found", Assert.Single(result.WarningsOutside("ZOA")), StringComparison.Ordinal);
    }

    [Fact]
    public void ScenarioParts_AreRead()
    {
        string root = NewRoot();
        WriteSidecar(
            root,
            "ZOA",
            "oak.json",
            """
            {
              "vfrArrivalGenerators": [{ "id": "vfr-1", "bearingFrom": 90, "bearingTo": 180 }],
              "overflightGenerators": [{ "id": "ovf-1", "altitudeMin": 5500 }],
              "liveSession": true,
              "aircraftGeneratorsEnabled": { "ifr-1": false, "ifr-2": true },
              "aircraft": { "01HZY3K8Q0": { "yaatTaxiSeconds": 120, "yaatRpoNote": "Expect a late call" } }
            }
            """
        );

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            Assert.Empty(result.Warnings);
            ScenarioSidecar sidecar = result.Find("ZOA", "oak")!;
            VfrArrivalGeneratorConfig vfr = Assert.Single(sidecar.VfrArrivalGenerators!);
            Assert.Equal("vfr-1", vfr.Id);
            Assert.Equal(90, vfr.BearingFrom);
            OverflightGeneratorConfig overflight = Assert.Single(sidecar.OverflightGenerators!);
            Assert.Equal("ovf-1", overflight.Id);
            Assert.Equal(5500, overflight.AltitudeMin);
            Assert.True(sidecar.LiveSession);
            Assert.False(sidecar.AircraftGeneratorsEnabled!["ifr-1"]);
            Assert.True(sidecar.AircraftGeneratorsEnabled!["ifr-2"]);
            ScenarioSidecarAircraft aircraft = sidecar.Aircraft!["01HZY3K8Q0"];
            Assert.Equal(120, aircraft.YaatTaxiSeconds);
            Assert.Equal("Expect a late call", aircraft.YaatRpoNote);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NoScenarioPartKeys_LeavesThePartsNull()
    {
        string root = NewRoot();
        WriteSidecar(root, "ZOA", "oak.json", """{ "activeRunways": { "OAK": ["28L"] } }""");

        try
        {
            ScenarioSidecar sidecar = ScenarioSidecarLoader.LoadAll(root).Find("ZOA", "oak")!;

            Assert.Null(sidecar.VfrArrivalGenerators);
            Assert.Null(sidecar.OverflightGenerators);
            Assert.Null(sidecar.LiveSession);
            Assert.Null(sidecar.AircraftGeneratorsEnabled);
            Assert.Null(sidecar.Aircraft);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MalformedVfrGenerator_IsSkippedWithAWarningAndTheRestLoads()
    {
        string root = NewRoot();
        string path = WriteSidecar(
            root,
            "ZOA",
            "oak.json",
            """
            {
              "activeRunways": { "OAK": ["28L"] },
              "vfrArrivalGenerators": [{ "id": "bad-vfr", "bearingFrom": "north" }, { "id": "good-vfr" }],
              "liveSession": true
            }
            """
        );

        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);

            string warning = Assert.Single(result.Warnings);
            Assert.Contains(path, warning, StringComparison.Ordinal);
            Assert.Contains("bad-vfr", warning, StringComparison.Ordinal);
            ScenarioSidecar sidecar = result.Find("ZOA", "oak")!;
            Assert.Equal("good-vfr", Assert.Single(sidecar.VfrArrivalGenerators!).Id);
            Assert.Equal("28L", Assert.Single(sidecar.ActiveRunways!.For("OAK")).Designator);
            Assert.True(sidecar.LiveSession);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MalformedEnabledFlag_IsSkippedWithAWarningAndTheRestLoads()
    {
        (ScenarioSidecar sidecar, string warning) = LoadWithOneWarning(
            """{ "activeRunways": { "OAK": ["28L"] }, "aircraftGeneratorsEnabled": { "ifr-1": "no", "ifr-2": false } }"""
        );

        Assert.Contains("aircraftGeneratorsEnabled 'ifr-1' is not true or false", warning, StringComparison.Ordinal);
        Assert.False(Assert.Single(sidecar.AircraftGeneratorsEnabled!, kv => kv.Key == "ifr-2").Value);
        Assert.DoesNotContain("ifr-1", sidecar.AircraftGeneratorsEnabled!.Keys);
        Assert.Equal("28L", Assert.Single(sidecar.ActiveRunways!.For("OAK")).Designator);
    }

    [Fact]
    public void NonIntegerTaxiSeconds_IsSkippedWithAWarningAndTheRestLoads()
    {
        (ScenarioSidecar sidecar, string warning) = LoadWithOneWarning(
            """{ "liveSession": true, "aircraft": { "01HZY3K8Q0": { "yaatTaxiSeconds": 12.5, "yaatRpoNote": "Kept" } } }"""
        );

        Assert.Contains("aircraft '01HZY3K8Q0': yaatTaxiSeconds is not a whole number", warning, StringComparison.Ordinal);
        ScenarioSidecarAircraft aircraft = sidecar.Aircraft!["01HZY3K8Q0"];
        Assert.Null(aircraft.YaatTaxiSeconds);
        Assert.Equal("Kept", aircraft.YaatRpoNote);
        Assert.True(sidecar.LiveSession);
    }

    [Fact]
    public void GeneratorKeyThatIsNotAList_IsSkippedWithAWarningAndTheRestLoads()
    {
        (ScenarioSidecar sidecar, string warning) = LoadWithOneWarning(
            """{ "overflightGenerators": { "id": "ovf-1" }, "vfrArrivalGenerators": [{ "id": "vfr-1" }], "liveSession": false }"""
        );

        Assert.Contains("overflightGenerators is not a list", warning, StringComparison.Ordinal);
        Assert.Null(sidecar.OverflightGenerators);
        Assert.Equal("vfr-1", Assert.Single(sidecar.VfrArrivalGenerators!).Id);
        Assert.False(sidecar.LiveSession);
    }

    [Fact]
    public void ReadOne_MissingFile_IsAbsentAndNull()
    {
        string root = NewCheckout();
        try
        {
            ScenarioSidecarFileRead read = ScenarioSidecarLoader.ReadOne(new ScenarioSidecarTarget(root, "ZOA", "oak"));

            Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, read.Status);
            Assert.Equal(ScenarioFileStamp.Absent, read.Stamp);
            Assert.Null(read.Sidecar);
            Assert.NotNull(read.Path);
            Assert.False(File.Exists(read.Path));
            Assert.Empty(read.Warnings);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReadOne_PresentFile_IsWhatLoadAllFinds_WithTheFilesStamp()
    {
        string root = NewCheckout();
        string artccs = CheckoutArtccs(root);
        string path = WriteSidecar(
            artccs,
            "ZOA",
            "oak.json",
            """
            {
              "activeRunways": { "OAK": ["28L"] },
              "studentLowestPosition": "XYZ",
              "liveSession": true,
              "aircraftGeneratorsEnabled": { "ifr-1": false }
            }
            """
        );
        try
        {
            ScenarioSidecarLoadResult all = ScenarioSidecarLoader.LoadAll(artccs);
            ScenarioSidecar expected = all.Find("ZOA", "oak")!;

            ScenarioSidecarFileRead read = ScenarioSidecarLoader.ReadOne(new ScenarioSidecarTarget(root, "zoa", "OAK"));

            Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, read.Status);
            Assert.Equal(ScenarioFileStamp.OfFile(path), read.Stamp);
            Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(read.Path!));
            ScenarioSidecar actual = Assert.IsType<ScenarioSidecar>(read.Sidecar);
            Assert.Equal(Path.GetFullPath(expected.SourcePath!), Path.GetFullPath(actual.SourcePath!));
            Assert.Equal(expected.ActiveRunways, actual.ActiveRunways);
            Assert.Equal(expected.StudentLowestPosition, actual.StudentLowestPosition);
            Assert.Equal(expected.LiveSession, actual.LiveSession);
            Assert.Equal(expected.AircraftGeneratorsEnabled, actual.AircraftGeneratorsEnabled);
            Assert.Equal(expected.VfrArrivalGenerators, actual.VfrArrivalGenerators);
            Assert.Equal(expected.OverflightGenerators, actual.OverflightGenerators);
            Assert.Equal(expected.Aircraft, actual.Aircraft);
            Assert.Equal(all.WarningsFor("ZOA").Count, read.Warnings.Count);
            Assert.Single(read.Warnings);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReadOne_UnparsableFile_IsUnreadableSidecar_WithItsStamp()
    {
        string root = NewCheckout();
        string path = WriteSidecar(CheckoutArtccs(root), "ZOA", "oak.json", "{ not json");
        try
        {
            ScenarioSidecarFileRead read = ScenarioSidecarLoader.ReadOne(new ScenarioSidecarTarget(root, "ZOA", "oak"));

            Assert.Equal(ScenarioSidecarWriteStatus.UnreadableSidecar, read.Status);
            Assert.Equal(ScenarioFileStamp.OfFile(path), read.Stamp);
            Assert.Null(read.Sidecar);
            Assert.StartsWith(path, Assert.Single(read.Warnings), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReadOne_UnreadableFile_IsFailed_WithAbsent()
    {
        string root = NewCheckout();
        string path = WriteSidecar(CheckoutArtccs(root), "ZOA", "oak.json", """{ "liveSession": true }""");
        try
        {
            ScenarioSidecarFileRead read;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                read = ScenarioSidecarLoader.ReadOne(new ScenarioSidecarTarget(root, "ZOA", "oak"));
            }

            Assert.Equal(ScenarioSidecarWriteStatus.Failed, read.Status);
            Assert.Equal(ScenarioFileStamp.Absent, read.Stamp);
            Assert.Null(read.Sidecar);
            Assert.StartsWith(path, Assert.Single(read.Warnings), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A YAAT source checkout's root: its solution file and an empty ARTCCs folder.
    private static string NewCheckout()
    {
        string root = NewRoot();
        Directory.CreateDirectory(Path.Combine(CheckoutArtccs(root), "ZOA"));
        File.WriteAllText(Path.Combine(root, "yaat.slnx"), "<Solution />");
        return root;
    }

    private static string CheckoutArtccs(string root) => Path.Combine(root, "src", "Yaat.Sim", "Data", "ARTCCs");

    // Loads json as ZOA's oak sidecar, which must give exactly one warning naming the file; deletes the folder after.
    private static (ScenarioSidecar Sidecar, string Warning) LoadWithOneWarning(string json)
    {
        string root = NewRoot();
        string path = WriteSidecar(root, "ZOA", "oak.json", json);
        try
        {
            ScenarioSidecarLoadResult result = ScenarioSidecarLoader.LoadAll(root);
            string warning = Assert.Single(result.Warnings);
            Assert.StartsWith(path, warning, StringComparison.Ordinal);
            return (result.Find("ZOA", "oak")!, warning);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-tests", Guid.NewGuid().ToString("N"));

    private static string WriteSidecar(string root, string artccId, string fileName, string json)
    {
        string dir = Path.Combine(root, artccId, "Scenarios");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, fileName);
        File.WriteAllText(path, json);
        return path;
    }
}
