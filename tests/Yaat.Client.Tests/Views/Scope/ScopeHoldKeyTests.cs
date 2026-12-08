using Avalonia.Input;
using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The Radar hold keys: the key table's hold rows (STARS F1 beacon code readout, ERAM F10 type readout), which no word lookup
/// returns, and what the beacon code readout draws: the beacon code in a STARS block's callsign slot, and an associated track's
/// limited block drawn Full while an unassociated track keeps its level.
/// </summary>
[Collection(MapBlinkClockCollection.Name)]
public class ScopeHoldKeyTests
{
    private static readonly ScopeViewer OtherViewer = new(new ActingPosition("OAK_44_CTR", "ZOA", "C44"), "ZOA", "44", null);

    [Fact]
    public void F1OnStars_HoldsTheBeaconReadout() =>
        Assert.Equal(ScopeHoldKind.BeaconReadout, ScopeKeyTable.FindHold(Key.F1, KeyModifiers.None, ScopeProfileKind.Stars));

    [Fact]
    public void F10OnEram_HoldsTheTypeReadout() =>
        Assert.Equal(ScopeHoldKind.TypeReadout, ScopeKeyTable.FindHold(Key.F10, KeyModifiers.None, ScopeProfileKind.Eram));

    [Fact]
    public void TheHoldRows_AreTheTwoReadouts()
    {
        Assert.Contains(new ScopeHoldBinding(Key.F1, KeyModifiers.None, ScopeProfileKind.Stars, ScopeHoldKind.BeaconReadout), ScopeKeyTable.Holds);
        Assert.Contains(new ScopeHoldBinding(Key.F10, KeyModifiers.None, ScopeProfileKind.Eram, ScopeHoldKind.TypeReadout), ScopeKeyTable.Holds);
    }

    [Fact]
    public void OnlyHoldDialectOf_F10_IsEram_AndF1_IsStars()
    {
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.OnlyHoldDialectOf(Key.F10, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Stars, ScopeKeyTable.OnlyHoldDialectOf(Key.F1, KeyModifiers.None));
        Assert.Null(ScopeKeyTable.OnlyHoldDialectOf(Key.F10, KeyModifiers.Shift));
    }

    [Fact]
    public void AHoldRow_IsNeverAnEntryWord()
    {
        Assert.Null(ScopeKeyTable.Find(Key.F1, KeyModifiers.None, ScopeProfileKind.Stars));
        Assert.Null(ScopeKeyTable.Find(Key.F10, KeyModifiers.None, ScopeProfileKind.Eram));
        Assert.Equal([ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F1, KeyModifiers.None));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F10, KeyModifiers.None));
    }

    [Fact]
    public void F1OnEram_HoldsNothing_AndStillSeedsQf()
    {
        Assert.Null(ScopeKeyTable.FindHold(Key.F1, KeyModifiers.None, ScopeProfileKind.Eram));
        Assert.Equal("QF ", ScopeKeyTable.Find(Key.F1, KeyModifiers.None, ScopeProfileKind.Eram)?.Word);
    }

    [Fact]
    public void F10OnStars_HoldsNothing() => Assert.Null(ScopeKeyTable.FindHold(Key.F10, KeyModifiers.None, ScopeProfileKind.Stars));

    [Theory]
    [InlineData(KeyModifiers.Shift)]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Alt)]
    public void AModifiedHoldKey_HoldsNothing(KeyModifiers modifiers)
    {
        Assert.Null(ScopeKeyTable.FindHold(Key.F1, modifiers, ScopeProfileKind.Stars));
        Assert.Null(ScopeKeyTable.FindHold(Key.F10, modifiers, ScopeProfileKind.Eram));
    }

    [Fact]
    public void BeaconReadout_ShowsTheBeaconCodeInTheStarsCallsignSlot()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 4521;

        Assert.Equal("4521", CallsignText(ac, ScopeTemplates.StarsId, readout: true));
    }

    [Fact]
    public void BeaconReadout_OnACaInhibitedTrack_KeepsTheBeaconCodeBeforeTheMark()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 4521;
        ac.IsCaInhibited = true;

        Assert.Equal("4521" + TrackPresenter.EramArrowCell, CallsignText(ac, ScopeTemplates.StarsId, readout: true));
    }

    [Fact]
    public void BeaconReadout_ATrackWithNoBeaconCode_KeepsItsCallsign()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 0;

        Assert.Equal("UAL238", CallsignText(ac, ScopeTemplates.StarsId, readout: true));
    }

    [Fact]
    public void BeaconReadoutLetGo_ShowsTheCallsign()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 4521;

        Assert.Equal("UAL238", CallsignText(ac, ScopeTemplates.StarsId, readout: false));
    }

    [Fact]
    public void BeaconReadout_LeavesAnEramBlocksCallsign()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.BeaconCode = 4521;

        Assert.Equal("UAL238", CallsignText(ac, ScopeTemplates.EramId, readout: true));
    }

    [Theory]
    [InlineData(ScopeTemplates.StarsId, true, true, ScopeBlockLevel.Full)]
    [InlineData(ScopeTemplates.StarsId, false, true, ScopeBlockLevel.Limited)]
    [InlineData(ScopeTemplates.StarsId, true, false, ScopeBlockLevel.Limited)]
    [InlineData(ScopeTemplates.EramId, true, true, ScopeBlockLevel.Partial)]
    public void BeaconReadout_DrawsAnAssociatedStarsTrackFull(string templateId, bool associated, bool readout, ScopeBlockLevel expected)
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Owner = "OAK_12_CTR";
        ac.OwnerFacilityId = "ZOA";
        ac.OwnerSectorCode = "C12";
        ac.BeaconCode = 4521;
        ac.Destination = associated ? "KSFO" : "";
        Assert.Equal(associated, ac.HasFlightPlan);

        Assert.Equal(expected, OthersPartialLevelOf(ac, templateId, readout));
    }

    private static string CallsignText(AircraftModel ac, string templateId, bool readout)
    {
        TrackPresenterInput input = ScopeTestAircraft.Input(ac, templateId) with
        {
            Display = ScopeTestAircraft.AllDisplay with { BeaconReadout = readout },
        };
        return Assert.Single(TrackPresenter.Present(input).Fields, f => f.Slot == ScopeFieldSlot.Callsign).Text;
    }

    private static ScopeBlockLevel OthersPartialLevelOf(AircraftModel ac, string templateId, bool readout)
    {
        using var font = new SKFont { Size = 12f };
        using var paint = new SKPaint();
        var input = new ScopeFrameInput(
            [ac],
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
                Viewer = OtherViewer,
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
            SymbolTemplateId: templateId,
            RdbOffset: ScopeRdbOffset.D180,
            StarsConflicts: []
        );
        return Assert.Single(ScopeFrame.Build(input).Tracks).Level;
    }
}
