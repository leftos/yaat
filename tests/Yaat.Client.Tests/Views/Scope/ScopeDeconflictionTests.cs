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
/// The Scope's datablock deconfliction: Off leaves every block at its preferred offset; Snap and Free-form spread
/// overlapping blocks apart, Snap onto the compass positions; a dragged block is pinned and avoided; a hidden block takes no
/// part; the preferred side follows the student's leader direction; every template deconflicts.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeDeconflictionTests
{
    private const int Width = 1000;
    private const int Height = 800;
    private const float FontSize = 12f;

    // Free-form slides blocks a damped step per build; a pair settles well inside this many.
    private const int FreeFormBuilds = 100;

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    /// <summary>Builds the frame of <paramref name="aircraft"/> through <paramref name="build"/>, with the fonts alive meanwhile.</summary>
    private static T Frame<T>(IReadOnlyList<AircraftModel> aircraft, FrameSetup setup, Func<ScopeFrameInput, T> build, ScopeViewer? viewer = null)
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
            aircraft,
            setup.Selected,
            Viewport(),
            setup.TemplateId ?? ScopeTemplates.StarsId,
            ScopeTextMetrics.FromStyle(new TextStyle(font, paint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = viewer ?? ScopeViewer.None,
            },
            setup.Offsets ?? new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            ScopeProfile.OthersFull,
            VectorMinutes: 0,
            VectorOwnership: ScopeVectorOwnership.All,
            HistoryCount: 0,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            HiddenCallsigns: setup.Hidden,
            SyncLeaderDirection: setup.SyncLeader,
            SymbolTemplateId: setup.TemplateId ?? ScopeTemplates.StarsId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return build(input);
    }

    private static ScopeFrame Deconflicted(DatablockDeconflictMode mode, IReadOnlyList<AircraftModel> aircraft, FrameSetup setup = default) =>
        Frame(aircraft, setup, input => new ScopeDeconfliction().Build(mode, input, step: true));

    private static ScopeFrame Plain(IReadOnlyList<AircraftModel> aircraft, FrameSetup setup = default) => Frame(aircraft, setup, ScopeFrame.Build);

    // YAAT-4061: with deconfliction on, the ERAM line-0 P is part of the block's footprint. A block just clear of the one above it
    // gains a P that reaches into that block; Snap moves the pair until the P no longer overlaps it.
    [Fact]
    public void Snap_EramLine0Pointout_IsPartOfTheBlockFootprint()
    {
        var viewer = new ScopeViewer(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);
        var setup = new FrameSetup(TemplateId: ScopeTemplates.EramId);
        AircraftModel[] pair = StackedEramPair(viewer, setup);
        pair[1].EramPointouts = [new EramPointoutDto(new EramSectorKey("ZOA", "44"), new EramSectorKey("ZOA", "35"), false, false)];

        ScopeFrame plain = Frame(pair, setup, ScopeFrame.Build, viewer);
        ScopeFrame snapped = Frame(
            pair,
            setup,
            input => new ScopeDeconfliction().Build(DatablockDeconflictMode.CompassSnap, input, step: true),
            viewer
        );

        Assert.True(Overlap(PointoutRect(plain, pair[1]), TrackOf(plain, pair[0].Callsign).Block.Bounds) > 0, "the P reaches into the block above");
        Assert.Equal(0f, Overlap(PointoutRect(snapped, pair[1]), TrackOf(snapped, pair[0].Callsign).Block.Bounds));
        Assert.Equal(0f, PairOverlap(snapped));
    }

    private static SKRect PointoutRect(ScopeFrame frame, AircraftModel ac) =>
        TrackOf(frame, ac.Callsign).Block.Fields.Single(f => f.Slot == ScopeFieldSlot.EramPointoutMark).Rect;

    // Two ERAM tracks one above the other, the lower one's block (with no P) 2 px below the upper one's, measured on a plain frame.
    private static AircraftModel[] StackedEramPair(ScopeViewer viewer, FrameSetup setup)
    {
        const double probeDeltaLat = 0.01;
        AircraftModel[] probe = OverlappingPair(secondLon: -122.0);
        probe[1].Position = new LatLon(37.0 - probeDeltaLat, -122.0);
        ScopeFrame plain = Frame(probe, setup, ScopeFrame.Build, viewer);
        ScopeTrack upper = TrackOf(plain, probe[0].Callsign);
        float pxPerDegree = Math.Abs(TrackOf(plain, probe[1].Callsign).Symbol.Y - upper.Symbol.Y) / (float)probeDeltaLat;
        float dy = upper.Block.Bounds.Height + 2f;
        probe[1].Position = new LatLon(37.0 - (dy / pxPerDegree), -122.0);
        return probe;
    }

    /// <summary>Two tracks a hair apart, so their default blocks all but cover each other.</summary>
    private static AircraftModel[] OverlappingPair() => OverlappingPair(secondLon: -122.0005);

    // The second track's longitude that sets the pair's anchors 12 px past the engine's close-pair limit (block width less
    // twice its height), measured on a plain frame.
    private static double PartingSecondLon()
    {
        const double probeDeltaLon = 0.0075;
        AircraftModel[] probe = OverlappingPair(secondLon: -122.0 - probeDeltaLon);
        ScopeFrame plain = Plain(probe);
        ScopeTrack first = TrackOf(plain, probe[0].Callsign);
        float pxPerDegree = Math.Abs(first.Symbol.X - TrackOf(plain, probe[1].Callsign).Symbol.X) / (float)probeDeltaLon;
        SKRect block = first.Block.Bounds;
        float dx = block.Width - (2 * block.Height) + 12f;
        return -122.0 - (dx / pxPerDegree);
    }

    private static AircraftModel[] OverlappingPair(double secondLon)
    {
        AircraftModel first = ScopeTestAircraft.CreateModel();
        AircraftModel second = ScopeTestAircraft.CreateModel();
        second.Callsign = "SWA1234";
        second.Position = new LatLon(37.0, secondLon);
        return [first, second];
    }

    private static ScopeTrack TrackOf(ScopeFrame frame, string callsign) => frame.Tracks.Single(t => t.Aircraft.Callsign == callsign);

    private static float Overlap(SKRect a, SKRect b)
    {
        float w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        float h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return ((w > 0) && (h > 0)) ? w * h : 0f;
    }

    private static float PairOverlap(ScopeFrame frame) => Overlap(frame.Tracks[0].Block.Bounds, frame.Tracks[1].Block.Bounds);

    /// <summary>
    /// The offsets Snap may give <paramref name="track"/>'s block: its preferred offset, or one of the eight compass positions
    /// on the base leader ring or an outer one.
    /// </summary>
    private static List<SKPoint> SnapPositions(ScopeTrack track, SKPoint preferred)
    {
        var o = DatablockDeconfliction.Options.Default(new SKRect(0, 0, Width, Height));
        SKPoint origin = track.Symbol + track.BlockOffset;
        SKRect b = track.Block.Bounds;
        var atOrigin = new SKRect(b.Left - origin.X, b.Top - origin.Y, b.Right - origin.X, b.Bottom - origin.Y);
        List<SKPoint> positions = [preferred];
        for (int ring = 0; ring <= o.MaxExtraRings; ring++)
        {
            float gap = o.LeaderGap + (ring * o.LeaderRingStep);
            for (int hx = -1; hx <= 1; hx++)
            {
                for (int hy = -1; hy <= 1; hy++)
                {
                    if ((hx != 0) || (hy != 0))
                    {
                        float x = (hx * (gap + (atOrigin.Width / 2f))) - atOrigin.MidX;
                        float y = (hy * (gap + (atOrigin.Height / 2f))) - atOrigin.MidY;
                        positions.Add(new SKPoint(x, y));
                    }
                }
            }
        }

        return positions;
    }

    [Fact]
    public void ModeOff_LeavesEveryBlockAtItsPreferredOffset()
    {
        AircraftModel[] pair = OverlappingPair();

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.Off, pair);

        Assert.True(PairOverlap(frame) > 0);
        Assert.All(frame.Tracks, t => Assert.Equal(DatablockText.DefaultOffset, t.BlockOffset));
    }

    [Fact]
    public void Snap_TwoOverlappingBlocks_NoLongerOverlap_EachAtASnapPosition()
    {
        AircraftModel[] pair = OverlappingPair();
        Assert.True(PairOverlap(Plain(pair)) > 0);

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.CompassSnap, pair);

        Assert.Equal(0f, PairOverlap(frame));
        foreach (ScopeTrack track in frame.Tracks)
        {
            Assert.Contains(
                SnapPositions(track, DatablockText.DefaultOffset),
                p => (Math.Abs(p.X - track.BlockOffset.X) < 0.5f) && (Math.Abs(p.Y - track.BlockOffset.Y) < 0.5f)
            );
        }
    }

    [Fact]
    public void FreeForm_TwoOverlappingBlocks_PartOneAboveTheOther()
    {
        // Past the block width less twice its height, under which the shared engine's pair settles crossed with a sliver; the
        // spacing comes from the measured block, since the block's width follows the platform's font metrics.
        AircraftModel[] pair = OverlappingPair(secondLon: PartingSecondLon());
        Assert.True(PairOverlap(Plain(pair)) > 0);
        var deconfliction = new ScopeDeconfliction();

        ScopeFrame frame = Frame(
            pair,
            default,
            input =>
            {
                ScopeFrame built = deconfliction.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                for (int i = 1; i < FreeFormBuilds; i++)
                {
                    built = deconfliction.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                }

                return built;
            }
        );

        Assert.Equal(0f, PairOverlap(frame));
        Assert.Equal(DatablockText.DefaultOffset.Y, TrackOf(frame, "SWA1234").BlockOffset.Y, 0.5);
        Assert.True(TrackOf(frame, pair[0].Callsign).BlockOffset.Y > (DatablockText.DefaultOffset.Y + 30));
    }

    [Fact]
    public void FreeForm_BuildsThatDoNotStep_LeaveTheResolvedOffsetsUnchanged()
    {
        AircraftModel[] pair = OverlappingPair();
        var deconfliction = new ScopeDeconfliction();

        (ScopeFrame stepped, List<ScopeFrame> reused, Dictionary<string, SKPoint> after) = Frame(
            pair,
            default,
            input =>
            {
                ScopeFrame first = deconfliction.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                var before = new Dictionary<string, SKPoint>(deconfliction.ResolvedOffsets);
                List<ScopeFrame> frames =
                [
                    .. Enumerable.Range(0, 3).Select(_ => deconfliction.Build(DatablockDeconflictMode.FreeForm, input, step: false)),
                ];
                Assert.Equal(before, deconfliction.ResolvedOffsets);
                return (first, frames, before);
            }
        );

        Assert.NotEmpty(after);
        foreach (ScopeFrame frame in reused)
        {
            Assert.All(frame.Tracks, t => Assert.Equal(TrackOf(stepped, t.Aircraft.Callsign).Block.Bounds, t.Block.Bounds));
        }
    }

    [Fact]
    public void FreeForm_OneRender_StepsOnce_WhateverBuildsCameBetween()
    {
        AircraftModel[] pair = OverlappingPair();
        var withHovers = new ScopeDeconfliction();
        var rendersOnly = new ScopeDeconfliction();

        Frame(
            pair,
            default,
            input =>
            {
                withHovers.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                for (int i = 0; i < 3; i++)
                {
                    withHovers.Build(DatablockDeconflictMode.FreeForm, input, step: false);
                }

                withHovers.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                rendersOnly.Build(DatablockDeconflictMode.FreeForm, input, step: true);
                return rendersOnly.Build(DatablockDeconflictMode.FreeForm, input, step: true);
            }
        );

        Assert.Equal(rendersOnly.ResolvedOffsets, withHovers.ResolvedOffsets);
    }

    [Fact]
    public void ADraggedBlock_StaysPut_AndTheOtherMoves()
    {
        AircraftModel[] pair = OverlappingPair();
        SKPoint manual = DatablockText.DefaultOffset;
        var offsets = new Dictionary<string, SKPoint> { [pair[0].Callsign] = manual };

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.CompassSnap, pair, new FrameSetup(Offsets: offsets));

        Assert.Equal(manual, TrackOf(frame, pair[0].Callsign).BlockOffset);
        Assert.NotEqual(DatablockText.DefaultOffset, TrackOf(frame, pair[1].Callsign).BlockOffset);
        Assert.Equal(0f, PairOverlap(frame));
    }

    [Fact]
    public void AHiddenBlock_IsNotMoved_AndIsNoObstacle()
    {
        AircraftModel[] pair = OverlappingPair();
        HashSet<string> hidden = [pair[0].Callsign];

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.CompassSnap, pair, new FrameSetup(Hidden: hidden));

        ScopeTrack hiddenTrack = TrackOf(frame, pair[0].Callsign);
        Assert.Empty(hiddenTrack.Block.Fields);
        Assert.Equal(DatablockText.DefaultOffset, hiddenTrack.BlockOffset);
        Assert.Equal(DatablockText.DefaultOffset, TrackOf(frame, pair[1].Callsign).BlockOffset);
    }

    [Fact]
    public void LeaderSyncOn_ThePreferredSideFollowsTheStudentsLeaderDirection()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.StudentLeaderDirection = 8;

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.CompassSnap, [ac], new FrameSetup(SyncLeader: true));

        // North: the block centres over the symbol, where the default offset would put it up and to the right.
        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(track.Symbol.X, track.Block.Bounds.MidX, 0.5);
        Assert.True(track.Block.Bounds.Bottom < track.Symbol.Y);
    }

    [Theory]
    [InlineData(ScopeTemplates.StarsId)]
    [InlineData(ScopeTemplates.EramId)]
    [InlineData(ScopeTemplates.MixedId)]
    public void EachTemplate_Deconflicts(string templateId)
    {
        AircraftModel[] pair = OverlappingPair();
        var setup = new FrameSetup(TemplateId: templateId);
        Assert.True(PairOverlap(Plain(pair, setup)) > 0);

        ScopeFrame frame = Deconflicted(DatablockDeconflictMode.CompassSnap, pair, setup);

        Assert.Equal(0f, PairOverlap(frame));
    }

    [Fact]
    public void BuildItems_PinsADraggedBlock_PrioritisesTheSelectedOne_AndLeavesAHiddenOneOut()
    {
        AircraftModel[] pair = OverlappingPair();
        AircraftModel third = ScopeTestAircraft.CreateModel();
        third.Callsign = "DAL5";
        var offsets = new Dictionary<string, SKPoint> { [pair[0].Callsign] = new SKPoint(-60, 12) };
        var setup = new FrameSetup(Offsets: offsets, Selected: pair[1], Hidden: new HashSet<string> { third.Callsign });

        List<DatablockDeconfliction.Item> items = Frame(
            [.. pair, third],
            setup,
            input => ScopeDeconfliction.BuildItems(ScopeFrame.Build(input), input)
        );

        Assert.Equal(2, items.Count);
        Assert.DoesNotContain(items, i => i.Callsign == third.Callsign);
        DatablockDeconfliction.Item dragged = items.Single(i => i.Callsign == pair[0].Callsign);
        Assert.True(dragged.IsPinned);
        Assert.False(dragged.IsPriority);
        Assert.Equal(new SKPoint(-60, 12), dragged.PreferredOffset);
        DatablockDeconfliction.Item selected = items.Single(i => i.Callsign == pair[1].Callsign);
        Assert.False(selected.IsPinned);
        Assert.True(selected.IsPriority);
        Assert.Equal(DatablockText.DefaultOffset, selected.PreferredOffset);
    }

    [Theory]
    [InlineData("off", DatablockDeconflictMode.Off)]
    [InlineData("SNAP", DatablockDeconflictMode.CompassSnap)]
    [InlineData("Free", DatablockDeconflictMode.FreeForm)]
    public void ModeNames_ParseCaseInsensitively_AndRoundTrip(string name, DatablockDeconflictMode mode)
    {
        Assert.Equal(mode, ScopeDeconfliction.ParseMode(name));
        Assert.Equal(name.ToLowerInvariant(), ScopeDeconfliction.NameOf(mode));
        Assert.Null(ScopeDeconfliction.ParseMode("compass"));
    }

    /// <summary>
    /// In a Mixed frame a STARS block keeps the circle's 2 px symbol pad: a STARS symbol 5 px off another STARS block (inside an
    /// ERAM glyph's 7.5 px keep-out, outside the circle's) leaves that block where it was whether or not an ERAM-look track is on
    /// screen elsewhere.
    /// </summary>
    [Fact]
    public void MixedFrame_StarsBlock_DeconflictsTheSame_WithOrWithoutAnEramTrackElsewhere()
    {
        using var pin = MapBlinkPin.Phase(true);
        var setup = new FrameSetup(TemplateId: ScopeTemplates.MixedId);
        AircraftModel first = StarsTrack("SWA1832");
        SKRect block = TrackOf(Plain([first], setup), first.Callsign).Block.Bounds;
        AircraftModel second = StarsTrack("DAL412");
        (double lat, double lon) = Viewport().ScreenToLatLon(block.Right + 5f, block.MidY);
        second.Position = new LatLon(lat, lon);
        AircraftModel eram = ScopeTestAircraft.CreateModel();
        eram.Callsign = "UAL123";
        (lat, lon) = Viewport().ScreenToLatLon(100, 100);
        eram.Position = new LatLon(lat, lon);

        ScopeFrame without = Deconflicted(DatablockDeconflictMode.CompassSnap, [first, second], setup);
        ScopeFrame with = Deconflicted(DatablockDeconflictMode.CompassSnap, [first, second, eram], setup);

        Assert.True(TrackOf(with, eram.Callsign).EramLook);
        Assert.False(TrackOf(with, first.Callsign).EramLook);
        Assert.False(TrackOf(with, second.Callsign).EramLook);
        Assert.Equal(TrackOf(without, first.Callsign).BlockOffset, TrackOf(with, first.Callsign).BlockOffset);
        Assert.Equal(TrackOf(without, second.Callsign).BlockOffset, TrackOf(with, second.Callsign).BlockOffset);
    }

    // A track owned at NCT 2S, which the Mixed template draws as STARS.
    private static AircraftModel StarsTrack(string callsign)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Callsign = callsign;
        ac.Owner = "OAK_APP";
        ac.OwnerFacilityId = "NCT";
        ac.OwnerSectorCode = "2S";
        return ac;
    }
}
