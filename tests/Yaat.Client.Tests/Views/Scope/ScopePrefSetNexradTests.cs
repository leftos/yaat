using System.Text.Json;
using Xunit;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The pref-set file's ERAM NEXRAD levels (<c>nexradLevels</c>, 0 to 3): saved and read back, CRC's default 3 left out of the
/// file as null, and a file saved before them read as null, which the Scope applies as 3.
/// </summary>
public class ScopePrefSetNexradTests
{
    private const string MinimalSet = """
        {
          "name": "SR-DAY",
          "db": { "line4": true, "hoverDwell": false, "atpa": true, "atpaAlertCones": true, "atpaMonitorCones": true,
                  "eramCaRing": true, "charSize": 14 },
          "kind": "eram",
          "lens": { "enabled": false, "path": false, "queue": false, "checkIn": false },
          "mapTools": { "mva": false, "lock": false, "rangeRing": null, "weather": null, "fixesAndMarkers": null }
        }
        """;

    [Fact]
    public void AFileWithoutNexradLevels_ReadsNull() =>
        Assert.Null(JsonSerializer.Deserialize<ScopePrefSet>(MinimalSet, ScopePrefSet.JsonOptions)!.NexradLevels);

    [Fact]
    public void NullLevels_AreLeftOutOfTheFile()
    {
        ScopePrefSet set = JsonSerializer.Deserialize<ScopePrefSet>(MinimalSet, ScopePrefSet.JsonOptions)!;

        string json = JsonSerializer.Serialize(set, ScopePrefSet.JsonOptions);

        Assert.False(JsonDocument.Parse(json).RootElement.TryGetProperty("nexradLevels", out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void NexradLevels_RoundTripAsNexradLevels(int levels)
    {
        ScopePrefSet set = JsonSerializer.Deserialize<ScopePrefSet>(MinimalSet, ScopePrefSet.JsonOptions)! with { NexradLevels = levels };

        string json = JsonSerializer.Serialize(set, ScopePrefSet.JsonOptions);

        Assert.Equal(levels, JsonDocument.Parse(json).RootElement.GetProperty("nexradLevels").GetInt32());
        Assert.Equal(levels, JsonSerializer.Deserialize<ScopePrefSet>(json, ScopePrefSet.JsonOptions)!.NexradLevels);
    }
}
