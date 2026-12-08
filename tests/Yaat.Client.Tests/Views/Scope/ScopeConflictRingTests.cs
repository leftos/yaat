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
/// The conflict ring: a STARS pair draws the 3 NM ring on both members, at half the ALERTS brightness while the pair is
/// suppressed; an ERAM pair draws a ring on each member at the probe's lateral minimum (5 NM, 3 NM when both are at or below
/// FL230) while CA RING is on, except on an MCI pair's Mode C intruder, and none while it is off. A member of several ERAM pairs
/// takes the largest ring, and a member not on the scope counts as above FL230. CA RING governs ERAM rings only: a track in both
/// a STARS and an ERAM pair draws the ERAM ring while CA RING is on and the STARS ring while it is off.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeConflictRingTests
{
    private static readonly MapViewport Vp = new()
    {
        PixelWidth = 1000,
        PixelHeight = 800,
        CenterLat = 37.0,
        CenterLon = -122.0,
    };

    private static ScopeFrame Frame(
        string templateId,
        ScopeAlertOptions alerts,
        IReadOnlyList<ConflictAlertDto>? eramPairs,
        params AircraftModel[] aircraft
    ) => Frame(templateId, alerts, eramPairs, [], aircraft);

    private static ScopeFrame Frame(
        string templateId,
        ScopeAlertOptions alerts,
        IReadOnlyList<ConflictAlertDto>? eramPairs,
        IReadOnlyList<ConflictAlertDto> starsPairs,
        params AircraftModel[] aircraft
    ) => ScopeFrame.Build(Input(templateId, alerts, eramPairs, starsPairs, aircraft, viewer: ScopeViewer.None));

    // Compact metrics measure with this font for as long as a frame built from them is read, so it lives as long as the class.
    private static readonly SKFont Font = new() { Size = 12f };

    private static readonly SKPaint Paint = new();

    /// <summary>
    /// A frame seen by <paramref name="viewer"/>; with a viewer, others' tracks draw Partial, so a Full block of another
    /// position's track is one a conflict pair forced Full.
    /// </summary>
    private static ScopeFrame ViewerFrame(
        string templateId,
        ScopeAlertOptions alerts,
        IReadOnlyList<ConflictAlertDto>? eramPairs,
        IReadOnlyList<ConflictAlertDto> starsPairs,
        AircraftModel[] aircraft,
        ScopeViewer viewer
    ) => ScopeFrame.Build(Input(templateId, alerts, eramPairs, starsPairs, aircraft, viewer));

    /// <summary>The input of a frame seen by <paramref name="viewer"/>, its blocks and symbols drawn with <paramref name="templateId"/>.</summary>
    private static ScopeFrameInput Input(
        string templateId,
        ScopeAlertOptions alerts,
        IReadOnlyList<ConflictAlertDto>? eramPairs,
        IReadOnlyList<ConflictAlertDto> starsPairs,
        AircraftModel[] aircraft,
        ScopeViewer viewer
    )
    {
        string othersLevel = (viewer == ScopeViewer.None) ? ScopeProfile.OthersFull : ScopeProfile.OthersPartial;
        return new ScopeFrameInput(
            aircraft,
            null,
            Vp,
            templateId,
            ScopeTextMetrics.FromStyle(new TextStyle(Font, Paint)),
            alerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = viewer,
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
            EramConflicts: eramPairs,
            StarsConflicts: starsPairs,
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180
        );
    }

    private static ScopeConflictRing? RingOf(ScopeFrame frame, string callsign) =>
        Assert.Single(frame.Tracks, t => t.Aircraft.Callsign == callsign).Rings.ConflictRing;

    private static (AircraftModel A, AircraftModel B, ConflictAlertDto Pair) StarsPair()
    {
        AircraftModel a = ScopeTestAircraft.CreateModel();
        AircraftModel b = ScopeTestAircraft.CreateConflictPeer();
        return (a, b, ScopeTestAircraft.StarsPair(a.Callsign, b.Callsign));
    }

    private static (AircraftModel A, AircraftModel B) EramMembers(double altitudeA, double altitudeB)
    {
        AircraftModel a = ScopeTestAircraft.CreateModel();
        AircraftModel b = ScopeTestAircraft.CreateConflictPeer();
        a.Altitude = altitudeA;
        b.Altitude = altitudeB;
        return (a, b);
    }

    private static ConflictAlertDto EramPair(string? intruder) =>
        new("ESTCA_SWA1234_UAL238", "UAL238", "SWA1234", ConflictAlertKind.Eram, IntruderCallsign: intruder);

    /// <summary>An ERAM pair of <paramref name="callsignA"/> and <paramref name="callsignB"/> with no Mode C intruder.</summary>
    private static ConflictAlertDto EramPairOf(string callsignA, string callsignB) =>
        new($"ESTCA_{callsignA}_{callsignB}", callsignA, callsignB, ConflictAlertKind.Eram, IntruderCallsign: null);

    /// <summary>A third track, apart from <see cref="ScopeTestAircraft.CreateModel"/> and its conflict peer.</summary>
    private static AircraftModel ThirdTrack(double altitude) =>
        new()
        {
            Callsign = "DAL9",
            AircraftType = "A321",
            FiledAircraftType = "A321",
            FlightRules = "IFR",
            Position = new LatLon(37.05, -122.0),
            Altitude = altitude,
            GroundSpeed = 250,
        };

    /// <summary>
    /// <see cref="ScopeTestAircraft.CreateModel"/>, both it and its peer at FL350, drawn with the ERAM template: in a STARS pair
    /// (suppressed or not) and in a shown ERAM pair as asked, CA RING on or off. Returns the track and its conflict ring.
    /// </summary>
    private static (AircraftModel Ac, ScopeConflictRing? Ring) EramTemplateRing(bool inStarsPair, bool suppressed, bool inEramPair, bool caRing)
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);
        ConflictAlertDto[] starsPairs = inStarsPair ? [ScopeTestAircraft.StarsPair(a.Callsign, b.Callsign) with { Suppressed = suppressed }] : [];
        ConflictAlertDto[]? eramPairs = inEramPair ? [EramPair(intruder: null)] : null;
        ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts with { ShowEramCaRing = caRing }, eramPairs, starsPairs, a, b);
        return (a, RingOf(frame, a.Callsign));
    }

    private static void AssertRing(ScopeConflictRing? ring, AircraftModel ac, double radiusNm, bool dimmed)
    {
        Assert.NotNull(ring);
        Assert.Equal(radiusNm, ring.RadiusNm);
        Assert.Equal(dimmed, ring.Dimmed);
        Assert.Equal(ScopeRingGeometry.Circle(ac.Position, radiusNm, Vp), ring.Points);
    }

    /// <summary>An acting STARS viewer in <paramref name="facility"/>, so pair members are others' tracks and draw Partial unforced.</summary>
    private static ScopeViewer StarsViewer(string facility) => new(new ActingPosition($"{facility}_APP", facility, "1A"), facility, null, facility);

    /// <summary>The CA field's text in <paramref name="callsign"/>'s block, or empty when the block lays none out.</summary>
    private static string CaTextOf(ScopeFrame frame, string callsign) =>
        Assert
            .Single(frame.Tracks, t => t.Aircraft.Callsign == callsign)
            .Block.Fields.Where(f => f.Slot == ScopeFieldSlot.ConflictAlert)
            .Select(f => f.Text)
            .FirstOrDefault()
        ?? "";

    /// <summary>
    /// YAAT-108: a STARS pair only NCT owns draws its CA ring, its CA line naming the peer and its block forced Full for an NCT
    /// viewer, and none of them for a FAT viewer.
    /// </summary>
    [Theory]
    [InlineData("NCT", true)]
    [InlineData("FAT", false)]
    public void AStarsPair_DrawsItsConflict_OnlyForAViewerInAnOwnerFacility(string viewerFacility, bool drawn)
    {
        using var pin = MapBlinkPin.Phase(true);
        (AircraftModel a, AircraftModel b, ConflictAlertDto pair) = StarsPair();
        ScopeFrameInput input = Input(ScopeTemplates.StarsId, ScopeTestAircraft.AllAlerts, null, [pair], [a, b], StarsViewer(viewerFacility));

        var frame = ScopeFrame.Build(input);

        Assert.Equal(drawn, RingOf(frame, a.Callsign) is not null);
        Assert.Equal(drawn, RingOf(frame, b.Callsign) is not null);
        ScopeTrack track = Assert.Single(frame.Tracks, t => t.Aircraft.Callsign == a.Callsign);
        Assert.Equal(drawn, track.Level == ScopeBlockLevel.Full);
        Assert.Equal(drawn ? DatablockText.BuildConflictLine(a, b) : "", CaTextOf(frame, a.Callsign));
    }

    /// <summary>
    /// YAAT-108: a track in two STARS pairs, the first-ranked owned only in NCT and the other only in FAT, draws for each viewer
    /// the peer of the pair that viewer is shown.
    /// </summary>
    [Theory]
    [InlineData("NCT", false)]
    [InlineData("FAT", true)]
    public void ATrackInTwoStarsPairs_DrawsThePeerOfThePairTheViewerIsShown(string viewerFacility, bool drawsTheFatPeer)
    {
        using var pin = MapBlinkPin.Phase(true);
        (AircraftModel a, AircraftModel b, ConflictAlertDto nctPair) = StarsPair();
        AircraftModel c = ThirdTrack(9000);
        ConflictAlertDto fatPair = ScopeTestAircraft.StarsPair(a.Callsign, c.Callsign) with { ShownFacilities = ["FAT"] };
        string nctLine = DatablockText.BuildConflictLine(a, b);
        string fatLine = DatablockText.BuildConflictLine(a, c);
        Assert.NotEqual(nctLine, fatLine);

        var frame = ScopeFrame.Build(
            Input(ScopeTemplates.StarsId, ScopeTestAircraft.AllAlerts, null, [nctPair, fatPair], [a, b, c], StarsViewer(viewerFacility))
        );

        Assert.Equal(drawsTheFatPeer ? fatLine : nctLine, CaTextOf(frame, a.Callsign));
        Assert.Equal(drawsTheFatPeer, RingOf(frame, c.Callsign) is not null);
        Assert.Equal(!drawsTheFatPeer, RingOf(frame, b.Callsign) is not null);
    }

    [Fact]
    public void AStarsPair_DrawsA3NmRing_OnBothMembers()
    {
        (AircraftModel a, AircraftModel b, ConflictAlertDto pair) = StarsPair();

        ScopeFrame frame = Frame(ScopeTemplates.StarsId, ScopeTestAircraft.AllAlerts, null, [pair], a, b);

        AssertRing(RingOf(frame, a.Callsign), a, 3.0, dimmed: false);
        AssertRing(RingOf(frame, b.Callsign), b, 3.0, dimmed: false);
    }

    [Fact]
    public void ASuppressedStarsPair_DrawsItsRingDimmed_AtHalfTheAlertsBrightness()
    {
        (AircraftModel a, AircraftModel b, ConflictAlertDto pair) = StarsPair();

        ScopeConflictRing? ring = RingOf(
            Frame(ScopeTemplates.StarsId, ScopeTestAircraft.AllAlerts, null, [pair with { Suppressed = true }], a, b),
            a.Callsign
        );

        AssertRing(ring, a, 3.0, dimmed: true);
        Assert.Equal(40, ScopeRenderer.ConflictRingPercent(ring!, 80));
        Assert.Equal(80, ScopeRenderer.ConflictRingPercent(ring! with { Dimmed = false }, 80));
    }

    [Fact]
    public void WithConflictAlertsOff_AStarsPairDrawsNoRing()
    {
        (AircraftModel a, AircraftModel b, ConflictAlertDto pair) = StarsPair();

        Assert.Null(
            RingOf(Frame(ScopeTemplates.StarsId, ScopeTestAircraft.AllAlerts with { ShowConflictAlerts = false }, null, [pair], a, b), a.Callsign)
        );
    }

    [Fact]
    public void AnEramPairAboveFl230_DrawsA5NmRing_OnEachMember()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 22000);

        ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: null)], a, b);

        AssertRing(RingOf(frame, a.Callsign), a, 5.0, dimmed: false);
        AssertRing(RingOf(frame, b.Callsign), b, 5.0, dimmed: false);
    }

    [Fact]
    public void AnEramProfilesPair_WithTheEuroScopeDatablock_DrawsTheEramRing()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);
        ScopeFrameInput input = Input(
            ScopeTemplates.EuroScopeId,
            ScopeTestAircraft.AllAlerts,
            [EramPair(intruder: null)],
            [],
            [a, b],
            ScopeViewer.None
        );

        var frame = ScopeFrame.Build(input with { SymbolTemplateId = ScopeTemplates.EramId });

        AssertRing(RingOf(frame, a.Callsign), a, 5.0, dimmed: false);
        AssertRing(RingOf(frame, b.Callsign), b, 5.0, dimmed: false);
    }

    [Fact]
    public void AnEramPairBothAtOrBelowFl230_DrawsA3NmRing()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(23000, 22000);

        ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: null)], a, b);

        AssertRing(RingOf(frame, a.Callsign), a, 3.0, dimmed: false);
        AssertRing(RingOf(frame, b.Callsign), b, 3.0, dimmed: false);
    }

    [Fact]
    public void WithCaRingOff_AnEramPairDrawsNoRing()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);

        ScopeFrame frame = Frame(
            ScopeTemplates.EramId,
            ScopeTestAircraft.AllAlerts with
            {
                ShowEramCaRing = false,
            },
            [EramPair(intruder: null)],
            a,
            b
        );

        Assert.Null(RingOf(frame, a.Callsign));
        Assert.Null(RingOf(frame, b.Callsign));
    }

    [Fact]
    public void AnEramMciPair_DrawsNoRingOnItsModeCIntruder()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);

        ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: b.Callsign)], a, b);

        Assert.Null(RingOf(frame, b.Callsign));
    }

    [Fact]
    public void AnEramMciPair_ItsTrackedSideIsFull_Flashes_AndDrawsTheRing()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);

        ScopeFrame frame;
        using (MapBlinkPin.Phase(false))
        {
            frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: b.Callsign)], a, b);
        }
        ScopeTrack tracked = Assert.Single(frame.Tracks, t => t.Aircraft.Callsign == a.Callsign);

        Assert.Equal(ScopeBlockLevel.Full, tracked.Level);
        Assert.All(tracked.Block.Fields, f => Assert.Equal("", f.Text));
        AssertRing(tracked.Rings.ConflictRing, a, 5.0, dimmed: false);
    }

    [Fact]
    public void AnEramPairWithNoIntruder_RingsBothMembers()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(35000, 35000);

        ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: null)], a, b);

        AssertRing(RingOf(frame, a.Callsign), a, 5.0, dimmed: false);
        AssertRing(RingOf(frame, b.Callsign), b, 5.0, dimmed: false);
    }

    [Fact]
    public void ATrackInSeveralEramPairs_TakesTheLargestRing()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(22000, 22000);
        AircraftModel c = ThirdTrack(35000);
        ConflictAlertDto low = EramPairOf(a.Callsign, b.Callsign);
        ConflictAlertDto high = EramPairOf(a.Callsign, c.Callsign);

        ConflictAlertDto[][] orders =
        [
            [low, high],
            [high, low],
        ];
        foreach (ConflictAlertDto[] pairs in orders)
        {
            ScopeFrame frame = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, pairs, a, b, c);

            AssertRing(RingOf(frame, a.Callsign), a, 5.0, dimmed: false);
            AssertRing(RingOf(frame, b.Callsign), b, 3.0, dimmed: false);
            AssertRing(RingOf(frame, c.Callsign), c, 5.0, dimmed: false);
        }
    }

    [Fact]
    public void AnEramPairMemberOffTheScope_CountsAsAboveFl230()
    {
        (AircraftModel a, AircraftModel b) = EramMembers(22000, 22000);

        ScopeFrame bothOn = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: null)], a, b);
        ScopeFrame peerOff = Frame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, [EramPair(intruder: null)], a);

        AssertRing(RingOf(bothOn, a.Callsign), a, 3.0, dimmed: false);
        AssertRing(RingOf(peerOff, a.Callsign), a, 5.0, dimmed: false);
    }

    [Fact]
    public void AnEramTemplateBlock_InAStarsPair_IsForcedFull_WithTheCaLine_AndDrawsTheStars3NmRing()
    {
        (AircraftModel a, AircraftModel b, ConflictAlertDto pair) = StarsPair();
        AircraftModel alone = ThirdTrack(23000);
        AircraftModel[] othersTracks = [a, alone];
        foreach (AircraftModel ac in othersTracks)
        {
            ac.Owner = "OAK_12_CTR";
            ac.OwnerFacilityId = "ZOA";
            ac.OwnerSectorCode = "C12";
        }
        var viewer = new ScopeViewer(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

        ScopeFrame frame = ViewerFrame(ScopeTemplates.EramId, ScopeTestAircraft.AllAlerts, null, [pair], [a, b, alone], viewer);
        ScopeTrack track = Assert.Single(frame.Tracks, t => t.Aircraft.Callsign == a.Callsign);

        Assert.Equal(ScopeBlockLevel.Partial, Assert.Single(frame.Tracks, t => t.Aircraft.Callsign == alone.Callsign).Level);
        Assert.Equal(ScopeBlockLevel.Full, track.Level);
        Assert.Equal(ScopeColorToken.ConflictAlert, Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.ConflictAlert).Token);
        AssertRing(track.Rings.ConflictRing, a, 3.0, dimmed: false);
    }

    [Fact]
    public void AnEramTemplateTrackInNoPair_DrawsNoRing_WhateverCaRingSays()
    {
        Assert.Null(EramTemplateRing(inStarsPair: false, suppressed: false, inEramPair: false, caRing: true).Ring);
        Assert.Null(EramTemplateRing(inStarsPair: false, suppressed: false, inEramPair: false, caRing: false).Ring);
    }

    [Fact]
    public void WithCaRingOff_AnEramTemplateTrackInAStarsPair_DrawsTheStars3NmRing()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: false, inEramPair: false, caRing: false);

        AssertRing(ring, ac, 3.0, dimmed: false);
    }

    [Fact]
    public void WithCaRingOff_AnEramTemplateTrackInASuppressedStarsPair_DrawsTheStarsRingDimmed()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: true, inEramPair: false, caRing: false);

        AssertRing(ring, ac, 3.0, dimmed: true);
    }

    [Fact]
    public void WithCaRingOn_ATrackInAnEramAndAStarsPair_DrawsTheEramRing()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: false, inEramPair: true, caRing: true);

        AssertRing(ring, ac, 5.0, dimmed: false);
    }

    [Fact]
    public void WithCaRingOn_ATrackInAnEramAndASuppressedStarsPair_DrawsTheEramRingUndimmed()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: true, inEramPair: true, caRing: true);

        AssertRing(ring, ac, 5.0, dimmed: false);
    }

    [Fact]
    public void WithCaRingOff_ATrackInAnEramAndAStarsPair_KeepsItsStars3NmRing()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: false, inEramPair: true, caRing: false);

        AssertRing(ring, ac, 3.0, dimmed: false);
    }

    [Fact]
    public void WithCaRingOff_ATrackInAnEramAndASuppressedStarsPair_KeepsItsStarsRingDimmed()
    {
        (AircraftModel ac, ScopeConflictRing? ring) = EramTemplateRing(inStarsPair: true, suppressed: true, inEramPair: true, caRing: false);

        AssertRing(ring, ac, 3.0, dimmed: true);
    }
}
