using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Theming;
using Yaat.Sim.Commands;
using Yaat.Sim.Situation;

namespace Yaat.Client.Tests;

/// <summary>
/// Guards the default quick-command lists and the glyph table against the catalog: every classified situation has a
/// list, every listed and glyph-bearing identifier is a catalog action, every default entry has a glyph, and no list
/// repeats an action or names a display item.
/// </summary>
public class QuickCommandDefaultsTests
{
    private const string MockRect = "M3.5 9h12a2 2 0 0 1 2 2v2a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2v-2a2 2 0 0 1 2 -2z";

    private const string MockRunwayArrowLeft = "M11 7.4 L9.4 9 L11 10.6";

    private const string MockRunwayArrowRight = "M11 13.4 L9.4 15 L11 16.6";

    private const string ClearedApproachPath = "M3 12L21 5 M3 12L21 19 M3 12h18";

    private const string JoinApproachPath = "M3 12h18 M20 20.5C18 15 15.5 12 11.5 12 M9.5 9l-3 3 3 3";

    private const string StraightInPath = "M3 7v10 M21 12H7 M10 9l-3 3 3 3";

    private const string JoinFinalCoursePath = "M2 20h9 M21 10H5 M8 7l-3 3 3 3";

    public static TheoryData<AircraftSituation> ClassifiedSituations() =>
        [.. Enum.GetValues<AircraftSituation>().Where(situation => situation != AircraftSituation.Unknown)];

    private static readonly HashSet<string> CatalogIds = [.. MenuCatalog.All.Select(entry => entry.Id)];

    /// <summary>The situations of an aircraft on the ground, whose lists open with Squawk normal.</summary>
    private static readonly HashSet<AircraftSituation> GroundSituations =
    [
        AircraftSituation.AtParking,
        AircraftSituation.PushingBack,
        AircraftSituation.HoldingOnGround,
        AircraftSituation.Taxiing,
        AircraftSituation.HoldingShort,
        AircraftSituation.LinedUp,
        AircraftSituation.RolloutExit,
    ];

    public static TheoryData<AircraftSituation> CommandableSituations() =>
        [.. Enum.GetValues<AircraftSituation>().Where(s => s is not AircraftSituation.Unknown and not AircraftSituation.LiveTraffic)];

    /// <summary>
    /// The two squawk icons lead every list that takes commands: Squawk normal then Squawk assigned code on the ground,
    /// Squawk assigned code alone in the air.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommandableSituations))]
    public void DefaultList_OpensWithTheSquawkIcons(AircraftSituation situation)
    {
        List<string> ids = [.. QuickCommandDefaults.For(situation).Select(CatalogId)];

        if (GroundSituations.Contains(situation))
        {
            Assert.Equal([MenuIds.SquawkNormal, MenuIds.SquawkAssigned], ids.Take(2));
        }
        else
        {
            Assert.Equal(MenuIds.SquawkAssigned, ids[0]);
            Assert.DoesNotContain(MenuIds.SquawkNormal, ids);
        }
    }

    [Fact]
    public void LiveTrafficList_HasNoSquawkIcon()
    {
        List<string> ids = [.. QuickCommandDefaults.For(AircraftSituation.LiveTraffic).Select(CatalogId)];

        Assert.DoesNotContain(MenuIds.SquawkNormal, ids);
        Assert.DoesNotContain(MenuIds.SquawkAssigned, ids);
    }

    private static readonly string[] TrackCoordinationIds =
    [
        MenuIds.TrackAcceptHandoff,
        MenuIds.TrackCancelHandoff,
        MenuIds.TrackAcknowledgePointout,
        MenuIds.TrackHandoffToStudent,
    ];

