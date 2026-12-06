using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public class ApproachGateDatabaseTests
{
    public ApproachGateDatabaseTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// The synthetic TST 28L fixture the FAF-distance tests share: a FAF fix at (37.8, -122.2) and a 28L whose
    /// pavement threshold is at (37.72, -122.22), with the gate table built from them. The navigation database is
    /// scoped only for the build; the returned gate-table scope restores the table it replaced on dispose.
    /// </summary>
    private static IDisposable ScopeTst28L()
    {
        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("TST", "28L")] = "TSTFX" },
            new Dictionary<string, (double Lat, double Lon)> { ["TSTFX"] = (37.8, -122.2) }
        );

        NavigationDatabase navDb = TestNavDbFactory.WithRunways(
            TestRunwayFactory.Make(
                designator: "28L",
                airportId: "TST",
                thresholdLat: 37.72,
                thresholdLon: -122.22,
                endLat: 37.72,
                endLon: -122.25,
                heading: 280,
                elevationFt: 10
            )
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        return ApproachGateDatabase.ScopedOverride(cifpData);
    }

    [Fact]
    public void GetMinInterceptDistanceNm_NotInitialized_ReturnsDefault()
    {
        // Before any initialization, should return 7.0nm default
        double result = ApproachGateDatabase.GetMinInterceptDistanceNm("OAK", "28L", thresholdDisplacementNm: 0);

        Assert.Equal(7.0, result);
    }

    [Fact]
    public void Initialize_ComputesGateFromFafDistance()
    {
        // FAF at 6nm from threshold → gate = max(6+1, 5) = 7nm →
        // min intercept = 7 + 2 = 9nm
        double fafLat = 37.8;
        double fafLon = -122.2;
        double thresholdLat = 37.72;
        double thresholdLon = -122.22;

        double fafDist = GeoMath.DistanceNm(fafLat, fafLon, thresholdLat, thresholdLon);
        double expectedGate = Math.Max(fafDist + 1.0, 5.0);
        double expectedMin = expectedGate + 2.0;

        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("TST", "28L")] = "TSTFX" },
            new Dictionary<string, (double Lat, double Lon)> { ["TSTFX"] = (fafLat, fafLon) }
        );

        NavigationDatabase navDb = TestNavDbFactory.WithRunways(
            TestRunwayFactory.Make(
                designator: "28L",
                airportId: "TST",
                thresholdLat: thresholdLat,
                thresholdLon: thresholdLon,
                endLat: thresholdLat,
                endLon: thresholdLon - 0.03,
                heading: 280,
                elevationFt: 10
            )
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(cifpData);

        double result = ApproachGateDatabase.GetMinInterceptDistanceNm("TST", "28L", thresholdDisplacementNm: 0);

        Assert.Equal(expectedMin, result, precision: 1);
    }

    [Fact]
    public void GetMinInterceptDistanceNm_WithKPrefix_NormalizesAirportId()
    {
        // Setup with airport "TST"
        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("TST", "10R")] = "NORMF" },
            new Dictionary<string, (double Lat, double Lon)>
            {
                // FAF at ~6nm from threshold → gate = max(6+1, 5) = 7nm →
                // min = 9nm (not 7nm default)
                ["NORMF"] = (37.82, -122.20),
            }
        );

        NavigationDatabase navDb = TestNavDbFactory.WithRunways(
            TestRunwayFactory.Make(
                designator: "10R",
                airportId: "KTST",
                thresholdLat: 37.72,
                thresholdLon: -122.22,
                endLat: 37.72,
                endLon: -122.19,
                heading: 100,
                elevationFt: 10
            )
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(cifpData);

        // Query with K prefix should still find the entry
        double withK = ApproachGateDatabase.GetMinInterceptDistanceNm("KTST", "10R", thresholdDisplacementNm: 0);
        double withoutK = ApproachGateDatabase.GetMinInterceptDistanceNm("TST", "10R", thresholdDisplacementNm: 0);

        Assert.Equal(withK, withoutK);
        Assert.NotEqual(7.0, withK); // Should not be default
    }

    /// <summary>
    /// The table is built from CIFP at startup, before any airport map exists, so its FAF distance runs
    /// to the pavement end. A displaced landing threshold sits that much further from the FAF, and the
    /// P/CG measures the gate from the landing threshold — so the minimum intercept grows by exactly the
    /// displacement, which is also the datum the phases measure the aircraft's distance on (issue #324).
    /// </summary>
    [Fact]
    public void GetMinInterceptDistanceNm_DisplacedThreshold_MovesTheGateOutByTheDisplacement()
    {
        using IDisposable gate = ScopeTst28L();

        const double displacementNm = 2537.0 / 6076.12;
        double undisplaced = ApproachGateDatabase.GetMinInterceptDistanceNm("TST", "28L", thresholdDisplacementNm: 0);
        double displaced = ApproachGateDatabase.GetMinInterceptDistanceNm("TST", "28L", displacementNm);

        Assert.Equal(undisplaced + displacementNm, displaced, precision: 3);
    }

    /// <summary>
    /// Below the 5 nm floor the gate is pinned to the landing threshold, so a displacement inside the
    /// floor's slack does not move it — the floor absorbs it until the FAF term takes over again.
    /// </summary>
    [Fact]
    public void GetMinInterceptDistanceNm_DisplacementInsideTheFloorSlack_LeavesTheGateAtTheFloor()
    {
        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("CLO", "36")] = "CLOSF" },
            new Dictionary<string, (double Lat, double Lon)> { ["CLOSF"] = (37.753, -122.22) }
        );

        NavigationDatabase navDb = TestNavDbFactory.WithRunways(
            TestRunwayFactory.Make(
                designator: "36",
                airportId: "CLO",
                thresholdLat: 37.72,
                thresholdLon: -122.22,
                endLat: 37.74,
                endLon: -122.22,
                heading: 360,
                elevationFt: 10,
                widthFt: 100
            )
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(cifpData);

        // FAF ~2 nm out: gate = max(2 + 1, 5) = 5. A 0.4 nm displacement makes it max(3.4, 5) = 5.
        Assert.Equal(7.0, ApproachGateDatabase.GetMinInterceptDistanceNm("CLO", "36", 2537.0 / 6076.12), precision: 0);
    }

    [Fact]
    public void GetMinInterceptDistanceNm_UnknownRunway_ReturnsDefault()
    {
        double result = ApproachGateDatabase.GetMinInterceptDistanceNm("NONEXISTENT", "99Z", thresholdDisplacementNm: 0);

        Assert.Equal(7.0, result);
    }

    /// <summary>
    /// The published FAF distance is the raw table value — FAF to pavement end — finished on the landing
    /// threshold exactly as the gate is: a displaced threshold sits that much further from the FAF, so the
    /// distance to the landing datum grows by the displacement.
    /// </summary>
    [Fact]
    public void GetFafDistanceNm_AddsDisplacementToPavementDistance()
    {
        using IDisposable gate = ScopeTst28L();

        const double displacementNm = 2537.0 / 6076.12;
        double? undisplaced = ApproachGateDatabase.GetFafDistanceNm("TST", "28L", thresholdDisplacementNm: 0);
        double? displaced = ApproachGateDatabase.GetFafDistanceNm("TST", "28L", displacementNm);

        Assert.NotNull(undisplaced);
        Assert.NotNull(displaced);
        Assert.Equal(GeoMath.DistanceNm(37.8, -122.2, 37.72, -122.22), undisplaced.Value, precision: 3);
        Assert.Equal(undisplaced.Value + displacementNm, displaced.Value, precision: 3);
    }

    [Fact]
    public void GetFafDistanceNm_UnknownRunway_IsNull()
    {
        using IDisposable gate = ScopeTst28L();

        Assert.NotNull(ApproachGateDatabase.GetFafDistanceNm("TST", "28L", thresholdDisplacementNm: 0));
        Assert.Null(ApproachGateDatabase.GetFafDistanceNm("TST", "10R", thresholdDisplacementNm: 0));
        Assert.Null(ApproachGateDatabase.GetFafDistanceNm("NONEXISTENT", "99Z", thresholdDisplacementNm: 0));
    }

    [Fact]
    public void InsideFafLimitNm_NoFaf_IsFiveNm() => Assert.Equal(5.0, ApproachGateDatabase.InsideFafLimitNm(null));

    [Fact]
    public void InsideFafLimitNm_FafInsideFive_IsTheFaf() => Assert.Equal(3.0, ApproachGateDatabase.InsideFafLimitNm(3.0));

    [Fact]
    public void InsideFafLimitNm_FafBeyondFive_IsFiveNm() => Assert.Equal(5.0, ApproachGateDatabase.InsideFafLimitNm(7.0));

    [Fact]
    public void Initialize_FafCloseToThreshold_UsesMinGateFloor()
    {
        // FAF at 2nm from threshold → gate = max(2+1, 5) = 5nm →
        // min intercept = 5 + 2 = 7nm
        double thresholdLat = 37.72;
        double thresholdLon = -122.22;
        // ~2nm north of threshold
        double fafLat = 37.753;
        double fafLon = -122.22;

        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("CLO", "36")] = "CLOSF" },
            new Dictionary<string, (double Lat, double Lon)> { ["CLOSF"] = (fafLat, fafLon) }
        );

        NavigationDatabase navDb = TestNavDbFactory.WithRunways(
            TestRunwayFactory.Make(
                designator: "36",
                airportId: "CLO",
                thresholdLat: thresholdLat,
                thresholdLon: thresholdLon,
                endLat: thresholdLat + 0.02,
                endLon: thresholdLon,
                heading: 360,
                elevationFt: 10,
                widthFt: 100
            )
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(cifpData);

        double result = ApproachGateDatabase.GetMinInterceptDistanceNm("CLO", "36", thresholdDisplacementNm: 0);

        // gate = max(~2+1, 5) = 5, min = 7
        Assert.Equal(7.0, result, precision: 0);
    }

    [Fact]
    public void GetFafDistanceNm_PacificAirport_FoundByIcaoAndFaaId()
    {
        // The CIFP files Honolulu as PHNL; a leading-K strip keyed it PHNL, so the FAA id HNL found no FAF.
        NavigationDatabase? real = TestVnasData.NavigationDb;
        if (real is null)
        {
            return;
        }

        var cifpData = new CifpParseResult(
            new Dictionary<(string Airport, string Runway), string> { [("PHNL", "08L")] = "HNLFX" },
            new Dictionary<string, (double Lat, double Lon)> { ["HNLFX"] = (21.30, -158.05) }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(real);
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(cifpData);

        double? byIcao = ApproachGateDatabase.GetFafDistanceNm("PHNL", "08L", thresholdDisplacementNm: 0);
        Assert.NotNull(byIcao);
        Assert.Equal(byIcao, ApproachGateDatabase.GetFafDistanceNm("HNL", "08L", thresholdDisplacementNm: 0));
    }
}
