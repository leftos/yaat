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
/// ERAM's altitude limits on the frame (YAAT-4058, CRC's ALT LIM): a target outside the target limits draws no glyph, history,
/// rings or lens and takes no hit, an LDB outside the LDB limits lays out no block and joins no deconfliction, and a full data
/// block, an inbound handoff, a point-out, the selection, a STARS-template track and a frame with no viewer are never filtered.
/// A target with no Mode C loses its target but keeps its LDB (CRC's rule, YAAT-4059).
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeEramAltitudeLimitFrameTests
{
    private const int Width = 1000;
    private const int Height = 800;

    private static readonly ScopeViewer EramViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    /// <summary>Limits the test aircraft's 230 lies outside.</summary>
    private static readonly EramAltitudeLimits Below = new(100, 200);

    private sealed record Setup
    {
        public string TemplateId { get; init; } = ScopeTemplates.EramId;
        public ScopeViewer Viewer { get; init; } = EramViewer;
        public EramAltitudeLimits Targets { get; init; } = EramAltitudeLimits.Default;
        public EramAltitudeLimits Ldbs { get; init; } = EramAltitudeLimits.Default;
        public string? Hovered { get; init; }
        public bool SelectFirst { get; init; }
        public int HistoryCount { get; init; }
    }

    // How far west of the target each history sample sits, in pixels, oldest first.
    private static readonly float[] HistoryOffsets = [90f, 60f, 30f];

    // The block text's font and paint, kept for the class: a frame's metrics measure with them while it is built.
    private static readonly SKFont Font = new() { Size = 12f };
    private static readonly SKPaint Paint = new();

    private static readonly Setup BothBelow = new() { Targets = Below, Ldbs = Below };

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static ScopeFrameInput Input(Setup setup, params AircraftModel[] aircraft)
    {
        return new ScopeFrameInput(
            aircraft,
            setup.SelectFirst ? aircraft[0] : null,
            Viewport(),
            setup.TemplateId,
            ScopeTextMetrics.FromStyle(new TextStyle(Font, Paint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = setup.Viewer,
            },
            new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            ScopeProfile.OthersPartial,
            VectorMinutes: 1,
            VectorOwnership: ScopeVectorOwnership.All,
            HistoryCount: setup.HistoryCount,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            HoveredCallsign: setup.Hovered,
            SymbolTemplateId: setup.TemplateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        )
        {
            EramTargetAltitudeLimits = setup.Targets,
            EramLdbAltitudeLimits = setup.Ldbs,
        };
    }

    private static ScopeTrack Only(Setup setup, AircraftModel ac) => Assert.Single(ScopeFrame.Build(Input(setup, ac)).Tracks);

    /// <summary>A track at 230 owned by another ERAM sector of the viewer's facility, so it draws ERAM's LDB.</summary>
    private static AircraftModel OtherSectorsTrack()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Owner = "OAK_12_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C12";
        return ac;
    }

    private static void AssertDrawn(ScopeTrack track)
    {
        Assert.False(track.TargetHidden);
        Assert.False(track.LdbHidden);
    }

    [Fact]
    public void AnLdbOutsideTheLdbLimits_LaysOutNoBlockOrLeader_AndJoinsNoDeconfliction()
    {
        Setup setup = new() { Ldbs = Below };
        ScopeFrameInput input = Input(setup, OtherSectorsTrack());
        var frame = ScopeFrame.Build(input);

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.True(track.LdbHidden);
        Assert.False(track.TargetHidden);
        Assert.Empty(track.Block.Fields);
        Assert.False(track.ShowsLeader);
        Assert.Null(track.CrrReadout);
        Assert.Empty(ScopeDeconfliction.BuildItems(frame, input));
    }

    [Fact]
    public void AnLdbInsideTheLdbLimits_LaysOutItsBlock()
    {
        ScopeTrack track = Only(new Setup { Targets = Below }, OtherSectorsTrack());

        Assert.False(track.LdbHidden);
        Assert.NotEmpty(track.Block.Fields);
    }

    [Fact]
    public void ATargetOutsideTheTargetLimits_IsHidden_WithItsLayers_AndTargetAtMissesIt()
    {
        var frame = ScopeFrame.Build(Input(new Setup { Targets = Below }, OtherSectorsTrack()));

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.True(track.TargetHidden);
        Assert.False(track.LdbHidden);
        Assert.Null(track.VectorEnd);
        Assert.Null(track.History);
        Assert.True(track.Rings.IsEmpty);
        Assert.Null(track.IntentPath);
        Assert.Null(track.QueueBadge);
        Assert.Null(frame.TargetAt(track.Symbol.X, track.Symbol.Y));
        Assert.Null(frame.HoverAt(track.Symbol.X, track.Symbol.Y).Dwelled);
    }

    [Fact]
    public void ATargetOutsideTheTargetLimits_IsNotOfferedByTargetsNear()
    {
        var frame = ScopeFrame.Build(Input(new Setup { Targets = Below }, OtherSectorsTrack()));

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.True(track.TargetHidden);
        Assert.Empty(frame.TargetsNear(track.Symbol.X, track.Symbol.Y));
    }

    [Fact]
    public void ATargetInsideTheTargetLimits_KeepsItsVector_AndTargetAtFindsIt()
    {
        var frame = ScopeFrame.Build(Input(new Setup { Ldbs = Below }, OtherSectorsTrack()));

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.False(track.TargetHidden);
        Assert.NotNull(track.VectorEnd);
        Assert.Same(track.Aircraft, frame.TargetAt(track.Symbol.X, track.Symbol.Y));
    }

    [Fact]
    public void AHiddenTarget_DrawsNoHistory()
    {
        AircraftModel ac = OtherSectorsTrack();
        MapViewport vp = Viewport();
        ac.PositionHistory =
        [
            .. HistoryOffsets.Select(dx =>
            {
                (double lat, double lon) = vp.ScreenToLatLon((Width / 2f) - dx, Height / 2f);
                return new[] { lat, lon };
            }),
        ];

        Assert.NotNull(Only(new Setup { HistoryCount = 3 }, ac).History);
        Assert.Null(Only(new Setup { HistoryCount = 3, Targets = Below }, ac).History);
    }

    [Fact]
    public void TheViewersOwnTrack_IsNeverFiltered()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Owner = "OAK_44_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C44";

        AssertDrawn(Only(BothBelow, ac));
    }

    [Fact]
    public void AHoveredLdb_IsStillFilteredByTheLdbLimits()
    {
        ScopeTrack track = Only(new Setup { Ldbs = Below, Hovered = "UAL238" }, OtherSectorsTrack());

        Assert.True(track.LdbHidden);
        Assert.False(track.Dwelled);
    }

    [Fact]
    public void AnInboundHandoffToTheViewer_IsExempt()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.HandoffPeer = "OAK_44_CTR";
        ac.HandoffPeerFacilityId = "ZOA";
        ac.HandoffPeerSectorCode = "C44";

        AssertDrawn(Only(BothBelow, ac));
    }

    [Fact]
    public void ALivePointoutInvolvingTheViewer_IsExempt()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.EramPointouts = [new EramPointoutDto(new EramSectorKey("ZOA", "12"), new EramSectorKey("ZOA", "44"), false, false)];

        AssertDrawn(Only(BothBelow, ac));
    }

    [Fact]
    public void AnRSideClearedPointout_IsNoExemption()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.EramPointouts = [new EramPointoutDto(new EramSectorKey("ZOA", "12"), new EramSectorKey("ZOA", "44"), true, true)];

        Assert.True(Only(BothBelow, ac).TargetHidden);
    }

    [Fact]
    public void AStarsTemplateTrack_IsNeverFiltered() =>
        AssertDrawn(Only(BothBelow with { TemplateId = ScopeTemplates.StarsId }, OtherSectorsTrack()));

    [Fact]
    public void TheSelectedTrack_StaysDrawn() => AssertDrawn(Only(BothBelow with { SelectFirst = true }, OtherSectorsTrack()));

    [Fact]
    public void WithNoViewer_NothingIsFiltered() => AssertDrawn(Only(BothBelow with { Viewer = ScopeViewer.None }, OtherSectorsTrack()));

    // YAAT-4059: CRC hides a target with no Mode C (and its history) until RADAR FILTER re-admits it; its LDB stays.
    [Fact]
    public void ATrackWithNoModeC_LosesItsTarget_AndKeepsItsLdb()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.TransponderMode = "Standby";

        ScopeTrack track = Only(BothBelow, ac);
        Assert.True(track.TargetHidden);
        Assert.False(track.LdbHidden);
    }

    [Fact]
    public void AHiddenTargetAndLdb_DrawNothing_WhereTheDefaultLimitsDrawThem()
    {
        AircraftModel ac = OtherSectorsTrack();
        using SKBitmap shown = Render(ScopeFrame.Build(Input(new Setup(), ac)));
        using SKBitmap hidden = Render(ScopeFrame.Build(Input(BothBelow, ac)));

        Assert.True(LitPixels(shown) > 0);
        Assert.Equal(0, LitPixels(hidden));
    }

    private static SKBitmap Render(ScopeFrame frame)
    {
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            frame,
            [],
            new Dictionary<string, string>(),
            ScopeBrightness.Default,
            12f,
            new ScopePalette(null, null, SKColors.White, null),
            [],
            null,
            new Dictionary<int, SKRect>(),
            null,
            null
        );
        renderer.Render(canvas, Viewport(), snapshot);
        canvas.Flush();
        return bitmap;
    }

    private static int LitPixels(SKBitmap bitmap) => bitmap.Pixels.Count(c => (c.Red | c.Green | c.Blue) != 0);
}
