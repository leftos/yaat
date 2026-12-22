using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Data.Vnas;
using static Yaat.Client.UI.Tests.Views.ScopeViewModelEramGeoMapTests;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Scope's map source carries the student centre's ERAM GeoMaps and their video maps beside the STARS facility's maps:
/// taken from the facility DTO (empty when an older server sends none), their maps' brightness categories in the same
/// lookup, and dropped by a clear.
/// </summary>
public class ScopeMapSourceEramGeoMapTests
{
    // ZOA's "TDM MAP" (TDM-only), the first map of ZOAHI.
    private const string TdmMapId = "01HA7QZJ0G6TG3Y03JYAQ6RSF9";

    // ZOAHI's second map.
    private const string ZoaHiMapId = "01HBH3SNA260G6T1ZJP197NNA3";

    private static FacilityVideoMapsDto FatDto(List<EramGeoMapConfig>? geoMaps, List<VideoMapInfoDto>? geoMapMaps) =>
        new(
            "ZOA",
            "FAT",
            [new StarsAreaDto("A", "Area A", 36.776, -119.718, 60, [])],
            [new VideoMapInfoDto("fat-1", "FAT MAP", "FAT", [], "A", 1, false, false)],
            [],
            geoMaps,
            geoMapMaps
        );

    [AvaloniaFact]
    public void AppliedDto_CarriesTheZoaGeoMapsInConfigOrder_AndTheirMapsBrightness()
    {
        List<EramGeoMapConfig> geoMaps = GeoMaps;
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(FatDto(geoMaps, [ZoaInfo(TdmMapId), ZoaInfo(ZoaHiMapId)]), null, null);

        Assert.Equal(geoMaps.Select(g => g.Name), vm.ScopeMaps.EramGeoMaps.Select(g => g.Name));
        Assert.Equal("ZOAHI", vm.ScopeMaps.EramGeoMaps[0].Name);
        Assert.Equal([TdmMapId, ZoaHiMapId], vm.ScopeMaps.EramGeoMapVideoMaps.Select(m => m.Id));
        Assert.True(vm.ScopeMaps.EramGeoMapVideoMaps[0].TdmOnly);
        Assert.Equal(ZoaInfo(TdmMapId).BrightnessCategory, vm.ScopeMaps.BrightnessLookup[TdmMapId]);
        Assert.Equal(ZoaInfo(ZoaHiMapId).BrightnessCategory, vm.ScopeMaps.BrightnessLookup[ZoaHiMapId]);
        Assert.Equal("A", vm.ScopeMaps.BrightnessLookup["fat-1"]);
        Assert.Equal(["fat-1"], vm.ScopeMaps.Maps.Select(m => m.MapId));
    }

    [AvaloniaFact]
    public void AppliedDtoWithoutGeoMaps_LeavesBothListsEmpty()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(FatDto(null, null), null, null);

        Assert.Empty(vm.ScopeMaps.EramGeoMaps);
        Assert.Empty(vm.ScopeMaps.EramGeoMapVideoMaps);
        Assert.Equal(["fat-1"], vm.ScopeMaps.Maps.Select(m => m.MapId));
    }

    [AvaloniaFact]
    public void AppliedDto_CarriesTheEramCentreAndCheckLists_AndClearResetsThem()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        FacilityVideoMapsDto dto = FatDto(null, null) with
        {
            EramCenterLat = 37.9,
            EramCenterLon = -120.7,
            EramPositionReliefChecklist = ["SIA DATA", "EQUIP STATUS"],
            EramEmergencyChecklist = ["A/C ID/TYPE"],
        };

        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(dto, null, null);

        LatLon center = Assert.NotNull(vm.ScopeMaps.EramCenter);
        Assert.Equal((37.9, -120.7), (center.Lat, center.Lon));
        Assert.Equal(["SIA DATA", "EQUIP STATUS"], vm.ScopeMaps.EramPositionReliefChecklist);
        Assert.Equal(["A/C ID/TYPE"], vm.ScopeMaps.EramEmergencyChecklist);

        vm.ScopeMaps.Clear();

        Assert.Null(vm.ScopeMaps.EramCenter);
        Assert.Empty(vm.ScopeMaps.EramPositionReliefChecklist);
        Assert.Empty(vm.ScopeMaps.EramEmergencyChecklist);
    }

    [AvaloniaFact]
    public void Clear_EmptiesTheGeoMapsAndTheirMaps()
    {
        (MainViewModel vm, _) = GatedStartupLoads.Create();
        vm.ScopeMaps.ApplyVideoMapsDtoForTesting(FatDto(GeoMaps, [ZoaInfo(TdmMapId)]), null, null);

        vm.ScopeMaps.Clear();

        Assert.Empty(vm.ScopeMaps.EramGeoMaps);
        Assert.Empty(vm.ScopeMaps.EramGeoMapVideoMaps);
        Assert.False(vm.ScopeMaps.BrightnessLookup.ContainsKey(TdmMapId));
    }
}
