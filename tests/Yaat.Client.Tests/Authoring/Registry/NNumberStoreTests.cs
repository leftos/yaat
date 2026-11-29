using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xunit;
using Yaat.Client.Services.Registry;
using Yaat.Sim;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring.Registry;

/// <summary>
/// The SQLite N-number store over the same real registry extract the index tests read (TestData/Registry), checked
/// against <see cref="NNumberIndex"/> as the reference: one builder feeds both, and both answer Near alike.
/// </summary>
public sealed class NNumberStoreTests : IDisposable
{
    /// <summary>Oakland (KOAK) aerodrome reference point.</summary>
    private static readonly LatLon Oakland = new(37.721278, -122.220722);

    /// <summary>Lone Pine (O26) aerodrome reference point, a rural field in the Owens Valley.</summary>
    private static readonly LatLon LonePine = new(36.587997, -118.052047);

    /// <summary>
    /// Hayward (KHWD) aerodrome reference point: the fixture's rows lie in discs around Oakland and Lone Pine, so only an
    /// airport off their centres has rows in its box corners and rows east or west of the latitude span.
    /// </summary>
    private static readonly LatLon Hayward = new(37.658889, -122.121667);

    private static readonly DateTimeOffset BuiltUtc = new(2026, 11, 27, 18, 30, 0, TimeSpan.Zero);

