using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Tests.Simulation.Asdex;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// The real ZOA ARTCC config's data for the ERAM follow-ups parses: the visibility centres, the position relief and emergency
/// check lists, the airport single characters and the neighbouring STARS facilities' Field E fields.
/// </summary>
public sealed class EramFollowupConfigParseTests
{
    [Fact]
    public void ZoaVisibilityCenters_Parse()
    {
        ArtccConfigRoot config = ZoaArtccConfig.Full;

        Assert.Equal(4, config.VisibilityCenters.Count);
        Assert.Equal((40.1461, -122.59778), (config.VisibilityCenters[0].Lat, config.VisibilityCenters[0].Lon));
    }

    [Fact]
    public void ZoaCheckLists_Parse()
    {
        EramFacilityConfig eram = Assert.IsType<EramFacilityConfig>(ZoaArtccConfig.Full.Facility.EramConfiguration);

        Assert.Equal("SIA DATA", eram.PositionReliefChecklist[0]);
        Assert.Equal(10, eram.PositionReliefChecklist.Count);
        Assert.Equal("A/C ID/TYPE", eram.EmergencyChecklist[0]);
        Assert.Equal(9, eram.EmergencyChecklist.Count);
    }

    [Fact]
    public void ZoaAirportSingleChars_Parse()
    {
        EramFacilityConfig eram = Assert.IsType<EramFacilityConfig>(ZoaArtccConfig.Full.Facility.EramConfiguration);

        EramAirportSingleChar oak = Assert.Single(eram.AirportSingleChars, a => a.AirportId == "OAK");
        Assert.Equal("A", oak.AirportChar);
        Assert.Equal("01HR2M1VX0MJWJHAJH7S8DRCPP", oak.Id);
    }

    [Fact]
    public void ZoaNeighboringStars_ParsesTheFieldEFields()
    {
        EramFacilityConfig eram = Assert.IsType<EramFacilityConfig>(ZoaArtccConfig.Full.Facility.EramConfiguration);

        NeighboringStarsConfig sba = Assert.Single(eram.NeighboringStarsConfigurations, n => n.FacilityId == "SBA");
        Assert.Equal("01GEDXN4FJVS8NBENBTHY48JYF", sba.Id);
        Assert.Equal("BBB", sba.StarsId);
        Assert.Equal("B", sba.SingleCharacterStarsId);
        Assert.Equal("S", sba.FieldELetter);
        Assert.Null(sba.TwoCharacterStarsId);
        Assert.Equal(EramFieldEFormat.OneLetterAndSubset, sba.FieldEFormat);

        NeighboringStarsConfig lsv = Assert.Single(eram.NeighboringStarsConfigurations, n => n.FacilityId == "LSV");
        Assert.Equal("VVV", lsv.StarsId);
        Assert.Equal(EramFieldEFormat.FullStarsIdOnly, lsv.FieldEFormat);
    }
}
