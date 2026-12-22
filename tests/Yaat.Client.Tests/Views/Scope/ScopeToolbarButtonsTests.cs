using Xunit;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>The Scope toolbar's button model: one ordered list, each button with an id, a label and a kind.</summary>
public class ScopeToolbarButtonsTests
{
    private static IEnumerable<ScopeButton> Flatten(IEnumerable<ScopeButton> buttons) => buttons.SelectMany(b => Flatten(b.Children).Prepend(b));

    [Fact]
    public void TheBar_IsProfileDatablockRangeOthersVectorHistToolsAutoMapsTdmDbViewsLensBritePrefThenHide()
    {
        Assert.Equal(
            [
                ScopeButtonId.Profile,
                ScopeButtonId.Datablock,
                ScopeButtonId.Range,
                ScopeButtonId.Others,
                ScopeButtonId.Vector,
                ScopeButtonId.Hist,
                ScopeButtonId.Tools,
                ScopeButtonId.Auto,
                ScopeButtonId.Maps,
                ScopeButtonId.Tdm,
                ScopeButtonId.Mva,
                ScopeButtonId.Display,
                ScopeButtonId.Rr,
                ScopeButtonId.Db,
                ScopeButtonId.Views,
                ScopeButtonId.Lens,
                ScopeButtonId.Brite,
                ScopeButtonId.Pref,
                ScopeButtonId.BarHide,
            ],
            ScopeToolbarButtons.All.Select(b => b.Id)
        );
        Assert.Equal(
            [
                "PROFILE",
                "DATABLOCK",
                "RANGE",
                "OTHERS",
                "VECTOR",
                "HIST",
                "TOOLS",
                "AUTO",
                "MAPS",
                "TDM",
                "MVA",
                "DISPLAY",
                "RR",
                "DB",
                "VIEWS",
                "PILOT LENS",
                "BRITE",
                "PREF",
                "HIDE",
            ],
            ScopeToolbarButtons.All.Select(b => b.Label)
        );
    }

    [Fact]
    public void Tools_IsAMenuOfTheFourRingKindsAndSize_TheKindsArmingLocally()
    {
        ScopeButton tools = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Tools);

