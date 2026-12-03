using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.SectorSlices;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data;

public sealed class SectorSliceCatalogTests
{
    private static readonly SectorSliceCatalog Catalog = SectorSliceLoader.LoadAll(Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs"));

    private static readonly LatLon OffshoreUnderSector41 = new(37.80, -123.00);

    [Theory]
    [InlineData("Area A", "KSFO arr 28L 28R", "SFOW")]
    [InlineData("Area A", "KSFO arr 19L", "SFOE")]
    [InlineData("Area A", "SFO arr 19L", "SFOE")]
    [InlineData("Area A", "KSFO both 19L", "SFOE")]
    [InlineData("Area A", "KSFO arr 10R", "SFOE")]
    [InlineData("Area A", "KSJC dep 12L", "SJCE")]
    [InlineData("Area A", "KSJC both 12R", "SJCE")]
    [InlineData("Area A", "KSFO arr 19R; KSJC arr 12R", "SFOE")]
    [InlineData("Area B", "KSFO arr 10L", "SFO10")]
    [InlineData("Area B", "KSFO both 10L", "SFO10")]
    [InlineData("Area B", "KSFO arr 19L", "SFOE")]
    [InlineData("Area B", "KOAK arr 12", "OAKE")]
    [InlineData("Area B", "KSFO dep 10L", "SFOW")]
    [InlineData("Area E CA", "KSMF dep 35R", "SMFN")]
    [InlineData("Area E CA", "KSMF", "SMFS")]
    [InlineData("FAT", "KFAT arr 11L", "FATS")]
    [InlineData("FAT", "", "FATN")]
    [InlineData("Area E NV", "KRNO arr 35L", "RNON")]
    public void FlowFor_ActiveRunways_PicksTheFirstMatchingRuleElseTheDefault(string areaName, string runways, string expectedFlow)
    {
        SectorArea area = Catalog.Areas.Single(a => a.Name == areaName);

        Assert.Equal(expectedFlow, area.FlowFor(Runways(runways)));
    }

    [Fact]
    public void FlowFor_CenterArea_IsNullAndSlicesAtReturnsItsSlicesUnderAnyRunways()
    {
        ActiveRunways busy = ActiveRunways
            .Empty.With("SFO", [new ActiveRunway("19L", ActiveRunwayUse.Arrival)])
            .With("OAK", [new ActiveRunway("12", ActiveRunwayUse.Both)]);

        IReadOnlyList<SectorSlice> slices = Catalog.SlicesAt(OffshoreUnderSector41, busy);

        SectorSlice sector41 = slices.First(s => (s.Kind == SectorAreaKind.Center) && (s.SectorName == "41"));
        SectorArea area = Catalog.Areas.Single(a => a.Name == sector41.AreaName);
        Assert.Null(area.FlowFor(busy));
        Assert.Contains(slices, s => (s.AreaName == area.Name) && (s.Kind == SectorAreaKind.Center));
    }

    [Theory]
    [InlineData(9000, "41")]
    [InlineData(23000, "41")]
    [InlineData(23001, "")]
    [InlineData(0, "40")]
    [InlineData(60000, "36")]
    [InlineData(8500, "")]
    public void SlicesAt_OffshoreUnderSector41_HoldsEachShelfBothEndsInclusive(double altitudeFt, string expectedSectors)
    {
        IReadOnlyList<SectorSlice> slices = Catalog.SlicesAt(OffshoreUnderSector41, ActiveRunways.Empty, altitudeFt);

        Assert.Equal(expectedSectors, string.Join(",", slices.Select(s => s.SectorName)));
    }

    [Theory]
    [InlineData("KSFO")]
    [InlineData("KOAK")]
    [InlineData("KSJC")]
    public void SlicesAt_AirportReferencePoint_ListsContainingSlicesHighestFirst(string airport)
    {
        (double Lat, double Lon)? position = NavigationDatabase.Instance.GetAirportPosition(airport);
        Assert.NotNull(position);
        var point = new LatLon(position.Value.Lat, position.Value.Lon);

        IReadOnlyList<SectorSlice> slices = Catalog.SlicesAt(point, ActiveRunways.Empty);

        Assert.NotEmpty(slices);
        Assert.All(slices, s => Assert.True(GeoMath.PointInRing(point, s.Ring), $"{s.AreaName} {s.SectorName}"));
        Assert.All(slices.Where(s => s.Kind == SectorAreaKind.Tracon), s => Assert.Equal("SFOW", s.Flow));
        Assert.All(slices.Where(s => s.Kind == SectorAreaKind.Center), s => Assert.Null(s.Flow));
        for (int i = 1; i < slices.Count; i++)
        {
            Assert.True(
                (slices[i - 1].MaxAlt > slices[i].MaxAlt)
                    || ((slices[i - 1].MaxAlt == slices[i].MaxAlt) && (slices[i - 1].MinAlt >= slices[i].MinAlt)),
                $"slice {i} is above slice {i - 1}"
            );
        }
    }

    private static ActiveRunways Runways(string spec)
    {
        ActiveRunways runways = ActiveRunways.Empty;
        foreach (string part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2)
            {
                continue;
            }

            ActiveRunwayUse use = ParseUse(words[1]);
            runways = runways.With(words[0], [.. runways.For(words[0]).Concat(words[2..].Select(r => new ActiveRunway(r, use)))]);
        }

        return runways;
    }

    private static ActiveRunwayUse ParseUse(string word) =>
        word switch
        {
            "arr" => ActiveRunwayUse.Arrival,
            "dep" => ActiveRunwayUse.Departure,
            _ => ActiveRunwayUse.Both,
        };
}
