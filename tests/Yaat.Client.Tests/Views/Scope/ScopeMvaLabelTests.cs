using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.SectorSlices;
using Yaat.Sim.Simulation;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The Ctrl-hover label's rows: the MVA readout, a rule, then one row per sector slice over the pointer, highest first, in
/// aligned three-digit columns (SFC for 0, UNL for 999); over an aircraft's target the row holding it is the one drawn in
/// inverse video. Also the label box's flip at the view's right and bottom edges.
/// </summary>
public class ScopeMvaLabelTests
{
    // The readout the canvas hands the builder when an MVA chart covers the point.
    private const string MvaText = "MVA 3000 (9)";

    // Mid-Pacific: under no MVA chart and outside every ZOA sector slice.
    private static readonly LatLon OpenOcean = new(30.0, -140.0);

    // Offshore California under one center shelf only: Pac South's 35, SFC to UNL.
    private static readonly LatLon PacificShelf = new(36.4, -123.4);

    // Inside Area North's 41 (090-230), where SFO's 19s give Area B its SFOE shape.
    private static readonly LatLon SfoApproachCorner = new(37.9996, -122.41707);

    // Inside two shelves of one sector: Area D's Richmond, 080-190 and SFC-040.
    private static readonly LatLon RichmondShelves = new(37.75752, -121.90586);

    private static readonly SKPoint At = new(120f, 90f);

    private static readonly ActiveRunways SfoArrivals = ActiveRunways.Empty.With("SFO", [new ActiveRunway("19L", ActiveRunwayUse.Arrival)]);