        Assert.Equal(ScopeButtonKind.Menu, tools.Kind);
        Assert.Equal(
            [ScopeButtonId.ToolJRing, ScopeButtonId.ToolCone, ScopeButtonId.ToolDri5, ScopeButtonId.ToolDri3, ScopeButtonId.ToolSize],
            tools.Children.Select(c => c.Id)
        );
        Assert.Equal(["J-RING", "CONE", "DRI 5", "DRI 3", "SIZE"], tools.Children.Select(c => c.Label));
        Assert.Equal(["jring", "cone", "dri5", "dri3", null], tools.Children.Select(c => c.Value));
        Assert.Equal(
            [ScopeButtonKind.Toggle, ScopeButtonKind.Toggle, ScopeButtonKind.Toggle, ScopeButtonKind.Toggle, ScopeButtonKind.Spinner],
            tools.Children.Select(c => c.Kind)
        );
        Assert.All(tools.Children, c => Assert.Null(c.Command));
    }

    [Theory]
    [InlineData(ScopeRingTool.JRing, 3.0, ".scope rings jring 3.0 N123AB")]
    [InlineData(ScopeRingTool.Cone, 12.0, ".scope rings cone 12 N123AB")]
    [InlineData(ScopeRingTool.Dri5, 3.0, ".scope rings dri5 N123AB")]
    [InlineData(ScopeRingTool.Dri3, 3.0, ".scope rings dri3 N123AB")]
    public void RingsCommand_WritesTheVerbAClickRuns(ScopeRingTool tool, double sizeNm, string expected) =>
        Assert.Equal(expected, ScopeToolbarButtons.RingsCommand(tool, sizeNm, "N123AB"));

    [Fact]
    public void Profile_IsAMenuOfTheThreeProfiles_EachRunningItsScopeProfileCommand()
    {
        ScopeButton profile = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Profile);

        Assert.Equal(ScopeButtonKind.Menu, profile.Kind);
        Assert.Null(profile.Command);
        Assert.Equal([ScopeButtonId.ProfileStars, ScopeButtonId.ProfileEram, ScopeButtonId.ProfileMixed], profile.Children.Select(c => c.Id));
        Assert.Equal(["STARS", "ERAM", "MIXED"], profile.Children.Select(c => c.Label));
        Assert.Equal(["stars", "eram", "mixed"], profile.Children.Select(c => c.Value));
        Assert.Equal([".scope profile stars", ".scope profile eram", ".scope profile mixed"], profile.Children.Select(c => c.Command));
        Assert.All(profile.Children, c => Assert.Equal(ScopeButtonKind.Command, c.Kind));
        Assert.All(profile.Children, c => Assert.True(ScopeToolbarButtons.IsProfilePick(c.Id)));
    }

    [Fact]
    public void Datablock_IsAMenuRightAfterProfile_OfDefaultAndEuroScope_EachRunningItsScopeDatablockCommand()
    {
        int profileAt = ScopeToolbarButtons.All.ToList().FindIndex(b => b.Id == ScopeButtonId.Profile);
        ScopeButton datablock = ScopeToolbarButtons.All[profileAt + 1];

        Assert.Equal((ScopeButtonId.Datablock, "DATABLOCK", ScopeButtonKind.Menu), (datablock.Id, datablock.Label, datablock.Kind));
        Assert.Null(datablock.Command);
        Assert.Equal([ScopeButtonId.DatablockDefault, ScopeButtonId.DatablockEuroScope], datablock.Children.Select(c => c.Id));
        Assert.Equal(["DEFAULT", "EUROSCOPE"], datablock.Children.Select(c => c.Label));
        Assert.Equal(["default", "euroscope"], datablock.Children.Select(c => c.Value));
        Assert.Equal([".scope datablock default", ".scope datablock euroscope"], datablock.Children.Select(c => c.Command));
        Assert.All(datablock.Children, c => Assert.Equal(ScopeButtonKind.Command, c.Kind));
        Assert.All(datablock.Children, c => Assert.True(ScopeToolbarButtons.IsDatablockPick(c.Id)));
        Assert.All(datablock.Children, c => Assert.False(ScopeToolbarButtons.IsProfilePick(c.Id)));
    }

    [Fact]
    public void ProfileOrder_PutsTheNamedButtonsFirst_ThenTheRestInBarOrder_SkippingAnUnknownName()
    {
        List<string> unknown = [];

        IReadOnlyList<ScopeButton> ordered = ScopeProfilePicker.Order(
            ScopeToolbarButtons.All,
            ["MAPS", "range", "wx"],
            ScopeToolbarButtons.NameOf,
            unknown
        );

        Assert.Equal(
            [
                ScopeButtonId.Maps,
                ScopeButtonId.Range,
                ScopeButtonId.Profile,
                ScopeButtonId.Datablock,
                ScopeButtonId.Others,
                ScopeButtonId.Vector,
                ScopeButtonId.Hist,
                ScopeButtonId.Tools,
                ScopeButtonId.Auto,
                ScopeButtonId.Tdm,
                ScopeButtonId.Mva,
                ScopeButtonId.Display,
                ScopeButtonId.Rr,
                ScopeButtonId.Db,
                ScopeButtonId.Views,
                ScopeButtonId.Lens,
                ScopeButtonId.Brite,
                ScopeButtonId.Pref,
                ScopeButtonId.BarHide,
            ],
            ordered.Select(b => b.Id)
        );
        Assert.Equal(["wx"], unknown);
    }

    [Fact]
    public void Brite_IsAMenuOfTheElevenGroupSpinners_InOrder()
    {
        ScopeButton brite = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Brite);

        Assert.Equal(ScopeButtonKind.Menu, brite.Kind);
        Assert.Null(brite.Command);
        Assert.Equal(
            [
                ScopeButtonId.BriteMapA,
                ScopeButtonId.BriteMapB,
                ScopeButtonId.BriteTargets,
                ScopeButtonId.BriteFdb,
                ScopeButtonId.BriteLine4,
                ScopeButtonId.BriteAlerts,
                ScopeButtonId.BriteDwell,
                ScopeButtonId.BriteHist,
                ScopeButtonId.BriteVector,
                ScopeButtonId.BriteRings,
                ScopeButtonId.BriteLens,
                ScopeButtonId.BriteLst,
                ScopeButtonId.BriteText,
            ],
            brite.Children.Select(c => c.Id)
        );
        Assert.Equal(
            ["MAP A", "MAP B", "TARGETS", "FDB", "LINE 4", "ALERTS", "DWELL", "HIST", "VECTOR", "RINGS", "LENS", "LST", "TEXT"],
            brite.Children.Select(c => c.Label)
        );
        Assert.Equal(
            ["mapa", "mapb", "targets", "fdb", "line4", "alerts", "dwell", "hist", "vector", "rings", "lens", "lst", "text"],
            brite.Children.Select(c => c.Value)
        );
        Assert.All(brite.Children, c => Assert.Equal(ScopeButtonKind.Spinner, c.Kind));
        Assert.All(brite.Children, c => Assert.Null(c.Command));
        Assert.All(brite.Children, c => Assert.Empty(c.Children));
    }

    [Fact]
    public void Db_IsAMenuOfItsThreeToggles_ThenTheCharSpinner()
    {
        ScopeButton db = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Db);

        Assert.Equal(ScopeButtonKind.Menu, db.Kind);
        Assert.Null(db.Command);
        Assert.Equal(
            [
                ScopeButtonId.Db4thLine,
                ScopeButtonId.DbDwell,
                ScopeButtonId.DbAtpa,
                ScopeButtonId.DbAtpaAlertCones,
                ScopeButtonId.DbAtpaMonitorCones,
                ScopeButtonId.DbCaRing,
                ScopeButtonId.DbChar,
            ],
            db.Children.Select(c => c.Id)
        );
        Assert.Equal(["4TH LINE", "DWELL", "ATPA DIST", "ALERT CONES", "MONITOR CONES", "CA RING", "CHAR"], db.Children.Select(c => c.Label));
        Assert.Equal(
            [
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Toggle,
                ScopeButtonKind.Spinner,
            ],
            db.Children.Select(c => c.Kind)
        );
        Assert.Equal(
            [".scope db 4thline", ".scope db dwell", ".scope db atpa", ".scope db alertcones", ".scope db monitorcones", ".scope db caring", null],
            db.Children.Select(c => c.Command)
        );
        Assert.Equal(".scope db char 16", ScopeToolbarButtons.DbCharCommand(16));
        Assert.All(db.Children, c => Assert.Empty(c.Children));
    }

    [Fact]
    public void PilotLens_IsAMenuOfTheMasterAndPathToggles()
    {
        ScopeButton lens = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Lens);

        Assert.Equal(("PILOT LENS", ScopeButtonKind.Menu), (lens.Label, lens.Kind));
        Assert.Null(lens.Command);
        Assert.Equal(
            [ScopeButtonId.LensOn, ScopeButtonId.LensPath, ScopeButtonId.LensQueue, ScopeButtonId.LensCheckIn],
            lens.Children.Select(c => c.Id)
        );
        Assert.Equal(["ON", "PATH", "QUEUE", "CHECKIN"], lens.Children.Select(c => c.Label));
        Assert.Equal([".scope lens", ".scope lens path", ".scope lens queue", ".scope lens checkin"], lens.Children.Select(c => c.Command));
        Assert.All(lens.Children, c => Assert.Equal(ScopeButtonKind.Toggle, c.Kind));
        Assert.All(lens.Children, c => Assert.Empty(c.Children));
    }

    [Fact]
    public void Maps_IsAMenu_WithNoStaticChildren()
    {
        ScopeButton maps = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Maps);

        Assert.Equal(ScopeButtonKind.Menu, maps.Kind);
        Assert.Null(maps.Command);
        Assert.Empty(maps.Children);
    }

    [Fact]
    public void MapButtons_ClearAllThenOneTogglePerMap_KeyedByStarsId()
    {
        ScopeButton clear = ScopeToolbarButtons.MapClear;
        Assert.Equal((ScopeButtonId.MapClear, "CLR ALL", ScopeButtonKind.Command), (clear.Id, clear.Label, clear.Kind));
        Assert.Null(clear.Value);
        Assert.Equal(".scope map clear", clear.Command);
        ScopeButton toggle = ScopeToolbarButtons.MapToggle(10, "SFO");
        Assert.Equal((ScopeButtonId.MapToggle, "10 SFO", ScopeButtonKind.Toggle), (toggle.Id, toggle.Label, toggle.Kind));
        Assert.Equal(("10", ".scope map 10"), (toggle.Value, toggle.Command));
        Assert.Empty(toggle.Children);
        Assert.Equal(".scope map 10 on", ScopeToolbarButtons.MapCommand(10, true));
        Assert.Equal(".scope map 10 off", ScopeToolbarButtons.MapCommand(10, false));
    }

    [Fact]
    public void ButtonIds_AreUnique()
    {
        ScopeButtonId[] ids = [.. Flatten(ScopeToolbarButtons.All).Select(b => b.Id)];

        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void EveryButton_HasALabelAndAKind()
    {
        foreach (ScopeButton button in Flatten(ScopeToolbarButtons.All))
        {
            Assert.False(string.IsNullOrWhiteSpace(button.Label), $"{button.Id} has no label");
            Assert.True(Enum.IsDefined(button.Kind), $"{button.Id} has no kind");
        }
    }

    [Fact]
    public void Range_IsASpinner_WithNoChildren()
    {
        ScopeButton range = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Range);

        Assert.Equal(ScopeButtonKind.Spinner, range.Kind);
        Assert.Empty(range.Children);
        Assert.Null(range.Command);
    }

    [Fact]
    public void Views_IsAMenuOfTheSsaAndConflictToggles()
    {
        ScopeButton views = ScopeToolbarButtons.All.Single(b => b.Id == ScopeButtonId.Views);

        Assert.Equal(ScopeButtonKind.Menu, views.Kind);
        Assert.Null(views.Command);
        Assert.Equal(
            [
                ScopeButtonId.ViewSsa,
                ScopeButtonId.ViewCa,
                ScopeButtonId.ViewRpoQueue,
                ScopeButtonId.ViewCrr,
                ScopeButtonId.ViewWxReport,
                ScopeButtonId.ViewAltimSet,
                ScopeButtonId.ViewCode,
                ScopeButtonId.ViewPosCheck,
                ScopeButtonId.ViewEmergCheck,
            ],
            views.Children.Select(c => c.Id)
        );
        Assert.Equal(
            ["SSA", "LA/CA/MCI", "RPO QUEUE", "CRR", "WX REPORT", "ALTIM SET", "CODE", "POS CHECK", "EMERG CHECK"],
            views.Children.Select(c => c.Label)
        );
        Assert.Equal(["ssa", "ca", "rpoq", "crr", "wxr", "altim", "code", "check", "check"], views.Children.Select(c => c.Value));
        Assert.Equal(
            [".view ssa", ".view ca", ".view rpoq", ".view crr", ".view wxr", ".view altim", ".view code", ".view check pos", ".view check emerg"],
            views.Children.Select(c => c.Command)
        );
        Assert.All(views.Children, c => Assert.Equal(ScopeButtonKind.Toggle, c.Kind));
    }
}
