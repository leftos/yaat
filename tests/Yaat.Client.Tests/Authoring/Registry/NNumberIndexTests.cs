using System.Text.Json;
using Xunit;
using Yaat.Client.Services.Registry;
using Yaat.Sim;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring.Registry;

/// <summary>
/// The N-number index over a real extract of the FAA releasable aircraft registry and the GeoNames US postal codes
/// (TestData/Registry, cut as its README says), typed through the real FAA aircraft characteristics data and the real
/// vNAS aircraft specs.
/// </summary>
public sealed class NNumberIndexTests
{
    /// <summary>Oakland (KOAK) aerodrome reference point.</summary>
    private static readonly LatLon Oakland = new(37.721278, -122.220722);

    /// <summary>Lone Pine (O26) aerodrome reference point, a rural field in the Owens Valley.</summary>
    private static readonly LatLon LonePine = new(36.587997, -118.052047);

    private static readonly string RegistryDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "Registry");

    /// <summary>N6605D's real MASTER values under a reordered header (with one column the index does not read).</summary>
    private const string ReorderedMaster =
        "STATUS CODE,COUNTRY,ZIP CODE,CITY,YEAR MFR,N-NUMBER,STATE,MFR MDL CODE\nV,US,945011234,ALAMEDA,1979,6605D,CA,2072434\n";

    private readonly NNumberIndex _index;

    public NNumberIndexTests()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        string specsPath = Path.Combine(AppContext.BaseDirectory, "TestData", "AircraftSpecs.json");
        List<AircraftSpecEntry> specs =
            JsonSerializer.Deserialize<List<AircraftSpecEntry>>(File.ReadAllText(specsPath))
            ?? throw new InvalidOperationException($"{specsPath} holds no aircraft specs.");
        var typeMatch = new RegistryTypeMatch(FaaAircraftDatabase.Records.Values, specs);
        using var master = new StreamReader(Path.Combine(RegistryDir, "MASTER.txt"));
        using var aircraftReference = new StreamReader(Path.Combine(RegistryDir, "ACFTREF.txt"));
        using var zipCentroids = new StreamReader(Path.Combine(RegistryDir, "US.txt"));
        _index = NNumberIndex.Build(master, aircraftReference, zipCentroids, typeMatch);
    }

    [Fact]
    public void CancelledRegistrations_AreDropped()
    {
        // Real Cessna 172 rows with STATUS CODE 7 (sale reported), each ZIP in the centroid file, and N25169 with 9 (revoked).
        string[] saleReported = ["N1097N", "N1157R", "N1415U"];

        Assert.DoesNotContain(_index.Entries, e => saleReported.Contains(e.NNumber));
        Assert.DoesNotContain(_index.Entries, e => e.NNumber == "N25169");
        // The extract's rows whose status is off the allow-list: four with 7, one with 9, the near-Oakland N3391 and N44145 (7) among them.
        Assert.Equal(6, _index.NotRegisteredCount);
    }

    /// <summary>
    /// The register this extract was cut from holds no row with an expired status (13, 16, 27) and only 27 with 29, so the
    /// allow-list itself is pinned.
    /// </summary>
    [Theory]
    [InlineData("13")] // Registration Expired
    [InlineData("16")] // Registration Expired - Pending Cancellation
    [InlineData("27")] // Registration Expired
    [InlineData("29")] // Registration Expired - Pending Cancellation
    public void ExpiredRegistrations_AreDropped(string statusCode) => Assert.DoesNotContain(statusCode, NNumberIndex.RegisteredStatusCodes);

    [Fact]
    public void RegisteredStatuses_AreKept()
    {
        // N1124M: a Cessna 172L with STATUS CODE R (registration pending); N100: a Piper J3C-65 with 25 (first renewal notice).
        Assert.Equal("C172", Assert.Single(_index.Entries, e => e.NNumber == "N1124M").IcaoType);
        Assert.Equal("J3", Assert.Single(_index.Entries, e => e.NNumber == "N100").IcaoType);
    }

    [Fact]
    public void ForeignOwner_IsDropped()
    {
        // N12336: a Cessna 172M owned in Germany (COUNTRY DE) whose postal code 64720 is also a US ZIP.
        Assert.DoesNotContain(_index.Entries, e => e.NNumber == "N12336");
        Assert.Equal(1, _index.ForeignCount);
    }

    [Fact]
    public void AKnownC172_ListsNearItsAirport_AndNotFarOutside()
    {
        // N6605D: a Cessna 172N registered in Alameda, CA 94501, a few miles from Oakland.
        NNumberEntry entry = Assert.Single(_index.Near(Oakland, 25, 400, null, true), e => e.NNumber == "N6605D");
        Assert.Equal("C172", entry.IcaoType);
        Assert.Equal("94501", entry.Zip);

        Assert.DoesNotContain(_index.Near(LonePine, 25, 400, null, true), e => e.NNumber == "N6605D");
    }

    [Fact]
    public void Results_AreOrderedByDistance()
    {
        IReadOnlyList<NNumberEntry> near = _index.Near(Oakland, 25, 400, null, false);
        Assert.True(near.Count > 10, $"only {near.Count} entries near Oakland");

        double[] distances = [.. near.Select(e => GeoMath.DistanceNm(Oakland, e.Centroid))];
        Assert.Equal(distances.Order(), distances);
        Assert.All(distances, d => Assert.True(d <= 25, $"{d} NM is outside the radius"));
    }

    [Fact]
    public void TypeFilter_IsExact()
    {
        IReadOnlyList<NNumberEntry> c172 = _index.Near(Oakland, 25, 400, "C172", true);
        Assert.NotEmpty(c172);
        Assert.All(c172, e => Assert.Equal("C172", e.IcaoType));

        Assert.Empty(_index.Near(Oakland, 25, 400, "C17", true));
    }

    [Fact]
    public void Helicopters_ExcludedByDefaultFlag()
    {
        // N2275Q: a Bell 206B (ACFTREF TYPE-ACFT 6, rotorcraft) registered in San Francisco; only the specs type it.
        NNumberEntry entry = Assert.Single(_index.Near(Oakland, 25, 400, null, false), e => e.NNumber == "N2275Q");
        Assert.Equal("B06", entry.IcaoType);
        Assert.True(entry.IsHelicopter);
        Assert.Equal(RegistryTypeSource.AircraftSpecs, entry.TypeSource);

        Assert.DoesNotContain(_index.Near(Oakland, 25, 400, null, true), e => e.NNumber == "N2275Q");
    }

    [Fact]
    public void PiperPa28_IsTypedThroughTheSpecsFallback()
    {
        // N109LD: a Piper PA-28-181 in Alameda; the FAA data names the P28A "Piper Cherokee", with no model number to match.
        NNumberEntry entry = Assert.Single(_index.Entries, e => e.NNumber == "N109LD");
        Assert.Equal("P28A", entry.IcaoType);
        Assert.Equal(RegistryTypeSource.AircraftSpecs, entry.TypeSource);
    }

    [Fact]
    public void FaaData_WinsOverTheSpecs()
    {
        // N6605D: a Cessna 172N, which both the FAA data ("Cessna Skyhawk 172/Cutlass") and the specs ("172") type.
        NNumberEntry entry = Assert.Single(_index.Entries, e => e.NNumber == "N6605D");
        Assert.Equal("C172", entry.IcaoType);
        Assert.Equal(RegistryTypeSource.FaaAircraftData, entry.TypeSource);
    }

    /// <summary>Real registrations whose model a shorter or looser key used to type wrongly.</summary>
    [Theory]
    [InlineData("N100", "J3")] // PIPER J3C-65, not PAY3 through a one-character "3"
    [InlineData("N122W", "J4")] // PIPER J4A, not P28T through a one-character "4"
    [InlineData("N1044M", "B350")] // TEXTRON AVIATION B300, not COL3 through the Lancair-Cessna "300"
    [InlineData("N100QB", "C82R")] // CESSNA R182
    [InlineData("N10004", "C82S")] // CESSNA T182T
    [InlineData("N100KA", "T206")] // CESSNA T206H
    [InlineData("N101PA", "BT36")] // BEECH A36TC
    public void Model_TakesItsOwnType(string nNumber, string icaoType) =>
        Assert.Equal(icaoType, Assert.Single(_index.Entries, e => e.NNumber == nNumber).IcaoType);

    /// <summary>Real registrations no key types for certain: a wrong type is worse than none.</summary>
    [Theory]
    [InlineData("N1214N")] // GRUMMAN J2F6 (Duck): no source names it
    [InlineData("N100TB")] // BEECH 35-B33: "35" is the Bonanza 35, "B33" the Debonair
    [InlineData("N100WB")] // BEECH 65-A90: "65" is the Queen Air, "A90" the King Air
    [InlineData("N108UC")] // PIPER PA-31T: the Cheyenne, not the PA-31 Navajo the "PA31" key names
    public void AmbiguousOrUnknownModel_IsDropped(string nNumber) => Assert.DoesNotContain(_index.Entries, e => e.NNumber == nNumber);

    [Fact]
    public void UnknownZip_IsDropped()
    {
        // Real US-owned Cessna 172 rows whose ZIP (an APO, Fort Totten ND, Carlsbad CA) the US postal-code file does not carry.
        string[] noCentroid = ["N1104F", "N2763U", "N3905Q"];

        Assert.DoesNotContain(_index.Entries, e => noCentroid.Contains(e.NNumber));
        Assert.Equal(noCentroid.Length, _index.NoCentroidCount);
    }

    [Fact]
    public void UnmatchedMakeModel_IsDropped()
    {
        // N9339G: a Buckeye powered parachute in Lone Pine; neither the FAA data nor the specs know a Buckeye maker.
        Assert.DoesNotContain(_index.Entries, e => e.NNumber == "N9339G");
        Assert.True(_index.UnmatchedCount > 0);

        int matched = _index.Entries.Count + _index.NoCentroidCount;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"match rate: {matched}/{matched + _index.UnmatchedCount} ({100.0 * matched / (matched + _index.UnmatchedCount):F1}%)"
        );
    }

    [Fact]
    public void NNumber_IsNPlusTheRegistryNumber()
    {
        Assert.Contains(_index.Entries, e => e.NNumber == "N6605D");
        Assert.Contains(_index.Entries, e => e.NNumber == "N6MB");
        Assert.All(_index.Entries, e => Assert.StartsWith("N", e.NNumber, StringComparison.Ordinal));
    }

    [Fact]
    public void MaxRows_Caps()
    {
        IReadOnlyList<NNumberEntry> all = _index.Near(Oakland, 25, 400, null, true);
        IReadOnlyList<NNumberEntry> five = _index.Near(Oakland, 25, 5, null, true);

        Assert.Equal(5, five.Count);
        Assert.Equal(all.Take(5), five);
    }

    [Fact]
    public void MasterColumns_AreReadByHeaderName()
    {
        RegistryMasterRow row = Assert.Single(RegistryParser.ReadMaster(new StringReader(ReorderedMaster)));

        Assert.Equal(new RegistryMasterRow("6605D", "2072434", "ALAMEDA", "CA", "94501", "V", "US"), row);
    }

    [Fact]
    public void MasterWithoutAColumnTheIndexReads_Throws()
    {
        string withoutStatus = ReorderedMaster.Replace("STATUS CODE,", "", StringComparison.Ordinal);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RegistryParser.ReadMaster(new StringReader(withoutStatus)));
        Assert.Contains("STATUS CODE", error.Message, StringComparison.Ordinal);
    }
}
