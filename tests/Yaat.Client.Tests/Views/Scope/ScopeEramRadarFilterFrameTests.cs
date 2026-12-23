using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// ERAM's RADAR FILTER on the frame (YAAT-4059): a primary-only target is hidden by default with its history, its LDB kept,
/// and ALL PRIM brings it back; SELECT BEACON brings back a target whose code the QB list holds; ALL LDBS brings back an LDB
/// past the LDB limits; the selected aircraft, a STARS-template track and a frame with no viewer are never filtered.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeEramRadarFilterFrameTests
{
    private const int Width = 1000;
    private const int Height = 800;
    private const uint Code = 1234;

    private static readonly ScopeViewer EramViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    /// <summary>Limits the test aircraft's 230 lies outside.</summary>
    private static readonly EramAltitudeLimits Below = new(100, 200);

    private static readonly SKFont Font = new() { Size = 12f };
    private static readonly SKPaint Paint = new();

    private sealed record Setup
    {
        public string TemplateId { get; init; } = ScopeTemplates.EramId;
        public ScopeViewer Viewer { get; init; } = EramViewer;
        public EramAltitudeLimits Targets { get; init; } = EramAltitudeLimits.Default;
        public EramAltitudeLimits Ldbs { get; init; } = EramAltitudeLimits.Default;
        public EramRadarFilters Filters { get; init; }
        public IReadOnlyList<string> Codes { get; init; } = [];
        public bool SelectFirst { get; init; }
        public int HistoryCount { get; init; }
    }

    private static readonly float[] HistoryOffsets = [90f, 60f, 30f];

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static ScopeFrameInput Input(Setup setup, AircraftModel ac) =>
        new(
            [ac],
            setup.SelectFirst ? ac : null,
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
            SymbolTemplateId: setup.TemplateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        )
        {
            EramTargetAltitudeLimits = setup.Targets,
            EramLdbAltitudeLimits = setup.Ldbs,
            EramRadarFilters = setup.Filters,
            EramBeaconCodes = setup.Codes,
        };

    private static ScopeFrame Frame(Setup setup, AircraftModel ac) => ScopeFrame.Build(Input(setup, ac));

    private static ScopeTrack Only(Setup setup, AircraftModel ac) => Assert.Single(Frame(setup, ac).Tracks);

    /// <summary>A track at 230, squawking 1234, owned by another ERAM sector of the viewer's facility, so it draws ERAM's LDB.</summary>
    private static AircraftModel OtherSectorsTrack()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Owner = "OAK_12_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C12";
        ac.BeaconCode = Code;
        return ac;
    }

    /// <summary>The same track replying as a primary only: its transponder on standby, so it has no Mode C.</summary>
    private static AircraftModel PrimaryOnlyTrack()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.TransponderMode = "Standby";
        return ac;
    }

    [Fact]
    public void APrimaryOnlyTarget_IsHiddenByDefault_KeepingItsLdb_AndTargetAtMissesIt()
    {
        ScopeFrame frame = Frame(new Setup(), PrimaryOnlyTrack());

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.True(track.TargetHidden);
        Assert.False(track.LdbHidden);
        Assert.NotEmpty(track.Block.Fields);
        Assert.Null(track.VectorEnd);
        Assert.Null(frame.TargetAt(track.Symbol.X, track.Symbol.Y));
    }

    [Fact]
    public void AllPrim_ShowsAPrimaryOnlyTarget()
    {
        ScopeFrame frame = Frame(new Setup { Filters = EramRadarFilters.AllPrimary }, PrimaryOnlyTrack());

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.False(track.TargetHidden);
        Assert.Same(track.Aircraft, frame.TargetAt(track.Symbol.X, track.Symbol.Y));
    }

    [Fact]
    public void NonModeC_ChangesNothing() => Assert.True(Only(new Setup { Filters = EramRadarFilters.NonModeC }, PrimaryOnlyTrack()).TargetHidden);

    [Fact]
    public void SelectBeacon_ReAdmitsATargetWhoseCodeIsListed_PastTheTargetLimits()
    {
        Setup outside = new() { Targets = Below, Filters = EramRadarFilters.SelectBeacon };

        Assert.True(Only(outside, OtherSectorsTrack()).TargetHidden);
        Assert.False(Only(outside with { Codes = ["1234"] }, OtherSectorsTrack()).TargetHidden);
        Assert.True(Only(outside with { Codes = ["1234"], Filters = EramRadarFilters.None }, OtherSectorsTrack()).TargetHidden);
    }

    /// <summary>
    /// A non-replying transponder sends no code (CRC's target beacon code is null on standby or off), so SELECT BEACON never
    /// re-admits it, whatever the QB list holds.
    /// </summary>
    [Fact]
    public void SelectBeacon_LeavesANonReplyingTargetHidden_ThoughItsCodeIsListed() =>
        Assert.True(Only(new Setup { Filters = EramRadarFilters.SelectBeacon, Codes = ["1234"] }, PrimaryOnlyTrack()).TargetHidden);

    /// <summary>A replying target with no Mode C (coasting) whose code is listed is still re-admitted by SELECT BEACON.</summary>
    [Fact]
    public void SelectBeacon_ReAdmitsAReplyingTargetWithNoModeC_WhoseCodeIsListed()
    {
        AircraftModel ac = OtherSectorsTrack();
        ac.EramIsCoastTrack = true;

        Assert.True(Only(new Setup { Filters = EramRadarFilters.SelectBeacon }, ac).TargetHidden);
        Assert.False(Only(new Setup { Filters = EramRadarFilters.SelectBeacon, Codes = ["1234"] }, ac).TargetHidden);
    }

    /// <summary>
    /// SELECT BEACON on, the QB list holding 1234 or not, against the target limits the track's 230 lies outside: the target
    /// and its history come back only for a replying transponder squawking a listed code.
    /// </summary>
    [Theory]
    [InlineData("replyingListed", false)]
    [InlineData("replyingUnlisted", true)]
    [InlineData("notReplyingListed", true)]
    public void SelectBeacon_TargetAndHistory_ByReplyAndListing(string subject, bool hidden)
    {
        AircraftModel ac = (subject == "notReplyingListed") ? PrimaryOnlyTrack() : OtherSectorsTrack();
        MapViewport vp = Viewport();
        ac.PositionHistory =
        [
            .. HistoryOffsets.Select(dx =>
            {
                (double lat, double lon) = vp.ScreenToLatLon((Width / 2f) - dx, Height / 2f);
                return new[] { lat, lon };
            }),
        ];
        Setup setup = new()
        {
            Targets = Below,
            Filters = EramRadarFilters.SelectBeacon,
            Codes = (subject == "replyingUnlisted") ? ["4321"] : ["1234"],
            HistoryCount = 3,
        };

        ScopeTrack track = Only(setup, ac);

        Assert.Equal(hidden, track.TargetHidden);
        Assert.Equal(hidden, track.History is null);
    }

    [Fact]
    public void AllLdbs_ReAdmitsAnLdbPastTheLdbLimits()
    {
        Assert.True(Only(new Setup { Ldbs = Below }, OtherSectorsTrack()).LdbHidden);
        Assert.False(Only(new Setup { Ldbs = Below, Filters = EramRadarFilters.AllLdbs }, OtherSectorsTrack()).LdbHidden);
    }

    [Fact]
    public void TheSelectedAircraft_StaysDrawn() => Assert.False(Only(new Setup { SelectFirst = true }, PrimaryOnlyTrack()).TargetHidden);

    [Fact]
    public void AStarsTemplateTrack_IsUnaffected() =>
        Assert.False(Only(new Setup { TemplateId = ScopeTemplates.StarsId }, PrimaryOnlyTrack()).TargetHidden);

    [Fact]
    public void WithNoViewer_NothingIsFiltered() => Assert.False(Only(new Setup { Viewer = ScopeViewer.None }, PrimaryOnlyTrack()).TargetHidden);
}
