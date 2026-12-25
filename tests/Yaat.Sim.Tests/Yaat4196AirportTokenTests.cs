using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-4196: a navigation token (DCT, a filed route, an obstacle departure leg) names an airport only by its ICAO id, so the
/// bare pure-letter FAA id of an airport that has one (PAO for KPAO) names nothing there, and a navaid the navigation data lacks
/// is refused instead of becoming the airport. Places named on the scope, in an ERAM location or as a spawn point keep naming
/// the airport by any of its ids.
/// </summary>
public class Yaat4196AirportTokenTests
{
    private static readonly Lazy<Yaat.Sim.Proto.NavDataSet> PinnedNavData = new(() =>
        Yaat.Sim.Proto.NavDataSet.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "NavData.dat")))
    );

    private readonly ITestOutputHelper _output;

    private const double KsqlLat = 37.51186;
    private const double KsqlLon = -122.24953;

    public Yaat4196AirportTokenTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static NavigationDatabase NavDb => TestVnasData.NavigationDb!;

    private static LatLon Airport(string id) =>
        NavDb.GetAirportPosition(id) is { } p ? new LatLon(p.Lat, p.Lon) : throw new InvalidOperationException(id);

    /// <summary>The pinned NavData fix of <paramref name="id"/> nearest its airport's reference point, and its distance from it.</summary>
    private (LatLon Fix, double DistanceNm) NearestNavDataFix(string id)
    {
        LatLon airport = Airport(id);
        (LatLon Fix, double DistanceNm) nearest = PinnedNavData
            .Value.Fixes.Where(f => (f.Location is not null) && string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase))
            .Select(f => new LatLon(f.Location.Lat, f.Location.Lon))
            .Select(fix => (fix, GeoMath.DistanceNm(airport, fix)))
            .MinBy(candidate => candidate.Item2);
        _output.WriteLine($"Nearest NavData fix {id}: {nearest.Fix} at {nearest.DistanceNm:F3} nm from the airport {id}");
        return nearest;
    }

    /// <summary>
    /// The owner's example: the pinned NavData fix IAD lies within 1 nm of Washington Dulles, so DCT IAD flies to that fix
    /// rather than the KIAD airport point.
    /// </summary>
    [Fact]
    public void Dct_BareFaaIdWithANavDataFixWithinOneNmOfItsAirport_IsThatFix()
    {
        (LatLon fix, double distanceNm) = NearestNavDataFix("IAD");
        Assert.True(distanceNm <= 1.0, $"The pinned NavData fix IAD lies {distanceNm:F3} nm from KIAD");

        ParseResult<ParsedCommand> parsed = CommandParser.Parse("DCT IAD");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        DirectToCommand direct = Assert.IsType<DirectToCommand>(parsed.Value);
        ResolvedFix resolved = Assert.Single(direct.Fixes);
        Assert.Equal(fix, new LatLon(resolved.Lat, resolved.Lon));
        Assert.NotEqual(Airport("KIAD"), new LatLon(resolved.Lat, resolved.Lon));
    }

    /// <summary>CCR's leftover NavData fix lies about 3 nm from KCCR, beyond the 1 nm the owner allows, so DCT CCR stays refused.</summary>
    [Fact]
    public void Dct_BareFaaIdWhoseNavDataFixLiesBeyondOneNm_IsRefusedAsAnUnknownFix()
    {
        (_, double distanceNm) = NearestNavDataFix("CCR");
        Assert.True(distanceNm > 1.0, $"The pinned NavData fix CCR lies {distanceNm:F3} nm from KCCR");

        ParseResult<ParsedCommand> parsed = CommandParser.Parse("DCT CCR");

        Assert.False(parsed.IsSuccess);
        Assert.Contains("CCR", parsed.Reason);
        Assert.Contains("not found", parsed.Reason);
    }

    [Fact]
    public void AllFixNames_HoldsAFixWithinOneNmOfItsAirport_AndNotOneBeyond()
    {
        Assert.Contains("IAD", NavDb.AllFixNames);
        Assert.DoesNotContain("CCR", NavDb.AllFixNames);
    }

    [Fact]
    public void Dct_BareFaaIdOfAnIcaoAirport_IsRefusedAsAnUnknownFix()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("DCT PAO");

        Assert.False(parsed.IsSuccess);
        Assert.Contains("PAO", parsed.Reason);
        Assert.Contains("not found", parsed.Reason);
    }

    [Theory]
    [InlineData("DCT KPAO")]
    [InlineData("DCT O27")]
    public void Dct_IcaoIdOrDigitLid_IsAccepted(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);

        Assert.True(parsed.IsSuccess, parsed.Reason);
    }

    [Fact]
    public void Warp_BareFaaIdOfAnIcaoAirport_IsTheAirport()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("WARP PAO 360 30 110");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        WarpCommand warp = Assert.IsType<WarpCommand>(parsed.Value);
        Assert.Equal(Airport("PAO"), new LatLon(warp.Latitude, warp.Longitude));
    }

    [Fact]
    public void Warp_FrdAnchoredOnABareFaaIdOfAnIcaoAirport_IsOffTheAirport()
    {
        LatLon? expected = FrdResolver.ResolveLocation("PAO090005", NavDb);
        Assert.NotNull(expected);

        ParseResult<ParsedCommand> parsed = CommandParser.Parse("WARP PAO090005 360 30 110");

        Assert.True(parsed.IsSuccess, parsed.Reason);
        WarpCommand warp = Assert.IsType<WarpCommand>(parsed.Value);
        Assert.Equal(expected.Value, new LatLon(warp.Latitude, warp.Longitude));
    }

    [Fact]
    public void FiledRoute_BareFaaIdOfAnIcaoAirport_IsDroppedAsAnUnknownFix()
    {
        using IDisposable _ = NavigationDatabase.ScopedOverride(NavDb);
        var aircraft = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            Position = new LatLon(KsqlLat, KsqlLon),
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Route = "PAO SJC",
                Departure = "KSQL",
                Destination = "KRHV",
            },
        };

        DepartureRouteResult? result = DepartureClearanceHandler.ResolveDepartureRoute(new DefaultDeparture(), aircraft, null);

        Assert.NotNull(result);
        Assert.Equal(["SJC"], result.Targets.Select(t => t.Name));
    }

    /// <summary>
    /// The committed KCCR obstacle departure flies direct CCR VOR/DME, which the pinned navigation data no longer carries: the
    /// departure is refused, and so never offered, rather than flown to Buchanan Field.
    /// </summary>
    [Fact]
    public void Odp_LegNamingAFixTheNavigationDataLacks_IsRefused()
    {
        var request = new OdpRequest("KCCR", "KCCR", "SAC", "IFR", "N123AB", null, "C172", "KSAC");

        OdpCheck check = OdpAvailability.Odp(request, "19R");

        Assert.Equal("The runway 19R obstacle departure at KCCR names CCR, which YAAT cannot find in its navigation data", check.Refusal);
    }

    [Fact]
    public void EramLocation_BareFaaId_IsTheAirport()
    {
        LatLon pao = Airport("PAO");

        Assert.Equal(pao, EramFixResolver.ParseLocation("PAO", NavDb));
        Assert.Equal(5.0, GeoMath.DistanceNm(pao, EramFixResolver.ParseLocation("PAO090005", NavDb)!.Value), 1);
    }

    [Fact]
    public void ScenarioFixStart_BareFaaId_IsTheAirport()
    {
        var aircraft = new ScenarioAircraft
        {
            AircraftId = "N123AB",
            StartingConditions = new StartingConditions { Type = "FixOrFrd", Fix = "PAO" },
        };

        Assert.True(ScenarioLoader.WillLoad(aircraft));
    }

    [Fact]
    public void AddAtFix_BareFaaId_SpawnsOverTheAirport()
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse("I S P @PAO 030", checksNavaidCapability: true);
        Assert.Null(parseError);
        Assert.NotNull(request);

        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: "KSQL",
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );

        Assert.True(ac is not null, error);
        Assert.True(GeoMath.DistanceNm(Airport("PAO"), ac.Position) < 0.1);
    }
}