    /// <summary>
    /// Accept handoff, Cancel handoff, Acknowledge pointout and Hand off to the student follow the squawk rows and Ident in
    /// every list that takes commands, in that order; each shows only while the track's state calls for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommandableSituations))]
    public void DefaultList_CarriesTheTrackCoordinationRowsAfterSquawk(AircraftSituation situation)
    {
        List<string> ids = [.. QuickCommandDefaults.For(situation).Select(CatalogId)];
        int anchor = Math.Max(ids.IndexOf(MenuIds.SquawkAssigned), ids.IndexOf(MenuIds.SquawkNormal));
        anchor = Math.Max(anchor, ids.IndexOf(MenuIds.SquawkIdent));

        Assert.Equal(TrackCoordinationIds, ids.Skip(anchor + 1).Take(4));
        Assert.All(QuickCommandDefaults.For(situation).Skip(anchor + 1).Take(4), entry => Assert.Null(((CatalogQuickCommandEntry)entry).FlightRules));
    }

    [Fact]
    public void LiveTrafficList_HasNoTrackCoordinationRows()
    {
        List<string> ids = [.. QuickCommandDefaults.For(AircraftSituation.LiveTraffic).Select(CatalogId)];

        Assert.Empty(ids.Intersect(TrackCoordinationIds));
    }

    /// <summary>
    /// The situations whose default list carries Ident, right after the squawk rows: every airborne one. A ground list and
    /// Live traffic's leave it out.
    /// </summary>
    private static readonly AircraftSituation[] IdentSituations =
    [
        AircraftSituation.Departing,
        AircraftSituation.IfrEnroute,
        AircraftSituation.IfrArrival,
        AircraftSituation.VfrFlightFollowing,
        AircraftSituation.Approach,
        AircraftSituation.Holding,
        AircraftSituation.Pattern,
        AircraftSituation.Final,
        AircraftSituation.GoAround,
        AircraftSituation.VfrArrivalInbound,
        AircraftSituation.VfrDeparting,
    ];

    public static TheoryData<AircraftSituation> IdentSituationsData() => [.. IdentSituations];

    public static TheoryData<AircraftSituation> SituationsWithoutIdent() => [.. GroundSituations, AircraftSituation.LiveTraffic];

    [Theory]
    [MemberData(nameof(IdentSituationsData))]
    public void DefaultList_ListsIdentRightAfterTheSquawkRows(AircraftSituation situation)
    {
        List<string> ids = [.. QuickCommandDefaults.For(situation).Select(CatalogId)];
        int squawk = Math.Max(ids.IndexOf(MenuIds.SquawkAssigned), ids.IndexOf(MenuIds.SquawkNormal));

        Assert.True(squawk >= 0, $"{situation} lists no squawk row");
        Assert.Equal(MenuIds.SquawkIdent, ids[squawk + 1]);
    }

    [Theory]
    [MemberData(nameof(SituationsWithoutIdent))]
    public void DefaultList_OmitsIdentOnTheGroundAndForLiveTraffic(AircraftSituation situation) =>
        Assert.DoesNotContain(MenuIds.SquawkIdent, Ids(situation));

    /// <summary>
    /// The three Track and coordination glyphs are the approved mock's (<c>docs/plans/canvases/quick-cmd-altitude</c>, lane
    /// A2), in the grey scope family: accept a bracket closed by a check, cancel Initiate handoff's bracket with its arrow
    /// turned back, acknowledge Point out's hand with a check.
    /// </summary>
    [Theory]
    [InlineData(MenuIds.TrackAcceptHandoff, "M10 4H4v16h6 M8 12l4 4 8-9")]
    [InlineData(MenuIds.TrackCancelHandoff, "M14 4h6v16h-6 M3 9h8.5a3.5 3.5 0 0 1 0 7H4 M7 13l-3 3 3 3")]
    [InlineData(
        MenuIds.TrackAcknowledgePointout,
        "M4.25 15.35c0-1.87 1.53-3.4 3.4-3.4h8.5a1.275 1.275 0 0 1 0 2.55h-4.25a1.4875 1.4875 0 0 1 0 2.975"
            + "a1.4875 1.4875 0 0 1 0 2.975H7.65c-1.87 0-3.4-1.53-3.4-3.4z M1.7 13.65v8.5 M14.5 6.5l2.5 2.5L22 3.5"
    )]
    public void TrackCoordinationGlyphs_MatchTheApprovedMock(string id, string path)
    {
        QuickCommandGlyph glyph = Assert.IsType<QuickCommandGlyph>(QuickCommandGlyphs.For(id));
        Assert.Equal(path, glyph.PathData);
        Assert.Equal(QuickCommandGlyphFamily.ScopeAndSim, glyph.Family);
        Assert.False(glyph.HasForceMark);
    }

    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void DefaultList_PutsEveryIconOnTheStrip(AircraftSituation situation)
    {
        List<string> ids = [.. QuickCommandDefaults.For(situation).Select(CatalogId)];

        QuickCommandResolution split = QuickCommandGlyphs.Split([.. ids.Select(MenuCatalog.Get)]);

        Assert.Equal([.. ids.Where(id => QuickCommandGlyphs.For(id) is not null)], split.Strip.Select(item => item.Entry.Id));
    }

