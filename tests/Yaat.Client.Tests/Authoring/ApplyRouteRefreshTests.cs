using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// Update callsigns and routes over the Aircraft tab's selection, on the committed SFO ground scenario, real navdata and
/// aircraft tables: Callsigns and Routes apply independently, only ticked aircraft are written, as one undo step, exactly as
/// Preview showed them, no two refreshed aircraft share a callsign, and an aircraft the refresh cannot change is greyed with
/// its reason.
/// </summary>
public sealed class ApplyRouteRefreshTests : IDisposable
{
    private const string CopyId = "C1";

    private const int Seed = 11;

    private static readonly DateTimeOffset FixedNow = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly int[] Picked = [1, 2, 5];

    private readonly ScenarioEditorFixture _fx = new();

    private readonly FakeTimeProvider _clock = new(FixedNow);

    private readonly string _root = YaatPaths.Combine("apply-route-refresh-tests", Guid.NewGuid().ToString("N"));

    public ApplyRouteRefreshTests()
    {
        TestVnasData.EnsureInitialized();
        TestVnasData.EnsureAircraftDataInitialized();
        Profiles = new StampProfileStore(Path.Combine(_root, "stamp-profiles"));
        Library = new RouteLibrary(Path.Combine(_root, "routes"));
    }

    private StampProfileStore Profiles { get; }

    private RouteLibrary Library { get; }

