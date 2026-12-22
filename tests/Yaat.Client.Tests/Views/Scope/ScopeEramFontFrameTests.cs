using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// ERAM's FONT sizes in the frame: an ERAM-template block lays out with its kind's metrics (FDB for a Full or Dwell block, LDB
/// for a limited one, RDB for its CRR readout) and carries that kind for its font, a hovered limited block takes the FDB size,
/// and a STARS-template block keeps the STARS metrics.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeEramFontFrameTests
{
    private const int BaseSize = 1;

    private static readonly ScopeViewer EramViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    // FONT FDB 2, LDB 3, RDB 2 on the default ERAM text size 1: ladder indices 2, 3 and 2.
    private static readonly EramFontSizes Sizes = new(2, 3, 2);

    private static ScopeTextMetrics MetricsOf(EramFontKind kind) => MetricsAt(Sizes[kind]);

    private static ScopeTextMetrics MetricsAt(int size) => ScopeTextFonts.EramMetrics(EramFontSizes.RealisticSize(BaseSize, size));

    private static float PitchOf(EramFontKind kind) => PitchAt(Sizes[kind]);

    private static float PitchAt(int size) => ScopeTextFonts.GlyphPitch(ScopeTextFonts.EramStrikePx[EramFontSizes.RealisticSize(BaseSize, size)]);

    private static ScopeFrameInput Input(
        string templateId,
        ScopeViewer? viewer,
        string othersLevel,
        ScopeTextMetrics stars,
        params AircraftModel[] aircraft
    ) =>
        new(
            aircraft,
            null,
            new MapViewport
            {
                PixelWidth = 1000,
                PixelHeight = 800,
                CenterLat = 37.0,
                CenterLon = -122.0,
            },
            templateId,
            stars,
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = viewer ?? ScopeTestAircraft.AllDisplay.Viewer,
            },
            new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            othersLevel,
            VectorMinutes: 0,
            VectorOwnership: ScopeVectorOwnership.Own,
            HistoryCount: 0,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: [],
            EramMetrics: MetricsOf(EramFontKind.Fdb),
            EramLdbMetrics: MetricsOf(EramFontKind.Ldb),
            EramRdbMetrics: MetricsOf(EramFontKind.Rdb)
        );

    /// <summary>A track the ERAM viewer (sector 44) owns, in CRR group A.</summary>
    private static AircraftModel ViewersTrack()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Owner = "OAK_44_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C44";
        ac.EramCrrGroup = "A";
        return ac;
    }

    /// <summary>A track another ERAM sector of the viewer's facility owns.</summary>
    private static AircraftModel OtherSectorsTrack()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Callsign = "DAL12";
        ac.Owner = "OAK_12_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C12";
        return ac;
    }

    /// <summary>A STARS-owned track (owner sector 2S).</summary>
    private static AircraftModel StarsOwned()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Callsign = "SWA1832";
        ac.OwnerSectorCode = "2S";
        return ac;
    }

    private static FieldRect CallsignOf(ScopeTrack track) => Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.Callsign);

    private static void AssertLaidOutAt(ScopeTrack track, EramFontKind kind)
    {
        Assert.True(track.EramLook);
        Assert.Equal(kind, track.EramFont);
        Assert.Equal(MetricsOf(kind).LineHeight, track.EramRowPitch, 3);
        FieldRect callsign = CallsignOf(track);
        Assert.Equal(callsign.Text.Length * PitchOf(kind), callsign.Rect.Width, 3);
    }

    [Fact]
    public void AFullBlock_LaysOutAtTheFdbSize_AndItsCrrReadoutAtTheRdbSize()
    {
        ScopeFrameInput input = Input(
            ScopeTemplates.EramId,
            EramViewer,
            ScopeProfile.OthersPartial,
            ScopeTextFonts.StarsMetrics(3),
            ViewersTrack()
        ) with
        {
            CrrGroups = [new EramCrrGroupHubDto("A", "Coral", 37.05, -122.0)],
        };

        ScopeTrack track = Assert.Single(ScopeFrame.Build(input).Tracks);

        Assert.Equal(ScopeBlockLevel.Full, track.Level);
        AssertLaidOutAt(track, EramFontKind.Fdb);
        ScopeCrrReadoutView crr = Assert.IsType<ScopeCrrReadoutView>(track.CrrReadout);
        Assert.Equal(crr.Text.Length * PitchOf(EramFontKind.Rdb), crr.Rect.Width, 3);
    }

    [Fact]
    public void ALimitedBlock_LaysOutAtTheLdbSize()
    {
        var frame = ScopeFrame.Build(
            Input(ScopeTemplates.EramId, EramViewer, ScopeProfile.OthersPartial, ScopeTextFonts.StarsMetrics(3), OtherSectorsTrack())
        );

        ScopeTrack track = Assert.Single(frame.Tracks);

        Assert.Equal(ScopeBlockLevel.Partial, track.Level);
        AssertLaidOutAt(track, EramFontKind.Ldb);
        Assert.NotEqual(MetricsOf(EramFontKind.Fdb).LineHeight, track.EramRowPitch);
    }

    [Fact]
    public void AHoveredLimitedBlock_TakesTheFdbSize()
    {
        ScopeFrameInput input = Input(
            ScopeTemplates.EramId,
            EramViewer,
            ScopeProfile.OthersPartial,
            ScopeTextFonts.StarsMetrics(3),
            OtherSectorsTrack()
        ) with
        {
            HoveredCallsign = "DAL12",
        };

        ScopeTrack track = Assert.Single(ScopeFrame.Build(input).Tracks);

        Assert.Equal(ScopeBlockLevel.Dwell, track.Level);
        AssertLaidOutAt(track, EramFontKind.Fdb);
    }

    [Fact]
    public void TheCrrReadout_MeasuresWithTheRdbSize_NotTheFdbs()
    {
        ScopeFrameInput input = Input(
            ScopeTemplates.EramId,
            EramViewer,
            ScopeProfile.OthersPartial,
            ScopeTextFonts.StarsMetrics(3),
            ViewersTrack()
        ) with
        {
            CrrGroups = [new EramCrrGroupHubDto("A", "Coral", 37.05, -122.0)],
            EramMetrics = MetricsAt(3),
            EramRdbMetrics = MetricsAt(1),
        };

        ScopeTrack track = Assert.Single(ScopeFrame.Build(input).Tracks);

        ScopeCrrReadoutView crr = Assert.IsType<ScopeCrrReadoutView>(track.CrrReadout);
        Assert.Equal(crr.Text.Length * PitchAt(1), crr.Rect.Width, 3);
        Assert.NotEqual(PitchAt(1), PitchAt(3));
    }

    [Fact]
    public void AStarsBlock_KeepsTheStarsMetrics()
    {
        ScopeTextMetrics stars = ScopeTextFonts.StarsMetrics(3);
        var frame = ScopeFrame.Build(Input(ScopeTemplates.MixedId, null, ScopeProfile.OthersFull, stars, StarsOwned()));

        ScopeTrack track = Assert.Single(frame.Tracks);

        Assert.False(track.EramLook);
        FieldRect callsign = CallsignOf(track);
        // STARS size 3: the 18 px strike's 10 px cell, on CRC's 15 px row pitch.
        Assert.Equal(callsign.Text.Length * 10f, callsign.Rect.Width, 3);
        float[] baselines = [.. track.Block.Fields.Select(f => f.Rect.Bottom).Distinct().Order()];
        Assert.Equal(stars.LineHeight, baselines[1] - baselines[0], 3);
    }
}