    private static string CatalogId(QuickCommandEntry entry) => Assert.IsType<CatalogQuickCommandEntry>(entry).CatalogId;

    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void EveryClassifiedSituation_HasANonEmptyList(AircraftSituation situation) => Assert.NotEmpty(QuickCommandDefaults.For(situation));

    [Fact]
    public void Unknown_HasNoList()
    {
        Assert.Empty(QuickCommandDefaults.For(AircraftSituation.Unknown));
        Assert.False(QuickCommandDefaults.Lists.ContainsKey(AircraftSituation.Unknown));
    }

    /// <summary>The catalog ids <paramref name="situation"/>'s default list names; every default entry is a catalog entry.</summary>
    private static IEnumerable<string> Ids(AircraftSituation situation) =>
        QuickCommandDefaults.For(situation).Select(entry => Assert.IsType<CatalogQuickCommandEntry>(entry).CatalogId);

    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void EveryListedId_IsACatalogAction(AircraftSituation situation)
    {
        List<string> missing = [.. Ids(situation).Where(id => !CatalogIds.Contains(id))];
        Assert.Empty(missing);
    }

    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void NoList_NamesADisplayItem(AircraftSituation situation)
    {
        List<string> display = [.. Ids(situation).Where(id => id.StartsWith("display.", StringComparison.Ordinal))];
        Assert.Empty(display);
    }

    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void NoList_RepeatsAnId(AircraftSituation situation)
    {
        List<string> repeated = [.. Ids(situation).GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key)];
        Assert.Empty(repeated);
    }

    [Fact]
    public void EveryGlyphKey_IsACatalogAction()
    {
        List<string> missing = [.. QuickCommandGlyphs.ById.Keys.Where(id => !CatalogIds.Contains(id))];
        Assert.Empty(missing);
    }

    /// <summary>Every default quick command carries a glyph but Ident, Push back past… and Hand off to the student, listed as text rows.</summary>
    [Theory]
    [MemberData(nameof(ClassifiedSituations))]
    public void EveryDefaultQuickCommandButTheTextRows_HasAGlyph(AircraftSituation situation)
    {
        List<string> glyphless = [.. Ids(situation).Where(id => !QuickCommandGlyphs.ById.ContainsKey(id))];
        Assert.True(
            glyphless.All(id => id is MenuIds.SquawkIdent or MenuIds.GroundPushPast or MenuIds.TrackHandoffToStudent),
            $"{situation} default quick commands with no glyph that are no text row: {string.Join(", ", glyphless)}"
        );
    }

    [AvaloniaFact]
    public void EveryGlyph_ParsesAsGeometry()
    {
        foreach ((string id, QuickCommandGlyph glyph) in QuickCommandGlyphs.ById)
        {
            Exception? error = Record.Exception(() => Geometry.Parse(glyph.PathData));
            Assert.True(error is null, $"{id}'s glyph path does not parse: {error?.Message}");
        }
    }

    [Theory]
    [InlineData(MenuIds.PatternEnterLeftDownwind, MenuIds.PatternEnterRightDownwind)]
    [InlineData(MenuIds.PatternEnterLeftBase, MenuIds.PatternEnterRightBase)]
    public void LeftAndRightPatternEntry_HaveDifferentGlyphs(string left, string right) =>
        Assert.NotEqual(QuickCommandGlyphs.For(left)?.PathData, QuickCommandGlyphs.For(right)?.PathData);

    /// <summary>
    /// The pattern-entry glyphs are the approved mock's (<c>docs/plans/canvases/pattern-glyph-rotation</c>) paths drawn
    /// landing west: its rounded rectangle, the side's runway arrowhead and the entry's arrow, joined by a space.
    /// </summary>
    [Theory]
    [InlineData(MenuIds.PatternEnterLeftDownwind, MockRunwayArrowLeft, "M6.35 20.65 L10.15 16.85 M10.15 16.85 h-3 M10.15 16.85 v3")]
    [InlineData(MenuIds.PatternEnterRightDownwind, MockRunwayArrowRight, "M6.35 3.35 L10.15 7.15 M10.15 7.15 h-3 M10.15 7.15 v-3")]
    [InlineData(MenuIds.PatternEnterLeftBase, MockRunwayArrowLeft, "M17.5 23 V16.6 M17.5 16.6 l-2.2 2.2 M17.5 16.6 l2.2 2.2")]
    [InlineData(MenuIds.PatternEnterRightBase, MockRunwayArrowRight, "M17.5 1 V7.4 M17.5 7.4 l-2.2 -2.2 M17.5 7.4 l2.2 -2.2")]
    [InlineData(MenuIds.PatternEnterFinal, MockRunwayArrowLeft, "M23.5 9 H19.1 M19.1 9 l2.2 -2.2 M19.1 9 l2.2 2.2")]
    public void PatternEntryGlyphs_MatchTheApprovedMock(string id, string runwayArrow, string entryArrow) =>
        Assert.Equal($"{MockRect} {runwayArrow} {entryArrow}", QuickCommandGlyphs.For(id)?.PathData);

    [AvaloniaFact]
    public void EveryPointGlyph_ParsesAsGeometry()
    {
        foreach (QuickCommandGlyph glyph in QuickCommandGlyphs.PointById.Values)
        {
            Assert.NotNull(Geometry.Parse(glyph.PathData));
        }
    }

    [Fact]
    public void NoPointGlyphKey_IsAQuickCommandGlyphKey()
    {
        List<string> shared = [.. QuickCommandGlyphs.PointById.Keys.Where(QuickCommandGlyphs.ById.ContainsKey)];
        Assert.Empty(shared);
    }

    [Fact]
    public void ForPoint_ANonPointId_Throws() => Assert.Throws<ArgumentException>(() => QuickCommandGlyphs.ForPoint(MenuIds.GroundHoldPosition));

    /// <summary>
    /// Air taxi sits where the mock puts it, after the two transponder entries that open every ground list: first after them
    /// where nothing outranks it, after the runway-bound entries where they do.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.AtParking, 6)]
    [InlineData(AircraftSituation.HoldingOnGround, 6)]
    [InlineData(AircraftSituation.HoldingShort, 9)]
    [InlineData(AircraftSituation.RolloutExit, 8)]
    public void AirTaxi_IsListedInTheFourGroundSituations(AircraftSituation situation, int index) =>
        Assert.Equal(index, Ids(situation).ToList().IndexOf(MenuIds.GroundAirTaxi));

    /// <summary>
    /// Cleared {expected approach} is listed IFR-only for an aircraft vectored or on a STAR with an EAPP: in the IFR arrival
    /// list right after Expect approach, in the IFR en-route list right after Hold.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.IfrArrival, MenuIds.ApproachExpect)]
    [InlineData(AircraftSituation.IfrEnroute, MenuIds.HoldPattern)]
    public void ClearedExpectedApproach_IsListedIfrOnlyAfterItsNeighbour(AircraftSituation situation, string neighbour)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];
        int after = entries.IndexOf(new CatalogQuickCommandEntry(neighbour, null));

        Assert.True(after >= 0, $"{situation} lists no {neighbour}");
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.ApproachClearedExpected, MenuFlightRules.IfrOnly), entries[after + 1]);
    }

    [Theory]
    [InlineData(AircraftSituation.Taxiing)]
    [InlineData(AircraftSituation.HoldingShort)]
    public void LineUpAndWait_IsListedRightAfterClearedForTakeoff(AircraftSituation situation)
    {
        List<string> ids = [.. Ids(situation)];

        Assert.Equal(ids.IndexOf(MenuIds.TowerClearedForTakeoff) + 1, ids.IndexOf(MenuIds.TowerLineUpAndWait));
    }

    public static TheoryData<AircraftSituation> AirborneSituations() =>
        [
            AircraftSituation.Taxiing,
            AircraftSituation.Departing,
            AircraftSituation.IfrEnroute,
            AircraftSituation.IfrArrival,
            AircraftSituation.VfrFlightFollowing,
            AircraftSituation.Approach,
            AircraftSituation.Holding,
            AircraftSituation.Pattern,
            AircraftSituation.Final,
            AircraftSituation.GoAround,
            AircraftSituation.VfrArrivalInbound,
            AircraftSituation.VfrDeparting,
        ];

    /// <summary>The situations whose default list carries Maintain altitude: each lists it IFR-only, Altitude… VFR-only right after.</summary>
    private static readonly AircraftSituation[] MaintainSituationList =
    [
        AircraftSituation.Departing,
        AircraftSituation.IfrEnroute,
        AircraftSituation.IfrArrival,
        AircraftSituation.VfrFlightFollowing,
        AircraftSituation.Approach,
        AircraftSituation.Holding,
        AircraftSituation.GoAround,
        AircraftSituation.VfrDeparting,
    ];

    public static TheoryData<AircraftSituation> MaintainSituations() => [.. MaintainSituationList];

    [Theory]
    [MemberData(nameof(MaintainSituations))]
    public void MaintainSituation_ListsIfrMaintain_ThenVfrAltitude(AircraftSituation situation)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];
        int maintain = entries.IndexOf(new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, MenuFlightRules.IfrOnly));

        Assert.True(maintain >= 0, $"{situation} lists no IFR-only Maintain altitude");
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.AltitudeVfr, MenuFlightRules.VfrOnly), entries[maintain + 1]);
        Assert.DoesNotContain(new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, null), entries);
    }

    /// <summary>Pattern, Final and VFR arrival inbound list no Maintain; Altitude… sits just before Land, which stays last.</summary>
    [Theory]
    [InlineData(AircraftSituation.Pattern)]
    [InlineData(AircraftSituation.Final)]
    [InlineData(AircraftSituation.VfrArrivalInbound)]
    public void NoMaintainAirborneSituation_ListsVfrAltitudeBeforeLand(AircraftSituation situation)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];

        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.AltitudeVfr, MenuFlightRules.VfrOnly), entries[^2]);
        Assert.Equal(MenuIds.GroundLandHelicopter, CatalogId(entries[^1]));
        Assert.DoesNotContain(MenuIds.AltitudeMaintain, entries.Select(CatalogId));
    }

    public static TheoryData<AircraftSituation, bool> AltitudeSituations()
    {
        var data = new TheoryData<AircraftSituation, bool>();
        foreach (AircraftSituation situation in MaintainSituationList)
        {
            data.Add(situation, true);
        }

        data.Add(AircraftSituation.Pattern, false);
        data.Add(AircraftSituation.Final, false);
        data.Add(AircraftSituation.VfrArrivalInbound, false);
        return data;
    }

    /// <summary>
    /// Through the resolver, a VFR aircraft's default list offers Altitude… and never Maintain altitude in every airborne situation;
    /// an IFR aircraft's offers Maintain altitude where the list carries it, and never Altitude….
    /// </summary>
    [Theory]
    [MemberData(nameof(AltitudeSituations))]
    public void ResolvedDefaultList_OffersAltitudeToVfr_MaintainToIfr(AircraftSituation situation, bool listsMaintain)
    {
        List<string> vfr = ResolvedIds("VFR", situation);
        List<string> ifr = ResolvedIds("IFR", situation);

        Assert.Contains(MenuIds.AltitudeVfr, vfr);
        Assert.DoesNotContain(MenuIds.AltitudeMaintain, vfr);
        Assert.Equal(listsMaintain, ifr.Contains(MenuIds.AltitudeMaintain));
        Assert.DoesNotContain(MenuIds.AltitudeVfr, ifr);
        Assert.Equal(MenuIds.GroundLandHelicopter, CatalogId(QuickCommandDefaults.For(situation)[^1]));
    }

    private static List<string> ResolvedIds(string rules, AircraftSituation situation)
    {
        var aircraft = new AircraftModel
        {
            Callsign = "TST123",
            CurrentPhase = "",
            IsOnGround = false,
            FlightRules = rules,
            Situation = situation,
        };
        var context = new MenuContext(
            new MenuClick("TST123", null, null, []),
            new MenuSession(
                "XX",
                false,
                VfrCommandsForIfr.None,
                QuickCommandDefaults.For,
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: null,
                ActivePositionCallsign: null,
                ActiveTrackFacilityId: null,
                PrimaryAirportId: null,
                Student: null
            )
        );
        QuickCommandResolution resolution = QuickCommandResolver.Resolve(aircraft, context, _ => true);
        return [.. resolution.Strip.Select(item => item.Entry.Id), .. resolution.Text.Select(entry => entry.Id)];
    }

    /// <summary>Land closes every list an airborne helicopter can be in, the air-taxiing one (Taxiing) included.</summary>
    [Theory]
    [MemberData(nameof(AirborneSituations))]
    public void LandHelicopter_ClosesEveryAirborneSituationsList(AircraftSituation situation) =>
        Assert.Equal(MenuIds.GroundLandHelicopter, Ids(situation).Last());

    [Theory]
    [InlineData(AircraftSituation.AtParking)]
    [InlineData(AircraftSituation.PushingBack)]
    [InlineData(AircraftSituation.LinedUp)]
    [InlineData(AircraftSituation.LiveTraffic)]
    public void NoGroundOrShadowList_CarriesLand(AircraftSituation situation) => Assert.DoesNotContain(MenuIds.GroundLandHelicopter, Ids(situation));

    /// <summary>Draw heading… sits right after Fly heading in the lists of an aircraft being vectored.</summary>
    [Theory]
    [InlineData(AircraftSituation.Departing)]
    [InlineData(AircraftSituation.IfrEnroute)]
    [InlineData(AircraftSituation.IfrArrival)]
    [InlineData(AircraftSituation.VfrFlightFollowing)]
    [InlineData(AircraftSituation.GoAround)]
    [InlineData(AircraftSituation.VfrDeparting)]
    public void DrawHeading_IsListedRightAfterFlyHeading(AircraftSituation situation)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];
        int fly = entries.IndexOf(new CatalogQuickCommandEntry(MenuIds.HeadingFly, null));

        Assert.True(fly >= 0, $"{situation} lists no Fly heading");
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.HeadingDraw, null), entries[fly + 1]);
    }

    /// <summary>
    /// The Radar's Draw route… sits right after Draw heading… in the lists that carry them, and only there: the Pattern and
    /// Final lists carry both rows VFR only, so an IFR aircraft in either does not get them.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.VfrFlightFollowing, null)]
    [InlineData(AircraftSituation.VfrDeparting, null)]
    [InlineData(AircraftSituation.VfrArrivalInbound, null)]
    [InlineData(AircraftSituation.Pattern, MenuFlightRules.VfrOnly)]
    [InlineData(AircraftSituation.Final, MenuFlightRules.VfrOnly)]
    public void DrawRoute_IsListedRightAfterDrawHeading_InTheVfrLists(AircraftSituation situation, MenuFlightRules? rules)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];
        int draw = entries.IndexOf(new CatalogQuickCommandEntry(MenuIds.HeadingDraw, rules));

        Assert.True(draw >= 0, $"{situation} lists no Draw heading");
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.RouteDraw, rules), entries[draw + 1]);
    }

    /// <summary>
    /// A list with no Fly heading carries Draw heading… and Draw route… just before Altitude…, which stays just before Land:
    /// VFR arrival inbound takes both under their catalog default, Pattern and Final VFR only.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.VfrArrivalInbound, null)]
    [InlineData(AircraftSituation.Pattern, MenuFlightRules.VfrOnly)]
    [InlineData(AircraftSituation.Final, MenuFlightRules.VfrOnly)]
    public void DrawHeadingAndRoute_PrecedeAltitude_WhereTheListHasNoFlyHeading(AircraftSituation situation, MenuFlightRules? rules)
    {
        List<QuickCommandEntry> entries = [.. QuickCommandDefaults.For(situation)];
        int altitude = entries.IndexOf(new CatalogQuickCommandEntry(MenuIds.AltitudeVfr, MenuFlightRules.VfrOnly));

        Assert.True(altitude >= 2, $"{situation} lists no Altitude… after two rows");
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.HeadingDraw, rules), entries[altitude - 2]);
        Assert.Equal(new CatalogQuickCommandEntry(MenuIds.RouteDraw, rules), entries[altitude - 1]);
    }

    /// <summary>An IFR airborne list does not carry the Radar's Draw route… by default.</summary>
    [Theory]
    [InlineData(AircraftSituation.Departing)]
    [InlineData(AircraftSituation.IfrEnroute)]
    [InlineData(AircraftSituation.IfrArrival)]
    [InlineData(AircraftSituation.GoAround)]
    public void DrawRoute_IsAbsent_FromTheIfrAirborneLists(AircraftSituation situation) => Assert.DoesNotContain(MenuIds.RouteDraw, Ids(situation));

    /// <summary>Draw route…'s glyph is the approved mock's (<c>docs/plans/canvases/yaat-4010-draw-route-glyph</c>, lane B), flight blue.</summary>
    [Fact]
    public void DrawRouteGlyph_MatchesTheApprovedMock()
    {
        QuickCommandGlyph glyph = Assert.IsType<QuickCommandGlyph>(QuickCommandGlyphs.For(MenuIds.RouteDraw));

        Assert.Equal(
            "M1.91 21.12L2.09 20.88 M3.38 19.31L3.57 19.08 M4.86 17.51L5.05 17.28 M6.33 15.71L6.52 15.47 M8.15 16.74L8.39 16.92"
                + " M10.01 18.14L10.25 18.32 M11.58 17.15L11.76 16.92 M13.03 15.34L13.22 15.1"
                + " M14.5 13.5L15.42 9.75L20.16 5.01L22.99 7.84L18.25 12.58z",
            glyph.PathData
        );
        Assert.Equal(QuickCommandGlyphFamily.Flight, glyph.Family);
    }

    /// <summary>Draw heading…'s glyph is the approved mock's (<c>docs/plans/canvases/yaat-3863</c>, lane A1), flight blue.</summary>
    [Fact]
    public void DrawHeadingGlyph_MatchesTheApprovedMock()
    {
        QuickCommandGlyph glyph = Assert.IsType<QuickCommandGlyph>(QuickCommandGlyphs.For(MenuIds.HeadingDraw));

        Assert.Equal(
            "M5.50 13.50L5.50 21.50 M1.50 18.50L5.50 16.30L9.50 18.50 M3.70 21.50L7.30 21.50 M5.5 10.5A5 5 0 0 1 14 7L20.5 13.5 M20.5 9v4.5H16",
            glyph.PathData
        );
        Assert.Equal(QuickCommandGlyphFamily.Flight, glyph.Family);
    }

    /// <summary>The glyphs are the mocks' paths: the Air taxi glyph, and Land's with the down arrow in place of the side arrow.</summary>
    [Fact]
    public void HelicopterGlyphs_MatchTheMocks()
    {
        const string Helicopter = "M3 4.5h14 M10 4.5v3 M5.5 11.5a4.5 3.5 0 1 0 9 0a4.5 3.5 0 1 0-9 0 M8 15v3 M12 15v3 M5.5 18h9";
        Assert.Equal($"{Helicopter} M16 11.5h5.5 M19 9l2.5 2.5L19 14", QuickCommandGlyphs.For(MenuIds.GroundAirTaxi)?.PathData);
        Assert.Equal($"{Helicopter} M19.5 8v10 M17 15.5l2.5 2.5 2.5-2.5", QuickCommandGlyphs.For(MenuIds.GroundLandHelicopter)?.PathData);
        Assert.Equal(QuickCommandGlyphFamily.Ground, QuickCommandGlyphs.For(MenuIds.GroundAirTaxi)?.Family);
        Assert.Equal(QuickCommandGlyphFamily.Ground, QuickCommandGlyphs.For(MenuIds.GroundLandHelicopter)?.Family);
    }

    /// <summary>
    /// The approach verbs' glyphs are the approved mock's (<c>docs/plans/canvases/yaat-569-x3b-verbs</c>, lane B): one per
    /// family, flight blue, the force pair their base glyph with the force mark.
    /// </summary>
    [Theory]
    [InlineData(MenuIds.ApproachCleared, ClearedApproachPath, false)]
    [InlineData(MenuIds.ApproachClearedExpected, ClearedApproachPath, false)]
    [InlineData(MenuIds.ApproachJoin, JoinApproachPath, false)]
    [InlineData(MenuIds.ApproachClearedStraightIn, StraightInPath, false)]
    [InlineData(MenuIds.ApproachJoinStraightIn, StraightInPath, false)]
    [InlineData(MenuIds.ApproachClearedForce, ClearedApproachPath, true)]
    [InlineData(MenuIds.ApproachJoinForce, JoinApproachPath, true)]
    [InlineData(MenuIds.ApproachJoinFinalCourse, JoinFinalCoursePath, false)]
    [InlineData(MenuIds.ProceduresPtac, ClearedApproachPath, false)]
    public void ApproachVerbGlyphs_MatchTheApprovedMock(string id, string path, bool forceMark)
    {
        QuickCommandGlyph glyph = Assert.IsType<QuickCommandGlyph>(QuickCommandGlyphs.For(id));
        Assert.Equal(path, glyph.PathData);
        Assert.Equal(QuickCommandGlyphFamily.Flight, glyph.Family);
        Assert.Equal(forceMark, glyph.HasForceMark);
    }

    /// <summary>A force-marked glyph draws its path, then the amber disc and the "!" over its lower right; another draws its path alone.</summary>
    [AvaloniaFact]
    public void ForceMarkedGlyph_DrawsTheAmberDiscOverItsPath()
    {
        Viewbox forcedIcon = QuickCommandStrip.GlyphIcon(QuickCommandGlyphs.For(MenuIds.ApproachClearedForce)!);
        Canvas forced = Assert.IsType<Canvas>(forcedIcon.Child);
        Canvas plain = Assert.IsType<Canvas>(QuickCommandStrip.GlyphIcon(QuickCommandGlyphs.For(MenuIds.ApproachCleared)!).Child);

        Assert.Single(plain.Children);
        Assert.Equal(3, forced.Children.Count);
        Ellipse disc = Assert.IsType<Ellipse>(forced.Children[1]);
        // The disc's fill is a themed brush, resolved once the icon is in a tree.
        var window = new Window { Content = forcedIcon };
        window.Show();
        Assert.True(Application.Current!.TryGetResource(ThemeKeys.Warning, Application.Current.ActualThemeVariant, out object? warning));
        Assert.Equal(
            Assert.IsType<ISolidColorBrush>(warning, exactMatch: false).Color,
            Assert.IsType<ISolidColorBrush>(disc.Fill, exactMatch: false).Color
        );
        Assert.IsType<Avalonia.Controls.Shapes.Path>(forced.Children[2]);
        window.Close();
    }
}
