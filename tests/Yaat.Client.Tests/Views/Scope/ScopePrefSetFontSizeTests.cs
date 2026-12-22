using System.Text.Json;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The pref-set file's ERAM FONT sizes (<c>eramFontSizes</c>): saved and read back, the defaults left out of the file as null,
/// a file saved before them read as null, and a saved size out of its range warned of and the current sizes kept.
/// </summary>
public class ScopePrefSetFontSizeTests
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

    private static ScopePrefSet Minimal() => JsonSerializer.Deserialize<ScopePrefSet>(MinimalSet, ScopePrefSet.JsonOptions)!;

    [Fact]
    public void AFileWithoutFontSizes_ReadsNull() => Assert.Null(Minimal().EramFontSizes);

    [Fact]
    public void NullSizes_AreLeftOutOfTheFile()
    {
        string json = JsonSerializer.Serialize(Minimal(), ScopePrefSet.JsonOptions);

        Assert.False(JsonDocument.Parse(json).RootElement.TryGetProperty("eramFontSizes", out _));
    }

    [Fact]
    public void Sizes_RoundTripAsEramFontSizes()
    {
        ScopePrefSet set = Minimal() with { EramFontSizes = new EramFontSizes(2, 3, 2) };

        string json = JsonSerializer.Serialize(set, ScopePrefSet.JsonOptions);

        JsonElement saved = JsonDocument.Parse(json).RootElement.GetProperty("eramFontSizes");
        Assert.Equal(2, saved.GetProperty("fdb").GetInt32());
        Assert.Equal(3, saved.GetProperty("ldb").GetInt32());
        Assert.Equal(2, saved.GetProperty("rdb").GetInt32());
        Assert.Equal(new EramFontSizes(2, 3, 2), JsonSerializer.Deserialize<ScopePrefSet>(json, ScopePrefSet.JsonOptions)!.EramFontSizes);
    }

    [Fact]
    public void TheDefaults_SaveAsNull()
    {
        Assert.Null(EramFontSizes.Default.ToSaved());
        Assert.Equal(new EramFontSizes(1, 2, 1), new EramFontSizes(1, 2, 1).ToSaved());
    }

    [Fact]
    public void ASetWithoutSizes_AppliesTheDefaults()
    {
        var log = new CapturingLogger();

        Assert.Equal(EramFontSizes.Default, EramFontSizes.FromSaved(null, new EramFontSizes(3, 3, 3), "SR-DAY", log));
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void SavedSizesInRange_Apply()
    {
        var log = new CapturingLogger();

        Assert.Equal(new EramFontSizes(5, 5, 3), EramFontSizes.FromSaved(new EramFontSizes(5, 5, 3), EramFontSizes.Default, "SR-DAY", log));
        Assert.Empty(log.Entries);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(6, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 6, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, 4)]
    public void ASavedSizeOutOfRange_KeepsTheCurrentSizes_WithAWarning(int fdb, int ldb, int rdb)
    {
        var log = new CapturingLogger();
        var current = new EramFontSizes(2, 2, 2);

        var applied = EramFontSizes.FromSaved(new EramFontSizes(fdb, ldb, rdb), current, "SR-DAY", log);

        Assert.Equal(current, applied);
        string warning = Assert.Single(log.Messages(LogLevel.Warning));
        Assert.Contains("SR-DAY", warning, StringComparison.Ordinal);
    }
}
