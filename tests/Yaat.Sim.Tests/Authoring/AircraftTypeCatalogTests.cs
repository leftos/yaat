using System.Collections.ObjectModel;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="AircraftSpecEntry"/> reads the vNAS AircraftSpecs keys, and <c>AircraftTypeCatalog</c> keeps that list for the
/// Scenario Editor's type autocomplete.
/// </summary>
public class AircraftTypeCatalogTests
{
    private static readonly string SpecsPath = Path.Combine(AppContext.BaseDirectory, "TestData", "AircraftSpecs.json");

    private static List<AircraftSpecEntry> ReadSpecs() =>
        JsonSerializer.Deserialize<List<AircraftSpecEntry>>(File.ReadAllText(SpecsPath)) ?? throw new InvalidOperationException("No specs");

    [Fact]
    public void SpecEntry_ReadsManufacturerModelAndDescription_FromTheRealData()
    {
        AircraftSpecEntry b738 = ReadSpecs().First(s => s.Designator == "B738");

        Assert.Equal("BOEING", b738.Manufacturer);
        Assert.Equal("737-800", b738.Model);
        Assert.Equal("L2J", b738.TypeDescription);
        Assert.Equal("M", b738.Wtc);
    }

    [Fact]
    public void IsKnown_MatchesARealDesignator_InAnyCase()
    {
        TestVnasData.EnsureInitialized();

        Assert.True(AircraftTypeCatalog.IsKnown("B738"));
        Assert.True(AircraftTypeCatalog.IsKnown("b738"));
        Assert.True(AircraftTypeCatalog.IsKnown(" B738 "));
        Assert.False(AircraftTypeCatalog.IsKnown("ZZZZ"));
        Assert.Equal("M", AircraftTypeCatalog.WakeCategoryOf("b738"));
        Assert.Null(AircraftTypeCatalog.WakeCategoryOf("ZZZZ"));
    }

    [Fact]
    public void Search_ReturnsAtMostLimit_PrefixMatches_InOrdinalOrder()
    {
        TestVnasData.EnsureInitialized();

        IReadOnlyList<AircraftTypeEntry> found = AircraftTypeCatalog.Search("B73", 5);

        Assert.NotEmpty(found);
        Assert.True(found.Count <= 5);
        Assert.All(found, e => Assert.StartsWith("B73", e.Designator, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(found.Select(e => e.Designator).Order(StringComparer.Ordinal), found.Select(e => e.Designator));
    }

    [Fact]
    public void Search_KeepsTheFirstRowOfADesignator()
    {
        TestVnasData.EnsureInitialized();

        AircraftTypeEntry b738 = Assert.Single(AircraftTypeCatalog.Search("B738", 5), e => e.Designator == "B738");

        Assert.Equal(new AircraftTypeEntry("B738", "BOEING", "737-800", "M"), b738);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Search_BlankPrefix_ReturnsNone(string prefix)
    {
        TestVnasData.EnsureInitialized();

        Assert.Empty(AircraftTypeCatalog.Search(prefix, 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Search_NoRoomInTheLimit_ReturnsNone(int limit)
    {
        TestVnasData.EnsureInitialized();

        Assert.Empty(AircraftTypeCatalog.Search("B73", limit));
    }

    [Fact]
    public void Specs_HoldsEveryRow_IncludingEachRowOfOneDesignator()
    {
        TestVnasData.EnsureInitialized();
        List<AircraftSpecEntry> rows = ReadSpecs();

        Assert.Equal(rows.Count, AircraftTypeCatalog.Specs.Count);
        // C172: the real data files the Skyhawk under many rows ("172", "172 Cutlass", "Hawk XP", ...).
        string[] c172Models = [.. rows.Where(s => s.Designator == "C172").Select(s => s.Model)];
        Assert.True(c172Models.Length > 1, $"only {c172Models.Length} C172 rows in the specs");
        Assert.Equal(c172Models, AircraftTypeCatalog.Specs.Where(s => s.Designator == "C172").Select(s => s.Model));
    }

    [Fact]
    public void Specs_IsReadOnly_NotTheSnapshotsArray()
    {
        TestVnasData.EnsureInitialized();

        Assert.IsType<ReadOnlyCollection<AircraftSpecEntry>>(AircraftTypeCatalog.Specs);
        Assert.False(AircraftTypeCatalog.Specs is AircraftSpecEntry[]);
    }

    [Fact]
    public void Search_OffersOneEntryForADesignatorWithManyRows()
    {
        TestVnasData.EnsureInitialized();
        AircraftSpecEntry first = ReadSpecs().First(s => s.Designator == "C172");

        AircraftTypeEntry c172 = Assert.Single(AircraftTypeCatalog.Search("C172", 10), e => e.Designator == "C172");

        Assert.Equal(new AircraftTypeEntry("C172", first.Manufacturer, first.Model, first.Wtc), c172);
    }

    [Fact]
    public void ScopedOverride_ItsRowsAreTheSpecsInsideTheScope()
    {
        TestVnasData.EnsureInitialized();
        AircraftSpecEntry[] twoC172Rows = [.. ReadSpecs().Where(s => s.Designator == "C172").Take(2)];

        using (AircraftTypeCatalog.ScopedOverride(twoC172Rows))
        {
            Assert.Equal(twoC172Rows, AircraftTypeCatalog.Specs);
            Assert.Single(AircraftTypeCatalog.Search("C172", 5));
        }

        Assert.Equal(ReadSpecs().Count, AircraftTypeCatalog.Specs.Count);
    }

    [Fact]
    public void EmptyCatalog_SearchesNothing_AndKnowsNothing()
    {
        TestVnasData.EnsureInitialized();

        using (AircraftTypeCatalog.ScopedOverride([]))
        {
            Assert.Empty(AircraftTypeCatalog.Search("B73", 5));
            Assert.False(AircraftTypeCatalog.IsKnown("B738"));
        }

        Assert.True(AircraftTypeCatalog.IsKnown("B738"));
    }
}
