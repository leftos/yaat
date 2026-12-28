using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests;

/// <summary>
/// Tests for <see cref="AirportSidecarCatalog"/> — airport-keyed lookup over the unified per-airport
/// sidecars, accepting both ICAO ("KOAK") and FAA ("OAK") forms. Replaces the former separate
/// AvoidTaxiwayCatalog and TaxiRouteCatalog tests.
/// </summary>
public class AirportSidecarCatalogTests
{
    public AirportSidecarCatalogTests()
    {
        // The real-layout route-resolution tests below consult NavigationDatabase.Instance via
        // TaxiPathfinder's variant resolver, so the real NavData/CIFP must be loaded.
        TestVnasData.EnsureInitialized();
    }

    private static AirportSidecarCatalog SampleAvoid() =>
        new([
            new AirportSidecar("KOAK") { AvoidTaxiways = [new AvoidTaxiwayEntry { Name = "S" }] },
            new AirportSidecar("OAK") { AvoidTaxiways = [new AvoidTaxiwayEntry { Name = "Q3" }] },
        ]);

    [Theory]
    [InlineData("OAK", "1", true)]
    [InlineData("koak", "1", true)]
    [InlineData("OAK", "1A", false)]
    [InlineData("OAK", "14", false)]
    [InlineData("OAK", "41-11", true)]
    [InlineData("KOAK", "b12", true)]
    [InlineData("OAK", "41", false)]
    [InlineData("KSFO", "1", false)]
    [InlineData("", "1", false)]
    public void IsPushbackAtDiscretion_ExactOrPrefix_ByEitherIdForm(string airportId, string stand, bool expected)
    {
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KOAK") { PushbackAtDiscretionStands = ["1", "41-*", "B*"] }]);

        Assert.Equal(expected, catalog.IsPushbackAtDiscretion(airportId, stand));
    }