    private static readonly string RegistryDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "Registry");

    /// <summary>The type filters every parity case runs: none, blank, exact, another case with padding, and a type no row has.</summary>
    private static readonly string?[] TypeFilters = [null, "  ", "C172", " c172 ", "C17"];

    private readonly string _dir = YaatPaths.Combine("nnumber-store-tests", Guid.NewGuid().ToString("N"));
    private readonly RegistryTypeMatch _typeMatch;
    private readonly NNumberIndex _index;
    private readonly string _path;

    public NNumberStoreTests()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        string specsPath = Path.Combine(AppContext.BaseDirectory, "TestData", "AircraftSpecs.json");
        List<AircraftSpecEntry> specs =
            JsonSerializer.Deserialize<List<AircraftSpecEntry>>(File.ReadAllText(specsPath))
            ?? throw new InvalidOperationException($"{specsPath} holds no aircraft specs.");
        _typeMatch = new RegistryTypeMatch(FaaAircraftDatabase.Records.Values, specs);
        using (var readers = Readers.Open())
        {
            _index = NNumberIndex.Build(readers.Master, readers.AircraftReference, readers.ZipCentroids, _typeMatch);
        }

        _path = Path.Combine(_dir, "nnumber.sqlite");
        WriteStore(_path);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("KOAK", 10)]
    [InlineData("KOAK", 25)]
    [InlineData("KOAK", 100)]
    [InlineData("O26", 10)]
    [InlineData("O26", 25)]
    [InlineData("O26", 100)]
    [InlineData("KHWD", 15)]
    public void Near_EqualsTheIndex(string airportId, double radiusNm)
    {
        LatLon airport = airportId switch
        {
            "KOAK" => Oakland,
            "KHWD" => Hayward,
            "O26" => LonePine,
            _ => throw new ArgumentOutOfRangeException(nameof(airportId), airportId, "no aerodrome reference point for this test"),
        };
        using var store = NNumberStore.Open(_path);

        int unfilteredHits = _index.Near(airport, radiusNm, int.MaxValue, null, false).Count;
        Assert.True(unfilteredHits > 1, $"only {unfilteredHits} entries within {radiusNm} NM of {airportId}");
        int fewerRows = unfilteredHits / 2;

        foreach (string? type in TypeFilters)
        {
            foreach (bool excludeHelicopters in new[] { false, true })
            {
                foreach (int maxRows in new[] { 400, fewerRows, 0 })
                {
                    Assert.Equal(
                        _index.Near(airport, radiusNm, maxRows, type, excludeHelicopters),
                        store.Near(airport, radiusNm, maxRows, type, excludeHelicopters)
                    );
                }
            }
        }
    }

    [Fact]
    public void BoxCornerBeyondTheRadius_IsExcluded()
    {
        const double radiusNm = 15;
        var box = NNumberStore.GeoBox.Around(Hayward, radiusNm);
        NNumberEntry[] corners = [.. _index.Entries.Where(e => box.Contains(e.Centroid) && (GeoMath.DistanceNm(Hayward, e.Centroid) > radiusNm))];
        Assert.NotEmpty(corners);

        using var store = NNumberStore.Open(_path);
        IReadOnlyList<NNumberEntry> near = store.Near(Hayward, radiusNm, int.MaxValue, null, false);

        Assert.All(corners, c => Assert.DoesNotContain(c, near));
    }

    [Fact]
    public void RowAtExactlyTheRadius_IsKept()
    {
        NNumberEntry farthest = _index.Near(Oakland, 25, int.MaxValue, null, false)[^1];
        double radiusNm = GeoMath.DistanceNm(Oakland, farthest.Centroid);

        using var store = NNumberStore.Open(_path);

        Assert.Equal(farthest, store.Near(Oakland, radiusNm, int.MaxValue, null, false)[^1]);
    }

    /// <summary>A degree of longitude is shorter than one of latitude off the equator, so the box widens east and west.</summary>
    [Fact]
    public void RowFartherEastOrWestThanTheLatitudeSpan_IsFound()
    {
        const double radiusNm = 15;
        NNumberEntry[] wide =
        [
            .. _index.Near(Hayward, radiusNm, int.MaxValue, null, false).Where(e => Math.Abs(e.Centroid.Lon - Hayward.Lon) > (radiusNm / 60)),
        ];
        Assert.NotEmpty(wide);

        using var store = NNumberStore.Open(_path);
        IReadOnlyList<NNumberEntry> near = store.Near(Hayward, radiusNm, int.MaxValue, null, false);

        Assert.All(wide, e => Assert.Contains(e, near));
    }

    [Fact]
    public void Box_WidensTowardThePole_AndClampsAtIt()
    {
        var oakland = NNumberStore.GeoBox.Around(Oakland, 25);
        var barrow = NNumberStore.GeoBox.Around(new LatLon(71.285446, -156.766003), 25);
        var pole = NNumberStore.GeoBox.Around(new LatLon(89.9, 0), 25);

        Assert.Equal(25.0 / 60, oakland.MaxLat - Oakland.Lat, 9);
        Assert.True((barrow.MaxLon - barrow.MinLon) > (oakland.MaxLon - oakland.MinLon));
        Assert.Equal((25.0 / 60) / Math.Cos(barrow.MaxLat * Math.PI / 180), barrow.MaxLon - (-156.766003), 9);
        Assert.Equal(90, pole.MaxLat);
        Assert.Equal((-180.0, 180.0), (pole.MinLon, pole.MaxLon));
    }

    [Fact]
    public void Box_CrossingTheAntimeridian_SpansEveryLongitude()
    {
        var aleutians = NNumberStore.GeoBox.Around(new LatLon(51.5, 179.8), 25);

        Assert.Equal((-180.0, 180.0), (aleutians.MinLon, aleutians.MaxLon));
    }

    [Fact]
    public void Meta_HoldsBuiltUtc_AndTheIndexCounts()
    {
        using var store = NNumberStore.Open(_path);

        Assert.Equal(BuiltUtc, store.Info.BuiltUtc);
        Assert.Equal(NNumberStore.SchemaVersion, store.Info.SchemaVersion);
        Assert.Equal(_index.Entries.Count, store.Info.Kept);
        Assert.Equal(_index.NotRegisteredCount, store.Info.NotRegistered);
        Assert.Equal(_index.ForeignCount, store.Info.Foreign);
        Assert.Equal(_index.UnmatchedCount, store.Info.Unmatched);
        Assert.Equal(_index.NoCentroidCount, store.Info.NoCentroid);
    }

    [Fact]
    public void Enumerate_YieldsTheEntriesOfBuild_InOrder()
    {
        var tally = new NNumberBuildTally();
        using var readers = Readers.Open();

        NNumberEntry[] entries = [.. NNumberIndex.Enumerate(readers.Master, readers.AircraftReference, readers.ZipCentroids, _typeMatch, tally)];

        Assert.Equal(_index.Entries, entries);
        Assert.Equal(
            (_index.Entries.Count, _index.NotRegisteredCount, _index.ForeignCount, _index.UnmatchedCount, _index.NoCentroidCount),
            (tally.Kept, tally.NotRegistered, tally.Foreign, tally.Unmatched, tally.NoCentroid)
        );
    }

    [Fact]
    public void AfterDispose_TheDatabaseFileCanBeDeleted()
    {
        using (var store = NNumberStore.Open(_path))
        {
            Assert.NotEmpty(store.Near(Oakland, 25, 400, null, false));
        }

        File.Delete(_path);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void WriteWhoseEntriesThrow_LeavesNoTempFile_AndTheDatabaseUnchanged()
    {
        byte[] before = File.ReadAllBytes(_path);

        Assert.Throws<InvalidDataException>(() =>
            NNumberStore.Write(_path, ThrowAfter(_index.Entries, 5), new NNumberBuildTally(), BuiltUtc.AddDays(1))
        );

        Assert.Equal([Path.GetFileName(_path)], Directory.GetFiles(_dir).Select(Path.GetFileName));
        Assert.Equal(before, File.ReadAllBytes(_path));
        using var store = NNumberStore.Open(_path);
        Assert.Equal(BuiltUtc, store.Info.BuiltUtc);
        Assert.Equal(_index.Near(Oakland, 25, 400, null, false), store.Near(Oakland, 25, 400, null, false));
    }

    /// <summary>
    /// SQLite holds an open store without delete sharing on Windows, so the replacing move is refused there and Write
    /// throws; elsewhere the move replaces the name and the open store keeps reading the file it opened.
    /// </summary>
    [Fact]
    public void WriteOverAnOpenStore_ThrowsOnWindows_AndTheOldStoreStaysReadable()
    {
        using var open = NNumberStore.Open(_path);
        void WriteAgain() => NNumberStore.Write(_path, _index.Entries, new NNumberBuildTally(), BuiltUtc.AddDays(1));

        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<IOException>(WriteAgain);
            using var reopened = NNumberStore.Open(_path);
            Assert.Equal(BuiltUtc, reopened.Info.BuiltUtc);
        }
        else
        {
            WriteAgain();
        }

        Assert.Equal(_index.Near(Oakland, 25, 400, null, false), open.Near(Oakland, 25, 400, null, false));
        Assert.Equal([Path.GetFileName(_path)], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void CorruptMetaValue_FailsOpen_NamingTheKey()
    {
        string connectionString = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using SqliteCommand update = connection.CreateCommand();
            update.CommandText = "UPDATE meta SET value = 'twelve' WHERE key = 'kept'";
            Assert.Equal(1, update.ExecuteNonQuery());
        }

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => NNumberStore.Open(_path));

        Assert.Contains("'kept'", error.Message, StringComparison.Ordinal);
    }

    private void WriteStore(string path)
    {
        var tally = new NNumberBuildTally();
        using var readers = Readers.Open();
        NNumberStore.Write(
            path,
            NNumberIndex.Enumerate(readers.Master, readers.AircraftReference, readers.ZipCentroids, _typeMatch, tally),
            tally,
            BuiltUtc
        );
    }

    private static IEnumerable<NNumberEntry> ThrowAfter(IEnumerable<NNumberEntry> entries, int count)
    {
        foreach (NNumberEntry entry in entries.Take(count))
        {
            yield return entry;
        }

        throw new InvalidDataException("The registry download broke off.");
    }

    private sealed class Readers : IDisposable
    {
        private Readers()
        {
            Master = new StreamReader(Path.Combine(RegistryDir, "MASTER.txt"));
            AircraftReference = new StreamReader(Path.Combine(RegistryDir, "ACFTREF.txt"));
            ZipCentroids = new StreamReader(Path.Combine(RegistryDir, "US.txt"));
        }

        public StreamReader Master { get; }

        public StreamReader AircraftReference { get; }

        public StreamReader ZipCentroids { get; }

        public static Readers Open() => new();

        public void Dispose()
        {
            Master.Dispose();
            AircraftReference.Dispose();
            ZipCentroids.Dispose();
        }
    }
}
