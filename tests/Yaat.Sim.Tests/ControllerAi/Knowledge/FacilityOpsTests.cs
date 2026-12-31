using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.ControllerAi.Knowledge;

/// <summary>The knowledge-file contract: strict parsing, navdata cross-validation, every committed file valid, and the SOP aircraft classes.</summary>
public class FacilityOpsTests
{
    private static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "Data", "FacilityOps");

    public FacilityOpsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static NavigationDatabase Navigation => TestVnasData.NavigationDb ?? throw new InvalidOperationException("navdata missing");

    private static string KoakJson => File.ReadAllText(Path.Combine(DataDirectory, "KOAK.json"));

    private static string KsfoJson => File.ReadAllText(Path.Combine(DataDirectory, "KSFO.json"));

    [Fact]
    public void EveryCommittedFile_Validates_AndIsLookedUpByEitherAirportForm()
    {
        string[] files = Directory.GetFiles(DataDirectory, "*.json");
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            FacilityOps ops = FacilityOpsDatabase.Load(file, Navigation);
            Assert.Equal(FacilityOps.CurrentSchemaVersion, ops.SchemaVersion);
        }

        Assert.True(FacilityOpsDatabase.IsInitialized);
        FacilityOps? oak = FacilityOpsDatabase.For("OAK");
        Assert.NotNull(oak);
        Assert.Same(oak, FacilityOpsDatabase.For("KOAK"));
        Assert.Equal("OAK", oak.FacilityId);
        Assert.Equal("SFO", FacilityOpsDatabase.For("SFO")?.FacilityId);
        Assert.Null(FacilityOpsDatabase.For("SJC"));
        Assert.Null(FacilityOpsDatabase.For(null));
    }

    [Fact]
    public void Koak_RoundTrips()
    {
        FacilityOps ops = JsonSerializer.Deserialize<FacilityOps>(KoakJson, FacilityOpsJson.Options)!;
        string once = JsonSerializer.Serialize(ops, FacilityOpsJson.Options);
        string twice = JsonSerializer.Serialize(JsonSerializer.Deserialize<FacilityOps>(once, FacilityOpsJson.Options), FacilityOpsJson.Options);

        Assert.Equal(once, twice);
        Assert.Equal(["SFOW", "OAKE", "SFOE"], ops.RunwayConfigurations.Select(c => c.Name));
        Assert.Equal(["28L", "28R", "30"], ops.RunwaysAt("SFOW", "OAK")!.Departure);
        Assert.Equal(3, ops.RunwayAssignmentPolicy.Count);
        Assert.All(ops.RunwayConfigurations, c => Assert.StartsWith("OAK ATCT SOP", c.Source));
    }

    [Theory]
    [InlineData("\"28L\", \"28R\", \"30\"]", "\"28L\", \"28X\", \"30\"]", "no runway 28X")]
    [InlineData("\"effect\": \"Exclude\"", "\"effect\": \"Banish\"", "RunwayAssignmentEffect")]
    [InlineData("\"source\": \"OAK ATCT SOP 1-6\"", "\"source\": \"\"", "source is missing")]
    [InlineData("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"bogus\": 1,", "bogus")]
    [InlineData("\"calmConfiguration\": \"SFOW\"", "\"calmConfiguration\": \"NOPE\"", "NOPE is not declared")]
    [InlineData("\"partnerAirportId\": \"KSFO\"", "\"partnerAirportId\": \"ZZZZ\"", "ZZZZ is not in navdata")]
    [InlineData("\"applies\": { \"category\": \"Jet\" }", "\"applies\": { }", "applies to nothing")]
    [InlineData("\"runway\": \"30\", \"taxiway\": \"U\"", "\"runway\": \"31\", \"taxiway\": \"U\"", "KOAK has no runway 31")]
    [InlineData("\"runway\": \"30\", \"taxiway\": \"U\"", "\"runway\": \"\", \"taxiway\": \"U\"", "againstTheFlow[].runway is missing")]
    [InlineData("\"taxiway\": \"U\"", "\"taxiway\": \" \"", "againstTheFlow[].taxiway is missing")]
    [InlineData("\"from\": \"W\", \"to\": \"T\", \"costNm\": 1.0", "\"from\": \"\", \"to\": \"T\", \"costNm\": 1.0", "[30 U].from is missing")]
    [InlineData("\"from\": \"W\", \"to\": \"T\", \"costNm\": 1.0", "\"from\": \"W\", \"to\": \"\", \"costNm\": 1.0", "[30 U].to is missing")]
    [InlineData("\"from\": \"W\", \"to\": \"T\", \"costNm\": 1.0", "\"from\": \"W\", \"to\": \"w\", \"costNm\": 1.0", "[30 U] runs from W to itself")]
    [InlineData("\"costNm\": 1.0", "\"costNm\": 0", "[30 U].costNm must be positive")]
    [InlineData("\"exceptFrom\": [\"W3\"]", "\"exceptFrom\": [\"W3\", \"\"]", "[30 U].exceptFrom[] is missing")]
    [InlineData(
        "\"taxiway\": \"U\"",
        "\"taxiway\": \"U\", \"arrivalsOnly\": true, \"toRunway\": \"30\"",
        "[30 U] binds arrivals only and departures to 30: nobody"
    )]
    [InlineData("\"taxiway\": \"U\"", "\"taxiway\": \"U\", \"toRunway\": \"\"", "[30 U].toRunway is missing")]
    [InlineData("\"taxiway\": \"U\"", "\"taxiway\": \"U\", \"toRunway\": \"31\"", "[30 U]: KOAK has no runway 31")]
    [InlineData("\"source\": \"Owner's ruling on the drawn one-way flow for runway 30\"", "\"source\": \"\"", "[30 U].source is missing")]
    [InlineData(
        "\"KOAK\": { \"departure\": [\"28L\", \"28R\", \"30\"], \"arrival\": [\"28L\", \"28R\", \"30\"] }",
        "\"KOAK\": { \"departure\": [\"28L\", \"28R\", \"30\"], \"arrival\": [\"28L\", \"28R\", \"30\"] }, \"OAK\": { \"departure\": [\"30\"], \"arrival\": [\"30\"] }",
        "both KOAK and OAK"
    )]
    public void ABrokenFile_FailsToLoad_NamingTheProblem(string find, string replaceWith, string expectedError) =>
        AssertFailsToLoad(Broken(KoakJson, find, replaceWith), expectedError);

    [Theory]
    [InlineData("\"arrivalsOnly\": true", true, null)]
    [InlineData("\"toRunway\": \"28R\"", false, "28R")]
    public void AStretchsScope_IsReadFromTheFile(string field, bool arrivalsOnly, string? toRunway)
    {
        string json = Broken(KoakJson, "\"taxiway\": \"U\"", $"\"taxiway\": \"U\", {field}");

        AgainstFlowStretch stretch = Assert.Single(
            JsonSerializer.Deserialize<FacilityOps>(json, FacilityOpsJson.Options)!.AgainstTheFlow,
            s => s.Taxiway == "U"
        );

        Assert.Equal((arrivalsOnly, toRunway), (stretch.ArrivalsOnly, stretch.ToRunway));
    }

    [Fact]
    public void AStretchWithNoScope_BindsWhateverTheGoal() =>
        Assert.All(
            JsonSerializer.Deserialize<FacilityOps>(KoakJson, FacilityOpsJson.Options)!.AgainstTheFlow,
            stretch => Assert.Equal((false, null), (stretch.ArrivalsOnly, stretch.ToRunway))
        );

    [Theory]
    [InlineData(
        "\"preference\": {",
        "\"calmWindBelowKt\": 10, \"calmConfiguration\": \"SFOW\", \"windAlignedCandidates\": [\"SFOW\"], \"preference\": {",
        "both the wind form and a preference"
    )]
    [InlineData("\"preference\": {", "\"calmWindBelowKt\": 10, \"preference\": {", "both the wind form and a preference")]
    [InlineData(
        "\"preference\": {",
        "\"partnerCouplings\": [{ \"partnerAirportId\": \"KOAK\", \"partnerConfiguration\": \"SFOE\", "
            + "\"useConfiguration\": \"SFOE\", \"source\": \"x\" }], \"preference\": {",
        "partnerCouplings"
    )]
    [InlineData("\"order\": [\"SFOW\",", "\"order\": [\"NOPE\", \"SFOW\",", "NOPE is not declared")]
    [InlineData("\"order\": [\"SFOW\",", "\"order\": [\"SFOW\", \"SFOW\",", "names SFOW twice")]
    [InlineData("\"crosswindDryKt\": 20", "\"crosswindDryKt\": 0", "limits.crosswindDryKt must be positive")]
    [InlineData("\"crosswindWetKt\": 15", "\"crosswindWetKt\": 0", "limits.crosswindWetKt must be positive")]
    [InlineData("\"tailwindDryKt\": 5", "\"tailwindDryKt\": 0", "limits.tailwindDryKt must be positive")]
    [InlineData("\"tailwindWetKt\": 3", "\"tailwindWetKt\": 0", "limits.tailwindWetKt must be positive")]
    [InlineData("\"crosswindDryKt\": 25", "\"crosswindDryKt\": 0", "waiver.crosswindDryKt must be positive")]
    [InlineData("\"tailwindDryKt\": 10", "\"tailwindDryKt\": 0", "waiver.tailwindDryKt must be positive")]
    [InlineData("\"tailwindWetKt\": 10", "\"tailwindWetKt\": 0", "waiver.tailwindWetKt must be positive")]
    [InlineData("\"landing\": [\"28L\", \"28R\"]", "\"landing\": [\"28L\", \"28X\"]", "no runway 28X")]
    [InlineData("\"departing\": [\"28L\",", "\"departing\": [\"31\",", "no runway 31")]
    [InlineData(
        "\"departure\": [\"01L\", \"01R\"], \"arrival\": [\"28L\", \"28R\"]",
        "\"departure\": [], \"arrival\": [\"28L\", \"28R\"]",
        "SFOW names no departure or no arrival runway at KSFO"
    )]
    [InlineData(
        "\"departure\": [\"01L\", \"01R\"], \"arrival\": [\"28L\", \"28R\"]",
        "\"departure\": [\"01L\", \"01R\"], \"arrival\": []",
        "SFOW names no departure or no arrival runway at KSFO"
    )]
    public void ABrokenPreference_FailsToLoad_NamingTheProblem(string find, string replaceWith, string expectedError) =>
        AssertFailsToLoad(Broken(KsfoJson, find, replaceWith), expectedError);

    [Fact]
    public void HalfOfTheWindForm_FailsToLoad() => AssertFailsToLoad(Broken(KoakJson, "\"calmWindBelowKt\": 10,", ""), "half of the wind form");

    [Fact]
    public void ASelectionInNeitherForm_FailsToLoad()
    {
        JsonNode file = JsonNode.Parse(KsfoJson)!;
        Assert.True(file["runwaySelection"]!.AsObject().Remove("preference"));

        AssertFailsToLoad(file.ToJsonString(), "neither the wind form nor a preference");
    }

    private static string Broken(string json, string find, string replaceWith)
    {
        Assert.Contains(find, json);
        return json.Replace(find, replaceWith);
    }

    private static void AssertFailsToLoad(string broken, string expectedError)
    {
        string path = Path.Combine(Path.GetTempPath(), $"yaat-facility-ops-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, broken);
        try
        {
            FacilityOpsValidationException error = Assert.Throws<FacilityOpsValidationException>(() => FacilityOpsDatabase.Load(path, Navigation));
            Assert.Contains(expectedError, error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Koak_LoadsWithTheTwoStretchesAgainstTheFlowOfRunway30()
    {
        FacilityOps ops = FacilityOpsDatabase.Load(Path.Combine(DataDirectory, "KOAK.json"), Navigation);

        Assert.Equal(
            [("30", "U", "W", "T", 1.0, "W3"), ("30", "B", "W", "T", 0.35, "W3")],
            ops.AgainstTheFlow.Select(s => (s.Runway, s.Taxiway, s.From, s.To, s.CostNm, string.Join(' ', s.ExceptFrom)))
        );
        Assert.All(ops.AgainstTheFlow, s => Assert.StartsWith("Owner's ruling", s.Source));
    }

    [Fact]
    public void Ksfo_KeepsArrivalsOff28LAhead_AndCrossesNoRunwayOffItsLeft()
    {
        FacilityOps ops = FacilityOpsDatabase.Load(Path.Combine(DataDirectory, "KSFO.json"), Navigation);

        Assert.Equal([("28L", ExitSide.Left)], ops.SetOutAheadOff.Select(off => (off.Runway, off.Side)));
        Assert.Equal([("28L", ExitSide.Left)], ops.CrossesNoRunwayOff.Select(off => (off.Runway, off.Side)));
        Assert.All(ops.CrossesNoRunwayOff, off => Assert.StartsWith("Owner's ruling", off.Source));
    }

    [Fact]
    public void Ksfo_LendsTheWestEnd()
    {
        FacilityOps ops = FacilityOpsDatabase.Load(Path.Combine(DataDirectory, "KSFO.json"), Navigation);

        BorrowedStretch westEnd = Assert.Single(ops.BorrowedStretches);
        Assert.Equal(("West end", "Z", "C", "Z2"), (westEnd.Name, westEnd.Taxiway, westEnd.From, westEnd.To));
        Assert.Equal(StretchOwner.Local, westEnd.Owner);
        Assert.Equal(["28L", "28R"], westEnd.WhileDeparting);
        Assert.Equal("SFO ATCT SOP 3-1.a.vi", westEnd.Source);
    }

    [Fact]
    public void AFileWithoutBorrowedStretches_LendsNone() =>
        Assert.Empty(FacilityOpsDatabase.Load(Path.Combine(DataDirectory, "KOAK.json"), Navigation).BorrowedStretches);

    [Theory]
    [InlineData(
        "\"whileDeparting\": [\"28L\", \"28R\"]",
        "\"whileDeparting\": [\"28L\", \"28X\"]",
        "[West end].whileDeparting[]: KSFO has no runway 28X"
    )]
    [InlineData("\"whileDeparting\": [\"28L\", \"28R\"]", "\"whileDeparting\": []", "[West end].whileDeparting names no runway")]
    [InlineData("\"SFO ATCT SOP 3-1.a.vi\"", "\"\"", "[West end].source is missing")]
    [InlineData("\"name\": \"West end\"", "\"name\": \"\"", "borrowedStretches[].name is missing")]
    [InlineData("\"name\": \"West end\", \"taxiway\": \"Z\"", "\"name\": \"West end\", \"taxiway\": \"\"", "[West end].taxiway is missing")]
    [InlineData("\"from\": \"C\", \"to\": \"Z2\"", "\"from\": \"\", \"to\": \"Z2\"", "[West end].from is missing")]
    [InlineData("\"from\": \"C\", \"to\": \"Z2\"", "\"from\": \"C\", \"to\": \"\"", "[West end].to is missing")]
    [InlineData("\"from\": \"C\", \"to\": \"Z2\"", "\"from\": \"C\", \"to\": \"c\"", "[West end] runs from C to itself")]
    [InlineData("\"owner\": \"Local\"", "\"owner\": \"Tower\"", "StretchOwner")]
    [InlineData("\"owner\": \"Local\"", "\"owner\": 7", "[West end].owner 7 is no position")]
    public void AWrongBorrowedStretch_FailsToLoad(string find, string replaceWith, string expectedError) =>
        AssertFailsToLoad(Broken(KsfoJson, find, replaceWith), expectedError);

    [Fact]
    public void ABorrowedStretchDeclaredTwice_FailsToLoad()
    {
        JsonNode file = JsonNode.Parse(KsfoJson)!;
        JsonArray stretches = file["borrowedStretches"]!.AsArray();
        stretches.Add(stretches[0]!.DeepClone());

        AssertFailsToLoad(file.ToJsonString(), "borrowedStretches[West end] is declared twice");
    }

    [Fact]
    public void AFileWithoutTheFieldsForArrivals_KeepsNoneAhead_AndRefusesNoCrossing()
    {
        FacilityOps ops = FacilityOpsDatabase.Load(Path.Combine(DataDirectory, "KOAK.json"), Navigation);

        Assert.Empty(ops.SetOutAheadOff);
        Assert.Empty(ops.CrossesNoRunwayOff);
    }

    [Theory]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"runway\": \"28X\", \"side\": \"left\"", "Off[].runway: KSFO has no runway 28X")]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"runway\": \"\", \"side\": \"left\"", "setOutAheadOff[].runway is missing")]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"side\": \"left\"", "'runway'")]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"runway\": \"28L\"", "'side'")]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"runway\": \"28L\", \"side\": \"port\"", "ExitSide")]
    [InlineData("\"runway\": \"28L\", \"side\": \"left\"", "\"runway\": \"28L\", \"side\": 7", "setOutAheadOff[].side 7 is neither")]
    [InlineData(
        "\"runway\": \"28L\", \"side\": \"left\", \"source\"",
        "\"runway\": \"28X\", \"side\": \"left\", \"source\"",
        "crossesNoRunwayOff[].runway: KSFO has no runway 28X"
    )]
    [InlineData(
        "\"runway\": \"28L\", \"side\": \"left\", \"source\"",
        "\"runway\": \"28L\", \"side\": 7, \"source\"",
        "crossesNoRunwayOff[].side 7 is neither"
    )]
    [InlineData("\"Owner's ruling, from an SFO mentor\"", "\"\"", "crossesNoRunwayOff[].source is missing")]
    public void AWrongRunwayAnArrivalLeft_FailsToLoad(string find, string replaceWith, string expectedError) =>
        AssertFailsToLoad(Broken(KsfoJson, find, replaceWith), expectedError);

    [Fact]
    public void AMissingDirectory_IsNoKnowledge_NotAnError() =>
        Assert.Empty(FacilityOpsDatabase.LoadDirectory(Path.Combine(Path.GetTempPath(), $"yaat-no-such-dir-{Guid.NewGuid():N}"), Navigation));

    [Theory]
    [InlineData("B738", SopAircraftClass.J)]
    [InlineData("A332", SopAircraftClass.J)]
    [InlineData("DH8D", SopAircraftClass.T)]
    [InlineData("PC12", SopAircraftClass.T)]
    [InlineData("C208", SopAircraftClass.P)]
    [InlineData("C172", SopAircraftClass.P)]
    [InlineData("P28A", SopAircraftClass.P)]
    public void SopAircraftClass_FollowsTheNctDefinitions(string type, SopAircraftClass expected) =>
        Assert.Equal(expected, SopAircraftClassifier.Classify(type));

    [Fact]
    public void AssignmentPredicates_MatchOnEveryStatedField()
    {
        var jets = new AircraftPredicate { Category = AircraftCategory.Jet };
        var heavyTurboprops = new AircraftPredicate { Category = AircraftCategory.Turboprop, MtowOverLb = 17000 };
        var fourEngineRecips = new AircraftPredicate { Category = AircraftCategory.Piston, EngineCount = 4 };

        Assert.True(SopAircraftClassifier.Matches(jets, "B738"));
        Assert.False(SopAircraftClassifier.Matches(jets, "C172"));
        Assert.True(SopAircraftClassifier.Matches(heavyTurboprops, "DH8D"));
        Assert.False(SopAircraftClassifier.Matches(heavyTurboprops, "C208"));
        Assert.False(SopAircraftClassifier.Matches(heavyTurboprops, "B738"));
        Assert.False(SopAircraftClassifier.Matches(fourEngineRecips, "C172"));
    }
}
