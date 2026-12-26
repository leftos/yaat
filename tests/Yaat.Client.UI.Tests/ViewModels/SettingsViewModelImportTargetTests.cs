using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Import / Export hub opened from Settings stages its import into the open window: macros, verbs and preferences
/// land in the view model's rows and fields, the preferences file is untouched until Apply, and a window closed with
/// Cancel leaves it as it was.
/// </summary>
public sealed class SettingsViewModelImportTargetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-settings-import-target-tests", Guid.NewGuid().ToString("N"));
    private static readonly string[] NonEnumImportValues =
    [
        "#80123456",
        "Never",
        "OnLanding",
        "Parked",
        "Above",
        "Below",
        "say-glass-tick",
        "wrn-glass-ding",
    ];

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Macros_MergeWithOverwriteAndRename_StageInTheRows_AndApplyWritesThem()
    {
        var preferences = new UserPreferences();
        preferences.SetMacros([Saved("HC &hdg", "FH &hdg"), Saved("DEP", "CTO")]);
        var vm = new SettingsViewModel(preferences);
        var target = new SettingsViewModelImportTarget(vm, NewStore());

        SettingsBundleEntry entry = SettingsBundleItems.Macros([Macro("HC &h", "TL &h"), Macro("DEP", "CTO MRC"), Macro("PAT", "ERD")]);
        SettingsImportPlan plan = SettingsImportPlanner.Plan(entry, SettingsImportMode.Merge, target);
        plan.Clashes.Single(c => c.IncomingName == "HC &h").Choice = ClashChoice.Overwrite;
        plan.Clashes.Single(c => c.IncomingName == "DEP").Choice = ClashChoice.Rename;
        SettingsImportPlanner.Apply(plan, target);

        const string Expected = "HC &h=TL &h|DEP=CTO|DEP_2=CTO MRC|PAT=ERD";
        Assert.Equal(Expected, Describe(vm.MacroRows.Select(r => (r.Name, r.Expansion))));
        Assert.Equal("HC &hdg=FH &hdg|DEP=CTO", Describe(new UserPreferences().Macros.Select(m => (m.Name, m.Expansion))));

        vm.ApplyCommand.Execute(null);

        Assert.Equal(Expected, Describe(new UserPreferences().Macros.Select(m => (m.Name, m.Expansion))));
    }

    [Fact]
    public void Verbs_Replace_OverlaysTheGrid_KeepsUnlistedEdits_AndApplyWritesThem()
    {
        var vm = new SettingsViewModel(new UserPreferences());
        var target = new SettingsViewModelImportTarget(vm, NewStore());
        VerbMappingRow edited = vm.VerbMappings.First(r => r.CommandType != CanonicalCommandType.Timer);
        edited.Aliases = "ZZEDIT";

        var file = new CommandScheme
        {
            Patterns = new Dictionary<CanonicalCommandType, CommandPattern> { [CanonicalCommandType.Timer] = new() { Aliases = ["TMRX"] } },
        };
        SettingsImportPlan plan = SettingsImportPlanner.Plan(SettingsBundleItems.Verbs(file), SettingsImportMode.Replace, target);
        SettingsImportResult result = SettingsImportPlanner.Apply(plan, target);

        Assert.Equal(1, result.Overwritten);
        Assert.Equal(["TMRX"], vm.VerbMappings.Single(r => r.CommandType == CanonicalCommandType.Timer).AliasesList);
        Assert.Equal(["ZZEDIT"], edited.AliasesList);
        Assert.NotEqual(["TMRX"], new UserPreferences().CommandScheme.Patterns[CanonicalCommandType.Timer].Aliases);

        vm.ApplyCommand.Execute(null);

        CommandScheme saved = new UserPreferences().CommandScheme;
        Assert.Equal(["TMRX"], saved.Patterns[CanonicalCommandType.Timer].Aliases);
        Assert.Equal(["ZZEDIT"], saved.Patterns[edited.CommandType].Aliases);
    }

    [Fact]
    public void Preferences_Replace_StageInTheFields_AndApplyWritesThem()
    {
        var preferences = new UserPreferences();
        int savedFontSize = preferences.DataGridFontSize;
        int importedFontSize = (savedFontSize == 15) ? 16 : 15;
        var vm = new SettingsViewModel(preferences);
        var target = new SettingsViewModelImportTarget(vm, NewStore());

        SettingsImportPlan plan = SettingsImportPlanner.Plan(PreferencesFile(preferences, importedFontSize), SettingsImportMode.Replace, target);
        SettingsImportResult result = SettingsImportPlanner.Apply(plan, target);

        Assert.Contains("dataGridFontSize", result.Preferences!.AppliedKeys);
        Assert.Empty(result.Preferences.IgnoredKeys);
        Assert.Equal(importedFontSize, vm.DataGridFontSize);
        Assert.Equal(savedFontSize, new UserPreferences().DataGridFontSize);

        vm.ApplyCommand.Execute(null);

        Assert.Equal(importedFontSize, new UserPreferences().DataGridFontSize);
    }

    [Fact]
    public void StagedImports_DiscardedWithTheWindow_LeaveThePreferencesFileUnchanged()
    {
        var preferences = new UserPreferences();
        preferences.SetMacros([Saved("DEP", "CTO")]);
        string before = File.ReadAllText(UserPreferences.FilePath);
        var vm = new SettingsViewModel(preferences);
        var target = new SettingsViewModelImportTarget(vm, NewStore());
        SettingsBundleEntry preferencesFile = PreferencesFile(preferences, (preferences.DataGridFontSize == 15) ? 16 : 15);
        var file = new CommandScheme
        {
            Patterns = new Dictionary<CanonicalCommandType, CommandPattern> { [CanonicalCommandType.Timer] = new() { Aliases = ["TMRX"] } },
        };

        SettingsImportPlanner.Apply(
            SettingsImportPlanner.Plan(SettingsBundleItems.Macros([Macro("PAT", "ERD")]), SettingsImportMode.Replace, target),
            target
        );
        SettingsImportPlanner.Apply(SettingsImportPlanner.Plan(SettingsBundleItems.Verbs(file), SettingsImportMode.Replace, target), target);
        SettingsImportPlanner.Apply(SettingsImportPlanner.Plan(preferencesFile, SettingsImportMode.Replace, target), target);

        Assert.Equal("PAT=ERD", Describe(vm.MacroRows.Select(r => (r.Name, r.Expansion))));
        Assert.Equal(before, File.ReadAllText(UserPreferences.FilePath));
        Assert.Equal("DEP=CTO", Describe(new UserPreferences().Macros.Select(m => (m.Name, m.Expansion))));
    }

    [Fact]
    public void ExportFromSettings_CarriesTheStagedUnsavedEdits()
    {
        var preferences = new UserPreferences();
        preferences.SetMacros([Saved("DEP", "CTO")]);
        int savedFontSize = preferences.DataGridFontSize;
        int stagedFontSize = (savedFontSize == 15) ? 16 : 15;
        var vm = new SettingsViewModel(preferences);
        using var target = new SettingsViewModelImportTarget(vm, NewStore());
        var source = new SettingsViewModelExportSource(vm, preferences, target, selectedMacros: null);

        vm.DataGridFontSize = stagedFontSize;
        vm.MacroRows.Single().Expansion = "CTO MRC";

        JsonObject exported = Assert.IsType<JsonObject>(JsonNode.Parse(source.Export(SettingsItemType.Preferences).Content));
        Assert.Equal(stagedFontSize, exported["dataGridFontSize"]!.GetValue<int>());
        List<SavedMacro>? macros = JsonSerializer.Deserialize<List<SavedMacro>>(
            source.Export(SettingsItemType.Macros).Content,
            UserPreferences.JsonOptions
        );
        Assert.Equal("DEP=CTO MRC", Describe(macros!.Select(m => (m.Name, m.Expansion))));
        Assert.Equal(savedFontSize, new UserPreferences().DataGridFontSize);
        Assert.Equal("DEP=CTO", Describe(new UserPreferences().Macros.Select(m => (m.Name, m.Expansion))));
    }

    [Fact]
    public void ColumnLayoutAndLayouts_StageUntilApply_ThenApplyWritesBoth_AndReportsTheColumnLayoutOnlyThatTime()
    {
        var preferences = new UserPreferences();
        string gridBefore = JsonSerializer.Serialize(preferences.GridLayout, UserPreferences.JsonOptions);
        var vm = new SettingsViewModel(preferences);
        using var target = new SettingsViewModelImportTarget(vm, NewStore());
        var columnLayout = new SavedGridLayout { ColumnOrder = ["Callsign", "Type"], HiddenColumns = ["Type"] };

        SettingsImportPlanner.Apply(
            SettingsImportPlanner.Plan(SettingsBundleItems.GridLayout(columnLayout), SettingsImportMode.Replace, target),
            target
        );
        SettingsImportPlanner.Apply(
            SettingsImportPlanner.Plan(SettingsBundleItems.Layouts([new SavedLayout { Name = "STG-Layout" }]), SettingsImportMode.Replace, target),
            target
        );

        Assert.Equal(["STG-Layout"], vm.StagedLayouts.Select(l => l.Name));
        Assert.DoesNotContain(new UserPreferences().Layouts, l => l.Name == "STG-Layout");
        Assert.Equal(gridBefore, JsonSerializer.Serialize(new UserPreferences().GridLayout, UserPreferences.JsonOptions));

        vm.ApplyCommand.Execute(null);

        var saved = new UserPreferences();
        Assert.Equal(["STG-Layout"], saved.Layouts.Select(l => l.Name));
        Assert.Equal(["Callsign", "Type"], saved.GridLayout!.ColumnOrder);
        Assert.Equal(["Type"], saved.GridLayout.HiddenColumns);
        Assert.True(vm.LastApplyCommittedGridLayout);

        vm.ApplyCommand.Execute(null);

        Assert.False(vm.LastApplyCommittedGridLayout);
    }

    [Fact]
    public void EveryBundledPreference_ExportedWithANonDefaultValue_StagedAndApplied_ComesBackAsExported()
    {
        JsonObject defaults = UserPreferences.CreateDefaults().ExportBundlePreferences();
        JsonObject nonDefaults = NonDefaultBundledPreferences(defaults);
        var source = new UserPreferences();
        Assert.Empty(source.ImportBundlePreferences(nonDefaults).IgnoredKeys);
        JsonObject exported = source.ExportBundlePreferences();
        Assert.Equal(UserPreferences.BundledPreferenceKeys, exported.Select(p => p.Key));
        Assert.All(exported, p => Assert.False(JsonNode.DeepEquals(p.Value, defaults[p.Key]), $"{p.Key} kept its default"));

        var preferences = new UserPreferences();
        preferences.ImportBundlePreferences(defaults);
        Assert.True(JsonNode.DeepEquals(defaults, preferences.ExportBundlePreferences()));
        var vm = new SettingsViewModel(preferences);
        var target = new SettingsViewModelImportTarget(vm, NewStore());
        SettingsBundleEntry file = SettingsBundleItems.Preferences(source);
        SettingsImportResult result = SettingsImportPlanner.Apply(SettingsImportPlanner.Plan(file, SettingsImportMode.Replace, target), target);
        vm.ApplyCommand.Execute(null);

        Assert.Empty(result.Preferences!.IgnoredKeys);
        JsonObject applied = preferences.ExportBundlePreferences();
        List<string> differing = [.. exported.Where(p => !JsonNode.DeepEquals(p.Value, applied[p.Key])).Select(p => p.Key)];
        Assert.Empty(differing);
    }

    // Every bundled preference with a value its rule accepts and its default is not; keybinds each get their own combo.
    private static JsonObject NonDefaultBundledPreferences(JsonObject defaults)
    {
        var values = new JsonObject();
        int keybind = 0;
        foreach ((string key, JsonNode? defaultValue) in defaults)
        {
            BundledPreferenceRule rule = UserPreferences.BundledPreferenceRules[key];
            IEnumerable<JsonNode?> candidates =
                ReferenceEquals(rule, BundledPreferenceRule.KeyName) ? [JsonValue.Create($"Ctrl+Alt+{(char)('A' + keybind++)}")]
                : ReferenceEquals(rule, BundledPreferenceRule.ModelSource) ? [JsonValue.Create("fhi-model-" + key)]
                : Candidates(defaultValue);
            JsonNode? value = candidates.FirstOrDefault(c =>
                !JsonNode.DeepEquals(c, defaultValue) && UserPreferences.TryReadBundledPreference(key, c, out _)
            );
            values[key] =
                value?.DeepClone() ?? throw new InvalidOperationException($"No candidate for {key}, default {defaultValue?.ToJsonString()}");
        }

        return values;
    }

    // Whole-number steps first (an int preference rejects a fraction), then fractions a double keeps exactly.
    private static IEnumerable<JsonNode?> Candidates(JsonNode? defaultValue)
    {
        if (defaultValue is null)
        {
            return [JsonValue.Create(5.0), JsonValue.Create(50.0)];
        }

        return defaultValue.GetValueKind() switch
        {
            JsonValueKind.True or JsonValueKind.False => [JsonValue.Create(!defaultValue.GetValue<bool>())],
            JsonValueKind.Number =>
            [
                .. new[] { 1, -1, 5, -5, 10, -10 }
                    .Where(_ => int.TryParse(defaultValue.ToJsonString(), out _))
                    .Select(i => (JsonNode?)JsonValue.Create(defaultValue.GetValue<int>() + i)),
                .. new[] { 0.5, -0.5, 0.25, -0.25, 1, -1 }.Select(d => (JsonNode?)JsonValue.Create(defaultValue.GetValue<double>() + d)),
                null,
            ],
            _ =>
            [
                .. NonEnumImportValues
                    .Concat(Enum.GetNames<VfrCommandsForIfr>())
                    .Concat(Enum.GetNames<SoloAdvisoryPrefill>())
                    .Concat(Enum.GetNames<ScopeFieldMenuStyle>())
                    .Concat(Enum.GetNames<ScopeTextStyle>())
                    .Concat(Enum.GetNames<AppThemeMode>())
                    .Select(s => (JsonNode?)JsonValue.Create(s)),
            ],
        };
    }

    // Every bundled preference as saved, but the Aircraft List font size: an import of it writes every Settings field.
    private static SettingsBundleEntry PreferencesFile(UserPreferences saved, int dataGridFontSize)
    {
        JsonObject file = saved.ExportBundlePreferences();
        file["dataGridFontSize"] = dataGridFontSize;
        return SettingsBundleItems.Preferences(saved) with { Content = JsonSerializer.SerializeToUtf8Bytes(file) };
    }

    private static SavedMacro Macro(string name, string expansion) => new() { Name = name, Expansion = expansion };

    private static MacroDefinition Saved(string name, string expansion) => new() { Name = name, Expansion = expansion };

    private static string Describe(IEnumerable<(string Name, string Expansion)> macros) =>
        string.Join("|", macros.Select(m => $"{m.Name}={m.Expansion}"));

    private FavoriteStore NewStore() => new(Path.Combine(_root, "favorites-" + Guid.NewGuid().ToString("N")));

    [Fact]
    public void ScopeImport_FromSettings_WritesNothingUntilApply_AsFavoritesStage_ThenWritesTheFiles()
    {
        (SettingsViewModel vm, ScopePrefSetStore live) = SettingsWithScope();
        using var target = new SettingsViewModelImportTarget(vm, NewStore());
        byte[] state = Encoding.UTF8.GetBytes("""{"version":1,"state":null}""");

        SettingsImportPlanner.Apply(
            SettingsImportPlanner.Plan(ScopeEntry(("current-position/OAK_TWR.json", state)), SettingsImportMode.Merge, target),
            target
        );

        Assert.Empty(live.ListFiles());
        Assert.Equal(["current-position/OAK_TWR.json"], target.ScopeFiles!.ListFiles());
        Assert.Empty(vm.TakeAppliedScopeImport().Written);

        vm.ApplyCommand.Execute(null);

        Assert.Equal(state, live.ReadFile("current-position/OAK_TWR.json"));
        Assert.Equal(["current-position/OAK_TWR.json"], vm.TakeAppliedScopeImport().Written);
        Assert.Empty(vm.TakeAppliedScopeImport().Written);
    }

    [Fact]
    public void ScopeImport_FromSettings_SkipsASavedStateThatIsNotAJsonObject()
    {
        (SettingsViewModel vm, _) = SettingsWithScope();
        using var target = new SettingsViewModelImportTarget(vm, NewStore());
        byte[] array = Encoding.UTF8.GetBytes("[]");

        SettingsImportPlan plan = SettingsImportPlanner.Plan(ScopeEntry(("current-position/OAK_TWR.json", array)), SettingsImportMode.Merge, target);

        SkippedScopeFile skipped = Assert.Single(plan.Scope!.Skipped);
        Assert.Equal(("current-position/OAK_TWR.json", "it is not a JSON object"), (skipped.Path, skipped.Reason));
        Assert.Empty(plan.IncomingNames);
        Assert.Throws<InvalidDataException>(() => target.ScopeFiles!.WriteFile("current-position/OAK_TWR.json", array));
        Assert.Empty(target.ScopeFiles!.ListFiles());
    }

    [Fact]
    public void ScopeImport_FromSettings_ThenCancel_WritesNothing()
    {
        (SettingsViewModel vm, ScopePrefSetStore live) = SettingsWithScope();
        var target = new SettingsViewModelImportTarget(vm, NewStore());
        byte[] state = Encoding.UTF8.GetBytes("""{"version":1,"state":null}""");
        SettingsImportPlanner.Apply(
            SettingsImportPlanner.Plan(ScopeEntry(("current-position/OAK_TWR.json", state)), SettingsImportMode.Merge, target),
            target
        );

        target.Dispose();

        Assert.Empty(live.ListFiles());
        Assert.Empty(vm.TakeAppliedScopeImport().Written);
    }

    [AvaloniaFact]
    public async Task ScopeImport_WhileAScopeIsOpen_ReappliesItsSetsAndState_AndTheNextSaveWritesTheImportedState()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable useStore = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel main = await ScopeTestFixture.MainAsync();
            LoadScenarioOnSector44(main);
            main.PrimaryScope.RangeNm = 20;
            ScopePrefSetStore source = ScopeStoreFixture.Store(Path.Combine(_root, "scope-source"));
            source.SaveSet("ZOA", State(main, "IMPORTED", 55));
            source.SavePositionCurrent(ScopeStoreFixture.Position, ScopePrefSetStore.PrimarySlot, State(main, "IMPORTED", 77));

            ImportExportViewModel hub = ImportLive(main, source, main.ScopeSettingsFiles!);

            Assert.Null(hub.ImportError);
            Assert.Contains("IMPORTED", main.PrimaryScope.PrefSetNames);
            Assert.Equal("IMPORTED", main.PrimaryScope.ActivePrefSet);
            // The range shows at once on a seeded Scope; one still waiting for its maps holds it for the seed, as a load does.
            Assert.Equal(77, main.PrimaryScope.CapturePrefSet(null).RangeNm);
            main.PrimaryScope.SaveState();
            Assert.Equal(77, ScopeStoreFixture.Store(root).LoadPositionCurrent(ScopeStoreFixture.Position, ScopePrefSetStore.PrimarySlot)!.RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScopeImport_OfPrefSetsAndAnotherPositionsState_LeavesTheOpenScopesViewAlone()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable useStore = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel main = await ScopeTestFixture.MainAsync();
            LoadScenarioOnSector44(main);
            ScopeStoreFixture.Store(root).SaveSet("ZOA", State(main, "MINE", 20));
            main.PrimaryScope.ActivePrefSet = "MINE";
            main.PrimaryScope.RangeNm = 20;
            ScopePrefSet before = main.PrimaryScope.CapturePrefSet(null);
            ScopePrefSetStore source = ScopeStoreFixture.Store(Path.Combine(_root, "scope-source"));
            source.SaveSet("ZOA", State(main, "OTHER", 55));
            source.SavePositionCurrent("SFO_TWR", ScopePrefSetStore.PrimarySlot, State(main, "OTHER", 99));

            ImportExportViewModel hub = ImportLive(main, source, main.ScopeSettingsFiles!);

            Assert.Null(hub.ImportError);
            Assert.Contains("OTHER", main.PrimaryScope.PrefSetNames);
            Assert.Equal("MINE", main.PrimaryScope.ActivePrefSet);
            ScopePrefSet after = main.PrimaryScope.CapturePrefSet(null);
            Assert.Equal(20, after.RangeNm);
            Assert.Equal(before.Maps, after.Maps);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScopeImport_ReloadsAnExtraWindowFromItsOwnFile_AndLeavesThePrimaryAlone()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable useStore = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel main = await ScopeTestFixture.MainAsync();
            LoadScenarioOnSector44(main);
            ScopeViewInstance extra = main.OpenExtraScopeView();
            main.PrimaryScope.RangeNm = 20;
            extra.Vm.RangeNm = 20;
            ScopePrefSetStore source = ScopeStoreFixture.Store(Path.Combine(_root, "scope-source"));
            source.SavePositionCurrent(ScopeStoreFixture.Position, extra.Ordinal, State(main, null, 66));

            ImportLive(main, source, main.ScopeSettingsFiles!);

            Assert.Equal(66, extra.Vm.CapturePrefSet(null).RangeNm);
            Assert.Equal(20, main.PrimaryScope.CapturePrefSet(null).RangeNm);
            main.CloseExtraScopeView(extra);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    [AvaloniaFact]
    public async Task ScopeImport_AStoreRefusalMidLoop_IsReported_AndTheFilesWrittenBeforeItReload()
    {
        string root = ScopeStoreFixture.NewStoreRoot();
        using IDisposable useStore = ScopeStoreFixture.UseStore(root);
        try
        {
            MainViewModel main = await ScopeTestFixture.MainAsync();
            LoadScenarioOnSector44(main);
            main.PrimaryScope.RangeNm = 20;
            ScopePrefSetStore source = ScopeStoreFixture.Store(Path.Combine(_root, "scope-source"));
            source.SaveSet("ZOA", State(main, "IMPORTED", 55));
            source.SavePositionCurrent(ScopeStoreFixture.Position, ScopePrefSetStore.PrimarySlot, State(main, null, 77));

            ImportExportViewModel hub = ImportLive(main, source, new RefusingScopeFiles(main.ScopeSettingsFiles!, "prefsets/ZOA.json"));

            ImportSummaryRow row = Assert.Single(hub.ImportResults);
            Assert.EndsWith("; stopped: 'prefsets/ZOA.json' could not be written: refused (test)", row.Text, StringComparison.Ordinal);
            Assert.Equal(["current-position/OAK_TWR.json"], row.Result.ScopeFilesWritten);
            Assert.Equal(77, main.PrimaryScope.CapturePrefSet(null).RangeNm);
        }
        finally
        {
            ScopeStoreFixture.DeleteStoreRoot(root);
        }
    }

    // A Settings window whose hub imports into a Scope store of its own.
    private (SettingsViewModel Settings, ScopePrefSetStore Live) SettingsWithScope()
    {
        ScopePrefSetStore live = ScopeStoreFixture.Store(Path.Combine(_root, "scope-live-" + Guid.NewGuid().ToString("N")));
        return (new SettingsViewModel(new UserPreferences()) { ScopeFiles = live }, live);
    }

    // A Scope entry holding exactly these files.
    private static SettingsBundleEntry ScopeEntry(params (string Path, byte[] Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, byte[] content) in files)
            {
                using Stream stream = zip.CreateEntry(path).Open();
                stream.Write(content);
            }
        }

        return new SettingsBundleEntry(SettingsItemType.Scope, SettingsBundleFormats.ScopeFilesZip, ScopeBundleFiles.EntryFileName, buffer.ToArray());
    }

    private static ScopePrefSet State(MainViewModel main, string? name, double rangeNm) =>
        main.PrimaryScope.CapturePrefSet(name) with
        {
            RangeNm = rangeNm,
        };

    // Imports the source's Scope files through the main window's hub, which re-applies the open Scopes as the import lands.
    private ImportExportViewModel ImportLive(MainViewModel main, ScopePrefSetStore source, IScopeSettingsFiles files)
    {
        string path = Path.Combine(_root, $"scope-{Guid.NewGuid():N}.yaat-settings.zip");
        using (FileStream stream = File.Create(path))
        {
            SettingsBundleFile.Write([ScopeBundleFiles.Pack(source)], "test-version", stream);
        }

        ImportExportViewModel hub = LiveHub(main, files);
        hub.ScopeFilesImported += main.ReapplyScopesAfterImport;
        hub.OpenImportFile(path);
        hub.Import();
        return hub;
    }

    // A scenario whose student position keys the Scopes' saved state, viewed from ZOA's sector 44, as the server sends it.
    private static void LoadScenarioOnSector44(MainViewModel main)
    {
        var sector44 = new ActivePositionDto(
            Callsign: "OAK_44_CTR",
            Name: "Sector 44",
            RadioName: null,
            Frequency: "135.100",
            FacilityId: "ZOA",
            FacilityName: "Oakland Center",
            PositionType: "Artcc",
            HandoffCode: "C44",
            EramSectorId: "44"
        );
        main.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "SCOPEIMPORT",
                ScenarioName = null,
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = new PositionDisplayConfigDto([], [], [], "C44", sector44, 3, NoStarsDisplay: true),
                StudentPositionCallsign = ScopeStoreFixture.Position,
                FlightStripsConfig = null,
                Aircraft = [],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        Assert.Equal("ZOA", main.PrimaryScope.Viewer.EramFacilityId);
    }

    // The hub the main window's Tools menu opens: straight onto the preferences, the favorites and the Scope's files.
    private ImportExportViewModel LiveHub(MainViewModel main, IScopeSettingsFiles files) =>
        new(
            new UserPreferencesImportTarget(main.Preferences, main.FavoriteStore, files),
            new UserPreferencesExportSource(main.Preferences, main.FavoriteStore, files),
            new ImportExportOpening(new HashSet<SettingsItemType>(), ImportExportTab.Import),
            new ImportExportFiles("test-version", p => File.Open(p, FileMode.CreateNew), Path.Combine(_root, "backups"), TimeProvider.System),
            main.Preferences
        );

    // The Scope's files, refusing one write as a store refuses a file it cannot back up.
    private sealed class RefusingScopeFiles(IScopeSettingsFiles inner, string refusedPath) : IScopeSettingsFiles
    {
        public int FileVersion => inner.FileVersion;

        public IReadOnlyList<string> ListFiles() => inner.ListFiles();

        public byte[]? ReadFile(string relativePath) => inner.ReadFile(relativePath);

        public void WriteFile(string relativePath, byte[] content)
        {
            if (string.Equals(relativePath, refusedPath, StringComparison.Ordinal))
            {
                throw new IOException("refused (test)");
            }

            inner.WriteFile(relativePath, content);
        }

        public bool AcceptsPath(string relativePath) => inner.AcceptsPath(relativePath);

        public bool TryNormalizeSetName(string? name, [NotNullWhen(true)] out string? normalized) => inner.TryNormalizeSetName(name, out normalized);
    }
}
