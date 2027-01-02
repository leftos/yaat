using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Situation;

namespace Yaat.Client.Tests;

/// <summary>
/// Pins the preferences migrations of the stored quick-command lists: Accept handoff, Cancel handoff and Acknowledge
/// pointout are inserted once into every stored list but Live traffic's, after Squawk assigned code (else Squawk normal,
/// else first), and never twice; Altitude… follows at version 3; Ident follows the squawk rows in an airborne list at
/// version 5; at version 6 the retired EuroScope-mode preference becomes the EuroScope profile of each position type
/// without a hand pick; at version 9 the ground lists gain Push back past…; at version 10 a VFR flight following list trades
/// Expect approach for the five pattern entries; at version 11 the lists with the Track rows gain Hand off to the student; at
/// version 12 a taxiing list gains Line up and wait.
/// Tests share the per-process preferences.json as <see cref="QuickCommandStorageTests"/> does,
/// writing a file at a version below the current one, and each test resets every stored list when it ends.
/// </summary>
public sealed class QuickCommandMigrationTests : IDisposable
{
    private static readonly string PreferencesPath = YaatPaths.Combine("preferences.json");

    private static readonly QuickCommandEntry SquawkAssigned = Catalog(MenuIds.SquawkAssigned);
    private static readonly QuickCommandEntry SquawkNormal = Catalog(MenuIds.SquawkNormal);
    private static readonly QuickCommandEntry HoldPosition = Catalog(MenuIds.GroundHoldPosition);
    private static readonly QuickCommandEntry PushBackPast = Catalog(MenuIds.GroundPushPast);
    private static readonly QuickCommandEntry Accept = Catalog(MenuIds.TrackAcceptHandoff);
    private static readonly QuickCommandEntry Cancel = Catalog(MenuIds.TrackCancelHandoff);
    private static readonly QuickCommandEntry Acknowledge = Catalog(MenuIds.TrackAcknowledgePointout);
    private static readonly QuickCommandEntry IfrMaintain = new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, MenuFlightRules.IfrOnly);
    private static readonly QuickCommandEntry VfrAltitude = new CatalogQuickCommandEntry(MenuIds.AltitudeVfr, MenuFlightRules.VfrOnly);
    private static readonly QuickCommandEntry HeadingFly = Catalog(MenuIds.HeadingFly);
    private static readonly QuickCommandEntry DrawHeading = Catalog(MenuIds.HeadingDraw);
    private static readonly QuickCommandEntry DrawRoute = Catalog(MenuIds.RouteDraw);
    private static readonly QuickCommandEntry DrawHeadingVfr = new CatalogQuickCommandEntry(MenuIds.HeadingDraw, MenuFlightRules.VfrOnly);
    private static readonly QuickCommandEntry DrawRouteVfr = new CatalogQuickCommandEntry(MenuIds.RouteDraw, MenuFlightRules.VfrOnly);
    private static readonly string VfrAltitudeJson = $$"""{ "kind": "catalog", "catalogId": "{{MenuIds.AltitudeVfr}}", "flightRules": "VfrOnly" }""";

    public void Dispose() => ClearStoredQuickCommandLists();

    [Fact]
    public void StoredCustomList_GainsTheThreeRowsAfterSquawkAssigned()
    {
        InjectVersion1Lists($$"""{ "Taxiing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Accept, Cancel, Acknowledge, HandOff, HoldPosition, PushBackPast, LineUp],
            prefs.GetQuickCommandList(AircraftSituation.Taxiing)
        );
        Assert.Equal(UserPreferences.CurrentPreferencesVersion, StoredVersion());
    }

    [Fact]
    public void Reload_DoesNotInsertTheRowsTwice()
    {
        InjectVersion1Lists($$"""{ "Taxiing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }""");
        _ = new UserPreferences();

        var reloaded = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Accept, Cancel, Acknowledge, HandOff, HoldPosition, PushBackPast, LineUp],
            reloaded.GetQuickCommandList(AircraftSituation.Taxiing)
        );
    }

    [Fact]
    public void StoredListWithoutSquawkAssigned_GetsTheRowsAfterSquawkNormalOrFirst()
    {
        InjectVersion1Lists(
            $$"""
            {
              "Taxiing": [ {{Json(MenuIds.SquawkNormal)}}, {{Json(MenuIds.GroundHoldPosition)}} ],
              "Final": [ {{Json(MenuIds.TowerGoAround)}} ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkNormal, Accept, Cancel, Acknowledge, HandOff, HoldPosition, PushBackPast, LineUp],
            prefs.GetQuickCommandList(AircraftSituation.Taxiing)
        );
        Assert.Equal(
            [
                Accept,
                Cancel,
                Acknowledge,
                HandOff,
                Catalog(MenuIds.TowerGoAround),
                DrawHeadingVfr,
                DrawRouteVfr,
                VfrAltitude,
                Catalog(MenuIds.SquawkIdent),
            ],
            prefs.GetQuickCommandList(AircraftSituation.Final)
        );
    }

    // --- v2 → v3: Altitude… for VFR aircraft -------------------------------------------------------

    [Fact]
    public void V2StoredMaintain_BecomesIfrOnly_WithAltitudeAfterIt()
    {
        InjectLists(
            2,
            $$"""{ "Departing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.AltitudeMaintain)}}, {{Json(MenuIds.HeadingFly)}} ] }"""
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Catalog(MenuIds.SquawkIdent), HandOff, IfrMaintain, VfrAltitude, Catalog(MenuIds.HeadingFly)],
            prefs.GetQuickCommandList(AircraftSituation.Departing)
        );
        Assert.Equal(UserPreferences.CurrentPreferencesVersion, StoredVersion());
    }

    /// <summary>A list already holding Altitude… gains no second one; Ident goes last, the list holding no squawk row.</summary>
    [Fact]
    public void V2StoredListAlreadyHoldingAltitude_KeepsItOnce()
    {
        InjectLists(2, $$"""{ "Departing": [ {{Json(MenuIds.AltitudeMaintain)}}, {{Json(MenuIds.AltitudeVfr)}}, {{Json(MenuIds.HeadingFly)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [Catalog(MenuIds.AltitudeMaintain), Catalog(MenuIds.AltitudeVfr), Catalog(MenuIds.HeadingFly), Catalog(MenuIds.SquawkIdent), HandOff],
            prefs.GetQuickCommandList(AircraftSituation.Departing)
        );
    }

    /// <summary>A stored Pattern list gains Altitude… before Land; a stored Final list with no Land gains it at the end.</summary>
    [Fact]
    public void V2StoredPatternList_GainsAltitudeBeforeLand_FinalWithoutLandAtTheEnd()
    {
        InjectLists(
            2,
            $$"""
            {
              "Pattern": [ {{Json(MenuIds.TowerClearedToLand)}}, {{Json(MenuIds.GroundLandHelicopter)}} ],
              "Final": [ {{Json(MenuIds.TowerGoAround)}} ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [
                Catalog(MenuIds.TowerClearedToLand),
                DrawHeadingVfr,
                DrawRouteVfr,
                VfrAltitude,
                Catalog(MenuIds.GroundLandHelicopter),
                Catalog(MenuIds.SquawkIdent),
                HandOff,
            ],
            prefs.GetQuickCommandList(AircraftSituation.Pattern)
        );
        Assert.Equal(
            [Catalog(MenuIds.TowerGoAround), DrawHeadingVfr, DrawRouteVfr, VfrAltitude, Catalog(MenuIds.SquawkIdent), HandOff],
            prefs.GetQuickCommandList(AircraftSituation.Final)
        );
    }

    /// <summary>A Maintain altitude the user restricted to VFR keeps its override, and the list gains no Altitude… after it.</summary>
    [Fact]
    public void V2StoredVfrOnlyMaintain_IsLeftAlone()
    {
        InjectLists(
            2,
            $$"""
            {
              "Departing": [
                {{Json(MenuIds.SquawkAssigned)}},
                { "kind": "catalog", "catalogId": "{{MenuIds.AltitudeMaintain}}", "flightRules": "VfrOnly" }
              ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Catalog(MenuIds.SquawkIdent), HandOff, new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, MenuFlightRules.VfrOnly)],
            prefs.GetQuickCommandList(AircraftSituation.Departing)
        );
    }

    [Fact]
    public void V2StoredVfrArrivalInboundList_GainsAltitudeBeforeLand()
    {
        InjectLists(2, $$"""{ "VfrArrivalInbound": [ {{Json(MenuIds.PatternFollow)}}, {{Json(MenuIds.GroundLandHelicopter)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [
                Catalog(MenuIds.PatternFollow),
                DrawHeading,
                DrawRoute,
                VfrAltitude,
                Catalog(MenuIds.GroundLandHelicopter),
                Catalog(MenuIds.SquawkIdent),
                HandOff,
            ],
            prefs.GetQuickCommandList(AircraftSituation.VfrArrivalInbound)
        );
    }

    [Fact]
    public void V2StoredListMadeDefault_IsNoLongerStored()
    {
        string[] oldDefault =
        [
            .. QuickCommandDefaults
                .For(AircraftSituation.Departing)
                .Where(entry => entry != VfrAltitude)
                .Select(entry => (CatalogQuickCommandEntry)entry)
                .Select(entry =>
                    (entry.CatalogId == MenuIds.AltitudeMaintain) || (entry.FlightRules is null)
                        ? Json(entry.CatalogId)
                        : $$"""{ "kind": "catalog", "catalogId": "{{entry.CatalogId}}", "flightRules": "{{entry.FlightRules}}" }"""
                ),
        ];
        InjectLists(2, $$"""{ "Departing": [ {{string.Join(", ", oldDefault)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(QuickCommandDefaults.For(AircraftSituation.Departing), prefs.GetQuickCommandList(AircraftSituation.Departing));
        Assert.Empty(prefs.QuickCommandOverrides);
        Assert.Empty(StoredSituationNames());
    }

    [Fact]
    public void V2LiveTrafficStoredList_IsLeftAlone()
    {
        InjectLists(2, $$"""{ "LiveTraffic": [ {{Json(MenuIds.LiveTrafficAssume)}}, {{Json(MenuIds.AltitudeMaintain)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [Catalog(MenuIds.LiveTrafficAssume), Catalog(MenuIds.AltitudeMaintain)],
            prefs.GetQuickCommandList(AircraftSituation.LiveTraffic)
        );
    }

    // --- v4 → v5: Ident for an aircraft no position tracks -----------------------------------------

    [Fact]
    public void V4StoredIfrEnrouteList_GainsIdentAfterItsSquawkRows()
    {
        InjectLists(4, $$"""{ "IfrEnroute": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.HeadingFly)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Catalog(MenuIds.SquawkIdent), HandOff, Catalog(MenuIds.HeadingFly)],
            prefs.GetQuickCommandList(AircraftSituation.IfrEnroute)
        );
        Assert.Equal(UserPreferences.CurrentPreferencesVersion, StoredVersion());
    }

    [Fact]
    public void V4StoredListAlreadyHoldingIdent_IsUntouched()
    {
        InjectLists(4, $$"""{ "IfrEnroute": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.SquawkIdent)}}, {{Json(MenuIds.HeadingFly)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Catalog(MenuIds.SquawkIdent), HandOff, Catalog(MenuIds.HeadingFly)],
            prefs.GetQuickCommandList(AircraftSituation.IfrEnroute)
        );
    }

    // --- v7 → v8: the Radar's Draw route in the VFR lists -----------------------------------------

    /// <summary>
    /// Each stored VFR list gains the rows its default gained, where the default has them: VFR flight following gains Draw
    /// route after Draw heading; VFR departure gains both after Fly heading; Pattern gains both, VFR only, just before
    /// Altitude…. An IFR list is untouched.
    /// </summary>
    [Fact]
    public void V7StoredVfrLists_GainDrawRoute_AtTheirDefaultsPlace()
    {
        InjectLists(
            7,
            $$"""
            {
              "VfrFlightFollowing": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.HeadingDraw)}}, {{Json(MenuIds.NavigationDirectTo)}} ],
              "VfrDeparting": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.NavigationOnCourse)}} ],
              "Pattern": [ {{Json(MenuIds.TowerClearedToLand)}}, {{VfrAltitudeJson}}, {{Json(MenuIds.GroundLandHelicopter)}} ],
              "IfrEnroute": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.HeadingDraw)}} ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [HeadingFly, DrawHeading, DrawRoute, Catalog(MenuIds.NavigationDirectTo), .. PatternEntries, HandOff],
            prefs.GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );
        Assert.Equal(
            [HeadingFly, DrawHeading, DrawRoute, Catalog(MenuIds.NavigationOnCourse), HandOff],
            prefs.GetQuickCommandList(AircraftSituation.VfrDeparting)
        );
        Assert.Equal(
            [Catalog(MenuIds.TowerClearedToLand), DrawHeadingVfr, DrawRouteVfr, VfrAltitude, Catalog(MenuIds.GroundLandHelicopter), HandOff],
            prefs.GetQuickCommandList(AircraftSituation.Pattern)
        );
        Assert.Equal([HeadingFly, DrawHeading, HandOff], prefs.GetQuickCommandList(AircraftSituation.IfrEnroute));
        Assert.Equal(12, UserPreferences.CurrentPreferencesVersion);
        Assert.Equal(12, StoredVersion());
    }

    /// <summary>
    /// A VFR list that already holds Draw route… gains no second one: flight following, whose default gained only Draw route,
    /// gains only version 10's pattern entries; Final gains Draw heading, VFR only, just before it; a stored Pattern list gains both VFR only rows.
    /// </summary>
    [Fact]
    public void V7StoredListAlreadyHoldingDrawRoute_GainsNoSecond()
    {
        InjectLists(
            7,
            $$"""
            {
              "VfrFlightFollowing": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.RouteDraw)}} ],
              "Final": [ {{Json(MenuIds.RouteDraw)}}, {{VfrAltitudeJson}} ],
              "Pattern": [ {{VfrAltitudeJson}} ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal([HeadingFly, DrawRoute, .. PatternEntries, HandOff], prefs.GetQuickCommandList(AircraftSituation.VfrFlightFollowing));
        Assert.Equal([DrawHeadingVfr, DrawRoute, VfrAltitude, HandOff], prefs.GetQuickCommandList(AircraftSituation.Final));
        Assert.Equal([DrawHeadingVfr, DrawRouteVfr, VfrAltitude, HandOff], prefs.GetQuickCommandList(AircraftSituation.Pattern));
    }

    /// <summary>A VFR flight following list with no Draw heading gains Draw route… after Fly heading.</summary>
    [Fact]
    public void V7StoredFlightFollowingWithoutDrawHeading_GainsDrawRouteAfterFlyHeading()
    {
        InjectLists(7, $$"""{ "VfrFlightFollowing": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.NavigationDirectTo)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [HeadingFly, DrawRoute, Catalog(MenuIds.NavigationDirectTo), .. PatternEntries, HandOff],
            prefs.GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );
    }

    // --- v8 → v9: Push back past… in the ground lists ---------------------------------------------

    /// <summary>
    /// Each stored list of a situation an aircraft stands on a taxiway in gains Push back past… after its last taxi entry, Land
    /// aside, or last with none; another list is untouched, and a second load adds nothing.
    /// </summary>
    [Fact]
    public void StoredGroundLists_GainPushBackPast_AtVersion9()
    {
        InjectLists(
            8,
            $$"""
            {
              "HoldingOnGround": [ {{Json(MenuIds.GroundHoldPosition)}}, {{Json(MenuIds.GroundFollow)}}, {{Json(MenuIds.SquawkAssigned)}} ],
              "Taxiing": [ {{Json(MenuIds.GroundHoldPosition)}}, {{Json(MenuIds.TowerCancelTakeoff)}}, {{Json(MenuIds.GroundLandHelicopter)}} ],
              "HoldingShort": [ {{Json(MenuIds.TowerLineUpAndWait)}} ],
              "LinedUp": [ {{Json(MenuIds.GroundDrawTaxiRoute)}} ]
            }
            """
        );

        for (int load = 0; load < 2; load++)
        {
            var prefs = new UserPreferences();

            Assert.Equal(
                [HoldPosition, Catalog(MenuIds.GroundFollow), PushBackPast, SquawkAssigned, HandOff],
                prefs.GetQuickCommandList(AircraftSituation.HoldingOnGround)
            );
            Assert.Equal(
                [HoldPosition, PushBackPast, Catalog(MenuIds.TowerCancelTakeoff), Catalog(MenuIds.GroundLandHelicopter), HandOff, LineUp],
                prefs.GetQuickCommandList(AircraftSituation.Taxiing)
            );
            Assert.Equal([Catalog(MenuIds.TowerLineUpAndWait), PushBackPast, HandOff], prefs.GetQuickCommandList(AircraftSituation.HoldingShort));
            Assert.Equal([Catalog(MenuIds.GroundDrawTaxiRoute), HandOff], prefs.GetQuickCommandList(AircraftSituation.LinedUp));
            Assert.Equal(12, StoredVersion());
        }
    }

    [Fact]
    public void V8StoredListAlreadyHoldingPushBackPast_GainsNoSecond()
    {
        InjectLists(8, $$"""{ "Taxiing": [ {{Json(MenuIds.GroundPushPast)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }""");

        Assert.Equal([PushBackPast, HoldPosition, HandOff, LineUp], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
    }

    [Fact]
    public void PushBackPastRemovedAtVersion9_StaysRemoved()
    {
        InjectLists(8, $$"""{ "Taxiing": [ {{Json(MenuIds.GroundHoldPosition)}} ] }""");
        var migrated = new UserPreferences();
        Assert.Equal([HoldPosition, PushBackPast, HandOff, LineUp], migrated.GetQuickCommandList(AircraftSituation.Taxiing));
        migrated.SetQuickCommandList(AircraftSituation.Taxiing, [HoldPosition]);

        Assert.Equal([HoldPosition], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
    }

    // --- v5 → v6: the EuroScope-mode preference becomes the EuroScope profile ---------------------------

    /// <summary>
    /// An old file with EuroScope mode on gets the EuroScope profile for each type the classifier gives and for a room with
    /// none, a hand pick overwritten; DEL and DEP are never a room's type, so they get no entry.
    /// </summary>
    [Fact]
    public void V5EuroScopeModeOn_PicksTheEuroScopeProfile_ForEveryType_OverwritingAHandPick()
    {
        InjectEuroScopeMode(5, true, new JsonObject { ["APP"] = "eram" });
        try
        {
            var prefs = new UserPreferences();

            // The v7 step then makes each EuroScope pick the STARS profile with the EuroScope datablock.
            Assert.Equal([null, "stars", "stars", "stars", null, "stars", "stars"], ScopeProfileTypes.Select(prefs.GetScopeProfileOverride));
            Assert.Equal(
                [null, "euroscope", "euroscope", "euroscope", null, "euroscope", "euroscope"],
                ScopeProfileTypes.Select(prefs.GetScopeDatablockOverride)
            );
            JsonObject saved = JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject();
            Assert.False(saved.ContainsKey("euroScopeMode"));
            Assert.Equal(12, StoredVersion());
            Assert.Equal(UserPreferences.CurrentPreferencesVersion, StoredVersion());
        }
        finally
        {
            ClearScopeProfileOverrides();
        }
    }

    /// <summary>A forced second v6 run with EuroScope mode re-armed overwrites a hand pick made after the first.</summary>
    [Fact]
    public void V6MigrationRerun_OverwritesAHandPick()
    {
        InjectEuroScopeMode(5, true, []);
        try
        {
            new UserPreferences().SetScopeProfileOverride("TWR", "stars");
            JsonObject root = JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject();
            root["euroScopeMode"] = true;
            root["preferencesVersion"] = 5;
            File.WriteAllText(PreferencesPath, root.ToJsonString());

            var prefs = new UserPreferences();

            Assert.Equal([null, "stars", "stars", "stars", null, "stars", "stars"], ScopeProfileTypes.Select(prefs.GetScopeProfileOverride));
            Assert.Equal(
                [null, "euroscope", "euroscope", "euroscope", null, "euroscope", "euroscope"],
                ScopeProfileTypes.Select(prefs.GetScopeDatablockOverride)
            );
            Assert.False(JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject().ContainsKey("euroScopeMode"));
        }
        finally
        {
            ClearScopeProfileOverrides();
        }
    }

    [Fact]
    public void V5EuroScopeModeOff_AddsNoProfilePick()
    {
        InjectEuroScopeMode(5, false, []);
        try
        {
            var prefs = new UserPreferences();

            Assert.All(ScopeProfileTypes, type => Assert.Null(prefs.GetScopeProfileOverride(type)));
            Assert.False(JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject().ContainsKey("euroScopeMode"));
            Assert.Equal(12, StoredVersion());
        }
        finally
        {
            ClearScopeProfileOverrides();
        }
    }

    [Fact]
    public void V1File_RunsBothMigrations()
    {
        InjectVersion1Lists($$"""{ "Departing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.AltitudeMaintain)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(
            [SquawkAssigned, Catalog(MenuIds.SquawkIdent), Accept, Cancel, Acknowledge, HandOff, IfrMaintain, VfrAltitude],
            prefs.GetQuickCommandList(AircraftSituation.Departing)
        );
    }

    [Fact]
    public void StoredListAlreadyHoldingARow_GainsOnlyTheMissingRows()
    {
        InjectVersion1Lists(
            $$"""
            {
              "Taxiing": [
                {{Json(MenuIds.SquawkAssigned)}},
                {{Json(MenuIds.GroundHoldPosition)}},
                { "kind": "catalog", "catalogId": "{{MenuIds.TrackCancelHandoff}}", "flightRules": "VfrOnly" }
              ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal(
            [
                SquawkAssigned,
                Accept,
                Acknowledge,
                HoldPosition,
                PushBackPast,
                new CatalogQuickCommandEntry(MenuIds.TrackCancelHandoff, MenuFlightRules.VfrOnly),
                HandOff,
                LineUp,
            ],
            prefs.GetQuickCommandList(AircraftSituation.Taxiing)
        );
    }

    [Fact]
    public void StoredListEqualToTheNewDefault_IsNoLongerStored()
    {
        string[] oldDefault =
        [
            .. QuickCommandDefaults
                .For(AircraftSituation.Taxiing)
                .Where(entry => (entry != Accept) && (entry != Cancel) && (entry != Acknowledge))
                .Select(entry => Json(((CatalogQuickCommandEntry)entry).CatalogId)),
        ];
        InjectVersion1Lists($$"""{ "Taxiing": [ {{string.Join(", ", oldDefault)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(QuickCommandDefaults.For(AircraftSituation.Taxiing), prefs.GetQuickCommandList(AircraftSituation.Taxiing));
        Assert.Empty(prefs.QuickCommandOverrides);
        Assert.Empty(StoredSituationNames());
    }

    [Fact]
    public void DefaultOnlyFile_IsUnaffected()
    {
        InjectVersion1Lists("{}");

        var prefs = new UserPreferences();

        Assert.Empty(prefs.QuickCommandOverrides);
        Assert.All(QuickCommandDefaults.Lists, pair => Assert.Equal(pair.Value, prefs.GetQuickCommandList(pair.Key)));
        Assert.Empty(StoredSituationNames());
    }

    [Fact]
    public void LiveTrafficStoredList_IsLeftAlone()
    {
        InjectVersion1Lists($$"""{ "LiveTraffic": [ {{Json(MenuIds.LiveTrafficAssume)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal([Catalog(MenuIds.LiveTrafficAssume)], prefs.GetQuickCommandList(AircraftSituation.LiveTraffic));
    }

    [Fact]
    public void FreshFile_StartsAtTheCurrentVersionWithNoMigration()
    {
        File.Delete(PreferencesPath);
        new UserPreferences().SetQuickCommandList(AircraftSituation.Taxiing, [SquawkAssigned, HoldPosition]);

        var reloaded = new UserPreferences();

        Assert.Equal(UserPreferences.CurrentPreferencesVersion, StoredVersion());
        Assert.Equal([SquawkAssigned, HoldPosition], reloaded.GetQuickCommandList(AircraftSituation.Taxiing));
    }

    [Fact]
    public void ARemovedRow_StaysRemoved()
    {
        InjectVersion1Lists($$"""{ "Taxiing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }""");
        new UserPreferences().SetQuickCommandList(AircraftSituation.Taxiing, [SquawkAssigned, Accept, HoldPosition]);

        var reloaded = new UserPreferences();

        Assert.Equal([SquawkAssigned, Accept, HoldPosition], reloaded.GetQuickCommandList(AircraftSituation.Taxiing));
    }

    /// <summary>The position types the v6 migration gives the EuroScope profile.</summary>
    private static readonly string?[] ScopeProfileTypes = ["DEL", "GND", "TWR", "APP", "DEP", "CTR", null];

    /// <summary>
    /// Writes the retired <c>euroScopeMode</c> as <paramref name="on"/> and <paramref name="picks"/> as the hand-picked Scope
    /// profiles at preferences version <paramref name="version"/>.
    /// </summary>
    private static void InjectEuroScopeMode(int version, bool on, JsonObject picks)
    {
        JsonObject root = File.Exists(PreferencesPath) ? JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject() : [];
        root["euroScopeMode"] = on;
        root["scopeProfileByPositionType"] = picks;
        root["preferencesVersion"] = version;
        Directory.CreateDirectory(YaatPaths.AppDataRoot);
        File.WriteAllText(PreferencesPath, root.ToJsonString());
    }

    /// <summary>Drops every hand-picked Scope profile from the shared preferences.json.</summary>
    private static void ClearScopeProfileOverrides()
    {
        var prefs = new UserPreferences();
        foreach (string? type in ScopeProfileTypes)
        {
            prefs.ClearScopeProfileOverride(type);
            prefs.ClearScopeDatablockOverride(type);
        }
    }

    // --- v9 → v10: the pattern entries in place of Expect approach in VFR flight following -----------

    private static readonly QuickCommandEntry[] PatternEntries =
    [
        Catalog(MenuIds.PatternEnterLeftDownwind),
        Catalog(MenuIds.PatternEnterRightDownwind),
        Catalog(MenuIds.PatternEnterLeftBase),
        Catalog(MenuIds.PatternEnterRightBase),
        Catalog(MenuIds.PatternEnterFinal),
    ];

    /// <summary>
    /// A stored VFR flight following list loses Expect approach and gains the five pattern entries after Direct to…, as the
    /// default has them; an IFR arrival list keeps its Expect approach. A second load changes nothing.
    /// </summary>
    [Fact]
    public void V9StoredFlightFollowing_TradesExpectApproachForThePatternEntries()
    {
        InjectLists(
            9,
            $$"""
            {
              "VfrFlightFollowing": [
                {{Json(MenuIds.ApproachExpect)}}, {{Json(MenuIds.NavigationDirectTo)}}, {{Json(MenuIds.GroundLandHelicopter)}}
              ],
              "IfrArrival": [ {{Json(MenuIds.ApproachExpect)}}, {{Json(MenuIds.HeadingFly)}} ]
            }
            """
        );
        QuickCommandEntry[] expected = [Catalog(MenuIds.NavigationDirectTo), .. PatternEntries, Catalog(MenuIds.GroundLandHelicopter), HandOff];

        Assert.Equal(expected, new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing));
        var reloaded = new UserPreferences();
        Assert.Equal(expected, reloaded.GetQuickCommandList(AircraftSituation.VfrFlightFollowing));
        Assert.Equal([Catalog(MenuIds.ApproachExpect), HeadingFly, HandOff], reloaded.GetQuickCommandList(AircraftSituation.IfrArrival));
        Assert.Equal(12, StoredVersion());
    }

    /// <summary>With no Direct to… the pattern entries go before Land, which closes the list; with neither, last.</summary>
    [Fact]
    public void V9StoredFlightFollowingWithoutDirectTo_GainsThePatternEntriesBeforeLand_ElseLast()
    {
        InjectLists(9, $$"""{ "VfrFlightFollowing": [ {{Json(MenuIds.HeadingFly)}}, {{Json(MenuIds.GroundLandHelicopter)}} ] }""");
        Assert.Equal(
            [HeadingFly, .. PatternEntries, Catalog(MenuIds.GroundLandHelicopter), HandOff],
            new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );

        InjectLists(9, $$"""{ "VfrFlightFollowing": [ {{Json(MenuIds.HeadingFly)}} ] }""");
        Assert.Equal([HeadingFly, .. PatternEntries, HandOff], new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing));
    }

    /// <summary>An Expect approach the user set flight rules on is their own row: it stays, beside the pattern entries.</summary>
    [Fact]
    public void V9StoredExpectApproachWithFlightRules_Stays()
    {
        string own = $$"""{ "kind": "catalog", "catalogId": "{{MenuIds.ApproachExpect}}", "flightRules": "VfrOnly" }""";
        InjectLists(9, $$"""{ "VfrFlightFollowing": [ {{Json(MenuIds.NavigationDirectTo)}}, {{own}} ] }""");

        Assert.Equal(
            [
                Catalog(MenuIds.NavigationDirectTo),
                .. PatternEntries,
                new CatalogQuickCommandEntry(MenuIds.ApproachExpect, MenuFlightRules.VfrOnly),
                HandOff,
            ],
            new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );
    }

    /// <summary>A list whose user already picked a pattern entry gains no other; it still loses Expect approach.</summary>
    [Fact]
    public void V9StoredListHoldingAPatternEntry_OnlyLosesExpectApproach()
    {
        InjectLists(
            9,
            $$"""
            {
              "VfrFlightFollowing": [
                {{Json(MenuIds.PatternEnterFinal)}}, {{Json(MenuIds.NavigationDirectTo)}}, {{Json(MenuIds.ApproachExpect)}}
              ]
            }
            """
        );

        Assert.Equal(
            [Catalog(MenuIds.PatternEnterFinal), Catalog(MenuIds.NavigationDirectTo), HandOff],
            new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );
    }

    [Fact]
    public void V11StoredFlightFollowing_IsUntouched()
    {
        InjectLists(11, $$"""{ "VfrFlightFollowing": [ {{Json(MenuIds.NavigationDirectTo)}}, {{Json(MenuIds.ApproachExpect)}} ] }""");

        Assert.Equal(
            [Catalog(MenuIds.NavigationDirectTo), Catalog(MenuIds.ApproachExpect)],
            new UserPreferences().GetQuickCommandList(AircraftSituation.VfrFlightFollowing)
        );
    }

    private static CatalogQuickCommandEntry Catalog(string id) => new(id, null);

    // --- v10 → v11: Hand off to the student in the stored lists with the Track rows --------------

    private static readonly QuickCommandEntry HandOff = Catalog(MenuIds.TrackHandoffToStudent);

    /// <summary>The row goes after the last Track row the list holds, and a second load adds no second one.</summary>
    [Fact]
    public void V10StoredListWithTrackRows_GainsTheRowAfterTheLastOfThem()
    {
        InjectLists(
            10,
            $$"""
            { "Taxiing": [ {{Json(MenuIds.TrackAcceptHandoff)}}, {{Json(MenuIds.TrackCancelHandoff)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }
            """
        );

        Assert.Equal([Accept, Cancel, HandOff, HoldPosition, LineUp], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
        Assert.Equal([Accept, Cancel, HandOff, HoldPosition, LineUp], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
        Assert.Equal(12, StoredVersion());
    }

    /// <summary>With no Track row, it goes after the squawk and Ident rows, else last.</summary>
    [Fact]
    public void V10StoredListWithoutTrackRows_GainsTheRowAfterTheSquawkRowsElseLast()
    {
        InjectLists(
            10,
            $$"""
            {
              "IfrEnroute": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.SquawkIdent)}}, {{Json(MenuIds.HeadingFly)}} ],
              "Taxiing": [ {{Json(MenuIds.GroundHoldPosition)}} ]
            }
            """
        );

        var prefs = new UserPreferences();

        Assert.Equal([SquawkAssigned, Catalog(MenuIds.SquawkIdent), HandOff, HeadingFly], prefs.GetQuickCommandList(AircraftSituation.IfrEnroute));
        Assert.Equal([HoldPosition, HandOff, LineUp], prefs.GetQuickCommandList(AircraftSituation.Taxiing));
    }

    [Fact]
    public void V10StoredListHoldingTheRow_IsLeftAlone()
    {
        InjectLists(10, $$"""{ "Taxiing": [ {{Json(MenuIds.TrackHandoffToStudent)}}, {{Json(MenuIds.TrackAcceptHandoff)}} ] }""");

        Assert.Equal([HandOff, Accept, LineUp], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
    }

    /// <summary>A stored list that is the old default becomes the default, and stops being stored.</summary>
    [Fact]
    public void V10StoredListEqualToTheOldDefault_FollowsTheDefaultAgain()
    {
        IEnumerable<string> oldDefault = QuickCommandDefaults
            .For(AircraftSituation.RolloutExit)
            .Cast<CatalogQuickCommandEntry>()
            .Where(entry => entry.CatalogId != MenuIds.TrackHandoffToStudent)
            .Select(entry => Json(entry.CatalogId));
        InjectLists(10, $$"""{ "RolloutExit": [ {{string.Join(", ", oldDefault)}} ] }""");

        var prefs = new UserPreferences();

        Assert.Equal(QuickCommandDefaults.For(AircraftSituation.RolloutExit), prefs.GetQuickCommandList(AircraftSituation.RolloutExit));
        Assert.DoesNotContain("RolloutExit", StoredSituationNames());
    }

    // --- v11 → v12: Line up and wait in a stored Taxiing list -------------------------------------

    private static readonly QuickCommandEntry LineUp = Catalog(MenuIds.TowerLineUpAndWait);

    /// <summary>The row goes right after Cleared for takeoff, once over two loads; no other list gains it.</summary>
    [Fact]
    public void V11StoredTaxiingList_GainsLineUpAndWaitAfterClearedForTakeoff()
    {
        InjectLists(
            11,
            $$"""
            {
              "Taxiing": [ {{Json(MenuIds.GroundHoldPosition)}}, {{Json(MenuIds.TowerClearedForTakeoff)}}, {{Json(MenuIds.TowerCancelTakeoff)}} ],
              "LinedUp": [ {{Json(MenuIds.TowerClearedForTakeoff)}} ]
            }
            """
        );

        for (int load = 0; load < 2; load++)
        {
            var prefs = new UserPreferences();

            Assert.Equal(
                [HoldPosition, Catalog(MenuIds.TowerClearedForTakeoff), LineUp, Catalog(MenuIds.TowerCancelTakeoff)],
                prefs.GetQuickCommandList(AircraftSituation.Taxiing)
            );
            Assert.Equal([Catalog(MenuIds.TowerClearedForTakeoff)], prefs.GetQuickCommandList(AircraftSituation.LinedUp));
            Assert.Equal(12, StoredVersion());
        }
    }

    [Fact]
    public void V11StoredTaxiingListWithoutClearedForTakeoff_GainsTheRowLast()
    {
        InjectLists(11, $$"""{ "Taxiing": [ {{Json(MenuIds.SquawkAssigned)}}, {{Json(MenuIds.GroundHoldPosition)}} ] }""");

        Assert.Equal([SquawkAssigned, HoldPosition, LineUp], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
    }

    [Fact]
    public void V11StoredTaxiingListHoldingLineUpAndWait_IsLeftAlone()
    {
        InjectLists(11, $$"""{ "Taxiing": [ {{Json(MenuIds.TowerLineUpAndWait)}}, {{Json(MenuIds.TowerClearedForTakeoff)}} ] }""");

        Assert.Equal([LineUp, Catalog(MenuIds.TowerClearedForTakeoff)], new UserPreferences().GetQuickCommandList(AircraftSituation.Taxiing));
    }

    private static string Json(string catalogId) => $$"""{ "kind": "catalog", "catalogId": "{{catalogId}}" }""";

    /// <summary>Stores every situation's default list, leaving the shared preferences.json with no quick-command list.</summary>
    private static void ClearStoredQuickCommandLists()
    {
        var prefs = new UserPreferences();
        foreach (AircraftSituation situation in QuickCommandDefaults.Lists.Keys)
        {
            prefs.SetQuickCommandList(situation, QuickCommandDefaults.For(situation));
        }
    }

    /// <summary>The situation names the saved preferences.json stores a quick-command list for.</summary>
    private static List<string> StoredSituationNames()
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject();
        return root["quickCommandLists"] is JsonObject lists ? [.. lists.Select(pair => pair.Key)] : [];
    }

    /// <summary>The <c>preferencesVersion</c> the saved preferences.json holds.</summary>
    private static int StoredVersion() => JsonNode.Parse(File.ReadAllText(PreferencesPath))!["preferencesVersion"]!.GetValue<int>();

    /// <summary>
    /// Writes <paramref name="listsJson"/> as the stored quick-command lists in the shared preferences.json on disk, at
    /// preferences version 1, the last before the Track and coordination rows.
    /// </summary>
    private static void InjectVersion1Lists(string listsJson) => InjectLists(1, listsJson);

    /// <summary>Writes <paramref name="listsJson"/> as the stored quick-command lists at preferences version <paramref name="version"/>.</summary>
    private static void InjectLists(int version, string listsJson)
    {
        JsonObject root = File.Exists(PreferencesPath) ? JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject() : [];
        root["quickCommandLists"] = JsonNode.Parse(listsJson);
        root["preferencesVersion"] = version;
        Directory.CreateDirectory(YaatPaths.AppDataRoot);
        File.WriteAllText(PreferencesPath, root.ToJsonString());
    }
}
