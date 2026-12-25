using System.Text.Json;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Tests;

/// <summary>
/// The server sends &lt;c&gt;GetFacilityVideoMapsForArtcc&lt;/c&gt;'s result in camelCase with the ERAM GeoMaps of the student's centre; the
/// client reads them through the source-generated hub context, labels, filter menu, BCG labels and video map ids alike.
/// </summary>
public class FacilityVideoMapsDtoWireTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void ServerShape_CarriesTheZoaGeoMaps_ThroughTheHubContext()
    {
        List<EramGeoMapConfig> zoaGeoMaps = LoadZoa().Facility.EramConfiguration!.GeoMaps;
        var serverShape = new
        {
            ArtccId = "ZOA",
            FacilityId = "FAT",
            Areas = Array.Empty<object>(),
            VideoMaps = Array.Empty<object>(),
            MapGroups = Array.Empty<object>(),
            EramGeoMaps = zoaGeoMaps,
            EramGeoMapVideoMaps = new[]
            {
                new
                {
                    Id = "m1",
                    Name = "ZOAHI MAP",
                    ShortName = "HI",
                    Tags = Array.Empty<string>(),
                    BrightnessCategory = "A",
                    StarsId = 0,
                    AlwaysVisible = false,
                    TdmOnly = false,
                },
            },
        };
        string json = JsonSerializer.Serialize(serverShape, WebJson);

        FacilityVideoMapsDto? dto = JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.FacilityVideoMapsDto);
        FacilityVideoMapsDto? again = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(dto!, YaatHubJsonContext.Default.FacilityVideoMapsDto),
            YaatHubJsonContext.Default.FacilityVideoMapsDto
        );

        Assert.NotNull(dto);
        Assert.NotNull(again);
        foreach (FacilityVideoMapsDto read in new[] { dto, again })
        {
            Assert.NotNull(read.EramGeoMaps);
            Assert.Equal(zoaGeoMaps.Count, read.EramGeoMaps.Count);
            EramGeoMapConfig zoaHi = Assert.Single(read.EramGeoMaps, g => g.Name == "ZOAHI");
            EramGeoMapConfig source = zoaGeoMaps.Single(g => g.Name == "ZOAHI");
            Assert.Equal((source.Id, source.LabelLine1, source.LabelLine2), (zoaHi.Id, zoaHi.LabelLine1, zoaHi.LabelLine2));
            Assert.Equal(source.FilterMenu, zoaHi.FilterMenu);
            Assert.Equal(source.BcgMenu, zoaHi.BcgMenu);
            Assert.Equal(source.VideoMapIds, zoaHi.VideoMapIds);
            Assert.NotNull(read.EramGeoMapVideoMaps);
            VideoMapInfoDto map = Assert.Single(read.EramGeoMapVideoMaps);
            Assert.Equal(("m1", 0), (map.Id, map.StarsId));
        }
    }

    [Fact]
    public void ServerShapeWithoutGeoMaps_ReadsThemAsNull()
    {
        string json = """{"artccId":"ZOA","facilityId":"NCT","areas":[],"videoMaps":[],"mapGroups":[]}""";

        FacilityVideoMapsDto? dto = JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.FacilityVideoMapsDto);

        Assert.NotNull(dto);
        Assert.Null(dto.EramGeoMaps);
        Assert.Null(dto.EramGeoMapVideoMaps);
    }

    [Fact]
    public void ServerShape_CarriesTheEramCentreAndCheckLists_AndWithoutThemReadsNull()
    {
        string json = """
            {"artccId":"ZOA","facilityId":"NCT","areas":[],"videoMaps":[],"mapGroups":[],"eramCenterLat":37.9,"eramCenterLon":-120.7,
             "eramPositionReliefChecklist":["SIA DATA","EQUIP STATUS"],"eramEmergencyChecklist":["A/C ID/TYPE"]}
            """;
        string bare = """{"artccId":"ZOA","facilityId":"NCT","areas":[],"videoMaps":[],"mapGroups":[]}""";

        FacilityVideoMapsDto? dto = JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.FacilityVideoMapsDto);
        FacilityVideoMapsDto? none = JsonSerializer.Deserialize(bare, YaatHubJsonContext.Default.FacilityVideoMapsDto);

        Assert.NotNull(dto);
        Assert.Equal(37.9, dto.EramCenterLat);
        Assert.Equal(-120.7, dto.EramCenterLon);
        Assert.Equal(["SIA DATA", "EQUIP STATUS"], dto.EramPositionReliefChecklist!);
        Assert.Equal(["A/C ID/TYPE"], dto.EramEmergencyChecklist!);
        Assert.NotNull(none);
        Assert.Null(none.EramCenterLat);
        Assert.Null(none.EramCenterLon);
        Assert.Null(none.EramPositionReliefChecklist);
        Assert.Null(none.EramEmergencyChecklist);
    }

    private static ArtccConfigRoot LoadZoa() =>
        JsonSerializer.Deserialize<ArtccConfigRoot>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "zoa.json")),
            CaseInsensitiveJson
        )!;
}