    [Fact]
    public void IsPushbackAtDiscretion_TwoFilesForOneAirport_UnionThem()
    {
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK") { PushbackAtDiscretionStands = ["29"] },
            new AirportSidecar("OAK") { PushbackAtDiscretionStands = ["31"] },
        ]);

        Assert.True(catalog.IsPushbackAtDiscretion("OAK", "29"));
        Assert.True(catalog.IsPushbackAtDiscretion("KOAK", "31"));
    }

    private static AirportSidecarCatalog SampleRoutes() =>
        new([
            new AirportSidecar("KOAK")
            {
                TaxiRoutes =
                [
                    new TaxiRouteDefinition
                    {
                        AirportId = "KOAK",
                        Name = "DEP 30 via W",
                        Path = "W",
                        DestinationRunway = "30",
                    },
                    new TaxiRouteDefinition
                    {
                        AirportId = "KOAK",
                        Name = "DEP 28L via K-W",
                        Path = "K W",
                        DestinationRunway = "28L",
                    },
                ],
            },
            new AirportSidecar("KSFO")
            {
                TaxiRoutes =
                [
                    new TaxiRouteDefinition
                    {
                        AirportId = "KSFO",
                        Name = "DEP 1L via B-M1",
                        Path = "B M1",
                        DestinationRunway = "1L",
                    },
                ],
            },
        ]);

    [Fact]
    public void GetAvoidedTaxiways_AcceptsBothIcaoAndFaa()
    {
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KOAK") { AvoidTaxiways = [new AvoidTaxiwayEntry { Name = "S" }] }]);

        Assert.Contains("S", catalog.GetAvoidedTaxiways("KOAK"));
        Assert.Contains("S", catalog.GetAvoidedTaxiways("OAK"));
        Assert.Contains("s", catalog.GetAvoidedTaxiways("oak")); // case-insensitive membership
    }

    [Fact]
    public void GetAvoidedTaxiways_CombinesEntriesForSameAirportAcrossFiles()
    {
        IReadOnlySet<string> avoided = SampleAvoid().GetAvoidedTaxiways("KOAK");

        Assert.Contains("S", avoided);
        Assert.Contains("Q3", avoided);
        Assert.Equal(2, avoided.Count);
    }

    [Fact]
    public void GetAvoidedTaxiways_UnknownAirport_ReturnsEmptyNeverNull()
    {
        IReadOnlySet<string> avoided = SampleAvoid().GetAvoidedTaxiways("KSFO");
        Assert.NotNull(avoided);
        Assert.Empty(avoided);
    }

    [Fact]
    public void GetTaxiRoutes_AcceptsBothIcaoAndFaa()
    {
        AirportSidecarCatalog catalog = SampleRoutes();

        Assert.Equal(2, catalog.GetTaxiRoutes("KOAK").Count);
        Assert.Equal(2, catalog.GetTaxiRoutes("OAK").Count);
        Assert.Equal(2, catalog.GetTaxiRoutes("koak").Count);
        Assert.Single(catalog.GetTaxiRoutes("KSFO"));
        Assert.Single(catalog.GetTaxiRoutes("SFO"));
    }

    [Fact]
    public void GetTaxiRoutes_UnknownAirport_ReturnsEmpty()
    {
        AirportSidecarCatalog catalog = SampleRoutes();

        Assert.Empty(catalog.GetTaxiRoutes("KXXX"));
        Assert.Empty(catalog.GetTaxiRoutes(""));
    }

    [Fact]
    public void Empty_ReturnsEmptyForAnyAirport()
    {
        Assert.Empty(AirportSidecarCatalog.Empty.GetAvoidedTaxiways("KOAK"));
        Assert.Empty(AirportSidecarCatalog.Empty.GetAvoidedTaxiways(""));
        Assert.Empty(AirportSidecarCatalog.Empty.GetTaxiRoutes("KOAK"));
        Assert.Empty(AirportSidecarCatalog.Empty.GetOneWayConstraints("KOAK"));
    }

    [Fact]
    public void GetClimbOut_ARunwayEntryBeatsTheAirportDefault_ByIcaoAndFaaAndPaddedDesignator()
    {
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK")
            {
                ClimbOuts = [new ClimbOutInstruction("09L", 90, 3000, null), new ClimbOutInstruction(null, null, 2500, null)],
            },
        ]);

        Assert.Equal(3000, catalog.GetClimbOut("OAK", "09L")?.AltitudeFt);
        Assert.Equal(3000, catalog.GetClimbOut("KOAK", "9l")?.AltitudeFt);
        Assert.Equal(2500, catalog.GetClimbOut("OAK", "28R")?.AltitudeFt);
    }

    [Fact]
    public void GetClimbOut_NoEntryForTheRunwayAndNoDefault_ReturnsNull()
    {
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KOAK") { ClimbOuts = [new ClimbOutInstruction("30", null, 3000, null)] }]);

        Assert.Null(catalog.GetClimbOut("OAK", "28R"));
        Assert.Null(catalog.GetClimbOut("SFO", "30"));
        Assert.Null(catalog.GetClimbOut("", "30"));
    }

    [Fact]
    public void GetClimbOut_AcrossFiles_TheLastOneWinsPerRunwayAndForTheDefault()
    {
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK")
            {
                ClimbOuts =
                [
                    new ClimbOutInstruction("30", null, 3000, null),
                    new ClimbOutInstruction("28R", null, 3500, null),
                    new ClimbOutInstruction(null, null, 2500, null),
                ],
            },
            new AirportSidecar("OAK")
            {
                ClimbOuts = [new ClimbOutInstruction("30", 310, 4000, null), new ClimbOutInstruction(null, null, 2000, null)],
            },
        ]);

        Assert.Equal(new ClimbOutInstruction("30", 310, 4000, null), catalog.GetClimbOut("OAK", "30"));
        Assert.Equal(3500, catalog.GetClimbOut("OAK", "28R")?.AltitudeFt);
        Assert.Equal(2000, catalog.GetClimbOut("OAK", "12")?.AltitudeFt);
    }

    /// <summary>
    /// The ASDE-X landing-taxiway list: null when no sidecar declares it (any taxiway alerts), an empty set when one declares
    /// none, and case-insensitive membership either way, by ICAO and FAA alike.
    /// </summary>
    [Fact]
    public void GetAsdexLandingTaxiways_NullWhenAbsent_EmptyStaysEmpty_CaseInsensitiveMembership()
    {
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK") { AsdexLandingTaxiways = new HashSet<string>(["A"], StringComparer.OrdinalIgnoreCase) },
            new AirportSidecar("KSFO") { AsdexLandingTaxiways = new HashSet<string>(StringComparer.OrdinalIgnoreCase) },
        ]);

        IReadOnlySet<string>? oak = catalog.GetAsdexLandingTaxiways("OAK");
        Assert.NotNull(oak);
        Assert.Contains("a", oak);

        IReadOnlySet<string>? sfo = catalog.GetAsdexLandingTaxiways("SFO");
        Assert.NotNull(sfo);
        Assert.Empty(sfo);

        Assert.Null(catalog.GetAsdexLandingTaxiways("KLAX"));
        Assert.Null(catalog.GetAsdexLandingTaxiways(""));
        Assert.Null(AirportSidecarCatalog.Empty.GetAsdexLandingTaxiways("KOAK"));
    }

    /// <summary>Two sidecars for one airport union their ASDE-X landing taxiways, the rule every other name set here follows.</summary>
    [Fact]
    public void GetAsdexLandingTaxiways_TwoFilesForOneAirport_UnionThem()
    {
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK") { AsdexLandingTaxiways = new HashSet<string>(["A"], StringComparer.OrdinalIgnoreCase) },
            new AirportSidecar("OAK") { AsdexLandingTaxiways = new HashSet<string>(["B"], StringComparer.OrdinalIgnoreCase) },
        ]);

        IReadOnlySet<string>? taxiways = catalog.GetAsdexLandingTaxiways("KOAK");
        Assert.NotNull(taxiways);
        Assert.Equal(2, taxiways.Count);
        Assert.Contains("A", taxiways);
        Assert.Contains("B", taxiways);
    }

    /// <summary>
    /// The catalog keeps its own case-insensitive set, so a file's list matches the layout's spelling whatever case it was authored
    /// in, even when it is handed a case-sensitive set.
    /// </summary>
    [Fact]
    public void GetAsdexLandingTaxiways_KeepsACaseInsensitiveSet()
    {
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KOAK") { AsdexLandingTaxiways = new HashSet<string>(["A"]) }]);

        IReadOnlySet<string>? taxiways = catalog.GetAsdexLandingTaxiways("OAK");
        Assert.NotNull(taxiways);
        Assert.Contains("a", taxiways);
    }

    /// <summary>Stand-departure area rules from several files for one airport concatenate in load order, by ICAO and FAA alike.</summary>
    [Fact]
    public void GetStandDepartureAreas_ConcatenatesFilesInLoadOrder()
    {
        var first = new StandDepartureArea("28R", ExitSide.Right, StandDeparture.TaxiOut, "North Field");
        var second = new StandDepartureArea("10R", ExitSide.Right, StandDeparture.Either, null);
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KOAK") { StandDepartureAreas = [first] },
            new AirportSidecar("OAK") { StandDepartureAreas = [second] },
        ]);

        Assert.Equal([first, second], catalog.GetStandDepartureAreas("KOAK"));
        Assert.Equal([first, second], catalog.GetStandDepartureAreas("oak"));
        Assert.Empty(catalog.GetStandDepartureAreas("KSFO"));
        Assert.Empty(catalog.GetStandDepartureAreas(""));
    }

    /// <summary>Spot-edge chains from several files for one airport concatenate in load order, by ICAO and FAA alike.</summary>
    [Fact]
    public void GetSpotEdges_ConcatenatesFilesInLoadOrder()
    {
        SpotEdgeChain first = SpotChain("RAMP", "1", "2", notes: null);
        SpotEdgeChain second = SpotChain("N8", "3", "4", notes: null);
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KMIA") { SpotEdges = [first] },
            new AirportSidecar("MIA") { SpotEdges = [second] },
        ]);

        Assert.Equal([first, second], catalog.GetSpotEdges("KMIA"));
        Assert.Equal([first, second], catalog.GetSpotEdges("mia"));
    }

    /// <summary>A chain with the same name and path as one an earlier file merged replaces it, so it appears once.</summary>
    [Fact]
    public void GetSpotEdges_IdenticalChainAcrossFiles_AppearsOnceLastWins()
    {
        SpotEdgeChain first = SpotChain("RAMP", "1", "2", notes: "first");
        SpotEdgeChain other = SpotChain("RAMP", "3", "4", notes: null);
        SpotEdgeChain again = SpotChain("RAMP", "1", "2", notes: "again");
        var catalog = new AirportSidecarCatalog([
            new AirportSidecar("KMIA") { SpotEdges = [first, other] },
            new AirportSidecar("KMIA") { SpotEdges = [again] },
        ]);

        Assert.Equal([again, other], catalog.GetSpotEdges("KMIA"));
    }

    /// <summary>An airport no sidecar gives spot edges, or a blank id, has none.</summary>
    [Fact]
    public void GetSpotEdges_UnknownAirport_IsEmpty()
    {
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KMIA") { SpotEdges = [SpotChain("RAMP", "1", "2", notes: null)] }]);

        Assert.Empty(catalog.GetSpotEdges("KSFO"));
        Assert.Empty(catalog.GetSpotEdges(""));
    }

    /// <summary>A chain of the given name joining two spots.</summary>
    private static SpotEdgeChain SpotChain(string name, string fromSpot, string toSpot, string? notes) =>
        new(
            name,
            [
                new SpotEdgePoint(SpotEdgePointKind.Spot, fromSpot, null, null, null, null),
                new SpotEdgePoint(SpotEdgePointKind.Spot, toSpot, null, null, null, null),
            ],
            notes
        );

    [Fact]
    public void GetOneWayConstraints_ByIcaoAndFaa()
    {
        var constraint = new OneWayConstraint(
            [new OneWayPoint(37.61, -122.39, "A"), new OneWayPoint(37.62, -122.38, "A")],
            BlockBoth: false,
            Notes: null,
            ExemptWakeClasses: new HashSet<WakeTurbulenceData.WakeClass>()
        );
        var catalog = new AirportSidecarCatalog([new AirportSidecar("KSFO") { OneWayEdges = [constraint] }]);

        Assert.Single(catalog.GetOneWayConstraints("KSFO"));
        Assert.Single(catalog.GetOneWayConstraints("SFO"));
        Assert.Empty(catalog.GetOneWayConstraints("KOAK"));
    }

    [Fact]
    public void OakDepartureRoute_ResolvesAgainstRealLayout()
    {
        // Validate the catalog's KOAK W→30 route resolves through TaxiPathfinder against the real OAK
        // ground layout — the same call the UI menu builder makes to filter applicable routes.
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        if (layout is null)
        {
            return; // TestData GeoJSON not present
        }

        GroundNode? startNode = layout.Nodes.Values.FirstOrDefault(n => n.Edges.Any(e => e.MatchesTaxiway("W")));
        Assert.NotNull(startNode);

        TaxiRouteDefinition route = SampleRoutes().GetTaxiRoutes("KOAK").First(r => r.Name == "DEP 30 via W");

        TaxiRoute? resolved = TaxiPathfinder.ResolveExplicitPath(
            layout,
            startNode!.Id,
            route.GetPathTokens(),
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("B738"),
                DestinationRunway = route.DestinationRunway,
            },
            new TaxiClass(AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );

        Assert.NotNull(resolved);
        Assert.Null(failReason);
        Assert.NotEmpty(resolved!.Segments);
    }

    [Fact]
    public void BogusRoute_FailsToResolveAgainstRealLayout()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? startNode = layout.Nodes.Values.FirstOrDefault(n => n.Edges.Any(e => e.MatchesTaxiway("W")));
        Assert.NotNull(startNode);

        var bogus = new TaxiRouteDefinition
        {
            AirportId = "KOAK",
            Name = "Nonsense",
            Path = "ZZZ",
        };

        TaxiRoute? resolved = TaxiPathfinder.ResolveExplicitPath(
            layout,
            startNode!.Id,
            bogus.GetPathTokens(),
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("B738"),
            },
            new TaxiClass(AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );

        Assert.True(resolved is null || failReason is not null, "Bogus taxiway must not resolve to a valid route");
    }
}
