using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The scope frame lays each block out once and both drawing and hit-testing read that one layout: every field the
/// frame carries hit-tests back to itself. A flashing field keeps its reserved rect; the STARS template hit-tests it in
/// both blink phases, the EuroScope template only in the on phase, as today's EuroScope tag does.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeCanvasHitTestTests
{
    public static TheoryData<string, float> TemplatesBySize
    {
        get
        {
            var data = new TheoryData<string, float>();
            foreach (string templateId in new[] { ScopeTemplates.StarsId, ScopeTemplates.EramId, ScopeTemplates.EuroScopeId, ScopeTemplates.MixedId })
            {
                foreach (float size in new[] { 9f, 12f, 14f, 18f })
                {
                    data.Add(templateId, size);
                }
            }
            return data;
        }
    }

    private static MapViewport Viewport()
    {
        var vp = new MapViewport
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };
        return vp;
    }

    /// <summary>A track carrying every flashing field, owned with scratchpads, runway and assignments.</summary>
    private static AircraftModel Busy()
    {
        AircraftModel ac = ScopeTestAircraft.CreateEverythingFlashing();
        ac.AssignedTo = "AB";
        ac.Scratchpad1 = "ABC";
        ac.Scratchpad2 = "XY";
        ac.AssignedRunway = "28R";
        ac.Destination = "KSFO";
        ac.AssignedAltitude = 11000;
        ac.AssignedSpeed = 250;
        ac.TransponderMode = "Standby";
        return ac;
    }

    /// <summary>A track with a flashing handoff and nothing else flashing.</summary>
    private static AircraftModel HandingOff()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.OwnerSectorCode = "2S";
        ac.HandoffPeerSectorCode = "3E";
        return ac;
    }

    private static ScopeFrame Build(string templateId, float size, params AircraftModel[] aircraft) => Build(templateId, size, null, aircraft);

    private static ScopeFrame Build(string templateId, float size, string? hoveredCallsign, params AircraftModel[] aircraft)
    {
        using var font = new SKFont { Size = size };
        using var paint = new SKPaint();
        var metrics = ScopeTextMetrics.FromStyle(new TextStyle(font, paint));
        var input = new ScopeFrameInput(
            aircraft,
            null,
            Viewport(),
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
            HoveredCallsign: hoveredCallsign,
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return ScopeFrame.Build(input);
    }

    private static FieldRect FieldOf(ScopeFrame frame, ScopeFieldSlot slot) =>
        Assert.Single(Assert.Single(frame.Tracks).Block.Fields, f => f.Slot == slot);

    private static (float X, float Y) Centre(FieldRect field) => (field.Rect.MidX, field.Rect.MidY);

    [Theory]
    [MemberData(nameof(TemplatesBySize))]
    public void HitTest_EveryDrawnField_ReturnsItsDrawnRect(string templateId, float fontSize)
    {
        AircraftModel busy = Busy();
        AircraftModel other = ScopeTestAircraft.CreateModel();
        other.Callsign = "DAL55";
        other.Position = new LatLon(37.05, -121.95);
        foreach (AircraftModel ac in new[] { busy, other })
        {
            ac.EramPlanAltitudeFeet = 24000;
            ac.CruiseAltitude = 35000;
        }

        ScopeFrame frame;
        using (MapBlinkPin.Phase(true))
        {
            frame = Build(templateId, fontSize, other.Callsign, busy, other);
        }

        Assert.Equal(2, frame.Tracks.Count);
        // The mark draws on ERAM blocks (Mixed draws the unowned DAL55 as ERAM); the dwell line on the hovered STARS or ERAM block.
        if (templateId is ScopeTemplates.EramId or ScopeTemplates.MixedId)
        {
            Assert.Contains(frame.Tracks, t => t.Block.Fields.Any(f => f.Slot == ScopeFieldSlot.AltitudeMismatch));
        }
        if (templateId != ScopeTemplates.EuroScopeId)
        {
            Assert.Contains(frame.Tracks, t => t.Block.Fields.Any(f => f.Slot == ScopeFieldSlot.OtherAltitude));
        }
        foreach (ScopeTrack track in frame.Tracks)
        {
            Assert.NotEmpty(track.Block.Fields);
            foreach (FieldRect field in track.Block.Fields)
            {
                (float x, float y) = Centre(field);
                ScopeFieldHit? hit = frame.FieldAt(x, y);
                Assert.NotNull(hit);
                Assert.Same(track.Aircraft, hit!.Aircraft);
                Assert.Equal(field, hit.Field);
                Assert.Same(track.Aircraft, frame.BlockAt(x, y));
            }
        }
    }

    [Fact]
    public void HitTest_Stars_ReservedFlashingField_HitsInBothPhases()
    {
        AircraftModel ac = HandingOff();
        ScopeFrame on;
        ScopeFrame off;
        using (MapBlinkPin.Phase(true))
        {
            on = Build(ScopeTemplates.StarsId, 12f, ac);
        }
        using (MapBlinkPin.Phase(false))
        {
            off = Build(ScopeTemplates.StarsId, 12f, ac);
        }

        FieldRect onField = FieldOf(on, ScopeFieldSlot.StatusLine3);
        FieldRect offField = FieldOf(off, ScopeFieldSlot.StatusLine3);
        Assert.NotEqual(onField.Text, offField.Text);
        Assert.Equal(onField.Rect, offField.Rect);

        (float x, float y) = Centre(offField);
        Assert.Equal(ScopeFieldSlot.StatusLine3, on.FieldAt(x, y)?.Field.Slot);
        Assert.Equal(offField, off.FieldAt(x, y)?.Field);
    }

    [Fact]
    public void HitTest_EuroScope_FlashingField_HitsOnlyOnPhase()
    {
        AircraftModel ac = HandingOff();
        ScopeFrame on;
        ScopeFrame off;
        using (MapBlinkPin.Phase(true))
        {
            on = Build(ScopeTemplates.EuroScopeId, 12f, ac);
        }
        using (MapBlinkPin.Phase(false))
        {
            off = Build(ScopeTemplates.EuroScopeId, 12f, ac);
        }

        FieldRect onField = FieldOf(on, ScopeFieldSlot.Handoff);
        FieldRect offField = FieldOf(off, ScopeFieldSlot.Handoff);
        Assert.NotEqual("", onField.Text);
        Assert.Equal("", offField.Text);
        Assert.Equal(onField.Rect, offField.Rect);

        (float x, float y) = Centre(onField);
        Assert.Equal(onField, on.FieldAt(x, y)?.Field);
        Assert.Null(off.FieldAt(x, y));
    }

    /// <summary>The next fix sits between the destination and the ident on line 2, and reads COPX while there is none.</summary>
    [Theory]
    [InlineData("LOZIT", "LOZIT", "LOZIT")]
    [InlineData("", "LOZIT", "LOZIT")]
    [InlineData("", "", "COPX")]
    public void HitTest_EuroScope_NextFixField_HitsBetweenTheDestinationAndTheIdent(string navigatingTo, string routeFix, string expected)
    {
        AircraftModel ac = Busy();
        ac.NavigatingTo = navigatingTo;
        ac.NavigationRoute = (routeFix.Length > 0) ? [routeFix] : [];
        ScopeFrame frame;
        using (MapBlinkPin.Phase(true))
        {
            frame = Build(ScopeTemplates.EuroScopeId, 12f, ac);
        }

        FieldRect next = FieldOf(frame, ScopeFieldSlot.NextFix);
        (float x, float y) = Centre(next);
        Assert.Equal(expected, next.Text);
        Assert.Equal(next, frame.FieldAt(x, y)?.Field);
        FieldRect destination = FieldOf(frame, ScopeFieldSlot.Destination);
        FieldRect ident = FieldOf(frame, ScopeFieldSlot.Ident);
        Assert.Equal(destination.Rect.Top, next.Rect.Top);
        Assert.Equal(ident.Rect.Top, next.Rect.Top);
        Assert.True((destination.Rect.Right <= next.Rect.Left) && (next.Rect.Right <= ident.Rect.Left));
    }

    [Theory]
    [InlineData("stars")]
    [InlineData("eram")]
    [InlineData("euroscope")]
    public void Snapshot_TemplateIsTheInputsTemplate(string templateId)
    {
        ScopeFrame frame = Build(templateId, 12f, ScopeTestAircraft.CreateModel());

        Assert.Equal(templateId, frame.TemplateId);
    }

    /// <summary>An ERAM block with the arrow drawn in line 2 hit-tests every field, the altitude among them, to its drawn rect.</summary>
    [Fact]
    public void HitTest_Eram_ClimbingAltitudeField_ReturnsItsDrawnRect()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.EramPlanAltitudeFeet = 30000;
        ScopeFrame frame = Build(ScopeTemplates.EramId, 12f, ac);

        FieldRect altitude = FieldOf(frame, ScopeFieldSlot.EramAltitude);
        Assert.Equal("300" + TrackPresenter.EramArrowCell + "230", altitude.Text);
        Assert.Equal(ScopeFieldStyle.ArrowUp, altitude.Style);
        (float x, float y) = Centre(altitude);
        Assert.Equal(altitude, frame.FieldAt(x, y)?.Field);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HitTest_Eram_HsfIndicatorAndBlinkingStatus_HitInBothPhases(bool flashOn)
    {
        AircraftModel ac = HandingOff();
        ac.EramAssignedHeading = "270";
        ScopeFrame frame;
        using (MapBlinkPin.Phase(flashOn))
        {
            frame = Build(ScopeTemplates.EramId, 12f, ac);
        }

        FieldRect indicator = FieldOf(frame, ScopeFieldSlot.HsfIndicator);
        FieldRect status = FieldOf(frame, ScopeFieldSlot.StatusLine3);
        (float ix, float iy) = Centre(indicator);
        (float sx, float sy) = Centre(status);

        Assert.Equal(ScopeFieldSlot.HsfIndicator, frame.FieldAt(ix, iy)?.Field.Slot);
        Assert.Equal(ScopeFieldSlot.StatusLine3, frame.FieldAt(sx, sy)?.Field.Slot);
    }

    /// <summary>Two blocks drawn over each other: a point on both altitude fields hits the top block's field.</summary>
    [Fact]
    public void HitTest_TopBlocksField_WinsOverALowerBlocksField()
    {
        AircraftModel lower = ScopeTestAircraft.CreateModel();
        AircraftModel upper = ScopeTestAircraft.CreateModel();
        upper.Callsign = "DAL55";
        ScopeFrame frame = Build(ScopeTemplates.StarsId, 12f, lower, upper);

        Assert.Same(upper, frame.Tracks[^1].Aircraft);
        FieldRect upperAltitude = Assert.Single(frame.Tracks[^1].Block.Fields, f => f.Slot == ScopeFieldSlot.Altitude);
        FieldRect lowerAltitude = Assert.Single(frame.Tracks[0].Block.Fields, f => f.Slot == ScopeFieldSlot.Altitude);
        Assert.Equal(lowerAltitude.Rect, upperAltitude.Rect);

        (float x, float y) = Centre(upperAltitude);
        ScopeFieldHit? hit = frame.FieldAt(x, y);
        Assert.Same(upper, hit?.Aircraft);
        Assert.Equal(ScopeFieldAction.OpenAltitudeMenu, hit!.Field.Action);
    }

    /// <summary>A field with no text gets no rect, so an absent note or ident is no click target.</summary>
    [Fact]
    public void HitTest_EmptyField_IsNotATarget()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ScopeFrame frame = Build(ScopeTemplates.StarsId, 12f, ac);

        IReadOnlyList<FieldRect> fields = Assert.Single(frame.Tracks).Block.Fields;
        Assert.DoesNotContain(fields, f => f.Slot is ScopeFieldSlot.InstructorNote or ScopeFieldSlot.Ident);
        Assert.All(fields, f => Assert.NotEqual("", f.Text));
    }

    // YAAT-4061: the ERAM line-0 point-out mark sits inside the block's bounds, so a click on it hits the aircraft's block.
    [Fact]
    public void HitTest_Eram_Line0PointoutMark_HitsTheBlock()
    {
        AircraftModel ac = PointoutAircraft(withPointout: true);
        ScopeFrame frame;
        using (MapBlinkPin.Phase(true))
        {
            frame = BuildViewedFrom(Sector44, ac);
        }

        FieldRect p = FieldOf(frame, ScopeFieldSlot.EramPointoutMark);
        (float x, float y) = Centre(p);
        Assert.Same(ac, frame.BlockAt(x, y));
        Assert.True(Assert.Single(frame.Tracks).Block.Bounds.Top <= p.Rect.Top - ScopeTemplates.Eram.Padding);
    }

    // YAAT-4061: a P appearing does not move the block: the same offset from the symbol and the same line-1 rect.
    [Fact]
    public void Eram_Line0PointoutMark_DoesNotMoveTheBlock()
    {
        ScopeFrame plain;
        ScopeFrame marked;
        using (MapBlinkPin.Phase(true))
        {
            plain = BuildViewedFrom(Sector44, PointoutAircraft(withPointout: false));
            marked = BuildViewedFrom(Sector44, PointoutAircraft(withPointout: true));
        }

        Assert.Equal(Assert.Single(plain.Tracks).BlockOffset, Assert.Single(marked.Tracks).BlockOffset);
        Assert.Equal(FieldOf(plain, ScopeFieldSlot.Callsign).Rect, FieldOf(marked, ScopeFieldSlot.Callsign).Rect);
    }

    private static readonly ScopeViewer Sector44 = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    // An aircraft with, or without, a point out pending from sector 44 to sector 35.
    private static AircraftModel PointoutAircraft(bool withPointout)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.EramPointouts = withPointout
            ? [new Yaat.Client.Services.EramPointoutDto(new EramSectorKey("ZOA", "44"), new EramSectorKey("ZOA", "35"), false, false)]
            : [];
        return ac;
    }

    private static ScopeFrame BuildViewedFrom(ScopeViewer viewer, AircraftModel aircraft)
    {
        using var font = new SKFont { Size = 12f };
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
            [aircraft],
            null,
            Viewport(),
            ScopeTemplates.EramId,
            ScopeTextMetrics.FromStyle(new TextStyle(font, paint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = viewer,
            },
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

    [Fact]
    public void HitTest_Eram_ColumnZeroMarks_ReturnTheirRects()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C45";
        ac.EramOnFrequencySectorIds = ["44"];
        ScopeFrame frame;
        using (MapBlinkPin.Phase(true))
        {
            frame = BuildViewedFrom(new ScopeViewer(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null), ac);
        }

        foreach (ScopeFieldSlot slot in new[] { ScopeFieldSlot.Vci, ScopeFieldSlot.NotYourControl })
        {
            FieldRect mark = FieldOf(frame, slot);
            (float x, float y) = Centre(mark);
            Assert.Equal(mark, frame.FieldAt(x, y)?.Field);
            Assert.Same(ac, frame.BlockAt(x, y));
        }
    }
}