    public void Dispose()
    {
        _fx.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Preview_ListsEverySelectedAircraft_AllTicked_DocumentUnchanged()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        string before = session.Document.Write();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");

        Assert.EndsWith("(3)", vm.RefreshModeText, StringComparison.Ordinal);
        Assert.NotEqual("Apply", vm.MainButtonText);
        vm.Preview();

        Assert.Equal(Picked.Select(i => session.Document.Scenario.Aircraft[i].Id), vm.RefreshRows.Select(r => r.AircraftId));
        Assert.All(vm.RefreshRows, r => Assert.True(r.IsTicked && r.CanTick));
        Assert.All(vm.RefreshRows, r => Assert.StartsWith("TST", r.CallsignAfter, StringComparison.Ordinal));
        Assert.Empty(vm.PreviewRows);
        Assert.Equal(before, session.Document.Write());
        Assert.False(session.CanUndo);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public void Refresh_WritesWhatPreviewShowed_WithTheBatchTakenSet_OneUndoStep()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        StampProfile profile = Pools();
        string before = session.Document.Write();
        ScenarioAircraft[] expected =
        [
            .. ExpectedBatch(session, Picked, profile, StampScope.Whole | StampScope.RequireFreeCallsign, "SFO MOD").Select(r => r.Aircraft),
        ];
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, Picked, "SFO MOD");
        vm.Preview();
        string[] shown = [.. vm.RefreshRows.Select(r => r.CallsignAfter)];

        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.Equal(expected.Select(Json), Picked.Select(i => Json(all[i])));
        Assert.Equal(shown, Picked.Select(i => all[i].AircraftId));
        Assert.Equal("3 updated, 0 left unchanged.", vm.RefreshStatus);
        Assert.StartsWith(vm.MainButtonText + " ", session.UndoDescription, StringComparison.Ordinal);
        Assert.Equal(ScenarioAircraftViewModel.RefreshStep, session.UndoDescription);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.True(session.Undo());
        Assert.False(session.CanUndo);
        Assert.Equal(before, session.Document.Write());
    }

    [Fact]
    public void CallsignsOnly_ReRollsCallsignAndType_LeavesTheRoute_MirrorsTheFiledType()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        string[] routes = [.. Picked.Select(i => session.Document.Scenario.Aircraft[i].FlightPlan!.Route)];
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.RefreshRoutes = false;
        vm.Preview();

        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.Equal(routes, Picked.Select(i => all[i].FlightPlan!.Route));
        Assert.All(Picked, i => Assert.StartsWith("TST", all[i].AircraftId, StringComparison.Ordinal));
        Assert.All(Picked, i => Assert.Equal("A320", all[i].AircraftType.Split('/')[0]));
        Assert.All(Picked, i => Assert.Equal("A320", all[i].FlightPlan!.AircraftType.Split('/')[0]));
        Assert.All(Picked, i => Assert.NotEqual(35000, all[i].FlightPlan!.CruiseAltitude));
    }

    [Fact]
    public void RoutesOnly_KeepsTheCallsignAndType_WritesTheRoute()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        string[] callsigns = [.. Picked.Select(i => session.Document.Scenario.Aircraft[i].AircraftId)];
        string[] types = [.. Picked.Select(i => session.Document.Scenario.Aircraft[i].AircraftType)];
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.RefreshCallsigns = false;
        vm.Preview();

        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.Equal(callsigns, Picked.Select(i => all[i].AircraftId));
        Assert.Equal(types, Picked.Select(i => all[i].AircraftType));
        Assert.All(Picked, i => Assert.Equal("SFO MOD", all[i].FlightPlan!.Route));
        Assert.All(Picked, i => Assert.Equal(35000, all[i].FlightPlan!.CruiseAltitude));
    }

    [Fact]
    public void OnlyTickedAircraft_AreWritten()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        string middle = Json(session.Document.Scenario.Aircraft[Picked[1]]);
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();
        vm.RefreshRows[1].IsTicked = false;

        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.Equal(middle, Json(all[Picked[1]]));
        Assert.StartsWith("TST", all[Picked[0]].AircraftId, StringComparison.Ordinal);
        Assert.StartsWith("TST", all[Picked[2]].AircraftId, StringComparison.Ordinal);
        Assert.Equal("2 updated, 1 left unchanged.", vm.RefreshStatus);
    }

    [Fact]
    public void NothingTicked_DisablesRefresh()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();

        foreach (ApplyRouteRefreshRow row in vm.RefreshRows)
        {
            row.IsTicked = false;
        }

        Assert.False(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public void ManyAircraft_NoTwoShareACallsign_IgnoringCase()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        int[] many = [.. Enumerable.Range(0, 40)];
        StampProfile profile = Pools() with { HeavyOnly = false };
        ScenarioAircraft[] expected =
        [
            .. ExpectedBatch(session, many, profile, StampScope.Whole | StampScope.RequireFreeCallsign, "SFO MOD").Select(r => r.Aircraft),
        ];
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, many, "SFO MOD");
        vm.Preview();

        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.Equal(expected.Select(a => a.AircraftId), many.Select(i => all[i].AircraftId));
        Assert.Equal(all.Count, all.Select(a => a.AircraftId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void EveryPoolCallsignInUse_GreysTheAircraft_WithTheReason_OnlyWithCallsignsTicked()
    {
        JsonNode root = CorpusRoot();
        JsonArray list = root["aircraft"]!.AsArray();
        for (int n = 1; n <= 9999; n++)
        {
            JsonNode clone = list[0]!.DeepClone();
            clone.AsObject().Remove("flightplan");
            clone.AsObject().Remove("presetCommands");
            clone["id"] = $"X{n}";
            clone["aircraftId"] = $"TST{n}";
            list.Add(clone);
        }

        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenOn(root.ToJsonString());
        string before = session.Document.Write();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.Equal(ApplyRouteViewModel.NoFreeCallsignText, r.Reason));
        Assert.Equal("Left unchanged: no free callsign from the profile's pools (100 tries).", ApplyRouteViewModel.NoFreeCallsignText);
        Assert.All(vm.RefreshRows, r => Assert.False(r.IsTicked || r.CanTick));
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.Equal(before, session.Document.Write());

        vm.RefreshCallsigns = false;
        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.True(r.IsTicked && (r.Reason is null)));
        Assert.All(vm.RefreshRows, r => Assert.Equal(r.Callsign, r.CallsignAfter));
    }

    [Fact]
    public void HeavyOnlyProfile_GreysTheNonHeavy_TicksTheHeavy()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools() with { HeavyOnly = true }, [0, 4], "SFO MOD");
        vm.Preview();

        Assert.StartsWith("Left unchanged: E55P is wake class", vm.RefreshRows[0].Reason, StringComparison.Ordinal);
        Assert.False(vm.RefreshRows[0].IsTicked);
        vm.RefreshRows[0].IsTicked = true;
        Assert.False(vm.RefreshRows[0].IsTicked);
        Assert.Null(vm.RefreshRows[1].Reason);
        Assert.True(vm.RefreshRows[1].IsTicked);
    }

    [Fact]
    public void LibraryRouteThatDoesNotConvert_GreysEachAircraft_WithWhy_UnlessRoutesIsOff()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        Profiles.Save(Pools());
        var route = new SavedRoute(SavedRoute.NewId(), "West", null, ScenarioEditorFixture.Zoa, [RoutePoint.AtFix("SFO"), RoutePoint.AtFix("QQZZX")]);
        Library.Save(route);
        SelectMany(aircraft, Picked);
        using ApplyRouteViewModel vm = NewVm(aircraft);
        vm.IsRefreshMode = true;
        vm.SelectedProfile = vm.Profiles.Single();
        vm.SelectedRoute = vm.Routes.Single();
        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.Equal("Can't use this route: Route West: Point 2: Unknown fix QQZZX.", r.Reason));
        Assert.False(vm.RefreshCommand.CanExecute(null));

        vm.RefreshRoutes = false;
        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.Null(r.Reason));
    }

    [Fact]
    public void ErrorWarning_GreysThatAircraft_WithTheWarning()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        Assert.Null(NavigationDatabase.Instance.ResolveStarId("QQZZX7"));
        StampProfile profile = Pools() with { StarAliases = [new StarAlias("QQZZY1", "QQZZX7")] };
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, Picked, "LAX QQZZY1");
        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.StartsWith("Error:", r.Reason, StringComparison.Ordinal));
        Assert.All(vm.RefreshRows, r => Assert.False(r.IsTicked));
    }

    [Fact]
    public void RefreshRow_CarriesTheStampsNonErrorWarnings()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        StampProfile profile = Queues();
        string[][] expected =
        [
            .. ExpectedBatch(session, Picked, profile, StampScope.Whole | StampScope.RequireFreeCallsign, "MOD SFO").Select(NonErrorWarnings),
        ];
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, Picked, "MOD SFO");

        vm.Preview();

        Assert.Equal(expected, vm.RefreshRows.Select(r => r.Warnings.ToArray()));
        Assert.Contains(vm.RefreshRows[0].Warnings, w => w.Contains("is above the DH8D ceiling", StringComparison.Ordinal));
        Assert.All(vm.RefreshRows, r => Assert.DoesNotContain(r.Warnings, w => w.StartsWith("Error:", StringComparison.Ordinal)));
        Assert.All(vm.RefreshRows, r => Assert.True(r.HasWarnings));
    }

    [Fact]
    public void RefreshRow_WithAnError_CarriesNoWarnings()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        StampProfile profile = Pools() with { StarAliases = [new StarAlias("QQZZY1", "QQZZX7")] };
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, Picked, "LAX QQZZY1");

        vm.Preview();

        Assert.All(vm.RefreshRows, r => Assert.StartsWith("Error:", r.Reason, StringComparison.Ordinal));
        Assert.All(vm.RefreshRows, r => Assert.Empty(r.Warnings));
        Assert.All(vm.RefreshRows, r => Assert.False(r.HasWarnings));
    }

    [Fact]
    public void RefreshRow_GreyedBySkipReason_CarriesNoWarnings()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        // A profile that writes nothing but names a blank pool entry, so the stamp warns without changing the aircraft.
        StampProfile profile = new()
        {
            Id = "quiet",
            Name = "Quiet",
            Pools = new StampPools { AircraftTypes = ["A320", " "] },
        };
        using ApplyRouteViewModel vm = RefreshVm(aircraft, profile, [0], "SFO MOD");
        vm.RefreshCallsigns = false;
        StampResult stamp = Assert.Single(ExpectedBatch(session, [0], profile, StampScope.Routes, "SFO MOD"));

        vm.Preview();

        Assert.Contains(stamp.Warnings, w => w.Contains("blank entry", StringComparison.Ordinal));
        Assert.Equal("Left unchanged: nothing to change.", vm.RefreshRows[0].Reason);
        Assert.False(vm.RefreshRows[0].CanTick);
        Assert.Empty(vm.RefreshRows[0].Warnings);
        Assert.False(vm.RefreshRows[0].HasWarnings);
    }

    [Fact]
    public void AircraftDeletedAfterPreview_IsLeftOut_TheRestAreWritten()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();
        string[] shown = [.. vm.RefreshRows.Select(r => r.CallsignAfter)];
        string gone = vm.RefreshRows[1].AircraftId;

        Assert.True(session.Edit("x", s => s.Aircraft.RemoveAt(Picked[1])));
        aircraft.Reload();
        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.DoesNotContain(all, a => a.Id == gone);
        Assert.Equal(shown[0], all.Single(a => a.Id == vm.RefreshRows[0].AircraftId).AircraftId);
        Assert.Equal(shown[2], all.Single(a => a.Id == vm.RefreshRows[2].AircraftId).AircraftId);
        Assert.Equal("2 updated, 1 left unchanged.", vm.RefreshStatus);
    }

    [Fact]
    public void AircraftReorderedAfterPreview_EachGetsItsOwnStamp()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();
        var shown = vm.RefreshRows.ToDictionary(r => r.AircraftId, r => r.CallsignAfter);

        Assert.True(session.Edit("x", s => (s.Aircraft[1], s.Aircraft[5]) = (s.Aircraft[5], s.Aircraft[1])));
        aircraft.Reload();
        vm.RefreshCommand.Execute(null);

        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.All(shown, kv => Assert.Equal(kv.Value, all.Single(a => a.Id == kv.Key).AircraftId));
        Assert.Equal("3 updated, 0 left unchanged.", vm.RefreshStatus);
    }

    [Fact]
    public void SelectionChangeAfterPreview_KeepsTheBatchPreview()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();

        aircraft.Selected = aircraft.Rows[10];

        Assert.Equal(3, vm.RefreshRows.Count);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public void OneSelectedRow_IsASelectionOfOne()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        aircraft.Selected = aircraft.Rows[2];
        using ApplyRouteViewModel vm = NewVm(aircraft);

        Assert.EndsWith("(1)", vm.RefreshModeText, StringComparison.Ordinal);
        aircraft.SetSelectedIds([aircraft.Rows[2].Id, aircraft.Rows[7].Id]);
        Assert.EndsWith("(2)", vm.RefreshModeText, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavingRefreshMode_ClearsTheBatchPreview()
    {
        (_, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        using ApplyRouteViewModel vm = RefreshVm(aircraft, Pools(), Picked, "SFO MOD");
        vm.Preview();

        vm.IsRefreshMode = false;

        Assert.Empty(vm.RefreshRows);
        Assert.Equal("Apply", vm.MainButtonText);
        Assert.False(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public void ApplyStamps_AStaleIndexIsSkipped_TheRestAreWrittenInOneUndoStep()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        aircraft.Selected = aircraft.Rows[0];
        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        string before = session.Document.Write();
        string third = Json(all[3]);
        ScenarioAircraft first = CopyWithCallsign(all[1], "ZZZ1");
        ScenarioAircraft stale = CopyWithCallsign(all[2], "ZZZ2");

        int written = aircraft.ApplyStamps([(1, first), (3, stale)]);

        Assert.Equal(1, written);
        Assert.Equal("ZZZ1", all[1].AircraftId);
        Assert.Equal(third, Json(session.Document.Scenario.Aircraft[3]));
        Assert.DoesNotContain(session.Document.Scenario.Aircraft, a => a.AircraftId == "ZZZ2");
        Assert.Equal(ScenarioAircraftViewModel.RefreshStep, session.UndoDescription);
        Assert.True(session.Undo());
        Assert.False(session.CanUndo);
        Assert.Equal(before, session.Document.Write());
    }

    [Fact]
    public void ApplyStamps_RewritesAnotherAircraftsReference_WithTheWholeBatchsPairsAtOnce()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        aircraft.Selected = aircraft.Rows[0];
        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        Assert.True(
            session.Edit(
                "pair the refreshed aircraft",
                s =>
                {
                    s.Aircraft[1].AircraftId = "X1";
                    s.Aircraft[2].AircraftId = "Y1";
                    s.Aircraft[2].PresetCommands =
                    [
                        new PresetCommand
                        {
                            Id = "P1",
                            Command = "AN ARRIVAL_X1 10 X",
                            TimeOffset = 0,
                        },
                    ];
                }
            )
        );

        int written = aircraft.ApplyStamps([(1, CopyWithCallsign(all[1], "X2")), (2, CopyWithCallsign(all[2], "Y2"))]);

        Assert.Equal(2, written);
        Assert.Equal("X2", all[1].AircraftId);
        Assert.Equal("Y2", all[2].AircraftId);
        Assert.Equal("AN ARRIVAL_X2 10 X", all[2].PresetCommands[0].Command);

        Assert.True(session.Undo());

        ScenarioAircraft undone = session.Document.Scenario.Aircraft[2];
        Assert.Equal("Y1", undone.AircraftId);
        Assert.Equal("AN ARRIVAL_X1 10 X", undone.PresetCommands[0].Command);
    }

    [Fact]
    public void ApplyStamps_EveryIndexStale_WritesNothing()
    {
        (ScenarioEditSession session, ScenarioAircraftViewModel aircraft) = OpenCorpus();
        aircraft.Selected = aircraft.Rows[0];
        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        string before = session.Document.Write();

        int written = aircraft.ApplyStamps([(3, CopyWithCallsign(all[2], "ZZZ2")), (all.Count, CopyWithCallsign(all[4], "ZZZ4"))]);

        Assert.Equal(0, written);
        Assert.Equal(before, session.Document.Write());
        Assert.False(session.CanUndo);
    }

    private static ScenarioAircraft CopyWithCallsign(ScenarioAircraft aircraft, string callsign)
    {
        ScenarioAircraft copy = JsonSerializer.Deserialize<ScenarioAircraft>(JsonSerializer.Serialize(aircraft))!;
        copy.AircraftId = callsign;
        return copy;
    }

    // Two pools (type A320, callsign prefix TST), cruise 35000 and the route written to the plan.
    private static StampProfile Pools() =>
        new()
        {
            Id = "pools",
            Name = "Pools",
            FlightPlan = new StampFlightPlan
            {
                Apply = true,
                CruiseAltitude = 35000,
                ApplyRoute = true,
            },
            Pools = new StampPools { AircraftTypes = ["A320"], CallsignPrefixes = ["TST"] },
        };

    // Two pools of the real Dash 8-400 (a sibling of the Dash 8-300, ceiling 25000 ft), so every refresh at the corpus's
    // cruises raises the ceiling warning and the route still changes, at a westbound course the cruise fits.
    private static StampProfile Queues() =>
        Pools() with
        {
            Pools = new StampPools { AircraftTypes = ["DH8D"], CallsignPrefixes = ["TST"] },
        };

    private static string Json(ScenarioAircraft aircraft) => JsonSerializer.Serialize(aircraft);

    // What a refresh makes of the aircraft at the indexes with the route, in order, each with its seeds drawn from the
    // services' source and every other aircraft's callsign and each earlier one's new callsign taken.
    private static StampResult[] ExpectedBatch(ScenarioEditSession session, int[] indexes, StampProfile profile, StampScope scope, string route)
    {
        List<ScenarioAircraft> all = session.Document.Scenario.Aircraft;
        var random = new Random(Seed);
        (int Pool, int Id)[] seeds = [.. indexes.Select(_ => (random.Next(), random.Next()))];
        var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<StampResult>();
        for (int k = 0; k < indexes.Length; k++)
        {
            int index = indexes[k];
            var taken = new HashSet<string>(all.Where((_, i) => i != index).Select(a => a.AircraftId), StringComparer.OrdinalIgnoreCase);
            taken.UnionWith(batch);
            var context = new StampContext(
                FixedNow,
                new Random(seeds[k].Pool),
                new Random(seeds[k].Id),
                taken,
                MagneticDeclination.EvaluationDateUtc
            );
            StampResult result = RouteStamp.Apply(all[index], new StampRoute("found", route, []), profile, context, scope);
            batch.Add(result.Aircraft.AircraftId);
            results.Add(result);
        }

        return [.. results];
    }

    // A stamp's warnings without an Error: line, which is the row's reason instead.
    private static string[] NonErrorWarnings(StampResult result) =>
        [.. result.Warnings.Where(w => !w.StartsWith(ApplyRouteViewModel.ErrorPrefix, StringComparison.Ordinal))];

    private static void SelectMany(ScenarioAircraftViewModel aircraft, int[] indexes)
    {
        aircraft.Selected = aircraft.Rows[indexes[0]];
        aircraft.SetSelectedIds(indexes.Select(i => aircraft.Rows[i].Id));
    }

    // A view model in Refresh mode over the aircraft at the indexes, with the profile saved and selected and a found route.
    private ApplyRouteViewModel RefreshVm(ScenarioAircraftViewModel aircraft, StampProfile profile, int[] indexes, string route)
    {
        Profiles.Save(profile);
        SelectMany(aircraft, indexes);
        ApplyRouteViewModel vm = NewVm(aircraft);
        vm.IsRefreshMode = true;
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == profile.Id);
        vm.UseFoundRoute(new FoundRoute(route, 1, ["Test"], null, null, null));
        return vm;
    }

    private ApplyRouteViewModel NewVm(ScenarioAircraftViewModel aircraft) =>
        new(
            aircraft,
            new ApplyRouteServices(Profiles, Library, () => NavigationDatabase.Instance, new Random(Seed), _clock),
            ScenarioEditorFixture.Zoa
        );

    private (ScenarioEditSession Session, ScenarioAircraftViewModel Aircraft) OpenCorpus() => OpenOn(CorpusRoot().ToJsonString());

    private (ScenarioEditSession Session, ScenarioAircraftViewModel Aircraft) OpenOn(string text)
    {
        _fx.Store.CreateLocalScenario(ScenarioEditorFixture.Zoa, text, CopyId);
        var session = ScenarioEditSession.Open(_fx.Store, ScenarioEditorFixture.Zoa, CopyId);
        var vm = new ScenarioAircraftViewModel(session, _fx.Services(), ScenarioBrowserViewModel.NoQuestionFlow);
        session.DocumentReplaced += (_, _) => vm.Reload();
        return (session, vm);
    }

    private static JsonNode CorpusRoot() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "sfo-gc-scenario.json")))
        ?? throw new InvalidOperationException("sfo-gc-scenario.json is not a JSON object");
}
