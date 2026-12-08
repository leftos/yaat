using Avalonia.Headless.XUnit;
using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// A frame drawn with the EuroScope datablock over another profile: the block is the EuroScope one, with none of the ERAM
/// block's pieces, while the target symbol follows the profile's own template.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public sealed class ScopeDatablockFrameTests
{
    private const float CompactSize = 12f;

    // Compact metrics measure with this font for as long as a frame built from them is read, so it lives as long as the class.
    private static readonly SKFont CompactFont = PlatformHelper.MonospaceFontBold(CompactSize);

    private static readonly SKPaint CompactPaint = new();

    private static readonly ScopeFieldSlot[] EramBlockSlots =
    [
        ScopeFieldSlot.Vci,
        ScopeFieldSlot.NotYourControl,
        ScopeFieldSlot.EramAltitude,
        ScopeFieldSlot.AltitudeMismatch,
        ScopeFieldSlot.HsfIndicator,
        ScopeFieldSlot.Line4Notes,
        ScopeFieldSlot.Line4FreeText,
        ScopeFieldSlot.Line4Heading,
        ScopeFieldSlot.Line4Pad,
        ScopeFieldSlot.Line4Speed,
    ];

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static ScopeTrack Track(string templateId, string symbolTemplateId)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 4521;
        ac.EramIsCorrelated = true;
        ac.Destination = "KORD";
        var input = new ScopeFrameInput(
            [ac],
            null,
            Viewport(),
            templateId,
            ScopeTextMetrics.FromStyle(new TextStyle(CompactFont, CompactPaint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay,
            new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            OthersLevel: ScopeProfile.OthersFull,
            VectorMinutes: 0,
            VectorOwnership: ScopeVectorOwnership.Own,
            HistoryCount: 0,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            SymbolTemplateId: symbolTemplateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return Assert.Single(ScopeFrame.Build(input).Tracks);
    }

    [AvaloniaFact]
    public void EramProfileWithTheEuroScopeDatablock_DrawsTheEramSymbol_AndNoEramBlockPieces()
    {
        ScopeTrack track = Track(ScopeTemplates.EuroScopeId, ScopeTemplates.EramId);

        Assert.True(track.EramSymbolLook);
        Assert.False(track.EramLook);
        Assert.DoesNotContain(track.Block.Fields, field => EramBlockSlots.Contains(field.Slot));
        Assert.Contains(track.Block.Fields, field => field.Slot == ScopeFieldSlot.Destination);
    }

    [AvaloniaFact]
    public void EramProfileWithTheDefaultDatablock_DrawsTheEramSymbolAndBlock()
    {
        ScopeTrack track = Track(ScopeTemplates.EramId, ScopeTemplates.EramId);

        Assert.True(track.EramSymbolLook);
        Assert.True(track.EramLook);
    }

    [AvaloniaFact]
    public void StarsProfileWithTheEuroScopeDatablock_DrawsTheCircleSymbol()
    {
        ScopeTrack track = Track(ScopeTemplates.EuroScopeId, ScopeTemplates.StarsId);

        Assert.False(track.EramSymbolLook);
        Assert.False(track.EramLook);
    }
}
