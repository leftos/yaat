using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public class ProcedureVersionResolutionTests
{
    public ProcedureVersionResolutionTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static CifpLeg MakeLeg(string fix, CifpPathTerminator pt, CifpAltitudeRestriction? alt) =>
        new(fix, pt, null, alt, null, CifpFixRole.None, 0, null, null, null);

    // ── StripTrailingDigits ──

    [Theory]
    [InlineData("BDEGA4", "BDEGA")]
    [InlineData("CNDEL5", "CNDEL")]
    [InlineData("EMZOH4", "EMZOH")]
    [InlineData("BDEGA", "BDEGA")]
    [InlineData("AB", "AB")]
    [InlineData("A1", "A1")] // 2-char minimum preserved
    [InlineData("STAR12", "STAR")]
    public void StripTrailingDigits_ReturnsExpected(string input, string expected) =>
        Assert.Equal(expected, NavigationDatabase.StripTrailingDigits(input));

    [Theory]
    [InlineData("BDEGA4", true)]
    [InlineData("BDEGA", false)]
    [InlineData("SFO145002", false)]
    [InlineData("SFO145", false)]
    [InlineData("STAR12", false)]
    [InlineData("A12", true)] // 2-char minimum preserved: base "A1", one version digit
    public void HasSingleVersionDigit_ReturnsExpected(string input, bool expected) =>
        Assert.Equal(expected, NavigationDatabase.HasSingleVersionDigit(input));

    // ── ResolveStarId ──

    [Fact]
    public void ResolveStarId_ExactMatch_ReturnsInput()
    {
        var navDb = NavigationDatabase.ForTesting(
            starBodies: new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES", "FAITH"] }
        );

        Assert.Equal("BDEGA4", navDb.ResolveStarId("BDEGA4"));
    }

    [Fact]
    public void ResolveStarId_OutdatedVersion_ReturnsCurrentVersion()
    {
        var navDb = NavigationDatabase.ForTesting(
            starBodies: new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES", "FAITH"] }
        );

        Assert.Equal("BDEGA4", navDb.ResolveStarId("BDEGA3"));
    }

    [Fact]
    public void ResolveStarId_NoMatch_ReturnsNull()
    {
        var navDb = NavigationDatabase.ForTesting(
            starBodies: new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES", "FAITH"] }
        );

        Assert.Null(navDb.ResolveStarId("XYZZY1"));
    }

    [Fact]
    public void ResolveStarId_NoDigits_ReturnsNull()
    {
        var navDb = NavigationDatabase.ForTesting(
            starBodies: new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES", "FAITH"] }
        );

        Assert.Null(navDb.ResolveStarId("LOZIT"));
    }

    // ── ResolveSidId ──

    [Fact]
    public void ResolveSidId_OutdatedVersion_ReturnsCurrentVersion()
    {
        var navDb = NavigationDatabase.ForTesting(
            sidBodies: new Dictionary<string, IReadOnlyList<string>> { ["CNDEL6"] = ["MOLEN", "PORTE", "SUNOL"] }
        );

        Assert.Equal("CNDEL6", navDb.ResolveSidId("CNDEL5"));
    }

    [Fact]
    public void ResolveSidId_ExactMatch_ReturnsInput()
    {
        var navDb = NavigationDatabase.ForTesting(
            sidBodies: new Dictionary<string, IReadOnlyList<string>> { ["CNDEL6"] = ["MOLEN", "PORTE", "SUNOL"] }
        );

        Assert.Equal("CNDEL6", navDb.ResolveSidId("CNDEL6"));
    }

    [Fact]
    public void ResolveSidId_FrdToken_ReturnsNull()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        Assert.Equal("SFO5", navDb.ResolveSidId("SFO5"));

        // A version is a single trailing digit; an FRD or fix-radial off the SFO VOR is not the SFO5 SID.
        Assert.Null(navDb.ResolveSidId("SFO145002"));
        Assert.Null(navDb.ResolveSidId("SFO145"));
    }

    [Fact]
    public void ResolveStarId_FrdToken_ReturnsNull()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        Assert.Equal("SFO5", navDb.ResolveSidId("SFO5"));

        Assert.Null(navDb.ResolveStarId("SFO145002"));
    }

    // ── GetStar CIFP version-agnostic fallback ──

    [Fact]
    public void GetStar_OutdatedVersion_ReturnsCurrent()
    {
        var currentStar = new CifpStarProcedure(
            "KSFO",
            "BDEGA4",
            [],
            new Dictionary<string, CifpTransition>(),
            new Dictionary<string, CifpTransition>(),
            RouteKind: ProcedureRouteKind.Conventional
        );

        var navDb = NavigationDatabase.ForTesting(stars: [currentStar]);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        CifpStarProcedure? result = navDb.GetStar("SFO", "BDEGA3");
        Assert.NotNull(result);
        Assert.Equal("BDEGA4", result.ProcedureId);
    }

    [Fact]
    public void GetSid_OutdatedVersion_ReturnsCurrent()
    {
        var currentSid = new CifpSidProcedure(
            "KSFO",
            "CNDEL6",
            [],
            new Dictionary<string, CifpTransition>(),
            new Dictionary<string, CifpTransition>(),
            RouteKind: ProcedureRouteKind.Conventional
        );

        var navDb = NavigationDatabase.ForTesting(sids: [currentSid]);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        CifpSidProcedure? result = navDb.GetSid("SFO", "CNDEL5");
        Assert.NotNull(result);
        Assert.Equal("CNDEL6", result.ProcedureId);
    }

    // ── Command-only version-less STAR resolution (issue #187: `JARR TEJAS` must resolve `TEJAS5`) ──
    // Uses real navdata. ResolveCommandStarId is for controller-typed STAR names only; the global
    // route-token resolver (ResolveStarId) must stay strict so RouteExpander/ScenarioLoader don't
    // misclassify a bare fix (e.g. the fix TEJAS) as the STAR TEJAS5.

    [Fact]
    public void ResolveCommandStarId_VersionlessBaseName_ResolvesToCurrentVersion()
    {
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return; // navdata absent — silent skip
        }

        string resolved = navDb.ResolveCommandStarId("KIAH", "TEJAS");

        // Version-agnostic: real current version is TEJAS5 today but must not break on a cycle bump.
        Assert.Equal("TEJAS", NavigationDatabase.StripTrailingDigits(resolved));
        Assert.NotEqual("TEJAS", resolved);
    }

    [Fact]
    public void ResolveCommandStarId_ExactVersionedId_ReturnsUnchanged()
    {
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }

        Assert.Equal("DRLLR5", navDb.ResolveCommandStarId("KIAH", "DRLLR5"));
    }

    [Fact]
    public void ResolveCommandStarId_UnknownStar_ReturnsInputUnchanged()
    {
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }

        Assert.Equal("NOPE", navDb.ResolveCommandStarId("KIAH", "NOPE"));
    }

    [Fact]
    public void ResolveStarId_VersionlessBaseName_StaysNull_SoRouteExpanderDoesNotMisclassifyFix()
    {
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }

        // The fix TEJAS must NOT resolve to the STAR TEJAS5 via the route-token classifier.
        Assert.Null(navDb.ResolveStarId("TEJAS"));
    }

    // ── ScenarioLoader version resolution ──

    [Fact]
    public void ScenarioLoader_ResolvesOutdatedStar_WithWarning()
    {
        var fixes = new Dictionary<string, (double Lat, double Lon)>
        {
            ["LOZIT"] = (37.80, -122.50),
            ["BDEGA"] = (38.31, -123.06),
            ["CEDES"] = (37.55, -122.30),
            ["FAITH"] = (37.45, -122.35),
            ["BRIXX"] = (37.40, -122.40),
            ["KSFO"] = (37.619, -122.375),
        };

        // NavData has BDEGA4 (current version)
        var starBodies = new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES", "FAITH", "BRIXX"] };

        // CIFP star for altitude profile
        var cifpStar = new CifpStarProcedure(
            "KSFO",
            "BDEGA4",
            [
                MakeLeg("BDEGA", CifpPathTerminator.IF, null),
                MakeLeg("CEDES", CifpPathTerminator.TF, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 12000)),
                MakeLeg("FAITH", CifpPathTerminator.TF, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 8000)),
                MakeLeg("BRIXX", CifpPathTerminator.TF, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000)),
            ],
            new Dictionary<string, CifpTransition>(),
            new Dictionary<string, CifpTransition>(),
            RouteKind: ProcedureRouteKind.Conventional
        );

        var navDb = NavigationDatabase.ForTesting(fixes, starBodies: starBodies, stars: [cifpStar]);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        // Scenario references BDEGA3 (outdated)
        string scenarioJson = """
            {
                "id": "test",
                "name": "Test Scenario",
                "aircraft": [{
                    "aircraftId": "AAR142",
                    "aircraftType": "A320",
                    "startingConditions": {
                        "type": "Coordinates",
                        "coordinates": { "lat": 38.5, "lon": -123.5 },
                        "altitude": 18000,
                        "speed": 300,
                        "heading": 150,
                        "navigationPath": "LOZIT BDEGA3"
                    },
                    "onAltitudeProfile": true,
                    "flightplan": {
                        "departure": "KORD",
                        "destination": "SFO",
                        "route": "LOZIT BDEGA3 SFO",
                        "cruiseAltitude": 35000,
                        "cruiseSpeed": 450
                    },
                    "presetCommands": []
                }]
            }
            """;

        ScenarioLoadResult result = ScenarioLoader.Load(scenarioJson, null, new SerializableRandom(42), MagneticDeclination.EvaluationDateUtc);

        // Should have loaded the aircraft
        Assert.Single(result.ImmediateAircraft);
        LoadedAircraft aircraft = result.ImmediateAircraft[0];

        // Should have expanded the STAR body (BDEGA4's fixes)
        Assert.True(aircraft.State.Targets.NavigationRoute.Count >= 3, "STAR body should be expanded into navigation route");

        // Should have applied altitude profile (StarViaMode enabled)
        Assert.True(aircraft.State.Procedure.StarViaMode, "StarViaMode should be enabled via altitude profile");
        Assert.Equal("BDEGA4", aircraft.State.Procedure.ActiveStarId);

        // Should have generated a warning about the version change
        Assert.Contains(result.Warnings, w => w.Contains("BDEGA3") && w.Contains("BDEGA4"));
    }

    [Fact]
    public void ScenarioLoader_FrdRouteNamedLikeASid_NoWarningAndRouteKept()
    {
        Assert.Equal("SFO5", NavigationDatabase.Instance.ResolveSidId("SFO5"));

        // A VFR route of FRDs off the SFO VOR must not be read as an outdated SFO SID.
        string scenarioJson = """
            {
                "id": "test",
                "name": "Test Scenario",
                "aircraft": [{
                    "aircraftId": "N786RH",
                    "aircraftType": "C172",
                    "startingConditions": {
                        "type": "Coordinates",
                        "coordinates": { "lat": 37.60, "lon": -122.35 },
                        "altitude": 1500,
                        "speed": 100,
                        "heading": 150,
                        "navigationPath": "SFO145002 SFO250002"
                    },
                    "flightplan": {
                        "rules": "VFR",
                        "departure": "KSFO",
                        "destination": "KSFO",
                        "route": "SFO145002 SFO250002",
                        "cruiseAltitude": 1500,
                        "cruiseSpeed": 100
                    },
                    "presetCommands": []
                }]
            }
            """;

        ScenarioLoadResult result = ScenarioLoader.Load(scenarioJson, null, new SerializableRandom(42), MagneticDeclination.EvaluationDateUtc);

        Assert.Single(result.ImmediateAircraft);
        LoadedAircraft aircraft = result.ImmediateAircraft[0];

        Assert.DoesNotContain(result.Warnings, w => w.Contains("SFO5", StringComparison.Ordinal));
        Assert.Equal("SFO145002 SFO250002", aircraft.State.FlightPlan.Route);
        Assert.Null(aircraft.State.Procedure.ActiveSidId);
    }

    // ── ScenarioValidator procedure issues ──

    [Fact]
    public void Validator_DetectsVersionChange()
    {
        var fixes = new Dictionary<string, (double Lat, double Lon)> { ["BDEGA"] = (38.31, -123.06), ["CEDES"] = (37.55, -122.30) };

        var starBodies = new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES"] };

        var navDb = NavigationDatabase.ForTesting(fixes, starBodies: starBodies);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var scenario = new Scenario
        {
            Id = "test",
            Name = "Test",
            Aircraft =
            [
                new ScenarioAircraft
                {
                    AircraftId = "AAR142",
                    AircraftType = "A320",
                    StartingConditions = new StartingConditions { Type = "Coordinates", NavigationPath = "BDEGA3" },
                    FlightPlan = new ScenarioFlightPlan { Departure = "KORD", Destination = "SFO" },
                },
            ],
        };

        ScenarioValidationResult result = ScenarioValidator.Validate(scenario);
        Assert.Single(result.ProcedureIssues);
        Assert.Equal(ProcedureIssueKind.VersionChanged, result.ProcedureIssues[0].Kind);
        Assert.Equal("BDEGA3", result.ProcedureIssues[0].ProcedureId);
        Assert.Equal("BDEGA4", result.ProcedureIssues[0].ResolvedId);
    }

    [Fact]
    public void Validator_DetectsNotFound()
    {
        // Fix "XYZZY" exists as a base name but "XYZZY1" has no SID/STAR match
        var fixes = new Dictionary<string, (double Lat, double Lon)> { ["XYZZY"] = (37.0, -122.0) };

        var navDb = NavigationDatabase.ForTesting(fixes);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var scenario = new Scenario
        {
            Id = "test",
            Name = "Test",
            Aircraft =
            [
                new ScenarioAircraft
                {
                    AircraftId = "UAL123",
                    AircraftType = "B738",
                    StartingConditions = new StartingConditions { Type = "Coordinates", NavigationPath = "XYZZY1" },
                    FlightPlan = new ScenarioFlightPlan { Departure = "KORD", Destination = "KSFO" },
                },
            ],
        };

        ScenarioValidationResult result = ScenarioValidator.Validate(scenario);
        Assert.Single(result.ProcedureIssues);
        Assert.Equal(ProcedureIssueKind.NotFound, result.ProcedureIssues[0].Kind);
        Assert.Equal("XYZZY1", result.ProcedureIssues[0].ProcedureId);
    }

    [Fact]
    public void Validator_NoProcedureIssues_WhenExactMatch()
    {
        var starBodies = new Dictionary<string, IReadOnlyList<string>> { ["BDEGA4"] = ["BDEGA", "CEDES"] };

        var navDb = NavigationDatabase.ForTesting(starBodies: starBodies);
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var scenario = new Scenario
        {
            Id = "test",
            Name = "Test",
            Aircraft =
            [
                new ScenarioAircraft
                {
                    AircraftId = "AAR142",
                    AircraftType = "A320",
                    StartingConditions = new StartingConditions { Type = "Coordinates", NavigationPath = "BDEGA4" },
                },
            ],
        };

        ScenarioValidationResult result = ScenarioValidator.Validate(scenario);
        Assert.Empty(result.ProcedureIssues);
    }
}
