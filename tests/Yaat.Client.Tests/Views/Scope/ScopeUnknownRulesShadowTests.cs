using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Data.Mva;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins how the YAAT Scope draws a live-traffic shadow with Unknown (SWIM) flight rules (YAAT-3615): an unowned one is an
/// unlinked track, the STARS Limited block or the ERAM beacon LDB (beacon code, Mode C and special-code label, no plan fields),
/// never drawn Full by the beacon readout, own-track, no-viewer, dwell or conflict rule, and with no assigned-code line; an owned
/// one draws as an owned track with no VFR/IFR marker; and the MVA tint skips Unknown rules as it skips VFR.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeUnknownRulesShadowTests
{
    private static readonly ScopeViewer OtherViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    /// <summary>KOAK, inside a 2,000 ft MVA sector.</summary>
    private static readonly LatLon Koak = new(37.7213, -122.2208);

    private static AircraftModel UnknownShadow(bool owned)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.IsLiveTraffic = true;
        ac.FlightRules = "UNKNOWN";
        ac.BeaconCode = 4521;
        ac.TransponderHasReportedModeC = true;
        ac.Departure = "KSFO";
        ac.Destination = "KLAX";
        ac.Route = "SFO SSTIK";
        ac.HasFlightPlanRecord = true;
        if (owned)
        {
            ac.Owner = "OAK_12_CTR";
            ac.OwnerFacilityId = "ZOA";
            ac.OwnerSectorCode = "C12";
        }

        return ac;
    }

    // --- Level ---

    [Fact]
    public void UnlinkedShadow_WithPlanData_IsLimitedOnStars_WhileTheBeaconReadoutIsHeld()
    {
        AircraftModel ac = UnknownShadow(owned: false);
        Assert.True(ac.HasFlightPlan);
        Assert.True(ac.IsUnlinkedShadow);

        Assert.Equal(ScopeBlockLevel.Limited, LevelOf(ac, ScopeTemplates.StarsId, readout: true, OtherViewer));
    }

    [Theory]
    [InlineData(ScopeTemplates.StarsId)]
    [InlineData(ScopeTemplates.EramId)]
    public void UnlinkedShadow_WithNoViewer_IsLimited(string templateId) =>
        Assert.Equal(ScopeBlockLevel.Limited, LevelOf(UnknownShadow(owned: false), templateId, readout: false, ScopeViewer.None));

    [Fact]
    public void UnlinkedShadow_IsLimitedOnEram_WhereOthersArePartial() =>
        Assert.Equal(ScopeBlockLevel.Limited, LevelOf(UnknownShadow(owned: false), ScopeTemplates.EramId, readout: false, OtherViewer));

    [Fact]
    public void UnlinkedShadow_InAnEramConflict_DrawsTheBeaconLdb()
    {
        ConflictAlertDto pair = new("ESTCA_SWA1234_UAL238", "UAL238", "SWA1234", ConflictAlertKind.Eram) { ShownFacilities = ["ZOA"] };

        ScopeTrack track = TrackOf(
            [UnknownShadow(owned: false), ScopeTestAircraft.CreateConflictPeer()],
            ScopeTemplates.EramId,
            false,
            OtherViewer,
            input => input with { EramConflicts = [pair] }
        );

        Assert.Equal(ScopeBlockLevel.Limited, track.Level);
        Assert.Contains(track.Block.Fields, f => f.Text == "4521");
        Assert.DoesNotContain(track.Block.Fields, f => f.Text.Contains("UAL238", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ScopeTemplates.StarsId)]
    [InlineData(ScopeTemplates.EramId)]
    public void UnlinkedShadow_Dwelled_KeepsItsUnlinkedBlock(string templateId)
    {
        ScopeTrack track = TrackOf([UnknownShadow(owned: false)], templateId, false, OtherViewer, input => input with { HoveredCallsign = "UAL238" });

        Assert.Equal(ScopeBlockLevel.Limited, track.Level);
        Assert.Contains(track.Block.Fields, f => f.Text == "4521");
        Assert.DoesNotContain(track.Block.Fields, f => f.Text.Contains("UAL238", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ScopeTemplates.StarsId, true)]
    [InlineData(ScopeTemplates.StarsId, false)]
    [InlineData(ScopeTemplates.EramId, false)]
    public void OwnedUnknownShadow_KeepsTheLevelAnOwnedIfrShadowGets(string templateId, bool readout)
    {
        AircraftModel unknown = UnknownShadow(owned: true);
        AircraftModel ifr = UnknownShadow(owned: true);
        ifr.FlightRules = "IFR";
        Assert.False(unknown.IsUnlinkedShadow);

        Assert.Equal(LevelOf(ifr, templateId, readout, OtherViewer), LevelOf(unknown, templateId, readout, OtherViewer));
    }

    [Fact]
    public void OwnedUnknownShadow_WithNoViewer_IsFull() =>
        Assert.Equal(ScopeBlockLevel.Full, LevelOf(UnknownShadow(owned: true), ScopeTemplates.StarsId, readout: false, ScopeViewer.None));

    [Fact]
    public void UnownedIfrShadow_WithPlanData_IsStillForcedFullByTheBeaconReadout()
    {
        AircraftModel ac = UnknownShadow(owned: false);
        ac.FlightRules = "IFR";

        Assert.Equal(ScopeBlockLevel.Full, LevelOf(ac, ScopeTemplates.StarsId, readout: true, OtherViewer));
        Assert.Equal(ScopeBlockLevel.Limited, LevelOf(ac, ScopeTemplates.StarsId, readout: false, OtherViewer));
    }

    // --- ERAM ---

    [Theory]
    [InlineData(ScopeBlockLevel.Limited)]
    [InlineData(ScopeBlockLevel.Partial)]
    public void UnlinkedShadow_EramLdb_IsTheBeaconCodeAndModeC(ScopeBlockLevel level)
    {
        AircraftModel ac = UnknownShadow(owned: false);
        TrackPresenterInput input = ScopeTestAircraft.Input(ac, ScopeTemplates.EramId) with { Level = level };

        TrackPresentation p = TrackPresenter.Present(input);

        Assert.Equal(["4521", "230", ""], p.Fields.Select(f => f.Text));
        Assert.Equal([ScopeFieldSlot.Callsign, ScopeFieldSlot.Altitude, ScopeFieldSlot.StatusLine3], p.Fields.Select(f => f.Slot));
        Assert.DoesNotContain(p.Fields, f => f.Text.Contains("UAL238", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnlinkedShadow_Squawking7700_ShowsEmrgInTheBeaconLdb_AndBlinks(bool flashOn)
    {
        AircraftModel ac = UnknownShadow(owned: false);
        ac.BeaconCode = 7700;
        TrackPresenterInput input = ScopeTestAircraft.Input(ac, ScopeTemplates.EramId, flashOn) with { Level = ScopeBlockLevel.Limited };

        TrackPresentation p = TrackPresenter.Present(input);

        string[] expected = flashOn ? ["7700", "230", "EMRG"] : ["", "", ""];
        Assert.Equal(expected, p.Fields.Select(f => f.Text));
    }

    [Fact]
    public void UnlinkedShadow_OnEram_FrameDrawsTheBeaconLdb()
    {
        ScopeTrack track = TrackOf(UnknownShadow(owned: false), ScopeTemplates.EramId, readout: false, OtherViewer);

        Assert.Equal(ScopeBlockLevel.Limited, track.Level);
        Assert.Contains(track.Block.Fields, f => f.Text == "4521");
        Assert.Contains(track.Block.Fields, f => f.Text == "230");
        Assert.DoesNotContain(track.Block.Fields, f => f.Text.Contains("UAL238", StringComparison.Ordinal));
    }

    [Fact]
    public void OwnedUnknownShadow_EramFdb_HasNoRulesMarker()
    {
        AircraftModel ac = UnknownShadow(owned: true);
        ac.Altitude = 11000;
        ac.CruiseAltitude = 11000;
        ac.EramPlanAltitudeFeet = 11000;

        string text = TrackPresenter.EramAltitudeText(EramAltitudeInput.From(ac)).Text;

        Assert.Equal("110C", text);
        Assert.DoesNotContain("VFR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OTP", text, StringComparison.Ordinal);
        Assert.DoesNotContain('/', text);
        TrackPresentation p = TrackPresenter.Present(ScopeTestAircraft.Input(ac, ScopeTemplates.EramId));
        Assert.Contains(p.Fields, f => f.Text == "UAL238");
    }

    [Fact]
    public void UnknownTrack_WithModeC_AndNoPlanAltitude_KeepsTheFieldB4V()
    {
        AircraftModel ac = UnknownShadow(owned: true);

        Assert.Equal("V", TrackPresenter.EramAltitudeText(EramAltitudeInput.From(ac)).Text);
    }

    // --- STARS ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownShadow_StarsBlock_HasNoVfrMark(bool owned)
    {
        TrackPresentation p = TrackPresenter.Present(ScopeTestAircraft.Input(UnknownShadow(owned), ScopeTemplates.StarsId));

        Assert.Equal("", Assert.Single(p.Fields, f => f.Slot == ScopeFieldSlot.VfrMark).Text);
    }

    [Fact]
    public void UnlinkedShadow_StarsLimited_IsTheBeaconCodeAltitudeAndIdent()
    {
        TrackPresenterInput input = ScopeTestAircraft.Input(UnknownShadow(owned: false), ScopeTemplates.StarsId) with
        {
            Level = ScopeBlockLevel.Limited,
        };

        TrackPresentation p = TrackPresenter.Present(input);

        Assert.Equal([ScopeFieldSlot.Squawk, ScopeFieldSlot.Altitude, ScopeFieldSlot.Ident], p.Fields.Select(f => f.Slot));
        Assert.Equal("4521", p.Fields[0].Text);
    }

    [Theory]
    [InlineData(ScopeBlockLevel.Full)]
    [InlineData(ScopeBlockLevel.Limited)]
    public void UnlinkedShadow_WithAnAssignedCodeItDoesNotSquawk_ShowsNoAssignedCodeLine(ScopeBlockLevel level)
    {
        AircraftModel unlinked = UnknownShadow(owned: false);
        unlinked.AssignedBeaconCode = 301;
        AircraftModel owned = UnknownShadow(owned: true);
        owned.AssignedBeaconCode = 301;

        TrackPresentation unlinkedBlock = TrackPresenter.Present(ScopeTestAircraft.Input(unlinked, ScopeTemplates.StarsId) with { Level = level });
        TrackPresentation ownedBlock = TrackPresenter.Present(ScopeTestAircraft.Input(owned, ScopeTemplates.StarsId));

        Assert.Contains(ownedBlock.Fields, f => f.Text.Contains("0301", StringComparison.Ordinal));
        Assert.DoesNotContain(unlinkedBlock.Fields, f => f.Text.Contains("0301", StringComparison.Ordinal));
    }

    // --- MVA ---

    [Fact]
    public void Mva_UnknownShadowBelowTheFloor_HasNoRelation()
    {
        AircraftModel ac = UnknownShadow(owned: false);
        ac.Position = Koak;
        ac.Altitude = 1800;

        Assert.Null(ScopeFrame.MvaRelationFor(ac, true, mvaFacilityId: null));
    }

    [Fact]
    public void Mva_IfrShadowBelowTheFloor_IsBelow()
    {
        AircraftModel ac = UnknownShadow(owned: false);
        ac.FlightRules = "IFR";
        ac.Position = Koak;
        ac.Altitude = 1800;

        Assert.Equal(MvaRelation.Below, ScopeFrame.MvaRelationFor(ac, true, mvaFacilityId: null));
    }

    private static ScopeBlockLevel LevelOf(AircraftModel ac, string templateId, bool readout, ScopeViewer viewer) =>
        TrackOf(ac, templateId, readout, viewer).Level;

    private static ScopeTrack TrackOf(AircraftModel ac, string templateId, bool readout, ScopeViewer viewer) =>
        TrackOf([ac], templateId, readout, viewer, input => input);

    // The first aircraft's track in a frame of every aircraft, built on the flash's on-phase after tweak adjusts the input.
    private static ScopeTrack TrackOf(
        AircraftModel[] aircraft,
        string templateId,
        bool readout,
        ScopeViewer viewer,
        Func<ScopeFrameInput, ScopeFrameInput> tweak
    )
    {
        using var font = new SKFont { Size = 12f };
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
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
            ScopeTextMetrics.FromStyle(new TextStyle(font, paint)),
            ScopeTestAircraft.AllAlerts,
            ScopeTestAircraft.AllDisplay with
            {
                Viewer = viewer,
                BeaconReadout = readout,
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
            StarsConflicts: [],
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180
        );
        using var pin = MapBlinkPin.Phase(true);
        return Assert.Single(ScopeFrame.Build(tweak(input)).Tracks, t => t.Aircraft == aircraft[0]);
    }
}
