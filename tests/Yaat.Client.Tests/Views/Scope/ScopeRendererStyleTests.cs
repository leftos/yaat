using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins how <see cref="ScopeRenderer"/> draws the field styles and the type-mismatch token: the dim squawk tail draws
/// pixel for pixel as today's <see cref="TargetColors.DrawSquawkMismatchLine"/>, a struck-through field gets a line of
/// the block colour at the font's strikeout position, and the type-mismatch token draws in today's amber.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeRendererStyleTests
{
    private const float FontSize = 12f;
    private const int Width = 1000;
    private const int Height = 800;

    // Today's renderer's block colour, and the Scope's own copy of TargetColors.TypeMismatchColor; the tests pin they match.
    private static readonly SKColor BlockColor = SKColors.White;
    private static readonly SKColor TypeMismatchColor = new(0xFF, 0xB0, 0x30);

    // The MVA tint colours the Scope draws below and at the MVA; the tests pin the drawn pixels to them.
    private static readonly SKColor MvaBelowColor = new(255, 90, 90);
    private static readonly SKColor MvaAtColor = new(255, 200, 60);

    // The Scope's own copies of TargetColors.StarsUnownedColor and StaleAlpha; the tests pin they match.
    private static readonly SKColor StarsUnownedColor = new(50, 205, 50);
    private const byte StaleAlpha = 128;

    /// <summary>The palette with no preferences: no tints, a white selected symbol.</summary>
    private static readonly ScopePalette NoTints = new(null, null, SKColors.White, null);

    /// <summary>KOAK, inside a 2,000 ft MVA sector.</summary>
    private static readonly LatLon Koak = new(37.7213, -122.2208);

    private static MapViewport Viewport() => Viewport(37.0, -122.0);

    private static MapViewport Viewport(double centerLat, double centerLon) =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = centerLat,
            CenterLon = centerLon,
        };

    private static ScopeFrame Frame(AircraftModel ac) => Frame(ac, Viewport());

    private static ScopeFrame Frame(AircraftModel ac, MapViewport viewport) => Frame(ac, viewport, ScopeTemplates.StarsId);

    private static ScopeFrame Frame(AircraftModel ac, MapViewport viewport, string templateId)
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        using var paint = new SKPaint();
        var metrics = ScopeTextMetrics.FromStyle(new TextStyle(font, paint));
        var input = new ScopeFrameInput(
            [ac],
            null,
            viewport,
            templateId,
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
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }

    private static SKBitmap Render(ScopeFrame frame) => Render(frame, Viewport(), null);

    private static SKBitmap Render(ScopeFrame frame, MapViewport viewport, ScopeMinSep? minSep)
    {
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            frame,
            [],
            new Dictionary<string, string>(),
            ScopeBrightness.Default,
            FontSize,
            NoTints,
            [],
            null,
            new Dictionary<int, SKRect>(),
            minSep,
            null
        );
        renderer.Render(canvas, viewport, snapshot);
        canvas.Flush();
        return bitmap;
    }

    private static FieldRect FieldOf(ScopeFrame frame, ScopeFieldSlot slot) =>
        Assert.Single(Assert.Single(frame.Tracks).Block.Fields, f => f.Slot == slot);

    private static SKRectI PixelsOf(FieldRect field) => SKRectI.Ceiling(field.Rect, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DimTail_DrawsAsTodaysSquawkMismatchLine(bool flashOn)
    {
        using var pin = MapBlinkPin.Phase(flashOn);
        ScopeFrame frame = Frame(ScopeTestAircraft.CreateSquawkMismatch());
        FieldRect squawk = FieldOf(frame, ScopeFieldSlot.Squawk);

        using SKBitmap scope = Render(frame);
        using var today = new SKBitmap(Width, Height);
        using (var canvas = new SKCanvas(today))
        using (SKFont font = PlatformHelper.MonospaceFontBold(FontSize))
        using (var paint = new SKPaint { IsAntialias = true })
        {
            canvas.Clear(SKColors.Black);
            TargetColors.DrawSquawkMismatchLine(
                canvas,
                new SquawkLineDraw(squawk.Text, squawk.Rect.Left, squawk.Rect.Bottom, BlockColor),
                font,
                paint
            );
            canvas.Flush();
        }

        SKRectI area = PixelsOf(squawk);
        int lit = 0;
        var mismatches = new List<string>();
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                SKColor expected = today.GetPixel(x, y);
                lit += (expected == SKColors.Black) ? 0 : 1;
                if (scope.GetPixel(x, y) != expected)
                {
                    mismatches.Add($"({x},{y}) {scope.GetPixel(x, y)} != {expected}");
                }
            }
        }

        Assert.True(lit > 0, "today's squawk line drew nothing in the field rect");
        Assert.Empty(mismatches);
    }

    [Fact]
    public void Strikethrough_BrightensEveryColumnOfModeCAtTheStrikeoutPosition()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.TransponderMode = "Standby";
        ScopeFrame frame = Frame(ac);
        FieldRect modeC = FieldOf(frame, ScopeFieldSlot.ModeC);

        using SKBitmap struck = Render(frame);
        using SKBitmap unstruck = Render(WithoutStyle(frame));

        Assert.Empty(ColumnsNotBrightened(struck, unstruck, modeC));
    }

    [Fact]
    public void Strikethrough_ModeCOn_DrawsNoModeCField()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.TransponderMode = "C";

        ScopeFrame frame = Frame(ac);

        Assert.DoesNotContain(Assert.Single(frame.Tracks).Block.Fields, f => f.Slot == ScopeFieldSlot.ModeC);
        Assert.All(Assert.Single(frame.Tracks).Block.Fields, f => Assert.Equal(ScopeFieldStyle.None, f.Style));
    }

    [Fact]
    public void TypeMismatchToken_DrawsTodaysAmber()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.FiledAircraftType = "B744";
        ScopeFrame frame = Frame(ac);
        FieldRect cwtType = FieldOf(frame, ScopeFieldSlot.CwtType);

        using SKBitmap bitmap = Render(frame);

        Assert.Equal(ScopeColorToken.TypeMismatch, cwtType.Token);
        Assert.True(AnyPixel(bitmap, PixelsOf(cwtType), TypeMismatchColor), "no pixel of the type-mismatch colour in the cwt/type field");
    }

    [Fact]
    public void MvaBelowToken_DrawsTodaysRed()
    {
        using var pin = MapBlinkPin.Phase(true);
        (FieldRect altitude, SKBitmap bitmap) = RenderAtKoak(1800);
        using (bitmap)
        {
            Assert.Equal(ScopeColorToken.MvaBelow, altitude.Token);
            Assert.True(AnyPixel(bitmap, PixelsOf(altitude), MvaBelowColor), "no pixel of the MVA-below colour in the altitude field");
        }
    }

    [Fact]
    public void MvaAtToken_DrawsTodaysAmber()
    {
        using var pin = MapBlinkPin.Phase(true);
        (FieldRect altitude, SKBitmap bitmap) = RenderAtKoak(2000);
        using (bitmap)
        {
            Assert.Equal(ScopeColorToken.MvaAt, altitude.Token);
            Assert.True(AnyPixel(bitmap, PixelsOf(altitude), MvaAtColor), "no pixel of the MVA-at colour in the altitude field");
        }
    }

    [Fact]
    public void PointoutToken_DrawsYellow_WhileTheRestOfTheTagKeepsItsColour()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.PointoutStatus = "Pending";
        ac.PointoutSenderCode = "1M";
        ac.PointoutRecipientCode = "2N";
        ScopeFrame frame = Frame(ac, Viewport(), ScopeTemplates.EuroScopeId);
        FieldRect pointout = FieldOf(frame, ScopeFieldSlot.PointoutSectors);

        using SKBitmap bitmap = Render(frame);

        Assert.Equal(ScopeColorToken.Pointout, pointout.Token);
        Assert.True(AnyPixel(bitmap, PixelsOf(pointout), SKColors.Yellow), "no yellow pixel in the point-out field");
        Assert.True(AnyPixel(bitmap, PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign)), BlockColor), "the callsign lost the block colour");
    }

    [Fact]
    public void UnownedBlock_DrawsItsDefaultTextAndLeaderInLimeGreen()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.StudentDatablockColor = StarsDatablockColor.Unowned;
        ScopeFrame frame = Frame(ac, selected: false, ScopeTestAircraft.AllDisplay);

        using SKBitmap bitmap = Render(frame, NoTints);

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(ScopeBlockColor.StudentUnowned, track.BlockColor);
        Assert.True(AnyPixel(bitmap, PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign)), StarsUnownedColor), "no lime-green pixel in the callsign");
        Assert.True(AnyPixel(bitmap, LeaderMidpoint(track), StarsUnownedColor), "no lime-green pixel on the leader");
    }

    [Fact]
    public void AssignedToMeBlock_DrawsItsTextLeaderAndSymbolInThePaletteTint()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.AssignedTo = "AB";
        ScopeDisplayOptions display = ScopeTestAircraft.AllDisplay with { UserInitials = "AB", AssignmentTint = true };
        ScopeFrame frame = Frame(ac, selected: false, display);
        var tint = new SKColor(0xFF, 0x00, 0xFF);

        using SKBitmap bitmap = Render(frame, NoTints with { AssignedToMe = tint });

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(ScopeBlockColor.AssignedToMe, track.BlockColor);
        Assert.True(AnyPixel(bitmap, PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign)), tint), "no tint pixel in the callsign");
        Assert.True(AnyPixel(bitmap, LeaderMidpoint(track), tint), "no tint pixel on the leader");
        Assert.True(AnyPixel(bitmap, SymbolLeftEdge(track), tint), "no tint pixel on the symbol");
    }

    [Fact]
    public void SelectedDefaultBlock_KeepsWhiteText_AndItsSymbolTakesTheSelectedColor()
    {
        using var pin = MapBlinkPin.Phase(true);
        ScopeFrame frame = Frame(ScopeTestAircraft.CreateModel(), selected: true, ScopeTestAircraft.AllDisplay);
        var selectedSymbol = new SKColor(0x00, 0xFF, 0x00);

        using SKBitmap bitmap = Render(frame, NoTints with { SelectedSymbol = selectedSymbol });

        ScopeTrack track = Assert.Single(frame.Tracks);
        SKRectI callsign = PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign));
        Assert.True(track.IsSelected);
        Assert.True(AnyPixel(bitmap, callsign, BlockColor), "no white pixel in the selected block's callsign");
        Assert.False(AnyPixel(bitmap, callsign, selectedSymbol), "the selected block's callsign took the selected colour");
        Assert.True(AnyPixel(bitmap, SymbolLeftEdge(track), selectedSymbol), "the selected symbol did not take the selected colour");
    }

    [Fact]
    public void StaleTrack_HalvesTheAlphaOfItsSymbolLeaderAndDefaultText_ButNotItsNote()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.LiveTrafficStale = true;
        ac.Note = "Watch wake";
        ScopeFrame frame = Frame(ac, selected: false, ScopeTestAircraft.AllDisplay);

        ScopeTrack track = Assert.Single(frame.Tracks);
        SKColor block = ScopeRenderer.BlockColorOf(track, NoTints);
        Assert.True(track.IsStale);
        Assert.Equal(ScopeColorToken.Note, FieldOf(frame, ScopeFieldSlot.InstructorNote).Token);
        Assert.Equal(StaleAlpha, ScopeRenderer.SymbolColorOf(track, NoTints).Alpha);
        Assert.Equal(StaleAlpha, block.Alpha);
        Assert.Equal(StaleAlpha, ScopeRenderer.ColorFor(ScopeColorToken.Default, block).Alpha);
        Assert.Equal(255, ScopeRenderer.ColorFor(ScopeColorToken.Note, block).Alpha);
    }

    [Fact]
    public void HighlightedAssignedToMeTrack_DrawsACyanBlock_AndATintedSymbol()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.AssignedTo = "AB";
        ScopeDisplayOptions display = ScopeTestAircraft.AllDisplay with { UserInitials = "AB", AssignmentTint = true };
        ScopeFrame frame = Frame(ac, selected: false, display, new HashSet<string> { ac.Callsign });
        var tint = new SKColor(0xFF, 0x00, 0xFF);

        using SKBitmap bitmap = Render(frame, NoTints with { AssignedToMe = tint });

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(ScopeBlockColor.Highlighted, track.BlockColor);
        Assert.True(AnyPixel(bitmap, PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign)), SKColors.Cyan), "no cyan pixel in the callsign");
        Assert.True(AnyPixel(bitmap, LeaderMidpoint(track), SKColors.Cyan), "no cyan pixel on the leader");
        Assert.True(AnyPixel(bitmap, SymbolLeftEdge(track), tint), "the highlighted track's symbol lost its tint");
    }

    [Fact]
    public void UnassignedTrack_DrawsItsSymbolInTheUnassignedTint()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.AssignedTo = "";
        ScopeDisplayOptions display = ScopeTestAircraft.AllDisplay with { UserInitials = "AB", UnassignedTint = true };
        ScopeFrame frame = Frame(ac, selected: false, display);
        var tint = new SKColor(0xFF, 0x80, 0x00);

        using SKBitmap bitmap = Render(frame, NoTints with { Unassigned = tint });

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(ScopeBlockColor.Unassigned, track.BlockColor);
        Assert.True(AnyPixel(bitmap, SymbolLeftEdge(track), tint), "no unassigned-tint pixel on the symbol");
    }

    [Fact]
    public void OtherRpoTrack_DrawsItsTextLeaderAndSymbolInTheOtherRpoTint()
    {
        using var pin = MapBlinkPin.Phase(true);
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.AssignedTo = "XY";
        ScopeDisplayOptions display = ScopeTestAircraft.AllDisplay with { UserInitials = "AB", UnassignedTint = true, OtherRpoTint = true };
        ScopeFrame frame = Frame(ac, selected: false, display);
        var tint = new SKColor(0xFF, 0xA5, 0x00);

        using SKBitmap bitmap = Render(frame, NoTints with { Unassigned = new SKColor(0x88, 0x88, 0x88), AssignedToOther = tint });

        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.Equal(ScopeBlockColor.AssignedToOther, track.BlockColor);
        Assert.True(AnyPixel(bitmap, PixelsOf(FieldOf(frame, ScopeFieldSlot.Callsign)), tint), "no other-RPO tint pixel in the callsign");
        Assert.True(AnyPixel(bitmap, LeaderMidpoint(track), tint), "no other-RPO tint pixel on the leader");
        Assert.True(AnyPixel(bitmap, SymbolLeftEdge(track), tint), "no other-RPO tint pixel on the symbol");
    }

    // The STARS look and the ERAM look alike: the block and the symbol take the other-RPO tint, and a selected symbol the
    // selected colour.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OtherRpoTrack_BlockAndSymbolTakeTheOtherRpoTint_AndASelectedSymbolTheSelectedColour(bool eramLook)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.AssignedTo = "XY";
        ScopeDisplayOptions display = ScopeTestAircraft.AllDisplay with { UserInitials = "AB", OtherRpoTint = true };
        var tint = new SKColor(0xFF, 0xA5, 0x00);
        var selectedColour = new SKColor(0x00, 0x40, 0xFF);
        ScopePalette palette = NoTints with { AssignedToOther = tint, SelectedSymbol = selectedColour };

        ScopeTrack track = Assert.Single(Frame(ac, selected: false, display).Tracks) with { EramLook = eramLook };
        ScopeTrack selected = Assert.Single(Frame(ac, selected: true, display).Tracks) with { EramLook = eramLook };

        Assert.Equal(ScopeBlockColor.AssignedToOther, track.BlockColor);
        Assert.Equal(tint, ScopeRenderer.BlockColorOf(track, palette));
        Assert.Equal(tint, ScopeRenderer.SymbolColorOf(track, palette));
        Assert.Equal(selectedColour, ScopeRenderer.SymbolColorOf(selected, palette));
    }

    [Fact]
    public void HsfPath_RunsRightThenDownToAHead_InsideItsCell()
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        float cellWidth = font.MeasureText(TrackPresenter.EramArrowCell);
        const float left = 10f;
        var field = new FieldRect(
            ScopeFieldSlot.HsfIndicator,
            new SKRect(left, 20f, left + cellWidth, 20f + FontSize),
            TrackPresenter.EramArrowCell,
            ScopeColorToken.Default,
            ScopeFieldStyle.HsfIndicator,
            ScopeFieldAction.None
        );

        using SKPath path = ScopeRenderer.HsfPath(field, font, 0, glyphPitch: null);

        SKPoint[] p = path.Points;
        Assert.Equal(p[0].Y, p[1].Y);
        Assert.True(p[1].X > p[0].X, "the stroke does not run rightwards");
        Assert.Equal(p[1].X, p[2].X);
        Assert.True(p[2].Y > p[1].Y, "the stroke does not turn down");
        Assert.Equal(field.Rect.Bottom, p[2].Y);
        Assert.Contains(p.Skip(3), q => (q.Y < p[2].Y) && (q.X < p[2].X));
        Assert.Contains(p.Skip(3), q => (q.Y < p[2].Y) && (q.X > p[2].X));
        Assert.All(p, q => Assert.InRange(q.X, left, left + cellWidth));
        Assert.All(p, q => Assert.InRange(q.Y, field.Rect.Top, field.Rect.Bottom));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.1)]
    [InlineData(0.2)]
    [InlineData(0.3)]
    [InlineData(0.4)]
    [InlineData(0.5)]
    [InlineData(0.6)]
    [InlineData(0.7)]
    [InlineData(0.8)]
    [InlineData(0.9)]
    public void HsfIndicator_DrawsInItsCellInTheBlockColour(double offset)
    {
        using var pin = MapBlinkPin.Phase(true);
        ScopeFrame frame = Shifted(HsfFrame(), (float)offset);
        FieldRect indicator = FieldOf(frame, ScopeFieldSlot.HsfIndicator);

        using SKBitmap drawn = Render(frame);
        using SKBitmap plain = Render(WithoutStyle(frame));

        SKRectI cell = PixelsOf(indicator);
        Assert.Equal(TrackPresenter.EramArrowCell, indicator.Text);
        // Compare the two renders, never the cell alone: the ground speed's last glyph can put ink in the cell's first pixel column.
        Assert.True(AnyAdded(drawn, plain, cell), "the style drew nothing in the HSF indicator cell");
        var slack = new SKRectI(cell.Left - 1, cell.Top - 1, cell.Right + 1, cell.Bottom + 1);
        Assert.False(AnyChangedOutside(drawn, plain, slack, band: 4), "the style drew outside the HSF indicator cell");
    }

    private static ScopeFrame HsfFrame()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.EramAssignedHeading = "270";
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
            [ac],
            null,
            Viewport(),
            ScopeTemplates.EramId,
            ScopeTextMetrics.FromStyle(new TextStyle(font, paint)),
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
            SymbolTemplateId: ScopeTemplates.EramId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }

    private static ScopeFrame Shifted(ScopeFrame frame, float dx)
    {
        ScopeTrack track = Assert.Single(frame.Tracks);
        ScopeBlockLayout block = track.Block with { Fields = [.. track.Block.Fields.Select(f => f.Offset(dx, 0))] };
        return frame with { Tracks = [track with { Block = block }] };
    }

    // A point east and north of the viewport's centre, in NM; the default viewport draws about 83 px a NM.
    private static LatLon MinSepAt(double eastNm, double northNm) =>
        new(37.0 + (northNm / 60.0), -122.0 + (eastNm / (60.0 * Math.Cos(37.0 * Math.PI / 180.0))));

    private static ScopeMinSep MinSepPair(LatLon a, double trackA, LatLon b, double trackB) =>
        new("UAL1", "DAL2", a, b, MinimumSeparation.Compute(new MinSepTrack(a, trackA, 240), new MinSepTrack(b, trackB, 240)));

    private static SKRectI Around(SKPoint p, int halfWidth, int top, int bottom) =>
        new((int)p.X - halfWidth, (int)p.Y + top, (int)p.X + halfWidth, (int)p.Y + bottom);

    private static SKPoint ScreenOf(LatLon p)
    {
        (float x, float y) = Viewport().LatLonToScreen(p.Lat, p.Lon);
        return new SKPoint(x, y);
    }

    // Any near-white pixel: every channel past 200.
    private static bool AnyWhite(SKBitmap bitmap, SKRectI area)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                if ((c.Red > 200) && (c.Green > 200) && (c.Blue > 200))
                {
                    return true;
                }
            }
        }
        return false;
    }

    // Reciprocal tracks 2 NM apart laterally: the predicted points are abeam, 2 NM apart, the label box between them.
    [Fact]
    public void MinSep_Converging_DrawsBothPredictedPointsAndTheBoxedReadout()
    {
        ScopeMinSep pair = MinSepPair(MinSepAt(-3, -1), 90, MinSepAt(3, 1), 270);
        MinSepConverging converging = Assert.IsType<MinSepConverging>(pair.Result);
        SKPoint pa = ScreenOf(converging.PointA);
        SKPoint pb = ScreenOf(converging.PointB);
        var mid = new SKPoint((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2);

        using SKBitmap bitmap = Render(new ScopeFrame(ScopeTemplates.StarsId, []) { SymbolTemplateId = ScopeTemplates.StarsId }, Viewport(), pair);

        Assert.True(AnyWhite(bitmap, Around(pa, 1, -1, 2)), "no white marker at the first predicted point");
        Assert.True(AnyWhite(bitmap, Around(pb, 1, -1, 2)), "no white marker at the second predicted point");
        // The readout's text, either side of the line between the points, which the box's fill covers.
        Assert.True(AnyWhite(bitmap, new SKRectI((int)mid.X - 20, (int)mid.Y - 5, (int)mid.X - 3, (int)mid.Y + 5)), "no readout in the box");
    }

    // Tracks pointing apart along one line: the line between them runs through the box at its middle row only.
    [Fact]
    public void MinSep_Diverging_DrawsTheNoXingBox()
    {
        ScopeMinSep pair = MinSepPair(MinSepAt(-2, 0), 270, MinSepAt(2, 0), 90);
        Assert.IsType<MinSepDiverging>(pair.Result);
        SKPoint mid = ScreenOf(MinSepAt(0, 0));

        using SKBitmap bitmap = Render(new ScopeFrame(ScopeTemplates.StarsId, []) { SymbolTemplateId = ScopeTemplates.StarsId }, Viewport(), pair);

        Assert.True(AnyWhite(bitmap, Around(mid, 20, -12, -3)), "no NO XING text above the line in the box");
        Assert.True(AnyWhite(bitmap, Around(mid, 20, 3, 12)), "no distance text below the line in the box");
    }

    // The pilot lens's colour, duplicated rather than exposed.
    private static readonly SKColor LensMagenta = new(255, 0, 255);

    // A shape running 200 px east to its tip, clear of the track's symbol and block.
    private static readonly SKPoint ShapeTail = new(100f, 700f);
    private static readonly SKPoint ShapeTip = new(300f, 700f);

    // Inside the arrowhead's flank above the line, 8 to 14 px back from the tip and 2 to 5 px off the line: the head is
    // 14 px long and 7 px wide each side at its base, and the 2 px line covers none of it.
    private static readonly SKRectI AboveTheLineNearTheTip = new(286, 695, 293, 698);

    private static SKBitmap RenderShape(NavRouteShapeKind kind)
    {
        ScopeTrack track = Assert.Single(Frame(ScopeTestAircraft.CreateModel()).Tracks);
        (bool dashed, bool arrow) = NavRouteShapeLook.For(kind);
        var shape = new ScopeIntentShape([ShapeTail, ShapeTip], dashed, arrow, null, []);
        return Render(
            new ScopeFrame(ScopeTemplates.StarsId, [track with { IntentPath = new ScopeIntentPath([], [shape]) }])
            {
                SymbolTemplateId = ScopeTemplates.StarsId,
            }
        );
    }

    [Fact]
    public void IntentShape_HeadingVector_DrawsAFilledArrowheadAtItsTip()
    {
        using var pin = MapBlinkPin.Phase(true);

        using SKBitmap bitmap = RenderShape(NavRouteShapeKind.HeadingVector);

        Assert.True(AnyPixel(bitmap, AboveTheLineNearTheTip, LensMagenta), "no arrowhead pixel beside the heading vector's tip");
    }

    [Fact]
    public void IntentShape_FinalApproachCourse_DrawsNoArrowhead()
    {
        using var pin = MapBlinkPin.Phase(true);

        using SKBitmap bitmap = RenderShape(NavRouteShapeKind.FinalApproachCourse);

        Assert.False(AnyLensTint(bitmap, AboveTheLineNearTheTip), "an arrowhead pixel beside the final approach course's tip");
    }

    // A named fix clear of the track's symbol and block, where its restriction tokens draw.
    private static readonly SKPoint RestrictionFixAt = new(100f, 700f);

    private const float RestrictionFontSize = 10f;

    private const string LatentText = "8000";

    private const string ActiveText = "210";

    private static SKBitmap RenderRestrictionTokens()
    {
        ScopeTrack track = Assert.Single(Frame(ScopeTestAircraft.CreateModel()).Tracks);
        var fix = new ScopeIntentFix(
            RestrictionFixAt,
            "FAITH",
            [
                [new NavRouteRestrictionToken(LatentText, Latent: true), new NavRouteRestrictionToken(ActiveText, Latent: false)],
            ]
        );
        var path = new ScopeIntentPath([new ScopeIntentSegment(null, [], [fix], null)], []);
        return Render(new ScopeFrame(ScopeTemplates.StarsId, [track with { IntentPath = path }]) { SymbolTemplateId = ScopeTemplates.StarsId });
    }

    [Fact]
    public void LatentRestrictionToken_DrawsAtFullBrightnessWithADashedUnderline()
    {
        using var pin = MapBlinkPin.Phase(true);
        using SKFont font = PlatformHelper.MonospaceFont(RestrictionFontSize);
        float latentLeft = RestrictionFixAt.X + 8f;
        float latentWidth = font.MeasureText(LatentText);
        float activeLeft = latentLeft + latentWidth + font.MeasureText("  ");
        float activeWidth = font.MeasureText(ActiveText);
        float baseline = RestrictionFixAt.Y + 8f;
        SKColor lens = ScopeBrightness.Apply(LensMagenta, ScopeBrightness.Default.Lens);

        using SKBitmap bitmap = RenderRestrictionTokens();

        AssertNearlyEqualColour(lens, Brightest(bitmap, Glyphs(latentLeft, latentWidth, baseline)));
        AssertNearlyEqualColour(lens, Brightest(bitmap, Glyphs(activeLeft, activeWidth, baseline)));
        Assert.False(IsNearlyColour(lens, DimmedOverBlack(lens)), "the tolerance accepts the dimmed token colour it must reject");
        Assert.True(MostRunsInARow(bitmap, BelowBaseline(latentLeft, latentWidth, baseline)) >= 2, "no dashed underline under the latent token");
        Assert.False(AnyLensTint(bitmap, BelowBaseline(activeLeft, activeWidth, baseline)), "an underline under the active token");
    }

    // How far a token's brightest glyph pixel may sit from its colour, per channel: the text rasteriser never fully covers a
    // pixel of a 10 px token on some platforms (Linux drew #fffd00fd for #ffff00ff), while a dimmed token lands far outside.
    private const int ColourTolerance = 3;

    // The alpha the pilot lens drew a latent token with before it underlined it instead.
    private const byte DimmedTokenAlpha = 115;

    /// <summary>Fails unless <paramref name="actual"/> is within <see cref="ColourTolerance"/> of <paramref name="expected"/>
    /// on every channel.</summary>
    private static void AssertNearlyEqualColour(SKColor expected, SKColor actual) =>
        Assert.True(IsNearlyColour(expected, actual), $"expected {expected} within {ColourTolerance} per channel, got {actual}");

    private static bool IsNearlyColour(SKColor expected, SKColor actual) =>
        (Math.Abs(expected.Red - actual.Red) <= ColourTolerance)
        && (Math.Abs(expected.Green - actual.Green) <= ColourTolerance)
        && (Math.Abs(expected.Blue - actual.Blue) <= ColourTolerance)
        && (Math.Abs(expected.Alpha - actual.Alpha) <= ColourTolerance);

    /// <summary>The pixel a token drawn in <paramref name="color"/> at the old dimmed alpha leaves on the black scope.</summary>
    private static SKColor DimmedOverBlack(SKColor color) =>
        new((byte)(color.Red * DimmedTokenAlpha / 255), (byte)(color.Green * DimmedTokenAlpha / 255), (byte)(color.Blue * DimmedTokenAlpha / 255));

    /// <summary>The band a token's glyphs fill: from ten pixels above its baseline up to the baseline.</summary>
    private static SKRectI Glyphs(float left, float width, float baseline) =>
        new((int)MathF.Floor(left), (int)MathF.Floor(baseline - 10f), (int)MathF.Ceiling(left + width), (int)MathF.Floor(baseline));

    /// <summary>The rows just below a token's baseline, where an underline two pixels down lands whatever it rounds to.</summary>
    private static SKRectI BelowBaseline(float left, float width, float baseline) =>
        new((int)MathF.Floor(left), (int)MathF.Floor(baseline + 1f), (int)MathF.Ceiling(left + width), (int)MathF.Floor(baseline + 4f));

    /// <summary>The brightest pixel in <paramref name="area"/>: the one a token's own colour reaches at full strength.</summary>
    private static SKColor Brightest(SKBitmap bitmap, SKRectI area)
    {
        SKColor brightest = SKColors.Black;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                if (Brightness(c) > Brightness(brightest))
                {
                    brightest = c;
                }
            }
        }
        return brightest;
    }

    /// <summary>The most separate runs of lens-tinted pixels any one row of <paramref name="area"/> holds.</summary>
    private static int MostRunsInARow(SKBitmap bitmap, SKRectI area)
    {
        int most = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            int runs = 0;
            bool litBefore = false;
            for (int x = area.Left; x < area.Right; x++)
            {
                bool lit = LensTint(bitmap.GetPixel(x, y));
                if (lit && !litBefore)
                {
                    runs++;
                }
                litBefore = lit;
            }
            most = Math.Max(most, runs);
        }
        return most;
    }

    // Any pixel the lens colour reached, even at the faint edge of an antialiased stroke: red and blue both lit.
    private static bool AnyLensTint(SKBitmap bitmap, SKRectI area)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                if (LensTint(bitmap.GetPixel(x, y)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool LensTint(SKColor c) => (c.Red > 20) && (c.Blue > 20);

    // A pixel inside the cell that differs between the renders and is lit in the block colour: R == G, B == 0, brightness > 0.
    private static bool AnyAdded(SKBitmap drawn, SKBitmap plain, SKRectI cell)
    {
        for (int y = cell.Top; y < cell.Bottom; y++)
        {
            for (int x = cell.Left; x < cell.Right; x++)
            {
                SKColor c = drawn.GetPixel(x, y);
                if ((c != plain.GetPixel(x, y)) && (Brightness(c) > 0) && (c.Red == c.Green) && (c.Blue == 0))
                {
                    return true;
                }
            }
        }
        return false;
    }

    // A pixel that differs between the renders outside slack, but within band pixels of it.
    private static bool AnyChangedOutside(SKBitmap drawn, SKBitmap plain, SKRectI slack, int band)
    {
        var region = new SKRectI(slack.Left - band, slack.Top - band, slack.Right + band, slack.Bottom + band);
        for (int y = region.Top; y < region.Bottom; y++)
        {
            for (int x = region.Left; x < region.Right; x++)
            {
                if ((!slack.Contains(x, y)) && (drawn.GetPixel(x, y) != plain.GetPixel(x, y)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    [Fact]
    public void CrrReadout_DrawsItsDistanceInTheGroupColourAtFdb_BesideTheSymbol()
    {
        using var pin = MapBlinkPin.Phase(true);
        ScopeFrame frame = CrrFrame(hovered: false);
        SKRect rect = Assert.IsType<ScopeCrrReadoutView>(Assert.Single(frame.Tracks).CrrReadout).Rect;

        using SKBitmap bitmap = Render(frame, ScopeBrightness.Default);

        SKColor coral = ScopeBrightness.Apply(ScopeCrrReadout.Coral, ScopeBrightness.Default.Fdb);
        Assert.True(AnyPixel(bitmap, SKRectI.Ceiling(rect, true), coral), "no group-coloured pixel in the range data block");
    }

    [Fact]
    public void CrrReadout_FdbZero_DrawsNothing()
    {
        using var pin = MapBlinkPin.Phase(true);
        ScopeFrame frame = CrrFrame(hovered: false);
        var area = SKRectI.Ceiling(Assert.IsType<ScopeCrrReadoutView>(Assert.Single(frame.Tracks).CrrReadout).Rect, true);

        using SKBitmap bitmap = Render(frame, ScopeBrightness.Default with { Fdb = 0 });

        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                Assert.False((c.Red > c.Green) && (c.Blue > c.Green), $"a coral-hued pixel at ({x},{y}): {c}");
            }
        }
    }

    [Fact]
    public void CrrReadout_ADwelledTrack_DrawsAtFdbLiftedByDwell()
    {
        using var pin = MapBlinkPin.Phase(true);
        ScopeFrame frame = CrrFrame(hovered: true);
        ScopeTrack track = Assert.Single(frame.Tracks);
        Assert.True(track.IsDwelled);
        SKRect rect = Assert.IsType<ScopeCrrReadoutView>(track.CrrReadout).Rect;
        ScopeBrightness brightness = ScopeBrightness.Default with { Fdb = 50 };

        using SKBitmap bitmap = Render(frame, brightness);

        int lifted = ScopeBrightness.Lift(brightness.Fdb, brightness.Dwell);
        Assert.NotEqual(brightness.Fdb, lifted);
        SKColor coral = ScopeBrightness.Apply(ScopeCrrReadout.Coral, lifted);
        Assert.True(AnyPixel(bitmap, SKRectI.Ceiling(rect, true), coral), "no pixel of the dwell-lifted group colour in the range data block");
    }

    /// <summary>One ERAM track in CRR group A (coral, 12 nm south), hovered or not.</summary>
    private static ScopeFrame CrrFrame(bool hovered)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.EramCrrGroup = "A";
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
            [ac],
            null,
            Viewport(),
            ScopeTemplates.EramId,
            ScopeTextMetrics.FromStyle(new TextStyle(font, paint)),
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
            HoveredCallsign: hovered ? ac.Callsign : null,
            CrrGroups: [new EramCrrGroupHubDto("A", "Coral", 36.8, -122.0)],
            SymbolTemplateId: ScopeTemplates.EramId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }

    private static SKBitmap Render(ScopeFrame frame, ScopeBrightness brightness)
    {
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            frame,
            [],
            new Dictionary<string, string>(),
            brightness,
            FontSize,
            NoTints,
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

    private static ScopeFrame Frame(AircraftModel ac, bool selected, ScopeDisplayOptions display) =>
        Frame(ac, selected, display, new HashSet<string>());

    private static ScopeFrame Frame(AircraftModel ac, bool selected, ScopeDisplayOptions display, IReadOnlySet<string> highlighted)
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        using var paint = new SKPaint();
        var metrics = ScopeTextMetrics.FromStyle(new TextStyle(font, paint));
        var input = new ScopeFrameInput(
            [ac],
            selected ? ac : null,
            Viewport(),
            ScopeTemplates.StarsId,
            metrics,
            ScopeTestAircraft.AllAlerts,
            display,
            new Dictionary<string, SKPoint>(),
            highlighted,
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

    private static SKBitmap Render(ScopeFrame frame, ScopePalette palette)
    {
        var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ScopeRenderer();
        var snapshot = new ScopeRenderSnapshot(
            frame,
            [],
            new Dictionary<string, string>(),
            ScopeBrightness.Default,
            FontSize,
            palette,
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

    /// <summary>The pixels around the midpoint of the track's leader, from its symbol to its block's nearest edge.</summary>
    private static SKRectI LeaderMidpoint(ScopeTrack track)
    {
        SKRect b = track.Block.Bounds;
        float endX = Math.Clamp(track.Symbol.X, b.Left, b.Right);
        float endY = Math.Clamp(track.Symbol.Y, b.Top, b.Bottom);
        int x = (int)MathF.Round((track.Symbol.X + endX) / 2f);
        int y = (int)MathF.Round((track.Symbol.Y + endY) / 2f);
        return new SKRectI(x - 1, y - 1, x + 2, y + 2);
    }

    /// <summary>The pixels around the symbol circle's leftmost point, away from the leader.</summary>
    private static SKRectI SymbolLeftEdge(ScopeTrack track)
    {
        int x = (int)MathF.Round(track.Symbol.X - 5f);
        int y = (int)MathF.Round(track.Symbol.Y);
        return new SKRectI(x - 2, y - 1, x + 2, y + 2);
    }

    /// <summary>Renders an IFR track at KOAK at <paramref name="altitude"/>, with the tint on, in a viewport centred on it.</summary>
    private static (FieldRect Altitude, SKBitmap Bitmap) RenderAtKoak(double altitude)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Position = Koak;
        ac.Altitude = altitude;
        ac.FlightRules = "IFR";
        MapViewport viewport = Viewport(Koak.Lat, Koak.Lon);
        ScopeFrame frame = Frame(ac, viewport);
        return (FieldOf(frame, ScopeFieldSlot.Altitude), Render(frame, viewport, null));
    }

    private static ScopeFrame WithoutStyle(ScopeFrame frame)
    {
        ScopeTrack track = Assert.Single(frame.Tracks);
        ScopeBlockLayout block = track.Block with { Fields = [.. track.Block.Fields.Select(f => f with { Style = ScopeFieldStyle.None })] };
        return frame with { Tracks = [track with { Block = block }] };
    }

    /// <summary>
    /// The columns of <paramref name="field"/> where no pixel within a row of the strikeout position is brighter in
    /// <paramref name="struck"/> than in <paramref name="unstruck"/>. A pixel the text already fills with the block colour
    /// (a glyph stem) cannot get brighter under a strike of that colour, so it counts as struck.
    /// </summary>
    private static List<int> ColumnsNotBrightened(SKBitmap struck, SKBitmap unstruck, FieldRect field)
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(FontSize);
        float offset = font.Metrics.StrikeoutPosition.GetValueOrDefault();
        if (offset == 0)
        {
            offset = -FontSize / 3f;
        }
        int strikeRow = (int)MathF.Floor(field.Rect.Bottom + offset);
        SKRectI area = PixelsOf(field);
        var missing = new List<int>();
        for (int x = area.Left; x < area.Right; x++)
        {
            bool brighter = false;
            for (int y = strikeRow - 1; (y <= strikeRow + 1) && !brighter; y++)
            {
                SKColor before = unstruck.GetPixel(x, y);
                brighter = (before == BlockColor) || (Brightness(struck.GetPixel(x, y)) > Brightness(before));
            }
            if (!brighter)
            {
                missing.Add(x);
            }
        }
        return missing;
    }

    private static int Brightness(SKColor c) => c.Red + c.Green + c.Blue;

    private static bool AnyPixel(SKBitmap bitmap, SKRectI area, SKColor color)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                if (bitmap.GetPixel(x, y) == color)
                {
                    return true;
                }
            }
        }
        return false;
    }
}
