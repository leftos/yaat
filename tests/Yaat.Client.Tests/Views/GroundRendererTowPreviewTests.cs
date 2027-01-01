using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;

namespace Yaat.Client.Tests.Views;

/// <summary>
/// Renders a ground view frame (<see cref="GroundRenderer.Render"/>) with the tow of a B738 on OAK's taxiway B past the first point
/// behind it, and probes the tow's path and the aircraft's outline where it ends; without a tow neither is drawn.
/// </summary>
public class GroundRendererTowPreviewTests
{
    public GroundRendererTowPreviewTests() => Yaat.Sim.Testing.TestVnasData.EnsureInitialized();

    private const int SurfacePx = 800;
    private const double FeetPerDegLat = 364_567.2;
    private const float PxPerFt = 1f;
    private const string TowedType = "B738";

    private static readonly SKColor LegColor = new(255, 80, 210);

    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public void ATow_DrawsItsPath_AndTheAircraftsOutlineAtItsEnd(double rotationDeg)
    {
        TugPlan plan = TowPastTheFirstPoint();
        MapViewport vp = Viewport(plan, rotationDeg);

        using SKBitmap bitmap = Render(vp, new TowPreview(plan, TowedType));

        Assert.Equal(LegColor, PixelAt(bitmap, OnThePath(vp, plan)));
        SKColor background = bitmap.GetPixel(1, 1);
        foreach (float side in new[] { -1f, 1f })
        {
            Assert.Contains(LegColor, Around(bitmap, OnTheAircraft(vp, plan.End, 0.05f, side)));
            SKColor fill = PixelAt(bitmap, OnTheAircraft(vp, plan.End, 0f, side * 0.5f));
            Assert.True((fill.Red > background.Red) && (fill.Red < LegColor.Red), $"the wing should be lightly filled, was {fill}");
        }
    }

    [Fact]
    public void NoTow_DrawsNeither()
    {
        TugPlan plan = TowPastTheFirstPoint();
        MapViewport vp = Viewport(plan, 0);

        using SKBitmap bitmap = Render(vp, null);

        SKColor background = bitmap.GetPixel(1, 1);
        Assert.Equal(background, PixelAt(bitmap, OnThePath(vp, plan)));
        Assert.All(Around(bitmap, OnTheAircraft(vp, plan.End, 0.05f, 1f)), pixel => Assert.Equal(background, pixel));
        Assert.Equal(background, PixelAt(bitmap, OnTheAircraft(vp, plan.End, 0f, 0.5f)));
    }

