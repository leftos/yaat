using System.Text.Json;
using SkiaSharp;
using Xunit;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The ERAM display brightness record: one value per CRC display BCG with CRC's default, range and step (Bcg.cs,
/// BcgExtensions.DEFAULTS and MODIFIER_DEFAULTS, IncDecButton.GetMin, GetMax and GetStepSize), saved in pref sets beside
/// the BRITE groups.
/// </summary>
public class EramBrightnessTests
{
    [Theory]
    [InlineData(EramBcg.Background, 26, 0, 60, 2)]
    [InlineData(EramBcg.Cursor, 100, 0, 100, 2)]
    [InlineData(EramBcg.PairedTarget, 92, 0, 100, 2)]
    [InlineData(EramBcg.UnpairedTarget, 92, 0, 100, 2)]
    [InlineData(EramBcg.PairedHistory, 16, 0, 100, 2)]
    [InlineData(EramBcg.UnpairedHistory, 16, 0, 100, 2)]
    [InlineData(EramBcg.Ldb, 60, 0, 100, 2)]
    [InlineData(EramBcg.Weather, 50, 0, 100, 2)]
    [InlineData(EramBcg.Nexrad, 50, 30, 100, 2)]
    [InlineData(EramBcg.SystemBrightness, 90, 0, 100, 2)]
    [InlineData(EramBcg.Button, 80, 0, 100, 2)]
    [InlineData(EramBcg.Border, 56, 0, 100, 2)]
    [InlineData(EramBcg.Toolbar, 40, 0, 100, 2)]
    [InlineData(EramBcg.ToolbarBorder, 50, 0, 100, 2)]
    [InlineData(EramBcg.ActiveBorderBorder, 56, 0, 100, 2)]
    [InlineData(EramBcg.SatComm, 90, 0, 100, 2)]
    [InlineData(EramBcg.OnFreq, 90, 0, 100, 2)]
    [InlineData(EramBcg.Fence, 90, 0, 100, 2)]
    [InlineData(EramBcg.DbFel, 80, 0, 100, 2)]
    [InlineData(EramBcg.Outage, 80, 0, 100, 2)]
    [InlineData(EramBcg.Sldb, 5, 0, 20, 1)]
    [InlineData(EramBcg.Portal, 0, -10, 10, 1)]
    public void EachBcg_HasCrcsDefaultRangeAndStep(EramBcg bcg, int defaultValue, int min, int max, int step)
    {
        EramBcgRange range = EramBrightness.RangeOf(bcg);

        Assert.Equal((defaultValue, min, max, step), (range.Default, range.Min, range.Max, range.Step));
        Assert.Equal(defaultValue, EramBrightness.Default[bcg]);
    }

    [Fact]
    public void Ranges_HoldEveryBcgOnce_InEnumOrder() => Assert.Equal(Enum.GetValues<EramBcg>(), EramBrightness.Ranges.Select(r => r.Bcg));

    [Fact]
    public void PrefSetWithoutTheEramRecord_LoadsCrcsDefaults()
    {
        string json = JsonSerializer.Serialize(MinimalSet(null), ScopePrefSet.JsonOptions);

        ScopePrefSet loaded = JsonSerializer.Deserialize<ScopePrefSet>(json, ScopePrefSet.JsonOptions)!;

        Assert.False(JsonDocument.Parse(json).RootElement.TryGetProperty("eramDisplayBrightness", out _));
        Assert.Equal(EramBrightness.Default, EramBrightness.FromSaved(loaded.EramDisplayBrightness, loaded.Name));
    }

    [Fact]
    public void PrefSet_RoundTrip_KeepsTheValues()
    {
        EramBrightness values = EramBrightness
            .Default.With(EramBcg.PairedTarget, 40)
            .With(EramBcg.UnpairedHistory, 30)
            .With(EramBcg.Background, 60)
            .With(EramBcg.Portal, -3);
        string json = JsonSerializer.Serialize(MinimalSet(values.ToSaved()), ScopePrefSet.JsonOptions);

        ScopePrefSet loaded = JsonSerializer.Deserialize<ScopePrefSet>(json, ScopePrefSet.JsonOptions)!;

        Assert.Equal(values, EramBrightness.FromSaved(loaded.EramDisplayBrightness, loaded.Name));
    }

    [Fact]
    public void DefaultValues_SaveAsNull() => Assert.Null(EramBrightness.Default.ToSaved());

    [Fact]
    public void FromSaved_ClampsToTheRange_IgnoresUnknownNames_AndDefaultsTheRest()
    {
        var saved = new Dictionary<string, int>
        {
            ["pairedTarget"] = 250,
            ["background"] = 90,
            ["notABcg"] = 5,
        };

        var loaded = EramBrightness.FromSaved(saved, "TEST");

        Assert.Equal(100, loaded[EramBcg.PairedTarget]);
        Assert.Equal(60, loaded[EramBcg.Background]);
        Assert.Equal(92, loaded[EramBcg.UnpairedTarget]);
    }

    [Fact]
    public void FromSaved_NamesDifferingOnlyInCase_TakeTheLastValue()
    {
        var saved = new Dictionary<string, int> { ["pairedTarget"] = 40, ["PairedTarget"] = 50 };

        Assert.Equal(50, EramBrightness.FromSaved(saved, "TEST")[EramBcg.PairedTarget]);
    }

    [Fact]
    public void Scale_AtTheDefaultIsTheIdentity_AndHalfTheDefaultHalvesTheChannels()
    {
        var color = new SKColor(200, 200, 0, 255);

        Assert.Equal(color, EramBrightness.Scale(color, EramBcg.PairedTarget, 92));
        Assert.Equal(new SKColor(100, 100, 0, 255), EramBrightness.Scale(color, EramBcg.PairedTarget, 46));
    }

    private static ScopePrefSet MinimalSet(IReadOnlyDictionary<string, int>? eram) =>
        new()
        {
            Db = new ScopePrefDb(false, false, false, false, false, false, 12),
            Kind = "eram",
            Lens = new ScopePrefLens(false, false, false, false),
            MapTools = new ScopePrefMapTools(false, false, null, null, null),
            EramDisplayBrightness = eram,
        };
}
