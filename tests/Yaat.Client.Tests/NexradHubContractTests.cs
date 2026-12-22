using System.Text.Json;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// The training hub's NexradChanged payload read through the source-gen context in the server's camelCase wire shape: the PNG
/// as base64 and the four bounds, and a null image (the clear).
/// </summary>
public class NexradHubContractTests
{
    [Fact]
    public void NexradChangedDto_ReadsTheServersWireShape()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF];
        string json = $$"""{"image":"{{Convert.ToBase64String(png)}}","north":47.0,"south":28.0,"west":-134.0,"east":-109.0}""";

        var dto = (NexradChangedDto?)JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(NexradChangedDto))!);

        Assert.NotNull(dto);
        Assert.Equal(png, dto.Image);
        Assert.Equal((47.0, 28.0, -134.0, -109.0), (dto.North, dto.South, dto.West, dto.East));
    }

    [Fact]
    public void NexradChangedDto_ANullImage_ReadsAsNull()
    {
        const string json = """{"image":null,"north":0,"south":0,"west":0,"east":0}""";

        var dto = (NexradChangedDto?)JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(NexradChangedDto))!);

        Assert.NotNull(dto);
        Assert.Null(dto.Image);
    }
}