    private static TugPlan TowPastTheFirstPoint()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(Path.Combine("TestData", "oak.geojson")),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        );
        (LatLon behind, LatLon ahead) = (layout.Nodes[10].Position, layout.Nodes[160].Position);
        var heading = new TrueHeading(GeoMath.BearingTo(behind, ahead));
        LatLon position = GeoMath.ProjectPoint(behind, heading, GeoMath.DistanceNm(behind, ahead) / 2.0);
        PushPastOffers? offers = GroundCommandHandler.FindPushPastOffers(layout, new PushPastStance(position, heading, TowedType, true));
        Assert.NotNull(offers);
        var request = new TugRequest
        {
            Start = new PushbackPose(position, heading.Degrees),
            StartsAtStand = false,
            StandName = null,
            Footprint = AircraftFootprint.FromType(TowedType),
            MovementArea = MovementAreaClassification.For(layout),
            Goals = [offers.Offers[0].Goal],
            ParkedNeighbours = [],
            DistantNeighbours = [],
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };
        TugPlan? plan = TugMovePlanner.Plan(layout, request, out string refusal);
        Assert.True(plan is not null, refusal);
        return plan;
    }

    private static MapViewport Viewport(TugPlan plan, double rotationDeg) =>
        new()
        {
            CenterLat = plan.End.Position.Lat,
            CenterLon = plan.End.Position.Lon,
            Zoom = PxPerFt * FeetPerDegLat / 5000.0,
            PixelWidth = SurfacePx,
            PixelHeight = SurfacePx,
            RotationDeg = rotationDeg,
        };

    /// <summary>The screen point of a sample early in the tow, clear of the outline at its end.</summary>
    private static (float X, float Y) OnThePath(MapViewport vp, TugPlan plan)
    {
        IReadOnlyList<PushbackPose> samples = plan.Moves[0].Samples;
        LatLon early = samples[samples.Count / 4].Position;
        Assert.True(GeoMath.DistanceNm(early, plan.End.Position) * GeoMath.FeetPerNm > 100, "the tow is too short to tell its path from its end");
        return vp.LatLonToScreen(early.Lat, early.Lon);
    }

    /// <summary>
    /// The screen point of a place on the aircraft standing at <paramref name="pose"/>: <paramref name="along"/> of its half length
    /// ahead of its centre and <paramref name="across"/> of its half wingspan to the right.
    /// </summary>
    private static (float X, float Y) OnTheAircraft(MapViewport vp, PushbackPose pose, float along, float across)
    {
        FaaAircraftRecord record = FaaAircraftDatabase.Get(TowedType) ?? throw new InvalidOperationException($"no FAA record for {TowedType}");
        float ahead = along * GroundRenderer.AircraftLengthFt(record) * 0.5f * PxPerFt;
        float right = across * (float)(record.WingspanFt ?? 0) * 0.5f * PxPerFt;
        (float x, float y) = vp.LatLonToScreen(pose.Position.Lat, pose.Position.Lon);
        (float sin, float cos) = MathF.SinCos((float)((pose.NoseTrueDeg - vp.RotationDeg) * Math.PI / 180.0));
        return (x + (ahead * sin) + (right * cos), y - (ahead * cos) + (right * sin));
    }

    private static SKColor PixelAt(SKBitmap bitmap, (float X, float Y) at) => bitmap.GetPixel((int)MathF.Round(at.X), (int)MathF.Round(at.Y));

    private static List<SKColor> Around(SKBitmap bitmap, (float X, float Y) at) =>
        [.. from dx in Enumerable.Range(-2, 5) from dy in Enumerable.Range(-2, 5) select PixelAt(bitmap, (at.X + dx, at.Y + dy))];

    private static SKBitmap Render(MapViewport vp, TowPreview? tow)
    {
        var bitmap = new SKBitmap(SurfacePx, SurfacePx);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new GroundRenderer();
        renderer.Render(
            canvas,
            vp,
            new GroundLayoutDto("TST", [], [], null, null, null, IsRunwaysOnly: false),
            [],
            selectedAircraft: null,
            hoveredNodeId: null,
            hoveredRunwayEnd: null,
            hoverRoute: null,
            previewRoute: null,
            scopePreview: null,
            drawnRoutePreview: null,
            drawHoverPreview: null,
            drawWaypoints: null,
            pushWaypointMarks: null,
            pushPlan: null,
            towPreview: tow,
            dataBlockOffsets: null,
            deconflictOffsets: null,
            showDebugInfo: false,
            cornerLines: [],
            showRunwayLabels: false,
            showTaxiwayLabels: false,
            showHoldShort: GroundFilterMode.Off,
            showParking: GroundFilterMode.Off,
            showSpot: GroundFilterMode.Off,
            shownTaxiRoutes: null,
            highlightedCallsigns: null,
            hiddenDataBlockCallsigns: null,
            backgroundImage: null,
            towerCabMap: null,
            showSatelliteImage: false,
            satelliteImageBrightness: 100,
            showVideoMapOverlay: false,
            videoMapOverlayBrightness: 100,
            showYaatLayout: true,
            yaatLayoutBrightness: 100,
            showAdwMarkings: false,
            ctrlNodeHover: null
        );
        return bitmap;
    }
}
