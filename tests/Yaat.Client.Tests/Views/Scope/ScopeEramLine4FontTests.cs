using System.Text.Json;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// CRC's ERAM FONT LINE 4 (<see cref="EramFontSizes.Line4"/>, -2 to 0, 0 by default): an FDB's line 4 is measured and drawn at
/// max(0, FDB + LINE 4) on the FDB row pitch, top-aligned in its row, the block's bounds ending at line 4's own height; every other
/// row, the LDB and the default leader offset keep the FDB size; the value rides the pref set.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public sealed class ScopeEramLine4FontTests : IDisposable
{
    private const int Width = 1000;
    private const int Height = 800;

    // The preferences files PrivatePreferences made for this test, deleted when it ends.
    private readonly List<string> _privateFiles = [];

    private static readonly ScopeViewer EramViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    // Realistic ERAM text on the default base 1: FDB size 1 draws ladder index 1, LINE 4 -1 ladder index 0.
    private static readonly ScopeTextMetrics Fdb = ScopeTextFonts.EramMetrics(1);
    private static readonly ScopeTextMetrics Line4 = ScopeTextFonts.EramMetrics(0);

    private static float PitchAt(int ladderIndex) => ScopeTextFonts.GlyphPitch(ScopeTextFonts.EramStrikePx[ladderIndex]);

    public void Dispose()
    {
        foreach (string path in _privateFiles)
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Line4_IsZeroByDefault_AndTheDefaultsStayOneEach()
    {
        Assert.Equal(0, EramFontSizes.Default.Line4);
        Assert.Equal(new EramFontSizes(1, 1, 1), EramFontSizes.Default);
        Assert.NotEqual(EramFontSizes.Default, EramFontSizes.Default with { Line4 = -1 });
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(1, -1, 0)]
    [InlineData(1, -2, 0)]
    [InlineData(3, -2, 1)]
    [InlineData(5, -1, 4)]
    public void Line4Size_IsTheFdbSizePlusLine4_HeldAtZero(int fdb, int line4, int expected) =>
        Assert.Equal(expected, new EramFontSizes(fdb, 1, 1) { Line4 = line4 }.Line4Size);

    [Theory]
    [InlineData(0, "=")]
    [InlineData(-1, "-1")]
    [InlineData(-2, "-2")]
    public void Line4Label_ShowsCrcsModifier(int line4, string label) => Assert.Equal(label, EramFontSizes.Line4Label(line4));

    [Fact]
    public void Line4_RoundTripsInThePrefSet()
    {
        var sizes = new EramFontSizes(2, 1, 1) { Line4 = -2 };

        string json = JsonSerializer.Serialize(sizes, ScopePrefSet.JsonOptions);

        JsonElement saved = JsonDocument.Parse(json).RootElement;
        Assert.Equal(-2, saved.GetProperty("line4").GetInt32());
        Assert.Equal(sizes, JsonSerializer.Deserialize<EramFontSizes>(json, ScopePrefSet.JsonOptions));
        Assert.Equal(sizes, sizes.ToSaved());
        Assert.NotNull((EramFontSizes.Default with { Line4 = -1 }).ToSaved());
    }

    [Fact]
    public void ASetSavedWithoutLine4_ReadsZero()
    {
        EramFontSizes? saved = JsonSerializer.Deserialize<EramFontSizes>("""{ "fdb": 2, "ldb": 3, "rdb": 1 }""", ScopePrefSet.JsonOptions);

        Assert.Equal(new EramFontSizes(2, 3, 1), saved);
        Assert.Equal(0, saved!.Line4);
    }

    [Fact]
    public void ASavedLine4InRange_Applies()
    {
        var log = new CapturingLogger();
        var saved = new EramFontSizes(1, 1, 1) { Line4 = -2 };

        Assert.Equal(saved, EramFontSizes.FromSaved(saved, EramFontSizes.Default, "SR-DAY", log));
        Assert.Empty(log.Entries);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-3)]
    public void ASavedLine4OutOfRange_KeepsTheCurrentSizes_WithAWarningNamingIt(int line4)
    {
        var log = new CapturingLogger();
        var current = new EramFontSizes(2, 2, 2) { Line4 = -1 };

        var applied = EramFontSizes.FromSaved(new EramFontSizes(1, 1, 1) { Line4 = line4 }, current, "SR-DAY", log);

        Assert.Equal(current, applied);
        string warning = Assert.Single(log.Messages(LogLevel.Warning));
        Assert.Contains("SR-DAY", warning, StringComparison.Ordinal);
        Assert.Contains("LINE4", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ASmallerLine4_KeepsItsTop_AndLines1To3()
    {
        TrackPresentation presentation = Present(WithLine4("H270", "S250", null));

        ScopeBlockLayout same = DatablockTemplate.Layout(presentation, Fdb);
        ScopeBlockLayout smaller = DatablockTemplate.Layout(presentation, Fdb with { Line4 = Line4 });

        List<FieldRect> before = [.. same.Fields.Where(f => f.Slot.IsLine4())];
        List<FieldRect> after = [.. smaller.Fields.Where(f => f.Slot.IsLine4())];
        Assert.Equal([ScopeFieldSlot.Line4Heading, ScopeFieldSlot.Line4Speed], after.Select(f => f.Slot));
        for (int i = 0; i < after.Count; i++)
        {
            Assert.Equal(before[i].Rect.Top, after[i].Rect.Top, 3);
            Assert.Equal(Line4.Size, after[i].Rect.Height, 3);
            Assert.True(after[i].Rect.Height < before[i].Rect.Height, "line 4 draws shorter");
        }

        Assert.Equal(0f, after[0].Rect.Left);
        Assert.Equal("H270".Length * PitchAt(0), after[0].Rect.Width, 3);
        Assert.Equal("H270 ".Length * PitchAt(0), after[1].Rect.Left, 3);
        Assert.Equal("S250".Length * PitchAt(0), after[1].Rect.Width, 3);
        Assert.Equal(
            same.Fields.Where(f => !f.Slot.IsLine4()).Select(f => (f.Slot, f.Rect)),
            smaller.Fields.Where(f => !f.Slot.IsLine4()).Select(f => (f.Slot, f.Rect))
        );
    }

    [Fact]
    public void Layout_ASmallerLine4_EndsTheBoundsAtItsOwnHeight()
    {
        TrackPresentation presentation = Present(WithLine4("H270", "S250", null));
        float pad = ScopeTemplates.Eram.Padding;

        ScopeBlockLayout same = DatablockTemplate.Layout(presentation, Fdb);
        ScopeBlockLayout smaller = DatablockTemplate.Layout(presentation, Fdb with { Line4 = Line4 });

        FieldRect heading = Assert.Single(smaller.Fields, f => f.Slot == ScopeFieldSlot.Line4Heading);
        Assert.Equal(heading.Rect.Top, smaller.Fields.Max(f => f.Rect.Top), 3);
        Assert.Equal(heading.Rect.Top + Fdb.Size + pad, same.Bounds.Bottom, 3);
        Assert.Equal(heading.Rect.Top + Line4.Size + pad, smaller.Bounds.Bottom, 3);
        Assert.Equal(same.Bounds.Top, smaller.Bounds.Top, 3);
        Assert.Equal(same.Bounds.Left, smaller.Bounds.Left, 3);
        Assert.Equal(same.TextBounds.Top, smaller.TextBounds.Top, 3);
    }

    [Fact]
    public void Layout_TheBlockIsAsWideAsTheWiderOfLines1To3AndLine4()
    {
        const string text = "LONG FREE TEXT LINE";
        TrackPresentation presentation = Present(WithLine4(null, null, text));
        float pad = ScopeTemplates.Eram.Padding;

        ScopeBlockLayout same = DatablockTemplate.Layout(presentation, Fdb);
        ScopeBlockLayout smaller = DatablockTemplate.Layout(presentation, Fdb with { Line4 = Line4 });

        FieldRect wide = Assert.Single(same.Fields, f => f.Slot == ScopeFieldSlot.Line4FreeText);
        FieldRect narrow = Assert.Single(smaller.Fields, f => f.Slot == ScopeFieldSlot.Line4FreeText);
        float others = smaller.Fields.Where(f => !f.Slot.IsLine4()).Max(f => f.Rect.Right);
        Assert.Equal(text.Length * PitchAt(0), narrow.Rect.Width, 3);
        Assert.Equal(wide.Rect.Right + pad, same.TextBounds.Right, 3);
        Assert.Equal(MathF.Max(others, narrow.Rect.Right) + pad, smaller.TextBounds.Right, 3);
        Assert.True(smaller.TextBounds.Right < same.TextBounds.Right, "the block narrows with line 4");
    }

    [Fact]
    public void Frame_ALimitedBlock_IsUnaffectedByLine4()
    {
        ScopeTrack without = Assert.Single(ScopeFrame.Build(Input(Fdb, OtherSectorsTrack())).Tracks);
        ScopeTrack with = Assert.Single(ScopeFrame.Build(Input(Fdb with { Line4 = Line4 }, OtherSectorsTrack())).Tracks);

        Assert.Equal(ScopeBlockLevel.Partial, with.Level);
        Assert.Equal(without.Block.Bounds, with.Block.Bounds);
        Assert.Equal(without.Block.Fields.Select(f => (f.Slot, f.Rect)), with.Block.Fields.Select(f => (f.Slot, f.Rect)));
        Assert.Equal(without.BlockOffset, with.BlockOffset);
    }

    [Fact]
    public void Frame_AFullBlocksDefaultLeaderOffset_AndRowPitch_AreUnaffectedByLine4()
    {
        ScopeTrack without = Assert.Single(ScopeFrame.Build(Input(Fdb, ViewersTrack())).Tracks);
        ScopeTrack with = Assert.Single(ScopeFrame.Build(Input(Fdb with { Line4 = Line4 }, ViewersTrack())).Tracks);

        Assert.Equal(ScopeBlockLevel.Full, with.Level);
        Assert.Equal(without.BlockOffset.X, with.BlockOffset.X, 3);
        Assert.Equal(without.BlockOffset.Y, with.BlockOffset.Y, 3);
        Assert.Equal(Fdb.LineHeight, with.EramRowPitch, 3);
        Assert.True(with.Block.Bounds.Bottom < without.Block.Bounds.Bottom, "the block ends at the smaller line 4");
    }

    [Fact]
    public void Frame_FieldAt_HitsTheSmallerHeadingAndSpeedTokens()
    {
        var frame = ScopeFrame.Build(Input(Fdb with { Line4 = Line4 }, ViewersTrack()));
        ScopeTrack track = Assert.Single(frame.Tracks);
        FieldRect heading = Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.Line4Heading);
        FieldRect speed = Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.Line4Speed);
        Assert.Equal(Line4.Size, heading.Rect.Height, 3);

        Assert.Equal(ScopeFieldSlot.Line4Heading, frame.FieldAt(heading.Rect.MidX, heading.Rect.MidY)?.Field.Slot);
        Assert.Equal(ScopeFieldSlot.Line4Speed, frame.FieldAt(speed.Rect.MidX, speed.Rect.MidY)?.Field.Slot);
        Assert.Equal(ScopeFieldSlot.Line4Heading, frame.FieldAt(heading.Rect.Right - 0.5f, heading.Rect.Bottom - 0.5f)?.Field.Slot);
        Assert.NotEqual(ScopeFieldSlot.Line4Heading, frame.FieldAt(heading.Rect.MidX, heading.Rect.Bottom + 0.5f)?.Field.Slot);
    }

    [AvaloniaFact]
    public void Canvas_RealisticText_DrawsLine4AtTheEffectiveLadderIndex()
    {
        UserPreferences prefs = PrivatePreferences();
        prefs.SetScopeText(ScopeTextStyle.Compact, 2, ScopeTextStyle.Realistic, 1);
        ScopeCanvas canvas = CanvasWith(prefs, ViewersTrack());
        try
        {
            canvas.EramFontSizes = EramFontSizes.Default with { Line4 = -1 };

            EramKindFonts fonts = Assert.IsType<EramKindFonts>(canvas.RenderSnapshotForTesting().EramFonts);
            int strike = ScopeTextFonts.EramStrikePx[EramFontSizes.RealisticSize(1, 0)];
            Assert.Equal(new EramKindFont(strike, 0f), fonts.Line4);
            Assert.NotEqual(fonts.Fdb, fonts.Line4);
            ScopeTrack track = Assert.Single(canvas.CurrentFrame.Tracks);
            FieldRect heading = Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.Line4Heading);
            Assert.Equal(heading.Text.Length * ScopeTextFonts.GlyphPitch(strike), heading.Rect.Width, 3);
            Assert.Equal(16f, track.EramRowPitch, 3);
        }
        finally
        {
            canvas.Dispose();
        }
    }

    [AvaloniaFact]
    public void Canvas_CompactText_DrawsLine4TwoPointsASizeSmaller()
    {
        ScopeCanvas canvas = CanvasWith(PrivatePreferences(), ViewersTrack());
        try
        {
            EramKindFonts atDefault = Assert.IsType<EramKindFonts>(canvas.RenderSnapshotForTesting().EramFonts);
            Assert.Equal(atDefault.Fdb, atDefault.Line4);

            canvas.EramFontSizes = EramFontSizes.Default with { Line4 = -1 };

            EramKindFonts fonts = Assert.IsType<EramKindFonts>(canvas.RenderSnapshotForTesting().EramFonts);
            Assert.Null(fonts.Fdb.StrikePx);
            EramKindFont line4 = Assert.IsType<EramKindFont>(fonts.Line4);
            Assert.Null(line4.StrikePx);
            Assert.Equal(EramFontSizes.CompactPoints(fonts.Fdb.Points, 0), line4.Points);
            Assert.True(line4.Points < fonts.Fdb.Points, "line 4 draws smaller");
        }
        finally
        {
            canvas.Dispose();
        }
    }

    [AvaloniaFact]
    public void Canvas_FdbLineMiddleY_OfLine4_IsTheMiddleOfTheSmallerLine4()
    {
        UserPreferences prefs = PrivatePreferences();
        prefs.SetScopeText(ScopeTextStyle.Compact, 2, ScopeTextStyle.Realistic, 1);
        ScopeCanvas canvas = CanvasWith(prefs, ViewersTrack());
        try
        {
            canvas.EramFontSizes = EramFontSizes.Default with { Line4 = -2 };

            ScopeTrack track = Assert.Single(canvas.CurrentFrame.Tracks);
            FieldRect heading = Assert.Single(track.Block.Fields, f => f.Slot == ScopeFieldSlot.Line4Heading);
            double middle = Assert.IsType<double>(canvas.FdbLineMiddleY(track.Aircraft.Callsign, 4));
            Assert.Equal(heading.Rect.MidY, middle, 3);
            Assert.Equal(heading.Rect.Top + (ScopeTextFonts.EramMetrics(0).Size / 2), middle, 3);
        }
        finally
        {
            canvas.Dispose();
        }
    }

    [AvaloniaFact]
    public void Canvas_FdbLineMiddleY_OfABlankLine4_IsTheUsualFourthRowMiddle()
    {
        UserPreferences prefs = PrivatePreferences();
        prefs.SetScopeText(ScopeTextStyle.Compact, 2, ScopeTextStyle.Realistic, 1);
        AircraftModel ac = ViewersTrack();
        ac.EramAssignedHeading = null;
        ac.EramAssignedSpeed = null;
        ac.AircraftType = "";
        ac.FiledAircraftType = "";
        ac.Destination = "";
        ScopeCanvas canvas = CanvasWith(prefs, ac);
        try
        {
            canvas.EramFontSizes = EramFontSizes.Default with { Line4 = -1 };

            ScopeTrack track = Assert.Single(canvas.CurrentFrame.Tracks);
            Assert.DoesNotContain(track.Block.Fields, f => f.Slot.IsLine4());
            double middle = Assert.IsType<double>(canvas.FdbLineMiddleY(track.Aircraft.Callsign, 4));
            // The text's top plus three 16 px rows plus half a row: TextBounds.Top + padding + 56.
            Assert.Equal(track.Block.TextBounds.Top + ScopeTemplates.Eram.Padding + 56.0, middle, 3);
        }
        finally
        {
            canvas.Dispose();
        }
    }

    private static TrackPresentation Present(AircraftModel ac) => TrackPresenter.Present(ScopeTestAircraft.Input(ac, ScopeTemplates.EramId));

    private static AircraftModel WithLine4(string? heading, string? speed, string? freeText)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.EramAssignedHeading = heading;
        ac.EramAssignedSpeed = speed;
        ac.EramFreeText = freeText;
        return ac;
    }

    /// <summary>A track the ERAM viewer (sector 44) owns, with an assigned heading and speed on line 4.</summary>
    private static AircraftModel ViewersTrack()
    {
        AircraftModel ac = WithLine4("H270", "S250", null);
        ac.Owner = "OAK_44_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C44";
        return ac;
    }

    /// <summary>A track another ERAM sector of the viewer's facility owns, drawn as a limited block.</summary>
    private static AircraftModel OtherSectorsTrack()
    {
        AircraftModel ac = WithLine4("H270", "S250", null);
        ac.Callsign = "DAL12";
        ac.Owner = "OAK_12_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C12";
        return ac;
    }

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = Width,
            PixelHeight = Height,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static ScopeFrameInput Input(ScopeTextMetrics eram, params AircraftModel[] aircraft) =>
        new(
            aircraft,
            null,
            Viewport(),
            ScopeTemplates.EramId,
            ScopeTextFonts.StarsMetrics(3),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = EramViewer,
            },
            new Dictionary<string, SKPoint>(),
            new HashSet<string>(),
            MvaFacilityId: null,
            ScopeProfile.OthersPartial,
            VectorMinutes: 0,
            VectorOwnership: ScopeVectorOwnership.Own,
            HistoryCount: 0,
            LocalRings: new Dictionary<string, ScopeTrackRings>(),
            IntentPaths: new ScopeIntentPathCache(),
            SymbolTemplateId: ScopeTemplates.EramId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: [],
            EramMetrics: eram,
            EramLdbMetrics: Fdb,
            EramRdbMetrics: Fdb
        );

    /// <summary>
    /// Preferences on a file of their own under the assembly's redirected app-data root, as ScopeRealisticTextTests makes them:
    /// safe only because this assembly runs its test collections serially. <see cref="Dispose"/> deletes the file.
    /// </summary>
    private UserPreferences PrivatePreferences()
    {
        string shared = UserPreferences.FilePath;
        string path = Path.Combine(YaatPaths.AppDataRoot, $"eram-line4-{Guid.NewGuid():N}.json");
        _privateFiles.Add(path);
        UserPreferences.UseFile(path);
        try
        {
            return new UserPreferences();
        }
        finally
        {
            UserPreferences.UseFile(shared);
        }
    }

    private static ScopeCanvas CanvasWith(UserPreferences prefs, params AircraftModel[] aircraft)
    {
        var canvas = new ScopeCanvas
        {
            Aircraft = aircraft,
            TemplateId = ScopeTemplates.EramId,
            Preferences = prefs,
        };
        canvas.Viewport.PixelWidth = Width;
        canvas.Viewport.PixelHeight = Height;
        canvas.Viewport.CenterLat = 37.0;
        canvas.Viewport.CenterLon = -122.0;
        return canvas;
    }
}