    public ScopeMvaLabelTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void NoSliceUnderThePointer_KeepsTodaysSingleLine()
    {
        Assert.Empty(Slices(OpenOcean, ActiveRunways.Empty));

        ScopeMvaHover hover = Label(MvaText, OpenOcean, ActiveRunways.Empty, new ScopeMvaAircraft(OpenOcean, 20000));

        ScopeMvaLine[] lines = [.. hover.Lines];
        Assert.Equal(new[] { new ScopeMvaLine(MvaText, false) }, lines);
        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void NoMvaOverSlices_ShowsTheRowsWithoutTheMvaLineOrRule()
    {
        ScopeMvaHover hover = Label(null, PacificShelf, ActiveRunways.Empty, aircraft: null);

        Assert.Equal(Slices(PacificShelf, ActiveRunways.Empty).Count, hover.Lines.Count);
        Assert.DoesNotContain(hover.Lines, line => line.IsRule);
        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void OneSlice_MvaThenRuleThenItsRow()
    {
        SectorSlice only = Assert.Single(Slices(PacificShelf, ActiveRunways.Empty));

        ScopeMvaHover hover = Label(MvaText, PacificShelf, ActiveRunways.Empty, aircraft: null);

        Assert.Equal(3, hover.Lines.Count);
        Assert.Equal(MvaText, hover.Lines[0].Text);
        Assert.True(hover.Lines[1].IsRule);
        Assert.StartsWith($"{only.SectorName} ({only.Owner.Facility})", hover.Lines[2].Text, StringComparison.Ordinal);
        Assert.EndsWith("  SFC  UNL", hover.Lines[2].Text, StringComparison.Ordinal);
        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void StackedShelvesOfOneSector_OneRowPerShelf_HighestFirst()
    {
        SectorSlice[] slices = [.. Slices(RichmondShelves, ActiveRunways.Empty)];

        ScopeMvaHover hover = Label(MvaText, RichmondShelves, ActiveRunways.Empty, aircraft: null);

        string[] rows = Rows(hover);
        Assert.Equal(slices.Length, rows.Length);
        int higher = Array.FindIndex(slices, s => s.SectorName == "Richmond");
        int lower = Array.FindLastIndex(slices, s => s.SectorName == "Richmond");
        Assert.True(higher < lower);
        Assert.StartsWith("Richmond (NCT)", rows[higher], StringComparison.Ordinal);
        Assert.EndsWith("  080  190", rows[higher], StringComparison.Ordinal);
        Assert.StartsWith("Richmond (NCT)", rows[lower], StringComparison.Ordinal);
        Assert.EndsWith("  SFC  040", rows[lower], StringComparison.Ordinal);
    }

    [Fact]
    public void EveryRowsFloorAndCeilingColumnsLineUp()
    {
        string[] rows = Rows(Label(null, RichmondShelves, ActiveRunways.Empty, aircraft: null));

        Assert.True(rows.Length > 1);
        Assert.Single(rows.Select(row => row.Length).Distinct());
        Assert.All(rows, row => Assert.Equal("  ", row[^5..^3]));
    }

    [Fact]
    public void TraconAreas_UseTheFlowTheActiveRunwaysSelect()
    {
        IReadOnlyList<SectorSlice> sfoEast = Slices(SfoApproachCorner, SfoArrivals);

        Assert.All(sfoEast.Where(s => s.Kind == SectorAreaKind.Tracon), s => Assert.Equal("SFOE", s.Flow));
        Assert.Contains(sfoEast, s => (s.AreaName == "Area B") && (s.SectorName == "Boulder"));

        string[] rows = Rows(Label(null, SfoApproachCorner, SfoArrivals, aircraft: null));
        Assert.Contains(rows, row => row.StartsWith("Boulder (NCT)", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Contains("SFOE", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Contains("SFOW", StringComparison.Ordinal));
    }

    [Fact]
    public void NoActiveRunways_UseEachTraconsDefaultFlow()
    {
        IReadOnlyList<SectorSlice> defaults = Slices(SfoApproachCorner, ActiveRunways.Empty);

        Assert.All(defaults.Where(s => s.Kind == SectorAreaKind.Tracon), s => Assert.Equal("SFOW", s.Flow));
        Assert.DoesNotContain(defaults, s => s.SectorName == "Boulder");
        Assert.Contains(defaults, s => s.SectorName == "Richmond");

        string[] rows = Rows(Label(null, SfoApproachCorner, ActiveRunways.Empty, aircraft: null));
        Assert.Contains(rows, row => row.StartsWith("Richmond (NCT)", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.StartsWith("Boulder (NCT)", StringComparison.Ordinal));
    }

    [Fact]
    public void PointOutsideEverySliceAndNoMva_GivesNoLabel()
    {
        Assert.Empty(Slices(OpenOcean, ActiveRunways.Empty));

        Assert.Null(Build(null, OpenOcean, ActiveRunways.Empty, aircraft: null));
    }

    [Fact]
    public void AircraftInABand_HighlightsItsSliceRow()
    {
        ScopeMvaHover hover = Label(null, SfoApproachCorner, SfoArrivals, new ScopeMvaAircraft(SfoApproachCorner, 20000));

        int index = Assert.NotNull(hover.HighlightIndex);
        string row = hover.Lines[index].Text;
        Assert.StartsWith("41 (ZOA)", row, StringComparison.Ordinal);
        Assert.EndsWith("  090  230", row, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedBandBoundary_HighlightsOnlyTheHigherSlice()
    {
        ScopeMvaHover hover = Label(null, SfoApproachCorner, SfoArrivals, new ScopeMvaAircraft(SfoApproachCorner, 9000));

        Assert.Contains(
            hover.Lines,
            line => (line.Text.StartsWith("Boulder (NCT)", StringComparison.Ordinal)) && (line.Text.EndsWith("  060  090", StringComparison.Ordinal))
        );
        int index = Assert.NotNull(hover.HighlightIndex);
        string row = hover.Lines[index].Text;
        Assert.StartsWith("41 (ZOA)", row, StringComparison.Ordinal);
        Assert.EndsWith("  090  230", row, StringComparison.Ordinal);
    }

    [Fact]
    public void NoAircraft_NoRowHighlighted()
    {
        ScopeMvaHover hover = Label(null, SfoApproachCorner, SfoArrivals, aircraft: null);

        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void AircraftOutsideEveryListedRing_NoRowHighlighted()
    {
        ScopeMvaHover hover = Label(null, SfoApproachCorner, SfoArrivals, new ScopeMvaAircraft(OpenOcean, 20000));

        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void AircraftInAGapBetweenBands_NoRowHighlighted()
    {
        // 41 tops out at 230 and 36 starts at 240: 235 is in neither.
        ScopeMvaHover hover = Label(null, SfoApproachCorner, SfoArrivals, new ScopeMvaAircraft(SfoApproachCorner, 23500));

        Assert.Null(hover.HighlightIndex);
    }

    [Fact]
    public void NoTargetUnderThePointer_NoAircraftToHighlight()
    {
        AircraftModel aircraft = ScopeTestAircraft.CreateModel();
        MapViewport viewport = ViewportAt(aircraft.Position);
        ScopeFrame frame = Frame(aircraft, viewport);
        (float x, float y) = viewport.LatLonToScreen(aircraft.Position.Lat, aircraft.Position.Lon);

        Assert.NotNull(ScopeCanvas.AircraftUnder(frame, new SKPoint(x, y)));
        Assert.Null(ScopeCanvas.AircraftUnder(frame, new SKPoint(x + 200f, y)));
    }

    [Fact]
    public void GroundAircraft_NoAircraftToHighlight()
    {
        AircraftModel aircraft = ScopeTestAircraft.CreateModel();
        aircraft.IsOnGround = true;
        MapViewport viewport = ViewportAt(aircraft.Position);
        ScopeFrame frame = Frame(aircraft, viewport);
        (float x, float y) = viewport.LatLonToScreen(aircraft.Position.Lat, aircraft.Position.Lon);

        Assert.Null(ScopeCanvas.AircraftUnder(frame, new SKPoint(x, y)));
    }

    [Fact]
    public void LabelWithRoomAtTheRightAndBottom_StaysBelowAndRightOfThePointer()
    {
        SKPoint origin = ScopeMapToolsRenderer.MvaLabelOrigin(200f, 60f, new SKPoint(100f, 100f), 800f, 600f);

        Assert.True(origin.X > 100f);
        Assert.True(origin.Y > 100f);
        Assert.True(origin.X + 200f <= 800f);
        Assert.True(origin.Y + 60f <= 600f);
    }

    [Fact]
    public void LabelPastTheRightAndBottomEdges_FlipsToTheOtherSideOfThePointer()
    {
        SKPoint origin = ScopeMapToolsRenderer.MvaLabelOrigin(200f, 60f, new SKPoint(700f, 570f), 800f, 600f);

        Assert.True(origin.X < 700f);
        Assert.True(origin.Y < 570f);
        Assert.True(origin.X + 200f <= 800f);
        Assert.True(origin.Y + 60f <= 600f);
    }

    private static ScopeMvaHover? Build(string? mvaText, LatLon point, ActiveRunways runways, ScopeMvaAircraft? aircraft) =>
        ScopeMvaReadout.Build(mvaText, Slices(point, runways), aircraft, At);

    private static ScopeMvaHover Label(string? mvaText, LatLon point, ActiveRunways runways, ScopeMvaAircraft? aircraft) =>
        Build(mvaText, point, runways, aircraft) ?? throw new InvalidOperationException("The label should exist at this point.");

    private static IReadOnlyList<SectorSlice> Slices(LatLon point, ActiveRunways runways) =>
        NavigationDatabase.Instance.SectorSlices.SlicesAt(point, runways);

    private static string[] Rows(ScopeMvaHover hover) =>
        [.. hover.Lines.Where(line => (!line.IsRule) && (!line.Text.StartsWith("MVA ", StringComparison.Ordinal))).Select(line => line.Text)];

    private static MapViewport ViewportAt(LatLon center) =>
        new()
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            CenterLat = center.Lat,
            CenterLon = center.Lon,
        };

    private static ScopeFrame Frame(AircraftModel aircraft, MapViewport viewport)
    {
        using var font = new SKFont { Size = 12f };
        using var paint = new SKPaint();
        var metrics = ScopeTextMetrics.FromStyle(new TextStyle(font, paint));
        var input = new ScopeFrameInput(
            [aircraft],
            null,
            viewport,
            ScopeTemplates.StarsId,
            metrics,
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
            SymbolTemplateId: ScopeTemplates.StarsId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }
}
