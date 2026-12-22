using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Tests.Simulation.Asdex;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// The real ZOA ARTCC config's ERAM GeoMaps (&lt;c&gt;eramConfiguration.geoMaps&lt;/c&gt;) parse into
/// &lt;see cref="EramFacilityConfig.GeoMaps"/&gt; with their labels, filter menus, BCG labels and video map ids, and an ERAM sector
/// resolves to the facility that holds them.
/// </summary>
public sealed class EramGeoMapConfigParseTests
{
    [Theory]
    [InlineData("ZOAHI", "LO-", "SECTOR")]
    [InlineData("ZOALOW", "HI-", "SECTOR")]
    [InlineData("MIDTIER", "LO-", "SECTOR")]
    public void ZoaGeoMap_ParsesItsLabelsMenusAndVideoMaps(string name, string firstFilterLine1, string firstFilterLine2)
    {
        ArtccConfigRoot config = ZoaArtccConfig.Full;
        EramFacilityConfig eram = Assert.IsType<EramFacilityConfig>(config.Facility.EramConfiguration);

        EramGeoMapConfig geoMap = Assert.Single(eram.GeoMaps, g => g.Name == name);

        Assert.NotEmpty(geoMap.Id);
        Assert.Equal(name, geoMap.LabelLine1);
        Assert.Equal("MAP", geoMap.LabelLine2);
        Assert.Equal(40, geoMap.FilterMenu.Count);
        Assert.Equal((firstFilterLine1, firstFilterLine2), (geoMap.FilterMenu[0].LabelLine1, geoMap.FilterMenu[0].LabelLine2));
        Assert.All(geoMap.FilterMenu, f => Assert.NotEmpty(f.Id));
        Assert.Equal(40, geoMap.BcgMenu.Count);
        Assert.Equal("SECTOR", geoMap.BcgMenu[0]);
        Assert.Equal("TDM LBL", geoMap.BcgMenu[39]);
        Assert.NotEmpty(geoMap.VideoMapIds);
        var videoMapIds = config.VideoMaps.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(geoMap.VideoMapIds, id => Assert.Contains(id, videoMapIds));
    }

    [Fact]
    public void ZoaSector_ResolvesToTheCenterHoldingTheGeoMaps()
    {
        ArtccConfigRoot config = ZoaArtccConfig.Full;

        FacilityConfig center = Assert.IsType<FacilityConfig>(config.FindEramFacilityForSector("14"));

        Assert.Equal("ZOA", center.Id);
        Assert.Same(config.Facility.EramConfiguration!.GeoMaps, center.EramConfiguration!.GeoMaps);
        Assert.Null(config.FindEramFacilityForSector("999"));
    }
}
